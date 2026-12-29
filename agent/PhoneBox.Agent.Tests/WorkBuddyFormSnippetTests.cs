using System.Text.Json;
using System.Text.Json.Nodes;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// WorkBuddy's Elicitation hook is set up by hand — PhoneBox does not write it. These tests
/// cover the generated JSON snippet (it names the agent's port) and the read-only check
/// (found / portMatches / shapeOk, each null when it cannot be determined).
/// </summary>
public sealed class WorkBuddyFormSnippetTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pb-form-snippet-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string ElicitationJson(int port, string? type = "command")
    {
        var typeLine = type is null ? "" : $"        \"type\": \"{type}\",\n";
        return $$"""
            {
              "hooks": {
                "Elicitation": [
                  {
                    "hooks": [
                      {
            {{typeLine}}        "command": "curl -s --noproxy 127.0.0.1 --max-time 3600 -X POST http://127.0.0.1:{{port}}/api/hooks/workbuddy/elicitation -H \"Content-Type: application/json\" --data-binary \"@-\""
                      }
                    ]
                  }
                ]
              }
            }
            """;
    }

    private string WriteSettings(int port, string? name = null, string? type = "command")
    {
        var path = Path.Combine(_dir, name ?? $"settings-{port}.json");
        File.WriteAllText(path, ElicitationJson(port, type));
        return path;
    }

    [Fact]
    public void ForPortNamesTheGivenPort()
    {
        var snippet = WorkBuddyFormSnippet.ForPort(12345);
        Assert.Contains("127.0.0.1:12345/api/hooks/workbuddy/elicitation", snippet);
        Assert.Contains("Elicitation", snippet);
    }

    [Fact]
    public void ForPortProducesValidJson()
    {
        var snippet = WorkBuddyFormSnippet.ForPort(8765);
        var parsed = JsonNode.Parse(snippet);
        Assert.NotNull(parsed);
        Assert.NotNull(parsed!["Elicitation"]);
    }

    [Fact]
    public void CheckFindsHookWithMatchingPortAndShape()
    {
        var path = WriteSettings(12345);
        var result = WorkBuddyFormSnippet.Check(12345, [path]);
        Assert.True(result.Found);
        Assert.True(result.PortMatches);
        Assert.True(result.ShapeOk);
    }

    [Fact]
    public void CheckFindsHookButPortDoesNotMatch()
    {
        var path = WriteSettings(12345);
        var result = WorkBuddyFormSnippet.Check(99999, [path]);
        Assert.True(result.Found);
        Assert.False(result.PortMatches);
        Assert.True(result.ShapeOk);
    }

    [Fact]
    public void CheckFindsHookWithWrongShape()
    {
        var path = WriteSettings(12345, type: "not-command");
        var result = WorkBuddyFormSnippet.Check(12345, [path]);
        Assert.True(result.Found);
        Assert.True(result.PortMatches);
        Assert.False(result.ShapeOk);
    }

    [Fact]
    public void CheckReturnsFalseWhenFileExistsButNoElicitation()
    {
        var path = Path.Combine(_dir, "no-elicitation.json");
        File.WriteAllText(path, """{ "hooks": { "PermissionRequest": [] } }""");
        var result = WorkBuddyFormSnippet.Check(12345, [path]);
        Assert.False(result.Found);
        Assert.Null(result.PortMatches);
        Assert.Null(result.ShapeOk);
    }

    [Fact]
    public void CheckReturnsFalseWhenThereIsNoFile()
    {
        var result = WorkBuddyFormSnippet.Check(12345, [Path.Combine(_dir, "nonexistent.json")]);
        Assert.False(result.Found);
        Assert.Null(result.PortMatches);
        Assert.Null(result.ShapeOk);
    }

    [Fact]
    public void TheSnippetIsReadableAndPassesItsOwnCheck()
    {
        var snippet = WorkBuddyFormSnippet.ForPort(12345);
        Assert.DoesNotContain("\\u0022", snippet);
        Assert.Contains(OperatingSystem.IsWindows() ? "curl.exe -s" : "curl -s", snippet);
        var path = Path.Combine(_dir, "pasted.json");
        File.WriteAllText(path, $$"""{ "hooks": {{snippet}} }""");
        Assert.Equal(new(true, true, true), WorkBuddyFormSnippet.Check(12345, [path]));
        // a port that only begins the same is another one
        Assert.Equal(new(true, false, true), WorkBuddyFormSnippet.Check(1234, [path]));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "hooks": { "Elicitation": [ { "hooks": [ { "type": "command", "command": "my-own-tool" } ] } ] } }""")]
    [InlineData("""{ "hooks": { "Elicitation": [ { "hooks": [ { "command": "curl https://127.0.0.1:12345/api/hooks/workbuddy/elicitation" } ] } ] } }""")]
    [InlineData("""{ "hooks": { "Elicitation": [ { "hooks": [ { "command": "curl http://127.0.0.1:12345/api/hooks/workbuddy/elicitation.audit" } ] } ] } }""")]
    public void AFileWithoutPhoneBoxsHookSaysNotFound(string json)
    {
        var path = Path.Combine(_dir, "other.json");
        File.WriteAllText(path, json);
        Assert.Equal(new(false, null, null), WorkBuddyFormSnippet.Check(12345, [path]));
    }

    [Fact]
    public void ATypeThatIsNoTextIsTheWrongShape()
    {
        var path = Path.Combine(_dir, "type.json");
        File.WriteAllText(path, ElicitationJson(12345).Replace("\"command\",", "123,"));
        Assert.Equal(new(true, true, false), WorkBuddyFormSnippet.Check(12345, [path]));
    }

    [Fact]
    public void AnotherEditionsFileDoesNotHideAWorkingHook()
    {
        var broken = Path.Combine(_dir, "broken-first.json");
        File.WriteAllText(broken, "not json");
        string old = WriteSettings(11111), good = WriteSettings(12345);
        Assert.Equal(new(true, true, true), WorkBuddyFormSnippet.Check(12345, [broken, old, good]));
        Assert.Equal(new(true, false, true), WorkBuddyFormSnippet.Check(12345, [broken, old]));
    }

    [Fact]
    public void CheckReturnsNullWhenFileIsUnparseable()
    {
        var path = Path.Combine(_dir, "broken.json");
        File.WriteAllText(path, "not json at all");
        var result = WorkBuddyFormSnippet.Check(12345, [path]);
        Assert.Null(result.Found);
        Assert.Null(result.PortMatches);
        Assert.Null(result.ShapeOk);
    }

    [Fact]
    public void CheckReturnsNullWhenFileIsUnreadable()
    {
        var path = Path.Combine(_dir, "locked.json");
        File.WriteAllText(path, ElicitationJson(12345));
        using var lockStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        // On Windows the read-only share makes the check's read throw, which maps to null.
        var result = WorkBuddyFormSnippet.Check(12345, [path]);
        Assert.Null(result.Found);
    }
}
