using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Windows.Devices.Geolocation;
using Windows.Networking.Connectivity;

namespace Glint;

/// <summary>
/// Today's weather and a 5-day forecast for Skyline and the dock's weather widget, from Open-Meteo (free, no account or key).
/// The place is the city typed in Settings, or failing that the PC's own location (Windows location services).
/// Only that place's rounded coordinates are sent. Updated every 30 minutes, and when the internet comes back.
/// </summary>
internal static class Weather
{
    public sealed record Day(DateTime Date, int Code, double High, double Low, int RainChance);

    public sealed record Report(
        string Place, double Temperature, double FeelsLike, int Code, bool IsDay, string Unit, List<Day> Days, DateTime Fetched);

    static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(30);
    static System.Threading.Timer? _timer;
    static int _fetching;
    static (string Query, double Lat, double Lon, string Name)? _place;

    public static Report? Latest { get; private set; }
    /// <summary>Why there's no weather (no location, offline…), or null.</summary>
    public static string? Problem { get; private set; }

    /// <summary>Raised on a background thread when new weather arrives or a problem appears.</summary>
    public static event Action? Changed;

    /// <summary>Starts fetching, once per app; bars call it when they show the weather.</summary>
    public static void Start()
    {
        if (_timer != null) return;
        _timer = new System.Threading.Timer(_ => _ = RefreshAsync(), null, TimeSpan.FromSeconds(3), RefreshEvery);
        NetworkInformation.NetworkStatusChanged += _ =>
        {
            if (Latest == null || DateTime.UtcNow - Latest.Fetched > RefreshEvery) _ = RefreshAsync();
        };
    }

    /// <summary>Fetches now (after the city changes in Settings, say). Never throws.</summary>
    public static async Task RefreshAsync()
    {
        bool wanted = Settings.Data.BarShowWeather || (Settings.Data.DockEnabled && Settings.Data.DockWidgetWeather);
        if (!wanted || Interlocked.Exchange(ref _fetching, 1) == 1) return;
        try
        {
            var place = await FindPlace();
            if (place == null)
            {
                Problem = Settings.Data.WeatherCity.Trim().Length > 0
                    ? $"Couldn't find “{Settings.Data.WeatherCity.Trim()}”. Check the city in Settings."
                    : "Type your city in Settings → Skyline, or turn on Windows location for desktop apps.";
                Changed?.Invoke();
                return;
            }
            string unit = Fahrenheit() ? "fahrenheit" : "celsius";
            string url = "https://api.open-meteo.com/v1/forecast?" + string.Create(CultureInfo.InvariantCulture,
                $"latitude={place.Value.Lat:0.00}&longitude={place.Value.Lon:0.00}") +
                "&current=temperature_2m,apparent_temperature,weather_code,is_day" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
                "&timezone=auto&forecast_days=5&temperature_unit=" + unit;
            using var http = Client();
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
            var current = doc.RootElement.GetProperty("current");
            var daily = doc.RootElement.GetProperty("daily");
            var days = new List<Day>();
            var dates = daily.GetProperty("time");
            for (int i = 0; i < dates.GetArrayLength(); i++)
                days.Add(new Day(
                    DateTime.ParseExact(dates[i].GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    daily.GetProperty("weather_code")[i].GetInt32(),
                    daily.GetProperty("temperature_2m_max")[i].GetDouble(),
                    daily.GetProperty("temperature_2m_min")[i].GetDouble(),
                    daily.GetProperty("precipitation_probability_max")[i] is { ValueKind: JsonValueKind.Number } p ? p.GetInt32() : 0));
            Latest = new Report(place.Value.Name,
                current.GetProperty("temperature_2m").GetDouble(),
                current.GetProperty("apparent_temperature").GetDouble(),
                current.GetProperty("weather_code").GetInt32(),
                current.GetProperty("is_day").GetInt32() == 1,
                Fahrenheit() ? "°F" : "°C", days, DateTime.UtcNow);
            Problem = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Problem = "Couldn't reach the weather service. Glint will try again when you're online.";
        }
        catch
        {
            Problem = "The weather service's answer couldn't be read.";
        }
        finally
        {
            Interlocked.Exchange(ref _fetching, 0);
            Changed?.Invoke();
        }
    }

    /// <summary>The city from Settings (looked up once), else Windows' idea of where this PC is.</summary>
    static async Task<(string Query, double Lat, double Lon, string Name)?> FindPlace()
    {
        string city = Settings.Data.WeatherCity.Trim();
        if (_place is { } known && known.Query == city) return known;
        if (city.Length > 0)
        {
            using var http = Client();
            using var doc = JsonDocument.Parse(await http.GetStringAsync(
                "https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&format=json&name=" + Uri.EscapeDataString(city)));
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;
            var r = results[0];
            string name = r.GetProperty("name").GetString() ?? city;
            if (r.TryGetProperty("country", out var country)) name += ", " + country.GetString();
            return _place = (city, r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble(), name);
        }
        try
        {
            if (await Geolocator.RequestAccessAsync() != GeolocationAccessStatus.Allowed) return null;
            var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
            var position = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10));
            var point = position.Coordinate.Point.Position;
            // Rounded to about a kilometre: plenty for weather, and all that's sent.
            return _place = ("", Math.Round(point.Latitude, 2), Math.Round(point.Longitude, 2), "Your location");
        }
        catch { return null; }
    }

    static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Glint/" + Updater.Short(Updater.Current));
        return http;
    }

    /// <summary>
    /// °F for the US and the few other places that use it, going by Windows' "Country or region" setting (not
    /// the display language: plenty of people outside the US use US English), unless chosen in Settings.
    /// </summary>
    public static bool Fahrenheit() => Settings.Data.WeatherUnit switch
    {
        "F" => true,
        "C" => false,
        _ => HomeRegion() is "US" or "LR" or "MM" or "BS" or "BZ" or "KY" or "PW" or "FM" or "MH",
    };

    static string HomeRegion()
    {
        try { return Windows.System.UserProfile.GlobalizationPreferences.HomeGeographicRegion.ToUpperInvariant(); }
        catch { return RegionInfo.CurrentRegion.TwoLetterISORegionName; }
    }

    /// <summary>WMO weather code → words and an emoji, the same codes Open-Meteo reports.</summary>
    public static (string Text, string Emoji) Describe(int code, bool day = true) => code switch
    {
        0 => ("Clear", day ? "☀️" : "🌙"),
        1 => ("Mostly clear", day ? "🌤️" : "🌙"),
        2 => ("Partly cloudy", day ? "⛅" : "☁️"),
        3 => ("Cloudy", "☁️"),
        45 or 48 => ("Fog", "🌫️"),
        >= 51 and <= 57 => ("Drizzle", "🌦️"),
        >= 61 and <= 67 => ("Rain", "🌧️"),
        >= 71 and <= 77 => ("Snow", "🌨️"),
        >= 80 and <= 82 => ("Showers", "🌦️"),
        85 or 86 => ("Snow showers", "🌨️"),
        >= 95 => ("Thunderstorm", "⛈️"),
        _ => ("Unknown", "🌡️"),
    };

    public static string Degrees(double t) => Math.Round(t).ToString("0", CultureInfo.CurrentCulture) + "°";
}
