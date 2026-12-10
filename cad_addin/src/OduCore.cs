using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HvacAiCadAddin.Pipes;

namespace HvacAiCadAddin.Vrv
{
    // AutoCAD-free core of HVACPLACEODU: reading an indoor unit's capacity from its block name, label text
    // or the HVACAI_PLACED data, the outdoor unit choice (it calls the Daikin VRV IV tables of
    // RefrigSizingCore.cs, nothing is copied), which template block stands in for an HP the template does
    // not have, the footprint of that block, the modules an outdoor unit above 24 HP is made of and their
    // layout, the label text, a proposal for splitting an oversized system, which parts of an earlier
    // outdoor unit a replace erases, and the remembered settings. Plain doubles only, so tests/OduRiserCoreTests links this file.

    /// <summary>One indoor unit that belongs to a VRV system.</summary>
    public sealed class OduIndoorUnit
    {
        public string Handle;
        public string BlockName;
        public double Kw;
        /// <summary>Daikin capacity index.</summary>
        public int Index;
        public bool Nominal;
        /// <summary>"placed" (HVACAI_PLACED data), "block" (kW in the block name) or "label" (equipment label).</summary>
        public string Source;
        public double X;
        public double Y;

        public string Display
        {
            get
            {
                return (string.IsNullOrEmpty(BlockName) ? "?" : BlockName) + "  ("
                    + Index.ToString(CultureInfo.InvariantCulture) + ", "
                    + Kw.ToString("0.0#", CultureInfo.InvariantCulture) + " kW)";
            }
        }
    }

    /// <summary>Where an indoor unit's capacity comes from. The same three sources HVACREFRIG reads.</summary>
    public static class IndoorCapacity
    {
        /// <summary>The HVACAI_PLACED application name (HVACPLACEUNITS).</summary>
        public const string PlacedApp = "HVACAI_PLACED";

        /// <summary>The block that holds an equipment label.</summary>
        public const string LabelBlockName = "HVAC-NAME OF EQUIPMENTS";

        /// <summary>A block whose name has "number kW": FCU-CAS-2.8 kW, IU-5,6 kW.</summary>
        public static bool TryFromName(string blockName, out OduIndoorUnit unit)
        {
            return Make(blockName, "block", out unit);
        }

        /// <summary>The PROPERTIES text of an equipment label block ("2.8 kW ...").</summary>
        public static bool TryFromLabel(string title, string properties, out OduIndoorUnit unit)
        {
            if (!Make(properties, "label", out unit))
                return false;
            unit.BlockName = string.IsNullOrWhiteSpace(title) ? LabelBlockName : title.Trim();
            return true;
        }

        private static bool Make(string text, string source, out OduIndoorUnit unit)
        {
            unit = null;
            double kw;
            if (!CapacityText.TryParseKw(text, out kw))
                return false;
            unit = new OduIndoorUnit
            {
                BlockName = text,
                Kw = kw,
                Index = VrvTables.CoveringIndex(kw),
                Nominal = VrvTables.IsNominalKw(kw),
                Source = source
            };
            return true;
        }

        /// <summary>
        /// The HVACAI_PLACED values in order, the 1001 name first: [name][room id][index][kW][number][of].
        /// </summary>
        public static bool TryFromPlacedTag(IList<object> values, string blockName, out OduIndoorUnit unit)
        {
            unit = null;
            if (values == null || values.Count < 4)
                return false;
            double index;
            double kw;
            if (!AsNumber(values[2], out index) || !AsNumber(values[3], out kw) || index <= 0 || kw <= 0)
                return false;
            unit = new OduIndoorUnit
            {
                BlockName = blockName,
                Kw = kw,
                Index = (int)Math.Round(index),
                Nominal = true,
                Source = "placed"
            };
            return true;
        }

        private static bool AsNumber(object value, out double number)
        {
            number = 0;
            if (value is double)
                number = (double)value;
            else if (value is int)
                number = (int)value;
            else if (value is short)
                number = (short)value;
            else
                return false;
            return !double.IsNaN(number) && !double.IsInfinity(number);
        }
    }

    /// <summary>HVACPLACEODU values remembered between runs.</summary>
    public sealed class OduSettings
    {
        /// <summary>The outdoor unit blocks and their layer in the template.</summary>
        public const string UnitLayer = "EIA_1 MECHANICAL EQUIPMENT";

        public const string LabelLayer = "EIA_1 MECHANICAL EQUIPMENT ANNOTATIONS";

        public const short LayerColor = 4;

        /// <summary>Extended-data application of the placed outdoor unit.</summary>
        public const string OduApp = "HVACAI_ODU";

        /// <summary>Extended-data application of the label: [1000 handle of the first module of its outdoor unit].</summary>
        public const string LabelApp = "HVACAI_ODULABEL";

        /// <summary>Label text height (mm).</summary>
        public double TextHeight = 150;

        /// <summary>An extra line of the label, for example the model series.</summary>
        public string ModelText = "";

        public bool WriteLabel = true;

        /// <summary>Local mode (local indoor units, step U4c): the gap between two outdoor units placed along a line, mm.</summary>
        public double LocalClearance = 300;

        /// <summary>Local mode: pair the units with the OU-HP heat-pump outdoor units where the template has them.</summary>
        public bool HeatPump;

        public bool IsValid(out string error)
        {
            error = null;
            if (double.IsNaN(LocalClearance) || LocalClearance < 0 || LocalClearance > 5000)
                error = "The clearance between local outdoor units must be between 0 and 5000 mm.";
            else if (double.IsNaN(TextHeight) || TextHeight < 20 || TextHeight > 2000)
                error = "The text height must be between 20 and 2000 mm.";
            else if (ModelText != null && ModelText.Length > 80)
                error = "The model text is longer than 80 characters.";
            return error == null;
        }

        public string Serialize()
        {
            StringBuilder text = new StringBuilder();
            text.Append("textheight=").Append(TextHeight.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            text.Append("model=").Append(Clean(ModelText)).Append('\n');
            text.Append("label=").Append(WriteLabel ? "1" : "0").Append('\n');
            text.Append("clearance=").Append(LocalClearance.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            text.Append("heatpump=").Append(HeatPump ? "1" : "0").Append('\n');
            return text.ToString();
        }

        /// <summary>Never throws: unknown keys and bad values keep the defaults.</summary>
        public static OduSettings Deserialize(string text)
        {
            OduSettings settings = new OduSettings();
            if (string.IsNullOrEmpty(text))
                return settings;

            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                int equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;
                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();
                double number;
                switch (key)
                {
                    case "textheight":
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                            && !double.IsNaN(number) && !double.IsInfinity(number) && number >= 20 && number <= 2000)
                            settings.TextHeight = number;
                        break;
                    case "model":
                        if (value.Length <= 80)
                            settings.ModelText = value;
                        break;
                    case "label":
                        settings.WriteLabel = value != "0";
                        break;
                    case "clearance":
                        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                            && !double.IsNaN(number) && !double.IsInfinity(number) && number >= 0 && number <= 5000)
                            settings.LocalClearance = number;
                        break;
                    case "heatpump":
                        settings.HeatPump = value == "1";
                        break;
                }
            }

            return settings;
        }

        private static string Clean(string value)
        {
            return (value ?? "").Replace('\n', ' ').Replace('\r', ' ');
        }
    }

    /// <summary>The outdoor unit chosen for a set of indoor units.</summary>
    public sealed class OduPlan
    {
        public int UnitCount;
        public int IndoorTotal;
        public int Hp;
        public bool HpIsDefault;
        public int OduIndex;
        /// <summary>The indoor units' own kW added up (0: not known). Information only, the HP goes by the index.</summary>
        public double IndoorKw;
        /// <summary>Catalogue cooling capacity of the outdoor unit (kW). Information only.</summary>
        public double OduKw;
        /// <summary>The HP of each module, left to right, largest first. Empty for a local outdoor unit.</summary>
        public int[] Modules = new int[0];
        /// <summary>Indoor total over the outdoor index, in percent.</summary>
        public double Ratio;
        /// <summary>True when the indoor total is above the largest outdoor unit.</summary>
        public bool OverLargest;
        public bool RatioOutside;
        /// <summary>The name of this HP: <c>ODU-12 HP</c>. It is also the template block when there is one module.</summary>
        public string BlockName;
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Notes = new List<string>();

        /// <summary>The name with the modules: <c>ODU-40 HP (20+20)</c>, or <c>ODU-12 HP</c> for one module.</summary>
        public string DisplayName
        {
            get { return Modules.Length > 1 ? BlockName + " (" + string.Join("+", Modules) + ")" : BlockName; }
        }
    }

    /// <summary>One module of an outdoor unit, placed in its cluster.</summary>
    public sealed class OduModule
    {
        /// <summary>From 1, left to right.</summary>
        public int Number;
        public int Hp;
        /// <summary>The module's base point from the cluster's base point, along the top edge (mm).</summary>
        public double OffsetX;
        public double Width;
        public double Height;
    }

    /// <summary>
    /// The modules of one outdoor unit side by side, top edges aligned. The base point of the cluster is the
    /// middle of its whole top edge, as the base point of one block is the middle of the block's top edge.
    /// </summary>
    public sealed class OduLayout
    {
        public readonly List<OduModule> Modules = new List<OduModule>();
        public double Width;

        /// <summary>World position of a point given from the cluster's base point.</summary>
        public static void ToWorld(
            double baseX, double baseY, double rotation, double localX, double localY, out double x, out double y)
        {
            double cos = Math.Cos(rotation);
            double sin = Math.Sin(rotation);
            x = baseX + localX * cos - localY * sin;
            y = baseY + localX * sin + localY * cos;
        }

        /// <summary>Upper left corner of the label from the base point: right of the last module.</summary>
        public void LabelOffset(double textHeight, out double x, out double y)
        {
            x = Width / 2 + 200;
            y = -Modules[Modules.Count - 1].Height / 2 + textHeight * 1.5;
        }
    }

    /// <summary>
    /// The outdoor unit sizes HVACPLACEODU places, 6-60 HP, and the modules of each, as the template
    /// (CAD\MEP_DWT_3.dwg, "VRV -H-6 VERSION-DAIKIN") draws them: left to right, largest first, 200 mm apart.
    /// </summary>
    public static class OduCombinations
    {
        /// <summary>Clear gap between two modules (mm).</summary>
        public const double ModuleGap = 200;

        public const int SmallestHp = 6;

        // 6 HP first, in steps of 2 HP.
        private static readonly int[][] Table =
        {
            new[] { 6 }, new[] { 8 }, new[] { 10 }, new[] { 12 }, new[] { 14 },
            new[] { 16 }, new[] { 18 }, new[] { 20 }, new[] { 22 }, new[] { 24 },
            new[] { 14, 12 }, // 26
            new[] { 16, 12 },
            new[] { 18, 12 }, // 30
            new[] { 20, 12 },
            new[] { 20, 14 },
            new[] { 20, 16 },
            new[] { 20, 18 },
            new[] { 20, 20 }, // 40
            new[] { 22, 20 },
            new[] { 24, 20 },
            new[] { 24, 22 },
            new[] { 24, 24 }, // 48
            new[] { 20, 18, 12 }, // 50
            new[] { 20, 20, 12 },
            new[] { 20, 20, 14 },
            new[] { 20, 20, 16 },
            new[] { 20, 20, 18 },
            new[] { 20, 20, 20 } // 60
        };

        public static int LargestHp
        {
            get { return SmallestHp + 2 * (Table.Length - 1); }
        }

        /// <summary>Every size, smallest first.</summary>
        public static IEnumerable<int> Sizes
        {
            get
            {
                for (int i = 0; i < Table.Length; i++)
                    yield return SmallestHp + 2 * i;
            }
        }

        public static bool IsSize(int hp)
        {
            return hp % 2 == 0 && hp >= SmallestHp && hp <= LargestHp;
        }

        /// <summary>The HP of each module of a size; empty for an HP that is not a size of the table.</summary>
        public static int[] ModulesOf(int hp)
        {
            return IsSize(hp) ? (int[])Table[(hp - SmallestHp) / 2].Clone() : new int[0];
        }

        /// <summary>The smallest size whose index covers the indoor total; the largest size when none does.</summary>
        public static int DefaultHp(int sumIndex)
        {
            foreach (int hp in Sizes)
            {
                if (VrvTables.OduIndex(hp) >= sumIndex)
                    return hp;
            }

            return LargestHp;
        }

        /// <summary>Places modules side by side by the footprint of their HP.</summary>
        public static OduLayout Layout(IList<int> moduleHps)
        {
            OduLayout layout = new OduLayout();
            foreach (int hp in moduleHps)
            {
                OduModule module = new OduModule { Number = layout.Modules.Count + 1, Hp = hp };
                OduPlanner.Footprint(hp, out module.Width, out module.Height);
                if (layout.Modules.Count > 0)
                    layout.Width += ModuleGap;
                module.OffsetX = layout.Width + module.Width / 2; // from the left end for now
                layout.Width += module.Width;
                layout.Modules.Add(module);
            }

            foreach (OduModule module in layout.Modules)
                module.OffsetX -= layout.Width / 2;
            return layout;
        }
    }

    /// <summary>The block that is inserted for an HP, and what to tell the user about it.</summary>
    public sealed class OduBlockChoice
    {
        public string BlockName;
        /// <summary>True when the block is not the template's block of that HP (nearest or drawn).</summary>
        public bool Substitute;
        /// <summary>True when no template block can be used and a simple block is drawn under the HP's own name.</summary>
        public bool Fallback;
        public string Warning;
    }

    public static class OduPlanner
    {
        public static string BlockNameFor(int hp)
        {
            return "ODU-" + hp.ToString(CultureInfo.InvariantCulture) + " HP";
        }

        /// <summary>The HP of an outdoor unit block name: <c>ODU-12 HP</c> gives 12 (a table size only).</summary>
        public static bool TryParseHp(string blockName, out int hp)
        {
            hp = 0;
            if (string.IsNullOrEmpty(blockName))
                return false;
            System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(
                blockName.Trim(), @"^ODU-(\d+)\s*HP$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            return match.Success
                && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out hp)
                && VrvTables.IsHp(hp);
        }

        /// <summary>Total of the indoor indexes.</summary>
        public static int Sum(IEnumerable<OduIndoorUnit> units)
        {
            int sum = 0;
            foreach (OduIndoorUnit unit in units)
                sum += unit.Index;
            return sum;
        }

        /// <summary>
        /// The outdoor unit for an indoor total. requestedHp 0 (or not a size of OduCombinations, so 4 and 5 HP
        /// too) takes the smallest size whose index covers the total. The ratio rule is 50-130 percent.
        /// </summary>
        public static OduPlan Plan(int unitCount, int indoorTotal, int requestedHp)
        {
            OduPlan plan = new OduPlan { UnitCount = unitCount, IndoorTotal = indoorTotal };
            plan.HpIsDefault = !OduCombinations.IsSize(requestedHp);
            plan.Hp = plan.HpIsDefault ? OduCombinations.DefaultHp(indoorTotal) : requestedHp;
            plan.Modules = OduCombinations.ModulesOf(plan.Hp);
            plan.OduIndex = VrvTables.OduIndex(plan.Hp);
            plan.OduKw = VrvTables.OduKw(plan.Hp);
            plan.Ratio = plan.OduIndex > 0 ? 100.0 * indoorTotal / plan.OduIndex : 0;
            plan.BlockName = BlockNameFor(plan.Hp);

            if (unitCount == 0 || indoorTotal <= 0)
                plan.Warnings.Add("No indoor unit with a readable capacity.");

            int largest = VrvTables.OduIndex(OduCombinations.LargestHp);
            plan.OverLargest = indoorTotal > largest;
            if (plan.OverLargest)
            {
                plan.Warnings.Add("The indoor total " + indoorTotal.ToString(CultureInfo.InvariantCulture)
                    + " is above the largest outdoor unit ("
                    + OduCombinations.LargestHp.ToString(CultureInfo.InvariantCulture)
                    + " HP, index " + largest.ToString(CultureInfo.InvariantCulture) + "): split the units into several systems.");
            }

            plan.RatioOutside = indoorTotal > 0
                && (plan.Ratio < VrvTables.MinRatio - 1e-9 || plan.Ratio > VrvTables.MaxRatio + 1e-9);
            if (plan.RatioOutside)
            {
                plan.Warnings.Add("Connection ratio " + plan.Ratio.ToString("0", CultureInfo.InvariantCulture)
                    + " % is outside " + VrvTables.MinRatio.ToString("0", CultureInfo.InvariantCulture) + "-"
                    + VrvTables.MaxRatio.ToString("0", CultureInfo.InvariantCulture) + " % ("
                    + indoorTotal.ToString(CultureInfo.InvariantCulture) + " of "
                    + plan.OduIndex.ToString(CultureInfo.InvariantCulture) + " at "
                    + plan.Hp.ToString(CultureInfo.InvariantCulture) + " HP).");
            }

            if (!plan.HpIsDefault)
            {
                int smallest = OduCombinations.DefaultHp(indoorTotal);
                if (plan.Hp < smallest && !plan.OverLargest)
                    plan.Warnings.Add(plan.Hp.ToString(CultureInfo.InvariantCulture)
                        + " HP is smaller than the smallest HP that covers the total (" + smallest + " HP).");
            }

            return plan;
        }

        /// <summary>
        /// The plan of these indoor units with their own kW added up, the kW note and the unit notes. The kW
        /// never change the HP, which goes by the index.
        /// </summary>
        public static OduPlan Plan(ICollection<OduIndoorUnit> units, int requestedHp)
        {
            OduPlan plan = Plan(units.Count, Sum(units), requestedHp);
            foreach (OduIndoorUnit unit in units)
                plan.IndoorKw += unit.Kw;
            // 0.05: the kW are shown with one decimal, so a smaller difference would not show.
            if (plan.Ratio <= 100 + 1e-9 && plan.IndoorKw > plan.OduKw + 0.05)
                plan.Notes.Add("The indoor units add up to " + KwText(plan.IndoorKw) + ", more than the outdoor unit's catalogue "
                    + KwText(plan.OduKw) + ", although the connection ratio by index is not above 100 %.");
            AddUnitNotes(plan, units);
            return plan;
        }

        /// <summary><c>total index 376 = 42.2 kW</c> (without the kW when they are not known).</summary>
        public static string IndoorText(OduPlan plan)
        {
            return "total index " + plan.IndoorTotal.ToString(CultureInfo.InvariantCulture)
                + (plan.IndoorKw > 0 ? " = " + KwText(plan.IndoorKw) : "");
        }

        /// <summary><c>16 HP (index 400, 45.0 kW)</c>.</summary>
        public static string OutdoorText(OduPlan plan)
        {
            return plan.Hp.ToString(CultureInfo.InvariantCulture) + " HP (index "
                + plan.OduIndex.ToString(CultureInfo.InvariantCulture) + ", " + KwText(plan.OduKw) + ")";
        }

        private static string KwText(double kw)
        {
            return kw.ToString("0.0", CultureInfo.InvariantCulture) + " kW";
        }

        /// <summary>
        /// Adds the notes about the units' indexes (unconfirmed in the tables, or rounded up to the next one) to a plan;
        /// a unit above the largest index is a warning, because the total is too low.
        /// </summary>
        public static void AddUnitNotes(OduPlan plan, IEnumerable<OduIndoorUnit> units)
        {
            HashSet<int> seen = new HashSet<int>();
            foreach (OduIndoorUnit unit in units)
            {
                if (VrvTables.IsUnitUnconfirmed(unit.Index) && seen.Add(unit.Index))
                    plan.Notes.Add("Indoor index " + unit.Index.ToString(CultureInfo.InvariantCulture) + " ("
                        + VrvTables.NominalKw(unit.Index).ToString("0.0", CultureInfo.InvariantCulture)
                        + " kW) is unconfirmed in the tables.");
                if (VrvTables.IsAboveUnitList(unit.Kw))
                    plan.Warnings.Add(unit.Display + ": " + KwText(unit.Kw) + " is above the largest indoor index and is counted only as index "
                        + unit.Index.ToString(CultureInfo.InvariantCulture) + " (" + KwText(VrvTables.NominalKw(unit.Index))
                        + "), so the total is too low.");
                else if (!unit.Nominal)
                    plan.Notes.Add(unit.Display + ": the kW is not a nominal capacity, rounded up to index "
                        + unit.Index.ToString(CultureInfo.InvariantCulture) + " (nominal "
                        + KwText(VrvTables.NominalKw(unit.Index)) + ").");
            }
        }

        /// <summary>
        /// The block for one module: the template's own <c>ODU-n HP</c>; else the template block of the nearest
        /// module HP (the larger one on a tie), with a warning; else, when the template has no ODU block at all, a
        /// drawn block under the HP's own name. <paramref name="has"/> tells whether a block name exists.
        /// </summary>
        public static OduBlockChoice ResolveBlock(int hp, Func<string, bool> has)
        {
            string wanted = BlockNameFor(hp);
            if (has(wanted))
                return new OduBlockChoice { BlockName = wanted };

            int best = 0;
            int bestDistance = int.MaxValue;
            foreach (int candidate in OduCombinations.Sizes)
            {
                // a drawn block of a whole system (an earlier version's fallback) is no module
                if (OduCombinations.ModulesOf(candidate).Length != 1 || !has(BlockNameFor(candidate)))
                    continue;
                int distance = Math.Abs(candidate - hp);
                if (distance < bestDistance || (distance == bestDistance && candidate > best))
                {
                    bestDistance = distance;
                    best = candidate;
                }
            }

            if (best > 0)
                return new OduBlockChoice
                {
                    BlockName = BlockNameFor(best),
                    Substitute = true,
                    Warning = wanted + " is not in the template; the nearest block " + BlockNameFor(best) + " is used."
                };

            return new OduBlockChoice
            {
                BlockName = wanted,
                Substitute = true,
                Fallback = true,
                Warning = "No ODU block in the template; " + wanted + " is drawn as a simple block (rectangle and label)."
            };
        }

        /// <summary><c>ODU-20 HP + ODU-18 HP</c>.</summary>
        public static string BlockNames(IList<OduBlockChoice> blocks)
        {
            List<string> names = new List<string>();
            foreach (OduBlockChoice block in blocks)
                names.Add(block.BlockName);
            return string.Join(" + ", names);
        }

        /// <summary>The warnings of the blocks, each once.</summary>
        public static List<string> BlockWarnings(IList<OduBlockChoice> blocks)
        {
            List<string> warnings = new List<string>();
            foreach (OduBlockChoice block in blocks)
            {
                if (block.Warning != null && !warnings.Contains(block.Warning))
                    warnings.Add(block.Warning);
            }

            return warnings;
        }

        /// <summary>
        /// Plan-view size of the block (mm): the template's ODU-n HP blocks are 930 x 766 up to 12 HP,
        /// 1240 x 765 for 14-20 HP and 1880 x 766 for 22-24 HP, base point at the middle of the top edge
        /// (body below it). Larger outdoor units are made of such modules (OduCombinations); above 24 HP this
        /// gives the width of one 24 HP module per started 24 HP.
        /// </summary>
        public static void Footprint(int hp, out double width, out double height)
        {
            height = 766;
            if (hp <= 12)
                width = 930;
            else if (hp <= 20)
            {
                width = 1240;
                height = 765;
            }
            else
                width = 1880 * Math.Max(1, (int)Math.Ceiling(hp / 24.0));
        }

        /// <summary>Corners of the footprint (x, y), counter-clockwise from the lower left, in world coordinates.</summary>
        public static double[][] Corners(double x, double y, double rotation, double width, double height)
        {
            double[][] local =
            {
                new[] { -width / 2, -height },
                new[] { width / 2, -height },
                new[] { width / 2, 0 },
                new[] { -width / 2, 0 }
            };
            double cos = Math.Cos(rotation);
            double sin = Math.Sin(rotation);
            double[][] result = new double[4][];
            for (int i = 0; i < 4; i++)
                result[i] = new[] { x + local[i][0] * cos - local[i][1] * sin, y + local[i][0] * sin + local[i][1] * cos };
            return result;
        }

        /// <summary>The label MText contents: HP with its modules, optional model line, indoor/outdoor index, ratio.</summary>
        public static string LabelText(OduPlan plan, string modelText)
        {
            StringBuilder text = new StringBuilder();
            text.Append(plan.DisplayName);
            if (!string.IsNullOrWhiteSpace(modelText))
                text.Append("\\P").Append(modelText.Trim());
            text.Append("\\P\u03A3 index ")
                .Append(plan.IndoorTotal.ToString(CultureInfo.InvariantCulture))
                .Append(" / ")
                .Append(plan.OduIndex.ToString(CultureInfo.InvariantCulture));
            text.Append("\\P").Append(plan.Ratio.ToString("0", CultureInfo.InvariantCulture)).Append(" %");
            return text.ToString();
        }

        /// <summary>
        /// Splits units over the fewest systems whose indoor total stays within <paramref name="maxIndex"/>,
        /// largest units first into the lightest system. Returns, per system, positions in <paramref name="units"/>.
        /// </summary>
        public static List<List<int>> SplitProposal(IList<OduIndoorUnit> units, int maxIndex)
        {
            List<List<int>> groups = new List<List<int>>();
            if (units.Count == 0 || maxIndex <= 0)
                return groups;

            int total = 0;
            foreach (OduIndoorUnit unit in units)
                total += unit.Index;
            int count = Math.Max(1, (int)Math.Ceiling(total / (double)maxIndex));

            List<int> order = new List<int>();
            for (int i = 0; i < units.Count; i++)
                order.Add(i);
            order.Sort((a, b) =>
            {
                int byIndex = units[b].Index.CompareTo(units[a].Index);
                return byIndex != 0 ? byIndex : a.CompareTo(b);
            });

            while (true)
            {
                groups.Clear();
                int[] sums = new int[count];
                for (int g = 0; g < count; g++)
                    groups.Add(new List<int>());

                bool fits = true;
                foreach (int position in order)
                {
                    int lightest = 0;
                    for (int g = 1; g < count; g++)
                    {
                        if (sums[g] < sums[lightest])
                            lightest = g;
                    }

                    sums[lightest] += units[position].Index;
                    groups[lightest].Add(position);
                    if (sums[lightest] > maxIndex)
                        fits = false;
                }

                if (fits || count >= units.Count)
                    break;
                count++;
            }

            foreach (List<int> group in groups)
                group.Sort();
            return groups;
        }
    }

    /// <summary>The module part of an HVACAI_ODU tag (the values after the first five, VRV systems only).</summary>
    public sealed class OduModuleTag
    {
        /// <summary>HP of the whole system.</summary>
        public int SystemHp;
        public int ModuleHp;
        /// <summary>From 1, left to right.</summary>
        public int Number;
        public int Count;
        /// <summary>The handle of the first module when the system was written. A copy in CAD keeps this value.</summary>
        public string System;

        /// <summary>
        /// The HVACAI_ODU values in order, the 1001 name first: [name][HP][outdoor index][indoor index][ratio]
        /// [units][module HP][module number][module count][system id]. Null without valid module data: a unit
        /// placed before the modules existed (five values) or a local one (a string as the sixth value).
        /// </summary>
        public static OduModuleTag Read(IList<object> values)
        {
            OduModuleTag tag = new OduModuleTag();
            if (values == null || values.Count < 10
                || !AsInt(values[1], out tag.SystemHp) || !AsInt(values[6], out tag.ModuleHp)
                || !AsInt(values[7], out tag.Number) || !AsInt(values[8], out tag.Count))
                return null;
            tag.System = values[9] as string;
            bool valid = !string.IsNullOrEmpty(tag.System) && tag.Number >= 1 && tag.Number <= tag.Count
                && tag.Count == OduCombinations.ModulesOf(tag.SystemHp).Length;
            return valid ? tag : null;
        }

        private static bool AsInt(object value, out int number)
        {
            number = value is short ? (short)value : value is int ? (int)value : 0;
            return value is short || value is int;
        }
    }

    /// <summary>A module block in the drawing.</summary>
    public sealed class OduModulePart
    {
        public string Handle;
        public OduModuleTag Tag;
        public double X;
        public double Y;
        /// <summary>World angle of the block's X axis, radians.</summary>
        public double Rotation;
    }

    /// <summary>An HVACAI_ODULABEL text in the drawing.</summary>
    public sealed class OduLabelPart
    {
        public string Handle;
        /// <summary>The system id in its tag.</summary>
        public string System;
        public double X;
        public double Y;
        public double TextHeight;
    }

    /// <summary>What a replace erases besides the picked module.</summary>
    public sealed class OduReplaceChoice
    {
        public readonly List<string> ModuleHandles = new List<string>();
        /// <summary>Null when no label was found.</summary>
        public string LabelHandle;
        public readonly List<string> Notes = new List<string>();
    }

    /// <summary>
    /// Finds the parts of the outdoor unit one module belongs to. The system id alone is not enough: a cluster
    /// copied in CAD keeps the id of the original. So each part is looked for where the picked module says it
    /// should be, and a part that another module with the same id and number predicts better is left alone.
    /// </summary>
    public static class OduReplace
    {
        /// <summary>A part farther than this from its expected place is not taken (mm).</summary>
        public const double MaxDistance = 3000;

        /// <summary>The base point of the cluster a module stands in (middle of the whole top edge).</summary>
        public static void BasePoint(OduModulePart part, out double x, out double y)
        {
            OduModule module = LayoutOf(part).Modules[part.Tag.Number - 1];
            OduLayout.ToWorld(part.X, part.Y, part.Rotation, -module.OffsetX, 0, out x, out y);
        }

        /// <summary><paramref name="modules"/> and <paramref name="labels"/> may hold the picked module and other systems.</summary>
        public static OduReplaceChoice Choose(
            OduModulePart picked, IEnumerable<OduModulePart> modules, IEnumerable<OduLabelPart> labels)
        {
            List<OduModulePart> others = new List<OduModulePart>();
            List<OduModulePart> rivals = new List<OduModulePart>(); // the picked module's copies
            foreach (OduModulePart part in modules)
            {
                if (SameText(part.Handle, picked.Handle) || !SameText(part.Tag.System, picked.Tag.System)
                    || part.Tag.SystemHp != picked.Tag.SystemHp)
                    continue;
                (part.Tag.Number == picked.Tag.Number ? rivals : others).Add(part);
            }

            OduReplaceChoice choice = new OduReplaceChoice();
            for (int number = 1; number <= picked.Tag.Count; number++)
            {
                if (number == picked.Tag.Number)
                    continue;
                string best = null;
                double bestDistance = MaxDistance;
                foreach (OduModulePart part in others)
                {
                    if (part.Tag.Number != number)
                        continue;
                    double offset = LayoutOf(part).Modules[number - 1].OffsetX;
                    Consider(picked, rivals, offset, 0, part.Handle, part.X, part.Y, ref best, ref bestDistance);
                }

                if (best != null)
                    choice.ModuleHandles.Add(best);
                else
                    choice.Notes.Add("Module " + number.ToString(CultureInfo.InvariantCulture) + " of "
                        + picked.Tag.Count.ToString(CultureInfo.InvariantCulture)
                        + " of the old outdoor unit was not found at its place and is not erased.");
            }

            double labelDistance = MaxDistance;
            foreach (OduLabelPart label in labels)
            {
                if (!SameText(label.System, picked.Tag.System))
                    continue;
                double x, y;
                LayoutOf(picked).LabelOffset(label.TextHeight, out x, out y);
                Consider(picked, rivals, x, y, label.Handle, label.X, label.Y, ref choice.LabelHandle, ref labelDistance);
            }

            if (choice.LabelHandle == null)
                choice.Notes.Add("The label of the old outdoor unit was not found at its place; no label is erased.");
            return choice;
        }

        // Takes the part when it is the nearest so far to where the picked module expects it, (localX, localY)
        // from the base point, and no copy of the picked module expects it clearly nearer (1 mm).
        private static void Consider(
            OduModulePart picked, List<OduModulePart> rivals, double localX, double localY,
            string handle, double x, double y, ref string best, ref double bestDistance)
        {
            double distance = Miss(picked, localX, localY, x, y);
            if (distance > bestDistance || (best != null && distance >= bestDistance))
                return;
            foreach (OduModulePart rival in rivals)
            {
                if (Miss(rival, localX, localY, x, y) < distance - 1)
                    return;
            }

            best = handle;
            bestDistance = distance;
        }

        private static double Miss(OduModulePart part, double localX, double localY, double x, double y)
        {
            double baseX, baseY, expectedX, expectedY;
            BasePoint(part, out baseX, out baseY);
            OduLayout.ToWorld(baseX, baseY, part.Rotation, localX, localY, out expectedX, out expectedY);
            return Math.Sqrt((expectedX - x) * (expectedX - x) + (expectedY - y) * (expectedY - y));
        }

        private static OduLayout LayoutOf(OduModulePart part)
        {
            return OduCombinations.Layout(OduCombinations.ModulesOf(part.Tag.SystemHp));
        }

        private static bool SameText(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
