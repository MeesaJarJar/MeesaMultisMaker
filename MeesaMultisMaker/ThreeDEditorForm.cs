using MeesaMultisMaker.ComfyUI;
using MeesaMultisMaker.ThreeD;
using MeesaMultisMaker.Utils;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MeesaMultisMaker
{
    /// <summary>
    /// 3D Editor: sends a text prompt to the MultisMaker1 ComfyUI workflow,
    /// downloads the resulting .ply gaussian splat, previews it in a UO-style
    /// isometric viewport (8 directions), and exports UO-ratio sprites.
    /// </summary>
    public partial class ThreeDEditorForm : Form
    {
        // Fired when the user sends the current view to the multi canvas.
        // Bitmap ownership transfers to the subscriber (do not dispose here).
        public event Action<Bitmap, string> SpriteReady;

        private TextBox promptTextBox;
        private CheckBox loopCheckBox;
        private CheckBox loopNewImageCheckBox;
        private CheckBox loopRandomPromptCheckBox;
        // True while a run is in its 2D half: a finished 2D stages itself
        // as init and chains into Generate 3D instead of ending. Set by
        // loop-with-new-image iterations and by Generate 3D kickoffs that
        // have no usable init image (a 3D from pure black would only crash
        // Tripo with "mask is empty"). Consumed by GenerateButton_Click:
        // a chained call skips the 2D routing and goes straight to 3D.
        private bool _chain3D;
        // When true, the pending chain only fires while Loop is still
        // checked (loop iterations). A manual 2D-first kickoff with Loop
        // off chains unconditionally.
        private bool _chainNeedsLoop;
        private TextBox seedTextBox;
        private NumericUpDown stepsNumeric;
        private NumericUpDown fluxStepsNumeric;
        private TextBox comfyUrlTextBox;
        private TextBox initImageTextBox;
        private Button generateButton;
        private Button genInitButton;
        private PictureBox initPreviewBox;
        private Button cancelButton;
        private Button openPlyButton;
        private Button undoLassoButton;
        private Label statusLabel;
        private ProgressBar progressBar;
        private TextBox logTextBox;

        private PictureBox viewport;
        private Button[] dirButtons = new Button[8];
        private NumericUpDown pitchNumeric;
        private TrackBar zoomTrackBar;
        private TextBox dotSizeTextBox;
        private TextBox maxSplatsTextBox;
        private CheckBox gridCheckBox;
        private PictureBox refThumb;
        private string _shownRef = string.Empty;
        private TableLayoutPanel quadPanel;
        private PictureBox[] quadViews;
        private Button quadBtn;
        private bool _quad;

        private void ShowRefImage(Bitmap bmp)
        {
            try
            {
                if (refThumb == null) { bmp.Dispose(); return; }
                var old = refThumb.Image as Bitmap;
                refThumb.Image = bmp;
                refThumb.Visible = true;
                refThumb.BringToFront();
                if (old != null) old.Dispose();
                if (_shownRef != null && _shownRef.Length > 0 && !_refLogged)
                {
                    _refLogged = true;
                    Log("Showing Flux reference image.");
                }
            }
            catch { try { bmp.Dispose(); } catch { } }
        }

        private bool _refLogged;

        private void HideRef()
        {
            try
            {
                if (InvokeRequired) { BeginInvoke(new Action(HideRef)); return; }
                _shownRef = string.Empty;
                _refLogged = false;
                if (refThumb != null)
                {
                    var old = refThumb.Image as Bitmap;
                    refThumb.Image = null;
                    refThumb.Visible = false;
                    if (old != null) old.Dispose();
                }
            }
            catch { }
        }
        private CheckBox uoCheckBox;
        private NumericUpDown baseRotNumeric;
        private NumericUpDown rotXNumeric, rotYNumeric, rotZNumeric;
        private NumericUpDown scXNumeric, scYNumeric, scZNumeric;
        private CheckBox _scaleLockChk;
        private bool _scaleSync;
        private Button bgColorButton;
        private CheckBox transparentCheckBox;
        private CheckBox cropCheckBox;
        private ComboBox resolutionComboBox;
        // Opt-in extra deliverable: injects JarJarSplatToMesh + a textured
        // GLB saver into the queued graph (PLY stays the primary output).
        private CheckBox exportGlbCheckBox;
        private Button glbOptionsButton;
    private ComboBox _workflowCombo;
        private Label viewInfoLabel;
        private Button exportCurrentButton;
        private Button exportAllButton;
        private Button sendToCanvasButton;
        private Button useAsInputButton;
        private Label plyInfoLabel;

        private PlySplatModel _model;
        private string _plyPath = string.Empty;
        private Bitmap _viewBitmap;
        private float _yaw = 45f; // reset to FacingYaw(N) in constructor
        private int _direction = 0;
        private bool _uoStyleViewer = false;
        private Color _bgColor = Color.FromArgb(24, 24, 32);
        private ComfyUIClient _comfy;
        private CancellationTokenSource _cts;
        private ThreeD.ComfyPreviewSocket _activePreviewSocket;
        private bool _renderQueued;
        private string _initImageServerName;

        private SplitContainer _split;

        public ThreeDEditorForm()
        {
            InitializeComponent();
            HolographicTheme.ApplyToForm(this);
            _comfy = new ComfyUIClient(comfyUrlTextBox.Text);
            _yaw = FacingYaw(_direction);
            pitchNumeric.Enabled = !UoMode();
            UpdateViewButtons();
            BuildEditPanel();
            BuildTileDock();
            RefreshInitPreview();
            KeyPreview = true;
            KeyDown += ThreeDEditorForm_KeyDown;
            Shown += ThreeDEditorForm_Shown;
        }

        private void ThreeDEditorForm_Shown(object sender, EventArgs e)
        {
            try
            {
                // Order matters: set the distance first while min sizes are
                // still defaults (always satisfiable at full width), then
                // raise the mins to match. Everything guarded.
                if (_split != null && _split.Width > 0)
                {
                    int avail = _split.Width - _split.SplitterWidth;
                    int want = 370;
                    if (want > avail - 25) want = avail - 25;
                    if (want < 25) want = 25;
                    _split.SplitterDistance = want;
                    // Only raise mins as far as the real width allows.
                    int min1 = Math.Min(330, Math.Max(25, want));
                    int min2 = Math.Min(400, Math.Max(25, avail - want));
                    _split.Panel1MinSize = min1;
                    _split.Panel2MinSize = min2;
                    _split.FixedPanel = FixedPanel.Panel1;
                }
                HolographicTheme.ApplyToAllControls(this);
            HolographicTheme.ApplyToButton(generateButton, ButtonStyle.Success);
            HolographicTheme.ApplyToButton(cancelButton, ButtonStyle.Danger);
            HolographicTheme.ApplyToButton(sendToCanvasButton, ButtonStyle.Accent);
            var tips = new ToolTip { ShowAlways = true };
            try
            {
                tips.SetToolTip(initImageTextBox, initImageTextBox.Text);
                tips.SetToolTip(viewport, "Drag to orbit. Direction buttons snap to the 8 UO facings.");
            }
            catch { }
            UpdateViewButtons();
            }
            catch { }
        }

        #region UI construction

        private void InitializeComponent()
        {
            Text = "3D Editor - MultisMaker1 (Text to PLY to UO Sprite)";
            Width = 1220;
            Height = 800;
            StartPosition = FormStartPosition.CenterScreen;
            // Right panel content reaches x~790 (direction row + bottom
            // rows), so the minimum must keep Panel2 that wide: 370 left
            // + splitter + ~810 right + chrome. No more vanishing buttons.
            MinimumSize = new Size(1200, 700);

            // NOTE: do NOT set SplitterDistance / Panel mins / FixedPanel here:
            // the container is still default-sized (~150px) and the setters
            // throw InvalidOperationException when violated. All of that is
            // done in Shown, after layout, inside try/catch.
            _split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical
            };
            var main = _split;
            Controls.Add(main);

            // ---------- Left: generation controls ----------
            var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10), AutoScroll = true };
            main.Panel1.Controls.Add(left);
            int y = 8;

            left.Controls.Add(MakeLabel("Prompt (object on black background):", 10, y, 320, 16));
            y += 20;
            promptTextBox = new TextBox
            {
                Location = new Point(10, y), Width = 320, Height = 70,
                Multiline = true, ScrollBars = ScrollBars.Vertical,
                Text = "an armoire, medieval, single object on a black background"
            };
            left.Controls.Add(promptTextBox);
            y += 78;

            BuildLlmPromptUi(left, ref y);

            loopCheckBox = new CheckBox { Location = new Point(10, y), Width = 320, Height = 20, Text = "Loop (auto-resubmit Generate forever)" };
            left.Controls.Add(loopCheckBox);
            var loopTip = new ToolTip { ShowAlways = true };
            try { loopTip.SetToolTip(loopCheckBox, "After each finished run, immediately start the next one. Every .ply is timestamped so nothing overwrites. Uncheck or Cancel to stop. Stops on error."); } catch { }
            y += 26;

            loopNewImageCheckBox = new CheckBox { Location = new Point(10, y), Width = 320, Height = 20, Text = "Loop with new image" };
            left.Controls.Add(loopNewImageCheckBox);
            try { loopTip.SetToolTip(loopNewImageCheckBox, "Loop mode only: every iteration clears the init image and generates a fresh 2D first, then the 3D from it. Never reuses the previous init. Tip: leave Seed at -1 so each iteration differs."); } catch { }
            loopNewImageCheckBox.CheckedChanged += (s, e) =>
            {
                try { if (loopNewImageCheckBox.Checked && loopCheckBox != null) loopCheckBox.Checked = true; }
                catch { }
            };
            y += 26;

            loopRandomPromptCheckBox = new CheckBox { Location = new Point(10, y), Width = 320, Height = 20, Text = "Loop with random prompt" };
            left.Controls.Add(loopRandomPromptCheckBox);
            try { loopTip.SetToolTip(loopRandomPromptCheckBox, "Loop mode only: dream up a fresh prompt with the local LLM at the start of every iteration. Combines with Loop with new image (new prompt AND new image each run). A failed idea stops the loop."); } catch { }
            loopRandomPromptCheckBox.CheckedChanged += (s, e) =>
            {
                try { if (loopRandomPromptCheckBox.Checked && loopCheckBox != null) loopCheckBox.Checked = true; }
                catch { }
            };
            y += 26;

            left.Controls.Add(MakeLabel("Seed (-1 = random):", 10, y, 150, 20));
            seedTextBox = new TextBox { Location = new Point(160, y), Width = 170, Height = 20, Text = "-1" };
            left.Controls.Add(seedTextBox);
            y += 28;

            left.Controls.Add(MakeLabel("KSampler steps:", 10, y, 150, 20));
            stepsNumeric = new NumericUpDown
            {
                Location = new Point(160, y), Width = 170, Height = 20,
                Minimum = 1, Maximum = 100, Value = 20
            };
            left.Controls.Add(stepsNumeric);
            y += 28;

            left.Controls.Add(MakeLabel("Flux steps (2D btn):", 10, y, 150, 20));
            fluxStepsNumeric = new NumericUpDown
            {
                Location = new Point(160, y), Width = 170, Height = 20,
                Minimum = 1, Maximum = 12, Value = 4
            };
            left.Controls.Add(fluxStepsNumeric);
            y += 28;

            // Built-in 3D workflow picker: every orphaned builder from
            // BuiltIn3DCoreVariants / BuiltIn3DExtended (+ Lookhere) is one
            // entry here. Generate 3D / Generate Init Image both build from
            // the selected entry (BuildSelectedWorkflow); the export-size box
            // below stays preview/export-only and never touches generation.
            left.Controls.Add(MakeLabel("3D workflow:", 10, y, 320, 16));
            y += 18;
            _workflowCombo = new ComboBox
            {
                Location = new Point(10, y), Width = 320, Height = 21,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            foreach (var e in WorkflowEntries.All)
                _workflowCombo.Items.Add(e.Display);
            _workflowCombo.SelectedIndex = 0;
            left.Controls.Add(_workflowCombo);
            try
            {
                var wfTip = new ToolTip { ShowAlways = true };
                wfTip.SetToolTip(_workflowCombo,
                    "Which built-in 3D workflow to queue.\n" +
                    "Core + B-family + MultisMaker variants run image-to-3D with your prompt/seed/steps/init image.\n" +
                    "Rig/UniRig/Pixal entries output rigged GLB/FBX, PartSplitter clusters parts,\n" +
                    "Utility entries are previews/paint-overs (frozen paths where no init image applies).\n" +
                    "No file pickers: everything reuses the staged init image, the loaded model, or frozen defaults.");
            }
            catch { }
            y += 30;

            // Generation option (not a view/export setting): sits with the
            // workflow picker because it changes the queued graph.
            exportGlbCheckBox = new CheckBox
            {
                Location = new Point(10, y), Width = 235, Height = 20,
                Text = "Export GLB (textured mesh)", Checked = false
            };
            left.Controls.Add(exportGlbCheckBox);
            // Mesh knobs live one click away: reconstruction mode (open-surface
            // ball pivoting / VCG for things like cabinets with open doors),
            // Poisson tuning, caps, rotations and bake toggles.
            glbOptionsButton = new Button
            {
                Location = new Point(250, y - 1), Width = 70, Height = 23,
                Text = "Options…"
            };
            glbOptionsButton.Click += GlbOptionsButton_Click;
            left.Controls.Add(glbOptionsButton);
            try
            {
                var glbTip = new ToolTip { ShowAlways = true };
                glbTip.SetToolTip(exportGlbCheckBox,
                    "Also produce a textured .glb mesh alongside the .ply.\n" +
                    "The graph gets a JarJarSplatToMesh + texture bake after the splat stage,\n" +
                    "so the run is slower and needs those nodes installed on the ComfyUI server.\n" +
                    "Off = the plain PLY workflow, unchanged. The GLB is saved next to the PLY\n" +
                    "and loaded into the viewport. Options… edits the mesh settings.");
                glbTip.SetToolTip(glbOptionsButton,
                    "Reconstruction mode and mesh knobs for the GLB export.\n" +
                    "Poisson closes holes; Ball pivoting / VCG keep open surfaces such as\n" +
                    "a cabinet with open doors. Settings persist even while Export GLB is off.");
            }
            catch { }
            y += 26;

            left.Controls.Add(MakeLabel("Model facing offset:", 10, y, 150, 20));
            baseRotNumeric = new NumericUpDown
            {
                Location = new Point(160, y), Width = 170, Height = 20,
                Minimum = -360, Maximum = 720, Increment = 5, Value = 225
            };
            baseRotNumeric.ValueChanged += BaseRot_Changed;
            left.Controls.Add(baseRotNumeric);
            y += 28;

            left.Controls.Add(MakeLabel("Rotate X Y Z:", 10, y, 90, 20));
            rotXNumeric = MakeRotBox(105, y);
            rotYNumeric = MakeRotBox(175, y);
            rotZNumeric = MakeRotBox(245, y);
            left.Controls.Add(rotXNumeric);
            left.Controls.Add(rotYNumeric);
            left.Controls.Add(rotZNumeric);
            var rotTip = new ToolTip { ShowAlways = true };
            try
            {
                rotTip.SetToolTip(rotXNumeric, "Rotate object about X (degrees, applied first). Independent of N..NW facings.");
                rotTip.SetToolTip(rotYNumeric, "Rotate object about Y (degrees). Independent of N..NW facings.");
                rotTip.SetToolTip(rotZNumeric, "Rotate object about Z (degrees, applied last). Independent of N..NW facings.");
            }
            catch { }
            y += 28;

            left.Controls.Add(MakeLabel("Scale X Y Z:", 10, y, 90, 20));
            scXNumeric = MakeScaleBox(105, y);
            scYNumeric = MakeScaleBox(175, y);
            scZNumeric = MakeScaleBox(245, y);
            left.Controls.Add(scXNumeric);
            left.Controls.Add(scYNumeric);
            left.Controls.Add(scZNumeric);
            try
            {
                rotTip.SetToolTip(scXNumeric, "Scale object along X (1 = unchanged). Independent of N..NW facings.");
                rotTip.SetToolTip(scYNumeric, "Scale object along Y (1 = unchanged). Independent of N..NW facings.");
                rotTip.SetToolTip(scZNumeric, "Scale object along Z (1 = unchanged). Independent of N..NW facings.");
            }
            catch { }
            y += 28;

            _scaleLockChk = new CheckBox { Location = new Point(10, y), Width = 320, Height = 20, Text = "Lock scale X/Y/Z together", Checked = true };
            try
            {
                var lockTip = new ToolTip { ShowAlways = true };
                lockTip.SetToolTip(_scaleLockChk, "ON: editing any Scale box sets all three (uniform resize). OFF: each axis independent.");
            }
            catch { }
            left.Controls.Add(_scaleLockChk);
            y += 26;

            uoCheckBox = new CheckBox { Location = new Point(10, y), Width = 320, Height = 20, Text = "UO projection (matches canvas grid)", Checked = true };
            uoCheckBox.CheckedChanged += UoCheckBox_CheckedChanged;
            left.Controls.Add(uoCheckBox);
            y += 28;
            var uoTip = new ToolTip { ShowAlways = true };
            try
            {
                uoTip.SetToolTip(uoCheckBox, "ON: true UO oblique view, 1:1 grid like the multi canvas. Exports always use this.\nOFF: free orbit camera for inspecting tops/bottoms.");
                uoTip.SetToolTip(baseRotNumeric, "Rotates the model for all 8 facings. Default 225 puts TripoSplat fronts on S.");
            }
            catch { }

            left.Controls.Add(MakeLabel("ComfyUI URL:", 10, y, 320, 16));
            y += 18;
            comfyUrlTextBox = new TextBox { Location = new Point(10, y), Width = 250, Height = 20 };
            try { comfyUrlTextBox.Text = AppConfig.Instance.ComfyUIUrl; }
            catch { comfyUrlTextBox.Text = "http://localhost:8188"; }
            left.Controls.Add(comfyUrlTextBox);
            var testBtn = new Button { Location = new Point(266, y - 1), Width = 64, Height = 23, Text = "Test" };
            testBtn.Click += TestBtn_Click;
            left.Controls.Add(testBtn);
            y += 30;

            left.Controls.Add(MakeLabel("Init image (optional):", 10, y, 320, 16));
            y += 18;
            initImageTextBox = new TextBox { Location = new Point(10, y), Width = 206, Height = 20, ReadOnly = true };
            initImageTextBox.KeyDown += InitImageBox_KeyDown;
            try
            {
                var pasteTip = new ToolTip { ShowAlways = true };
                pasteTip.SetToolTip(initImageTextBox, "Click Browse (...), or focus here and press Ctrl+V to paste an image straight from the clipboard.");
            }
            catch { }
            left.Controls.Add(initImageTextBox);
            var browseImg = new Button { Location = new Point(222, y - 1), Width = 58, Height = 23, Text = "..." };
            browseImg.Click += BrowseImg_Click;
            left.Controls.Add(browseImg);
            var clearImg = new Button { Location = new Point(286, y - 1), Width = 44, Height = 23, Text = "X" };
            clearImg.Click += (s, ev) => { initImageTextBox.Text = string.Empty; _initImageServerName = null; RefreshInitPreview(); Log("Init image cleared (neutral black will be used)."); };
            left.Controls.Add(clearImg);
            var clearTip = new ToolTip { ShowAlways = true };
            try { clearTip.SetToolTip(clearImg, "Clear the init image (falls back to neutral black)."); } catch { }
            y += 30;

            initPreviewBox = new PictureBox
            {
                Location = new Point(10, y), Width = 320, Height = 160,
                SizeMode = PictureBoxSizeMode.Zoom,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.Black
            };
            left.Controls.Add(initPreviewBox);
            try { clearTip.SetToolTip(initPreviewBox, "Current init image (what the next Generate starts from). Black = neutral, full text-to-image."); } catch { }
            y += 168;

            generateButton = new Button { Location = new Point(10, y), Width = 200, Height = 32, Text = "Generate 3D (.ply)" };
            generateButton.Click += GenerateButton_Click;
            left.Controls.Add(generateButton);
            cancelButton = new Button { Location = new Point(216, y), Width = 114, Height = 32, Text = "Cancel", Enabled = false };
            cancelButton.Click += CancelButton_Click;
            left.Controls.Add(cancelButton);
            y += 40;

            genInitButton = new Button { Location = new Point(10, y), Width = 320, Height = 26, Text = "Generate Init Image (2D only)" };
            genInitButton.Click += GenInitButton_Click;
            left.Controls.Add(genInitButton);
            try
            {
                var giTip = new ToolTip { ShowAlways = true };
                giTip.SetToolTip(genInitButton, "Runs only the Flux image stage (same prompt, seed and init) and stages the result as the init image. Fast way to approve the 2D before a minutes-long 3D run.");
            }
            catch { }
            y += 34;

            openPlyButton = new Button { Location = new Point(10, y), Width = 320, Height = 26, Text = "Open local 3D model (skip generation)" };
            openPlyButton.Click += OpenPlyButton_Click;
            left.Controls.Add(openPlyButton);
            y += 34;

            undoLassoButton = new Button { Location = new Point(10, y), Width = 320, Height = 26, Text = "Undo edit", Enabled = false };
            undoLassoButton.Click += UndoLassoButton_Click;
            left.Controls.Add(undoLassoButton);
            y += 34;

            statusLabel = new Label { Location = new Point(10, y), Width = 320, Height = 20, Text = "Idle.", ForeColor = Color.Gray };
            left.Controls.Add(statusLabel);
            y += 24;
            progressBar = new ProgressBar { Location = new Point(10, y), Width = 320, Height = 16, Style = ProgressBarStyle.Blocks, Visible = false };
            left.Controls.Add(progressBar);
            y += 24;

            plyInfoLabel = new Label { Location = new Point(10, y), Width = 320, Height = 20, Text = "No model loaded.", ForeColor = Color.Gray };
            left.Controls.Add(plyInfoLabel);
            y += 26;

            left.Controls.Add(MakeLabel("Log:", 10, y, 320, 16));
            y += 18;
            logTextBox = new TextBox
            {
                Location = new Point(10, y), Width = 320, Height = 220,
                Multiline = true, ScrollBars = ScrollBars.Vertical, ReadOnly = true
            };
            left.Controls.Add(logTextBox);

            // ---------- Right: viewport + export ----------
            var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            main.Panel2.Controls.Add(right);

            var dirPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Top, FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = HolographicTheme.PanelBackground
            };
            right.Controls.Add(dirPanel);
            for (int i = 0; i < 8; i++)
            {
                int d = i;
                var b = new Button { Width = 44, Height = 28, Text = SplatRenderer.DirectionNames[i], Tag = d };
                b.Click += DirButton_Click;
                dirButtons[i] = b;
                dirPanel.Controls.Add(b);
            }
            viewInfoLabel = new Label { Width = 220, Height = 28, TextAlign = ContentAlignment.MiddleLeft, Text = "Dir N (45 deg) UO" };
            dirPanel.Controls.Add(viewInfoLabel);
            var setSBtn = new Button { Width = 64, Height = 28, Text = "Set S" };
            setSBtn.Click += SetSBtn_Click;
            dirPanel.Controls.Add(setSBtn);
            var setSTip = new ToolTip { ShowAlways = true };
            try { setSTip.SetToolTip(setSBtn, "Orbit to the model's front, then click: this view becomes South and all 8 facings follow."); } catch { }
            quadBtn = new Button { Width = 64, Height = 28, Text = "Quad" };
            quadBtn.Click += delegate { SetQuad(!_quad); };
            dirPanel.Controls.Add(quadBtn);
            try { setSTip.SetToolTip(quadBtn, "Toggle 4-panel view (Top / Front / Side / current). Double-click a panel to go back."); } catch { }
            var sliceTopBtn = new Button { Width = 88, Height = 28, Text = "Slice tiles" };
            sliceTopBtn.Click += SliceTopBtn_Click;
            dirPanel.Controls.Add(sliceTopBtn);
            try { setSTip.SetToolTip(sliceTopBtn, "Hard-cut the model into UO tiles (see TILE SLICES panel on the right)."); } catch { }

            viewport = new PictureBox
            {
                Dock = DockStyle.Fill, BackColor = Color.FromArgb(18, 18, 24),
                SizeMode = PictureBoxSizeMode.CenterImage, BorderStyle = BorderStyle.FixedSingle
            };
            viewport.MouseDown += Viewport_MouseDown;
            viewport.MouseMove += Viewport_MouseMove;
            viewport.MouseUp += Viewport_MouseUp;
            viewport.MouseWheel += ThreeDView_MouseWheel;
            viewport.Paint += Viewport_PaintOverlay;
            refThumb = new PictureBox
            {
                Location = new Point(8, 8),
                Size = new Size(168, 168),
                SizeMode = PictureBoxSizeMode.Zoom,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.Black,
                Visible = false
            };
            var refTip = new ToolTip { ShowAlways = true };
            try { refTip.SetToolTip(refThumb, "Flux reference image (what the 3D is being built from)."); } catch { }
            viewport.Controls.Add(refThumb);
            viewport.SizeChanged += Viewport_SizeChanged;
            right.Controls.Add(viewport);
            viewport.BringToFront();

            quadPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                Visible = false
            };
            quadPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            quadPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            quadPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            quadPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            string[] quadNames = new string[] { "Top", "Front", "Side", "Persp" };
            quadViews = new PictureBox[4];
            for (int qi = 0; qi < 4; qi++)
            {
                var cell = new Panel { Dock = DockStyle.Fill, Padding = new Padding(2) };
                var lab = new Label
                {
                    Dock = DockStyle.Top, Height = 16, Text = quadNames[qi],
                    TextAlign = ContentAlignment.MiddleLeft
                };
                var box = new PictureBox
                {
                    Dock = DockStyle.Fill,
                    BackColor = Color.FromArgb(18, 18, 24),
                    SizeMode = PictureBoxSizeMode.CenterImage,
                    BorderStyle = BorderStyle.FixedSingle
                };
                box.DoubleClick += delegate { SetQuad(false); };
                box.MouseDown += QuadBox_MouseDown;
                box.MouseMove += QuadBox_MouseMove;
                box.MouseUp += QuadBox_MouseUp;
                cell.Controls.Add(box);
                cell.Controls.Add(lab);
                quadPanel.Controls.Add(cell, qi % 2, qi / 2);
                quadViews[qi] = box;
            }
            quadPanel.Resize += delegate { QueueRender(); };
            right.Controls.Add(quadPanel);

            // Backstop: if the window ever is narrower than the ~790px of
            // absolute-positioned controls below, scroll instead of clip.
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 124, AutoScroll = true };
            right.Controls.Add(bottom);

            int by = 6;
            bottom.Controls.Add(MakeLabel("Pitch (UO ~26.57):", 6, by + 3, 120, 16));
            pitchNumeric = new NumericUpDown
            {
                Location = new Point(126, by), Width = 70, Height = 20,
                Minimum = 5, Maximum = 65, DecimalPlaces = 2, Increment = 0.5M, Value = 26.57M
            };
            pitchNumeric.ValueChanged += ViewParam_Changed;
            bottom.Controls.Add(pitchNumeric);

            bottom.Controls.Add(MakeLabel("Zoom:", 210, by + 3, 44, 16));
            zoomTrackBar = new TrackBar { Location = new Point(250, by - 2), Width = 105, Height = 32, Minimum = 40, Maximum = 300, Value = 100, TickFrequency = 20 };
            zoomTrackBar.ValueChanged += ViewParam_Changed;
            bottom.Controls.Add(zoomTrackBar);

            bottom.Controls.Add(MakeLabel("Dot size:", 367, by + 3, 56, 16));
            dotSizeTextBox = new TextBox { Location = new Point(423, by), Width = 64, Height = 20, Text = "1.00" };
            dotSizeTextBox.TextChanged += ViewParam_Changed;
            bottom.Controls.Add(dotSizeTextBox);
            var dotTip = new ToolTip { ShowAlways = true };
            try { dotTip.SetToolTip(dotSizeTextBox, "Splat size multiplier (0.05 - 8). Lower = tighter dots, higher = softer fill."); } catch { }

            bgColorButton = new Button { Location = new Point(534, by - 2), Width = 60, Height = 26, Text = "BG..." };
            bgColorButton.Click += BgColorButton_Click;
            bottom.Controls.Add(bgColorButton);
            transparentCheckBox = new CheckBox { Location = new Point(600, by + 1), Width = 96, Height = 20, Text = "Transparent", Checked = true };
            transparentCheckBox.CheckedChanged += ViewParam_Changed;
            bottom.Controls.Add(transparentCheckBox);
            cropCheckBox = new CheckBox { Location = new Point(700, by + 1), Width = 56, Height = 20, Text = "Crop", Checked = true };
            bottom.Controls.Add(cropCheckBox);
            by += 46; // extra pad: the zoom TrackBar (32px + ticks) must clear row 2

            bottom.Controls.Add(MakeLabel("Export size:", 6, by + 4, 70, 16));
            resolutionComboBox = new ComboBox { Location = new Point(80, by), Width = 90, Height = 21, DropDownStyle = ComboBoxStyle.DropDownList };
            resolutionComboBox.Items.AddRange(new object[] { "256", "512", "1024", "2048", "4096" });
            resolutionComboBox.SelectedIndex = 1;
            bottom.Controls.Add(resolutionComboBox);

            exportCurrentButton = new Button { Location = new Point(182, by - 2), Width = 140, Height = 26, Text = "Export current view" };
            exportCurrentButton.Click += ExportCurrentButton_Click;
            bottom.Controls.Add(exportCurrentButton);
            exportAllButton = new Button { Location = new Point(328, by - 2), Width = 140, Height = 26, Text = "Export all 8 dirs" };
            exportAllButton.Click += ExportAllButton_Click;
            bottom.Controls.Add(exportAllButton);
            sendToCanvasButton = new Button { Location = new Point(474, by - 2), Width = 150, Height = 26, Text = "Send view to canvas" };
            sendToCanvasButton.Click += SendToCanvasButton_Click;
            bottom.Controls.Add(sendToCanvasButton);
            useAsInputButton = new Button { Location = new Point(630, by - 2), Width = 160, Height = 26, Text = "Use view as input" };
            useAsInputButton.Click += UseAsInputButton_Click;
            bottom.Controls.Add(useAsInputButton);
            var inputTip = new ToolTip { ShowAlways = true };
            try { inputTip.SetToolTip(useAsInputButton, "Render the current view and stage it as the init image for the next Generate (iterative refine loop)."); } catch { }
            by += 40;

            bottom.Controls.Add(MakeLabel("Drag to orbit. Middle-drag slides model on grid. Ctrl+drag lassos splats to delete.", 6, by, 500, 16));
            bottom.Controls.Add(MakeLabel("Max splats:", 512, by + 3, 64, 16));
            maxSplatsTextBox = new TextBox { Location = new Point(578, by), Width = 80, Height = 20, Text = "0" };
            maxSplatsTextBox.TextChanged += ViewParam_Changed;
            bottom.Controls.Add(maxSplatsTextBox);
            bottom.Controls.Add(MakeLabel("(0 = all)", 662, by + 3, 60, 16));
            gridCheckBox = new CheckBox { Location = new Point(726, by + 1), Width = 56, Height = 20, Text = "Grid", Checked = true };
            gridCheckBox.CheckedChanged += ViewParam_Changed;
            bottom.Controls.Add(gridCheckBox);
            var capTip = new ToolTip { ShowAlways = true };
            try { capTip.SetToolTip(maxSplatsTextBox, "Cap how many splats draw in the preview (0 = all). Lower = faster. Exports always use all splats."); } catch { }
        }

        private static Label MakeLabel(string text, int x, int y, int w, int h)
        {
            return new Label { Text = text, Location = new Point(x, y), Width = w, Height = h };
        }

        private NumericUpDown MakeRotBox(int x, int y)
        {
            var n = new NumericUpDown
            {
                Location = new Point(x, y), Width = 60, Height = 20,
                Minimum = -180, Maximum = 180, Increment = 5, DecimalPlaces = 1
            };
            n.ValueChanged += Rot_Changed;
            return n;
        }

        private void Rot_Changed(object sender, EventArgs e)
        {
            // Rot/Scale dials move baked positions, so bins re-cut once the
            // dials settle (debounced); export re-slices as backup.
            QueueRender();
            ScheduleSliceRefresh();
        }

        private void RotVals(out float rx, out float ry, out float rz)
        {
            rx = rotXNumeric != null ? (float)rotXNumeric.Value : 0f;
            ry = rotYNumeric != null ? (float)rotYNumeric.Value : 0f;
            rz = rotZNumeric != null ? (float)rotZNumeric.Value : 0f;
        }

        private NumericUpDown MakeScaleBox(int x, int y)
        {
            var n = new NumericUpDown
            {
                Location = new Point(x, y), Width = 60, Height = 20,
                Minimum = 0.1M, Maximum = 5M, Increment = 0.1M, DecimalPlaces = 2, Value = 1M
            };
            n.ValueChanged += ScaleBox_Changed;
            return n;
        }

        /// <summary>
        /// Scale dials: with the lock on, editing any one box mirrors its
        /// value into the other two (uniform resize). Re-entrancy guarded.
        /// </summary>
        private void ScaleBox_Changed(object sender, EventArgs e)
        {
            try
            {
                if (!_scaleSync)
                {
                    NumericUpDown src = sender as NumericUpDown;
                    if (src != null && _scaleLockChk != null && _scaleLockChk.Checked &&
                        scXNumeric != null && scYNumeric != null && scZNumeric != null)
                    {
                        _scaleSync = true;
                        try
                        {
                            if (scXNumeric != src) scXNumeric.Value = src.Value;
                            if (scYNumeric != src) scYNumeric.Value = src.Value;
                            if (scZNumeric != src) scZNumeric.Value = src.Value;
                        }
                        finally { _scaleSync = false; }
                    }
                }
            }
            catch { try { _scaleSync = false; } catch { } }
            QueueRender();
            ScheduleSliceRefresh();
        }

        private void ScaleVals(out float sx, out float sy, out float sz)
        {
            sx = scXNumeric != null ? (float)scXNumeric.Value : 1f;
            sy = scYNumeric != null ? (float)scYNumeric.Value : 1f;
            sz = scZNumeric != null ? (float)scZNumeric.Value : 1f;
            if (sx <= 0) sx = 1f;
            if (sy <= 0) sy = 1f;
            if (sz <= 0) sz = 1f;
        }

        #endregion

        #region Generation pipeline

        private void Log(string msg)
        {
            try
            {
                if (InvokeRequired) { BeginInvoke(new Action<string>(Log), msg); return; }
                logTextBox.AppendText(string.Format("[{0:HH:mm:ss}] {1}\r\n", DateTime.Now, msg));
            }
            catch { }
        }

        private void SetStatus(string msg, Color color)
        {
            try
            {
                if (InvokeRequired) { BeginInvoke(new Action<string, Color>(SetStatus), msg, color); return; }
                statusLabel.Text = msg;
                statusLabel.ForeColor = color;
            }
            catch { }
        }

        private void TestBtn_Click(object sender, EventArgs e)
        {
            try
            {
                _comfy = new ComfyUIClient(comfyUrlTextBox.Text.Trim());
                SetStatus("Testing connection...", Color.Gray);
                var t = _comfy.TestConnection();
                t.ContinueWith(task =>
                {
                    if (task.IsFaulted || !task.Result)
                        SetStatus("ComfyUI not reachable.", Color.Red);
                    else
                        SetStatus("Connected to ComfyUI.", Color.Green);
                });
            }
            catch (Exception ex) { SetStatus("Error: " + ex.Message, Color.Red); }
        }

        /// <summary>
        /// Ctrl+V into the init box: image bitmaps (screenshots, browser
        /// copies, Painter) and copied image files both land as the init
        /// image via a temp file. Anything else falls through silently.
        /// </summary>
        private void InitImageBox_KeyDown(object sender, KeyEventArgs e)
        {
            try
            {
                if (!e.Control || e.KeyCode != Keys.V) return;
                string path = null;
                try
                {
                    if (Clipboard.ContainsImage())
                    {
                        using (var img = Clipboard.GetImage())
                        {
                            if (img != null)
                            {
                                path = Path.Combine(Path.GetTempPath(), "mm_paste_init.png");
                                img.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                    }
                    else if (Clipboard.ContainsFileDropList())
                    {
                        var files = Clipboard.GetFileDropList();
                        foreach (string f in files)
                        {
                            string ext = Path.GetExtension(f).ToLowerInvariant();
                            if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".webp" || ext == ".bmp")
                            {
                                if (File.Exists(f)) { path = f; break; }
                            }
                        }
                    }
                }
                catch { path = null; }
                if (string.IsNullOrEmpty(path)) return; // not an image: ignore
                e.SuppressKeyPress = true;
                e.Handled = true;
                initImageTextBox.Text = path;
                _initImageServerName = null;
                RefreshInitPreview();
                Log("Init image pasted from clipboard: " + path);
            }
            catch { }
        }

        private void BrowseImg_Click(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Filter = "Images (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp";
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    initImageTextBox.Text = dlg.FileName;
                    _initImageServerName = null;
                    RefreshInitPreview();
                }
            }
        }

        private void OpenPlyButton_Click(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Filter = "3D models (*.ply;*.obj;*.fbx;*.glb;*.gltf;*.stl;*.dae;*.blend;*.3ds;*.x;*.x3d;*.stp;*.step;*.ifc)|*.ply;*.obj;*.fbx;*.glb;*.gltf;*.stl;*.dae;*.blend;*.3ds;*.x;*.x3d;*.stp;*.step;*.ifc"
                    + "|Point cloud (*.ply)|*.ply"
                    + "|Wavefront (*.obj)|*.obj"
                    + "|Autodesk FBX (*.fbx)|*.fbx"
                    + "|glTF (*.glb;*.gltf)|*.glb;*.gltf"
                    + "|All files (*.*)|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    LoadModel(dlg.FileName);
                    Log("Loaded local 3D model: " + dlg.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Failed to load 3D model:\r\n" + ex.Message, "3D Editor",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void CancelButton_Click(object sender, EventArgs e)
        {
            try
            {
                if (loopCheckBox != null && loopCheckBox.Checked)
                {
                    loopCheckBox.Checked = false;
                    Log("Loop stopped by user.");
                }
                if (_cts != null) _cts.Cancel();
                if (_comfy != null)
                {
                    var c = _comfy;
                    Task.Run(() => { try { c.Interrupt(); } catch { } });
                }
                SetStatus("Cancelling...", Color.Orange);
            }
            catch { }
        }

        private void GenerateButton_Click(object sender, EventArgs e)
        {
            if (_cts != null) return; // already running
            // A chained call (2D half just staged its result) goes straight
            // to the 3D — it must NOT re-enter the 2D routing below.
            bool chained = _chain3D;
            _chain3D = false;
            _chainNeedsLoop = false;
            string prompt = promptTextBox.Text.Trim();
            if (prompt.Length == 0) { MessageBox.Show(this, "Enter a prompt first.", "3D Editor"); return; }
            long seed;
            if (!long.TryParse(seedTextBox.Text.Trim(), out seed)) seed = -1;
            int steps = stepsNumeric != null ? Math.Max(1, (int)stepsNumeric.Value) : 20;
            int fluxSteps = fluxStepsNumeric != null ? Math.Max(1, Math.Min(12, (int)fluxStepsNumeric.Value)) : 4;

            string initLocal = initImageTextBox.Text.Trim();
            bool haveInit = !string.IsNullOrEmpty(initLocal) && File.Exists(initLocal);
            bool loopFresh = false;
            try { loopFresh = loopCheckBox != null && loopCheckBox.Checked && loopNewImageCheckBox != null && loopNewImageCheckBox.Checked; }
            catch { }
            // No usable init (or a fresh-image loop iteration): run the 2D
            // half first and chain into the 3D. A 3D straight from black
            // only dies in Tripo with "mask is empty", so never allow it.
            if (!chained && (!haveInit || loopFresh))
            {
                _chain3D = true;
                try { _chainNeedsLoop = loopCheckBox != null && loopCheckBox.Checked; }
                catch { _chainNeedsLoop = false; }
                if (!haveInit)
                    Log("No init image: generating a fresh 2D first, then 3D...");
                else
                {
                    initImageTextBox.Text = string.Empty;
                    _initImageServerName = null;
                    RefreshInitPreview();
                    Log("Loop with new image: init cleared, generating fresh 2D...");
                }
                GenInitButton_Click(genInitButton, EventArgs.Empty);
                return;
            }

            try { AppConfig.Instance.ComfyUIUrl = comfyUrlTextBox.Text.Trim(); } catch { }
            _comfy = new ComfyUIClient(comfyUrlTextBox.Text.Trim());
            _cts = new CancellationTokenSource();
            generateButton.Enabled = false;
            if (exportGlbCheckBox != null) exportGlbCheckBox.Enabled = false;
            cancelButton.Enabled = true;
            progressBar.Style = ProgressBarStyle.Marquee;
            progressBar.Visible = true;
            HideRef();

            Task.Run(() => RunPipeline(prompt, seed, initLocal, steps, fluxSteps, _cts.Token));
        }

        /// <summary>
        /// Resolve the init image to a server-side filename: the user's file
        /// when set, else an uploaded neutral black square (never the
        /// template's stale PNG). Shared by the 3D and 2D-only flows.
        /// </summary>
        private async Task<string> UploadInitAsync(string initLocal, CancellationToken token)
        {
            SetStatus("Uploading init image...", HolographicTheme.BlueAccent);
            string initServer;
            if (!string.IsNullOrEmpty(initLocal) && File.Exists(initLocal))
            {
                byte[] bytes = File.ReadAllBytes(initLocal);
                string name = Path.GetFileName(initLocal);
                initServer = await _comfy.UploadImage(bytes, name);
                Log("Init image uploaded as: " + initServer + ".");
            }
            else
            {
                using (var black = new Bitmap(1024, 1024, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(black))
                        g.Clear(Color.Black);
                    byte[] bytes = BitmapToPngBytes(black);
                    initServer = await _comfy.UploadImage(bytes, "mm_neutral_black.png");
                }
                Log("No init image: using neutral black (mm_neutral_black.png).");
            }
            token.ThrowIfCancellationRequested();
            return initServer;
        }

        /// <summary>
        /// True when the image file is (near-)pure black. Tripo's
        /// remove-background finds no foreground in those, and the run dies
        /// with "mask is empty" — so callers reject them with a clear
        /// message instead of queueing a doomed run. Unreadable files
        /// return false (let the server decide).
        /// </summary>
        private static bool IsBlankImage(string path, out double mean)
        {
            mean = 0;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var bmp = new Bitmap(fs))
                {
                    if (bmp.Width < 1 || bmp.Height < 1) return true;
                    int stepX = Math.Max(1, bmp.Width / 64);
                    int stepY = Math.Max(1, bmp.Height / 64);
                    long sum = 0;
                    long n = 0;
                    for (int y = 0; y < bmp.Height; y += stepY)
                        for (int x = 0; x < bmp.Width; x += stepX)
                        {
                            Color c = bmp.GetPixel(x, y);
                            sum += (c.R * 299 + c.G * 587 + c.B * 114) / 1000;
                            n++;
                        }
                    if (n == 0) return true;
                    mean = (double)sum / n;
                    return mean < 2.5;
                }
            }
            catch { return false; }
        }

        /// <summary>Sidebar thumbnail of whatever the next run starts from.</summary>
        private void RefreshInitPreview()
        {
            try
            {
                if (InvokeRequired) { BeginInvoke(new Action(RefreshInitPreview)); return; }
                if (initPreviewBox == null) return;
                Bitmap bmp = null;
                try
                {
                    string path = initImageTextBox != null ? initImageTextBox.Text.Trim() : string.Empty;
                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    {
                        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var tmp = new Bitmap(fs))
                            bmp = new Bitmap(tmp);
                    }
                }
                catch { if (bmp != null) bmp.Dispose(); bmp = null; }
                if (bmp == null)
                    bmp = new Bitmap(64, 64); // stays black = neutral
                var old = initPreviewBox.Image as Bitmap;
                initPreviewBox.Image = bmp;
                if (old != null) old.Dispose();
            }
            catch { }
        }

        private void GenInitButton_Click(object sender, EventArgs e)
        {
            // A chained loop run that never starts must not leak the flag
            // into some later manual 2D run (which would then chain a 3D).
            if (_cts != null) { _chain3D = false; _chainNeedsLoop = false; return; } // already running
            string prompt = promptTextBox.Text.Trim();
            if (prompt.Length == 0) { _chain3D = false; _chainNeedsLoop = false; MessageBox.Show(this, "Enter a prompt first.", "3D Editor"); return; }
            long seed;
            if (!long.TryParse(seedTextBox.Text.Trim(), out seed)) seed = -1;
            int fluxSteps = fluxStepsNumeric != null ? Math.Max(1, Math.Min(12, (int)fluxStepsNumeric.Value)) : 4;

            try { AppConfig.Instance.ComfyUIUrl = comfyUrlTextBox.Text.Trim(); } catch { }
            _comfy = new ComfyUIClient(comfyUrlTextBox.Text.Trim());
            _cts = new CancellationTokenSource();
            generateButton.Enabled = false;
            if (genInitButton != null) genInitButton.Enabled = false;
            if (exportGlbCheckBox != null) exportGlbCheckBox.Enabled = false;
            cancelButton.Enabled = true;
            progressBar.Style = ProgressBarStyle.Marquee;
            progressBar.Visible = true;

            string initLocal = initImageTextBox.Text.Trim();
            Task.Run(() => RunFluxOnly(prompt, seed, initLocal, fluxSteps, _cts.Token));
        }

        /// <summary>
        /// 2D-only run: the same Flux image stage (prompt, seed, init) the
        /// 3D run opens with, saved as an image. The result is staged right
        /// back as the init image, so this is the approve-the-2D step.
        /// </summary>

        #region 3D workflow picker (orphaned builders dispatch)

        /// <summary>
        /// One dropdown row: which built-in builder to call and what file
        /// kinds to expect back from the server history.
        /// </summary>
        private sealed class WorkflowEntry
        {
            public readonly string Key;
            public readonly string Display;
            /// <summary>History scan order: first extension with hits wins.</summary>
            public readonly string[] OutputExts;
            /// <summary>Honors the fluxOnly/skipFlux flags (core image-to-3D graphs).</summary>
            public readonly bool IsCore;
            /// <summary>False for graphs with no LoadImage (folder/ply-input utilities).</summary>
            public readonly bool UsesInit;
            public WorkflowEntry(string key, string display, string[] outputExts, bool isCore, bool usesInit)
            {
                Key = key; Display = display; OutputExts = outputExts;
                IsCore = isCore; UsesInit = usesInit;
            }
        }

        /// <summary>Result of building the selected workflow (per-variant
        /// equivalent of MultisMaker1Workflow.BuildResult).</summary>
        private sealed class SelectedBuild
        {
            public string PromptJson;
            public long Seed;
            public string FormatNote;
            public WorkflowEntry Entry;
        }

        private static class WorkflowEntries
        {
            private static readonly string[] Ply = new string[] { ".ply" };
            private static readonly string[] PlyGlb = new string[] { ".ply", ".glb" };
            private static readonly string[] GlbPly = new string[] { ".glb", ".ply" };
            private static readonly string[] Glb = new string[] { ".glb" };
            private static readonly string[] FbxGlb = new string[] { ".fbx", ".glb" };
            private static readonly string[] Rigged = new string[] { ".fbx", ".glb", ".mp4" };
            private static readonly string[] Video = new string[] { ".mp4", ".png", ".jpg", ".jpeg", ".webp" };
            private static readonly string[] PreviewImg = new string[] { ".png", ".jpg", ".jpeg", ".webp" };

            public static readonly WorkflowEntry[] All = new WorkflowEntry[]
            {
                new WorkflowEntry("mm1", "MultisMaker core - MultisMaker1 (default)", Ply, true, true),
                new WorkflowEntry("b1", "B-family - B1", Ply, true, true),
                new WorkflowEntry("b2", "B-family - B2", Ply, true, true),
                new WorkflowEntry("b3", "B-family - B3", Ply, true, true),
                new WorkflowEntry("b4", "B-family - B4", Ply, true, true),
                new WorkflowEntry("b5", "B-family - B5", Ply, true, true),
                new WorkflowEntry("b6", "B-family - B6", Ply, true, true),
                new WorkflowEntry("b7", "B-family - B7", Ply, true, true),
                new WorkflowEntry("mm3", "MultisMaker variants - MultisMaker3", Ply, true, true),
                new WorkflowEntry("mm4", "MultisMaker variants - MultisMaker4", Ply, true, true),
                new WorkflowEntry("mm5", "MultisMaker variants - MultisMaker5", Ply, true, true),
                new WorkflowEntry("mm12", "MultisMaker variants - MultisMaker12", Ply, true, true),
                new WorkflowEntry("mm13", "MultisMaker variants - MultisMaker13", Ply, true, true),
                new WorkflowEntry("mm15", "MultisMaker variants - MultisMaker15", Ply, true, true),
                new WorkflowEntry("mm16", "MultisMaker variants - MultisMaker16", Ply, true, true),
                new WorkflowEntry("mm17", "MultisMaker variants - MultisMaker17", Ply, true, true),
                new WorkflowEntry("best", "MultisMaker variants - Best3DEver", PlyGlb, true, true),
                new WorkflowEntry("best2", "MultisMaker variants - Best3DEver Try2", PlyGlb, true, true),
                new WorkflowEntry("objgen", "MultisMaker variants - ObjectGenerator", Ply, true, true),
                new WorkflowEntry("triposr", "MultisMaker variants - TripoSR Moshu (GLB saver)", GlbPly, true, true),
                new WorkflowEntry("glbout", "MultisMaker variants - GlbOutput", GlbPly, true, true),
                new WorkflowEntry("odin", "MultisMaker variants - Odin", PlyGlb, true, true),
                new WorkflowEntry("vrak", "MultisMaker variants - VrakBiped", PlyGlb, true, true),
                new WorkflowEntry("helpv5", "MultisMaker variants - HelpHere V5", PlyGlb, true, true),
                new WorkflowEntry("helpv6", "MultisMaker variants - HelpHere V6", PlyGlb, true, true),
                new WorkflowEntry("fixhy", "Hy3D/Hunyuan - FixThis Hy3D (paint-over)", GlbPly, false, true),
                new WorkflowEntry("hunsplit", "Hy3D/Hunyuan - Hunyuan Split (paint-over)", GlbPly, false, true),
                new WorkflowEntry("hunrepaint", "Hy3D/Hunyuan - Hunyuan Repaint GLB (mesh+image)", Glb, false, true),
                new WorkflowEntry("splatunirig", "Rig/UniRig/Pixal - TripoSplat UniRig", Rigged, false, true),
                new WorkflowEntry("rig", "Rig/UniRig/Pixal - JarJar HumanRig", Glb, false, true),
                new WorkflowEntry("rig22", "Rig/UniRig/Pixal - JarJar HumanRig 22", Glb, false, true),
                new WorkflowEntry("rig22fast", "Rig/UniRig/Pixal - JarJar HumanRig 22 Faster", Glb, false, true),
                new WorkflowEntry("rigv5", "Rig/UniRig/Pixal - JarJar HumanRig V5", Glb, false, true),
                new WorkflowEntry("pipe2rig", "Rig/UniRig/Pixal - Pipeline Image-to-Rigged", Glb, false, true),
                new WorkflowEntry("unirig", "Rig/UniRig/Pixal - UniRig Humanoid (mesh input, frozen paths)", FbxGlb, false, false),
                new WorkflowEntry("spacepixal", "Rig/UniRig/Pixal - SpacePixal", Glb, false, true),
                new WorkflowEntry("pixal", "Rig/UniRig/Pixal - Pixal3D Example", Glb, false, true),
                new WorkflowEntry("parts", "PartSplitter - PartSplitter (folder input, frozen path)", PreviewImg, false, false),
                new WorkflowEntry("watertight", "PartSplitter - Watertight (folder input, frozen path)", PreviewImg, false, false),
                new WorkflowEntry("armor", "Utility - ArmorGen", PlyGlb, false, true),
                new WorkflowEntry("proof1", "Utility - ProofConcept1", PlyGlb, false, true),
                new WorkflowEntry("prooffast", "Utility - ProofConcept Fast", PlyGlb, false, true),
                new WorkflowEntry("splatvideo", "Utility - TripoSplat Video", Video, false, true),
                new WorkflowEntry("fix1prev", "Utility - FixThis1 Preview (loaded model, frozen path fallback)", PreviewImg, false, false),
                new WorkflowEntry("fix1frame", "Utility - FixThis1 Framed Preview (loaded model, frozen path fallback)", PreviewImg, false, false),
                new WorkflowEntry("faggh", "Utility - Faggh (GLB paint-over)", GlbPly, false, true),
                new WorkflowEntry("jobretex", "Utility - Job Retexture (GLB paint-over)", Glb, false, true),
                new WorkflowEntry("lookhere", "Utility - Lookhere TripoSplat (Klein edit + TripoSplat)", PlyGlb, false, true),
            };
        }

        private WorkflowEntry SelectedEntry()
        {
            try
            {
                if (_workflowCombo != null && _workflowCombo.SelectedIndex >= 0
                    && _workflowCombo.SelectedIndex < WorkflowEntries.All.Length)
                    return WorkflowEntries.All[_workflowCombo.SelectedIndex];
            }
            catch { }
            return WorkflowEntries.All[0];
        }

        private static bool IsImageExt(string ext)
        {
            return ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".webp" || ext == ".bmp";
        }

        private static bool IsVideoExt(string ext)
        {
            return ext == ".mp4" || ext == ".avi" || ext == ".mov" || ext == ".webm" || ext == ".mkv";
        }

        /// <summary>
        /// Export GLB mesh knobs. The dialog loads AppConfig.GlbExport and
        /// persists on OK, so edits survive while the checkbox is off.
        /// </summary>
        private void GlbOptionsButton_Click(object sender, EventArgs e)
        {
            try
            {
                using (var dlg = new GlbExportOptionsDialog())
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Settings != null)
                        Log("GLB export options saved: " + dlg.Settings.Reconstruction +
                            ", depth=" + dlg.Settings.PoissonDepth +
                            ", max_points=" + dlg.Settings.MaxPoints + ".");
                }
            }
            catch (Exception ex) { Log("GLB options failed: " + ex.Message); }
        }

        /// <summary>
        /// Snapshot of the persisted GLB settings for one queued run: edits in
        /// the Options dialog only affect later builds, never the graph being
        /// assembled. Never null.
        /// </summary>
        private static GlbExportSettings CloneGlbSettings()
        {
            try
            {
                GlbExportSettings s = AppConfig.Instance.GlbExport;
                if (s != null) return s.Clone().Validate();
            }
            catch { }
            return new GlbExportSettings();
        }

        /// <summary>
        /// Build the selected workflow: the per-variant equivalent of
        /// MultisMaker1Workflow.BuildBuiltIn. Core variants take the same
        /// prompt/seed/steps/numGaussians(image)/fluxSteps/flags shape;
        /// Extended builders take the mapped subset they declare (all
        /// optional, so unmapped slots keep frozen defaults - no file
        /// pickers: init image, loaded model, or frozen paths only).
        /// </summary>
        /// <param name="exportGlb">Also inject a textured GLB stage
        /// (JarJarSplatToMesh + texture bake) after the splat file node.</param>
        /// <param name="glbFileName">Server-side GLB base name, no extension
        /// (see GlbExportPatch.ExpectedFileName). Ignored when null.</param>
        /// <param name="glbSettings">Mesh knobs for the GLB stage (from
        /// AppConfig.GlbExport, cloned). Null = GlbExportSettings defaults.</param>
        private SelectedBuild BuildSelectedWorkflow(string prompt, long seed, string initServer,
            int steps, int fluxSteps, bool fluxOnly, bool skipFlux,
            bool exportGlb = false, string glbFileName = null,
            GlbExportSettings glbSettings = null)
        {
            WorkflowEntry entry = SelectedEntry();
            if (seed < 0)
            {
                var rnd = new Random();
                seed = ((long)(uint)rnd.Next() << 32) | (long)(uint)rnd.Next();
                if (seed < 0) seed = -seed;
            }
            if (steps < 1) steps = 20;
            if (fluxSteps < 1) fluxSteps = 4;
            string img = initServer ?? string.Empty;
            string json = null;
            string note = entry.Key;
            switch (entry.Key)
            {
                case "mm1":
                    return BuildMm1(prompt, seed, img, steps, fluxSteps, fluxOnly, skipFlux,
                        exportGlb, glbFileName, entry, glbSettings);
                case "b1": json = B1Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "b2": json = B2Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "b3": json = B3Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "b4": json = B4Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "b5": json = B5Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "b6": json = B6Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "b7": json = B7Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "mm3": json = MultisMaker3Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "mm4": json = MultisMaker4Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "mm5": json = MultisMaker5Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "mm12": json = MultisMaker12Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "mm13": json = MultisMaker13Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "mm15": json = MultisMaker15Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "mm16": json = MultisMaker16Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "mm17": json = MultisMaker17Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "best": json = Best3DEverWorkflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "best2": json = Best3DEverTry2Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "objgen": json = ObjectGeneratorWorkflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "triposr": json = TripoSRMoshuWorkflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "glbout": json = GlbOutputWorkflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "odin": json = OdinWorkflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "vrak": json = VrakBipedWorkflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "helpv5": json = HelpHereV5Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "helpv6": json = HelpHereV6Workflow.CreateWorkflow(prompt, seed, steps, inputImageFilename: img, fluxSteps: fluxSteps, fluxOnly: fluxOnly, skipFlux: skipFlux); break;
                case "armor": json = ArmorGenWorkflow.CreateWorkflow(seed: seed, steps: steps, fluxSteps: fluxSteps, inputImage: img, prompt: prompt); break;
                case "fixhy": json = FixThisHy3DWorkflow.CreateWorkflow(seed: seed, splatSeed: seed, steps: steps, inputImage: img, repaintImage: img); break;
                case "hunsplit": json = HunyuanSpliktWorkflow.CreateWorkflow(seed: seed, splatSeed: seed, steps: steps, inputImage: img, repaintImage: img); break;
                case "hunrepaint": json = HunyuanRepaintGlbWorkflow.CreateWorkflow(seed: seed, steps: steps, inputImage: img); break;
                case "parts": json = PartSplitterWorkflow.CreateWorkflow(seed: seed); break;
                case "watertight": json = WatertightWorkflow.CreateWorkflow(seed: seed); break;
                case "fix1prev": json = FixThis1PreviewWorkflow.CreateWorkflow(inputPly: LoadedPlyForServer()); break;
                case "fix1frame": json = FixThis1FramedPreviewWorkflow.CreateWorkflow(inputPly: LoadedPlyForServer()); break;
                case "proof1": json = ProofConcept1Workflow.CreateWorkflow(seed: seed, steps: steps, inputImage: img); break;
                case "prooffast": json = ProofConceptFastWorkflow.CreateWorkflow(seed: seed, steps: steps, inputImage: img); break;
                case "splatvideo": json = TripoSplatVideoWorkflow.CreateWorkflow(seed: seed, steps: steps, inputImage: img); break;
                case "splatunirig": json = TripoSplatUniRigWorkflow.CreateWorkflow(seed: seed, steps: steps, inputImage: img); break;
                case "pixal": json = Pixal3DExampleWorkflow.CreateWorkflow(seed: seed, steps: steps, inputImage: img); break;
                case "faggh": json = FagghWorkflow.CreateWorkflow(seed: seed, steps: steps, inputImage: img, retextureImage: img); break;
                case "rig": json = JarJarHumanRigWorkflow.CreateWorkflow(seed: seed, steps: steps, fluxSteps: fluxSteps, inputImage: img, prompt: prompt); break;
                case "rig22": json = JarJarHumanRig22Workflow.CreateWorkflow(seed: seed, steps: steps, inputImage: img); break;
                case "rig22fast": json = JarJarHumanRig22FasterWorkflow.CreateWorkflow(seed: seed, steps: steps, fluxSteps: fluxSteps, inputImage: img, prompt: prompt); break;
                case "rigv5": json = JarJarHumanRigV5Workflow.CreateWorkflow(seed: seed, steps: steps, inputImage: img, prompt: prompt); break;
                case "pipe2rig": json = PipelineImageToRiggedWorkflow.CreateWorkflow(seed: seed, steps: steps, fluxSteps: fluxSteps, inputImage: img, prompt: prompt); break;
                case "unirig": json = UniRigHumanoidWorkflow.CreateWorkflow(); break;
                case "spacepixal": json = SpacePixalWorkflow.CreateWorkflow(seed: seed, steps: steps, inputImage: img); break;
                case "jobretex": json = JobRetextureWorkflow.CreateWorkflow(inputImage: img); break;
                case "lookhere": json = LookhereTripoSplatWorkflow.CreateWorkflow(prompt, img, seed, steps); break;
                default:
                    return BuildMm1(prompt, seed, img, steps, fluxSteps, fluxOnly, skipFlux,
                        exportGlb, glbFileName, entry, glbSettings);
            }
            // Non-mm1 variant graphs: inject the GLB node pair when asked
            // (no-op for graphs without SplatToFile3D). Flux-only runs have
            // no splat stage, so the option never touches them. The live
            // JarJarSplatToMesh understands all settings widgets, so the
            // poisson gate is open here (older-install callers still get the
            // default omission via the plain Append overload).
            if (json != null && exportGlb && !fluxOnly && !string.IsNullOrEmpty(glbFileName))
                json = GlbExportPatch.Append(json, glbFileName, glbSettings,
                    includePoissonMaxFaces: true);
            if (entry.IsCore)
                note = entry.Key + (fluxOnly ? " flux-only" : skipFlux ? " no-flux (init feeds Tripo directly)" : " full (flux+tripo)");
            else if (fluxOnly || skipFlux)
                note = entry.Key + " (ignores 2D-only/no-flux flags: its frozen graph runs as-is)";
            else
                note = entry.Key + " (frozen graph)";
            return new SelectedBuild { PromptJson = json, Seed = seed, FormatNote = note, Entry = entry };
        }

        /// <summary>
        /// mm1 (and unknown-key fallback) builder. Without a GLB request this
        /// is exactly the old MultisMaker1Workflow.BuildBuiltIn call, so the
        /// plain PLY flow is untouched. With one, the graph is built through
        /// BuiltIn3DWorkflow.CreateWorkflow directly because BuildBuiltIn does
        /// not surface the export parameters (same seed/steps/gaussian
        /// defaults, so the resulting graph is otherwise identical).
        /// </summary>
        private SelectedBuild BuildMm1(string prompt, long seed, string img, int steps,
            int fluxSteps, bool fluxOnly, bool skipFlux, bool exportGlb, string glbFileName,
            WorkflowEntry entry, GlbExportSettings glbSettings = null)
        {
            bool wantGlb = exportGlb && !fluxOnly && !string.IsNullOrEmpty(glbFileName);
            if (!wantGlb)
            {
                var b = MultisMaker1Workflow.BuildBuiltIn(prompt, seed, img, steps, fluxSteps, fluxOnly, skipFlux);
                return new SelectedBuild { PromptJson = b.PromptJson, Seed = b.Seed, FormatNote = b.FormatNote, Entry = entry };
            }
            string json = BuiltIn3DWorkflow.CreateWorkflow(
                prompt, seed, steps, BuiltIn3DWorkflow.DEFAULT_NUM_GAUSSIANS, img,
                fluxSteps, fluxOnly, skipFlux,
                exportGlb: true, glbFileName: glbFileName,
                includePoissonMaxFaces: true, glbSettings: glbSettings);
            string note = fluxOnly ? "built-in flux-only"
                : skipFlux ? "built-in no-flux (init feeds Tripo directly)"
                : "built-in full (flux+tripo)";
            return new SelectedBuild
            {
                PromptJson = json,
                Seed = seed,
                FormatNote = note + " + GLB export",
                Entry = entry
            };
        }

        /// <summary>
        /// Server-side source for the PLY-preview utilities: the loaded model
        /// when one is open (a local ComfyUI reads the same disk), else the
        /// builder's frozen default path. No file picker involved.
        /// </summary>
        private string LoadedPlyForServer()
        {
            try
            {
                if (!string.IsNullOrEmpty(_plyPath) && File.Exists(_plyPath))
                    return _plyPath;
            }
            catch { }
            return null;
        }

        #endregion
        private async Task RunFluxOnly(string prompt, long seed, string initLocal, int fluxSteps, CancellationToken token)
        {
            try
            {
                WorkflowEntry fluxEntry = SelectedEntry();
                string initServer = string.Empty;
                if (fluxEntry.UsesInit)
                    initServer = await UploadInitAsync(initLocal, token);
                else
                    Log("Workflow '" + fluxEntry.Key + "' takes no init image (frozen inputs).");

                SetStatus("Building workflow (" + fluxEntry.Key + ")...", HolographicTheme.BlueAccent);
                // The 2D-only graph has no SplatToFile3D, so the builder
                // ignores this GLB request (fluxOnly guard inside). Read the
                // checkbox here for symmetry with RunPipeline.
                bool exportGlb = exportGlbCheckBox != null && exportGlbCheckBox.Checked;
                string glbName = exportGlb ? "mm_glb_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") : null;
                SelectedBuild built = BuildSelectedWorkflow(prompt, seed, initServer, 20, fluxSteps, true, false,
                    exportGlb, glbName, CloneGlbSettings());
                Log("Graph (" + built.FormatNote + "), seed=" + built.Seed + ".");

                SetStatus("Queueing on ComfyUI...", HolographicTheme.BlueAccent);
                string promptId = await _comfy.QueuePrompt(built.PromptJson, Guid.NewGuid().ToString());
                if (string.IsNullOrEmpty(promptId)) throw new Exception("Server did not return a prompt_id.");
                Log("Queued, prompt_id=" + promptId + ".");

                string[] imgExts = new string[] { ".png", ".jpg", ".jpeg", ".webp" };
                // Core graphs emit images here; rig/video/utility graphs emit
                // their own kinds first, images as fallback.
                var scanList = new List<string>(built.Entry.OutputExts);
                foreach (string e in imgExts)
                    if (!scanList.Contains(e)) scanList.Add(e);
                string[] scanExts = scanList.ToArray();
                ComfyUIClient.OutputImage found = null;
                var start = DateTime.Now;
                int unseenStreak = 0;
                while (!token.IsCancellationRequested)
                {
                    var queue = await _comfy.GetQueue();
                    string hist = await _comfy.GetHistoryJson(promptId);
                    bool hasEntry = hist.Contains(promptId);

                    var files = ComfyUIClient.ScanHistoryForFiles(hist, scanExts);
                    if (files.Count > 0) { found = files[0]; break; }

                    if (hasEntry && (hist.Contains("\"completed\":false") || hist.Contains("\"completed\": false")))
                        throw new Exception("ComfyUI execution failed. See server log for node errors.");

                    bool inQueue = queue.Running.Contains(promptId) || queue.Pending.Contains(promptId);
                    var elapsed = DateTime.Now - start;
                    if (hasEntry || inQueue)
                    {
                        unseenStreak = 0;
                        SetStatus(string.Format("Rendering 2D... {0:mm\\:ss} elapsed", elapsed), HolographicTheme.BlueAccent);
                    }
                    else
                    {
                        unseenStreak++;
                        SetStatus(string.Format("Waiting for server... {0:mm\\:ss}", elapsed), HolographicTheme.BlueAccent);
                        if (elapsed.TotalSeconds > 20 && unseenStreak >= 3)
                            throw new Exception("Prompt vanished from the server queue and history (likely restarted).");
                    }
                    if (elapsed.TotalMinutes > 10) throw new Exception("Timed out waiting for the 2D image.");
                    await Task.Delay(2000, token);
                }
                token.ThrowIfCancellationRequested();
                if (found == null) { SetStatus("Cancelled.", Color.Orange); return; }

                SetStatus("Downloading result...", HolographicTheme.BlueAccent);
                byte[] bytes = await _comfy.DownloadFile(found);
                if (bytes == null || bytes.Length == 0) throw new Exception("Downloaded file is empty.");
                string foundExt = string.Empty;
                try { foundExt = Path.GetExtension(found.Filename); }
                catch { }
                if (foundExt == null) foundExt = string.Empty;
                foundExt = foundExt.ToLowerInvariant();
                if (!IsImageExt(foundExt))
                {
                    // Non-2D graph (rig/video/preview): keep the file, but it
                    // is not a 2D init image, so nothing stages or chains.
                    string auxDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MeesaMultisMaker", "3D");
                    Directory.CreateDirectory(auxDir);
                    if (foundExt.Length == 0) foundExt = ".bin";
                    string auxPath = Path.Combine(auxDir, string.Format("mm_aux_{0:yyyyMMdd_HHmmss}{1}", DateTime.Now, foundExt));
                    File.WriteAllBytes(auxPath, bytes);
                    Log("Run produced " + found.Filename + " (not an image): saved to " + auxPath + ". Not staged as init.");
                    _chain3D = false;
                    _chainNeedsLoop = false;
                    SetStatus("Done.", Color.Green);
                    return;
                }
                string path = Path.Combine(Path.GetTempPath(), "mm_flux_init.png");
                File.WriteAllBytes(path, bytes);
                double mean;
                if (IsBlankImage(path, out mean))
                    throw new Exception("Flux returned a blank (black) image (mean brightness " +
                        mean.ToString("0.0") + "). Not staging it — Tripo would fail with 'mask is empty'. Try again or adjust the prompt.");
                SafeInvoke(() =>
                {
                    initImageTextBox.Text = path;
                    RefreshInitPreview();
                });
                Log("Init image ready: " + path + " (staged for the next Generate).");
                // Chain into Generate 3D (flags stay set; the chained call
                // consumes them). A loop-gated chain dies here if Loop was
                // unchecked mid-2D; a manual 2D-first kickoff always chains.
                bool chain = _chain3D;
                if (chain && _chainNeedsLoop)
                {
                    bool loop = false;
                    try { loop = loopCheckBox != null && loopCheckBox.Checked; }
                    catch { }
                    if (!loop)
                    {
                        chain = false;
                        _chain3D = false;
                        _chainNeedsLoop = false;
                    }
                }
                if (chain)
                {
                    Log("Fresh 2D staged, starting 3D...");
                    SetStatus("Done.", Color.Green);
                    SafeInvoke(() => GenerateButton_Click(generateButton, EventArgs.Empty));
                }
                else SetStatus("Done.", Color.Green);
            }
            catch (OperationCanceledException) { _chain3D = false; _chainNeedsLoop = false; SetStatus("Cancelled.", Color.Orange); Log("Cancelled by user."); }
            catch (Exception ex) { _chain3D = false; _chainNeedsLoop = false; SetStatus("Error: " + ex.Message, Color.Red); Log("ERROR: " + ex.Message); }
            finally
            {
                // NOTE: on a chained 3D the buttons flicker back on here and
                // GenerateButton_Click (already queued via BeginInvoke)
                // re-disables them with its own run state. Harmless.
                SafeInvoke(() =>
                {
                    generateButton.Enabled = true;
                    if (genInitButton != null) genInitButton.Enabled = true;
                    if (exportGlbCheckBox != null) exportGlbCheckBox.Enabled = true;
                    cancelButton.Enabled = false;
                    progressBar.Style = ProgressBarStyle.Blocks;
                    progressBar.Visible = false;
                });
                var cts = _cts;
                _cts = null;
                if (cts != null) cts.Dispose();
            }
        }

        private async Task RunPipeline(string prompt, long seed, string initLocal, int steps, int fluxSteps, CancellationToken token)
        {
            bool succeeded = false;
            bool cancelled = false;
            try
            {
                WorkflowEntry entry = SelectedEntry();
                string initServer = string.Empty;
                if (entry.UsesInit)
                {
                    // Belt and suspenders (the button normally routes empty init
                    // via the 2D half first): never queue a 3D the server is
                    // guaranteed to fail with "mask is empty".
                    if (string.IsNullOrEmpty(initLocal) || !File.Exists(initLocal))
                        throw new Exception("No init image staged. Generate a 2D image first — Generate 3D needs one to start from.");
                    double initMean;
                    if (IsBlankImage(initLocal, out initMean))
                        throw new Exception("Init image '" + Path.GetFileName(initLocal) + "' is blank (mean brightness " +
                            initMean.ToString("0.0") + "). Tripo needs foreground pixels — generate or pick a real 2D first.");
                    initServer = await UploadInitAsync(initLocal, token);
                }
                else
                {
                    Log("Workflow '" + entry.Key + "' takes no init image (frozen inputs).");
                }

                SetStatus("Building workflow (" + entry.Key + ")...", HolographicTheme.BlueAccent);
                // No-flux 3D for core graphs: the staged init image feeds Tripo
                // directly. The 2D stage lives on "Generate Init Image" now.
                // Extended graphs ignore the no-flux flag (frozen graph as-is).
                bool exportGlb = exportGlbCheckBox != null && exportGlbCheckBox.Checked;
                string glbName = exportGlb ? "mm_glb_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") : null;
                // Resolve where the SERVER writes the GLB once per run:
                // "./output" is relative to the ComfyUI process CWD, which
                // /view does not serve, so the node gets the absolute output
                // folder and the GLB is fetched back as subfolder "3d".
                GlbExportSettings glbSettings = exportGlb ? CloneGlbSettings() : null;
                string glbSubfolder = string.Empty;
                if (exportGlb)
                {
                    string glbOutputDir = await ResolveServerOutputDirAsync(token);
                    if (!string.IsNullOrEmpty(glbOutputDir))
                    {
                        glbSettings.OutputFolder = glbOutputDir + "/3d";
                        glbSubfolder = "3d";
                        Log("GLB export: server folder " + glbSettings.OutputFolder +
                            " (/view subfolder '3d').");
                    }
                    else
                    {
                        // Keep the legacy relative path AND the legacy /view
                        // lookup so an unresolved server behaves as before.
                        glbSettings.OutputFolder = "";
                    }
                    if (glbSettings.BallPointsClamped)
                        Log("GLB export: ball pivoting clamped max_points to 120000 so the server stays responsive.");
                }
                SelectedBuild built = BuildSelectedWorkflow(prompt, seed, initServer, steps, fluxSteps, false, true,
                    exportGlb, glbName, glbSettings);
                // Append/mm1 both no-op when the graph has no SplatToFile3D
                // (video/preview utilities), so only poll for a GLB when one
                // was actually hooked up.
                bool glbExpected = exportGlb && !string.IsNullOrEmpty(glbName) &&
                    built.PromptJson != null &&
                    built.PromptJson.IndexOf("SplatToFile3D", StringComparison.Ordinal) >= 0;
                Log("KSampler steps=" + steps + ".");
                Log("Workflow " + built.FormatNote + ": prompt JSON " + built.PromptJson.Length + " chars, seed=" + built.Seed + ".");
                // Never overwrite the seed box: a "-1" there must stay "-1"
                // so the next run randomizes again. The used seed is in the
                // log above for anyone wanting to reproduce this run.

                SetStatus("Queueing on ComfyUI...", HolographicTheme.BlueAccent);
                // Live preview socket must be connected BEFORE queueing, with
                // the same client id, or the server sends "executed"
                // thumbnails nowhere. Best-effort: failures just mean no
                // live corner image (history fallback still applies).
                string clientId = Guid.NewGuid().ToString();
                ThreeD.ComfyPreviewSocket previewSocket = null;
                string[] runIdBox = new string[1]; // set once queue returns
                try
                {
                    previewSocket = new ThreeD.ComfyPreviewSocket();
                    previewSocket.PreviewReady += delegate (ThreeD.ComfyPreviewSocket.PreviewEvent ev)
                    {
                        try
                        {
                            string wantId = runIdBox[0];
                            if (ev == null || string.IsNullOrEmpty(wantId) ||
                                !string.Equals(ev.PromptId, wantId, StringComparison.Ordinal)) return;
                            if (string.IsNullOrEmpty(ev.Filename)) return;
                            if (string.Equals(ev.Filename, _shownRef, StringComparison.OrdinalIgnoreCase)) return;
                            _shownRef = ev.Filename;
                            var req = new ComfyUIClient.OutputImage
                            {
                                Filename = ev.Filename,
                                Subfolder = ev.Subfolder ?? string.Empty,
                                Type = string.IsNullOrEmpty(ev.Type) ? "output" : ev.Type
                            };
                            Task.Run(async () =>
                            {
                                try
                                {
                                    byte[] ibytes = await _comfy.DownloadFile(req);
                                    if (ibytes == null || ibytes.Length == 0) return;
                                    using (var ms = new MemoryStream(ibytes))
                                    {
                                        Bitmap refBmp = new Bitmap(ms);
                                        SafeInvoke(() => ShowRefImage(refBmp));
                                    }
                                }
                                catch { }
                            });
                        }
                        catch { }
                    };
                    await previewSocket.ConnectAsync(comfyUrlTextBox.Text.Trim(), clientId, token);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("Preview socket unavailable: " + ex.Message);
                    try { if (previewSocket != null) previewSocket.Dispose(); } catch { }
                    previewSocket = null;
                }
                string promptId = await _comfy.QueuePrompt(built.PromptJson, clientId);
                runIdBox[0] = promptId;
                // Socket lives until the run ends; closed in the outer finally.
                _activePreviewSocket = previewSocket;
                previewSocket = null;
                if (string.IsNullOrEmpty(promptId)) throw new Exception("Server did not return a prompt_id.");
                Log("Queued, prompt_id=" + promptId + ". Waiting for output (this takes minutes)...");

                var start = DateTime.Now;
                string foundName = null;
                ComfyUIClient.OutputImage found = null;
                int unseenStreak = 0; // polls where id is in neither queue nor history
                string lastState = string.Empty;
                while (!token.IsCancellationRequested)
                {
                    var queue = await _comfy.GetQueue();
                    string hist = await _comfy.GetHistoryJson(promptId);
                    bool hasEntry = hist.Contains(promptId);

                    // Per-workflow outputs, first extension with hits wins
                    // (.ply for core, .glb/.fbx for rig/paint-over, .mp4 for
                    // video, .png for part/preview utilities).
                    foreach (string oe in built.Entry.OutputExts)
                    {
                        var hits = ComfyUIClient.ScanHistoryForFiles(hist, new string[] { oe });
                        if (hits.Count > 0) { found = hits[0]; break; }
                    }
                    if (found != null) break;

                    // Show the Flux reference image (preview nodes) live in
                    // the viewport corner while the 3D bakes.
                    try
                    {
                        var imgs = ComfyUIClient.ScanHistoryForFiles(hist,
                            new string[] { ".png", ".jpg", ".jpeg", ".webp" });
                        if (imgs.Count > 0)
                        {
                            var latest = imgs[imgs.Count - 1];
                            if (!string.Equals(latest.Filename, _shownRef, StringComparison.OrdinalIgnoreCase))
                            {
                                _shownRef = latest.Filename;
                                byte[] ibytes = await _comfy.DownloadFile(latest);
                                if (ibytes != null && ibytes.Length > 0)
                                {
                                    using (var ms = new MemoryStream(ibytes))
                                    {
                                        Bitmap refBmp = new Bitmap(ms);
                                        SafeInvoke(() => ShowRefImage(refBmp));
                                    }
                                }
                            }
                        }
                    }
                    catch { }

                    // Failed server-side? History entry exists but completed=false.
                    if (hasEntry && (hist.Contains("\"completed\":false") || hist.Contains("\"completed\": false")))
                    {
                        string why = "execution failed";
                        int ei = hist.IndexOf("exception_message");
                        if (ei >= 0) why = hist.Substring(ei, Math.Min(300, hist.Length - ei));
                        throw new Exception("ComfyUI " + why + ". See server log for node errors.");
                    }

                    bool inQueue = queue.Running.Contains(promptId) || queue.Pending.Contains(promptId);
                    var elapsed = DateTime.Now - start;
                    if (hasEntry || inQueue)
                    {
                        unseenStreak = 0;
                        string state;
                        if (queue.Running.Contains(promptId)) state = "Running";
                        else if (queue.Pending.Contains(promptId))
                        {
                            int pos = queue.Pending.IndexOf(promptId) + 1;
                            state = "Queued (#" + pos + " of " + queue.Pending.Count + ")";
                        }
                        else state = "Finishing";
                        if (state != lastState) { Log("Server state: " + state + "."); lastState = state; }
                        SetStatus(string.Format("{0}... {1:mm\\:ss} elapsed", state, elapsed), HolographicTheme.BlueAccent);
                    }
                    else
                    {
                        // Accepted prompts live in queue or history. In neither
                        // (after a grace period) means the server dropped it,
                        // almost always a server restart wiping both stores.
                        unseenStreak++;
                        SetStatus(string.Format("Waiting for server to pick up... {0:mm\\:ss}", elapsed), HolographicTheme.BlueAccent);
                        if (elapsed.TotalSeconds > 20 && unseenStreak >= 3)
                            throw new Exception("Prompt " + promptId + " vanished from the server queue and history. " +
                                "The ComfyUI server most likely restarted (queue + history are in-memory). " +
                                "Re-queue with Generate; do not restart the server mid-run.");
                    }

                    if (elapsed.TotalMinutes > 30) throw new Exception("Timed out waiting for output after 30 min.");
                    await Task.Delay(2000, token);
                }
                token.ThrowIfCancellationRequested();
                if (found == null) { SetStatus("Cancelled.", Color.Orange); return; }
                foundName = found.Filename;
                Log("Got output: " + foundName + " (subfolder='" + found.Subfolder + "', type='" + found.Type + "').");

                string foundExt = string.Empty;
                try { foundExt = Path.GetExtension(foundName); }
                catch { }
                if (foundExt == null) foundExt = string.Empty;
                foundExt = foundExt.ToLowerInvariant();
                if (foundExt.Length == 0) foundExt = ".ply";

                SetStatus("Downloading " + foundExt + "...", HolographicTheme.BlueAccent);
                byte[] plyBytes = await _comfy.DownloadFile(found);
                if (plyBytes == null || plyBytes.Length == 0) throw new Exception("Downloaded " + foundExt + " is empty.");
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MeesaMultisMaker", "3D");
                Directory.CreateDirectory(dir);
                string safe = string.Format("multismaker_{0:yyyyMMdd_HHmmss}{1}", DateTime.Now, foundExt);
                string localPath = Path.Combine(dir, safe);
                File.WriteAllBytes(localPath, plyBytes);
                Log(string.Format("Saved {0:0.0} MB to {1}", plyBytes.Length / 1048576.0, localPath));
                // Verify before handing to the UI thread: AV quarantine,
                // OneDrive on-demand sync, or a full/locked disk can
                // otherwise surface later as a bare FileNotFound ("file is
                // introuvable") with no useful context.
                bool savedOk = false;
                try
                {
                    for (int retry = 0; retry < 3 && !savedOk; retry++)
                    {
                        if (retry > 0)
                        {
                            try { await Task.Delay(250, token); }
                            catch { }
                        }
                        try { savedOk = File.Exists(localPath) && new FileInfo(localPath).Length == plyBytes.Length; }
                        catch { savedOk = false; }
                    }
                }
                catch { savedOk = false; }
                if (!savedOk)
                    throw new Exception(string.Format(
                        "Wrote {0} bytes to '{1}' but the file is not readable there. " +
                        "Check antivirus quarantine, OneDrive sync, disk space and folder permissions.",
                        plyBytes.Length, localPath));

                if (IsVideoExt(foundExt))
                {
                    // Rig turntables / TripoSplat video: not loadable, kept as file.
                    Log("Video output saved (not loaded as a model): " + localPath);
                    SafeInvoke(() => HideRef());
                }
                else if (IsImageExt(foundExt))
                {
                    // Part/preview utilities: show the result in the corner.
                    SafeInvoke(() =>
                    {
                        try
                        {
                            using (var ms = new MemoryStream(plyBytes))
                            {
                                Bitmap prevBmp = new Bitmap(ms);
                                ShowRefImage(prevBmp);
                            }
                            Log("Preview output saved: " + localPath + " (shown in the viewport corner).");
                        }
                        catch (Exception ex) { Log("Preview show failed: " + ex.Message); }
                    });
                }
                else
                {
                    SafeInvoke(() =>
                    {
                        try { LoadModel(localPath); HideRef(); }
                        catch (Exception ex) { Log("Load failed: " + ex.Message); SetStatus("Load failed.", Color.Red); }
                    });
                }

                // Optional extra deliverable: the injected JarJarSplatToMesh
                // node bakes after SplatToFile3D, so the GLB can land after
                // the PLY. Best-effort only: a missing/slow GLB must never
                // turn the already-saved PLY into a failed run.
                if (glbExpected)
                {
                    try { await TryFetchGlbAsync(glbName, promptId, glbSubfolder, token); }
                    catch (OperationCanceledException) { Log("GLB export cancelled; the PLY result is saved."); }
                    catch (Exception ex) { Log("GLB export failed (non-fatal, PLY is saved): " + ex.Message); }
                }

                SetStatus("Done.", Color.Green);
                succeeded = true;
            }
            catch (OperationCanceledException) { cancelled = true; SetStatus("Cancelled.", Color.Orange); Log("Cancelled by user."); HideRef(); }
            catch (Exception ex) { SetStatus("Error: " + ex.Message, Color.Red); Log("ERROR: " + ex.Message); HideRef(); }
            finally
            {
                SafeInvoke(() =>
                {
                    generateButton.Enabled = true;
                    if (exportGlbCheckBox != null) exportGlbCheckBox.Enabled = true;
                    cancelButton.Enabled = false;
                    progressBar.Style = ProgressBarStyle.Blocks;
                    progressBar.Visible = false;
                });
                var cts = _cts;
                _cts = null;
                if (cts != null) cts.Dispose();
                var sock = _activePreviewSocket;
                _activePreviewSocket = null;
                if (sock != null)
                {
                    try { sock.Dispose(); }
                    catch { }
                }
            }

            // Loop mode: one clean run finished -> resubmit immediately.
            // Anything else (cancel, error, unchecked, closing) ends the loop.
            // NOTE: checks `cancelled`, never token (its source is disposed).
            if (succeeded && !cancelled)
            {
                bool loop = false;
                try { loop = loopCheckBox != null && loopCheckBox.Checked; }
                catch { }
                if (loop)
                {
                    bool newPrompt = false;
                    try { newPrompt = loopRandomPromptCheckBox != null && loopRandomPromptCheckBox.Checked; }
                    catch { }
                    // Random-prompt loop: dream up next iteration's prompt
                    // first (synchronously installed, so the queued run
                    // reads it). A failed idea stops the loop.
                    if (newPrompt)
                    {
                        Log("Loop with random prompt: dreaming up the next idea...");
                        SetStatus("Dreaming up a prompt…", HolographicTheme.BlueAccent);
                        string idea = null;
                        try
                        {
                            if (_llmCts != null) { try { _llmCts.Cancel(); } catch { } }
                            _llmCts = new CancellationTokenSource();
                            idea = await GenerateRandomPromptAsync(_llmCts.Token);
                        }
                        catch (OperationCanceledException) { idea = null; }
                        catch (Exception ex)
                        {
                            Log("Loop random prompt failed: " + ex.Message);
                            idea = null;
                        }
                        try { loop = loopCheckBox != null && loopCheckBox.Checked; }
                        catch { loop = false; }
                        if (!loop) return;
                        if (string.IsNullOrEmpty(idea))
                        {
                            Log("Loop with random prompt gave nothing usable; loop stopped.");
                            SetStatus("LLM gave nothing usable.", Color.Orange);
                            return;
                        }
                        try
                        {
                            Invoke(new Action(() =>
                            {
                                promptTextBox.Text = idea;
                                promptTextBox.SelectionStart = promptTextBox.Text.Length;
                                promptTextBox.SelectionLength = 0;
                            }));
                        }
                        catch { return; }
                        Log("Loop random prompt: " + idea);
                    }
                    // Resubmit through Generate: it routes fresh-image loop
                    // iterations (and empty-init kickoffs) via the 2D half
                    // first, everything else straight to 3D. No pause:
                    // ComfyUI queues the next run the moment this one
                    // releases the GPU.
                    Log("Loop: starting next run (uncheck Loop or Cancel to stop)...");
                    if (loop)
                        SafeInvoke(() => GenerateButton_Click(generateButton, EventArgs.Empty));
                }
            }
        }

        /// <summary>
        /// Best-effort fetch of the textured GLB that the mm1 builder /
        /// GlbExportPatch appended to this run's graph. The PLY is the
        /// primary deliverable: every failure here is logged and swallowed
        /// (the caller keeps the run as a success). Returns the saved local
        /// path, or null.
        /// </summary>
        /// <param name="subfolder">"3d" when the run wrote the GLB to the
        /// resolved server output folder; empty keeps the legacy /view root
        /// lookup (old "./output" graphs).</param>
        private async Task<string> TryFetchGlbAsync(string glbName, string promptId,
            string subfolder, CancellationToken token)
        {
            string serverName = GlbExportPatch.ExpectedFileName(glbName);
            var req = new ComfyUIClient.OutputImage
            {
                Filename = serverName,
                Subfolder = subfolder ?? string.Empty,
                Type = "output"
            };
            var start = DateTime.Now;
            bool promptDone = false;
            byte[] bytes = null;
            // JarJarSplatToMesh (Poisson + texture bake) runs after
            // SplatToFile3D, so the file can appear well after the PLY.
            // Poll /view, but stop as soon as the whole prompt is finished
            // (history "completed": true) so a missing node never stalls us.
            while (!token.IsCancellationRequested)
            {
                try { bytes = await _comfy.DownloadFile(req); }
                catch { bytes = null; }
                if (bytes != null && bytes.Length > 0) break;
                if (promptDone) break;
                if ((DateTime.Now - start).TotalMinutes > 5) break;
                try { await Task.Delay(2000, token); }
                catch (OperationCanceledException) { return null; }
                try
                {
                    string hist = await _comfy.GetHistoryJson(promptId);
                    promptDone = !string.IsNullOrEmpty(hist) &&
                        (hist.Contains("\"completed\":true") || hist.Contains("\"completed\": true"));
                }
                catch { }
            }

            if (bytes == null || bytes.Length == 0)
            {
                if (token.IsCancellationRequested)
                {
                    Log("GLB export cancelled; the PLY result is saved.");
                    return null;
                }
                string baseUrl = string.Empty;
                try { if (comfyUrlTextBox != null) baseUrl = comfyUrlTextBox.Text.Trim().TrimEnd('/'); }
                catch { }
                Log("GLB export: server never returned '" + serverName + "' after " +
                    ((int)(DateTime.Now - start).TotalSeconds) + "s. The PLY run succeeded. " +
                    "The GLB node writes into the ComfyUI output folder on the server" +
                    (string.IsNullOrEmpty(subfolder)
                        ? string.Empty
                        : " (subfolder '" + subfolder + "'; the folder resolution may be wrong)") +
                    (baseUrl.Length > 0 ? " [" + baseUrl + "]" : string.Empty) +
                    "; if it is missing there, the server likely runs an older node pack that ignores the GLB fields (the file name may also differ).");
                return null;
            }

            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "MeesaMultisMaker", "3D");
                Directory.CreateDirectory(dir);
                string localPath = Path.Combine(dir,
                    string.Format("multismaker_{0:yyyyMMdd_HHmmss}.glb", DateTime.Now));
                File.WriteAllBytes(localPath, bytes);
                if (!File.Exists(localPath))
                    throw new IOException("file is not readable after writing: " + localPath);
                Log(string.Format("Saved GLB {0:0.0} MB to {1}", bytes.Length / 1048576.0, localPath));
                SafeInvoke(() =>
                {
                    try
                    {
                        LoadModel(localPath);
                        HideRef();
                        Log("GLB loaded in the viewport (textured mesh).");
                    }
                    catch (Exception ex)
                    {
                        Log("GLB load failed: " + ex.Message +
                            " (the .glb file is saved and can be opened via Open local 3D model).");
                    }
                });
                return localPath;
            }
            catch (Exception ex)
            {
                Log("GLB export: downloading succeeded but saving failed (non-fatal): " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Absolute server-side folder that /view serves as the output root,
        /// forward-slashed, or "" when unknown. Resolution order:
        /// (1) AppConfig.ComfyUIOutputDir when it exists;
        /// (2) a local ComfyUI install found by ComfySamInstaller
        ///     (root + "output", verified);
        /// (3) the running server's /internal/folder_paths (any reported path
        ///     whose last segment is "output").
        /// The GLB is written to &lt;dir&gt;/3d, fetched back as subfolder "3d".
        /// </summary>
        private async Task<string> ResolveServerOutputDirAsync(CancellationToken token)
        {
            try
            {
                string cfg = AppConfig.Instance.ComfyUIOutputDir;
                if (!string.IsNullOrWhiteSpace(cfg))
                {
                    string dir = cfg.Trim().TrimEnd('\\', '/');
                    if (Directory.Exists(dir))
                    {
                        Log("GLB export: using configured ComfyUI output folder " + dir + ".");
                        return ServerPath(dir);
                    }
                    Log("GLB export: configured ComfyUI output folder '" + dir +
                        "' does not exist; auto-detecting.");
                }
            }
            catch { }

            try
            {
                string dir = ComfySamInstaller.ResolveServerOutputDir();
                if (!string.IsNullOrEmpty(dir))
                {
                    Log("GLB export: detected local ComfyUI output folder " + dir + ".");
                    return ServerPath(dir);
                }
            }
            catch { }

            try
            {
                string baseUrl = _comfy != null ? _comfy.BaseUrl : AppConfig.ResolveComfyUrl(null);
                using (var http = new HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(3);
                    using (var r = await http.GetAsync(baseUrl + "/internal/folder_paths", token))
                    {
                        if (r.IsSuccessStatusCode)
                        {
                            string body = await r.Content.ReadAsStringAsync();
                            string dir = FindOutputPathInFolderPaths(body);
                            if (!string.IsNullOrEmpty(dir))
                            {
                                Log("GLB export: server reported output folder " + dir + ".");
                                return ServerPath(dir);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Log("GLB export: /internal/folder_paths probe failed: " + ex.Message);
            }

            Log("GLB export: server output folder unknown; using './output' (resolves to the " +
                "ComfyUI process CWD and may not be fetchable via /view).");
            return string.Empty;
        }

        /// <summary>Windows folder -> forward-slash server path (no trailing slash).</summary>
        private static string ServerPath(string dir)
        {
            return (dir ?? string.Empty).Trim().Replace('\\', '/').TrimEnd('/');
        }

        /// <summary>
        /// Tolerant scan of ComfyUI's /internal/folder_paths JSON: returns the
        /// first absolute Windows path whose final segment is "output" and
        /// which exists on this machine. Works whether the endpoint exposes an
        /// "output" key or only model folders (some versions do).
        /// </summary>
        private static string FindOutputPathInFolderPaths(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                foreach (Match m in Regex.Matches(json, @"[A-Za-z]:[\\/][^""]*"))
                {
                    // JSON doubles the backslashes; undo that before probing.
                    string raw = m.Value.Replace("\\\\", "\\").Trim().TrimEnd('\\', '/');
                    if (raw.Length == 0) continue;
                    string leaf = string.Empty;
                    try { leaf = Path.GetFileName(raw); }
                    catch { }
                    if (!string.Equals(leaf, "output", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (Directory.Exists(raw)) return raw;
                }
            }
            catch { }
            return null;
        }

        #endregion

        #region Model + viewport

        private void LoadModel(string path)
        {
            string ext = "";
            try { ext = Path.GetExtension(path).ToLowerInvariant(); }
            catch { }
            var model = ext == ".ply"
                ? PlySplatModel.Load(path)
                : MeshSplatModel.Load(path);
            if (_model != null && _model != model) { /* structs only; nothing to dispose */ }
            _model = model;
            _plyPath = path;
            _lassoPts.Clear();
            _lasso = false;
            DiscardCage();
            ResetSelection();
            ClearSlices(null);
            _isolateCache = null;
            _isolateFor = -1;
            plyInfoLabel.Text = string.Format("{0} splats - {1}", model.Count, Path.GetFileName(path));
            plyInfoLabel.ForeColor = Color.Green;
            Log(string.Format("Model: {0} splats, bounds X[{1:0.00},{2:0.00}] Y[{3:0.00},{4:0.00}] Z[{5:0.00},{6:0.00}]",
                model.Count, model.MinX, model.MaxX, model.MinY, model.MaxY, model.MinZ, model.MaxZ));
            if (ext != ".ply")
                Log("Mesh sampled: " + MeshSplatModel.LastTextureReport);
            QueueRender();
        }

        private void SafeInvoke(Action a)
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(a);
            }
            catch { }
        }

        private void QueueRender()
        {
            if (_renderQueued || _model == null) return;
            _renderQueued = true;
            SafeInvoke(() =>
            {
                _renderQueued = false;
                try { RenderView(); }
                catch (Exception ex) { Log("Render failed: " + ex.Message); }
            });
        }

        private void SetQuad(bool on)
        {
            _quad = on;
            try
            {
                if (quadPanel != null) quadPanel.Visible = on;
                if (viewport != null) viewport.Visible = !on;
                if (quadBtn != null)
                {
                    if (on)
                    {
                        quadBtn.BackColor = HolographicTheme.ButtonAccent;
                        quadBtn.ForeColor = Color.White;
                        quadBtn.FlatStyle = FlatStyle.Flat;
                    }
                    else
                    {
                        HolographicTheme.ApplyToButton(quadBtn, ButtonStyle.Default);
                    }
                }
            }
            catch { }
            viewInfoLabel.Text = on ? "Quad: Top / Front / Side / Persp (double-click returns)" : viewInfoLabel.Text;
            QueueRender();
        }

        /// <summary>
        /// Traditional 4-panel inspection layout. Every quadrant renders
        /// through the exact same path as the main viewer (GPU exact splats
        /// at the user's dot size and splat cap), so what you see matches
        /// everywhere. Top/Front/Side are fixed orthographic views, Persp
        /// mirrors the current main view.
        /// </summary>
        private void RenderQuad()
        {
            if (_model == null || quadViews == null) return;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                float pitch = (float)pitchNumeric.Value;
                float zoom = zoomTrackBar.Value / 100f;
                float dots = DotScale();
                bool transparent = transparentCheckBox.Checked;
                int qcap = MaxSplats(); // 0 = all, same as the main viewer
                float[] yaws = new float[] { 0f, _yaw, _yaw + 90f, _yaw };
                float[] pitches = new float[] { 90f, 0f, 0f, pitch };
                bool grid = gridCheckBox != null && gridCheckBox.Checked;
                Color gridColor = grid ? HolographicTheme.GridLine : Color.Empty;
                for (int i = 0; i < 4; i++)
                {
                    try
                    {
                        var box = quadViews[i];
                        if (box == null) continue;
                        int w = Math.Max(64, box.ClientSize.Width);
                        int h = Math.Max(64, box.ClientSize.Height);
                        if (w < 16 || h < 16) continue;
                        bool uo = (i == 3) && UoMode();
                        var bmp = RenderComposedModel(_model, w, h, yaws[i], pitches[i], zoom, dots,
                            transparent, qcap, true, gridColor, uo, yaws[i]);
                        if (_cage != null)
                        {
                            try { DrawCageOverlay(bmp, i); }
                            catch { }
                        }
                        var old = box.Image as Bitmap;
                        box.Image = bmp;
                        if (old != null) old.Dispose();
                    }
                    catch (Exception ex) { Log("Quad render failed: " + ex.Message); }
                }
            }
            finally { Cursor.Current = Cursors.Default; }
        }

        private void RenderView()
        {
            if (_model == null || viewport.Width <= 0 || viewport.Height <= 0) return;
            if (_quad) { RenderQuad(); return; }
            int w = Math.Max(64, viewport.Width);
            int h = Math.Max(64, viewport.Height);
            float pitch = (float)pitchNumeric.Value;
            float zoom = zoomTrackBar.Value / 100f;
            float dots = DotScale();
            bool transparent = transparentCheckBox.Checked;
            // Idle: every splat (or the user's cap), full quality.
            // Orbit-dragging: coarse stride for responsiveness, full
            // redraw lands on release.
            int cap = MaxSplats();
            if (_orbiting && (cap == 0 || cap > 30000)) cap = 30000;
            bool grid = gridCheckBox != null && gridCheckBox.Checked;
            bool uo = UoMode();
            // In UO mode the grid stays canvas-aligned (yaw 0) under the
            // rotated model, exactly like art sitting on the multi canvas.
            float gridYaw = uo ? 0f : _yaw;
            var bmp = RenderComposed(w, h, _yaw, pitch, zoom, dots, transparent, cap, !_orbiting, grid ? HolographicTheme.GridLine : Color.Empty, uo, gridYaw);
            var old = _viewBitmap;
            _viewBitmap = bmp;
            viewport.Image = _viewBitmap;
            if (old != null) old.Dispose();
            if (uo)
                viewInfoLabel.Text = string.Format("Dir {0} ({1:0} deg) UO",
                    SplatRenderer.DirectionNames[_direction], NormYaw(_yaw));
            else
                viewInfoLabel.Text = string.Format("Dir {0} ({1:0} deg)  pitch {2:0.0}",
                    SplatRenderer.DirectionNames[_direction], NormYaw(_yaw), pitch);
        }

        private float BaseRot()
        {
            return baseRotNumeric != null ? (float)baseRotNumeric.Value : 225f;
        }

        private bool UoMode()
        {
            return uoCheckBox != null && uoCheckBox.Checked;
        }

        private static float NormYaw(float yaw)
        {
            yaw %= 360f;
            if (yaw < 0) yaw += 360f;
            return yaw;
        }

        /// <summary>Total model yaw showing UO facing f, given the per-model
        /// base rotation (default 225: TripoSplat fronts face S there).</summary>
        private float FacingYaw(int f)
        {
            return NormYaw(BaseRot() - (f - 4) * 45f);
        }

        private int YawToFacing(float yaw)
        {
            int s = (int)Math.Round((BaseRot() - yaw) / 45.0);
            return ((((s + 4) % 8) + 8) % 8);
        }

        private void BaseRot_Changed(object sender, EventArgs e)
        {
            // Keep the current facing button; rotate the model under it.
            _yaw = FacingYaw(_direction);
            QueueRender();
            ScheduleSliceRefresh();
        }

        private void UoCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            pitchNumeric.Enabled = !UoMode();
            QueueRender();
        }

        private void DirButton_Click(object sender, EventArgs e)
        {
            var b = sender as Button;
            if (b == null) return;
            _direction = (int)b.Tag;
            _yaw = FacingYaw(_direction);
            UpdateViewButtons();
            QueueRender();
            ScheduleSliceRefresh();
        }

        /// <summary>
        /// Each generation can face a different way. Orbit to the front and
        /// click: the current view becomes South, all facings recomputed.
        /// </summary>
        private void SetSBtn_Click(object sender, EventArgs e)
        {
            baseRotNumeric.Value = (decimal)NormYaw(_yaw);
            _direction = 4;
            _yaw = FacingYaw(_direction);
            UpdateViewButtons();
            QueueRender();
            ScheduleSliceRefresh();
            Log("South set to current view (offset " + ((decimal)NormYaw(_yaw)).ToString("0") + ").");
        }

        private void UpdateViewButtons()
        {
            for (int i = 0; i < 8; i++)
            {
                if (dirButtons[i] == null) continue;
                if (i == _direction)
                {
                    dirButtons[i].BackColor = HolographicTheme.ButtonAccent;
                    dirButtons[i].ForeColor = Color.White;
                    dirButtons[i].FlatStyle = FlatStyle.Flat;
                    dirButtons[i].FlatAppearance.BorderColor = HolographicTheme.CyanAccent;
                    dirButtons[i].FlatAppearance.BorderSize = 1;
                    dirButtons[i].Font = new Font(dirButtons[i].Font.FontFamily, dirButtons[i].Font.Size, FontStyle.Bold);
                }
                else
                {
                    HolographicTheme.ApplyToButton(dirButtons[i], ButtonStyle.Default);
                }
            }
        }

        private void ViewParam_Changed(object sender, EventArgs e)
        {
            QueueRender();
        }

        /// <summary>Preview splat cap typed by the user (0 = all).</summary>
        private int MaxSplats()
        {
            int v = 0;
            try
            {
                if (maxSplatsTextBox != null &&
                    !int.TryParse(maxSplatsTextBox.Text,
                        System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out v))
                    v = 0;
            }
            catch { v = 0; }
            if (v < 0) v = 0;
            return v;
        }

        /// <summary>Splat size multiplier typed by the user (0.05 - 8).</summary>
        private float DotScale()
        {
            float v = 1f;
            try
            {
                if (dotSizeTextBox != null &&
                    !float.TryParse(dotSizeTextBox.Text,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out v))
                    v = 1f;
            }
            catch { v = 1f; }
            if (v < 0.05f) v = 0.05f;
            if (v > 8f) v = 8f;
            return v;
        }

        private void Viewport_SizeChanged(object sender, EventArgs e)
        {
            QueueRender();
        }

        private void BgColorButton_Click(object sender, EventArgs e)
        {
            using (var dlg = new ColorDialog())
            {
                dlg.Color = _bgColor;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _bgColor = dlg.Color;
                    QueueRender();
                }
            }
        }

        // Drag-to-orbit (button held only).
        private bool _orbiting;
        private int _orbitX, _orbitY;
        private float _orbitYaw, _orbitPitch;

        // Ctrl+drag lasso delete. Selection/undo machinery lives in the
        // Edit partial (ThreeDEditorForm.Edit.cs).
        private bool _lasso;
        private readonly List<Point> _lassoPts = new List<Point>();

        // Middle-drag slides the model on the ground plane (selection if
        // any, else whole model). One undo step on release.
        private bool _panning;
        private Point _panLast;
        private bool _panMoved;
        private List<int> _panIdx;
        private SplatPoint[] _panBefore;
        private double _panTDX, _panTDY, _panTDZ;

        private void Viewport_MouseDown(object sender, MouseEventArgs e)
        {
            // Desaturate eyedropper takes precedence over orbit/lasso/edit:
            // a left click samples instead of navigating. Misses stay armed.
            if (_desatPickArmed && e.Button == MouseButtons.Left)
            {
                try { DesatPickSample(e.Location); }
                catch { }
                try { viewport.Capture = false; }
                catch { }
                return;
            }
            if (e.Button == MouseButtons.Middle && _model != null && _model.Count > 0)
            {
                _panning = true;
                _panMoved = false;
                _panLast = e.Location;
                _panTDX = _panTDY = _panTDZ = 0;
                try
                {
                    _panIdx = ThreeD.SplatOps.Affected(_model, UseSel());
                    _panBefore = Snapshot(_panIdx);
                }
                catch { _panIdx = null; _panBefore = null; }
                try
                {
                    viewport.Capture = true;
                    viewport.Cursor = Cursors.SizeAll;
                }
                catch { }
                return;
            }
            if (e.Button == MouseButtons.Left && _model != null)
            {
                bool ctrl = (Control.ModifierKeys & Keys.Control) == Keys.Control;
                if (ctrl)
                {
                    _lasso = true;
                    _orbiting = false;
                    _lassoPts.Clear();
                    _lassoPts.Add(e.Location);
                    viewport.Capture = true;
                    viewport.Invalidate();
                }
                else if (HandleEditMouseDown(e))
                {
                    // Edit tool consumed the gesture (partial class).
                }
                else
                {
                    _orbiting = true;
                    _orbitX = e.X;
                    _orbitY = e.Y;
                    _orbitYaw = _yaw;
                    _orbitPitch = (float)pitchNumeric.Value;
                    viewport.Capture = true;
                }
            }
        }

        private void Viewport_MouseMove(object sender, MouseEventArgs e)
        {
            if (!e.Button.HasFlag(MouseButtons.Left)) { _orbiting = false; }
            if (_panning)
            {
                if (_model == null) return;
                int dx = e.X - _panLast.X, dy = e.Y - _panLast.Y;
                if (dx != 0 || dy != 0)
                {
                    _panLast = e.Location;
                    try { PanModelByPixels(dx, dy); }
                    catch { }
                }
                return;
            }
            if (_lasso)
            {
                if (_model == null) return;
                Point last = _lassoPts[_lassoPts.Count - 1];
                int dx = e.X - last.X, dy = e.Y - last.Y;
                if (dx * dx + dy * dy >= 9)
                {
                    _lassoPts.Add(e.Location);
                    viewport.Invalidate(); // repaint overlay only, no re-render
                }
                return;
            }
            if (HandleEditMouseMove(e)) return;
            if (!_orbiting || _model == null) return;
            _yaw = (_orbitYaw + (e.X - _orbitX) * 0.4f) % 360f;
            if (_yaw < 0) _yaw += 360f;
            // Snap highlight to nearest facing without snapping the view.
            _direction = YawToFacing(_yaw);
            if (!UoMode())
            {
                decimal pitch = (decimal)Math.Max(5.0, Math.Min(65.0, _orbitPitch + (e.Y - _orbitY) * 0.25));
                if (pitch != pitchNumeric.Value) pitchNumeric.Value = pitch;
            }
            UpdateViewButtons();
            QueueRender();
        }

        /// <summary>
        /// Slide the model on the ground plane following a screen drag.
        /// Screen pixels convert through the current fit/zoom, then from
        /// yaw-frame ground axes back to model frame (full inverse, so Rot /
        /// Scale dials stay exact). Height is untouched: the model stays on
        /// the grid.
        /// </summary>
        private void PanModelByPixels(int dxPx, int dyPx)
        {
            if (_model == null || _model.Count == 0) return;
            int w, h;
            double fit, cx, cy;
            ViewportCam(out w, out h, out fit, out cx, out cy);
            if (!(fit > 0)) return;
            bool uo = UoMode();
            double dx1, dz1;
            if (uo)
            {
                dx1 = (dxPx + dyPx) / (2.0 * fit);
                dz1 = (dyPx - dxPx) / (2.0 * fit);
            }
            else
            {
                float pitchDeg = pitchNumeric != null ? (float)pitchNumeric.Value : 26.57f;
                double sinP = Math.Sin(pitchDeg * Math.PI / 180.0);
                dx1 = dxPx / fit;
                dz1 = Math.Abs(sinP) < 0.08 ? dyPx / fit : dyPx / (sinP * fit);
            }
            // Model-frame delta = (Ry * M)^-1 * (dx1, 0, dz1).
            float rx, ry, rz;
            RotVals(out rx, out ry, out rz);
            float scx, scy, scz;
            ScaleVals(out scx, out scy, out scz);
            double[] mpos = ThreeD.SplatRenderer.ScaledMatrix(
                ThreeD.SplatRenderer.ObjectMatrix(rx, ry, rz), scx, scy, scz);
            double yaw = _yaw * Math.PI / 180.0;
            double c = Math.Cos(yaw), s = Math.Sin(yaw);
            // C = Ry * M (row-major).
            double[] cc = new double[9];
            cc[0] = c * mpos[0] + s * mpos[6];
            cc[1] = c * mpos[1] + s * mpos[7];
            cc[2] = c * mpos[2] + s * mpos[8];
            cc[3] = mpos[3]; cc[4] = mpos[4]; cc[5] = mpos[5];
            cc[6] = -s * mpos[0] + c * mpos[6];
            cc[7] = -s * mpos[1] + c * mpos[7];
            cc[8] = -s * mpos[2] + c * mpos[8];
            double[] inv = new double[9];
            ThreeD.SplatCage.Invert3x3(cc, inv);
            double mdx = inv[0] * dx1 + inv[1] * 0 + inv[2] * dz1;
            double mdy = inv[3] * dx1 + inv[4] * 0 + inv[5] * dz1;
            double mdz = inv[6] * dx1 + inv[7] * 0 + inv[8] * dz1;
            var pts = _model.Points;
            if (_panIdx != null && _panIdx.Count > 0)
            {
                foreach (int i in _panIdx)
                {
                    if (i < 0 || i >= pts.Count) continue;
                    var p = pts[i];
                    p.X = (float)(p.X + mdx);
                    p.Y = (float)(p.Y + mdy);
                    p.Z = (float)(p.Z + mdz);
                    pts[i] = p;
                }
            }
            else
            {
                for (int i = 0; i < pts.Count; i++)
                {
                    var p = pts[i];
                    p.X = (float)(p.X + mdx);
                    p.Y = (float)(p.Y + mdy);
                    p.Z = (float)(p.Z + mdz);
                    pts[i] = p;
                }
            }
            _panTDX += mdx; _panTDY += mdy; _panTDZ += mdz;
            _panMoved = true;
            QueueRender();
        }

        private void Viewport_MouseUp(object sender, MouseEventArgs e)
        {
            // Eyedropper consumed the press; swallow the release too so no
            // orbit/edit/lasso end-of-stroke runs.
            if (_desatPickArmed && e.Button == MouseButtons.Left) return;
            if (_panning)
            {
                _panning = false;
                try { viewport.Capture = false; }
                catch { }
                try { viewport.Cursor = _desatPickArmed ? Cursors.Cross : Cursors.Default; }
                catch { }
                try
                {
                    if (_panMoved && _panIdx != null && _panBefore != null &&
                        _panIdx.Count > 0 && _panBefore.Length == _panIdx.Count &&
                        _model != null)
                    {
                        _editUndo.Add(new EditUndo
                        {
                            IsAdd = false,
                            IsDelete = false,
                            Idx = _panIdx.ToArray(),
                            Before = _panBefore
                        });
                        TrimUndo();
                        MarkUndoAvailable();
                        Log(string.Format("Moved {0} splats by ({1:0.000},{2:0.000},{3:0.000}) ({4}).",
                            _panIdx.Count, _panTDX, _panTDY, _panTDZ, Scope()));
                    }
                }
                catch (Exception ex) { Log("Pan undo failed: " + ex.Message); }
                _panIdx = null;
                _panBefore = null;
                _panMoved = false;
                RefreshSlicesKeepActive("pan");
                QueueRender();
                return;
            }
            if (HandleEditMouseUp(e)) return;
            if (_lasso)
            {
                _lasso = false;
                try { viewport.Capture = false; }
                catch { }
                try
                {
                    if (_lassoPts.Count >= 3) LassoDelete();
                }
                catch (Exception ex) { Log("Lasso delete failed: " + ex.Message); }
                _lassoPts.Clear();
                viewport.Invalidate();
                return;
            }
            bool was = _orbiting;
            _orbiting = false;
            try { viewport.Capture = false; }
            catch { }
            if (was)
            {
                try { AutoRefreshSlices(); }
                catch { }
                QueueRender(); // repaint at full splat quality
            }
        }

        private void Viewport_PaintOverlay(object sender, PaintEventArgs e)
        {
            if (PaintEditOverlay(e)) return;
            if (!_lasso || _lassoPts.Count < 2) return;
            try
            {
                using (var pen = new Pen(Color.Yellow, 2f))
                {
                    e.Graphics.DrawLines(pen, _lassoPts.ToArray());
                    e.Graphics.DrawLine(pen, _lassoPts[_lassoPts.Count - 1], _lassoPts[0]);
                }
            }
            catch { }
        }

        private static bool PointInLasso(double px, double py, List<Point> poly)
        {
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = poly[i].X, yi = poly[i].Y;
                double xj = poly[j].X, yj = poly[j].Y;
                if (((yi > py) != (yj > py)) &&
                    (px < (xj - xi) * (py - yi) / (yj - yi) + xi))
                    inside = !inside;
            }
            return inside;
        }

        private void LassoDelete()
        {
            if (_model == null || _model.Points.Count == 0) return;
            // Identical projection to the viewport (renderer helper).
            bool uo = UoMode();
            float pitch = (float)pitchNumeric.Value;
            int w = Math.Max(64, viewport.Width), h = Math.Max(64, viewport.Height);
            double fit = Math.Min(w, h) * 0.42 * (zoomTrackBar.Value / 100f);
            double cx = w * 0.5, cy = h * 0.52;

            float rx, ry, rz;
            RotVals(out rx, out ry, out rz);
            float scx, scy, scz;
            ScaleVals(out scx, out scy, out scz);
            double[] robj = SplatRenderer.ScaledMatrix(SplatRenderer.ObjectMatrix(rx, ry, rz), scx, scy, scz);

            var pts = _model.Points;
            var idx = new List<int>();
            for (int i = 0; i < pts.Count; i++)
            {
                var p = pts[i];
                double qx, qy, qz;
                SplatRenderer.TransformPoint(robj, p.X, p.Y, p.Z, out qx, out qy, out qz);
                float sx, sy;
                SplatRenderer.ProjectPoint((float)qx, (float)qy, (float)qz, _yaw, pitch, uo, fit, cx, cy, out sx, out sy);
                if (sx < -40 || sy < -40 || sx > w + 40 || sy > h + 40) continue;
                if (PointInLasso(sx, sy, _lassoPts)) idx.Add(i);
            }

            if (idx.Count == 0)
            {
                Log("Lasso: no splats inside the loop.");
                return;
            }

            PushDeleteUndo(idx);
            SplatOps.DeleteIndices(_model, idx);
            RefreshSlicesKeepActive("lasso delete");

            RefreshModelLabel();
            Log(string.Format("Lasso: removed {0} splats ({1} left). Undo available.", idx.Count, _model.Count));
            QueueRender();
        }

        private void UndoLassoButton_Click(object sender, EventArgs e)
        {
            UndoEdit();
        }

        #endregion

        #region Export

        private int ExportSize()
        {
            int s;
            if (resolutionComboBox != null && int.TryParse(Convert.ToString(resolutionComboBox.SelectedItem), out s))
                return s;
            return 512;
        }

        /// <summary>
        /// Exports always bake the true UO projection (never the orbit
        /// camera), so sprites drop onto the multi canvas correctly.
        /// </summary>
        private bool _glLogged;

        /// <summary>
        /// Exact GPU splat layer over a GDI+ background/grid base, with full
        /// GDI+ fallback when the GPU path is unavailable. The GPU layer uses
        /// SuperSplat's per-pixel falloff, so output matches the reference.
        /// </summary>
        private Bitmap RenderComposed(int w, int h, float yaw, float pitch, float zoom,
            float dots, bool transparent, int cap, bool hq, Color gridColor, bool uo, float gridYaw)
        {
            return RenderComposedModel(ViewportModel() ?? _model, w, h, yaw, pitch, zoom,
                dots, transparent, cap, hq, gridColor, uo, gridYaw);
        }

        private Bitmap RenderComposedModel(PlySplatModel model, int w, int h, float yaw, float pitch, float zoom,
            float dots, bool transparent, int cap, bool hq, Color gridColor, bool uo, float gridYaw, bool skipUoStyle = false)
        {
            float rx, ry, rz;
            // Isolated tile models are pre-baked: render with identity.
            bool baked = false;
            try { baked = model != null && model == _isolateCache; }
            catch { }
            if (baked) { rx = ry = rz = 0f; }
            else RotVals(out rx, out ry, out rz);
            float sx, sy, sz;
            if (baked) { sx = sy = sz = 1f; }
            else ScaleVals(out sx, out sy, out sz);
            Bitmap layer = null;
            if (hq)
            {
                try { layer = GlSplatRenderer.RenderLayer(model, yaw, pitch, w, h, zoom, dots, cap, uo, rx, ry, rz, sx, sy, sz); }
                catch (Exception ex)
                {
                    Log("GPU render failed, CPU fallback: " + ex.Message);
                    layer = null;
                }
                if (layer != null && !_glLogged)
                {
                    _glLogged = true;
                    Log(GlSplatRenderer.StatusNote);
                }
            }
            Bitmap bmp = SplatRenderer.Render(model, yaw, pitch, w, h, zoom, dots, transparent,
                _bgColor, cap, hq, gridColor, uo, gridYaw, layer != null, rx, ry, rz, sx, sy, sz);
            if (layer == null) return skipUoStyle ? bmp : MaybeApplyUoStyle(bmp);
            try
            {
                using (var g = Graphics.FromImage(bmp))
                    g.DrawImage(layer, 0, 0, w, h);
            }
            finally { layer.Dispose(); }
            return skipUoStyle ? bmp : MaybeApplyUoStyle(bmp);
        }

        /// <summary>
        /// Applies the UO-style viewer/export look when the toggle is ON.
        /// Central choke point: RenderView (viewport.Image/_viewBitmap),
        /// RenderExport, ExportAll 8-facings loop, SendToCanvas and
        /// UseAsInput all funnel through RenderComposedModel, so viewer
        /// AND export both get the look with no double-apply. Returns the
        /// input bitmap untouched when OFF or on failure. UI-thread safe
        /// (no control access; bool flag read only). Disposes the input
        /// on success to avoid leaks.
        /// </summary>
        private Bitmap MaybeApplyUoStyle(Bitmap bmp)
        {
            if (!_uoStyleViewer || bmp == null) return bmp;
            Bitmap styled = null;
            try
            {
                styled = MeesaMultisMaker.Utils.ImageEffects.ApplyUoStyle(bmp);
                bmp.Dispose();
                return styled;
            }
            catch (Exception ex)
            {
                try { if (styled != null) styled.Dispose(); } catch { }
                try { Log("UO Style failed: " + ex.Message); } catch { }
                return bmp;
            }
        }

        private Bitmap RenderExport(float yawDeg)
        {
            int s = ExportSize();
            float pitch = (float)pitchNumeric.Value;
            float zoom = zoomTrackBar.Value / 100f;
            float dots = DotScale();
            bool transparent = transparentCheckBox.Checked;
            Bitmap bmp = RenderComposedModel(_model, s, s, yawDeg, pitch, zoom, dots, transparent, 0, true, Color.Empty, true, 0f);
            if (cropCheckBox.Checked && transparent)
            {
                Bitmap cropped = SplatRenderer.CropTransparent(bmp, 4);
                if (cropped != bmp) bmp.Dispose();
                bmp = cropped;
            }
            return bmp;
        }

        private void ExportCurrentButton_Click(object sender, EventArgs e)
        {
            if (_model == null) { MessageBox.Show(this, "No model loaded.", "3D Editor"); return; }
            using (var dlg = new SaveFileDialog())
            {
                dlg.Filter = "PNG (*.png)|*.png";
                dlg.FileName = string.Format("uo_{0}_{1}.png",
                    Path.GetFileNameWithoutExtension(_plyPath.Length > 0 ? _plyPath : "model"),
                    SplatRenderer.DirectionNames[_direction]);
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    // Snap to the nearest exact facing: sprite sets must be
                    // on-facing, not mid-drag angles.
                    int snap = YawToFacing(_yaw);
                    if (snap != _direction || NormYaw(_yaw) != FacingYaw(snap))
                    {
                        _direction = snap;
                        _yaw = FacingYaw(snap);
                        UpdateViewButtons();
                        QueueRender();
                        Log("Snapped to " + SplatRenderer.DirectionNames[snap] + " for export.");
                    }
                    using (var bmp = RenderExport(_yaw))
                        bmp.Save(dlg.FileName, ImageFormat.Png);
                    Log("Exported current view to " + dlg.FileName);
                    SetStatus("Exported.", Color.Green);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Export failed:\r\n" + ex.Message, "3D Editor");
                }
            }
        }

        private void ExportAllButton_Click(object sender, EventArgs e)
        {
            if (_model == null) { MessageBox.Show(this, "No model loaded.", "3D Editor"); return; }
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Folder for the 8 UO direction sprites";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string baseName = Path.GetFileNameWithoutExtension(_plyPath.Length > 0 ? _plyPath : "model");
                    var saved = new List<string>();
                    for (int d = 0; d < 8; d++)
                    {
                        float yaw = FacingYaw(d);
                        string path = Path.Combine(dlg.SelectedPath,
                            string.Format("{0}_{1}.png", baseName, SplatRenderer.DirectionNames[d]));
                        using (var bmp = RenderComposedModel(_model, ExportSize(), ExportSize(), yaw, (float)pitchNumeric.Value,
                            zoomTrackBar.Value / 100f, DotScale(), transparentCheckBox.Checked, 0, true, Color.Empty, true, 0f))
                        {
                            Bitmap final = bmp;
                            Bitmap cropped = null;
                            if (cropCheckBox.Checked && transparentCheckBox.Checked)
                            {
                                cropped = SplatRenderer.CropTransparent(bmp, 4);
                                final = cropped;
                            }
                            final.Save(path, ImageFormat.Png);
                            if (cropped != null) cropped.Dispose();
                        }
                        saved.Add(path);
                    }
                    Log("Exported 8 directions to " + dlg.SelectedPath);
                    SetStatus("Exported 8 sprites.", Color.Green);
                    MessageBox.Show(this, "Exported:\r\n" + string.Join("\r\n", saved), "3D Editor");
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Export failed:\r\n" + ex.Message, "3D Editor");
                }
            }
        }

        private void SendToCanvasButton_Click(object sender, EventArgs e)
        {
            if (_model == null) { MessageBox.Show(this, "No model loaded.", "3D Editor"); return; }
            try
            {
                Bitmap bmp = RenderExport(_yaw); // ownership transfers to canvas
                string name = string.Format("3d_{0}_{1}",
                    Path.GetFileNameWithoutExtension(_plyPath.Length > 0 ? _plyPath : "model"),
                    SplatRenderer.DirectionNames[_direction]);
                if (SpriteReady != null) SpriteReady(bmp, name);
                Log("Sent current view to canvas (" + name + ").");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Send to canvas failed:\r\n" + ex.Message, "3D Editor");
            }
        }

        private void UseAsInputButton_Click(object sender, EventArgs e)
        {
            if (_model == null) { MessageBox.Show(this, "No model loaded.", "3D Editor"); return; }
            try
            {
                // Same WYSIWYG render as Send-to-canvas, staged as the next
                // run's init image: render -> view -> generate, iterative loop.
                using (var bmp = RenderExport(_yaw))
                {
                    string path = Path.Combine(Path.GetTempPath(), "mm_view_as_input.png");
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    initImageTextBox.Text = path;
                    _initImageServerName = null;
                    RefreshInitPreview();
                }
                Log("Current view staged as init image for the next Generate.");
                SetStatus("View staged as input.", Color.Green);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Stage as input failed:\r\n" + ex.Message, "3D Editor");
            }
        }

        /// <summary>
        /// External entry point (Painter "Send to 3D"): stages the given
        /// bitmap as this editor's init image. Must be called on the UI
        /// thread. Takes its own copy; the caller keeps ownership.
        /// </summary>
        public void SetInitImage(Bitmap bmp)
        {
            try
            {
                if (bmp == null || IsDisposed) return;
                string path = Path.Combine(Path.GetTempPath(), "mm_painter_init.png");
                using (var copy = new Bitmap(bmp))
                    copy.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                initImageTextBox.Text = path;
                _initImageServerName = null;
                RefreshInitPreview();
                Log("Init image received (staged for the next Generate).");
                SetStatus("Init image set.", Color.Green);
            }
            catch (Exception ex)
            {
                Log("SetInitImage failed: " + ex.Message);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { if (_cts != null) _cts.Cancel(); } catch { }
            try { if (_llmCts != null) _llmCts.Cancel(); } catch { }
            try { if (_acCts != null) _acCts.Cancel(); } catch { }
            try { LLM.LlamaEngine.Unload(); } catch { }
            try { if (_sliceRefreshTimer != null) { _sliceRefreshTimer.Stop(); _sliceRefreshTimer.Dispose(); _sliceRefreshTimer = null; } } catch { }
            if (_viewBitmap != null) { _viewBitmap.Dispose(); _viewBitmap = null; }
            base.OnFormClosed(e);
        }

        #endregion
    }
}
