using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

public sealed class WorkBuddyTasksTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("phonebox-workbuddy-tasks-").FullName;

    [Fact]
    public void CountsCompletedAndNamesTheRunningStep()
    {
        var dir = TaskDir("fixture");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Read the spreadsheet","status":"completed","id":"1"}
            """);
        File.WriteAllText(Path.Combine(dir, "2.json"), """
            {"subject":"Sum the quarter","status":"in_progress","id":"2"}
            """);
        File.WriteAllText(Path.Combine(dir, "3.json"), """
            {"subject":"Write the summary","status":"pending","id":"3"}
            """);

        var progress = WorkBuddyTasks.For("fixture", _home, titles: true);
        Assert.NotNull(progress);
        Assert.Equal(1, progress!.Value.Done);
        Assert.Equal(3, progress.Value.Total);
        Assert.Equal("Sum the quarter", progress.Value.Current);
    }

    [Fact]
    public void NoFolderForTheChatReadsAsNoList()
    {
        // the usual path: a chat that never used the task list has no folder at all,
        // and that must stay a plain "nothing to show" rather than an exception or 0/0
        Assert.Null(WorkBuddyTasks.For("never-used", _home));
    }

    [Fact]
    public void AFolderWithNoTaskInItReadsAsNoList()
    {
        TaskDir("empty");
        // a list of nothing gives the phone no denominator to draw, so it says nothing
        // instead of posing as a finished "0 of 0"
        Assert.Null(WorkBuddyTasks.For("empty", _home));
    }

    [Fact]
    public void OneBrokenFileDoesNotCostTheRestOfTheList()
    {
        var dir = TaskDir("broken");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Read the spreadsheet","status":"completed","id":"1"}
            """);
        // a file caught mid-write: the phone still gets the tasks that did parse
        File.WriteAllText(Path.Combine(dir, "2.json"), "{broken");
        File.WriteAllText(Path.Combine(dir, "3.json"), """
            {"subject":"Write the summary","status":"pending","id":"3"}
            """);

        var progress = WorkBuddyTasks.For("broken", _home, titles: true);
        Assert.NotNull(progress);
        Assert.Equal(1, progress!.Value.Done);
        Assert.Equal(2, progress.Value.Total);
        Assert.Null(progress.Value.Current);
    }

    [Fact]
    public void TheDescriptionNeverReachesTheProgress()
    {
        var dir = TaskDir("private");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Look something up","description":"SECRET-TOKEN-123","status":"in_progress","id":"1"}
            """);

        var progress = WorkBuddyTasks.For("private", _home, titles: true);
        Assert.NotNull(progress);
        // the description is where a chat puts its long, sometimes private text: only the
        // subject and the state may leave this computer
        Assert.Equal("Look something up", progress!.Value.Current);
        Assert.DoesNotContain("SECRET-TOKEN-123", progress.Value.Current);
        Assert.DoesNotContain("SECRET-TOKEN-123", progress.Value.ToString());
    }

    [Fact]
    public void ALongSubjectIsClippedForThePhone()
    {
        var dir = TaskDir("long");
        var subject = new string('任', 60);
        File.WriteAllText(Path.Combine(dir, "1.json"), $$"""
            {"subject":"{{subject}}","status":"in_progress","id":"1"}
            """);

        var progress = WorkBuddyTasks.For("long", _home, titles: true);
        Assert.NotNull(progress);
        // the card shows a line of text, not a paragraph: 40 characters, then the ellipsis
        Assert.Equal(new string('任', 40) + "…", progress!.Value.Current);
        Assert.EndsWith("…", progress.Value.Current);
    }

    [Fact]
    public void TheStepTouchedLastIsTheOneNamed()
    {
        // a list can hold more than one step in progress, and the file order says nothing about
        // which the chat is on: the one updated last is the only honest answer
        var dir = TaskDir("parallel");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Older step","status":"in_progress","id":"1","updatedAt":100}
            """);
        File.WriteAllText(Path.Combine(dir, "2.json"), """
            {"subject":"Newer step","status":"in_progress","id":"2","updatedAt":200}
            """);

        var progress = WorkBuddyTasks.For("parallel", _home, titles: true);
        Assert.NotNull(progress);
        Assert.Equal(2, progress!.Value.Total);
        Assert.Equal("Newer step", progress.Value.Current);
    }

    [Fact]
    public void AStepWithoutAnUpdatedStampNeverBeatsAStampedOne()
    {
        // a list written before the field existed must not win on a missing stamp alone
        var dir = TaskDir("unstamped");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Unstamped step","status":"in_progress","id":"1"}
            """);
        File.WriteAllText(Path.Combine(dir, "2.json"), """
            {"subject":"Stamped step","status":"in_progress","id":"2","updatedAt":1}
            """);

        Assert.Equal("Stamped step", WorkBuddyTasks.For("unstamped", _home, titles: true)?.Current);
    }

    [Fact]
    public void ATeamChatIsFoundByItsTeamsLeadSession()
    {
        // a chat run as a team writes its list under the team's name, so the session id alone
        // finds nothing; the team config is the only thing that ties the two together
        var dir = TaskDir("squad");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Read the spreadsheet","status":"completed","id":"1"}
            """);
        Team("squad", "3f2b7a1c-team");

        var progress = WorkBuddyTasks.For("3f2b7a1c-team", _home);
        Assert.NotNull(progress);
        Assert.Equal(1, progress!.Value.Done);
        Assert.Equal(1, progress.Value.Total);
    }

    [Fact]
    public void NoChatFolderAndNoTeamFolderReadsAsNoList()
    {
        // a home that has never run a team has no teams folder at all: the lookup has to
        // come back empty instead of throwing on the walk
        Assert.Null(WorkBuddyTasks.For("3f2b7a1c-team", _home));
    }

    [Fact]
    public void ABrokenTeamConfigDoesNotHideTheOtherTeams()
    {
        var dir = TaskDir("good");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Sum the quarter","status":"in_progress","id":"1"}
            """);
        // a config caught mid-write sits beside a readable one: the chat still resolves
        var broken = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "teams", "bad")).FullName;
        File.WriteAllText(Path.Combine(broken, "config.json"), "{broken");
        Team("good", "9c1d4e2f-team");

        var progress = WorkBuddyTasks.For("9c1d4e2f-team", _home, titles: true);
        Assert.NotNull(progress);
        Assert.Equal("Sum the quarter", progress!.Value.Current);
    }

    [Fact]
    public void ATeamAddedBesideABrokenOneStillAppears()
    {
        // the warm-cache path: a map is already cached from a settled read, then a second team is added next to a
        // config that is caught mid-write. The read cannot settle, so it is not cached — but the team it did read must
        // still answer, or adding a team while a neighbour is broken would hide it until that neighbour is fixed.
        var first = TaskDir("first");
        File.WriteAllText(Path.Combine(first, "1.json"), """
            {"subject":"Sum the quarter","status":"completed","id":"1"}
            """);
        Team("first", "1a1b1c1d-team");
        Assert.NotNull(WorkBuddyTasks.For("1a1b1c1d-team", _home)); // seeds the cache with "first"

        var second = TaskDir("second");
        File.WriteAllText(Path.Combine(second, "1.json"), """
            {"subject":"Draft the summary","status":"in_progress","id":"1"}
            """);
        Team("second", "2b2b2b2b-team");
        var broken = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "teams", "broken")).FullName;
        File.WriteAllText(Path.Combine(broken, "config.json"), "{half");

        // the team added during an unsettled read answers for this call
        var progress = WorkBuddyTasks.For("2b2b2b2b-team", _home, titles: true);
        Assert.NotNull(progress);
        Assert.Equal("Draft the summary", progress!.Value.Current);
        // and the team the cache already knew about is still answered, not lost with the failed read
        Assert.NotNull(WorkBuddyTasks.For("1a1b1c1d-team", _home));
    }

    [Fact]
    public void TheChatsOwnFolderWinsOverATeamOfTheSameName()
    {
        // a team folder is shared by every chat that ran in that team, so the chat's own list
        // is the more specific answer whenever both exist
        var own = TaskDir("4a5b6c7d-session");
        File.WriteAllText(Path.Combine(own, "1.json"), """
            {"subject":"Own task","status":"completed","id":"1"}
            """);
        var team = TaskDir("squad");
        File.WriteAllText(Path.Combine(team, "1.json"), """
            {"subject":"Team task","status":"pending","id":"1"}
            """);
        File.WriteAllText(Path.Combine(team, "2.json"), """
            {"subject":"Team task two","status":"pending","id":"2"}
            """);
        Team("squad", "4a5b6c7d-session");

        var progress = WorkBuddyTasks.For("4a5b6c7d-session", _home);
        Assert.NotNull(progress);
        Assert.Equal(1, progress!.Value.Total);
        Assert.Equal(1, progress.Value.Done);
    }

    [Fact]
    public void TheLeadSessionMatchesWhateverItsCase()
    {
        var dir = TaskDir("squad");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Read the spreadsheet","status":"completed","id":"1"}
            """);
        // the id is a UUID, so its case carries no meaning: a config that spelled it differently
        // must still find the chat
        Team("squad", "3F2B7A1C-TEAM");

        Assert.NotNull(WorkBuddyTasks.For("3f2b7a1c-team", _home));
        Assert.NotNull(WorkBuddyTasks.For("3F2B7A1C-TEAM", _home));
    }

    [Fact]
    public void ProgressIsOffUntilTheSettingTurnsItOn()
    {
        // a task list is the chat's own plan of what you are working on, so it stays on this
        // computer until asked for — like the sessions it belongs to
        Assert.False(new ConfigStore(Path.Combine(_home, "config.json")).Get().WorkBuddy.ShowProgress);
    }

    /// <summary>The second switch: the subject is a sentence the chat wrote, so it is dropped while the count — a
    /// number, naming nothing — is still shared. Both switches off is the separate case covered below.</summary>
    [Fact]
    public void TitlesOffKeepsTheCountAndDropsTheSubject()
    {
        var dir = TaskDir("fixture");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Read the spreadsheet","status":"completed","id":"1"}
            """);
        File.WriteAllText(Path.Combine(dir, "2.json"), """
            {"subject":"Sum the quarter","status":"in_progress","id":"2"}
            """);

        var progress = WorkBuddyTasks.For("fixture", _home, titles: false);
        Assert.NotNull(progress);
        // "3/7" is drawn from these two and they must survive: the row still has to show how far the chat got
        Assert.Equal(1, progress!.Value.Done);
        Assert.Equal(2, progress.Value.Total);
        Assert.Null(progress.Value.Current);
    }

    [Fact]
    public void TitlesOnCarriesTheSubject()
    {
        var dir = TaskDir("fixture");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Sum the quarter","status":"in_progress","id":"1"}
            """);

        var progress = WorkBuddyTasks.For("fixture", _home, titles: true);
        Assert.Equal("Sum the quarter", progress!.Value.Current);
    }

    /// <summary>A step file far larger than any real one is skipped unread rather than parsed on every frame.</summary>
    [Fact]
    public void AStepFileOverTheSizeCapIsSkipped()
    {
        var dir = TaskDir("huge");
        // a description padded past the cap: one task beside it still answers, so the skip is visible as a count
        var padding = new string('x', 300 * 1024);
        File.WriteAllText(Path.Combine(dir, "1.json"), $$"""
            {"subject":"Padded step","description":"{{padding}}","status":"in_progress","id":"1"}
            """);
        File.WriteAllText(Path.Combine(dir, "2.json"), """
            {"subject":"Small step","status":"completed","id":"2"}
            """);

        var progress = WorkBuddyTasks.For("huge", _home);
        Assert.NotNull(progress);
        Assert.Equal(1, progress!.Value.Total);
        Assert.Equal(1, progress.Value.Done);
        // the oversized step is not counted, so its subject is not the one named either
        Assert.Null(progress.Value.Current);
    }

    [Fact]
    public void TheWorkDataCarriesNoProgressWhileTheSettingIsOff()
    {
        var dir = TaskDir("fixture");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Read the spreadsheet","status":"completed","id":"1"}
            """);
        var cfg = new ConfigStore(ConfigFile(showProgress: false));
        var monitor = new SessionMonitor(NullLogger<SessionMonitor>.Instance, cfg) { Sessions = [WorkRow()] };

        // the tasks are there and readable: what keeps them off the phone is the switch alone
        Assert.Empty(ProgressOf(WorkFeed.Build(monitor, GitHub(), cfg.Get().WorkBuddy, homeDir: _home)).EnumerateObject());
    }

    [Fact]
    public void TheWorkDataCarriesProgressUnderTheRowId()
    {
        var dir = TaskDir("fixture");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Read the spreadsheet","status":"completed","id":"1"}
            """);
        File.WriteAllText(Path.Combine(dir, "2.json"), """
            {"subject":"Sum the quarter","status":"in_progress","id":"2"}
            """);
        var cfg = new ConfigStore(ConfigFile(showProgress: true, titles: true));
        var monitor = new SessionMonitor(NullLogger<SessionMonitor>.Instance, cfg) { Sessions = [WorkRow()] };

        // the key is the id the phone already has the chat under, so it needs no second lookup
        var entry = ProgressOf(WorkFeed.Build(monitor, GitHub(), cfg.Get().WorkBuddy, homeDir: _home)).GetProperty("workbuddy:fixture");
        Assert.Equal(1, entry.GetProperty("done").GetInt32());
        Assert.Equal(2, entry.GetProperty("total").GetInt32());
        Assert.Equal("Sum the quarter", entry.GetProperty("current").GetString());
    }

    /// <summary>The two switches, end to end as the phone reads them: progress on and titles off must still deliver
    /// the numbers the row draws "3/7" from, and must deliver no subject.</summary>
    [Fact]
    public void TheWorkDataCarriesTheCountButNoSubjectWhileTitlesAreOff()
    {
        var dir = TaskDir("fixture");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Read the spreadsheet","status":"completed","id":"1"}
            """);
        File.WriteAllText(Path.Combine(dir, "2.json"), """
            {"subject":"Sum the quarter","status":"in_progress","id":"2"}
            """);
        var cfg = new ConfigStore(ConfigFile(showProgress: true, titles: false));
        var monitor = new SessionMonitor(NullLogger<SessionMonitor>.Instance, cfg) { Sessions = [WorkRow()] };

        var entry = ProgressOf(WorkFeed.Build(monitor, GitHub(), cfg.Get().WorkBuddy, homeDir: _home)).GetProperty("workbuddy:fixture");
        Assert.Equal(1, entry.GetProperty("done").GetInt32());
        Assert.Equal(2, entry.GetProperty("total").GetInt32());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("current").ValueKind);
        // the subject reached nothing else in the frame either
        Assert.DoesNotContain("Sum the quarter", JsonSerializer.Serialize(WorkFeed.Build(monitor, GitHub(), cfg.Get().WorkBuddy, homeDir: _home)));
    }

    /// <summary>The session id comes from a status file and becomes a folder name: an id that could climb out of
    /// ~/.workbuddy/tasks is refused, not cleaned up, because a "fixed up" id would list another folder's tasks as
    /// this chat's own.</summary>
    [Theory]
    [InlineData("..")]
    [InlineData("../tasks/fixture")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData("C:secret")]
    public void ASessionIdThatCouldLeaveTheTasksFolderIsRefused(string sessionId)
    {
        var dir = TaskDir("fixture");
        File.WriteAllText(Path.Combine(dir, "1.json"), """
            {"subject":"Read the spreadsheet","status":"completed","id":"1"}
            """);

        // the folder is there and readable: what keeps it off this id is the shape of the id alone
        Assert.NotNull(WorkBuddyTasks.For("fixture", _home));
        Assert.Null(WorkBuddyTasks.For(sessionId, _home));
    }

    [Fact]
    public void AHandEditedZeroLeavesProgressOffAndTheRestOfTheFileIntact()
    {
        // a boolean a person typed by hand can be 0. Without the opt-in converter the whole document fails to
        // deserialise, so the neighbouring "sessions": true is lost along with it and the previous config stays
        // in force; with it the zero is simply off and the rest of the file reads as written.
        var path = Path.Combine(_home, "hand-edited.json");
        File.WriteAllText(path, """{"workbuddy":{"sessions":true,"showProgress":0}}""");

        var workBuddy = new ConfigStore(path).Get().WorkBuddy;
        Assert.False(workBuddy.ShowProgress);
        Assert.True(workBuddy.Sessions);
    }

    private string TaskDir(string sessionId) =>
        Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "tasks", sessionId)).FullName;

    private void Team(string name, string leadSessionId)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "teams", name)).FullName;
        File.WriteAllText(Path.Combine(dir, "config.json"), $$"""
            {"name":"{{name}}","leadSessionId":"{{leadSessionId}}"}
            """);
    }

    /// <summary>A config file of its own per test: ConfigStore watches the path, so a shared one would leak settings.</summary>
    private string ConfigFile(bool showProgress, bool titles = true, string name = "config.json")
    {
        var path = Path.Combine(_home, name);
        // built by concatenation: a raw interpolated literal cannot hold this many braces without escaping them
        File.WriteAllText(path, "{\"workbuddy\":{\"sessions\":true,\"showProgress\":" + (showProgress ? "true" : "false")
            + ",\"shareSessionTitles\":" + (titles ? "true" : "false") + "}}");
        return path;
    }

    private static AgentSession WorkRow() =>
        new("workbuddy:fixture", "workbuddy", "fixture", "project", "idle", null, 0, 0);

    private static GitHubMonitor GitHub() => new(NullLogger<GitHubMonitor>.Instance);

    /// <summary>The progress block of the work payload as the phone reads it, after a real serialisation.</summary>
    private static JsonElement ProgressOf(object work)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(work, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        return doc.RootElement.GetProperty("progress").Clone();
    }

    public void Dispose() => Directory.Delete(_home, recursive: true);
}
