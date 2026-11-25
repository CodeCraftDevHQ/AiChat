using AiChat.Services;
using Xunit;

namespace AiChat.Tests;

public class AgentProfilesTests
{
    [Theory]
    [InlineData("web_search", "", "", "web")]
    [InlineData("read_page", "", "", "web")]
    [InlineData("run_code", "", "", "code")]
    [InlineData("remember", "", "", "memory")]
    [InlineData("search_project_documents", "", "", "knowledge")]
    [InlineData("search_chats", "", "", "chats")]
    [InlineData("read_project_file", "", "", "folder")]
    [InlineData("my_tool", "custom", "My tool", "custom")]
    [InlineData("mcp_blender_scene", "mcp", "Blender: scene", "mcp:Blender")]
    [InlineData("calculator", "", "", "")]
    [InlineData("get_datetime", "", "", "")]
    [InlineData("update_plan", "", "Plan", "")]
    public void GroupOf_maps_tools(string name, string source, string label, string group)
        => Assert.Equal(group, AgentProfiles.GroupOf(name, source, label));

    [Fact]
    public void Null_groups_allow_everything()
    {
        Assert.True(AgentProfiles.Allows(null, "run_code", "", ""));
        Assert.True(AgentProfiles.Allows(new AgentProfile(), "run_code", "", ""));
    }

    [Fact]
    public void Groups_filter_but_keep_always_tools()
    {
        var p = new AgentProfile { ToolGroups = new() { "web", "mcp:Blender" } };
        Assert.True(AgentProfiles.Allows(p, "web_search", "", ""));
        Assert.False(AgentProfiles.Allows(p, "run_code", "", ""));
        Assert.True(AgentProfiles.Allows(p, "mcp_blender_x", "mcp", "Blender: x"));
        Assert.False(AgentProfiles.Allows(p, "mcp_other_x", "mcp", "Other: x"));
        Assert.True(AgentProfiles.Allows(p, "calculator", "", ""));
        Assert.True(AgentProfiles.Allows(p, "update_plan", "", "Plan"));
    }

    [Fact]
    public void Empty_group_list_leaves_only_always_tools()
    {
        var p = new AgentProfile { ToolGroups = new() };
        Assert.False(AgentProfiles.Allows(p, "web_search", "", ""));
        Assert.True(AgentProfiles.Allows(p, "get_datetime", "", ""));
    }

    [Fact]
    public void Rounds_and_approve_use_override_or_global()
    {
        Assert.Equal(25, AgentProfiles.EffectiveRounds(null, 25));
        Assert.Equal(40, AgentProfiles.EffectiveRounds(new AgentProfile { Rounds = 40 }, 25));
        Assert.Equal(100, AgentProfiles.EffectiveRounds(new AgentProfile { Rounds = 5000 }, 25));
        Assert.Equal(1, AgentProfiles.EffectiveRounds(new AgentProfile { Rounds = 0 }, 25));
        Assert.True(AgentProfiles.EffectiveApprove(null, true));
        Assert.False(AgentProfiles.EffectiveApprove(new AgentProfile { ApprovePlan = false }, true));
    }

    [Fact]
    public void Presets_have_unique_ids_and_restore_only_missing()
    {
        var list = AgentProfiles.Presets();
        Assert.Equal(list.Count, list.Select(x => x.Id).Distinct().Count());
        list.RemoveAt(0);
        list.Add(new AgentProfile { Name = "mine" });
        Assert.Equal(1, AgentProfiles.RestorePresets(list));
        Assert.Equal(0, AgentProfiles.RestorePresets(list));
        Assert.Contains(list, x => x.Name == "mine");
    }

    [Fact]
    public void Json_roundtrip_keeps_fields_and_drops_nameless()
    {
        var p = new AgentProfile { Name = "A", Prompt = "x", Rounds = 7, ToolGroups = new() { "web" }, Temperature = 0.3, Memory = false };
        var back = AgentProfiles.FromJson(AgentProfiles.ToJson(new[] { p, new AgentProfile { Name = " " } }))!;
        Assert.Single(back);
        Assert.Equal(7, back[0].Rounds);
        Assert.Equal(new[] { "web" }, back[0].ToolGroups);
        Assert.Equal(0.3, back[0].Temperature);
        Assert.False(back[0].Memory);
        Assert.Null(AgentProfiles.FromJson(""));
        Assert.Null(AgentProfiles.FromJson("not json"));
    }

    [Fact]
    public void SystemText_is_empty_without_prompt()
    {
        Assert.Equal("", AgentProfiles.SystemText(null));
        Assert.Equal("", AgentProfiles.SystemText(new AgentProfile { Name = "A", Prompt = " " }));
        Assert.Contains("Be brief", AgentProfiles.SystemText(new AgentProfile { Name = "A", Prompt = "Be brief" }));
    }

    [Fact]
    public void Copy_is_independent()
    {
        var p = new AgentProfile { Name = "A", ToolGroups = new() { "web" } };
        var c = p.Copy();
        c.ToolGroups!.Add("code");
        Assert.Single(p.ToolGroups!);
    }
}
