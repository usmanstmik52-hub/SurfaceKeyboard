using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SurfaceKeyboard;

public partial class MainWindow : Window
{
    // ================= Tipe pendukung =================

    private enum ModState { Off, Once, Locked }

    private readonly record struct Spec(string Label, ushort Vk, double W, string? Shift, bool Dark, bool Ext);

    private sealed class KeyInfo
    {
        public string Label = "";
        public string? ShiftLabel;
        public ushort Vk;
        public bool Extended;
        public bool IsLetter;
        public bool IsModifier;
        public bool IsToggleLock;
        public Brush BaseBrush = Brushes.Gray;
        public Button Button = null!;
    }

    // ================= Warna =================

    private static SolidColorBrush Hex(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private static readonly Brush KeyBrush = Hex("#FF3A3C45");
    private static readonly Brush DarkKeyBrush = Hex("#FF2A2C34");
    private static readonly Brush OnceBrush = Hex("#FF5B8DEF");     // modifier aktif sekali
    private static readonly Brush LockedBrush = Hex("#FFE0952B");   // modifier terkunci / toggle ON

    // ================= State =================

    private static readonly ushort[] ModifierVks =
    {
        VK.LShift, VK.RShift, VK.LControl, VK.RControl, VK.LMenu, VK.RMenu, VK.LWin, VK.RWin
    };

    private readonly List<KeyInfo> _keys = new();
    private readonly Dictionary<ushort, ModState> _mods = new();

    private readonly DispatcherTimer _repeatTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _topTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private NativeMethods.WinEventProc? _foregroundProc; // disimpan agar tidak dibuang GC
    private IntPtr _foregroundHook;
    private KeyInfo? _heldKey;
    private bool _repeating;

    private Grid _numpadGrid = null!;
    private ColumnDefinition _numGapCol = null!;
    private ColumnDefinition _numCol = null!;
    private bool _numpadVisible;
    private bool _naturalScroll = true;
    private double _heightFraction = 0.25;
    private IntPtr _hwnd;

    // Touchpad
    private readonly Dictionary<int, Point> _touches = new();
    private int _maxTouches;
    private Point _startPos;
    private bool _moved;          // jari sudah benar-benar bergeser
    private const double MoveSlop = 2; // DIP, peredam getaran awal
    private double _remX, _remY, _scrollX, _scrollY;

    // Ketuk dua kali = pilih (satu klik kiri). Ketukan kedua ditahan lalu digeser = blok / seret.
    // Ketukan tunggal sengaja diabaikan supaya sentuhan tak sengaja tidak memilih apa pun.
    private long _touchStartTick, _lastTapTick;
    private Point _lastTapPos;
    private bool _tapMoved;      // jari bergeser lebih dari batas ketukan
    private bool _padDragging;   // tombol kiri sedang ditahan oleh ketuk-dua-kali-tahan
    private const long TapMaxMs = 350, DoubleTapGapMs = 500;
    private const double TapSlop = 14;          // DIP, jari wajar sedikit goyang saat mengetuk
    private const double DoubleTapRadius = 70;  // DIP

    private readonly bool[] _ptrHeld = new bool[3];
    private PadCursor? _cursor;
    private AppBar? _appBar;
    private WindowFitter? _fitter;

    // ================= Inisialisasi =================

    public MainWindow()
    {
        InitializeComponent();

        foreach (var vk in ModifierVks) _mods[vk] = ModState.Off;

        BuildKeyboard();

        _repeatTimer.Tick += RepeatTimer_Tick;
        _syncTimer.Tick += (_, _) => RefreshVisuals();
        _topTimer.Tick += (_, _) => KeepOnTop();

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            PositionAtBottom();
            RefreshVisuals();
            _syncTimer.Start();
            _topTimer.Start();
        };
        StateChanged += (_, _) =>
        {
            // Diminimalkan: kembalikan ruang layar ke aplikasi lain.
            if (WindowState == WindowState.Minimized) _appBar?.Remove();
            else PositionAtBottom();
        };
        Closing += (_, _) =>
        {
            _fitter?.Dispose();
            _appBar?.Remove();
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            ReleaseEverything();
            if (_foregroundHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_foregroundHook);
            _cursor?.Dispose();
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;

        // Jendela tidak boleh mencuri fokus dari aplikasi tujuan.
        int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex | NativeMethods.WS_EX_NOACTIVATE);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);

        // Begitu jendela lain tampil ke depan, langsung naikkan keyboard lagi.
        _foregroundProc = (_, _, _, _, _, _, _) => Dispatcher.BeginInvoke(KeepOnTop);
        _foregroundHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _foregroundProc, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT);

        _fitter = new WindowFitter(_hwnd);
        _appBar = new AppBar(_hwnd, () => Dispatcher.BeginInvoke(PositionAtBottom));

        _cursor = new PadCursor(_hwnd, PadScreenRect)
        {
            IsTouching = () => _touches.Count > 0 || _ptrHeld[0] || _ptrHeld[1],
        };
    }

    private Rect PadScreenRect()
    {
        if (!PadArea.IsVisible || PresentationSource.FromVisual(PadArea) is null) return Rect.Empty;
        return new Rect(PadArea.PointToScreen(new Point(0, 0)),
                        PadArea.PointToScreen(new Point(PadArea.ActualWidth, PadArea.ActualHeight)));
    }

    // Jalankan sesudah Windows selesai memproses sentuhan.
    private void AfterTouch(Action action)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            _cursor?.Restore();
            action();
        };
        t.Start();
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return (IntPtr)NativeMethods.MA_NOACTIVATE;
        }
        return IntPtr.Zero;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(PositionAtBottom);

    private void PositionAtBottom()
    {
        if (WindowState != WindowState.Normal) return;

        // Utama: sisihkan ruang di tepi bawah layar, sehingga jendela lain
        // yang dimaksimalkan otomatis memakai sisa ruang di atas keyboard.
        if (_appBar is not null)
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
            int px = (int)Math.Round(SystemParameters.PrimaryScreenHeight * _heightFraction * scale);
            if (_appBar.DockBottom(px)) return;
        }

        // Cadangan bila pendaftaran AppBar gagal: tempel di dasar area kerja.
        var wa = SystemParameters.WorkArea;
        double h = Math.Min(wa.Height, SystemParameters.PrimaryScreenHeight * _heightFraction);
        Width = wa.Width;
        Height = h;
        Left = wa.Left;
        Top = wa.Bottom - h;
    }

    private void KeepOnTop()
    {
        if (_hwnd == IntPtr.Zero || WindowState == WindowState.Minimized) return;
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    // ================= Definisi tombol =================

    private static Spec Ch(string label, string shift, ushort vk, double w = 1) =>
        new(label, vk, w, shift, false, false);

    private static Spec Letter(char c) =>
        new(char.ToLower(c).ToString(), (ushort)char.ToUpper(c), 1, char.ToUpper(c).ToString(), false, false);

    private static Spec Sp(string label, ushort vk, double w = 1, bool ext = false) =>
        new(label, vk, w, null, true, ext);

    private static Spec Num(string label, ushort vk, bool ext = false) =>
        new(label, vk, 1, null, false, ext);

    private static Spec Gap(double w) => new("", 0, w, null, false, false);

    private void BuildKeyboard()
    {
        var root = KeyboardGrid;

        // 6 baris: baris fungsi sedikit lebih pendek.
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.75, GridUnitType.Star) });
        for (int i = 0; i < 5; i++)
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(15, GridUnitType.Star) });   // blok utama
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.35, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });    // navigasi
        _numGapCol = new ColumnDefinition { Width = new GridLength(0) };
        _numCol = new ColumnDefinition { Width = new GridLength(0) };
        root.ColumnDefinitions.Add(_numGapCol);
        root.ColumnDefinitions.Add(_numCol);                                                                  // numpad

        // ---- Blok utama (total lebar tiap baris = 15) ----
        var r0 = new List<Spec> { Sp("Esc", VK.Escape), Gap(2.0 / 3) };
        for (int i = 0; i < 12; i++)
        {
            r0.Add(Sp($"F{i + 1}", (ushort)(VK.F1 + i)));
            if (i % 4 == 3 && i < 11) r0.Add(Gap(2.0 / 3));
        }

        var r1 = new List<Spec>
        {
            Ch("`", "~", VK.Oem3),
            Ch("1", "!", (ushort)'1'), Ch("2", "@", (ushort)'2'), Ch("3", "#", (ushort)'3'),
            Ch("4", "$", (ushort)'4'), Ch("5", "%", (ushort)'5'), Ch("6", "^", (ushort)'6'),
            Ch("7", "&", (ushort)'7'), Ch("8", "*", (ushort)'8'), Ch("9", "(", (ushort)'9'),
            Ch("0", ")", (ushort)'0'),
            Ch("-", "_", VK.OemMinus), Ch("=", "+", VK.OemPlus),
            Sp("Backspace", VK.Back, 2),
        };

        var r2 = new List<Spec> { Sp("Tab", VK.Tab, 1.5) };
        foreach (char c in "QWERTYUIOP") r2.Add(Letter(c));
        r2.Add(Ch("[", "{", VK.Oem4));
        r2.Add(Ch("]", "}", VK.Oem6));
        r2.Add(Ch("\\", "|", VK.Oem5, 1.5));

        var r3 = new List<Spec> { Sp("Caps", VK.Capital, 1.75) };
        foreach (char c in "ASDFGHJKL") r3.Add(Letter(c));
        r3.Add(Ch(";", ":", VK.Oem1));
        r3.Add(Ch("'", "\"", VK.Oem7));
        r3.Add(Sp("Enter", VK.Return, 2.25));

        var r4 = new List<Spec> { Sp("Shift", VK.LShift, 2.25) };
        foreach (char c in "ZXCVBNM") r4.Add(Letter(c));
        r4.Add(Ch(",", "<", VK.OemComma));
        r4.Add(Ch(".", ">", VK.OemPeriod));
        r4.Add(Ch("/", "?", VK.Oem2));
        r4.Add(Sp("Shift", VK.RShift, 2.75));

        var r5 = new List<Spec>
        {
            Sp("Ctrl", VK.LControl, 1.25),
            Sp("Win", VK.LWin, 1.25),
            Sp("Alt", VK.LMenu, 1.25),
            new("", VK.Space, 6.25, null, false, false),
            Sp("Alt", VK.RMenu, 1.25),
            Sp("Win", VK.RWin, 1.25),
            Sp("Menu", VK.Apps, 1.25),
            Sp("Ctrl", VK.RControl, 1.25),
        };

        var mainRows = new[] { r0, r1, r2, r3, r4, r5 };
        for (int i = 0; i < mainRows.Length; i++)
        {
            var row = BuildRow(mainRows[i]);
            Grid.SetRow(row, i);
            Grid.SetColumn(row, 0);
            root.Children.Add(row);
        }

        // ---- Blok navigasi (lebar 3) ----
        var nav = new[]
        {
            new List<Spec> { Sp("PrtSc", VK.Snapshot), Sp("ScrLk", VK.Scroll), Sp("Pause", VK.Pause) },
            new List<Spec> { Sp("Ins", VK.Insert), Sp("Home", VK.Home), Sp("PgUp", VK.Prior) },
            new List<Spec> { Sp("Del", VK.Delete), Sp("End", VK.End), Sp("PgDn", VK.Next) },
            new List<Spec>(),
            new List<Spec> { Gap(1), Sp("↑", VK.Up), Gap(1) },
            new List<Spec> { Sp("←", VK.Left), Sp("↓", VK.Down), Sp("→", VK.Right) },
        };
        for (int i = 0; i < nav.Length; i++)
        {
            if (nav[i].Count == 0) continue;
            var row = BuildRow(nav[i]);
            Grid.SetRow(row, i);
            Grid.SetColumn(row, 2);
            root.Children.Add(row);
        }

        // ---- Numpad (opsional, selaras dengan baris 1-5) ----
        _numpadGrid = new Grid { Visibility = Visibility.Collapsed };
        for (int i = 0; i < 4; i++) _numpadGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 5; i++) _numpadGrid.RowDefinitions.Add(new RowDefinition());

        void AddNum(Spec s, int row, int col, int rowSpan = 1, int colSpan = 1)
        {
            var b = CreateKey(s);
            Grid.SetRow(b, row);
            Grid.SetColumn(b, col);
            Grid.SetRowSpan(b, rowSpan);
            Grid.SetColumnSpan(b, colSpan);
            _numpadGrid.Children.Add(b);
        }

        AddNum(Sp("Num", VK.NumLock), 0, 0);
        AddNum(Num("/", VK.Divide, true), 0, 1);
        AddNum(Num("*", VK.Multiply), 0, 2);
        AddNum(Num("-", VK.Subtract), 0, 3);
        AddNum(Num("7", VK.Numpad7), 1, 0);
        AddNum(Num("8", VK.Numpad8), 1, 1);
        AddNum(Num("9", VK.Numpad9), 1, 2);
        AddNum(Num("+", VK.Add), 1, 3, 2);
        AddNum(Num("4", VK.Numpad4), 2, 0);
        AddNum(Num("5", VK.Numpad5), 2, 1);
        AddNum(Num("6", VK.Numpad6), 2, 2);
        AddNum(Num("1", VK.Numpad1), 3, 0);
        AddNum(Num("2", VK.Numpad2), 3, 1);
        AddNum(Num("3", VK.Numpad3), 3, 2);
        AddNum(new Spec("Enter", VK.Return, 1, null, true, true), 3, 3, 2);
        AddNum(Num("0", VK.Numpad0), 4, 0, 1, 2);
        AddNum(Num(".", VK.Decimal), 4, 2);

        Grid.SetRow(_numpadGrid, 1);
        Grid.SetRowSpan(_numpadGrid, 5);
        Grid.SetColumn(_numpadGrid, 4);
        root.Children.Add(_numpadGrid);
    }

    private Grid BuildRow(IReadOnlyList<Spec> specs)
    {
        var g = new Grid();
        for (int i = 0; i < specs.Count; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(specs[i].W, GridUnitType.Star) });
            if (specs[i].Vk == 0) continue; // spasi kosong
            var btn = CreateKey(specs[i]);
            Grid.SetColumn(btn, i);
            g.Children.Add(btn);
        }
        return g;
    }

    private Button CreateKey(Spec s)
    {
        var info = new KeyInfo
        {
            Label = s.Label,
            ShiftLabel = s.Shift,
            Vk = s.Vk,
            Extended = s.Ext,
            IsLetter = s.Shift is not null && s.Label.Length == 1 && char.IsLetter(s.Label[0]),
            IsModifier = Array.IndexOf(ModifierVks, s.Vk) >= 0,
            IsToggleLock = s.Vk is VK.Capital or VK.NumLock or VK.Scroll,
            BaseBrush = s.Dark ? DarkKeyBrush : KeyBrush,
        };

        object content = s.Label;
        if (s.Label.Length > 1 && s.Shift is null)
        {
            content = new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                Margin = new Thickness(3, 1, 3, 1),
                Child = new TextBlock { Text = s.Label },
            };
        }

        var btn = new Button
        {
            Style = (Style)FindResource("KeyStyle"),
            Content = content,
            Tag = info,
            Background = info.BaseBrush,
            FontSize = s.Label.Length > 1 ? 11 : 16,
        };
        btn.PreviewMouseLeftButtonDown += Key_Down;
        btn.PreviewMouseLeftButtonUp += Key_Up;
        btn.LostMouseCapture += Key_LostCapture;

        info.Button = btn;
        _keys.Add(info);
        return btn;
    }

    // ================= Logika keyboard =================

    private void Key_Down(object sender, MouseButtonEventArgs e)
    {
        var info = (KeyInfo)((Button)sender).Tag;

        if (info.IsModifier) { ToggleModifier(info); return; }
        if (info.IsToggleLock) { InputSender.Tap(info.Vk, info.Extended); return; }

        if (_heldKey is not null) ReleaseHeldKey();

        _heldKey = info;
        _repeating = false;
        InputSender.KeyDown(info.Vk, info.Extended);
        _repeatTimer.Interval = TimeSpan.FromMilliseconds(450);
        _repeatTimer.Start();
    }

    private void Key_Up(object sender, MouseButtonEventArgs e)
    {
        var info = (KeyInfo)((Button)sender).Tag;
        if (ReferenceEquals(_heldKey, info)) ReleaseHeldKey();
    }

    private void Key_LostCapture(object sender, MouseEventArgs e)
    {
        var info = (KeyInfo)((Button)sender).Tag;
        if (ReferenceEquals(_heldKey, info)) ReleaseHeldKey();
    }

    private void ReleaseHeldKey()
    {
        var k = _heldKey;
        if (k is null) return;
        _heldKey = null;
        _repeatTimer.Stop();
        InputSender.KeyUp(k.Vk, k.Extended);
        ReleaseOneShotModifiers();
    }

    private void RepeatTimer_Tick(object? sender, EventArgs e)
    {
        if (_heldKey is null) { _repeatTimer.Stop(); return; }
        if (!_repeating)
        {
            _repeating = true;
            _repeatTimer.Interval = TimeSpan.FromMilliseconds(40);
        }
        InputSender.KeyDown(_heldKey.Vk, _heldKey.Extended);
    }

    /// <summary>Shift/Ctrl/Alt: Mati → Sekali pakai → Terkunci → Mati. Win: Mati → Aktif → Mati.</summary>
    private void ToggleModifier(KeyInfo k)
    {
        ushort vk = k.Vk;
        bool isWin = vk is VK.LWin or VK.RWin;

        switch (_mods[vk])
        {
            case ModState.Off:
                InputSender.KeyDown(vk, k.Extended);
                _mods[vk] = ModState.Once;
                break;
            case ModState.Once when !isWin:
                _mods[vk] = ModState.Locked;
                break;
            default:
                InputSender.KeyUp(vk, k.Extended);
                _mods[vk] = ModState.Off;
                break;
        }
        RefreshVisuals();
    }

    private void ReleaseOneShotModifiers()
    {
        foreach (var vk in ModifierVks)
        {
            if (_mods[vk] != ModState.Once) continue;
            InputSender.KeyUp(vk);
            _mods[vk] = ModState.Off;
        }
        RefreshVisuals();
    }

    private void ReleaseEverything()
    {
        if (_padDragging)
        {
            _padDragging = false;
            InputSender.MouseButton(PointerButton.Left, false);
        }
        if (_heldKey is not null)
        {
            InputSender.KeyUp(_heldKey.Vk, _heldKey.Extended);
            _heldKey = null;
        }
        foreach (var vk in ModifierVks)
        {
            if (_mods[vk] == ModState.Off) continue;
            InputSender.KeyUp(vk);
            _mods[vk] = ModState.Off;
        }
        for (int i = 0; i < _ptrHeld.Length; i++)
        {
            if (!_ptrHeld[i]) continue;
            InputSender.MouseButton((PointerButton)i, false);
            _ptrHeld[i] = false;
        }
    }

    private void RefreshVisuals()
    {
        bool shift = _mods[VK.LShift] != ModState.Off || _mods[VK.RShift] != ModState.Off;
        bool caps = (NativeMethods.GetKeyState(VK.Capital) & 1) != 0;

        foreach (var k in _keys)
        {
            if (k.IsModifier)
            {
                k.Button.Background = _mods[k.Vk] switch
                {
                    ModState.Once => OnceBrush,
                    ModState.Locked => LockedBrush,
                    _ => k.BaseBrush,
                };
            }
            else if (k.IsToggleLock)
            {
                bool on = (NativeMethods.GetKeyState(k.Vk) & 1) != 0;
                k.Button.Background = on ? LockedBrush : k.BaseBrush;
            }

            if (k.ShiftLabel is not null)
            {
                bool upper = k.IsLetter ? (shift ^ caps) : shift;
                string text = upper ? k.ShiftLabel : k.Label;
                if (!string.Equals(k.Button.Content as string, text, StringComparison.Ordinal))
                    k.Button.Content = text;
            }
        }
    }

    // ================= Touchpad =================

    private void Pad_TouchDown(object? sender, TouchEventArgs e)
    {
        TouchPad.CaptureTouch(e.TouchDevice);
        var p = e.GetTouchPoint(TouchPad).Position;

        if (_touches.Count == 0)
        {
            _maxTouches = 0;
            _remX = _remY = _scrollX = _scrollY = 0;
            _startPos = p;
            _moved = false;
            _tapMoved = false;
            _touchStartTick = Environment.TickCount64;
            _cursor?.Begin();

            // Ketukan kedua menyusul ketukan pertama: tekan tombol kiri sekarang.
            // Diangkat cepat = satu klik (pilih); ditahan & digeser = blok / seret.
            if (_lastTapTick != 0 &&
                _touchStartTick - _lastTapTick <= DoubleTapGapMs &&
                (p - _lastTapPos).Length <= DoubleTapRadius)
            {
                _lastTapTick = 0;
                _cursor?.Restore();
                InputSender.MouseButton(PointerButton.Left, true);
                _padDragging = true;
            }

        }

        _touches[e.TouchDevice.Id] = p;
        _maxTouches = Math.Max(_maxTouches, _touches.Count);
        e.Handled = true;
    }

    private void Pad_TouchMove(object? sender, TouchEventArgs e)
    {
        int id = e.TouchDevice.Id;
        if (!_touches.TryGetValue(id, out var prev)) return;

        var cur = e.GetTouchPoint(TouchPad).Position;
        double dx = cur.X - prev.X;
        double dy = cur.Y - prev.Y;
        _touches[id] = cur;
        _cursor?.MarkUse();
        ReleaseStrayButtons();
        if ((cur - _startPos).Length > TapSlop) _tapMoved = true;

        // Abaikan getaran kecil di awal sentuhan agar ketukan tidak menggeser kursor.
        if (!_moved)
        {
            if (_maxTouches < 2 && (cur - _startPos).Length < MoveSlop)
            {
                e.Handled = true;
                return;
            }
            _moved = true;
        }

        if (_maxTouches >= 2)
        {
            // Gestur multi-jari: scroll (rata-rata gerakan jari).
            if (_touches.Count >= 2) ScrollBy(dx / _touches.Count, dy / _touches.Count);
        }
        else
        {
            MoveCursor(dx, dy);
        }
        e.Handled = true;
    }

    private void Pad_TouchUp(object? sender, TouchEventArgs e)
    {
        EndTouch(e.TouchDevice.Id);
        TouchPad.ReleaseTouchCapture(e.TouchDevice);
        e.Handled = true;
    }

    private void Pad_LostTouchCapture(object? sender, TouchEventArgs e) => EndTouch(e.TouchDevice.Id);

    // Gerak, scroll 2 jari, dan ketuk dua kali (pilih); klik biasa lewat tombol di bawah touchpad.
    private void EndTouch(int id)
    {
        if (!_touches.Remove(id)) return;
        if (_touches.Count > 0) return;

        long now = Environment.TickCount64;
        if (_padDragging)
        {
            // Akhir klik / blok: lepas tombol kiri.
            _padDragging = false;
            InputSender.MouseButton(PointerButton.Left, false);
            _lastTapTick = 0;
        }
        else if (_maxTouches == 1 && !_tapMoved && now - _touchStartTick <= TapMaxMs)
        {
            _lastTapTick = now;       // ketukan pertama: tunggu ketukan kedua
            _lastTapPos = _startPos;
        }
        else
        {
            _lastTapTick = 0;         // geser atau scroll membatalkan hitungan ketuk
        }

        _maxTouches = 0;
        AfterTouch(() => { });
    }

    // Pengaman: kalau ada klik yang "bocor" padahal tombol klik tidak ditekan,
    // lepaskan dulu supaya kursor tidak memblok atau menyeret.
    private void ReleaseStrayButtons()
    {
        if (!_ptrHeld[(int)PointerButton.Left] && !_padDragging && NativeMethods.GetAsyncKeyState(0x01) < 0)
            InputSender.MouseButton(PointerButton.Left, false);
    }

    private void MoveCursor(double dx, double dy)
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        double gain = SensSlider.Value * dpi * (0.7 + Math.Min(dist, 25) / 25.0 * 1.1); // pelan = presisi, cepat = jauh

        double mx = dx * gain + _remX;
        double my = dy * gain + _remY;
        int ix = (int)Math.Truncate(mx);
        int iy = (int)Math.Truncate(my);
        _remX = mx - ix;
        _remY = my - iy;

        if (ix != 0 || iy != 0) _cursor?.Move(ix, iy);
    }

    private void ScrollBy(double dx, double dy)
    {
        const double k = 8; // unit wheel per DIP
        double dirY = _naturalScroll ? 1 : -1;
        double dirX = _naturalScroll ? -1 : 1;

        _scrollY += dy * dirY * k;
        _scrollX += dx * dirX * k;
        _cursor?.Restore(); // scroll mengenai jendela di bawah kursor

        int wy = (int)_scrollY;
        if (wy != 0) { InputSender.Wheel(wy); _scrollY -= wy; }

        int wx = (int)_scrollX;
        if (wx != 0) { InputSender.HWheel(wx); _scrollX -= wx; }
    }

    // ================= Tombol klik fisik di layar =================

    private static PointerButton PtrFrom(object sender) =>
        (string)((Button)sender).Tag == "R" ? PointerButton.Right : PointerButton.Left;

    private void PtrBtn_TouchDown(object? sender, TouchEventArgs e)
    {
        ((Button)sender!).CaptureTouch(e.TouchDevice);
        PressPtr(PtrFrom(sender!));
        e.Handled = true;
    }

    private void PtrBtn_TouchUp(object? sender, TouchEventArgs e)
    {
        ReleasePtr(PtrFrom(sender!));
        ((Button)sender!).ReleaseTouchCapture(e.TouchDevice);
        e.Handled = true;
    }

    private void PtrBtn_TouchLost(object? sender, TouchEventArgs e) => ReleasePtr(PtrFrom(sender!));

    private void PtrBtn_Down(object sender, MouseButtonEventArgs e)
    {
        if (e.StylusDevice is null) PressPtr(PtrFrom(sender)); // mouse fisik
    }

    private void PressPtr(PointerButton b)
    {
        if (_ptrHeld[(int)b]) return;
        _ptrHeld[(int)b] = true;
        _cursor?.Begin();
        _cursor?.Restore();
        InputSender.MouseButton(b, true);
    }

    private void PtrBtn_Up(object sender, MouseButtonEventArgs e) => ReleasePtr(PtrFrom(sender));

    private void PtrBtn_Lost(object sender, MouseEventArgs e) => ReleasePtr(PtrFrom(sender));

    private void ReleasePtr(PointerButton b)
    {
        if (!_ptrHeld[(int)b]) return;
        _ptrHeld[(int)b] = false;
        AfterTouch(() =>
        {
            InputSender.MouseButton(b, false);
            ReleaseOneShotModifiers();
        });
    }

    // ================= Toolbar =================

    private void NumpadBtn_Click(object sender, RoutedEventArgs e)
    {
        _numpadVisible = !_numpadVisible;
        _numGapCol.Width = new GridLength(_numpadVisible ? 0.35 : 0, GridUnitType.Star);
        _numCol.Width = new GridLength(_numpadVisible ? 4 : 0, GridUnitType.Star);
        _numpadGrid.Visibility = _numpadVisible ? Visibility.Visible : Visibility.Collapsed;
        KbCol.Width = new GridLength(_numpadVisible ? 3.3 : 2.6, GridUnitType.Star);
        NumpadBtn.Content = _numpadVisible ? "Numpad: Nyala" : "Numpad: Mati";
    }

    private void FitBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_fitter is null) return;
        _fitter.Mode = _fitter.Mode switch
        {
            FitMode.Maximize => FitMode.Fit,
            FitMode.Fit => FitMode.Off,
            _ => FitMode.Maximize,
        };
        FitBtn.Content = _fitter.Mode switch
        {
            FitMode.Maximize => "Jendela: Maksimal",
            FitMode.Fit => "Jendela: Kecilkan",
            _ => "Jendela: Mati",
        };
    }

    private void ScrollBtn_Click(object sender, RoutedEventArgs e)
    {
        _naturalScroll = !_naturalScroll;
        ScrollBtn.Content = _naturalScroll ? "Scroll: Alami" : "Scroll: Klasik";
    }

    private void HeightUp_Click(object sender, RoutedEventArgs e)
    {
        _heightFraction = Math.Min(0.9, _heightFraction + 0.05);
        PositionAtBottom();
    }

    private void HeightDown_Click(object sender, RoutedEventArgs e)
    {
        _heightFraction = Math.Max(0.2, _heightFraction - 0.05);
        PositionAtBottom();
    }

    // ---- Volume & kecerahan ----

    private void VolUp_Click(object sender, RoutedEventArgs e) => InputSender.Tap(VK.VolumeUp);

    private void VolDown_Click(object sender, RoutedEventArgs e) => InputSender.Tap(VK.VolumeDown);

    private void VolMute_Click(object sender, RoutedEventArgs e) => InputSender.Tap(VK.VolumeMute);

    private void BrightUp_Click(object sender, RoutedEventArgs e) => Task.Run(() => Brightness.Change(+10));

    private void BrightDown_Click(object sender, RoutedEventArgs e) => Task.Run(() => Brightness.Change(-10));

    private void MinBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
