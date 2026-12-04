using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// WorkBuddy's Elicitation hook (workBuddy.answerElicitations, off by default): a form or
/// question the chat puts up while its user is away is shown on the phone as a question card
/// with the option labels — the only text that leaves the computer — and the answer goes back
/// in a best-effort accept shape. Anything the parser does not recognize, a switch that is off,
/// no phone or no answer in time returns no output at all, so WorkBuddy's own form carries on.
/// </summary>
[Collection("Approval request expiry")] // shares the static PhoneLastSeen with ApprovalExpiryTests
public sealed class WorkBuddyElicitationTests : IDisposable
{
    private readonly long _phone = Interlocked.Read(ref ApprovalStore.PhoneLastSeen);
    private readonly string _dir = Directory.CreateTempSubdirectory("pb-workbuddy-elicit-").FullName;
    private readonly PushStore _events;

    public WorkBuddyElicitationTests()
    {
        _events = new PushStore(NullLogger<PushStore>.Instance, Path.Combine(_dir, "events.json"));
        Interlocked.Exchange(ref ApprovalStore.PhoneLastSeen, long.MaxValue);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref ApprovalStore.PhoneLastSeen, _phone);
        _events.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();

    private ConfigStore Config(bool answerElicitations = true, bool phoneApprovals = true)
    {
        var path = Path.Combine(_dir, "config.json");
        static string B(bool b) => b ? "true" : "false";
        File.WriteAllText(path, "{\"workBuddy\":{\"phoneApprovals\":" + B(phoneApprovals)
            + ",\"answerElicitations\":" + B(answerElicitations) + ",\"onlyWhenAway\":false,\"timeoutSec\":30},"
            + "\"pages\":[{\"enabled\":true,\"widgets\":[{\"type\":\"sessions\",\"options\":{\"workBuddyApprovals\":true}}]}]}");
        return new ConfigStore(path);
    }

    private ApprovalStore Store() => new(_events, NullLogger<ApprovalStore>.Instance);
    private static SessionMonitor Sessions() => new(NullLogger<SessionMonitor>.Instance);

    private static async Task<Approval> CardAsync(ApprovalStore store)
    {
        for (var i = 0; i < 100; i++)
        {
            if (store.Snapshot() is [var card]) return card;
            await Task.Delay(20);
        }
        throw new TimeoutException("no card reached the phone");
    }

    [Fact]
    public void TheSwitchIsOffByDefault()
    {
        var w = new WorkBuddyConfig();
        Assert.False(w.AnswerElicitations);
        // a hand-edited 0 (or any other non-true value) reads as off, like ShowProgress's
        var path = Path.Combine(_dir, "hand.json");
        File.WriteAllText(path, "{\"workBuddy\":{\"answerElicitations\":0}}");
        Assert.False(new ConfigStore(path).Get().WorkBuddy.AnswerElicitations);
    }

    [Fact]
    public async Task AFormOfStringOptionsShowsItsChoices()
    {
        var store = Store();
        var asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"message":"Which framework?","options":["React","Vue"]}"""), Config(), store, Sessions(), CancellationToken.None);
        var card = await CardAsync(store);
        Assert.Equal("WorkBuddy", card.Source);
        Assert.Equal("question", card.Kind);
        Assert.Equal("Which framework?", card.Detail);
        Assert.Equal(new[] { "React", "Vue" }, card.Options!.Select(o => o.Label));
        Assert.Equal(card.Options.Select(o => o.Label), card.Options.Select(o => o.Value)); // labels are the answers
        Assert.False(store.Decide(card.Id, "allow")); // a question card takes an answer, not Allow
        Assert.True(store.Decide(card.Id, "answer", "Vue"));

        var output = JsonSerializer.SerializeToElement(await asking)!;
        // the assumed shape (no documented sample; called out in the PR notes)
        Assert.Equal("accept", output.GetProperty("elicit").GetProperty("action").GetString());
        Assert.Equal("Vue", output.GetProperty("elicit").GetProperty("content").GetString());
    }

    [Fact]
    public async Task AFormOfObjectOptionsKeepsOnlyTheLabels()
    {
        var store = Store();
        var asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"question":"Where?","options":[{"value":"C:\\Users\\me\\secret","label":"My folder"},{"name":"Opt 2"}]}"""),
            Config(), store, Sessions(), CancellationToken.None);
        var card = await CardAsync(store);
        Assert.Equal(new[] { "My folder", "Opt 2" }, card.Options!.Select(o => o.Label));
        Assert.DoesNotContain("C:", string.Join('\n', card.Options.Select(o => o.Value))); // a value never leaves
        Assert.True(store.Decide(card.Id, "answer", "Opt 2"));
        await asking;
}

    [Fact]
    public async Task AFormWithAPathLikeValueStillSendsItsLabel()
    {
        // the label travels because the user wrote it as the label; the value —
        // same text here — never reaches the card, and an object with only a
        // value and no label is not readable at all (the form falls back to
        // WorkBuddy's own UI)
        var store = Store();
        var asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"message":"Confirm?","options":[{"label":"/home/me/project","value":"C:\\private\\secret"}]}"""),
            Config(), store, Sessions(), CancellationToken.None);
        var card = await CardAsync(store);
        Assert.Equal(new[] { "/home/me/project" }, card.Options!.Select(o => o.Label));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(card.Options));
        Assert.True(store.Decide(card.Id, "answer", "/home/me/project"));
        await asking;
    }

    [Fact]
    public void AnEntryWithOnlyAValueIsNotReadable()
    {
        // a "value" is not a label: using it as one would put a path or a private
        // id on the phone. With no label to show, the shape answers nothing and
        // WorkBuddy's own form carries on
        var store = Store();
        var asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"message":"Where?","options":[{"value":"C:\\private\\secret"}]}"""),
            Config(), store, Sessions(), CancellationToken.None);
        Assert.Null(asking.Result);
    }

    [Fact]
    public async Task TheCardCarriesNoPathAndNoSessionIdentity()
    {
        // the cwd names the user's home folder and the session id names the chat:
        // neither leaves the computer, whatever the hook's input carries
        var store = Store();
        var asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"message":"Confirm?","cwd":"C:\\Users\\me\\work\\app","session_id":"chat-42","options":["Yes","No"]}"""),
            Config(), store, Sessions(), CancellationToken.None);
        var card = await CardAsync(store);
        var json = JsonSerializer.Serialize(card);
        Assert.DoesNotContain("Users", json);
        Assert.DoesNotContain("me\\work", json);
        Assert.Equal("", card.Cwd);
        Assert.True(store.Decide(card.Id, "answer", "Yes"));
        await asking;
    }

    [Fact]
    public async Task LongTextIsCut()
    {
        var store = Store();
        var longQuestion = new string('q', WorkBuddyElicitation.MaxQuestion + 50);
        var longLabel = new string('l', WorkBuddyElicitation.MaxLabel + 50);
        var json = """{"message":"Q","options":["L"]}""".Replace("Q", longQuestion).Replace("L", longLabel);
        var asking = WorkBuddyElicitation.HandleAsync(Json(json), Config(), store, Sessions(), CancellationToken.None);
        var card = await CardAsync(store);
        // the cut counts the ellipsis: the capped string is the stated cap long
        Assert.Equal(longQuestion[..(WorkBuddyElicitation.MaxQuestion - 1)] + "…", card.Detail);
        Assert.Equal(WorkBuddyElicitation.MaxQuestion, card.Detail.Length);
        Assert.Equal(longLabel[..(WorkBuddyElicitation.MaxLabel - 1)] + "…", card.Options![0].Label);
        Assert.Equal(WorkBuddyElicitation.MaxLabel, card.Options[0].Label.Length);
        Assert.True(store.Decide(card.Id, "answer", longLabel[..(WorkBuddyElicitation.MaxLabel - 1)] + "…"));
        await asking;
    }

    [Fact]
    public void LabelsThatCollideOnceCutAreNotShown()
    {
        // two distinct choices sharing their first 79 characters become one
        // string when cut: the card could not tell them apart, and silently
        // dropping one would take a real answer off the phone — so this form
        // is not one the handler can show, and WorkBuddy's own form carries
        // on. The shared prefix is MaxLabel - 1 long, so what is left after
        // the cut (one character + the ellipsis) is identical for both
        var store = Store();
        var shared = new string('x', WorkBuddyElicitation.MaxLabel - 1);
        var json = """{"message":"Pick?","options":[A,B]}"""
            .Replace("A", JsonSerializer.Serialize(shared + " first choice"))
            .Replace("B", JsonSerializer.Serialize(shared + " second choice"));
        var asking = WorkBuddyElicitation.HandleAsync(Json(json), Config(), store, Sessions(), CancellationToken.None);
        // no card, no wait: the answer is settled at once, not after the card's lifetime
        Assert.True(asking.Wait(TimeSpan.FromSeconds(5)), "the handler should settle at once");
        Assert.Null(asking.Result);
        Assert.Empty(store.Snapshot());
    }

    [Fact]
    public async Task MoreThanSixChoicesAreCut()
    {
        var store = Store();
        var options = Enumerable.Range(0, 8).Select(i => $"opt {i}");
        var json = """{"message":"Pick?","options":OPTS}""".Replace("OPTS", "[" + string.Join(",", options.Select(o => JsonSerializer.Serialize(o))) + "]");
        var asking = WorkBuddyElicitation.HandleAsync(Json(json), Config(), store, Sessions(), CancellationToken.None);
        var card = await CardAsync(store);
        Assert.Equal(WorkBuddyElicitation.MaxOptions, card.Options!.Length);
        Assert.True(store.Decide(card.Id, "answer", "opt 0"));
        await asking;
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"options":["x"]}""")] // no question text
    [InlineData("""{"message":"Q?","options":"nope"}""")] // options of another shape
    [InlineData("""{"message":42,"options":["x"]}""")] // the question is not a string
    [InlineData("""{"message":"Q?","options":[1,{"value":2}]}""")] // no readable entry at all
    public async Task AnUnrecognizedShapeLeavesTheFormToWorkBuddy(string input)
    {
        var store = Store();
        var asking = WorkBuddyElicitation.HandleAsync(Json(input), Config(), store, Sessions(), CancellationToken.None);
        Assert.Null(await asking);
        Assert.Empty(store.Snapshot());
    }

    [Fact]
    public async Task AFormWithoutChoicesTakesATypedAnswer()
    {
        var store = Store();
        var asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"message":"Describe the task"}"""), Config(), store, Sessions(), CancellationToken.None);
        var card = await CardAsync(store);
        Assert.Null(card.Options);
        Assert.True(card.Custom); // nothing to pick: the phone's text field is the form
        Assert.True(store.Decide(card.Id, "answer", "feed the cat"));
        var output = JsonSerializer.SerializeToElement(await asking)!;
        Assert.Equal("feed the cat", output.GetProperty("elicit").GetProperty("content").GetString());
    }

    [Fact]
    public async Task ChoicesComeWithATypedAnswerOnlyWhenTheFormAsksForOne()
    {
        var store = Store();
        var asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"message":"Q?","custom":true,"options":["Yes","No"]}"""), Config(), store, Sessions(), CancellationToken.None);
        var card = await CardAsync(store);
        Assert.NotNull(card.Options);
        Assert.True(card.Custom);
        Assert.True(store.Decide(card.Id, "answer", "Yes"));
        await asking;

        // without a free-text flag the same form is pick-only
        asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"message":"Q?","options":["Yes","No"]}"""), Config(), store, Sessions(), CancellationToken.None);
        card = await CardAsync(store);
        Assert.False(card.Custom);
        Assert.True(store.Decide(card.Id, "answer", "No"));
        await asking;
    }

    [Fact]
    public async Task WithTheSwitchOffThereIsNoCardAtAll()
    {
        var store = Store();
        var asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"message":"Q?","options":["a"]}"""), Config(answerElicitations: false), store, Sessions(), CancellationToken.None);
        Assert.Null(await asking);
        Assert.Empty(store.Snapshot());

        // the outer switch alone does not turn it on either
        asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"message":"Q?","options":["a"]}"""), Config(answerElicitations: false, phoneApprovals: true), store, Sessions(), CancellationToken.None);
        Assert.Null(await asking);
        Assert.Empty(store.Snapshot());
    }

    [Fact]
    public async Task NoAnswerLeavesTheFormToWorkBuddy()
    {
        var store = Store();
        var asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"message":"Q?","options":["a"]}"""), Config(), store, Sessions(), CancellationToken.None);
        await CardAsync(store);
        Interlocked.Exchange(ref ApprovalStore.PhoneLastSeen, 0); // no phone
        Assert.Null(await asking);
        Assert.Empty(store.Snapshot());
    }

    [Fact]
    public async Task TheTypedAnswerIsNeverLogged()
    {
        var log = new ListLogger<ApprovalStore>();
        var store = new ApprovalStore(_events, log);
        var asking = WorkBuddyElicitation.HandleAsync(
            Json("""{"message":"Describe the task"}"""), Config(), store, Sessions(), CancellationToken.None);
        var card = await CardAsync(store);
        Assert.True(store.Decide(card.Id, "answer", "secret plan: move the backup offsite"));
        await asking;

        Assert.NotEmpty(log.Lines);
        Assert.DoesNotContain(log.Lines, l => l.Contains("secret plan"));
        // the question text is on the card the phone already saw, so it is fine to carry it
    }
}
