using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace HvacAiCadAddin.Sizing
{
    // AutoCAD-free core of HVACSUMTEXT: reads the one number of a text (flow and kW units, also inside a label, with the rules of FlowText;
    // a few more units and plain numbers only when they are the whole text) and adds the numbers up per unit, as written: units never mix and
    // nothing is converted. A text whose number is missing or not clear is skipped and reported, never guessed.

    /// <summary>The number of one text.</summary>
    public sealed class SumTextReading
    {
        public double Value;
        /// <summary>The unit that groups the spellings of one unit ("CMH" for CMH, m3/h, m³/h); "" for a plain number.</summary>
        public string Key = "";
        /// <summary>The unit as written.</summary>
        public string Unit = "";
    }

    /// <summary>The total of one unit, shown in the first spelling met.</summary>
    public sealed class SumTextTotal
    {
        public string Key;
        public string Unit;
        public double Total;
        public int Count;

        /// <summary>"3600 CMH", "12.5": invariant, no thousands separator, up to 3 decimals, so HVACSUMTEXT can read it again.</summary>
        public string Text
        {
            get
            {
                double rounded = Math.Round(Total, 3, MidpointRounding.AwayFromZero);
                string number = (rounded == 0 ? 0 : rounded).ToString("0.###", CultureInfo.InvariantCulture);
                return Unit.Length == 0 ? number : number + " " + Unit;
            }
        }
    }

    public sealed class SumTextResult
    {
        private const int MaxSkippedShown = 10;
        private const int MaxSkippedLength = 40;

        /// <summary>One total per unit, in the order the units were met.</summary>
        public readonly List<SumTextTotal> Totals = new List<SumTextTotal>();
        /// <summary>The skipped texts as shown: quoted, on one line, with a note when the text holds more than one number.</summary>
        public readonly List<string> Skipped = new List<string>();
        /// <summary>The place of the first summed text in the list given; -1 when none was summed.</summary>
        public int First = -1;

        /// <summary>"Total: 3600 CMH (6 texts)"; several units are separated by semicolons.</summary>
        public string TotalLine
        {
            get
            {
                return "Total: " + string.Join("; ", Totals.Select(t => string.Format(CultureInfo.InvariantCulture, "{0} ({1} text{2})",
                    t.Text, t.Count, t.Count == 1 ? "" : "s")));
            }
        }

        /// <summary>"Skipped 2 text(s): "500x400", "FCU-01"" with ten contents at most; "" when nothing was skipped.</summary>
        public string SkippedLine
        {
            get
            {
                if (Skipped.Count == 0)
                    return "";
                return string.Format(CultureInfo.InvariantCulture, "Skipped {0} text(s): ", Skipped.Count)
                    + string.Join(", ", Skipped.Take(MaxSkippedShown)) + (Skipped.Count > MaxSkippedShown ? ", ..." : "");
            }
        }

        internal void Skip(string text, bool unclear)
        {
            string flat = Regex.Replace(text, @"\s+", " ").Trim();
            if (flat.Length > MaxSkippedLength)
                flat = flat.Substring(0, MaxSkippedLength) + "...";
            Skipped.Add("\"" + flat + "\"" + (unclear ? " (more than one number)" : ""));
        }
    }

    public static class SumText
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        // Units read only when number + unit is the whole text ("25 Pa"); inside a label they are sizes or notes ("500x400 mm / 3600 CMH").
        private static readonly Regex Whole = new Regex(@"^([\d.,]+)\s*(mm|cm|m2|m²|m3|m³|m|kg|w|hp|pa|%|btu/h)?$", Options);

        // What stands right before a reading when its number is only a part of what is written: "2x600 CMH", "500x400 CMH" ...
        private static readonly Regex Times = new Regex(@"\d\s*[x×*]\s*$", Options);
        // ... or "1 200 CMH", thousands set apart by a space, at the start of a line or after a separator ("AHU 1 200 CMH" stays 200 CMH).
        private static readonly Regex SpacedThousands = new Regex(@"(?:^|[\r\n/:;=(]|- )[ \u00A0]*[1-9]\d{0,2}(?:[ \u00A0]\d{3})*[ \u00A0]$", Options);

        /// <summary>
        /// The text without the codes a drawing text may hold: %%u, %%o, %%k (underline ...) are dropped; %%d, %%c, %%p, %%% and \U+00B3 become
        /// their character. The format codes of an MTEXT are FlowText.Clean's (the command hands over the plain text of the CAD instead).
        /// </summary>
        public static string Plain(string text)
        {
            string plain = Regex.Replace(text ?? "", @"\\U\+([0-9A-F]{4})",
                m => ((char)int.Parse(m.Groups[1].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)).ToString(), Options);
            plain = Regex.Replace(plain, "%%([uokdcp%])", m =>
            {
                switch (m.Groups[1].Value.ToUpperInvariant())
                {
                    case "D": return "°";
                    case "C": return "Ø";
                    case "P": return "±";
                    case "%": return "%";
                    default: return "";
                }
            }, Options);
            return FlowText.Clean(plain).Trim();
        }

        /// <summary>The number of one text; unclear = the text holds numbers with a unit, but not clearly one.</summary>
        public static bool TryRead(string text, out SumTextReading reading, out bool unclear)
        {
            reading = null;
            unclear = false;
            string plain = Plain(text);
            // A sign counts only at the very start, glued to the number; elsewhere a dash is punctuation ("Fan - 600 CMH").
            bool signed = plain.Length > 1 && "+-\u2212".IndexOf(plain[0]) >= 0 && (char.IsDigit(plain[1]) || plain[1] == '.' || plain[1] == ',');
            double sign = signed && plain[0] != '+' ? -1 : 1;
            string body = signed ? plain.Substring(1) : plain;

            double value;
            Match whole = Whole.Match(body);
            if (whole.Success)
            {
                if (!TryNumber(whole.Groups[1].Value, out value))
                    return false;
                string unit = whole.Groups[2].Value;
                reading = new SumTextReading { Value = sign * value, Unit = unit, Key = unit.ToUpperInvariant().Replace('²', '2').Replace('³', '3') };
                return true;
            }

            List<FlowReading> found = FlowText.FindAll(body);
            if (found.Count == 0)
                return false;
            FlowReading flow = found[0];
            string before = body.Substring(0, flow.Index);
            unclear = found.Count > 1 || Times.IsMatch(before)
                || (Regex.IsMatch(flow.Written, @"^\d{3}(?!\d)") && SpacedThousands.IsMatch(before));
            if (unclear || !TryNumber(flow.Written, out value))
                return false;
            reading = new SumTextReading { Value = flow.Index == 0 ? sign * value : value, Unit = flow.WrittenUnit, Key = KeyOf(flow.Unit) };
            return true;
        }

        /// <summary>Adds up the texts (null = no content) per unit, in the order given.</summary>
        public static SumTextResult Sum(IList<string> texts)
        {
            SumTextResult result = new SumTextResult();
            for (int i = 0; i < texts.Count; i++)
            {
                SumTextReading reading;
                bool unclear;
                if (!TryRead(texts[i], out reading, out unclear))
                {
                    result.Skip(Plain(texts[i]), unclear);
                    continue;
                }

                if (result.First < 0)
                    result.First = i;
                SumTextTotal total = result.Totals.FirstOrDefault(t => t.Key == reading.Key);
                if (total == null)
                {
                    total = new SumTextTotal { Key = reading.Key, Unit = reading.Unit };
                    result.Totals.Add(total);
                }

                total.Total += reading.Value;
                total.Count++;
            }

            return result;
        }

        // FlowText's number rule ("1,200" = 1200, "1,2" = "1.2" = 1.2), except that "0,125" is 0.125: thousands never start with a 0.
        private static bool TryNumber(string written, out double value)
        {
            return FlowText.TryNumber(Regex.IsMatch(written, @"^0+,\d+$") ? written.Replace(',', '.') : written, out value);
        }

        // The spellings of one unit of FlowText (upper case, m³ already m3).
        private static string KeyOf(string unit)
        {
            switch (unit)
            {
                case "M3/H":
                case "M3/HR":
                case "M3H": return "CMH";
                case "L/SEC":
                case "LPS": return "L/S";
                case "L/MIN": return "LPM";
                default: return unit;
            }
        }
    }
}
