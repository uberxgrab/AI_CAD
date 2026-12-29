using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using HvacAiCadAddin.Ducts;

namespace HvacAiCadAddin.Pipes
{
    // AutoCAD-free refrigerant pipe sizing for HVACREFRIG: the Daikin VRV IV heat-pump tables (RXYQ-T/U),
    // the sizing of a pipe tree (NetworkTopologyCore.cs) from the indoor units' capacity indexes, the rule
    // warnings, and the size label placement. Plain doubles and Vec2 only, so tests/PipeCoreTests compiles
    // this file without AutoCAD. The tables and their sources are in AGENTS.md, "HVACREFRIG", "Pipe sizing".
    // Cells marked "unconfirmed" were not found in the sources the user gave; check them against the
    // Daikin data book before relying on them.
    // Outdoor units at the pipe ends (docs/PIPE_ODU_PLAN.md): every pipe splits its network in two, and a side
    // that holds only outdoor units sizes the pipe by the sum of their HP (MainByHp).

    /// <summary>A refrigerant pipe pair: gas and liquid outer diameters in millimetres.</summary>
    public struct PipePair : IEquatable<PipePair>
    {
        public readonly double Gas;
        public readonly double Liquid;

        public PipePair(double gas, double liquid)
        {
            Gas = gas;
            Liquid = liquid;
        }

        /// <summary>The key the layer names use: <c>15.9-9.5</c>.</summary>
        public string Key
        {
            get
            {
                return Gas.ToString("0.0", CultureInfo.InvariantCulture) + "-"
                    + Liquid.ToString("0.0", CultureInfo.InvariantCulture);
            }
        }

        /// <summary>The label text: <c>%%C15.9/9.5</c> ("%%C" is the diameter sign).</summary>
        public string LabelText
        {
            get
            {
                return "%%C" + Gas.ToString("0.0", CultureInfo.InvariantCulture) + "/"
                    + Liquid.ToString("0.0", CultureInfo.InvariantCulture);
            }
        }

        /// <summary>The readable form: <c>15.9 / 9.5</c>.</summary>
        public override string ToString()
        {
            return Gas.ToString("0.0", CultureInfo.InvariantCulture) + " / "
                + Liquid.ToString("0.0", CultureInfo.InvariantCulture);
        }

        public bool Equals(PipePair other)
        {
            return Math.Abs(Gas - other.Gas) < 0.05 && Math.Abs(Liquid - other.Liquid) < 0.05;
        }

        public override bool Equals(object obj)
        {
            return obj is PipePair && Equals((PipePair)obj);
        }

        public override int GetHashCode()
        {
            return (int)Math.Round(Gas * 10) * 1000 + (int)Math.Round(Liquid * 10);
        }

        public static bool operator ==(PipePair a, PipePair b)
        {
            return a.Equals(b);
        }

        public static bool operator !=(PipePair a, PipePair b)
        {
            return !a.Equals(b);
        }

        /// <summary>Reads <c>15.9-9.5</c>, with or without a bracket after it (a layer size text).</summary>
        public static bool TryParse(string sizeText, out PipePair pair)
        {
            pair = new PipePair();
            if (string.IsNullOrWhiteSpace(sizeText))
                return false;

            string key = sizeText.Trim();
            int space = key.IndexOf(' ');
            if (space > 0)
                key = key.Substring(0, space);
            int dash = key.IndexOf('-');
            double gas;
            double liquid;
            if (dash <= 0
                || !double.TryParse(key.Substring(0, dash), NumberStyles.Float, CultureInfo.InvariantCulture, out gas)
                || !double.TryParse(key.Substring(dash + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out liquid))
                return false;

            pair = new PipePair(gas, liquid);
            return true;
        }
    }

    /// <summary>Maps size pairs to the template's RP layer size texts (the bracket is part of the name).</summary>
    public static class RefrigCatalog
    {
        /// <summary>The catalogue size text of a pair, for example <c>15.9-9.5 (14)</c>; null when the template has no such layer.</summary>
        public static string TextFor(PipePair pair)
        {
            foreach (string text in PipeCatalog.RefrigerantSizes)
            {
                PipePair known;
                if (PipePair.TryParse(text, out known) && known == pair)
                    return text;
            }

            return null;
        }

        public static bool Has(PipePair pair)
        {
            return TextFor(pair) != null;
        }

        /// <summary>The layer name of a pair, or null when the template has no such layer.</summary>
        public static string LayerFor(PipePair pair)
        {
            string text = TextFor(pair);
            return text == null ? null : PipeCatalog.LayerName(PipeKind.Refrigerant, text);
        }
    }

    /// <summary>Daikin VRV IV heat pump (RXYQ-T/U) indoor indexes, pipe size tables and refnet kits.</summary>
    public static class VrvTables
    {
        /// <summary>Indoor unit capacity indexes. kW = index x 0.112, rounded to the nominal value.</summary>
        public static readonly int[] UnitIndexes = { 15, 20, 25, 32, 40, 50, 63, 71, 80, 100, 125, 140, 200, 250 };

        // Nominal kW per index, same order. 1.7, 8.0 and 16.0 are unconfirmed.
        private static readonly double[] UnitKw =
        {
            1.7, // 15: unconfirmed
            2.2,
            2.8,
            3.6,
            4.5,
            5.6,
            7.1,
            8.0, // 71: unconfirmed
            9.0,
            11.2,
            14.0,
            16.0, // 140: unconfirmed
            22.4,
            28.0
        };

        /// <summary>Outdoor unit sizes (HP) the dialog offers.</summary>
        public static readonly int[] HpChoices =
        {
            4, 5, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30, 32, 34, 36, 38, 40, 42, 44, 46, 48, 50, 52, 54,
            56, 58, 60
        };

        // Catalogue cooling capacity (kW) of the outdoor units from 6 HP, in steps of 2 HP. Source: the Daikin VRV-R
        // REYQ-BYM9 catalogue (the same generation as the VRV-H RXYQ-BYM) and, for 6-10 HP, the earlier VRV-H RXYQ-AYM
        // catalogue. The RXYQ-BYM table itself was not found: check it there before relying on the values.
        private static readonly double[] OduCoolingKw =
        {
            16.0, 22.4, 28.0, 33.5, 40.0, 45.0, 50.0, 56.0, 61.5, 67.0, // 6-24 HP
            73.5, 78.5, 83.5, 89.5, 96.0, 101, 106, 112, 117, 123, 129, 134, // 26-48 HP
            140, 146, 152, 157, 162, 168 // 50-60 HP
        };

        /// <summary>The longest equivalent pipe length (mm) above which the main pipe should be upsized.</summary>
        public const double UpsizeEquivalentLength = 90000;

        /// <summary>Equivalent length of one refnet (mm).</summary>
        public const double RefnetEquivalentLength = 500;

        /// <summary>The connection ratio (percent) allowed between indoor and outdoor capacity.</summary>
        public const double MinRatio = 50;
        public const double MaxRatio = 130;

        public static bool IsUnitIndex(int index)
        {
            return Array.IndexOf(UnitIndexes, index) >= 0;
        }

        /// <summary>The nominal kW of an indoor index; index x 0.112 for a value outside the list.</summary>
        public static double NominalKw(int index)
        {
            int at = Array.IndexOf(UnitIndexes, index);
            return at >= 0 ? UnitKw[at] : index * 0.112;
        }

        /// <summary>True for the indexes whose kW value is unconfirmed (15, 71, 140).</summary>
        public static bool IsUnitUnconfirmed(int index)
        {
            return index == 15 || index == 71 || index == 140;
        }

        /// <summary>The same 3 percent over a nominal kW that HVACPLACEUNITS allows.</summary>
        public const double CoverTolerance = 1.03;

        /// <summary>
        /// The smallest indoor index whose nominal kW covers the value (a value up to 3 percent above a nominal still
        /// counts as that nominal); above the list the largest index. Rounded up, not to the nearest: rounding down
        /// made the outdoor unit about 10 percent too small (user decision 11/12).
        /// </summary>
        public static int CoveringIndex(double kw)
        {
            for (int i = 0; i < UnitIndexes.Length; i++)
            {
                if (kw <= UnitKw[i] * CoverTolerance + 1e-9)
                    return UnitIndexes[i];
            }

            return UnitIndexes[UnitIndexes.Length - 1];
        }

        /// <summary>True when the value is above the largest indoor index (more than its kW + 3 percent).</summary>
        public static bool IsAboveUnitList(double kw)
        {
            return kw > UnitKw[UnitKw.Length - 1] * CoverTolerance + 1e-9;
        }

        /// <summary>True when the value is within 6 percent of the nominal kW of its covering index.</summary>
        public static bool IsNominalKw(double kw)
        {
            double nominal = NominalKw(CoveringIndex(kw));
            return Math.Abs(nominal - kw) <= 0.06 * nominal;
        }

        /// <summary>The dialog text of an index: <c>25 · 2.8 kW</c>.</summary>
        public static string IndexText(int index)
        {
            return index.ToString(CultureInfo.InvariantCulture) + " · "
                + NominalKw(index).ToString("0.0", CultureInfo.InvariantCulture) + " kW";
        }

        // ------------------------------------------------------------------ refnet to indoor unit

        /// <summary>
        /// Connection size of one indoor unit: 15-50 gives 12.7/6.4, 63-140 gives 15.9/9.5, 200 gives
        /// 19.1/9.5 and 250 gives 22.2/9.5.
        /// </summary>
        public static PipePair UnitConnection(int index)
        {
            if (index <= 50)
                return new PipePair(12.7, 6.4);
            if (index <= 140)
                return new PipePair(15.9, 9.5);
            if (index <= 200)
                return new PipePair(19.1, 9.5);
            return new PipePair(22.2, 9.5);
        }

        // ------------------------------------------------------------------ refnet to refnet

        /// <summary>Size of a pipe between refnets by the total index of the units downstream.</summary>
        public static PipePair BetweenRefnets(int totalIndex)
        {
            if (totalIndex < 150)
                return new PipePair(15.9, 9.5);
            if (totalIndex < 200)
                return new PipePair(19.1, 9.5);
            if (totalIndex < 290)
                return new PipePair(22.2, 9.5);
            if (totalIndex < 420)
                return new PipePair(28.6, 12.7);
            if (totalIndex < 640)
                return new PipePair(28.6, 15.9);
            if (totalIndex < 920)
                return new PipePair(34.9, 19.1);
            return new PipePair(41.3, 19.1); // 920 and over: the liquid size is unconfirmed
        }

        /// <summary>True when the table cell used for this total is unconfirmed (920 and over: liquid).</summary>
        public static bool IsBetweenUnconfirmed(int totalIndex)
        {
            return totalIndex >= 920;
        }

        // ------------------------------------------------------------------ outdoor unit

        /// <summary>The outdoor unit's capacity index: HP x 25 (the Daikin catalogues confirm it up to 60 HP).</summary>
        public static int OduIndex(int hp)
        {
            return hp * 25;
        }

        /// <summary>
        /// Catalogue cooling capacity (kW) of an outdoor unit, for information only: the choice goes by the index.
        /// An HP without a catalogue value (4, 5) gives index x 0.112.
        /// </summary>
        public static double OduKw(int hp)
        {
            int at = hp / 2 - 3;
            return hp % 2 == 0 && at >= 0 && at < OduCoolingKw.Length ? OduCoolingKw[at] : OduIndex(hp) * 0.112;
        }

        public static bool IsHp(int hp)
        {
            return Array.IndexOf(HpChoices, hp) >= 0;
        }

        /// <summary>The smallest HP whose index covers the indoor total; the largest HP when none does.</summary>
        public static int DefaultHp(int sumIndex)
        {
            foreach (int hp in HpChoices)
            {
                if (OduIndex(hp) >= sumIndex)
                    return hp;
            }

            return HpChoices[HpChoices.Length - 1];
        }

        /// <summary>Main pipe (outdoor unit to the first refnet or the only unit) by outdoor unit HP.</summary>
        public static PipePair MainByHp(int hp)
        {
            if (hp <= 5)
                return new PipePair(15.9, 9.5); // 4 HP is not in the table: taken as 5 HP (unconfirmed)
            if (hp == 6)
                return new PipePair(19.1, 9.5); // unconfirmed
            if (hp <= 8)
                return new PipePair(19.1, 9.5);
            if (hp <= 10)
                return new PipePair(22.2, 9.5);
            if (hp <= 16)
                return new PipePair(28.6, 12.7);
            if (hp <= 22)
                return new PipePair(28.6, 15.9);
            if (hp <= 24)
                return new PipePair(34.9, 15.9);
            if (hp <= 34)
                return new PipePair(34.9, 19.1);
            return new PipePair(41.3, 19.1);
        }

        /// <summary>True when the main pipe cell of this HP is unconfirmed (4 HP and 6 HP).</summary>
        public static bool IsMainUnconfirmed(int hp)
        {
            return hp == 4 || hp == 6;
        }

        /// <summary>The largest outdoor unit whose pipe size the Daikin manuals confirm (4P543426-1D).</summary>
        public const int LargestConfirmedHp = 42;

        // ------------------------------------------------------------------ main pipe upsizing

        // The next size up. The starred sizes (25.4, 31.8, 38.1) are not in the template's layer list.
        private static double NextGas(double gas)
        {
            if (Same(gas, 9.5)) return 12.7;
            if (Same(gas, 12.7)) return 15.9;
            if (Same(gas, 15.9)) return 19.1;
            if (Same(gas, 19.1)) return 22.2;
            if (Same(gas, 22.2)) return 25.4; // *
            if (Same(gas, 28.6)) return 31.8; // *
            if (Same(gas, 34.9)) return 38.1; // *
            return 0;
        }

        private static double NextLiquid(double liquid)
        {
            if (Same(liquid, 6.4)) return 9.5;
            if (Same(liquid, 9.5)) return 12.7;
            if (Same(liquid, 12.7)) return 15.9;
            if (Same(liquid, 15.9)) return 19.1;
            if (Same(liquid, 19.1)) return 22.2;
            return 0;
        }

        private static bool Same(double a, double b)
        {
            return Math.Abs(a - b) < 0.05;
        }

        /// <summary>
        /// Upsizes the main pipe one step on the gas and the liquid side (equivalent length of 90 m or
        /// more). The gas side is left alone for 18-22 HP, where the sources conflict. A size the
        /// template has no layer for is not used: the pair with only the gas or only the liquid upsized
        /// is tried, then the standard size, and <paramref name="note"/> says what was done.
        /// </summary>
        public static PipePair UpsizeMain(
            PipePair standard, int hp, Func<PipePair, bool> available, out string note)
        {
            note = null;
            if (available == null)
                available = RefrigCatalog.Has;

            double gasUp = hp >= 18 && hp <= 22 ? 0 : NextGas(standard.Gas);
            double liquidUp = NextLiquid(standard.Liquid);
            PipePair wanted = new PipePair(gasUp > 0 ? gasUp : standard.Gas, liquidUp > 0 ? liquidUp : standard.Liquid);
            if (wanted == standard)
            {
                note = "The main pipe " + standard + " has no larger size to step up to; kept.";
                return standard;
            }

            List<PipePair> candidates = new List<PipePair> { wanted };
            if (gasUp > 0 && liquidUp > 0)
            {
                candidates.Add(new PipePair(standard.Gas, liquidUp));
                candidates.Add(new PipePair(gasUp, standard.Liquid));
            }

            foreach (PipePair candidate in candidates)
            {
                if (!available(candidate))
                    continue;
                if (candidate != wanted)
                {
                    note = "Upsized main pipe " + wanted + " has no layer in the template; only "
                        + (candidate.Gas != standard.Gas ? "the gas" : "the liquid") + " pipe was upsized: "
                        + candidate + ".";
                }

                return candidate;
            }

            note = "Upsized main pipe " + wanted + " has no layer in the template; kept the standard size "
                + standard + ".";
            return standard;
        }

        // ------------------------------------------------------------------ refnet kits (information only)

        /// <summary>The first refnet joint after the outdoor unit, by the outdoor unit's HP.</summary>
        public static string FirstKit(int hp)
        {
            if (hp <= 6)
                return "KHRQ22M20T";
            if (hp <= 10)
                return "KHRQ22M29T9";
            if (hp <= 22)
                return "KHRQ22M64T";
            return "KHRQ22M75T";
        }

        /// <summary>A later refnet joint, by the total index of the units downstream.</summary>
        public static string LaterKit(int totalIndex)
        {
            if (totalIndex < 200)
                return "KHRQ22M20T";
            if (totalIndex < 290)
                return "KHRQ22M29T9";
            if (totalIndex < 640)
                return "KHRQ22M64T";
            return "KHRQ22M75T";
        }

        /// <summary>The kit that joins the modules of one outdoor unit: 2 or 3 modules; null for any other number.</summary>
        public static string OutdoorKit(int modules)
        {
            return modules == 2 ? "BHFQ22P1007" : modules == 3 ? "BHFQ22P1517" : null;
        }
    }

    /// <summary>Reads a capacity written as text: <c>FCU-CAS-2.8 kW</c>, <c>2.8kW</c>, <c>IU-5,6 kW</c>.</summary>
    public static class CapacityText
    {
        private static readonly Regex Kw = new Regex(
            @"(?<![\d.,])(\d+(?:[.,]\d+)?)\s*kW(?![A-Za-z])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The first "number kW" in the text.</summary>
        public static bool TryParseKw(string text, out double kw)
        {
            kw = 0;
            if (string.IsNullOrEmpty(text))
                return false;

            Match match = Kw.Match(text);
            if (!match.Success)
                return false;

            string number = match.Groups[1].Value.Replace(',', '.');
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out kw))
                return false;
            return kw > 0 && !double.IsInfinity(kw);
        }
    }

    // ------------------------------------------------------------------------------------------------

    public sealed class SizingRequest
    {
        public NetworkTopology Topology;
        /// <summary>
        /// Capacity index of each indoor unit (an index into <see cref="NetworkTopology.Ends"/>), or the HP of an end that
        /// is an outdoor unit; 0 or less means none yet.
        /// </summary>
        public IList<int> UnitIndexes = new List<int>();
        /// <summary>True for each end that is an outdoor unit (one module); null or short means indoor units.</summary>
        public IList<bool> Outdoor;
        /// <summary>True when the root lies on an outdoor unit; <see cref="RootHp"/> is then its HP (0: none yet).</summary>
        public bool RootOutdoor;
        public int RootHp;
        /// <summary>
        /// The outdoor unit HP the user chose; 0 takes the sum of the outdoor units read, or without any the smallest HP
        /// that covers the indoor total. It holds for the network of the picked root only.
        /// </summary>
        public int Hp;
        public bool UpsizeMain;
        /// <summary>Sizes the user set by hand: segment index to catalogue size text. They are kept.</summary>
        public IDictionary<int, string> Overrides = new Dictionary<int, string>();
        /// <summary>True when the template has a layer for the pair; null means the catalogue.</summary>
        public Func<PipePair, bool> LayerAvailable;
    }

    public sealed class SegmentSizing
    {
        public int Index;
        public SegmentKind Kind;
        /// <summary>Sum of the capacity indexes of the units downstream.</summary>
        public int TotalIndex;
        /// <summary>The HP of the outdoor units this pipe is sized by (their side of the pipe); 0 for an indoor-side pipe.</summary>
        public int OutdoorHp;
        public int UnitCount;
        public int UnitsWithoutCapacity;
        public bool HasAuto;
        public PipePair Auto;
        /// <summary>The catalogue size text of <see cref="Auto"/>, or null.</summary>
        public string AutoText;
        /// <summary>The size to use: the manual one when set, otherwise <see cref="AutoText"/>; null when there is none.</summary>
        public string ChosenText;
        public PipePair Chosen;
        public bool HasChosen;
        public bool Manual;
        public string Warning;

        /// <summary>The total the pipe is sized by: the capacity index, or the HP on the outdoor side.</summary>
        public string TotalText
        {
            get
            {
                return OutdoorHp > 0 && (Kind == SegmentKind.ToOutdoor || TotalIndex == 0)
                    ? OutdoorHp.ToString(CultureInfo.InvariantCulture) + " HP"
                    : TotalIndex.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>The outdoor units of one network: the picked root's, or a separate line of outdoor units.</summary>
    public sealed class OutdoorSystem
    {
        /// <summary>Its index in <see cref="NetworkTopology.RootNodes"/>.</summary>
        public int System;
        public int Units;
        /// <summary>The sum of their HP as read or edited.</summary>
        public int Hp;
        /// <summary>The kit that joins them, or null (one unit, or more than three).</summary>
        public string Kit;

        public string KitText
        {
            get
            {
                return "outdoor kit " + Kit + " (" + Units.ToString(CultureInfo.InvariantCulture) + " modules, "
                    + Hp.ToString(CultureInfo.InvariantCulture) + " HP)";
            }
        }
    }

    public sealed class RefnetKit
    {
        public int Refnet;
        public int TotalIndex;
        public bool First;
        public string Kit;
    }

    public sealed class SizingResult
    {
        public int Hp;
        public bool HpIsDefault;
        public int SumIndex;
        public int OduIndex;
        /// <summary>Indoor total over the outdoor index, in percent.</summary>
        public double Ratio;
        public PipePair StandardMain;
        public readonly List<SegmentSizing> Segments = new List<SegmentSizing>();
        public readonly List<RefnetKit> Kits = new List<RefnetKit>();
        /// <summary>The networks that have outdoor units at their pipe ends.</summary>
        public readonly List<OutdoorSystem> Outdoor = new List<OutdoorSystem>();
        /// <summary>Things to check: a rule or an unusable size.</summary>
        public readonly List<string> Warnings = new List<string>();
        /// <summary>Things to know: unconfirmed table cells and upsizing.</summary>
        public readonly List<string> Notes = new List<string>();
        public int UnitsWithoutCapacity;
        /// <summary>Outdoor units without an HP.</summary>
        public int OutdoorWithoutHp;
        /// <summary>False while a unit has no capacity or a segment has no size.</summary>
        public bool CanApply;
        /// <summary>Pipe length (mm) from the root to the farthest unit by equivalent length, and that equivalent length (pipe plus 0.5 m per refnet).</summary>
        public double LongestPipe;
        public double LongestEquivalent;
        public int LongestUnit = -1;
    }

    public static class RefrigSizer
    {
        // The pipe ends on one side of a pipe, or of a whole network; the root counts as an end.
        private struct Side
        {
            public int Outdoor;
            public int Hp;
            /// <summary>Outdoor units without an HP.</summary>
            public int NoHp;
            /// <summary>Indoor units and free ends.</summary>
            public int Others;

            public bool OnlyOutdoor
            {
                get { return Outdoor > 0 && Others == 0; }
            }

            public void AddOutdoor(int hp)
            {
                Outdoor++;
                Hp += hp;
                if (hp == 0)
                    NoHp++;
            }

            public Side Without(Side part)
            {
                return new Side
                {
                    Outdoor = Outdoor - part.Outdoor, Hp = Hp - part.Hp, NoHp = NoHp - part.NoHp, Others = Others - part.Others
                };
            }
        }

        public static SizingResult Compute(SizingRequest request)
        {
            SizingResult result = new SizingResult();
            NetworkTopology topology = request.Topology;
            Func<PipePair, bool> available = request.LayerAvailable ?? RefrigCatalog.Has;

            // Units.
            int endCount = topology.Ends.Count;
            int[] index = new int[endCount];
            int[] outdoorHp = new int[endCount];
            bool[] outdoor = new bool[endCount];
            Side[] systems = new Side[Math.Max(1, topology.RootNodes.Count)];
            for (int i = 0; i < endCount; i++)
            {
                int value = i < request.UnitIndexes.Count ? Math.Max(request.UnitIndexes[i], 0) : 0;
                outdoor[i] = request.Outdoor != null && i < request.Outdoor.Count && request.Outdoor[i];
                if (outdoor[i])
                {
                    outdoorHp[i] = value;
                    systems[topology.Ends[i].System].AddOutdoor(value);
                }
                else
                {
                    index[i] = value;
                    systems[topology.Ends[i].System].Others++;
                }
            }

            for (int s = 0; s < systems.Length; s++)
            {
                if (s == 0 && request.RootOutdoor)
                    systems[s].AddOutdoor(Math.Max(request.RootHp, 0));
                else
                    systems[s].Others++;
                result.OutdoorWithoutHp += systems[s].NoHp;
            }

            int sum = 0;
            int missing = 0;
            bool[] needsCapacity = new bool[endCount];
            for (int i = 0; i < endCount; i++)
            {
                // The one free end of a line of outdoor units (the shaft) takes no part in the sizes.
                Side system = systems[topology.Ends[i].System];
                bool freeEnd = !outdoor[i] && system.Outdoor > 0 && system.Others == 1;
                needsCapacity[i] = !outdoor[i] && index[i] == 0 && !freeEnd;
                if (needsCapacity[i])
                    missing++;
                else if (freeEnd && index[i] == 0)
                    result.Notes.Add("E" + (i + 1) + " has no capacity: it is taken as the free end of the line (the shaft).");
                sum += index[i];
            }

            result.SumIndex = sum;
            result.UnitsWithoutCapacity = missing;

            // Outdoor unit.
            result.HpIsDefault = !VrvTables.IsHp(request.Hp);
            result.Hp = !result.HpIsDefault ? request.Hp : systems[0].Hp > 0 ? systems[0].Hp : VrvTables.DefaultHp(sum);
            result.OduIndex = VrvTables.OduIndex(result.Hp);
            result.Ratio = result.OduIndex > 0 ? 100.0 * sum / result.OduIndex : 0;
            result.StandardMain = VrvTables.MainByHp(result.Hp);

            // The main pipe of each network: the picked root's by the HP above, a separate line's by its own units.
            PipePair[] mainPairs = new PipePair[systems.Length];
            int[] mainHp = new int[systems.Length];
            for (int s = 0; s < systems.Length; s++)
            {
                mainHp[s] = s == 0 ? result.Hp : systems[s].Hp;
                mainPairs[s] = VrvTables.MainByHp(mainHp[s]);
                if (!request.UpsizeMain)
                    continue;
                string note;
                mainPairs[s] = VrvTables.UpsizeMain(mainPairs[s], mainHp[s], available, out note);
                if (note != null && !result.Warnings.Contains(note))
                    result.Warnings.Add(note);
            }

            // Per segment: the side beyond its downstream end, and the side before it.
            Side[] below = new Side[topology.Segments.Count];
            Side[] above = new Side[topology.Segments.Count];
            bool[] mixed = new bool[systems.Length];
            bool[] rootNotOutdoor = new bool[systems.Length];

            // Segments.
            foreach (TopologySegment segment in topology.Segments)
            {
                SegmentSizing row = new SegmentSizing
                {
                    Index = segment.Index,
                    Kind = segment.Kind,
                    UnitCount = segment.DownstreamEnds.Count
                };
                foreach (int end in segment.DownstreamEnds)
                {
                    row.TotalIndex += index[end];
                    if (needsCapacity[end])
                        row.UnitsWithoutCapacity++;
                    if (outdoor[end])
                        below[segment.Index].AddOutdoor(outdoorHp[end]);
                    else
                        below[segment.Index].Others++;
                }

                Side all = systems[segment.System];
                Side down = below[segment.Index];
                Side up = above[segment.Index] = all.Without(down);
                SegmentKind rule = segment.Kind;
                if (down.OnlyOutdoor || up.OnlyOutdoor)
                {
                    // Outdoor units on both sides and nothing else: the smaller side (a warning says what is missing).
                    Side side = !up.OnlyOutdoor || (down.OnlyOutdoor && down.Hp <= up.Hp) ? down : up;
                    row.OutdoorHp = side.Hp;
                    if (side.Outdoor == all.Outdoor)
                    {
                        row.Kind = rule = SegmentKind.Main;
                    }
                    else
                    {
                        row.Kind = rule = SegmentKind.ToOutdoor;
                        row.UnitCount = side.Outdoor;
                        row.UnitsWithoutCapacity = 0;
                        row.HasAuto = side.NoHp == 0;
                        row.Auto = VrvTables.MainByHp(side.Hp);
                    }
                }
                else if (down.Outdoor > 0)
                {
                    // Outdoor units and others beyond this pipe: with outdoor units before it too, the indoor units stand
                    // on both sides of an outdoor unit; without, the root is not at the outdoor units and what it serves
                    // is not known. Neither has a size that can be worked out.
                    if (up.Outdoor > 0)
                        mixed[segment.System] = true;
                    else
                        rootNotOutdoor[segment.System] = true;
                    row.Kind = SegmentKind.BetweenRefnets;
                    rule = SegmentKind.ToOutdoor;
                }

                switch (rule)
                {
                    case SegmentKind.ToOutdoor:
                        break; // sized above, or left without a size
                    case SegmentKind.Main:
                        row.HasAuto = mainHp[segment.System] > 0;
                        row.Auto = mainPairs[segment.System];
                        break;
                    case SegmentKind.BetweenRefnets:
                        if (row.TotalIndex > 0)
                        {
                            PipePair table = VrvTables.BetweenRefnets(row.TotalIndex);
                            // Never larger than the main pipe, gas and liquid each.
                            row.Auto = new PipePair(
                                Math.Min(table.Gas, result.StandardMain.Gas),
                                Math.Min(table.Liquid, result.StandardMain.Liquid));
                            row.HasAuto = true;
                        }

                        break;
                    default:
                        if (row.TotalIndex > 0)
                        {
                            row.Auto = VrvTables.UnitConnection(row.TotalIndex);
                            row.HasAuto = true;
                        }

                        break;
                }

                if (row.HasAuto)
                    row.AutoText = RefrigCatalog.TextFor(row.Auto);
                if (row.HasAuto && row.AutoText == null)
                    row.HasAuto = false;

                string manual;
                PipePair manualPair;
                if (request.Overrides != null && request.Overrides.TryGetValue(segment.Index, out manual)
                    && PipeCatalog.IsKnownSize(PipeKind.Refrigerant, manual)
                    && PipePair.TryParse(manual, out manualPair))
                {
                    row.ChosenText = RefrigCatalog.TextFor(manualPair);
                    row.Chosen = manualPair;
                    row.HasChosen = true;
                    row.Manual = row.ChosenText != row.AutoText;
                }
                else if (row.HasAuto)
                {
                    row.ChosenText = row.AutoText;
                    row.Chosen = row.Auto;
                    row.HasChosen = true;
                }

                result.Segments.Add(row);
            }

            // Rules and warnings.
            foreach (SegmentSizing row in result.Segments)
            {
                int system = topology.Segments[row.Index].System;
                SegmentSizing mainRow = result.Segments.Find(
                    s => s.Kind == SegmentKind.Main && s.HasChosen && topology.Segments[s.Index].System == system);
                List<string> parts = new List<string>();
                if (row.UnitsWithoutCapacity > 0)
                    parts.Add(row.UnitsWithoutCapacity + " unit(s) without capacity");

                if (!row.HasChosen && row.UnitsWithoutCapacity == 0)
                    parts.Add("no size");

                if ((row.Kind == SegmentKind.BetweenRefnets || row.Kind == SegmentKind.ToOutdoor)
                    && row.HasChosen && mainRow != null
                    && (row.Chosen.Gas > mainRow.Chosen.Gas + 0.05 || row.Chosen.Liquid > mainRow.Chosen.Liquid + 0.05))
                    parts.Add("larger than the main pipe (" + mainRow.Chosen + ")");

                if (row.Kind == SegmentKind.ToUnit && row.HasChosen && row.HasAuto && row.Chosen != row.Auto)
                    parts.Add("differs from the unit's connection size (" + row.Auto + ")");

                if (row.Kind == SegmentKind.ToOutdoor && row.HasChosen && row.HasAuto && row.Chosen != row.Auto)
                    parts.Add("differs from the size of " + row.OutdoorHp + " HP (" + row.Auto + ")");

                row.Warning = parts.Count == 0 ? null : string.Join("; ", parts);
            }

            if (missing > 0)
                result.Warnings.Add(missing + " indoor unit(s) have no capacity yet.");
            if (result.OutdoorWithoutHp > 0)
                result.Warnings.Add(result.OutdoorWithoutHp + " outdoor unit(s) have no HP yet.");
            AddOutdoorSystems(result, systems, mixed, rootNotOutdoor);

            if (sum > 0 && (result.Ratio < VrvTables.MinRatio - 1e-9 || result.Ratio > VrvTables.MaxRatio + 1e-9))
            {
                result.Warnings.Add(
                    "Connection ratio " + result.Ratio.ToString("0", CultureInfo.InvariantCulture)
                    + " % is outside " + VrvTables.MinRatio.ToString("0", CultureInfo.InvariantCulture) + "-"
                    + VrvTables.MaxRatio.ToString("0", CultureInfo.InvariantCulture) + " % ("
                    + sum.ToString(CultureInfo.InvariantCulture) + " of "
                    + result.OduIndex.ToString(CultureInfo.InvariantCulture) + " at "
                    + result.Hp.ToString(CultureInfo.InvariantCulture) + " HP).");
            }

            if (result.HpIsDefault && systems[0].Hp == 0 && sum > VrvTables.OduIndex(result.Hp))
                result.Warnings.Add("The indoor total is above the largest outdoor unit (" + result.Hp + " HP).");

            foreach (SegmentSizing row in result.Segments)
            {
                if (row.Warning != null && row.UnitsWithoutCapacity == 0)
                    result.Warnings.Add("S" + (row.Index + 1) + ": " + row.Warning + ".");
            }

            AddNotes(result, index, topology);
            AddOutdoorNotes(result, topology, mainHp);
            AddKits(result, topology, below, above, mixed[0] || rootNotOutdoor[0]);
            AddLongest(result, topology, outdoor);

            bool allSized = result.Segments.Count > 0;
            foreach (SegmentSizing row in result.Segments)
            {
                if (!row.HasChosen)
                    allSized = false;
            }

            result.CanApply = missing == 0 && result.OutdoorWithoutHp == 0 && allSized && endCount > 0;
            return result;
        }

        // The outdoor units and the joint kit of each network, and the networks that cannot be right.
        private static void AddOutdoorSystems(SizingResult result, Side[] systems, bool[] mixed, bool[] rootNotOutdoor)
        {
            for (int s = 0; s < systems.Length; s++)
            {
                Side side = systems[s];
                if (side.Outdoor == 0)
                    continue;

                OutdoorSystem system = new OutdoorSystem { System = s, Units = side.Outdoor, Hp = side.Hp };
                system.Kit = VrvTables.OutdoorKit(side.Outdoor);
                result.Outdoor.Add(system);

                if (mixed[s])
                {
                    system.Kit = null;
                    result.Warnings.Add(
                        "Indoor units or free ends stand on both sides of the outdoor units: this is not one system. The "
                        + "pipes between the outdoor units have no automatic size; check the drawing.");
                }
                else if (rootNotOutdoor[s])
                {
                    result.Warnings.Add(
                        "The root is not on an outdoor unit, but another pipe end is, and there are indoor units or free "
                        + "ends too: run again and pick the outdoor unit as the root. The pipes toward the root have no "
                        + "automatic size.");
                }
                else if (side.Others == 0)
                {
                    result.Warnings.Add(
                        "Every pipe end is on an outdoor unit: no pipe leads to the indoor units or the shaft. The pipes "
                        + "are sized by the smaller side only.");
                }

                if (side.Outdoor > 3)
                {
                    result.Warnings.Add(
                        side.Outdoor + " outdoor units (" + side.Hp + " HP) are joined in one system: Daikin joins at most "
                        + "3 modules, so no outdoor kit is named.");
                }
            }
        }

        // Pipe sizes taken by an HP the Daikin manuals do not confirm. The HP of the header has its own note at 4 and 6 HP.
        private static void AddOutdoorNotes(SizingResult result, NetworkTopology topology, int[] mainHp)
        {
            HashSet<int> seen = new HashSet<int>();
            foreach (SegmentSizing row in result.Segments)
            {
                if (row.OutdoorHp == 0)
                    continue;
                int hp = row.Kind == SegmentKind.Main ? mainHp[topology.Segments[row.Index].System] : row.OutdoorHp;
                if (!seen.Add(hp))
                    continue;
                if (hp > VrvTables.LargestConfirmedHp)
                {
                    result.Notes.Add(
                        "The pipe size of " + hp + " HP is unconfirmed: the Daikin manuals used here end at "
                        + VrvTables.LargestConfirmedHp + " HP.");
                }
                else if (VrvTables.IsMainUnconfirmed(hp) && hp != result.Hp)
                {
                    result.Notes.Add("The pipe size of " + hp + " HP is unconfirmed in the tables.");
                }
            }
        }

        private static void AddNotes(SizingResult result, int[] index, NetworkTopology topology)
        {
            HashSet<int> seen = new HashSet<int>();
            foreach (int value in index)
            {
                if (value > 0 && VrvTables.IsUnitUnconfirmed(value) && seen.Add(value))
                {
                    result.Notes.Add(
                        "Indoor index " + value + " (" + VrvTables.NominalKw(value).ToString("0.0", CultureInfo.InvariantCulture)
                        + " kW) is unconfirmed in the tables.");
                }
            }

            if (VrvTables.IsMainUnconfirmed(result.Hp))
                result.Notes.Add("The main pipe size of " + result.Hp + " HP is unconfirmed in the tables.");

            foreach (SegmentSizing row in result.Segments)
            {
                if (row.Kind == SegmentKind.BetweenRefnets && VrvTables.IsBetweenUnconfirmed(row.TotalIndex))
                {
                    result.Notes.Add("S" + (row.Index + 1) + ": the liquid size above index 920 is unconfirmed in the tables.");
                    break;
                }
            }
        }

        private static void AddKits(SizingResult result, NetworkTopology topology, Side[] below, Side[] above, bool notOneSystem)
        {
            foreach (TopologyRefnet refnet in topology.Refnets)
            {
                if (refnet.UpSegment < 0 || refnet.UpSegment >= result.Segments.Count || notOneSystem)
                    continue;

                // A refnet block of an earlier run between outdoor units: the outdoor kit belongs there.
                int toOutdoorOnly = above[refnet.UpSegment].OnlyOutdoor ? 1 : 0;
                foreach (int child in topology.Segments[refnet.UpSegment].Children)
                    toOutdoorOnly += below[child].OnlyOutdoor ? 1 : 0;
                if (toOutdoorOnly >= 2)
                {
                    result.Warnings.Add(
                        "R" + (refnet.Index + 1) + " is a refnet that joins outdoor units: an outdoor kit belongs there. "
                        + "Replace the block.");
                    continue;
                }

                SegmentSizing up = result.Segments[refnet.UpSegment];
                bool first = up.Kind == SegmentKind.Main;
                result.Kits.Add(new RefnetKit
                {
                    Refnet = refnet.Index,
                    TotalIndex = up.TotalIndex,
                    First = first,
                    Kit = first ? VrvTables.FirstKit(result.Hp) : VrvTables.LaterKit(up.TotalIndex)
                });
            }
        }

        // From the picked root; to the outdoor units only when there is no other end (a line from the shaft).
        private static void AddLongest(SizingResult result, NetworkTopology topology, bool[] outdoor)
        {
            bool toOutdoor = !topology.Ends.Exists(e => e.System == 0 && !outdoor[e.Index]);
            foreach (TopologyEnd end in topology.Ends)
            {
                if (end.System != 0 || (outdoor[end.Index] && !toOutdoor))
                    continue;
                double equivalent = end.PipeLength + VrvTables.RefnetEquivalentLength * end.Refnets;
                if (equivalent > result.LongestEquivalent)
                {
                    result.LongestEquivalent = equivalent;
                    result.LongestPipe = end.PipeLength;
                    result.LongestUnit = end.Index;
                }
            }
        }
    }

    // ------------------------------------------------------------------------------------------------

    public sealed class SizeLabelPlacement
    {
        public Vec2 Position;
        /// <summary>Text rotation in radians, in (-pi/2, pi/2], so the text reads from the left or from below.</summary>
        public double Rotation;
        public string Text;
    }

    public static class SizeLabels
    {
        /// <summary>
        /// Places a size label: the midpoint of the longest straight piece of the polyline, offset to
        /// one side (the left of the reading direction), rotated along the piece and kept readable.
        /// </summary>
        public static bool TryPlace(IList<Vec2> points, double offset, string text, out SizeLabelPlacement placement)
        {
            placement = null;
            if (points == null || points.Count < 2)
                return false;

            int best = -1;
            double bestLength = 1e-9;
            for (int i = 0; i + 1 < points.Count; i++)
            {
                double length = points[i].DistanceTo(points[i + 1]);
                if (length > bestLength + 1e-9)
                {
                    bestLength = length;
                    best = i;
                }
            }

            if (best < 0)
                return false;

            Vec2 a = points[best];
            Vec2 b = points[best + 1];
            double angle = Math.Atan2(b.Y - a.Y, b.X - a.X);
            const double edge = 1e-9;
            if (angle > Math.PI / 2 + edge)
                angle -= Math.PI;
            else if (angle <= -Math.PI / 2 + edge)
                angle += Math.PI;

            Vec2 middle = (a + b) / 2;
            Vec2 reading = Vec2.FromAngle(angle);
            placement = new SizeLabelPlacement
            {
                Position = middle + reading.Left * offset,
                Rotation = angle,
                Text = text
            };
            return true;
        }
    }
}
