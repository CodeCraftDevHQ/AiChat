using AiChat.Models;
using AiChat.Services;
using Xunit;

namespace AiChat.Tests;

public class ContextTrimTests
{
    static ChatMessage U(string t, params string[] files) => new() { Role = "user", Content = t, Attachments = files.Select(f => new Attachment { Name = f, Kind = "image" }).ToList() };
    static ChatMessage A(string t) => new() { Role = "assistant", Content = t };
    static string Big(int tokens) => new('x', tokens * 3);

    static List<ChatMessage> Chat(int pairs, int tokensEach)
    {
        var l = new List<ChatMessage>();
        for (var i = 0; i < pairs; i++) { l.Add(U(Big(tokensEach))); l.Add(A(Big(tokensEach))); }
        l.Add(U("last"));
        return l;
    }

    [Fact]
    public void Window_off_or_small_chat_keeps_everything()
    {
        var c = Chat(3, 100);
        Assert.Equal(0, ContextTrim.NextWindowStart(c, 0, 0));
        Assert.Equal(0, ContextTrim.NextWindowStart(c, 0, 10_000));
    }

    [Fact]
    public void Window_moves_to_a_user_message_and_refills_to_70_percent()
    {
        var c = Chat(10, 100); // 20 messages of 100 tokens + "last"
        var s = ContextTrim.NextWindowStart(c, 0, 1000);
        Assert.True(s > 0);
        Assert.Equal("user", c[s].Role);
        var tokens = c.Skip(s).Sum(m => ContextTrim.Cost(m));
        Assert.True(tokens <= 1000);
        Assert.True(tokens >= 400);
    }

    [Fact]
    public void Window_start_stays_while_the_chat_still_fits()
    {
        var c = Chat(10, 100);
        var s = ContextTrim.NextWindowStart(c, 0, 1000);
        c.Add(A("short answer"));
        c.Add(U("next question"));
        Assert.Equal(s, ContextTrim.NextWindowStart(c, s, 1000));
    }

    [Fact]
    public void Window_never_passes_the_newest_user_message()
    {
        var c = new List<ChatMessage> { U("a"), A("b"), U(Big(5000)) };
        var s = ContextTrim.NextWindowStart(c, 0, 1000);
        Assert.Equal(2, s);
        Assert.Equal(0, ContextTrim.NextWindowStart(new List<ChatMessage>(), 0, 1000));
    }

    [Fact]
    public void Window_tolerates_a_stale_start()
    {
        var c = Chat(2, 10);
        Assert.Equal(c.Count - 1, ContextTrim.NextWindowStart(c, 999, 1000)); // the last user message
    }

    [Fact]
    public void Old_attachments_are_replaced_by_names()
    {
        var h = new List<ChatMessage> { U("see", "a.png"), A("ok"), U("and", "b.png"), A("ok"), U("now", "c.png") };
        var r = ContextTrim.DropOldAttachments(h, 2);
        Assert.Empty(r[0].Attachments);
        Assert.Contains("a.png", r[0].Content);
        Assert.Single(r[2].Attachments);
        Assert.Single(r[4].Attachments);
        Assert.Same(h, ContextTrim.DropOldAttachments(h, 0));
        Assert.Same(h, ContextTrim.DropOldAttachments(h, 3));
        Assert.Single(h[0].Attachments); // the original is untouched
    }

    [Fact]
    public void Long_old_messages_are_cut_but_recent_ones_are_not()
    {
        var long1 = new string('a', 5000);
        var h = new List<ChatMessage> { U("q"), A(long1), U("q2"), A("short"), U("q3"), A(long1), U("q4") };
        var r = ContextTrim.CutLongMessages(h, 1000);
        Assert.True(r[1].Content.Length < 1300);
        Assert.Contains("cut to save space", r[1].Content);
        Assert.Equal(long1, r[5].Content);   // one of the last four
        Assert.Same(h[3], r[3]);
        Assert.Same(h, ContextTrim.CutLongMessages(h, 0));
    }

    [Fact]
    public void Costs_count_attachments_and_omitted_note_is_empty_for_zero()
    {
        var m = U("hi", "a.png");
        Assert.True(ContextTrim.Cost(m) >= 800);
        m.Attachments[0].Excluded = true;
        Assert.True(ContextTrim.Cost(m) < 10);
        Assert.Equal("", ContextTrim.OmittedNote(0));
        Assert.Contains("12", ContextTrim.OmittedNote(12));
    }
}
