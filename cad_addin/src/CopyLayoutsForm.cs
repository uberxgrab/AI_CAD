using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using HvacAiCadAddin.Layouts;

namespace HvacAiCadAddin.Commands
{
    /// <summary>
    /// HVACCOPYTOLAYOUTS dialog: the source layout, the target layouts (ticks) with what will be erased and copied on each, and "Only the
    /// selected objects" when the pickfirst selection lies on the current layout and that layout is the source. OK asks for confirmation
    /// (not in test mode, where DialogHost presses OK with the defaults); the command then erases and copies. "Align by" chooses the mark by
    /// which the kept viewports of a target are moved; the mark and the move of every target are listed, yellow when they need a look.
    /// </summary>
    internal sealed class CopyLayoutsForm : Form
    {
        private const int ColTick = 0, ColName = 1, ColNow = 2, ColErase = 3, ColCopy = 4, ColKept = 5, ColAlign = 6;

        private readonly IList<LayoutContent> paper;
        private readonly string currentLayout;
        private readonly ICollection<long> selected;

        private readonly ComboBox sourceBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        private readonly DataGridView grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            BackgroundColor = SystemColors.Window,
            EditMode = DataGridViewEditMode.EditOnEnter
        };

        private static readonly KeyValuePair<LayoutAlign, string>[] AlignChoices =
        {
            new KeyValuePair<LayoutAlign, string>(LayoutAlign.Auto, "Auto (frame block, else plot window)"),
            new KeyValuePair<LayoutAlign, string>(LayoutAlign.Block, "Frame block"),
            new KeyValuePair<LayoutAlign, string>(LayoutAlign.Window, "Plot window"),
            new KeyValuePair<LayoutAlign, string>(LayoutAlign.Keep, "Keep coordinates (no move)")
        };

        private readonly ComboBox alignBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        private readonly CheckBox pageSetupBox = new CheckBox
        {
            AutoSize = true, Checked = true, Text = "Copy the page setup of the source layout", Margin = new Padding(20, 6, 3, 3)
        };
        private readonly CheckBox onlySelectedBox = new CheckBox { AutoSize = true };
        private readonly Label summaryLabel = new Label { AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
        private readonly Button okButton = new Button { Text = "OK", AutoSize = true };
        private readonly Button cancelButton = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        private readonly Button allButton = new Button { Text = "Tick all", AutoSize = true };
        private readonly Button noneButton = new Button { Text = "Tick none", AutoSize = true };

        private bool loading;

        internal CopyLayoutsChoice Choice { get; private set; }

        /// <param name="selected">Handles of the pickfirst selection (any space); "Only the selected objects" uses those on the source layout.</param>
        internal CopyLayoutsForm(IList<LayoutContent> paper, string currentLayout, ICollection<long> selected)
        {
            this.paper = paper;
            this.currentLayout = currentLayout;
            this.selected = selected ?? new List<long>();

            Text = "HVACCOPYTOLAYOUTS - copy the paper space objects of one layout to other layouts";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = true;
            ShowInTaskbar = false;
            Size = new Size(1120, 600);
            MinimumSize = new Size(640, 400);
            AcceptButton = okButton;
            CancelButton = cancelButton;

            TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(8) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            FlowLayoutPanel top = Flow();
            top.Controls.Add(new Label { Text = "Source layout:", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
            foreach (LayoutContent item in paper)
                sourceBox.Items.Add(item.Name);
            top.Controls.Add(sourceBox);
            top.Controls.Add(onlySelectedBox);
            layout.Controls.Add(top, 0, 0);

            FlowLayoutPanel align = Flow();
            align.Controls.Add(new Label { Text = "Align by:", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
            foreach (KeyValuePair<LayoutAlign, string> item in AlignChoices)
                alignBox.Items.Add(item.Value);
            alignBox.SelectedIndex = 0;
            align.Controls.Add(alignBox);
            align.Controls.Add(pageSetupBox);
            layout.Controls.Add(align, 0, 1);

            BuildGrid();
            layout.Controls.Add(grid, 0, 2);

            FlowLayoutPanel ticks = Flow();
            ticks.Controls.Add(allButton);
            ticks.Controls.Add(noneButton);
            layout.Controls.Add(ticks, 0, 3);

            layout.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(1070, 0),
                ForeColor = SystemColors.GrayText,
                Text = "On every ticked layout ALL objects except the viewports are erased (also on locked, frozen and off layers; the layers stay as "
                    + "they are) and the objects of the source are copied at the source's coordinates. The viewports of the target (and their clip "
                    + "boundaries) are never erased; they are moved so that the target's mark lies on the source's, and their views do not change. "
                    + "Yellow: no mark, or the frame block and the plot window disagree (for example a layout filled by an older version of this "
                    + "command: choose Plot window). Model space is not touched. One U undoes the whole command."
            }, 0, 4);

            FlowLayoutPanel buttons = Flow();
            buttons.Controls.Add(okButton);
            buttons.Controls.Add(cancelButton);
            buttons.Controls.Add(summaryLabel);
            layout.Controls.Add(buttons, 0, 5);
            Controls.Add(layout);

            loading = true;
            string source = CopyLayouts.DefaultSource(paper, currentLayout);
            sourceBox.SelectedItem = source;
            FillRows(source, CopyLayouts.DefaultTargets(paper, source));
            onlySelectedBox.Checked = SelectionOnSource(source) > 0;
            loading = false;
            Recalculate();

            sourceBox.SelectedIndexChanged += (s, e) => OnSourceChanged();
            onlySelectedBox.CheckedChanged += (s, e) => Recalculate();
            alignBox.SelectedIndexChanged += (s, e) => Recalculate();
            pageSetupBox.CheckedChanged += (s, e) => Recalculate();
            grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (grid.IsCurrentCellDirty)
                    grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.CellValueChanged += (s, e) => { if (!loading && e.ColumnIndex == ColTick) Recalculate(); };
            allButton.Click += (s, e) => SetTicks(true);
            noneButton.Click += (s, e) => SetTicks(false);
            okButton.Click += OnOk;
        }

        private static FlowLayoutPanel Flow()
        {
            return new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
        }

        private static DataGridViewTextBoxColumn Column(string header, int width, bool fill)
        {
            DataGridViewTextBoxColumn column = new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                Width = width,
                ReadOnly = true,
                SortMode = DataGridViewColumnSortMode.NotSortable
            };
            if (fill)
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            return column;
        }

        private void BuildGrid()
        {
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Target", Width = 60, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(Column("Layout (tab order)", 190, false));
            grid.Columns.Add(Column("Objects now", 80, false));
            grid.Columns.Add(Column("Will erase", 100, false));
            grid.Columns.Add(Column("Will copy", 70, false));
            grid.Columns.Add(Column("Kept", 170, false));
            grid.Columns.Add(Column("Mark and move of the viewports", 300, true));
            grid.Columns[ColAlign].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        }

        private int SelectionOnSource(string source)
        {
            if (!string.Equals(source, currentLayout, StringComparison.OrdinalIgnoreCase))
                return 0;
            return CopyLayouts.SelectedOnLayout(CopyLayouts.Find(paper, source), selected).Count;
        }

        private void FillRows(string source, ICollection<string> ticked)
        {
            grid.Rows.Clear();
            HashSet<string> wanted = new HashSet<string>(ticked, StringComparer.OrdinalIgnoreCase);
            foreach (LayoutContent item in paper)
            {
                bool isSource = string.Equals(item.Name, source, StringComparison.OrdinalIgnoreCase);
                int row = grid.Rows.Add(!isSource && wanted.Contains(item.Name), item.Name, item.Items.Count, "", "", "", "");
                if (isSource)
                {
                    grid.Rows[row].Cells[ColTick].ReadOnly = true;
                    grid.Rows[row].DefaultCellStyle.ForeColor = SystemColors.GrayText;
                }
            }
        }

        private void OnSourceChanged()
        {
            if (loading)
                return;
            string source = (string)sourceBox.SelectedItem;
            List<string> ticked = TickedNames().Where(n => !string.Equals(n, source, StringComparison.OrdinalIgnoreCase)).ToList();
            loading = true;
            FillRows(source, ticked);
            onlySelectedBox.Checked = SelectionOnSource(source) > 0;
            loading = false;
            Recalculate();
        }

        private void SetTicks(bool on)
        {
            string source = (string)sourceBox.SelectedItem;
            loading = true;
            foreach (DataGridViewRow row in grid.Rows)
                if (!string.Equals((string)row.Cells[ColName].Value, source, StringComparison.OrdinalIgnoreCase))
                    row.Cells[ColTick].Value = on;
            loading = false;
            Recalculate();
        }

        private List<string> TickedNames()
        {
            return grid.Rows.Cast<DataGridViewRow>()
                .Where(r => r.Cells[ColTick].Value is bool && (bool)r.Cells[ColTick].Value)
                .Select(r => (string)r.Cells[ColName].Value).ToList();
        }

        private CopyLayoutsChoice CurrentChoice()
        {
            string source = (string)sourceBox.SelectedItem;
            return new CopyLayoutsChoice
            {
                Source = source,
                Targets = TickedNames().Where(n => !string.Equals(n, source, StringComparison.OrdinalIgnoreCase)).ToList(),
                OnlySelected = onlySelectedBox.Enabled && onlySelectedBox.Checked,
                Align = AlignChoices[alignBox.SelectedIndex].Key,
                PageSetup = pageSetupBox.Checked
            };
        }

        private CopyLayoutsPlan Recalculate()
        {
            string source = (string)sourceBox.SelectedItem;
            int onSource = SelectionOnSource(source);
            onlySelectedBox.Enabled = onSource > 0;
            onlySelectedBox.Text = onSource > 0
                ? "Only the selected objects (" + CopyLayouts.Count(onSource, "object") + " selected on " + source + ")"
                : "Only the selected objects (select them on the current layout before the command)";

            CopyLayoutsChoice choice = CurrentChoice();
            CopyLayoutsPlan plan = CopyLayouts.Plan(paper, choice,
                choice.OnlySelected ? selected : null);
            Dictionary<string, TargetPlan> byName = plan.Targets.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in grid.Rows)
            {
                string name = (string)row.Cells[ColName].Value;
                TargetPlan target;
                string align = "";
                bool check = false;
                if (string.Equals(name, source, StringComparison.OrdinalIgnoreCase))
                {
                    row.Cells[ColErase].Value = "(source)";
                    row.Cells[ColCopy].Value = "";
                    row.Cells[ColKept].Value = plan.Skipped.Count > 0 ? "not copied: " + string.Join("; ", plan.Skipped) : "";
                }
                else if (byName.TryGetValue(name, out target))
                {
                    row.Cells[ColErase].Value = target.EraseOnLockedLayers > 0
                        ? target.Erase.Count + " (" + target.EraseOnLockedLayers + " locked)"
                        : target.Erase.Count.ToString();
                    row.Cells[ColCopy].Value = plan.Copy.Count;
                    row.Cells[ColKept].Value = CopyLayouts.Count(target.KeptViewports, "viewport")
                        + (target.KeptBoundaries > 0 ? ", " + CopyLayouts.Count(target.KeptBoundaries, "clip boundary", "clip boundaries") : "");
                    align = CopyLayouts.AlignmentText(target.Alignment);
                    check = target.Alignment.Warning != null;
                }
                else
                {
                    row.Cells[ColErase].Value = "";
                    row.Cells[ColCopy].Value = "";
                    row.Cells[ColKept].Value = "";
                }

                row.Cells[ColAlign].Value = align;
                row.Cells[ColAlign].ToolTipText = align;
                row.Cells[ColKept].ToolTipText = (string)row.Cells[ColKept].Value;
                row.Cells[ColAlign].Style.BackColor = check ? Color.Yellow : Color.Empty;
                row.Cells[ColAlign].Style.ForeColor = check ? Color.Black : Color.Empty;
            }

            // Nothing to copy: OK stays off, since erasing the targets would only empty them (report 26/12).
            string nothing = CopyLayouts.NothingToCopy(plan);
            okButton.Enabled = choice.Targets.Count > 0 && nothing == null;
            summaryLabel.ForeColor = nothing != null ? Color.Firebrick : SystemColors.ControlText;
            summaryLabel.MaximumSize = new Size(640, 0);
            summaryLabel.Text = choice.Targets.Count == 0
                ? "Tick at least one target layout."
                : nothing ?? "Copies " + CopyLayouts.Count(plan.Copy.Count, "object") + " of " + source + " to " + CopyLayouts.Count(plan.Targets.Count, "layout")
                    + " after erasing " + CopyLayouts.Count(plan.TotalErase, "object") + " there; moves "
                    + CopyLayouts.Count(plan.Targets.Sum(t => t.MovedViewports), "viewport") + "; page setup " + (plan.PageSetup ? "copied." : "not changed.");
            return plan;
        }

        private void OnOk(object sender, EventArgs e)
        {
            CopyLayoutsChoice choice = CurrentChoice();
            string error = CopyLayouts.Validate(paper, choice);
            if (error != null)
            {
                summaryLabel.Text = error;
                return;
            }

            CopyLayoutsPlan plan = Recalculate();
            if (CopyLayouts.NothingToCopy(plan) != null)
                return;
            if (!TestMode.Enabled && MessageBox.Show(this, CopyLayouts.Confirmation(plan), Text, MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            Choice = choice;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
