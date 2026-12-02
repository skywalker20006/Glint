using System.IO;
using System.Text.Json;
using System.Windows;

namespace Glint;

/// <summary>
/// Quick notes: "note buy milk" saves one, "notes" lists them and "notes milk" searches them.
/// They're kept in %APPDATA%\Glint\notes.json, newest first.
/// </summary>
internal static class Notes
{
    const int MaxNotes = 500;

    sealed record Note(string Text, DateTime Created);

    static readonly string FilePath = Path.Combine(Settings.Dir, "notes.json");
    static List<Note>? _notes;

    /// <summary>Rows for "note …" and "notes …", or null if the query is neither.</summary>
    public static List<ResultItem>? Search(string query, int max)
    {
        string q = query.Trim();
        // A bare "note" still shows Notepad and the rest; the "Save a note …" suggestion covers it.
        if (q.StartsWith("note ", StringComparison.OrdinalIgnoreCase) && q.Length > 5)
        {
            string text = q[5..].Trim();
            return new()
            {
                new ResultItem
                {
                    Title = text, Subtitle = "Save as a note  ·  type “notes” to see them all",
                    Kind = "Note  ·  Enter to save", Glyph = "",
                    Action = () => Add(text),
                },
            };
        }

        if (!q.Equals("notes", StringComparison.OrdinalIgnoreCase) && !q.StartsWith("notes ", StringComparison.OrdinalIgnoreCase))
            return null;

        string find = q.Length > 6 ? q[6..].Trim() : "";
        var notes = All();
        if (notes.Count == 0) return new() { Hint("No notes yet", "Save one with “note” followed by what to remember") };
        var words = find.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = notes.Where(n => words.All(w => n.Text.Contains(w, StringComparison.OrdinalIgnoreCase))).Take(max).ToList();
        if (hits.Count == 0) return new() { Hint($"No notes contain “{find}”", $"{notes.Count} note{(notes.Count == 1 ? "" : "s")} saved") };
        return hits.Select(Row).ToList();
    }

    static ResultItem Row(Note n) => new()
    {
        Title = n.Text,
        Subtitle = When(n.Created) + "  ·  Tab to delete",
        Kind = "Note",
        Glyph = "",
        CopyText = n.Text,
        Action = () => { try { Clipboard.SetText(n.Text); } catch { } },
        GetActions = () => new List<ResultItem>
        {
            new() { Title = "Copy", Glyph = "", Action = () => { try { Clipboard.SetText(n.Text); } catch { } } },
            new() { Title = "Delete note", Subtitle = "Can't be undone", Glyph = "", Action = () => Delete(n) },
        },
    };

    static ResultItem Hint(string title, string subtitle) => new() { Title = title, Subtitle = subtitle, Kind = "Notes", Glyph = "" };

    static string When(DateTime utc)
    {
        var local = utc.ToLocalTime();
        if (local.Date == DateTime.Today) return "Today, " + local.ToString("t");
        if (local.Date == DateTime.Today.AddDays(-1)) return "Yesterday, " + local.ToString("t");
        return local.ToString(local.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy");
    }

    static List<Note> All()
    {
        if (_notes != null) return _notes;
        try { _notes = JsonSerializer.Deserialize<List<Note>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { _notes = new(); }
        return _notes;
    }

    static void Add(string text)
    {
        if (text.Length == 0) return;
        var notes = All();
        notes.Insert(0, new Note(text, DateTime.UtcNow));
        if (notes.Count > MaxNotes) notes.RemoveRange(MaxNotes, notes.Count - MaxNotes);
        Save();
        App.Notify("Note saved", text);
    }

    static void Delete(Note n)
    {
        All().Remove(n);
        Save();
    }

    static void Save()
    {
        if (Settings.Frozen || _notes == null) return;
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_notes, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
