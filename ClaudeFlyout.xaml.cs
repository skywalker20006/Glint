using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Glint;

/// <summary>
/// Drops down from the Claude mascot: every Claude Code session (needs you first), what each is doing and for
/// how long, and the bar's options. Clicking a session brings its window to the front.
/// </summary>
public partial class ClaudeFlyout : BarFlyout
{
    const int MaxSessions = 8;

    readonly Func<ClaudeStatus?> _status;
    readonly Action _onOptionsChanged;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    // The parts of each row that change every second.
    readonly List<(ClaudeSession Session, TextBlock Activity, TextBlock Timer)> _live = new();

    internal ClaudeFlyout(Func<ClaudeStatus?> status, Action onOptionsChanged)
    {
        InitializeComponent();
        _status = status;
        _onOptionsChanged = onOptionsChanged;
        _tick.Tick += (_, _) => UpdateLive();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _tick.Start();
            else _tick.Stop();
        };
    }

    protected override FrameworkElement Card => CardBorder;

    protected override void Refresh()
    {
        TimerSwitch.IsChecked = Settings.Data.ClaudeShowTimer;
        WordsSwitch.IsChecked = Settings.Data.ClaudeThinkingWords;
        Build();
    }

    /// <summary>Redraws the list if it's showing (a session started, finished or changed what it's doing).</summary>
    public void Rebuild()
    {
        if (IsOpen) Build();
    }

    void Build()
    {
        var now = DateTime.UtcNow;
        var sessions = _status()?.Sessions ?? Array.Empty<ClaudeSession>();
        SessionList.Children.Clear();
        _live.Clear();
        foreach (var s in sessions.Take(MaxSessions)) SessionList.Children.Add(Row(s, now));
        NoSessions.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        Root.Measure(new Size(Width, double.PositiveInfinity));
        Height = Math.Ceiling(Root.DesiredSize.Height);
    }

    void UpdateLive()
    {
        var now = DateTime.UtcNow;
        foreach (var (s, activity, timer) in _live)
        {
            activity.Text = ActivityText(s, now);
            var t = ClaudeStatus.Elapsed(s, now);
            timer.Text = t is { } e && Settings.Data.ClaudeShowTimer ? ClaudeStatus.FormatElapsed(e) : "";
        }
    }

    FrameworkElement Row(ClaudeSession s, DateTime now)
    {
        var state = ClaudeStatus.StateOf(s, now);
        var row = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 5, 6, 5), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "FlyHover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) =>
        {
            Close();
            BringToFront(s);
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Child = grid;

        var icon = StateIcon(s, state);
        grid.Children.Add(icon);

        // "project · branch", then what it's doing underneath.
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, "FlyText");
        name.Inlines.Add(new Run(s.Project.Length > 0 ? s.Project : "Claude session"));
        if (s.Branch.Length > 0)
        {
            var branch = new Run(" · " + s.Branch);
            branch.SetResourceReference(TextElement.ForegroundProperty, "FlySubtle");
            name.Inlines.Add(branch);
        }
        texts.Children.Add(name);
        var activity = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Text = ActivityText(s, now) };
        activity.SetResourceReference(TextBlock.ForegroundProperty, "FlySubtle");
        if (state == ClaudeStatus.State.Permission) activity.Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xA6, 0x5A));
        texts.Children.Add(activity);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        var timer = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        Typography.SetNumeralAlignment(timer, FontNumeralAlignment.Tabular);
        timer.SetResourceReference(TextBlock.ForegroundProperty, "FlySubtle");
        Grid.SetColumn(timer, 2);
        grid.Children.Add(timer);

        // Where it runs: a terminal, the Claude app or an editor.
        var tag = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1), VerticalAlignment = VerticalAlignment.Center };
        tag.SetResourceReference(Border.BackgroundProperty, "FlyHover");
        var tagText = new TextBlock { Text = s.Entry.ToUpperInvariant(), FontSize = 9.5, FontWeight = FontWeights.SemiBold };
        tagText.SetResourceReference(TextBlock.ForegroundProperty, "FlySubtle");
        tag.Child = tagText;
        Grid.SetColumn(tag, 3);
        grid.Children.Add(tag);

        row.ToolTip = s.Detail.Length > 0 ? s.Detail : null;
        _live.Add((s, activity, timer));
        var e = ClaudeStatus.Elapsed(s, now);
        timer.Text = e is { } t && Settings.Data.ClaudeShowTimer ? ClaudeStatus.FormatElapsed(t) : "";
        return row;
    }

    static string ActivityText(ClaudeSession s, DateTime now) => s.State switch
    {
        "idle" => "Idle",
        "ready" => s.Activity.Length > 0 ? s.Activity : "Done",
        _ => ClaudeStatus.Label(s, now) + (s.Detail.Length > 0 ? " · " + s.Detail : ""),
    };

    /// <summary>A spinner while working, an orange dot when it needs you, a tick when done, a quiet dot at rest.</summary>
    static FrameworkElement StateIcon(ClaudeSession s, ClaudeStatus.State state)
    {
        if (s.State is "busy" && state == ClaudeStatus.State.Busy)
        {
            var arc = new Path
            {
                Data = Geometry.Parse("M 6,1 A 5,5 0 1 1 1,6"), StrokeThickness = 1.7, Width = 12, Height = 12,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                RenderTransformOrigin = new Point(0.5, 0.5), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            arc.SetResourceReference(Shape.StrokeProperty, "FlyText");
            var spin = new RotateTransform();
            arc.RenderTransform = spin;
            spin.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
            return arc;
        }
        if (state == ClaudeStatus.State.Permission)
            return new Ellipse
            {
                Width = 10, Height = 10, Fill = new SolidColorBrush(Color.FromRgb(0xF2, 0xA6, 0x3A)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
        if (s.State == "ready")
        {
            var tick = new TextBlock
            {
                Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(140, 220, 160)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            return tick;
        }
        var dot = new Ellipse { Width = 6, Height = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, "FlySubtle");
        return dot;
    }

    void OnOptionClick(object sender, RoutedEventArgs e)
    {
        Settings.Data.ClaudeShowTimer = TimerSwitch.IsChecked == true;
        Settings.Data.ClaudeThinkingWords = WordsSwitch.IsChecked == true;
        Settings.Save();
        UpdateLive();
        _onOptionsChanged();
    }

    /// <summary>
    /// Brings the session's window forward: the Claude app, the editor, or the terminal it runs in (the one whose
    /// title mentions the project, if any does).
    /// </summary>
    static void BringToFront(ClaudeSession s)
    {
        string[] names = s.Entry switch
        {
            "app" => new[] { "Claude" },
            "ide" => new[] { "Code", "Cursor", "Windsurf", "idea64", "pycharm64", "webstorm64", "rider64", "clion64", "goland64" },
            _ => new[] { "WindowsTerminal", "pwsh", "powershell", "cmd", "wezterm-gui", "alacritty", "Hyper", "Tabby", "mintty" },
        };
        try
        {
            var windows = names.SelectMany(Process.GetProcessesByName)
                .Where(p => p.MainWindowHandle != IntPtr.Zero)
                .Select(p => (p.MainWindowHandle, Title: p.MainWindowTitle))
                .ToList();
            var best = windows.FirstOrDefault(w => s.Project.Length > 0 && w.Title.Contains(s.Project, StringComparison.OrdinalIgnoreCase));
            if (best.MainWindowHandle == IntPtr.Zero) best = windows.FirstOrDefault();
            if (best.MainWindowHandle != IntPtr.Zero) OpenWindows.Activate(best.MainWindowHandle);
        }
        catch { }
    }
}
