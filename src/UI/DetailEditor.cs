using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ReplayLite.UI
{
    /// <summary>
    /// 세세하게 편집 (CutSmith Edits 를 가볍게 줄인 것): '지금' 선이 늘 가운데에 있고 필름을 밀어 맞춘다.
    /// 여러 클립 잇기 · 나누기 · 앞뒤 지우기 · 속도 · 확대 · 색 · 장면 넘김 · 글자 · 음악. 원본은 바꾸지 않는다.
    /// </summary>
    public sealed class DetailEditor : ThemedForm
    {
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string id);
        readonly AppSettings _s; readonly string _path; readonly Size _src; readonly double _fps; DetailProject _p;
        readonly Stack<string> _undo = new Stack<string>(), _redo = new Stack<string>(); string _lastTouch; DateTime _lastAt;
        double _pos; int _sel = 0, _text = -1;
        readonly FrameView _view; readonly FilmBar _film; readonly Panel _side; readonly TSegment _tab; readonly FlowLayoutPanel _rows; readonly TButton _play, _make; readonly Label _time, _status; readonly TProgress _prog; readonly TCombo _target; readonly FlowLayoutPanel _after, _bottom; readonly TCheck _del;
        readonly System.Windows.Forms.Timer _tick = new System.Windows.Forms.Timer { Interval = 15 }, _ask = new System.Windows.Forms.Timer { Interval = 120 }, _keep = new System.Windows.Forms.Timer { Interval = 800 };
        ReelPlayer _pl; CancellationTokenSource _cts; bool _busyFrame, _againFrame, _building; readonly bool _split; readonly ShareTarget[] _targets;
        public string ResultPath { get; private set; }

        public DetailEditor(AppSettings s, string path, double at = 0)
        {
            _s = s; _path = path; _src = QuickShare.ProbeSize(s, path, out _fps); double dur = Math.Max(0.2, ClipLibrary.ProbeDuration(s, path)); _split = ClipLibrary.AudioTrackCount(s, path) == 3;
            _p = Detail.Kept(path); bool again = _p != null; if (_p == null) { _p = new DetailProject(); _p.Clips.Add(new DetailClip { File = path, In = 0, Out = dur }); } _pos = Math.Max(0, Math.Min(at, _p.Length - 0.05));
            var t = T.Cur; T.DpiScale = T.FormScale(this); Text = "세세하게 편집"; Subtitle = Path.GetFileName(path); Icon = TrayApp.AppIcon(32); FormBorderStyle = FormBorderStyle.Sizable; StartPosition = FormStartPosition.CenterParent; KeyPreview = true;
            ClientSize = new Size(T.Dpi(1180), T.Dpi(800)); MinimumSize = new Size(T.Dpi(900), T.Dpi(640));

            _view = new FrameView { Dock = DockStyle.Fill }; _view.Click += (o, e) => TogglePlay();
            _side = new Panel { Dock = DockStyle.Right, Width = T.Dpi(332), BackColor = t.Window, Padding = new Padding(T.Dpi(14), T.Dpi(10), T.Dpi(6), T.Dpi(6)) };
            _tab = new TSegment("장면", "글자", "소리", "전체") { Dock = DockStyle.Top }; _tab.SelectedIndexChanged += (o, e) => Side();
            var hold = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = t.Window }; _rows = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.Transparent, Padding = new Padding(0, T.Dpi(8), 0, T.Dpi(8)) }; hold.HandleCreated += (o, e) => { if (t.Dark) SetWindowTheme(hold.Handle, "DarkMode_Explorer", null); }; hold.Controls.Add(_rows); _side.Controls.Add(hold); _side.Controls.Add(_tab);

            _bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(T.Dpi(14), T.Dpi(8), T.Dpi(14), T.Dpi(10)), BackColor = t.Window };
            _time = L.Color_("", t.Accent, true); _time.Margin = new Padding(T.Dpi(6), T.Dpi(8), T.Dpi(12), 0); _play = Btn("재생", "\uE768", BtnKind.Primary, TogglePlay);
            var bar = Wrap(_play, _time, Btn("나누기 (S)", "\uE8C6", BtnKind.Normal, () => Do(() => _p.Split(_pos))), Btn("앞 지우기 (Q)", null, BtnKind.Normal, () => TrimAt(true)), Btn("뒤 지우기 (W)", null, BtnKind.Normal, () => TrimAt(false)), Btn("지우기 (Del)", "\uE74D", BtnKind.Normal, Remove),
                Btn("앞으로 옮기기", "\uE72B", BtnKind.Normal, () => MoveClip(-1)), Btn("뒤로 옮기기", "\uE72A", BtnKind.Normal, () => MoveClip(1)), Btn("영상 추가", "\uE710", BtnKind.Normal, AddVideo), Btn("글자 추가 (T)", "\uE8D2", BtnKind.Normal, AddText), Btn("되돌리기", "\uE7A7", BtnKind.Ghost, Undo), Btn("다시 하기", "\uE7A6", BtnKind.Ghost, Redo));
            _bottom.Controls.Add(bar); _film = new FilmBar(this) { Margin = new Padding(0, T.Dpi(6), 0, T.Dpi(2)) }; _bottom.Controls.Add(_film);
            _bottom.Controls.Add(L.Text("필름을 끌어 가운데 선에 맞춥니다 · 휠로 늘이고 줄이기 · 고른 장면의 끝을 끌어 길이 바꾸기 · Space 재생 · ←→ 한 장면씩 (Shift 1초) · Ctrl+Z 되돌리기", true, 1100));
            _targets = QuickShare.Targets(s).Where(x => !x.Gif).ToArray(); _target = new TCombo(230, _targets.Select(x => (object)x.Name).ToArray()) { SelectedIndex = 0 }; _make = Btn("만들기", "\uE8B2", BtnKind.Primary, () => { var _ = Make(); }); _prog = new TProgress(260) { Visible = false, Margin = new Padding(T.Dpi(8), T.Dpi(12), T.Dpi(8), 0) };
            _after = Wrap(); _del = new TCheck("보낸 뒤 삭제 (1분 뒤 휴지통으로)") { Checked = s.ShareDeleteAfter, Margin = new Padding(T.Dpi(6), T.Dpi(6), 0, 0), Visible = false }; _del.CheckedChanged += (o, e) => { _s.ShareDeleteAfter = _del.Checked; var live = RecMixer.Settings?.Invoke(); if (live != null) { live.ShareDeleteAfter = _del.Checked; live.Save(); } };
            _target.SelectedIndexChanged += (o, e) => { _del.Visible = _targets[_target.SelectedIndex].Paste; Hint(); }; var go = Wrap(L.Text("보낼 곳"), _target, _make, _prog, _after, _del); go.Controls[0].Margin = new Padding(0, T.Dpi(8), T.Dpi(8), 0); go.Margin = new Padding(0, T.Dpi(6), 0, 0); _bottom.Controls.Add(go);
            _status = L.Text("", true, 1100); _bottom.Controls.Add(_status);
            Controls.Add(_view); Controls.Add(_side); Controls.Add(_bottom); _view.BringToFront();

            _tick.Tick += (o, e) => OnTick(); _ask.Tick += (o, e) => { _ask.Stop(); LoadFrame(); }; _keep.Tick += (o, e) => { _keep.Stop(); Save(); };
            Resize += (o, e) => Fit(); Shown += (o, e) => { Fit(); Side(); Changed(false); if (again) Say("지난번에 하던 편집을 이어서 엽니다. 처음부터 하려면 전체 탭에서 '처음부터 다시'를 누르세요."); else Hint(); };
            FormClosing += (o, e) => { _cts?.Cancel(); Save(); }; FormClosed += (o, e) => { Stop(); _tick.Dispose(); _ask.Dispose(); _keep.Dispose(); _film.Free(); _view.Free(); };
        }

        TButton Btn(string text, string icon, BtnKind k, Action a) { var b = new TButton(text, k, icon) { Margin = new Padding(0, 0, T.Dpi(6), T.Dpi(4)) }; b.Click += (o, e) => a(); return b; }
        static FlowLayoutPanel Wrap(params Control[] cs) { var f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Padding.Empty, BackColor = Color.Transparent }; f.Controls.AddRange(cs); return f; }
        void Fit() { if (WindowState == FormWindowState.Minimized) return; int w = ClientSize.Width - T.Dpi(30); _film.Width = w; foreach (Control c in _bottom.Controls) if (c is FlowLayoutPanel || c is Label) c.MaximumSize = new Size(w, 0); }
        void Say(string s, Color? c = null) { _status.ForeColor = c ?? T.Cur.SubText; _status.Text = I18n.T(s); }
        void Hint() => Say(_targets[_target.SelectedIndex].Hint);

        // ── 바꾸기 · 되돌리기 ──
        /// <summary>tag 가 같으면 1초 안의 잇단 변화(슬라이더)를 한 번으로 묶는다</summary>
        void Touch(string tag = null) { if (tag != null && tag == _lastTouch && (DateTime.UtcNow - _lastAt).TotalSeconds < 1) { _lastAt = DateTime.UtcNow; return; } _undo.Push(_p.ToJson()); _redo.Clear(); _lastTouch = tag; _lastAt = DateTime.UtcNow; }
        void Do(Func<bool> f) { string was = _p.ToJson(); if (!f()) { Say("여기서는 할 수 없습니다. 장면의 가장자리에 너무 가깝습니다."); return; } _undo.Push(was); _redo.Clear(); _lastTouch = null; _sel = Math.Max(0, _p.At(_pos)); _text = -1; Changed(); Side(); }
        void Back(Stack<string> from, Stack<string> to) { if (from.Count == 0) return; to.Push(_p.ToJson()); _p = DetailProject.FromJson(from.Pop()); _lastTouch = null; _sel = Math.Min(_sel, _p.Clips.Count - 1); _text = Math.Min(_text, _p.Texts.Count - 1); Changed(); Side(); }
        void Undo() => Back(_undo, _redo); void Redo() => Back(_redo, _undo);
        void Changed(bool keep = true) { Stop(); _pos = Math.Max(0, Math.Min(_pos, _p.Length - 0.04)); ShowTime(); _film.Invalidate(); _ask.Stop(); _ask.Start(); if (keep) { _keep.Stop(); _keep.Start(); } }
        void Save() { bool same = _p.Clips.Count == 1 && _p.Texts.Count == 0 && _undo.Count == 0; if (!same) Detail.Keep(_path, _p); }
        void TrimAt(bool head) { double st = _p.Start(Math.Max(0, _p.At(_pos))); Do(() => _p.Trim(_pos, head)); if (head) Seek(st); }
        void Remove()
        {
            if (_text >= 0) { Touch(); _p.Texts.RemoveAt(_text); _text = -1; Changed(); Side(); return; }
            if (_sel < 0) return; if (_p.Clips.Count < 2) { Say("마지막 장면은 지울 수 없습니다."); return; } Touch(); double st = _p.Start(_sel); _p.Clips.RemoveAt(_sel); if (_p.Clips.Count > 0) _p.Clips[0].Trans = 0; _sel = Math.Min(_sel, _p.Clips.Count - 1); _pos = st; Changed(); Side();
        }
        void MoveClip(int d) { int to = _sel + d; if (_sel < 0 || to < 0 || to >= _p.Clips.Count) return; Touch(); var c = _p.Clips[_sel]; _p.Clips.RemoveAt(_sel); _p.Clips.Insert(to, c); _p.Clips[0].Trans = 0; _sel = to; _pos = _p.Start(to) + 0.01; Changed(); Side(); }

        void AddVideo()
        {
            using (var f = new OpenFileDialog { Title = I18n.T("이어 붙일 영상 고르기"), Filter = I18n.T("영상 파일 고르기") + "|*.mp4;*.mkv;*.mov;*.ts;*.webm;*.avi", InitialDirectory = Path.GetDirectoryName(_path), Multiselect = true }) if (f.ShowDialog(this) == DialogResult.OK) AddFiles(f.FileNames);
        }
        internal void AddFiles(string[] files)
        {
            var bad = new List<string>(); string was = _p.ToJson(); int at = Math.Min(_sel, _p.Clips.Count - 1) + 1, first = at;
            foreach (var x in files) { double d = ClipLibrary.ProbeDuration(_s, x); if (d < 0.2 || QuickShare.ProbeSize(_s, x, out _).IsEmpty) { bad.Add(Path.GetFileName(x)); continue; } _p.Clips.Insert(at++, new DetailClip { File = x, In = 0, Out = d }); }
            if (at > first) { _undo.Push(was); _redo.Clear(); _sel = first; _text = -1; _pos = _p.Start(first) + 0.01; Changed(); Side(); } if (bad.Count > 0) Say(I18n.T("이 영상을 읽을 수 없습니다") + ": " + string.Join(", ", bad), T.Cur.Danger);
        }
        void AddText() { Touch(); _p.Texts.Add(new DetailText { From = _pos, To = Math.Min(_p.Length, _pos + 3), Text = I18n.T("글자를 입력하세요") }); _text = _p.Texts.Count - 1; if (_p.Texts[_text].To - _pos < 0.5) { _p.Texts[_text].From = Math.Max(0, _p.Length - 2); _p.Texts[_text].To = _p.Length; } _tab.SelectedIndex = 1; Changed(); Side(); _rows.Controls.OfType<TInput>().FirstOrDefault()?.Box.SelectAll(); _rows.Controls.OfType<TInput>().FirstOrDefault()?.Box.Focus(); }

        // ── 미리 보기 ──
        void Seek(double t, bool now = false) { Stop(); _pos = Math.Max(0, Math.Min(t, _p.Length - 0.04)); ShowTime(); _film.Invalidate(); if (now || !_ask.Enabled) _ask.Start(); }
        void ShowTime() => _time.Text = ClipLibrary.Clock(_pos) + "." + ((int)(_pos * 10) % 10) + " / " + ClipLibrary.Clock(_p.Length);
        async void LoadFrame()
        {
            if (_busyFrame) { _againFrame = true; return; } _busyFrame = true;
            try { var p = DetailProject.FromJson(_p.ToJson()); double t = _pos; var b = await Task.Run(() => { try { return Detail.Frame(_s, p, _src, t, FrameView.W, FrameView.H); } catch (Exception ex) { Log.Write("세세하게: 미리 보기 실패 " + ex.Message); return null; } }); if (!IsDisposed && b != null && _pl == null) _view.Put(b); }
            finally { _busyFrame = false; if (_againFrame && !IsDisposed) { _againFrame = false; LoadFrame(); } }
        }
        void TogglePlay()
        {
            if (_pl != null) { Stop(); _ask.Start(); return; } if (_cts != null) return; if (_pos > _p.Length - 0.2) _pos = 0;
            try { _pl = Detail.Play(_s, _p, _src, _pos, FrameView.W, FrameView.H); } catch (Exception ex) { Say("재생 실패: " + ex.Message, T.Cur.Danger); return; }
            _play.Text = "멈춤"; _play.Icon = "\uE769"; _play.Invalidate(); _tick.Start();
        }
        void Stop() { if (_pl == null) return; _tick.Stop(); _pl.Dispose(); _pl = null; _play.Text = "재생"; _play.Icon = "\uE768"; _play.Invalidate(); }
        void OnTick()
        {
            if (_pl == null) return; var b = _pl.Take(); if (b != null) { _view.Put(b); _pos = Math.Min(_p.Length, _pl.Pos); ShowTime(); _film.Invalidate(); int i = _p.At(_pos); if (i != _sel && _text < 0 && _tab.SelectedIndex == 0) _sel = i; }
            if (_pl.Ended) { bool bad = _pl.Failed; Stop(); if (bad) Say("미리 보기를 만들지 못했습니다 (로그 확인)", T.Cur.Danger); Side(); }
        }

        // ── 오른쪽 ──
        void Side()
        {
            if (_building) return; _building = true; _rows.SuspendLayout(); foreach (Control c in _rows.Controls.Cast<Control>().ToList()) c.Dispose(); _rows.Controls.Clear();
            try { switch (_tab.SelectedIndex) { case 0: SideClip(); break; case 1: SideText(); break; case 2: SideSound(); break; default: SideAll(); break; } }
            finally { _rows.ResumeLayout(); _building = false; }
        }
        void Head(string s) { var h = L.Text(s); h.Font = T.Cur.Bold; h.Margin = new Padding(0, T.Dpi(8), 0, T.Dpi(2)); _rows.Controls.Add(h); }
        void Note(string s) => _rows.Controls.Add(L.Text(s, true, 284));
        void Slide(string name, int min, int max, int v, Action<int> set, Func<int, string> fmt = null)
        {
            var l = L.Text(name); l.Margin = new Padding(0, T.Dpi(6), 0, 0); _rows.Controls.Add(l); var s = new TSlider(min, max, 284) { Margin = new Padding(0, 0, 0, T.Dpi(2)) }; if (fmt != null) s.Format = fmt; s.Value = v; s.ValueChanged += (o, e) => { Touch(name); set(s.Value); Changed(); }; _rows.Controls.Add(s);
        }
        void Pick(string name, string[] items, int v, Action<int> set)
        {
            var l = L.Text(name); l.Margin = new Padding(0, T.Dpi(6), 0, T.Dpi(2)); _rows.Controls.Add(l); var c = new TCombo(284, items) { SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, v)) }; c.SelectedIndexChanged += (o, e) => { Touch(); set(c.SelectedIndex); Changed(); }; _rows.Controls.Add(c);
        }
        void Tick(string name, bool v, Action<bool> set) { var c = new TCheck(name) { Checked = v, Margin = new Padding(0, T.Dpi(6), 0, 0) }; c.CheckedChanged += (o, e) => { Touch(); set(c.Checked); Changed(); }; _rows.Controls.Add(c); }
        static readonly double[] Speeds = { 0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 4, 8 };
        static string Sgn(int v) => v > 0 ? "+" + v : v.ToString();

        void SideClip()
        {
            if (_sel < 0 || _sel >= _p.Clips.Count) { Note("아래 필름에서 장면을 누르세요."); return; } var c = _p.Clips[_sel]; int ix = _sel;
            Head($"장면 {ix + 1} / {_p.Clips.Count}"); Note(Path.GetFileName(c.File) + $"  ·  {c.Len:0.0}초");
            if (ix > 0) { Pick("앞 장면에서 넘어오기", Detail.Trans.Select(x => x.name).ToArray(), c.Trans, v => { c.Trans = v; BeginInvoke(new Action(Side)); }); if (c.Trans > 0) Slide("넘어오는 시간", 2, 20, (int)Math.Round(c.TransLen * 10), v => c.TransLen = v / 10.0, v => (v / 10.0).ToString("0.0") + I18n.T("초")); }
            int sp = Array.IndexOf(Speeds, Speeds.OrderBy(x => Math.Abs(x - c.Speed)).First()); Pick("빠르기", Speeds.Select(x => x + "×").ToArray(), sp, v => { c.Speed = Speeds[v]; BeginInvoke(new Action(Side)); });
            Slide("이 장면의 소리", 0, 200, c.Vol, v => c.Vol = v); Head("화면"); Slide("화면 확대", 100, 400, c.Scale, v => c.Scale = v); Slide("볼 곳: 왼쪽 ↔ 오른쪽", 0, 100, c.PX, v => c.PX = v); Slide("볼 곳: 위 ↔ 아래", 0, 100, c.PY, v => c.PY = v);
            Pick("움직임", new[] { "없음", "천천히 다가가기", "천천히 물러나기" }, c.Move, v => c.Move = v); Head("색 맞추기"); Slide("밝기", -100, 100, c.Bright, v => c.Bright = v, Sgn); Slide("대비", -100, 100, c.Contrast, v => c.Contrast = v, Sgn); Slide("색 진하기", -100, 100, c.Color, v => c.Color = v, Sgn);
            _rows.Controls.Add(Btn("모든 장면을 이 색으로", null, BtnKind.Ghost, () => { Touch(); foreach (var x in _p.Clips) { x.Bright = c.Bright; x.Contrast = c.Contrast; x.Color = c.Color; } Changed(); }));
        }

        void SideText()
        {
            if (_text < 0 || _text >= _p.Texts.Count) { Note("글자 추가를 누르면 가운데 선 자리부터 3초 동안 보입니다. 필름 아래의 글자 칸을 누르면 여기서 고칩니다."); _rows.Controls.Add(Btn("글자 추가 (T)", "\uE8D2", BtnKind.Primary, AddText)); return; }
            var x = _p.Texts[_text]; Head("글자"); var box = new TInput(284, new TextBox { Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.None }) { Height = T.Fh(74), Text = x.Text.Replace("\n", "\r\n") }; box.Box.MaxLength = 300; box.Box.TextChanged += (o, e) => { Touch("text"); x.Text = box.Box.Text.Replace("\r\n", "\n"); Changed(); }; _rows.Controls.Add(box);
            var l = L.Text("글자 자리"); l.Margin = new Padding(0, T.Dpi(8), 0, T.Dpi(2)); _rows.Controls.Add(l); var pos = new PosPicker(x.Pos); pos.SelectedChanged += (o, e) => { Touch(); x.Pos = pos.Selected; Changed(); }; _rows.Controls.Add(pos); Slide("크기", 2, 30, x.Size, v => x.Size = v);
            Pick("색깔", new[] { "흰색", "노랑", "빨강", "초록", "파랑", "검정" }, x.Color, v => x.Color = v); Pick("모양", new[] { "글자 테두리", "뒤에 상자" }, x.Style, v => x.Style = v); Tick("부드럽게 나타났다 사라지기", x.Fade, v => x.Fade = v); Note("나오는 때와 길이는 필름 아래의 글자 칸을 끌어서 바꿉니다."); _rows.Controls.Add(Btn("이 글자 지우기", "\uE74D", BtnKind.Ghost, Remove));
        }

        void SideSound()
        {
            Head("음악"); bool on = !string.IsNullOrEmpty(_p.Music); Note(on ? Path.GetFileName(_p.Music) : "영상 전체에 깔 음악을 고릅니다. 짧으면 되풀이하고 끝에서 작아집니다.");
            _rows.Controls.Add(Wrap(Btn(on ? "다른 음악" : "음악 고르기", "\uE8D6", on ? BtnKind.Normal : BtnKind.Primary, PickMusic), on ? Btn("빼기", null, BtnKind.Ghost, () => { Touch(); _p.Music = null; Changed(); BeginInvoke(new Action(Side)); }) : new Control { Size = Size.Empty }));
            if (on) { Slide("음악 크기", 0, 200, _p.MusicVol, v => _p.MusicVol = v); double d = Math.Max(1, ClipLibrary.ProbeDuration(_s, _p.Music)); Slide("음악을 시작할 곳", 0, (int)d, (int)Math.Min(d, _p.MusicFrom), v => _p.MusicFrom = v, v => ClipLibrary.Clock(v)); Tick("영상 소리가 크면 음악을 줄이기", _p.Duck, v => _p.Duck = v); }
            Head("내 마이크 · 게임 소리"); if (!_split) { Note("2채널 녹화로 저장한 영상에서만 따로 조절할 수 있습니다."); return; } Slide("내 마이크", 0, 200, _p.MicVol, v => _p.MicVol = v); Slide("게임 · 시스템", 0, 200, _p.GameVol, v => _p.GameVol = v);
        }
        void PickMusic() { using (var f = new OpenFileDialog { Title = I18n.T("음악 고르기"), Filter = I18n.T("소리 파일") + "|*.mp3;*.m4a;*.aac;*.wav;*.flac;*.ogg;*.opus;*.wma" }) if (f.ShowDialog(this) == DialogResult.OK) SetMusic(f.FileName); }
        internal void SetMusic(string f) { if (ClipLibrary.AudioTrackCount(_s, f) < 1) { Say("이 파일에서 소리를 찾지 못했습니다.", T.Cur.Danger); return; } Touch(); _p.Music = f; _p.MusicFrom = 0; Changed(); BeginInvoke(new Action(Side)); }

        void SideAll()
        {
            Head("화면 모양"); Pick("비율", new[] { "원본 그대로", "16:9 (가로)", "9:16 (세로 · 쇼츠)", "1:1 (정사각)", "4:5 (인스타 피드)" }, _p.Shape, v => { _p.Shape = v; BeginInvoke(new Action(Side)); });
            if (_p.Shape > 0) { Pick("남는 곳", new[] { "꽉 채우기 (옆이 잘림)", "흐린 배경", "검은 여백" }, _p.Fit, v => _p.Fit = v); if (_p.Fit == 0) Note("어디를 남길지는 장면 탭의 '볼 곳'으로 정합니다."); }
            Head("처음과 끝"); Tick("검은 화면에서 시작", _p.FadeIn, v => _p.FadeIn = v); Tick("검은 화면으로 끝", _p.FadeOut, v => _p.FadeOut = v);
            Head("편집"); _rows.Controls.Add(Btn("처음부터 다시", "\uE72C", BtnKind.Ghost, () => { Touch(); _p = new DetailProject(); _p.Clips.Add(new DetailClip { File = _path, In = 0, Out = Math.Max(0.2, ClipLibrary.ProbeDuration(_s, _path)) }); _sel = 0; _text = -1; _pos = 0; Changed(); Side(); })); Note("하던 편집은 이 클립에 기억됩니다. 원본 영상은 바뀌지 않습니다.");
        }

        // ── 만들기 ──
        async Task Make()
        {
            if (_cts != null) { _cts.Cancel(); return; } Stop(); var tg = _targets[_target.SelectedIndex];
            if (tg.MaxSeconds > 0 && _p.Length > tg.MaxSeconds && I18n.Box(this, I18n.T($"{tg.Name} 길이 한도({tg.MaxSeconds}초)를 넘습니다. 그래도 만들까요?"), "Rewynd", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            _cts = new CancellationTokenSource(); _make.Text = "취소"; _make.Kind = BtnKind.Danger; _make.Fit(); _make.Invalidate(); _prog.Visible = true; _prog.Value = 0; _after.Controls.Clear(); Say("만드는 중…"); Save();
            try
            {
                var p = DetailProject.FromJson(_p.ToJson()); string r = ResultPath = await Detail.Export(_s, p, _src, _fps, tg, new Progress<double>(v => { if (_cts != null && !IsDisposed) { _prog.Value = v; _status.Text = I18n.T($"만드는 중… {v * 100:0}%"); } }), _cts.Token); if (IsDisposed) return;
                string msg = I18n.T($"✓ 만들었습니다: {Path.GetFileName(r)} ({new FileInfo(r).Length / 1048576.0:0.0}MB)");
                if (tg.Paste) { try { Share.CopyFileToClipboard(r); msg += "\n" + I18n.T("클립보드에 넣었습니다. 채팅창에 붙여넣기(Ctrl+V) 하세요."); } catch (IOException ex) { msg += "\n" + ex.Message; } if (_del.Checked) { SentCleanup.Schedule(r); msg += "\n" + I18n.T($"전송 후 삭제: {SentCleanup.DelaySeconds}초 뒤 이 파일을 휴지통으로 옮깁니다."); } }
                _status.ForeColor = T.Cur.Good; _status.Text = msg; if (tg.Url != null) _after.Controls.Add(Btn(tg.Discord ? "디스코드 열기" : I18n.T($"{tg.Name} 업로드 페이지 열기"), "\uE8A7", BtnKind.Primary, () => { QuickShare.OpenUrl(tg.Url); QuickShare.RevealInExplorer(r); }));
                _after.Controls.Add(Btn("만든 영상 재생", "\uE768", BtnKind.Normal, () => QuickShare.OpenUrl(r))); _after.Controls.Add(Btn("폴더에서 보기", "\uE838", BtnKind.Normal, () => QuickShare.RevealInExplorer(r)));
            }
            catch (OperationCanceledException) { if (!IsDisposed) Say("취소했습니다."); }
            catch (Exception ex) { if (!IsDisposed) { Log.Write("세세하게: 만들기 실패 " + ex.Message); _status.ForeColor = T.Cur.Danger; _status.Text = I18n.T("실패: ") + ex.Message; } }
            finally { _cts = null; if (!IsDisposed) { _prog.Visible = false; _make.Text = "만들기"; _make.Kind = BtnKind.Primary; _make.Fit(); _make.Invalidate(); } }
        }

        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (k == (Keys.Control | Keys.Z) && !(ActiveControl is TextBox)) { Undo(); return true; } if ((k == (Keys.Control | Keys.Y) || k == (Keys.Control | Keys.Shift | Keys.Z)) && !(ActiveControl is TextBox)) { Redo(); return true; }
            bool typing = Typing(this); if (k == Keys.Escape) { if (typing) { _film.Focus(); return true; } Close(); return true; } if (typing) return base.ProcessCmdKey(ref m, k);
            switch (k)
            {
                case Keys.Space: TogglePlay(); return true; case Keys.S: Do(() => _p.Split(_pos)); return true; case Keys.Q: TrimAt(true); return true; case Keys.W: TrimAt(false); return true; case Keys.Delete: Remove(); return true; case Keys.T: AddText(); return true;
                case Keys.Left: Seek(_pos - 1 / 30.0); return true; case Keys.Right: Seek(_pos + 1 / 30.0); return true; case Keys.Shift | Keys.Left: Seek(_pos - 1); return true; case Keys.Shift | Keys.Right: Seek(_pos + 1); return true; case Keys.Home: Seek(0); return true; case Keys.End: Seek(_p.Length); return true;
            }
            return base.ProcessCmdKey(ref m, k);
        }
        static bool Typing(ContainerControl f) { Control c = f.ActiveControl; while (c is ContainerControl q && q.ActiveControl != null) c = q.ActiveControl; return c is TextBox; }

        /// <summary>필름: 가운데가 '지금'. 위 장면 · 가운데 글자 · 아래 음악</summary>
        sealed class FilmBar : Control
        {
            readonly DetailEditor _e; double _k = 60; int _x0, _mode; double _v0, _v1; bool _moved; readonly Dictionary<string, Image> _pics = new Dictionary<string, Image>(); readonly Queue<(string file, int sec, string key)> _want = new Queue<(string, int, string)>(); bool _loading, _dead;
            public FilmBar(DetailEditor e) { _e = e; SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true); Height = T.Dpi(134); Width = T.Dpi(1100); Cursor = Cursors.Hand; AccessibleName = I18n.T("필름"); }
            public void Free() { _dead = true; foreach (var x in _pics.Values) x?.Dispose(); _pics.Clear(); }
            double K => T.Dpi(1000) / 1000.0 * _k; float X(double t) => (float)(Width / 2.0 + (t - _e._pos) * K); double At(int x) => _e._pos + (x - Width / 2.0) / K;
            Rectangle ClipRow => new Rectangle(0, T.Dpi(16), Width, T.Dpi(66)); Rectangle TextRow => new Rectangle(0, T.Dpi(86), Width, T.Dpi(24)); Rectangle MusicRow => new Rectangle(0, T.Dpi(113), Width, T.Dpi(16));
            int TextAt(Point p) { if (p.Y < TextRow.Top || p.Y > TextRow.Bottom) return -1; double t = At(p.X), m = T.Dpi(5) / K; for (int i = _e._p.Texts.Count - 1; i >= 0; i--) if (t >= _e._p.Texts[i].From - m && t <= _e._p.Texts[i].To + m) return i; return -1; }
            /// <summary>1 = 고른 장면의 앞 끝, 2 = 뒤 끝, 4 · 5 = 글자의 앞 · 뒤 끝</summary>
            int Edge(Point p)
            {
                int m = T.Dpi(7); int q = TextAt(p); if (q >= 0) { var t = _e._p.Texts[q]; return Math.Abs(X(t.From) - p.X) <= m ? 4 : Math.Abs(X(t.To) - p.X) <= m ? 5 : 0; }
                if (!ClipRow.Contains(p) || _e._sel < 0 || _e._sel >= _e._p.Clips.Count || _e._text >= 0) return 0; double s = _e._p.Start(_e._sel); return Math.Abs(X(s) - p.X) <= m ? 1 : Math.Abs(X(s + _e._p.Clips[_e._sel].Len) - p.X) <= m ? 2 : 0;
            }
            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return; Focus(); _x0 = e.X; _moved = false; _mode = Edge(e.Location); int q = TextAt(e.Location); if (q >= 0) { _e._text = q; if (_e._tab.SelectedIndex != 1) _e._tab.SelectedIndex = 1; else _e.Side(); var t = _e._p.Texts[q]; _v0 = t.From; _v1 = t.To; if (_mode == 0) _mode = 3; Invalidate(); return; }
                if (_mode == 1 || _mode == 2) { var c = _e._p.Clips[_e._sel]; _v0 = c.In; _v1 = c.Out; } else { _mode = 0; _v0 = _e._pos; }
            }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) { Cursor = Edge(e.Location) > 0 ? Cursors.SizeWE : Cursors.Hand; return; } if (!_moved && Math.Abs(e.X - _x0) < T.Dpi(3)) return; bool first = !_moved; _moved = true; double d = (e.X - _x0) / K;
                if (_mode == 0) { _e.Seek(_v0 - d); return; } if (first) _e.Touch();
                if (_mode <= 2) { var c = _e._p.Clips[_e._sel]; double dur = ClipLibrary.ProbeDuration(_e._s, c.File); if (_mode == 1) c.In = Math.Max(0, Math.Min(_v0 + d * c.Speed, c.Out - 0.1 * c.Speed)); else c.Out = Math.Min(Math.Max(dur, _v1), Math.Max(_v1 + d * c.Speed, c.In + 0.1 * c.Speed)); }
                else { var t = _e._p.Texts[_e._text]; double len = _v1 - _v0, all = _e._p.Length; if (_mode == 3) { t.From = Math.Max(0, Math.Min(_v0 + d, all - 0.2)); t.To = t.From + len; } else if (_mode == 4) t.From = Math.Max(0, Math.Min(_v0 + d, t.To - 0.2)); else t.To = Math.Max(t.From + 0.2, _v1 + d); }
                _e.Changed();
            }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (_moved || e.Button != MouseButtons.Left) { if (_moved && _mode > 0) _e.Side(); _mode = 0; return; } _mode = 0; if (!ClipRow.Contains(e.Location)) return; double t = At(e.X); if (t < 0 || t > _e._p.Length) return; _e._sel = _e._p.At(t); _e._text = -1; if (_e._tab.SelectedIndex != 0) _e._tab.SelectedIndex = 0; else _e.Side(); Invalidate();
            }
            protected override void OnMouseWheel(MouseEventArgs e) { _k = Math.Max(4, Math.Min(400, _k * (e.Delta > 0 ? 1.25 : 0.8))); Invalidate(); if (e is HandledMouseEventArgs h) h.Handled = true; }

            Image Pic(string file, int sec)
            {
                string key = file + "|" + sec; if (_pics.TryGetValue(key, out var im)) return im; _pics[key] = null; if (_pics.Count > 600) { foreach (var x in _pics.Values) x?.Dispose(); _pics.Clear(); _pics[key] = null; } _want.Enqueue((file, sec, key)); if (!_loading) Load_(); return null;
            }
            async void Load_()
            {
                _loading = true; while (_want.Count > 0 && !_dead) { var w = _want.Dequeue(); string f = await Task.Run(() => { try { return ClipLibrary.FrameAt(_e._s, w.file, w.sec, 200); } catch { return null; } }); if (_dead) break; if (f != null) try { using (var fs = File.OpenRead(f)) using (var t = Image.FromStream(fs)) _pics[w.key] = new Bitmap(t); Invalidate(); } catch { } } _loading = false;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var t = T.Cur; var g = e.Graphics; var p = _e._p; using (var b = new SolidBrush(T.BackOf(Parent))) g.FillRectangle(b, ClientRectangle); using (var b = new SolidBrush(t.Surface2)) { g.FillRectangle(b, ClipRow); g.FillRectangle(b, TextRow); g.FillRectangle(b, MusicRow); }
                // 눈금
                double step = new double[] { 0.5, 1, 2, 5, 10, 30, 60, 120, 300 }.FirstOrDefault(x => x * K >= T.Dpi(64)); if (step == 0) step = 600; for (double s = Math.Max(0, Math.Floor(At(0) / step) * step); s <= Math.Min(p.Length, At(Width)); s += step) TextRenderer.DrawText(g, ClipLibrary.Clock(s) + (step < 1 && s % 1 > 0.1 ? ".5" : ""), t.Small, new Point((int)X(s) - T.Dpi(12), 0), t.SubText, TextFormatFlags.NoPadding);
                for (int i = 0; i < p.Clips.Count; i++)
                {
                    var c = p.Clips[i]; double st = p.Start(i); float x = X(st), x2 = X(st + c.Len); if (x2 < 0 || x > Width) continue; var r = new RectangleF(x + 1, ClipRow.Top, Math.Max(2, x2 - x - 2), ClipRow.Height);
                    var old = g.Save(); g.SetClip(r, CombineMode.Intersect); using (var b = new SolidBrush(Color.FromArgb(36, 36, 42))) g.FillRectangle(b, r); int w = T.Dpi(117);
                    for (float q = x; q < x2; q += w) { if (q + w < 0) continue; if (q > Width) break; int sec = (int)Math.Round(c.In + (q - x + w / 2f) / K * c.Speed); sec = (int)Math.Max(Math.Ceiling(c.In), Math.Min(sec, Math.Floor(c.Out))); var im = Pic(c.File, sec); if (im != null) { float iw = r.Height * im.Width / im.Height; g.DrawImage(im, q, r.Top, Math.Max(w, iw), r.Height); } }
                    string cap = (i + 1).ToString() + (Math.Abs(c.Speed - 1) > 0.01 ? "  " + c.Speed + "×" : "") + (c.Vol == 0 ? "  " + I18n.T("소리 없음") : ""); var cs = TextRenderer.MeasureText(cap, t.Small); using (var b = new SolidBrush(Color.FromArgb(170, 0, 0, 0))) g.FillRectangle(b, Math.Max(r.Left, 0), r.Bottom - cs.Height - T.Dpi(2), cs.Width + T.Dpi(4), cs.Height + T.Dpi(2)); TextRenderer.DrawText(g, cap, t.Small, new Point((int)Math.Max(r.Left, 0) + T.Dpi(3), (int)r.Bottom - cs.Height - T.Dpi(1)), Color.White, TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping); g.Restore(old);
                    if (i == _e._sel && _e._text < 0) using (var n = new Pen(t.Accent, T.Dpi(3))) g.DrawRectangle(n, r.X, r.Y + 1, r.Width, r.Height - 2);
                }
                Theme.HQ(g); for (int i = 1; i < p.Clips.Count; i++) if (p.Clips[i].Trans > 0) { float x = X(p.Start(i) + p.Overlap(i) / 2), y = ClipRow.Top + ClipRow.Height / 2f, q = T.Dpi(9); using (var b = new SolidBrush(t.Accent)) g.FillPolygon(b, new[] { new PointF(x, y - q), new PointF(x + q, y), new PointF(x, y + q), new PointF(x - q, y) }); }
                for (int i = 0; i < p.Texts.Count; i++) { var x = p.Texts[i]; var r = new Rectangle((int)X(x.From), TextRow.Top + 1, Math.Max(4, (int)(X(x.To) - X(x.From))), TextRow.Height - 2); if (r.Right < 0 || r.Left > Width) continue; bool on = i == _e._text; using (var b = new SolidBrush(on ? t.Accent : t.Surface)) g.FillRectangle(b, r); using (var n = new Pen(on ? t.Accent : t.Border)) g.DrawRectangle(n, r); TextRenderer.DrawText(g, x.Text.Replace("\n", " "), t.Small, Rectangle.Inflate(Rectangle.FromLTRB(Math.Max(0, r.Left), r.Top, r.Right, r.Bottom), -T.Dpi(4), 0), on ? t.AccentText : t.Text, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix); }
                if (!string.IsNullOrEmpty(p.Music)) { var r = new Rectangle((int)X(0), MusicRow.Top, (int)(p.Length * K), MusicRow.Height); using (var b = new SolidBrush(Color.FromArgb(90, t.Good))) g.FillRectangle(b, r); TextRenderer.DrawText(g, "♪ " + Path.GetFileName(p.Music), t.Small, Rectangle.FromLTRB(Math.Max(0, r.Left) + T.Dpi(4), r.Top, Math.Min(Width, r.Right), r.Bottom), t.Text, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix); }
                // '지금' 선
                int cx = Width / 2; using (var n = new Pen(t.Rec, T.Dpi(2))) g.DrawLine(n, cx, T.Dpi(8), cx, Height); using (var b = new SolidBrush(t.Rec)) g.FillPolygon(b, new[] { new Point(cx - T.Dpi(6), T.Dpi(4)), new Point(cx + T.Dpi(6), T.Dpi(4)), new Point(cx, T.Dpi(13)) });
            }
        }

        // ── 시험용 ──
        internal DetailProject DevProject => _p; internal string DevStatus => _status.Text; internal Task DevMake(int target) { _target.SelectedIndex = target; return Make(); } internal void DevSeek(double t) => Seek(t, true); internal void DevTab(int i) => _tab.SelectedIndex = i; internal void DevPlay() => TogglePlay(); internal void DevText(string s) { AddText(); _p.Texts[_text].Text = s; Changed(); Side(); } internal double DevPos => _pos; internal string DevPlayer => _pl == null ? "멈춤" : _pl.DevState; internal void DevSelect(int i) { _sel = i; _text = -1; _tab.SelectedIndex = 0; Side(); _film.Invalidate(); } internal void DevChanged() { Changed(); Side(); }
    }
}
