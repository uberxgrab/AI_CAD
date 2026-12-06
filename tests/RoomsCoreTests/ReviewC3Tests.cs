using System;
using System.Collections.Generic;
using HvacAiCadAddin.Load;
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
            Check.Case("review C3 30/11: overlap area", OverlapArea);
            Check.Case("review C3 30/11: overlap flag on both rows", OverlapFlag);
            Check.Case("review C3 30/11: a renamed row's name carried", CarryName);
            Check.Case("review C3 30/11: a name that cannot be carried", CarryRefused);
            Check.Case("review C3 30/11: partial overlap with a kept row", PartialOverlap);
            Check.Case("review C3 30/11: names not carried in the context", ContextNotCarried);
            Check.Case("review C3: resolve the script and python", Resolve);
            Check.Case("reopen V1: snapshots round trip", SnapshotRoundTrip);
            Check.Case("reopen V1: version 1 data still decodes", VersionOne);
            Check.Case("reopen V1: HVACAI_ROOM values to a draft", RoomXData);
            Check.Case("reopen V1: load recompute", LoadRecompute);
            Check.Case("reopen V3: reopened polylines are never erased", ReopenedNotErased);
            Check.Case("reopen V3: old label and load note", OldLabelAndNote);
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
            Check.Equal("both shaft flags show", "lớn so với một hộp kỹ thuật; " + ReviewFlags.ShaftWithoutX, ReviewModel.FlagText(big));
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
            Check.Equal("version first, as a 16-bit integer", (object)(short)2, values[0].Value);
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

        private static void SnapshotRoundTrip()
        {
            ReviewContext context = SampleContext();
            double[][] box = Box(0, 0, 4.9, 6);
            context.Snapshots.Add(ReviewSnapshot.Of("3B1", "HVAC-ROOM", box, new[] { 0.0, 0.5, 0, 0 }));
            context.NameNotCarried["2A3"] = "x";
            ReviewContext back = ReviewContext.Decode(context.Encode());
            Check.True("decoded", back != null);
            Check.Equal("snapshots", 1, back.Snapshots.Count);
            ReviewSnapshot s = back.Snapshot("3b1");
            Check.True("found by handle", s != null && back.Snapshot("nope") == null);
            Check.Equal("layer", "HVAC-ROOM", s.Layer);
            Check.Equal("vertices", 4, s.Polygon.Length);
            Check.Near("vertex x", box[1][0], s.Polygon[1][0]);
            Check.Near("bulge", 0.5, s.Bulges[1]);
            Check.Equal("shape key", ReviewGeometry.ShapeKey(box, new[] { 0.0, 0.5, 0, 0 }), s.Shape);
            Check.Equal("not carried kept", "x", back.NameNotCarried["2A3"]);
            Check.Equal("originals kept", 3, back.Originals.Count);
            Check.True("wall layers", back.HasWallLayers);
            ReviewContext only = new ReviewContext();
            only.Snapshots.Add(ReviewSnapshot.Of("1", "L", box, null));
            ReviewContext onlyBack = ReviewContext.Decode(only.Encode());
            Check.True("reopen-only context has no wall layers", onlyBack != null && !onlyBack.HasWallLayers && onlyBack.Snapshots.Count == 1);
        }

        private static void VersionOne()
        {
            // A version-1 context as C3 wrote it: with and without the names-not-carried tail, no snapshot data.
            ReviewContext context = SampleContext();
            List<KeyValuePair<int, object>> v1 = context.Encode();
            v1[0] = new KeyValuePair<int, object>(70, (short)1);
            v1.RemoveRange(v1.Count - 2, 2);
            ReviewContext back = ReviewContext.Decode(v1);
            Check.True("v1 without tail decodes", back != null && back.Snapshots.Count == 0 && back.Originals.Count == 3);
            context.NameNotCarried["2A3"] = "sh";
            List<KeyValuePair<int, object>> v1b = context.Encode();
            v1b[0] = new KeyValuePair<int, object>(70, (short)1);
            v1b.RemoveRange(v1b.Count - 1, 1);
            ReviewContext back2 = ReviewContext.Decode(v1b);
            Check.True("v1 with the tail decodes", back2 != null && back2.Snapshots.Count == 0 && back2.NameNotCarried["2A3"] == "sh");
        }

        private static void RoomXData()
        {
            DraftRoom room = ReviewReopen.DraftFromRoomXData("4C", new object[] { "HVACAI_ROOM", "R7", "shaft", "HKT", 1.96 });
            Check.Equal("fields", "4C R7 shaft HKT", room.Key + " " + room.Id + " " + room.Kind + " " + room.Name);
            Check.True("reopened, user source", room.Reopened && room.Source == DraftRoom.SourceUser);
            Check.True("the mark is copied", room.Copy().Reopened);
            DraftRoom plain = ReviewReopen.DraftFromRoomXData("4D", new object[] { "HVACAI_ROOM", "R8", "weird", "Phòng" });
            Check.Equal("unknown kind is a room", "room", plain.Kind);
            Check.True("too short", ReviewReopen.DraftFromRoomXData("4E", new object[] { "HVACAI_ROOM", "R9" }) == null);
        }

        private static void LoadRecompute()
        {
            double[][] a = Box(0, 0, 4.9, 6), b = Box(0, 0, 5.9, 6);
            string ka = ReviewGeometry.ShapeKey(a, null), kb = ReviewGeometry.ShapeKey(b, null);
            Check.Near("same shape keeps the kW (even when it differs from the formula)", 7.7,
                ReviewReopen.RecomputeLoadKw(ka, ka, 29.4, 150, true, 1.1, 7.7));
            Check.Near("changed shape recomputes", LoadCore.Compute(35.4, 150, true, 1.1),
                ReviewReopen.RecomputeLoadKw(ka, kb, 35.4, 150, true, 1.1, 7.7));
            Check.Near("not cooled stays 0", 0, ReviewReopen.RecomputeLoadKw(ka, kb, 35.4, 0, false, 1.1, 0));
        }

        private static void ReopenedNotErased()
        {
            List<string> kept = ReviewReopen.WithoutReopened(new[] { "1A", "1B", "1C", "1D" }, h => h, new HashSet<string> { "1B", "1D" });
            Check.True("only the others stay", kept.Count == 2 && kept[0] == "1A" && kept[1] == "1C");
            Check.True("no reopened set", ReviewReopen.WithoutReopened(new[] { "1A" }, h => h, null).Count == 1);
        }

        private static void OldLabelAndNote()
        {
            double[][] room = Box(0, 0, 0.004, 0.004);
            List<double[]> labels = new List<double[]> { new[] { 20.0, 20.0 }, new[] { 2.5, 1.5 }, new[] { 40.0, 0.0 } };
            Check.True("nearest label to the old outline", ReviewReopen.NearestLabelIndex(labels, room) == 1);
            Check.True("no label", ReviewReopen.NearestLabelIndex(new List<double[]>(), room) == -1);
            List<double[]> far = new List<double[]> { new[] { 20.0, 20.0 }, new[] { 40.0, 0.0 } };
            Check.True("a far label of the same id is another room's", ReviewReopen.NearestLabelIndex(far, room) == -1);
            List<double[]> edge = new List<double[]> { new[] { 30.0, 2.0 }, new[] { 4.9, 2.0 } };
            Check.True("a label just outside the outline (within a quarter of its size) counts", ReviewReopen.NearestLabelIndex(edge, room) == 1);
            Check.True("no outline: no label", ReviewReopen.NearestLabelIndex(labels, null) == -1);
            Check.True("same kW: no note", ReviewReopen.LoadChangeMessage("Bedroom", "R1", 7.7, 7.7) == null);
            Check.True("changed kW note", ReviewReopen.LoadChangeMessage("Bedroom", "R1", 7.7, 9.5)
                == "Room Bedroom: load changed 7.7 -> 9.5 kW; check its indoor units.");
            Check.True("id when no name", ReviewReopen.LoadChangeMessage("", "R1", 1, 2).StartsWith("Room R1:", System.StringComparison.Ordinal));
        }

        private static void ContextBroken()
        {
            List<KeyValuePair<int, object>> values = SampleContext().Encode();
            Check.True("null", ReviewContext.Decode(null) == null);
            Check.True("empty", ReviewContext.Decode(new List<KeyValuePair<int, object>>()) == null);
            List<KeyValuePair<int, object>> other = new List<KeyValuePair<int, object>>(values);
            other[0] = new KeyValuePair<int, object>(70, (short)3);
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
        // right room as written, U1 a user outline. A split line cut the right room in two. Since the decision of 30/11 the renamed R3
        // (outline and kind as written) is not kept: its name goes to the left room found again, which holds its inner point.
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
            Check.Equal("kept: the user outline", "U1", Ids(plan.Kept));
            Check.Equal("replaced: the rows as written", "R1 R2 R4", Ids(plan.Replaced));
            Check.Equal("carried: the renamed left room", "R3", CarriedIds(plan));
            Check.Equal("carried with the user's name, the kind and outline found again", "Phòng A room 29.4",
                plan.Carried[0].Room.Name + " " + plan.Carried[0].Room.Kind + " " + plan.Carried[0].Room.AreaM2.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Check.Equal("added: the shafts again and the two halves", "R1 R2 R4 R5", Ids(plan.Added));
            Check.Equal("nothing left out: the left room found again took the name", "", Ids(plan.Overlapping));
            Check.Near("first half 14.4 m2", 14.4, plan.Added[2].AreaM2);
            Check.Equal("the X mark goes with the new draft", (bool?)false, plan.Added[0].XMark);
            Check.Contains("summary", plan.Summary(), "kept 1 rows you added or changed, replaced 3 rows with 4 found again, carried 1 names to rooms found again");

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

        private static string CarriedIds(RecomputePlan plan)
        {
            List<string> ids = new List<string>();
            foreach (ReviewCarry carry in plan.Carried)
                ids.Add(carry.Row.Id + (carry.Row.Id == carry.Room.Id ? "" : "->" + carry.Room.Id));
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
            Check.Equal("its point, new id, name, kind", "1000 2000 101 Kho room", add.X + " " + add.Y + " " + add.NewId + " " + add.Name + " " + add.RoomKind);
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

        // ---- decisions of 30/11 (follow-up of C3): a renamed row's name carried by "Recompute from walls", and the overlap flag.
        // Expected values are worked out by hand from the rules in ReviewCore.cs (OverlapMinM2 0.5, OverlapMinShare 0.02, CarryNameEdgeMm 100).

        private static double[][] Shift(double[][] polygon, double dx, double dy)
        {
            double[][] moved = new double[polygon.Length][];
            for (int i = 0; i < polygon.Length; i++)
                moved[i] = new[] { polygon[i][0] + dx, polygon[i][1] + dy };
            return moved;
        }

        private static double[][] Reversed(double[][] polygon)
        {
            double[][] copy = (double[][])polygon.Clone();
            Array.Reverse(copy);
            return copy;
        }

        private static void OverlapArea()
        {
            double[][] a = Box(0, 0, 4, 3);
            Check.Near("the same outline: its whole area", 12e6, ReviewGeometry.OverlapMm2(a, Box(0, 0, 4, 3)), 1);
            Check.Near("half over: 2 x 3 m", 6e6, ReviewGeometry.OverlapMm2(a, Box(2000, 0, 4, 3)), 1);
            Check.Near("either order", 6e6, ReviewGeometry.OverlapMm2(Box(2000, 0, 4, 3), a), 1);
            Check.Near("either direction of the vertices", 6e6, ReviewGeometry.OverlapMm2(Reversed(a), Box(2000, 0, 4, 3)), 1);
            Check.Near("touching along a side: 0", 0, ReviewGeometry.OverlapMm2(a, Box(4000, 0, 4, 3)), 1e-6);
            Check.Near("touching along part of a side: 0", 0, ReviewGeometry.OverlapMm2(a, Box(4000, 1000, 2, 1)), 1e-6);
            Check.Near("touching at a corner: 0", 0, ReviewGeometry.OverlapMm2(a, Box(4000, 3000, 1, 1)), 1e-6);
            Check.Near("apart: 0", 0, ReviewGeometry.OverlapMm2(a, Box(9000, 0, 1, 1)), 1e-6);
            Check.Near("one inside the other: the smaller", 1e6, ReviewGeometry.OverlapMm2(Box(0, 0, 10, 10), Box(2000, 2000, 1, 1)), 1);
            Check.Near("inside, sharing part of a side", 4e6, ReviewGeometry.OverlapMm2(a, Box(1000, 0, 2, 2)), 1);
            Check.Near("a cross: the middle square", 1e6, ReviewGeometry.OverlapMm2(Box(0, 1000, 3, 1), Box(1000, 0, 1, 3)), 1);
            double[][] l = { new[] { 0.0, 0 }, new[] { 6000.0, 0 }, new[] { 6000.0, 2000 }, new[] { 2000.0, 2000 }, new[] { 2000.0, 6000 }, new[] { 0.0, 6000 } };
            Check.Near("an L and a box in its corner: 0", 0, ReviewGeometry.OverlapMm2(l, Box(2000, 2000, 4, 4)), 1e-6);
            Check.Near("an L and a box over its bend: 3 + 2 m2", 5e6, ReviewGeometry.OverlapMm2(l, Box(1000, 1000, 3, 3)), 1);
            Check.Near("at drawing coordinates in the millions", 6e6, ReviewGeometry.OverlapMm2(Shift(a, 4.2e6, 3.1e6), Shift(Box(2000, 0, 4, 3), 4.2e6, 3.1e6)), 1);
            Check.Near("no outline: 0", 0, ReviewGeometry.OverlapMm2(null, a), 0);
            Check.Near("distance to the outline", 500, ReviewGeometry.DistanceToOutline(a, 2000, 500), 1e-9);
            Check.Near("distance from outside", 1000, ReviewGeometry.DistanceToOutline(a, 5000, 1500), 1e-9);

            double overlap;
            Check.True("3 m2 of two 12 m2 rooms counts", ReviewGeometry.SignificantOverlap(a, Box(3000, 0, 4, 3), out overlap) && Math.Abs(overlap - 3) < 1e-6,
                overlap.ToString());
            Check.False("a 40 mm sliver along 10 m (0.4 m2) does not count", ReviewGeometry.SignificantOverlap(Box(0, 0, 10, 10), Box(9960, 0, 10, 10), out overlap));
            Check.False("2 m2 of two 400 m2 rooms (0.5 %) does not count", ReviewGeometry.SignificantOverlap(Box(0, 0, 20, 20), Box(19900, 0, 20, 20), out overlap));
            Check.False("0.4 m2 of two 1 m2 shafts (under 0.5 m2) does not count", ReviewGeometry.SignificantOverlap(Box(0, 0, 1, 1), Box(600, 0, 1, 1), out overlap));
            Check.True("0.6 m2 of two 1.2 m2 shafts counts", ReviewGeometry.SignificantOverlap(Box(0, 0, 1.2, 1), Box(600, 0, 1.2, 1), out overlap));
            Check.False("touching rooms do not count", ReviewGeometry.SignificantOverlap(a, Box(4000, 0, 4, 3), out overlap));
        }

        private static void OverlapFlag()
        {
            ReviewModel model = new ReviewModel();
            model.Sync(new[]
            {
                new DraftRoom { Key = "1", Id = "R1", Name = "A", Polygon = Box(0, 0, 4, 3) },
                new DraftRoom { Key = "2", Id = "R2", Name = "B", Polygon = Box(3000, 0, 4, 3) },
                new DraftRoom { Key = "3", Id = "R3", Name = "C", Polygon = Box(7000, 0, 4, 3) },
                new DraftRoom { Key = "4", Id = "R4", Name = "D", Polygon = Box(0, 10000, 10, 10) },
                new DraftRoom { Key = "5", Id = "R5", Name = "E", Polygon = Box(9960, 10000, 10, 10) },
                new DraftRoom { Key = "6", Id = "R6", Kind = "shaft", Polygon = Box(2000, 4000, 1, 1) }
            });
            Check.Equal("both rows that overlap are flagged: R1", ReviewFlags.OverlapsPrefix + "R2", model.FlagTextOf(model.Find("R1")));
            Check.Equal("and R2", ReviewFlags.OverlapsPrefix + "R1", model.FlagTextOf(model.Find("R2")));
            Check.Equal("touching R2 is no overlap", "", model.FlagTextOf(model.Find("R3")));
            Check.Equal("a sliver along a wall is no overlap", "", model.FlagTextOf(model.Find("R4")) + model.FlagTextOf(model.Find("R5")));
            Check.Equal("the per-row flags know nothing of the other rows", "", ReviewModel.FlagText(model.Find("R1")));

            model.Sync(new[]
            {
                new DraftRoom { Key = "1", Id = "R1", Name = "A", Polygon = Box(0, 0, 10, 6) },
                new DraftRoom { Key = "2", Id = "R2", Name = "B", Polygon = Box(3000, 0, 4, 3) },
                new DraftRoom { Key = "3", Id = "U1", Polygon = Box(8000, 0, 4, 3) }
            });
            Check.Equal("a row over two others lists both", ReviewFlags.OverlapsPrefix + "R2, U1", model.FlagTextOf(model.Find("R1")));
            Check.Equal("after the other flags", "chưa có tên; " + ReviewFlags.OverlapsPrefix + "R1", model.FlagTextOf(model.Find("U1")));
            string error;
            model.Apply(model.Plan(new ReviewOp { Op = "delete", Id = "R2" }, out error));
            Check.Equal("a change is seen at once (deleted R2)", ReviewFlags.OverlapsPrefix + "U1", model.FlagTextOf(model.Find("R1")));
            model.Apply(model.Plan(new ReviewOp { Op = "move_vertex", Id = "U1", Index = 0, X = 10000, Y = 0 }, out error));
            model.Apply(model.Plan(new ReviewOp { Op = "move_vertex", Id = "U1", Index = 3, X = 10000, Y = 3000 }, out error));
            Check.Equal("U1 moved off R1: no flag", "", model.FlagTextOf(model.Find("R1")));
        }

        private static void CarryName()
        {
            // R1 as written (no name), renamed "Kho" by the user; the same room is found again, and a room beside it.
            ReviewContext context = new ReviewContext();
            context.AddOriginal("K1", Found("R1", Box(0, 0, 5, 4)));
            DraftRoom row = Auto("R1", Box(0, 0, 5, 4), "room", "", "K1", context);
            row.Name = "Kho";
            Check.True("renamed only", ReviewContext.RenamedOnly(row, context.Original("K1")));
            RecomputePlan plan = ReviewMerge.Plan(new[] { row }, context,
                new List<RoomItem> { Found("R1", Box(0, 0, 5, 4)), Found("R2", Box(5200, 0, 3, 4)) });
            Check.Equal("carried, not kept", "R1|", CarriedIds(plan) + "|" + Ids(plan.Kept));
            Check.Equal("the room beside it is added", "R2", Ids(plan.Added));
            Check.Equal("nothing flagged", 0, plan.NotCarried.Count + plan.PartlyOverlapping.Count);
            List<string> names;
            List<RoomItem> write = plan.ToWrite(out names);
            Check.Equal("written: the added room, then the carried one", "R2 R1", Ids(write));
            Check.Equal("the carried one is recorded with the name Python gave it", "(null)|", (names[0] ?? "(null)") + "|" + names[1]);
            ReviewContext next = new ReviewContext();
            next.AddOriginal("K9", write[1], names[1]);
            DraftRoom again = Auto("R1", write[1].Polygon, "room", "Kho", "K9", next);
            Check.True("so at the next recompute the row still counts as renamed", ReviewContext.RenamedOnly(again, next.Original("K9")));

            // A split line cut the room in two: the half that holds the row's inner point (its centroid, 2500, 2000) takes the name and the
            // row's id; the other half's Python id R1 is the row's, so it gets the first free R<n>.
            plan = ReviewMerge.Plan(new[] { row }, context, new List<RoomItem> { Found("R1", Box(0, 0, 2, 4)), Found("R2", Box(2000, 0, 3, 4)) });
            Check.Equal("carried to the half around the inner point", "R1 Kho 12", CarriedIds(plan) + " " + plan.Carried[0].Room.Name + " "
                + plan.Carried[0].Room.AreaM2.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Check.Near("its outline is the one found again", 2000, plan.Carried[0].Room.Polygon[0][0]);
            Check.Equal("the other half is added with a free id", "R2", Ids(plan.Added));
            Check.Near("that is the left half", 0, plan.Added[0].Polygon[0][0]);

            // The inner point is the label point while it lies inside the outline.
            DraftRoom labelled = row.Copy();
            labelled.LabelPoint = new[] { 4500.0, 3500 };
            plan = ReviewMerge.Plan(new[] { labelled }, context, new List<RoomItem> { Found("R1", Box(0, 0, 4, 4)), Found("R2", Box(4000, 0, 1, 4)) });
            Check.Near("the label point decides (the narrow half)", 4000, plan.Carried.Count == 1 ? plan.Carried[0].Room.Polygon[0][0] : -1);

            // A shaft renamed (still a shaft) is carried as a shaft, with the X mark found again.
            context.AddOriginal("K2", Found("R7", Box(9000, 0, 1.4, 1.4), "shaft", "", false));
            DraftRoom shaft = Auto("R7", Box(9000, 0, 1.4, 1.4), "shaft", "", "K2", context);
            shaft.Name = "HKT";
            plan = ReviewMerge.Plan(new[] { shaft }, context, new List<RoomItem> { Found("R1", Box(9000, 0, 1.4, 1.4), "shaft", "", true) });
            Check.Equal("a renamed shaft keeps its id and name", "R7 HKT shaft True", CarriedIds(plan) + " " + plan.Carried[0].Room.Name + " "
                + plan.Carried[0].Room.Kind + " " + plan.Carried[0].Room.XMark);
        }

        private static void CarryRefused()
        {
            ReviewContext context = new ReviewContext();
            context.AddOriginal("K1", Found("R1", Box(0, 0, 5, 4)));
            DraftRoom row = Auto("R1", Box(0, 0, 5, 4), "room", "", "K1", context);
            row.Name = "Kho";

            // A split line 50 mm from the inner point (2500, 2000): which side is a guess.
            RecomputePlan plan = ReviewMerge.Plan(new[] { row }, context,
                new List<RoomItem> { Found("R1", Box(0, 0, 2.45, 4)), Found("R2", Box(2450, 0, 2.55, 4)) });
            Check.Equal("on a new wall: kept and listed", "R1 R1 ", Ids(plan.Kept) + " " + Ids(plan.NotCarried) + " " + CarriedIds(plan));
            Check.Equal("both halves lie on the kept row: left out as before", "R1 R2", Ids(plan.Overlapping));
            Check.Contains("summary", plan.Summary(), "1 names could not be carried (rows kept, flagged)");
            plan = ReviewMerge.Plan(new[] { row }, context, new List<RoomItem> { Found("R1", Box(0, 0, 2.39, 4)), Found("R2", Box(2390, 0, 2.61, 4)) });
            Check.Equal("110 mm away it is carried", "R1", CarriedIds(plan));

            // Found nowhere (the room is not found again).
            plan = ReviewMerge.Plan(new[] { row }, context, new List<RoomItem> { Found("R1", Box(10000, 0, 3, 3)) });
            Check.Equal("in no room found again: kept and listed", "R1 R1", Ids(plan.Kept) + " " + Ids(plan.NotCarried));
            Check.Equal("the other room is added", "R2", Ids(plan.Added));

            // Two renamed rows whose wall was removed: one room found again holds both inner points.
            context.AddOriginal("K2", Found("R2", Box(5000, 0, 3, 4)));
            DraftRoom second = Auto("R2", Box(5000, 0, 3, 4), "room", "", "K2", context);
            second.Name = "Văn phòng";
            plan = ReviewMerge.Plan(new[] { row, second }, context, new List<RoomItem> { Found("R1", Box(0, 0, 8, 4)) });
            Check.Equal("two names for one room: neither carried", "R1 R2|R1 R2|", Ids(plan.Kept) + "|" + Ids(plan.NotCarried) + "|" + CarriedIds(plan));
            Check.Equal("the merged room lies on them: left out", "R1", Ids(plan.Overlapping));

            // Renamed and set to a shaft (set_type changes the kind): changed, kept as before, not listed.
            DraftRoom typed = row.Copy();
            typed.Kind = "shaft";
            Check.False("kind changed: not renamed only", ReviewContext.RenamedOnly(typed, context.Original("K1")));
            plan = ReviewMerge.Plan(new[] { typed }, context, new List<RoomItem> { Found("R1", Box(0, 0, 5, 4)) });
            Check.Equal("kept, not listed as a name not carried", "R1|", Ids(plan.Kept) + "|" + Ids(plan.NotCarried));

            // Renamed with a moved vertex: changed outline, kept as before.
            DraftRoom moved = row.Copy();
            moved.Polygon = Box(0, 0, 5, 4.2);
            Check.False("outline changed: not renamed only", ReviewContext.RenamedOnly(moved, context.Original("K1")));
            Check.False("not renamed at all: not renamed only", ReviewContext.RenamedOnly(Auto("R1", Box(0, 0, 5, 4), "room", "", "K1", context), context.Original("K1")));
            Check.False("no record: not renamed only", ReviewContext.RenamedOnly(row, null));

            // The single room found again also holds a user outline that stays: no name goes to it, both rows stay.
            DraftRoom user = new DraftRoom { Key = "U", Id = "U1", Source = DraftRoom.SourceUser, Polygon = Box(500, 500, 1, 1) };
            plan = ReviewMerge.Plan(new[] { row, user }, context, new List<RoomItem> { Found("R1", Box(0, 0, 5, 4)) });
            Check.Equal("a room found again on a kept row takes no name", "R1 U1|R1|", Ids(plan.Kept) + "|" + Ids(plan.NotCarried) + "|" + CarriedIds(plan));

            // The flag in the window: shown while the outline is the one of the recompute.
            ReviewModel model = new ReviewModel();
            model.NameNotCarried["k1"] = ReviewGeometry.ShapeKey(row.Polygon, row.Bulges);
            model.Sync(new[] { row });
            Check.Equal("flagged (key case does not matter)", ReviewFlags.NameNotCarried, model.FlagTextOf(model.Find("R1")));
            string error;
            model.Apply(model.Plan(new ReviewOp { Op = "move_vertex", Id = "R1", Index = 2, X = 5000, Y = 4500 }, out error));
            Check.Equal("the user changed the outline: no flag", "", model.FlagTextOf(model.Find("R1")));
        }

        private static void PartialOverlap()
        {
            // U1 (a user outline, 4000..7000) stays; R1 found again (0..5000) overlaps it by 1 x 4 m but neither holds the other's inner
            // point, so R1 is added and both are flagged; R2 (5000..8000) has its inner point (6500, 2000) inside U1: left out as before.
            ReviewContext context = new ReviewContext();
            DraftRoom user = new DraftRoom { Key = "U", Id = "U1", Name = "Kho", Source = DraftRoom.SourceUser, Polygon = Box(4000, 0, 3, 4) };
            RecomputePlan plan = ReviewMerge.Plan(new[] { user }, context, new List<RoomItem> { Found("R1", Box(0, 0, 5, 4)), Found("R2", Box(5000, 0, 3, 4)) });
            Check.Equal("the partly overlapping room is still added", "R1", Ids(plan.Added));
            Check.Equal("the one on the kept row is left out", "R2", Ids(plan.Overlapping));
            Check.Equal("the pair is listed", "R1>U1", plan.PartlyOverlapping.Count == 1 ? plan.PartlyOverlapping[0][0] + ">" + plan.PartlyOverlapping[0][1] : "");
            Check.Contains("summary", plan.Summary(), "1 found again partly overlap a kept row (flagged)");

            ReviewModel model = new ReviewModel();
            model.Sync(new[] { user, DraftRoom.FromRoom(plan.Added[0], DraftRoom.SourceAuto) });
            Check.Contains("the new row is flagged", model.FlagTextOf(model.Find("R1")), ReviewFlags.OverlapsPrefix + "U1");
            Check.Equal("and the kept row", ReviewFlags.OverlapsPrefix + "R1", model.FlagTextOf(model.Find("U1")));

            DraftRoom beside = new DraftRoom { Key = "U", Id = "U1", Source = DraftRoom.SourceUser, Polygon = Box(5000, 0, 3, 4) };
            plan = ReviewMerge.Plan(new[] { beside }, context, new List<RoomItem> { Found("R1", Box(0, 0, 5, 4)) });
            Check.Equal("touching a kept row: added, not listed", "R1|0", Ids(plan.Added) + "|" + plan.PartlyOverlapping.Count);
        }

        private static void ContextNotCarried()
        {
            ReviewContext context = SampleContext();
            int plain = context.Encode().Count;
            Check.Equal("without names not carried the section is only its zero count", plain, ReviewContext.Decode(context.Encode()).Encode().Count);
            context.NameNotCarried["2A3"] = "4:00000000000000ab";
            List<KeyValuePair<int, object>> values = context.Encode();
            Check.Equal("a handle / shape pair more (version 2 always writes the count)", plain + 2, values.Count);
            ReviewContext back = ReviewContext.Decode(values);
            Check.True("decoded", back != null && back.Originals.Count == 3);
            string shape;
            Check.True("read back, handle case-insensitive", back.NameNotCarried.TryGetValue("2a3", out shape) && shape == "4:00000000000000ab");
            Check.True("cut inside the section", ReviewContext.Decode(values.GetRange(0, values.Count - 2)) == null);
            Check.Equal("a C3 context reads with none", 0, ReviewContext.Decode(SampleContext().Encode()).NameNotCarried.Count);
        }
    }
}
