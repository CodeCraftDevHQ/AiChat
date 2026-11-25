using AiChat.Models;

namespace AiChat.Services;

/// <summary>Settings that make the request to the model smaller (the chat itself is never changed).</summary>
public class EconomyOptions
{
    /// <summary>Keep about this many (estimated) tokens of the newest messages; older ones are left out. 0 = off.</summary>
    public int WindowTokens { get; set; }
    /// <summary>Send attachments only of the newest N user messages (0 = all).</summary>
    public int AttachKeep { get; set; }
    /// <summary>Cut older messages longer than this many characters (0 = off).</summary>
    public int OldMessageChars { get; set; }

    public bool Any => WindowTokens > 0 || AttachKeep > 0 || OldMessageChars > 0;
}

/// <summary>Pure helpers that shrink the history of a request.</summary>
public static class ContextTrim
{
    /// <summary>After a trim the window is filled to this share, so the start stays the same for many messages (good for provider-side prompt caches).</summary>
    public const double Refill = 0.7;
    /// <summary>The newest messages are never cut.</summary>
    public const int KeepRecent = 4;

    public static int AttachmentTokens(Attachment a)
    {
        if (a.Excluded) return 0;
        return a.Kind switch
        {
            "image" => 800,
            "text" or "pdf" => (int)Math.Min(200_000, a.Size / 3),
            _ => 50
        };
    }

    public static int Cost(ChatMessage m, Func<ChatMessage, string>? text = null) =>
        SummaryHelper.EstimateTokens(text != null ? text(m) : m.Content) + m.Attachments.Sum(AttachmentTokens);

    /// <summary>
    /// Where the window of sent messages starts. <paramref name="current"/> is the start used before; it only moves forward,
    /// and only when the messages from it exceed <paramref name="maxTokens"/> (then it moves until about 70% is left).
    /// The start is always a user message and never after the newest user message.
    /// </summary>
    public static int NextWindowStart(IReadOnlyList<ChatMessage> msgs, int current, int maxTokens, Func<ChatMessage, string>? text = null)
    {
        if (maxTokens <= 0 || msgs.Count == 0) return 0;
        var lastUser = -1;
        for (var i = msgs.Count - 1; i >= 0; i--) if (msgs[i].Role == "user") { lastUser = i; break; }
        if (lastUser < 0) return 0;
        var start = Math.Clamp(current, 0, lastUser);
        var costs = msgs.Select(m => Cost(m, text)).ToList();
        var total = 0;
        for (var i = start; i < msgs.Count; i++) total += costs[i];
        if (total <= maxTokens) return start;

        var target = (int)(maxTokens * Refill);
        while (start < msgs.Count - 1 && total > target) total -= costs[start++];

        while (start < lastUser && msgs[start].Role != "user") start++;
        return Math.Min(start, lastUser);
    }

    public static string OmittedNote(int count) =>
        count <= 0 ? "" : $"The first {count} messages of this conversation are not included here to keep the request small. Ask the user if you need something from them.";

    static ChatMessage With(ChatMessage m, string content, List<Attachment> attachments) => new()
    {
        Role = m.Role, Content = content, Attachments = attachments, Model = m.Model, ErrorText = m.ErrorText
    };

    /// <summary>Attachments of all but the newest <paramref name="keep"/> user messages are replaced by a note with their names.</summary>
    public static List<ChatMessage> DropOldAttachments(List<ChatMessage> history, int keep)
    {
        if (keep <= 0) return history;
        var users = new List<int>();
        for (var i = 0; i < history.Count; i++) if (history[i].Role == "user") users.Add(i);
        if (users.Count <= keep) return history;
        var firstKept = users[users.Count - keep];

        var list = new List<ChatMessage>(history.Count);
        for (var i = 0; i < history.Count; i++)
        {
            var m = history[i];
            if (i >= firstKept || m.Attachments.Count == 0) { list.Add(m); continue; }
            var names = string.Join(", ", m.Attachments.Select(a => a.Name));
            list.Add(With(m, (m.Content ?? "") + $"\n\n[Attachments sent earlier and not repeated: {names}]", new List<Attachment>()));
        }
        return list;
    }

    /// <summary>Older long messages keep their beginning and end; the middle is replaced by a marker.</summary>
    public static List<ChatMessage> CutLongMessages(List<ChatMessage> history, int maxChars)
    {
        if (maxChars <= 0) return history;
        maxChars = Math.Max(200, maxChars);
        var list = new List<ChatMessage>(history.Count);
        for (var i = 0; i < history.Count; i++)
        {
            var m = history[i];
            var text = m.Content ?? "";
            if (i >= history.Count - KeepRecent || text.Length <= maxChars) { list.Add(m); continue; }
            var head = (int)(maxChars * 0.6);
            var tail = maxChars - head;
            list.Add(With(m, text[..head] + $"\n[... {text.Length - maxChars} characters cut to save space ...]\n" + text[^tail..], m.Attachments));
        }
        return list;
    }
}
