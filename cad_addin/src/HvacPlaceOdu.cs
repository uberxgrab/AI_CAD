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
using HvacAiCadAddin.Units;
using HvacAiCadAddin.Vrv;

namespace HvacAiCadAddin.Commands
{
    // HVACPLACEODU: chooses and places the outdoor unit (Daikin VRV IV, template block ODU-n HP) of one
    // VRV system. The user selects the indoor units of the system (any floors; pickfirst works), the
    // command reads each unit's capacity (HVACAI_PLACED data, "n kW" in the block name, or an equipment
    // label), sums the Daikin indexes and proposes the smallest HP that covers the total (HVACREFRIG's
    // rule; the connection ratio should be 50-130 %). The dialog lets the user change the HP, the model
    // text and the label height. Above 24 HP the outdoor unit is the template's combination of 2 or 3 module
    // blocks side by side (OduCombinations, up to 60 HP). The user then picks the insertion point (roof or
    // terrace) and, with the Rotate keyword, rotates the unit by 90 degrees; a transient outline previews it.
    // On Yes the blocks and one MText label "ODU-n HP / sigma index / ratio" are written in one undo group,
    // tagged HVACAI_ODU. The Replace keyword replaces an outdoor unit this command wrote earlier, all its
    // modules and its label, by picking any module. A total above
    // the largest outdoor unit is reported with a proposal for splitting the units into several
    // systems; nothing is split automatically. Nothing is changed before Yes. Local indoor units (IU-CAS, IU-, IDU-...) take the local
    // mode instead (LocalOduRun below): one outdoor unit each, by picks or along a line.
    public class HvacPlaceOduCommand
    {
        [CommandMethod("HVACPLACEODU", CommandFlags.UsePickSet)]
        public void HvacPlaceOdu()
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
                document.Editor.WriteMessage("\nHVACPLACEODU stopped: " + ex.Message);
            }
        }

        private static void Run(Document document)
        {
            Database db = document.Database;
            Editor editor = document.Editor;

            // 1. The indoor units of one system.
            List<ObjectId> ids = SelectBlocks(editor, "\nSelect the indoor units of one VRV system: ");
            if (ids == null || ids.Count == 0)
                return;

            // local indoor units (IU-..., IDU-...) go to the local mode: one outdoor unit each (step U4c)
            if (LocalOduRun.TryRun(db, editor, ids))
                return;

            IndoorReadResult read = VrvUnitReader.Read(db, ids);
            foreach (string skipped in read.Skipped)
                editor.WriteMessage("\nSkipped " + skipped + ".");
            if (read.Units.Count == 0)
            {
                editor.WriteMessage("\nNo indoor unit with a readable capacity was selected.");
                return;
            }

            OduPlan overview = OduPlanner.Plan(read.Units, 0);
            editor.WriteMessage("\nHVACPLACEODU: {0} indoor units, {1}.", read.Units.Count, OduPlanner.IndoorText(overview));
            if (overview.OverLargest)
                ReportSplit(editor, read.Units, VrvTables.OduIndex(OduCombinations.LargestHp));

            // 2. The template (for the block and the layers), then the dialog.
            string error;
            TemplateSource template = null;
            string templatePath = TemplateLocator.GetTemplatePath(editor, false);
            if (templatePath != null)
                template = TemplateSource.TryOpen(templatePath, out error);
            else
                editor.WriteMessage("\nTemplate drawing not selected: a simple block is drawn if the ODU block is missing.");

            try
            {
                Dictionary<int, OduBlockChoice> cache = new Dictionary<int, OduBlockChoice>();
                Func<string, bool> has = name => (template != null && template.HasBlock(name)) || DatabaseHasBlock(db, name);
                Func<int, OduBlockChoice> resolve = hp =>
                {
                    OduBlockChoice choice;
                    if (!cache.TryGetValue(hp, out choice))
                    {
                        choice = OduPlanner.ResolveBlock(hp, has);
                        cache[hp] = choice;
                    }

                    return choice;
                };

                OduSettings settings;
                OduPlan plan;
                List<OduBlockChoice> blocks;
                using (OduForm form = new OduForm(read.Units, resolve))
                {
                    if (DialogHost.ShowModal(form) != System.Windows.Forms.DialogResult.OK)
                        return;
                    settings = form.Settings;
                    plan = form.Plan;
                    blocks = form.Blocks;
                }

                foreach (string warning in plan.Warnings)
                    editor.WriteMessage("\nWarning: " + warning);
                foreach (string warning in OduPlanner.BlockWarnings(blocks))
                    editor.WriteMessage("\nWarning: " + warning);
                foreach (string note in plan.Notes)
                    editor.WriteMessage("\nNote: " + note);

                // 3. Insertion point and rotation, preview, confirmation.
                OduLayout layout = OduCombinations.Layout(plan.Modules);
                editor.WriteMessage("\nOutdoor unit {0}: {1}; indoor units {2}.",
                    plan.DisplayName, OduPlanner.OutdoorText(plan), OduPlanner.IndoorText(plan));
                ObjectId replaceId = ObjectId.Null;
                double rotation = 0;
                bool haveDefault = false;
                Vec2 defaultPoint = new Vec2(0, 0);
                Vec2 at;

                while (true)
                {
                    PromptPointOptions options = new PromptPointOptions(string.Format(CultureInfo.InvariantCulture,
                        "\nInsertion point of {0} (middle of {1} top edge) [Rotate90/Replace]{2}: ",
                        plan.DisplayName, layout.Modules.Count > 1 ? "the whole" : "its", haveDefault ? " <keep position>" : ""));
                    editor.WriteMessage("\nRotation now " + (rotation * 180 / Math.PI).ToString("0", CultureInfo.InvariantCulture) + " degrees.");
                    options.Keywords.Add("Rotate90");
                    options.Keywords.Add("Replace");
                    options.AllowNone = haveDefault;
                    PromptPointResult picked = editor.GetPoint(options);
                    if (picked.Status == PromptStatus.Keyword)
                    {
                        if (picked.StringResult == "Rotate90")
                        {
                            rotation = NormalizeAngle(rotation + Math.PI / 2);
                        }
                        else
                        {
                            // a failed pick keeps what was chosen before
                            ObjectId earlierId;
                            Vec2 earlierPoint;
                            double earlierRotation;
                            if (PickEarlier(editor, db, out earlierId, out earlierPoint, out earlierRotation))
                            {
                                replaceId = earlierId;
                                defaultPoint = earlierPoint;
                                rotation = earlierRotation;
                                haveDefault = true;
                                editor.WriteMessage("\nThe outdoor unit will be replaced.");
                            }
                        }

                        continue;
                    }

                    if (picked.Status == PromptStatus.None && haveDefault)
                    {
                        at = defaultPoint;
                        break;
                    }

                    if (picked.Status != PromptStatus.OK)
                    {
                        editor.WriteMessage("\nNothing was written.");
                        return;
                    }

                    Point3d wcs = picked.Value.TransformBy(editor.CurrentUserCoordinateSystem);
                    at = new Vec2(wcs.X, wcs.Y);
                    break;
                }

                string label = OduPlanner.LabelText(plan, settings.ModelText);
                bool write = false;
                while (true)
                {
                    using (PipeTransients preview = new PipeTransients())
                    {
                        short colour = plan.RatioOutside || blocks.Exists(b => b.Substitute) ? (short)1 : (short)4;
                        foreach (OduModule module in layout.Modules)
                        {
                            double x, y;
                            OduLayout.ToWorld(at.X, at.Y, rotation, module.OffsetX, 0, out x, out y);
                            double[][] corners = OduPlanner.Corners(x, y, rotation, module.Width, module.Height);
                            Outline outline = new Outline { Closed = true };
                            foreach (double[] corner in corners)
                                outline.Add(new Vec2(corner[0], corner[1]));
                            preview.AddOutline(outline, 0, colour, 0);
                            preview.AddPolyline(new[] { new Vec2(corners[0][0], corners[0][1]), new Vec2(corners[2][0], corners[2][1]) }, 0, colour, 0);
                            preview.AddPolyline(new[] { new Vec2(corners[1][0], corners[1][1]), new Vec2(corners[3][0], corners[3][1]) }, 0, colour, 0);
                        }

                        if (settings.WriteLabel)
                        {
                            double localX, localY, x, y;
                            layout.LabelOffset(0, out localX, out localY);
                            OduLayout.ToWorld(at.X, at.Y, rotation, localX, localY, out x, out y);
                            preview.AddText(new Vec2(x, y),
                                plan.DisplayName + "  " + plan.Ratio.ToString("0", CultureInfo.InvariantCulture) + " %",
                                settings.TextHeight, colour, 0);
                        }

                        PromptKeywordOptions confirm = new PromptKeywordOptions(string.Format(CultureInfo.InvariantCulture,
                            "\n{0} outdoor unit {1} ({2} indoor units, index {3}, ratio {4:0} %)? [Yes/No/Rotate90] <Yes>: ",
                            replaceId.IsNull ? "Place" : "Replace", plan.DisplayName, plan.UnitCount, plan.IndoorTotal, plan.Ratio));
                        confirm.Keywords.Add("Yes");
                        confirm.Keywords.Add("No");
                        confirm.Keywords.Add("Rotate90");
                        confirm.Keywords.Default = "Yes";
                        confirm.AllowNone = true;
                        PromptResult answer = editor.GetKeywords(confirm);
                        if (answer.Status == PromptStatus.OK && answer.StringResult == "Rotate90")
                        {
                            rotation = NormalizeAngle(rotation + Math.PI / 2);
                            continue;
                        }

                        write = answer.Status == PromptStatus.None
                            || (answer.Status == PromptStatus.OK && answer.StringResult == "Yes");
                        break;
                    }
                }

                if (!write)
                {
                    editor.WriteMessage("\nNothing was written.");
                    return;
                }

                // 4. Write in one undo group.
                OduWriteResult result = OduWriter.Write(db, db.CurrentSpaceId, new OduWriteRequest
                {
                    Blocks = blocks,
                    X = at.X,
                    Y = at.Y,
                    Rotation = rotation,
                    Plan = plan,
                    LabelText = label,
                    WriteLabel = settings.WriteLabel,
                    TextHeight = settings.TextHeight,
                    ReplaceId = replaceId
                }, template);

                foreach (string note in result.Notes)
                    editor.WriteMessage("\nNote: " + note);
                editor.WriteMessage("\nHVACPLACEODU: {0} {1} on {2} (blocks {3}; handles {4}), indoor index {5} of {6}, ratio {7:0} %.",
                    result.Replaced ? "replaced with" : "placed", plan.DisplayName, OduSettings.UnitLayer,
                    OduPlanner.BlockNames(blocks), string.Join(" ", result.Handles), plan.IndoorTotal, plan.OduIndex, plan.Ratio);
                editor.WriteMessage("\nUse this ODU's HP in HVACREFRIG (Outdoor unit) and HVACRISER (pick it, any module).");
            }
            finally
            {
                if (template != null)
                    template.Dispose();
            }
        }

        private static double NormalizeAngle(double angle)
        {
            while (angle >= 2 * Math.PI - 1e-9)
                angle -= 2 * Math.PI;
            return angle;
        }

        // The pickfirst set or a new selection, blocks only.
        internal static List<ObjectId> SelectBlocks(Editor editor, string message)
        {
            List<ObjectId> ids = new List<ObjectId>();
            PromptSelectionResult implied = editor.SelectImplied();
            if (implied.Status == PromptStatus.OK && implied.Value != null)
                ids.AddRange(implied.Value.GetObjectIds());
            if (ids.Count == 0)
            {
                PromptSelectionOptions options = new PromptSelectionOptions { MessageForAdding = message };
                SelectionFilter filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "INSERT") });
                PromptSelectionResult selected = editor.GetSelection(options, filter);
                if (selected.Status != PromptStatus.OK || selected.Value == null)
                    return null;
                ids.AddRange(selected.Value.GetObjectIds());
            }

            return ids;
        }

        internal static bool DatabaseHasBlock(Database db, string name)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                bool found = table.Has(name);
                transaction.Commit();
                return found;
            }
        }

        // Picks an outdoor unit this command wrote earlier (any module); the base point of the whole unit and its
        // rotation become the defaults.
        private static bool PickEarlier(Editor editor, Database db, out ObjectId id, out Vec2 position, out double rotation)
        {
            id = ObjectId.Null;
            position = new Vec2(0, 0);
            rotation = 0;
            PromptEntityOptions options = new PromptEntityOptions("\nSelect the outdoor unit to replace: ");
            options.SetRejectMessage("\nNot a block.");
            options.AddAllowedClass(typeof(BlockReference), true);
            PromptEntityResult picked = editor.GetEntity(options);
            if (picked.Status != PromptStatus.OK)
                return false;

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockReference block = transaction.GetObject(picked.ObjectId, OpenMode.ForRead) as BlockReference;
                bool tagged = block != null && VrvUnitReader.HasApp(block, OduSettings.OduApp);
                if (tagged)
                {
                    id = picked.ObjectId;
                    position = new Vec2(block.Position.X, block.Position.Y);
                    rotation = block.Rotation;
                    OduModulePart part = OduWriter.ReadPart(block);
                    if (part != null)
                    {
                        double x, y;
                        OduReplace.BasePoint(part, out x, out y);
                        position = new Vec2(x, y);
                    }
                }

                transaction.Commit();
                if (!tagged)
                    editor.WriteMessage("\nThat block has no HVACAI_ODU data (it was not placed by HVACPLACEODU).");
                return tagged;
            }
        }

        // Prints the systems the units could be split into.
        private static void ReportSplit(Editor editor, IList<OduIndoorUnit> units, int maxIndex)
        {
            List<List<int>> groups = OduPlanner.SplitProposal(units, maxIndex);
            editor.WriteMessage(
                "\nThe indoor total is above the largest outdoor unit. Proposal: split into {0} systems and run HVACPLACEODU once per system:",
                groups.Count);
            for (int g = 0; g < groups.Count; g++)
            {
                List<OduIndoorUnit> members = groups[g].ConvertAll(position => units[position]);
                OduPlan sub = OduPlanner.Plan(members, 0);
                editor.WriteMessage(string.Format(CultureInfo.InvariantCulture,
                    "\n  System {0}: {1} units, {2}, {3}, {4} ({5:0} %). Handles: {6}",
                    g + 1, members.Count, OduPlanner.IndoorText(sub), sub.DisplayName, OduPlanner.OutdoorText(sub), sub.Ratio,
                    string.Join(" ", members.ConvertAll(unit => unit.Handle))));
            }
        }
    }

    internal sealed class LocalIndoor
    {
        public string Handle;
        public string BlockName;
        public UnitFamily Family;
        public UnitModel Model;
    }

    // HVACPLACEODU, local mode (unit-families plan step U4c): the selection holds local indoor units (IU-CAS, IU-, IU-Ap tran, IU-TU DUNG,
    // the local wall unit, IDU-). Each gets its own outdoor unit by LocalOutdoor.Pair (plan-view blocks), either by one pick per unit
    // (the centre of the outdoor unit; Rotate90) or spaced along a picked line / polyline (the width of the outdoor unit plus the clearance
    // setting, 300 mm by default, in the order of the selection). The settings (clearance, heat pump, label) are those of HVACPLACEODU; the
    // writer and the HVACAI_ODU tag are the VRV ones (HP 0, the handle of the indoor unit as a last value). One undo group, Yes / No first.
    internal static class LocalOduRun
    {
        /// <summary>False when the selection holds no local indoor unit: the VRV flow goes on unchanged.</summary>
        internal static bool TryRun(Database db, Editor editor, IList<ObjectId> ids)
        {
            List<LocalIndoor> units = new List<LocalIndoor>();
            int others = 0;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    if (id.IsNull || id.IsErased)
                        continue;
                    BlockReference block = transaction.GetObject(id, OpenMode.ForRead) as BlockReference;
                    if (block == null || block is Table || VrvUnitReader.HasApp(block, OduSettings.OduApp))
                        continue;
                    IList<object> placed = VrvUnitReader.ReadValues(block, IndoorCapacity.PlacedApp);
                    double kw = placed.Count >= 4 && placed[3] is double ? (double)placed[3] : 0;
                    string name = VrvUnitReader.EffectiveName(transaction, block);
                    UnitFamily family;
                    UnitModel model = LocalOutdoorLayout.Identify(name, kw, out family);
                    if (model == null)
                        others++;
                    else
                        units.Add(new LocalIndoor { Handle = block.Handle.ToString(), BlockName = name, Family = family, Model = model });
                }

                transaction.Commit();
            }

            if (units.Count == 0)
                return false;
            Run(db, editor, units, others);
            return true;
        }

        private static string Kw(UnitModel model)
        {
            return model.Kw.ToString("0.0#", CultureInfo.InvariantCulture) + " kW";
        }

        private static void Run(Database db, Editor editor, List<LocalIndoor> units, int others)
        {
            OduSettings settings = OduSettingsStore.Load();
            editor.WriteMessage("\nHVACPLACEODU (local): {0} local indoor units.", units.Count);
            if (others > 0)
                editor.WriteMessage("\nIgnored {0} selected blocks that are not local indoor units.", others);

            // 1. How to place them.
            string mode = "Picks";
            while (true)
            {
                PromptKeywordOptions options = new PromptKeywordOptions(
                    "\nPlace the outdoor units" + (settings.HeatPump ? " (heat pump)" : ""));
                options.Keywords.Add("Picks");
                options.Keywords.Add("Line");
                options.Keywords.Add("HeatPump");
                options.Keywords.Default = "Picks";
                options.AllowNone = true;
                PromptResult answer = editor.GetKeywords(options);
                if (answer.Status == PromptStatus.None)
                    break;
                if (answer.Status != PromptStatus.OK)
                {
                    editor.WriteMessage("\nNothing was written.");
                    return;
                }

                if (answer.StringResult == "HeatPump")
                {
                    settings.HeatPump = !settings.HeatPump;
                    continue;
                }

                mode = answer.StringResult;
                break;
            }

            // 2. The outdoor unit of each indoor unit.
            List<OutdoorPair> pairs = new List<OutdoorPair>();
            List<LocalIndoor> served = new List<LocalIndoor>();
            foreach (LocalIndoor unit in units)
            {
                OutdoorPair pair = LocalOutdoor.Pair(unit.Family, unit.Model, settings.HeatPump);
                if (!string.IsNullOrEmpty(pair.Warning))
                    editor.WriteMessage("\nWarning: " + unit.BlockName + " " + Kw(unit.Model) + ": " + pair.Warning);
                if (pair.BlockName == null)
                    continue;
                pairs.Add(pair);
                served.Add(unit);
            }

            if (served.Count == 0)
            {
                editor.WriteMessage("\nNo outdoor unit for the selected indoor units. Nothing was written.");
                return;
            }

            string error;
            TemplateSource template = null;
            string templatePath = TemplateLocator.GetTemplatePath(editor, false);
            if (templatePath != null)
                template = TemplateSource.TryOpen(templatePath, out error);
            else
                editor.WriteMessage("\nTemplate drawing not selected: a simple block is drawn if an OU block is missing.");
            try
            {
                // 3. Size of each outdoor block (template first, then the drawing) and the positions.
                List<double[]> boxes = new List<double[]>();
                foreach (OutdoorPair pair in pairs)
                    boxes.Add((template != null ? BlockBox(template.SideDatabase, pair.BlockName) : null) ?? BlockBox(db, pair.BlockName) ?? new[] { -465.0, -766.0, 465.0, 0.0 });

                List<OutdoorSpot> spots = mode == "Line" ? SpotsAlongLine(db, editor, settings, boxes) : SpotsByPicks(editor, served, pairs);
                if (spots == null)
                {
                    editor.WriteMessage("\nNothing was written.");
                    return;
                }

                int beyond = spots.FindAll(s => s.Beyond).Count;
                if (beyond > 0)
                    editor.WriteMessage("\nWarning: {0} outdoor units lie beyond the end of the line (it was extended).", beyond);

                // 4. Preview and confirm.
                bool write;
                using (PipeTransients preview = new PipeTransients())
                {
                    for (int i = 0; i < spots.Count; i++)
                    {
                        double[][] corners = Corners(spots[i], boxes[i]);
                        Outline outline = new Outline { Closed = true };
                        foreach (double[] corner in corners)
                            outline.Add(new Vec2(corner[0], corner[1]));
                        preview.AddOutline(outline, 0, 4, 0);
                    }

                    PromptKeywordOptions confirm = new PromptKeywordOptions(string.Format(CultureInfo.InvariantCulture,
                        "\nPlace {0} outdoor units ({1}) [Yes/No] <Yes>: ", spots.Count, mode == "Line" ? "along the line" : "by picks"));
                    confirm.Keywords.Add("Yes");
                    confirm.Keywords.Add("No");
                    confirm.Keywords.Default = "Yes";
                    confirm.AllowNone = true;
                    PromptResult answer = editor.GetKeywords(confirm);
                    write = answer.Status == PromptStatus.None || (answer.Status == PromptStatus.OK && answer.StringResult == "Yes");
                }

                if (!write)
                {
                    editor.WriteMessage("\nNothing was written.");
                    return;
                }

                // 5. Write, one undo group (the command).
                for (int i = 0; i < spots.Count; i++)
                {
                    OutdoorPair pair = pairs[i];
                    LocalIndoor unit = served[i];
                    double[] box = boxes[i];
                    double cx = (box[0] + box[2]) / 2, cy = (box[1] + box[3]) / 2;
                    double cos = Math.Cos(spots[i].Angle), sin = Math.Sin(spots[i].Angle);
                    OduPlan plan = new OduPlan { UnitCount = 1, BlockName = pair.BlockName };
                    bool has = (template != null && template.HasBlock(pair.BlockName)) || HvacPlaceOduCommand.DatabaseHasBlock(db, pair.BlockName);
                    OduWriteResult result = OduWriter.Write(db, db.CurrentSpaceId, new OduWriteRequest
                    {
                        Blocks = new[] { new OduBlockChoice { BlockName = pair.BlockName, Fallback = !has } },
                        X = spots[i].X - (cx * cos - cy * sin),
                        Y = spots[i].Y - (cx * sin + cy * cos),
                        Rotation = spots[i].Angle,
                        Plan = plan,
                        LabelText = pair.BlockName + "\\P" + unit.BlockName + " " + Kw(unit.Model),
                        WriteLabel = settings.WriteLabel,
                        TextHeight = settings.TextHeight,
                        LinkedHandle = unit.Handle
                    }, template);
                    foreach (string note in result.Notes)
                        editor.WriteMessage("\nNote: " + note);
                    editor.WriteMessage("\nHVACPLACEODU: {0} for {1} {2} on {3} (handle {4}).", pair.BlockName, unit.BlockName, Kw(unit.Model), OduSettings.UnitLayer, result.Handle);
                }

                OduSettingsStore.Save(settings);
            }
            finally
            {
                if (template != null)
                    template.Dispose();
            }
        }

        private static List<OutdoorSpot> SpotsByPicks(Editor editor, List<LocalIndoor> units, List<OutdoorPair> pairs)
        {
            List<OutdoorSpot> spots = new List<OutdoorSpot>();
            double rotation = 0;
            for (int i = 0; i < units.Count; i++)
            {
                while (true)
                {
                    PromptPointOptions options = new PromptPointOptions(string.Format(CultureInfo.InvariantCulture,
                        "\nCentre of the outdoor unit {0} for {1} {2} ({3}/{4}) [Rotate90]: ", pairs[i].BlockName, units[i].BlockName, Kw(units[i].Model), i + 1, units.Count));
                    options.Keywords.Add("Rotate90");
                    PromptPointResult picked = editor.GetPoint(options);
                    if (picked.Status == PromptStatus.Keyword)
                    {
                        rotation += Math.PI / 2;
                        if (rotation > Math.PI * 2 - 1e-9)
                            rotation -= Math.PI * 2;
                        continue;
                    }

                    if (picked.Status != PromptStatus.OK)
                        return null;
                    Point3d wcs = picked.Value.TransformBy(editor.CurrentUserCoordinateSystem);
                    spots.Add(new OutdoorSpot { X = wcs.X, Y = wcs.Y, Angle = rotation });
                    break;
                }
            }

            return spots;
        }

        private static List<OutdoorSpot> SpotsAlongLine(Database db, Editor editor, OduSettings settings, List<double[]> boxes)
        {
            PromptEntityOptions pick = new PromptEntityOptions("\nPick the line or polyline the outdoor units stand along: ");
            pick.SetRejectMessage("\nSelect a line or a polyline.");
            pick.AddAllowedClass(typeof(Line), true);
            pick.AddAllowedClass(typeof(Autodesk.AutoCAD.DatabaseServices.Polyline), true);
            PromptEntityResult picked = editor.GetEntity(pick);
            if (picked.Status != PromptStatus.OK)
                return null;
            List<double[]> path = new List<double[]>();
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                DBObject entity = transaction.GetObject(picked.ObjectId, OpenMode.ForRead);
                Line line = entity as Line;
                Autodesk.AutoCAD.DatabaseServices.Polyline polyline = entity as Autodesk.AutoCAD.DatabaseServices.Polyline;
                if (line != null)
                {
                    path.Add(new[] { line.StartPoint.X, line.StartPoint.Y });
                    path.Add(new[] { line.EndPoint.X, line.EndPoint.Y });
                }
                else if (polyline != null)
                {
                    for (int i = 0; i < polyline.NumberOfVertices; i++)
                    {
                        Point2d point = polyline.GetPoint2dAt(i);
                        path.Add(new[] { point.X, point.Y });
                    }

                    if (polyline.Closed && path.Count > 1)
                        path.Add(new[] { path[0][0], path[0][1] });
                }

                transaction.Commit();
            }

            PromptDoubleOptions clearance = new PromptDoubleOptions("\nClearance between the outdoor units (mm): ");
            clearance.AllowNegative = false;
            clearance.AllowNone = true;
            clearance.DefaultValue = settings.LocalClearance;
            clearance.UseDefaultValue = true;
            PromptDoubleResult value = editor.GetDouble(clearance);
            if (value.Status == PromptStatus.OK)
            {
                double old = settings.LocalClearance;
                settings.LocalClearance = value.Value;
                string error;
                if (!settings.IsValid(out error))
                {
                    editor.WriteMessage("\n" + error);
                    settings.LocalClearance = old;
                }
            }
            else if (value.Status != PromptStatus.None)
            {
                return null;
            }

            List<double> widths = boxes.ConvertAll(b => b[2] - b[0]);
            List<OutdoorSpot> spots = LocalOutdoorLayout.AlongPath(path, widths, settings.LocalClearance);
            return spots.Count == widths.Count ? spots : null;
        }

        // Corners of the block's bounding box at a spot (the box centre on the spot, the block rotated by the spot's angle).
        private static double[][] Corners(OutdoorSpot spot, double[] box)
        {
            double cx = (box[0] + box[2]) / 2, cy = (box[1] + box[3]) / 2;
            double cos = Math.Cos(spot.Angle), sin = Math.Sin(spot.Angle);
            double[][] local =
            {
                new[] { box[0] - cx, box[1] - cy }, new[] { box[2] - cx, box[1] - cy }, new[] { box[2] - cx, box[3] - cy }, new[] { box[0] - cx, box[3] - cy }
            };
            double[][] result = new double[4][];
            for (int i = 0; i < 4; i++)
                result[i] = new[] { spot.X + local[i][0] * cos - local[i][1] * sin, spot.Y + local[i][0] * sin + local[i][1] * cos };
            return result;
        }

        // minX, minY, maxX, maxY of a block definition in block coordinates; null when the block is missing or empty.
        private static double[] BlockBox(Database source, string name)
        {
            double[] box = { double.MaxValue, double.MaxValue, double.MinValue, double.MinValue };
            bool any = false;
            using (Transaction transaction = source.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(source.BlockTableId, OpenMode.ForRead);
                if (!table.Has(name))
                    return null;
                BlockTableRecord record = (BlockTableRecord)transaction.GetObject(table[name], OpenMode.ForRead);
                foreach (ObjectId id in record)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null)
                        continue;
                    try
                    {
                        Extents3d extents = entity.GeometricExtents;
                        box[0] = Math.Min(box[0], extents.MinPoint.X);
                        box[1] = Math.Min(box[1], extents.MinPoint.Y);
                        box[2] = Math.Max(box[2], extents.MaxPoint.X);
                        box[3] = Math.Max(box[3], extents.MaxPoint.Y);
                        any = true;
                    }
                    catch (System.Exception)
                    {
                    }
                }

                transaction.Commit();
            }

            return any ? box : null;
        }
    }
}
