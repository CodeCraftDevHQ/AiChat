using System.Text.Json.Nodes;
using AiChat.Services;
using Xunit;

namespace AiChat.Tests;

public class LazyToolsTests
{
    static ToolDef T(string name, string desc = "Does a thing. More text here.") => new()
    {
        Name = name, Description = desc, Label = name,
        Parameters = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["x"] = new JsonObject { ["type"] = "string" } } },
        Run = (_, _) => Task.FromResult("ran " + name)
    };

    static ToolSet Set(int n)
    {
        var s = new ToolSet { MaxRounds = 5 };
        s.Tools.Add(T("get_datetime"));
        s.Tools.Add(T("calculator"));
        for (var i = 0; i < n; i++) s.Tools.Add(T("tool" + i));
        return s;
    }

    [Fact]
    public void Few_tools_are_left_alone()
    {
        var s = Set(5);
        Assert.Equal("", LazyTools.Apply(s, new HashSet<string>(), 6));
        Assert.Equal(7, s.Tools.Count);
        Assert.Empty(s.Deferred);
    }

    [Fact]
    public void Many_tools_become_a_catalog_and_a_loader()
    {
        var s = Set(10);
        var note = LazyTools.Apply(s, new HashSet<string>(), 6);
        Assert.Contains("- tool3: Does a thing.", note);
        Assert.DoesNotContain("More text", note);
        Assert.Equal(10, s.Deferred.Count);
        Assert.Equal(new[] { "get_datetime", "calculator", "load_tools" }, s.Tools.Select(t => t.Name).ToArray());
        Assert.Equal(7, s.MaxRounds);
    }

    [Fact]
    public void Loaded_tools_stay_loaded()
    {
        var s = Set(10);
        LazyTools.Apply(s, new HashSet<string> { "tool2" }, 6);
        Assert.Contains(s.Tools, t => t.Name == "tool2");
        Assert.DoesNotContain(s.Deferred, t => t.Name == "tool2");
        Assert.Equal(9, s.Deferred.Count);
    }

    [Fact]
    public async Task Loader_moves_tools_and_reports_unknown_ones()
    {
        var s = Set(10);
        var loadedNames = new List<string>();
        s.OnLoaded = loadedNames.Add;
        LazyTools.Apply(s, new HashSet<string>(), 6);

        var r = await s.ExecuteAsync("load_tools", "{\"names\":[\"tool1\",\"nope\"]}", default);
        Assert.Contains("Loaded: tool1", r);
        Assert.Contains("Unknown tools: nope", r);
        Assert.NotNull(s.Find("tool1"));
        Assert.Equal(new[] { "tool1" }, loadedNames);
        Assert.Equal("ran tool1", await s.ExecuteAsync("tool1", "{}", default));
        Assert.Contains("pass the names", await s.ExecuteAsync("load_tools", "{}", default));
    }

    [Fact]
    public async Task Calling_an_unloaded_tool_loads_it_and_returns_its_parameters()
    {
        var s = Set(10);
        LazyTools.Apply(s, new HashSet<string>(), 6);
        var r = await s.ExecuteAsync("tool4", "{}", default);
        Assert.Contains("not loaded yet", r);
        Assert.Contains("\"x\"", r);
        Assert.NotNull(s.Find("tool4"));
        Assert.StartsWith("Error: unknown tool", await s.ExecuteAsync("ghost", "{}", default));
    }

    [Fact]
    public async Task Loader_is_quiet()
    {
        var s = Set(10);
        var records = new List<string>();
        s.Record = (n, _, _) => records.Add(n);
        LazyTools.Apply(s, new HashSet<string>(), 6);
        Assert.Equal("", s.CallLine("load_tools", "{\"names\":[\"tool1\"]}"));
        await s.ExecuteAsync("load_tools", "{\"names\":[\"tool1\"]}", default);
        await s.ExecuteAsync("tool1", "{}", default);
        Assert.Equal(new[] { "tool1" }, records);
    }

    [Fact]
    public void ShortDesc_takes_the_first_sentence_and_limits_length()
    {
        Assert.Equal("Reads a file.", LazyTools.ShortDesc("Reads a file. It can also do more."));
        Assert.Equal("a b c", LazyTools.ShortDesc("a\n  b \t c"));
        Assert.True(LazyTools.ShortDesc(new string('x', 500)).Length <= 90);
        Assert.Equal("", LazyTools.ShortDesc(null));
    }
}
