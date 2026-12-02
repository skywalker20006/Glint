using System.Diagnostics;
using System.IO;

namespace Glint;

/// <summary>
/// "kill chrome", "close discord", "quit spotify": running apps that match, each with a confirmation step that
/// offers closing it normally (like clicking its X) or forcing it closed. Windows' own processes, File Explorer
/// and Glint itself are never offered.
/// </summary>
internal static class CloseApps
{
    static readonly string[] Verbs = { "force quit ", "force close ", "end task ", "kill ", "close ", "quit ", "exit ", "end " };

    sealed record RunningApp(string Name, string Path, List<int> Pids, int Windows);

    /// <summary>Rows for "close …" queries, or null if the query isn't one or nothing running matches.</summary>
    public static List<ResultItem>? Search(string query, int max)
    {
        string q = query.Trim();
        string? verb = Verbs.FirstOrDefault(v => q.StartsWith(v, StringComparison.OrdinalIgnoreCase));
        if (verb == null) return null;
        string name = q[verb.Length..].Trim().ToLowerInvariant();
        if (name.Length < 2) return null;

        var hits = Running()
            .Select(a => (a, score: Score(a, name)))
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score).ThenByDescending(x => x.a.Windows)
            .Take(max)
            .Select(x => Row(x.a, force: verb.StartsWith("force") || verb == "kill " || verb == "end task "))
            .ToList();
        return hits.Count > 0 ? hits : null;
    }

    static int Score(RunningApp a, string name)
    {
        string app = a.Name.ToLowerInvariant(), exe = System.IO.Path.GetFileNameWithoutExtension(a.Path).ToLowerInvariant();
        if (app == name || exe == name) return 4;
        if (app.StartsWith(name) || exe.StartsWith(name)) return 3;
        if (app.Contains(" " + name)) return 2;
        return app.Contains(name) || exe.Contains(name) ? 1 : 0;
    }

    static ResultItem Row(RunningApp app, bool force)
    {
        string what = app.Windows > 0
            ? $"{app.Windows} window{(app.Windows == 1 ? "" : "s")} open"
            : "Running in the background";
        if (app.Pids.Count > 1) what += $"  ·  {app.Pids.Count} processes";
        return new ResultItem
        {
            Title = (force ? "Force close " : "Close ") + app.Name,
            Subtitle = what + "  ·  asks you to confirm",
            Kind = "Command  ·  Enter to continue",
            IconKey = app.Path,
            IconIsFile = true,
            Glyph = "",
            ActionsTitle = force
                ? $"Force {app.Name} to close? Anything unsaved in it will be lost."
                : $"Close {app.Name}? It may ask you to save your work first.",
            GetActions = () =>
            {
                var list = new List<ResultItem> { new() { Title = "Cancel", Glyph = "", IsBack = true } };
                if (!force)
                    list.Add(new() { Title = "Close " + app.Name, Subtitle = "Like clicking its X", Glyph = "", Action = () => Close(app) });
                list.Add(new()
                {
                    Title = "Force close " + app.Name, Subtitle = "Ends it at once; unsaved work is lost", Glyph = "",
                    Action = () => Kill(app),
                });
                return list;
            },
        };
    }

    /// <summary>Asks each window to close, as if its X were clicked. An app with no windows (in the tray) is ended.</summary>
    static void Close(RunningApp app)
    {
        int asked = 0;
        foreach (int pid in app.Pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow()) asked++;
            }
            catch { }
        }
        if (asked == 0) Kill(app);
    }

    static void Kill(RunningApp app)
    {
        int failed = 0;
        foreach (int pid in app.Pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill(entireProcessTree: true);
            }
            catch (ArgumentException) { /* already gone */ }
            catch { failed++; }
        }
        if (failed > 0)
            App.Notify($"Couldn't close {app.Name}", "Windows didn't allow it. It may be running as administrator.");
    }

    /// <summary>Apps running in this Windows session, one entry per program, from outside the Windows folder.</summary>
    static List<RunningApp> Running()
    {
        int session = Process.GetCurrentProcess().SessionId, self = Environment.ProcessId;
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
        var byPath = new Dictionary<string, (List<int> Pids, int Windows)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.SessionId != session || p.Id == self) continue;
                    string? path = OpenWindows.ExePath(p.Id);
                    if (path == null || path.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!byPath.TryGetValue(path, out var entry)) byPath[path] = entry = (new List<int>(), 0);
                    entry.Pids.Add(p.Id);
                    if (p.MainWindowHandle != IntPtr.Zero) entry.Windows++;
                    byPath[path] = entry;
                }
                catch { }
            }
        }
        return byPath
            .Where(kv => !string.Equals(kv.Key, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            .Select(kv => new RunningApp(OpenWindows.AppInfo(kv.Value.Pids[0]).app, kv.Key, kv.Value.Pids, kv.Value.Windows))
            .ToList();
    }
}
