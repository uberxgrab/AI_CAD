using System;
using System.Collections.Generic;
using HvacAiCadAddin.Sizing;

namespace HvacAiCadAddin.Ducts
{
    // AutoCAD-free duct sizing (phase A1 of docs/SIZING_REVIEW_PLAN.md, section 3.A). Sizes every segment of a
    // FlowTree: equal friction (R Pa/m) with a velocity cap per role, or the velocity cap alone (emergency
    // ventilation, process exhaust). Rectangular sizes are on the step grid (50 mm up to 1000, 100 mm above,
    // minimum 150 mm); the maximum height is a hard limit that wins over the aspect ratio, which only warns.
    // Sizes never get smaller toward the root. All the numbers are defaults the engineer can change.

    public enum DuctPreset
    {
        /// <summary>Supply and fresh air (SA, OA, MA, PA): 7 / 5 / 3 m/s, 0.8 Pa/m.</summary>
        Supply,
        /// <summary>Return, exhaust, toilet and kitchen exhaust (RA, EA, TA, KE): 7 / 5 / 3 m/s, 0.65 Pa/m.</summary>
        Return,
        /// <summary>Emergency ventilation (SE): 20 / 15 / 15 m/s, velocity only.</summary>
        Emergency,
        /// <summary>Process exhaust (PE): 10 m/s for every role, velocity only.</summary>
        Process
    }

    [Flags]
    public enum DuctSizeFlags
    {
        None = 0,
        /// <summary>Aspect ratio above the warning limit (warning only).</summary>
        AspectOver = 1,
        /// <summary>The height is the maximum height.</summary>
        HeightAtLimit = 2,
        /// <summary>No size within the limits meets the velocity or friction target.</summary>
        NoFit = 4,
        /// <summary>The velocity is above the cap of the role.</summary>
        VelocityOver = 8,
        /// <summary>The friction is above R.</summary>
        FrictionOver = 16,
        /// <summary>The segment carries no flow (no data).</summary>
        NoFlow = 32
    }

    public sealed class DuctSizingSettings
    {
        public DuctSizingSettings()
        {
            Fluid = FluidProps.Air;
            MinSize = 150;
            AspectWarn = 4;
            KeepHeight = true;
            KeepHeightAreaSlack = 1.15;
            MainShare = 0.5;
            FlowUnitToM3s = 1.0 / 3600.0;
            ApplyPreset(DuctPreset.Supply);
        }

        public DuctPreset Preset { get; set; }
        /// <summary>True: also keep the friction at or under FrictionPaPerM. False: velocity cap only.</summary>
        public bool UseFriction { get; set; }
        public double FrictionPaPerM { get; set; }
        /// <summary>Velocity caps (m/s) of the main, branch and end roles.</summary>
        public double MaxVelocityMain { get; set; }
        public double MaxVelocityBranch { get; set; }
        public double MaxVelocityEnd { get; set; }

        /// <summary>Smallest side (mm) of a rectangular duct.</summary>
        public double MinSize { get; set; }
        /// <summary>Hard limit on the height (mm) or null. Wins over the aspect ratio.</summary>
        public double? MaxHeight { get; set; }
        /// <summary>Hard limit on the width (mm) or null.</summary>
        public double? MaxWidth { get; set; }
        /// <summary>Aspect ratio above which a size is flagged (never rejected for it).</summary>
        public double AspectWarn { get; set; }
        /// <summary>Prefer the height of the segment toward the root when its width still works.</summary>
        public bool KeepHeight { get; set; }
        /// <summary>A kept height may cost at most this factor of the area of the free choice.</summary>
        public double KeepHeightAreaSlack { get; set; }
        /// <summary>A segment carrying this share of the root flow or more is a main.</summary>
        public double MainShare { get; set; }
        /// <summary>Round ducts on the EN 1506 series instead of rectangular ones.</summary>
        public bool Round { get; set; }
        /// <summary>Factor from the tree's flow unit to m3/s (default 1/3600: the tree holds CMH).</summary>
        public double FlowUnitToM3s { get; set; }
        public FluidProps Fluid { get; set; }

        /// <summary>Sets the velocity caps, R and the method of a system preset (the rest is kept).</summary>
        public void ApplyPreset(DuctPreset preset)
        {
            Preset = preset;
            switch (preset)
            {
                case DuctPreset.Return:
                    SetPreset(7, 5, 3, 0.65, true);
                    break;
                case DuctPreset.Emergency:
                    SetPreset(20, 15, 15, 0.8, false);
                    break;
                case DuctPreset.Process:
                    SetPreset(10, 10, 10, 0.8, false);
                    break;
                default:
                    SetPreset(7, 5, 3, 0.8, true);
                    break;
            }
        }

        private void SetPreset(double main, double branch, double end, double friction, bool useFriction)
        {
            MaxVelocityMain = main;
            MaxVelocityBranch = branch;
            MaxVelocityEnd = end;
            FrictionPaPerM = friction;
            UseFriction = useFriction;
        }

        public static DuctSizingSettings ForPreset(DuctPreset preset)
        {
            DuctSizingSettings settings = new DuctSizingSettings();
            settings.ApplyPreset(preset);
            return settings;
        }

        /// <summary>The preset of a system code (user decision 01/12): SA OA MA PA, RA EA TA KE, SE, PE; null when unknown.</summary>
        public static DuctPreset? PresetForSystem(string system)
        {
            switch ((system ?? "").Trim().ToUpperInvariant())
            {
                case "SA":
                case "OA":
                case "MA":
                case "PA":
                    return DuctPreset.Supply;
                case "RA":
                case "EA":
                case "TA":
                case "KE":
                    return DuctPreset.Return;
                case "SE":
                    return DuctPreset.Emergency;
                case "PE":
                    return DuctPreset.Process;
                default:
                    return null;
            }
        }

        public double MaxVelocityOf(FlowRole role)
        {
            switch (role)
            {
                case FlowRole.Main: return MaxVelocityMain;
                case FlowRole.Branch: return MaxVelocityBranch;
                default: return MaxVelocityEnd;
            }
        }
    }

    public sealed class DuctSizeResult
    {
        public bool IsRound { get; internal set; }
        /// <summary>mm; for a round duct the diameter.</summary>
        public double Width { get; internal set; }
        /// <summary>mm; for a round duct the diameter.</summary>
        public double Height { get; internal set; }
        /// <summary>Equivalent (Huebscher) or round diameter in mm.</summary>
        public double EquivalentDiameter { get; internal set; }
        public double FlowM3s { get; internal set; }
        /// <summary>Mean velocity in the real section (m/s).</summary>
        public double Velocity { get; internal set; }
        public double PaPerM { get; internal set; }
        public FlowRole Role { get; internal set; }
        public DuctSizeFlags Flags { get; internal set; }

        /// <summary>Section area in m2.</summary>
        public double AreaM2
        {
            get
            {
                return IsRound
                    ? Math.PI * Width * Width / 4.0e6
                    : Width * Height / 1.0e6;
            }
        }

        public double Aspect { get { return IsRound ? 1 : Math.Max(Width, Height) / Math.Min(Width, Height); } }
        public bool Has(DuctSizeFlags flag) { return (Flags & flag) == flag; }
    }

    public static class DuctSizer
    {
        /// <summary>EN 1506 round duct diameters (mm), proposed in the plan, not yet confirmed.</summary>
        public static readonly double[] RoundSeries =
            { 63, 80, 100, 125, 160, 200, 250, 315, 400, 500, 630, 800, 1000, 1250 };

        private const double Eps = 1e-9;
        private const double AreaTie = 1.03;
        private const double SearchMaxHeight = 2000;
        private const double SearchMaxWidth = 6000;
        private const double PreferredAspect = 2.0;

        /// <summary>Smallest size on the grid (50 mm to 1000, 100 mm above) that is at least mm.</summary>
        public static double StepUp(double mm)
        {
            if (mm <= 1000 + Eps)
                return Math.Ceiling(mm / 50.0 - Eps) * 50.0;
            return 1000.0 + Math.Ceiling((mm - 1000.0) / 100.0 - Eps) * 100.0;
        }

        /// <summary>The next size on the grid.</summary>
        public static double StepNext(double mm)
        {
            return mm < 1000 - Eps ? mm + 50.0 : mm + 100.0;
        }

        /// <summary>
        /// Sizes every segment of the tree (indexed by node id; the root and unreached nodes are null). Call
        /// tree.Accumulate first: the flows and roles are read from it.
        /// </summary>
        public static DuctSizeResult[] SizeTree(FlowTree tree, DuctSizingSettings settings)
        {
            DuctSizeResult[] free = new DuctSizeResult[tree.Count];
            DuctSizeResult[] final = new DuctSizeResult[tree.Count];

            // Leaves to root: the best size of each segment, never smaller than the biggest child.
            for (int i = tree.Order.Count - 1; i >= 0; i--)
            {
                int id = tree.Order[i];
                if (id == tree.Root)
                    continue;
                FlowNode node = tree[id];
                double floor = ChildAreaFloor(tree, free, node);
                double flow = node.Flow * settings.FlowUnitToM3s;
                free[id] = settings.Round
                    ? SizeRound(flow, node.Role, settings, floor)
                    : SizeRect(flow, node.Role, settings, floor, null);
                final[id] = free[id];
            }

            if (!settings.Round && settings.KeepHeight)
            {
                // Root to leaves: take the height of the segment toward the root when the width still works,
                // the area stays within the slack, and the segment is not bigger than its parent.
                foreach (int id in tree.Order)
                {
                    FlowNode node = tree[id];
                    if (id == tree.Root || node.Parent == tree.Root)
                        continue;
                    DuctSizeResult parent = final[node.Parent];
                    double floor = ChildAreaFloor(tree, free, node);
                    double flow = node.Flow * settings.FlowUnitToM3s;
                    DuctSizeResult kept = SizeRect(flow, node.Role, settings, floor, parent.Height);
                    if (kept != null
                        && kept.Height == parent.Height
                        && kept.AreaM2 <= parent.AreaM2 + 1e-12
                        && kept.AreaM2 <= final[id].AreaM2 * settings.KeepHeightAreaSlack + 1e-12
                        && (kept.Flags & (DuctSizeFlags.NoFit | DuctSizeFlags.VelocityOver | DuctSizeFlags.FrictionOver)) == 0
                        && (!kept.Has(DuctSizeFlags.AspectOver) || final[id].Has(DuctSizeFlags.AspectOver)))
                        final[id] = kept;
                }
            }

            return final;
        }

        private static double ChildAreaFloor(FlowTree tree, DuctSizeResult[] sized, FlowNode node)
        {
            double floor = 0;
            foreach (int child in node.Children)
            {
                if (sized[child] != null)
                    floor = Math.Max(floor, sized[child].AreaM2);
            }

            return floor;
        }

        /// <summary>
        /// Size of one rectangular segment. floorM2 is a minimum section area (the biggest child). When
        /// forcedHeight is given only that height is tried (null result when no width works within the limits).
        /// </summary>
        public static DuctSizeResult SizeRect(double flowM3s, FlowRole role, DuctSizingSettings s,
            double floorM2, double? forcedHeight)
        {
            double vmax = s.MaxVelocityOf(role);
            double maxHeight = s.MaxHeight ?? SearchMaxHeight;
            double maxWidth = s.MaxWidth ?? SearchMaxWidth;

            List<double> heights = new List<double>();
            if (forcedHeight.HasValue)
            {
                heights.Add(forcedHeight.Value);
            }
            else
            {
                for (double h = StepUp(s.MinSize); h <= maxHeight + Eps; h = StepNext(h))
                    heights.Add(h);
                if (heights.Count == 0)
                    heights.Add(maxHeight);
            }

            List<DuctSizeResult> found = new List<DuctSizeResult>();
            foreach (double h in heights)
            {
                double w = WidthFor(flowM3s, h, vmax, s, floorM2, maxWidth);
                if (w > 0)
                    found.Add(Describe(flowM3s, w, h, role, s));
            }

            if (found.Count == 0)
            {
                if (forcedHeight.HasValue)
                    return null;
                // Nothing fits the height / width limits: the biggest allowed section, flagged.
                double h = heights[heights.Count - 1];
                double w = Math.Max(h, Math.Min(maxWidth, SearchMaxWidth));
                DuctSizeResult fallback = Describe(flowM3s, w, h, role, s);
                fallback.Flags |= DuctSizeFlags.NoFit;
                return fallback;
            }

            return Pick(found, s);
        }

        // Smallest width on the grid for this height, or 0 when it exceeds the width limit.
        private static double WidthFor(double flowM3s, double heightMm, double vmax, DuctSizingSettings s,
            double floorM2, double maxWidth)
        {
            double needed = Math.Max(s.MinSize, heightMm);
            if (flowM3s > 0)
                needed = Math.Max(needed, flowM3s / (vmax * heightMm / 1000.0) * 1000.0);
            if (floorM2 > 0)
                needed = Math.Max(needed, floorM2 * 1.0e6 / heightMm);
            double w = StepUp(needed);
            if (s.UseFriction && flowM3s > 0)
            {
                while (w <= maxWidth + Eps && FluidMath.RectPressureGradient(flowM3s, w, heightMm, s.Fluid)
                    > s.FrictionPaPerM * (1 + 1e-9))
                    w = StepNext(w);
            }

            return w <= maxWidth + Eps ? w : 0;
        }

        // Aspect ratio within the warning limit first; then the smallest area, and among sizes within 3 % of it
        // the aspect ratio closest to 2:1.
        private static DuctSizeResult Pick(List<DuctSizeResult> found, DuctSizingSettings s)
        {
            List<DuctSizeResult> pool = found.FindAll(r => r.Aspect <= s.AspectWarn + Eps);
            if (pool.Count == 0)
                pool = found;
            double best = double.MaxValue;
            foreach (DuctSizeResult r in pool)
                best = Math.Min(best, r.AreaM2);

            DuctSizeResult pick = null;
            double pickScore = double.MaxValue;
            foreach (DuctSizeResult r in pool)
            {
                if (r.AreaM2 > best * AreaTie + 1e-12)
                    continue;
                double score = Math.Abs(Math.Log(r.Aspect / PreferredAspect));
                if (pick == null || score < pickScore - 1e-12
                    || (Math.Abs(score - pickScore) <= 1e-12 && r.AreaM2 < pick.AreaM2))
                {
                    pick = r;
                    pickScore = score;
                }
            }

            return pick;
        }

        private static DuctSizeResult Describe(double flowM3s, double widthMm, double heightMm, FlowRole role,
            DuctSizingSettings s)
        {
            DuctSizeResult r = new DuctSizeResult
            {
                IsRound = false,
                Width = widthMm,
                Height = heightMm,
                FlowM3s = flowM3s,
                Role = role,
                EquivalentDiameter = FluidMath.EquivalentDiameter(widthMm, heightMm),
                Velocity = FluidMath.RectVelocity(flowM3s, widthMm / 1000.0, heightMm / 1000.0),
                PaPerM = FluidMath.RectPressureGradient(flowM3s, widthMm, heightMm, s.Fluid)
            };
            Flag(r, s);
            if (s.MaxHeight.HasValue && heightMm >= s.MaxHeight.Value - Eps)
                r.Flags |= DuctSizeFlags.HeightAtLimit;
            return r;
        }

        private static void Flag(DuctSizeResult r, DuctSizingSettings s)
        {
            if (r.FlowM3s <= 0)
                r.Flags |= DuctSizeFlags.NoFlow;
            if (r.Velocity > s.MaxVelocityOf(r.Role) * (1 + 1e-9))
                r.Flags |= DuctSizeFlags.VelocityOver;
            if (s.UseFriction && r.PaPerM > s.FrictionPaPerM * (1 + 1e-9))
                r.Flags |= DuctSizeFlags.FrictionOver;
            if (r.Aspect > s.AspectWarn + Eps)
                r.Flags |= DuctSizeFlags.AspectOver;
        }

        /// <summary>Size of one round segment: the smallest EN 1506 diameter that meets the caps and is at least floorM2.</summary>
        public static DuctSizeResult SizeRound(double flowM3s, FlowRole role, DuctSizingSettings s, double floorM2)
        {
            double vmax = s.MaxVelocityOf(role);
            double chosen = RoundSeries[RoundSeries.Length - 1];
            bool fits = false;
            foreach (double d in RoundSeries)
            {
                if (Math.PI * d * d / 4.0e6 < floorM2 - 1e-12)
                    continue;
                double dm = d / 1000.0;
                bool ok = flowM3s <= 0
                    || (FluidMath.CircleVelocity(flowM3s, dm) <= vmax * (1 + 1e-9)
                        && (!s.UseFriction || FluidMath.PressureGradient(flowM3s, dm, s.Fluid) <= s.FrictionPaPerM * (1 + 1e-9)));
                if (ok)
                {
                    chosen = d;
                    fits = true;
                    break;
                }
            }

            DuctSizeResult r = new DuctSizeResult
            {
                IsRound = true,
                Width = chosen,
                Height = chosen,
                FlowM3s = flowM3s,
                Role = role,
                EquivalentDiameter = chosen,
                Velocity = FluidMath.CircleVelocity(flowM3s, chosen / 1000.0),
                PaPerM = FluidMath.PressureGradient(flowM3s, chosen / 1000.0, s.Fluid)
            };
            Flag(r, s);
            if (!fits)
                r.Flags |= DuctSizeFlags.NoFit;
            return r;
        }
    }
}
