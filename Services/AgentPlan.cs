using System.Text;
using System.Text.Json.Nodes;
using AiChat.Models;

namespace AiChat.Services;

/// <summary>Agent mode: the plan the model keeps up to date (a checklist shown under the answer) and the instructions it gets.</summary>
public static class AgentPlan
{
    public const int MaxSteps = 20;
    public static readonly string[] Statuses = { "pending", "in_progress", "done", "failed" };

    public static string NormalizeStatus(string? s)
    {
        var t = (s ?? "").Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        return t switch
        {
            "done" or "completed" or "complete" or "finished" => "done",
            "in_progress" or "inprogress" or "running" or "active" or "doing" => "in_progress",
            "failed" or "error" or "blocked" or "skipped" => "failed",
            _ => "pending"
        };
    }

    /// <summary>Steps from the tool arguments: [{"title": "...", "status": "..."}] (plain strings are accepted too).</summary>
    public static List<PlanStep> Parse(JsonNode? steps)
    {
        var list = new List<PlanStep>();
        if (steps is not JsonArray arr) return list;
        foreach (var n in arr)
        {
            string title; string status = "pending";
            if (n is JsonObject o)
            {
                title = (o["title"] ?? o["step"] ?? o["text"] ?? o["name"])?.ToString() ?? "";
                status = NormalizeStatus(o["status"]?.ToString());
            }
            else title = n?.ToString() ?? "";
            title = string.Join(" ", title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (title.Length == 0) continue;
            if (title.Length > 160) title = title[..160] + "…";
            list.Add(new PlanStep { Title = title, Status = status });
            if (list.Count >= MaxSteps) break;
        }
        return list;
    }

    public static (int Done, int Total) Progress(IReadOnlyList<PlanStep>? plan) =>
        plan == null ? (0, 0) : (plan.Count(s => s.Status == "done"), plan.Count);

    public static bool HasUnfinished(IReadOnlyList<PlanStep>? plan) =>
        plan != null && plan.Any(s => s.Status is "pending" or "in_progress");

    public static string Icon(string status) => status switch { "done" => "✅", "in_progress" => "🔄", "failed" => "❌", _ => "⬜" };

    /// <summary>The plan as text (for the approval question and for the model).</summary>
    public static string Render(IReadOnlyList<PlanStep> plan)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < plan.Count; i++)
            sb.Append(i + 1).Append(". ").Append(Icon(plan[i].Status)).Append(' ').Append(plan[i].Title).Append('\n');
        return sb.ToString().TrimEnd();
    }

    public const string Instructions =
        "AGENT MODE. You work on tasks autonomously, step by step, using your tools.\n" +
        "1. For a task that needs more than one step, first call update_plan with a short list of concrete steps (3 to 10).\n" +
        "2. Work through the steps with tools. Call update_plan again when a step starts or ends, so the statuses are current (pending / in_progress / done / failed; one step in_progress at a time).\n" +
        "3. Check what the tools returned. If a step fails, try a different approach once or twice; then mark it failed and say why.\n" +
        "4. Do not ask the user for confirmation between steps, only when something is unclear or could destroy data.\n" +
        "5. When the work is finished, write a short summary of what was done and the results. The app already shows the plan, so do not copy it into your text.";

    /// <summary>The system-prompt part for agent mode, with the plan of the last answer when it is not finished.</summary>
    public static string SystemNote(IReadOnlyList<PlanStep>? lastPlan, string? extra)
    {
        var sb = new StringBuilder(Instructions);
        if (HasUnfinished(lastPlan)) sb.Append("\n\nThe plan from your last answer is not finished yet:\n").Append(Render(lastPlan!));
        if (!string.IsNullOrWhiteSpace(extra)) sb.Append("\n\n").Append(extra.Trim());
        return sb.ToString();
    }

    public static JsonObject Schema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["steps"] = new JsonObject
            {
                ["type"] = "array",
                ["description"] = "The complete plan, in order. Send the whole list every time.",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["title"] = new JsonObject { ["type"] = "string", ["description"] = "What this step does" },
                        ["status"] = new JsonObject { ["type"] = "string", ["description"] = "pending, in_progress, done or failed" }
                    },
                    ["required"] = new JsonArray("title", "status")
                }
            }
        },
        ["required"] = new JsonArray("steps")
    };
}
