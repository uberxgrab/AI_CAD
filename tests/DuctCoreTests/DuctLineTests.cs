using System;
using System.Collections.Generic;
using System.Linq;
using HvacAiCadAddin.Ducts;

namespace DuctCoreTests
{
    /// <summary>HVACDUCTLINE: single lines to duct runs (straightening, joining, tree, runs, taps).</summary>
    internal static class DuctLineTests
    {
        private static readonly DuctSize S600 = DuctSize.Rect(600, 300);
        private static readonly DuctSize S400 = DuctSize.Rect(400, 300);
        private static readonly DuctSize S300 = DuctSize.Rect(300, 300);

        public static void Run()
        {
            Straightening();
            TeeWithTap();
            SizeChangeAndElbow();
            GapIsWelded();
            OtherSystemNotJoined();
            Loop();
            TooShortBranch();
            Bullhead();
            UntaggedAndRoot();
            Options();
            OffsetTees();
            OffsetTeesWelded();
            OffsetTeesChain();
            OffsetTeesError();
            LabelTexts();
            OpenEnds();
            ContinueExisting();
            ContinueRefused();
            AlignLines();
            AlignKeepsBranches();
            AlignLimits();
            AlignRoundMain();
        }

        private static DuctLineCurve Curve(int id, string system, DuctSize size, params double[] xyb)
        {
            DuctLineCurve curve = new DuctLineCurve { Id = id, System = system, Size = size, Layer = "M-HVAC-DUCT-" + system };
            for (int i = 0; i + 2 < xyb.Length + 1; i += 3)
                curve.Vertices.Add(new OutlineVertex(xyb[i], xyb[i + 1], i + 2 < xyb.Length ? xyb[i + 2] : 0));
            return curve;
        }

        private static DuctLinePlan Plan(Vec2 root, params DuctLineCurve[] curves)
        {
            return DuctLinePlanner.Plan(curves, root, new DuctLineSettings());
        }

        private static string Pts(IEnumerable<Vec2> points)
        {
            return string.Join(" ", points.Select(p => p.X.ToString("0") + "," + p.Y.ToString("0")));
        }

        private static void Straightening()
        {
            Check.Case("dl straighten", () =>
            {
                int bends, hops;
                // A 300 mm radius bend between an X leg and a Y leg: the corner replaces the arc.
                List<Vec2> bend = DuctLinePlanner.Straighten(new[]
                {
                    new OutlineVertex(0, 0, 0), new OutlineVertex(1000, 0, 0.41421356), new OutlineVertex(1300, 300, 0),
                    new OutlineVertex(1300, 2000, 0)
                }, false, out bends, out hops);
                Check.Equal("dl bend corner", "0,0 1300,0 1300,2000", Pts(bend));
                Check.Equal("dl one bend", 1, bends);

                // A hop over a crossing duct: collinear legs, the chord continues the line.
                List<Vec2> hop = DuctLinePlanner.Straighten(new[]
                {
                    new OutlineVertex(0, 0, 0), new OutlineVertex(1000, 0, 1), new OutlineVertex(1400, 0, 0),
                    new OutlineVertex(3000, 0, 0)
                }, false, out bends, out hops);
                Check.Equal("dl hop chord", "0,0 1000,0 1400,0 3000,0", Pts(hop));
                Check.Equal("dl one hop", 1, hops);

                List<Vec2> endArc = DuctLinePlanner.Straighten(new[]
                {
                    new OutlineVertex(0, 0, 0), new OutlineVertex(1000, 0, 0.5), new OutlineVertex(1500, 500, 0)
                }, false, out bends, out hops);
                Check.Equal("dl end arc becomes its chord", "0,0 1000,0 1500,500", Pts(endArc));

                List<Vec2> spline = DuctLinePlanner.Straighten(new[]
                {
                    new OutlineVertex(0, 0, 0), new OutlineVertex(500, 300, 0), new OutlineVertex(1000, 0, 0)
                }, true, out bends, out hops);
                Check.Equal("dl spline ends", "0,0 1000,0", Pts(spline));
            });
        }

        private static void TeeWithTap()
        {
            Check.Case("dl tee", () =>
            {
                DuctLinePlan plan = Plan(new Vec2(10, 10),
                    Curve(0, "SA", S600, 0, 0, 0, 10000, 0, 0),
                    Curve(1, "SA", S300, 5000, 0, 0, 5000, 4000, 0));
                Check.True("dl ok", plan.Ok, plan.Error);
                Check.Equal("dl two runs", 2, plan.Runs.Count);
                Check.Equal("dl one tee", 1, plan.Tees);
                DuctLineRun main = plan.Runs.Single(r => !r.StartsWithTap);
                Check.Equal("dl main straight through the tee", "0,0 5000,0 10000,0", Pts(main.Points));
                Check.True("dl main solved", main.Ok, main.Error);
                Check.Equal("dl main has no fitting", 0, main.Result.Fittings.Count);
                DuctLineRun branch = plan.Runs.Single(r => r.StartsWithTap);
                Check.Equal("dl branch starts on the wall", "5000,300 5000,4000", Pts(branch.Points));
                Check.Near("dl tap axis along the main", 1, branch.TapMainAxis.X);
                Check.Near("dl tap outward", 1, branch.TapOutward.Y);
                Check.True("dl branch solved", branch.Ok, branch.Error);
                Check.Near("dl branch duct starts after the tap lead", 300 + DuctFittings.TapLead(S300, new FittingSettings()),
                    branch.Result.Straights[0].Start.Y, 1e-6);
                Check.Equal("dl both curves done", 2, plan.DoneCurves.Count);
                Check.Equal("dl group", "SA", main.Group);
                Check.Equal("dl SA layer", "EIA_1 SUPPLY AIR", DuctLinePlanner.LayerForSystem(main.Group));
            });
        }

        private static void SizeChangeAndElbow()
        {
            Check.Case("dl size change and elbow", () =>
            {
                DuctLinePlan plan = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S600, 0, 0, 0, 5000, 0, 0),
                    Curve(1, "SA", S400, 5000, 0, 0, 9000, 0, 0, 9000, 5000, 0),
                    Curve(2, "SA", S300, 5000, 0, 0, 5000, -3000, 0));
                DuctLineRun main = plan.Runs.Single(r => !r.StartsWithTap);
                // L2 (docs/DUCTLINE_FIX_PLAN.md): the 600 piece goes on 300/2 + 50 mm past the tee so the reducer clears the tap.
                Check.Equal("dl main points", "0,0 5000,0 5200,0 9000,0 9000,5000", Pts(main.Points));
                Check.True("dl solved", main.Ok, main.Error);
                Check.True("dl transition at the tee", main.Result.Fittings.Any(f => f.Kind == RouteFitting.TransitionKind && f.Vertex == 2));
                Check.True("dl elbow at the corner", main.Result.Fittings.Any(f => f.Kind == RouteFitting.ElbowKind && f.Vertex == 3));
                DuctLineRun branch = plan.Runs.Single(r => r.StartsWithTap);
                Check.Near("dl tap on the wall of the incoming 600 duct", -300, branch.TapWallPoint.Y);
                Check.Near("dl branch goes down", -1, branch.TapOutward.Y);
            });
        }

        private static void GapIsWelded()
        {
            Check.Case("dl gap", () =>
            {
                DuctLinePlan plan = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S600, 0, 0, 0, 10000, 0, 0),
                    Curve(1, "SA", S300, 5000, 60, 0, 5000, 4000, 0));
                Check.Equal("dl branch end 60 mm off still a tee", 1, plan.Tees);
                Check.True("dl branch tapped", plan.Runs.Any(r => r.StartsWithTap));
                DuctLinePlan far = DuctLinePlanner.Plan(new[]
                {
                    Curve(0, "SA", S600, 0, 0, 0, 10000, 0, 0), Curve(1, "SA", S300, 5000, 300, 0, 5000, 4000, 0)
                }, new Vec2(0, 0), new DuctLineSettings { WeldTolerance = 100 });
                Check.Equal("dl 300 mm gap is not joined", 0, far.Tees);
                Check.True("dl gap reported", far.Reports.Any(r => r.Contains("not connected")));
                Check.False("dl unreached curve not done", far.DoneCurves.Contains(1));
            });
        }

        private static void OtherSystemNotJoined()
        {
            Check.Case("dl other system", () =>
            {
                DuctLinePlan plan = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S600, 0, 0, 0, 10000, 0, 0),
                    Curve(1, "RA", S300, 5000, 0, 0, 5000, 4000, 0));
                Check.Equal("dl RA end on SA is not a tee", 0, plan.Tees);
                Check.Equal("dl one run", 1, plan.Runs.Count);
                Check.False("dl RA left alone", plan.DoneCurves.Contains(1));
            });
        }

        private static void Loop()
        {
            Check.Case("dl loop", () =>
            {
                DuctLinePlan plan = Plan(new Vec2(-3000, 0),
                    Curve(0, "SA", S600, -3000, 0, 0, 0, 0, 0),
                    Curve(1, "SA", S400, 0, 0, 0, 5000, 0, 0, 5000, 5000, 0, 0, 5000, 0, 0, 0, 0));
                Check.True("dl loop reported", plan.Reports.Any(r => r.Contains("loop")), string.Join("|", plan.Reports));
                Check.True("dl rest still drawn", plan.Ok, plan.Error);
            });
        }

        private static void TooShortBranch()
        {
            Check.Case("dl too short", () =>
            {
                DuctLinePlan plan = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S600, 0, 0, 0, 10000, 0, 0),
                    Curve(1, "SA", S300, 5000, 0, 0, 5000, 200, 0));
                DuctLineRun branch = plan.Runs.Single(r => r.StartsWithTap);
                Check.False("dl short branch not solved", branch.Ok);
                Check.True("dl reported", plan.Reports.Any(r => r.StartsWith("A run could not be drawn")));
                Check.False("dl its line is kept", plan.DoneCurves.Contains(1));
                Check.True("dl main still drawn", plan.DoneCurves.Contains(0) && plan.Ok);
            });
        }

        private static void Bullhead()
        {
            Check.Case("dl bullhead", () =>
            {
                DuctLinePlan plan = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S600, 0, 0, 0, 5000, 0, 0),
                    Curve(1, "SA", S300, 5000, 0, 0, 5000, -4000, 0),
                    Curve(2, "SA", S400, 5000, 0, 0, 5000, 4000, 0));
                // S1 (docs/DUCTLINE_SHOE_PLAN.md): the main goes on half the larger branch + 100 mm past the node; both branches have a tap.
                DuctLineRun main = plan.Runs.First(r => r.Points[0].X == 0);
                Check.Equal("dl the main ends past the tee", "0,0 5300,0", Pts(main.Points));
                Check.Near("dl the main is one duct", 5300, main.Result.Straights.Single().Length);
                Check.False("dl square tee end is no bullhead", plan.Reports.Any(r => r.Contains("bullhead")));
                Check.Equal("dl both branches tapped", 2, plan.Runs.Count(r => r.StartsWithTap && r.Ok));
                Check.Equal("dl tee branches from the walls", "5000,-300 5000,-4000 5000,300 5000,4000",
                    string.Join(" ", plan.Runs.Where(r => r.StartsWithTap).OrderBy(r => r.Points[0].Y).Select(r => Pts(r.Points))));

                // Not square: the run still follows the larger branch.
                DuctLinePlan angled = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S600, 0, 0, 0, 5000, 0, 0),
                    Curve(1, "SA", S300, 5000, 0, 0, 8000, -4000, 0),
                    Curve(2, "SA", S400, 5000, 0, 0, 5000, 4000, 0));
                Check.True("dl angled bullhead reported", angled.Reports.Any(r => r.Contains("bullhead")));
            });

            Check.Case("dl tee end after a reducer", () =>
            {
                // 400 mm between the last branch and the tee end: too short for the 600 to 400 reducer, so the main keeps 600 to its end.
                DuctLinePlan plan = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S600, 0, 0, 0, 5000, 0, 0),
                    Curve(1, "SA", S400, 5000, 0, 0, 5400, 0, 0),
                    Curve(2, "SA", S300, 5000, 0, 0, 5000, 4000, 0),
                    Curve(3, "SA", S300, 5400, 0, 0, 5400, -4000, 0),
                    Curve(4, "SA", S300, 5400, 0, 0, 5400, 4000, 0));
                DuctLineRun main = plan.Runs.First(r => r.Points[0].X == 0);
                Check.True("dl tee end solved", plan.Runs.All(r => r.Ok), string.Join("|", plan.Reports));
                Check.Equal("dl tee end keeps 600", "600x300 600x300", string.Join(" ", main.Sizes.Select(s => s.Label)));
                Check.Equal("dl tee end points", "0,0 5000,0 5650,0", Pts(main.Points));
                Check.Equal("dl tee end taps on the 600 walls", "-300 300",
                    string.Join(" ", plan.Runs.Where(r => r.StartsWithTap && r.Points[0].X == 5400).Select(r => r.Points[0].Y).OrderBy(y => y)));
            });
        }

        private static string Main(DuctLinePlan plan)
        {
            DuctLineRun main = plan.Runs.First(r => !r.StartsWithTap);
            return Pts(main.Points) + (main.Ok ? "" : " " + main.Error) + (main.Result.Fittings.Count > 0 ? " fittings" : "");
        }

        // S3 (docs/DUCTLINE_SHOE_PLAN.md): lines a little off each other end up on one centre line.
        private static void AlignLines()
        {
            Check.Case("dl align", () =>
            {
                Check.Equal("dl align 30 mm", "0,0 5000,0 10000,0",
                    Main(Plan(new Vec2(0, 0), Curve(0, "SA", S400, 0, 0, 0, 5000, 0, 0), Curve(1, "SA", S400, 5000, 30, 0, 10000, 30, 0))));
                Check.Equal("dl align 90 mm, no small elbow", "0,0 5000,0 10000,0",
                    Main(Plan(new Vec2(0, 0), Curve(0, "SA", S400, 0, 0, 0, 5000, 0, 0), Curve(1, "SA", S400, 5000, 90, 0, 10000, 90, 0))));
                Check.Equal("dl align a 60 mm step in one polyline", "0,0 5000,0 10000,0",
                    Main(Plan(new Vec2(0, 0), Curve(0, "SA", S400, 0, 0, 0, 5000, 0, 0, 5000, 60, 0, 10000, 60, 0))));
                Check.Equal("dl align a slanted step 80 mm over 300", "0,0 5000,0 5300,0 10000,0",
                    Main(Plan(new Vec2(0, 0), Curve(0, "SA", S400, 0, 0, 0, 5000, 0, 0, 5300, 80, 0, 10000, 80, 0))));
                Check.Equal("dl align a slightly tilted line", "0,0 5000,0 10000,0",
                    Main(Plan(new Vec2(0, 0), Curve(0, "SA", S400, 0, 0, 0, 5000, 0, 0, 10000, 35, 0))));
                Check.Equal("dl align follows a much longer line", "0,0 500,9 10500,184",
                    Main(Plan(new Vec2(0, 0), Curve(0, "SA", S400, 0, 0, 0, 500, 0, 0), Curve(1, "SA", S400, 500, 0, 0, 10500, 175, 0))));
                DuctLinePlan reducer = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S600, 0, 0, 0, 5000, 0, 0), Curve(1, "SA", S400, 5000, -40, 0, 10000, -40, 0));
                Check.True("dl align sizes differ too", reducer.Runs[0].Points.All(p => Math.Abs(p.Y) < 1e-6), Pts(reducer.Runs[0].Points));
                Check.True("dl align reported", reducer.Reports.Any(r => r.Contains("one centre line (moved up to 40 mm)")), string.Join("|", reducer.Reports));
                DuctLinePlan exact = Plan(new Vec2(0, 0), Curve(0, "SA", S400, 0, 0, 0, 5000, 0, 0), Curve(1, "SA", S400, 5000, 0, 0, 10000, 0, 0));
                Check.Equal("dl nothing to align", 0, exact.Reports.Count);
            });
        }

        private static void AlignKeepsBranches()
        {
            Check.Case("dl align branches", () =>
            {
                // The branches keep their lines: the nodes slide along the main.
                DuctLinePlan plan = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S600, 0, 0, 0, 5000, 0, 0),
                    Curve(1, "SA", S600, 5000, 60, 0, 10000, 60, 0, 10000, 5000, 0),
                    Curve(2, "SA", S300, 3000, 0, 0, 3000, -3000, 0),
                    Curve(3, "SA", S300, 7000, 60, 0, 7000, -3000, 0),
                    Curve(4, "SA", S300, 8000, 60, 0, 8000, 3000, 0));
                DuctLineRun main = plan.Runs.First(r => !r.StartsWithTap);
                Check.Equal("dl align main", "0,0 3000,0 5000,0 7000,0 8000,0 10000,0 10000,5000", Pts(main.Points));
                Check.Equal("dl align branches straight", "3000,-300 3000,-3000 7000,-300 7000,-3000 8000,300 8000,3000",
                    string.Join(" ", plan.Runs.Where(r => r.StartsWithTap).OrderBy(r => r.Points[0].X).Select(r => Pts(r.Points))));

                // A turn whose next line starts 40 mm beside the end: both legs square, no tilt.
                DuctLinePlan corner = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S400, 0, 0, 0, 5000, 0, 0), Curve(1, "SA", S400, 5040, 0, 0, 5040, 4000, 0));
                Check.Equal("dl align corner", "0,0 5040,0 5040,4000", Pts(corner.Runs[0].Points));

                // A flexible duct still reaches the end of the line as drawn.
                DuctLinePlan flex = DuctLinePlanner.Plan(new[]
                {
                    Curve(0, "SA", S400, 0, 0, 0, 5000, 0, 0), Curve(1, "SA", S400, 5000, 80, 0, 10000, 80, 0)
                }, new Vec2(0, 0), new DuctLineSettings { FlexToTerminals = true, FlexMm = 1000 });
                Check.Equal("dl align flex", "9000,0 10000,80", Pts(new[] { flex.Runs[0].Flex.Start, flex.Runs[0].Flex.End }));
                Check.True("dl align flex leaves along the duct", flex.Runs[0].Flex.StartDir.HasValue && flex.Runs[0].Flex.StartDir.Value.X > 0.999);
            });
        }

        private static void AlignLimits()
        {
            Check.Case("dl align limits", () =>
            {
                // A 300 mm offset may be on purpose: as drawn.
                DuctLinePlan offset = Plan(new Vec2(0, 0), Curve(0, "SA", S300, 0, 0, 0, 5000, 0, 0, 6000, 300, 0, 10000, 300, 0));
                Check.Equal("dl 300 mm offset kept", "0,0 5000,0 6000,300 10000,300", Pts(offset.Runs[0].Points));
                DuctLinePlan tilted = Plan(new Vec2(0, 0), Curve(0, "SA", S400, 0, 0, 0, 5000, 0, 0, 10000, 150, 0));
                Check.Equal("dl 150 mm off at the end kept", "0,0 5000,0 10000,150", Pts(tilted.Runs[0].Points));
                Check.True("dl 150 mm off reported", tilted.Reports.Any(r => r.Contains("150 mm off each other")), string.Join("|", tilted.Reports));
            });
        }

        private static void AlignRoundMain()
        {
            Check.Case("dl round main keeps the cone", () =>
            {
                DuctLinePlan plan = Plan(new Vec2(0, 0),
                    Curve(0, "SA", DuctSize.Round(500), 0, 0, 0, 10000, 0, 0), Curve(1, "SA", DuctSize.Round(250), 5000, 0, 0, 5000, 4000, 0));
                DuctLineRun branch = plan.Runs.Single(r => r.StartsWithTap);
                Check.True("dl round main flagged", branch.TapMainRound);
                Check.Near("dl cone lead 203", 250 + 203, branch.Result.Straights[0].Start.Y);
                DuctLinePlan shoe = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S600, 0, 0, 0, 10000, 0, 0), Curve(1, "SA", DuctSize.Round(250), 5000, 0, 0, 5000, 4000, 0));
                branch = shoe.Runs.Single(r => r.StartsWithTap);
                Check.False("dl rectangular main not flagged", branch.TapMainRound);
                Check.Near("dl shoe lead 125", 300 + 125, branch.Result.Straights[0].Start.Y);
            });
        }

        private static void UntaggedAndRoot()
        {
            Check.Case("dl untagged and root", () =>
            {
                DuctLinePlan plan = DuctLinePlanner.Plan(new[] { Curve(0, "", null, 0, 0, 0, 6000, 0, 0) }, new Vec2(0, 0),
                    new DuctLineSettings { DefaultSize = S400 });
                Check.Equal("dl untagged counted", 1, plan.UntaggedCurves);
                Check.Equal("dl default size used", "400x300", plan.Runs[0].Sizes[0].Label);
                Check.True("dl untagged group has no system layer", DuctLinePlanner.LayerForSystem(plan.Runs[0].Group) == null);
                DuctLinePlan far = Plan(new Vec2(50000, 50000), Curve(0, "SA", S600, 0, 0, 0, 6000, 0, 0));
                Check.False("dl root too far", far.Ok);
                Check.Contains("dl root message", far.Error, "Pick the start point");
            });
        }

        // N1 of docs/DUCTLINE_OFFSET_PLAN.md: a main 0-12000 with branches on both sides, offset apart along it.
        private static DuctLineNetwork TwoSides(double offset, DuctSize after, bool reversed = false, params double[] breaks)
        {
            List<DuctLineCurve> curves = new List<DuctLineCurve>
            {
                Curve(1, "SA", S300, 5000, 0, 0, 5000, 3000, 0),
                Curve(2, "SA", S300, 5000 + offset, 0, 0, 5000 + offset, -3000, 0)
            };
            double from = 0;
            foreach (double at in breaks.Concat(new double[] { 12000 }))
            {
                curves.Add(Curve(10 + curves.Count, "SA", S600, from, 0, 0, at, 0, 0));
                from = at;
            }

            if (reversed)
                curves.Reverse();
            DuctLineNetwork network = DuctLinePlanner.BuildNetwork(curves, new Vec2(0, 0), new DuctLineSettings());
            foreach (DuctLineSegment segment in network.Segments.Where(s => s.Curve >= 10))
                network.SetSize(segment.Index, segment.Start.X < 1 ? DuctSize.Rect(650, 300) : after, null);
            return network;
        }

        private static void OffsetTees()
        {
            Check.Case("dl offset tees", () =>
            {
                DuctSize after = S400;
                foreach (double offset in new double[] { 102, 200, 400, 600 })
                {
                    string name = "dl offset " + offset.ToString("0") + " ";
                    DuctLinePlan plan = DuctLinePlanner.Layout(TwoSides(offset, after), new DuctLineSettings());
                    Check.Equal(name + "tees", 2, plan.Tees);
                    Check.True(name + "all runs drawn", plan.Runs.All(r => r.Ok), string.Join("|", plan.Reports));
                    DuctLineRun main = plan.Runs.Single(r => !r.StartsWithTap);
                    Check.Equal(name + "sizes", "650x300 650x300 650x300 400x300", string.Join(" ", main.Sizes.Select(s => s.Label)));
                    Check.Near(name + "reducer 200 mm after the second tee", 5200 + offset, main.Points[3].X, 1e-6);
                    DuctLineRun second = plan.Runs.Single(r => r.StartsWithTap && r.TapOutward.Y < 0);
                    Check.Equal(name + "second tap on the larger wall", (5000 + offset).ToString("0") + ",-325", Pts(second.Points.Take(1)));
                    Check.True(name + "reported", plan.Reports.Any(r => r.Contains("keeps 650x300 instead of 400x300")), string.Join("|", plan.Reports));
                    Check.False(name + "no overlap left", plan.Reports.Any(r => r.Contains("overlap")), string.Join("|", plan.Reports));
                }

                DuctLinePlan wide = DuctLinePlanner.Layout(TwoSides(900, after), new DuctLineSettings());
                Check.Equal("dl offset 900 reducer stays between the tees", "650x300 650x300 400x300 400x300",
                    string.Join(" ", wide.Runs.Single(r => !r.StartsWithTap).Sizes.Select(s => s.Label)));
                Check.Equal("dl offset 900 nothing to report", 0, wide.Reports.Count);
            });
        }

        private static void OffsetTeesWelded()
        {
            Check.Case("dl offset tees inside the weld tolerance", () =>
            {
                foreach (bool reversed in new[] { false, true })
                {
                    foreach (double[] breaks in new[] { new double[0], new double[] { 5000 }, new double[] { 5060 }, new double[] { 5030 } })
                    {
                        string name = "dl weld " + (reversed ? "reversed " : "") + string.Join(",", breaks.Select(b => b.ToString("0"))) + " ";
                        DuctLinePlan plan = DuctLinePlanner.Layout(TwoSides(60, S400, reversed, breaks), new DuctLineSettings());
                        Check.True(name + "all runs drawn", plan.Runs.Count == 3 && plan.Runs.All(r => r.Ok), string.Join("|", plan.Reports));
                        Check.Equal(name + "upper branch as drawn", "5000,325 5000,3000",
                            Pts(plan.Runs.Single(r => r.StartsWithTap && r.TapOutward.Y > 0).Points));
                        Check.Equal(name + "lower branch as drawn", "5060,-325 5060,-3000",
                            Pts(plan.Runs.Single(r => r.StartsWithTap && r.TapOutward.Y < 0).Points));
                        Check.True(name + "main straight", plan.Runs.Single(r => !r.StartsWithTap).Points.All(p => p.Y == 0));
                    }
                }

                // One branch beside the break of the main: the break moves to the branch, no extra node.
                DuctLinePlan one = Plan(new Vec2(0, 0), Curve(0, "SA", S600, 0, 0, 0, 5000, 0, 0), Curve(1, "SA", S600, 5000, 0, 0, 12000, 0, 0),
                    Curve(2, "SA", S300, 5060, 40, 0, 5060, 3000, 0));
                Check.Equal("dl weld break moves", "0,0 5060,0 12000,0", Pts(one.Runs.Single(r => !r.StartsWithTap).Points));
                Check.Equal("dl weld branch as drawn", "5060,300 5060,3000", Pts(one.Runs.Single(r => r.StartsWithTap).Points));
                // A corner drawn with a small overshoot is still a corner, not a tee.
                DuctLinePlan corner = Plan(new Vec2(0, 0), Curve(0, "SA", S600, 0, 0, 0, 5000, 0, 0), Curve(1, "SA", S600, 4950, 0, 0, 4950, 4000, 0));
                Check.Equal("dl weld corner is one run", 1, corner.Runs.Count);
            });
        }

        private static void OffsetTeesChain()
        {
            Check.Case("dl offset tees in a chain", () =>
            {
                // Four branches 150 mm apart, the main reducing at each: one reducer after the last.
                List<DuctLineCurve> curves = new List<DuctLineCurve> { Curve(0, "SA", S600, 0, 0, 0, 12000, 0, 0) };
                for (int i = 0; i < 4; i++)
                    curves.Add(Curve(1 + i, "SA", S300, 5000 + 150 * i, 0, 0, 5000 + 150 * i, i % 2 == 0 ? 3000 : -3000, 0));
                DuctLineNetwork network = DuctLinePlanner.BuildNetwork(curves, new Vec2(0, 0), new DuctLineSettings());
                int[] widths = { 700, 600, 500, 400, 300 };
                int at = 0;
                foreach (DuctLineSegment segment in network.Segments.Where(s => s.Curve == 0).OrderBy(s => s.Start.X))
                {
                    DuctSize size = DuctSize.Rect(widths[at++], 300);
                    network.SetSize(segment.Index, size, new DuctFlowData { CmH = 1000, Velocity = 5, PaPerM = 1 });
                }

                DuctLinePlan plan = DuctLinePlanner.Layout(network, new DuctLineSettings());
                DuctLineRun main = plan.Runs.Single(r => !r.StartsWithTap);
                Check.True("dl chain drawn", plan.Runs.All(r => r.Ok), string.Join("|", plan.Reports));
                Check.Equal("dl chain sizes", "700x300 700x300 700x300 700x300 700x300 300x300", string.Join(" ", main.Sizes.Select(s => s.Label)));
                Check.Equal("dl chain one reducer", 1, main.Result.Fittings.Count(f => f.Kind == RouteFitting.TransitionKind));
                Check.Equal("dl chain flow follows the sizes", main.Sizes.Count, main.Flows.Count);
                Check.Near("dl chain velocity in the larger duct", 5 * 600.0 / 700.0, main.Flows[1].Velocity, 1e-6);
                Check.True("dl chain taps on the 700 wall", plan.Runs.Where(r => r.StartsWithTap).All(r => System.Math.Abs(r.Points[0].Y) == 350));
            });
        }

        private static void LabelTexts()
        {
            Check.Case("dl labels", () =>
            {
                DuctLineNetwork network = DuctLinePlanner.BuildNetwork(new[]
                {
                    Curve(0, "SA", S600, 0, 0, 0, 12000, 0, 0, 12000, 5000, 0),
                    Curve(1, "SA", S300, 3000, 0, 0, 3000, 3000, 0), Curve(2, "SA", S300, 8000, 0, 0, 8000, 3000, 0)
                }, new Vec2(0, 0), new DuctLineSettings());
                int n = 0;
                foreach (DuctLineSegment segment in network.Segments.Where(s => s.Curve == 0).OrderBy(s => s.Start.X).ThenBy(s => s.Start.Y))
                    network.SetSize(segment.Index, n < 2 ? S600 : S400, new DuctFlowData { CmH = 3000 - 1000 * n++, Velocity = 5, PaPerM = 1 });
                DuctLineRun main = DuctLinePlanner.Layout(network, new DuctLineSettings()).Runs.Single(r => !r.StartsWithTap);
                Check.Equal("dl label points", "0,0 3000,0 8000,0 8200,0 12000,0 12000,5000", Pts(main.Points));
                Check.Equal("dl labels with the airflow", "0:600x300 / 3000 CMH|1:600x300 / 2000 CMH|3:400x300 / 1000 CMH|4:400x300 / 0 CMH",
                    string.Join("|", DuctLinePlanner.Labels(main, true).Select(l => l.Key + ":" + l.Value)));
                Check.Equal("dl size labels, one per straight stretch", "1:600x300|3:400x300|4:400x300",
                    string.Join("|", DuctLinePlanner.Labels(main, false).Select(l => l.Key + ":" + l.Value)));
                DuctLineRun tags = Plan(new Vec2(0, 0), Curve(0, "SA", S600, 0, 0, 0, 5000, 0, 0)).Runs[0];
                Check.Equal("dl no airflow, no airflow label", 0, DuctLinePlanner.Labels(tags, true).Count);
                Check.Equal("dl size label without airflow", "600x300", DuctLinePlanner.Labels(tags, false)[0].Value);
                DuctLineOptions o = DuctLineOptions.Deserialize(new DuctLineOptions { SizeLabels = true, LabelHeight = 200 }.Serialize());
                Check.True("dl label options kept", o.SizeLabels && o.LabelHeight == 200);
                Check.False("dl labels off by default", DuctLineOptions.Deserialize("size=300x300\n").SizeLabels);
                Check.True("dl airflow in the labels by default", DuctSizingOptions.Deserialize("labels=1\n").LabelFlow);
                Check.False("dl size only kept", DuctSizingOptions.Deserialize(new DuctSizingOptions { LabelFlow = false }.Serialize()).LabelFlow);
            });
        }

        private static DuctLineExisting Old(DuctSize size, double x, double y, double angle, double length, double elevation = 0)
        {
            return new DuctLineExisting
            {
                Size = size,
                Geometry = new DuctGeometry(new Vec2(x, y), Vec2.FromAngle(angle * System.Math.PI / 180), length, size.Width),
                Elevation = elevation
            };
        }

        private static string Ends(IList<DuctLineExisting> ducts, params Vec2[] fittings)
        {
            return Pts(DuctLinePlanner.OpenEnds(ducts, fittings).Select(e => e.Face));
        }

        private static void OpenEnds()
        {
            Check.Case("dl open ends", () =>
            {
                Check.Equal("dl one duct, two ends", "-3000,0 0,0", Ends(new[] { Old(S600, -3000, 0, 0, 3000) }));
                Check.Equal("dl two ducts end to end", "-3000,0 2000,0", Ends(new[] { Old(S600, -3000, 0, 0, 3000), Old(S600, 0, 0, 0, 2000) }));
                Check.Equal("dl a fitting on the face", "-3000,0", Ends(new[] { Old(S600, -3000, 0, 0, 3000) }, new Vec2(0, 300), new Vec2(0, -300)));
                Check.Equal("dl one corner is not a fitting", "-3000,0 0,0", Ends(new[] { Old(S600, -3000, 0, 0, 3000) }, new Vec2(0, 300)));
            });
        }

        private static DuctLinePlan Continue(DuctLineExisting old, params DuctLineCurve[] curves)
        {
            return DuctLinePlanner.Plan(curves, new Vec2(0, 0), new DuctLineSettings(), null, DuctLinePlanner.OpenEnds(new[] { old }, null));
        }

        private static void ContinueExisting()
        {
            Check.Case("dl continue an existing duct", () =>
            {
                // 80 mm off and 200 mm away: the straight part moves, the branch and the part after the turn keep their lines.
                DuctLineCurve main = Curve(0, "SA", S600, 0, 80, 0, 8000, 80, 0, 8000, 5000, 0);
                DuctLineCurve branch = Curve(1, "SA", S300, 4000, 80, 0, 4000, -3000, 0);
                DuctLinePlan plan = Continue(Old(S600, -3200, 0, 0, 3000), main, branch);
                DuctLineRun run = plan.Runs.Single(r => !r.StartsWithTap);
                Check.True("dl continue drawn", plan.Runs.All(r => r.Ok), string.Join("|", plan.Reports));
                Check.Equal("dl continue on the centre line", "-200,0 4000,0 8000,0 8000,5000", Pts(run.Points));
                Check.Equal("dl continue branch keeps its line", "4000,-300 4000,-3000", Pts(plan.Runs.Single(r => r.StartsWithTap).Points));
                Check.Equal("dl continue same size, only the elbow", RouteFitting.ElbowKind, string.Join(",", run.Result.Fittings.Select(f => f.Kind)));
                Check.Near("dl continue starts at the face", -200, run.Result.Straights[0].Start.X, 1e-6);
                Check.True("dl continue reported", plan.Reports.Any(r => r.Contains("continues the existing 600x300 duct") && r.Contains("80 mm")),
                    string.Join("|", plan.Reports));

                // The block drawn the other way round (its start is the open end), the line starting inside the duct, another size.
                DuctLinePlan other = Continue(Old(DuctSize.Rect(800, 300), 100, 0, 180, 3000), main, branch);
                run = other.Runs.Single(r => !r.StartsWithTap);
                Check.Equal("dl continue from the block start", "100,0 4000,0 8000,0 8000,5000", Pts(run.Points));
                RouteFitting reducer = run.Result.Fittings.Single(f => f.Kind == RouteFitting.TransitionKind);
                Check.Equal("dl continue reducer", "800x300>600x300", reducer.SizeText);
                Check.Near("dl continue duct after the reducer", 100 + DuctFittings.ConcentricLength(DuctSize.Rect(800, 300), S600, new FittingSettings()),
                    run.Result.Straights[0].Start.X, 1e-6);

                // The first branch right after the joint: the old size goes on past it.
                DuctLinePlan near = Continue(Old(DuctSize.Rect(800, 300), -3000, 0, 0, 3000), main, Curve(1, "SA", S300, 500, 80, 0, 500, -3000, 0));
                run = near.Runs.Single(r => !r.StartsWithTap);
                Check.Equal("dl continue carries the old size", "800x300 800x300 600x300 600x300", string.Join(" ", run.Sizes.Select(s => s.Label)));
                Check.Equal("dl continue branch on the old width", "500,-400 500,-3000", Pts(near.Runs.Single(r => r.StartsWithTap).Points));

                // Too short for the reducer: drawn without it, reported.
                DuctLinePlan tight = Continue(Old(DuctSize.Rect(800, 300), -3000, 0, 0, 3000), Curve(0, "SA", S600, 0, 0, 0, 300, 0, 0));
                Check.True("dl continue without reducer", tight.Runs[0].Ok && tight.Runs[0].Result.Fittings.Count == 0
                    && tight.Reports.Any(r => r.StartsWith("No reducer from the existing 800x300")), string.Join("|", tight.Reports));
            });
        }

        private static void ContinueRefused()
        {
            Check.Case("dl existing duct not continued", () =>
            {
                DuctLineCurve main = Curve(0, "SA", S600, 0, 0, 0, 8000, 0, 0);
                System.Func<DuctLineExisting, string> start = old =>
                {
                    DuctLinePlan plan = Continue(old, main);
                    return Pts(plan.Runs[0].Points.Take(1)) + (plan.Runs[0].Previous == null ? "" : " joined")
                        + (plan.Reports.Any(r => r.Contains("not joined")) ? " reported" : "");
                };
                Check.Equal("dl joined", "-100,20 joined", start(Old(S600, -3100, 20, 0, 3000)));
                Check.Equal("dl too far along", "0,0", start(Old(S600, -3600, 0, 0, 3000)));
                Check.Equal("dl too far aside", "0,0", start(Old(S600, -3000, 310, 0, 3000)));
                Check.Equal("dl square to it", "0,0", start(Old(S600, 0, -3000, 90, 3000)));
                Check.Equal("dl back over the duct", "0,0", start(Old(S600, 0, 0, 0, 3000)));
                Check.Equal("dl another elevation", "0,0 reported", start(Old(S600, -3000, 0, 0, 3000, 2700)));
                Check.Equal("dl at an angle", "0,0 reported", start(Old(S600, -3000, 0, 3, 3000)));
                DuctLinePlan off = DuctLinePlanner.Plan(new[] { main }, new Vec2(0, 0), new DuctLineSettings { ContinueExisting = false }, null,
                    DuctLinePlanner.OpenEnds(new[] { Old(S600, -3100, 20, 0, 3000) }, null));
                Check.Equal("dl option off", "0,0 8000,0", Pts(off.Runs[0].Points));
                Check.True("dl option on by default", DuctLineOptions.Deserialize("size=300x300\n").ContinueExisting);
                Check.False("dl option kept", DuctLineOptions.Deserialize(new DuctLineOptions { ContinueExisting = false }.Serialize()).ContinueExisting);
            });
        }

        private static void OffsetTeesError()
        {
            Check.Case("dl error names the place", () =>
            {
                DuctLinePlan plan = Plan(new Vec2(0, 0),
                    Curve(0, "SA", S600, 0, 0, 0, 10000, 0, 0),
                    Curve(1, "SA", S300, 5000, 0, 0, 5000, 200, 0));
                DuctLinePlan bends = Plan(new Vec2(0, 0), Curve(0, "SA", S600, 0, 0, 0, 5000, 0, 0, 5000, 200, 0, 9000, 200, 0));
                Check.True("dl segment named", bends.Reports.Any(r => r.Contains("It is the segment from (5000, 0) to (5000, 200).")),
                    string.Join("|", bends.Reports.Concat(plan.Reports)));
            });
        }

        private static void Options()
        {
            Check.Case("dl options", () =>
            {
                DuctLineOptions o = new DuctLineOptions { SizeText = "D250", Layer = "EIA_1 RETURN AIR", WeldTolerance = 50, EraseLines = true };
                DuctLineOptions back = DuctLineOptions.Deserialize(o.Serialize());
                Check.Equal("dl size", "D250", back.SizeText);
                Check.Equal("dl layer", "EIA_1 RETURN AIR", back.Layer);
                Check.Near("dl weld", 50, back.WeldTolerance);
                Check.True("dl erase", back.EraseLines);
                DuctSize size;
                Check.True("dl round parsed", back.TryGetSize(out size) && size.IsRound);
                DuctLineOptions bad = DuctLineOptions.Deserialize("size=abc\nweld=0\n");
                Check.Equal("dl bad size ignored", "300x300", bad.SizeText);
                Check.Near("dl bad weld ignored", 100, bad.WeldTolerance);
                string error;
                Check.False("dl invalid size", new DuctLineOptions { SizeText = "x" }.IsValid(out error));
            });
        }
    }
}
