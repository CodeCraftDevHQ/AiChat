using AiChat.Models;

namespace AiChat.Services;

/// <summary>"What does the model get?": the parts of the next request of a chat, with sizes.</summary>
public partial class ChatState
{
    public Conversation? ContextTarget { get; private set; }

    public record ContextPart(string Label, int Chars, int Tokens, string Detail = "");

    public void OpenContext(Conversation c)
    {
        ContextTarget = c;
        if (IsNarrow) SidebarOpen = false;
        Notify();
    }

    public void CloseContext()
    {
        ContextTarget = null;
        Notify();
    }

    /// <summary>Sizes of what would be sent with the next message of the chat (the knowledge base and web search results are added per question and are not counted).</summary>
    public (List<ContextPart> Parts, List<string> Models) BuildContextReport(Conversation conv)
    {
        var parts = new List<ContextPart>();
        var provider = Providers.FirstOrDefault(p => p.Id == conv.ProviderId) ?? CurrentProvider;
        var model = string.IsNullOrWhiteSpace(conv.Model) ? CurrentModel : conv.Model;
        var project = ProjectOf(conv);

        ContextPart P(string label, string text, string detail = "") => new(label, text.Length, SummaryHelper.EstimateTokens(text), detail);

        var system = provider == null ? "" : BuildSystem(provider, project, conv, model);
        parts.Add(P(L["دستور سیستمی (شخصیت، پروژه، حافظه، تنظیمات)"], system));

        var msgs = conv.Messages.ToList();
        var skip = conv.SummaryUpTo > 0 && !string.IsNullOrWhiteSpace(conv.Summary) ? Math.Min(conv.SummaryUpTo, msgs.Count) : 0;
        if (skip > 0)
            parts.Add(P(L["خلاصه‌ی پیام‌های قدیمی"], conv.Summary, L.F("{0} پیام جایگزین شده", skip)));

        var windowed = ApplyWindow(conv, msgs.Skip(skip).ToList(), skip, false);
        if (windowed.Omitted > 0)
            parts.Add(new ContextPart(L["پیام‌های حذف‌شده از ابتدا (پنجره‌ی توکن)"], 0, 0, L.F("{0} پیام ارسال نمی‌شود", windowed.Omitted)));
        var live = ApplyLateTrim(windowed.History).Where(m => !(m.Role == "assistant" && string.IsNullOrEmpty(m.Content) && m.Attachments.Count == 0)).ToList();
        string Text(ChatMessage m) => m.Role == "assistant" ? ToolMarks.Strip(MarkdownRenderer.StripThink(m.Content ?? "")) : m.Content ?? "";
        var all = string.Concat(live.Select(Text));
        var files = live.Sum(m => m.Attachments.Count);
        parts.Add(P(L["پیام‌های گفتگو"], all, L.F("{0} پیام", live.Count)));
        if (files > 0)
        {
            var at = live.Sum(m => m.Attachments.Sum(ContextTrim.AttachmentTokens));
            parts.Add(new ContextPart(L["پیوست‌ها (تخمینی)"], at * 3, at, L.F("{0} پیوست", files)));
        }
        var defs = ToolDefTokens(conv, provider);
        if (defs > 0) parts.Add(new ContextPart(L["تعریف ابزارها (با هر پیام فرستاده می‌شود)"], defs * 3, defs));

        var withTools = ToolHistory.Apply(live, ToolOpts, null);
        var toolChars = withTools.History.Sum(m => (m.Content?.Length ?? 0)) - live.Sum(m => (m.Content?.Length ?? 0));
        var toolRecords = live.Sum(m => m.Tools?.Count ?? 0);
        if (toolRecords > 0)
            parts.Add(new ContextPart(L["نتیجه‌ی ابزارهای پاسخ‌های قبلی"], Math.Max(0, toolChars), Math.Max(0, toolChars + 2) / 3,
                ToolOpts.KeepInHistory ? L.F("{0} فراخوانی", toolRecords) : L["ارسال نمی‌شود (در تنظیمات ابزارها خاموش است)"]));

        var models = live.Where(m => m.Role == "assistant" && !string.IsNullOrWhiteSpace(m.Model)).Select(m => m.Model!).Distinct().ToList();
        return (parts, models);
    }
}
