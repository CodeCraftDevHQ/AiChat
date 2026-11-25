using AiChat.Models;

namespace AiChat.Services;

/// <summary>Bringing chats in from the data export of ChatGPT or Claude.</summary>
public partial class ChatState
{
    /// <summary>Adds the chats of the export. Chats that were imported before are skipped. Returns a message for the user.</summary>
    public async Task<string> ImportChatsAsync(Stream stream, string fileName)
    {
        var r = await Task.Run(() => ChatImport.FromStream(stream, fileName));
        if (r.Error != null) return L["وارد کردن ناموفق بود: "] + r.Error;

        var have = Conversations.Select(c => c.Id).ToHashSet();
        var added = 0;
        foreach (var c in r.Chats)
        {
            if (have.Contains(c.Id)) continue;
            Conversations.Add(c);
            added++;
        }
        var skipped = r.Chats.Count - added;
        if (added > 0)
        {
            Conversations = Conversations.OrderByDescending(c => c.Updated).ToList();
            await _storage.SaveConversationsAsync(Conversations);
            ScheduleSync();
        }
        Notify();
        return L.F("{0} گفتگو از {1} وارد شد", added, r.Source) + (skipped > 0 ? " · " + L.F("{0} مورد از قبل وجود داشت", skipped) : "");
    }
}
