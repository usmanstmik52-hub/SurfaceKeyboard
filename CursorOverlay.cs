using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static SurfaceKeyboard.NativeMethods;

namespace SurfaceKeyboard;

/// <summary>
/// Windows menyembunyikan kursor setiap kali layar disentuh, lalu muncul lagi saat
/// kursor digerakkan, sehingga terlihat berkedip. Jendela kecil tembus-klik ini
/// menggambar salinan kursor di posisi yang sama selama touchpad dipakai.
/// </summary>
internal sealed class CursorOverlay
{
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly Window _window;
    private readonly IntPtr _hwnd;
    private IntPtr _shape;
    private int _hotX, _hotY, _w = 32, _h = 32;
    private DateTime _lastUse;
    private bool _visible;

    public CursorOverlay()
    {
        _window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Width = 32,
            Height = 32,
            Content = _image,
        };
        _hwnd = new WindowInteropHelper(_window).EnsureHandle();
        int ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        SetWindowLong(_hwnd, GWL_EXSTYLE,
            ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    public void Show(int x, int y)
    {
        LoadShape();
        if (!_visible) { _visible = true; _window.Show(); }
        Follow(x, y);
    }

    public void Follow(int x, int y)
    {
        _lastUse = DateTime.UtcNow;
        if (!_visible) return;
        LoadShape();
        SetWindowPos(_hwnd, HWND_TOPMOST, x - _hotX, y - _hotY, _w, _h, SWP_NOACTIVATE);
    }

    /// <summary>Sembunyikan setelah kursor asli sempat tampil kembali.</summary>
    public void HideWhenIdle()
    {
        if (!_visible || (DateTime.UtcNow - _lastUse).TotalMilliseconds < 200) return;
        _visible = false;
        _window.Hide();
    }

    public void Close() => _window.Close();

    // Ikuti bentuk kursor saat ini (panah, tangan, teks, dll).
    private void LoadShape()
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || ci.hCursor == IntPtr.Zero || ci.hCursor == _shape) return;
        if (!TryUse(ci.hCursor)) TryUse(LoadCursor(IntPtr.Zero, (IntPtr)32512)); // panah
        _shape = ci.hCursor;
    }

    private bool TryUse(IntPtr cursor)
    {
        if (!GetIconInfo(cursor, out var info)) return false;
        bool colored = info.hbmColor != IntPtr.Zero;
        DeleteObject(info.hbmMask);
        if (colored) DeleteObject(info.hbmColor);
        if (!colored && cursor != LoadCursor(IntPtr.Zero, (IntPtr)32512)) return false;

        var bmp = Imaging.CreateBitmapSourceFromHIcon(cursor, Int32Rect.Empty,
            BitmapSizeOptions.FromEmptyOptions());
        _image.Source = bmp;
        _hotX = info.xHotspot;
        _hotY = info.yHotspot;
        _w = bmp.PixelWidth;
        _h = bmp.PixelHeight;
        return true;
    }
}
