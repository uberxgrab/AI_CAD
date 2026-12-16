using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using HvacAiCadAddin.Ducts;

namespace HvacAiCadAddin.Commands
{
    /// <summary>Reads and writes the HVACDUCTLINE values in %APPDATA%\HvacAiCadAddin\HVACDUCTLINE.settings.</summary>
    internal static class DuctLineSettingsStore
    {
        private static string SettingsPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "HvacAiCadAddin", "HVACDUCTLINE.settings");
            }
        }

        internal static DuctLineOptions Load()
        {
            if (TestMode.Enabled)
                return TestMode.LoadSettings("HVACDUCTLINE.settings", DuctLineOptions.Deserialize, new DuctLineOptions());

            try
            {
                if (File.Exists(SettingsPath))
                    return DuctLineOptions.Deserialize(File.ReadAllText(SettingsPath));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return new DuctLineOptions();
        }

        internal static void Save(DuctLineOptions options)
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
    /// HVACDUCTLINE dialog: the size and layer of lines without an HVACNORM tag, the weld tolerance and
    /// whether the single lines are erased. Elbow, transition and tap rules are those of HVACDUCT.
    /// </summary>
    public sealed class DuctLineForm : Form
    {
        private static readonly string[] ModeNames =
        {
            "HVACNORM size tags (lines without a tag: the size below)",
            "One fixed size for every line (the size below)",
            "Calculate from the airflow of the terminals..."
        };

        private readonly ComboBox modeBox = new ComboBox { Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox sizeBox = new TextBox { Width = 160 };
        private readonly ComboBox layerBox = new ComboBox { Width = 320, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox weldBox = new TextBox { Width = 160 };
        private readonly CheckBox eraseBox = new CheckBox { AutoSize = true, Text = "Erase the single lines after drawing (otherwise kept, without size tag)" };
        private readonly CheckBox continueBox = new CheckBox { AutoSize = true, Text = "Continue an existing duct at the start (align to its centre line)" };
        private readonly CheckBox flexBox = new CheckBox { AutoSize = true, Text = "Flexible duct to diffusers (a straight flexible duct at every line end)" };
        private readonly TextBox flexLengthBox = new TextBox { Width = 160 };
        private readonly TextBox flexDiameterBox = new TextBox { Width = 160 };
        private readonly CheckBox flatEndBox = new CheckBox { AutoSize = true, Text = "Flat ends, exactly on the ends of the line (otherwise round at the diffuser)" };
        private readonly CheckBox roundLastBox = new CheckBox
        {
            AutoSize = true, Text = "Round ducts for the whole branch before the flexible duct (calculate mode; size from the sizing table)"
        };
        private readonly CheckBox damperBox = new CheckBox { AutoSize = true, Text = "Volume damper (VCD) at every branch" };
        private readonly CheckBox labelBox = new CheckBox { AutoSize = true, Text = "Label the duct sizes \"500x400\", on the layer of the ducts" };
        private readonly TextBox labelHeightBox = new TextBox { Width = 160 };
        private readonly Label errorLabel = new Label { AutoSize = true, ForeColor = Color.Firebrick };

        internal DuctLineOptions Options { get; private set; }

        internal DuctLineForm(IList<string> ductLayers, string summary)
        {
            DuctLineOptions last = DuctLineSettingsStore.Load();
            Text = "HVACDUCTLINE: draw ducts from single lines";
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
            Label info = new Label { Text = summary, AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Color.DimGray };
            table.Controls.Add(info);
            table.SetColumnSpan(info, 2);
            AddRow(table, "Duct sizes from", modeBox);
            AddRow(table, "Size of lines without a size tag", sizeBox);
            AddRow(table, "Layer of runs with no known system", layerBox);
            AddRow(table, "Join ends closer than (mm)", weldBox);
            table.Controls.Add(new Label());
            table.Controls.Add(eraseBox);
            table.Controls.Add(new Label());
            table.Controls.Add(continueBox);
            table.Controls.Add(new Label());
            table.Controls.Add(flexBox);
            AddRow(table, "Flexible duct length L (mm, 300-3000)", flexLengthBox);
            AddRow(table, "Flexible duct diameter (mm; calculate mode: terminals without airflow)", flexDiameterBox);
            table.Controls.Add(new Label());
            table.Controls.Add(flatEndBox);
            table.Controls.Add(new Label());
            table.Controls.Add(roundLastBox);
            table.Controls.Add(new Label());
            table.Controls.Add(damperBox);
            table.Controls.Add(new Label());
            table.Controls.Add(labelBox);
            AddRow(table, "Label text height (mm; calculate mode: its own dialog)", labelHeightBox);
            Label rules = new Label
            {
                Text = "Sizes come from HVACNORM tags (run HVACNORM first); systems SA, RA, OA, EA... go on their EIA layers. "
                    + "Elbows, transitions and taps follow the HVACDUCT settings.",
                AutoSize = true,
                MaximumSize = new Size(560, 0),
                ForeColor = Color.DimGray
            };
            table.Controls.Add(rules);
            table.SetColumnSpan(rules, 2);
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

            foreach (string layer in ductLayers)
                layerBox.Items.Add(layer);
            int index = layerBox.Items.IndexOf(last.Layer);
            if (index < 0)
                index = layerBox.Items.IndexOf("EIA_1 SUPPLY AIR");
            if (layerBox.Items.Count > 0)
                layerBox.SelectedIndex = Math.Max(0, index);
            foreach (string name in ModeNames)
                modeBox.Items.Add(name);
            modeBox.SelectedIndex = (int)last.SizeMode;
            sizeBox.Text = last.SizeText;
            weldBox.Text = last.WeldTolerance.ToString("0.###", CultureInfo.InvariantCulture);
            eraseBox.Checked = last.EraseLines;
            continueBox.Checked = last.ContinueExisting;
            flexBox.Checked = last.FlexToTerminals;
            flexLengthBox.Text = last.FlexMm.ToString("0.###", CultureInfo.InvariantCulture);
            flexDiameterBox.Text = last.FlexDiameter.ToString("0.###", CultureInfo.InvariantCulture);
            flatEndBox.Checked = last.FlexFlatEnd;
            damperBox.Checked = last.BranchDampers;
            roundLastBox.Checked = last.RoundLast;
            flexBox.CheckedChanged += (s, e) => EnableFlex();
            EnableFlex();
            labelBox.Checked = last.SizeLabels;
            labelHeightBox.Text = last.LabelHeight.ToString("0.###", CultureInfo.InvariantCulture);
            labelBox.CheckedChanged += (s, e) => EnableLabels();
            modeBox.SelectedIndexChanged += (s, e) => EnableLabels();
            modeBox.SelectedIndexChanged += (s, e) => EnableFlex();
            EnableLabels();
        }

        // The calculate mode asks for its labels (with or without the airflow) in the sizing dialog.
        private void EnableLabels()
        {
            labelBox.Enabled = modeBox.SelectedIndex != (int)DuctLineSizeMode.Calculate;
            labelHeightBox.Enabled = labelBox.Enabled && labelBox.Checked;
        }

        private void EnableFlex()
        {
            flexLengthBox.Enabled = flexBox.Checked;
            flexDiameterBox.Enabled = flexBox.Checked;
            flatEndBox.Enabled = flexBox.Checked;
            roundLastBox.Enabled = flexBox.Checked && modeBox.SelectedIndex == (int)DuctLineSizeMode.Calculate;
        }

        private static void AddRow(TableLayoutPanel table, string label, Control control)
        {
            table.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 12, 3) });
            table.Controls.Add(control);
        }

        private void OnOkClick(object sender, EventArgs e)
        {
            double weld;
            if (!double.TryParse(weldBox.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out weld))
            {
                errorLabel.Text = "The weld tolerance must be a number.";
                return;
            }

            double flexMm, flexDiameter;
            bool flexNumbers = double.TryParse(flexLengthBox.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out flexMm)
                & double.TryParse(flexDiameterBox.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out flexDiameter);
            if (!flexBox.Checked && !(flexNumbers && flexMm >= DuctLineOptions.MinFlexMm && flexMm <= DuctLineOptions.MaxFlexMm
                && flexDiameter >= DuctLineOptions.MinFlexDiameter && flexDiameter <= DuctLineOptions.MaxFlexDiameter))
            {
                // The option is off: values it does not use never block the dialog.
                flexMm = new DuctLineOptions().FlexMm;
                flexDiameter = new DuctLineOptions().FlexDiameter;
            }
            else if (!flexNumbers)
            {
                errorLabel.Text = "The flexible duct length and diameter must be numbers.";
                return;
            }

            double labelHeight;
            if (!double.TryParse(labelHeightBox.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out labelHeight))
            {
                if (labelHeightBox.Enabled)
                {
                    errorLabel.Text = "The label height must be a number.";
                    return;
                }

                labelHeight = new DuctLineOptions().LabelHeight;
            }

            DuctLineOptions options = new DuctLineOptions
            {
                SizeText = sizeBox.Text.Trim(),
                Layer = layerBox.SelectedItem as string ?? "",
                WeldTolerance = weld,
                EraseLines = eraseBox.Checked,
                ContinueExisting = continueBox.Checked,
                SizeMode = (DuctLineSizeMode)Math.Max(0, modeBox.SelectedIndex),
                FlexToTerminals = flexBox.Checked,
                FlexMm = flexMm,
                FlexDiameter = flexDiameter,
                FlexFlatEnd = flatEndBox.Checked,
                BranchDampers = damperBox.Checked,
                RoundLast = roundLastBox.Checked,
                SizeLabels = labelBox.Checked,
                LabelHeight = labelHeight
            };
            string error;
            if (!options.IsValid(out error))
            {
                errorLabel.Text = error;
                return;
            }

            if (options.Layer.Length == 0)
            {
                errorLabel.Text = "No duct layer is available (the template was not found).";
                return;
            }

            DuctLineSettingsStore.Save(options);
            Options = options;
            DialogResult = DialogResult.OK;
        }
    }
}
