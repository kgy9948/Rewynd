using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ReplayLite.Tests
{
    /// <summary>클립이 0:01 로 저장되던 문제 (1.12.3): 화면이 오지 않는 동안에도 소리는 계속 들어온다</summary>
    static partial class Runner
    {
        const string NewKeys = "expr:isnan(prev_forced_t)+gte(t,prev_forced_t+2)";
        /// <summary>화면은 pic 이 참인 동안만 오고 소리는 끝까지 이어지는 스트림</summary>
        static byte[] HoleTs(string ff, double sec, string pic, string keys = NewKeys, string codec = "libx264 -preset ultrafast -bf 2", string src = null)
        {
            string f = Path.Combine(Tmp, Guid.NewGuid().ToString("N") + ".ts"), D = sec.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string o = Encoders.RunCapture(ff, $"-hide_banner -loglevel error -nostdin -y -filter_complex \"{src ?? "testsrc2=s=320x180:r=30"},trim=duration={D},select='{pic.Replace(",", "\\,")}'[v];sine=440:sample_rate=48000:d={D}[a]\" -map \"[v]\" -map \"[a]\" -fps_mode passthrough -c:v {codec} -g 60 -force_key_frames \"{keys}\" -c:a aac -ac 2 -max_interleave_delta 500000 -muxdelay 0 -muxpreload 0 -f mpegts \"{f}\"", 90000, out _);
            if (o.Trim().Length > 0) Console.WriteLine("  " + o.Trim().Split('\n')[0]);
            var b = File.ReadAllBytes(f); File.Delete(f); return b;
        }

        static long PesTime(byte[] b, int o)
        {
            if ((b[o + 1] & 0x40) == 0 || (b[o + 3] & 0x10) == 0) return -1;
            int q = o + 4 + ((b[o + 3] & 0x20) != 0 ? 1 + b[o + 4] : 0); if (q + 14 > o + 188 || b[q] != 0 || b[q + 1] != 0 || b[q + 2] != 1 || (b[q + 7] & 0x80) == 0) return -1;
            return (((long)(b[q + 9] & 0x0E) << 29) | ((long)b[q + 10] << 22) | ((long)(b[q + 11] & 0xFE) << 14) | ((long)b[q + 12] << 7) | ((long)b[q + 13] >> 1)) / 90;
        }

        /// <summary>스트림을 시각에 맞춰 흘린다 (시계는 손으로). at 초에 닿을 때마다 부른다</summary>
        sealed class Flow
        {
            readonly byte[] _b; int _o; long _max; public long Ms; public readonly ReplayBuffer Buf; readonly long _t0;
            public Flow(byte[] b, ReplayBuffer buf, long t0) { _b = b; Buf = buf; _t0 = t0; Ms = t0; }
            public void To(double sec)
            {
                int from = _o;
                for (; _o + 188 <= _b.Length; _o += 188)
                {
                    long t = PesTime(_b, _o); if (t < 0 || t <= _max) continue;
                    if (t > sec * 1000) break;
                    Buf.Write(_b, from, _o - from); from = _o; _max = t; Ms = _t0 + t;
                }
                Buf.Write(_b, from, _o - from); Ms = _t0 + (long)(sec * 1000);
            }
        }
        static void SetClock(ReplayBuffer b, Func<long> c) => typeof(ReplayBuffer).GetField("_clock", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(b, c);

        /// <summary>사용자 PC 에서 나온 그대로: 화면이 끊기고 소리만 몇 분 이어진 뒤에는 저장할 때마다 같은 1.7초만 남았다</summary>
        static void T_StallShort()
        {
            string ff = RealFf("StallShort"); if (ff == null) return; string dir = Path.Combine(Tmp, "stall"); Directory.CreateDirectory(dir);
            var ts = HoleTs(ff, 120, "lt(t,5.7)");
            foreach (bool cut in new[] { false, true })
            {
                var s = new AppSettings { SaveDirectory = dir, FfmpegPath = ff, FileNamePattern = "{prefix}_{count}", ReplaySeconds = 30, ReplayMode = cut ? "cut" : "keep" };
                var eng = new ReplayEngine(); eng.Buffer.WindowSeconds = 30; eng.Buffer.CutMode = cut; eng.Buffer.BeginSession("f", "G", "x"); var w = new Flow(ts, eng.Buffer, 1000000); SetClock(eng.Buffer, () => w.Ms);
                foreach (double at in new[] { 60.0, 75, 84 })
                {
                    w.To(at); var r = eng.SaveAsync(s).Result; double want = cut && at > 60 ? at == 75 ? 15 : 9 : 30, len = r.Ok ? Len(s, r.Path) : 0; Console.WriteLine($"  {(cut ? "cut" : "keep")} {at}: {r.Seconds:0.0}s file {len:0.0}s {r.Message}");
                    Eq(true, r.Ok && len >= want - 0.6 && len < want + 4.1, $"{(cut ? "저장 후 새로 시작" : "버퍼 유지")} {at}초에 저장: {len:0.0}초 (있어야 할 길이 {want})");
                }
            }
        }

        /// <summary>깨진 화면이 없는지 (드문드문한 화면에 대한 null 출력 쪽의 시각 경고는 빼고)</summary>
        static string Bad(string ff, string f) => string.Join("\n", Err(ff, f).Split('\n').Where(x => !x.Contains("non monotonically") && !x.Contains("Last message repeated")));
        static double VideoLen(string ff, string f) { string o = Encoders.RunCapture(ff.Replace("ffmpeg.exe", "ffprobe.exe"), $"-v error -select_streams v -show_entries stream=duration -of csv=p=0 \"{f}\"", 20000, out _); return double.TryParse(o.Trim().TrimEnd(','), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : -1; }

        /// <summary>멈춰 있던 화면이 그대로 보이고, 다시 움직인 때가 제자리에 있고, 깨진 곳이 없다 (코덱 · 파일 형식마다)</summary>
        static void T_StallPicture()
        {
            string ff = RealFf("StallPicture"); if (ff == null) return; string dir = Path.Combine(Tmp, "stallpic"); Directory.CreateDirectory(dir);
            foreach (string codec in new[] { "libx264 -preset ultrafast -bf 2", "libx264 -preset ultrafast -bf 0", "libx265 -preset ultrafast -x265-params log-level=error" })
            {
                var ts = HoleTs(ff, 62, "lt(t,5.7)+gt(t,50)", NewKeys, codec, NumPic);
                foreach (string ext in codec.Contains("-bf 2") ? new[] { "mp4", "mov", "mkv", "ts" } : new[] { "mp4" })
                {
                    var s = new AppSettings { SaveDirectory = dir, FfmpegPath = ff, FileNamePattern = "{prefix}_{count}", ReplaySeconds = 20, Extension = ext }; var eng = new ReplayEngine(); eng.Buffer.WindowSeconds = 20; eng.Buffer.BeginSession("f", "G", "x"); var w = new Flow(ts, eng.Buffer, 5000); SetClock(eng.Buffer, () => w.Ms); string what = codec.Split(' ')[0] + codec.Substring(codec.Length - 1) + " " + ext + " ";
                    // 멈춰 있는 동안: 마지막 화면만
                    w.To(45); var r = eng.SaveAsync(s).Result; Eq(true, r.Ok && r.Path.EndsWith(ext), r.Message); Eq("", Bad(ff, r.Path), what + "깨짐 없음"); var n = Nums(ff, r.Path); Eq(true, n.Count > 0 && Math.Abs(n.Last() - 163) <= 9, what + "멈춘 화면 " + n.LastOrDefault()); Eq(true, Math.Abs(Len(s, r.Path) - 22) < 2.1, what + "길이 " + Len(s, r.Path));
                    if (ext == "mp4") Eq(true, VideoLen(ff, r.Path) > 19, what + "화면 트랙도 끝까지 " + VideoLen(ff, r.Path));
                    // 다시 움직인 뒤: 멈춘 화면으로 시작해 50초 화면이 제자리에
                    w.To(60); r = eng.SaveAsync(s).Result; if (ext == "ts") r.Path = ClipLibrary.Seekable(s, r.Path); Eq("", Bad(ff, r.Path), what + "깨짐 없음 2"); string o = Encoders.RunCapture(ff, $"-hide_banner -i \"{r.Path}\" -map 0:v:0 -fps_mode passthrough -vf showinfo -f null -", 30000, out _); var at = Regex.Matches(o, @"pts_time:\s*([\d.\-]+)").Cast<Match>().Select(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList(); n = Nums(ff, r.Path);
                    int k = n.FindIndex(x => x >= 1490); Eq(true, k > 0 && Math.Abs(n[k - 1] - 163) <= 9, what + "움직이기 전은 멈춘 화면 " + (k > 0 ? n[k - 1] : -1)); double len = Len(s, r.Path); Eq(true, k > 0 && Math.Abs(len - (at[k] - 0) - 10) < 0.7, $"{what}움직임이 제자리 {(k > 0 ? at[k] : -1):0.00} / {len:0.00}"); Eq(true, n.Last() > 1780, what + "끝까지 " + n.Last());
                }
            }
        }

        /// <summary>오래 멈췄다 다시 움직여도 키프레임은 2초마다 (예전에는 밀린 만큼 모든 프레임이 키프레임), 소리만 쌓여 메모리가 끝없이 늘지 않는다</summary>
        static void T_StallKeys()
        {
            string ff = RealFf("StallKeys"); if (ff == null) return; string args = Encoders.EncoderArgs(Encoders.Resolve("libx264", new HashSet<string> { "libx264" }, "h264"), new AppSettings(), 8000), key = Regex.Match(args, "-force_key_frames \"([^\"]+)\"").Groups[1].Value;
            int Keys(string e) { var b = HoleTs(ff, 75, "lt(t,5)+gt(t,60)", e); int n = 0; for (int o = 0; o < b.Length; o += 188) if (PesTime(b, o) > 59500 && (b[o + 3] & 0x20) != 0 && b[o + 4] > 0 && (b[o + 5] & 0x40) != 0 && ((b[o + 1] & 0x1F) << 8 | b[o + 2]) == 0x100) n++; return n; }
            int was = Keys("expr:gte(t,n_forced*2)"), now = Keys(key); Console.WriteLine($"    다시 움직인 뒤 15초의 키프레임: 전 {was} · 지금 {now}"); Eq(true, was > 25, "옛 방식 " + was); Eq(true, now >= 7 && now <= 9, "지금 " + now);
            var ts = HoleTs(ff, 75, "lt(t,5)"); long ms = 0; var buf = new ReplayBuffer(() => ms) { WindowSeconds = 10 }; buf.BeginSession(); long max = 0; var w = new Flow(ts, buf, 0); SetClock(buf, () => w.Ms); for (int t = 16; t < 75; t++) { w.To(t); max = Math.Max(max, buf.TotalBytes); } Eq(true, max < 16 * 20000, "소리만 모일 때의 메모리 " + max); Eq(true, buf.BufferedSeconds > 9.5, "버퍼 " + buf.BufferedSeconds);
        }

        /// <summary>녹화: 멈춘 화면에서 시작 · 일시정지 · 정지해도 소리와 화면이 남는다</summary>
        static void T_StallRecord()
        {
            string ff = RealFf("StallRecord"); if (ff == null) return; var ts = HoleTs(ff, 62, "lt(t,5.7)+gt(t,50)", NewKeys, "libx264 -preset ultrafast -bf 2", NumPic); var s = new AppSettings { FfmpegPath = ff };
            double Rec(double from, double to, double pause, double again, out List<int> nums, out double sec, out int files)
            {
                string dir = Path.Combine(Tmp, "stallrec" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); var segs = new List<string>(); Stream Open() { string f = Path.Combine(dir, segs.Count + ".ts"); segs.Add(f); return File.Create(f); }
                var buf = new ReplayBuffer { WindowSeconds = 20 }; buf.BeginSession("f"); var w = new Flow(ts, buf, 0); SetClock(buf, () => w.Ms); w.To(from); buf.RecBegin(Open); if (pause > 0) { w.To(pause); buf.RecEnd(); w.To(again); buf.RecBegin(Open, false); } w.To(to); buf.RecEnd(); sec = buf.RecSeconds; files = segs.Count;
                string one = Path.Combine(dir, "out.mp4"); Eq(true, SafeSave.Concat(ff, segs, dir, one, "mp4", false), "잇기"); Eq("", Bad(ff, one), "깨짐 없음"); nums = Nums(ff, one); return Len(s, one);
            }
            double l = Rec(20, 40, 0, 0, out var n, out double q, out int c); Eq(true, Math.Abs(l - 22) < 2 && Math.Abs(q - l) < 2.1, $"멈춘 화면만 20초 녹화 {l:0.0} ({q:0.0})"); Eq(true, n.Count > 0 && Math.Abs(n.Last() - 163) <= 9, "멈춘 화면 " + n.LastOrDefault());
            l = Rec(3, 40, 0, 0, out n, out q, out c); Eq(true, l > 36 && l < 39.5, $"움직이다 멈춘 채 정지 {l:0.0}"); Eq(true, n.Contains(150), "앞은 그대로");
            l = Rec(10, 60, 20, 30, out n, out q, out c); Eq(2, c, "조각"); Eq(true, Math.Abs(l - 43) < 3, $"멈춘 화면에서 일시정지 {l:0.0}"); Eq(true, n.Last() > 1780, "끝까지 " + n.Last());
        }

        /// <summary>되감아 고르기: 화면이 멈춰 있던 때도 그 화면이 보이고, 그 가운데서 골라도 길이 · 첫 화면이 맞다</summary>
        static void T_StallReel()
        {
            string ff = RealFf("StallReel"); if (ff == null) return; string dir = Path.Combine(Tmp, "stallreel"); Directory.CreateDirectory(dir); var ts = HoleTs(ff, 62, "lt(t,5.7)+gt(t,50)", NewKeys, "libx264 -preset ultrafast -bf 2", NumPic);
            var s = new AppSettings { SaveDirectory = dir, FfmpegPath = ff, FileNamePattern = "{prefix}_{count}", Encoder = "libx264" }; var eng = new ReplayEngine(); eng.Buffer.WindowSeconds = 30; eng.Buffer.BeginSession("f", "G", "x"); var w = new Flow(ts, eng.Buffer, 0); SetClock(eng.Buffer, () => w.Ms); w.To(60);
            var h = eng.Hold(); var r = h.Reel; Console.WriteLine($"    조각 {r.Parts.Count} · {r.Seconds:0.0}초 · " + string.Join(" ", r.Parts.Select(p => p.At.ToString("0.0")))); Eq(true, Math.Abs(r.Seconds - 32) < 2, "길이 " + r.Seconds); Eq(true, r.Parts.Count >= 5 && r.Parts.Count <= 7 && r.Parts[0].Held && !r.Parts[2].Held, "조각 " + r.Parts.Count); double move = r.Parts[1].At;
            int thumbs = 0; ReelScan.Thumbs(ff, r, 160, 90, (i, b) => thumbs++, () => false); Eq(r.Parts.Count, thumbs, "그림 수");
            foreach (double t in new[] { 2.5, 10, move - 1 }) { var f = ReelScan.Frame(ff, r, t, 320, 180); Eq(true, f != null && Math.Abs(Num(f, 320, 180) - 163) <= 9, $"{t:0}초의 화면 " + (f == null ? -1 : Num(f, 320, 180))); }
            var g = ReelScan.Frame(ff, r, move + 3, 320, 180); Eq(true, g != null && Math.Abs(Num(g, 320, 180) - 1590) <= 4, "움직인 뒤 " + Num(g, 320, 180));
            foreach (bool exact in new[] { false, true }) { var x = eng.SaveReelAsync(s, h, move - 6, move + 4, exact).Result; Eq(true, x.Ok, x.Message); double len = Len(s, x.Path); var n = Nums(ff, x.Path); Eq(true, Math.Abs(len - 10) < 0.3, $"고른 길이 {len:0.0}"); Eq(true, Math.Abs(n.First() - 163) <= 9 && Math.Abs(n.Last() - 1620) <= 5, $"고른 화면 {n.First()} ~ {n.Last()}"); }
            using (var p = new ReelPlayer(ff, r, move - 2, move + 1, 320, 180)) { var sw = Stopwatch.StartNew(); int first = -1, last = 0, shown = 0; while (!p.Ended && sw.ElapsedMilliseconds < 9000) { var f = p.Take(); if (f != null) { last = Num(f, 320, 180); shown++; if (first < 0) first = last; } System.Threading.Thread.Sleep(5); } Eq(true, Math.Abs(first - 163) <= 9 && Math.Abs(last - 1530) <= 4 && shown > 40, $"미리 보기 {first} ~ {last} ({shown})"); }
        }

        /// <summary>그물: 고르기나 옮겨 담기가 잘못돼 짧은 파일이 나오면 다른 방법으로 다시 만들고, 정말 짧으면 까닭을 말한다</summary>
        static void T_ShortNet()
        {
            string ff = RealFf("ShortNet"); if (ff == null) return; string dir = Path.Combine(Tmp, "net"); Directory.CreateDirectory(dir); var ts = HoleTs(ff, 40, "1", NewKeys, "libx264 -preset ultrafast -bf 2", NumPic);
            ReplayEngine At(double sec, AppSettings q, out Flow w) { var e = new ReplayEngine(); e.Buffer.WindowSeconds = q.ReplaySeconds; e.Buffer.CutMode = q.CutAfterSave; e.Buffer.BeginSession("f", "G", "x"); var f = w = new Flow(ts, e.Buffer, 9000); SetClock(e.Buffer, () => f.Ms); w.To(sec); return e; }
            var s = new AppSettings { SaveDirectory = dir, FfmpegPath = ff, FileNamePattern = "{prefix}_{count}", ReplaySeconds = 20 };
            try { foreach (string fault in new[] { null, "pick", "remux" }) { ReplayEngine.Fault = fault; var r = At(30, s, out _).SaveAsync(s).Result; double l = Len(s, r.Path); Eq(true, r.Ok && l > 19.5 && l < 23, $"{fault}: {l:0.0}초"); Eq(null, r.Short, "까닭 없음"); Eq("", Bad(ff, r.Path), fault); Eq(true, Nums(ff, r.Path).Last() > 890, "끝까지"); } }
            finally { ReplayEngine.Fault = null; }
            Eq(0, Directory.GetFiles(dir, "*.part").Length, "남은 조각 없음");
            var a = At(4, s, out _).SaveAsync(s).Result; Eq(true, a.Ok && a.Short != null && a.Short.Contains("얼마 안 되어"), "켠 직후 " + a.Short);
            // 저장 후 새로 시작: 잇달아 누르면 조각을 만들지 않고, 그 장면은 다음 저장에
            s.ReplayMode = "cut"; var eng = At(25, s, out var flow); Eq(true, eng.SaveAsync(s).Result.Ok); flow.To(25.5); var b = eng.SaveAsync(s).Result; Eq(true, !b.Ok && b.Early, "바로 또 누름 " + b.Message); flow.To(32); b = eng.SaveAsync(s).Result; Eq(true, b.Ok && Len(s, b.Path) > 6.8, "다음 저장에 들어감 " + b.Seconds); Eq(true, b.Short != null && b.Short.Contains("마지막 저장 뒤"), b.Short); flow.To(33); Eq(true, eng.SaveAsync(s, 0, null, true).Result.Ok, "끄는 중에는 짧아도");
            Eq(null, ReplayEngine.Why(300, 150, 150, false), "보통"); Eq(true, ReplayEngine.Why(300, 60, -1, true).Contains("메모리")); Eq(null, ReplayEngine.Why(300, 299, -1, false)); Eq(null, ReplayEngine.Why(15, 13, -1, false));
        }

        /// <summary>짧은 클립을 다시 만든 것으로 바꾸다 실패해도 온전한 클립 하나는 남는다</summary>
        static void T_SwapSafe()
        {
            string ff = RealFf("SwapSafe"); if (ff == null) return; var ts = HoleTs(ff, 24, "1", NewKeys, "libx264 -preset ultrafast -bf 2", NumPic); int n = 0;
            foreach (string how in new[] { "되는 경우", "누가 파일을 잡고 있음", "비키기까지만 됨", "이름도 못 되돌림" })
            {
                string dir = Path.Combine(Tmp, "swap" + ++n); Directory.CreateDirectory(dir); var s = new AppSettings { SaveDirectory = dir, FfmpegPath = ff, FileNamePattern = "{prefix}_{count}", ReplaySeconds = 10 };
                var e = new ReplayEngine(); e.Buffer.WindowSeconds = 10; e.Buffer.BeginSession("f", "G", "x"); var w = new Flow(ts, e.Buffer, 9000); SetClock(e.Buffer, () => w.Ms); w.To(20); FileStream held = null; int least = 99;
                ReplayEngine.Fault = "remux"; ReplayEngine.SwapForTest = (next, path, old) =>
                {
                    if (n == 1) File.Replace(next, path, old, true);
                    if (n == 2) using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) File.Replace(next, path, old, true);
                    if (n >= 3) { File.Move(path, old); if (n == 4) held = File.Open(old, FileMode.Open, FileAccess.Read, FileShare.Read); least = Directory.GetFiles(dir, "*.mp4").Length; throw new IOException("막힘"); }
                };
                SaveResult r; try { r = e.SaveAsync(s).Result; } finally { ReplayEngine.Fault = null; ReplayEngine.SwapForTest = null; held?.Dispose(); }
                Eq(true, r.Ok && File.Exists(r.Path), how + " " + r.Path); Eq("", Err(ff, r.Path), how + " 온전함"); double l = Len(s, r.Path); Eq(true, n == 1 ? l > 9.5 : l > 0.5 && l < 2, $"{how} 길이 {l:0.0}"); Eq(true, Math.Abs(r.Seconds - l) < 0.3, "알린 길이"); Eq(true, least >= 1, "빈 순간 없음");
                Eq(1, Directory.GetFiles(dir).Length, how + " 남은 파일 " + string.Join(" ", Directory.GetFiles(dir).Select(Path.GetFileName)));
            }
        }

        /// <summary>정지 화면과 멎은 캡처를 가려낸다</summary>
        static void T_StallWatch()
        {
            long now = 0; int[] px = { 1, 2 }; System.Drawing.Point? cur = null; var w = new StallWatch(); var got = new List<long>();
            void Run(int sec, Func<long> since, long frames, Action<int> each = null, bool hidden = false, bool busy = false, bool slow = false) { got.Clear(); for (int i = 0; i < sec; i++) { now += 1000; each?.Invoke(i); if (w.Tick(now, since(), frames, hidden, busy, slow, () => (int[])px.Clone(), () => cur) != null) got.Add(now); } }
            Run(100, () => 20, 5000); Eq(0, got.Count, "잘 오는 중");
            long z = now; Run(290, () => now - z, 5000); Eq(0, got.Count, "정지 화면은 그대로"); Run(20, () => now - z, 5000); Eq(1, got.Count, "5분에 한 번은 확인"); z = now; Run(500, () => now - z, 1); Eq(0, got.Count, "다음은 더 뒤에");
            w = new StallWatch(); z = now; Run(12, () => now - z, 5000, i => px[0] = i); Eq(true, got.Count == 1 && got[0] - z < 9000, "화면은 바뀌는데 안 옴 " + (got.Count > 0 ? got[0] - z : -1));
            long s0 = now; z = now; Run(3600, () => (now - z) % 1000000, 1, i => px[0] = i); Eq(true, got.Count >= 7 && got.Count < 14, "고쳐지지 않으면 점점 드물게 " + got.Count);
            w = new StallWatch(); z = now; Run(12, () => now - z, 5000, i => cur = new System.Drawing.Point(i, 1)); Eq(1, got.Count, "마우스가 움직이는데 안 옴"); cur = null;
            w = new StallWatch(); z = now; w.Poke(); Run(6, () => now - z, 5000); Eq(1, got.Count, "모니터 구성이 바뀐 뒤 안 옴"); w = new StallWatch(); w.Poke(); Run(15, () => 10, 5000); z = now; Run(60, () => now - z, 5000); Eq(0, got.Count, "바뀐 뒤 잘 오면 그대로");
            w = new StallWatch(); z = now; Run(25, () => now - z, 5000, null, false, true); Eq(1, got.Count, "게임 · 카메라는 20초"); w = new StallWatch(); z = now; Run(900, () => now - z, 5000, i => px[0] = i, true); Eq(0, got.Count, "최소화된 창");
        }

        /// <summary>실제 엔진으로: 화면 소스가 오류 없이 멎고 소리만 이어질 때. SYNC_SHIM 필요 (실제 화면 · 소리는 쓰지 않음)</summary>
        static void T_StallEngine()
        {
            string shim = Environment.GetEnvironmentVariable("SYNC_SHIM"), ff = RealFf("StallEngine"); if (string.IsNullOrEmpty(shim) || ff == null) { Console.WriteLine("    (SYNC_SHIM 없음 → 건너뜀)"); return; }
            string dir = Path.Combine(Tmp, "stalleng"); Directory.CreateDirectory(dir);
            var s = new AppSettings { FfmpegPath = shim, SaveDirectory = dir, Target = TargetKind.Monitor, Encoder = "libx264", Preset = SpeedPreset.Performance, ZeroCopy = false, DesktopAudio = true, Microphone = true, MultiTrack = true, ReplaySeconds = 20, ReplayMode = "cut", ResMode = "off", Preview = false, FileNamePattern = "{count}" };
            Environment.SetEnvironmentVariable("SHIM_AUDIO", "0"); Environment.SetEnvironmentVariable("SHIM_PIC", "testsrc2=s=320x180:r=30,realtime,select='lt(t\\,8)'");
            var real = AudioPipeSource.Open; var eng = new ReplayEngine(); bool change = false; int tick = 0; AudioPipeSource.Open = sp => new FakeSound(sp.IsMic, 0, () => 0, 1e9); StallWatch.PixelsForTest = () => new[] { change ? tick++ : 0 };
            try
            {
                eng.UpdateProbe(new Encoders.ProbeResult { HasGfxCapture = true, Version = "8", Available = new HashSet<string> { "libx264" } }); eng.Start(s); var w = Stopwatch.StartNew(); while (eng.State != EngineState.Buffering && w.Elapsed.TotalSeconds < 30) System.Threading.Thread.Sleep(50); int id = eng.Buffer.SessionId; for (int i = 0; i < 17; i++) { System.Threading.Thread.Sleep(600); if (i % 5 == 0) Console.WriteLine($"    {i * 0.6 + 0.6:0.0}s 버퍼 {eng.Buffer.BufferedSeconds:0.0} {eng.Buffer.TotalBytes / 1024}KB 화면 {eng.Buffer.SinceVideo(out _) / 1000.0:0.0}초 전"); }
                Eq(id, eng.Buffer.SessionId, "정지 화면으로 보고 그대로 둠"); var r = eng.SaveAsync(s).Result; double l = r.Ok ? Len(s, r.Path) : 0; Eq(true, l > 6.8 && l < 24, $"멈춘 뒤 저장: {l:0.0}초 {r.Message}"); if (r.Ok) Eq("", Bad(ff, r.Path));
                change = true; System.Threading.Thread.Sleep(14000); Eq(true, eng.Buffer.SessionId > id, "화면이 바뀌기 시작하면 다시 시작"); r = eng.SaveAsync(s).Result; l = r.Ok ? r.Seconds + r.More.Sum(x => x.Seconds) : 0; Eq(true, l > 5 && l < 24, $"다시 시작한 뒤 {l:0.0}초 {r.Message}"); if (r.Ok) Eq("", Bad(ff, r.Path));
            }
            finally { eng.Stop(); AudioPipeSource.Open = real; StallWatch.PixelsForTest = null; }
        }

        /// <summary>오래 돌리기: SOAK_MIN 분 동안 아무 때나 저장하며 길이 · 소리 · 온전함을 본다.
        /// SOAK_KIND=made 는 만든 화면(움직임과 정지가 번갈아), real 은 실제 모니터 캡처(그림은 FFmpeg 안에서 곧바로 검게 덮어 어디에도 남지 않음, SYNC_SHIM 이 덮어 줌)</summary>
        static void T_Soak()
        {
            string shim = Environment.GetEnvironmentVariable("SYNC_SHIM"), ff = RealFf("Soak"); if (!double.TryParse(Environment.GetEnvironmentVariable("SOAK_MIN"), out double mins) || string.IsNullOrEmpty(shim) || ff == null) { Console.WriteLine("    (SOAK_MIN 없음 → 건너뜀)"); return; }
            bool real = Environment.GetEnvironmentVariable("SOAK_KIND") == "real", cut = Environment.GetEnvironmentVariable("SOAK_CUT") == "1"; string dir = Path.Combine(Tmp, "soak"); Directory.CreateDirectory(dir); Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
            var s = new AppSettings { FfmpegPath = shim, SaveDirectory = dir, Target = TargetKind.Monitor, Encoder = real ? "h264_amf" : "libx264", Preset = SpeedPreset.Performance, ZeroCopy = false, DesktopAudio = true, Microphone = true, MultiTrack = true, ReplaySeconds = 60, ReplayMode = cut ? "cut" : "keep", ResMode = "balanced", Preview = false, FileNamePattern = "{count}", MonitorIndex = 0, Level = UiLevel.Expert, ExtraEncoderArgs = real ? "" : "-tune zerolatency" };   // 하드웨어 인코더처럼 프레임을 오래 쥐지 않게
            Environment.SetEnvironmentVariable("SHIM_AUDIO", "0"); Environment.SetEnvironmentVariable("SHIM_REAL", real ? "1" : null); string[] pics = { "testsrc2=s=320x180:r=30,realtime", "testsrc2=s=320x180:r=30,realtime,select='lt(mod(t\\,31)\\,12)+lt(mod(t\\,1.3)\\,0.02)'", "testsrc2=s=400x224:r=30,realtime,select='lt(mod(t\\,90)\\,20)+lt(mod(t\\,2.1)\\,0.04)'", "testsrc2=s=320x180:r=30,realtime,select='lt(t\\,25)'" };
            var open = AudioPipeSource.Open; AudioPipeSource.Open = sp => new FakeSound(sp.IsMic, 0, () => 0, 1e9); var eng = new ReplayEngine(); var lags = new List<KeyValuePair<double, double>>(); double lost = 0; double Lag() { var c = RecMixer.LiveSources().Select(a => a.Clock).FirstOrDefault(x => x != null); if (c == null) return 0; double last = c.Last(out _); return double.IsNaN(last) ? 0 : Math.Max(c.Lag, VideoClock.Now - last - 2.3); }   // 프레임 사이가 2.1초를 넘으면 소스가 멎어 있는 것
             var rnd = new Random(int.TryParse(Environment.GetEnvironmentVariable("SOAK_SEED"), out int seed) ? seed : 7); int saves = 0, bad = 0, restarts = 0, early = 0; double least = 99; long mem = 0;
            try
            {
                eng.UpdateProbe(new Encoders.ProbeResult { HasGfxCapture = true, Version = "8", Available = new HashSet<string> { "libx264", "h264_amf" } }); var w = Stopwatch.StartNew(); double phase = -1, began = 0, lastSave = -999, lastSwitch = 0; int kind = 0;
                while (w.Elapsed.TotalMinutes < mins)
                {
                    double t = w.Elapsed.TotalSeconds;
                    if (t > phase)
                    {
                        if (phase >= 0) restarts++; kind = rnd.Next(real ? 2 : pics.Length); Environment.SetEnvironmentVariable("SHIM_PIC", pics[real ? 0 : kind]); s.MonitorIndex = real ? kind : 0; if (kind == 3) StallWatch.PixelsForTest = () => new[] { Environment.TickCount }; else StallWatch.PixelsForTest = real ? (Func<int[]>)null : () => new[] { 0 };
                        eng.Start(s); if (phase < 0) began = t; lastSwitch = t; phase = t + 120 + rnd.Next(240); Console.WriteLine($"    {t / 60:0.0}분 국면 {kind}");
                    }
                    System.Threading.Thread.Sleep(rnd.Next(300, 24000)); t = w.Elapsed.TotalSeconds; if (t - lastSwitch < 3) continue;
                    double lag = Lag(), had = eng.Buffer.BufferedSeconds, span = Math.Min(60, t - (cut ? Math.Max(began, lastSave) : began)); int ask = cut ? 0 : rnd.Next(3) == 0 ? rnd.Next(5, 60) : 0; if (ask > 0) span = Math.Min(span, ask); lags.Add(new KeyValuePair<double, double>(t, lag)); lost = real ? 0 : Math.Max(0, lag - lags.Where(x => x.Key >= lastSwitch && x.Key < t - span + 5).Select(x => x.Value).DefaultIfEmpty(0).Last());   // 만든 화면의 소스가 스스로 밀린 만큼 (PC 가 바쁠 때)
                    var r = eng.SaveAsync(s, ask).Result; if (r.Early) { early++; continue; } saves++; lastSave = t; double len = r.Ok ? r.Seconds + r.More.Sum(x => x.Seconds) : 0;
                    var files = r.Ok ? new[] { r.Path }.Concat(r.More.Select(x => x.Path)).ToList() : new List<string>(); string err = string.Join("|", files.Select(f => Bad(ff, f)).Where(x => x.Length > 0)); int beeps = files.Sum(f => Beeps(Raw(ff, $"-i \"{f}\" -map 0:a:0 -ac 1 -ar 8000 -f s16le")).Count);
                    // 국면 3: 25초마다 캡처가 소리까지 죽고, 알아채 다시 시작할 때까지 7초쯤은 들어온 것이 없다 → 구간에 든 빈 곳만큼 짧은 것이 맞다
                    bool ok = r.Ok && len >= (kind == 3 ? span - 7 * Math.Ceiling(span / 30) : Math.Max(span - 9 - lost, 0)) && (kind == 3 || len >= Math.Min(had, span) - 3 - lost) && err == ""; if (!ok) bad++; least = Math.Min(least, span > 12 ? len / span : 99); mem = Math.Max(mem, GC.GetTotalMemory(false));
                    Console.WriteLine($"    {t / 60:0.0} 국면 {kind}: 바란 {span:0.0} · 버퍼 {had:0.0} · 파일 {len:0.0} ({files.Count}) · 삐 {beeps}/{len / 5:0.0} · 소스 밀림 {lag:0.0} (+{lost:0.0}){(ok ? "" : "  ✗ " + r.Message + " " + err.Split('\n')[0])}"); foreach (var f in files) File.Delete(f);
                }
                Console.WriteLine($"    저장 {saves} · 잘못 {bad} · 바로 또 누름 {early} · 다시 시작 {restarts} (세션 {eng.Buffer.SessionId}) · 가장 짧은 비율 {least:0.00} · 메모리 {mem / 1048576}MB"); Eq(0, bad, "잘못된 저장");
            }
            finally { eng.Stop(); AudioPipeSource.Open = open; StallWatch.PixelsForTest = null; Environment.SetEnvironmentVariable("SHIM_REAL", null); }
        }
    }
}
