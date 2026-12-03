using System.Text.Json;
using System.Text.Json.Nodes;

namespace PhoneBox.Agent;

/// <summary>
/// "Always allow" for WorkBuddy's approval cards: the phone's answer is remembered per workspace and
/// tool (<c>~/.workbuddy/phonebox-always.json</c>), and the next request that matches is allowed
/// without a card at all. Decided on the agent, never on the phone; the audit trail is the agent's own
/// log, which stays on this computer. High-risk tools are never remembered and never auto-allowed
/// (see ClaudeHook.IsHighRisk): those always ask again.
/// </summary>
public static class WorkBuddyAlways
{
    private const int MaxEntries = 256;

    private sealed record Entry(long AllowedAt, string Tool);

    private static readonly object Gate = new();
    private static string _stamp = "";
    private static string? _cachedFile;
    private static Dictionary<string, Entry> _entries = [];

    /// <summary>Whether this workspace + tool was allowed always before. Same spelling counts as the
    /// same path (lowercase, forward slashes, no trailing one), like WorkBuddyNames.Normalize.</summary>
    public static bool IsAlways(string cwd, string tool, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(cwd) || string.IsNullOrWhiteSpace(tool)) return false;
        var file = StorePath(homeDir);
        if (file is null) return false;
        var key = Key(cwd, tool);
        lock (Gate)
        {
            Load(file);
            return _entries.ContainsKey(key);
        }
    }

    /// <summary>Remembers the workspace + tool the phone allowed always, for the next request.</summary>
    public static void Remember(string cwd, string tool, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(cwd) || string.IsNullOrWhiteSpace(tool)) return;
        var file = StorePath(homeDir);
        if (file is null) return;
        var key = Key(cwd, tool);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (Gate)
        {
            Load(file);
            _entries[key] = new Entry(now, tool);
            while (_entries.Count > MaxEntries)
            {
                var oldest = _entries.MinBy(e => e.Value.AllowedAt).Key;
                _entries.Remove(oldest);
            }
            Write(file);
        }
    }

    /// <summary>Everything remembered, for an audit view. The tool names and times only; the paths'
    /// shapes stay as they were stored (see Normalize).</summary>
    public static IReadOnlyList<(string Workspace, string Tool, long AllowedAt)> All(string? homeDir = null)
    {
        var file = StorePath(homeDir);
        if (file is null) return [];
        lock (Gate)
        {
            Load(file);
            return _entries.Select(e => (Workspace: e.Key.Split('|')[0], Tool: e.Value.Tool, AllowedAt: e.Value.AllowedAt)).ToList();
        }
    }

    // the stamp cache like WorkBuddyNames.Load: the hook runs on every permission request, so the
    // file is re-read only when it actually changed. Read under the gate; a Remember writes through
    // the cache so the next IsAlways answers from memory.
    private static void Load(string file)
    {
        var info = new FileInfo(file);
        var stamp = info.Exists ? info.LastWriteTimeUtc.Ticks + "|" + info.Length : "-";
        if (stamp == _stamp && file == _cachedFile) return;
        _entries = Read(file, out var settled);
        if (!settled) return;
        _cachedFile = file;
        _stamp = stamp;
    }

    private static Dictionary<string, Entry> Read(string file, out bool settled)
    {
        settled = true;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];
            var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
            foreach (var e in doc.RootElement.EnumerateObject())
            {
                if (e.Value.ValueKind != JsonValueKind.Object
                    || Str(e.Value, "tool") is not { Length: > 0 } tool
                    || e.Value.TryGetProperty("allowedAt", out var at) is false
                    || at.ValueKind != JsonValueKind.Number || !at.TryGetInt64(out var ts)) continue;
                entries[e.Name] = new Entry(ts, tool);
            }
            return entries;
        }
        // no file yet is the ordinary case: nothing remembered, and a definite answer
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return []; }
        // a broken file is a definite answer too — read as empty — and is replaced by the next Remember
        catch { return []; }
    }

    private static void Write(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var obj = new JsonObject();
            foreach (var (key, e) in _entries)
                obj[key] = new JsonObject { ["allowedAt"] = e.AllowedAt, ["tool"] = e.Tool };
            File.WriteAllText(file, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            var info = new FileInfo(file);
            _cachedFile = file;
            _stamp = info.Exists ? info.LastWriteTimeUtc.Ticks + "|" + info.Length : "-";
        }
        // a write that fails (no home, a locked file) leaves the answer in memory only: this
        // Remember still holds for the session, and the next one tries the file again
        catch
        {
            // keep the entries as they are
        }
    }

    private static string? StorePath(string? homeDir)
    {
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length == 0 ? null : System.IO.Path.Combine(home, ".workbuddy", "phonebox-always.json");
    }

    /// <summary>The key one request matches by: the workspace's normalized path and the tool name.</summary>
    internal static string Key(string cwd, string tool) => WorkBuddyNames.Normalize(cwd) + "|" + tool;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
