using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Risers;
using HvacAiCadAddin.Vrv;

namespace HvacAiCadAddin.Commands
{
    internal sealed class MepRiserWriteOptions
    {
        public double TextHeight = 150;
        public double ScheduleX;
        public double ScheduleY;
    }

    internal sealed class MepRiserWriteResult
    {
        public bool Ok;
        public string Error = "";
        public int Blocks;
        public int Ducts;
        public int Pipes;
        public int Labels;
        /// <summary>True when the schedule is an AutoCAD table, false when it is an MText.</summary>
        public bool UsedTable;
        public readonly List<string> Notes = new List<string>();
    }

    // Writes the HVACMEPRISER plan (docs/MEP_RISER_PLAN.md): per riser and floor one block on the system layer (REC-UP, a dynamic
    // block inserted at scale 1 and then given Distance1 / Distance2, or c-sec scaled to the outside diameter), a size label per
    // floor and a schedule table on HVAC-RISER. Every block carries the xdata
    //   [1001 HVACAI_MEPRISER][1000 system code][1000 size text][1040 segment length mm][1070 floor index][1000 floor name][1000 riser id]
    // which HVACQTO reads (step R3) and HVACMEPRISER reads back to find the risers already drawn. The labels and the schedule carry
    // [1001 HVACAI_MEPRISERTXT][1000 riser id or "SCHEDULE"][1000 floor name]. The blocks and layers are imported from the template
    // when the drawing lacks them. The caller owns the undo group (the command is one).
    internal static class MepRiserWriter
    {
        internal const string TextApp = "HVACAI_MEPRISERTXT";
        internal const string DuctBlock = "REC-UP";
        internal const string PipeBlock = "c-sec";
        internal static readonly string[] ScheduleHeader = { "Riser", "System", "Floor", "Size", "Length (mm)", "Demand", "Cumulative" };

        internal static MepRiserWriteResult Write(Database db, MepRiserPlan plan, MepRiserWriteOptions options,
            Func<TemplateSource> template, Action<string> log)
        {
            MepRiserWriteResult result = new MepRiserWriteResult();
            if (plan.Blocks.Count == 0)
            {
                result.Error = "There is nothing to draw.";
                return result;
            }

            // 1. The blocks.
            List<string> needed = new List<string>();
            if (plan.Blocks.Any(b => !b.IsCircle))
                needed.Add(DuctBlock);
            if (plan.Blocks.Any(b => b.IsCircle))
                needed.Add(PipeBlock);
            List<string> absent = needed.Where(n => !HasBlock(db, n)).ToList();
            if (absent.Count > 0)
            {
                TemplateSource source = template == null ? null : template();
                if (source == null)
                {
                    result.Error = "The block " + string.Join(", ", absent) + " is not in the drawing and the template is unavailable.";
                    return result;
                }

                List<string> missing;
                source.ImportBlocks(db, absent, out missing);
                if (missing.Count > 0)
                {
                    result.Error = "The block " + string.Join(", ", missing) + " is in neither the drawing nor the template.";
                    return result;
                }

                log("\nImported " + string.Join(", ", absent) + " from the template.");
            }

            // 2. The layers: the system layer of a duct riser, the size layer of a pipe riser (EIA_1 <type> DN<n>), the label layer.
            Dictionary<MepRiserBlock, string> layerOf = new Dictionary<MepRiserBlock, string>();
            Dictionary<string, string> pipeLayers = new Dictionary<string, string>();
            foreach (MepRiserBlock block in plan.Blocks)
            {
                string layer;
                string key = block.Kind + "|" + block.PipeSize;
                if (!block.IsCircle)
                {
                    layer = DuctLayerOf(plan, block);
                    string error;
                    if (!DuctBlockLibrary.EnsureLayer(db, layer, template == null ? null : template(), out error))
                    {
                        result.Error = error;
                        return result;
                    }
                }
                else if (!pipeLayers.TryGetValue(key, out layer))
                {
                    string note;
                    string error;
                    if (!PipeDrawingLibrary.EnsureLayer(db, block.Kind, block.PipeSize, template, out layer, out note, out error))
                    {
                        result.Error = error;
                        return result;
                    }

                    if (note != null)
                        log("\n" + note);
                    pipeLayers[key] = layer;
                }

                layerOf[block] = layer;
            }

            string labelLayer = LabelLayerOf(plan);
            string labelNote;
            string labelError;
            if (!PipeDrawingLibrary.EnsureNamedLayer(db, labelLayer, template, out labelNote, out labelError))
            {
                result.Notes.Add(labelError + " The labels and the schedule go on " + RiserSettings.Layer + ".");
                labelLayer = RiserSettings.Layer;
            }
            else if (labelNote != null)
            {
                log("\n" + labelNote);
            }

            ObjectId textStyle = PipeDrawingLibrary.FindTextStyle(db, RefrigSizeWriter.TemplateLabelStyle);

            // 3. The drawing, in one transaction.
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                VrvUnitReader.EnsureLayer(transaction, db, RiserSettings.Layer, RiserSettings.LayerColor);
                VrvUnitReader.EnsureRegApp(transaction, db, MepRiserOperation.App);
                VrvUnitReader.EnsureRegApp(transaction, db, TextApp);
                BlockTable blocks = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                LayerTable layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

                foreach (MepRiserBlock block in plan.Blocks)
                {
                    BlockReference reference = new BlockReference(new Point3d(block.X, block.Y, 0),
                        blocks[block.IsCircle ? PipeBlock : DuctBlock]);
                    reference.SetDatabaseDefaults(db);
                    reference.LayerId = layers[layerOf[block]];
                    if (block.IsCircle)
                    {
                        reference.ScaleFactors = new Scale3d(block.Diameter, block.Diameter, block.Diameter);
                    }
                    else
                    {
                        reference.Rotation = block.RotationDeg * Math.PI / 180.0;
                        reference.ScaleFactors = new Scale3d(1, block.ScaleY, 1);
                    }

                    space.AppendEntity(reference);
                    transaction.AddNewlyCreatedDBObject(reference, true);
                    if (!block.IsCircle)
                    {
                        // A dynamic property is only honoured once the reference is in the database.
                        if (!DynamicBlockHelpers.TrySetDistancePropertyValue(reference, "Distance1", block.Distance1, null, false)
                            || !DynamicBlockHelpers.TrySetDistancePropertyValue(reference, "Distance2", block.Distance2, null, false))
                        {
                            result.Notes.Add("Distance1 / Distance2 of " + block.Id + " on " + block.FloorName + " could not be set.");
                        }

                        result.Ducts++;
                    }
                    else
                    {
                        result.Pipes++;
                    }

                    using (ResultBuffer tag = new ResultBuffer(
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, MepRiserOperation.App),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, block.Code),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, block.SizeText),
                        new TypedValue((int)DxfCode.ExtendedDataReal, block.LengthMm),
                        new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)block.Floor),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, block.FloorName),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, block.Id)))
                    {
                        reference.XData = tag;
                    }

                    result.Blocks++;
                }

                // A size label per riser and floor, in a column right of the floor's risers.
                int floors = plan.Blocks.Max(b => b.Floor) + 1;
                for (int k = 0; k < floors; k++)
                {
                    List<MepRiserBlock> onFloor = plan.Blocks.Where(b => b.Floor == k).OrderBy(b => b.Spec).ToList();
                    if (onFloor.Count == 0)
                        continue;
                    double right = onFloor.Max(b => b.Footprint.CenterX + Math.Max(b.Footprint.Width, b.Footprint.Depth) / 2.0);
                    double top = onFloor[0].Footprint.CenterY;
                    for (int i = 0; i < onFloor.Count; i++)
                    {
                        MepRiserBlock block = onFloor[i];
                        MText label = new MText();
                        label.SetDatabaseDefaults(db);
                        label.LayerId = layers[labelLayer];
                        if (!textStyle.IsNull)
                            label.TextStyleId = textStyle;
                        label.TextHeight = options.TextHeight;
                        label.Attachment = AttachmentPoint.MiddleLeft;
                        label.Location = new Point3d(right + options.TextHeight, top - i * options.TextHeight * 1.6, 0);
                        label.Contents = block.Id + " " + block.SizeText + " (" + block.CumulativeText + ")";
                        space.AppendEntity(label);
                        transaction.AddNewlyCreatedDBObject(label, true);
                        TagText(label, block.Id, block.FloorName);
                        result.Labels++;
                    }
                }

                // The schedule.
                List<string[]> rows = ScheduleRows(plan);
                Entity schedule = null;
                try
                {
                    schedule = BuildTable(db, rows, options);
                    result.UsedTable = true;
                }
                catch (System.Exception ex)
                {
                    result.Notes.Add("The schedule table could not be made (" + ex.Message + "); an MText is used.");
                }

                if (schedule == null)
                    schedule = BuildMText(db, rows, options);
                schedule.LayerId = layers[RiserSettings.Layer];
                space.AppendEntity(schedule);
                transaction.AddNewlyCreatedDBObject(schedule, true);
                TagText(schedule, "SCHEDULE", "");

                transaction.Commit();
            }

            result.Ok = true;
            return result;
        }

        internal static List<string[]> ScheduleRows(MepRiserPlan plan)
        {
            List<string[]> rows = new List<string[]>();
            foreach (MepRiserBlock block in plan.Blocks.OrderBy(b => b.Spec).ThenBy(b => b.Floor))
            {
                rows.Add(new[]
                {
                    block.Id, block.Code, block.FloorName, block.SizeText,
                    block.LengthMm.ToString("0.##", CultureInfo.InvariantCulture), block.DemandText, block.CumulativeText
                });
            }

            return rows;
        }

        internal static bool HasBlock(Database db, string name)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                bool has = table.Has(name);
                transaction.Commit();
                return has;
            }
        }

        private static string DuctLayerOf(MepRiserPlan plan, MepRiserBlock block)
        {
            return plan.DuctLayers.Count > block.Spec ? plan.DuctLayers[block.Spec] : "EIA_1 SUPPLY AIR";
        }

        private static string LabelLayerOf(MepRiserPlan plan)
        {
            switch (plan.Kind)
            {
                case MepRiserKind.Duct: return DuctLineWriteExtras.LabelLayer;
                case MepRiserKind.Water: return WaterSizeOperation.LabelLayer;
                default: return new DrainSettings().LabelLayer;
            }
        }

        private static void TagText(Entity entity, string id, string floor)
        {
            using (ResultBuffer tag = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, TextApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, id),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, floor)))
            {
                entity.XData = tag;
            }
        }

        private static Table BuildTable(Database db, List<string[]> rows, MepRiserWriteOptions options)
        {
            int columns = ScheduleHeader.Length;
            Table table = new Table();
            try
            {
                table.SetDatabaseDefaults(db);
                table.TableStyle = db.Tablestyle;
                table.SetSize(rows.Count + 2, columns);
                table.Position = new Point3d(options.ScheduleX, options.ScheduleY, 0);
                table.SetRowHeight(options.TextHeight * 2);
                double[] widths = new double[columns];
                for (int c = 0; c < columns; c++)
                    widths[c] = ScheduleHeader[c].Length;
                foreach (string[] row in rows)
                {
                    for (int c = 0; c < columns; c++)
                        widths[c] = Math.Max(widths[c], row[c].Length);
                }

                for (int c = 0; c < columns; c++)
                    table.Columns[c].Width = (widths[c] + 3) * options.TextHeight * 0.75;

                table.MergeCells(CellRange.Create(table, 0, 0, 0, columns - 1));
                table.Cells[0, 0].TextString = "RISER SCHEDULE (HVACMEPRISER)";
                for (int c = 0; c < columns; c++)
                    table.Cells[1, c].TextString = ScheduleHeader[c];
                for (int r = 0; r < rows.Count; r++)
                {
                    for (int c = 0; c < columns; c++)
                        table.Cells[r + 2, c].TextString = rows[r][c];
                }

                for (int r = 0; r < rows.Count + 2; r++)
                {
                    for (int c = 0; c < columns; c++)
                        table.Cells[r, c].TextHeight = options.TextHeight;
                }

                table.GenerateLayout();
                return table;
            }
            catch
            {
                table.Dispose();
                throw;
            }
        }

        private static MText BuildMText(Database db, List<string[]> rows, MepRiserWriteOptions options)
        {
            System.Text.StringBuilder text = new System.Text.StringBuilder();
            text.Append("RISER SCHEDULE (HVACMEPRISER)");
            text.Append("\\P").Append(string.Join(" | ", ScheduleHeader));
            foreach (string[] row in rows)
                text.Append("\\P").Append(string.Join(" | ", row));
            MText mtext = new MText();
            mtext.SetDatabaseDefaults(db);
            mtext.TextHeight = options.TextHeight;
            mtext.Attachment = AttachmentPoint.TopLeft;
            mtext.Location = new Point3d(options.ScheduleX, options.ScheduleY, 0);
            mtext.Contents = text.ToString();
            return mtext;
        }
    }

    // HVACRISER option (step R3): gas and liquid of a floor as two touching c-sec blocks. Kept here, not in RiserWriter, because it needs the
    // template and the HVACMEPRISER block and xdata knowledge. Each block carries HVACAI_RISER (a rerun replaces it) and HVACAI_MEPRISER
    // [code GAS/LIQ][outside diameter text][segment length = floor height][floor order][floor name][name-GAS / name-LIQ] for HVACQTO.
    internal static class RiserCsec
    {
        /// <summary>The drawer, or null (with a note) when the c-sec block is in neither the drawing nor the template.</summary>
        internal static CsecDrawer Create(Database db, RiserPlan plan, RiserSettings settings, Func<TemplateSource> template, RiserWriteResult result)
        {
            if (!Prepare(db, template, result))
                return null;
            Dictionary<string, string> pairLayer = Layers(db, plan, template, result);
            return (database, transaction, space, riserPlan, floor, writeResult) =>
            {
                string layer;
                if (!pairLayer.TryGetValue(floor.Pair.Key, out layer))
                    return false;
                VrvUnitReader.EnsureRegApp(transaction, database, MepRiserOperation.App);
                BlockTable blocks = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForRead);
                double gasX, liquidX;
                MepRiserLayout.RefrigPair(floor.Pair.Gas, floor.Pair.Liquid, floor.X, floor.Y, out gasX, out liquidX);
                WriteOne(database, transaction, space, blocks, layer, riserPlan, settings, floor, "GAS", floor.Pair.Gas, gasX);
                WriteOne(database, transaction, space, blocks, layer, riserPlan, settings, floor, "LIQ", floor.Pair.Liquid, liquidX);
                writeResult.Csec += 2;
                return true;
            };
        }

        // The c-sec block must be in the drawing (imported from the template when absent); false (and a note) when it cannot be.
        private static bool Prepare(Database db, Func<TemplateSource> template, RiserWriteResult result)
        {
            if (MepRiserWriter.HasBlock(db, MepRiserWriter.PipeBlock))
                return true;
            TemplateSource source = template == null ? null : template();
            List<string> missing = new List<string>();
            if (source != null)
                source.ImportBlocks(db, new[] { MepRiserWriter.PipeBlock }, out missing);
            if (source != null && missing.Count == 0)
            {
                result.Notes.Add("Imported the block " + MepRiserWriter.PipeBlock + " from the template.");
                return true;
            }

            result.Notes.Add("The block " + MepRiserWriter.PipeBlock + " is in neither the drawing nor the template: the markers are drawn as circles.");
            return false;
        }

        // The layer of each pair (the template's RP layer, imported when absent); the riser layer when the template has none.
        private static Dictionary<string, string> Layers(Database db, RiserPlan plan, Func<TemplateSource> template, RiserWriteResult result)
        {
            Dictionary<string, string> layers = new Dictionary<string, string>();
            foreach (RiserFloor floor in plan.Floors)
            {
                if (!floor.HasPair || layers.ContainsKey(floor.Pair.Key))
                    continue;
                string text = RefrigCatalog.TextFor(floor.Pair);
                string layer = RiserSettings.Layer;
                string note = null;
                string error = null;
                if (text != null && PipeDrawingLibrary.EnsureLayer(db, PipeKind.Refrigerant, text, template, out layer, out note, out error))
                {
                    if (note != null)
                        result.Notes.Add(note);
                }
                else
                {
                    layer = RiserSettings.Layer;
                    result.Notes.Add("No layer for " + floor.Pair + (error == null ? "" : " (" + error + ")") + ": its c-sec blocks go on " + layer + ".");
                }

                layers[floor.Pair.Key] = layer;
            }

            return layers;
        }

        private static void WriteOne(Database db, Transaction transaction, BlockTableRecord space, BlockTable blocks, string layer,
            RiserPlan plan, RiserSettings settings, RiserFloor floor, string code, double diameter, double x)
        {
            BlockReference reference = new BlockReference(new Point3d(x, floor.Y, 0), blocks[MepRiserWriter.PipeBlock]);
            reference.SetDatabaseDefaults(db);
            reference.Layer = layer;
            reference.ScaleFactors = new Scale3d(diameter, diameter, diameter);
            space.AppendEntity(reference);
            transaction.AddNewlyCreatedDBObject(reference, true);
            using (ResultBuffer tag = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RiserSettings.RiserApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, plan.Name),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, floor.Name),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)floor.Order),
                new TypedValue((int)DxfCode.ExtendedDataInteger32, floor.FloorIndex),
                new TypedValue((int)DxfCode.ExtendedDataInteger32, floor.Cumulative),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, PairText(floor)),
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, MepRiserOperation.App),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, code),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, diameter.ToString("0.0", CultureInfo.InvariantCulture)),
                new TypedValue((int)DxfCode.ExtendedDataReal, settings.FloorHeight),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)floor.Order),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, floor.Name),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, plan.Name + (code == "GAS" ? "-GAS" : "-LIQ"))))
            {
                reference.XData = tag;
            }
        }

        private static string PairText(RiserFloor floor)
        {
            return floor.Pair.Gas.ToString("0.0", CultureInfo.InvariantCulture) + "/" + floor.Pair.Liquid.ToString("0.0", CultureInfo.InvariantCulture);
        }
    }
}
