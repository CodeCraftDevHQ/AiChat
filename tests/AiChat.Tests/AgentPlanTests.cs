using System.Text.Json.Nodes;
using AiChat.Models;
using AiChat.Services;
using Xunit;

namespace AiChat.Tests;

public class AgentPlanTests
{
    static JsonNode J(string json) => JsonNode.Parse(json)!;

    [Fact]
    public void Parse_ObjectsAndPlainStrings_NormalizesStatus()
    {
        var steps = AgentPlan.Parse(J("[{\"title\":\" make  cube \",\"status\":\"Completed\"},{\"step\":\"add material\",\"status\":\"in progress\"},\"render\",{\"title\":\"x\",\"status\":\"weird\"}]"));
        Assert.Equal(4, steps.Count);
        Assert.Equal("make cube", steps[0].Title);
        Assert.Equal("done", steps[0].Status);
        Assert.Equal("in_progress", steps[1].Status);
        Assert.Equal("pending", steps[2].Status);
        Assert.Equal("pending", steps[3].Status);
    }

    [Fact]
    public void Parse_IgnoresEmptyAndBadInput_AndCaps()
    {
        Assert.Empty(AgentPlan.Parse(null));
        Assert.Empty(AgentPlan.Parse(J("{\"a\":1}")));
        Assert.Empty(AgentPlan.Parse(J("[{\"title\":\"  \"},\"\"]")));
        var many = new JsonArray(Enumerable.Range(0, 50).Select(i => (JsonNode)JsonValue.Create("s" + i)!).ToArray());
        Assert.Equal(AgentPlan.MaxSteps, AgentPlan.Parse(many).Count);
        var longTitle = AgentPlan.Parse(J("[\"" + new string('a', 500) + "\"]"));
        Assert.True(longTitle[0].Title.Length <= 161);
    }

    [Fact]
    public void Progress_AndUnfinished()
    {
        var plan = new List<PlanStep> { new() { Status = "done" }, new() { Status = "failed" }, new() { Status = "pending" } };
        Assert.Equal((1, 3), AgentPlan.Progress(plan));
        Assert.True(AgentPlan.HasUnfinished(plan));
        plan[2].Status = "done";
        Assert.False(AgentPlan.HasUnfinished(plan));
        Assert.Equal((0, 0), AgentPlan.Progress(null));
        Assert.False(AgentPlan.HasUnfinished(null));
    }

    [Fact]
    public void Render_NumbersAndIcons()
    {
        var text = AgentPlan.Render(new List<PlanStep> { new() { Title = "a", Status = "done" }, new() { Title = "b", Status = "in_progress" } });
        Assert.Equal("1. ✅ a\n2. 🔄 b", text);
    }

    [Fact]
    public void SystemNote_IncludesUnfinishedPlanAndExtra()
    {
        var plan = new List<PlanStep> { new() { Title = "left", Status = "pending" } };
        var note = AgentPlan.SystemNote(plan, "Be careful");
        Assert.Contains("AGENT MODE", note);
        Assert.Contains("left", note);
        Assert.EndsWith("Be careful", note);
        Assert.DoesNotContain("not finished", AgentPlan.SystemNote(new List<PlanStep> { new() { Status = "done", Title = "x" } }, null));
    }

    [Fact]
    public void Schema_RequiresSteps()
    {
        var s = AgentPlan.Schema();
        Assert.Equal("steps", s["required"]![0]!.ToString());
        Assert.Equal("array", s["properties"]!["steps"]!["type"]!.ToString());
    }
}
