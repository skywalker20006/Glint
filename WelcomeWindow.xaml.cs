using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Glint;

/// <summary>
/// The welcome tour: shown the first time Glint runs, and from Settings → General any time after.
/// Five short pages (Glint, Search, Skyline, the dock, done). The switches on them take effect straight away,
/// the same as in Settings; "Start Glint when I sign in" is applied when the tour finishes.
/// </summary>
public partial class WelcomeWindow : Window
{
    readonly FrameworkElement[] _pages;
    int _page;

    public WelcomeWindow()
    {
        InitializeComponent();
        _pages = new FrameworkElement[] { Page0, Page1, Page2, Page3, Page4 };
        SourceInitialized += (_, _) => DarkTitleBar();

        var s = Settings.Data;
        SearchText.Text = s.LauncherEnabled
            ? $"Press {App.HotkeyText()} anywhere to find apps, files and windows, do maths, convert units and currencies, or tell Windows what to do. Try typing things like these:"
            : "Glint Search is turned off. Turn it on in Settings → Search to find apps, files and windows, do maths, convert units and currencies, or tell Windows what to do, like these:";
        TrySearch.Visibility = s.LauncherEnabled ? Visibility.Visible : Visibility.Collapsed;
        SkylineBox.IsChecked = s.TopBarEnabled;
        DockBox.IsChecked = s.DockEnabled;
        TaskbarBox.IsChecked = s.DockHideTaskbar;
        TaskbarBox.IsEnabled = s.DockEnabled;
        StartupBox.IsChecked = Settings.LaunchAtStartup;

        for (int i = 0; i < _pages.Length; i++)
            Dots.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), Margin = new Thickness(4, 0, 4, 0) });
        Show(0);
    }

    void Show(int page)
    {
        _page = Math.Clamp(page, 0, _pages.Length - 1);
        for (int i = 0; i < _pages.Length; i++)
        {
            _pages[i].Visibility = i == _page ? Visibility.Visible : Visibility.Collapsed;
            var dot = (Border)Dots.Children[i];
            dot.Background = new SolidColorBrush(i == _page ? Colors.White : Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF));
            dot.Width = i == _page ? 18 : 7; // the current page's dot is a little pill
        }
        bool last = _page == _pages.Length - 1;
        BackButton.Visibility = _page == 0 ? Visibility.Hidden : Visibility.Visible;
        NextButton.Content = _page == 0 ? "Take the tour" : last ? "Start using Glint" : "Next";
        SkipLink.Visibility = last ? Visibility.Hidden : Visibility.Visible;
    }

    void OnNext(object sender, RoutedEventArgs e)
    {
        if (_page == _pages.Length - 1) Finish();
        else Show(_page + 1);
    }

    void OnBack(object sender, RoutedEventArgs e) => Show(_page - 1);

    void OnSkip(object sender, MouseButtonEventArgs e) => Close();

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Right) Show(_page + 1);
        else if (e.Key == Key.Left) Show(_page - 1);
        else return;
        e.Handled = true;
    }

    void Finish()
    {
        Settings.LaunchAtStartup = StartupBox.IsChecked == true;
        Close();
    }

    void OnTrySearch(object sender, RoutedEventArgs e) => ((App)Application.Current).ToggleLauncher();

    void OnSkylineClick(object sender, RoutedEventArgs e)
    {
        Settings.Data.TopBarEnabled = SkylineBox.IsChecked == true;
        Settings.Save();
        ((App)Application.Current).SetTopBar(Settings.Data.TopBarEnabled);
    }

    void OnDockClick(object sender, RoutedEventArgs e)
    {
        Settings.Data.DockEnabled = DockBox.IsChecked == true;
        Settings.Save();
        TaskbarBox.IsEnabled = Settings.Data.DockEnabled;
        ((App)Application.Current).SetDock(Settings.Data.DockEnabled);
    }

    void OnTaskbarClick(object sender, RoutedEventArgs e)
    {
        Settings.Data.DockHideTaskbar = TaskbarBox.IsChecked == true;
        Settings.Save();
        ((App)Application.Current).RestartDock();
    }

    /// <summary>A dark title bar to match the window, as Settings has.</summary>
    void DarkTitleBar()
    {
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        int dark = 1, mica = 2;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        DwmSetWindowAttribute(hwnd, 38, ref mica, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
