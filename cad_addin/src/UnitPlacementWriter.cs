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

                    double[] at = UnitPlacer.InsertionPoint(unit.Pose, unit.Family, unit.Model);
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
                if (part.Source.CutMm > 0)
                    SetDuctLength(block, part.Source.LengthMm);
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

        // A REC_ duct block that the fit shortened (AssemblyFit): its Distance3 becomes the shortened length.
        private static void SetDuctLength(BlockReference reference, double length)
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

        private static void EnsureRegApp(Transaction transaction, Database db, string name)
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

        // A plain plan symbol with the template cassettes' base point (middle of the top edge, body below).
        private static ObjectId CreateFallback(
            Transaction transaction, Database db, BlockTable blockTable, UnitFamily family, string name)
        {
            blockTable.UpgradeOpen();
            BlockTableRecord record = new BlockTableRecord { Name = name, Origin = Point3d.Origin };
            ObjectId id = blockTable.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);

            double hw = family.Width / 2, top = 0, bottom = -family.Height;
            Polyline outline = new Polyline();
            outline.SetDatabaseDefaults(db);
            outline.AddVertexAt(0, new Point2d(-hw, bottom), 0, 0, 0);
            outline.AddVertexAt(1, new Point2d(hw, bottom), 0, 0, 0);
            outline.AddVertexAt(2, new Point2d(hw, top), 0, 0, 0);
            outline.AddVertexAt(3, new Point2d(-hw, top), 0, 0, 0);
            outline.Closed = true;
            Append(transaction, record, outline);
            Append(transaction, record, new Line(new Point3d(-hw, bottom, 0), new Point3d(hw, top, 0)));
            Append(transaction, record, new Line(new Point3d(-hw, top, 0), new Point3d(hw, bottom, 0)));
            Append(transaction, record, new Circle(new Point3d(0, family.CentreY, 0), Vector3d.ZAxis, family.Width / 4));
            DBText label = new DBText();
            label.SetDatabaseDefaults(db);
            label.Height = 100;
            label.TextString = name;
            label.Position = new Point3d(-hw + 50, family.CentreY - family.Width / 4 - 150, 0);
            Append(transaction, record, label);
            return id;
        }

        private static void Append(Transaction transaction, BlockTableRecord record, Entity entity)
        {
            record.AppendEntity(entity);
            transaction.AddNewlyCreatedDBObject(entity, true);
        }
    }
}
