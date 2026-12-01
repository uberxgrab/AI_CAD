using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace HvacAiCadAddin.Review
{
    /// <summary>
    /// Where the review window (the palette of docs/SIZING_REVIEW_PLAN.md, phase P0) lives: a PaletteSet docked beside the
    /// drawing (default), or a modeless form as the fallback if the palette turns out unusable on one CAD. The code that
    /// calls CAD stays behind this small interface, so the choice can change without touching the review logic.
    /// Environment HVACAI_REVIEW_HOST: palette (default), form, none (no window: headless tests). accoreconsole has no
    /// Windows.PaletteSet (it lives in AcMgd), so there the host is always none and nothing below is touched.
    /// </summary>
    internal interface IReviewHost
    {
        /// <summary>"palette" or "form".</summary>
        string Kind { get; }

        /// <summary>True while the window is shown (the user's [x] on the title bar makes it false).</summary>
        bool Visible { get; }

        void Show();

        void Hide();

        /// <summary>A line for logs: size, docking, and so on.</summary>
        string Describe();
    }

    internal static class ReviewHost
    {
        internal const string ModeVariable = "HVACAI_REVIEW_HOST";

        // Fixed, so that the CAD remembers the position and docking of each palette between sessions. Kept here, not in PaletteHost,
        // so that naming them never loads the type that holds a CAD window field (accoreconsole has no AcMgd window types).
        internal static readonly Guid RoomsPaletteId = new Guid("3f6a2b0e-8a54-4c6e-9f43-6c5d1f7b9a21");

        /// <summary>The palette of HVACLOADUNITS (phase D1): its own id, so both review windows can be open and keep their places.</summary>
        internal static readonly Guid LoadUnitsPaletteId = new Guid("8c1e5d27-4b9a-4f0e-a6d3-2e7f90b41c58");

        /// <summary>The host kind that applies here: palette, form or none.</summary>
        internal static string Mode()
        {
            string mode = (Environment.GetEnvironmentVariable(ModeVariable) ?? "").Trim().ToLowerInvariant();
            if (mode == "none" || mode == "form" || mode == "palette")
                return mode;
            return IsConsole() ? "none" : "palette";
        }

        internal static bool IsConsole()
        {
            try
            {
                return Process.GetCurrentProcess().ProcessName.StartsWith("accoreconsole", StringComparison.OrdinalIgnoreCase);
            }
            catch (System.Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Wraps the control in the chosen window, or returns null for mode none. The window is not shown yet. <paramref name="paletteId"/>:
        /// another review window's own palette id (HVACLOADUNITS); null is the room review's.
        /// </summary>
        internal static IReviewHost Create(string title, Control content, Guid? paletteId = null)
        {
            string mode = Mode();
            if (mode == "none")
                return null;
            return mode == "form" ? CreateForm(title, content) : CreatePalette(title, content, paletteId ?? RoomsPaletteId);
        }

        // The only places that name the CAD window types (AcMgd): kept apart so that a host without them never loads them.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IReviewHost CreatePalette(string title, Control content, Guid paletteId)
        {
            return new PaletteHost(title, content, paletteId);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IReviewHost CreateForm(string title, Control content)
        {
            return new FormHost(title, content);
        }
    }

    internal sealed class PaletteHost : IReviewHost
    {
        private readonly Autodesk.AutoCAD.Windows.PaletteSet _set;

        internal PaletteHost(string title, Control content, Guid paletteId)
        {
            _set = new Autodesk.AutoCAD.Windows.PaletteSet(title, paletteId);
            _set.Style = Autodesk.AutoCAD.Windows.PaletteSetStyles.ShowPropertiesMenu
                | Autodesk.AutoCAD.Windows.PaletteSetStyles.ShowAutoHideButton
                | Autodesk.AutoCAD.Windows.PaletteSetStyles.ShowCloseButton;
            _set.MinimumSize = new Size(280, 200);
            _set.DockEnabled = Autodesk.AutoCAD.Windows.DockSides.Left | Autodesk.AutoCAD.Windows.DockSides.Right;
            _set.Add("Review", content);
        }

        public string Kind { get { return "palette"; } }

        public bool Visible { get { return _set.Visible; } }

        public void Show()
        {
            _set.Visible = true;
            _set.Dock = Autodesk.AutoCAD.Windows.DockSides.Right;
        }

        public void Hide()
        {
            _set.Visible = false;
        }

        public string Describe()
        {
            return "palette size " + _set.Size.Width + "x" + _set.Size.Height + ", dock " + _set.Dock + ", visible " + _set.Visible;
        }
    }

    internal sealed class FormHost : IReviewHost
    {
        private readonly Form _form;
        private bool _shown;

        internal FormHost(string title, Control content)
        {
            _form = new Form
            {
                Text = title,
                StartPosition = FormStartPosition.Manual,
                Size = new Size(380, 460),
                ShowInTaskbar = false,
                FormBorderStyle = FormBorderStyle.SizableToolWindow
            };
            content.Dock = DockStyle.Fill;
            _form.Controls.Add(content);
            _form.FormClosing += (sender, args) =>
            {
                // The [x] hides the window; the content stays alive for the next Show.
                if (args.CloseReason == CloseReason.UserClosing)
                {
                    args.Cancel = true;
                    _form.Hide();
                }
            };
        }

        public string Kind { get { return "form"; } }

        public bool Visible { get { return _form.Visible; } }

        public void Show()
        {
            if (!_shown)
            {
                _shown = true;
                ShowModelessInCad(_form);
            }
            else
            {
                _form.Show();
            }
        }

        public void Hide()
        {
            _form.Hide();
        }

        public string Describe()
        {
            return "form size " + _form.Width + "x" + _form.Height + ", visible " + _form.Visible;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ShowModelessInCad(Form form)
        {
            Autodesk.AutoCAD.ApplicationServices.Application.ShowModelessDialog(form);
        }
    }
}
