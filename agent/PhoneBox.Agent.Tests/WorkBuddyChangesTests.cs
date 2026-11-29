using System.Text;
using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// The change summary a finished chat shows: what a turn did, never where it did it. Every test works on its own
/// temporary home, so the real ~/.workbuddy is never read.
/// </summary>
public sealed class WorkBuddyChangesTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("phonebox-workbuddy-changes-").FullName;

    private string Record(string conversationId, string json)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy", "changes-index")).FullName;
        var path = Path.Combine(dir, conversationId + ".json");
        File.WriteAllText(path, json);
        return path;
    }

    private static string Entry(string id, long at, string files) => $$"""
        {"id":"{{id}}","conversationId":"c","summary":"1 个文件变更，+31 −0","files":[{{files}}],
         "fileCount":1,"additions":31,"deletions":0,"createdAt":{{at}}}
        """;

    /// <summary>A file entry as the tool writes it. The path is JSON-encoded rather than pasted in: a Windows path is
    /// mostly backslashes, and an escaped one pasted raw would build a document the tool itself would never write.</summary>
    private static string FileEntry(string path, string action, long add, long del) =>
        $$"""
        {"filePath":{{JsonSerializer.Serialize(path)}},"action":"{{action}}","additions":{{add}},"deletions":{{del}}}
        """;

    [Fact]
    public void ReadsTheNewestChangeOfAConversation()
    {
        Record("conv-1", $$"""
            {"version":2,"changes":[{{Entry("a", 1000, FileEntry(@"D:\work\report.md", "create", 31, 0))}}]}
            """);

        var change = WorkBuddyChanges.Latest("conv-1", _home);
        Assert.NotNull(change);
        Assert.Equal(1, change!.Files);
        Assert.Equal(31, change.Additions);
        Assert.Equal(0, change.Deletions);
        Assert.Equal("report.md", Assert.Single(change.Names).Name);
    }

    /// <summary>The newest entry wins, not the last one written: entries are appended but the file belongs to another
    /// program, and a rewritten file could hold them in any order.</summary>
    [Fact]
    public void TheNewestEntryWinsOverTheLastOneWritten()
    {
        Record("conv-1", $$"""
            {"version":2,"changes":[
              {{Entry("new", 5000, FileEntry("/home/me/later.ts", "modify", 10, 2))}},
              {{Entry("old", 1000, FileEntry("/home/me/earlier.ts", "create", 1, 0))}}]}
            """);

        var change = WorkBuddyChanges.Latest("conv-1", _home);
        Assert.Equal(5000, change!.At);
        Assert.Equal("later.ts", Assert.Single(change.Names).Name);
    }

    /// <summary>A recorded path is the full path on this computer and names the user's home folder: only the file's own
    /// name may leave here, whatever separators the tool used.</summary>
    [Theory]
    [InlineData(@"D:\WorkBuddy Space\2026-11-26\.workbuddy\memory\2026-11-26.md", "2026-11-26.md")]
    [InlineData("/home/yuanlin/project/src/main.ts", "main.ts")]
    [InlineData(@"C:\Users\someone\AppData\Roaming\app\settings.json", "settings.json")]
    [InlineData("bare.md", "bare.md")]
    public void OnlyTheFilesOwnNameIsKept(string path, string expected)
    {
        Record("conv-1", $$"""
            {"version":2,"changes":[{{Entry("a", 1000, FileEntry(path, "create", 5, 0))}}]}
            """);

        var change = WorkBuddyChanges.Latest("conv-1", _home);
        Assert.Equal(expected, Assert.Single(change!.Names).Name);
        // no fragment of the folder may survive anywhere in what the phone is handed
        var json = JsonSerializer.Serialize(change);
        Assert.DoesNotContain("yuanlin", json);
        Assert.DoesNotContain("WorkBuddy Space", json);
        Assert.DoesNotContain("Users", json);
    }

    [Fact]
    public void AChangeThatTouchedNoFileSaysNothing()
    {
        Record("conv-1", """{"version":2,"changes":[]}""");
        Assert.Null(WorkBuddyChanges.Latest("conv-1", _home));

        // an entry whose file list is empty is a request that changed nothing, not a summary of 0 files
        Record("conv-2", """{"version":2,"changes":[{"id":"a","files":[],"fileCount":0,"createdAt":1}]}""");
        Assert.Null(WorkBuddyChanges.Latest("conv-2", _home));
    }

    /// <summary>The newest entry is the answer even when it touched nothing. Skipping an empty entry would show the
    /// previous turn's counts and read as "this turn changed a file" when this turn changed none.</summary>
    [Fact]
    public void AnEmptyNewestEntryDoesNotFallBackToAnOlderOne()
    {
        Record("conv-1", $$"""
            {"version":2,"changes":[
              {{Entry("old", 1000, FileEntry("/home/me/earlier.ts", "create", 1, 0))}},
              {"id":"new","files":[],"fileCount":0,"createdAt":5000}]}
            """);

        Assert.Null(WorkBuddyChanges.Latest("conv-1", _home));
    }

    /// <summary>A record being rewritten by WorkBuddy itself, and one an older version wrote in another shape, both
    /// answer "nothing to show" rather than throwing into the session reader.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"version":2}""")]
    [InlineData("""{"version":2,"changes":"not an array"}""")]
    [InlineData("""{"version":2,"changes":[{"files":[{"filePath":null}]}]}""")]
    public void ABrokenRecordReadsAsNoSummary(string json)
    {
        Record("broken", json);
        Assert.Null(WorkBuddyChanges.Latest("broken", _home));
    }

    [Fact]
    public void AMissingRecordAndAMissingFolderBothReadAsNoSummary()
    {
        Assert.Null(WorkBuddyChanges.Latest("never-written", _home));
        Assert.Null(WorkBuddyChanges.Latest("", _home));
        Assert.Null(WorkBuddyChanges.Latest(null, _home));
        Assert.Null(WorkBuddyChanges.Latest("x", Path.Combine(_home, "no-such-home")));
    }

    /// <summary>The id becomes part of a path. An id that could climb out of changes-index is refused outright: a
    /// "cleaned up" id would quietly read a record that belongs to something else.</summary>
    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData("C:secret")]
    public void AnIdThatCouldLeaveTheFolderIsRefused(string sessionId)
    {
        Assert.Null(WorkBuddyChanges.Latest(sessionId, _home));
    }

    /// <summary>The counts the record carries are the tool's own; an older record without them is summed from its
    /// files so the row still reads "changed 2 files · +12 −3" instead of nothing.</summary>
    [Fact]
    public void CountsComeFromTheRecordAndFallBackToItsFiles()
    {
        Record("with-counts", $$"""
            {"version":2,"changes":[{"files":[{{FileEntry("/a/one.ts", "modify", 12, 3)}}],
              "fileCount":1,"additions":12,"deletions":3,"createdAt":1}]}
            """);
        var withCounts = WorkBuddyChanges.Latest("with-counts", _home)!;
        Assert.Equal(1, withCounts.Files);
        Assert.Equal(12, withCounts.Additions);
        Assert.Equal(3, withCounts.Deletions);

        // no counts in the record: summed from the files that are there
        Record("no-counts", $$"""
            {"version":2,"changes":[{"files":[{{FileEntry("/a/one.ts", "modify", 8, 1)}},{{FileEntry("/a/two.ts", "create", 4, 2)}}],
              "createdAt":1}]}
            """);
        var summed = WorkBuddyChanges.Latest("no-counts", _home)!;
        Assert.Equal(2, summed.Files);
        Assert.Equal(12, summed.Additions);
        Assert.Equal(3, summed.Deletions);
    }

    /// <summary>Diff text and the tool's own summary sentence never reach the phone: a count says what happened, the
    /// text of someone's work does not belong there.</summary>
    [Fact]
    public void DiffTextAndTheSummarySentenceAreNotCarried()
    {
        Record("conv-1", """
            {"version":2,"changes":[{"files":[
                {"filePath":"/a/secret-plan.md","action":"modify","additions":2,"deletions":1,
                 "diff":"PRIVATE DIFF TEXT","patch":"PRIVATE PATCH","content":"PRIVATE CONTENT"}],
              "summary":"PRIVATE SUMMARY","fileCount":1,"additions":2,"deletions":1,"createdAt":1}]}
            """);

        var change = WorkBuddyChanges.Latest("conv-1", _home)!;
        var json = JsonSerializer.Serialize(change);
        Assert.DoesNotContain("PRIVATE", json);
        // the file name itself is fine: it is what the user asked to see
        Assert.Equal("secret-plan.md", Assert.Single(change.Names).Name);
    }

    /// <summary>A large record, like the 490 KB ones real use leaves behind, is read without decoding the parts the
    /// phone never sees.</summary>
    [Fact]
    public void ALargeRecordIsReadWhole()
    {
        var files = string.Join(",", Enumerable.Range(0, 60)
            .Select(i => FileEntry($@"D:\WorkBuddy Space\proj\file{i}.ts", "modify", 10, 1)));
        Record("big", $$"""{"version":2,"changes":[{{Entry("a", 1000, files)}}]}""");
        var change = WorkBuddyChanges.Latest("big", _home);
        Assert.NotNull(change);
        Assert.Equal(60, change!.Files);
        Assert.Equal(60, change.Names.Count);
        Assert.Equal("file0.ts", change.Names[0].Name);
        Assert.Equal("file59.ts", change.Names[59].Name);
    }

    /// <summary>Exercise the internal parser directly, as the file reader does.</summary>
    [Fact]
    public void TheParserReadsWhatTheToolWrites()
    {
        var json = Encoding.UTF8.GetBytes($$"""
            {"version":2,"changes":[{{Entry("a", 1795682633912, FileEntry(@"D:\x\y\2026-11-26.md", "create", 31, 0))}}]}
            """);
        var change = WorkBuddyChanges.Parse(json);
        Assert.NotNull(change);
        Assert.Equal(1795682633912, change!.At);
        Assert.Equal("create", Assert.Single(change.Names).Action);
    }

    public void Dispose()
    {
        try { Directory.Delete(_home, recursive: true); } catch { }
    }
}
