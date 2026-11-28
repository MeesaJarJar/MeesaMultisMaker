using System;
using System.Drawing;
using System.Windows.Forms;
using MeesaMultisMaker.ThreeD;

namespace MeesaMultisMaker
{
    /// <summary>
    /// "GLB Export Options" dialog for the 3D Editor's Export GLB checkbox.
    ///
    /// Exposes the JarJarSplatToMesh mesh knobs that used to be hardcoded:
    /// reconstruction mode (Poisson closes holes; ball pivoting / VCG keep
    /// open surfaces such as a cabinet with open doors), Poisson depth and
    /// tuning, point/face caps, texture bake, flips and rotations.
    ///
    /// Loads from <see cref="AppConfig.GlbExport"/> and persists on OK even
    /// when the Export GLB checkbox is off (the options are generation-time
    /// settings, not a toggle of the checkbox). Pattern follows the other
    /// code-built dialogs: plain Form, HolographicTheme, no .resx.
    /// </summary>
    public class GlbExportOptionsDialog : Form
    {
        private ComboBox reconCombo;
        private NumericUpDown opacityNumeric;
        private NumericUpDown depthNumeric;
        private NumericUpDown maxPointsNumeric;
        private NumericUpDown targetFacesNumeric;
        private NumericUpDown qualityNumeric;
        private NumericUpDown textureNumeric;
        private NumericUpDown poissonMaxFacesNumeric;
        private NumericUpDown minComponentNumeric;
        private NumericUpDown samplesNumeric;
        private NumericUpDown pointWeightNumeric;
        private NumericUpDown rotXNumeric;
        private NumericUpDown rotYNumeric;
        private NumericUpDown rotZNumeric;
        private Label maxPointsLabel;
        private Label ballWarningLabel;
        private CheckBox includePreviewCheck;
        private CheckBox decimateCheck;
        private CheckBox preserveTopologyCheck;
        private CheckBox flipFacesCheck;
        private CheckBox bakeTextureCheck;
        private CheckBox poissonPrecleanCheck;
        // OutputFolder is resolved per run by the 3D Editor (never edited
        // here), but a hand-edited config value is preserved on OK.
        private string _outputFolder = "";

        /// <summary>Settings accepted by OK (never null after OK).</summary>
        public GlbExportSettings Settings { get; private set; }

        public GlbExportOptionsDialog() : this(null)
        {
        }

        /// <param name="settings">Initial values; null loads the current
        /// AppConfig.GlbExport (or defaults when config is unavailable).</param>
        public GlbExportOptionsDialog(GlbExportSettings settings)
        {
            GlbExportSettings source = settings != null ? settings.Clone() : LoadFromConfig();
            source.Validate();
            Settings = source;
            InitializeComponent();
            LoadIntoControls(source);
        }

        private static GlbExportSettings LoadFromConfig()
        {
            try
            {
                GlbExportSettings s = AppConfig.Instance.GlbExport;
                if (s != null) return s.Clone();
            }
            catch { }
            return new GlbExportSettings();
        }

        // ---------------- UI construction ----------------

        private void InitializeComponent()
        {
            Text = "GLB Export Options";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(410, 610);
            HolographicTheme.ApplyToForm(this);

            const int x = 12;
            int y = 10;

            Controls.Add(MakeLabel("Reconstruction:", x, y + 3, 100));
            reconCombo = new ComboBox
            {
                Left = x + 103,
                Top = y,
                Width = 265,
                Height = 21,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            reconCombo.Items.Add("Poisson (closed)");
            reconCombo.Items.Add("Ball pivoting (open)");
            reconCombo.Items.Add("VCG (open)");
            reconCombo.SelectedIndex = 0;
            HolographicTheme.ApplyToComboBox(reconCombo);
            reconCombo.SelectedIndexChanged += ReconCombo_SelectedIndexChanged;
            Controls.Add(reconCombo);
            try
            {
                var tip = new ToolTip { ShowAlways = true };
                tip.SetToolTip(reconCombo,
                    "Poisson closes every hole (closed/solid objects).\n" +
                    "Ball pivoting and VCG keep open surfaces, so a cabinet with open doors is not sealed shut.");
            }
            catch { }
            y += 32;

            // Shown only for ball pivoting (the cap is enforced in
            // GlbExportSettings.Validate as well, for hand-edited configs).
            ballWarningLabel = new Label
            {
                Left = x + 103,
                Top = y,
                Width = 265,
                Height = 30,
                Font = new Font(Font.FontFamily, 7.5f, FontStyle.Bold),
                Text = "Ball pivoting: 120k points max, can take several minutes and blocks the server",
                Visible = false
            };
            HolographicTheme.ApplyToLabel(ballWarningLabel);
            ballWarningLabel.ForeColor = Color.Orange;
            Controls.Add(ballWarningLabel);
            y += 32;

            opacityNumeric = AddNumeric("Opacity cutoff (0-1):", y, 0m, 1m, 0.05m, 2); y += 26;
            depthNumeric = AddNumeric("Poisson depth (6-12):", y, 6m, 12m, 1m, 0); y += 26;
            maxPointsNumeric = AddNumeric("Max points (2000-500000):", y, 2000m, 500000m, 5000m, 0, out maxPointsLabel); y += 26;
            targetFacesNumeric = AddNumeric("Target faces (1000-1M):", y, 1000m, 1000000m, 5000m, 0); y += 26;
            qualityNumeric = AddNumeric("Quality threshold (0-1):", y, 0m, 1m, 0.05m, 2); y += 26;
            textureNumeric = AddNumeric("Texture size (256-4096):", y, 256m, 4096m, 256m, 0); y += 26;
            poissonMaxFacesNumeric = AddNumeric("Poisson max faces (0=off):", y, 0m, 4000000m, 10000m, 0); y += 26;
            minComponentNumeric = AddNumeric("Min component (0-100000):", y, 0m, 100000m, 100m, 0); y += 26;
            samplesNumeric = AddNumeric("Samples/node (0.1-10):", y, 0.1m, 10m, 0.1m, 2); y += 26;
            pointWeightNumeric = AddNumeric("Point weight (0.1-20):", y, 0.1m, 20m, 0.5m, 2); y += 26;
            rotXNumeric = AddNumeric("Rotate X (degrees):", y, -180m, 180m, 5m, 0); y += 26;
            rotYNumeric = AddNumeric("Rotate Y (degrees):", y, -180m, 180m, 5m, 0); y += 26;
            rotZNumeric = AddNumeric("Rotate Z (degrees):", y, -180m, 180m, 5m, 0); y += 30;

            includePreviewCheck = AddCheck("Include preview render", x, y, 180);
            decimateCheck = AddCheck("Decimate", x + 200, y, 185);
            y += 22;
            preserveTopologyCheck = AddCheck("Preserve topology", x, y, 180);
            flipFacesCheck = AddCheck("Flip faces", x + 200, y, 185);
            y += 22;
            bakeTextureCheck = AddCheck("Bake texture", x, y, 180);
            poissonPrecleanCheck = AddCheck("Poisson pre-clean", x + 200, y, 185);
            y += 24;

            var hint = new Label
            {
                Left = x,
                Top = y,
                Width = 386,
                Height = 42,
                Font = new Font(Font.FontFamily, 7.5f),
                Text = "Poisson closes holes (solid objects). Ball pivoting / VCG reconstruct open "
                    + "surfaces, keeping cabinet doors and other openings instead of sealing them."
            };
            HolographicTheme.ApplyToLabel(hint);
            Controls.Add(hint);
            y += 48;

            // Read-only mirror of AppConfig.ComfyUIOutputDir: the actual
            // <folder>/3d is resolved per run (Settings may leave it empty for
            // auto-detect), so it is displayed rather than edited here.
            Controls.Add(MakeLabel("Output folder:", x, y + 3, 100));
            string configuredOut = "";
            try { configuredOut = AppConfig.Instance.ComfyUIOutputDir; }
            catch { }
            var outputBox = new TextBox
            {
                Left = x + 103,
                Top = y,
                Width = 283,
                Height = 20,
                ReadOnly = true,
                TabStop = false,
                Text = string.IsNullOrWhiteSpace(configuredOut)
                    ? "(auto-detect ComfyUI output folder)"
                    : configuredOut.Trim()
            };
            HolographicTheme.ApplyToTextBox(outputBox);
            Controls.Add(outputBox);
            try
            {
                var tip2 = new ToolTip { ShowAlways = true };
                tip2.SetToolTip(outputBox,
                    "Read-only here. Set 'ComfyUI output folder' in Settings to override.\n" +
                    "GLBs are written to <folder>/3d and fetched back via /view.");
            }
            catch { }
            var outputNote = new Label
            {
                Left = x + 103,
                Top = y + 21,
                Width = 283,
                Height = 14,
                Font = new Font(Font.FontFamily, 7.5f),
                Text = "Auto-resolved per run; GLBs go to its 3d subfolder."
            };
            HolographicTheme.ApplyToLabel(outputNote);
            Controls.Add(outputNote);
            y += 42;

            var ok = AddButton("OK", x, y, 90, Ok_Click, ButtonStyle.Success);
            var cancel = AddButton("Cancel", x + 96, y, 90, Cancel_Click, ButtonStyle.Default);
            AddButton("Reset defaults", x + 192, y, 130, Reset_Click, ButtonStyle.Default);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        /// <summary>Ball pivoting is the one mode where a huge point cap can
        /// freeze the server for 20+ minutes, so cap it live and warn.</summary>
        private void ReconCombo_SelectedIndexChanged(object sender, EventArgs e)
        {
            bool ball = ReconstructionValue() == GlbExportSettings.ReconstructionBallPivoting;
            if (maxPointsNumeric != null)
            {
                maxPointsNumeric.Maximum = ball ? 120000m : 500000m;
                if (maxPointsNumeric.Value > maxPointsNumeric.Maximum)
                    maxPointsNumeric.Value = maxPointsNumeric.Maximum;
                if (maxPointsLabel != null)
                    maxPointsLabel.Text = ball
                        ? "Max points (2000-120000):"
                        : "Max points (2000-500000):";
            }
            if (ballWarningLabel != null) ballWarningLabel.Visible = ball;
        }

        private Label MakeLabel(string text, int left, int top, int width)
        {
            var l = new Label { Text = text, Left = left, Top = top, Width = width, Height = 18 };
            HolographicTheme.ApplyToLabel(l);
            return l;
        }

        private NumericUpDown AddNumeric(string text, int top, decimal min, decimal max,
            decimal step, int decimals)
        {
            Label label;
            return AddNumeric(text, top, min, max, step, decimals, out label);
        }

        private NumericUpDown AddNumeric(string text, int top, decimal min, decimal max,
            decimal step, int decimals, out Label label)
        {
            label = MakeLabel(text, 12, top + 3, 165);
            Controls.Add(label);
            var n = new NumericUpDown
            {
                Left = 180,
                Top = top,
                Width = 110,
                Height = 21,
                Minimum = min,
                Maximum = max,
                Increment = step,
                DecimalPlaces = decimals
            };
            HolographicTheme.ApplyToNumericUpDown(n);
            Controls.Add(n);
            return n;
        }

        private CheckBox AddCheck(string text, int left, int top, int width)
        {
            var c = new CheckBox { Text = text, Left = left, Top = top, Width = width, Height = 20 };
            HolographicTheme.ApplyToCheckBox(c);
            Controls.Add(c);
            return c;
        }

        private Button AddButton(string text, int left, int top, int width,
            EventHandler onClick, ButtonStyle style)
        {
            var b = new Button { Text = text, Left = left, Top = top, Width = width, Height = 28 };
            b.Click += onClick;
            HolographicTheme.ApplyToButton(b, style);
            Controls.Add(b);
            return b;
        }

        // ---------------- bind + collect ----------------

        private void LoadIntoControls(GlbExportSettings s)
        {
            if (s == null) s = new GlbExportSettings();
            s.Validate();
            reconCombo.SelectedIndex = ReconstructionIndex(s.Reconstruction);
            SetValue(opacityNumeric, (decimal)s.OpacityCutoff);
            SetValue(depthNumeric, s.PoissonDepth);
            SetValue(maxPointsNumeric, s.MaxPoints);
            SetValue(targetFacesNumeric, s.TargetFaces);
            SetValue(qualityNumeric, (decimal)s.QualityThreshold);
            SetValue(textureNumeric, s.TextureSize);
            SetValue(poissonMaxFacesNumeric, s.PoissonMaxFaces);
            SetValue(minComponentNumeric, s.MinComponent);
            SetValue(samplesNumeric, (decimal)s.PoissonSamplesPerNode);
            SetValue(pointWeightNumeric, (decimal)s.PoissonPointWeight);
            SetValue(rotXNumeric, s.RotateX);
            SetValue(rotYNumeric, s.RotateY);
            SetValue(rotZNumeric, s.RotateZ);
            includePreviewCheck.Checked = s.IncludePreview;
            decimateCheck.Checked = s.DecimateEnable;
            preserveTopologyCheck.Checked = s.PreserveTopology;
            flipFacesCheck.Checked = s.FlipFaces;
            bakeTextureCheck.Checked = s.BakeTexture;
            poissonPrecleanCheck.Checked = s.PoissonPreclean;
            _outputFolder = s.OutputFolder ?? "";
        }

        private GlbExportSettings ReadFromControls()
        {
            var s = new GlbExportSettings
            {
                Reconstruction = ReconstructionValue(),
                OpacityCutoff = (double)opacityNumeric.Value,
                PoissonDepth = (int)depthNumeric.Value,
                MaxPoints = (int)maxPointsNumeric.Value,
                TargetFaces = (int)targetFacesNumeric.Value,
                PreserveTopology = preserveTopologyCheck.Checked,
                QualityThreshold = (double)qualityNumeric.Value,
                TextureSize = (int)textureNumeric.Value,
                PoissonMaxFaces = (int)poissonMaxFacesNumeric.Value,
                MinComponent = (int)minComponentNumeric.Value,
                IncludePreview = includePreviewCheck.Checked,
                PoissonPreclean = poissonPrecleanCheck.Checked,
                PoissonSamplesPerNode = (double)samplesNumeric.Value,
                PoissonPointWeight = (double)pointWeightNumeric.Value,
                RotateX = (int)rotXNumeric.Value,
                RotateY = (int)rotYNumeric.Value,
                RotateZ = (int)rotZNumeric.Value,
                DecimateEnable = decimateCheck.Checked,
                FlipFaces = flipFacesCheck.Checked,
                BakeTexture = bakeTextureCheck.Checked,
                OutputFolder = _outputFolder
            };
            s.Validate();
            return s;
        }

        private static int ReconstructionIndex(string value)
        {
            switch (GlbExportSettings.NormalizeReconstruction(value))
            {
                case GlbExportSettings.ReconstructionBallPivoting: return 1;
                case GlbExportSettings.ReconstructionVcgOpen: return 2;
                default: return 0;
            }
        }

        private string ReconstructionValue()
        {
            switch (reconCombo.SelectedIndex)
            {
                case 1: return GlbExportSettings.ReconstructionBallPivoting;
                case 2: return GlbExportSettings.ReconstructionVcgOpen;
                default: return GlbExportSettings.ReconstructionPoisson;
            }
        }

        private static void SetValue(NumericUpDown n, decimal value)
        {
            if (value < n.Minimum) value = n.Minimum;
            if (value > n.Maximum) value = n.Maximum;
            n.Value = value;
        }

        // ---------------- actions ----------------

        private void Ok_Click(object sender, EventArgs e)
        {
            GlbExportSettings s = ReadFromControls();
            Settings = s;
            try
            {
                AppConfig.Instance.GlbExport = s;
                AppConfig.Instance.Save();
            }
            catch { }
            DialogResult = DialogResult.OK;
        }

        private void Cancel_Click(object sender, EventArgs e)
        {
            DialogResult = DialogResult.Cancel;
        }

        private void Reset_Click(object sender, EventArgs e)
        {
            LoadIntoControls(new GlbExportSettings());
        }
    }
}
