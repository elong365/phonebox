using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>
/// WorkBuddy's Elicitation hook is set up by hand: the shape of an Elicitation entry in the settings file has no
/// documented sample, so PhoneBox does not write one. This makes the JSON to paste into the edition's settings.json and
/// checks, read-only, whether it is there. It never writes the settings file.
/// </summary>
public static partial class WorkBuddyFormSnippet
{
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The JSON for the settings file's "hooks" object, with the command the permission hook uses on this
    /// system, for the agent's current port.</summary>
    public static string ForPort(int port) => new JsonObject
    {
        ["Elicitation"] = new JsonArray(new JsonObject
        {
            ["hooks"] = new JsonArray(new JsonObject
            {
                ["type"] = "command",
                ["command"] = ClaudeHook.HookCommand(port, WorkBuddyHook.ElicitationEndpoint, OperatingSystem.IsWindows()),
            }),
        }),
    }.ToJsonString(Readable);

    /// <summary>
    /// Looks through every edition's settings file for a hook that posts to PhoneBox's Elicitation endpoint and answers
    /// for the best one: one edition's old or broken file does not hide the other's working hook. Found is null when
    /// there is none and a file could not be read.
    /// </summary>
    public static SnippetCheck Check(int currentPort, IEnumerable<string> paths)
    {
        SnippetCheck? best = null;
        var unread = false;
        foreach (var path in paths)
        {
            try
            {
                var root = JsonNode.Parse(SharedFile.ReadAllText(path),
                    documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (root is not JsonObject obj || obj["hooks"] is not JsonObject hooks || hooks["Elicitation"] is not JsonArray groups) continue;
                foreach (var hook in groups.OfType<JsonObject>().SelectMany(g => g["hooks"] is JsonArray hs ? hs.OfType<JsonObject>() : []))
                {
                    if (Text(hook["command"]) is not { } command || PostsTo().Match(command) is not { Success: true } url) continue;
                    var found = new SnippetCheck(true, url.Groups[1].Value == currentPort.ToString(), hook["type"] is null || Text(hook["type"]) == "command");
                    if (best is null || Rank(found) > Rank(best)) best = found;
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { } // that edition is not here
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException) { unread = true; }
        }
        return best ?? new SnippetCheck(unread ? null : false, null, null);
    }

    private static int Rank(SnippetCheck c) => (c.ShapeOk == true ? 2 : 0) + (c.PortMatches == true ? 1 : 0);

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    [GeneratedRegex(@"(?<![\w/])http://127\.0\.0\.1:(\d+)/api/hooks/workbuddy/elicitation(?=[\s""']|$)")]
    private static partial Regex PostsTo();

    /// <summary>Found: a hook for PhoneBox is there. PortMatches: it posts to the agent's current port. ShapeOk: it is a
    /// command hook. The last two are null when there is none.</summary>
    public sealed record SnippetCheck(bool? Found, bool? PortMatches, bool? ShapeOk);
}
