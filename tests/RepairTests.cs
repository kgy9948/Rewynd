using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace ReplayLite.Tests
{
    /// <summary>1.13.1: 업데이트 확인 값 · 큰 임시 파일의 자리 · 밖에서 온 이상한 자료</summary>
    static partial class Runner
    {
        static string Throws(Action a) { try { a(); return null; } catch (AggregateException ex) { return ex.InnerException.Message; } catch (Exception ex) { return ex.Message; } }
        static string ShaOf(byte[] b) => UpdateCheck.Sha(new MemoryStream(b));

        static void T_JsonDeep()
        {
            Eq(true, MiniJson.Parse(new string('[', 150) + new string(']', 150)) != null); Eq("JSON 이 너무 깊음", Throws(() => MiniJson.Parse(new string('[', 300000)))); Eq("JSON 이 너무 깊음", Throws(() => MiniJson.Parse(string.Concat(Enumerable.Repeat("{\"a\":", 100000)))));
            var (code, _, _) = new ExternalEvents().Accept("[[[[", DateTime.Now); Eq(400, code);
        }

        /// <summary>업데이트: 확인 값이 맞고 이 앱의 릴리스 주소인 것만 받고, 받은 뒤 바뀐 것은 설치하지 않는다</summary>
        static void T_UpdateSafe()
        {
            const string Base = "https://github.com/kgy9948/Rewynd/releases/download/v9.9.9/"; var m = new MemoryStream();
            using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) foreach (var n in new[] { "Rewynd.exe", "readme.txt" }) using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write("new " + n);
            byte[] zip = m.ToArray(), exe = Encoding.ASCII.GetBytes("setup"); var asked = new List<string>();
            string Rel(string b, string zipSha, string tag = "v9.9.9", bool pre = false) => "{\"tag_name\":\"" + tag + "\",\"html_url\":\"https://evil.example/releases/\",\"prerelease\":" + (pre ? "true" : "false") + ",\"body\":\"\\\"browser_download_url\\\":\\\"https://evil.example/x-Setup.exe\\\"\",\"assets\":[" +
                "{\"name\":\"a\",\"browser_download_url\":\"" + b + "Rewynd-9.9.9-Portable.zip\"" + (zipSha == null ? "" : ",\"digest\":\"sha256:" + zipSha + "\"") + "},{\"name\":\"b\",\"browser_download_url\":\"" + b + "Rewynd-9.9.9-Setup.exe\",\"digest\":\"sha256:" + ShaOf(exe).ToUpperInvariant() + "\"}]}";
            string latest = null, tagged = null, site = null; byte[] served = zip;
            UpdateCheck.NetForTest = u =>
            {
                asked.Add(u); string t = u.EndsWith("releases.json") ? site : u.EndsWith("/latest") ? latest : u.Contains("/tags/") ? tagged : null;
                if (t != null) return new MemoryStream(Encoding.UTF8.GetBytes(t)); if (u.StartsWith("https://github.com/")) return new MemoryStream(u.EndsWith(".zip") ? served : exe); throw new WebException("없음");
            };
            string Site(string rels, int ago = 60) => "{\"v\":1,\"generated\":" + (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ago) + ",\"repos\":{\"Rewynd\":[" + rels + "]}}";
            UpdateCheck.Got Get(UpdateCheck.Release r, bool portable = true) => UpdateCheck.Download(r, null, CancellationToken.None, portable).Result;
            try
            {
                // 사이트: 베타는 건너뛰고 정식만, 글 속의 가짜 주소에 속지 않음
                site = Site(Rel(Base, ShaOf(zip), "v9.9.10", true) + "," + Rel(Base, ShaOf(zip))); var a = UpdateCheck.Latest().Result; Eq(null, a.Error); Eq("v9.9.9", a.Tag); Eq(true, a.Newer); Eq(ShaOf(zip), a.PortableSha); Eq(ShaOf(exe), a.SetupSha); Eq(UpdateCheck.RepoUrl + "/releases", a.Url);
                var got = Get(a); Eq(ShaOf(zip), got.Sha); Eq(ShaOf(zip), ShaOf(File.ReadAllBytes(got.File))); var s2 = Get(a, false); Eq("setup", File.ReadAllText(s2.File)); Eq(false, Path.GetDirectoryName(s2.File) == Path.GetDirectoryName(got.File), "받을 때마다 새 폴더");
                // 받은 것이 다름
                served = zip.Concat(new byte[] { 0 }).ToArray(); Eq(UpdateCheck.Differs, Throws(() => Get(a))); served = zip;
                // 확인 값이 없으면 그 태그를 물어보고, 그래도 없으면 받지 않음
                site = Site("", 99999); latest = Rel(Base, null); tagged = Rel(Base, ShaOf(zip)); var b = UpdateCheck.Latest().Result; Eq(null, b.PortableSha); Eq(ShaOf(zip), Get(b).Sha);
                tagged = null; site = Site(Rel(Base, ShaOf(zip)), 99999); Eq(ShaOf(zip), Get(b).Sha, "오래된 사이트 목록에서라도");
                site = Site(""); asked.Clear(); Eq(true, (Throws(() => Get(b)) ?? "").Contains("확인할 값이 없어")); Eq(false, asked.Any(u => u.EndsWith(".zip")), "받지도 않음");
                // 다른 곳의 파일
                foreach (var bad in new[] { "https://evil.example/kgy9948/Rewynd/releases/download/v1/", "http://github.com/kgy9948/Rewynd/releases/download/v1/", "https://github.com/someone/Rewynd/releases/download/v1/", "https://github.com/kgy9948/Rewynd/releases/download/../x/", "https://github.com/kgy9948/Rewynd/raw/main/" })
                { site = Site(Rel(bad, ShaOf(zip))); var c = UpdateCheck.Latest().Result; Eq(null, c.PortableUrl, bad); Eq(null, c.SetupUrl, bad); Eq(true, Throws(() => Get(c)) != null); Eq(true, (Throws(() => Get(new UpdateCheck.Release { Tag = "v1", PortableUrl = bad + "Rewynd-1.0-Portable.zip", PortableName = "x", PortableSha = ShaOf(zip) })) ?? "").Contains("확인할 값이 없어"), bad); }
                // 설치: 바뀐 파일은 거절하고 쓰던 것은 그대로, 맞으면 바꿈
                string app = Path.Combine(Tmp, "upd"), run = Path.Combine(app, "Rewynd.exe"); Directory.CreateDirectory(app); File.WriteAllText(run, "old"); int dead = 0x7FFFFFF0;
                string Do(UpdateCheck.Got g, string sha) => UpdateApply.Apply(dead, g.File, sha, run, new List<string>(), _ => { });
                File.AppendAllText(s2.File, "!"); Eq(UpdateCheck.Differs, Do(s2, s2.Sha)); Eq(false, File.Exists(s2.File), "지움"); Eq(UpdateCheck.Differs, Do(new UpdateCheck.Got { File = Copy(got.File) }, "")); Eq("old", File.ReadAllText(run));
                Eq(null, Do(got, got.Sha)); Eq("new Rewynd.exe", File.ReadAllText(run)); Eq(true, File.Exists(Path.Combine(app, "readme.txt"))); Eq(0, Directory.GetFiles(app, "*.old").Length);
                // 관리자 권한일 때의 폴더: 보통 권한의 프로그램은 쓸 수 없음
                string locked = UpdateApply.NewDir(true, Tmp); if (!WindowEnumerator.IsAdmin) Eq(true, Throws(() => File.WriteAllText(Path.Combine(locked, "x"), "x")) != null, "잠긴 폴더");
                var ac = new DirectorySecurity(); try { ac = Directory.GetAccessControl(locked); Eq(2, ac.GetAccessRules(true, true, typeof(SecurityIdentifier)).Count); } catch (UnauthorizedAccessException) { }
                ac = new DirectorySecurity(); ac.SetAccessRuleProtection(false, false); Directory.SetAccessControl(locked, ac); Directory.Delete(locked);
            }
            finally { UpdateCheck.NetForTest = null; UpdateCheck.Last = null; }
        }
        static string Copy(string f) { string t = f + ".copy.zip"; File.Copy(f, t, true); return t; }

        static void T_FfmpegSafe()
        {
            string dir = Path.Combine(Tmp, "ffget"), exe = Path.Combine(dir, "ffmpeg.exe"); Directory.CreateDirectory(dir); File.WriteAllText(exe, "old"); var m = new MemoryStream();
            using (var z = new ZipArchive(m, ZipArchiveMode.Create, true)) foreach (var n in new[] { "b/bin/ffplay.exe", "b/bin/ffmpeg.exe", "../../evil.exe" }) using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write("new " + n);
            byte[] zip = m.ToArray(); string sum = new string('a', 64); int asked = 0;
            FfmpegDownloader.GetForTest = (u, f, p) => { if (u.EndsWith("checksums.sha256")) File.WriteAllText(f, new string('b', 64) + "  ffmpeg-master-latest-win64-gpl-shared.zip\n" + sum + "  ffmpeg-master-latest-win64-gpl.zip\n"); else { asked++; File.WriteAllBytes(f, zip); } return System.Threading.Tasks.Task.CompletedTask; };
            try
            {
                Eq(true, (Throws(() => FfmpegDownloader.DownloadAsync(null, dir).Wait()) ?? "").Contains("올라온 것과 달라")); Eq("old", File.ReadAllText(exe)); Eq(2, asked, "한 번 더 해 봄"); Eq(1, Directory.GetFileSystemEntries(dir).Length, "찌꺼기 없음");
                sum = ShaOf(zip).ToUpperInvariant(); Eq(exe, FfmpegDownloader.DownloadAsync(null, dir).Result); Eq("new b/bin/ffmpeg.exe", File.ReadAllText(exe)); Eq(1, Directory.GetFileSystemEntries(dir).Length);
                sum = "x"; Eq(true, (Throws(() => FfmpegDownloader.DownloadAsync(null, dir).Wait()) ?? "").Contains("확인할 값을 받지 못했습니다"));
                Work.FreeForTest = _ => 100L << 20; asked = 0; Eq(true, (Throws(() => FfmpegDownloader.DownloadAsync(null, dir).Wait()) ?? "").Contains("빈 공간이 모자랍니다")); Eq(0, asked);
            }
            finally { FfmpegDownloader.GetForTest = null; Work.FreeForTest = null; }
        }

        /// <summary>큰 임시 파일은 저장하는 드라이브에, 모자라면 다른 쪽, 둘 다 모자라면 만들기 전에 알림</summary>
        static void T_Places()
        {
            string dir = Path.Combine(Tmp, "place"), near = Path.Combine(dir, Work.Near), far = Path.Combine(Path.GetTempPath(), "Rewynd-tmp"); Directory.CreateDirectory(dir); var s = new AppSettings { SaveDirectory = dir }; long n = 50L << 30, f = 50L << 30;
            Eq(true, Work.Free(Path.Combine(Tmp, "no", "such")) > 0, "진짜 값"); Eq(-1L, Work.Free("?:\\x"));
            Work.FreeForTest = p => p.StartsWith(dir, StringComparison.OrdinalIgnoreCase) ? n : f;
            try
            {
                Eq(Path.Combine(near, "ts"), Work.Dir(s, "ts", 1L << 30)); Eq(true, (new DirectoryInfo(near).Attributes & FileAttributes.Hidden) != 0); Eq(Path.Combine(dir, Recorder.NearDir), Recorder.PickRoot(s), "녹화 조각");
                n = 1L << 30; Eq(Path.Combine(far, "ts"), Work.Dir(s, "ts", 1L << 30)); Eq(true, Recorder.PickRoot(s).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)); f = 1L << 29; Eq(Path.Combine(dir, Recorder.NearDir), Recorder.PickRoot(s), "둘 다 적으면 더 많은 쪽");
                string e = Throws(() => Work.Dir(s, "ts", 3L << 30)); Eq(true, e != null && e.Contains("3.2GB") && e.Contains(Path.GetPathRoot(dir).TrimEnd('\\')), e);
                n = f = 100L << 20; string dst = Path.Combine(dir, "o.mp4"); Eq(true, (Throws(() => ClipLibrary.RunTo(s, "\"" + dst + "\"", dst, 1, null).Wait()) ?? "").Contains("빈 공간"));
                var rec = new Recorder(new ReplayEngine()); Eq(true, (Throws(() => rec.Start(s)) ?? "").Contains("빈 공간")); Eq(RecState.Off, rec.State);
            }
            finally { Work.FreeForTest = null; }
            // 목록 · 용량에는 안 보이고, 오래된 것만 치움
            string old = Path.Combine(near, "ts", "old.mp4"), now = Path.Combine(near, "ts", "now.mp4"); File.WriteAllText(old, "x"); File.WriteAllText(now, "x"); File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2)); Eq(0, ClipLibrary.Scan(s).Count);
            Eq(null, ClipLibrary.PathFromId(s, ClipLibrary.MakeId(dir, now))); string txt = Path.Combine(dir, "memo.txt"); File.WriteAllText(txt, "x"); Eq(null, ClipLibrary.PathFromId(s, ClipLibrary.MakeId(dir, txt)), "클립이 아닌 파일");
            Work.CleanOld(s); Eq(false, File.Exists(old)); Eq(true, File.Exists(now));
            string ini = Path.Combine(dir, "a.ini"); Work.WriteText(ini, "가", new UTF8Encoding(true)); Work.WriteText(ini, "나", new UTF8Encoding(true)); Eq("EF-BB-BF-EB-82-98", BitConverter.ToString(File.ReadAllBytes(ini)));
            using (File.Open(ini, FileMode.Open, FileAccess.Read, FileShare.Read)) Eq(true, Throws(() => Work.WriteText(ini, "다", new UTF8Encoding(true))) != null); Eq("나", File.ReadAllText(ini)); Eq(0, Directory.GetFiles(dir, "*.new").Length);
        }

        /// <summary>영상인 척하는 재생 목록: 안에 적힌 다른 파일이 클립에 섞이지 않는다</summary>
        static void T_FakeClips()
        {
            string ff = RealFf("FakeClips"); if (ff == null) return; string dir = Path.Combine(Tmp, "fake"); Directory.CreateDirectory(dir); var s = new AppSettings { SaveDirectory = dir, FfmpegPath = ff };
            string real = Media(ff, "fakesrc", 2, "-c:v libx264 -preset ultrafast", "ts"); File.Copy(real, Path.Combine(dir, "other.ts"), true);
            string P(string n, string t) { string f = Path.Combine(dir, n); File.WriteAllText(f, t); return f; }
            var bad = new[] { P("list.mp4", "#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:2\n#EXTINF:2.0,\nother.ts\n#EXT-X-ENDLIST\n"), P("list0.mp4", "#EXTM3U\n#EXT-X-VERSION:3\n#\0\n#EXT-X-TARGETDURATION:2\n#EXTINF:2.0,\nother.ts\n#EXT-X-ENDLIST\n"), P("cat.mkv", "ffconcat version 1.0\nfile other.ts\n"), P("sdp.mov", "v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\nm=video 9 RTP/AVP 96\r\n"), P("note.mp4", "그냥 글") };
            foreach (var f in bad) { Eq(true, Work.IsList(f), f); Eq(0.0, ClipLibrary.ProbeDuration(s, f), f); Eq(0, ClipLibrary.AudioTrackCount(s, f)); Eq(true, QuickShare.ProbeSize(s, f, out _).IsEmpty); Eq(null, ClipLibrary.Thumbnail(s, new ClipInfo { Path = f })); Eq(null, ClipLibrary.FrameAt(s, f, 0)); }
            foreach (string ext in new[] { "ts", "mp4", "mkv", "mov", "webm", "avi" }) { string f = Path.Combine(dir, "ok." + ext); Raw(ff, $"-y -i \"{real}\" {(ext == "webm" ? "-c:v libvpx -deadline realtime -c:a libopus" : "-c copy")} \"{f}\" -t 0 -f null"); Eq(true, new FileInfo(f).Length > 1000, ext); Eq(false, Work.IsList(f), ext); }
            foreach (string ext in new[] { "mp3 -id3v2_version 0 -write_xing 0", "m4a", "wav", "flac", "ogg", "opus", "wma", "aac" }) { var w = ext.Split(new[] { ' ' }, 2); string f = Path.Combine(dir, "snd." + w[0]); Raw(ff, $"-y -i \"{real}\" -vn -ac 2 {(w.Length > 1 ? w[1] : "")} \"{f}\" -t 0 -f null"); Eq(true, new FileInfo(f).Length > 1000, ext); Eq(false, Work.IsList(f), ext); }
        }

        /// <summary>로컬 주소: 열쇠 · 범위 · 웹 페이지가 게임인 척하는 것 · 먼 곳의 패킷 · 파이프 권한</summary>
        static void T_Strangers()
        {
            Eq(false, ApiServer.Same(null, null)); Eq(false, ApiServer.Same("", "")); Eq(false, ApiServer.Same("abc", "abd")); Eq(true, ApiServer.Same("abc", "abc"));
            foreach (var (h, want) in new[] { ("bytes=0-9", "0-9"), ("bytes=90-", "90-99"), ("bytes=-5", "95-99"), ("bytes=-500", "0-99"), ("bytes=50-999999", "50-99"), ("bytes=100-", "x"), ("bytes=9-5", "x"), ("bytes=-", "x"), ("bytes=-0", "x"), ("bytes=a-b", "x"), ("bytes=1-2-3", "x"), ("bytes=99999999999999999999-", "x") })
                Eq(want, ApiServer.Range(h, 100, out long a, out long z) ? a + "-" + z : "x", h);
            foreach (var (ip, ok) in new[] { ("127.0.0.1", true), ("192.168.0.9", true), ("10.1.2.3", true), ("172.31.0.1", true), ("172.32.0.1", false), ("100.101.1.1", true), ("8.8.8.8", false), ("2001:db8::1", false) }) Eq(ok, UdpFeed.Nearby(IPAddress.Parse(ip)), ip);

            var s = new AppSettings { AutoClip = true, AutoClipCs2 = true, GsiPort = 47311 }; var ev = new GameEvents(() => s, (sec, tag) => { }); var hit = new List<string>(); ev.GsiSink = t => hit.Add(t); ev.Restart();
            try
            {
                string Kill(int n) => "{\"auth\":{\"token\":\"" + GameEvents.GsiToken + "\"},\"provider\":{\"name\":\"Counter-Strike: Global Offensive\",\"steamid\":\"1\"},\"player\":{\"steamid\":\"1\",\"state\":{\"round_kills\":" + n + ",\"health\":100}}}";
                int Post(string body, string origin) { var q = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:47311/"); q.Proxy = null; q.Method = "POST"; q.ContentType = "text/plain"; if (origin != null) q.Headers["Origin"] = origin; var b = Encoding.UTF8.GetBytes(body); using (var r = q.GetRequestStream()) r.Write(b, 0, b.Length); try { using (var a = (HttpWebResponse)q.GetResponse()) return (int)a.StatusCode; } catch (WebException ex) when (ex.Response is HttpWebResponse x) { return (int)x.StatusCode; } }
                Eq(403, Post(Kill(1), "https://evil.example")); Eq(200, Post(Kill(0), null)); Eq(403, Post(Kill(1), "null")); Thread.Sleep(200); Eq(0, hit.Count, "웹 페이지가 보낸 것"); Eq(200, Post(new string('[', 200000), null)); Eq(200, Post(Kill(1), null)); Thread.Sleep(300); Eq("Kill", string.Join(",", hit), "그 뒤에도 게임 것은 받음");
            }
            finally { ev.Stop(); }

            using (var p = Work.Pipe("RewyndTest_" + Guid.NewGuid().ToString("N"), PipeDirection.Out, 1, PipeOptions.None, 0, 1 << 16))
                using (var me = WindowsIdentity.GetCurrent()) { var r = p.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList(); Eq(true, r.Where(x => x.AccessControlType == AccessControlType.Allow).All(x => x.IdentityReference.Equals(me.User)), "나만"); Eq(true, r.Any(x => x.AccessControlType == AccessControlType.Deny), "다른 PC 는 막음"); }
        }
    }
}
