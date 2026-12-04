using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Glint;

/// <summary>
/// A macOS-style dock on the bottom, left or right of the main screen: a Start button, the pinned apps, running
/// apps that aren't pinned, and the Recycle Bin. Icons grow under the mouse, running apps get a dot, and a click
/// opens, switches to or minimises the app. Like Skyline it registers as a Windows "app bar", so maximised
/// windows stop at it (unless it hides automatically).
///
/// Kept light: window changes arrive as Windows events (DockModel) rather than by polling, frames are only drawn
/// while something moves (magnifying, sliding in or out, bouncing), and the only timer is a check every five
/// seconds that the blur is still right under the dock.
/// </summary>
public partial class Dock : Window
{
    // Gap: from the screen edge to the panel. Pad: around the icons inside the panel. Space: between icons.
    const double Gap = 7, Pad = 9, Space = 14, DotSize = 4, DotGap = 3, SepLen = 1, BounceTime = 1.0;
    const int MaxDots = 3;
    const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    const int WM_DISPLAYCHANGE = 0x007E, WM_DPICHANGED = 0x02E0;
    const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
    const string RecycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    enum Kind { Start, App, Separator, Trash, Widget, Stack }

    sealed class Tile
    {
        public Kind Kind;
        public DockEntry? Entry;
        public FrameworkElement View = null!;
        public readonly List<Ellipse> Dots = new(); // one per open window, up to three
        public string Name = "", Key = "";
        public double Rest, Pos, Size; // along the edge: centre at rest, current start and size
    }

    readonly DockModel _model = new();
    readonly List<Tile> _tiles = new();
    readonly Dictionary<string, ResultItem> _icons = new();
    readonly Dictionary<string, double> _bounces = new(); // tile key -> when its bounce started
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    readonly DispatcherTimer _hideDelay = new() { Interval = TimeSpan.FromMilliseconds(450) };
    readonly DispatcherTimer _glassKeeper = new() { Interval = TimeSpan.FromSeconds(5) };

    IntPtr _hwnd;
    GlassBackdrop? _glass;
    bool _registered, _fullscreenHidden, _animating, _menuOpen, _mouseInside, _closed;
    int _callbackMessage, _taskbarCreated;
    double _scale = 1;
    readonly string _edge;
    readonly double _iconSetting;
    double _icon, _cross, _length, _panelThickness, _panelStart, _panelLength;
    int _winX, _winY;
    string _sig = "";

    double? _mouseU;             // the mouse along the edge, in window coordinates
    double _amount, _amountTarget; // how much the icons are magnified, 0..1
    double _hide, _hideTarget;     // auto-hide: 0 shown, 1 tucked away
    double _lastFrame;
    bool _covered;                 // "Smart" mode: the window in front sits where the dock is
    double _restStart, _restLength; // the panel at rest, along the edge
    readonly List<IntPtr> _hooks = new();
    WinEventProc? _hookProc;

    readonly string _mode;
    bool CanHide => _mode is "Smart" or "Hide";

    Tile? _pressed;
    Point _pressPoint;
    bool _dragging, _dragOut;

    Brush _dotBrush = Brushes.White, _lineBrush = Brushes.Gray;
    Brush _menuBack = Brushes.Black, _menuText = Brushes.White, _menuHover = Brushes.Gray, _menuLine = Brushes.Gray;

    bool Vertical => _edge != "Bottom";

    /// <summary>How big the icon under the mouse grows: 1 (off) to 2 (twice the size).</summary>
    static double Magnify => 1 + Math.Clamp(Settings.Data.DockMagnification, 0, 100) / 100.0;

    public Dock()
    {
        InitializeComponent();
        _edge = Settings.Data.DockPosition is "Left" or "Right" ? Settings.Data.DockPosition : "Bottom";
        _iconSetting = Math.Clamp(Settings.Data.DockSize, 32, 64);
        _mode = Settings.Data.DockMode is "Show" or "Reserve" or "Hide" ? Settings.Data.DockMode : "Smart";

        _model.Changed += () => Rebuild(false);
        _hideDelay.Tick += (_, _) =>
        {
            _hideDelay.Stop();
            if (WantHidden()) SetHide(true);
        };
        _glassKeeper.Tick += (_, _) => PlaceGlass();

        SourceInitialized += (_, _) => OnSourceInitialized();
        Closed += (_, _) => Cleanup();
        MouseMove += OnMouseMove;
        MouseLeave += OnMouseLeave;
        MouseLeftButtonUp += OnLeftUp;
        DragOver += OnDragOver;
        Drop += OnDrop;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    void OnSourceInitialized()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        // Never take focus from the app you're working in (so a click can tell which app is in front), and stay out of Alt+Tab.
        Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE,
            Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        HwndSource.FromHwnd(_hwnd)!.AddHook(WndProc);

        _callbackMessage = AppBar.RegisterWindowMessage("Glint.Dock.AppBar");
        _taskbarCreated = AppBar.RegisterWindowMessage("TaskbarCreated");
        Register();
        StartAttention();
        if (Settings.Data.DockHideTaskbar) Taskbar.Hide();

        _hide = _hideTarget = _mode == "Hide" ? 1 : 0;
        _scale = DpiScale();
        ApplyTheme(); // also builds the icons and places the dock
        _glassKeeper.Start();
        if (_mode == "Smart") WatchForeground();
        StartWidgets();
    }

    void Cleanup()
    {
        _closed = true;
        CompositionTarget.Rendering -= OnFrame;
        _hideDelay.Stop();
        _glassKeeper.Stop();
        foreach (var h in _hooks) UnhookWinEvent(h);
        _hooks.Clear();
        if (_moveHook != IntPtr.Zero) UnhookWinEvent(_moveHook);
        _model.Dispose();
        StopWidgets();
        StopAttention();
        _glass?.Hide();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        Unregister();
        Taskbar.Restore();
    }

    // ---------- the app bar: where the dock sits ----------

    void Register()
    {
        var data = NewData();
        data.uCallbackMessage = _callbackMessage;
        _registered = AppBar.SHAppBarMessage(AppBar.ABM_NEW, ref data) != IntPtr.Zero;
    }

    void Unregister()
    {
        if (!_registered) return;
        // Gives the reserved strip back so windows can use the whole screen again.
        var data = NewData();
        AppBar.SHAppBarMessage(AppBar.ABM_REMOVE, ref data);
        _registered = false;
    }

    AppBar.APPBARDATA NewData() => new() { cbSize = Marshal.SizeOf<AppBar.APPBARDATA>(), hWnd = _hwnd };

    double DpiScale()
    {
        var b = Forms.Screen.PrimaryScreen!.Bounds;
        IntPtr monitor = Native.MonitorFromPoint(new Native.POINT { X = b.Left + 1, Y = b.Top + 1 }, 2);
        return Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1.0;
    }

    /// <summary>Sizes the window to its icons, claims the strip along the edge (unless hiding automatically) and moves there.</summary>
    void PlaceWindow()
    {
        if (_hwnd == IntPtr.Zero || _closed) return;
        var screen = Forms.Screen.PrimaryScreen!;
        var b = screen.Bounds;
        _scale = DpiScale();

        // Shrink the icons if there are too many to fit along the edge.
        double edgeLength = (Vertical ? b.Height : b.Width) / _scale;
        // Widgets are a few icons long; everything scales with the icon size.
        int seps = _tiles.Count(t => t.Kind == Kind.Separator);
        double icons = _tiles.Sum(t => t.Kind switch { Kind.Separator => 0, Kind.Widget => WidgetFactor(t), _ => 1 });
        double fixedPart = 2 * Pad + seps * SepLen + Space * Math.Max(0, _tiles.Count - 1);
        _icon = _iconSetting;
        if (icons > 0 && fixedPart + icons * _icon > edgeLength - 60)
            _icon = Math.Max(20, (edgeLength - 60 - fixedPart) / icons);
        _panelThickness = _icon + 2 * Pad;
        Panel.CornerRadius = new CornerRadius(Math.Round(_panelThickness * 0.3));

        double magnify = Magnify;
        double reach = _icon * 2.6;
        double growth = (magnify - 1) * _icon * (reach / (_icon + Space) + 1.5);
        double length = Math.Min(fixedPart + icons * _icon + growth + 140, edgeLength);
        double cross = Gap + Pad + _icon * magnify + (Vertical ? 240 : 44);
        int lenPx = (int)Math.Ceiling(length * _scale), crossPx = (int)Math.Ceiling(cross * _scale);

        int outer;
        if (_mode == "Reserve" && _registered)
        {
            int reserve = (int)Math.Round((Gap + _panelThickness + 4) * _scale);
            var data = NewData();
            data.uEdge = _edge switch { "Left" => AppBar.ABE_LEFT, "Right" => AppBar.ABE_RIGHT, _ => AppBar.ABE_BOTTOM };
            data.rc = _edge switch
            {
                "Left" => new Native.RECT { Left = b.Left, Top = b.Top, Right = b.Left + reserve, Bottom = b.Bottom },
                "Right" => new Native.RECT { Left = b.Right - reserve, Top = b.Top, Right = b.Right, Bottom = b.Bottom },
                _ => new Native.RECT { Left = b.Left, Top = b.Bottom - reserve, Right = b.Right, Bottom = b.Bottom },
            };
            // Ask the shell where the strip may go (the taskbar may already be on that edge), then claim it.
            AppBar.SHAppBarMessage(AppBar.ABM_QUERYPOS, ref data);
            switch (_edge)
            {
                case "Left": data.rc.Right = data.rc.Left + reserve; break;
                case "Right": data.rc.Left = data.rc.Right - reserve; break;
                default: data.rc.Top = data.rc.Bottom - reserve; break;
            }
            AppBar.SHAppBarMessage(AppBar.ABM_SETPOS, ref data);
            outer = _edge switch { "Left" => data.rc.Left, "Right" => data.rc.Right, _ => data.rc.Bottom };
        }
        else
        {
            // Not claiming space: sit at the edge of what windows may use (above a visible taskbar, say).
            var area = screen.WorkingArea;
            outer = _edge switch { "Left" => area.Left, "Right" => area.Right, _ => area.Bottom };
        }

        var work = screen.WorkingArea;
        switch (_edge)
        {
            case "Left":
                _winX = outer;
                _winY = (work.Top + work.Bottom) / 2 - lenPx / 2;
                break;
            case "Right":
                _winX = outer - crossPx;
                _winY = (work.Top + work.Bottom) / 2 - lenPx / 2;
                break;
            default:
                _winX = (b.Left + b.Right) / 2 - lenPx / 2;
                _winY = outer - crossPx;
                break;
        }
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _winX, _winY,
            Vertical ? crossPx : lenPx, Vertical ? lenPx : crossPx, Native.SWP_NOACTIVATE);
        _length = lenPx / _scale;
        _cross = crossPx / _scale;

        // Where each icon sits at rest: magnification is measured from these, so icons don't run from the mouse.
        double rest = 2 * Pad + _tiles.Sum(BaseAlong) + Space * Math.Max(0, _tiles.Count - 1);
        _restStart = (_length - rest) / 2;
        _restLength = rest;
        double u = _restStart + Pad;
        foreach (var t in _tiles)
        {
            double size = BaseAlong(t);
            t.Rest = u + size / 2;
            u += size + Space;
        }
        if (_weatherTile != null) FillWidget(_weatherTile); // their text is sized to the icons
        if (_mediaTile != null) FillWidget(_mediaTile);
        Relayout();
        CheckCovered();
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _callbackMessage && _callbackMessage != 0)
        {
            switch (wParam.ToInt32())
            {
                case AppBar.ABN_POSCHANGED:
                    Dispatcher.BeginInvoke(PlaceWindow);
                    break;
                case AppBar.ABN_FULLSCREENAPP:
                    // Step aside for full-screen games and videos, and come back when they leave.
                    SetFullscreenHidden(lParam != IntPtr.Zero);
                    break;
            }
        }
        else if (OnShellHook(msg, wParam, lParam))
        {
            // an app asking for attention, or a window opened: see DockAttention
        }
        else if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            // Explorer restarted: it forgot every app bar, and brought its own taskbar back.
            Dispatcher.BeginInvoke(() =>
            {
                Unregister();
                Register();
                Taskbar.Reapply();
                PlaceWindow();
            });
        }
        else if (msg is WM_DISPLAYCHANGE or WM_DPICHANGED)
        {
            Dispatcher.BeginInvoke(PlaceWindow, DispatcherPriority.Background);
        }
        return IntPtr.Zero;
    }

    void SetFullscreenHidden(bool hide)
    {
        if (hide == _fullscreenHidden) return;
        _fullscreenHidden = hide;
        if (hide)
        {
            _glass?.Hide();
            Hide();
        }
        else
        {
            Show();
            PlaceWindow();
        }
    }

    // ---------- theme ----------

    /// <summary>Re-reads the light / dark theme. Called on open and whenever it changes.</summary>
    public void ApplyTheme()
    {
        bool dark = TopBar.IsDark();
        // Standard live blur behind the dock; solid when Windows transparency effects are off.
        if (TopBar.TransparencyEnabled()) _glass ??= GlassBackdrop.TryCreate();
        else
        {
            _glass?.Hide();
            _glass = null;
        }
        bool live = _glass != null;

        Color tint = dark ? Color.FromRgb(0x1E, 0x1E, 0x23) : Color.FromRgb(0xF4, 0xF4, 0xF7);
        byte alpha = live ? (dark ? (byte)0x6E : (byte)0x8C) : (byte)0xF2;
        Panel.Background = Frozen(Color.FromArgb(alpha, tint.R, tint.G, tint.B));
        Panel.BorderBrush = Frozen(dark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x24, 0x00, 0x00, 0x00));
        _dotBrush = Frozen(dark ? Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xB3, 0x00, 0x00, 0x00));
        _lineBrush = Frozen(dark ? Color.FromArgb(0x47, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x38, 0x00, 0x00, 0x00));
        Label.Background = Frozen(dark ? Color.FromArgb(0xEB, 0x2A, 0x2A, 0x30) : Color.FromArgb(0xF5, 0xF7, 0xF7, 0xF9));
        Label.BorderBrush = Panel.BorderBrush;
        Label.BorderThickness = new Thickness(1);
        LabelText.Foreground = Frozen(dark ? Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF) : Color.FromRgb(0x1A, 0x1A, 0x1E));
        _menuBack = Frozen(dark ? Color.FromArgb(0xF7, 0x26, 0x26, 0x2B) : Color.FromArgb(0xFA, 0xF7, 0xF7, 0xF9));
        _menuText = Frozen(dark ? Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF) : Color.FromRgb(0x1A, 0x1A, 0x1E));
        _menuHover = Frozen(dark ? Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
        _menuLine = Frozen(dark ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00));
        Rebuild(true);
    }

    static SolidColorBrush Frozen(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    void OnUserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category is Microsoft.Win32.UserPreferenceCategory.General or Microsoft.Win32.UserPreferenceCategory.Color)
            Dispatcher.BeginInvoke(ApplyTheme);
    }

    // ---------- icons ----------

    /// <summary>Re-creates the icons when the set of apps (or which of them run) changes.</summary>
    void Rebuild(bool force)
    {
        if (_hwnd == IntPtr.Zero || _closed) return;
        var entries = _model.Entries;
        // The icons and how many windows each has: rebuilt only when an app opens or closes a window.
        string sig = WidgetSig + "#" + string.Join("|", entries.Select(e => e.Key + ":" + e.Windows.Count));
        if (!force && sig == _sig)
        {
            // Same icons; only the windows behind them changed.
            var apps = _tiles.Where(t => t.Kind == Kind.App).ToList();
            for (int i = 0; i < apps.Count && i < entries.Count; i++) apps[i].Entry = entries[i];
            return;
        }
        _sig = sig;

        _tiles.Clear();
        Items.Children.Clear();
        Add(Kind.Start, null, "Start", "start");
        AddWidgets();
        // Kept apps; then, after a divider, running apps that aren't kept (like on a Mac); then, after another,
        // kept folders and files, the Downloads stack and the Recycle Bin.
        foreach (var e in entries.Where(e => e.Pin is { IsItem: false })) Add(Kind.App, e, e.Name, e.Key);
        var running = entries.Where(e => e.Pin == null).ToList();
        if (running.Count > 0) Add(Kind.Separator, null, "", "sep1");
        foreach (var e in running) Add(Kind.App, e, e.Name, e.Key);
        Add(Kind.Separator, null, "", "sep2");
        foreach (var e in entries.Where(e => e.Pin is { IsItem: true })) Add(Kind.App, e, e.Name, e.Key);
        if (Settings.Data.DockDownloads) Add(Kind.Stack, null, "Downloads", DownloadsKey);
        Add(Kind.Trash, null, "Recycle Bin", "trash");
        UpdateAttentionDots();
        PlaceWindow();
    }

    Tile Add(Kind kind, DockEntry? entry, string name, string key)
    {
        var tile = new Tile { Kind = kind, Entry = entry, Name = name, Key = key };
        if (kind == Kind.Separator)
        {
            tile.View = new Rectangle { Fill = _lineBrush, IsHitTestVisible = false };
        }
        else
        {
            var host = new Grid { Background = Brushes.Transparent };
            if (kind == Kind.Start) host.Children.Add(StartIcon());
            else if (kind == Kind.Stack) host.Children.Add(IconImage(DownloadsFolder(), name));
            else if (kind == Kind.Widget) { /* filled by FillWidget once the dock knows its size */ }
            else host.Children.Add(IconImage(kind == Kind.Trash ? RecycleBin : entry!.IconKey, name));
            host.MouseLeftButtonDown += (_, e) =>
            {
                _pressed = tile;
                _pressPoint = e.GetPosition(Root);
                e.Handled = true;
            };
            host.MouseRightButtonUp += (_, e) =>
            {
                ShowMenu(tile);
                e.Handled = true;
            };
            host.MouseUp += (_, e) =>
            {
                // Middle click: a new window, like the taskbar.
                if (e.ChangedButton != MouseButton.Middle || tile.Entry == null) return;
                DockModel.Launch(tile.Entry);
                Bounce(tile.Key);
                e.Handled = true;
            };
            tile.View = host;
            for (int i = 0; i < Math.Min(entry?.Windows.Count ?? 0, MaxDots); i++)
            {
                var dot = new Ellipse { Fill = _dotBrush, IsHitTestVisible = false };
                tile.Dots.Add(dot);
                Items.Children.Add(dot);
            }
            if (entry?.Windows.Count > MaxDots)
                tile.Name = $"{name} ({entry.Windows.Count} windows)"; // the label says how many when the dots can't
        }
        Items.Children.Add(tile.View);
        _tiles.Add(tile);
        return tile;
    }

    /// <summary>A tile's length along the dock at rest.</summary>
    double BaseAlong(Tile t) => t.Kind switch
    {
        Kind.Separator => SepLen,
        Kind.Widget => _icon * WidgetFactor(t),
        _ => _icon,
    };

    /// <summary>The app's icon, loaded in the background; the app's first letter if Windows has no icon for it.</summary>
    FrameworkElement IconImage(string? key, string name)
    {
        // Always ask for the icon itself ("icon only"). Without that, Windows answers for Store apps (Claude,
        // Spotify…) with a small 88 px tile picture whatever size is asked for, which looks blurry in the dock;
        // with it, they come at full size like any program's icon.
        const bool isFile = true;
        var grid = new Grid();
        var fallback = new Border
        {
            CornerRadius = new CornerRadius(_iconSetting * 0.22),
            Background = Frozen(Color.FromRgb(0x6B, 0x72, 0x80)),
            Child = new Viewbox
            {
                Margin = new Thickness(_iconSetting * 0.22),
                Child = new TextBlock
                {
                    Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?",
                    Foreground = Brushes.White, FontWeight = FontWeights.SemiBold,
                },
            },
        };
        grid.Children.Add(fallback);
        if (key == null) return grid;

        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        string cacheKey = key + (isFile ? "|file" : "");
        if (!_icons.TryGetValue(cacheKey, out var item))
        {
            // Big enough to stay sharp when magnified on this screen.
            int px = (int)Math.Ceiling(_iconSetting * Magnify * _scale);
            // Trimmed to the same size, whether the app draws its icon edge to edge or with a margin of its own.
            item = new ResultItem { IconKey = key, IconIsFile = isFile, IconSize = px <= 64 ? 64 : px <= 128 ? 128 : 256, TrimToContent = true };
            _icons[cacheKey] = item;
            IconLoader.Load(item);
        }
        image.SetBinding(Image.SourceProperty, new Binding(nameof(ResultItem.Icon)) { Source = item });
        // The letter shows only while there's no icon (for a moment while it loads, or for good if Windows has none).
        fallback.SetBinding(VisibilityProperty, new Binding(nameof(ResultItem.Icon)) { Source = item, Converter = MissingIcon });
        grid.Children.Add(image);
        return grid;
    }

    static readonly IValueConverter MissingIcon = new NullToVisible();

    sealed class NullToVisible : IValueConverter
    {
        public object Convert(object? value, Type t, object? p, System.Globalization.CultureInfo c) =>
            value == null ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object? value, Type t, object? p, System.Globalization.CultureInfo c) => Binding.DoNothing;
    }

    /// <summary>The Start button: four rounded squares on a blue tile.</summary>
    static FrameworkElement StartIcon()
    {
        var tile = new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(11),
            Background = new LinearGradientBrush(Color.FromRgb(0x5C, 0xB4, 0xFF), Color.FromRgb(0x1D, 0x67, 0xEE), 90),
        };
        var squares = new Grid { Width = 21, Height = 21 };
        foreach (var (h, v) in new[] { (HorizontalAlignment.Left, VerticalAlignment.Top), (HorizontalAlignment.Right, VerticalAlignment.Top),
                                       (HorizontalAlignment.Left, VerticalAlignment.Bottom), (HorizontalAlignment.Right, VerticalAlignment.Bottom) })
        {
            squares.Children.Add(new Border
            {
                Width = 9.5, Height = 9.5, CornerRadius = new CornerRadius(2.2), HorizontalAlignment = h, VerticalAlignment = v,
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)),
            });
        }
        tile.Child = squares;
        // The same even margin the other icons get when they're trimmed (IconLoader.TrimmedFill: 86%).
        return new Viewbox { Child = new Grid { Width = 56, Height = 56, Children = { tile } } };
    }

    // ---------- layout and motion ----------

    /// <summary>Maps a spot along the edge (u) and out from it (v) to window coordinates.</summary>
    Rect Map(double u, double v, double alongSize, double outSize) => _edge switch
    {
        "Left" => new Rect(v, u, outSize, alongSize),
        "Right" => new Rect(_cross - v - outSize, u, outSize, alongSize),
        _ => new Rect(u, _cross - v - outSize, alongSize, outSize),
    };

    static void Put(FrameworkElement e, Rect r)
    {
        Canvas.SetLeft(e, r.X);
        Canvas.SetTop(e, r.Y);
        e.Width = Math.Max(0, r.Width);
        e.Height = Math.Max(0, r.Height);
    }

    double Falloff(double rest)
    {
        if (_mouseU is not double m) return 0;
        double reach = _icon * 2.6, d = Math.Abs(m - rest);
        return d >= reach ? 0 : (Math.Cos(Math.PI * d / reach) + 1) / 2;
    }

    void Relayout()
    {
        if (_tiles.Count == 0) return;
        double magnify = _dragging ? 1 : Magnify;
        double now = _clock.Elapsed.TotalSeconds;
        double tuck = _hide * (Gap + _panelThickness + 2); // how far auto-hide has slid the dock off the screen

        double total = 2 * Pad + Space * (_tiles.Count - 1);
        foreach (var t in _tiles)
        {
            // Icons grow under the mouse; widgets and dividers keep their size.
            t.Size = t.Kind is Kind.Separator or Kind.Widget ? BaseAlong(t) : _icon * (1 + (magnify - 1) * _amount * Falloff(t.Rest));
            total += t.Size;
        }
        _panelStart = (_length - total) / 2;
        _panelLength = total;
        Put(Panel, Map(_panelStart, Gap - tuck, total, _panelThickness));

        double u = _panelStart + Pad;
        Tile? hover = null;
        foreach (var t in _tiles)
        {
            t.Pos = u;
            double v = Gap + Pad - tuck;
            if (t.Kind == Kind.Separator)
            {
                Put(t.View, Map(u, v + _icon * 0.12, SepLen, _icon * 0.76));
            }
            else if (t.Kind == Kind.Widget)
            {
                Put(t.View, Map(u, v, t.Size, _icon));
                if (_mouseInside && _mouseU is double m && m >= u - Space / 2 && m < u + t.Size + Space / 2) hover = t;
            }
            else
            {
                Put(t.View, Map(u, v + BounceHeight(t, now), t.Size, t.Size));
                // The dots sit side by side under the icon, centred.
                double dotsStart = u + t.Size / 2 - (t.Dots.Count * DotSize + (t.Dots.Count - 1) * DotGap) / 2;
                for (int i = 0; i < t.Dots.Count; i++)
                    Put(t.Dots[i], Map(dotsStart + i * (DotSize + DotGap), Gap + (Pad - DotSize) / 2 - tuck, DotSize, DotSize));
                if (_mouseInside && _mouseU is double m && m >= u - Space / 2 && m < u + t.Size + Space / 2) hover = t;
            }
            u += t.Size + Space;
        }

        if (CanHide)
        {
            HotEdge.Visibility = Visibility.Visible;
            Put(HotEdge, Map(_panelStart, 0, total, _hide > 0.5 ? 2 : Gap + 1));
        }
        else HotEdge.Visibility = Visibility.Collapsed;

        ShowLabel(hover, tuck);
        PlaceGlass();
    }

    void ShowLabel(Tile? t, double tuck)
    {
        if (t == null || _dragging || _menuOpen || _hide > 0.5)
        {
            Label.Visibility = Visibility.Collapsed;
            return;
        }
        LabelText.Text = t.Name;
        Label.Visibility = Visibility.Visible;
        Label.Width = Label.Height = double.NaN;
        Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = Label.DesiredSize;
        double along = Vertical ? size.Height : size.Width, outward = Vertical ? size.Width : size.Height;
        double height = t.Kind == Kind.Widget ? _icon : t.Size; // how far the tile reaches out from the edge
        Put(Label, Map(t.Pos + t.Size / 2 - along / 2, Gap + Pad + height + 8 - tuck, along, outward));
    }

    void PlaceGlass()
    {
        if (_glass == null || _hwnd == IntPtr.Zero || _fullscreenHidden || _closed) return;
        if (_hide >= 0.999)
        {
            _glass.Hide();
            return;
        }
        double tuck = _hide * (Gap + _panelThickness + 2);
        var r = Map(_panelStart, Gap - tuck, _panelLength, _panelThickness);
        _glass.Place(_hwnd, _winX + (int)Math.Round(r.X * _scale), _winY + (int)Math.Round(r.Y * _scale),
            (int)Math.Round(r.Width * _scale), (int)Math.Round(r.Height * _scale),
            (float)(Panel.CornerRadius.TopLeft * _scale));
    }

    double BounceHeight(Tile t, double now)
    {
        if (!_bounces.TryGetValue(t.Key, out double start)) return 0;
        double age = now - start;
        if (age >= BounceTime) return 0;
        // Two hops, the second lower, like an app starting on a Mac.
        return _icon * 0.4 * Math.Abs(Math.Sin(age / BounceTime * Math.PI * 2)) * (1 - age / BounceTime * 0.5);
    }

    void Bounce(string key)
    {
        _bounces[key] = _clock.Elapsed.TotalSeconds;
        Animate();
    }

    void SetHide(bool hide)
    {
        double target = hide && CanHide ? 1 : 0;
        if (target == _hideTarget) return;
        _hideTarget = target;
        Animate();
    }

    /// <summary>Whether the dock should be tucked away right now (never while it's being used).</summary>
    bool WantHidden() =>
        (_mode == "Hide" || (_mode == "Smart" && _covered)) && !_mouseInside && !_menuOpen && !_dragging && !Peeking;

    /// <summary>Shows the dock at once when it's wanted, and hides it after a short pause when it isn't.</summary>
    void UpdateHide()
    {
        if (WantHidden())
        {
            if (_hideTarget == 0 && !_hideDelay.IsEnabled) _hideDelay.Start();
        }
        else
        {
            _hideDelay.Stop();
            SetHide(false);
        }
    }

    // ---------- "Smart": step aside for the window in front ----------

    /// <summary>
    /// Follows the window in front: when it changes, moves, is resized, maximised or minimised, Windows tells the
    /// dock, which checks whether that window now covers the dock's spot. Nothing is polled.
    /// </summary>
    void WatchForeground()
    {
        _hookProc = (_, ev, hwnd, idObject, idChild, _, _) =>
        {
            if (idObject != 0 || idChild != 0) return; // parts of windows (and the mouse pointer) move all the time
            if (ev == EVENT_OBJECT_LOCATIONCHANGE && hwnd != GetForegroundWindow()) return;
            if (ev == EVENT_SYSTEM_FOREGROUND) FollowMoves(hwnd);
            CheckCovered();
        };
        _hooks.Add(SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _hookProc, 0, 0, 0));
        _hooks.Add(SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, _hookProc, 0, 0, 0));
        FollowMoves(GetForegroundWindow());
        CheckCovered();
    }

    IntPtr _moveHook;
    int _movePid;

    /// <summary>Listens for moves and resizes in the front app only, so other apps' movement never wakes Glint.</summary>
    void FollowMoves(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out int pid);
        if (pid == _movePid || _hookProc == null) return;
        if (_moveHook != IntPtr.Zero) UnhookWinEvent(_moveHook);
        _movePid = pid;
        _moveHook = pid == 0 || pid == Environment.ProcessId ? IntPtr.Zero
            : SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _hookProc, (uint)pid, 0, 0);
    }

    void CheckCovered()
    {
        if (_mode != "Smart" || _hwnd == IntPtr.Zero || _closed) return;
        bool covered = false;
        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && IsWindowVisible(fg) && !IsIconic(fg))
        {
            GetWindowThreadProcessId(fg, out int pid);
            var cls = new System.Text.StringBuilder(64);
            GetClassName(fg, cls, cls.Capacity);
            // The desktop, the taskbar and Glint's own windows never push the dock away.
            bool shell = cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
            if (!shell && pid != Environment.ProcessId && DwmGetWindowAttribute(fg, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out Native.RECT w, Marshal.SizeOf<Native.RECT>()) == 0)
            {
                // The dock's spot at rest, with its gap to the screen edge, in screen pixels.
                var r = Map(_restStart, 0, _restLength, Gap + _panelThickness);
                int left = _winX + (int)(r.X * _scale), top = _winY + (int)(r.Y * _scale);
                int right = left + (int)(r.Width * _scale), bottom = top + (int)(r.Height * _scale);
                covered = w.Left < right && w.Right > left && w.Top < bottom && w.Bottom > top;
            }
        }
        if (covered == _covered) return;
        _covered = covered;
        UpdateHide();
    }

    /// <summary>Draws frames until everything has settled, then stops (no frames while the dock is still).</summary>
    void Animate()
    {
        if (_animating || _closed) return;
        _animating = true;
        _lastFrame = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastFrame, 0, 0.05);
        _lastFrame = now;
        _amount = Approach(_amount, _amountTarget, dt, 0.06);
        _hide = Approach(_hide, _hideTarget, dt, 0.08);
        foreach (var key in _bounces.Where(b => now - b.Value >= BounceTime).Select(b => b.Key).ToList()) _bounces.Remove(key);
        Relayout();
        if (_amount == _amountTarget && _hide == _hideTarget && _bounces.Count == 0)
        {
            CompositionTarget.Rendering -= OnFrame;
            _animating = false;
        }
    }

    static double Approach(double value, double target, double dt, double tau)
    {
        value += (target - value) * (1 - Math.Exp(-dt / tau));
        return Math.Abs(target - value) < 0.004 ? target : value;
    }

    // ---------- mouse ----------

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(Root);
        _mouseU = Vertical ? p.Y : p.X;
        _mouseInside = true;
        if (_pressed != null && e.LeftButton == MouseButtonState.Pressed)
        {
            Drag(p);
            return;
        }
        UpdateHide();
        if (_amountTarget != 1)
        {
            _amountTarget = 1;
            Animate();
        }
        if (!_animating) Relayout();
    }

    void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_dragging) return;
        _mouseInside = false;
        _amountTarget = 0;
        Animate();
        UpdateHide();
    }

    void OnLeftUp(object sender, MouseButtonEventArgs e)
    {
        var tile = _pressed;
        _pressed = null;
        if (_dragging)
        {
            _dragging = false;
            Mouse.Capture(null);
            if (_dragOut && tile?.Entry?.Pin is { } pin) DockPins.Remove(pin); // dragged off the dock: removed
            else if (tile != null) tile.View.Opacity = 1;
            _dragOut = false;
            if (!IsMouseOver) OnMouseLeave(this, e);
            return;
        }
        if (tile != null) Click(tile);
    }

    /// <summary>Dragging a kept app moves it along the dock; dropping it well away from the dock removes it.</summary>
    void Drag(Point p)
    {
        if (!_dragging)
        {
            if ((p - _pressPoint).Length < 6) return;
            if (_pressed!.Entry?.Pin == null)
            {
                _pressed = null; // only kept apps can be moved
                return;
            }
            _dragging = true;
            Mouse.Capture(Root);
            _amountTarget = 0;
            Animate();
        }
        var pin = _pressed!.Entry!.Pin!;
        double outward = _edge switch { "Left" => p.X, "Right" => _cross - p.X, _ => _cross - p.Y };
        _dragOut = outward > Gap + _panelThickness + 70;

        double u = Vertical ? p.Y : p.X;
        // Apps move among the kept apps, folders and files among those.
        bool item = pin.IsItem;
        var kept = _tiles.Where(t => t.Entry?.Pin != null && t.Entry.Pin.IsItem == item).ToList();
        int index = kept.Count(t => t != _pressed && t.Rest < u);
        if (index != kept.IndexOf(_pressed))
        {
            DockPins.Move(pin, index); // rebuilds the icons straight away
            _pressed = _tiles.FirstOrDefault(t => t.Entry?.Pin == pin) ?? _pressed;
        }
        _pressed.View.Opacity = _dragOut ? 0.35 : 1;
    }

    void Click(Tile t)
    {
        switch (t.Kind)
        {
            case Kind.Start:
                PressKey(0x5B); // the Windows key opens Start, as the taskbar's button does
                break;
            case Kind.Trash:
                DockModel.Start("shell:RecycleBinFolder");
                break;
            case Kind.Widget:
                WidgetClick(t);
                break;
            case Kind.Stack:
                ShowDownloads(t);
                break;
            case Kind.App when t.Entry?.Pin is { IsItem: true }:
                DockModel.Launch(t.Entry); // a folder or file: just open it
                break;
            case Kind.App when t.Entry != null:
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                {
                    DockModel.Launch(t.Entry); // Shift+click: a new window
                    Bounce(t.Key);
                }
                else if (DockModel.Activate(t.Entry))
                {
                    Bounce(t.Key);
                }
                break;
        }
    }

    static void PressKey(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
    }

    // ---------- right-click menus ----------

    ContextMenu NewMenu()
    {
        var menu = new ContextMenu { Style = (Style)FindResource("DockMenu") };
        menu.Resources["MenuBack"] = _menuBack;
        menu.Resources["MenuText"] = _menuText;
        menu.Resources["MenuHover"] = _menuHover;
        menu.Resources["MenuLine"] = _menuLine;
        return menu;
    }

    void Item(ContextMenu menu, string text, Action action, bool bold = false, bool enabled = true)
    {
        var item = new MenuItem
        {
            Style = (Style)FindResource("DockMenuItem"),
            Header = new TextBlock
            {
                Text = text, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            },
            IsEnabled = enabled,
        };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    void Line(ContextMenu menu) => menu.Items.Add(new Separator { Style = (Style)FindResource("DockMenuSeparator") });

    void ShowMenu(Tile t)
    {
        var menu = NewMenu();
        var app = (App)Application.Current;
        switch (t.Kind)
        {
            case Kind.Start:
                if (Settings.Data.LauncherEnabled) Item(menu, "Glint Search", app.ToggleLauncher);
                Item(menu, "Dock settings…", () => app.OpenSettings("Dock"));
                break;
            case Kind.Trash:
                Item(menu, "Open", () => DockModel.Start("shell:RecycleBinFolder"));
                // Windows asks to confirm before emptying it.
                Item(menu, "Empty Recycle Bin…", () => SHEmptyRecycleBin(_hwnd, null, 0));
                break;
            case Kind.App when t.Entry?.Pin is { IsItem: true } item:
                Item(menu, "Open", () => DockModel.Launch(t.Entry));
                Item(menu, "Show in File Explorer", () => DockModel.Reveal(item.Launch));
                Item(menu, "Remove from Dock", () => DockPins.Remove(item));
                break;
            case Kind.Stack:
                Item(menu, "Open Downloads", () => DockModel.Start(DownloadsFolder()));
                Item(menu, "Dock settings…", () => app.OpenSettings("Dock"));
                break;
            case Kind.App when t.Entry != null:
                var e = t.Entry;
                if (e.Running)
                {
                    Item(menu, e.Name, () => { }, bold: true, enabled: false);
                    foreach (var hwnd in e.Windows.Take(12))
                    {
                        string title = DockModel.Title(hwnd);
                        Item(menu, title.Length > 0 ? title : e.Name, () => OpenWindows.Activate(hwnd));
                    }
                    Line(menu);
                }
                Item(menu, e.Running ? "New window" : "Open", () =>
                {
                    DockModel.Launch(e);
                    Bounce(t.Key);
                });
                if (e.Pin != null) Item(menu, "Remove from Dock", () => DockPins.Remove(e.Pin));
                else if (e.Exe != null || e.Aumid != null) Item(menu, "Keep in Dock", () => DockPins.Add(DockPins.FromEntry(e)));
                if (e.Exe != null && System.IO.File.Exists(e.Exe))
                    Item(menu, "Show in File Explorer", () => DockModel.Reveal(e.Exe));
                if (e.Running)
                {
                    Line(menu);
                    var windows = e.Windows.ToList();
                    Item(menu, windows.Count == 1 ? "Close window" : $"Close {windows.Count} windows",
                        () => windows.ForEach(DockModel.Close));
                }
                break;
            case Kind.Widget:
                WidgetMenu(menu, t);
                break;
            default:
                return;
        }
        Open(menu);
    }

    void OnPanelRightClick(object sender, MouseButtonEventArgs e)
    {
        var menu = NewMenu();
        Item(menu, "Dock settings…", () => ((App)Application.Current).OpenSettings("Dock"));
        Open(menu);
        e.Handled = true;
    }

    void Open(ContextMenu menu)
    {
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.PlacementTarget = this;
        _menuOpen = true;
        Label.Visibility = Visibility.Collapsed;
        menu.Closed += (_, _) => PopupClosed();
        menu.IsOpen = true;
    }

    /// <summary>A menu or the Downloads stack closed: shrink the icons and tuck the dock away again if it should.</summary>
    void PopupClosed()
    {
        _menuOpen = false;
        if (!IsMouseOver)
        {
            _mouseInside = false;
            _amountTarget = 0;
            Animate();
            UpdateHide();
        }
    }

    // ---------- dropping programs and shortcuts onto the dock ----------

    /// <summary>Programs, shortcuts, folders or files being dragged onto the dock.</summary>
    static List<string> DroppedApps(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(f => System.IO.File.Exists(f) || System.IO.Directory.Exists(f)).ToList()
            : new();

    void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedApps(e).Count > 0 ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        foreach (string file in DroppedApps(e))
            if (DockPins.FromFile(file) is { } pin) DockPins.Add(pin);
    }

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Native.RECT value, int size);

    [DllImport("user32.dll")]
    static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extraInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);
}
