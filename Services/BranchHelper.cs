using System.Text.Json;
using AiChat.Models;

namespace AiChat.Services;

/// <summary>Pure parts of chat branching.</summary>
public static class BranchHelper
{
    static readonly JsonSerializerOptions Opts = new();

    /// <summary>Independent copy of a message (edit versions are not copied: only the version that is shown).</summary>
    public static ChatMessage CloneMessage(ChatMessage m)
    {
        var c = JsonSerializer.Deserialize<ChatMessage>(JsonSerializer.Serialize(m, Opts), Opts)!;
        c.Versions = null;
        c.VersionIndex = 0;
        if (c.Pair != null) { c.Pair.Versions = null; c.Pair.VersionIndex = 0; }
        return c;
    }

    /// <summary>The settings of the source chat with the copied messages (the summary is not copied; it is made again when needed).</summary>
    public static Conversation NewBranch(Conversation src, List<ChatMessage> messages) => new()
    {
        Title = (src.Title.StartsWith("⑂ ") ? src.Title : "⑂ " + src.Title),
        ProviderId = src.ProviderId,
        Model = src.Model,
        ProjectId = src.ProjectId,
        PersonaId = src.PersonaId,
        Memory = src.Memory,
        Tools = src.Tools,
        Agent = src.Agent,
        AgentId = src.AgentId,
        Gen = src.Gen?.Copy(),
        ArenaProviderId = src.ArenaProviderId,
        ArenaModel = src.ArenaModel,
        Tags = src.Tags.ToList(),
        ParentId = src.Id,
        ParentTitle = src.Title,
        BranchAt = messages.Count,
        Messages = messages,
        Updated = DateTime.UtcNow
    };
}
