using System;
using System.Collections.Generic;
using System.Linq;
using HvacAiCadAddin.SheetSets;

namespace DuctCoreTests
{
    /// <summary>HVACSHEETRENAME core: patterns, find / replace, the checks and the rename order (docs/SHEET_RENAME_PLAN.md, approved 25/12).</summary>
    internal static class SheetRenameTests
    {
        private const string A = @"C:\set\A.dwg";
        private const string B = @"C:\set\B.dwg";

        // SSM order: 01 (A, L-A1), 02 (A, L-A2), subset Mech: 03 (B, L-B1), 04 (B, L-B2); A also has a layout "Spare" outside the set.
        private static List<SheetEntry> Set()
        {
            return new List<SheetEntry>
            {
                Sheet("s1", 0, "01", "Ground floor", "L-A1", A),
                Sheet("s2", 0, "02", "First floor", "L-A2", A),
                new SheetEntry { Id = "sub", IsSubset = true, Name = "Mech" },
                Sheet("s3", 1, "03", "Chiller plant", "L-B1", B),
                Sheet("s4", 1, "04", "Roof plant", "L-B2", B)
            };
        }

        private static SheetEntry Sheet(string id, int depth, string number, string title, string layout, string dwg)
        {
            return new SheetEntry { Id = id, Depth = depth, Number = number, Title = title, Layout = layout, DwgPath = dwg };
        }

        private static SheetDwgInfo Info(string path)
        {
            if (SheetRename.DwgKey(path) == SheetRename.DwgKey(A))
                return new SheetDwgInfo { Exists = true, Layouts = new List<string> { "Model", "L-A1", "L-A2", "Spare" } };
            if (SheetRename.DwgKey(path) == SheetRename.DwgKey(B))
                return new SheetDwgInfo { Exists = true, Layouts = new List<string> { "Model", "L-B1", "L-B2" } };
            return new SheetDwgInfo { Exists = false };
        }

        private static List<SheetRenameRow> Plan(SheetRenameSettings settings, params string[] ids)
        {
            return SheetRename.Plan(Set(), ids.Length == 0 ? new[] { "s1", "s2", "s3", "s4", "sub" } : ids, settings, Info);
        }

        private static SheetRenameSettings Pattern(SheetField field, string pattern, int start = 1, int step = 1, int digits = 2)
        {
            return new SheetRenameSettings { Field = field, Mode = SheetRenameMode.Pattern, Pattern = pattern, Start = start, Step = step, Digits = digits };
        }

        private static string Values(List<SheetRenameRow> rows)
        {
            return string.Join("|", rows.Select(r => r.NewValue));
        }

        private static string States(List<SheetRenameRow> rows)
        {
            return string.Join("|", rows.Select(r => r.State.ToString()));
        }

        internal static void Run()
        {
            Check.Case("sheetrename counter pattern", () =>
            {
                List<SheetRenameRow> rows = Plan(Pattern(SheetField.Number, "M-{n}"));
                Check.Equal("rows: sheets only, SSM order", "s1|s2|s3|s4", string.Join("|", rows.Select(r => r.Id)));
                Check.Equal("M-{n} digits 2", "M-01|M-02|M-03|M-04", Values(rows));
                Check.Equal("all ok", "Ok|Ok|Ok|Ok", States(rows));
                Check.Equal("old values", "01|02|03|04", string.Join("|", rows.Select(r => r.OldValue)));
                Check.Equal("status text", "OK", rows[0].Status);

                Check.Equal("start 10 step 5 digits 3", "M-010|M-015|M-020|M-025", Values(Plan(Pattern(SheetField.Number, "M-{n}", 10, 5, 3))));
                Check.Equal("{n:3} overrides digits", "M-001/1|M-002/2", Values(Plan(Pattern(SheetField.Number, "M-{n:3}/{n:0}", 1, 1, 2), "s1", "s2")));
                Check.Equal("digits 0: no zeros", "M-9|M-10", Values(Plan(Pattern(SheetField.Number, "M-{n}", 9, 1, 0), "s1", "s2")));
                Check.Equal("negative step", "M-02|M-01|M-00|M--01", Values(Plan(Pattern(SheetField.Number, "M-{n}", 2, -1, 2))));
                Check.Equal("counter in the order of the selected rows (SSM order, not the order given)", "N-01|N-02",
                    Values(SheetRename.Plan(Set(), new[] { "s4", "s2" }, Pattern(SheetField.Number, "N-{n}"), Info)));
                Check.Equal("FormatCounter -5 digits 2", "-05", SheetRename.FormatCounter(-5, 2));
                Check.Equal("FormatCounter 123 digits 2", "123", SheetRename.FormatCounter(123, 2));
            });

            Check.Case("sheetrename placeholders", () =>
            {
                Check.Equal("old values", "03 Chiller plant [L-B1]|04 Roof plant [L-B2]",
                    Values(Plan(Pattern(SheetField.Title, "{number} {title} [{layout}]"), "s3", "s4")));
                Check.Equal("case of placeholder names ignored", "Ground floor - 01", Values(Plan(Pattern(SheetField.Title, "{TITLE} - {Number}"), "s1")));
                Check.Equal("braces", "{01}", Values(Plan(Pattern(SheetField.Number, "{{{number}}}"), "s1")));
                Check.Equal("literal text only", "X|X", Values(Plan(Pattern(SheetField.Title, "X"), "s1", "s2")));

                List<SheetRenameRow> unknown = Plan(Pattern(SheetField.Title, "{floor} {n}"), "s1", "s2");
                Check.Equal("unknown placeholder: every row invalid", "Invalid|Invalid", States(unknown));
                Check.Contains("unknown placeholder reason", unknown[0].Status, "unknown placeholder {floor}");
                Check.Contains("unclosed brace", Plan(Pattern(SheetField.Title, "A{n"), "s1")[0].Reason, "a { without its }");
                Check.Contains("lone closing brace", Plan(Pattern(SheetField.Title, "A}"), "s1")[0].Reason, "a } without its {");
                Check.Contains("{n:x} is unknown", Plan(Pattern(SheetField.Title, "{n:x}"), "s1")[0].Reason, "unknown placeholder");
            });

            Check.Case("sheetrename find replace", () =>
            {
                SheetRenameSettings replace = new SheetRenameSettings { Field = SheetField.Title, Mode = SheetRenameMode.Replace, Find = "floor", Replace = "level" };
                List<SheetRenameRow> rows = Plan(replace);
                Check.Equal("replaced where found", "Ground level|First level|Chiller plant|Roof plant", Values(rows));
                Check.Equal("not found = not applied", "Ok|Ok|Invalid|Invalid", States(rows));
                Check.Equal("not found reason", "Not applied: the Find text is not in this value", rows[2].Status);

                replace.Find = "FLOOR";
                Check.Equal("case ignored", "Ground level", Plan(replace, "s1")[0].NewValue);
                replace.MatchCase = true;
                Check.Equal("match case: not found", SheetRowState.Invalid, Plan(replace, "s1")[0].State);

                bool found;
                Check.Equal("every occurrence", "x-B-x-B", SheetRename.ReplaceAll("A-B-A-B", "A", "x", true, out found));
                Check.True("found", found);
                Check.Equal("replace with nothing", "BB", SheetRename.ReplaceAll("ABAB", "a", "", false, out found));
                Check.Equal("tr-TR safe: i and I match without culture", "xx", SheetRename.ReplaceAll("iI", "i", "x", false, out found));
                Check.Equal("no rescan of the replacement", "aaaa", SheetRename.ReplaceAll("aa", "a", "aa", true, out found));

                SheetRenameSettings empty = new SheetRenameSettings { Field = SheetField.Title, Mode = SheetRenameMode.Replace, Find = "" };
                Check.Equal("empty find", "Not applied: the Find text is empty", Plan(empty, "s1")[0].Status);
            });

            Check.Case("sheetrename empty and unchanged", () =>
            {
                Check.Equal("empty pattern", "Not applied: the new value is empty", Plan(Pattern(SheetField.Title, ""), "s1")[0].Status);
                Check.Equal("only spaces", "Not applied: the new value is empty", Plan(Pattern(SheetField.Title, "   "), "s1")[0].Status);
                Check.Equal("unchanged", "Not applied: unchanged", Plan(Pattern(SheetField.Title, "{title}"), "s1")[0].Status);
                Check.Equal("case change is a change (title)", SheetRowState.Ok,
                    Plan(new SheetRenameSettings { Field = SheetField.Title, Mode = SheetRenameMode.Replace, Find = "ground", Replace = "GROUND", MatchCase = false }, "s1")[0].State);
                Check.Equal("nothing selected: no rows", 0, Plan(Pattern(SheetField.Title, "X"), "sub").Count);
            });

            Check.Case("sheetrename layout names", () =>
            {
                Check.Equal("valid", null, SheetRename.LayoutNameProblem("M-01 Ground floor"));
                Check.Equal("valid Vietnamese", null, SheetRename.LayoutNameProblem("Mặt bằng tầng 1"));
                Check.Equal("valid ' . # ~ _ -", null, SheetRename.LayoutNameProblem("A'B.C#D~E_F-G"));
                Check.Equal("255 characters", null, SheetRename.LayoutNameProblem(new string('x', 255)));
                Check.Contains("256 characters", SheetRename.LayoutNameProblem(new string('x', 256)), "at most 255");
                Check.Contains("leading space", SheetRename.LayoutNameProblem(" A"), "start or end with a space");
                Check.Contains("trailing space (ZWCAD would accept it, the core does not)", SheetRename.LayoutNameProblem("A "), "start or end with a space");
                Check.Contains("tab", SheetRename.LayoutNameProblem("A\tB"), "control character");
                foreach (char c in "<>/\\\":;?*|,=`")
                    Check.Contains("refused " + c, SheetRename.LayoutNameProblem("A" + c + "B"), "cannot hold the character " + c);
                Check.Contains("Model", SheetRename.LayoutNameProblem("Model"), "model space");
                Check.Contains("MODEL", SheetRename.LayoutNameProblem("mODEL"), "model space");
                Check.Equal("Model 2 is fine", null, SheetRename.LayoutNameProblem("Model 2"));

                List<SheetRenameRow> bad = Plan(Pattern(SheetField.Layout, "{layout}|x"), "s1");
                Check.Equal("invalid layout row", SheetRowState.Invalid, bad[0].State);
                Check.Contains("invalid layout reason", bad[0].Status, "cannot hold the character |");
            });

            Check.Case("sheetrename layout duplicates in one DWG", () =>
            {
                List<SheetRenameRow> same = Plan(Pattern(SheetField.Layout, "Plan"), "s1", "s2");
                Check.Equal("two layouts of A get one name", "Invalid|Invalid", States(same));
                Check.Contains("duplicate reason", same[0].Reason, "already has (or gets) a layout named \"Plan\"");

                Check.Equal("same name in two DWGs is fine", "Ok|Ok", States(Plan(Pattern(SheetField.Layout, "Plan"), "s1", "s3")));
                Check.Equal("layout outside the set counts (Spare)", SheetRowState.Invalid, Plan(Pattern(SheetField.Layout, "spare"), "s1")[0].State);
                Check.Equal("not selected layout of the set counts (L-A2)", SheetRowState.Invalid, Plan(Pattern(SheetField.Layout, "L-A2"), "s1")[0].State);
                List<SheetEntry> swapSet = Set();
                swapSet[0].Title = "L-A2";
                swapSet[1].Title = "L-A1";
                Check.Equal("swap L-A1 <-> L-A2 is fine", "Ok|Ok",
                    States(SheetRename.Plan(swapSet, new[] { "s1", "s2" }, Pattern(SheetField.Layout, "{title}"), Info)));
                Check.Equal("pattern with counter: distinct names", "Ok|Ok|Ok|Ok", States(Plan(Pattern(SheetField.Layout, "M-{n} {title}"))));
                Check.Equal("case only change of the own name is fine", SheetRowState.Ok,
                    Plan(new SheetRenameSettings { Field = SheetField.Layout, Mode = SheetRenameMode.Replace, Find = "l-a1", Replace = "l-a1" }, "s1")[0].State);

                // a row that is not applied keeps its old name, which another row wanted: that row is then refused too
                List<SheetRenameRow> chain = SheetRename.Plan(Set(), new[] { "s1", "s2" }, new SheetRenameSettings
                {
                    Field = SheetField.Layout, Mode = SheetRenameMode.Replace, Find = "A1", Replace = "A2"
                }, Info);
                Check.Equal("chain: s1 -> L-A2 while L-A2 stays", "Invalid|Invalid", States(chain));
            });

            Check.Case("sheetrename DWG state", () =>
            {
                Func<string, SheetDwgInfo> missing = p => new SheetDwgInfo { Exists = false };
                Check.Equal("missing DWG", "Not applied: the DWG file is missing",
                    SheetRename.Plan(Set(), new[] { "s1" }, Pattern(SheetField.Layout, "X"), missing)[0].Status);
                Func<string, SheetDwgInfo> readOnly = p => new SheetDwgInfo { Exists = true, ReadOnly = true, Layouts = { "L-A1" } };
                Check.Equal("read-only DWG", "Not applied: the DWG file is read-only",
                    SheetRename.Plan(Set(), new[] { "s1" }, Pattern(SheetField.Layout, "X"), readOnly)[0].Status);
                Func<string, SheetDwgInfo> openHere = p => new SheetDwgInfo { Exists = true, ReadOnly = true, OpenInCad = true, Layouts = { "L-A1", "L-A2" } };
                Check.Equal("open in the CAD: read-only does not matter", SheetRowState.Ok,
                    SheetRename.Plan(Set(), new[] { "s1" }, Pattern(SheetField.Layout, "X"), openHere)[0].State);
                Func<string, SheetDwgInfo> busy = p => new SheetDwgInfo { Exists = true, Problem = "the DWG file is open in another program or by another user", Layouts = { "L-A1" } };
                Check.Contains("locked by another user", SheetRename.Plan(Set(), new[] { "s1" }, Pattern(SheetField.Layout, "X"), busy)[0].Status, "another program");
                Func<string, SheetDwgInfo> noLayout = p => new SheetDwgInfo { Exists = true, Layouts = { "Other" } };
                Check.Contains("layout not in the DWG", SheetRename.Plan(Set(), new[] { "s1" }, Pattern(SheetField.Layout, "X"), noLayout)[0].Status, "has no layout \"L-A1\"");
                Check.Equal("title field never reads the DWG", SheetRowState.Ok,
                    SheetRename.Plan(Set(), new[] { "s1" }, Pattern(SheetField.Title, "X"), missing)[0].State);
                List<SheetEntry> noDwg = Set();
                noDwg[0].DwgPath = "";
                Check.Equal("sheet without DWG", "Not applied: the sheet has no DWG file",
                    SheetRename.Plan(noDwg, new[] { "s1" }, Pattern(SheetField.Layout, "X"), Info)[0].Status);
            });

            Check.Case("sheetrename number duplicates warn", () =>
            {
                List<SheetRenameRow> rows = Plan(Pattern(SheetField.Number, "M-01"), "s1", "s2");
                Check.Equal("same number twice: warning, still applied", "Warning|Warning", States(rows));
                Check.True("warning applies", rows.All(r => r.Applies));
                Check.Contains("warning text", rows[0].Status, "Warning: another sheet of the set has the number \"M-01\" (the Sheet Set Manager allows it)");
                Check.Equal("clash with a sheet not selected", SheetRowState.Warning, Plan(Pattern(SheetField.Number, "04"), "s1")[0].State);
                Check.Equal("no clash", "Ok|Ok", States(Plan(Pattern(SheetField.Number, "M-{n}"), "s1", "s2")));
                Check.Equal("duplicate titles are fine", "Ok|Ok", States(Plan(Pattern(SheetField.Title, "Plan"), "s1", "s2")));
            });

            Check.Case("sheetrename rename steps", () =>
            {
                List<LayoutRenameStep> direct = SheetRename.RenameSteps(new List<KeyValuePair<string, string>> { Pair("L-A1", "P1"), Pair("L-A2", "P2") },
                    new[] { "Model", "L-A1", "L-A2" });
                Check.Equal("direct", "L-A1>P1|L-A2>P2", Steps(direct));
                List<LayoutRenameStep> swap = SheetRename.RenameSteps(new List<KeyValuePair<string, string>> { Pair("L-A1", "L-A2"), Pair("L-A2", "L-A1") },
                    new[] { "Model", "L-A1", "L-A2" });
                Check.Equal("swap through temporary names", "L-A1>HVACSHEETRENAME tmp 1|L-A2>HVACSHEETRENAME tmp 2|HVACSHEETRENAME tmp 1>L-A2|HVACSHEETRENAME tmp 2>L-A1", Steps(swap));
                List<LayoutRenameStep> caseOnly = SheetRename.RenameSteps(new List<KeyValuePair<string, string>> { Pair("plan", "PLAN") }, new[] { "plan" });
                Check.Equal("case only: direct", "plan>PLAN", Steps(caseOnly));
                List<LayoutRenameStep> taken = SheetRename.RenameSteps(new List<KeyValuePair<string, string>> { Pair("A", "B"), Pair("B", "C") },
                    new[] { "A", "B", "HVACSHEETRENAME tmp 1" });
                Check.Equal("temporary name skips taken names", "A>HVACSHEETRENAME tmp 2|B>HVACSHEETRENAME tmp 3|HVACSHEETRENAME tmp 2>B|HVACSHEETRENAME tmp 3>C", Steps(taken));
            });

            Check.Case("sheetrename settings and report", () =>
            {
                SheetRenameSettings settings = new SheetRenameSettings
                {
                    Field = SheetField.Layout, Mode = SheetRenameMode.Replace, Pattern = "M-{n:3} = {title}", Start = -4, Step = 10, Digits = 3,
                    Find = " a=b ", Replace = "c", MatchCase = true
                };
                SheetRenameSettings back = SheetRenameSettings.Deserialize(settings.Serialize());
                Check.Equal("field", SheetField.Layout, back.Field);
                Check.Equal("mode", SheetRenameMode.Replace, back.Mode);
                Check.Equal("pattern with = kept", "M-{n:3} = {title}", back.Pattern);
                Check.Equal("start", -4, back.Start);
                Check.Equal("step", 10, back.Step);
                Check.Equal("digits", 3, back.Digits);
                Check.Equal("find spaces kept", " a=b ", back.Find);
                Check.Equal("replace", "c", back.Replace);
                Check.True("match case", back.MatchCase);
                SheetRenameSettings junk = SheetRenameSettings.Deserialize("field=Size\nmode=x\ndigits=99\nstart=abc\nstep=1.5\n");
                Check.Equal("bad field keeps default", SheetField.Title, junk.Field);
                Check.Equal("bad digits keeps default", 2, junk.Digits);
                Check.Equal("bad start keeps default", 1, junk.Start);
                Check.Equal("bad step keeps default", 1, junk.Step);
                Check.Equal("defaults", "Title|Pattern||1|1|2", string.Join("|", new SheetRenameSettings().Field, new SheetRenameSettings().Mode,
                    new SheetRenameSettings().Pattern, new SheetRenameSettings().Start, new SheetRenameSettings().Step, new SheetRenameSettings().Digits));

                Check.Equal("report", "Changed 2, skipped 1.\n  03 Chiller plant: the DWG file is read-only",
                    SheetRename.Report(2, new List<KeyValuePair<string, string>> { Pair("03 Chiller plant", "the DWG file is read-only") }));
                Check.Equal("label", "03 Chiller plant", SheetRename.SheetLabel(Set()[3]));
                Check.Equal("label without number and title", "L-X", SheetRename.SheetLabel(new SheetEntry { Layout = "L-X" }));
                Check.Equal("dwg key", SheetRename.DwgKey(@"c:\SET\a.dwg"), SheetRename.DwgKey(@"C:/set/A.DWG"));
            });
        }

        private static KeyValuePair<string, string> Pair(string a, string b)
        {
            return new KeyValuePair<string, string>(a, b);
        }

        private static string Steps(List<LayoutRenameStep> steps)
        {
            return string.Join("|", steps.Select(s => s.From + ">" + s.To));
        }
    }
}
