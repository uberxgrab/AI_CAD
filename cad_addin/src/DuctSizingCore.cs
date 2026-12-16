using System;
using System.Collections.Generic;
using System.Globalization;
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
            SizeStep = 50;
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
        /// <summary>The sides of a rectangular duct are multiples of this (50 or 100 mm). The commands use DuctSizingOptions.SizeStep (100).</summary>
        public double SizeStep { get; set; }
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
        /// <summary>Round ducts on DuctSizer.RoundSeries (100 to 1250 in 50 mm steps) instead of rectangular ones.</summary>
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

        /// <summary>The preset most of the system codes point to (a tie goes to the first of Supply, Return, Emergency, Process); null when none maps.</summary>
        public static DuctPreset? PresetForSystems(IEnumerable<string> systems)
        {
            int[] votes = new int[4];
            foreach (string system in systems)
            {
                DuctPreset? preset = PresetForSystem(system);
                if (preset.HasValue)
                    votes[(int)preset.Value]++;
            }

            int best = -1;
            for (int i = 0; i < votes.Length; i++)
            {
                if (votes[i] > 0 && (best < 0 || votes[i] > votes[best]))
                    best = i;
            }

            return best < 0 ? (DuctPreset?)null : (DuctPreset)best;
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
        /// <summary>
        /// Round duct diameters (mm): 100 to 1250 in 50 mm steps (user decision 14/12, docs/SIZING_TABLE_EDIT_PLAN.md; it replaced the
        /// EN 1506 series). Every calculated round size uses it (the Round option, the round end branches, the flexible duct); a typed
        /// diameter stays free.
        /// </summary>
        public static readonly double[] RoundSeries =
        {
            100, 150, 200, 250, 300, 350, 400, 450, 500, 550, 600, 650,
            700, 750, 800, 850, 900, 950, 1000, 1050, 1100, 1150, 1200, 1250
        };

        private const double Eps = 1e-9;
        private const double AreaTie = 1.03;
        private const double SearchMaxHeight = 2000;
        private const double SearchMaxWidth = 6000;
        private const double PreferredAspect = 2.0;

        /// <summary>Smallest size on the grid (step to 1000, at least 100 mm above) that is at least mm.</summary>
        public static double StepUp(double mm, double step = 50)
        {
            if (mm <= 1000 + Eps)
                return Math.Ceiling(mm / step - Eps) * step;
            double large = Math.Max(step, 100.0);
            return 1000.0 + Math.Ceiling((mm - 1000.0) / large - Eps) * large;
        }

        /// <summary>The next size on the grid.</summary>
        public static double StepNext(double mm, double step = 50)
        {
            return mm < 1000 - Eps ? mm + step : mm + Math.Max(step, 100.0);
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
                for (double h = StepUp(s.MinSize, s.SizeStep); h <= maxHeight + Eps; h = StepNext(h, s.SizeStep))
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
            double w = StepUp(needed, s.SizeStep);
            if (s.UseFriction && flowM3s > 0)
            {
                while (w <= maxWidth + Eps && FluidMath.RectPressureGradient(flowM3s, w, heightMm, s.Fluid)
                    > s.FrictionPaPerM * (1 + 1e-9))
                    w = StepNext(w, s.SizeStep);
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

        /// <summary>
        /// The numbers of a size the user chose by hand: velocity, pressure drop and the flags (against the caps
        /// of the role). Nothing is picked here.
        /// </summary>
        public static DuctSizeResult Evaluate(DuctSize size, double flowM3s, FlowRole role, DuctSizingSettings s)
        {
            if (!size.IsRound)
                return Describe(flowM3s, size.Width, size.Height, role, s);
            double dm = size.Width / 1000.0;
            DuctSizeResult r = new DuctSizeResult
            {
                IsRound = true,
                Width = size.Width,
                Height = size.Width,
                FlowM3s = flowM3s,
                Role = role,
                EquivalentDiameter = size.Width,
                Velocity = FluidMath.CircleVelocity(flowM3s, dm),
                PaPerM = FluidMath.PressureGradient(flowM3s, dm, s.Fluid)
            };
            Flag(r, s);
            return r;
        }

        /// <summary>Size of one round segment: the smallest diameter of RoundSeries that meets the caps and is at least floorM2.</summary>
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

    /// <summary>
    /// What HVACDUCTLINE remembers of the "calculate from airflow" mode (HVACDUCTSIZE.settings): the limits and
    /// the output choices. The velocity caps and R are not remembered: they come from the system preset of each run.
    /// </summary>
    public sealed class DuctSizingOptions
    {
        /// <summary>The preset used when the selection's HVACNORM tags name no known system.</summary>
        public DuctPreset Preset = DuctPreset.Supply;
        public double? MaxHeight;
        public double? MaxWidth;
        public double MinSize = 150;
        /// <summary>The calculated sides are multiples of this: 100 mm, so 350 and 450 become 400 and 500 (user decision 11/12), or 50 mm.</summary>
        public double SizeStep = 100;
        public double AspectWarn = 4;
        public bool KeepHeight = true;
        public bool Round;
        /// <summary>Write HVACAI_FLOW xdata (CMH, Pa/m, m/s) on every duct block drawn.</summary>
        public bool WriteFlowTag = true;
        /// <summary>Write labels on the layer of the ducts: "500x400 / 3600 CMH" for each segment, or the size only (LabelFlow off).</summary>
        public bool WriteLabels;
        /// <summary>The labels carry the airflow too.</summary>
        public bool LabelFlow = true;
        public double LabelHeight = 150;
        /// <summary>Scale the terminal flows so that they add up to the flow read at the fan (off by default).</summary>
        public bool ScaleToFan;
        /// <summary>
        /// Flow (CMH) given to every terminal with no reading, or null. Not remembered between runs: it is the
        /// "fill empty terminals" value typed in the settings dialog (and the way a test supplies typed flows).
        /// </summary>
        public double? FillCmh;

        public bool IsValid(out string error)
        {
            error = null;
            if (!(MinSize >= 50 && MinSize <= 2000))
                error = "The smallest size must be between 50 and 2000 mm.";
            else if (SizeStep != 50 && SizeStep != 100)
                error = "The size step must be 50 or 100 mm.";
            else if (MaxHeight.HasValue && !(MaxHeight.Value >= MinSize && MaxHeight.Value <= 5000))
                error = "The maximum height must be at least the smallest size.";
            else if (MaxWidth.HasValue && !(MaxWidth.Value >= MinSize && MaxWidth.Value <= 10000))
                error = "The maximum width must be at least the smallest size.";
            else if (!(AspectWarn >= 1 && AspectWarn <= 20))
                error = "The aspect ratio limit must be between 1 and 20.";
            else if (!(LabelHeight >= 10 && LabelHeight <= 2000))
                error = "The label height must be between 10 and 2000 mm.";
            else if (FillCmh.HasValue && !(FillCmh.Value >= 0 && FillCmh.Value <= 1e7))
                error = "The flow for empty terminals must be a number of CMH.";
            return error == null;
        }

        /// <summary>The sizing settings: the preset's velocity caps and R, then these limits.</summary>
        public DuctSizingSettings ToSettings(DuctPreset preset)
        {
            DuctSizingSettings settings = DuctSizingSettings.ForPreset(preset);
            settings.MaxHeight = MaxHeight;
            settings.MaxWidth = MaxWidth;
            settings.MinSize = MinSize;
            settings.SizeStep = SizeStep;
            settings.AspectWarn = AspectWarn;
            settings.KeepHeight = KeepHeight;
            settings.Round = Round;
            return settings;
        }

        private static string Number(double? value)
        {
            return value.HasValue ? value.Value.ToString("R", CultureInfo.InvariantCulture) : "";
        }

        public string Serialize()
        {
            return "preset=" + Preset.ToString().ToLowerInvariant()
                + "\nmaxheight=" + Number(MaxHeight)
                + "\nmaxwidth=" + Number(MaxWidth)
                + "\nminsize=" + Number(MinSize)
                + "\nsizestep=" + Number(SizeStep)
                + "\naspect=" + Number(AspectWarn)
                + "\nkeepheight=" + (KeepHeight ? "1" : "0")
                + "\nround=" + (Round ? "1" : "0")
                + "\nflowtag=" + (WriteFlowTag ? "1" : "0")
                + "\nlabels=" + (WriteLabels ? "1" : "0")
                + "\nlabelflow=" + (LabelFlow ? "1" : "0")
                + "\nlabelheight=" + Number(LabelHeight)
                + "\nscalefan=" + (ScaleToFan ? "1" : "0") + "\n";
        }

        /// <summary>Never throws: unknown keys and bad values keep the defaults. "fill" is read but never written.</summary>
        public static DuctSizingOptions Deserialize(string text)
        {
            DuctSizingOptions options = new DuctSizingOptions();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                int equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;
                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();
                double number;
                bool isNumber = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
                switch (key)
                {
                    case "preset":
                        DuctPreset preset;
                        if (Enum.TryParse(value, true, out preset) && Enum.IsDefined(typeof(DuctPreset), preset))
                            options.Preset = preset;
                        break;
                    case "maxheight":
                        options.MaxHeight = isNumber && number > 0 ? (double?)number : null;
                        break;
                    case "maxwidth":
                        options.MaxWidth = isNumber && number > 0 ? (double?)number : null;
                        break;
                    case "minsize":
                        if (isNumber && number >= 50 && number <= 2000)
                            options.MinSize = number;
                        break;
                    case "sizestep":
                        if (isNumber && (number == 50 || number == 100))
                            options.SizeStep = number;
                        break;
                    case "aspect":
                        if (isNumber && number >= 1 && number <= 20)
                            options.AspectWarn = number;
                        break;
                    case "keepheight":
                        options.KeepHeight = value == "1";
                        break;
                    case "round":
                        options.Round = value == "1";
                        break;
                    case "flowtag":
                        options.WriteFlowTag = value == "1";
                        break;
                    case "labels":
                        options.WriteLabels = value == "1";
                        break;
                    case "labelflow":
                        options.LabelFlow = value != "0";
                        break;
                    case "labelheight":
                        if (isNumber && number >= 10 && number <= 2000)
                            options.LabelHeight = number;
                        break;
                    case "scalefan":
                        options.ScaleToFan = value == "1";
                        break;
                    case "fill":
                        if (isNumber && number >= 0)
                            options.FillCmh = number;
                        break;
                }
            }

            return options;
        }
    }

    /// <summary>One segment of a network sized from the airflow.</summary>
    public sealed class DuctSegmentSizing
    {
        /// <summary>Index in DuctLineNetwork.Segments.</summary>
        public int Segment;
        public FlowRole Role;
        /// <summary>Flow carried (CMH), after the optional scaling to the fan.</summary>
        public double FlowCmh;
        /// <summary>The calculated size.</summary>
        public DuctSizeResult Auto;
        /// <summary>The size in use (the calculated one, or the hand size evaluated).</summary>
        public DuctSizeResult Used;
        public DuctSize Size;
        public bool Manual;
        /// <summary>
        /// A segment of the branch before a flexible duct sized round (RoundLast, docs/DUCTLINE_ROUND_PLAN.md): the rectangular size it would
        /// have had, which HVACDUCTLINE draws when the round one does not fit; else null.
        /// </summary>
        public DuctSize Fallback;
        /// <summary>Warnings of the size in use, empty when there are none.</summary>
        public string Warning = "";
    }

    /// <summary>The flexible duct at a leaf terminal (L5 of docs/DUCTLINE_FIX_PLAN.md): its round size from the terminal's airflow, or by hand.</summary>
    public sealed class DuctFlexSizing
    {
        /// <summary>Index in DuctLineNetwork.Terminals (leaves only, never an inline diffuser).</summary>
        public int Terminal;
        /// <summary>The calculated diameter (mm; DuctSizer.SizeRound, role end); null when the terminal has no airflow.</summary>
        public double? Auto;
        /// <summary>The diameter typed in the table (mm), or null.</summary>
        public double? Manual;

        /// <summary>The diameter in use: the typed one, else the calculated one; null = the dialog's diameter.</summary>
        public double? Diameter { get { return Manual ?? Auto; } }
    }

    /// <summary>
    /// The calculate-from-airflow mode without AutoCAD: the flows of the terminals of a DuctLineNetwork go through the
    /// FlowTree and DuctSizer, hand sizes are evaluated, and the result is mapped back to the network's segments
    /// (ApplyTo sets Edge.Size, which Layout then draws).
    /// </summary>
    public sealed class DuctNetworkSizing
    {
        public readonly List<DuctSegmentSizing> Segments = new List<DuctSegmentSizing>();
        /// <summary>One per leaf terminal (in terminal order): the diameter of its flexible duct (used only when the option is on).</summary>
        public readonly List<DuctFlexSizing> Flexes = new List<DuctFlexSizing>();
        public readonly List<string> Warnings = new List<string>();
        /// <summary>The terminals' flows added up (CMH, before scaling).</summary>
        public double TerminalTotalCmh;
        public double? FanCmh;
        /// <summary>(terminals - fan) / fan in percent, when the fan flow is known.</summary>
        public double? DeviationPercent;
        public double ScaleFactor = 1;
        /// <summary>Terminals without a flow.</summary>
        public int MissingTerminals;
        public bool CanApply;

        /// <summary>The empty terminals set to one value (the "fill empty" button); the others are kept.</summary>
        public static double?[] BulkFill(IList<double?> flows, double cmh)
        {
            double?[] result = new double?[flows.Count];
            for (int i = 0; i < result.Length; i++)
                result[i] = flows[i].HasValue ? flows[i] : (double?)cmh;
            return result;
        }

        /// <summary>
        /// Sizes the network. terminalCmh is parallel to network.Terminals (null = no reading yet); manual maps a
        /// segment index to a size the user typed; fanCmh is the flow read at the root, when there is one; flexManual maps
        /// a terminal index to the flexible duct diameter the user typed (L5); roundLast sizes the whole branch that ends at each leaf
        /// (EndBranch) round (DuctSizer.SizeRound, the End role like the flexible duct; docs/DUCTLINE_ROUND_PLAN.md).
        /// </summary>
        public static DuctNetworkSizing Compute(DuctLineNetwork network, IList<double?> terminalCmh,
            DuctSizingSettings settings, IDictionary<int, DuctSize> manual, double? fanCmh, bool scaleToFan,
            IDictionary<int, double> flexManual = null, bool roundLast = false)
        {
            HashSet<int> roundSegments = new HashSet<int>();
            if (roundLast && !settings.Round)
            {
                foreach (DuctLineTerminal terminal in network.Terminals)
                {
                    if (!terminal.Inline)
                        roundSegments.UnionWith(network.EndBranch(terminal.Segment));
                }
            }

            DuctNetworkSizing result = new DuctNetworkSizing();
            List<KeyValuePair<int, int>> edges = new List<KeyValuePair<int, int>>();
            foreach (DuctLineSegment segment in network.Segments)
                edges.Add(new KeyValuePair<int, int>(segment.FromNode, segment.ToNode));
            FlowTree tree = FlowTree.Build(network.NodeCount, edges, network.RootNode);

            foreach (double? value in terminalCmh)
            {
                if (value.HasValue)
                    result.TerminalTotalCmh += value.Value;
            }

            result.FanCmh = fanCmh;
            if (fanCmh.HasValue && fanCmh.Value > 0 && result.TerminalTotalCmh > 0)
            {
                result.DeviationPercent = (result.TerminalTotalCmh - fanCmh.Value) / fanCmh.Value * 100.0;
                if (scaleToFan)
                    result.ScaleFactor = fanCmh.Value / result.TerminalTotalCmh;
                if (Math.Abs(result.DeviationPercent.Value) > 10)
                {
                    result.Warnings.Add(string.Format(CultureInfo.InvariantCulture,
                        "The terminals add up to {0:0} CMH, {1:+0;-0}% against the fan's {2:0} CMH.",
                        result.TerminalTotalCmh, result.DeviationPercent.Value, fanCmh.Value));
                }
            }

            for (int i = 0; i < network.Terminals.Count; i++)
            {
                double? value = i < terminalCmh.Count ? terminalCmh[i] : null;
                if (value.HasValue)
                    tree.SetDemand(network.Terminals[i].Node, value.Value * result.ScaleFactor);
                else
                    result.MissingTerminals++;
            }

            if (result.MissingTerminals > 0)
            {
                result.Warnings.Add(result.MissingTerminals.ToString(CultureInfo.InvariantCulture)
                    + " terminals have no airflow yet (their ducts get the smallest size).");
            }

            tree.Accumulate(settings.MainShare);
            DuctSizeResult[] auto = DuctSizer.SizeTree(tree, settings);
            foreach (DuctLineSegment segment in network.Segments)
            {
                FlowNode node = tree[segment.ToNode];
                DuctSizeResult chosen = auto[segment.ToNode];
                DuctSegmentSizing row = new DuctSegmentSizing
                {
                    Segment = segment.Index,
                    Role = node.Role,
                    FlowCmh = node.Flow,
                    Auto = chosen,
                    Used = chosen,
                    Size = chosen.IsRound ? DuctSize.Round(chosen.Width) : DuctSize.Rect(chosen.Width, chosen.Height)
                };
                if (roundSegments.Contains(segment.Index) && !chosen.IsRound)
                {
                    // Sized like the flexible duct the branch feeds: the End role (user decision 14/12), so both get the same diameter.
                    row.Role = FlowRole.End;
                    DuctSizeResult round = DuctSizer.SizeRound(node.Flow * settings.FlowUnitToM3s, row.Role, settings, 0);
                    row.Fallback = row.Size;
                    row.Auto = round;
                    row.Used = round;
                    row.Size = DuctSize.Round(round.Width);
                }

                DuctSize own;
                if (manual != null && manual.TryGetValue(segment.Index, out own) && own != null)
                {
                    row.Manual = true;
                    row.Size = own;
                    row.Used = DuctSizer.Evaluate(own, node.Flow * settings.FlowUnitToM3s, row.Role, settings);
                }

                row.Warning = WarningText(row.Used, settings);
                if (node.Flow > 0)
                    result.CanApply = true;
                result.Segments.Add(row);
            }

            // The flexible duct of each leaf: the round size of the terminal's own flow, as the round ducts are sized.
            for (int i = 0; i < network.Terminals.Count; i++)
            {
                if (network.Terminals[i].Inline)
                    continue;
                double? value = i < terminalCmh.Count ? terminalCmh[i] : null;
                DuctFlexSizing flex = new DuctFlexSizing { Terminal = i };
                if (value.HasValue && value.Value > 0)
                {
                    flex.Auto = DuctSizer.SizeRound(value.Value * result.ScaleFactor * settings.FlowUnitToM3s, FlowRole.End, settings, 0)
                        .Width;
                }

                double typed;
                if (flexManual != null && flexManual.TryGetValue(i, out typed) && typed > 0)
                    flex.Manual = typed;
                result.Flexes.Add(flex);
            }

            return result;
        }

        /// <summary>Sets the size and flow data of every segment of the network (Layout draws them).</summary>
        public void ApplyTo(DuctLineNetwork network)
        {
            foreach (DuctSegmentSizing row in Segments)
            {
                network.SetSize(row.Segment, row.Size, new DuctFlowData
                {
                    CmH = row.FlowCmh,
                    PaPerM = row.Used.PaPerM,
                    Velocity = row.Used.Velocity
                }, row.Size.IsRound ? row.Fallback : null);
            }

            foreach (DuctFlexSizing flex in Flexes)
                network.SetFlexDiameter(flex.Terminal, flex.Diameter ?? 0);
        }

        private static string WarningText(DuctSizeResult used, DuctSizingSettings settings)
        {
            List<string> parts = new List<string>();
            if (used.Has(DuctSizeFlags.NoFlow))
                parts.Add("no airflow data");
            if (used.Has(DuctSizeFlags.NoFit))
                parts.Add("no size within the limits meets the target");
            if (used.Has(DuctSizeFlags.VelocityOver))
            {
                parts.Add(string.Format(CultureInfo.InvariantCulture, "v {0:0.0} m/s is over the {1:0.#} m/s cap",
                    used.Velocity, settings.MaxVelocityOf(used.Role)));
            }

            if (used.Has(DuctSizeFlags.FrictionOver))
            {
                parts.Add(string.Format(CultureInfo.InvariantCulture, "{0:0.00} Pa/m is over {1:0.##}",
                    used.PaPerM, settings.FrictionPaPerM));
            }

            if (used.Has(DuctSizeFlags.AspectOver))
            {
                parts.Add(string.Format(CultureInfo.InvariantCulture, "aspect ratio {0:0.0} is over {1:0.#} (warning only)",
                    used.Aspect, settings.AspectWarn));
            }

            if (used.Has(DuctSizeFlags.HeightAtLimit))
                parts.Add("at the maximum height");
            return string.Join("; ", parts);
        }
    }

    /// <summary>
    /// The edits of the HVACDUCTLINE sizing table (docs/SIZING_TABLE_EDIT_PLAN.md): one typed text goes to the same column of every
    /// selected row (one row when only one is selected), then the table recalculates once. A text that is not valid changes nothing.
    /// </summary>
    public static class DuctTableEdit
    {
        /// <summary>Flow: the same CMH ("800", "250 L/s") on every row; empty clears them (no airflow); other text changes nothing.</summary>
        public static TableEditResult ApplyFlow(string text, IList<int> rows, IList<double?> flows)
        {
            string t = (text ?? "").Trim();
            double cmh = 0;
            if (t.Length > 0 && !FlowText.TryTypedAirflow(t, out cmh))
                return TableEditResult.Invalid();
            TableEditResult result = new TableEditResult();
            foreach (int row in rows)
            {
                if (row < 0 || row >= flows.Count)
                {
                    result.Skipped.Add(row);
                    continue;
                }

                flows[row] = t.Length == 0 ? (double?)null : cmh;
                result.Edited.Add(row);
            }

            return result;
        }

        /// <summary>
        /// Flex D: the same diameter (250, D250, Ø250; DuctLineOptions.MinFlexDiameter to MaxFlexDiameter) on every leaf row; an inline
        /// diffuser has no flexible duct and is skipped; empty = back to the calculated diameter; other text changes nothing.
        /// </summary>
        public static TableEditResult ApplyFlexDiameter(string text, IList<int> rows, IList<bool> inline, IDictionary<int, double> flexManual)
        {
            string t = (text ?? "").Trim();
            double diameter = 0;
            if (t.Length > 0)
            {
                DuctSize size;
                if (!DuctSize.TryParseAny(t, true, out size) || !size.IsValid || !size.IsRound
                    || size.Width < DuctLineOptions.MinFlexDiameter || size.Width > DuctLineOptions.MaxFlexDiameter)
                    return TableEditResult.Invalid();
                diameter = size.Width;
            }

            TableEditResult result = new TableEditResult();
            foreach (int row in rows)
            {
                if (row < 0 || row >= inline.Count || inline[row])
                {
                    result.Skipped.Add(row);
                    continue;
                }

                if (t.Length == 0)
                    flexManual.Remove(row);
                else
                    flexManual[row] = diameter;
                result.Edited.Add(row);
            }

            return result;
        }

        /// <summary>
        /// Size: "500x300" or "D300" goes to every row as typed; a bare number ("300") is a diameter, so it goes to the round rows only
        /// (every row when the network is round) and a rectangular row is skipped; empty = back to the calculated size; other text
        /// changes nothing. roundRows: whether each segment row is round now (its size in use).
        /// </summary>
        public static TableEditResult ApplySize(string text, IList<int> rows, IList<bool> roundRows, bool roundNetwork,
            IDictionary<int, DuctSize> manual)
        {
            string t = (text ?? "").Trim();
            DuctSize shaped = null;
            DuctSize diameter = null;
            if (t.Length > 0)
            {
                DuctSize size;
                if (DuctSize.TryParseAny(t, false, out size) && size.IsValid)
                    shaped = size;
                else if (DuctSize.TryParseAny(t, true, out size) && size.IsValid && size.IsRound)
                    diameter = size;
                else
                    return TableEditResult.Invalid();
            }

            TableEditResult result = new TableEditResult();
            foreach (int row in rows)
            {
                if (row < 0 || row >= roundRows.Count)
                {
                    result.Skipped.Add(row);
                    continue;
                }

                if (t.Length == 0)
                {
                    manual.Remove(row);
                }
                else if (shaped != null)
                {
                    manual[row] = shaped;
                }
                else if (roundNetwork || roundRows[row])
                {
                    manual[row] = diameter;
                }
                else
                {
                    result.Skipped.Add(row);
                    continue;
                }

                result.Edited.Add(row);
            }

            return result;
        }
    }

    // ---- HVACDUCTCHECK (phase E): the numbers of ducts that are already drawn -------------------------------------------

    public enum DuctCheckStatus
    {
        /// <summary>Within the limits of the preset.</summary>
        Ok,
        /// <summary>Within the limits but close to one (90 % of the velocity cap or of R), or the aspect ratio is over its warning limit.</summary>
        Warning,
        /// <summary>The velocity is over the cap of the role, or (presets with R) the friction is over R.</summary>
        Over,
        /// <summary>No airflow is known for this duct.</summary>
        NoFlow
    }

    /// <summary>One drawn duct block as the check reads it.</summary>
    public sealed class DuctCheckInput
    {
        public DuctSize Size;
        /// <summary>Length in mm (the block's Distance3).</summary>
        public double LengthMm;
        /// <summary>m3/h (CMH) from HVACAI_FLOW or typed; null = unknown.</summary>
        public double? FlowCmh;
        public string Handle = "";
    }

    public sealed class DuctCheckRow
    {
        public DuctCheckInput Input;
        public DuctSizeResult Result;
        public FlowRole Role;
        public DuctCheckStatus Status;
        public string Note = "";
    }

    public static class DuctChecker
    {
        /// <summary>Velocity or friction at this share of its limit is a warning, not yet an error.</summary>
        public const double NearLimit = 0.9;

        /// <summary>
        /// Evaluates every duct against the settings' preset. The role (velocity cap) comes from the airflow: a duct that carries at
        /// least MainShare of the largest flow of the set is Main, the others are Branch (a duct end is not told from a branch).
        /// </summary>
        public static List<DuctCheckRow> Check(IList<DuctCheckInput> ducts, DuctSizingSettings settings)
        {
            double largest = 0;
            foreach (DuctCheckInput duct in ducts)
            {
                if (duct.FlowCmh.HasValue && duct.FlowCmh.Value > largest)
                    largest = duct.FlowCmh.Value;
            }

            List<DuctCheckRow> rows = new List<DuctCheckRow>();
            foreach (DuctCheckInput duct in ducts)
            {
                DuctCheckRow row = new DuctCheckRow { Input = duct };
                double flow = duct.FlowCmh.HasValue ? duct.FlowCmh.Value : 0;
                row.Role = largest > 0 && flow >= settings.MainShare * largest - 1e-9 ? FlowRole.Main : FlowRole.Branch;
                row.Result = DuctSizer.Evaluate(duct.Size, flow * settings.FlowUnitToM3s, row.Role, settings);
                Classify(row, settings);
                rows.Add(row);
            }

            return rows;
        }

        private static void Classify(DuctCheckRow row, DuctSizingSettings settings)
        {
            DuctSizeResult r = row.Result;
            if (!row.Input.FlowCmh.HasValue || row.Input.FlowCmh.Value <= 0)
            {
                row.Status = DuctCheckStatus.NoFlow;
                row.Note = "no airflow known";
                return;
            }

            List<string> notes = new List<string>();
            double cap = settings.MaxVelocityOf(row.Role);
            DuctCheckStatus status = DuctCheckStatus.Ok;
            if (r.Has(DuctSizeFlags.VelocityOver))
            {
                status = DuctCheckStatus.Over;
                notes.Add(string.Format(CultureInfo.InvariantCulture, "velocity over the {0:0.#} m/s cap", cap));
            }
            else if (r.Velocity >= NearLimit * cap)
            {
                status = DuctCheckStatus.Warning;
                notes.Add(string.Format(CultureInfo.InvariantCulture, "velocity near the {0:0.#} m/s cap", cap));
            }

            if (r.Has(DuctSizeFlags.FrictionOver))
            {
                status = DuctCheckStatus.Over;
                notes.Add(string.Format(CultureInfo.InvariantCulture, "friction over R {0:0.##} Pa/m", settings.FrictionPaPerM));
            }
            else if (settings.UseFriction && r.PaPerM >= NearLimit * settings.FrictionPaPerM && status == DuctCheckStatus.Ok)
            {
                status = DuctCheckStatus.Warning;
                notes.Add(string.Format(CultureInfo.InvariantCulture, "friction near R {0:0.##} Pa/m", settings.FrictionPaPerM));
            }

            if (r.Has(DuctSizeFlags.AspectOver))
            {
                if (status == DuctCheckStatus.Ok)
                    status = DuctCheckStatus.Warning;
                notes.Add(string.Format(CultureInfo.InvariantCulture, "aspect ratio {0:0.0} over {1:0.#}", r.Aspect, settings.AspectWarn));
            }

            row.Status = status;
            row.Note = string.Join("; ", notes);
        }

        public static string StatusText(DuctCheckStatus status)
        {
            switch (status)
            {
                case DuctCheckStatus.Over: return "OVER";
                case DuctCheckStatus.Warning: return "warning";
                case DuctCheckStatus.NoFlow: return "no flow";
                default: return "ok";
            }
        }

        /// <summary>"600x300  3.0 m  3600 CMH  4.2 m/s  0.55 Pa/m  ok" (a note after it when there is one).</summary>
        public static string Line(DuctCheckRow row)
        {
            string flow = row.Input.FlowCmh.HasValue
                ? row.Input.FlowCmh.Value.ToString("0", CultureInfo.InvariantCulture) + " CMH"
                : "- CMH";
            string numbers = row.Status == DuctCheckStatus.NoFlow
                ? "- m/s  - Pa/m"
                : string.Format(CultureInfo.InvariantCulture, "{0:0.0} m/s  {1:0.00} Pa/m", row.Result.Velocity, row.Result.PaPerM);
            return string.Format(CultureInfo.InvariantCulture, "{0}  {1:0.0} m  {2}  {3}  {4}{5}",
                row.Input.Size.Label, row.Input.LengthMm / 1000.0, flow, numbers, StatusText(row.Status),
                row.Note.Length > 0 ? " (" + row.Note + ")" : "");
        }

        public static int Count(IEnumerable<DuctCheckRow> rows, DuctCheckStatus status)
        {
            int n = 0;
            foreach (DuctCheckRow row in rows)
            {
                if (row.Status == status)
                    n++;
            }

            return n;
        }
    }
}
