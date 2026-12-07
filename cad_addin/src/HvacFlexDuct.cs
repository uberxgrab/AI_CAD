using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Units;

namespace HvacAiCadAddin.Commands
{
    // HVACFLEXDUCT (docs/AI_EDIT_FLEX_PLAN.md, step P2): draws one flexible duct as the zigzag symbol of the template samples (FlexDuctCore, the
    // same code the unit placement uses). Picks: the start (a box outlet, a VCD, a duct end; osnap as the user sets it), then the end (the diffuser)
    // or [Bend] for one bend point first; then the diameter, whose default comes from a `VCD D250` block picked at either end (the template's
    // diffusers carry no neck size), else from a flexible duct picked at the start, else the last value of the session (250 mm at first). The layer
    // is the air layer (EIA_1 SUPPLY AIR / RETURN AIR ...) of the object picked at the start, else at the end, else asked [Supply/Return].
    // The duct is tagged HVACAI_UNITPART [room][unit][flex][x<n>] like a flexible duct of an assembly, so HVACQTO counts it by the distance
    // between its ends; when a picked object belongs to a unit (its assembly part or the unit itself) the duct joins that unit's assembly
    // (moves with it, a draft in an open HVACLOADUNITS review), else room "" and unit 0. Lengths over 3000 mm or under 300 mm are drawn with a
    // warning. One undo group. Test mode: HVACAI_TEST_SETTINGS\HVACFLEXDUCT.settings replaces the picks (FlexDuctInput).
    public class HvacFlexDuctCommand
    {
        /// <summary>How far (mm) from a picked point an object still counts as the one picked (as AssemblyExtractor.FlexEndTol).</summary>
        private const double PickTolerance = AssemblyExtractor.FlexEndTol;

        private static double _lastDiameter = FlexDuctCore.DefaultDiameter;

        [CommandMethod("HVACFLEXDUCT", CommandFlags.Modal)]
        public void HvacFlexDuct()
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
                document.Editor.WriteMessage("\nHVACFLEXDUCT stopped: " + ex.Message);
            }
        }

        // What is at a picked point: a block or polyline of model space, with its unit tag when it has one.
        private sealed class Picked
        {
            public string Name = "";
            public string Layer = "";
            public double Diameter;
            public bool Draft;
            public string RoomId;
            public int Unit;
            public string RoomKey;

            public bool InUnit { get { return RoomId != null; } }
        }

        private static void Run(Document document)
        {
            Editor editor = document.Editor;
            Database db = document.Database;
            FlexDuctInput input = TestMode.Enabled ? TestMode.LoadSettings("HVACFLEXDUCT.settings", FlexDuctInput.Parse, (FlexDuctInput)null) : null;

            double[] start, end, bend = null;
            if (input != null && input.Start != null && input.End != null)
            {
                start = input.Start;
                end = input.End;
                bend = input.Bend;
                TestMode.Log("HVACFLEXDUCT settings: start, end" + (bend != null ? ", bend" : ""));
            }
            else
            {
                PromptPointResult first = editor.GetPoint(new PromptPointOptions("\nStart of the flexible duct (box outlet, VCD or duct end): "));
                if (first.Status != PromptStatus.OK)
                    return;
                start = new[] { first.Value.X, first.Value.Y };
                PromptPointOptions next = new PromptPointOptions("\nEnd of the flexible duct (diffuser) or [Bend]: ", "Bend")
                {
                    UseBasePoint = true, BasePoint = first.Value, AppendKeywordsToMessage = false
                };
                PromptPointResult second = editor.GetPoint(next);
                if (second.Status == PromptStatus.Keyword)
                {
                    PromptPointResult corner = editor.GetPoint(new PromptPointOptions("\nBend point: ") { UseBasePoint = true, BasePoint = first.Value });
                    if (corner.Status != PromptStatus.OK)
                        return;
                    bend = new[] { corner.Value.X, corner.Value.Y };
                    second = editor.GetPoint(new PromptPointOptions("\nEnd of the flexible duct (diffuser): ") { UseBasePoint = true, BasePoint = corner.Value });
                }

                if (second.Status != PromptStatus.OK)
                    return;
                end = new[] { second.Value.X, second.Value.Y };
            }

            Picked atStart = Find(db, start, true);
            Picked atEnd = Find(db, end, false);

            // the diameter: a VCD D... at either end, a flexible duct at the start, the last one typed
            double suggested = atStart != null && atStart.Diameter > 0 ? atStart.Diameter
                : atEnd != null && atEnd.Diameter > 0 ? atEnd.Diameter : _lastDiameter;
            double diameter;
            if (input != null && input.Start != null)
            {
                diameter = input.Diameter > 0 ? input.Diameter : suggested;
            }
            else
            {
                PromptDoubleOptions ask = new PromptDoubleOptions("\nDiameter of the flexible duct (mm)")
                {
                    DefaultValue = suggested, UseDefaultValue = true, AllowNegative = false, AllowZero = false
                };
                PromptDoubleResult typed = editor.GetDouble(ask);
                if (typed.Status != PromptStatus.OK)
                    return;
                diameter = typed.Value;
            }

            // the layer: the air layer of what was picked, else supply / return
            string layer = atStart != null && FlexDuctCore.RoleOfLayer(atStart.Layer) != null ? atStart.Layer
                : atEnd != null && FlexDuctCore.RoleOfLayer(atEnd.Layer) != null ? atEnd.Layer : null;
            if (layer == null)
            {
                string role = input != null && input.Start != null ? input.Role : null;
                if (input == null || input.Start == null)
                {
                    PromptKeywordOptions which = new PromptKeywordOptions("\nAir side of the flexible duct [Supply/Return] <Supply>: ", "Supply Return")
                    {
                        AllowNone = true, AppendKeywordsToMessage = false
                    };
                    PromptResult answer = editor.GetKeywords(which);
                    if (answer.Status != PromptStatus.OK && answer.Status != PromptStatus.None)
                        return;
                    role = answer.Status == PromptStatus.OK ? answer.StringResult : "Supply";
                }

                layer = FlexDuctCore.LayerOfRole(role);
            }

            FlexDuct flex;
            try
            {
                flex = FlexDuctCore.Build(start, end, diameter, bend);
            }
            catch (ArgumentException ex)
            {
                editor.WriteMessage("\nHVACFLEXDUCT: " + ex.Message);
                return;
            }

            _lastDiameter = diameter;
            Picked owner = atStart != null && atStart.InUnit ? atStart : atEnd != null && atEnd.InUnit ? atEnd : null;
            string partId = Write(db, editor, flex, layer, owner);
            editor.WriteMessage(string.Format(CultureInfo.InvariantCulture,
                "\nHVACFLEXDUCT: flexible duct D{0:0} on {1}, {2:0} mm between its ends ({3} cells), part {4}{5}.",
                diameter, layer, flex.ChordMm, flex.Cells, partId,
                owner == null ? " (no unit)" : " of unit " + owner.Unit.ToString(CultureInfo.InvariantCulture) + " in room " + owner.RoomId));
            foreach (string warning in flex.Warnings)
                editor.WriteMessage("\nWarning: " + warning);
        }

        // The block (else the polyline) of model space nearest to the point within the pick tolerance, with what it tells the duct; null when none.
        private static Picked Find(Database db, double[] point, bool start)
        {
            Picked best = null;
            double bestDistance = double.MaxValue, bestArea = double.MaxValue;
            bool bestIsBlock = false;
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    string dxf = id.ObjectClass.DxfName;
                    if (id.IsErased || (dxf != "INSERT" && dxf != "LWPOLYLINE"))
                        continue;
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null)
                        continue;
                    double distance, area;
                    try
                    {
                        Extents3d box = entity.GeometricExtents;
                        double dx = Math.Max(0, Math.Max(box.MinPoint.X - point[0], point[0] - box.MaxPoint.X));
                        double dy = Math.Max(0, Math.Max(box.MinPoint.Y - point[1], point[1] - box.MaxPoint.Y));
                        distance = Math.Sqrt(dx * dx + dy * dy);
                        area = (box.MaxPoint.X - box.MinPoint.X) * (box.MaxPoint.Y - box.MinPoint.Y);
                    }
                    catch (System.Exception)
                    {
                        continue;
                    }

                    // a block before a polyline, then the nearer one, then the smaller one (a box inside the extents of its unit)
                    bool isBlock = entity is BlockReference;
                    if (distance > PickTolerance)
                        continue;
                    bool better = best == null || (isBlock && !bestIsBlock)
                        || (isBlock == bestIsBlock && (distance < bestDistance - 1e-6 || (distance <= bestDistance + 1e-6 && area < bestArea)));
                    if (!better)
                        continue;

                    Picked picked = Describe(transaction, entity, start);
                    if (picked == null)
                        continue;
                    best = picked;
                    bestDistance = distance;
                    bestArea = area;
                    bestIsBlock = isBlock;
                }

                transaction.Commit();
            }

            return best;
        }

        private static Picked Describe(Transaction transaction, Entity entity, bool start)
        {
            Picked picked = new Picked { Layer = entity.Layer };
            BlockReference block = entity as BlockReference;
            if (block != null)
            {
                picked.Name = block.IsDynamicBlock
                    ? ((BlockTableRecord)transaction.GetObject(block.DynamicBlockTableRecord, OpenMode.ForRead)).Name : block.Name;
                picked.Diameter = FlexDuctCore.DiameterOfName(picked.Name);
            }
            else
            {
                Polyline polyline = (Polyline)entity;
                if (polyline.Closed)
                    return null;
                List<double[]> vertices = new List<double[]>();
                for (int i = 0; i < polyline.NumberOfVertices; i++)
                {
                    Point2d p = polyline.GetPoint2dAt(i);
                    vertices.Add(new[] { p.X, p.Y });
                }

                FlexEnds ends = FlexDuctCore.EndsOf(vertices);
                if (ends == null)
                    return null;     // only a flexible duct counts among the polylines (a room outline is no end of a duct)
                if (start)
                    picked.Diameter = ends.Diameter;
            }

            ReadUnit(entity, picked);
            return picked;
        }

        // The unit a picked object belongs to: its assembly part tag (placed or draft) or the unit's own tag.
        private static void ReadUnit(Entity entity, Picked picked)
        {
            TypedValue[] values = Tag(entity, UnitSettings.PartApp);
            if (values != null && values.Length >= 5)
            {
                picked.RoomId = values[1].Value as string ?? "";
                picked.Unit = Convert.ToInt32(values[2].Value, CultureInfo.InvariantCulture);
                return;
            }

            values = Tag(entity, UnitSettings.PartDraftApp);
            if (values != null && values.Length >= 6)
            {
                picked.RoomId = values[1].Value as string ?? "";
                picked.Unit = Convert.ToInt32(values[2].Value, CultureInfo.InvariantCulture);
                picked.Draft = true;
                picked.RoomKey = values[5].Value as string;
                return;
            }

            values = Tag(entity, UnitSettings.PlacedApp);
            if (values != null && values.Length >= 6)
            {
                picked.RoomId = values[1].Value as string ?? "";
                picked.Unit = Convert.ToInt32(values[4].Value, CultureInfo.InvariantCulture);
                return;
            }

            values = Tag(entity, UnitSettings.DraftApp);
            if (values != null && values.Length >= 10)
            {
                picked.RoomId = values[1].Value as string ?? "";
                picked.Unit = Convert.ToInt32(values[4].Value, CultureInfo.InvariantCulture);
                picked.Draft = true;
                picked.RoomKey = values[9].Value as string;
            }
        }

        private static TypedValue[] Tag(Entity entity, string app)
        {
            using (ResultBuffer buffer = entity.GetXDataForApplication(app))
            {
                return buffer == null ? null : buffer.AsArray();
            }
        }

        // The duct on its layer (from the template, else a plain one), tagged as a flexible duct part; returns its part id.
        private static string Write(Database db, Editor editor, FlexDuct flex, string layer, Picked owner)
        {
            EnsureLayer(db, editor, layer);
            string app = owner != null && owner.Draft ? UnitSettings.PartDraftApp : UnitSettings.PartApp;
            string roomId = owner == null ? "" : owner.RoomId;
            int unit = owner == null ? 0 : owner.Unit;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                string partId = FlexDuctCore.NextPartId(FlexPartIds(transaction, space, app, roomId, unit));
                AppendFlex(db, transaction, space, flex, layer, app, roomId, unit, partId, owner != null && owner.Draft ? owner.RoomKey ?? "" : null, 0);
                transaction.Commit();
                return partId;
            }
        }

        /// <summary>The part ids of the flexible ducts in the space tagged app for that room and unit (room "" unit 0: no unit).</summary>
        internal static List<string> FlexPartIds(Transaction transaction, BlockTableRecord space, string app, string roomId, int unit)
        {
            List<string> ids = new List<string>();
            foreach (ObjectId id in space)
            {
                if (id.IsErased || id.ObjectClass.DxfName != "LWPOLYLINE")
                    continue;
                TypedValue[] values = Tag((Entity)transaction.GetObject(id, OpenMode.ForRead), app);
                if (values != null && values.Length >= 5 && string.Equals(values[1].Value as string, roomId, StringComparison.OrdinalIgnoreCase)
                    && Convert.ToInt32(values[2].Value, CultureInfo.InvariantCulture) == unit)
                    ids.Add(values[4].Value as string);
            }

            return ids;
        }

        /// <summary>
        /// The duct as one LWPOLYLINE on the layer (which must exist), tagged app [room id][unit][flex][part id] (+ the room key of a draft
        /// when roomKey is not null), the tag HVACQTO counts by the chord. Shared by HVACFLEXDUCT and HVACDUCTLINE (L6 of
        /// docs/DUCTLINE_FIX_PLAN.md). The xdata is set after AppendEntity (ZWCAD side databases).
        /// </summary>
        internal static ObjectId AppendFlex(Database db, Transaction transaction, BlockTableRecord space, FlexDuct flex, string layer, string app,
            string roomId, int unit, string partId, string roomKey, double elevation)
        {
            UnitPlacementWriter.EnsureRegApp(transaction, db, app);
            Polyline polyline = new Polyline();
            polyline.SetDatabaseDefaults(db);
            polyline.Layer = layer;
            for (int i = 0; i < flex.Vertices.Count; i++)
                polyline.AddVertexAt(i, new Point2d(flex.Vertices[i][0], flex.Vertices[i][1]), flex.Vertices[i][2], 0, 0);
            polyline.Elevation = elevation;
            ObjectId added = space.AppendEntity(polyline);
            transaction.AddNewlyCreatedDBObject(polyline, true);
            List<TypedValue> tag = new List<TypedValue>
            {
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, app),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, roomId ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)unit),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, "flex"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, partId)
            };
            if (roomKey != null)
                tag.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, roomKey));
            using (ResultBuffer buffer = new ResultBuffer(tag.ToArray()))
            {
                polyline.XData = buffer;
            }

            return added;
        }

        // The layer from the template (its colour and linetype), else a plain layer of that name.
        private static void EnsureLayer(Database db, Editor editor, string layer)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                LayerTable layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
                bool has = layers.Has(layer);
                transaction.Commit();
                if (has)
                    return;
            }

            string path = TemplateLocator.GetTemplatePath(editor, false);
            if (path != null)
            {
                string error;
                using (TemplateSource template = TemplateSource.TryOpen(path, out error))
                {
                    List<string> missing;
                    if (template != null)
                    {
                        template.ImportLayers(db, new[] { layer }, out missing);
                        if (missing.Count == 0)
                            return;
                    }
                }
            }

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                LayerTable layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForWrite);
                if (!layers.Has(layer))
                {
                    LayerTableRecord record = new LayerTableRecord { Name = layer };
                    layers.Add(record);
                    transaction.AddNewlyCreatedDBObject(record, true);
                }

                transaction.Commit();
            }
        }
    }
}
