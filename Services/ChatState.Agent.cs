using System.Text.Json.Nodes;
using AiChat.Models;

namespace AiChat.Services;

/// <summary>Agent mode: multi-step work with a visible plan.</summary>
public partial class ChatState
{
    bool _draftAgent;
    readonly HashSet<string> _planApproved = new();

    public bool AgentOn => Active != null ? Active.Agent : _draftAgent;

    public void SetAgent(bool on)
    {
        if (Active != null) { Active.Agent = on; if (!on) Active.AgentId = null; } else { _draftAgent = on; if (!on) _draftAgentId = null; }
        if (on && !ToolsAvailable) ShowToast(L["حالت عامل به ابزار نیاز دارد؛ این API ابزار را پشتیبانی نمی‌کند."]);
        else ShowToast(on ? L["حالت عامل روشن شد"] : L["حالت عامل خاموش شد"]);
        Notify();
        if (Active != null) _ = _storage.SaveConversationsAsync(Conversations);
    }

    /// <summary>Copies the draft agent switch into the chat that was just created.</summary>
    void ApplyDraftAgent(Conversation? c)
    {
        if (c == null) return;
        if (_draftAgent) { c.Agent = true; ApplyDraftAgentProfile(c); }
        _draftAgent = false;
        _draftAgentId = null;
    }

    /// <summary>The "update_plan" tool: the model keeps the checklist of this answer; the first plan of a chat can be approved by the user.</summary>
    ToolDef PlanTool(Conversation conv, ChatMessage target) => new()
    {
        Name = "update_plan",
        Label = "Plan",
        Description = "Agent mode: create or update the step-by-step plan of the current task. Send the complete list of steps with their statuses each time. The user sees it as a checklist.",
        Parameters = AgentPlan.Schema(),
        AskFor = _ => AgentProfiles.EffectiveApprove(AgentProfileOf(conv), ToolOpts.AgentApprovePlan) && !_planApproved.Contains(conv.Id),
        Preview = a => L["برنامه‌ی کار پیشنهادی مدل:"] + "\n" + AgentPlan.Render(AgentPlan.Parse(a["steps"])),
        Run = (a, _) =>
        {
            var steps = AgentPlan.Parse(a["steps"]);
            if (steps.Count == 0) return Task.FromResult("Error: send a non-empty list of steps.");
            _planApproved.Add(conv.Id);
            target.Plan = steps;
            Notify();
            var (done, total) = AgentPlan.Progress(steps);
            return Task.FromResult($"Plan saved: {done}/{total} steps done.");
        }
    };

    /// <summary>Asks the model to go on with the unfinished steps.</summary>
    public async Task ContinuePlanAsync()
    {
        if (IsStreaming || Active == null) return;
        await SendAsync("Continue with the remaining steps of the plan.");
    }
}
