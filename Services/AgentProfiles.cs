using System.Text.Json;

namespace AiChat.Services;

/// <summary>A user-made agent: extra instructions, which tools it may use, how long it may work and optionally model / memory / temperature.</summary>
public class AgentProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "🤖";
    /// <summary>Short text shown in lists.</summary>
    public string Description { get; set; } = "";
    /// <summary>Extra system instruction while this agent works.</summary>
    public string Prompt { get; set; } = "";
    /// <summary>null = the global value of Settings > Tools > Agent mode.</summary>
    public int? Rounds { get; set; }
    /// <summary>null = the global setting.</summary>
    public bool? ApprovePlan { get; set; }
    /// <summary>Tool groups this agent may use (see <see cref="AgentProfiles.Groups"/>); null = every tool.</summary>
    public List<string>? ToolGroups { get; set; }
    public string? ProviderId { get; set; }
    public string Model { get; set; } = "";
    /// <summary>null = follow the persona / global memory setting.</summary>
    public bool? Memory { get; set; }
    public double? Temperature { get; set; }
    public int? MaxTokens { get; set; }
    /// <summary>True for the ready-made agents (they can be edited too; "restore" brings the originals back).</summary>
    public bool Preset { get; set; }

    public AgentProfile Copy() => new()
    {
        Id = Id, Name = Name, Icon = Icon, Description = Description, Prompt = Prompt, Rounds = Rounds,
        ApprovePlan = ApprovePlan, ToolGroups = ToolGroups?.ToList(), ProviderId = ProviderId, Model = Model,
        Memory = Memory, Temperature = Temperature, MaxTokens = MaxTokens, Preset = Preset
    };
}

/// <summary>Pure helpers for agent profiles (no UI, no state).</summary>
public static class AgentProfiles
{
    public const int MaxRounds = 100;

    /// <summary>The selectable tool groups (the MCP servers are added by name as "mcp:&lt;name&gt;").</summary>
    public static readonly string[] Groups = { "web", "code", "memory", "knowledge", "chats", "folder", "custom" };

    public static string GroupLabel(string g) => g switch
    {
        "web" => "جستجو و خواندن وب",
        "code" => "اجرای کد",
        "memory" => "حافظه‌ی بلندمدت",
        "knowledge" => "اسناد پروژه",
        "chats" => "گفتگوهای قبلی",
        "folder" => "پوشه‌ی پروژه",
        "custom" => "ابزارهای سفارشی من",
        _ => g.StartsWith("mcp:", StringComparison.Ordinal) ? "MCP: " + g[4..] : g
    };

    /// <summary>The group of a tool, or "" when it always stays available (date, calculator, plan).</summary>
    public static string GroupOf(string name, string source, string label)
    {
        switch (name)
        {
            case "web_search": case "read_page": return "web";
            case "run_code": return "code";
            case "remember": case "forget": return "memory";
            case "search_project_documents": return "knowledge";
            case "list_project_chats": case "read_project_chat": case "search_project_chats":
            case "list_chats": case "search_chats": case "read_chat": return "chats";
            case "list_project_folder": case "read_project_file": return "folder";
        }
        if (source == "custom") return "custom";
        if (source == "mcp")
        {
            var i = label.IndexOf(": ", StringComparison.Ordinal);
            return "mcp:" + (i > 0 ? label[..i] : label);
        }
        return "";
    }

    /// <summary>Whether the profile lets the tool through.</summary>
    public static bool Allows(AgentProfile? p, string name, string source, string label)
    {
        if (p?.ToolGroups == null) return true;
        var g = GroupOf(name, source, label);
        return g.Length == 0 || p.ToolGroups.Contains(g);
    }

    public static int EffectiveRounds(AgentProfile? p, int global) => Math.Clamp(p?.Rounds ?? global, 1, MaxRounds);

    public static bool EffectiveApprove(AgentProfile? p, bool global) => p?.ApprovePlan ?? global;

    /// <summary>Ready-made agents (English names stay translatable through the UI language table).</summary>
    public static List<AgentProfile> Presets() => new()
    {
        new()
        {
            Id = "preset-researcher", Preset = true, Icon = "🔎", Name = "پژوهشگر",
            Description = "جستجوی چندمنبعی در وب و جمع‌بندی با منبع",
            ToolGroups = new() { "web", "memory" }, Rounds = 40,
            Prompt = "You are a careful research agent. Break the question into sub-questions, search the web for each, open the most relevant pages, compare sources and note disagreements. Finish with a structured summary and a list of the sources (links) you actually used. Never state a fact you did not find."
        },
        new()
        {
            Id = "preset-coder", Preset = true, Icon = "💻", Name = "برنامه‌نویس",
            Description = "نوشتن و آزمودن کد، قدم‌به‌قدم",
            ToolGroups = new() { "code", "web", "folder" }, Rounds = 30, Temperature = 0.2,
            Prompt = "You are a software-engineering agent. Plan first, write small pieces of code, run them with the code tool to check the result, fix errors and only then report. Show the final code and say what you tested."
        },
        new()
        {
            Id = "preset-analyst", Preset = true, Icon = "📊", Name = "تحلیلگر داده",
            Description = "محاسبه و تحلیل با اجرای کد",
            ToolGroups = new() { "code", "knowledge", "folder" }, Rounds = 30, Temperature = 0.2,
            Prompt = "You are a data-analysis agent. Read the data first, check its shape and quality, compute with code instead of estimating, and report the numbers together with how you got them."
        },
        new()
        {
            Id = "preset-writer", Preset = true, Icon = "✍️", Name = "نویسنده و ویراستار",
            Description = "نگارش و ویرایش متن بدون ابزار خارجی",
            ToolGroups = new() { "memory" }, Rounds = 10, ApprovePlan = false, Temperature = 0.8,
            Prompt = "You are a writing agent. Outline first, write section by section, then re-read and polish the whole text for clarity and consistency. Ask the user only when something essential is missing."
        },
    };

    /// <summary>Puts missing presets back (by id); returns how many were added.</summary>
    public static int RestorePresets(List<AgentProfile> list)
    {
        var n = 0;
        foreach (var p in Presets())
            if (!list.Any(x => x.Id == p.Id)) { list.Add(p); n++; }
        return n;
    }

    /// <summary>The system text of an agent: what it is and what it must do.</summary>
    public static string SystemText(AgentProfile? p)
    {
        if (p == null || string.IsNullOrWhiteSpace(p.Prompt)) return "";
        var name = string.IsNullOrWhiteSpace(p.Name) ? "agent" : p.Name.Trim();
        return $"Agent profile \"{name}\":\n{p.Prompt.Trim()}";
    }

    public static string ToJson(IEnumerable<AgentProfile> list) => JsonSerializer.Serialize(list);

    /// <summary>Empty / broken text = null (the caller then seeds the presets).</summary>
    public static List<AgentProfile>? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var l = JsonSerializer.Deserialize<List<AgentProfile>>(json);
            return l?.Where(x => !string.IsNullOrWhiteSpace(x.Name)).ToList();
        }
        catch { return null; }
    }
}
