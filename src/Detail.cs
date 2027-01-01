using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ReplayLite
{
    /// <summary>세세하게 편집: 장면 하나 (원본은 건드리지 않고 쓸 곳만 적어 둔다)</summary>
    [DataContract]
    public sealed class DetailClip
    {
        [DataMember] public string File;
        /// <summary>원본에서 쓸 곳 (초)</summary>
        [DataMember] public double In, Out;
        [DataMember] public double Speed = 1;
        [DataMember] public int Vol = 100;
        /// <summary>100 = 그대로, 200 = 두 배로 크게. PX · PY 는 어디를 볼지 (0 왼쪽 · 위 ~ 100 오른쪽 · 아래)</summary>
        [DataMember] public int Scale = 100, PX = 50, PY = 50;
        /// <summary>0 없음 · 1 천천히 다가가기 · 2 천천히 물러나기</summary>
        [DataMember] public int Move;
        /// <summary>색 보정 -100 ~ 100</summary>
        [DataMember] public int Bright, Contrast, Color;
        /// <summary>앞 장면에서 넘어오는 방법 (Detail.Trans 의 번호, 0 = 바로)</summary>
        [DataMember] public int Trans;
        [DataMember] public double TransLen = 0.5;
        public double Len => Math.Max(0.02, (Out - In) / Speed);
        public DetailClip Copy() => (DetailClip)MemberwiseClone();
    }

    [DataContract]
    public sealed class DetailText
    {
        [DataMember] public double From, To;
        [DataMember] public string Text = "";
        /// <summary>자리 0~8 (왼쪽 위 ~ 오른쪽 아래), 크기 = 화면 높이의 %</summary>
        [DataMember] public int Pos = 7, Size = 7;
        [DataMember] public int Color, Style;
        [DataMember] public bool Fade = true;
    }

    [DataContract]
    public sealed class DetailProject
    {
        [DataMember] public List<DetailClip> Clips = new List<DetailClip>();
        [DataMember] public List<DetailText> Texts = new List<DetailText>();
        [DataMember] public string Music;
        [DataMember] public double MusicFrom;
        [DataMember] public int MusicVol = 40;
        [DataMember] public bool Duck = true, FadeIn, FadeOut;
        /// <summary>0 원본 · 1 16:9 · 2 9:16 · 3 1:1 · 4 4:5</summary>
        [DataMember] public int Shape;
        /// <summary>모양이 다를 때: 0 꽉 채우기 · 1 흐린 배경 · 2 검은 여백</summary>
        [DataMember] public int Fit;
        /// <summary>2채널 녹화에서만: 내 마이크 · 게임 소리 (%)</summary>
        [DataMember] public int MicVol = 100, GameVol = 100;

        static readonly DataContractJsonSerializer Ser = new DataContractJsonSerializer(typeof(DetailProject));
        public string ToJson() { using (var m = new MemoryStream()) { Ser.WriteObject(m, this); return Encoding.UTF8.GetString(m.ToArray()); } }
        public static DetailProject FromJson(string s) { using (var m = new MemoryStream(Encoding.UTF8.GetBytes(s))) return (DetailProject)Ser.ReadObject(m); }

        /// <summary>i 번 장면으로 넘어올 때 겹치는 길이: 앞뒤 장면의 절반을 넘지 않는다</summary>
        public double Overlap(int i) => i <= 0 || i >= Clips.Count || Clips[i].Trans <= 0 ? 0 : Math.Max(0, Math.Min(Clips[i].TransLen, Math.Min(Clips[i - 1].Len, Clips[i].Len) / 2 - 0.02));
        public double Start(int i) { double t = 0; for (int k = 0; k < i; k++) t += Clips[k].Len - Overlap(k + 1); return t; }
        public double Length => Clips.Count == 0 ? 0 : Start(Clips.Count - 1) + Clips[Clips.Count - 1].Len;
        /// <summary>t 초에 보이는 장면 (겹친 곳은 뒤 장면)</summary>
        public int At(double t) { for (int i = Clips.Count - 1; i > 0; i--) if (t >= Start(i) - 1e-6) return i; return Clips.Count > 0 ? 0 : -1; }

        /// <summary>t 초에서 둘로 나눈다. 가장자리에 너무 가까우면 false</summary>
        public bool Split(double t)
        {
            int i = At(t); if (i < 0) return false; double at = t - Start(i); var c = Clips[i]; if (at < 0.1 || c.Len - at < 0.1) return false;
            var b = c.Copy(); double cut = c.In + at * c.Speed; c.Out = cut; b.In = cut; b.Trans = 0; Clips.Insert(i + 1, b); return true;
        }
        /// <summary>지금 자리 앞(head) 또는 뒤를 그 장면에서 지운다</summary>
        public bool Trim(double t, bool head)
        {
            int i = At(t); if (i < 0) return false; double at = t - Start(i); var c = Clips[i]; if (at < 0.1 || c.Len - at < 0.1) return false;
            if (head) c.In += at * c.Speed; else c.Out = c.In + at * c.Speed; return true;
        }
    }

    /// <summary>세세하게 편집의 엔진: 미리 보기와 내보내기가 같은 필터 그래프를 써서 보이는 대로 나온다. 모두 FFmpeg 하나로 (엔진을 따로 싣지 않아 앱이 커지지 않는다)</summary>
    public static class Detail
    {
        /// <summary>장면 넘김: 이름, FFmpeg xfade 이름</summary>
        public static readonly (string name, string id)[] Trans = { ("바로", null), ("겹쳐서", "fade"), ("검게", "fadeblack"), ("하얗게", "fadewhite"), ("옆으로 밀기", "slideleft"), ("위로 밀기", "slideup"), ("닦아 내기", "wipeleft"), ("동그랗게", "circleopen"), ("확 다가가기", "zoomin") };
        public static readonly Color[] Colors = { Color.White, Color.FromArgb(255, 214, 10), Color.FromArgb(255, 92, 92), Color.FromArgb(94, 214, 128), Color.FromArgb(96, 178, 255), Color.FromArgb(20, 20, 24) };
        static string N(double d) => d.ToString("0.#####", CultureInfo.InvariantCulture);

        /// <summary>완성될 크기. 높이를 주면 그 높이로 맞춘다 (짝수)</summary>
        public static Size Canvas(DetailProject p, Size src, int height = 0)
        {
            if (src.Width <= 0 || src.Height <= 0) src = new Size(1920, 1080);
            double w = src.Width, h = src.Height, r = p.Shape == 1 ? 16 / 9.0 : p.Shape == 2 ? 9 / 16.0 : p.Shape == 3 ? 1 : p.Shape == 4 ? 4 / 5.0 : w / h;
            // 긴 쪽이 아니라 짧은 쪽을 지킨다: 1080p 를 세로로 바꾸면 1080×1920
            double s = Math.Min(w, h); if (r >= 1) { h = s; w = s * r; } else { w = s; h = s / r; }
            if (height > 0) { w = height * r; h = height; }
            return new Size(Math.Max(2, (int)Math.Round(w / 2) * 2), Math.Max(2, (int)Math.Round(h / 2) * 2));
        }

        public sealed class Graph { public string Inputs, Filter; public double Length, Skip; public bool Audio; }

        static readonly Dictionary<string, int> _tracks = new Dictionary<string, int>();
        static int Tracks(AppSettings s, string f) { lock (_tracks) if (_tracks.TryGetValue(f, out int n)) return n; int k = ClipLibrary.AudioTrackCount(s, f); lock (_tracks) return _tracks[f] = k; }

        /// <summary>from 초부터 끝까지의 그래프 ([vo] · [ao])</summary>
        /// <param name="sound">false = 화면만, null = 둘 다, true = 소리만</param>
        public static Graph Build(AppSettings s, DetailProject p, double from, Size size, int fps, bool? sound = null)
        {
            if (p.Clips.Count == 0) throw new InvalidOperationException(I18n.T("남은 장면이 없습니다"));
            double total = p.Length; from = Math.Max(0, Math.Min(from, total - 0.04)); bool wantV = sound != true, wantA = sound != false; int W = size.Width, H = size.Height;
            // 처음 필요한 장면: 넘김이 걸린 곳이면 겹치기 시작한 자리부터 만들고 남는 앞부분(Skip)은 버린다
            int k = 0; while (k + 1 < p.Clips.Count && from >= p.Start(k) + p.Clips[k].Len - 1e-6) k++;
            double lead = Math.Max(0, from - p.Start(k)), limit = p.Clips[k].Len - p.Overlap(k + 1), skip = 0; if (lead > limit) { skip = lead - limit; lead = limit; }
            if (k > 0 && from < p.Start(k) ) { lead = 0; }
            double zero = p.Start(k) + lead, len = total - zero;
            var inp = new StringBuilder(); var fc = new StringBuilder(); int n = 0; var parts = new List<double>();
            for (int i = k; i < p.Clips.Count; i++)
            {
                var c = p.Clips[i]; double head = i == k ? lead : 0, d = c.Len - head; string f = ClipLibrary.Seekable(s, c.File);
                if (d < 0.02) d = 0.02; parts.Add(d);
                inp.Append($"-ss {N(c.In + head * c.Speed)} -t {N(d * c.Speed + 0.2)} -i \"{f}\" ");
                if (wantV)
                {
                    fc.Append($"[{n}:v:0]setpts=PTS/{N(c.Speed)},fps={fps}:start_time=0,tpad=stop_mode=clone:stop_duration={N(d)},trim=end={N(d)},setpts=PTS-STARTPTS,");
                    double z = Math.Max(1, c.Scale / 100.0), px = c.PX / 100.0, py = c.PY / 100.0;
                    if (z > 1.001) fc.Append($"crop=w='trunc(iw/{N(z)}/2)*2':h='trunc(ih/{N(z)}/2)*2':x='(iw-ow)*{N(px)}':y='(ih-oh)*{N(py)}',");
                    if (p.Shape == 0 || p.Fit == 2) fc.Append($"scale={W}:{H}:force_original_aspect_ratio=decrease:flags=bicubic,pad={W}:{H}:(ow-iw)/2:(oh-ih)/2:black,");
                    else if (p.Fit == 1) fc.Append($"split[bg{i}][fg{i}];[bg{i}]scale={W / 4}:{H / 4}:force_original_aspect_ratio=increase:flags=fast_bilinear,crop={W / 4}:{H / 4},gblur=sigma={N(Math.Max(2, H / 90.0))},eq=brightness=-0.12,scale={W}:{H}:flags=bilinear[bb{i}];[fg{i}]scale={W}:{H}:force_original_aspect_ratio=decrease:flags=bicubic[ff{i}];[bb{i}][ff{i}]overlay=(W-w)/2:(H-h)/2,");
                    else fc.Append($"scale={W}:{H}:force_original_aspect_ratio=increase:flags=bicubic,crop={W}:{H}:x='(iw-ow)*{N(px)}':y='(ih-oh)*{N(py)}',");
                    if (c.Move > 0)
                    {
                        // 떨리지 않게 두 배로 키워 놓고 움직인다
                        string u = $"min(1,(on+{N(head * fps)})/{N(Math.Max(1, c.Len * fps))})", zz = c.Move == 1 ? $"1+0.25*{u}" : $"1.25-0.25*{u}";
                        fc.Append($"scale={W * 2}:{H * 2}:flags=bilinear,zoompan=z='{zz}':x='(iw-iw/zoom)*{N(px)}':y='(ih-ih/zoom)*{N(py)}':d=1:s={W}x{H}:fps={fps},");
                    }
                    if (c.Bright != 0 || c.Contrast != 0 || c.Color != 0) fc.Append($"eq=brightness={N(c.Bright / 250.0)}:contrast={N(1 + c.Contrast / 150.0)}:saturation={N(1 + c.Color / 100.0)},");
                    fc.Append($"setsar=1,format=yuv420p,settb=1/{fps * 100}[v{i}];");
                }
                if (wantA)
                {
                    int tr = Tracks(s, f); double vol = c.Vol / 100.0; string tempo = ""; double sp = c.Speed; while (sp < 0.5) { tempo += "atempo=0.5,"; sp /= 0.5; } if (Math.Abs(sp - 1) > 0.001) tempo += $"atempo={N(sp)},";
                    string tail = $"{tempo}volume={N(vol)},aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo,apad,atrim=end={N(d)},asetpts=PTS-STARTPTS[a{i}];";
                    if (tr == 0) fc.Append($"anullsrc=r=48000:cl=stereo,atrim=end={N(d)},aformat=sample_fmts=fltp[a{i}];");
                    else if (tr == 3 && (p.MicVol != 100 || p.GameVol != 100)) fc.Append($"[{n}:a:1]aresample=48000:async=1:first_pts=0,volume={N(p.GameVol / 100.0)}[g{i}];[{n}:a:2]aresample=48000:async=1:first_pts=0,volume={N(p.MicVol / 100.0)}[m{i}];[g{i}][m{i}]amix=inputs=2:duration=longest:dropout_transition=0:normalize=0,{tail}");
                    else fc.Append($"[{n}:a:0]aresample=48000:async=1:first_pts=0,{tail}");
                }
                n++;
            }
            // 잇기
            string v = "v" + k, a = "a" + k; double sum = parts[0];
            for (int i = k + 1; i < p.Clips.Count; i++)
            {
                double ov = Math.Min(p.Overlap(i), sum); double d = parts[i - k];
                if (ov > 0.03)
                {
                    if (wantV) fc.Append($"[{v}][v{i}]xfade=transition={Trans[Math.Min(Trans.Length - 1, p.Clips[i].Trans)].id}:duration={N(ov)}:offset={N(sum - ov)},settb=1/{fps * 100}[x{i}];");
                    if (wantA) fc.Append($"[{a}][a{i}]acrossfade=d={N(ov)}:c1=tri:c2=tri[y{i}];");
                    sum += d - ov;
                }
                else
                {
                    if (wantV) fc.Append($"[{v}][v{i}]concat=n=2:v=1:a=0,fps={fps},settb=1/{fps * 100}[x{i}];");
                    if (wantA) fc.Append($"[{a}][a{i}]concat=n=2:v=0:a=1[y{i}];");
                    sum += d;
                }
                v = "x" + i; a = "y" + i;
            }
            if (wantV)
            {
                int q = 0;
                foreach (var t in p.Texts.Where(x => x.To > zero + 0.02 && x.From < total && !string.IsNullOrWhiteSpace(x.Text)).Take(60))
                {
                    double d = t.To - t.From, late = Math.Max(0, zero - t.From), on = Math.Max(0, t.From - zero), fd = Math.Min(0.25, d / 3);
                    inp.Append($"-loop 1 -framerate {fps} -t {N(d)} -i \"{TextPng(t, size)}\" ");
                    fc.Append($"[{n}:v]format=rgba,{(t.Fade ? $"fade=t=in:st=0:d={N(fd)}:alpha=1,fade=t=out:st={N(d - fd)}:d={N(fd)}:alpha=1," : "")}trim=start={N(late)},setpts=PTS-STARTPTS+{N(on)}/TB[t{q}];[{v}][t{q}]overlay=0:0:eof_action=pass:format=auto[o{q}];");
                    v = "o" + q++; n++;
                }
                fc.Append($"[{v}]");
                if (p.FadeIn && zero < 0.6) fc.Append($"fade=t=in:st=0:d={N(0.6 - zero)},"); if (p.FadeOut) fc.Append($"fade=t=out:st={N(Math.Max(0, len - 0.8))}:d=0.8,");
                fc.Append("format=yuv420p[vo];");
            }
            if (wantA)
            {
                if (!string.IsNullOrEmpty(p.Music) && File.Exists(p.Music) && p.MusicVol > 0)
                {
                    inp.Append($"-stream_loop -1 -i \"{p.Music}\" "); double st = p.MusicFrom + zero;
                    fc.Append($"[{n}:a:0]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,atrim=start={N(st)}:duration={N(len)},asetpts=PTS-STARTPTS,volume={N(p.MusicVol / 100.0)},afade=t=out:st={N(Math.Max(0, len - 1.5))}:d=1.5[mu];"); n++;
                    if (p.Duck) fc.Append($"[{a}]asplit[ma][mk];[mu][mk]sidechaincompress=threshold=0.04:ratio=5:attack=40:release=700[md];[ma][md]");
                    else fc.Append($"[{a}][mu]");
                    fc.Append("amix=inputs=2:duration=first:dropout_transition=0:normalize=0[mm];"); a = "mm";
                }
                fc.Append($"[{a}]");
                if (p.FadeIn && zero < 0.6) fc.Append($"afade=t=in:st=0:d={N(0.6 - zero)},"); if (p.FadeOut) fc.Append($"afade=t=out:st={N(Math.Max(0, len - 0.8))}:d=0.8,");
                fc.Append("alimiter=limit=0.95:level=0:latency=1[ao];");
            }
            return new Graph { Inputs = inp.ToString(), Filter = fc.ToString().TrimEnd(';'), Length = len, Skip = skip, Audio = wantA };
        }

        // ── 글자 그림 ──
        static string Dir { get { string d = Path.Combine(Path.GetTempPath(), "Rewynd-text"); Directory.CreateDirectory(d); return d; } }
        static string TextPng(DetailText t, Size size)
        {
            string key = $"{t.Text}|{t.Pos}|{t.Size}|{t.Color}|{t.Style}|{size}", f;
            using (var sha = System.Security.Cryptography.SHA256.Create()) f = Path.Combine(Dir, BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key)), 0, 10).Replace("-", "") + ".png");
            if (File.Exists(f)) { try { File.SetLastWriteTimeUtc(f, DateTime.UtcNow); } catch { } return f; }
            foreach (var old in Directory.GetFiles(Dir)) try { if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) File.Delete(old); } catch { }
            string tmp = f + "." + Guid.NewGuid().ToString("N").Substring(0, 6);
            using (var b = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb)) { using (var g = Graphics.FromImage(b)) DrawText(g, t, size); b.Save(tmp, ImageFormat.Png); }
            try { File.Move(tmp, f); } catch { SafeSave.TryDelete(tmp); }
            return f;
        }

        public static void DrawText(Graphics g, DetailText t, Size size)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; float em = Math.Max(6, size.Height * t.Size / 100f); int col = t.Pos % 3, row = t.Pos / 3; float mx = size.Width * 0.05f, my = size.Height * 0.06f;
            using (var path = new GraphicsPath()) using (var fam = Family()) using (var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = (StringAlignment)col, LineAlignment = (StringAlignment)row, Trimming = StringTrimming.None })
            {
                path.AddString(t.Text.Replace("\r", ""), fam, (int)FontStyle.Bold, em, new RectangleF(mx, my, size.Width - 2 * mx, size.Height - 2 * my), sf);
                var c = Colors[Math.Max(0, Math.Min(Colors.Length - 1, t.Color))]; bool dark = c.GetBrightness() < 0.3;
                if (t.Style == 1)
                {
                    var r = path.GetBounds(); if (r.Width > 0) { float pad = em * 0.35f; r.Inflate(pad, pad); using (var bg = new SolidBrush(dark ? Color.FromArgb(215, 255, 255, 255) : Color.FromArgb(175, 0, 0, 0))) using (var box = Round(r, em * 0.25f)) g.FillPath(bg, box); }
                }
                else using (var pen = new Pen(dark ? Color.White : Color.Black, em * 0.16f) { LineJoin = LineJoin.Round }) g.DrawPath(pen, path);
                using (var br = new SolidBrush(c)) g.FillPath(br, path);
            }
        }
        static FontFamily Family() { foreach (var n in new[] { "맑은 고딕", "Malgun Gothic", "Segoe UI" }) try { return new FontFamily(n); } catch { } return new FontFamily(System.Drawing.Text.GenericFontFamilies.SansSerif); }
        static GraphicsPath Round(RectangleF r, float q) { var p = new GraphicsPath(); q = Math.Max(1, Math.Min(q, Math.Min(r.Width, r.Height) / 2)) * 2; p.AddArc(r.X, r.Y, q, q, 180, 90); p.AddArc(r.Right - q, r.Y, q, q, 270, 90); p.AddArc(r.Right - q, r.Bottom - q, q, q, 0, 90); p.AddArc(r.X, r.Bottom - q, q, q, 90, 90); p.CloseFigure(); return p; }

        // ── 미리 보기 ──
        static string Pad(int w, int h) => $"scale={w}:{h}:force_original_aspect_ratio=decrease:flags=fast_bilinear,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:black,setsar=1,format=bgr24";
        /// <summary>미리 볼 때는 작게 만들어 가볍게</summary>
        static Size Small(DetailProject p, Size src, int h) => Canvas(p, src, Math.Min(h, Math.Max(2, src.Height)));

        /// <summary>t 초의 한 장 (w×h BGR). 못 만들면 null</summary>
        public static byte[] Frame(AppSettings s, DetailProject p, Size src, double t, int w, int h)
        {
            if (p.Texts.Any(x => x.Fade)) { p = DetailProject.FromJson(p.ToJson()); foreach (var x in p.Texts) x.Fade = false; }   // 멈춘 그림에서는 막 나타나는 글자도 또렷하게
            var g = Build(s, p, t, Small(p, src, h), 30, false); var b = new byte[w * h * 3];
            using (var r = new ReelPipe(ReplayEngine.FindFfmpeg(s), $"{g.Inputs}-filter_complex \"{g.Filter};[vo]trim=start={N(g.Skip)},setpts=PTS-STARTPTS,{Pad(w, h)}[z]\" -map \"[z]\" -an -frames:v 1 -f rawvideo")) return r.Fill(b) ? b : null;
        }

        public static ReelPlayer Play(AppSettings s, DetailProject p, Size src, double from, int w, int h)
        {
            var g = Build(s, p, from, Small(p, src, h), 30, false); var a = Build(s, p, from, Size.Empty, 30, true); string ff = ReplayEngine.FindFfmpeg(s); double len = g.Length - g.Skip;
            return new ReelPlayer(new ReelPipe(ff, $"{g.Inputs}-filter_complex \"{g.Filter};[vo]trim=start={N(g.Skip)},setpts=PTS-STARTPTS,{Pad(w, h)}[z]\" -map \"[z]\" -an -f rawvideo"),
                new ReelPipe(ff, $"{a.Inputs}-filter_complex \"{a.Filter};[ao]atrim=start={N(a.Skip)},asetpts=PTS-STARTPTS[z]\" -map \"[z]\" -vn -ac 2 -ar 48000 -f s16le"), from, len, w, h, 30);
        }

        // ── 내보내기 ──
        public static async Task<string> Export(AppSettings s, DetailProject p, Size src, double srcFps, ShareTarget t, IProgress<double> prog, CancellationToken ct)
        {
            if (p.Clips.Count == 0) throw new InvalidOperationException(I18n.T("남은 장면이 없습니다"));
            foreach (var c in p.Clips) if (!File.Exists(c.File)) throw new IOException(I18n.T("영상 파일을 찾을 수 없습니다: ") + Path.GetFileName(c.File));
            if (!string.IsNullOrEmpty(p.Music) && !File.Exists(p.Music)) throw new IOException(I18n.T("음악 파일을 찾을 수 없습니다: ") + Path.GetFileName(p.Music));
            double len = p.Length, squeeze = 1; int fps = srcFps > 45 ? 60 : 30; string first = p.Clips[0].File, dst = FileNamer.MakeUnique(Path.GetDirectoryName(first), Path.GetFileNameWithoutExtension(first) + t.Suffix, "mp4");
            if (t.Vertical && p.Shape != 2) { p = DetailProject.FromJson(p.ToJson()); p.Shape = 2; }
            try
            {
                for (int i = 0; ; i++)
                {
                    int vk = t.Kbps, ak = 192, maxH = t.MaxH; if (t.TargetMB > 0) { ClipLibrary.Budget(t.TargetMB, len, squeeze, out vk, out ak, out int lim); if (lim > 0 && (maxH == 0 || lim < maxH)) maxH = lim; }
                    var size = Canvas(p, src); if (t.OutW > 0) size = new Size(t.OutW, t.OutH); else if (maxH > 0 && Math.Min(size.Width, size.Height) > maxH) size = size.Width >= size.Height ? Canvas(p, src, maxH) : new Size(maxH, (int)Math.Round(maxH * size.Height / (double)size.Width / 2) * 2);
                    int rate = t.TargetMB > 0 && vk < 2500 ? 30 : fps; var g = await Task.Run(() => Build(s, p, 0, size, rate), ct);
                    string args = $"-y {g.Inputs}-filter_complex \"{g.Filter}\" -map \"[vo]\" -map \"[ao]\" {ClipLibrary.H264Args(s, vk)}-r {rate} -c:a aac -b:a {ak}k -ac 2 -t {N(len)} -movflags +faststart \"{dst}\"";
                    if (args.Length > 31000) throw new InvalidOperationException(I18n.T("장면이 너무 많아 한 번에 만들 수 없습니다. 둘로 나눠 만들어 주세요."));
                    if (!await ClipLibrary.RunTo(s, args, dst, len, prog, ct)) { ct.ThrowIfCancellationRequested(); throw new IOException(I18n.T("만들기 실패 (로그 확인)")); }
                    long got = new FileInfo(dst).Length, max = t.TargetMB * 1048576L; if (t.TargetMB <= 0 || got <= max) break;
                    Log.Write($"세세하게: {got / 1048576.0:0.0}MB > {t.TargetMB}MB → 더 작게 다시"); File.Delete(dst); if (i == 3) throw ClipLibrary.TooLong(t.TargetMB); squeeze *= max / (double)got * 0.93;
                }
            }
            catch { SafeSave.TryDelete(dst); throw; }
            finally { FileNamer.Release(dst); }
            Log.Write($"세세하게: {len:0.0}초 · 장면 {p.Clips.Count} · 글자 {p.Texts.Count} · 음악 {(string.IsNullOrEmpty(p.Music) ? 0 : 1)}"); return dst;
        }

        // ── 하던 편집 기억 (클립마다, 60개까지) ──
        static string KeepDir { get { string d = Path.Combine(AppSettings.AppDataDir, "detail"); Directory.CreateDirectory(d); return d; } }
        static string KeepFile(string clip) { var f = new FileInfo(clip); using (var sha = System.Security.Cryptography.SHA256.Create()) return Path.Combine(KeepDir, BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(f.Length + "|" + f.LastWriteTimeUtc.Ticks)), 0, 10).Replace("-", "") + ".json"); }
        public static void Keep(string clip, DetailProject p)
        {
            try
            {
                string f = KeepFile(clip), tmp = f + ".tmp"; if (p == null) { File.Delete(f); return; }
                File.WriteAllText(tmp, p.ToJson(), new UTF8Encoding(false)); if (File.Exists(f)) File.Replace(tmp, f, null); else File.Move(tmp, f);
                foreach (var old in new DirectoryInfo(KeepDir).GetFiles("*.json").OrderByDescending(x => x.LastWriteTimeUtc).Skip(60)) old.Delete();
            }
            catch (Exception ex) { Log.Write("세세한 편집을 기억하지 못함: " + ex.Message); }
        }
        /// <summary>지난번에 하던 것. 첫 장면 파일의 이름이 바뀌었으면 지금 이름으로 잇는다. 없거나 다른 파일이 사라졌으면 null</summary>
        public static DetailProject Kept(string clip)
        {
            try
            {
                string f = KeepFile(clip); if (!File.Exists(f)) return null; var p = DetailProject.FromJson(File.ReadAllText(f, Encoding.UTF8)); if (p?.Clips == null || p.Texts == null || p.Clips.Count == 0) return null;
                var gone = p.Clips.Select(c => c.File).Distinct().Where(x => !File.Exists(x)).ToList(); if (gone.Count > 1) return null;
                foreach (var c in p.Clips) { if (gone.Count == 1 && c.File == gone[0]) c.File = clip; if (c.Speed < 0.1 || c.Out <= c.In) return null; }
                if (!p.Clips.Any(c => string.Equals(c.File, clip, StringComparison.OrdinalIgnoreCase))) return null;
                if (!string.IsNullOrEmpty(p.Music) && !File.Exists(p.Music)) p.Music = null; return p;
            }
            catch { return null; }
        }
    }
}
