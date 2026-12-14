using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Rooms;
using HvacAiCadAddin.Routes;
using HvacAiCadAddin.Units;

namespace HvacAiCadAddin.Commands
{
    // HVACROUTEDRAFT: drafts rough orthogonal routes from the selected indoor units (block references) to
    // a target point (the riser or outdoor-unit connection, or the centre of a shaft found by HVACROOMS),
    // ready for HVACREFRIG, HVACDRAIN and HVACPOWERWIRE. Each draft is one connected tree of LWPOLYLINEs
    // whose leaves touch the unit connection ports exactly (the refrigerant port for the refrigerant draft,
    // the drain port for the drain draft, the insertion point for the power wire or when the port mode is
    // "insertion point" or the block has no port rule) and whose root is the target point. In the corridor
    // mode the trees follow the corridor and lobby rooms (HVAC-ROOM polygons of HVACROOMS) and only enter a
    // room for the last branch to a unit; the other modes ignore walls. In the line mode the user picks a LINE or
    // polyline near its riser end, or draws one, as the trunk and the units join it; a picked line is erased. The trees are previewed as
    // transient graphics; on Yes they are written on HVAC-DRAFT-REFRIG / -DRAIN / -POWER in one undo
    // group, replacing earlier drafts of the same kind that touch these units. The user edits the draft
    // before running the cleaner.
    public class HvacRouteDraftCommand
    {
        [CommandMethod("HVACROUTEDRAFT", CommandFlags.UsePickSet)]
        public void HvacRouteDraft()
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
                document.Editor.WriteMessage("\nHVACROUTEDRAFT stopped: " + ex.Message);
            }
        }

        private static void Run(Document document)
        {
            Database db = document.Database;
            Editor editor = document.Editor;
            Action<string> log = text => editor.WriteMessage("{0}", text);

            // 1. The indoor units: the pickfirst set or a new selection, block references only.
            List<RouteDraftOperation.UnitRef> units = SelectUnits(editor, db, log);
            if (units == null || units.Count == 0)
                return;
            Vec2 centroid = RouteDraftOperation.Centroid(units);

            // 2. Settings. "Pick ports from a unit..." closes the dialog, runs the pick flow and shows it again.
            RouteDraftSettings settings = RouteDraftSettingsStore.Load();
            while (true)
            {
                using (RouteDraftForm form = new RouteDraftForm(settings))
                {
                    System.Windows.Forms.DialogResult answer = DialogHost.ShowModal(form);
                    if (answer == System.Windows.Forms.DialogResult.OK)
                    {
                        settings = form.Settings;
                        break;
                    }

                    if (answer != RouteDraftForm.PickResult || form.Settings == null)
                        return;
                    settings = form.Settings;
                }

                PortRule rule;
                if (!RouteDraftOperation.PickPorts(editor, db, ObjectId.Null, out rule))
                {
                    log("\nPort pick cancelled: the port rules are unchanged.");
                    continue;
                }

                bool replaced = RoutePorts.Upsert(settings.PortRules, rule);
                log(string.Format(CultureInfo.InvariantCulture, "\nPort rule {0} for \"{1}\" (press OK in the dialog to keep it).",
                    replaced ? "replaced" : "added", rule.Pattern));
            }

            // 3. Targets.
            RouteDraftOperation.RouteTarget target;
            if (!RouteDraftOperation.AskTarget(editor, db, settings, RouteDraftOperation.MainTarget, centroid, out target))
                return;
            RouteDraftOperation.RouteTarget drainTarget = target;
            RouteDraftOperation.RouteTarget powerTarget = target;
            if (settings.DrawDrain && settings.SeparateDrainTarget
                && !RouteDraftOperation.AskTarget(editor, db, settings, "drain", centroid, out drainTarget))
                return;
            if (settings.DrawPower && settings.SeparatePowerTarget
                && !RouteDraftOperation.AskTarget(editor, db, settings, "power", centroid, out powerTarget))
                return;

            // 4. Rooms for the corridor mode, then the trees.
            int pieces;
            List<RouteDraftSet> sets = RouteDraftOperation.Build(editor, db, units, settings, target, drainTarget, powerTarget, log, out pieces);
            if (pieces == 0)
            {
                log("\nNothing to draw: every unit lies on its target.");
                return;
            }

            // 5. Preview and confirm.
            if (RouteDraftOperation.Confirm(editor, sets, units.Count) != ConfirmAnswer.Yes)
            {
                editor.WriteMessage("\nNothing was written.");
                return;
            }

            // 6. Write (one undo group), replacing earlier drafts that touch these units.
            int written;
            int erased;
            RouteDraftOperation.Write(db, editor, sets, units, log, out written, out erased);
        }

        // The selected block references (the pickfirst set when it has any).
        private static List<RouteDraftOperation.UnitRef> SelectUnits(Editor editor, Database db, Action<string> log)
        {
            PromptSelectionResult selection = editor.SelectImplied();
            List<RouteDraftOperation.UnitRef> units = selection.Status == PromptStatus.OK && selection.Value != null
                ? RouteDraftOperation.ReadUnits(db, selection.Value.GetObjectIds(), log)
                : new List<RouteDraftOperation.UnitRef>();
            if (units.Count > 0)
                return units;

            PromptSelectionOptions options = new PromptSelectionOptions
            {
                MessageForAdding = "\nSelect the indoor units (blocks): "
            };
            SelectionFilter filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "INSERT") });
            selection = editor.GetSelection(options, filter);
            if (selection.Status != PromptStatus.OK)
                return null;
            units = RouteDraftOperation.ReadUnits(db, selection.Value.GetObjectIds(), log);
            if (units.Count == 0)
                editor.WriteMessage("\nNo blocks were selected.");
            return units;
        }
    }

    // HVACROUTEDRAFT without its dialog and selection prompt (docs/PHASE2_PLAN.md section 3, step 6): reading the units,
    // the target (picked, the nearest shaft, or given), the trees, the preview with Yes/No and the writer. The command
    // and the AI bridge (propose_routes) both call it; messages go through log (the command line).
    internal static class RouteDraftOperation
    {
        internal sealed class UnitRef
        {
            public string BlockName = "";
            public Vec2 Insertion;
            public double Rotation;
            public double ScaleX = 1;
            public double ScaleY = 1;

            /// <summary>World box around what the block shows (invisible geometry left out), or null: the pipes pass beside it.</summary>
            public RouteBox Body;

            /// <summary>The block reference (the AI bridge highlights one unit of a model while its ports are picked).</summary>
            public ObjectId Id;
        }

        internal sealed class Shaft
        {
            public string Name;
            public Vec2 Centre;
        }

        /// <summary>Where a draft starts: a point, or in the line mode the trunk the units join (it starts at the point).</summary>
        internal sealed class RouteTarget
        {
            public Vec2 Point;

            /// <summary>The orthogonal trunk of the line mode, else null.</summary>
            public List<Vec2> Trunk;

            /// <summary>The picked line the trunk comes from (erased when the drafts are written), null for a drawn one.</summary>
            public ObjectId Line = ObjectId.Null;

            public static RouteTarget At(Vec2 point)
            {
                return new RouteTarget { Point = point };
            }
        }

        /// <summary>The kind of <see cref="AskTarget"/> for the target every draft shares.</summary>
        internal const string MainTarget = "main";

        internal static Vec2 Centroid(List<UnitRef> units)
        {
            return RouteDraftCore.Centroid(units.ConvertAll(u => u.Insertion));
        }

        internal static string Describe(string kind)
        {
            switch (kind)
            {
                case "drain":
                    return "Drain";
                case "power":
                    return "Power wire";
                default:
                    return "Refrigerant";
            }
        }

        internal static string CleanerCommand(string kind)
        {
            switch (kind)
            {
                case "drain":
                    return "HVACDRAIN";
                case "power":
                    return "HVACPOWERWIRE";
                default:
                    return "HVACREFRIG";
            }
        }

        /// <summary>The block references among the ids (the others are counted and reported).</summary>
        internal static List<UnitRef> ReadUnits(Database db, ObjectId[] ids, Action<string> log)
        {
            List<UnitRef> units = new List<UnitRef>();
            int others = 0;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    BlockReference block = transaction.GetObject(id, OpenMode.ForRead) as BlockReference;
                    if (block == null || block.IsErased)
                    {
                        others++;
                        continue;
                    }

                    // A dynamic block's own name is anonymous (*U12); the template name is on its dynamic definition.
                    string name = block.Name;
                    if (block.IsDynamicBlock)
                    {
                        BlockTableRecord definition = transaction.GetObject(block.DynamicBlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                        if (definition != null)
                            name = definition.Name;
                    }

                    units.Add(new UnitRef
                    {
                        BlockName = name ?? "",
                        Insertion = new Vec2(block.Position.X, block.Position.Y),
                        Rotation = block.Rotation,
                        ScaleX = block.ScaleFactors.X,
                        ScaleY = block.ScaleFactors.Y,
                        Body = BodyOf(block),
                        Id = id
                    });
                }

                transaction.Commit();
            }

            if (others > 0)
                log(string.Format(CultureInfo.CurrentCulture, "\n{0} selected object(s) were not blocks and are left out.", others));
            return units;
        }

        private static RouteBox BodyOf(BlockReference block)
        {
            double minX, maxX, minY, maxY;
            return DynamicBlockHelpers.TryGetDisplayedProjectionRange(block, Vector3d.XAxis, out minX, out maxX)
                && DynamicBlockHelpers.TryGetDisplayedProjectionRange(block, Vector3d.YAxis, out minY, out maxY)
                ? new RouteBox(minX, minY, maxX, maxY)
                : null;
        }

        /// <summary>
        /// The trees of every ticked kind (corridor mode: the HVAC-ROOM polygons near the units first), with the
        /// command-line report of each. <paramref name="pieces"/> is the number of polylines of all trees.
        /// </summary>
        internal static List<RouteDraftSet> Build(Editor editor, Database db, List<UnitRef> units, RouteDraftSettings settings,
            RouteTarget target, RouteTarget drainTarget, RouteTarget powerTarget, Action<string> log, out int pieces)
        {
            List<Vec2> insertions = units.ConvertAll(u => u.Insertion);
            List<RouteRoom> rooms = new List<RouteRoom>();
            if (settings.Mode == RouteDraftSettings.ModeCorridor)
            {
                List<Vec2> around = new List<Vec2>(insertions);
                around.Add(target.Point);
                if (settings.DrawDrain)
                    around.Add(drainTarget.Point);
                if (settings.DrawPower)
                    around.Add(powerTarget.Point);
                rooms = ReadRooms(editor, db, around, Math.Max(6000, settings.MinStub + 3000));
                if (rooms.Count == 0)
                    log("\nNo HVAC-ROOM polygons near the units (run HVACROOMS first): "
                        + "the corridor mode falls back to the wall-blind trees.");
                else
                    log(string.Format(CultureInfo.InvariantCulture,
                        "\nCorridor mode: {0} room polygon(s) near the units, {1} of them corridor or lobby.",
                        rooms.Count, rooms.FindAll(r => r.Corridor).Count));
            }

            List<RouteDraftSet> sets = new List<RouteDraftSet>();
            if (settings.DrawRefrig)
                sets.Add(BuildSet(log, "refrig", target, units, settings, rooms));
            if (settings.DrawDrain)
                sets.Add(BuildSet(log, "drain", drainTarget, units, settings, rooms));
            if (settings.DrawPower)
                sets.Add(BuildSet(log, "power", powerTarget, units, settings, rooms));

            pieces = 0;
            foreach (RouteDraftSet set in sets)
            {
                RouteDraftResult r = set.Result;
                pieces += r.Polylines.Count;
                log(string.Format(CultureInfo.InvariantCulture,
                    "\n{0}: {1} polyline(s), {2:0.0} m of pipe, farthest unit {3:0.0} m away ({4}{5}).",
                    Describe(set.Kind), r.Polylines.Count, r.TotalLength / 1000.0, Farthest(r) / 1000.0, r.ModeUsed,
                    r.CellSizeUsed > 0 ? string.Format(CultureInfo.InvariantCulture, ", {0:0} mm cells, cost {1:0}",
                        r.CellSizeUsed, r.RouteCost) : ""));
                if (r.FacingCrosses > 0)
                    log(string.Format(CultureInfo.InvariantCulture,
                        "\n  {0} pair(s) of facing units joined at one cross (at most {1:0} mm apart along the trunk; the wire ends inside each block on the cross).",
                        r.FacingCrosses, settings.CrossToleranceMm));
                foreach (string warning in r.Warnings)
                    log("\n  Warning: " + warning);
            }

            return sets;
        }

        /// <summary>The longest target-to-unit pipe of a tree (mm).</summary>
        internal static double Farthest(RouteDraftResult r)
        {
            double farthest = 0;
            foreach (double d in r.UnitPathLengths)
            {
                if (d > farthest)
                    farthest = d;
            }

            return farthest;
        }

        /// <summary>
        /// The preview (each tree in its layer colour, the root and the unit points circled; a larger red circle where a
        /// pipe does not keep the chosen direction or its full straight length) and Yes/No.
        /// </summary>
        internal static ConfirmAnswer Confirm(Editor editor, List<RouteDraftSet> sets, int units)
        {
            bool erases = sets.Exists(s => !s.Line.IsNull && s.Result.AlongTrunk);
            string message = string.Format(
                CultureInfo.InvariantCulture,
                "\nDraw {0} draft route(s) for {1} unit(s){2}? [Yes/No] <Yes>: ", sets.Count, units, erases ? " and erase the picked trunk line" : "");
            return ProposalConfirm.Ask(editor, message, preview =>
            {
                double marker = PipeTransients.ViewSize() / 60.0;
                foreach (RouteDraftSet set in sets)
                {
                    foreach (List<Vec2> line in set.Result.Polylines)
                        preview.AddPolyline(line, 0, RouteDraftWriter.ColorOf(set.Kind), 0);
                    preview.AddCircle(set.Result.Root, marker, 0, 2);
                }

                foreach (RouteDraftSet set in sets)
                {
                    foreach (Vec2 u in set.Points)
                        preview.AddCircle(u, marker / 2, 0, 7);
                    foreach (Vec2 u in set.Result.WrongPorts)
                        preview.AddCircle(u, marker * 1.5, 0, 1);
                    foreach (Vec2 u in set.Result.ShortPorts)
                        preview.AddCircle(u, marker * 1.5, 0, 1);
                }
            });
        }

        /// <summary>
        /// Writes the drafts (one undo group), replacing earlier drafts that touch an insertion point or any port of
        /// these units, that end at one of these units (also at an earlier port) or whose run had only these units
        /// (<see cref="DraftReplace.ShouldErase"/>), and reports where to run the cleaners. Returns false when nothing
        /// was written.
        /// </summary>
        internal static bool Write(Database db, Editor editor, List<RouteDraftSet> sets, List<UnitRef> units, Action<string> log,
            out int written, out int erased)
        {
            List<Vec2> touch = units.ConvertAll(u => u.Insertion);
            foreach (RouteDraftSet set in sets)
            {
                touch.AddRange(set.Points);
                foreach (Vec2 end in set.Ends)
                {
                    if (!touch.Contains(end))
                        touch.Add(end);
                }
            }
            // The handles let a new run replace the branches that end at an earlier port of the same unit.
            List<string> handles = units.ConvertAll(u => u.Id.IsNull ? "" : u.Id.Handle.ToString());
            int trunks, lockedTrunks;
            bool ok = RouteDraftWriter.Write(db, db.CurrentSpaceId, sets, touch, handles, EarlierDrafts(editor), out written, out erased,
                out trunks, out lockedTrunks);
            if (!ok)
            {
                log("\nNothing was written.");
                return false;
            }

            RefreshScreen(editor);
            log(string.Format(CultureInfo.CurrentCulture, "\nHVACROUTEDRAFT: wrote {0} polyline(s){1}.", written,
                erased > 0 ? string.Format(CultureInfo.InvariantCulture, " and replaced {0} of an earlier run", erased) : ""));
            if (trunks > 0)
                log(string.Format(CultureInfo.InvariantCulture, "\n  {0} picked trunk line(s) erased.", trunks));
            if (lockedTrunks > 0)
                log(string.Format(CultureInfo.InvariantCulture, "\n  {0} picked trunk line(s) kept: the layer is locked.", lockedTrunks));
            foreach (RouteDraftSet set in sets)
            {
                if (set.Result.Polylines.Count == 0)
                    continue;
                log(string.Format(CultureInfo.InvariantCulture,
                    "\n  Run {0} on the {1} lines and pick the root at {2:0.###},{3:0.###}.",
                    CleanerCommand(set.Kind), RouteDraftWriter.LayerOf(set.Kind), set.Result.Root.X, set.Result.Root.Y));
            }

            return true;
        }

        // Regenerate after the write so the screen shows the new drafts at once (user report 12/12: they appeared only after
        // reopening the drawing; they can lie exactly on the erased earlier drafts and the erased picked trunk line). Kept in its own
        // method (a host without the full editor, accoreconsole, may refuse it) and never allowed to stop the command.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void RefreshScreen(Editor editor)
        {
            try
            {
                editor.Regen();
                editor.UpdateScreen();
            }
            catch (System.Exception)
            {
            }
        }

        // The end points of the pipes of one kind: the unit's connection port (with the direction the pipe
        // leaves it) when the port mode asks for it and the block has a rule, else the insertion point.
        private static RouteDraftSet BuildSet(Action<string> log, string kind, RouteTarget target, List<UnitRef> units,
            RouteDraftSettings settings, List<RouteRoom> rooms)
        {
            List<Vec2> points = new List<Vec2>();
            List<Vec2> outs = new List<Vec2>();
            int viaPort = 0;
            SortedDictionary<string, int> missing = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (UnitRef u in units)
            {
                Vec2 point = u.Insertion;
                Vec2 outward = new Vec2(0, 0);
                bool wantsPort = settings.PortMode == RouteDraftSettings.PortsBlock && kind != "power";
                PortRule rule = wantsPort ? RoutePorts.Find(settings.PortRules, u.BlockName) : null;
                if (rule != null)
                {
                    bool drain = kind == "drain";
                    RoutePorts.Resolve(u.Insertion, u.Rotation, u.ScaleX, u.ScaleY,
                        drain ? rule.DrainX : rule.RefrigX, drain ? rule.DrainY : rule.RefrigY,
                        drain ? rule.DrainDir : rule.RefrigDir, out point, out outward);
                    viaPort++;
                }
                else if (wantsPort)
                {
                    int count;
                    missing.TryGetValue(u.BlockName, out count);
                    missing[u.BlockName] = count + 1;
                }

                points.Add(point);
                outs.Add(outward);
            }

            if (kind != "power" && settings.PortMode == RouteDraftSettings.PortsBlock)
            {
                log(string.Format(CultureInfo.CurrentCulture, "\n{0}: {1} of {2} unit(s) end at their {3} port.", Describe(kind), viaPort, units.Count,
                    kind == "drain" ? "drain" : "refrigerant"));
                if (missing.Count > 0)
                {
                    List<string> names = new List<string>();
                    foreach (KeyValuePair<string, int> pair in missing)
                    {
                        if (names.Count < 5)
                            names.Add(pair.Key + " x" + pair.Value);
                    }

                    log(string.Format(CultureInfo.CurrentCulture, "\n  No port rule for: {0}{1}; those end at the insertion point.",
                        string.Join(", ", names), missing.Count > names.Count ? ", ..." : ""));
                }
            }

            RouteDraftOptions options = RouteDraftOptions.From(settings);
            options.Rooms = rooms;
            options.UnitOut = outs;
            // The power wire ends inside the blocks and may run over them.
            options.UnitBodies = kind == "power" ? null : units.ConvertAll(u => u.Body);
            options.Trunk = target.Trunk;
            options.RefnetJoints = kind == "refrig";
            options.AllowUnitCross = kind == "power"; // HVACPOWERWIRE hooks both units of such a cross (06/12)
            return new RouteDraftSet
            {
                Kind = kind, Points = points, Line = target.Line, Result = RouteDraftCore.Build(target.Point, points, options)
            };
        }

        // HVAC-ROOM polygons (HVACAI_ROOM xdata) of the current space whose box meets the box around the points.
        private static List<RouteRoom> ReadRooms(Editor editor, Database db, List<Vec2> around, double margin)
        {
            List<RouteRoom> rooms = new List<RouteRoom>();
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (Vec2 p in around)
            {
                minX = Math.Min(minX, p.X);
                maxX = Math.Max(maxX, p.X);
                minY = Math.Min(minY, p.Y);
                maxY = Math.Max(maxY, p.Y);
            }

            minX -= margin;
            minY -= margin;
            maxX += margin;
            maxY += margin;

            SelectionFilter filter = new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomsSettings.XDataApp),
                new TypedValue((int)DxfCode.Start, "LWPOLYLINE")
            });
            PromptSelectionResult all = editor.SelectAll(filter);
            if (all.Status != PromptStatus.OK || all.Value == null)
                return rooms;

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in all.Value.GetObjectIds())
                {
                    Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (polyline == null || polyline.IsErased || polyline.NumberOfVertices < 3)
                        continue;

                    RoomTags.RoomTag tag = RoomTags.ParseRoom(ReadXData(polyline, UnitSettings.RoomApp));
                    if (tag == null)
                        continue;
                    RoomTags.LoadTag load = RoomTags.ParseLoad(ReadXData(polyline, UnitSettings.LoadApp));

                    RouteRoom room = new RouteRoom
                    {
                        Name = tag.Name ?? "",
                        Shaft = tag.IsShaft,
                        Corridor = !tag.IsShaft && RouteRoom.IsCorridor(tag.Name, load != null ? load.RoomType : "")
                    };
                    double rx0 = double.MaxValue, ry0 = double.MaxValue, rx1 = double.MinValue, ry1 = double.MinValue;
                    for (int i = 0; i < polyline.NumberOfVertices; i++)
                    {
                        Point2d p = polyline.GetPoint2dAt(i);
                        room.Ring.Add(new Vec2(p.X, p.Y));
                        rx0 = Math.Min(rx0, p.X);
                        rx1 = Math.Max(rx1, p.X);
                        ry0 = Math.Min(ry0, p.Y);
                        ry1 = Math.Max(ry1, p.Y);
                    }

                    if (rx1 < minX || rx0 > maxX || ry1 < minY || ry0 > maxY)
                        continue;
                    rooms.Add(room);
                }

                transaction.Commit();
            }

            return rooms;
        }

        private static IList<object> ReadXData(Entity entity, string app)
        {
            List<object> values = new List<object>();
            using (ResultBuffer buffer = entity.GetXDataForApplication(app))
            {
                if (buffer == null)
                    return values;
                foreach (TypedValue value in buffer)
                    values.Add(value.Value);
            }

            return values;
        }

        /// <summary>
        /// The connection ports of one unit model, picked on the command line: the unit block (or
        /// <paramref name="presetBlock"/> when it is not null), the refrigerant port and the direction its pipe leaves
        /// (Enter = none), the drain port (Enter = the refrigerant port and direction) and its direction. The rule's
        /// pattern is the exact block name (the dynamic definition's name of a dynamic block), offsets and directions
        /// in block coordinates. False (rule null) on Esc or a bad pick; the caller upserts the rule
        /// (<see cref="RoutePorts.Upsert"/>). Writes nothing to the drawing.
        /// </summary>
        internal static bool PickPorts(Editor editor, Database db, ObjectId presetBlock, out PortRule rule)
        {
            rule = null;
            ObjectId blockId = presetBlock;
            if (blockId.IsNull)
            {
                PromptEntityOptions options = new PromptEntityOptions("\nSelect an indoor unit block: ");
                options.SetRejectMessage("\nNot a block.");
                options.AddAllowedClass(typeof(BlockReference), false);
                PromptEntityResult picked = editor.GetEntity(options);
                if (picked.Status != PromptStatus.OK)
                    return false;
                blockId = picked.ObjectId;
            }

            List<UnitRef> read = ReadUnits(db, new[] { blockId }, text => editor.WriteMessage("{0}", text));
            if (read.Count == 0)
            {
                editor.WriteMessage("\nNot a block.");
                return false;
            }

            UnitRef unit = read[0];
            Point3d refrigUcs;
            Vec2 refrigPoint, refrigDir;
            if (!PickPort(editor, "Pick the refrigerant port", false, out refrigUcs, out refrigPoint)
                || !PickDirection(editor, refrigUcs, refrigPoint, out refrigDir))
                return false;

            Point3d drainUcs;
            Vec2 drainPoint, drainDir;
            if (!PickPort(editor, "Pick the drain port <same as refrigerant>", true, out drainUcs, out drainPoint))
                return false;
            if (double.IsNaN(drainUcs.X))
            {
                drainPoint = refrigPoint;
                drainDir = refrigDir;
            }
            else if (!PickDirection(editor, drainUcs, drainPoint, out drainDir))
            {
                return false;
            }

            PortRule built = RoutePorts.FromWorld(unit.BlockName, unit.Insertion, unit.Rotation, unit.ScaleX, unit.ScaleY,
                refrigPoint, refrigDir, drainPoint, drainDir);
            string error;
            if (!built.IsValid(out error))
            {
                editor.WriteMessage("\n" + error);
                return false;
            }

            rule = built;
            editor.WriteMessage(string.Format(CultureInfo.InvariantCulture,
                "\nPorts of \"{0}\" (block coordinates): refrigerant {1:0.###},{2:0.###} leaves {3}; drain {4:0.###},{5:0.###} leaves {6}.",
                rule.Pattern, rule.RefrigX, rule.RefrigY, rule.RefrigDir.Length > 0 ? rule.RefrigDir : "(none)",
                rule.DrainX, rule.DrainY, rule.DrainDir.Length > 0 ? rule.DrainDir : "(none)"));
            return true;
        }

        // One port point (UCS value for the rubber band, WCS for the rule). With allowNone, Enter answers true with a
        // NaN UCS point.
        private static bool PickPort(Editor editor, string prompt, bool allowNone, out Point3d ucs, out Vec2 world)
        {
            ucs = new Point3d(double.NaN, double.NaN, double.NaN);
            world = new Vec2(0, 0);
            PromptPointOptions options = new PromptPointOptions("\n" + prompt + ": ");
            options.AllowNone = allowNone;
            PromptPointResult result = editor.GetPoint(options);
            if (allowNone && result.Status == PromptStatus.None)
                return true;
            if (result.Status != PromptStatus.OK)
                return false;

            ucs = result.Value;
            Point3d wcs = result.Value.TransformBy(editor.CurrentUserCoordinateSystem);
            world = new Vec2(wcs.X, wcs.Y);
            return true;
        }

        // The way the pipe leaves a port, as a world vector from the port (zero on Enter or the same point).
        private static bool PickDirection(Editor editor, Point3d portUcs, Vec2 portWorld, out Vec2 direction)
        {
            direction = new Vec2(0, 0);
            PromptPointOptions options = new PromptPointOptions("\nPick a point in the direction the pipe leaves <none>: ");
            options.AllowNone = true;
            options.UseBasePoint = true;
            options.BasePoint = portUcs;
            options.UseDashedLine = true;
            PromptPointResult result = editor.GetPoint(options);
            if (result.Status == PromptStatus.None)
                return true;
            if (result.Status != PromptStatus.OK)
                return false;

            Point3d wcs = result.Value.TransformBy(editor.CurrentUserCoordinateSystem);
            direction = new Vec2(wcs.X - portWorld.X, wcs.Y - portWorld.Y);
            return true;
        }

        /// <summary>What <see cref="AskTarget"/> asks for, without the keywords.</summary>
        internal static string TargetPrompt(RouteDraftSettings settings, string kind)
        {
            if (settings.Mode == RouteDraftSettings.ModeLine)
                return kind == "drain" ? "Pick the drain trunk line near its drain point"
                    : kind == "power" ? "Pick the power trunk line near its supply end"
                    : "Pick the trunk line near its riser or outdoor-unit end";
            return kind == "drain" ? "Pick the drain target"
                : kind == "power" ? "Pick the power supply point"
                : "Pick the riser or outdoor-unit connection point";
        }

        /// <summary>The target of one kind (or of all): a point or the nearest shaft, in the line mode a picked or drawn trunk. False on Esc.</summary>
        internal static bool AskTarget(Editor editor, Database db, RouteDraftSettings settings, string kind, Vec2 centroid, out RouteTarget target)
        {
            target = null;
            string prompt = TargetPrompt(settings, kind);
            if (settings.Mode == RouteDraftSettings.ModeLine)
                return PickTrunk(editor, db, prompt, out target);
            Vec2 point;
            if (!PickTarget(editor, db, prompt, centroid, out point))
                return false;
            target = RouteTarget.At(point);
            return true;
        }

        // ---- the trunk of the line mode

        private static bool PickTrunk(Editor editor, Database db, string prompt, out RouteTarget target)
        {
            target = null;
            while (true)
            {
                PromptEntityOptions options = new PromptEntityOptions("\n" + prompt + " (it is erased) or [Draw]: ", "Draw")
                {
                    AllowNone = false
                };
                options.SetRejectMessage("\nSelect a line or a polyline.");
                options.AddAllowedClass(typeof(Line), true);
                options.AddAllowedClass(typeof(Polyline), true);
                PromptEntityResult picked = editor.GetEntity(options);
                if (picked.Status == PromptStatus.Keyword)
                    return DrawTrunk(editor, out target);
                if (picked.Status == PromptStatus.Error)
                    continue;     // nothing under the pick box
                if (picked.Status != PromptStatus.OK)
                    return false;

                double moved = 0;
                string error;
                List<Vec2> vertices = LineVertices(db, picked.ObjectId, out error);
                List<Vec2> trunk = error != null ? null : RouteTrunk.Prepare(
                    RouteTrunk.FromEndNear(vertices, HvacPipeSizeCommand.PickedPointOnCurve(db, editor, picked)), out moved, out error);
                if (trunk == null)
                {
                    editor.WriteMessage("\n" + error);
                    continue;
                }

                if (moved > 0.5)
                    editor.WriteMessage(string.Format(CultureInfo.InvariantCulture,
                        "\nThe trunk is made exactly horizontal / vertical (moved up to {0:0} mm).", moved));
                target = new RouteTarget { Point = trunk[0], Trunk = trunk, Line = picked.ObjectId };
                return true;
            }
        }

        private static List<Vec2> LineVertices(Database db, ObjectId id, out string error)
        {
            error = null;
            List<Vec2> vertices = new List<Vec2>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                DBObject entity = transaction.GetObject(id, OpenMode.ForRead);
                Line line = entity as Line;
                Polyline polyline = entity as Polyline;
                if (line != null)
                {
                    vertices.Add(new Vec2(line.StartPoint.X, line.StartPoint.Y));
                    vertices.Add(new Vec2(line.EndPoint.X, line.EndPoint.Y));
                }
                else if (polyline != null)
                {
                    if (polyline.Closed)
                        error = "The polyline is closed; the trunk must be an open line.";
                    else if (polyline.HasBulges)
                        error = "The polyline has arcs; the trunk must have straight segments only.";
                    for (int i = 0; i < polyline.NumberOfVertices; i++)
                    {
                        Point3d p = polyline.GetPoint3dAt(i);
                        vertices.Add(new Vec2(p.X, p.Y));
                    }
                }

                // ZWCAD: without it the drafts written later were undone as soon as a dialog opened (HVACREFRIG, 12/12; docs/TESTING.md)
                transaction.Commit();
            }

            return vertices;
        }

        // The trunk point by point from the target; each point is moved onto the horizontal or vertical through the last one.
        private static bool DrawTrunk(Editor editor, out RouteTarget target)
        {
            target = null;
            Matrix3d ucs = editor.CurrentUserCoordinateSystem;
            PromptPointResult first = editor.GetPoint(new PromptPointOptions("\nStart of the trunk, at the riser or outdoor unit: "));
            if (first.Status != PromptStatus.OK)
                return false;
            Point3d start = first.Value.TransformBy(ucs);
            List<Vec2> points = new List<Vec2> { new Vec2(start.X, start.Y) };
            List<Vec2> trunk;
            using (TrunkPreview preview = new TrunkPreview(editor, points))
            {
                while (true)
                {
                    Vec2 last = points[points.Count - 1];
                    PromptPointOptions next = new PromptPointOptions(points.Count > 1
                        ? "\nNext point of the trunk (Enter to finish) or [Undo]: " : "\nNext point of the trunk or [Undo]: ", "Undo")
                    {
                        UseBasePoint = true, BasePoint = new Point3d(last.X, last.Y, start.Z).TransformBy(ucs.Inverse()), UseDashedLine = true,
                        AllowNone = true
                    };
                    PromptPointResult picked;
                    preview.Begin(ucs);
                    try
                    {
                        picked = editor.GetPoint(next);
                    }
                    finally
                    {
                        preview.End();
                    }

                    if (picked.Status == PromptStatus.Keyword)
                    {
                        if (points.Count > 1)
                            points.RemoveAt(points.Count - 1);
                        else
                            editor.WriteMessage("\nOnly the start point is left; Esc cancels the command.");
                        continue;
                    }

                    double moved;
                    string error;
                    if (picked.Status == PromptStatus.None)
                    {
                        trunk = RouteTrunk.Prepare(points, out moved, out error);
                        if (trunk != null)
                            break;
                        editor.WriteMessage("\n" + error);
                        continue;
                    }

                    if (picked.Status != PromptStatus.OK)
                        return false;
                    Point3d world = picked.Value.TransformBy(ucs);
                    points.Add(RouteTrunk.Straight(last, new Vec2(world.X, world.Y)));
                    if (RouteTrunk.Prepare(points, out moved, out error) == null)
                    {
                        points.RemoveAt(points.Count - 1);
                        editor.WriteMessage("\n" + error + " The point is left out.");
                    }
                }
            }

            target = new RouteTarget { Point = trunk[0], Trunk = trunk };
            return true;
        }

        // Shows the trunk through the picked points and the cursor while GetPoint waits. A failure here must never stop the user picking.
        private sealed class TrunkPreview : IDisposable
        {
            private readonly Editor _editor;
            private readonly List<Vec2> _points;
            private readonly PipeTransients _shown = new PipeTransients();
            private OrthoCursor _cursor;
            private bool _attached;

            public TrunkPreview(Editor editor, List<Vec2> points)
            {
                _editor = editor;
                _points = points;
            }

            public void Begin(Matrix3d ucs)
            {
                _cursor = new OrthoCursor(ucs);
                _editor.PointMonitor += OnPointMonitor;
                _attached = true;
                Show(null);
            }

            public void End()
            {
                if (_attached)
                    _editor.PointMonitor -= OnPointMonitor;
                _attached = false;
                _shown.Clear();
            }

            private void OnPointMonitor(object sender, PointMonitorEventArgs e)
            {
                try
                {
                    if (!e.Context.PointComputed)
                        return;
                    Vec2 last = _points[_points.Count - 1];
                    Show(RouteTrunk.Straight(last, _cursor.At(e, last)));
                }
                catch (System.Exception)
                {
                    _shown.Clear();
                }
            }

            private void Show(Vec2? cursor)
            {
                try
                {
                    _shown.Clear();
                    List<Vec2> points = new List<Vec2>(_points);
                    if (cursor.HasValue)
                        points.Add(cursor.Value);
                    if (points.Count > 1)
                        _shown.AddPolyline(points, 0, 2, 0);
                    _shown.AddCircle(points[0], PipeTransients.ViewSize() / 60.0, 0, 2);
                }
                catch (System.Exception)
                {
                    _shown.Clear();
                }
            }

            public void Dispose()
            {
                End();
                _shown.Dispose();
            }
        }

        /// <summary>The target point, or the centre of the shaft nearest to the units when the user types Shaft.</summary>
        private static bool PickTarget(Editor editor, Database db, string prompt, Vec2 centroid, out Vec2 target)
        {
            target = new Vec2(0, 0);
            while (true)
            {
                PromptPointOptions options = new PromptPointOptions("\n" + prompt + " or [Shaft]: ");
                options.Keywords.Add("Shaft");
                options.AllowNone = false;
                PromptPointResult result = editor.GetPoint(options);
                if (result.Status == PromptStatus.Keyword)
                {
                    if (!NearestShaft(editor, db, centroid, text => editor.WriteMessage("{0}", text), out target))
                    {
                        editor.WriteMessage("\nNo shafts found. Run HVACROOMS first, or pick the point.");
                        continue;
                    }

                    return true;
                }

                if (result.Status != PromptStatus.OK)
                    return false;

                Point3d wcs = result.Value.TransformBy(editor.CurrentUserCoordinateSystem);
                target = new Vec2(wcs.X, wcs.Y);
                return true;
            }
        }

        /// <summary>
        /// The centre of the HVACROOMS shaft nearest to <paramref name="centroid"/>, after listing every shaft; false (and
        /// nothing written) when the drawing has no shaft.
        /// </summary>
        internal static bool NearestShaft(Editor editor, Database db, Vec2 centroid, Action<string> log, out Vec2 target)
        {
            target = new Vec2(0, 0);
            List<Shaft> shafts = ReadShafts(editor, db);
            if (shafts.Count == 0)
                return false;

            List<Vec2> centres = shafts.ConvertAll(s => s.Centre);
            int nearest = RouteDraftCore.NearestIndex(centroid, centres);
            for (int i = 0; i < shafts.Count; i++)
            {
                log(string.Format(CultureInfo.InvariantCulture,
                    "\n  {0}{1}: {2:0.###},{3:0.###}", i == nearest ? "> " : "  ",
                    string.IsNullOrWhiteSpace(shafts[i].Name) ? "shaft " + (i + 1) : shafts[i].Name,
                    shafts[i].Centre.X, shafts[i].Centre.Y));
            }

            target = shafts[nearest].Centre;
            log("\nUsing the centre of the shaft nearest to the units (>).");
            return true;
        }

        // Shaft outlines written by HVACROOMS: closed polylines with HVACAI_ROOM xdata of kind "shaft".
        private static List<Shaft> ReadShafts(Editor editor, Database db)
        {
            List<Shaft> shafts = new List<Shaft>();
            SelectionFilter filter = new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomsSettings.XDataApp),
                new TypedValue((int)DxfCode.Start, "LWPOLYLINE")
            });
            PromptSelectionResult all = editor.SelectAll(filter);
            if (all.Status != PromptStatus.OK || all.Value == null)
                return shafts;

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in all.Value.GetObjectIds())
                {
                    Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (polyline == null || polyline.IsErased || polyline.NumberOfVertices < 3)
                        continue;

                    string kind = null;
                    string name = "";
                    using (ResultBuffer data = polyline.GetXDataForApplication(RoomsSettings.XDataApp))
                    {
                        if (data == null)
                            continue;
                        // [1001 app][1000 id][1000 kind][1000 name][1040 area]
                        int text = 0;
                        foreach (TypedValue value in data)
                        {
                            if (value.TypeCode != (int)DxfCode.ExtendedDataAsciiString)
                                continue;
                            text++;
                            if (text == 2)
                                kind = value.Value as string;
                            else if (text == 3)
                                name = value.Value as string ?? "";
                        }
                    }

                    if (!string.Equals(kind, "shaft", StringComparison.Ordinal))
                        continue;

                    List<Vec2> ring = new List<Vec2>();
                    for (int i = 0; i < polyline.NumberOfVertices; i++)
                    {
                        Point2d p = polyline.GetPoint2dAt(i);
                        ring.Add(new Vec2(p.X, p.Y));
                    }

                    shafts.Add(new Shaft { Name = name, Centre = RouteDraftCore.PolygonCentre(ring) });
                }

                transaction.Commit();
            }

            return shafts;
        }

        private static List<ObjectId> EarlierDrafts(Editor editor)
        {
            SelectionFilter filter = new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RouteDraftSettings.XDataApp)
            });
            PromptSelectionResult all = editor.SelectAll(filter);
            return all.Status == PromptStatus.OK && all.Value != null
                ? new List<ObjectId>(all.Value.GetObjectIds())
                : new List<ObjectId>();
        }
    }
}
