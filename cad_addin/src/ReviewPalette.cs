using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace HvacAiCadAddin.Review
{
    /// <summary>One line of the review list (phase P0: the room list of the palette spike).</summary>
    internal sealed class ReviewRow
    {
        public string Id;
        public string Name;
        public string Kind;
        public double AreaM2;
    }

    /// <summary>What the palette asks of the code behind it. All calls come on the CAD main thread.</summary>
    internal interface IReviewPaletteActions
    {
        /// <summary>The pointer is over a row (id), or left the list (null).</summary>
        void Hover(string id);

        /// <summary>The selected row changed (null: none).</summary>
        void Select(string id);

        void Zoom(string id);

        /// <summary>The "run" button: queue a write and start the hidden command that does it.</summary>
        void Run(string selectedId);
    }

    /// <summary>
    /// The WinForms content of the review window: a grid, and buttons. Plain WinForms controls only (no CAD type), but it is
    /// NOT linked into the accoreconsole test projects, which show no window.
    /// </summary>
    internal sealed class ReviewPalette : UserControl
    {
        private readonly IReviewPaletteActions _actions;
        private readonly DataGridView _grid;
        private readonly Button _zoom;
        private readonly Button _run;
        private readonly Label _status;
        private bool _filling;

        // A grid selects its first row when it is first shown. That is not the user's choice, so selections count only after
        // the first mouse or key press in the grid (or a test hook): opening the window selects nothing in the drawing.
        private bool _armed;

        internal ReviewPalette(IReviewPaletteActions actions)
        {
            _actions = actions;
            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                MultiSelect = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = SystemColors.Window
            };
            _grid.Columns.Add("id", "#");
            _grid.Columns.Add("name", "Name");
            _grid.Columns.Add("kind", "Type");
            _grid.Columns.Add("area", "m2");
            _grid.Columns[0].FillWeight = 20;
            _grid.Columns[3].FillWeight = 25;

            _zoom = new Button { Text = "Zoom", AutoSize = true };
            _run = new Button { Text = "Rename selected (spike)", AutoSize = true };
            _status = new Label { AutoSize = true, Text = "" };
            FlowLayoutPanel buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
            buttons.Controls.Add(_zoom);
            buttons.Controls.Add(_run);
            buttons.Controls.Add(_status);
            Controls.Add(_grid);
            Controls.Add(buttons);

            _grid.CellMouseEnter += (sender, args) =>
            {
                if (args.RowIndex >= 0)
                    _actions.Hover(IdOf(args.RowIndex));
            };
            _grid.MouseLeave += (sender, args) => _actions.Hover(null);
            _grid.MouseDown += (sender, args) => _armed = true;
            _grid.KeyDown += (sender, args) => _armed = true;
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
            _zoom.Click += (sender, args) =>
            {
                string id = SelectedId();
                if (id != null)
                    _actions.Zoom(id);
            };
            _run.Click += (sender, args) => _actions.Run(SelectedId());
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

        internal bool RunEnabled { get { return _run.Enabled; } }

        internal Button RunButton { get { return _run; } }

        internal void SetStatus(string text)
        {
            _status.Text = text ?? "";
        }

        internal void SetRunEnabled(bool enabled)
        {
            _run.Enabled = enabled;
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

        /// <summary>Fills the list again and keeps the selected id when it is still there.</summary>
        internal void SetRows(IList<ReviewRow> rows)
        {
            string keep = SelectedId();
            _filling = true;
            try
            {
                _grid.Rows.Clear();
                foreach (ReviewRow row in rows)
                    _grid.Rows.Add(row.Id, row.Name, row.Kind, row.AreaM2.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
                _grid.ClearSelection();
                if (keep != null)
                    for (int i = 0; i < _grid.Rows.Count; i++)
                        if (IdOf(i) == keep)
                        {
                            _grid.Rows[i].Selected = true;
                            break;
                        }
            }
            finally
            {
                _filling = false;
            }
        }

        // Test hooks (used by ReviewSpikeTest): they raise the SAME events the user's mouse and keyboard raise, so the whole
        // chain handler -> session -> transient runs. A real mouse over the palette (R2) can only be checked by hand.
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
                _grid.CurrentCell = _grid.Rows[rowIndex].Cells[1];
        }

        internal void SimulateDoubleClick(int rowIndex)
        {
            Raise("OnCellDoubleClick", new DataGridViewCellEventArgs(0, rowIndex));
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
