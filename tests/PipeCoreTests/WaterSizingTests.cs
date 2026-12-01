using System;
using System.Collections.Generic;
using HvacAiCadAddin.Sizing;

namespace PipeCoreTests
{
    /// <summary>
    /// Phase B1 (docs/SIZING_REVIEW_PLAN.md 3.B): WaterSizingCore. Expected values are worked out by hand or by an
    /// independent bisection of the Colebrook equation written here, not taken from the implementation.
    /// </summary>
    internal static class WaterSizingTests
    {
        private const double Rho = 999.7;
        private const double Nu = 1.307e-6;
        private const double Eps = 0.045e-3;

        // Independent Darcy-Weisbach: Colebrook solved by bisection on f, not by the production fixed point.
        private static double PaPerM(double flowM3h, double idMm)
        {
            double d = idMm / 1000.0;
            double v = flowM3h / 3600.0 / (Math.PI * d * d / 4.0);
            double re = v * d / Nu;
            double lo = 0.005;
            double hi = 0.1;
            for (int i = 0; i < 200; i++)
            {
                double f = (lo + hi) / 2.0;
                // g(f) = 1/sqrt(f) + 2 log10(eps/(3.7 d) + 2.51/(Re sqrt(f))): decreasing in f ... root at Colebrook
                double g = 1.0 / Math.Sqrt(f) + 2.0 * Math.Log10(Eps / d / 3.7 + 2.51 / (re * Math.Sqrt(f)));
                if (g > 0)
                    lo = f;
                else
                    hi = f;
            }

            double fr = (lo + hi) / 2.0;
            return fr / d * Rho * v * v / 2.0;
        }

        private static double Velocity(double flowM3h, double idMm)
        {
            double d = idMm / 1000.0;
            return flowM3h / 3600.0 / (Math.PI * d * d / 4.0);
        }

        // Largest flow of a size from the criteria, by an independent bisection on flow.
        private static double MaxFlow(int dn, double idMm)
        {
            double vFlow = (dn <= 50 ? 1.2 : 3.0) * Math.PI * idMm * idMm / 4.0e6 * 3600.0;
            if (dn <= 50)
                return vFlow;
            double lo = 0;
            double hi = vFlow * 4;
            for (int i = 0; i < 200; i++)
            {
                double mid = (lo + hi) / 2.0;
                if (PaPerM(mid, idMm) > 400)
                    hi = mid;
                else
                    lo = mid;
            }

            return Math.Min(lo, vFlow);
        }

        public static void Run()
        {
            Check.Case("water: table", Table);
            Check.Case("water: flow from kW", FlowFromKw);
            Check.Case("water: DN100 hydraulics", Dn100);
            Check.Case("water: max flow per DN", MaxFlows);
            Check.Case("water: selection and rule switch", Selection);
            Check.Case("water: minimum DN20", Minimum);
            Check.Case("water: tree", Tree);
            Check.Case("water: manual sizes and no flow", Manual);
        }

        private static void Table()
        {
            int[] dns = { 15, 20, 25, 32, 40, 50, 65, 80, 100, 125, 150, 200, 250, 300 };
            double[] ids = { 15.7, 20.8, 26.7, 35.1, 40.9, 52.6, 62.7, 78.0, 102.4, 128.3, 154.2, 202.7, 254.5, 303.3 };
            Check.Equal("count", dns.Length, WaterPipeTable.Sizes.Count);
            for (int i = 0; i < dns.Length; i++)
            {
                Check.Equal("dn " + dns[i], dns[i], WaterPipeTable.Sizes[i].Dn);
                Check.Near("id " + dns[i], ids[i], WaterPipeTable.Sizes[i].InnerMm, 1e-12);
            }

            Check.True("find", WaterPipeTable.Find(80) != null && WaterPipeTable.Find(90) == null);
        }

        private static void FlowFromKw()
        {
            WaterSizingSettings s = new WaterSizingSettings();
            // 1 kW, 5 K: 3600 / (999.7 x 4.192 x 5) = 0.17179 m3/h (plan: 0.1718)
            Check.Near("1 kW at 5 K", 0.1718, WaterSizer.FlowM3hFromKw(1, s), 0.1718 * 0.01);
            Check.Near("1 kW at 5 K exact", 3600.0 / (999.7 * 4.192 * 5), WaterSizer.FlowM3hFromKw(1, s), 1e-9);
            Check.Near("L/s per kW", 0.0477, WaterSizer.FlowM3hFromKw(1, s) / 3.6, 0.0477 * 0.01);
            Check.Near("100 kW", 17.18, WaterSizer.FlowM3hFromKw(100, s), 17.18 * 0.01);
            s.DeltaT = 7;
            Check.Near("1 kW at 7 K", 0.1718 * 5 / 7, WaterSizer.FlowM3hFromKw(1, s), 0.1718 * 5 / 7 * 0.01);

            WaterSizingSettings c = new WaterSizingSettings { Service = WaterService.Condenser };
            Check.Near("condenser factor at COP 5", 1.2, c.ThermalFactor, 1e-12);
            Check.Near("condenser 1 kW", 1.2 * 3600.0 / (999.7 * 4.192 * 5), WaterSizer.FlowM3hFromKw(1, c), 1e-9);
            c.Cop = 4;
            Check.Near("condenser factor at COP 4", 1.25, c.ThermalFactor, 1e-12);
            Check.Near("chilled factor", 1.0, new WaterSizingSettings().ThermalFactor, 1e-12);

            WaterSizingSettings d = new WaterSizingSettings { Diversity = 0.8 };
            Check.Near("diversity", 0.8 * 3600.0 / (999.7 * 4.192 * 5), WaterSizer.FlowM3hFromKw(1, d), 1e-9);
        }

        private static void Dn100()
        {
            WaterSizingSettings s = new WaterSizingSettings();
            WaterSizeResult r = WaterSizer.Evaluate(30, WaterPipeTable.Find(100), s, WaterFlags.None, 100);
            Check.Near("v", 1.014, r.Velocity, 1.014 * 0.02);
            Check.Near("v by hand", Velocity(30, 102.4), r.Velocity, 1e-9);
            Check.Near("Pa/m", 104, r.PaPerM, 104 * 0.02);
            Check.Near("Pa/m independent", PaPerM(30, 102.4), r.PaPerM, PaPerM(30, 102.4) * 1e-4);
            Check.Near("L/s", 30 / 3.6, r.FlowLps, 1e-9);
            Check.Equal("no flags", WaterFlags.None, r.Flags);
        }

        private static void MaxFlows()
        {
            WaterSizingSettings s = new WaterSizingSettings();
            foreach (WaterPipeSize size in WaterPipeTable.Sizes)
            {
                WaterLimit limit;
                double got = WaterSizer.MaxFlowM3h(size, s, out limit);
                double want = MaxFlow(size.Dn, size.InnerMm);
                Check.Near("max flow DN" + size.Dn, want, got, want * 1e-3);
                // At the maximum the binding criterion is met and the other is not exceeded.
                double v = Velocity(got, size.InnerMm);
                double pa = PaPerM(got, size.InnerMm);
                if (size.Dn <= 50)
                {
                    Check.Equal("limit v DN" + size.Dn, WaterLimit.Velocity, limit);
                    Check.Near("v at max DN" + size.Dn, 1.2, v, 1e-9);
                }
                else
                {
                    Check.True("pa within DN" + size.Dn, pa <= 400.0 * (1 + 1e-3), pa.ToString("R"));
                    Check.True("v within DN" + size.Dn, v <= 3.0 + 1e-9, v.ToString("R"));
                    Check.Equal("limit DN" + size.Dn, size.Dn >= 200 ? WaterLimit.Velocity : WaterLimit.Friction, limit);
                }
            }

            // The plan's table (values from its script, +-1%): spot checks with the plan's own numbers.
            WaterLimit l;
            Check.Near("DN15 0.836", 0.836, WaterSizer.MaxFlowM3h(WaterPipeTable.Find(15), s, out l), 0.836 * 0.01);
            Check.Near("DN50 9.387", 9.387, WaterSizer.MaxFlowM3h(WaterPipeTable.Find(50), s, out l), 9.387 * 0.01);
            Check.Near("DN65 16.78", 16.78, WaterSizer.MaxFlowM3h(WaterPipeTable.Find(65), s, out l), 16.78 * 0.01);
            Check.Near("DN100 61.73", 61.73, WaterSizer.MaxFlowM3h(WaterPipeTable.Find(100), s, out l), 61.73 * 0.01);
            Check.Near("DN150 182.1", 182.1, WaterSizer.MaxFlowM3h(WaterPipeTable.Find(150), s, out l), 182.1 * 0.01);
            Check.Near("DN200 348.5", 348.5, WaterSizer.MaxFlowM3h(WaterPipeTable.Find(200), s, out l), 348.5 * 0.01);
            Check.Near("DN300 780.3", 780.3, WaterSizer.MaxFlowM3h(WaterPipeTable.Find(300), s, out l), 780.3 * 0.01);
        }

        private static void Selection()
        {
            WaterSizingSettings s = new WaterSizingSettings();
            double dn50 = MaxFlow(50, 52.6);
            double dn65 = MaxFlow(65, 62.7);
            // DN50: 1.2 m/s only, even though its friction is under 400 Pa/m (the plan lists 325); DN65: the 400 Pa/m limit binds.
            WaterSizeResult a = WaterSizer.Select(dn50 * 0.999, s);
            Check.Equal("just under DN50 max", 50, a.Dn);
            Check.True("DN50 v <= 1.2", a.Velocity <= 1.2 + 1e-9);
            WaterSizeResult b = WaterSizer.Select(dn50 * 1.001, s);
            Check.Equal("just over DN50 max", 65, b.Dn);
            Check.True("DN65 pa <= 400", b.PaPerM <= 400, b.PaPerM.ToString("R"));
            Check.True("DN65 v <= 3", b.Velocity <= 3.0);
            WaterSizeResult c = WaterSizer.Select(dn65 * 1.001, s);
            Check.Equal("over DN65 max", 80, c.Dn);
            Check.Equal("flag NoFit absent", WaterFlags.None, c.Flags & WaterFlags.NoFit);

            // DN32 at 540 Pa/m is accepted (velocity-only rule up to DN50): 4.0 m3/h is DN32 and not DN40.
            WaterSizeResult small = WaterSizer.Select(4.0, s);
            Check.Equal("4 m3/h", 32, small.Dn);
            Check.True("DN32 friction above 400", small.PaPerM > 400, small.PaPerM.ToString("R"));
            Check.Equal("no friction flag up to DN50", WaterFlags.None, small.Flags & WaterFlags.FrictionOver);

            // Above the largest size: NoFit, largest size returned.
            WaterSizeResult big = WaterSizer.Select(2000, s);
            Check.Equal("DN300 returned", 300, big.Dn);
            Check.Equal("NoFit", WaterFlags.NoFit, big.Flags & WaterFlags.NoFit);
            Check.Equal("velocity over", WaterFlags.VelocityOver, big.Flags & WaterFlags.VelocityOver);

            // The size grows with the flow and every selection meets the criteria.
            int previous = 0;
            for (double f = 0.1; f <= 780; f *= 1.07)
            {
                WaterSizeResult r = WaterSizer.Select(f, s);
                Check.True("monotone at " + f.ToString("F2"), r.Dn >= previous);
                previous = r.Dn;
                Check.Equal("no over-limit flag at " + f.ToString("F2"), WaterFlags.None,
                    r.Flags & (WaterFlags.VelocityOver | WaterFlags.FrictionOver | WaterFlags.NoFit));
            }

            // The previous size does not take the flow (smallest that fits).
            for (double f = 1.0; f <= 700; f *= 1.31)
            {
                WaterSizeResult r = WaterSizer.Select(f, s);
                int index = -1;
                for (int i = 0; i < WaterPipeTable.Sizes.Count; i++)
                {
                    if (WaterPipeTable.Sizes[i].Dn == r.Dn)
                        index = i;
                }

                if (index > 0 && WaterPipeTable.Sizes[index - 1].Dn >= 20)
                {
                    WaterPipeSize prev = WaterPipeTable.Sizes[index - 1];
                    Check.True("smaller size does not fit at " + f.ToString("F2"), f > MaxFlow(prev.Dn, prev.InnerMm) * (1 - 1e-3));
                }
            }
        }

        private static void Minimum()
        {
            WaterSizingSettings s = new WaterSizingSettings();
            WaterSizeResult r = WaterSizer.Select(0.38, s); // 2.2 kW: DN15 takes it, DN20 is used
            Check.Equal("DN20", 20, r.Dn);
            Check.Equal("Minimum flag", WaterFlags.Minimum, r.Flags & WaterFlags.Minimum);
            Check.Equal("auto dn is the used one", 20, r.AutoDn);
            Check.Equal("DN20 not flagged when needed", WaterFlags.None, WaterSizer.Select(1.3, s).Flags & WaterFlags.Minimum);
            Check.Equal("1.3 m3/h is DN20", 20, WaterSizer.Select(1.3, s).Dn);
            Check.Equal("zero flow", 20, WaterSizer.Select(0, s).Dn);
            s.MinDn = 15;
            Check.Equal("DN15 allowed", 15, WaterSizer.Select(0.38, s).Dn);
            Check.Equal("low velocity note", WaterFlags.VelocityLow, WaterSizer.Select(0.38, s).Flags & WaterFlags.VelocityLow);
        }

        private static void Tree()
        {
            // Plant 0 - a(1) - b(2); b has leaves F1 (3) and F2 (4); a has leaf F3 (5). Loads in kW.
            List<KeyValuePair<int, int>> edges = new List<KeyValuePair<int, int>>
            {
                new KeyValuePair<int, int>(0, 1), new KeyValuePair<int, int>(1, 2),
                new KeyValuePair<int, int>(2, 3), new KeyValuePair<int, int>(2, 4), new KeyValuePair<int, int>(1, 5)
            };
            FlowTree tree = FlowTree.Build(6, edges, 0);
            tree.SetDemand(3, 2.2);
            tree.SetDemand(4, 7.1);
            tree.SetDemand(5, 118.7);
            WaterSizingSettings s = new WaterSizingSettings();
            WaterSizeResult[] r = WaterSizer.SizeTree(tree, s);

            Check.True("root has no segment", r[0] == null);
            Check.Near("flow F1", 2.2 * 0.17179, r[3].FlowM3h, 2.2 * 0.17179 * 0.01);
            Check.Near("flow b", 9.3 * 0.17179, r[2].FlowM3h, 9.3 * 0.17179 * 0.01);
            Check.Near("flow a = total 128 kW", 128 * 0.17179, r[1].FlowM3h, 128 * 0.17179 * 0.01);
            Check.Near("L/s a", r[1].FlowM3h / 3.6, r[1].FlowLps, 1e-9);
            Check.Equal("F1 DN20 (minimum)", 20, r[3].Dn);
            Check.Equal("F1 minimum flag", WaterFlags.Minimum, r[3].Flags & WaterFlags.Minimum);
            Check.Equal("F2 7.1 kW = 1.22 m3/h", 20, r[4].Dn);
            // 9.3 kW = 1.60 m3/h: DN25 (DN20 max 1.468)
            Check.Equal("b DN25", 25, r[2].Dn);
            // 118.7 kW = 20.4 m3/h: DN80 (DN65 max 16.78)
            Check.Equal("F3 DN80", 80, r[5].Dn);
            // 128 kW = 22.0 m3/h: DN80 (max 29.99), plan example
            Check.Equal("a DN80", 80, r[1].Dn);
            Check.Near("a velocity", Velocity(r[1].FlowM3h, 78.0), r[1].Velocity, 1e-9);
            Check.Near("a Pa/m", PaPerM(r[1].FlowM3h, 78.0), r[1].PaPerM, PaPerM(r[1].FlowM3h, 78.0) * 1e-4);
            Check.Equal("roles: a is main", FlowRole.Main, tree[1].Role);

            // Never smaller toward the root: a flow that no longer needs a bigger pipe is raised to the branch's.
            FlowTree t2 = FlowTree.Build(3, new List<KeyValuePair<int, int>>
            {
                new KeyValuePair<int, int>(0, 1), new KeyValuePair<int, int>(1, 2)
            }, 0);
            t2.SetDemand(2, 50);
            Dictionary<int, int> manual = new Dictionary<int, int> { { 2, 100 } };
            WaterSizeResult[] m = WaterSizer.SizeTree(t2, s, manual);
            Check.Equal("typed DN100 at the leaf", 100, m[2].Dn);
            Check.Equal("parent follows to DN100", 100, m[1].Dn);
            Check.Equal("raised flag", WaterFlags.RaisedForBranch, m[1].Flags & WaterFlags.RaisedForBranch);
            Check.Equal("auto DN kept", WaterSizer.Select(50 * 0.17179, s).Dn, m[1].AutoDn);

            // Condenser water: same kW, 20 % more flow.
            WaterSizingSettings cw = new WaterSizingSettings { Service = WaterService.Condenser };
            WaterSizeResult[] rc = WaterSizer.SizeTree(tree, cw);
            Check.Near("condenser flow a", r[1].FlowM3h * 1.2, rc[1].FlowM3h, r[1].FlowM3h * 1.2 * 1e-9);

            // Sizes never decrease toward the root.
            foreach (int id in tree.Order)
            {
                if (id == tree.Root || tree[id].Parent == tree.Root)
                    continue;
                Check.True("not smaller toward root, node " + id, r[tree[id].Parent].Dn >= r[id].Dn);
            }
        }

        private static void Manual()
        {
            FlowTree tree = FlowTree.Build(4, new List<KeyValuePair<int, int>>
            {
                new KeyValuePair<int, int>(0, 1), new KeyValuePair<int, int>(1, 2), new KeyValuePair<int, int>(1, 3)
            }, 0);
            tree.SetDemand(2, 100); // 17.2 m3/h; leaf 3 has no data
            WaterSizingSettings s = new WaterSizingSettings();
            WaterSizeResult[] r = WaterSizer.SizeTree(tree, s);
            Check.Equal("leaf with no data: DN20", 20, r[3].Dn);
            Check.Equal("NoFlow flag", WaterFlags.NoFlow, r[3].Flags & WaterFlags.NoFlow);
            Check.Near("zero flow", 0, r[3].FlowM3h, 1e-12);
            Check.Equal("missing leaf listed", 1, tree.MissingLeaves.Count);

            // A typed size under what the flow asks for: kept, flagged, over its limit (17.2 m3/h: DN65 max is 16.78).
            WaterSizeResult[] m = WaterSizer.SizeTree(tree, s, new Dictionary<int, int> { { 2, 80 }, { 1, 65 } });
            Check.Equal("typed DN80 kept", 80, m[2].Dn);
            Check.Equal("Manual", WaterFlags.Manual, m[2].Flags & WaterFlags.Manual);
            Check.Equal("typed DN65 on a parent of DN80", 65, m[1].Dn);
            Check.Equal("SmallerThanBranch", WaterFlags.SmallerThanBranch, m[1].Flags & WaterFlags.SmallerThanBranch);
            Check.Equal("DN65 friction over", WaterFlags.FrictionOver, m[1].Flags & WaterFlags.FrictionOver);
            Check.Equal("DN65 velocity not over", WaterFlags.None, m[1].Flags & WaterFlags.VelocityOver);
            Check.Equal("DN80 not over", WaterFlags.None, m[2].Flags & (WaterFlags.VelocityOver | WaterFlags.FrictionOver));
            WaterSizeResult[] dn50 = WaterSizer.SizeTree(tree, s, new Dictionary<int, int> { { 2, 50 } });
            Check.Equal("DN50 over the 1.2 m/s limit", WaterFlags.VelocityOver, dn50[2].Flags & WaterFlags.VelocityOver);
            Check.Equal("DN50 has no friction flag", WaterFlags.None, dn50[2].Flags & WaterFlags.FrictionOver);
            WaterSizeResult[] tiny = WaterSizer.SizeTree(tree, s, new Dictionary<int, int> { { 2, 40 } });
            Check.Equal("DN40 friction not flagged", WaterFlags.None, tiny[2].Flags & WaterFlags.FrictionOver);
            Check.Equal("DN40 velocity over", WaterFlags.VelocityOver, tiny[2].Flags & WaterFlags.VelocityOver);
            Check.Equal("unknown typed DN ignored", WaterSizer.Select(100 * 0.17179, s).Dn,
                WaterSizer.SizeTree(tree, s, new Dictionary<int, int> { { 2, 90 } })[2].Dn);

            WaterSizeResult friction = WaterSizer.Evaluate(40, WaterPipeTable.Find(100), s, WaterFlags.Manual, 100);
            Check.Equal("friction over for DN100 at 40 m3/h is false (about 180 Pa/m)", WaterFlags.None, friction.Flags & WaterFlags.FrictionOver);
            WaterSizeResult over = WaterSizer.Evaluate(70, WaterPipeTable.Find(100), s, WaterFlags.Manual, 100);
            Check.Equal("friction over for DN100 at 70 m3/h", WaterFlags.FrictionOver, over.Flags & WaterFlags.FrictionOver);
        }
    }
}
