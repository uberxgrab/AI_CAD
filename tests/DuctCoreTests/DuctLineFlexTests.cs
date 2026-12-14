using System.Collections.Generic;
using System.Linq;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Sizing;

namespace DuctCoreTests
{
    /// <summary>HVACDUCTLINE L5-L6 (docs/DUCTLINE_FIX_PLAN.md): the flexible duct at every leaf end.</summary>
    internal static class DuctLineFlexTests
    {
        private static readonly DuctSize S600 = DuctSize.Rect(600, 300);
        private static readonly DuctSize S400 = DuctSize.Rect(400, 300);
        private static readonly DuctSize S300 = DuctSize.Rect(300, 300);

        public static void Run()
        {
            OptionOff();
            TeeBranch();
            TooShort();
            ExactLength();
            Boundaries();
            CalculateMode();
            InlineDiffuser();
            ReducerShift();
            Bullhead();
            FlexOnlyBranch();
            AngledFlexBranch();
            Dampers();
            DamperTooShort();
            Options();
            JoinedStraights();
            RoundLast();
            RoundLastTooShort();
        }

        // Plan item 2 of docs/DUCTLINE_ROUND_PLAN.md: one duct block along a main of one size past its taps.
        private static void JoinedStraights()
        {
            Check.Case("dlr joined straights", () =>
            {
                DuctLinePlan plan = Plan(new DuctLineSettings(), TeeCurves());
                Check.True("dlr join ok", plan.Ok, plan.Error);
                DuctLineRun main = plan.Runs.Single(r => !r.StartsWithTap);
                Check.Equal("dlr main: one piece to the elbow, one after it", 2, main.Result.Straights.Count);
                RouteStraight first = main.Result.Straights[0];
                Check.Equal("dlr joined piece starts at the root", "0,0", P(first.Start));
                Check.Near("dlr joined piece runs to the elbow (10000 - 300 takeup)", 9700, first.Length);
                Check.Equal("dlr joined piece keeps the first segment (its flow)", 0, first.Segment);

                DuctLinePlan sizes = Plan(new DuctLineSettings(),
                    Curve(0, S600, 0, 0, 5000, 0), Curve(1, S400, 5000, 0, 10000, 0), Curve(2, S300, 5000, 0, 5000, 4000));
                DuctLineRun reduced = sizes.Runs.Single(r => !r.StartsWithTap);
                Check.True("dlr a reducer still parts two sizes", reduced.Result.Straights.Select(s => s.Size.Label).Distinct().Count() == 2,
                    string.Join(" ", reduced.Result.Straights.Select(s => s.Size.Label)));
                Check.True("dlr no piece of no length", reduced.Result.Straights.All(s => s.Length > 1e-6));
            });
        }

        // R1 of docs/DUCTLINE_ROUND_PLAN.md: the last duct before each flexible duct is round, its diameter from the sizing.
        private static DuctLineCurve[] RoundCurves()
        {
            return new[]
            {
                Curve(0, null, 0, 0, 5000, 0),
                Curve(1, null, 5000, 0, 5000, 4000),
                Curve(2, null, 5000, 0, 12000, 0)
            };
        }

        private static void RoundLast()
        {
            Check.Case("dlr round last duct", () =>
            {
                DuctLineSettings settings = Flex();
                settings.RoundLast = true;
                DuctLineNetwork network = DuctLinePlanner.BuildNetwork(RoundCurves(), new Vec2(0, 0), settings);
                Check.True("dlr network ok", network.Ok, network.Error);
                DuctSizingSettings sizing = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                double?[] flows = { 600, 600 };
                DuctNetworkSizing off = DuctNetworkSizing.Compute(network, flows, sizing, null, null, false);
                Check.True("dlr off: all rectangular", off.Segments.All(r => !r.Size.IsRound && r.Fallback == null));
                DuctNetworkSizing on = DuctNetworkSizing.Compute(network, flows, sizing, null, null, false, null, true);
                HashSet<int> leaves = new HashSet<int>(network.Terminals.Where(t => !t.Inline).Select(t => t.Segment));
                foreach (DuctSegmentSizing row in on.Segments)
                {
                    if (leaves.Contains(row.Segment))
                    {
                        Check.True("dlr leaf row " + row.Segment + " round", row.Size.IsRound && row.Auto.IsRound, row.Size.Label);
                        Check.True("dlr leaf row " + row.Segment + " keeps the rectangular size", row.Fallback != null && !row.Fallback.IsRound);
                        Check.Equal("dlr leaf row " + row.Segment + " sized like the flexible duct (End role, D300 for 600 CMH)", "D300", row.Size.Label);
                        Check.True("dlr leaf row " + row.Segment + " End role", row.Role == FlowRole.End && row.Used.Role == FlowRole.End, row.Role.ToString());
                        DuctLineTerminal terminal = network.Terminals.First(t => !t.Inline && t.Segment == row.Segment);
                        DuctFlexSizing flex = on.Flexes.Single(f => f.Terminal == network.Terminals.IndexOf(terminal));
                        Check.True("dlr leaf row " + row.Segment + " flow of its flexible duct", System.Math.Abs(row.FlowCmh - 600) < 1e-6,
                            row.FlowCmh.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        Check.True("dlr leaf row " + row.Segment + " equals the Flex D Auto",
                            flex.Auto.HasValue && System.Math.Abs(flex.Auto.Value - row.Size.Width) < 1e-6,
                            row.Size.Label + " vs " + flex.Auto);
                    }
                    else
                    {
                        Check.True("dlr main row rectangular", !row.Size.IsRound && row.Fallback == null, row.Size.Label);
                    }
                }

                DuctSizingSettings allRound = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                allRound.Round = true;
                Check.True("dlr round network: no fallback",
                    DuctNetworkSizing.Compute(network, flows, allRound, null, null, false, null, true).Segments.All(r => r.Fallback == null));

                DuctSize typed = DuctSize.Rect(300, 200);
                int leaf = leaves.First();
                DuctNetworkSizing hand = DuctNetworkSizing.Compute(network, flows, sizing, new Dictionary<int, DuctSize> { { leaf, typed } },
                    null, false, null, true);
                Check.Equal("dlr a typed size wins", "300x200", hand.Segments.Single(r => r.Segment == leaf).Size.Label);
                Check.True("dlr a typed size is checked with the End role", hand.Segments.Single(r => r.Segment == leaf).Used.Role == FlowRole.End);

                on.ApplyTo(network);
                DuctLinePlan plan = DuctLinePlanner.Layout(network, settings);
                Check.True("dlr layout ok", plan.Ok, plan.Error + " " + string.Join("|", plan.Reports));
                DuctLineRun branch = plan.Runs.Single(r => r.StartsWithTap);
                Check.Equal("dlr branch round", "D300", branch.Sizes.Last().Label);
                Check.True("dlr branch on a shoe of the rectangular main", !branch.TapMainRound);
                Check.True("dlr branch flexible duct", branch.Flex != null);
                DuctLineRun main = plan.Runs.Single(r => !r.StartsWithTap);
                Check.Equal("dlr main ends round", "D300", main.Sizes.Last().Label);
                Check.True("dlr main starts rectangular", !main.Sizes[0].IsRound);
                Check.True("dlr main has the transition to round",
                    main.Result.Fittings.Any(f => f.Kind == RouteFitting.TransitionKind && f.SizeText.EndsWith(">D300")),
                    string.Join(" ", main.Result.Fittings.Select(f => f.Kind + ":" + f.SizeText)));
                Check.True("dlr main flexible duct", main.Flex != null);
                Check.True("dlr a round straight on the main", main.Result.Straights.Any(s => s.Size.IsRound && s.Length > 1e-6));

                DuctLineSettings without = Flex();
                DuctLinePlan plainPlan = DuctLinePlanner.Layout(network, without);
                Check.True("dlr option off in the layout: no fallback taken", plainPlan.Ok);
            });
        }

        private static void RoundLastTooShort()
        {
            Check.Case("dlr round last duct too short", () =>
            {
                DuctLineSettings settings = Flex(300);
                settings.RoundLast = true;
                DuctLineCurve[] curves =
                {
                    Curve(0, null, 0, 0, 5000, 0),
                    Curve(1, null, 5000, 0, 5000, 4000),
                    Curve(2, null, 5000, 0, 5150, 0)
                };
                DuctLineNetwork network = DuctLinePlanner.BuildNetwork(curves, new Vec2(0, 0), settings);
                Check.True("dlr short network ok", network.Ok, network.Error);
                DuctNetworkSizing on = DuctNetworkSizing.Compute(network, new double?[] { 2000, 2000 }, DuctSizingSettings.ForPreset(DuctPreset.Supply),
                    null, null, false, null, true);
                on.ApplyTo(network);
                DuctLinePlan plan = DuctLinePlanner.Layout(network, settings);
                Check.True("dlr short layout ok", plan.Ok, plan.Error + " " + string.Join("|", plan.Reports));
                DuctLineRun main = plan.Runs.Single(r => !r.StartsWithTap);
                Check.True("dlr short main drawn", main.Ok, main.Error + " " + string.Join("|", plan.Reports));
                Check.True("dlr short end stays rectangular", !main.Sizes.Last().IsRound, string.Join(" ", main.Sizes.Select(z => z.Label)));
                Check.True("dlr short report", Reported(plan, "too short for the transition to D"), string.Join("|", plan.Reports));
            });
        }

        private static DuctLineCurve Curve(int id, DuctSize size, params double[] xy)
        {
            DuctLineCurve curve = new DuctLineCurve { Id = id, System = "SA", Size = size, Layer = "M-DUCT" };
            for (int i = 0; i + 1 < xy.Length; i += 2)
                curve.Vertices.Add(new OutlineVertex(xy[i], xy[i + 1], 0));
            return curve;
        }

        private static DuctLineSettings Flex(double flexMm = 1500, double diameter = 250)
        {
            return new DuctLineSettings { FlexToTerminals = true, FlexMm = flexMm, FlexDiameter = diameter };
        }

        private static string Pts(IEnumerable<Vec2> points)
        {
            return string.Join(" ", points.Select(p => p.X.ToString("0.#") + "," + p.Y.ToString("0.#")));
        }

        private static string P(Vec2 p)
        {
            return p.X.ToString("0.#") + "," + p.Y.ToString("0.#");
        }

        private static bool Reported(DuctLinePlan plan, string fragment)
        {
            return plan.Reports.Any(r => r.Contains(fragment));
        }

        private static double LastStraight(DuctLineRun run)
        {
            // A piece of no length is dropped (DuctLinePlanner.JoinStraights): none left is 0.
            return run.Result.Straights.Where(s => s.Segment == run.Sizes.Count - 1).Select(s => s.Length).DefaultIfEmpty(0).Last();
        }

        private static DuctLinePlan Plan(DuctLineSettings settings, params DuctLineCurve[] curves)
        {
            return DuctLinePlanner.Plan(curves, new Vec2(0, 0), settings);
        }

        // Main 0,0 -> 10000,0 -> 10000,1200 with a tee branch 5000,0 -> 5000,3000.
        private static DuctLineCurve[] TeeCurves()
        {
            return new[]
            {
                Curve(0, S400, 0, 0, 5000, 0),
                Curve(1, S400, 5000, 0, 10000, 0, 10000, 1200),
                Curve(2, S300, 5000, 0, 5000, 3000)
            };
        }

        private static void OptionOff()
        {
            Check.Case("dlf option off", () =>
            {
                DuctLinePlan off = DuctLinePlanner.Plan(TeeCurves(), new Vec2(0, 0), new DuctLineSettings { FlexMm = 800, FlexDiameter = 200 });
                DuctLinePlan plain = DuctLinePlanner.Plan(TeeCurves(), new Vec2(0, 0), new DuctLineSettings());
                Check.True("dlf off ok", off.Ok, off.Error);
                Check.Equal("dlf off same run count", plain.Runs.Count, off.Runs.Count);
                for (int i = 0; i < plain.Runs.Count; i++)
                {
                    Check.Equal("dlf off points " + i, Pts(plain.Runs[i].Points), Pts(off.Runs[i].Points));
                    Check.Equal("dlf off sizes " + i, string.Join(" ", plain.Runs[i].Sizes.Select(s => s.Label)),
                        string.Join(" ", off.Runs[i].Sizes.Select(s => s.Label)));
                    Check.True("dlf off no flex " + i, off.Runs[i].Flex == null);
                }

                Check.Equal("dlf off same reports", plain.Reports.Count, off.Reports.Count);
            });
        }

        private static void TeeBranch()
        {
            Check.Case("dlf tee branch and elbow end", () =>
            {
                DuctLinePlan plain = Plan(new DuctLineSettings(), TeeCurves());
                DuctLinePlan plan = Plan(Flex(), TeeCurves());
                Check.True("dlf tee ok", plan.Ok, plan.Error);
                Check.Equal("dlf tee two runs", 2, plan.Runs.Count);
                DuctLineRun branch = plan.Runs.Single(r => r.StartsWithTap);
                DuctLineRun plainBranch = plain.Runs.Single(r => r.StartsWithTap);
                Check.True("dlf branch has a flex", branch.Flex != null);
                Check.Equal("dlf branch flex start", "5000,1500", P(branch.Flex.Start));
                Check.Equal("dlf branch flex end", "5000,3000", P(branch.Flex.End));
                Check.Near("dlf branch flex diameter", 250, branch.Flex.Diameter);
                Check.Near("dlf branch flex length", 1500, branch.Flex.Length);
                Check.Near("dlf branch rigid straight shortened by L", LastStraight(plainBranch) - 1500, LastStraight(branch));
                Check.Equal("dlf branch run ends at the rigid end", "5000,1500", P(branch.Points[branch.Points.Count - 1]));

                DuctLineRun main = plan.Runs.Single(r => !r.StartsWithTap);
                Check.True("dlf main has a flex", main.Flex != null);
                Check.Equal("dlf main flex start (all of the 900 mm straight)", "10000,300", P(main.Flex.Start));
                Check.Equal("dlf main flex end", "10000,1200", P(main.Flex.End));
                Check.Near("dlf main flex length 900", 900, main.Flex.Length);
                Check.Near("dlf main last straight rigid length 0", 0, LastStraight(main));
                Check.True("dlf two terminals differ", branch.Flex.Terminal != main.Flex.Terminal);
                Check.True("dlf no report for the long ends", !Reported(plan, "shorter than the"), string.Join("|", plan.Reports));
            });
        }

        private static void TooShort()
        {
            Check.Case("dlf end under 300 mm", () =>
            {
                DuctLinePlan plan = Plan(Flex(), Curve(0, S400, 0, 0, 5000, 0, 5000, 500));
                Check.True("dlf short ok", plan.Ok, plan.Error);
                DuctLineRun run = plan.Runs.Single();
                Check.True("dlf short no flex", run.Flex == null);
                Check.Equal("dlf short points unchanged", "0,0 5000,0 5000,500", Pts(run.Points));
                Check.True("dlf short report", Reported(plan, "shorter than the 300 mm"), string.Join("|", plan.Reports));
                Check.True("dlf short report names 200 mm", Reported(plan, "is 200 mm"), string.Join("|", plan.Reports));
                Check.True("dlf short report point", plan.ReportPoints.Any(p => p.DistanceTo(new Vec2(5000, 500)) < 1e-6));
            });
        }

        private static void ExactLength()
        {
            Check.Case("dlf end straight equal to L", () =>
            {
                // The elbow takeup of a 400 duct is 300 mm: the end straight is Y - 300.
                DuctLinePlan exact = Plan(Flex(), Curve(0, S400, 0, 0, 5000, 0, 5000, 1800));
                DuctLineRun run = exact.Runs.Single();
                Check.True("dlf exact flex", run.Flex != null, string.Join("|", exact.Reports));
                Check.Near("dlf exact flex length", 1500, run.Flex.Length);
                Check.Near("dlf exact rigid 0", 0, LastStraight(run));
                Check.Equal("dlf exact flex start", "5000,300", P(run.Flex.Start));

                DuctLinePlan over = Plan(Flex(), Curve(0, S400, 0, 0, 5000, 0, 5000, 1800.5));
                DuctLineRun sliver = over.Runs.Single();
                Check.True("dlf L+0.5 flex", sliver.Flex != null, string.Join("|", over.Reports));
                Check.Near("dlf L+0.5 no rigid sliver", 0, LastStraight(sliver));
                Check.Near("dlf L+0.5 all flexible", 1500.5, sliver.Flex.Length);

                DuctLinePlan more = Plan(Flex(), Curve(0, S400, 0, 0, 5000, 0, 5000, 1900));
                DuctLineRun rigid = more.Runs.Single();
                Check.Near("dlf L+100 rigid 100", 100, LastStraight(rigid));
                Check.Near("dlf L+100 flex 1500", 1500, rigid.Flex.Length);
            });
        }

        private static void Boundaries()
        {
            Check.Case("dlf boundaries of FlexMm", () =>
            {
                DuctLineCurve[] none = { Curve(0, S400, 0, 0, 5000, 0, 5000, 5000) };
                foreach (double l in new[] { 300.0, 1200.0, 3000.0 })
                {
                    DuctLinePlan plan = Plan(Flex(l), none);
                    DuctLineRun run = plan.Runs.Single();
                    Check.True("dlf L=" + l + " flex", run.Flex != null, string.Join("|", plan.Reports));
                    Check.Near("dlf L=" + l + " length", l, run.Flex.Length);
                    Check.Near("dlf L=" + l + " rigid", 4700 - l, LastStraight(run));
                    Check.Equal("dlf L=" + l + " end", "5000,5000", P(run.Flex.End));
                }

                // A 300 mm straight with L = 300: flexible all the way (the minimum).
                DuctLinePlan edge = Plan(Flex(300), Curve(0, S400, 0, 0, 5000, 0, 5000, 600));
                Check.True("dlf 300 mm straight is flexible", edge.Runs.Single().Flex != null, string.Join("|", edge.Reports));
                Check.Near("dlf 300 mm straight rigid 0", 0, LastStraight(edge.Runs.Single()));
                // 299 mm stays rigid.
                DuctLinePlan under = Plan(Flex(300), Curve(0, S400, 0, 0, 5000, 0, 5000, 599));
                Check.True("dlf 299 mm straight stays rigid", under.Runs.Single().Flex == null);
            });
        }

        private static List<double?> Flows(DuctLineNetwork network, params double?[] flows)
        {
            return flows.ToList();
        }

        private static void CalculateMode()
        {
            Check.Case("dlf calculate mode diameters", () =>
            {
                DuctLineCurve[] curves =
                {
                    Curve(0, null, 0, 0, 5000, 0),
                    Curve(1, null, 5000, 0, 5000, 3000),
                    Curve(2, null, 5000, 0, 10000, 0)
                };
                DuctLineSettings settings = Flex();
                DuctLineNetwork network = DuctLinePlanner.BuildNetwork(curves, new Vec2(0, 0), settings);
                Check.True("dlf calc network ok", network.Ok, network.Error);
                Check.Equal("dlf calc two terminals", 2, network.Terminals.Count);
                DuctSizingSettings sizing = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                DuctNetworkSizing result = DuctNetworkSizing.Compute(network, new double?[] { 600, null }, sizing, null, null, false);
                Check.Equal("dlf calc two flex rows", 2, result.Flexes.Count);
                Check.True("dlf calc auto 300 (50 mm series)", result.Flexes[0].Auto.HasValue && System.Math.Abs(result.Flexes[0].Auto.Value - 300) < 1e-6,
                    result.Flexes[0].Auto.ToString());
                Check.True("dlf calc no airflow: no auto", result.Flexes[1].Auto == null);
                result.ApplyTo(network);
                Check.Near("dlf calc applied 300", 300, network.FlexDiameterOf(0) ?? -1);
                Check.True("dlf calc fallback leaves none", network.FlexDiameterOf(1) == null);
                DuctLinePlan plan = DuctLinePlanner.Layout(network, settings);
                Check.True("dlf calc layout ok", plan.Ok, plan.Error);
                double?[] drawn = Enumerable.Range(0, 2)
                    .Select(t => plan.Runs.Where(r => r.Flex != null && r.Flex.Terminal == t).Select(r => (double?)r.Flex.Diameter).SingleOrDefault())
                    .ToArray();
                Check.True("dlf calc drawn D300", drawn[0].HasValue && System.Math.Abs(drawn[0].Value - 300) < 1e-6);
                Check.True("dlf calc drawn fallback D250", drawn[1].HasValue && System.Math.Abs(drawn[1].Value - 250) < 1e-6);

                DuctNetworkSizing manual = DuctNetworkSizing.Compute(network, new double?[] { 600, null }, sizing, null, null, false,
                    new Dictionary<int, double> { { 0, 200 } });
                Check.True("dlf calc manual 200", manual.Flexes[0].Manual == 200);
                Check.Near("dlf calc auto kept beside the manual", 300, manual.Flexes[0].Auto ?? -1);
                Check.Near("dlf calc diameter in use 200", 200, manual.Flexes[0].Diameter ?? -1);
                manual.ApplyTo(network);
                DuctLinePlan again = DuctLinePlanner.Layout(network, settings);
                Check.Near("dlf calc drawn D200", 200, again.Runs.Single(r => r.Flex != null && r.Flex.Terminal == 0).Flex.Diameter);
            });
        }

        private static void InlineDiffuser()
        {
            Check.Case("dlf inline diffuser gets no flex", () =>
            {
                DuctLineDiffuser inline = new DuctLineDiffuser { Point = new Vec2(4000, 100), Name = "Diffuser" };
                DuctLineNetwork network = DuctLinePlanner.BuildNetwork(new[] { Curve(0, S400, 0, 0, 8000, 0) }, new Vec2(0, 0), Flex(),
                    new List<DuctLineDiffuser> { inline });
                Check.Equal("dlf inline two terminals", 2, network.Terminals.Count);
                int leaf = network.Terminals.ToList().FindIndex(t => !t.Inline);
                DuctNetworkSizing sizing = DuctNetworkSizing.Compute(network, new double?[] { 300, 300 },
                    DuctSizingSettings.ForPreset(DuctPreset.Supply), null, null, false);
                Check.Equal("dlf inline one flex row", 1, sizing.Flexes.Count);
                Check.Equal("dlf flex row is the leaf", leaf, sizing.Flexes[0].Terminal);
                DuctLinePlan plan = DuctLinePlanner.Layout(network, Flex());
                Check.True("dlf inline layout ok", plan.Ok, plan.Error);
                DuctLineRun run = plan.Runs.Single();
                Check.True("dlf leaf has the flex", run.Flex != null && run.Flex.Terminal == leaf);
                Check.Equal("dlf flex at the leaf end", "8000,0", P(run.Flex.End));
                Check.Equal("dlf one flex only", 1, plan.Runs.Count(r => r.Flex != null));
                Check.True("dlf nothing flexible at the inline point", run.Flex.Start.X > 4000);
            });
        }

        private static void ReducerShift()
        {
            Check.Case("dlf reducer shift with a flex", () =>
            {
                DuctLineCurve[] curves =
                {
                    Curve(0, S600, 0, 0, 5000, 0),
                    Curve(1, S400, 5000, 0, 10000, 0),
                    Curve(2, S300, 5000, 0, 5000, 4000)
                };
                DuctLinePlan plain = Plan(new DuctLineSettings(), curves);
                DuctLinePlan plan = Plan(Flex(), curves);
                DuctLineRun plainMain = plain.Runs.Single(r => !r.StartsWithTap);
                DuctLineRun main = plan.Runs.Single(r => !r.StartsWithTap);
                Check.True("dlf shift plain has extra pieces", plainMain.ExtraPieces.Count > 0);
                Check.True("dlf shift kept", main.ExtraPieces.SetEquals(plainMain.ExtraPieces),
                    string.Join(",", main.ExtraPieces));
                Check.True("dlf shift report kept (no 'stays at the node')", Reported(plan, "stays at the node") == Reported(plain, "stays at the node"));
                Check.True("dlf shift run solved", main.Ok, main.Error);
                Check.True("dlf shift main flex", main.Flex != null);
                Check.Equal("dlf shift flex on the last straight only", "10000,0", P(main.Flex.End));
                Check.Near("dlf shift flex length", 1500, main.Flex.Length);
                string shifted = Pts(plainMain.Points.Take(plainMain.Points.Count - 1));
                Check.Equal("dlf shift points before the end are the same", shifted, Pts(main.Points.Take(main.Points.Count - 1)));
                Check.Equal("dlf shift last point is the rigid end", "8500,0", P(main.Points[main.Points.Count - 1]));
            });
        }

        private static void Bullhead()
        {
            Check.Case("dlf bullhead", () =>
            {
                // A tee at the end of the main: two opposite branches, each ends at a leaf.
                DuctLineCurve[] curves =
                {
                    Curve(0, S400, 0, 0, 5000, 0),
                    Curve(1, S400, 5000, 0, 5000, 3000),
                    Curve(2, S400, 5000, 0, 5000, -3000)
                };
                DuctLinePlan plan = Plan(Flex(), curves);
                Check.True("dlf bullhead ok", plan.Ok, plan.Error);
                List<DuctLineRun> flexed = plan.Runs.Where(r => r.Flex != null).ToList();
                Check.Equal("dlf bullhead two flexes", 2, flexed.Count);
                Check.True("dlf bullhead distinct terminals", flexed[0].Flex.Terminal != flexed[1].Flex.Terminal);
                Check.Equal("dlf bullhead flex ends", "5000,-3000 5000,3000",
                    string.Join(" ", flexed.OrderBy(r => r.Flex.End.Y).Select(r => P(r.Flex.End))));
                foreach (DuctLineRun run in flexed)
                    Check.Near("dlf bullhead flex length", 1500, run.Flex.Length);
            });
        }

        // S1 (docs/DUCTLINE_SHOE_PLAN.md): a branch that is one flexible duct starts on a shoe tap of its own diameter.
        private static void FlexOnlyBranch()
        {
            Check.Case("dlf flexible-only branch", () =>
            {
                DuctLineCurve main = Curve(0, S600, 0, 0, 10000, 0);
                DuctLinePlan plan = Plan(Flex(1000), main, Curve(1, S300, 5000, 0, 5000, 1300));
                DuctLineRun branch = plan.Runs.Single(r => r.StartsWithTap);
                Check.True("dlf only ok", branch.Ok, branch.Error);
                Check.Equal("dlf only tap D250", "D250", branch.Sizes[0].Label.Replace("Round ", ""));
                Check.Equal("dlf only from the shoe to the end", "5000,425 5000,1300", P(branch.Flex.Start) + " " + P(branch.Flex.End));
                Check.True("dlf only straight", !branch.Flex.StartDir.HasValue);
                Check.Near("dlf only no rigid duct", 0, branch.Result.Straights.Sum(s => s.Length));

                // Longer than the flexible duct: the rigid part and the tap keep the size of the line.
                branch = Plan(Flex(1000), main, Curve(1, S300, 5000, 0, 5000, 2000)).Runs.Single(r => r.StartsWithTap);
                Check.Equal("dlf rigid part keeps its size", "300x300", branch.Sizes[0].Label);
                Check.Near("dlf rigid length", 2000 - 1000 - 300 - 150, branch.Result.Straights.Sum(s => s.Length));

                // The main grows over the branch (its reducer goes after it) and the rest gets too short: rigid, in the size of the line.
                DuctLinePlan tight = Plan(Flex(1000), Curve(0, S600, 0, 0, 5000, 0), Curve(1, S400, 5000, 0, 5200, 0, 10000, 0),
                    Curve(2, S300, 5000, 0, 5000, -3000), Curve(3, S300, 5200, 0, 5200, 660));
                branch = tight.Runs.Single(r => r.StartsWithTap && r.TapOutward.Y > 0);
                Check.Equal("dlf too short after the main grew", "300x300", branch.Sizes[0].Label);
                Check.True("dlf too short has no flex", branch.Flex == null);
            });
        }

        private static void AngledFlexBranch()
        {
            Check.Case("dlf angled flexible branch", () =>
            {
                DuctLineCurve main = Curve(0, S600, 0, 0, 10000, 0);
                DuctLinePlan plan = Plan(Flex(1500), main, Curve(1, S300, 5000, 0, 5800, 1200));
                DuctLineRun branch = plan.Runs.Single(r => r.Flex != null && r.StartsWithTap);
                Check.True("dlf angled ok", branch.Ok, branch.Error);
                Check.Equal("dlf angled square tap", "5000,300", P(branch.TapWallPoint));
                Check.Equal("dlf angled mouth to end", "5000,425 5800,1200", P(branch.Flex.Start) + " " + P(branch.Flex.End));
                Check.Equal("dlf angled leaves square", "0,1", P(branch.Flex.StartDir.Value));
                Check.Equal("dlf angled done", 2, plan.DoneCurves.Count);
                Check.False("dlf angled not reported", Reported(plan, "leaves at an angle"));
                Check.Equal("dlf angled both ends flexible", 2, plan.Runs.Count(r => r.Flex != null));

                DuctLinePlan far = Plan(Flex(1500), main, Curve(1, S300, 5000, 0, 8000, 4000));
                Check.True("dlf long angled branch as before", Reported(far, "leaves at an angle"));
                DuctLinePlan rigid = Plan(new DuctLineSettings(), main, Curve(1, S300, 5000, 0, 5800, 1200));
                Check.True("dlf angled rigid branch as before", Reported(rigid, "leaves at an angle"));
            });
        }

        private static DuctLineSettings Damper(DuctLineSettings settings)
        {
            settings.BranchDampers = true;
            return settings;
        }

        private static string Dampered(DuctLineRun run)
        {
            return run.Damper == null ? "none"
                : DuctLineDamper.BlockName(run.Damper.Size) + " at " + P(run.Damper.Start) + " long " + run.Damper.Length.ToString("0.#");
        }

        // The VCD of a branch: right after the tap, the duct (rigid or flexible) starts after it (user request 11/12).
        private static void Dampers()
        {
            Check.Case("dlf dampers", () =>
            {
                DuctLineCurve main = Curve(0, S600, 0, 0, 10000, 0);
                DuctLineCurve rigidCurve = Curve(1, S300, 5000, 0, 5000, 2000);
                DuctLinePlan plan = Plan(Damper(new DuctLineSettings()), main, rigidCurve);
                DuctLineRun branch = plan.Runs.Single(r => r.StartsWithTap);
                Check.Equal("dlf damper after the shoe", "VCD 300x300 at 5000,450 long 150", Dampered(branch));
                Check.Equal("dlf damper direction", "0,1", P(branch.Damper.Direction));
                Check.Equal("dlf damper centre", "5000,525", P(branch.Damper.Centre));
                Check.Equal("dlf duct after the damper", "5000,600", P(branch.Result.Straights[0].Start));
                Check.Near("dlf duct length after the damper", 1400, branch.Result.Straights[0].Length);
                Check.True("dlf no damper on the main", plan.Runs.Single(r => !r.StartsWithTap).Damper == null);
                Check.True("dlf dampers off", Plan(new DuctLineSettings(), main, rigidCurve).Runs.All(r => r.Damper == null));

                // Rigid duct, then the flexible one.
                branch = Plan(Damper(Flex(1000)), main, rigidCurve).Runs.Single(r => r.StartsWithTap);
                Check.Equal("dlf damper before rigid and flexible", "VCD 300x300 at 5000,450 long 150", Dampered(branch));
                Check.Near("dlf rigid length after the damper", 400, branch.Result.Straights.Sum(s => s.Length));

                // All flexible: the damper has the diameter of the flexible duct and is as long as that.
                DuctLineSettings flat = Damper(Flex(1000));
                flat.FlexFlatEnd = true;
                branch = Plan(flat, main, Curve(1, S300, 5000, 0, 5000, 1300)).Runs.Single(r => r.StartsWithTap);
                Check.Equal("dlf round damper", "VCD D250 at 5000,425 long 250", Dampered(branch));
                Check.Equal("dlf flexible duct after it", "5000,675 5000,1300", P(branch.Flex.Start) + " " + P(branch.Flex.End));
                Check.True("dlf flat end passed on", branch.Flex.FlatEnd);

                // The damper makes room: what is left after it is one flexible duct.
                branch = Plan(Damper(Flex(1000)), main, Curve(1, S300, 5000, 0, 5000, 1600)).Runs.Single(r => r.StartsWithTap);
                Check.Equal("dlf all flexible after the damper", "VCD D250 at 5000,425 long 250", Dampered(branch));
                Check.Equal("dlf from the damper", "5000,675", P(branch.Flex.Start));

                // Drawn at an angle.
                branch = Plan(flat, main, Curve(1, S300, 5000, 0, 5600, 1200)).Runs.Single(r => r.StartsWithTap);
                Check.Equal("dlf angled damper", "VCD D250 at 5000,425 long 250", Dampered(branch));
                Check.Equal("dlf angled flexible after it", "5000,675 5600,1200", P(branch.Flex.Start) + " " + P(branch.Flex.End));
                Check.True("dlf angled flat end", branch.Flex.FlatEnd);

                // A tee at the end of the main, and a branch of a branch: every tap has its damper.
                plan = Plan(Damper(new DuctLineSettings()), Curve(0, S600, 0, 0, 5000, 0), Curve(1, S400, 5000, 0, 5000, 6000),
                    Curve(2, S400, 5000, 0, 5000, -3000), Curve(3, S300, 5000, 4000, 8000, 4000));
                Check.Equal("dlf tee and sub-branch", "5000,-500 5000,500 5350,4000",
                    string.Join(" ", plan.Runs.Where(r => r.Damper != null).OrderBy(r => r.Damper.Start.X).ThenBy(r => r.Damper.Start.Y).Select(r => P(r.Damper.Start))));
                Check.False("dlf nothing reported", Reported(plan, "volume damper"));
            });
        }

        private static void DamperTooShort()
        {
            Check.Case("dlf damper too short", () =>
            {
                DuctLineCurve main = Curve(0, S600, 0, 0, 10000, 0);

                // 675 - 425 = 250 mm after the shoe: no room for the damper and 300 mm of flexible duct.
                DuctLinePlan plan = Plan(Damper(Flex()), main, Curve(1, S300, 5000, 0, 5000, 900));
                DuctLineRun branch = plan.Runs.Single(r => r.StartsWithTap);
                Check.Equal("dlf short: none", "none", Dampered(branch));
                Check.Equal("dlf short: the flexible duct from the shoe", "5000,425", P(branch.Flex.Start));
                Check.True("dlf short: reported", Reported(plan, "too short for a volume damper"), string.Join("|", plan.Reports));

                plan = Plan(Damper(Flex()), main, Curve(1, S300, 5000, 0, 5200, 900));
                branch = plan.Runs.Single(r => r.StartsWithTap);
                Check.Equal("dlf short angled: none", "none", Dampered(branch));
                Check.True("dlf short angled: still drawn", branch.Flex != null);
                Check.True("dlf short angled: reported", Reported(plan, "too short for a volume damper"));

                // Rigid, 100 mm after the shoe.
                plan = Plan(Damper(new DuctLineSettings()), main, Curve(1, S300, 5000, 0, 5000, 550));
                branch = plan.Runs.Single(r => r.StartsWithTap);
                Check.True("dlf short rigid: drawn", branch.Ok, branch.Error);
                Check.Equal("dlf short rigid: none", "none", Dampered(branch));
                Check.True("dlf short rigid: reported", Reported(plan, "too short for a volume damper"));

                // Too short for its tap: not drawn, and nothing about the damper.
                plan = Plan(Damper(new DuctLineSettings()), main, Curve(1, S300, 5000, 0, 5000, 350));
                Check.False("dlf no room for the tap", plan.Runs.Single(r => r.StartsWithTap).Ok);
                Check.False("dlf no room: no damper report", Reported(plan, "volume damper"));

                // A sub-branch close to the tap: its shoe would stand on the damper.
                plan = Plan(Damper(new DuctLineSettings()), main, Curve(1, S300, 5000, 0, 5000, 800, 5000, 4000), Curve(2, S300, 5000, 800, 8000, 800));
                branch = plan.Runs.Single(r => r.StartsWithTap && r.TapOutward.Y > 0.5);
                Check.Equal("dlf sub-branch too close: none", "none", Dampered(branch));
                Check.True("dlf sub-branch has its own", plan.Runs.Single(r => r.StartsWithTap && r.TapOutward.X > 0.5).Damper != null);
            });
        }

        private static void Options()
        {
            Check.Case("dlf options round trip", () =>
            {
                DuctLineOptions both = DuctLineOptions.Deserialize(new DuctLineOptions { FlexFlatEnd = true, BranchDampers = true }.Serialize());
                Check.True("dlf flat end and dampers round trip", both.FlexFlatEnd && both.BranchDampers);
                both = DuctLineOptions.Deserialize("flex_to_terminals=1\n");
                Check.False("dlf flat end and dampers off by default", both.FlexFlatEnd || both.BranchDampers);
                DuctLineOptions options = new DuctLineOptions { FlexToTerminals = true, FlexMm = 1200, FlexDiameter = 315.5 };
                string text = options.Serialize();
                Check.True("dlf serialize keys", text.Contains("flex_to_terminals=1") && text.Contains("flex_mm=1200")
                    && text.Contains("flex_diameter=315.5"), text);
                DuctLineOptions back = DuctLineOptions.Deserialize(text);
                Check.True("dlf round trip on", back.FlexToTerminals);
                Check.Near("dlf round trip mm", 1200, back.FlexMm);
                Check.Near("dlf round trip diameter", 315.5, back.FlexDiameter);

                DuctLineOptions defaults = DuctLineOptions.Deserialize("");
                Check.False("dlf default off", defaults.FlexToTerminals);
                Check.Near("dlf default mm", 1500, defaults.FlexMm);
                Check.Near("dlf default diameter", 250, defaults.FlexDiameter);

                DuctLineOptions bad = DuctLineOptions.Deserialize(
                    "flex_to_terminals=maybe\nflex_mm=100\nflex_diameter=abc\n");
                Check.False("dlf bad flag is off", bad.FlexToTerminals);
                Check.Near("dlf low mm keeps default", 1500, bad.FlexMm);
                Check.Near("dlf bad diameter keeps default", 250, bad.FlexDiameter);
                DuctLineOptions high = DuctLineOptions.Deserialize("flex_mm=3001\nflex_diameter=2000\n");
                Check.Near("dlf high mm keeps default", 1500, high.FlexMm);
                Check.Near("dlf high diameter keeps default", 250, high.FlexDiameter);
                DuctLineOptions edge = DuctLineOptions.Deserialize("flex_to_terminals=true\nflex_mm=300\nflex_diameter=50\n");
                Check.True("dlf true accepted", edge.FlexToTerminals);
                Check.Near("dlf 300 accepted", 300, edge.FlexMm);
                Check.Near("dlf 50 accepted", 50, edge.FlexDiameter);

                string error;
                Check.True("dlf valid default", new DuctLineOptions().IsValid(out error), error);
                Check.False("dlf 299 invalid", new DuctLineOptions { FlexMm = 299 }.IsValid(out error));
                Check.False("dlf 3001 invalid", new DuctLineOptions { FlexMm = 3001 }.IsValid(out error));
                Check.False("dlf diameter 40 invalid", new DuctLineOptions { FlexDiameter = 40 }.IsValid(out error));
                Check.True("dlf 300 valid", new DuctLineOptions { FlexMm = 300 }.IsValid(out error), error);
                Check.True("dlf 3000 valid", new DuctLineOptions { FlexMm = 3000 }.IsValid(out error), error);
            });
        }
    }
}
