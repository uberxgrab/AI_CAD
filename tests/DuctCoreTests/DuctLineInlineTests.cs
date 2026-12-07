using System.Collections.Generic;
using System.Linq;
using HvacAiCadAddin.Ducts;

namespace DuctCoreTests
{
    /// <summary>HVACDUCTLINE L1-L2 (docs/DUCTLINE_FIX_PLAN.md): inline diffusers and reducers clear of taps.</summary>
    internal static class DuctLineInlineTests
    {
        private static readonly DuctSize S600 = DuctSize.Rect(600, 300);
        private static readonly DuctSize S500 = DuctSize.Rect(500, 300);
        private static readonly DuctSize S400 = DuctSize.Rect(400, 300);
        private static readonly DuctSize S300 = DuctSize.Rect(300, 300);

        public static void Run()
        {
            TagsMode();
            SizedMode();
            Ignored();
            WeldedAndMerged();
            SizingFlows();
            NoShiftWhenTooShort();
            TapDoesNotFit();
            RoundBranch();
            CornerDiffuser();
        }

        private static DuctLineCurve Curve(int id, string system, DuctSize size, params double[] xy)
        {
            DuctLineCurve curve = new DuctLineCurve { Id = id, System = system, Size = size, Layer = "M-DUCT" };
            for (int i = 0; i + 1 < xy.Length; i += 2)
                curve.Vertices.Add(new OutlineVertex(xy[i], xy[i + 1], 0));
            return curve;
        }

        private static DuctLineDiffuser Diffuser(double x, double y, double alongLength = 0)
        {
            DuctLineDiffuser d = new DuctLineDiffuser { Point = new Vec2(x, y), Name = "Diffuser" };
            if (alongLength > 0)
            {
                d.HasExtents = true;
                d.Min = new Vec2(x - alongLength / 2, y - 150);
                d.Max = new Vec2(x + alongLength / 2, y + 150);
            }

            return d;
        }

        private static string Pts(IEnumerable<Vec2> points)
        {
            return string.Join(" ", points.Select(p => p.X.ToString("0.#") + "," + p.Y.ToString("0.#")));
        }

        private static bool Reported(DuctLinePlan plan, string fragment)
        {
            return plan.Reports.Any(r => r.Contains(fragment));
        }

        private static List<DuctLineDiffuser> TwoDiffusers()
        {
            return new List<DuctLineDiffuser> { Diffuser(3000, 200), Diffuser(6000, 0, 600) };
        }

        private static DuctLineNetwork Main(IList<DuctLineDiffuser> diffusers, DuctSize size)
        {
            return DuctLinePlanner.BuildNetwork(new[] { Curve(0, "SA", size, 0, 0, 10000, 0) }, new Vec2(0, 0),
                new DuctLineSettings(), diffusers);
        }

        private static void TagsMode()
        {
            Check.Case("dli tags mode", () =>
            {
                DuctLineNetwork network = Main(TwoDiffusers(), S600);
                Check.True("dli network ok", network.Ok, network.Error);
                Check.Equal("dli three segments", 3, network.Segments.Count);
                Check.Equal("dli three terminals", 3, network.Terminals.Count);
                Check.Equal("dli leaf first", 1, network.Terminals.Count(t => !t.Inline));
                Check.False("dli first terminal is the leaf", network.Terminals[0].Inline);
                Check.Near("dli leaf at the end", 10000, network.Terminals[0].Point.X);
                Check.Equal("dli inline terminals", "3000,0 6000,0",
                    Pts(network.Terminals.Where(t => t.Inline).Select(t => t.Point).OrderBy(p => p.X)));
                DuctLinePlan plan = DuctLinePlanner.Layout(network, new DuctLineSettings());
                Check.True("dli plan ok", plan.Ok, plan.Error);
                Check.Equal("dli one run", 1, plan.Runs.Count);
                Check.Equal("dli equal pieces merged back", "0,0 10000,0", Pts(plan.Runs[0].Points));
                Check.True("dli run solved", plan.Runs[0].Ok, plan.Runs[0].Error);
            });
        }

        private static DuctLinePlan Sized(IList<DuctLineDiffuser> diffusers, out DuctLineNetwork network, DuctLineSettings settings = null)
        {
            settings = settings ?? new DuctLineSettings();
            network = Main(diffusers, S600);
            DuctSize[] sizes = { S600, S500, S400 };
            double[] cmh = { 3000, 2000, 1000 };
            for (int i = 0; i < 3; i++)
                network.SetSize(i, sizes[i], new DuctFlowData { CmH = cmh[i], PaPerM = 0.5, Velocity = 4 });
            return DuctLinePlanner.Layout(network, settings);
        }

        private static void SizedMode()
        {
            Check.Case("dli sized mode", () =>
            {
                DuctLineNetwork network;
                DuctLinePlan plan = Sized(TwoDiffusers(), out network);
                Check.True("dli sized ok", plan.Ok, plan.Error);
                DuctLineRun run = plan.Runs.Single();
                Check.True("dli sized solved", run.Ok, run.Error);
                Check.Equal("dli reducers 350 mm (300 half + 50) after the diffusers",
                    "0,0 3000,0 3350,0 6000,0 6350,0 10000,0", Pts(run.Points));
                Check.True("dli extra pieces 1 and 3", run.ExtraPieces.SetEquals(new[] { 1, 3 }),
                    string.Join(",", run.ExtraPieces));
                Check.True("dli transition at vertex 2", run.Result.Fittings.Any(f => f.Kind == RouteFitting.TransitionKind && f.Vertex == 2));
                Check.True("dli transition at vertex 4", run.Result.Fittings.Any(f => f.Kind == RouteFitting.TransitionKind && f.Vertex == 4));
                Check.Equal("dli six points five sizes", 5, run.Sizes.Count);
                Check.Equal("dli inserted piece 1 keeps the incoming size", S600.Label, run.Sizes[1].Label);
                Check.Equal("dli inserted piece 3 keeps the incoming size", S500.Label, run.Sizes[3].Label);
                Check.Near("dli piece 1 flow = outgoing CMH", 2000, run.Flows[1].CmH);
                Check.Near("dli piece 3 flow = outgoing CMH", 1000, run.Flows[3].CmH);
                Check.Near("dli piece 0 flow", 3000, run.Flows[0].CmH);
            });
        }

        private static void Ignored()
        {
            Check.Case("dli ignored diffusers", () =>
            {
                DuctLineNetwork near = Main(new List<DuctLineDiffuser> { Diffuser(9800, 100) }, S600);
                Check.Equal("dli diffuser near the leaf end gives no inline terminal", 0, near.Terminals.Count(t => t.Inline));
                Check.Equal("dli one segment", 1, near.Segments.Count);
                DuctLineNetwork off = Main(new List<DuctLineDiffuser> { Diffuser(5000, 900) }, S600);
                Check.Equal("dli diffuser 900 mm off ignored", 0, off.Terminals.Count(t => t.Inline));
                Check.Equal("dli still one segment", 1, off.Segments.Count);

                DuctLineNetwork plain = Main(null, S600);
                DuctLineNetwork empty = Main(new List<DuctLineDiffuser>(), S600);
                DuctLinePlan a = DuctLinePlanner.Layout(plain, new DuctLineSettings());
                DuctLinePlan b = DuctLinePlanner.Layout(empty, new DuctLineSettings());
                Check.Equal("dli null same as none: points", Pts(a.Runs[0].Points), Pts(b.Runs[0].Points));
                Check.Equal("dli null same as none: terminals", plain.Terminals.Count, empty.Terminals.Count);
                DuctLinePlan c = DuctLinePlanner.Plan(new[] { Curve(0, "SA", S600, 0, 0, 10000, 0) }, new Vec2(0, 0), new DuctLineSettings());
                Check.Equal("dli Plan without the argument", Pts(a.Runs[0].Points), Pts(c.Runs[0].Points));
                Check.Equal("dli reports equal", a.Reports.Count, c.Reports.Count);
            });
        }

        private static void WeldedAndMerged()
        {
            Check.Case("dli welded to a node", () =>
            {
                // A tee at (5000,0): a diffuser 60 mm from it (within the 100 mm weld tolerance) marks that node.
                DuctLineCurve[] curves =
                {
                    Curve(0, "SA", S600, 0, 0, 5000, 0), Curve(1, "SA", S600, 5000, 0, 10000, 0), Curve(2, "SA", S300, 5000, 0, 5000, 4000)
                };
                DuctLineNetwork without = DuctLinePlanner.BuildNetwork(curves, new Vec2(0, 0), new DuctLineSettings());
                DuctLineNetwork with = DuctLinePlanner.BuildNetwork(curves, new Vec2(0, 0), new DuctLineSettings(),
                    new List<DuctLineDiffuser> { Diffuser(4940, -150) });
                Check.Equal("dli no new node at a tee", without.NodeCount, with.NodeCount);
                Check.Equal("dli no new segment at a tee", without.Segments.Count, with.Segments.Count);
                DuctLineTerminal inline = with.Terminals.Single(t => t.Inline);
                Check.Equal("dli the tee node is inline", "5000,0", Pts(new[] { inline.Point }));

                // An elbow at (5000,0).
                DuctLineNetwork elbow = DuctLinePlanner.BuildNetwork(new[] { Curve(0, "SA", S600, 0, 0, 5000, 0, 5000, 4000) },
                    new Vec2(0, 0), new DuctLineSettings(), new List<DuctLineDiffuser> { Diffuser(5030, 20) });
                Check.Equal("dli elbow node is inline", 1, elbow.Terminals.Count(t => t.Inline));
                Check.Equal("dli elbow: two segments", 2, elbow.Segments.Count);
            });

            Check.Case("dli two diffusers 50 mm apart", () =>
            {
                DuctLineNetwork network = Main(new List<DuctLineDiffuser> { Diffuser(4000, 100), Diffuser(4050, 100) }, S600);
                Check.Equal("dli one inline node", 1, network.Terminals.Count(t => t.Inline));
                Check.Equal("dli two segments", 2, network.Segments.Count);
            });
        }

        private static void SizingFlows()
        {
            Check.Case("dli sizing with an inline terminal", () =>
            {
                DuctLineNetwork network = Main(new List<DuctLineDiffuser> { Diffuser(3000, 100) }, null);
                Check.Equal("dli two terminals", 2, network.Terminals.Count);
                double?[] flows = network.Terminals.Select(t => (double?)(t.Inline ? 300 : 200)).ToArray();
                DuctNetworkSizing sizing = DuctNetworkSizing.Compute(network, flows, DuctSizingSettings.ForPreset(DuctPreset.Supply),
                    null, null, false);
                Check.Equal("dli two rows", 2, sizing.Segments.Count);
                Check.Near("dli terminals add up", 500, sizing.TerminalTotalCmh);
                Check.Near("dli upstream segment 500", 500, sizing.Segments.Single(r => network.Segments[r.Segment].Start.X < 1).FlowCmh);
                Check.Near("dli downstream segment 200", 200, sizing.Segments.Single(r => network.Segments[r.Segment].Start.X > 1).FlowCmh);
            });
        }

        private static void NoShiftWhenTooShort()
        {
            Check.Case("dli reducer stays at the node", () =>
            {
                // 600 main to a tee at 5000, then 400 for 500 mm and a turn up; a 300 branch down. The 400 piece (500 mm,
                // less the elbow takeup) cannot hold a 200 mm shift.
                DuctLinePlan plan = DuctLinePlanner.Plan(new[]
                {
                    Curve(0, "SA", S600, 0, 0, 5000, 0),
                    Curve(1, "SA", S400, 5000, 0, 5500, 0, 5500, 3000),
                    Curve(2, "SA", S300, 5000, 0, 5000, -3000)
                }, new Vec2(0, 0), new DuctLineSettings());
                DuctLineRun main = plan.Runs.Single(r => !r.StartsWithTap);
                Check.Equal("dli no shift", "0,0 5000,0 5500,0 5500,3000", Pts(main.Points));
                Check.Equal("dli no extra piece", 0, main.ExtraPieces.Count);
                Check.True("dli stays-at-node report", Reported(plan, "stays at the node"), string.Join("|", plan.Reports));
                Check.True("dli still solved", main.Ok, main.Error);
            });
        }

        private static void TapDoesNotFit()
        {
            Check.Case("dli tap too close to the elbow", () =>
            {
                // Elbow at (400,0), tee at (400,500) with a 300 branch: the tap needs 300 mm of straight duct upstream.
                DuctLinePlan plan = DuctLinePlanner.Plan(new[]
                {
                    Curve(0, "SA", S600, 0, 0, 400, 0, 400, 500),
                    Curve(1, "SA", S600, 400, 500, 400, 5000),
                    Curve(2, "SA", S300, 400, 500, 3000, 500)
                }, new Vec2(0, 0), new DuctLineSettings());
                Check.True("dli tap report", Reported(plan, "tap at (400, 500) does not fit"), string.Join("|", plan.Reports));
                Check.True("dli report says 300 needed, 200 available",
                    Reported(plan, "300 mm needed, 200 mm"), string.Join("|", plan.Reports));
                Check.True("dli report point recorded", plan.ReportPoints.Any(p => p.DistanceTo(new Vec2(400, 500)) < 1e-6));
            });
        }

        private static void RoundBranch()
        {
            Check.Case("dli round branch clearance", () =>
            {
                DuctSettingsProbe settings = new DuctSettingsProbe();
                DuctSize round = DuctSize.Round(300);
                DuctLinePlan plan = DuctLinePlanner.Plan(new[]
                {
                    Curve(0, "SA", S600, 0, 0, 5000, 0),
                    Curve(1, "SA", S400, 5000, 0, 10000, 0),
                    Curve(2, "SA", round, 5000, 0, 5000, 4000)
                }, new Vec2(0, 0), settings.Settings);
                DuctLineRun main = plan.Runs.Single(r => !r.StartsWithTap);
                double d = (300 + settings.Settings.Fittings.RoundTapBaseExtra) / 2 + settings.Settings.ReducerClearance;
                Check.Equal("dli round tap shift", "0,0 5000,0 " + (5000 + d).ToString("0.#") + ",0 10000,0", Pts(main.Points));
                Check.True("dli round solved", main.Ok, main.Error);
            });
        }

        private sealed class DuctSettingsProbe
        {
            public readonly DuctLineSettings Settings = new DuctLineSettings();
        }

        private static void CornerDiffuser()
        {
            Check.Case("dli diffuser at a corner", () =>
            {
                DuctLineNetwork network = DuctLinePlanner.BuildNetwork(new[]
                {
                    Curve(0, "SA", S600, 0, 0, 5000, 0), Curve(1, "SA", S400, 5000, 0, 5000, 4000)
                }, new Vec2(0, 0), new DuctLineSettings(), new List<DuctLineDiffuser> { Diffuser(5000, 50) });
                DuctLinePlan plan = DuctLinePlanner.Layout(network, new DuctLineSettings());
                Check.True("dli corner ok", plan.Ok, plan.Error);
                DuctLineRun run = plan.Runs.Single();
                Check.Equal("dli run turns, no shift", "0,0 5000,0 5000,4000", Pts(run.Points));
                Check.Equal("dli no extra piece at a corner", 0, run.ExtraPieces.Count);
                Check.Equal("dli corner is an inline terminal", 1, network.Terminals.Count(t => t.Inline));
            });
        }
    }
}
