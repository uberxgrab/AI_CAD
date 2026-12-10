using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Commands;
using HvacAiCadAddin.Vrv;

[assembly: CommandClass(typeof(OduRiserAcadTests.OduRiserAcadTestCommands))]

namespace OduRiserAcadTests
{
    // Runs on a copy of a drawing (any drawing without the ODU blocks) and a copy of CAD\MEP_DWT_3.dwg.
    // The results go to the file named by HVACODU_LOG (accoreconsole's stdout is UTF-16).
    public class OduRiserAcadTestCommands
    {
        private static int passed, failed;

        private static void Log(string text)
        {
            string path = Environment.GetEnvironmentVariable("HVACODU_LOG") ?? Path.Combine(Path.GetTempPath(), "hvacodu.log");
            File.AppendAllText(path, text + Environment.NewLine, new UTF8Encoding(false));
        }

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok) { passed++; Log("PASS " + name); }
            else { failed++; Log("FAIL " + name + " :: " + detail); }
        }

        [CommandMethod("ODURISERTEST")]
        public void RunAll()
        {
            try
            {
                Body();
            }
            catch (System.Exception ex)
            {
                failed++;
                Log("FAIL ODURISERTEST crashed :: " + ex);
            }
            finally
            {
                Log("SUMMARY passed=" + passed + " failed=" + failed);
            }
        }

        private static void Body()
        {
            Database db = HostApplicationServices.WorkingDatabase;
            string templatePath = Environment.GetEnvironmentVariable("HVACODU_TEMPLATE");
            string error;
            TemplateSource template = TemplateSource.TryOpen(templatePath, out error);
            Check("template opens", template != null, error);
            if (template == null)
                return;

            using (template)
            {
                Check("ODU-12 HP not in the work drawing before", !DrawingHas(db, "ODU-12 HP"));

                // Indoor units: two tagged (HVACPLACEUNITS data), one by block name only, one valve (no capacity).
                List<string> missing;
                template.ImportBlocks(db, new[] { "FCU-CAS-2.8 kW", "FCU-CAS-5.6 kW", "HVAC_2 WAYS ELECTRICAL MODULATING VALVE" }, out missing);
                Check("indoor blocks imported", missing.Count == 0, string.Join(",", missing));
                List<ObjectId> inserted = new List<ObjectId>();
                using (Transaction transaction = db.TransactionManager.StartTransaction())
                {
                    VrvUnitReader.EnsureRegApp(transaction, db, IndoorCapacity.PlacedApp);
                    BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    inserted.Add(Insert(transaction, db, space, table["FCU-CAS-2.8 kW"], 1000, 1000, 25, 2.8, true));
                    inserted.Add(Insert(transaction, db, space, table["FCU-CAS-5.6 kW"], 3000, 1000, 50, 5.6, true));
                    inserted.Add(Insert(transaction, db, space, table["FCU-CAS-5.6 kW"], 5000, 1000, 50, 5.6, false));
                    inserted.Add(Insert(transaction, db, space, table["HVAC_2 WAYS ELECTRICAL MODULATING VALVE"], 7000, 1000, 0, 0, false));
                    transaction.Commit();
                }

                IndoorReadResult read = VrvUnitReader.Read(db, inserted);
                Check("three units read", read.Units.Count == 3, read.Units.Count.ToString());
                Check("valve skipped", read.Skipped.Count == 1, read.Skipped.Count.ToString());
                int total = OduPlanner.Sum(read.Units);
                Check("total index 125", total == 125, total.ToString());
                Check("sources", read.Units[0].Source == "placed" && read.Units[2].Source == "block",
                    read.Units[0].Source + "/" + read.Units[2].Source);

                // Plan, block resolution against the template (no ODU-5 HP there).
                OduPlan plan = OduPlanner.Plan(read.Units.Count, total, 0);
                Check("6 HP by default, never 5", plan.Hp == 6, plan.Hp.ToString());
                OduBlockChoice choice = OduPlanner.ResolveBlock(5, name => template.HasBlock(name));
                Check("5 HP resolves to ODU-6 HP", choice.BlockName == "ODU-6 HP" && choice.Substitute && !choice.Fallback,
                    choice.BlockName);
                plan = OduPlanner.Plan(read.Units.Count, total, 6);
                OduBlockChoice exact = OduPlanner.ResolveBlock(6, name => template.HasBlock(name));
                Check("6 HP is exact", exact.BlockName == "ODU-6 HP" && !exact.Substitute, exact.BlockName);

                // First write.
                OduWriteRequest request = new OduWriteRequest
                {
                    Blocks = new[] { exact }, X = 20000, Y = 5000, Rotation = 0, Plan = plan,
                    LabelText = OduPlanner.LabelText(plan, "RXYQ6T"), WriteLabel = true, TextHeight = 150
                };
                OduWriteResult first = OduWriter.Write(db, db.CurrentSpaceId, request, template);
                Check("first write has a handle", !string.IsNullOrEmpty(first.Handle));
                Check("ODU-6 HP now in the drawing", DrawingHas(db, "ODU-6 HP"));
                int entities = BlockEntityCount(db, "ODU-6 HP");
                Check("block is the template's", entities > 50, entities + " entities");
                int odu, labels;
                CountOdu(db, out odu, out labels);
                Check("one ODU and one label", odu == 1 && labels == 1, odu + "/" + labels);
                Check("ODU tag fields", TagOk(db, first.Handle, plan));
                Check("one module tag", ModuleTagOk(db, first.Handle, 6, 1, 1, first.Handle));
                Check("layers exist", LayerExists(db, OduSettings.UnitLayer) && LayerExists(db, OduSettings.LabelLayer));

                // Replace: pick the written block, write again elsewhere, rotated.
                ObjectId oldId = db.GetObjectId(false, new Handle(Convert.ToInt64(first.Handle, 16)), 0);
                OduPlan plan2 = OduPlanner.Plan(read.Units.Count, total, 8);
                OduBlockChoice choice8 = OduPlanner.ResolveBlock(8, name => template.HasBlock(name));
                request = new OduWriteRequest
                {
                    Blocks = new[] { choice8 }, X = 22000, Y = 5000, Rotation = Math.PI / 2, Plan = plan2,
                    LabelText = OduPlanner.LabelText(plan2, ""), WriteLabel = true, TextHeight = 150, ReplaceId = oldId
                };
                OduWriteResult second = OduWriter.Write(db, db.CurrentSpaceId, request, template);
                Check("replace reported", second.Replaced);
                CountOdu(db, out odu, out labels);
                Check("still one ODU and one label after replace", odu == 1 && labels == 1, odu + "/" + labels);
                Check("new handle", second.Handle != first.Handle);
                Check("replaced tag is 8 HP", TagOk(db, second.Handle, plan2));

                // Fallback blocks: no template, so each module is drawn under its own name (two new blocks in one write).
                OduPlan big = OduPlanner.Plan(30, 1150, 0);
                List<OduBlockChoice> drawn = Blocks(big, name => false);
                Check("fallback choice", drawn.Count == 2 && drawn[0].Fallback && drawn[0].BlockName == "ODU-24 HP"
                    && drawn[1].BlockName == "ODU-22 HP", OduPlanner.BlockNames(drawn));
                request = new OduWriteRequest
                {
                    Blocks = drawn, X = 30000, Y = 5000, Rotation = 0, Plan = big,
                    LabelText = OduPlanner.LabelText(big, ""), WriteLabel = true, TextHeight = 150
                };
                OduWriteResult third = OduWriter.Write(db, db.CurrentSpaceId, request, null);
                // outline, two fans, name
                Check("fallback blocks drawn", BlockEntityCount(db, "ODU-24 HP") == 4 && BlockEntityCount(db, "ODU-22 HP") == 4,
                    BlockEntityCount(db, "ODU-24 HP") + "/" + BlockEntityCount(db, "ODU-22 HP") + " entities");
                CountOdu(db, out odu, out labels);
                Check("two systems now", odu == 3 && labels == 2, odu + "/" + labels);
                Log("  notes: " + string.Join(" | ", third.Notes));
                OduWriteResult gone = Place(db, template, OduPlanner.Plan(30, 300, 12), 30000, 5000, 0, Id(db, third.Handles[1]));
                CountOdu(db, out odu, out labels);
                Check("a drawn system is replaced by one module", gone.Replaced && gone.Handles.Count == 1 && odu == 2 && labels == 2,
                    odu + "/" + labels);

                Modules(db, template);
                LocalTag(db, template);

                // Riser.
                RiserSettings settings = new RiserSettings();
                List<RiserFloorInput> floors = new List<RiserFloorInput>
                {
                    new RiserFloorInput { Name = "Floor 3", UnitCount = 2, FloorIndex = 100, X = 1000, Y = 80000 },
                    new RiserFloorInput { Name = "Floor 2", UnitCount = 3, FloorIndex = 125, X = 1000, Y = 40000 },
                    new RiserFloorInput { Name = "Floor 1", UnitCount = 4, FloorIndex = 140, X = 1000, Y = 0 }
                };
                RiserPlan riser = RiserPlanner.Plan("R1", floors, 0, settings.FloorHeight, false);
                RiserWriteResult r1 = RiserWriter.Write(db, db.CurrentSpaceId, riser, settings, 5000, 90000);
                Check("3 markers", r1.Markers == 3, r1.Markers.ToString());
                Log("  schedule as table: " + r1.UsedTable + "  notes: " + string.Join(" | ", r1.Notes));
                int circles, texts, schedules;
                CountRiser(db, "R1", out circles, out texts, out schedules);
                Check("3 circles, 3 texts, 1 schedule", circles == 3 && texts == 3 && schedules == 1,
                    circles + "/" + texts + "/" + schedules);
                Check("riser layer", LayerExists(db, RiserSettings.Layer));
                Check("riser tag contents", RiserTagOk(db, "R1", "Floor 2", 1, 125, 225, "22.2/9.5"));
                Check("main segment tag", RiserTagOk(db, "R1", "Floor 1", 2, 140, 365, "28.6/12.7"));
                Check("marker text", AnyMText(db, "Riser R1 · Floor 2 · %%C22.2/9.5 · Σ225"));

                RiserWriteResult r2 = RiserWriter.Write(db, db.CurrentSpaceId, riser, settings, 5000, 90000);
                Check("rerun erases the earlier set", r2.Erased == 7, r2.Erased.ToString());
                CountRiser(db, "R1", out circles, out texts, out schedules);
                Check("rerun leaves one set", circles == 3 && texts == 3 && schedules == 1, circles + "/" + texts + "/" + schedules);

                RiserPlan other = RiserPlanner.Plan("R2", floors, 0, settings.FloorHeight, false);
                RiserWriter.Write(db, db.CurrentSpaceId, other, settings, 15000, 90000);
                CountRiser(db, "R1", out circles, out texts, out schedules);
                Check("other riser name keeps R1", circles == 3 && texts == 3 && schedules == 1, circles + "/" + texts + "/" + schedules);
                CountRiser(db, "R2", out circles, out texts, out schedules);
                Check("R2 written", circles == 3 && texts == 3 && schedules == 1, circles + "/" + texts + "/" + schedules);
            }
        }

        // Outdoor units of several modules: 40 HP two blocks, 60 HP three, one label each, replace by any module, a copy.
        private static void Modules(Database db, TemplateSource template)
        {
            int odu, labels, odu0, labels0;
            CountOdu(db, out odu0, out labels0);
            OduPlan plan40 = OduPlanner.Plan(9, 960, 0);
            OduWriteResult a = Place(db, template, plan40, 100000, 5000, 0, ObjectId.Null);
            CountOdu(db, out odu, out labels);
            Check("40 HP: two blocks, one label", odu == odu0 + 2 && labels == labels0 + 1 && a.Handles.Count == 2, odu + "/" + labels);
            Check("40 HP: both are ODU-20 HP", NameOf(db, a.Handles[0]) == "ODU-20 HP" && NameOf(db, a.Handles[1]) == "ODU-20 HP",
                NameOf(db, a.Handles[0]) + "/" + NameOf(db, a.Handles[1]));
            Check("40 HP: the template's block", BlockEntityCount(db, "ODU-20 HP") > 50, BlockEntityCount(db, "ODU-20 HP") + " entities");
            for (int i = 0; i < 2; i++)
            {
                Check("40 HP: system tag on module " + (i + 1), TagOk(db, a.Handles[i], plan40));
                Check("40 HP: module tag on module " + (i + 1), ModuleTagOk(db, a.Handles[i], 20, i + 1, 2, a.Handle));
                Check("40 HP: HVACRISER reads 40 on module " + (i + 1), HpOf(db, a.Handles[i]) == 40);
            }

            Check("40 HP: places", At(db, a.Handles[0], 100000 - 720, 5000) && At(db, a.Handles[1], 100000 + 720, 5000));
            Check("40 HP: label text", AnyMText(db, "ODU-40 HP (20+20)\\PΣ index 960 / 1000\\P96 %"));

            // A copy in CAD keeps the system id in its tags; the original must survive its replace.
            List<string> copy = Copy(db, a.Handles, a.Handle, 2880);
            Check("the copy has the same system id", ModuleTagOk(db, copy[1], 20, 2, 2, a.Handle));
            OduPlan plan60 = OduPlanner.Plan(12, 1480, 0);
            double x, y;
            OduReplace.BasePoint(Part(db, copy[1]), out x, out y);
            Check("kept position is the copy's base point", Math.Abs(x - 102880) < 1e-6 && Math.Abs(y - 5000) < 1e-6, x + "," + y);
            OduWriteResult b = Place(db, template, plan60, x, y + 20000, Math.PI / 2, Id(db, copy[1]));
            CountOdu(db, out odu, out labels);
            Check("60 HP: three blocks, one label", b.Handles.Count == 3 && odu == odu0 + 5 && labels == labels0 + 2, odu + "/" + labels);
            Check("the copy is erased", b.Replaced && Erased(db, copy[0]) && Erased(db, copy[1]) && Erased(db, copy[2]));
            Check("the original stays", !Erased(db, a.Handles[0]) && !Erased(db, a.Handles[1]) && LabelsOf(db, a.Handle) == 1);
            Check("no note", b.Notes.Count == 0, string.Join(" | ", b.Notes));
            Check("60 HP: turned about the base point", At(db, b.Handles[0], x, y + 20000 - 1440) && At(db, b.Handles[1], x, y + 20000)
                && At(db, b.Handles[2], x, y + 20000 + 1440));

            // Replace through the second module: both blocks and the label go.
            OduWriteResult c = Place(db, template, OduPlanner.Plan(5, 251, 0), 100000, 5000, 0, Id(db, a.Handles[1]));
            CountOdu(db, out odu, out labels);
            Check("replaced through the second module", c.Replaced && Erased(db, a.Handles[0]) && Erased(db, a.Handles[1])
                && LabelsOf(db, a.Handle) == 0 && odu == odu0 + 4 && labels == labels0 + 2, odu + "/" + labels);
            Log("  curves of ODU-20 HP: " + Extents(db, "ODU-20 HP"));
            Log("  curves of ODU-12 HP: " + Extents(db, "ODU-12 HP"));

            // A unit placed before the modules existed (five values) is replaced as before.
            OduPlan plan12 = OduPlanner.Plan(5, 251, 0);
            OduWriteResult old = Place(db, template, plan12, 140000, 5000, 0, ObjectId.Null);
            DropModuleData(db, old.Handle);
            Check("old tag has five values", TagOk(db, old.Handle, plan12) && Values(db, old.Handle).Count == 6 && Part(db, old.Handle) == null);
            OduWriteResult renewed = Place(db, template, plan40, 140000, 5000, 0, Id(db, old.Handle));
            CountOdu(db, out odu, out labels);
            Check("old unit replaced with its label", renewed.Replaced && Erased(db, old.Handle) && LabelsOf(db, old.Handle) == 0
                && odu == odu0 + 6 && labels == labels0 + 3, odu + "/" + labels);
        }

        // The local mode's request (LocalOduRun): HP 0, one block, the indoor unit's handle as the last value.
        private static void LocalTag(Database db, TemplateSource template)
        {
            OduPlan plan = new OduPlan { UnitCount = 1, BlockName = "ODU-6 HP" };
            OduWriteResult local = OduWriter.Write(db, db.CurrentSpaceId, new OduWriteRequest
            {
                Blocks = new[] { new OduBlockChoice { BlockName = "ODU-6 HP" } }, X = 180000, Y = 5000, Plan = plan,
                LabelText = "ODU-6 HP\\Plocal", WriteLabel = true, TextHeight = 150, LinkedHandle = "2F"
            }, template);
            IList<object> v = Values(db, local.Handle);
            Check("local tag unchanged", v.Count == 7 && (short)v[1] == 0 && (int)v[2] == 0 && (int)v[3] == 0 && (double)v[4] == 0
                && (short)v[5] == 1 && (string)v[6] == "2F", string.Join(",", v));
            Check("local block on its point, one label", At(db, local.Handle, 180000, 5000) && LabelsOf(db, local.Handle) == 1);
            Check("local label place", LabelAt(db, local.Handle, 180000 + 465 + 200, 5000 - 383 + 225));
            OduWriteResult replaced = Place(db, template, OduPlanner.Plan(5, 251, 0), 180000, 5000, 0, Id(db, local.Handle));
            Check("local unit replaced with its label", replaced.Replaced && Erased(db, local.Handle) && LabelsOf(db, local.Handle) == 0);
        }

        private static List<OduBlockChoice> Blocks(OduPlan plan, Func<string, bool> has)
        {
            List<OduBlockChoice> blocks = new List<OduBlockChoice>();
            foreach (int hp in plan.Modules)
                blocks.Add(OduPlanner.ResolveBlock(hp, has));
            return blocks;
        }

        private static OduWriteResult Place(
            Database db, TemplateSource template, OduPlan plan, double x, double y, double rotation, ObjectId replaceId)
        {
            return OduWriter.Write(db, db.CurrentSpaceId, new OduWriteRequest
            {
                Blocks = Blocks(plan, name => template.HasBlock(name)), X = x, Y = y, Rotation = rotation, Plan = plan,
                LabelText = OduPlanner.LabelText(plan, ""), WriteLabel = true, TextHeight = 150, ReplaceId = replaceId
            }, template);
        }

        private static ObjectId Id(Database db, string handle)
        {
            return db.GetObjectId(false, new Handle(Convert.ToInt64(handle, 16)), 0);
        }

        // Reads something from an entity given by its handle.
        private static T With<T>(Database db, string handle, Func<Transaction, Entity, T> read)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                T value = read(transaction, (Entity)transaction.GetObject(Id(db, handle), OpenMode.ForRead));
                transaction.Commit();
                return value;
            }
        }

        private static bool Erased(Database db, string handle)
        {
            return Id(db, handle).IsErased;
        }

        private static string NameOf(Database db, string handle)
        {
            return With(db, handle, (t, e) => VrvUnitReader.EffectiveName(t, (BlockReference)e));
        }

        private static int HpOf(Database db, string handle)
        {
            return With(db, handle, (t, e) => OduWriter.ReadHp(e));
        }

        private static IList<object> Values(Database db, string handle)
        {
            return With(db, handle, (t, e) => VrvUnitReader.ReadValues(e, OduSettings.OduApp));
        }

        private static OduModulePart Part(Database db, string handle)
        {
            return With(db, handle, (t, e) => OduWriter.ReadPart((BlockReference)e));
        }

        private static bool At(Database db, string handle, double x, double y)
        {
            return With(db, handle, (t, e) => ((BlockReference)e).Position.DistanceTo(new Point3d(x, y, 0)) < 1e-6);
        }

        private static bool ModuleTagOk(Database db, string handle, int hp, int number, int count, string system)
        {
            IList<object> v = Values(db, handle);
            bool ok = v.Count == 10 && v[6] is short && (short)v[6] == hp && (short)v[7] == number && (short)v[8] == count
                && (string)v[9] == system;
            if (!ok)
                Log("  module tag values: " + string.Join(",", v));
            return ok;
        }

        private static List<MText> Labels(Transaction transaction, Database db, string system)
        {
            List<MText> found = new List<MText>();
            BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                MText text = transaction.GetObject(id, OpenMode.ForRead) as MText;
                if (text == null)
                    continue;
                IList<object> values = VrvUnitReader.ReadValues(text, OduSettings.LabelApp);
                if (values.Count == 2 && (string)values[1] == system)
                    found.Add(text);
            }

            return found;
        }

        private static int LabelsOf(Database db, string system)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                int count = Labels(transaction, db, system).Count;
                transaction.Commit();
                return count;
            }
        }

        private static bool LabelAt(Database db, string system, double x, double y)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                List<MText> labels = Labels(transaction, db, system);
                bool ok = labels.Count == 1 && labels[0].Location.DistanceTo(new Point3d(x, y, 0)) < 1e-6;
                transaction.Commit();
                return ok;
            }
        }

        // Copies the modules and the label as COPY does (DeepCloneObjects); returns their handles, the label last.
        private static List<string> Copy(Database db, List<string> modules, string system, double dx)
        {
            List<string> handles = new List<string>();
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                ObjectIdCollection ids = new ObjectIdCollection();
                foreach (string handle in modules)
                    ids.Add(Id(db, handle));
                ids.Add(Labels(transaction, db, system)[0].ObjectId);
                IdMapping map = new IdMapping();
                db.DeepCloneObjects(ids, db.CurrentSpaceId, map, false);
                foreach (ObjectId id in ids)
                {
                    Entity clone = (Entity)transaction.GetObject(map[id].Value, OpenMode.ForWrite);
                    clone.TransformBy(Matrix3d.Displacement(new Vector3d(dx, 0, 0)));
                    handles.Add(clone.Handle.ToString());
                }

                transaction.Commit();
            }

            return handles;
        }

        private static void DropModuleData(Database db, string handle)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                Entity entity = (Entity)transaction.GetObject(Id(db, handle), OpenMode.ForWrite);
                using (ResultBuffer buffer = entity.GetXDataForApplication(OduSettings.OduApp))
                {
                    TypedValue[] values = buffer.AsArray();
                    Array.Resize(ref values, 6);
                    using (ResultBuffer five = new ResultBuffer(values))
                        entity.XData = five;
                }

                transaction.Commit();
            }
        }

        // Extents of the visible curves of a block definition, for the log (the layout uses OduPlanner.Footprint).
        private static string Extents(Database db, string block)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                Extents3d box = new Extents3d();
                foreach (ObjectId id in (BlockTableRecord)transaction.GetObject(table[block], OpenMode.ForRead))
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity is Curve && entity.Visible && entity.Bounds.HasValue)
                        box.AddExtents(entity.Bounds.Value);
                }

                transaction.Commit();
                return box.MinPoint + " to " + box.MaxPoint;
            }
        }

        private static ObjectId Insert(
            Transaction transaction, Database db, BlockTableRecord space, ObjectId definition,
            double x, double y, int index, double kw, bool tag)
        {
            BlockReference reference = new BlockReference(new Point3d(x, y, 0), definition);
            reference.SetDatabaseDefaults(db);
            space.AppendEntity(reference);
            transaction.AddNewlyCreatedDBObject(reference, true);
            if (tag)
            {
                using (ResultBuffer buffer = new ResultBuffer(
                    new TypedValue((int)DxfCode.ExtendedDataRegAppName, IndoorCapacity.PlacedApp),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, "R1"),
                    new TypedValue((int)DxfCode.ExtendedDataInteger32, index),
                    new TypedValue((int)DxfCode.ExtendedDataReal, kw),
                    new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)1),
                    new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)1)))
                {
                    reference.XData = buffer;
                }
            }

            return reference.ObjectId;
        }

        private static bool DrawingHas(Database db, string block)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                bool has = ((BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead)).Has(block);
                transaction.Commit();
                return has;
            }
        }

        private static bool LayerExists(Database db, string layer)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                bool has = ((LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead)).Has(layer);
                transaction.Commit();
                return has;
            }
        }

        private static int BlockEntityCount(Database db, string block)
        {
            int count = 0;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (table.Has(block))
                {
                    BlockTableRecord record = (BlockTableRecord)transaction.GetObject(table[block], OpenMode.ForRead);
                    foreach (ObjectId unused in record)
                        count++;
                }

                transaction.Commit();
            }

            return count;
        }

        private static void CountOdu(Database db, out int odu, out int labels)
        {
            odu = 0;
            labels = 0;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null || entity.IsErased)
                        continue;
                    if (entity is BlockReference && VrvUnitReader.HasApp(entity, OduSettings.OduApp))
                        odu++;
                    else if (entity is MText && VrvUnitReader.HasApp(entity, OduSettings.LabelApp))
                        labels++;
                }

                transaction.Commit();
            }
        }

        private static bool TagOk(Database db, string handle, OduPlan plan)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                ObjectId id = db.GetObjectId(false, new Handle(Convert.ToInt64(handle, 16)), 0);
                BlockReference reference = (BlockReference)transaction.GetObject(id, OpenMode.ForRead);
                IList<object> v = VrvUnitReader.ReadValues(reference, OduSettings.OduApp);
                bool ok = reference.Layer == OduSettings.UnitLayer && v.Count >= 6
                    && (short)v[1] == plan.Hp && (int)v[2] == plan.OduIndex && (int)v[3] == plan.IndoorTotal
                    && Math.Abs((double)v[4] - plan.Ratio) < 1e-6 && (short)v[5] == plan.UnitCount;
                if (!ok)
                    Log("  tag values: " + string.Join(",", v));
                transaction.Commit();
                return ok;
            }
        }

        private static void CountRiser(Database db, string name, out int circles, out int texts, out int schedules)
        {
            circles = 0;
            texts = 0;
            schedules = 0;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null || entity.IsErased)
                        continue;
                    IList<object> v = VrvUnitReader.ReadValues(entity, RiserSettings.RiserApp);
                    if (v.Count < 7 || !string.Equals(v[1] as string, name, StringComparison.Ordinal))
                        continue;
                    if (entity.Layer != RiserSettings.Layer)
                        continue;
                    if ((string)v[2] == "SCHEDULE")
                        schedules++;
                    else if (entity is Circle)
                        circles++;
                    else if (entity is MText)
                        texts++;
                }

                transaction.Commit();
            }
        }

        private static bool RiserTagOk(Database db, string name, string floor, int order, int floorIndex, int cumulative, string pair)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (!(entity is Circle) || entity.IsErased)
                        continue;
                    IList<object> v = VrvUnitReader.ReadValues(entity, RiserSettings.RiserApp);
                    if (v.Count == 7 && (string)v[1] == name && (string)v[2] == floor)
                    {
                        bool ok = (short)v[3] == order && (int)v[4] == floorIndex && (int)v[5] == cumulative && (string)v[6] == pair;
                        if (!ok)
                            Log("  riser tag: " + string.Join(",", v));
                        transaction.Commit();
                        return ok;
                    }
                }

                transaction.Commit();
                return false;
            }
        }

        private static bool AnyMText(Database db, string contents)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    MText text = transaction.GetObject(id, OpenMode.ForRead) as MText;
                    if (text != null && !text.IsErased && text.Contents == contents)
                    {
                        transaction.Commit();
                        return true;
                    }
                }

                transaction.Commit();
                return false;
            }
        }
    }
}
