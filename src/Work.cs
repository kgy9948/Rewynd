using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace ReplayLite
{
    /// <summary>
    /// 도중에 쓰는 큰 파일의 자리와 빈 공간. 클립을 저장하는 드라이브에 두고(윈도우가 있는 드라이브를 채우지 않게), 쓰기 전에 빈 공간을 본다.
    /// </summary>
    public static class Work
    {
        /// <summary>저장 폴더 안의 숨긴 폴더. 클립 목록 · 용량 계산에는 나오지 않는다</summary>
        public const string Near = ".rewynd-tmp";
        /// <summary>늘 남겨 두는 공간</summary>
        public const long Spare = 200L << 20;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetDiskFreeSpaceEx(string dir, out ulong avail, out ulong total, out ulong free);
        internal static Func<string, long> FreeForTest;
        /// <summary>path 가 있는(있게 될) 드라이브의 빈 공간. 모르면 -1</summary>
        public static long Free(string path)
        {
            if (FreeForTest != null) return FreeForTest(path);
            try
            {
                string d = Path.GetFullPath(path); while (d != null && !Directory.Exists(d)) d = Path.GetDirectoryName(d);
                return d != null && GetDiskFreeSpaceEx(d.EndsWith("\\") ? d : d + "\\", out ulong a, out _, out _) ? (long)Math.Min(a, long.MaxValue) : -1;
            }
            catch { return -1; }
        }
        /// <summary>네트워크 드라이브 · 공유 폴더인가 (큰 임시 파일을 오가게 하지 않는다)</summary>
        internal static bool Remote(string path)
        {
            try { string r = Path.GetPathRoot(Path.GetFullPath(path)); return r.StartsWith("\\\\") || new DriveInfo(r).DriveType == DriveType.Network; } catch { return false; }
        }

        /// <summary>자리가 모자라면 만들기 전에 알린다</summary>
        public static void Room(string path, long need) { long f = Free(path); if (f >= 0 && f < need) throw Full(path, need); }
        public sealed class NoRoomException : IOException { public NoRoomException(string m) : base(m) { } }
        internal static IOException Full(string path, long need)
        {
            string r = path; try { r = Path.GetPathRoot(Path.GetFullPath(path)).TrimEnd('\\'); } catch { }
            string size = need >= 1L << 30 ? (need / 1073741824.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "GB" : Math.Max(1, need >> 20) + "MB";
            return new NoRoomException(I18n.T("저장할 드라이브의 빈 공간이 모자랍니다. 필요한 공간: ") + size + " (" + r + ")");
        }

        /// <summary>임시 폴더. 저장 폴더가 있는 드라이브 먼저, 쓸 수 없거나 자리가 모자라면 윈도우 임시 폴더, 둘 다 안 되면 던진다</summary>
        public static string Dir(AppSettings s, string kind, long need = 0)
        {
            need += Spare; string near = Path.Combine(ReplayEngine.ClipRoot(s), Near), far = Path.Combine(Path.GetTempPath(), "Rewynd-tmp"); Exception why = null;
            foreach (string root in Remote(near) ? new[] { far, near } : new[] { near, far })
                try
                {
                    Room(root, need);
                    if (!Directory.Exists(root)) { Directory.CreateDirectory(root); try { new DirectoryInfo(root).Attributes |= FileAttributes.Hidden; } catch { } }
                    return Directory.CreateDirectory(Path.Combine(root, kind)).FullName;
                }
                catch (Exception ex) { why = why ?? ex; }
            throw why as IOException ?? new IOException(why.Message, why);
        }

        /// <summary>쓰고 남은 임시 파일을 지운다 (12시간 넘게 그대로인 것만). 예전 버전이 윈도우 임시 폴더에 두던 것도</summary>
        public static void CleanOld(AppSettings s)
        {
            var roots = new List<string> { Path.Combine(ReplayEngine.ClipRoot(s), Near), Path.Combine(Path.GetTempPath(), "Rewynd-tmp") };
            if (Program.Profile.Length == 0) roots.AddRange(new[] { "Rewynd-ts", "Rewynd-preview", "Rewynd-story", "Rewynd-shot" }.Select(n => Path.Combine(Path.GetTempPath(), n)));
            foreach (var r in roots)
                try
                {
                    var d = new DirectoryInfo(r); if (!d.Exists || (d.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    foreach (var f in d.GetFiles("*", SearchOption.AllDirectories)) if (f.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-12)) SafeSave.TryDelete(f.FullName);
                    foreach (var x in d.GetDirectories("*", SearchOption.AllDirectories).OrderByDescending(x => x.FullName.Length)) if (x.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-12)) try { x.Delete(); } catch { }   // 빈 폴더만
                    try { d.Delete(); } catch { }
                }
                catch { }
            // 미리 보기 그림: 오래 쓰지 않은 것 (다시 필요하면 새로 만든다)
            try { foreach (var f in new DirectoryInfo(ClipLibrary.CacheDir).GetFiles("*.jpg")) if (f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(f.Name.StartsWith("frame_") ? -7 : -90)) SafeSave.TryDelete(f.FullName); } catch { }
        }

        /// <summary>글 파일을 한 번에 바꾼다: 쓰다가 꺼져도 앞의 것이 온전히 남는다 (게임의 설정 파일을 고칠 때도)</summary>
        public static void WriteText(string path, string text, Encoding enc)
        {
            string tmp = path + ".rewynd.new";
            try
            {
                using (var f = File.Create(tmp)) { var p = enc.GetPreamble(); f.Write(p, 0, p.Length); var b = enc.GetBytes(text); f.Write(b, 0, b.Length); f.Flush(true); }
                if (File.Exists(path)) File.Replace(tmp, path, null, true); else File.Move(tmp, path);
            }
            catch { SafeSave.TryDelete(tmp); throw; }
        }

        /// <summary>FFmpeg 와 주고받는 파이프(화면 · 소리)는 같은 Windows 사용자만, 이 PC 안에서만</summary>
        public static NamedPipeServerStream Pipe(string name, PipeDirection dir, int max, PipeOptions o, int inBuf, int outBuf)
        {
            var ps = new PipeSecurity();
            using (var id = WindowsIdentity.GetCurrent()) ps.AddAccessRule(new PipeAccessRule(id.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            return new NamedPipeServerStream(name, dir, max, PipeTransmissionMode.Byte, o, inBuf, outBuf, ps);
        }

        /// <summary>영상인 척하는 재생 목록 · 글 파일인가. FFmpeg 는 이름이 아니라 내용을 보고 열어서, 목록 안에 적힌 다른 파일을 읽어 클립에 섞을 수 있다</summary>
        public static bool IsList(string path)
        {
            try
            {
                var b = new byte[4096]; int n = 0, r; using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) while (n < b.Length && (r = f.Read(b, n, b.Length - n)) > 0) n += r;
                if (n == 0) return false; string t = Encoding.ASCII.GetString(b, 0, n).TrimStart('?', ' ', '\t', '\r', '\n');   // ? = 글 앞의 BOM
                if (t.StartsWith("#EXTM3U") || t.StartsWith("ffconcat") || t.StartsWith("[playlist]", StringComparison.OrdinalIgnoreCase) || t.StartsWith("v=0") || t.IndexOf("<MPD", StringComparison.Ordinal) >= 0 || t.IndexOf("#EXT-X-", StringComparison.Ordinal) >= 0) return true;
                return !b.Take(n).Any(c => c < 9);   // 글만 있는 파일 (영상 · 소리 파일의 앞에는 0 이 있다)
            }
            catch { return false; }
        }
    }
}
