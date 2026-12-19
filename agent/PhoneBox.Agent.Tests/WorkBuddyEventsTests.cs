using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>The WorkBuddy state-change notifications: a busy turn that reaches its
/// end is told about once, with the telling switches off until the settings turn
/// them on, and a chat already finished on first sight is never announced.</summary>
public sealed class WorkBuddyEventsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("phonebox-wb-events-").FullName;
    private readonly ConfigStore _cfg;
    private readonly PushStore _push;
    private readonly SessionMonitor _sessions;
    private readonly long _now = 1_800_000_000_000;

    public WorkBuddyEventsTests()
    {
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(path, "{}");
        _cfg = new ConfigStore(path);
        _push = new PushStore(NullLogger<PushStore>.Instance, Path.Combine(_dir, "events.json"));
        _sessions = new SessionMonitor(NullLogger<SessionMonitor>.Instance, _cfg, _push);
        WorkBuddyEvents.Reset();
    }

    private AgentSession Row(string id, string status, string name = "Quarterly report") =>
        new(Id: id, Tool: "workbuddy", Name: name, Project: name, Status: status,
            WaitingFor: null, Since: _now, StartedAt: 0, UntitledName: name);

    /// <summary>A row whose display name never resolved: what its title-bearing
    /// fields carry is never told, so this is the privacy edge itself.</summary>
    private AgentSession UnnamedRow(string id, string status, string project) =>
        new(Id: id, Tool: "workbuddy", Name: project, Project: project, Status: status,
            WaitingFor: null, Since: _now, StartedAt: 0, UntitledName: null);

    private void Config(string workBuddy) =>
        Assert.Null(_cfg.Save("{\n  \"workBuddy\": { " + workBuddy + " }\n}"));

    private void Publish(params AgentSession[] rows) =>
        _sessions.Sessions = rows; // the internal test hook the monitor's loop uses after a read

    /// <summary>The notify texts of the events the watch told: the events ride the
    /// notify channel (PushStore.Emit), not the key-value store Snapshot reads.</summary>
    private (string? Title, string Text) Notified()
    {
        var notify = _push.Since(0).Where(e => e.Kind == "notify" && e.Data is not null)
            .Select(e => e.Data!.Value).ToList();
        foreach (var d in notify)
        {
            var title = d.TryGetProperty("title", out var t) ? t.GetString() : null;
            var text = d.TryGetProperty("text", out var x) ? x.GetString() ?? "" : "";
            if (text.Contains("wbEvents.", StringComparison.Ordinal)) return (title, text);
        }
        return (null, "");
    }

    [Fact]
    public void OffByDefaultNothingIsToldOrEmitted()
    {
        Publish(Row("wb:1", "busy"));
        Publish(Row("wb:1", "completed"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now));
        Assert.True(Notified().Text.Length == 0);
    }

    [Fact]
    public void ABusyTurnThatCompletesIsToldOnce()
    {
        Config("\"sessions\":true,\"notifyFinished\":true");
        Publish(Row("wb:1", "busy"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now));
        Publish(Row("wb:1", "completed"));
        Assert.Equal(1, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 1_000));
        var n = Notified();
        Assert.Contains("wbEvents.completed", n.Text);
        Assert.Contains("Quarterly report", n.Text); // the workspace display name, not a chat title
        // the same state again within the window stays quiet
        Publish(Row("wb:1", "completed"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 2_000));
    }

    [Fact]
    public void AFailedTurnWakesThePhoneOnlyWithItsOwnSwitchOn()
    {
        Config("\"sessions\":true,\"notifyFinished\":true");
        Publish(Row("wb:2", "busy"));
        WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now);
        Publish(Row("wb:2", "failed"));
        // NotifyFinished alone does not tell a failure
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 1_000));
        Config("\"sessions\":true,\"notifyFinished\":true,\"notifyFailed\":true");
        // a re-read of the same failed row after the switch turns on is still the same edge? No —
        // the busy edge was consumed by the first watch, and the row has not gone busy since,
        // so nothing is invented: the switch turning on mid-flight does not replay the past.
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 2_000));
        // a fresh busy→failed is told
        Publish(Row("wb:2", "busy"));
        WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 3_000);
        Publish(Row("wb:2", "failed"));
        Assert.Equal(1, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 4_000));
        var n = Notified();
        Assert.Contains("wbEvents.failed", n.Text);
    }

    [Fact]
    public void ACompletedTurnSaysNothingWithOnlyTheFailedSwitchOn()
    {
        // the mirror of the test above: notifyFailed alone does not
        // tell a completed turn either — each switch tells its own states
        Config("\"sessions\":true,\"notifyFailed\":true");
        Publish(Row("wb:2f", "busy"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now));
        Publish(Row("wb:2f", "completed"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 1_000));
        Assert.True(Notified().Text.Length == 0);
    }

    [Fact]
    public void ARowWithNoDisplayNameIsNeverToldItsEnd()
    {
        // a workspace never named whose transcript folder has no slug leaves the
        // row's display name null — the only fields left carry the chat's own
        // title, so the turn's end says nothing: a notification never names
        // what the user did not name, not even once
        Config("\"sessions\":true,\"notifyFinished\":true,\"notifyFailed\":true");
        Publish(UnnamedRow("wb:nn", "busy", "Title chat"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now));
        Publish(UnnamedRow("wb:nn", "completed", "Title chat"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 1_000));
        Publish(UnnamedRow("wb:nn", "failed", "Title chat"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 2_000));
        Assert.True(Notified().Text.Length == 0);
    }

    [Fact]
    public void AChatAlreadyFinishedOnFirstSightIsNeverAnnounced()
    {
        // the seed scan: the first watch after a start (or a switch turning on) only seeds
        Config("\"sessions\":true,\"notifyFinished\":true");
        Publish(Row("wb:3", "completed"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now));
        // a chat that appears already finished (a transcript row that was never watched busy) too
        WorkBuddyEvents.Reset();
        Publish(Row("wb:4", "completed"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now));
    }

    [Fact]
    public void AChatMissedThenFinishedOnReturnSaysNothing()
    {
        // the file is missed between two reads and comes back already finished:
        // a session whose file is gone is treated as ended for good, so the
        // returned row is a chat seen for the first time — finished on first
        // sight is never announced (the read in between cannot prove it is
        // the same turn, so nothing is invented)
        Config("\"sessions\":true,\"notifyFinished\":true");
        Publish(Row("wb:5", "busy"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now));
        Publish();
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 1_000));
        Publish(Row("wb:5", "completed"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 2_000));
    }

    [Fact]
    public void TheRowsSwitchGatesEverything()
    {
        Config("\"notifyFinished\":true"); // Sessions left off
        Publish(Row("wb:6", "busy"));
        WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now);
        Publish(Row("wb:6", "completed"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 1_000));
        Assert.True(Notified().Text.Length == 0);
    }

    [Fact]
    public void AUnknownOrBusyStateSaysNothing()
    {
        Config("\"sessions\":true,\"notifyFinished\":true,\"notifyFailed\":true");
        Publish(Row("wb:7", "busy"));
        WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now);
        Publish(Row("wb:7", "unknown"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 1_000));
        Publish(Row("wb:7", "busy"));
        WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 2_000);
        // busy → busy is no edge
        Publish(Row("wb:7", "busy"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 3_000));
    }

    [Fact]
    public void AnEdgeFiresOnceEvenWhenTheStateFlickersBack()
    {
        Config("\"sessions\":true,\"notifyFinished\":true");
        Publish(Row("wb:8", "busy"));
        WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now);
        Publish(Row("wb:8", "completed"));
        Assert.Equal(1, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 1_000));
        // a missed read, then the same row again (the file replaced between ticks): the
        // notification entry holds within the window, so the same story is not told twice
        Publish();
        WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 2_000);
        Publish(Row("wb:8", "completed"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 3_000));
    }

    [Fact]
    public void AReusedSessionIdTellsItsOwnFirstTransition()
    {
        Config("\"sessions\":true,\"notifyFinished\":true");
        Publish(Row("wb:9", "busy"));
        WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now);
        Publish(Row("wb:9", "completed"));
        Assert.Equal(1, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 1_000));
        // the chat ends and its file goes away; a new chat reuses the id
        Publish();
        WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 70_000);
        Publish(Row("wb:9", "busy"));
        WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 71_000);
        Publish(Row("wb:9", "completed"));
        Assert.Equal(1, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 72_000));
    }

    [Fact]
    public void BothEditionsTellTheirOwnChats()
    {
        Config("\"sessions\":true,\"notifyFinished\":true,\"notifyFailed\":true");
        Publish(Row("workbuddy:cn1", "busy"), Row("workbuddy-ai:g1", "busy"));
        Assert.Equal(0, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now));
        Publish(Row("workbuddy:cn1", "completed"), Row("workbuddy-ai:g1", "failed"));
        Assert.Equal(2, WorkBuddyEvents.Watch(_sessions.Snapshot(), _cfg.Get().WorkBuddy, _push, _now + 1_000));
        var texts = _push.Since(0).Where(e => e.Kind == "notify")
            .Select(e => e.Data!.Value.GetProperty("text").GetString()).ToList();
        Assert.Contains(texts, t => t!.Contains("wbEvents.completed"));
        Assert.Contains(texts, t => t!.Contains("wbEvents.failed"));
    }

    // ---- the wb-status rule trigger ----

    private static RuleEngine Engine(ConfigStore cfg, PushStore push, SessionMonitor sessions) =>
        new(cfg, push, sessions, new MediaMonitor(NullLogger<MediaMonitor>.Instance),
            new SystemMonitor(NullLogger<SystemMonitor>.Instance), new PrivacyMonitor(NullLogger<PrivacyMonitor>.Instance),
            new CalendarMonitor(cfg, NullLogger<CalendarMonitor>.Instance), new ObsMonitor(cfg, NullLogger<ObsMonitor>.Instance),
            new QuotaMonitor(NullLogger<QuotaMonitor>.Instance), new GitHubMonitor(NullLogger<GitHubMonitor>.Instance),
            new BatteryMonitor(NullLogger<BatteryMonitor>.Instance), new PingMonitor(), new AudioControl(),
            NullLogger<RuleEngine>.Instance);

    private void WriteRule(string when, string match) =>
        // the rows switch has to be on too: the rule engine reads the monitor's
        // published rows, and the monitor hides WorkBuddy rows while it is off
        Assert.Null(_cfg.Save(
            $$"""{"workBuddy":{"sessions":true},"rules":[{"id":"r1","name":"wb rule","when":"{{when}}","match":"{{match}}","then":"push","key":"wbhit","pushValue":"yes","cooldownMin":0}]}"""));

    [Fact]
    public void TheWbStatusTriggerDefaultsToFailed()
    {
        WriteRule("wb-status", "");
        var engine = Engine(_cfg, _push, _sessions);
        _sessions.Sessions = [Row("wb:f1", "completed", "Quiet report")];
        engine.Evaluate();
        Assert.Null(_push.Get("wbhit")); // empty Match: failed only
        _sessions.Sessions = [Row("wb:f2", "failed", "Quiet report")];
        engine.Evaluate();
        Assert.NotNull(_push.Get("wbhit"));
    }

    [Fact]
    public void TheWbStatusTriggerMatchesListedStates()
    {
        WriteRule("wb-status", "completed|stopped");
        var engine = Engine(_cfg, _push, _sessions);
        _sessions.Sessions = [Row("wb:m1", "completed", "Named report")];
        engine.Evaluate();
        Assert.NotNull(_push.Get("wbhit"));
        _sessions.Sessions = [Row("wb:m2", "failed", "Named report")];
        engine.Evaluate();
        // cooldown 0, whileActive off: the push value just updates, it stays
        Assert.NotNull(_push.Get("wbhit"));
    }

    public void Dispose()
    {
        WorkBuddyEvents.Reset();
        _push.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
