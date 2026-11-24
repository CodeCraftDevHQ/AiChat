using System.Text;
using System.Text.RegularExpressions;
using AiChat.Models;

namespace AiChat.Services;

/// <summary>
/// Keeps what tools did in the chat history. Without it a later message ("now give it a material") loses the facts the tool
/// returned (names / ids of created objects, search results...), because only the final text of an answer was sent back.
/// </summary>
public static class ToolHistory
{
    public const int MaxRecordsPerMessage = 40;

    public static ToolRecord MakeRecord(string name, string? argsJson, string? result, int maxResultChars = 3000, int maxArgsChars = 600)
    {
        string Cut(string? s, int max)
        {
            s = (s ?? "").Trim();
            return s.Length > max ? s[..max] + "…[cut]" : s;
        }
        var args = Regex.Replace(argsJson ?? "", @"\s+", " ").Trim();
        return new ToolRecord { Name = name ?? "", Args = Cut(args, maxArgsChars), Result = Cut(result, Math.Max(100, maxResultChars)) };
    }

    /// <summary>Text of the tool log of one answer, newest records first within the budget. "" when nothing fits.</summary>
    public static string Block(IReadOnlyList<ToolRecord> records, int resultChars, ref int budget)
    {
        if (records.Count == 0 || budget <= 0) return "";
        var lines = new List<string>();
        for (var i = records.Count - 1; i >= 0 && budget > 0; i--)
        {
            var r = records[i];
            var res = r.Result.Length > resultChars ? r.Result[..Math.Max(0, resultChars)] + "…[cut]" : r.Result;
            var one = $"[{i + 1}] {r.Name}({r.Args})\n→ {res}";
            if (one.Length > budget) one = one[..Math.Max(0, budget)] + "…[cut]";
            budget -= one.Length;
            lines.Add(one);
        }
        if (lines.Count == 0) return "";
        lines.Reverse();
        return "<tool_record>\n" + string.Join("\n", lines) + "\n</tool_record>";
    }

    /// <summary>One short line per call, for the automatic summary (so facts found by tools survive the summary).</summary>
    public static string Compact(IReadOnlyList<ToolRecord>? records, int resultChars = 300, int total = 1500)
    {
        if (records == null || records.Count == 0) return "";
        var sb = new StringBuilder("[tools used: ");
        foreach (var r in records)
        {
            var res = Regex.Replace(r.Result, @"\s+", " ").Trim();
            if (res.Length > resultChars) res = res[..resultChars] + "…";
            var one = $"{r.Name}({r.Args}) → {res}; ";
            if (sb.Length + one.Length > total) { sb.Append("…"); break; }
            sb.Append(one);
        }
        return sb.ToString().TrimEnd(' ', ';') + "]";
    }

    public const string SystemNoteText =
        "Some of your earlier answers start with a <tool_record> block: the log of tools that were already run for that answer (name, arguments, result). " +
        "Treat it as facts (for example names or ids of objects that were created, or search results) and use it when the user refers back to that work. " +
        "Never write a <tool_record> block yourself and do not repeat it; to use a tool, call it through the normal tool mechanism.";

    public static string SwitchNote(IEnumerable<ChatMessage> history, string? currentCaption)
    {
        var others = history.Where(m => m.Role == "assistant" && !string.IsNullOrWhiteSpace(m.Model) && !string.Equals(m.Model, currentCaption, StringComparison.Ordinal))
            .Select(m => m.Model!).Distinct().Take(4).ToList();
        if (others.Count == 0) return "";
        return "Some earlier assistant messages in this conversation were written by other models (" + string.Join("; ", others) +
               "). Treat them as part of this same conversation: continue from them consistently, keep their facts and decisions, and do not say that you cannot see them.";
    }

    public sealed record Result(List<ChatMessage> History, string Note);

    /// <summary>
    /// Returns the history with tool logs added in front of the answers that have them (copies; stored messages are not changed)
    /// and the system-prompt notes (tool log explanation, model switch).
    /// </summary>
    public static Result Apply(List<ChatMessage> history, ToolOptions opts, string? currentCaption, Func<string, string>? clean = null)
    {
        var notes = new List<string>();
        var sw = SwitchNote(history, currentCaption);
        if (sw.Length > 0) notes.Add(sw);

        if (!opts.KeepInHistory || !history.Any(m => m.Role == "assistant" && m.Tools is { Count: > 0 }))
            return new Result(history, string.Join("\n\n", notes));

        var budget = Math.Max(0, opts.HistoryBudgetChars);
        var resultChars = Math.Max(100, opts.HistoryResultChars);
        var blocks = new Dictionary<ChatMessage, string>();
        for (var i = history.Count - 1; i >= 0 && budget > 0; i--)
        {
            var m = history[i];
            if (m.Role != "assistant" || m.Tools is not { Count: > 0 }) continue;
            var b = Block(m.Tools, resultChars, ref budget);
            if (b.Length > 0) blocks[m] = b;
        }
        if (blocks.Count == 0) return new Result(history, string.Join("\n\n", notes));

        var list = new List<ChatMessage>(history.Count);
        foreach (var m in history)
        {
            if (!blocks.TryGetValue(m, out var b)) { list.Add(m); continue; }
            var text = clean != null ? clean(m.Content ?? "") : m.Content ?? "";
            list.Add(new ChatMessage
            {
                Role = m.Role,
                Content = b + (text.Length > 0 ? "\n\n" + text : ""),
                Attachments = m.Attachments,
                Model = m.Model,
                ErrorText = m.ErrorText
            });
        }
        notes.Insert(0, SystemNoteText);
        return new Result(list, string.Join("\n\n", notes));
    }
}
