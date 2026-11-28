using AiChat.Models;
using AiChat.Services;
using Xunit;

namespace AiChat.Tests;

public class BranchTests
{
    [Fact]
    public void CloneMessage_IsIndependent_AndDropsVersions()
    {
        var m = new ChatMessage
        {
            Role = "user", Content = "hi", VersionIndex = 1,
            Versions = new List<MessageVersion> { new(), new() },
            Attachments = { new Attachment { Name = "a.txt" } }
        };
        var c = BranchHelper.CloneMessage(m);
        Assert.Null(c.Versions);
        Assert.Equal(0, c.VersionIndex);
        Assert.Equal("hi", c.Content);
        Assert.NotSame(m.Attachments, c.Attachments);
        c.Content = "changed";
        Assert.Equal("hi", m.Content);
    }

    [Fact]
    public void CloneMessage_KeepsToolRecordsAndPair()
    {
        var m = new ChatMessage
        {
            Role = "assistant", Content = "ok", Model = "P · m",
            Tools = new List<ToolRecord> { new() { Name = "t", Args = "{}", Result = "r" } },
            Pair = new ChatMessage { Role = "assistant", Content = "b", Versions = new List<MessageVersion> { new() } }
        };
        var c = BranchHelper.CloneMessage(m);
        Assert.Single(c.Tools!);
        Assert.Equal("b", c.Pair!.Content);
        Assert.Null(c.Pair.Versions);
    }

    [Fact]
    public void NewBranch_CopiesSettings_AndLinksToParent()
    {
        var src = new Conversation
        {
            Title = "Plan", ProviderId = "p1", Model = "m1", ProjectId = "pr", PersonaId = "pe",
            Memory = true, Tools = false, Tags = { "x" }, Gen = new GenSettings { SystemPrompt = "s" },
            Summary = "old summary", SummaryUpTo = 4
        };
        var msgs = new List<ChatMessage> { new() { Content = "a" }, new() { Role = "assistant", Content = "b" } };
        var b = BranchHelper.NewBranch(src, msgs);
        Assert.Equal("⑂ Plan", b.Title);
        Assert.Equal(src.Id, b.ParentId);
        Assert.Equal("Plan", b.ParentTitle);
        Assert.Equal(2, b.BranchAt);
        Assert.NotEqual(src.Id, b.Id);
        Assert.Equal("m1", b.Model);
        Assert.True(b.Memory);
        Assert.False(b.Tools);
        Assert.Equal(new[] { "x" }, b.Tags);
        Assert.NotSame(src.Gen, b.Gen);
        Assert.Equal("s", b.Gen!.SystemPrompt);
        Assert.Equal(0, b.SummaryUpTo);
        Assert.True(string.IsNullOrEmpty(b.Summary));
    }

    [Fact]
    public void NewBranch_DoesNotStackPrefixes()
    {
        var src = new Conversation { Title = "⑂ Plan" };
        Assert.Equal("⑂ Plan", BranchHelper.NewBranch(src, new()).Title);
    }
}
