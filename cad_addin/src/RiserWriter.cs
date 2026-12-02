using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using HvacAiCadAddin.Commands;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Risers;

namespace HvacAiCadAddin.Vrv
{
    internal sealed class RiserWriteResult
    {
        public int Markers;
        /// <summary>Gas / liquid c-sec blocks drawn by the c-sec option.</summary>
        public int Csec;
        public int Erased;
        /// <summary>True when the schedule is an AutoCAD table, false when it is an MText.</summary>
        public bool UsedTable;
        public readonly List<string> Notes = new List<string>();
    }

    // Writes the HVACRISER result in one transaction (one undo group): per floor a circle and an MText on
    // HVAC-RISER at the floor's riser point, and the schedule (a Table, or an MText when a table cannot be
    // made) at the picked point. All are tagged HVACAI_RISER: [1001][1000 riser name][1000 floor]
    // [1070 floor order][1071 floor index][1071 cumulative index][1000 gas/liquid text]; the schedule has
    // floor "SCHEDULE" and order -1. Entities of the same riser name that an earlier run wrote are erased
    // first, wherever they are in the space. With settings.CsecPair a floor that has a pipe pair gets two c-sec blocks (gas, liquid:
    // touching, scale = outside diameter, layer of the pair) instead of the circle; each carries HVACAI_RISER (replaced on a rerun)
    // and HVACAI_MEPRISER [code GAS/LIQ][size text][segment length = floor height][floor order][floor name][name-GAS/-LIQ], so
    // that HVACQTO counts them as copper riser lengths.
    internal static class RiserWriter
    {
        internal static RiserWriteResult Write(
            Database db, ObjectId spaceId, RiserPlan plan, RiserSettings settings, double scheduleX, double scheduleY,
            Func<TemplateSource> template = null)
        {
            RiserWriteResult result = new RiserWriteResult();
            bool csec = settings.CsecPair && PrepareCsec(db, template, result);
            Dictionary<string, string> pairLayer = csec ? CsecLayers(db, plan, template, result) : null;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                VrvUnitReader.EnsureLayer(transaction, db, RiserSettings.Layer, RiserSettings.LayerColor);
                VrvUnitReader.EnsureRegApp(transaction, db, RiserSettings.RiserApp);
                if (csec)
                    VrvUnitReader.EnsureRegApp(transaction, db, MepRiserOperation.App);
                BlockTable blockTable = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForWrite);

                result.Erased = EraseEarlier(transaction, space, plan.Name);

                foreach (RiserFloor floor in plan.Floors)
                {
                    if (csec && floor.HasPair)
                    {
                        string layer = pairLayer[floor.Pair.Key];
                        double gasX, liquidX;
                        MepRiserLayout.RefrigPair(floor.Pair.Gas, floor.Pair.Liquid, floor.X, floor.Y, out gasX, out liquidX);
                        WriteCsec(db, transaction, space, blockTable, layer, plan, settings, floor, "GAS", floor.Pair.Gas, gasX);
                        WriteCsec(db, transaction, space, blockTable, layer, plan, settings, floor, "LIQ", floor.Pair.Liquid, liquidX);
                        result.Csec += 2;
                    }
                    else
                    {
                        Circle marker = new Circle(new Point3d(floor.X, floor.Y, 0), Vector3d.ZAxis, settings.MarkerRadius);
                        marker.SetDatabaseDefaults(db);
                        marker.Layer = RiserSettings.Layer;
                        space.AppendEntity(marker);
                        transaction.AddNewlyCreatedDBObject(marker, true);
                        Tag(marker, plan, floor.Name, floor.Order, floor.FloorIndex, floor.Cumulative, floor.HasPair ? PlainPair(floor) : "-");
                    }


                    MText text = new MText();
                    text.SetDatabaseDefaults(db);
                    text.Layer = RiserSettings.Layer;
                    text.TextHeight = settings.TextHeight;
                    text.Attachment = AttachmentPoint.MiddleLeft;
                    text.Location = new Point3d(floor.X + settings.MarkerRadius + settings.TextHeight * 0.5, floor.Y, 0);
                    text.Contents = plan.MarkerText(floor);
                    space.AppendEntity(text);
                    transaction.AddNewlyCreatedDBObject(text, true);
                    Tag(text, plan, floor.Name, floor.Order, floor.FloorIndex, floor.Cumulative, floor.HasPair ? PlainPair(floor) : "-");
                    result.Markers++;
                }

                Entity schedule = null;
                try
                {
                    schedule = BuildTable(db, plan, settings, scheduleX, scheduleY);
                    result.UsedTable = true;
                }
                catch (System.Exception ex)
                {
                    result.Notes.Add("The schedule table could not be made (" + ex.Message + "); an MText is used.");
                }

                if (schedule == null)
                    schedule = BuildMText(db, plan, settings, scheduleX, scheduleY);

                schedule.Layer = RiserSettings.Layer;
                space.AppendEntity(schedule);
                transaction.AddNewlyCreatedDBObject(schedule, true);
                RiserFloor last = plan.Floors[plan.Floors.Count - 1];
                Tag(schedule, plan, "SCHEDULE", -1, plan.TotalIndex, plan.TotalIndex, PlainPair(last));

                transaction.Commit();
            }

            return result;
        }

        // The c-sec block must be in the drawing (imported from the template when absent); false (and a note) when it cannot be.
        private static bool PrepareCsec(Database db, Func<TemplateSource> template, RiserWriteResult result)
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
        private static Dictionary<string, string> CsecLayers(Database db, RiserPlan plan, Func<TemplateSource> template, RiserWriteResult result)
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

        private static void WriteCsec(Database db, Transaction transaction, BlockTableRecord space, BlockTable blocks, string layer,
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
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, PlainPair(floor)),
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

        private static string PlainPair(RiserFloor floor)
        {
            return floor.HasPair
                ? floor.Pair.Gas.ToString("0.0", CultureInfo.InvariantCulture) + "/"
                    + floor.Pair.Liquid.ToString("0.0", CultureInfo.InvariantCulture)
                : "-";
        }

        private static void Tag(Entity entity, RiserPlan plan, string floor, int order, int floorIndex, int cumulative, string pair)
        {
            using (ResultBuffer tag = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RiserSettings.RiserApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, plan.Name),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, floor),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)order),
                new TypedValue((int)DxfCode.ExtendedDataInteger32, floorIndex),
                new TypedValue((int)DxfCode.ExtendedDataInteger32, cumulative),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, pair)))
            {
                entity.XData = tag;
            }
        }

        private static Table BuildTable(Database db, RiserPlan plan, RiserSettings settings, double x, double y)
        {
            List<string[]> rows = plan.ScheduleRows();
            int columns = RiserPlan.ScheduleHeader.Length;
            Table table = new Table();
            try
            {
                table.SetDatabaseDefaults(db);
                table.TableStyle = db.Tablestyle;
                table.SetSize(rows.Count + 2, columns);
                table.Position = new Point3d(x, y, 0);

                double rowHeight = settings.TextHeight * 2;
                table.SetRowHeight(rowHeight);
                double[] widths = new double[columns];
                for (int c = 0; c < columns; c++)
                    widths[c] = RiserPlan.ScheduleHeader[c].Length;
                foreach (string[] row in rows)
                {
                    for (int c = 0; c < columns; c++)
                        widths[c] = Math.Max(widths[c], row[c].Length);
                }

                for (int c = 0; c < columns; c++)
                    table.Columns[c].Width = (widths[c] + 3) * settings.TextHeight * 0.75;

                table.MergeCells(CellRange.Create(table, 0, 0, 0, columns - 1));
                table.Cells[0, 0].TextString = plan.ScheduleTitle;
                for (int c = 0; c < columns; c++)
                    table.Cells[1, c].TextString = RiserPlan.ScheduleHeader[c];
                for (int r = 0; r < rows.Count; r++)
                {
                    for (int c = 0; c < columns; c++)
                        table.Cells[r + 2, c].TextString = rows[r][c];
                }

                for (int r = 0; r < rows.Count + 2; r++)
                {
                    for (int c = 0; c < columns; c++)
                        table.Cells[r, c].TextHeight = settings.TextHeight;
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

        private static MText BuildMText(Database db, RiserPlan plan, RiserSettings settings, double x, double y)
        {
            System.Text.StringBuilder text = new System.Text.StringBuilder();
            text.Append(plan.ScheduleTitle);
            text.Append("\\P").Append(string.Join(" | ", RiserPlan.ScheduleHeader));
            foreach (string[] row in plan.ScheduleRows())
                text.Append("\\P").Append(string.Join(" | ", row));
            MText mtext = new MText();
            mtext.SetDatabaseDefaults(db);
            mtext.TextHeight = settings.TextHeight;
            mtext.Attachment = AttachmentPoint.TopLeft;
            mtext.Location = new Point3d(x, y, 0);
            mtext.Contents = text.ToString();
            return mtext;
        }

        // Erases circles, texts and tables tagged HVACAI_RISER with this riser name.
        private static int EraseEarlier(Transaction transaction, BlockTableRecord space, string name)
        {
            int erased = 0;
            foreach (ObjectId id in space)
            {
                string dxf = id.ObjectClass.DxfName;
                if (dxf != "CIRCLE" && dxf != "MTEXT" && dxf != "ACAD_TABLE" && dxf != "INSERT")
                    continue;
                Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null || entity.IsErased)
                    continue;
                IList<object> values = VrvUnitReader.ReadValues(entity, RiserSettings.RiserApp);
                if (values.Count < 2 || !string.Equals(values[1] as string, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                entity.UpgradeOpen();
                entity.Erase();
                erased++;
            }

            return erased;
        }
    }
}
