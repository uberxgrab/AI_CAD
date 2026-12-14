using System;
using System.Collections.Generic;
using System.Linq;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Sizing;

namespace DuctCoreTests
{
    /// <summary>
    /// Phase A2 of docs/SIZING_REVIEW_PLAN.md, the AutoCAD-free parts: reading flows out of text (CMH, m3/h, L/s, LPM, kW),
    /// the bulk fill, mapping a sizing result to the segments of a DuctLineNetwork (Edge.Size, flow data), the options and the
    /// size mode of HVACDUCTLINE. Expected numbers are worked out here from the plan (unit factors, the preset caps), not
    /// copied from the code under test.
    /// </summary>
    internal static class DuctNetworkSizingTests
    {
        public static void Run()
        {
            Parsing();
            Typed();
            Presets();
            Mapping();
            ManualAndWarnings();
            FanAndMissing();
            Layout();
            Options();
            TableEdit();
        }

        // docs/SIZING_TABLE_EDIT_PLAN.md: one typed text to the same column of the selected rows (DuctTableEdit).
        private static void TableEdit()
        {
            Check.Case("dns table edit flow", () =>
            {
                double?[] flows = { 100, null, 300, 400 };
                TableEditResult r = DuctTableEdit.ApplyFlow("800", new[] { 1, 0, 2 }, flows);
                Check.True("dns flow valid", r.Valid);
                Check.Equal("dns flow edited", "1,0,2", string.Join(",", r.Edited));
                Check.Equal("dns flow values", "800|800|800|400", string.Join("|", flows.Select(f => f.HasValue ? f.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : "-")));
                Check.Equal("dns flow status", "Edited 3 rows, skipped 0.", r.Status());
                DuctTableEdit.ApplyFlow("250 L/s", new[] { 3 }, flows);
                Check.Near("dns flow 250 L/s is 900 CMH", 900, flows[3] ?? -1);
                r = DuctTableEdit.ApplyFlow("", new[] { 0, 3 }, flows);
                Check.True("dns flow empty clears", r.Valid && flows[0] == null && flows[3] == null && flows[1] == 800);
                foreach (string bad in new[] { "abc", "-5", "500x300" })
                {
                    r = DuctTableEdit.ApplyFlow(bad, new[] { 1, 2 }, flows);
                    Check.True("dns flow '" + bad + "' is not valid", !r.Valid && r.Edited.Count == 0 && flows[1] == 800 && flows[2] == 800);
                }

                Check.Equal("dns flow invalid status", "Not a valid value for this column: nothing changed.", r.Status());
                r = DuctTableEdit.ApplyFlow("500", new[] { 1, 9 }, flows);
                Check.True("dns flow out of range skipped", r.Edited.Count == 1 && r.Skipped.Count == 1 && flows[1] == 500, r.Status());
            });

            Check.Case("dns table edit flex", () =>
            {
                bool[] inline = { false, true, false };
                Dictionary<int, double> flex = new Dictionary<int, double>();
                TableEditResult r = DuctTableEdit.ApplyFlexDiameter("250", new[] { 0, 1, 2 }, inline, flex);
                Check.Equal("dns flex edited (inline skipped)", "0,2", string.Join(",", r.Edited));
                Check.Equal("dns flex skipped", "1", string.Join(",", r.Skipped));
                Check.True("dns flex values", flex.Count == 2 && flex[0] == 250 && flex[2] == 250 && !flex.ContainsKey(1));
                Check.Equal("dns flex status", "Edited 2 rows, skipped 1.", r.Status());
                DuctTableEdit.ApplyFlexDiameter("D300", new[] { 2 }, inline, flex);
                DuctTableEdit.ApplyFlexDiameter("Ø350", new[] { 0 }, inline, flex);
                Check.True("dns flex D300 and Ø350", flex[2] == 300 && flex[0] == 350);
                r = DuctTableEdit.ApplyFlexDiameter("", new[] { 0, 1 }, inline, flex);
                Check.True("dns flex empty = Auto", r.Valid && !flex.ContainsKey(0) && flex.ContainsKey(2) && r.Skipped.Count == 1);
                foreach (string bad in new[] { "40", "1300", "500x300", "abc" })
                {
                    r = DuctTableEdit.ApplyFlexDiameter(bad, new[] { 2 }, inline, flex);
                    Check.True("dns flex '" + bad + "' is not valid", !r.Valid && flex[2] == 300);
                }
            });

            Check.Case("dns table edit size", () =>
            {
                // Rows 1 and 3 are round (the last ducts before flexible ducts in a rectangular network).
                bool[] round = { false, true, false, true };
                Dictionary<int, DuctSize> manual = new Dictionary<int, DuctSize>();
                TableEditResult r = DuctTableEdit.ApplySize("500x300", new[] { 0, 1, 2 }, round, false, manual);
                Check.True("dns size 500x300 to every row", r.Edited.Count == 3 && manual.Values.All(s => s.Label == "500x300"), r.Status());
                r = DuctTableEdit.ApplySize("300", new[] { 0, 1, 2, 3 }, round, false, manual);
                Check.Equal("dns size bare number: round rows only", "1,3", string.Join(",", r.Edited));
                Check.Equal("dns size bare number: rectangular rows skipped", "0,2", string.Join(",", r.Skipped));
                Check.Equal("dns size status", "Edited 2 rows, skipped 2.", r.Status());
                Check.True("dns size round rows D300", manual[1].Label == "D300" && manual[3].Label == "D300");
                Check.Equal("dns size skipped row kept", "500x300", manual[0].Label);
                r = DuctTableEdit.ApplySize("300", new[] { 0, 2 }, round, true, manual);
                Check.True("dns size bare number in a round network: every row", r.Edited.Count == 2 && manual[0].Label == "D300" && manual[2].Label == "D300");
                r = DuctTableEdit.ApplySize("D250", new[] { 0 }, round, false, manual);
                Check.Equal("dns size D250 on a rectangular row", "D250", manual[0].Label);
                r = DuctTableEdit.ApplySize("", new[] { 0, 1 }, round, false, manual);
                Check.True("dns size empty = Auto", r.Valid && r.Edited.Count == 2 && !manual.ContainsKey(0) && !manual.ContainsKey(1) && manual.Count == 2);
                foreach (string bad in new[] { "abc", "500x", "x300" })
                {
                    r = DuctTableEdit.ApplySize(bad, new[] { 2, 3 }, round, false, manual);
                    Check.True("dns size '" + bad + "' is not valid", !r.Valid && manual.Count == 2 && manual[2].Label == "D300");
                }
            });
        }

        private static DuctLineCurve Curve(int id, string system, DuctSize size, params double[] xy)
        {
            DuctLineCurve curve = new DuctLineCurve { Id = id, System = system, Size = size, Layer = "M-DUCT" };
            for (int i = 0; i + 1 < xy.Length; i += 2)
                curve.Vertices.Add(new OutlineVertex(xy[i], xy[i + 1], 0));
            return curve;
        }

        // Trunk 0,0 -> 6000,0 -> 6000,4000 with a branch from 3000,0 down to 3000,-3000: two terminals.
        private static DuctLineNetwork Network(string system = "", DuctSize size = null)
        {
            DuctLineCurve[] curves =
            {
                Curve(0, system, size, 0, 0, 6000, 0),
                Curve(1, system, size, 6000, 0, 6000, 4000),
                Curve(2, system, size, 3000, 0, 3000, -3000)
            };
            return DuctLinePlanner.BuildNetwork(curves, new Vec2(0, 0), new DuctLineSettings());
        }

        private static double?[] Flows(DuctLineNetwork network, double up, double down)
        {
            // Terminals are in tree order; find each by its position.
            return network.Terminals.Select(t => (double?)(t.Point.Y > 0 ? up : down)).ToArray();
        }

        private static void Parsing()
        {
            Check.Case("a2 flow text units", () =>
            {
                double v;
                Check.True("a2 CMH glued", FlowText.TryAirflow("Supply Hepa_610x610 1200CMH", out v));
                Check.Near("a2 1200 CMH", 1200, v);
                Check.True("a2 M3/H glued upper case", FlowText.TryAirflow("540M3/H", out v));
                Check.Near("a2 540", 540, v);
                Check.True("a2 m3/h with a space", FlowText.TryAirflow("Fan 4500 m3/h", out v));
                Check.Near("a2 4500", 4500, v);
                Check.True("a2 cmh lower case", FlowText.TryAirflow("AHU-01 15 kw 2590 cmh", out v));
                Check.Near("a2 2590", 2590, v);
                Check.True("a2 L/s", FlowText.TryAirflow("250 L/s", out v));
                Check.Near("a2 250 L/s = 900 CMH (x3.6)", 900, v);
                Check.True("a2 l/s decimal comma", FlowText.TryAirflow("1,5 l/s", out v));
                Check.Near("a2 1.5 L/s = 5.4 CMH", 5.4, v);
                Check.True("a2 thousands separator", FlowText.TryAirflow("1,200 CMH", out v));
                Check.Near("a2 1,200 = 1200", 1200, v);
                Check.True("a2 centrifugal fan", FlowText.TryAirflow("Centrifugal Fan - 10000CMH", out v));
                Check.Near("a2 10000", 10000, v);
                Check.True("a2 cubic metre sign", FlowText.TryAirflow("300 m³/h", out v));
                Check.Near("a2 300", 300, v);
                Check.True("a2 mtext codes dropped", FlowText.TryAirflow("{\\fArial|b0;800 CMH}\\Pnote", out v));
                Check.Near("a2 800", 800, v);
            });

            Check.Case("a2 flow text other kinds", () =>
            {
                double v;
                Check.False("a2 no unit, no reading", FlowText.TryAirflow("610x610 AHU-01 500", out v));
                Check.False("a2 unit glued to letters is not a unit", FlowText.TryAirflow("1200CMHx", out v));
                Check.False("a2 empty", FlowText.TryAirflow("", out v));
                Check.False("a2 null", FlowText.TryAirflow(null, out v));

                List<FlowReading> water = FlowText.FindAll("Water-FCU 2.2 KW 6.32 LPM 390 m3/h");
                Check.Equal("a2 three readings", 3, water.Count);
                Check.True("a2 kW", water[0].Kind == FlowReadingKind.Kw && Math.Abs(water[0].Value - 2.2) < 1e-9);
                Check.True("a2 LPM is a water volume", water[1].Kind == FlowReadingKind.Volume && !water[1].IsAir);
                Check.Near("a2 6.32 LPM = 0.3792 m3/h", 0.3792, water[1].Value, 1e-9);
                Check.True("a2 m3/h is air", water[2].IsAir);
                Check.True("a2 first AIR reading skips the LPM", FlowText.TryAirflow("6.32 LPM 390 m3/h", out v));
                Check.Near("a2 390", 390, v);
                Check.False("a2 LPM alone is no airflow", FlowText.TryAirflow("6.32 LPM", out v));
                Check.Equal("a2 first of two", 100.0, FlowText.FindAll("100 CMH 200 CMH")[0].Value);
            });
        }

        private static void Typed()
        {
            Check.Case("a2 typed flow", () =>
            {
                double v;
                Check.True("a2 bare number is CMH", FlowText.TryTypedAirflow("800", out v));
                Check.Near("a2 800", 800, v);
                Check.True("a2 decimal comma", FlowText.TryTypedAirflow("1,5", out v));
                Check.Near("a2 1.5", 1.5, v);
                Check.True("a2 typed with unit", FlowText.TryTypedAirflow("800 L/s", out v));
                Check.Near("a2 2880", 2880, v);
                Check.True("a2 zero is a number", FlowText.TryTypedAirflow("0", out v));
                Check.False("a2 empty", FlowText.TryTypedAirflow("  ", out v));
                Check.False("a2 negative", FlowText.TryTypedAirflow("-5", out v));
                Check.False("a2 words", FlowText.TryTypedAirflow("many", out v));
            });

            Check.Case("a2 bulk fill", () =>
            {
                double?[] filled = DuctNetworkSizing.BulkFill(new double?[] { 800, null, null, 0 }, 500);
                Check.Equal("a2 fill count", 4, filled.Length);
                Check.Near("a2 kept 800", 800, filled[0].Value);
                Check.Near("a2 filled", 500, filled[1].Value);
                Check.Near("a2 filled too", 500, filled[2].Value);
                Check.Near("a2 a typed zero is kept", 0, filled[3].Value);
            });
        }

        private static void Presets()
        {
            Check.Case("a2 preset of a selection", () =>
            {
                Check.True("a2 SA is supply", DuctSizingSettings.PresetForSystems(new[] { "SA", "SA" }) == DuctPreset.Supply);
                Check.True("a2 majority", DuctSizingSettings.PresetForSystems(new[] { "RA", "EA", "SA" }) == DuctPreset.Return);
                Check.True("a2 SE is emergency", DuctSizingSettings.PresetForSystems(new[] { "SE" }) == DuctPreset.Emergency);
                Check.True("a2 PE is process", DuctSizingSettings.PresetForSystems(new[] { "pe" }) == DuctPreset.Process);
                Check.True("a2 unknown code maps to nothing", DuctSizingSettings.PresetForSystems(new[] { "XX", "" }) == null);
                Check.True("a2 empty", DuctSizingSettings.PresetForSystems(new string[0]) == null);
            });
        }

        private static void Mapping()
        {
            Check.Case("a2 network terminals", () =>
            {
                DuctLineNetwork network = Network();
                Check.True("a2 network ok", network.Ok);
                Check.Equal("a2 four tree segments (trunk split at the tee)", 4, network.Segments.Count);
                Check.Equal("a2 two terminals", 2, network.Terminals.Count);
                Check.True("a2 terminals are the far ends",
                    network.Terminals.Any(t => Math.Abs(t.Point.X - 6000) < 1e-6 && Math.Abs(t.Point.Y - 4000) < 1e-6)
                    && network.Terminals.Any(t => Math.Abs(t.Point.X - 3000) < 1e-6 && Math.Abs(t.Point.Y + 3000) < 1e-6));
                Check.True("a2 S1 starts at the root", network.Segments[0].Start.DistanceTo(new Vec2(0, 0)) < 1e-6);
                Check.Near("a2 S1 length", 3000, network.Segments[0].Length, 1e-6);
                Check.True("a2 failed network", !DuctLinePlanner.BuildNetwork(
                    new[] { Curve(0, "", null, 0, 0, 6000, 0) }, new Vec2(50000, 50000), new DuctLineSettings()).Ok);
            });

            Check.Case("a2 sizing mapped to segments", () =>
            {
                DuctLineNetwork network = Network("SA");
                DuctSizingSettings settings = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                DuctNetworkSizing sizing = DuctNetworkSizing.Compute(network, Flows(network, 1800, 1200), settings, null, null, false);
                Check.Equal("a2 one row per segment", 4, sizing.Segments.Count);
                Check.Near("a2 terminals add up", 3000, sizing.TerminalTotalCmh);
                Check.True("a2 can apply", sizing.CanApply);
                Check.Equal("a2 nothing missing", 0, sizing.MissingTerminals);

                // Flows accumulate toward the fan: S1 and S2 (before and after the tee) carry 3000 and 1800.
                Check.Near("a2 S1 = all", 3000, sizing.Segments[0].FlowCmh);
                foreach (DuctSegmentSizing row in sizing.Segments)
                {
                    DuctLineSegment segment = network.Segments[row.Segment];
                    bool toTop = Math.Abs(segment.End.X - 6000) < 1e-6 && segment.End.Y > 0;
                    bool toBottom = segment.End.Y < 0;
                    if (toBottom)
                    {
                        Check.Near("a2 branch carries its terminal", 1200, row.FlowCmh);
                        Check.True("a2 branch is an end segment", row.Role == FlowRole.End);
                    }

                    if (toTop)
                        Check.Near("a2 riser carries its terminal", 1800, row.FlowCmh);

                    // The caps of the supply preset hold, and the friction target is met unless flagged.
                    double cap = settings.MaxVelocityOf(row.Role);
                    Check.True("a2 v within cap " + row.Segment, row.Used.Velocity <= cap + 1e-9, row.Used.Velocity.ToString());
                    Check.True("a2 friction within R " + row.Segment, row.Used.PaPerM <= 0.8 + 1e-9, row.Used.PaPerM.ToString());
                    Check.True("a2 mapped size is the calculated one", row.Size.Label == DuctSize.Rect(row.Auto.Width, row.Auto.Height).Label);
                    Check.False("a2 not manual", row.Manual);
                }

                // Never smaller toward the fan (A1 rule) and the tee side sizes.
                for (int i = 0; i < sizing.Segments.Count; i++)
                {
                    int parent = network.Segments.ToList().FindIndex(s => s.ToNode == network.Segments[i].FromNode);
                    if (parent >= 0)
                    {
                        Check.True("a2 area never smaller toward the root " + i,
                            sizing.Segments[parent].Used.AreaM2 + 1e-12 >= sizing.Segments[i].Used.AreaM2);
                    }
                }

                // The branch (1200 CMH, cap 3 m/s) needs at least Q/v = 0.3333/3 = 0.1111 m2 and no smaller 50 mm size does.
                DuctSegmentSizing branch = sizing.Segments.First(r => network.Segments[r.Segment].End.Y < 0);
                Check.True("a2 branch area at least Q/vmax", branch.Used.AreaM2 >= 1200.0 / 3600.0 / 3.0 - 1e-9);
                Check.True("a2 branch is not much bigger than the minimum", branch.Used.AreaM2 <= BruteMinArea(1200.0 / 3600.0, 3, 0.8) * 1.15,
                    branch.Used.AreaM2.ToString());

                sizing.ApplyTo(network);
                DuctLinePlan plan = DuctLinePlanner.Layout(network, new DuctLineSettings());
                Check.True("a2 layout ok", plan.Ok);
                foreach (DuctLineRun run in plan.Runs)
                {
                    Check.Equal("a2 a flow per run segment", run.Sizes.Count, run.Flows.Count);
                    for (int k = 0; k < run.Sizes.Count; k++)
                    {
                        Check.True("a2 flow data set", run.Flows[k] != null && run.Flows[k].CmH > 0 && run.Flows[k].Velocity > 0);
                    }
                }

                // The sizes the layout draws are the ones calculated, segment by segment.
                // Pieces inserted before a reducer (L2, ExtraPieces) repeat the size of the segment before them.
                List<string> drawn = plan.Runs.SelectMany(r => r.Sizes.Where((s, k) => !r.ExtraPieces.Contains(k))).Select(s => s.Label)
                    .OrderBy(s => s).ToList();
                List<string> calculated = sizing.Segments.Select(r => r.Size.Label).OrderBy(s => s).ToList();
                Check.Equal("a2 layout draws the calculated sizes", string.Join(" ", calculated), string.Join(" ", drawn));
            });
        }

        // Smallest area (m2) on the 50 mm grid, width >= height, that meets v <= vmax and R, by brute force.
        private static double BruteMinArea(double q, double vmax, double r)
        {
            double best = double.MaxValue;
            for (double h = 150; h <= 2000; h += 50)
            {
                for (double w = h; w <= 6000; w += (w < 1000 ? 50 : 100))
                {
                    double a = w * h / 1e6;
                    if (q / a > vmax + 1e-9 || a >= best)
                        continue;
                    if (FluidMath.RectPressureGradient(q, w, h, FluidProps.Air) <= r + 1e-9)
                        best = a;
                }
            }

            return best;
        }

        private static void ManualAndWarnings()
        {
            Check.Case("a2 hand size", () =>
            {
                DuctLineNetwork network = Network("SA");
                DuctSizingSettings settings = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                int branch = network.Segments.First(s => s.End.Y < 0).Index;
                Dictionary<int, DuctSize> manual = new Dictionary<int, DuctSize> { { branch, DuctSize.Rect(300, 300) } };
                DuctNetworkSizing sizing = DuctNetworkSizing.Compute(network, Flows(network, 1800, 1200), settings, manual, null, false);
                DuctSegmentSizing row = sizing.Segments[branch];
                Check.True("a2 manual flag", row.Manual);
                Check.Equal("a2 manual size kept", "300x300", row.Size.Label);
                Check.Near("a2 v = 0.3333 / 0.09 = 3.7037 m/s", 1200.0 / 3600.0 / 0.09, row.Used.Velocity, 1e-9);
                Check.True("a2 over the end cap of 3 m/s", row.Used.Has(DuctSizeFlags.VelocityOver));
                Check.Contains("a2 warning names the cap", row.Warning, "3 m/s cap");
                Check.True("a2 auto size still reported", row.Auto.Width >= 150 && row.Auto.Label() != "");

                // A round size by hand.
                Dictionary<int, DuctSize> round = new Dictionary<int, DuctSize> { { branch, DuctSize.Round(400) } };
                DuctNetworkSizing r = DuctNetworkSizing.Compute(network, Flows(network, 1800, 1200), settings, round, null, false);
                Check.Near("a2 round v = Q / (pi d2 / 4)", (1200.0 / 3600.0) / (Math.PI * 0.4 * 0.4 / 4), r.Segments[branch].Used.Velocity, 1e-9);
                Check.True("a2 round size mapped", r.Segments[branch].Size.IsRound);

                // The hand size reaches the layout.
                r.ApplyTo(network);
                DuctLinePlan plan = DuctLinePlanner.Layout(network, new DuctLineSettings());
                Check.True("a2 layout draws the hand size", plan.Runs.SelectMany(x => x.Sizes).Any(s => s.IsRound && s.Label == "D400"));
            });

            Check.Case("a2 emergency preset is velocity only", () =>
            {
                DuctLineNetwork network = Network("SE");
                DuctSizingSettings settings = DuctSizingSettings.ForPreset(DuctPreset.Emergency);
                DuctNetworkSizing sizing = DuctNetworkSizing.Compute(network, Flows(network, 3600, 3600), settings, null, null, false);
                // 3600 CMH = 1 m3/s: the end segment (cap 15 m/s) needs 0.0667 m2, the main 7200 CMH needs 2/20 = 0.1 m2 at 20 m/s.
                Check.True("a2 main area >= Q/20", sizing.Segments[0].Used.AreaM2 >= 2.0 / 20 - 1e-9);
                Check.True("a2 main v <= 20", sizing.Segments[0].Used.Velocity <= 20 + 1e-9);
            });
        }

        private static void FanAndMissing()
        {
            Check.Case("a2 fan deviation", () =>
            {
                DuctLineNetwork network = Network("SA");
                DuctSizingSettings settings = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                double?[] flows = Flows(network, 1800, 1200);
                DuctNetworkSizing far = DuctNetworkSizing.Compute(network, flows, settings, null, 3600, false);
                Check.Near("a2 (3000 - 3600) / 3600 = -16.67 %", -100.0 / 6.0, far.DeviationPercent.Value, 1e-9);
                Check.True("a2 over 10 % warns", far.Warnings.Any(w => w.Contains("3600")));
                Check.Near("a2 not scaled by default", 3000, far.Segments[0].FlowCmh);

                DuctNetworkSizing near = DuctNetworkSizing.Compute(network, flows, settings, null, 3100, false);
                Check.False("a2 within 10 % is quiet", near.Warnings.Any());

                DuctNetworkSizing scaled = DuctNetworkSizing.Compute(network, flows, settings, null, 3600, true);
                Check.Near("a2 scaled to the fan: S1 carries 3600", 3600, scaled.Segments[0].FlowCmh, 1e-9);
                Check.Near("a2 scale factor 1.2", 1.2, scaled.ScaleFactor, 1e-12);

                DuctNetworkSizing none = DuctNetworkSizing.Compute(network, flows, settings, null, null, true);
                Check.True("a2 no fan, no deviation", !none.DeviationPercent.HasValue && Math.Abs(none.ScaleFactor - 1) < 1e-12);
            });

            Check.Case("a2 missing terminals", () =>
            {
                DuctLineNetwork network = Network("SA");
                DuctSizingSettings settings = DuctSizingSettings.ForPreset(DuctPreset.Supply);
                double?[] flows = network.Terminals.Select(t => t.Point.Y > 0 ? (double?)1800 : null).ToArray();
                DuctNetworkSizing sizing = DuctNetworkSizing.Compute(network, flows, settings, null, null, false);
                Check.Equal("a2 one missing", 1, sizing.MissingTerminals);
                Check.True("a2 still applies", sizing.CanApply);
                DuctSegmentSizing branch = sizing.Segments.First(r => network.Segments[r.Segment].End.Y < 0);
                Check.True("a2 branch flagged no flow", branch.Used.Has(DuctSizeFlags.NoFlow));
                Check.Equal("a2 smallest size", "150x150", branch.Size.Label);
                Check.Contains("a2 warning", branch.Warning, "no airflow");

                DuctNetworkSizing empty = DuctNetworkSizing.Compute(network, new double?[] { null, null }, settings, null, null, false);
                Check.False("a2 nothing to apply with no flow at all", empty.CanApply);
                double?[] filled = DuctNetworkSizing.BulkFill(flows, 500);
                DuctNetworkSizing bulk = DuctNetworkSizing.Compute(network, filled, settings, null, null, false);
                Check.Equal("a2 bulk fill leaves nothing missing", 0, bulk.MissingTerminals);
                Check.Near("a2 1800 + 500", 2300, bulk.TerminalTotalCmh);
            });
        }

        private static string Label(this DuctSizeResult r)
        {
            return r.IsRound ? DuctSize.Round(r.Width).Label : DuctSize.Rect(r.Width, r.Height).Label;
        }

        private static void Layout()
        {
            Check.Case("a2 BuildNetwork + Layout equals Plan", () =>
            {
                DuctLineCurve[] curves =
                {
                    Curve(0, "SA", DuctSize.Rect(600, 300), 0, 0, 6000, 0),
                    Curve(1, "SA", DuctSize.Rect(500, 300), 6000, 0, 6000, 4000),
                    Curve(2, "SA", null, 3000, 0, 3000, -3000)
                };
                DuctLineSettings settings = new DuctLineSettings { DefaultSize = DuctSize.Rect(400, 200) };
                DuctLinePlan plan = DuctLinePlanner.Plan(curves, new Vec2(0, 0), settings);
                DuctLinePlan staged = DuctLinePlanner.Layout(DuctLinePlanner.BuildNetwork(curves, new Vec2(0, 0), settings), settings);
                Check.Equal("a2 same ok", plan.Ok, staged.Ok);
                Check.Equal("a2 same runs", plan.Runs.Count, staged.Runs.Count);
                for (int i = 0; i < plan.Runs.Count; i++)
                {
                    Check.Equal("a2 same points " + i, string.Join(" ", plan.Runs[i].Points.Select(p => p.X + "," + p.Y)),
                        string.Join(" ", staged.Runs[i].Points.Select(p => p.X + "," + p.Y)));
                    Check.Equal("a2 same sizes " + i, string.Join(" ", plan.Runs[i].Sizes.Select(s => s.Label)),
                        string.Join(" ", staged.Runs[i].Sizes.Select(s => s.Label)));
                    Check.True("a2 no flow data without sizing", staged.Runs[i].Flows.All(f => f == null));
                }

                Check.Equal("a2 same tees", plan.Tees, staged.Tees);
                Check.Equal("a2 same reports", string.Join("|", plan.Reports), string.Join("|", staged.Reports));
            });

            Check.Case("a2 SetSize wins over the tag", () =>
            {
                DuctLineCurve[] curves = { Curve(0, "SA", DuctSize.Rect(600, 300), 0, 0, 6000, 0) };
                DuctLineNetwork network = DuctLinePlanner.BuildNetwork(curves, new Vec2(0, 0), new DuctLineSettings());
                Check.Equal("a2 tag seen", "600x300", network.Segments[0].TaggedSize.Label);
                network.SetSize(0, DuctSize.Rect(900, 400), new DuctFlowData { CmH = 5000, PaPerM = 0.7, Velocity = 3.5 });
                DuctLinePlan plan = DuctLinePlanner.Layout(network, new DuctLineSettings());
                Check.Equal("a2 the set size is drawn", "900x400", plan.Runs[0].Sizes[0].Label);
                Check.Near("a2 flow data follows", 5000, plan.Runs[0].Flows[0].CmH);
                Check.Equal("a2 the tag is still reported", "600x300", network.Segments[0].TaggedSize.Label);
            });
        }

        private static void Options()
        {
            Check.Case("a2 size mode and options", () =>
            {
                DuctLineOptions o = new DuctLineOptions { SizeMode = DuctLineSizeMode.Calculate };
                Check.True("a2 mode round trip", DuctLineOptions.Deserialize(o.Serialize()).SizeMode == DuctLineSizeMode.Calculate);
                Check.True("a2 fixed", DuctLineOptions.Deserialize("mode=fixed\n").SizeMode == DuctLineSizeMode.Fixed);
                Check.True("a2 old file keeps tags", DuctLineOptions.Deserialize("size=D250\nweld=50\n").SizeMode == DuctLineSizeMode.Tags);
                Check.True("a2 bad mode keeps tags", DuctLineOptions.Deserialize("mode=12\n").SizeMode == DuctLineSizeMode.Tags);
                Check.True("a2 default is tags", new DuctLineOptions().SizeMode == DuctLineSizeMode.Tags);

                DuctSizingOptions s = new DuctSizingOptions
                {
                    Preset = DuctPreset.Process, MaxHeight = 400, MaxWidth = 2000, MinSize = 200, AspectWarn = 5,
                    KeepHeight = false, Round = true, WriteFlowTag = false, WriteLabels = true, LabelHeight = 120, ScaleToFan = true,
                    FillCmh = 700
                };
                DuctSizingOptions back = DuctSizingOptions.Deserialize(s.Serialize());
                Check.True("a2 preset", back.Preset == DuctPreset.Process);
                Check.Near("a2 max height", 400, back.MaxHeight.Value);
                Check.Near("a2 max width", 2000, back.MaxWidth.Value);
                Check.Near("a2 min", 200, back.MinSize);
                Check.Near("a2 aspect", 5, back.AspectWarn);
                Check.False("a2 keep height", back.KeepHeight);
                Check.True("a2 round", back.Round);
                Check.False("a2 flow tag", back.WriteFlowTag);
                Check.True("a2 labels", back.WriteLabels);
                Check.Near("a2 label height", 120, back.LabelHeight);
                Check.True("a2 scale", back.ScaleToFan);
                Check.True("a2 the fill value is never saved", !back.FillCmh.HasValue);
                Check.Near("a2 but it is read (tests and bulk fill)", 700, DuctSizingOptions.Deserialize("fill=700\n").FillCmh.Value);

                DuctSizingOptions bad = DuctSizingOptions.Deserialize("minsize=5\naspect=0\nmaxheight=abc\npreset=nope\nlabelheight=1\n");
                Check.Near("a2 bad min ignored", 150, bad.MinSize);
                Check.Near("a2 bad aspect ignored", 4, bad.AspectWarn);
                Check.True("a2 bad height is none", !bad.MaxHeight.HasValue);
                Check.True("a2 bad preset ignored", bad.Preset == DuctPreset.Supply);
                Check.Near("a2 bad label height ignored", 150, bad.LabelHeight);

                // S2 (docs/DUCTLINE_SHOE_PLAN.md): calculated sides are multiples of 100 mm unless 50 is chosen; an old file gets 100.
                Check.Near("s2 default step", 100, DuctSizingOptions.Deserialize("minsize=150\n").SizeStep);
                Check.Near("s2 step kept", 50, DuctSizingOptions.Deserialize(new DuctSizingOptions { SizeStep = 50 }.Serialize()).SizeStep);
                Check.Near("s2 bad step ignored", 100, DuctSizingOptions.Deserialize("sizestep=30\n").SizeStep);
                foreach (double? limit in new double?[] { null, 300, 350 })
                {
                    DuctSizingSettings by100 = new DuctSizingOptions { MaxHeight = limit }.ToSettings(DuctPreset.Supply);
                    foreach (double cmh in new double[] { 100, 300, 700, 1300, 2500, 4200, 7000, 12000 })
                    {
                        foreach (FlowRole role in new[] { FlowRole.Main, FlowRole.Branch, FlowRole.End })
                        {
                            DuctSizeResult size = DuctSizer.SizeRect(cmh / 3600.0, role, by100, 0, null);
                            string name = "s2 " + cmh + " CMH " + role + " limit " + limit + ": " + size.Width + "x" + size.Height;
                            Check.True(name, size.Width % 100 == 0 && size.Height % 100 == 0 && size.Height >= 200 && size.Height <= (limit ?? 5000)
                                && !size.Has(DuctSizeFlags.VelocityOver) && !size.Has(DuctSizeFlags.FrictionOver));
                        }
                    }
                }

                string error;
                Check.False("s2 step 75 refused", new DuctSizingOptions { SizeStep = 75 }.IsValid(out error));
                Check.True("a2 defaults valid", new DuctSizingOptions().IsValid(out error));
                Check.False("a2 max height under the minimum", new DuctSizingOptions { MaxHeight = 100 }.IsValid(out error));

                DuctSizingSettings settings = new DuctSizingOptions { Preset = DuctPreset.Return, MaxHeight = 350, Round = true, KeepHeight = false }
                    .ToSettings(DuctPreset.Emergency);
                Check.Near("a2 preset caps come from the argument", 20, settings.MaxVelocityMain);
                Check.Near("a2 limit from the options", 350, settings.MaxHeight.Value);
                Check.True("a2 round and keep flags", settings.Round && !settings.KeepHeight);
            });
        }
    }
}
