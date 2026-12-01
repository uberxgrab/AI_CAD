using System;
using System.Collections.Generic;

namespace HvacAiCadAddin.Sizing
{
    // AutoCAD-free water pipe sizing (phase B1 of docs/SIZING_REVIEW_PLAN.md, section 3.B): flow from kW,
    // the ASHRAE criteria on the user's steel pipe table (WaterPipeTable), and the size of every segment of a FlowTree. No drawing,
    // no layer names (those are B2). Decisions 30/11: chilled water delta T 5 K; condenser water 32/37 C with
    // heat = kW (1 + 1/COP), COP 5; pipes up to DN50 limited by velocity (1.2 m/s) only, larger pipes by
    // 400 Pa/m AND 3 m/s; smallest DN20; diversity 1.0; supply and return take the same size.

    /// <summary>One pipe size: nominal diameter DN, outside diameter and wall thickness (mm); the inside diameter is OD - 2 t.</summary>
    public sealed class WaterPipeSize
    {
        public WaterPipeSize(int dn, double outerMm, double wallMm)
        {
            Dn = dn;
            OuterMm = outerMm;
            WallMm = wallMm;
            InnerMm = outerMm - 2.0 * wallMm;
        }

        public int Dn { get; private set; }
        public double OuterMm { get; private set; }
        public double WallMm { get; private set; }
        public double InnerMm { get; private set; }
        public double InnerM { get { return InnerMm / 1000.0; } }
    }

    /// <summary>The steel pipe sizes DN15 to DN600: the user's welded steel table (outside diameter and wall thickness; 01/12).</summary>
    public static class WaterPipeTable
    {
        private static readonly WaterPipeSize[] Table =
        {
            new WaterPipeSize(15, 21.2, 2.6), new WaterPipeSize(20, 26.65, 2.6), new WaterPipeSize(25, 33.5, 3.2),
            new WaterPipeSize(32, 42.2, 3.2), new WaterPipeSize(40, 48.1, 3.2), new WaterPipeSize(50, 59.9, 3.6),
            new WaterPipeSize(65, 75.6, 3.6), new WaterPipeSize(80, 88.3, 4.0), new WaterPipeSize(100, 113.5, 4.5),
            new WaterPipeSize(125, 141.3, 4.78), new WaterPipeSize(150, 168.3, 5.16), new WaterPipeSize(200, 219.1, 5.56),
            new WaterPipeSize(250, 273.0, 6.35), new WaterPipeSize(300, 323.8, 6.35), new WaterPipeSize(350, 355.6, 7.92),
            new WaterPipeSize(400, 406.1, 7.92), new WaterPipeSize(450, 457.2, 7.92), new WaterPipeSize(500, 510.0, 9.53),
            new WaterPipeSize(600, 610.0, 9.53)
        };

        /// <summary>Smallest to largest.</summary>
        public static IList<WaterPipeSize> Sizes { get { return Table; } }

        public static WaterPipeSize Find(int dn)
        {
            foreach (WaterPipeSize size in Table)
            {
                if (size.Dn == dn)
                    return size;
            }

            return null;
        }
    }

    public enum WaterService
    {
        /// <summary>Chilled (or hot) water: the load is the flow's heat.</summary>
        Chilled,
        /// <summary>Condenser water: the heat to reject is kW (1 + 1/COP).</summary>
        Condenser
    }

    /// <summary>What decides the largest flow of a size.</summary>
    public enum WaterLimit
    {
        Velocity,
        Friction
    }

    [Flags]
    public enum WaterFlags
    {
        None = 0,
        /// <summary>The flow asks for less than the smallest size; the smallest size is used.</summary>
        Minimum = 1,
        /// <summary>The size was raised to that of a branch below it (never smaller toward the plant).</summary>
        RaisedForBranch = 2,
        /// <summary>The flow needs more than the largest size of the table; the largest is returned.</summary>
        NoFit = 4,
        /// <summary>No flow data at this leaf: flow 0, smallest size.</summary>
        NoFlow = 8,
        /// <summary>Velocity under the low limit (default 0.6 m/s): a note, not an error.</summary>
        VelocityLow = 16,
        /// <summary>A size chosen by the user: velocity over its limit.</summary>
        VelocityOver = 32,
        /// <summary>A size chosen by the user, larger than DN50: friction over its limit.</summary>
        FrictionOver = 64,
        /// <summary>A size chosen by the user.</summary>
        Manual = 128,
        /// <summary>A size chosen by the user is smaller than a branch below it.</summary>
        SmallerThanBranch = 256
    }

    public sealed class WaterSizingSettings
    {
        public WaterService Service = WaterService.Chilled;
        /// <summary>Water temperature difference, K (plan: 5; the dialog offers 4 to 8).</summary>
        public double DeltaT = 5.0;
        /// <summary>Chiller COP, for the heat a condenser water circuit rejects.</summary>
        public double Cop = 5.0;
        /// <summary>Share of the connected load that is on at once.</summary>
        public double Diversity = 1.0;
        /// <summary>Specific heat of the water, kJ/(kg K).</summary>
        public double SpecificHeat = 4.192;
        public FluidProps Fluid = FluidProps.Water;

        /// <summary>The smallest size that is used.</summary>
        public int MinDn = 20;
        /// <summary>Sizes up to and including this one are limited by velocity only.</summary>
        public int SmallPipeMaxDn = 50;
        public double SmallMaxVelocity = 1.2;
        /// <summary>Larger sizes: friction at most this (Pa/m) ...</summary>
        public double LargeMaxPaPerM = 400.0;
        /// <summary>... and velocity at most this (m/s).</summary>
        public double LargeMaxVelocity = 3.0;
        /// <summary>Below this velocity a note is flagged.</summary>
        public double LowVelocity = 0.6;
        /// <summary>Segments with this share of the root flow are Main (FlowTree role).</summary>
        public double MainShare = 0.5;

        /// <summary>1 for chilled water, 1 + 1/COP for condenser water.</summary>
        public double ThermalFactor
        {
            get { return Service == WaterService.Condenser ? 1.0 + 1.0 / Cop : 1.0; }
        }
    }

    /// <summary>The sizing of one segment.</summary>
    public sealed class WaterSizeResult
    {
        public int Dn;
        public double InnerMm;
        public double FlowM3h;
        public double FlowLps;
        /// <summary>m/s.</summary>
        public double Velocity;
        public double PaPerM;
        /// <summary>The size the flow alone asks for, before the branch and manual rules.</summary>
        public int AutoDn;
        public WaterFlags Flags;
        /// <summary>The limit of this size (velocity up to DN50, else the one that binds first).</summary>
        public double MaxVelocity;
    }

    public static class WaterSizer
    {
        /// <summary>m3/h of water per kW of load: 3600 / (rho cp deltaT); 0.1718 at 5 K.</summary>
        public static double M3hPerKw(WaterSizingSettings settings)
        {
            return 3600.0 / (settings.Fluid.Density * settings.SpecificHeat * settings.DeltaT);
        }

        /// <summary>Design flow (m3/h) of a load in kW: kW x thermal factor x diversity x m3/h per kW.</summary>
        public static double FlowM3hFromKw(double kw, WaterSizingSettings settings)
        {
            return kw * settings.ThermalFactor * settings.Diversity * M3hPerKw(settings);
        }

        public static double VelocityLimit(WaterPipeSize size, WaterSizingSettings settings)
        {
            return size.Dn <= settings.SmallPipeMaxDn ? settings.SmallMaxVelocity : settings.LargeMaxVelocity;
        }

        /// <summary>Velocity (m/s) and friction (Pa/m) of a flow (m3/h) in a size.</summary>
        public static void Hydraulics(double flowM3h, WaterPipeSize size, WaterSizingSettings settings,
            out double velocity, out double paPerM)
        {
            double flow = flowM3h / 3600.0;
            velocity = FluidMath.CircleVelocity(flow, size.InnerM);
            paPerM = FluidMath.PressureGradient(flow, size.InnerM, settings.Fluid);
        }

        /// <summary>
        /// The largest flow (m3/h) a size takes under the criteria: velocity alone up to SmallPipeMaxDn, else
        /// the smaller of the 400 Pa/m flow (bisection on Darcy + Colebrook) and the 3 m/s flow.
        /// </summary>
        public static double MaxFlowM3h(WaterPipeSize size, WaterSizingSettings settings, out WaterLimit limit)
        {
            double area = Math.PI * size.InnerM * size.InnerM / 4.0;
            double byVelocity = VelocityLimit(size, settings) * area * 3600.0;
            limit = WaterLimit.Velocity;
            if (size.Dn <= settings.SmallPipeMaxDn)
                return byVelocity;

            double low = 0;
            double high = byVelocity * 4.0;
            for (int i = 0; i < 200; i++)
            {
                double mid = (low + high) / 2.0;
                if (FluidMath.PressureGradient(mid / 3600.0, size.InnerM, settings.Fluid) > settings.LargeMaxPaPerM)
                    high = mid;
                else
                    low = mid;
            }

            if (low < byVelocity)
            {
                limit = WaterLimit.Friction;
                return low;
            }

            return byVelocity;
        }

        /// <summary>The first size of at least MinDn whose limit takes the flow; the largest, flagged NoFit, when none does.</summary>
        public static WaterSizeResult Select(double flowM3h, WaterSizingSettings settings)
        {
            WaterPipeSize chosen = null;
            WaterFlags flags = WaterFlags.None;
            foreach (WaterPipeSize size in WaterPipeTable.Sizes)
            {
                WaterLimit limit;
                if (flowM3h > MaxFlowM3h(size, settings, out limit))
                    continue;
                if (size.Dn < settings.MinDn)
                {
                    // A smaller table size would do: the minimum size is what lifts it (a note).
                    flags |= WaterFlags.Minimum;
                    continue;
                }

                chosen = size;
                break;
            }

            if (chosen == null)
            {
                chosen = WaterPipeTable.Sizes[WaterPipeTable.Sizes.Count - 1];
                flags |= WaterFlags.NoFit;
            }

            return Evaluate(flowM3h, chosen, settings, flags, chosen.Dn);
        }

        /// <summary>Velocity, friction and over-limit flags of a flow in a given size (typed sizes, B2 table).</summary>
        public static WaterSizeResult Evaluate(double flowM3h, WaterPipeSize size, WaterSizingSettings settings,
            WaterFlags flags, int autoDn)
        {
            double velocity;
            double pa;
            Hydraulics(flowM3h, size, settings, out velocity, out pa);
            WaterSizeResult result = new WaterSizeResult
            {
                Dn = size.Dn,
                InnerMm = size.InnerMm,
                FlowM3h = flowM3h,
                FlowLps = flowM3h / 3.6,
                Velocity = velocity,
                PaPerM = pa,
                AutoDn = autoDn,
                Flags = flags,
                MaxVelocity = VelocityLimit(size, settings)
            };

            if (velocity > result.MaxVelocity + 1e-9)
                result.Flags |= WaterFlags.VelocityOver;
            if (size.Dn > settings.SmallPipeMaxDn && pa > settings.LargeMaxPaPerM + 1e-9)
                result.Flags |= WaterFlags.FrictionOver;
            if (flowM3h > 0 && velocity < settings.LowVelocity)
                result.Flags |= WaterFlags.VelocityLow;
            return result;
        }

        /// <summary>
        /// Sizes every segment of a tree whose terminal demands are loads in kW (SetDemand; a leaf with none gets
        /// flow 0, the smallest size and NoFlow). Returns one result per node id (null for the root and for
        /// nodes the root does not reach); the result of a node is its segment, the pipe between it and its
        /// parent. Leaves first: a segment is never smaller than a branch below it (RaisedForBranch).
        /// manualDn (node id to DN) holds sizes typed by the user: they are used as typed, evaluated and flagged
        /// Manual (and SmallerThanBranch when under a branch below), and branches above still follow the rule.
        /// </summary>
        public static WaterSizeResult[] SizeTree(FlowTree tree, WaterSizingSettings settings,
            IDictionary<int, int> manualDn)
        {
            tree.Accumulate(settings.MainShare);
            WaterSizeResult[] results = new WaterSizeResult[tree.Count];
            for (int i = tree.Order.Count - 1; i >= 0; i--)
            {
                FlowNode node = tree[tree.Order[i]];
                if (node.Id == tree.Root)
                    continue;

                double flowM3h = FlowM3hFromKw(node.Flow, settings);
                WaterSizeResult auto = Select(flowM3h, settings);
                int childMax = 0;
                foreach (int child in node.Children)
                {
                    if (results[child] != null && results[child].Dn > childMax)
                        childMax = results[child].Dn;
                }

                WaterPipeSize size = WaterPipeTable.Find(auto.Dn);
                WaterFlags flags = auto.Flags & (WaterFlags.Minimum | WaterFlags.NoFit);
                if (node.IsLeaf && !node.HasDemand)
                    flags |= WaterFlags.NoFlow;

                int typed;
                if (manualDn != null && manualDn.TryGetValue(node.Id, out typed) && WaterPipeTable.Find(typed) != null)
                {
                    size = WaterPipeTable.Find(typed);
                    flags = WaterFlags.Manual | (flags & WaterFlags.NoFlow);
                    if (size.Dn < childMax)
                        flags |= WaterFlags.SmallerThanBranch;
                }
                else if (childMax > size.Dn)
                {
                    size = WaterPipeTable.Find(childMax);
                    flags |= WaterFlags.RaisedForBranch;
                }

                results[node.Id] = Evaluate(flowM3h, size, settings, flags, auto.Dn);
            }

            return results;
        }

        public static WaterSizeResult[] SizeTree(FlowTree tree, WaterSizingSettings settings)
        {
            return SizeTree(tree, settings, null);
        }
    }
}
