using System;
using System.Collections.Generic;
using HvacAiCadAddin.Review;
using HvacAiCadAddin.Rooms;
using PipeCoreTests;

namespace RoomsCoreTests
{
    // Tests of phase C3 of docs/SIZING_REVIEW_PLAN.md in cad_addin/src/ReviewCore.cs and RoomsCore.cs: the new fields of rooms.json
    // (bridges, x_mark), the flag of a shaft without an X mark, the review context kept in the drawing (encode / decode), the shape
    // key that tells an outline the user changed, the merge of "Recompute from walls" and the new scripted operations. Expected
    // values are worked out by hand from the plan's rules (section 3.C), not copied from a run.
    internal static class ReviewC3Tests
    {
        private static double[][] Box(double x, double y, double widthM, double heightM)
        {
            double w = widthM * 1000, h = heightM * 1000;
            return new[] { new[] { x, y }, new[] { x + w, y }, new[] { x + w, y + h }, new[] { x, y + h } };
        }

        private static RoomItem Found(string id, double[][] polygon, string kind = "room", string name = "", bool? x = null)
        {
            return new RoomItem
            {
                Id = id, Kind = kind, Name = name, Polygon = polygon, Texts = new string[0], XMark = x,
                AreaM2 = Math.Round(ReviewGeometry.AreaMm2(polygon, null) / 1e6, 2)
            };
        }

        public static void Run()
        {
            Check.Case("review C3: rooms.json bridges and x_mark", ParseFields);
            Check.Case("review C3: request read back", ParseRequest);
            Check.Case("review C3: shaft without an X mark", ShaftFlag);
            Check.Case("review C3: shape key", ShapeKey);
            Check.Case("review C3: context encode and decode", ContextRoundTrip);
            Check.Case("review C3: context refuses broken data", ContextBroken);
            Check.Case("review C3: what counts as changed", Changed);
            Check.Case("review C3: recompute merge", Merge);
            Check.Case("review C3: recompute ids", MergeIds);
            Check.Case("review C3: scripted operations", Operations);
            Check.Case("review C3: resolve the script and python", Resolve);
        }

        private static void ParseFields()
        {
            RoomsResult result = RoomsExchangeCore.ParseResult(
                "{\"version\":1,\"status\":\"ok\",\"rooms\":[{\"id\":\"R1\",\"kind\":\"shaft\",\"area_m2\":1.96,\"polygon\":[[0,0],[1400,0],[1400,1400]],\"x_mark\":false}," +
                "{\"id\":\"R2\",\"kind\":\"shaft\",\"area_m2\":1.96,\"polygon\":[[0,0],[1400,0],[1400,1400]],\"x_mark\":true}," +
                "{\"id\":\"R3\",\"kind\":\"room\",\"area_m2\":30,\"polygon\":[[0,0],[1,0],[1,1]]}]," +
                "\"bridges\":[[4900,2500,4900,3400],[5100,2500,5100,3400]],\"warnings\":[]}");
            Check.Equal("two bridges", 2, result.Bridges.Length);
            Check.Near("bridge end y", 3400, result.Bridges[0][3]);
            Check.Equal("x_mark false", (bool?)false, result.Rooms[0].XMark);
            Check.Equal("x_mark true", (bool?)true, result.Rooms[1].XMark);
            Check.Equal("x_mark missing", (bool?)null, result.Rooms[2].XMark);
            RoomsResult old = RoomsExchangeCore.ParseResult("{\"version\":1,\"status\":\"ok\",\"rooms\":[]}");
            Check.Equal("a result of an older script has no bridges (empty, not null)", 0, old.Bridges.Length);
            Check.Equal("draft from a room keeps x_mark false as 0", 0, DraftRoom.FromRoom(result.Rooms[0], DraftRoom.SourceAuto).XMark);
            Check.Equal("x_mark true as 1", 1, DraftRoom.FromRoom(result.Rooms[1], DraftRoom.SourceAuto).XMark);
            Check.Equal("unknown as -1", -1, DraftRoom.FromRoom(result.Rooms[2], DraftRoom.SourceAuto).XMark);
            Check.Equal("a copy keeps the mark", 0, DraftRoom.FromRoom(result.Rooms[0], DraftRoom.SourceAuto).Copy().XMark);
        }

        private static void ParseRequest()
        {
            // As aitools/cad_tools.py propose_rooms writes it (extra fields, region null).
            RoomsRequest request = RoomsExchangeCore.ParseRequest(
                "{\"version\": 1, \"dxf\": \"selection.dxf\", \"out\": \"rooms.json\", \"wall_layers\": [\"A-WALL\", \"Cột\"], \"region\": null, " +
                "\"max_opening\": 1500.0, \"min_room_area_m2\": 2.0, \"min_room_width\": 500.0, \"method\": \"polygonize\"}");
            Check.True("parsed", request != null);
            Check.Equal("wall layers", "A-WALL|Cột", string.Join("|", request.WallLayers));
            Check.Near("max opening", 1500, request.MaxOpening);
            Check.Near("min area", 2, request.MinRoomAreaM2);
            Check.Near("min width", 500, request.MinRoomWidth);
            Check.True("not JSON gives null", RoomsExchangeCore.ParseRequest("{nope") == null);
            Check.True("empty gives null", RoomsExchangeCore.ParseRequest("  ") == null);
            Check.Equal("no wall layers gives an empty list", 0, RoomsExchangeCore.ParseRequest("{\"version\":1}").WallLayers.Length);
        }

        private static void ShaftFlag()
        {
            DraftRoom shaft = new DraftRoom { Id = "R1", Kind = "shaft", Polygon = Box(0, 0, 1.4, 1.4), XMark = 0 };
            Check.Contains("a shaft Python found without an X is flagged", ReviewModel.FlagText(shaft), ReviewFlags.ShaftWithoutX);
            shaft.XMark = 1;
            Check.Equal("with an X it is clean", "", ReviewModel.FlagText(shaft));
            shaft.XMark = -1;
            Check.Equal("unknown (drawn by the user, older run): no flag", "", ReviewModel.FlagText(shaft));
            DraftRoom room = new DraftRoom { Id = "R2", Kind = "room", Name = "A", Polygon = Box(0, 0, 4, 3), XMark = 0 };
            Check.Equal("a room without an X is not a shaft: no flag", "", ReviewModel.FlagText(room));
            DraftRoom big = new DraftRoom { Id = "R3", Kind = "shaft", Polygon = Box(0, 0, 3, 3), XMark = 0 };
            Check.Equal("both shaft flags show", "large for a shaft; " + ReviewFlags.ShaftWithoutX, ReviewModel.FlagText(big));
        }

        private static void ShapeKey()
        {
            double[][] a = Box(0, 0, 4, 3);
            Check.Equal("vertex count first", "4:", ReviewGeometry.ShapeKey(a, null).Substring(0, 2));
            Check.Equal("same outline, same key", ReviewGeometry.ShapeKey(a, null), ReviewGeometry.ShapeKey(Box(0, 0, 4, 3), new double[4]));
            Check.Equal("a fraction of a millimetre does not count", ReviewGeometry.ShapeKey(a, null),
                ReviewGeometry.ShapeKey(new[] { new[] { 0.2, -0.3 }, new[] { 4000.4, 0 }, new[] { 4000.0, 3000 }, new[] { 0.0, 3000 } }, null));
            Check.True("a moved vertex counts", ReviewGeometry.ShapeKey(a, null)
                != ReviewGeometry.ShapeKey(new[] { new[] { 0.0, 0 }, new[] { 4000.0, 0 }, new[] { 4000.0, 3100 }, new[] { 0.0, 3000 } }, null));
            Check.True("an arc counts", ReviewGeometry.ShapeKey(a, null) != ReviewGeometry.ShapeKey(a, new[] { 0, 0.5, 0, 0 }));
            Check.True("another vertex order counts", ReviewGeometry.ShapeKey(a, null) != ReviewGeometry.ShapeKey(new[] { a[1], a[2], a[3], a[0] }, null));
            Check.Equal("an empty outline", "0:", ReviewGeometry.ShapeKey(null, null).Substring(0, 2));
            Check.Equal("-0.4 and 0.4 give the same millimetre", ReviewGeometry.ShapeKey(new[] { new[] { -0.4, 0.0 }, new[] { 1000.0, 0 }, new[] { 0.0, 1000 } }, null),
                ReviewGeometry.ShapeKey(new[] { new[] { 0.4, 0.0 }, new[] { 1000.0, 0 }, new[] { 0.0, 1000 } }, null));
        }

        private static ReviewContext SampleContext()
        {
            ReviewContext context = ReviewContext.From(
                new RoomsSettings { WallLayers = new List<string> { "A-WALL", "Cột", " " }, MaxOpening = 1500, MinRoomAreaM2 = 2, MinRoomWidth = 450 },
                new[] { new[] { 4900.0, 2500, 4900, 3400 }, new[] { 5100.0, 2500, 5100, 3400 }, new[] { 1.0, 2 }, new[] { double.NaN, 0, 0, 0 } });
            context.AddOriginal("2A1", Found("R1", Box(0, 6000, 1.4, 1.4), "shaft", "HKT", false));
            context.AddOriginal("2A2", Found("R2", Box(2000, 6000, 1.4, 1.4), "shaft", "", true));
            context.AddOriginal("2A3", Found("R3", Box(0, 0, 4.9, 6), "room", "Phòng \"A\""));
            return context;
        }

        private static void ContextRoundTrip()
        {
            ReviewContext context = SampleContext();
            Check.Equal("blank layer names are dropped", 2, context.WallLayers.Count);
            Check.Equal("short and NaN bridges are dropped", 2, context.Bridges.Count);
            List<KeyValuePair<int, object>> values = context.Encode();
            Check.Equal("version first, as a 16-bit integer", (object)(short)1, values[0].Value);
            Check.Equal("group code of the version", 70, values[0].Key);
            foreach (KeyValuePair<int, object> pair in values)
            {
                bool typed = (pair.Key == 1 && pair.Value is string) || (pair.Key == 40 && pair.Value is double)
                    || (pair.Key == 70 && pair.Value is short) || (pair.Key == 90 && pair.Value is int);
                Check.True("value type matches group code " + pair.Key, typed, pair.Value == null ? "null" : pair.Value.GetType().Name);
            }

            ReviewContext back = ReviewContext.Decode(values);
            Check.True("decoded", back != null);
            Check.Equal("layers", "A-WALL|Cột", string.Join("|", back.WallLayers));
            Check.Near("max opening", 1500, back.MaxOpening);
            Check.Near("min area", 2, back.MinRoomAreaM2);
            Check.Near("min width", 450, back.MinRoomWidth);
            Check.Equal("bridges", 2, back.Bridges.Count);
            Check.Near("bridge x of the second", 5100, back.Bridges[1][0]);
            Check.Equal("originals", 3, back.Originals.Count);
            ReviewOriginal hkt = back.Original("2a1");
            Check.True("found by handle, case-insensitive", hkt != null);
            Check.Equal("id, kind, name, x", "R1 shaft HKT 0", hkt.Id + " " + hkt.Kind + " " + hkt.Name + " " + hkt.XMark);
            Check.Equal("x mark yes", 1, back.Original("2A2").XMark);
            Check.Equal("name with quotes and accents", "Phòng \"A\"", back.Original("2A3").Name);
            Check.Equal("shape key", ReviewGeometry.ShapeKey(Box(0, 0, 4.9, 6), null), back.Original("2A3").Shape);
            Check.True("unknown handle", back.Original("FFFF") == null && back.Original(null) == null);
            RoomsSettings settings = back.ToSettings(0);
            Check.Equal("settings for a new run: layers", 2, settings.WallLayers.Count);
            Check.Near("settings: text height default", 250, settings.TextHeight);
            Check.Near("settings: opening", 1500, settings.MaxOpening);
            Check.Near("settings: text height given", 300, back.ToSettings(300).TextHeight);

            // DXF readers give 70 back as short, 90 as int, but a value read through another path may come as another integer type.
            List<KeyValuePair<int, object>> widened = new List<KeyValuePair<int, object>>();
            foreach (KeyValuePair<int, object> pair in values)
                widened.Add(new KeyValuePair<int, object>(pair.Key, pair.Value is short ? (object)(int)(short)pair.Value : pair.Value));
            Check.True("integer width does not matter", ReviewContext.Decode(widened) != null);

            ReviewContext many = ReviewContext.From(null, Bridges(ReviewContext.MaxBridges + 7));
            Check.Equal("at most 500 bridges are kept", ReviewContext.MaxBridges, many.Bridges.Count);
            Check.Equal("no settings: no layers", 0, many.WallLayers.Count);
            Check.Equal("and an empty context round-trips", 0, ReviewContext.Decode(ReviewContext.From(null, null).Encode()).Originals.Count);
        }

        private static IEnumerable<double[]> Bridges(int n)
        {
            for (int i = 0; i < n; i++)
                yield return new[] { 0.0, i, 100, i };
        }

        private static void ContextBroken()
        {
            List<KeyValuePair<int, object>> values = SampleContext().Encode();
            Check.True("null", ReviewContext.Decode(null) == null);
            Check.True("empty", ReviewContext.Decode(new List<KeyValuePair<int, object>>()) == null);
            List<KeyValuePair<int, object>> other = new List<KeyValuePair<int, object>>(values);
            other[0] = new KeyValuePair<int, object>(70, (short)2);
            Check.True("another version", ReviewContext.Decode(other) == null);
            Check.True("cut short", ReviewContext.Decode(values.GetRange(0, values.Count - 3)) == null);
            List<KeyValuePair<int, object>> wrong = new List<KeyValuePair<int, object>>(values);
            wrong[1] = new KeyValuePair<int, object>(1, "x");
            Check.True("a wrong group code", ReviewContext.Decode(wrong) == null);
        }

        private static void Changed()
        {
            ReviewContext context = SampleContext();
            DraftRoom draft = DraftRoom.FromRoom(Found("R3", Box(0, 0, 4.9, 6), "room", "Phòng \"A\""), DraftRoom.SourceAuto);
            draft.Key = "2A3";
            draft.Bulges = new double[4];
            ReviewOriginal original = context.Original("2A3");
            Check.False("as written: not changed", ReviewContext.Changed(draft, original));
            Check.True("no record: changed (a copy or a user outline)", ReviewContext.Changed(draft, null));
            DraftRoom renamed = draft.Copy();
            renamed.Name = "Office";
            Check.True("renamed", ReviewContext.Changed(renamed, original));
            DraftRoom shaft = draft.Copy();
            shaft.Kind = "shaft";
            Check.True("room -> shaft", ReviewContext.Changed(shaft, original));
            DraftRoom moved = draft.Copy();
            moved.Polygon = Box(0, 0, 4.9, 6.1);
            Check.True("a vertex moved", ReviewContext.Changed(moved, original));
            DraftRoom arc = draft.Copy();
            arc.Bulges = new[] { 0.2, 0, 0, 0 };
            Check.True("a side became an arc", ReviewContext.Changed(arc, original));
        }

        // The plan of the scripted scenario rooms_review_walls: R1 HKT shaft, R2 X shaft, R3 the left room (renamed by the user), R4 the
        // right room as written, U1 a user outline. A split line cut the right room in two.
        private static void Merge()
        {
            ReviewContext context = SampleContext();
            DraftRoom hkt = Auto("R1", Box(0, 6000, 1.4, 1.4), "shaft", "HKT", "2A1", context);
            DraftRoom x = Auto("R2", Box(2000, 6000, 1.4, 1.4), "shaft", "", "2A2", context);
            DraftRoom left = Auto("R3", Box(0, 0, 4.9, 6), "room", "Phòng \"A\"", "2A3", context);
            left.Name = "Phòng A";        // renamed in the review
            context.AddOriginal("2A4", Found("R4", Box(5100, 0, 4.9, 6)));
            DraftRoom right = Auto("R4", Box(5100, 0, 4.9, 6), "room", "", "2A4", context);
            DraftRoom user = new DraftRoom { Key = "2B0", Id = "U1", Source = DraftRoom.SourceUser, Polygon = Box(10000, 0, 0.9, 0.9) };

            List<RoomItem> found = new List<RoomItem>
            {
                Found("R1", Box(0, 6000, 1.4, 1.4), "shaft", "HKT", false),
                Found("R2", Box(2000, 6000, 1.4, 1.4), "shaft", "", true),
                Found("R3", Box(0, 0, 4.9, 6)),
                Found("R4", Box(5100, 0, 2.4, 6)),
                Found("R5", Box(7500, 0, 2.5, 6)),
            };
            RecomputePlan plan = ReviewMerge.Plan(new[] { hkt, x, left, right, user }, context, found);
            Check.Equal("kept: the renamed room and the user outline", "R3 U1", Ids(plan.Kept));
            Check.Equal("replaced: the rows as written", "R1 R2 R4", Ids(plan.Replaced));
            Check.Equal("added: the shafts again and the two halves", "R1 R2 R4 R5", Ids(plan.Added));
            Check.Equal("left out: the left room found again lies on the kept row", "R3", Ids(plan.Overlapping));
            Check.Near("first half 14.4 m2", 14.4, plan.Added[2].AreaM2);
            Check.Equal("the X mark goes with the new draft", (bool?)false, plan.Added[0].XMark);
            Check.Contains("summary", plan.Summary(), "kept 2 rows you added or changed, replaced 3 rows with 4 found again (1 found again lie on a kept row");

            // A kept outline that a new room swallows (the new room holds the kept row's inner point): the new room is left out.
            DraftRoom small = new DraftRoom { Key = "2C0", Id = "U2", Source = DraftRoom.SourceUser, Polygon = Box(6000, 1000, 1, 1) };
            RecomputePlan swallow = ReviewMerge.Plan(new[] { small }, context, new List<RoomItem> { Found("R1", Box(5100, 0, 4.9, 6)) });
            Check.Equal("a new room around a kept row is left out", "R1", Ids(swallow.Overlapping));
            Check.Equal("nothing added", 0, swallow.Added.Count);

            RecomputePlan none = ReviewMerge.Plan(new[] { right }, null, found);
            Check.Equal("without a context every row counts as changed and stays", "R4", Ids(none.Kept));
            RecomputePlan empty = ReviewMerge.Plan(new[] { hkt, x }, context, new List<RoomItem>());
            Check.Equal("nothing found: the rows as written go", "R1 R2", Ids(empty.Replaced));
            Check.Equal("bad found rooms are skipped", 0, ReviewMerge.Plan(new DraftRoom[0], context,
                new List<RoomItem> { null, new RoomItem { Id = "R1", Polygon = new[] { new[] { 0.0, 0 } } } }).Added.Count);
        }

        private static void MergeIds()
        {
            ReviewContext context = new ReviewContext();
            DraftRoom keptR2 = new DraftRoom { Key = "1", Id = "R2", Source = DraftRoom.SourceUser, Polygon = Box(0, 0, 3, 3) };
            DraftRoom keptR1 = new DraftRoom { Key = "2", Id = "R1", Source = DraftRoom.SourceUser, Polygon = Box(5000, 0, 3, 3) };
            List<RoomItem> found = new List<RoomItem>
            {
                Found("R1", Box(10000, 0, 3, 3)), Found("R2", Box(15000, 0, 3, 3)), Found("R3", Box(20000, 0, 3, 3)), Found("", Box(25000, 0, 3, 3))
            };
            RecomputePlan plan = ReviewMerge.Plan(new[] { keptR2, keptR1 }, context, found);
            Check.Equal("ids of kept rows are not given twice: renumbered to the first free R<n>", "R4 R5 R3 R6", Ids(plan.Added));
        }

        private static DraftRoom Auto(string id, double[][] polygon, string kind, string name, string key, ReviewContext context)
        {
            DraftRoom draft = new DraftRoom { Key = key, Id = id, Kind = kind, Name = name, Polygon = polygon, Bulges = new double[polygon.Length] };
            ReviewOriginal original = context.Original(key);
            if (original != null)
                draft.XMark = original.XMark;
            return draft;
        }

        private static string Ids(IEnumerable<DraftRoom> rooms)
        {
            List<string> ids = new List<string>();
            foreach (DraftRoom room in rooms)
                ids.Add(room.Id);
            return string.Join(" ", ids);
        }

        private static string Ids(IEnumerable<RoomItem> rooms)
        {
            List<string> ids = new List<string>();
            foreach (RoomItem room in rooms)
                ids.Add(room.Id);
            return string.Join(" ", ids);
        }

        private static void Operations()
        {
            ReviewModel model = new ReviewModel();
            model.Sync(new[] { new DraftRoom { Key = "1", Id = "R1", Polygon = Box(0, 0, 4, 3) } });
            string error;
            ReviewEdit add = model.Plan(new ReviewOp { Op = "add_boundary", X = 1000, Y = 2000, Name = "Kho" }, out error);
            Check.True("add_boundary planned", add != null && add.Kind == ReviewEditKind.AddBoundary, error);
            Check.Equal("its point, new id, name, kind", "1000 2000 U1 Kho room", add.X + " " + add.Y + " " + add.NewId + " " + add.Name + " " + add.RoomKind);
            ReviewEdit poly = model.Plan(new ReviewOp { Op = "ADD_FROM_POLYLINE", X = 5, Y = 6, Kind = "shaft" }, out error);
            Check.True("add_from_polyline planned (case-insensitive), as a shaft", poly != null && poly.Kind == ReviewEditKind.AddFromPolyline && poly.RoomKind == "shaft", error);
            Check.True("a point that is not finite is refused", model.Plan(new ReviewOp { Op = "add_boundary", X = double.NaN }, out error) == null
                && error.Contains("finite"), error);
            ReviewEdit recompute = model.Plan(new ReviewOp { Op = "recompute" }, out error);
            Check.True("recompute needs no row", recompute != null && recompute.Kind == ReviewEditKind.Recompute, error);
            ReviewEdit split = model.Plan(new ReviewOp { Op = "draw_split", Points = new[] { new[] { 7500.0, 0 }, new[] { 7500.0, 6000 } } }, out error);
            Check.True("draw_split planned", split != null && split.Kind == ReviewEditKind.DrawSplit, error);
            Check.True("draw_split needs two points", model.Plan(new ReviewOp { Op = "draw_split", Points = new[] { new[] { 1.0, 2 } } }, out error) == null, error);
            Check.Equal("descriptions", "add a room around a point|add a room from a polyline|recompute from walls|draw a split line",
                add.Describe() + "|" + poly.Describe() + "|" + recompute.Describe() + "|" + split.Describe());
            int before = model.Rooms.Count;
            model.Apply(add);
            model.Apply(recompute);
            model.Apply(split);
            Check.Equal("the model learns these from the drawing (Sync), Apply changes nothing", before, model.Rooms.Count);

            ReviewScript script = ReviewScript.Parse("{\"ops\":[{\"op\":\"draw_split\",\"points\":[[7500,0],[7500,6000]]},{\"op\":\"recompute\"}," +
                "{\"op\":\"add_boundary\",\"x\":10450,\"y\":450},{\"op\":\"add_from_polyline\",\"x\":12500,\"y\":1000},{\"op\":\"commit\"}]}");
            Check.Equal("script ops", 5, script.Ops.Length);
            Check.Near("point of add_boundary", 10450, script.Ops[2].X);
            Check.False("recompute is not an end", script.Ops[1].IsEnd);
            Check.True("commit is", script.Ops[4].IsEnd);
        }

        private static void Resolve()
        {
            string script, python;
            RoomsExchangeCore.ResolvePaths(@"C:\x\arch_rooms.py", @"C:\py\python.exe", null, out script, out python);
            Check.Equal("entered paths win", @"C:\x\arch_rooms.py|C:\py\python.exe", script + "|" + python);
            RoomsExchangeCore.ResolvePaths(@" C:\x\arch_rooms.py ", "", null, out script, out python);
            Check.Equal("python next to the script's venv", @"C:\x\venv\Scripts\python.exe", python);
            Check.Equal("trimmed", @"C:\x\arch_rooms.py", script);
            RoomsExchangeCore.ResolvePaths("", "", null, out script, out python);
            Check.True("nothing found: null", script == null && python == null);
        }
    }
}
