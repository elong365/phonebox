using PhoneBox.Agent;
using Xunit;

/// <summary>
/// The compatibility layer: reads WorkBuddy files through the schema version that
/// WorkBuddyVersion detected, so a caller gets data in a known shape regardless of
/// which WorkBuddy version wrote it.
/// </summary>
public sealed class WorkBuddyCompatTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("pb-wb-compat-").FullName;

    private string Root => Path.Combine(_home, ".workbuddy");

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void No_WorkBuddy_home_returns_null()
    {
        Assert.Null(WorkBuddyCompat.ReadDisplayNames(_home));
    }

    [Fact]
    public void V1_display_names_are_read()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "workspace-display-names.json"),
            """{"version":1,"workspaces":{"wb-default":"My PC","wb-work":"Office"},"timestamp":"2026-12-20"}""");
        var names = WorkBuddyCompat.ReadDisplayNames(_home);
        Assert.NotNull(names);
        Assert.Equal(2, names.Count);
        Assert.Equal("My PC", names["wb-default"]);
        Assert.Equal("Office", names["wb-work"]);
    }

    [Fact]
    public void An_unknown_schema_version_returns_null()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "workspace-display-names.json"),
            """{"version":99,"workspaces":{"wb-default":"My PC"}}""");
        Assert.Null(WorkBuddyCompat.ReadDisplayNames(_home));
    }

    [Fact]
    public void A_malformed_display_names_file_returns_null()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "workspace-display-names.json"), "{ broken");
        Assert.Null(WorkBuddyCompat.ReadDisplayNames(_home));
    }

    [Fact]
    public void A_file_without_workspaces_field_returns_null()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "workspace-display-names.json"),
            """{"version":1,"other":"data"}""");
        Assert.Null(WorkBuddyCompat.ReadDisplayNames(_home));
    }

    [Fact]
    public void An_empty_workspaces_object_returns_empty_dictionary()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "workspace-display-names.json"),
            """{"version":1,"workspaces":{}}""");
        var names = WorkBuddyCompat.ReadDisplayNames(_home);
        Assert.NotNull(names);
        Assert.Empty(names);
    }

    [Fact]
    public void A_non_object_json_returns_null()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "workspace-display-names.json"),
            """["version",1]""");
        Assert.Null(WorkBuddyCompat.ReadDisplayNames(_home));
    }

    [Fact]
    public void The_global_edition_is_read_independently()
    {
        // Write a display-names file for the Global edition only.
        var globalRoot = Directory.CreateDirectory(Path.Combine(_home, ".workbuddy-ai")).FullName;
        File.WriteAllText(Path.Combine(globalRoot, "workspace-display-names.json"),
            """{"version":1,"workspaces":{"global-pc":"Global PC"}}""");
        var global = WorkBuddyCompat.ReadDisplayNames(_home, WorkBuddyEdition.Global);
        Assert.NotNull(global);
        Assert.Equal("Global PC", global["global-pc"]);

        // The CN edition has no file at all.
        Assert.Null(WorkBuddyCompat.ReadDisplayNames(_home));
    }

    [Fact]
    public void Non_string_workspace_values_are_skipped()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "workspace-display-names.json"),
            """{"version":1,"workspaces":{"valid":"My PC","invalid":42,"also-valid":"Office"}}""");
        var names = WorkBuddyCompat.ReadDisplayNames(_home);
        Assert.NotNull(names);
        Assert.Equal(2, names.Count);
        Assert.Equal("My PC", names["valid"]);
        Assert.Equal("Office", names["also-valid"]);
        Assert.False(names.ContainsKey("invalid"));
    }
}
