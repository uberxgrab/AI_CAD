using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using HvacAiCadAddin.Commands;

namespace HvacAiCadAddin.Units
{
    /// <summary>One indoor unit the command is about to insert.</summary>
    internal sealed class PlannedUnit
    {
        public string RoomId;
        public UnitFamily Family;
        public UnitModel Model;
        public int Number;
        public int OfCount;
        public PlacedUnitPose Pose;

        /// <summary>Draft units only (HVACLOADUNITS): the handle of the room outline.</summary>
        public string RoomKey;

        /// <summary>Draft units only: {x, y, rotation} of the insertion when the unit was first placed (null: this placement).</summary>
        public double[] Original;

        /// <summary>The assembly of a ducted unit (boxes, diffusers, VCDs, flexible ducts) at the placed pose; null for the other families.</summary>
        public PlacedAssembly Assembly;

        /// <summary>Warnings of the placement (assembly pick, flexible duct length, checks), Vietnamese; shown on the command line / in the table.</summary>
        public List<string> Warnings = new List<string>();

        /// <summary>The assembly variant and the flexible duct length (mm) it was placed with (0 / null: the profile's).</summary>
        public string Variant;
        public double FlexMm;

        /// <summary>The distance from the unit to its farthest supply diffuser as placed (AssemblyFit.SupplyReach, mm; NaN: none; plan P3).</summary>
        public double ReachMm = double.NaN;
    }

    internal sealed class UnitWriteResult
    {
        public int Inserted;
        public int Erased;
        public List<string> Notes = new List<string>();

        /// <summary>The block references written, in the order of the units.</summary>
        public List<ObjectId> Ids = new List<ObjectId>();

        /// <summary>Assembly parts cloned from the template (tagged HVACAI_UNITPART), in the order of the units.</summary>
        public List<ObjectId> PartIds = new List<ObjectId>();
    }

    // Writes the HVACPLACEUNITS result in one transaction (one undo group). Missing blocks are imported from
    // the template drawing (CAD\MEP_DWT_3.dwg) before the transaction; a block the template does not have is
    // drawn as a simple fallback (square, diagonals and a circle) with the same base point as the template
    // cassettes. Each unit is a BlockReference on the template's indoor-unit layer, tagged with the
    // HVACAI_PLACED xdata: [room id][1071 Daikin index][1040 nominal kW][1070 unit number][1070 units in
    // room]. Units a previous run tagged for the same room ids are erased first.
    // HVACLOADUNITS (phase D1 of docs/SIZING_REVIEW_PLAN.md) writes the same blocks as DRAFTS (draft: true): tagged HVACAI_UNITDRAFT
    // instead (see UnitSettings.DraftApp), nothing erased; CommitDrafts later turns them into HVACAI_PLACED units where they stand.
    // Reads the sample assemblies' source entities from the template's side database (step U4a; the caller owns the database).
    internal static class UnitSampleReader
    {
        // The entities of the template's model space the sample unit assemblies are made of (step U4a), as the light model of
        // AssemblyExtractor: ducted unit inserts, and inserts / LWPOLYLINEs on the air layers, with extents in world coordinates.
        // Names are read as a DXF reader sees them (`*U..` for a dynamic block) plus the definition's true name. Nothing is opened for write.
        internal static List<SampleEntity> Read(Database template)
        {
            List<SampleEntity> result = new List<SampleEntity>();
            using (Transaction transaction = template.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(template.BlockTableId, OpenMode.ForRead);
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    if (id.IsErased || id.ObjectClass == null)
                        continue;
                    string dxf = id.ObjectClass.DxfName;
                    bool insert = dxf == "INSERT";
                    if (!insert && dxf != "LWPOLYLINE")
                        continue;
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    BlockReference block = entity as BlockReference;
                    Autodesk.AutoCAD.DatabaseServices.Polyline line = entity as Autodesk.AutoCAD.DatabaseServices.Polyline;
                    if (block == null && line == null)
                        continue;
                    if (!AssemblyExtractor.Wanted(block != null, block == null ? null : block.Name, entity.Layer))
                        continue;
                    Extents3d extents;
                    try
                    {
                        extents = entity.GeometricExtents;
                    }
                    catch (System.Exception)
                    {
                        continue;
                    }

                    SampleEntity item = new SampleEntity
                    {
                        Handle = entity.Handle.ToString(),
                        Layer = entity.Layer,
                        Box = new[] { extents.MinPoint.X, extents.MinPoint.Y, extents.MaxPoint.X, extents.MaxPoint.Y }
                    };
                    if (block != null)
                    {
                        item.Name = block.Name;
                        item.TrueName = block.IsDynamicBlock
                            ? ((BlockTableRecord)transaction.GetObject(block.DynamicBlockTableRecord, OpenMode.ForRead)).Name
                            : block.Name;
                        item.X = block.Position.X;
                        item.Y = block.Position.Y;
                        item.Rotation = Math.Round(block.Rotation * 180.0 / Math.PI, 6);
                        item.ScaleX = block.ScaleFactors.X;
                        item.ScaleY = block.ScaleFactors.Y;
                        if (block.IsDynamicBlock && item.TrueName.StartsWith("REC_", StringComparison.OrdinalIgnoreCase))
                            item.LengthMm = UnitPlacementWriter.DuctLength(block);
                    }
                    else
                    {
                        item.Closed = line.Closed;
                        item.Points = new List<double[]>();
                        for (int i = 0; i < line.NumberOfVertices; i++)
                        {
                            Point2d point = line.GetPoint2dAt(i);
                            item.Points.Add(new[] { point.X, point.Y, line.GetBulgeAt(i) });
                        }
                    }

                    result.Add(item);
                }

                transaction.Commit();
            }

            return result;
        }
    }

    internal static class UnitPlacementWriter
    {
        internal static UnitWriteResult Write(
            Database db, ObjectId spaceId, IList<PlannedUnit> units, ICollection<string> roomIds, TemplateSource template, bool draft = false)
        {
            UnitWriteResult result = new UnitWriteResult();
            List<string> blockNames = new List<string>();
            foreach (PlannedUnit unit in units)
            {
                if (!blockNames.Contains(unit.Model.BlockName))
                    blockNames.Add(unit.Model.BlockName);
            }

            // Template imports use their own transactions and must run before ours.
            if (template != null)
            {
                List<string> missing;
                template.ImportBlocks(db, blockNames, out missing);
                if (missing.Count > 0)
                    result.Notes.Add("Not in the template, drawn as simple blocks: " + string.Join(", ", missing));
                List<string> missingLayer;
                template.ImportLayers(db, new[] { UnitSettings.UnitLayer }, out missingLayer);
            }
            else
            {
                result.Notes.Add("Template drawing not available: simple fallback blocks are used for missing unit blocks.");
            }

            // The assembly parts are copied from the template by their handle (own transactions again), before ours.
            Dictionary<PlannedUnit, Dictionary<string, ObjectId>> clones = new Dictionary<PlannedUnit, Dictionary<string, ObjectId>>();
            foreach (PlannedUnit unit in units)
            {
                if (unit.Assembly == null || unit.Assembly.Parts.Count == 0)
                    continue;
                if (template == null)
                {
                    result.Notes.Add("Template drawing not available: the assembly of " + unit.RoomId + " is not drawn.");
                    break;
                }

                List<string> lost;
                clones[unit] = template.CloneEntities(db, spaceId, unit.Assembly.Parts.Select(p => p.Source.Handle), out lost);
                if (lost.Count > 0)
                    result.Notes.Add("Not in the template (handles changed? the template changed?): " + string.Join(", ", lost));
            }

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(transaction, db);
                EnsureRegApp(transaction, db, draft ? UnitSettings.DraftApp : UnitSettings.PlacedApp);
                EnsureRegApp(transaction, db, draft ? UnitSettings.PartDraftApp : UnitSettings.PartApp);

                BlockTable blockTable = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForWrite);
                if (!draft)
                    result.Erased = EraseEarlier(transaction, space, roomIds);

                Dictionary<string, ObjectId> definitions = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                foreach (PlannedUnit unit in units)
                {
                    string name = unit.Model.BlockName;
                    if (!definitions.ContainsKey(name))
                    {
                        if (blockTable.Has(name))
                            definitions[name] = blockTable[name];
                        else
                        {
                            definitions[name] = CreateFallback(transaction, db, blockTable, unit.Family, name);
                        }
                    }

                    // plan F0: a cassette's body is read from the definition in the drawing (old or new block), else the catalog's
                    double[] at = UnitPlacer.InsertionPoint(unit.Pose, unit.Family, DrawnFootprint(transaction, db, unit.Family, unit.Model));
                    BlockReference reference = new BlockReference(new Point3d(at[0], at[1], 0), definitions[name]);
                    reference.SetDatabaseDefaults(db);
                    reference.Layer = UnitSettings.UnitLayer;
                    reference.Rotation = unit.Pose.Rotation;
                    space.AppendEntity(reference);
                    transaction.AddNewlyCreatedDBObject(reference, true);
                    using (ResultBuffer tag = draft ? DraftTag(unit, at[0], at[1]) : new ResultBuffer(
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, UnitSettings.PlacedApp),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, unit.RoomId ?? ""),
                        new TypedValue((int)DxfCode.ExtendedDataInteger32, unit.Model.Index),
                        new TypedValue((int)DxfCode.ExtendedDataReal, unit.Model.Kw),
                        new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)unit.Number),
                        new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)unit.OfCount)))
                    {
                        reference.XData = tag;
                    }

                    if (unit.Model.Visibility != null)
                        SetVisibility(reference, unit.Model.Visibility);

                    Dictionary<string, ObjectId> parts;
                    if (clones.TryGetValue(unit, out parts))
                    {
                        foreach (PlacedPart part in unit.Assembly.Parts)
                        {
                            ObjectId id;
                            if (!parts.TryGetValue(part.Source.Handle, out id))
                                continue;
                            if (PlacePart(transaction, id, part, unit, draft))
                                result.PartIds.Add(id);
                            else
                                result.Notes.Add("Part " + part.Source.Id + " of " + unit.RoomId + " does not match the template drawing and was removed.");
                        }
                    }

                    result.Ids.Add(reference.ObjectId);
                    result.Inserted++;
                }

                transaction.Commit();
            }

            return result;
        }

        // Moves a template copy to its place in the assembly (insert: position, rotation, scale; flexible duct: vertices, bulges kept) and
        // tags it HVACAI_UNITPART. Returns false (the copy is erased) when it is not what the assembly says (another entity or vertex count).
        private static bool PlacePart(Transaction transaction, ObjectId id, PlacedPart part, PlannedUnit unit, bool draft)
        {
            Entity entity = (Entity)transaction.GetObject(id, OpenMode.ForWrite);
            bool ok = false;
            BlockReference block = entity as BlockReference;
            Polyline polyline = entity as Polyline;
            if (part.Source.IsInsert && block != null)
            {
                Point3d old = block.Position;
                Scale3d scale = block.ScaleFactors;
                block.Position = new Point3d(part.X, part.Y, old.Z);
                block.Rotation = part.Rotation;
                block.ScaleFactors = new Scale3d(part.ScaleX, part.ScaleY, scale.Z);
                if (part.Source.Resized)
                    SetDuctLength(block, part.Source.LengthMm);
                ok = true;
            }
            else if (!part.Source.IsInsert && polyline != null && part.Bulges != null && part.Bulges.Length == part.Vertices.Length)
            {
                // a flexible duct drawn again by FlexDuctCore (step P2): its own vertices and bulges, the copy's layer and properties
                SetVertices(polyline, part.Vertices, part.Bulges);
                ok = true;
            }
            else if (!part.Source.IsInsert && polyline != null && polyline.NumberOfVertices == part.Vertices.Length)
            {
                for (int i = 0; i < part.Vertices.Length; i++)
                    polyline.SetPointAt(i, new Point2d(part.Vertices[i][0], part.Vertices[i][1]));
                ok = true;
            }

            if (!ok)
            {
                entity.Erase();
                return false;
            }

            List<TypedValue> values = new List<TypedValue>
            {
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, draft ? UnitSettings.PartDraftApp : UnitSettings.PartApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, unit.RoomId ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)unit.Number),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, part.Source.Kind ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, part.Source.Id ?? "")
            };
            if (draft)
                values.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, unit.RoomKey ?? ""));
            using (ResultBuffer tag = new ResultBuffer(values.ToArray()))
            {
                entity.XData = tag;
            }

            return true;
        }

        /// <summary>
        /// Replaces the vertices of an open polyline (a flexible duct, FlexDuctCore: {x, y} with the bulge of each segment apart); the layer,
        /// colour, linetype, xdata and the width of the first vertex are kept. The polyline must be open for write.
        /// </summary>
        internal static void SetVertices(Polyline polyline, IList<double[]> points, IList<double> bulges)
        {
            double startWidth = polyline.NumberOfVertices > 0 ? polyline.GetStartWidthAt(0) : 0;
            double endWidth = polyline.NumberOfVertices > 0 ? polyline.GetEndWidthAt(0) : 0;
            int n = points.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d point = new Point2d(points[i][0], points[i][1]);
                double bulge = bulges != null && i < bulges.Count ? bulges[i] : 0;
                if (i < polyline.NumberOfVertices)
                {
                    polyline.SetPointAt(i, point);
                    polyline.SetBulgeAt(i, bulge);
                }
                else
                {
                    polyline.AddVertexAt(i, point, bulge, startWidth, endWidth);
                }
            }

            while (polyline.NumberOfVertices > n && polyline.NumberOfVertices > 2)
                polyline.RemoveVertexAt(polyline.NumberOfVertices - 1);
        }

        /// <summary>{x, y, bulge} vertices as the points and bulges of <see cref="SetVertices"/>.</summary>
        internal static void SetVertices(Polyline polyline, IList<double[]> vertices)
        {
            SetVertices(polyline, vertices, vertices.Select(v => v.Length > 2 ? v[2] : 0).ToList());
        }

        // The drawn length of a REC_ duct block: its dynamic parameter Distance3 (0 when it has none).
        internal static double DuctLength(BlockReference reference)
        {
            foreach (DynamicBlockReferenceProperty property in reference.DynamicBlockReferencePropertyCollection)
            {
                if (!string.Equals(property.PropertyName, "Distance3", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    return Convert.ToDouble(property.Value, System.Globalization.CultureInfo.InvariantCulture);
                }
                catch (System.Exception)
                {
                    return 0;
                }
            }

            return 0;
        }

        // A REC_ duct block that the fit shortened or lengthened (AssemblyFit), or that reconnect_flex lengthened (plan P3): its Distance3 becomes
        // the new length, as HVACDUCT sets it. The block must be in the database (after AppendEntity, or a clone) and open for write.
        internal static void SetDuctLength(BlockReference reference, double length)
        {
            if (!reference.IsDynamicBlock)
                return;
            foreach (DynamicBlockReferenceProperty property in reference.DynamicBlockReferencePropertyCollection)
            {
                if (!property.ReadOnly && string.Equals(property.PropertyName, "Distance3", StringComparison.OrdinalIgnoreCase))
                {
                    property.Value = length;
                    return;
                }
            }
        }

        // The visibility state of the local wall unit's dynamic block (set after AppendEntity, like every dynamic property).
        private static void SetVisibility(BlockReference reference, string state)
        {
            if (!reference.IsDynamicBlock)
                return;
            foreach (DynamicBlockReferenceProperty property in reference.DynamicBlockReferencePropertyCollection)
            {
                if (property.ReadOnly || property.PropertyName.IndexOf("Visibility", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                foreach (object allowed in property.GetAllowedValues())
                {
                    string text = allowed as string;
                    if (text != null && string.Equals(text.Trim(), state, StringComparison.OrdinalIgnoreCase))
                    {
                        property.Value = text;
                        return;
                    }
                }
            }
        }

        // [room id][index][kW][n][of] as HVACAI_PLACED, the first insertion {x, y, rotation}, the room outline's handle.
        private static ResultBuffer DraftTag(PlannedUnit unit, double x, double y)
        {
            double[] original = unit.Original ?? new[] { x, y, unit.Pose.Rotation };
            return new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, UnitSettings.DraftApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, unit.RoomId ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataInteger32, unit.Model.Index),
                new TypedValue((int)DxfCode.ExtendedDataReal, unit.Model.Kw),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)unit.Number),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)unit.OfCount),
                new TypedValue((int)DxfCode.ExtendedDataReal, original[0]),
                new TypedValue((int)DxfCode.ExtendedDataReal, original[1]),
                new TypedValue((int)DxfCode.ExtendedDataReal, original[2]),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, unit.RoomKey ?? ""));
        }

        /// <summary>
        /// HVACLOADUNITS Commit, one transaction: the units tagged HVACAI_PLACED for <paramref name="roomIds"/> are erased (as a new
        /// HVACPLACEUNITS run does), <paramref name="erase"/> are erased, and each of <paramref name="drafts"/> gets the HVACAI_PLACED tag
        /// [room id][index][kW][n][of] of its draft tag where it stands, its HVACAI_UNITDRAFT tag removed. Returns the units committed.
        /// </summary>
        internal static int CommitDrafts(Database db, ObjectId spaceId, IList<ObjectId> drafts, IList<ObjectId> erase,
            ICollection<string> roomIds, out int erasedEarlier, IList<ObjectId> draftParts = null, IList<ObjectId> eraseParts = null)
        {
            int committed = 0;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                EnsureRegApp(transaction, db, UnitSettings.PlacedApp);
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForWrite);
                erasedEarlier = EraseEarlier(transaction, space, roomIds);
                foreach (ObjectId id in erase)
                {
                    DBObject old = transaction.GetObject(id, OpenMode.ForWrite, true);
                    if (!old.IsErased)
                        old.Erase();
                }

                if (draftParts != null || eraseParts != null)
                    EnsureRegApp(transaction, db, UnitSettings.PartApp);
                foreach (ObjectId id in eraseParts ?? new ObjectId[0])
                {
                    DBObject old = transaction.GetObject(id, OpenMode.ForWrite, true);
                    if (!old.IsErased)
                        old.Erase();
                }

                // the draft parts of the committed units become HVACAI_UNITPART parts where they stand
                foreach (ObjectId id in draftParts ?? new ObjectId[0])
                {
                    Entity part = transaction.GetObject(id, OpenMode.ForWrite) as Entity;
                    if (part == null || part.IsErased)
                        continue;
                    TypedValue[] values;
                    using (ResultBuffer buffer = part.GetXDataForApplication(UnitSettings.PartDraftApp))
                    {
                        if (buffer == null)
                            continue;
                        values = buffer.AsArray();
                    }

                    if (values.Length < 5)
                        continue;
                    using (ResultBuffer clear = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, UnitSettings.PartDraftApp)))
                    {
                        part.XData = clear;
                    }

                    using (ResultBuffer tag = new ResultBuffer(
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, UnitSettings.PartApp), values[1], values[2], values[3], values[4]))
                    {
                        part.XData = tag;
                    }
                }

                foreach (ObjectId id in drafts)
                {
                    BlockReference reference = transaction.GetObject(id, OpenMode.ForWrite) as BlockReference;
                    if (reference == null || reference.IsErased)
                        continue;
                    TypedValue[] values;
                    using (ResultBuffer buffer = reference.GetXDataForApplication(UnitSettings.DraftApp))
                    {
                        if (buffer == null)
                            continue;
                        values = buffer.AsArray();
                    }

                    if (values.Length < 6)
                        continue;
                    using (ResultBuffer clear = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, UnitSettings.DraftApp)))
                    {
                        reference.XData = clear;
                    }

                    using (ResultBuffer tag = new ResultBuffer(
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, UnitSettings.PlacedApp),
                        values[1], values[2], values[3], values[4], values[5]))
                    {
                        reference.XData = tag;
                    }

                    committed++;
                }

                transaction.Commit();
            }

            return committed;
        }

        private static void EnsureLayer(Transaction transaction, Database db)
        {
            LayerTable table = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (table.Has(UnitSettings.UnitLayer))
                return;
            table.UpgradeOpen();
            LayerTableRecord record = new LayerTableRecord
            {
                Name = UnitSettings.UnitLayer,
                Color = Color.FromColorIndex(ColorMethod.ByAci, UnitSettings.UnitLayerColor)
            };
            table.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);
        }

        internal static void EnsureRegApp(Transaction transaction, Database db, string name)
        {
            RegAppTable table = (RegAppTable)transaction.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (table.Has(name))
                return;
            table.UpgradeOpen();
            RegAppTableRecord record = new RegAppTableRecord { Name = name };
            table.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);
        }

        // Erases the block references tagged HVACAI_PLACED for one of the room ids.
        private static int EraseEarlier(Transaction transaction, BlockTableRecord space, ICollection<string> roomIds)
        {
            int erased = 0;
            foreach (ObjectId id in space)
            {
                string dxf = id.ObjectClass.DxfName;
                if (dxf != "INSERT" && dxf != "LWPOLYLINE")
                    continue;
                Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null || entity.IsErased)
                    continue;
                // the units (HVACAI_PLACED) and the parts of their assemblies (HVACAI_UNITPART) of a room being redone
                string roomId = PlacedRoomId(entity, UnitSettings.PlacedApp);
                bool unit = roomId != null;
                if (roomId == null)
                    roomId = PlacedRoomId(entity, UnitSettings.PartApp);
                if (roomId == null || !roomIds.Contains(roomId))
                    continue;
                entity.UpgradeOpen();
                entity.Erase();
                if (unit)
                    erased++;
            }

            return erased;
        }

        /// <summary>The room id of an HVACAI_PLACED tag on an entity, or null when it has none.</summary>
        internal static string PlacedRoomId(Entity entity)
        {
            return PlacedRoomId(entity, UnitSettings.PlacedApp);
        }

        /// <summary>The room id of the tag of application <paramref name="app"/> (HVACAI_PLACED or HVACAI_UNITPART), or null when it has none.</summary>
        internal static string PlacedRoomId(Entity entity, string app)
        {
            using (ResultBuffer buffer = entity.GetXDataForApplication(app))
            {
                if (buffer == null)
                    return null;
                TypedValue[] values = buffer.AsArray();
                return values.Length >= 2 ? values[1].Value as string : null;
            }
        }

        /// <summary>
        /// Plan F0: a cassette model with the body of its block definition in <paramref name="db"/> (the closed polyline of largest area,
        /// UnitFootprint.Body), so a drawing that still holds an older cassette definition places it right; the model itself for the other
        /// families, when the block is not in the drawing or has no closed outline (the catalog footprint is used then). <paramref name="blockName"/>
        /// names the block when <paramref name="model"/> is null.
        /// </summary>
        internal static UnitModel DrawnFootprint(Transaction transaction, Database db, UnitFamily family, UnitModel model, string blockName = null)
        {
            string name = model != null ? model.BlockName : blockName;
            if (family == null || family.Mount != UnitMount.Cassette || string.IsNullOrEmpty(name))
                return model;
            BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (!table.Has(name))
                return model;
            BlockTableRecord record = (BlockTableRecord)transaction.GetObject(table[name], OpenMode.ForRead);
            List<double[][]> outlines = new List<double[][]>();
            foreach (ObjectId id in record)
            {
                Polyline line = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                if (line == null || line.NumberOfVertices < 3)
                    continue;
                Point2d first = line.GetPoint2dAt(0), last = line.GetPoint2dAt(line.NumberOfVertices - 1);
                if (!line.Closed && first.GetDistanceTo(last) > 1e-6)
                    continue;
                double[][] points = new double[line.NumberOfVertices][];
                for (int i = 0; i < line.NumberOfVertices; i++)
                {
                    Point2d point = line.GetPoint2dAt(i);
                    points[i] = new[] { point.X, point.Y };
                }

                outlines.Add(points);
            }

            return UnitFootprint.Apply(model, name, UnitFootprint.Body(outlines));
        }

        /// <summary><see cref="DrawnFootprint(Transaction, Database, UnitFamily, UnitModel, string)"/> in its own read-only transaction.</summary>
        internal static UnitModel DrawnFootprint(Database db, UnitFamily family, UnitModel model, string blockName = null)
        {
            if (family == null || family.Mount != UnitMount.Cassette)
                return model;
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                UnitModel drawn = DrawnFootprint(transaction, db, family, model, blockName);
                transaction.Commit();
                return drawn;
            }
        }

        // A plain plan symbol. Cassettes (plan F0): the base point at the middle of the body's -X edge, the body around (CentreX, CentreY);
        // the other families: the base point at the middle of the top edge, body below.
        private static ObjectId CreateFallback(
            Transaction transaction, Database db, BlockTable blockTable, UnitFamily family, string name)
        {
            blockTable.UpgradeOpen();
            BlockTableRecord record = new BlockTableRecord { Name = name, Origin = Point3d.Origin };
            ObjectId id = blockTable.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);

            bool cassette = family.Mount == UnitMount.Cassette;
            double cx = cassette ? family.CentreX : 0;
            double left = cx - family.Width / 2, right = cx + family.Width / 2;
            double top = cassette ? family.CentreY + family.Height / 2 : 0, bottom = top - family.Height;
            Polyline outline = new Polyline();
            outline.SetDatabaseDefaults(db);
            outline.AddVertexAt(0, new Point2d(left, bottom), 0, 0, 0);
            outline.AddVertexAt(1, new Point2d(right, bottom), 0, 0, 0);
            outline.AddVertexAt(2, new Point2d(right, top), 0, 0, 0);
            outline.AddVertexAt(3, new Point2d(left, top), 0, 0, 0);
            outline.Closed = true;
            Append(transaction, record, outline);
            Append(transaction, record, new Line(new Point3d(left, bottom, 0), new Point3d(right, top, 0)));
            Append(transaction, record, new Line(new Point3d(left, top, 0), new Point3d(right, bottom, 0)));
            Append(transaction, record, new Circle(new Point3d(cx, family.CentreY, 0), Vector3d.ZAxis, family.Width / 4));
            DBText label = new DBText();
            label.SetDatabaseDefaults(db);
            label.Height = 100;
            label.TextString = name;
            label.Position = new Point3d(left + 50, family.CentreY - family.Width / 4 - 150, 0);
            Append(transaction, record, label);
            return id;
        }

        private static void Append(Transaction transaction, BlockTableRecord record, Entity entity)
        {
            record.AppendEntity(entity);
            transaction.AddNewlyCreatedDBObject(entity, true);
        }
    }

    /// <summary>A placed (HVACAI_PLACED) or drafted (HVACAI_UNITDRAFT) unit block with the parts of its assembly (U5: move_unit and the move of the review).</summary>
    internal sealed class MovableUnit
    {
        public ObjectId Id;
        public bool Draft;
        public string RoomId = "";
        public int Number;

        /// <summary>Drafts: the handle of the room outline.</summary>
        public string RoomKey;
        public string BlockName = "";
        public double X;
        public double Y;
        public double RotationDeg;
        public readonly List<ObjectId> Parts = new List<ObjectId>();
    }

    /// <summary>
    /// Moves a unit with the parts of its assembly (tagged HVACAI_UNITPART / HVACAI_UNITPARTDRAFT with the room id and the unit number) as one rigid
    /// group, and reads what the checks of the move need. Callers run it in command context (one undo group).
    /// </summary>
    internal static class UnitMover
    {
        private static TypedValue[] Tag(Entity entity, string app)
        {
            using (ResultBuffer buffer = entity.GetXDataForApplication(app))
            {
                return buffer == null ? null : buffer.AsArray();
            }
        }

        /// <summary>The unit of a block reference (placed or draft), or null when it carries neither tag.</summary>
        internal static MovableUnit Read(Transaction transaction, ObjectId id)
        {
            BlockReference block = transaction.GetObject(id, OpenMode.ForRead) as BlockReference;
            if (block == null || block.IsErased)
                return null;
            bool draft = false;
            TypedValue[] values = Tag(block, UnitSettings.PlacedApp);
            if (values == null)
            {
                values = Tag(block, UnitSettings.DraftApp);
                draft = values != null;
            }

            if (values == null || values.Length < 6)
                return null;
            MovableUnit unit = new MovableUnit
            {
                Id = id,
                Draft = draft,
                RoomId = values[1].Value as string ?? "",
                Number = Convert.ToInt32(values[4].Value, System.Globalization.CultureInfo.InvariantCulture),
                BlockName = block.Name,
                X = block.Position.X,
                Y = block.Position.Y,
                RotationDeg = block.Rotation * 180.0 / Math.PI
            };
            if (draft && values.Length >= 10)
                unit.RoomKey = values[9].Value as string;
            return unit;
        }

        /// <summary>The units among the objects (placed ones and the drafts of an open review), in the order of the ids.</summary>
        internal static List<MovableUnit> FindUnits(Database db, IEnumerable<ObjectId> ids)
        {
            List<MovableUnit> units = new List<MovableUnit>();
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    MovableUnit unit = Read(transaction, id);
                    if (unit != null)
                        units.Add(unit);
                }

                transaction.Commit();
            }

            return units;
        }

        /// <summary>Finds the parts of the unit's assembly in model space: the same room id and unit number (drafts: and the same room outline).</summary>
        internal static void AttachParts(Database db, MovableUnit unit)
        {
            unit.Parts.Clear();
            string app = unit.Draft ? UnitSettings.PartDraftApp : UnitSettings.PartApp;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    string dxf = id.ObjectClass.DxfName;
                    if (id.IsErased || (dxf != "INSERT" && dxf != "LWPOLYLINE"))
                        continue;
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    TypedValue[] values = entity == null ? null : Tag(entity, app);
                    if (values == null || values.Length < 5)
                        continue;
                    if (!string.Equals(values[1].Value as string, unit.RoomId, StringComparison.OrdinalIgnoreCase)
                        || Convert.ToInt32(values[2].Value, System.Globalization.CultureInfo.InvariantCulture) != unit.Number)
                        continue;
                    if (unit.Draft && !string.IsNullOrEmpty(unit.RoomKey) && values.Length >= 6
                        && !string.Equals(values[5].Value as string, unit.RoomKey, StringComparison.OrdinalIgnoreCase))
                        continue;
                    unit.Parts.Add(id);
                }

                transaction.Commit();
            }
        }

        /// <summary>minX, minY, maxX, maxY of the unit block alone (null when it cannot be measured).</summary>
        internal static double[] UnitBox(Database db, MovableUnit unit)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                double[] box = BoxOf(transaction, unit.Id);
                transaction.Commit();
                return box;
            }
        }

        /// <summary>The drawn parts as the checks of the move read them (a REC_ duct block by its visible length, the others by their extents).</summary>
        internal static List<DrawnPart> DrawnParts(Database db, MovableUnit unit)
        {
            List<DrawnPart> parts = new List<DrawnPart>();
            string app = unit.Draft ? UnitSettings.PartDraftApp : UnitSettings.PartApp;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in unit.Parts)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    TypedValue[] values = entity == null ? null : Tag(entity, app);
                    double[] box = entity == null ? null : BoxOf(transaction, id);
                    if (values == null || values.Length < 5 || box == null)
                        continue;
                    DrawnPart part = new DrawnPart { Kind = values[3].Value as string ?? "", Id = values[4].Value as string ?? "", Box = box };
                    BlockReference block = entity as BlockReference;
                    if (block != null)
                        part.TrueName = block.IsDynamicBlock
                            ? ((BlockTableRecord)transaction.GetObject(block.DynamicBlockTableRecord, OpenMode.ForRead)).Name : block.Name;
                    Polyline polyline = entity as Polyline;
                    if (polyline != null && polyline.NumberOfVertices >= 2)
                    {
                        part.Vertices = new double[polyline.NumberOfVertices][];
                        for (int i = 0; i < part.Vertices.Length; i++)
                        {
                            Point3d p = polyline.GetPoint3dAt(i);
                            part.Vertices[i] = new[] { p.X, p.Y };
                        }
                    }

                    parts.Add(part);
                }

                transaction.Commit();
            }

            return parts;
        }

        /// <summary>The unit and its parts as one box.</summary>
        internal static double[] GroupBox(double[] unitBox, IEnumerable<DrawnPart> parts)
        {
            double[] box = { unitBox[0], unitBox[1], unitBox[2], unitBox[3] };
            foreach (DrawnPart part in parts)
            {
                box[0] = Math.Min(box[0], part.Box[0]);
                box[1] = Math.Min(box[1], part.Box[1]);
                box[2] = Math.Max(box[2], part.Box[2]);
                box[3] = Math.Max(box[3], part.Box[3]);
            }

            return box;
        }

        // A REC_ duct block by its visible outline (the extents hold fixed invisible helper polylines): from the base point along the block's
        // X axis for Distance3, W / 2 either side. Anything else by its extents.
        private static double[] BoxOf(Transaction transaction, ObjectId id)
        {
            Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
            if (entity == null)
                return null;
            BlockReference block = entity as BlockReference;
            if (block != null && block.IsDynamicBlock)
            {
                string name = ((BlockTableRecord)transaction.GetObject(block.DynamicBlockTableRecord, OpenMode.ForRead)).Name;
                System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(name, @"^REC_(\d+(?:\.\d+)?)x",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                double length = match.Success ? UnitPlacementWriter.DuctLength(block) : 0;
                if (length > 0)
                {
                    double width = double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * Math.Abs(block.ScaleFactors.Y);
                    double angle = block.Rotation + (block.ScaleFactors.X < 0 ? Math.PI : 0);
                    double dx = Math.Cos(angle), dy = Math.Sin(angle), reach = length * Math.Abs(block.ScaleFactors.X);
                    double[] xs = new double[4], ys = new double[4];
                    int k = 0;
                    foreach (double along in new[] { 0.0, reach })
                    {
                        foreach (double across in new[] { -width / 2, width / 2 })
                        {
                            xs[k] = block.Position.X + dx * along - dy * across;
                            ys[k] = block.Position.Y + dy * along + dx * across;
                            k++;
                        }
                    }

                    return new[] { xs.Min(), ys.Min(), xs.Max(), ys.Max() };
                }
            }

            try
            {
                Extents3d extents = entity.GeometricExtents;
                return new[] { extents.MinPoint.X, extents.MinPoint.Y, extents.MaxPoint.X, extents.MaxPoint.Y };
            }
            catch (System.Exception)
            {
                return null;
            }
        }

        /// <summary>Moves the part <paramref name="partId"/> (a block: box, VCD, diffuser) of the unit's assembly so that its insertion point is (x, y); false when it is not there.</summary>
        internal static bool MovePart(Database db, MovableUnit unit, string partId, double x, double y)
        {
            string app = unit.Draft ? UnitSettings.PartDraftApp : UnitSettings.PartApp;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in unit.Parts)
                {
                    BlockReference block = transaction.GetObject(id, OpenMode.ForRead) as BlockReference;
                    TypedValue[] values = block == null || block.IsErased ? null : Tag(block, app);
                    if (values == null || values.Length < 5 || !string.Equals(values[4].Value as string, partId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    block.UpgradeOpen();
                    block.TransformBy(Matrix3d.Displacement(new Vector3d(x - block.Position.X, y - block.Position.Y, 0)));
                    transaction.Commit();
                    return true;
                }

                transaction.Commit();
            }

            return false;
        }

        /// <summary>
        /// reconnect_flex (plan P2): each flexible duct of the unit's assembly drawn again by FlexDuctCore between its end parts where they are drawn
        /// now; <paramref name="sample"/> (the assembly the unit was placed with) says which parts end each duct and where on them. Plan P3, rigid duct
        /// first (answer 9): when diffusers were moved further from the unit, the straight REC_ duct before them is lengthened first
        /// (AssemblyStretch: Distance3, and what its far end carries moves with it) and the flexible ducts take the rest; <paramref name="notes"/> gets
        /// one line per lengthened duct. Returns the number of ducts drawn again; <paramref name="warnings"/> gets those over the maximum (or under
        /// the minimum), with the part id.
        /// </summary>
        internal static int ReconnectFlex(Database db, MovableUnit unit, AssemblySample sample, double maxFlexMm, List<string> warnings,
            List<string> notes = null)
        {
            int redrawn = 0;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                DrawnAssembly drawn = ReadAssembly(transaction, unit);
                Dictionary<string, PartPose> poses = drawn.Poses;
                Dictionary<string, ObjectId> flexes = drawn.Flexes;
                Dictionary<string, ObjectId> parts = drawn.Parts;
                Dictionary<string, double> ductLengths = drawn.DuctLengths;
                Dictionary<string, IList<double[]>> polylines = drawn.Polylines;

                // plan P3: the rigid ducts first, then the flexible ducts are drawn from where the carried parts now stand
                foreach (DuctStretch stretch in AssemblyStretch.ForMovedEnds(sample, poses, ductLengths, polylines))
                {
                    BlockReference duct = (BlockReference)transaction.GetObject(parts[stretch.DuctId], OpenMode.ForWrite);
                    UnitPlacementWriter.SetDuctLength(duct, stretch.LengthMm);
                    Matrix3d shift = Matrix3d.Displacement(new Vector3d(stretch.Dx, stretch.Dy, 0));
                    foreach (string carried in stretch.Carried)
                    {
                        ObjectId id;
                        if (!parts.TryGetValue(carried, out id))
                            continue;
                        Entity entity = (Entity)transaction.GetObject(id, OpenMode.ForWrite);
                        entity.TransformBy(shift);
                        BlockReference block = entity as BlockReference;
                        if (block != null)
                            poses[carried] = new PartPose(block.Position.X, block.Position.Y, block.Rotation, block.ScaleFactors.X, block.ScaleFactors.Y);
                    }

                    if (notes != null)
                        notes.Add(stretch.DuctId + ": rigid duct lengthened by " + stretch.AddedMm.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                                  + " mm to " + stretch.LengthMm.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " mm");
                }

                foreach (KeyValuePair<string, ObjectId> pair in flexes)
                {
                    Polyline polyline = (Polyline)transaction.GetObject(pair.Value, OpenMode.ForRead);
                    FlexDuct flex = FlexDuctCore.Reconnect(sample, pair.Key, poses, Points(polyline), maxFlexMm);
                    if (flex == null)
                        continue;
                    polyline.UpgradeOpen();
                    UnitPlacementWriter.SetVertices(polyline, flex.Vertices);
                    redrawn++;
                    foreach (string warning in flex.Warnings)
                        warnings.Add(pair.Key + ": " + warning);
                }

                transaction.Commit();
            }

            return redrawn;
        }

        // The drawn parts of a unit's assembly by part id: entities, insert poses, REC_ lengths (Distance3), polyline vertices, kinds.
        private sealed class DrawnAssembly
        {
            internal readonly Dictionary<string, PartPose> Poses = new Dictionary<string, PartPose>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, ObjectId> Flexes = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, ObjectId> Parts = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, double> DuctLengths = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, IList<double[]>> Polylines = new Dictionary<string, IList<double[]>>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, string> Kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private static DrawnAssembly ReadAssembly(Transaction transaction, MovableUnit unit)
        {
            string app = unit.Draft ? UnitSettings.PartDraftApp : UnitSettings.PartApp;
            DrawnAssembly drawn = new DrawnAssembly();
            foreach (ObjectId id in unit.Parts)
            {
                Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                TypedValue[] values = entity == null || entity.IsErased ? null : Tag(entity, app);
                if (values == null || values.Length < 5)
                    continue;
                string partId = values[4].Value as string ?? "";
                drawn.Parts[partId] = id;
                drawn.Kinds[partId] = values[3].Value as string ?? "";
                BlockReference block = entity as BlockReference;
                Polyline polyline = entity as Polyline;
                if (block != null)
                {
                    drawn.Poses[partId] = new PartPose(block.Position.X, block.Position.Y, block.Rotation, block.ScaleFactors.X, block.ScaleFactors.Y);
                    double length = block.IsDynamicBlock ? UnitPlacementWriter.DuctLength(block) : 0;
                    if (length > 0)
                        drawn.DuctLengths[partId] = length;
                }
                else if (polyline != null)
                {
                    drawn.Polylines[partId] = Points(polyline);
                    if (drawn.Kinds[partId] == "flex")
                        drawn.Flexes[partId] = id;
                }
            }

            return drawn;
        }

        /// <summary>The kind of each drawn part of the unit's assembly, by part id (to find the sample it was placed with, AssemblyLibrary.SampleOfDrawn).</summary>
        internal static Dictionary<string, string> PartKinds(Database db, MovableUnit unit)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                Dictionary<string, string> kinds = ReadAssembly(transaction, unit).Kinds;
                transaction.Commit();
                return kinds;
            }
        }

        /// <summary>move_unit keep_diffusers (plan P3): how each drawn part moves when the unit moves by (dx, dy) and its supply diffusers stay (AssemblyStretch.ForUnitMove).</summary>
        internal static UnitMoveStretch KeepDiffusersPlan(Database db, MovableUnit unit, AssemblySample sample, double dx, double dy)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                DrawnAssembly drawn = ReadAssembly(transaction, unit);
                transaction.Commit();
                return AssemblyStretch.ForUnitMove(sample, drawn.Poses, drawn.DuctLengths, drawn.Parts.Keys, dx, dy);
            }
        }

        /// <summary>
        /// move_unit keep_diffusers (plan P3, rigid duct first): the unit moves by (dx, dy), each part by its own displacement of <paramref name="plan"/>
        /// (the supply diffusers stay), the REC_ duct in between gets its new Distance3, then the flexible ducts are drawn again between their ends
        /// (<see cref="ReconnectFlex"/>). Returns the number of flexible ducts drawn again; <paramref name="notes"/> gets the duct change.
        /// </summary>
        internal static int MoveKeepingDiffusers(Database db, MovableUnit unit, AssemblySample sample, UnitMoveStretch plan, double dx, double dy,
            double maxFlexMm, List<string> warnings, List<string> notes)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                DrawnAssembly drawn = ReadAssembly(transaction, unit);
                Entity block = transaction.GetObject(unit.Id, OpenMode.ForWrite) as Entity;
                if (block != null && !block.IsErased)
                    block.TransformBy(Matrix3d.Displacement(new Vector3d(dx, dy, 0)));
                foreach (ObjectId id in unit.Parts)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForWrite) as Entity;
                    if (entity == null || entity.IsErased)
                        continue;
                    string partId = drawn.Parts.FirstOrDefault(p => p.Value == id).Key;
                    double[] shift;
                    if (partId == null || !plan.Shift.TryGetValue(partId, out shift))
                        shift = new[] { dx, dy };
                    if (Math.Abs(shift[0]) > 1e-12 || Math.Abs(shift[1]) > 1e-12)
                        entity.TransformBy(Matrix3d.Displacement(new Vector3d(shift[0], shift[1], 0)));
                }

                ObjectId ductId;
                if (plan.DuctId != null && drawn.Parts.TryGetValue(plan.DuctId, out ductId))
                {
                    UnitPlacementWriter.SetDuctLength((BlockReference)transaction.GetObject(ductId, OpenMode.ForWrite), plan.LengthMm);
                    if (notes != null)
                        notes.Add(plan.DuctId + ": rigid duct " + (plan.ChangeMm >= 0 ? "lengthened" : "shortened") + " by "
                                  + Math.Abs(plan.ChangeMm).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " mm to "
                                  + plan.LengthMm.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " mm"
                                  + (plan.AtMinimum ? " (its minimum; the parts past it moved on)" : ""));
                }

                transaction.Commit();
            }

            return ReconnectFlex(db, unit, sample, maxFlexMm, warnings, notes);
        }

        private static List<double[]> Points(Polyline polyline)
        {
            List<double[]> vertices = new List<double[]>();
            for (int i = 0; i < polyline.NumberOfVertices; i++)
            {
                Point2d p = polyline.GetPoint2dAt(i);
                vertices.Add(new[] { p.X, p.Y });
            }

            return vertices;
        }

        /// <summary>Rotates the unit and its parts about (pivotX, pivotY) by <paramref name="rotateRad"/>, then moves them by (dx, dy), in one transaction.</summary>
        internal static void Apply(Database db, MovableUnit unit, double dx, double dy, double rotateRad, double pivotX, double pivotY)
        {
            Matrix3d matrix = Matrix3d.Displacement(new Vector3d(dx, dy, 0));
            if (Math.Abs(rotateRad) > 1e-12)
                matrix = matrix * Matrix3d.Rotation(rotateRad, Vector3d.ZAxis, new Point3d(pivotX, pivotY, 0));
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                List<ObjectId> all = new List<ObjectId> { unit.Id };
                all.AddRange(unit.Parts);
                foreach (ObjectId id in all)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForWrite) as Entity;
                    if (entity != null && !entity.IsErased)
                        entity.TransformBy(matrix);
                }

                transaction.Commit();
            }
        }
    }
}
