using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Glint;

/// <summary>Drops down from the weather next to Skyline's clock: now, then today and the next four days.</summary>
public partial class WeatherFlyout : BarFlyout
{
    public WeatherFlyout() => InitializeComponent();

    protected override FrameworkElement Card => CardBorder;

    protected override void Refresh() => Build();

    /// <summary>Redraws with new weather, if showing.</summary>
    public void Rebuild()
    {
        if (IsOpen) Build();
    }

    void Build()
    {
        var r = Weather.Latest;
        DaysPanel.Children.Clear();
        bool have = r != null;
        NowPanel.Visibility = DaysLine.Visibility = DaysPanel.Visibility = have ? Visibility.Visible : Visibility.Collapsed;
        ProblemText.Visibility = have ? Visibility.Collapsed : Visibility.Visible;

        if (r == null)
        {
            PlaceText.Text = "Weather";
            ProblemText.Text = Weather.Problem ?? "Getting the weather…";
            Footer.Text = "";
        }
        else
        {
            var (text, emoji) = Weather.Describe(r.Code, r.IsDay);
            PlaceText.Text = r.Place;
            Emoji(NowIcon, emoji);
            NowTemp.Text = Weather.Degrees(r.Temperature);
            NowText.Text = text;
            var today = r.Days.FirstOrDefault();
            NowDetail.Text = $"Feels like {Weather.Degrees(r.FeelsLike)}" +
                (today != null ? $"\nH {Weather.Degrees(today.High)}  ·  L {Weather.Degrees(today.Low)}" : "");
            for (int i = 0; i < r.Days.Count; i++) DaysPanel.Children.Add(DayRow(r.Days[i], i == 0));
            int minutes = (int)(DateTime.UtcNow - r.Fetched).TotalMinutes;
            Footer.Text = (minutes < 1 ? "Updated just now" : $"Updated {minutes} min ago") + "  ·  Open-Meteo";
        }

        Root.Measure(new Size(Width, double.PositiveInfinity));
        Height = Math.Ceiling(Root.DesiredSize.Height);
    }

    static FrameworkElement DayRow(Weather.Day day, bool isToday)
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        foreach (var w in new[] { new GridLength(56), new GridLength(26), new GridLength(1, GridUnitType.Star), GridLength.Auto })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });

        var name = Text(isToday ? "Today" : day.Date.ToString("ddd"), "FlyText");
        grid.Children.Add(name);

        var icon = new Image { Width = 18, Height = 18, HorizontalAlignment = HorizontalAlignment.Left };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        Emoji(icon, Weather.Describe(day.Code).Emoji);
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);

        if (day.RainChance >= 20)
        {
            var rain = new TextBlock { Text = day.RainChance + "% rain", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), Foreground = new SolidColorBrush(Color.FromRgb(0x8F, 0xC4, 0xFF)) };
            Grid.SetColumn(rain, 2);
            grid.Children.Add(rain);
        }

        var temps = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var low = new System.Windows.Documents.Run(Weather.Degrees(day.Low) + "  ");
        low.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "FlySubtle");
        var high = new System.Windows.Documents.Run(Weather.Degrees(day.High)) { FontWeight = FontWeights.SemiBold };
        high.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "FlyText");
        temps.Inlines.Add(low);
        temps.Inlines.Add(high);
        Grid.SetColumn(temps, 3);
        grid.Children.Add(temps);
        return grid;
    }

    static TextBlock Text(string text, string brush)
    {
        var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    /// <summary>Shows a colour emoji, drawn off the UI thread by the icon loader.</summary>
    static void Emoji(Image image, string emoji)
    {
        var item = new ResultItem { IconKey = "emoji:" + emoji };
        image.SetBinding(Image.SourceProperty, new Binding(nameof(ResultItem.Icon)) { Source = item });
        IconLoader.Load(item);
    }

    void OnPlaceClick(object sender, MouseButtonEventArgs e)
    {
        Close();
        ((App)Application.Current).OpenSettings();
    }
}
