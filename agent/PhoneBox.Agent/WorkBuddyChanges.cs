using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// WorkBuddy records what a turn changed in ~/.workbuddy/changes-index/&lt;conversationId&gt;.json, one entry per
/// request, so a finished chat can say what it did instead of only that it finished. The conversation id is the
/// session id the status files carry (checked against real files). A recorded file's path is the full path on this
/// computer and names the user's home folder, so only the file's own name is read out: the rest never leaves here.
/// The diffs are not read either — a count says what happened, the text of someone's work does not belong on a phone.
/// </summary>
public static class WorkBuddyChanges
{
    /// <summary>The latest change of this conversation, or null when it changed nothing (or has no record yet).</summary>
    public static WorkChangeSummary? Latest(string? sessionId, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return null;
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return null;
        // the id becomes part of a path: anything that could climb out of the folder is refused rather than
        // sanitised, because a "fixed up" id would silently read someone else's record
        if (sessionId.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 || sessionId.Contains("..")) return null;
        try
        {
            var path = Path.Combine(home, ".workbuddy", "changes-index", sessionId + ".json");
            if (!System.IO.File.Exists(path)) return null;
            return Parse(System.IO.File.ReadAllBytes(path));
        }
        // a record being rewritten, or one an older version wrote in another shape: the row simply shows no summary
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>The newest entry of a changes-index document. Entries are appended, but the file belongs to another
    /// program, so the entry with the largest createdAt is taken rather than whichever was written last.</summary>
    internal static WorkChangeSummary? Parse(ReadOnlySpan<byte> json)
    {
        // JsonDocument rather than a streaming reader: the file is written by another program and is small, and a
        // reader that tracks its own depth breaks on any shape it did not anticipate. A malformed document is the
        // caller's "nothing recorded", not an error to raise at the row.
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json.ToArray()); }
        catch (JsonException) { return null; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array) return null;
            WorkChangeSummary? best = null;
            foreach (var entry in changes.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var at = Number(entry, "createdAt");
                // the folder each file lives in names this computer's user, so only its own name is kept
                var names = new List<WorkChangeFile>();
                if (entry.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
                {
                    foreach (var file in files.EnumerateArray())
                    {
                        if (file.ValueKind != JsonValueKind.Object) continue;
                        if (NameOf(Str(file, "filePath")) is not { Length: > 0 } name) continue;
                        names.Add(new WorkChangeFile(name, Str(file, "action"), Number(file, "additions"), Number(file, "deletions")));
                    }
                }
                // a count the tool wrote wins over the few names this kept: a long turn lists more files than a card
                // shows. Zero is not a count, though: an entry that predates the field is summed from its files, so
                // an older record still reads "changed 2 files · +12 −3" instead of nothing.
                var fileCount = (int)Math.Min(int.MaxValue, Number(entry, "fileCount"));
                var additions = Number(entry, "additions");
                var deletions = Number(entry, "deletions");
                if (fileCount <= 0 || additions <= 0) additions = names.Sum(f => f.Additions);
                if (fileCount <= 0 || deletions <= 0) deletions = names.Sum(f => f.Deletions);
                var summary = new WorkChangeSummary(fileCount > 0 ? Math.Max(fileCount, names.Count) : names.Count,
                    additions, deletions, at, names);
                // the newest entry is chosen whether or not it touched anything: skipping an empty one here would
                // hand the row an older turn's counts, which reads as "this turn changed 2 files" when it changed none
                if (best is null || summary.At >= best.At) best = summary;
            }
            // an entry that touched nothing says nothing: a "0 files, +0 −0" line would read as a real result. The
            // check comes after the newest is picked, so an empty latest turn answers "nothing" rather than falling
            // back to what an earlier turn did.
            return best is { Files: 0, Names.Count: 0 } ? null : best;
        }
    }

    /// <summary>A file's own name, from a path written with either separator; null when the record carries no path.</summary>
    private static string? NameOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        // both separators: a record can name a file either way on this computer
        var cut = path.LastIndexOfAny(['\\', '/']);
        return cut >= 0 ? path[(cut + 1)..] : path;
    }

    private static long Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <param name="Files">How many files the turn touched.</param>
/// <param name="Additions">Lines added.</param>
/// <param name="Deletions">Lines removed.</param>
/// <param name="At">When the change was recorded (epoch ms).</param>
/// <param name="Names">Each file's own name (never its folder) and what happened to it.</param>
public sealed record WorkChangeSummary(int Files, long Additions, long Deletions, long At, IReadOnlyList<WorkChangeFile> Names);

/// <param name="Name">The file's name only: its folder names the user and stays on this computer.</param>
/// <param name="Action">create | modify | delete, as the tool recorded it.</param>
public sealed record WorkChangeFile(string Name, string? Action, long Additions, long Deletions);
