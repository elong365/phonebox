using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// Always allow on WorkBuddy's card: the memory (~/.workbuddy/phonebox-always.json, keyed by
/// workspace + tool), the high-risk and question exclusions, and the end-to-end path (a remembered
/// request is allowed without a card; the phone's Always answer is remembered and returned as allow).
/// </summary>
[Collection("Approval request expiry")] // shares the static PhoneLastSeen with ApprovalExpiryTests
public sealed class WorkBuddyAlwaysTests : IDisposable
{
    private readonly long _phone = Interlocked.Read(ref ApprovalStore.PhoneLastSeen);
    private readonly string _home = Directory.CreateTempSubdirectory("pb-wb-always-").FullName;
    private readonly string _dir = Directory.CreateTempSubdirectory("pb-wb-always-cfg-").FullName;
    private readonly PushStore _events;

    public WorkBuddyAlwaysTests()
    {
        _events = new PushStore(NullLogger<PushStore>.Instance, Path.Combine(_dir, "events.json"));
        Interlocked.Exchange(ref ApprovalStore.PhoneLastSeen, long.MaxValue);
        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy"));
        Directory.CreateDirectory(Path.Combine(_home, ".claude"));
        File.WriteAllText(Path.Combine(_home, ".workbuddy", "settings.json"), "{}");
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref ApprovalStore.PhoneLastSeen, _phone);
        _events.Dispose();
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
        Directory.Delete(_dir, recursive: true);
    }

    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();

    private ConfigStore Config()
    {
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(path, "{\"claude\":{\"phoneApprovals\":true,\"timeoutSec\":30},"
            + "\"workBuddy\":{\"phoneApprovals\":true,\"alwaysCountdownSec\":10}}");
        return new ConfigStore(path);
    }

    private ApprovalStore Store(ILogger<ApprovalStore>? log = null) => new(_events, log ?? NullLogger<ApprovalStore>.Instance);
    private static SessionMonitor Sessions() => new(NullLogger<SessionMonitor>.Instance);

    private const string WidgetOn = """
        {"workBuddy":{"phoneApprovals":true,"alwaysCountdownSec":10},
         "pages":[{"enabled":true,"widgets":[{"type":"sessions","options":{"workBuddyApprovals":true}}]}]}
        """;

    private ConfigStore WidgetConfig()
    {
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(path, WidgetOn);
        return new ConfigStore(path);
    }

    private static JsonElement Request(string tool = "Read", string cwd = @"C:\Work\app") =>
        Json(JsonSerializer.Serialize(new { tool_name = tool, session_id = "s", cwd, tool_input = new { file_path = "a.txt" } }));

    // the home is passed through, like the hook's own optional homeDir: nothing here
    // ever writes into the real ~/.workbuddy
    private Task<object?> WorkBuddyAsync(JsonElement input, ConfigStore cfg, ApprovalStore store) =>
        ClaudeHook.HandleWorkBuddyAsync(input, cfg, store, Sessions(), CancellationToken.None, homeDir: _home);

    private static async Task<Approval> CardAsync(ApprovalStore store)
    {
        for (var i = 0; i < 100; i++)
        {
            if (store.Snapshot() is [var card]) return card;
            await Task.Delay(20);
        }
        throw new TimeoutException("no card reached the phone");
    }

    private static JsonElement Decision(object? output) =>
        JsonSerializer.SerializeToElement(output).GetProperty("hookSpecificOutput").GetProperty("decision");

    private string FileOf(string home) => Path.Combine(home, ".workbuddy", "phonebox-always.json");

    // ---------------------------------------------------------------- the memory itself

    [Fact]
    public void RememberThenIsAlways()
    {
        Assert.False(WorkBuddyAlways.IsAlways(@"C:\Work\app", "Write", _home));
        WorkBuddyAlways.Remember(@"C:\Work\app", "Write", _home);
        Assert.True(WorkBuddyAlways.IsAlways(@"C:\Work\app", "Write", _home));
        Assert.False(WorkBuddyAlways.IsAlways(@"C:\Work\app", "Bash", _home));
        Assert.False(WorkBuddyAlways.IsAlways(@"C:\Work\other", "Write", _home));
    }

    [Fact]
    public void TheSameWorkspaceMatchesWhateverTheSpelling()
    {
        // Windows folds case like its file system does; macOS and Linux keep
        // it, so there two spellings are two workspaces and neither matches
        // the other's rule
        WorkBuddyAlways.Remember(@"C:\Work\app", "Write", _home);
        Assert.True(WorkBuddyAlways.IsAlways("C:/Work/app/", "Write", _home));
        if (OperatingSystem.IsWindows())
        {
            Assert.True(WorkBuddyAlways.IsAlways("c:/work/app/", "Write", _home));
            Assert.True(WorkBuddyAlways.IsAlways(@"C:\WORK\APP", "Write", _home));
        }
        else
        {
            Assert.False(WorkBuddyAlways.IsAlways("c:/work/app/", "Write", _home));
            Assert.False(WorkBuddyAlways.IsAlways(@"C:\WORK\APP", "Write", _home));
        }
    }

    [Fact]
    public void ARememberedEntrySurvivesAReReadFromTheFile()
    {
        WorkBuddyAlways.Remember(@"C:\Work\app", "Write", _home);
        Assert.True(WorkBuddyAlways.IsAlways(@"C:\Work\app", "Write", _home));
        // the file really holds the entry (a fresh home reads it back)
        var home2 = Directory.CreateTempSubdirectory("pb-wb-always-2-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(home2, ".workbuddy"));
            File.WriteAllText(Path.Combine(home2, ".workbuddy", "phonebox-always.json"),
                File.ReadAllText(FileOf(_home)));
            Assert.True(WorkBuddyAlways.IsAlways(@"C:\Work\app", "Write", home2));
            Assert.Single(WorkBuddyAlways.All(home2));
        }
        finally { Directory.Delete(home2, recursive: true); }
    }

    [Fact]
    public void ABrokenFileReadsAsEmptyAndDoesNotThrow()
    {
        File.WriteAllText(FileOf(_home), "{ not json");
        Assert.False(WorkBuddyAlways.IsAlways(@"C:\Work\app", "Write", _home));
        Assert.Empty(WorkBuddyAlways.All(_home));
        // and the next Remember replaces it with a working file
        WorkBuddyAlways.Remember(@"C:\Work\app", "Write", _home);
        Assert.True(WorkBuddyAlways.IsAlways(@"C:\Work\app", "Write", _home));
    }

    [Fact]
    public void EmptyOrOddInputIsNeverRemembered()
    {
        WorkBuddyAlways.Remember("", "Write", _home);
        WorkBuddyAlways.Remember(@"C:\Work\app", "", _home);
        Assert.False(WorkBuddyAlways.IsAlways("", "Write", _home));
        Assert.False(WorkBuddyAlways.IsAlways(@"C:\Work\app", "", _home));
        Assert.Empty(WorkBuddyAlways.All(_home));
    }

    [Fact]
    public void TheOldestEntryIsDroppedPastTheCap()
    {
        for (var i = 0; i < 300; i++) WorkBuddyAlways.Remember($@"C:\work\p{i}", "Write", _home);
        Assert.True(WorkBuddyAlways.IsAlways(@"C:\work\p299", "Write", _home));
        // the first workspace written has been dropped: the cap held
        Assert.False(WorkBuddyAlways.IsAlways(@"C:\work\p0", "Write", _home));
        Assert.Equal(256, WorkBuddyAlways.All(_home).Count);
    }

    // ---------------------------------------------------------------- the agent-side gate

    [Fact]
    public void OffersAlwaysOnlyForNonHighRiskPermissionCards()
    {
        Assert.True(ClaudeHook.OffersAlways("permission", highRisk: false));
        Assert.False(ClaudeHook.OffersAlways("permission", highRisk: true)); // a write always asks again
        Assert.False(ClaudeHook.OffersAlways("question", highRisk: false));  // a question is answered, not allowed
    }

    [Fact]
    public void HighRiskToolsAreJudgedOnTheAgent()
    {
        // "Write" is high risk (outside the read-only whitelist); "Read" is not
        Assert.True(ClaudeHook.IsHighRisk("Write"));
        Assert.False(ClaudeHook.IsHighRisk("Read"));
    }

    // ---------------------------------------------------------------- end to end through the hook

    [Fact]
    public async Task ARememberedRequestIsAllowedWithoutACard()
    {
        WorkBuddyAlways.Remember(@"C:\Work\app", "Read", _home);
        var store = Store();
        var asking = ClaudeHook.HandleWorkBuddyAsync(Request("Read"), WidgetConfig(), store, Sessions(), CancellationToken.None, homeDir: _home);
        var decision = Decision(await asking);
        Assert.Equal("allow", decision.GetProperty("behavior").GetString());
        Assert.Empty(store.Snapshot()); // no card ever went up
    }

    [Fact]
    public async Task ACardOfferOffersAlwaysAndRemembersTheAnswer()
    {
        var store = Store();
        var asking = ClaudeHook.HandleWorkBuddyAsync(Request("Read"), WidgetConfig(), store, Sessions(), CancellationToken.None, homeDir: _home);
        var card = await CardAsync(store);
        Assert.True(card.Always);            // the third button is on the card
        Assert.True(card.AlwaysNotBefore > 0); // behind its countdown
        Assert.Null(card.AlwaysPattern);       // WorkBuddy has no pattern to show
        Assert.False(card.HighRisk);
        // the countdown is a guard rail on the phone only; the agent keeps the time too, but a
        // decision that arrives "now" (the test does not wait) is refused by that gate, as
        // designed — and a refused Always leaves the card pending, so this test answers it
        // with allow afterwards rather than waiting out the card's whole lifetime
        Assert.False(store.Decide(card.Id, "always"));
        Assert.True(store.Decide(card.Id, "allow")); // the card was still there to allow
        Assert.Equal("allow", Decision(await asking).GetProperty("behavior").GetString());
        Assert.False(WorkBuddyAlways.IsAlways(@"C:\Work\app", "Read", _home)); // nothing remembered
    }

    [Fact]
    public async Task AnAlwaysPastTheCountdownIsRememberedAndAllowed()
    {
        var store = Store();
        var asking = ClaudeHook.HandleWorkBuddyAsync(Request("Read"), WidgetConfig(), store, Sessions(), CancellationToken.None, homeDir: _home);
        var card = await CardAsync(store);
        // wait out the 10 s countdown: the phone would do the same
        await Task.Delay(TimeSpan.FromSeconds(10.5));
        Assert.True(store.Decide(card.Id, "always"));
        var decision = Decision(await asking);
        Assert.Equal("allow", decision.GetProperty("behavior").GetString());
        Assert.True(WorkBuddyAlways.IsAlways(@"C:\Work\app", "Read", _home)); // remembered
    }

    [Fact]
    public async Task AHighRiskCardTakesNoAlwaysButton()
    {
        var store = Store();
        var asking = ClaudeHook.HandleWorkBuddyAsync(Request("Write"), WidgetConfig(), store, Sessions(), CancellationToken.None, homeDir: _home);
        var card = await CardAsync(store);
        Assert.True(card.HighRisk);
        Assert.False(card.Always);
        Assert.True(store.Decide(card.Id, "allow"));
        var decision = Decision(await asking);
        Assert.Equal("allow", decision.GetProperty("behavior").GetString());
        Assert.False(WorkBuddyAlways.IsAlways(@"C:\Work\app", "Write", _home)); // never remembered
    }

    [Fact]
    public async Task AQuestionCardTakesNoAlwaysButton()
    {
        var store = Store();
        var asking = WorkBuddyAsync(
            Json("""{"tool_name":"AskUserQuestion","session_id":"s","cwd":"C:\\Work\\app","tool_input":{"question":"Q?"}}"""),
            WidgetConfig(), store);
        var card = await CardAsync(store);
        Assert.Equal("question", card.Kind);
        Assert.False(card.Always);
        Assert.True(store.Decide(card.Id, "skip"));
        Assert.Null(await asking); // a question has no hook equivalent
    }

    [Fact]
    public async Task ClaudeItselfKeepsNoAlwaysButton()
    {
        var store = Store();
        var asking = ClaudeHook.HandleAsync(Request("Read"), Config(), store, Sessions(), CancellationToken.None);
        var card = await CardAsync(store);
        Assert.False(card.Always); // unchanged: only WorkBuddy offers it
        Assert.False(store.Decide(card.Id, "always")); // a card whose Always is false refuses it
        Assert.True(store.Decide(card.Id, "allow"));
        var decision = Decision(await asking);
        Assert.Equal("allow", decision.GetProperty("behavior").GetString());
        Assert.False(WorkBuddyAlways.IsAlways(@"C:\Work\app", "Read", _home));
        Assert.Empty(store.Snapshot());
    }

    [Fact]
    public async Task TheAutoAllowSaysWhyInTheLog()
    {
        WorkBuddyAlways.Remember(@"C:\Work\app", "Read", _home);
        var log = new ListLogger();
        var store = Store(log);
        await ClaudeHook.HandleWorkBuddyAsync(Request("Read"), WidgetConfig(), store, Sessions(), CancellationToken.None, homeDir: _home);
        Assert.Contains(log.Lines, l => l.Contains("allowed without a card") && l.Contains("Read"));
    }

    private sealed class ListLogger : ILogger<ApprovalStore>
    {
        public readonly List<string> Lines = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines) Lines.Add(formatter(state, exception));
        }
    }
}
