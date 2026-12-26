using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace ScriptedTests
{
    // The scenario drawing of HVACCOPYTOLAYOUTS (docs/COPY_LAYOUTS_PLAN.md): four paper space layouts P1..P4 in tab order, nothing in model
    // space. Every layout is initialised here (its own paper space viewport; on ZWCAD 2026 emulated, see Build), so making one current in a
    // script adds no default viewport (ZWCAD: see the prelude of the copylayouts*.scr scripts).
    //   P1 (source): a line, a text, an attributed block (SHEET = S-01, the definition says S-00), a line on the LOCKED layer PS-LOCK, a line on
    //       the FROZEN and OFF layer PS-FROZEN, an MTEXT with a CTAB field, two circles in the group PSGROUP, a 2D solid moved to the BOTTOM of
    //       the draw order, a rectangular viewport (300,150) and a viewport (410,130) clipped by a closed polyline on PS-VPCLIP.
    //   P2: a text "OLD P2", a line on the locked layer, a viewport (100,100).
    //   P3: a text "OLD P3", a viewport (200,200) clipped by a circle on PS-VPCLIP.
    //   P4: only its own paper space viewport.
    internal static class LayoutScenarios
    {
        internal const string BlockName = "TITLEBLK";

        internal static void Build(ScenarioBuilder b)
        {
            Database db = b.Db;
            foreach (string layer in new[] { "PS-TEXT", "PS-LOCK", "PS-FROZEN", "PS-VP", "PS-VPCLIP", "PS-TARGET" })
                b.PlainLayer(layer);
            DefineBlock(db);

            Database working = HostApplicationServices.WorkingDatabase;
            HostApplicationServices.WorkingDatabase = db;
            try
            {
                LayoutManager manager = LayoutManager.Current;
                string[] names = { "P1", "P2", "P3", "P4" };
                // A new database has Layout1 (and on some CADs Layout2): P1..P4 are new layouts and those go. (ZWCAD 2026 adds a default
                // viewport to its Layout1 when it is first made current, even with viewports in it; a new layout with one does not.)
                foreach (string name in names)
                    if (!manager.LayoutExists(name))
                        manager.CreateLayout(name);
                foreach (string name in new[] { "Layout1", "Layout2" })
                    if (manager.LayoutExists(name))
                        manager.DeleteLayout(name);

                using (Transaction transaction = db.TransactionManager.StartTransaction())
                {
                    for (int i = 0; i < names.Length; i++)
                    {
                        Layout layout = (Layout)transaction.GetObject(manager.GetLayoutId(names[i]), OpenMode.ForWrite);
                        layout.TabOrder = i + 1;
                        if (layout.GetViewports().Count == 0)
                        {
                            try
                            {
                                layout.Initialize();
                            }
                            catch (Autodesk.AutoCAD.Runtime.Exception)
                            {
                                // ZWCAD 2026 answers "Unsupported method!" (also in the document's database). It adds the layout's own paper
                                // space viewport when the first viewport is appended to the layout: a viewport appended and erased again
                                // leaves exactly that one, as Initialize does (probe 26/12, docs/TESTING.md).
                                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(layout.BlockTableRecordId, OpenMode.ForWrite);
                                Viewport temporary = new Viewport { CenterPoint = new Point3d(100, 100, 0), Width = 50, Height = 50 };
                                temporary.SetDatabaseDefaults(db);
                                space.AppendEntity(temporary);
                                transaction.AddNewlyCreatedDBObject(temporary, true);
                                temporary.Erase();
                            }
                        }
                    }

                    transaction.Commit();
                }

                Fill(db, manager);
            }
            finally
            {
                HostApplicationServices.WorkingDatabase = working;
            }

            SetLayer(db, "PS-LOCK", true, false);
            SetLayer(db, "PS-FROZEN", false, true);
        }

        private static void DefineBlock(Database db)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForWrite);
                BlockTableRecord definition = new BlockTableRecord { Name = BlockName, Origin = Point3d.Origin };
                table.Add(definition);
                transaction.AddNewlyCreatedDBObject(definition, true);
                Line frame = new Line(new Point3d(0, 0, 0), new Point3d(40, 0, 0));
                frame.SetDatabaseDefaults(db);
                definition.AppendEntity(frame);
                transaction.AddNewlyCreatedDBObject(frame, true);
                AttributeDefinition sheet = new AttributeDefinition(new Point3d(2, 2, 0), "S-00", "SHEET", "Sheet number", ObjectId.Null);
                sheet.SetDatabaseDefaults(db);
                sheet.Height = 3;
                definition.AppendEntity(sheet);
                transaction.AddNewlyCreatedDBObject(sheet, true);
                transaction.Commit();
            }
        }

        private static void Fill(Database db, LayoutManager manager)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                LayerTable layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
                Func<string, BlockTableRecord> space = name =>
                {
                    Layout layout = (Layout)transaction.GetObject(manager.GetLayoutId(name), OpenMode.ForRead);
                    return (BlockTableRecord)transaction.GetObject(layout.BlockTableRecordId, OpenMode.ForWrite);
                };
                Func<BlockTableRecord, string, Entity, Entity> add = (record, layer, entity) =>
                {
                    entity.SetDatabaseDefaults(db);
                    entity.LayerId = layers[layer];
                    record.AppendEntity(entity);
                    transaction.AddNewlyCreatedDBObject(entity, true);
                    return entity;
                };

                // ------------------------------------------------ P1, the source
                BlockTableRecord p1 = space("P1");
                add(p1, "PS-TEXT", new Line(new Point3d(10, 10, 0), new Point3d(200, 10, 0)));
                add(p1, "PS-TEXT", new DBText { Position = new Point3d(20, 20, 0), Height = 5, TextString = "SHEET TITLE" });
                BlockTable blocks = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord definition = (BlockTableRecord)transaction.GetObject(blocks[BlockName], OpenMode.ForRead);
                BlockReference title = (BlockReference)add(p1, "PS-TEXT", new BlockReference(new Point3d(250, 10, 0), definition.ObjectId));
                foreach (ObjectId id in definition)
                {
                    AttributeDefinition attributeDefinition = transaction.GetObject(id, OpenMode.ForRead) as AttributeDefinition;
                    if (attributeDefinition == null)
                        continue;
                    AttributeReference attribute = new AttributeReference();
                    attribute.SetAttributeFromBlock(attributeDefinition, title.BlockTransform);
                    attribute.TextString = "S-01";
                    title.AttributeCollection.AppendAttribute(attribute);
                    transaction.AddNewlyCreatedDBObject(attribute, true);
                }

                add(p1, "PS-LOCK", new Line(new Point3d(10, 30, 0), new Point3d(200, 30, 0)));
                add(p1, "PS-FROZEN", new Line(new Point3d(10, 40, 0), new Point3d(200, 40, 0)));
                // The CTAB field: ZWCAD 2026 makes a working field from the field code in the contents (a Field set with SetField there only
                // ever reads "####"); AutoCAD keeps such contents as plain text, so there the Field object is set and evaluated (probe 26/12).
                MText field = (MText)add(p1, "PS-TEXT", new MText { Location = new Point3d(20, 60, 0), TextHeight = 5, Contents = "%<\\AcVar ctab>%" });
                if (!field.HasFields)
                {
                    field.Contents = "LAYOUT";
                    Field ctab = new Field("%<\\AcVar ctab>%");
                    field.SetField(ctab);
                    transaction.AddNewlyCreatedDBObject(ctab, true);
                    ctab.Evaluate();
                }
                Entity c1 = add(p1, "PS-TEXT", new Circle(new Point3d(100, 100, 0), Vector3d.ZAxis, 5));
                Entity c2 = add(p1, "PS-TEXT", new Circle(new Point3d(120, 100, 0), Vector3d.ZAxis, 5));
                DBDictionary groups = (DBDictionary)transaction.GetObject(db.GroupDictionaryId, OpenMode.ForWrite);
                Group group = new Group("two circles", true);
                groups.SetAt("PSGROUP", group);
                transaction.AddNewlyCreatedDBObject(group, true);
                group.Append(new ObjectIdCollection(new[] { c1.ObjectId, c2.ObjectId }));
                add(p1, "PS-VP", new Viewport { CenterPoint = new Point3d(300, 150, 0), Width = 100, Height = 80 });
                Polyline clip = new Polyline();
                clip.AddVertexAt(0, new Point2d(380, 100), 0, 0, 0);
                clip.AddVertexAt(1, new Point2d(440, 100), 0, 0, 0);
                clip.AddVertexAt(2, new Point2d(410, 160), 0, 0, 0);
                clip.Closed = true;
                add(p1, "PS-VPCLIP", clip);
                Viewport clipped = (Viewport)add(p1, "PS-VP", new Viewport { CenterPoint = new Point3d(410, 130, 0), Width = 60, Height = 60 });
                clipped.NonRectClipEntityId = clip.ObjectId;
                clipped.NonRectClipOn = true;
                Entity solid = add(p1, "PS-TEXT", new Solid(new Point3d(0, 0, 0), new Point3d(30, 0, 0), new Point3d(0, 30, 0), new Point3d(30, 30, 0)));
                DrawOrderTable order = (DrawOrderTable)transaction.GetObject(p1.DrawOrderTableId, OpenMode.ForWrite);
                order.MoveToBottom(new ObjectIdCollection(new[] { solid.ObjectId }));

                // ------------------------------------------------ the targets
                BlockTableRecord p2 = space("P2");
                add(p2, "PS-TARGET", new DBText { Position = new Point3d(20, 20, 0), Height = 5, TextString = "OLD P2" });
                add(p2, "PS-LOCK", new Line(new Point3d(0, 0, 0), new Point3d(50, 50, 0)));
                add(p2, "PS-VP", new Viewport { CenterPoint = new Point3d(100, 100, 0), Width = 50, Height = 50 });

                BlockTableRecord p3 = space("P3");
                add(p3, "PS-TARGET", new DBText { Position = new Point3d(20, 20, 0), Height = 5, TextString = "OLD P3" });
                Entity circle = add(p3, "PS-VPCLIP", new Circle(new Point3d(200, 200, 0), Vector3d.ZAxis, 30));
                Viewport round = (Viewport)add(p3, "PS-VP", new Viewport { CenterPoint = new Point3d(200, 200, 0), Width = 60, Height = 60 });
                round.NonRectClipEntityId = circle.ObjectId;
                round.NonRectClipOn = true;

                transaction.Commit();
            }
        }

        private static void SetLayer(Database db, string name, bool locked, bool frozenOff)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                LayerTable layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
                LayerTableRecord layer = (LayerTableRecord)transaction.GetObject(layers[name], OpenMode.ForWrite);
                if (locked)
                    layer.IsLocked = true;
                if (frozenOff)
                {
                    layer.IsFrozen = true;
                    layer.IsOff = true;
                }

                transaction.Commit();
            }
        }
    }
}
