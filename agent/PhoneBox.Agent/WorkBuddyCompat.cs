using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// The version-compatibility layer's entry point: reads WorkBuddy's own files through the
/// schema version that <see cref="WorkBuddyVersion"/> detected, so a caller always gets data
/// in a known shape regardless of which WorkBuddy version wrote it. Every method is read-only,
/// returns null when the file is missing, unreadable or from an unknown schema version (fail-loud),
/// and never throws — the same stance as <see cref="WorkBuddyDb"/> and <see cref="WorkBuddyVersion"/>.
/// </summary>
internal static class WorkBuddyCompat
{
    /// <summary>
    /// Read the display-name map that <see cref="WorkBuddySessionNames"/> writes.
    /// Returns a dictionary of workspace id → display name, or null when the file is
    /// missing, unreadable, or from a schema version this layer does not know.
    /// </summary>
    internal static IReadOnlyDictionary<string, string>? ReadDisplayNames(
        string? homeDir = null, WorkBuddyEdition? edition = null)
    {
        var probe = WorkBuddyVersion.Probe(homeDir, edition);
        if (!probe.Schemas.TryGetValue("workbuddy.display-names", out var version))
            return null;

        edition ??= WorkBuddyEdition.Cn;
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return null;
        var root = Path.Combine(home, edition.Folder);
        var path = Path.Combine(root, "workspace-display-names.json");

        return version switch
        {
            1 => ReadV1DisplayNames(path),
            _ => null,   // unknown schema version: fail-loud, never guess
        };
    }

    /// <summary>Schema v1: {"version":1,"workspaces":{"id":"name",...}}</summary>
    private static IReadOnlyDictionary<string, string>? ReadV1DisplayNames(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(SharedFile.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty("workspaces", out var ws)
                || ws.ValueKind != JsonValueKind.Object)
                return null;

            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var prop in ws.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                    result[prop.Name] = prop.Value.GetString()!;
            }
            return result.AsReadOnly();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch { return null; }
    }
}
