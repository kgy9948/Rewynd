using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ReplayLite
{
    /// <summary>이 PC 에 설치된 영상 편집기</summary>
    public sealed class EditorApp
    {
        public string Name, Exe;
        /// <summary>파일을 넘겨주면 바로 여는 편집기. 아니면 편집기를 켜고 클립을 탐색기에서 골라 둔다</summary>
        public bool OpensFile;
        /// <summary>파일 앞에 붙이는 인자</summary>
        public string Before = "";
        /// <summary>Microsoft Store 앱 (Exe 대신 shell:AppsFolder 이름)</summary>
        public bool Store;
    }

    public static class EditorApps
    {
        // 이름 규칙, 실행 파일, 파일을 바로 여는지. 바로 여는 것은 명령줄로 영상 파일을 받는다고 알려진 것만
        static readonly (string name, string match, string exe, bool opens, string before)[] Known =
        {
            ("CutSmith", @"^CutSmith\b", "CutSmith.exe", true, ""),
            ("DaVinci Resolve", @"^DaVinci Resolve\b(?!.*(Panels|Renderer|Keyboard))", "Resolve.exe", false, ""),
            ("Adobe Premiere Pro", @"^Adobe Premiere Pro\b", "Adobe Premiere Pro.exe", false, ""),
            ("Adobe After Effects", @"^Adobe After Effects\b", "AfterFX.exe", false, ""),
            ("VEGAS Pro", @"^(VEGAS|MAGIX VEGAS|Sony Vegas) ?Pro\b", "vegas*.exe", false, ""),
            ("CapCut", @"^CapCut\b", "CapCut.exe", false, ""),
            ("Filmora", @"^(Wondershare )?Filmora", "Wondershare Filmora*.exe", false, ""),
            ("PowerDirector", @"PowerDirector", "PDR.exe", false, ""),
            ("Movavi Video Editor", @"^Movavi Video Editor", "VideoEditor*.exe", false, ""),
            ("곰믹스", @"^(GOM ?Mix|곰 ?믹스)", "GomMix*.exe", false, ""),
            ("Vrew", @"^Vrew\b", "Vrew.exe", false, ""),
            ("VSDC", @"^VSDC .*Editor", "VideoEditor.exe", false, ""),
            ("Shotcut", @"^Shotcut\b", "shotcut.exe", true, ""),
            ("Kdenlive", @"^kdenlive\b", "kdenlive.exe", true, "-i "),
            ("OpenShot", @"^OpenShot\b", "openshot-qt.exe", true, ""),
            ("Avidemux", @"^Avidemux\b", "avidemux.exe", true, ""),
            ("LosslessCut", @"^LosslessCut\b", "LosslessCut.exe", true, ""),
        };
        const string Clipchamp = "Clipchamp.Clipchamp_yxz26nhyzhsrt";

        /// <summary>시험용: 레지스트리 대신 (이름, 아이콘, 설치 폴더)</summary>
        internal static Func<List<(string name, string icon, string dir)>> InstalledForTest;

        static List<(string name, string icon, string dir)> Installed()
        {
            if (InstalledForTest != null) return InstalledForTest(); var r = new List<(string, string, string)>();
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine }) foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                try
                {
                    using (var b = RegistryKey.OpenBaseKey(hive, view)) using (var k = b.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                        if (k != null) foreach (var n in k.GetSubKeyNames()) try { using (var x = k.OpenSubKey(n)) if (x?.GetValue("DisplayName") is string d) r.Add((d, x.GetValue("DisplayIcon") as string, x.GetValue("InstallLocation") as string)); } catch { }
                }
                catch { }
            return r;
        }

        static string FindExe(string icon, string dir, string pattern)
        {
            var rx = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase);
            try { string i = (icon ?? "").Trim().Trim('"'); int c = i.LastIndexOf(','); if (c > 2) i = i.Substring(0, c).Trim().Trim('"'); if (i.Length > 3 && rx.IsMatch(Path.GetFileName(i)) && File.Exists(i)) return i; } catch { }
            try
            {
                dir = (dir ?? "").Trim().Trim('"'); if (dir.Length < 4 || !Directory.Exists(dir)) return null;
                foreach (var d in new[] { dir, Path.Combine(dir, "bin"), Path.Combine(dir, "Support Files") }) if (Directory.Exists(d)) { var f = Directory.GetFiles(d, pattern).FirstOrDefault(x => x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)); if (f != null) return f; }
            }
            catch { }
            return null;
        }

        /// <summary>찾은 편집기들. CutSmith 가 있으면 맨 앞</summary>
        public static List<EditorApp> Find()
        {
            var all = Installed(); var r = new List<EditorApp>();
            foreach (var k in Known)
            {
                string exe = null; foreach (var x in all.Where(x => Regex.IsMatch(x.name.Trim(), k.match, RegexOptions.IgnoreCase))) if ((exe = FindExe(x.icon, x.dir, k.exe)) != null) break;
                // 설치 기록에 폴더가 없는 것들
                if (exe == null && InstalledForTest == null && k.name == "DaVinci Resolve") { string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Blackmagic Design\DaVinci Resolve\Resolve.exe"); if (File.Exists(f)) exe = f; }
                if (exe == null && InstalledForTest == null && k.name == "CapCut") { string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"CapCut\Apps\CapCut.exe"); if (File.Exists(f)) exe = f; }
                if (exe != null && !r.Any(y => string.Equals(y.Exe, exe, StringComparison.OrdinalIgnoreCase))) r.Add(new EditorApp { Name = k.name, Exe = exe, OpensFile = k.opens, Before = k.before });
            }
            if (InstalledForTest == null && Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", Clipchamp))) r.Add(new EditorApp { Name = "Microsoft Clipchamp", Exe = Clipchamp + "!App", Store = true });
            return r;
        }

        /// <summary>설정에 적힌 편집기 (없어졌으면 null). 목록에 없는 프로그램은 직접 고른 것으로 보고 파일을 넘겨준다</summary>
        public static EditorApp Get(string exe, List<EditorApp> found = null)
        {
            if (string.IsNullOrEmpty(exe)) return null; var k = (found ?? Find()).FirstOrDefault(x => string.Equals(x.Exe, exe, StringComparison.OrdinalIgnoreCase)); if (k != null) return k;
            return !exe.Contains("!") && File.Exists(exe) ? new EditorApp { Name = Path.GetFileNameWithoutExtension(exe), Exe = exe, OpensFile = true } : null;
        }

        /// <summary>시험용: 프로그램을 켜는 대신 (실행 파일, 인자)</summary>
        internal static Action<string, string> StartForTest;
        static void Run(string exe, string args) { if (StartForTest != null) { StartForTest(exe, args); return; } Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true }); }

        /// <summary>클립을 그 편집기로 넘긴다. 사용자에게 알릴 말이 있으면 돌려준다</summary>
        public static string Open(EditorApp a, string clip)
        {
            Log.Write("별도 편집기: " + a.Name + (a.OpensFile ? "" : " (클립은 탐색기에서 골라 둠)"));
            if (a.Store) Run("explorer.exe", @"shell:AppsFolder\" + a.Exe); else Run(a.Exe, a.OpensFile ? a.Before + "\"" + clip + "\"" : "");
            if (a.OpensFile) return null;
            Run("explorer.exe", "/select,\"" + clip + "\"");
            return a.Name + "\n" + I18n.T("이 편집기는 다른 프로그램이 넘겨주는 파일을 받지 않아, 클립을 탐색기에서 골라 두었습니다. 편집기로 끌어다 놓으세요.");
        }
    }
}
