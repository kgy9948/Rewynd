using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable SYSLIB0014   // HttpWebRequest: .NET Framework(ReNow) 와 같은 코드로 쓰려고

namespace ReplayLite
{
    /// <summary>
    /// 업데이트 확인: 늘 GitHub 저장소(kgy9948/ReNow)의 최신 릴리스(releases/latest)와 비교한다.
    /// 지금 버전 = 실행 파일 버전(설치 프로그램 · 릴리스 태그와 같은 번호).
    /// </summary>
    public static class UpdateCheck
    {
        public const string Repo = "kgy9948/Rewynd";
        public const string RepoUrl = "https://github.com/" + Repo;
        public const string App = "Rewynd";

        public sealed class Release
        {
            public Version Ver; public string Tag = "", Url = RepoUrl + "/releases", Notes = "", SetupUrl, SetupName, SetupSha, PortableUrl, PortableName, PortableSha, Error;
            public bool Newer => Ver != null && Ver > Current;
        }

        /// <summary>지금 실행 중인 버전 (x.y.z)</summary>
        public static Version Current
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }
        public static string CurrentText => Current.ToString(3);

        /// <summary>마지막으로 확인한 결과 (홈 화면 표시용)</summary>
        public static Release Last;
        public static event Action Checked;

        static Version ParseTag(string tag)
        {
            var m = Regex.Match(tag ?? "", @"(\d{1,6})\.(\d{1,6})(?:\.(\d{1,6}))?");
            if (!m.Success) return null;
            return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
        }

        static HttpWebRequest Req(string url)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = App + "/" + CurrentText;
            r.Accept = "application/vnd.github+json";
            r.Timeout = 15000; r.ReadWriteTimeout = 30000;
            r.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return r;
        }

        /// <summary>시험용: 주소 → 받은 것 (인터넷 대신)</summary>
        internal static Func<string, Stream> NetForTest;
        static Stream Open(string url, string accept, out long length)
        {
            length = -1; if (NetForTest != null) { var s = NetForTest(url); if (s.CanSeek) length = s.Length; return s; }
            var q = Req(url); if (accept != null) q.Accept = accept; var r = (HttpWebResponse)q.GetResponse(); length = r.ContentLength; return r.GetResponseStream();
        }
        static object Json(string url)
        {
            using (var s = Open(url, null, out _))
            {
                var m = new MemoryStream(); var b = new byte[65536]; int n;
                while ((n = s.Read(b, 0, b.Length)) > 0) { m.Write(b, 0, n); if (m.Length > 16 << 20) throw new IOException("답이 너무 깁니다"); }
                return MiniJson.Parse(Encoding.UTF8.GetString(m.ToArray()).TrimStart('\uFEFF'));
            }
        }

        const string Site = "https://kgy9948.github.io/releases.json", Api = "https://api.github.com/repos/" + Repo + "/releases/";
        static List<object> OnSite(object all) => MiniJson.Arr(MiniJson.Get(all, "repos", Repo.Substring(Repo.IndexOf('/') + 1))) ?? new List<object>();
        /// <summary>kgy9948.github.io/releases.json 에서 이 앱의 최신 정식 릴리스 한 개 (없거나 3시간보다 오래되면 null)</summary>
        static object SiteRelease()
        {
            var all = Json(Site); if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - MiniJson.Num(all, 0, "generated") > 3 * 3600) return null;
            return OnSite(all).FirstOrDefault(r => !MiniJson.Bool(r, false, "prerelease"));
        }

        /// <summary>이 앱의 릴리스에 올린 파일의 주소인가. 다른 곳의 파일은 받지도 실행하지도 않는다</summary>
        internal static bool Ours(string url) => Regex.IsMatch(url ?? "", "^https://github\\.com/" + Regex.Escape(Repo) + @"/releases/download/[\w.-]+/" + App + @"-[\d.]+-(Setup\.exe|Portable\.zip)$") && !url.Contains("..");
        static string Digest(object asset) { var m = Regex.Match(MiniJson.Str(asset, "digest") ?? "", "^sha256:([0-9a-fA-F]{64})$"); return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null; }
        internal static string Sha(Stream s) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant(); }

        /// <summary>릴리스 정보에 확인 값이 없으면: GitHub 에 그 태그를 묻고, 안 되면 사이트 목록에서 같은 주소를 찾는다 (없으면 null)</summary>
        static string FindDigest(string tag, string url)
        {
            string In(object r) => (MiniJson.Arr(MiniJson.Get(r, "assets")) ?? new List<object>()).Where(a => MiniJson.Str(a, "browser_download_url") == url).Select(Digest).FirstOrDefault(d => d != null);
            try { var d = In(Json(Api + "tags/" + Uri.EscapeDataString(tag))); if (d != null) return d; } catch (Exception ex) { Log.Write("확인 값을 읽지 못함 (GitHub): " + ex.Message); }
            try { return OnSite(Json(Site)).Select(In).FirstOrDefault(d => d != null); } catch (Exception ex) { Log.Write("확인 값을 읽지 못함 (사이트): " + ex.Message); return null; }
        }

        /// <summary>GitHub 의 최신 릴리스를 읽는다 (실패하면 Error 에 이유)</summary>
        public static Task<Release> Latest() => Task.Run(() =>
        {
            var r = new Release();
            try
            {
                // 사이트의 releases.json 을 먼저 (3시간 이내면 믿음): GitHub API 한도(시간당 60회)에 덜 걸림
                object j = null;
                try { j = SiteRelease(); } catch { }
                if (j == null) j = Json(Api + "latest");
                r.Tag = MiniJson.Str(j, "tag_name") ?? "";
                r.Ver = ParseTag(r.Tag);
                string html = MiniJson.Str(j, "html_url") ?? ""; if (html.StartsWith(RepoUrl + "/releases/")) r.Url = html;
                r.Notes = MiniJson.Str(j, "body") ?? "";
                foreach (var a in MiniJson.Arr(MiniJson.Get(j, "assets")) ?? new List<object>())
                {
                    string u = MiniJson.Str(a, "browser_download_url"); if (!Ours(u)) continue;
                    string name = u.Substring(u.LastIndexOf('/') + 1);
                    if (name.EndsWith("-Setup.exe")) { r.SetupUrl = u; r.SetupName = name; r.SetupSha = Digest(a); }
                    else { r.PortableUrl = u; r.PortableName = name; r.PortableSha = Digest(a); }
                }
                if (r.Ver == null) r.Error = "릴리스 태그에서 버전을 읽지 못했습니다: " + r.Tag;
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse hr && hr.StatusCode == HttpStatusCode.NotFound)
            {
                r.Error = "아직 나온 버전이 없습니다";
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse hr && (int)hr.StatusCode == 403)
            {
                r.Error = "지금은 확인할 수 없습니다. 잠시 뒤 다시 확인하세요";
            }
            catch (Exception ex) { r.Error = ex.Message; }
            Last = r;
            try { Checked?.Invoke(); } catch { }
            return r;
        });

        /// <summary>받은 파일과 그 확인 값</summary>
        public sealed class Got { public string File, Sha; }
        internal const string Differs = "받은 파일이 릴리스의 것과 달라 지웠습니다. 잠시 뒤 다시 해 보세요.";

        /// <summary>설치 파일(설치판) 또는 압축 파일(포터블판)을 받는다 (진행률 0~100). 릴리스에 적힌 SHA-256 과 같은 것만 돌려준다</summary>
        public static Task<Got> Download(Release r, Action<int> progress, CancellationToken ct, bool? portable = null) => Task.Run(() =>
        {
            bool zip = portable ?? UpdateApply.Portable; string url = zip ? r?.PortableUrl : r?.SetupUrl, sha = zip ? r?.PortableSha : r?.SetupSha;
            if (url == null) throw new InvalidOperationException("이 버전의 설치 파일을 찾지 못했습니다");
            if (Ours(url) && sha == null) sha = FindDigest(r.Tag, url);
            if (!Ours(url) || sha == null) throw new InvalidOperationException("이 릴리스에는 파일이 진짜인지 확인할 값이 없어 설치하지 않습니다. 잠시 뒤 다시 해 보세요.");
            string dir = UpdateApply.NewDir(), path = Path.Combine(dir, zip ? r.PortableName : r.SetupName), part = path + ".part";
            try
            {
                Work.Room(dir, 60L << 20);
                using (var src = Open(url, "application/octet-stream", out long total))
                using (var dst = File.Create(part))
                {
                    long done = 0; int last = -1;
                    var buf = new byte[81920]; int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        dst.Write(buf, 0, n); done += n; if (done > 200L << 20) throw new IOException(Differs);
                        if (total > 0) { int p = (int)(done * 100 / total); if (p != last) { last = p; progress?.Invoke(p); } }
                    }
                    if (total > 0 && done != total) throw new IOException("받은 크기가 맞지 않습니다 (" + done + " / " + total + ")");
                    dst.Position = 0; if (Sha(dst) != sha) throw new IOException(Differs);
                }
                File.Move(part, path);
                return new Got { File = path, Sha = sha };
            }
            catch { try { Directory.Delete(dir, true); } catch { } throw; }
        });

        /// <summary>하루에 한 번만 (설정이 켜져 있을 때) — 확인했으면 true</summary>
        public static bool Due(DateTime lastUtc) => (DateTime.UtcNow - lastUtc).TotalHours >= 20;
    }
}
