using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using static SurfaceKeyboard.NativeMethods;

namespace SurfaceKeyboard;

/// <summary>
/// Windows memindahkan kursor ke titik yang disentuh jari. Kelas ini menyimpan
/// posisi kursor "asli" sendiri, memblokir mouse tiruan dari sentuhan di area
/// touchpad, lalu mengembalikan kursor ke posisi yang tersimpan.
/// </summary>
internal sealed class PadCursor : IDisposable
{
    private readonly IntPtr _window;
    private readonly Func<Rect> _padArea;   // koordinat layar (piksel)
    private readonly LowLevelMouseProc _proc;
    private readonly DispatcherTimer _track = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private IntPtr _hook;
    private int _x, _y;

    /// <summary>True selama ada jari di touchpad / tombol klik.</summary>
    public Func<bool> IsTouching = () => false;

    public PadCursor(IntPtr window, Func<Rect> padArea)
    {
        _window = window;
        _padArea = padArea;
        if (GetCursorPos(out var p)) { _x = p.X; _y = p.Y; }

        _proc = HookProc; // disimpan agar tidak dibuang garbage collector
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);

        _track.Tick += (_, _) => Track();
        _track.Start();
    }

    // Ingat posisi kursor hanya saat berada di luar aplikasi ini
    // (misalnya digerakkan mouse fisik atau trackpad Type Cover).
    private void Track()
    {
        if (IsTouching() || !GetCursorPos(out var p) || !GetWindowRect(_window, out var r)) return;
        if (p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom) return;
        _x = p.X;
        _y = p.Y;
    }

    private IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            bool fromTouch = ((ulong)m.dwExtraInfo & 0xFFFFFF00UL) == 0xFF515700UL;
            if (fromTouch && _padArea().Contains(new Point(m.pt.X, m.pt.Y)))
                return (IntPtr)1; // jangan biarkan kursor lompat ke jari
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    public void Move(int dx, int dy)
    {
        int left = GetSystemMetrics(SM_XVIRTUALSCREEN), top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int w = GetSystemMetrics(SM_CXVIRTUALSCREEN), h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        _x = Math.Clamp(_x + dx, left, left + w - 1);
        _y = Math.Clamp(_y + dy, top, top + h - 1);
        Restore();
    }

    /// <summary>Letakkan (dan tampilkan) kursor di posisi tersimpan.</summary>
    public void Restore() => InputSender.MouseMoveTo(_x, _y);

    public void Dispose()
    {
        _track.Stop();
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }
}
