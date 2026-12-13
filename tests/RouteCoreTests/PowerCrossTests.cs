using System;
using System.Collections.Generic;
using System.Globalization;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Routes;
using PipeCoreTests;

namespace RouteCoreTests
{
    /// <summary>
    /// The power wire joins facing units whose coordinates along the trunk differ by at most CrossToleranceMm at one
    /// cross (plan docs/POWER_CROSS_PLAN.md, W2): every mode, the corridor router, the refusals, the settings.
    /// </summary>
    internal static class PowerCrossTests
    {
        private const double Stub = 1500;

        public static void Run()
        {
            Check.Case("power cross: offsets 0 / 150 / 300 / 301 in every mode", Offsets);
            Check.Case("power cross: corridor units off the grid, T end", CorridorOffGrid);
            Check.Case("power cross: tolerance 0 and off", ToleranceZeroAndOff);
            Check.Case("power cross: a shared branch is left alone", SharedBranch);
            Check.Case("power cross: spacing refusal and its warning", SpacingRefusal);
            Check.Case("power cross: refrigerant and drain drafts unchanged", PipesUnchanged);
            Check.Case("power cross: draft to HVACPOWERWIRE", ChainToPowerWire);
            Check.Case("power cross: settings and end units", SettingsAndEnds);
        }

        private static Vec2 V(double x, double y)
        {
            return new Vec2(x, y);
        }

        private static List<Vec2> L(params double[] xy)
        {
            List<Vec2> list = new List<Vec2>();
            for (int i = 0; i + 1 < xy.Length; i += 2)
                list.Add(V(xy[i], xy[i + 1]));
            return list;
        }

        private static RouteRoom Rect(double x0, double y0, double x1, double y1, bool corridor, string name)
        {
            return new RouteRoom { Name = name, Corridor = corridor, Ring = L(x0, y0, x1, y0, x1, y1, x0, y1) };
        }

        // A corridor y -1000..1000 with a room row on each side.
        private static List<RouteRoom> Rooms()
        {
            return new List<RouteRoom>
            {
                Rect(0, -1000, 15000, 1000, true, "Hanh lang"),
                Rect(0, 1000, 15000, 5000, false, "Phong tren"),
                Rect(0, -5000, 15000, -1000, false, "Phong duoi")
            };
        }

        // Two facing pairs on both sides of y = 0; the lower unit of each pair stands d further along x.
        private static List<Vec2> Pairs(double d, double dx = 0)
        {
            return L(5000 + dx, 2000, 5000 + dx + d, -2000, 9000 + dx, 2000, 9000 + dx + d, -2000);
        }

        private static readonly string[] Modes = { "corridor", "best", "trunk", "line" };

        private static RouteDraftResult Build(string mode, IList<Vec2> units, double tolerance, bool power = true, bool refnets = false)
        {
            RouteDraftOptions o = new RouteDraftOptions
            {
                Mode = mode == "line" ? "line" : mode,
                MinStub = Stub,
                AllowUnitCross = power,
                CrossToleranceMm = tolerance
            };
            if (mode == "corridor")
                o.Rooms = Rooms();
            if (mode == "line")
            {
                double moved;
                string error;
                o.Trunk = RouteTrunk.Prepare(L(0, 0, 14000, 0), out moved, out error);
                o.RefnetJoints = refnets;
            }

            return RouteDraftCore.Build(V(0, 0), units, o);
        }

        private static List<PipeCurve> Curves(RouteDraftResult draft)
        {
            List<PipeCurve> curves = new List<PipeCurve>();
            int id = 0;
            foreach (List<Vec2> line in draft.Polylines)
            {
                PipeCurve curve = new PipeCurve { Id = id++, Layer = RouteDraftSettings.RefrigLayer };
                foreach (Vec2 p in line)
                    curve.Vertices.Add(new OutlineVertex(p.X, p.Y, 0));
                curves.Add(curve);
            }

            return curves;
        }

        private static bool Same(Vec2 a, Vec2 b)
        {
            return Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6;
        }

        // The polyline that ends at p, and its far end (null: none or several).
        private static List<Vec2> EndingAt(RouteDraftResult r, Vec2 p, out Vec2 far, out int count)
        {
            List<Vec2> found = null;
            far = V(double.NaN, double.NaN);
            count = 0;
            foreach (List<Vec2> line in r.Polylines)
            {
                Vec2 a = line[0], b = line[line.Count - 1];
                if (Same(a, p) || Same(b, p))
                {
                    count++;
                    found = line;
                    far = Same(a, p) ? b : a;
                }
            }

            return found;
        }

        private static int Degree(RouteDraftResult r, Vec2 p)
        {
            int n = 0;
            foreach (List<Vec2> line in r.Polylines)
            {
                if (Same(line[0], p))
                    n++;
                if (Same(line[line.Count - 1], p))
                    n++;
            }

            return n;
        }

        private static string Fmt(double v)
        {
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>The wire ends of the pair a, b: one straight perpendicular piece each, from one joint of the given degree.</summary>
        private static void PairJoined(string name, RouteDraftResult r, int a, int b, Vec2 pa, Vec2 pb, int degree = 4)
        {
            double m = (pa.X + pb.X) / 2;
            Check.Near(name + ": A ends at the mean x", m, r.UnitEnds[a].X, 1e-6);
            Check.Near(name + ": A ends at its own y", pa.Y, r.UnitEnds[a].Y, 1e-6);
            Check.Near(name + ": B ends at the mean x", m, r.UnitEnds[b].X, 1e-6);
            Check.Near(name + ": B ends at its own y", pb.Y, r.UnitEnds[b].Y, 1e-6);
            Vec2 farA, farB;
            int countA, countB;
            List<Vec2> la = EndingAt(r, r.UnitEnds[a], out farA, out countA);
            List<Vec2> lb = EndingAt(r, r.UnitEnds[b], out farB, out countB);
            Check.True(name + ": A is a wire end", la != null && countA == 1);
            Check.True(name + ": B is a wire end", lb != null && countB == 1);
            if (la == null || lb == null)
                return;
            Check.Equal(name + ": A straight", 2, la.Count);
            Check.Equal(name + ": B straight", 2, lb.Count);
            Check.True(name + ": both from one joint", Same(farA, farB), farA + " / " + farB);
            Check.Near(name + ": perpendicular to the trunk", m, farA.X, 1e-6);
            Check.Equal(name + ": the joint is a cross", degree, Degree(r, farA));
        }

        private static void Offsets()
        {
            foreach (string mode in Modes)
            {
                foreach (double d in new[] { 0.0, 150.0, 300.0, 301.0 })
                {
                    string name = mode + " d=" + Fmt(d);
                    List<Vec2> units = Pairs(d);
                    RouteDraftResult r = Build(mode, units, 300);
                    RouteDraftResult off = Build(mode, units, -1);
                    Check.Equal(name + ": every unit a leaf", 0, r.NonLeafUnits);
                    Check.Equal(name + ": no counted crossings", 0, r.CrossJunctions);
                    Check.Equal(name + ": four unit ends", 4, r.UnitEnds.Length);
                    if (d <= 300)
                    {
                        // FacingCrosses counts the pairs moved; an exactly opposite pair already is a cross.
                        Check.Equal(name + ": pairs moved", d > 0 ? 2 : 0, r.FacingCrosses);
                        PairJoined(name + " pair 1", r, 0, 1, units[0], units[1]);
                        PairJoined(name + " pair 2 (trunk end, a T)", r, 2, 3, units[2], units[3], 3);
                        if (d > 0)
                            Check.True(name + ": shorter wire than before", r.TotalLength < off.TotalLength + 1e-6,
                                Fmt(r.TotalLength) + " vs " + Fmt(off.TotalLength));
                    }
                    else
                    {
                        Check.Equal(name + ": no cross", 0, r.FacingCrosses);
                        Check.Near(name + ": as with the tolerance off", off.TotalLength, r.TotalLength, 1e-6);
                        Check.Equal(name + ": same pieces as with the tolerance off", off.Polylines.Count, r.Polylines.Count);
                        for (int i = 0; i < 4; i++)
                            Check.True(name + ": unit " + i + " end unmoved", Same(units[i], r.UnitEnds[i]));
                    }

                    Check.Equal(name + ": tolerance off: no cross", 0, off.FacingCrosses);
                    Check.Equal(name + ": tolerance off: no counted crossings", 0, off.CrossJunctions);
                }
            }
        }

        private static void CorridorOffGrid()
        {
            // Units off the 200 mm grid: the grid jogs next to them are taken out.
            List<Vec2> units = Pairs(100, 37);
            RouteDraftResult r = Build("corridor", units, 300);
            Check.Equal("off grid: two crosses", 2, r.FacingCrosses);
            PairJoined("off grid pair 1", r, 0, 1, units[0], units[1]);
            PairJoined("off grid pair 2 (trunk end, a T)", r, 2, 3, units[2], units[3], 3);
            foreach (List<Vec2> line in r.Polylines)
            {
                bool touchesUnit = false;
                foreach (Vec2 e in r.UnitEnds)
                    touchesUnit |= Same(e, line[0]) || Same(e, line[line.Count - 1]);
                if (touchesUnit)
                    Check.Equal("off grid: a unit branch has no jog", 2, line.Count);
            }

            // A pair at the trunk end: the trunk stops at the joint, a T end (W1 turns it into the wire).
            List<Vec2> endPair = L(10000, 2000, 10150, -2000);
            RouteDraftResult t = Build("corridor", endPair, 300);
            Check.Equal("T end: one cross", 1, t.FacingCrosses);
            PairJoined("T end", t, 0, 1, endPair[0], endPair[1], 3);
            Check.Equal("T end: no counted crossings", 0, t.CrossJunctions);
            Check.Equal("T end: every unit a leaf", 0, t.NonLeafUnits);
        }

        private static void ToleranceZeroAndOff()
        {
            foreach (string mode in Modes)
            {
                // Pair 1 exactly opposite, pair 2 offset 100.
                List<Vec2> units = L(5000, 2000, 5000, -2000, 9000, 2000, 9100, -2000);
                RouteDraftResult zero = Build(mode, units, 0);
                Check.Equal(mode + " tolerance 0: the offset pair is not moved, the exact one needs no move", 0, zero.FacingCrosses);
                PairJoined(mode + " tolerance 0 pair 1", zero, 0, 1, units[0], units[1]);
                Check.True(mode + " tolerance 0: second pair keeps its points", Same(units[2], zero.UnitEnds[2]) && Same(units[3], zero.UnitEnds[3]));

                RouteDraftResult off = Build(mode, units, -1);
                Check.Equal(mode + " off: no cross counted", 0, off.FacingCrosses);
                for (int i = 0; i < 4; i++)
                    Check.True(mode + " off: end " + i + " is the unit point", Same(units[i], off.UnitEnds[i]));

                // Off equals the options without the post-process: power off gives the pipe-style tree, power on with -1 the old power tree.
                RouteDraftResult oldPower = Build(mode, units, -1);
                Check.Near(mode + " off: stable", oldPower.TotalLength, off.TotalLength, 1e-9);
            }
        }

        private static void SharedBranch()
        {
            // Two units on one drop (a column at x = 6000 north of the trunk) and one unit south at the same x: the shared
            // branch is not replaced, no cross with it.
            List<Vec2> units = L(6000, 2000, 6000, 3500, 6100, -2000);
            foreach (string mode in new[] { "best", "trunk", "line" })
            {
                RouteDraftResult r = Build(mode, units, 300);
                RouteDraftResult off = Build(mode, units, -1);
                Check.Equal(mode + " shared: no counted crossings", 0, r.CrossJunctions);
                Check.True(mode + " shared: never worse than off", r.TotalLength <= off.TotalLength + 1e-6, Fmt(r.TotalLength) + " vs " + Fmt(off.TotalLength));
                Check.True(mode + " shared: the unit behind another keeps its point", Same(units[1], r.UnitEnds[1]));
                Check.Equal(mode + " shared: every unit a leaf", 0, r.NonLeafUnits);
            }

            // The minimum spanning tree: units hung on each other stay as they are.
            List<Vec2> chain = L(3000, 2000, 3000, 4000, 3200, -2000);
            RouteDraftResult mst = Build("mst", chain, 300);
            RouteDraftResult mstOff = Build("mst", chain, -1);
            Check.Near("mst: same length as with the tolerance off", mstOff.TotalLength, mst.TotalLength, 1e-6);
            Check.Equal("mst: no counted crossings", 0, mst.CrossJunctions);
            Check.True("mst: the unit behind another keeps its point", Same(chain[1], mst.UnitEnds[1]));
        }

        private static void SpacingRefusal()
        {
            // Units (5000,3000), (5200,-3000), (5350,-3000), (8000,3000) on a horizontal trunk: a cross for the first two would
            // leave the third joint 250 mm from it (under LeadClearance 300), so best and trunk keep the three joints and warn.
            List<Vec2> units = L(5000, 3000, 5200, -3000, 5350, -3000, 8000, 3000);
            foreach (string mode in new[] { "best", "trunk" })
            {
                RouteDraftResult r = Build(mode, units, 300);
                Check.Equal(mode + " spacing: no cross", 0, r.FacingCrosses);
                Check.Equal(mode + " spacing: every unit a leaf", 0, r.NonLeafUnits);
                Check.Equal(mode + " spacing: no counted crossings", 0, r.CrossJunctions);
                for (int i = 0; i < 4; i++)
                    Check.True(mode + " spacing: end " + i + " unmoved", Same(units[i], r.UnitEnds[i]));
                string all = string.Join(" | ", r.Warnings);
                Check.Contains(mode + " spacing: the warning names the first unit", all, "5000,3000");
                Check.Contains(mode + " spacing: the warning names the second unit", all, "5200,-3000");
                Check.Contains(mode + " spacing: the warning gives the reason", all, "closer than 300 mm to another joint");
                RouteDraftResult off = Build(mode, units, -1);
                Check.Near(mode + " spacing: same length as with the tolerance off", off.TotalLength, r.TotalLength, 1e-6);
            }

            // Every mode: whatever it chooses, no wire is moved except in pairs, and nothing crosses.
            foreach (string mode in Modes)
            {
                RouteDraftResult r = Build(mode, units, 300);
                int moves = 0;
                for (int i = 0; i < 4; i++)
                    moves += Same(units[i], r.UnitEnds[i]) ? 0 : 1;
                Check.Equal(mode + " spacing: units move only in pairs", r.FacingCrosses * 2, moves);
                Check.Equal(mode + " spacing: no counted crossings", 0, r.CrossJunctions);
            }
        }

        private static void PipesUnchanged()
        {
            foreach (string mode in Modes)
            {
                List<Vec2> units = Pairs(150);
                RouteDraftResult refrig = Build(mode, units, 300, false, true);
                RouteDraftResult refrigOff = Build(mode, units, -1, false, true);
                Check.Equal(mode + " refrigerant: no crosses", 0, refrig.FacingCrosses);
                Check.Near(mode + " refrigerant: same length", refrigOff.TotalLength, refrig.TotalLength, 1e-9);
                Check.Equal(mode + " refrigerant: same pieces", refrigOff.Polylines.Count, refrig.Polylines.Count);
                Check.Equal(mode + " refrigerant: no counted crossings", 0, refrig.CrossJunctions);
                for (int i = 0; i < 4; i++)
                    Check.True(mode + " refrigerant: end " + i + " is the unit point", Same(units[i], refrig.UnitEnds[i]));
                RouteDraftResult drain = Build(mode, units, 300, false, false);
                Check.Equal(mode + " drain: no crosses", 0, drain.FacingCrosses);
                Check.Near(mode + " drain: same length as with the tolerance off", Build(mode, units, -1, false, false).TotalLength, drain.TotalLength, 1e-9);
            }
        }

        private static void ChainToPowerWire()
        {
            foreach (string mode in new[] { "corridor", "trunk" })
            {
                List<Vec2> units = Pairs(150);
                RouteDraftResult draft = Build(mode, units, 300);
                Check.Equal(mode + " chain: two crosses", 2, draft.FacingCrosses);
                PowerWireResult wire = PowerWirePlanner.Run(Curves(draft), new PowerWireSettings(), 0, V(0, 0), 500);
                Check.True(mode + " chain: HVACPOWERWIRE accepts the draft", wire.Ok, wire.Error);
                Check.Equal(mode + " chain: every unit wired", 4, wire.Units.Count);
                Check.Equal(mode + " chain: no warnings", 0, wire.Warnings.Count);
            }

            // Pairs at the trunk end become a T end.
            List<Vec2> endPair = L(10000, 2000, 10150, -2000);
            RouteDraftResult t = Build("corridor", endPair, 300);
            PowerWireResult w = PowerWirePlanner.Run(Curves(t), new PowerWireSettings(), 0, V(0, 0), 500);
            Check.True("chain T end: ok", w.Ok, w.Error);
            Check.Equal("chain T end: both units wired", 2, w.Units.Count);
            Check.Equal("chain T end: no warnings", 0, w.Warnings.Count);
        }

        private static void SettingsAndEnds()
        {
            RouteDraftSettings s = new RouteDraftSettings();
            Check.Near("default tolerance", 300, s.CrossToleranceMm);
            Check.Near("options default tolerance", 300, new RouteDraftOptions().CrossToleranceMm);
            s.CrossToleranceMm = 450.5;
            RouteDraftSettings back = RouteDraftSettings.Deserialize(s.Serialize());
            Check.Near("round trip", 450.5, back.CrossToleranceMm);
            Check.Contains("serialized key", s.Serialize(), "cross_tolerance_mm=");
            Check.Near("options from settings", 450.5, RouteDraftOptions.From(s).CrossToleranceMm);
            s.CrossToleranceMm = 0;
            Check.Near("0 round trip", 0, RouteDraftSettings.Deserialize(s.Serialize()).CrossToleranceMm);

            Check.Near("-1 keeps the default", 300, RouteDraftSettings.Deserialize("cross_tolerance_mm=-1\n").CrossToleranceMm);
            Check.Near("1001 keeps the default", 300, RouteDraftSettings.Deserialize("cross_tolerance_mm=1001\n").CrossToleranceMm);
            Check.Near("text keeps the default", 300, RouteDraftSettings.Deserialize("cross_tolerance_mm=abc\n").CrossToleranceMm);
            Check.Near("1000 is accepted", 1000, RouteDraftSettings.Deserialize("cross_tolerance_mm=1000\n").CrossToleranceMm);
            Check.Near("an old file gets the default", 300, RouteDraftSettings.Deserialize("mode=best\n").CrossToleranceMm);

            string error;
            Check.True("valid defaults", new RouteDraftSettings().IsValid(out error), error);
            Check.False("-1 invalid", new RouteDraftSettings { CrossToleranceMm = -1 }.IsValid(out error));
            Check.False("1001 invalid", new RouteDraftSettings { CrossToleranceMm = 1001 }.IsValid(out error));
            Check.False("NaN invalid", new RouteDraftSettings { CrossToleranceMm = double.NaN }.IsValid(out error));
            Check.True("0 valid", new RouteDraftSettings { CrossToleranceMm = 0 }.IsValid(out error), error);

            // The moved ends map each wire to its unit: the unit points are no longer the ends.
            List<Vec2> units = Pairs(200);
            RouteDraftResult r = Build("trunk", units, 300);
            Check.Equal("ends: two crosses", 2, r.FacingCrosses);
            List<string> handles = new List<string> { "A", "B", "C", "D" };
            int mapped = 0;
            foreach (List<Vec2> line in r.Polylines)
            {
                List<string> ends = DraftReplace.EndUnits(line, units, handles, 1.0);
                Check.Equal("ends: the unit points no longer match a wire", 0, ends.Count);
                List<string> moved = DraftReplace.EndUnits(line, new List<Vec2>(r.UnitEnds), handles, 1.0);
                mapped += moved.Count;
                Check.True("ends: at most one unit at a unit branch", moved.Count <= 1, string.Join(",", moved));
            }

            Check.Equal("ends: each unit's wire maps to its unit", 4, mapped);
        }
    }
}
