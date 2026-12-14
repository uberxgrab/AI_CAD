using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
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
            int firstRow = _grid.FirstDisplayedScrollingRowIndex;
            int hOffset = _grid.HorizontalScrollingOffset;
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
                int keptIndex = -1;
                if (keep != null)
                {
                    keptIndex = IndexOf(keep);
                    if (keptIndex >= 0)
                        _grid.Rows[keptIndex].Selected = true;
                }

                GridScroll.Restore(_grid, firstRow, hOffset, keptIndex);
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

namespace HvacAiCadAddin.Review
{
    /// <summary>What the HVACLOADUNITS window asks of the code behind it (phase D1). Rows are named by the room outline's handle.</summary>
    internal interface ILoadUnitsPaletteActions
    {
        void Hover(string key);

        void Select(string key);

        void Zoom(string key);

        /// <summary>A type key of the table, or "auto" (the type by the room name).</summary>
        void SetType(string key, string type);

        /// <summary>The room's W/m2 (null: the table's again).</summary>
        void SetWm2(string key, double? value);

        void SetSafety(double value);

        /// <summary>Pinned Daikin index and number of units (0: chosen by the program).</summary>
        void SetModel(string key, int index, int count);

        void AutoModel(string key);

        void Skip(string key);

        void ResetUnits(string key);

        /// <summary>The unit family of the room (null: the project default); a ducted family also has a variant and a flexible duct length.</summary>
        void SetFamily(string key, string family);

        /// <summary>The assembly variant (null: the room type's profile).</summary>
        void SetVariant(string key, string variant);

        /// <summary>The flexible duct length in mm (0: the profile's).</summary>
        void SetFlex(string key, double mm);

        /// <summary>The distance from the unit to its supply diffusers in mm (0: the profile's; plan P3: rigid duct first, then the flexible ducts).</summary>
        void SetReach(string key, double mm);

        /// <summary>S5: the room's own wall distance, gap along, gap across (mm) and rows (null: the room type's / project's value; ops set_wall, set_gap_along, set_gap_across, set_rows).</summary>
        void SetWall(string key, double? mm);

        void SetGapAlong(string key, double? mm);

        void SetGapAcross(string key, double? mm);

        /// <summary>B2 (docs/UNIT_BACKGAP_PLAN.md): the room's own gap at the rear-to-rear pairs of rows in mm (null: the room type's / project's value; op set_gap_back).</summary>
        void SetGapBack(string key, double? mm);

        void SetRows(string key, int? rows);

        /// <summary>F2 (docs/UNIT_FACING_PLAN.md): the room's own row facing "same" | "face" | "back" (null: the room type's / project's value; op set_facing).</summary>
        void SetFacing(string key, string facing);

        /// <summary>The flexible ducts of the row's ducted units drawn again between their end parts (after a unit, box or diffuser was moved; plan P2).</summary>
        void ReconnectFlex(string key);

        /// <summary>
        /// Multi-row edit: the Set* calls made inside <paramref name="edits"/> are planned and queued as ONE write (one undo group) instead of one
        /// each. True when that write was queued; <paramref name="planned"/> edits went into it, <paramref name="refused"/> were refused (the
        /// first <paramref name="reason"/>).
        /// </summary>
        bool Batch(Action edits, out int planned, out int refused, out string reason);

        void Refresh();

        void Commit();

        void Cancel();
    }

    /// <summary>
    /// The WinForms content of the HVACLOADUNITS window (docs/SIZING_REVIEW_PLAN.md, section 3.D): the PLACEHOLDER note, the safety
    /// factor, one row per room (room, type, m2, W/m2, kW, model, number, units, warnings) and the buttons. Plain WinForms controls only,
    /// shown in its own palette (or form) through ReviewHost; never created in accoreconsole.
    /// </summary>
    internal sealed class LoadUnitsPalette : UserControl
    {
        internal const int KeyColumn = 0;
        internal const int RoomColumn = 1;
        internal const int TypeColumn = 2;
        internal const int AreaColumn = 3;
        internal const int WColumn = 4;
        internal const int KwColumn = 5;
        internal const int ModelColumn = 6;
        internal const int CountColumn = 7;
        internal const int UnitsColumn = 8;
        internal const int UnitKwColumn = 9;
        internal const int FamilyColumn = 10;
        internal const int VariantColumn = 11;
        internal const int FlexColumn = 12;
        internal const int ReachColumn = 13;
        internal const int WallColumn = 14;
        internal const int GapAlongColumn = 15;
        internal const int GapAcrossColumn = 16;
        internal const int GapBackColumn = 17;
        internal const int RowsColumn = 18;
        internal const int FacingColumn = 19;
        internal const int FlagsColumn = 20;

        internal const string Auto = "auto";

        /// <summary>F2: the Huong list entry for "not set for this room" (the room type's / project's facing).</summary>
        internal const string FacingNone = "";

        /// <summary>F2: the Huong list label of a row facing (Same / Face / Back).</summary>
        internal static string FacingLabel(string facing)
        {
            string t = HvacAiCadAddin.Units.UnitSpacing.NormalizeFacing(facing);
            return t == null ? FacingNone : char.ToUpperInvariant(t[0]) + t.Substring(1);
        }

        /// <summary>The Family list entry for "the project default family".</summary>
        internal const string DefaultFamily = "(default)";

        private readonly ILoadUnitsPaletteActions _actions;
        private readonly DataGridView _grid;
        private readonly DataGridViewComboBoxColumn _type;
        private readonly DataGridViewComboBoxColumn _model;
        private readonly DataGridViewComboBoxColumn _family;
        private readonly DataGridViewComboBoxColumn _variant;
        private readonly DataGridViewComboBoxColumn _facing;
        private readonly ContextMenuStrip _columnMenu;
        private readonly Label _note;
        private readonly Label _summary;
        private readonly TextBox _safety;
        private readonly Button _safetySet;
        private readonly Button _zoom;
        private readonly Button _autoModel;
        private readonly Button _skip;
        private readonly Button _reset;
        private readonly Button _reconnect;
        private readonly Button _refresh;
        private readonly Button _commit;
        private readonly Button _cancel;
        private readonly Label _moved;
        private readonly Label _status;
        private List<LoadUnitsRowView> _rows = new List<LoadUnitsRowView>();
        private bool _filling;
        private bool _armed;

        // A cell edit can end the review or reload it at once (test mode runs the write inside the handler): the list is filled again
        // only when the grid's own handler has returned.
        private int _changing;
        private bool _pendingFill;

        // Multi-row edit: the rows (keys), the edited row and column that the next Fill selects again (the write runs later, in
        // HVACREVIEWDO, and Enter may have moved the current row meanwhile).
        private List<string> _batchKeys;
        private string _batchCurrent;
        private int _batchColumn = -1;

        internal LoadUnitsPalette(ILoadUnitsPaletteActions actions)
        {
            _actions = actions;
            _note = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 34, Padding = new Padding(4, 4, 4, 2), ForeColor = Color.Firebrick, Text = "" };
            _summary = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 22, Padding = new Padding(4, 2, 4, 2), Text = "" };
            FlowLayoutPanel safetyRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
            safetyRow.Controls.Add(new Label { AutoSize = true, Text = "Safety factor", Margin = new Padding(3, 7, 3, 3) });
            _safety = new TextBox { Width = 50 };
            _safetySet = new Button { Text = "Set", AutoSize = true };
            safetyRow.Controls.Add(_safety);
            safetyRow.Controls.Add(_safetySet);

            // MultiSelect: an edit of one cell of a selected row goes to that column of every selected row (one undo group).
            MultiEditGrid grid = new MultiEditGrid
            {
                Dock = DockStyle.Fill,
                ReadOnly = false,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                MultiSelect = true,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2,
                BackgroundColor = SystemColors.Window
            };
            grid.BeforeMouseDown = KeepSelectionClick;
            _grid = grid;
            _type = new DataGridViewComboBoxColumn { Name = "type", HeaderText = "Type", FlatStyle = FlatStyle.Flat };
            _model = new DataGridViewComboBoxColumn { Name = "model", HeaderText = "Model", FlatStyle = FlatStyle.Flat };
            _grid.Columns.Add("key", "key");
            _grid.Columns.Add("room", "Room");
            _grid.Columns.Add(_type);
            _grid.Columns.Add("area", "m2");
            _grid.Columns.Add("w", "W/m2");
            _grid.Columns.Add("kw", "kW");
            _grid.Columns.Add(_model);
            _grid.Columns.Add("count", "n");
            _grid.Columns.Add("units", "Units");
            // B3 (docs/UNIT_BACKGAP_PLAN.md 3.3): model kW x number of units, read-only
            _grid.Columns.Add("unitkw", "Tong kW");
            _family =new DataGridViewComboBoxColumn { Name = "family", HeaderText = "Family", FlatStyle = FlatStyle.Flat };
            _grid.Columns.Add(_family);
            // S4a: a drop-down per row (Auto + the variants the template library has for the row's family and model), no free typing.
            _variant = new DataGridViewComboBoxColumn { Name = "variant", HeaderText = "Var.", FlatStyle = FlatStyle.Flat };
            _grid.Columns.Add(_variant);
            _grid.Columns.Add("flex", "Flex mm");
            _grid.Columns.Add("reach", "Reach mm");
            _grid.Columns.Add("wall", "Wall");
            _grid.Columns.Add("gapalong", "Gap L");
            _grid.Columns.Add("gapacross", "Gap W");
            // B2 (docs/UNIT_BACKGAP_PLAN.md): the gap at the rear-to-rear pairs of rows (face / back facing)
            _grid.Columns.Add("gapback", "Gap B");
            _grid.Columns.Add("rows", "Rows");
            // F2: the row facing, a fixed drop-down (empty: not set for this room)
            _facing = new DataGridViewComboBoxColumn { Name = "facing", HeaderText = "Huong", FlatStyle = FlatStyle.Flat };
            _facing.Items.AddRange(FacingNone, FacingLabel(HvacAiCadAddin.Units.UnitSpacing.FacingSame),
                FacingLabel(HvacAiCadAddin.Units.UnitSpacing.FacingFace), FacingLabel(HvacAiCadAddin.Units.UnitSpacing.FacingBack));
            _grid.Columns.Add(_facing);
            _grid.Columns.Add("flags", "Warnings");
            _grid.Columns[KeyColumn].Visible = false;
            float[] weights = { 1, 34, 30, 14, 14, 14, 22, 9, 22, 14, 22, 9, 12, 13, 10, 10, 10, 10, 8, 12, 50 };
            for (int i = 0; i < weights.Length; i++)
                _grid.Columns[i].FillWeight = weights[i];
            foreach (int index in new[] { KeyColumn, RoomColumn, AreaColumn, KwColumn, UnitsColumn, UnitKwColumn, FlagsColumn })
                _grid.Columns[index].ReadOnly = true;
            // B3 (3.2): the columns the user hid last time (by name; unknown names ignored, an unreadable file shows every column)
            ApplyHiddenColumns(LoadUnitsColumnSettings.Load());

            _zoom = new Button { Text = "Zoom", AutoSize = true };
            _autoModel = new Button { Text = "Auto model", AutoSize = true };
            _skip = new Button { Text = "Skip / include room", AutoSize = true };
            _reset = new Button { Text = "Reset units", AutoSize = true };
            _reconnect = new Button { Text = "Reconnect flex ducts", AutoSize = true };
            _refresh = new Button { Text = "Refresh", AutoSize = true };
            _commit = new Button { Text = "Commit", AutoSize = true };
            _cancel = new Button { Text = "Cancel", AutoSize = true };
            _moved = new Label { AutoSize = false, Dock = DockStyle.Bottom, Height = 20, Text = "" };
            _status = new Label { AutoSize = false, Dock = DockStyle.Bottom, Height = 36, Text = "" };
            FlowLayoutPanel edits = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
            edits.Controls.Add(_zoom);
            edits.Controls.Add(_autoModel);
            edits.Controls.Add(_skip);
            edits.Controls.Add(_reset);
            edits.Controls.Add(_reconnect);
            edits.Controls.Add(_refresh);
            FlowLayoutPanel ends = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
            ends.Controls.Add(new Label { AutoSize = true, Text = "Edit Type, W/m2, Model, n, Family, Var., Flex, Reach, Wall, Gap L (along), Gap W (across), Gap B (back to back), Rows and Huong (row facing) in the list (bold: set for this room; empty: the room type's / project's value); move or rotate units in the drawing. Right-click a column header to hide / show columns.", Margin = new Padding(3, 8, 12, 3), MaximumSize = new Size(280, 0) });
            ends.Controls.Add(_commit);
            ends.Controls.Add(_cancel);
            Controls.Add(_grid);
            Controls.Add(safetyRow);
            Controls.Add(_summary);
            Controls.Add(_note);
            Controls.Add(edits);
            Controls.Add(_moved);
            Controls.Add(ends);
            Controls.Add(_status);

            _grid.CellMouseEnter += (sender, args) =>
            {
                if (args.RowIndex >= 0)
                    _actions.Hover(KeyOf(args.RowIndex));
            };
            _grid.MouseLeave += (sender, args) => _actions.Hover(null);
            _grid.MouseDown += (sender, args) => _armed = true;
            _grid.KeyDown += (sender, args) => _armed = true;
            _grid.VisibleChanged += (sender, args) => ClearUnarmedSelection();
            _grid.HandleCreated += (sender, args) => ClearUnarmedSelection();
            _grid.SelectionChanged += (sender, args) =>
            {
                if (!_filling && _armed)
                    _actions.Select(SelectedKey());
            };
            _grid.CellDoubleClick += (sender, args) =>
            {
                if (args.RowIndex >= 0 && args.ColumnIndex != TypeColumn && args.ColumnIndex != ModelColumn && args.ColumnIndex != FamilyColumn
                    && args.ColumnIndex != VariantColumn && args.ColumnIndex != FacingColumn)
                    _actions.Zoom(KeyOf(args.RowIndex));
            };
            _grid.CellClick += (sender, args) => BeginComboEdit(args.RowIndex, args.ColumnIndex);
            _grid.CurrentCellDirtyStateChanged += (sender, args) =>
            {
                // A pick in a drop-down list counts at once (not when the cell is left).
                if (_grid.IsCurrentCellDirty && _grid.CurrentCell != null
                    && (_grid.CurrentCell.ColumnIndex == TypeColumn || _grid.CurrentCell.ColumnIndex == ModelColumn
                        || _grid.CurrentCell.ColumnIndex == FamilyColumn || _grid.CurrentCell.ColumnIndex == VariantColumn
                        || _grid.CurrentCell.ColumnIndex == FacingColumn))
                    _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _grid.CellValueChanged += (sender, args) => OnCellChanged(args.RowIndex, args.ColumnIndex);
            _grid.DataError += (sender, args) => args.ThrowException = false;
            // B3 (3.2): right-click on a column header lists the columns that can be hidden; a ticked item stays open for the next one
            _columnMenu = new ContextMenuStrip();
            _columnMenu.Closing += (sender, args) =>
            {
                if (args.CloseReason == ToolStripDropDownCloseReason.ItemClicked)
                    args.Cancel = true;
            };
            _grid.ColumnHeaderMouseClick += (sender, args) =>
            {
                if (args.Button == MouseButtons.Right)
                    ShowColumnMenu();
            };
            _safetySet.Click += (sender, args) => ApplySafety();
            _safety.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Enter)
                    ApplySafety();
            };
            _zoom.Click += (sender, args) => WithSelected(_actions.Zoom);
            _autoModel.Click += (sender, args) => WithSelected(_actions.AutoModel);
            _skip.Click += (sender, args) => WithSelected(_actions.Skip);
            _reset.Click += (sender, args) => WithSelected(_actions.ResetUnits);
            _reconnect.Click += (sender, args) => WithSelected(_actions.ReconnectFlex);
            _refresh.Click += (sender, args) => _actions.Refresh();
            _commit.Click += (sender, args) => _actions.Commit();
            _cancel.Click += (sender, args) => _actions.Cancel();
        }

        /// <summary>The table's type keys (the Type list) and the family's models: Daikin index and label ("7.1 kW").</summary>
        internal void SetChoices(IList<string> types)
        {
            _type.Items.Clear();
            foreach (string type in types)
                _type.Items.Add(type);
            _type.Items.Add(Auto);
            _model.Items.Clear();
            _model.Items.Add(Auto);
        }

        /// <summary>The unit families of the Family list (every family of the catalog); "(default)" is the project default.</summary>
        internal void SetFamilies(IList<string> families)
        {
            _family.Items.Clear();
            _family.Items.Add(DefaultFamily);
            foreach (string family in families)
                _family.Items.Add(family);
        }

        /// <summary>B3 (3.2): one checked item per column that can be hidden (header text; ticked = visible), then "Hien tat ca".</summary>
        private void ShowColumnMenu()
        {
            _columnMenu.Items.Clear();
            foreach (DataGridViewColumn column in _grid.Columns)
            {
                if (!LoadUnitsColumnSettings.IsHideable(column.Name))
                    continue;
                ToolStripMenuItem item = new ToolStripMenuItem(column.HeaderText) { Checked = column.Visible, CheckOnClick = true, Tag = column.Name };
                item.CheckedChanged += (sender, args) =>
                {
                    ToolStripMenuItem changed = (ToolStripMenuItem)sender;
                    SetColumnVisible((string)changed.Tag, changed.Checked);
                    SaveHiddenColumns();
                };
                _columnMenu.Items.Add(item);
            }

            _columnMenu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem all = new ToolStripMenuItem("Hien tat ca");
            all.Click += (sender, args) =>
            {
                ApplyHiddenColumns(new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                SaveHiddenColumns();
                _columnMenu.Close();
            };
            _columnMenu.Items.Add(all);
            _columnMenu.Show(Cursor.Position);
        }

        /// <summary>B3: shows every column that can be hidden except the named ones (key stays hidden, Room and Warnings visible).</summary>
        private void ApplyHiddenColumns(ICollection<string> hidden)
        {
            foreach (DataGridViewColumn column in _grid.Columns)
            {
                if (LoadUnitsColumnSettings.IsHideable(column.Name))
                    SetColumnVisible(column.Name, !hidden.Contains(column.Name));
            }
        }

        private void SetColumnVisible(string name, bool visible)
        {
            DataGridViewColumn column = _grid.Columns[name];
            if (column == null || column.Visible == visible || !LoadUnitsColumnSettings.IsHideable(name))
                return;
            bool filling = _filling;
            _filling = true;   // moving the current cell off a column being hidden is not a user selection
            try
            {
                if (!visible && _grid.CurrentCell != null && _grid.CurrentCell.ColumnIndex == column.Index)
                {
                    List<int> selected = new List<int>();
                    foreach (DataGridViewRow row in _grid.SelectedRows)
                        selected.Add(row.Index);
                    _grid.EndEdit();
                    _grid.CurrentCell = null;
                    foreach (int index in selected)
                        _grid.Rows[index].Selected = true;
                }

                column.Visible = visible;
            }
            catch (InvalidOperationException)
            {
                // the current cell could not be left (an edit that does not commit): the column stays as it is
            }
            finally
            {
                _filling = filling;
            }
        }

        private void SaveHiddenColumns()
        {
            LoadUnitsColumnSettings.Save(HiddenColumnNames());
        }

        /// <summary>B3: the names of the hidden columns that can be hidden, in grid order (also a test hook).</summary>
        internal IList<string> HiddenColumnNames()
        {
            List<string> hidden = new List<string>();
            foreach (DataGridViewColumn column in _grid.Columns)
            {
                if (!column.Visible && LoadUnitsColumnSettings.IsHideable(column.Name))
                    hidden.Add(column.Name);
            }

            return hidden;
        }

        private void BeginComboEdit(int row, int column)
        {
            if (row < 0 || (column != TypeColumn && column != ModelColumn && column != FamilyColumn && column != VariantColumn && column != FacingColumn)
                || _grid.Rows[row].Cells[column].ReadOnly)
                return;
            // a Shift / Ctrl click only selects rows (multi-row edit); already editing this cell (a multi-row click started it): setting
            // the current cell again would collapse the selection
            if ((Control.ModifierKeys & (Keys.Shift | Keys.Control)) != 0)
                return;
            if (_grid.IsCurrentCellInEditMode && _grid.CurrentCell != null && _grid.CurrentCell.RowIndex == row && _grid.CurrentCell.ColumnIndex == column)
                return;
            _armed = true;
            _grid.CurrentCell = _grid.Rows[row].Cells[column];
            if (_grid.BeginEdit(true))
            {
                ComboBox box = _grid.EditingControl as ComboBox;
                if (box != null)
                    box.DroppedDown = true;
            }
        }

        /// <summary>
        /// Excel-like multi-row edit by mouse: a plain left click on an editable cell of a row that is already selected, while two or more
        /// rows are selected, keeps the selection, makes that cell current and starts editing (a drop-down opens at once). True: the click
        /// is handled here and the grid's own mouse-down (which would select only the clicked row) is skipped; false: the grid handles it.
        /// </summary>
        private bool KeepSelectionClick(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || (Control.ModifierKeys & (Keys.Shift | Keys.Control)) != 0 || _grid.SelectedRows.Count < 2)
                return false;
            DataGridView.HitTestInfo hit = _grid.HitTest(e.X, e.Y);
            if (hit.Type != DataGridViewHitTestType.Cell || hit.RowIndex < 0 || hit.ColumnIndex < 0 || !_grid.Rows[hit.RowIndex].Selected
                || _grid.Rows[hit.RowIndex].Cells[hit.ColumnIndex].ReadOnly)
                return false;
            _armed = true;
            try
            {
                // an edit open in another cell is committed first (it may be a multi-row edit itself)
                if (_grid.IsCurrentCellInEditMode && !_grid.EndEdit())
                    return false;
                if (hit.RowIndex >= _grid.Rows.Count || !_grid.Rows[hit.RowIndex].Selected || _grid.SelectedRows.Count < 2)
                    return false;
                List<int> keep = new List<int>();
                foreach (DataGridViewRow selected in _grid.SelectedRows)
                    keep.Add(selected.Index);
                _grid.Focus();
                _filling = true;   // no Select per intermediate selection change
                try
                {
                    // the current cell in FullRowSelect selects only its row: the selection is set again after it
                    _grid.CurrentCell = _grid.Rows[hit.RowIndex].Cells[hit.ColumnIndex];
                    foreach (int index in keep)
                        _grid.Rows[index].Selected = true;
                }
                finally
                {
                    _filling = false;
                }

                _actions.Select(SelectedKey());
                if (_grid.BeginEdit(true))
                {
                    ComboBox box = _grid.EditingControl as ComboBox;
                    if (box != null)
                        box.DroppedDown = true;
                }

                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private void OnCellChanged(int rowIndex, int column)
        {
            if (_filling || rowIndex < 0)
                return;
            _changing++;
            try
            {
                CellChanged(rowIndex, column);
            }
            finally
            {
                _changing--;
                if (_changing == 0 && _pendingFill)
                {
                    _pendingFill = false;
                    Fill();
                }
            }
        }

        private void CellChanged(int rowIndex, int column)
        {
            string key = KeyOf(rowIndex);
            LoadUnitsRowView row = ViewOf(key);
            if (key == null || row == null)
                return;
            string text = (Convert.ToString(_grid.Rows[rowIndex].Cells[column].Value, CultureInfo.InvariantCulture) ?? "").Trim();
            List<int> others = new List<int>();
            if (_grid.Rows[rowIndex].Selected)
            {
                foreach (DataGridViewRow selected in _grid.SelectedRows)
                {
                    if (selected.Index != rowIndex)
                        others.Add(selected.Index);
                }
            }

            if (others.Count == 0)
            {
                ApplyCell(key, row, column, text);
                return;
            }

            // Multi-row edit: the edited row's text is parsed as for one row, then the same value goes to the column of the other selected
            // rows as their own operations, all in one write (one undo group). A row whose cell is read-only, or whose list lacks the value, is skipped.
            others.Sort();
            List<string> keys = SelectedKeys();
            bool valid = true;
            int skipped = 0;
            int planned;
            int refused;
            string reason;
            bool queued = _actions.Batch(() =>
            {
                valid = ApplyCell(key, row, column, text);
                if (!valid)
                    return;
                foreach (int index in others)
                {
                    string otherKey = KeyOf(index);
                    LoadUnitsRowView other = ViewOf(otherKey);
                    if (otherKey == null || other == null || !Accepts(index, column, text))
                    {
                        skipped++;
                        continue;
                    }

                    ApplyCell(otherKey, other, column, text);
                }
            }, out planned, out refused, out reason);
            if (!valid)
                return;
            _batchKeys = keys;
            _batchCurrent = key;
            _batchColumn = column;
            if (planned > 0 && !queued)
                return;   // the window already said why (a command is active)
            SetStatus(string.Format(CultureInfo.InvariantCulture, "Edited {0} rows, skipped {1}{2}.", planned, skipped + refused,
                reason == null ? "" : " (" + reason + ")"));
            if (planned == 0)
                _pendingFill = true;
        }

        /// <summary>Multi-row edit: whether the value can go to this row's cell (not read-only; a per-row list such as Model or Var. has the value).</summary>
        private bool Accepts(int rowIndex, int column, string text)
        {
            DataGridViewCell cell = _grid.Rows[rowIndex].Cells[column];
            if (cell.ReadOnly)
                return false;
            if (column == ModelColumn || column == VariantColumn)
            {
                DataGridViewComboBoxCell combo = cell as DataGridViewComboBoxCell;
                return combo != null && combo.Items.Contains(text);
            }

            return true;
        }

        /// <summary>The operation of one row's cell from the typed or picked text; false (and the reason in the status line) when the text is not valid.</summary>
        private bool ApplyCell(string key, LoadUnitsRowView row, int column, string text)
        {
            switch (column)
            {
                case TypeColumn:
                    _actions.SetType(key, text);
                    break;
                case WColumn:
                {
                    double value;
                    if (text.Length == 0 || string.Equals(text, Auto, StringComparison.OrdinalIgnoreCase))
                        _actions.SetWm2(key, null);
                    else if (TryNumber(text, out value))
                        _actions.SetWm2(key, value);
                    else
                        return Invalid("W/m2: type a number (empty: the table's value).");
                    break;
                }
                case ModelColumn:
                    _actions.SetModel(key, IndexOfLabel(row, text), row.PinCount);
                    break;
                case FamilyColumn:
                    _actions.SetFamily(key, text == DefaultFamily ? null : text);
                    break;
                case VariantColumn:
                    _actions.SetVariant(key, text.Length == 0 || string.Equals(text, Auto, StringComparison.OrdinalIgnoreCase) ? null : text);
                    break;
                case FlexColumn:
                {
                    double value;
                    if (text.Length == 0 || string.Equals(text, Auto, StringComparison.OrdinalIgnoreCase))
                        _actions.SetFlex(key, 0);
                    else if (TryNumber(text, out value) && value >= 0)
                        _actions.SetFlex(key, value);
                    else
                        return Invalid("Flex mm: type a length in mm (300 to 3000; empty: the room type's profile).");
                    break;
                }
                case ReachColumn:
                {
                    double value;
                    if (text.Length == 0 || string.Equals(text, Auto, StringComparison.OrdinalIgnoreCase))
                        _actions.SetReach(key, 0);
                    else if (TryNumber(text, out value) && value >= 0)
                        _actions.SetReach(key, value);
                    else
                        return Invalid("Reach mm: type the unit to supply diffuser distance in mm (300 to 30000; empty: the room type's profile, else the sample's).");
                    break;
                }
                case WallColumn:
                case GapAlongColumn:
                case GapAcrossColumn:
                case GapBackColumn:
                {
                    double value;
                    bool clear = text.Length == 0 || string.Equals(text, Auto, StringComparison.OrdinalIgnoreCase);
                    if (!clear && !(TryNumber(text, out value) && value >= 0))
                        return Invalid("Wall / Gap L / Gap W / Gap B: type a distance in mm (empty: the room type's / project's value).");
                    else
                    {
                        double? mm = clear ? (double?)null : (TryNumber(text, out value) ? value : (double?)null);
                        if (column == WallColumn)
                            _actions.SetWall(key, mm);
                        else if (column == GapAlongColumn)
                            _actions.SetGapAlong(key, mm);
                        else if (column == GapBackColumn)
                            _actions.SetGapBack(key, mm);
                        else
                            _actions.SetGapAcross(key, mm);
                    }

                    break;
                }
                case RowsColumn:
                {
                    double value;
                    if (text.Length == 0 || string.Equals(text, Auto, StringComparison.OrdinalIgnoreCase))
                        _actions.SetRows(key, null);
                    else if (TryNumber(text, out value) && value >= 0 && Math.Abs(value - Math.Round(value)) < 1e-9)
                        _actions.SetRows(key, (int)Math.Round(value));
                    else
                        return Invalid("Rows: type a whole number (0 = automatic; empty: the room type's / project's value).");
                    break;
                }
                case FacingColumn:
                {
                    // F2: Same / Face / Back; empty clears (the room type's / project's facing)
                    string facing = HvacAiCadAddin.Units.UnitSpacing.NormalizeFacing(text);
                    if (text.Length == 0)
                        _actions.SetFacing(key, null);
                    else if (facing != null)
                        _actions.SetFacing(key, facing);
                    else
                        return Invalid("Huong: pick Same, Face or Back (empty: the room type's / project's value).");
                    break;
                }
                case CountColumn:
                {
                    double value;
                    if (text.Length == 0 || string.Equals(text, Auto, StringComparison.OrdinalIgnoreCase))
                        _actions.SetModel(key, row.PinIndex, 0);
                    else if (TryNumber(text, out value) && value >= 1 && value <= 50 && Math.Abs(value - Math.Round(value)) < 1e-9)
                        _actions.SetModel(key, row.PinIndex, (int)Math.Round(value));
                    else
                        return Invalid("n: type a whole number from 1 to 50 (empty: chosen by the program).");
                    break;
                }
            }

            return true;
        }

        private bool Invalid(string text)
        {
            SetStatus(text);
            return false;
        }

        // The Model list is per row (the row's own family, else the project default): the pin key of a label is looked up in that row.
        private static int IndexOfLabel(LoadUnitsRowView row, string label)
        {
            foreach (KeyValuePair<int, string> model in row.Models)
            {
                if (model.Value == label)
                    return model.Key;
            }

            return 0;
        }

        private static string LabelOfIndex(LoadUnitsRowView row, int index)
        {
            foreach (KeyValuePair<int, string> model in row.Models)
            {
                if (model.Key == index)
                    return model.Value;
            }

            return Auto;
        }

        /// <summary>The label of a pin key in the family of the row at this grid index ("auto" when that family has no such model).</summary>
        internal string LabelOfIndex(int rowIndex, int index)
        {
            LoadUnitsRowView row = ViewOf(KeyOf(rowIndex));
            return row == null ? Auto : LabelOfIndex(row, index);
        }

        private static bool TryNumber(string text, out double value)
        {
            return double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private void ApplySafety()
        {
            double value;
            if (TryNumber((_safety.Text ?? "").Trim(), out value))
                _actions.SetSafety(value);
            else
                SetStatus("Safety factor: type a number from 0.5 to 3.");
        }

        private void WithSelected(Action<string> action)
        {
            string key = SelectedKey();
            if (key != null)
                action(key);
            else
                SetStatus("Select a row first.");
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

        internal string SummaryText { get { return _summary.Text; } }

        internal string NoteText { get { return _note.Text; } }

        internal bool WriteEnabled { get { return _commit.Enabled; } }

        internal Button AutoModelButton { get { return _autoModel; } }

        internal Button SkipButton { get { return _skip; } }

        internal Button ResetButton { get { return _reset; } }

        internal Button ReconnectButton { get { return _reconnect; } }

        internal Button RefreshButton { get { return _refresh; } }

        internal Button CommitButton { get { return _commit; } }

        internal Button CancelButton { get { return _cancel; } }

        internal void SetStatus(string text)
        {
            _status.Text = text ?? "";
        }

        internal void SetSummary(string summary, string note, string moved, double safety)
        {
            _summary.Text = summary ?? "";
            _note.Text = note ?? "";
            _moved.Text = moved ?? "";
            if (!_safety.Focused)
                _safety.Text = safety.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>The buttons and cells that write to the drawing wait while a command runs (they start a command themselves).</summary>
        internal void SetWriteEnabled(bool enabled)
        {
            _autoModel.Enabled = enabled;
            _skip.Enabled = enabled;
            _reset.Enabled = enabled;
            _reconnect.Enabled = enabled;
            _commit.Enabled = enabled;
            _cancel.Enabled = enabled;
            _safetySet.Enabled = enabled;
        }

        /// <summary>The selected row's key; with several rows selected, the current row's (the one being edited or clicked).</summary>
        internal string SelectedKey()
        {
            if (_grid.SelectedRows.Count == 0)
                return null;
            if (_grid.SelectedRows.Count > 1 && _grid.CurrentRow != null && _grid.CurrentRow.Selected)
                return KeyOf(_grid.CurrentRow.Index);
            return KeyOf(_grid.SelectedRows[0].Index);
        }

        /// <summary>The keys of every selected row.</summary>
        private List<string> SelectedKeys()
        {
            List<string> keys = new List<string>();
            foreach (DataGridViewRow selected in _grid.SelectedRows)
            {
                string key = KeyOf(selected.Index);
                if (key != null)
                    keys.Add(key);
            }

            return keys;
        }

        /// <summary>How many rows are selected (tests).</summary>
        internal int SelectedCount { get { return _grid.SelectedRows.Count; } }

        /// <summary>The status line (tests).</summary>
        internal string StatusText { get { return _status.Text; } }

        private string KeyOf(int rowIndex)
        {
            return rowIndex >= 0 && rowIndex < _grid.Rows.Count ? Convert.ToString(_grid.Rows[rowIndex].Cells[KeyColumn].Value, CultureInfo.InvariantCulture) : null;
        }

        private LoadUnitsRowView ViewOf(string key)
        {
            foreach (LoadUnitsRowView row in _rows)
            {
                if (row.Key == key)
                    return row;
            }

            return null;
        }

        /// <summary>The row index of a room id (or outline handle), -1 when it is not listed.</summary>
        internal int IndexOf(string idOrKey)
        {
            for (int i = 0; i < _grid.Rows.Count; i++)
            {
                if (KeyOf(i) == idOrKey)
                    return i;
            }

            for (int i = 0; i < _grid.Rows.Count; i++)
            {
                LoadUnitsRowView row = ViewOf(KeyOf(i));
                if (row != null && row.Id == idOrKey)
                    return i;
            }

            return -1;
        }

        /// <summary>The text of one cell of a row (tests), or null.</summary>
        internal string CellText(string idOrKey, int column)
        {
            int index = IndexOf(idOrKey);
            return index < 0 ? null : Convert.ToString(_grid.Rows[index].Cells[column].Value, CultureInfo.InvariantCulture);
        }

        internal void SetRows(IList<LoadUnitsRowView> rows)
        {
            _rows = new List<LoadUnitsRowView>(rows);
            if (_changing > 0)
            {
                _pendingFill = true;
                return;
            }

            Fill();
        }

        private void Fill()
        {
            // after a multi-row edit: its rows, edited row and column; else the selection as it is
            List<string> keepKeys = _batchKeys ?? SelectedKeys();
            string keep = _batchKeys != null ? _batchCurrent : SelectedKey();
            int keepColumn = _batchKeys != null ? _batchColumn : (_grid.CurrentCell != null ? _grid.CurrentCell.ColumnIndex : -1);
            _batchKeys = null;
            _batchCurrent = null;
            _batchColumn = -1;
            int firstRow = _grid.FirstDisplayedScrollingRowIndex;
            int hOffset = _grid.HorizontalScrollingOffset;
            _filling = true;
            try
            {
                _grid.Rows.Clear();
                foreach (LoadUnitsRowView row in _rows)
                {
                    string type = _type.Items.Contains(row.Type) ? row.Type : (_type.Items.Count > 0 ? Convert.ToString(_type.Items[0], CultureInfo.InvariantCulture) : "");
                    int index = _grid.Rows.Add(
                        row.Key,
                        string.IsNullOrEmpty(row.Name) ? row.Id : row.Id + " " + row.Name,
                        type,
                        row.AreaM2.ToString("0.0", CultureInfo.InvariantCulture),
                        row.Cooled ? row.WPerM2.ToString("0.##", CultureInfo.InvariantCulture) : "-",
                        row.LoadKw.ToString("0.00", CultureInfo.InvariantCulture),
                        Auto,
                        row.PinCount > 0 ? row.PinCount.ToString(CultureInfo.InvariantCulture) : "",
                        row.UnitsText,
                        // B3: Tong kW, empty without a choice (skipped and not cooled rooms included)
                        row.UnitKwTotal.HasValue && row.Cooled && !row.Skipped ? row.UnitKwTotal.Value.ToString("0.0", CultureInfo.InvariantCulture) : "",
                        string.IsNullOrEmpty(row.Family) || !_family.Items.Contains(row.Family) ? DefaultFamily : row.Family,
                        Auto,
                        row.FlexMm > 0 ? row.FlexMm.ToString("0.##", CultureInfo.InvariantCulture)
                            : row.ProfileFlexMm > 0 ? row.ProfileFlexMm.ToString("0.##", CultureInfo.InvariantCulture) : "",
                        row.ReachMm > 0 ? row.ReachMm.ToString("0.##", CultureInfo.InvariantCulture)
                            : row.ProfileReachMm > 0 ? row.ProfileReachMm.ToString("0.##", CultureInfo.InvariantCulture) : "",
                        HvacAiCadAddin.Units.UnitSpacing.CellText(row.WallMm, row.EffWallMm, false),
                        HvacAiCadAddin.Units.UnitSpacing.CellText(row.GapAlongMm, row.EffGapAlongMm, true),
                        HvacAiCadAddin.Units.UnitSpacing.CellText(row.GapAcrossMm, row.EffGapAcrossMm, true),
                        // B2: Gap B empty when no level sets it (the gap across then applies at rear pairs)
                        HvacAiCadAddin.Units.UnitSpacing.CellText(row.GapBackMm, row.EffGapBackMm > 0 ? row.EffGapBackMm : -1, false),
                        HvacAiCadAddin.Units.UnitSpacing.CellText(row.Rows, row.EffRows, true),
                        row.RowFacing == null ? FacingNone : FacingLabel(row.RowFacing),
                        row.Flags);
                    DataGridViewRow gridRow = _grid.Rows[index];
                    // This row's Model list: "auto" and the models of its family; a pin the family lacks shows "auto".
                    DataGridViewComboBoxCell modelCell = (DataGridViewComboBoxCell)gridRow.Cells[ModelColumn];
                    modelCell.Items.Clear();
                    modelCell.Items.Add(Auto);
                    foreach (KeyValuePair<int, string> model in row.Models)
                        modelCell.Items.Add(model.Value);
                    modelCell.Value = row.PinIndex > 0 ? LabelOfIndex(row, row.PinIndex) : Auto;
                    // This row's Var. list: "Auto" and the variants of its family and model; shows the row's variant, else the profile's.
                    // Without a list (library unavailable) the current value is kept so it still shows; a non-assembly row shows nothing.
                    DataGridViewComboBoxCell variantCell = (DataGridViewComboBoxCell)gridRow.Cells[VariantColumn];
                    variantCell.Items.Clear();
                    string shownVariant = row.Variant ?? row.ProfileVariant ?? "";
                    if (!row.HasAssembly)
                    {
                        variantCell.Items.Add("");
                        shownVariant = "";
                    }
                    else
                    {
                        variantCell.Items.Add(Auto);
                        if (row.Variants != null)
                        {
                            foreach (string variant in row.Variants)
                                variantCell.Items.Add(variant);
                        }
                        else if (shownVariant.Length > 0)
                            variantCell.Items.Add(shownVariant);
                        if (shownVariant.Length == 0 || !variantCell.Items.Contains(shownVariant))
                            shownVariant = Auto;
                    }

                    variantCell.Value = shownVariant;
                    bool unitsEditable = row.Cooled && !row.Skipped && row.LoadKw > 0;
                    gridRow.Cells[WColumn].ReadOnly = !row.Cooled || row.Skipped;
                    gridRow.Cells[ModelColumn].ReadOnly = !unitsEditable;
                    gridRow.Cells[CountColumn].ReadOnly = !unitsEditable;
                    gridRow.Cells[TypeColumn].ReadOnly = row.Skipped;
                    gridRow.Cells[FamilyColumn].ReadOnly = row.Skipped;
                    gridRow.Cells[VariantColumn].ReadOnly = !row.HasAssembly || !unitsEditable;
                    gridRow.Cells[FlexColumn].ReadOnly = !row.HasAssembly || !unitsEditable;
                    gridRow.Cells[ReachColumn].ReadOnly = !row.HasAssembly || !unitsEditable;
                    if (row.Variant != null)
                        gridRow.Cells[VariantColumn].Style.Font = new Font(_grid.Font, FontStyle.Bold);
                    if (row.FlexMm > 0)
                        gridRow.Cells[FlexColumn].Style.Font = new Font(_grid.Font, FontStyle.Bold);
                    if (row.ReachMm > 0)
                        gridRow.Cells[ReachColumn].Style.Font = new Font(_grid.Font, FontStyle.Bold);
                    gridRow.Cells[WallColumn].ReadOnly = !unitsEditable;
                    gridRow.Cells[GapAlongColumn].ReadOnly = !unitsEditable;
                    gridRow.Cells[GapAcrossColumn].ReadOnly = !unitsEditable;
                    gridRow.Cells[GapBackColumn].ReadOnly = !unitsEditable;
                    gridRow.Cells[RowsColumn].ReadOnly = !unitsEditable;
                    gridRow.Cells[FacingColumn].ReadOnly = !unitsEditable;
                    if (row.WallMm.HasValue)
                        gridRow.Cells[WallColumn].Style.Font = new Font(_grid.Font, FontStyle.Bold);
                    if (row.GapAlongMm.HasValue)
                        gridRow.Cells[GapAlongColumn].Style.Font = new Font(_grid.Font, FontStyle.Bold);
                    if (row.GapAcrossMm.HasValue)
                        gridRow.Cells[GapAcrossColumn].Style.Font = new Font(_grid.Font, FontStyle.Bold);
                    if (row.GapBackMm.HasValue)
                        gridRow.Cells[GapBackColumn].Style.Font = new Font(_grid.Font, FontStyle.Bold);
                    if (row.Rows.HasValue)
                        gridRow.Cells[RowsColumn].Style.Font = new Font(_grid.Font, FontStyle.Bold);
                    if (row.RowFacing != null)
                        gridRow.Cells[FacingColumn].Style.Font = new Font(_grid.Font, FontStyle.Bold);
                    if (row.WByUser)
                        gridRow.Cells[WColumn].Style.Font = new Font(_grid.Font, FontStyle.Bold);
                    if (row.Skipped)
                        gridRow.DefaultCellStyle.ForeColor = SystemColors.GrayText;
                    else if (!string.IsNullOrEmpty(row.Flags))
                        gridRow.DefaultCellStyle.BackColor = Color.LemonChiffon;
                }

                _grid.ClearSelection();
                int keptIndex = keep == null ? -1 : IndexOf(keep);
                if (keepKeys.Count > 1)
                {
                    // several rows: the kept row's cell is made current first (in FullRowSelect that selects only its row), then every row again
                    if (keptIndex >= 0)
                    {
                        int column = keepColumn > KeyColumn && keepColumn < _grid.Columns.Count && _grid.Columns[keepColumn].Visible ? keepColumn : RoomColumn;
                        try
                        {
                            _grid.CurrentCell = _grid.Rows[keptIndex].Cells[column];
                        }
                        catch (InvalidOperationException)
                        {
                        }
                    }

                    _grid.ClearSelection();
                    foreach (string key in keepKeys)
                    {
                        int index = IndexOf(key);
                        if (index >= 0)
                            _grid.Rows[index].Selected = true;
                    }
                }
                else if (keptIndex >= 0)
                    _grid.Rows[keptIndex].Selected = true;

                GridScroll.Restore(_grid, firstRow, hOffset, keptIndex);
            }
            finally
            {
                _filling = false;
            }
        }

        // Test hooks (the scripted tests in a CAD with a window, the runtime checks): they raise the same events as the user's mouse
        // and keyboard, so the chain handler -> action -> hidden command runs.
        internal void SimulateHover(int rowIndex)
        {
            _grid.CreateControl();
            MethodInfo info = typeof(DataGridView).GetMethod("OnCellMouseEnter", BindingFlags.Instance | BindingFlags.NonPublic);
            if (info == null)
                throw new InvalidOperationException("DataGridView.OnCellMouseEnter not found");
            info.Invoke(_grid, new object[] { new DataGridViewCellEventArgs(0, rowIndex) });
        }

        internal void SimulateSelect(int rowIndex)
        {
            _armed = true;
            _grid.ClearSelection();
            _grid.Rows[rowIndex].Selected = true;
        }

        /// <summary>Sets a cell as the user's edit does (its value changes, so the CellValueChanged handler runs).</summary>
        internal void SimulateEdit(int rowIndex, int column, string value)
        {
            _armed = true;
            _grid.Rows[rowIndex].Cells[column].Value = value;
        }

        /// <summary>Multi-row edit: selects these rows (as Shift / Ctrl clicks do), then sets one cell of the edited row as the user's edit does.</summary>
        internal void SimulateMultiEdit(IList<int> rowIndexes, int editedRow, int column, string value)
        {
            _armed = true;
            _grid.ClearSelection();
            foreach (int index in rowIndexes)
                _grid.Rows[index].Selected = true;
            _grid.Rows[editedRow].Cells[column].Value = value;
        }

        internal void SimulateSafety(string text)
        {
            _safety.Text = text;
            Press(_safetySet);
        }

        /// <summary>Clicks a button as the user does (its Click handler runs), also when the window is not drawn yet.</summary>
        internal void Press(Button button)
        {
            MethodInfo info = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
            if (info == null)
                throw new InvalidOperationException("Control.OnClick not found");
            info.Invoke(button, new object[] { EventArgs.Empty });
        }
    }

    /// <summary>
    /// B3 (docs/UNIT_BACKGAP_PLAN.md 3.2): the hidden columns of the HVACLOADUNITS grid, remembered by column NAME in
    /// %APPDATA%\HvacAiCadAddin\HVACLOADUNITS.settings as one line "hidden_columns=wall,gapalong". No CAD call; never throws (an
    /// unreadable file shows every column). Test mode reads HVACAI_TEST_SETTINGS only and never writes, so a scripted run never
    /// touches the user's file.
    /// </summary>
    internal static class LoadUnitsColumnSettings
    {
        internal const string FileName = "HVACLOADUNITS.settings";
        internal const string HiddenKey = "hidden_columns";

        private static string SettingsPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HvacAiCadAddin", FileName); }
        }

        /// <summary>Every column but key (always hidden), room and flags (Room and Warnings are always visible) can be hidden.</summary>
        internal static bool IsHideable(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;
            string n = name.Trim();
            return !string.Equals(n, "key", StringComparison.OrdinalIgnoreCase) && !string.Equals(n, "room", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(n, "flags", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The names of the line hidden_columns= (case ignored; names that can never be hidden are dropped).</summary>
        internal static HashSet<string> Parse(string text)
        {
            HashSet<string> hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(text))
                return hidden;
            foreach (string raw in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0 || !string.Equals(line.Substring(0, eq).Trim(), HiddenKey, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (string part in line.Substring(eq + 1).Split(','))
                {
                    if (IsHideable(part))
                        hidden.Add(part.Trim());
                }
            }

            return hidden;
        }

        internal static string Serialize(IEnumerable<string> hidden)
        {
            List<string> names = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (hidden != null)
            {
                foreach (string name in hidden)
                {
                    if (IsHideable(name) && seen.Add(name.Trim()))
                        names.Add(name.Trim());
                }
            }

            return HiddenKey + "=" + string.Join(",", names) + Environment.NewLine;
        }

        internal static HashSet<string> Load()
        {
            try
            {
                if (TestMode.Enabled)
                    return TestMode.LoadSettings(FileName, Parse, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                string path = SettingsPath;
                if (File.Exists(path))
                    return Parse(File.ReadAllText(path));
            }
            catch (Exception)
            {
                // remembering hidden columns is a convenience: an unreadable file shows every column
            }

            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        internal static void Save(IEnumerable<string> hidden)
        {
            if (TestMode.Enabled)
                return;
            try
            {
                string path = SettingsPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, Serialize(hidden));
            }
            catch (Exception)
            {
                // the columns stay as they are on screen; only the next session forgets them
            }
        }
    }

    /// <summary>
    /// The HVACLOADUNITS grid: a mouse-down can be taken over before the grid handles it (a click on an editable cell of a multi-row
    /// selection keeps the selection instead of selecting only the clicked row; see LoadUnitsPalette.KeepSelectionClick).
    /// </summary>
    internal sealed class MultiEditGrid : DataGridView
    {
        /// <summary>True: the click was handled and the grid's own mouse-down is skipped.</summary>
        internal Func<MouseEventArgs, bool> BeforeMouseDown;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (BeforeMouseDown != null && BeforeMouseDown(e))
                return;
            base.OnMouseDown(e);
        }

        // ---- opt-in for the sizing tables (docs/SIZING_TABLE_EDIT_PLAN.md); HVACLOADUNITS sets none of these and keeps its own click

        /// <summary>Opt-in: Enter ends an edit of a multi-row (or multi-cell) selection without moving to the next row, so the selection stays.</summary>
        internal bool KeepSelectionOnEnter;

        /// <summary>True while KeepSelectionClick sets the selection again: the owner skips its SelectionChanged work.</summary>
        internal bool Reselecting { get; private set; }

        /// <summary>Selected rows (FullRowSelect) or selected cells (other modes).</summary>
        internal int SelectionCount
        {
            get { return SelectionMode == DataGridViewSelectionMode.FullRowSelect ? SelectedRows.Count : SelectedCells.Count; }
        }

        // Enter while editing reaches the grid by either path (the editing control's key preview or the dialog key).
        protected override bool ProcessDataGridViewKey(KeyEventArgs e)
        {
            if (EndEditKeepingSelection(e.KeyData))
                return true;
            return base.ProcessDataGridViewKey(e);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (EndEditKeepingSelection(keyData))
                return true;
            return base.ProcessDialogKey(keyData);
        }

        private bool EndEditKeepingSelection(Keys keyData)
        {
            if (!KeepSelectionOnEnter || keyData != Keys.Enter || !IsCurrentCellInEditMode || SelectionCount < 2)
                return false;
            EndEdit();
            return true;
        }

        /// <summary>
        /// The sizing tables' click (set as BeforeMouseDown): a plain left click on an editable cell that is already selected (its row in
        /// FullRowSelect), while two or more rows / cells are selected, keeps the selection, makes that cell current and starts editing.
        /// True: handled here and the grid's own mouse-down (which would select only the clicked cell) is skipped.
        /// </summary>
        internal bool KeepSelectionClick(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || (ModifierKeys & (Keys.Shift | Keys.Control)) != 0 || SelectionCount < 2)
                return false;
            bool rows = SelectionMode == DataGridViewSelectionMode.FullRowSelect;
            HitTestInfo hit = HitTest(e.X, e.Y);
            if (hit.Type != DataGridViewHitTestType.Cell || hit.RowIndex < 0 || hit.ColumnIndex < 0)
                return false;
            DataGridViewCell cell = Rows[hit.RowIndex].Cells[hit.ColumnIndex];
            if (cell.ReadOnly || !(rows ? Rows[hit.RowIndex].Selected : cell.Selected))
                return false;
            try
            {
                // an edit open in another cell is committed first (it may be a multi-row edit itself)
                if (IsCurrentCellInEditMode && !EndEdit())
                    return false;
                if (SelectionCount < 2 || !(rows ? Rows[hit.RowIndex].Selected : cell.Selected))
                    return false;
                List<DataGridViewRow> keepRows = new List<DataGridViewRow>();
                List<DataGridViewCell> keepCells = new List<DataGridViewCell>();
                if (rows)
                {
                    foreach (DataGridViewRow selected in SelectedRows)
                        keepRows.Add(selected);
                }
                else
                {
                    foreach (DataGridViewCell selected in SelectedCells)
                        keepCells.Add(selected);
                }

                Focus();
                Reselecting = true;
                try
                {
                    // the current cell selects only itself (its row in FullRowSelect): the selection is set again after it
                    CurrentCell = cell;
                    foreach (DataGridViewRow row in keepRows)
                        row.Selected = true;
                    foreach (DataGridViewCell other in keepCells)
                        other.Selected = true;
                }
                finally
                {
                    Reselecting = false;
                }

                BeginEdit(true);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// <summary>Keeps the scroll position of a grid that is rebuilt (Rows.Clear + Add), so an edit does not jump to the top.</summary>
    internal static class GridScroll
    {
        internal static void Restore(DataGridView grid, int firstRow, int hOffset, int selectedIndex)
        {
            if (!grid.IsHandleCreated || grid.Rows.Count == 0)
                return;
            try
            {
                if (firstRow >= 0)
                    grid.FirstDisplayedScrollingRowIndex = Math.Min(firstRow, grid.Rows.Count - 1);
                if (selectedIndex >= 0 && selectedIndex < grid.Rows.Count && !grid.Rows[selectedIndex].Displayed)
                    grid.FirstDisplayedScrollingRowIndex = selectedIndex;
            }
            catch (InvalidOperationException)
            {
            }
            catch (ArgumentOutOfRangeException)
            {
            }

            try
            {
                if (hOffset > 0)
                    grid.HorizontalScrollingOffset = hOffset;
            }
            catch (InvalidOperationException)
            {
            }
            catch (ArgumentOutOfRangeException)
            {
            }
        }
    }
}
