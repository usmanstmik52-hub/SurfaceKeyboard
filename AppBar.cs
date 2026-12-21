using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace SurfaceKeyboard;

/// <summary>
/// Mendaftarkan keyboard sebagai "AppBar" di tepi bawah layar (seperti taskbar).
/// Windows lalu menyisihkan ruang itu: jendela yang dimaksimalkan (Explorer, dll.)
/// otomatis hanya memakai area di atas keyboard.
/// </summary>
internal sealed class AppBar
{
    private const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
    private const int ABN_POSCHANGED = 1;
    private const uint ABE_BOTTOM = 3;
    private const int SM_CXSCREEN = 0, SM_CYSCREEN = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rc { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public Rc rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    private readonly IntPtr _hwnd;
    private readonly Action _onPosChanged;
    private readonly uint _callbackMsg = RegisterWindowMessage("SurfaceKeyboard.AppBar");
    private bool _registered;

    public AppBar(IntPtr hwnd, Action onPosChanged)
    {
        _hwnd = hwnd;
        _onPosChanged = onPosChanged;
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    public bool IsRegistered => _registered;

    private APPBARDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<APPBARDATA>(),
        hWnd = _hwnd,
        uCallbackMessage = _callbackMsg,
        uEdge = ABE_BOTTOM,
    };

    /// <summary>Pasang/perbarui keyboard di tepi bawah dengan tinggi tertentu (piksel fisik).</summary>
    public bool DockBottom(int heightPx)
    {
        var d = NewData();
        if (!_registered)
        {
            if (SHAppBarMessage(ABM_NEW, ref d) == UIntPtr.Zero) return false;
            _registered = true;
        }

        int w = NativeMethods.GetSystemMetrics(SM_CXSCREEN);
        int h = NativeMethods.GetSystemMetrics(SM_CYSCREEN);
        heightPx = Math.Clamp(heightPx, 100, h - 100);

        d.rc = new Rc { Left = 0, Right = w, Bottom = h, Top = h - heightPx };
        SHAppBarMessage(ABM_QUERYPOS, ref d);      // geser dari taskbar / appbar lain
        d.rc.Top = d.rc.Bottom - heightPx;         // tinggi tetap, tepi bawah mengikuti hasil query
        SHAppBarMessage(ABM_SETPOS, ref d);

        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST,
            d.rc.Left, d.rc.Top, d.rc.Right - d.rc.Left, d.rc.Bottom - d.rc.Top,
            NativeMethods.SWP_NOACTIVATE);
        return true;
    }

    /// <summary>Lepas ruang yang disisihkan (dipakai saat diminimalkan / ditutup).</summary>
    public void Remove()
    {
        if (!_registered) return;
        var d = NewData();
        SHAppBarMessage(ABM_REMOVE, ref d);
        _registered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_registered && msg == _callbackMsg && wParam.ToInt32() == ABN_POSCHANGED)
            _onPosChanged();
        return IntPtr.Zero;
    }
}
