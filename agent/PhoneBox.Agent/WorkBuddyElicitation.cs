using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// WorkBuddy's Elicitation hook: a form or question the chat puts up while its user is away, which
/// otherwise just hangs the chat as "waiting" on the phone's session row. When the switches are on,
/// the question text and the option labels are all that leaves this computer — no conversation
/// context, no prompt text, no option values (a value can carry a path) and no descriptions. The
/// hook's input shape has no documented sample, so the extraction is best-effort and defensive:
/// anything this does not recognize answers with no output at all, and WorkBuddy goes on to its own
/// form as if no hook were installed — an unanswered card can never wedge the agent. The output
/// shape is a guess too ({"elicit":{"action":"accept","content":…}}), called out in the PR notes for
/// one check against a real WorkBuddy build. The typed answer goes back but is never logged; the
/// question and the labels land in the approval card the phone already sees.
/// </summary>
internal static class WorkBuddyElicitation
{
    /// <summary>Tighter caps than Claude's question cards: the text is written by another program and
    /// is only for a glance on the phone. A cut label still works — the label is the answer, and
    /// WorkBuddy's form is matched on it.</summary>
    internal const int MaxQuestion = 300, MaxLabel = 80, MaxOptions = 6;

    internal static async Task<object?> HandleAsync(JsonElement input, ConfigStore cfg, ApprovalStore approvals,
        SessionMonitor sessions, CancellationToken aborted)
    {
        // Off, or nothing recognizable: no output at all, so WorkBuddy's own form carries on. The
        // switches are read again once the answer is in, the way Claude's are.
        if (input.ValueKind != JsonValueKind.Object)
        {
            approvals.Skipped("WorkBuddy", "the elicitation input is not a JSON object, so the form is left to WorkBuddy");
            return null;
        }
        var w = cfg.Get().WorkBuddy;
        if (!w.PhoneApprovals || !w.AnswerElicitations) return null; // off: no card, no wait, no log line
        // the same per-widget gate the permission hook goes through: a card may only be
        // offered while an enabled page's sessions widget allows WorkBuddy approvals, and
        // the gate is checked again before an answer is accepted — a widget disabled
        // while the card waited drops the answer (the card on the phone is a guard
        // rail; the checks here are the security ones)
        if (!WorkBuddyHook.Allowed(cfg.Get()))
        {
            approvals.Skipped("WorkBuddy", "No enabled AI sessions widget allows WorkBuddy phone approvals");
            return null;
        }
        if (w.OnlyWhenAway && Idle.Seconds() < 60)
        { approvals.Skipped("WorkBuddy", "the computer is in use (Only when I am away)"); return null; }
        // the question text: the first candidate key that carries one. None → not a shape this reads.
        if (Question(input) is not { Length: > 0 } question)
        {
            approvals.Skipped("WorkBuddy", "the elicitation carries no question text this reads, so the form is left to WorkBuddy");
            return null;
        }
        var choices = Choices(input, out var listed);
        if (choices is null || (listed && choices.Count == 0))
        {
            approvals.Skipped("WorkBuddy", "the elicitation's choices are not a list this reads, so the form is left to WorkBuddy");
            return null;
        }
        // a form without its own choices still takes a typed answer; with choices, a typed answer
        // only when the form asked for one
        var typed = !listed || IsTrue(input, "input") || IsTrue(input, "custom") || IsTrue(input, "freeText");

        question = question.Length > MaxQuestion ? question[..(MaxQuestion - 1)] + "…" : question;
        // the cwd and the session id stay on this computer: they name the user's home
        // folder and the chat, and the card is about the question, not about where it
        // was asked. The project is the workspace's own display name (a name the user
        // gave, already phone-visible on the sessions rows), or nothing.
        var sessionId = Str(input, "session_id") ?? Str(input, "sessionId") ?? Str(input, "conversationId") ?? "";
        var project = sessions.Snapshot().FirstOrDefault(s => s.Id == "workbuddy:" + sessionId)?.Name ?? "";
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var a = new Approval(ApprovalStore.NewId(), "WorkBuddy", sessionId, project,
            "", "WorkBuddy has a question", question, null,
            now, now + Math.Clamp(w.TimeoutSec, 10, 3600) * 1000L, "question",
            Options: choices.Count > 0 ? choices.ToArray() : null, Custom: typed);
        // no phone, or no answer in time: null, and WorkBuddy's own form takes over
        var answer = await approvals.AskAsync(a, aborted);
        if (answer is null) return null;
        var after = cfg.Get().WorkBuddy;
        if (!after.PhoneApprovals || !after.AnswerElicitations || !WorkBuddyHook.Allowed(cfg.Get()))
        {
            approvals.Skipped("WorkBuddy", "a switch for answers on the phone was turned off while the card waited; the answer is dropped");
            return null;
        }
        // The assumed answer shape (there is no documented sample): accept, with the answer as content.
        // The answer is a picked label or the typed text; a value never leaves here.
        return new { elicit = new { action = "accept", content = answer } };
    }

    /// <summary>The question text, from the first candidate key that carries a non-empty string.</summary>
    private static string? Question(JsonElement input)
    {
        foreach (var name in new[] { "message", "question", "prompt", "text" })
            if (Str(input, name) is { Length: > 0 } s) return s;
        return null;
    }

    /// <summary>
    /// The choices a card can offer: the first candidate key (options | choices | buttons) that the
    /// input carries. Null when it is there but not a readable list (unknown shape); an empty list
    /// when no candidate key exists at all, i.e. a form that only takes typed text. Each entry is a
    /// string or an object whose label | value | name is a string; entries this cannot read are
    /// skipped, labels are capped (<see cref="MaxLabel"/>) and duplicates dropped, and at most
    /// <see cref="MaxOptions"/> go out. Only labels are kept — an object's value is never read.
    /// </summary>
    private static List<ApprovalOption>? Choices(JsonElement input, out bool listed)
    {
        listed = false;
        foreach (var name in new[] { "options", "choices", "buttons" })
        {
            if (!input.TryGetProperty(name, out var v)) continue;
            listed = true;
            if (v.ValueKind != JsonValueKind.Array) return null;
            var options = new List<ApprovalOption>();
            foreach (var o in v.EnumerateArray())
            {
                // only a display label may travel: an object's value is never read
                // (a value can carry a path or a private id), and an entry with no
                // label of its own is skipped entirely — a card with no readable
                // choice falls back to WorkBuddy's own form
                var label = o.ValueKind == JsonValueKind.String ? o.GetString()
                    : o.ValueKind == JsonValueKind.Object ? Str(o, "label") ?? Str(o, "name") : null;
                if (label is not { Length: > 0 }) continue;
                // the ellipsis counts against the cap (301 would break the
                // stated limit), and two labels that become the same string
                // once cut cannot both be picked on the card — that form is
                // not one this handler can show, so no output and WorkBuddy's
                // own form carries on rather than silently dropping a choice
                if (label.Length > MaxLabel) label = label[..(MaxLabel - 1)] + "…";
                if (options.Any(x => x.Value == label)) return [];
                options.Add(new ApprovalOption(label, label, null));
                if (options.Count >= MaxOptions) break;
            }
            return options;
        }
        return [];
    }

    private static bool IsTrue(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;
}
