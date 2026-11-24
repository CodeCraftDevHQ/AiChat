using System.Text.Json.Nodes;
using AiChat.Models;
using AiChat.Services;
using Xunit;

namespace AiChat.Tests;

public class ToolHistoryTests
{
    static ChatMessage A(string text, string model = "P · m1", params ToolRecord[] tools) =>
        new() { Role = "assistant", Content = text, Model = model, Tools = tools.Length == 0 ? null : tools.ToList() };

    static ChatMessage U(string text) => new() { Role = "user", Content = text };

    [Fact]
    public void MakeRecord_CutsAndFlattens()
    {
        var r = ToolHistory.MakeRecord("blender", "{\n  \"a\": 1\n}", new string('x', 5000), 200, 50);
        Assert.Equal("blender", r.Name);
        Assert.Equal("{ \"a\": 1 }", r.Args);
        Assert.EndsWith("…[cut]", r.Result);
        Assert.True(r.Result.Length < 220);
    }

    [Fact]
    public void Apply_PutsToolLogInFrontOfTheAnswer_WithoutChangingStoredMessages()
    {
        var rec = new ToolRecord { Name = "create_cube", Args = "{\"name\":\"Cube\"}", Result = "Created object 'Cube.001'" };
        var a = A("Done, a cube.", "P · m1", rec);
        var res = ToolHistory.Apply(new List<ChatMessage> { U("make a cube"), a }, new ToolOptions(), "P · m1");
        Assert.Equal("Done, a cube.", a.Content);
        var text = res.History[1].Content;
        Assert.StartsWith("<tool_record>", text);
        Assert.Contains("Cube.001", text);
        Assert.EndsWith("Done, a cube.", text);
        Assert.Contains("<tool_record>", res.Note);
    }

    [Fact]
    public void Apply_Disabled_ReturnsSameHistory()
    {
        var rec = new ToolRecord { Name = "t", Args = "{}", Result = "r" };
        var h = new List<ChatMessage> { U("x"), A("y", "P · m1", rec) };
        var res = ToolHistory.Apply(h, new ToolOptions { KeepInHistory = false }, "P · m1");
        Assert.Same(h, res.History);
        Assert.Equal("", res.Note);
    }

    [Fact]
    public void Apply_BudgetKeepsTheNewestRecords()
    {
        var old = new ToolRecord { Name = "old", Args = "{}", Result = new string('o', 500) };
        var fresh = new ToolRecord { Name = "fresh", Args = "{}", Result = new string('f', 500) };
        var h = new List<ChatMessage> { U("1"), A("a", "P · m1", old), U("2"), A("b", "P · m1", fresh) };
        var res = ToolHistory.Apply(h, new ToolOptions { HistoryBudgetChars = 520, HistoryResultChars = 500 }, "P · m1");
        Assert.Contains("fresh", res.History[3].Content);
        Assert.DoesNotContain("old(", res.History[1].Content);
    }

    [Fact]
    public void Apply_ResultsAreCutWhenSentAgain()
    {
        var rec = new ToolRecord { Name = "t", Args = "{}", Result = new string('z', 3000) };
        var res = ToolHistory.Apply(new List<ChatMessage> { U("x"), A("y", "P · m1", rec) }, new ToolOptions { HistoryResultChars = 200 }, "P · m1");
        Assert.True(res.History[1].Content.Length < 400);
    }

    [Fact]
    public void SwitchNote_NamesOtherModels()
    {
        var h = new List<ChatMessage> { U("x"), A("y", "A · one"), U("z"), A("w", "B · two") };
        var note = ToolHistory.SwitchNote(h, "B · two");
        Assert.Contains("A · one", note);
        Assert.DoesNotContain("B · two", note);
        Assert.Equal("", ToolHistory.SwitchNote(h.Where(m => m.Model != "A · one"), "B · two"));
    }

    [Fact]
    public void ToolSet_ExecuteAsync_ReportsRecord()
    {
        var set = new ToolSet();
        set.Tools.Add(new ToolDef { Name = "echo", Run = (a, _) => Task.FromResult("hi " + a["x"]) });
        (string, string, string)? got = null;
        set.Record = (n, a, r) => got = (n, a, r);
        var res = set.ExecuteAsync("echo", "{\"x\":\"there\"}", CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("hi there", res);
        Assert.Equal(("echo", "{\"x\":\"there\"}", "hi there"), got);
    }

    [Fact]
    public void Message_Tools_RoundTripsInJson()
    {
        var m = A("t", "P · m", new ToolRecord { Name = "n", Args = "{}", Result = "r" });
        var back = System.Text.Json.JsonSerializer.Deserialize<ChatMessage>(System.Text.Json.JsonSerializer.Serialize(m))!;
        Assert.Single(back.Tools!);
        Assert.DoesNotContain("Tools", System.Text.Json.JsonSerializer.Serialize(U("x")));
    }

    [Fact]
    public void Compact_IsOneShortLineAndRespectsTheLimit()
    {
        var recs = new List<ToolRecord>
        {
            new() { Name = "a", Args = "{}", Result = "line1\n   line2" },
            new() { Name = "b", Args = "{}", Result = new string('x', 2000) }
        };
        var c = ToolHistory.Compact(recs, 50, 100);
        Assert.StartsWith("[tools used: a({}) → line1 line2", c);
        Assert.DoesNotContain('\n', c);
        Assert.True(c.Length < 130);
        Assert.Equal("", ToolHistory.Compact(null));
    }
}
