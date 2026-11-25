using AiChat.Services;
using Xunit;

namespace AiChat.Tests;

public class CanvasHelperTests
{
    [Theory]
    [InlineData("html", "x", "html")]
    [InlineData("", "<!DOCTYPE html><p>", "html")]
    [InlineData("code", "  <html><body>", "html")]
    [InlineData("svg", "x", "svg")]
    [InlineData("xml", "<svg width='1'/>", "svg")]
    [InlineData("markdown", "# a", "md")]
    [InlineData("python", "print(1)", "")]
    [InlineData("", "plain text", "")]
    [InlineData(null, null, "")]
    public void Kind_detects_previewable_blocks(string? lang, string? text, string kind)
        => Assert.Equal(kind, CanvasHelper.Kind(lang, text));

    [Fact]
    public void Fence_is_longer_than_inner_backticks()
    {
        Assert.Equal("```", CanvasHelper.Fence("a"));
        Assert.Equal("```", CanvasHelper.Fence("``x``"));
        Assert.Equal("````", CanvasHelper.Fence("```js\nx\n```"));
    }

    [Fact]
    public void AskMessage_contains_request_and_fenced_text()
    {
        var m = CanvasHelper.AskMessage(" add a button ", "html", "<b>x</b>\n");
        Assert.StartsWith("add a button", m);
        Assert.Contains("```html\n<b>x</b>\n```", m);
        Assert.Contains("````", CanvasHelper.AskMessage("x", "md", "```a```"));
        Assert.Contains("```\nabc\n```", CanvasHelper.AskMessage("x", "code", "abc"));
    }

    [Fact]
    public void Preview_adds_csp_unless_net_allowed()
    {
        var p = CanvasHelper.PreviewHtml("html", "<html><head><title>t</title></head><body></body></html>", false);
        Assert.Contains("Content-Security-Policy", p);
        Assert.True(p.IndexOf("Content-Security-Policy", StringComparison.Ordinal) < p.IndexOf("<title>", StringComparison.Ordinal));
        Assert.Equal("<p>x</p>", CanvasHelper.PreviewHtml("html", "<p>x</p>", true));
        var d = CanvasHelper.PreviewHtml("html", "<!doctype html><p>x</p>", false);
        Assert.StartsWith("<!doctype html><meta", d);
        Assert.StartsWith("<meta", CanvasHelper.PreviewHtml("html", "<p>x</p>", false));
    }

    [Fact]
    public void Svg_and_markdown_are_wrapped()
    {
        Assert.Contains("<svg", CanvasHelper.PreviewHtml("svg", "<svg/>", true));
        var m = CanvasHelper.PreviewHtml("md", "# a", false, "<h1>a</h1>");
        Assert.Contains("<h1>a</h1>", m);
        Assert.Contains("Content-Security-Policy", m);
    }

    [Theory]
    [InlineData("html", "html")] [InlineData("python", "py")] [InlineData("csharp", "cs")] [InlineData("weird", "txt")] [InlineData(null, "txt")]
    public void Ext_maps_languages(string? lang, string ext) => Assert.Equal(ext, CanvasHelper.Ext(lang));
}
