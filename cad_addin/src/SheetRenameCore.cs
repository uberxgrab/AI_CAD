using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace HvacAiCadAddin.SheetSets
{
    // AutoCAD-free core of HVACSHEETRENAME (docs/SHEET_RENAME_PLAN.md): the new value of every selected sheet from a pattern ({n} counter,
    // {title} {number} {layout}) or a find / replace, and the checks that keep a row from being applied (empty, unchanged, an invalid or
    // duplicate layout name in its DWG) or only warn (a number used twice in the set, which the Sheet Set Manager allows).

    /// <summary>The value of a sheet the command changes.</summary>
    public enum SheetField
    {
        Title,
        Layout,
        Number
    }

    public enum SheetRenameMode
    {
        Pattern,
        Replace
    }

    public enum SheetRowState
    {
        Ok,
        Warning,
        Invalid
    }

    /// <summary>A sheet or a subset of a sheet set, in the order of the Sheet Set Manager.</summary>
    public sealed class SheetEntry
    {
        /// <summary>The Sheet Set Manager object id ("g{GUID}").</summary>
        public string Id = "";
        public bool IsSubset;
        /// <summary>0 = directly in the sheet set; one more per subset.</summary>
        public int Depth;
        /// <summary>The subset name for a subset row.</summary>
        public string Name = "";
        public string Number = "";
        public string Title = "";
        public string Layout = "";
        /// <summary>The DWG of the layout as the sheet set resolves it (full path).</summary>
        public string DwgPath = "";

        public string Value(SheetField field)
        {
            switch (field)
            {
                case SheetField.Layout:
                    return Layout ?? "";
                case SheetField.Number:
                    return Number ?? "";
                default:
                    return Title ?? "";
            }
        }
    }

    /// <summary>What the CAD knows about the DWG of a sheet; built by the CAD side, cached per DWG.</summary>
    public sealed class SheetDwgInfo
    {
        public bool Exists;
        public bool ReadOnly;
        /// <summary>Open in this CAD: renamed in that document, which is not saved.</summary>
        public bool OpenInCad;
        /// <summary>Set when the file cannot be written (open in another program or by another user) or not read.</summary>
        public string Problem;
        /// <summary>Every layout name of the DWG (Model included), as stored.</summary>
        public List<string> Layouts = new List<string>();
    }

    public sealed class SheetRenameSettings
    {
        public SheetField Field = SheetField.Title;
        public SheetRenameMode Mode = SheetRenameMode.Pattern;
        public string Pattern = "";
        public int Start = 1;
        public int Step = 1;
        /// <summary>Digits of {n} (0 or 1 = no leading zeros); {n:k} sets them for one place.</summary>
        public int Digits = 2;
        public string Find = "";
        public string Replace = "";
        public bool MatchCase;

        public string Serialize()
        {
            StringBuilder text = new StringBuilder();
            Add(text, "field", Field.ToString());
            Add(text, "mode", Mode.ToString());
            Add(text, "pattern", Pattern);
            Add(text, "start", Start.ToString(CultureInfo.InvariantCulture));
            Add(text, "step", Step.ToString(CultureInfo.InvariantCulture));
            Add(text, "digits", Digits.ToString(CultureInfo.InvariantCulture));
            Add(text, "find", Find);
            Add(text, "replace", Replace);
            Add(text, "matchcase", MatchCase ? "1" : "0");
            return text.ToString();
        }

        /// <summary>Never throws: unknown keys and bad values keep the defaults. Values are kept as written (spaces count).</summary>
        public static SheetRenameSettings Deserialize(string text)
        {
            SheetRenameSettings settings = new SheetRenameSettings();
            if (string.IsNullOrEmpty(text))
                return settings;

            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                int equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;
                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1);
                int number;
                switch (key)
                {
                    case "field":
                        SheetField field;
                        if (Enum.TryParse(value.Trim(), true, out field) && Enum.IsDefined(typeof(SheetField), field))
                            settings.Field = field;
                        break;
                    case "mode":
                        SheetRenameMode mode;
                        if (Enum.TryParse(value.Trim(), true, out mode) && Enum.IsDefined(typeof(SheetRenameMode), mode))
                            settings.Mode = mode;
                        break;
                    case "pattern":
                        settings.Pattern = value;
                        break;
                    case "start":
                        if (TryInt(value, out number))
                            settings.Start = number;
                        break;
                    case "step":
                        if (TryInt(value, out number))
                            settings.Step = number;
                        break;
                    case "digits":
                        if (TryInt(value, out number) && number >= 0 && number <= SheetRename.MaxDigits)
                            settings.Digits = number;
                        break;
                    case "find":
                        settings.Find = value;
                        break;
                    case "replace":
                        settings.Replace = value;
                        break;
                    case "matchcase":
                        settings.MatchCase = value.Trim() == "1";
                        break;
                }
            }

            return settings;
        }

        internal static bool TryInt(string value, out int number)
        {
            return int.TryParse((value ?? "").Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number)
                && Math.Abs((long)number) <= SheetRename.MaxCounter;
        }

        private static void Add(StringBuilder text, string key, string value)
        {
            text.Append(key).Append('=').Append((value ?? "").Replace('\r', ' ').Replace('\n', ' ')).Append('\n');
        }
    }

    /// <summary>The planned change of one selected sheet.</summary>
    public sealed class SheetRenameRow
    {
        public string Id;
        public string OldValue;
        public string NewValue;
        public SheetRowState State;
        /// <summary>"OK", "Warning: ..." or "Not applied: ...".</summary>
        public string Status;
        /// <summary>The reason alone (no "Not applied: " / "Warning: ").</summary>
        public string Reason;

        public bool Applies
        {
            get { return State != SheetRowState.Invalid; }
        }
    }

    /// <summary>One rename of a layout in a DWG, in the order to run.</summary>
    public sealed class LayoutRenameStep
    {
        public string From;
        public string To;
    }

    public static class SheetRename
    {
        public const int MaxLayoutName = 255;
        public const int MaxDigits = 9;
        public const int MaxCounter = 1000000000;

        /// <summary>The characters a layout name cannot hold (besides control characters).</summary>
        public const string ForbiddenLayoutChars = "<>/\\\":;?*|,=`";

        /// <summary>
        /// The planned change of every selected sheet (subset rows and sheets not selected are skipped), in sheet set order. dwgInfo answers
        /// for a DWG path (only asked when the field is the layout name; null = unknown, its rows are not checked against the DWG).
        /// </summary>
        public static List<SheetRenameRow> Plan(IList<SheetEntry> entries, ICollection<string> selectedIds, SheetRenameSettings settings,
            Func<string, SheetDwgInfo> dwgInfo)
        {
            List<SheetEntry> selected = entries.Where(e => !e.IsSubset && selectedIds.Contains(e.Id)).ToList();
            List<SheetRenameRow> rows = new List<SheetRenameRow>();

            string patternError = null;
            List<PatternToken> tokens = null;
            if (settings.Mode == SheetRenameMode.Pattern)
                tokens = ParsePattern(settings.Pattern ?? "", out patternError);
            else if (string.IsNullOrEmpty(settings.Find))
                patternError = "the Find text is empty";

            for (int i = 0; i < selected.Count; i++)
            {
                SheetEntry entry = selected[i];
                SheetRenameRow row = new SheetRenameRow { Id = entry.Id, OldValue = entry.Value(settings.Field) };
                rows.Add(row);
                if (patternError != null)
                {
                    row.NewValue = "";
                    Invalid(row, patternError);
                    continue;
                }

                bool found = true;
                if (settings.Mode == SheetRenameMode.Pattern)
                {
                    long counter = settings.Start + (long)i * settings.Step;
                    row.NewValue = Expand(tokens, entry, counter, settings.Digits);
                }
                else
                {
                    row.NewValue = ReplaceAll(row.OldValue, settings.Find, settings.Replace ?? "", settings.MatchCase, out found);
                }

                string problem = ValueProblem(settings.Field, row.OldValue, row.NewValue, found);
                if (problem == null && settings.Field == SheetField.Layout)
                    problem = DwgProblem(entry, dwgInfo);
                if (problem != null)
                    Invalid(row, problem);
                else
                    Ok(row);
            }

            if (settings.Field == SheetField.Layout)
                CheckLayoutDuplicates(entries, selected, rows, dwgInfo);
            else if (settings.Field == SheetField.Number)
                WarnNumberDuplicates(entries, selected, rows);

            return rows;
        }

        /// <summary>Why a layout name cannot be used, or null. One rule set for both CADs (docs/SHEET_RENAME_PLAN.md section 2).</summary>
        public static string LayoutNameProblem(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "the new value is empty";
            if (name.Length > MaxLayoutName)
                return "a layout name has at most " + MaxLayoutName + " characters (this one has " + name.Length + ")";
            if (name[0] == ' ' || name[name.Length - 1] == ' ')
                return "a layout name cannot start or end with a space";
            foreach (char c in name)
            {
                if (char.IsControl(c))
                    return "a layout name cannot hold a control character (tab, line break)";
                if (ForbiddenLayoutChars.IndexOf(c) >= 0)
                    return "a layout name cannot hold the character " + c + " (none of < > / \\ \" : ; ? * | , = `)";
            }

            if (string.Equals(name, "Model", StringComparison.OrdinalIgnoreCase))
                return "\"Model\" is the name of the model space";
            return null;
        }

        /// <summary>
        /// The renames of one DWG in a safe order: direct when no new name is the current name of another layout of the DWG, else every layout
        /// goes through a temporary name first (a swap A -> B, B -> A). existing = every layout name of the DWG now.
        /// </summary>
        public static List<LayoutRenameStep> RenameSteps(IList<KeyValuePair<string, string>> renames, IEnumerable<string> existing)
        {
            HashSet<string> current = new HashSet<string>(existing.Select(Key));
            bool clash = renames.Any(r => !Key(r.Key).Equals(Key(r.Value), StringComparison.Ordinal) && current.Contains(Key(r.Value)));
            List<LayoutRenameStep> steps = new List<LayoutRenameStep>();
            if (!clash)
            {
                steps.AddRange(renames.Select(r => new LayoutRenameStep { From = r.Key, To = r.Value }));
                return steps;
            }

            HashSet<string> taken = new HashSet<string>(current);
            foreach (KeyValuePair<string, string> r in renames)
                taken.Add(Key(r.Value));
            List<string> temporary = new List<string>();
            int n = 1;
            foreach (KeyValuePair<string, string> r in renames)
            {
                string name;
                do
                {
                    name = "HVACSHEETRENAME tmp " + n.ToString(CultureInfo.InvariantCulture);
                    n++;
                }
                while (taken.Contains(Key(name)));
                taken.Add(Key(name));
                temporary.Add(name);
                steps.Add(new LayoutRenameStep { From = r.Key, To = name });
            }

            for (int i = 0; i < renames.Count; i++)
                steps.Add(new LayoutRenameStep { From = temporary[i], To = renames[i].Value });
            return steps;
        }

        /// <summary>The key a DWG is grouped under (full path, case ignored).</summary>
        public static string DwgKey(string path)
        {
            return (path ?? "").Trim().Replace('/', '\\').ToUpperInvariant();
        }

        /// <summary>"Changed 3, skipped 1." plus one line per skipped sheet.</summary>
        public static string Report(int changed, IList<KeyValuePair<string, string>> skipped)
        {
            StringBuilder text = new StringBuilder();
            text.Append("Changed ").Append(changed.ToString(CultureInfo.InvariantCulture)).Append(", skipped ")
                .Append(skipped.Count.ToString(CultureInfo.InvariantCulture)).Append('.');
            foreach (KeyValuePair<string, string> s in skipped)
                text.Append('\n').Append("  ").Append(s.Key).Append(": ").Append(s.Value);
            return text.ToString();
        }

        /// <summary>How a sheet is named in messages: "M-01 Ground floor" (number and title, as in the Sheet Set Manager).</summary>
        public static string SheetLabel(SheetEntry entry)
        {
            string number = (entry.Number ?? "").Trim();
            string title = (entry.Title ?? "").Trim();
            string label = (number + " " + title).Trim();
            return label.Length > 0 ? label : (entry.Layout ?? "");
        }

        // ---- pattern

        private enum TokenKind
        {
            Text,
            Counter,
            Title,
            Number,
            Layout
        }

        private sealed class PatternToken
        {
            public TokenKind Kind;
            public string Text;
            public int Digits = -1;
        }

        private static List<PatternToken> ParsePattern(string pattern, out string error)
        {
            error = null;
            List<PatternToken> tokens = new List<PatternToken>();
            StringBuilder text = new StringBuilder();
            int i = 0;
            while (i < pattern.Length)
            {
                char c = pattern[i];
                if (c == '{' && i + 1 < pattern.Length && pattern[i + 1] == '{')
                {
                    text.Append('{');
                    i += 2;
                    continue;
                }

                if (c == '}' && i + 1 < pattern.Length && pattern[i + 1] == '}')
                {
                    text.Append('}');
                    i += 2;
                    continue;
                }

                if (c == '}')
                {
                    error = "a } without its { (write }} for the character itself)";
                    return null;
                }

                if (c != '{')
                {
                    text.Append(c);
                    i++;
                    continue;
                }

                int close = pattern.IndexOf('}', i + 1);
                if (close < 0)
                {
                    error = "a { without its } (write {{ for the character itself)";
                    return null;
                }

                string name = pattern.Substring(i + 1, close - i - 1).Trim();
                PatternToken token = PlaceholderToken(name);
                if (token == null)
                {
                    error = "unknown placeholder {" + name + "} (use {n}, {n:2}, {title}, {number}, {layout})";
                    return null;
                }

                if (text.Length > 0)
                {
                    tokens.Add(new PatternToken { Kind = TokenKind.Text, Text = text.ToString() });
                    text.Clear();
                }

                tokens.Add(token);
                i = close + 1;
            }

            if (text.Length > 0)
                tokens.Add(new PatternToken { Kind = TokenKind.Text, Text = text.ToString() });
            return tokens;
        }

        private static PatternToken PlaceholderToken(string name)
        {
            if (name.Equals("title", StringComparison.OrdinalIgnoreCase))
                return new PatternToken { Kind = TokenKind.Title };
            if (name.Equals("number", StringComparison.OrdinalIgnoreCase))
                return new PatternToken { Kind = TokenKind.Number };
            if (name.Equals("layout", StringComparison.OrdinalIgnoreCase))
                return new PatternToken { Kind = TokenKind.Layout };
            if (name.Equals("n", StringComparison.OrdinalIgnoreCase))
                return new PatternToken { Kind = TokenKind.Counter };
            if (name.Length > 2 && (name[0] == 'n' || name[0] == 'N') && name[1] == ':')
            {
                int digits;
                string rest = name.Substring(2).Trim();
                if (rest.Length > 0 && rest.All(ch => ch >= '0' && ch <= '9')
                    && int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out digits) && digits <= MaxDigits)
                    return new PatternToken { Kind = TokenKind.Counter, Digits = digits };
            }

            return null;
        }

        private static string Expand(List<PatternToken> tokens, SheetEntry entry, long counter, int digits)
        {
            StringBuilder text = new StringBuilder();
            foreach (PatternToken token in tokens)
            {
                switch (token.Kind)
                {
                    case TokenKind.Text:
                        text.Append(token.Text);
                        break;
                    case TokenKind.Title:
                        text.Append(entry.Title ?? "");
                        break;
                    case TokenKind.Number:
                        text.Append(entry.Number ?? "");
                        break;
                    case TokenKind.Layout:
                        text.Append(entry.Layout ?? "");
                        break;
                    case TokenKind.Counter:
                        text.Append(FormatCounter(counter, token.Digits >= 0 ? token.Digits : digits));
                        break;
                }
            }

            return text.ToString();
        }

        /// <summary>The counter with at least that many digits ("-05" for -5 with 2 digits); invariant digits.</summary>
        public static string FormatCounter(long value, int digits)
        {
            string number = Math.Abs(value).ToString(CultureInfo.InvariantCulture);
            if (digits > number.Length)
                number = new string('0', digits - number.Length) + number;
            return value < 0 ? "-" + number : number;
        }

        /// <summary>Every occurrence of find replaced (plain text; case ignored without match case, ordinal so no culture changes it).</summary>
        public static string ReplaceAll(string value, string find, string replace, bool matchCase, out bool found)
        {
            value = value ?? "";
            found = false;
            if (string.IsNullOrEmpty(find))
                return value;
            StringComparison comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            StringBuilder text = new StringBuilder();
            int start = 0;
            while (true)
            {
                int at = value.IndexOf(find, start, comparison);
                if (at < 0)
                    break;
                found = true;
                text.Append(value, start, at - start).Append(replace);
                start = at + find.Length;
            }

            text.Append(value, start, value.Length - start);
            return text.ToString();
        }

        // ---- checks

        private static string ValueProblem(SheetField field, string oldValue, string newValue, bool found)
        {
            if (!found)
                return "the Find text is not in this value";
            if (string.IsNullOrWhiteSpace(newValue))
                return "the new value is empty";
            if (string.Equals(oldValue, newValue, StringComparison.Ordinal))
                return "unchanged";
            if (newValue.IndexOf('\n') >= 0 || newValue.IndexOf('\r') >= 0)
                return "the new value holds a line break";
            if (field == SheetField.Layout)
                return LayoutNameProblem(newValue);
            return null;
        }

        private static string DwgProblem(SheetEntry entry, Func<string, SheetDwgInfo> dwgInfo)
        {
            if (string.IsNullOrWhiteSpace(entry.DwgPath))
                return "the sheet has no DWG file";
            SheetDwgInfo info = dwgInfo == null ? null : dwgInfo(entry.DwgPath);
            if (info == null)
                return null;
            if (!info.Exists)
                return "the DWG file is missing";
            if (info.OpenInCad)
                return null;
            if (info.ReadOnly)
                return "the DWG file is read-only";
            if (!string.IsNullOrEmpty(info.Problem))
                return info.Problem;
            if (!info.Layouts.Any(l => string.Equals(l, entry.Layout, StringComparison.OrdinalIgnoreCase)))
                return "the DWG has no layout \"" + entry.Layout + "\"";
            return null;
        }

        // Final names of each DWG: its layouts, the applied rows' old names replaced by their new ones. A row whose new name is there twice
        // (case ignored) is not applied; that keeps its old name, which can make another row clash, so this runs until nothing changes.
        private static void CheckLayoutDuplicates(IList<SheetEntry> entries, List<SheetEntry> selected, List<SheetRenameRow> rows,
            Func<string, SheetDwgInfo> dwgInfo)
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (IGrouping<string, int> dwg in Enumerable.Range(0, selected.Count).GroupBy(i => DwgKey(selected[i].DwgPath)))
                {
                    List<string> names;
                    SheetDwgInfo info = dwgInfo == null ? null : dwgInfo(selected[dwg.First()].DwgPath);
                    if (info != null && info.Exists)
                        names = new List<string>(info.Layouts);
                    else // unknown DWG: the layouts of its sheets in the set
                        names = entries.Where(e => !e.IsSubset && DwgKey(e.DwgPath) == dwg.Key).Select(e => e.Layout).ToList();

                    List<int> applied = dwg.Where(i => rows[i].Applies).ToList();
                    foreach (int i in applied)
                    {
                        int at = names.FindIndex(l => string.Equals(l, selected[i].Layout, StringComparison.OrdinalIgnoreCase));
                        if (at >= 0)
                            names[at] = rows[i].NewValue;
                        else
                            names.Add(rows[i].NewValue);
                    }

                    Dictionary<string, int> counts = new Dictionary<string, int>();
                    foreach (string name in names)
                    {
                        int count;
                        counts.TryGetValue(Key(name), out count);
                        counts[Key(name)] = count + 1;
                    }

                    foreach (int i in applied)
                    {
                        if (counts[Key(rows[i].NewValue)] > 1)
                        {
                            Invalid(rows[i], "the DWG already has (or gets) a layout named \"" + rows[i].NewValue + "\"");
                            changed = true;
                        }
                    }
                }
            }
        }

        private static void WarnNumberDuplicates(IList<SheetEntry> entries, List<SheetEntry> selected, List<SheetRenameRow> rows)
        {
            Dictionary<string, SheetRenameRow> rowById = new Dictionary<string, SheetRenameRow>();
            for (int i = 0; i < selected.Count; i++)
                rowById[selected[i].Id] = rows[i];

            Dictionary<string, int> counts = new Dictionary<string, int>();
            foreach (SheetEntry entry in entries.Where(e => !e.IsSubset))
            {
                SheetRenameRow row;
                string number = rowById.TryGetValue(entry.Id, out row) && row.Applies ? row.NewValue : entry.Number;
                string key = Key((number ?? "").Trim());
                if (key.Length == 0)
                    continue;
                int count;
                counts.TryGetValue(key, out count);
                counts[key] = count + 1;
            }

            foreach (SheetRenameRow row in rows.Where(r => r.Applies))
            {
                if (counts[Key(row.NewValue.Trim())] > 1)
                {
                    row.State = SheetRowState.Warning;
                    row.Reason = "another sheet of the set has the number \"" + row.NewValue.Trim() + "\" (the Sheet Set Manager allows it)";
                    row.Status = "Warning: " + row.Reason;
                }
            }
        }

        private static string Key(string name)
        {
            return (name ?? "").ToUpperInvariant();
        }

        private static void Invalid(SheetRenameRow row, string reason)
        {
            row.State = SheetRowState.Invalid;
            row.Reason = reason;
            row.Status = "Not applied: " + reason;
        }

        private static void Ok(SheetRenameRow row)
        {
            row.State = SheetRowState.Ok;
            row.Reason = "";
            row.Status = "OK";
        }
    }
}
