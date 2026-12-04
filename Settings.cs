using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Glint;

public sealed class SettingsData
{
    /// <summary>System.Windows.Input.ModifierKeys flags, e.g. "Control, Alt".</summary>
    public string HotkeyModifiers { get; set; } = "Control, Alt";
    /// <summary>System.Windows.Input.Key name, e.g. "Space".</summary>
    public string HotkeyKey { get; set; } = "Space";
    /// <summary>
    /// The search launcher. Off leaves Skyline running on its own: the shortcut is released for other apps,
    /// and the tray icon and Skyline stop offering to open the search.
    /// </summary>
    public bool LauncherEnabled { get; set; } = true;
    /// <summary>ISO code used when a currency query has no target. Empty = from Windows region.</summary>
    public string HomeCurrency { get; set; } = "";
    /// <summary>Folders whose contents never appear in file search results (subfolders included).</summary>
    public List<string> ExcludedFolders { get; set; } = new();

    // ----- appearance -----
    /// <summary>"System" follows Windows; otherwise "Dark" or "Light".</summary>
    public string Theme { get; set; } = "System";
    /// <summary>Highlight colour as #RRGGBB, or empty for the neutral glass highlight.</summary>
    public string Accent { get; set; } = "";
    /// <summary>"Live" blurs what is behind the launcher in real time; "Snapshot" frosts a still image taken on open.</summary>
    public string GlassMode { get; set; } = "Live";
    // ----- Skyline (the menu bar docked to the top of the screen) -----
    public bool TopBarEnabled { get; set; } = true;
    /// <summary>A bar on every monitor; off puts it on the main monitor only.</summary>
    public bool BarAllMonitors { get; set; } = true;
    /// <summary>"Blur" (clear live blur), "Acrylic" (tinted live blur with grain), "Mica" (tinted wallpaper), or "Solid".</summary>
    public string BarMaterial { get; set; } = "Blur";
    /// <summary>Spotify's current song, album art and a live waveform on the left of Skyline.</summary>
    public bool BarShowMedia { get; set; } = true;
    public bool BarShowSpeed { get; set; } = true;
    /// <summary>
    /// The Claude mascot: animates while Claude works, pulses orange when Claude is ready. Off by default,
    /// because turning it on adds hooks to Claude Code's settings, which the user has to agree to first.
    /// </summary>
    public bool BarShowClaude { get; set; } = false;
    public bool BarShowVolume { get; set; } = true;
    /// <summary>A mic icon while an app is using the microphone (or it's muted); click to mute.</summary>
    public bool BarShowMic { get; set; } = true;
    /// <summary>The temperature next to the clock, with a forecast on click (Open-Meteo, no account).</summary>
    public bool BarShowWeather { get; set; } = true;
    /// <summary>Where the weather is for; empty means the PC's own location (Windows location services).</summary>
    public string WeatherCity { get; set; } = "";
    /// <summary>"C", "F", or "auto" (from the Windows region).</summary>
    public string WeatherUnit { get; set; } = "auto";
    /// <summary>The elapsed time next to what Claude is doing.</summary>
    public bool ClaudeShowTimer { get; set; } = true;
    /// <summary>Playful words ("Pondering", "Noodling") instead of a plain "Thinking".</summary>
    public bool ClaudeThinkingWords { get; set; } = true;
    public bool BarShowWifi { get; set; } = true;
    public bool BarShowBluetooth { get; set; } = true;
    public bool BarShowBattery { get; set; } = true;
    /// <summary>A bell that opens the Windows notification centre.</summary>
    public bool BarShowNotifications { get; set; } = true;
    /// <summary>Backdrop blur, 1 (light) to 8 (heavy). Snapshot mode only; live blur strength is fixed by Windows.</summary>
    public int BlurStrength { get; set; } = 4;
    /// <summary>How opaque the tint over the blurred backdrop is, in percent. Lower = more see-through.</summary>
    public int GlassOpacity { get; set; } = 55;
    /// <summary>Panel width in device-independent pixels.</summary>
    public int PanelWidth { get; set; } = 680;
    /// <summary>Distance of the panel from the top of the screen, as a percentage of its height.</summary>
    public int TopPercent { get; set; } = 20;

    // ----- Dock (beta) -----
    /// <summary>The macOS-style dock of pinned and running apps. Off by default.</summary>
    public bool DockEnabled { get; set; } = false;
    /// <summary>"Bottom", "Left" or "Right".</summary>
    public string DockPosition { get; set; } = "Bottom";
    /// <summary>Icon size in device-independent pixels, 32 to 64.</summary>
    public int DockSize { get; set; } = 42;
    /// <summary>The weather widget on the left of the dock.</summary>
    public bool DockWidgetWeather { get; set; } = true;
    /// <summary>The now-playing widget: whatever is playing (Spotify, a YouTube video, a music app), with controls.</summary>
    public bool DockWidgetMedia { get; set; } = true;
    /// <summary>A Downloads stack by the Recycle Bin: click it for your latest downloads.</summary>
    public bool DockDownloads { get; set; } = true;
    /// <summary>How much icons grow under the mouse, in percent: 0 (off) to 100 (twice the size).</summary>
    public int DockMagnification { get; set; } = 60;
    /// <summary>
    /// How the dock shares the screen with windows:
    /// "Smart" stays visible but slides away while a window covers its spot (a maximised one, say);
    /// "Show" always stays on top of windows; "Reserve" keeps a strip free that windows stop at, like the taskbar;
    /// "Hide" stays tucked away until the mouse touches its edge.
    /// In "Smart" and "Hide", touching the edge brings it back over whatever is there.
    /// </summary>
    public string DockMode { get; set; } = "Smart";
    /// <summary>Keeps the Windows taskbar out of sight while the dock is on.</summary>
    public bool DockHideTaskbar { get; set; } = false;
    /// <summary>
    /// The taskbar's own auto-hide setting from before Glint hid it, so it can be put back exactly.
    /// Null while Glint isn't hiding the taskbar.
    /// </summary>
    public bool? TaskbarAutoHideBefore { get; set; }
    /// <summary>Apps kept in the dock, in order. Null until the dock is first turned on (it then copies the taskbar's pins).</summary>
    public List<DockPin>? DockPins { get; set; }

    // ----- updates -----
    /// <summary>Look on GitHub for a newer release once a day.</summary>
    public bool AutoCheckUpdates { get; set; } = true;
    /// <summary>When GitHub was last asked (UTC).</summary>
    public DateTime LastUpdateCheck { get; set; } = DateTime.MinValue;
    /// <summary>The newest release GitHub reported, e.g. "1.2.0", and its page.</summary>
    public string LatestVersion { get; set; } = "";
    public string LatestUrl { get; set; } = "";
    /// <summary>The newer version the tray has already mentioned, so it's only mentioned once.</summary>
    public string NotifiedVersion { get; set; } = "";

    /// <summary>Launch counts per app, used to rank frequently used apps higher.</summary>
    public Dictionary<string, int> Usage { get; set; } = new();
}

internal static class Settings
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Glint");
    static readonly string FilePath = Path.Combine(Dir, "settings.json");

    public static SettingsData Data { get; private set; } = new();

    /// <summary>Set while Glint removes itself: nothing may write to the data folder any more.</summary>
    public static volatile bool Frozen;

    /// <summary>True when no settings file existed yet, i.e. the shortcut has never been chosen.</summary>
    public static bool FirstRun { get; private set; }

    public static void Load()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            FirstRun = !File.Exists(FilePath);
            if (File.Exists(FilePath))
                Data = JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { Data = new(); }
    }

    public static void Save()
    {
        if (Frozen) return;
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* settings are best-effort */ }
    }

    public static string HomeCurrency
    {
        get
        {
            if (Data.HomeCurrency.Length == 3) return Data.HomeCurrency.ToUpperInvariant();
            try { return new RegionInfo(CultureInfo.CurrentCulture.Name).ISOCurrencySymbol; }
            catch { return "USD"; }
        }
    }

    public static void BumpUsage(string key)
    {
        Data.Usage[key] = Data.Usage.GetValueOrDefault(key) + 1;
        Save();
    }

    /// <summary>
    /// The "start when I sign in" entry. Only an entry Glint wrote counts as Glint's (an exe in quotes followed by
    /// --background, the exact form below), so another program that happened to use the name "Glint" is never
    /// reported as Glint's or deleted.
    /// </summary>
    public static bool LaunchAtStartup
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKey);
                return IsGlintStartupEntry(k?.GetValue("Glint") as string);
            }
            catch { return false; }
        }
        set
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(RunKey);
                string? existing = k.GetValue("Glint") as string;
                if (value)
                {
                    // Don't overwrite someone else's entry of the same name.
                    if (existing == null || IsGlintStartupEntry(existing))
                        k.SetValue("Glint", $"\"{Environment.ProcessPath}\" --background");
                }
                else if (IsGlintStartupEntry(existing))
                {
                    k.DeleteValue("Glint", false);
                }
            }
            catch { }
        }
    }

    static bool IsGlintStartupEntry(string? value) =>
        value != null && System.Text.RegularExpressions.Regex.IsMatch(value, "^\"[^\"]+\\.exe\" --background$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
}
