using System;
using System.Collections.Generic;
using System.Globalization;
using HvacAiCadAddin.Review;
using HvacAiCadAddin.Rooms;
using PipeCoreTests;

namespace RoomsCoreTests
{
    // Tests of cad_addin/src/ReviewCore.cs (phase C1 of docs/SIZING_REVIEW_PLAN.md): the draft rooms of the review window, their
    // flags, the planned edits, the result of Commit and the test-mode script. Expected values are worked out by hand from the
    // plane geometry and from the thresholds written in the plan, not copied from a run.
    internal static class ReviewTests
    {
        private static readonly double[][] Rect4x3 = { new[] { 0.0, 0 }, new[] { 4000.0, 0 }, new[] { 4000.0, 3000 }, new[] { 0.0, 3000 } };

        private static DraftRoom Room(string id, string name, double[][] polygon, string kind = "room", double labelArea = 0, string key = null)
        {
            return new DraftRoom { Key = key ?? "K" + id, Id = id, Kind = kind, Name = name, Polygon = polygon, LabelAreaM2 = labelArea };
        }

        // A w x h m rectangle at (x, y) mm.
        private static double[][] Box(double x, double y, double widthM, double heightM)
        {
            double w = widthM * 1000, h = heightM * 1000;
            return new[] { new[] { x, y }, new[] { x + w, y }, new[] { x + w, y + h }, new[] { x, y + h } };
        }

        private static ReviewModel Model(params DraftRoom[] rooms)
        {
            ReviewModel model = new ReviewModel();
            model.Sync(rooms);
            return model;
        }

        public static void Run()
        {
            Check.Case("review: areas", Areas);
            Check.Case("review: area of arcs", ArcAreas);
            Check.Case("review: containment, self crossing, interior point", Geometry);
            Check.Case("review: sync keeps ids, names untagged and duplicate outlines", Sync);
            Check.Case("review: flags and their thresholds", Flags);
            Check.Case("review: planning the edits", Planning);
            Check.Case("review: edits change the rows", Applying);
            Check.Case("review: summary", Summary);
            Check.Case("review: commit", Commit);
            Check.Case("review: commit without edits equals the rooms python found", CommitEqualsPython);
            Check.Case("review: refreshing from the drawing", Refresh);
            Check.Case("review: test script", Script);
            Check.Case("review: a scripted session end to end", Session);
            Check.Case("review: settings", Settings);
            Check.Case("floors: text numbers and MText codes", FloorText);
            Check.Case("floors: side by side along X are not interleaved", FloorsAlongX);
            Check.Case("floors: stacked along Y, top first", FloorsAlongY);
            Check.Case("floors: the gap with and without frames", FloorGap);
            Check.Case("floors: frame numbers, none, duplicates", FloorFrameNumbers);
            Check.Case("floors: more than 99 rooms on a floor", ManyRooms);
            Check.Case("floors: a new draft gets the next free number of its floor and sits among its neighbours", NewDraft);
            Check.Case("floors: commit renumbers per floor and skips ids that stay", CommitRenumber);
            Check.Case("floors: the floor gap is remembered", FloorGapSettings);
            Check.Case("floors: recompute gives a found room a free floor id when a kept row has its id", RecomputeFreeId);
            Check.Case("floors O5: the floor number committed ids show", FloorFromIds);
            Check.Case("floors O5: HVACROOMS floor by floor without frames (committed rooms are context)", FloorByFloorRuns);
            Check.Case("floors O5: committed context with frames", CommittedWithFrames);
            Check.Case("floors O5: legacy R<n> committed rooms", CommittedLegacy);
            Check.Case("floors O5: the review sees the committed rooms (list floors, new draft ids, commit)", ReviewWithCommitted);
            Check.Case("floors O5: unit ids of a reopened room when two rooms share its old id", UnitRemap);
        }

        // Committed rooms: a row of n boxes like Row(), with ids first..first+n-1 (or the given ids).
        private static List<CommittedRoom> CommittedRow(double x, double y, params string[] ids)
        {
            List<CommittedRoom> rooms = new List<CommittedRoom>();
            for (int i = 0; i < ids.Length; i++)
                rooms.Add(new CommittedRoom { Id = ids[i], Polygon = Box(x + i * 2500, y, 2, 2) });
            return rooms;
        }

        private static string[] Ids(int floor, int first, int count)
        {
            string[] ids = new string[count];
            for (int i = 0; i < count; i++)
                ids[i] = RoomOrder.FormatId(floor, first + i, 2);
            return ids;
        }

        private static void FloorFromIds()
        {
            Check.Equal("101..110: floor 1", 1, RoomOrder.FloorFromIds(Ids(1, 1, 10)));
            Check.Equal("1001..1010: floor 10 (2 digits win a tie under 100 ids)", 10, RoomOrder.FloorFromIds(new[] { "1001", "1002", "1003", "1010" }));
            List<string> big = new List<string>();
            for (int i = 1; i <= 120; i++)
                big.Add(RoomOrder.FormatId(1, i, 3));
            Check.Equal("1001..1120 (a floor of 120 rooms): floor 1", 1, RoomOrder.FloorFromIds(big));
            Check.Equal("legacy R ids: none", -1, RoomOrder.FloorFromIds(new[] { "R1", "R2" }));
            Check.Equal("2 of 5 is not most: none", -1, RoomOrder.FloorFromIds(new[] { "101", "102", "R1", "R2", "R3" }));
            Check.Equal("2 of 3: floor 2", 2, RoomOrder.FloorFromIds(new[] { "201", "202", "R1" }));
            Check.Equal("a leading zero is no floor", -1, RoomOrder.FloorFromIds(new[] { "012", "013" }));
            Check.Equal("nothing", -1, RoomOrder.FloorFromIds(new string[0]));
        }

        private static void FloorByFloorRuns()
        {
            // Run 1 committed floor 1 (101..110, one row). Run 2 finds only floor 2, 60 m to the right: it is floor 2, not floor 1 again.
            List<CommittedRoom> floor1 = CommittedRow(0, 0, Ids(1, 1, 10));
            List<RoomItem> rooms = Row(10, 60000, 0);
            FloorLayout layout = RoomOrder.AssignRoomIds(rooms, null, 4000, floor1);
            Check.Equal("run 2 gives 201..210", string.Join(" ", Ids(2, 1, 10)), IdsAndX(rooms));
            Check.Equal("two floors in the layout (the committed one is context)", 2, layout.FloorNumbers.Length);
            Check.Equal("the committed floor keeps 1 by its ids", "1 True", layout.FloorNumbers[0] + " " + layout.FloorFromIds[0]);
            Check.Equal("context rooms are not listed", 10, layout.Order.Length);
            Check.Equal("their floor is known", 0, layout.CommittedFloorIndex[0]);
            // Floor 2 drawn to the LEFT of floor 1: floor 1 still keeps 1, the new floor takes the next free number.
            rooms = Row(3, -60000, 0);
            RoomOrder.AssignRoomIds(rooms, null, 4000, floor1);
            Check.Equal("left of floor 1: 201..203", "201 202 203", IdsAndX(rooms));
            // Stacked below floor 1 (same X): 201.
            rooms = Row(2, 0, -100000);
            RoomOrder.AssignRoomIds(rooms, null, 4000, floor1);
            Check.Equal("below: 201 202", "201 202", IdsAndX(rooms));
            // Quick Yes/No path: new rooms that chain to floor 1 (0.5 m past its last room, outside the replaced area) never repeat its ids.
            rooms = Row(2, 25000, 0);
            RoomOrder.AssignRoomIds(rooms, null, 4000, floor1);
            Check.Equal("same floor: 111 112, no duplicate", "111 112", IdsAndX(rooms));
            List<CommittedRoom> gaps = CommittedRow(0, 0, "101", "102", "104");
            rooms = Row(2, 7500, 0);
            RoomOrder.AssignRoomIds(rooms, null, 4000, gaps);
            Check.Equal("free numbers between the committed ones", "103 105", IdsAndX(rooms));
            // A label without an outline only takes its id.
            List<CommittedRoom> labelOnly = new List<CommittedRoom> { new CommittedRoom { Id = "101" } };
            rooms = Row(2, 0, 0);
            layout = RoomOrder.AssignRoomIds(rooms, null, 4000, labelOnly);
            Check.Equal("a lone label's id is skipped", "102 103", IdsAndX(rooms));
            Check.Equal("and adds no floor", 1, layout.FloorNumbers.Length);
            // Two committed floors both carrying floor-1 ids (the old bug: floor 2 committed as 111..120): the left one keeps 1, the
            // other is numbered by its place (2, warned), a new floor further right is 3.
            List<CommittedRoom> both = CommittedRow(0, 0, Ids(1, 1, 10));
            both.AddRange(CommittedRow(60000, 0, Ids(1, 11, 10)));
            rooms = Row(2, 120000, 0);
            layout = RoomOrder.AssignRoomIds(rooms, null, 4000, both);
            Check.Equal("a new floor after both: 301 302", "301 302", IdsAndX(rooms));
            Check.Equal("one warning", 1, layout.Warnings.Count);
            Check.Contains("it names the floor", layout.Warnings[0], "floor 1");
        }

        private static void CommittedWithFrames()
        {
            List<CommittedRoom> floor1 = CommittedRow(0, 0, Ids(1, 1, 3));
            // The new rooms lie in a frame "T3": 301...
            List<RoomItem> rooms = Row(2, 60000, 0);
            List<FloorFrame> frames = new List<FloorFrame> { new FloorFrame { Polygon = Box(59000, -1000, 10, 4), Text = "T3" } };
            RoomOrder.AssignRoomIds(rooms, frames, 4000, floor1);
            Check.Equal("the frame names the new floor", "301 302", IdsAndX(rooms));
            // A frame "T2" around the committed 1xx rooms wins over their ids; new rooms in that frame are floor 2, new rooms outside any
            // frame (far right) take the free number 1 and skip the ids 101..103 the committed rooms keep.
            frames = new List<FloorFrame> { new FloorFrame { Polygon = Box(-1000, -1000, 20, 4), Text = "T2" } };
            rooms = Row(1, 10000, 0);
            rooms.AddRange(Row(1, 80000, 0));
            FloorLayout layout = RoomOrder.AssignRoomIds(rooms, frames, 4000, floor1);
            Check.Equal("frame numbers win", "201 104", IdsAndX(rooms));
            Check.Equal("no warning", 0, layout.Warnings.Count);
        }

        private static void CommittedLegacy()
        {
            // Committed legacy rooms R1..R3 on the left: their floor is numbered by its place (1), a new floor on the right is 2.
            List<CommittedRoom> legacy = CommittedRow(0, 0, "R1", "R2", "R3");
            List<RoomItem> rooms = Row(2, 60000, 0);
            RoomOrder.AssignRoomIds(rooms, null, 4000, legacy);
            Check.Equal("new floor right of a legacy one: 201 202", "201 202", IdsAndX(rooms));
            rooms = Row(2, 7500, 0);
            RoomOrder.AssignRoomIds(rooms, null, 4000, legacy);
            Check.Equal("new rooms on the legacy floor: 101 102 (R ids never clash)", "101 102", IdsAndX(rooms));
        }

        private static void ReviewWithCommitted()
        {
            // Committed floor 1 (101..110) stays; the review holds a reopened room 60 m to the right that the old bug committed as 111.
            DraftRoom reopened = Room("111", "B", Box(60000, 0, 2, 2));
            reopened.Reopened = true;
            ReviewModel model = new ReviewModel { Committed = CommittedRow(0, 0, Ids(1, 1, 10)) };
            model.Sync(new[] { reopened });
            Check.Equal("the list shows it on floor 2", 2, model.Rooms[0].Floor);
            ReviewCommit commit = model.BuildCommit();
            Check.Equal("commit gives 201", "201", commit.Rooms[0].Id);
            Check.Equal("old to new", "111>201", string.Join(" ", System.Linq.Enumerable.Select(commit.IdMap, p => p.Key + ">" + p.Value)));
            // A new outline next to committed floor 1 (no row there) is on floor 1 and skips the committed ids and the row's own id.
            Check.Equal("new draft by floor 1", "112", model.NextIdFor(Box(25000, 0, 2, 2)));
            Check.Equal("new draft by the reopened room", "201", model.NextIdFor(Box(63000, 0, 2, 2)));
            Check.Equal("new draft far away: floor 3", "301", model.NextIdFor(Box(200000, 0, 2, 2)));
            // A row without an id read from the drawing (drawn by the user) next to floor 1 gets 1xx past the committed ids.
            DraftRoom drawn = Room(null, "", Box(25000, 0, 2, 2), key: "HD");
            drawn.Source = null;
            model.Sync(new[] { reopened, drawn });
            Check.Equal("the drawn draft gets 112 (111 is the reopened row's)", "HD", model.Find("112") == null ? "" : model.Find("112").Key);
            commit = model.BuildCommit();
            Check.Equal("commit: 111 (floor 1, now free) then 201", "111 201", string.Join(" ", System.Linq.Enumerable.Select(commit.Rooms, r => r.Id)));
            // Floor 3 reopened alone (nothing else committed): its ids keep it floor 3, nothing is renumbered.
            DraftRoom a = Room("301", "A", Box(0, 0, 2, 2)), b = Room("302", "B", Box(2500, 0, 2, 2));
            a.Reopened = b.Reopened = true;
            ReviewModel alone = Model(a, b);
            Check.Equal("floor 3 stays", "3 3", alone.Rooms[0].Floor + " " + alone.Rooms[1].Floor);
            Check.Equal("no id changes", 0, alone.BuildCommit().IdMap.Count);
            // Without context and without reopened ids, nothing changed from O1: the new rows are numbered by place.
            Check.Equal("plain model: floor 1", 1, Model(Room("R1", "A", Box(0, 0, 2, 2))).Rooms[0].Floor);
        }

        private static void UnitRemap()
        {
            // Two committed rooms carry R1 (two old HVACROOMS runs); the one at the origin was reopened and becomes 101.
            List<RoomIdChange> changes = new List<RoomIdChange>
            {
                new RoomIdChange { OldId = "R1", NewId = "101", OldPolygon = Box(0, 0, 4, 3), NewPolygon = Box(0, 0, 5, 3) }
            };
            HashSet<string> duplicated = new HashSet<string> { "R1" };
            Check.Equal("a unit inside the reopened room", "101", ReviewReopen.UnitRoomTarget("R1", new[] { 1000.0, 1000 }, changes, duplicated));
            Check.Equal("a unit inside the new outline only", "101", ReviewReopen.UnitRoomTarget("R1", new[] { 4500.0, 1000 }, changes, duplicated));
            Check.Equal("3 mm outside: still the room", "101", ReviewReopen.UnitRoomTarget("R1", new[] { 5003.0, 1000 }, changes, duplicated));
            Check.Equal("20 mm outside: not", null, ReviewReopen.UnitRoomTarget("R1", new[] { 5020.0, 1000 }, changes, duplicated));
            Check.Equal("a unit of the OTHER R1 keeps its id", null, ReviewReopen.UnitRoomTarget("R1", new[] { 50000.0, 1000 }, changes, duplicated));
            Check.Equal("no point: not remapped", null, ReviewReopen.UnitRoomTarget("R1", null, changes, duplicated));
            Check.Equal("a unique id: by id alone, as before", "101", ReviewReopen.UnitRoomTarget("R1", new[] { 50000.0, 1000 }, changes, new HashSet<string>()));
            Check.Equal("another id", null, ReviewReopen.UnitRoomTarget("R2", new[] { 1000.0, 1000 }, changes, duplicated));
            // Swapped ids (unique): each unit is mapped once.
            List<RoomIdChange> swap = new List<RoomIdChange>
            {
                new RoomIdChange { OldId = "101", NewId = "102" }, new RoomIdChange { OldId = "102", NewId = "101" }
            };
            Check.Equal("101 to 102", "102", ReviewReopen.UnitRoomTarget("101", null, swap, null));
            Check.Equal("102 to 101", "101", ReviewReopen.UnitRoomTarget("102", null, swap, null));
            // Both R1 rooms reopened and renumbered: each unit follows its own room.
            changes.Add(new RoomIdChange { OldId = "R1", NewId = "201", OldPolygon = Box(48000, 0, 4, 3), NewPolygon = Box(48000, 0, 4, 3) });
            Check.Equal("the first R1's unit", "101", ReviewReopen.UnitRoomTarget("R1", new[] { 1000.0, 1000 }, changes, duplicated));
            Check.Equal("the second R1's unit", "201", ReviewReopen.UnitRoomTarget("R1", new[] { 50000.0, 1000 }, changes, duplicated));
        }

        private static RoomItem Item(double[][] polygon)
        {
            return new RoomItem { Id = "R?", Kind = "room", Name = "", Polygon = polygon };
        }

        // A row of n boxes (2 x 2 m, 0.5 m apart) at (x, y), left to right.
        private static List<RoomItem> Row(int n, double x, double y)
        {
            List<RoomItem> items = new List<RoomItem>();
            for (int i = 0; i < n; i++)
                items.Add(Item(Box(x + i * 2500, y, 2, 2)));
            return items;
        }

        private static string IdsAndX(List<RoomItem> rooms)
        {
            List<string> parts = new List<string>();
            foreach (RoomItem room in rooms)
                parts.Add(room.Id);
            return string.Join(" ", parts);
        }

        private static void FloorText()
        {
            Check.Equal("T3", 3, RoomOrder.FirstInteger("T3"));
            Check.Equal("TẦNG 3", 3, RoomOrder.FirstInteger("TẦNG 3"));
            Check.Equal("3F", 3, RoomOrder.FirstInteger("3F"));
            Check.Equal("the first integer counts", 2, RoomOrder.FirstInteger("T2 (cao 3.6)"));
            Check.Equal("no digit", -1, RoomOrder.FirstInteger("MAI"));
            Check.Equal("zero is no floor", -1, RoomOrder.FirstInteger("T0"));
            Check.Equal("four digits are no floor", -1, RoomOrder.FirstInteger("2024"));
            Check.Equal("null", -1, RoomOrder.FirstInteger(null));
            Check.Equal("MText codes are dropped", "TẦNG 4 mái", RoomOrder.PlainMText("{\\fArial|b0|i0;TẦNG 4}\\P{\\H2.5x;mái}").Replace("  ", " ").Trim());
            Check.Equal("an escaped backslash stays", "a\\b", RoomOrder.PlainMText("a\\\\b"));
            Check.Equal("ids", "101 1001 207", RoomOrder.FormatId(1, 1, 2) + " " + RoomOrder.FormatId(1, 1, 3) + " " + RoomOrder.FormatId(2, 7, 2));
        }

        private static void FloorsAlongX()
        {
            // Two floors, 40 m apart along X (far more than the gap), their rooms listed in the order arch_rooms.py gives them: by
            // -y, so the rows of both floors interleave. Floor A has two rows of two rooms, floor B one row of three.
            List<RoomItem> rooms = new List<RoomItem>();
            rooms.AddRange(Row(3, 60000, 5000));     // B top
            rooms.AddRange(Row(2, 0, 5000));         // A top row
            rooms.AddRange(Row(2, 0, 0));            // A bottom row
            rooms[0].Name = "B1"; rooms[1].Name = "B2"; rooms[2].Name = "B3";
            rooms[3].Name = "A1"; rooms[4].Name = "A2"; rooms[5].Name = "A3"; rooms[6].Name = "A4";
            FloorLayout layout = RoomOrder.AssignRoomIds(rooms, null, RoomOrder.DefaultGapMm);
            List<string> text = new List<string>();
            foreach (RoomItem room in rooms)
                text.Add(room.Name + "=" + room.Id);
            Check.Equal("floor A (left) is floor 1: top row then bottom row, left to right; floor B is 2", "A1=101 A2=102 A3=103 A4=104 B1=201 B2=202 B3=203", string.Join(" ", text));
            Check.Equal("two floors", 2, layout.FloorNumbers.Length);
            Check.Equal("no warnings", 0, layout.Warnings.Count);
        }

        private static void FloorsAlongY()
        {
            // Floor 1 at y 0, floor 2 100 m above it (same X range): stacked, so the top one is first.
            List<RoomItem> rooms = new List<RoomItem>();
            rooms.AddRange(Row(2, 0, 0));
            rooms.AddRange(Row(2, 0, 100000));
            rooms[0].Name = "low1"; rooms[1].Name = "low2"; rooms[2].Name = "high1"; rooms[3].Name = "high2";
            RoomOrder.AssignRoomIds(rooms, null, RoomOrder.DefaultGapMm);
            List<string> text = new List<string>();
            foreach (RoomItem room in rooms)
                text.Add(room.Name + "=" + room.Id);
            Check.Equal("the upper floor is first", "high1=101 high2=102 low1=201 low2=202", string.Join(" ", text));
            // A grid: columns left to right, inside a column top to bottom.
            rooms = new List<RoomItem>();
            rooms.AddRange(Row(1, 0, 0)); rooms.AddRange(Row(1, 0, 100000)); rooms.AddRange(Row(1, 50000, 0)); rooms.AddRange(Row(1, 50000, 100000));
            rooms[0].Name = "L-low"; rooms[1].Name = "L-high"; rooms[2].Name = "R-low"; rooms[3].Name = "R-high";
            RoomOrder.AssignRoomIds(rooms, null, RoomOrder.DefaultGapMm);
            text.Clear();
            foreach (RoomItem room in rooms)
                text.Add(room.Name + "=" + room.Id);
            Check.Equal("left column top to bottom, then the right one", "L-high=101 L-low=201 R-high=301 R-low=401", string.Join(" ", text));
        }

        private static void FloorGap()
        {
            // Two groups 3 m apart: one floor by the 4 m gap, two floors with a 2 m gap, and two floors when frames say so.
            List<RoomItem> rooms = new List<RoomItem>();
            rooms.AddRange(Row(2, 0, 0));
            rooms.AddRange(Row(2, 5000 + 3000, 0));   // the first group ends at x = 4500 + 2000... 
            FloorLayout layout = RoomOrder.AssignRoomIds(rooms, null, 4000);
            Check.Equal("boxes 3.5 m apart chain into one floor with the 4 m gap", 1, layout.FloorNumbers.Length);
            Check.Equal("ids 101..104", "101 102 103 104", IdsAndX(rooms));
            rooms = new List<RoomItem>();
            rooms.AddRange(Row(2, 0, 0));
            rooms.AddRange(Row(2, 8000, 0));
            layout = RoomOrder.AssignRoomIds(rooms, null, 2000);
            Check.Equal("two floors with a 2 m gap", 2, layout.FloorNumbers.Length);
            Check.Equal("ids by floor", "101 102 201 202", IdsAndX(rooms));
            Check.Equal("a gap out of range falls back to 4 m", 1, RoomOrder.Layout(new[] { Box(0, 0, 2, 2), Box(5000, 0, 2, 2) }, null, null, 5).FloorNumbers.Length);

            // Frames: the same two groups 3 m apart, each in its own frame, are two floors although the gap would chain them.
            rooms = new List<RoomItem>();
            rooms.AddRange(Row(2, 0, 0));
            rooms.AddRange(Row(2, 8000, 0));
            List<FloorFrame> frames = new List<FloorFrame>
            {
                new FloorFrame { Polygon = Box(-1000, -1000, 7.5, 4), Text = "T1" },
                new FloorFrame { Polygon = Box(7500, -1000, 7.5, 4), Text = "T2" }
            };
            layout = RoomOrder.AssignRoomIds(rooms, frames, 20000);
            Check.Equal("two frames, two floors whatever the gap", "101 102 201 202", IdsAndX(rooms));
            // A room outside every frame is clustered by distance on its own floor.
            rooms = new List<RoomItem>();
            rooms.AddRange(Row(2, 0, 0));
            rooms.Add(Item(Box(40000, 0, 2, 2)));
            frames = new List<FloorFrame> { new FloorFrame { Polygon = Box(-1000, -1000, 7.5, 4), Text = "T2" } };
            layout = RoomOrder.AssignRoomIds(rooms, frames, 4000);
            Check.Equal("the framed floor keeps its number 2, the free room is floor 1 by order numbers (skipping 2)", "201 202 101", IdsAndX(rooms));
        }

        private static void FloorFrameNumbers()
        {
            List<RoomItem> rooms = new List<RoomItem>();
            rooms.AddRange(Row(1, 0, 0));
            rooms.AddRange(Row(1, 30000, 0));
            rooms.AddRange(Row(1, 60000, 0));
            List<FloorFrame> frames = new List<FloorFrame>
            {
                new FloorFrame { Polygon = Box(-1000, -1000, 4, 4), Text = "TẦNG 5" },
                new FloorFrame { Polygon = Box(29000, -1000, 4, 4), Text = "mái" },
                new FloorFrame { Polygon = Box(59000, -1000, 4, 4), Text = "T5" }
            };
            FloorLayout layout = RoomOrder.AssignRoomIds(rooms, frames, 4000);
            Check.Equal("5, then a frame without a number takes the first free order number (1), the duplicate 5 the next (2)", "501 101 201", IdsAndX(rooms));
            Check.Equal("two warnings (no number, duplicate)", 2, layout.Warnings.Count);
            Check.Contains("the warning names the text", layout.Warnings[0], "mái");
            Check.Contains("and the duplicate", layout.Warnings[1], "5");
            // No frames at all: order numbers.
            rooms = new List<RoomItem>(); rooms.AddRange(Row(1, 0, 0)); rooms.AddRange(Row(1, 30000, 0));
            RoomOrder.AssignRoomIds(rooms, new List<FloorFrame>(), 4000);
            Check.Equal("no frames", "101 201", IdsAndX(rooms));
            // A frame holding no room is ignored; the smallest of two nested frames wins.
            rooms = new List<RoomItem>(); rooms.AddRange(Row(1, 0, 0));
            frames = new List<FloorFrame>
            {
                new FloorFrame { Polygon = Box(-50000, -50000, 100, 100), Text = "T9" },
                new FloorFrame { Polygon = Box(-1000, -1000, 4, 4), Text = "T3" },
                new FloorFrame { Polygon = Box(200000, 0, 4, 4), Text = "T1" }
            };
            RoomOrder.AssignRoomIds(rooms, frames, 4000);
            Check.Equal("the inner frame names the floor", "301", IdsAndX(rooms));
        }

        private static void ManyRooms()
        {
            List<RoomItem> rooms = new List<RoomItem>();
            for (int r = 0; r < 10; r++)
                rooms.AddRange(Row(10, 0, -r * 2500));      // 100 rooms
            RoomOrder.AssignRoomIds(rooms, null, 4000);
            Check.Equal("100 rooms: 3 digits", "1001", rooms[0].Id);
            Check.Equal("the last", "1100", rooms[99].Id);
            Check.Equal("ids are unique", 100, new HashSet<string>(System.Linq.Enumerable.Select(rooms, x => x.Id)).Count);
            rooms = new List<RoomItem>();
            for (int r = 0; r < 9; r++)
                rooms.AddRange(Row(11, 0, -r * 2500));      // 99 rooms
            RoomOrder.AssignRoomIds(rooms, null, 4000);
            Check.Equal("99 rooms: 2 digits", "101", rooms[0].Id);
            Check.Equal("the last is 199", "199", rooms[98].Id);
            // A floor of 100 rooms and another of 2: only the big one uses 3 digits.
            rooms = new List<RoomItem>();
            for (int r = 0; r < 10; r++)
                rooms.AddRange(Row(10, 0, -r * 2500));
            rooms.AddRange(Row(2, 100000, 0));
            RoomOrder.AssignRoomIds(rooms, null, 4000);
            Check.Equal("the small floor stays on 2 digits", "201 202", rooms[100].Id + " " + rooms[101].Id);
        }

        private static ReviewModel Floors2()
        {
            // Floor 1: R1 R2 on one row; floor 2 (40 m to the right): R3.
            return Model(Room("R3", "C", Box(40000, 0, 4, 3)), Room("R2", "B", Box(5000, 0, 4, 3)), Room("R1", "A", Box(0, 0, 4, 3)));
        }

        private static void NewDraft()
        {
            ReviewModel model = Floors2();
            Check.Equal("sorted by floor, left to right whatever the drawing order", "R1 R2 R3", string.Join(" ", System.Linq.Enumerable.Select(model.Rooms, r => r.Id)));
            Check.Equal("floor numbers", "1 1 2", string.Join(" ", System.Linq.Enumerable.Select(model.Rooms, r => r.Floor.ToString())));
            // The user draws a polyline next to R2 on floor 1, in the row below it (2 m below): it has no id yet.
            DraftRoom drawn = Room(null, "", Box(5000, -4000, 2, 2), key: "HD");
            drawn.Source = null;
            model.Sync(new[] { Room("R3", "C", Box(40000, 0, 4, 3)), drawn, Room("R2", "B", Box(5000, 0, 4, 3)), Room("R1", "A", Box(0, 0, 4, 3)) });
            Check.Equal("the new draft takes the next free number of floor 1", "101", model.Find("101") == null ? "" : "101");
            Check.Equal("ids stay with their rows", "HD", model.Find("101").Key);
            Check.Equal("the list: R1, R2 (row 1), the draft (row below), then floor 2", "R1 R2 101 R3", string.Join(" ", System.Linq.Enumerable.Select(model.Rooms, r => r.Id)));
            // Read again in another order, a row is added in front: nobody changes id.
            model.Sync(new[] { drawn, Room("R1", "A", Box(0, 0, 4, 3)), Room("R2", "B", Box(5000, 0, 4, 3)), Room("R3", "C", Box(40000, 0, 4, 3)) });
            Check.Equal("same ids, same order", "R1 R2 101 R3", string.Join(" ", System.Linq.Enumerable.Select(model.Rooms, r => r.Id)));
            // Planned edits: an outline on floor 2 and one on floor 1 get the next numbers of their floors.
            string error;
            ReviewEdit onFloor2 = model.Plan(new ReviewOp { Op = "add_polyline", Points = Box(46000, 0, 2, 2) }, out error);
            Check.Equal("floor 2: the next free number is 201", "201", onFloor2.NewId);
            model.Apply(onFloor2);
            Check.Equal("it sits next to R3, in the list", "R1 R2 101 R3 201", string.Join(" ", System.Linq.Enumerable.Select(model.Rooms, r => r.Id)));
            ReviewEdit atPoint = model.Plan(new ReviewOp { Op = "add_boundary", X = 1000, Y = 6000 }, out error);
            Check.Equal("a point near floor 1: 102", "102", atPoint.NewId);
            ReviewEdit far = model.Plan(new ReviewOp { Op = "add_boundary", X = 500000, Y = 6000 }, out error);
            Check.Equal("a point far from everything is a new floor (3): 301", "301", far.NewId);
            model.Apply(model.Plan(new ReviewOp { Op = "delete", Id = "R2" }, out error));
            Check.Equal("deleting a row keeps the others in order", "R1 101 R3 201", string.Join(" ", System.Linq.Enumerable.Select(model.Rooms, r => r.Id)));
        }

        private static void CommitRenumber()
        {
            ReviewModel model = Floors2();
            ReviewCommit commit = model.BuildCommit();
            Check.Equal("renumbered by floor", "101 102 201", string.Join(" ", System.Linq.Enumerable.Select(commit.Rooms, r => r.Id)));
            Check.Equal("old to new", "R1>101 R2>102 R3>201", string.Join(" ", System.Linq.Enumerable.Select(commit.IdMap, p => p.Key + ">" + p.Value)));
            // Committed rooms outside the review keep 101 and 103: the review's floor 1 rooms get 102 and 104.
            commit = model.BuildCommit(new[] { "101", "103" });
            Check.Equal("ids that stay are skipped", "102 104 201", string.Join(" ", System.Linq.Enumerable.Select(commit.Rooms, r => r.Id)));
            // A row already numbered right is not in the map; a draft left unwritten keeps its id out of the new numbers.
            ReviewModel again = Model(Room("101", "A", Box(0, 0, 4, 3)), Room("102", "B", Box(5000, 0, 4, 3)), Room("103", "bad", new[] { new[] { 0.0, 0 }, new[] { 1.0, 1 } }));
            commit = again.BuildCommit();
            Check.Equal("nothing to map", 0, commit.IdMap.Count);
            Check.Equal("the unwritten draft's id is still 103", "103", commit.Skipped[0].Id);
            // The user's rows: a reopened room and a new one are renumbered together, swapped ids are safe.
            ReviewModel swap = Model(Room("102", "A", Box(0, 0, 4, 3)), Room("101", "B", Box(5000, 0, 4, 3)));
            commit = swap.BuildCommit();
            Check.Equal("list order decides: the left room (102) becomes 101", "102>101 101>102", string.Join(" ", System.Linq.Enumerable.Select(commit.IdMap, p => p.Key + ">" + p.Value)));
        }

        private static void RecomputeFreeId()
        {
            DraftRoom user = new DraftRoom { Key = "U", Id = "101", Source = DraftRoom.SourceUser, Polygon = Box(0, 0, 3, 3) };
            ReviewModel model = new ReviewModel();
            model.Sync(new[] { user });
            RoomItem found = new RoomItem { Id = "101", Kind = "room", Name = "X", AreaM2 = 9, Polygon = Box(5000, 0, 3, 3) };
            RecomputePlan plan = ReviewMerge.Plan(model.Rooms, null, new List<RoomItem> { found }, (room, taken) => model.NextIdFor(room.Polygon, taken));
            Check.Equal("the found room takes the next free id of the floor", "102", plan.Added[0].Id);
            plan = ReviewMerge.Plan(model.Rooms, null, new List<RoomItem> { found });
            Check.Equal("without the callback the old R<n> fallback stays", "R1", plan.Added[0].Id);
        }

        private static void FloorGapSettings()
        {
            Check.Near("default 4000", 4000, new RoomsSettings().FloorGapMm);
            RoomsSettings back = RoomsSettings.Deserialize(new RoomsSettings { FloorGapMm = 2500 }.Serialize());
            Check.Near("remembered", 2500, back.FloorGapMm);
            Check.Near("out of range values keep the default", 4000, RoomsSettings.Deserialize("floorgap=5").FloorGapMm);
            Check.Near("an old file has none", 4000, RoomsSettings.Deserialize("walls=A").FloorGapMm);
            RoomsSettings bad = new RoomsSettings { FloorGapMm = 50 };
            bad.WallLayers.Add("A");
            string error;
            Check.False("50 mm is refused", bad.IsValid(out error));
            Check.Contains("and says why", error, "floors");
            ReviewContext context = ReviewContext.From(new RoomsSettings { FloorGapMm = 2500 }, null);
            Check.Near("the review context keeps the gap", 2500, ReviewContext.Decode(context.Encode()).FloorGapMm);
            context.FloorGapMm = 0;
            Check.Near("none recorded reads as 0", 0, ReviewContext.Decode(context.Encode()).FloorGapMm);
        }

        private static void Areas()
        {
            Check.Near("4 x 3 m", 12.0, new DraftRoom { Polygon = Rect4x3 }.AreaM2);
            double[][] reversed = { Rect4x3[3], Rect4x3[2], Rect4x3[1], Rect4x3[0] };
            Check.Near("clockwise outline gives the same area", 12.0, new DraftRoom { Polygon = reversed }.AreaM2);
            // The L room of the rooms scenario: 10 x 6 m minus the 1.4 x 1.4 m corner... as arch_rooms writes it (22.04 m2).
            double[][] l = { new[] { 6000.0, 0 }, new[] { 10000.0, 0 }, new[] { 10000.0, 6000 }, new[] { 7400.0, 6000 }, new[] { 7400.0, 4600 }, new[] { 6000.0, 4600 } };
            Check.Near("L shape: 4 x 6 - 1.4 x 1.4 = 22.04 m2", 22.04, new DraftRoom { Polygon = l }.AreaM2);
            Check.Near("a line has no area", 0, new DraftRoom { Polygon = new[] { new[] { 0.0, 0 }, new[] { 1000.0, 0 } } }.AreaM2);
            Check.Near("0.666 m2 is rounded to 0.67 like python's round(area, 2)", 0.67, new DraftRoom { Polygon = new[] { new[] { 0.0, 0 }, new[] { 1000.0, 0 }, new[] { 1000.0, 666 }, new[] { 0.0, 666 } } }.AreaM2);
        }

        private static void ArcAreas()
        {
            // Square 2 x 2 m, ccw, first segment (0,0)->(2000,0) a semicircle: positive bulge 1 bulges to the right of the travel direction
            // (outward for a ccw outline), so it adds pi * 1000^2 / 2 mm2 = 1.5708 m2; the negative bulge cuts it away.
            double[][] square = Box(0, 0, 2, 2);
            double outward = ReviewGeometry.AreaMm2(square, new[] { 1.0, 0, 0, 0 }) / 1e6;
            double inward = ReviewGeometry.AreaMm2(square, new[] { -1.0, 0, 0, 0 }) / 1e6;
            Check.Near("outward semicircle", 4.0 + Math.PI / 2, outward, 1e-9);
            Check.Near("inward semicircle", 4.0 - Math.PI / 2, inward, 1e-9);
            Check.Near("a bulge of a draft changes its area", 5.57, new DraftRoom { Polygon = square, Bulges = new[] { 1.0, 0, 0, 0 } }.AreaM2);
            // A 90 degree arc (bulge tan(90/4 deg) = 0.41421356) on a segment of chord 1000: r = 1000 / (2 sin 45) = 707.1, segment = r2/2 (pi/2 - 1).
            double chord = 1000;
            double r = chord / (2 * Math.Sin(Math.PI / 4));
            double segment = r * r / 2 * (Math.PI / 2 - 1);
            double[][] tri = { new[] { 0.0, 0 }, new[] { 1000.0, 0 }, new[] { 1000.0, 1000 }, new[] { 0.0, 1000 } };
            Check.Near("quarter arc segment", 1.0 + segment / 1e6, ReviewGeometry.AreaMm2(tri, new[] { Math.Tan(Math.PI / 8), 0, 0, 0 }) / 1e6, 1e-9);
        }

        private static void Geometry()
        {
            Check.True("inside", ReviewGeometry.Contains(Rect4x3, 2000, 1500));
            Check.False("outside", ReviewGeometry.Contains(Rect4x3, 5000, 1500));
            double[][] bowTie = { new[] { 0.0, 0 }, new[] { 2000.0, 2000 }, new[] { 2000.0, 0 }, new[] { 0.0, 2000 } };
            Check.True("a bow tie crosses itself", ReviewGeometry.SelfCrosses(bowTie));
            Check.False("a rectangle does not", ReviewGeometry.SelfCrosses(Rect4x3));
            Check.False("a triangle cannot", ReviewGeometry.SelfCrosses(new[] { new[] { 0.0, 0 }, new[] { 1.0, 0 }, new[] { 0.0, 1 } }));
            double[] centre = ReviewGeometry.InteriorPoint(Rect4x3);
            Check.Near("centroid x", 2000, centre[0]);
            Check.Near("centroid y", 1500, centre[1]);
            // A U shape: the centroid lies in the notch, the point must lie inside.
            double[][] u = { new[] { 0.0, 0 }, new[] { 9000.0, 0 }, new[] { 9000.0, 9000 }, new[] { 6000.0, 9000 }, new[] { 6000.0, 3000 }, new[] { 3000.0, 3000 }, new[] { 3000.0, 9000 }, new[] { 0.0, 9000 } };
            double[] inside = ReviewGeometry.InteriorPoint(u);
            Check.True("the interior point of a U is inside it", ReviewGeometry.Contains(u, inside[0], inside[1]), inside[0] + "," + inside[1]);
        }

        private static void Sync()
        {
            ReviewModel model = new ReviewModel();
            DraftRoom a = Room("R1", "A", Box(0, 0, 4, 3));
            DraftRoom drawn = Room(null, "", Box(10000, 0, 2, 2), key: "H9");
            drawn.Source = null;
            DraftRoom copy = Room("R1", "A copy", Box(20000, 0, 2, 2), key: "HC");
            model.Sync(new[] { a, drawn, copy });
            Check.Equal("three rows", 3, model.Rooms.Count);
            Check.Equal("the tagged row keeps its id", "R1", model.Rooms[0].Id);
            // The three outlines are 6 m apart (more than the 4 m floor gap): three floors, numbered left to right.
            Check.Equal("an outline without a tag takes the next free number of its floor (floor 2)", "201", model.Rooms[1].Id);
            Check.Equal("and counts as drawn by the user", DraftRoom.SourceUser, model.Rooms[1].Source);
            Check.Equal("a copy of a tagged outline gets its own id (floor 3)", "301", model.Rooms[2].Id);
            // The drawing is read again: the same handles keep the same ids even when another row is added in front.
            DraftRoom added = Room(null, "", Box(30000, 0, 2, 2), key: "H1");
            model.Sync(new[] { added, a, drawn, copy });
            Check.Equal("the same handle keeps 201", "H9", model.Find("201").Key);
            Check.Equal("the same copy keeps 301", "HC", model.Find("301").Key);
            Check.Equal("the new outline (floor 4, last in the list) takes 401", "401", model.Rooms[3].Id);
            Check.Equal("the list is in floor order whatever the drawing order", "R1 201 301 401", string.Join(" ", System.Linq.Enumerable.Select(model.Rooms, r => r.Id)));
            // A row that vanished takes its id with it, and a deleted U id is not reused for another row of the session.
            model.Sync(new[] { a, drawn });
            Check.Equal("two rows", 2, model.Rooms.Count);
            Check.Equal("a new outline on floor 2 takes the next number", "202", model.NextIdFor(Box(11000, 3000, 1, 1)));
            Check.Equal("a deleted id is not given again while the model lives (floor 3 was the copy's)", "302", model.NextIdFor(Box(20000, 0, 1, 1)));
        }

        private static void Flags()
        {
            Check.Equal("a named 12 m2 room is clean", "", ReviewModel.FlagText(Room("R1", "Office", Box(0, 0, 4, 3))));
            Check.Contains("a room without a name", ReviewModel.FlagText(Room("R1", "  ", Box(0, 0, 4, 3))), "chưa có tên");
            Check.Equal("a shaft needs no name", "", ReviewModel.FlagText(Room("R1", "", Box(0, 0, 2, 2), "shaft")));
            // DT label: 115 m2 against 100 is 15.0 %, not more than 15 %.
            Check.Equal("exactly 15 % is not flagged", "", ReviewModel.FlagText(Room("R1", "X", Box(0, 0, 11.5, 10), "room", 100)));
            Check.Contains("above 15 % is flagged", ReviewModel.FlagText(Room("R1", "X", Box(0, 0, 11.51, 10), "room", 100)), "khác nhãn");
            Check.Contains("below, too", ReviewModel.FlagText(Room("R1", "X", Box(0, 0, 8, 10), "room", 100)), "nhãn DT. 100 m2");
            Check.Equal("no label, no comparison", "", ReviewModel.FlagText(Room("R1", "X", Box(0, 0, 5, 5), "room", 0)));
            Check.Equal("149.99 m2 is not large", "", ReviewModel.FlagText(Room("R1", "X", Box(0, 0, 14.999, 10))));
            Check.Contains("150 m2 is large", ReviewModel.FlagText(Room("R1", "X", Box(0, 0, 15, 10))), "lớn: có thể");
            Check.Contains("1.99 m2 is small", ReviewModel.FlagText(Room("R1", "X", Box(0, 0, 1.99, 1))), "rất nhỏ");
            Check.Equal("2 m2 is not", "", ReviewModel.FlagText(Room("R1", "X", Box(0, 0, 2, 1))));
            Check.Equal("a 6 m2 shaft is fine", "", ReviewModel.FlagText(Room("R1", "", Box(0, 0, 3, 2), "shaft")));
            Check.Contains("a 6.1 m2 shaft is large", ReviewModel.FlagText(Room("R1", "", Box(0, 0, 3.05, 2), "shaft")), "lớn so với một hộp kỹ thuật");
            double[][] bowTie = { new[] { 0.0, 0 }, new[] { 2000.0, 2000 }, new[] { 2000.0, 0 }, new[] { 0.0, 2000 } };
            Check.Contains("a figure eight", ReviewModel.FlagText(Room("R1", "X", bowTie)), "tự cắt nhau");
            Check.Contains("a line is invalid", ReviewModel.FlagText(Room("R1", "X", new[] { new[] { 0.0, 0 }, new[] { 1.0, 1 } })), "không hợp lệ");
            Check.True("several flags at once", ReviewModel.Flags(Room("R1", "", Box(0, 0, 15, 10), "room", 100)).Count == 3,
                ReviewModel.FlagText(Room("R1", "", Box(0, 0, 15, 10), "room", 100)));
        }

        private static void Planning()
        {
            ReviewModel model = Model(Room("R1", "A", Box(0, 0, 4, 3)), Room("R2", "B", Box(5000, 0, 4, 3), "shaft"));
            string error;
            ReviewEdit rename = model.Plan(new ReviewOp { Op = "rename", Id = "R1", Name = "  Văn phòng  " }, out error);
            Check.True("rename is planned", rename != null && rename.Kind == ReviewEditKind.Rename, error);
            Check.Equal("the name is trimmed, accents kept", "Văn phòng", rename.Name);
            Check.Equal("an unknown row is refused", null, model.Plan(new ReviewOp { Op = "rename", Id = "R9", Name = "x" }, out error));
            Check.Contains("and says why", error, "R9");
            ReviewEdit toggle = model.Plan(new ReviewOp { Op = "shaft", Id = "R1" }, out error);
            Check.Equal("room becomes shaft", "shaft", toggle.RoomKind);
            Check.Equal("shaft becomes room", "room", model.Plan(new ReviewOp { Op = "shaft", Id = "R2" }, out error).RoomKind);
            Check.Equal("set_type shaft", "shaft", model.Plan(new ReviewOp { Op = "set_type", Id = "R1", Kind = "SHAFT" }, out error).RoomKind);
            Check.Equal("set_type needs room or shaft", null, model.Plan(new ReviewOp { Op = "set_type", Id = "R1", Kind = "office" }, out error));
            Check.Equal("delete", ReviewEditKind.Delete, model.Plan(new ReviewOp { Op = "delete", Id = "R2" }, out error).Kind);
            ReviewEdit move = model.Plan(new ReviewOp { Op = "move_vertex", Id = "R1", Index = 2, X = 4500, Y = 3000 }, out error);
            Check.Equal("move_vertex", 2, move.Index);
            Check.Equal("a vertex that is not there is refused", null, model.Plan(new ReviewOp { Op = "move_vertex", Id = "R1", Index = 4, X = 0, Y = 0 }, out error));
            Check.Equal("NaN is refused", null, model.Plan(new ReviewOp { Op = "move_vertex", Id = "R1", Index = 0, X = double.NaN, Y = 0 }, out error));
            ReviewEdit add = model.Plan(new ReviewOp { Op = "add_polyline", Points = Box(20000, 0, 2, 2) }, out error);
            Check.Equal("an added outline on a floor of its own gets its first number", "201", add.NewId);
            Check.Equal("two points are not an outline", null, model.Plan(new ReviewOp { Op = "add_polyline", Points = new[] { new[] { 0.0, 0 }, new[] { 1.0, 1 } } }, out error));
            Check.Equal("unknown operations are refused", null, model.Plan(new ReviewOp { Op = "explode", Id = "R1" }, out error));
            Check.Equal("empty operations are refused", null, model.Plan(new ReviewOp(), out error));
            Check.True("planning changes nothing", model.Rooms.Count == 2 && model.Find("R1").Name == "A" && !model.Find("R1").IsShaft);
        }

        private static void Applying()
        {
            ReviewModel model = Model(Room("R1", "A", Box(0, 0, 4, 3)), Room("R2", "B", Box(5000, 0, 4, 3)), Room("R3", "C", Box(10000, 0, 4, 3)));
            string error;
            model.Apply(model.Plan(new ReviewOp { Op = "rename", Id = "R1", Name = "Meeting" }, out error));
            Check.Equal("renamed", "Meeting", model.Find("R1").Name);
            model.Apply(model.Plan(new ReviewOp { Op = "shaft", Id = "R2" }, out error));
            Check.True("switched to shaft", model.Find("R2").IsShaft);
            model.Apply(model.Plan(new ReviewOp { Op = "delete", Id = "R3" }, out error));
            Check.Equal("deleted", 2, model.Rooms.Count);
            model.Apply(model.Plan(new ReviewOp { Op = "move_vertex", Id = "R1", Index = 1, X = 5000, Y = 0 }, out error));
            model.Apply(model.Plan(new ReviewOp { Op = "move_vertex", Id = "R1", Index = 2, X = 5000, Y = 3000 }, out error));
            Check.Near("moving two vertices of 4 x 3 to x = 5000 recomputes the area: 5 x 3", 15.0, model.Find("R1").AreaM2);
            model.Apply(model.Plan(new ReviewOp { Op = "add_polyline", Points = Box(20000, 0, 3, 2), Name = "New" }, out error));
            DraftRoom added = model.Find("201");
            Check.True("added outline is a user row with its area", added != null && added.Source == DraftRoom.SourceUser && Math.Abs(added.AreaM2 - 6.0) < 1e-9 && added.Name == "New");
        }

        private static void Summary()
        {
            ReviewModel model = Model(Room("R1", "A", Box(0, 0, 4, 3)), Room("R2", "", Box(5000, 0, 2, 2), "shaft"), Room("R3", "C", Box(10000, 0, 5, 4)));
            Check.Equal("3 rows: 2 rooms, 1 shaft, 36 m2", "2 rooms, 1 shafts, 36.0 m2", model.Summary());
            Check.Equal("rooms", 2, model.RoomCount);
            Check.Equal("shafts", 1, model.ShaftCount);
        }

        private static void Commit()
        {
            ReviewModel model = Model(
                Room("R1", "Office", Box(0, 0, 4, 3)),
                Room("R2", "", Box(5000, 0, 2, 2), "shaft"),
                Room("R3", "Line", new[] { new[] { 0.0, 0 }, new[] { 1000.0, 0 } }));
            model.Find("R1").LabelPoint = new[] { 2000.0, 1500 };
            model.Find("R2").LabelPoint = new[] { 99000.0, 99000 };   // no longer inside the outline
            model.Find("R1").LabelAreaM2 = 11.9;
            ReviewCommit commit = model.BuildCommit();
            Check.Equal("two rooms are written", 2, commit.Rooms.Count);
            Check.Equal("the line is skipped", "R3", commit.Skipped[0].Id);
            Check.Equal("drafts and rooms are in the same order", "R2", commit.Drafts[1].Id);
            RoomItem office = commit.Rooms[0];
            Check.Equal("id: renumbered by floor, 101 (R1 then R2 in the row)", "101", office.Id);
            Check.Equal("the shaft is 102", "102", commit.Rooms[1].Id);
            Check.Equal("the id map says old to new", "R1>101 R2>102", string.Join(" ", System.Linq.Enumerable.Select(commit.IdMap, p => p.Key + ">" + p.Value)));
            Check.Equal("name", "Office", office.Name);
            Check.Near("area", 12.0, office.AreaM2);
            Check.Near("the label point inside is kept", 1500, office.LabelPoint[1]);
            Check.Near("the DT figure is kept", 11.9, office.LabelAreaM2.Value);
            Check.False("shaft: no DT figure", commit.Rooms[1].LabelAreaM2.HasValue);
            Check.True("a label point outside the outline is replaced by an interior one", ReviewGeometry.Contains(commit.Rooms[1].Polygon, commit.Rooms[1].LabelPoint[0], commit.Rooms[1].LabelPoint[1]));
            Check.True("shaft kind", commit.Rooms[1].IsShaft);
        }

        private static void CommitEqualsPython()
        {
            // The two rooms of the HVACROOMS plan scenario as arch_rooms.py returns them.
            RoomItem l = new RoomItem
            {
                Id = "R2", Kind = "room", Name = "VAN PHONG", AreaM2 = 22.04, LabelPoint = new[] { 8700.0, 2300.0 },
                Polygon = new[] { new[] { 7400.0, 4600 }, new[] { 7400.0, 6000 }, new[] { 10000.0, 6000 }, new[] { 10000.0, 0 }, new[] { 6000.0, 0 }, new[] { 6000.0, 4600 } }
            };
            RoomItem shaft = new RoomItem
            {
                Id = "R1", Kind = "shaft", Name = "HKT", AreaM2 = 1.96, LabelAreaM2 = null, LabelPoint = new[] { 6700.0, 5300.0 },
                Polygon = new[] { new[] { 6000.0, 4600 }, new[] { 7400.0, 4600 }, new[] { 7400.0, 6000 }, new[] { 6000.0, 6000 } }
            };
            ReviewModel model = new ReviewModel();
            model.Sync(new[] { DraftRoom.FromRoom(l, DraftRoom.SourceAuto), DraftRoom.FromRoom(shaft, DraftRoom.SourceAuto) });
            ReviewCommit commit = model.BuildCommit();
            Check.Equal("both rooms", 2, commit.Rooms.Count);
            for (int i = 0; i < 2; i++)
            {
                // One floor, one row (the shaft's centre is 2.3 m above the L room's, less than half the median height): the shaft is
                // left of the room, so it comes first; the ids are the floor ids.
                RoomItem expected = i == 0 ? shaft : l;
                RoomItem actual = commit.Rooms[i];
                Check.Equal("id of " + expected.Id, i == 0 ? "101" : "102", actual.Id);
                Check.Equal("kind " + expected.Id, expected.Kind, actual.Kind);
                Check.Equal("name " + expected.Id, expected.Name, actual.Name);
                Check.Near("area " + expected.Id, expected.AreaM2, actual.AreaM2);
                Check.Near("label x " + expected.Id, expected.LabelPoint[0], actual.LabelPoint[0]);
                Check.Near("label y " + expected.Id, expected.LabelPoint[1], actual.LabelPoint[1]);
                Check.Equal("vertices " + expected.Id, expected.Polygon.Length, actual.Polygon.Length);
            }
        }

        private static void Refresh()
        {
            ReviewModel model = Model(Room("R1", "A", Box(0, 0, 4, 3)), Room("R2", "B", Box(5000, 0, 4, 3)));
            model.TextHeight = 300;
            // The user erased R2 and drew an outline: the list loses a row and gains one.
            model.Sync(new[] { Room("R1", "A", Box(0, 0, 4, 3)), Room(null, "", Box(20000, 0, 2, 2), key: "H77") });
            Check.Equal("two rows", 2, model.Rooms.Count);
            Check.True("the erased row is gone", model.Find("R2") == null);
            Check.True("the drawn outline is a new row without a name", model.Find("201") != null && model.Find("201").Name == "");
            Check.Contains("and is flagged", ReviewModel.FlagText(model.Find("201")), "chưa có tên");
            Check.Near("the text height is kept", 300, model.TextHeight);
            // The grips changed R1: the area follows.
            DraftRoom wider = Room("R1", "A", Box(0, 0, 5, 3));
            model.Sync(new[] { wider });
            Check.Near("area follows the outline", 15.0, model.Find("R1").AreaM2);
        }

        private static void Script()
        {
            string json = "{\"ops\": [{\"op\": \"rename\", \"id\": \"R3\", \"name\": \"Văn phòng\"}, {\"op\": \"shaft\", \"id\": \"R2\"}, "
                + "{\"op\": \"delete\", \"id\": \"R5\"}, {\"op\": \"add_polyline\", \"points\": [[0, 0], [1000.5, 0], [1000.5, 2000]]}, "
                + "{\"op\": \"move_vertex\", \"id\": \"R1\", \"index\": 0, \"x\": 10.25, \"y\": -3}, {\"op\": \"set_type\", \"id\": \"R2\", \"kind\": \"room\"}, "
                + "{\"op\": \"commit\"}]}";
            ReviewScript script = ReviewScript.Parse("﻿" + json);
            Check.Equal("seven ops", 7, script.Ops.Length);
            Check.Equal("unicode name", "Văn phòng", script.Ops[0].Name);
            Check.Equal("a point with a decimal point", 1000.5, script.Ops[3].Points[1][0]);
            Check.Equal("negative number", -3.0, script.Ops[4].Y);
            Check.Equal("vertex index", 0, script.Ops[4].Index);
            Check.True("commit ends", script.Ops[6].IsEnd && script.Ops[6].IsOp("COMMIT"));
            Check.False("an edit does not end", script.Ops[0].IsEnd);
            Check.True("cancel ends", ReviewScript.Parse("{\"ops\":[{\"op\":\"cancel\"}]}").Ops[0].IsEnd);
            Check.Equal("no ops is fine (the review stays open)", 0, ReviewScript.Parse("{\"ops\":[]}").Ops.Length);
            try { ReviewScript.Parse("{\"ops\": [ "); Check.Fail("bad json", "FormatException", "no exception"); }
            catch (FormatException) { Check.Equal("bad json is a FormatException", 1, 1); }
            try { ReviewScript.Parse(""); Check.Fail("empty", "FormatException", "no exception"); }
            catch (FormatException) { Check.Equal("empty is a FormatException", 1, 1); }
        }

        private static void Session()
        {
            // The scripted session of the rooms_review_edits scenario worked out on the model alone: the plan has an L room
            // (22.04 m2), a 6 x 6 m room (36 m2) and a shaft (1.96 m2).
            DraftRoom bedroom = Room("R1", "PHONG NGU", Box(0, 0, 6, 6));
            DraftRoom office = Room("R2", "VAN PHONG", new[] { new[] { 6000.0, 0 }, new[] { 10000.0, 0 }, new[] { 10000.0, 6000 }, new[] { 7400.0, 6000 }, new[] { 7400.0, 4600 }, new[] { 6000.0, 4600 } });
            DraftRoom hkt = Room("R3", "HKT", Box(6000, 4600, 1.4, 1.4), "shaft");
            ReviewModel model = Model(bedroom, office, hkt);
            string error;
            ReviewScript script = ReviewScript.Parse("{\"ops\":["
                + "{\"op\":\"rename\",\"id\":\"R1\",\"name\":\"Phong ngu 1\"},"
                + "{\"op\":\"set_type\",\"id\":\"R3\",\"kind\":\"room\"},"
                + "{\"op\":\"delete\",\"id\":\"R2\"},"
                + "{\"op\":\"add_polyline\",\"points\":[[11000,0],[13000,0],[13000,2000],[11000,2000]],\"name\":\"Kho\"},"
                + "{\"op\":\"move_vertex\",\"id\":\"R1\",\"index\":2,\"x\":7000,\"y\":6000},"
                + "{\"op\":\"move_vertex\",\"id\":\"R1\",\"index\":1,\"x\":7000,\"y\":0},"
                + "{\"op\":\"commit\"}]}");
            foreach (ReviewOp op in script.Ops)
            {
                if (op.IsEnd)
                    break;
                ReviewEdit edit = model.Plan(op, out error);
                Check.True("planned " + op.Op, edit != null, error);
                model.Apply(edit);
            }

            ReviewCommit commit = model.BuildCommit();
            Check.Equal("three rooms are written: R1, R3 (now a room) and the new one", 3, commit.Rooms.Count);
            Check.Equal("the deleted row is not written", null, model.Find("R2"));
            Check.Equal("the new outline is 4.4 m from the others (box to box): a floor of its own, 201; the list is R1, R3 (one row), 201", "R1 R3 201", string.Join(" ", System.Linq.Enumerable.Select(model.Rooms, r => r.Id)));
            RoomItem first = commit.Rooms[0];
            Check.Equal("renamed", "Phong ngu 1", first.Name);
            Check.Near("moved two vertices to x = 7000: 7 x 6 m = 42 m2", 42.0, first.AreaM2);
            Check.Equal("the former shaft is a room", "room", commit.Rooms[1].Kind);
            Check.Near("the 1.4 x 1.4 m box", 1.96, commit.Rooms[1].AreaM2);
            Check.Equal("renumbered by floor in list order", "101 102 201", commit.Rooms[0].Id + " " + commit.Rooms[1].Id + " " + commit.Rooms[2].Id);
            Check.Equal("the new outline", "Kho", commit.Rooms[2].Name);
            Check.Near("and its 2 x 2 m area", 4.0, commit.Rooms[2].AreaM2);
            Check.Equal("the id map lists the renumbered rows only", "R1>101 R3>102", string.Join(" ", System.Linq.Enumerable.Select(commit.IdMap, p => p.Key + ">" + p.Value)));
            Check.Near("total of the summary: 42 + 1.96 + 4", 47.96, model.TotalAreaM2, 1e-9);
        }

        private static void Settings()
        {
            Check.Equal("default is the review window", RoomsSettings.ReviewPalette, new RoomsSettings().Review);
            Check.False("not quick by default", new RoomsSettings().QuickReview);
            RoomsSettings quick = new RoomsSettings { Review = RoomsSettings.ReviewQuick };
            Check.Contains("quick is written", quick.Serialize(), "review=quick");
            Check.True("and read back", RoomsSettings.Deserialize(quick.Serialize()).QuickReview);
            Check.False("palette read back", RoomsSettings.Deserialize(new RoomsSettings().Serialize()).QuickReview);
            Check.False("an old settings file (no review key) means the window", RoomsSettings.Deserialize("walls=A-WALL\nmaxopening=1800").QuickReview);
            Check.False("junk means the window", RoomsSettings.Deserialize("review=maybe").QuickReview);
            Check.True("the draft layer is not offered as a wall layer", RoomsExchangeCore.IsOwnLayer(RoomsSettings.DraftLayer));
            Check.Equal("draft layer name", "HVAC-ROOM-DRAFT", RoomsSettings.DraftLayer);
            Check.Equal("draft application name", "HVACAI_ROOMDRAFT", RoomsSettings.DraftXDataApp);
        }
    }
}
