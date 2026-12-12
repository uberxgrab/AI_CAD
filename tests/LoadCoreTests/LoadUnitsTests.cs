using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using HvacAiCadAddin.Load;
using HvacAiCadAddin.Units;
using PipeCoreTests;

#pragma warning disable 649 // fields set by the JSON serializer

namespace LoadCoreTests
{
    [DataContract]
    internal sealed class ClassifyCase
    {
        [DataMember(Name = "name")] public string Name;
        [DataMember(Name = "kind")] public string Kind;
        [DataMember(Name = "type")] public string Type;
    }

    [DataContract]
    internal sealed class ClassifyVectors
    {
        [DataMember(Name = "cases")] public ClassifyCase[] Cases;
    }

    // HVACLOADUNITS core (phase D1 of docs/SIZING_REVIEW_PLAN.md): LoadCore.Classify against the vector Python is also checked
    // against, the per-room formula with a W/m2 override, the review model (rows, units, edits, actions, warnings) and the tags.
    // Expectations come from the plan (section 3.D) and the Daikin tables of UnitPlacementCore, worked out by hand in the comments.
    internal static class LoadUnitsTests
    {
        private static string Here([CallerFilePath] string here = "")
        {
            return Path.GetDirectoryName(here);
        }

        private static LoadTable Table()
        {
            string path = Path.GetFullPath(Path.Combine(Here(), "..", "..", LoadCore.TableName));
            return LoadCore.ParseTable(File.ReadAllText(path));
        }

        public static void Run()
        {
            Check.Case("classify vectors (parity with heat_load.classify)", ClassifyVector);
            Check.Case("rows are listed in floor order (docs/ROOM_ORDER_PLAN.md)", FloorOrder);
            Check.Case("classify details", ClassifyDetails);
            Check.Case("room load and W/m2 override", RoomLoad);
            Check.Case("room tag round trip", RoomTag);
            Check.Case("unit tag read", UnitTag);
            Check.Case("script parse", ScriptParse);
            Check.Case("model: rows, loads, choices, summary", ModelRows);
            Check.Case("model: unit actions", Actions);
            Check.Case("edit: type", EditType);
            Check.Case("edit: W/m2", EditWm2);
            Check.Case("edit: model and number", EditModel);
            Check.Case("edit: skip, reset, move, safety", EditOthers);
            Check.Case("edit: refused", EditRefused);
            Check.Case("warnings", Warnings);
            Check.Case("room profiles from the name", RoomProfileNames);
            Check.Case("room family", RoomFamily);
            Check.Case("assembly edits: family, variant, flexible duct", AssemblyEdits);
            Check.Case("moved units", MovedUnits);
            Check.Case("AI edits (plan P1): model by kW, local pins, wall offset", AiEdits);
        }

        // ---- LoadCore.Classify

        private static void ClassifyVector()
        {
            LoadTable table = Table();
            string json = File.ReadAllText(Path.Combine(Here(), "classify_vectors.json"), Encoding.UTF8);
            ClassifyVectors vectors;
            using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(json.TrimStart('﻿'))))
                vectors = (ClassifyVectors)new DataContractJsonSerializer(typeof(ClassifyVectors)).ReadObject(stream);
            Check.True("the vector has cases", vectors.Cases != null && vectors.Cases.Length >= 50, vectors.Cases == null ? "null" : vectors.Cases.Length.ToString());
            foreach (ClassifyCase item in vectors.Cases)
                Check.Equal("classify '" + item.Name + "' (" + item.Kind + ")", item.Type, LoadCore.Classify(item.Name, item.Kind, table));
        }

        private static void ClassifyDetails()
        {
            LoadTable table = Table();
            Check.Equal("null name is other", "other", LoadCore.Classify(null, "room", table));
            Check.Equal("empty name is other", "other", LoadCore.Classify("  ", "room", table));
            Check.Equal("a shaft is a shaft whatever its name", "shaft", LoadCore.Classify("Văn phòng", "shaft", table));
            Check.Equal("no table is other", "other", LoadCore.Classify("Văn phòng", "room", null));
            Check.Equal("whole words only: 'ngu' is not inside 'ngung'", "other", LoadCore.Classify("Ngung", "room", table));
            Check.Equal("accents and case are ignored", "office", LoadCore.Classify("VĂN  PHÒNG", "room", table));
            Check.Equal("a room name with accents", "dining", LoadCore.Classify("Phòng ăn", "room", table));
            Check.Equal("Normalize", "mat bang", LoadCore.Normalize("MẶT  BẰNG"));
            Check.Equal("Normalize d with stroke", "dong", LoadCore.Normalize("Đồng"));
            LoadTable noShaft = Table();
            noShaft.Types.Remove("shaft");
            Check.Equal("a table without a shaft type gives other", "other", LoadCore.Classify("HKT", "shaft", noShaft));
        }

        // ---- LoadCore.RoomLoad

        private static void RoomLoad()
        {
            LoadTable table = Table();
            bool cooled;
            double w;
            // 20 m2 office, 180 W/m2, safety 1.1: 3.96 kW.
            Check.Near("office 20 m2", 3.96, LoadCore.RoomLoad(table, "office", "room", 20, null, 1.1, out cooled, out w));
            Check.True("cooled", cooled);
            Check.Near("table W/m2", 180, w);
            Check.Near("override 200 W/m2: 4.4 kW", 4.4, LoadCore.RoomLoad(table, "office", "room", 20, 200, 1.1, out cooled, out w));
            Check.Near("override is the W/m2 used", 200, w);
            Check.Near("override 0 is a number: 0 kW", 0, LoadCore.RoomLoad(table, "office", "room", 20, 0, 1.1, out cooled, out w));
            Check.Near("a negative override is ignored", 3.96, LoadCore.RoomLoad(table, "office", "room", 20, -5, 1.1, out cooled, out w));
            Check.Near("NaN override is ignored", 3.96, LoadCore.RoomLoad(table, "office", "room", 20, double.NaN, 1.1, out cooled, out w));
            Check.Near("a type that is not cooled has no load", 0, LoadCore.RoomLoad(table, "wc", "room", 20, 200, 1.1, out cooled, out w));
            Check.False("and is not cooled", cooled);
            Check.Near("its W/m2 is 0", 0, w);
            Check.Near("a shaft is never cooled", 0, LoadCore.RoomLoad(table, "office", "shaft", 2, null, 1.1, out cooled, out w));
            Check.False("shaft not cooled", cooled);

            // PriorOverride: an earlier HVACAI_LOAD W/m2 is kept as an override only when it differs from the table's.
            Check.True("prior 200 on an office is kept", LoadCore.PriorOverride(table, "office", "room", 200) == 200);
            Check.False("prior 180 equals the table: no override", LoadCore.PriorOverride(table, "office", "room", 180).HasValue);
            Check.False("no prior: no override", LoadCore.PriorOverride(table, "office", "room", null).HasValue);
            Check.False("negative prior: no override", LoadCore.PriorOverride(table, "office", "room", -1).HasValue);
            Check.False("a type that is not cooled: no override", LoadCore.PriorOverride(table, "wc", "room", 200).HasValue);
            Check.False("a shaft: no override", LoadCore.PriorOverride(table, "office", "shaft", 200).HasValue);
            Check.Near("an unknown type uses 'other' (180)", 3.96, LoadCore.RoomLoad(table, "nonsense", "room", 20, null, 1.1, out cooled, out w));
            // The samples of heat_load.py's own run (LoadTests): bedroom 20 m2 3.3 kW, hotel 25 m2 4.675 kW.
            Check.Near("bedroom sample", 3.3, LoadCore.RoomLoad(table, "bedroom", "room", 20, null, 1.1, out cooled, out w));
            Check.Near("hotel sample", 4.675, LoadCore.RoomLoad(table, "hotel", "room", 25, null, 1.1, out cooled, out w));
            Check.Near("no table: cooled at 180 W/m2", 3.96, LoadCore.RoomLoad(null, "office", "room", 20, null, 1.1, out cooled, out w));
        }

        // ---- the tags

        private static void RoomTag()
        {
            LoadUnitsRow row = new LoadUnitsRow { Type = "meeting", TypeByUser = true, WOverride = 210.5, Skipped = true, PinIndex = 63, PinCount = 2 };
            object[] values = LoadUnitsTags.RoomValues(row, 1.25);
            List<object> list = new List<object> { LoadUnitsTags.RoomDraftApp };
            list.AddRange(values);
            LoadUnitsRow back = new LoadUnitsRow();
            double safety;
            Check.True("read", LoadUnitsTags.ReadRoom(list, back, out safety));
            Check.Equal("type", "meeting", back.Type);
            Check.True("type by the user", back.TypeByUser);
            Check.Near("override", 210.5, back.WOverride.Value);
            Check.True("skipped", back.Skipped);
            Check.Equal("pinned index", 63, back.PinIndex);
            Check.Equal("pinned count", 2, back.PinCount);
            Check.Near("safety", 1.25, safety);

            LoadUnitsRow plain = new LoadUnitsRow { Type = "office" };
            list = new List<object> { LoadUnitsTags.RoomDraftApp };
            list.AddRange(LoadUnitsTags.RoomValues(plain, 1.1));
            back = new LoadUnitsRow();
            Check.True("read the plain one", LoadUnitsTags.ReadRoom(list, back, out safety));
            Check.True("no override", !back.WOverride.HasValue);
            Check.False("not by the user", back.TypeByUser);
            Check.False("not skipped", back.Skipped);
            Check.Equal("auto model", 0, back.PinIndex + back.PinCount);
            Check.False("a short tag is refused", LoadUnitsTags.ReadRoom(new List<object> { "x", "office" }, new LoadUnitsRow(), out safety));
            Check.False("a null tag is refused", LoadUnitsTags.ReadRoom(null, new LoadUnitsRow(), out safety));
        }

        private static void UnitTag()
        {
            // [app][room id][index int][kW][n][of][x][y][rotation][room handle]
            List<object> values = new List<object> { LoadUnitsTags.UnitDraftApp, "R2", 100, 11.2, (short)1, (short)2, 1000.5, 2000.25, 0.5, "2A3" };
            LoadUnitsUnit unit = LoadUnitsTags.ReadUnit(values);
            Check.True("read", unit != null);
            Check.Equal("room id", "R2", unit.RoomId);
            Check.Equal("index", 100, unit.Index);
            Check.Near("kW", 11.2, unit.Kw);
            Check.Equal("number", 1, unit.Number);
            Check.Equal("of", 2, unit.Of);
            Check.Near("original x", 1000.5, unit.OrigX);
            Check.Near("original y", 2000.25, unit.OrigY);
            Check.Near("original rotation", 0.5, unit.OrigRotation);
            Check.Equal("room handle", "2A3", unit.RoomKey);
            Check.True("too short", LoadUnitsTags.ReadUnit(new List<object> { "x", "R2" }) == null);
            values[6] = "text";
            Check.True("a text where a number should be", LoadUnitsTags.ReadUnit(values) == null);
        }

        private static void ScriptParse()
        {
            LoadUnitsScript script = LoadUnitsScript.Parse(
                "{\"ops\": [{\"op\":\"set_type\",\"id\":\"R3\",\"type\":\"meeting\"},{\"op\":\"set_wm2\",\"id\":\"R2\",\"value\":200},"
                + "{\"op\":\"move_unit\",\"id\":\"R2\",\"index\":1,\"x\":2000,\"y\":3475},{\"op\":\"set_model\",\"id\":\"R3\",\"index\":50,\"count\":2},{\"op\":\"commit\"}]}");
            Check.Equal("five ops", 5, script.Ops.Length);
            Check.Equal("type", "meeting", script.Ops[0].Type);
            Check.Near("value", 200, script.Ops[1].Value.Value);
            Check.Near("x", 2000, script.Ops[2].X);
            Check.Equal("index", 1, script.Ops[2].Index);
            Check.Equal("count", 2, script.Ops[3].Count);
            Check.True("commit ends", script.Ops[4].IsEnd && !script.Ops[0].IsEnd);
            Check.True("op names are not case sensitive", new LoadUnitsOp { Op = "COMMIT" }.IsOp("commit"));
            bool failed = false;
            try { LoadUnitsScript.Parse(""); } catch (FormatException) { failed = true; }
            Check.True("an empty script is refused", failed);
            failed = false;
            try { LoadUnitsScript.Parse("{\"x\": 1}"); } catch (FormatException) { failed = true; }
            Check.True("a script without ops is refused", failed);
            failed = false;
            try { LoadUnitsScript.Parse("not json"); } catch (FormatException) { failed = true; }
            Check.True("not JSON is refused", failed);
        }

        // ---- the model

        private static double[][] Box(double x, double y, double w, double h)
        {
            return new[] { new[] { x, y }, new[] { x + w, y }, new[] { x + w, y + h }, new[] { x, y + h } };
        }

        private static LoadUnitsRow Row(LoadTable table, string key, string id, string name, double area, string kind = "room")
        {
            return new LoadUnitsRow
            {
                Key = key, Id = id, Name = name, Kind = kind, AreaM2 = area, Polygon = Box(0, 0, 1000, 1000),
                Type = LoadCore.Classify(name, kind, table)
            };
        }

        private static LoadUnitsUnit Unit(string roomKey, string roomId, int index, double kw, int number, int of, double x = 100, double y = 100)
        {
            return new LoadUnitsUnit
            {
                Key = "U" + roomKey + number, RoomKey = roomKey, RoomId = roomId, Index = index, Kw = kw, Number = number, Of = of,
                X = x, Y = y, OrigX = x, OrigY = y
            };
        }

        /// <summary>
        /// R1 "Văn phòng 1" 42.1 m2 office: 42.1 x 180 x 1.1 / 1000 = 8.3358 kW; 7.1 x 1.03 = 7.313 is short, 9.0 x 1.03 = 9.27 covers it: one 9.0 kW (80).
        /// R2 "Sảnh" 188 m2 lobby 150 W/m2: 31.02 kW; above 16 x 1.03 = 16.48, so 2 units of 15.51 kW, 16 kW each (140).
        /// R3 "WC" 12 m2: not cooled. R4 a 2 m2 shaft.
        /// </summary>
        private static LoadUnitsModel Sample(LoadTable table, bool withUnits)
        {
            LoadUnitsModel model = new LoadUnitsModel { Table = table, Safety = 1.1 };
            List<LoadUnitsRow> rows = new List<LoadUnitsRow>
            {
                Row(table, "h4", "R4", "", 2, "shaft"),
                Row(table, "h3", "R3", "WC", 12),
                Row(table, "h2", "R2", "Sảnh", 188),
                Row(table, "h1", "R1", "Văn phòng 1", 42.1)
            };
            List<LoadUnitsUnit> units = new List<LoadUnitsUnit>();
            if (withUnits)
            {
                units.Add(Unit("h1", "R1", 80, 9.0, 1, 1, 500, 500));
                units.Add(Unit("h2", "R2", 140, 16, 1, 2, 300, 300));
                units.Add(Unit("h2", "R2", 140, 16, 2, 2, 1300, 300));
            }

            model.Sync(rows, units);
            return model;
        }

        private static void FloorOrder()
        {
            LoadTable table = Table();
            // Two floors 40 m apart: ids 101 / 102 on the left one, 201 on the right one, the drawing lists them the other way round and
            // 102 sits above 101 (a row higher).
            LoadUnitsRow Placed(string key, string id, double x, double y)
            {
                LoadUnitsRow row = Row(table, key, id, "Phòng", 12);
                row.Polygon = Box(x, y, 3000, 2000);
                return row;
            }

            LoadUnitsModel model = new LoadUnitsModel { Table = table, Safety = 1.1 };
            model.Sync(new List<LoadUnitsRow> { Placed("c", "201", 40000, 0), Placed("b", "101", 0, 0), Placed("a", "102", 0, 5000) }, new List<LoadUnitsUnit>());
            Check.Equal("the upper row first, then the lower, then the next floor", "102 101 201", string.Join(" ", model.Rows.Select(r => r.Id).ToArray()));
            Check.Equal("floor numbers", "1 1 2", string.Join(" ", model.Rows.Select(r => r.Floor.ToString()).ToArray()));
            model.Sync(new List<LoadUnitsRow> { Placed("b", "101", 0, 0), Placed("a", "102", 0, 5000), Placed("c", "201", 40000, 0) }, new List<LoadUnitsUnit>());
            Check.Equal("the same on every refresh, whatever the reading order", "102 101 201", string.Join(" ", model.Rows.Select(r => r.Id).ToArray()));
            model.Frames = new List<HvacAiCadAddin.Review.FloorFrame> { new HvacAiCadAddin.Review.FloorFrame { Polygon = Box(-1000, -1000, 60000, 10000), Text = "T4" } };
            model.Sync(new List<LoadUnitsRow> { Placed("c", "201", 40000, 0), Placed("b", "101", 0, 0) }, new List<LoadUnitsUnit>());
            Check.Equal("a frame makes them one floor, numbered by its text", "4 4", string.Join(" ", model.Rows.Select(r => r.Floor.ToString()).ToArray()));
            // O5: only floor 2 selected: its ids name it (it used to show floor 1, its place in the selection).
            model.Frames = new List<HvacAiCadAddin.Review.FloorFrame>();
            model.Sync(new List<LoadUnitsRow> { Placed("c", "201", 40000, 0), Placed("d", "202", 44000, 0) }, new List<LoadUnitsUnit>());
            Check.Equal("floor 2 alone is still floor 2", "2 2", string.Join(" ", model.Rows.Select(r => r.Floor.ToString()).ToArray()));
            model.Sync(new List<LoadUnitsRow> { Placed("c", "R7", 40000, 0), Placed("b", "R3", 0, 0) }, new List<LoadUnitsUnit>());
            Check.Equal("legacy R ids: floors by place", "1 2", string.Join(" ", model.Rows.Select(r => r.Floor.ToString()).ToArray()));
        }

        private static void ModelRows()
        {
            LoadTable table = Table();
            LoadUnitsModel model = Sample(table, false);
            Check.Equal("rows are sorted by id", "R1 R2 R3 R4", string.Join(" ", model.Rows.Select(r => r.Id).ToArray()));
            LoadUnitsRow r1 = model.Find("R1");
            Check.Equal("R1 type", "office", r1.Type);
            Check.Near("R1 W/m2", 180, r1.WPerM2);
            Check.Near("R1 kW", 8.3358, r1.LoadKw);
            Check.Equal("R1 one unit", 1, r1.Choice.Units);
            Check.Equal("R1 model 80", 80, r1.Choice.Model.Index);
            Check.Equal("R1 units text", "9.0 kW", LoadUnitsModel.UnitsText(r1));
            LoadUnitsRow r2 = model.Find("R2");
            Check.Equal("R2 type", "lobby", r2.Type);
            Check.Near("R2 kW", 31.02, r2.LoadKw);
            Check.Equal("R2 two units", 2, r2.Choice.Units);
            Check.Equal("R2 model 140", 140, r2.Choice.Model.Index);
            Check.Equal("R2 units text", "2 x 16.0 kW", LoadUnitsModel.UnitsText(r2));
            Check.False("R2 is not undersized", r2.Choice.Undersized);
            LoadUnitsRow r3 = model.Find("R3");
            Check.Equal("WC type", "wc", r3.Type);
            Check.False("WC not cooled", r3.Cooled);
            Check.True("WC has no choice", r3.Choice == null);
            Check.Equal("WC units text", "-", LoadUnitsModel.UnitsText(r3));
            Check.Equal("the shaft type", "shaft", model.Find("R4").Type);
            Check.True("the shaft has no choice", model.Find("R4").Choice == null);
            Check.Near("total kW", 8.3358 + 31.02, model.TotalKw);
            Check.Equal("summary", "4 rooms, 39.4 kW, 0 units", model.Summary());
            Check.True("the table is a placeholder", model.Placeholder);
            Check.True("find by handle", model.Find("h2") == r2);
            Check.True("find is not case sensitive", model.Find("r2") == r2);
            Check.True("find nothing", model.Find("R9") == null && model.Find(null) == null);
            Check.True("types in table order", model.TypeKeys()[0] == "wc" && model.TypeKeys().Contains("meeting"));

            model = Sample(table, true);
            Check.Equal("units go to their rooms", "1 2 0 0", string.Join(" ", model.Rows.Select(r => r.Units.Count.ToString()).ToArray()));
            Check.Equal("summary with units", "4 rooms, 39.4 kW, 3 units", model.Summary());
            LoadUnitsModel orphan = Sample(table, false);
            orphan.Sync(orphan.Rows.ToList(), new List<LoadUnitsUnit> { Unit("zz", "R9", 40, 4.5, 1, 1) });
            Check.Equal("a unit of a room that is not reviewed is an orphan", 1, orphan.Orphans.Count);
            Check.Equal("and in no row", 0, orphan.UnitCount);
        }

        private static void Actions()
        {
            LoadTable table = Table();
            LoadUnitsModel model = Sample(table, true);
            Check.Equal("R1 matches", UnitAction.None, LoadUnitsModel.ActionFor(model.Find("R1")));
            Check.Equal("R2 matches", UnitAction.None, LoadUnitsModel.ActionFor(model.Find("R2")));
            Check.Equal("no unit wanted, none there", UnitAction.None, LoadUnitsModel.ActionFor(model.Find("R3")));

            LoadUnitsRow r1 = model.Find("R1");
            r1.Units[0].Index = 63;
            Check.Equal("another model: swap where they stand", UnitAction.Swap, LoadUnitsModel.ActionFor(r1));

            LoadUnitsRow r2 = model.Find("R2");
            r2.Units.RemoveAt(1);
            Check.Equal("another number, none moved: place them again", UnitAction.Replace, LoadUnitsModel.ActionFor(r2));
            r2.Units[0].X += 500;
            Check.Equal("another number, one moved: keep them", UnitAction.Keep, LoadUnitsModel.ActionFor(r2));
            r2.Units.Clear();
            Check.Equal("units wanted, none there: place", UnitAction.Replace, LoadUnitsModel.ActionFor(r2));

            LoadUnitsRow r3 = model.Find("R3");
            r3.Units.Add(Unit("h3", "R3", 40, 4.5, 1, 1));
            Check.Equal("no unit wanted, one there: erase", UnitAction.Erase, LoadUnitsModel.ActionFor(r3));
            r1.Skipped = true;
            model.Compute(r1);
            Check.True("skipped: no choice", r1.Choice == null);
            Check.Equal("skipped with a unit: erase", UnitAction.Erase, LoadUnitsModel.ActionFor(r1));
        }

        private static LoadUnitsEdit PlanOk(LoadUnitsModel model, LoadUnitsOp op)
        {
            string error;
            LoadUnitsEdit edit = model.Plan(op, out error);
            Check.True("planned " + op.Op + " " + op.Id + (error == null ? "" : " (" + error + ")"), edit != null);
            return edit;
        }

        private static void EditType()
        {
            LoadTable table = Table();
            LoadUnitsModel model = Sample(table, true);
            LoadUnitsEdit edit = PlanOk(model, new LoadUnitsOp { Op = "set_type", Id = "R1", Type = "meeting" });
            // 42.1 x 250 x 1.1 / 1000 = 11.5775 kW; 11.2 x 1.03 = 11.536 is short, 14 covers it (index 125).
            Check.Equal("type", "meeting", edit.Row.Type);
            Check.True("by the user", edit.Row.TypeByUser);
            Check.Near("new W/m2", 250, edit.Row.WPerM2);
            Check.Near("new kW", 11.5775, edit.Row.LoadKw);
            Check.Equal("new model", 125, edit.Row.Choice.Model.Index);
            Check.Equal("the model swaps the unit where it stands", UnitAction.Swap, LoadUnitsModel.ActionFor(edit.Row));
            Check.Equal("the model's own row is untouched", "office", model.Find("R1").Type);
            Check.Equal("the edit names the row", "R1", edit.RowId);
            Check.Equal("by handle", "h1", edit.RowKey);

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_type", Id = "R1", Type = "auto" });
            Check.Equal("auto: the type by the name", "office", edit.Row.Type);
            Check.False("auto: not by the user", edit.Row.TypeByUser);

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_type", Id = "R1", Type = "wc" });
            Check.False("a type that is not cooled", edit.Row.Cooled);
            Check.True("has no choice", edit.Row.Choice == null);
            Check.Equal("its unit is erased", UnitAction.Erase, LoadUnitsModel.ActionFor(edit.Row));

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_type", Id = "R3", Type = "office" });
            // 12 x 180 x 1.1 / 1000 = 2.376 kW: one 2.8 kW (index 25), the first row without a unit.
            Check.Near("WC made an office", 2.376, edit.Row.LoadKw);
            Check.Equal("model 25", 25, edit.Row.Choice.Model.Index);
            Check.Equal("units are placed", UnitAction.Replace, LoadUnitsModel.ActionFor(edit.Row));

            // A W/m2 the user typed stays when the type changes.
            LoadUnitsModel again = Sample(table, true);
            again.Find("R1").WOverride = 100;
            again.Compute(again.Find("R1"));
            edit = PlanOk(again, new LoadUnitsOp { Op = "set_type", Id = "R1", Type = "meeting" });
            Check.Near("the override outlives the type", 100, edit.Row.WPerM2);
        }

        private static void EditWm2()
        {
            LoadTable table = Table();
            LoadUnitsModel model = Sample(table, true);
            LoadUnitsEdit edit = PlanOk(model, new LoadUnitsOp { Op = "set_wm2", Id = "R1", Value = 200 });
            // 42.1 x 200 x 1.1 / 1000 = 9.262 kW; 9.0 x 1.03 = 9.27 still covers it: the same model, nothing to do.
            Check.Near("override", 200, edit.Row.WOverride.Value);
            Check.Near("kW", 9.262, edit.Row.LoadKw);
            Check.Equal("same model", 80, edit.Row.Choice.Model.Index);
            Check.Equal("nothing to do", UnitAction.None, LoadUnitsModel.ActionFor(edit.Row));

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_wm2", Id = "R1", Value = 300 });
            // 42.1 x 300 x 1.1 / 1000 = 13.893 kW: 14 (125) covers it with the tolerance.
            Check.Equal("a larger model", 125, edit.Row.Choice.Model.Index);
            Check.Equal("swap", UnitAction.Swap, LoadUnitsModel.ActionFor(edit.Row));

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_wm2", Id = "R1", Value = 500 });
            // 42.1 x 500 x 1.1 / 1000 = 23.155 kW: two units of 11.58 -> 14 kW each (125); the number changes.
            Check.Equal("two units", 2, edit.Row.Choice.Units);
            Check.Equal("not moved: place again", UnitAction.Replace, LoadUnitsModel.ActionFor(edit.Row));

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_wm2", Id = "R1" });
            Check.True("no value gives the table's again", !edit.Row.WOverride.HasValue);
            Check.Near("the table's W/m2", 180, edit.Row.WPerM2);

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_wm2", Id = "R1", Value = -1 });
            Check.True("a negative value gives the table's again", !edit.Row.WOverride.HasValue);

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_wm2", Id = "R1", Value = 0 });
            Check.Near("0 W/m2 is a value: 0 kW", 0, edit.Row.LoadKw);
            Check.True("no unit for 0 kW", edit.Row.Choice == null);
            Check.Equal("the unit is erased", UnitAction.Erase, LoadUnitsModel.ActionFor(edit.Row));

            // A unit the user moved: another number keeps them.
            model.Find("R2").Units[0].X += 800;
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_wm2", Id = "R2", Value = 60 });
            // 188 x 60 x 1.1 / 1000 = 12.408 kW: one 14 kW (125) instead of two: a moved unit exists, so they stay.
            Check.Equal("one unit wanted", 1, edit.Row.Choice.Units);
            Check.Equal("two there, one moved: keep", UnitAction.Keep, LoadUnitsModel.ActionFor(edit.Row));
        }

        // ---- unit families plan, step U1: room profiles from the room name, per-room family

        private static void RoomProfileNames()
        {
            LoadTable table = Table();
            Check.Equal("bedroom", RoomProfiles.Bedroom, RoomProfiles.OfName("Phòng ngủ 1", table));
            Check.Equal("master bedroom", RoomProfiles.Bedroom, RoomProfiles.OfName("MASTER BEDROOM", table));
            Check.Equal("hotel room is a bedroom", RoomProfiles.Bedroom, RoomProfiles.OfName("Studio", table));
            Check.Equal("living room", RoomProfiles.Living, RoomProfiles.OfName("Phòng khách", table));
            Check.Equal("living room (English)", RoomProfiles.Living, RoomProfiles.OfName("Living", table));
            Check.Equal("office", RoomProfiles.Office, RoomProfiles.OfName("VĂN PHÒNG", table));
            Check.Equal("meeting room", RoomProfiles.Meeting, RoomProfiles.OfName("Phòng họp", table));
            Check.Equal("meeting room (English)", RoomProfiles.Meeting, RoomProfiles.OfName("Meeting room 2", table));
            Check.Equal("corridor", RoomProfiles.Corridor, RoomProfiles.OfName("Hành lang", table));
            Check.Equal("lobby", RoomProfiles.Corridor, RoomProfiles.OfName("Sảnh", table));
            Check.Equal("kitchen is other", RoomProfiles.Other, RoomProfiles.OfName("Bếp", table));
            Check.Equal("empty is other", RoomProfiles.Other, RoomProfiles.OfName("", table));
            Check.Equal("null is other", RoomProfiles.Other, RoomProfiles.OfName(null, table));
            Check.Equal("no table is other", RoomProfiles.Other, RoomProfiles.OfName("Phòng ngủ", null));
            Check.Equal("OfType unknown", RoomProfiles.Other, RoomProfiles.OfType("gym"));
            foreach (string name in new[] { "WC", "WC 2", "Vệ sinh", "NHÀ VỆ SINH", "Toilet", "Bathroom", "VS", "VS1", "Ban công", "Lô gia", "Balcony", "wc-01" })
                Check.True("wet or balcony: " + name, RoomProfiles.IsWetOrBalcony(name, table));
            foreach (string name in new[] { "Phòng ngủ", "Văn phòng", "Sảnh", "Visa", "Ngung", "", null })
                Check.False("not wet or balcony: " + name, RoomProfiles.IsWetOrBalcony(name, table));
        }

        private static void RoomFamily()
        {
            LoadTable table = Table();
            LoadUnitsModel model = Sample(table, false);
            LoadUnitsRow r1 = model.Find("R1");
            Check.True("no room family: the project default", ReferenceEquals(model.FamilyOf(r1), UnitCatalog.Cassette));
            Check.Equal("cassette choice (8.34 kW)", "FCU-CAS-9.0 kW", r1.Choice.Model.BlockName);
            r1.Family = "FCU-DUCT";
            model.Compute(r1);
            Check.True("room family", ReferenceEquals(model.FamilyOf(r1), UnitCatalog.VrvDucted));
            Check.Equal("ducted choice (8.34 kW)", "FCU-9.0 kW", r1.Choice.Model.BlockName);
            r1.Family = "FCU-WALL";
            model.Compute(r1);
            Check.Equal("wall choice splits (8.34 kW over 7.1)", 2, r1.Choice.Units);
            r1.Family = "nope";
            model.Compute(r1);
            Check.True("unknown family is the project default", ReferenceEquals(model.FamilyOf(r1), UnitCatalog.Cassette));
            Check.Equal("back to the cassette", "FCU-CAS-9.0 kW", r1.Choice.Model.BlockName);
            model.Settings.Family = "FCU-DUCT";
            model.Compute(r1);
            Check.Equal("project default family changes the choice", "FCU-9.0 kW", r1.Choice.Model.BlockName);
            Check.True("a model of the room family by index", model.ModelOf(63, UnitCatalog.VrvWall).BlockName == "FCU - WALL - 7.1 kW");
        }

        private static void EditModel()
        {
            LoadTable table = Table();
            LoadUnitsModel model = Sample(table, true);
            // R1 8.3358 kW with a pinned 7.1 kW (63): 7.313 is short, two units (14.6) cover it.
            LoadUnitsEdit edit = PlanOk(model, new LoadUnitsOp { Op = "set_model", Id = "R1", Index = 63, Count = 0 });
            Check.Equal("pinned index", 63, edit.Row.PinIndex);
            Check.Equal("model 63", 63, edit.Row.Choice.Model.Index);
            Check.Equal("as many units as the model needs", 2, edit.Row.Choice.Units);
            Check.False("not undersized", edit.Row.Choice.Undersized);
            Check.True("pinned", edit.Row.Pinned);
            Check.Equal("the number changes: place again", UnitAction.Replace, LoadUnitsModel.ActionFor(edit.Row));

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_model", Id = "R1", Index = 63, Count = 1 });
            Check.Equal("one pinned unit", 1, edit.Row.Choice.Units);
            Check.True("undersized: 7.1 x 1.03 < 8.3358", edit.Row.Choice.Undersized);
            Check.Equal("swap", UnitAction.Swap, LoadUnitsModel.ActionFor(edit.Row));
            Check.Contains("and says so", model.FlagTextOf(edit.Row), LoadUnitsModel.FlagUndersized);

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_model", Id = "R1", Index = 0, Count = 3 });
            Check.Equal("only the number pinned: three units", 3, edit.Row.Choice.Units);
            Check.Equal("the model chosen for 2.78 kW each: 2.8 (25)", 25, edit.Row.Choice.Model.Index);
            Check.True("pinned by the number", edit.Row.Pinned);

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_model", Id = "R1", Index = 140, Count = 0 });
            Check.Equal("a larger pinned model, one unit", 1, edit.Row.Choice.Units);
            Check.Equal("model 140", 140, edit.Row.Choice.Model.Index);
            Check.False("not undersized", edit.Row.Choice.Undersized);

            LoadUnitsRow pinned = model.Find("R1").CloneValues();
            pinned.PinIndex = 63;
            pinned.PinCount = 1;
            model.Compute(pinned);
            Check.True("pinned row computed", pinned.Choice != null && pinned.Choice.Model.Index == 63);
            // The pin survives an edit of another value.
            LoadUnitsModel again = Sample(table, true);
            again.Find("R1").PinIndex = 63;
            again.Find("R1").PinCount = 1;
            again.Compute(again.Find("R1"));
            edit = PlanOk(again, new LoadUnitsOp { Op = "set_wm2", Id = "R1", Value = 200 });
            Check.Equal("pin kept: model", 63, edit.Row.Choice.Model.Index);
            Check.Equal("pin kept: number", 1, edit.Row.Choice.Units);

            edit = PlanOk(again, new LoadUnitsOp { Op = "auto_model", Id = "R1" });
            Check.True("auto model clears the pin", !edit.Row.Pinned);
            Check.Equal("the program's choice again", 80, edit.Row.Choice.Model.Index);
        }

        private static void EditOthers()
        {
            LoadTable table = Table();
            LoadUnitsModel model = Sample(table, true);
            LoadUnitsEdit edit = PlanOk(model, new LoadUnitsOp { Op = "skip", Id = "R1" });
            Check.True("skipped", edit.Row.Skipped);
            Check.True("no choice", edit.Row.Choice == null);
            Check.Equal("its unit is erased", UnitAction.Erase, LoadUnitsModel.ActionFor(edit.Row));
            Check.Near("a skipped room is not in the total", 31.02, SkippedTotal(model, edit.Row));
            model.Find("R1").Skipped = true;
            model.Compute(model.Find("R1"));
            edit = PlanOk(model, new LoadUnitsOp { Op = "skip", Id = "R1" });
            Check.False("skip again includes the room", edit.Row.Skipped);
            Check.Equal("with its model", 80, edit.Row.Choice.Model.Index);
            Check.Near("skipped rooms do not count", 31.02, model.TotalKw);
            Check.Equal("summary says so", "4 rooms (1 skipped), 31.0 kW, 3 units", model.Summary());
            model.Find("R1").Skipped = false;
            model.Compute(model.Find("R1"));

            edit = PlanOk(model, new LoadUnitsOp { Op = "reset_units", Id = "R2" });
            Check.Equal("reset", LoadUnitsEditKind.ResetUnits, edit.Kind);
            Check.Equal("reset names the row", "h2", edit.RowKey);

            edit = PlanOk(model, new LoadUnitsOp { Op = "move_unit", Id = "R2", Index = 2, X = 5, Y = 6 });
            Check.Equal("move", LoadUnitsEditKind.MoveUnit, edit.Kind);
            Check.Equal("unit number", 2, edit.Unit);
            Check.Near("x", 5, edit.X);
            Check.Near("y", 6, edit.Y);

            edit = PlanOk(model, new LoadUnitsOp { Op = "set_safety", Value = 1.3 });
            Check.Equal("safety", LoadUnitsEditKind.Safety, edit.Kind);
            Check.Near("factor", 1.3, edit.Safety);
            // 42.1 x 180 x 1.3 / 1000 = 9.8514: 11.2 (100) now; 188 x 150 x 1.3 / 1000 = 36.66 -> 3 units of 12.22 -> 14 (125).
            List<KeyValuePair<LoadUnitsRow, UnitAction>> actions = model.SafetyActions(1.3);
            Check.Equal("an action per row", 4, actions.Count);
            Check.Near("the model's factor is kept", 1.1, model.Safety);
            Check.Equal("R1 now 11.2 kW", 100, actions[0].Key.Choice.Model.Index);
            Check.Equal("R1 swapped", UnitAction.Swap, actions[0].Value);
            Check.Equal("R2 now three units", 3, actions[1].Key.Choice.Units);
            Check.Equal("R2 placed again", UnitAction.Replace, actions[1].Value);
            Check.Equal("R3 nothing", UnitAction.None, actions[2].Value);
            Check.Near("the factor is in the new kW", 9.8514, actions[0].Key.LoadKw);
        }

        private static double SkippedTotal(LoadUnitsModel model, LoadUnitsRow skipped)
        {
            double total = 0;
            foreach (LoadUnitsRow row in model.Rows)
            {
                if (!string.Equals(row.Key, skipped.Key, StringComparison.Ordinal) && !row.Skipped)
                    total += row.LoadKw;
            }

            return total;
        }

        private static void EditRefused()
        {
            LoadTable table = Table();
            LoadUnitsModel model = Sample(table, true);
            string error;
            Check.True("no op", model.Plan(null, out error) == null && error != null);
            Check.True("an op without a name", model.Plan(new LoadUnitsOp(), out error) == null);
            Check.True("an unknown op", model.Plan(new LoadUnitsOp { Op = "explode", Id = "R1" }, out error) == null);
            Check.Contains("says unknown", error, "unknown operation");
            Check.True("no such row", model.Plan(new LoadUnitsOp { Op = "skip", Id = "R9" }, out error) == null);
            Check.Contains("names the row", error, "R9");
            Check.True("an unknown type", model.Plan(new LoadUnitsOp { Op = "set_type", Id = "R1", Type = "spaceship" }, out error) == null);
            Check.Contains("names the type", error, "spaceship");
            Check.True("W/m2 above 5000", model.Plan(new LoadUnitsOp { Op = "set_wm2", Id = "R1", Value = 5001 }, out error) == null);
            Check.True("W/m2 on a room that is not cooled", model.Plan(new LoadUnitsOp { Op = "set_wm2", Id = "R3", Value = 100 }, out error) == null);
            Check.Contains("asks to change the type", error, "change the type first");
            Check.True("W/m2 NaN", model.Plan(new LoadUnitsOp { Op = "set_wm2", Id = "R1", Value = double.NaN }, out error) == null);
            Check.True("a model that does not exist", model.Plan(new LoadUnitsOp { Op = "set_model", Id = "R1", Index = 7 }, out error) == null);
            Check.True("a negative number of units", model.Plan(new LoadUnitsOp { Op = "set_model", Id = "R1", Index = 63, Count = -1 }, out error) == null);
            Check.True("51 units", model.Plan(new LoadUnitsOp { Op = "set_model", Id = "R1", Index = 63, Count = 51 }, out error) == null);
            Check.True("a model for a room with no load", model.Plan(new LoadUnitsOp { Op = "set_model", Id = "R3", Index = 63, Count = 1 }, out error) == null);
            Check.True("move a unit that does not exist", model.Plan(new LoadUnitsOp { Op = "move_unit", Id = "R1", Index = 2 }, out error) == null);
            Check.True("safety 0.4", model.Plan(new LoadUnitsOp { Op = "set_safety", Value = 0.4 }, out error) == null);
            Check.True("safety 3.1", model.Plan(new LoadUnitsOp { Op = "set_safety", Value = 3.1 }, out error) == null);
            Check.True("safety without a value", model.Plan(new LoadUnitsOp { Op = "set_safety" }, out error) == null);
            Check.Equal("nothing changed", "office", model.Find("R1").Type);
        }

        private static void Warnings()
        {
            LoadTable table = Table();
            LoadUnitsModel model = Sample(table, true);
            Check.Equal("a row that matches has no warning", "", model.FlagTextOf(model.Find("R1")));
            Check.Equal("nor a WC", "", model.FlagTextOf(model.Find("R3")));
            LoadUnitsRow r1 = model.Find("R1");
            r1.Units[0].Index = 63;
            Check.Equal("units differ", LoadUnitsModel.FlagUnitsDiffer, model.FlagTextOf(r1));
            r1.Skipped = true;
            model.Compute(r1);
            Check.Equal("skipped, with a unit still there", LoadUnitsModel.FlagSkipped + "; " + LoadUnitsModel.FlagUnitsDiffer, model.FlagTextOf(r1));
            r1.Units.Clear();
            Check.Equal("skipped", LoadUnitsModel.FlagSkipped, model.FlagTextOf(r1));

            // A cooled room with no load: no unit.
            LoadUnitsRow empty = Row(table, "h9", "R9", "Văn phòng", 0);
            LoadUnitsModel one = new LoadUnitsModel { Table = table, Safety = 1.1 };
            one.Sync(new List<LoadUnitsRow> { empty }, new List<LoadUnitsUnit>());
            Check.Equal("cooled, no load", LoadUnitsModel.FlagNoUnits, one.FlagTextOf(one.Find("R9")));

            // Undersized: 5 W x 1000 m2 = far above 6 x 16 kW.
            LoadUnitsRow huge = Row(table, "h8", "R8", "Hội trường", 1000);
            LoadUnitsModel big = new LoadUnitsModel { Table = table, Safety = 1.1 };
            big.Sync(new List<LoadUnitsRow> { huge }, new List<LoadUnitsUnit>());
            Check.True("the biggest hall is undersized with six units", big.Find("R8").Choice.Undersized);
            Check.Equal("six units", 6, big.Find("R8").Choice.Units);
            Check.Contains("and it is flagged", big.FlagTextOf(big.Find("R8")), LoadUnitsModel.FlagUndersized);
            Check.True("the flags are Vietnamese", LoadUnitsModel.FlagUndersized.Contains("dàn") && LoadUnitsModel.FlagSkipped.Contains("bỏ qua"));
        }

        private static void MovedUnits()
        {
            LoadUnitsUnit unit = Unit("h1", "R1", 80, 9, 1, 1, 100, 100);
            Check.False("not moved", unit.Moved);
            unit.X += 0.5;
            Check.False("half a millimetre is not a move", unit.Moved);
            unit.X += 1;
            Check.True("1.5 mm is", unit.Moved);
            unit.X = 100;
            unit.Rotation = 0.01;
            Check.True("a turn of 0.01 rad is", unit.Moved);
            unit.Rotation = 2 * Math.PI + 1e-6;
            Check.False("a full turn is not (angles wrap)", unit.Moved);
            LoadTable table = Table();
            LoadUnitsModel model = Sample(table, true);
            Check.Equal("none moved", 0, model.MovedCount);
            model.Find("R2").Units[1].Y += 1000;
            Check.Equal("one moved", 1, model.MovedCount);
            Check.Equal("the row counts it", 1, model.Find("R2").MovedUnits);
            Check.Contains("the line for the window", model.MovedText(), "moved by hand: 1");
        }

        // Plan P1 of docs/AI_EDIT_FLEX_PLAN.md: the model as the kW of the row's family (set_model "model"), pins of the local families (index 0
        // in the catalog: pin key 1000 + 10 x kW), the unit to wall offset (set_offset, kept as a tenth tag value) and move_unit without a point.
        private static void AiEdits()
        {
            LoadTable table = Table();
            LoadUnitsModel model = Sample(table, false);
            string error;
            // R1 8.3358 kW, cassette: model 7.1 by kW = the pin of index 63; two units cover it, as by the index
            LoadUnitsEdit edit = PlanOk(model, new LoadUnitsOp { Op = "set_model", Id = "R1", Model = 7.1 });
            Check.Equal("7.1 kW is index 63", 63, edit.Row.PinIndex);
            Check.Equal("two units", 2, edit.Row.Choice.Units);
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_model", Id = "R1", Model = 5.6, Count = 1 });
            Check.Equal("one 5.6 kW", "FCU-CAS-5.6 kW", edit.Row.Choice.Model.BlockName);
            Check.True("smaller than the load: still chosen, undersized", edit.Row.Choice.Undersized);
            Check.Contains("and flagged", model.FlagTextOf(edit.Row), LoadUnitsModel.FlagUndersized);
            Check.True("7.5 kW is no cassette model", model.Plan(new LoadUnitsOp { Op = "set_model", Id = "R1", Model = 7.5 }, out error) == null);
            Check.Contains("the refusal lists the kW values", error, "2.8, 3.6, 4.5, 5.6, 7.1, 9.0, 11.2, 14.0, 16.0 kW");
            Check.Equal("model 0: the program chooses", 0, PlanOk(model, new LoadUnitsOp { Op = "set_model", Id = "R1", Model = 0, Count = 2 }).Row.PinIndex);

            // a local family (every model has index 0 in the catalog): its models are pinned by 1000 + 10 x kW
            Check.Equal("pin key of IU-CAS 7.1 kW", 1071, UnitCatalog.PinKeyOf(UnitCatalog.ModelOfKw(UnitCatalog.LocalCassette, 7.1)));
            Check.Equal("pin key of a Daikin model is its index", 63, UnitCatalog.PinKeyOf(UnitCatalog.ModelOfKw(UnitCatalog.Cassette, 7.1)));
            Check.Equal("IDU 100000 BTUH is 29.3 kW", "IDU-100000 BTUH", UnitCatalog.ModelOfKw(UnitCatalog.Packaged, 29.3).BlockName);
            Check.True("no IU-CAS 8 kW", UnitCatalog.ModelOfKw(UnitCatalog.LocalCassette, 8) == null);
            LoadUnitsRow r1 = model.Find("R1");
            r1.Family = "IU-CAS";
            model.Compute(r1);
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_model", Id = "R1", Model = 5.0 });
            Check.Equal("local pin", 1050, edit.Row.PinIndex);
            Check.Equal("the pinned local model", "IU-CAS 5.0 kW", edit.Row.Choice.Model.BlockName);
            Check.Equal("as many as it needs (8.3358 kW over 5.0)", 2, edit.Row.Choice.Units);
            Check.True("the pin key reads back", model.ModelOf(1050, UnitCatalog.LocalCassette).Kw == 5.0);
            Check.True("an index pin of another family is refused", model.Plan(new LoadUnitsOp { Op = "set_model", Id = "R1", Index = 63 }, out error) == null);

            // set_offset: ducted / packaged rows only, 0-5000 mm, negative = the profile's; the units are placed again
            Check.True("offset of a cassette-like family is refused", model.Plan(new LoadUnitsOp { Op = "set_offset", Id = "R1", Value = 800 }, out error) == null);
            Check.Contains("says why", error, "ducted and packaged");
            r1.Family = "FCU-DUCT";
            model.Compute(r1);
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_offset", Id = "R1", Value = 800 });
            Check.Near("offset set", 800, edit.Row.OffsetMm.Value);
            Check.True("a placement edit", edit.Kind == LoadUnitsEditKind.Placement);
            Check.False("negative: the profile's", PlanOk(model, new LoadUnitsOp { Op = "set_offset", Id = "R1", Value = -1 }).Row.OffsetMm.HasValue);
            Check.True("above 5000 mm is refused", model.Plan(new LoadUnitsOp { Op = "set_offset", Id = "R1", Value = 5001 }, out error) == null);

            // plan P3: set_reach, ducted / packaged rows only, 300-30000 mm, 0 or none = the profile's; the assemblies are drawn again where the units stand
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_reach", Id = "R1", Value = 4500 });
            Check.Near("reach set", 4500, edit.Row.ReachMm);
            Check.True("an assembly edit (drawn again where the units stand)", edit.Kind == LoadUnitsEditKind.Assembly);
            Check.Near("0: the profile's", 0, PlanOk(model, new LoadUnitsOp { Op = "set_reach", Id = "R1", Value = 0 }).Row.ReachMm);
            Check.Near("none: the profile's", 0, PlanOk(model, new LoadUnitsOp { Op = "set_reach", Id = "R1" }).Row.ReachMm);
            foreach (double bad in new[] { 299, 30001, -1, double.NaN })
                Check.True("reach " + bad.ToString(CultureInfo.InvariantCulture) + " is refused", model.Plan(new LoadUnitsOp { Op = "set_reach", Id = "R1", Value = bad }, out error) == null);
            Check.Contains("the refusal gives the range", error, "300 to 30000 mm");
            Check.Near("a copy keeps the reach", 4500, edit.Row.CloneValues().ReachMm);

            // plan S4: set_wall / set_gap_along / set_gap_across / set_rows, any family; null or negative clears; ranges as the dialog
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_wall", Id = "R1", Value = 1500 });
            Check.Near("S4 wall set", 1500, edit.Row.WallMm.Value);
            Check.True("S4 a placement edit", edit.Kind == LoadUnitsEditKind.Placement);
            Check.Near("S4 wall 0 is a value", 0, PlanOk(model, new LoadUnitsOp { Op = "set_wall", Id = "R1", Value = 0 }).Row.WallMm.Value);
            Check.False("S4 wall none clears", PlanOk(model, new LoadUnitsOp { Op = "set_wall", Id = "R1" }).Row.WallMm.HasValue);
            Check.False("S4 wall negative clears", PlanOk(model, new LoadUnitsOp { Op = "set_wall", Id = "R1", Value = -1 }).Row.WallMm.HasValue);
            Check.True("S4 wall above 5000 refused", model.Plan(new LoadUnitsOp { Op = "set_wall", Id = "R1", Value = 5001 }, out error) == null);
            Check.Near("S4 gap along set", 600, PlanOk(model, new LoadUnitsOp { Op = "set_gap_along", Id = "R1", Value = 600 }).Row.GapAlongMm.Value);
            Check.Near("S4 gap across 0", 0, PlanOk(model, new LoadUnitsOp { Op = "set_gap_across", Id = "R1", Value = 0 }).Row.GapAcrossMm.Value);
            Check.Near("S4 gap in (0,300) accepted", 200, PlanOk(model, new LoadUnitsOp { Op = "set_gap_along", Id = "R1", Value = 200 }).Row.GapAlongMm.Value);
            Check.False("S4 gap none clears", PlanOk(model, new LoadUnitsOp { Op = "set_gap_across", Id = "R1" }).Row.GapAcrossMm.HasValue);
            Check.True("S4 gap above 10000 refused", model.Plan(new LoadUnitsOp { Op = "set_gap_along", Id = "R1", Value = 10001 }, out error) == null);
            Check.True("S4 gap NaN refused", model.Plan(new LoadUnitsOp { Op = "set_gap_across", Id = "R1", Value = double.NaN }, out error) == null);
            Check.True("S4 rows set", PlanOk(model, new LoadUnitsOp { Op = "set_rows", Id = "R1", Value = 3 }).Row.Rows == 3);
            Check.True("S4 rows 0 is a value", PlanOk(model, new LoadUnitsOp { Op = "set_rows", Id = "R1", Value = 0 }).Row.Rows == 0);
            Check.False("S4 rows none clears", PlanOk(model, new LoadUnitsOp { Op = "set_rows", Id = "R1" }).Row.Rows.HasValue);
            Check.True("S4 rows 11 refused", model.Plan(new LoadUnitsOp { Op = "set_rows", Id = "R1", Value = 11 }, out error) == null);
            Check.True("S4 rows 2.5 refused", model.Plan(new LoadUnitsOp { Op = "set_rows", Id = "R1", Value = 2.5 }, out error) == null);
            LoadUnitsRow spaced = PlanOk(model, new LoadUnitsOp { Op = "set_wall", Id = "R1", Value = 900 }).Row;
            spaced.GapAlongMm = 450;
            spaced.Rows = 2;
            LoadUnitsRow spacedCopy = spaced.CloneValues();
            Check.True("S4 a copy keeps the spacing", spacedCopy.WallMm == 900 && spacedCopy.GapAlongMm == 450 && spacedCopy.Rows == 2 && !spacedCopy.GapAcrossMm.HasValue);
            LoadUnitsRow reread = new LoadUnitsRow();
            double safetyBack;
            object[] tag = LoadUnitsTags.RoomValues(spaced, 1.1);
            object[] withApp = new object[tag.Length + 1];
            withApp[0] = LoadUnitsTags.RoomDraftApp;
            Array.Copy(tag, 0, withApp, 1, tag.Length);
            Check.True("S4 tag round trip", LoadUnitsTags.ReadRoom(withApp, reread, out safetyBack) && reread.WallMm == 900 && reread.GapAlongMm == 450
                && !reread.GapAcrossMm.HasValue && reread.Rows == 2);
            Check.True("S4 a script reads set_rows", LoadUnitsScript.Parse("{\"ops\":[{\"op\":\"set_rows\",\"id\":\"R1\",\"value\":2}]}").Ops[0].Value.Value == 2);
            Check.True("S4 a script reads a cleared wall", !LoadUnitsScript.Parse("{\"ops\":[{\"op\":\"set_wall\",\"id\":\"R1\",\"value\":null}]}").Ops[0].Value.HasValue);

            // plan F2 (docs/UNIT_FACING_PLAN.md): set_facing same / face / back, empty or none clears, other text refused with the list
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_facing", Id = "R1", Facing = "face" });
            Check.Equal("F2 facing set", "face", edit.Row.RowFacing);
            Check.True("F2 a placement edit", edit.Kind == LoadUnitsEditKind.Placement);
            Check.Equal("F2 facing any case", "back", PlanOk(model, new LoadUnitsOp { Op = "set_facing", Id = "R1", Facing = " Back " }).Row.RowFacing);
            Check.Equal("F2 same is a value", "same", PlanOk(model, new LoadUnitsOp { Op = "set_facing", Id = "R1", Facing = "same" }).Row.RowFacing);
            Check.True("F2 none clears", PlanOk(model, new LoadUnitsOp { Op = "set_facing", Id = "R1" }).Row.RowFacing == null);
            Check.True("F2 empty clears", PlanOk(model, new LoadUnitsOp { Op = "set_facing", Id = "R1", Facing = "" }).Row.RowFacing == null);
            Check.True("F2 sideways refused", model.Plan(new LoadUnitsOp { Op = "set_facing", Id = "R1", Facing = "sideways" }, out error) == null);
            Check.Contains("F2 the refusal lists the values", error, "same, face or back");
            Check.True("F2 a script reads set_facing", LoadUnitsScript.Parse("{\"ops\":[{\"op\":\"set_facing\",\"id\":\"R1\",\"facing\":\"back\"}]}").Ops[0].Facing == "back");
            LoadUnitsRow faced = PlanOk(model, new LoadUnitsOp { Op = "set_facing", Id = "R1", Facing = "back" }).Row;
            Check.Equal("F2 a copy keeps the facing", "back", faced.CloneValues().RowFacing);
            Check.True("F2 facing alone counts as spacing", faced.HasSpacing);
            // tag round trip: index 15 (16 with the app name), alone and with the S4 values; a 15-value tag (S4) still reads, facing not set
            foreach (LoadUnitsRow source in new[] { faced, spacedCopy })
            {
                if (source == spacedCopy)
                    source.RowFacing = "face";
                object[] facedTag = LoadUnitsTags.RoomValues(source, 1.1);
                Check.Equal("F2 tag has 16 values", 16, facedTag.Length);
                Check.True("F2 facing stored as an integer", facedTag[15] is int);
                object[] facedApp = new object[facedTag.Length + 1];
                facedApp[0] = LoadUnitsTags.RoomDraftApp;
                Array.Copy(facedTag, 0, facedApp, 1, facedTag.Length);
                LoadUnitsRow facedBack = new LoadUnitsRow();
                Check.True("F2 tag round trip " + source.RowFacing, LoadUnitsTags.ReadRoom(facedApp, facedBack, out safetyBack) && facedBack.RowFacing == source.RowFacing
                    && facedBack.WallMm == source.WallMm && facedBack.GapAlongMm == source.GapAlongMm && facedBack.Rows == source.Rows);
            }

            Check.Equal("F2 tag codes", 0, (int)LoadUnitsTags.RoomValues(PlanOk(model, new LoadUnitsOp { Op = "set_facing", Id = "R1", Facing = "same" }).Row, 1.1)[15]);
            Check.Equal("F2 back is 2", 2, (int)LoadUnitsTags.RoomValues(faced, 1.1)[15]);
            LoadUnitsRow oldRead = new LoadUnitsRow { RowFacing = "face" };
            Check.True("F2 an S4 tag (15 values) still reads, facing not set", LoadUnitsTags.ReadRoom(withApp, oldRead, out safetyBack) && oldRead.RowFacing == null
                && oldRead.WallMm == 900 && oldRead.Rows == 2);
            Check.True("F2 a row without facing keeps 15 values", LoadUnitsTags.RoomValues(spaced, 1.1).Length == 15);

            // B2 (docs/UNIT_BACKGAP_PLAN.md 3.4): set_gap_back as the other gaps; tag index 16 (17 with the app name), the facing at 15 then always written
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_gap_back", Id = "R1", Value = 1200 });
            Check.Near("B2 gap back set", 1200, edit.Row.GapBackMm.Value);
            Check.True("B2 a placement edit", edit.Kind == LoadUnitsEditKind.Placement);
            Check.Near("B2 a copy keeps the back gap", 1200, edit.Row.CloneValues().GapBackMm.Value);
            Check.Near("B2 gap back 0 is a value", 0, PlanOk(model, new LoadUnitsOp { Op = "set_gap_back", Id = "R1", Value = 0 }).Row.GapBackMm.Value);
            Check.Near("B2 gap back in (0,300) accepted", 200, PlanOk(model, new LoadUnitsOp { Op = "set_gap_back", Id = "R1", Value = 200 }).Row.GapBackMm.Value);
            Check.False("B2 gap back none clears", PlanOk(model, new LoadUnitsOp { Op = "set_gap_back", Id = "R1" }).Row.GapBackMm.HasValue);
            Check.False("B2 gap back negative clears", PlanOk(model, new LoadUnitsOp { Op = "set_gap_back", Id = "R1", Value = -1 }).Row.GapBackMm.HasValue);
            Check.True("B2 gap back above 10000 refused", model.Plan(new LoadUnitsOp { Op = "set_gap_back", Id = "R1", Value = 10001 }, out error) == null);
            Check.Contains("B2 the refusal gives the range", error, "300 to 10000 mm");
            Check.True("B2 gap back NaN refused", model.Plan(new LoadUnitsOp { Op = "set_gap_back", Id = "R1", Value = double.NaN }, out error) == null);
            Check.True("B2 a script reads set_gap_back", LoadUnitsScript.Parse("{\"ops\":[{\"op\":\"set_gap_back\",\"id\":\"R1\",\"value\":900}]}").Ops[0].Value.Value == 900);
            Check.True("B2 back gap alone counts as spacing", new LoadUnitsRow { GapBackMm = 900 }.HasSpacing);

            LoadUnitsRow backOnly = new LoadUnitsRow { Type = "office", GapBackMm = 1500 };
            LoadUnitsRow backAll = new LoadUnitsRow
            {
                Type = "office", WOverride = 210, TypeByUser = true, PinIndex = 63, PinCount = 2, Family = "FCU-DUCT", Variant = "2", FlexMm = 1500,
                OffsetMm = 700, ReachMm = 4000, WallMm = 800, GapAlongMm = 600, GapAcrossMm = 2500, Rows = 3, RowFacing = "back", GapBackMm = 1800
            };
            LoadUnitsRow backNone = new LoadUnitsRow { Type = "office" };
            foreach (LoadUnitsRow source in new[] { backOnly, backAll, backNone })
            {
                object[] backTag = LoadUnitsTags.RoomValues(source, 1.2);
                Check.Equal("B2 tag length", source.GapBackMm.HasValue ? 17 : 6, backTag.Length);
                if (source.GapBackMm.HasValue)
                {
                    Check.True("B2 facing stored as an integer", backTag[15] is int);
                    Check.True("B2 back gap stored as a double", backTag[16] is double);
                }
                object[] backApp = new object[backTag.Length + 1];
                backApp[0] = LoadUnitsTags.RoomDraftApp;
                Array.Copy(backTag, 0, backApp, 1, backTag.Length);
                LoadUnitsRow backRead = new LoadUnitsRow { GapBackMm = 42, RowFacing = "face" };
                Check.True("B2 tag round trip " + backTag.Length, LoadUnitsTags.ReadRoom(backApp, backRead, out safetyBack)
                    && Math.Abs(safetyBack - 1.2) < 1e-9 && backRead.GapBackMm == source.GapBackMm && backRead.RowFacing == source.RowFacing
                    && backRead.WallMm == source.WallMm && backRead.GapAlongMm == source.GapAlongMm && backRead.GapAcrossMm == source.GapAcrossMm
                    && backRead.Rows == source.Rows && backRead.OffsetMm == source.OffsetMm && backRead.ReachMm == source.ReachMm
                    && backRead.FlexMm == source.FlexMm && backRead.Family == source.Family && backRead.Variant == source.Variant
                    && backRead.WOverride == source.WOverride && backRead.PinIndex == source.PinIndex && backRead.PinCount == source.PinCount
                    && backRead.TypeByUser == source.TypeByUser);
            }

            Check.Equal("B2 back gap without a facing writes facing -1 (not set)", -1, (int)LoadUnitsTags.RoomValues(backOnly, 1.1)[15]);
            LoadUnitsRow olderRead = new LoadUnitsRow { GapBackMm = 900 };
            Check.True("B2 an S4 tag (15 values) still reads, back gap not set", LoadUnitsTags.ReadRoom(withApp, olderRead, out safetyBack) && !olderRead.GapBackMm.HasValue);
            object[] facedOnly = LoadUnitsTags.RoomValues(faced, 1.1);
            Check.Equal("B2 a facing row without back gap keeps 16 values", 16, facedOnly.Length);
            object[] facedOnlyApp = new object[facedOnly.Length + 1];
            facedOnlyApp[0] = LoadUnitsTags.RoomDraftApp;
            Array.Copy(facedOnly, 0, facedOnlyApp, 1, facedOnly.Length);
            olderRead = new LoadUnitsRow { GapBackMm = 900 };
            Check.True("B2 an F2 tag (16 values) still reads, back gap not set", LoadUnitsTags.ReadRoom(facedOnlyApp, olderRead, out safetyBack)
                && !olderRead.GapBackMm.HasValue && olderRead.RowFacing == "back");

            // part C (3.3): the row's total unit kW, model kW x number of units; none without a choice
            Check.True("B2 no choice: no total kW", !new LoadUnitsRow().UnitKwTotal.HasValue);
            LoadUnitsRow kwRow = new LoadUnitsRow { Choice = new UnitChoice { Units = 3, Model = new UnitModel { Kw = 5.6 } } };
            Check.Near("B2 total kW 3 x 5.6", 16.8, kwRow.UnitKwTotal.Value);

            // plan P3: move_unit with keep_diffusers (ducted / packaged rows only), read from a review script too
            r1.Units.Add(new LoadUnitsUnit { Number = 1, Of = 1 });
            edit = PlanOk(model, new LoadUnitsOp { Op = "move_unit", Id = "R1", Index = 1, X = 100, Y = 200, KeepDiffusers = true });
            Check.True("move_unit keeps the diffusers", edit.Kind == LoadUnitsEditKind.MoveUnit && edit.KeepDiffusers && edit.X == 100);
            Check.False("move_unit default: the whole group", PlanOk(model, new LoadUnitsOp { Op = "move_unit", Id = "R1", Index = 1, X = 1, Y = 2 }).KeepDiffusers);
            Check.True("the script reads keep_diffusers", LoadUnitsScript.Parse(
                "{\"ops\":[{\"op\":\"move_unit\",\"id\":\"R1\",\"index\":1,\"x\":1,\"y\":2,\"keep_diffusers\":true}]}").Ops[0].KeepDiffusers);
            r1.Family = "FCU-CAS";
            model.Compute(r1);
            Check.True("keep_diffusers of a cassette row is refused", model.Plan(new LoadUnitsOp { Op = "move_unit", Id = "R1", Index = 1, X = 1, Y = 2, KeepDiffusers = true }, out error) == null);
            Check.Contains("says why", error, "ducted and packaged");
            r1.Family = "FCU-DUCT";
            model.Compute(r1);
            r1.Units.Clear();

            // plan P2: reconnect_flex and move_part (ducted / packaged rows with a draft unit)
            Check.True("reconnect without a draft unit is refused", model.Plan(new LoadUnitsOp { Op = "reconnect_flex", Id = "R1" }, out error) == null);
            r1.Units.Add(new LoadUnitsUnit { Number = 1, Of = 1 });
            Check.True("reconnect_flex plans", PlanOk(model, new LoadUnitsOp { Op = "reconnect_flex", Id = "R1" }).Kind == LoadUnitsEditKind.Reconnect);
            edit = PlanOk(model, new LoadUnitsOp { Op = "move_part", Id = "R1", Part = " p4 ", X = 5000, Y = 3000 });
            Check.True("move_part plans", edit.Kind == LoadUnitsEditKind.MovePart && edit.Part == "p4" && edit.Unit == 1 && edit.X == 5000 && edit.Y == 3000);
            Check.True("move_part needs a part", model.Plan(new LoadUnitsOp { Op = "move_part", Id = "R1", X = 1, Y = 1 }, out error) == null);
            Check.True("move_part of unit 2 is refused", model.Plan(new LoadUnitsOp { Op = "move_part", Id = "R1", Index = 2, Part = "p4", X = 1, Y = 1 }, out error) == null);
            Check.True("move_part needs a point", model.Plan(new LoadUnitsOp { Op = "move_part", Id = "R1", Part = "p4", X = double.NaN, Y = 1 }, out error) == null);
            r1.Family = "FCU-CAS";
            model.Compute(r1);
            Check.True("reconnect of a cassette row is refused", model.Plan(new LoadUnitsOp { Op = "reconnect_flex", Id = "R1" }, out error) == null);
            Check.True("reach of a cassette row is refused", model.Plan(new LoadUnitsOp { Op = "set_reach", Id = "R1", Value = 4000 }, out error) == null);
            Check.True("move_part of a cassette row is refused", model.Plan(new LoadUnitsOp { Op = "move_part", Id = "R1", Part = "p4", X = 1, Y = 1 }, out error) == null);
            r1.Units.Clear();
            r1.Family = "FCU-DUCT";
            model.Compute(r1);

            // the tag keeps the offset as a tenth value; without it the nine / six values are unchanged
            LoadUnitsRow row = new LoadUnitsRow { Type = "bedroom", Family = "FCU-DUCT", OffsetMm = 650 };
            object[] values = LoadUnitsTags.RoomValues(row, 1.1);
            Check.Equal("ten values with an offset", 10, values.Length);
            List<object> list = new List<object> { LoadUnitsTags.RoomDraftApp };
            list.AddRange(values);
            LoadUnitsRow back = new LoadUnitsRow();
            double safety;
            Check.True("read", LoadUnitsTags.ReadRoom(list, back, out safety));
            Check.Near("offset back", 650, back.OffsetMm.Value);
            Check.Equal("family back", "FCU-DUCT", back.Family);
            Check.Equal("zero offset kept", 10, LoadUnitsTags.RoomValues(new LoadUnitsRow { Type = "office", OffsetMm = 0 }, 1.1).Length);
            list = new List<object> { LoadUnitsTags.RoomDraftApp };
            list.AddRange(LoadUnitsTags.RoomValues(new LoadUnitsRow { Type = "office", Family = "FCU-DUCT" }, 1.1));
            back = new LoadUnitsRow { OffsetMm = 10 };
            Check.True("read nine", LoadUnitsTags.ReadRoom(list, back, out safety));
            Check.False("nine values: no offset", back.OffsetMm.HasValue);
            Check.Near("a copy keeps the offset", 650, row.CloneValues().OffsetMm.Value);

            // plan P3: the reach is an eleventh value (the offset -1 when the room has none); without it the earlier layouts are unchanged
            values = LoadUnitsTags.RoomValues(new LoadUnitsRow { Type = "office", Family = "FCU-DUCT", OffsetMm = 650, ReachMm = 5200 }, 1.1);
            Check.Equal("eleven values with a reach", 11, values.Length);
            list = new List<object> { LoadUnitsTags.RoomDraftApp };
            list.AddRange(values);
            back = new LoadUnitsRow();
            Check.True("read eleven", LoadUnitsTags.ReadRoom(list, back, out safety));
            Check.True("reach and offset back", back.ReachMm == 5200 && back.OffsetMm == 650);
            list = new List<object> { LoadUnitsTags.RoomDraftApp };
            list.AddRange(LoadUnitsTags.RoomValues(new LoadUnitsRow { Type = "office", ReachMm = 3000 }, 1.1));
            back = new LoadUnitsRow { OffsetMm = 10, ReachMm = 99 };
            Check.True("read a reach without an offset", LoadUnitsTags.ReadRoom(list, back, out safety));
            Check.True("no offset (-1), the reach", !back.OffsetMm.HasValue && back.ReachMm == 3000);
            list = new List<object> { LoadUnitsTags.RoomDraftApp };
            list.AddRange(LoadUnitsTags.RoomValues(new LoadUnitsRow { Type = "office", OffsetMm = 650 }, 1.1));
            Check.True("ten values: no reach", LoadUnitsTags.ReadRoom(list, back, out safety) && back.ReachMm == 0 && list.Count == 11);
            Check.Near("the script reads a reach", 4500, LoadUnitsScript.Parse("{\"ops\":[{\"op\":\"set_reach\",\"id\":\"R1\",\"value\":4500}]}").Ops[0].Value.Value);

            // move_unit from the AI path without a point (NaN) is refused
            Check.True("move_unit without x, y", model.Plan(new LoadUnitsOp { Op = "move_unit", Id = "R1", Index = 1, X = double.NaN, Y = 0 }, out error) == null);
            LoadUnitsOp parsed = LoadUnitsScript.Parse("{\"ops\":[{\"op\":\"set_model\",\"id\":\"R1\",\"model\":7.1,\"count\":2}]}").Ops[0];
            Check.Near("the script reads model", 7.1, parsed.Model.Value);
        }

        private static void AssemblyEdits()
        {
            LoadTable table = Table();
            // the tag keeps family, variant and flexible duct length only when the room has them (the plain tag is unchanged)
            LoadUnitsRow row = new LoadUnitsRow { Type = "bedroom", Family = "FCU-DUCT", Variant = "2", FlexMm = 1800 };
            object[] values = LoadUnitsTags.RoomValues(row, 1.1);
            Check.Equal("nine values with an assembly", 9, values.Length);
            List<object> list = new List<object> { LoadUnitsTags.RoomDraftApp };
            list.AddRange(values);
            LoadUnitsRow back = new LoadUnitsRow();
            double safety;
            Check.True("read", LoadUnitsTags.ReadRoom(list, back, out safety));
            Check.Equal("family", "FCU-DUCT", back.Family);
            Check.Equal("variant", "2", back.Variant);
            Check.Near("flexible duct", 1800, back.FlexMm);
            Check.Equal("six values without", 6, LoadUnitsTags.RoomValues(new LoadUnitsRow { Type = "office" }, 1.1).Length);
            Check.Equal("nine values for the family alone", 9, LoadUnitsTags.RoomValues(new LoadUnitsRow { Type = "office", Family = "IU-WALL" }, 1.1).Length);

            LoadUnitsModel model = Sample(table, false);
            LoadUnitsEdit edit = PlanOk(model, new LoadUnitsOp { Op = "set_family", Id = "R1", Family = "FCU-DUCT" });
            Check.Equal("family set", "FCU-DUCT", edit.Row.Family);
            Check.Equal("the choice follows the family", "FCU-9.0 kW", edit.Row.Choice.Model.BlockName);
            Check.Equal("empty family: the project default", null, PlanOk(model, new LoadUnitsOp { Op = "set_family", Id = "R1", Family = "" }).Row.Family);
            string error;
            Check.True("an unknown family is refused", model.Plan(new LoadUnitsOp { Op = "set_family", Id = "R1", Family = "nope" }, out error) == null);
            // 12/12: the VRV ceiling-suspended family; its Model list is the five FCU-CES blocks, pinned by the Daikin index, no assembly
            LoadUnitsEdit cesEdit = PlanOk(model, new LoadUnitsOp { Op = "set_family", Id = "R1", Family = "fcu-ces" });
            Check.Equal("FCU-CES family set (catalog spelling)", "FCU-CES", cesEdit.Row.Family);
            Check.True("the choice is a FCU-CES block", cesEdit.Row.Choice != null && cesEdit.Row.Choice.Model.BlockName.StartsWith("FCU-CES-"));
            List<KeyValuePair<int, string>> cesList = LoadUnitsModel.ModelChoices(UnitCatalog.VrvCeiling);
            Check.Equal("FCU-CES Model list", "3.6 kW,7.1 kW,11.2 kW,14.1 kW,15.5 kW", string.Join(",", cesList.Select(m => m.Value)));
            Check.Equal("FCU-CES pin keys are the Daikin indexes", "32,63,100,125,140", string.Join(",", cesList.Select(m => m.Key.ToString())));
            Check.True("a FCU-CES pin key is a FCU-CES model", model.ModelOf(125, UnitCatalog.VrvCeiling).BlockName == "FCU-CES-14.1 kW");
            Check.False("FCU-CES has no assembly", LoadUnitsModel.IsAssemblyFamily(UnitCatalog.VrvCeiling));
            string r1FamilyWas = model.Find("R1").Family;
            model.Find("R1").Family = "FCU-CES";
            model.Compute(model.Find("R1"));
            Check.True("variant of a FCU-CES row is refused", model.Plan(new LoadUnitsOp { Op = "set_variant", Id = "R1", Variant = "2" }, out error) == null);
            Check.True("flex of a FCU-CES row is refused", model.Plan(new LoadUnitsOp { Op = "set_flex", Id = "R1", Value = 1500 }, out error) == null);
            LoadUnitsEdit cesModel = PlanOk(model, new LoadUnitsOp { Op = "set_model", Id = "R1", Model = 15.5 });
            Check.Equal("FCU-CES model by kW 15.5 pins index 140", 140, cesModel.Row.PinIndex);
            Check.True("FCU-CES model 16 kW is refused with the list", model.Plan(new LoadUnitsOp { Op = "set_model", Id = "R1", Model = 16.0 }, out error) == null
                && error != null && error.Contains("14.1, 15.5 kW"));
            model.Find("R1").Family = r1FamilyWas;
            model.Compute(model.Find("R1"));

            // the manual Model list is per row's family (default FCU-WALL, a row set to FCU-DUCT lists up to 28 kW)
            model.Settings.Family = UnitCatalog.VrvWall.Name;
            LoadUnitsRow listRow = model.Find("R1");
            listRow.Family = null;
            List<KeyValuePair<int, string>> wallList = LoadUnitsModel.ModelChoices(model.FamilyOf(listRow));
            Check.Equal("default FCU-WALL list reaches 7.1 kW", "7.1 kW", wallList[wallList.Count - 1].Value);
            listRow.Family = "FCU-DUCT";
            List<KeyValuePair<int, string>> ductList = LoadUnitsModel.ModelChoices(model.FamilyOf(listRow));
            Check.Equal("FCU-DUCT row list reaches 28 kW", "28.0 kW", ductList[ductList.Count - 1].Value);
            KeyValuePair<int, string> pick = ductList.Find(m => m.Value == "11.2 kW");
            Check.True("11.2 kW is in the FCU-DUCT list", pick.Value == "11.2 kW" && pick.Key > 0);
            Check.True("its pin key is a FCU-DUCT model, not a FCU-WALL one",
                model.ModelOf(pick.Key, UnitCatalog.VrvDucted) != null && model.ModelOf(pick.Key, UnitCatalog.VrvWall) == null);
            listRow.Family = null;
            model.Settings.Family = UnitCatalog.Cassette.Name;
            listRow.Family = "FCU-DUCT";
            model.Compute(listRow);
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_model", Id = "R1", Index = pick.Key });
            Check.Equal("pin on the FCU-DUCT row", pick.Key, edit.Row.PinIndex);
            model.Find("R1").PinIndex = pick.Key;
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_family", Id = "R1", Family = "FCU-WALL" });
            Check.Equal("a family change drops the pin (auto)", 0, edit.Row.PinIndex);
            listRow.Family = null;
            model.Settings.Family = UnitCatalog.Cassette.Name;

            // variant and flexible duct only for a ducted / packaged family
            Check.True("variant of a cassette is refused", model.Plan(new LoadUnitsOp { Op = "set_variant", Id = "R1", Variant = "2" }, out error) == null);
            Check.True("flex of a cassette is refused", model.Plan(new LoadUnitsOp { Op = "set_flex", Id = "R1", Value = 1500 }, out error) == null);
            LoadUnitsRow r1 = model.Find("R1");
            r1.Family = "FCU-DUCT";
            model.Compute(r1);
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_variant", Id = "R1", Variant = "2" });
            Check.Equal("variant set", "2", edit.Row.Variant);
            Check.True("no library: an unlisted variant is accepted (as before S4a)", model.VariantsFor(r1) == null
                && PlanOk(model, new LoadUnitsOp { Op = "set_variant", Id = "R1", Variant = "9z" }).Row.Variant == "9z");

            // S4a: with a library the variants of the row's family and model are the only ones accepted
            string block = r1.Choice.Model.BlockName;
            AssemblyLibrary library = AssemblyLibrary.Create(new AssemblyFile
            {
                Assemblies = new List<AssemblySample>
                {
                    new AssemblySample { Family = "FCU-DUCT", Model = block, Variant = "2b" },
                    new AssemblySample { Family = "FCU-DUCT", Model = block, Variant = "2" },
                    new AssemblySample { Family = "FCU-DUCT", Model = "other model", Variant = "7" }
                }
            }, "{\"profiles\":{\"other\":{}}}");
            model.LibraryProvider = () => library;
            Check.Equal("the row's variants, in order", "2,2b", string.Join(",", model.VariantsFor(r1)));
            Check.Equal("a listed variant is accepted", "2b", PlanOk(model, new LoadUnitsOp { Op = "set_variant", Id = "R1", Variant = "2b" }).Row.Variant);
            Check.True("auto clears it", PlanOk(model, new LoadUnitsOp { Op = "set_variant", Id = "R1", Variant = "auto" }).Row.Variant == null);
            Check.True("an unknown variant is refused", model.Plan(new LoadUnitsOp { Op = "set_variant", Id = "R1", Variant = "7" }, out error) == null);
            Check.True("the error lists the valid ones", error != null && error.Contains("2, 2b") && error.Contains("no variant 7"));
            model.LibraryProvider = null;
            Check.True("it is an assembly edit", edit.Kind == LoadUnitsEditKind.Assembly);
            edit = PlanOk(model, new LoadUnitsOp { Op = "set_flex", Id = "R1", Value = 2200 });
            Check.Near("flex set", 2200, edit.Row.FlexMm);
            Check.Near("flex 0 is the profile's", 0, PlanOk(model, new LoadUnitsOp { Op = "set_flex", Id = "R1", Value = 0 }).Row.FlexMm);
            Check.True("flex above 3 m is refused", model.Plan(new LoadUnitsOp { Op = "set_flex", Id = "R1", Value = 3500 }, out error) == null);
            Check.True("flex under 300 mm is refused", model.Plan(new LoadUnitsOp { Op = "set_flex", Id = "R1", Value = 100 }, out error) == null);
            Check.True("the packaged family has an assembly", LoadUnitsModel.IsAssemblyFamily(UnitCatalog.Packaged));
            Check.False("the wall family has none", LoadUnitsModel.IsAssemblyFamily(UnitCatalog.VrvWall));

            // units of another family or another block are swapped / placed again
            LoadUnitsRow plan = model.Find("R1");
            plan.Units = new List<LoadUnitsUnit>
            {
                new LoadUnitsUnit { Index = plan.Choice.Model.Index, Kw = plan.Choice.Model.Kw, Number = 1, Of = 1, BlockName = plan.Choice.Model.BlockName }
            };
            plan.Choice = new UnitChoice { Units = 1, Model = plan.Choice.Model };
            Check.True("same block, same kW: nothing to do", LoadUnitsModel.ActionFor(plan) == UnitAction.None);
            plan.Units[0].BlockName = "FCU-CAS-9.0 kW";
            Check.True("a cassette where a ducted unit is wanted: placed again", LoadUnitsModel.ActionFor(plan) == UnitAction.Replace);
            plan.Units[0].BlockName = "FCU-7.1 kW";
            plan.Units[0].Kw = 7.1;
            Check.True("same family, another model: swapped in place", LoadUnitsModel.ActionFor(plan) == UnitAction.Swap);
            Check.True("block of the local wall unit", ReferenceEquals(UnitCatalog.FamilyOfBlock(UnitCatalog.LocalWallBlock), UnitCatalog.LocalWall));
            Check.True("unknown block", UnitCatalog.FamilyOfBlock("nope") == null);
        }
    }
}
