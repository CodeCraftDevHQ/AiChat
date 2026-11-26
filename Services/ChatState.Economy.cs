using Microsoft.Maui.Storage;
using AiChat.Models;

namespace AiChat.Services;

/// <summary>Token saving: a smaller request without changing the chat.</summary>
public partial class ChatState
{
    public EconomyOptions Econ { get; private set; } = new();

    void LoadEconomy()
    {
        try { Econ = System.Text.Json.JsonSerializer.Deserialize<EconomyOptions>(Preferences.Default.Get("econ_opts", "")) ?? new(); }
        catch { Econ = new(); }
    }

    public void SaveEconomy() { Preferences.Default.Set("econ_opts", System.Text.Json.JsonSerializer.Serialize(Econ)); Notify(); }

    const int PresetWindow = 6000, PresetAttach = 2, PresetCut = 1500, PresetToolChars = 600, PresetToolBudget = 4000;

    public bool EconomyPresetOn => Econ.WindowTokens == PresetWindow && Econ.AttachKeep == PresetAttach && Econ.OldMessageChars == PresetCut;

    /// <summary>One switch: a small request (good for slow or free APIs).</summary>
    public void SetEconomyPreset(bool on)
    {
        if (on)
        {
            Econ.WindowTokens = PresetWindow; Econ.AttachKeep = PresetAttach; Econ.OldMessageChars = PresetCut;
            ToolOpts.HistoryResultChars = PresetToolChars; ToolOpts.HistoryBudgetChars = PresetToolBudget;
        }
        else
        {
            Econ = new();
            ToolOpts.HistoryResultChars = new ToolOptions().HistoryResultChars;
            ToolOpts.HistoryBudgetChars = new ToolOptions().HistoryBudgetChars;
        }
        SaveToolOpts();
        SaveEconomy();
    }

    static string EconText(ChatMessage m) =>
        m.Role == "assistant" ? ToolMarks.Strip(MarkdownRenderer.StripThink(m.Content ?? "")) : m.Content ?? "";

    /// <summary>
    /// The window: older messages are left out. <paramref name="history"/> starts at conversation index <paramref name="offset"/>
    /// (after a summary). With <paramref name="persist"/> the new start is remembered in the chat so it stays the same from message to message.
    /// </summary>
    (List<ChatMessage> History, int Omitted) ApplyWindow(Conversation conv, List<ChatMessage> history, int offset, bool persist)
    {
        if (Econ.WindowTokens <= 0)
        {
            if (persist) conv.WindowStart = 0;
            return (history, 0);
        }
        var rel = ContextTrim.NextWindowStart(history, Math.Max(0, conv.WindowStart - offset), Econ.WindowTokens, EconText);
        if (persist) conv.WindowStart = offset + rel;
        return rel > 0 ? (history.Skip(rel).ToList(), rel) : (history, 0);
    }

    /// <summary>Old attachments and old long messages (after the tool results were added).</summary>
    List<ChatMessage> ApplyLateTrim(List<ChatMessage> history)
    {
        history = ContextTrim.DropOldAttachments(history, Econ.AttachKeep);
        return ContextTrim.CutLongMessages(history, Econ.OldMessageChars);
    }

    /// <summary>Estimated size of the tool definitions that go with every request.</summary>
    int ToolDefTokens(Conversation conv, ProviderConfig? provider)
    {
        if (provider == null || !ToolsApply(provider, PersonaOf(conv), conv.Agent ? true : conv.Tools)) return 0;
        var defs = new List<(string Name, string Desc, int Chars)>();
        try
        {
            var set = BuiltInTools.Build(ToolOpts, Search, SearchEngine, SearchKey, SearchBaseUrl, SearchOpts, null, MemoryTools(conv));
            defs.AddRange(set.Tools.Select(t => (t.Name, t.Description, t.Name.Length + t.Description.Length + (t.Parameters?.ToJsonString().Length ?? 0))));
            if (ToolOpts.McpEnabled)
                foreach (var cfg in McpServers.Where(McpUsable))
                    if (McpTools.TryGetValue(cfg.Id, out var infos))
                        defs.AddRange(infos.Where(i => !cfg.DisabledTools.Contains(i.Name)).Select(i => (i.Name, i.Description, i.Name.Length + i.Description.Length + i.Schema.ToJsonString().Length)));
            if (ToolOpts.CustomEnabled && CustomTools.Count > 0)
                defs.AddRange(CustomToolBuilder.BuildAll(CustomTools, ToolOpts.Code, _http, new HashSet<string>())
                    .Select(t => (t.Name, t.Description, t.Name.Length + t.Description.Length + (t.Parameters?.ToJsonString().Length ?? 0))));
        }
        catch { }

        var chars = defs.Sum(d => d.Chars);
        if (ToolOpts.LazyLoad)
        {
            _loadedTools.TryGetValue(conv.Id, out var loaded);
            var heavy = defs.Where(d => !LazyTools.Core.Contains(d.Name)).ToList();
            if (LazyTools.ShouldDefer(heavy.Count, ToolOpts.LazyMin))
            {
                var wait = heavy.Where(d => loaded == null || !loaded.Contains(d.Name)).ToList();
                chars = defs.Sum(d => d.Chars) - wait.Sum(d => d.Chars) + wait.Sum(d => d.Name.Length + LazyTools.ShortDesc(d.Desc).Length + 4) + 250;
            }
        }
        return chars / 3;
    }
}
