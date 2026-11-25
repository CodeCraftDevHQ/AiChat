using System.Text.Json.Nodes;
using AiChat.Services;
using Xunit;

namespace AiChat.Tests;

public class McpResourcesTests
{
    static JsonNode J(string s) => JsonNode.Parse(s)!;

    [Fact]
    public void Resources_are_parsed_and_nameless_uris_skipped()
    {
        var l = McpClient.ParseResources(J("{\"resources\":[{\"uri\":\"file:///a.txt\",\"name\":\"A\",\"description\":\"d\",\"mimeType\":\"text/plain\"},{\"uri\":\"x://b\"},{\"name\":\"no uri\"}]}"));
        Assert.Equal(2, l.Count);
        Assert.Equal("A", l[0].Name);
        Assert.Equal("text/plain", l[0].MimeType);
        Assert.Equal("x://b", l[1].Name);
    }

    [Fact]
    public void Resource_contents_text_and_blob()
    {
        var t = McpClient.FormatResourceContents(J("{\"contents\":[{\"uri\":\"a\",\"text\":\"hello\"},{\"uri\":\"b\",\"mimeType\":\"image/png\",\"blob\":\"AAAA\"}]}"));
        Assert.Contains("hello", t);
        Assert.Contains("[binary: image/png", t);
        Assert.DoesNotContain("AAAA", t);
        Assert.Equal("", McpClient.FormatResourceContents(null));
    }

    [Fact]
    public void Prompts_with_arguments_are_parsed()
    {
        var l = McpClient.ParsePrompts(J("{\"prompts\":[{\"name\":\"review\",\"description\":\"Review code\",\"arguments\":[{\"name\":\"code\",\"required\":true},{\"name\":\"lang\",\"description\":\"language\"}]},{\"description\":\"no name\"}]}"));
        var p = Assert.Single(l);
        Assert.Equal("review", p.Name);
        Assert.Equal(2, p.Args.Count);
        Assert.True(p.Args[0].Required);
        Assert.False(p.Args[1].Required);
    }

    [Fact]
    public void Prompt_messages_become_one_text()
    {
        Assert.Equal("Do it", McpClient.FormatPrompt(J("{\"messages\":[{\"role\":\"user\",\"content\":{\"type\":\"text\",\"text\":\"Do it\"}}]}")));
        var two = McpClient.FormatPrompt(J("{\"messages\":[{\"role\":\"user\",\"content\":{\"type\":\"text\",\"text\":\"A\"}},{\"role\":\"assistant\",\"content\":{\"type\":\"text\",\"text\":\"B\"}}]}"));
        Assert.Equal("user: A\n\nassistant: B", two);
        Assert.Equal("[image]", McpClient.FormatPrompt(J("{\"messages\":[{\"role\":\"user\",\"content\":{\"type\":\"image\"}}]}")));
        Assert.Equal("", McpClient.FormatPrompt(J("{}")));
    }

    [Fact]
    public void Resource_tools_follow_disabled_list_and_names_are_unique()
    {
        var cfg = new McpServerConfig { Name = "Docs" };
        var used = new HashSet<string>();
        var tools = McpToolBuilder.BuildResourceTools(cfg, null!, used);
        Assert.Equal(2, tools.Count);
        Assert.Equal("Docs: read_resource", tools[1].Label);
        Assert.All(tools, t => Assert.Equal("mcp", t.Source));
        Assert.Equal(2, used.Count);

        cfg.DisabledTools.Add("read_resource");
        var one = McpToolBuilder.BuildResourceTools(cfg, null!, new HashSet<string>());
        Assert.Single(one);
        Assert.Equal("Docs: list_resources", one[0].Label);
    }
}
