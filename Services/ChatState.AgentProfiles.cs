using Microsoft.Maui.Storage;
using AiChat.Models;

namespace AiChat.Services;

/// <summary>User-made agents: list, save, pick for a chat.</summary>
public partial class ChatState
{
    public List<AgentProfile> AgentList { get; private set; } = new();
    string? _draftAgentId;

    /// <summary>Ready-made agents are translated; the user's own are shown as typed.</summary>
    public string AgentTitle(AgentProfile a) => a.Preset ? L[a.Name] : a.Name;
    public string AgentDesc(AgentProfile a) => a.Preset ? L[a.Description] : a.Description;

    void LoadAgentProfiles()
    {
        var l = AgentProfiles.FromJson(Preferences.Default.Get("agent_profiles", ""));
        if (l == null) { l = AgentProfiles.Presets(); }
        AgentList = l;
    }

    void SaveAgentProfiles() => Preferences.Default.Set("agent_profiles", AgentProfiles.ToJson(AgentList));

    public AgentProfile? AgentProfileOf(Conversation? c)
    {
        var id = c != null ? c.AgentId : _draftAgentId;
        return id == null ? null : AgentList.FirstOrDefault(a => a.Id == id);
    }

    /// <summary>The agent of the open chat / draft (null = plain agent mode or none).</summary>
    public AgentProfile? CurrentAgentProfile => AgentProfileOf(Active);

    public void SaveAgentProfile(AgentProfile p)
    {
        p.Name = p.Name.Trim();
        if (p.Name.Length == 0) return;
        if (string.IsNullOrWhiteSpace(p.Icon)) p.Icon = "🤖";
        var i = AgentList.FindIndex(x => x.Id == p.Id);
        if (i >= 0) AgentList[i] = p; else AgentList.Add(p);
        SaveAgentProfiles();
        Notify();
    }

    public void DeleteAgentProfile(string id)
    {
        AgentList.RemoveAll(a => a.Id == id);
        foreach (var c in Conversations.Where(c => c.AgentId == id)) c.AgentId = null;
        if (_draftAgentId == id) _draftAgentId = null;
        SaveAgentProfiles();
        Notify();
    }

    public void RestoreAgentPresets()
    {
        var n = AgentProfiles.RestorePresets(AgentList);
        SaveAgentProfiles();
        ShowToast(n == 0 ? L["همه‌ی عامل‌های آماده موجودند"] : L.F("{0} عامل آماده برگردانده شد", n));
        Notify();
    }

    /// <summary>Turns agent mode on with this agent (null id = plain agent mode).</summary>
    public void SelectAgent(string? id)
    {
        var p = id == null ? null : AgentList.FirstOrDefault(a => a.Id == id);
        var empty = Active == null || Active.Messages.Count == 0;
        if (Active != null) { Active.Agent = true; Active.AgentId = p?.Id; }
        else { _draftAgent = true; _draftAgentId = p?.Id; }
        if (p != null)
        {
            if (empty)
            {
                var prov = Providers.FirstOrDefault(x => x.Id == p.ProviderId);
                if (prov != null)
                {
                    if (!string.IsNullOrWhiteSpace(p.Model)) SelectProviderModel(prov.Id, p.Model);
                    else { CurrentProviderId = prov.Id; CurrentModel = PickModel(prov); PersistSelection(); }
                }
            }
            if (Active != null)
            {
                if (p.Memory != null) Active.Memory = p.Memory;
                ApplyAgentGen(Active, p);
            }
        }
        if (!ToolsAvailable) ShowToast(L["حالت عامل به ابزار نیاز دارد؛ این API ابزار را پشتیبانی نمی‌کند."]);
        else ShowToast(p == null ? L["حالت عامل روشن شد"] : L.F("عامل «{0}» انتخاب شد", AgentTitle(p)));
        Notify();
        if (Active != null) _ = _storage.SaveConversationsAsync(Conversations);
    }

    static void ApplyAgentGen(Conversation c, AgentProfile p)
    {
        if (p.Temperature == null && p.MaxTokens == null) return;
        c.Gen ??= new GenSettings();
        if (p.Temperature != null) c.Gen.Temperature = p.Temperature;
        if (p.MaxTokens != null) c.Gen.MaxTokens = p.MaxTokens;
    }

    void ApplyDraftAgentProfile(Conversation c)
    {
        if (_draftAgentId != null)
        {
            c.AgentId = _draftAgentId;
            var p = AgentList.FirstOrDefault(a => a.Id == _draftAgentId);
            if (p != null) { if (p.Memory != null) c.Memory = p.Memory; ApplyAgentGen(c, p); }
        }
        _draftAgentId = null;
    }
}
