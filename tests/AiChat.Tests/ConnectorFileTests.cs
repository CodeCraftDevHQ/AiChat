using System.Text;
using AiChat.Models;
using AiChat.Services;
using Xunit;
using static AiChat.Tests.Helpers;

namespace AiChat.Tests;

public class ConnectorFileTests
{
    static readonly byte[] Mp4 = { 0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70, 0x6D, 0x70, 0x34, 0x32, 1, 2, 3, 4 };

    static Attachment Att(string name, string kind, string mime, byte[] bytes)
    {
        var a = new Attachment { Name = name, Kind = kind, MimeType = mime, Size = bytes.Length };
        StorageService.Files[a.Id] = bytes;
        return a;
    }

    const string Viggle = """
    { "kind": "file", "auth": { "type": "bearer" },
      "request": { "method": "POST", "path": "/motions", "bodyType": "multipart",
        "body": {
          "motion_video": { "file": "{{video1_base64}}", "mime": "{{video1_mime}}", "filename": "{{video1_name}}" },
          "motion_video_url": "{{prompt|http}}",
          "type": "glb" } },
      "response": { "type": "json", "text": "$.id" } }
    """;

    [Fact]
    public async Task Video_is_sent_as_a_multipart_file_even_without_text()
    {
        var h = new FakeHandler(_ => FakeHandler.Json("{\"id\":\"mot_1\"}"));
        var run = await RunAsync(h, Cfg(Viggle), User("", Att("walk.mp4", "video", "video/mp4", Mp4)));
        var r = h.Requests[0];
        Assert.StartsWith("multipart/form-data", r.ContentType);
        Assert.Contains("name=motion_video", r.Body.Replace("\"", ""));
        Assert.Contains("walk.mp4", r.Body);
        Assert.Contains("video/mp4", r.Body);
        Assert.DoesNotContain("motion_video_url", r.Body);
        Assert.Contains("glb", r.Body);
        Assert.Contains("mot_1", string.Join(" ", run.Texts));
    }

    [Fact]
    public async Task Prompt_http_filter_sends_links_only()
    {
        var h = new FakeHandler(_ => FakeHandler.Json("{\"id\":\"m\"}"));
        await RunAsync(h, Cfg(Viggle), User("https://cdn.test/a.mp4"));
        var body = h.Requests[0].Body;
        Assert.Contains("motion_video_url", body);
        Assert.Contains("https://cdn.test/a.mp4", body);
        Assert.DoesNotContain("name=motion_video;", body.Replace("\"", ""));

        var h2 = new FakeHandler(_ => FakeHandler.Json("{\"id\":\"m\"}"));
        await RunAsync(h2, Cfg(Viggle), User("please convert this", Att("a.mp4", "video", "video/mp4", Mp4)));
        Assert.DoesNotContain("motion_video_url", h2.Requests[0].Body);
    }

    [Fact]
    public async Task No_text_and_no_file_still_asks_for_a_message()
    {
        var h = new FakeHandler(_ => FakeHandler.Json("{\"id\":\"m\"}"));
        var cfg = Cfg("""{ "request": { "path": "/x", "body": { "p": "{{prompt}}" } }, "response": { "type": "json", "text": "$.id" } }""");
        await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(h, cfg, User("")));
    }

    [Fact]
    public async Task File_placeholders_text_name_mime_and_dataurl()
    {
        var h = new FakeHandler(_ => FakeHandler.Json("{\"id\":\"m\"}"));
        var cfg = Cfg("""
        { "request": { "path": "/j", "body": { "t": "{{file1_text}}", "n": "{{file1_name}}", "m": "{{file1_mime}}", "d": "{{file2_dataurl}}", "none": "{{file3_name}}", "v": "{{video_name}}" } },
          "allowEmptyPrompt": true, "response": { "type": "json", "text": "$.id" } }
        """);
        var json = Att("data.json", "text", "text/plain", Encoding.UTF8.GetBytes("{\"a\":1}"));
        await RunAsync(h, cfg, User("", json, Att("clip.mp4", "video", "video/mp4", Mp4)));
        var b = System.Text.Json.Nodes.JsonNode.Parse(h.Requests[0].Body)!;
        Assert.Equal("{\"a\":1}", (string)b["t"]!);
        Assert.Equal("data.json", (string)b["n"]!);
        Assert.Equal("text/plain", (string)b["m"]!);
        Assert.StartsWith("data:video/mp4;base64,", (string)b["d"]!);
        Assert.Null(b["none"]);
        Assert.Equal("clip.mp4", (string)b["v"]!);
    }

    [Fact]
    public async Task Result_file_gets_its_extension_from_the_rule_or_the_address()
    {
        var h = new FakeHandler(r => r.Url.Contains("files.test")
            ? FakeHandler.Bytes(new byte[] { 1, 2, 3, 4 }, "application/octet-stream")
            : FakeHandler.Json("{\"a\":\"https://files.test/x/rig.fbx?sig=1\",\"b\":\"https://files.test/y/other\"}"));
        var cfg = Cfg("""
        { "inputs": [ { "id": "format", "label": "f", "type": "select", "options": ["fbx","glb"], "default": "glb" } ],
          "request": { "path": "/e", "method": "GET" }, "allowEmptyPrompt": true,
          "response": { "type": "json", "results": [ { "from": "$.a", "as": "url", "mime": "application/octet-stream" }, { "from": "$.b", "as": "url", "mime": "application/octet-stream", "ext": "{{input.format}}" } ] } }
        """);
        var run = await RunAsync(h, cfg, User("go"));
        Assert.Equal(2, run.Images.Count);
        Assert.Contains("ext=fbx", run.Images[0].Mime);
        Assert.Contains("ext=glb", run.Images[1].Mime);
    }

    [Fact]
    public void Viggle_is_a_provider_preset_not_a_template()
    {
        Assert.DoesNotContain(ConnectorTemplates.All, t => t.Name.StartsWith("Viggle"));
        var p = ProviderDefaults.Presets.Single(x => x.Name.StartsWith("Viggle"));
        Assert.Equal(ProviderType.Custom, p.Type);
        Assert.Equal("https://apis.viggle.ai/v1", p.BaseUrl);
        Assert.NotNull(p.Json);
        Assert.Null(ConnectorSpec.Validate(p.Json));
    }

    [Fact]
    public void Viggle_modes_switch_the_request_and_the_inputs()
    {
        var json = ProviderDefaults.Presets.Single(x => x.Name.StartsWith("Viggle")).Json!;
        var root = ConnectorSpec.TryParse(json, out _)!;
        var ids = ConnectorSpec.ModeIds(root);
        Assert.True(ids.Count >= 7);
        Assert.Equal(ids.Count, ids.Distinct().Count());

        var first = ConnectorSpec.Resolve(root, new Dictionary<string, string>());
        Assert.Equal("/images", first["request"]!["path"]!.ToString());
        Assert.Equal("mode", ConnectorSpec.Inputs(json)[0].Id);
        Assert.Equal(ids, ConnectorSpec.Inputs(json)[0].Options);

        var up = ids.Single(i => i.Contains("upscale"));
        var other = ConnectorSpec.Resolve(root, new Dictionary<string, string> { ["mode"] = up });
        Assert.Equal("/videos/super-resolution", other["request"]!["path"]!.ToString());
        Assert.Null(other["modes"]);
        Assert.NotEqual(ConnectorSpec.Inputs(json).Select(i => i.Id), ConnectorSpec.Inputs(json, new Dictionary<string, string> { ["mode"] = up }).Select(i => i.Id));
    }

    [Fact]
    public void Viggle_unknown_mode_falls_back_to_the_first()
    {
        var json = ProviderDefaults.Presets.Single(x => x.Name.StartsWith("Viggle")).Json!;
        var root = ConnectorSpec.TryParse(json, out _)!;
        var r = ConnectorSpec.Resolve(root, new Dictionary<string, string> { ["mode"] = "nope" });
        Assert.Equal("/images", r["request"]!["path"]!.ToString());
    }

    [Fact]
    public void Viggle_input_ids_are_unique_across_modes()
    {
        var json = ProviderDefaults.Presets.Single(x => x.Name.StartsWith("Viggle")).Json!;
        var root = ConnectorSpec.TryParse(json, out _)!;
        var all = ConnectorSpec.ModeIds(root)
            .SelectMany(m => ConnectorSpec.Inputs(json, new Dictionary<string, string> { ["mode"] = m }).Where(i => i.Id != "mode").Select(i => i.Id)).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void Validate_checks_every_mode()
    {
        const string bad = """
        { "modes": [
          { "id": "A", "request": { "path": "/a" }, "response": { "type": "binary" } },
          { "id": "B", "response": { "type": "binary" } } ] }
        """;
        var err = ConnectorSpec.Validate(bad);
        Assert.NotNull(err);
        Assert.StartsWith("B:", err);
        Assert.Null(ConnectorSpec.Validate(bad.Replace("{ \"id\": \"B\",", "{ \"id\": \"B\", \"request\": { \"path\": \"/b\" },")));
    }

    [Fact]
    public void Connector_without_modes_is_unchanged()
    {
        var root = ConnectorSpec.TryParse(Viggle, out _)!;
        Assert.Same(root, ConnectorSpec.Resolve(root, new Dictionary<string, string> { ["mode"] = "x" }));
        Assert.Empty(ConnectorSpec.ModeIds(root));
    }

    [Fact]
    public void Fooocus_is_a_provider_preset_with_a_mode_menu()
    {
        Assert.DoesNotContain(ConnectorTemplates.All, t => t.Name.StartsWith("Fooocus"));
        var p = ProviderDefaults.Presets.Single(x => x.Name.StartsWith("Fooocus"));
        Assert.Equal(ProviderType.Custom, p.Type);
        Assert.Equal("http://127.0.0.1:8888", p.BaseUrl);
        Assert.Null(ConnectorSpec.Validate(p.Json));

        var root = ConnectorSpec.TryParse(p.Json, out _)!;
        var ids = ConnectorSpec.ModeIds(root);
        Assert.Equal(6, ids.Count);

        var t2i = ConnectorSpec.Resolve(root, new Dictionary<string, string>());
        Assert.Equal("/v1/generation/text-to-image", t2i["request"]!["path"]!.ToString());
        var upscale = ConnectorSpec.Resolve(root, new Dictionary<string, string> { ["mode"] = ids.Single(x => x.StartsWith("Upscale")) });
        Assert.Equal("/v2/generation/image-upscale-vary", upscale["request"]!["path"]!.ToString());
        var describe = ConnectorSpec.Resolve(root, new Dictionary<string, string> { ["mode"] = ids.Single(x => x.StartsWith("Describe")) });
        Assert.Equal("/v1/tools/describe-image", describe["request"]!["path"]!.ToString());

        // the model list and the key header are shared by every mode; "seed" stays one shared input
        Assert.Equal("/v1/engines/all-models", describe["models"]!["path"]!.ToString());
        Assert.Equal("X-API-KEY", describe["auth"]!["name"]!.ToString());
        Assert.Contains(ConnectorSpec.Inputs(p.Json), i => i.Id == "seed");
    }

    [Fact]
    public void ElevenLabs_is_a_provider_preset_with_modes_and_models()
    {
        var p = ProviderDefaults.Presets.Single(x => x.Name.StartsWith("ElevenLabs"));
        Assert.Equal(ProviderType.Custom, p.Type);
        Assert.Equal("https://api.elevenlabs.io", p.BaseUrl);
        Assert.Null(ConnectorSpec.Validate(p.Json));
        var root = ConnectorSpec.TryParse(p.Json, out _)!;
        var ids = ConnectorSpec.ModeIds(root);
        Assert.Equal(5, ids.Count);

        string Path(string mode) => ConnectorSpec.Resolve(root, new Dictionary<string, string> { ["mode"] = mode })["request"]!["path"]!.ToString();
        Assert.Equal("/v1/music", Path("Music"));
        Assert.Equal("/v1/sound-generation", Path("Sound effects"));
        Assert.Equal("/v1/speech-to-text", Path("Speech to text"));
        Assert.Equal("/v1/audio-isolation", Path(ids.Single(i => i.StartsWith("Voice isolator"))));
        Assert.StartsWith("/v1/text-to-speech/", Path("Text to speech"));

        // each mode has its own model list; speech uses the account's model list from the server
        var tts = ConnectorSpec.Resolve(root, new Dictionary<string, string> { ["mode"] = "Text to speech" });
        Assert.Equal("/v1/models", tts["models"]!["path"]!.ToString());
        var music = ConnectorSpec.Resolve(root, new Dictionary<string, string> { ["mode"] = "Music" });
        Assert.Contains("music_v2", music["models"]!["static"]!.ToJsonString());
        Assert.Equal("xi-api-key", music["auth"]!["name"]!.ToString());
    }

    [Fact]
    public async Task Text_results_can_use_a_template()
    {
        const string json = """
        { "kind": "file", "auth": { "type": "bearer" },
          "request": { "method": "GET", "path": "/v1/voices" },
          "response": { "type": "json", "results": [ { "from": "$.voices[*]", "as": "text", "template": "{{item.name}} - {{item.voice_id}}" } ] } }
        """;
        var h = new FakeHandler(_ => FakeHandler.Json("{\"voices\":[{\"name\":\"Rachel\",\"voice_id\":\"v1\"},{\"name\":\"Adam\",\"voice_id\":\"v2\"}]}"));
        var run = await RunAsync(h, Cfg(json), User("go"));
        Assert.Equal(new[] { "Rachel - v1", "Adam - v2" }, run.Texts.ToArray());
    }

    [Fact]
    public void ElevenLabs_voice_is_a_server_filled_input_and_models_have_a_fallback()
    {
        var json = ProviderDefaults.Presets.Single(x => x.Name.StartsWith("ElevenLabs")).Json!;
        var tts = new Dictionary<string, string> { ["mode"] = "Text to speech" };
        var voice = ConnectorSpec.Inputs(json, tts).Single(i => i.Id == "tts_voice");
        Assert.True(voice.Dynamic);
        Assert.Contains(ConnectorSpec.Inputs(json, new Dictionary<string, string> { ["mode"] = "Music" }), i => !i.Dynamic);
        var root = ConnectorSpec.TryParse(json, out _)!;
        Assert.NotNull(ConnectorSpec.Resolve(root, tts)["models"]!["fallback"]);
    }

    [Fact]
    public void ChosenMode_defaults_to_the_first_and_is_null_without_modes()
    {
        var root = ConnectorSpec.TryParse(ProviderDefaults.Presets.Single(x => x.Name.StartsWith("ElevenLabs")).Json, out _)!;
        Assert.Equal("Music", ConnectorSpec.ChosenMode(root, null));
        Assert.Equal("Music", ConnectorSpec.ChosenMode(root, new Dictionary<string, string> { ["mode"] = "zzz" }));
        Assert.Equal("Sound effects", ConnectorSpec.ChosenMode(root, new Dictionary<string, string> { ["mode"] = "Sound effects" }));
        Assert.Null(ConnectorSpec.ChosenMode(ConnectorSpec.TryParse(Viggle, out _), null));
    }

    [Fact]
    public void SplitOption_reads_value_and_label()
    {
        Assert.Equal(("v1", "Rachel"), ConnectorSpec.SplitOption("v1\tRachel"));
        Assert.Equal(("v1", "v1"), ConnectorSpec.SplitOption("v1"));
    }
}
