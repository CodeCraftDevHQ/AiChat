using System.Text;
using System.Text.RegularExpressions;

namespace AiChat.Services;

/// <summary>Pure helpers of the Canvas panel (view / edit a code block, preview HTML, SVG and Markdown).</summary>
public static class CanvasHelper
{
    /// <summary>"html", "svg", "md" or "" (code only, no preview).</summary>
    public static string Kind(string? lang, string? text)
    {
        var l = (lang ?? "").Trim().ToLowerInvariant();
        var t = (text ?? "").TrimStart();
        if (l is "html" or "htm") return "html";
        if (l == "svg") return "svg";
        if (l is "md" or "markdown") return "md";
        if (l is "" or "code" or "xml")
        {
            if (t.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) || t.StartsWith("<html", StringComparison.OrdinalIgnoreCase)) return "html";
            if (t.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)) return "svg";
        }
        return "";
    }

    /// <summary>A code fence that is longer than any run of backticks inside the text.</summary>
    public static string Fence(string text)
    {
        var max = 0;
        var run = 0;
        foreach (var c in text)
        {
            if (c == '`') { run++; if (run > max) max = run; } else run = 0;
        }
        return new string('`', Math.Max(3, max + 1));
    }

    /// <summary>The chat message that asks the model to change the edited text.</summary>
    public static string AskMessage(string instruction, string? lang, string text)
    {
        var f = Fence(text);
        var l = (lang ?? "").Trim();
        if (l == "code") l = "";
        return instruction.Trim() + "\n\n" + f + l + "\n" + text.TrimEnd('\n') + "\n" + f;
    }

    public static string Ext(string? lang) => (lang ?? "").Trim().ToLowerInvariant() switch
    {
        "html" or "htm" => "html", "svg" => "svg", "md" or "markdown" => "md", "css" => "css",
        "js" or "javascript" => "js", "ts" or "typescript" => "ts", "json" => "json",
        "python" or "py" => "py", "csharp" or "cs" => "cs", "xml" => "xml", "sql" => "sql",
        "bash" or "sh" or "shell" => "sh", "java" => "java", "cpp" or "c++" => "cpp", "c" => "c",
        "go" => "go", "rust" or "rs" => "rs", "php" => "php", "yaml" or "yml" => "yml",
        _ => "txt"
    };

    const string Csp = "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data: blob:; media-src data: blob:; font-src data:; style-src 'unsafe-inline'; script-src 'unsafe-inline'\">";

    static readonly Regex HeadTag = new(@"<head[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Doctype = new(@"^\s*<!doctype[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The page shown in the sandboxed preview frame.
    /// <paramref name="bodyHtml"/> is the already rendered Markdown (only used for kind "md").
    /// Without <paramref name="allowNet"/> the page cannot load anything from the internet.</summary>
    public static string PreviewHtml(string kind, string text, bool allowNet, string? bodyHtml = null)
    {
        var csp = allowNet ? "" : Csp;
        switch (kind)
        {
            case "svg":
                return "<!doctype html><html><head><meta charset=\"utf-8\">" + csp + "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"></head>" +
                       "<body style=\"margin:0;display:grid;place-items:center;min-height:100vh;background:#fff\">" + text + "</body></html>";
            case "md":
                return "<!doctype html><html><head><meta charset=\"utf-8\">" + csp + "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
                       "<style>body{font:15px/1.7 system-ui,Segoe UI,Tahoma,sans-serif;margin:16px;color:#222;background:#fff}pre{background:#f4f4f6;padding:10px;overflow:auto;border-radius:8px}code{font-family:Consolas,monospace}table{border-collapse:collapse}td,th{border:1px solid #ccc;padding:4px 8px}img{max-width:100%}</style></head><body>" +
                       (bodyHtml ?? "") + "</body></html>";
            default:
                if (csp.Length == 0) return text;
                var m = HeadTag.Match(text);
                if (m.Success) return text.Insert(m.Index + m.Length, csp);
                var d = Doctype.Match(text);
                if (d.Success) return text.Insert(d.Index + d.Length, csp);
                return csp + text;
        }
    }
}
