using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using HvacAiCadAddin.SheetSets;

namespace HvacAiCadAddin.Commands
{
    /// <summary>
    /// HVACSHEETRENAME dialog: the sheets of the chosen sheet set (subsets as grey rows, SSM order), the field, the pattern or find /
    /// replace, and the new value and status of every selected row, updated as the user types. Apply closes it; the command then applies.
    /// </summary>
    internal sealed class SheetRenameForm : Form
    {
        private const int ColNumber = 0, ColTitle = 1, ColLayout = 2, ColDwg = 3, ColNew = 4, ColStatus = 5;

        private readonly List<OpenSheetSet> sets;
        private readonly Func<string, SheetDwgInfo> dwgInfo;
        private readonly Dictionary<string, SheetDwgInfo> dwgCache = new Dictionary<string, SheetDwgInfo>();
        private readonly ICollection<string> initialNumbers;

        private readonly ComboBox setBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 620 };
        private readonly DataGridView grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = true,
            ReadOnly = true,
            BackgroundColor = SystemColors.Window,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None
        };

        private readonly RadioButton titleRadio = new RadioButton { Text = "Sheet Title", AutoSize = true };
        private readonly RadioButton layoutRadio = new RadioButton { Text = "Layout name", AutoSize = true };
        private readonly RadioButton numberRadio = new RadioButton { Text = "Number", AutoSize = true };
        private readonly RadioButton patternRadio = new RadioButton { Text = "New value pattern", AutoSize = true };
        private readonly RadioButton replaceRadio = new RadioButton { Text = "Find / Replace", AutoSize = true };
        private readonly TextBox patternBox = new TextBox { Width = 260 };
        private readonly NumericUpDown startBox = Number(-SheetRename.MaxCounter, SheetRename.MaxCounter);
        private readonly NumericUpDown stepBox = Number(-SheetRename.MaxCounter, SheetRename.MaxCounter);
        private readonly NumericUpDown digitsBox = Number(0, SheetRename.MaxDigits);
        private readonly TextBox findBox = new TextBox { Width = 200 };
        private readonly TextBox replaceBox = new TextBox { Width = 200 };
        private readonly CheckBox matchCaseBox = new CheckBox { Text = "Match case", AutoSize = true };
        private readonly Label summaryLabel = new Label { AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
        private readonly Button applyButton = new Button { Text = "Apply", AutoSize = true, Enabled = false };
        private readonly Button cancelButton = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };

        private bool loading;

        internal SheetRenameSettings Settings { get; private set; }
        internal OpenSheetSet ChosenSet { get; private set; }
        internal List<SheetEntry> Entries { get; private set; }
        internal List<SheetRenameRow> Rows { get; private set; }

        /// <param name="initialNumbers">Test mode: select only the sheets with these numbers (null = every sheet).</param>
        internal SheetRenameForm(List<OpenSheetSet> sets, SheetRenameSettings settings, Func<string, SheetDwgInfo> dwgInfo, ICollection<string> initialNumbers)
        {
            this.sets = sets;
            this.dwgInfo = dwgInfo;
            this.initialNumbers = initialNumbers;
            Settings = settings;
            Entries = new List<SheetEntry>();
            Rows = new List<SheetRenameRow>();

            Text = "HVACSHEETRENAME - rename sheets of a sheet set";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = true;
            ShowInTaskbar = false;
            Size = new Size(1180, 720);
            MinimumSize = new Size(900, 520);
            AcceptButton = applyButton;
            CancelButton = cancelButton;

            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(8) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            FlowLayoutPanel top = Flow();
            top.Controls.Add(new Label { Text = "Sheet set:", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
            foreach (OpenSheetSet set in sets)
                setBox.Items.Add(set);
            setBox.Enabled = sets.Count > 1;
            top.Controls.Add(setBox);
            layout.Controls.Add(top, 0, 0);

            BuildGrid();
            layout.Controls.Add(grid, 0, 1);
            layout.Controls.Add(BuildOptions(), 0, 2);

            Label note = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(1120, 0),
                ForeColor = SystemColors.GrayText,
                Text = "Rows: click, Shift + click, Ctrl + click, Ctrl + A. {n} counts in the order of the selected rows in the list. "
                    + "Red rows are not applied. Apply backs up the .dst first (<name>.dst.<date-time>.bak) and CANNOT be undone with U. "
                    + "A layout in a drawing open in the CAD is renamed there and that drawing is NOT saved: save it yourself. "
                    + "DWG files are not renamed. The Sheet Set Manager palette cannot tell which sheets are selected in it, so select them here."
            };
            layout.Controls.Add(note, 0, 3);

            FlowLayoutPanel buttons = Flow();
            buttons.Controls.Add(applyButton);
            buttons.Controls.Add(cancelButton);
            buttons.Controls.Add(summaryLabel);
            layout.Controls.Add(buttons, 0, 4);
            Controls.Add(layout);

            loading = true;
            ShowSettings(settings);
            loading = false;

            setBox.SelectedIndexChanged += (s, e) => LoadSet();
            grid.SelectionChanged += (s, e) => OnSelectionChanged();
            foreach (RadioButton radio in new[] { titleRadio, layoutRadio, numberRadio, patternRadio, replaceRadio })
                radio.CheckedChanged += (s, e) => { if (((RadioButton)s).Checked) Recalculate(); };
            foreach (Control box in new Control[] { patternBox, findBox, replaceBox })
                box.TextChanged += (s, e) => Recalculate();
            foreach (NumericUpDown box in new[] { startBox, stepBox, digitsBox })
                box.ValueChanged += (s, e) => Recalculate();
            matchCaseBox.CheckedChanged += (s, e) => Recalculate();
            applyButton.Click += OnApply;

            if (sets.Count > 0)
                setBox.SelectedIndex = 0;
        }

        private static FlowLayoutPanel Flow()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        }

        private static NumericUpDown Number(int min, int max)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Width = 80 };
        }

        private static DataGridViewTextBoxColumn Column(string header, int width, bool fill)
        {
            DataGridViewTextBoxColumn column = new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                Width = width,
                SortMode = DataGridViewColumnSortMode.NotSortable
            };
            if (fill)
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            return column;
        }

        private void BuildGrid()
        {
            grid.Columns.Add(Column("Number", 110, false));
            grid.Columns.Add(Column("Sheet Title", 230, false));
            grid.Columns.Add(Column("Layout name", 150, false));
            grid.Columns.Add(Column("DWG file", 150, false));
            grid.Columns.Add(Column("New value", 210, false));
            grid.Columns.Add(Column("Status", 260, true));
            grid.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.A)
                {
                    grid.SelectAll();
                    e.Handled = true;
                }
            };
        }

        private Control BuildOptions()
        {
            TableLayoutPanel options = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1 };
            options.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            GroupBox fieldGroup = new GroupBox { Text = "Field to change", AutoSize = true, Dock = DockStyle.Fill };
            FlowLayoutPanel fields = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown };
            fields.Controls.Add(titleRadio);
            fields.Controls.Add(layoutRadio);
            fields.Controls.Add(numberRadio);
            fieldGroup.Controls.Add(fields);
            options.Controls.Add(fieldGroup, 0, 0);

            GroupBox modeGroup = new GroupBox { Text = "New value", AutoSize = true, Dock = DockStyle.Fill };
            TableLayoutPanel modes = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 4 };
            // The two mode radios sit in different panels, so they are kept exclusive by hand.
            patternRadio.CheckedChanged += (s, e) => { if (patternRadio.Checked) replaceRadio.Checked = false; };
            replaceRadio.CheckedChanged += (s, e) => { if (replaceRadio.Checked) patternRadio.Checked = false; };

            FlowLayoutPanel patternRow = Flow();
            patternRow.Controls.Add(patternRadio);
            patternRow.Controls.Add(patternBox);
            patternRow.Controls.Add(Caption("Start"));
            patternRow.Controls.Add(startBox);
            patternRow.Controls.Add(Caption("Step"));
            patternRow.Controls.Add(stepBox);
            patternRow.Controls.Add(Caption("Digits"));
            patternRow.Controls.Add(digitsBox);
            modes.Controls.Add(patternRow, 0, 0);
            modes.Controls.Add(new Label
            {
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(24, 0, 3, 6),
                Text = "{n} counter (Start, Step, Digits: M-{n} gives M-01, M-02 ...), {n:3} three digits there, {title} {number} {layout} the old values, {{ and }} the braces."
            }, 0, 1);

            FlowLayoutPanel replaceRow = Flow();
            replaceRow.Controls.Add(replaceRadio);
            replaceRow.Controls.Add(Caption("Find"));
            replaceRow.Controls.Add(findBox);
            replaceRow.Controls.Add(Caption("Replace with"));
            replaceRow.Controls.Add(replaceBox);
            replaceRow.Controls.Add(matchCaseBox);
            modes.Controls.Add(replaceRow, 0, 2);
            modes.Controls.Add(new Label
            {
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(24, 0, 3, 3),
                Text = "Plain text, every occurrence in the chosen field."
            }, 0, 3);
            modeGroup.Controls.Add(modes);
            options.Controls.Add(modeGroup, 1, 0);
            return options;
        }

        private static Label Caption(string text)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(9, 7, 3, 3) };
        }

        private void ShowSettings(SheetRenameSettings settings)
        {
            titleRadio.Checked = settings.Field == SheetField.Title;
            layoutRadio.Checked = settings.Field == SheetField.Layout;
            numberRadio.Checked = settings.Field == SheetField.Number;
            patternRadio.Checked = settings.Mode == SheetRenameMode.Pattern;
            replaceRadio.Checked = settings.Mode == SheetRenameMode.Replace;
            patternBox.Text = settings.Pattern ?? "";
            startBox.Value = Clamp(settings.Start, startBox);
            stepBox.Value = Clamp(settings.Step, stepBox);
            digitsBox.Value = Clamp(settings.Digits, digitsBox);
            findBox.Text = settings.Find ?? "";
            replaceBox.Text = settings.Replace ?? "";
            matchCaseBox.Checked = settings.MatchCase;
        }

        private static decimal Clamp(int value, NumericUpDown box)
        {
            return Math.Max(box.Minimum, Math.Min(box.Maximum, value));
        }

        private SheetRenameSettings ReadSettings()
        {
            return new SheetRenameSettings
            {
                Field = layoutRadio.Checked ? SheetField.Layout : numberRadio.Checked ? SheetField.Number : SheetField.Title,
                Mode = replaceRadio.Checked ? SheetRenameMode.Replace : SheetRenameMode.Pattern,
                Pattern = patternBox.Text,
                Start = (int)startBox.Value,
                Step = (int)stepBox.Value,
                Digits = (int)digitsBox.Value,
                Find = findBox.Text,
                Replace = replaceBox.Text,
                MatchCase = matchCaseBox.Checked
            };
        }

        private void LoadSet()
        {
            ChosenSet = setBox.SelectedItem as OpenSheetSet;
            Entries = ChosenSet == null ? new List<SheetEntry>() : SheetSetAccess.ReadEntries(ChosenSet.Database);
            dwgCache.Clear();
            loading = true;
            try
            {
                grid.Rows.Clear();
                Font bold = new Font(grid.Font, FontStyle.Bold);
                foreach (SheetEntry entry in Entries)
                {
                    int at = grid.Rows.Add();
                    DataGridViewRow row = grid.Rows[at];
                    row.Tag = entry;
                    int indent = 4 + 16 * entry.Depth;
                    if (entry.IsSubset)
                    {
                        row.Cells[ColNumber].Value = entry.Name;
                        row.Cells[ColNumber].Style.Padding = new Padding(indent, 0, 0, 0);
                        row.DefaultCellStyle.BackColor = Color.Gainsboro;
                        row.DefaultCellStyle.SelectionBackColor = Color.Gainsboro;
                        row.DefaultCellStyle.SelectionForeColor = SystemColors.ControlText;
                        row.DefaultCellStyle.Font = bold;
                        row.Cells[ColTitle].Value = "(subset)";
                        continue;
                    }

                    row.Cells[ColNumber].Value = entry.Number;
                    row.Cells[ColNumber].Style.Padding = new Padding(indent + 16, 0, 0, 0);
                    row.Cells[ColTitle].Value = entry.Title;
                    row.Cells[ColLayout].Value = entry.Layout;
                    row.Cells[ColDwg].Value = string.IsNullOrEmpty(entry.DwgPath) ? "" : Path.GetFileName(entry.DwgPath);
                    row.Cells[ColDwg].ToolTipText = entry.DwgPath;
                }

                if (grid.IsHandleCreated)
                    SelectInitialRows();
            }
            finally
            {
                loading = false;
            }

            Recalculate();
        }

        // Every sheet (or, in test mode, the sheets with the given numbers). A grid selects only its first row when it is first shown,
        // so this runs again from Shown; the current cell is put on the first selected row first, since moving it resets the selection.
        private void SelectInitialRows()
        {
            List<DataGridViewRow> wanted = grid.Rows.Cast<DataGridViewRow>().Where(r =>
            {
                SheetEntry entry = (SheetEntry)r.Tag;
                return !entry.IsSubset && (initialNumbers == null || initialNumbers.Contains(entry.Number));
            }).ToList();
            if (wanted.Count > 0)
                grid.CurrentCell = wanted[0].Cells[ColNumber];
            grid.ClearSelection();
            foreach (DataGridViewRow row in wanted)
                row.Selected = true;
        }

        protected override void OnShown(EventArgs e)
        {
            loading = true;
            try
            {
                SelectInitialRows();
            }
            finally
            {
                loading = false;
            }

            Recalculate();
            base.OnShown(e);
        }

        private void OnSelectionChanged()
        {
            if (loading)
                return;
            // Subset rows are only headings: they cannot be selected.
            loading = true;
            try
            {
                foreach (DataGridViewRow row in grid.SelectedRows)
                {
                    if (((SheetEntry)row.Tag).IsSubset)
                        row.Selected = false;
                }
            }
            finally
            {
                loading = false;
            }

            Recalculate();
        }

        private SheetDwgInfo CachedDwgInfo(string path)
        {
            string key = SheetRename.DwgKey(path);
            SheetDwgInfo info;
            if (!dwgCache.TryGetValue(key, out info))
            {
                info = dwgInfo == null ? null : dwgInfo(path);
                dwgCache[key] = info;
            }

            return info;
        }

        private void Recalculate()
        {
            if (loading)
                return;
            Settings = ReadSettings();
            HashSet<string> selected = new HashSet<string>(grid.SelectedRows.Cast<DataGridViewRow>()
                .Select(r => (SheetEntry)r.Tag).Where(e => !e.IsSubset).Select(e => e.Id), StringComparer.Ordinal);
            Cursor previous = Cursor.Current;
            if (Settings.Field == SheetField.Layout)
                Cursor.Current = Cursors.WaitCursor; // the DWGs of the selected sheets are read once
            try
            {
                Rows = SheetRename.Plan(Entries, selected, Settings, CachedDwgInfo);
            }
            finally
            {
                Cursor.Current = previous;
            }

            Dictionary<string, SheetRenameRow> byId = Rows.ToDictionary(r => r.Id, StringComparer.Ordinal);
            foreach (DataGridViewRow row in grid.Rows)
            {
                SheetEntry entry = (SheetEntry)row.Tag;
                if (entry.IsSubset)
                    continue;
                SheetRenameRow planned;
                DataGridViewCell newCell = row.Cells[ColNew];
                DataGridViewCell statusCell = row.Cells[ColStatus];
                if (!byId.TryGetValue(entry.Id, out planned))
                {
                    newCell.Value = "";
                    statusCell.Value = "";
                    PaintRow(row, SystemColors.ControlText, SystemColors.Window);
                    continue;
                }

                newCell.Value = planned.NewValue;
                statusCell.Value = planned.Status;
                if (planned.State == SheetRowState.Invalid)
                    PaintRow(row, Color.DarkRed, Color.MistyRose);
                else if (planned.State == SheetRowState.Warning)
                    PaintRow(row, Color.SaddleBrown, Color.LightYellow);
                else
                    PaintRow(row, SystemColors.ControlText, SystemColors.Window);
            }

            int applies = Rows.Count(r => r.Applies);
            int warnings = Rows.Count(r => r.State == SheetRowState.Warning);
            summaryLabel.Text = Rows.Count + " selected: " + applies + " will change" + (warnings > 0 ? " (" + warnings + " with a warning)" : "")
                + ", " + (Rows.Count - applies) + " not applied.";
            applyButton.Enabled = applies > 0;
        }

        // A plain row keeps the grid's colours; a red / yellow row keeps its colours (a little darker) when selected, so they stay visible.
        private static void PaintRow(DataGridViewRow row, Color fore, Color back)
        {
            bool plain = back == SystemColors.Window;
            foreach (int column in new[] { ColNew, ColStatus })
            {
                DataGridViewCellStyle style = row.Cells[column].Style;
                style.ForeColor = plain ? Color.Empty : fore;
                style.BackColor = plain ? Color.Empty : back;
                style.SelectionForeColor = plain ? Color.Empty : fore;
                style.SelectionBackColor = plain ? Color.Empty : ControlPaint.Dark(back, 0.05f);
            }
        }

        private void OnApply(object sender, EventArgs e)
        {
            Recalculate();
            if (ChosenSet == null || !Rows.Any(r => r.Applies))
                return;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
