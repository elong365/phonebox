using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// The usage card a WorkBuddy home can show: what its model calls cost, today and this month,
/// plus the busiest models. Every test works on its own temporary home, so the real
/// ~/.workbuddy is never read. The per-project section of the file names the user's home
/// folder; the tests assert it never reaches a payload.
/// </summary>
public sealed class WorkBuddyUsageTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("phonebox-workbuddy-usage-").FullName;
    private readonly Func<string> _clock;

    // the day the fixtures are written for, pinned so the aggregates cannot drift at a
    // midnight boundary: Latest reads the machine's clock, and a test that passes only
    // on the day it was written is a test that fails on every other day. The previous
    // delegate is saved and restored, so a fixture running beside or after this one
    // never sees the pinned date (or a stale replacement)
    private const string Today = "2026-12-03";

    public WorkBuddyUsageTests()
    {
        _clock = WorkBuddyUsage.Day;
        WorkBuddyUsage.Day = () => Today;
    }

    public void Dispose()
    {
        WorkBuddyUsage.Day = _clock;
        try { Directory.Delete(_home, recursive: true); } catch { }
    }

    private string Write(string json)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy")).FullName;
        var path = Path.Combine(dir, "model-usage-transcripts.json");
        File.WriteAllText(path, json);
        return path;
    }

    /// <summary>A usage document as WorkBuddy writes it: byDay sorted oldest first, byModel
    /// busiest first, and a byProject section whose paths name the user's home folder. The
    /// paths are JSON-encoded rather than pasted in, as WorkBuddyChangesTests does: a Windows
    /// path is mostly backslashes, and an escaped one pasted raw would build a document the
    /// tool itself would never write.</summary>
    private static string Doc(string today, string older, string model, string project) => $$"""
        {"generatedAt":"2026-12-03 10:50:46","filesScanned":603,
         "totals":{"calls":42847,"input":6189180925,"output":25651233,"total":6214832158},
         "byDay":[
           {"date":"{{older}}","calls":10,"input":1000,"output":100,"total":1100,"cached":0,"credit":1.5},
           {"date":"{{today}}","calls":876,"input":99711898,"output":659230,"total":100371128,"cached":94670272,"credit":2.5}],
         "byModel":[
           {"calls":22793,"input":100,"output":10,"total":110,"cached":90,"credit":1.67,"isCustom":false,"model":"{{model}}"},
           {"calls":5000,"input":50,"output":5,"total":55,"cached":20,"credit":0.5,"isCustom":false,"model":"other-model"}],
         "byProject":[{"calls":2326,"total":7,"credit":0.0,"sessions":1,"project":{{JsonSerializer.Serialize(project)}},"title":"A project"}]}
        """;

    private static WorkBuddyUsageSummary? Read(string home) => WorkBuddyUsage.Latest(home);

    [Fact]
    public void ReadsTheDayAndTheMonthAggregates()
    {
        // two days of one month: the month sums both, the day is its own entry
        Write(Doc(Today, "2026-12-01", "glm-5.3-flash", @"C:\Users\me\proj"));

        var usage = Read(_home);
        Assert.NotNull(usage);
        Assert.Equal(876, usage!.Today.Calls);
        Assert.Equal(100371128, usage.Today.Tokens);
        Assert.Equal(2.5, usage.Today.Credit);
        Assert.Equal(876 + 10, usage.Month.Calls);
        Assert.Equal(100371128 + 1100, usage.Month.Tokens);
        Assert.Equal(4.0, usage.Month.Credit, precision: 6);
    }

    [Fact]
    public void TheMonthsSumKeepsToItsOwnMonth()
    {
        // a November entry must not ride into December's month
        Write(Doc(Today, "2026-11-30", "glm-5.3-flash", @"C:\Users\me\proj"));

        var usage = Read(_home)!;
        Assert.Equal(876, usage.Month.Calls);
        Assert.Equal(100371128, usage.Month.Tokens);
    }

    [Fact]
    public void TheBusiestModelsComeFirst()
    {
        Write(Doc(Today, "2026-12-01", "glm-5.3-flash", @"C:\Users\me\proj"));

        var usage = Read(_home)!;
        Assert.Equal(2, usage.Models.Count);
        Assert.Equal("glm-5.3-flash", usage.Models[0].Name);
        Assert.Equal(22793, usage.Models[0].Calls);
        Assert.Equal(110, usage.Models[0].Tokens);
        Assert.Equal(1.67, usage.Models[0].Credit);
        Assert.Equal("other-model", usage.Models[1].Name);
    }

    [Fact]
    public void NoMoreModelsThanTheCardDraws()
    {
        var models = string.Join(",", Enumerable.Range(0, 8)
            .Select(i => $$"""{"calls":{{1000 - i}},"total":10,"credit":0.1,"model":"m{{i}}"}"""));
        Write($$"""{"byDay":[{"date":"{{Today}}","calls":1,"total":2,"credit":0.5}],"byModel":[{{models}}]}""");

        var usage = Read(_home)!;
        Assert.Equal(3, usage.Models.Count);
        Assert.Equal("m0", usage.Models[0].Name);
    }

    [Fact]
    public void TheProjectPathsNeverReachThePayload()
    {
        Write(Doc(Today, "2026-12-01", "glm-5.3-flash", @"C:\Users\yuanl\secret-project"));

        var usage = Read(_home)!;
        // the summary itself is aggregates and model names: nothing of the projects survives
        var json = JsonSerializer.Serialize(usage);
        Assert.DoesNotContain("yuanl", json);
        Assert.DoesNotContain("secret-project", json);
        Assert.DoesNotContain("Users", json);

        // and the same holds for the frame the phone actually reads — with the switch
        // on, so the frame carries a real usage object and the assertions check the
        // payload itself, not a null (a null passes vacuously and proves nothing)
        var work = WorkFeed.Build(new SessionMonitor(NullLogger<SessionMonitor>.Instance, Store(showUsage: true))
        { Sessions = [new("workbuddy:conv-1", "workbuddy", "project", "project", "idle", null, 0, 0)] },
            new GitHubMonitor(NullLogger<GitHubMonitor>.Instance), Store(showUsage: true).Get().WorkBuddy, homeDir: _home);
        var frame = JsonSerializer.Serialize(work, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var doc = JsonDocument.Parse(frame);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.GetProperty("workbuddy").GetProperty("usage").ValueKind);
        Assert.DoesNotContain("yuanl", frame);
        Assert.DoesNotContain("secret-project", frame);
    }

    /// <summary>A config file of its own per call, with the usage switch written out.</summary>
    private string ConfigFile(bool showUsage) =>
        Path.Combine(_home, "config-" + (showUsage ? "on" : "off") + ".json");

    private ConfigStore Store(bool showUsage)
    {
        var path = ConfigFile(showUsage);
        File.WriteAllText(path, "{\"workbuddy\":{\"showUsage\":" + (showUsage ? "true" : "false") + "}}");
        return new ConfigStore(path);
    }

    [Fact]
    public void TheSwitchOffCarriesNoUsageAtAll()
    {
        Write(Doc(Today, "2026-12-01", "glm-5.3-flash", @"C:\Users\me\proj"));

        var cfg = Store(showUsage: false);
        Assert.False(cfg.Get().WorkBuddy.ShowUsage);
        var monitor = new SessionMonitor(NullLogger<SessionMonitor>.Instance, cfg)
        { Sessions = [new("workbuddy:conv-1", "workbuddy", "project", "project", "idle", null, 0, 0)] };

        var work = WorkFeed.Build(monitor, new GitHubMonitor(NullLogger<GitHubMonitor>.Instance), cfg.Get().WorkBuddy, homeDir: _home);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(work, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        // the block is null rather than an empty object: an empty object would read as "you used nothing".
        // It rides inside the workbuddy block, where the panel reads it, not at the frame's root.
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("workbuddy").GetProperty("usage").ValueKind);
    }

    [Fact]
    public void TheSwitchOnCarriesTheAggregates()
    {
        Write(Doc(Today, "2026-12-01", "glm-5.3-flash", @"C:\Users\me\proj"));

        var cfg = Store(showUsage: true);
        var monitor = new SessionMonitor(NullLogger<SessionMonitor>.Instance, cfg)
        { Sessions = [new("workbuddy:conv-1", "workbuddy", "project", "project", "idle", null, 0, 0)] };

        var work = WorkFeed.Build(monitor, new GitHubMonitor(NullLogger<GitHubMonitor>.Instance), cfg.Get().WorkBuddy, homeDir: _home);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(work, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var usage = doc.RootElement.GetProperty("workbuddy").GetProperty("usage");
        Assert.Equal(876, usage.GetProperty("today").GetProperty("calls").GetInt64());
        Assert.Equal(100371128, usage.GetProperty("today").GetProperty("tokens").GetInt64());
        Assert.Equal(886, usage.GetProperty("month").GetProperty("calls").GetInt64());
        Assert.Equal("glm-5.3-flash", usage.GetProperty("models")[0].GetProperty("name").GetString());
    }

    /// <summary>A file being written by another program, bytes that are not a document, and
    /// a document of another shape all answer "nothing to show" rather than throwing into
    /// the work frame.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"generatedAt":"2026-12-03"}""")]
    [InlineData("""{"byDay":"not an array"}""")]
    [InlineData("""{"byDay":[{"date":null}]}""")]
    [InlineData("""{"byDay":[{"calls":"eight"}]}""")]
    public void ABrokenFileReadsAsNoUsage(string json)
    {
        Write(json);
        Assert.Null(Read(_home));
    }

    [Fact]
    public void AMissingFileAndAMissingHomeBothReadAsNoUsage()
    {
        Assert.Null(Read(_home));
        Assert.Null(Read(Path.Combine(_home, "no-such-home")));
        Assert.Null(Read(""));
    }

    /// <summary>A file past the size cap is left unread: the aggregates are not worth walking a
    /// file that large on every frame of the live stream.</summary>
    [Fact]
    public void AFileOverTheSizeCapIsSkipped()
    {
        var padding = new string('x', 5 * 1024 * 1024);
        Write($$"""{"byDay":[],"padding":"{{padding}}"}""");
        Assert.Null(Read(_home));
    }

    /// <summary>The file is ~230 KB and the work frame runs every two seconds, so a second read
    /// of an unchanged file is answered from the cache, and a rewritten file is read again
    /// rather than served stale.</summary>
    [Fact]
    public void TheFileIsReparsedOnlyWhenItsWriteTimeMoves()
    {
        var path = Write(Doc(Today, "2026-12-01", "glm-5.3-flash", @"C:\Users\me\proj"));
        Assert.Equal(876, Read(_home)!.Today.Calls);

        // the same file read twice: same answer either way, and the cached copy is what makes it cheap
        Assert.Equal(876, Read(_home)!.Today.Calls);

        // WorkBuddy rewrote the file: the new totals must come through, not the cached ones
        File.WriteAllText(path, """{"byDay":[{"date":"2026-12-03","calls":5,"total":60,"credit":0.1}],"byModel":[]}""");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        var rewritten = Read(_home)!;
        Assert.Equal(5, rewritten.Today.Calls);
        Assert.Equal(60, rewritten.Today.Tokens);

        // and a deleted file stops answering: the cache entry must not outlive it
        File.Delete(path);
        Assert.Null(Read(_home));
    }

    /// <summary>Exercise the internal parser directly, as the file reader does — the same bytes,
    /// with the day the aggregates are asked for.</summary>
    [Fact]
    public void TheParserReadsWhatTheToolWrites()
    {
        var json = Encoding.UTF8.GetBytes(Doc(Today, "2026-12-01", "glm-5.3-flash", @"C:\Users\me\proj"));
        var usage = WorkBuddyUsage.Parse(json, Today);
        Assert.NotNull(usage);
        Assert.Equal(886, usage!.Month.Calls);
        Assert.Equal("glm-5.3-flash", usage.Models[0].Name);
    }

    /// <summary>A day the file has not reached yet answers zero for the day while the month keeps
    /// its real sum: the file is a history the tool appends to, so a day's entry can lag a
    /// turn's end, and "0 today" is honest where "unknown" would hide what the month already
    /// cost.</summary>
    [Fact]
    public void ADayTheFileDoesNotListAnswersZero()
    {
        Write(Doc(Today, "2026-12-01", "glm-5.3-flash", @"C:\Users\me\proj"));
        // the file has no entry for the 2nd: the day reads zero, the month does not
        var usage = WorkBuddyUsage.Parse(Encoding.UTF8.GetBytes(Doc(Today, "2026-12-01", "glm-5.3-flash", @"C:\Users\me\proj")), "2026-12-02");
        Assert.NotNull(usage);
        Assert.Equal(0, usage!.Today.Calls);
        Assert.Equal(0, usage.Today.Tokens);
        Assert.Equal(876 + 10, usage.Month.Calls);
        Assert.Equal(100371128 + 1100, usage.Month.Tokens);
    }
}
