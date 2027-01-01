using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;

namespace ReplayLite.Tests
{
    /// <summary>세세하게 편집 (1.13): 자르기 · 속도 · 넘김 · 글자 · 음악이 길이와 화면 번호에 맞게 나오는가</summary>
    static partial class Runner
    {
        static string NumClip(string ff, string dir, string name, double sec, int hz, bool three = false)
        {
            string f = Path.Combine(dir, name), d = sec.ToString(System.Globalization.CultureInfo.InvariantCulture); string a = three ? $"sine={hz}:sample_rate=48000:d={d},asplit=3[a][b][c]" : $"sine={hz}:sample_rate=48000:d={d}[a]";
            string o = Encoders.RunCapture(ff, $"-hide_banner -loglevel error -nostdin -y -filter_complex \"{NumPic},trim=duration={d}[v];{a}\" -map \"[v]\" -map \"[a]\" {(three ? "-map \"[b]\" -map \"[c]\" " : "")}-c:v libx264 -preset ultrafast -qp 4 -g 60 -c:a aac -ac 2 \"{f}\"", 60000, out int code); if (code != 0) Console.WriteLine(o); return f;
        }
        static double Loud(string ff, string f, double at, double len) { var b = Raw(ff, $"-ss {at.ToString(System.Globalization.CultureInfo.InvariantCulture)} -t {len.ToString(System.Globalization.CultureInfo.InvariantCulture)} -i \"{f}\" -map 0:a:0 -ac 1 -ar 8000 -f s16le"); double s = 0; for (int i = 0; i + 1 < b.Length; i += 2) { double v = BitConverter.ToInt16(b, i) / 32768.0; s += v * v; } return Math.Sqrt(s / Math.Max(1, b.Length / 2)); }

        static void T_DetailModel()
        {
            var p = new DetailProject(); p.Clips.Add(new DetailClip { File = "a", In = 2, Out = 10 }); Eq(8.0, p.Length); Eq(true, p.Split(3)); Eq(2, p.Clips.Count); Eq(5.0, p.Clips[1].In); Eq(false, p.Split(3.05), "가장자리"); Eq(8.0, p.Length, "나눠도 길이는 그대로");
            p.Clips[1].Trans = 1; p.Clips[1].TransLen = 1; Eq(7.0, p.Length); Eq(2.0, p.Start(1)); Eq(1, p.At(2.5)); Eq(0, p.At(1.9)); p.Clips[0].Out = 2.5; Eq(true, p.Overlap(1) < 0.25, "짧은 장면에서는 넘김도 짧게"); p.Clips[1].Speed = 2; Eq(2.5, p.Clips[1].Len);
            Eq(true, p.Trim(p.Start(1) + 1, true)); Eq(7.0, p.Clips[1].In, "앞 지우기 (두 배속)"); Eq(true, p.Trim(p.Start(1) + 1, false)); Eq(9.0, p.Clips[1].Out); var q = DetailProject.FromJson(p.ToJson()); Eq(p.Length, q.Length); Eq(p.ToJson(), q.ToJson());
            Eq(new Size(1080, 1920), Detail.Canvas(new DetailProject { Shape = 2 }, new Size(1920, 1080))); Eq(new Size(2560, 1440), Detail.Canvas(new DetailProject(), new Size(2560, 1440))); Eq(new Size(1080, 1080), Detail.Canvas(new DetailProject { Shape = 3 }, new Size(1920, 1080)));
        }

        static void T_DetailMake()
        {
            string ff = RealFf("DetailMake"); if (ff == null) return; string dir = Path.Combine(Tmp, "detail"); Directory.CreateDirectory(dir); var s = new AppSettings { FfmpegPath = ff, SaveDirectory = dir, Encoder = "libx264" }; var size = new Size(320, 180); var file = QuickShare.Targets(s).First(x => x.Id == "file");
            string a = NumClip(ff, dir, "a b.mp4", 12, 440, true), b = NumClip(ff, dir, "둘째.mp4", 8, 880);
            string Make(DetailProject p, ShareTarget t = null) { var r = Detail.Export(s, p, size, 30, t ?? file, null, CancellationToken.None).Result; Eq("", Err(ff, r), Path.GetFileName(r)); return r; }
            List<int> Ns(string f) => Nums(ff, f);
            // 자르고 순서 바꾸기: 화면 번호가 그대로
            var q = new DetailProject(); q.Clips.Add(new DetailClip { File = b, In = 2, Out = 4 }); q.Clips.Add(new DetailClip { File = a, In = 5, Out = 8 }); string o = Make(q); var n = Ns(o); Eq(true, Math.Abs(Len(s, o) - 5) < 0.06, "길이 " + Len(s, o)); Eq(150, n.Count, "화면 수"); Eq(true, Math.Abs(n[0] - 60) <= 1 && Math.Abs(n[59] - 119) <= 1 && Math.Abs(n[60] - 150) <= 1 && Math.Abs(n[149] - 239) <= 1, $"화면 {n[0]} {n[59]} {n[60]} {n[149]}");
            // 미리 보기 한 장 = 내보낸 그 화면
            foreach (double t in new[] { 0.5, 1.9, 2.1, 4.5 }) { var f = Detail.Frame(s, q, size, t, 320, 180); Eq(true, f != null && Math.Abs(Num(f, 320, 180) - n[(int)Math.Round(t * 30)]) <= 1, $"{t}초 미리 보기 {(f == null ? -1 : Num(f, 320, 180))} / {n[(int)Math.Round(t * 30)]}"); }
            // 속도
            q = new DetailProject(); q.Clips.Add(new DetailClip { File = a, In = 2, Out = 8, Speed = 2 }); q.Clips.Add(new DetailClip { File = a, In = 8, Out = 9, Speed = 0.25 }); o = Make(q); n = Ns(o); Eq(true, Math.Abs(Len(s, o) - 7) < 0.06, "속도 길이 " + Len(s, o)); Eq(true, Math.Abs(n[30] - 120) <= 2 && Math.Abs(n[90 + 60] - 255) <= 2, $"속도 화면 {n[30]} {n[150]}"); Eq(true, Loud(ff, o, 4, 2) > 0.02, "느린 곳의 소리");
            // 넘김: 모든 종류가 만들어지고 길이는 겹친 만큼 짧다. 넘김 한가운데의 미리 보기도 됨
            for (int k = 1; k < Detail.Trans.Length; k++) { q = new DetailProject(); q.Clips.Add(new DetailClip { File = b, In = 0, Out = 2 }); q.Clips.Add(new DetailClip { File = a, In = 5, Out = 7, Trans = k, TransLen = 0.5 }); q.Clips.Add(new DetailClip { File = a, In = 9, Out = 10 }); o = Make(q); Eq(true, Math.Abs(Len(s, o) - 4.5) < 0.07, Detail.Trans[k].id + " 길이 " + Len(s, o)); n = Ns(o); Eq(true, Math.Abs(n[20] - 20) <= 1 && Math.Abs(n[75] - 180) <= 2 && Math.Abs(n[120] - 285) <= 2, $"{Detail.Trans[k].id} 화면 {n[20]} {n[75]} {n[120]}"); Eq(true, Detail.Frame(s, q, size, 1.75, 320, 180) != null, "넘김 가운데"); var f = Detail.Frame(s, q, size, 4, 320, 180); Eq(true, f != null && Math.Abs(Num(f, 320, 180) - 285) <= 2, "넘김 뒤 미리 보기"); }
            // 소리: 마이크 · 게임, 장면 음량, 음악 (반복 · 줄이기 · 끝에서 사라짐)
            q = new DetailProject { MicVol = 0, GameVol = 0 }; q.Clips.Add(new DetailClip { File = a, In = 0, Out = 3 }); q.Clips.Add(new DetailClip { File = b, In = 0, Out = 3, Vol = 50 }); o = Make(q); double l1 = Loud(ff, o, 0.5, 2), l2 = Loud(ff, o, 3.5, 2); Eq(true, l1 < 0.001 && l2 > 0.02 && l2 < 0.05, $"소리 {l1:0.000} {l2:0.000}");
            string mu = Path.Combine(dir, "m.mp3"); Encoders.RunCapture(ff, $"-loglevel error -y -f lavfi -i sine=300:d=2 \"{mu}\"", 20000, out _); q.Clips[1].Vol = 0; q.Music = mu; q.MusicVol = 100; q.Duck = false; o = Make(q); Eq(true, Loud(ff, o, 3, 1) > 0.05 && Loud(ff, o, 5.8, 0.2) < 0.03, $"음악 {Loud(ff, o, 3, 1):0.000} {Loud(ff, o, 5.8, 0.2):0.000}"); Eq(true, Math.Abs(Len(s, o) - 6) < 0.06, "음악이 짧아도 끝까지");
            q = new DetailProject { Music = mu, MusicVol = 100 }; q.Clips.Add(new DetailClip { File = b, In = 0, Out = 4, Vol = 100 }); q.Duck = true; o = Make(q); Eq(true, Math.Abs(Len(s, o) - 4) < 0.06, "음악 줄이기");
            // 글자 · 색 · 확대 · 천천히 다가가기 · 모양 · 여닫기 가 함께
            for (int fit = 0; fit < 3; fit++)
            {
                q = new DetailProject { Shape = 2, Fit = fit, FadeIn = true, FadeOut = true }; q.Clips.Add(new DetailClip { File = a, In = 0, Out = 2, Scale = 150, PX = 20, Bright = 20, Contrast = -10, Color = 40, Move = 1 }); q.Clips.Add(new DetailClip { File = b, In = 1, Out = 3, Move = 2, Trans = 4 }); q.Texts.Add(new DetailText { From = 0.5, To = 2.5, Text = "이겼다! 100% 'A' : B\n둘째 줄", Pos = 4, Style = fit % 2, Size = 10 });
                o = Make(q); Eq(new Size(180, 320), QuickShare.ProbeSize(s, o, out _), "세로"); Eq(true, Math.Abs(Len(s, o) - 3.5) < 0.07, "길이 " + Len(s, o));
                int White(double t) { var f = Detail.Frame(s, q, size, t, 320, 180); int c = 0; for (int i = 0; i < f.Length; i += 3) if (f[i] > 240 && f[i + 1] > 240 && f[i + 2] > 240) c++; return c; }
                Eq(true, White(1.5) > White(3) + 50, $"글자 {White(1.5)} {White(3)}"); foreach (double t in new[] { 0.0, 1.6, 2.4, 3.4 }) Eq(true, Detail.Frame(s, q, size, t, 320, 180) != null, t + "초");
            }
            // 용량 한도 · 세로 대상
            var disc = new ShareTarget { Id = "t", Name = "t", TargetMB = 1, MaxH = 1080, Suffix = "_d" }; q = new DetailProject(); q.Clips.Add(new DetailClip { File = a, In = 0, Out = 10 }); o = Make(q, disc); Eq(true, new FileInfo(o).Length <= 1048576, "1MB 이하"); o = Make(q, QuickShare.Targets(s).First(x => x.Id == "shorts")); Eq(new Size(1080, 1920), QuickShare.ProbeSize(s, o, out _)); Eq(0, q.Shape, "원래 편집은 그대로");
            // 기억
            Detail.Keep(a, q); var back = Detail.Kept(a); Eq(q.ToJson(), back?.ToJson()); string moved = Path.Combine(dir, "새 이름.mp4"); File.Move(a, moved); back = Detail.Kept(moved); Eq(moved, back?.Clips[0].File, "이름을 바꿔도"); Detail.Keep(moved, null); Eq(null, Detail.Kept(moved));
            bool threw = false; try { Detail.Export(s, q, size, 30, file, null, CancellationToken.None).Wait(); } catch { threw = true; } Eq(true, threw, "없는 파일"); Eq(0, Directory.GetFiles(dir, "*.part").Length);
        }

        static void T_DetailPlay()
        {
            string ff = RealFf("DetailPlay"); if (ff == null) return; string dir = Path.Combine(Tmp, "dplay"); Directory.CreateDirectory(dir); var s = new AppSettings { FfmpegPath = ff }; string a = NumClip(ff, dir, "a.mp4", 10, 440); var q = new DetailProject(); q.Clips.Add(new DetailClip { File = a, In = 1, Out = 3 }); q.Clips.Add(new DetailClip { File = a, In = 6, Out = 8, Trans = 1 });
            long heard = 0; PcmOut.DevTap = b => Interlocked.Add(ref heard, b.Length);
            try { using (var p = Detail.Play(s, q, new Size(320, 180), 1, 320, 180)) { var w = Stopwatch.StartNew(); int first = -1, last = 0, c = 0; while (!p.Ended && w.ElapsedMilliseconds < 30000) { var f = p.Take(); if (f != null) { last = Num(f, 320, 180); c++; if (first < 0) first = last; } Thread.Sleep(5); } Eq(true, Math.Abs(first - 60) <= 1 && Math.Abs(last - 239) <= 1 && c > 60, $"재생 {first} ~ {last} ({c})"); Eq(true, p.Pos > 3.3, "자리 " + p.Pos); } Eq(true, heard > 48000 * 4, "소리가 나옴 " + heard);      // 대역 스피커는 Sleep 으로 흉내 내 실제보다 느릴 수 있다 → 길이는 아래에서 직접 잰다
                var g = Detail.Build(s, q, 1, Size.Empty, 30, true); long n = Raw(ff, $"{g.Inputs}-filter_complex \"{g.Filter}\" -map \"[ao]\" -ac 2 -ar 48000 -f s16le").Length; Eq(true, Math.Abs(n / 192000.0 - 2.5) < 0.05, "소리 길이 " + n / 192000.0); }
            finally { PcmOut.DevTap = null; }
        }

        /// <summary>별도 편집기: 설치된 것 찾기 · 여는 방법 · 사라진 프로그램</summary>
        static void T_EditorApps()
        {
            string dir = Path.Combine(Tmp, "apps"); string Put(string rel) { string f = Path.Combine(dir, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, "x"); return f; }
            string cs = Put(@"cs\CutSmith.exe"), sc = Put(@"Shot cut\shotcut.exe"), kd = Put(@"kd\bin\kdenlive.exe"), pr = Put(@"pr\Adobe Premiere Pro.exe"), vg = Put(@"vg\vegas210.exe"); Put(@"drv\x.exe"); string clip = Put("내 클립 1.mp4");
            EditorApps.InstalledForTest = () => new List<(string, string, string)> { ("Shotcut", "\"" + sc + "\"", ""), ("Adobe Premiere Pro 2026", null, Path.Combine(dir, "pr")), ("CutSmith", cs + ",0", Path.Combine(dir, "cs")), ("kdenlive", null, Path.Combine(dir, "kd")), ("VEGAS Pro 21.0", "", Path.Combine(dir, "vg")), ("DroidCam Audio & Video Drivers", Path.Combine(dir, @"drv\x.exe"), dir), ("OpenShot Video Editor", @"C:\없음\openshot-qt.exe", @"C:\없음"), ("DaVinci Resolve Control Panels", null, dir) };
            var runs = new List<string>(); EditorApps.StartForTest = (x, a) => runs.Add(Path.GetFileName(x) + " " + a);
            try
            {
                var l = EditorApps.Find(); Eq("CutSmith|Adobe Premiere Pro|VEGAS Pro|Shotcut|Kdenlive", string.Join("|", l.Select(x => x.Name))); Eq(vg, l[2].Exe);
                Eq(null, EditorApps.Open(l[0], clip)); Eq($"CutSmith.exe \"{clip}\"", runs.Last()); EditorApps.Open(l[4], clip); Eq($"kdenlive.exe -i \"{clip}\"", runs.Last());
                string say = EditorApps.Open(l[1], clip); Eq(true, say != null && say.StartsWith("Adobe Premiere Pro\n")); Eq("Adobe Premiere Pro.exe ", runs[runs.Count - 2]); Eq($"explorer.exe /select,\"{clip}\"", runs.Last());
                Eq("Shotcut", EditorApps.Get(sc.ToUpperInvariant()).Name); Eq("vegas210", EditorApps.Get(vg, new List<EditorApp>()).Name, "직접 고른 것"); File.Delete(cs); Eq(null, EditorApps.Get(cs), "지워진 편집기"); Eq(null, EditorApps.Get(null)); Eq(null, EditorApps.Get("Some.Store!App", new List<EditorApp>()));
                // 설정: 편집 방법은 녹화를 다시 시작하지 않고, 따로 바뀐 값을 덮지 않는다
                var s = new AppSettings(); string k = s.CaptureKey(); s.EditWith = "detail"; s.EditApp = sc; Eq(k, s.CaptureKey(), "녹화를 끊지 않음"); Eq("detail", s.Clone().EditWith); Eq(null, new AppSettings().EditWith, "처음에는 묻기");
            }
            finally { EditorApps.InstalledForTest = null; EditorApps.StartForTest = null; }
        }
    }
}
