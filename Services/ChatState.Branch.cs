using System.Text.Json;
using AiChat.Models;

namespace AiChat.Services;

/// <summary>Branches: a new chat that starts as a copy of another chat up to one answer.</summary>
public partial class ChatState
{
    /// <summary>Messages 0..index (inclusive) as independent copies; attachment files are copied too, so deleting one chat never breaks the other.</summary>
    public async Task<Conversation?> BranchFromAsync(int index)
    {
        var src = Active;
        if (src == null || IsStreaming || index < 0 || index >= src.Messages.Count) return null;

        var copies = new List<ChatMessage>();
        foreach (var m in src.Messages.Take(index + 1))
        {
            var c = BranchHelper.CloneMessage(m);
            await CopyAttachmentsAsync(c.Attachments);
            if (c.Pair != null) await CopyAttachmentsAsync(c.Pair.Attachments);
            copies.Add(c);
        }

        var branch = BranchHelper.NewBranch(src, copies);
        Conversations.Insert(0, branch);
        OpenConversation(branch);
        ShowToast(L["شاخه‌ی تازه ساخته شد"]);
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
        return branch;
    }

    async Task CopyAttachmentsAsync(List<Attachment> list)
    {
        for (var i = 0; i < list.Count; i++)
        {
            var a = list[i];
            var bytes = StorageService.ReadAttachmentSync(a);
            if (bytes == null) continue; // the file is already gone: keep the entry, it shows "no longer available"
            var saved = await _storage.SaveAttachmentAsync(a.Name, a.MimeType, a.Kind, bytes);
            saved.Seed = a.Seed;
            saved.PdfMode = a.PdfMode;
            saved.Excluded = a.Excluded;
            list[i] = saved;
        }
    }

    /// <summary>Opens the chat this one was branched from (if it still exists).</summary>
    public void OpenParentChat()
    {
        var id = Active?.ParentId;
        var parent = id == null ? null : Conversations.FirstOrDefault(c => c.Id == id);
        if (parent != null) OpenConversation(parent);
    }

    public bool ParentExists => Active?.ParentId is { } id && Conversations.Any(c => c.Id == id);
}
