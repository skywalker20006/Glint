using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Glint;

/// <summary>
/// The dock's widgets, on its left before a divider: the weather, and what's playing (whatever Windows' media
/// controls show: Spotify, a YouTube video in the browser, a music app) with previous / play-pause / next.
/// Each is optional in Settings → Dock. The weather shows once it's known; now playing stays, saying "Nothing
/// playing" between songs.
/// Along a bottom dock they're wide cards; on a side dock they're compact squares.
/// Hardly anything here runs on its own: the weather updates every 30 minutes (shared with Skyline), the media
/// card changes when Windows reports a new track or play / pause, and its seek bar ticks once a second only
/// while something plays.
/// </summary>
public partial class Dock
{
    const string WeatherKey = "w:weather", MediaKey = "w:media";

    MediaWatcher? _media;
    MediaWatcher.Track? _track;
    Tile? _weatherTile, _mediaTile;
    string _widgetSig = "";
    ColumnDefinition? _played, _left;   // the seek bar's two halves: played and still to come
    FrameworkElement? _seekBar;
    bool _seeking;
    readonly System.Windows.Threading.DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    void StartWidgets()
    {
        if (Settings.Data.DockWidgetWeather)
        {
            Weather.Changed += OnWeatherChanged;
            Weather.Start();
        }
        if (Settings.Data.DockWidgetMedia)
        {
            _media = new MediaWatcher(anyPlayer: true);
            _media.Changed += OnMediaChanged;
            _media.TimelineChanged += OnTimelineChanged;
            _media.Start();
            _progressTimer.Tick += (_, _) => UpdateProgress();
        }
    }

    void StopWidgets()
    {
        Weather.Changed -= OnWeatherChanged;
        _progressTimer.Stop();
        if (_media == null) return;
        _media.Changed -= OnMediaChanged;
        _media.TimelineChanged -= OnTimelineChanged;
        _media.Stop();
        _media = null;
    }

    bool HasWeather => Settings.Data.DockWidgetWeather && Weather.Latest != null;
    // The now-playing card stays while it's turned on, showing "Nothing playing" between songs.
    bool HasMedia => _media != null;
    string WidgetSig => (HasWeather ? "W" : "") + (HasMedia ? "M" : "");

    void OnWeatherChanged() => Dispatcher.BeginInvoke(WidgetsChanged);

    void OnMediaChanged() => Dispatcher.BeginInvoke(() =>
    {
        _track = _media?.Current;
        WidgetsChanged();
    });

    void OnTimelineChanged() => Dispatcher.BeginInvoke(UpdateProgress);

    /// <summary>A widget appearing or going away re-lays the dock; new content only refills its card.</summary>
    void WidgetsChanged()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        if (WidgetSig != _widgetSig)
        {
            Rebuild(true);
            return;
        }
        if (_weatherTile != null) FillWidget(_weatherTile);
        if (_mediaTile != null) FillWidget(_mediaTile);
    }

    /// <summary>Adds the widget tiles (and their divider) at the left of the dock, after Start.</summary>
    void AddWidgets()
    {
        _widgetSig = WidgetSig;
        _weatherTile = HasWeather ? Add(Kind.Widget, null, "Weather", WeatherKey) : null;
        _mediaTile = HasMedia ? Add(Kind.Widget, null, "Now playing", MediaKey) : null;
        if (_weatherTile != null || _mediaTile != null) Add(Kind.Separator, null, "", "sep0");
    }

    /// <summary>How long a widget is along the dock, in icon sizes.</summary>
    double WidgetFactor(Tile t) => Vertical ? 1 : t.Key == WeatherKey ? 2.9 : 3.5;

    /// <summary>Fills a widget's card with the latest weather or track.</summary>
    void FillWidget(Tile t)
    {
        if (t.View is not Grid host) return;
        host.Children.Clear();
        if (t.Key == WeatherKey && Weather.Latest is { } report) host.Children.Add(WeatherCard(report, t));
        else if (t.Key == MediaKey)
        {
            _seekBar = null; // the old card's bar is gone; a new card makes its own
            _played = _left = null;
            host.Children.Add(_track is { } track ? MediaCard(track, t) : IdleMediaCard(t));
            UpdateProgress();
        }
    }

    // ---------- weather ----------

    FrameworkElement WeatherCard(Weather.Report r, Tile t)
    {
        var (text, emoji) = Weather.Describe(r.Code, r.IsDay);
        string city = r.Place.Split(',')[0].Trim();
        string high = r.Days.Count > 0 ? $" · H {Weather.Degrees(r.Days[0].High)} L {Weather.Degrees(r.Days[0].Low)}" : "";
        t.Name = $"{text} in {city}, feels like {Weather.Degrees(r.FeelsLike)}{high}";

        double s = _icon;
        var card = new Border
        {
            CornerRadius = new CornerRadius(s * 0.24),
            ClipToBounds = true,
            Background = r.IsDay
                ? new LinearGradientBrush(Color.FromRgb(0x5D, 0xB2, 0xF7), Color.FromRgb(0x2C, 0x6F, 0xD8), 90)
                : new LinearGradientBrush(Color.FromRgb(0x3A, 0x47, 0x80), Color.FromRgb(0x16, 0x1E, 0x40), 90),
        };
        var grid = new Grid();
        card.Child = grid;
        var icon = Emoji(emoji);

        if (Vertical)
        {
            // Compact: the weather emoji over the temperature.
            icon.Width = icon.Height = s * 0.5;
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, s * 0.08, 0, 0);
            grid.Children.Add(icon);
            grid.Children.Add(new TextBlock
            {
                Text = Weather.Degrees(r.Temperature), Foreground = Brushes.White, FontSize = s * 0.28, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, s * 0.06),
            });
            return card;
        }

        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(s * 0.26, 0, s * 0.08, 0) };
        words.Children.Add(Line(text, s * 0.25, FontWeights.SemiBold, 1));
        words.Children.Add(Line(city, s * 0.23, FontWeights.Normal, 0.88));
        grid.Children.Add(words);

        var right = new Grid { Margin = new Thickness(0, 0, s * 0.14, 0) };
        Grid.SetColumn(right, 1);
        right.Children.Add(new TextBlock
        {
            Text = Weather.Degrees(r.Temperature), Foreground = Brushes.White, FontSize = s * 0.6, FontWeight = FontWeights.Light,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, s * 0.2, s * 0.04),
        });
        // The emoji sits over the corner of the temperature, as on a Mac widget.
        icon.Width = icon.Height = s * 0.5;
        icon.HorizontalAlignment = HorizontalAlignment.Right;
        icon.VerticalAlignment = VerticalAlignment.Bottom;
        icon.Margin = new Thickness(0, 0, -s * 0.04, s * 0.02);
        right.Children.Add(icon);
        grid.Children.Add(right);
        return card;
    }

    static TextBlock Line(string text, double size, FontWeight weight, double opacity) => new()
    {
        Text = text, FontSize = size, FontWeight = weight, Foreground = Brushes.White, Opacity = opacity,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    static Image Emoji(string emoji)
    {
        var item = new ResultItem { IconKey = "emoji:" + emoji };
        var image = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        image.SetBinding(Image.SourceProperty, new Binding(nameof(ResultItem.Icon)) { Source = item });
        IconLoader.Load(item);
        return image;
    }

    // ---------- now playing ----------

    FrameworkElement MediaCard(MediaWatcher.Track track, Tile t)
    {
        var source = SourceEntry(track.Source);
        string from = source?.Name ?? "";
        t.Name = (track.Playing ? "" : "Paused: ") + track.Title + (track.Artist.Length > 0 ? " — " + track.Artist : "") +
                 (from.Length > 0 ? " (" + from + ")" : "");

        double s = _icon;
        var card = new Border { CornerRadius = new CornerRadius(s * 0.24), ClipToBounds = true };
        // The cover (or the video's thumbnail) fills the card, darkened so the words read on any picture.
        card.Background = track.Art != null
            ? new ImageBrush(track.Art) { Stretch = Stretch.UniformToFill }
            : new LinearGradientBrush(track.Accent, Color.FromRgb(0x1A, 0x1A, 0x22), 45);
        var grid = new Grid();
        card.Child = grid;
        // Rounded like the card: a square layer would show dark corners outside it (ClipToBounds clips square).
        grid.Children.Add(new Rectangle
        {
            Fill = new LinearGradientBrush(Color.FromArgb(0x80, 0, 0, 0), Color.FromArgb(0xC0, 0, 0, 0), 90), IsHitTestVisible = false,
            RadiusX = s * 0.24, RadiusY = s * 0.24,
        });

        if (Vertical)
        {
            // Compact: the cover with one play / pause button in the middle.
            var button = ControlButton(track.Playing ? "" : "", s * 0.34, () => _media?.TogglePlayPause());
            button.HorizontalAlignment = HorizontalAlignment.Center;
            button.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(button);
            return card;
        }

        var rows = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(s * 0.2, 0, s * 0.2, 0) };
        var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brushes.White, FontSize = s * 0.24,
                                    Margin = new Thickness(0, 0, s * 0.42, 0) };
        title.Inlines.Add(new System.Windows.Documents.Run(track.Title) { FontWeight = FontWeights.SemiBold });
        if (track.Artist.Length > 0) title.Inlines.Add(new System.Windows.Documents.Run("  " + track.Artist) { Foreground = new SolidColorBrush(Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)) });
        rows.Children.Add(title);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        controls.Children.Add(ControlButton("", s * 0.24, () => _media?.Previous(), 0.24));
        controls.Children.Add(ControlButton(track.Playing ? "" : "", s * 0.27, () => _media?.TogglePlayPause(), 0.24));
        controls.Children.Add(ControlButton("", s * 0.24, () => _media?.Next(), 0.24));
        rows.Children.Add(controls);
        rows.Children.Add(SeekBar(s));
        grid.Children.Add(rows);

        // The playing app's own icon in the corner (Spotify, Chrome, Edge…).
        if (SourceIcon(track.Source, source) is { } badge)
        {
            badge.Width = badge.Height = s * 0.32;
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.VerticalAlignment = VerticalAlignment.Top;
            badge.Margin = new Thickness(0, s * 0.1, s * 0.12, 0);
            grid.Children.Add(badge);
        }
        return card;
    }

    /// <summary>The now-playing card while nothing is playing: a music note and a quiet line of text.</summary>
    FrameworkElement IdleMediaCard(Tile t)
    {
        t.Name = "Nothing playing. Play music or a video and it shows here.";
        double s = _icon;
        var card = new Border
        {
            CornerRadius = new CornerRadius(s * 0.24),
            Background = new LinearGradientBrush(Color.FromRgb(0x3A, 0x3A, 0x48), Color.FromRgb(0x1E, 0x1E, 0x28), 90),
        };
        var note = new TextBlock
        {
            Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = s * 0.36,
            Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)), VerticalAlignment = VerticalAlignment.Center,
        };
        if (Vertical)
        {
            note.HorizontalAlignment = HorizontalAlignment.Center;
            card.Child = note;
            return card;
        }
        note.Margin = new Thickness(s * 0.3, 0, s * 0.22, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(note);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Line("Nothing playing", s * 0.25, FontWeights.SemiBold, 0.95));
        words.Children.Add(Line("Play music or a video", s * 0.22, FontWeights.Normal, 0.6));
        row.Children.Add(words);
        card.Child = row;
        return card;
    }

    /// <summary>A round glyph button on the media card. Its clicks never reach the dock (no drag, no app switch).</summary>
    static Border ControlButton(string glyph, double size, Action action, double padding = 0.32)
    {
        var button = new Border
        {
            Background = Brushes.Transparent, CornerRadius = new CornerRadius(size), Padding = new Thickness(size * padding), Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size, Foreground = Brushes.White,
            },
        };
        var hover = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        button.MouseEnter += (_, _) => button.Background = hover;
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.MouseLeftButtonDown += (_, e) => e.Handled = true;
        button.MouseLeftButtonUp += (_, e) =>
        {
            action();
            e.Handled = true;
        };
        return button;
    }

    // ---------- seek bar ----------

    /// <summary>
    /// A thin bar showing how far into the song or video it is. Click or drag along it to jump, when the player
    /// allows (Spotify and browsers usually do); otherwise it only shows the progress.
    /// </summary>
    FrameworkElement SeekBar(double s)
    {
        _played = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) };
        _left = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        var track = new Grid { Height = 3, VerticalAlignment = VerticalAlignment.Center };
        track.ColumnDefinitions.Add(_played);
        track.ColumnDefinitions.Add(_left);
        var rail = new Border { Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), CornerRadius = new CornerRadius(1.5) };
        Grid.SetColumnSpan(rail, 2);
        track.Children.Add(rail);
        track.Children.Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(1.5) });

        // A taller, invisible strip around the bar, so it's easy to hit.
        var hit = new Border { Background = Brushes.Transparent, Height = Math.Max(7, s * 0.17), Margin = new Thickness(s * 0.1, 0, s * 0.1, 0), Child = track };
        hit.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true; // never starts a dock drag or switches app
            if (_media?.Time is not { CanSeek: true }) return;
            _seeking = true;
            hit.CaptureMouse();
            ShowFraction(Fraction(hit, e));
        };
        hit.MouseMove += (_, e) =>
        {
            if (_seeking) ShowFraction(Fraction(hit, e));
        };
        hit.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!_seeking) return;
            _seeking = false;
            hit.ReleaseMouseCapture();
            if (_media?.Time is { } time) _media.Seek(TimeSpan.FromTicks((long)(time.Duration.Ticks * Fraction(hit, e))));
        };
        _seekBar = hit;
        return hit;
    }

    static double Fraction(FrameworkElement bar, MouseEventArgs e) =>
        bar.ActualWidth <= 0 ? 0 : Math.Clamp(e.GetPosition(bar).X / bar.ActualWidth, 0, 1);

    void ShowFraction(double f)
    {
        if (_played == null || _left == null) return;
        _played.Width = new GridLength(f, GridUnitType.Star);
        _left.Width = new GridLength(1 - f, GridUnitType.Star);
    }

    /// <summary>Moves the bar to where playback is, and keeps the once-a-second tick running only while it plays.</summary>
    void UpdateProgress()
    {
        var time = _media?.Time;
        bool shown = _mediaTile != null && _seekBar != null && time != null && !Vertical;
        if (_seekBar != null)
        {
            _seekBar.Visibility = time != null ? Visibility.Visible : Visibility.Collapsed;
            _seekBar.Cursor = time?.CanSeek == true ? Cursors.Hand : null;
            _seekBar.ToolTip = time == null ? null : $"{Clock(time.Now)} / {Clock(time.Duration)}";
        }
        if (shown && !_seeking && _hide < 1) ShowFraction(time!.Now.Ticks / (double)time.Duration.Ticks);

        bool tick = shown && time!.Playing;
        if (tick && !_progressTimer.IsEnabled) _progressTimer.Start();
        else if (!tick && _progressTimer.IsEnabled) _progressTimer.Stop();
    }

    static string Clock(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    /// <summary>The dock's entry for the app that's playing, matched by its app ID or program name.</summary>
    DockEntry? SourceEntry(string source)
    {
        if (source.Length == 0) return null;
        return _model.Entries.FirstOrDefault(e => e.Running &&
            ((e.Aumid != null && e.Aumid.Equals(source, StringComparison.OrdinalIgnoreCase)) ||
             (e.Exe != null && System.IO.Path.GetFileName(e.Exe).Equals(source, StringComparison.OrdinalIgnoreCase))));
    }

    static Image? SourceIcon(string source, DockEntry? entry)
    {
        string? key = entry?.IconKey;
        if (key == null && source.Length > 0 && AppIndex.Has(source)) key = @"shell:AppsFolder\" + source;
        if (key == null) return null;
        // The icon itself at full size, as for the dock's icons (see Dock.IconImage).
        var item = new ResultItem { IconKey = key, IconIsFile = true };
        var image = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        image.SetBinding(Image.SourceProperty, new Binding(nameof(ResultItem.Icon)) { Source = item });
        IconLoader.Load(item);
        return image;
    }

    // ---------- clicks and menus ----------

    /// <summary>A click on the media card (not its buttons) brings the playing app forward.</summary>
    void WidgetClick(Tile t)
    {
        if (t.Key == MediaKey && _track != null && SourceEntry(_track.Source) is { Recent.Count: > 0 } source)
            OpenWindows.Activate(source.Recent[0]);
    }

    void WidgetMenu(ContextMenu menu, Tile t)
    {
        var app = (App)Application.Current;
        if (t.Key == MediaKey && _track != null)
        {
            Item(menu, _track.Playing ? "Pause" : "Play", () => _media?.TogglePlayPause());
            Item(menu, "Next", () => _media?.Next());
            Item(menu, "Previous", () => _media?.Previous());
            if (SourceEntry(_track.Source) is { Recent.Count: > 0 } source)
            {
                Line(menu);
                Item(menu, "Show " + source.Name, () => OpenWindows.Activate(source.Recent[0]));
            }
        }
        else if (t.Key == WeatherKey)
        {
            Item(menu, "Refresh the weather", () => _ = Weather.RefreshAsync());
        }
        Line(menu);
        Item(menu, "Widget settings…", () => app.OpenSettings("Dock"));
    }
}
