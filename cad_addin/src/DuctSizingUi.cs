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
using HvacAiCadAddin.Sizing;

namespace HvacAiCadAddin.Commands
{
    /// <summary>What the duct sizing table accepted: the sizing to set on the network and the output choices.</summary>
    internal sealed class DuctSizingOutcome
    {
        public DuctNetworkSizing Sizing;
        public DuctSizingSettings Settings;
        public DuctSizingOptions Options;
    }

    /// <summary>
    /// What the AI bridge passes to the calculate mode (phase E): the settings the user would have in the dialog, with the AI's fields over
    /// them (never saved), and the airflow of some terminals by position. The settings dialog is not shown (the table has a Settings button);
    /// the sizes are never the AI's: the user edits the table and applies it.
    /// </summary>
    internal sealed class DuctSizingAi
    {
        public DuctPreset? Preset;
        public double? FillCmh;
        /// <summary>none, size or size_flow; null = the remembered choice.</summary>
        public string Labels;
        /// <summary>Terminal positions (x, y) and their airflow in CMH.</summary>
        public List<double[]> TerminalPoints = new List<double[]>();
        public List<double> TerminalCmh = new List<double>();
        /// <summary>Set by the session: the terminals the AI named that no terminal of the network matched.</summary>
        public List<double[]> Unmatched = new List<double[]>();
        /// <summary>Set by the session: the preset the table ended with, the terminals of the network and how many had an airflow.</summary>
        public DuctPreset? UsedPreset;
        public int Terminals;
        public int WithFlow;

        /// <summary>A terminal is matched to the point within this distance (mm).</summary>
        public const double MatchTolerance = 500;
    }

    /// <summary>One terminal row of the table.</summary>
    internal sealed class DuctTerminalRow
    {
        public string Name;
        public string Source;
        public double? Cmh;
        /// <summary>An inline diffuser (no flexible duct).</summary>
        public bool Inline;
    }

    // The table of the "calculate from airflow" mode of HVACDUCTLINE, built on the pattern of the shared SizingForm
    // (units on the left, segments on the right, hand sizes marked, warnings below, Recalculate / Apply / Cancel) but
    // with its own cells: duct sizes are typed (500x400, D300), not picked from a list. The form holds no sizing
    // rules: every change calls back into the AutoCAD-free DuctNetworkSizing.
    internal sealed class DuctSizingForm : Form
    {
        private const string ManualMark = "✎";

        private readonly IList<DuctTerminalRow> terminals;
        private readonly Func<double?[], Dictionary<int, DuctSize>, Dictionary<int, double>, DuctNetworkSizing> compute;
        private readonly Func<DuctSizingChoice> editSettings;
        private readonly Action<IList<int>, IList<int>> viewChanged;
        private readonly string headerPrefix;
        private readonly Dictionary<int, DuctSize> manual = new Dictionary<int, DuctSize>();
        /// <summary>Flexible duct diameters typed in the "Flex D" column, by terminal row.</summary>
        private readonly Dictionary<int, double> flexManual = new Dictionary<int, double>();
        /// <summary>The dialog's flexible duct diameter (terminals without airflow); null = no flexible ducts, no "Flex D" column.</summary>
        private readonly double? flexFallback;
        private readonly double?[] flows;
        private bool roundShape;
        private bool busy;

        private readonly DataGridView terminalGrid = NewGrid();
        private readonly DataGridView segmentGrid = NewGrid();
        private readonly Label headerLabel = new Label { AutoSize = true, Margin = new Padding(3, 3, 3, 6) };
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

        internal DuctNetworkSizing FinalSizing { get; private set; }

        internal DuctSizingForm(
            string headerPrefix,
            IList<DuctTerminalRow> terminals,
            int segmentCount,
            bool roundShape,
            Func<double?[], Dictionary<int, DuctSize>, Dictionary<int, double>, DuctNetworkSizing> compute,
            Func<DuctSizingChoice> editSettings,
            Action<IList<int>, IList<int>> viewChanged,
            double? flexFallback = null)
        {
            this.flexFallback = flexFallback;
            this.headerPrefix = headerPrefix;
            this.terminals = terminals;
            this.compute = compute;
            this.editSettings = editSettings;
            this.viewChanged = viewChanged;
            this.roundShape = roundShape;
            flows = terminals.Select(t => t.Cmh).ToArray();

            Text = "HVACDUCTLINE: duct sizes from the airflow";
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
            terminalGrid.SelectionChanged += (s, e) => NotifyView();
            segmentGrid.SelectionChanged += (s, e) => NotifyView();
            Shown += (s, e) =>
            {
                terminalGrid.ClearSelection();
                segmentGrid.ClearSelection();
                Recalculate();
            };
        }

        private static DataGridView NewGrid()
        {
            return new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                BackgroundColor = SystemColors.Window,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None
            };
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

            GroupBox left = new GroupBox { Text = "Terminals (flow in CMH; type 250 L/s or 800)", Dock = DockStyle.Fill };
            TableLayoutPanel leftTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            leftTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            leftTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            terminalGrid.Columns.Add(Column("#", 46, true));
            DataGridViewTextBoxColumn source = Column("Source", 160, true);
            source.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            terminalGrid.Columns.Add(source);
            terminalGrid.Columns.Add(Column("Flow (CMH)", 100, false));
            if (flexFallback.HasValue)
                terminalGrid.Columns.Add(Column("Flex D", 70, false));
            foreach (DuctTerminalRow row in terminals)
            {
                int at = terminalGrid.Rows.Add();
                terminalGrid.Rows[at].Cells[0].Value = row.Name;
                terminalGrid.Rows[at].Cells[1].Value = string.IsNullOrEmpty(row.Source) ? "-" : row.Source;
                if (flexFallback.HasValue && row.Inline)
                {
                    terminalGrid.Rows[at].Cells[3].Value = "-";
                    terminalGrid.Rows[at].Cells[3].ReadOnly = true; // an inline diffuser gets no flexible duct
                }
            }

            leftTable.Controls.Add(terminalGrid, 0, 0);
            FlowLayoutPanel bulk = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = System.Windows.Forms.FlowDirection.LeftToRight };
            bulk.Controls.Add(new Label { Text = "Fill the empty terminals with (CMH)", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
            bulk.Controls.Add(fillBox);
            Button fill = new Button { Text = "Fill", AutoSize = true };
            fill.Click += OnFill;
            bulk.Controls.Add(fill);
            leftTable.Controls.Add(bulk, 0, 1);
            left.Controls.Add(leftTable);
            split.Panel1.Controls.Add(left);

            GroupBox right = new GroupBox { Text = "Duct segments (S1 is next to the fan; type a size such as 500x400 or D300 to set it by hand, empty to go back)", Dock = DockStyle.Fill };
            segmentGrid.Columns.Add(Column("#", 46, true));
            segmentGrid.Columns.Add(Column("Role", 64, true));
            segmentGrid.Columns.Add(Column("Flow (CMH)", 80, true));
            segmentGrid.Columns.Add(Column("Auto size", 90, true));
            segmentGrid.Columns.Add(Column("Size", 90, false));
            DataGridViewTextBoxColumn mark = Column("", 28, true);
            mark.DefaultCellStyle.Font = new System.Drawing.Font("Segoe UI Symbol", 9F);
            mark.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            segmentGrid.Columns.Add(mark);
            segmentGrid.Columns.Add(Column("v (m/s)", 60, true));
            segmentGrid.Columns.Add(Column("Pa/m", 60, true));
            DataGridViewTextBoxColumn warning = Column("Warning", 200, true);
            warning.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            segmentGrid.Columns.Add(warning);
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
            AcceptButton = applyButton;
            CancelButton = cancel;
            return panel;
        }

        // ------------------------------------------------------------------ editing

        private void OnTerminalEdited(object sender, DataGridViewCellEventArgs e)
        {
            if (!busy && e.RowIndex >= 0 && e.ColumnIndex == 3 && flexFallback.HasValue)
            {
                OnFlexEdited(e.RowIndex);
                return;
            }

            if (busy || e.RowIndex < 0 || e.ColumnIndex != 2)
                return;
            string text = Convert.ToString(terminalGrid.Rows[e.RowIndex].Cells[2].Value, CultureInfo.InvariantCulture) ?? "";
            double cmh;
            if (text.Trim().Length == 0)
            {
                flows[e.RowIndex] = null;
            }
            else if (FlowText.TryTypedAirflow(text, out cmh))
            {
                flows[e.RowIndex] = cmh;
                if (string.IsNullOrEmpty(terminals[e.RowIndex].Source) || terminals[e.RowIndex].Source == "-")
                    terminalGrid.Rows[e.RowIndex].Cells[1].Value = "typed";
            }

            Recalculate();
        }

        // "Flex D": a diameter typed by hand (250, D250, Ø250), empty to go back to the calculated one; other text is ignored.
        private void OnFlexEdited(int row)
        {
            string text = (Convert.ToString(terminalGrid.Rows[row].Cells[3].Value, CultureInfo.InvariantCulture) ?? "").Trim();
            DuctSize size;
            if (text.Length == 0)
                flexManual.Remove(row);
            else if (DuctSize.TryParseAny(text, true, out size) && size.IsValid && size.IsRound
                && size.Width >= DuctLineOptions.MinFlexDiameter && size.Width <= DuctLineOptions.MaxFlexDiameter)
                flexManual[row] = size.Width;
            Recalculate();
        }

        private void OnSegmentEdited(object sender, DataGridViewCellEventArgs e)
        {
            if (busy || e.RowIndex < 0 || e.ColumnIndex != 4)
                return;
            string text = (Convert.ToString(segmentGrid.Rows[e.RowIndex].Cells[4].Value, CultureInfo.InvariantCulture) ?? "").Trim();
            DuctSize size;
            if (text.Length == 0)
                manual.Remove(e.RowIndex);
            else if (DuctSize.TryParseAny(text, roundShape || RowIsRound(e.RowIndex), out size) && size.IsValid)
                manual[e.RowIndex] = size;
            Recalculate();
        }

        // A row sized round in a rectangular network (the last duct before a flexible duct): a bare number is its diameter.
        private bool RowIsRound(int row)
        {
            return FinalSizing != null && row < FinalSizing.Segments.Count && FinalSizing.Segments[row].Size.IsRound;
        }

        private void OnFill(object sender, EventArgs e)
        {
            double cmh;
            if (!FlowText.TryTypedAirflow(fillBox.Text, out cmh))
            {
                warningBox.Text = "Type the flow for the empty terminals, for example 800 or 250 L/s.";
                return;
            }

            double?[] filled = DuctNetworkSizing.BulkFill(flows, cmh);
            for (int i = 0; i < flows.Length; i++)
            {
                if (!flows[i].HasValue)
                {
                    flows[i] = filled[i];
                    terminalGrid.Rows[i].Cells[1].Value = "filled";
                }
            }

            Recalculate();
        }

        private void OnSettings(object sender, EventArgs e)
        {
            DuctSizingChoice choice = editSettings();
            if (choice != null)
            {
                roundShape = choice.Settings.Round;
                manual.Clear();
                Recalculate();
            }
        }

        // ------------------------------------------------------------------ view

        internal void Recalculate()
        {
            DuctNetworkSizing sizing = compute(flows, manual, flexManual);
            FinalSizing = sizing;
            busy = true;
            try
            {
                for (int i = 0; i < flows.Length; i++)
                {
                    terminalGrid.Rows[i].Cells[2].Value = flows[i].HasValue
                        ? flows[i].Value.ToString("0.#", CultureInfo.InvariantCulture)
                        : "";
                }

                if (flexFallback.HasValue)
                {
                    foreach (DuctFlexSizing flex in sizing.Flexes)
                    {
                        if (flex.Terminal >= terminalGrid.Rows.Count)
                            continue;
                        terminalGrid.Rows[flex.Terminal].Cells[3].Value = (flex.Diameter ?? flexFallback.Value)
                            .ToString("0", CultureInfo.InvariantCulture) + (flex.Manual.HasValue ? " " + ManualMark : "");
                    }
                }

                foreach (DuctSegmentSizing row in sizing.Segments)
                {
                    DataGridViewCellCollection cells = segmentGrid.Rows[row.Segment].Cells;
                    cells[1].Value = row.Role.ToString().ToLowerInvariant();
                    cells[2].Value = row.FlowCmh.ToString("0", CultureInfo.InvariantCulture);
                    cells[3].Value = LabelOf(row.Auto);
                    cells[4].Value = row.Size.Label;
                    cells[5].Value = row.Manual ? ManualMark : "";
                    cells[6].Value = row.Used.Velocity.ToString("0.0", CultureInfo.InvariantCulture);
                    cells[7].Value = row.Used.PaPerM.ToString("0.00", CultureInfo.InvariantCulture);
                    cells[8].Value = row.Warning;
                }
            }
            finally
            {
                busy = false;
            }

            StringBuilder header = new StringBuilder(headerPrefix);
            header.Append("  Terminals ").Append(sizing.TerminalTotalCmh.ToString("0", CultureInfo.InvariantCulture)).Append(" CMH");
            if (sizing.DeviationPercent.HasValue)
                header.Append(string.Format(CultureInfo.InvariantCulture, " ({0:+0;-0;0}% against the fan)", sizing.DeviationPercent.Value));
            headerLabel.Text = header.ToString();
            warningBox.Text = string.Join(Environment.NewLine, sizing.Warnings
                .Concat(sizing.Segments.Where(s => s.Warning.Length > 0)
                    .Select(s => "S" + (s.Segment + 1).ToString(CultureInfo.InvariantCulture) + ": " + s.Warning)));
            applyButton.Enabled = sizing.CanApply;
            NotifyView();
        }

        private static string LabelOf(DuctSizeResult result)
        {
            return result.IsRound ? DuctSize.Round(result.Width).Label : DuctSize.Rect(result.Width, result.Height).Label;
        }

        private void NotifyView()
        {
            if (busy || viewChanged == null)
                return;
            viewChanged(
                terminalGrid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index).ToList(),
                segmentGrid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Index).ToList());
        }
    }

    // The AutoCAD side of the calculate mode: reads the terminals' airflow, asks the settings, shows the table and keeps
    // a transient preview of the network (the selected rows in white). Nothing is written to the drawing here.
    internal static class DuctSizingSession
    {
        /// <summary>
        /// Settings dialog, then the table. Returns null when the user cancels either. systems are the HVACNORM system
        /// codes of the selected lines; they pick the preset (else the last one used).
        /// </summary>
        internal static DuctSizingOutcome Run(Editor editor, Database db, DuctLineNetwork network, IEnumerable<string> systems,
            Action<string> log, DuctSizingAi ai = null, double? flexFallback = null, bool roundLast = false)
        {
            DuctSizingOptions last = DuctSizingStore.Load();
            DuctPreset? fromTags = DuctSizingSettings.PresetForSystems(systems);
            string note = fromTags.HasValue
                ? "The preset follows the HVACNORM system code of the selected lines."
                : "The selected lines name no known system: the last preset is used.";
            DuctSizingChoice choice;
            if (ai == null)
            {
                choice = AskSettings(last, fromTags ?? last.Preset, note);
                if (choice == null)
                    return null;
            }
            else
            {
                // The AI bridge: the remembered settings with the AI's fields over them, no settings dialog (never saved).
                DuctPreset preset = ai.Preset ?? fromTags ?? last.Preset;
                if (ai.FillCmh.HasValue)
                    last.FillCmh = ai.FillCmh;
                if (ai.Labels != null)
                {
                    last.WriteLabels = ai.Labels != "none";
                    last.LabelFlow = ai.Labels != "size";
                }

                string error;
                if (!last.IsValid(out error))
                {
                    log("\n" + error);
                    return null;
                }

                last.Preset = preset;
                choice = new DuctSizingChoice { Settings = last.ToSettings(preset), Options = last };
            }

            // Terminals and the fan.
            List<Vec2> points = network.Terminals.Select(t => t.Point).ToList();
            points.Add(network.RootPoint);
            TerminalReading[] readings = TerminalReader.ReadAirflow(db, points);
            TerminalReading fan = readings[readings.Length - 1];
            List<DuctTerminalRow> rows = new List<DuctTerminalRow>();
            int[] given = new int[0];
            if (ai != null && ai.TerminalPoints.Count > 0)
            {
                given = TerminalMatch.Assign(
                    network.Terminals.Select(t => new[] { t.Point.X, t.Point.Y }).ToList(), ai.TerminalPoints, DuctSizingAi.MatchTolerance);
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
                DuctTerminalRow row = new DuctTerminalRow
                {
                    Name = "T" + (i + 1).ToString(CultureInfo.InvariantCulture),
                    Source = !network.Terminals[i].Inline ? reading.Source
                        : reading.Source.Length > 0 ? reading.Source + " (inline)" : "inline diffuser",
                    Cmh = reading.Cmh,
                    Inline = network.Terminals[i].Inline
                };
                int named = Array.IndexOf(given, i);
                if (named >= 0)
                {
                    row.Cmh = ai.TerminalCmh[named];
                    row.Source = "AI";
                }

                if (!row.Cmh.HasValue && choice.Options.FillCmh.HasValue)
                {
                    row.Cmh = choice.Options.FillCmh;
                    row.Source = "filled";
                }

                rows.Add(row);
            }

            int found = rows.Count(r => r.Cmh.HasValue);
            if (ai != null)
            {
                ai.Terminals = rows.Count;
                ai.WithFlow = found;
            }
            int inline = network.Terminals.Count(t => t.Inline);
            log(string.Format(CultureInfo.InvariantCulture, "\n{0} terminals{3}, {1} with an airflow reading{2}.", rows.Count, found,
                fan.Cmh.HasValue ? "; the fan end reads " + fan.Cmh.Value.ToString("0", CultureInfo.InvariantCulture) + " CMH" : "",
                inline > 0 ? " (" + inline.ToString(CultureInfo.InvariantCulture) + " inline diffusers)" : ""));

            string header = "Fan end: " + (fan.Cmh.HasValue
                ? fan.Cmh.Value.ToString("0", CultureInfo.InvariantCulture) + " CMH (" + fan.Source + ")"
                : "no airflow reading") + ".";

            PipeTransients preview = new PipeTransients();
            DuctNetworkSizing finalSizing = null;
            try
            {
                using (DuctSizingForm form = new DuctSizingForm(
                    header,
                    rows,
                    network.Segments.Count,
                    choice.Settings.Round,
                    (flows, manual, flexManual) =>
                        DuctNetworkSizing.Compute(network, flows, choice.Settings, manual, fan.Cmh, choice.Options.ScaleToFan, flexManual,
                            roundLast),
                    () =>
                    {
                        DuctSizingChoice again = AskSettings(choice.Options, choice.Options.Preset, "");
                        if (again != null)
                        {
                            choice.Settings = again.Settings;
                            choice.Options = again.Options;
                        }

                        return again;
                    },
                    (selectedTerminals, selectedSegments) =>
                        Draw(editor, preview, network, rows, selectedTerminals, selectedSegments),
                    flexFallback))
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
            if (ai != null)
                ai.UsedPreset = choice.Settings.Preset;
            return new DuctSizingOutcome { Sizing = finalSizing, Settings = choice.Settings, Options = choice.Options };
        }

        private static DuctSizingChoice AskSettings(DuctSizingOptions options, DuctPreset preset, string note)
        {
            using (DuctSizingSettingsForm form = new DuctSizingSettingsForm(options, preset, note))
            {
                if (DialogHost.ShowModal(form) != DialogResult.OK)
                    return null;
                return form.Choice;
            }
        }

        private static void Draw(Editor editor, PipeTransients preview, DuctLineNetwork network, IList<DuctTerminalRow> rows,
            IList<int> selectedTerminals, IList<int> selectedSegments)
        {
            double scale = PipeTransients.ViewSize();
            preview.Clear();
            for (int i = 0; i < network.Segments.Count; i++)
            {
                DuctLineSegment segment = network.Segments[i];
                bool selected = selectedSegments.Contains(i);
                preview.AddPolyline(new List<Vec2> { segment.Start, segment.End }, 0, selected ? (short)7 : (short)3,
                    scale / (selected ? 120.0 : 400.0));
            }

            for (int i = 0; i < network.Terminals.Count; i++)
            {
                bool selected = selectedTerminals.Contains(i);
                short colour = selected ? (short)7 : (rows[i].Cmh.HasValue ? (short)4 : (short)2);
                preview.AddCircle(network.Terminals[i].Point, selected ? scale / 45.0 : scale / 90.0, 0, colour);
                preview.AddText(network.Terminals[i].Point + new Vec2(scale / 100.0, scale / 100.0), rows[i].Name, scale / 90.0, colour, 0);
            }

            preview.AddCircle(network.RootPoint, scale / 60.0, 0, 1);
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
