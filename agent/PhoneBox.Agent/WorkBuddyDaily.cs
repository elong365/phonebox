using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// What WorkBuddy did today, as four numbers. Counts only: a task's subject and a changed file's path both say
/// what someone is working on, and this line is drawn before anyone asks for it — so no name and no folder leaves
/// this computer. There is no failure figure either: a task file carries only pending | in_progress | completed,
/// so a "failed" count would be a number nothing on disk supports.
/// </summary>
/// <param name="TasksDone">Tasks that reached "completed" today.</param>
/// <param name="Files">Files a turn changed today.</param>
/// <param name="Additions">Lines added today.</param>
/// <param name="Deletions">Lines removed today.</param>
public readonly record struct WorkBuddyToday(int TasksDone, int Files, long Additions, long Deletions);

/// <summary>
/// Adds up the two folders WorkBuddy already writes — ~/.workbuddy/tasks and ~/.workbuddy/changes-index — over one
/// local day. Kept apart from <see cref="WorkBuddyTasks"/> and <see cref="WorkBuddyChanges"/> because those answer
/// per chat and this answers for the whole machine: a day's totals need every chat's list, not one row's.
/// </summary>
public static class WorkBuddyDaily
{
    private static readonly object Gate = new();

    // WorkFeed.Build runs every other second on the live stream, and one walk here reads 275 task files plus every
    // changes-index record — 2 MB on a real home. The answer is held per home until the day rolls over, a folder
    // moves, or this much time passes: one walk every half minute instead of one every two seconds. Keyed by home
    // like WorkBuddyTasks.Teams, since a caller may point at another one (a WSL home, a test's temporary folder).
    private static readonly TimeSpan Rescan = TimeSpan.FromSeconds(30);
    private static readonly Dictionary<string, Reading> Cache = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Reading(DateTime Day, string Stamp, long ReadAt, WorkBuddyToday Value);

    /// <summary>The totals for the day <paramref name="now"/> falls on, read from this machine's own clock.</summary>
    public static WorkBuddyToday Read(string? homeDir = null, DateTime? now = null)
    {
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return default;
        var day = (now ?? DateTime.Now).Date;
        var tasks = Path.Combine(home, ".workbuddy", "tasks");
        var changes = Path.Combine(home, ".workbuddy", "changes-index");
        // two listings of the top level, cheap enough to do on every frame: this is what lets the first task of a
        // chat that just started show up before Rescan is out
        var stamp = Moved(tasks, folders: true) + "|" + Moved(changes, folders: false);
        var at = DateTime.UtcNow.Ticks;
        lock (Gate)
        {
            if (Cache.TryGetValue(home, out var hit) && hit.Day == day && hit.Stamp == stamp
                && at - hit.ReadAt < Rescan.Ticks) return hit.Value;
            var value = Count(tasks, changes, day);
            Cache[home] = new Reading(day, stamp, at, value);
            return value;
        }
    }

    private static WorkBuddyToday Count(string tasks, string changes, DateTime day)
    {
        var start = Midnight(day);
        var end = Midnight(day.AddDays(1));
        var (files, additions, deletions) = ChangesBetween(changes, start, end);
        return new WorkBuddyToday(TasksDoneBetween(tasks, start, end), files, additions, deletions);
    }

    /// <summary>
    /// Midnight on this machine, as epoch milliseconds. "Today" is the day the person holding the phone is in: a
    /// turn run at 00:30 belongs to the day the card puts it under, not to whichever UTC day the record lands in.
    /// The offset is asked of the local zone rather than assumed, so the two midnights of a DST change are the real
    /// ones and not 24 fixed hours.
    /// </summary>
    private static long Midnight(DateTime local) =>
        new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUnixTimeMilliseconds();

    private static int TasksDoneBetween(string root, long start, long end)
    {
        string[] chats;
        // no tasks folder at all means WorkBuddy never ran here: a definite zero, not a failure to report upwards
        try { chats = Directory.GetDirectories(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { return 0; }
        var done = 0;
        foreach (var chat in chats)
        {
            string[] files;
            // a chat folder removed between the listing and this read is that same "no list"; it must not cost the
            // other fifty chats their tasks
            try { files = Directory.GetFiles(chat, "*.json"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { continue; }
            foreach (var file in files)
            {
                // one task caught mid-write must not zero the whole day
                JsonDocument doc;
                try { doc = JsonDocument.Parse(File.ReadAllBytes(file)); }
                catch { continue; }
                using (doc)
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                    // "completed" alone is not enough: a task finished last week still says completed, and only the
                    // last write tells today's apart from it
                    if (Str(doc.RootElement, "status") != "completed") continue;
                    var at = Num(doc.RootElement, "updatedAt");
                    if (at >= start && at < end) done++;
                }
            }
        }
        return done;
    }

    private static (int Files, long Additions, long Deletions) ChangesBetween(string root, long start, long end)
    {
        string[] records;
        try { records = Directory.GetFiles(root, "*.json"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { return (0, 0, 0); }
        var files = 0;
        long additions = 0;
        long deletions = 0;
        foreach (var record in records)
        {
            // one record being rewritten must not cost the rest of the day its totals
            JsonDocument doc;
            try { doc = JsonDocument.Parse(File.ReadAllBytes(record)); }
            catch { continue; }
            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                if (!doc.RootElement.TryGetProperty("changes", out var entries) || entries.ValueKind != JsonValueKind.Array) continue;
                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    var at = Num(entry, "createdAt");
                    if (at < start || at >= end) continue;
                    var count = (int)Math.Min(int.MaxValue, Num(entry, "fileCount"));
                    var add = Num(entry, "additions");
                    var del = Num(entry, "deletions");
                    // the totals the tool wrote win, but zero is not a total: an entry that predates the fields, or
                    // one whose sums did not survive, still contributes what its own file list says (the same rule
                    // WorkBuddyChanges reads a single turn by)
                    if (count <= 0 || add <= 0 || del <= 0)
                    {
                        var (listed, listedAdd, listedDel) = SumFiles(entry);
                        if (count <= 0) count = listed;
                        if (add <= 0) add = listedAdd;
                        if (del <= 0) del = listedDel;
                    }
                    files += count;
                    additions += add;
                    deletions += del;
                }
            }
        }
        return (files, additions, deletions);
    }

    private static (int Count, long Additions, long Deletions) SumFiles(JsonElement entry)
    {
        if (!entry.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return (0, 0, 0);
        var count = 0;
        long additions = 0;
        long deletions = 0;
        foreach (var file in files.EnumerateArray())
        {
            if (file.ValueKind != JsonValueKind.Object) continue;
            count++;
            additions += Num(file, "additions");
            deletions += Num(file, "deletions");
        }
        return (count, additions, deletions);
    }

    /// <summary>
    /// What a folder looks like right now, cheaply enough to ask on every frame: its own write time and how many
    /// entries it holds. The folder's time alone is not enough — it moves when a file is added or removed, but two
    /// writes landing in the same clock tick leave it unchanged, and a filesystem with a coarse timestamp (a tmpfs, a
    /// network share, some CI runners) can miss a whole new entry that way. The count separates those cases for the
    /// price of one listing, and the listing is only ever of the top level: 204 records in changes-index, 51 chats in
    /// tasks. Without it a chat's first task could stay invisible for the whole <see cref="Rescan"/> window.
    /// </summary>
    private static string Moved(string dir, bool folders)
    {
        // asked outside a guard on purpose: a folder this user cannot read must leave the card with *something*
        // rather than throw on the frame that draws it. A sentinel that no real stamp can equal means the next
        // readable call disagrees with this one, so the cache is invalidated rather than holding this answer.
        DirectoryInfo info;
        try { info = new DirectoryInfo(dir); if (!info.Exists) return "-"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "?"; }
        try
        {
            if (!folders) return info.LastWriteTimeUtc.Ticks + "|" + info.EnumerateFiles().Count();
            // a chat's own folder moves when a task file is written inside it, so the newest of those times is what
            // says "a step was filed" — the parent's count alone would miss every task added after the chat started
            var count = 0;
            var newest = 0L;
            foreach (var sub in info.EnumerateDirectories())
            {
                count++;
                if (sub.LastWriteTimeUtc.Ticks > newest) newest = sub.LastWriteTimeUtc.Ticks;
            }
            return info.LastWriteTimeUtc.Ticks + "|" + count + "|" + newest;
        }
        // a folder being rewritten under us: the folder's own time still separates this reading from the next
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return info.LastWriteTimeUtc.Ticks + "|?"; }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}
