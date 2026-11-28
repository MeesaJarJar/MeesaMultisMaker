using MeesaMultisMaker.ThreeD;
using MeesaMultisMaker.Utils;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MeesaMultisMaker
{
    /// <summary>
    /// Point-cloud editor extension: selection system (modes, generators),
    /// general undo, color/geometry/UO-hue operators, SAM/mask select and
    /// spintable export. Additive; the generation pipeline is untouched.
    /// </summary>
    public partial class ThreeDEditorForm
    {
        #region Selection state + general undo

        private bool[] _sel;
        private int _selCount;
        private int _editMode; // 0 orbit, 1 lasso-select, 2 brush, 3 wand
        private Button[] _modeBtns;
        private Label _selCountLabel;
        private CheckBox _subtractChk;

        private class EditUndo
        {
            public bool IsAdd;
            /// <summary>
            /// True = rows were removed (undo re-inserts Before at Idx).
            /// False = in-place edit (undo overwrites Points[Idx] with
            /// Before). Without this, undoing a move/color/pan INSERTS
            /// copies and visibly clones the model.
            /// </summary>
            public bool IsDelete;
            public int[] Idx;
            public SplatPoint[] Before;
            public bool IsCage; // one cage-corner drag; collapsed into a single step on Apply
        }
        private readonly List<EditUndo> _editUndo = new List<EditUndo>();

        private bool EnsureSel()
        {
            if (_model == null) return false;
            if (_sel == null || _sel.Length != _model.Count)
                _sel = new bool[_model.Count];
            return true;
        }

        private void ResetSelection()
        {
            _editUndo.Clear();
            if (_model != null) _sel = new bool[_model.Count];
            else _sel = null;
            _selCount = 0;
            _lastClickIdx = -1;
            SplatRenderer.HighlightMask = null;
            undoLassoButton.Enabled = false;
            RefreshSelCount();
        }

        private void RefreshSelCount()
        {
            _selCount = SplatSelect.Count(_sel);
            if (_selCountLabel != null)
            {
                if (InvokeRequired) BeginInvoke(new Action(RefreshSelCount));
                else _selCountLabel.Text = _selCount + " selected";
            }
        }

        private void RefreshModelLabel()
        {
            try
            {
                plyInfoLabel.Text = string.Format("{0} splats - {1}",
                    _model.Count, Path.GetFileName(_plyPath));
            }
            catch { }
        }

        /// <summary>Null = whole model, else current selection (may be empty).</summary>
        private bool[] UseSel()
        {
            return _selCount > 0 ? _sel : null;
        }

        private string Scope()
        {
            return _selCount > 0 ? "selection" : "model";
        }

        private void SelectionChanged()
        {
            RefreshSelCount();
            SplatRenderer.HighlightMask = _selCount > 0 ? _sel : null;
            QueueRender();
        }

        private SplatPoint[] Snapshot(List<int> idx)
        {
            var pts = _model.Points;
            var snap = new SplatPoint[idx.Count];
            for (int k = 0; k < idx.Count; k++) snap[k] = pts[idx[k]];
            return snap;
        }

        private void PushMutateUndo(List<int> idx)
        {
            _editUndo.Add(new EditUndo { IsAdd = false, IsDelete = false, Idx = idx.ToArray(), Before = Snapshot(idx) });
            TrimUndo();
            undoLassoButton.Enabled = true;
        }

        private void PushDeleteUndo(List<int> idx)
        {
            _editUndo.Add(new EditUndo { IsAdd = false, IsDelete = true, Idx = idx.ToArray(), Before = Snapshot(idx) });
            TrimUndo();
            undoLassoButton.Enabled = true;
        }

        private void PushAddUndo(List<int> added)
        {
            _editUndo.Add(new EditUndo { IsAdd = true, Idx = added.ToArray(), Before = new SplatPoint[0] });
            TrimUndo();
            undoLassoButton.Enabled = true;
        }

        private void TrimUndo()
        {
            while (_editUndo.Count > 10) _editUndo.RemoveAt(0);
        }

        private void MarkUndoAvailable()
        {
            undoLassoButton.Enabled = _editUndo.Count > 0;
        }

        private void UndoEdit()
        {
            try
            {
                if (_editUndo.Count == 0 || _model == null)
                {
                    Log("Nothing to undo.");
                    return;
                }
                var u = _editUndo[_editUndo.Count - 1];
                _editUndo.RemoveAt(_editUndo.Count - 1);
                var pts = _model.Points;
                if (u.IsAdd)
                {
                    var desc = new List<int>(u.Idx);
                    desc.Sort();
                    for (int k = desc.Count - 1; k >= 0; k--)
                        if (desc[k] >= 0 && desc[k] < pts.Count) pts.RemoveAt(desc[k]);
                    ReindexAfterRemoval(desc);
                    Log(string.Format("Undo: removed {0} added splats.", desc.Count));
                }
                else if (u.IsDelete)
                {
                    for (int k = 0; k < u.Idx.Length; k++)
                    {
                        int at = u.Idx[k];
                        if (at < 0) at = 0;
                        if (at > pts.Count) at = pts.Count;
                        pts.Insert(at, u.Before[k]);
                    }
                    // Selection may reference shifted rows; rebuild conservatively.
                    if (_sel != null && _sel.Length != pts.Count)
                    {
                        var ns = new bool[pts.Count];
                        int m = Math.Min(_sel.Length, ns.Length);
                        for (int k = 0; k < m; k++) ns[k] = _sel[k];
                        _sel = ns;
                    }
                    Log(string.Format("Undo: restored {0} splats.", u.Before.Length));
                }
                else
                {
                    int n = 0;
                    for (int k = 0; k < u.Idx.Length && k < u.Before.Length; k++)
                    {
                        int at = u.Idx[k];
                        if (at < 0 || at >= pts.Count) continue;
                        pts[at] = u.Before[k];
                        n++;
                    }
                    Log(string.Format("Undo: reverted {0} splats.", n));
                }
                MarkUndoAvailable();
                RefreshModelLabel();
                RefreshSlicesKeepActive("undo");
                SelectionChanged();
            }
            catch (Exception ex) { Log("Undo failed: " + ex.Message); }
        }

        /// <summary>Rebuild selection after rows were removed (ascending).</summary>
        private void ReindexAfterRemoval(List<int> removedAsc)
        {
            if (_sel == null || _model == null) return;
            var gone = new HashSet<int>(removedAsc);
            var ns = new List<bool>(_model.Count);
            for (int i = 0; i < _model.Count + removedAsc.Count; i++) { }
            // Walk old rows -> new rows.
            var old = _sel;
            var rebuilt = new List<bool>();
            int r = 0;
            for (int i = 0; i < old.Length; i++)
            {
                if (r < removedAsc.Count && removedAsc[r] == i) { r++; continue; }
                rebuilt.Add(old[i]);
            }
            while (rebuilt.Count < _model.Count) rebuilt.Add(false);
            while (rebuilt.Count > _model.Count) rebuilt.RemoveAt(rebuilt.Count - 1);
            _sel = rebuilt.ToArray();
            GC.KeepAlive(gone);
            GC.KeepAlive(ns);
        }

        private void AfterEdit(string msg)
        {
            RefreshModelLabel();
            // Bins follow moved points (silent unless the tile set changed).
            RefreshSlicesKeepActive("edit");
            SelectionChanged();
            if (!string.IsNullOrEmpty(msg)) Log(msg);
        }

        #endregion

        #region Edit panel UI

        private Button[] _modeBtnsArr;
        private NumericUpDown _brushRNum, _wandTolNum, _slabMinNum, _slabMaxNum;
        private ComboBox _slabAxisCombo, _wandTargetCombo, _relightCombo;
        private NumericUpDown _hueDegNum, _satNum, _lightNum, _tintStrNum, _posterNum, _aoStrNum;
        private NumericUpDown _retexStrNum;
        private CheckBox _retexFrontChk;
        private NumericUpDown _moveXNum, _moveYNum, _moveZNum, _explodeNum, _hueIdNum;
        private bool _applyingHue; // guard: programmatic Hue ID sets must not retrigger immediate apply
        private NumericUpDown _boxX0, _boxX1, _boxY0, _boxY1, _boxZ0, _boxZ1;
        private CheckBox _huePartialChk;
        private Label _hueStatusLabel, _samStatusLabel;
        private Button _samAiBtn, _samInstallBtn;
        private CancellationTokenSource _samInstallCts;
        // Select-by-color desaturate targets. History only: each Add pick
        // booms immediately (one PushMutateUndo step per target); Remove /
        // Clear just drop list entries and never recolor. Tolerance is read
        // at pick time; changing it later does not retro-apply.
        private List<Color> _desatTargets = new List<Color>();
        private ListBox _desatListBox;
        private NumericUpDown _desatTolNum;
        private Label _desatStatusLabel;
        private Button _desatPickBtn;
        private bool _desatPickArmed;
        private Cursor _desatPrevCursor;
        private Color _tintColor = Color.OrangeRed;
        private int _lastClickIdx = -1;
        private Point _lastClickPt;

        private void BuildEditPanel()
        {
            Panel left = null;
            try
            {
                foreach (Control c in _split.Panel1.Controls)
                {
                    if (c is Panel) { left = (Panel)c; break; }
                }
            }
            catch { }
            if (left == null) return;

            int y = 8;
            foreach (Control c in left.Controls)
            {
                if (c.Bottom > y) y = c.Bottom;
            }
            y += 10;

            var title = MakeLabel("EDIT SPLATS (point cloud)", 10, y, 320, 18);
            title.Font = new Font(title.Font.FontFamily, title.Font.Size, FontStyle.Bold);
            left.Controls.Add(title);
            y += 22;

            // Modes.
            string[] modes = new string[] { "Orbit", "Lasso+", "Brush", "Wand" };
            _modeBtns = new Button[4];
            _modeBtnsArr = _modeBtns;
            for (int i = 0; i < 4; i++)
            {
                int m = i;
                var b = new Button { Location = new Point(10 + i * 80, y), Width = 74, Height = 26, Text = modes[i] };
                b.Click += delegate { SetEditMode(m); };
                left.Controls.Add(b);
                _modeBtns[i] = b;
            }
            var modeTip = new ToolTip { ShowAlways = true };
            try
            {
                modeTip.SetToolTip(_modeBtns[0], "Plain orbit (default). Ctrl+drag still lasso-deletes.");
                modeTip.SetToolTip(_modeBtns[1], "Drag a loop to ADD to selection. Alt+drag (or Subtract) removes.");
                modeTip.SetToolTip(_modeBtns[2], "Paint selection with a round brush. Front surface only.");
                modeTip.SetToolTip(_modeBtns[3], "Click a splat: flood-select similar ones (color or normal).");
            }
            catch { }
            y += 32;

            y = AddRow2(left, y, "Brush R:", 4, 200, 1, 40, 0, "Wand tol:", 0, 100, 1, 30, 0,
                out _brushRNum, out _wandTolNum);
            _wandTargetCombo = new ComboBox { Location = new Point(170, y), Width = 150, Height = 21, DropDownStyle = ComboBoxStyle.DropDownList };
            _wandTargetCombo.Items.AddRange(new object[] { "Wand: Color", "Wand: Normal" });
            _wandTargetCombo.SelectedIndex = 0;
            left.Controls.Add(_wandTargetCombo);
            left.Controls.Add(MakeLabel("Subtract:", 10, y + 26, 70, 20));
            _subtractChk = new CheckBox { Location = new Point(80, y + 24), Width = 240, Height = 20, Text = "subtract (or hold Alt)" };
            left.Controls.Add(_subtractChk);
            y += 50;

            // Select buttons + count.
            var bAll = MkBtn(left, "All", 10, y, 62);
            bAll.Click += delegate { if (EnsureSel()) { SplatSelect.All(_sel, true); SelectionChanged(); } };
            var bNone = MkBtn(left, "None", 76, y, 62);
            bNone.Click += delegate { if (EnsureSel()) { SplatSelect.All(_sel, false); SelectionChanged(); } };
            var bInv = MkBtn(left, "Invert", 142, y, 62);
            bInv.Click += delegate { if (EnsureSel()) { SplatSelect.Invert(_sel); SelectionChanged(); } };
            _selCountLabel = MakeLabel("0 selected", 210, y + 4, 110, 20);
            left.Controls.Add(_selCountLabel);
            y += 32;

            y = AddGroup(left, y, "Select by…");
            left.Controls.Add(MakeLabel("Slab:", 10, y, 40, 20));
            _slabAxisCombo = new ComboBox { Location = new Point(52, y), Width = 48, Height = 21, DropDownStyle = ComboBoxStyle.DropDownList };
            _slabAxisCombo.Items.AddRange(new object[] { "X", "Y", "Z" });
            _slabAxisCombo.SelectedIndex = 1;
            left.Controls.Add(_slabAxisCombo);
            _slabMinNum = MkNum(left, 104, y, -2, 2, 0.1M, -1, 2);
            _slabMaxNum = MkNum(left, 172, y, -2, 2, 0.1M, 1, 2);
            var bSlab = MkBtn(left, "Select", 240, y, 80);
            bSlab.Click += Slab_Click;
            y += 28;

            string[] ndirs = new string[] { "Up", "Down", "Front", "Back", "Left", "Right" };
            for (int i = 0; i < 6; i++)
            {
                int d = i;
                var b = MkBtn(left, ndirs[i], 10 + i * 52, y, 48);
                b.Click += delegate { Normal_Click(d); };
            }
            y += 28;
            var bConn = MkBtn(left, "Connected (from last click)", 10, y, 200);
            bConn.Click += Connected_Click;
            y += 30;

            left.Controls.Add(MakeLabel("Box X0 X1:", 10, y, 64, 20));
            _boxX0 = MkNum(left, 76, y, -2, 2, 0.1M, -1, 2);
            _boxX1 = MkNum(left, 144, y, -2, 2, 0.1M, 1, 2);
            var bBoxSel = MkBtn(left, "Select", 212, y, 52);
            bBoxSel.Click += delegate { Box_Select(false); };
            var bBoxDel = MkBtn(left, "DelOut", 268, y, 52);
            bBoxDel.Click += delegate { Box_Select(true); };
            y += 26;
            left.Controls.Add(MakeLabel("Box Y0 Y1:", 10, y, 64, 20));
            _boxY0 = MkNum(left, 76, y, -2, 2, 0.1M, -1, 2);
            _boxY1 = MkNum(left, 144, y, -2, 2, 0.1M, 1, 2);
            y += 26;
            left.Controls.Add(MakeLabel("Box Z0 Z1:", 10, y, 64, 20));
            _boxZ0 = MkNum(left, 76, y, -2, 2, 0.1M, -1, 2);
            _boxZ1 = MkNum(left, 144, y, -2, 2, 0.1M, 1, 2);
            y += 30;

            y = AddGroup(left, y, "Color (selection, else all)");
            y = AddRow2(left, y, "Hue deg:", -180, 180, 5, 30, 0, "Sat x:", 0, 3, 0.1M, 1, 1,
                out _hueDegNum, out _satNum);
            var bHue = MkBtn(left, "Hue", 10, y, 70);
            bHue.Click += delegate { ColorOp("hue"); };
            var bSat = MkBtn(left, "Sat", 86, y, 70);
            bSat.Click += delegate { ColorOp("sat"); };
            left.Controls.Add(MakeLabel("Light x:", 162, y + 4, 52, 20));
            _lightNum = MkNum(left, 216, y, 0, 3, 0.1M, 1, 2);
            var bLightGo = MkBtn(left, "Go", 282, y, 38);
            bLightGo.Click += delegate { ColorOp("light"); };
            y += 28;
            var bTint = MkBtn(left, "Tint…", 10, y, 70);
            bTint.Click += delegate
            {
                using (var dlg = new ColorDialog { Color = _tintColor, FullOpen = true })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK) { _tintColor = dlg.Color; ColorOp("tint"); }
                }
            };
            left.Controls.Add(MakeLabel("Tint str:", 86, y + 4, 56, 20));
            _tintStrNum = MkNum(left, 144, y, 0, 1, 0.1M, 0.6M, 2);
            var bInv2 = MkBtn(left, "Invert", 212, y, 52);
            bInv2.Click += delegate { ColorOp("invert"); };
            var bGray = MkBtn(left, "Gray", 268, y, 52);
            bGray.Click += delegate { ColorOp("gray"); };
            y += 28;
            left.Controls.Add(MakeLabel("Posterize:", 10, y + 4, 64, 20));
            _posterNum = MkNum(left, 76, y, 2, 16, 1, 6, 0);
            var bPost = MkBtn(left, "Apply", 144, y, 60);
            bPost.Click += delegate { ColorOp("poster"); };
            var bDef = MkBtn(left, "Defringe", 210, y, 60);
            bDef.Click += delegate { ColorOp("defringe"); };
            y += 28;
            left.Controls.Add(MakeLabel("AO str:", 10, y + 4, 52, 20));
            _aoStrNum = MkNum(left, 64, y, 0, 1, 0.1M, 0.5M, 2);
            var bAo = MkBtn(left, "AO bake", 132, y, 72);
            bAo.Click += delegate { ColorOp("ao"); };
            y += 30;

            var bRetex = MkBtn(left, "Re-texture: init img", 10, y, 140);
            bRetex.Click += delegate { RetextureFromInit(); };
            left.Controls.Add(MakeLabel("Blend:", 156, y + 4, 44, 20));
            _retexStrNum = MkNum(left, 202, y, 0, 1, 0.1M, 1, 2);
            _retexFrontChk = new CheckBox { Location = new Point(270, y + 2), Width = 52, Height = 20, Text = "Front", Checked = true };
            left.Controls.Add(_retexFrontChk);
            var retexTip = new ToolTip { ShowAlways = true };
            try
            {
                retexTip.SetToolTip(bRetex, "Repaint this model from the current init image (same file shown in the Init preview).\nGeometry (XYZ/scale/rot/opacity) is kept; only splat RGB changes.\nWYSIWYG: orbit to match the init viewpoint first (e.g. S front), then click.\nRespects selection (else whole model). One undo step. Black background pixels are skipped.");
                retexTip.SetToolTip(_retexStrNum, "Blend 0..1: 1 = full replace, 0.5 = half mix with old color.");
                retexTip.SetToolTip(_retexFrontChk, "Front: only repaint the visible surface (recommended).\nUncheck to repaint occluded/back splats too.");
            }
            catch { }
            y += 30;

            y = AddGroup(left, y, "Shape (selection, else all)");
            var bDel = MkBtn(left, "Delete", 10, y, 70);
            bDel.Click += delegate { ShapeOp("delete"); };
            left.Controls.Add(MakeLabel("Move dx dy dz:", 86, y + 4, 92, 20));
            _moveXNum = MkNum(left, 180, y, -2, 2, 0.05M, 0, 2);
            _moveYNum = MkNum(left, 248, y, -2, 2, 0.05M, 0, 2);
            y += 26;
            _moveZNum = MkNum(left, 180, y, -2, 2, 0.05M, 0, 2);
            var bMove = MkBtn(left, "Move", 248, y, 70);
            bMove.Click += delegate { ShapeOp("move"); };
            y += 28;
            var bClone = MkBtn(left, "Clone+Move", 10, y, 90);
            bClone.Click += delegate { ShapeOp("clone"); };
            var bMX = MkBtn(left, "MirX", 106, y, 52);
            bMX.Click += delegate { ShapeOp("mirx"); };
            var bMY = MkBtn(left, "MirY", 162, y, 52);
            bMY.Click += delegate { ShapeOp("miry"); };
            var bMZ = MkBtn(left, "MirZ", 218, y, 52);
            bMZ.Click += delegate { ShapeOp("mirz"); };
            y += 28;
            var bCage = MkBtn(left, "Cage", 10, y, 70);
            bCage.Click += delegate { CageToggle(); };
            var bCageGo = MkBtn(left, "Apply", 86, y, 60);
            bCageGo.Click += delegate { CageApply(); };
            var bCageX = MkBtn(left, "Cancel", 152, y, 60);
            bCageX.Click += delegate { CageCancel(); };
            var cageTip = new ToolTip { ShowAlways = true };
            try
            {
                cageTip.SetToolTip(bCage, "Show the bounding-box cage (quad view): drag cyan corners in Top / Front / Side to skew/scale.");
                cageTip.SetToolTip(bCageGo, "Bake the cage deform into the model (one undo step).");
                cageTip.SetToolTip(bCageX, "Throw the cage away and restore the model.");
            }
            catch { }
            y += 28;
            var bOut = MkBtn(left, "De-floater", 10, y, 90);
            bOut.Click += delegate { ShapeOp("outlier"); };
            var bThin = MkBtn(left, "Thin 1/2", 106, y, 70);
            bThin.Click += delegate { ShapeOp("thin"); };
            var bSm = MkBtn(left, "Smooth", 182, y, 70);
            bSm.Click += delegate { ShapeOp("smooth"); };
            y += 28;
            left.Controls.Add(MakeLabel("Explode:", 10, y + 4, 56, 20));
            _explodeNum = MkNum(left, 68, y, 0, 1, 0.01M, 0.05M, 3);
            var bEx = MkBtn(left, "Apply", 136, y, 60);
            bEx.Click += delegate { ShapeOp("explode"); };
            y += 30;

            y = AddGroup(left, y, "UO hue (hues.mul)");
            left.Controls.Add(MakeLabel("Hue id:", 10, y + 4, 52, 20));
            _hueIdNum = MkNum(left, 64, y, 0, 3000, 1, 1, 0);
            _huePartialChk = new CheckBox { Location = new Point(132, y + 2), Width = 70, Height = 20, Text = "Partial", Checked = true };
            left.Controls.Add(_huePartialChk);
            // Immediate apply: any user edit of the Hue ID runs the same
            // restore-then-hue path the old Apply button used. Guarded so
            // programmatic sets (Revert / defaults) do not double-apply.
            _hueIdNum.ValueChanged += delegate
            {
                if (_applyingHue) return;
                ShapeOp("uohue");
            };
            var bHueRevert = MkBtn(left, "Revert", 208, y, 60);
            bHueRevert.Click += delegate
            {
                try
                {
                    _applyingHue = true;
                    if (_hueIdNum != null && _hueIdNum.Value != 0)
                        _hueIdNum.Value = 0;
                }
                finally { _applyingHue = false; }
                ShapeOp("uohue_revert");
            };
            try
            {
                var hueTip = new ToolTip { ShowAlways = true };
                hueTip.SetToolTip(_hueIdNum, "hues.mul Hue ID. Applies immediately. 0 restores original automatically.");
                hueTip.SetToolTip(bHueRevert, "Restore the pre-hue original colors (same as Hue ID 0).");
            }
            catch { }
            y += 26;
            _hueStatusLabel = MakeLabel("Hue applies immediately. 0 restores original.", 10, y, 310, 18);
            left.Controls.Add(_hueStatusLabel);
            y += 22;

            y = AddGroup(left, y, "Select by Color → desaturate");
            left.Controls.Add(MakeLabel("Match tol:", 10, y + 4, 64, 20));
            _desatTolNum = MkNum(left, 76, y, 0, 765, 5, 30, 0);
            var bDesatAdd = MkBtn(left, "Pick + desaturate…", 144, y, 130);
            bDesatAdd.Click += DesatAdd_Click;
            _desatPickBtn = bDesatAdd;
            var bDesatClear = MkBtn(left, "Clear", 278, y, 42);
            bDesatClear.Click += DesatClear_Click;
            try
            {
                var desatTip = new ToolTip { ShowAlways = true };
                desatTip.SetToolTip(_desatTolNum, "Manhattan RGB distance 0-765. Read at pick time; mirrors 2D PARTIAL HUE PREP.");
                desatTip.SetToolTip(bDesatAdd, "Click to arm, then click the model to sample that splat's color (eyedropper). Every still-colored splat within tolerance desaturates immediately (one undo step). Already-gray splats are skipped. Esc cancels; stays armed for multi-picks.");
                desatTip.SetToolTip(bDesatClear, "Drop all listed targets (does not recolor). Undo steps still revert each boom.");
            }
            catch { }
            y += 28;
            _desatListBox = new ListBox
            {
                Location = new Point(10, y), Width = 200, Height = 56,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 16
            };
            _desatListBox.DrawItem += DesatList_DrawItem;
            left.Controls.Add(_desatListBox);
            var bDesatRemove = MkBtn(left, "Remove", 214, y, 60);
            bDesatRemove.Click += DesatRemove_Click;
            var bDesatBoom = MkBtn(left, "Re-run", 278, y, 42);
            bDesatBoom.Click += DesatRerun_Click;
            try
            {
                var desatTip2 = new ToolTip { ShowAlways = true };
                desatTip2.SetToolTip(_desatListBox, "Picked targets (history). Double-click or Re-run re-applies the selected target at the current tolerance.");
                desatTip2.SetToolTip(bDesatRemove, "Drop the selected target (does not recolor).");
                desatTip2.SetToolTip(bDesatBoom, "Desaturate again with the selected target at the current tolerance (one more undo step).");
            }
            catch { }
            y += 60;
            _desatStatusLabel = MakeLabel("Pick a color to desaturate matches.", 10, y, 310, 18);
            left.Controls.Add(_desatStatusLabel);
            y += 22;

            y = AddGroup(left, y, "AI / mask / light / spin");
            var bAi = MkBtn(left, "AI Select (SAM)", 10, y, 110);
            bAi.Click += delegate { var t = AiSelectAsync(); };
            _samAiBtn = bAi;
            var bMask = MkBtn(left, "Load mask…", 126, y, 80);
            bMask.Click += MaskImport_Click;
            var bSamInstall = MkBtn(left, "Install SAM", 212, y, 98);
            bSamInstall.Click += delegate { var t = InstallSamPackAsync(); };
            _samInstallBtn = bSamInstall;
            try
            {
                var samTip = new ToolTip { ShowAlways = true };
                samTip.SetToolTip(bAi, "One-click select via the ComfyUI SAM node pack. Offers auto-install when missing.");
                samTip.SetToolTip(bSamInstall, "Install the comfyui_segment_anything node pack + SAM weights on the ComfyUI server (one click, ~375 MB).");
            }
            catch { }
            y += 30;
            _samStatusLabel = MakeLabel("", 10, y, 310, 30);
            left.Controls.Add(_samStatusLabel);
            y += 34;
            _relightCombo = new ComboBox { Location = new Point(10, y), Width = 130, Height = 21, DropDownStyle = ComboBoxStyle.DropDownList };
            _relightCombo.Items.AddRange(new object[] { "Light: Top", "Light: Front", "Light: Left" });
            _relightCombo.SelectedIndex = 0;
            left.Controls.Add(_relightCombo);
            var bRel = MkBtn(left, "Relight", 146, y, 70);
            bRel.Click += delegate { ShapeOp("relight"); };
            var bSpin = MkBtn(left, "Spintable", 222, y, 90);
            bSpin.Click += Spintable_Click;
            y += 30;
            var bUoStyle = MkBtn(left, "UO Style: Off", 10, y, 150);
            bUoStyle.Click += delegate
            {
                _uoStyleViewer = !_uoStyleViewer;
                bUoStyle.Text = _uoStyleViewer ? "UO Style: On" : "UO Style: Off";
                QueueRender();
            };
            try
            {
                var uoTip = new ToolTip { ShowAlways = true };
                uoTip.SetToolTip(bUoStyle, "Toggle UO pixel look for viewer + export (pixelize + banding + dither).");
            }
            catch { }
            y += 30;

            SetEditMode(0);
            RefreshSelCount();
        }

        private int AddGroup(Panel left, int y, string text)
        {
            var l = MakeLabel(text, 10, y, 310, 18);
            l.Font = new Font(l.Font.FontFamily, l.Font.Size, FontStyle.Bold);
            left.Controls.Add(l);
            return y + 22;
        }

        private int AddRow2(Panel left, int y,
            string t1, decimal mn1, decimal mx1, decimal inc1, decimal def1, int dec1,
            string t2, decimal mn2, decimal mx2, decimal inc2, decimal def2, int dec2,
            out NumericUpDown n1, out NumericUpDown n2)
        {
            left.Controls.Add(MakeLabel(t1, 10, y + 4, 62, 20));
            n1 = MkNum(left, 74, y, mn1, mx1, inc1, def1, dec1);
            left.Controls.Add(MakeLabel(t2, 150, y + 4, 62, 20));
            n2 = MkNum(left, 214, y, mn2, mx2, inc2, def2, dec2);
            return y + 28;
        }

        private NumericUpDown MkNum(Panel left, int x, int y, decimal mn, decimal mx, decimal inc, decimal val, int dec)
        {
            var n = new NumericUpDown
            {
                Location = new Point(x, y), Width = 62, Height = 20,
                Minimum = mn, Maximum = mx, Increment = inc, Value = val, DecimalPlaces = dec
            };
            left.Controls.Add(n);
            return n;
        }

        private Button MkBtn(Panel left, string text, int x, int y, int w)
        {
            var b = new Button { Location = new Point(x, y), Width = w, Height = 24, Text = text };
            left.Controls.Add(b);
            return b;
        }

        private void SetEditMode(int m)
        {
            _editMode = m;
            if (_modeBtns != null)
            {
                for (int i = 0; i < _modeBtns.Length; i++)
                {
                    if (i == m)
                    {
                        _modeBtns[i].BackColor = HolographicTheme.ButtonAccent;
                        _modeBtns[i].ForeColor = Color.White;
                        _modeBtns[i].FlatStyle = FlatStyle.Flat;
                    }
                    else
                    {
                        HolographicTheme.ApplyToButton(_modeBtns[i], ButtonStyle.Default);
                    }
                }
            }
        }

        private bool SubtractMode()
        {
            if (_subtractChk != null && _subtractChk.Checked) return true;
            try { return (Control.ModifierKeys & Keys.Alt) == Keys.Alt; }
            catch { return false; }
        }

        /// <summary>
        /// Mouse wheel over the viewport zooms (form-level handler so no
        /// focus tricks are needed; scrollable controls keep their wheel).
        /// </summary>
        private void ThreeDView_MouseWheel(object sender, MouseEventArgs e)
        {
            try
            {
                if (_model == null || viewport == null || zoomTrackBar == null) return;
                if (!viewport.Visible) return;
                Point p = viewport.PointToClient(Cursor.Position);
                if (!viewport.ClientRectangle.Contains(p)) return;
                int step = (Control.ModifierKeys & Keys.Shift) == Keys.Shift ? 5 : 20;
                int v = zoomTrackBar.Value + (e.Delta > 0 ? step : -step);
                v = Math.Max(zoomTrackBar.Minimum, Math.Min(zoomTrackBar.Maximum, v));
                if (v != zoomTrackBar.Value) zoomTrackBar.Value = v; // fires ViewParam_Changed
                var he = e as HandledMouseEventArgs;
                if (he != null) he.Handled = true;
            }
            catch { }
        }

        #endregion

        #region Edit gestures (called from the main mouse handlers)

        private bool _editSelStroke;
        private readonly List<Point> _selPts = new List<Point>();
        private bool _brushing;
        private Point _brushLast;
        private SplatSelect.DepthMap _brushDepth;
        private Point _wandDown;
        private bool _wandDownValid;

        private double[] EditRobj()
        {
            float rx, ry, rz;
            RotVals(out rx, out ry, out rz);
            return SplatRenderer.ObjectMatrix(rx, ry, rz);
        }

        private double[] EditRobjScaled()
        {
            float rx, ry, rz;
            RotVals(out rx, out ry, out rz);
            float sx, sy, sz;
            ScaleVals(out sx, out sy, out sz);
            return SplatRenderer.ScaledMatrix(SplatRenderer.ObjectMatrix(rx, ry, rz), sx, sy, sz);
        }

        private void ViewportCam(out int w, out int h, out double fit, out double cx, out double cy)
        {
            w = Math.Max(64, viewport.Width);
            h = Math.Max(64, viewport.Height);
            fit = Math.Min(w, h) * 0.42 * (zoomTrackBar.Value / 100f);
            cx = w * 0.5;
            cy = h * 0.52;
        }

        private bool HandleEditMouseDown(MouseEventArgs e)
        {
            if (_editMode == 0 || _model == null) return false;
            if (_editMode == 1)
            {
                _editSelStroke = true;
                _selPts.Clear();
                _selPts.Add(e.Location);
                viewport.Capture = true;
                viewport.Invalidate();
                return true;
            }
            if (_editMode == 2)
            {
                _brushing = true;
                _brushLast = e.Location;
                BeginBrushStroke();
                PaintBrushAt(e.Location, e.Location);
                return true;
            }
            if (_editMode == 3)
            {
                _wandDown = e.Location;
                _wandDownValid = true;
                viewport.Capture = true;
                return true;
            }
            return false;
        }

        private bool HandleEditMouseMove(MouseEventArgs e)
        {
            if (!e.Button.HasFlag(MouseButtons.Left)) { _brushing = false; }
            if (_editSelStroke)
            {
                if (_model == null) return true;
                Point last = _selPts[_selPts.Count - 1];
                int dx = e.X - last.X, dy = e.Y - last.Y;
                if (dx * dx + dy * dy >= 9)
                {
                    _selPts.Add(e.Location);
                    viewport.Invalidate();
                }
                return true;
            }
            if (_brushing)
            {
                if (_model == null) return true;
                PaintBrushAt(_brushLast, e.Location);
                _brushLast = e.Location;
                return true;
            }
            return false;
        }

        private bool HandleEditMouseUp(MouseEventArgs e)
        {
            if (_editSelStroke)
            {
                _editSelStroke = false;
                try { viewport.Capture = false; }
                catch { }
                try
                {
                    if (_selPts.Count >= 3) LassoSelect();
                }
                catch (Exception ex) { Log("Lasso select failed: " + ex.Message); }
                _selPts.Clear();
                viewport.Invalidate();
                return true;
            }
            if (_brushing)
            {
                _brushing = false;
                try { viewport.Capture = false; }
                catch { }
                _brushDepth = null;
                _strokeSX = _strokeSY = _strokeDP = null;
                viewport.Invalidate();
                return true;
            }
            if (_editMode == 3 && _wandDownValid)
            {
                _wandDownValid = false;
                try { viewport.Capture = false; }
                catch { }
                int dx = e.X - _wandDown.X, dy = e.Y - _wandDown.Y;
                if (dx * dx + dy * dy <= 36) WandPick(e.Location);
                viewport.Invalidate();
                return true;
            }
            return false;
        }

        private bool PaintEditOverlay(PaintEventArgs e)
        {
            bool drew = false;
            try
            {
                if (_editSelStroke && _selPts.Count >= 2)
                {
                    using (var pen = new Pen(Color.Lime, 2f))
                    {
                        e.Graphics.DrawLines(pen, _selPts.ToArray());
                        e.Graphics.DrawLine(pen, _selPts[_selPts.Count - 1], _selPts[0]);
                    }
                    drew = true;
                }
                if (_brushing && _brushRNum != null)
                {
                    float r = (float)_brushRNum.Value;
                    using (var pen = new Pen(Color.Cyan, 1.5f))
                    {
                        e.Graphics.DrawEllipse(pen, _brushLast.X - r, _brushLast.Y - r, r * 2, r * 2);
                    }
                    drew = true;
                }
            }
            catch { }
            return drew;
        }

        #endregion

        #region Selection generators

        private void LassoSelect()
        {
            if (!EnsureSel() || _selPts.Count < 3) return;
            bool uo = UoMode();
            float pitch = (float)pitchNumeric.Value;
            int w, h;
            double fit, cx, cy;
            ViewportCam(out w, out h, out fit, out cx, out cy);
            double[] robj = EditRobjScaled();
            int n = 0;
            var pts = _model.Points;
            for (int i = 0; i < pts.Count; i++)
            {
                var p = pts[i];
                double qx, qy, qz;
                SplatRenderer.TransformPoint(robj, p.X, p.Y, p.Z, out qx, out qy, out qz);
                // ProjectPoint takes un-rotated model coords + yaw only, so
                // un-rotate the yaw here is wrong; instead replicate: use the
                // same math as the renderer via yaw-only projection of q.
                float sx, sy;
                ProjectYawOnly((float)qx, (float)qy, (float)qz, uo, pitch, fit, cx, cy, out sx, out sy);
                if (PointInLasso(sx, sy, _selPts))
                {
                    if (SubtractMode()) { if (_sel[i]) { _sel[i] = false; n--; } }
                    else if (!_sel[i]) { _sel[i] = true; n++; }
                }
            }
            Log("Lasso select: " + Math.Abs(n) + (SubtractMode() ? " removed." : " added."));
            SelectionChanged();
        }

        /// <summary>Yaw-only projection of already object-transformed coords.</summary>
        private void ProjectYawOnly(float x, float y, float z, bool uo, float pitchDeg,
            double fit, double cx, double cy, out float sx, out float sy)
        {
            double yaw = _yaw * Math.PI / 180.0;
            double cosY = Math.Cos(yaw), sinY = Math.Sin(yaw);
            double x1 = x * cosY + z * sinY;
            double z1 = -x * sinY + z * cosY;
            if (uo)
            {
                sx = (float)(cx + (x1 - z1) * fit);
                sy = (float)(cy + (x1 + z1) * fit - y * SplatRenderer.UoVerticalScale * fit);
            }
            else
            {
                double pr = pitchDeg * Math.PI / 180.0;
                double y2 = y * Math.Cos(pr) - z1 * Math.Sin(pr);
                sx = (float)(cx + x1 * fit);
                sy = (float)(cy - y2 * fit);
            }
        }

        private float[] _strokeSX, _strokeSY, _strokeDP;

        private void BeginBrushStroke()
        {
            _strokeSX = _strokeSY = _strokeDP = null;
            _brushDepth = null;
            if (_model == null) return;
            try
            {
                bool uo = UoMode();
                float pitch = (float)pitchNumeric.Value;
                int w, h;
                double fit, cx, cy;
                ViewportCam(out w, out h, out fit, out cx, out cy);
                int n = _model.Count;
                _strokeSX = new float[n];
                _strokeSY = new float[n];
                _strokeDP = new float[n];
                double[] robj = EditRobjScaled();
                SplatSelect.ProjectAll(_model, _yaw, pitch, uo, robj,
                    zoomTrackBar.Value / 100f, w, h, _strokeSX, _strokeSY, _strokeDP);
                // Depth map from the same pass (min depth per 4px cell).
                // NOTE: same scaled matrix as the projection above, so the
                // depth test compares like with like when scaled.
                _brushDepth = new SplatSelect.DepthMap(_model, _yaw, pitch, uo,
                    EditRobjScaled(), zoomTrackBar.Value / 100f, w, h, 4);
            }
            catch (Exception ex) { Log("Brush prep failed: " + ex.Message); }
        }

        private void PaintBrushAt(Point a, Point b)
        {
            if (!EnsureSel() || _strokeSX == null) return;
            float radius = _brushRNum != null ? (float)_brushRNum.Value : 40f;
            if (radius < 2) radius = 2;
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            int steps = Math.Max(1, (int)(dist / 4.0));
            int n = 0;
            float r2 = radius * radius;
            float tol = SplatOps.EstimateSpacing(_model) * 3f;
            int count = _model.Count;
            for (int s = 0; s <= steps; s++)
            {
                double px = a.X + dx * s / steps, py = a.Y + dy * s / steps;
                for (int i = 0; i < count; i++)
                {
                    float sx = _strokeSX[i], sy = _strokeSY[i];
                    double ddx = sx - px, ddy = sy - py;
                    if (ddx * ddx + ddy * ddy > r2) continue;
                    if (_brushDepth != null && !_brushDepth.IsFront(sx, sy, _strokeDP[i], tol)) continue;
                    if (SubtractMode()) { if (_sel[i]) { _sel[i] = false; n--; } }
                    else if (!_sel[i]) { _sel[i] = true; n++; }
                }
            }
            if (n != 0) SelectionChanged();
            else viewport.Invalidate();
        }

        private float RotX() { float a, b, c; RotVals(out a, out b, out c); return a; }
        private float RotY() { float a, b, c; RotVals(out a, out b, out c); return b; }
        private float RotZ() { float a, b, c; RotVals(out a, out b, out c); return c; }

        private int NearestSplat(Point loc, float maxDist)
        {
            if (_model == null) return -1;
            bool uo = UoMode();
            float pitch = (float)pitchNumeric.Value;
            int w, h;
            double fit, cx, cy;
            ViewportCam(out w, out h, out fit, out cx, out cy);
            double[] robj = EditRobjScaled();
            var pts = _model.Points;
            int best = -1;
            double best2 = maxDist * maxDist;
            for (int i = 0; i < pts.Count; i++)
            {
                var p = pts[i];
                double qx, qy, qz;
                SplatRenderer.TransformPoint(robj, p.X, p.Y, p.Z, out qx, out qy, out qz);
                float sx, sy;
                ProjectYawOnly((float)qx, (float)qy, (float)qz, uo, pitch, fit, cx, cy, out sx, out sy);
                double dx = sx - loc.X, dy = sy - loc.Y;
                double d2 = dx * dx + dy * dy;
                if (d2 < best2) { best2 = d2; best = i; }
            }
            return best;
        }

        private void WandPick(Point loc)
        {
            if (!EnsureSel()) return;
            int seed = NearestSplat(loc, 14f);
            if (seed < 0)
            {
                Log("Wand: no splat near click.");
                return;
            }
            _lastClickIdx = seed;
            _lastClickPt = loc;
            float spacing = SplatOps.EstimateSpacing(_model);
            var hash = new SplatSelect.SpatialHash(_model.Points, Math.Max(spacing * 2f, 1e-4f));
            bool sub = SubtractMode();
            int n;
            if (_wandTargetCombo != null && _wandTargetCombo.SelectedIndex == 1)
            {
                float tolDeg = _wandTolNum != null ? (float)_wandTolNum.Value : 25f;
                double cosTol = Math.Cos(tolDeg * Math.PI / 180.0);
                double[] robj = SplatRenderer.ObjectMatrix(RotX(), RotY(), RotZ());
                var sp = _model.Points[seed];
                double snx = sp.Nx, sny = sp.Ny, snz = sp.Nz;
                {
                    double rx = robj[0] * snx + robj[1] * sny + robj[2] * snz;
                    double ry = robj[3] * snx + robj[4] * sny + robj[5] * snz;
                    double rz = robj[6] * snx + robj[7] * sny + robj[8] * snz;
                    snx = rx; sny = ry; snz = rz;
                }
                double fsnx = snx, fsny = sny, fsnz = snz;
                var pts = _model.Points;
                n = SplatSelect.Flood(_model, _sel, seed, hash, spacing * 2f, delegate (SplatPoint p, SplatPoint s)
                {
                    double nx = p.Nx, ny = p.Ny, nz = p.Nz;
                    double rx = robj[0] * nx + robj[1] * ny + robj[2] * nz;
                    double ry = robj[3] * nx + robj[4] * ny + robj[5] * nz;
                    double rz = robj[6] * nx + robj[7] * ny + robj[8] * nz;
                    return rx * fsnx + ry * fsny + rz * fsnz >= cosTol;
                }, sub);
                Log("Wand (normal): " + Math.Abs(n) + (sub ? " removed." : " added."));
            }
            else
            {
                double tol = _wandTolNum != null ? (double)_wandTolNum.Value : 30.0;
                var sp = _model.Points[seed];
                double fsr = sp.R, fsg = sp.G, fsb = sp.B;
                n = SplatSelect.Flood(_model, _sel, seed, hash, spacing * 2f, delegate (SplatPoint p, SplatPoint s)
                {
                    double dr = p.R - fsr, dg = p.G - fsg, db = p.B - fsb;
                    return Math.Sqrt(dr * dr + dg * dg + db * db) <= tol;
                }, sub);
                Log("Wand (color): " + Math.Abs(n) + (sub ? " removed." : " added."));
            }
            SelectionChanged();
        }

        private void Slab_Click(object sender, EventArgs e)
        {
            if (!EnsureSel() || _model == null) return;
            int axis = _slabAxisCombo != null ? _slabAxisCombo.SelectedIndex : 1;
            float lo = _slabMinNum != null ? (float)_slabMinNum.Value : -1f;
            float hi = _slabMaxNum != null ? (float)_slabMaxNum.Value : 1f;
            int n = SplatSelect.Slab(_model, _sel, axis, Math.Min(lo, hi), Math.Max(lo, hi), SubtractMode());
            Log("Slab: " + Math.Abs(n) + (SubtractMode() ? " removed." : " added."));
            SelectionChanged();
        }

        private void Normal_Click(int dir)
        {
            if (!EnsureSel() || _model == null) return;
            float dx = 0, dy = 0, dz = 0;
            if (dir == 0) dy = 1;
            else if (dir == 1) dy = -1;
            else if (dir == 2) dz = 1;
            else if (dir == 3) dz = -1;
            else if (dir == 4) dx = -1;
            else dx = 1;
            double[] robj = SplatRenderer.ObjectMatrix(RotX(), RotY(), RotZ());
            int n = SplatSelect.ByNormal(_model, _sel, dx, dy, dz, 0.7f, SubtractMode(), robj);
            Log("Normal select: " + Math.Abs(n) + (SubtractMode() ? " removed." : " added."));
            SelectionChanged();
        }

        private void Connected_Click(object sender, EventArgs e)
        {
            if (!EnsureSel() || _model == null) return;
            if (_lastClickIdx < 0 || _lastClickIdx >= _model.Count)
            {
                Log("Connected: click a splat with the Wand tool first (sets the seed).");
                return;
            }
            float spacing = SplatOps.EstimateSpacing(_model);
            var hash = new SplatSelect.SpatialHash(_model.Points, Math.Max(spacing * 2f, 1e-4f));
            int n = SplatSelect.Flood(_model, _sel, _lastClickIdx, hash, spacing * 2f,
                delegate (SplatPoint p, SplatPoint s) { return true; }, SubtractMode());
            Log("Connected: " + Math.Abs(n) + (SubtractMode() ? " removed." : " added."));
            SelectionChanged();
        }

        #endregion

        #region Operators

        private void ColorOp(string which)
        {
            if (_model == null) return;
            if (!EnsureSel()) return;
            var idx = SplatOps.Affected(_model, UseSel());
            if (idx.Count == 0) { Log("Nothing to recolor."); return; }
            PushMutateUndo(idx);
            int n = 0;
            string name = which;
            if (which == "hue") n = SplatOps.HueShift(_model, UseSel(), _hueDegNum != null ? (float)_hueDegNum.Value : 30f);
            else if (which == "sat") n = SplatOps.SatMul(_model, UseSel(), _satNum != null ? (float)_satNum.Value : 1f);
            else if (which == "light") n = SplatOps.LightMul(_model, UseSel(), _lightNum != null ? (float)_lightNum.Value : 1f);
            else if (which == "tint") n = SplatOps.Tint(_model, UseSel(), _tintColor, _tintStrNum != null ? (float)_tintStrNum.Value : 0.6f);
            else if (which == "invert") n = SplatOps.Invert(_model, UseSel());
            else if (which == "gray") n = SplatOps.Grayscale(_model, UseSel());
            else if (which == "poster") n = SplatOps.Posterize(_model, UseSel(), _posterNum != null ? (int)_posterNum.Value : 6);
            else if (which == "defringe") n = SplatOps.Defringe(_model, UseSel(), 40, 0.8f);
            else if (which == "ao") n = SplatOps.AoBake(_model, UseSel(), _aoStrNum != null ? (float)_aoStrNum.Value : 0.5f, 4f);
            AfterEdit(name + ": recolored " + n + " splats (" + Scope() + ").");
        }

        #region Select-by-color desaturate

        /// <summary>
        /// One-shot desaturate, NOT selection building. Scope follows the
        /// editor convention: UseSel() (selection when non-empty, else whole
        /// model). The _sel set itself is never modified here.
        /// Immediate-on-add: each picked target booms once with its own
        /// PushMutateUndo snapshot, so generic Undo steps back per color.
        /// Already-gray splats are skipped by the op, so repeat booms only
        /// touch still-colored splats and grays never shift.
        /// </summary>
        private void DesatBoom(Color target, int listIndex)
        {
            if (_model == null)
            {
                if (_desatStatusLabel != null) _desatStatusLabel.Text = "No model loaded.";
                Log("Desaturate: no model loaded.");
                return;
            }
            if (!EnsureSel()) return;
            int tol = _desatTolNum != null ? (int)_desatTolNum.Value : 30;
            var matches = SplatOps.CollectDesaturateMatches(_model, UseSel(), target, tol);
            if (matches.Count == 0)
            {
                if (_desatStatusLabel != null)
                    _desatStatusLabel.Text = string.Format("Desaturated 0 splats (target {0}, tol {1}, {2}).", listIndex + 1, tol, Scope());
                Log(string.Format("Desaturate target {0} ({1},{2},{3} tol {4}): no matches ({5}).",
                    listIndex + 1, target.R, target.G, target.B, tol, Scope()));
                return;
            }
            PushMutateUndo(matches);
            int n = SplatOps.DesaturateIndices(_model, matches);
            if (_desatStatusLabel != null)
                _desatStatusLabel.Text = string.Format("Desaturated {0} splats (target {1}, {2}).", n, listIndex + 1, Scope());
            AfterEdit(string.Format("Desaturated {0} splats (target {1} {2},{3},{4} tol {5}, {6}).",
                n, listIndex + 1, target.R, target.G, target.B, tol, Scope()));
        }

        private void DesatAdd_Click(object sender, EventArgs e)
        {
            // Viewport eyedropper: arm sampling mode (no ColorDialog — the
            // user explicitly rejects the mspaint-style picker). Re-click
            // toggles back off.
            if (_desatPickArmed)
            {
                DesatDisarm("Pick cancelled.");
                return;
            }
            if (_model == null)
            {
                if (_desatStatusLabel != null) _desatStatusLabel.Text = "No model loaded.";
                Log("Desaturate: no model loaded.");
                return;
            }
            if (_quad)
            {
                if (_desatStatusLabel != null) _desatStatusLabel.Text = "Exit Quad view to pick.";
                Log("Desaturate pick: exit Quad view to pick (main viewport only).");
                return;
            }
            _desatPickArmed = true;
            try
            {
                if (viewport != null)
                {
                    _desatPrevCursor = viewport.Cursor;
                    viewport.Cursor = Cursors.Cross;
                    try { viewport.Focus(); }
                    catch { }
                }
                if (_desatPickBtn != null) _desatPickBtn.Text = "Stop picking";
            }
            catch { }
            if (_desatStatusLabel != null)
                _desatStatusLabel.Text = "Click the model to sample a color… (Esc cancels).";
            Log("Desaturate pick armed: click the model to sample.");
        }

        private void DesatDisarm(string msg)
        {
            _desatPickArmed = false;
            try
            {
                if (viewport != null) viewport.Cursor = _desatPrevCursor ?? Cursors.Default;
            }
            catch { }
            _desatPrevCursor = null;
            try
            {
                if (_desatPickBtn != null) _desatPickBtn.Text = "Pick + desaturate…";
            }
            catch { }
            if (!string.IsNullOrEmpty(msg))
            {
                if (_desatStatusLabel != null) _desatStatusLabel.Text = msg;
                Log("Desaturate pick: " + msg);
            }
        }

        /// <summary>
        /// Frontmost splat whose projected center falls within maxDist px of
        /// the click. Depth matches the painter (far-first ascending): the
        /// largest depth is the visible topmost splat. Same object matrix +
        /// yaw/pitch math as NearestSplat/ProjectAll, so the pick agrees
        /// with what the viewport draws.
        /// </summary>
        private int FrontmostSplat(Point loc, float maxDist)
        {
            if (_model == null) return -1;
            try
            {
                bool uo = UoMode();
                float pitch = pitchNumeric != null ? (float)pitchNumeric.Value : 26.57f;
                int w, h;
                double fit, cx, cy;
                ViewportCam(out w, out h, out fit, out cx, out cy);
                double[] robj = EditRobjScaled();
                double yawRad = _yaw * Math.PI / 180.0;
                double cosY = Math.Cos(yawRad), sinY = Math.Sin(yawRad);
                double pitchRad = pitch * Math.PI / 180.0;
                double cosP = Math.Cos(pitchRad), sinP = Math.Sin(pitchRad);
                var pts = _model.Points;
                int best = -1;
                double bestDepth = double.NegativeInfinity;
                double bestD2 = maxDist * maxDist;
                double maxD2 = bestD2;
                for (int i = 0; i < pts.Count; i++)
                {
                    var p = pts[i];
                    if (p.Opacity < 0.03f) continue;
                    double qx, qy, qz;
                    SplatRenderer.TransformPoint(robj, p.X, p.Y, p.Z, out qx, out qy, out qz);
                    float sx, sy;
                    ProjectYawOnly((float)qx, (float)qy, (float)qz, uo, pitch, fit, cx, cy, out sx, out sy);
                    double dx = sx - loc.X, dy = sy - loc.Y;
                    double d2 = dx * dx + dy * dy;
                    if (d2 > maxD2) continue;
                    double x1 = qx * cosY + qz * sinY;
                    double z1 = -qx * sinY + qz * cosY;
                    double depth;
                    if (uo) depth = x1 + z1 + qy;
                    else depth = qy * sinP + z1 * cosP;
                    if (best < 0 || depth > bestDepth + 1e-9 ||
                        (Math.Abs(depth - bestDepth) < 1e-9 && d2 < bestD2))
                    {
                        best = i;
                        bestDepth = depth;
                        bestD2 = d2;
                    }
                }
                return best;
            }
            catch { return -1; }
        }

        /// <summary>
        /// Sample the viewport bitmap at control coords (already composited
        /// GPU layer + GDI base, so no extra offscreen render or Y-flip is
        /// needed). True only for opaque model pixels; transparent
        /// background is a miss. Only used as a fallback when no splat
        /// center is near the click (large splats cover pixels beyond the
        /// center radius), and only when the background is transparent —
        /// with an opaque BG every miss would sample the BG color.
        /// </summary>
        private bool TrySampleViewBitmap(Point loc, out Color sampled)
        {
            sampled = Color.Empty;
            try
            {
                var bmp = _viewBitmap;
                if (bmp == null || viewport == null || viewport.Image == null) return false;
                try
                {
                    if (transparentCheckBox != null && !transparentCheckBox.Checked) return false;
                }
                catch { }
                int imgW = bmp.Width, imgH = bmp.Height;
                int ctlW = viewport.Width, ctlH = viewport.Height;
                int px = loc.X, py = loc.Y;
                if (imgW != ctlW || imgH != ctlH)
                {
                    // SizeMode.CenterImage centers a mismatched image.
                    px -= (ctlW - imgW) / 2;
                    py -= (ctlH - imgH) / 2;
                }
                if (px < 0 || py < 0 || px >= imgW || py >= imgH) return false;
                Color p = bmp.GetPixel(px, py);
                if (p.A < 16) return false;
                sampled = Color.FromArgb(p.R, p.G, p.B);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Armed viewport click: sample the splat under the cursor (RGB of
        /// the topmost splat, like the 2D canvas eyedropper), append to the
        /// target history and boom immediately via the existing undo +
        /// status path. Misses (background) stay armed with a hint.
        /// Stays armed after a hit too, for rapid multi-picks; Esc or the
        /// Pick button disarms.
        /// </summary>
        private bool DesatPickSample(Point loc)
        {
            if (_model == null)
            {
                DesatDisarm("No model loaded.");
                return true;
            }
            Color sampled;
            string source = "splat";
            int idx = FrontmostSplat(loc, 14f);
            if (idx >= 0)
            {
                var p = _model.Points[idx];
                sampled = Color.FromArgb(p.R, p.G, p.B);
                _lastClickIdx = idx;
                _lastClickPt = loc;
            }
            else if (TrySampleViewBitmap(loc, out sampled))
            {
                source = "pixel";
            }
            else
            {
                if (_desatStatusLabel != null)
                    _desatStatusLabel.Text = "No splat under cursor — click the model (Esc cancels).";
                Log("Desaturate pick: no splat under cursor (staying armed).");
                return true;
            }
            _desatTargets.Add(sampled);
            DesatRefreshList();
            if (_desatListBox != null && _desatListBox.Items.Count > 0)
                _desatListBox.SelectedIndex = _desatListBox.Items.Count - 1;
            Log(string.Format("Desaturate pick: sampled RGB({0},{1},{2}) from {3} (staying armed).",
                sampled.R, sampled.G, sampled.B, source));
            DesatBoom(sampled, _desatTargets.Count - 1);
            // DesatBoom overwrites the status with the boom count; re-append
            // the still-armed hint so the mode is discoverable.
            try
            {
                if (_desatPickArmed && _desatStatusLabel != null)
                    _desatStatusLabel.Text += " Click for more (Esc done).";
            }
            catch { }
            return true;
        }

        private void DesatRemove_Click(object sender, EventArgs e)
        {
            int i = _desatListBox != null ? _desatListBox.SelectedIndex : -1;
            if (i < 0 || i >= _desatTargets.Count) { Log("Desaturate: nothing selected to remove."); return; }
            _desatTargets.RemoveAt(i);
            DesatRefreshList();
            if (_desatStatusLabel != null)
                _desatStatusLabel.Text = string.Format("Removed target {0}. {1} left.", i + 1, _desatTargets.Count);
            Log(string.Format("Desaturate: removed target {0} (list only, no recolor).", i + 1));
        }

        private void DesatClear_Click(object sender, EventArgs e)
        {
            _desatTargets.Clear();
            DesatRefreshList();
            if (_desatStatusLabel != null) _desatStatusLabel.Text = "Targets cleared.";
            Log("Desaturate: target list cleared (no recolor).");
        }

        private void DesatRerun_Click(object sender, EventArgs e)
        {
            int i = _desatListBox != null ? _desatListBox.SelectedIndex : -1;
            if (i < 0 || i >= _desatTargets.Count) { Log("Desaturate: pick a listed target to re-run."); return; }
            DesatBoom(_desatTargets[i], i);
        }

        private void DesatRefreshList()
        {
            if (_desatListBox == null) return;
            try
            {
                _desatListBox.BeginUpdate();
                _desatListBox.Items.Clear();
                for (int i = 0; i < _desatTargets.Count; i++)
                {
                    Color c = _desatTargets[i];
                    _desatListBox.Items.Add(string.Format("{0}: {1},{2},{3}", i + 1, c.R, c.G, c.B));
                }
            }
            finally
            {
                try { _desatListBox.EndUpdate(); }
                catch { }
            }
        }

        private void DesatList_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _desatTargets.Count) return;
            try
            {
                e.DrawBackground();
                Color c = _desatTargets[e.Index];
                using (var br = new SolidBrush(c))
                    e.Graphics.FillRectangle(br, e.Bounds.X + 2, e.Bounds.Y + 2, 20, e.Bounds.Height - 4);
                e.Graphics.DrawRectangle(Pens.Gray, e.Bounds.X + 2, e.Bounds.Y + 2, 20, e.Bounds.Height - 4);
                string txt = string.Format("{0}: {1},{2},{3}", e.Index + 1, c.R, c.G, c.B);
                using (var br = new SolidBrush(e.ForeColor))
                    e.Graphics.DrawString(txt, e.Font, br, e.Bounds.X + 26, e.Bounds.Y + 1);
                e.DrawFocusRectangle();
            }
            catch { }
        }

        #endregion

        private Mul.HuesReader _hues;
        private int _hueCount;
        // Pre-hue original colors, captured on first UO-hue apply per model.
        // Hue ID 0 restores from here, and every hue apply paints onto these
        // originals (restore-then-hue) so hue 5 -> hue 9 == hue 9 fresh.
        // Reuses the existing _editUndo stack for undo; this is only the
        // pristine baseline. Invalid when the model instance or splat count
        // changes (load / delete / clone / thin).
        private PlySplatModel _uoHueBackupModel;
        private byte[] _uoHueOrigR, _uoHueOrigG, _uoHueOrigB;

        private bool UoHueBackupValid()
        {
            return _model != null && _uoHueBackupModel == _model
                && _uoHueOrigR != null && _uoHueOrigG != null && _uoHueOrigB != null
                && _uoHueOrigR.Length == _model.Count
                && _uoHueOrigG.Length == _model.Count
                && _uoHueOrigB.Length == _model.Count;
        }

        private void EnsureUoHueBackup()
        {
            if (_model == null) return;
            if (UoHueBackupValid()) return;
            int n = _model.Count;
            var r = new byte[n];
            var g = new byte[n];
            var b = new byte[n];
            var pts = _model.Points;
            for (int i = 0; i < n; i++)
            {
                r[i] = pts[i].R;
                g[i] = pts[i].G;
                b[i] = pts[i].B;
            }
            _uoHueOrigR = r;
            _uoHueOrigG = g;
            _uoHueOrigB = b;
            _uoHueBackupModel = _model;
        }

        private void RestoreUoHueOriginals(System.Collections.Generic.List<int> idx)
        {
            if (!UoHueBackupValid()) return;
            var pts = _model.Points;
            foreach (int i in idx)
            {
                if (i < 0 || i >= pts.Count) continue;
                var p = pts[i];
                p.R = _uoHueOrigR[i];
                p.G = _uoHueOrigG[i];
                p.B = _uoHueOrigB[i];
                pts[i] = p;
            }
        }

        private Color[] UoHueTable(int hueId)
        {
            try
            {
                if (_hues == null)
                {
                    _hues = new Mul.HuesReader();
                    string folder = string.Empty;
                    try { folder = AppConfig.Instance.FindMulFolder(); } catch { }
                    if (string.IsNullOrEmpty(folder) || !_hues.Load(folder))
                    {
                        _hueStatusLabel.Text = "hues.mul not found.";
                        return null;
                    }
                    // Count usable tables.
                    _hueCount = 0;
                    for (int h = 1; h <= 3000; h++)
                        if (_hues.GetHueColors(h) != null) _hueCount++;
                    _hueStatusLabel.Text = _hueCount + " hues loaded. 0 restores original automatically.";
                }
                return _hues.GetHueColors(hueId);
            }
            catch (Exception ex)
            {
                _hueStatusLabel.Text = "hue error.";
                Log("UO hue failed: " + ex.Message);
                return null;
            }
        }

        private void ShapeOp(string which)
        {
            if (_model == null) return;
            if (!EnsureSel()) return;
            bool sub = SubtractMode();
            int n = 0;
            if (which == "delete")
            {
                var idx = SplatOps.Affected(_model, UseSel());
                if (idx.Count == 0) { Log("Nothing to delete."); return; }
                if (idx.Count == _model.Count)
                {
                    if (MessageBox.Show(this, "Delete ALL " + idx.Count + " splats?", "3D Editor",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                }
                PushDeleteUndo(idx);
                SplatOps.DeleteIndices(_model, idx);
                ReindexAfterRemoval(idx);
                AfterEdit("Deleted " + idx.Count + " splats (" + Scope() + ").");
                return;
            }
            if (which == "move" || which == "clone")
            {
                float dx = _moveXNum != null ? (float)_moveXNum.Value : 0f;
                float dy = _moveYNum != null ? (float)_moveYNum.Value : 0f;
                float dz = _moveZNum != null ? (float)_moveZNum.Value : 0f;
                if (which == "move")
                {
                    var idx = SplatOps.Affected(_model, UseSel());
                    if (idx.Count == 0) { Log("Nothing to move."); return; }
                    PushMutateUndo(idx);
                    n = SplatOps.Move(_model, UseSel(), dx, dy, dz);
                    AfterEdit("Moved " + n + " splats by (" + dx + "," + dy + "," + dz + ").");
                }
                else
                {
                    var idx = SplatOps.Affected(_model, UseSel());
                    if (idx.Count == 0) { Log("Nothing to clone."); return; }
                    var added = SplatOps.Clone(_model, UseSel(), dx, dy, dz);
                    PushAddUndo(added);
                    if (_sel != null)
                    {
                        var ns = new bool[_model.Count];
                        int m = Math.Min(_sel.Length, ns.Length);
                        for (int k = 0; k < m; k++) ns[k] = _sel[k];
                        _sel = ns;
                    }
                    AfterEdit("Cloned " + added.Count + " splats (offset " + dx + "," + dy + "," + dz + ").");
                }
                return;
            }
            if (which == "mirx" || which == "miry" || which == "mirz")
            {
                var idx = SplatOps.Affected(_model, UseSel());
                if (idx.Count == 0) { Log("Nothing to mirror."); return; }
                PushMutateUndo(idx);
                n = SplatOps.Mirror(_model, UseSel(), which == "mirx" ? 0 : (which == "miry" ? 1 : 2));
                AfterEdit("Mirrored " + n + " splats (" + which + ").");
                return;
            }
            if (which == "outlier")
            {
                var idx = SplatOps.Affected(_model, UseSel());
                if (idx.Count == 0) { Log("Nothing to clean."); return; }
                List<int> removed;
                SplatPoint[] gone;
                n = SplatOps.OutlierRemove(_model, UseSel(), 6, 3f, out removed, out gone);
                if (n == 0) { Log("De-floater: no strays found."); return; }
                _editUndo.Add(new EditUndo { IsAdd = false, IsDelete = true, Idx = removed.ToArray(), Before = gone });
                TrimUndo();
                MarkUndoAvailable();
                ReindexAfterRemoval(removed);
                AfterEdit("De-floater: removed " + n + " stray splats.");
                return;
            }
            if (which == "thin")
            {
                var idx = SplatOps.Affected(_model, UseSel());
                if (idx.Count == 0) { Log("Nothing to thin."); return; }
                float cell = SplatOps.EstimateSpacing(_model) * 2f;
                List<int> removed;
                SplatPoint[] gone;
                n = SplatOps.VoxelDownsample(_model, UseSel(), cell, out removed, out gone);
                if (n == 0) { Log("Thin: already minimal."); return; }
                _editUndo.Add(new EditUndo { IsAdd = false, IsDelete = true, Idx = removed.ToArray(), Before = gone });
                TrimUndo();
                MarkUndoAvailable();
                ReindexAfterRemoval(removed);
                AfterEdit("Thin: removed " + n + " splats (cell " + cell.ToString("0.000") + ").");
                return;
            }
            if (which == "smooth")
            {
                var idx = SplatOps.Affected(_model, UseSel());
                if (idx.Count == 0) { Log("Nothing to smooth."); return; }
                PushMutateUndo(idx);
                n = SplatOps.LaplacianSmooth(_model, UseSel(), 0.5f);
                AfterEdit("Smooth: relaxed " + n + " splats.");
                return;
            }
            if (which == "explode")
            {
                var idx = SplatOps.Affected(_model, UseSel());
                if (idx.Count == 0) { Log("Nothing to explode."); return; }
                PushMutateUndo(idx);
                n = SplatOps.Explode(_model, UseSel(), _explodeNum != null ? (float)_explodeNum.Value : 0.05f);
                AfterEdit("Exploded " + n + " splats along normals.");
                return;
            }
            if (which == "uohue" || which == "uohue_revert")
            {
                int id = _hueIdNum != null ? (int)_hueIdNum.Value : 1;
                if (which == "uohue_revert") id = 0;
                if (id <= 0)
                {
                    // Hue ID 0 (or Revert): restore pre-hue original colors.
                    if (!UoHueBackupValid()) { Log("UO hue: already original colors."); return; }
                    var ridx = SplatOps.Affected(_model, UseSel());
                    if (ridx.Count == 0) { Log("Nothing to revert."); return; }
                    PushMutateUndo(ridx);
                    RestoreUoHueOriginals(ridx);
                    try
                    {
                        _applyingHue = true;
                        if (_hueIdNum != null && _hueIdNum.Value != 0)
                            _hueIdNum.Value = 0;
                    }
                    finally { _applyingHue = false; }
                    _hueStatusLabel.Text = "Original colors restored. 0 = original (auto).";
                    AfterEdit("UO hue reverted: " + ridx.Count + " splats (" + Scope() + ").");
                    return;
                }
                var table = UoHueTable(id);
                if (table == null) { Log("UO hue: no table for id " + id + "."); return; }
                var idx = SplatOps.Affected(_model, UseSel());
                if (idx.Count == 0) { Log("Nothing to hue."); return; }
                EnsureUoHueBackup();
                PushMutateUndo(idx);
                // Compose from the pristine baseline, never from stacked hues.
                RestoreUoHueOriginals(idx);
                bool partial = _huePartialChk != null && _huePartialChk.Checked;
                n = SplatOps.ApplyUoHue(_model, UseSel(), table, partial);
                _hueStatusLabel.Text = "Hue " + id + " applied. 0 or Revert restores original.";
                AfterEdit("UO hue " + id + (partial ? " (partial)" : " (full)") + ": " + n + " splats.");
                return;
            }
            if (which == "relight")
            {
                int preset = _relightCombo != null ? _relightCombo.SelectedIndex : 0;
                float lx = 0, ly = 1, lz = 0;
                if (preset == 1) { lx = 0; ly = 0.3f; lz = 1; }
                else if (preset == 2) { lx = -1; ly = 0.4f; lz = 0.3f; }
                var idx = SplatOps.Affected(_model, UseSel());
                if (idx.Count == 0) { Log("Nothing to relight."); return; }
                PushMutateUndo(idx);
                float rx, ry, rz;
                RotVals(out rx, out ry, out rz);
                n = SplatOps.Relight(_model, UseSel(), lx, ly, lz, 0.35f, 0.9f,
                    SplatRenderer.ObjectMatrix(rx, ry, rz));
                AfterEdit("Relight (" + _relightCombo.Text + "): " + n + " splats.");
                return;
            }
        }

        private void Box_Select(bool deleteOutside)
        {
            if (!EnsureSel() || _model == null) return;
            float x0 = (float)_boxX0.Value, x1 = (float)_boxX1.Value;
            float y0 = (float)_boxY0.Value, y1 = (float)_boxY1.Value;
            float z0 = (float)_boxZ0.Value, z1 = (float)_boxZ1.Value;
            if (!deleteOutside)
            {
                int n = 0;
                var pts = _model.Points;
                for (int i = 0; i < pts.Count; i++)
                {
                    var p = pts[i];
                    if (p.X >= Math.Min(x0, x1) && p.X <= Math.Max(x0, x1) &&
                        p.Y >= Math.Min(y0, y1) && p.Y <= Math.Max(y0, y1) &&
                        p.Z >= Math.Min(z0, z1) && p.Z <= Math.Max(z0, z1))
                    {
                        if (SubtractMode()) { if (_sel[i]) { _sel[i] = false; n--; } }
                        else if (!_sel[i]) { _sel[i] = true; n++; }
                    }
                }
                Log("Box select: " + Math.Abs(n) + (SubtractMode() ? " removed." : " added."));
                SelectionChanged();
            }
            else
            {
                var kill = new List<int>();
                var pts = _model.Points;
                for (int i = 0; i < pts.Count; i++)
                {
                    var p = pts[i];
                    if (!(p.X >= Math.Min(x0, x1) && p.X <= Math.Max(x0, x1) &&
                          p.Y >= Math.Min(y0, y1) && p.Y <= Math.Max(y0, y1) &&
                          p.Z >= Math.Min(z0, z1) && p.Z <= Math.Max(z0, z1)))
                        kill.Add(i);
                }
                if (kill.Count == 0) { Log("Box: everything already inside."); return; }
                PushDeleteUndo(kill);
                SplatOps.DeleteIndices(_model, kill);
                ReindexAfterRemoval(kill);
                AfterEdit("Box delete-outside: removed " + kill.Count + " splats.");
            }
        }

        #endregion

        #region AI select (SAM), mask import, spintable

        private static byte[] BitmapToPngBytes(Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        private static Bitmap Flatten(Bitmap src, Color bg)
        {
            var out_ = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(out_))
            {
                g.Clear(bg);
                g.DrawImage(src, 0, 0, src.Width, src.Height);
            }
            return out_;
        }

        private async Task<string> ProbeSamLoader()
        {
            // Known SAM model-loader node classes across packs. Returns the
            // first one the connected server actually has, else null.
            string[] cands = new string[]
            {
                "SAMLoader", "SamLoader", "SAM2Loader", "Sam2Loader",
                "SamAutomaticMaskGenerator", "GroundingDinoModelLoader"
            };
            try
            {
                using (var http = new HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(15);
                    string baseUrl = comfyUrlTextBox.Text.Trim().TrimEnd('/');
                    foreach (string c in cands)
                    {
                        try
                        {
                            var r = await http.GetAsync(baseUrl + "/object_info/" + c);
                            if (r.IsSuccessStatusCode)
                            {
                                string body = await r.Content.ReadAsStringAsync();
                                if (!string.IsNullOrEmpty(body) && body.Contains("\"" + c + "\""))
                                    return c;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return null;
        }

        private async Task AiSelectAsync()
        {
            if (_model == null)
            {
                MessageBox.Show(this, "No model loaded.", "3D Editor");
                return;
            }
            _samStatusLabel.Text = "Rendering view…";
            try
            {
                // 1. Render the current view (uncropped, opaque) for masking.
                // SAM needs full-quality input: bypass the UO Style look
                // (pixelize/banding) even when the viewer toggle is ON.
                Bitmap view = RenderComposedModel(_model, 512, 512, _yaw, (float)pitchNumeric.Value,
                    zoomTrackBar.Value / 100f, DotScale(), false, 0, true, Color.Empty, UoMode(), 0f, skipUoStyle: true);
                Bitmap flat = Flatten(view, Color.Black);
                view.Dispose();
                byte[] png;
                using (flat) png = BitmapToPngBytes(flat);

                // 2. Upload.
                _samStatusLabel.Text = "Uploading…";
                if (_comfy == null) _comfy = new ComfyUI.ComfyUIClient(comfyUrlTextBox.Text.Trim());
                string serverName = await _comfy.UploadImage(png, "splat_view.png");
                Log("AI select: view uploaded as " + serverName + ".");

                // 3. Look for a usable local SAM path.
                _samStatusLabel.Text = "Probing SAM…";
                string loader = await ProbeSamLoader();
                if (loader == null)
                {
                    _samStatusLabel.Text = "No SAM found.";
                    Log("AI select: no SAM model loader on this server (checked SAMLoader, Sam2Loader, GroundingDinoModelLoader). " +
                        "Install a SAM pack (e.g. comfyui_segment_anything) to enable one-click AI select, " +
                        "or paint a mask in any image editor and use Load mask.");
                    var dr = MessageBox.Show(this,
                        "No SAM model loader found on the ComfyUI server.\n\n" +
                        "Install it now? This downloads the comfyui_segment_anything node pack " +
                        "and the SAM ViT-B weights (~375 MB), then asks you to restart ComfyUI.\n\n" +
                        "Yes = install now. No = keep using 'Load mask' (paint white where you want selected, load it, done).",
                        "3D Editor", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (dr != DialogResult.Yes) return;
                    var installed = await InstallSamPackCoreAsync();
                    if (installed == null || !installed.Success) return;
                    _samStatusLabel.Text = "Probing SAM…";
                    loader = await ProbeSamLoader();
                    if (loader == null)
                    {
                        _samStatusLabel.Text = "Restart needed.";
                        Log("SAM files are installed but the loader is not visible yet. Restart the ComfyUI server, then press AI Select again.");
                        MessageBox.Show(this,
                            "Files are installed, but the running server has not picked them up yet.\n\n" +
                            "Restart ComfyUI, then press AI Select (SAM) again.",
                            "3D Editor", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                }
                _samStatusLabel.Text = "Found " + loader + ". Segmenting...";
                await RunSamSegmentationAsync(serverName, loader);
            }
            catch (Exception ex)
            {
                _samStatusLabel.Text = "AI select failed.";
                Log("AI select failed: " + ex.Message);
            }
        }

        #region SAM auto-wire (checkpoint + segmentation graph)

        /// <summary>Raw /object_info JSON for one node class, or the full
        /// registry when nodeClass is null. Empty on any failure.</summary>
        private async Task<string> GetObjectInfoAsync(string nodeClass)
        {
            try
            {
                using (var http = new HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(30);
                    string baseUrl = comfyUrlTextBox.Text.Trim().TrimEnd('/');
                    string url = nodeClass == null
                        ? baseUrl + "/object_info"
                        : baseUrl + "/object_info/" + nodeClass;
                    var r = await http.GetAsync(url);
                    if (!r.IsSuccessStatusCode) return string.Empty;
                    return await r.Content.ReadAsStringAsync() ?? string.Empty;
                }
            }
            catch { return string.Empty; }
        }

        private static string EscSam(string v)
        {
            if (v == null) return string.Empty;
            return v.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        /// <summary>
        /// Resolve the SAM checkpoint filename: the installer's ViT-B file
        /// when the loader offers it, else the loader's first weights option,
        /// else the installer constant. Detect -&gt; install -&gt; re-probe lands
        /// here with a live loader, so the filename is verified, not guessed.
        /// </summary>
        private async Task<string> ResolveSamCheckpointAsync(string loaderClass)
        {
            string want = ComfySamInstaller.SamVitBFileName;
            try
            {
                string blob = await GetObjectInfoAsync(loaderClass);
                if (!string.IsNullOrEmpty(blob))
                {
                    var opts = new List<string>();
                    var rx = new Regex("([\"'])([^\"']+\\.(?:pth|safetensors|pt|bin))\\1", RegexOptions.IgnoreCase);
                    foreach (Match m in rx.Matches(blob))
                    {
                        string f = m.Groups[2].Value;
                        if (f.Length > 0 && !opts.Contains(f)) opts.Add(f);
                    }
                    foreach (string f in opts)
                    {
                        string just = f;
                        try { just = Path.GetFileName(f); }
                        catch { }
                        if (string.Equals(just, want, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(f, want, StringComparison.OrdinalIgnoreCase))
                            return just;
                    }
                    if (opts.Count > 0)
                    {
                        string first = opts[0];
                        try { first = Path.GetFileName(first); }
                        catch { }
                        Log("AI select: loader offers " + opts.Count + " weights file(s); using '" + first + "'.");
                        return first;
                    }
                }
            }
            catch { }
            Log("AI select: using installer checkpoint '" + want + "'.");
            return want;
        }

        private async Task<string> SamLoaderOutputTypeAsync(string loaderClass)
        {
            try
            {
                string blob = await GetObjectInfoAsync(loaderClass);
                var rxOut = new Regex("\"output\"\\s*:\\s*\\[\\s*\"([A-Za-z_][\\w]*)\"", RegexOptions.Compiled);
                Match m = rxOut.Match(blob ?? string.Empty);
                if (m.Success) return m.Groups[1].Value;
            }
            catch { }
            return "SAM_MODEL";
        }

        private sealed class SamSegPlan
        {
            public string SegClass;
            public string ImageInput;
            public string ModelInput; // null when self-contained (model_name combo on the node)
            public int ImageOutputIndex = -1; // first IMAGE output, else -1 (previews only)
            public bool SelfContained;
        }

        /// <summary>
        /// Find a segmentation node: any sam-flavored class exposing an IMAGE
        /// input, wired either to the loader's output type or to its own
        /// model_name combo. Runtime discovery, so pack renames don't strand
        /// the button - the chosen mapping is logged.
        /// </summary>
        private async Task<SamSegPlan> DiscoverSamSegmenterAsync(string loaderClass, string loaderOutputType)
        {
            var ordered = new List<string>();
            try
            {
                string full = await GetObjectInfoAsync(null);
                if (!string.IsNullOrEmpty(full))
                {
                    var rxCls = new Regex("\"([A-Za-z0-9_]+)\"\\s*:\\s*\\{\\s*\"input\"", RegexOptions.Compiled);
                    foreach (Match m in rxCls.Matches(full))
                    {
                        string cls = m.Groups[1].Value;
                        if (cls.IndexOf("sam", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        if (!ordered.Contains(cls)) ordered.Add(cls);
                    }
                }
            }
            catch { }
            string[] preferred = new string[]
            {
                "SamAutomaticMaskGenerator", "SAMAutomaticMaskGenerator",
                "SamMaskGenerator", "SAMMaskGenerator", "Sam2AutomaticMaskGenerator"
            };
            var cands = new List<string>(preferred);
            foreach (string c in ordered)
                if (!cands.Contains(c)) cands.Add(c);
            if (!string.IsNullOrEmpty(loaderClass) && !cands.Contains(loaderClass))
                cands.Add(loaderClass);
            foreach (string cls in cands)
            {
                try
                {
                    string blob = await GetObjectInfoAsync(cls);
                    if (string.IsNullOrEmpty(blob) || blob.IndexOf("\"" + cls + "\"", StringComparison.Ordinal) < 0)
                        continue;
                    var pairs = new List<string[]>();
                    var rxIn = new Regex("\"([A-Za-z_][\\w]*)\"\\s*:\\s*\\[\\s*\"([A-Za-z_][\\w]*)\"", RegexOptions.Compiled);
                    foreach (Match m in rxIn.Matches(blob))
                        pairs.Add(new string[] { m.Groups[1].Value, m.Groups[2].Value });
                    string imgIn = null, modIn = null;
                    foreach (string[] p in pairs)
                    {
                        if (imgIn == null && p[1] == "IMAGE") imgIn = p[0];
                        if (modIn == null && !string.IsNullOrEmpty(loaderOutputType) && p[1] == loaderOutputType) modIn = p[0];
                    }
                    if (modIn == null)
                        foreach (string[] p in pairs)
                            if (p[1].IndexOf("SAM", StringComparison.OrdinalIgnoreCase) >= 0) { modIn = p[0]; break; }
                    if (imgIn == null) continue;
                    bool selfOk = blob.IndexOf("model_name", StringComparison.Ordinal) >= 0;
                    if (modIn == null && !selfOk) continue; // image-only node we cannot feed
                    int imgOut = -1;
                    try
                    {
                        var rxOut = new Regex("\"output\"\\s*:\\s*\\[([^\\]]*)\\]", RegexOptions.Compiled);
                        Match mo = rxOut.Match(blob);
                        if (mo.Success)
                        {
                            var rxQ = new Regex("\"([A-Za-z_][\\w]*)\"", RegexOptions.Compiled);
                            int idx = 0;
                            foreach (Match q in rxQ.Matches(mo.Groups[1].Value))
                            {
                                if (q.Groups[1].Value == "IMAGE" && imgOut < 0) imgOut = idx;
                                idx++;
                            }
                        }
                    }
                    catch { }
                    var plan = new SamSegPlan
                    {
                        SegClass = cls,
                        ImageInput = imgIn,
                        ModelInput = modIn,
                        ImageOutputIndex = imgOut,
                        SelfContained = modIn == null
                    };
                    Log("AI select: segmenter '" + cls + "' (image='" + imgIn + "'" +
                        (modIn != null ? ", model='" + modIn + "'" : ", self-contained weights") +
                        (imgOut >= 0 ? ", image-out=" + imgOut : ", previews only") + ").");
                    return plan;
                }
                catch { }
            }
            return null;
        }

        /// <summary>
        /// End-to-end AI Select: the checkpoint filename comes from the
        /// installer (verified against the loader's own options), the
        /// segmentation node is discovered at runtime, the current view is
        /// segmented on the server, and the first mask image lands in the
        /// shared mask path. Load mask stays as the offline fallback.
        /// </summary>
        private async Task RunSamSegmentationAsync(string serverImage, string loaderClass)
        {
            string loaderBlob = await GetObjectInfoAsync(loaderClass);
            bool loaderTakesWeights = !string.IsNullOrEmpty(loaderBlob)
                && loaderBlob.IndexOf("model_name", StringComparison.Ordinal) >= 0;
            string checkpoint = await ResolveSamCheckpointAsync(loaderClass);
            string loaderOut = await SamLoaderOutputTypeAsync(loaderClass);
            SamSegPlan plan = await DiscoverSamSegmenterAsync(loaderClass, loaderOut);
            if (plan == null)
                throw new Exception("No SAM segmentation node found on the server (probed sam-flavored nodes for an IMAGE input). " +
                    "Install a fuller SAM pack or use 'Load mask' instead.");

            string graph;
            if (plan.SelfContained && string.Equals(plan.SegClass, loaderClass, StringComparison.Ordinal))
            {
                // Single node loads its own weights and segments.
                graph = "{"
                    + "\"30\": {\"inputs\": {\"" + EscSam(plan.ImageInput) + "\": [\"10\", 0]"
                    + (loaderTakesWeights ? ", \"model_name\": \"" + EscSam(checkpoint) + "\"" : "")
                    + "}, \"class_type\": \"" + EscSam(plan.SegClass) + "\"},"
                    + "\"10\": {\"inputs\": {\"image\": \"" + EscSam(serverImage) + "\"}, \"class_type\": \"LoadImage\"}"
                    + (plan.ImageOutputIndex >= 0
                        ? ", \"40\": {\"inputs\": {\"images\": [\"30\", " + plan.ImageOutputIndex + "]}, \"class_type\": \"SaveImage\"}"
                        : "")
                    + "}";
            }
            else
            {
                graph = "{"
                    + "\"10\": {\"inputs\": {\"image\": \"" + EscSam(serverImage) + "\"}, \"class_type\": \"LoadImage\"},"
                    + "\"20\": {\"inputs\": {"
                    + (loaderTakesWeights ? "\"model_name\": \"" + EscSam(checkpoint) + "\"" : "")
                    + "}, \"class_type\": \"" + EscSam(loaderClass) + "\"},"
                    + "\"30\": {\"inputs\": {\"" + EscSam(plan.ImageInput) + "\": [\"10\", 0]"
                    + (plan.ModelInput != null ? ", \"" + EscSam(plan.ModelInput) + "\": [\"20\", 0]" : "")
                    + ((plan.ModelInput == null && loaderTakesWeights) ? ", \"model_name\": \"" + EscSam(checkpoint) + "\"" : "")
                    + "}, \"class_type\": \"" + EscSam(plan.SegClass) + "\"}"
                    + (plan.ImageOutputIndex >= 0
                        ? ", \"40\": {\"inputs\": {\"images\": [\"30\", " + plan.ImageOutputIndex + "]}, \"class_type\": \"SaveImage\"}"
                        : "")
                    + "}";
            }
            Log("AI select: queueing segmentation (" + plan.SegClass + " <- " + loaderClass + ":" + checkpoint + ").");
            if (_comfy == null) _comfy = new ComfyUI.ComfyUIClient(comfyUrlTextBox.Text.Trim());
            string promptId = await _comfy.QueuePrompt(graph, Guid.NewGuid().ToString());
            if (string.IsNullOrEmpty(promptId)) throw new Exception("Server did not return a prompt_id.");

            string[] imgExts = new string[] { ".png", ".jpg", ".jpeg", ".webp" };
            ComfyUI.ComfyUIClient.OutputImage found = null;
            var start = DateTime.Now;
            while (true)
            {
                string hist = await _comfy.GetHistoryJson(promptId);
                var files = ComfyUI.ComfyUIClient.ScanHistoryForFiles(hist, imgExts);
                if (files.Count > 0) { found = files[0]; break; }
                if (!string.IsNullOrEmpty(hist) && hist.Contains(promptId)
                    && (hist.Contains("\"completed\":false") || hist.Contains("\"completed\": false")))
                    throw new Exception("ComfyUI execution failed. See server log for node errors.");
                if ((DateTime.Now - start).TotalMinutes > 6)
                    throw new Exception("Timed out waiting for the SAM mask (6 min). Use 'Load mask' instead.");
                _samStatusLabel.Text = "Segmenting...";
                await Task.Delay(2000);
            }
            _samStatusLabel.Text = "Downloading mask...";
            byte[] bytes = await _comfy.DownloadFile(found);
            if (bytes == null || bytes.Length == 0) throw new Exception("Downloaded mask is empty.");
            using (var ms = new MemoryStream(bytes))
            using (var dl = new Bitmap(ms))
            using (var mask = new Bitmap(dl))
            {
                ApplySamBitmap(mask, "SAM");
            }
            _samStatusLabel.Text = "Selected.";
            Log("AI select: SAM mask applied (white = selected).");
        }

        /// <summary>
        /// Shared mask-to-selection path: MaskImport_Click (Load mask
        /// fallback) and the SAM auto-wire both land here.
        /// </summary>
        private void ApplySamBitmap(Bitmap mask, string source)
        {
            if (mask == null) return;
            if (!EnsureSel() || _model == null) return;
            bool uo = UoMode();
            float pitch = (float)pitchNumeric.Value;
            int w, h;
            double fit, cx, cy;
            ViewportCam(out w, out h, out fit, out cx, out cy);
            float rx, ry, rz;
            RotVals(out rx, out ry, out rz);
            float sx, sy, sz;
            ScaleVals(out sx, out sy, out sz);
            double[] robj = SplatRenderer.ScaledMatrix(
                SplatRenderer.ObjectMatrix(rx, ry, rz), sx, sy, sz);
            float tol = SplatOps.EstimateSpacing(_model) * 3f;
            int n = SplatSelect.FromMask(_model, _sel, mask, _yaw, pitch, uo, robj,
                zoomTrackBar.Value / 100f, w, h, tol, SubtractMode());
            Log("Mask select (" + source + "): " + Math.Abs(n) + (SubtractMode() ? " removed." : " added (front surface only)."));
            SelectionChanged();
        }

        #endregion

        /// <summary>
        /// "Install SAM" button: runs the one-click installer with no model
        /// required. Re-probes afterwards and reports Ready / Restart needed.
        /// </summary>
        private async Task InstallSamPackAsync()
        {
            var res = await InstallSamPackCoreAsync();
            if (res == null || !res.Success) return;
            string loader = await ProbeSamLoader();
            if (loader != null)
            {
                _samStatusLabel.Text = "Ready.";
                Log("SAM install: found '" + loader + "' - AI Select is ready.");
                MessageBox.Show(this,
                    "SAM is ready (found '" + loader + "').\n\nPress AI Select (SAM) to use it.",
                    "3D Editor", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                _samStatusLabel.Text = "Restart needed.";
                Log("SAM files are installed but the loader is not visible yet. Restart the ComfyUI server, then press AI Select again.");
                MessageBox.Show(this,
                    "Files are installed, but the running server has not picked them up yet.\n\n" +
                    "Restart ComfyUI, then press AI Select (SAM) again.",
                    "3D Editor", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        /// <summary>
        /// Shared install core: runs ComfySamInstaller with status-label
        /// progress, then a short grace re-probe in case the server picked
        /// the new nodes up without a restart. Returns null when cancelled
        /// or on terminal failure (dialog already shown); success UI is the
        /// caller's job (button vs AI-Select flows differ).
        /// </summary>
        private async Task<SamInstallResult> InstallSamPackCoreAsync()
        {
            if (_samInstallCts != null)
            {
                Log("SAM install already running.");
                return null;
            }
            string baseUrl = comfyUrlTextBox.Text.Trim().TrimEnd('/');
            var cts = new CancellationTokenSource();
            _samInstallCts = cts;
            try
            {
                SetSamBusy(true);
                var prog = new Progress<SamInstallProgress>(p =>
                {
                    try { _samStatusLabel.Text = p.Message; }
                    catch { }
                });
                SamInstallResult res = await ComfySamInstaller.InstallAsync(baseUrl, prog, cts.Token);
                if (res == null || !res.Success)
                {
                    _samStatusLabel.Text = "Install failed.";
                    string details = (res == null || string.IsNullOrEmpty(res.Details))
                        ? ComfySamInstaller.ManualStepsText(!ComfySamInstaller.IsLocalServer(baseUrl))
                        : res.Details;
                    Log("SAM install failed: " + details);
                    MessageBox.Show(this,
                        "SAM auto-install could not finish:\n\n" + details,
                        "3D Editor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                if (!res.LoaderDetected)
                {
                    // Grace window: a restart may already be in flight.
                    _samStatusLabel.Text = "Probing SAM…";
                    try
                    {
                        using (var grace = new CancellationTokenSource(20000))
                        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, grace.Token))
                        {
                            string late = await ComfySamInstaller.WaitForLoaderAsync(baseUrl, 20000, prog, linked.Token);
                            if (late != null) res.LoaderDetected = true;
                        }
                    }
                    catch { }
                    if (!res.LoaderDetected) res.RestartRequired = true;
                    else _samStatusLabel.Text = "Ready.";
                }
                else
                {
                    _samStatusLabel.Text = "Ready.";
                }
                Log("SAM install: " + res.Details);
                return res;
            }
            catch (OperationCanceledException)
            {
                _samStatusLabel.Text = "Install cancelled.";
                Log("SAM install cancelled.");
                return null;
            }
            catch (Exception ex)
            {
                _samStatusLabel.Text = "Install failed.";
                Log("SAM install failed: " + ex.Message);
                MessageBox.Show(this,
                    "SAM auto-install failed:\n\n" + ex.Message + "\n\n" +
                    ComfySamInstaller.ManualStepsText(ComfySamInstaller.IsLocalServer(baseUrl) == false),
                    "3D Editor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            finally
            {
                _samInstallCts = null;
                try { cts.Dispose(); }
                catch { }
                SetSamBusy(false);
            }
        }

        private void SetSamBusy(bool busy)
        {
            try
            {
                if (_samAiBtn != null) _samAiBtn.Enabled = !busy;
                if (_samInstallBtn != null) _samInstallBtn.Enabled = !busy;
            }
            catch { }
        }

        private void MaskImport_Click(object sender, EventArgs e)
        {
            if (_model == null)
            {
                MessageBox.Show(this, "No model loaded.", "3D Editor");
                return;
            }
            using (var dlg = new OpenFileDialog())
            {
                dlg.Filter = "Mask image (*.png;*.jpg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp";
                dlg.Title = "Load selection mask (white = select)";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    if (!EnsureSel()) return;
                    Bitmap mask = null;
                    try
                    {
                        using (var src = new Bitmap(dlg.FileName))
                            mask = new Bitmap(src);
                    }
                    catch (Exception ex) { Log("Mask load failed: " + ex.Message); return; }
                    using (mask)
                        ApplySamBitmap(mask, "mask file");
                }
                catch (Exception ex) { Log("Mask select failed: " + ex.Message); }
            }
        }

        private void Spintable_Click(object sender, EventArgs e)
        {
            if (_model == null)
            {
                MessageBox.Show(this, "No model loaded.", "3D Editor");
                return;
            }
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Folder for spintable frames (24 PNGs + GIF attempt)";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Cursor.Current = Cursors.WaitCursor;
                    string baseName = Path.GetFileNameWithoutExtension(_plyPath.Length > 0 ? _plyPath : "model");
                    var frames = new List<Bitmap>();
                    try
                    {
                        for (int f = 0; f < 24; f++)
                        {
                            float yaw = f * 15f;
                            // Spins are orbit-style turntable frames.
                            Bitmap bmp = RenderComposedModel(_model, 256, 256, yaw, 20f, zoomTrackBar.Value / 100f,
                                DotScale(), false, 0, true, Color.Empty, false, yaw);
                            frames.Add(bmp);
                            string fp = Path.Combine(dlg.SelectedPath, string.Format("{0}_spin_{1:00}.png", baseName, f));
                            bmp.Save(fp, ImageFormat.Png);
                        }
                        Log("Spintable: saved 24 frames to " + dlg.SelectedPath + ".");
                        try
                        {
                            string gif = Path.Combine(dlg.SelectedPath, baseName + "_spin.gif");
                            SaveGif(gif, frames, 8);
                            Log("Spintable GIF: " + gif + ".");
                            MessageBox.Show(this, "Saved 24 frames + GIF:\r\n" + gif, "3D Editor");
                        }
                        catch (Exception gex)
                        {
                            Log("GIF encode failed (" + gex.Message + "); PNG sequence kept.");
                            MessageBox.Show(this, "Saved 24 PNG frames (GIF encode failed).", "3D Editor");
                        }
                    }
                    finally
                    {
                        foreach (var b in frames) b.Dispose();
                        Cursor.Current = Cursors.Default;
                    }
                }
                catch (Exception ex)
                {
                    Cursor.Current = Cursors.Default;
                    MessageBox.Show(this, "Spintable failed:\r\n" + ex.Message, "3D Editor");
                }
            }
        }

        private static void SaveGif(string path, List<Bitmap> frames, int delayCs)
        {
            if (frames == null || frames.Count == 0) throw new Exception("no frames");
            var enc = GetEncoder(ImageFormat.Gif);
            if (enc == null) throw new Exception("no GIF encoder");
            var ep = new EncoderParameters(1);
            try
            {
                ep.Param[0] = new EncoderParameter(Encoder.SaveFlag, (long)EncoderValue.MultiFrame);
                frames[0].Save(path, enc, ep);
                ep.Param[0] = new EncoderParameter(Encoder.SaveFlag, (long)EncoderValue.FrameDimensionTime);
                for (int i = 1; i < frames.Count; i++)
                {
                    SetGifDelay(frames[i], delayCs);
                    frames[i].SaveAdd(frames[i], ep);
                }
                ep.Param[0] = new EncoderParameter(Encoder.SaveFlag, (long)EncoderValue.Flush);
                frames[0].SaveAdd(ep);
            }
            finally { ep.Dispose(); }
        }

        private static void SetGifDelay(Bitmap frame, int delayCs)
        {
            try
            {
                var prop = (PropertyItem)FormatterServices.GetUninitializedObject(typeof(PropertyItem));
                prop.Id = 0x5100;
                prop.Len = 4;
                prop.Type = 4;
                prop.Value = BitConverter.GetBytes(delayCs);
                frame.SetPropertyItem(prop);
            }
            catch { }
        }

        private static ImageCodecInfo GetEncoder(ImageFormat fmt)
        {
            foreach (var c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == fmt.Guid) return c;
            return null;
        }

        #endregion
    }
}
