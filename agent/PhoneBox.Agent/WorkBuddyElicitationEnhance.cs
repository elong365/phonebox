using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// Elicitation enhancements for FR-07: quick replies, form templates and draft recovery.
/// All data lives under the PhoneBox config directory, never under ~/.workbuddy.
/// Every feature is off by default and gated by its own switch.
/// </summary>
internal static class WorkBuddyElicitationEnhance
{
    // ── Quick Replies ──────────────────────────────────────────────────

    /// <summary>
    /// Per-workspace quick replies: short texts the phone can pick from when
    /// answering an elicitation form. Stored in the PhoneBox config directory.
    /// </summary>
    internal static IReadOnlyList<string> QuickReplies(string? project, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(project)) return [];
        var file = QuickReplyFile(homeDir);
        var map = ReadQuickReplies(file);
        return map.TryGetValue(project, out var replies) && replies.Count > 0 ? replies : [];
    }

    /// <summary>
    /// Add a quick reply for a workspace. Creates the file if it does not exist.
    /// </summary>
    internal static void AddQuickReply(string project, string reply, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(project) || string.IsNullOrWhiteSpace(reply)) return;
        var file = QuickReplyFile(homeDir);
        var map = ReadQuickReplies(file);
        if (!map.TryGetValue(project, out var list)) map[project] = list = [];
        if (!list.Contains(reply, StringComparer.Ordinal)) list.Add(reply);
        WriteQuickReplies(file, map);
    }

    /// <summary>
    /// Remove a quick reply from a workspace.
    /// </summary>
    internal static void RemoveQuickReply(string project, string reply, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(project) || string.IsNullOrWhiteSpace(reply)) return;
        var file = QuickReplyFile(homeDir);
        var map = ReadQuickReplies(file);
        if (map.TryGetValue(project, out var list)) list.Remove(reply);
        WriteQuickReplies(file, map);
    }

    private static string QuickReplyFile(string? homeDir)
    {
        var dir = homeDir ?? AppPaths.ConfigDir;
        return Path.Combine(dir, "workbuddy-quick-replies.json");
    }

    private static Dictionary<string, List<string>> ReadQuickReplies(string file)
    {
        try
        {
            if (!File.Exists(file)) return [];
            using var doc = JsonDocument.Parse(SharedFile.ReadAllText(file));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var ws in doc.RootElement.EnumerateObject())
            {
                if (ws.Value.ValueKind != JsonValueKind.Array) continue;
                var replies = new List<string>();
                foreach (var item in ws.Value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s)
                        replies.Add(s);
                }
                if (replies.Count > 0) map[ws.Name] = replies;
            }
            return map;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private static void WriteQuickReplies(string file, Dictionary<string, List<string>> map)
    {
        try
        {
            var dir = Path.GetDirectoryName(file);
            if (dir is { Length: > 0 }) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(map, ConfigStore.WriteOpts);
            File.WriteAllText(file, json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ── Form Templates ────────────────────────────────────────────────

    /// <summary>
    /// A saved answer template: when an elicitation question matches
    /// <see cref="Question"/>, the <see cref="Answer"/> is offered as a choice.
    /// </summary>
    internal sealed record FormTemplate(string Question, string Answer);

    /// <summary>
    /// Find a template whose question text is contained in the incoming question.
    /// Returns the first match, or null. Templates are checked in order so the
    /// most specific one should be saved first.
    /// </summary>
    internal static string? MatchTemplate(string question, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(question)) return null;
        var templates = ReadTemplates(TemplateFile(homeDir));
        foreach (var t in templates)
        {
            if (question.Contains(t.Question, StringComparison.OrdinalIgnoreCase))
                return t.Answer;
        }
        return null;
    }

    /// <summary>Save a template. Duplicate questions are replaced.</summary>
    internal static void SaveTemplate(string question, string answer, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(question) || string.IsNullOrWhiteSpace(answer)) return;
        var file = TemplateFile(homeDir);
        var templates = ReadTemplates(file);
        templates.RemoveAll(t => t.Question.Equals(question, StringComparison.OrdinalIgnoreCase));
        templates.Insert(0, new FormTemplate(question, answer));
        WriteTemplates(file, templates);
    }

    /// <summary>Remove a template by question text.</summary>
    internal static void RemoveTemplate(string question, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(question)) return;
        var file = TemplateFile(homeDir);
        var templates = ReadTemplates(file);
        templates.RemoveAll(t => t.Question.Equals(question, StringComparison.OrdinalIgnoreCase));
        WriteTemplates(file, templates);
    }

    /// <summary>All saved templates.</summary>
    internal static List<FormTemplate> AllTemplates(string? homeDir = null) =>
        ReadTemplates(TemplateFile(homeDir));

    private static string TemplateFile(string? homeDir)
    {
        var dir = homeDir ?? AppPaths.ConfigDir;
        return Path.Combine(dir, "workbuddy-form-templates.json");
    }

    private static List<FormTemplate> ReadTemplates(string file)
    {
        try
        {
            if (!File.Exists(file)) return [];
            using var doc = JsonDocument.Parse(SharedFile.ReadAllText(file));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("templates", out var arr)
                || arr.ValueKind != JsonValueKind.Array) return [];
            var list = new List<FormTemplate>();
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var q = Str(item, "question");
                var a = Str(item, "answer");
                if (q is { Length: > 0 } && a is { Length: > 0 })
                    list.Add(new FormTemplate(q, a));
            }
            return list;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private static void WriteTemplates(string file, List<FormTemplate> templates)
    {
        try
        {
            var dir = Path.GetDirectoryName(file);
            if (dir is { Length: > 0 }) Directory.CreateDirectory(dir);
            var arr = templates.Select(t => new { question = t.Question, answer = t.Answer });
            var json = JsonSerializer.Serialize(new { templates = arr }, ConfigStore.WriteOpts);
            File.WriteAllText(file, json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ── Drafts (progress saving) ──────────────────────────────────────

    /// <summary>
    /// A draft key identifies a form by its session id and question text.
    /// When a card expires without an answer, the draft is saved so the phone
    /// can show "Resume" the next time the same form appears.
    /// </summary>
    internal static string DraftKey(string sessionId, string question)
    {
        // a hash of the question keeps the file small and the question text
        // out of the draft file name; the session id keeps drafts scoped to
        // the chat that asked them
        var hash = string.IsNullOrWhiteSpace(question) ? "" : Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(question)))[..16];
        return (string.IsNullOrWhiteSpace(sessionId) ? "" : sessionId) + "|" + hash;
    }

    /// <summary>Save a draft: the answer the phone had started to type.</summary>
    internal static void SaveDraft(string sessionId, string question, string answer, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(answer)) return;
        var file = DraftFile(homeDir);
        var drafts = ReadDrafts(file);
        drafts[DraftKey(sessionId, question)] = answer;
        WriteDrafts(file, drafts);
    }

    /// <summary>Read a saved draft, or null when there is none.</summary>
    internal static string? ReadDraft(string sessionId, string question, string? homeDir = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId) && string.IsNullOrWhiteSpace(question)) return null;
        var file = DraftFile(homeDir);
        var drafts = ReadDrafts(file);
        return drafts.TryGetValue(DraftKey(sessionId, question), out var answer) ? answer : null;
    }

    /// <summary>Remove a draft after it has been used.</summary>
    internal static void ClearDraft(string sessionId, string question, string? homeDir = null)
    {
        var file = DraftFile(homeDir);
        var drafts = ReadDrafts(file);
        drafts.Remove(DraftKey(sessionId, question));
        WriteDrafts(file, drafts);
    }

    private static string DraftFile(string? homeDir)
    {
        var dir = homeDir ?? AppPaths.ConfigDir;
        return Path.Combine(dir, "workbuddy-drafts.json");
    }

    private static Dictionary<string, string> ReadDrafts(string file)
    {
        try
        {
            if (!File.Exists(file)) return [];
            using var doc = JsonDocument.Parse(SharedFile.ReadAllText(file));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in doc.RootElement.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.String && entry.Value.GetString() is { Length: > 0 } s)
                    map[entry.Name] = s;
            }
            return map;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private static void WriteDrafts(string file, Dictionary<string, string> drafts)
    {
        try
        {
            var dir = Path.GetDirectoryName(file);
            if (dir is { Length: > 0 }) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(drafts, ConfigStore.WriteOpts);
            File.WriteAllText(file, json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
