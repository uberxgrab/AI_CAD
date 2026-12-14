using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Review;
using HvacAiCadAddin.Sizing;

namespace HvacAiCadAddin.Commands
{
    /// <summary>What the water sizing table accepted.</summary>
    internal sealed class WaterSizingOutcome
    {
        public WaterNetworkSizing Sizing;
        public WaterSizeOptions Options;
    }

    /// <summary>
    /// What the AI bridge passes to the table (phase E): the options the user would have in the settings dialog, with the AI's fields over
    /// them (never saved), and the load of some terminals by position. The settings dialog is not shown (the table has a Settings button);
    /// the sizes are never the AI's: the user edits the table and applies it.
    /// </summary>
    internal sealed class WaterSizingAi
    {
        public WaterSizeOptions Options;
        /// <summary>Terminal positions (x, y) and their load in kW.</summary>
        public List<double[]> TerminalPoints = new List<double[]>();
        public List<double> TerminalKw = new List<double>();
        /// <summary>The terminals the AI named that no terminal of the network matched (set by the session).</summary>
        public List<double[]> Unmatched = new List<double[]>();

        /// <summary>A terminal is matched to the point within this distance (mm).</summary>
        public const double MatchTolerance = 500;
    }

    /// <summary>One terminal row of the table.</summary>
    internal sealed class WaterTerminalRow
    {
        public string Name;
        public string Source;
        public double? Kw;
    }

    // The table of HVACWATERSIZE, built on the pattern of the shared SizingForm and of the duct sizing table (terminals on
    // the left, segments on the right, hand sizes marked with a pencil, warnings below, Recalculate / Apply / Cancel).
    // The form holds no sizing rules: every change calls back into the AutoCAD-free WaterNetworkSizing.
    internal sealed class WaterSizingForm : Form
    {
        private const string ManualMark = "✎";

        private readonly IList<WaterTerminalRow> terminals;
        private readonly Func<IList<double?>, Dictionary<int, int>, WaterNetworkSizing> compute;
        private readonly Func<string, double?> parseLoad;
        private readonly Func<WaterSizeOptions> editSettings;
        private readonly Action<IList<int>, IList<int>> viewChanged;
        private readonly Func<string> header;
        private readonly Dictionary<int, int> manual = new Dictionary<int, int>();
        private readonly double?[] loads;
        private bool busy;
        /// <summary>Set when the user's text is committed to a cell (not after Esc or an unchanged cell): only then does an edit apply.</summary>
        private bool committed;

        private readonly MultiEditGrid terminalGrid = NewGrid();
        private readonly MultiEditGrid segmentGrid = NewGrid();
        private readonly Label headerLabel = new Label { AutoSize = true, Margin = new Padding(3, 3, 3, 6) };
        private readonly Label statusLabel = new Label { AutoSize = true, Margin = new Padding(3, 9, 12, 3) };
        private readonly TextBox fillBox = new TextBox { Width = 90 };
        private readonly TextBox warningBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window
        };
        private readonly Button applyButton = new Button { Text = "Apply", Width = 90 };

        internal WaterNetworkSizing FinalSizing { get; private set; }

        internal WaterSizingForm(
            Func<string> header,
            IList<WaterTerminalRow> terminals,
            int segmentCount,
            Func<IList<double?>, Dictionary<int, int>, WaterNetworkSizing> compute,
            Func<string, double?> parseLoad,
            Func<WaterSizeOptions> editSettings,
            Action<IList<int>, IList<int>> viewChanged)
        {
            this.header = header;
            this.terminals = terminals;
            this.compute = compute;
            this.parseLoad = parseLoad;
            this.editSettings = editSettings;
            this.viewChanged = viewChanged;
            loads = terminals.Select(t => t.Kw).ToArray();

            Text = "HVACWATERSIZE: water pipe sizes";
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1180, 660);
            MinimumSize = new Size(940, 520);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;

            TableLayoutPanel root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(headerLabel, 0, 0);
            root.Controls.Add(BuildGrids(segmentCount), 0, 1);
            GroupBox warnings = new GroupBox { Text = "Warnings", Dock = DockStyle.Fill };
            warnings.Controls.Add(warningBox);
            root.Controls.Add(warnings, 0, 2);
            root.Controls.Add(BuildButtons(), 0, 3);
            Controls.Add(root);

            terminalGrid.CellEndEdit += OnTerminalEdited;
            segmentGrid.CellEndEdit += OnSegmentEdited;
            foreach (MultiEditGrid grid in new[] { terminalGrid, segmentGrid })
            {
                grid.CellBeginEdit += (s, e) => committed = false;
                grid.CellValueChanged += (s, e) =>
                {
                    if (!busy)
                        committed = true;
                };
                grid.SelectionChanged += (s, e) => NotifyView();
            }
            Shown += (s, e) =>
            {
                terminalGrid.ClearSelection();
                segmentGrid.ClearSelection();
                Recalculate();
            };
        }

        // Shift / Ctrl select rows; a plain click on an editable cell of a selected row keeps the selection and edits it; Enter applies
        // the text to that column of every selected row (docs/SIZING_TABLE_EDIT_PLAN.md).
        private static MultiEditGrid NewGrid()
        {
            MultiEditGrid grid = new MultiEditGrid
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                BackgroundColor = SystemColors.Window,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None,
                KeepSelectionOnEnter = true
            };
            grid.BeforeMouseDown = grid.KeepSelectionClick;
            return grid;
        }

        private static DataGridViewTextBoxColumn Column(string header, int width, bool readOnly)
        {
            return new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                Width = width,
                ReadOnly = readOnly,
                SortMode = DataGridViewColumnSortMode.NotSortable
            };
        }

        private Control BuildGrids(int segmentCount)
        {
            SplitContainer split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };

            GroupBox left = new GroupBox { Text = "Terminals (load in kW; type 6.3 LPM or 1.5 m3/h too; select rows with Shift / Ctrl to type one value into all)", Dock = DockStyle.Fill };
            TableLayoutPanel leftTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            leftTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            leftTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            terminalGrid.Columns.Add(Column("#", 46, true));
            DataGridViewTextBoxColumn source = Column("Source", 160, true);
            source.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            terminalGrid.Columns.Add(source);
            terminalGrid.Columns.Add(Column("Load (kW)", 100, false));
            foreach (WaterTerminalRow row in terminals)
            {
                int at = terminalGrid.Rows.Add();
                terminalGrid.Rows[at].Cells[0].Value = row.Name;
                terminalGrid.Rows[at].Cells[1].Value = string.IsNullOrEmpty(row.Source) ? "-" : row.Source;
            }

            leftTable.Controls.Add(terminalGrid, 0, 0);
            FlowLayoutPanel bulk = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = System.Windows.Forms.FlowDirection.LeftToRight };
            bulk.Controls.Add(new Label { Text = "Fill the empty terminals with (kW)", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
            bulk.Controls.Add(fillBox);
            Button fill = new Button { Text = "Fill", AutoSize = true };
            fill.Click += OnFill;
            bulk.Controls.Add(fill);
            leftTable.Controls.Add(bulk, 0, 1);
            left.Controls.Add(leftTable);
            split.Panel1.Controls.Add(left);

            GroupBox right = new GroupBox { Text = "Pipe segments (S1 is next to the plant; type a size such as 50 or DN50 to set it by hand, empty to go back; Shift / Ctrl select many rows)", Dock = DockStyle.Fill };
            segmentGrid.Columns.Add(Column("#", 46, true));
            segmentGrid.Columns.Add(Column("Load (kW)", 80, true));
            segmentGrid.Columns.Add(Column("m3/h", 64, true));
            segmentGrid.Columns.Add(Column("Auto size", 80, true));
            segmentGrid.Columns.Add(Column("Size", 80, false));
            DataGridViewTextBoxColumn mark = Column("", 28, true);
            mark.DefaultCellStyle.Font = new System.Drawing.Font("Segoe UI Symbol", 9F);
            mark.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            segmentGrid.Columns.Add(mark);
            segmentGrid.Columns.Add(Column("v (m/s)", 60, true));
            segmentGrid.Columns.Add(Column("Pa/m", 60, true));
            DataGridViewTextBoxColumn note = Column("Note", 200, true);
            note.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            segmentGrid.Columns.Add(note);
            for (int i = 0; i < segmentCount; i++)
            {
                int at = segmentGrid.Rows.Add();
                segmentGrid.Rows[at].Cells[0].Value = "S" + (i + 1).ToString(CultureInfo.InvariantCulture);
            }

            right.Controls.Add(segmentGrid);
            split.Panel2.Controls.Add(right);
            Shown += (s, e) =>
            {
                try
                {
                    split.SplitterDistance = Math.Max(split.Panel1MinSize, Math.Min(380, split.Width / 3));
                }
                catch (InvalidOperationException)
                {
                    // Keep the default split.
                }
            };
            return split;
        }

        private Control BuildButtons()
        {
            FlowLayoutPanel panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = System.Windows.Forms.FlowDirection.RightToLeft };
            Button cancel = new Button { Text = "Cancel", Width = 90, DialogResult = DialogResult.Cancel };
            applyButton.Click += (s, e) =>
            {
                if (FinalSizing != null && FinalSizing.CanApply)
                    DialogResult = DialogResult.OK;
            };
            Button recalculate = new Button { Text = "Recalculate", Width = 100 };
            recalculate.Click += (s, e) => Recalculate();
            Button settings = new Button { Text = "Settings...", Width = 100 };
            settings.Click += OnSettings;
            panel.Controls.Add(cancel);
            panel.Controls.Add(applyButton);
            panel.Controls.Add(recalculate);
            panel.Controls.Add(settings);
            panel.Controls.Add(statusLabel);
            AcceptButton = applyButton;
            CancelButton = cancel;
            return panel;
        }

        // ------------------------------------------------------------------ editing

        // Every edit goes through WaterTableEdit (AutoCAD-free) with the edited row and, when it is one of two or more selected rows,
        // the other selected rows: the same text to the same column, then one Recalculate. Esc or an unchanged cell does nothing.
        private void OnTerminalEdited(object sender, DataGridViewCellEventArgs e)
        {
            if (busy || e.RowIndex < 0 || e.ColumnIndex != 2 || !committed)
                return;
            committed = false;
            List<int> rows = EditRows(terminalGrid, e.RowIndex);
            string text = Convert.ToString(terminalGrid.Rows[e.RowIndex].Cells[2].Value, CultureInfo.InvariantCulture) ?? "";
            TableEditResult result = WaterTableEdit.ApplyLoad(text, rows, loads, parseLoad);
            if (text.Trim().Length > 0)
            {
                foreach (int row in result.Edited)
                {
                    if (string.IsNullOrEmpty(terminals[row].Source) || terminals[row].Source == "-")
                        terminalGrid.Rows[row].Cells[1].Value = "typed";
                }
            }

            FinishEdit(rows, result);
        }

        private void OnSegmentEdited(object sender, DataGridViewCellEventArgs e)
        {
            if (busy || e.RowIndex < 0 || e.ColumnIndex != 4 || !committed)
                return;
            committed = false;
            List<int> rows = EditRows(segmentGrid, e.RowIndex);
            string text = Convert.ToString(segmentGrid.Rows[e.RowIndex].Cells[4].Value, CultureInfo.InvariantCulture) ?? "";
            FinishEdit(rows, WaterTableEdit.ApplySize(text, rows, segmentGrid.Rows.Count, manual));
        }

        /// <summary>The edited row first, then the other selected rows when the edited row is one of two or more selected rows.</summary>
        private static List<int> EditRows(DataGridView grid, int row)
        {
            List<int> rows = new List<int> { row };
            if (!grid.Rows[row].Selected || grid.SelectedRows.Count < 2)
                return rows;
            rows.AddRange(grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index).Where(i => i != row).OrderBy(i => i));
            return rows;
        }

        private void FinishEdit(List<int> rows, TableEditResult result)
        {
            Recalculate();
            statusLabel.Text = rows.Count > 1 || !result.Valid ? result.Status() : "";
        }

        private void OnFill(object sender, EventArgs e)
        {
            double? kw = parseLoad(fillBox.Text);
            if (!kw.HasValue)
            {
                warningBox.Text = "Type the load for the empty terminals in kW, for example 15.";
                return;
            }

            double?[] filled = WaterNetworkSizing.BulkFill(loads, kw.Value);
            for (int i = 0; i < loads.Length; i++)
            {
                if (!loads[i].HasValue)
                {
                    loads[i] = filled[i];
                    terminalGrid.Rows[i].Cells[1].Value = "filled";
                }
            }

            Recalculate();
        }

        private void OnSettings(object sender, EventArgs e)
        {
            if (editSettings() != null)
            {
                manual.Clear();
                Recalculate();
            }
        }

        // ------------------------------------------------------------------ view

        internal void Recalculate()
        {
            WaterNetworkSizing sizing = compute(loads, manual);
            FinalSizing = sizing;
            busy = true;
            try
            {
                for (int i = 0; i < loads.Length; i++)
                {
                    terminalGrid.Rows[i].Cells[2].Value = loads[i].HasValue
                        ? loads[i].Value.ToString("0.##", CultureInfo.InvariantCulture)
                        : "";
                }

                foreach (WaterSegmentSizing row in sizing.Segments)
                {
                    DataGridViewCellCollection cells = segmentGrid.Rows[row.Segment.Index].Cells;
                    cells[1].Value = row.Kw.ToString("0.##", CultureInfo.InvariantCulture);
                    cells[2].Value = row.Result.FlowM3h.ToString("0.00", CultureInfo.InvariantCulture);
                    cells[3].Value = "DN" + row.Result.AutoDn.ToString(CultureInfo.InvariantCulture);
                    cells[4].Value = "DN" + row.Result.Dn.ToString(CultureInfo.InvariantCulture);
                    cells[5].Value = row.Manual ? ManualMark : "";
                    cells[6].Value = row.Result.Velocity.ToString("0.00", CultureInfo.InvariantCulture);
                    cells[7].Value = row.Result.PaPerM.ToString("0", CultureInfo.InvariantCulture);
                    cells[8].Value = row.Note;
                }
            }
            finally
            {
                busy = false;
            }

            StringBuilder text = new StringBuilder(header());
            text.Append("  Total ").Append(sizing.TerminalTotalKw.ToString("0.##", CultureInfo.InvariantCulture)).Append(" kW = ")
                .Append(sizing.RootM3h.ToString("0.0", CultureInfo.InvariantCulture)).Append(" m3/h.");
            headerLabel.Text = text.ToString();
            warningBox.Text = string.Join(Environment.NewLine, sizing.Warnings
                .Concat(sizing.Segments.Where(s => s.Note.Length > 0 && !s.Manual)
                    .Where(s => (s.Result.Flags & (WaterFlags.NoFit | WaterFlags.NoFlow)) != 0)
                    .Select(s => "S" + (s.Segment.Index + 1).ToString(CultureInfo.InvariantCulture) + ": " + s.Note))
                .Concat(sizing.Segments.Where(s => s.Manual && s.Note.Length > 0)
                    .Select(s => "S" + (s.Segment.Index + 1).ToString(CultureInfo.InvariantCulture) + " (by hand): " + s.Note)));
            applyButton.Enabled = sizing.CanApply;
            NotifyView();
        }

        private void NotifyView()
        {
            if (busy || viewChanged == null || terminalGrid.Reselecting || segmentGrid.Reselecting)
                return;
            viewChanged(
                terminalGrid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index).ToList(),
                segmentGrid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index).ToList());
        }
    }

    // The AutoCAD side of the table: reads the terminals' loads, shows the table and keeps a transient preview of the
    // network (the selected rows in white). Nothing is written to the drawing here.
    internal static class WaterSizingSession
    {
        /// <summary>
        /// Settings dialog, then the table. Returns null when the user cancels either.
        /// </summary>
        internal static WaterSizingOutcome Run(Editor editor, Database db, WaterNetwork network, Action<string> log, WaterSizingAi ai = null)
        {
            WaterSizeOptions options = ai != null ? ai.Options : AskSettings(WaterSizeStore.Load());
            if (options == null)
                return null;

            WaterSizingSettings settings = options.ToSettings();
            TerminalReading[] readings = TerminalReader.ReadWater(db, network.TerminalPoints);
            List<WaterTerminalRow> rows = new List<WaterTerminalRow>();
            int[] given = new int[0];
            if (ai != null && ai.TerminalPoints.Count > 0)
            {
                given = TerminalMatch.Assign(
                    network.TerminalPoints.Select(t => new[] { t.X, t.Y }).ToList(), ai.TerminalPoints, WaterSizingAi.MatchTolerance);
                ai.Unmatched.Clear();
                for (int g = 0; g < given.Length; g++)
                {
                    if (given[g] < 0)
                        ai.Unmatched.Add(ai.TerminalPoints[g]);
                }
            }

            for (int i = 0; i < network.Terminals.Count; i++)
            {
                TerminalReading reading = readings[i];
                WaterTerminalRow row = new WaterTerminalRow
                {
                    Name = "T" + (i + 1).ToString(CultureInfo.InvariantCulture),
                    Source = reading.Source
                };
                if (reading.Water != null)
                    row.Kw = WaterNetworkSizing.KwOfReading(reading.Water, settings);
                int named = Array.IndexOf(given, i);
                if (named >= 0)
                {
                    row.Kw = ai.TerminalKw[named];
                    row.Source = "AI";
                }

                rows.Add(row);
            }

            ApplyFill(rows, options);
            log(string.Format(CultureInfo.InvariantCulture, "\n{0} terminals, {1} with a load reading.", rows.Count,
                rows.Count(r => r.Kw.HasValue)));

            PipeTransients preview = new PipeTransients();
            WaterNetworkSizing finalSizing = null;
            try
            {
                using (WaterSizingForm form = new WaterSizingForm(
                    () => PipeCatalog.Label(options.Kind) + " network, " + options.DeltaT.ToString("0.#", CultureInfo.InvariantCulture) + " K.",
                    rows,
                    network.Segments.Count,
                    (loads, manual) => WaterNetworkSizing.Compute(network, loads, settings, manual),
                    text => WaterNetworkSizing.ParseLoad(text, settings),
                    () =>
                    {
                        WaterSizeOptions again = AskSettings(options);
                        if (again != null)
                        {
                            options = again;
                            WaterSizingSettings fresh = again.ToSettings();
                            settings.Service = fresh.Service;
                            settings.DeltaT = fresh.DeltaT;
                            settings.Cop = fresh.Cop;
                            settings.Diversity = fresh.Diversity;
                            settings.MinDn = fresh.MinDn;
                            settings.SmallMaxVelocity = fresh.SmallMaxVelocity;
                            settings.LargeMaxPaPerM = fresh.LargeMaxPaPerM;
                            settings.LargeMaxVelocity = fresh.LargeMaxVelocity;
                        }

                        return again;
                    },
                    (selectedTerminals, selectedSegments) => Draw(editor, preview, network, rows, selectedTerminals, selectedSegments)))
                {
                    if (DialogHost.ShowModal(form) != DialogResult.OK)
                        return null;
                    finalSizing = form.FinalSizing;
                }
            }
            finally
            {
                preview.Dispose();
                TryUpdateScreen(editor);
            }

            if (finalSizing == null || !finalSizing.CanApply)
                return null;
            return new WaterSizingOutcome { Sizing = finalSizing, Options = options };
        }

        private static void ApplyFill(IList<WaterTerminalRow> rows, WaterSizeOptions options)
        {
            if (!options.FillKw.HasValue)
                return;
            foreach (WaterTerminalRow row in rows)
            {
                if (!row.Kw.HasValue)
                {
                    row.Kw = options.FillKw;
                    row.Source = "filled";
                }
            }
        }

        private static WaterSizeOptions AskSettings(WaterSizeOptions last)
        {
            using (WaterSizeSettingsForm form = new WaterSizeSettingsForm(last))
            {
                if (DialogHost.ShowModal(form) != DialogResult.OK)
                    return null;
                return form.Options;
            }
        }

        private static void Draw(Editor editor, PipeTransients preview, WaterNetwork network, IList<WaterTerminalRow> rows,
            IList<int> selectedTerminals, IList<int> selectedSegments)
        {
            double scale = PipeTransients.ViewSize();
            preview.Clear();
            foreach (WaterSegment segment in network.Segments)
            {
                bool selected = selectedSegments.Contains(segment.Index);
                preview.AddPolyline(new List<Vec2>(segment.Points), 0, selected ? (short)7 : (short)3, scale / (selected ? 120.0 : 400.0));
            }

            for (int i = 0; i < network.Terminals.Count; i++)
            {
                bool selected = selectedTerminals.Contains(i);
                short colour = selected ? (short)7 : (rows[i].Kw.HasValue ? (short)4 : (short)2);
                Vec2 at = network.TerminalPoints[i];
                preview.AddCircle(at, selected ? scale / 45.0 : scale / 90.0, 0, colour);
                preview.AddText(at + new Vec2(scale / 100.0, scale / 100.0), rows[i].Name, scale / 90.0, colour, 0);
            }

            preview.AddCircle(network.Net.Nodes[network.RootNetNode].Point, scale / 60.0, 0, 1);
            TryUpdateScreen(editor);
        }

        private static void TryUpdateScreen(Editor editor)
        {
            try
            {
                editor.UpdateScreen();
            }
            catch (System.Exception)
            {
                // A refused repaint only delays the preview.
            }
        }
    }
}
