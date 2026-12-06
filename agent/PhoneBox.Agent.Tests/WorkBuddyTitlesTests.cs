using System.Text;
using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

[Collection("WorkBuddy names")] // ReadWorkBuddy goes through the static WorkBuddyTitles cache (see WorkBuddyNamesTests)
public sealed class WorkBuddyTitlesTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("phonebox-workbuddy-titles-").FullName;
    private readonly long _now = 1_800_000_000_000;

    public WorkBuddyTitlesTests()
    {
        // the transcript listing is cached for half a minute in a real run; a test writes and reads at once
        SessionMonitor.ForgetWorkBuddyDiscovery();
    }

    /// <summary>Writes the snapshot the way WorkBuddy saves it: one items array under a per-user
    /// uuid folder, each item a chat the sidebar lists.</summary>
    private void Snapshot(params (string Id, string Title)[] items)
    {
        var dir = Path.Combine(_home, ".workbuddy", "6081763b-0ce3-4c1a-b3ae-fa4369c2c3df");
        Directory.CreateDirectory(dir);
        var list = items.Select(i => (object)new { id = i.Id, title = i.Title, kind = "task", state = "idle" }).ToList();
        File.WriteAllText(Path.Combine(dir, "sidebar-list-snapshot.json"),
            JsonSerializer.Serialize(new { version = 3, savedAt = 1L, items = list }));
    }

    /// <summary>A transcript moved to a fixed time, same shape the fallback tests write.</summary>
    private void Write(string workspace, string sessionId, long writtenAt, params string[] records)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "projects", workspace));
        File.WriteAllText(Path.Combine(dir.FullName, sessionId + ".jsonl"),
            string.Join('\n', records) + "\n", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(Path.Combine(dir.FullName, sessionId + ".jsonl"),
            DateTimeOffset.FromUnixTimeMilliseconds(writtenAt).UtcDateTime);
    }

    private static string Record(string type, string? cwd, string extra = "") =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["type"] = type,
            ["sessionId"] = "x",
            ["cwd"] = cwd,
            ["timestamp"] = 1,
        }).TrimEnd('}') + extra + "}";

    [Fact]
    public void ReadsTheChatTitleBySessionId()
    {
        Snapshot(("84731045-a62c-4ad4-8365-009159cf302f", "查看GitHub分支的维护者反馈"));
        Assert.Equal("查看GitHub分支的维护者反馈", WorkBuddyTitles.For("84731045-a62c-4ad4-8365-009159cf302f", _home));
    }

    [Fact]
    public void NullForAnUnlistedChat()
    {
        Snapshot(("aaaaaaaa-1111-2222-3333-444444444444", "别的会话"));
        Assert.Null(WorkBuddyTitles.For("84731045-a62c-4ad4-8365-009159cf302f", _home));
        Assert.Null(WorkBuddyTitles.For(null, _home));
    }

    [Fact]
    public void PicksUpANewTitleWithoutARestart()
    {
        Snapshot(("s1", "第一个标题"));
        Assert.Equal("第一个标题", WorkBuddyTitles.For("s1", _home));
        // re-write whole: the serializer escapes non-ASCII, so a string Replace on the
        // file text would never land; the fresh write alone moves the stamp
        Snapshot(("s1", "改过的标题"));
        Assert.Equal("改过的标题", WorkBuddyTitles.For("s1", _home));
    }

    [Fact]
    public void BrokenSnapshotKeepsTheOldTitles()
    {
        Snapshot(("s1", "好标题"));
        Assert.Equal("好标题", WorkBuddyTitles.For("s1", _home));
        var file = Path.Combine(_home, ".workbuddy", "6081763b-0ce3-4c1a-b3ae-fa4369c2c3df", "sidebar-list-snapshot.json");
        File.WriteAllText(file, "{ not json");
        File.SetLastWriteTimeUtc(file, DateTimeOffset.FromUnixTimeMilliseconds(_now).UtcDateTime);
        // an unreadable snapshot is not a refresh: the old titles stay until a readable write lands
        Assert.Equal("好标题", WorkBuddyTitles.For("s1", _home));
        File.WriteAllText(file, JsonSerializer.Serialize(new { version = 3, items = new[] { new { id = "s1", title = "新标题" } } }));
        Assert.Equal("新标题", WorkBuddyTitles.For("s1", _home));
    }

    [Fact]
    public void TheAiTitleRecordAnswersItsOwnWord()
    {
        using var doc = JsonDocument.Parse("""{"type":"ai-title","aiTitle":"新会话标题","sessionId":"s1"}""");
        Assert.Equal("新会话标题", WorkBuddyTitles.TitleOfRecord(doc.RootElement));
        using var none = JsonDocument.Parse("""{"type":"ai-title"}""");
        Assert.Null(WorkBuddyTitles.TitleOfRecord(none.RootElement));
    }

    /// <summary>The end-to-end shape the bug lives in: a chat in a workspace nobody named is shown
    /// by its folder name today. With the snapshot in place the row carries the chat's title.</summary>
    [Fact]
    public void AChatInAnUnnamedWorkspaceIsNamedByItsSnapshotTitle()
    {
        const string id = "84731045-a62c-4ad4-8365-009159cf302f";
        Snapshot((id, "查看GitHub分支的维护者反馈"));
        // a transcript mid-turn, written a minute ago: busy, and in need of a name
        Write("d-work-2026-12-07-05-54-51", id, _now - 60_000,
            Record("message", "D:/work/2026-12-07-05-54-51"));
        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now));
        Assert.Equal("查看GitHub分支的维护者反馈", row.Name);
        Assert.Equal("busy", row.Status);
    }

    /// <summary>The ai-title record in the tail names the chat even without the snapshot: the
    /// transcript is the fresher source, and a chat titled moments ago is covered before the
    /// snapshot's save cadence catches up.</summary>
    [Fact]
    public void AChatIsNamedByTheTailAiTitleWithoutASnapshot()
    {
        const string id = "aaaaaaaa-bbbb-cccc-dddd-eeeeffff0001";
        Write("d-work-2026-12-07-06-00-00", id, _now - 60_000,
            Record("message", "D:/work/2026-12-07-06-00-00"),
            """{"type":"ai-title","aiTitle":"尾部标题生效","timestamp":1}""");
        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now));
        Assert.Equal("尾部标题生效", row.Name);
    }

    /// <summary>The workspace you named yourself still wins: a display name outranks the chat's
    /// own title, both in the transcript row and in a status-file row.</summary>
    [Fact]
    public void AWorkspaceDisplayNameStillWins()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy"));
        var workspaces = new Dictionary<string, object>
        {
            ["d:/work/named"] = new { id = "d:/work/named", path = "D:/work/named", displayName = "季度报告整理" },
        };
        File.WriteAllText(Path.Combine(dir.FullName, "workspace-display-names.json"),
            JsonSerializer.Serialize(new { version = 1, workspaces }));
        const string id = "aaaaaaaa-bbbb-cccc-dddd-eeeeffff0002";
        Snapshot((id, "快照标题"));
        Write("d-work-named", id, _now - 60_000,
            Record("message", "D:/work/named"),
            """{"type":"ai-title","aiTitle":"快照标题","timestamp":1}""");
        var row = Assert.Single(SessionMonitor.ReadWorkBuddy(_home, _ => false, nowMs: _now));
        Assert.Equal("季度报告整理", row.Name);
    }

    /// <summary>A snapshot under a second user folder, written later, is the one read: the newest
    /// snapshot on the machine is the app's current user, whatever folder it lives in.</summary>
    [Fact]
    public void TheNewestUserFoldersSnapshotIsTheOneRead()
    {
        var old = Path.Combine(_home, ".workbuddy", "00000000-0000-0000-0000-000000000000", "sidebar-list-snapshot.json");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        File.WriteAllText(old, JsonSerializer.Serialize(new { version = 3, items = new[] { new { id = "s1", title = "旧用户的快照" } } }));
        var later = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(old, later - TimeSpan.FromDays(30));
        // the newest snapshot wins, and the lookup keeps whatever home it was asked about
        Snapshot(("s1", "当前用户的快照"));
        Assert.Equal("当前用户的快照", WorkBuddyTitles.For("s1", _home));
    }

    public void Dispose()
    {
        try { Directory.Delete(_home, true); } catch { }
    }
}
