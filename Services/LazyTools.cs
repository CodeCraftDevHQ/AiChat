using System.Text;
using System.Text.RegularExpressions;

namespace AiChat.Services;

/// <summary>
/// Smart tool loading: with many tools only a short catalog (name + one line) goes with every request;
/// the model loads the full definitions of the tools it needs with the <c>load_tools</c> tool.
/// </summary>
public static class LazyTools
{
    public const string LoaderName = "load_tools";

    /// <summary>Small tools that are always sent in full.</summary>
    public static readonly HashSet<string> Core = new() { "get_datetime", "calculator", "update_plan", LoaderName };

    public static bool ShouldDefer(int nonCoreCount, int minDeferred) => nonCoreCount > Math.Max(1, minDeferred);

    /// <summary>First sentence of a description, one line, at most <paramref name="max"/> characters.</summary>
    public static string ShortDesc(string? description, int max = 90)
    {
        var d = Regex.Replace(description ?? "", @"\s+", " ").Trim();
        var cut = d.IndexOf(". ", StringComparison.Ordinal);
        if (cut > 0) d = d[..(cut + 1)];
        return d.Length > max ? d[..(max - 1)].TrimEnd() + "…" : d;
    }

    public static string Catalog(IEnumerable<ToolDef> deferred)
    {
        var sb = new StringBuilder();
        foreach (var t in deferred) sb.Append("- ").Append(t.Name).Append(": ").AppendLine(ShortDesc(t.Description));
        return sb.ToString().TrimEnd();
    }

    public static string SystemNote(string catalog) =>
        "To keep the request small, these tools are not loaded yet. Before you use one of them, call load_tools with its name(s) (several at once are fine); " +
        "after that call it normally. Never guess the parameters of a tool that is not loaded.\nAvailable tools:\n" + catalog;

    /// <summary>
    /// Moves the tools that are not core and not yet loaded out of the set and adds the loader.
    /// Returns the text for the system prompt ("" = nothing was deferred).
    /// </summary>
    public static string Apply(ToolSet set, ISet<string> loaded, int minDeferred)
    {
        var heavy = set.Tools.Where(t => !Core.Contains(t.Name)).ToList();
        if (!ShouldDefer(heavy.Count, minDeferred)) return "";
        var deferred = heavy.Where(t => !loaded.Contains(t.Name)).ToList();
        if (deferred.Count == 0) return "";

        set.Tools.RemoveAll(t => deferred.Contains(t));
        set.Deferred.AddRange(deferred);
        set.Tools.Add(Loader());
        set.MaxRounds += 2;   // loading costs a round
        return SystemNote(Catalog(deferred));
    }

    static ToolDef Loader() => new()
    {
        Name = LoaderName,
        Label = "Loading tools",
        Quiet = true,
        Description = "Load tools from the catalog in the system prompt so that you can use them. Pass the exact tool names.",
        Parameters = new System.Text.Json.Nodes.JsonObject
        {
            ["type"] = "object",
            ["properties"] = new System.Text.Json.Nodes.JsonObject
            {
                ["names"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" },
                    ["description"] = "Names of the tools to load."
                }
            },
            ["required"] = new System.Text.Json.Nodes.JsonArray("names")
        }
    };

    /// <summary>Handles a call of the loader; <see cref="ToolSet"/> routes it here.</summary>
    public static string RunLoader(ToolSet set, System.Text.Json.Nodes.JsonObject args)
    {
        var names = new List<string>();
        if (args["names"] is System.Text.Json.Nodes.JsonArray arr)
            foreach (var n in arr) if (n?.ToString() is { Length: > 0 } s) names.Add(s);
        if (names.Count == 0) return "Error: pass the names of the tools to load.";
        var ok = new List<string>();
        var bad = new List<string>();
        foreach (var n in names) (set.Load(n) != null ? ok : bad).Add(n);
        var text = ok.Count > 0 ? "Loaded: " + string.Join(", ", ok) + ". You can call them now." : "";
        if (bad.Count > 0) text += (text.Length > 0 ? " " : "") + "Unknown tools: " + string.Join(", ", bad) + ".";
        return text;
    }
}
