using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using HvacAiCadAddin.Commands;

namespace HvacAiCadAddin.Vrv
{
    /// <summary>The indoor units read from a selection, and what was left out and why.</summary>
    internal sealed class IndoorReadResult
    {
        public readonly List<OduIndoorUnit> Units = new List<OduIndoorUnit>();
        public readonly List<string> Skipped = new List<string>();
    }

    // Reads the capacity of each selected indoor unit block, for HVACPLACEODU and HVACRISER. The sources
    // are the ones HVACREFRIG reads (RefrigCapacityReader.cs), but by block instead of by pipe end: the
    // HVACAI_PLACED data of HVACPLACEUNITS, a block name with "<number> kW" (FCU-CAS-2.8 kW), and a
    // HVAC-NAME OF EQUIPMENTS label (its PROPERTIES attribute has "<number> kW"). Outdoor units tagged
    // HVACAI_ODU and blocks without a capacity are skipped and reported.
    internal static class VrvUnitReader
    {
        internal static IndoorReadResult Read(Database db, IEnumerable<ObjectId> ids)
        {
            IndoorReadResult result = new IndoorReadResult();
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    if (id.IsNull || id.IsErased)
                        continue;
                    BlockReference block = transaction.GetObject(id, OpenMode.ForRead) as BlockReference;
                    if (block == null || block is Table)
                        continue;

                    string name = EffectiveName(transaction, block);
                    string handle = block.Handle.ToString();
                    if (HasApp(block, OduSettings.OduApp))
                    {
                        result.Skipped.Add(handle + " " + name + ": an outdoor unit");
                        continue;
                    }

                    OduIndoorUnit unit = null;
                    IList<object> placed = ReadValues(block, IndoorCapacity.PlacedApp);
                    if (placed.Count > 0)
                        IndoorCapacity.TryFromPlacedTag(placed, name, out unit);
                    if (unit == null && !string.IsNullOrEmpty(name))
                    {
                        if (string.Equals(name, IndoorCapacity.LabelBlockName, StringComparison.OrdinalIgnoreCase))
                        {
                            string title = null;
                            string properties = null;
                            foreach (ObjectId attributeId in block.AttributeCollection)
                            {
                                AttributeReference attribute =
                                    transaction.GetObject(attributeId, OpenMode.ForRead) as AttributeReference;
                                if (attribute == null)
                                    continue;
                                if (string.Equals(attribute.Tag, "TITLE", StringComparison.OrdinalIgnoreCase))
                                    title = attribute.TextString;
                                else if (string.Equals(attribute.Tag, "PROPERTIES", StringComparison.OrdinalIgnoreCase))
                                    properties = attribute.TextString;
                            }

                            IndoorCapacity.TryFromLabel(title, properties, out unit);
                        }
                        else if (IndoorCapacity.TryFromName(name, out unit))
                        {
                            unit.BlockName = name;
                        }
                    }

                    if (unit == null)
                    {
                        result.Skipped.Add(handle + " " + (string.IsNullOrEmpty(name) ? "(unnamed block)" : name)
                            + ": no capacity (no HVACAI_PLACED data, no \"n kW\" in the name or label)");
                        continue;
                    }

                    unit.Handle = handle;
                    unit.X = block.Position.X;
                    unit.Y = block.Position.Y;
                    result.Units.Add(unit);
                }

                transaction.Commit();
            }

            return result;
        }

        internal static string EffectiveName(Transaction transaction, BlockReference block)
        {
            try
            {
                ObjectId definitionId = block.IsDynamicBlock ? block.DynamicBlockTableRecord : block.BlockTableRecord;
                BlockTableRecord definition = transaction.GetObject(definitionId, OpenMode.ForRead) as BlockTableRecord;
                return definition == null ? null : definition.Name;
            }
            catch (System.Exception)
            {
                return null;
            }
        }

        internal static bool HasApp(Entity entity, string app)
        {
            using (ResultBuffer buffer = entity.GetXDataForApplication(app))
                return buffer != null;
        }

        /// <summary>The xdata values of an application in order, the 1001 name first; empty when there are none.</summary>
        internal static IList<object> ReadValues(Entity entity, string app)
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

        internal static void EnsureLayer(Transaction transaction, Database db, string name, short colour)
        {
            LayerTable table = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (table.Has(name))
                return;
            table.UpgradeOpen();
            LayerTableRecord record = new LayerTableRecord
            {
                Name = name,
                Color = Color.FromColorIndex(ColorMethod.ByAci, colour)
            };
            table.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);
        }
    }

    internal sealed class OduWriteRequest
    {
        /// <summary>
        /// The block of each module (the template's own, the nearest one, or a name to draw a simple block under),
        /// in the order of Plan.Modules. Local mode: the one block of the outdoor unit, Plan.Modules being empty.
        /// </summary>
        public IList<OduBlockChoice> Blocks;
        /// <summary>The base point: the middle of the top edge of the whole cluster.</summary>
        public double X;
        public double Y;
        public double Rotation;
        public OduPlan Plan;
        public string LabelText;
        public bool WriteLabel;
        public double TextHeight;
        /// <summary>An earlier tagged outdoor unit to replace (any module; with the other modules and the label), or ObjectId.Null.</summary>
        public ObjectId ReplaceId;
        /// <summary>Local mode (step U4c): the handle of the local indoor unit this outdoor unit serves; added as a last 1000 value of HVACAI_ODU (null: VRV).</summary>
        public string LinkedHandle;
    }

    internal sealed class OduWriteResult
    {
        public bool Replaced;
        /// <summary>The handle of the block, or of the first module (the system id in the tags).</summary>
        public string Handle;
        /// <summary>The handles of all modules, left to right.</summary>
        public readonly List<string> Handles = new List<string>();
        public readonly List<string> Notes = new List<string>();
    }

    // Writes the HVACPLACEODU result in one transaction (one undo group). The block and the two layers
    // come from the template drawing (CAD\MEP_DWT_3.dwg) before the transaction; when the template does not
    // have the block, a simple block of the same name is drawn (rectangle, fan circles and the name) with
    // the template's base point (middle of the top edge, body below). The outdoor unit is one BlockReference
    // per module on EIA_1 MECHANICAL EQUIPMENT, each tagged HVACAI_ODU: [1001][1070 HP of the system]
    // [1071 outdoor index][1071 indoor total index][1040 ratio %][1070 indoor unit count], then for a VRV system
    // [1070 module HP][1070 module number from 1][1070 module count][1000 system id = handle of the first
    // module], or for a local one [1000 handle of its indoor unit]. The label is one MText on the template's
    // annotation layer tagged HVACAI_ODULABEL: [1001][1000 system id]; it moves with a replace.
    internal static class OduWriter
    {
        internal static OduWriteResult Write(Database db, ObjectId spaceId, OduWriteRequest request, TemplateSource template)
        {
            OduWriteResult result = new OduWriteResult();

            if (template != null)
            {
                List<string> wanted = new List<string>();
                foreach (OduBlockChoice block in request.Blocks)
                {
                    if (!block.Fallback && !wanted.Contains(block.BlockName))
                        wanted.Add(block.BlockName);
                }

                if (wanted.Count > 0)
                {
                    List<string> missing;
                    template.ImportBlocks(db, wanted, out missing);
                    if (missing.Count > 0)
                        result.Notes.Add("Not in the template, drawn as a simple block: " + string.Join(", ", missing));
                }

                List<string> missingLayers;
                template.ImportLayers(db, new[] { OduSettings.UnitLayer, OduSettings.LabelLayer }, out missingLayers);
            }
            else
            {
                result.Notes.Add("Template drawing not available: a simple block is used if the block is missing.");
            }

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                VrvUnitReader.EnsureLayer(transaction, db, OduSettings.UnitLayer, OduSettings.LayerColor);
                VrvUnitReader.EnsureLayer(transaction, db, OduSettings.LabelLayer, OduSettings.LayerColor);
                VrvUnitReader.EnsureRegApp(transaction, db, OduSettings.OduApp);
                VrvUnitReader.EnsureRegApp(transaction, db, OduSettings.LabelApp);

                BlockTable blockTable = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForWrite);

                if (!request.ReplaceId.IsNull)
                    result.Replaced = EraseEarlier(transaction, space, request.ReplaceId, result.Notes);

                OduPlan plan = request.Plan;
                OduLayout layout = OduCombinations.Layout(plan.Modules.Length > 0 ? plan.Modules : new[] { plan.Hp });
                for (int i = 0; i < layout.Modules.Count; i++)
                {
                    OduModule module = layout.Modules[i];
                    string blockName = request.Blocks[i].BlockName;
                    ObjectId definition;
                    if (blockTable.Has(blockName))
                        definition = blockTable[blockName];
                    else
                    {
                        result.Notes.Add(blockName + " is drawn as a simple block.");
                        definition = CreateFallback(transaction, db, blockTable, blockName, module.Hp);
                    }

                    double x, y;
                    OduLayout.ToWorld(request.X, request.Y, request.Rotation, module.OffsetX, 0, out x, out y);
                    BlockReference reference = new BlockReference(new Point3d(x, y, 0), definition);
                    reference.SetDatabaseDefaults(db);
                    reference.Layer = OduSettings.UnitLayer;
                    reference.Rotation = request.Rotation;
                    space.AppendEntity(reference);
                    transaction.AddNewlyCreatedDBObject(reference, true);
                    result.Handles.Add(reference.Handle.ToString());
                    if (i == 0)
                        result.Handle = result.Handles[0];

                    using (ResultBuffer tag = new ResultBuffer(
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, OduSettings.OduApp),
                        new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)plan.Hp),
                        new TypedValue((int)DxfCode.ExtendedDataInteger32, plan.OduIndex),
                        new TypedValue((int)DxfCode.ExtendedDataInteger32, plan.IndoorTotal),
                        new TypedValue((int)DxfCode.ExtendedDataReal, plan.Ratio),
                        new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)plan.UnitCount)))
                    {
                        if (request.LinkedHandle != null)
                            tag.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, request.LinkedHandle));
                        else if (plan.Modules.Length > 0)
                        {
                            tag.Add(new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)module.Hp));
                            tag.Add(new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)module.Number));
                            tag.Add(new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)layout.Modules.Count));
                            tag.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, result.Handle));
                        }

                        reference.XData = tag;
                    }
                }

                if (request.WriteLabel)
                {
                    double localX, localY, labelX, labelY;
                    layout.LabelOffset(request.TextHeight, out localX, out localY);
                    OduLayout.ToWorld(request.X, request.Y, request.Rotation, localX, localY, out labelX, out labelY);
                    MText label = new MText();
                    label.SetDatabaseDefaults(db);
                    label.Layer = OduSettings.LabelLayer;
                    label.TextHeight = request.TextHeight;
                    label.Attachment = AttachmentPoint.TopLeft;
                    label.Location = new Point3d(labelX, labelY, 0);
                    label.Contents = request.LabelText;
                    space.AppendEntity(label);
                    transaction.AddNewlyCreatedDBObject(label, true);
                    using (ResultBuffer tag = new ResultBuffer(
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, OduSettings.LabelApp),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, result.Handle)))
                    {
                        label.XData = tag;
                    }
                }

                transaction.Commit();
            }

            return result;
        }

        // Erases the outdoor unit the picked block belongs to, with its label. A unit without module data (placed
        // before the modules existed, or a local one) is that one block and every MText tagged with its handle.
        private static bool EraseEarlier(Transaction transaction, BlockTableRecord space, ObjectId oldId, List<string> notes)
        {
            Entity old = transaction.GetObject(oldId, OpenMode.ForRead) as Entity;
            if (old == null || old.IsErased)
                return false;

            OduModulePart picked = ReadPart(old as BlockReference);
            if (picked != null)
            {
                EraseSystem(transaction, space, picked, notes);
                old.UpgradeOpen();
                old.Erase();
                return true;
            }

            string handle = old.Handle.ToString();

            foreach (ObjectId id in space)
            {
                if (id.ObjectClass.DxfName != "MTEXT")
                    continue;
                MText text = transaction.GetObject(id, OpenMode.ForRead) as MText;
                if (text == null || text.IsErased)
                    continue;
                IList<object> values = VrvUnitReader.ReadValues(text, OduSettings.LabelApp);
                if (values.Count >= 2 && string.Equals(values[1] as string, handle, StringComparison.OrdinalIgnoreCase))
                {
                    text.UpgradeOpen();
                    text.Erase();
                }
            }

            old.UpgradeOpen();
            old.Erase();
            return true;
        }

        // Erases the other modules and the label of the picked module's system (OduReplace chooses them).
        private static void EraseSystem(
            Transaction transaction, BlockTableRecord space, OduModulePart picked, List<string> notes)
        {
            List<OduModulePart> modules = new List<OduModulePart>();
            List<OduLabelPart> labels = new List<OduLabelPart>();
            Dictionary<string, Entity> byHandle = new Dictionary<string, Entity>(StringComparer.OrdinalIgnoreCase);
            foreach (ObjectId id in space)
            {
                string type = id.ObjectClass.DxfName;
                if (type != "INSERT" && type != "MTEXT")
                    continue;
                Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null || entity.IsErased)
                    continue;

                MText text = entity as MText;
                if (text != null)
                {
                    IList<object> values = VrvUnitReader.ReadValues(text, OduSettings.LabelApp);
                    if (values.Count < 2 || !(values[1] is string))
                        continue;
                    labels.Add(new OduLabelPart
                    {
                        Handle = text.Handle.ToString(),
                        System = (string)values[1],
                        X = text.Location.X,
                        Y = text.Location.Y,
                        TextHeight = text.TextHeight
                    });
                }
                else
                {
                    OduModulePart part = ReadPart(entity as BlockReference);
                    if (part == null)
                        continue;
                    modules.Add(part);
                }

                byHandle[entity.Handle.ToString()] = entity;
            }

            OduReplaceChoice choice = OduReplace.Choose(picked, modules, labels);
            notes.AddRange(choice.Notes);
            List<string> handles = new List<string>(choice.ModuleHandles);
            if (choice.LabelHandle != null)
                handles.Add(choice.LabelHandle);
            foreach (string handle in handles)
            {
                Entity entity = byHandle[handle];
                entity.UpgradeOpen();
                entity.Erase();
            }
        }

        /// <summary>A module of a VRV outdoor unit with its place; null for any other block.</summary>
        internal static OduModulePart ReadPart(BlockReference block)
        {
            if (block == null)
                return null;
            OduModuleTag tag = OduModuleTag.Read(VrvUnitReader.ReadValues(block, OduSettings.OduApp));
            if (tag == null)
                return null;
            // The world direction of the block's X axis, so that a mirrored cluster is followed too.
            Vector3d axis = block.BlockTransform.CoordinateSystem3d.Xaxis;
            return new OduModulePart
            {
                Handle = block.Handle.ToString(),
                Tag = tag,
                X = block.Position.X,
                Y = block.Position.Y,
                Rotation = Math.Atan2(axis.Y, axis.X)
            };
        }

        /// <summary>The HP of the system stored on an outdoor unit tagged HVACAI_ODU (any module), or 0.</summary>
        internal static int ReadHp(Entity entity)
        {
            IList<object> values = VrvUnitReader.ReadValues(entity, OduSettings.OduApp);
            if (values.Count < 2)
                return 0;
            return values[1] is short ? (short)values[1] : values[1] is int ? (int)values[1] : 0;
        }

        // A plain plan symbol with the template ODU blocks' base point (middle of the top edge, body below).
        private static ObjectId CreateFallback(
            Transaction transaction, Database db, BlockTable blockTable, string name, int hp)
        {
            double width, height;
            OduPlanner.Footprint(hp, out width, out height);

            if (!blockTable.IsWriteEnabled) // open for write already after the first drawn module
                blockTable.UpgradeOpen();
            BlockTableRecord record = new BlockTableRecord { Name = name, Origin = Point3d.Origin };
            ObjectId id = blockTable.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);

            double hw = width / 2, top = 0, bottom = -height;
            Polyline outline = new Polyline();
            outline.SetDatabaseDefaults(db);
            outline.AddVertexAt(0, new Point2d(-hw, bottom), 0, 0, 0);
            outline.AddVertexAt(1, new Point2d(hw, bottom), 0, 0, 0);
            outline.AddVertexAt(2, new Point2d(hw, top), 0, 0, 0);
            outline.AddVertexAt(3, new Point2d(-hw, top), 0, 0, 0);
            outline.Closed = true;
            Append(transaction, record, outline);

            // One fan circle per 930 mm of width.
            int fans = Math.Max(1, (int)Math.Round(width / 930.0));
            double cell = width / fans;
            double radius = Math.Min(cell, height) * 0.38;
            for (int i = 0; i < fans; i++)
            {
                double cx = -hw + cell * (i + 0.5);
                Append(transaction, record, new Circle(new Point3d(cx, -height / 2, 0), Vector3d.ZAxis, radius));
            }

            DBText label = new DBText();
            label.SetDatabaseDefaults(db);
            label.Height = 100;
            label.TextString = name;
            label.Position = new Point3d(-hw + 50, bottom + 50, 0);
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
