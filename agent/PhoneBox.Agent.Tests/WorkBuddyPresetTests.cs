using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>WorkBuddy preset tiers: the Preset field reads leniently (hand-edited 0 or "no" is None, not a crash),
/// and the three tiers write the switches they name. The tiers themselves are a settings-page concept — the agent
/// only stores the field and sends it in the frame — so these tests verify the field's own read/write behaviour
/// and the shape a tier writes.</summary>
public class WorkBuddyPresetTests
{
    private static AgentConfig Load(string json)
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"phonebox-cfg-{Guid.NewGuid():N}.json");
        System.IO.File.WriteAllText(path, json);
        try { return new ConfigStore(path).Get(); }
        finally { System.IO.File.Delete(path); }
    }

    /// <summary>The Preset field reads leniently: a hand-edited 0, "no", "garbage" or null reads as None
    /// instead of failing the whole file, which would leave the previous config (and so the previous
    /// value of Preset) in force. The sibling settings still load.</summary>
    [Theory]
    [InlineData("0", WorkBuddyPreset.None)]
    [InlineData("1", WorkBuddyPreset.Watch)]  // 1 is a defined enum value
    [InlineData("\"no\"", WorkBuddyPreset.None)]
    [InlineData("\"watch\"", WorkBuddyPreset.Watch)]
    [InlineData("\"approve\"", WorkBuddyPreset.Approve)]
    [InlineData("\"everything\"", WorkBuddyPreset.Everything)]
    [InlineData("\"garbage\"", WorkBuddyPreset.None)]
    [InlineData("null", WorkBuddyPreset.None)]
    [InlineData("false", WorkBuddyPreset.None)]
    [InlineData("{}", WorkBuddyPreset.None)]
    public void PresetReadsLeniently(string value, WorkBuddyPreset expected)
    {
        var config = Load($$$"""{"workBuddy":{"preset":{{{value}}},"timeoutSec":41}}""");
        Assert.Equal(expected, config.WorkBuddy.Preset);
        Assert.Equal(41, config.WorkBuddy.TimeoutSec); // sibling still loads
    }

    /// <summary>Watch tier: sessions, today, progress, usage = true; the rest stay false.</summary>
    [Fact]
    public void WatchTierWritesItsSwitches()
    {
        var config = Load("""{"workBuddy":{"preset":"watch","sessions":true,"showToday":true,"showProgress":true,"showUsage":true}}""");
        Assert.Equal(WorkBuddyPreset.Watch, config.WorkBuddy.Preset);
        Assert.True(config.WorkBuddy.Sessions);
        Assert.True(config.WorkBuddy.ShowToday);
        Assert.True(config.WorkBuddy.ShowProgress);
        Assert.True(config.WorkBuddy.ShowUsage);
        Assert.False(config.WorkBuddy.PhoneApprovals);
        Assert.False(config.WorkBuddy.AnswerElicitations);
        Assert.False(config.WorkBuddy.AlwaysAllow);
        Assert.False(config.WorkBuddy.ShareSessionTitles);
        Assert.False(config.WorkBuddy.OnlyWhenAway);
    }

    /// <summary>Approve tier: watch's switches + phoneApprovals, answerElicitations, alwaysAllow = true.</summary>
    [Fact]
    public void ApproveTierWritesItsSwitches()
    {
        var config = Load("""{"workBuddy":{"preset":"approve","sessions":true,"showToday":true,"showProgress":true,"showUsage":true,"phoneApprovals":true,"answerElicitations":true,"alwaysAllow":true}}""");
        Assert.Equal(WorkBuddyPreset.Approve, config.WorkBuddy.Preset);
        Assert.True(config.WorkBuddy.Sessions);
        Assert.True(config.WorkBuddy.ShowToday);
        Assert.True(config.WorkBuddy.ShowProgress);
        Assert.True(config.WorkBuddy.ShowUsage);
        Assert.True(config.WorkBuddy.PhoneApprovals);
        Assert.True(config.WorkBuddy.AnswerElicitations);
        Assert.True(config.WorkBuddy.AlwaysAllow);
        Assert.False(config.WorkBuddy.ShareSessionTitles);
        Assert.False(config.WorkBuddy.OnlyWhenAway);
    }

    /// <summary>Everything tier: approve's switches + shareSessionTitles, onlyWhenAway = true.</summary>
    [Fact]
    public void EverythingTierWritesItsSwitches()
    {
        var config = Load("""{"workBuddy":{"preset":"everything","sessions":true,"showToday":true,"showProgress":true,"showUsage":true,"phoneApprovals":true,"answerElicitations":true,"alwaysAllow":true,"shareSessionTitles":true,"onlyWhenAway":true}}""");
        Assert.Equal(WorkBuddyPreset.Everything, config.WorkBuddy.Preset);
        Assert.True(config.WorkBuddy.Sessions);
        Assert.True(config.WorkBuddy.ShowToday);
        Assert.True(config.WorkBuddy.ShowProgress);
        Assert.True(config.WorkBuddy.ShowUsage);
        Assert.True(config.WorkBuddy.PhoneApprovals);
        Assert.True(config.WorkBuddy.AnswerElicitations);
        Assert.True(config.WorkBuddy.AlwaysAllow);
        Assert.True(config.WorkBuddy.ShareSessionTitles);
        Assert.True(config.WorkBuddy.OnlyWhenAway);
    }

    /// <summary>No preset (None) leaves every switch off. An empty config has all nine bools at false
    /// and Preset at None, and no tier writes anything by itself — the agent never turns a switch on
    /// without the settings page asking it to.</summary>
    [Fact]
    public void NoPresetLeavesEverySwitchOff()
    {
        var config = Load("{}");
        Assert.Equal(WorkBuddyPreset.None, config.WorkBuddy.Preset);
        Assert.False(config.WorkBuddy.Sessions);
        Assert.False(config.WorkBuddy.ShowToday);
        Assert.False(config.WorkBuddy.ShowProgress);
        Assert.False(config.WorkBuddy.ShowUsage);
        Assert.False(config.WorkBuddy.PhoneApprovals);
        Assert.False(config.WorkBuddy.AnswerElicitations);
        Assert.False(config.WorkBuddy.AlwaysAllow);
        Assert.False(config.WorkBuddy.ShareSessionTitles);
        Assert.False(config.WorkBuddy.OnlyWhenAway);
    }

    /// <summary>Preset serializes as a lower-case string (the same format the frame and the settings page expect).</summary>
    [Fact]
    public void PresetSerializesAsLowerCaseString()
    {
        var config = Load("""{"workBuddy":{"preset":"watch","sessions":true}}""");
        var json = JsonSerializer.Serialize(config, ConfigStore.WriteOpts);
        Assert.Contains("\"preset\": \"watch\"", json);
        Assert.Contains("\"preset\": \"everything\"", JsonSerializer.Serialize(
            Load("""{"workBuddy":{"preset":"everything"}}"""), ConfigStore.WriteOpts));
    }
}
