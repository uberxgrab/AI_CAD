using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Layouts;

namespace HvacAiCadAddin.Commands
{
    // HVACCOPYTOLAYOUTS (docs/COPY_LAYOUTS_PLAN.md, approved 25/12): copies the paper space objects of one layout of the current drawing to
    // other layouts. On every target ALL objects except the viewports (and the clip boundaries of clipped viewports) are replaced by the
    // source objects (or only the pickfirst ones on the source), deep-cloned there at the same coordinates, in the source's draw order.
    // The copies are made first and the old objects erased only when every copy is in place; with nothing to copy nothing is erased
    // (26/12). One transaction inside one command, so a single U undoes the erase and the copies of every layout.
    // Test mode (HVACAI_TEST=1): HVACAI_TEST_LAYOUTS ("source=P1;targets=P2|P3;selected=no", CopyLayoutsCore.cs) chooses without the
    // dialog; without it the dialog is accepted with its defaults (DialogHost) and asks no confirmation.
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
            List<string> lines = CopyLayouts.Summary(outcome);
            // The detail first and the head line last, so the last line on the command line is the result.
            log("\n" + string.Join("\n", lines.Skip(1).Concat(lines.Take(1))));
            TestMode.Log("copytolayouts " + string.Join(" | ", lines.Select(l => l.Trim())));
            ShowResult(string.Join("\n", lines), outcome.NotDone != null || outcome.Targets.Any(t => t.Failed.Count > 0));
        }
    }

    /// <summary>The layouts of a drawing as read by CopyLayoutsOperation.Scan, with the CAD ids behind the core's handles.</summary>
    internal sealed class CopyLayoutsScan
    {
        internal readonly List<LayoutContent> Layouts = new List<LayoutContent>();
        internal readonly Dictionary<string, ObjectId> SpaceByLayout = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<long, ObjectId> Ids = new Dictionary<long, ObjectId>();
    }

    /// <summary>The CAD side of HVACCOPYTOLAYOUTS: reads the layouts and their objects, then erases and copies in one transaction.</summary>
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
                    BlockTableRecord space = (BlockTableRecord)transaction.GetObject(layout.BlockTableRecordId, OpenMode.ForRead);
                    List<ObjectId> ordered = DrawOrder(transaction, space);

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
                            LockedLayer = IsLocked(transaction, entity.LayerId, lockedLayers)
                        };
                        content.Items.Add(item);
                        scan.Ids[item.Key] = id;
                    }
                }

                transaction.Commit();
            }

            return scan;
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
        /// Copies and erases as planned, in ONE transaction. Every target first gets its copies, and only when every target has all of them
        /// are the old objects of the targets erased: nothing is erased when there is nothing to copy (NotDone) or when a copy fails (an
        /// exception: the transaction is not committed and nothing changes). An object that cannot be erased is reported and left in place.
        /// </summary>
        internal static CopyLayoutsOutcome Apply(Database db, CopyLayoutsScan scan, CopyLayoutsPlan plan)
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
                        KeptBoundaries = target.KeptBoundaries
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

                // Test mode only: a failure after every change, before the commit (scenario copylayouts_failed: nothing may change).
                if (TestMode.Enabled && string.Equals(Environment.GetEnvironmentVariable(CopyLayouts.TestFailVariable), "erase", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("test failure after the copies and the erases (" + CopyLayouts.TestFailVariable + "=erase)");

                transaction.Commit();
            }

            return outcome;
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
