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
            DefineBlock(b.Db);
            BuildLayouts(b, new[] { "P1", "P2", "P3", "P4" }, Fill);
        }

        private static void BuildLayouts(ScenarioBuilder b, string[] names, Action<Database, LayoutManager> fill)
        {
            Database db = b.Db;
            foreach (string layer in new[] { "PS-TEXT", "PS-LOCK", "PS-FROZEN", "PS-VP", "PS-VPCLIP", "PS-TARGET" })
                b.PlainLayer(layer);

            Database working = HostApplicationServices.WorkingDatabase;
            HostApplicationServices.WorkingDatabase = db;
            try
            {
                LayoutManager manager = LayoutManager.Current;
                // A new database has Layout1 (and on some CADs Layout2): the wanted ones are new layouts and those go. (ZWCAD 2026 adds a default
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

                fill(db, manager);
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

        // ---------------------------------------------------------------- HVACCOPYTOLAYOUTS alignment (26/12): sheets at different places
        // S1 (source): the block FRAME-A1 (841 x 594, attribute SHEET) at 0,0, the block LOGO at 700,20, a text, a viewport, plot window = the
        // frame. The targets, each with its own viewport(s) at 300+10n,200 seen from its sheet corner, its own model view and page setup:
        //   T1 frame at 1200,0: a plain viewport.                    T2 frame at 5000,-700: clipped by a polyline on the frozen, off layer.
        //   T3 frame at -12345.5,8000.25: one clipped by a circle on the locked layer, one display-locked.
        //   T4 frame at 0,20000: a twisted viewport on the locked layer with PS-TEXT frozen in it.
        //   T5 no common block, plot window at 30000,500.            T6 no mark at all, viewport at 40000,200.
        //   T7 filled by the first version of the command: the frame at 0,0, the viewport and the plot window still at 9000,0.
        //   T8 two frames (not clear), the LOGO at 7700,20 (the next largest common block).
        internal static void BuildFar(ScenarioBuilder b)
        {
            DefineFrame(b.Db, "FRAME-A1", 841, 594, true);
            DefineFrame(b.Db, "LOGO", 100, 40, false);
            DefineFrame(b.Db, "OLD-FRAME", 841, 594, false);
            BuildLayouts(b, new[] { "S1", "T1", "T2", "T3", "T4", "T5", "T6", "T7", "T8" }, FillFar);
        }

        private static void DefineFrame(Database db, string name, double width, double height, bool attribute)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForWrite);
                BlockTableRecord definition = new BlockTableRecord { Name = name, Origin = Point3d.Origin };
                table.Add(definition);
                transaction.AddNewlyCreatedDBObject(definition, true);
                Polyline frame = Outline(new Point2d(0, 0), new Point2d(width, 0), new Point2d(width, height), new Point2d(0, height));
                frame.SetDatabaseDefaults(db);
                definition.AppendEntity(frame);
                transaction.AddNewlyCreatedDBObject(frame, true);
                if (attribute)
                {
                    AttributeDefinition sheet = new AttributeDefinition(new Point3d(720, 80, 0), "A-00", "SHEET", "Sheet number", ObjectId.Null);
                    sheet.SetDatabaseDefaults(db);
                    sheet.Height = 10;
                    definition.AppendEntity(sheet);
                    transaction.AddNewlyCreatedDBObject(sheet, true);
                }

                transaction.Commit();
            }
        }

        private static Polyline Outline(params Point2d[] points)
        {
            Polyline outline = new Polyline();
            for (int i = 0; i < points.Length; i++)
                outline.AddVertexAt(i, points[i], 0, 0, 0);
            outline.Closed = true;
            return outline;
        }

        // Puts objects on the layouts of a drawing with sheets at different places (BuildFar, BuildXref).
        private sealed class SheetFiller
        {
            internal readonly LayerTable Layers;
            private readonly Database db;
            private readonly Transaction transaction;
            private readonly LayoutManager manager;
            private readonly BlockTable blocks;

            internal SheetFiller(Database db, Transaction transaction, LayoutManager manager)
            {
                this.db = db;
                this.transaction = transaction;
                this.manager = manager;
                Layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
                blocks = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
            }

            internal Entity Add(string name, string layer, Entity entity)
            {
                Layout layout = (Layout)transaction.GetObject(manager.GetLayoutId(name), OpenMode.ForRead);
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(layout.BlockTableRecordId, OpenMode.ForWrite);
                entity.SetDatabaseDefaults(db);
                entity.LayerId = Layers[layer];
                space.AppendEntity(entity);
                transaction.AddNewlyCreatedDBObject(entity, true);
                return entity;
            }

            // A reference of a block or xref; sheet = the text of its attributes, null for a block without attributes.
            internal void Insert(string name, string layer, string block, double x, double y, string sheet)
            {
                BlockReference reference = (BlockReference)Add(name, layer, new BlockReference(new Point3d(x, y, 0), blocks[block]));
                if (sheet == null)
                    return;
                foreach (ObjectId id in (BlockTableRecord)transaction.GetObject(blocks[block], OpenMode.ForRead))
                {
                    AttributeDefinition definition = transaction.GetObject(id, OpenMode.ForRead) as AttributeDefinition;
                    if (definition == null)
                        continue;
                    AttributeReference attribute = new AttributeReference();
                    attribute.SetAttributeFromBlock(definition, reference.BlockTransform);
                    attribute.TextString = sheet;
                    reference.AttributeCollection.AppendAttribute(attribute);
                    transaction.AddNewlyCreatedDBObject(attribute, true);
                }
            }

            internal void Text(string name, string content, double x, double y)
            {
                Add(name, "PS-TARGET", new DBText { Position = new Point3d(x, y, 0), Height = 10, TextString = content });
            }

            // Viewport n of the drawing: view centre 1000n,500n and scale 1:25(n+1), so that every view is its own.
            internal Viewport View(string name, string layer, double x, double y, double width, double height, int n, Entity clip)
            {
                Viewport viewport = (Viewport)Add(name, layer, new Viewport { CenterPoint = new Point3d(x, y, 0), Width = width, Height = height });
                viewport.ViewCenter = new Point2d(1000 * n, 500 * n);
                viewport.CustomScale = 1.0 / (25 * (n + 1));
                if (clip != null)
                {
                    viewport.NonRectClipEntityId = clip.ObjectId;
                    viewport.NonRectClipOn = true;
                }

                return viewport;
            }
        }

        private static void FillFar(Database db, LayoutManager manager)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                SheetFiller fill = new SheetFiller(db, transaction, manager);
                LayerTable layers = fill.Layers;
                Func<string, string, Entity, Entity> add = fill.Add;
                Action<string, string, double, double, string> insert = (name, block, x, y, sheet) => fill.Insert(name, "PS-TEXT", block, x, y, sheet);
                Action<string, string, double, double> text = fill.Text;
                Func<string, string, double, double, double, double, int, Entity, Viewport> view = fill.View;

                insert("S1", "FRAME-A1", 0, 0, "A-01");
                insert("S1", "LOGO", 700, 20, null);
                add("S1", "PS-TEXT", new DBText { Position = new Point3d(620, 540, 0), Height = 10, TextString = "NOTES" });
                view("S1", "PS-VP", 300, 300, 500, 400, 1, null);
                PageSetup(transaction, manager, "S1", 0, 0, true);

                insert("T1", "FRAME-A1", 1200, 0, "T-1");
                text("T1", "OLD T1", 1220, 550);
                view("T1", "PS-VP", 1510, 200, 400, 300, 2, null);
                PageSetup(transaction, manager, "T1", 1200, 0, false);

                insert("T2", "FRAME-A1", 5000, -700, "T-2");
                text("T2", "OLD T2", 5020, -150);
                Entity polygon = add("T2", "PS-FROZEN", Outline(new Point2d(5120, -650), new Point2d(5520, -650), new Point2d(5520, -450), new Point2d(5320, -350), new Point2d(5120, -450)));
                view("T2", "PS-VP", 5320, -500, 400, 300, 3, polygon);
                PageSetup(transaction, manager, "T2", 5000, -700, false);

                insert("T3", "FRAME-A1", -12345.5, 8000.25, "T-3");
                text("T3", "OLD T3", -12325.5, 8550.25);
                Entity round = add("T3", "PS-LOCK", new Circle(new Point3d(-12015.5, 8200.25, 0), Vector3d.ZAxis, 150));
                view("T3", "PS-VP", -12015.5, 8200.25, 300, 300, 4, round);
                view("T3", "PS-VP", -11745.5, 8200.25, 200, 300, 5, null).Locked = true;
                PageSetup(transaction, manager, "T3", -12345.5, 8000.25, false);

                insert("T4", "FRAME-A1", 0, 20000, "T-4");
                text("T4", "OLD T4", 20, 20550);
                Viewport twisted = view("T4", "PS-LOCK", 340, 20200, 400, 300, 6, null);
                twisted.TwistAngle = Math.PI / 6;
                twisted.FreezeLayersInViewport(new ObjectIdCollection(new[] { layers["PS-TEXT"] }).GetEnumerator());
                PageSetup(transaction, manager, "T4", 0, 20000, false);

                insert("T5", "OLD-FRAME", 30000, 500, null);
                text("T5", "OLD T5", 30020, 1050);
                view("T5", "PS-VP", 30350, 700, 400, 300, 7, null);
                PageSetup(transaction, manager, "T5", 30000, 500, false);

                text("T6", "OLD T6", 39700, 550);
                view("T6", "PS-VP", 40000, 200, 400, 300, 8, null);

                insert("T7", "FRAME-A1", 0, 0, "A-01");
                insert("T7", "LOGO", 700, 20, null);
                view("T7", "PS-VP", 9370, 200, 400, 300, 9, null);
                PageSetup(transaction, manager, "T7", 9000, 0, false);

                insert("T8", "FRAME-A1", 7000, 0, "T-8");
                insert("T8", "FRAME-A1", 7900, 0, "T-8B");
                insert("T8", "LOGO", 7700, 20, null);
                view("T8", "PS-VP", 7380, 200, 400, 300, 10, null);
                transaction.Commit();
            }
        }

        // ---------------------------------------------------------------- HVACCOPYTOLAYOUTS with xref title blocks (26/12)
        // The frame is an external reference: KHUNG-A1 (841 x 594, <drawings>\xref\KHUNG-A1.dwg, lower left corner at its origin). S1 (source) has it
        // at 0,0, the OVERLAY STAMP (100 x 40) at 700,20, an UNLOADED xref KHUNG-OFF at 900,0, KHUNG-LOST whose file is gone at 1800,0, a
        // text and a viewport; plot window = the frame. The targets, each with an old text and a viewport at 300+10n,200 seen from its corner:
        //   X1 KHUNG-A1 at 1200,0 and its plot window.               X2 KHUNG-A1 at -12345.5,8000.25, no plot window.
        //   X3 the SAME file under the name KHUNG-1 at 30000,500 and its plot window (no common block name).
        //   X4 only KHUNG-OFF at 40000,0, no plot window: no mark although S1 has it too (an unloaded xref has no extents).
        //   X5 only KHUNG-LOST at 50000,0, no plot window: the CAD draws a missing xref as a small text with its path, so it is a mark.
        //   X6 no KHUNG-A1, the overlay STAMP at 7700,20.             X7 KHUNG-A1 on the locked layer at 0,20000.
        internal static void BuildXref(ScenarioBuilder b)
        {
            string folder = System.IO.Path.Combine(ScriptedCommands.Work, "drawings", "xref");
            System.IO.Directory.CreateDirectory(folder);
            Func<string, double, double, string> file = (name, width, height) =>
            {
                string path = System.IO.Path.Combine(folder, name + ".dwg");
                if (!System.IO.File.Exists(path))
                    WriteFrameFile(path, width, height);
                return path;
            };
            string frame = file("KHUNG-A1", 841, 594), stamp = file("STAMP", 100, 40), off = file("KHUNG-OFF", 841, 594), lost = file("KHUNG-LOST", 841, 594);
            Database db = b.Db;
            Database working = HostApplicationServices.WorkingDatabase;
            HostApplicationServices.WorkingDatabase = db;
            try
            {
                db.AttachXref(frame, "KHUNG-A1");
                db.AttachXref(frame, "KHUNG-1");
                db.OverlayXref(stamp, "STAMP");
                ObjectId unloaded = db.AttachXref(off, "KHUNG-OFF");
                db.AttachXref(lost, "KHUNG-LOST");
                db.UnloadXrefs(new ObjectIdCollection(new[] { unloaded }));
            }
            finally
            {
                HostApplicationServices.WorkingDatabase = working;
            }

            BuildLayouts(b, new[] { "S1", "X1", "X2", "X3", "X4", "X5", "X6", "X7" }, FillXref);
            System.IO.File.Delete(lost);
        }

        // A title block drawing: its outline in model space from 0,0, on a layer of its own (KHUNG-A1|FRAME in the drawing that refers to it).
        private static void WriteFrameFile(string path, double width, double height)
        {
            using (Database file = new Database(true, true))
            {
                using (Transaction transaction = file.TransactionManager.StartTransaction())
                {
                    LayerTable layers = (LayerTable)transaction.GetObject(file.LayerTableId, OpenMode.ForWrite);
                    LayerTableRecord layer = new LayerTableRecord { Name = "FRAME" };
                    ObjectId layerId = layers.Add(layer);
                    transaction.AddNewlyCreatedDBObject(layer, true);
                    BlockTable table = (BlockTable)transaction.GetObject(file.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                    Polyline frame = Outline(new Point2d(0, 0), new Point2d(width, 0), new Point2d(width, height), new Point2d(0, height));
                    frame.SetDatabaseDefaults(file);
                    frame.LayerId = layerId;
                    model.AppendEntity(frame);
                    transaction.AddNewlyCreatedDBObject(frame, true);
                    transaction.Commit();
                }

                file.SaveAs(path, DwgVersion.Current);
            }
        }

        private static void FillXref(Database db, LayoutManager manager)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                SheetFiller fill = new SheetFiller(db, transaction, manager);
                fill.Insert("S1", "PS-TEXT", "KHUNG-A1", 0, 0, null);
                fill.Insert("S1", "PS-TEXT", "STAMP", 700, 20, null);
                fill.Insert("S1", "PS-TEXT", "KHUNG-OFF", 900, 0, null);
                fill.Insert("S1", "PS-TEXT", "KHUNG-LOST", 1800, 0, null);
                fill.Add("S1", "PS-TEXT", new DBText { Position = new Point3d(620, 540, 0), Height = 10, TextString = "NOTES" });
                fill.View("S1", "PS-VP", 300, 300, 500, 400, 1, null);
                PageSetup(transaction, manager, "S1", 0, 0, true);

                Action<string, string, string, double, double, int> target = (name, layer, xref, x, y, n) =>
                {
                    fill.Insert(name, layer, xref, xref == "STAMP" ? x + 700 : x, xref == "STAMP" ? y + 20 : y, null);
                    fill.Text(name, "OLD " + name, x + 20, y + 550);
                    fill.View(name, "PS-VP", x + 300 + 10 * n, y + 200, 400, 300, n, null);
                };
                target("X1", "PS-TEXT", "KHUNG-A1", 1200, 0, 2);
                PageSetup(transaction, manager, "X1", 1200, 0, false);
                target("X2", "PS-TEXT", "KHUNG-A1", -12345.5, 8000.25, 3);
                target("X3", "PS-TEXT", "KHUNG-1", 30000, 500, 4);
                PageSetup(transaction, manager, "X3", 30000, 500, false);
                target("X4", "PS-TEXT", "KHUNG-OFF", 40000, 0, 5);
                target("X5", "PS-TEXT", "KHUNG-LOST", 50000, 0, 6);
                target("X6", "PS-TEXT", "STAMP", 7000, 0, 7);
                target("X7", "PS-LOCK", "KHUNG-A1", 0, 20000, 8);
                transaction.Commit();
            }
        }

        // AutoCAD gives a layout of a drawing built this way, never activated before, a page setup of its own (Extents, scaled to fit) when it
        // is first activated, S1 already when the drawing is opened: the scripts set the one of S1, and of T7 for the scenario that stands on
        // it, again (HVACTESTPAGESETUP) before the command.
        internal static void SourcePageSetup(Database db)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                PageSetup(transaction, LayoutManager.Current, "S1", 0, 0, true);
                if (LayoutManager.Current.LayoutExists("T7"))
                    PageSetup(transaction, LayoutManager.Current, "T7", 9000, 0, false);
                transaction.Commit();
            }
        }

        // A page setup that plots the 841 x 594 window at x,y; the source's differs from the targets' in every option. The PDF device and its A1
        // paper are taken when the CAD has them (their names differ per CAD).
        private static void PageSetup(Transaction transaction, LayoutManager manager, string name, double x, double y, bool source)
        {
            Layout layout = (Layout)transaction.GetObject(manager.GetLayoutId(name), OpenMode.ForWrite);
            PlotSettingsValidator validator = PlotSettingsValidator.Current;
            Action<string, Action> set = (what, action) =>
            {
                try
                {
                    action();
                }
                catch (System.Exception ex)
                {
                    HvacAiCadAddin.TestMode.Log("page setup of " + name + ": " + what + " not set: " + ex.Message);
                }
            };
            if (source)
                set("device", () =>
                {
                    string device = null;
                    foreach (string item in validator.GetPlotDeviceList())
                        if (device == null && item.StartsWith("DWG to PDF", StringComparison.OrdinalIgnoreCase))
                            device = item;
                    validator.SetPlotConfigurationName(layout, device ?? "None", null);
                    foreach (string item in validator.GetCanonicalMediaNameList(layout))
                        if (item.IndexOf("full_bleed_A1", StringComparison.OrdinalIgnoreCase) >= 0 && item.IndexOf("(841", StringComparison.Ordinal) >= 0)
                        {
                            validator.SetCanonicalMediaName(layout, item);
                            break;
                        }
                });
            set("units", () => validator.SetPlotPaperUnits(layout, PlotPaperUnit.Millimeters));
            set("window", () => validator.SetPlotWindowArea(layout, new Extents2d(x, y, x + 841, y + 594)));
            set("plot type", () => validator.SetPlotType(layout, Autodesk.AutoCAD.DatabaseServices.PlotType.Window));
            set("scale", () =>
            {
                validator.SetUseStandardScale(layout, false);
                validator.SetCustomPrintScale(layout, source ? new CustomScale(1, 1) : new CustomScale(1, 2));
            });
            set("centred", () => validator.SetPlotCentered(layout, false));
            if (source)
            {
                set("origin", () => validator.SetPlotOrigin(layout, new Point2d(1.5, 2.5)));
                set("style table", () => validator.SetCurrentStyleSheet(layout, "monochrome.ctb"));
                set("lineweights", () => layout.PrintLineweights = false);
                set("transparency", () => layout.PlotTransparency = true);
                set("setup name", () => layout.PlotSettingsName = "A1-PDF");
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
