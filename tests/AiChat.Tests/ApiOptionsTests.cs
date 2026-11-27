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

    static ConnInput Typed(string id, string type, string def = "", string label = "") =>
        new(id, label.Length > 0 ? label : id, type, new List<string>(), def);

    [Fact]
    public void Snapshot_has_a_value_for_every_input_and_can_skip_the_seed()
    {
        var inputs = new[] { Typed("mode", "select", "Image"), Typed("size", "select", "1:1"), Typed("seed", "number", "-1") };
        var s = ApiOptions.Snapshot(inputs, new Dictionary<string, string> { ["size"] = "16:9" });
        Assert.Equal("Image", s["mode"]);
        Assert.Equal("16:9", s["size"]);
        Assert.Equal("-1", s["seed"]);
        Assert.False(ApiOptions.Snapshot(inputs, new Dictionary<string, string>(), includeSeed: false).ContainsKey("seed"));
    }

    [Fact]
    public void Summary_lists_the_mode_and_short_values_only()
    {
        var inputs = new[]
        {
            Typed("mode", "select", "Image"), Typed("ratio", "select", "16:9"), Typed("res", "select", "2K"),
            Typed("seed", "number", "123"), Typed("note", "text", "a long note that should not be shown"),
            Typed("hd", "bool", "true", "HD"), Typed("wm", "bool", "false", "Watermark"), Typed("extra", "select", "x"),
        };
        var text = ApiOptions.Summary(inputs, new Dictionary<string, string>());
        Assert.Equal("Image · 16:9 · 2K · HD", text);
        Assert.DoesNotContain("123", text);
        Assert.DoesNotContain("Watermark", text);
        Assert.Equal("Image", ApiOptions.Summary(inputs, new Dictionary<string, string>(), maxParts: 1));
    }
}
