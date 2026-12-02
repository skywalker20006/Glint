using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Windows.Networking.Connectivity;

namespace Glint;

/// <summary>
/// Looks on GitHub for a newer Glint release: once a day, shortly after Glint starts, and again when the internet
/// comes back after a failed try. It only reads the latest release's version and page link; nothing is
/// downloaded or installed. The person goes to the release page themselves.
///
/// Pre-releases (betas, tagged like v1.6.0-beta.1) are only offered to people already running a beta: a normal
/// build asks GitHub for the latest release, which never includes pre-releases. A beta build also looks at
/// pre-releases, so its testers hear about the next beta and about the final release it leads to.
/// </summary>
internal static class Updater
{
    const string Repo = "skywalker20006/Glint";
    const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
    const string ListApi = "https://api.github.com/repos/" + Repo + "/releases?per_page=15";
    const string ReleasesPage = "https://github.com/" + Repo + "/releases/";
    static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);
    static readonly TimeSpan FirstCheckAfter = TimeSpan.FromSeconds(30);

    static System.Threading.Timer? _timer;
    static int _checking;

    /// <summary>This build's version, e.g. 1.6.0.</summary>
    public static Version Current { get; } = ThisVersion();

    /// <summary>This build's pre-release label, e.g. "beta.1"; null for a normal release.</summary>
    public static string? Prerelease { get; } = ThisPrerelease();

    /// <summary>This build's version as people see it: "1.5.0" or "1.6.0 beta 1".</summary>
    public static string Display => Format(Current, Prerelease);

    public static bool Checking => _checking == 1;
    /// <summary>Why the last check failed, or null if it worked.</summary>
    public static string? Error { get; private set; }

    /// <summary>The newest release found, as people see it ("1.6.0 beta 2"), if it is newer than this build.</summary>
    public static string? Available =>
        TryParseTag(Settings.Data.LatestVersion, out var v, out var pre) && Compare(v, pre, Current, Prerelease) > 0
            ? Format(v, pre) : null;

    /// <summary>Page of the newer release, always on this repository's GitHub releases.</summary>
    public static string? AvailableUrl => Available != null ? Settings.Data.LatestUrl : null;

    /// <summary>Raised on a background thread whenever a check starts or ends.</summary>
    public static event Action? Changed;

    /// <summary>Raised once per newer version found (with how it reads, and its page), so the tray can mention it a single time.</summary>
    public static event Action<string, string>? NewVersionFound;

    public static string Short(Version v) => $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";

    /// <summary>"1.6.0" plus the label, if any: "beta.1" reads "1.6.0 beta 1".</summary>
    public static string Format(Version v, string? pre) => Short(v) + (pre == null ? "" : " " + pre.Replace('.', ' ').Replace('-', ' '));

    /// <summary>Starts the daily checks, if turned on in Settings.</summary>
    public static void Start()
    {
        _timer ??= new System.Threading.Timer(_ => CheckIfDue(), null, FirstCheckAfter, TimeSpan.FromHours(1));
        NetworkInformation.NetworkStatusChanged += _ =>
        {
            // The last try failed (no internet): try again now that the connection changed.
            if (Error != null) CheckIfDue(ignoreAge: true);
        };
    }

    static void CheckIfDue(bool ignoreAge = false)
    {
        if (!Settings.Data.AutoCheckUpdates || Settings.Frozen) return;
        if (!ignoreAge && DateTime.UtcNow - Settings.Data.LastUpdateCheck < CheckEvery) return;
        _ = CheckAsync();
    }

    /// <summary>Asks GitHub for the latest release now. Safe to call from any thread; never throws.</summary>
    public static async Task CheckAsync()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        Changed?.Invoke();
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            // GitHub's API needs a User-Agent; this one names the app only.
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Glint/" + Short(Current));
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            (string tag, string url) newest;
            if (Prerelease == null)
            {
                using var doc = JsonDocument.Parse(await http.GetStringAsync(LatestApi));
                newest = (doc.RootElement.GetProperty("tag_name").GetString() ?? "", doc.RootElement.GetProperty("html_url").GetString() ?? "");
            }
            else
            {
                newest = NewestOf(await http.GetStringAsync(ListApi));
            }

            if (!TryParseTag(newest.tag, out var latest, out var latestPre)) throw new FormatException("Unrecognised version " + newest.tag);
            string url = newest.url;
            // Only ever send people to this repository's releases.
            if (!url.StartsWith(ReleasesPage, StringComparison.OrdinalIgnoreCase)) url = ReleasesPage + "latest";

            string full = Short(latest) + (latestPre == null ? "" : "-" + latestPre);
            Settings.Data.LatestVersion = full;
            Settings.Data.LatestUrl = url;
            Settings.Data.LastUpdateCheck = DateTime.UtcNow;
            Error = null;

            if (Compare(latest, latestPre, Current, Prerelease) > 0 && Settings.Data.NotifiedVersion != full)
            {
                Settings.Data.NotifiedVersion = full;
                NewVersionFound?.Invoke(Format(latest, latestPre), url);
            }
            Settings.Save();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            Error = "No releases found on GitHub.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Error = "Couldn't reach GitHub. Glint will try again when you're online.";
        }
        catch
        {
            Error = "GitHub's answer couldn't be read.";
        }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
            Changed?.Invoke();
        }
    }

    /// <summary>The newest published release in GitHub's release list, pre-releases included (drafts never are).</summary>
    static (string tag, string url) NewestOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        (string tag, string url)? best = null;
        Version? bestVersion = null;
        string? bestPre = null;
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (r.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
            string tag = r.GetProperty("tag_name").GetString() ?? "";
            if (!TryParseTag(tag, out var v, out var pre)) continue;
            if (best != null && Compare(v, pre, bestVersion!, bestPre) <= 0) continue;
            best = (tag, r.GetProperty("html_url").GetString() ?? "");
            bestVersion = v;
            bestPre = pre;
        }
        return best ?? throw new HttpRequestException("No releases", null, System.Net.HttpStatusCode.NotFound);
    }

    /// <summary>Reads a tag like "v1.6.0", "1.6.0-beta.2" or "v1.5" into its version and pre-release label.</summary>
    public static bool TryParseTag(string tag, out Version version, out string? pre)
    {
        tag = tag.Trim().TrimStart('v', 'V').Split('+')[0];
        int dash = tag.IndexOf('-');
        pre = dash >= 0 && dash < tag.Length - 1 ? tag[(dash + 1)..] : null;
        string number = dash >= 0 ? tag[..dash] : tag;
        if (!Version.TryParse(number, out var parsed))
        {
            version = new Version(0, 0, 0);
            return false;
        }
        version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
        return true;
    }

    /// <summary>
    /// Orders versions the way semantic versioning does: 1.6.0-beta.1 &lt; 1.6.0-beta.2 &lt; 1.6.0 &lt; 1.6.1.
    /// A final release is newer than any pre-release of the same number.
    /// </summary>
    public static int Compare(Version a, string? aPre, Version b, string? bPre)
    {
        int c = a.CompareTo(b);
        if (c != 0) return c;
        if (aPre == null || bPre == null) return aPre == bPre ? 0 : aPre == null ? 1 : -1;
        var x = aPre.Split('.');
        var y = bPre.Split('.');
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            bool xNum = int.TryParse(x[i], out int xn), yNum = int.TryParse(y[i], out int yn);
            c = xNum && yNum ? xn.CompareTo(yn)
              : xNum ? -1 : yNum ? 1
              : string.Compare(x[i], y[i], StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
        }
        return x.Length.CompareTo(y.Length);
    }

    static Version ThisVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>The label after the dash in the build's version (Glint.csproj's &lt;Version&gt;, e.g. 1.6.0-beta.1).</summary>
    static string? ThisPrerelease()
    {
        string? info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (info == null) return null;
        return TryParseTag(info, out _, out var pre) ? pre : null;
    }
}
