using System;
using System.Collections.Generic;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using static PipeCoreTests.Support;

namespace PipeCoreTests
{
    /// <summary>
    /// HVACREFRIG pipe sizing: the Daikin VRV IV (RXYQ-T/U) tables as the user gave them (AGENTS.md,
    /// "HVACREFRIG", "Pipe sizing"), tested at every band edge, plus the capping, the default outdoor
    /// unit, the connection ratio, manual overrides, main pipe upsizing, capacity text and label
    /// placement. Expected values are written out by hand from the tables, not taken from the code.
    /// </summary>
    internal static class SizingTests
    {
        private const string Rp = "EIA_1 RP 22.2-9.5 (28)";

        public static void Run()
        {
            IndexAndKw();
            CapacityTextParsing();
            PairsAndCatalogue();
            UnitConnections();
            BetweenRefnetEdges();
            MainByHpTable();
            DefaultHpAndRatio();
            RefnetKits();
            SingleUnit();
            TeeOfTwoUnits();
            SeriesSizing();
            CapAtTheMain();
            ManualOverridesAreKept();
            ToUnitOverrideWarns();
            MissingCapacityBlocksApply();
            UpsizeLadderWithEveryLayer();
            UpsizeWithTheTemplatesLayers();
            UpsizeThroughCompute();
            UnconfirmedNotes();
            LongestPipe();
            LabelPlacement();
            OutdoorSingle();
            OutdoorTwoModules();
            OutdoorThreeModules();
            OutdoorSums();
            OutdoorEditedHp();
            OutdoorRoofLines();
            OutdoorOtherNetworks();
            OutdoorWrongTrees();
            OutdoorRefnetBlock();
            OutdoorNoneIsUnchanged();
        }

        // ------------------------------------------------------------------ helpers

        private static RefrigPath P(string layer, params double[] xy)
        {
            RefrigPath path = new RefrigPath { Layer = layer };
            for (int i = 0; i + 1 < xy.Length; i += 2)
                path.Points.Add(new Vec2(xy[i], xy[i + 1]));
            return path;
        }

        private static NetworkTopology Single()
        {
            return NetworkTopologyBuilder.Build(new TopologyInput
            {
                Paths = new[] { P(Rp, 0, 0, 6000, 0) },
                Root = V(0, 0)
            });
        }

        // Root -> refnet at 5000 -> through end (9000, 0) = unit 0 and branch end (5000, 3000) = unit 1.
        private static NetworkTopology Tee()
        {
            RefrigResult r = CleanWithRoot(new List<PipeCurve>
            {
                Line(0, Rp, 0, 0, 5000, 0),
                Line(1, Rp, 5000, 0, 9000, 0),
                Line(2, Rp, 5000, 0, 5000, 3000)
            }, V(0, 0));
            Check.True("tee: cleaner ok", r.Ok);
            return NetworkTopologyBuilder.Build(new TopologyInput
            {
                Paths = r.Paths, PlannedRefnets = r.Refnets, Root = r.Root, Tolerance = 50
            });
        }

        // Two refnets in series: units 0 (20000, 0), 1 (16000, 4000), 2 (8000, 4000);
        // segments 0 main, 1 between, 2 and 3 to units 0 and 1, 4 to unit 2.
        private static NetworkTopology Series()
        {
            RefrigResult r = CleanWithRoot(new List<PipeCurve>
            {
                Line(0, Rp, 0, 0, 8000, 0),
                Line(1, Rp, 8000, 0, 16000, 0),
                Line(2, Rp, 8000, 0, 8000, 4000),
                Line(3, Rp, 16000, 0, 16000, 4000),
                Line(4, Rp, 16000, 0, 20000, 0)
            }, V(0, 0));
            Check.True("series: cleaner ok", r.Ok);
            return NetworkTopologyBuilder.Build(new TopologyInput
            {
                Paths = r.Paths, PlannedRefnets = r.Refnets, Root = r.Root, Tolerance = 50
            });
        }

        private static SizingResult Size(
            NetworkTopology topology, int[] units, int hp = 0, bool upsize = false,
            Dictionary<int, string> overrides = null, Func<PipePair, bool> available = null)
        {
            return RefrigSizer.Compute(new SizingRequest
            {
                Topology = topology,
                UnitIndexes = units,
                Hp = hp,
                UpsizeMain = upsize,
                Overrides = overrides ?? new Dictionary<int, string>(),
                LayerAvailable = available
            });
        }

        private static void Pair(string label, double gas, double liquid, PipePair actual)
        {
            Check.True(label + " (" + actual + ")", actual == new PipePair(gas, liquid),
                actual.ToString());
        }

        private static bool AnyContains(List<string> lines, string fragment)
        {
            return lines.Exists(l => l.IndexOf(fragment, StringComparison.Ordinal) >= 0);
        }

        // ------------------------------------------------------------------ outdoor units (docs/PIPE_ODU_PLAN.md)

        private const string S8 = "19.1-9.5 (22.4)";
        private const string S10 = "22.2-9.5 (28)";
        private const string S14 = "28.6-12.7 (33.6-44.8)";
        private const string S20 = "28.6-15.9 (50.4-61.6)";
        private const string S26 = "34.9-19.1 (72.8-95.2)";

        // Points with a value: the HP of an outdoor unit or the capacity index of an indoor unit.
        private sealed class At
        {
            public double X;
            public double Y;
            public int Value;

            public static At[] List(params double[] xyv)
            {
                At[] list = new At[xyv.Length / 3];
                for (int i = 0; i < list.Length; i++)
                    list[i] = new At { X = xyv[3 * i], Y = xyv[3 * i + 1], Value = (int)xyv[3 * i + 2] };
                return list;
            }

            public static int Of(At[] list, Vec2 point)
            {
                foreach (At at in list)
                {
                    if (Near(V(at.X, at.Y), point, 50))
                        return at.Value;
                }

                return -1;
            }
        }

        private sealed class OduRun
        {
            public RefrigResult Clean;
            public NetworkTopology Topology;
            public SizingRequest Request;
            public SizingResult Sizing;

            /// <summary>The row of the pipe that has this point on it.</summary>
            public SegmentSizing Row(double x, double y)
            {
                foreach (TopologySegment s in Topology.Segments)
                {
                    for (int i = 0; i + 1 < s.Points.Count; i++)
                    {
                        if (Math.Abs(s.Points[i].DistanceTo(V(x, y)) + s.Points[i + 1].DistanceTo(V(x, y))
                            - s.Points[i].DistanceTo(s.Points[i + 1])) < 0.01)
                            return Sizing.Segments[s.Index];
                    }
                }

                Check.True("a pipe at " + x + ", " + y, false);
                return new SegmentSizing();
            }

            public void Is(string what, double x, double y, SegmentKind kind, string size)
            {
                SegmentSizing row = Row(x, y);
                Check.Equal(what + ": kind", kind, row.Kind);
                Check.Equal(what + ": size", size, row.HasChosen ? row.ChosenText : "none");
            }
        }

        // The command's order: clean with the outdoor units known, build the tree, size. Lines are x1, y1, x2, y2.
        private static OduRun Odu(Vec2 root, At[] outdoor, At[] indoor, int hp, params double[] lines)
        {
            List<PipeCurve> curves = new List<PipeCurve>();
            for (int i = 0; i + 3 < lines.Length; i += 4)
                curves.Add(Line(i / 4, Rp, lines[i], lines[i + 1], lines[i + 2], lines[i + 3]));
            OduRun run = new OduRun();
            run.Clean = CleanWithRoot(curves, root, input => input.IsOutdoorEnd = p => At.Of(outdoor, p) >= 0);
            Check.True("cleaner ok", run.Clean.Ok && run.Clean.HasRoot);
            run.Topology = NetworkTopologyBuilder.Build(new TopologyInput
            {
                Paths = run.Clean.Paths, PlannedRefnets = run.Clean.Refnets, Root = run.Clean.Root,
                OtherRoots = run.Clean.OutdoorLineRoots, OutdoorJoints = run.Clean.OutdoorJoints, Tolerance = 50
            });
            Check.True("topology ok", run.Topology.Ok);
            run.Request = new SizingRequest
            {
                Topology = run.Topology,
                UnitIndexes = run.Topology.Ends.ConvertAll(
                    e => Math.Max(At.Of(outdoor, e.Point) >= 0 ? At.Of(outdoor, e.Point) : At.Of(indoor, e.Point), 0)),
                Outdoor = run.Topology.Ends.ConvertAll(e => At.Of(outdoor, e.Point) >= 0),
                RootOutdoor = At.Of(outdoor, run.Clean.Root) >= 0,
                RootHp = Math.Max(At.Of(outdoor, run.Clean.Root), 0),
                Hp = hp
            };
            run.Sizing = RefrigSizer.Compute(run.Request);
            return run;
        }

        private static void OutdoorSingle()
        {
            Check.Case("one outdoor unit at the root: the main pipe takes its HP", () =>
            {
                // 10 HP with 100 + 80: a refnet at 5000 stays a refnet.
                double[] tee = { 0, 0, 5000, 0, 5000, 0, 9000, 0, 5000, 0, 5000, 3000 };
                OduRun r = Odu(V(0, 0), At.List(0, 0, 10), At.List(9000, 0, 100, 5000, 3000, 80), 0, tee);
                Check.Equal("one refnet", 1, r.Clean.Refnets.Count);
                Check.Equal("no outdoor joint", 0, r.Clean.OutdoorJoints.Count);
                Check.Equal("10 HP although the indoor total asks for 8", 10, r.Sizing.Hp);
                Check.True("read, not chosen", r.Sizing.HpIsDefault);
                r.Is("main", 2000, 0, SegmentKind.Main, S10);
                r.Is("to a unit", 8000, 0, SegmentKind.ToUnit, "15.9-9.5 (14)");
                Check.Near("connection ratio", 72, r.Sizing.Ratio);
                Check.Equal("one refnet kit", 1, r.Sizing.Kits.Count);
                Check.Equal("no warnings", 0, r.Sizing.Warnings.Count);
                Check.True("no outdoor kit", r.Sizing.Outdoor.Count == 1 && r.Sizing.Outdoor[0].Kit == null);
                Check.True("can apply", r.Sizing.CanApply);

                // The HP the user chooses wins for the main pipe and the ratio.
                OduRun chosen = Odu(V(0, 0), At.List(0, 0, 10), At.List(9000, 0, 100, 5000, 3000, 80), 14, tee);
                Check.Equal("14 HP", 14, chosen.Sizing.Hp);
                chosen.Is("main by the chosen HP", 2000, 0, SegmentKind.Main, S14);
                Check.Near("its ratio", 100.0 * 180 / 350, chosen.Sizing.Ratio, 1e-6);

                // One outdoor unit at an end, the root at the shaft: a single pipe.
                OduRun end = Odu(V(0, 0), At.List(6000, 0, 8), At.List(), 0, 0, 0, 6000, 0);
                end.Is("the pipe", 3000, 0, SegmentKind.Main, S8);
                Check.Equal("no warnings: no ratio without indoor units", 0, end.Sizing.Warnings.Count);
                Check.True("can apply", end.Sizing.CanApply);

                // The other way round: the root on the unit, a free end without capacity.
                OduRun start = Odu(V(0, 0), At.List(0, 0, 8), At.List(), 0, 0, 0, 6000, 0);
                start.Is("the pipe", 3000, 0, SegmentKind.Main, S8);
                Check.Equal("no warnings", 0, start.Sizing.Warnings.Count);
                Check.True("the free end is in the notes", AnyContains(start.Sizing.Notes, "free end"));
                Check.True("can apply", start.Sizing.CanApply);
            });
        }

        private static void OutdoorTwoModules()
        {
            double[] lines = { 0, 0, 5000, 0, 5000, 0, 9000, 0, 5000, 0, 5000, 3000 };
            Check.Case("two modules (14 + 10 HP), the root at the shaft and at a module", () =>
            {
                RefrigResult plain = CleanWithRoot(new List<PipeCurve>
                {
                    Line(0, Rp, 0, 0, 5000, 0), Line(1, Rp, 5000, 0, 9000, 0), Line(2, Rp, 5000, 0, 5000, 3000)
                }, V(0, 0));
                Check.Equal("the same lines without outdoor units get a refnet", 1, plain.Refnets.Count);

                OduRun shaft = Odu(V(0, 0), At.List(9000, 0, 14, 5000, 3000, 10), At.List(), 0, lines);
                OduRun module = Odu(V(9000, 0), At.List(9000, 0, 14, 5000, 3000, 10), At.List(), 0, lines);
                foreach (OduRun r in new[] { shaft, module })
                {
                    Check.Equal("no refnet", 0, r.Clean.Refnets.Count);
                    Check.Equal("one outdoor joint", 1, r.Clean.OutdoorJoints.Count);
                    Check.Equal("no refnet rules", 0, r.Clean.RuleChecks.Count);
                    Check.Equal("no topology warnings", 0, r.Topology.Warnings.Count);
                    Check.Equal("24 HP", 24, r.Sizing.Hp);
                    r.Is("the common pipe", 2000, 0, SegmentKind.Main, "34.9-15.9 (67.2)");
                    r.Is("the 14 HP module", 8000, 0, SegmentKind.ToOutdoor, S14);
                    r.Is("the 10 HP module", 5000, 1500, SegmentKind.ToOutdoor, S10);
                    Check.Equal("total of the module's pipe", "14 HP", r.Row(8000, 0).TotalText);
                    Check.Equal("the kit", "outdoor kit BHFQ22P1007 (2 modules, 24 HP)", r.Sizing.Outdoor[0].KitText);
                    Check.Equal("no refnet kit", 0, r.Sizing.Kits.Count);
                    Check.Equal("no warnings", 0, r.Sizing.Warnings.Count);
                    Check.True("can apply", r.Sizing.CanApply);
                }
            });

            Check.Case("a root at one module, the other module and indoor units at the ends", () =>
            {
                // Root 14 HP at (0, 0), 10 HP at (2000, 3000); a refnet at 10000: 200 and 250.
                OduRun r = Odu(
                    V(0, 0), At.List(0, 0, 14, 2000, 3000, 10), At.List(10000, 4000, 200, 15000, 0, 250), 0,
                    0, 0, 2000, 0, 2000, 0, 2000, 3000, 2000, 0, 10000, 0, 10000, 0, 10000, 4000, 10000, 0, 15000, 0);
                Check.Equal("one refnet", 1, r.Clean.Refnets.Count);
                Check.Equal("one outdoor joint", 1, r.Clean.OutdoorJoints.Count);
                r.Is("root module", 1000, 0, SegmentKind.ToOutdoor, S14);
                r.Is("other module", 2000, 1500, SegmentKind.ToOutdoor, S10);
                r.Is("main", 5000, 0, SegmentKind.Main, "34.9-15.9 (67.2)");
                Check.Equal("24 HP", 24, r.Sizing.Hp);
                Check.Equal("the refnet after the modules is the first one", "KHRQ22M75T",
                    r.Sizing.Kits.Count == 1 ? r.Sizing.Kits[0].Kit : "none");
                Check.True("first", r.Sizing.Kits.Count == 1 && r.Sizing.Kits[0].First);
                Check.Equal("kit of the modules", "BHFQ22P1007", r.Sizing.Outdoor[0].Kit);
                Check.Near("ratio", 100.0 * 450 / 600, r.Sizing.Ratio);
                Check.Equal("no warnings", 0, r.Sizing.Warnings.Count);
                Check.True("can apply", r.Sizing.CanApply);
            });
        }

        private static void OutdoorThreeModules()
        {
            // 16 HP at (12000, 0), 12 HP at (9000, 3000), 8 HP at (6000, 3000), the shaft at (0, 0).
            double[] lines =
            {
                0, 0, 6000, 0, 6000, 0, 6000, 3000, 6000, 0, 9000, 0, 9000, 0, 9000, 3000, 9000, 0, 12000, 0
            };
            At[] units = At.List(12000, 0, 16, 9000, 3000, 12, 6000, 3000, 8);
            Check.Case("three modules (16 + 12 + 8 HP) from the shaft, the far module and the middle one", () =>
            {
                foreach (Vec2 root in new[] { V(0, 0), V(12000, 0), V(9000, 3000) })
                {
                    OduRun r = Odu(root, units, At.List(), 0, lines);
                    Check.Equal("no refnets", 0, r.Clean.Refnets.Count);
                    Check.Equal("two joints", 2, r.Clean.OutdoorJoints.Count);
                    Check.Equal("36 HP", 36, r.Sizing.Hp);
                    r.Is("common pipe", 3000, 0, SegmentKind.Main, "41.3-19.1 (100.8-151.2)");
                    r.Is("28 HP between the joints", 7500, 0, SegmentKind.ToOutdoor, S26);
                    r.Is("16 HP", 11000, 0, SegmentKind.ToOutdoor, S14);
                    r.Is("12 HP", 9000, 1500, SegmentKind.ToOutdoor, S14);
                    r.Is("8 HP", 6000, 1500, SegmentKind.ToOutdoor, S8);
                    Check.Equal("kit", "BHFQ22P1517", r.Sizing.Outdoor[0].Kit);
                    Check.Equal("no warnings", 0, r.Sizing.Warnings.Count);
                    Check.False("36 HP is confirmed", AnyContains(r.Sizing.Notes, "unconfirmed"));
                    Check.True("can apply", r.Sizing.CanApply);
                }
            });

            Check.Case("more than three modules: a warning and no kit", () =>
            {
                OduRun r = Odu(
                    V(0, 0), At.List(12000, 0, 8, 9000, 3000, 8, 6000, 3000, 8, 3000, 3000, 8), At.List(), 0,
                    0, 0, 3000, 0, 3000, 0, 3000, 3000, 3000, 0, 6000, 0, 6000, 0, 6000, 3000, 6000, 0, 9000, 0,
                    9000, 0, 9000, 3000, 9000, 0, 12000, 0);
                Check.True("no kit", r.Sizing.Outdoor[0].Kit == null);
                Check.True("a warning", AnyContains(r.Sizing.Warnings, "at most 3 modules"));
                r.Is("32 HP", 1000, 0, SegmentKind.Main, S26);
                Check.True("still sized", r.Sizing.CanApply);
            });
        }

        private static void OutdoorSums()
        {
            Check.Case("sums of 26 to 60 HP, also ones that are not in the HP list", () =>
            {
                object[][] cases =
                {
                    // two modules, the pipe
                    new object[] { 5, 6, S14 }, new object[] { 10, 13, "34.9-15.9 (67.2)" }, new object[] { 12, 14, S26 },
                    new object[] { 13, 14, S26 }, new object[] { 16, 18, S26 }, new object[] { 17, 18, "41.3-19.1 (100.8-151.2)" },
                    new object[] { 20, 22, "41.3-19.1 (100.8-151.2)" }, new object[] { 21, 22, "41.3-19.1 (100.8-151.2)" },
                    new object[] { 40, 20, "41.3-19.1 (100.8-151.2)" }
                };
                foreach (object[] c in cases)
                {
                    int sum = (int)c[0] + (int)c[1];
                    OduRun r = Odu(
                        V(0, 0), At.List(9000, 0, (int)c[0], 5000, 3000, (int)c[1]), At.List(), 0,
                        0, 0, 5000, 0, 5000, 0, 9000, 0, 5000, 0, 5000, 3000);
                    Check.Equal(sum + " HP is the sum", sum, r.Sizing.Hp);
                    r.Is(sum + " HP", 2000, 0, SegmentKind.Main, (string)c[2]);
                    Check.Equal(sum + " HP: note above 42 only", sum > 42,
                        AnyContains(r.Sizing.Notes, "The pipe size of " + sum + " HP is unconfirmed"));
                }
            });
        }

        private static void OutdoorEditedHp()
        {
            Check.Case("an HP edited in the dialog changes its pipe and the main pipe", () =>
            {
                OduRun r = Odu(
                    V(0, 0), At.List(9000, 0, 8, 5000, 3000, 8), At.List(), 0,
                    0, 0, 5000, 0, 5000, 0, 9000, 0, 5000, 0, 5000, 3000);
                r.Is("16 HP", 2000, 0, SegmentKind.Main, S14);
                int far = r.Topology.Ends.FindIndex(e => Near(e.Point, V(9000, 0)));
                r.Request.UnitIndexes[far] = 12;
                r.Sizing = RefrigSizer.Compute(r.Request);
                r.Is("20 HP", 2000, 0, SegmentKind.Main, S20);
                r.Is("12 HP", 8000, 0, SegmentKind.ToOutdoor, S14);
                r.Is("8 HP", 5000, 1500, SegmentKind.ToOutdoor, S8);

                r.Request.UnitIndexes[far] = 0;
                r.Sizing = RefrigSizer.Compute(r.Request);
                Check.True("no HP", AnyContains(r.Sizing.Warnings, "1 outdoor unit(s) have no HP"));
                Check.Equal("it is not an indoor unit without capacity", 0, r.Sizing.UnitsWithoutCapacity);
                Check.False("cannot apply", r.Sizing.CanApply);
            });
        }

        // The roof: line A from the shaft (0, 0) to 14 + 10 HP, line B from (0, 20000) to 16 + 12 + 8 HP, line C from
        // (0, 40000) to one unit of 10 HP.
        private static readonly double[] Roof =
        {
            0, 0, 5000, 0, 5000, 0, 9000, 0, 5000, 0, 5000, 3000,
            0, 20000, 6000, 20000, 6000, 20000, 6000, 23000, 6000, 20000, 9000, 20000, 9000, 20000, 9000, 23000,
            9000, 20000, 12000, 20000,
            0, 40000, 7000, 40000
        };

        private static void OutdoorRoofLines()
        {
            Check.Case("a roof plan: the separate lines are sized in the same run, each by its own HP", () =>
            {
                At[] units = At.List(
                    9000, 0, 14, 5000, 3000, 10, 12000, 20000, 16, 9000, 23000, 12, 6000, 23000, 8, 7000, 40000, 10);
                // From the shaft end of A, from a module of A and from the shaft end of B.
                foreach (Vec2 root in new[] { V(0, 0), V(9000, 0), V(0, 20000) })
                {
                    OduRun r = Odu(root, units, At.List(), 0, Roof);
                    Check.Equal("two more roots", 2, r.Clean.OutdoorLineRoots.Count);
                    Check.False("no warning about other networks", r.Clean.Reports.Exists(w => w.Contains("other pipe network")));
                    Check.Equal("no refnets", 0, r.Clean.Refnets.Count);
                    Check.Equal("three systems", 3, r.Topology.RootNodes.Count);
                    Check.Equal("nothing unreached", 0, r.Topology.Unreached.Count);
                    Check.Equal("no topology warnings", 0, r.Topology.Warnings.Count);
                    r.Is("A common", 2000, 0, SegmentKind.Main, "34.9-15.9 (67.2)");
                    r.Is("A 14", 8000, 0, SegmentKind.ToOutdoor, S14);
                    r.Is("A 10", 5000, 1500, SegmentKind.ToOutdoor, S10);
                    r.Is("B common", 3000, 20000, SegmentKind.Main, "41.3-19.1 (100.8-151.2)");
                    r.Is("B 28", 7500, 20000, SegmentKind.ToOutdoor, S26);
                    r.Is("C", 3000, 40000, SegmentKind.Main, S10);
                    Check.Equal("three outdoor systems", "10,24,36", string.Join(",", Sorted(r.Sizing.Outdoor.ConvertAll(o => o.Hp))));
                    Check.Equal("no warnings", 0, r.Sizing.Warnings.Count);
                    Check.True("can apply", r.Sizing.CanApply);
                }

                // The HP of the header is for the picked root's line only.
                OduRun chosen = Odu(V(0, 0), units, At.List(), 8, Roof);
                chosen.Is("A by the chosen 8 HP", 2000, 0, SegmentKind.Main, S8);
                chosen.Is("B by its own", 3000, 20000, SegmentKind.Main, "41.3-19.1 (100.8-151.2)");
            });
        }

        private static List<int> Sorted(List<int> values)
        {
            values.Sort();
            return values;
        }

        private static void OutdoorOtherNetworks()
        {
            Check.Case("other networks that are not such a line stay as today", () =>
            {
                // No outdoor unit; and an outdoor unit with two other ends.
                OduRun r = Odu(
                    V(0, 0), At.List(6000, 0, 8, 6000, 20000, 8), At.List(), 0,
                    0, 0, 6000, 0,
                    0, 10000, 6000, 10000,
                    0, 20000, 3000, 20000, 3000, 20000, 6000, 20000, 3000, 20000, 3000, 23000);
                Check.Equal("no other roots", 0, r.Clean.OutdoorLineRoots.Count);
                Check.True("the cleaner reports them", r.Clean.Reports.Exists(w => w.StartsWith("2 other pipe network")));
                Check.Equal("only the picked line is sized", 1, r.Sizing.Segments.Count);
                Check.True("the rest is unreached", r.Topology.Unreached.Count > 0);
            });
        }

        private static void OutdoorWrongTrees()
        {
            Check.Case("indoor units on both sides of the outdoor units: a warning and no size, never a wrong one", () =>
            {
                // Root 10 HP, an indoor unit at the first joint, 8 HP and an indoor unit beyond it.
                OduRun r = Odu(
                    V(0, 0), At.List(0, 0, 10, 8000, 4000, 8), At.List(4000, 4000, 100, 14000, 0, 100), 0,
                    0, 0, 4000, 0, 4000, 0, 4000, 4000, 4000, 0, 8000, 0, 8000, 0, 8000, 4000, 8000, 0, 14000, 0);
                Check.True("a warning", AnyContains(r.Sizing.Warnings, "both sides of the outdoor units"));
                Check.True("no outdoor kit", r.Sizing.Outdoor[0].Kit == null);
                Check.True("some pipe has no size", r.Sizing.Segments.Exists(s => !s.HasChosen));
                Check.False("cannot apply", r.Sizing.CanApply);
                Check.Equal("no refnet kits either", 0, r.Sizing.Kits.Count);

                // By hand it can still be written.
                foreach (SegmentSizing s in r.Sizing.Segments)
                {
                    if (!s.HasChosen)
                        r.Request.Overrides[s.Index] = S14;
                }

                Check.True("sizes set by hand can be applied", RefrigSizer.Compute(r.Request).CanApply);
            });

            Check.Case("the root at an indoor unit while an outdoor unit is an end", () =>
            {
                OduRun r = Odu(
                    V(0, 0), At.List(9000, 0, 10), At.List(5000, 3000, 100), 0,
                    0, 0, 5000, 0, 5000, 0, 9000, 0, 5000, 0, 5000, 3000);
                Check.True("a warning", AnyContains(r.Sizing.Warnings, "pick the outdoor unit as the root"));
                Check.False("cannot apply", r.Sizing.CanApply);
            });

            Check.Case("every end on an outdoor unit", () =>
            {
                OduRun r = Odu(V(0, 0), At.List(0, 0, 10, 6000, 0, 8), At.List(), 0, 0, 0, 6000, 0);
                Check.True("a warning", AnyContains(r.Sizing.Warnings, "Every pipe end is on an outdoor unit"));
                r.Is("the smaller side", 3000, 0, SegmentKind.ToOutdoor, S8);
            });
        }

        private static void OutdoorRefnetBlock()
        {
            Check.Case("a refnet that already stands between outdoor units: a warning, no refnet kit", () =>
            {
                NetworkTopology t = Tee();
                SizingResult r = RefrigSizer.Compute(new SizingRequest
                {
                    Topology = t, UnitIndexes = new[] { 14, 10 }, Outdoor = new[] { true, true }
                });
                Check.Equal("no kit", 0, r.Kits.Count);
                Check.True("a warning", AnyContains(r.Warnings, "R1 is a refnet that joins outdoor units"));
                Check.Equal("the pipes are sized", "34.9-15.9 (67.2)", r.Segments[0].ChosenText);
            });
        }

        private static void OutdoorNoneIsUnchanged()
        {
            Check.Case("without outdoor units the result does not depend on the new inputs", () =>
            {
                NetworkTopology t = Series();
                SizingResult before = Size(t, new[] { 100, 63, 40 });
                SizingResult after = RefrigSizer.Compute(new SizingRequest
                {
                    Topology = t, UnitIndexes = new[] { 100, 63, 40 }, Outdoor = new[] { false, false, false }
                });
                Check.Equal("HP", before.Hp, after.Hp);
                Check.Equal("no outdoor systems", 0, before.Outdoor.Count + after.Outdoor.Count);
                Check.Equal("warnings", string.Join("|", before.Warnings), string.Join("|", after.Warnings));
                Check.Equal("notes", string.Join("|", before.Notes), string.Join("|", after.Notes));
                for (int i = 0; i < before.Segments.Count; i++)
                {
                    Check.Equal("S" + (i + 1), before.Segments[i].ChosenText, after.Segments[i].ChosenText);
                    Check.Equal("kind " + (i + 1), t.Segments[i].Kind, after.Segments[i].Kind);
                    Check.Equal("total " + (i + 1), before.Segments[i].TotalIndex.ToString(), after.Segments[i].TotalText);
                }
            });
        }

        // ------------------------------------------------------------------ tables

        private static void IndexAndKw()
        {
            Check.Case("kW to index", () =>
            {
                int[] indexes = { 15, 20, 25, 32, 40, 50, 63, 71, 80, 100, 125, 140, 200, 250 };
                double[] kw = { 1.7, 2.2, 2.8, 3.6, 4.5, 5.6, 7.1, 8.0, 9.0, 11.2, 14.0, 16.0, 22.4, 28.0 };
                Check.Equal("tables line up", indexes.Length, kw.Length);
                for (int i = 0; i < indexes.Length; i++)
                {
                    Check.Equal("index list " + indexes[i], indexes[i], VrvTables.UnitIndexes[i]);
                    Check.Near("nominal kW of " + indexes[i], kw[i], VrvTables.NominalKw(indexes[i]), 1e-9);
                    Check.Equal("kW " + kw[i] + " maps to " + indexes[i], indexes[i], VrvTables.CoveringIndex(kw[i]));
                }

                // Rounded up to the next index, 3 percent over a nominal still counts as that nominal.
                Check.Equal("5.0 kW rounds up to 50", 50, VrvTables.CoveringIndex(5.0));
                Check.Equal("6.0 kW rounds up to 63", 63, VrvTables.CoveringIndex(6.0));
                Check.Equal("6.3 kW rounds up to 63", 63, VrvTables.CoveringIndex(6.3));
                Check.Equal("10.0 kW rounds up to 100", 100, VrvTables.CoveringIndex(10.0));
                Check.Equal("12.5 kW rounds up to 125", 125, VrvTables.CoveringIndex(12.5));
                Check.Equal("18 kW rounds up to 200", 200, VrvTables.CoveringIndex(18));
                Check.Equal("20 kW rounds up to 200", 200, VrvTables.CoveringIndex(20));
                Check.Equal("25 kW rounds up to 250", 250, VrvTables.CoveringIndex(25));
                Check.Equal("2.6 kW rounds up to 25", 25, VrvTables.CoveringIndex(2.6));
                Check.Equal("2.3 kW rounds up to 25", 25, VrvTables.CoveringIndex(2.3));
                Check.Equal("7.6 kW rounds up to 71", 71, VrvTables.CoveringIndex(7.6));
                Check.Equal("12 kW rounds up to 125", 125, VrvTables.CoveringIndex(12.0));
                Check.Equal("2.85 kW is within 3 percent of 2.8", 25, VrvTables.CoveringIndex(2.85));
                Check.Equal("8.2 kW is within 3 percent of 8.0", 71, VrvTables.CoveringIndex(8.2));
                Check.Equal("9.1 kW is within 3 percent of 9.0", 80, VrvTables.CoveringIndex(9.1));
                Check.Equal("above the list: the largest", 250, VrvTables.CoveringIndex(40));
                Check.True("40 kW is above the list", VrvTables.IsAboveUnitList(40));
                Check.False("28.5 kW is within 3 percent of the largest", VrvTables.IsAboveUnitList(28.5));
                Check.Equal("below the list: the smallest", 15, VrvTables.CoveringIndex(0.4));
                Check.True("2.85 kW is a nominal value", VrvTables.IsNominalKw(2.85));
                Check.False("3.0 kW is not", VrvTables.IsNominalKw(3.0));
                Check.Equal("dialog text", "25 · 2.8 kW", VrvTables.IndexText(25));
                Check.True("15, 71 and 140 are unconfirmed",
                    VrvTables.IsUnitUnconfirmed(15) && VrvTables.IsUnitUnconfirmed(71) && VrvTables.IsUnitUnconfirmed(140));
                Check.False("25 is confirmed", VrvTables.IsUnitUnconfirmed(25));
                Check.True("an index in the list", VrvTables.IsUnitIndex(63));
                Check.False("an index not in the list", VrvTables.IsUnitIndex(64));
            });
        }

        private static void CapacityTextParsing()
        {
            Check.Case("capacity text", () =>
            {
                double kw;
                Check.True("block name", CapacityText.TryParseKw("FCU-CAS-2.8 kW", out kw));
                Check.Near("2.8", 2.8, kw);
                Check.True("IU", CapacityText.TryParseKw("IU-5.6 kW", out kw));
                Check.Near("5.6", 5.6, kw);
                Check.True("no space", CapacityText.TryParseKw("FCU 2.8kW", out kw));
                Check.Near("2.8 again", 2.8, kw);
                Check.True("decimal comma", CapacityText.TryParseKw("IU 5,6 kW", out kw));
                Check.Near("5.6 again", 5.6, kw);
                Check.True("an unit tag in front", CapacityText.TryParseKw("FCU-1.1.1 2.8 kW", out kw));
                Check.Near("2.8 after the tag", 2.8, kw);
                Check.True("two digits before the point", CapacityText.TryParseKw("FCU 11.2 kW", out kw));
                Check.Near("11.2", 11.2, kw);
                Check.True("upper case", CapacityText.TryParseKw("AHU 14 KW", out kw));
                Check.Near("14", 14, kw);
                Check.True("the first one wins", CapacityText.TryParseKw("Cool 3 kW / Heat 3.2 kW", out kw));
                Check.Near("3", 3, kw);
                Check.False("no capacity", CapacityText.TryParseKw("FCU-CAS", out kw));
                Check.False("kWh is not kW", CapacityText.TryParseKw("12 kWh", out kw));
                Check.False("empty", CapacityText.TryParseKw("", out kw));
                Check.False("null", CapacityText.TryParseKw(null, out kw));
                Check.False("zero", CapacityText.TryParseKw("0 kW", out kw));
            });
        }

        private static void PairsAndCatalogue()
        {
            Check.Case("pairs and the layer catalogue", () =>
            {
                PipePair pair;
                Check.True("parse with bracket", PipePair.TryParse("15.9-9.5 (14)", out pair));
                Check.True("is 15.9/9.5", pair == new PipePair(15.9, 9.5));
                Check.True("parse without bracket", PipePair.TryParse("9.5-6.4", out pair));
                Check.True("is 9.5/6.4", pair == new PipePair(9.5, 6.4));
                Check.False("parse garbage", PipePair.TryParse("DN40", out pair));
                Check.Equal("key", "15.9-9.5", new PipePair(15.9, 9.5).Key);
                Check.Equal("label text", "%%C15.9/9.5", new PipePair(15.9, 9.5).LabelText);
                Check.Equal("label text of a short size", "%%C12.7/6.4", new PipePair(12.7, 6.4).LabelText);

                // Every pair the tables can give has a layer.
                double[][] pairs =
                {
                    new[] { 12.7, 6.4 }, new[] { 15.9, 9.5 }, new[] { 19.1, 9.5 }, new[] { 22.2, 9.5 },
                    new[] { 28.6, 12.7 }, new[] { 28.6, 15.9 }, new[] { 34.9, 15.9 }, new[] { 34.9, 19.1 },
                    new[] { 41.3, 19.1 }
                };
                foreach (double[] p in pairs)
                {
                    PipePair standard = new PipePair(p[0], p[1]);
                    Check.True(standard + " has a catalogue layer", RefrigCatalog.Has(standard));
                    Check.True(standard + " layer starts with EIA_1 RP",
                        RefrigCatalog.LayerFor(standard).StartsWith("EIA_1 RP "));
                }

                Check.Equal("15.9/9.5 keeps its bracket", "15.9-9.5 (14)", RefrigCatalog.TextFor(new PipePair(15.9, 9.5)));
                Check.Equal("28.6/12.7 layer", "EIA_1 RP 28.6-12.7 (33.6-44.8)",
                    RefrigCatalog.LayerFor(new PipePair(28.6, 12.7)));
                Check.Equal("12.7/6.4 has no bracket", "EIA_1 RP 12.7-6.4", RefrigCatalog.LayerFor(new PipePair(12.7, 6.4)));
                Check.False("19.1/12.7 has no layer", RefrigCatalog.Has(new PipePair(19.1, 12.7)));
                Check.True("no layer name for it", RefrigCatalog.LayerFor(new PipePair(19.1, 12.7)) == null);
            });
        }

        private static void UnitConnections()
        {
            Check.Case("refnet to unit by the unit's index", () =>
            {
                foreach (int index in new[] { 15, 20, 25, 32, 40, 50 })
                    Pair("index " + index, 12.7, 6.4, VrvTables.UnitConnection(index));
                foreach (int index in new[] { 63, 71, 80, 100, 125, 140 })
                    Pair("index " + index, 15.9, 9.5, VrvTables.UnitConnection(index));
                Pair("index 200", 19.1, 9.5, VrvTables.UnitConnection(200));
                Pair("index 250", 22.2, 9.5, VrvTables.UnitConnection(250));
            });
        }

        private static void BetweenRefnetEdges()
        {
            Check.Case("refnet to refnet at every band edge", () =>
            {
                Pair("1", 15.9, 9.5, VrvTables.BetweenRefnets(1));
                Pair("149", 15.9, 9.5, VrvTables.BetweenRefnets(149));
                Pair("150", 19.1, 9.5, VrvTables.BetweenRefnets(150));
                Pair("199", 19.1, 9.5, VrvTables.BetweenRefnets(199));
                Pair("200", 22.2, 9.5, VrvTables.BetweenRefnets(200));
                Pair("289", 22.2, 9.5, VrvTables.BetweenRefnets(289));
                Pair("290", 28.6, 12.7, VrvTables.BetweenRefnets(290));
                Pair("419", 28.6, 12.7, VrvTables.BetweenRefnets(419));
                Pair("420", 28.6, 15.9, VrvTables.BetweenRefnets(420));
                Pair("639", 28.6, 15.9, VrvTables.BetweenRefnets(639));
                Pair("640", 34.9, 19.1, VrvTables.BetweenRefnets(640));
                Pair("919", 34.9, 19.1, VrvTables.BetweenRefnets(919));
                Pair("920", 41.3, 19.1, VrvTables.BetweenRefnets(920));
                Pair("1350", 41.3, 19.1, VrvTables.BetweenRefnets(1350));
                Check.False("919 is confirmed", VrvTables.IsBetweenUnconfirmed(919));
                Check.True("920 is unconfirmed", VrvTables.IsBetweenUnconfirmed(920));
            });
        }

        private static void MainByHpTable()
        {
            Check.Case("main pipe by outdoor unit HP", () =>
            {
                Pair("5 HP", 15.9, 9.5, VrvTables.MainByHp(5));
                Pair("6 HP", 19.1, 9.5, VrvTables.MainByHp(6));
                Pair("8 HP", 19.1, 9.5, VrvTables.MainByHp(8));
                Pair("10 HP", 22.2, 9.5, VrvTables.MainByHp(10));
                foreach (int hp in new[] { 12, 14, 16 })
                    Pair(hp + " HP", 28.6, 12.7, VrvTables.MainByHp(hp));
                foreach (int hp in new[] { 18, 20, 22 })
                    Pair(hp + " HP", 28.6, 15.9, VrvTables.MainByHp(hp));
                Pair("24 HP", 34.9, 15.9, VrvTables.MainByHp(24));
                foreach (int hp in new[] { 26, 28, 30, 32, 34 })
                    Pair(hp + " HP", 34.9, 19.1, VrvTables.MainByHp(hp));
                foreach (int hp in new[] { 36, 38, 40, 42, 44, 46, 48, 50, 52, 54, 56, 58, 60 })
                    Pair(hp + " HP", 41.3, 19.1, VrvTables.MainByHp(hp));
                Pair("4 HP is taken as 5 HP", 15.9, 9.5, VrvTables.MainByHp(4));
                Check.True("6 HP is unconfirmed", VrvTables.IsMainUnconfirmed(6));
                Check.False("8 HP is confirmed", VrvTables.IsMainUnconfirmed(8));
            });
        }

        private static void DefaultHpAndRatio()
        {
            Check.Case("default outdoor unit and the outdoor index", () =>
            {
                int[] choices = { 4, 5, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30, 32, 34, 36, 38, 40, 42, 44, 46, 48, 50, 52, 54, 56, 58, 60 };
                Check.Equal("choices", choices.Length, VrvTables.HpChoices.Length);
                for (int i = 0; i < choices.Length; i++)
                    Check.Equal("choice " + i, choices[i], VrvTables.HpChoices[i]);

                Check.Equal("4 HP index", 100, VrvTables.OduIndex(4));
                Check.Equal("8 HP index", 200, VrvTables.OduIndex(8));
                Check.Equal("10 HP index", 250, VrvTables.OduIndex(10));
                Check.Equal("54 HP index", 1350, VrvTables.OduIndex(54));
                Check.Equal("60 HP index", 1500, VrvTables.OduIndex(60));

                Check.Equal("nothing entered", 4, VrvTables.DefaultHp(0));
                Check.Equal("100 fits 4 HP", 4, VrvTables.DefaultHp(100));
                Check.Equal("101 needs 5 HP", 5, VrvTables.DefaultHp(101));
                Check.Equal("125 fits 5 HP", 5, VrvTables.DefaultHp(125));
                Check.Equal("126 needs 6 HP", 6, VrvTables.DefaultHp(126));
                Check.Equal("150 fits 6 HP", 6, VrvTables.DefaultHp(150));
                Check.Equal("151 needs 8 HP", 8, VrvTables.DefaultHp(151));
                Check.Equal("200 fits 8 HP", 8, VrvTables.DefaultHp(200));
                Check.Equal("201 needs 10 HP", 10, VrvTables.DefaultHp(201));
                Check.Equal("250 fits 10 HP", 10, VrvTables.DefaultHp(250));
                Check.Equal("251 needs 12 HP", 12, VrvTables.DefaultHp(251));
                Check.Equal("1350 fits 54 HP", 54, VrvTables.DefaultHp(1350));
                Check.Equal("1351 needs 56 HP", 56, VrvTables.DefaultHp(1351));
                Check.Equal("1500 fits 60 HP", 60, VrvTables.DefaultHp(1500));
                Check.Equal("above the largest, the largest", 60, VrvTables.DefaultHp(2000));

                // Catalogue cooling kW of every size; 4 and 5 HP have none: index x 0.112.
                double[] kw =
                {
                    11.2, 14.0, 16.0, 22.4, 28.0, 33.5, 40.0, 45.0, 50.0, 56.0, 61.5, 67.0, 73.5, 78.5, 83.5, 89.5, 96.0,
                    101, 106, 112, 117, 123, 129, 134, 140, 146, 152, 157, 162, 168
                };
                Check.Equal("a kW per choice", choices.Length, kw.Length);
                for (int i = 0; i < choices.Length; i++)
                    Check.Near(choices[i] + " HP kW", kw[i], VrvTables.OduKw(choices[i]), 1e-9);

                // Ratio: 188 of 8 HP (200) is 94 %; 100 of 8 HP is 50 %; 260 of 8 HP is 130 %.
                NetworkTopology t = Tee();
                SizingResult r = Size(t, new[] { 125, 63 });
                Check.Equal("sum", 188, r.SumIndex);
                Check.Equal("default HP", 8, r.Hp);
                Check.True("it is the default", r.HpIsDefault);
                Check.Equal("outdoor index", 200, r.OduIndex);
                Check.Near("ratio", 94, r.Ratio, 1e-9);
                Check.Equal("no ratio warning at 94 %", 0, r.Warnings.FindAll(w => w.Contains("Connection ratio")).Count);

                SizingResult edgeLow = Size(t, new[] { 50, 50 }, 8);
                Check.Near("100 of 200 is 50 %", 50, edgeLow.Ratio, 1e-9);
                Check.False("50 % is inside the range", AnyContains(edgeLow.Warnings, "Connection ratio"));
                SizingResult low = Size(t, new[] { 40, 50 }, 8);
                Check.Near("90 of 200", 45, low.Ratio, 1e-9);
                Check.True("45 % warns", AnyContains(low.Warnings, "Connection ratio 45 %"));
                SizingResult edgeHigh = Size(t, new[] { 125, 135 }, 8);
                Check.Near("260 of 200", 130, edgeHigh.Ratio, 1e-9);
                Check.False("130 % is inside the range", AnyContains(edgeHigh.Warnings, "Connection ratio"));
                SizingResult high = Size(t, new[] { 140, 125 }, 8);
                Check.Near("265 of 200", 132.5, high.Ratio, 1e-9);
                Check.True("132.5 % warns", AnyContains(high.Warnings, "Connection ratio 133 %"));
                SizingResult chosen = Size(t, new[] { 125, 63 }, 12);
                Check.False("a chosen HP is not the default", chosen.HpIsDefault);
                Check.Equal("chosen HP", 12, chosen.Hp);
                Check.Near("188 of 300", 188.0 / 300 * 100, chosen.Ratio, 1e-9);
                Check.True("63 % is fine", !AnyContains(chosen.Warnings, "Connection ratio"));
                SizingResult unknown = Size(t, new[] { 125, 63 }, 7);
                Check.True("an HP that is not offered falls back to the default", unknown.HpIsDefault && unknown.Hp == 8);
            });
        }

        private static void RefnetKits()
        {
            Check.Case("refnet kits", () =>
            {
                foreach (int hp in new[] { 4, 5, 6 })
                    Check.Equal("first joint " + hp, "KHRQ22M20T", VrvTables.FirstKit(hp));
                foreach (int hp in new[] { 8, 10 })
                    Check.Equal("first joint " + hp, "KHRQ22M29T9", VrvTables.FirstKit(hp));
                foreach (int hp in new[] { 12, 14, 16, 18, 20, 22 })
                    Check.Equal("first joint " + hp, "KHRQ22M64T", VrvTables.FirstKit(hp));
                foreach (int hp in new[] { 24, 26, 36, 54, 56, 60 })
                    Check.Equal("first joint " + hp, "KHRQ22M75T", VrvTables.FirstKit(hp));

                Check.Equal("later 199", "KHRQ22M20T", VrvTables.LaterKit(199));
                Check.Equal("later 200", "KHRQ22M29T9", VrvTables.LaterKit(200));
                Check.Equal("later 289", "KHRQ22M29T9", VrvTables.LaterKit(289));
                Check.Equal("later 290", "KHRQ22M64T", VrvTables.LaterKit(290));
                Check.Equal("later 639", "KHRQ22M64T", VrvTables.LaterKit(639));
                Check.Equal("later 640", "KHRQ22M75T", VrvTables.LaterKit(640));
            });
        }

        // ------------------------------------------------------------------ sizing a tree

        private static void SingleUnit()
        {
            Check.Case("a single unit with no refnet: the pipe is the main, sized by the outdoor unit", () =>
            {
                SizingResult r = Size(Single(), new[] { 25 }, 8);
                Check.Equal("one segment", 1, r.Segments.Count);
                Check.Equal("kind", SegmentKind.Main, r.Segments[0].Kind);
                Check.Equal("8 HP main", "19.1-9.5 (22.4)", r.Segments[0].ChosenText);
                Check.True("can apply", r.CanApply);
                Check.Equal("no kits", 0, r.Kits.Count);
                Check.True("25 of 200 is a low connection ratio", AnyContains(r.Warnings, "Connection ratio 13 %"));

                SizingResult byDefault = Size(Single(), new[] { 25 });
                Check.Equal("default 4 HP", 4, byDefault.Hp);
                Check.Equal("4 HP main", "15.9-9.5 (14)", byDefault.Segments[0].ChosenText);
            });
        }

        private static void TeeOfTwoUnits()
        {
            Check.Case("a refnet with two units", () =>
            {
                SizingResult r = Size(Tee(), new[] { 125, 63 });
                Check.Equal("segments", 3, r.Segments.Count);
                Check.Equal("main by 8 HP", "19.1-9.5 (22.4)", r.Segments[0].ChosenText);
                Check.Equal("main total", 188, r.Segments[0].TotalIndex);
                Check.Equal("main units", 2, r.Segments[0].UnitCount);
                Check.Equal("125 is 15.9/9.5", "15.9-9.5 (14)", r.Segments[1].ChosenText);
                Check.Equal("63 is 15.9/9.5", "15.9-9.5 (14)", r.Segments[2].ChosenText);
                Check.Equal("to-unit total", 125, r.Segments[1].TotalIndex);
                Check.True("can apply", r.CanApply);
                Check.Equal("no warnings", 0, r.Warnings.Count);
                Check.Equal("one kit", 1, r.Kits.Count);
                Check.True("it is the first joint", r.Kits[0].First);
                Check.Equal("first joint at 8 HP", "KHRQ22M29T9", r.Kits[0].Kit);
                Check.Equal("its total", 188, r.Kits[0].TotalIndex);

                SizingResult small = Size(Tee(), new[] { 25, 20 });
                Check.Equal("small units connect at 12.7/6.4", "12.7-6.4", small.Segments[1].ChosenText);
                Check.Equal("small units connect at 12.7/6.4", "12.7-6.4", small.Segments[2].ChosenText);
                Check.Equal("the main is 4 HP", "15.9-9.5 (14)", small.Segments[0].ChosenText);

                SizingResult big = Size(Tee(), new[] { 250, 200 });
                Check.Equal("250", "22.2-9.5 (28)", big.Segments[1].ChosenText);
                Check.Equal("200", "19.1-9.5 (22.4)", big.Segments[2].ChosenText);
                Check.Equal("450 needs 18 HP", 18, big.Hp);
                Check.Equal("and the 18 HP main", "28.6-15.9 (50.4-61.6)", big.Segments[0].ChosenText);
            });
        }

        private static void SeriesSizing()
        {
            Check.Case("two refnets in series", () =>
            {
                NetworkTopology t = Series();
                SizingResult r = Size(t, new[] { 100, 100, 100 });
                Check.Equal("sum", 300, r.SumIndex);
                Check.Equal("12 HP", 12, r.Hp);
                Check.Equal("main by 12 HP", "28.6-12.7 (33.6-44.8)", r.Segments[0].ChosenText);
                Check.Equal("the pipe between has units 0 and 1: 200 is 22.2/9.5", "22.2-9.5 (28)", r.Segments[1].ChosenText);
                Check.Equal("its total", 200, r.Segments[1].TotalIndex);
                Check.Equal("its units", 2, r.Segments[1].UnitCount);
                Check.Equal("100 is 15.9/9.5", "15.9-9.5 (14)", r.Segments[2].ChosenText);
                Check.Equal("100 is 15.9/9.5", "15.9-9.5 (14)", r.Segments[3].ChosenText);
                Check.Equal("100 is 15.9/9.5", "15.9-9.5 (14)", r.Segments[4].ChosenText);
                Check.Equal("two kits", 2, r.Kits.Count);
                Check.Equal("the first joint at 12 HP", "KHRQ22M64T", r.Kits[0].Kit);
                Check.True("it is first", r.Kits[0].First);
                Check.Equal("the second joint at 200", "KHRQ22M29T9", r.Kits[1].Kit);
                Check.False("it is not first", r.Kits[1].First);
                Check.Equal("its total", 200, r.Kits[1].TotalIndex);
                Check.Equal("no warnings", 0, r.Warnings.Count);

                // Band edges on the pipe between refnets: units 0 + 1 = 149, 150, 199, 200.
                Check.Equal("149", "15.9-9.5 (14)", Size(t, new[] { 74, 75, 1 }, 12).Segments[1].ChosenText);
                Check.Equal("150", "19.1-9.5 (22.4)", Size(t, new[] { 75, 75, 1 }, 12).Segments[1].ChosenText);
                Check.Equal("199", "19.1-9.5 (22.4)", Size(t, new[] { 100, 99, 1 }, 12).Segments[1].ChosenText);
                Check.Equal("200", "22.2-9.5 (28)", Size(t, new[] { 100, 100, 1 }, 12).Segments[1].ChosenText);
                Check.Equal("289", "22.2-9.5 (28)", Size(t, new[] { 150, 139, 1 }, 24).Segments[1].ChosenText);
                Check.Equal("290", "28.6-12.7 (33.6-44.8)", Size(t, new[] { 150, 140, 1 }, 24).Segments[1].ChosenText);
            });
        }

        private static void CapAtTheMain()
        {
            Check.Case("a pipe between refnets is never larger than the main, gas and liquid each", () =>
            {
                NetworkTopology t = Series();
                // Units 0 and 1 total 500: the table gives 28.6/15.9.
                SizingResult small = Size(t, new[] { 250, 250, 50 }, 8);
                Check.Equal("8 HP main is 19.1/9.5", "19.1-9.5 (22.4)", small.Segments[0].ChosenText);
                Check.Equal("capped to the main", "19.1-9.5 (22.4)", small.Segments[1].ChosenText);
                Check.False("the cap is not manual", small.Segments[1].Manual);

                SizingResult liquid = Size(t, new[] { 250, 250, 50 }, 12);
                Check.Equal("12 HP main is 28.6/12.7", "28.6-12.7 (33.6-44.8)", liquid.Segments[0].ChosenText);
                Check.Equal("gas is the main's already, liquid is capped to 12.7",
                    "28.6-12.7 (33.6-44.8)", liquid.Segments[1].ChosenText);

                SizingResult open = Size(t, new[] { 250, 250, 50 }, 18);
                Check.Equal("18 HP main is 28.6/15.9", "28.6-15.9 (50.4-61.6)", open.Segments[0].ChosenText);
                Check.Equal("500 fits 28.6/15.9 under it", "28.6-15.9 (50.4-61.6)", open.Segments[1].ChosenText);

                // The cap uses the standard main, not an upsized one.
                SizingResult upsized = Size(t, new[] { 250, 250, 50 }, 12, true);
                Check.Equal("the main is upsized (liquid only: the template has no 31.8 layer)",
                    "28.6-15.9 (50.4-61.6)", upsized.Segments[0].ChosenText);
                Check.Equal("the pipe between stays under the standard 12 HP main",
                    "28.6-12.7 (33.6-44.8)", upsized.Segments[1].ChosenText);
            });
        }

        private static void ManualOverridesAreKept()
        {
            Check.Case("manual sizes are kept when the capacities change", () =>
            {
                NetworkTopology t = Series();
                Dictionary<int, string> overrides = new Dictionary<int, string>
                {
                    { 1, "28.6-15.9 (50.4-61.6)" }
                };

                SizingResult first = Size(t, new[] { 100, 100, 100 }, 0, false, overrides);
                Check.Equal("the manual size is used", "28.6-15.9 (50.4-61.6)", first.Segments[1].ChosenText);
                Check.True("it is manual", first.Segments[1].Manual);
                Check.Equal("the automatic size is still worked out", "22.2-9.5 (28)", first.Segments[1].AutoText);
                Check.False("others are not manual", first.Segments[2].Manual);

                SizingResult second = Size(t, new[] { 80, 80, 80 }, 0, false, overrides);
                Check.Equal("after a change it is still there", "28.6-15.9 (50.4-61.6)", second.Segments[1].ChosenText);
                Check.True("still manual", second.Segments[1].Manual);
                Check.Equal("the automatic size follows the change (160)", "19.1-9.5 (22.4)", second.Segments[1].AutoText);

                SizingResult same = Size(t, new[] { 100, 100, 100 }, 0, false,
                    new Dictionary<int, string> { { 1, "22.2-9.5 (28)" } });
                Check.False("a manual value equal to the automatic one is not marked", same.Segments[1].Manual);

                // Above the main: a warning.
                SizingResult above = Size(t, new[] { 100, 100, 100 }, 5, false,
                    new Dictionary<int, string> { { 1, "34.9-19.1 (72.8-95.2)" } });
                Check.Equal("the manual size is used", "34.9-19.1 (72.8-95.2)", above.Segments[1].ChosenText);
                Check.Contains("the segment says why", above.Segments[1].Warning, "larger than the main");
                Check.True("and the list of warnings", AnyContains(above.Warnings, "S2: larger than the main"));
                Check.True("it can still be applied", above.CanApply);

                SizingResult bad = Size(t, new[] { 100, 100, 100 }, 0, false,
                    new Dictionary<int, string> { { 1, "DN40" } });
                Check.Equal("an unknown manual size is ignored", "22.2-9.5 (28)", bad.Segments[1].ChosenText);
            });
        }

        private static void ToUnitOverrideWarns()
        {
            Check.Case("a pipe to a unit that is not the unit's connection size warns", () =>
            {
                NetworkTopology t = Tee();
                SizingResult r = Size(t, new[] { 125, 63 }, 0, false,
                    new Dictionary<int, string> { { 1, "12.7-6.4" } });
                Check.True("manual", r.Segments[1].Manual);
                Check.Contains("warning", r.Segments[1].Warning, "connection size");
                Check.True("in the list", AnyContains(r.Warnings, "S2:"));
                Check.True("applies anyway", r.CanApply);
            });
        }

        private static void MissingCapacityBlocksApply()
        {
            Check.Case("a unit without capacity blocks Apply", () =>
            {
                NetworkTopology t = Tee();
                SizingResult r = Size(t, new[] { 125, 0 });
                Check.False("cannot apply", r.CanApply);
                Check.Equal("one missing", 1, r.UnitsWithoutCapacity);
                Check.True("the warning says so", AnyContains(r.Warnings, "1 indoor unit(s) have no capacity"));
                Check.False("its pipe has no size", r.Segments[2].HasChosen);
                Check.Contains("and says why", r.Segments[2].Warning, "without capacity");
                Check.True("the main is sized from the others", r.Segments[0].HasChosen);
                Check.Equal("the sum counts only what is entered", 125, r.SumIndex);

                SizingResult shortList = Size(t, new int[0]);
                Check.Equal("an empty list: both missing", 2, shortList.UnitsWithoutCapacity);
                Check.False("cannot apply", shortList.CanApply);

                SizingResult withManual = Size(t, new[] { 125, 0 }, 0, false,
                    new Dictionary<int, string> { { 2, "12.7-6.4" } });
                Check.False("a manual size does not fix a missing capacity", withManual.CanApply);
            });
        }

        // ------------------------------------------------------------------ upsizing

        private static PipePair Up(int hp, Func<PipePair, bool> available, out string note)
        {
            return VrvTables.UpsizeMain(VrvTables.MainByHp(hp), hp, available, out note);
        }

        private static void UpsizeLadderWithEveryLayer()
        {
            Check.Case("main upsizing, one step on gas and liquid, when every size has a layer", () =>
            {
                string note;
                Func<PipePair, bool> everything = p => true;
                Pair("5 HP 15.9/9.5", 19.1, 12.7, Up(5, everything, out note));
                Check.True("no note", note == null);
                Pair("6 HP 19.1/9.5", 22.2, 12.7, Up(6, everything, out note));
                Pair("8 HP 19.1/9.5", 22.2, 12.7, Up(8, everything, out note));
                Pair("10 HP 22.2/9.5 (gas 25.4)", 25.4, 12.7, Up(10, everything, out note));
                Pair("12 HP 28.6/12.7 (gas 31.8)", 31.8, 15.9, Up(12, everything, out note));
                Pair("16 HP", 31.8, 15.9, Up(16, everything, out note));
                Pair("18 HP: no gas upsize", 28.6, 19.1, Up(18, everything, out note));
                Check.True("and no note for that", note == null);
                Pair("22 HP: no gas upsize", 28.6, 19.1, Up(22, everything, out note));
                Pair("24 HP 34.9/15.9 (gas 38.1)", 38.1, 19.1, Up(24, everything, out note));
                Pair("26 HP 34.9/19.1", 38.1, 22.2, Up(26, everything, out note));
                Pair("36 HP 41.3/19.1: gas has no step", 41.3, 22.2, Up(36, everything, out note));
                Check.True("none of these needed a note", note == null);
            });
        }

        private static void UpsizeWithTheTemplatesLayers()
        {
            Check.Case("main upsizing keeps to the layers the template has", () =>
            {
                string note;
                Pair("5 HP: only the gas can step up", 19.1, 9.5, Up(5, null, out note));
                Check.Contains("note names the gas", note, "gas");
                Pair("6 HP: only the gas", 22.2, 9.5, Up(6, null, out note));
                Pair("8 HP: only the gas", 22.2, 9.5, Up(8, null, out note));
                Pair("10 HP: 25.4 has no layer, kept", 22.2, 9.5, Up(10, null, out note));
                Check.Contains("note says kept", note, "kept the standard size");
                Pair("12 HP: only the liquid", 28.6, 15.9, Up(12, null, out note));
                Check.Contains("note names the liquid", note, "liquid");
                Pair("16 HP: only the liquid", 28.6, 15.9, Up(16, null, out note));
                Pair("18 HP: 28.6/19.1 has no layer, kept", 28.6, 15.9, Up(18, null, out note));
                Check.Contains("note says kept", note, "kept the standard size");
                Pair("24 HP: only the liquid", 34.9, 19.1, Up(24, null, out note));
                Pair("26 HP: kept", 34.9, 19.1, Up(26, null, out note));
                Pair("36 HP: kept", 41.3, 19.1, Up(36, null, out note));
                Check.Contains("note says kept", note, "kept the standard size");
            });
        }

        private static void UpsizeThroughCompute()
        {
            Check.Case("the upsize option changes only the main pipe", () =>
            {
                NetworkTopology t = Tee();
                SizingResult plain = Size(t, new[] { 125, 63 }, 12);
                SizingResult up = Size(t, new[] { 125, 63 }, 12, true);
                Check.Equal("plain main", "28.6-12.7 (33.6-44.8)", plain.Segments[0].ChosenText);
                Check.Equal("upsized main (liquid only)", "28.6-15.9 (50.4-61.6)", up.Segments[0].ChosenText);
                Check.Equal("the pipes to units are unchanged", plain.Segments[1].ChosenText, up.Segments[1].ChosenText);
                Check.True("a warning says what was done", AnyContains(up.Warnings, "only the liquid"));

                SizingResult kept = Size(t, new[] { 125, 63 }, 10, true);
                Check.Equal("10 HP stays at the standard size", "22.2-9.5 (28)", kept.Segments[0].ChosenText);
                Check.True("with a warning", AnyContains(kept.Warnings, "kept the standard size"));

                SizingResult all = Size(t, new[] { 125, 63 }, 10, true, null, p => true);
                Check.True("the main would be 25.4/12.7 where the layer existed", all.Segments[0].Auto == new PipePair(25.4, 12.7));
                Check.True("but with no catalogue text it has no usable size", !all.Segments[0].HasAuto);
            });
        }

        private static void UnconfirmedNotes()
        {
            Check.Case("unconfirmed cells are noted", () =>
            {
                NetworkTopology t = Tee();
                SizingResult r = Size(t, new[] { 15, 71 }, 6);
                Check.True("index 15", AnyContains(r.Notes, "Indoor index 15"));
                Check.True("index 71", AnyContains(r.Notes, "Indoor index 71"));
                Check.True("6 HP main", AnyContains(r.Notes, "main pipe size of 6 HP"));
                SizingResult confirmed = Size(t, new[] { 25, 32 }, 8);
                Check.Equal("nothing unconfirmed at 8 HP with 25 and 32", 0, confirmed.Notes.Count);
                SizingResult ten = Size(t, new[] { 25, 32 }, 10);
                Check.Equal("the outdoor index above 8 HP is confirmed", 0, ten.Notes.Count);
            });
        }

        private static void LongestPipe()
        {
            Check.Case("the longest pipe from the root, with 0.5 m per refnet", () =>
            {
                NetworkTopology t = Series();
                SizingResult r = Size(t, new[] { 100, 100, 100 });
                // The far unit (20000, 0): 20000 less two refnet bodies of 930, passing two refnets.
                Check.Near("pipe", 20000 - 2 * 930, r.LongestPipe, 1e-6);
                Check.Near("equivalent", 20000 - 2 * 930 + 2 * 500, r.LongestEquivalent, 1e-6);
                Check.Equal("the far unit", 0, r.LongestUnit);
            });
        }

        // ------------------------------------------------------------------ labels

        private static void LabelPlacement()
        {
            Check.Case("size label placement", () =>
            {
                SizeLabelPlacement p;
                Check.True("horizontal", SizeLabels.TryPlace(
                    new List<Vec2> { V(0, 0), V(4000, 0) }, 150, "%%C15.9/9.5", out p));
                Check.True("at the middle, 150 above", Near(V(2000, 150), p.Position));
                Check.Near("rotation 0", 0, p.Rotation, 1e-12);
                Check.Equal("text", "%%C15.9/9.5", p.Text);

                Check.True("horizontal, drawn the other way", SizeLabels.TryPlace(
                    new List<Vec2> { V(4000, 0), V(0, 0) }, 150, "t", out p));
                Check.Near("rotation stays readable", 0, p.Rotation, 1e-12);
                Check.True("still above the pipe", Near(V(2000, 150), p.Position));

                Check.True("vertical up", SizeLabels.TryPlace(
                    new List<Vec2> { V(0, 0), V(0, 4000) }, 150, "t", out p));
                Check.Near("rotation 90", Math.PI / 2, p.Rotation, 1e-12);
                Check.True("150 to the left of the pipe", Near(V(-150, 2000), p.Position));

                Check.True("vertical down", SizeLabels.TryPlace(
                    new List<Vec2> { V(0, 4000), V(0, 0) }, 150, "t", out p));
                Check.Near("rotation 90, not -90", Math.PI / 2, p.Rotation, 1e-12);
                Check.True("same place", Near(V(-150, 2000), p.Position));

                Check.True("45 degrees", SizeLabels.TryPlace(
                    new List<Vec2> { V(0, 0), V(1000, 1000) }, 100, "t", out p));
                Check.Near("rotation 45", Math.PI / 4, p.Rotation, 1e-12);
                Check.True("offset to the left of the reading direction",
                    Near(V(500 - 100 * Math.Sqrt(0.5), 500 + 100 * Math.Sqrt(0.5)), p.Position, 1e-9));

                Check.True("135 degrees reads the other way", SizeLabels.TryPlace(
                    new List<Vec2> { V(1000, 0), V(0, 1000) }, 100, "t", out p));
                Check.Near("rotation -45", -Math.PI / 4, p.Rotation, 1e-12);

                Check.True("the longest straight piece", SizeLabels.TryPlace(
                    new List<Vec2> { V(0, 0), V(1000, 0), V(1000, 5000), V(3000, 5000) }, 150, "t", out p));
                Check.True("is the vertical one", Near(V(850, 2500), p.Position));
                Check.Near("rotated 90", Math.PI / 2, p.Rotation, 1e-12);

                Check.True("the height sets the offset", SizeLabels.TryPlace(
                    new List<Vec2> { V(0, 0), V(4000, 0) }, 200, "t", out p));
                Check.True("200 above", Near(V(2000, 200), p.Position));

                Check.False("one point", SizeLabels.TryPlace(new List<Vec2> { V(0, 0) }, 150, "t", out p));
                Check.False("no length", SizeLabels.TryPlace(
                    new List<Vec2> { V(5, 5), V(5, 5) }, 150, "t", out p));
            });
        }
    }
}
