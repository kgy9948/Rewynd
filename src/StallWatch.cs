using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace ReplayLite
{
    /// <summary>
    /// 캡처가 조용히 멎은 것을 알아챈다. Windows 캡처는 화면이 바뀌지 않으면 프레임을 주지 않으므로 '안 온다'만으로는 정지 화면인지 고장인지 모른다
    /// (실제로 모니터 캡처가 오류 없이 멎어 15시간 동안 소리만 모인 일이 있었다). 그래서 화면을 따로 드문드문 읽어, 화면은 바뀌는데 프레임이 오지 않으면 다시 시작하게 한다.
    /// </summary>
    public sealed class StallWatch
    {
        const int Look = 2000;
        int _level, _idle, _hints, _n; long _last = long.MinValue; int[] _pix; Point? _cur; volatile bool _poke; long _pokeAt = long.MinValue;

        /// <summary>모니터 구성이 바뀜 · 절전에서 깨어남 · 잠금이 풀림: 그 뒤로 프레임이 없으면 기다리지 않고 다시 시작</summary>
        public void Poke() => _poke = true;

        /// <summary>1초마다. 다시 시작해야 하면 그 까닭, 아니면 null</summary>
        /// <param name="since">마지막 프레임이 온 지 (ms)</param>
        /// <param name="frames">이번에 시작한 뒤로 온 프레임 수</param>
        /// <param name="hidden">창이 최소화됨 등으로 프레임이 없는 것이 당연함</param>
        /// <param name="busy">늘 움직이는 것이 당연한 대상 (게임 · 카메라)</param>
        /// <param name="slow">CPU 인코더: 프레임 몇 장이 더 와야 첫 화면이 나오므로 까닭 없이 다시 시작하지 않게 더 오래 기다린다</param>
        /// <param name="sure">화면을 일부러 다시 그리게 했는데도 안 옴 · 소리까지 아무것도 안 옴 → 멎은 것이 확실</param>
        /// <param name="user">지금 누군가 PC 를 쓰고 있음: 모니터가 꺼져 있던 동안 벌어진 간격을 다 기다리지 않는다</param>
        public string Tick(long now, long since, long frames, bool hidden, bool busy, bool slow, Func<int[]> pixels, Func<Point?> cursor, bool sure = false, bool user = false)
        {
            if (_poke) { _poke = false; _pokeAt = now; }
            if (since < Look || hidden)
            {
                _hints = 0; _pix = null; _cur = null; if (since < Look) { if (_pokeAt != long.MinValue && now - _pokeAt > 10000) _pokeAt = long.MinValue; if (frames >= 10) _level = _idle = 0; }
                return null;
            }
            if (_pokeAt != long.MinValue) { _pokeAt = long.MinValue; _hints += 2; }
            if (sure) _hints = Math.Max(_hints, 2);
            if (_n++ % 2 == 0 || since < 15000)
            {
                var p = pixels?.Invoke(); if (p != null) { if (_pix != null && Differ(_pix, p)) _hints++; _pix = p; }
                var c = cursor?.Invoke(); if (c != null) { if (_cur != null && _cur != c) _hints++; _cur = c; }
            }
            if (_last != long.MinValue && now - _last < Math.Min(user ? 20000 : 600000, 5000L << Math.Min(_level, 7))) return null;
            if (_hints >= 2 && since >= 4000) { _level++; return Go(now, $"캡처가 {since / 1000}초째 멎어 있음"); }
            if (since >= Math.Min(600000, (busy ? 20000L : slow ? 600000 : 300000) << Math.Min(_idle, 5))) { _idle++; return Go(now, $"캡처에서 {since / 1000}초째 새 화면이 없음"); }
            return null;
        }
        string Go(long now, string why) { _last = now; _hints = 0; _pix = null; _cur = null; return why; }
        static bool Differ(int[] a, int[] b) { if (a.Length != b.Length) return true; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return true; return false; }

        [StructLayout(LayoutKind.Sequential)] struct LASTINPUT { public uint Size, Time; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUT p);
        /// <summary>10초 안에 키보드 · 마우스를 썼는지</summary>
        public static bool UserHere() { var l = new LASTINPUT { Size = 8 }; return GetLastInputInfo(ref l) && unchecked((uint)Environment.TickCount - l.Time) < 10000; }

        // ── 화면 읽기 (48×27 점만, 메모리에서 견주고 버린다) ──
        /// <summary>시험용: 화면 대신</summary>
        internal static Func<int[]> PixelsForTest;
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int m);
        [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int sw, int sh, int rop);

        internal static int[] Pixels(Native.RECT r)
        {
            if (PixelsForTest != null) return PixelsForTest();
            if (r.Width < 64 || r.Height < 64) return null;
            const int W = 48, H = 27; IntPtr dc = GetDC(IntPtr.Zero); if (dc == IntPtr.Zero) return null;
            try
            {
                using (var b = new Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                {
                    using (var g = Graphics.FromImage(b)) { var to = g.GetHdc(); SetStretchBltMode(to, 3); bool ok = StretchBlt(to, 0, 0, W, H, dc, r.Left, r.Top, r.Width, r.Height, 0x00CC0020); g.ReleaseHdc(to); if (!ok) return null; }
                    var d = b.LockBits(new Rectangle(0, 0, W, H), System.Drawing.Imaging.ImageLockMode.ReadOnly, b.PixelFormat); var px = new int[W * H];
                    Marshal.Copy(d.Scan0, px, 0, px.Length); b.UnlockBits(d); return px;
                }
            }
            catch { return null; }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }

        /// <summary>r 안에 있는 마우스 자리 (밖이면 null)</summary>
        internal static Point? Cursor(Native.RECT r) => PixelsForTest == null && GetCursorPos(out var p) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom ? p : (Point?)null;
    }
}
