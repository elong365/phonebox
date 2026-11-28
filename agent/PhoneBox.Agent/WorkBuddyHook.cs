namespace PhoneBox.Agent;

/// <summary>
/// WorkBuddy answers the same PermissionRequest hook Claude Code does — its settings file is
/// ~/.workbuddy/settings.json with the same shape, so the install/remove logic is the Claude one
/// pointed at the WorkBuddy path. The endpoint is its own one: WorkBuddy's prompts must follow
/// WorkBuddy's switches (phoneApprovals, onlyWhenAway, timeoutSec), never Claude's.
/// </summary>
public static class WorkBuddyHook
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static readonly string SettingsPath = Path.Combine(Home, ".workbuddy", "settings.json");
    public const string Endpoint = "/api/hooks/workbuddy/permission";
    internal static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(3);

    private static readonly object Gate = new();
    private static bool _cached;
    private static DateTimeOffset _readAt;
    private static string _stamp = "";
    private static bool _installed;

    internal static bool Allowed(AgentConfig cfg) =>
        cfg.WorkBuddy.PhoneApprovals &&
        cfg.Widgets(enabledPagesOnly: true).Any(w => w.Type == "sessions" && w.Bool("workBuddyApprovals") == true);

    /// <summary>
    /// Whether the hook is in ~/.workbuddy/settings.json, re-read at most once per cache interval.
    /// Every work tick asks this once per open stream client, so each one read the file again;
    /// a few seconds of caching keeps that off the disk without delaying the flag a user would notice.
    /// </summary>
    public static bool Installed() => Installed(SettingsPath);

    /// <summary>The read behind <see cref="Installed"/> for one explicit file — the form tests
    /// use, so they never depend on the developer's real ~/.workbuddy.</summary>
    internal static bool Installed(string path)
    {
        lock (Gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (_cached && now - _readAt < CacheFor) return _installed;
            // The file's own stamp refines the cache: a write (Install/Remove, or the user's own
            // edit) refreshes the answer at once, while a steady state keeps serving it.
            var stamp = Stamp(path);
            if (_cached && stamp == _stamp) { _readAt = now; return _installed; }
            _installed = ClaudeHook.Installed(path, Endpoint);
            _stamp = stamp;
            _readAt = now;
            _cached = true;
            return _installed;
        }
    }

    private static string Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? $"{info.LastWriteTimeUtc.Ticks}|{info.Length}" : "-";
        }
        catch (IOException) { return "?"; } // an unreadable stamp is not a cache hit; the next read decides
    }

    /// <summary>Tests point <see cref="Installed"/> at their own settings file; the
    /// cache is keyed on the real path, so a test clears it before the first read.</summary>
    internal static void ResetInstalledCacheForTests()
    {
        lock (Gate) { _cached = false; _stamp = ""; _installed = false; }
    }

    /// <summary>Installs or removes the hook in ~/.workbuddy/settings.json. Returns an error message, or null on success.</summary>
    public static string? Configure(bool install, int port, int timeoutSec) =>
        ClaudeHook.Configure(install, port, timeoutSec, SettingsPath, Endpoint);
}
