using System.Text;
using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>FR-10: context window monitoring — reads context-usage records from a WorkBuddy
/// transcript and reports how full the context window is, with a warning near the limit.</summary>
public sealed class WorkBuddyContextMonitorTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("phonebox-wb-context-").FullName;
    private readonly long _now = 1_800_000_000_000;

    public WorkBuddyContextMonitorTests()
    {
        SessionMonitor.ForgetWorkBuddyDiscovery();
    }

    private string Write(string workspace, string sessionId, long writtenAt, params string[] records)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "projects", workspace));
        var path = Path.Combine(dir.FullName, sessionId + ".jsonl");
        File.WriteAllText(path, string.Join('\n', records) + "\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds(writtenAt).UtcDateTime);
        return path;
    }

    private static string Record(string type, string? cwd, string extra = "") =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["type"] = type,
            ["sessionId"] = "x",
            ["cwd"] = cwd,
            ["timestamp"] = 1,
        }).TrimEnd('}') + extra + "}";

    private static string ContextUsage(long tokens, long timestamp, string? category = null) =>
        $$"""{"type":"context-usage","sessionId":"x","cwd":"D:/work","timestamp":{{timestamp}},"contextTokens":{{tokens}}{{(category is null ? "" : $",\"usageByCategory\":{{\"conversation\":{category}}}")}}}""";

    private const string WorkspacePath = "D:/work/2026-12-04-22-14-07";

    /// <summary>The switch off means no context-usage record is read: the row carries no token
    /// fields, exactly as before the feature existed.</summary>
    [Fact]
    public void ContextMonitorOffReadsNoTokens()
    {
        Write("d-work", "aaaa0000-0000-0000-0000-000000000001", _now - 5_000,
            Record("message", WorkspacePath),
            ContextUsage(50_000, _now - 5_000));

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now));
        Assert.Null(row.TotalTokens);
        Assert.Null(row.ContextPercent);
    }

    /// <summary>The switch on reads the newest context-usage record: the row carries the context
    /// token count and the percentage of a 128K window it fills.</summary>
    [Fact]
    public void ContextMonitorOnReadsContextTokens()
    {
        Write("d-work", "aaaa0000-0000-0000-0000-000000000002", _now - 5_000,
            Record("message", WorkspacePath),
            ContextUsage(65_536, _now - 5_000));

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now, contextMonitor: true));
        Assert.Equal(65_536, row.TotalTokens);
        Assert.NotNull(row.ContextPercent);
        Assert.Equal(50.0, row.ContextPercent!.Value, precision: 1);
    }

    /// <summary>A transcript with no context-usage record leaves the token fields null even with
    /// the switch on: nothing was read, nothing is claimed.</summary>
    [Fact]
    public void NoContextUsageRecordReadsNothing()
    {
        Write("d-work", "aaaa0000-0000-0000-0000-000000000003", _now - 5_000,
            Record("message", WorkspacePath),
            Record("function_call", WorkspacePath));

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now, contextMonitor: true));
        Assert.Null(row.TotalTokens);
        Assert.Null(row.ContextPercent);
    }

    /// <summary>The newest context-usage record wins: an older record's smaller count must not
    /// mask the newer, larger one.</summary>
    [Fact]
    public void NewestContextUsageRecordWins()
    {
        Write("d-work", "aaaa0000-0000-0000-0000-000000000004", _now - 5_000,
            Record("message", WorkspacePath),
            ContextUsage(20_000, _now - 60_000),
            ContextUsage(90_000, _now - 5_000));

        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now, contextMonitor: true));
        Assert.Equal(90_000, row.TotalTokens);
    }

    /// <summary>A context window 80% full triggers a warning; 95% full triggers a critical warning;
    /// below 80% there is none.</summary>
    [Theory]
    [InlineData(105_000, 128_000, "82% full")]
    [InlineData(122_000, 128_000, "critically")]
    [InlineData(60_000, 128_000, null)]
    public void ComputeWarnsAtThresholds(long tokens, long window, string? warningFragment)
    {
        var (pct, warning) = WorkBuddyContextMonitor.Compute(tokens, window);
        Assert.NotNull(pct);
        if (warningFragment is null) Assert.Null(warning);
        else Assert.Contains(warningFragment, warning);
    }

    /// <summary>ReadLatestContextUsage returns the newest record's count and timestamp, and the
    /// category breakdown when the record carries one.</summary>
    [Fact]
    public void ReadLatestContextUsageReturnsRecord()
    {
        var path = Write("d-work", "aaaa0000-0000-0000-0000-000000000005", _now - 5_000,
            ContextUsage(30_000, _now - 60_000, category: "28000"),
            ContextUsage(55_000, _now - 5_000, category: "51000"));

        var usage = WorkBuddyContextMonitor.ReadLatestContextUsage(path);
        Assert.NotNull(usage);
        Assert.Equal(55_000, usage!.ContextTokens);
        Assert.Equal(_now - 5_000, usage.Timestamp);
        Assert.NotNull(usage.UsageByCategory);
        Assert.Equal(51_000, usage.UsageByCategory!["conversation"]);
    }

    /// <summary>A corrupt line is walked past: one bad record must not cost the good one its read.</summary>
    [Fact]
    public void BadLineIsSkipped()
    {
        var path = Write("d-work", "aaaa0000-0000-0000-0000-000000000006", _now - 5_000,
            "{ not json",
            ContextUsage(40_000, _now - 5_000));

        var usage = WorkBuddyContextMonitor.ReadLatestContextUsage(path);
        Assert.NotNull(usage);
        Assert.Equal(40_000, usage!.ContextTokens);
    }

    /// <summary>A missing file reads nothing, not an exception.</summary>
    [Fact]
    public void MissingFileReadsNothing()
    {
        var usage = WorkBuddyContextMonitor.ReadLatestContextUsage(
            Path.Combine(_home, "does-not-exist.jsonl"));
        Assert.Null(usage);
    }

    /// <summary>An empty file reads nothing.</summary>
    [Fact]
    public void EmptyFileReadsNothing()
    {
        var path = Write("d-work", "aaaa0000-0000-0000-0000-000000000007", _now - 5_000);
        Assert.Null(WorkBuddyContextMonitor.ReadLatestContextUsage(path));
    }

    /// <summary>The disabled result is the default: no tokens, no percent, no warning.</summary>
    [Fact]
    public void DisabledResultIsQuiet()
    {
        var r = WorkBuddyContextMonitor.Result.Disabled;
        Assert.False(r.Enabled);
        Assert.False(r.Available);
        Assert.Null(r.ContextTokens);
        Assert.Null(r.Percent);
        Assert.Null(r.Warning);
    }

    public void Dispose()
    {
        try { Directory.Delete(_home, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
