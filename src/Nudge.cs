using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace ReplayLite
{
    /// <summary>
    /// 정지 화면에서도 모니터 캡처가 프레임을 주게 한다. Windows 캡처는 화면이 다시 그려질 때만 프레임을 주는데, 프레임이 끊기면
    /// FFmpeg 가 소리까지 붙들어 그동안의 소리가 사라지고, 캡처가 고장 났는지도 알 수 없다 (dup_frames 가 없는 FFmpeg 8.1).
    /// 프레임이 1초 넘게 없을 때만 모서리에 보이지 않는 점(1픽셀 · 불투명도 1/255 · 클릭 통과 · 포커스 안 받음)을 움직여 화면을 다시 그리게 하고, 프레임이 이어지면 치운다.
    /// 그래도 프레임이 없으면 캡처가 멎은 것이다.
    /// </summary>
    sealed class Nudge : IDisposable
    {
        readonly Native.RECT _r; readonly Func<long> _since; volatile bool _stop; long _from; readonly Thread _t;
        /// <summary>점을 움직이기 시작한 지 (ms). 쉬는 중이면 0</summary>
        public long Trying { get { long f = Interlocked.Read(ref _from); return f == 0 ? 0 : Now - f; } }
        static long Now => (long)(VideoClock.Now * 1000);

        /// <param name="since">마지막 프레임이 온 지 (ms)</param>
        public Nudge(Native.RECT monitor, Func<long> since) { _r = monitor; _since = since; _t = new Thread(Run) { IsBackground = true, Name = "정지 화면 깨우기" }; _t.Start(); }
        public void Dispose() => _stop = true;

        void Run()
        {
            IntPtr h = IntPtr.Zero; int n = 0;
            try
            {
                try { Native.SetThreadDpiAwarenessContext(Native.DPI_PER_MONITOR_V2); } catch { }
                while (!_stop)
                {
                    long q = _since(); bool on = h != IntPtr.Zero;
                    // 전체 화면 3D 프로그램 위에는 올리지 않는다
                    if (!on && q > 1000 && !(SHQueryUserNotificationState(out int st) == 0 && st == 3))
                    {
                        h = CreateWindowEx(0x08000000 | 0x80 | 0x20 | 0x80000 | 8, "Static", "", 0x80000000, _r.Right - 4, _r.Bottom - 4, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                        if (h == IntPtr.Zero) { Sleep(5000); continue; }
                        SetLayeredWindowAttributes(h, 0, 1, 2); ShowWindow(h, 8); Interlocked.Exchange(ref _from, Now); n = 0;
                    }
                    else if (on)
                    {
                        // 점이 만든 프레임만 오면 그대로, 화면이 스스로 움직이면(점을 멈춰도 프레임이 옴) 치운다
                        n++; if (q > 250) SetWindowPos(h, IntPtr.Zero, _r.Right - 4 + n % 2, _r.Bottom - 4, 1, 1, 0x15);
                        if (q < 1000) Interlocked.Exchange(ref _from, Now);
                        if (q < 100) _calm++; else _calm = 0;
                        if (_calm >= 8) { DestroyWindow(h); h = IntPtr.Zero; _calm = 0; Interlocked.Exchange(ref _from, 0); }
                    }
                    while (PeekMessage(out var m, IntPtr.Zero, 0, 0, 1)) DispatchMessage(ref m);
                    Sleep(h != IntPtr.Zero ? 120 : 250);
                }
            }
            catch (Exception ex) { Log.Write("정지 화면 깨우기 오류: " + ex.Message); }
            finally { if (h != IntPtr.Zero) DestroyWindow(h); Interlocked.Exchange(ref _from, 0); }
        }
        int _calm;
        void Sleep(int ms) { for (int i = 0; i < ms && !_stop; i += 50) Thread.Sleep(Math.Min(50, ms)); }

        [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr H; public uint M; public IntPtr W, L; public uint T; public int X, Y; public uint P; }
        [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr l);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte a, uint f);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
        [DllImport("user32.dll", EntryPoint = "PeekMessageW")] static extern bool PeekMessage(out MSG m, IntPtr h, uint a, uint b, uint r);
        [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] static extern IntPtr DispatchMessage(ref MSG m);
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int s);
    }
}
