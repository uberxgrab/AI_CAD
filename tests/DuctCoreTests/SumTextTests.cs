using System.Linq;
using HvacAiCadAddin.Sizing;

namespace DuctCoreTests
{
    /// <summary>HVACSUMTEXT: which number a text holds, the totals per unit and the two command-line messages (from the approved rules, 16/12).</summary>
    internal static class SumTextTests
    {
        internal static void Run()
        {
            Check.Case("sumtext numbers", () =>
            {
                Reads("600", 600, "");
                Reads("12.5", 12.5, "");
                Reads("-3", -3, "");
                Reads("−3", -3, "");
                Reads("+3", 3, "");
                Reads("  42 ", 42, "");
                Reads("1,200", 1200, "");
                Reads("1,200,000", 1200000, "");
                Reads("1,200.5", 1200.5, "");
                Reads("1.200", 1.2, "");
                Reads("1,2", 1.2, "");
                Reads("0,125", 0.125, "");
            });

            Check.Case("sumtext number and unit", () =>
            {
                Reads("600 CMH", 600, "CMH");
                Reads("600CMH", 600, "CMH");
                Reads("600 m3/h", 600, "CMH", "m3/h");
                Reads("600 m³/h", 600, "CMH", "m³/h");
                Reads("4.5 kW", 4.5, "KW", "kW");
                Reads("1,200 kW", 1200, "KW", "kW");
                Reads("0,125 kW", 0.125, "KW", "kW");
                Reads("-3.5 kW", -3.5, "KW", "kW");
                Reads("250 L/s", 250, "L/S", "L/s");
                Reads("250 lps", 250, "L/S", "lps");
                Reads("6.32 LPM", 6.32, "LPM");
                Reads("10 l/min", 10, "LPM", "l/min");
                foreach (string unit in new[] { "mm", "cm", "m", "m2", "m3", "kg", "W", "HP", "Pa", "%", "BTU/h" })
                {
                    Reads("25 " + unit, 25, unit.ToUpperInvariant(), unit);
                    Reads("25" + unit, 25, unit.ToUpperInvariant(), unit);
                }

                Reads("12.5 m²", 12.5, "M2", "m²");
                Reads("2 m³", 2, "M3", "m³");
            });

            Check.Case("sumtext labels", () =>
            {
                Reads("500x400 / 3600 CMH", 3600, "CMH");
                Reads("500x400\n3600 CMH", 3600, "CMH");
                Reads("500x400\r\n3600 CMH", 3600, "CMH");
                Reads("500x400 3600 CMH", 3600, "CMH");
                Reads("500x400 360 CMH", 360, "CMH");
                Reads("D300 / 600 CMH", 600, "CMH");
                Reads("D300 600 CMH", 600, "CMH");
                Reads("AHU-01\n360 CMH", 360, "CMH");
                Reads("Fan - 600 CMH", 600, "CMH");
                Reads("FCU-01-600 CMH", 600, "CMH");
                Reads("500x400 mm / 3600 CMH", 3600, "CMH");
                Reads("Q=1,200 CMH", 1200, "CMH");
            });

            Check.Case("sumtext format codes", () =>
            {
                Reads("%%u600 CMH%%u", 600, "CMH");
                Reads("%%U%%O12.5%%o", 12.5, "");
                Reads("%%c300 / 600 CMH", 600, "CMH");
                Reads("50%%%", 50, "%");
                Reads("12 m\\U+00B2", 12, "M2", "m²");
                Reads("{\\fArial|b0|i0|c0|p34;500x400\\P3600 CMH}", 3600, "CMH");
                Skips("%%c300", false);
                Skips("25%%d", false);
                Skips("%%p0.000", false);
            });

            Check.Case("sumtext skipped", () =>
            {
                foreach (string text in new[] { "500x400", "FCU-01", "Round D300", "PHONG NGU", "", "   ", null, "1 200", "15 kWh", "150 W/m2", "1.2.3", "-", "- 3", "." })
                    Skips(text, false);
                foreach (string text in new[]
                {
                    "600 CMH 200 CMH", "1200 CMH / 15 kW", "6.32 LPM\n390 m3/h",
                    "2x600 CMH", "2 x 600 CMH", "500x400 CMH", "1 200 CMH", "12 600 350 CMH", "500x400 / 1 200 CMH", "Fan - 1 200 CMH"
                })
                {
                    Skips(text, true);
                }
            });

            Check.Case("sumtext totals", () =>
            {
                SumTextResult one = SumText.Sum(new[] { "FCU-01", "600 CMH", "1,200 m3/h", "500x400 / 1800 cmh", "600 CMH 200 CMH" });
                Check.Equal("one unit", "Total: 3600 CMH (3 texts)", one.TotalLine);
                Check.Equal("skipped", "Skipped 2 text(s): \"FCU-01\", \"600 CMH 200 CMH\" (more than one number)", one.SkippedLine);
                Check.Equal("first summed text", 1, one.First);

                SumTextResult mixed = SumText.Sum(new[] { "0.1", "250 L/s", "600 CMH", "0.2", "25 Pa", "100 l/s", "3 m", "40 mm", "2 m2", "1.5 m²" });
                Check.Equal("units never mix", "Total: 0.3 (2 texts); 350 L/s (2 texts); 600 CMH (1 text); 25 Pa (1 text); 3 m (1 text); 40 mm (1 text); 3.5 m2 (2 texts)",
                    mixed.TotalLine);
                Check.Equal("nothing skipped", "", mixed.SkippedLine);

                SumTextResult none = SumText.Sum(Enumerable.Range(1, 12).Select(i => "FCU-" + i).ToList());
                Check.Equal("no total", 0, none.Totals.Count);
                Check.Equal("no first", -1, none.First);
                Check.Equal("ten contents", "Skipped 12 text(s): " + string.Join(", ", Enumerable.Range(1, 10).Select(i => "\"FCU-" + i + "\"")) + ", ...",
                    none.SkippedLine);
                Check.Equal("a long text is cut, on one line", "Skipped 1 text(s): \"A B " + new string('x', 36) + "...\"",
                    SumText.Sum(new[] { "A\r\nB " + new string('x', 60) }).SkippedLine);

                Check.Equal("no noise", "0.3", Total("0.1", "0.2"));
                Check.Equal("three decimals", "0.667", Total("0.6666"));
                Check.Equal("zeros dropped", "2.5", Total("1.25", "1.250"));
                Check.Equal("no thousands separator", "1234567.5 CMH", Total("1,234,567.5 CMH"));
                Check.Equal("zero", "0", Total("3", "-3"));
                Check.Equal("no minus zero", "0", Total("-0.0001"));
                Check.Equal("negative", "-1.5 kW", Total("-3.5 kW", "2 kW"));
                foreach (string text in new[] { "1234567.5 CMH", "-1.5 kW", "0.667", "25 Pa", "50 %", "12.25 m²" })
                    Check.Equal("the total is read again: " + text, text, Total(text));
            });
        }

        private static string Total(params string[] texts)
        {
            SumTextResult result = SumText.Sum(texts);
            return result.Totals.Count == 1 && result.Skipped.Count == 0 ? result.Totals[0].Text : result.TotalLine + " / " + result.SkippedLine;
        }

        private static void Reads(string text, double value, string key, string unit = null)
        {
            SumTextReading reading;
            bool unclear;
            bool read = SumText.TryRead(text, out reading, out unclear);
            Check.True("reads: " + text, read && !unclear);
            if (!read)
                return;
            Check.Near("value: " + text, value, reading.Value, 1e-9);
            Check.Equal("group: " + text, key, reading.Key);
            Check.Equal("unit: " + text, unit ?? key, reading.Unit);
        }

        private static void Skips(string text, bool unclear)
        {
            SumTextReading reading;
            bool found;
            Check.False("skips: " + text, SumText.TryRead(text, out reading, out found));
            Check.Equal("why: " + text, unclear, found);
        }
    }
}
