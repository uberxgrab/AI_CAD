using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using HvacAiCadAddin.Ducts;

namespace HvacAiCadAddin.Commands
{
    /// <summary>Reads and writes the calculate-mode values in %APPDATA%\HvacAiCadAddin\HVACDUCTSIZE.settings.</summary>
    internal static class DuctSizingStore
    {
        private static string SettingsPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "HvacAiCadAddin", "HVACDUCTSIZE.settings");
            }
        }

        internal static DuctSizingOptions Load()
        {
            if (TestMode.Enabled)
                return TestMode.LoadSettings("HVACDUCTSIZE.settings", DuctSizingOptions.Deserialize, new DuctSizingOptions());

            try
            {
                if (File.Exists(SettingsPath))
                    return DuctSizingOptions.Deserialize(File.ReadAllText(SettingsPath));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return new DuctSizingOptions();
        }

        internal static void Save(DuctSizingOptions options)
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

    /// <summary>What the sizing settings dialog accepted.</summary>
    internal sealed class DuctSizingChoice
    {
        public DuctSizingSettings Settings;
        public DuctSizingOptions Options;
    }

    /// <summary>
    /// The settings of the "calculate from airflow" mode of HVACDUCTLINE: the system preset (velocity caps per role and R,
    /// all editable), the size limits and what is written besides the ducts (HVACAI_FLOW tag, labels). The preset starts as
    /// the one the HVACNORM system code of the selection maps to (SA, OA, MA, PA supply; RA, EA, TA, KE return; SE emergency
    /// ventilation; PE process exhaust), else the last one used. The numbers are defaults the engineer checks.
    /// </summary>
    internal sealed class DuctSizingSettingsForm : Form
    {
        private static readonly DuctPreset[] Presets =
            { DuctPreset.Supply, DuctPreset.Return, DuctPreset.Emergency, DuctPreset.Process };

        private static readonly string[] PresetNames =
        {
            "Supply / fresh air (SA, OA, MA, PA)",
            "Return / exhaust (RA, EA, TA, KE)",
            "Emergency ventilation (SE)",
            "Process exhaust (PE)"
        };

        private readonly ComboBox presetBox = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox mainBox = new TextBox { Width = 70 };
        private readonly TextBox branchBox = new TextBox { Width = 70 };
        private readonly TextBox endBox = new TextBox { Width = 70 };
        private readonly TextBox frictionBox = new TextBox { Width = 70 };
        private readonly CheckBox frictionCheck = new CheckBox { AutoSize = true, Text = "Equal friction (otherwise the velocity caps alone)" };
        private readonly TextBox minBox = new TextBox { Width = 70 };
        private readonly ComboBox stepBox = new ComboBox { Width = 240, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox heightBox = new TextBox { Width = 70 };
        private readonly TextBox widthBox = new TextBox { Width = 70 };
        private readonly TextBox aspectBox = new TextBox { Width = 70 };
        private readonly CheckBox keepBox = new CheckBox { AutoSize = true, Text = "Keep the height along a run when the width still works" };
        private readonly CheckBox roundBox = new CheckBox { AutoSize = true, Text = "Round ducts (50 mm steps: 100, 150, 200 ...) instead of rectangular" };
        private readonly TextBox fillBox = new TextBox { Width = 90 };
        private readonly CheckBox scaleBox = new CheckBox { AutoSize = true, Text = "Scale the terminals to the fan's flow (when the fan has one)" };
        private readonly CheckBox tagBox = new CheckBox { AutoSize = true, Text = "Tag every duct with HVACAI_FLOW (CMH, Pa/m, m/s)" };
        private readonly CheckBox labelBox = new CheckBox { AutoSize = true, Text = "Label the ducts (HVACDUCTLINE; on the layer of the ducts)" };
        private readonly ComboBox labelTextBox = new ComboBox { Width = 240, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox labelHeightBox = new TextBox { Width = 70 };
        private readonly Label errorLabel = new Label { AutoSize = true, ForeColor = Color.Firebrick };

        internal DuctSizingChoice Choice { get; private set; }

        internal DuctSizingSettingsForm(DuctSizingOptions last, DuctPreset preset, string presetNote)
        {
            Text = "HVACDUCTLINE: size the ducts from the airflow";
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
                Text = presetNote + " Velocity caps, R and limits are defaults to check; change them as the project needs.",
                AutoSize = true,
                MaximumSize = new Size(560, 0),
                ForeColor = Color.DimGray
            };
            table.Controls.Add(info);
            table.SetColumnSpan(info, 2);
            AddRow(table, "System preset", presetBox);
            AddRow(table, "Velocity cap, main (m/s)", mainBox);
            AddRow(table, "Velocity cap, branch (m/s)", branchBox);
            AddRow(table, "Velocity cap, last branch to a terminal (m/s)", endBox);
            AddRow(table, "Friction R (Pa/m)", frictionBox);
            AddCheck(table, frictionCheck);
            AddRow(table, "Smallest side (mm)", minBox);
            AddRow(table, "Duct size step (rectangular; round ducts always 50 mm)", stepBox);
            AddRow(table, "Maximum height (mm, empty = none)", heightBox);
            AddRow(table, "Maximum width (mm, empty = none)", widthBox);
            AddRow(table, "Aspect ratio warning above", aspectBox);
            AddCheck(table, keepBox);
            AddCheck(table, roundBox);
            AddRow(table, "Flow for terminals with no reading (CMH, empty = type it in the table)", fillBox);
            AddCheck(table, scaleBox);
            AddCheck(table, tagBox);
            AddCheck(table, labelBox);
            AddRow(table, "Label text", labelTextBox);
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

            foreach (string name in PresetNames)
                presetBox.Items.Add(name);
            presetBox.SelectedIndexChanged += OnPresetChanged;
            minBox.Text = Number(last.MinSize);
            stepBox.Items.Add("100 mm: 300, 400, 500");
            stepBox.Items.Add("50 mm: 300, 350, 400");
            stepBox.SelectedIndex = last.SizeStep == 50 ? 1 : 0;
            heightBox.Text = last.MaxHeight.HasValue ? Number(last.MaxHeight.Value) : "";
            widthBox.Text = last.MaxWidth.HasValue ? Number(last.MaxWidth.Value) : "";
            aspectBox.Text = Number(last.AspectWarn);
            keepBox.Checked = last.KeepHeight;
            roundBox.Checked = last.Round;
            fillBox.Text = last.FillCmh.HasValue ? Number(last.FillCmh.Value) : "";
            scaleBox.Checked = last.ScaleToFan;
            tagBox.Checked = last.WriteFlowTag;
            labelTextBox.Items.Add("Size and airflow: 500x400 / 3600 CMH");
            labelTextBox.Items.Add("Size only: 500x400");
            labelTextBox.SelectedIndex = last.LabelFlow ? 0 : 1;
            labelBox.Checked = last.WriteLabels;
            labelBox.CheckedChanged += (s, e) => labelTextBox.Enabled = labelBox.Checked;
            labelTextBox.Enabled = labelBox.Checked;
            labelHeightBox.Text = Number(last.LabelHeight);
            presetBox.SelectedIndex = Array.IndexOf(Presets, preset);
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

        private static void AddCheck(TableLayoutPanel table, CheckBox box)
        {
            table.Controls.Add(new Label());
            table.Controls.Add(box);
        }

        // A preset puts its own velocity caps, R and method in the boxes; they stay editable.
        private void OnPresetChanged(object sender, EventArgs e)
        {
            if (presetBox.SelectedIndex < 0)
                return;
            DuctSizingSettings preset = DuctSizingSettings.ForPreset(Presets[presetBox.SelectedIndex]);
            mainBox.Text = Number(preset.MaxVelocityMain);
            branchBox.Text = Number(preset.MaxVelocityBranch);
            endBox.Text = Number(preset.MaxVelocityEnd);
            frictionBox.Text = Number(preset.FrictionPaPerM);
            frictionCheck.Checked = preset.UseFriction;
        }

        private static bool TryNumber(string text, out double value)
        {
            return double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private bool TryOptional(TextBox box, string name, out double? value)
        {
            value = null;
            if (box.Text.Trim().Length == 0)
                return true;
            double number;
            if (!TryNumber(box.Text, out number) || !(number > 0))
            {
                errorLabel.Text = name + " must be a positive number or empty.";
                return false;
            }

            value = number;
            return true;
        }

        private void OnOkClick(object sender, EventArgs e)
        {
            double main, branch, end, friction, min, aspect, labelHeight;
            if (!TryNumber(mainBox.Text, out main) || !(main > 0) || !TryNumber(branchBox.Text, out branch) || !(branch > 0)
                || !TryNumber(endBox.Text, out end) || !(end > 0))
            {
                errorLabel.Text = "The velocity caps must be positive numbers.";
                return;
            }

            if (!TryNumber(frictionBox.Text, out friction) || !(friction > 0))
            {
                errorLabel.Text = "R must be a positive number of Pa/m.";
                return;
            }

            if (!TryNumber(minBox.Text, out min) || !TryNumber(aspectBox.Text, out aspect) || !TryNumber(labelHeightBox.Text, out labelHeight))
            {
                errorLabel.Text = "The smallest side, aspect ratio and label height must be numbers.";
                return;
            }

            double? maxHeight, maxWidth;
            if (!TryOptional(heightBox, "The maximum height", out maxHeight) || !TryOptional(widthBox, "The maximum width", out maxWidth))
                return;
            double? fill;
            if (!TryOptional(fillBox, "The flow for terminals with no reading", out fill))
                return;

            DuctPreset preset = Presets[presetBox.SelectedIndex];
            DuctSizingOptions options = new DuctSizingOptions
            {
                Preset = preset,
                MaxHeight = maxHeight,
                MaxWidth = maxWidth,
                MinSize = min,
                SizeStep = stepBox.SelectedIndex == 1 ? 50 : 100,
                AspectWarn = aspect,
                KeepHeight = keepBox.Checked,
                Round = roundBox.Checked,
                WriteFlowTag = tagBox.Checked,
                WriteLabels = labelBox.Checked,
                LabelFlow = labelTextBox.SelectedIndex != 1,
                LabelHeight = labelHeight,
                ScaleToFan = scaleBox.Checked,
                FillCmh = fill
            };
            string error;
            if (!options.IsValid(out error))
            {
                errorLabel.Text = error;
                return;
            }

            DuctSizingSettings settings = options.ToSettings(preset);
            settings.MaxVelocityMain = main;
            settings.MaxVelocityBranch = branch;
            settings.MaxVelocityEnd = end;
            settings.FrictionPaPerM = friction;
            settings.UseFriction = frictionCheck.Checked;

            DuctSizingStore.Save(options);
            Choice = new DuctSizingChoice { Settings = settings, Options = options };
            DialogResult = DialogResult.OK;
        }
    }
}
