using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ReplayLite
{
    /// <summary>전역 단축키 (RegisterHotKey) — 게임이 포커스를 잡고 있어도 동작</summary>
    public sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        public event Action Pressed;
        readonly int Id;
        bool _registered;

        public HotkeyWindow(int id = 0x5250) { Id = id; CreateHandle(new CreateParams()); }

        public bool Register(Keys keys)
        {
            Unregister();
            Keys key = keys & Keys.KeyCode;
            if (key == Keys.None) return true;
            uint mods = Native.MOD_NOREPEAT;
            if ((keys & Keys.Control) != 0) mods |= Native.MOD_CONTROL;
            if ((keys & Keys.Alt) != 0) mods |= Native.MOD_ALT;
            if ((keys & Keys.Shift) != 0) mods |= Native.MOD_SHIFT;
            _registered = Native.RegisterHotKey(Handle, Id, mods, (uint)key);
            if (!_registered) Log.Write("단축키 등록 실패 (다른 프로그램이 사용 중일 수 있음): " + HotkeyText(keys));
            return _registered;
        }

        public void Unregister()
        {
            if (_registered) Native.UnregisterHotKey(Handle, Id);
            _registered = false;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY && m.WParam.ToInt32() == Id) Pressed?.Invoke();
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            Unregister();
            DestroyHandle();
        }

        public static string HotkeyText(Keys k)
        {
            if ((k & Keys.KeyCode) == Keys.None) return "없음";
            string s = "";
            if ((k & Keys.Control) != 0) s += "Ctrl + ";
            if ((k & Keys.Alt) != 0) s += "Alt + ";
            if ((k & Keys.Shift) != 0) s += "Shift + ";
            Keys key = k & Keys.KeyCode;
            string name = key.ToString();
            if (key >= Keys.D0 && key <= Keys.D9) name = name.Substring(1);
            else if (key >= Keys.NumPad0 && key <= Keys.NumPad9) name = "Num " + name.Substring(6);
            return s + name;
        }
    }

    /// <summary>Windows 시작 시 자동 실행 (관리자 권한으로 실행 중이면 작업 스케줄러로 '가장 높은 권한' 등록)</summary>
    public static class AutoStart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "Rewynd";

        public static void Apply(bool enable)
        {
            string exe = Application.ExecutablePath;
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (enable && !WindowEnumerator.IsAdmin) k.SetValue(Name, "\"" + exe + "\" --tray");
                    else k.DeleteValue(Name, false);
                }
            }
            catch (Exception ex) { Log.Write("자동 실행 레지스트리 오류: " + ex.Message); }

            if (!WindowEnumerator.IsAdmin) return;
            // 관리자 권한 자동 실행은 UAC 창 없이 실행되도록 작업 스케줄러 사용
            string args = enable
                ? $"/Create /F /TN \"{Name}\" /SC ONLOGON /RL HIGHEST /TR \"\\\"{exe}\\\" --tray\""
                : $"/Delete /F /TN \"{Name}\"";
            Encoders.RunCapture("schtasks.exe", args, 10000, out int code);
            if (code != 0 && enable) Log.Write("작업 스케줄러 등록 실패 code=" + code);
        }
    }

    /// <summary>FFmpeg 자동 다운로드 (BtbN 빌드: gfxcapture / NVENC / AMF / QSV / x264 포함)</summary>
    public static class FfmpegDownloader
    {
        public const string Url = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";

        public static string InstallDir => Path.Combine(Brand.UserDir(Environment.SpecialFolder.LocalApplicationData, create: false), "ffmpeg");   // 포터블이어도 사용자 폴더 (DeckNow 와 같이 씀)

        /// <summary>BtbN 이 같은 릴리스에 올리는 SHA-256 목록</summary>
        static string SumsUrl => Url.Substring(0, Url.LastIndexOf('/') + 1) + "checksums.sha256";
        internal static string SumOf(string list, string file)
        {
            foreach (var l in (list ?? "").Split('\n')) { var p = l.Trim().Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries); if (p.Length == 2 && p[0].Length == 64 && p[0].All(Uri.IsHexDigit) && p[1].Trim().TrimStart('*') == file) return p[0].ToLowerInvariant(); }
            return null;
        }
        internal static Func<string, string, IProgress<int>, Task> GetForTest;
        static async Task Get(string url, string file, IProgress<int> progress)
        {
            if (GetForTest != null) { await GetForTest(url, file, progress); return; }
            using (var wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "Rewynd");
                wc.DownloadProgressChanged += (o, e) => progress?.Report(e.ProgressPercentage);
                await wc.DownloadFileTaskAsync(new Uri(url), file);
            }
        }

        /// <summary>받아서, 함께 올라온 확인 값과 같을 때만 ffmpeg.exe 를 꺼낸다. 있던 ffmpeg.exe 는 새것이 온전할 때만 바뀐다</summary>
        public static async Task<string> DownloadAsync(IProgress<int> progress, string dir = null)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; dir = dir ?? InstallDir;
            Work.Room(dir, 600L << 20); Directory.CreateDirectory(dir);
            string work = Path.Combine(dir, "get-" + Guid.NewGuid().ToString("N").Substring(0, 12)), zip = Path.Combine(work, "ffmpeg.zip"), sums = Path.Combine(work, "sums.txt"); Directory.CreateDirectory(work);
            try
            {
                for (int i = 0; ; i++)   // 새 빌드가 올라오는 사이였으면 목록과 파일이 어긋날 수 있어 한 번 더
                {
                    await Get(SumsUrl, sums, null); string want = SumOf(File.ReadAllText(sums), Url.Substring(Url.LastIndexOf('/') + 1));
                    if (want == null) throw new IOException("FFmpeg 이 진짜인지 확인할 값을 받지 못했습니다. 잠시 뒤 다시 해 주세요.");
                    await Get(Url, zip, progress); string got = await Task.Run(() => { using (var f = File.OpenRead(zip)) return UpdateCheck.Sha(f); });
                    if (got == want) break;
                    Log.Write("받은 FFmpeg 의 확인 값이 다름"); if (i == 1) throw new IOException("받은 FFmpeg 이 올라온 것과 달라 쓰지 않았습니다. 잠시 뒤 다시 해 주세요.");
                }
                return await Task.Run(() =>
                {
                    string fresh = Path.Combine(work, "ffmpeg.exe"), dst = Path.Combine(dir, "ffmpeg.exe");
                    using (var z = ZipFile.OpenRead(zip))
                    {
                        var e = z.Entries.FirstOrDefault(x => x.FullName.Replace('\\', '/').EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase));
                        if (e == null) throw new IOException("압축 파일에서 ffmpeg.exe 를 찾지 못했습니다");
                        e.ExtractToFile(fresh, true);
                    }
                    if (File.Exists(dst)) File.Replace(fresh, dst, null, true); else File.Move(fresh, dst);
                    return dst;
                });
            }
            finally { try { Directory.Delete(work, true); } catch { } }
        }
    }

    public static class Elevation
    {
        /// <summary>관리자 권한으로 자기 자신을 다시 실행. 성공하면 true (호출자는 종료해야 함)</summary>
        public static bool RestartAsAdmin(string extraArgs = "")
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath,
                    ($"--wait-pid {Process.GetCurrentProcess().Id} {extraArgs}" + (Program.Profile.Length > 1 ? " --profile " + Program.Profile.Substring(1) : "")).Trim())
                { UseShellExecute = true, Verb = "runas" };
                Process.Start(psi);
                return true;
            }
            catch (System.ComponentModel.Win32Exception) { return false; } // 사용자가 UAC 취소
        }
    }
}
