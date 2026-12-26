using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Layouts;

namespace HvacAiCadAddin.Commands
{
    // HVACCOPYTOLAYOUTS (docs/COPY_LAYOUTS_PLAN.md, approved 25/12): copies the paper space objects of one layout of the current drawing to
    // other layouts. On every target ALL objects except the viewports (and the clip boundaries of clipped viewports) are replaced by the
    // source objects (or only the pickfirst ones on the source), deep-cloned there at the same coordinates, in the source's draw order.
    // The copies are made first and the old objects erased only when every copy is in place; with nothing to copy nothing is erased
    // (26/12). Then the floating viewports a target keeps (with their clip boundaries) are moved by "source mark - target mark" (frame
    // block or plot window, CopyLayouts.Align), so that every target has the source's coordinates, and the source's page setup is copied
    // (the user's rule of 26/12). One transaction inside one command, so a single U undoes everything on every layout.
    // Test mode (HVACAI_TEST=1): HVACAI_TEST_LAYOUTS ("source=P1;targets=P2|P3;selected=no;align=auto;setup=yes", CopyLayoutsCore.cs)
    // chooses without the dialog; without it the dialog is accepted with its defaults (DialogHost) and asks no confirmation.
    public class HvacCopyToLayoutsCommand
    {
        [CommandMethod("HVACCOPYTOLAYOUTS", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void HvacCopyToLayouts()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            try
            {
                Run(document);
            }
            catch (System.Exception ex)
            {
                string text = "HVACCOPYTOLAYOUTS stopped, nothing was changed: " + ex.Message;
                document.Editor.WriteMessage("{0}", "\n" + text);
                TestMode.Log("copytolayouts stopped: " + ex);
                ShowResult(text, true);
            }
        }

        // The result also in a box (not in test mode): the command line of ZWCAD shows only its last lines, and the user must see at once
        // when nothing was copied (report 26/12).
        private static void ShowResult(string text, bool warning)
        {
            if (TestMode.Enabled)
            {
                TestMode.Log("copytolayouts result box: " + text.Replace("\n", " | "));
                return;
            }

            MessageBox.Show(text, "HVACCOPYTOLAYOUTS", MessageBoxButtons.OK, warning ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        private static void Run(Document document)
        {
            Database db = document.Database;
            Editor editor = document.Editor;
            Action<string> log = text => editor.WriteMessage("{0}", text);

            List<long> selected = new List<long>();
            PromptSelectionResult implied = editor.SelectImplied();
            if (implied.Status == PromptStatus.OK && implied.Value != null)
                selected.AddRange(implied.Value.GetObjectIds().Select(id => id.Handle.Value));

            CopyLayoutsScan scan = CopyLayoutsOperation.Scan(db);
            List<LayoutContent> paper = CopyLayouts.PaperLayouts(scan.Layouts);
            if (paper.Count < 2)
            {
                log("\nHVACCOPYTOLAYOUTS needs at least two paper space layouts; this drawing has " + paper.Count + ".");
                return;
            }

            string current = Convert.ToString(Application.GetSystemVariable("CTAB"));
            CopyLayoutsChoice choice;
            string test = TestMode.Enabled ? Environment.GetEnvironmentVariable(CopyLayouts.TestVariable) : null;
            if (!string.IsNullOrWhiteSpace(test))
            {
                string error;
                choice = CopyLayouts.ParseTestChoice(test, paper, current, out error);
                if (choice == null)
                {
                    log("\nHVACCOPYTOLAYOUTS: " + CopyLayouts.TestVariable + ": " + error);
                    TestMode.Log("copytolayouts bad " + CopyLayouts.TestVariable + ": " + error);
                    return;
                }

                TestMode.Log("copytolayouts choice from " + CopyLayouts.TestVariable + ": " + test);
            }
            else
            {
                using (CopyLayoutsForm form = new CopyLayoutsForm(paper, current, selected))
                {
                    if (DialogHost.ShowModal(form) != DialogResult.OK || form.Choice == null)
                    {
                        log("\nHVACCOPYTOLAYOUTS cancelled: nothing was changed.");
                        return;
                    }

                    choice = form.Choice;
                }
            }

            // The pickfirst selection counts only when the source is the current layout (that is where it was made).
            bool sourceIsCurrent = string.Equals(choice.Source, current, StringComparison.OrdinalIgnoreCase);
            CopyLayoutsPlan plan = CopyLayouts.Plan(paper, choice, sourceIsCurrent ? selected : null);
            CopyLayoutsOutcome outcome = CopyLayoutsOperation.Apply(db, scan, plan);
            if (outcome.Targets.Any(t => string.Equals(t.Name, current, StringComparison.OrdinalIgnoreCase) && (t.MovedViewports > 0 || t.PageSetupCopied)))
                editor.Regen();
            List<string> lines = CopyLayouts.Summary(outcome);
            // The detail first and the head line last, so the last line on the command line is the result.
            log("\n" + string.Join("\n", lines.Skip(1).Concat(lines.Take(1))));
            TestMode.Log("copytolayouts " + string.Join(" | ", lines.Select(l => l.Trim())));
            ShowResult(string.Join("\n", lines), outcome.NotDone != null || outcome.Targets.Any(t => t.Failed.Count > 0 || t.Misplaced.Count > 0));
        }
    }

    /// <summary>The layouts of a drawing as read by CopyLayoutsOperation.Scan, with the CAD ids behind the core's handles.</summary>
    internal sealed class CopyLayoutsScan
    {
        internal readonly List<LayoutContent> Layouts = new List<LayoutContent>();
        internal readonly Dictionary<string, ObjectId> SpaceByLayout = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, ObjectId> LayoutIds = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<long, ObjectId> Ids = new Dictionary<long, ObjectId>();
    }

    /// <summary>The CAD side of HVACCOPYTOLAYOUTS: reads the layouts, their objects and marks, then copies, erases, aligns the kept viewports
    /// and copies the page setup in one transaction.</summary>
    internal static class CopyLayoutsOperation
    {
        internal static CopyLayoutsScan Scan(Database db)
        {
            CopyLayoutsScan scan = new CopyLayoutsScan();
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                Dictionary<ObjectId, bool> lockedLayers = new Dictionary<ObjectId, bool>();
                DBDictionary layouts = (DBDictionary)transaction.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in layouts)
                {
                    Layout layout = transaction.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                    if (layout == null)
                        continue;
                    LayoutContent content = new LayoutContent { Name = layout.LayoutName, TabOrder = layout.TabOrder, IsModel = layout.ModelType };
                    scan.Layouts.Add(content);
                    if (content.IsModel)
                        continue;
                    scan.SpaceByLayout[content.Name] = layout.BlockTableRecordId;
                    scan.LayoutIds[content.Name] = entry.Value;
                    content.Window = Window(layout);
                    BlockTableRecord space = (BlockTableRecord)transaction.GetObject(layout.BlockTableRecordId, OpenMode.ForRead);
                    List<ObjectId> ordered = DrawOrder(transaction, space);
                    ObjectId overall = OverallViewport(transaction, space);

                    // The clip boundary of a clipped viewport is an ordinary entity of the same layout, linked from the viewport.
                    HashSet<ObjectId> boundaries = new HashSet<ObjectId>();
                    foreach (ObjectId id in ordered)
                    {
                        Viewport viewport = transaction.GetObject(id, OpenMode.ForRead) as Viewport;
                        if (viewport != null && !viewport.NonRectClipEntityId.IsNull)
                            boundaries.Add(viewport.NonRectClipEntityId);
                    }

                    foreach (ObjectId id in ordered)
                    {
                        Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                        if (entity == null)
                            continue;
                        PaperItem item = new PaperItem
                        {
                            Key = id.Handle.Value,
                            Kind = entity is Viewport ? PaperItemKind.Viewport
                                : boundaries.Contains(id) ? PaperItemKind.ClipBoundary : PaperItemKind.Object,
                            LockedLayer = IsLocked(transaction, entity.LayerId, lockedLayers),
                            Overall = id == overall
                        };
                        content.Items.Add(item);
                        BlockReference block = entity as BlockReference;
                        FrameBlock frame = block == null || block is Table ? null : Frame(transaction, block);
                        if (frame != null)
                            content.Blocks.Add(frame);
                        scan.Ids[item.Key] = id;
                    }
                }

                transaction.Commit();
            }

            return scan;
        }

        // The layout's own paper space viewport: the one with number 1, which only an active layout has; in a layout that was never made
        // current every number is -1, and it is the first viewport of the block table record (AutoCAD 2023, probe 26/12).
        private static ObjectId OverallViewport(Transaction transaction, BlockTableRecord space)
        {
            ObjectId first = ObjectId.Null, numbered = ObjectId.Null;
            int ones = 0;
            foreach (ObjectId id in space)
            {
                if (id.IsErased)
                    continue;
                Viewport viewport = transaction.GetObject(id, OpenMode.ForRead) as Viewport;
                if (viewport == null)
                    continue;
                if (first.IsNull)
                    first = id;
                if (viewport.Number == 1)
                {
                    numbered = id;
                    ones++;
                }
            }

            return ones == 1 ? numbered : first;
        }

        // A block reference as an alignment mark; null when it has no extents (an empty block, an unloaded xref).
        private static FrameBlock Frame(Transaction transaction, BlockReference block)
        {
            try
            {
                Extents3d extents = block.GeometricExtents;
                return new FrameBlock
                {
                    Name = TerminalReader.TrueName(transaction, block),
                    X = block.Position.X,
                    Y = block.Position.Y,
                    ScaleX = block.ScaleFactors.X,
                    ScaleY = block.ScaleFactors.Y,
                    ScaleZ = block.ScaleFactors.Z,
                    Rotation = block.Rotation,
                    NormalX = block.Normal.X,
                    NormalY = block.Normal.Y,
                    NormalZ = block.Normal.Z,
                    Width = extents.MaxPoint.X - extents.MinPoint.X,
                    Height = extents.MaxPoint.Y - extents.MinPoint.Y
                };
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                return null;
            }
        }

        // The plot window of a layout that plots by Window. PlotWindowArea is in paper space coordinates, whatever the paper units and the
        // plot offset are (AutoCAD 2023: a window typed in -PLOT reads back as typed, 26/12).
        private static PlotWindow Window(Layout layout)
        {
            try
            {
                if (layout.PlotType != Autodesk.AutoCAD.DatabaseServices.PlotType.Window)
                    return null;
                Extents2d area = layout.PlotWindowArea;
                if (!(area.MaxPoint.X - area.MinPoint.X > 1e-6 && area.MaxPoint.Y - area.MinPoint.Y > 1e-6))
                    return null;
                return new PlotWindow { MinX = area.MinPoint.X, MinY = area.MinPoint.Y, MaxX = area.MaxPoint.X, MaxY = area.MaxPoint.Y };
            }
            catch (System.Exception ex)
            {
                TestMode.Log("copytolayouts plot window of " + layout.LayoutName + " not read: " + ex.Message);
                return null;
            }
        }

        // The objects of a space in draw order (bottom first): the SortentsTable when the space has one (read without creating one, so the
        // source is not changed), otherwise the order of the block table record; objects missing from the table keep the record's order at the end.
        private static List<ObjectId> DrawOrder(Transaction transaction, BlockTableRecord space)
        {
            List<ObjectId> plain = new List<ObjectId>();
            foreach (ObjectId id in space)
                if (!id.IsErased)
                    plain.Add(id);
            if (space.ExtensionDictionary.IsNull)
                return plain;
            DBDictionary dictionary = transaction.GetObject(space.ExtensionDictionary, OpenMode.ForRead) as DBDictionary;
            if (dictionary == null || !dictionary.Contains("ACAD_SORTENTS"))
                return plain;
            DrawOrderTable table = transaction.GetObject(dictionary.GetAt("ACAD_SORTENTS"), OpenMode.ForRead) as DrawOrderTable;
            if (table == null)
                return plain;

            HashSet<ObjectId> members = new HashSet<ObjectId>(plain);
            List<ObjectId> ordered = new List<ObjectId>();
            HashSet<ObjectId> seen = new HashSet<ObjectId>();
            foreach (ObjectId id in table.GetFullDrawOrder(0))
                if (members.Contains(id) && seen.Add(id))
                    ordered.Add(id);
            foreach (ObjectId id in plain)
                if (seen.Add(id))
                    ordered.Add(id);
            return ordered;
        }

        private static bool IsLocked(Transaction transaction, ObjectId layerId, Dictionary<ObjectId, bool> cache)
        {
            bool locked;
            if (cache.TryGetValue(layerId, out locked))
                return locked;
            LayerTableRecord layer = transaction.GetObject(layerId, OpenMode.ForRead) as LayerTableRecord;
            locked = layer != null && layer.IsLocked;
            cache[layerId] = locked;
            return locked;
        }

        /// <summary>
        /// Copies, erases, aligns and copies the page setup as planned, in ONE transaction. Every target first gets its copies, and only when
        /// every target has all of them are the old objects of the targets erased: nothing is erased when there is nothing to copy (NotDone)
        /// or when a copy, a move or a page setup fails (an exception: the transaction is not committed and nothing changes, because a target
        /// with moved viewports and its old plot window would plot an empty sheet). An object that cannot be erased is reported and left.
        /// </summary>
        internal static CopyLayoutsOutcome Apply(Database db, CopyLayoutsScan scan, CopyLayoutsPlan plan)
        {
            Dictionary<ObjectId, bool> transparency = PlotTransparencies(db, scan, plan);
            try
            {
                return ApplyInTransaction(db, scan, plan);
            }
            catch
            {
                RestorePlotTransparencies(db, transparency);
                throw;
            }
        }

        // AutoCAD 2023 does not roll back the "plot transparency" option of a layout when a transaction is aborted after Layout.CopyFrom
        // (every other field is, and U restores it; scenario copylayouts_far_failed, 26/12): it is put back by hand after a failure.
        private static Dictionary<ObjectId, bool> PlotTransparencies(Database db, CopyLayoutsScan scan, CopyLayoutsPlan plan)
        {
            Dictionary<ObjectId, bool> values = new Dictionary<ObjectId, bool>();
            if (!plan.PageSetup)
                return values;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (TargetPlan target in plan.Targets)
                {
                    ObjectId id = scan.LayoutIds[target.Name];
                    try
                    {
                        values[id] = ((Layout)transaction.GetObject(id, OpenMode.ForRead)).PlotTransparency;
                    }
                    catch (System.Exception ex)
                    {
                        TestMode.Log("copytolayouts plot transparency of " + target.Name + " not read: " + ex.Message);
                    }
                }

                transaction.Commit();
            }

            return values;
        }

        private static void RestorePlotTransparencies(Database db, Dictionary<ObjectId, bool> values)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (KeyValuePair<ObjectId, bool> value in values)
                    if (((Layout)transaction.GetObject(value.Key, OpenMode.ForRead)).PlotTransparency != value.Value)
                        ((Layout)transaction.GetObject(value.Key, OpenMode.ForWrite)).PlotTransparency = value.Value;
                transaction.Commit();
            }
        }

        private static CopyLayoutsOutcome ApplyInTransaction(Database db, CopyLayoutsScan scan, CopyLayoutsPlan plan)
        {
            CopyLayoutsOutcome outcome = new CopyLayoutsOutcome { Source = plan.Source };
            outcome.Skipped.AddRange(plan.Skipped);
            outcome.NotDone = CopyLayouts.NothingToCopy(plan);
            if (outcome.NotDone != null)
                return outcome;
            ObjectIdCollection sources = new ObjectIdCollection();
            foreach (long key in plan.Copy)
                sources.Add(scan.Ids[key]);

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                // 1. The copies, on every target.
                foreach (TargetPlan target in plan.Targets)
                {
                    TargetOutcome result = new TargetOutcome
                    {
                        Name = target.Name,
                        KeptViewports = target.KeptViewports,
                        KeptBoundaries = target.KeptBoundaries,
                        Alignment = target.Alignment
                    };
                    outcome.Targets.Add(result);
                    ObjectId space = scan.SpaceByLayout[target.Name];
                    IdMapping mapping = new IdMapping();
                    db.DeepCloneObjects(sources, space, mapping, false);
                    ObjectIdCollection clones = new ObjectIdCollection();
                    List<string> missing = new List<string>();
                    foreach (ObjectId id in sources)
                    {
                        IdPair pair = mapping.Contains(id) ? mapping[id] : default(IdPair);
                        if (pair.IsCloned && !pair.Value.IsNull)
                            clones.Add(pair.Value);
                        else
                            missing.Add(id.Handle + " (" + id.ObjectClass.DxfName + ")");
                    }

                    // A target is cleared only when it has every copy: otherwise the whole command changes nothing.
                    if (clones.Count != sources.Count)
                        throw new InvalidOperationException(CopyLayouts.CopyFailed(target.Name, clones.Count, sources.Count, missing));
                    result.Copied = clones.Count;
                    DropGroupReactors(transaction, clones);
                    // The copies in the source's draw order, above what the target keeps (its viewports).
                    BlockTableRecord record = (BlockTableRecord)transaction.GetObject(space, OpenMode.ForWrite);
                    DrawOrderTable order = (DrawOrderTable)transaction.GetObject(record.DrawOrderTableId, OpenMode.ForWrite);
                    order.SetRelativeDrawOrder(clones);
                }

                // 2. The old objects of the targets (the scan's, so never a copy).
                for (int i = 0; i < plan.Targets.Count; i++)
                {
                    TargetPlan target = plan.Targets[i];
                    TargetOutcome result = outcome.Targets[i];
                    HashSet<long> locked = new HashSet<long>();
                    LayoutContent layout = scan.Layouts.First(l => !l.IsModel && string.Equals(l.Name, target.Name, StringComparison.OrdinalIgnoreCase));
                    foreach (PaperItem item in layout.Items)
                        if (item.LockedLayer)
                            locked.Add(item.Key);

                    foreach (long key in target.Erase)
                    {
                        ObjectId id = scan.Ids[key];
                        try
                        {
                            // forceOpenOnLockedLayer: objects on locked layers are erased too; the layer itself stays locked.
                            Entity entity = (Entity)transaction.GetObject(id, OpenMode.ForWrite, false, true);
                            entity.Erase();
                            result.Erased++;
                            if (locked.Contains(key))
                                result.ErasedOnLockedLayers++;
                        }
                        catch (Autodesk.AutoCAD.Runtime.Exception ex)
                        {
                            result.Failed.Add(id.Handle + " (" + id.ObjectClass.DxfName + "): " + ex.ErrorStatus);
                        }
                    }
                }

                // 3. The viewports the targets keep, moved so that the target's mark lies on the source's.
                List<List<ViewportState>> moved = new List<List<ViewportState>>();
                List<ObjectId> unlocked = LockedLayersToMove(transaction, scan, plan);
                SetLocked(db, unlocked, false);
                try
                {
                    for (int i = 0; i < plan.Targets.Count; i++)
                        moved.Add(MoveViewports(transaction, scan, plan.Targets[i], outcome.Targets[i]));
                }
                finally
                {
                    SetLocked(db, unlocked, true);
                }

                // 4. The page setup of the source.
                if (plan.PageSetup)
                    for (int i = 0; i < plan.Targets.Count; i++)
                    {
                        CopyPageSetup(transaction, scan.LayoutIds[plan.Source], scan.LayoutIds[plan.Targets[i].Name]);
                        outcome.Targets[i].PageSetupCopied = true;
                    }

                // Test mode only: a failure after every change, before the commit (scenario copylayouts_failed: nothing may change).
                if (TestMode.Enabled && string.Equals(Environment.GetEnvironmentVariable(CopyLayouts.TestFailVariable), "erase", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("test failure after every change (" + CopyLayouts.TestFailVariable + "=erase)");

                transaction.Commit();

                // A clipped viewport follows its boundary when the transaction ends (AutoCAD), so the places are read once more.
                using (Transaction check = db.TransactionManager.StartTransaction())
                {
                    for (int i = 0; i < moved.Count; i++)
                        foreach (ViewportState state in moved[i])
                        {
                            string wrong = state.Compare(check);
                            if (wrong != null)
                                outcome.Targets[i].Misplaced.Add(state.Id.Handle + ": " + wrong);
                        }

                    check.Commit();
                }
            }

            return outcome;
        }

        // ZWCAD 2026 refuses to open a viewport or a clip boundary on a locked layer for writing, even with forceOpenOnLockedLayer
        // (eOnLockedLayer, 26/12; AutoCAD opens it): the locked layers of what moves are unlocked for the move, inside the command's transaction.
        private static List<ObjectId> LockedLayersToMove(Transaction transaction, CopyLayoutsScan scan, CopyLayoutsPlan plan)
        {
            Dictionary<ObjectId, bool> cache = new Dictionary<ObjectId, bool>();
            foreach (TargetPlan target in plan.Targets.Where(t => t.Alignment.Moves))
            {
                LayoutContent layout = scan.Layouts.First(l => !l.IsModel && string.Equals(l.Name, target.Name, StringComparison.OrdinalIgnoreCase));
                foreach (PaperItem item in layout.Items.Where(i => i.Kind == PaperItemKind.Viewport && !i.Overall))
                {
                    Viewport viewport = (Viewport)transaction.GetObject(scan.Ids[item.Key], OpenMode.ForRead);
                    IsLocked(transaction, viewport.LayerId, cache);
                    if (!viewport.NonRectClipEntityId.IsNull)
                        IsLocked(transaction, ((Entity)transaction.GetObject(viewport.NonRectClipEntityId, OpenMode.ForRead)).LayerId, cache);
                }
            }

            return cache.Where(layer => layer.Value).Select(layer => layer.Key).ToList();
        }

        // A nested transaction, so the layers are closed again before the objects on them are opened; it ends with the command's transaction.
        private static void SetLocked(Database db, List<ObjectId> layers, bool locked)
        {
            if (layers.Count == 0)
                return;
            using (Transaction nested = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in layers)
                    ((LayerTableRecord)nested.GetObject(id, OpenMode.ForWrite)).IsLocked = locked;
                nested.Commit();
            }
        }
        /// <summary>
        /// Moves the floating viewports of a target and their clip boundaries by the target's offset, also on locked, frozen and off layers.
        /// The boundary is moved first and the viewport's centre is then set to its final place, so a viewport that follows its boundary (or
        /// not) moves exactly once. The view of every viewport must stay as it was: otherwise an exception, and nothing changes.
        /// </summary>
        private static List<ViewportState> MoveViewports(Transaction transaction, CopyLayoutsScan scan, TargetPlan target, TargetOutcome result)
        {
            List<ViewportState> states = new List<ViewportState>();
            if (!target.Alignment.Moves)
                return states;
            Vector3d offset = new Vector3d(target.Alignment.OffsetX, target.Alignment.OffsetY, 0);
            LayoutContent layout = scan.Layouts.First(l => !l.IsModel && string.Equals(l.Name, target.Name, StringComparison.OrdinalIgnoreCase));
            foreach (PaperItem item in layout.Items)
            {
                if (item.Kind != PaperItemKind.Viewport || item.Overall)
                    continue;
                Viewport viewport = (Viewport)transaction.GetObject(scan.Ids[item.Key], OpenMode.ForWrite, false, true);
                ViewportState state = new ViewportState(transaction, viewport, offset);
                if (!viewport.NonRectClipEntityId.IsNull)
                {
                    Entity boundary = (Entity)transaction.GetObject(viewport.NonRectClipEntityId, OpenMode.ForWrite, false, true);
                    boundary.TransformBy(Matrix3d.Displacement(offset));
                }

                if (viewport.CenterPoint.DistanceTo(state.Center) > ViewportState.Tolerance)
                    viewport.CenterPoint = state.Center;
                states.Add(state);
            }

            foreach (ViewportState state in states)
            {
                string wrong = state.Compare(transaction);
                if (wrong != null)
                    throw new InvalidOperationException("viewport " + state.Id.Handle + " of " + target.Name + " could not be moved (" + wrong + ")");
            }

            result.MovedViewports = states.Count;
            return states;
        }

        /// <summary>Where a kept viewport and its boundary must be after the move, and its view, which must not change.</summary>
        private sealed class ViewportState
        {
            internal const double Tolerance = 1e-4;

            internal readonly ObjectId Id;
            internal readonly Point3d Center;
            private readonly string view;
            private readonly Extents3d? boundary;

            internal ViewportState(Transaction transaction, Viewport viewport, Vector3d offset)
            {
                Id = viewport.ObjectId;
                Center = viewport.CenterPoint + offset;
                view = View(viewport);
                Extents3d? now = Boundary(transaction, viewport);
                if (now != null)
                    boundary = new Extents3d(now.Value.MinPoint + offset, now.Value.MaxPoint + offset);
            }

            /// <summary>Null when everything is as wanted, else what differs.</summary>
            internal string Compare(Transaction transaction)
            {
                Viewport viewport = (Viewport)transaction.GetObject(Id, OpenMode.ForRead);
                if (viewport.CenterPoint.DistanceTo(Center) > Tolerance)
                    return "its centre is " + viewport.CenterPoint + ", not " + Center;
                Extents3d? now = Boundary(transaction, viewport);
                if (boundary.HasValue != now.HasValue
                    || (now.HasValue && (now.Value.MinPoint.DistanceTo(boundary.Value.MinPoint) > Tolerance
                        || now.Value.MaxPoint.DistanceTo(boundary.Value.MaxPoint) > Tolerance)))
                    return "its clip boundary is not at its place";
                string viewNow = View(viewport);
                return viewNow == view ? null : "its view changed from " + view + " to " + viewNow;
            }

            private static Extents3d? Boundary(Transaction transaction, Viewport viewport)
            {
                if (viewport.NonRectClipEntityId.IsNull)
                    return null;
                return ((Entity)transaction.GetObject(viewport.NonRectClipEntityId, OpenMode.ForRead)).GeometricExtents;
            }

            private static string View(Viewport viewport)
            {
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "size {0:0.###}x{1:0.###} centre {2:0.###},{3:0.###} height {4:0.###} scale {5:0.######} twist {6:0.#####} target {7:0.###},{8:0.###},{9:0.###} locked {10} clipped {11} on {12}",
                    viewport.Width, viewport.Height, viewport.ViewCenter.X, viewport.ViewCenter.Y, viewport.ViewHeight, viewport.CustomScale,
                    viewport.TwistAngle, viewport.ViewTarget.X, viewport.ViewTarget.Y, viewport.ViewTarget.Z, viewport.Locked, viewport.NonRectClipOn,
                    viewport.On);
            }
        }

        // The page setup of the source: device, paper, plot area with its window, offset, scale, rotation, plot styles and options, setup name.
        // Copied through a PlotSettings, which holds nothing of the layout itself (name, tab, block table record). A device that is not installed
        // is copied by name like AutoCAD does. Checked field by field: a setup that is not taken over stops the command, nothing changes.
        private static void CopyPageSetup(Transaction transaction, ObjectId sourceId, ObjectId targetId)
        {
            Layout source = (Layout)transaction.GetObject(sourceId, OpenMode.ForRead);
            Layout target = (Layout)transaction.GetObject(targetId, OpenMode.ForWrite);
            string name = target.LayoutName;
            int tab = target.TabOrder;
            ObjectId space = target.BlockTableRecordId;
            string failure = null;
            try
            {
                using (PlotSettings settings = new PlotSettings(source.ModelType))
                {
                    settings.CopyFrom(source);
                    target.CopyFrom(settings);
                }
            }
            catch (System.Exception ex)
            {
                failure = ex.Message;
            }

            List<string> different = PageSetupDifferences(source, target);
            if (failure == null && different.Count > 0)
                failure = "not taken over: " + string.Join(", ", different);
            if (failure == null && (target.LayoutName != name || target.TabOrder != tab || target.BlockTableRecordId != space))
                failure = "the layout itself would change";
            if (failure != null)
                throw new InvalidOperationException("the page setup of " + source.LayoutName + " could not be copied to " + name + " (" + failure
                    + "). Untick \"Copy the page setup of the source layout\" to run without it.");
        }

        private static readonly KeyValuePair<string, Func<PlotSettings, string>>[] PageSetupFields =
        {
            Field("device", s => s.PlotConfigurationName),
            Field("paper", s => s.CanonicalMediaName),
            Field("paper units", s => s.PlotPaperUnits.ToString()),
            Field("plot area", s => s.PlotType.ToString()),
            Field("plot window", s => s.PlotType == Autodesk.AutoCAD.DatabaseServices.PlotType.Window
                ? Numbers(s.PlotWindowArea.MinPoint.X, s.PlotWindowArea.MinPoint.Y, s.PlotWindowArea.MaxPoint.X, s.PlotWindowArea.MaxPoint.Y) : ""),
            Field("plot view", s => s.PlotViewName),
            Field("offset", s => Numbers(s.PlotOrigin.X, s.PlotOrigin.Y)),
            Field("centred", s => s.PlotCentered.ToString()),
            Field("rotation", s => s.PlotRotation.ToString()),
            Field("standard scale", s => s.UseStandardScale + " " + s.StdScaleType),
            Field("scale", s => Numbers(s.CustomPrintScale.Numerator, s.CustomPrintScale.Denominator)),
            Field("plot style table", s => s.CurrentStyleSheet),
            Field("plot styles", s => s.PlotPlotStyles.ToString()),
            Field("lineweights", s => s.PrintLineweights + " " + s.ScaleLineweights),
            Field("transparency", s => s.PlotTransparency.ToString()),
            Field("hidden objects", s => s.PlotHidden.ToString()),
            Field("paper space first", s => s.DrawViewportsFirst.ToString()),
            Field("setup name", s => s.PlotSettingsName)
        };

        private static KeyValuePair<string, Func<PlotSettings, string>> Field(string name, Func<PlotSettings, string> read)
        {
            return new KeyValuePair<string, Func<PlotSettings, string>>(name, read);
        }

        private static string Numbers(params double[] values)
        {
            return string.Join(",", values.Select(v => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)));
        }

        // The page setup fields that differ. A field the CAD cannot read (ZWCAD has "not implemented" ones) is not compared.
        private static List<string> PageSetupDifferences(PlotSettings a, PlotSettings b)
        {
            List<string> different = new List<string>();
            foreach (KeyValuePair<string, Func<PlotSettings, string>> field in PageSetupFields)
            {
                try
                {
                    if ((field.Value(a) ?? "") != (field.Value(b) ?? ""))
                        different.Add(field.Key);
                }
                catch (System.Exception ex)
                {
                    TestMode.Log("copytolayouts page setup field " + field.Key + " not read: " + ex.Message);
                }
            }

            return different;
        }

        // A copy of a grouped object is not put in the group (the group keeps only the source objects), but the clone keeps the group's
        // persistent reactor (seen on AutoCAD 2023): that stale link is removed, so the copies are plain ungrouped objects. A copy that the
        // group cannot take (an object on a locked layer, say) keeps the link: harmless, the group does not list it.
        private static void DropGroupReactors(Transaction transaction, ObjectIdCollection clones)
        {
            Dictionary<ObjectId, HashSet<ObjectId>> members = new Dictionary<ObjectId, HashSet<ObjectId>>();
            foreach (ObjectId id in clones)
            {
                Entity clone = (Entity)transaction.GetObject(id, OpenMode.ForRead);
                ObjectIdCollection reactors = clone.GetPersistentReactorIds();
                if (reactors == null)
                    continue;
                foreach (ObjectId reactor in reactors)
                {
                    if (reactor.IsNull || reactor.IsErased || reactor.ObjectClass.DxfName != "GROUP")
                        continue;
                    HashSet<ObjectId> inGroup;
                    if (!members.TryGetValue(reactor, out inGroup))
                    {
                        Group group = (Group)transaction.GetObject(reactor, OpenMode.ForRead);
                        inGroup = new HashSet<ObjectId>(group.GetAllEntityIds());
                        members[reactor] = inGroup;
                    }

                    if (inGroup.Contains(id))
                        continue;
                    // AutoCAD 2023's .NET API has no RemovePersistentReactor: adding the copy to the group and removing it again drops the
                    // reactor through the group itself, and the group ends as it was.
                    try
                    {
                        Group group = (Group)transaction.GetObject(reactor, OpenMode.ForWrite);
                        group.Append(id);
                        group.Remove(id);
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception ex)
                    {
                        TestMode.Log("copytolayouts group link of " + id.Handle + " kept: " + ex.ErrorStatus);
                    }
                }
            }
        }
    }
}
