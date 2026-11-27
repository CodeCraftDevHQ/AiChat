using AiChat.Services;
using Xunit;

namespace AiChat.Tests;

public class ApiOptionsTests
{
    static ConnInput In(string id, bool? quick = null, bool hidden = false, string group = "") =>
        new(id, id, "text", new List<string>(), "", Quick: quick, Hidden: hidden, Group: group);

    [Fact]
    public void Merge_puts_the_chat_values_on_top()
    {
        var b = new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" };
        var r = ApiOptions.Merge(b, new Dictionary<string, string> { ["b"] = "9", ["c"] = "3" });
        Assert.Equal("1", r["a"]);
        Assert.Equal("9", r["b"]);
        Assert.Equal("3", r["c"]);
        Assert.Equal("2", b["b"]); // the original is not changed
        Assert.Equal("1", ApiOptions.Merge(b, null)["a"]);
    }

    [Fact]
    public void Without_hints_the_mode_and_three_inputs_are_quick()
    {
        var (q, m) = ApiOptions.Split(new[] { In("mode"), In("a"), In("b"), In("c"), In("d"), In("e") });
        Assert.Equal(new[] { "mode", "a", "b", "c" }, q.Select(x => x.Id));
        Assert.Equal(new[] { "d", "e" }, m.Select(x => x.Id));
    }

    [Fact]
    public void Explicit_quick_flags_decide()
    {
        var (q, m) = ApiOptions.Split(new[] { In("mode"), In("a"), In("b", quick: true), In("c", quick: false), In("d") });
        Assert.Equal(new[] { "mode", "b" }, q.Select(x => x.Id));
        Assert.Equal(new[] { "a", "c", "d" }, m.Select(x => x.Id));
    }

    [Fact]
    public void Hidden_inputs_are_left_out_and_mode_can_be_turned_off()
    {
        var (q, m) = ApiOptions.Split(new[] { In("mode", quick: false), In("a", hidden: true), In("b") });
        Assert.DoesNotContain(q.Concat(m), x => x.Id == "a");
        Assert.Equal(new[] { "mode" }, m.Select(x => x.Id));
        Assert.Equal(new[] { "b" }, q.Select(x => x.Id));
    }

    [Fact]
    public void Input_hints_are_read_from_the_json()
    {
        const string json = """
        { "inputs": [ { "id": "a", "quick": true, "help": "tip", "group": "G" }, { "id": "b", "hidden": true }, { "id": "c" } ] }
        """;
        var l = ConnectorSpec.Inputs(json);
        Assert.True(l[0].Quick);
        Assert.Equal("tip", l[0].Help);
        Assert.Equal("G", l[0].Group);
        Assert.True(l[1].Hidden);
        Assert.Null(l[2].Quick);
        Assert.False(l[2].Hidden);
    }
}
