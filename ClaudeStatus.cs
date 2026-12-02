using System.IO;

namespace Glint;

/// <summary>
/// What every Claude Code session is doing, as reported by Glint's hooks, and which one Skyline should show.
/// The hooks keep one small file per session in %APPDATA%\Glint\claude (see <see cref="ClaudeSessions"/>);
/// a session's file is removed when it ends.
/// </summary>
internal sealed class ClaudeStatus : IDisposable
{
    /// <summary>Most important last: Skyline shows the session with the highest state.</summary>
    public enum State { Idle, Busy, Ready, Permission }

    public static readonly string Folder = Path.Combine(Settings.Dir, "claude");

    /// <summary>How long "finished" pulses before the mascot settles back to idle on its own.</summary>
    static readonly TimeSpan ReadyCalmsAfter = TimeSpan.FromSeconds(10);
    /// <summary>A "busy" this old is a session that crashed without saying it stopped.</summary>
    static readonly TimeSpan BusyGoesStaleAfter = TimeSpan.FromHours(6);
    /// <summary>Resting sessions stay in the list this long after their last activity.</summary>
    static readonly TimeSpan ListRestingFor = TimeSpan.FromHours(3);
    /// <summary>Files of sessions that never said goodbye (a crash, a closed terminal) are tidied away after this.</summary>
    static readonly TimeSpan DeleteAfter = TimeSpan.FromDays(2);

    readonly FileSystemWatcher? _watcher;
    readonly System.Threading.Timer _debounce, _clock, _calm;
    // Shared by every Skyline bar: seeing "finished" on one monitor calms the mascot on all of them.
    static DateTime _acknowledged = DateTime.MinValue;
    static event Action? Acknowledged;
    string _snapshot = "";

    public State Current { get; private set; } = State.Idle;

    /// <summary>The session Skyline shows: one that needs you beats one that just finished beats one that's working.</summary>
    public ClaudeSession? Top { get; private set; }

    /// <summary>Sessions worth listing, most important first.</summary>
    public IReadOnlyList<ClaudeSession> Sessions { get; private set; } = Array.Empty<ClaudeSession>();

    /// <summary>Raised on a background thread when anything shown changes.</summary>
    public event Action? Changed;

    public ClaudeStatus()
    {
        _debounce = new System.Threading.Timer(_ => Evaluate());
        // Fires the moment the newest "finished" is 10 seconds old, so the pulse ends right on time.
        _calm = new System.Threading.Timer(_ => Evaluate());
        // Time alone can change things (a pulse calming down, a session going stale), so look again now and then.
        _clock = new System.Threading.Timer(_ => Evaluate(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        Acknowledged += Evaluate;
        try
        {
            Directory.CreateDirectory(Folder);
            _watcher = new FileSystemWatcher(Folder, "*.state")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            FileSystemEventHandler poke = (_, _) => _debounce.Change(60, Timeout.Infinite);
            _watcher.Created += poke;
            _watcher.Changed += poke;
            _watcher.Deleted += poke;
            _watcher.Renamed += (_, _) => _debounce.Change(60, Timeout.Infinite);
            _watcher.EnableRaisingEvents = true;
        }
        catch { /* folder unavailable: the mascot just stays idle */ }
        Evaluate();
    }

    /// <summary>You've seen that Claude finished (opened the sessions list): stop pulsing until it next finishes.</summary>
    public void Acknowledge()
    {
        _acknowledged = DateTime.UtcNow;
        Acknowledged?.Invoke();
    }

    /// <summary>The state a session counts as right now (a finished one only counts as "ready" while it pulses).</summary>
    public static State StateOf(ClaudeSession s, DateTime now) => s.State switch
    {
        "permission" when now - s.Updated < BusyGoesStaleAfter => State.Permission,
        "busy" when now - s.Updated < BusyGoesStaleAfter => State.Busy,
        "ready" when s.Finished is { } f && now - f < ReadyCalmsAfter && f > _acknowledged => State.Ready,
        _ => State.Idle,
    };

    void Evaluate()
    {
        var now = DateTime.UtcNow;
        var sessions = new List<ClaudeSession>();
        TimeSpan? calmIn = null;
        bool unreadable = false;
        try
        {
            foreach (var file in new DirectoryInfo(Folder).EnumerateFiles("*.state"))
            {
                if (now - file.LastWriteTimeUtc > DeleteAfter)
                {
                    try { file.Delete(); } catch { }
                    continue;
                }
                var s = ClaudeSessions.Read(file.FullName);
                if (s == null)
                {
                    // Being replaced by a hook at this very moment: look again shortly rather than drop the session.
                    unreadable = true;
                    continue;
                }
                var state = StateOf(s, now);
                if (state == State.Ready)
                {
                    var left = ReadyCalmsAfter - (now - s.Finished!.Value);
                    if (calmIn == null || left > calmIn) calmIn = left; // the latest "finished" decides when to stop
                }
                if (state != State.Idle || now - s.Updated < ListRestingFor) sessions.Add(s);
            }
        }
        catch { }
        if (unreadable) _debounce.Change(250, Timeout.Infinite);

        if (calmIn is { } wait) _calm.Change(wait + TimeSpan.FromMilliseconds(50), Timeout.InfiniteTimeSpan);

        // Needs you, then just finished, then working, then resting; the most recent first within each.
        sessions = sessions
            .OrderByDescending(s => StateOf(s, now))
            .ThenByDescending(s => s.State == "busy" || s.State == "permission")
            .ThenByDescending(s => s.Updated)
            .ToList();
        var top = sessions.FirstOrDefault(s => StateOf(s, now) != State.Idle);
        var current = top == null ? State.Idle : StateOf(top, now);

        // Only tell Skyline when something it shows has changed.
        string snapshot = current + "|" + string.Join(";", sessions.Select(s =>
            $"{s.Id},{StateOf(s, now)},{s.State},{s.Activity},{s.Detail},{s.Since:O},{s.Finished:O},{s.Branch}"));
        Sessions = sessions;
        Top = top;
        if (snapshot == _snapshot) return;
        _snapshot = snapshot;
        Current = current;
        Changed?.Invoke();
    }

    // ---------- how a session reads in the bar ----------

    /// <summary>Said instead of a plain "Thinking" when Thinking words is on; a new one every few seconds.</summary>
    static readonly string[] ThinkingWords =
    {
        "Thinking", "Pondering", "Noodling", "Mulling it over", "Tinkering", "Brewing", "Percolating",
        "Puzzling", "Scheming", "Musing", "Cooking", "Ruminating", "Hatching a plan", "Connecting dots",
    };

    /// <summary>What a session is doing, for the bar: "Running command", "Awaiting permission", a thinking word…</summary>
    public static string Label(ClaudeSession s, DateTime now)
    {
        string activity = s.Activity.Length > 0 ? s.Activity : s.State == "ready" ? "Done" : "Thinking";
        if (activity != "Thinking" || !Settings.Data.ClaudeThinkingWords) return activity;
        // Each session walks the list from its own starting point, one word every 4 seconds.
        int start = Math.Abs(s.Id.GetHashCode()) % ThinkingWords.Length;
        long step = (long)(now - (s.Since ?? now)).TotalSeconds / 4;
        return ThinkingWords[(int)((start + step) % ThinkingWords.Length)];
    }

    /// <summary>How long the current turn has run, or how long the last one took; null if unknown.</summary>
    public static TimeSpan? Elapsed(ClaudeSession s, DateTime now)
    {
        if (s.Since is not { } since) return null;
        var end = s.State == "ready" ? s.Finished ?? s.Updated : s.State == "idle" ? s.Updated : now;
        var t = end - since;
        return t < TimeSpan.Zero ? TimeSpan.Zero : t;
    }

    /// <summary>"42s", "1m 26s", "1h 3m".</summary>
    public static string FormatElapsed(TimeSpan t) =>
        t < TimeSpan.FromMinutes(1) ? $"{(int)t.TotalSeconds}s"
        : t < TimeSpan.FromHours(1) ? $"{(int)t.TotalMinutes}m {t.Seconds}s"
        : $"{(int)t.TotalHours}h {t.Minutes}m";

    public void Dispose()
    {
        Acknowledged -= Evaluate;
        _watcher?.Dispose();
        _debounce.Dispose();
        _clock.Dispose();
        _calm.Dispose();
    }
}
