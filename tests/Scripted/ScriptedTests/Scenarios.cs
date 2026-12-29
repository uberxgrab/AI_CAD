using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using HvacAiCadAddin.Commands;

namespace ScriptedTests
{
    // The scenario drawings of tests\Scripted. Each one is built from a blank Database (rough networks as LINEs and
    // LWPOLYLINEs, duct, unit and label blocks imported from a COPY of the template through TemplateSource) and saved
    // as a DWG; the script of the same name (tests\Scripted\scenarios\<name>.scr) then runs the command on it.
    // Everything is plain millimetres. The code is AutoCAD-first and mapped to ZWCAD like the other test suites.
    internal sealed class Scenario
    {
        public string Name;
        public Action<ScenarioBuilder> Build;
    }

    internal sealed class ScenarioBuilder
    {
        internal const string SupplyLayer = "EIA_1 SUPPLY AIR";
        internal const string EquipmentLayer = "EIA_1 MECHANICAL EQUIPMENT";
        internal const string RoughLayer = "ROUGH";

        private readonly TemplateSource _template;

        internal ScenarioBuilder(Database db, TemplateSource template)
        {
            Db = db;
            _template = template;
        }

        internal Database Db { get; private set; }

        // ---------------------------------------------------------------- template

        internal void ImportBlocks(params string[] names)
        {
            List<string> missing;
            _template.ImportBlocks(Db, names, out missing);
            if (missing.Count > 0)
                throw new InvalidOperationException("template lacks blocks: " + string.Join(", ", missing));
        }

        internal void ImportLayers(params string[] names)
        {
            List<string> missing;
            _template.ImportLayers(Db, names, out missing);
            if (missing.Count > 0)
                throw new InvalidOperationException("template lacks layers: " + string.Join(", ", missing));
        }

        internal void PlainLayer(string name)
        {
            using (Transaction transaction = Db.TransactionManager.StartTransaction())
            {
                LayerTable layers = (LayerTable)transaction.GetObject(Db.LayerTableId, OpenMode.ForWrite);
                if (!layers.Has(name))
                {
                    LayerTableRecord layer = new LayerTableRecord { Name = name };
                    layers.Add(layer);
                    transaction.AddNewlyCreatedDBObject(layer, true);
                }

                transaction.Commit();
            }
        }

        // ---------------------------------------------------------------- entities

        // By id: a layer name resolves against the working database, not against a side database.
        private void SetLayer(Transaction transaction, Entity entity, string layer)
        {
            LayerTable layers = (LayerTable)transaction.GetObject(Db.LayerTableId, OpenMode.ForRead);
            if (!layers.Has(layer))
                throw new InvalidOperationException("layer " + layer + " is not in the drawing");
            entity.LayerId = layers[layer];
        }

        // after: runs once the entity is in the database. Xdata is set there: ZWCAD resolves the application name against the
        // entity's own database (eRegappIdNotFound before AppendEntity in a side database); AutoCAD accepts either.
        private void Append(Func<Transaction, Entity> make, Action<Entity> after = null)
        {
            using (Transaction transaction = Db.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(Db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(
                    table[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                Entity entity = make(transaction);
                model.AppendEntity(entity);
                transaction.AddNewlyCreatedDBObject(entity, true);
                if (after != null)
                    after(entity);
                transaction.Commit();
            }
        }

        internal void Line(string layer, double x1, double y1, double x2, double y2)
        {
            Append(t =>
            {
                Line line = new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));
                line.SetDatabaseDefaults(Db);
                SetLayer(t, line, layer);
                return line;
            });
        }

        internal void Poly(string layer, params double[] xy)
        {
            Append(t =>
            {
                Autodesk.AutoCAD.DatabaseServices.Polyline polyline = new Autodesk.AutoCAD.DatabaseServices.Polyline();
                polyline.SetDatabaseDefaults(Db);
                for (int i = 0; i + 1 < xy.Length; i += 2)
                    polyline.AddVertexAt(i / 2, new Point2d(xy[i], xy[i + 1]), 0, 0, 0);
                SetLayer(t, polyline, layer);
                return polyline;
            });
        }

        internal void RegApp(string name)
        {
            using (Transaction transaction = Db.TransactionManager.StartTransaction())
            {
                RegAppTable table = (RegAppTable)transaction.GetObject(Db.RegAppTableId, OpenMode.ForWrite);
                if (!table.Has(name))
                {
                    RegAppTableRecord record = new RegAppTableRecord { Name = name };
                    table.Add(record);
                    transaction.AddNewlyCreatedDBObject(record, true);
                }

                transaction.Commit();
            }
        }

        // A text style with its own width factor and oblique angle (HVACSUMTEXT copies the style of the first text).
        internal void TextStyle(string name, double widthFactor, double obliqueDegrees)
        {
            using (Transaction transaction = Db.TransactionManager.StartTransaction())
            {
                TextStyleTable styles = (TextStyleTable)transaction.GetObject(Db.TextStyleTableId, OpenMode.ForWrite);
                TextStyleTableRecord style = new TextStyleTableRecord
                {
                    Name = name, FileName = "txt.shx", XScale = widthFactor, ObliquingAngle = obliqueDegrees * Math.PI / 180.0
                };
                styles.Add(style);
                transaction.AddNewlyCreatedDBObject(style, true);
                transaction.Commit();
            }
        }

        // A TEXT, or an MTEXT when the content is given with format codes, with a style, a colour and a rotation (HVACSUMTEXT).
        internal void StyledText(bool mtext, string layer, double x, double y, double height, string text, string style, short colour, double degrees)
        {
            Append(t =>
            {
                ObjectId styleId = ((TextStyleTable)t.GetObject(Db.TextStyleTableId, OpenMode.ForRead))[style];
                double angle = degrees * Math.PI / 180.0;
                Entity entity;
                if (mtext)
                {
                    entity = new MText();
                    entity.SetDatabaseDefaults(Db);
                    MText many = (MText)entity;
                    many.TextStyleId = styleId;
                    many.Location = new Point3d(x, y, 0);
                    many.TextHeight = height;
                    many.Rotation = angle;
                    many.Contents = text;
                }
                else
                {
                    entity = new DBText();
                    entity.SetDatabaseDefaults(Db);
                    DBText one = (DBText)entity;
                    one.TextStyleId = styleId;
                    one.Position = new Point3d(x, y, 0);
                    one.Height = height;
                    one.Rotation = angle;
                    TextStyleTableRecord look = (TextStyleTableRecord)t.GetObject(styleId, OpenMode.ForRead);
                    one.WidthFactor = look.XScale;
                    one.Oblique = look.ObliquingAngle;
                    one.TextString = text;
                }

                SetLayer(t, entity, layer);
                entity.ColorIndex = colour;
                return entity;
            });
        }

        internal void Text(string layer, double x, double y, double height, string text)
        {
            Append(t =>
            {
                DBText entity = new DBText();
                entity.SetDatabaseDefaults(Db);
                SetLayer(t, entity, layer);
                entity.Position = new Point3d(x, y, 0);
                entity.Height = height;
                entity.TextString = text;
                return entity;
            });
        }

        // A room as HVACROOMS writes it (RoomsWriter): a closed LWPOLYLINE on HVAC-ROOM (a shaft in colour 6) with
        // the HVACAI_ROOM xdata [id][kind][name][area] (and HVACAI_LOAD [type][W/m2][kW][safety] when load is given),
        // and its MText label on HVAC-ROOM-TEXT with [id]["label"]. The layers and apps must exist (RoomLayers).
        internal void Room(string id, string kind, string name, double area, double labelX, double labelY,
            double[] xy, string loadType = null, double wPerM2 = 0, double loadKw = 0, double safety = 0)
        {
            List<TypedValue> values = null;
            Append(t =>
            {
                Autodesk.AutoCAD.DatabaseServices.Polyline polyline = new Autodesk.AutoCAD.DatabaseServices.Polyline();
                polyline.SetDatabaseDefaults(Db);
                for (int i = 0; i + 1 < xy.Length; i += 2)
                    polyline.AddVertexAt(i / 2, new Point2d(xy[i], xy[i + 1]), 0, 0, 0);
                polyline.Closed = true;
                SetLayer(t, polyline, "HVAC-ROOM");
                if (kind == "shaft")
                    polyline.ColorIndex = 6;
                values = new List<TypedValue>
                {
                    new TypedValue((int)DxfCode.ExtendedDataRegAppName, "HVACAI_ROOM"),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, id),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, kind),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, name),
                    new TypedValue((int)DxfCode.ExtendedDataReal, area)
                };
                if (loadType != null)
                {
                    values.Add(new TypedValue((int)DxfCode.ExtendedDataRegAppName, "HVACAI_LOAD"));
                    values.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, loadType));
                    values.Add(new TypedValue((int)DxfCode.ExtendedDataReal, wPerM2));
                    values.Add(new TypedValue((int)DxfCode.ExtendedDataReal, loadKw));
                    values.Add(new TypedValue((int)DxfCode.ExtendedDataReal, safety));
                }

                return polyline;
            }, entity =>
            {
                using (ResultBuffer buffer = new ResultBuffer(values.ToArray()))
                    entity.XData = buffer;
            });
            Append(t =>
            {
                MText label = new MText();
                label.SetDatabaseDefaults(Db);
                SetLayer(t, label, "HVAC-ROOM-TEXT");
                label.Location = new Point3d(labelX, labelY, 0);
                label.TextHeight = 250;
                label.Attachment = AttachmentPoint.MiddleCenter;
                label.Contents = name + "\\P" + area.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m²";
                return label;
            }, entity =>
            {
                using (ResultBuffer buffer = new ResultBuffer(
                    new TypedValue((int)DxfCode.ExtendedDataRegAppName, "HVACAI_ROOM"),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, id),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, "label")))
                    entity.XData = buffer;
            });
        }

        internal void RoomLayers()
        {
            PlainLayer("HVAC-ROOM");
            PlainLayer("HVAC-ROOM-TEXT");
            PlainLayer("HVAC-ROOM-SPLIT");
            RegApp("HVACAI_ROOM");
            RegApp("HVACAI_LOAD");
        }

        // A block reference; distance3 > 0 sets the dynamic property of a duct block. Attributes (tag -> text)
        // are filled from the definition's attribute definitions.
        internal void Insert(
            string block, string layer, double x, double y, double rotationDegrees = 0, double distance3 = 0,
            IDictionary<string, string> attributes = null)
        {
            using (Transaction transaction = Db.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(Db.BlockTableId, OpenMode.ForRead);
                if (!table.Has(block))
                    throw new InvalidOperationException("block " + block + " is not in the drawing");
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(
                    table[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                BlockReference reference = new BlockReference(new Point3d(x, y, 0), table[block]);
                reference.SetDatabaseDefaults(Db);
                SetLayer(transaction, reference, layer);
                reference.Rotation = rotationDegrees * Math.PI / 180.0;
                model.AppendEntity(reference);
                transaction.AddNewlyCreatedDBObject(reference, true);

                BlockTableRecord definition = (BlockTableRecord)transaction.GetObject(table[block], OpenMode.ForRead);
                if (definition.HasAttributeDefinitions)
                {
                    foreach (ObjectId id in definition)
                    {
                        AttributeDefinition attributeDefinition = transaction.GetObject(id, OpenMode.ForRead) as AttributeDefinition;
                        if (attributeDefinition == null || attributeDefinition.Constant)
                            continue;
                        AttributeReference attribute = new AttributeReference();
                        attribute.SetAttributeFromBlock(attributeDefinition, reference.BlockTransform);
                        string text;
                        if (attributes != null && attributes.TryGetValue(attributeDefinition.Tag, out text))
                            attribute.TextString = text;
                        reference.AttributeCollection.AppendAttribute(attribute);
                        transaction.AddNewlyCreatedDBObject(attribute, true);
                    }
                }

                if (distance3 > 0
                    && !DynamicBlockHelpers.TrySetDistancePropertyValue(reference, "Distance3", distance3, null, false))
                    throw new InvalidOperationException("Distance3 of " + block + " could not be set");
                transaction.Commit();
            }
        }
    }

    internal static class Scenarios
    {
        private const string Duct = "REC_600x300";

        internal static readonly List<Scenario> All = new List<Scenario>
        {
            // HVACSTRETCH (a): one crossing over the end of a LINE and the end of a duct block.
            new Scenario { Name = "stretch_end", Build = b =>
            {
                b.ImportBlocks(Duct);
                b.ImportLayers(ScenarioBuilder.SupplyLayer);
                b.Line("0", 0, 0, 5000, 0);
                b.Insert(Duct, ScenarioBuilder.SupplyLayer, 0, 2000, 0, 3000);
            }},

            // HVACSTRETCH (b): a crossing that fully contains a block (and a line) moves them whole.
            new Scenario { Name = "stretch_whole", Build = b =>
            {
                b.ImportBlocks(Duct);
                b.ImportLayers(ScenarioBuilder.SupplyLayer);
                b.Insert(Duct, ScenarioBuilder.SupplyLayer, 0, 0, 0, 1000);
                b.Line("0", 100, -800, 900, -800);
            }},

            // HVACSTRETCH (c): R and a pick remove one object from the selection; it stays.
            new Scenario { Name = "stretch_remove", Build = b =>
            {
                b.Line("0", 0, 0, 5000, 0);
                b.Line("0", 0, 1000, 5000, 1000);
            }},

            // HVACSTRETCH (d): two crossings in one selection.
            new Scenario { Name = "stretch_two", Build = b =>
            {
                b.Line("0", 0, 0, 5000, 0);
                b.Line("0", 0, 3000, 5000, 3000);
                b.Line("0", 0, 6000, 5000, 6000);
            }},

            // HVACDUCT: a two-leg run with an elbow on a blank drawing (the frame line only gives the view an extent).
            new Scenario { Name = "duct_elbow", Build = b =>
            {
                b.PlainLayer(ScenarioBuilder.RoughLayer);
                b.Line(ScenarioBuilder.RoughLayer, -1000, -1000, 6000, 4000);
            }},

            // HVACDUCTALIGN: align a parallel duct beside another one (not coaxial, so no join).
            new Scenario { Name = "align_edge", Build = b =>
            {
                b.ImportBlocks(Duct);
                b.ImportLayers(ScenarioBuilder.SupplyLayer);
                b.Insert(Duct, ScenarioBuilder.SupplyLayer, 0, 0, 0, 2000);
                b.Insert(Duct, ScenarioBuilder.SupplyLayer, 500, 1200, 0, 2000);
            }},

            // HVACDUCTALIGN: two ducts of one size, nearly coaxial with facing ends: after the align they are merged.
            new Scenario { Name = "align_merge", Build = b =>
            {
                b.ImportBlocks(Duct);
                b.ImportLayers(ScenarioBuilder.SupplyLayer);
                b.Insert(Duct, ScenarioBuilder.SupplyLayer, 0, 0, 0, 2000);
                b.Insert(Duct, ScenarioBuilder.SupplyLayer, 3000, 100, 0, 2000);
            }},

            // HVACPIPESIZE: a T of rough pipe lines; the pick is on the left arm of the run.
            new Scenario { Name = "pipesize", Build = b =>
            {
                b.PlainLayer(ScenarioBuilder.RoughLayer);
                b.Line(ScenarioBuilder.RoughLayer, 0, 0, 4000, 0);
                b.Line(ScenarioBuilder.RoughLayer, 4000, 0, 4000, 3000);
                b.Line(ScenarioBuilder.RoughLayer, 2000, 0, 2000, -1500);
            }},

            // HVACREFRIG: a rough tree (a few mm off the axes) with three indoor units whose capacity is in the block name.
            new Scenario { Name = "refrig", Build = b =>
            {
                b.ImportBlocks("FCU-CAS-2.8 kW", "FCU-CAS-5.6 kW", "FCU-CAS-7.1 kW");
                b.ImportLayers(ScenarioBuilder.EquipmentLayer);
                b.PlainLayer(ScenarioBuilder.RoughLayer);
                b.Line(ScenarioBuilder.RoughLayer, 0, 0, 3000, 20);
                b.Line(ScenarioBuilder.RoughLayer, 3000, 20, 6000, -15);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -15, 9000, 0);
                b.Line(ScenarioBuilder.RoughLayer, 3000, 20, 3010, -2600);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -15, 5990, -2600);
                b.Insert("FCU-CAS-2.8 kW", ScenarioBuilder.EquipmentLayer, 3010, -2300);
                b.Insert("FCU-CAS-5.6 kW", ScenarioBuilder.EquipmentLayer, 5990, -2300);
                b.Insert("FCU-CAS-7.1 kW", ScenarioBuilder.EquipmentLayer, 9000, 300);
            }},

            // HVACDRAIN: the same tree as a rough condensate network; the drain point is its left end.
            new Scenario { Name = "drain", Build = b =>
            {
                b.ImportBlocks("FCU-CAS-2.8 kW", "FCU-CAS-5.6 kW", "FCU-CAS-7.1 kW");
                b.ImportLayers(ScenarioBuilder.EquipmentLayer);
                b.PlainLayer(ScenarioBuilder.RoughLayer);
                b.Line(ScenarioBuilder.RoughLayer, 0, 0, 3000, 20);
                b.Line(ScenarioBuilder.RoughLayer, 3000, 20, 6000, -15);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -15, 9000, 0);
                b.Line(ScenarioBuilder.RoughLayer, 3000, 20, 3010, -2600);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -15, 5990, -2600);
                b.Insert("FCU-CAS-2.8 kW", ScenarioBuilder.EquipmentLayer, 3010, -2300);
                b.Insert("FCU-CAS-5.6 kW", ScenarioBuilder.EquipmentLayer, 5990, -2300);
                b.Insert("FCU-CAS-7.1 kW", ScenarioBuilder.EquipmentLayer, 9000, 300);
            }},

            // HVACREFRIG with outdoor units (docs/PIPE_ODU_PLAN.md): the tree of refrig with the root on an ODU-10 HP block.
            new Scenario { Name = "refrig_odu_root", Build = b =>
            {
                b.ImportBlocks("FCU-CAS-2.8 kW", "FCU-CAS-5.6 kW", "FCU-CAS-7.1 kW", "ODU-10 HP");
                b.ImportLayers(ScenarioBuilder.EquipmentLayer);
                b.PlainLayer(ScenarioBuilder.RoughLayer);
                b.Line(ScenarioBuilder.RoughLayer, 0, 0, 3000, 20);
                b.Line(ScenarioBuilder.RoughLayer, 3000, 20, 6000, -15);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -15, 9000, 0);
                b.Line(ScenarioBuilder.RoughLayer, 3000, 20, 3010, -2600);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -15, 5990, -2600);
                b.Insert("FCU-CAS-2.8 kW", ScenarioBuilder.EquipmentLayer, 3010, -2300);
                b.Insert("FCU-CAS-5.6 kW", ScenarioBuilder.EquipmentLayer, 5990, -2300);
                b.Insert("FCU-CAS-7.1 kW", ScenarioBuilder.EquipmentLayer, 9000, 300);
                b.Insert("ODU-10 HP", ScenarioBuilder.EquipmentLayer, -400, 383);
            }},

            // Two modules (14 HP at the root, 12 HP on a branch), then one refnet with a 14 kW and a 28 kW indoor unit.
            new Scenario { Name = "refrig_odu_modules", Build = b =>
            {
                b.ImportBlocks("FCU-CAS-14 kW", "FCU-28.0 kW", "ODU-14 HP", "ODU-12 HP");
                b.ImportLayers(ScenarioBuilder.EquipmentLayer);
                b.PlainLayer(ScenarioBuilder.RoughLayer);
                b.Line(ScenarioBuilder.RoughLayer, 0, 0, 2000, 10);
                b.Line(ScenarioBuilder.RoughLayer, 2000, 10, 2005, 1500);
                b.Line(ScenarioBuilder.RoughLayer, 2000, 10, 7000, -15);
                b.Line(ScenarioBuilder.RoughLayer, 7000, -15, 7010, -2600);
                b.Line(ScenarioBuilder.RoughLayer, 7000, -15, 12000, 0);
                b.Insert("ODU-14 HP", ScenarioBuilder.EquipmentLayer, -500, 383);
                b.Insert("ODU-12 HP", ScenarioBuilder.EquipmentLayer, 2005, 2200);
                b.Insert("FCU-CAS-14 kW", ScenarioBuilder.EquipmentLayer, 7010, -2300);
                b.Insert("FCU-28.0 kW", ScenarioBuilder.EquipmentLayer, 12600, 300);
            }},

            // A roof plan, the root picked at the shaft end of line A: A = 14 + 10 HP, B = 16 + 12 + 8 HP, C = one 8 HP unit,
            // and a pipe with no outdoor unit at all.
            new Scenario { Name = "refrig_odu_roof", Build = b =>
            {
                b.ImportBlocks("ODU-8 HP", "ODU-10 HP", "ODU-12 HP", "ODU-14 HP", "ODU-16 HP");
                b.ImportLayers(ScenarioBuilder.EquipmentLayer);
                b.PlainLayer(ScenarioBuilder.RoughLayer);
                b.Line(ScenarioBuilder.RoughLayer, 0, 0, 5000, 15);
                b.Line(ScenarioBuilder.RoughLayer, 5000, 15, 9000, 0);
                b.Line(ScenarioBuilder.RoughLayer, 5000, 15, 5008, 3000);
                b.Insert("ODU-14 HP", ScenarioBuilder.EquipmentLayer, 9500, 383);
                b.Insert("ODU-10 HP", ScenarioBuilder.EquipmentLayer, 5000, 3700);

                b.Line(ScenarioBuilder.RoughLayer, 0, -20000, 6000, -19990);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -19990, 6005, -17000);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -19990, 9000, -20005);
                b.Line(ScenarioBuilder.RoughLayer, 9000, -20005, 9000, -17000);
                b.Line(ScenarioBuilder.RoughLayer, 9000, -20005, 12000, -20000);
                b.Insert("ODU-16 HP", ScenarioBuilder.EquipmentLayer, 12500, -19617);
                b.Insert("ODU-12 HP", ScenarioBuilder.EquipmentLayer, 9000, -16300);
                b.Insert("ODU-8 HP", ScenarioBuilder.EquipmentLayer, 6000, -16300);

                b.Line(ScenarioBuilder.RoughLayer, 0, -30000, 7000, -30000);
                b.Insert("ODU-8 HP", ScenarioBuilder.EquipmentLayer, 7400, -29617);

                b.Line(ScenarioBuilder.RoughLayer, 0, -40000, 5000, -40000);
            }},

            // HVACDRAIN with outdoor units: one 28 kW indoor unit, an ODU-8 HP and an ODU-20 HP drain to the left end.
            new Scenario { Name = "drain_odu", Build = b =>
            {
                b.ImportBlocks("FCU-28.0 kW", "ODU-8 HP", "ODU-20 HP");
                b.ImportLayers(ScenarioBuilder.EquipmentLayer);
                b.PlainLayer(ScenarioBuilder.RoughLayer);
                b.Line(ScenarioBuilder.RoughLayer, 0, 0, 3000, 20);
                b.Line(ScenarioBuilder.RoughLayer, 3000, 20, 6000, -15);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -15, 9000, 0);
                b.Line(ScenarioBuilder.RoughLayer, 3000, 20, 3010, -2600);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -15, 5990, -2600);
                b.Insert("FCU-28.0 kW", ScenarioBuilder.EquipmentLayer, 3010, -2900);
                b.Insert("ODU-8 HP", ScenarioBuilder.EquipmentLayer, 5990, -2300);
                b.Insert("ODU-20 HP", ScenarioBuilder.EquipmentLayer, 9500, 383);
            }},

            // HVACPOWERWIRE: a rough trunk with two side branches and a unit at the trunk end.
            new Scenario { Name = "powerwire", Build = b =>
            {
                b.ImportLayers(PowerSupplyLayer);
                b.PlainLayer(ScenarioBuilder.RoughLayer);
                b.Line(ScenarioBuilder.RoughLayer, 0, 0, 3000, 20);
                b.Line(ScenarioBuilder.RoughLayer, 3000, 20, 6000, -15);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -15, 9000, 0);
                b.Line(ScenarioBuilder.RoughLayer, 3000, 20, 3010, -2600);
                b.Line(ScenarioBuilder.RoughLayer, 6000, -15, 5990, -2600);
            }},

            // docs/POWER_BENT_PLAN.md B3: a rough trunk, an L branch like the user's TMB_DHTG.dwg draft (one polyline: a vertical leg
            // of 2284.7 mm from the trunk, a 90 degree bend, a horizontal leg of 3407 mm into the unit) hooked along the bend, a
            // straight branch hooked as in "powerwire", and a unit at the trunk end.
            new Scenario { Name = "powerwire_bent", Build = b =>
            {
                b.ImportLayers(PowerSupplyLayer);
                b.PlainLayer(ScenarioBuilder.RoughLayer);
                b.Line(ScenarioBuilder.RoughLayer, 0, 0, 4000, 20);
                b.Line(ScenarioBuilder.RoughLayer, 4000, 20, 7000, -15);
                b.Line(ScenarioBuilder.RoughLayer, 7000, -15, 10000, 0);
                b.Poly(ScenarioBuilder.RoughLayer, 4000, 20, 4000, -2284.7, 593, -2284.7);
                b.Line(ScenarioBuilder.RoughLayer, 7000, -15, 6990, -2600);
            }},

            // HVACCTRLWIRE: three cassettes in a row, a template route from the thermostat to the last one.
            new Scenario { Name = "ctrlwire", Build = b =>
            {
                b.ImportBlocks("FCU-CAS-2.8 kW");
                b.ImportLayers(ScenarioBuilder.EquipmentLayer, "EIA_5 CONTROL WIRE");
                b.PlainLayer(ScenarioBuilder.RoughLayer);
                b.Insert("FCU-CAS-2.8 kW", ScenarioBuilder.EquipmentLayer, 1500, 0);
                b.Insert("FCU-CAS-2.8 kW", ScenarioBuilder.EquipmentLayer, 4500, 0);
                b.Insert("FCU-CAS-2.8 kW", ScenarioBuilder.EquipmentLayer, 7500, 0);
                b.Poly(ScenarioBuilder.RoughLayer, 0, -3000, 7500, -3000, 7500, -300);
            }},

            // HVACQTO: ducts, equipment and pipe curves on takeoff layers.
            new Scenario { Name = "qto", Build = BuildQto },

            // HVACDUCTLINE: three single lines of one (untagged) system: a trunk with a bend and a side branch.
            new Scenario { Name = "ductline", Build = BuildDuctLine },

            // HVACDUCTLINE in the calculate-from-airflow mode (phase A2 of docs/SIZING_REVIEW_PLAN.md): the terminals carry their airflow
            // (a template block, a text, nothing = the bulk fill of ductline_sized.settings); test mode accepts the dialogs and the table.
            new Scenario { Name = "ductline_sized", Build = BuildDuctLineSized },

            // L5-L8 of docs/DUCTLINE_FIX_PLAN.md: the drawing of "ductline" with a flexible duct at each line end.
            new Scenario { Name = "ductline_flex", Build = BuildDuctLine },

            // docs/DUCTLINE_OFFSET_PLAN.md. N1 + N2: two opposite branches 102 mm apart on a main that reduces, labels with the size only.
            new Scenario { Name = "ductline_offset", Build = BuildDuctLineOffset },
            // N3 + N2: a first run, then a second one whose line starts 100 mm after and 60 mm beside the end of the first duct.
            new Scenario { Name = "ductline_continue", Build = BuildDuctLineContinue },
            // docs/DUCTLINE_SHOE_PLAN.md: lines 60 mm off each other on one centre line, shoe taps for the flexible-only branches (one drawn
            // at an angle), the main ending in a tee.
            new Scenario { Name = "ductline_shoe", Build = BuildDuctLineShoe },
            // User request 11/12: the ductline_shoe drawing with a VCD at every branch (one branch too short for it) and flat ends on the
            // flexible ducts; then HVACQTO counts the dampers.
            new Scenario { Name = "ductline_vcd", Build = BuildDuctLineVcd },
            // docs/DUCTLINE_ROUND_PLAN.md: the drawing of "ductline" in the calculate mode (600 CMH at each end) with flexible ducts and the
            // round last duct before each of them: a rectangular main, a transition to round on the main, a shoe tap for the branch.
            new Scenario { Name = "ductline_round_last", Build = BuildDuctLine },
            // User requests 16/12: a branch with two bends, round all along, with its damper, flat flexible duct ends and labels.
            new Scenario { Name = "ductline_round_branch", Build = BuildDuctLineRoundBranch },

            // HVACWATERSIZE (phase B2 of docs/SIZING_REVIEW_PLAN.md): a rough chilled water network (trunk, two taps, a fork, one
            // branch with a corner) with terminals read from a Water-FCU block (2.2 kW in its name), an AHU block (15 kw in its text),
            // a text "80 kW" and nothing (bulk fill 30 kW). The pipes go on EIA_1 CHWS DN<n> layers; then HVACQTO counts the steel rows.
            new Scenario { Name = "watersize", Build = BuildWaterSize },

            // The AI bridge (HVACAIBRIDGE _Replay, docs/PHASE2_PLAN.md step 4) on the drawings of the commands it stands
            // for, with the same settings (the dialogs' defaults): the dumps must be identical to those of the commands.
            new Scenario { Name = "bridge_ductline", Build = BuildDuctLine },
            // The same with labels = size and continue_existing = false (docs/DUCTLINE_OFFSET_PLAN.md N4).
            new Scenario { Name = "bridge_ductline_labels", Build = BuildDuctLine },

            // Phase E of docs/SIZING_REVIEW_PLAN.md: the same bridge for the sizing commands. propose_ductline size_mode=calculate opens the A2
            // table in CAD for the user and propose_water_sizes the B2 table; the AI passes inputs only (the numbers the drawings already hold),
            // so the dumps must be identical to those of ductline_sized and watersize.
            new Scenario { Name = "bridge_ductline_sized", Build = BuildDuctLineSized },
            new Scenario { Name = "bridge_watersize", Build = BuildWaterSize },

            // HVACDUCTCHECK (phase E): the ducts HVACDUCTLINE draws in the calculate mode carry HVACAI_FLOW; one more duct block (REC_500x300, 2 m, no
            // tag) far away has to be asked for its airflow. The command only reads: the entity count stays 26 and every duct keeps its tag.
            new Scenario { Name = "ductcheck", Build = BuildDuctCheck },
            new Scenario { Name = "bridge_qto", Build = BuildQto },

            // HVACROOMS: a 10 x 6 m plan on A-WALL (single lines) split into two rooms and a shaft, with name texts.
            new Scenario { Name = "rooms", Build = BuildRoomsPlan },

            // The same command through the review window (phase C1 of docs/SIZING_REVIEW_PLAN.md; the default of HVACROOMS): the rooms
            // become drafts, test mode answers the review (rooms_review.env, rooms_review_edits.env, rooms_review_cancel.env).
            // Without an edit the dump must be identical to the one of "rooms" (the quick Yes/No path, rooms.env).
            new Scenario { Name = "rooms_review", Build = BuildRoomsPlan },
            new Scenario { Name = "rooms_review_edits", Build = BuildRoomsPlan },
            new Scenario { Name = "rooms_review_cancel", Build = BuildRoomsPlan },
            new Scenario { Name = "rooms_review_drafts", Build = BuildRoomsPlan },

            // Phase C3: a plan with a double-line partition and a 900 door (one closed opening, two bridges), a shaft named HKT without
            // an X and a shaft with an X, and a closed polyline on A-AREA. The review renames the left room, draws a line on
            // HVAC-ROOM-SPLIT through the right room, runs "Recompute from walls" (the renamed room stays, the right room becomes two),
            // adds a room from the A-AREA polyline and commits.
            new Scenario { Name = "rooms_review_walls", Build = BuildRoomsWallsPlan },

            // Follow-up of C3 (decision 30/11): the same plan; the review renames both rooms, splits the right one at x = 6000 and runs
            // "Recompute from walls": each renamed row's name goes to the room found again around its inner point; then commits.
            new Scenario { Name = "rooms_review_carry", Build = BuildRoomsWallsPlan },

            // HVACLOAD: the rooms HVACROOMS writes for that plan (outlines + labels, HVACAI_ROOM), no loads yet.
            new Scenario { Name = "load", Build = b => BuildTaggedRooms(b, false) },

            // HVACPLACEUNITS: the same rooms with HVACAI_LOAD loads (5.94 kW, and 20 kW that is split into two units).
            new Scenario { Name = "units", Build = b => BuildTaggedRooms(b, true) },

            // HVACPLACEUNITS with the other families (unit-families plan U3): a bedroom with a WC behind its east wall and an office north of
            // it. units_wall (HVACPLACEUNITS.settings family=IU-WALL) puts the local wall units on the WC wall and on the longest exterior
            // wall; units_ducted (family=FCU-DUCT) places a ducted unit with its assembly cloned from the template, in a bigger bedroom.
            new Scenario { Name = "units_wall", Build = BuildUnitFamilies },
            // 12/12: the same plan with the VRV ceiling-suspended family FCU-CES (backed like IU-AP-TRAN, default wall distance 2000), then HVACQTO.
            new Scenario { Name = "units_ceiling_vrv", Build = BuildUnitFamilies },
            new Scenario { Name = "units_ducted", Build = BuildDuctedRoom },
            new Scenario { Name = "units_ducted_shallow", Build = BuildDuctedShallowRoom },
            // UNIT_FACING_PLAN F4: two rows (rows=2, maxindex=50) with row_facing face / back in the bedroom of units_ducted; cassettes back to back.
            new Scenario { Name = "units_ducted_rows_face", Build = BuildDuctedRoom },
            new Scenario { Name = "units_ducted_rows_back", Build = BuildDuctedRoom },
            new Scenario { Name = "units_cassette_rows_back", Build = BuildDuctedRoom },
            // UNIT_BACKGAP_PLAN B5: Gap B (gapback=4000) at rear-to-rear pairs of rows.
            new Scenario { Name = "units_ducted_rows_back_gap", Build = BuildDuctedRoom },
            new Scenario { Name = "units_ducted_rows_face_gap", Build = BuildDuctedRoom },
            new Scenario { Name = "units_cassette_rows_back_gap", Build = BuildDuctedRoom },
            new Scenario { Name = "odu_local", Build = BuildOduLocal },

            // HVACQTO counts the unit-families output (unit-families plan U6): the drawings of units_ducted, units_wall and odu_local (run 1), then HVACQTO ALL.
            new Scenario { Name = "qto_units_ducted", Build = BuildDuctedRoom },
            new Scenario { Name = "qto_units_wall", Build = BuildUnitFamilies },
            new Scenario { Name = "qto_units_local", Build = BuildOduLocal },

            // HVACLOADUNITS (phase D1 of docs/SIZING_REVIEW_PLAN.md): the rooms of "load" (no loads yet). load_then_units runs HVACLOAD and
            // HVACPLACEUNITS with their defaults; loadunits (the review answered yes, no edit) must dump the same. The others edit the
            // review (loadunits_*.review.json) and commit, keep a moved unit, cancel, or leave drafts in the drawing.
            new Scenario { Name = "load_then_units", Build = b => BuildTaggedRooms(b, false) },
            new Scenario { Name = "loadunits", Build = b => BuildTaggedRooms(b, false) },
            new Scenario { Name = "loadunits_edits", Build = b => BuildTaggedRooms(b, false) },
            new Scenario { Name = "loadunits_keep", Build = b => BuildTaggedRooms(b, false) },
            new Scenario { Name = "loadunits_cancel", Build = b => BuildTaggedRooms(b, false) },
            new Scenario { Name = "loadunits_drafts", Build = b => BuildTaggedRooms(b, false) },

            // HVACLOADUNITS with the unit families (U3b): the bedroom of units_ducted without loads. The review script sets its family to FCU-DUCT
            // (the cassette draft is replaced by a ducted unit with draft assembly parts), then variant 2 and a flexible duct of 2000 mm (the
            // assembly is drawn again where the unit stands), and commits (the draft parts become HVACAI_UNITPART parts).
            new Scenario { Name = "loadunits_ducted", Build = BuildLoadUnitsDucted },
            new Scenario { Name = "loadunits_ducted_cancel", Build = BuildLoadUnitsDucted },
            new Scenario { Name = "loadunits_set_facing", Build = BuildLoadUnitsDucted },   // F4: two units, 2 rows, set_facing face
            new Scenario { Name = "loadunits_set_gap_back", Build = BuildLoadUnitsDucted },   // B5: set_facing back + set_gap_back 4000

            // HVACROUTEDRAFT: the loaded rooms with one cassette in each room; the target is the shaft.
            new Scenario { Name = "routedraft", Build = BuildRouteDraft },
            // The line mode (routedraft_line.settings): the refrigerant trunk is a picked polyline (erased), the drain trunk is drawn.
            new Scenario { Name = "routedraft_line", Build = BuildRouteDraftLine },

            // The step 6 bridge tools on the same drawings (docs/PHASE2_PLAN.md): propose_rooms and propose_loads through
            // the real MCP tool functions (bridge_client.py) against HVACAIBRIDGE _Serve, propose_units and propose_routes
            // through _Replay. Each dump must be identical to the one of the command it stands for.
            new Scenario { Name = "bridge_rooms", Build = BuildRoomsPlan },

            // propose_rooms with the review window (default review=true, phase C2 of docs/SIZING_REVIEW_PLAN.md): the request answers
            // review_open, the add-in's test answer commits (yes) or cancels (no) a moment later, cad_result reads the end. The
            // dumps equal "rooms" and "rooms_review_cancel".
            new Scenario { Name = "bridge_rooms_review", Build = BuildRoomsPlan },
            new Scenario { Name = "bridge_rooms_review_cancel", Build = BuildRoomsPlan },
            new Scenario { Name = "bridge_rooms_review_edits", Build = BuildRoomsPlan },
            new Scenario { Name = "bridge_loads", Build = b => BuildTaggedRooms(b, false) },

            // propose_load_units with the review window (phase D2 of docs/SIZING_REVIEW_PLAN.md): the rooms of "load"; the request answers
            // review_open, the add-in's test answer / script commits or cancels a moment later, cad_result reads the end. The dumps equal
            // "load_then_units", the drawing as built, and "loadunits_edits".
            new Scenario { Name = "bridge_loadunits", Build = b => BuildTaggedRooms(b, false) },
            new Scenario { Name = "bridge_loadunits_cancel", Build = b => BuildTaggedRooms(b, false) },
            new Scenario { Name = "bridge_loadunits_edits", Build = b => BuildTaggedRooms(b, false) },
            new Scenario { Name = "bridge_units", Build = b => BuildTaggedRooms(b, true) },
            // The unit families through the bridge (unit-families plan U5): the drawings of units_ducted and loadunits_ducted; the dumps equal theirs.
            new Scenario { Name = "bridge_units_family", Build = BuildDuctedRoom },
            new Scenario { Name = "bridge_loadunits_family", Build = BuildLoadUnitsDucted },
            // move_unit (U5): a placed ducted unit moved with its assembly through the bridge, and the same move as a review operation (the draft parts follow).
            new Scenario { Name = "bridge_move_unit", Build = BuildDuctedRoom },
            new Scenario { Name = "bridge_move_unit_wall", Build = BuildDuctedRoom },
            new Scenario { Name = "loadunits_ducted_move", Build = BuildLoadUnitsDucted },
            // Plan P2 of docs/AI_EDIT_FLEX_PLAN.md: HVACFLEXDUCT from a VCD D250 to a supply diffuser (then HVACQTO), and with a bend and nothing at its
            // ends; HVACLOADUNITS moves a draft diffuser (move_part) and reconnects the flexible ducts (reconnect_flex), then commits.
            new Scenario { Name = "flexduct", Build = BuildFlexDuct },
            new Scenario { Name = "flexduct_bend", Build = b => b.ImportLayers(ScenarioBuilder.SupplyLayer) },
            // User request 10/12: many bend points, and a drawn polyline followed and erased; HVACQTO counts the centre line.
            new Scenario { Name = "flexduct_points", Build = b => b.ImportLayers(ScenarioBuilder.SupplyLayer) },
            new Scenario { Name = "flexduct_line", Build = BuildFlexLine },
            // User request 11/12: the far end flat like the start.
            new Scenario { Name = "flexduct_flat_end", Build = b => b.ImportLayers(ScenarioBuilder.SupplyLayer) },
            new Scenario { Name = "loadunits_reconnect", Build = BuildLoadUnitsDucted },
            // Plan P3: the Reach mm column (op set_reach) of HVACLOADUNITS: the supply diffuser of the draft assembly set 2500 mm from the unit, then commit.
            new Scenario { Name = "loadunits_reach", Build = BuildLoadUnitsDucted },
            // Plan P3: move_unit with keep_diffusers (the supply diffuser stays, the rigid duct / flexible duct between takes the move), then commit.
            new Scenario { Name = "loadunits_keep_diffusers", Build = BuildLoadUnitsDucted },
            new Scenario { Name = "bridge_routes", Build = BuildRouteDraft },
            // Plan P1 of docs/AI_EDIT_FLEX_PLAN.md: per-room loads and units through propose_load_units, and the AI inside the two review windows
            // (review_read / review_edit, then test_review presses Commit). bridge_review_edit's dump equals loadunits_edits.
            new Scenario { Name = "bridge_load_units_rooms", Build = b => BuildTaggedRooms(b, false) },
            new Scenario { Name = "bridge_review_edit", Build = b => BuildTaggedRooms(b, false) },
            new Scenario { Name = "bridge_rooms_review_ai", Build = BuildRoomsPlan },
            // Plan P4: the AI inside a review window the USER opened by hand (typed HVACROOMS / HVACLOADUNITS): review_read / review_edit without review_id.
            new Scenario { Name = "bridge_review_hand_rooms", Build = BuildRoomsPlan },
            new Scenario { Name = "bridge_review_hand_loadunits", Build = b => BuildTaggedRooms(b, false) },
            // Step V5 of docs/REVIEW_REOPEN_PLAN.md: committed rooms (the rooms of "units", with HVACAI_LOAD) reopened in place as drafts.
            // review_reopen / review_reopen_cancel: typed HVACREVIEW on a pickfirst set, then the bridge edits and presses Commit / Cancel
            // (test_review); bridge_rooms_reopen*: propose_rooms(reopen=true), Commit / Cancel read with cad_result, and the refusal.
            new Scenario { Name = "review_reopen", Build = b => BuildTaggedRooms(b, true) },
            new Scenario { Name = "review_reopen_cancel", Build = b => BuildTaggedRooms(b, true) },
            new Scenario { Name = "bridge_rooms_reopen", Build = b => BuildTaggedRooms(b, true) },
            new Scenario { Name = "bridge_rooms_reopen_cancel", Build = b => BuildTaggedRooms(b, true) },
            new Scenario { Name = "bridge_rooms_reopen_refused", Build = b => BuildTaggedRooms(b, true) },
            new Scenario { Name = "bridge_units_offset", Build = BuildDuctedRoom },

            // HVACMEPRISER (docs/MEP_RISER_PLAN.md, step R2): three floor plans side by side (reference points 0,0 / 30000,0 / 60000,0). The demand of
            // the first floors is read from the drawn terminals (a window in HVACMEPRISER.settings), the last one is typed. The shaft, the floors and the
            // schedule point come from the settings file of the scenario (no pick), the dialogs and the table are accepted in test mode.
            new Scenario { Name = "mepriser_duct", Build = BuildMepRiserDuct },
            new Scenario { Name = "bridge_risers", Build = BuildMepRiserDuct },
            new Scenario { Name = "mepriser_water", Build = BuildMepRiserWater },
            new Scenario { Name = "bridge_risers_water", Build = BuildMepRiserWater },
            new Scenario { Name = "mepriser_drain", Build = BuildMepRiserDrain },

            // HVACRISER (R3): the option that draws gas + liquid as touching c-sec pairs with HVACAI_MEPRISER xdata. Three cassettes on two floor plans.
            new Scenario { Name = "riser_csec", Build = BuildRiserCsec },

            // HVACSUMTEXT (16/12): one unit with labels, format codes and skipped texts; several units, pickfirst, rotated UCS; nothing written.
            new Scenario { Name = "sumtext", Build = BuildSumText },
            new Scenario { Name = "sumtext_units", Build = BuildSumTextUnits },
            new Scenario { Name = "sumtext_none", Build = BuildSumTextNone },

            // HVACCOPYTOLAYOUTS (docs/COPY_LAYOUTS_PLAN.md, 25/12): four paper space layouts (LayoutScenarios.cs); the drawing as built, the copy through
            // the dialog (defaults), run twice, undone with one U, only the pickfirst objects, and source / targets from HVACAI_TEST_LAYOUTS.
            new Scenario { Name = "copylayouts_built", Build = LayoutScenarios.Build },
            new Scenario { Name = "copylayouts", Build = LayoutScenarios.Build },
            new Scenario { Name = "copylayouts_twice", Build = LayoutScenarios.Build },
            new Scenario { Name = "copylayouts_undo", Build = LayoutScenarios.Build },
            new Scenario { Name = "copylayouts_selected", Build = LayoutScenarios.Build },
            new Scenario { Name = "copylayouts_env", Build = LayoutScenarios.Build },
            new Scenario { Name = "copylayouts_nothing", Build = LayoutScenarios.Build },
            new Scenario { Name = "copylayouts_nothing_dialog", Build = LayoutScenarios.Build },
            new Scenario { Name = "copylayouts_failed", Build = LayoutScenarios.Build },
            // Sheets at different places (26/12): one source and eight targets, LayoutScenarios.BuildFar.
            new Scenario { Name = "copylayouts_far_built", Build = LayoutScenarios.BuildFar },
            new Scenario { Name = "copylayouts_far", Build = LayoutScenarios.BuildFar },
            new Scenario { Name = "copylayouts_far_twice", Build = LayoutScenarios.BuildFar },
            new Scenario { Name = "copylayouts_far_undo", Build = LayoutScenarios.BuildFar },
            new Scenario { Name = "copylayouts_far_failed", Build = LayoutScenarios.BuildFar },
            new Scenario { Name = "copylayouts_far_window", Build = LayoutScenarios.BuildFar },
            new Scenario { Name = "copylayouts_far_keep", Build = LayoutScenarios.BuildFar },
            new Scenario { Name = "copylayouts_far_selected", Build = LayoutScenarios.BuildFar },
            // The title block is an xref (26/12): attached, under another name, unloaded, missing, overlaid, on a locked layer, LayoutScenarios.BuildXref.
            new Scenario { Name = "copylayouts_xref_built", Build = LayoutScenarios.BuildXref },
            new Scenario { Name = "copylayouts_xref", Build = LayoutScenarios.BuildXref },
            new Scenario { Name = "copylayouts_xref_twice", Build = LayoutScenarios.BuildXref },
            new Scenario { Name = "copylayouts_xref_undo", Build = LayoutScenarios.BuildXref },
        };

        // 600 + 1200 + 600 + 300 + 900 + 0.5 = 3600.5 CMH in six texts of one look; the five texts on A-TEXT (first and last in the drawing) are skipped.
        private static void BuildSumText(ScenarioBuilder b)
        {
            b.PlainLayer("A-TEXT");
            b.PlainLayer("M-FLOW");
            b.TextStyle("SUMSTYLE", 0.8, 10);
            b.Text("A-TEXT", 0, 0, 100, "FCU-01");
            b.Text("A-TEXT", 0, 500, 100, "500x400");
            b.StyledText(false, "M-FLOW", 0, 1000, 250, "600 CMH", "SUMSTYLE", 3, 30);
            b.StyledText(false, "M-FLOW", 0, 2000, 250, "1,200 cmh", "SUMSTYLE", 3, 30);
            b.StyledText(false, "M-FLOW", 0, 3000, 250, "%%c300 / 600 CMH", "SUMSTYLE", 3, 30);
            b.StyledText(true, "M-FLOW", 0, 4000, 250, "{\\fArial|b0|i0|c0|p34;500x400\\P\\H0.8x;300 m\u00B3/h}", "SUMSTYLE", 3, 30);
            b.StyledText(true, "M-FLOW", 0, 5000, 250, "\\pxqc;\\L900\\l CMH", "SUMSTYLE", 3, 30);
            b.StyledText(false, "M-FLOW", 0, 6000, 250, "%%u0.5 CMH%%u", "SUMSTYLE", 3, 30);
            b.Text("A-TEXT", 0, 7000, 100, "600 CMH 200 CMH");
            b.Text("A-TEXT", 0, 7500, 100, "Round D300");
            b.Text("A-TEXT", 0, 8000, 100, "PHONG NGU");
            b.Line("A-TEXT", 0, 8500, 1000, 8500);
        }

        private static void BuildSumTextUnits(ScenarioBuilder b)
        {
            b.PlainLayer("M-KW");
            b.PlainLayer("A-TEXT");
            b.TextStyle("SUMSTYLE", 0.8, 0);
            b.StyledText(false, "A-TEXT", 0, 0, 100, "0.1", "SUMSTYLE", 2, 0);
            b.StyledText(false, "A-TEXT", 0, 500, 100, "0.2", "SUMSTYLE", 2, 0);
            b.StyledText(true, "M-KW", 0, 1000, 300, "\\pxqc;{\\C1;12.5} kW", "SUMSTYLE", 4, 90);
            b.StyledText(false, "M-KW", 0, 2000, 300, "3.5kw", "SUMSTYLE", 4, 90);
            b.StyledText(false, "A-TEXT", 0, 3000, 100, "25 Pa", "SUMSTYLE", 2, 0);
            b.Line("A-TEXT", 0, 3500, 1000, 3500);
        }

        private static void BuildSumTextNone(ScenarioBuilder b)
        {
            b.PlainLayer("M-FLOW");
            b.Text("M-FLOW", 0, 0, 250, "600 CMH");
            b.Text("M-FLOW", 0, 1000, 250, "200 CMH");
            b.Line("M-FLOW", 0, 2000, 1000, 2000);
        }

        private static void BuildRoomsPlan(ScenarioBuilder b)
        {
            b.PlainLayer("A-WALL");
            b.PlainLayer("A-TEXT");
            b.Poly("A-WALL", 0, 0, 10000, 0, 10000, 6000, 0, 6000, 0, 0);
            b.Line("A-WALL", 6000, 0, 6000, 6000);
            b.Line("A-WALL", 6000, 4600, 7400, 4600);
            b.Line("A-WALL", 7400, 4600, 7400, 6000);
            b.Text("A-TEXT", 2500, 3000, 250, "PHONG NGU");
            b.Text("A-TEXT", 7800, 2000, 250, "VAN PHONG");
            b.Text("A-TEXT", 6500, 5200, 250, "HKT");
        }

        private static void BuildRoomsWallsPlan(ScenarioBuilder b)
        {
            b.PlainLayer("A-WALL");
            b.PlainLayer("A-TEXT");
            b.PlainLayer("A-SHAFT");
            b.PlainLayer("A-AREA");
            b.Poly("A-WALL", 0, 0, 10000, 0, 10000, 6000, 0, 6000, 0, 0);
            // the 200 mm partition at x = 4900..5100 with a 900 opening at y = 2500..3400 (wall-end caps at both sides)
            b.Line("A-WALL", 4900, 0, 4900, 2500);
            b.Line("A-WALL", 5100, 0, 5100, 2500);
            b.Line("A-WALL", 4900, 2500, 5100, 2500);
            b.Line("A-WALL", 4900, 3400, 4900, 6000);
            b.Line("A-WALL", 5100, 3400, 5100, 6000);
            b.Line("A-WALL", 4900, 3400, 5100, 3400);
            // two 1.4 x 1.4 m shafts on top: HKT (named, no X) and one with an X on A-SHAFT (no name)
            b.Line("A-WALL", 0, 6000, 0, 7400);
            b.Line("A-WALL", 0, 7400, 1400, 7400);
            b.Line("A-WALL", 1400, 7400, 1400, 6000);
            b.Text("A-TEXT", 500, 6600, 250, "HKT");
            b.Line("A-WALL", 2000, 6000, 2000, 7400);
            b.Line("A-WALL", 2000, 7400, 3400, 7400);
            b.Line("A-WALL", 3400, 7400, 3400, 6000);
            b.Line("A-SHAFT", 2000, 6000, 3400, 7400);
            b.Line("A-SHAFT", 2000, 7400, 3400, 6000);
            // a 2 x 2 m closed polyline outside the walls, on a layer that is not a wall ("Add room", Polyline)
            b.Poly("A-AREA", 11500, 0, 13500, 0, 13500, 2000, 11500, 2000, 11500, 0);
        }

        private static void BuildTaggedRooms(ScenarioBuilder b, bool loads)
        {
            b.RoomLayers();
            b.Room("R1", "shaft", "HKT", 1.96, 6700, 5300, new double[] { 6000, 4600, 7400, 4600, 7400, 6000, 6000, 6000 },
                loads ? "shaft" : null, 0, 0, 1.1);
            b.Room("R2", "room", "PHONG NGU", 36.0, 3000, 2300, new double[] { 0, 0, 6000, 0, 6000, 6000, 0, 6000 },
                loads ? "bedroom" : null, 150, 5.94, 1.1);
            b.Room("R3", "room", "VAN PHONG", 22.04, 8000, 2300,
                new double[] { 6000, 0, 10000, 0, 10000, 6000, 7400, 6000, 7400, 4600, 6000, 4600 },
                loads ? "meeting" : null, 250, 20.0, 1.1);
        }

        // R1 bedroom 0..5000 x 0..4000 (5.94 kW) with the WC R2 behind its east wall (200 mm wall, no load); R3 an office 0..5000 x 4200..8200
        // (3 kW) north of it (also 200 mm of wall): R3 has no WC neighbour, its longest exterior wall is the north one.
        private static void BuildUnitFamilies(ScenarioBuilder b)
        {
            b.RoomLayers();
            b.Room("R1", "room", "PHONG NGU", 20.0, 2500, 2000, new double[] { 0, 0, 5000, 0, 5000, 4000, 0, 4000 }, "bedroom", 150, 5.94, 1.1);
            b.Room("R2", "room", "WC", 3.6, 6100, 1000, new double[] { 5200, 0, 7000, 0, 7000, 2000, 5200, 2000 });
            b.Room("R3", "room", "VAN PHONG", 20.0, 2500, 6200, new double[] { 0, 4200, 5000, 4200, 5000, 8200, 0, 8200 }, "office", 150, 3.0, 1.1);
        }

        // R1 bedroom 0..8000 x 0..9000 (5.94 kW) with a WC R2 behind 2500 mm of its north wall: the ducted unit goes against that wall.
        private static void BuildDuctedRoom(ScenarioBuilder b)
        {
            b.RoomLayers();
            b.Room("R1", "room", "PHONG NGU", 72.0, 4000, 4500, new double[] { 0, 0, 8000, 0, 8000, 9000, 0, 9000 }, "bedroom", 150, 5.94, 1.1);
            b.Room("R2", "room", "WC", 4.5, 1250, 10100, new double[] { 0, 9200, 2500, 9200, 2500, 11000, 0, 11000 });
        }

        // units_ducted with a room that is too shallow for the 1500 mm flexible ducts: R1 0..8000 x 2900..9000 (the supply side of the assembly would
        // end 700 mm south of the room); the fit (step U4b) shortens the supply flexible duct only.
        private static void BuildDuctedShallowRoom(ScenarioBuilder b)
        {
            b.RoomLayers();
            b.Room("R1", "room", "PHONG NGU", 48.8, 4000, 5950, new double[] { 0, 2900, 8000, 2900, 8000, 9000, 0, 9000 }, "bedroom", 150, 5.94, 1.1);
            b.Room("R2", "room", "WC", 4.5, 1250, 10100, new double[] { 0, 9200, 2500, 9200, 2500, 11000, 0, 11000 });
        }

        // HVACPLACEODU local mode (step U4c): two local cassettes (5.0 and 7.1 kW) in 0,0-10000,5000 for the picks run; a 10.0 kW cassette, a 12.5 kW
        // cassette and a 7.1 kW ducted unit in 0,10000-10000,15000 for the line run, and the line 0,20000-10000,20000.
        private static void BuildOduLocal(ScenarioBuilder b)
        {
            b.ImportBlocks("IU-CAS 5.0 kW", "IU-CAS 7.1 kW", "IU-CAS 10.0 kW", "IU-CAS 12.5 kW", "IU-7.1 kW");
            b.ImportLayers(ScenarioBuilder.EquipmentLayer);
            b.Insert("IU-CAS 5.0 kW", ScenarioBuilder.EquipmentLayer, 2000, 2000);
            b.Insert("IU-CAS 7.1 kW", ScenarioBuilder.EquipmentLayer, 5000, 2000);
            b.Insert("IU-CAS 10.0 kW", ScenarioBuilder.EquipmentLayer, 2000, 12000);
            b.Insert("IU-CAS 12.5 kW", ScenarioBuilder.EquipmentLayer, 5000, 12000);
            b.Insert("IU-7.1 kW", ScenarioBuilder.EquipmentLayer, 8000, 12000);
            b.Line("0", 0, 20000, 10000, 20000);
        }

        // The rooms of units_ducted without loads (the review computes them): the bedroom (36 m2 on its label: 5.94 kW) and the WC behind its north wall.
        private static void BuildLoadUnitsDucted(ScenarioBuilder b)
        {
            b.RoomLayers();
            b.Room("R1", "room", "PHONG NGU", 36.0, 4000, 4500, new double[] { 0, 0, 8000, 0, 8000, 9000, 0, 9000 });
            b.Room("R2", "room", "WC", 4.5, 1250, 10100, new double[] { 0, 9200, 2500, 9200, 2500, 11000, 0, 11000 });
        }

        // A VCD D250 at 0,0 and a supply diffuser at 0,-2000 on the supply layer: the ends of the HVACFLEXDUCT of flexduct.
        private static void BuildFlexDuct(ScenarioBuilder b)
        {
            b.ImportBlocks("VCD D250", "Supply Air Diffuser");
            b.ImportLayers(ScenarioBuilder.SupplyLayer);
            b.Insert("VCD D250", ScenarioBuilder.SupplyLayer, 0, 0);
            b.Insert("Supply Air Diffuser", ScenarioBuilder.SupplyLayer, 0, -2000);
        }

        // An L of 1500 + 1500 mm on the supply layer, the line HVACFLEXDUCT follows in flexduct_line.
        private static void BuildFlexLine(ScenarioBuilder b)
        {
            b.ImportLayers(ScenarioBuilder.SupplyLayer);
            b.Poly(ScenarioBuilder.SupplyLayer, 0, 0, 1500, 0, 1500, 1500);
        }

        private static void BuildRouteDraft(ScenarioBuilder b)
        {
            BuildTaggedRooms(b, true);
            b.ImportBlocks("FCU-CAS-7.1 kW", "FCU-CAS-11.2 kW");
            b.ImportLayers(ScenarioBuilder.EquipmentLayer);
            b.Insert("FCU-CAS-7.1 kW", ScenarioBuilder.EquipmentLayer, 3000, 3475);
            b.Insert("FCU-CAS-11.2 kW", ScenarioBuilder.EquipmentLayer, 8500, 2775);
        }

        // The routedraft drawing with an L-shaped trunk polyline, drawn from its far end to the riser end at 11500,500.
        private static void BuildRouteDraftLine(ScenarioBuilder b)
        {
            BuildRouteDraft(b);
            b.PlainLayer(ScenarioBuilder.RoughLayer);
            b.Poly(ScenarioBuilder.RoughLayer, 500, 5200, 500, 520, 11500, 500);
        }

        private static void BuildQto(ScenarioBuilder b)
        {
            b.ImportBlocks(Duct, "REC_400x300", "FCU-CAS-2.8 kW", "FCU-CAS-5.6 kW");
            b.ImportLayers(ScenarioBuilder.SupplyLayer, ScenarioBuilder.EquipmentLayer,
                "EIA_1 CHWS DN100", "EIA_1 Pipe condensated DN27", "EIA_1 RP 12.7-6.4");
            b.Insert(Duct, ScenarioBuilder.SupplyLayer, 0, 0, 0, 2000);
            b.Insert(Duct, ScenarioBuilder.SupplyLayer, 0, 1000, 0, 3000);
            b.Insert("REC_400x300", ScenarioBuilder.SupplyLayer, 0, 2000, 0, 1500);
            b.Insert("FCU-CAS-2.8 kW", ScenarioBuilder.EquipmentLayer, 6000, 0);
            b.Insert("FCU-CAS-2.8 kW", ScenarioBuilder.EquipmentLayer, 8000, 0);
            b.Insert("FCU-CAS-5.6 kW", ScenarioBuilder.EquipmentLayer, 10000, 0);
            b.Line("EIA_1 CHWS DN100", 0, -2000, 10000, -2000);
            b.Line("EIA_1 Pipe condensated DN27", 0, -3000, 4000, -3000);
            b.Poly("EIA_1 RP 12.7-6.4", 0, -4000, 3000, -4000, 3000, -6000);
        }

        private static void BuildDuctLine(ScenarioBuilder b)
        {
            b.PlainLayer(ScenarioBuilder.RoughLayer);
            b.Line(ScenarioBuilder.RoughLayer, 0, 0, 6000, 0);
            b.Line(ScenarioBuilder.RoughLayer, 6000, 0, 6000, 4000);
            b.Line(ScenarioBuilder.RoughLayer, 3000, 0, 3000, -3000);
        }

        // A main 0,0 -> 12000,0 with a branch up at 5000 that bends twice: 5000,3000 -> 8000,3000 -> 8000,6000.
        private static void BuildDuctLineRoundBranch(ScenarioBuilder b)
        {
            b.PlainLayer(ScenarioBuilder.RoughLayer);
            b.Line(ScenarioBuilder.RoughLayer, 0, 0, 12000, 0);
            b.Line(ScenarioBuilder.RoughLayer, 5000, 0, 5000, 3000);
            b.Line(ScenarioBuilder.RoughLayer, 5000, 3000, 8000, 3000);
            b.Line(ScenarioBuilder.RoughLayer, 8000, 3000, 8000, 6000);
        }

        // A main 0,0 -> 12000,0 with a branch up at 5000 and one down at 5102; every end gets the settings' bulk airflow.
        private static void BuildDuctLineOffset(ScenarioBuilder b)
        {
            b.PlainLayer(ScenarioBuilder.RoughLayer);
            b.Line(ScenarioBuilder.RoughLayer, 0, 0, 12000, 0);
            b.Line(ScenarioBuilder.RoughLayer, 5000, 0, 5000, 3000);
            b.Line(ScenarioBuilder.RoughLayer, 5102, 0, 5102, -3000);
        }

        // A main in two lines 60 mm off each other, a short branch up at 3000, a short one at an angle near 7000 and a tee at its end.
        private static void BuildDuctLineShoe(ScenarioBuilder b)
        {
            b.PlainLayer(ScenarioBuilder.RoughLayer);
            b.Line(ScenarioBuilder.RoughLayer, 0, 0, 5000, 0);
            b.Line(ScenarioBuilder.RoughLayer, 5000, 60, 10000, 60);
            b.Line(ScenarioBuilder.RoughLayer, 3000, 0, 3000, 1300);
            b.Line(ScenarioBuilder.RoughLayer, 7000, 60, 7600, -1000);
            b.Line(ScenarioBuilder.RoughLayer, 10000, 60, 10000, 1500);
            b.Line(ScenarioBuilder.RoughLayer, 10000, 60, 10000, -3000);
        }

        private static void BuildDuctLineVcd(ScenarioBuilder b)
        {
            BuildDuctLineShoe(b);
            b.Line(ScenarioBuilder.RoughLayer, 1500, 0, 1500, -600);
        }

        // The first run (selected by a window) is 0,0 -> 3000,0; the second starts at 3100,60 and has a branch down at 5000.
        private static void BuildDuctLineContinue(ScenarioBuilder b)
        {
            b.PlainLayer(ScenarioBuilder.RoughLayer);
            b.Line(ScenarioBuilder.RoughLayer, 0, 0, 3000, 0);
            b.Line(ScenarioBuilder.RoughLayer, 3100, 60, 8000, 60);
            b.Line(ScenarioBuilder.RoughLayer, 5000, 60, 5000, -3000);
        }

        // A trunk 0,0 -> 6000,0 -> 6000,4000 with a branch down from 3000,0 and a branch east from 6000,2000. The branch end at
        // 3000,-3000 has the template block Supply Hepa_610x610 (1200CMH in its definition), the trunk end 6000,4000 the text
        // "1800 CMH", the east end 8000,2000 nothing (the settings file fills it with 500 CMH), and the fan end the block
        // Fan 4500CMH (read for the deviation only).
        private static void BuildDuctLineSized(ScenarioBuilder b)
        {
            b.PlainLayer(ScenarioBuilder.RoughLayer);
            b.ImportBlocks("Supply Hepa_610x610", "Fan 4500CMH");
            b.ImportLayers(ScenarioBuilder.EquipmentLayer);
            b.Line(ScenarioBuilder.RoughLayer, 0, 0, 6000, 0);
            b.Line(ScenarioBuilder.RoughLayer, 6000, 0, 6000, 4000);
            b.Line(ScenarioBuilder.RoughLayer, 3000, 0, 3000, -3000);
            b.Line(ScenarioBuilder.RoughLayer, 6000, 2000, 8000, 2000);
            b.Insert("Supply Hepa_610x610", ScenarioBuilder.EquipmentLayer, 3000, -3000);
            b.Insert("Fan 4500CMH", ScenarioBuilder.EquipmentLayer, 0, 0);
            b.Text(ScenarioBuilder.RoughLayer, 6000, 4300, 100, "1800 CMH");
        }

        private static void BuildDuctCheck(ScenarioBuilder b)
        {
            BuildDuctLineSized(b);
            b.ImportBlocks("REC_500x300");
            b.Insert("REC_500x300", ScenarioBuilder.EquipmentLayer, 20000, 20000, 0, 2000);
        }

        private static void BuildWaterSize(ScenarioBuilder b)
        {
            b.PlainLayer(ScenarioBuilder.RoughLayer);
            b.ImportBlocks("Water-FCU 2.2 KW", "AHU-01");
            b.ImportLayers(ScenarioBuilder.EquipmentLayer);
            b.Line(ScenarioBuilder.RoughLayer, 0, 0, 20000, 0);
            b.Line(ScenarioBuilder.RoughLayer, 4000, 0, 4000, -4000);
            b.Line(ScenarioBuilder.RoughLayer, 12000, 0, 12000, -3000);
            b.Poly(ScenarioBuilder.RoughLayer, 20000, 0, 20000, 5000, 24000, 5000);
            b.Line(ScenarioBuilder.RoughLayer, 20000, 0, 20000, -6000);
            b.Insert("Water-FCU 2.2 KW", ScenarioBuilder.EquipmentLayer, 4000, -4000);
            b.Insert("AHU-01", ScenarioBuilder.EquipmentLayer, 12000, -3000);
            b.Text(ScenarioBuilder.RoughLayer, 24000, 5300, 100, "80 kW");
        }

        // One diffuser's worth of template block (Supply Hepa_610x610 reads 1200 CMH from its definition) on floor 1 and one on floor 2; floor 3 is typed.
        private static void BuildMepRiserDuct(ScenarioBuilder b)
        {
            b.ImportBlocks("Supply Hepa_610x610");
            b.ImportLayers(ScenarioBuilder.EquipmentLayer);
            b.Insert("Supply Hepa_610x610", ScenarioBuilder.EquipmentLayer, 4000, 3000);
            b.Insert("Supply Hepa_610x610", ScenarioBuilder.EquipmentLayer, 34000, 3000);
        }

        // Floor 1: three Water-FCU 2.2 KW (6.6 kW); floor 2: the AHU-01 block (15 kw in its text) and a text "30 kW" (45 kW); floor 3 is typed.
        private static void BuildMepRiserWater(ScenarioBuilder b)
        {
            b.PlainLayer(ScenarioBuilder.RoughLayer);
            b.ImportBlocks("Water-FCU 2.2 KW", "AHU-01");
            b.ImportLayers(ScenarioBuilder.EquipmentLayer);
            b.Insert("Water-FCU 2.2 KW", ScenarioBuilder.EquipmentLayer, 4000, 3000);
            b.Insert("Water-FCU 2.2 KW", ScenarioBuilder.EquipmentLayer, 5000, 3000);
            b.Insert("Water-FCU 2.2 KW", ScenarioBuilder.EquipmentLayer, 6000, 3000);
            b.Insert("AHU-01", ScenarioBuilder.EquipmentLayer, 34000, 3000);
            b.Text(ScenarioBuilder.RoughLayer, 36000, 3000, 100, "30 kW");
        }

        // Floor 1: one cassette (2.8 kW); floor 2: two (5.6 + 7.1 kW); floor 3 is typed (150 kW, 6 units): D27 / D34 / D48 at 1/100.
        private static void BuildMepRiserDrain(ScenarioBuilder b)
        {
            b.ImportBlocks("FCU-CAS-2.8 kW", "FCU-CAS-5.6 kW", "FCU-CAS-7.1 kW");
            b.ImportLayers(ScenarioBuilder.EquipmentLayer);
            b.Insert("FCU-CAS-2.8 kW", ScenarioBuilder.EquipmentLayer, 4000, 3000);
            b.Insert("FCU-CAS-5.6 kW", ScenarioBuilder.EquipmentLayer, 34000, 3000);
            b.Insert("FCU-CAS-7.1 kW", ScenarioBuilder.EquipmentLayer, 36000, 3000);
        }

        private static void BuildRiserCsec(ScenarioBuilder b)
        {
            b.ImportBlocks("FCU-CAS-5.6 kW", "FCU-CAS-7.1 kW");
            b.ImportLayers(ScenarioBuilder.EquipmentLayer);
            b.Insert("FCU-CAS-5.6 kW", ScenarioBuilder.EquipmentLayer, 4000, 3000);
            b.Insert("FCU-CAS-7.1 kW", ScenarioBuilder.EquipmentLayer, 6000, 3000);
            b.Insert("FCU-CAS-7.1 kW", ScenarioBuilder.EquipmentLayer, 34000, 3000);
        }

        private const string PowerSupplyLayer = "EIA_5 SUPPLY WIRE";
    }
}
