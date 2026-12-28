using System.Text;
using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

[Collection("WorkBuddy names")]
public sealed class WorkBuddyWaitingForTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("phonebox-workbuddy-waitingfor-").FullName;
    private readonly long _now = 1_800_000_000_000;

    public WorkBuddyWaitingForTests()
    {
        SessionMonitor.ForgetWorkBuddyDiscovery();
    }

    /// <summary>A status file with no pending approvals keeps WaitingFor null — the
    /// same behaviour as before WB-03.</summary>
    [Fact]
    public void NoWaitingForWhenNoApprovals()
    {
        var id = "bb010000-0000-0000-0000-000000000001";
        WriteStatusFile(id, pid: 3101, heartbeat: _now - 30_000);

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, pid => pid == 3101, nowMs: _now, waitingFor: _ => null));
        Assert.Null(row.WaitingFor);
    }

    /// <summary>A null waitingFor delegate keeps the old behaviour — WaitingFor is
    /// never guessed.</summary>
    [Fact]
    public void NullDelegateKeepsOldBehaviour()
    {
        var id = "bb010000-0000-0000-0000-000000000002";
        WriteStatusFile(id, pid: 3102, heartbeat: _now - 30_000);

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, pid => pid == 3102, nowMs: _now));
        Assert.Null(row.WaitingFor);
    }

    /// <summary>When the waitingFor delegate returns "permission" for the chat's
    /// session id, the row carries it.</summary>
    [Fact]
    public void WaitingForPermissionWhenDelegateSaysSo()
    {
        var id = "bb010000-0000-0000-0000-000000000003";
        WriteStatusFile(id, pid: 3103, heartbeat: _now - 30_000);

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, pid => pid == 3103, nowMs: _now,
            waitingFor: sid => sid == id ? "permission" : null));
        Assert.Equal("permission", row.WaitingFor);
    }

    /// <summary>When the waitingFor delegate returns "form" for the chat's
    /// session id, the row carries it.</summary>
    [Fact]
    public void WaitingForFormWhenDelegateSaysSo()
    {
        var id = "bb010000-0000-0000-0000-000000000004";
        WriteStatusFile(id, pid: 3104, heartbeat: _now - 30_000);

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, pid => pid == 3104, nowMs: _now,
            waitingFor: sid => sid == id ? "form" : null));
        Assert.Equal("form", row.WaitingFor);
    }

    /// <summary>The waitingFor delegate is called with the session id from the status
    /// file; a delegate that returns null for that id leaves WaitingFor null.</summary>
    [Fact]
    public void WaitingForNullWhenDelegateReturnsNull()
    {
        var id = "bb010000-0000-0000-0000-000000000005";
        WriteStatusFile(id, pid: 3105, heartbeat: _now - 30_000);

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, pid => pid == 3105, nowMs: _now,
            waitingFor: _ => null));
        Assert.Null(row.WaitingFor);
    }

    /// <summary>A status file without a sessionId (pid-named row) still passes the
    /// empty string to the waitingFor delegate — the delegate returns null because
    /// no approval can match an empty session id.</summary>
    [Fact]
    public void NoSessionIdPassesEmptyToDelegate()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "sessions"));
        File.WriteAllText(Path.Combine(dir.FullName, "3106.json"),
            $$"""{"pid":3106,"kind":"interactive","cwd":"D:/work/nosid","startedAt":1,"lastHeartbeat":{{_now - 30_000}}}""");

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, pid => pid == 3106, nowMs: _now,
            waitingFor: sid => sid == "" ? null : "permission"));
        Assert.Null(row.WaitingFor);
    }

    // ---- WB-03b: transcript silent waiting ----

    /// <summary>A transcript whose turn is still open (no terminal record) and whose
    /// last write is older than 90 s carries silent:&lt;seconds&gt;.</summary>
    [Fact]
    public void TranscriptSilentWhenTurnOpenAndQuiet()
    {
        var id = "bb020000-0000-0000-0000-000000000001";
        var written = _now - 300_000; // 5 minutes ago
        WriteTranscript(id, written,
            """{"type":"function_call","sessionId":"x","cwd":"D:/work/silent","timestamp":1}""");

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, pid => false, nowMs: _now));
        Assert.Equal("workbuddy:" + id, row.Id);
        Assert.Equal("busy", row.Status);
        Assert.Equal("silent:300", row.WaitingFor); // 300 s
    }

    /// <summary>A transcript written inside the last 90 s is still active — no
    /// silent waiting.</summary>
    [Fact]
    public void TranscriptNoSilentWhenRecentWrite()
    {
        var id = "bb020000-0000-0000-0000-000000000002";
        var written = _now - 30_000; // 30 seconds ago
        WriteTranscript(id, written,
            """{"type":"function_call","sessionId":"x","cwd":"D:/work/recent","timestamp":1}""");

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, pid => false, nowMs: _now));
        Assert.Equal("busy", row.Status);
        Assert.Null(row.WaitingFor);
    }

    /// <summary>A transcript whose turn has ended (acp-terminal-state) carries no
    /// silent waiting — the row reads completed.</summary>
    [Fact]
    public void TranscriptNoSilentWhenTurnEnded()
    {
        var id = "bb020000-0000-0000-0000-000000000003";
        var endedAt = _now - 300_000;
        var written = endedAt;
        WriteTranscript(id, written,
            """{"type":"message","sessionId":"x","cwd":"D:/work/ended","timestamp":1}""",
            $$"""{"type":"acp-terminal-state","stopReason":"end_turn","timestamp":{{endedAt}},"cwd":"D:/work/ended"}""");

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, pid => false, nowMs: _now));
        Assert.Equal("completed", row.Status);
        Assert.Null(row.WaitingFor);
    }

    /// <summary>The silent seconds reflect the exact quiet duration, not a fixed
    /// value.</summary>
    [Fact]
    public void TranscriptSilentSecondsReflectsQuietDuration()
    {
        var id = "bb020000-0000-0000-0000-000000000004";
        var written = _now - 600_000; // 10 minutes ago
        WriteTranscript(id, written,
            """{"type":"message","sessionId":"x","cwd":"D:/work/quiet","timestamp":1}""");

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, pid => false, nowMs: _now));
        Assert.Equal("silent:600", row.WaitingFor);
    }

    // ---- fixtures ----

    private void WriteStatusFile(string sessionId, int pid, long heartbeat)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "sessions"));
        File.WriteAllText(Path.Combine(dir.FullName, pid + ".json"),
            $$"""{"pid":{{pid}},"kind":"interactive","sessionId":"{{sessionId}}","cwd":"D:/work/waiting","startedAt":1,"lastHeartbeat":{{heartbeat}}}""");
    }

    private string WriteTranscript(string sessionId, long writtenAt, params string[] records)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "projects", "d-work-waiting"));
        var path = Path.Combine(dir.FullName, sessionId + ".jsonl");
        File.WriteAllText(path, string.Join('\n', records) + "\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds(writtenAt).UtcDateTime);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(_home, recursive: true); } catch { /* best effort */ }
    }
}
