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
            Check.Equal("an outline without a tag becomes U1", "U1", model.Rooms[1].Id);
            Check.Equal("and counts as drawn by the user", DraftRoom.SourceUser, model.Rooms[1].Source);
            Check.Equal("a copy of a tagged outline gets its own id", "U2", model.Rooms[2].Id);
            // The drawing is read again: the same handles keep the same ids even when another row is added in front.
            DraftRoom added = Room(null, "", Box(30000, 0, 2, 2), key: "H1");
            model.Sync(new[] { added, a, drawn, copy });
            Check.Equal("the same handle keeps U1", "H9", model.Find("U1").Key);
            Check.Equal("the same copy keeps U2", "HC", model.Find("U2").Key);
            Check.Equal("the new outline takes the next free id", "U3", model.Rooms[0].Id);
            // A row that vanished takes its id with it, and a deleted U id is not reused for another row of the session.
            model.Sync(new[] { a, drawn });
            Check.Equal("two rows", 2, model.Rooms.Count);
            Check.Equal("NextUserId skips remembered ids", "U4", model.NextUserId());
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
            Check.Equal("an added outline gets the next user id", "U1", add.NewId);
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
            DraftRoom added = model.Find("U1");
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
            Check.Equal("id", "R1", office.Id);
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
                RoomItem expected = i == 0 ? l : shaft;
                RoomItem actual = commit.Rooms[i];
                Check.Equal("id " + expected.Id, expected.Id, actual.Id);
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
            Check.True("the drawn outline is a new row without a name", model.Find("U1") != null && model.Find("U1").Name == "");
            Check.Contains("and is flagged", ReviewModel.FlagText(model.Find("U1")), "chưa có tên");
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
            Check.Equal("three rooms are written: R1, R3 (now a room) and U1", 3, commit.Rooms.Count);
            Check.Equal("the deleted row is not written", null, model.Find("R2"));
            RoomItem first = commit.Rooms[0];
            Check.Equal("renamed", "Phong ngu 1", first.Name);
            Check.Near("moved two vertices to x = 7000: 7 x 6 m = 42 m2", 42.0, first.AreaM2);
            Check.Equal("the former shaft is a room", "room", commit.Rooms[1].Kind);
            Check.Near("the 1.4 x 1.4 m box", 1.96, commit.Rooms[1].AreaM2);
            Check.Equal("the new outline", "U1", commit.Rooms[2].Id);
            Check.Equal("with its name", "Kho", commit.Rooms[2].Name);
            Check.Near("and its 2 x 2 m area", 4.0, commit.Rooms[2].AreaM2);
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
