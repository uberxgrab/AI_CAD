using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Routes;
using PipeCoreTests;

namespace RouteCoreTests
{
    internal static class RouteTests
    {
        private const double Stub = 1500;

        public static void Run()
        {
            Check.Case("single unit", SingleUnit);
            Check.Case("two units on a line", TwoUnitsOnALine);
            Check.Case("units on both sides", BothSides);
            Check.Case("target in the middle", TargetInTheMiddle);
            Check.Case("duplicate unit points", Duplicates);
            Check.Case("aligned with target", Aligned);
            Check.Case("unit on the target", UnitOnTarget);
            Check.Case("large coordinates", LargeCoordinates);
            Check.Case("forced modes and axes", ForcedModes);
            Check.Case("random invariants", RandomTrees);
            Check.Case("no units", NoUnits);
            Check.Case("settings", Settings);
            Check.Case("shaft helpers", ShaftHelpers);
            Check.Case("cleaner accepts drafts", CleanerAccepts);
            Check.Case("port transform", PortTransform);
            Check.Case("port rules", PortRules);
            Check.Case("port pick (world to block)", PortPick);
            Check.Case("draft tags and replacing earlier runs", DraftReplacing);
            Check.Case("power: facing units cross the trunk", PowerUnitCross);
            Check.Case("corridor names", CorridorNames);
            Check.Case("corridor settings", CorridorSettings);
            Check.Case("corridor U scene", CorridorUScene);
            Check.Case("corridor without rooms falls back", CorridorFallback);
            Check.Case("corridor random scenes", CorridorRandom);
            Check.Case("corridor stub and ports", CorridorStubAndPorts);
            Check.Case("corridor large area coarsens", CorridorCoarsens);
            Check.Case("corridor performance", CorridorPerformance);
            Check.Case("corridor cleaner acceptance", CorridorCleaner);
            Check.Case("port direction: one unit", PortDirectionSingle);
            Check.Case("port direction: rows", PortDirectionRows);
            Check.Case("port direction: random", PortDirectionRandom);
            Check.Case("port direction: close, turned, none, settings", PortDirectionSpecial);
            Check.Case("trunk line: straightening", TrunkPrepare);
            Check.Case("trunk line: straight, L and U trunks", TrunkLineShapes);
            Check.Case("trunk line: power wire, no directions", TrunkLinePower);
            Check.Case("trunk line: random", TrunkLineRandom);
            Check.Case("trunk line: special", TrunkLineSpecial);
        }

        private static Vec2 V(double x, double y)
        {
            return new Vec2(x, y);
        }

        private static RouteDraftResult Draft(Vec2 target, IList<Vec2> units, string mode = "best", string axis = "auto")
        {
            return RouteDraftCore.Build(target, units, new RouteDraftOptions { Mode = mode, TrunkAxis = axis, MinStub = Stub });
        }

        // Two pairs of units facing each other across y = 0 (user decision 06/12). With AllowUnitCross (the power wire) the
        // trunk runs between them and each unit gets a straight branch of its own; the pipes keep refusing four-way joints.
        private static void PowerUnitCross()
        {
            Vec2 t = V(0, 0);
            List<Vec2> units = new List<Vec2> { V(5000, 2000), V(5000, -2000), V(9000, 2000), V(9000, -2000) };
            RouteDraftResult power = RouteDraftCore.Build(t, units, new RouteDraftOptions { MinStub = Stub, AllowUnitCross = true });
            Check.True("power: a trunk wins", power.ModeUsed.StartsWith("trunk", StringComparison.Ordinal), power.ModeUsed);
            Check.Equal("power: no counted crossings", 0, power.CrossJunctions);
            Check.Equal("power: every unit at a wire end", 0, power.NonLeafUnits);
            Check.Near("power: the shortest tree, trunk between the units", 9000 + 4 * 2000, power.TotalLength, 1e-6);
            Check.Near("power: facing units get the same length (first pair)", power.UnitPathLengths[0], power.UnitPathLengths[1], 1e-6);
            Check.Near("power: facing units get the same length (second pair)", power.UnitPathLengths[2], power.UnitPathLengths[3], 1e-6);

            RouteDraftResult pipe = RouteDraftCore.Build(t, units, new RouteDraftOptions { MinStub = Stub });
            Check.Equal("pipes: still no four-way junctions", 0, pipe.CrossJunctions);
            Check.True("pipes: the facing-unit trunk is not taken", pipe.TotalLength > power.TotalLength + 1e-6,
                pipe.TotalLength.ToString(CultureInfo.InvariantCulture));
        }

        private static string Key(Vec2 p)
        {
            return (p.X + 0.0).ToString("R", CultureInfo.InvariantCulture) + "," + (p.Y + 0.0).ToString("R", CultureInfo.InvariantCulture);
        }

        private static double Manhattan(Vec2 a, Vec2 b)
        {
            return Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
        }

        /// <summary>
        /// The invariants of every draft: axis aligned, no duplicate or zero-length pieces, one tree, the
        /// unit points exact nodes (leaves unless the result admits otherwise), the target a node, lengths
        /// consistent, and the total no longer than the individual Manhattan paths plus the stub slack.
        /// </summary>
        private static void Invariants(string name, Vec2 target, IList<Vec2> units, RouteDraftResult r, double slack = 2 * Stub)
        {
            Dictionary<string, int> degree = new Dictionary<string, int>();
            Dictionary<string, Vec2> point = new Dictionary<string, Vec2>();
            HashSet<string> edges = new HashSet<string>();
            double length = 0;
            bool axisAligned = true, noZero = true, noDuplicate = true;
            foreach (List<Vec2> line in r.Polylines)
            {
                Check.True(name + ": polyline has >= 2 vertices", line.Count >= 2);
                for (int i = 0; i + 1 < line.Count; i++)
                {
                    Vec2 a = line[i], b = line[i + 1];
                    if (a.X != b.X && a.Y != b.Y)
                        axisAligned = false;
                    if (a.X == b.X && a.Y == b.Y)
                        noZero = false;
                    string ka = Key(a), kb = Key(b);
                    string edge = string.CompareOrdinal(ka, kb) < 0 ? ka + ">" + kb : kb + ">" + ka;
                    if (!edges.Add(edge))
                        noDuplicate = false;
                    length += a.DistanceTo(b);
                    degree[ka] = (degree.ContainsKey(ka) ? degree[ka] : 0) + 1;
                    degree[kb] = (degree.ContainsKey(kb) ? degree[kb] : 0) + 1;
                    point[ka] = a;
                    point[kb] = b;
                }
            }

            Check.True(name + ": segments axis aligned", axisAligned);
            Check.True(name + ": no zero-length pieces", noZero);
            Check.True(name + ": no duplicate pieces", noDuplicate);
            Check.Near(name + ": total length", length, r.TotalLength, 1e-6 * Math.Max(1, length) + 1e-6);

            bool any = false;
            foreach (Vec2 u in units)
            {
                if (Manhattan(u, target) > 1e-6)
                    any = true;
            }

            if (!any)
            {
                Check.Equal(name + ": no polylines", 0, r.Polylines.Count);
                return;
            }

            // One tree: edges = nodes - 1 and connected (walk from the target through the pieces).
            Check.Equal(name + ": edges = nodes - 1", point.Count - 1, edges.Count);
            Dictionary<string, List<string>> adjacent = new Dictionary<string, List<string>>();
            foreach (string e in edges)
            {
                string[] parts = e.Split('>');
                if (!adjacent.ContainsKey(parts[0]))
                    adjacent[parts[0]] = new List<string>();
                if (!adjacent.ContainsKey(parts[1]))
                    adjacent[parts[1]] = new List<string>();
                adjacent[parts[0]].Add(parts[1]);
                adjacent[parts[1]].Add(parts[0]);
            }

            Check.True(name + ": target is a node", point.ContainsKey(Key(target)));
            HashSet<string> seen = new HashSet<string> { Key(target) };
            Stack<string> stack = new Stack<string>();
            stack.Push(Key(target));
            while (stack.Count > 0)
            {
                string n = stack.Pop();
                List<string> next;
                if (!adjacent.TryGetValue(n, out next))
                    continue;
                foreach (string m in next)
                {
                    if (seen.Add(m))
                        stack.Push(m);
                }
            }

            Check.Equal(name + ": connected", point.Count, seen.Count);

            if (r.RootIsLeaf)
                Check.Equal(name + ": target is a leaf", 1, degree[Key(target)]);

            int nonLeaf = 0;
            double sumManhattan = 0;
            for (int i = 0; i < units.Count; i++)
            {
                Vec2 u = units[i];
                if (Manhattan(u, target) <= 1e-6)
                    continue;
                Check.True(name + ": unit " + i + " is an exact node", point.ContainsKey(Key(u)));
                if (point.ContainsKey(Key(u)) && degree[Key(u)] != 1)
                    nonLeaf++;
                sumManhattan += Manhattan(u, target);
                Check.True(name + ": unit " + i + " path >= Manhattan",
                    r.UnitPathLengths[i] >= Manhattan(u, target) - 1e-6,
                    r.UnitPathLengths[i].ToString("R", CultureInfo.InvariantCulture));
            }

            Check.True(name + ": every unit is a leaf", nonLeaf == 0 || r.NonLeafUnits > 0);
            Check.True(name + ": total <= sum of Manhattan paths + slack",
                r.TotalLength <= sumManhattan + slack + 1e-6,
                r.TotalLength.ToString("R", CultureInfo.InvariantCulture) + " > " + sumManhattan.ToString("R", CultureInfo.InvariantCulture));
        }

        private static List<Vec2> L(params double[] xy)
        {
            List<Vec2> list = new List<Vec2>();
            for (int i = 0; i + 1 < xy.Length; i += 2)
                list.Add(V(xy[i], xy[i + 1]));
            return list;
        }

        private static void SingleUnit()
        {
            Vec2 t = V(0, 0);
            List<Vec2> units = L(3000, 2000);
            RouteDraftResult r = Draft(t, units);
            Invariants("one", t, units, r);
            Check.Near("one: total is the Manhattan distance", 5000, r.TotalLength);
            Check.Near("one: unit path", 5000, r.UnitPathLengths[0]);
            Check.True("one: root leaf", r.RootIsLeaf);
            Check.Equal("one: no non-leaf units", 0, r.NonLeafUnits);
            Check.Equal("one: no warnings", 0, r.Warnings.Count);
        }

        private static void TwoUnitsOnALine()
        {
            Vec2 t = V(0, 0);
            List<Vec2> units = L(4000, 0, 8000, 0);
            RouteDraftResult r = Draft(t, units);
            Invariants("line2", t, units, r);
            Check.Equal("line2: both units are pipe ends", 0, r.NonLeafUnits);
            Check.Near("line2: near unit path", 4000 + 2 * Stub, r.UnitPathLengths[0], 4000 + 2 * Stub);
            Check.True("line2: far unit path at least 8000", r.UnitPathLengths[1] >= 8000 - 1e-6);

            // Two units stacked in a column with a horizontal-only trunk still work (units become pipe ends
            // by moving the trunk aside).
            List<Vec2> column = L(0, 3000, 0, 6000);
            RouteDraftResult c = Draft(t, column);
            Invariants("column", t, column, c);
        }

        private static void BothSides()
        {
            Vec2 t = V(0, 0);
            List<Vec2> units = L(3000, 2000, 6000, -1500, 9000, 2500, 12000, -3000, 5000, 3000);
            RouteDraftResult r = Draft(t, units);
            Invariants("both", t, units, r);
            Check.Equal("both: no non-leaf units", 0, r.NonLeafUnits);
            Check.True("both: shorter than the star of Manhattan paths", r.TotalLength < 3000 + 2000 + 6000 + 1500 + 9000 + 2500 + 12000 + 3000 + 5000 + 3000);
            Check.True("both: polylines are whole pieces", r.Polylines.Count >= units.Count);
        }

        private static void TargetInTheMiddle()
        {
            Vec2 t = V(5000, 0);
            List<Vec2> units = L(0, 2000, 1000, -2000, 9000, 1500, 10000, -2500, 5000, 4000);
            RouteDraftResult r = Draft(t, units);
            Invariants("middle", t, units, r);
            Check.True("middle: target is at a pipe end", r.RootIsLeaf);
        }

        private static void Duplicates()
        {
            Vec2 t = V(0, 0);
            List<Vec2> units = L(5000, 3000, 5000, 3000, 9000, -2000, 5000, 3000);
            RouteDraftResult r = Draft(t, units);
            Invariants("dup", t, units, r);
            Check.Near("dup: same unit, same path 0-1", r.UnitPathLengths[0], r.UnitPathLengths[1]);
            Check.Near("dup: same unit, same path 0-3", r.UnitPathLengths[0], r.UnitPathLengths[3]);

            RouteDraftResult single = Draft(t, L(5000, 3000, 9000, -2000));
            Check.Near("dup: the same tree as without duplicates", single.TotalLength, r.TotalLength);
        }

        private static void Aligned()
        {
            Vec2 t = V(0, 0);
            List<Vec2> units = L(0, 5000);
            RouteDraftResult r = Draft(t, units);
            Invariants("aligned", t, units, r);
            Check.Equal("aligned: one polyline", 1, r.Polylines.Count);
            Check.Equal("aligned: two vertices", 2, r.Polylines[0].Count);
            Check.Near("aligned: straight", 5000, r.TotalLength);

            // Units aligned with the target in x and y at once.
            List<Vec2> both = L(0, 5000, 7000, 0);
            RouteDraftResult b = Draft(t, both);
            Invariants("aligned2", t, both, b);
        }

        private static void UnitOnTarget()
        {
            Vec2 t = V(100, 100);
            List<Vec2> units = L(100, 100, 4100, 100);
            RouteDraftResult r = Draft(t, units);
            Invariants("on target", t, units, r);
            Check.Near("on target: path 0", 0, r.UnitPathLengths[0]);
            Check.Equal("on target: a warning", 1, r.Warnings.Count);

            List<Vec2> only = L(100, 100);
            RouteDraftResult n = Draft(t, only);
            Check.Equal("only on target: no polylines", 0, n.Polylines.Count);
            Check.Near("only on target: length 0", 0, n.TotalLength);
        }

        private static void LargeCoordinates()
        {
            Vec2 t = V(4000000.123, 4100000.456);
            List<Vec2> units = L(
                4003500.5, 4101200.25,
                4007200.75, 4098800.125,
                4010100.0, 4102500.5,
                4004800.375, 4103900.625);
            RouteDraftResult r = Draft(t, units);
            Invariants("large", t, units, r, 2 * Stub + 1e-3);
            Check.Equal("large: no non-leaf units", 0, r.NonLeafUnits);
            foreach (RouteDraftResult m in new[] { Draft(t, units, "mst"), Draft(t, units, "trunk", "vertical") })
                Invariants("large " + m.ModeUsed, t, units, m, 2 * Stub + 1e-3);
        }

        private static void ForcedModes()
        {
            Vec2 t = V(0, 0);
            List<Vec2> units = L(4000, 3000, 8000, -2000, 12000, 2500);
            RouteDraftResult h = Draft(t, units, "trunk", "horizontal");
            RouteDraftResult v = Draft(t, units, "trunk", "vertical");
            RouteDraftResult m = Draft(t, units, "mst");
            RouteDraftResult best = Draft(t, units);
            Check.Equal("mode name horizontal", "trunk horizontal", h.ModeUsed);
            Check.Equal("mode name vertical", "trunk vertical", v.ModeUsed);
            Check.Equal("mode name mst", "mst", m.ModeUsed);
            Invariants("forced h", t, units, h);
            Invariants("forced v", t, units, v);
            Invariants("forced mst", t, units, m);
            Invariants("best", t, units, best);
            Check.True("best is not longer than any forced mode",
                best.TotalLength <= Math.Min(h.TotalLength, Math.Min(v.TotalLength, m.TotalLength)) + 1e-6);

            // The horizontal trunk of a wide, flat layout has horizontal polylines longer than vertical ones.
            bool horizontalTrunk = false;
            foreach (List<Vec2> line in h.Polylines)
            {
                if (line.Count == 2 && line[0].Y == line[1].Y && Math.Abs(line[0].X - line[1].X) > 3000)
                    horizontalTrunk = true;
            }

            Check.True("forced horizontal has a long horizontal piece", horizontalTrunk);
        }

        private static void RandomTrees()
        {
            Random random = new Random(20260721);
            for (int trial = 0; trial < 120; trial++)
            {
                int n = 1 + random.Next(12);
                Vec2 t = V(random.Next(-20, 20) * 500, random.Next(-20, 20) * 500);
                List<Vec2> units = new List<Vec2>();
                for (int i = 0; i < n; i++)
                    units.Add(V(random.Next(-30, 30) * 250, random.Next(-30, 30) * 250));
                RouteDraftResult r = Draft(t, units);
                Invariants("random " + trial, t, units, r);
                RouteDraftResult m = Draft(t, units, "mst");
                Invariants("random mst " + trial, t, units, m);
                RouteDraftResult tr = Draft(t, units, "trunk");
                Invariants("random trunk " + trial, t, units, tr);
            }
        }

        private static void NoUnits()
        {
            RouteDraftResult r = Draft(V(0, 0), new List<Vec2>());
            Check.Equal("no units: nothing drawn", 0, r.Polylines.Count);
            Check.Equal("no units: mode none", "none", r.ModeUsed);
        }

        private static void Settings()
        {
            RouteDraftSettings s = new RouteDraftSettings();
            Check.True("defaults: refrigerant", s.DrawRefrig);
            Check.True("defaults: drain", s.DrawDrain);
            Check.False("defaults: power off", s.DrawPower);
            Check.Equal("defaults: mode", "corridor", s.Mode);
            Check.Equal("defaults: axis", "auto", s.TrunkAxis);

            s.DrawRefrig = false;
            s.DrawPower = true;
            s.Mode = "mst";
            s.TrunkAxis = "vertical";
            s.MinStub = 750.5;
            s.SeparateDrainTarget = true;
            RouteDraftSettings back = RouteDraftSettings.Deserialize(s.Serialize());
            Check.False("round trip: refrigerant", back.DrawRefrig);
            Check.True("round trip: power", back.DrawPower);
            Check.Equal("round trip: mode", "mst", back.Mode);
            Check.Equal("round trip: axis", "vertical", back.TrunkAxis);
            Check.Near("round trip: stub", 750.5, back.MinStub);
            Check.True("round trip: drain target", back.SeparateDrainTarget);
            Check.False("round trip: power target", back.SeparatePowerTarget);

            RouteDraftSettings bad = RouteDraftSettings.Deserialize("mode=zig\naxis=diagonal\nminstub=-5\nminstub=abc\nrubbish\n=x\r\nrefrig=1\r\n");
            Check.Equal("bad input keeps mode", "corridor", bad.Mode);
            Check.Equal("bad input keeps axis", "auto", bad.TrunkAxis);
            Check.Near("bad input keeps stub", 1500, bad.MinStub);
            Check.True("never throws on empty", RouteDraftSettings.Deserialize(null).DrawRefrig);

            string error;
            Check.True("valid defaults", new RouteDraftSettings().IsValid(out error));
            RouteDraftSettings none = new RouteDraftSettings { DrawRefrig = false, DrawDrain = false };
            Check.False("no draft is invalid", none.IsValid(out error));
            Check.Contains("no draft message", error, "at least one");
        }

        private static void ShaftHelpers()
        {
            List<Vec2> square = L(4000000, 4000000, 4001000, 4000000, 4001000, 4002000, 4000000, 4002000);
            Vec2 c = RouteDraftCore.PolygonCentre(square);
            Check.Near("centre x", 4000500, c.X, 1e-6);
            Check.Near("centre y", 4001000, c.Y, 1e-6);

            // A clockwise L shape keeps a sensible centroid (sign of the area cancels).
            List<Vec2> ell = L(0, 0, 0, 2000, 1000, 2000, 1000, 1000, 2000, 1000, 2000, 0);
            Vec2 e = RouteDraftCore.PolygonCentre(ell);
            Check.Near("L centre x", 2500.0 / 3 + 0, e.X, 1e-6);

            Vec2 line = RouteDraftCore.PolygonCentre(L(0, 0, 100, 0));
            Check.Near("degenerate polygon falls back to the box centre", 50, line.X);

            List<Vec2> centres = L(0, 0, 10000, 0, 5000, 5000);
            Check.Equal("nearest centre", 2, RouteDraftCore.NearestIndex(V(5200, 4000), centres));
            Check.Equal("nearest of none", -1, RouteDraftCore.NearestIndex(V(0, 0), new List<Vec2>()));

            Vec2 centroid = RouteDraftCore.Centroid(L(0, 0, 4000, 0, 4000, 2000, 0, 2000));
            Check.Near("centroid x", 2000, centroid.X);
            Check.Near("centroid y", 1000, centroid.Y);
        }

        // ------------------------------------------------------------------ the HVACREFRIG cleaner

        private static RefrigResult Clean(Vec2 root, RouteDraftResult draft)
        {
            RefrigInput input = new RefrigInput { RootPoint = root };
            foreach (PipeCurve curve in Curves(draft))
                input.Curves.Add(curve);
            return RefrigCleaner.Run(input);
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

        private static void CleanerAccepts()
        {
            Vec2 t = V(0, 0);
            List<List<Vec2>> scenes = new List<List<Vec2>>
            {
                L(3000, 2000),
                L(4000, 0, 8000, 0),
                L(3000, 2000, 6000, -1500, 9000, 2500, 12000, -3000, 5000, 3000),
                L(0, 5000, 7000, 0, -4000, 3000)
            };
            int scene = 0;
            foreach (List<Vec2> units in scenes)
            {
                foreach (string mode in new[] { "trunk", "mst", "best" })
                {
                    string name = "cleaner " + scene + " " + mode;
                    RouteDraftResult draft = Draft(t, units, mode);
                    RefrigResult result = Clean(t, draft);
                    Check.True(name + ": cleaner ok", result.Ok, result.Error);
                    Check.True(name + ": root found", result.HasRoot);
                    Check.Near(name + ": root at the target", 0, Manhattan(result.Root, t), 1.0);
                    Check.Equal(name + ": one network", 1, result.Components);
                    foreach (string report in result.Reports)
                        Check.False(name + ": no degree-4 junction", report.Contains("Degree-4"), report);

                    // Every unit is an end of a cleaned path.
                    int ends = 0;
                    foreach (Vec2 u in units)
                    {
                        bool isEnd = false;
                        foreach (RefrigPath path in result.Paths)
                        {
                            if (Manhattan(path.Points[0], u) < 1.0 || Manhattan(path.Points[path.Points.Count - 1], u) < 1.0)
                                isEnd = true;
                        }

                        if (isEnd)
                            ends++;
                    }

                    if (draft.NonLeafUnits == 0)
                        Check.Equal(name + ": every unit is a pipe end", units.Count, ends);

                    NetworkTopology topology = NetworkTopologyBuilder.Build(new TopologyInput
                    {
                        Paths = result.Paths,
                        PlannedRefnets = result.Refnets,
                        Root = result.Root,
                        Tolerance = 50
                    });
                    Check.True(name + ": topology ok", topology.Ok, topology.Error);
                    if (draft.NonLeafUnits == 0)
                        Check.Equal(name + ": topology ends = units", units.Count, topology.Ends.Count);
                }

                scene++;
            }
        }

        // ------------------------------------------------------------------ ports

        private static void PortTransform()
        {
            Vec2 p, o;
            RoutePorts.Resolve(V(1000, 2000), 0, 1, 1, 475, -300, "+X", out p, out o);
            Check.Near("plain x", 1475, p.X, 1e-9);
            Check.Near("plain y", 1700, p.Y, 1e-9);
            Check.Near("plain out x", 1, o.X);
            Check.Near("plain out y", 0, o.Y);

            RoutePorts.Resolve(V(1000, 2000), Math.PI / 2, 1, 1, 475, -300, "+X", out p, out o);
            Check.Near("rot 90 x", 1300, p.X, 1e-9);
            Check.Near("rot 90 y", 2475, p.Y, 1e-9);
            Check.Near("rot 90 out x", 0, o.X);
            Check.Near("rot 90 out y", 1, o.Y);

            RoutePorts.Resolve(V(1000, 2000), Math.PI, 1, 1, 475, -300, "+X", out p, out o);
            Check.Near("rot 180 x", 525, p.X, 1e-9);
            Check.Near("rot 180 y", 2300, p.Y, 1e-9);
            Check.Near("rot 180 out x", -1, o.X);

            // Mirrored in X: the port swaps to the other side and the pipe leaves the other way.
            RoutePorts.Resolve(V(1000, 2000), 0, -1, 1, 475, -300, "+X", out p, out o);
            Check.Near("mirror x", 525, p.X, 1e-9);
            Check.Near("mirror y", 1700, p.Y, 1e-9);
            Check.Near("mirror out x", -1, o.X);

            // Mirrored in Y keeps +X, flips the vertical offset.
            RoutePorts.Resolve(V(1000, 2000), 0, 1, -1, 475, -300, "+Y", out p, out o);
            Check.Near("mirror y: y", 2300, p.Y, 1e-9);
            Check.Near("mirror y: out", -1, o.Y);

            // Scale 2 and rotation 90 together: scale first, then rotate.
            RoutePorts.Resolve(V(0, 0), Math.PI / 2, 2, 2, 475, -300, "-Y", out p, out o);
            Check.Near("scaled rot x", 600, p.X, 1e-9);
            Check.Near("scaled rot y", 950, p.Y, 1e-9);
            Check.Near("scaled rot out x", 1, o.X);
            Check.Near("scaled rot out y", 0, o.Y);

            // Large coordinates and an arbitrary angle keep the offset length.
            RoutePorts.Resolve(V(4000000, 4100000), 0.3, 1, 1, 475, -300, "", out p, out o);
            Check.Near("length kept", Math.Sqrt(475.0 * 475 + 300.0 * 300), p.DistanceTo(V(4000000, 4100000)), 1e-6);
            Check.Near("no direction", 0, o.Length);
        }

        private static void PortRules()
        {
            List<PortRule> rules = RoutePorts.DefaultRules();
            Check.True("defaults match FCU-CAS-5.6 kW", RoutePorts.Find(rules, "FCU-CAS-5.6 kW") != null);
            Check.True("matching ignores case", RoutePorts.Find(rules, "fcu-cas-16 kw") != null);
            Check.True("IU-CAS matches", RoutePorts.Find(rules, "IU-CAS 14.0 kW") != null);
            Check.True("other blocks do not match", RoutePorts.Find(rules, "Water Cassette Unit_6.2 kW") == null);
            // plan F0: the new cassette blocks connect at the insertion point (middle of the -X edge), pipes leaving along -X
            foreach (string cassette in new[] { "FCU-CAS-5.6 kW", "IU-CAS 14.0 kW" })
            {
                PortRule d = RoutePorts.Find(rules, cassette);
                Check.True(cassette + ": both ports at the insertion point", d.RefrigX == 0 && d.RefrigY == 0 && d.DrainX == 0 && d.DrainY == 0);
                Check.Equal(cassette + ": refrigerant leaves along -X", "-X", d.RefrigDir);
                Check.Equal(cassette + ": drain leaves along -X", "-X", d.DrainDir);
            }

            // 12/12: the VRV ceiling-suspended FCU-CES-n kW connects at the insertion point (assumption), no leaving direction (back on the wall)
            PortRule ces = RoutePorts.Find(rules, "FCU-CES-14.1 kW");
            Check.True("FCU-CES has a default rule", ces != null && ces.Pattern == "FCU-CES");
            Check.True("FCU-CES: both ports at the insertion point", ces != null && ces.RefrigX == 0 && ces.RefrigY == 0 && ces.DrainX == 0 && ces.DrainY == 0);
            Check.True("FCU-CES: no leaving direction", ces != null && ces.RefrigDir == "" && ces.DrainDir == "");
            Check.True("FCU-CES default rule is valid", ces != null && PortRule.Parse(ces.Format()) != null);
            Check.True("the VRV wall unit still has no rule", RoutePorts.Find(rules, "FCU - WALL - 2.8 kW") == null);

            rules.Add(new PortRule { Pattern = "FCU-CAS-16", RefrigX = 1, RefrigY = 2, DrainX = 3, DrainY = 4 });
            Check.Equal("longest pattern wins", "FCU-CAS-16", RoutePorts.Find(rules, "FCU-CAS-16 kW").Pattern);

            PortRule r = rules[0];
            PortRule back = PortRule.Parse(r.Format());
            Check.True("rule round trip parses", back != null);
            Check.Equal("rule round trip pattern", r.Pattern, back.Pattern);
            Check.Near("rule round trip refrig y", r.RefrigY, back.RefrigY);
            Check.Equal("rule round trip drain dir", r.DrainDir, back.DrainDir);
            Check.True("bad rule: too few fields", PortRule.Parse("a|1|2") == null);
            Check.True("bad rule: not a number", PortRule.Parse("a|x|2|+X|3|4|+X") == null);
            Check.True("bad rule: direction", PortRule.Parse("a|1|2|up|3|4|+X") == null);
            Check.True("empty direction allowed", PortRule.Parse("a|1|2||3|4|") != null);
        }

        // A new run replaces the branch ending at a unit's earlier port and the whole earlier tree when all its units are
        // selected again, but keeps the pieces of an earlier run that still serve units outside the selection.
        private static void DraftReplacing()
        {
            DraftTag tag = new DraftTag { Kind = "refrig", Units = new List<string> { "2A1", "2B3" }, Ends = new List<string> { "2A1" } };
            List<string> strings = tag.ToStrings();
            Check.Equal("xdata strings", "refrig|units|2A1|2B3|ends|2A1", string.Join("|", strings));
            DraftTag back = DraftTag.Parse(strings);
            Check.Equal("round trip kind", "refrig", back.Kind);
            Check.Equal("round trip units", "2A1,2B3", string.Join(",", back.Units));
            Check.Equal("round trip ends", "2A1", string.Join(",", back.Ends));

            DraftTag old = DraftTag.Parse(new[] { "drain" });
            Check.Equal("older draft: kind", "drain", old.Kind);
            Check.True("older draft: no run units", old.Units == null);
            Check.Equal("older draft: no ends", 0, old.Ends.Count);
            Check.True("no kind: no tag", DraftTag.Parse(new string[0]) == null && DraftTag.Parse(new[] { "" }) == null);
            DraftTag noUnits = DraftTag.Parse(new[] { "power", "ends" });
            Check.True("run without the unit list", noUnits.Units == null && noUnits.Ends.Count == 0);

            // End units: the first and last vertices against the unit points (1 mm), duplicates once.
            List<Vec2> points = new List<Vec2> { V(3475, 3175), V(8975, 2475), V(3475, 3175) };
            List<string> handles = new List<string> { "2A1", "2B3", "2A1" };
            Check.Equal("leaf piece ends at the first unit", "2A1", string.Join(",",
                DraftReplace.EndUnits(new List<Vec2> { V(3475.5, 3175), V(3900, 3175), V(6300, 4700) }, points, handles, 1.0)));
            Check.Equal("piece between two units", "2A1,2B3", string.Join(",",
                DraftReplace.EndUnits(new List<Vec2> { V(3475, 3175), V(8975, 2475) }, points, handles, 1.0)));
            Check.Equal("trunk piece: no unit", "", string.Join(",",
                DraftReplace.EndUnits(new List<Vec2> { V(6700, 5300), V(6300, 4700) }, points, handles, 1.0)));
            Check.Equal("a middle vertex does not count", "", string.Join(",",
                DraftReplace.EndUnits(new List<Vec2> { V(0, 0), V(3475, 3175), V(10, 10) }, points, handles, 1.0)));

            HashSet<string> both = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "2A1", "2B3" };
            HashSet<string> first = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "2a1" };
            HashSet<string> none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DraftTag trunk = new DraftTag { Kind = "refrig", Units = new List<string> { "2A1", "2B3" } };
            DraftTag leafA = new DraftTag { Kind = "refrig", Units = new List<string> { "2A1", "2B3" }, Ends = new List<string> { "2A1" } };
            DraftTag leafB = new DraftTag { Kind = "refrig", Units = new List<string> { "2A1", "2B3" }, Ends = new List<string> { "2B3" } };

            Check.True("touching a unit point erases (older rule)", DraftReplace.ShouldErase(null, true, none));
            Check.True("older draft not touching stays", !DraftReplace.ShouldErase(old, false, both));
            Check.True("branch to the earlier port of a selected unit is erased", DraftReplace.ShouldErase(leafA, false, first));
            Check.True("branch of an unselected unit stays", !DraftReplace.ShouldErase(leafB, false, first));
            Check.True("trunk of a run with unselected units stays", !DraftReplace.ShouldErase(trunk, false, first));
            Check.True("trunk of a run whose units are all selected is erased", DraftReplace.ShouldErase(trunk, false, both));
            Check.True("nothing selected: only touching erases", !DraftReplace.ShouldErase(leafA, false, none));
            Check.True("empty run list never selects all", !DraftReplace.ShouldErase(
                new DraftTag { Kind = "refrig", Units = new List<string>() }, false, both));
        }

        // World -> block (the pick flow of the HVACROUTEDRAFT dialog) is the inverse of Resolve.
        private static void PortPick()
        {
            double[] rotations = { 0, 37 * Math.PI / 180, Math.PI / 2 };
            double[][] scales = { new[] { 1.0, 1.0 }, new[] { 2.0, 2.0 }, new[] { -1.0, 1.0 }, new[] { 1.0, -1.0 }, new[] { -2.0, 2.0 } };
            string[] dirs = { "+X", "-X", "+Y", "-Y" };
            Vec2 insertion = V(4000000, 4100000);
            foreach (double rot in rotations)
            {
                foreach (double[] sc in scales)
                {
                    string tag = string.Format(CultureInfo.InvariantCulture, "rot {0:0} scale {1},{2}", rot * 180 / Math.PI, sc[0], sc[1]);
                    Vec2 p, o;
                    RoutePorts.Resolve(insertion, rot, sc[0], sc[1], 475, -300, "", out p, out o);
                    Vec2 back = RoutePorts.ToBlock(insertion, rot, sc[0], sc[1], p);
                    Check.Near(tag + ": block x", 475, back.X, 1e-6);
                    Check.Near(tag + ": block y", -300, back.Y, 1e-6);

                    foreach (string dir in dirs)
                    {
                        RoutePorts.Resolve(insertion, rot, sc[0], sc[1], 475, -300, dir, out p, out o);
                        Check.Equal(tag + ": dir " + dir, dir, RoutePorts.ToBlockDirection(rot, sc[0], sc[1], o));
                        // The unsnapped picked vector (a point 800 mm away along the block axis) gives the same answer.
                        Vec2 axis = RoutePorts.DirectionVector(dir);
                        Vec2 far, unused;
                        RoutePorts.Resolve(insertion, rot, sc[0], sc[1], 475 + axis.X * 800 / Math.Abs(sc[0]),
                            -300 + axis.Y * 800 / Math.Abs(sc[1]), "", out far, out unused);
                        Check.Equal(tag + ": picked dir " + dir, dir,
                            RoutePorts.ToBlockDirection(rot, sc[0], sc[1], V(far.X - p.X, far.Y - p.Y)));
                    }

                    // A whole rule from picked world points resolves back to the same points.
                    Vec2 rp, ro, dp, dout;
                    RoutePorts.Resolve(insertion, rot, sc[0], sc[1], 475, -300, "+X", out rp, out ro);
                    RoutePorts.Resolve(insertion, rot, sc[0], sc[1], 475, -650, "-Y", out dp, out dout);
                    PortRule rule = RoutePorts.FromWorld(" FCU-CAS-5.6 kW ", insertion, rot, sc[0], sc[1], rp, ro, dp, dout);
                    Check.Equal(tag + ": rule pattern", "FCU-CAS-5.6 kW", rule.Pattern);
                    Check.Equal(tag + ": rule refrig dir", "+X", rule.RefrigDir);
                    Check.Equal(tag + ": rule drain dir", "-Y", rule.DrainDir);
                    string error;
                    Check.True(tag + ": rule valid", rule.IsValid(out error));
                    Vec2 rp2, ro2, dp2, do2;
                    RoutePorts.Resolve(insertion, rot, sc[0], sc[1], rule.RefrigX, rule.RefrigY, rule.RefrigDir, out rp2, out ro2);
                    RoutePorts.Resolve(insertion, rot, sc[0], sc[1], rule.DrainX, rule.DrainY, rule.DrainDir, out dp2, out do2);
                    Check.Near(tag + ": refrig back", 0, rp2.DistanceTo(rp), 1e-6);
                    Check.Near(tag + ": drain back", 0, dp2.DistanceTo(dp), 1e-6);
                    Check.Near(tag + ": refrig out back", 0, ro2.DistanceTo(ro), 1e-9);
                    Check.Near(tag + ": drain out back", 0, do2.DistanceTo(dout), 1e-9);
                }
            }

            // Mirrored X: a port picked on the -X side of the insertion is +X in the block.
            Vec2 m = RoutePorts.ToBlock(V(1000, 2000), 0, -1, 1, V(525, 1700));
            Check.Near("mirror x block x", 475, m.X, 1e-9);
            Check.Near("mirror x block y", -300, m.Y, 1e-9);
            Check.Equal("mirror x leaves world -X = block +X", "+X", RoutePorts.ToBlockDirection(0, -1, 1, V(-1, 0)));
            Check.Equal("mirror y leaves world -Y = block +Y", "+Y", RoutePorts.ToBlockDirection(0, 1, -1, V(0, -1)));

            // Snap of a diagonal vector, and no direction.
            Check.Equal("diagonal snaps to X", "+X", RoutePorts.ToBlockDirection(0, 1, 1, V(5, 3)));
            Check.Equal("diagonal snaps to -Y", "-Y", RoutePorts.ToBlockDirection(0, 1, 1, V(2, -7)));
            Check.Equal("rotated diagonal", "+Y", RoutePorts.ToBlockDirection(Math.PI / 2, 1, 1, V(-10, 1)));
            Check.Equal("zero vector is no direction", "", RoutePorts.ToBlockDirection(0.3, 1, 1, V(0, 0)));
            Check.Equal("direction name +X", "+X", RoutePorts.DirectionName(V(1, 0)));
            Check.Equal("direction name zero", "", RoutePorts.DirectionName(V(0, 0)));
            PortRule none = RoutePorts.FromWorld("X", V(0, 0), 0, 1, 1, V(10, 20), V(0, 0), V(30, 40), V(0, 0));
            Check.Equal("no refrig direction", "", none.RefrigDir);
            Check.Equal("no drain direction", "", none.DrainDir);
            string noneError;
            Check.True("rule without directions is valid", none.IsValid(out noneError));

            // Upsert: replace case-insensitively (in place), else append; the exact-name row beats FCU-CAS.
            List<PortRule> rules = RoutePorts.DefaultRules();
            int count = rules.Count;
            PortRule exact = new PortRule { Pattern = "FCU-CAS-5.6 kW", RefrigX = 1, RefrigY = 2, DrainX = 3, DrainY = 4 };
            Check.True("upsert appends a new pattern", !RoutePorts.Upsert(rules, exact));
            Check.Equal("upsert append count", count + 1, rules.Count);
            Check.Equal("upsert appended last", "FCU-CAS-5.6 kW", rules[rules.Count - 1].Pattern);
            Check.Equal("exact name beats FCU-CAS", "FCU-CAS-5.6 kW", RoutePorts.Find(rules, "FCU-CAS-5.6 kW").Pattern);
            Check.Equal("other sizes keep FCU-CAS", "FCU-CAS", RoutePorts.Find(rules, "FCU-CAS-7.1 kW").Pattern);

            PortRule again = new PortRule { Pattern = "fcu-cas-5.6 KW", RefrigX = 9, RefrigY = 8, DrainX = 7, DrainY = 6 };
            Check.True("upsert replaces ignoring case", RoutePorts.Upsert(rules, again));
            Check.Equal("upsert replace count", count + 1, rules.Count);
            Check.Near("upsert replaced in place", 9, rules[rules.Count - 1].RefrigX);
            Check.Near("exact row has the new values", 9, RoutePorts.Find(rules, "FCU-CAS-5.6 kW").RefrigX);

            PortRule family = new PortRule { Pattern = "fcu-cas", RefrigX = 5, RefrigY = 5, DrainX = 5, DrainY = 5 };
            Check.True("upsert replaces the family row", RoutePorts.Upsert(rules, family));
            Check.Equal("family row stays first", "fcu-cas", rules[0].Pattern);
            Check.Equal("family replace count", count + 1, rules.Count);

            rules.Add(new PortRule { Pattern = "FCU-CAS", RefrigX = 1 });
            RoutePorts.Upsert(rules, new PortRule { Pattern = "Fcu-Cas", RefrigX = 2 });
            Check.Equal("duplicate patterns collapse", count + 1, rules.Count);
            Check.Near("duplicate collapse keeps the new values", 2, rules[0].RefrigX);
        }

        private static void CorridorNames()
        {
            Check.True("hanh lang", RouteRoom.IsCorridor("Hành lang", ""));
            Check.True("HANH LANG capitals", RouteRoom.IsCorridor("HÀNH LANG T1", ""));
            Check.True("sanh", RouteRoom.IsCorridor("Sảnh thang máy", ""));
            Check.True("SANH capital", RouteRoom.IsCorridor("SẢNH", ""));
            Check.True("lobby", RouteRoom.IsCorridor("Main Lobby", ""));
            Check.True("corridor", RouteRoom.IsCorridor("corridor 2", ""));
            Check.True("hall", RouteRoom.IsCorridor("Hall", ""));
            Check.True("type lobby", RouteRoom.IsCorridor("P.101", "lobby"));
            Check.True("type lobby case", RouteRoom.IsCorridor("", "Lobby"));
            Check.False("office", RouteRoom.IsCorridor("Phòng họp", "office"));
            Check.False("wall is not hall", RouteRoom.IsCorridor("Marshall room", ""));
            Check.False("empty", RouteRoom.IsCorridor(null, null));
        }

        private static void CorridorSettings()
        {
            RouteDraftSettings s = new RouteDraftSettings();
            Check.Equal("default port mode", "port", s.PortMode);
            Check.Near("default cell", 200, s.CellSize);
            Check.Near("default room penalty", 5, s.RoomPenalty);
            Check.Near("default outside penalty", 3, s.OutsidePenalty);
            Check.Near("default boundary penalty", 2, s.BoundaryPenalty);
            Check.Near("default bend penalty", 2, s.BendPenalty);
            Check.True("default port rules", s.PortRules.Count >= 1 && s.PortRules[0].Pattern == "FCU-CAS");

            s.PortMode = "insertion";
            s.Mode = "corridor";
            s.CellSize = 150.5;
            s.RoomPenalty = 7;
            s.OutsidePenalty = 4;
            s.BoundaryPenalty = 3;
            s.BendPenalty = 1.5;
            s.PortRules = new List<PortRule>
            {
                new PortRule { Pattern = "FCU-CAS", RefrigX = 100.5, RefrigY = -20, RefrigDir = "-X", DrainX = 7, DrainY = 8, DrainDir = "" },
                new PortRule { Pattern = "Odd name", RefrigX = 1, RefrigY = 2, RefrigDir = "+Y", DrainX = 3, DrainY = 4, DrainDir = "-Y" }
            };
            RouteDraftSettings back = RouteDraftSettings.Deserialize(s.Serialize());
            Check.Equal("round trip port mode", "insertion", back.PortMode);
            Check.Near("round trip cell", 150.5, back.CellSize);
            Check.Near("round trip room penalty", 7, back.RoomPenalty);
            Check.Near("round trip outside penalty", 4, back.OutsidePenalty);
            Check.Near("round trip boundary penalty", 3, back.BoundaryPenalty);
            Check.Near("round trip bend penalty", 1.5, back.BendPenalty);
            Check.Equal("round trip rule count", 2, back.PortRules.Count);
            Check.Near("round trip rule x", 100.5, back.PortRules[0].RefrigX);
            Check.Equal("round trip rule dir", "-X", back.PortRules[0].RefrigDir);
            Check.Equal("round trip empty dir", "", back.PortRules[0].DrainDir);
            Check.Equal("round trip second pattern", "Odd name", back.PortRules[1].Pattern);

            s.PortRules = new List<PortRule>();
            RouteDraftSettings none = RouteDraftSettings.Deserialize(s.Serialize());
            Check.Equal("an empty rule list stays empty", 0, none.PortRules.Count);

            RouteDraftSettings old = RouteDraftSettings.Deserialize("mode=best\nrefrig=1\n");
            Check.Equal("an old file keeps its mode", "best", old.Mode);
            Check.True("an old file gets the default ports", old.PortRules.Count >= 1);

            RouteDraftSettings bad = RouteDraftSettings.Deserialize("cell=5\nroompenalty=0\nbendpenalty=-1\nportmode=x\nport=a|b\n");
            Check.Near("bad cell keeps default", 200, bad.CellSize);
            Check.Near("bad room penalty keeps default", 5, bad.RoomPenalty);
            Check.Near("bad bend keeps default", 2, bad.BendPenalty);
            Check.Equal("bad port mode keeps default", "port", bad.PortMode);

            string error;
            Check.True("valid defaults", new RouteDraftSettings().IsValid(out error));
            RouteDraftSettings badCell = new RouteDraftSettings { CellSize = 5 };
            Check.False("tiny cell invalid", badCell.IsValid(out error));
            RouteDraftSettings badRule = new RouteDraftSettings();
            badRule.PortRules.Add(new PortRule { Pattern = "" });
            Check.False("empty pattern invalid", badRule.IsValid(out error));
        }

        // ------------------------------------------------------------------ corridor mode

        private static RouteRoom Rect(double x0, double y0, double x1, double y1, bool corridor = false, string name = "")
        {
            return new RouteRoom
            {
                Name = name,
                Corridor = corridor,
                Ring = L(x0, y0, x1, y0, x1, y1, x0, y1)
            };
        }

        private static RouteDraftResult Corridor(Vec2 target, IList<Vec2> units, IList<Vec2> outs, IList<RouteRoom> rooms,
            string mode = "corridor", double stub = Stub, double cell = 200)
        {
            return RouteDraftCore.Build(target, units, new RouteDraftOptions
            {
                Mode = mode,
                MinStub = stub,
                Rooms = rooms,
                UnitOut = outs,
                CellSize = cell
            });
        }

        private static void Dump(string name, RouteDraftResult r)
        {
            if (Environment.GetEnvironmentVariable("ROUTE_DEBUG") != "1" || Check.Scope != "en-US")
                return;
            Console.WriteLine("   dump " + name + " mode " + r.ModeUsed + " total " + r.TotalLength);
            foreach (List<Vec2> line in r.Polylines)
                Console.WriteLine("     " + string.Join(" ", line.ConvertAll(v => v.ToString())));
        }

        private static bool InCorridor(IList<RouteRoom> rooms, Vec2 p)
        {
            foreach (RouteRoom r in rooms)
            {
                if (r.Corridor && r.Contains(p))
                    return true;
            }

            return false;
        }

        private static bool InAnyRoom(IList<RouteRoom> rooms, Vec2 p)
        {
            foreach (RouteRoom r in rooms)
            {
                if (r.Contains(p))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// A U-shaped corridor (left leg, bottom, right leg) around three rooms that open to the bottom
        /// part of it; one unit per room near the room's lower edge, pipes leaving downward.
        /// </summary>
        private static List<RouteRoom> UScene()
        {
            return new List<RouteRoom>
            {
                Rect(0, 0, 2000, 16000, true, "Hanh lang"),
                Rect(0, 0, 30000, 2000, true, "Hanh lang"),
                Rect(28000, 0, 30000, 16000, true, "Hanh lang"),
                Rect(2000, 2000, 10000, 16000, false, "P1"),
                Rect(10000, 2000, 20000, 16000, false, "P2"),
                Rect(20000, 2000, 28000, 16000, false, "P3")
            };
        }

        private static void CorridorUScene()
        {
            List<RouteRoom> rooms = UScene();
            Vec2 t = V(1000, 15000);
            List<Vec2> units = L(6000, 4500, 15000, 4500, 24000, 4500);
            List<Vec2> outs = L(0, -1, 0, -1, 0, -1);

            RouteDraftResult r = Corridor(t, units, outs, rooms);
            Dump("U", r);
            Invariants("U", t, units, r, 1e12);
            Check.Equal("U: mode", "corridor", r.ModeUsed);
            Check.True("U: root is a leaf", r.RootIsLeaf);
            Check.Equal("U: every unit is a pipe end", 0, r.NonLeafUnits);
            Check.Equal("U: no four-way junctions", 0, r.CrossJunctions);
            Check.Near("U: cell size", 200, r.CellSizeUsed);

            // Every piece that does not end at a unit runs inside the corridor; the pieces that end at a unit
            // start in the corridor and only they enter the rooms.
            foreach (List<Vec2> line in r.Polylines)
            {
                bool endsAtUnit = false;
                foreach (Vec2 u in units)
                {
                    if (Manhattan(line[0], u) < 1e-6 || Manhattan(line[line.Count - 1], u) < 1e-6)
                        endsAtUnit = true;
                }

                if (!endsAtUnit)
                {
                    for (int i = 0; i + 1 < line.Count; i++)
                    {
                        for (int k = 0; k <= 10; k++)
                        {
                            Vec2 q = line[i] + (line[i + 1] - line[i]) * (k / 10.0);
                            Check.True("U: trunk sample in the corridor " + q, InCorridor(rooms, q));
                        }
                    }
                }
                else
                {
                    bool startsInCorridor = InCorridor(rooms, line[0]) || InCorridor(rooms, line[line.Count - 1]);
                    Check.True("U: unit branch starts in the corridor", startsInCorridor);
                    double inRooms = 0;
                    for (int i = 0; i + 1 < line.Count; i++)
                    {
                        int steps = 40;
                        for (int k = 0; k < steps; k++)
                        {
                            Vec2 q = line[i] + (line[i + 1] - line[i]) * ((k + 0.5) / steps);
                            if (InAnyRoom(rooms, q) && !InCorridor(rooms, q))
                                inRooms += line[i].DistanceTo(line[i + 1]) / steps;
                        }
                    }

                    Check.True("U: the branch into a room is short (" + inRooms.ToString("0") + ")", inRooms <= 4500);
                }
            }

            // Cheaper than the wall-blind modes under the same cost model, and the trunk is not a straight cut.
            RouteDraftResult straight = Corridor(t, units, outs, rooms, "best");
            RouteDraftResult mst = Corridor(t, units, outs, rooms, "mst");
            Check.True("U: wall-blind result has a cost", straight.RouteCost > 0);
            Check.True("U: corridor cost " + r.RouteCost.ToString("0") + " < best " + straight.RouteCost.ToString("0"),
                r.RouteCost < straight.RouteCost);
            Check.True("U: corridor cost < mst", r.RouteCost < mst.RouteCost);
            Check.True("U: the corridor tree is longer than the shortcut", r.TotalLength > straight.TotalLength);

            // The same scene mirrored left-right gives the mirrored cost (the algorithm has no side bias).
            List<RouteRoom> flipped = new List<RouteRoom>();
            foreach (RouteRoom room in rooms)
            {
                RouteRoom f = new RouteRoom { Name = room.Name, Corridor = room.Corridor };
                foreach (Vec2 v in room.Ring)
                    f.Ring.Add(V(30000 - v.X, v.Y));
                flipped.Add(f);
            }

            List<Vec2> fu = new List<Vec2>();
            foreach (Vec2 u in units)
                fu.Add(V(30000 - u.X, u.Y));
            RouteDraftResult m = Corridor(V(30000 - t.X, t.Y), fu, outs, flipped);
            Dump("U mirrored", m);
            Invariants("U mirrored", V(30000 - t.X, t.Y), fu, m, 1e12);
            Check.True("U mirrored: about the same length (" + r.TotalLength.ToString("0") + " / " + m.TotalLength.ToString("0") + ")",
                Math.Abs(r.TotalLength - m.TotalLength) <= 0.05 * r.TotalLength);
            Check.Near("U mirrored: about the same cost", r.RouteCost, m.RouteCost, 0.05 * r.RouteCost);
        }

        private static void CorridorFallback()
        {
            Vec2 t = V(0, 0);
            List<Vec2> units = L(4000, 3000, 8000, -2000);
            RouteDraftResult none = RouteDraftCore.Build(t, units, new RouteDraftOptions { Mode = "corridor", MinStub = Stub });
            Check.True("no rooms: a classic mode is used", none.ModeUsed != "corridor" && none.ModeUsed != "");
            Invariants("fallback", t, units, none);

            RouteDraftResult empty = RouteDraftCore.Build(t, units, new RouteDraftOptions
            {
                Mode = "corridor",
                MinStub = Stub,
                Rooms = new List<RouteRoom>()
            });
            Check.True("empty rooms: a classic mode is used", empty.ModeUsed != "corridor");
            Check.Near("no rooms: no cost", 0, none.RouteCost);

            // A forced classic mode ignores the rooms.
            RouteDraftResult mst = Corridor(t, units, null, UScene(), "mst");
            Check.Equal("forced mst", "mst", mst.ModeUsed);
        }

        private static void CorridorRandom()
        {
            Random random = new Random(9071);
            for (int trial = 0; trial < 60; trial++)
            {
                // A 4 x 2 block of rooms 6 m wide with a corridor row between them, random units inside.
                List<RouteRoom> rooms = new List<RouteRoom>();
                rooms.Add(Rect(0, 6000, 24000, 8000, true, "Corridor"));
                for (int c = 0; c < 4; c++)
                {
                    rooms.Add(Rect(c * 6000, 0, c * 6000 + 6000, 6000, false, "Room " + c));
                    rooms.Add(Rect(c * 6000, 8000, c * 6000 + 6000, 14000, false, "Room " + (c + 4)));
                }

                int n = 1 + random.Next(14);
                List<Vec2> units = new List<Vec2>();
                List<Vec2> outs = new List<Vec2>();
                for (int i = 0; i < n; i++)
                {
                    double x = random.Next(0, 96) * 250 + 125;
                    double y = random.Next(0, 56) * 250 + (random.Next(2) == 0 ? 0 : 8000) + 125;
                    units.Add(V(x, y));
                    int axis = random.Next(5);
                    outs.Add(axis == 0 ? V(1, 0) : axis == 1 ? V(-1, 0) : axis == 2 ? V(0, 1) : axis == 3 ? V(0, -1) : V(0, 0));
                }

                Vec2 t = V(random.Next(0, 96) * 250, random.Next(0, 56) * 250);
                double stub = random.Next(4) == 0 ? 0 : 1500;
                RouteDraftResult r = Corridor(t, units, outs, rooms, "corridor", stub, random.Next(2) == 0 ? 200 : 250);
                Invariants("corridor random " + trial, t, units, r, 1e12);
                Check.Equal("corridor random " + trial + ": mode", "corridor", r.ModeUsed);
                Check.Equal("corridor random " + trial + ": four-way junctions", 0, r.CrossJunctions);
            }
        }

        private static void CorridorStubAndPorts()
        {
            List<RouteRoom> rooms = UScene();
            Vec2 t = V(1000, 15000);
            List<Vec2> units = L(6000, 4500, 15000, 4500);
            List<Vec2> outs = L(0, -1, 0, -1);
            RouteDraftResult r = Corridor(t, units, outs, rooms);

            // The target is a leaf and the first piece is straight for at least the stub.
            List<Vec2> rootLine = null;
            foreach (List<Vec2> line in r.Polylines)
            {
                if (Manhattan(line[0], t) < 1e-6 || Manhattan(line[line.Count - 1], t) < 1e-6)
                    rootLine = line;
            }

            Dump("stub", r);
            Check.True("stub: a polyline starts at the target", rootLine != null);
            if (rootLine != null)
            {
                Vec2 a = Manhattan(rootLine[0], t) < 1e-6 ? rootLine[0] : rootLine[rootLine.Count - 1];
                Vec2 b = Manhattan(rootLine[0], t) < 1e-6 ? rootLine[1] : rootLine[rootLine.Count - 2];
                Check.True("stub: first leg at least the stub", a.DistanceTo(b) >= Stub - 1e-6, a.DistanceTo(b).ToString("0.###"));
            }

            // Each unit leaves its port straight along its direction for the lead (400 mm).
            foreach (Vec2 u in units)
            {
                foreach (List<Vec2> line in r.Polylines)
                {
                    int end = Manhattan(line[0], u) < 1e-6 ? 0 : Manhattan(line[line.Count - 1], u) < 1e-6 ? line.Count - 1 : -1;
                    if (end < 0)
                        continue;
                    Vec2 next = line[end == 0 ? 1 : line.Count - 2];
                    Check.Near("port lead x", u.X, next.X, 1e-6);
                    Check.True("port lead goes downward", next.Y <= u.Y - 400 + 1e-6, next.ToString());
                }
            }

            // A unit with no direction still ends at its exact point.
            RouteDraftResult plain = Corridor(t, units, null, rooms);
            Invariants("ports without directions", t, units, plain, 1e12);
            Check.Equal("ports without directions: leaves", 0, plain.NonLeafUnits);

            // Two units whose anchors share a grid cell, and a unit on the target.
            List<Vec2> close = L(6000, 4500, 6050, 4520, 1000, 15000);
            RouteDraftResult c = Corridor(t, close, L(0, -1, 0, -1, 0, 0), rooms);
            Invariants("close units", t, close, c, 1e12);
            Check.Equal("close units: no non-leaf", 0, c.NonLeafUnits);
        }

        private static void CorridorCoarsens()
        {
            List<RouteRoom> rooms = new List<RouteRoom> { Rect(0, 0, 400000, 150000, true, "Hall") };
            Vec2 t = V(0, 0);
            List<Vec2> units = L(390000, 140000, 200000, 70000, 10000, 100000);
            Stopwatch watch = Stopwatch.StartNew();
            RouteDraftResult r = Corridor(t, units, null, rooms);
            watch.Stop();
            Invariants("coarse", t, units, r, 1e12);
            Check.True("coarse: the cell grew (" + r.CellSizeUsed.ToString("0") + ")", r.CellSizeUsed > 200);
            Check.True("coarse: grid within the cap", (400000 / r.CellSizeUsed + 30) * (150000 / r.CellSizeUsed + 30) <= 120000 * 1.5);
            Check.True("coarse: fast (" + watch.ElapsedMilliseconds + " ms)", watch.ElapsedMilliseconds < 3000);
        }

        // 40 x 15 m floor: a corridor along the middle, ten rooms on each side, 30 units.
        private static void PerfScene(out List<RouteRoom> rooms, out List<Vec2> units, out List<Vec2> outs, out Vec2 target)
        {
            rooms = new List<RouteRoom>();
            rooms.Add(Rect(0, 6500, 40000, 8500, true, "Hanh lang"));
            units = new List<Vec2>();
            outs = new List<Vec2>();
            Random random = new Random(5);
            for (int c = 0; c < 10; c++)
            {
                rooms.Add(Rect(c * 4000, 0, c * 4000 + 4000, 6500, false, "Phong " + c));
                rooms.Add(Rect(c * 4000, 8500, c * 4000 + 4000, 15000, false, "Phong " + (c + 10)));
                for (int k = 0; k < 3; k++)
                {
                    if (units.Count >= 30)
                        break;
                    bool top = (c + k) % 2 == 0;
                    double x = c * 4000 + 800 + random.Next(0, 5) * 450;
                    double y = top ? 11000 + random.Next(0, 8) * 250 : 2500 + random.Next(0, 8) * 250;
                    units.Add(V(x, y));
                    outs.Add(V(0, top ? -1 : 1));
                }
            }

            target = V(500, 7500);
        }

        private static void CorridorPerformance()
        {
            List<RouteRoom> rooms;
            List<Vec2> units, outs;
            Vec2 t;
            PerfScene(out rooms, out units, out outs, out t);
            Check.Equal("perf: 30 units", 30, units.Count);

            Stopwatch cold = Stopwatch.StartNew();
            RouteDraftResult r = Corridor(t, units, outs, rooms);
            cold.Stop();
            Stopwatch warm = Stopwatch.StartNew();
            RouteDraftResult again = Corridor(t, units, outs, rooms);
            warm.Stop();
            Console.WriteLine("   perf: 30 units, 40 x 15 m, 200 mm cells: first run {0} ms, second run {1} ms, "
                + "{2} polylines, {3:0.0} m of pipe, cost {4:0}", cold.ElapsedMilliseconds, warm.ElapsedMilliseconds,
                r.Polylines.Count, r.TotalLength / 1000, r.RouteCost);
            Check.True("perf: first run under 2 s (" + cold.ElapsedMilliseconds + " ms)", cold.ElapsedMilliseconds < 2000);
            Check.True("perf: second run under 2 s (" + warm.ElapsedMilliseconds + " ms)", warm.ElapsedMilliseconds < 2000);
            Dump("perf", r);
            Invariants("perf", t, units, r, 1e12);
            Check.Equal("perf: mode", "corridor", r.ModeUsed);
            Check.Equal("perf: no non-leaf units", 0, r.NonLeafUnits);
            Check.Equal("perf: deterministic", r.TotalLength.ToString("R", CultureInfo.InvariantCulture),
                again.TotalLength.ToString("R", CultureInfo.InvariantCulture));

            Console.WriteLine("   perf: share of the pipe inside corridors: default costs {0:0}%", 100 * CorridorShare(rooms, r));
            RouteDraftResult sticky = RouteDraftCore.Build(t, units, new RouteDraftOptions
            {
                Mode = "corridor", MinStub = Stub, Rooms = rooms, UnitOut = outs, BoundaryPenalty = 12, RoomPenalty = 8
            });
            Console.WriteLine("   perf: share of the pipe inside corridors: room penalty 8, boundary penalty 12: {0:0}%",
                100 * CorridorShare(rooms, sticky));
            Check.True("perf: dearer rooms keep more pipe in the corridor", CorridorShare(rooms, sticky) >= CorridorShare(rooms, r) - 1e-9);

            RouteDraftResult straight = Corridor(t, units, outs, rooms, "best");
            Check.True("perf: corridor cost " + r.RouteCost.ToString("0") + " < wall-blind " + straight.RouteCost.ToString("0"),
                r.RouteCost < straight.RouteCost);
        }

        private static double CorridorShare(IList<RouteRoom> rooms, RouteDraftResult r)
        {
            double inside = 0, total = 0;
            foreach (List<Vec2> line in r.Polylines)
            {
                for (int i = 0; i + 1 < line.Count; i++)
                {
                    double length = line[i].DistanceTo(line[i + 1]);
                    int steps = Math.Max(1, (int)Math.Ceiling(length / 100));
                    for (int k = 0; k < steps; k++)
                    {
                        Vec2 q = line[i] + (line[i + 1] - line[i]) * ((k + 0.5) / steps);
                        total += length / steps;
                        if (InCorridor(rooms, q))
                            inside += length / steps;
                    }
                }
            }

            return total <= 0 ? 0 : inside / total;
        }

        private static void CorridorCleaner()
        {
            List<RouteRoom> rooms;
            List<Vec2> units, outs;
            Vec2 t;
            PerfScene(out rooms, out units, out outs, out t);
            List<Vec2> few = units.GetRange(0, 6);
            List<Vec2> fewOut = outs.GetRange(0, 6);

            List<RouteRoom> u = UScene();
            Vec2 ut = V(1000, 15000);
            List<Vec2> uu = L(6000, 4500, 15000, 4500, 24000, 4500);
            List<Vec2> uo = L(0, -1, 0, -1, 0, -1);

            object[][] scenes = { new object[] { t, few, fewOut, rooms }, new object[] { ut, uu, uo, u }, new object[] { t, units, outs, rooms } };
            int scene = 0;
            foreach (object[] sc in scenes)
            {
                Vec2 target = (Vec2)sc[0];
                List<Vec2> us = (List<Vec2>)sc[1];
                RouteDraftResult draft = Corridor(target, us, (List<Vec2>)sc[2], (List<RouteRoom>)sc[3]);
                string name = "corridor cleaner " + scene++;
                RefrigResult result = Clean(target, draft);
                Dump(name + " draft", draft);
                if (Environment.GetEnvironmentVariable("ROUTE_DEBUG") == "1" && Check.Scope == "en-US")
                    foreach (RefrigPath path in result.Paths)
                        Console.WriteLine("     path " + string.Join(" ", path.Points.ConvertAll(v => v.ToString())));
                Check.True(name + ": cleaner ok", result.Ok, result.Error);
                Check.True(name + ": root found", result.HasRoot);
                Check.Near(name + ": root at the target", 0, Manhattan(result.Root, target), 1.0);
                Check.Equal(name + ": one network", 1, result.Components);
                foreach (string report in result.Reports)
                    Check.False(name + ": no degree-4 junction", report.Contains("Degree-4"), report);

                int ends = 0;
                foreach (Vec2 p in us)
                {
                    foreach (RefrigPath path in result.Paths)
                    {
                        if (Manhattan(path.Points[0], p) < 1.0 || Manhattan(path.Points[path.Points.Count - 1], p) < 1.0)
                        {
                            ends++;
                            break;
                        }
                    }
                }

                Check.Equal(name + ": every unit is a pipe end", us.Count, ends);
                NetworkTopology topology = NetworkTopologyBuilder.Build(new TopologyInput
                {
                    Paths = result.Paths,
                    PlannedRefnets = result.Refnets,
                    Root = result.Root,
                    Tolerance = 50
                });
                Check.True(name + ": topology ok", topology.Ok, topology.Error);
                Check.Equal(name + ": topology ends = units", us.Count, topology.Ends.Count);
            }
        }

        // ------------------------------------------------------------------ leaving a port in its direction

        // A body 1000 deep behind the port, 900 to the left and 500 to the right of the direction.
        private static RouteBox BodyBehind(Vec2 p, Vec2 d)
        {
            Vec2 a = p + d.Left * 900, b = p - d * 1000 - d.Left * 500;
            return new RouteBox(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }

        private static List<RouteBox> Bodies(IList<Vec2> units, IList<Vec2> outs)
        {
            List<RouteBox> boxes = new List<RouteBox>();
            for (int i = 0; i < units.Count; i++)
                boxes.Add(BodyBehind(units[i], outs[i]));
            return boxes;
        }

        private static RouteDraftResult Directed(Vec2 t, IList<Vec2> units, IList<Vec2> outs, IList<RouteBox> bodies, string mode, double lead = 500)
        {
            return RouteDraftCore.Build(t, units, new RouteDraftOptions
            {
                Mode = mode,
                MinStub = Stub,
                UnitOut = outs,
                UnitBodies = bodies,
                PortLead = lead,
                Rooms = mode == "corridor" ? new List<RouteRoom> { Rect(-60000, -60000, 60000, 60000, true, "Hanh lang") } : null
            });
        }

        // The straight pipe out of a unit, measured on the drawn polylines: -1 when it does not leave along d.
        private static double Lead(RouteDraftResult r, Vec2 u, Vec2 d)
        {
            foreach (List<Vec2> line in r.Polylines)
            {
                int last = line.Count - 1;
                Vec2 next = Manhattan(line[0], u) < 1e-6 ? line[1] : Manhattan(line[last], u) < 1e-6 ? line[last - 1] : u;
                if (Manhattan(next, u) < 1e-6)
                    continue;
                return (next - u).Normalized().Dot(d) > 0.999 ? next.DistanceTo(u) : -1;
            }

            return -1;
        }

        private static int ThroughBodies(RouteDraftResult r, IEnumerable<RouteBox> bodies)
        {
            int count = 0;
            foreach (RouteBox box in bodies)
            {
                bool hit = false;
                foreach (List<Vec2> line in r.Polylines)
                {
                    for (int i = 0; i + 1 < line.Count; i++)
                        hit = hit || box.Crosses(line[i], line[i + 1]);
                }

                if (hit)
                    count++;
            }

            return count;
        }

        private static readonly string[] AllModes = { "corridor", "best", "trunk", "mst" };

        // HVACDRAIN plans the draft: one tree whose units are the ports.
        private static void DrainAccepts(string name, Vec2 t, IList<Vec2> units, RouteDraftResult draft)
        {
            DrainPlan plan = DrainPlanner.Run(Curves(draft), new DrainSettings(), 0, t, 100);
            Check.True(name + ": HVACDRAIN accepts the draft", plan.Ok, plan.Error);
            if (plan.Ok)
                Check.Equal(name + ": HVACDRAIN finds every unit", units.Count, plan.Tree.Units.Count);
        }

        private static void PortDirectionSingle()
        {
            // The target in front of, beside and behind the port, on the port's own line and off it; every direction.
            List<Vec2> targets = L(8000, 0, 8000, 3000, 0, 8000, 0, -8000, 3000, -6000, -8000, 0, -8000, 250, -8000, 4000, -6000, -137.5);
            foreach (string mode in AllModes)
            {
                foreach (Vec2 d in L(1, 0, 0, 1, -1, 0, 0, -1))
                {
                    foreach (Vec2 local in targets)
                    {
                        Vec2 u = V(12345.25, 6789.5);
                        Vec2 t = u + d * local.X + d.Left * local.Y;
                        string name = "direction " + mode + " " + d + " target " + local;
                        List<Vec2> units = new List<Vec2> { u }, outs = new List<Vec2> { d };
                        List<RouteBox> bodies = Bodies(units, outs);
                        RouteDraftResult r = Directed(t, units, outs, bodies, mode);
                        Invariants(name, t, units, r, 20000);
                        Check.True(name + ": leaves along the direction for 500 mm", Lead(r, u, d) >= 500 - 1e-6, Lead(r, u, d).ToString("0.###"));
                        Check.Equal(name + ": not through its own body", 0, ThroughBodies(r, bodies));
                        Check.Equal(name + ": no warnings", 0, r.Warnings.Count);
                        Check.True(name + ": no needless detour", r.TotalLength <= Manhattan(u, t) + 8500, r.TotalLength.ToString("0"));

                        // The refrigerant cleaner keeps the straight pipe.
                        RefrigResult clean = Clean(t, r);
                        Check.True(name + ": cleaner ok", clean.Ok, clean.Error);
                        bool kept = false;
                        foreach (RefrigPath path in clean.Paths)
                        {
                            int last = path.Points.Count - 1;
                            Vec2 next = Manhattan(path.Points[0], u) < 1 ? path.Points[1] : Manhattan(path.Points[last], u) < 1 ? path.Points[last - 1] : u;
                            kept = kept || (next - u).Dot(d) >= 400;
                        }

                        Check.True(name + ": cleaned pipe leaves along the direction", kept);
                        DrainAccepts(name, t, units, r);
                    }
                }
            }
        }

        private static void PortDirectionRows()
        {
            // Cassette rows facing each other, rows back to back, and all pointing away from the target.
            foreach (string mode in AllModes)
            {
                for (int scene = 0; scene < 4; scene++)
                {
                    List<Vec2> units = new List<Vec2>(), outs = new List<Vec2>();
                    for (int k = 0; k < 4; k++)
                    {
                        units.Add(V(4000 + k * 4000, 3000));
                        outs.Add(scene == 0 ? V(0, -1) : scene == 1 ? V(0, 1) : V(1, 0));
                        units.Add(V(4000 + k * 4000, scene == 3 ? -2600 : -3000));
                        outs.Add(scene == 0 ? V(0, 1) : scene == 1 ? V(0, -1) : V(1, 0));
                    }

                    Vec2 t = V(-3000, 0);
                    string name = "rows " + mode + " " + scene;
                    List<RouteBox> bodies = Bodies(units, outs);
                    RouteDraftResult r = Directed(t, units, outs, bodies, mode);
                    Dump(name, r);
                    Invariants(name, t, units, r, 1e12);
                    for (int i = 0; i < units.Count; i++)
                        Check.True(name + ": unit " + i + " leaves along its direction", Lead(r, units[i], outs[i]) >= 500 - 1e-6, Lead(r, units[i], outs[i]).ToString("0.###"));
                    Check.Equal(name + ": no pipe through a body", 0, ThroughBodies(r, bodies));
                    Check.Equal(name + ": no four-way junction", 0, r.CrossJunctions);
                    Check.Equal(name + ": every unit is a pipe end", 0, r.NonLeafUnits);
                    RefrigResult clean = Clean(t, r);
                    Check.True(name + ": cleaner ok", clean.Ok, clean.Error);
                    DrainAccepts(name, t, units, r);
                }
            }
        }

        private static void PortDirectionRandom()
        {
            Random random = new Random(20261210);
            Dictionary<string, int> wrong = new Dictionary<string, int>(), shortLeads = new Dictionary<string, int>(), through = new Dictionary<string, int>();
            int total = 0;
            for (int trial = 0; trial < 60; trial++)
            {
                List<Vec2> units = new List<Vec2>(), outs = new List<Vec2>();
                int n = 1 + random.Next(12);
                HashSet<int> used = new HashSet<int>();
                while (units.Count < n)
                {
                    int place = random.Next(20);
                    if (!used.Add(place))
                        continue;
                    units.Add(V(place % 5 * 4500 + random.Next(0, 400), place / 5 * 4500 + random.Next(0, 400)));
                    outs.Add(L(1, 0, 0, 1, -1, 0, 0, -1)[random.Next(4)]);
                }

                total += n;
                Vec2 t = V(-5000, random.Next(0, 13) * 1000);
                List<RouteBox> bodies = Bodies(units, outs);
                foreach (string mode in AllModes)
                {
                    string name = "direction random " + trial + " " + mode;
                    RouteDraftResult r = Directed(t, units, outs, bodies, mode);
                    Invariants(name, t, units, r, 1e12);
                    int w = 0, s = 0;
                    for (int i = 0; i < n; i++)
                    {
                        double lead = Lead(r, units[i], outs[i]);
                        if (lead < 0)
                            w++;
                        else if (lead < 500 - 1e-6)
                            s++;
                    }

                    Check.True(name + ": wrong directions are reported", w <= r.WrongPorts.Count, w + " / " + r.WrongPorts.Count);
                    Check.Equal(name + ": short leads are reported", s, r.ShortPorts.Count);
                    Check.Equal(name + ": bodies run through are reported", ThroughBodies(r, bodies), r.BodiesCrossed);
                    Bump(wrong, mode, w);
                    Bump(shortLeads, mode, s);
                    Bump(through, mode, r.BodiesCrossed);
                }
            }

            foreach (string mode in AllModes)
            {
                if (Check.Scope == "en-US")
                    Console.WriteLine("   directions " + mode + ": " + total + " units, " + wrong[mode] + " wrong, " + shortLeads[mode] + " short, "
                        + through[mode] + " bodies run through");
                Check.Equal("direction random " + mode + ": no wrong direction", 0, wrong[mode]);
                Check.True("direction random " + mode + ": short leads are rare", shortLeads[mode] <= total * 0.03, shortLeads[mode].ToString());
                Check.True("direction random " + mode + ": pipes through bodies are rare", through[mode] <= total * 0.03, through[mode].ToString());
            }
        }

        private static void Bump(Dictionary<string, int> count, string key, int by)
        {
            int n;
            count.TryGetValue(key, out n);
            count[key] = n + by;
        }

        private static void PortDirectionSpecial()
        {
            // Two units facing each other 600 mm apart: no room for 500 + 500, the direction stays and a warning says so.
            List<Vec2> units = L(5000, 0, 5600, 0), outs = L(1, 0, -1, 0);
            foreach (string mode in AllModes)
            {
                RouteDraftResult r = Directed(V(5300, 6000), units, outs, Bodies(units, outs), mode);
                Invariants("close " + mode, V(5300, 6000), units, r, 1e12);
                Check.True("close " + mode + ": both keep the direction", Lead(r, units[0], outs[0]) > 0 && Lead(r, units[1], outs[1]) > 0);
                Check.True("close " + mode + ": short leads reported", r.ShortPorts.Count >= 1);
                Check.True("close " + mode + ": a warning", r.Warnings.Exists(w => w.Contains("straight pipe")));
            }

            // Rotated and mirrored blocks with a picked rule (port beside the middle of the -X edge).
            PortRule rule = new PortRule { Pattern = "FCU-16 kW", RefrigX = -775, RefrigY = 189.053, RefrigDir = "-X", DrainX = -775, DrainY = 149.403, DrainDir = "-X" };
            foreach (double turn in new[] { 0, Math.PI / 2, Math.PI, -Math.PI / 2 })
            {
                foreach (double mirror in new[] { 1.0, -1.0 })
                {
                    Vec2 p, d;
                    RoutePorts.Resolve(V(4012345.5, 4098765.25), turn, mirror, 1, rule.RefrigX, rule.RefrigY, rule.RefrigDir, out p, out d);
                    foreach (string mode in AllModes)
                    {
                        Vec2 t = V(p.X, p.Y) - d * 9000 + d.Left * 700;
                        List<Vec2> one = new List<Vec2> { p }, way = new List<Vec2> { d };
                        RouteDraftOptions o = new RouteDraftOptions
                        {
                            Mode = mode, UnitOut = way, UnitBodies = Bodies(one, way),
                            Rooms = new List<RouteRoom> { Rect(3990000, 4080000, 4030000, 4120000) }
                        };
                        RouteDraftResult r = RouteDraftCore.Build(t, one, o);
                        Check.True("turned block " + turn.ToString("0.00") + " " + mirror + " " + mode, Lead(r, p, d) >= 500 - 1e-6, Lead(r, p, d).ToString("0.###"));
                        Check.Equal("turned block: not through the body", 0, ThroughBodies(r, o.UnitBodies));
                    }
                }
            }

            // No direction, or a lead of 0: the trees of before.
            List<Vec2> plain = L(4000, 3000, 8000, -2000, 12000, 2500), none = L(0, 0, 0, 0, 0, 0), right = L(1, 0, 1, 0, 1, 0);
            foreach (string mode in new[] { "best", "trunk", "mst" })
            {
                double length = Draft(V(0, 0), plain, mode).TotalLength;
                Check.Near("no directions " + mode, length, Directed(V(0, 0), plain, none, Bodies(plain, right), mode).TotalLength, 1e-9);
                Check.Near("lead 0 " + mode, length, Directed(V(0, 0), plain, right, Bodies(plain, right), mode, 0).TotalLength, 1e-9);
            }

            // Without bodies (unknown outline) the direction still holds.
            foreach (string mode in AllModes)
                Check.True("no body " + mode, Lead(Directed(V(-9000, 0), L(0, 0), L(1, 0), null, mode), V(0, 0), V(1, 0)) >= 500 - 1e-6);

            // Large selections stay usable (the trees of every mode with every port directed).
            foreach (int count in new[] { 40, 150 })
            {
                List<Vec2> many = new List<Vec2>(), ways = new List<Vec2>();
                for (int i = 0; i < count; i++)
                {
                    many.Add(V(i % 15 * 4000 + i * 7, i / 15 * 4000 + i * 3));
                    ways.Add(L(1, 0, 0, 1, -1, 0, 0, -1)[i * 7 % 4]);
                }

                foreach (string mode in AllModes)
                {
                    Stopwatch watch = Stopwatch.StartNew();
                    RouteDraftResult r = Directed(V(-5000, -5000), many, ways, Bodies(many, ways), mode);
                    if (Check.Scope == "en-US")
                        Console.WriteLine("   directions perf: " + count + " units " + mode + " " + watch.ElapsedMilliseconds + " ms, "
                            + r.WrongPorts.Count + " wrong, " + r.ShortPorts.Count + " short, " + r.BodiesCrossed + " bodies, "
                            + r.CrossJunctions + " crosses, " + r.NonLeafUnits + " non-leaf");
                    Check.Equal("many units " + count + " " + mode + ": no wrong direction", 0, r.WrongPorts.Count);
                    Check.True("many units " + count + " " + mode + ": fast enough", watch.ElapsedMilliseconds < 15000, watch.ElapsedMilliseconds + " ms");
                }
            }

            // The setting.
            Check.Near("default lead", 500, new RouteDraftSettings().PortLead);
            Check.Near("lead round trip", 650, RouteDraftSettings.Deserialize(new RouteDraftSettings { PortLead = 650 }.Serialize()).PortLead);
            Check.Near("an old file gets 500", 500, RouteDraftSettings.Deserialize("mode=corridor\nminstub=1500\n").PortLead);
            Check.Near("a bad lead keeps the default", 500, RouteDraftSettings.Deserialize("portlead=-3\n").PortLead);
            Check.Near("the options take the lead", 650, RouteDraftOptions.From(new RouteDraftSettings { PortLead = 650 }).PortLead);
            string error;
            Check.False("negative lead invalid", new RouteDraftSettings { PortLead = -1 }.IsValid(out error));
        }

        // ------------------------------------------------------------------ the line mode: a trunk the user picks or draws

        private static List<Vec2> Trunk(params double[] xy)
        {
            double moved;
            string error;
            List<Vec2> trunk = RouteTrunk.Prepare(L(xy), out moved, out error);
            Check.True("trunk is usable", trunk != null, error);
            return trunk;
        }

        private static RouteDraftResult Along(IList<Vec2> trunk, IList<Vec2> units, IList<Vec2> outs, IList<RouteBox> bodies, bool power = false)
        {
            return RouteDraftCore.Build(trunk[0], units, new RouteDraftOptions
            {
                Mode = "line", Trunk = trunk, MinStub = Stub, UnitOut = outs, UnitBodies = bodies, AllowUnitCross = power, RefnetJoints = !power
            });
        }

        private static void TrunkRefused(string name, string reason, params double[] xy)
        {
            double moved;
            string error;
            Check.True(name + " refused", RouteTrunk.Prepare(L(xy), out moved, out error) == null);
            Check.Contains(name + " reason", error ?? "", reason);
        }

        private static void TrunkPrepare()
        {
            double moved;
            string error;
            List<Vec2> straight = RouteTrunk.Prepare(L(0, 0, 5000, 0, 9000, 0), out moved, out error);
            Check.Equal("collinear vertices merged", 2, straight.Count);
            Check.Near("nothing moved", 0, moved, 0);

            // Up to 10 degrees off: straightened, the target stays.
            List<Vec2> off = RouteTrunk.Prepare(L(100, 200, 10100, 900, 10000, 8000, 10000, 8000), out moved, out error);
            Check.Equal("slightly slanted L: three vertices", 3, off.Count);
            Check.Equal("the target stays", Key(V(100, 200)), Key(off[0]));
            Check.True("exactly horizontal", off[0].Y == off[1].Y);
            Check.True("exactly vertical", off[1].X == off[2].X);
            Check.Near("the farthest move is told", 701.8, moved, 0.1);

            TrunkRefused("slant", "Segment 2", 0, 0, 5000, 0, 9000, 2000);
            TrunkRefused("no length", "no length", 5, 5, 5, 5.2);
            TrunkRefused("one point", "no length", 5, 5);
            TrunkRefused("folded back", "folds back", 0, 0, 5000, 0, 2000, 0);
            TrunkRefused("closed", "touches itself", 0, 0, 5000, 0, 5000, 5000, 0, 5000, 0, 0);
            TrunkRefused("crossing", "touches itself", 0, 0, 5000, 0, 5000, 5000, 2000, 5000, 2000, -3000);

            List<Vec2> line = L(0, 0, 5000, 0, 5000, 9000);
            Check.Equal("picked near the end: reversed", Key(V(5000, 9000)), Key(RouteTrunk.FromEndNear(line, V(5100, 7000))[0]));
            Check.Equal("picked near the start: as drawn", Key(V(0, 0)), Key(RouteTrunk.FromEndNear(line, V(1000, 20))[0]));
            Check.Equal("drawn point horizontal", Key(V(7000, 10)), Key(RouteTrunk.Straight(V(0, 10), V(7000, 900))));
            Check.Equal("drawn point vertical", Key(V(0, -7000)), Key(RouteTrunk.Straight(V(0, 10), V(900, -7000))));
        }

        // True when the point lies on a drawn piece.
        private static bool OnDraft(RouteDraftResult r, Vec2 p)
        {
            foreach (List<Vec2> line in r.Polylines)
            {
                for (int i = 0; i + 1 < line.Count; i++)
                {
                    if (p.X >= Math.Min(line[i].X, line[i + 1].X) && p.X <= Math.Max(line[i].X, line[i + 1].X)
                        && p.Y >= Math.Min(line[i].Y, line[i + 1].Y) && p.Y <= Math.Max(line[i].Y, line[i + 1].Y))
                        return true;
                }
            }

            return false;
        }

        private static void TrunkLineShapes()
        {
            foreach (int shape in new[] { 0, 1, 2 })
            {
                List<Vec2> trunk = shape == 0 ? Trunk(0, 0, 22000, 0) : shape == 1 ? Trunk(0, 0, 12000, 0, 12000, 12000)
                    : Trunk(0, 0, 12000, 0, 12000, 10000, 0, 10000);
                for (int scene = 0; scene < 4; scene++)
                {
                    // Units on both sides of the first run (facing the trunk, their backs to it, or along it), and along the later runs.
                    List<Vec2> units = new List<Vec2>(), outs = new List<Vec2>();
                    for (int k = 0; k < 2; k++)
                    {
                        double x = 3500 + k * 4500;
                        units.Add(V(x, 3000));
                        outs.Add(scene == 0 ? V(0, -1) : scene == 1 ? V(0, 1) : scene == 2 ? V(1, 0) : V(-1, 0));
                        units.Add(V(x, -3000));
                        outs.Add(scene == 0 ? V(0, 1) : scene == 1 ? V(0, -1) : scene == 2 ? V(1, 0) : V(-1, 0));
                    }

                    if (shape > 0)
                    {
                        units.Add(V(15000, 6000));
                        outs.Add(scene == 1 ? V(1, 0) : V(-1, 0));
                    }

                    if (shape == 2)
                    {
                        units.Add(V(4000, 13000));
                        outs.Add(scene == 1 ? V(0, 1) : V(0, -1));
                    }

                    string name = "trunk line " + shape + " scene " + scene;
                    List<RouteBox> bodies = Bodies(units, outs);
                    RouteDraftResult r = Along(trunk, units, outs, bodies);
                    Dump(name, r);
                    Invariants(name, trunk[0], units, r, 1e12);
                    Check.Equal(name + ": mode used", "along the trunk line", r.ModeUsed);
                    for (int i = 0; i < units.Count; i++)
                        Check.True(name + ": unit " + i + " leaves along its direction for 500 mm", Lead(r, units[i], outs[i]) >= 500 - 1e-6, Lead(r, units[i], outs[i]).ToString("0.###"));
                    Check.Equal(name + ": no pipe through a body", 0, ThroughBodies(r, bodies));
                    Check.Equal(name + ": no four-way junction", 0, r.CrossJunctions);
                    Check.Equal(name + ": no warnings", 0, r.Warnings.Count);
                    Check.Equal(name + ": a refnet at every joint", units.Count - 1, Clean(trunk[0], r).Refnets.Count);
                    Check.True(name + ": the first run is used", OnDraft(r, V(5000, 0)));
                    if (shape > 0)
                        Check.True(name + ": the corner is used", OnDraft(r, V(12000, 0)));
                    Check.False(name + ": the unused end is cut off", OnDraft(r, trunk[trunk.Count - 1]));
                    RefrigResult clean = Clean(trunk[0], r);
                    Check.True(name + ": cleaner ok", clean.Ok, clean.Error);
                    DrainAccepts(name, trunk[0], units, r);
                }
            }
        }

        private static void TrunkLinePower()
        {
            // The power wire ends at the insertion points inside the blocks: facing units share one joint across the trunk.
            List<Vec2> trunk = Trunk(0, 0, 14000, 0);
            List<Vec2> units = L(5000, 2000, 5000, -2000, 9000, 2000, 9000, -2000);
            RouteDraftResult power = Along(trunk, units, null, null, true);
            Invariants("power along a line", V(0, 0), units, power, 1e12);
            Check.Near("power: straight branches", 9000 + 4 * 2000, power.TotalLength, 1e-6);
            Check.Equal("power: no counted crossings", 0, power.CrossJunctions);
            Check.Equal("power: no warnings", 0, power.Warnings.Count);
            PowerWireResult wire = PowerWirePlanner.Run(Curves(power), new PowerWireSettings(), 0, V(0, 0), 500);
            Check.True("HVACPOWERWIRE accepts the draft", wire.Ok, wire.Error);
            Check.Equal("HVACPOWERWIRE wires every unit", 4, wire.Units.Count);

            // The same units as pipes without a direction, known bodies around the points: facing joints apart, no warning about their own bodies.
            List<RouteBox> around = units.ConvertAll(u => new RouteBox(u.X - 450, u.Y - 450, u.X + 450, u.Y + 450));
            RouteDraftResult pipe = Along(trunk, units, null, around);
            Invariants("pipes along a line", V(0, 0), units, pipe, 1e12);
            Check.Equal("pipes: no four-way junction", 0, pipe.CrossJunctions);
            Check.Equal("pipes: no warnings", 0, pipe.Warnings.Count);
            RefrigResult clean = Clean(V(0, 0), pipe);
            Check.True("pipes: cleaner ok", clean.Ok, clean.Error);

            // One unit behind the other: the far one passes beside the near one.
            List<Vec2> column = L(6000, 2500, 6000, 5500, 6000, 8500);
            around = column.ConvertAll(u => new RouteBox(u.X - 450, u.Y - 450, u.X + 450, u.Y + 450));
            RouteDraftResult behind = Along(trunk, column, null, around);
            Invariants("a column of units", V(0, 0), column, behind, 1e12);
            Check.Equal("column: every unit is a pipe end", 0, behind.NonLeafUnits);
            Check.Equal("column: no pipe through another body", 0, behind.BodiesCrossed);
        }

        private static void TrunkLineRandom()
        {
            Random random = new Random(1210);
            int total = 0, wrong = 0, shortLeads = 0, through = 0, crosses = 0, nonLeaf = 0, fallback = 0, joints = 0, refnets = 0;
            for (int trial = 0; trial < 600; trial++)
            {
                List<Vec2> trunk = trial % 3 == 0 ? Trunk(-5000, 7000, 24000, 7000) : trial % 3 == 1 ? Trunk(-5000, 2500, 11000, 2500, 11000, 22000)
                    : Trunk(-5000, 2500, 20400, 2500, 20400, 11500, -3000, 11500);
                List<Vec2> units = new List<Vec2>(), outs = new List<Vec2>();
                int n = 1 + random.Next(12);
                HashSet<int> used = new HashSet<int>();
                while (units.Count < n)
                {
                    int place = random.Next(20);
                    if (!used.Add(place))
                        continue;
                    units.Add(V(place % 5 * 4500 + random.Next(0, 400), place / 5 * 4500 + random.Next(0, 400)));
                    outs.Add(L(1, 0, 0, 1, -1, 0, 0, -1)[random.Next(4)]);
                }

                total += n;
                string name = "trunk line random " + trial;
                List<RouteBox> bodies = Bodies(units, outs);
                RouteDraftResult r = Along(trunk, units, outs, bodies);
                Invariants(name, trunk[0], units, r, 1e12);
                Check.True(name + ": the target is a pipe end", r.RootIsLeaf);
                Check.Equal(name + ": bodies run through are reported", ThroughBodies(r, bodies), r.BodiesCrossed);
                if (r.ModeUsed != "along the trunk line")
                    fallback++;

                // What the given trunk itself runs through cannot be helped.
                int given = 0;
                foreach (RouteBox box in bodies)
                {
                    bool hit = false;
                    for (int i = 0; i + 1 < trunk.Count; i++)
                        hit = hit || box.Crosses(trunk[i], trunk[i + 1]);
                    if (hit)
                        given++;
                }

                wrong += r.WrongPorts.Count;
                shortLeads += r.ShortPorts.Count;
                through += Math.Max(0, r.BodiesCrossed - given);
                crosses += r.CrossJunctions;
                nonLeaf += r.NonLeafUnits;
                if (r.CrossJunctions == 0 && r.NonLeafUnits == 0)
                {
                    RefrigResult clean = Clean(trunk[0], r);
                    Check.True(name + ": cleaner ok", clean.Ok, clean.Error);
                    joints += n - 1;
                    refnets += clean.Refnets.Count;
                }
            }

            if (Check.Scope == "en-US")
                Console.WriteLine("   trunk line: " + total + " units, " + wrong + " wrong, " + shortLeads + " short, " + through + " bodies run through, "
                    + crosses + " crosses, " + nonLeaf + " non-leaf, " + fallback + " without the line, " + refnets + " refnets of " + joints);
            Check.True("trunk line random: refnets at nearly every joint", refnets >= joints * 0.97, refnets + " of " + joints);
            Check.Equal("trunk line random: always built", 0, fallback);
            Check.Equal("trunk line random: no wrong direction", 0, wrong);
            Check.Equal("trunk line random: no four-way junction", 0, crosses);
            Check.Equal("trunk line random: every unit is a pipe end", 0, nonLeaf);
            Check.True("trunk line random: short leads are rare", shortLeads <= total * 0.06, shortLeads.ToString());
            Check.True("trunk line random: pipes through bodies are rare", through <= total * 0.06, through.ToString());
        }

        private static void TrunkLineSpecial()
        {
            // Beyond the far end, and behind the target: the target stays a pipe end.
            List<Vec2> trunk = Trunk(0, 0, 8000, 0);
            List<Vec2> units = L(12000, 3000, -4000, 2000), outs = L(0, -1, 0, -1);
            RouteDraftResult r = Along(trunk, units, outs, Bodies(units, outs));
            Invariants("beyond the ends", V(0, 0), units, r, 1e12);
            Check.True("beyond the ends: the target is a pipe end", r.RootIsLeaf);
            Check.Equal("beyond the ends: no warnings", 0, r.Warnings.Count);
            Check.True("beyond the ends: the whole trunk is used", OnDraft(r, V(8000, 0)));
            Check.True("beyond the ends: cleaner ok", Clean(V(0, 0), r).Ok);

            // Two units facing each other beyond the far end, and one opposite the second run at a corner: no bull-head tee.
            units = L(9000, 3000, 9000, -3000);
            outs = L(0, -1, 0, 1);
            r = Along(trunk, units, outs, Bodies(units, outs));
            Check.Equal("facing beyond the end: a refnet", 1, Clean(V(0, 0), r).Refnets.Count);
            units = L(8000, -3000, 5000, 6000);
            outs = L(0, 1, 1, 0);
            r = Along(Trunk(0, 0, 8000, 0, 8000, 9000), units, outs, Bodies(units, outs));
            Check.Equal("opposite a corner: a refnet", 1, Clean(V(0, 0), r).Refnets.Count);
            units = L(12000, 3000, -4000, 2000);

            // The trunk drawn up to a port, the port a rounding error away.
            units = L(8000.0000001, -0.0000002, 4000, 3000);
            outs = L(-1, 0, 0, -1);
            r = Along(trunk, units, outs, Bodies(units, outs));
            Check.Equal("trunk ends at a port: mode", "along the trunk line", r.ModeUsed);
            Check.Equal("trunk ends at a port: no warnings", 0, r.Warnings.Count);
            Check.Near("trunk ends at a port: length", 11000, r.TotalLength, 0.1);

            // A unit on the target, all units on it, no units.
            r = Along(trunk, L(0, 0, 4000, 3000), null, null);
            Check.Equal("a unit on the target is told", 1, r.Warnings.Count);
            Check.Equal("only on the target: nothing", 0, Along(trunk, L(0, 0), null, null).Polylines.Count);
            Check.Equal("no units: nothing", 0, Along(trunk, new List<Vec2>(), null, null).Polylines.Count);

            // Real drawing coordinates, an L trunk straightened from a slight slant.
            List<Vec2> far = Trunk(4012345.678, 4098765.432, 4025345.1, 4098765.9, 4025345.3, 4110765.2);
            units = L(4018000.123, 4101000.456, 4018000.123, 4096000.456, 4028000.7, 4106000.3);
            outs = L(0, -1, 0, 1, -1, 0);
            r = Along(far, units, outs, Bodies(units, outs));
            Invariants("real coordinates", far[0], units, r, 1e12);
            Check.Equal("real coordinates: no warnings", 0, r.Warnings.Count);
            Check.True("real coordinates: cleaner ok", Clean(far[0], r).Ok);

            // Without a trunk the mode still draws something.
            r = RouteDraftCore.Build(V(0, 0), L(4000, 3000), new RouteDraftOptions { Mode = "line" });
            Check.Equal("no trunk given: one polyline", 1, r.Polylines.Count);

            List<Vec2> many = new List<Vec2>(), ways = new List<Vec2>();
            for (int i = 0; i < 150; i++)
            {
                many.Add(V(i % 15 * 4000 + i * 7, i / 15 * 4000 + i * 3));
                ways.Add(L(1, 0, 0, 1, -1, 0, 0, -1)[i * 7 % 4]);
            }

            Stopwatch watch = Stopwatch.StartNew();
            r = Along(Trunk(-5000, 6000, 63000, 6000, 63000, 22000, -2000, 22000, -2000, 38000, 60000, 38000), many, ways, Bodies(many, ways));
            if (Check.Scope == "en-US")
                Console.WriteLine("   trunk line perf: 150 units " + watch.ElapsedMilliseconds + " ms, " + r.ShortPorts.Count + " short, "
                    + r.BodiesCrossed + " bodies, " + r.CrossJunctions + " crosses, " + r.NonLeafUnits + " non-leaf");
            Check.Equal("trunk line 150 units: no wrong direction", 0, r.WrongPorts.Count);
            Check.True("trunk line 150 units: fast enough", watch.ElapsedMilliseconds < 15000, watch.ElapsedMilliseconds + " ms");

            string error;
            RouteDraftSettings settings = RouteDraftSettings.Deserialize(new RouteDraftSettings { Mode = "line" }.Serialize());
            Check.Equal("the mode is remembered", "line", settings.Mode);
            Check.True("the mode is valid", settings.IsValid(out error));
        }
    }
}
