using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Sizing;

namespace HvacAiCadAddin.Commands
{
    /// <summary>Reads and writes the HVACWATERSIZE values in %APPDATA%\HvacAiCadAddin\HVACWATERSIZE.settings.</summary>
    internal static class WaterSizeStore
    {
        private static string SettingsPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "HvacAiCadAddin", "HVACWATERSIZE.settings");
            }
        }

        internal static WaterSizeOptions Load()
        {
            if (TestMode.Enabled)
                return TestMode.LoadSettings("HVACWATERSIZE.settings", WaterSizeOptions.Deserialize, new WaterSizeOptions());

            try
            {
                if (File.Exists(SettingsPath))
                    return WaterSizeOptions.Deserialize(File.ReadAllText(SettingsPath));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return new WaterSizeOptions();
        }

        internal static void Save(WaterSizeOptions options)
        {
            if (TestMode.Enabled)
                return;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllText(SettingsPath, options.Serialize());
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// The settings of HVACWATERSIZE (docs/SIZING_REVIEW_PLAN.md, section 3.B): which pipe type the selected network is
    /// (its layers are EIA_1 CHWS / CHWR / CWS / CWR / HWS / HWR DN&lt;n&gt;), the design numbers and what is written
    /// besides the pipes. The numbers are defaults the engineer checks: delta T 5 K, ASHRAE limits (up to DN50 velocity
    /// 1.2 m/s only; above DN50 400 Pa/m and 3 m/s), smallest size DN20, steel table, diversity 1.0.
    /// </summary>
    internal sealed class WaterSizeSettingsForm : Form
    {
        private static readonly string[] KindNames =
        {
            "CHWS - chilled water supply", "CHWR - chilled water return",
            "CWS - condenser water supply", "CWR - condenser water return",
            "HWS - hot water supply", "HWR - hot water return"
        };

        private readonly ComboBox kindBox = new ComboBox { Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox deltaBox = new TextBox { Width = 70 };
        private readonly TextBox copBox = new TextBox { Width = 70 };
        private readonly TextBox diversityBox = new TextBox { Width = 70 };
        private readonly ComboBox minBox = new ComboBox { Width = 90, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox smallVelocityBox = new TextBox { Width = 70 };
        private readonly TextBox largePaBox = new TextBox { Width = 70 };
        private readonly TextBox largeVelocityBox = new TextBox { Width = 70 };
        private readonly TextBox fillBox = new TextBox { Width = 90 };
        private readonly CheckBox labelBox = new CheckBox { AutoSize = true, Text = "Label each segment \"DN80 / 18.4 m3/h\" on EIA_1 PIPE ANNOTATIONS" };
        private readonly TextBox labelHeightBox = new TextBox { Width = 70 };
        private readonly Label errorLabel = new Label { AutoSize = true, ForeColor = Color.Firebrick };

        internal WaterSizeOptions Options { get; private set; }

        internal WaterSizeSettingsForm(WaterSizeOptions last)
        {
            Text = "HVACWATERSIZE: size the water pipes";
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            TableLayoutPanel table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(10) };
            Label info = new Label
            {
                Text = "Sizes the single-line network you selected from the loads of its terminals and moves it onto the "
                    + "EIA_1 <type> DN<n> layers. Run it once for the supply and once for the return: both get the same sizes. "
                    + "The limits are defaults to check, not a design.",
                AutoSize = true,
                MaximumSize = new Size(560, 0),
                ForeColor = Color.DimGray
            };
            table.Controls.Add(info);
            table.SetColumnSpan(info, 2);
            AddRow(table, "Pipe type of the selected network", kindBox);
            AddRow(table, "Temperature difference (K)", deltaBox);
            AddRow(table, "COP (condenser water only: heat rejected = kW x (1 + 1/COP))", copBox);
            AddRow(table, "Diversity factor on each terminal (1 = all at full load)", diversityBox);
            AddRow(table, "Smallest size", minBox);
            AddRow(table, "Up to DN50: velocity limit (m/s)", smallVelocityBox);
            AddRow(table, "Above DN50: friction limit (Pa/m)", largePaBox);
            AddRow(table, "Above DN50: velocity limit (m/s)", largeVelocityBox);
            AddRow(table, "Load for terminals with no reading (kW, empty = type it in the table)", fillBox);
            table.Controls.Add(new Label());
            table.Controls.Add(labelBox);
            AddRow(table, "Label text height (mm)", labelHeightBox);
            table.Controls.Add(errorLabel);
            table.SetColumnSpan(errorLabel, 2);

            Button ok = new Button { Text = "OK" };
            ok.Click += OnOkClick;
            Button cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            FlowLayoutPanel buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            table.Controls.Add(buttons);
            table.SetColumnSpan(buttons, 2);
            Controls.Add(table);
            AcceptButton = ok;
            CancelButton = cancel;

            foreach (string name in KindNames)
                kindBox.Items.Add(name);
            foreach (WaterPipeSize size in WaterPipeTable.Sizes)
                minBox.Items.Add("DN" + size.Dn.ToString(CultureInfo.InvariantCulture));
            kindBox.SelectedIndex = Math.Max(0, Array.IndexOf(WaterSizeOptions.Kinds, last.Kind));
            deltaBox.Text = Number(last.DeltaT);
            copBox.Text = Number(last.Cop);
            diversityBox.Text = Number(last.Diversity);
            minBox.SelectedItem = "DN" + last.MinDn.ToString(CultureInfo.InvariantCulture);
            smallVelocityBox.Text = Number(last.SmallMaxVelocity);
            largePaBox.Text = Number(last.LargeMaxPaPerM);
            largeVelocityBox.Text = Number(last.LargeMaxVelocity);
            fillBox.Text = last.FillKw.HasValue ? Number(last.FillKw.Value) : "";
            labelBox.Checked = last.WriteLabels;
            labelHeightBox.Text = Number(last.LabelHeight);
        }

        private static string Number(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static void AddRow(TableLayoutPanel table, string label, Control control)
        {
            table.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 12, 3), MaximumSize = new Size(330, 0) });
            table.Controls.Add(control);
        }

        private static bool TryNumber(string text, out double value)
        {
            return double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private void OnOkClick(object sender, EventArgs e)
        {
            double delta, cop, diversity, smallV, largePa, largeV, labelHeight;
            if (!TryNumber(deltaBox.Text, out delta) || !TryNumber(copBox.Text, out cop) || !TryNumber(diversityBox.Text, out diversity)
                || !TryNumber(smallVelocityBox.Text, out smallV) || !TryNumber(largePaBox.Text, out largePa)
                || !TryNumber(largeVelocityBox.Text, out largeV) || !TryNumber(labelHeightBox.Text, out labelHeight))
            {
                errorLabel.Text = "Every number field must hold a number.";
                return;
            }

            double? fill = null;
            if (fillBox.Text.Trim().Length > 0)
            {
                double value;
                if (!TryNumber(fillBox.Text, out value))
                {
                    errorLabel.Text = "The load for terminals with no reading must be a number or empty.";
                    return;
                }

                fill = value;
            }

            WaterSizeOptions options = new WaterSizeOptions
            {
                Kind = WaterSizeOptions.Kinds[Math.Max(0, kindBox.SelectedIndex)],
                DeltaT = delta,
                Cop = cop,
                Diversity = diversity,
                MinDn = int.Parse(((string)minBox.SelectedItem).Substring(2), CultureInfo.InvariantCulture),
                SmallMaxVelocity = smallV,
                LargeMaxPaPerM = largePa,
                LargeMaxVelocity = largeV,
                WriteLabels = labelBox.Checked,
                LabelHeight = labelHeight,
                FillKw = fill
            };
            string error;
            if (!options.IsValid(out error))
            {
                errorLabel.Text = error;
                return;
            }

            WaterSizeStore.Save(options);
            Options = options;
            DialogResult = DialogResult.OK;
        }
    }
}
