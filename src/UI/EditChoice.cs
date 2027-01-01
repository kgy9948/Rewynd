using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ReplayLite.UI
{
    /// <summary>편집을 처음 누르면: 가볍게 · 세세하게 · 별도 편집기로. 고른 것을 기억한다</summary>
    public sealed class EditChoice : ThemedForm
    {
        public const string Light = "light", Detail = "detail", Other = "other";
        readonly Card_[] _cards; readonly TCombo _apps; readonly TCheck _keep; readonly TButton _go; readonly Label _note; readonly List<EditorApp> _found; int _sel;
        public string How => _sel == 1 ? Detail : _sel == 2 ? Other : Light;
        public EditorApp App { get; private set; }
        public bool Remember => _keep.Checked;

        /// <summary>큰 고르기 단추 하나 (키보드로도 고름)</summary>
        sealed class Card_ : Control
        {
            readonly EditChoice _o; readonly int _i; readonly string _icon, _name, _text; bool _hover;
            public Card_(EditChoice o, int i, string icon, string name, string text) { _o = o; _i = i; _icon = icon; _name = name; _text = text; SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); Cursor = Cursors.Hand; TabStop = true; AccessibleRole = AccessibleRole.RadioButton; AccessibleName = I18n.T(name); AccessibleDescription = I18n.T(text); }
            protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); } protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }
            protected override void OnMouseDown(MouseEventArgs e) { Focus(); _o.Pick(_i); } protected override void OnDoubleClick(EventArgs e) => _o.Go();
            protected override void OnGotFocus(EventArgs e) { Invalidate(); } protected override void OnLostFocus(EventArgs e) { Invalidate(); }
            protected override bool IsInputKey(Keys k) => k == Keys.Up || k == Keys.Down || base.IsInputKey(k);
            protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) _o.Pick(_i); if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up) { int n = Math.Max(0, Math.Min(2, _i + (e.KeyCode == Keys.Down ? 1 : -1))); _o.Pick(n); _o._cards[n].Focus(); } base.OnKeyDown(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var t = T.Cur; var g = e.Graphics; Theme.HQ(g); bool on = _o._sel == _i; using (var b = new SolidBrush(T.BackOf(Parent))) g.FillRectangle(b, ClientRectangle);
                var r = new RectangleF(1, 1, Width - 3, Height - 3); using (var p = Theme.RoundRect(r, T.Dpi(Math.Max(4, t.CardRadius)))) { using (var b = new SolidBrush(_hover && !on ? t.Hover : t.Surface)) g.FillPath(b, p); using (var n = new Pen(on ? t.Accent : t.Border, on ? T.Dpi(2) : 1)) g.DrawPath(n, p); }
                using (var f = new Font("Segoe MDL2 Assets", t.Font.Size + 7)) TextRenderer.DrawText(g, _icon, f, new Rectangle(T.Dpi(10), 0, T.Dpi(44), Height), on ? t.Accent : t.SubText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                int x = T.Dpi(64), w = Width - x - T.Dpi(12); TextRenderer.DrawText(g, I18n.T(_name), t.Bold, new Rectangle(x, T.Dpi(10), w, T.Fh(22)), t.Text, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, I18n.T(_text), t.Small, new Rectangle(x, T.Dpi(12) + T.Fh(21), w, Height - T.Dpi(16) - T.Fh(21)), t.SubText, TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -T.Dpi(4), -T.Dpi(4)));
            }
        }

        public EditChoice(AppSettings s)
        {
            T.DpiScale = T.FormScale(this); var t = T.Cur; Text = "어떻게 편집할까요?"; Icon = TrayApp.AppIcon(32); FormBorderStyle = FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; MaximizeBox = MinimizeBox = false; KeyPreview = true;
            int w = T.Dpi(520), m = T.Dpi(20), y = TitleH + T.Dpi(14); _found = EditorApps.Find();
            _cards = new[] { new Card_(this, 0, "\uE8C6", "가볍게", "필요한 곳만 남기고 바로 보냅니다. 구간 자르기, 화면 자르기, 소리 조절."), new Card_(this, 1, "\uE70F", "세세하게", "여러 클립 잇기, 장면 넘김, 글자, 음악, 속도, 색 보정. CutSmith 편집기를 가볍게 줄인 것입니다."), new Card_(this, 2, "\uE8A7", "별도 편집기로", "이 PC에 설치된 영상 편집기로 클립을 넘깁니다.") };
            foreach (var c in _cards) { c.SetBounds(m, y, w, T.Dpi(28) + T.Fh(21) + T.Fh(34)); Controls.Add(c); y += c.Height + T.Dpi(8); }
            _apps = new TCombo(360); foreach (var a in _found) _apps.Items.Add(a.Name); var mine = EditorApps.Get(s.EditApp, _found); if (mine != null && !_found.Contains(mine)) { _found.Add(mine); _apps.Items.Add(mine.Name); }
            _apps.Items.Add("직접 고르기…"); int last = Math.Max(0, mine == null ? 0 : _found.FindIndex(a => a.Exe == mine.Exe)); if (_found.Count > 0) _apps.SelectedIndex = last; _apps.Location = new Point(m + T.Dpi(64), y); Controls.Add(_apps); y += _apps.Height + T.Dpi(6);
            _apps.SelectedIndexChanged += (o, e) => { if (_apps.SelectedIndex == _found.Count) Browse(); Pick(2); };
            _note = new Label { AutoSize = false, Bounds = new Rectangle(m + T.Dpi(64), y, w - T.Dpi(64), T.Fh(36)), ForeColor = t.SubText, Font = t.Small, BackColor = Color.Transparent }; Controls.Add(_note); y += _note.Height + T.Dpi(6);
            _keep = new TCheck("다음에도 이대로 (설정 › 저장 · 단축키에서 바꿀 수 있습니다)") { Checked = true, Location = new Point(m, y) }; Controls.Add(_keep); y += _keep.Height + T.Dpi(12);
            _go = new TButton("편집 시작", BtnKind.Primary) ; _go.Location = new Point(m + w - _go.Width, y); _go.Click += (o, e) => Go(); var no = new TButton("취소", BtnKind.Normal); no.Location = new Point(_go.Left - no.Width - T.Dpi(8), y); no.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); }; Controls.Add(no); Controls.Add(_go); y += _go.Height + T.Dpi(16);
            ClientSize = new Size(w + 2 * m, y); Pick(s.EditWith == Detail ? 1 : s.EditWith == Other && _found.Count > 0 ? 2 : 0); Shown += (o, e) => _cards[_sel].Focus();
        }

        internal void Pick(int i)
        {
            _sel = i; foreach (var c in _cards) c.Invalidate(); App = i == 2 && _apps.SelectedIndex >= 0 && _apps.SelectedIndex < _found.Count ? _found[_apps.SelectedIndex] : null; _apps.Enabled = true; _go.Enabled = i != 2 || App != null;
            _note.Text = I18n.T(i != 2 ? "" : App == null ? "설치된 영상 편집기를 찾지 못했습니다. 직접 고르기로 실행 파일을 골라 주세요." : App.OpensFile ? "클립이 바로 열립니다." : "편집기를 켜고 클립을 탐색기에서 골라 둡니다. 끌어다 놓으세요.");
        }

        void Browse()
        {
            using (var f = new OpenFileDialog { Title = I18n.T("영상 편집기 고르기"), Filter = I18n.T("프로그램") + "|*.exe", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            {
                if (f.ShowDialog(this) != DialogResult.OK) { _apps.SelectedIndex = _found.Count > 0 ? 0 : -1; return; }
                var a = EditorApps.Get(f.FileName, _found); int i = _found.IndexOf(a); if (i < 0) { _found.Add(a); _apps.Items.Insert(_found.Count - 1, a.Name); i = _found.Count - 1; } _apps.SelectedIndex = i; _apps.Invalidate();
            }
        }

        void Go() { if (!_go.Enabled) return; DialogResult = DialogResult.OK; Close(); }
        protected override bool ProcessCmdKey(ref Message m, Keys k) { if (k == Keys.Enter && !(ActiveControl is TButton)) { Go(); return true; } if (k == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; } return base.ProcessCmdKey(ref m, k); }
    }
}
