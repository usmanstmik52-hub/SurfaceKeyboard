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
    private readonly CursorOverlay _overlay = new();
    private bool _touchDown, _swallow;       // hanya dipakai thread hook
    private Dispatcher? _hookDispatcher;
    private readonly object _gate = new();
    private Rect _rect = Rect.Empty;          // salinan area touchpad untuk thread hook
    private long _lastPadUse = -10_000;
    private const int GraceMs = 400;          // mouse tiruan bisa datang sesudah jari diangkat
    private int _x, _y;

    /// <summary>True selama ada jari di touchpad / tombol klik.</summary>
    public Func<bool> IsTouching = () => false;

    public PadCursor(IntPtr window, Func<Rect> padArea)
    {
        _window = window;
        _padArea = padArea;
        if (GetCursorPos(out var p)) { _x = p.X; _y = p.Y; }

        _proc = HookProc; // disimpan agar tidak dibuang garbage collector
        // Hook dipasang di thread sendiri. Kalau menumpang thread UI yang sedang sibuk,
        // Windows melewati hook yang lambat dan "klik kiri" tiruan lolos.
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            _hookDispatcher = Dispatcher.CurrentDispatcher;
            _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
            ready.Set();
            Dispatcher.Run();
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        })
        { IsBackground = true, Priority = ThreadPriority.Highest };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();

        _track.Tick += (_, _) => Track();
        _track.Start();
    }

    // Ingat posisi kursor hanya saat berada di luar aplikasi ini
    // (misalnya digerakkan mouse fisik atau trackpad Type Cover).
    private void Track()
    {
        var area = _padArea();
        lock (_gate) _rect = area;
        if (IsTouching()) MarkUse();
        if (!IsTouching()) _overlay.HideWhenIdle();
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
            if (fromTouch)
            {
                bool fromPad;
                lock (_gate) fromPad = _rect.Contains(new Point(m.pt.X, m.pt.Y));
                // Posisi saja tidak cukup: selagi touchpad dipakai, semua mouse tiruan ditahan.
                fromPad |= Environment.TickCount64 - Interlocked.Read(ref _lastPadUse) < GraceMs;
                if (ShouldBlock((int)wParam, fromPad))
                    return (IntPtr)1; // jangan biarkan kursor lompat / klik ikut tertekan
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    // Sentuhan yang BERAWAL di touchpad diblokir sampai jari diangkat, walaupun
    // jarinya keluar area. Tanpa ini Windows menganggapnya "klik kiri sambil geser"
    // di layar, sehingga memblok teks atau menyeret file.
    private bool ShouldBlock(int msg, bool inside)
    {
        if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN)
        {
            _touchDown = true;
            _swallow = inside;
            return inside;
        }
        if (msg is WM_LBUTTONUP or WM_RBUTTONUP)
        {
            bool block = _touchDown ? _swallow : inside;
            _touchDown = _swallow = false;
            return block;
        }
        return _touchDown ? _swallow : inside;
    }

    /// <summary>Mulai menampilkan kursor bayangan yang stabil (anti kedip).</summary>
    public void Begin()
    {
        var area = _padArea();
        lock (_gate) _rect = area;
        MarkUse();
        _overlay.Show(_x, _y);
    }

    public void MarkUse() => Interlocked.Exchange(ref _lastPadUse, Environment.TickCount64);

    public void Move(int dx, int dy)
    {
        int left = GetSystemMetrics(SM_XVIRTUALSCREEN), top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int w = GetSystemMetrics(SM_CXVIRTUALSCREEN), h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        _x = Math.Clamp(_x + dx, left, left + w - 1);
        _y = Math.Clamp(_y + dy, top, top + h - 1);
        Restore();
    }

    /// <summary>Letakkan (dan tampilkan) kursor di posisi tersimpan.</summary>
    public void Restore()
    {
        _overlay.Follow(_x, _y);
        InputSender.MouseMoveTo(_x, _y);
    }

    public void Dispose()
    {
        _track.Stop();
        _overlay.Close();
        _hookDispatcher?.InvokeShutdown(); // thread hook melepas hook-nya sendiri
    }
}
