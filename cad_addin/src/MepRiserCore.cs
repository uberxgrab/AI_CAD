using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Sizing;

namespace HvacAiCadAddin.Risers
{
    // AutoCAD-free core of HVACMEPRISER (docs/MEP_RISER_PLAN.md, step R1): the floors of a riser, the demand added up from
    // the farthest floor to the source, the size of every segment (the existing duct, water and drain sizing cores do the
    // maths), the layout of a supply + return pair in a shaft with a fit check, and the overlap check against drawn
    // risers. Nothing here knows about a drawing. Units: mm; ducts in CMH; water in kW (or LPM); drain in kW.
    //
    // Floors are listed from the farthest floor to the source. The segment of floor k is the riser between floor k and the
    // next floor toward the source (the last one runs to the source); it carries the demand of floors 0..k and is as long as
    // floor k is high. Every segment is sized as a main (the riser is a trunk, not a branch).

    public enum RiserSystem
    {
        Duct,
        ChilledWater,
        CondenserWater,
        HotWater,
        Drain,
        Refrigerant
    }

    public static class RiserGaps
    {
        /// <summary>
        /// The block REC-UP puts its base point this far (diagonally) from the duct's fixed corner: the base is 100 mm beyond the corner
        /// along the side that Distance2 grows and 100 mm back along the side that Distance1 grows (probed 02/12: fixed corner (-100, 100),
        /// the duct grows toward -X by Distance2 and toward -Y by Distance1). So the base point is not a corner of the duct.
        /// </summary>
        public const double DuctCornerOffset = 100;

        /// <summary>Clear distance from the two near shaft walls to the first riser (user decision 02/12): 50 mm, 100 mm for water.</summary>
        public static double WallOf(RiserSystem system)
        {
            switch (system)
            {
                case RiserSystem.Duct: return 50;
                case RiserSystem.Drain: return 50;
                case RiserSystem.Refrigerant: return 50;
                default: return 100;
            }
        }

        /// <summary>Clear gap, edge to edge, between two risers of a system (user decision 02/12).</summary>
        public static double Of(RiserSystem system)
        {
            switch (system)
            {
                case RiserSystem.Duct: return 50;
                case RiserSystem.Drain: return 50;
                case RiserSystem.Refrigerant: return 0;
                default: return 100;
            }
        }
    }

    // ---- floors and sizing -------------------------------------------------------------------------------------------------

    public sealed class MepRiserFloor
    {
        public string Name = "";
        /// <summary>Floor height in mm (default 3600, editable per floor).</summary>
        public double HeightMm = MepRiserFloors.DefaultHeightMm;
        /// <summary>CMH (duct), kW or LPM (water), kW of indoor units (drain); null = not known yet (counts as 0).</summary>
        public double? Demand;
        /// <summary>Water only: Demand is in LPM instead of kW.</summary>
        public bool DemandIsLpm;
        /// <summary>Drain only: indoor units on the floor. 0 with a demand counts as one unit.</summary>
        public int Units;
    }

    public static class MepRiserFloors
    {
        public const double DefaultHeightMm = 3600;

        /// <summary>One floor per name, the farthest first, all at the default height (or the given one).</summary>
        public static List<MepRiserFloor> Create(IList<string> names, double heightMm)
        {
            List<MepRiserFloor> floors = new List<MepRiserFloor>();
            foreach (string name in names)
                floors.Add(new MepRiserFloor { Name = name, HeightMm = heightMm });
            return floors;
        }

        public static List<MepRiserFloor> Create(IList<string> names)
        {
            return Create(names, DefaultHeightMm);
        }

        /// <summary>The height used for a floor: a height that is not a positive number falls back to the default.</summary>
        public static double EffectiveHeight(MepRiserFloor floor)
        {
            double h = floor.HeightMm;
            return h > 0 && !double.IsNaN(h) && !double.IsInfinity(h) ? h : DefaultHeightMm;
        }

        public static double TotalLength(IList<MepRiserFloor> floors)
        {
            double total = 0;
            foreach (MepRiserFloor floor in floors)
                total += EffectiveHeight(floor);
            return total;
        }

        /// <summary>Texts for floors the sizing would have to guess about.</summary>
        public static List<string> Validate(IList<MepRiserFloor> floors)
        {
            List<string> warnings = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < floors.Count; i++)
            {
                MepRiserFloor floor = floors[i];
                string name = Label(floors, i);
                if (!seen.Add(name))
                    warnings.Add("Tên tầng \"" + name + "\" bị dùng hai lần.");
                if (!(floor.HeightMm > 0) || double.IsInfinity(floor.HeightMm))
                    warnings.Add("Tầng " + name + ": chiều cao không hợp lệ, dùng " + Num(DefaultHeightMm) + " mm.");
                if (floor.Demand.HasValue && (floor.Demand.Value < 0 || double.IsNaN(floor.Demand.Value)))
                    warnings.Add("Tầng " + name + ": nhu cầu âm, tính bằng 0.");
            }

            return warnings;
        }

        internal static string Label(IList<MepRiserFloor> floors, int index)
        {
            string name = floors[index].Name;
            return string.IsNullOrWhiteSpace(name) ? (index + 1).ToString(CultureInfo.InvariantCulture) : name.Trim();
        }

        internal static double Demand(MepRiserFloor floor)
        {
            double d = floor.Demand ?? 0;
            return d > 0 && !double.IsInfinity(d) ? d : 0;
        }

        internal static string Num(double value)
        {
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }

        /// <summary>A chain of nodes 0..n-1 (floors) and n (the source, the root): the segment of node k is the edge k - (k + 1).</summary>
        internal static FlowTree Chain(int floors)
        {
            List<KeyValuePair<int, int>> edges = new List<KeyValuePair<int, int>>();
            for (int k = 0; k < floors; k++)
                edges.Add(new KeyValuePair<int, int>(k, k + 1));
            return FlowTree.Build(floors + 1, edges, floors);
        }
    }

    /// <summary>What an HVACMEPRISER run raises.</summary>
    public enum MepRiserKind
    {
        Duct,
        Water,
        Drain
    }

    /// <summary>The editable columns of the HVACMEPRISER table.</summary>
    public enum MepRiserColumn
    {
        Height,
        Demand,
        /// <summary>Indoor units of a floor (drain risers only).</summary>
        Units,
        /// <summary>The size of one riser (or of a supply + return pair), by owner spec.</summary>
        Size
    }

    /// <summary>
    /// The edits of the HVACMEPRISER table without the form (docs/SIZING_TABLE_EDIT_PLAN.md): one typed text goes to the cells of one
    /// column on several floors at once. A text that is not valid changes nothing; empty goes back to the calculated value where the
    /// column has one (Demand: no demand; Size: the calculated size); a floor out of range is skipped.
    /// </summary>
    public static class MepRiserTableEdit
    {
        public const double LpmToM3h = 0.06;

        /// <summary>The key of a typed size: owner spec index and floor index.</summary>
        public static string OverrideKey(int owner, int floor)
        {
            return owner.ToString(CultureInfo.InvariantCulture) + ":" + floor.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>A demand typed in the table or the test settings: airflow for a duct; kW ("15", "15 kW") or LPM ("300 LPM") otherwise.</summary>
        public static bool TryParseDemand(MepRiserKind kind, string text, out double value, out bool isLpm)
        {
            value = 0;
            isLpm = false;
            string t = (text ?? "").Trim();
            if (t.Length == 0)
                return false;
            if (kind == MepRiserKind.Duct)
                return FlowText.TryTypedAirflow(t, out value);
            foreach (FlowReading reading in FlowText.FindAll(t))
            {
                if (reading.Kind == FlowReadingKind.Kw)
                {
                    value = reading.Value;
                    return true;
                }

                if (!reading.IsAir)
                {
                    value = Math.Round(reading.Value / LpmToM3h, 6);
                    isLpm = true;
                    return true;
                }
            }

            double number;
            if (double.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number) && number >= 0)
            {
                value = number;
                return true;
            }

            return false;
        }

        /// <summary>Whether a typed size is one the sizing takes (the checks of MepRiserOperation's overrides): 500x400, DN80, D34.</summary>
        public static bool IsSize(MepRiserKind kind, string text)
        {
            string t = (text ?? "").Trim();
            if (t.Length == 0)
                return false;
            if (kind == MepRiserKind.Duct)
            {
                DuctSize size;
                return DuctSize.TryParseAny(t, false, out size) && !size.IsRound && size.IsValid;
            }

            if (kind == MepRiserKind.Water)
            {
                StringBuilder digits = new StringBuilder();
                foreach (char c in t)
                {
                    if (char.IsDigit(c))
                        digits.Append(c);
                }

                int dn;
                return int.TryParse(digits.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out dn) && WaterPipeTable.Find(dn) != null;
            }

            int drain;
            return DrainSizing.TryParseSize(t, out drain);
        }

        /// <summary>
        /// Sets the cells of one column on the given floors (rows) to the typed text. owner: the owner spec of a Size column; overrides:
        /// the typed sizes by OverrideKey. The floors edited are listed in order (the form marks a typed demand's source).
        /// </summary>
        public static TableEditResult Apply(MepRiserKind kind, MepRiserColumn column, string text, IList<MepRiserFloor> floors,
            IList<int> rows, int owner, IDictionary<string, string> overrides)
        {
            string t = (text ?? "").Trim();
            double number = 0;
            bool lpm = false;
            int units = 0;
            switch (column)
            {
                case MepRiserColumn.Height:
                    if (!(double.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number) && number > 0
                        && !double.IsInfinity(number)))
                        return TableEditResult.Invalid();
                    break;
                case MepRiserColumn.Demand:
                    if (t.Length > 0 && !TryParseDemand(kind, t, out number, out lpm))
                        return TableEditResult.Invalid();
                    break;
                case MepRiserColumn.Units:
                    if (kind != MepRiserKind.Drain || !int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out units) || units < 0)
                        return TableEditResult.Invalid();
                    break;
                default:
                    if (t.Length > 0 && !IsSize(kind, t))
                        return TableEditResult.Invalid();
                    break;
            }

            TableEditResult result = new TableEditResult();
            foreach (int row in rows)
            {
                if (row < 0 || row >= floors.Count)
                {
                    result.Skipped.Add(row);
                    continue;
                }

                MepRiserFloor floor = floors[row];
                switch (column)
                {
                    case MepRiserColumn.Height:
                        floor.HeightMm = number;
                        break;
                    case MepRiserColumn.Demand:
                        if (t.Length == 0)
                        {
                            floor.Demand = null;
                        }
                        else
                        {
                            floor.Demand = number;
                            floor.DemandIsLpm = lpm;
                        }

                        break;
                    case MepRiserColumn.Units:
                        floor.Units = units;
                        break;
                    default:
                        if (t.Length == 0)
                            overrides.Remove(OverrideKey(owner, row));
                        else
                            overrides[OverrideKey(owner, row)] = t;
                        break;
                }

                result.Edited.Add(row);
            }

            return result;
        }
    }

    public sealed class MepRiserSegment
    {
        public int Floor;
        public string FloorName = "";
        public double LengthMm;
        /// <summary>The demand of this floor alone and added up from the farthest floor (CMH, or kW for water and drain).</summary>
        public double Demand;
        public double Cumulative;
        /// <summary>Water: the cumulative design flow in LPM (after the thermal factor and diversity).</summary>
        public double CumulativeLpm;
        public int CumulativeUnits;
        /// <summary>"600x300", "Ø315", "DN80" or "D34".</summary>
        public string SizeText = "";
        public bool IsCircle;
        /// <summary>Plan footprint: a rectangle Width x Depth, or a circle of Diameter (the outside diameter).</summary>
        public double Width;
        public double Depth;
        public double Diameter;
        public DuctSizeResult Duct;
        public WaterSizeResult Water;
        /// <summary>Drain size (D34 = 34), 0 for the other systems.</summary>
        public int DrainSize;
        /// <summary>Empty when there is nothing to say.</summary>
        public string Warning = "";
    }

    public sealed class MepRiserSizing
    {
        public MepRiserSizing(RiserSystem system)
        {
            System = system;
        }

        public RiserSystem System { get; private set; }
        /// <summary>One per floor, the farthest first.</summary>
        public readonly List<MepRiserSegment> Segments = new List<MepRiserSegment>();
        public readonly List<string> Warnings = new List<string>();
        public double TotalLengthMm;

        /// <summary>The footprint of the biggest segment (the one the fit check uses): the biggest side of each kind over the segments.</summary>
        public RiserFootprint LargestFootprint(string name)
        {
            double width = 0;
            double depth = 0;
            double diameter = 0;
            bool allCircles = Segments.Count > 0;
            foreach (MepRiserSegment segment in Segments)
            {
                if (!segment.IsCircle)
                    allCircles = false;
                width = Math.Max(width, segment.IsCircle ? segment.Diameter : segment.Width);
                depth = Math.Max(depth, segment.IsCircle ? segment.Diameter : segment.Depth);
                diameter = Math.Max(diameter, segment.Diameter);
            }

            return allCircles ? RiserFootprint.Circle(name, diameter) : RiserFootprint.Rect(name, width, depth);
        }
    }

    public static class MepRiserSizer
    {
        /// <summary>
        /// Duct riser (airflow per floor in CMH, or the unit the settings' FlowUnitToM3s names). The settings carry the preset,
        /// the limits and the shaft cap (see MepRiserLayout.ApplyDuctCap). Heights are kept from the source down when they work.
        /// </summary>
        public static MepRiserSizing SizeDuct(IList<MepRiserFloor> floors, DuctSizingSettings settings)
        {
            MepRiserSizing sizing = Begin(RiserSystem.Duct, floors);
            if (floors.Count == 0)
                return sizing;

            FlowTree tree = MepRiserFloors.Chain(floors.Count);
            for (int k = 0; k < floors.Count; k++)
                tree.SetDemand(k, MepRiserFloors.Demand(floors[k]));
            tree.Accumulate(0);   // every flow is at least 0 % of the root flow: all segments are mains
            DuctSizeResult[] sized = DuctSizer.SizeTree(tree, settings);

            for (int k = 0; k < floors.Count; k++)
            {
                DuctSizeResult r = sized[k];
                MepRiserSegment segment = NewSegment(sizing, floors, k, tree[k].Flow);
                segment.Duct = r;
                segment.IsCircle = r.IsRound;
                segment.Width = r.Width;
                segment.Depth = r.Height;
                segment.Diameter = r.IsRound ? r.Width : 0;
                segment.SizeText = r.IsRound
                    ? "Ø" + MepRiserFloors.Num(r.Width)
                    : MepRiserFloors.Num(r.Width) + "x" + MepRiserFloors.Num(r.Height);
                List<string> parts = new List<string>();
                if (r.Has(DuctSizeFlags.NoFit))
                    parts.Add("không có cỡ nào trong giới hạn đáp ứng được lưu lượng");
                if (r.Has(DuctSizeFlags.VelocityOver))
                {
                    parts.Add(string.Format(CultureInfo.InvariantCulture, "vận tốc {0:0.0} m/s vượt mức {1:0.#} m/s",
                        r.Velocity, settings.MaxVelocityOf(r.Role)));
                }

                if (r.Has(DuctSizeFlags.FrictionOver))
                    parts.Add(string.Format(CultureInfo.InvariantCulture, "tổn áp {0:0.00} Pa/m vượt {1:0.##}", r.PaPerM, settings.FrictionPaPerM));
                if (r.Has(DuctSizeFlags.AspectOver))
                {
                    parts.Add(string.Format(CultureInfo.InvariantCulture, "tỷ lệ cạnh {0:0.0} vượt {1:0.#} (chỉ cảnh báo)",
                        r.Aspect, settings.AspectWarn));
                }

                if (r.Has(DuctSizeFlags.HeightAtLimit))
                    parts.Add("chiều cao đang ở mức tối đa");
                Finish(sizing, floors, segment, parts);
            }

            return sizing;
        }

        /// <summary>
        /// Water riser (kW per floor, or LPM when the floor says so; LPM is the real water flow, so it is turned back into the kW
        /// the settings' thermal factor and diversity would make of it). DN and the outside diameter come from WaterPipeTable.
        /// </summary>
        public static MepRiserSizing SizeWater(IList<MepRiserFloor> floors, WaterSizingSettings settings)
        {
            MepRiserSizing sizing = Begin(settings.Service == WaterService.Condenser ? RiserSystem.CondenserWater : RiserSystem.ChilledWater, floors);
            if (floors.Count == 0)
                return sizing;

            double flowPerKw = settings.ThermalFactor * settings.Diversity * WaterSizer.M3hPerKw(settings);
            FlowTree tree = MepRiserFloors.Chain(floors.Count);
            for (int k = 0; k < floors.Count; k++)
            {
                double demand = MepRiserFloors.Demand(floors[k]);
                double kw = floors[k].DemandIsLpm ? (flowPerKw > 0 ? demand * 0.06 / flowPerKw : 0) : demand;
                tree.SetDemand(k, kw);
            }

            WaterSizeResult[] sized = WaterSizer.SizeTree(tree, settings);
            for (int k = 0; k < floors.Count; k++)
            {
                WaterSizeResult r = sized[k];
                MepRiserSegment segment = NewSegment(sizing, floors, k, tree[k].Flow);
                WaterPipeSize pipe = WaterPipeTable.Find(r.Dn);
                segment.Water = r;
                segment.CumulativeLpm = r.FlowM3h / 0.06;
                segment.IsCircle = true;
                segment.Diameter = pipe.OuterMm;
                segment.Width = pipe.OuterMm;
                segment.Depth = pipe.OuterMm;
                segment.SizeText = "DN" + r.Dn.ToString(CultureInfo.InvariantCulture);
                List<string> parts = new List<string>();
                if (r.Flags.HasFlag(WaterFlags.NoFit))
                    parts.Add("lưu lượng vượt cỡ ống lớn nhất DN" + WaterPipeTable.Sizes[WaterPipeTable.Sizes.Count - 1].Dn);
                if (r.Flags.HasFlag(WaterFlags.VelocityOver))
                {
                    parts.Add(string.Format(CultureInfo.InvariantCulture, "vận tốc {0:0.0} m/s vượt mức {1:0.#} m/s",
                        r.Velocity, r.MaxVelocity));
                }

                if (r.Flags.HasFlag(WaterFlags.FrictionOver))
                    parts.Add(string.Format(CultureInfo.InvariantCulture, "tổn áp {0:0} Pa/m vượt {1:0}", r.PaPerM, settings.LargeMaxPaPerM));
                Finish(sizing, floors, segment, parts);
            }

            return sizing;
        }

        /// <summary>Drain riser sized by the kW of the indoor units, with the HVACDRAIN table (DrainSizing); never smaller toward the source.</summary>
        public static MepRiserSizing SizeDrain(IList<MepRiserFloor> floors, DrainSlope slope, double factor)
        {
            MepRiserSizing sizing = Begin(RiserSystem.Drain, floors);
            double kw = 0;
            int units = 0;
            int previous = 0;
            for (int k = 0; k < floors.Count; k++)
            {
                double own = MepRiserFloors.Demand(floors[k]);
                int ownUnits = floors[k].Units > 0 ? floors[k].Units : (own > 0 ? 1 : 0);
                kw += own;
                units += ownUnits;
                bool extrapolated;
                int size = Math.Max(previous, DrainSizing.TableSize(units, kw, slope, factor, out extrapolated));
                previous = size;

                MepRiserSegment segment = NewSegment(sizing, floors, k, kw);
                segment.CumulativeUnits = units;
                segment.DrainSize = size;
                segment.IsCircle = true;
                segment.Diameter = size;
                segment.Width = size;
                segment.Depth = size;
                segment.SizeText = DrainSizing.SizeText(size);
                List<string> parts = new List<string>();
                if (DrainSizing.IsExtrapolatedSize(size))
                    parts.Add(DrainSizing.SizeText(size) + " là cỡ ngoại suy, Daikin Si39 không xác nhận");
                Finish(sizing, floors, segment, parts);
            }

            return sizing;
        }

        private static MepRiserSizing Begin(RiserSystem system, IList<MepRiserFloor> floors)
        {
            MepRiserSizing sizing = new MepRiserSizing(system);
            sizing.Warnings.AddRange(MepRiserFloors.Validate(floors));
            sizing.TotalLengthMm = MepRiserFloors.TotalLength(floors);
            if (floors.Count == 0)
                sizing.Warnings.Add("Chưa có tầng nào.");
            return sizing;
        }

        private static MepRiserSegment NewSegment(MepRiserSizing sizing, IList<MepRiserFloor> floors, int k, double cumulative)
        {
            MepRiserSegment segment = new MepRiserSegment
            {
                Floor = k,
                FloorName = MepRiserFloors.Label(floors, k),
                LengthMm = MepRiserFloors.EffectiveHeight(floors[k]),
                Demand = MepRiserFloors.Demand(floors[k]),
                Cumulative = cumulative
            };
            sizing.Segments.Add(segment);
            return segment;
        }

        private static void Finish(MepRiserSizing sizing, IList<MepRiserFloor> floors, MepRiserSegment segment, List<string> parts)
        {
            if (segment.Cumulative <= 0)
                parts.Insert(0, "chưa có nhu cầu từ các tầng xa hơn, dùng cỡ nhỏ nhất");
            segment.Warning = string.Join("; ", parts);
            if (segment.Warning.Length > 0)
                sizing.Warnings.Add("Tầng " + segment.FloorName + ": " + segment.Warning + ".");
        }
    }

    // ---- shaft, layout and fit ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A shaft rectangle in its own frame: the origin is the inner corner, u (Width) runs along AngleDeg from world X and v (Depth)
    /// is u turned 90 degrees (turned -90 when FlipV). The risers are placed at the corner and grow into the shaft.
    /// </summary>
    public sealed class RiserShaft
    {
        public double OriginX;
        public double OriginY;
        public double AngleDeg;
        public bool FlipV;
        public double Width;
        public double Depth;

        /// <summary>No size limit: the point the user picks and the direction only.</summary>
        public static RiserShaft Open(double x, double y, double angleDeg, bool flipV)
        {
            return new RiserShaft
            {
                OriginX = x, OriginY = y, AngleDeg = angleDeg, FlipV = flipV,
                Width = double.PositiveInfinity, Depth = double.PositiveInfinity
            };
        }

        public bool IsOpen { get { return double.IsPositiveInfinity(Width) && double.IsPositiveInfinity(Depth); } }

        public void ToWorld(double u, double v, out double x, out double y)
        {
            double a = AngleDeg * Math.PI / 180.0;
            double ux = Math.Cos(a);
            double uy = Math.Sin(a);
            double sign = FlipV ? -1.0 : 1.0;
            x = OriginX + u * ux - sign * v * uy;
            y = OriginY + u * uy + sign * v * ux;
        }
    }

    /// <summary>A riser's plan shape: a rectangle (Width along the shaft's u, Depth along v) or a circle of Diameter.</summary>
    public sealed class RiserFootprint
    {
        public string Name = "";
        public bool IsCircle;
        public double CenterX;
        public double CenterY;
        public double Width;
        public double Depth;
        public double Diameter;
        /// <summary>Direction of the rectangle's Width side, degrees from world X.</summary>
        public double AngleDeg;

        public static RiserFootprint Rect(string name, double width, double depth)
        {
            return new RiserFootprint { Name = name, Width = width, Depth = depth };
        }

        public static RiserFootprint Circle(string name, double diameter)
        {
            return new RiserFootprint { Name = name, IsCircle = true, Diameter = diameter, Width = diameter, Depth = diameter };
        }
    }

    public sealed class RiserPlacement
    {
        /// <summary>The placed footprint (centre and direction in world coordinates).</summary>
        public RiserFootprint Footprint;
        /// <summary>True when a rectangle's Width and Depth were swapped to make it fit.</summary>
        public bool Swapped;
        /// <summary>Centre in the shaft frame.</summary>
        public double LocalU;
        public double LocalV;
        /// <summary>
        /// The point the block is inserted at, in the shaft frame and in world coordinates: for a rectangular duct the rectangle's near
        /// corner moved by (-100, +100) (the block's own diagonal offset, see RiserGaps.DuctCornerOffset), the centre of a circle.
        /// </summary>
        public double BaseU;
        public double BaseV;
        public double BaseX;
        public double BaseY;
    }

    public sealed class RiserFit
    {
        public bool Fits;
        public string Reason = "";
        public readonly List<RiserPlacement> Placements = new List<RiserPlacement>();
        /// <summary>Room the placements need in the shaft frame (including the wall clearance), mm.</summary>
        public double NeededWidth;
        public double NeededDepth;
        /// <summary>True when the pair stands along the shaft's width, false along its depth.</summary>
        public bool AlongWidth;
    }

    /// <summary>The longest and shortest side a shaft leaves a duct (see MepRiserLayout.DuctCap).</summary>
    public sealed class DuctSideCap
    {
        /// <summary>Limit of the long side (the sizer's width), mm; a multiple of 50.</summary>
        public double MaxWidth;
        /// <summary>Limit of the short side (the sizer's height), mm; a multiple of 50.</summary>
        public double MaxHeight;
        /// <summary>The shaft is too small for even a smallest duct: empty when it is not.</summary>
        public string Warning = "";
    }

    public static class MepRiserLayout
    {
        private const double Tol = 1e-6;
        private const int MaxItems = 6;

        /// <summary>
        /// HVACRISER c-sec option: the gas and liquid pipes of one floor as two circles of their outside diameters on one centre line along
        /// world X (gas on the left), touching (RiserGaps.Of(Refrigerant) = 0 mm edge to edge), the pair centred on (cx, cy). The 50 mm wall
        /// clearance (RiserGaps.WallOf) applies when a shaft outline places the pair, not here: the picked point is the shaft centre.
        /// </summary>
        public static void RefrigPair(double gasOd, double liquidOd, double cx, double cy, out double gasX, out double liquidX)
        {
            double gap = RiserGaps.Of(RiserSystem.Refrigerant);
            double left = cx - (gasOd + gap + liquidOd) / 2.0;
            gasX = left + gasOd / 2.0;
            liquidX = left + gasOd + gap + liquidOd / 2.0;
        }

        /// <summary>
        /// The sides a shaft leaves each of count ducts (1 = one riser, 2 = a pair): the shaft less the 50 mm wall clearance from the
        /// two near walls, a pair sharing one axis with the 50 mm gap. Of the two ways to stand the pair the one that leaves the bigger
        /// section is taken. Both sides are rounded down to the 50 mm grid.
        /// </summary>
        public static DuctSideCap DuctCap(RiserShaft shaft, int count)
        {
            DuctSideCap cap = new DuctSideCap { MaxWidth = double.PositiveInfinity, MaxHeight = double.PositiveInfinity };
            if (shaft == null || shaft.IsOpen)
                return cap;

            double wallClear = RiserGaps.WallOf(RiserSystem.Duct);
            double a = shaft.Width - wallClear;
            double b = shaft.Depth - wallClear;
            double longSide = Math.Max(a, b);
            double shortSide = Math.Min(a, b);
            double gap = RiserGaps.Of(RiserSystem.Duct);
            double width = longSide;
            double height = shortSide;
            if (count > 1)
            {
                double acrossShort = longSide * ((shortSide - gap * (count - 1)) / count);
                double acrossLong = ((longSide - gap * (count - 1)) / count) * shortSide;
                if (acrossShort >= acrossLong)
                    height = (shortSide - gap * (count - 1)) / count;
                else
                    width = (longSide - gap * (count - 1)) / count;
            }

            // The sizer's width is the long side of a duct and its height the short side, so the limits are the larger and the smaller
            // of the two room sides (a pair standing along the long wall leaves each duct a cell that is shorter along the wall).
            cap.MaxWidth = Math.Floor(Math.Max(width, height) / 50.0 + 1e-9) * 50.0;
            cap.MaxHeight = Math.Floor(Math.Min(width, height) / 50.0 + 1e-9) * 50.0;
            if (cap.MaxHeight < 50 || cap.MaxWidth < 50)
            {
                cap.MaxWidth = Math.Max(cap.MaxWidth, 0);
                cap.MaxHeight = Math.Max(cap.MaxHeight, 0);
                cap.Warning = "Hố kỹ thuật quá nhỏ cho " + (count > 1 ? "cặp ống gió đứng" : "ống gió đứng") + ".";
            }

            return cap;
        }

        /// <summary>
        /// Lowers the settings' MaxWidth / MaxHeight to the shaft's cap (a limit the user already set is kept when it is tighter), never
        /// below the smallest size so the sizer still works; Fit then tells whether the result stands in the shaft.
        /// </summary>
        public static DuctSideCap ApplyDuctCap(DuctSizingSettings settings, RiserShaft shaft, int count)
        {
            DuctSideCap cap = DuctCap(shaft, count);
            if (!double.IsPositiveInfinity(cap.MaxHeight))
            {
                double h = Math.Max(cap.MaxHeight, DuctSizer.StepUp(settings.MinSize, settings.SizeStep));
                settings.MaxHeight = settings.MaxHeight.HasValue ? Math.Min(settings.MaxHeight.Value, h) : h;
                double w = Math.Max(cap.MaxWidth, settings.MaxHeight.Value);
                settings.MaxWidth = settings.MaxWidth.HasValue ? Math.Min(settings.MaxWidth.Value, w) : w;
            }

            return cap;
        }

        /// <summary>
        /// Places the footprints (a supply + return pair, or one riser) in the shaft: side by side along the width or the depth, each
        /// rectangle turned either way, the arrangement with the smallest bounding box that fits. Gaps are RiserGaps.Of(system) edge
        /// to edge unless gapOverride is given; the clearance to the two near walls is RiserGaps.WallOf (50 mm, 100 mm for water)
        /// unless wallOverride is given. A rectangular duct's base point (where REC-UP is inserted) is the duct's near corner moved by
        /// the block's own diagonal offset: 100 mm back along the width (u) and 100 mm in along the depth (v). A null shaft places the risers at the origin and always fits. When
        /// nothing fits, Fits is false with a reason and the placements are the closest arrangement.
        /// </summary>
        public static RiserFit Place(RiserSystem system, IList<RiserFootprint> items, RiserShaft shaft,
            double? gapOverride, double? wallOverride)
        {
            if (items == null || items.Count == 0 || items.Count > MaxItems)
                throw new ArgumentException("Cần từ 1 đến " + MaxItems + " ống đứng.", "items");

            RiserShaft frame = shaft ?? RiserShaft.Open(0, 0, 0, false);
            double gap = gapOverride ?? RiserGaps.Of(system);
            double wall = wallOverride ?? RiserGaps.WallOf(system);
            bool open = frame.IsOpen;
            bool invalid = !open && !(frame.Width > 0 && frame.Depth > 0);

            int m = items.Count;
            double bestScore = double.MaxValue;
            double bestOverflow = double.MaxValue;
            double[] bestU = null;
            double[] bestV = null;
            double[] bestDu = null;
            double[] bestDv = null;
            bool[] bestSwap = null;
            bool bestAlongU = true;
            double bestExtU = 0;
            double bestExtV = 0;
            bool anyFits = false;

            for (int axis = 0; axis < 2; axis++)
            {
                bool alongU = axis == 0;
                for (int mask = 0; mask < (1 << m); mask++)
                {
                    bool skip = false;
                    for (int i = 0; i < m; i++)
                    {
                        if ((mask & (1 << i)) != 0 && (items[i].IsCircle || items[i].Width == items[i].Depth))
                            skip = true;
                    }

                    if (skip)
                        continue;

                    double[] du = new double[m];
                    double[] dv = new double[m];
                    double[] minU = new double[m];
                    double[] minV = new double[m];
                    bool[] swap = new bool[m];
                    double along = wall;
                    double cross = 0;
                    for (int i = 0; i < m; i++)
                    {
                        swap[i] = (mask & (1 << i)) != 0;
                        du[i] = swap[i] ? items[i].Depth : items[i].Width;
                        dv[i] = swap[i] ? items[i].Width : items[i].Depth;
                        double length = alongU ? du[i] : dv[i];
                        double across = alongU ? dv[i] : du[i];
                        if (alongU)
                        {
                            minU[i] = along;
                            minV[i] = wall;
                        }
                        else
                        {
                            minV[i] = along;
                            minU[i] = wall;
                        }

                        along += length + gap;
                        cross = Math.Max(cross, across);
                    }

                    along -= gap;
                    double extU = alongU ? along : wall + cross;
                    double extV = alongU ? wall + cross : along;
                    bool fits = !invalid && (open || (extU <= frame.Width + Tol && extV <= frame.Depth + Tol));
                    double overflow = open ? 0 : Math.Max(0, extU - frame.Width) + Math.Max(0, extV - frame.Depth);
                    double score = extU * extV;
                    bool better;
                    if (open)
                        better = bestU == null;
                    else if (fits)
                        better = !anyFits || score < bestScore - Tol;
                    else
                        better = !anyFits && (bestU == null || overflow < bestOverflow - Tol);
                    if (!better)
                        continue;

                    if (fits)
                        anyFits = true;
                    bestScore = score;
                    bestOverflow = overflow;
                    bestU = minU;
                    bestV = minV;
                    bestDu = du;
                    bestDv = dv;
                    bestSwap = swap;
                    bestAlongU = alongU;
                    bestExtU = extU;
                    bestExtV = extV;
                }
            }

            RiserFit fit = new RiserFit { Fits = anyFits, AlongWidth = bestAlongU, NeededWidth = bestExtU, NeededDepth = bestExtV };
            for (int i = 0; i < m; i++)
            {
                RiserFootprint src = items[i];
                double cu = bestU[i] + bestDu[i] / 2.0;
                double cv = bestV[i] + bestDv[i] / 2.0;
                RiserFootprint placed = new RiserFootprint
                {
                    Name = src.Name,
                    IsCircle = src.IsCircle,
                    Width = bestDu[i],
                    Depth = bestDv[i],
                    Diameter = src.Diameter,
                    AngleDeg = frame.AngleDeg
                };
                frame.ToWorld(cu, cv, out placed.CenterX, out placed.CenterY);
                RiserPlacement placement = new RiserPlacement
                {
                    Footprint = placed,
                    Swapped = bestSwap[i],
                    LocalU = cu,
                    LocalV = cv,
                    BaseU = cu,
                    BaseV = cv
                };
                if (system == RiserSystem.Duct && !src.IsCircle)
                {
                    placement.BaseU = bestU[i] - RiserGaps.DuctCornerOffset;
                    placement.BaseV = bestV[i] + RiserGaps.DuctCornerOffset;
                }

                frame.ToWorld(placement.BaseU, placement.BaseV, out placement.BaseX, out placement.BaseY);
                fit.Placements.Add(placement);
            }

            if (invalid)
                fit.Reason = "Kích thước hố kỹ thuật không hợp lệ.";
            else if (open)
                fit.Reason = "Không giới hạn hố kỹ thuật: không kiểm tra vừa / không vừa.";
            else if (anyFits)
                fit.Reason = "Vừa hố kỹ thuật: cần " + Mm(bestExtU) + " x " + Mm(bestExtV) + " mm trong " + Mm(frame.Width) + " x " + Mm(frame.Depth) + " mm.";
            else
            {
                fit.Reason = (m > 1 ? "Cặp ống đứng" : "Ống đứng") + " không vừa hố kỹ thuật: cần " + Mm(bestExtU) + " x " + Mm(bestExtV)
                    + " mm (gồm " + Mm(wall) + " mm cách tường, " + Mm(gap) + " mm giữa các ống), hố chỉ có " + Mm(frame.Width) + " x " + Mm(frame.Depth) + " mm.";
            }

            return fit;
        }

        private static string Mm(double value)
        {
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    // ---- overlap with drawn risers -----------------------------------------------------------------------------------------

    public static class RiserOverlap
    {
        private const double Tol = 1e-6;

        /// <summary>True when the two footprints share area (touching edges, as a refrigerant pair does, is not an overlap).</summary>
        public static bool Intersects(RiserFootprint a, RiserFootprint b)
        {
            if (a.IsCircle && b.IsCircle)
            {
                double d = Math.Sqrt((a.CenterX - b.CenterX) * (a.CenterX - b.CenterX) + (a.CenterY - b.CenterY) * (a.CenterY - b.CenterY));
                return d < a.Diameter / 2.0 + b.Diameter / 2.0 - Tol;
            }

            if (a.IsCircle)
                return CircleRect(a, b);
            if (b.IsCircle)
                return CircleRect(b, a);

            double[] axes = { a.AngleDeg, a.AngleDeg + 90.0, b.AngleDeg, b.AngleDeg + 90.0 };
            foreach (double angle in axes)
            {
                double ax = Math.Cos(angle * Math.PI / 180.0);
                double ay = Math.Sin(angle * Math.PI / 180.0);
                double distance = Math.Abs((b.CenterX - a.CenterX) * ax + (b.CenterY - a.CenterY) * ay);
                if (distance >= Radius(a, ax, ay) + Radius(b, ax, ay) - Tol)
                    return false;
            }

            return true;
        }

        private static double Radius(RiserFootprint r, double ax, double ay)
        {
            double t = r.AngleDeg * Math.PI / 180.0;
            double ux = Math.Cos(t);
            double uy = Math.Sin(t);
            return r.Width / 2.0 * Math.Abs(ux * ax + uy * ay) + r.Depth / 2.0 * Math.Abs(-uy * ax + ux * ay);
        }

        private static bool CircleRect(RiserFootprint circle, RiserFootprint rect)
        {
            double t = rect.AngleDeg * Math.PI / 180.0;
            double dx = circle.CenterX - rect.CenterX;
            double dy = circle.CenterY - rect.CenterY;
            double u = dx * Math.Cos(t) + dy * Math.Sin(t);
            double v = -dx * Math.Sin(t) + dy * Math.Cos(t);
            double nearU = Math.Max(-rect.Width / 2.0, Math.Min(rect.Width / 2.0, u));
            double nearV = Math.Max(-rect.Depth / 2.0, Math.Min(rect.Depth / 2.0, v));
            double distance = Math.Sqrt((u - nearU) * (u - nearU) + (v - nearV) * (v - nearV));
            return distance < circle.Diameter / 2.0 - Tol;
        }

        /// <summary>One warning for every pair (a new footprint, a drawn one) that shares area; empty when none does.</summary>
        public static List<string> Check(IList<RiserFootprint> placed, IList<RiserFootprint> existing)
        {
            List<string> warnings = new List<string>();
            foreach (RiserFootprint item in placed)
            {
                foreach (RiserFootprint other in existing)
                {
                    if (Intersects(item, other))
                    {
                        warnings.Add("Ống đứng \"" + item.Name + "\" chồng lên ống đứng đã vẽ \"" + other.Name + "\".");
                    }
                }
            }

            return warnings;
        }
    }
}
