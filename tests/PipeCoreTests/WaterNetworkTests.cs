using System;
using System.Collections.Generic;
using System.Linq;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Sizing;
using static PipeCoreTests.Support;

namespace PipeCoreTests
{
    /// <summary>
    /// Phase B2 (docs/SIZING_REVIEW_PLAN.md 3.B): the AutoCAD-free parts of HVACWATERSIZE: reading kW / LPM out of texts, the
    /// pipe network as a tree of segments, the sizes by segment worked out by hand from the plan's table of largest flows
    /// (not from the implementation), the cuts and layers per size, and the saved options. The geometry is the one of the
    /// scripted scenario "watersize".
    /// </summary>
    internal static class WaterNetworkTests
    {
        public static void Run()
        {
            Check.Case("waternet: water text", WaterText);
            Check.Case("waternet: typed load", TypedLoad);
            Check.Case("waternet: tree of segments", TreeShape);
            Check.Case("waternet: sizes by segment", Sizes);
            Check.Case("waternet: cuts and layers", Layers);
            Check.Case("waternet: hand size raises the pipes above", ManualSize);
            Check.Case("waternet: no reading", NoReading);
            Check.Case("waternet: loop and unreached parts", LoopAndUnreached);
            Check.Case("waternet: root at a leaf", RootAtLeaf);
            Check.Case("waternet: options", Options);
            Check.Case("waternet: table edit", TableEdit);
        }

        // docs/SIZING_TABLE_EDIT_PLAN.md: one typed text to the same column of the selected rows (WaterTableEdit).
        private static void TableEdit()
        {
            WaterSizingSettings s = new WaterSizingSettings();
            Func<string, double?> parse = t => WaterNetworkSizing.ParseLoad(t, s);
            double?[] loads = { 1, 2, null };
            TableEditResult r = WaterTableEdit.ApplyLoad("15", new[] { 0, 2 }, loads, parse);
            Check.True("watertable load 15 to two rows", r.Valid && r.Edited.Count == 2 && loads[0] == 15 && loads[1] == 2 && loads[2] == 15, r.Status());
            Check.Equal("watertable load status", "Edited 2 rows, skipped 0.", r.Status());
            WaterTableEdit.ApplyLoad("6.3 LPM", new[] { 1 }, loads, parse);
            // 6.3 L/min = 0.378 m3/h; the kW is that volume over the m3/h of one kW at the settings' delta T.
            Check.Near("watertable load LPM in kW", 0.378 / WaterSizer.M3hPerKw(s), loads[1] ?? -1, 1e-9);
            r = WaterTableEdit.ApplyLoad("", new[] { 0, 1 }, loads, parse);
            Check.True("watertable load empty clears", r.Valid && loads[0] == null && loads[1] == null && loads[2] == 15);
            foreach (string bad in new[] { "abc", "-3" })
            {
                r = WaterTableEdit.ApplyLoad(bad, new[] { 2 }, loads, parse);
                Check.True("watertable load '" + bad + "' is not valid", !r.Valid && loads[2] == 15);
            }

            r = WaterTableEdit.ApplyLoad("4", new[] { 2, 5 }, loads, parse);
            Check.True("watertable load out of range skipped", r.Edited.Count == 1 && r.Skipped.Count == 1 && loads[2] == 4, r.Status());

            Dictionary<int, int> manual = new Dictionary<int, int>();
            r = WaterTableEdit.ApplySize("DN50", new[] { 0, 2 }, 3, manual);
            Check.True("watertable size DN50 to two rows", r.Valid && manual.Count == 2 && manual[0] == 50 && manual[2] == 50, r.Status());
            r = WaterTableEdit.ApplySize("65", new[] { 1, 2, 7 }, 3, manual);
            Check.True("watertable size 65, a row out of range skipped", manual[1] == 65 && manual[2] == 65 && r.Skipped.Count == 1, r.Status());
            Check.Equal("watertable size status", "Edited 2 rows, skipped 1.", r.Status());
            r = WaterTableEdit.ApplySize("", new[] { 0 }, 3, manual);
            Check.True("watertable size empty = Auto", r.Valid && !manual.ContainsKey(0) && manual.Count == 2);
            foreach (string bad in new[] { "DN47", "abc", "50x30" })
            {
                r = WaterTableEdit.ApplySize(bad, new[] { 1, 2 }, 3, manual);
                Check.True("watertable size '" + bad + "' is not valid", !r.Valid && manual[1] == 65 && manual[2] == 65);
            }
        }

        // The scenario: a trunk with two taps and a fork, one branch with a corner.
        //   trunk (0,0)-(20000,0); A down at x 4000 to y -4000; B down at x 12000 to y -3000;
        //   at x 20000: C up to y 5000 then east to x 24000 (a corner), D down to y -6000.
        private static PipeNetwork ScenarioNet()
        {
            return PipeNetwork.Build(new List<PipeCurve>
            {
                Line(0, "ROUGH", 0, 0, 20000, 0),
                Line(1, "ROUGH", 4000, 0, 4000, -4000),
                Line(2, "ROUGH", 12000, 0, 12000, -3000),
                Poly(3, "ROUGH", false, 20000, 0, 20000, 5000, 24000, 5000),
                Line(4, "ROUGH", 20000, 0, 20000, -6000)
            }, 1.0);
        }

        private static WaterNetwork ScenarioNetwork(PipeNetwork net, double rootX, double rootY)
        {
            return WaterNetwork.Build(net, WaterNetwork.NearestNode(net, V(rootX, rootY)));
        }

        private static int TerminalAt(WaterNetwork network, double x, double y)
        {
            for (int i = 0; i < network.Terminals.Count; i++)
            {
                if (network.TerminalPoints[i].DistanceTo(V(x, y)) < 1)
                    return i;
            }

            throw new InvalidOperationException("no terminal at " + x + ", " + y);
        }

        private static List<double?> Loads(WaterNetwork network, double a, double b, double c, double d)
        {
            List<double?> loads = new List<double?>(new double?[network.Terminals.Count]);
            loads[TerminalAt(network, 4000, -4000)] = a;
            loads[TerminalAt(network, 12000, -3000)] = b;
            loads[TerminalAt(network, 24000, 5000)] = c;
            loads[TerminalAt(network, 20000, -6000)] = d;
            return loads;
        }

        private static WaterSegmentSizing SegmentTo(WaterNetwork network, WaterNetworkSizing sizing, double x, double y)
        {
            foreach (WaterSegmentSizing row in sizing.Segments)
            {
                if (row.Segment.Points[row.Segment.Points.Count - 1].DistanceTo(V(x, y)) < 1)
                    return row;
            }

            throw new InvalidOperationException("no segment ending at " + x + ", " + y);
        }

        private static void WaterText()
        {
            FlowReading r;
            Check.True("name kW", FlowText.TryWater("Water-FCU 2.2 KW", out r) && r.Kind == FlowReadingKind.Kw);
            Check.Near("name kW value", 2.2, r.Value, 1e-12);
            Check.True("underscore name", FlowText.TryWater("Water Cassette Unit_2.5 kW", out r) && r.Kind == FlowReadingKind.Kw);
            Check.Near("underscore value", 2.5, r.Value, 1e-12);
            Check.True("AHU text: kW first, the air flow is not water",
                FlowText.TryWater("15 kw\n2590 cmh", out r) && r.Kind == FlowReadingKind.Kw && Math.Abs(r.Value - 15) < 1e-12);
            Check.True("LPM", FlowText.TryWater("6.32 LPM", out r) && r.Kind == FlowReadingKind.Volume && !r.IsAir);
            Check.Near("LPM in m3/h", 6.32 * 0.06, r.Value, 1e-12);
            Check.True("the template block text: LPM, not the 390 m3/h of its fan",
                FlowText.TryWater("6.32 LPM\n390 m3/h", out r) && r.Kind == FlowReadingKind.Volume && Math.Abs(r.Value - 0.3792) < 1e-9);
            Check.True("kW wins over LPM", FlowText.TryWater("6.32 LPM 2.2 kW", out r) && r.Kind == FlowReadingKind.Kw);
            Check.True("air only is no reading", !FlowText.TryWater("390 m3/h 540 CMH 250 L/s", out r) && r == null);
            Check.True("no unit is no reading", !FlowText.TryWater("FCU 12", out r));
            Check.True("thousands separator", FlowText.TryWater("1,200 kW", out r) && Math.Abs(r.Value - 1200) < 1e-12);
            Check.True("MTEXT codes", FlowText.TryWater("{\\fArial|b0;7.5 kW}\\P", out r) && Math.Abs(r.Value - 7.5) < 1e-12);

            // An LPM reading at 5 K stands for about the kW the template block names (6.32 LPM = 2.2 kW).
            WaterSizingSettings s = new WaterSizingSettings();
            FlowText.TryWater("6.32 LPM", out r);
            Check.Near("6.32 LPM is about 2.2 kW", 2.2, WaterNetworkSizing.KwOfReading(r, s), 2.2 * 0.01);
            Check.Near("kW stays", 7.5, WaterNetworkSizing.KwOfReading(new FlowReading { Kind = FlowReadingKind.Kw, Value = 7.5 }, s), 1e-12);
        }

        private static void TypedLoad()
        {
            FlowReading r;
            Check.True("number = kW", FlowText.TryTypedWater("2.2", out r) && r.Kind == FlowReadingKind.Kw && Math.Abs(r.Value - 2.2) < 1e-12);
            Check.True("comma decimal", FlowText.TryTypedWater("2,5", out r) && Math.Abs(r.Value - 2.5) < 1e-12);
            Check.True("with unit", FlowText.TryTypedWater("15 kW", out r) && r.Kind == FlowReadingKind.Kw);
            Check.True("LPM", FlowText.TryTypedWater("6.3 lpm", out r) && Math.Abs(r.Value - 0.378) < 1e-9);
            Check.True("m3/h typed is water", FlowText.TryTypedWater("1.5 m3/h", out r) && r.Kind == FlowReadingKind.Volume && Math.Abs(r.Value - 1.5) < 1e-12);
            Check.True("zero is allowed", FlowText.TryTypedWater("0", out r) && r.Value == 0);
            Check.True("negative refused", !FlowText.TryTypedWater("-3", out r));
            Check.True("negative with unit refused", !FlowText.TryTypedWater("-3 kW", out r));
            Check.True("text refused", !FlowText.TryTypedWater("abc", out r));
            Check.True("empty refused", !FlowText.TryTypedWater("  ", out r));

            double?[] filled = WaterNetworkSizing.BulkFill(new double?[] { 1, null, 3, null }, 7);
            Check.True("bulk fill", filled[0] == 1 && filled[1] == 7 && filled[2] == 3 && filled[3] == 7);
        }

        private static void TreeShape()
        {
            PipeNetwork net = ScenarioNet();
            WaterNetwork network = ScenarioNetwork(net, 0, 0);
            Check.Equal("seven segments: three trunk pieces, A, B, C, D", 7, network.Segments.Count);
            Check.Equal("four terminals", 4, network.Terminals.Count);
            Check.Equal("nothing left out", 0, network.UnsizedEdges.Count);
            Check.Equal("no unreached", 0, network.UnreachedEdges);
            Check.True("S1 starts at the root", network.Segments[0].Points[0].DistanceTo(V(0, 0)) < 1);
            Check.True("S1 ends at the first tee", network.Segments[0].Points[network.Segments[0].Points.Count - 1].DistanceTo(V(4000, 0)) < 1);
            Check.Near("S1 length", 4000, network.Segments[0].Length, 1e-6);
            // The corner does not split the branch: one segment of two edges, 5000 + 4000 mm.
            WaterSegment c = network.Segments.First(s => s.Points[s.Points.Count - 1].DistanceTo(V(24000, 5000)) < 1);
            Check.Equal("the corner branch is one segment of two edges", 2, c.Edges.Count);
            Check.Near("its length", 9000, c.Length, 1e-6);
            Check.Equal("with three points", 3, c.Points.Count);
            Check.True("its points run from the tee to the end", c.Points[0].DistanceTo(V(20000, 0)) < 1);
            foreach (WaterSegment s in network.Segments)
                Check.Equal("segment " + s.Index + " is numbered by tree order", s.Index, network.SegmentOfNode[s.Node]);
        }

        private static void Sizes()
        {
            PipeNetwork net = ScenarioNet();
            WaterNetwork network = ScenarioNetwork(net, 0, 0);
            WaterSizingSettings s = new WaterSizingSettings();
            WaterNetworkSizing sizing = WaterNetworkSizing.Compute(network, Loads(network, 2.2, 15, 80, 30), s, null);
            Check.True("can apply", sizing.CanApply);
            Check.Near("total kW", 127.2, sizing.TerminalTotalKw, 1e-9);
            Check.Near("root flow: 127.2 kW x 0.1718 m3/h", 127.2 * 3600.0 / (999.7 * 4.192 * 5), sizing.RootM3h, 1e-9);

            // Largest flows on the user's steel table (m3/h): DN20 1.561, DN25 2.492, DN32 4.349, DN40 5.900, DN50 9.423,
            // DN65 21.15, DN80 32.40. 1 kW = 0.1718 m3/h.
            //   A 2.2 kW = 0.378 m3/h -> DN15 would do, the smallest size is DN20
            //   B 15 kW = 2.577 -> over DN25 (2.492), DN32
            //   D 30 kW = 5.154 -> over DN32 (4.349), DN40 (5.900)
            //   C 80 kW = 13.75 -> over DN50 (9.423), DN65
            //   trunk 110 kW = 18.90 -> DN65; 125 kW = 21.48 -> over DN65 (21.15), DN80; 127.2 kW = 21.85 -> DN80
            Check.Equal("A: DN20", 20, SegmentTo(network, sizing, 4000, -4000).Result.Dn);
            Check.True("A: minimum flag", (SegmentTo(network, sizing, 4000, -4000).Result.Flags & WaterFlags.Minimum) != 0);
            Check.Equal("B: DN32", 32, SegmentTo(network, sizing, 12000, -3000).Result.Dn);
            Check.Equal("D: DN40", 40, SegmentTo(network, sizing, 20000, -6000).Result.Dn);
            Check.Equal("C (with its corner): DN65", 65, SegmentTo(network, sizing, 24000, 5000).Result.Dn);
            Check.Equal("trunk 12000..20000: DN65", 65, SegmentTo(network, sizing, 20000, 0).Result.Dn);
            Check.Equal("trunk 4000..12000: DN80", 80, SegmentTo(network, sizing, 12000, 0).Result.Dn);
            Check.Equal("S1 (0..4000): DN80", 80, SegmentTo(network, sizing, 4000, 0).Result.Dn);
            Check.Near("S1 load", 127.2, SegmentTo(network, sizing, 4000, 0).Kw, 1e-9);
            Check.Near("trunk 12000..20000 load", 110, SegmentTo(network, sizing, 20000, 0).Kw, 1e-9);
            Check.True("velocity and friction are given", SegmentTo(network, sizing, 4000, 0).Result.Velocity > 1 && SegmentTo(network, sizing, 4000, 0).Result.PaPerM > 100);
            Check.True("the smallest size is noted", SegmentTo(network, sizing, 4000, -4000).Note.Contains("DN20"));

            // Never smaller toward the plant, whatever the loads.
            foreach (WaterSegmentSizing row in sizing.Segments)
            {
                WaterSegment parent = network.Segments.FirstOrDefault(p => p.Node == row.Segment.Parent);
                if (parent != null)
                    Check.True("S" + (row.Segment.Index + 1) + " is not larger than its parent", sizing.Segments[parent.Index].Result.Dn >= row.Result.Dn);
            }

            // Condenser water carries kW x (1 + 1/COP) = 1.2 times the heat.
            WaterSizingSettings c = new WaterSizingSettings { Service = WaterService.Condenser };
            WaterNetworkSizing condenser = WaterNetworkSizing.Compute(network, Loads(network, 2.2, 15, 80, 30), c, null);
            Check.Near("condenser root flow x1.2", 1.2 * sizing.RootM3h, condenser.RootM3h, 1e-9);
            Check.Equal("condenser S1: 152.6 kW-equivalent = 26.2 m3/h, DN80", 80, SegmentTo(network, condenser, 4000, 0).Result.Dn);
            Check.Equal("condenser trunk 12000..20000: 132 kW-equivalent = 22.7 m3/h, DN80", 80, SegmentTo(network, condenser, 20000, 0).Result.Dn);
        }

        private static void Layers()
        {
            PipeNetwork net = ScenarioNet();
            WaterNetwork network = ScenarioNetwork(net, 0, 0);
            WaterNetworkSizing sizing = WaterNetworkSizing.Compute(network, Loads(network, 2.2, 15, 80, 30), new WaterSizingSettings(), null);
            List<MultiLayerSplit> splits = sizing.PlanLayers(net, dn => "L" + dn);
            Check.Equal("every curve has a plan", 5, splits.Count);

            MultiLayerSplit trunk = splits.First(p => p.CurveIndex == 0);
            Check.True("the trunk is not whole", trunk.WholeLayer == null);
            Check.True("the trunk is cut only where the size changes (x = 12000), not at the DN80 tee at 4000",
                trunk.CutPoints.Count > 0 && trunk.CutPoints.All(p => p.DistanceTo(V(12000, 0)) < 1e-6));
            Check.Equal("DN80 before the cut", "L80", trunk.LayerAt(V(2000, 0)));
            Check.Equal("DN80 up to the cut (past the tee)", "L80", trunk.LayerAt(V(8000, 0)));
            Check.Equal("DN65 after the cut", "L65", trunk.LayerAt(V(16000, 0)));

            Check.Equal("A whole on DN20", "L20", splits.First(p => p.CurveIndex == 1).WholeLayer);
            Check.Equal("B whole on DN32", "L32", splits.First(p => p.CurveIndex == 2).WholeLayer);
            Check.Equal("the corner polyline whole on DN65", "L65", splits.First(p => p.CurveIndex == 3).WholeLayer);
            Check.Equal("D whole on DN40", "L40", splits.First(p => p.CurveIndex == 4).WholeLayer);
            Check.Equal("all edges are sized", net.Edges.Count, sizing.DnByEdge().Count);
        }

        private static void ManualSize()
        {
            PipeNetwork net = ScenarioNet();
            WaterNetwork network = ScenarioNetwork(net, 0, 0);
            WaterSegment d = network.Segments.First(s => s.Points[s.Points.Count - 1].DistanceTo(V(20000, -6000)) < 1);
            Dictionary<int, int> manual = new Dictionary<int, int> { { d.Index, 100 } };
            WaterNetworkSizing sizing = WaterNetworkSizing.Compute(network, Loads(network, 2.2, 15, 60, 30), new WaterSizingSettings(), manual);
            WaterSegmentSizing row = sizing.Segments[d.Index];
            Check.Equal("D as typed", 100, row.Result.Dn);
            Check.True("marked by hand", row.Manual);
            Check.Equal("its own automatic size is kept for the table", 40, row.Result.AutoDn);
            Check.Equal("the trunk piece above it is raised to DN100", 100, SegmentTo(network, sizing, 20000, 0).Result.Dn);
            Check.True("and says so", (SegmentTo(network, sizing, 20000, 0).Result.Flags & WaterFlags.RaisedForBranch) != 0);
            Check.Equal("up to the plant", 100, SegmentTo(network, sizing, 4000, 0).Result.Dn);
            Check.Equal("the other branches do not change", 32, SegmentTo(network, sizing, 12000, -3000).Result.Dn);

            // A typed size that is not in the table is ignored.
            Dictionary<int, int> bad = new Dictionary<int, int> { { d.Index, 90 }, { 99, 50 } };
            WaterNetworkSizing ignored = WaterNetworkSizing.Compute(network, Loads(network, 2.2, 15, 60, 30), new WaterSizingSettings(), bad);
            Check.Equal("DN90 does not exist: automatic size", 40, ignored.Segments[d.Index].Result.Dn);
            Check.True("not marked", !ignored.Segments[d.Index].Manual);
        }

        private static void NoReading()
        {
            PipeNetwork net = ScenarioNet();
            WaterNetwork network = ScenarioNetwork(net, 0, 0);
            List<double?> loads = Loads(network, 2.2, 15, 60, 30);
            loads[TerminalAt(network, 20000, -6000)] = null;
            WaterNetworkSizing sizing = WaterNetworkSizing.Compute(network, loads, new WaterSizingSettings(), null);
            Check.True("still sized", sizing.CanApply);
            WaterSegmentSizing d = SegmentTo(network, sizing, 20000, -6000);
            Check.Equal("the terminal without a load gets the smallest size", 20, d.Result.Dn);
            Check.True("flagged", (d.Result.Flags & WaterFlags.NoFlow) != 0);
            Check.True("named in the warnings", sizing.Warnings.Any(w => w.Contains("1 terminal(s) have no load")));
            Check.Near("the others still count", 77.2, sizing.TerminalTotalKw, 1e-9);

            List<double?> none = new List<double?>(new double?[network.Terminals.Count]);
            WaterNetworkSizing empty = WaterNetworkSizing.Compute(network, none, new WaterSizingSettings(), null);
            Check.True("nothing to apply with no load at all", !empty.CanApply);
            Check.True("and the user is told", empty.Warnings.Any(w => w.Contains("No terminal has a load")));
        }

        private static void LoopAndUnreached()
        {
            // A loop between the two taps (a detour) and a separate square: both are left alone and reported.
            List<PipeCurve> curves = new List<PipeCurve>
            {
                Line(0, "ROUGH", 0, 0, 20000, 0),
                Line(1, "ROUGH", 4000, 0, 4000, -4000),
                Poly(2, "ROUGH", false, 4000, 0, 4000, 2000, 12000, 2000, 12000, 0),
                Poly(3, "ROUGH", true, 30000, 0, 34000, 0, 34000, 4000, 30000, 4000)
            };
            PipeNetwork net = PipeNetwork.Build(curves, 1.0);
            WaterNetwork network = ScenarioNetwork(net, 0, 0);
            Check.Equal("the square is not reached", 4, network.UnreachedEdges);
            Check.True("the detour or the trunk piece is a loop edge", network.UnsizedEdges.Count > 4);
            WaterNetworkSizing sizing = WaterNetworkSizing.Compute(network, new List<double?>(new double?[] { 5, 5, 5 }.Take(network.Terminals.Count).Select(v => (double?)v)), new WaterSizingSettings(), null);
            Check.True("loop warning", sizing.Warnings.Any(w => w.Contains("close a loop")));
            Check.True("unreached warning", sizing.Warnings.Any(w => w.Contains("4 pipe piece(s) are not connected to the root")));
            Check.True("the square gets no size", sizing.DnByEdge().Count < net.Edges.Count - 4);
        }

        private static void RootAtLeaf()
        {
            PipeNetwork net = ScenarioNet();
            WaterNetwork network = ScenarioNetwork(net, 24010, 5010);
            Check.Equal("same pipes, seven segments", 7, network.Segments.Count);
            Check.Equal("four terminals again", 4, network.Terminals.Count);
            Check.True("the old root is now a terminal", network.TerminalPoints.Any(p => p.DistanceTo(V(0, 0)) < 1));
            Check.True("the picked end is not", !network.TerminalPoints.Any(p => p.DistanceTo(V(24000, 5000)) < 1));
            Check.Equal("nearest node of a far point is still a node", true, WaterNetwork.NearestNode(net, V(-5000, 100)) >= 0);
        }

        private static void Options()
        {
            WaterSizeOptions d = new WaterSizeOptions();
            string error;
            Check.True("defaults are valid", d.IsValid(out error), error);
            Check.Equal("CHWS", PipeKind.Chws, d.Kind);
            Check.Near("5 K", 5, d.DeltaT);
            Check.Equal("DN20", 20, d.MinDn);
            Check.Near("1.2 m/s", 1.2, d.SmallMaxVelocity);
            Check.Near("400 Pa/m", 400, d.LargeMaxPaPerM);
            Check.Near("3 m/s", 3, d.LargeMaxVelocity);
            Check.True("labels off", !d.WriteLabels);
            Check.True("chilled service", d.ToSettings().Service == WaterService.Chilled && !d.IsCondenser);

            WaterSizeOptions back = WaterSizeOptions.Deserialize(new WaterSizeOptions
            {
                Kind = PipeKind.Cwr, DeltaT = 6, Cop = 4, Diversity = 0.8, MinDn = 25, SmallMaxVelocity = 1.0,
                LargeMaxPaPerM = 300, LargeMaxVelocity = 2.5, WriteLabels = true, LabelHeight = 200
            }.Serialize());
            Check.Equal("round trip kind", PipeKind.Cwr, back.Kind);
            Check.Near("round trip delta T", 6, back.DeltaT);
            Check.Near("round trip COP", 4, back.Cop);
            Check.Near("round trip diversity", 0.8, back.Diversity);
            Check.Equal("round trip min DN", 25, back.MinDn);
            Check.Near("round trip velocity", 1.0, back.SmallMaxVelocity);
            Check.Near("round trip friction", 300, back.LargeMaxPaPerM);
            Check.Near("round trip velocity above DN50", 2.5, back.LargeMaxVelocity);
            Check.True("round trip labels", back.WriteLabels);
            Check.Near("round trip label height", 200, back.LabelHeight);
            Check.True("condenser service for CWR", back.IsCondenser && back.ToSettings().Service == WaterService.Condenser);
            Check.Near("settings carry the numbers", 6, back.ToSettings().DeltaT);
            Check.Equal("settings carry the minimum", 25, back.ToSettings().MinDn);

            WaterSizeOptions bad = WaterSizeOptions.Deserialize("kind=xyz\ndeltat=-3\nmindn=17\ncop=abc\nnonsense\nlabels=0\nfill=12.5\n");
            Check.Equal("unknown kind keeps CHWS", PipeKind.Chws, bad.Kind);
            Check.Near("bad delta T keeps 5", 5, bad.DeltaT);
            Check.Equal("bad min DN keeps 20", 20, bad.MinDn);
            Check.Near("bad COP keeps 5", 5, bad.Cop);
            Check.True("fill is read", bad.FillKw.HasValue && Math.Abs(bad.FillKw.Value - 12.5) < 1e-12);
            Check.True("fill is never written", !back.Serialize().Contains("fill") && !bad.Serialize().Contains("fill"));
            Check.True("empty text is the defaults", WaterSizeOptions.Deserialize(null).DeltaT == 5);

            foreach (WaterSizeOptions wrong in new[]
            {
                new WaterSizeOptions { DeltaT = 0 }, new WaterSizeOptions { Cop = 0.5 }, new WaterSizeOptions { Diversity = 1.5 },
                new WaterSizeOptions { MinDn = 21 }, new WaterSizeOptions { SmallMaxVelocity = 0 }, new WaterSizeOptions { LargeMaxPaPerM = -1 },
                new WaterSizeOptions { LargeMaxVelocity = 9 }, new WaterSizeOptions { LabelHeight = 0 }, new WaterSizeOptions { FillKw = -2 },
                new WaterSizeOptions { Kind = PipeKind.Refrigerant }
            })
                Check.True("invalid options are refused: " + wrong.Serialize().Replace("\n", " "), !wrong.IsValid(out error) && error != null);

            Check.Equal("label text", "DN80 / 18.4 m3/h", WaterSizeOptions.LabelText(80, 18.42));
            Check.Equal("label text, small flow", "DN20 / 0.4 m3/h", WaterSizeOptions.LabelText(20, 0.378));
        }
    }
}
