using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// WorkBuddy answers the same PermissionRequest hook Claude Code does, but keeps its sessions in ~/.workbuddy, so
/// <see cref="SessionMonitor"/> has no live session to take a name from and the approval card would show the folder
/// name ("2026-11-16-08-55-00"). WorkBuddy stores the name you gave each workspace in
/// .workbuddy/workspace-display-names.json; reading that keeps the card on "Quarterly report" instead.
/// </summary>
public static class WorkBuddyNames
{
    private static readonly object Gate = new();
    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();
    private static string _stamp = "";
    private static string? _cachedFile;
    private static IReadOnlyDictionary<string, string> _names = Empty;

    /// <summary>The display name of a WorkBuddy workspace, or null when WorkBuddy is not installed or has no name for it.</summary>
    public static string? For(string? cwd, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(cwd)) return null;
        return Load(homeDir).TryGetValue(Normalize(cwd), out var name) && name.Length > 0 ? name : null;
    }

    /// <summary>WorkBuddy keys its map with lowercase forward slashes, so every lookup and key goes through this.</summary>
    internal static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();

    private static IReadOnlyDictionary<string, string> Load(string? homeDir)
    {
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return Empty;
        var file = Path.Combine(home, ".workbuddy", "workspace-display-names.json");
        // The hook runs on every permission request, so the file is only re-read when it actually changed. The path is
        // part of the stamp: two homes can hold files of the same age and size.
        var info = new FileInfo(file);
        var stamp = file + "|" + (info.Exists ? info.LastWriteTimeUtc.Ticks + "|" + info.Length : "-");
        lock (Gate)
        {
            if (stamp == _stamp) return _names;
            var names = Read(file, out var settled);
            // A read that failed is not a refresh: the old names stay and the next request tries again. Storing the
            // stamp here would keep the folder fallback until something happened to touch the file.
            if (!settled) return file == _cachedFile ? _names : Empty;
            _cachedFile = file;
            _stamp = stamp;
            _names = names;
            return names;
        }
    }

    private static IReadOnlyDictionary<string, string> Read(string file, out bool settled)
    {
        settled = true;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("workspaces", out var workspaces)
                || workspaces.ValueKind != JsonValueKind.Object) return Empty;
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var workspace in workspaces.EnumerateObject())
            {
                if (workspace.Value.ValueKind != JsonValueKind.Object) continue;
                var name = Str(workspace.Value, "displayName");
                if (string.IsNullOrWhiteSpace(name)) continue;
                names[Normalize(workspace.Name)] = name;
                // the entry carries the real path as well: use it in case the key is ever encoded differently
                if (Str(workspace.Value, "path") is { Length: > 0 } path) names[Normalize(path)] = name;
            }
            return names;
        }
        // No WorkBuddy, or no file yet: that is a definite answer, and the card falls back to the folder name.
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return Empty; }
        catch { settled = false; return Empty; }   // locked or half-written: try again on the next request
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>How far a WorkBuddy chat's own task list has got: completed, total, and the step running now.</summary>
/// <param name="Current">The running step's subject, or null when titles are not shared (or no step names one). The
/// count stays either way: "3/7" is a number and says nothing about what the work is.</param>
public readonly record struct WorkBuddyProgress(int Done, int Total, string? Current);

/// <summary>
/// WorkBuddy writes each chat's task list to ~/.workbuddy/tasks/&lt;sessionId&gt;/&lt;n&gt;.json, one task per file, so the
/// phone can show how far the chat got without asking WorkBuddy for anything. Only the subject and the status are
/// read: the description holds whatever the chat wrote into it — often long, sometimes private — and never leaves
/// this computer.
/// </summary>
public static class WorkBuddyTasks
{
    private const int MaxSubject = 40;

    // WorkFeed.Build runs every two seconds, and a step file is a few hundred bytes: one several times larger is some
    // other shape (or a file caught mid-write with a long description inlined) and buying a count from it is not worth
    // the parse. 256 KB is far above any real list and far below anything that could stall a frame.
    private const long MaxStepBytes = 256 * 1024;
    // A chat's list is a handful of steps; a folder holding thousands means something else is filing JSON here. The
    // cap keeps one such folder from costing every other chat's progress its turn on the two-second clock.
    private const int MaxStepFiles = 200;
    private static readonly object Gate = new();

    // The team lookup runs on every state refresh, and a team's lead session never changes; the stamp makes a
    // change on disk (a new team, an edited config) the only reason to walk ~/.workbuddy/teams again.
    private static readonly Dictionary<string, (string Stamp, Dictionary<string, string> Map)> TeamCache = new();

    /// <summary>The chat's task progress, or null when the chat has no task list or it holds no task this can read.
    /// <paramref name="titles"/> decides whether the running step's subject is carried: with it off the counts are
    /// still read and returned, because "3/7" needs the files and names nothing.</summary>
    public static WorkBuddyProgress? For(string? sessionId, string? homeDir = null, bool titles = false)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return null;
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return null;
        // most chats never write a list at all: a missing folder is the ordinary answer here, not a failure
        if (TaskDir(home, sessionId) is not { } dir) return null;

        string[] files;
        // a folder removed between the check and the listing is that same "no list yet", not an error for the caller
        try { files = Directory.GetFiles(dir, "*.json"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { return null; }
        // Sorted before the cap is applied: GetFiles returns them in whatever order the file system hands them over,
        // so an unsorted truncation would count a different 200 on every frame and the row's "3/7" would jitter.
        Array.Sort(files, StringComparer.Ordinal);

        var done = 0;
        var total = 0;
        string? current = null;
        var currentAt = long.MinValue;
        var seen = 0;
        foreach (var file in files)
        {
            if (++seen > MaxStepFiles) break;
            // the size is the cap on what gets parsed: a file over it is skipped unread rather than counted wrong
            if (!Within(file, MaxStepBytes)) continue;
            // one half-written or locked file must not cost the phone the rest of the list
            JsonDocument doc;
            try { doc = JsonDocument.Parse(File.ReadAllText(file)); }
            catch { continue; }
            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                var status = Str(doc.RootElement, "status");
                // a word outside the three known states describes nothing on its own, so the task is left out
                // rather than counted under a state it may not be in
                if (status is not ("pending" or "in_progress" or "completed")) continue;
                total++;
                if (status == "completed") done++;
                // a list can hold more than one step in progress, and the file order says nothing; the one touched
                // last is the step the chat is on now, and a step with no subject leaves nothing to name. The subject
                // is still parsed with titles off — the file is already in memory and its value picks the step — but
                // it never leaves here.
                else if (status == "in_progress" && Str(doc.RootElement, "subject") is { Length: > 0 } subject
                    && Num(doc.RootElement, "updatedAt") is var at && at > currentAt)
                {
                    currentAt = at;
                    if (titles) current = Clip(subject);
                }
            }
        }
        // an empty list is not "0 of 0 done": there is no denominator the phone could draw, so say nothing instead
        return total == 0 ? null : new WorkBuddyProgress(done, total, current);
    }

    /// <summary>False when the file is missing, unreadable, or bigger than <paramref name="max"/>. The length is read
    /// from the file system, not from the file: this decides whether to open it at all.</summary>
    private static bool Within(string file, long max)
    {
        try { var info = new FileInfo(file); return info.Exists && info.Length <= max; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string? Clip(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return null;
        return subject.Length > MaxSubject ? subject[..MaxSubject] + "…" : subject;
    }

    /// <summary>
    /// The folder holding this chat's tasks, or null when it has no list. A chat that runs as a team is filed under
    /// the team's name rather than its own session id, so looking only by session id would leave every team chat —
    /// the case that most needs a progress line — blank. The session id wins when both exist: it is the chat's own
    /// list, and a team name is shared by every chat that ever ran in that team.
    /// </summary>
    private static string? TaskDir(string home, string sessionId)
    {
        // the id comes from a status file and becomes a path segment here: an id that could climb out of
        // ~/.workbuddy/tasks is refused rather than cleaned up, because a "fixed up" id would list someone else's
        // tasks as this chat's. The team name below needs no check: it is a folder name the enumeration just returned.
        if (sessionId.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 || sessionId.Contains("..")) return null;
        var own = Path.Combine(home, ".workbuddy", "tasks", sessionId);
        if (Directory.Exists(own)) return own;
        if (!Teams(home).TryGetValue(sessionId, out var team)) return null;
        var shared = Path.Combine(home, ".workbuddy", "tasks", team);
        return Directory.Exists(shared) ? shared : null;
    }

    /// <summary>Which team each lead session belongs to, read from ~/.workbuddy/teams/&lt;name&gt;/config.json.</summary>
    private static Dictionary<string, string> Teams(string home)
    {
        var root = Path.Combine(home, ".workbuddy", "teams");
        // never having made a team is the ordinary case, and it has to cost one stat rather than a folder walk
        var stamp = Stamp(root);
        lock (Gate)
        {
            if (TeamCache.TryGetValue(home, out var hit) && hit.Stamp == stamp) return hit.Map;
            var map = ReadTeams(root, out var settled);
            // A config that was locked or half-written leaves its team out of this read. The folder's own stamp does
            // not move when a lock clears, so a cache entry written now would keep the chat without its tasks until
            // something unrelated touched those files. An unsettled read is therefore not cached at all: the teams it
            // did read are returned for this call (a newly added team must show up even while a neighbour is broken),
            // the previous entry supplies the ones it missed, and the next call reads again and can settle.
            if (settled)
            {
                TeamCache[home] = (stamp, map);
                return map;
            }
            if (TeamCache.TryGetValue(home, out var known))
                foreach (var (lead, team) in known.Map) map.TryAdd(lead, team);
            return map;
        }
    }

    // A team an agent runs is one folder per team; a teams folder with hundreds is someone else's data or a broken
    // sync. The cap bounds one frame's walk rather than discovering which of them matter.
    private const int MaxTeamFolders = 200;

    private static Dictionary<string, string> ReadTeams(string root, out bool settled)
    {
        settled = true;
        var teams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string[] dirs;
        try { dirs = Directory.GetDirectories(root); }
        // no teams folder at all means "no team list": a definite answer, worth caching
        catch (DirectoryNotFoundException) { return teams; }
        // a folder this user cannot list right now says nothing about the teams inside it, so it is not an answer
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { settled = false; return teams; }
        // the listing is capped, not the result: the extra folders are simply not looked at this time round. Sorted
        // first so the same teams answer on every frame rather than whichever ones the file system listed first.
        Array.Sort(dirs, StringComparer.Ordinal);
        if (dirs.Length > MaxTeamFolders) Array.Resize(ref dirs, MaxTeamFolders);
        foreach (var dir in dirs)
        {
            // one unreadable team must not hide the others: a chat else keeps showing nothing because a
            // neighbouring team's config is half-written
            try
            {
                var file = Path.Combine(dir, "config.json");
                if (!File.Exists(file)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                if (Str(doc.RootElement, "leadSessionId") is not { Length: > 0 } lead) continue;
                // the folder name is what WorkBuddy named the task folder after; the config's own "name" can differ
                teams[lead] = Path.GetFileName(dir);
            }
            // a locked file, one this user cannot open, or one another program is midway through writing: the team is
            // missing from this map for a reason that can go away, so the caller must not cache the map as final
            catch { settled = false; continue; }
        }
        return teams;
    }

    /// <summary>
    /// Changes whenever the team list could have changed: the folder's own write time, plus each config's, since a
    /// file edited inside an old folder moves neither the folder nor its siblings.
    /// </summary>
    private static string Stamp(string root)
    {
        var info = new DirectoryInfo(root);
        if (!info.Exists) return "-";
        string[] dirs;
        try { dirs = Directory.GetDirectories(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return info.LastWriteTimeUtc.Ticks + "|?"; }
        var parts = new List<string>(dirs.Length + 1) { info.LastWriteTimeUtc.Ticks.ToString() };
        foreach (var dir in dirs)
        {
            var config = new FileInfo(Path.Combine(dir, "config.json"));
            parts.Add(config.Exists ? config.LastWriteTimeUtc.Ticks + "." + config.Length : "-");
        }
        return string.Join('|', parts);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>A millisecond stamp; a list written before this field existed counts as the oldest there is.</summary>
    private static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}
