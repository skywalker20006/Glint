using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Glint;

/// <summary>
/// One Claude Code session as Skyline knows it: what it's doing right now and since when.
/// Kept as a small JSON file per session in %APPDATA%\Glint\claude, written by Glint's hook (see
/// <see cref="ClaudeSessions.Record"/>) and read by <see cref="ClaudeStatus"/>.
/// </summary>
internal sealed class ClaudeSession
{
    public string Id { get; set; } = "";
    /// <summary>"idle", "busy" (working), "permission" (waiting for you to allow something or answer) or "ready" (finished).</summary>
    public string State { get; set; } = "idle";
    /// <summary>What it's doing, as a short phrase: "Running command", "Searching the web", "Thinking".</summary>
    public string Activity { get; set; } = "";
    /// <summary>The specifics, if any: the command itself, the search, the page.</summary>
    public string Detail { get; set; } = "";
    /// <summary>The last tool's line, kept so it can come back after a permission prompt, as Claude Code's does.</summary>
    public string ToolActivity { get; set; } = "";
    public string ToolDetail { get; set; } = "";
    /// <summary>When the current (or last) turn started, UTC. The elapsed timer counts from here.</summary>
    public DateTime? Since { get; set; }
    /// <summary>When the last turn finished, UTC.</summary>
    public DateTime? Finished { get; set; }
    /// <summary>When this record last changed, UTC.</summary>
    public DateTime Updated { get; set; }
    public string Cwd { get; set; } = "";
    public string Project { get; set; } = "";
    public string Branch { get; set; } = "";
    /// <summary>"cli" (a terminal), "app" (the Claude desktop app) or "ide" (an editor extension).</summary>
    public string Entry { get; set; } = "cli";
}

internal static class ClaudeSessions
{
    /// <summary>The fields of a hook event that matter to Skyline.</summary>
    sealed record HookEvent(string? Name, string? Session, string? Cwd, string? Tool, string? NotificationType,
        string? Command, string? Description, string? FilePath, string? Pattern, string? Query, string? Url);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>Updates the session's file for one hook event. Runs inside the short-lived hook process.</summary>
    public static void Record(string payload)
    {
        var e = Parse(payload);
        if (e.Name == null) return;
        string id = SafeName(e.Session);
        string file = Path.Combine(ClaudeStatus.Folder, id + ".state");
        Directory.CreateDirectory(ClaudeStatus.Folder);

        if (e.Name == "SessionEnd")
        {
            File.Delete(file);
            return;
        }

        // Claude Code runs hooks side by side, so two events for one session can arrive together.
        using var mutex = new Mutex(false, @"Local\Glint.ClaudeSession." + id);
        bool owned = false;
        try
        {
            try { owned = mutex.WaitOne(2000); } catch (AbandonedMutexException) { owned = true; }
            var now = DateTime.UtcNow;
            var s = Read(file) ?? new ClaudeSession { Id = id };
            if (!Apply(s, e, now)) return;
            s.Updated = now;
            if (!string.IsNullOrEmpty(e.Cwd) && e.Cwd != s.Cwd)
            {
                s.Cwd = e.Cwd;
                s.Project = ProjectName(e.Cwd);
                s.Branch = GitBranch(e.Cwd) ?? "";
            }
            else if (e.Name is "UserPromptSubmit" or "SessionStart" && s.Cwd.Length > 0)
                s.Branch = GitBranch(s.Cwd) ?? s.Branch; // branches change between prompts
            s.Entry = EntryPoint();

            // Write beside the file and swap it in, so Skyline never reads half a record.
            string temp = file + "." + Environment.ProcessId + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(s, Json));
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            if (owned) mutex.ReleaseMutex();
        }
    }

    /// <summary>Changes the record for the event. False means the event is out of order and should be ignored.</summary>
    static bool Apply(ClaudeSession s, HookEvent e, DateTime now)
    {
        var sinceUpdate = now - s.Updated;
        // Work that starts while the session was resting is a new turn, even without a prompt (e.g. a background task).
        bool resting = s.State is "ready" or "idle";
        switch (e.Name)
        {
            case "SessionStart":
                if (s.State is "busy" or "permission") return false;
                s.State = "idle";
                s.Activity = "";
                s.Detail = "";
                return true;

            case "UserPromptSubmit":
                s.State = "busy";
                s.Since = now;
                s.Finished = null;
                s.Activity = "Thinking";
                s.Detail = "";
                s.ToolActivity = s.ToolDetail = "";
                return true;

            case "PreToolUse":
                // A tool event that lands just after "finished" or "needs you" belongs before it: hooks run side by side.
                if (s.State == "ready" && sinceUpdate < TimeSpan.FromSeconds(3)) return false;
                if (s.State == "permission" && sinceUpdate < TimeSpan.FromSeconds(1.5)) return false;
                var (activity, detail, needsYou) = Describe(e);
                if (resting) s.Since = now;
                s.State = needsYou ? "permission" : "busy";
                s.Since ??= now;
                s.Activity = activity;
                s.Detail = detail;
                if (!needsYou) (s.ToolActivity, s.ToolDetail) = (activity, detail);
                return true;

            case "PostToolUse":
                if (s.State == "ready" && sinceUpdate < TimeSpan.FromSeconds(3)) return false;
                // Like Claude Code, the last tool's line stays up while Claude thinks about its result. (Changing it
                // here would also race the next tool's start, since Claude Code runs hooks side by side.)
                if (resting) s.Since = now;
                s.State = "busy";
                s.Since ??= now;
                if (s.ToolActivity.Length > 0) (s.Activity, s.Detail) = (s.ToolActivity, s.ToolDetail);
                return true;

            case "Notification":
                if (s.State == "ready") return false; // a reminder after it finished: nothing new
                if (resting) s.Since = now;
                s.State = "permission";
                s.Since ??= now;
                s.Activity = e.NotificationType == "elicitation_dialog" ? "Waiting for your answer" : "Awaiting permission";
                s.Detail = "";
                return true;

            case "Stop":
            case "StopFailure":
                s.State = "ready";
                s.Finished = now;
                s.Activity = e.Name == "StopFailure" ? "Stopped with an error" : "Done";
                s.Detail = "";
                return true;
        }
        return false;
    }

    /// <summary>Turns a tool about to run into a short phrase for the bar, plus whether it needs the person.</summary>
    static (string Activity, string Detail, bool NeedsYou) Describe(HookEvent e)
    {
        string tool = e.Tool ?? "";
        string file = e.FilePath != null ? Path.GetFileName(e.FilePath) : "";
        string Short(string? text) => text == null ? "" : Clip(text.Split('\n')[0].Trim(), 60);

        switch (tool)
        {
            case "Bash" or "PowerShell":
                // Claude Code shows a command by its description ("Rebuild Glint"), when it has one.
                return (e.Description is { Length: > 0 } d ? Short(d) : "Running command", Short(e.Command), false);
            case "Read":
                return (file.Length > 0 ? "Reading " + file : "Reading", "", false);
            case "Write":
                return (file.Length > 0 ? "Writing " + file : "Writing", "", false);
            case "Edit" or "MultiEdit" or "NotebookEdit":
                return (file.Length > 0 ? "Editing " + file : "Editing", "", false);
            case "Grep" or "Glob":
                return ("Searching files", Short(e.Pattern), false);
            case "WebSearch":
                return ("Searching the web", Short(e.Query), false);
            case "WebFetch":
                return ("Reading a web page", Uri.TryCreate(e.Url, UriKind.Absolute, out var u) ? u.Host : "", false);
            case "Task" or "Agent":
                return ("Running an agent", Short(e.Description), false);
            case "TodoWrite":
                return ("Planning", "", false);
            case "Skill":
                return ("Using a skill", "", false);
            case "AskUserQuestion":
                return ("Waiting for your answer", "", true);
            case "ExitPlanMode":
                return ("Waiting for plan approval", "", true);
        }
        if (tool.StartsWith("mcp__", StringComparison.Ordinal))
        {
            var parts = tool.Split("__");
            string action = parts.Length > 2 ? parts[^1] : "";
            if (action == "update_plan") return ("Planning", "", false);
            if (action == "wrap_up") return ("Wrapping up", "", false);
            string server = parts.Length > 1 ? parts[1] : tool;
            if (server.Contains("browser", StringComparison.OrdinalIgnoreCase) || server.Contains("chrome", StringComparison.OrdinalIgnoreCase))
                return ("Using the browser", "", false);
            return ("Using " + Pretty(server), Pretty(action), false);
        }
        return ("Using " + Pretty(tool), "", false);
    }

    static string Pretty(string name) => Regex.Replace(name, "[_-]+", " ").Trim();

    static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    static HookEvent Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string? Str(JsonElement el, string name) =>
                el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var input = r.TryGetProperty("tool_input", out var ti) ? ti : default;
            return new HookEvent(Str(r, "hook_event_name"), Str(r, "session_id"), Str(r, "cwd"), Str(r, "tool_name"),
                Str(r, "notification_type"), Str(input, "command"), Str(input, "description"),
                Str(input, "file_path") ?? Str(input, "notebook_path") ?? Str(input, "path"),
                Str(input, "pattern"), Str(input, "query"), Str(input, "url"));
        }
        catch (JsonException)
        {
            // Cut short by the size cap (a big file being written): pull out what can still be read.
            return new HookEvent(Field(json, "hook_event_name"), Field(json, "session_id"), Field(json, "cwd"),
                Field(json, "tool_name"), Field(json, "notification_type"), Field(json, "command"),
                Field(json, "description"), Field(json, "file_path"), Field(json, "pattern"), Field(json, "query"),
                Field(json, "url"));
        }
    }

    static string? Field(string json, string name)
    {
        var m = Regex.Match(json, "\"" + name + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        if (!m.Success) return null;
        try { return JsonSerializer.Deserialize<string>("\"" + m.Groups[1].Value + "\""); }
        catch { return m.Groups[1].Value; }
    }

    /// <summary>Session ids become file names, so only letters, digits, '-' and '_' are kept.</summary>
    public static string SafeName(string? session)
    {
        var name = new string((session ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(80).ToArray());
        return name.Length > 0 ? name : "default";
    }

    /// <summary>Reads a session file. Files from before 1.2 hold just "busy" or "ready".</summary>
    public static ClaudeSession? Read(string file)
    {
        string text;
        try { text = File.ReadAllText(file).Trim(); }
        catch { return null; }
        var updated = File.GetLastWriteTimeUtc(file);
        string id = Path.GetFileNameWithoutExtension(file);
        if (text is "busy" or "ready")
            return new ClaudeSession
            {
                Id = id, State = text, Updated = updated, Activity = text == "busy" ? "Thinking" : "Done",
                Finished = text == "ready" ? updated : null,
            };
        try
        {
            var s = JsonSerializer.Deserialize<ClaudeSession>(text, Json);
            if (s == null) return null;
            s.Id = id;
            return s;
        }
        catch { return null; }
    }

    /// <summary>The folder's name, or for a git worktree the main project's name.</summary>
    static string ProjectName(string cwd)
    {
        string name = Path.GetFileName(cwd.TrimEnd('\\', '/'));
        // Claude worktrees live in <project>\.claude\worktrees\<name>: name the project, not the worktree.
        var m = Regex.Match(cwd, @"[\\/]([^\\/]+)[\\/]\.claude[\\/]worktrees[\\/]", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : name;
    }

    /// <summary>The checked-out branch, read straight from .git (no git process): "main", or a short commit if detached.</summary>
    static string? GitBranch(string cwd)
    {
        try
        {
            for (var dir = new DirectoryInfo(cwd); dir != null; dir = dir.Parent)
            {
                string git = Path.Combine(dir.FullName, ".git");
                string? head = null;
                if (Directory.Exists(git)) head = Path.Combine(git, "HEAD");
                else if (File.Exists(git))
                {
                    // A worktree: .git is a file pointing at the real git folder.
                    string line = File.ReadAllText(git).Trim();
                    if (!line.StartsWith("gitdir:")) return null;
                    string target = line[7..].Trim();
                    if (!Path.IsPathRooted(target)) target = Path.GetFullPath(Path.Combine(dir.FullName, target));
                    head = Path.Combine(target, "HEAD");
                }
                if (head == null) continue;
                string text = File.ReadAllText(head).Trim();
                return text.StartsWith("ref: refs/heads/") ? text[16..] : text.Length >= 7 ? text[..7] : null;
            }
        }
        catch { }
        return null;
    }

    /// <summary>Where the session runs, from the variable Claude Code gives its hooks.</summary>
    static string EntryPoint()
    {
        string entry = Environment.GetEnvironmentVariable("CLAUDE_CODE_ENTRYPOINT") ?? "";
        if (entry.Contains("desktop", StringComparison.OrdinalIgnoreCase)) return "app";
        if (entry.Contains("vscode", StringComparison.OrdinalIgnoreCase) || entry.Contains("jetbrains", StringComparison.OrdinalIgnoreCase)
            || entry.Contains("ide", StringComparison.OrdinalIgnoreCase)) return "ide";
        return "cli";
    }
}
