using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiChat.Models;

namespace AiChat.Services;

/// <summary>Reads the data exports of ChatGPT and Claude (conversations.json, inside the zip or alone) into chats.</summary>
public static class ChatImport
{
    public class Result
    {
        public List<Conversation> Chats { get; } = new();
        /// <summary>"ChatGPT", "Claude" or "".</summary>
        public string Source { get; set; } = "";
        public string? Error { get; set; }
    }

    static readonly Regex Cite = new(".*?", RegexOptions.Compiled | RegexOptions.Singleline);
    static readonly Regex PrivateUse = new("[-]", RegexOptions.Compiled);
    const int MaxAttachmentChars = 20_000;

    public static Result FromStream(Stream stream, string fileName)
    {
        var res = new Result();
        try
        {
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();
            var isZip = bytes.Length > 4 && bytes[0] == 'P' && bytes[1] == 'K';
            if (!isZip)
            {
                Parse(Encoding.UTF8.GetString(bytes), res);
            }
            else
            {
                using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                var entries = zip.Entries
                    .Where(e => Regex.IsMatch(Path.GetFileName(e.FullName), @"^conversations.*\.json$", RegexOptions.IgnoreCase))
                    .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (entries.Count == 0) { res.Error = "conversations.json was not found in the zip file."; return res; }
                foreach (var e in entries)
                {
                    using var r = new StreamReader(e.Open(), Encoding.UTF8);
                    Parse(r.ReadToEnd(), res);
                }
            }
            if (res.Error == null && res.Chats.Count == 0) res.Error = "No chats were found in the file.";
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            res.Error = "The file could not be read: " + ex.Message;
        }
        return res;
    }

    /// <summary>Adds the chats of one conversations.json text (the format is detected).</summary>
    public static void Parse(string json, Result res)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) { res.Error = "This is not a ChatGPT or Claude export."; return; }
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            Conversation? c = null;
            if (item.TryGetProperty("mapping", out var map) && map.ValueKind == JsonValueKind.Object) { c = FromChatGpt(item, map); if (c != null) res.Source = "ChatGPT"; }
            else if (item.TryGetProperty("chat_messages", out var msgs) && msgs.ValueKind == JsonValueKind.Array) { c = FromClaude(item, msgs); if (c != null) res.Source = "Claude"; }
            if (c != null && c.Messages.Count > 0) res.Chats.Add(c);
        }
        if (res.Chats.Count == 0 && res.Source.Length == 0 && doc.RootElement.GetArrayLength() > 0)
            res.Error = "This is not a ChatGPT or Claude export.";
    }

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static DateTime? Epoch(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Number) return null;
        try { return DateTimeOffset.FromUnixTimeMilliseconds((long)(v.GetDouble() * 1000)).UtcDateTime; } catch { return null; }
    }

    static DateTime? Iso(JsonElement e, string name)
    {
        var s = Str(e, name);
        return DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    }

    static string Clean(string s) => PrivateUse.Replace(Cite.Replace(s, ""), "").Trim();

    static void Add(Conversation c, string role, string text, string? model)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        var last = c.Messages.LastOrDefault();
        if (last != null && last.Role == role && role == "assistant")
        {
            last.Content += "\n\n" + text;
            return;
        }
        c.Messages.Add(new ChatMessage { Role = role, Content = text, Model = role == "assistant" ? model : null });
    }

    static string TitleOf(Conversation c, string title)
    {
        title = title.Trim();
        if (title.Length > 0) return title.Length > 80 ? title[..80] : title;
        var first = c.Messages.FirstOrDefault(m => m.Role == "user")?.Content ?? "";
        var nl = first.IndexOf('\n');
        if (nl >= 0) first = first[..nl];
        first = first.Trim();
        return first.Length == 0 ? "Imported chat" : first.Length > 60 ? first[..60] : first;
    }

    // ---- ChatGPT: a tree of messages; the chat is the path from current_node up to the root

    static Conversation? FromChatGpt(JsonElement item, JsonElement map)
    {
        var id = Str(item, "conversation_id");
        if (id.Length == 0) id = Str(item, "id");
        if (id.Length == 0) id = Guid.NewGuid().ToString("N");

        var path = new List<JsonElement>();
        var seen = new HashSet<string>();
        var node = Str(item, "current_node");
        if (node.Length == 0 || !map.TryGetProperty(node, out _))
        {
            // no current node: take the last leaf we can find
            foreach (var p in map.EnumerateObject())
                if (!p.Value.TryGetProperty("children", out var ch) || ch.ValueKind != JsonValueKind.Array || ch.GetArrayLength() == 0) node = p.Name;
        }
        while (node.Length > 0 && seen.Add(node) && map.TryGetProperty(node, out var n))
        {
            path.Add(n);
            node = Str(n, "parent");
        }
        path.Reverse();

        var c = new Conversation { Id = "gpt-" + id, Tags = new List<string> { "ChatGPT" } };
        foreach (var n in path)
        {
            if (!n.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.Object) continue;
            var role = m.TryGetProperty("author", out var au) ? Str(au, "role") : "";
            if (role != "user" && role != "assistant") continue;
            string? slug = null;
            if (m.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object)
            {
                if (meta.TryGetProperty("is_visually_hidden_from_conversation", out var hid) && hid.ValueKind == JsonValueKind.True) continue;
                slug = Str(meta, "model_slug");
            }
            if (!m.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object) continue;
            var type = Str(content, "content_type");
            if (type is not ("text" or "multimodal_text")) continue;
            var sb = new StringBuilder();
            if (content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.ValueKind == JsonValueKind.String) { var t = part.GetString() ?? ""; if (t.Length > 0) sb.Append(t).Append("\n\n"); }
                    else if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("asset_pointer", out _)) sb.Append("[image]\n\n");
                }
            Add(c, role, Clean(sb.ToString()), string.IsNullOrEmpty(slug) ? "ChatGPT" : "ChatGPT · " + slug);
        }
        c.Title = TitleOf(c, Str(item, "title"));
        c.Updated = Epoch(item, "update_time") ?? Epoch(item, "create_time") ?? DateTime.UtcNow;
        return c;
    }

    // ---- Claude: a flat list of messages

    static Conversation? FromClaude(JsonElement item, JsonElement msgs)
    {
        var id = Str(item, "uuid");
        if (id.Length == 0) id = Guid.NewGuid().ToString("N");
        var c = new Conversation { Id = "claude-" + id, Tags = new List<string> { "Claude" } };
        foreach (var m in msgs.EnumerateArray())
        {
            var sender = Str(m, "sender");
            var role = sender == "human" ? "user" : sender == "assistant" ? "assistant" : "";
            if (role.Length == 0) continue;
            var text = Str(m, "text");
            if (text.Length == 0 && m.TryGetProperty("content", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
                text = string.Join("\n\n", blocks.EnumerateArray().Where(b => Str(b, "type") == "text").Select(b => Str(b, "text")).Where(t => t.Length > 0));
            var sb = new StringBuilder(text);
            if (role == "user" && m.TryGetProperty("attachments", out var atts) && atts.ValueKind == JsonValueKind.Array)
                foreach (var a in atts.EnumerateArray())
                {
                    var body = Str(a, "extracted_content");
                    if (body.Length == 0) continue;
                    if (body.Length > MaxAttachmentChars) body = body[..MaxAttachmentChars] + "\n[... cut]";
                    sb.Append("\n\n--- File: ").Append(Str(a, "file_name")).Append(" ---\n").Append(body);
                }
            Add(c, role, sb.ToString(), "Claude");
        }
        c.Title = TitleOf(c, Str(item, "name"));
        c.Updated = Iso(item, "updated_at") ?? Iso(item, "created_at") ?? DateTime.UtcNow;
        return c;
    }
}
