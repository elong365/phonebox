using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// WorkBuddy's self-check card diagnostics: pure functions that answer whether the hook is
/// installed, the phone-approvals switch is on, and the agent's port matches what the hook
/// commands in the settings files point to. Each returns null when the answer cannot be
/// determined, so the phone never sees a false "on" or "off".
/// </summary>
public sealed class WorkBuddyDoctorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pb-workbuddy-doctor-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string SettingsJson(int port) => $$"""
        {
          "hooks": {
            "PermissionRequest": [
              {
                "matcher": "*",
                "hooks": [
                  { "command": "curl -s -o /dev/null -w '%{http_code}' http://127.0.0.1:{{port}}/api/hooks/workbuddy/permission" }
                ]
              }
            ]
          }
        }
        """;

    private string WriteSettings(int port, string? name = null)
    {
        var path = Path.Combine(_dir, name ?? $"settings-{port}.json");
        File.WriteAllText(path, SettingsJson(port));
        return path;
    }

    [Fact]
    public void PortMatchesReturnsTrueWhenAnySettingsFileMatches()
    {
        var path = WriteSettings(12345);
        Assert.True(WorkBuddyDoctor.PortMatches(12345, [path]));
    }

    [Fact]
    public void PortMatchesReturnsFalseWhenAllFilesReadButNoneMatch()
    {
        var path = WriteSettings(12345);
        Assert.False(WorkBuddyDoctor.PortMatches(99999, [path]));
    }

    [Fact]
    public void PortMatchesReturnsNullWhenNoFileCanBeRead()
    {
        Assert.Null(WorkBuddyDoctor.PortMatches(12345, [Path.Combine(_dir, "nonexistent.json")]));
    }

    [Fact]
    public void PortMatchesReturnsNullWhenFileIsNotValidJson()
    {
        var path = Path.Combine(_dir, "bad.json");
        File.WriteAllText(path, "not json");
        Assert.Null(WorkBuddyDoctor.PortMatches(12345, [path]));
    }

    [Fact]
    public void PortMatchesReturnsNullWhenFileHasNoHooks()
    {
        var path = Path.Combine(_dir, "empty.json");
        File.WriteAllText(path, "{}");
        Assert.Null(WorkBuddyDoctor.PortMatches(12345, [path]));
    }

    [Fact]
    public void PortMatchesChecksMultipleFiles()
    {
        // two files, one matches, one does not: returns true (at least one match)
        var matchPath = WriteSettings(12345, "match.json");
        var noMatchPath = WriteSettings(99999, "nomatch.json");
        Assert.True(WorkBuddyDoctor.PortMatches(12345, [matchPath, noMatchPath]));
    }

    [Fact]
    public void PortMatchesReturnsFalseWhenMultipleFilesReadButNoneMatch()
    {
        var p1 = WriteSettings(11111, "a.json");
        var p2 = WriteSettings(22222, "b.json");
        Assert.False(WorkBuddyDoctor.PortMatches(33333, [p1, p2]));
    }

    [Fact]
    public void PortMatchesReturnsTrueWhenAtLeastOneFileMatches()
    {
        // one file matches, another is unparseable: the match wins
        var good = WriteSettings(12345, "good.json");
        var bad = Path.Combine(_dir, "bad.json");
        File.WriteAllText(bad, "not json");
        Assert.True(WorkBuddyDoctor.PortMatches(12345, [good, bad]));
    }

    /// <summary>ApprovalsOn reads the switch from the config.</summary>
    [Fact]
    public void ApprovalsOnReadsTheConfigSwitch()
    {
        var cfg = new AgentConfig { WorkBuddy = new WorkBuddyConfig { PhoneApprovals = true } };
        Assert.True(WorkBuddyDoctor.ApprovalsOn(cfg));

        cfg.WorkBuddy.PhoneApprovals = false;
        Assert.False(WorkBuddyDoctor.ApprovalsOn(cfg));
    }
}
