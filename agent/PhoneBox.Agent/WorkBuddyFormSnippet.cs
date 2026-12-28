using System.Text.Json.Nodes;

namespace PhoneBox.Agent;

/// <summary>
/// WorkBuddy's Elicitation hook is set up by hand — the shape of an Elicitation entry in the
/// settings file has no documented sample, so PhoneBox does not write one. This type generates
/// the JSON snippet the user pastes into the edition's settings.json, and checks, read-only,
/// whether a pasted snippet is in place: found, on the agent's current port, and of a shape
/// PhoneBox reads. It never writes the settings file.
/// </summary>
public static class WorkBuddyFormSnippet
{
    /// <summary>The JSON text to paste into the settings file's "hooks" object, for the agent's
    /// current port. The command is the same curl the permission hook uses, pointed at the
    /// Elicitation endpoint.</summary>
    public static string ForPort(int port) => JsonNode.Parse(
        $$"""
        {
          "Elicitation": [
            {
              "hooks": [
                {
                  "type": "command",
                  "command": "curl -s --noproxy 127.0.0.1 --max-time 3600 -X POST http://127.0.0.1:{{port}}/api/hooks/workbuddy/elicitation -H \"Content-Type: application/json\" --data-binary \"@-\""
                }
              ]
            }
          ]
        }
        """)?.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) ?? "";

    /// <summary>
    /// Whether an Elicitation hook is in place in any edition's settings file, and whether it
    /// posts to the agent's current port and has the shape PhoneBox reads (a command hook under
    /// the event name "Elicitation"). Each answer is null when it cannot be determined — the
    /// file is missing or unreadable — so the phone never sees a false "on" or "off".
    /// </summary>
    public static SnippetCheck Check(int currentPort, IEnumerable<string> paths)
    {
        var anyRead = false;
        foreach (var path in paths)
        {
            try
            {
                if (!File.Exists(path)) continue;
                var root = JsonNode.Parse(SharedFile.ReadAllText(path));
                if (root is not JsonObject obj || obj["hooks"] is not JsonObject hooks) continue;
                anyRead = true;
                if (hooks["Elicitation"] is not JsonArray groups) continue;
                foreach (var group in groups)
                {
                    if (group is not JsonObject go || go["hooks"] is not JsonArray hs) continue;
                    foreach (var h in hs)
                    {
                        if (h is not JsonObject ho) continue;
                        var command = ho["command"] is JsonValue cv && cv.TryGetValue<string>(out var cmd) ? cmd : null;
                        if (command is null) continue;
                        anyRead = true;
                        var portMatches = command.Contains($"127.0.0.1:{currentPort}", StringComparison.Ordinal);
                        var shapeOk = ho["type"] is null || ho["type"]!.GetValue<string>() == "command";
                        return new SnippetCheck(Found: true, PortMatches: portMatches, ShapeOk: shapeOk);
                    }
                }
            }
            catch { return new SnippetCheck(Found: null, PortMatches: null, ShapeOk: null); }
        }
        return new SnippetCheck(Found: anyRead ? false : null, PortMatches: null, ShapeOk: null);
    }

    /// <summary>The read-only answers of <see cref="Check"/>: found (a hook entry is in place),
    /// portMatches (its command posts to the agent's current port), shapeOk (it is a command
    /// hook, the shape PhoneBox reads). Each is null when it cannot be determined.</summary>
    public sealed record SnippetCheck(bool? Found, bool? PortMatches, bool? ShapeOk);
}
