using System.Text.Json.Nodes;

namespace PhoneBox.Agent;

/// <summary>
/// WorkBuddy's self-check card diagnostics: pure functions that answer whether the hook is
/// installed, the phone-approvals switch is on, and the agent's port matches what the hook
/// commands in the settings files point to. Each returns null when the answer cannot be
/// determined (file unreadable, missing), so the phone never sees a false "on" or "off".
/// </summary>
public static class WorkBuddyDoctor
{
    /// <summary>Whether the WorkBuddy hook is installed in any edition's settings file.</summary>
    public static bool HookInstalled() => WorkBuddyHook.Installed();

    /// <summary>Whether the phone-approvals switch is on in the current config.</summary>
    public static bool ApprovalsOn(AgentConfig cfg) => cfg.WorkBuddy.PhoneApprovals;

    /// <summary>
    /// Whether the agent's current port matches the port in at least one settings file's hook
    /// command. Returns true when a match is found, false when at least one file was read but
    /// none matched, and null when no file could be read (all missing or unparseable).
    /// </summary>
    public static bool? PortMatches(int currentPort, IEnumerable<string> paths)
    {
        var hostPort = $"127.0.0.1:{currentPort}";
        var anyRead = false;
        foreach (var path in paths)
        {
            try
            {
                if (!File.Exists(path)) continue;
                var root = JsonNode.Parse(SharedFile.ReadAllText(path));
                if (root is not JsonObject obj || obj["hooks"] is not JsonObject hooks)
                    continue;
                foreach (var hookEvent in hooks)
                {
                    if (hookEvent.Value is not JsonArray arr) continue;
                    foreach (var entry in arr)
                    {
                        foreach (var cmd in CommandsOf(entry))
                        {
                            anyRead = true;
                            if (cmd.Contains(hostPort, StringComparison.Ordinal))
                                return true;
                        }
                    }
                }
            }
            catch { return null; }
        }
        return anyRead ? false : null;
    }

    /// <summary>Collects every "command" string from a hook entry's "hooks" array.</summary>
    private static IEnumerable<string> CommandsOf(JsonNode entry)
    {
        if (entry is not JsonObject e) yield break;
        if (e["hooks"] is not JsonArray inner) yield break;
        foreach (var h in inner)
        {
            if (h is JsonObject ho && ho["command"] is JsonValue cv && cv.TryGetValue<string>(out var cmd))
                yield return cmd;
        }
    }
}
