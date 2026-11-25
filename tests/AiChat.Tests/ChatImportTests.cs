using System.IO.Compression;
using System.Text;
using AiChat.Services;
using Xunit;

namespace AiChat.Tests;

public class ChatImportTests
{
    const string Gpt = @"[{
      ""title"": ""Calculator"", ""conversation_id"": ""abc"", ""update_time"": 1700000000.5, ""current_node"": ""n4"",
      ""mapping"": {
        ""root"": { ""id"": ""root"", ""message"": null, ""parent"": null, ""children"": [""n1""] },
        ""n1"": { ""id"": ""n1"", ""parent"": ""root"", ""children"": [""n2""], ""message"": { ""author"": {""role"": ""system""}, ""content"": {""content_type"": ""text"", ""parts"": [""sys""]} } },
        ""n2"": { ""id"": ""n2"", ""parent"": ""n1"", ""children"": [""n3"", ""x3""], ""message"": { ""author"": {""role"": ""user""}, ""content"": {""content_type"": ""text"", ""parts"": [""Write a calculator""]} } },
        ""x3"": { ""id"": ""x3"", ""parent"": ""n2"", ""children"": [], ""message"": { ""author"": {""role"": ""assistant""}, ""content"": {""content_type"": ""text"", ""parts"": [""OLD BRANCH""]} } },
        ""n3"": { ""id"": ""n3"", ""parent"": ""n2"", ""children"": [""n4""], ""message"": { ""author"": {""role"": ""assistant""}, ""metadata"": {""model_slug"": ""gpt-4o""}, ""content"": {""content_type"": ""text"", ""parts"": [""Hereciteturn0search0 it is""]} } },
        ""n4"": { ""id"": ""n4"", ""parent"": ""n3"", ""children"": [], ""message"": { ""author"": {""role"": ""assistant""}, ""metadata"": {""model_slug"": ""gpt-4o""}, ""content"": {""content_type"": ""multimodal_text"", ""parts"": [""More"", {""asset_pointer"": ""file-service://x""}]} } }
      }
    }]";

    const string Claude = @"[{
      ""uuid"": ""u1"", ""name"": """", ""updated_at"": ""2025-03-01T10:00:00.000000Z"",
      ""chat_messages"": [
        { ""sender"": ""human"", ""text"": ""Hello Claude"", ""attachments"": [ { ""file_name"": ""a.txt"", ""extracted_content"": ""file body"" } ] },
        { ""sender"": ""assistant"", ""text"": """", ""content"": [ { ""type"": ""text"", ""text"": ""Hi there"" }, { ""type"": ""tool_use"" } ] }
      ]
    }]";

    static ChatImport.Result Run(string json)
    {
        var r = new ChatImport.Result();
        ChatImport.Parse(json, r);
        return r;
    }

    [Fact]
    public void ChatGpt_follows_the_current_branch_and_cleans_text()
    {
        var r = Run(Gpt);
        var c = Assert.Single(r.Chats);
        Assert.Equal("ChatGPT", r.Source);
        Assert.Equal("gpt-abc", c.Id);
        Assert.Equal("Calculator", c.Title);
        Assert.Contains("ChatGPT", c.Tags);
        Assert.Equal(2, c.Messages.Count);                      // user + (two assistant parts merged)
        Assert.Equal("Write a calculator", c.Messages[0].Content);
        Assert.StartsWith("Here it is", c.Messages[1].Content);   // citation marks removed
        Assert.Contains("More", c.Messages[1].Content);
        Assert.Contains("[image]", c.Messages[1].Content);
        Assert.DoesNotContain("OLD BRANCH", c.Messages[1].Content);
        Assert.Equal("ChatGPT · gpt-4o", c.Messages[1].Model);
        Assert.Equal(2023, c.Updated.Year);
    }

    [Fact]
    public void Claude_messages_text_blocks_and_attachments()
    {
        var r = Run(Claude);
        var c = Assert.Single(r.Chats);
        Assert.Equal("Claude", r.Source);
        Assert.Equal("claude-u1", c.Id);
        Assert.Equal("Hello Claude", c.Title);                    // empty name: first message
        Assert.Equal(2, c.Messages.Count);
        Assert.Contains("file body", c.Messages[0].Content);
        Assert.Equal("Hi there", c.Messages[1].Content);
        Assert.Equal(new DateTime(2025, 3, 1, 10, 0, 0, DateTimeKind.Utc), c.Updated);
    }

    [Fact]
    public void Not_an_export_gives_an_error_and_empty_chats_are_dropped()
    {
        Assert.NotNull(Run("[{\"foo\":1}]").Error);
        Assert.NotNull(Run("{\"a\":1}").Error);
        Assert.Empty(Run("[{\"uuid\":\"x\",\"chat_messages\":[]}]").Chats);
    }

    [Fact]
    public void Zip_with_sharded_files_and_plain_json()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            foreach (var (name, text) in new[] { ("export/conversations-000.json", Gpt), ("export/conversations-001.json", Gpt.Replace("abc", "def")), ("export/user.json", "{}") })
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(text);
            }
        }
        ms.Position = 0;
        var r = ChatImport.FromStream(ms, "export.zip");
        Assert.Null(r.Error);
        Assert.Equal(2, r.Chats.Count);

        var plain = ChatImport.FromStream(new MemoryStream(Encoding.UTF8.GetBytes(Claude)), "conversations.json");
        Assert.Single(plain.Chats);

        using var empty = new MemoryStream();
        using (var z = new ZipArchive(empty, ZipArchiveMode.Create, true)) { z.CreateEntry("readme.txt"); }
        empty.Position = 0;
        Assert.NotNull(ChatImport.FromStream(empty, "x.zip").Error);
        Assert.NotNull(ChatImport.FromStream(new MemoryStream(Encoding.UTF8.GetBytes("not json")), "x.json").Error);
    }
}
