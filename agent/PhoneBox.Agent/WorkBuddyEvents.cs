using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// Turns WorkBuddy session state changes into phone notifications. The monitor calls
/// <see cref="Watch"/> after each published read; the previous states are kept here, so a
/// busy turn that ends is told about exactly once — the way the phone's own finish toast
/// (main.js notifyTransitions) already reads the same rows: only a chat that <em>was</em> busy
/// and then reached a terminal state is a finish. The first scan after a start (or after the
/// switch was turned on) only seeds: sessions already in that snapshot were mid-flight before
/// the agent could watch, so telling about them would flood the phone with every old failure
/// at once. A chat whose row never says busy (a transcript row that is completed on first
/// sight) has had no turn watched, and no notification invents one.
///
/// Only the phone's own notification channel is used (PushStore.Emit("notify", …)) — no
/// request leaves the machine, ever. The text carries the workspace display name only (the
/// UntitledName, never a chat title — ShareSessionTitles does not govern this channel: no
/// title is read for it at all), so the notification names nothing the user did not name.
///
/// Both switches are off by default and nothing is read for the events but the already
/// published rows: off, the class is a no-op. A failed chat wakes the phone; a completed or
/// stopped one is a quiet note; busy and unknown say nothing.
/// </summary>
public static class WorkBuddyEvents
{
    /// <summary>Two notifications for the same session and state collapse within this window,
    /// so a chat flickering between states (a missed read answered by the next tick) cannot
    /// spam the phone. It is a debounce, not the transition itself.</summary>
    internal static long DebounceMs = 60_000;

    private sealed record Seen(string Status, long At);
    // last state seen per session id, and — keyed by session and state — when its
    // notification last went out. An entry survives a tick in which the session's
    // file is missed (the file can be replaced mid-read), so a lost tick cannot
    // replay the same notification.
    private static readonly Dictionary<string, Seen> Last = new(StringComparer.Ordinal);
    private static readonly Dictionary<(string Session, string Status), long> LastNotified = new();
    private static bool _seeded;
    private static readonly object Gate = new();

    /// <summary>For tests: forget every session, as a fresh start does.</summary>
    internal static void Reset()
    {
        lock (Gate) { Last.Clear(); LastNotified.Clear(); _seeded = false; }
    }

    /// <summary>
    /// Tells about the chats that went from busy to a terminal state since the last
    /// watch, once per session and state within the window. Returns the number of
    /// events emitted (for tests). Rows are the already published ones — nothing new
    /// is read here, and with both switches off nothing is told at all.
    /// </summary>
    public static int Watch(IReadOnlyList<AgentSession> current, WorkBuddyConfig config, PushStore push, long nowMs)
    {
        // the telling switches need the rows switch too: no rows shared, nothing to tell about
        if (!(config.Sessions && (config.NotifyFinished || config.NotifyFailed))) return 0;
        var emitted = 0;
        var told = new List<AgentSession>();
        lock (Gate)
        {
            var seed = !_seeded;
            _seeded = true;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in current.Where(s => s.Tool == "workbuddy"))
            {
                seen.Add(s.Id);
                var before = Last.TryGetValue(s.Id, out var seenBefore) ? seenBefore.Status : null;
                Last[s.Id] = new Seen(s.Status, nowMs);
                // the edge only: a chat that was busy and now reached a terminal state.
                // A first sighting (seed, or a row that appeared already finished) has no
                // watched beginning — no notification invents a turn for it.
                if (seed || before is null || before != "busy") continue;
                // a state a flicker already told within the window stays quiet
                if (LastNotified.TryGetValue((s.Id, s.Status), out var at) && nowMs - at < DebounceMs) continue;
                var worth = s.Status switch
                {
                    "completed" or "stopped" => config.NotifyFinished,
                    "failed" => config.NotifyFailed,
                    _ => false,
                };
                if (!worth) continue;
                LastNotified[(s.Id, s.Status)] = nowMs;
                told.Add(s);
                // a row with no display name of its own (a workspace never named
                // whose transcript folder has no slug) would fall back to the
                // chat's title-bearing fields when told, so it is counted but
                // not emitted below: the notification names nothing the user
                // did not name — not even once
            }
            // a session whose file is gone has ended for good: forget its state, so a
            // later chat reusing its id tells its own first transition again. The
            // notification entries stay until their window is up — the file can come
            // back the next tick after a missed read.
            foreach (var gone in Last.Keys.Where(id => !seen.Contains(id)).ToList()) Last.Remove(gone);
            foreach (var old in LastNotified.Where(kv => nowMs - kv.Value >= DebounceMs).Select(kv => kv.Key).ToList()) LastNotified.Remove(old);
        }
        // emitted outside the lock: PushStore.Emit raises an event, and no
        // subscriber is ever answered from inside the gate
        foreach (var s in told)
            if (!string.IsNullOrWhiteSpace(s.UntitledName))
            {
                Emit(push, s, nowMs);
                emitted++;
            }
        return emitted;
    }

    private static void Emit(PushStore push, AgentSession s, long nowMs)
    {
        // The text is the i18n key, not English prose: the phone's dictionary fills it
        // in (wbEvents.*), so the notification speaks the user's language. A phone
        // without the key shows the key — never a wrong fact. The workspace name
        // (UntitledName, which every WorkBuddy row carries) rides as the argument:
        // no chat title is read for the events, shared or not.
        var (level, wake, key) = s.Status switch
        {
            "failed" => ("error", true, "wbEvents.failed"),
            "stopped" => ("ok", false, "wbEvents.stopped"),
            _ => ("ok", false, "wbEvents.completed"),
        };
        push.Emit("notify", JsonSerializer.SerializeToElement(new
        {
            title = "WorkBuddy",
            // the caller checked the name is not blank: only the workspace's
            // display name rides here, never a title-bearing field
            text = $"{key}|{s.UntitledName}",
            level,
            wake,
            at = nowMs,
        }));
    }
}
