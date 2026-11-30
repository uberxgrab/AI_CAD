using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;

namespace HvacAiCadAddin.Review
{
    /// <summary>What the palette asks of the code behind it. All calls come on the CAD main thread.</summary>
    internal interface IReviewPaletteActions
    {
        /// <summary>The pointer is over a row (id), or left the list (null).</summary>
        void Hover(string id);

        /// <summary>The selected row changed (null: none).</summary>
        void Select(string id);

        void Zoom(string id);

        /// <summary>The user typed a new name in the Name cell.</summary>
        void Rename(string id, string name);

        /// <summary>Room becomes shaft and the other way round.</summary>
        void ToggleKind(string id);

        void Delete(string id);

        /// <summary>Read the drafts from the drawing again (areas and warnings are recomputed from the outlines).</summary>
        void Refresh();

        /// <summary>Phase C3: draw (or hide) the openings Python closed.</summary>
        void ShowBridges(bool show);

        /// <summary>Phase C3: new rows from points inside rooms (-BOUNDARY) or from closed polylines.</summary>
        void AddRoom();

        /// <summary>Phase C3: run arch_rooms.py again on the same area, keeping the rows the user added or changed.</summary>
        void Recompute();

        void Commit();

        void Cancel();
    }

    /// <summary>
    /// The WinForms content of the room review window (docs/SIZING_REVIEW_PLAN.md, section 3.C): a summary line, a filter, the
    /// list (#, name, type, m2, warnings) and the buttons. Plain WinForms controls only (no CAD type), but it is NOT linked into
    /// the accoreconsole test projects, which show no window.
    /// </summary>
    internal sealed class ReviewPalette : UserControl
    {
        private const int NameColumn = 1;

        private readonly IReviewPaletteActions _actions;
        private readonly DataGridView _grid;
        private readonly Label _summary;
        private readonly ComboBox _filter;
        private readonly Button _zoom;
        private readonly Button _rename;
        private readonly Button _toggle;
        private readonly Button _delete;
        private readonly Button _refresh;
        private readonly Button _add;
        private readonly Button _recompute;
        private readonly CheckBox _bridges;
        private readonly Button _commit;
        private readonly Button _cancel;
        private readonly Label _status;
        private readonly List<ReviewRow> _all = new List<ReviewRow>();
        private bool _filling;

        // A grid selects its first row when it is first shown. That is not the user's choice, so selections count only after
        // the first mouse or key press in the grid (or a test hook): opening the window selects nothing in the drawing.
        private bool _armed;

        internal ReviewPalette(IReviewPaletteActions actions)
        {
            _actions = actions;
            _summary = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 32, Padding = new Padding(4, 6, 4, 2), Text = "" };
            _filter = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
            _filter.Items.AddRange(new object[] { "Show: all", "Show: with warnings", "Show: rooms", "Show: shafts" });
            _filter.SelectedIndex = 0;
            _bridges = new CheckBox { Dock = DockStyle.Top, Checked = true, Text = "Show closed openings (red dashes: check them)", Padding = new Padding(4, 0, 0, 0) };
            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = false,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                MultiSelect = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                EditMode = DataGridViewEditMode.EditProgrammatically,
                BackgroundColor = SystemColors.Window
            };
            _grid.Columns.Add("id", "#");
            _grid.Columns.Add("name", "Name");
            _grid.Columns.Add("kind", "Type");
            _grid.Columns.Add("area", "m2");
            _grid.Columns.Add("flags", "Warnings");
            _grid.Columns[0].FillWeight = 14;
            _grid.Columns[1].FillWeight = 40;
            _grid.Columns[2].FillWeight = 16;
            _grid.Columns[3].FillWeight = 16;
            _grid.Columns[4].FillWeight = 60;
            foreach (int index in new[] { 0, 2, 3, 4 })
                _grid.Columns[index].ReadOnly = true;

            _zoom = new Button { Text = "Zoom", AutoSize = true };
            _rename = new Button { Text = "Rename", AutoSize = true };
            _toggle = new Button { Text = "Room / shaft", AutoSize = true };
            _delete = new Button { Text = "Delete", AutoSize = true };
            _refresh = new Button { Text = "Refresh", AutoSize = true };
            _add = new Button { Text = "Add room...", AutoSize = true };
            _recompute = new Button { Text = "Recompute from walls", AutoSize = true };
            _commit = new Button { Text = "Commit", AutoSize = true };
            _cancel = new Button { Text = "Cancel", AutoSize = true };
            _status = new Label { AutoSize = false, Dock = DockStyle.Bottom, Height = 36, Text = "" };
            FlowLayoutPanel edits = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
            edits.Controls.Add(_zoom);
            edits.Controls.Add(_rename);
            edits.Controls.Add(_toggle);
            edits.Controls.Add(_delete);
            edits.Controls.Add(_refresh);
            edits.Controls.Add(_add);
            edits.Controls.Add(_recompute);
            FlowLayoutPanel ends = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
            ends.Controls.Add(new Label { AutoSize = true, Text = "Edit outlines with grips in the drawing. F2 or Rename: type a name. Split open spaces with lines on HVAC-ROOM-SPLIT, then Recompute from walls.", Margin = new Padding(3, 8, 12, 3), MaximumSize = new Size(280, 0) });
            ends.Controls.Add(_commit);
            ends.Controls.Add(_cancel);
            Controls.Add(_grid);
            Controls.Add(_bridges);
            Controls.Add(_filter);
            Controls.Add(_summary);
            Controls.Add(edits);
            Controls.Add(ends);
            Controls.Add(_status);

            _filter.SelectedIndexChanged += (sender, args) => Fill();
            _grid.CellMouseEnter += (sender, args) =>
            {
                if (args.RowIndex >= 0)
                    _actions.Hover(IdOf(args.RowIndex));
            };
            _grid.MouseLeave += (sender, args) => _actions.Hover(null);
            _grid.MouseDown += (sender, args) => _armed = true;
            _grid.KeyDown += (sender, args) =>
            {
                _armed = true;
                if (args.KeyCode == Keys.F2)
                    BeginRename();
            };
            _grid.VisibleChanged += (sender, args) => ClearUnarmedSelection();
            _grid.HandleCreated += (sender, args) => ClearUnarmedSelection();
            _grid.SelectionChanged += (sender, args) =>
            {
                if (!_filling && _armed)
                    _actions.Select(SelectedId());
            };
            _grid.CellDoubleClick += (sender, args) =>
            {
                if (args.RowIndex >= 0)
                    _actions.Zoom(IdOf(args.RowIndex));
            };
            _grid.CellEndEdit += (sender, args) =>
            {
                if (_filling || args.RowIndex < 0 || args.ColumnIndex != NameColumn)
                    return;
                string id = IdOf(args.RowIndex);
                string text = Convert.ToString(_grid.Rows[args.RowIndex].Cells[NameColumn].Value, CultureInfo.CurrentCulture) ?? "";
                if (id != null)
                    _actions.Rename(id, text.Trim());
            };
            _zoom.Click += (sender, args) => WithSelected(_actions.Zoom);
            _rename.Click += (sender, args) => BeginRename();
            _toggle.Click += (sender, args) => WithSelected(_actions.ToggleKind);
            _delete.Click += (sender, args) => WithSelected(_actions.Delete);
            _refresh.Click += (sender, args) => _actions.Refresh();
            _add.Click += (sender, args) => _actions.AddRoom();
            _recompute.Click += (sender, args) => _actions.Recompute();
            _bridges.CheckedChanged += (sender, args) => _actions.ShowBridges(_bridges.Checked);
            _commit.Click += (sender, args) => _actions.Commit();
            _cancel.Click += (sender, args) => _actions.Cancel();
        }

        private void WithSelected(Action<string> action)
        {
            string id = SelectedId();
            if (id != null)
                action(id);
            else
                SetStatus("Select a row first.");
        }

        private void BeginRename()
        {
            if (_grid.SelectedRows.Count == 0)
            {
                SetStatus("Select a row first.");
                return;
            }

            _grid.CurrentCell = _grid.Rows[_grid.SelectedRows[0].Index].Cells[NameColumn];
            _grid.BeginEdit(true);
        }

        private void ClearUnarmedSelection()
        {
            if (_armed)
                return;
            _filling = true;
            try
            {
                _grid.ClearSelection();
                _grid.CurrentCell = null;
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                _filling = false;
            }
        }

        internal int RowCount { get { return _grid.Rows.Count; } }

        internal int AllRowCount { get { return _all.Count; } }

        internal string SummaryText { get { return _summary.Text; } }

        internal bool WriteEnabled { get { return _commit.Enabled; } }

        internal Button ToggleButton { get { return _toggle; } }

        internal Button DeleteButton { get { return _delete; } }

        internal Button CommitButton { get { return _commit; } }

        internal Button CancelButton { get { return _cancel; } }

        internal Button RefreshButton { get { return _refresh; } }

        internal Button AddButton { get { return _add; } }

        internal Button RecomputeButton { get { return _recompute; } }

        /// <summary>The "Show closed openings" box (the test hooks set it through <see cref="SetBridgesTicked"/>).</summary>
        internal bool BridgesTicked { get { return _bridges.Checked; } }

        internal void SetBridgesTicked(bool ticked)
        {
            _bridges.Checked = ticked;
        }

        internal void SetStatus(string text)
        {
            _status.Text = text ?? "";
        }

        internal void SetSummary(string text)
        {
            _summary.Text = text ?? "";
        }

        /// <summary>The buttons that write to the drawing wait while a command runs (they start a command themselves).</summary>
        internal void SetWriteEnabled(bool enabled)
        {
            _rename.Enabled = enabled;
            _toggle.Enabled = enabled;
            _delete.Enabled = enabled;
            _add.Enabled = enabled;
            _recompute.Enabled = enabled;
            _commit.Enabled = enabled;
            _cancel.Enabled = enabled;
        }

        internal string SelectedId()
        {
            if (_grid.SelectedRows.Count == 0)
                return null;
            return IdOf(_grid.SelectedRows[0].Index);
        }

        private string IdOf(int rowIndex)
        {
            return rowIndex >= 0 && rowIndex < _grid.Rows.Count ? Convert.ToString(_grid.Rows[rowIndex].Cells[0].Value) : null;
        }

        internal int IndexOf(string id)
        {
            for (int i = 0; i < _grid.Rows.Count; i++)
            {
                if (IdOf(i) == id)
                    return i;
            }

            return -1;
        }

        /// <summary>The name shown in the list for a row, or null when the row is not shown.</summary>
        internal string NameOf(string id)
        {
            int index = IndexOf(id);
            return index < 0 ? null : Convert.ToString(_grid.Rows[index].Cells[NameColumn].Value, CultureInfo.CurrentCulture);
        }

        /// <summary>Fills the list again and keeps the selected id when it is still there.</summary>
        internal void SetRows(IList<ReviewRow> rows)
        {
            _all.Clear();
            _all.AddRange(rows);
            Fill();
        }

        private bool Shown(ReviewRow row)
        {
            switch (_filter.SelectedIndex)
            {
                case 1:
                    return !string.IsNullOrEmpty(row.Flags);
                case 2:
                    return row.Kind != "shaft";
                case 3:
                    return row.Kind == "shaft";
                default:
                    return true;
            }
        }

        private void Fill()
        {
            string keep = SelectedId();
            _filling = true;
            try
            {
                _grid.Rows.Clear();
                foreach (ReviewRow row in _all)
                {
                    if (!Shown(row))
                        continue;
                    int index = _grid.Rows.Add(row.Id, row.Name, row.Kind == "shaft" ? "shaft" : "room",
                        row.AreaM2.ToString("0.0", CultureInfo.InvariantCulture), row.Flags);
                    if (!string.IsNullOrEmpty(row.Flags))
                        _grid.Rows[index].DefaultCellStyle.BackColor = Color.LemonChiffon;
                }

                _grid.ClearSelection();
                if (keep != null)
                {
                    int index = IndexOf(keep);
                    if (index >= 0)
                        _grid.Rows[index].Selected = true;
                }
            }
            finally
            {
                _filling = false;
            }
        }

        // Test hooks (used by the runtime checks and the scripted tests): they raise the SAME events the user's mouse and keyboard
        // raise, so the whole chain handler -> session -> transient runs. A real mouse over the palette can only be checked by hand.
        internal void SimulateHover(int rowIndex)
        {
            _grid.CreateControl();
            Raise("OnCellMouseEnter", new DataGridViewCellEventArgs(0, rowIndex));
        }

        internal void ClearSelection()
        {
            _armed = true;
            _grid.ClearSelection();
        }

        internal void SimulateSelect(int rowIndex)
        {
            _armed = true;
            _grid.ClearSelection();
            _grid.Rows[rowIndex].Selected = true;
            if (_grid.Rows[rowIndex].Cells.Count > 0)
                _grid.CurrentCell = _grid.Rows[rowIndex].Cells[NameColumn];
        }

        /// <summary>Clicks a button as the user does (its Click handler runs), also when the window is not drawn yet.</summary>
        internal void Press(Button button)
        {
            MethodInfo info = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
            if (info == null)
                throw new InvalidOperationException("Control.OnClick not found");
            info.Invoke(button, new object[] { EventArgs.Empty });
        }

        internal void SimulateDoubleClick(int rowIndex)
        {
            Raise("OnCellDoubleClick", new DataGridViewCellEventArgs(0, rowIndex));
        }

        /// <summary>Types a name in the Name cell of a row and ends the edit, as the user does.</summary>
        internal void SimulateRename(int rowIndex, string name)
        {
            _grid.Rows[rowIndex].Cells[NameColumn].Value = name;
            Raise("OnCellEndEdit", new DataGridViewCellEventArgs(NameColumn, rowIndex));
        }

        private void Raise(string method, DataGridViewCellEventArgs args)
        {
            MethodInfo info = typeof(DataGridView).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);
            if (info == null)
                throw new InvalidOperationException("DataGridView." + method + " not found");
            info.Invoke(_grid, new object[] { args });
        }
    }
}
