using AiChat.Models;
using AiChat.Services;
using Xunit;

namespace AiChat.Tests;

public class SyncCoreTests
{
    static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    static Conversation Chat(string id, int minutes, string title = "t") => new() { Id = id, Title = title, Updated = T0.AddMinutes(minutes) };

    [Fact]
    public void Union_of_chats_from_both_devices()
    {
        var l = new SyncPackage { Conversations = { Chat("a", 1) } };
        var r = new SyncPackage { Conversations = { Chat("b", 2) } };
        var res = SyncMerge.Merge(l, r, T0.AddDays(1));
        Assert.Equal(new[] { "b", "a" }, res.Merged.Conversations.Select(c => c.Id).ToArray());
        Assert.True(res.ChangedLocal);
        Assert.True(res.ChangedRemote);
    }

    [Fact]
    public void Newer_version_wins_and_keeps_the_local_instance_when_local_is_newer()
    {
        var mine = Chat("a", 5, "mine");
        var l = new SyncPackage { Conversations = { mine } };
        var r = new SyncPackage { Conversations = { Chat("a", 2, "theirs") } };
        var res = SyncMerge.Merge(l, r, T0.AddDays(1));
        Assert.Same(mine, res.Merged.Conversations.Single());
        Assert.False(res.ChangedLocal);
        Assert.True(res.ChangedRemote);

        var res2 = SyncMerge.Merge(r, l, T0.AddDays(1));
        Assert.Equal("mine", res2.Merged.Conversations.Single().Title);
        Assert.True(res2.ChangedLocal);
    }

    [Fact]
    public void Deleted_chat_is_not_brought_back_but_a_newer_edit_survives()
    {
        var l = new SyncPackage { Deleted = { new SyncTomb { Kind = "chat", Id = "a", At = T0.AddMinutes(10) } } };
        var r = new SyncPackage { Conversations = { Chat("a", 5), Chat("b", 20) } };
        r.Deleted.Add(new SyncTomb { Kind = "chat", Id = "b", At = T0.AddMinutes(10) });
        var res = SyncMerge.Merge(l, r, T0.AddDays(1));
        Assert.Equal(new[] { "b" }, res.Merged.Conversations.Select(c => c.Id).ToArray());
        Assert.True(res.ChangedRemote);
    }

    [Fact]
    public void Old_tombstones_are_dropped()
    {
        var l = new SyncPackage { Deleted = { new SyncTomb { Kind = "chat", Id = "a", At = T0 } } };
        var res = SyncMerge.Merge(l, null, T0.AddDays(200));
        Assert.Empty(res.Merged.Deleted);
    }

    [Fact]
    public void Memory_is_united_and_deletions_win()
    {
        var m1 = new MemoryItem { Id = "1", Text = "x" };
        var m2 = new MemoryItem { Id = "2", Text = "y" };
        var m3 = new MemoryItem { Id = "3", Text = "z" };
        var l = new SyncPackage { Memory = { m1, m3 } };
        l.Deleted.Add(new SyncTomb { Kind = "mem", Id = "3", At = T0 });
        var r = new SyncPackage { Memory = { m2, m3 } };
        var res = SyncMerge.Merge(l, r, T0.AddDays(1));
        Assert.Equal(new[] { "1", "2" }, res.Merged.Memory.Select(m => m.Id).OrderBy(x => x).ToArray());
    }

    [Fact]
    public void Identical_data_changes_nothing()
    {
        var c = Chat("a", 1);
        var l = new SyncPackage { Conversations = { c } };
        var r = new SyncPackage { Conversations = { Chat("a", 1) } };
        var res = SyncMerge.Merge(l, r, T0.AddDays(1));
        Assert.False(res.ChangedLocal);
        Assert.False(res.ChangedRemote);
    }

    [Fact]
    public void Crypto_roundtrip_and_wrong_pass()
    {
        var data = System.Text.Encoding.UTF8.GetBytes("سلام hello");
        var enc = SyncCrypto.Encrypt(data, "secret");
        Assert.Equal(data, SyncCrypto.Decrypt(enc, "secret"));
        Assert.Null(SyncCrypto.Decrypt(enc, "other"));
        enc[^40] ^= 1;
        Assert.Null(SyncCrypto.Decrypt(enc, "secret"));
        Assert.Null(SyncCrypto.Decrypt(new byte[10], "secret"));
    }

    [Fact]
    public void Package_roundtrip()
    {
        var p = new SyncPackage { Conversations = { Chat("a", 3, "عنوان") }, Memory = { new MemoryItem { Id = "m", Text = "t" } } };
        p.Conversations[0].Messages.Add(new ChatMessage { Role = "user", Content = "hi" });
        var back = SyncJson.Unpack(SyncJson.Pack(p, "pw"), "pw")!;
        Assert.Equal("عنوان", back.Conversations[0].Title);
        Assert.Equal("hi", back.Conversations[0].Messages[0].Content);
        Assert.Equal("m", back.Memory[0].Id);
        Assert.Null(SyncJson.Unpack(SyncJson.Pack(p, "pw"), "bad"));
    }
}
