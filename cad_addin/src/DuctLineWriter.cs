using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using HvacAiCadAddin.Commands;
using HvacAiCadAddin.Norm;

namespace HvacAiCadAddin.Ducts
{
    internal sealed class DuctLineWriteSummary
    {
        public int Runs;
        public int Ducts;
        public int Fittings;
        public int Taps;
        /// <summary>Flexible ducts at the leaf ends (L6 of docs/DUCTLINE_FIX_PLAN.md).</summary>
        public int Flexes;
        /// <summary>Volume dampers (VCD blocks) at the branches.</summary>
        public int Dampers;
        public int LinesErased;
        public int TagsCleared;
        public readonly List<string> Notes = new List<string>();
        public readonly List<string> Errors = new List<string>();
    }

    /// <summary>What the calculate-from-airflow mode writes besides the ducts (phase A2).</summary>
    internal sealed class DuctLineWriteExtras
    {
        /// <summary>HVACAI_FLOW xdata [1040 m3/h][1040 Pa/m][1040 m/s] on each duct block drawn.</summary>
        public bool FlowTag;
        /// <summary>Labels on LabelLayer (DuctLinePlanner.Labels).</summary>
        public bool Labels;
        /// <summary>"500x400 / 3600 CMH" instead of "500x400".</summary>
        public bool LabelFlow = true;
        public double LabelHeight = 150;
        public const string LabelLayer = "EIA_1 Airflow+velocity";
        public const string FlowApp = "HVACAI_FLOW";
    }

    // Reads a selected single line into the AutoCAD-free form: vertices with bulges, its HVACNORM size
    // tag (system and size), layer and elevation.
    internal static class DuctLineReader
    {
        internal static DuctLineCurve Read(Entity entity, int id)
        {
            DuctLineCurve curve = new DuctLineCurve { Id = id, Layer = entity.Layer };
            Polyline polyline = entity as Polyline;
            if (polyline != null)
            {
                for (int i = 0; i < polyline.NumberOfVertices; i++)
                {
                    Autodesk.AutoCAD.Geometry.Point2d p = polyline.GetPoint2dAt(i);
                    curve.Vertices.Add(new OutlineVertex(p.X, p.Y, polyline.GetBulgeAt(i)));
                }

                if (polyline.Closed && polyline.NumberOfVertices > 1)
                {
                    Autodesk.AutoCAD.Geometry.Point2d p = polyline.GetPoint2dAt(0);
                    curve.Vertices.Add(new OutlineVertex(p.X, p.Y, 0));
                }

                curve.Elevation = polyline.Elevation;
            }
            else if (entity is Line)
            {
                Line line = (Line)entity;
                curve.Vertices.Add(new OutlineVertex(line.StartPoint.X, line.StartPoint.Y, 0));
                curve.Vertices.Add(new OutlineVertex(line.EndPoint.X, line.EndPoint.Y, 0));
                curve.Elevation = line.StartPoint.Z;
            }
            else if (entity is Arc)
            {
                Arc arc = (Arc)entity;
                double sweep = arc.EndAngle - arc.StartAngle;
                if (sweep < 0)
                    sweep += 2 * Math.PI;
                curve.Vertices.Add(new OutlineVertex(arc.StartPoint.X, arc.StartPoint.Y, Math.Tan(sweep / 4)));
                curve.Vertices.Add(new OutlineVertex(arc.EndPoint.X, arc.EndPoint.Y, 0));
                curve.Elevation = arc.Center.Z;
            }
            else if (entity is Curve)
            {
                // Splines and old-style polylines: the ends (splines) or the vertices at whole parameters.
                Curve other = (Curve)entity;
                curve.IsSpline = entity is Spline;
                int last = curve.IsSpline ? 1 : (int)Math.Round(other.EndParam);
                for (int i = 0; i <= last; i++)
                {
                    Autodesk.AutoCAD.Geometry.Point3d p = curve.IsSpline
                        ? (i == 0 ? other.StartPoint : other.EndPoint)
                        : other.GetPointAtParameter(Math.Min(i, other.EndParam));
                    curve.Vertices.Add(new OutlineVertex(p.X, p.Y, 0));
                }

                curve.Elevation = other.StartPoint.Z;
            }
            else
            {
                return null;
            }

            Takeoff.SizeTag tag = NormWriter.ReadTag(entity);
            if (tag != null && tag.Kind == Takeoff.SizeTagKind.Duct)
            {
                curve.System = tag.System ?? "";
                curve.Size = tag.Round || !(tag.Size2Mm > 0) ? DuctSize.Round(tag.SizeMm) : DuctSize.Rect(tag.SizeMm, tag.Size2Mm);
                if (!curve.Size.IsValid)
                    curve.Size = null;
            }

            return curve;
        }
    }

    /// <summary>A volume damper block (VCD) and where its body stands in the block's own frame.</summary>
    internal sealed class DamperBlock
    {
        public ObjectId Id;
        /// <summary>The centre of the body (its closed outline; the handle of a rectangular damper sticks out of it).</summary>
        public Vec2 BodyCentre;
    }

    // The volume dampers HVACDUCTLINE puts at its branches: the template's VCD blocks, or the same drawing in a size it has not.
    internal static class DuctDamperWriter
    {
        /// <summary>
        /// The block `VCD D250` / `VCD 500x300` of the drawing, else of the template, else made here with the template's geometry for that size.
        /// Round: the duct runs along +X; rectangular: along -Y (the template's blocks). Call with no transaction open.
        /// </summary>
        internal static DamperBlock EnsureDamperBlock(Database db, DuctSize size, TemplateSource template, out string note)
        {
            note = null;
            string name = DuctLineDamper.BlockName(size);
            ObjectId id = FindBlock(db, name);
            if (id.IsNull && template != null && template.HasBlock(name))
            {
                List<string> missing;
                template.ImportBlocks(db, new[] { name }, out missing).TryGetValue(name, out id);
                if (!id.IsNull)
                    note = "Imported " + name + " from the template.";
            }

            if (id.IsNull)
            {
                id = CreateDamper(db, name, size);
                note = "Created " + name + " like the dampers of the template.";
            }

            return new DamperBlock { Id = id, BodyCentre = BodyCentre(db, id, size) };
        }

        private static ObjectId FindBlock(Database db, string name)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                ObjectId id = table.Has(name) ? table[name] : ObjectId.Null;
                transaction.Commit();
                return id;
            }
        }

        private static Vec2 BodyCentre(Database db, ObjectId id, DuctSize size)
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId part in (BlockTableRecord)transaction.GetObject(id, OpenMode.ForRead))
                {
                    Polyline outline = transaction.GetObject(part, OpenMode.ForRead) as Polyline;
                    if (outline == null || !outline.Closed)
                        continue;
                    for (int i = 0; i < outline.NumberOfVertices; i++)
                    {
                        Point2d p = outline.GetPoint2dAt(i);
                        minX = Math.Min(minX, p.X);
                        minY = Math.Min(minY, p.Y);
                        maxX = Math.Max(maxX, p.X);
                        maxY = Math.Max(maxY, p.Y);
                    }
                }

                transaction.Commit();
            }

            if (minX > maxX)
                return size.IsRound ? new Vec2(-size.Width / 2, 0) : new Vec2(0, -DuctLineDamper.RectLength / 2);
            return new Vec2((minX + maxX) / 2, (minY + maxY) / 2);
        }

        // Measured on `VCD D250` and `VCD 400x300` of CAD/MEP_DWT_3.dwg.
        private static ObjectId CreateDamper(Database db, string name, DuctSize size)
        {
            double w = size.Width, l = DuctLineDamper.RectLength;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForWrite);
                BlockTableRecord block = new BlockTableRecord { Name = name, Units = UnitsValue.Millimeters };
                ObjectId id = table.Add(block);
                transaction.AddNewlyCreatedDBObject(block, true);
                if (size.IsRound)
                {
                    AddLine(db, transaction, block, true, 256, 0, -w, w / 2, 0, w / 2, 0, -w / 2, -w, -w / 2);
                    AddLine(db, transaction, block, false, 256, 0, -0.8 * w, -0.3 * w, -0.2 * w, 0.3 * w);
                    Circle hub = new Circle(new Point3d(-w / 2, 0, 0), Vector3d.ZAxis, 0.1 * w);
                    hub.SetDatabaseDefaults(db);
                    hub.Layer = "0";
                    block.AppendEntity(hub);
                    transaction.AddNewlyCreatedDBObject(hub, true);
                }
                else
                {
                    double left = -w / 2 - 50.8, right = w / 2 + 25.1;
                    AddLine(db, transaction, block, true, 0, 0, w / 2, -l, w / 2, 0, -w / 2, 0, -w / 2, -l);
                    AddLine(db, transaction, block, false, 2, 10, left, -75, right, -75);
                    AddLine(db, transaction, block, false, 2, 15, left, -126, left, -26);
                    AddLine(db, transaction, block, false, 2, 5, right, -100, right, -50);
                }

                transaction.Commit();
                return id;
            }
        }

        private static void AddLine(Database db, Transaction transaction, BlockTableRecord block, bool closed, short colour, double width,
            params double[] xy)
        {
            Polyline line = new Polyline();
            line.SetDatabaseDefaults(db);
            line.Layer = "0";
            line.ColorIndex = colour;
            for (int i = 0; i + 1 < xy.Length; i += 2)
                line.AddVertexAt(i / 2, new Point2d(xy[i], xy[i + 1]), 0, width, width);
            line.Closed = closed;
            block.AppendEntity(line);
            transaction.AddNewlyCreatedDBObject(line, true);
        }

        /// <summary>The highest n of the ids v<n> of the dampers of no unit in the space (0 when there is none).</summary>
        internal static int LastDamperId(Transaction transaction, BlockTableRecord space)
        {
            int last = 0;
            foreach (ObjectId id in space)
            {
                if (id.IsErased || id.ObjectClass.DxfName != "INSERT")
                    continue;
                using (ResultBuffer data = ((Entity)transaction.GetObject(id, OpenMode.ForRead)).GetXDataForApplication(Units.UnitSettings.PartApp))
                {
                    TypedValue[] values = data == null ? null : data.AsArray();
                    string part = values != null && values.Length >= 5 ? values[4].Value as string : null;
                    int n;
                    if (part != null && part.Length > 1 && part[0] == 'v'
                        && int.TryParse(part.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out n))
                        last = Math.Max(last, n);
                }
            }

            return last;
        }

        /// <summary>The damper on the branch, its body in the gap between the tap and the duct, tagged as a part of no unit so HVACQTO counts it.</summary>
        internal static ObjectId InsertDamper(Database db, Transaction transaction, BlockTableRecord space, DamperBlock damper,
            DuctLineDamper at, double elevation, string layer, string partId)
        {
            DuctLineWriter.EnsureApp(transaction, db, Units.UnitSettings.PartApp);
            double rotation = at.Direction.Angle + (at.Size.IsRound ? 0 : Math.PI / 2);
            double c = Math.Cos(rotation), s = Math.Sin(rotation);
            Vec2 body = damper.BodyCentre;
            Vec2 position = at.Centre - new Vec2(body.X * c - body.Y * s, body.X * s + body.Y * c);
            BlockReference block = new BlockReference(new Point3d(position.X, position.Y, elevation), damper.Id);
            block.Rotation = rotation;
            block.Layer = layer;
            space.AppendEntity(block);
            transaction.AddNewlyCreatedDBObject(block, true);
            using (ResultBuffer data = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, Units.UnitSettings.PartApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, ""),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)0),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, "vcd"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, partId)))
            {
                block.XData = data;
            }

            return block.ObjectId;
        }
    }

    // HVACDUCTLINE writer. Layers and duct blocks are made available first, with no transaction open (the
    // HVACDUCT library imports them from the template, or clones the nearest size); then, in one
    // transaction, each solved run gets its REC_/Round D blocks (Distance3 = straight length), its elbows
    // and transitions and, for a branch, the tap on the main's side wall, all on the run's system layer.
    // The single lines of the drawn runs are erased, or kept with their HVACNORM size tag removed so that
    // HVACQTO does not count them next to the new blocks. A run with a flexible duct at its leaf end (L6 of docs/DUCTLINE_FIX_PLAN.md)
    // gets the HVACFLEXDUCT zigzag on its layer, tagged HVACAI_UNITPART [""][0][flex][x<n>] as HVACFLEXDUCT tags a duct outside any unit,
    // so HVACQTO counts its length. A branch with a damper gets the
    // template's VCD block after the tap (made here when the template has not that size), tagged HVACAI_UNITPART [""][0][vcd][v<n>]. Needs only AcDbMgd and AcCoreMgd.
    internal static class DuctLineWriter
    {
        /// <summary>The flexible duct symbol of a run's leaf end (FlexDuctCore, as HVACFLEXDUCT draws it straight).</summary>
        internal static Units.FlexDuct BuildFlex(DuctLineFlex flex)
        {
            return Units.FlexDuctCore.Build(new Units.FlexEnds
            {
                Start = new[] { flex.Start.X, flex.Start.Y },
                StartDir = flex.StartDir.HasValue ? new[] { flex.StartDir.Value.X, flex.StartDir.Value.Y } : null,
                End = new[] { flex.End.X, flex.End.Y },
                Diameter = flex.Diameter,
                FlatEnd = flex.FlatEnd
            });
        }

        internal static DuctLineWriteSummary Write(
            Database db,
            DuctLinePlan plan,
            Func<DuctLineRun, string> layerOf,
            TemplateSource template,
            IList<DuctSize> templateSizes,
            FittingSettings fittings,
            IDictionary<int, ObjectId> curveIds,
            bool eraseLines,
            DuctLineWriteExtras extras = null)
        {
            DuctLineWriteSummary summary = new DuctLineWriteSummary();
            Dictionary<string, ObjectId> blocks = new Dictionary<string, ObjectId>(StringComparer.Ordinal);
            Dictionary<DuctLineRun, string> layers = new Dictionary<DuctLineRun, string>();
            Dictionary<string, DamperBlock> dampers = new Dictionary<string, DamperBlock>(StringComparer.Ordinal);
            HashSet<int> skippedCurves = new HashSet<int>();

            foreach (DuctLineRun run in plan.Runs.Where(r => r.Ok))
            {
                string layer = layerOf(run);
                string error;
                if (!DuctBlockLibrary.EnsureLayer(db, layer, template, out error))
                {
                    summary.Errors.Add(error);
                    skippedCurves.UnionWith(run.Curves);
                    continue;
                }

                bool ok = true;
                foreach (DuctSize size in run.Result.Straights.Where(s => s.Length > 1e-6).Select(s => s.Size).Distinct())
                {
                    if (blocks.ContainsKey(size.BlockName))
                        continue;
                    string note;
                    ObjectId id = DuctBlockLibrary.EnsureBlock(db, size, template, templateSizes, out note, out error);
                    if (id.IsNull)
                    {
                        summary.Errors.Add(error);
                        ok = false;
                        break;
                    }

                    if (note != null)
                        summary.Notes.Add(note);
                    blocks[size.BlockName] = id;
                }

                if (ok && run.Damper != null && !dampers.ContainsKey(run.Damper.Size.Label))
                {
                    string note;
                    dampers[run.Damper.Size.Label] = DuctDamperWriter.EnsureDamperBlock(db, run.Damper.Size, template, out note);
                    if (note != null)
                        summary.Notes.Add(note);
                }

                if (ok)
                    layers[run] = layer;
                else
                    skippedCurves.UnionWith(run.Curves);
            }

            bool labels = false;
            if (extras != null && extras.Labels)
            {
                string labelError;
                labels = DuctBlockLibrary.EnsureLayer(db, DuctLineWriteExtras.LabelLayer, template, out labelError);
                if (!labels)
                    summary.Errors.Add(labelError);
            }

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                if (extras != null && extras.FlowTag)
                    EnsureApp(transaction, db, DuctLineWriteExtras.FlowApp);
                List<string> flexIds = layers.Keys.Any(r => r.Flex != null)
                    ? HvacFlexDuctCommand.FlexPartIds(transaction, space, Units.UnitSettings.PartApp, "", 0) : null;
                int damperId = layers.Keys.Any(r => r.Damper != null) ? DuctDamperWriter.LastDamperId(transaction, space) : 0;
                foreach (KeyValuePair<DuctLineRun, string> pair in layers)
                {
                    DuctLineRun run = pair.Key;
                    string layer = pair.Value;
                    summary.Runs++;
                    if (run.StartsWithTap)
                    {
                        Outline tap = FittingShapes.Tap(run.TapWallPoint, run.TapMainAxis, run.TapOutward, run.Sizes[0], fittings, run.TapMainRound);
                        DuctBlockLibrary.AddFitting(db, transaction, space, tap, run.Elevation, layer,
                            RouteFitting.TapKind, run.Sizes[0].Label);
                        summary.Taps++;
                    }

                    if (run.Damper != null)
                    {
                        damperId++;
                        DuctDamperWriter.InsertDamper(db, transaction, space, dampers[run.Damper.Size.Label], run.Damper, run.Elevation, layer,
                            "v" + damperId.ToString(CultureInfo.InvariantCulture));
                        summary.Dampers++;
                    }

                    foreach (RouteStraight straight in run.Result.Straights)
                    {
                        if (straight.Length <= 1e-6)
                            continue;
                        ObjectId duct = DuctBlockLibrary.InsertDuct(transaction, space, blocks[straight.Size.BlockName],
                            straight.Start, run.Elevation, straight.Direction, layer, straight.Length);
                        summary.Ducts++;
                        DuctFlowData flow = straight.Segment < run.Flows.Count ? run.Flows[straight.Segment] : null;
                        if (extras != null && extras.FlowTag && flow != null)
                            TagFlow(transaction, duct, flow);
                    }

                    if (labels)
                        AddLabels(transaction, space, run, extras);

                    if (run.Flex != null)
                    {
                        Units.FlexDuct flex = BuildFlex(run.Flex);
                        string partId = Units.FlexDuctCore.NextPartId(flexIds);
                        flexIds.Add(partId);
                        HvacFlexDuctCommand.AppendFlex(db, transaction, space, flex, layer, Units.UnitSettings.PartApp, "", 0, partId, null,
                            run.Elevation);
                        summary.Flexes++;
                        summary.Notes.AddRange(flex.Warnings);
                    }

                    foreach (RouteFitting fitting in run.Result.Fittings)
                    {
                        DuctBlockLibrary.AddFitting(db, transaction, space, fitting.Shape, run.Elevation, layer,
                            fitting.Kind, fitting.SizeText);
                        if (fitting.Centreline != null)
                        {
                            DuctBlockLibrary.AddFitting(db, transaction, space, fitting.Centreline, run.Elevation, layer,
                                fitting.Kind, fitting.SizeText);
                        }

                        summary.Fittings++;
                    }

                    summary.Notes.AddRange(run.Result.Notes);
                }

                // The single lines of what was drawn.
                foreach (int curve in plan.DoneCurves)
                {
                    ObjectId id;
                    if (skippedCurves.Contains(curve) || !curveIds.TryGetValue(curve, out id) || id.IsErased)
                        continue;
                    Entity entity = (Entity)transaction.GetObject(id, OpenMode.ForRead);
                    LayerTableRecord onLayer = (LayerTableRecord)transaction.GetObject(entity.LayerId, OpenMode.ForRead);
                    if (onLayer.IsLocked)
                        continue;
                    entity.UpgradeOpen();
                    if (eraseLines)
                    {
                        entity.Erase();
                        summary.LinesErased++;
                    }
                    else if (NormWriter.ReadTag(entity) != null)
                    {
                        NormWriter.ClearTags(entity);
                        summary.TagsCleared++;
                    }
                }

                transaction.Commit();
            }

            return summary;
        }

        internal static void EnsureApp(Transaction transaction, Database db, string name)
        {
            RegAppTable table = (RegAppTable)transaction.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (table.Has(name))
                return;
            table.UpgradeOpen();
            RegAppTableRecord record = new RegAppTableRecord { Name = name };
            table.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);
        }

        // HVACAI_FLOW: [1040 m3/h][1040 Pa/m][1040 m/s] on the duct block, for a later check command to read.
        private static void TagFlow(Transaction transaction, ObjectId duct, DuctFlowData flow)
        {
            Entity entity = (Entity)transaction.GetObject(duct, OpenMode.ForWrite);
            using (ResultBuffer data = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, DuctLineWriteExtras.FlowApp),
                new TypedValue((int)DxfCode.ExtendedDataReal, flow.CmH),
                new TypedValue((int)DxfCode.ExtendedDataReal, flow.PaPerM),
                new TypedValue((int)DxfCode.ExtendedDataReal, flow.Velocity)))
            {
                entity.XData = data;
            }
        }

        // The labels of a run (DuctLinePlanner.Labels), beside the duct, along it (never upside down).
        private static void AddLabels(Transaction transaction, BlockTableRecord space, DuctLineRun run, DuctLineWriteExtras extras)
        {
            foreach (KeyValuePair<int, string> text in DuctLinePlanner.Labels(run, extras.LabelFlow))
            {
                int k = text.Key;
                Vec2 a = run.Points[k];
                Vec2 b = run.Points[k + 1];
                Vec2 axis = (b - a).Normalized();
                if (axis.X < -1e-9 || (Math.Abs(axis.X) <= 1e-9 && axis.Y < 0))
                    axis = axis * -1.0;
                Vec2 side = new Vec2(-axis.Y, axis.X);
                Vec2 at = (a + b) * 0.5 + side * (run.Sizes[k].Width / 2.0 + extras.LabelHeight);
                MText label = new MText
                {
                    Location = new Autodesk.AutoCAD.Geometry.Point3d(at.X, at.Y, run.Elevation),
                    TextHeight = extras.LabelHeight,
                    Attachment = AttachmentPoint.MiddleCenter,
                    Rotation = axis.Angle,
                    Contents = text.Value,
                    Layer = DuctLineWriteExtras.LabelLayer
                };
                space.AppendEntity(label);
                transaction.AddNewlyCreatedDBObject(label, true);
            }
        }
    }
}
