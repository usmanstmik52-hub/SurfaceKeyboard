using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace SurfaceKeyboard;

internal enum FitMode { Maximize, Fit, Off }

/// <summary>
/// Mengamati jendela baru milik aplikasi lain, lalu memaksimalkannya (di atas keyboard)
/// atau mengecilkannya hingga muat di area di atas keyboard.
/// Setiap jendela hanya diatur sekali, jadi pengguna tetap bebas mengubah ukurannya sesudahnya.
/// </summary>
internal sealed class WindowFitter : IDisposable
{
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint WINEVENT_OUTOFCONTEXT = 0;
    private const int OBJID_WINDOW = 0;
    private const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    private const uint WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000, WS_MAXIMIZEBOX = 0x00010000;
    private const uint WS_VISIBLE = 0x10000000, WS_MAXIMIZE = 0x01000000, WS_MINIMIZE = 0x20000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint GA_ROOT = 2, GW_OWNER = 4;
    private const int SW_MAXIMIZE = 3;
    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int DWMWA_CLOAKED = 14;

    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject,
        int idChild, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)] private struct Rc { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int cbSize; public Rc rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod,
        WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rc r);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after,
        int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MonitorInfo mi);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr h);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr,
        out int value, int size);

    private static readonly HashSet<string> SkipClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "#32770",
        "Windows.UI.Core.CoreWindow", "TaskListThumbnailWnd", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow",
    };

    private readonly IntPtr _ownHwnd;
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly WinEventProc _proc;   // disimpan agar tidak dibuang GC
    private readonly IntPtr _hook;
    private readonly HashSet<IntPtr> _pending = new();
    private readonly HashSet<IntPtr> _seen = new();

    public FitMode Mode { get; set; } = FitMode.Maximize;

    public WindowFitter(IntPtr ownHwnd)
    {
        _ownHwnd = ownHwnd;
        _proc = OnEvent;
        _hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0,
            WINEVENT_OUTOFCONTEXT);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
    }

    private void OnEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (Mode == FitMode.Off || idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (GetAncestor(hwnd, GA_ROOT) != hwnd) return;               // hanya jendela tingkat atas
        if (_seen.Contains(hwnd) || !_pending.Add(hwnd)) return;

        // Beri waktu aplikasi menyelesaikan ukuran dan judul jendelanya.
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            _pending.Remove(hwnd);
            try { Process(hwnd); } catch { /* jendela hilang di tengah proses */ }
        };
        t.Start();
    }

    private bool Eligible(IntPtr h)
    {
        if (!IsWindow(h) || IsIconic(h) || IsZoomed(h)) return false;
        GetWindowThreadProcessId(h, out uint pid);
        if (pid == _ownPid) return false;

        uint style = (uint)GetWindowLong(h, GWL_STYLE);
        uint ex = (uint)GetWindowLong(h, GWL_EXSTYLE);
        if ((style & WS_VISIBLE) == 0 || (style & (WS_MINIMIZE | WS_MAXIMIZE)) != 0) return false;
        if ((style & WS_CAPTION) != WS_CAPTION) return false;          // butuh judul
        if ((style & WS_THICKFRAME) == 0 || (style & WS_MAXIMIZEBOX) == 0) return false; // bisa diubah ukurannya
        if ((ex & WS_EX_TOOLWINDOW) != 0) return false;
        if (GetWindow(h, GW_OWNER) != IntPtr.Zero) return false;       // dialog milik jendela lain
        if (GetWindowTextLength(h) == 0) return false;
        if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;

        var sb = new StringBuilder(64);
        GetClassName(h, sb, sb.Capacity);
        if (SkipClasses.Contains(sb.ToString())) return false;
        return true;
    }

    private void Process(IntPtr h)
    {
        if (Mode == FitMode.Off || !Eligible(h)) return;

        _seen.Add(h);
        if (_seen.Count > 400) _seen.RemoveWhere(x => !IsWindow(x));

        if (!GetWindowRect(h, out Rc r)) return;
        var mi = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST), ref mi)) return;

        int w = r.Right - r.Left, ht = r.Bottom - r.Top;
        if (w < 200 || ht < 150) return;                               // splash / popup kecil
        // Layar penuh (video, game) dibiarkan.
        if (r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top &&
            r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom) return;

        // Batas bawah = bagian atas keyboard (cadangan bila AppBar tidak aktif).
        int limitBottom = mi.rcWork.Bottom;
        bool kbCovers = false;
        if (!IsIconic(_ownHwnd) && GetWindowRect(_ownHwnd, out Rc k) &&
            k.Top > mi.rcMonitor.Top + (mi.rcMonitor.Bottom - mi.rcMonitor.Top) / 3 &&
            k.Left < mi.rcMonitor.Right && k.Right > mi.rcMonitor.Left)
        {
            if (k.Top < limitBottom) { limitBottom = k.Top; kbCovers = true; }
        }

        // Memaksimalkan hanya aman bila Windows sudah menyisihkan ruang keyboard (AppBar aktif).
        if (Mode == FitMode.Maximize && !kbCovers)
        {
            ShowWindowAsync(h, SW_MAXIMIZE);
            return;
        }

        // Mode "Kecilkan" (atau cadangan): muatkan di area kerja di atas keyboard.
        int workW = mi.rcWork.Right - mi.rcWork.Left;
        int workH = limitBottom - mi.rcWork.Top;
        if (workW < 300 || workH < 200) return;

        int nw = Math.Min(w, workW), nh = Math.Min(ht, workH);
        int nx = Math.Clamp(r.Left, mi.rcWork.Left, mi.rcWork.Right - nw);
        int ny = Math.Clamp(r.Top, mi.rcWork.Top, limitBottom - nh);
        if (nx == r.Left && ny == r.Top && nw == w && nh == ht) return;

        SetWindowPos(h, IntPtr.Zero, nx, ny, nw, nh, SWP_NOZORDER | SWP_NOACTIVATE);
    }
}
