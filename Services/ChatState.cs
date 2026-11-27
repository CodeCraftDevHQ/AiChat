using AiChat.Models;
using Microsoft.Maui.Storage;

namespace AiChat.Services;

/// <summary>
/// The single source of truth for the UI: providers, conversations, current selection and streaming.
/// Components subscribe to <see cref="Changed"/> and re-render.
/// </summary>
public partial class ChatState
{
    string DefaultTitle => L["گفتگوی جدید"];

    readonly StorageService _storage;
    readonly ProviderFactory _factory;
    readonly FileExportService _export;
    readonly HttpClient _http;
    readonly LogService _log;
    public Loc L { get; }

    CancellationTokenSource? _cts;
    bool _initialized;
    DateTime _lastNotify = DateTime.MinValue;

    public ChatState(StorageService storage, ProviderFactory factory, FileExportService export, HttpClient http, LogService log, Loc loc)
    {
        _storage = storage;
        _factory = factory;
        _export = export;
        _http = http;
        _log = log;
        ProviderHttp.RawLog = m => _log.Info(m);
        L = loc;
    }

    // ------------------------------------------------------------ viewer, saving, toast

    /// <summary>An image shown full-size in the viewer.</summary>
    public record ViewerImage(string Src, string Name, Attachment? Att);

    // ------------------------------------------------------------ sidebar search (all chats)

    public record SearchHit(Conversation Conv, int Count, bool TitleMatch, string? Before, string? Match, string? After);

    /// <summary>true = search inside the messages of every chat, false = chat names only.</summary>
    public bool SidebarSearchInContent { get; private set; } = Preferences.Default.Get("sidebar_search_content", true);

    public void SetSidebarSearchInContent(bool value)
    {
        SidebarSearchInContent = value;
        Preferences.Default.Set("sidebar_search_content", value);
        Notify();
    }

    public List<SearchHit> SearchConversations(string query, bool inContent)
    {
        var q = SearchText.NormalizeQuery(query);
        var hits = new List<SearchHit>();
        if (q.Length == 0) return hits;

        foreach (var c in Conversations)
        {
            var titleMatch = SearchText.Count(c.Title, q) > 0;
            var count = 0;
            (string, string, string)? snippet = null;

            if (inContent)
            {
                foreach (var m in c.Messages)
                {
                    var n = SearchText.Count(m.Content, q);
                    if (n == 0) continue;
                    count += n;
                    snippet ??= SearchText.Snippet(m.Content, q);
                }
            }

            if (!titleMatch && count == 0) continue;
            hits.Add(new SearchHit(c, count, titleMatch, snippet?.Item1, snippet?.Item2, snippet?.Item3));
        }
        return hits;
    }

    /// <summary>Text to put in the in-chat search bar when a chat is opened from a search result.</summary>
    public string? PendingSearch { get; set; }

    public void OpenConversationWithSearch(Conversation c, string query)
    {
        OpenConversation(c);
        PendingSearch = query;
        SearchOpen = true;
        Notify();
    }

    /// <summary>The "search in this chat" bar.</summary>
    public bool SearchOpen { get; private set; }
    public void OpenSearch() { SearchOpen = true; Notify(); }
    public void CloseSearch() { SearchOpen = false; Notify(); }

    public bool ShowLogs { get; private set; }
    public void OpenLogs() { ShowLogs = true; Notify(); }
    public void CloseLogs() { ShowLogs = false; Notify(); }

    public ViewerImage? Viewer { get; private set; }
    public string? Toast { get; private set; }

    /// <summary>The images of the open chat that can be flipped through in the viewer.</summary>
    List<Attachment> _viewerList = new();
    public int ViewerCount => _viewerList.Count;
    public int ViewerIndex { get; private set; } = -1;
    public bool ViewerLoading { get; private set; }

    public void OpenViewer(string src, string name, Attachment? att = null)
    {
        Viewer = new ViewerImage(src, name, att);
        _viewerList = Active?.Messages.SelectMany(m => m.Attachments).Where(a => a.Kind == "image").ToList() ?? new();
        ViewerIndex = att == null ? -1 : _viewerList.FindIndex(a => a.Id == att.Id);
        if (ViewerIndex < 0) _viewerList = new();
        Notify();
    }

    public void CloseViewer()
    {
        Viewer = null;
        _viewerList = new();
        ViewerIndex = -1;
        Notify();
    }

    /// <summary>Previous (-1) / next (+1) image of the chat.</summary>
    public async Task ViewerStepAsync(int delta)
    {
        if (Viewer == null || ViewerLoading || _viewerList.Count < 2) return;
        var i = ViewerIndex + delta;
        if (i < 0 || i >= _viewerList.Count) return;
        var a = _viewerList[i];
        ViewerLoading = true;
        try
        {
            if (a.DataUri == null)
            {
                var bytes = await _storage.ReadAttachmentAsync(a);
                if (bytes == null) { SetNotice(L["فایل دیگر در دسترس نیست."]); return; }
                a.DataUri = $"data:{a.MimeType};base64,{Convert.ToBase64String(bytes)}";
            }
            ViewerIndex = i;
            Viewer = new ViewerImage(a.DataUri, a.Name, a);
        }
        finally { ViewerLoading = false; Notify(); }
    }

    /// <summary>Tells the user about something that happened in the viewer (e.g. "copied").</summary>
    public void ViewerToast(string text) => ShowToast(text);

    async void ShowToast(string text)
    {
        Toast = text;
        Notify();
        await Task.Delay(2500);
        if (Toast == text) { Toast = null; Notify(); }
    }

    async Task SaveBytesAsync(string name, byte[] data)
    {
        try
        {
            var where = await _export.SaveAsync(name, data);
            if (where != null) ShowToast(L["ذخیره شد ✓"]);
        }
        catch (Exception ex)
        {
            _log.Error($"Saving file '{name}' failed", ex);
            SetNotice(L["ذخیره ناموفق بود: "] + ex.Message);
        }
    }

    public Task SaveTextAsync(string name, string text) =>
        SaveBytesAsync(name, System.Text.Encoding.UTF8.GetBytes(text));

    public async Task SaveAttachmentAsync(Attachment a)
    {
        var bytes = await _storage.ReadAttachmentAsync(a);
        if (bytes == null) { SetNotice(L["فایل دیگر در دسترس نیست."]); return; }
        await SaveBytesAsync(a.Name, bytes);
    }

    /// <summary>Saves the image that is open in the viewer (stored file, data: URI or http URL).</summary>
    public async Task SaveViewerAsync()
    {
        var v = Viewer;
        if (v == null) return;

        if (v.Att != null) { await SaveAttachmentAsync(v.Att); return; }

        try
        {
            byte[] bytes;
            string mime = "image/png";

            if (v.Src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = v.Src.IndexOf(',');
                var semi = v.Src.IndexOf(';');
                if (comma < 0) throw new InvalidOperationException("Invalid image data.");
                if (semi > 5 && semi < comma) mime = v.Src[5..semi];
                bytes = Convert.FromBase64String(v.Src[(comma + 1)..]);
            }
            else
            {
                using var resp = await _http.GetAsync(v.Src);
                resp.EnsureSuccessStatusCode();
                mime = resp.Content.Headers.ContentType?.MediaType ?? "image/png";
                bytes = await resp.Content.ReadAsByteArrayAsync();
            }

            var name = string.IsNullOrWhiteSpace(v.Name) || v.Name == "image" ? "image" : v.Name;
            if (string.IsNullOrEmpty(Path.GetExtension(name))) name += FileExportService.ExtensionFromMime(mime);
            await SaveBytesAsync(name, bytes);
        }
        catch (Exception ex)
        {
            _log.Error("Downloading image failed", ex);
            SetNotice(L["دانلود تصویر ناموفق بود: "] + ex.Message);
        }
    }

    public event Action? Changed;
    void Notify() => Changed?.Invoke();

    // ------------------------------------------------------------ state

    public List<ProviderConfig> Providers { get; private set; } = new();
    public List<Conversation> Conversations { get; private set; } = new();
    public Conversation? Active { get; private set; }

    public string? CurrentProviderId { get; private set; }
    public string CurrentModel { get; private set; } = "";
    public ProviderConfig? CurrentProvider => Providers.FirstOrDefault(p => p.Id == CurrentProviderId);

    // ------------------------------------------------------------ attachments

    public const int MaxAttachments = 6;

    // File size limits (MB), configurable in Settings -> Chat.
    public int LimitImageMb { get; private set; } = 25;
    public int LimitTextMb { get; private set; } = 2;
    public int LimitPdfMb { get; private set; } = 50;
    /// <summary>Video, audio and other binary files (for connectors of video / 3D / audio APIs).</summary>
    public int LimitFileMb { get; private set; } = 100;
    public bool ShrinkImages { get; private set; } = true;

    public void SetLimits(int? imageMb = null, int? textMb = null, int? pdfMb = null, bool? shrink = null, int? fileMb = null)
    {
        if (imageMb is int i) { LimitImageMb = Math.Clamp(i, 1, 500); Preferences.Default.Set("limit_image_mb", LimitImageMb); }
        if (textMb is int t) { LimitTextMb = Math.Clamp(t, 1, 100); Preferences.Default.Set("limit_text_mb", LimitTextMb); }
        if (pdfMb is int p) { LimitPdfMb = Math.Clamp(p, 1, 500); Preferences.Default.Set("limit_pdf_mb", LimitPdfMb); }
        if (fileMb is int fm) { LimitFileMb = Math.Clamp(fm, 1, 1000); Preferences.Default.Set("limit_file_mb", LimitFileMb); }
        if (shrink is bool s) { ShrinkImages = s; Preferences.Default.Set("shrink_images", s); }
        Notify();
    }

    static readonly HashSet<string> VideoExts = new() { ".mp4", ".m4v", ".mov", ".webm", ".mkv", ".avi" };
    static readonly HashSet<string> AudioExts = new() { ".mp3", ".wav", ".m4a", ".ogg", ".flac", ".aac" };
    static readonly HashSet<string> BinaryExts = new() { ".fbx", ".glb", ".stl", ".vrm", ".usdz", ".zip", ".7z", ".rar", ".docx", ".xlsx", ".pptx", ".bin" };

    static readonly Dictionary<string, string> ImageMimes = new()
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp"
    };

    /// <summary>Files chosen for the next message.</summary>
    public List<Attachment> Pending { get; } = new();

    /// <summary>Adds a file to the next message. Returns an error text, or null on success.</summary>
    public async Task<string?> AddAttachmentAsync(string name, Stream stream)
    {
        if (Pending.Count >= MaxAttachments) return L.F("حداکثر {0} فایل در هر پیام مجاز است.", MaxAttachments);

        var (att, error) = await CreateAttachmentAsync(name, stream);
        if (att == null) return error;

        Pending.Add(att);
        if (att.Kind == "pdf") await AskPdfModeAsync(att);
        Notify();
        return null;
    }

    // ---- gallery & seed

    public bool GalleryOpen { get; private set; }
    public void OpenGallery() { GalleryOpen = true; if (IsNarrow) SidebarOpen = false; Notify(); }
    public void CloseGallery() { GalleryOpen = false; Notify(); }

    /// <summary>Puts the seed of a generated image into the current connector's "seed" field.</summary>
    public async Task UseSeedAsync(Attachment a)
    {
        var p = CurrentProvider;
        if (p == null || a.Seed == null) return;
        if (!ConnectorSpec.Inputs(p.ConnectorJson, ApiValues(p)).Any(i => i.Id == "seed"))
        {
            SetNotice(L["API فعلی ورودی «seed» ندارد؛ یک اتصال‌دهندهٔ تصویر (مثلاً Fooocus) انتخاب کنید."]);
            return;
        }
        OverrideStore(p, true)["seed"] = a.Seed;
        if (Active != null) await _storage.SaveConversationsAsync(Conversations);
        ShowToast(L.F("Seed {0} تنظیم شد ✓", a.Seed));
        Notify();
    }

    /// <summary>Copies an image from a reply into the next message (e.g. to upscale or vary a generated image).</summary>
    public async Task UseAsInputAsync(Attachment a)
    {
        if (Pending.Count >= MaxAttachments) { SetNotice(L.F("حداکثر {0} فایل در هر پیام مجاز است.", MaxAttachments)); return; }
        var bytes = await _storage.ReadAttachmentAsync(a);
        if (bytes == null) { SetNotice(L["فایل دیگر در دسترس نیست."]); return; }
        var copy = await _storage.SaveAttachmentAsync(a.Name, a.MimeType, a.Kind, bytes);
        Pending.Add(copy);
        ShowToast(L["به پیام بعدی اضافه شد ✓"]);
        Notify();
    }

    /// <summary>Validates a file and stores it. Used for message attachments and project files.</summary>
    public async Task<(Attachment? Att, string? Error)> CreateAttachmentAsync(string name, Stream stream)
    {
        name = Path.GetFileName(name);
        if (string.IsNullOrWhiteSpace(name)) name = "file";

        var ext = Path.GetExtension(name).ToLowerInvariant();
        var isImage = ImageMimes.TryGetValue(ext, out var mime);
        var isPdf = ext == ".pdf";
        var isVideo = VideoExts.Contains(ext);
        var isAudio = AudioExts.Contains(ext);
        var isMedia = isVideo || isAudio || BinaryExts.Contains(ext);
        var limitMb = isImage ? LimitImageMb : isPdf ? LimitPdfMb : isMedia ? LimitFileMb : LimitTextMb;
        var limit = (long)limitMb * 1024 * 1024;

        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = await stream.ReadAsync(buffer)) > 0)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > limit)
                return (null, L.F("«{0}» بزرگ‌تر از حد مجاز است (حداکثر {1}).", name, L.F("{0} مگابایت", limitMb)));
        }
        var data = ms.ToArray();
        if (data.Length == 0) return (null, L.F("«{0}» خالی است.", name));

        // big photos: shrink to 2048 px JPEG so that services with a 5 MB image limit accept them
        if (isImage && ShrinkImages && ext != ".gif" && data.Length > 3 * 1024 * 1024)
        {
            var small = PhotoHelper.Downscale(data);
            if (small.Length < data.Length)
            {
                data = small;
                mime = "image/jpeg";
                name = Path.ChangeExtension(name, ".jpg");
            }
        }

        if (isPdf)
        {
            if (!PdfHelper.LooksLikePdf(data)) return (null, L.F("«{0}» یک فایل PDF معتبر نیست.", name));
            if (PdfHelper.ExtractText(data).Length == 0)
                return (null, L.F("«{0}» متنی ندارد (احتمالاً اسکن‌شده است).", name));
            var pdf = await _storage.SaveAttachmentAsync(name, "application/pdf", "pdf", data);
            return (pdf, null);
        }

        if (!isImage)
        {
            // video, audio and other binary files (anything with NUL bytes) are kept as files: chat models do not read them,
            // but connectors of video / audio / 3D APIs can send them ({{file1_base64}}, {{video1_base64}} ...)
            var binary = isMedia;
            var head = Math.Min(data.Length, 8192);
            for (var i = 0; i < head && !binary; i++)
                if (data[i] == 0) binary = true;
            if (binary)
            {
                var fileMime = ConnectorRun.Normalize("", data, name);
                var fileKind = fileMime.StartsWith("video/") ? "video" : fileMime.StartsWith("audio/") ? "audio" : "file";
                var file = await _storage.SaveAttachmentAsync(name, fileMime, fileKind, data);
                return (file, null);
            }
            mime = "text/plain";
        }

        var att = await _storage.SaveAttachmentAsync(name, mime!, isImage ? "image" : "text", data);
        return (att, null);
    }

    public void DeleteAttachmentFiles(IEnumerable<Attachment> files) => _storage.DeleteAttachments(files.ToList());

    /// <summary>PDF waiting for the user's choice: extracted text or the original file.</summary>
    public Attachment? PdfPrompt { get; private set; }
    public bool PdfPromptTruncated { get; private set; }

    async Task AskPdfModeAsync(Attachment pdf)
    {
        var bytes = await _storage.ReadAttachmentAsync(pdf);
        PdfPromptTruncated = bytes != null && PdfHelper.ExtractText(bytes, pdf.Id).EndsWith("[... text truncated ...]");
        PdfPrompt = pdf;
    }

    public void ChoosePdfMode(string mode)
    {
        if (PdfPrompt != null) PdfPrompt.PdfMode = mode == "file" ? "file" : "text";
        PdfPrompt = null;
        Notify();
    }

    public void RemovePending(Attachment a)
    {
        if (Pending.Remove(a)) _storage.DeleteAttachments(new[] { a });
        Notify();
    }

    public Task<byte[]?> ReadAttachmentAsync(Attachment a) => _storage.ReadAttachmentAsync(a);

    // ------------------------------------------------------------ projects

    public const int MaxProjectFiles = 10;

    public List<Project> Projects { get; private set; } = new();

    /// <summary>Project of the chat that is about to be created (a new chat started inside a project).</summary>
    public string? DraftProjectId { get; private set; }

    public Project? ProjectOf(Conversation? c) =>
        c?.ProjectId == null ? null : Projects.FirstOrDefault(p => p.Id == c.ProjectId);

    public Project? CurrentProject =>
        Active != null ? ProjectOf(Active) : Projects.FirstOrDefault(p => p.Id == DraftProjectId);

    public bool ProjectDialogOpen { get; private set; }
    public Project? ProjectDialogTarget { get; private set; } // null = new project

    public void OpenProjectDialog(Project? p)
    {
        ProjectDialogTarget = p;
        ProjectDialogOpen = true;
        if (IsNarrow) SidebarOpen = false;
        Notify();
    }

    public void CloseProjectDialog()
    {
        ProjectDialogOpen = false;
        ProjectDialogTarget = null;
        Notify();
    }

    public async Task SaveProjectAsync(Project edited)
    {
        var copy = edited.Clone();
        var idx = Projects.FindIndex(p => p.Id == copy.Id);
        if (idx >= 0)
        {
            // files that were removed in the dialog are deleted from disk
            var kept = copy.Files.Select(f => f.Id).ToHashSet();
            _storage.DeleteAttachments(Projects[idx].Files.Where(f => !kept.Contains(f.Id)));
            Projects[idx] = copy;
        }
        else
        {
            Projects.Add(copy);
        }

        Notify();
        await _storage.SaveProjectsAsync(Projects);
    }

    /// <summary>Deletes the project and its files. Its conversations are kept and moved out of the project.</summary>
    public async Task DeleteProjectAsync(Project p)
    {
        foreach (var c in Conversations.Where(c => c.ProjectId == p.Id)) c.ProjectId = null;
        if (DraftProjectId == p.Id) DraftProjectId = null;

        _storage.DeleteAttachments(p.Files);
        DeleteKnowledgeIndex(p.Id);
        Projects.RemoveAll(x => x.Id == p.Id);

        Notify();
        await _storage.SaveProjectsAsync(Projects);
        await _storage.SaveConversationsAsync(Conversations);
    }

    public async Task MoveConversationAsync(Conversation c, string? projectId)
    {
        c.ProjectId = projectId;
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
    }

    /// <summary>Moves many conversations at once (null = out of any project).</summary>
    public async Task MoveConversationsAsync(IEnumerable<Conversation> list, string? projectId)
    {
        foreach (var c in list.ToList()) c.ProjectId = projectId;
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
    }

    /// <summary>Deletes many conversations (and their attachments) with one save.</summary>
    public async Task DeleteConversationsAsync(IEnumerable<Conversation> list)
    {
        var items = list.ToList();
        if (Active != null && items.Contains(Active)) { Stop(); Active = null; }
        foreach (var c in items)
        {
            Conversations.Remove(c);
            RecordDeleted("chat", c.Id);
            _storage.DeleteAttachments(AllAttachments(c.Messages).ToList());
        }
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
        ScheduleSync();
    }

    public void NewChatInProject(string projectId)
    {
        NewChat();
        DraftProjectId = projectId;
        Notify();
    }

    public bool IsStreaming { get; private set; }
    public bool ShowSettings { get; private set; }
    public bool? SidebarOpen { get; private set; }
    public bool IsNarrow { get; private set; }
    public string? Notice { get; private set; }

    /// <summary>"system", "light" or "dark".</summary>
    // appearance
    public int UiFontSize { get; private set; } = 16;
    public int UiWidth { get; private set; } = 768;   // 0 = full width
    public int UiLineHeight { get; private set; } = 160; // percent
    public string UiFont { get; private set; } = "default";

    public string UiSignature => $"{UiFontSize}|{UiWidth}|{UiLineHeight}|{UiFont}";

    public void SetUi(int? fontSize = null, int? width = null, int? lineHeight = null, string? font = null)
    {
        if (fontSize != null) UiFontSize = Math.Clamp(fontSize.Value, 12, 26);
        if (width != null) UiWidth = width.Value <= 0 ? 0 : Math.Clamp(width.Value, 480, 1400);
        if (lineHeight != null) UiLineHeight = Math.Clamp(lineHeight.Value, 120, 220);
        if (font != null) UiFont = font;
        Preferences.Default.Set("ui_fs", UiFontSize);
        Preferences.Default.Set("ui_w", UiWidth);
        Preferences.Default.Set("ui_lh", UiLineHeight);
        Preferences.Default.Set("ui_font", UiFont);
        Notify();
    }

    public void ResetUi() { ResetStyle(); SetUi(16, 768, 160, "default"); }

    public string Theme { get; private set; } = "system";

    public void SetTheme(string theme)
    {
        Theme = UiStyleHelper.NormalizeTheme(theme);
        Preferences.Default.Set("theme", Theme);
        Notify();
    }

    public string Language => L.Language;

    /// <summary>Switches the UI language; the layout direction follows it (it can still be changed in settings).</summary>
    public void SetLanguage(string lang)
    {
        L.SetLanguage(lang);
        Preferences.Default.Set("lang", L.Language);
        SetRtl(L.Language == "fa");
    }

    public bool IsRtl { get; private set; } = true;

    /// <summary>True while the user scrolls inside a thinking / tools box (renders are postponed).</summary>
    public bool HoldRender { get; private set; }

    /// <summary>False until the saved settings, APIs and chats are loaded (the UI stays invisible meanwhile).</summary>
    public bool Ready { get; private set; }

    public void MarkReady() { if (!Ready) { Ready = true; Notify(); } }

    public void SetHoldRender(bool on)
    {
        if (HoldRender == on) return;
        HoldRender = on;
        if (!on) Notify();
    }
    public string SystemPrompt { get; private set; } = "";

    // ------------------------------------------------------------ init

    public async Task InitAsync()
    {
        if (_initialized) return;
        _initialized = true;

        Providers = await _storage.LoadProvidersAsync();
        Projects = await _storage.LoadProjectsAsync();
        Memory = await _storage.LoadMemoryAsync();
        Conversations = (await _storage.LoadConversationsAsync() ?? new())
            .OrderByDescending(c => c.Updated).ToList();

        await LoadSyncAsync();
        L.SetLanguage(Preferences.Default.Get("lang", "fa"));
        Theme = Preferences.Default.Get("theme", "system");
        UiFontSize = Preferences.Default.Get("ui_fs", 16);
        UiWidth = Preferences.Default.Get("ui_w", 768);
        UiLineHeight = Preferences.Default.Get("ui_lh", 160);
        UiFont = Preferences.Default.Get("ui_font", "default");
        LoadTestSettings();
        ModelTests = new(await _storage.LoadModelTestsAsync() ?? new());
        IsRtl = Preferences.Default.Get("rtl", true);
        SystemPrompt = Preferences.Default.Get("system_prompt", "");
        LimitImageMb = Preferences.Default.Get("limit_image_mb", 25);
        LimitTextMb = Preferences.Default.Get("limit_text_mb", 2);
        LimitPdfMb = Preferences.Default.Get("limit_pdf_mb", 50);
        LimitFileMb = Preferences.Default.Get("limit_file_mb", 100);
        ShrinkImages = Preferences.Default.Get("shrink_images", true);
        UserPresets = await _storage.LoadUserPresetsAsync();
        LockAfterMin = Preferences.Default.Get("lock_after_min", 0);
        WebSearchOn = Preferences.Default.Get("web_search", false);
        try { GenDefaults = System.Text.Json.JsonSerializer.Deserialize<GenSettings>(Preferences.Default.Get("gen_defaults", "")) ?? new(); }
        catch { GenDefaults = new(); }
        try { CostOpts = System.Text.Json.JsonSerializer.Deserialize<CostOptions>(Preferences.Default.Get("cost_opts", "")) ?? new(); }
        catch { CostOpts = new(); }
        ConnectorCatalogUrl = Preferences.Default.Get("connector_catalog", ConnectorRepo.DefaultCatalog);
        ThinkMode = Preferences.Default.Get("think_mode", "auto");
        ThinkMaxHeight = Preferences.Default.Get("think_h", 320);
        MarkdownRenderer.SetThinkOptions(ThinkMode, ThinkMaxHeight);
        try { SearchOpts = System.Text.Json.JsonSerializer.Deserialize<SearchOptions>(Preferences.Default.Get("search_opts", "")) ?? new(); }
        catch { SearchOpts = new(); }
        LoadMemoryOpts();
        LoadSummaryOpts();
        LoadEconomy();
        LoadVoiceOpts();
        LoadStyleAndKeys();
        LoadModelFav();
        LoadTemplates();
        LoadAgentProfiles();
        LoadCustomTools();
        try { ToolOpts = System.Text.Json.JsonSerializer.Deserialize<ToolOptions>(Preferences.Default.Get("tool_opts", "")) ?? new(); }
        catch { ToolOpts = new(); }
        if (!Preferences.Default.ContainsKey("tools_default_v89"))
        {
            // one time: tools and code execution are on by default (the user can still switch them off)
            ToolOpts.Enabled = true;
            ToolOpts.CodeRun = true;
            Preferences.Default.Set("tool_opts", System.Text.Json.JsonSerializer.Serialize(ToolOpts));
            Preferences.Default.Set("tools_default_v89", true);
        }
        McpServers = await _storage.LoadMcpServersAsync();
        PreconnectMcp();
        SearchEngine = Preferences.Default.Get("search_engine", WebSearchService.Ddg);
        SearchBaseUrl = Preferences.Default.Get("search_url", "");
        SearchKey = await _storage.LoadSearchKeyAsync();
        VoiceOpts.TtsKey = await _storage.LoadVoiceKeyAsync("tts");
        VoiceOpts.SttKey = await _storage.LoadVoiceKeyAsync("stt");
        await InitLocalServerAsync();
        Locked = HasPin;
        // first run: show the language page (people who already used the app are not asked)
        if (!Preferences.Default.ContainsKey("lang_chosen") &&
            (Preferences.Default.ContainsKey("lang") || Preferences.Default.ContainsKey("provider")))
            Preferences.Default.Set("lang_chosen", true);
        NeedsLanguagePick = !Preferences.Default.Get("lang_chosen", false);
        if (NeedsLanguagePick && !Preferences.Default.ContainsKey("lang"))
        {
            var deviceFa = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fa";
            L.SetLanguage(deviceFa ? "fa" : "en");
            IsRtl = deviceFa;
        }
        try { Personas = System.Text.Json.JsonSerializer.Deserialize<List<Persona>>(Preferences.Default.Get("personas_json", "")) ?? new(); }
        catch { Personas = new(); }
        ShortcutsJson = Preferences.Default.Get("shortcuts_json", "");
        Shortcuts = ShortcutHelper.Parse(ShortcutsJson, out _);

        var pid = Preferences.Default.Get("provider", "");
        var provider = Providers.FirstOrDefault(p => p.Id == pid) ?? Providers.FirstOrDefault();
        CurrentProviderId = provider?.Id;

        LoadModelMap();
        var model = Preferences.Default.Get("model", "");
        if (provider != null && !_modelByProvider.ContainsKey(provider.Id) && !string.IsNullOrWhiteSpace(model))
            _modelByProvider[provider.Id] = model; // older versions only remembered one global model
        CurrentModel = PickModel(provider);

        Ready = true;
        Notify();
    }

    // ------------------------------------------------------------ connectors from a URL / catalog

    public string ConnectorCatalogUrl { get; private set; } = ConnectorRepo.DefaultCatalog;

    public void SetConnectorCatalogUrl(string url)
    {
        ConnectorCatalogUrl = string.IsNullOrWhiteSpace(url) ? ConnectorRepo.DefaultCatalog : url.Trim();
        Preferences.Default.Set("connector_catalog", ConnectorCatalogUrl);
    }

    public Task<string> FetchConnectorTextAsync(string url) => ConnectorRepo.FetchAsync(_http, url, CancellationToken.None);

    // ------------------------------------------------------------ answer settings (temperature, top_p, max tokens, system prompts)

    /// <summary>Global defaults (lowest layer: chat settings > API settings > these).</summary>
    public GenSettings GenDefaults { get; private set; } = new();

    public void SaveGenDefaults()
    {
        Preferences.Default.Set("gen_defaults", System.Text.Json.JsonSerializer.Serialize(GenDefaults));
        Notify();
    }

    public void ResetGenDefaults()
    {
        GenDefaults = new();
        SaveGenDefaults();
    }

    /// <summary>The provider copy used for one request, with the effective numbers filled in.</summary>
    ProviderConfig WithGen(ProviderConfig provider, Conversation? conv)
    {
        var eff = GenSettings.Resolve(GenDefaults, provider.Gen, PersonaOf(conv)?.Gen, conv?.Gen);
        var copy = provider.Clone();
        copy.Temperature = eff.Temperature;
        copy.TopP = eff.TopP;
        copy.MaxTokens = eff.MaxTokens;
        return copy;
    }

    /// <summary>All system instructions in order: global, API, project, this chat.</summary>
    string BuildSystem(ProviderConfig provider, Project? project, Conversation? conv, string? model = null) =>
        string.Join("\n\n", new[] { SystemPrompt, provider.Gen.SystemPrompt, ModelFavs.PromptFor(provider.Id, model), PersonaOf(conv)?.Gen.SystemPrompt, project?.Instructions, conv?.Gen?.SystemPrompt, MemoryPrompt(conv) }
            .Where(x => !string.IsNullOrWhiteSpace(x)));

    // ---- summary of long chats
    public SummaryOptions SummaryOpts { get; private set; } = new();

    void LoadSummaryOpts()
    {
        try { SummaryOpts = System.Text.Json.JsonSerializer.Deserialize<SummaryOptions>(Preferences.Default.Get("summary_opts", "")) ?? new(); }
        catch { SummaryOpts = new(); }
    }

    public void SaveSummaryOpts() { Preferences.Default.Set("summary_opts", System.Text.Json.JsonSerializer.Serialize(SummaryOpts)); Notify(); }

    public void ResetSummaryOpts() { SummaryOpts = new(); SaveSummaryOpts(); }

    /// <summary>The summary no longer fits when a message before its end is changed.</summary>
    void InvalidateSummary(Conversation conv, int changedIndex)
    {
        if (conv.SummaryUpTo > changedIndex || conv.SummaryUpTo > conv.Messages.Count)
        {
            conv.Summary = null;
            conv.SummaryUpTo = 0;
        }
    }

    public async Task SetSummaryTextAsync(Conversation conv, string text)
    {
        conv.Summary = text.Trim();
        if (conv.Summary.Length == 0) conv.SummaryUpTo = 0;
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
    }

    public Task ClearSummaryAsync(Conversation conv) => SetSummaryTextAsync(conv, "");

    /// <summary>
    /// Summarizes the messages that are not summarized yet, except the newest ones. <paramref name="messages"/> are the
    /// messages that would be sent. Returns true when the summary changed.
    /// </summary>
    async Task<bool> SummarizeAsync(Conversation conv, IReadOnlyList<ChatMessage> messages, bool force, ProviderConfig fallbackProvider, string fallbackModel, CancellationToken ct)
    {
        var o = SummaryOpts;
        var upTo = Math.Min(conv.SummaryUpTo, messages.Count);
        var cut = SummaryHelper.NextCut(messages.Select(m => m.Role).ToList(), upTo, o.KeepLast);
        if (cut <= upTo) return false;

        string TextOf(ChatMessage m) => SummaryHelper.MessageText(m.Role, ToolMarks.Strip(MarkdownRenderer.StripThink(m.Content)) + (ToolOpts.KeepInHistory && m.Tools is { Count: > 0 } ? "\n" + ToolHistory.Compact(m.Tools) : ""), m.Attachments.Select(a => a.Name));
        if (!force &&
            !SummaryHelper.IsTooLong(conv.Summary, messages.Skip(upTo).Select(m => m.Content), o.TriggerTokens))
            return false;

        var provider = Providers.FirstOrDefault(p => p.Id == o.ProviderId && !p.IsGenerator) ?? fallbackProvider;
        var model = provider.Id == o.ProviderId && o.Model.Length > 0 ? o.Model
                  : provider.Id == fallbackProvider.Id ? fallbackModel : PickModel(provider);
        var chunk = string.Join("\n\n", messages.Skip(upTo).Take(cut - upTo).Select(TextOf));
        var prompt = SummaryHelper.BuildPrompt(conv.Summary, chunk, o.MaxWords, o.Prompt);

        _log.Info($"Summary: {cut - upTo} messages ({provider.Name} / {model})");
        var reply = await CompleteOnceAsync(provider, model, "You write faithful, compact conversation summaries.", prompt, ct);
        if (reply.Trim().Length == 0) throw new InvalidOperationException(L["مدل خلاصه‌ای برنگرداند."]);

        conv.Summary = reply.Trim();
        conv.SummaryUpTo = cut;
        await _storage.SaveConversationsAsync(Conversations);
        Notify();
        return true;
    }

    /// <summary>"Summarize now" from the chat menu.</summary>
    public async Task SummarizeNowAsync(Conversation conv)
    {
        if (IsStreaming) return;
        var provider = Providers.FirstOrDefault(p => p.Id == conv.ProviderId && !p.IsGenerator) ?? CurrentProvider;
        if (provider == null || provider.IsGenerator) { SetNotice(L["ابتدا یک API اضافه کنید."]); return; }
        var model = conv.Model.Length > 0 && provider.Id == conv.ProviderId ? conv.Model : PickModel(provider);
        ShowToast(L["در حال خلاصه‌سازی…"]);
        try
        {
            if (await SummarizeAsync(conv, conv.Messages, true, provider, model, CancellationToken.None))
                ShowToast(L.F("{0} پیام خلاصه شد.", conv.SummaryUpTo));
            else ShowToast(L["گفتگو برای خلاصه‌سازی کوتاه است."]);
        }
        catch (Exception ex) { SetNotice(L["خطا: "] + ex.Message); }
    }

    // ---- long-term memory
    public List<MemoryItem> Memory { get; private set; } = new();
    public MemoryOptions MemoryOpts { get; private set; } = new();

    void LoadMemoryOpts()
    {
        try { MemoryOpts = System.Text.Json.JsonSerializer.Deserialize<MemoryOptions>(Preferences.Default.Get("memory_opts", "")) ?? new(); }
        catch { MemoryOpts = new(); }
    }

    public void SaveMemoryOpts() { Preferences.Default.Set("memory_opts", System.Text.Json.JsonSerializer.Serialize(MemoryOpts)); Notify(); }

    /// <summary>Does the memory apply here? Chat setting, then persona, then the global switch.</summary>
    public bool MemoryApplies(Conversation? conv) => conv?.Memory ?? (conv == null ? _draftTemplate?.Memory : null) ?? PersonaOf(conv)?.Memory ?? MemoryOpts.Enabled;

    string MemoryPrompt(Conversation? conv) =>
        MemoryApplies(conv) ? MemoryHelper.BuildPrompt(Memory, MemoryOpts) : "";

    public async Task SetConvMemoryAsync(Conversation conv, bool? on)
    {
        conv.Memory = on;
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
    }

    Task SaveMemoryAsync() => _storage.SaveMemoryAsync(Memory);

    public async Task AddMemoryAsync(string text, string source = "user")
    {
        var t = MemoryHelper.Normalize(text);
        if (t.Length == 0 || MemoryHelper.IsDuplicate(Memory, t)) return;
        Memory.Add(new MemoryItem { Text = t, Source = source });
        Notify();
        await SaveMemoryAsync();
    }

    public async Task UpdateMemoryAsync(MemoryItem item, string text)
    {
        var t = MemoryHelper.Normalize(text);
        if (t.Length == 0) return;
        item.Text = t;
        Notify();
        await SaveMemoryAsync();
    }

    public async Task SetMemoryEnabledAsync(MemoryItem item, bool on)
    {
        item.Enabled = on;
        Notify();
        await SaveMemoryAsync();
    }

    public async Task DeleteMemoryAsync(MemoryItem item)
    {
        Memory.Remove(item);
        RecordDeleted("mem", item.Id);
        Notify();
        await SaveMemoryAsync();
    }

    public async Task ClearMemoryAsync()
    {
        foreach (var m in Memory) RecordDeleted("mem", m.Id);
        Memory.Clear();
        Notify();
        await SaveMemoryAsync();
    }

    public async Task<string?> ImportMemoryJsonAsync(string json)
    {
        try
        {
            var items = MemoryHelper.FromJson(json, Memory);
            Memory.AddRange(items);
            Notify();
            await SaveMemoryAsync();
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    public string ExportMemoryJson() => MemoryHelper.ToJson(Memory);

    MemoryHooks? MemoryTools(Conversation conv)
    {
        if (!MemoryOpts.ModelCanSave || !MemoryApplies(conv)) return null;
        return new MemoryHooks
        {
            Ask = MemoryOpts.AskBeforeSave,
            Remember = text =>
            {
                var t = MemoryHelper.Normalize(text);
                if (t.Length == 0) return "Nothing to save.";
                if (MemoryHelper.IsDuplicate(Memory, t)) return "Already saved. Now continue with the user's request.";
                Memory.Add(new MemoryItem { Text = t, Source = "model" });
                Notify();
                _ = SaveMemoryAsync();
                return "Saved. Now continue with the user's request and answer it.";
            },
            Forget = text =>
            {
                var gone = MemoryHelper.Forget(Memory, text);
                if (gone.Count == 0) return "No single matching memory was found (be more specific). Now continue with the user's request.";
                Notify();
                _ = SaveMemoryAsync();
                return "Deleted: " + string.Join("; ", gone.Select(x => x.Text)) + ". Now continue with the user's request.";
            }
        };
    }

    // suggestions from a chat (the user reviews them before anything is saved)
    public class MemorySuggestState
    {
        public Conversation? Conv;
        public bool Busy;
        public string? Error;
        public List<(string Text, bool On)> Items = new();
    }

    public MemorySuggestState? MemorySuggest { get; private set; }

    // ------------------------------------------------------------ tools made by the user
    public List<CustomTool> CustomTools { get; private set; } = new();

    void LoadCustomTools()
    {
        try { CustomTools = System.Text.Json.JsonSerializer.Deserialize<List<CustomTool>>(Preferences.Default.Get("custom_tools", "[]")) ?? new(); }
        catch { CustomTools = new(); }
    }

    public void SaveCustomTools()
    {
        Preferences.Default.Set("custom_tools", System.Text.Json.JsonSerializer.Serialize(CustomTools));
        Notify();
    }

    public void UpsertCustomTool(CustomTool t)
    {
        var i = CustomTools.FindIndex(x => x.Id == t.Id);
        if (i >= 0) CustomTools[i] = t; else CustomTools.Add(t);
        SaveCustomTools();
    }

    public void DeleteCustomTool(string id) { CustomTools.RemoveAll(x => x.Id == id); SaveCustomTools(); }

    /// <summary>Runs a tool once with the given arguments (JSON) for the "Test" button; no permission question.</summary>
    public async Task<string> TestCustomToolAsync(CustomTool t, string argsJson)
    {
        System.Text.Json.Nodes.JsonObject args;
        try { args = System.Text.Json.Nodes.JsonNode.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson) as System.Text.Json.Nodes.JsonObject ?? new(); }
        catch (Exception ex) { return L["آرگومان‌ها JSON معتبر نیستند: "] + ex.Message; }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(t.TimeoutSec, 1, 600) + 15));
        try { return await CustomToolRunner.RunAsync(t, args, ToolOpts.Code, _http, cts.Token); }
        catch (OperationCanceledException) { return "Error: timeout"; }
        catch (Exception ex) { return "Error: " + ex.Message; }
    }

    // ------------------------------------------------------------ voice: read aloud / speech to text
    public VoiceOptions VoiceOpts { get; private set; } = new();

    void LoadVoiceOpts()
    {
        try { VoiceOpts = System.Text.Json.JsonSerializer.Deserialize<VoiceOptions>(Preferences.Default.Get("voice_opts", "")) ?? new(); }
        catch { VoiceOpts = new(); }
    }

    public void SaveVoiceOpts() { Preferences.Default.Set("voice_opts", System.Text.Json.JsonSerializer.Serialize(VoiceOpts)); Notify(); }

    public void ResetVoiceOpts()
    {
        StopSpeak();
        var tts = VoiceOpts.TtsKey; var stt = VoiceOpts.SttKey;
        VoiceOpts = new VoiceOptions { TtsKey = tts, SttKey = stt };
        SaveVoiceOpts();
    }

    public async Task SetVoiceKeyAsync(string kind, string key)
    {
        if (kind == "tts") VoiceOpts.TtsKey = key; else VoiceOpts.SttKey = key;
        await _storage.SaveVoiceKeyAsync(kind, key);
    }

    /// <summary>Set by the chat page: plays audio bytes in the web view (until finished or cancelled) / stops it.</summary>
    public Func<byte[], string, CancellationToken, Task>? PlayAudioBytes { get; set; }
    public Func<Task>? StopAudioBytes { get; set; }

    public ChatMessage? Speaking { get; private set; }
    public bool Recording { get; private set; }
    public bool Transcribing { get; private set; }
    CancellationTokenSource? _speakCts;
    bool _noVoiceNoticeShown;

    public bool VoiceReadAvailable => VoiceOpts.Enabled && VoiceOpts.ReadButton;
    public bool VoiceMicAvailable => VoiceOpts.Enabled && VoiceOpts.SttEnabled;

    public void StopSpeak()
    {
        _speakCts?.Cancel();
        try { _ = StopAudioBytes?.Invoke(); } catch { }
        if (Speaking != null) { Speaking = null; Notify(); }
    }

    /// <summary>Reads a message aloud (a second call for the same message stops it).</summary>
    public async Task SpeakAsync(ChatMessage m)
    {
        if (ReferenceEquals(Speaking, m)) { StopSpeak(); return; }
        StopSpeak();
        var o = VoiceOpts;
        if (!o.Enabled) return;
        var text = SpeechText.Clean(m.Content, o);
        if (text.Length == 0) { SetNotice(L["چیزی برای خواندن نیست."]); return; }

        var cts = new CancellationTokenSource();
        _speakCts = cts;
        Speaking = m;
        Notify();
        try
        {
            if (o.TtsMode == "api") await SpeakApiAsync(text, o, cts.Token);
            else await SpeakDeviceAsync(text, o, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log.Warn("Read aloud failed: " + ex.Message);
            SetNotice(L["خواندن با صدا ناموفق بود: "] + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(Speaking, m)) Speaking = null;
            if (ReferenceEquals(_speakCts, cts)) _speakCts = null;
            cts.Dispose();
            Notify();
        }
    }

    public async Task<List<string>> DeviceVoicesAsync()
    {
        try
        {
            var all = await Microsoft.Maui.Media.TextToSpeech.Default.GetLocalesAsync();
            return all.Select(l => $"{l.Language}-{l.Country} {l.Name}".Trim()).Distinct().OrderBy(x => x).ToList();
        }
        catch { return new(); }
    }

    async Task SpeakDeviceAsync(string text, VoiceOptions o, CancellationToken ct)
    {
        var tts = Microsoft.Maui.Media.TextToSpeech.Default;
        Microsoft.Maui.Media.Locale? loc = null;
        try
        {
            var locales = (await tts.GetLocalesAsync()).ToList();
            if (!string.IsNullOrWhiteSpace(o.DeviceLocale))
                loc = locales.FirstOrDefault(l => $"{l.Language}-{l.Country} {l.Name}".Contains(o.DeviceLocale.Trim(), StringComparison.OrdinalIgnoreCase));
            var guess = SpeechText.GuessLanguage(text);
            loc ??= locales.FirstOrDefault(l => l.Language.StartsWith(guess, StringComparison.OrdinalIgnoreCase));
            if (loc == null && guess == "fa" && !_noVoiceNoticeShown)
            {
                _noVoiceNoticeShown = true;
                SetNotice(L["صدای فارسی روی این دستگاه پیدا نشد؛ از تنظیمات سیستم‌عامل یک صدای فارسی نصب کنید یا در تنظیمات «صدا» از API استفاده کنید."]);
            }
        }
        catch { /* no list of voices: use the default voice */ }

        var opts = new Microsoft.Maui.Media.SpeechOptions { Locale = loc, Pitch = (float)Math.Clamp(o.Pitch, 0, 2), Volume = (float)Math.Clamp(o.Volume, 0, 1) };
        foreach (var chunk in SpeechText.Chunks(text, 400))
        {
            ct.ThrowIfCancellationRequested();
            await tts.SpeakAsync(chunk, opts, ct);
        }
    }

    async Task SpeakApiAsync(string text, VoiceOptions o, CancellationToken ct)
    {
        if (PlayAudioBytes == null) throw new InvalidOperationException("no audio player");
        var chunks = SpeechText.Chunks(text, Math.Clamp(o.TtsChunk, 200, 4000));
        var mime = VoiceApi.MimeFor(o.TtsFormat);
        Task<byte[]> next = TtsFetchAsync(chunks[0], o, ct);
        for (var i = 0; i < chunks.Count; i++)
        {
            var bytes = await next;
            if (i + 1 < chunks.Count) next = TtsFetchAsync(chunks[i + 1], o, ct); // the next piece is made while this one plays
            await PlayAudioBytes(bytes, mime, ct);
        }
    }

    async Task<byte[]> TtsFetchAsync(string text, VoiceOptions o, CancellationToken ct)
    {
        var cfg = Providers.FirstOrDefault(p => p.Id == o.TtsProviderId);
        var url = cfg != null ? ProviderHttp.Url(cfg, o.TtsPath) : VoiceApi.Join(o.TtsBaseUrl, o.TtsPath);
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = ProviderHttp.JsonBody(VoiceApi.BuildSpeechBody(o, text)) };
        var key = cfg != null ? cfg.ApiKey : o.TtsKey;
        if (!string.IsNullOrWhiteSpace(key)) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key.Trim());
        if (cfg != null) ProviderHttp.Customize(req, cfg);
        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await resp.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"{(int)resp.StatusCode}: {ProviderHttp.ExtractError(err)}");
        }
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    public void SetRecording(bool on) { Recording = on; Notify(); }

    /// <summary>Sends a recording to the speech-to-text API; returns the text (null + a notice on failure).</summary>
    public async Task<string?> TranscribeAsync(byte[] audio, string mime)
    {
        var o = VoiceOpts;
        Transcribing = true;
        Notify();
        try
        {
            var cfg = Providers.FirstOrDefault(p => p.Id == o.SttProviderId);
            var url = cfg != null ? ProviderHttp.Url(cfg, o.SttPath) : VoiceApi.Join(o.SttBaseUrl, o.SttPath);
            var baseMime = (mime ?? "audio/webm").Split(';')[0];
            var file = new ByteArrayContent(audio);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(baseMime);
            var form = new MultipartFormDataContent { { file, "file", VoiceApi.FileNameFor(baseMime) }, { new StringContent(o.SttModel), "model" }, { new StringContent("json"), "response_format" } };
            if (!string.IsNullOrWhiteSpace(o.SttLanguage)) form.Add(new StringContent(o.SttLanguage.Trim()), "language");
            if (!string.IsNullOrWhiteSpace(o.SttPrompt)) form.Add(new StringContent(o.SttPrompt), "prompt");
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
            var key = cfg != null ? cfg.ApiKey : o.SttKey;
            if (!string.IsNullOrWhiteSpace(key)) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key.Trim());
            if (cfg != null) ProviderHttp.Customize(req, cfg);
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            using var resp = await _http.SendAsync(req, cts.Token);
            var body = await resp.Content.ReadAsStringAsync(cts.Token);
            if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"{(int)resp.StatusCode}: {ProviderHttp.ExtractError(body)}");
            var text = VoiceApi.ParseTranscript(body);
            if (text.Length == 0) { SetNotice(L["صدایی تشخیص داده نشد."]); return null; }
            return text;
        }
        catch (Exception ex)
        {
            _log.Warn("Speech to text failed: " + ex.Message);
            SetNotice(L["تبدیل گفتار به متن ناموفق بود: "] + ex.Message);
            return null;
        }
        finally
        {
            Transcribing = false;
            Notify();
        }
    }

    // ------------------------------------------------------------ two models in one chat (arena)
    string? _draftArenaProvider;
    string _draftArenaModel = "";
    CancellationTokenSource? _pairCts;

    public string? ArenaProviderId => Active != null ? Active.ArenaProviderId : _draftArenaProvider;
    public string ArenaModelName => Active != null ? Active.ArenaModel : _draftArenaModel;
    public bool ArenaOn => !string.IsNullOrEmpty(ArenaModelName) && Providers.Any(p => p.Id == ArenaProviderId);
    public string ArenaLabel => ArenaOn ? $"{Providers.First(p => p.Id == ArenaProviderId).Name} · {ArenaModelName}" : "";
    public bool ArenaDialogOpen { get; private set; }

    public void OpenArena() { ArenaDialogOpen = true; Notify(); }
    public void CloseArena() { ArenaDialogOpen = false; Notify(); }
    public void ClearArena() => SetArena(null, "");

    public void SetArena(string? providerId, string model)
    {
        if (Active != null)
        {
            Active.ArenaProviderId = providerId;
            Active.ArenaModel = model;
            _ = _storage.SaveConversationsAsync(Conversations);
        }
        else { _draftArenaProvider = providerId; _draftArenaModel = model; }
        ArenaDialogOpen = false;
        Notify();
    }

    public async Task VoteArenaAsync(ChatMessage a, string vote)
    {
        a.Vote = a.Vote == vote ? null : vote;
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
    }

    /// <summary>Stops the two-model mode and continues with one model (its answers become the chat's answers).</summary>
    public async Task KeepArenaSideAsync(bool sideB)
    {
        var conv = Active;
        if (conv == null || IsStreaming) return;
        CompareHelper.KeepSide(conv.Messages, sideB);
        if (sideB && Providers.FirstOrDefault(p => p.Id == conv.ArenaProviderId) is { } pb)
        {
            conv.ProviderId = pb.Id;
            conv.Model = conv.ArenaModel;
            CurrentProviderId = pb.Id;
            SelectModel(conv.ArenaModel);
        }
        conv.ArenaProviderId = null;
        conv.ArenaModel = "";
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
    }

    /// <summary>Runs one turn: the normal answer, and (in a two-model chat) the second model's answer at the same time.</summary>
    async Task RunTurnAsync(Conversation conv, ChatMessage reply, ProviderConfig provider, string model)
    {
        provider = Effective(provider, conv); // this chat's own connector settings (mode, size, ...)
        StampApiSnapshot(reply, provider);
        await RunTurnCoreAsync(conv, reply, provider, model);
        if (VoiceOpts is { Enabled: true, AutoRead: true } && ReferenceEquals(conv, Active) && conv.Messages.Contains(reply) &&
            !string.IsNullOrEmpty(reply.Content) && reply.ErrorText == null)
            _ = SpeakAsync(reply);
    }

    async Task RunTurnCoreAsync(Conversation conv, ChatMessage reply, ProviderConfig provider, string model)
    {
        var pb = !provider.IsGenerator && !string.IsNullOrEmpty(conv.ArenaModel)
            ? Providers.FirstOrDefault(p => p.Id == conv.ArenaProviderId) : null;
        if (pb == null) { await RunAsync(conv, reply, provider, model); return; }

        var pair = new ChatMessage { Role = "assistant", Model = $"{pb.Name} · {conv.ArenaModel}" };
        reply.Pair = pair;
        _pairCts = new CancellationTokenSource();
        var bTask = RunPairAsync(conv, reply, pair, pb, conv.ArenaModel, _pairCts.Token);
        try
        {
            await RunAsync(conv, reply, provider, model);
            if (!bTask.IsCompleted) { IsStreaming = true; Notify(); }
            await bTask;
        }
        finally
        {
            IsStreaming = false;
            _pairCts?.Dispose();
            _pairCts = null;
            Notify();
            await _storage.SaveConversationsAsync(Conversations);
        }
    }

    async Task RunPairAsync(Conversation conv, ChatMessage reply, ChatMessage pair, ProviderConfig provider, string model, CancellationToken ct)
    {
        try
        {
            var history = CompareHelper.ArenaHistory(conv.Messages.TakeWhile(m => !ReferenceEquals(m, reply)));
            var project = ProjectOf(conv);
            var pw = ApplyWindow(conv, history, 0, false);
            history = pw.History;
            if (project is { Files.Count: > 0 })
                history.Insert(0, new ChatMessage { Role = "user", Content = "(Reference files of this project)", Attachments = project.Files });
            var system = BuildSystem(provider, project, conv, model);
            var gen = WithGen(provider, conv);
            gen.Tools = null;
            if (!provider.IsGenerator)
            {
                pair.Tools = null;
                system = await PrepareToolsAsync(conv, gen, project, system, new List<KnowledgeHit>(), ct, r => AddToolRecord(pair, r)); // the second model gets the same tools
            }
            var keepB = ToolHistory.Apply(history, ToolOpts, pair.Model, t => ToolMarks.Strip(MarkdownRenderer.StripThink(t)));
            history = ApplyLateTrim(keepB.History);
            if (keepB.Note.Length > 0) system = string.Join("\n\n", new[] { system, keepB.Note }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var impl = _factory.Create(gen.Type);

            async Task OnImage(string rawMime, byte[] data)
            {
                var (mime, _) = MimeMeta.Split(rawMime);
                var kind = mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "image"
                    : mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? "video"
                    : mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? "audio" : "file";
                var att = await _storage.SaveAttachmentAsync($"{kind}-{pair.Attachments.Count + 1}{FileExportService.ExtensionFromMime(mime)}", mime, kind, data);
                pair.Attachments.Add(att);
                Notify();
            }

            var last = DateTime.MinValue;
            await foreach (var chunk in impl.StreamAsync(gen, model, history, system, OnImage, ct))
            {
                if (chunk.StartsWith(ProviderStatus.Prefix, StringComparison.Ordinal)) continue;
                pair.Content += chunk;
                if ((DateTime.UtcNow - last).TotalMilliseconds > 60) { last = DateTime.UtcNow; Notify(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            pair.ErrorText = ProviderHttp.Describe(ex);
            _log.Error($"Second-model request to {provider.Name} / {model} failed", ex);
        }
        finally
        {
            if (string.IsNullOrEmpty(pair.Content) && pair.ErrorText == null && pair.Attachments.Count == 0 && !ct.IsCancellationRequested)
                pair.ErrorText = L["مدل پاسخ خالی برگرداند. اگر مدل «تفکری» است، حداکثر طول پاسخ یا طول context مدل را بیشتر کنید؛ جزئیات در لاگ‌ها است."];
            Notify();
        }
    }

    // ------------------------------------------------------------ compare two models
    public class CompareState
    {
        public string Prompt = "";
        public CompareSide A = new(), B = new();
        public bool Running => A.Running || B.Running;
        public bool Any => A.Finished || B.Finished;
        public bool UseChat = true;
        public CancellationTokenSource? Cts;
    }

    public CompareState? Compare { get; private set; }

    public void OpenCompare()
    {
        var c = new CompareState();
        var p = CurrentProvider ?? Providers.FirstOrDefault();
        c.A.ProviderId = p?.Id ?? "";
        c.A.Model = p == CurrentProvider ? CurrentModel : FirstModel(p);
        // side B: another model of the same API, otherwise the next API
        var other = ModelsFor(p).FirstOrDefault(m => m != c.A.Model);
        if (other != null) { c.B.ProviderId = c.A.ProviderId; c.B.Model = other; }
        else
        {
            var q = Providers.FirstOrDefault(x => x.Id != c.A.ProviderId && !x.IsGenerator) ?? p;
            c.B.ProviderId = q?.Id ?? "";
            c.B.Model = FirstModel(q);
        }
        Compare = c;
        Notify();
    }

    public void CloseCompare()
    {
        Compare?.Cts?.Cancel();
        Compare = null;
        Notify();
    }

    public void SetCompareProvider(CompareSide side, string id)
    {
        side.ProviderId = id;
        side.Model = FirstModel(Providers.FirstOrDefault(p => p.Id == id));
        Notify();
    }

    public void SetCompareModel(CompareSide side, string model) { side.Model = model; Notify(); }

    public void SwapCompare()
    {
        if (Compare == null || Compare.Running) return;
        (Compare.A, Compare.B) = (Compare.B, Compare.A);
        Notify();
    }

    public void StopCompare() => Compare?.Cts?.Cancel();

    public async Task RunCompareAsync()
    {
        var c = Compare;
        if (c == null || c.Running) return;
        var prompt = c.Prompt.Trim();
        if (prompt.Length == 0) { SetNotice(L["ابتدا پرسش را بنویسید."]); return; }
        var pa = Providers.FirstOrDefault(p => p.Id == c.A.ProviderId);
        var pb = Providers.FirstOrDefault(p => p.Id == c.B.ProviderId);
        if (pa == null || pb == null || string.IsNullOrWhiteSpace(c.A.Model) || string.IsNullOrWhiteSpace(c.B.Model))
        { SetNotice(L["برای هر دو طرف API و مدل انتخاب کنید."]); return; }

        c.Cts = new CancellationTokenSource();
        var history = CompareHelper.BuildHistory(c.UseChat ? Active?.Messages : null, prompt);
        await Task.WhenAll(RunCompareSideAsync(c, c.A, pa, history, c.Cts.Token), RunCompareSideAsync(c, c.B, pb, history, c.Cts.Token));
        c.Cts.Dispose();
        c.Cts = null;
        Notify();
    }

    async Task RunCompareSideAsync(CompareState c, CompareSide side, ProviderConfig provider, List<ChatMessage> history, CancellationToken ct)
    {
        side.Content = ""; side.Error = null; side.Finished = false; side.Running = true;
        side.FirstToken = null; side.Attachments = new();
        side.Started = DateTime.UtcNow;
        Notify();
        try
        {
            var conv = c.UseChat ? Active : null;
            var system = BuildSystem(provider, conv != null ? ProjectOf(conv) : null, conv, side.Model);
            var gen = WithGen(provider, conv);
            gen.Tools = null; // compare = plain answers (no tools / web search), so both sides get the same chance
            var impl = _factory.Create(gen.Type);

            async Task OnImage(string rawMime, byte[] data)
            {
                var (mime, _) = MimeMeta.Split(rawMime);
                var kind = mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "image"
                    : mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? "video"
                    : mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? "audio" : "file";
                var att = await _storage.SaveAttachmentAsync($"{kind}-{side.Attachments.Count + 1}{FileExportService.ExtensionFromMime(mime)}", mime, kind, data);
                side.Attachments.Add(att);
                Notify();
            }

            var last = DateTime.MinValue;
            await foreach (var chunk in impl.StreamAsync(gen, side.Model, history, system, OnImage, ct))
            {
                if (chunk.StartsWith(ProviderStatus.Prefix, StringComparison.Ordinal)) continue;
                side.FirstToken ??= DateTime.UtcNow - side.Started;
                side.Content += chunk;
                side.Elapsed = DateTime.UtcNow - side.Started;
                if ((DateTime.UtcNow - last).TotalMilliseconds > 80) { last = DateTime.UtcNow; Notify(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            side.Error = ProviderHttp.Describe(ex);
            _log.Error($"Compare request to {provider.Name} / {side.Model} failed", ex);
        }
        finally
        {
            side.Elapsed = DateTime.UtcNow - side.Started;
            side.Running = false;
            side.Finished = true;
            Notify();
        }
    }

    /// <summary>Stats line parts of one side: tokens, speed, cost.</summary>
    public (int Tokens, double PerSec, double? Cost) CompareStats(CompareSide side)
    {
        var tokens = TokenCost.Estimate(MarkdownRenderer.StripThink(side.Content), CostOpts);
        var all = TokenCost.Estimate(side.Content, CostOpts);
        var input = CompareHelper.BuildHistory(Compare != null && Compare.UseChat ? Active?.Messages : null, Compare?.Prompt ?? "").Sum(m => TokenCost.ForMessage(m, CostOpts));
        return (tokens, CompareHelper.TokensPerSecond(all, side.Elapsed), CompareHelper.Cost(CostOpts, side.Model, input, all));
    }

    /// <summary>Continues the chat with the chosen answer (the question and this answer are added to the chat).</summary>
    public async Task PickCompareAsync(CompareSide side)
    {
        var c = Compare;
        if (c == null || c.Running || string.IsNullOrEmpty(side.Content) && side.Attachments.Count == 0) return;
        var provider = Providers.FirstOrDefault(p => p.Id == side.ProviderId);
        if (provider == null) return;
        var prompt = c.Prompt.Trim();

        if (Active == null || !c.UseChat)
        {
            Active = new Conversation { Title = MakeTitle(prompt), ProjectId = DraftProjectId, PersonaId = DraftPersonaId };
            DraftProjectId = null; DraftPersonaId = null;
            ApplyTemplateDraft(Active);
            Conversations.Insert(0, Active);
        }
        var conv = Active;
        conv.ProviderId = provider.Id;
        conv.Model = side.Model;
        conv.Messages.Add(new ChatMessage { Role = "user", Content = prompt });
        conv.Messages.Add(new ChatMessage
        {
            Role = "assistant",
            Content = side.Content,
            ErrorText = side.Error,
            Attachments = side.Attachments,
            Model = $"{provider.Name} · {side.Model}"
        });
        conv.Updated = DateTime.UtcNow;
        if (Conversations.Remove(conv)) Conversations.Insert(0, conv);

        CurrentProviderId = provider.Id;
        SelectModel(side.Model);
        Compare = null;
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
    }

    // ------------------------------------------------------------ export of a chat / an answer
    public class ExportState
    {
        public Conversation Conv = null!;
        public ChatMessage? Msg;
        public bool Busy;
    }

    public ExportState? Export { get; private set; }

    public ExportOptions ExportOpts { get; private set; } = LoadExportOpts();

    static ExportOptions LoadExportOpts()
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<ExportOptions>(Preferences.Default.Get("export_opts", "")) ?? new(); }
        catch { return new(); }
    }

    public void SetExportOpts(Action<ExportOptions> change)
    {
        change(ExportOpts);
        Preferences.Default.Set("export_opts", System.Text.Json.JsonSerializer.Serialize(ExportOpts));
        Notify();
    }

    /// <summary>Opens the export dialog for a whole chat, or (with <paramref name="msg"/>) for one message.</summary>
    public void OpenExport(Conversation conv, ChatMessage? msg = null)
    {
        Export = new ExportState { Conv = conv, Msg = msg };
        Notify();
    }

    public void CloseExport() { Export = null; Notify(); }

    ExportOptions ExportOptsWithLabels()
    {
        var o = System.Text.Json.JsonSerializer.Deserialize<ExportOptions>(System.Text.Json.JsonSerializer.Serialize(ExportOpts)) ?? new();
        o.UserLabel = L["شما"];
        o.AssistantLabel = L["دستیار"];
        return o;
    }

    string ExportTitle(ExportState st) =>
        st.Msg != null ? (string.IsNullOrWhiteSpace(st.Conv.Title) ? "answer" : st.Conv.Title) : st.Conv.Title;

    IEnumerable<ChatMessage> ExportMessages(ExportState st) => st.Msg != null ? new[] { st.Msg } : st.Conv.Messages;

    /// <summary>The Markdown of what will be exported (also used for the PDF / HTML / Word files).</summary>
    public string BuildExportMarkdown()
    {
        var st = Export;
        if (st == null) return "";
        var o = ExportOptsWithLabels();
        if (st.Msg != null) o.Roles = false;
        return ChatExport.BuildMarkdown(ExportTitle(st), ExportMessages(st), o, withTitle: st.Msg == null);
    }

    /// <summary>The HTML page for the PDF export (print dialog) and the HTML file; images are embedded.</summary>
    public async Task<string> BuildExportHtmlAsync()
    {
        var st = Export!;
        var images = new Dictionary<string, string>();
        if (ExportOpts.Attachments)
            foreach (var a in ExportMessages(st).SelectMany(m => m.Attachments).Where(a => a.Kind == "image" && a.Size < 8 * 1024 * 1024).Take(30))
            {
                var bytes = await _storage.ReadAttachmentAsync(a);
                if (bytes != null) images[a.Name] = $"data:{a.MimeType};base64,{Convert.ToBase64String(bytes)}";
            }
        return ChatExport.BuildHtml(ExportTitle(st), BuildExportMarkdown(), images);
    }

    /// <summary>Saves the export as a file (every format except PDF, which uses the print dialog of the window).</summary>
    public async Task ExportToFileAsync()
    {
        var st = Export;
        if (st == null || st.Busy) return;
        st.Busy = true;
        Notify();
        try
        {
            var title = ExportTitle(st);
            var safe = string.Concat(title.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim();
            if (safe.Length == 0) safe = "chat";
            if (safe.Length > 60) safe = safe[..60];
            var md = BuildExportMarkdown();
            switch (ExportOpts.Format)
            {
                case "docx": await SaveBytesAsync(safe + ".docx", ChatExport.BuildDocx(title, md)); break;
                case "html":
                case "pdf": await SaveBytesAsync(safe + ".html", System.Text.Encoding.UTF8.GetBytes(await BuildExportHtmlAsync())); break;
                case "txt": await SaveTextAsync(safe + ".txt", ChatExport.BuildText(title, ExportMessages(st), ExportOptsWithLabels())); break;
                case "json":
                    var data = ExportMessages(st).Select(m => new { m.Role, m.Model, Content = ChatExport.BodyOf(m, ExportOptsWithLabels()), Attachments = m.Attachments.Select(a => a.Name) });
                    await SaveTextAsync(safe + ".json", System.Text.Json.JsonSerializer.Serialize(new { Title = title, Messages = data },
                        new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                    break;
                default: await SaveTextAsync(safe + ".md", md); break;
            }
            Export = null;
        }
        catch (Exception ex)
        {
            _log.Error("Export failed", ex);
            SetNotice(L["خروجی گرفتن ناموفق بود: "] + ex.Message);
        }
        finally { st.Busy = false; Notify(); }
    }
    CancellationTokenSource? _suggestCts;

    public async Task StartMemorySuggestAsync(Conversation conv)
    {
        _suggestCts?.Cancel();
        _suggestCts = new CancellationTokenSource();
        var ct = _suggestCts.Token;
        var st = MemorySuggest = new MemorySuggestState { Conv = conv, Busy = true };
        if (IsNarrow) SidebarOpen = false;
        Notify();
        try
        {
            var provider = Providers.FirstOrDefault(p => p.Id == conv.ProviderId) ?? CurrentProvider
                           ?? throw new InvalidOperationException(L["ابتدا یک API اضافه کنید."]);
            var model = conv.Model.Length > 0 ? conv.Model : CurrentModel;
            var text = MemoryHelper.ConversationText(conv.Messages.Select(m => (m.Role, ToolMarks.Strip(MarkdownRenderer.StripThink(m.Content)))));
            if (text.Length == 0) { st.Error = L["این گفتگو هنوز پیامی ندارد."]; return; }
            var reply = await CompleteOnceAsync(provider, model, "You extract long-term memories. Follow the output format exactly.",
                MemoryHelper.ExtractionPrompt(text, Memory), ct);
            var found = MemoryHelper.ParseSuggestions(reply).Where(x => !MemoryHelper.IsDuplicate(Memory, x)).ToList();
            st.Items = found.Select(x => (x, true)).ToList();
            if (found.Count == 0) st.Error = L["چیز تازه‌ای برای ذخیره پیدا نشد."];
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { st.Error = ex.Message; }
        finally { st.Busy = false; Notify(); }
    }

    public void ToggleMemorySuggestion(int i)
    {
        if (MemorySuggest == null || i < 0 || i >= MemorySuggest.Items.Count) return;
        var it = MemorySuggest.Items[i];
        MemorySuggest.Items[i] = (it.Text, !it.On);
        Notify();
    }

    public void CloseMemorySuggest()
    {
        _suggestCts?.Cancel();
        MemorySuggest = null;
        Notify();
    }

    public async Task AcceptMemorySuggestionsAsync()
    {
        var items = MemorySuggest?.Items.Where(x => x.On).Select(x => x.Text).ToList() ?? new();
        MemorySuggest = null;
        foreach (var t in items)
            if (!MemoryHelper.IsDuplicate(Memory, t)) Memory.Add(new MemoryItem { Text = t, Source = "chat" });
        Notify();
        if (items.Count > 0) await SaveMemoryAsync();
        ShowToast(L.F("{0} مورد در حافظه ذخیره شد.", items.Count));
    }

    /// <summary>One request without tools; the whole answer as text (thinking removed).</summary>
    async Task<string> CompleteOnceAsync(ProviderConfig provider, string model, string system, string user, CancellationToken ct)
    {
        var impl = _factory.Create(provider.Type);
        var cfg = provider.Clone();
        cfg.Tools = null;
        var msgs = new List<ChatMessage> { new() { Role = "user", Content = user } };
        var sb = new System.Text.StringBuilder();
        await foreach (var chunk in impl.StreamAsync(cfg, model, msgs, system, null, ct))
        {
            if (chunk.StartsWith(ProviderStatus.Prefix, StringComparison.Ordinal)) continue;
            sb.Append(chunk);
        }
        return MarkdownRenderer.StripThink(sb.ToString()).Trim();
    }

    // ---- personas
    public List<Persona> Personas { get; private set; } = new();
    public string? DraftPersonaId { get; private set; }

    public Persona? PersonaOf(Conversation? c) =>
        c == null ? Personas.FirstOrDefault(p => p.Id == DraftPersonaId) : Personas.FirstOrDefault(p => p.Id == c.PersonaId);

    /// <summary>The persona of the open chat (or of the chat that is about to start).</summary>
    public Persona? CurrentPersona => PersonaOf(Active);

    void SavePersonas() => Preferences.Default.Set("personas_json", System.Text.Json.JsonSerializer.Serialize(Personas));

    public void SavePersona(Persona p)
    {
        var i = Personas.FindIndex(x => x.Id == p.Id);
        if (i >= 0) Personas[i] = p; else Personas.Add(p);
        SavePersonas();
        Notify();
    }

    public void DeletePersona(string id)
    {
        Personas.RemoveAll(p => p.Id == id);
        foreach (var c in Conversations.Where(c => c.PersonaId == id)) c.PersonaId = null;
        if (DraftPersonaId == id) DraftPersonaId = null;
        SavePersonas();
        _ = _storage.SaveConversationsAsync(Conversations);
        Notify();
    }

    public void AddSamplePersonas()
    {
        foreach (var s in Persona.Samples())
            if (!Personas.Any(p => p.Name == s.Name)) Personas.Add(s);
        SavePersonas();
        Notify();
    }

    public string ExportPersonasJson() => System.Text.Json.JsonSerializer.Serialize(Personas, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });

    /// <summary>Adds the personas of a JSON file (new ids, so nothing is overwritten). Returns an error text or null.</summary>
    public string? ImportPersonasJson(string json)
    {
        try
        {
            var list = System.Text.Json.JsonSerializer.Deserialize<List<Persona>>(json);
            if (list == null || list.Count == 0) return L["فایل خالی است."];
            foreach (var p in list.Where(p => !string.IsNullOrWhiteSpace(p.Name)))
            {
                var copy = p.Copy();
                copy.ProviderId = Providers.Any(x => x.Id == p.ProviderId) ? p.ProviderId : null;
                Personas.Add(copy);
            }
            SavePersonas();
            Notify();
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Chooses a persona for the open chat; on an empty/new chat it also switches to the persona's API and model.</summary>
    public async Task UsePersonaAsync(Persona? p)
    {
        if (Active == null) DraftPersonaId = p?.Id;
        else
        {
            Active.PersonaId = p?.Id;
            await _storage.SaveConversationsAsync(Conversations);
        }
        if (p != null && (Active == null || Active.Messages.Count == 0))
        {
            var prov = Providers.FirstOrDefault(x => x.Id == p.ProviderId);
            if (prov != null)
            {
                CurrentProviderId = prov.Id;
                CurrentModel = !string.IsNullOrWhiteSpace(p.Model) ? p.Model : PickModel(prov);
                PersistSelection();
            }
        }
        Notify();
    }

    public Conversation? ConvSettingsTarget { get; private set; }

    public void OpenConvSettings(Conversation c)
    {
        ConvSettingsTarget = c;
        if (IsNarrow) SidebarOpen = false;
        Notify();
    }

    public void CloseConvSettings()
    {
        ConvSettingsTarget = null;
        Notify();
    }

    public async Task SaveConvSettingsAsync(Conversation c, GenSettings gen)
    {
        c.Gen = gen.IsEmpty ? null : gen;
        _statsKey = null;
        await _storage.SaveConversationsAsync(Conversations);
        CloseConvSettings();
    }

    // ------------------------------------------------------------ token and cost estimate

    public CostOptions CostOpts { get; private set; } = new();

    public void SaveCostOpts()
    {
        Preferences.Default.Set("cost_opts", System.Text.Json.JsonSerializer.Serialize(CostOpts));
        _statsKey = null;
        Notify();
    }

    public void ResetCostOpts()
    {
        CostOpts = new();
        SaveCostOpts();
    }

    (string, int, int, int)? _statsKey;
    ConversationStats? _stats;

    /// <summary>Estimated tokens and cost of a conversation (cached while nothing changed).</summary>
    public ConversationStats? StatsFor(Conversation? conv)
    {
        if (conv == null || conv.Messages.Count == 0) return null;
        var last = conv.Messages[^1];
        var key = (conv.Id, conv.Messages.Count, (last.Content?.Length ?? 0) + last.Attachments.Count, SystemPrompt.Length + CurrentModel.Length + (conv.Gen?.SystemPrompt.Length ?? 0) + (CurrentProvider?.Gen.SystemPrompt.Length ?? 0));
        if (_statsKey == key && _stats != null) return _stats;

        var project = ProjectOf(conv);
        var baseTokens = TokenCost.Estimate(SystemPrompt, CostOpts) + TokenCost.Estimate(CurrentProvider?.Gen.SystemPrompt, CostOpts) + TokenCost.Estimate(conv.Gen?.SystemPrompt, CostOpts) + TokenCost.Estimate(project?.Instructions, CostOpts) +
                         (project?.Files.Sum(a => TokenCost.ForAttachment(a, CostOpts)) ?? 0);
        _stats = TokenCost.Analyze(conv.Messages, baseTokens, CurrentModel, CostOpts);
        _statsKey = key;
        return _stats;
    }

    // ------------------------------------------------------------ web search

    WebSearchService? _search;
    WebSearchService Search => _search ??= new WebSearchService(_http);

    public SearchOptions SearchOpts { get; private set; } = new();

    // ---- tools (function calling)
    public ToolOptions ToolOpts { get; private set; } = new();

    /// <summary>Call after changing a field of <see cref="ToolOpts"/>.</summary>
    public void SaveToolOpts() { Preferences.Default.Set("tool_opts", System.Text.Json.JsonSerializer.Serialize(ToolOpts)); Notify(); }

    /// <summary>True when the selected API can use tools (shows the 🔧 button in the composer).</summary>
    public bool ToolsAvailable => CurrentProvider is { } p && p.UseTools && !p.IsGenerator &&
        p.Type is ProviderType.OpenAiCompatible or ProviderType.Anthropic or ProviderType.Gemini;

    public void SetToolsEnabled(bool on)
    {
        ToolOpts.Enabled = on;
        SaveToolOpts();
        PreconnectMcp();
        ShowToast(on ? L["ابزارها روشن شد"] : L["ابزارها خاموش شد"]);
    }

    // ---- asking before a tool runs
    public record ToolAskInfo(string Label, string Detail, string Name, string? Code = null, string? Sub = null);
    public ToolAskInfo? ToolAsk { get; private set; }
    TaskCompletionSource<bool>? _toolAskTcs;
    bool _toolAllowAll;

    /// <summary>Answer of the dialog: 0 = refuse, 1 = allow, 2 = allow every call of this answer.</summary>
    public void AnswerToolAsk(int choice)
    {
        if (choice == 2) _toolAllowAll = true;
        var t = _toolAskTcs;
        ToolAsk = null;
        _toolAskTcs = null;
        t?.TrySetResult(choice != 0);
        Notify();
    }

    async Task<bool> ApproveToolAsync(ToolDef tool, System.Text.Json.Nodes.JsonObject args, CancellationToken ct)
    {
        var mode = ToolOpts.AskMode;
        if (_toolAllowAll) return true;
        if (!tool.Ask && !(tool.AskFor?.Invoke(args) ?? false))
        {
            if (mode == 0) return true;
            if (mode == 1 && tool.Name is not ("web_search" or "read_page")) return true;
        }

        var detail = tool.Preview != null ? tool.Preview(args)
            : string.Join("\n", args.Select(kv => kv.Key + ": " + (kv.Value is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : kv.Value?.ToJsonString())));
        // two models can ask at the same time (two-model chat): one question at a time
        try { await _askGate.WaitAsync(ct); }
        catch (OperationCanceledException) { return false; }
        try
        {
        if (_toolAllowAll) return true;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _toolAskTcs = tcs;
        string? code = null, sub = null;
        if (tool.Name == "run_code" && args["code"] is System.Text.Json.Nodes.JsonValue cv && cv.TryGetValue<string>(out var cs))
        {
            code = cs;
            var lid = args["language"] is System.Text.Json.Nodes.JsonValue lv && lv.TryGetValue<string>(out var ls) ? ls : "";
            sub = ToolOpts.CodeLanguages.FirstOrDefault(l => l.Id.Equals(lid, StringComparison.OrdinalIgnoreCase) || l.Name.Equals(lid, StringComparison.OrdinalIgnoreCase))?.Name
                  ?? ToolOpts.CodeLanguages.FirstOrDefault(l => l.Enabled)?.Name ?? lid;
            detail = "";
        }
        ToolAsk = new ToolAskInfo(tool.Label.Length > 0 ? tool.Label : tool.Name, detail, tool.Name, code, sub);
        GenStatus = null;
        Notify();
        using var reg = ct.Register(() => tcs.TrySetResult(false));
        var ok = await tcs.Task;
        if (ToolAsk != null && ReferenceEquals(_toolAskTcs, tcs)) { ToolAsk = null; _toolAskTcs = null; Notify(); }
        return ok;
        }
        finally { _askGate.Release(); }
    }

    readonly SemaphoreSlim _askGate = new(1, 1);

    // ---- MCP servers
    public List<McpServerConfig> McpServers { get; private set; } = new();
    /// <summary>Tools found on each server (by server id), filled by "Test connection" or at the first request.</summary>
    public Dictionary<string, List<McpToolInfo>> McpTools { get; } = new();
    public Dictionary<string, string> McpStatus { get; } = new();
    readonly Dictionary<string, McpClient> _mcpClients = new();

    McpClient McpClientOf(McpServerConfig cfg)
    {
        if (!_mcpClients.TryGetValue(cfg.Id, out var c))
            _mcpClients[cfg.Id] = c = cfg.IsStdio
                ? new McpClient(new McpStdioTransport(() => McpProcess.Start(cfg)), cfg)
                : new McpClient(_http, cfg);
        return c;
    }

    /// <summary>Forgets a client and stops its program (stdio).</summary>
    void DropMcpClient(string id)
    {
        if (_mcpClients.Remove(id, out var c)) c.Close();
    }

    public async Task SaveMcpServerAsync(McpServerConfig cfg)
    {
        var i = McpServers.FindIndex(x => x.Id == cfg.Id);
        if (i >= 0) McpServers[i] = cfg; else McpServers.Add(cfg);
        DropMcpClient(cfg.Id);
        McpTools.Remove(cfg.Id);
        McpStatus.Remove(cfg.Id);
        _mcpFailedAt.Remove(cfg.Id);
        await _storage.SaveMcpServersAsync(McpServers);
        Notify();
        PreconnectMcp();
    }

    public async Task DeleteMcpServerAsync(string id)
    {
        McpServers.RemoveAll(x => x.Id == id);
        DropMcpClient(id);
        McpTools.Remove(id);
        McpStatus.Remove(id);
        await _storage.DeleteMcpSecretAsync(id);
        await _storage.SaveMcpServersAsync(McpServers);
        Notify();
    }

    /// <summary>Drops what was learned about a server (after an unsaved test).</summary>
    public void ForgetMcp(string id) { DropMcpClient(id); McpTools.Remove(id); McpStatus.Remove(id); Notify(); }

    /// <summary>True when the server (already connected) offers resources.</summary>
    public bool McpHasResources(string id) => _mcpClients.TryGetValue(id, out var c) && c.SupportsResources;

    /// <summary>Prompts of all usable servers (connects when needed). Servers without prompts or with errors are skipped.</summary>
    public async Task<List<(McpServerConfig Cfg, McpPromptInfo Prompt)>> LoadMcpPromptsAsync(CancellationToken ct = default)
    {
        var res = new List<(McpServerConfig, McpPromptInfo)>();
        foreach (var cfg in McpServers.Where(McpUsable))
        {
            try
            {
                foreach (var p in await McpClientOf(cfg).ListPromptsAsync(ct)) res.Add((cfg, p));
            }
            catch (Exception ex) { _log.Info($"MCP '{cfg.Name}' prompts: {ex.Message}"); }
        }
        return res;
    }

    /// <summary>Asks the server to fill the prompt and puts the text into the message box. Returns an error text or null.</summary>
    public async Task<string?> UseMcpPromptAsync(McpServerConfig cfg, McpPromptInfo prompt, IDictionary<string, string> args)
    {
        try
        {
            var text = await McpClientOf(cfg).GetPromptAsync(prompt.Name, args, default);
            if (text.Length == 0) return L["سرور متنی برنگرداند."];
            PendingComposerText = text;
            PromptsOpen = false;
            Notify();
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    public void SetMcpEnabled(bool on) { ToolOpts.McpEnabled = on; SaveToolOpts(); PreconnectMcp(); }

    /// <summary>Connects, reads the tool list and keeps it. Returns an error text or null.</summary>
    public async Task<string?> RefreshMcpAsync(McpServerConfig cfg, CancellationToken ct = default)
    {
        try
        {
            var client = McpClientOf(cfg);
            client.Reset();
            var tools = await client.ListToolsAsync(ct);
            McpTools[cfg.Id] = tools;
            _mcpFailedAt.Remove(cfg.Id);
            McpStatus[cfg.Id] = L.F("{0} ابزار", tools.Count);
            _log.Info($"MCP '{cfg.Name}': {tools.Count} tools");
            Notify();
            return null;
        }
        catch (Exception ex)
        {
            McpTools.Remove(cfg.Id);
            _mcpFailedAt[cfg.Id] = DateTime.UtcNow;
            McpStatus[cfg.Id] = L["خطا: "] + ex.Message;
            _log.Info($"MCP '{cfg.Name}' failed: {ex.Message}");
            Notify();
            return ex.Message;
        }
    }

    // servers that failed are not tried again for a while, so a dead server never slows down every message
    readonly Dictionary<string, DateTime> _mcpFailedAt = new();
    readonly Dictionary<string, Task<string?>> _mcpRefresh = new();
    static readonly TimeSpan McpRetryAfter = TimeSpan.FromMinutes(5);
    const int McpWaitSeconds = 8;

    bool McpUsable(McpServerConfig x) =>
        x.Enabled && (x.IsStdio ? McpProcess.Supported && x.Command.Length > 0 : x.Url.Length > 0);

    /// <summary>One connection attempt per server at a time.</summary>
    Task<string?> StartMcpRefresh(McpServerConfig cfg)
    {
        if (_mcpRefresh.TryGetValue(cfg.Id, out var running) && !running.IsCompleted) return running;
        var task = RefreshMcpAsync(cfg);
        _mcpRefresh[cfg.Id] = task;
        return task;
    }

    /// <summary>Connects to the servers in the background (at start and after a change) so the first message does not wait.</summary>
    public void PreconnectMcp()
    {
        if (!ToolOpts.Enabled || !ToolOpts.McpEnabled) return;
        foreach (var cfg in McpServers.Where(x => McpUsable(x) && !McpTools.ContainsKey(x.Id)))
            _ = StartMcpRefresh(cfg);
    }

    /// <summary>
    /// The tools of the enabled MCP servers that are ready. A server that is still connecting is waited for a few seconds
    /// at most; one that failed recently is skipped (it is tried again after a few minutes, or with "Test connection").
    /// </summary>
    async Task<List<ToolDef>> BuildMcpToolsAsync(CancellationToken ct)
    {
        var res = new List<ToolDef>();
        var used = new HashSet<string>();
        var servers = McpServers.Where(McpUsable).ToList();

        var waiting = new List<(McpServerConfig Cfg, Task<string?> Task)>();
        foreach (var cfg in servers.Where(x => !McpTools.ContainsKey(x.Id)))
        {
            if (_mcpFailedAt.TryGetValue(cfg.Id, out var at) && DateTime.UtcNow - at < McpRetryAfter)
            {
                _log.Info($"MCP '{cfg.Name}' skipped (it failed recently)");
                continue;
            }
            waiting.Add((cfg, StartMcpRefresh(cfg)));
        }
        if (waiting.Count > 0)
        {
            var all = Task.WhenAll(waiting.Select(w => w.Task));
            try { await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(McpWaitSeconds), ct)); }
            catch (OperationCanceledException) { }
            foreach (var w in waiting.Where(w => !w.Task.IsCompleted))
                _log.Info($"MCP '{w.Cfg.Name}' is still connecting; it is used from the next message");
        }

        foreach (var cfg in servers)
            if (McpTools.TryGetValue(cfg.Id, out var infos))
            {
                var client = McpClientOf(cfg);
                res.AddRange(McpToolBuilder.Build(cfg, infos, client, used));
                if (client.SupportsResources) res.AddRange(McpToolBuilder.BuildResourceTools(cfg, client, used));
            }
        return res;
    }

    public void ResetToolOpts() { ToolOpts = new(); SaveToolOpts(); }

    /// <summary>Tools are offered to OpenAI-compatible APIs, Claude and Gemini (when allowed for that API).</summary>
    bool ToolsApply(ProviderConfig p, Persona? persona = null, bool? chatTools = null) =>
        (chatTools ?? persona?.Tools ?? ToolOpts.Enabled) && p.UseTools && !p.IsGenerator &&
        p.Type is ProviderType.OpenAiCompatible or ProviderType.Anthropic or ProviderType.Gemini;

    /// <summary>Call after changing a field of <see cref="SearchOpts"/>.</summary>
    public void SaveSearchOpts() =>
        Preferences.Default.Set("search_opts", System.Text.Json.JsonSerializer.Serialize(SearchOpts));

    public void ResetSearchOpts()
    {
        SearchOpts = new();
        SaveSearchOpts();
        Notify();
    }

    /// <summary>Lets the model write a good search query from the recent conversation. Falls back to the last message.</summary>
    async Task<string> BuildSearchQueryAsync(IChatProvider impl, ProviderConfig provider, string model,
        List<ChatMessage> history, string fallback, CancellationToken ct)
    {
        try
        {
            string Clip(string t) => t.Length > 600 ? t[..600] : t;
            var transcript = string.Join("\n", history.Where(m => (m.Role == "user" || m.Role == "assistant") && !string.IsNullOrWhiteSpace(m.Content))
                .TakeLast(6).Select(m => $"{m.Role}: {Clip(m.Content)}"));
            var ask = new ChatMessage
            {
                Role = "user",
                Content = "Write ONE concise web search query (at most 12 words, in the language that gives the best results, no quotes, no explanation) " +
                          "that would best find information to answer the last user message of this conversation.\n\n" + transcript
            };
            using var qc = CancellationTokenSource.CreateLinkedTokenSource(ct);
            qc.CancelAfter(TimeSpan.FromSeconds(20));
            var sb = new System.Text.StringBuilder();
            await foreach (var chunk in impl.StreamAsync(provider, model, new List<ChatMessage> { ask }, null, null, qc.Token))
            {
                if (!chunk.StartsWith(ProviderStatus.Prefix, StringComparison.Ordinal)) sb.Append(chunk);
                if (sb.Length > 4000) break;
            }
            // drop the model's "thinking" block, take the first real line
            var line = MarkdownRenderer.StripThink(sb.ToString()).Split('\n').Select(l => l.Trim())
                .FirstOrDefault(l => l.Length > 0) ?? "";
            line = line.Trim('"', '\'', '`', ' ');
            if (line.Length is > 0 and <= 300)
            {
                _log.Info("Search query by the model: " + line);
                return line;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _log.Warn("Could not build a search query with the model: " + ex.Message); }
        return fallback;
    }

    // ---- display of the model's "thinking"
    public string ThinkMode { get; private set; } = "auto";   // auto | open | closed | hidden
    public int ThinkMaxHeight { get; private set; } = 320;

    public void SetThinkMode(string mode)
    {
        ThinkMode = mode;
        Preferences.Default.Set("think_mode", mode);
        MarkdownRenderer.SetThinkOptions(ThinkMode, ThinkMaxHeight);
        Notify();
    }

    public void SetThinkMaxHeight(int px)
    {
        ThinkMaxHeight = Math.Clamp(px, 100, 900);
        Preferences.Default.Set("think_h", ThinkMaxHeight);
        MarkdownRenderer.SetThinkOptions(ThinkMode, ThinkMaxHeight);
        Notify();
    }

    public bool WebSearchOn { get; private set; }
    public string SearchEngine { get; private set; } = WebSearchService.Ddg;
    public string SearchBaseUrl { get; private set; } = "";
    public string SearchKey { get; private set; } = "";

    public void SetWebSearch(bool on)
    {
        WebSearchOn = on;
        Preferences.Default.Set("web_search", on);
        Notify();
        ShowToast(on ? L["جستجوی وب روشن شد"] : L["جستجوی وب خاموش شد"]);
    }

    public void SetSearchEngine(string engine)
    {
        SearchEngine = engine;
        Preferences.Default.Set("search_engine", engine);
        Notify();
    }

    public void SetSearchBaseUrl(string url)
    {
        SearchBaseUrl = url;
        Preferences.Default.Set("search_url", url);
    }

    public async Task SetSearchKeyAsync(string key)
    {
        SearchKey = key;
        await _storage.SaveSearchKeyAsync(key);
    }

    /// <summary>Runs one test search and returns a message for the settings page.</summary>
    public async Task<string> TestSearchAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(SearchOpts.TimeoutSec, 5, 120)));
            var r = await Search.SearchAsync(SearchEngine, "latest news", SearchKey, SearchBaseUrl, SearchOpts, cts.Token);
            return r.Count > 0 ? L.F("جستجو کار می‌کند ✓ ({0} نتیجه)", r.Count) : L["جستجو انجام شد ولی نتیجه‌ای برنگشت."];
        }
        catch (Exception ex) { return L["جستجوی وب ناموفق بود: "] + ex.Message; }
    }

    // ------------------------------------------------------------ app lock (PIN)

    public bool Locked { get; private set; }
    public bool HasPin => !string.IsNullOrEmpty(Preferences.Default.Get("pin_hash", ""));

    /// <summary>0 = lock only when the app starts; otherwise lock after this many minutes in the background.</summary>
    public int LockAfterMin { get; private set; }

    int _pinFails;
    DateTime _pinBlockedUntil;
    DateTime? _leftAt;

    /// <returns>An error text, or null when the PIN was set.</returns>
    public string? SetPin(string pin, string repeat)
    {
        if (pin.Length < PinHelper.MinLength) return L.F("رمز باید دست‌کم {0} کاراکتر باشد.", PinHelper.MinLength);
        if (pin != repeat) return L["دو رمز یکسان نیستند."];
        var salt = PinHelper.NewSalt();
        Preferences.Default.Set("pin_salt", salt);
        Preferences.Default.Set("pin_hash", PinHelper.Hash(pin, salt));
        Notify();
        return null;
    }

    public bool RemovePin(string current)
    {
        if (!PinHelper.Verify(current, Preferences.Default.Get("pin_salt", ""), Preferences.Default.Get("pin_hash", "")))
            return false;
        Preferences.Default.Remove("pin_salt");
        Preferences.Default.Remove("pin_hash");
        Locked = false;
        Notify();
        return true;
    }

    /// <returns>0 when unlocked or the PIN was wrong (no pause); otherwise the seconds to wait before the next try.</returns>
    public int TryUnlock(string pin)
    {
        var remaining = (int)Math.Ceiling((_pinBlockedUntil - DateTime.UtcNow).TotalSeconds);
        if (remaining > 0) return remaining;

        if (PinHelper.Verify(pin, Preferences.Default.Get("pin_salt", ""), Preferences.Default.Get("pin_hash", "")))
        {
            _pinFails = 0;
            Locked = false;
            Notify();
            return 0;
        }

        _pinFails++;
        if (_pinFails < 5) return 0;
        var wait = (int)Math.Min(300, 5 * Math.Pow(2, _pinFails - 5));
        _pinBlockedUntil = DateTime.UtcNow.AddSeconds(wait);
        return wait;
    }

    public void LockNow()
    {
        if (!HasPin) return;
        Locked = true;
        Notify();
    }

    public void SetLockAfter(string minutes)
    {
        LockAfterMin = int.TryParse(minutes, out var m) ? m : 0;
        Preferences.Default.Set("lock_after_min", LockAfterMin);
        Notify();
    }

    /// <summary>The app window lost focus / was hidden.</summary>
    public void OnLeft() => _leftAt ??= DateTime.UtcNow;

    /// <summary>The app window came back.</summary>
    public void OnReturned()
    {
        var left = _leftAt;
        _leftAt = null;
        if (left == null || !HasPin || LockAfterMin <= 0 || Locked) return;
        if (DateTime.UtcNow - left.Value >= TimeSpan.FromMinutes(LockAfterMin))
        {
            Locked = true;
            Notify();
        }
    }

    // ------------------------------------------------------------ backup

    public async Task CreateBackupAsync(bool includeKeys)
    {
        try
        {
            var data = await _storage.CreateBackupAsync(includeKeys);
            await SaveBytesAsync($"AiChat-backup-{DateTime.Now:yyyyMMdd-HHmm}.zip", data);
        }
        catch (Exception ex)
        {
            _log.Error("Creating the backup failed", ex);
            SetNotice(L["ذخیره ناموفق بود: "] + ex.Message);
        }
    }

    /// <summary>Restores a backup zip and reloads everything. Returns an error text, or null.</summary>
    public async Task<string?> RestoreBackupAsync(Stream zip)
    {
        Stop();
        var err = await _storage.RestoreBackupAsync(zip);
        if (err == "NOT_BACKUP") return L["این فایل یک نسخه پشتیبان AI Chat نیست."];
        if (err != null) return err;

        Active = null;
        Pending.Clear();
        Providers = await _storage.LoadProvidersAsync();
        Projects = await _storage.LoadProjectsAsync();
        Memory = await _storage.LoadMemoryAsync();
        Conversations = (await _storage.LoadConversationsAsync() ?? new()).OrderByDescending(c => c.Updated).ToList();
        UserPresets = await _storage.LoadUserPresetsAsync();
        ModelTests = new(await _storage.LoadModelTestsAsync() ?? new());
        var provider = Providers.FirstOrDefault(p => p.Id == CurrentProviderId) ?? Providers.FirstOrDefault();
        CurrentProviderId = provider?.Id;
        CurrentModel = PickModel(provider);
        Notify();
        return null;
    }

    // ------------------------------------------------------------ remembered model per provider

    Dictionary<string, string> _modelByProvider = new();

    void LoadModelMap()
    {
        try
        {
            var json = Preferences.Default.Get("models_by_provider", "");
            _modelByProvider = string.IsNullOrWhiteSpace(json)
                ? new()
                : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
        }
        catch
        {
            _modelByProvider = new();
        }
    }

    void SaveModelMap() =>
        Preferences.Default.Set("models_by_provider", System.Text.Json.JsonSerializer.Serialize(_modelByProvider));

    /// <summary>The model last chosen for this provider; falls back to its default if it no longer exists.</summary>
    string PickModel(ProviderConfig? p)
    {
        if (p == null) return "";
        if (_modelByProvider.TryGetValue(p.Id, out var m) && !string.IsNullOrWhiteSpace(m) &&
            (m == p.DefaultModel || p.Models.Contains(m)))
            return m;
        return FirstModel(p);
    }

    static string FirstModel(ProviderConfig? p) =>
        p == null ? "" : !string.IsNullOrWhiteSpace(p.DefaultModel) ? p.DefaultModel : p.Models.FirstOrDefault() ?? "";

    public List<string> ModelsFor(ProviderConfig? p)
    {
        var list = new List<string>();
        if (p == null) return list;
        if (!string.IsNullOrWhiteSpace(p.DefaultModel)) list.Add(p.DefaultModel);
        list.AddRange(p.Models);
        if (p.Id == CurrentProviderId && !string.IsNullOrWhiteSpace(CurrentModel)) list.Add(CurrentModel);
        return list.Distinct().ToList();
    }

    // ------------------------------------------------------------ UI flags

    public void SetNarrow(bool narrow)
    {
        IsNarrow = narrow;
        SidebarOpen = !narrow;
        Notify();
    }

    public void ToggleSidebar() { SidebarOpen = !(SidebarOpen ?? false); Notify(); }
    public void CloseSidebar() { SidebarOpen = false; Notify(); }

    /// <summary>"general", "api", "chat", "data", "about" or null (on phones: the section list).</summary>
    public string? SettingsSection { get; private set; }

    public void OpenSettings()
    {
        SettingsSection = null;
        ShowSettings = true;
        if (IsNarrow) SidebarOpen = false;
        Notify();
    }

    public void OpenSettingsAt(string section)
    {
        OpenSettings();
        SettingsSection = section;
        Notify();
    }

    public void SetSettingsSection(string? section) { SettingsSection = section; Notify(); }
    public void CloseSettings() { ShowSettings = false; SettingsSection = null; Notify(); }

    // ------------------------------------------------------------ back navigation

    /// <summary>The project dialog registers its own "cancel" here so it can clean up files it uploaded.</summary>
    public Action? ProjectDialogCancelHandler { get; set; }

    /// <summary>
    /// Closes the top-most layer (viewer, dialogs, settings page, sidebar).
    /// Returns false when nothing was open, so the caller can let the app go to the background.
    /// </summary>
    /// <summary>"provider" / "model" while the centered picker sheet is open.</summary>
    public string? Picker { get; private set; }
    public string PickerFilter { get; private set; } = "";
    public bool NewApiRequested { get; set; }
    public void OpenNewApi() { Picker = null; NewApiRequested = true; OpenSettingsAt("api"); }

    // ---- model test: which models of the current API actually answer
    // ================= model test =================
    // Results are saved (model_tests.json) and survive restarts until a new test replaces them.

    public System.Collections.Concurrent.ConcurrentDictionary<string, ModelTestResult> ModelTests { get; private set; } = new();
    public bool TestingModels { get; private set; }
    public int TestDone { get; private set; }
    public int TestTotal { get; private set; }

    /// <summary>"all" | "ok" | "failed" | "limited" | "untested": which previous results the model list shows.</summary>
    public string TestFilter { get; set; } = "all";

    /// <summary>Shown while the test waits for a rate limit to reset, or after it gave up.</summary>
    public string? TestMessage { get; private set; }

    // ---- user settings of the test (saved)
    int _testBatch, _testWindow = 60, _testParallel = 3;
    int _testLimitMode;
    string _testWords = "", _testModelWords = "provider returned error";

    /// <summary>Max models tested per period; 0 = automatic (learned from the first rate-limit answer).</summary>
    public int TestBatch { get => _testBatch; set { _testBatch = Math.Clamp(value, 0, 1000); Preferences.Default.Set("test_batch", _testBatch); } }
    /// <summary>Length of that period in seconds.</summary>
    public int TestWindow { get => _testWindow; set { _testWindow = Math.Clamp(value, 5, 3600); Preferences.Default.Set("test_window", _testWindow); } }
    public int TestParallel { get => _testParallel; set { _testParallel = Math.Clamp(value, 1, 6); Preferences.Default.Set("test_parallel", _testParallel); } }
    /// <summary>What a rate-limit answer does: 0 = only that model gets ⏳ and the test goes on (default);
    /// 1 = pause the whole test, wait for the limit to reset and continue; 2 = stop the test.</summary>
    public int TestLimitMode { get => _testLimitMode; set { _testLimitMode = Math.Clamp(value, 0, 2); Preferences.Default.Set("test_limit_mode", _testLimitMode); } }
    /// <summary>Errors containing one of these words are limits of that single model (e.g. OpenRouter's upstream
    /// "Provider returned error"), whatever the mode: the model is marked, the test never pauses or stops for it.</summary>
    public string TestModelLimitWords { get => _testModelWords; set { _testModelWords = value ?? ""; Preferences.Default.Set("test_model_words", _testModelWords); } }
    /// <summary>Extra words (comma separated); an error containing one of them counts as a rate limit.</summary>
    public string TestLimitWords { get => _testWords; set { _testWords = value ?? ""; Preferences.Default.Set("test_words", _testWords); } }
    /// <summary>Text of the last error that was recognized as a rate limit.</summary>
    public string LastLimitMessage { get; private set; } = "";

    public void UseLastLimitMessageAsKeyword()
    {
        if (string.IsNullOrWhiteSpace(LastLimitMessage)) return;
        var word = LastLimitMessage.Length > 80 ? LastLimitMessage[..80] : LastLimitMessage;
        TestLimitWords = string.IsNullOrWhiteSpace(TestLimitWords) ? word : TestLimitWords.TrimEnd(' ', ',') + ", " + word;
        Notify();
    }

    void LoadTestSettings()
    {
        _testBatch = Preferences.Default.Get("test_batch", 0);
        _testWindow = Preferences.Default.Get("test_window", 60);
        _testParallel = Preferences.Default.Get("test_parallel", 3);
        _testLimitMode = Preferences.Default.Get("test_limit_mode", 0);
        _testModelWords = Preferences.Default.Get("test_model_words", "provider returned error");
        _testWords = Preferences.Default.Get("test_words", "");
        LastLimitMessage = Preferences.Default.Get("last_limit_msg", "");
    }

    CancellationTokenSource? _testCts;
    readonly object _rateLock = new();
    readonly List<DateTime> _starts = new();   // reserved request start times (sliding window)
    readonly List<DateTime> _okTimes = new();  // recent successful answers, used to learn the limit
    DateTime _pauseUntil, _pauseSetAt;
    int _pausesNoOk;                           // pauses in a row without any model succeeding in between
    DateTime _lastOkAt = DateTime.MinValue;
    int _learnedBatch;                         // limit learned from the server (0 = none yet)
    string? _abortReason;
    readonly SemaphoreSlim _testSaveGate = new(1, 1);

    public static string TestKey(string providerId, string model) => providerId + "|" + model;

    public ModelTestResult? TestResultOf(string model) =>
        CurrentProviderId != null && ModelTests.TryGetValue(TestKey(CurrentProviderId, model), out var r) ? r : null;

    public void StopModelTest() => _testCts?.Cancel();

    public async Task ClearModelTestsAsync()
    {
        if (CurrentProviderId == null || TestingModels) return;
        foreach (var k in ModelTests.Keys.Where(k => k.StartsWith(CurrentProviderId + "|")).ToList())
            ModelTests.TryRemove(k, out _);
        Notify();
        await SaveModelTestsAsync();
    }

    async Task SaveModelTestsAsync()
    {
        await _testSaveGate.WaitAsync();
        try { await _storage.SaveModelTestsAsync(new Dictionary<string, ModelTestResult>(ModelTests)); }
        catch (Exception ex) { _log.Warn("Saving model test results failed: " + ex.Message); }
        finally { _testSaveGate.Release(); }
    }

    int EffectiveBatch()
    {
        if (_testBatch > 0 && _learnedBatch > 0) return Math.Min(_testBatch, _learnedBatch);
        return Math.Max(_testBatch, _learnedBatch); // 0 = unlimited
    }

    /// <summary>Reserves the next allowed start time: after the global pause and within "batch per window".</summary>
    DateTime ReserveStart()
    {
        lock (_rateLock)
        {
            var window = TimeSpan.FromSeconds(_testWindow);
            var start = DateTime.UtcNow;
            if (_pauseUntil > start) start = _pauseUntil;
            var batch = EffectiveBatch();
            if (batch > 0)
            {
                while (true)
                {
                    var recent = _starts.Where(t => t > start - window).OrderBy(t => t).ToList();
                    if (recent.Count < batch) break;
                    start = recent[recent.Count - batch] + window;
                }
            }
            _starts.Add(start);
            _starts.RemoveAll(t => t < DateTime.UtcNow - window - window);
            return start;
        }
    }

    async Task WaitUntilAsync(DateTime start, CancellationToken ct)
    {
        while (_abortReason == null)
        {
            var now = DateTime.UtcNow;
            var target = start > _pauseUntil ? start : _pauseUntil;   // a pause may have started after we reserved
            var wait = target - now;
            if (wait <= TimeSpan.Zero) { if (_pauseUntil <= now) SetPacingMessage(); return; }

            if (_pauseUntil > now)
                TestMessage = L.F("محدودیت درخواست سرویس؛ ادامه‌ی تست تا {0} ثانیه‌ی دیگر...", (int)Math.Ceiling((_pauseUntil - now).TotalSeconds));
            else SetPacingMessage();
            Notify();
            await Task.Delay(wait < TimeSpan.FromSeconds(1) ? wait : TimeSpan.FromSeconds(1), ct);
        }
    }

    void SetPacingMessage()
    {
        if (_abortReason != null) return;
        var batch = EffectiveBatch();
        TestMessage = batch > 0 && (_learnedBatch > 0 || _testBatch > 0)
            ? L.F("تست ادامه دارد؛ حداکثر {0} مدل در هر {1} ثانیه.", batch, _testWindow)
            : null;
    }

    static List<string> SplitWords(string s) =>
        s.Split(new[] { ',', '،', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public async Task TestModelsAsync(List<string> models)
    {
        var provider = CurrentProvider;
        if (provider == null || models.Count == 0 || TestingModels) return;

        TestingModels = true;
        TestDone = 0;
        TestTotal = models.Count;
        TestMessage = null;
        _abortReason = null;
        _learnedBatch = 0;
        _pausesNoOk = 0;
        _lastOkAt = DateTime.MinValue;
        _pauseUntil = _pauseSetAt = DateTime.MinValue;
        lock (_rateLock) { _starts.Clear(); _okTimes.Clear(); }
        _testCts = new CancellationTokenSource();
        var all = _testCts.Token;
        var impl = _factory.Create(provider.Type);
        var words = SplitWords(_testWords);
        var next = -1;
        _log.Info($"Model test: {provider.Name}, {models.Count} models, batch={_testBatch}/{_testWindow}s, parallel={_testParallel}, limitMode={_testLimitMode}");
        Notify();

        async Task TestOne(string model)
        {
            ModelTestResult? result = null;
            var limitHits = 0;
            for (var loop = 0; loop < 12 && result == null; loop++)
            {
                if (_abortReason != null || all.IsCancellationRequested) return;
                var start = ReserveStart();
                try { await WaitUntilAsync(start, all); }
                catch (OperationCanceledException) { return; }
                if (_abortReason != null) return;

                var t0 = DateTime.UtcNow;
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(all);
                    cts.CancelAfter(TimeSpan.FromSeconds(30));
                    var hi = new List<ChatMessage> { new() { Role = "user", Content = "Hi" } };
                    await foreach (var _ in impl.StreamAsync(provider, model, hi, "Reply with one word.", null, cts.Token))
                        break;
                    result = new ModelTestResult(true, null, false, DateTime.Now);
                    lock (_rateLock) { _okTimes.Add(DateTime.UtcNow); _lastOkAt = DateTime.UtcNow; _pausesNoOk = 0; }
                }
                catch (OperationCanceledException) when (!all.IsCancellationRequested)
                {
                    result = new ModelTestResult(false, "Timeout (30 s)", false, DateTime.Now);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    var d = ProviderHttp.RateInfo(ex, words);
                    if (!d.Limited)
                    {
                        result = new ModelTestResult(false, ProviderHttp.Describe(ex), false, DateTime.Now);
                        break;
                    }

                    LastLimitMessage = d.Text.Length > 300 ? d.Text[..300] : d.Text;
                    Preferences.Default.Set("last_limit_msg", LastLimitMessage);

                    // a limit of this one model (default mode, or its error text matches the "model limit" words)
                    var lowText = d.Text.ToLowerInvariant();
                    if (_testLimitMode == 0 || SplitWords(_testModelWords).Any(w => lowText.Contains(w.ToLowerInvariant())))
                    {
                        result = new ModelTestResult(false, LastLimitMessage, true, DateTime.Now);
                        break;
                    }

                    if (d.Daily || d.RetrySeconds > 900)
                    {
                        _abortReason = L["سهمیه‌ی روزانه یا طولانی‌مدت این API تمام شده است؛ تست متوقف شد."];
                        result = new ModelTestResult(false, LastLimitMessage, true, DateTime.Now);
                        break;
                    }

                    // An answer to a request that started before the current pause: it is the same limit, not a new one.
                    bool stale;
                    lock (_rateLock) stale = t0 < _pauseSetAt;
                    if (stale) continue;

                    if (_testLimitMode == 2)
                    {
                        _abortReason = L["به محدودیت رسید و طبق تنظیمات، تست متوقف شد."];
                        result = new ModelTestResult(false, LastLimitMessage, true, DateTime.Now);
                        break;
                    }

                    // The limit came back although the pause is over and other models work (or the pauses never help):
                    // it belongs to this model (e.g. its own quota is 0), not to the speed of the test. Do not pause everybody again.
                    bool modelOnly;
                    lock (_rateLock) modelOnly = (limitHits >= 1 && _lastOkAt > _pauseSetAt) || _pausesNoOk >= 2;
                    if (modelOnly)
                    {
                        result = new ModelTestResult(false, LastLimitMessage, true, DateTime.Now);
                        break;
                    }

                    limitHits++;
                    lock (_rateLock)
                    {
                        _pausesNoOk++;
                        var now = DateTime.UtcNow;
                        var wait = TimeSpan.FromSeconds(Math.Min(d.RetrySeconds ?? _testWindow, 900) + 1);
                        _pauseSetAt = now;
                        _pauseUntil = now + wait;
                        _starts.Clear();

                        // learn the allowed speed; limited again after learning -> be more careful
                        var win = now - TimeSpan.FromSeconds(_testWindow);
                        _okTimes.RemoveAll(t => t < win);
                        _learnedBatch = _learnedBatch == 0 ? Math.Max(1, _okTimes.Count) : Math.Max(1, _learnedBatch * 2 / 3);
                        _okTimes.Clear();
                    }
                    _log.Warn($"Model test: rate limit ({provider.Name}), pausing; allowed about {_learnedBatch} per {_testWindow}s");
                    if (limitHits >= 4) result = new ModelTestResult(false, LastLimitMessage, true, DateTime.Now);
                }
            }
            result ??= _abortReason == null && !all.IsCancellationRequested
                ? new ModelTestResult(false, LastLimitMessage, true, DateTime.Now) : null;

            if (result != null)
            {
                ModelTests[TestKey(provider.Id, model)] = result;
                var done = Interlocked.Increment(ref _testDoneCounter);
                TestDone = done;
                Notify();
                if (done % 15 == 0) await SaveModelTestsAsync();
            }
        }

        async Task Worker()
        {
            while (!all.IsCancellationRequested && _abortReason == null)
            {
                var i = Interlocked.Increment(ref next);
                if (i >= models.Count) return;
                await TestOne(models[i]);
            }
        }

        _testDoneCounter = 0;
        try { await Task.WhenAll(Enumerable.Range(0, _testParallel).Select(_ => Worker())); }
        finally
        {
            TestingModels = false;
            TestMessage = _abortReason;
            _testCts?.Dispose();
            _testCts = null;
            Notify();
            await SaveModelTestsAsync();
        }
    }

    int _testDoneCounter;

    /// <summary>Models of the list that were not tested yet, or only reached a rate limit (what "continue test" does).</summary>
    public List<string> PendingTestModels(IEnumerable<string> models) =>
        models.Where(m => TestResultOf(m) is null or { RateLimited: true }).ToList();

    public void OpenPicker(string kind) { Picker = kind; PickerFilter = ""; Notify(); }
    public void ClosePicker() { Picker = null; Notify(); }
    public void SetPickerFilter(string f) { PickerFilter = f; Notify(); }

    // small modals (custom select lists etc.) register here so Esc / Android back closes the top one first
    readonly List<Action> _backStack = new();
    public void PushBack(Action close) { if (!_backStack.Contains(close)) _backStack.Add(close); }
    public void RemoveBack(Action close) => _backStack.Remove(close);

    /// <summary>Provider whose edit form Settings should open directly (from the provider picker).</summary>
    public string? EditProviderId { get; set; }
    public void OpenEditApi(string providerId) { Picker = null; EditProviderId = providerId; OpenSettingsAt("api"); }

    public bool HandleBack(bool includeSidebar = true)
    {
        if (_backStack.Count > 0)
        {
            var top = _backStack[^1];
            _backStack.RemoveAt(_backStack.Count - 1);
            top();
            return true;
        }
        if (PdfPrompt != null) { ChoosePdfMode("text"); return true; }
        if (ArenaDialogOpen) { CloseArena(); return true; }
        if (Compare != null) { CloseCompare(); return true; }
        if (Export != null) { CloseExport(); return true; }
        if (MemorySuggest != null) { CloseMemorySuggest(); return true; }
        if (PromptsOpen) { ClosePrompts(); return true; }
        if (QuickModelOpen) { CloseQuickModel(); return true; }
        if (TagEditTarget != null) { CloseTagEdit(); return true; }
        if (CanvasOpen) { CloseCanvas(); return true; }
        if (ContextTarget != null) { CloseContext(); return true; }
        if (TemplatePickerOpen) { CloseTemplatePicker(); return true; }
        if (Picker != null) { ClosePicker(); return true; }
        if (Viewer != null) { CloseViewer(); return true; }
        if (ShowLogs) { CloseLogs(); return true; }

        if (ProjectDialogOpen)
        {
            if (ProjectDialogCancelHandler != null) ProjectDialogCancelHandler();
            else CloseProjectDialog();
            return true;
        }

        if (ShowSettings)
        {
            if (IsNarrow && SettingsSection != null) SetSettingsSection(null); // section -> section list
            else CloseSettings();                                               // list -> chat
            return true;
        }

        if (SearchOpen) { CloseSearch(); return true; }

        if (includeSidebar && IsNarrow && SidebarOpen == true) { CloseSidebar(); return true; }
        return false;
    }

    public void SetNotice(string? text) { Notice = text; Notify(); }
    public void ClearNotice() => SetNotice(null);

    public void SetRtl(bool rtl)
    {
        IsRtl = rtl;
        Preferences.Default.Set("rtl", rtl);
        Notify();
    }

    // ------------------------------------------------------------ first-run language

    public bool NeedsLanguagePick { get; private set; }

    public void ChooseLanguage(string lang)
    {
        SetLanguage(lang);
        Preferences.Default.Set("lang_chosen", true);
        NeedsLanguagePick = false;
        Notify();
    }

    // ------------------------------------------------------------ user presets (saved API templates)

    public List<ProviderConfig> UserPresets { get; private set; } = new();

    /// <summary>Saves the API settings (without the key) as a reusable template under the given name.</summary>
    public async Task SaveUserPresetAsync(ProviderConfig cfg, string name)
    {
        var copy = cfg.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.ApiKey = "";
        copy.Name = name.Trim();
        UserPresets.RemoveAll(p => p.Name.Equals(copy.Name, StringComparison.OrdinalIgnoreCase));
        UserPresets.Add(copy);
        UserPresets = UserPresets.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        await _storage.SaveUserPresetsAsync(UserPresets);
        Notify();
    }

    public async Task DeleteUserPresetAsync(string name)
    {
        UserPresets.RemoveAll(p => p.Name == name);
        await _storage.SaveUserPresetsAsync(UserPresets);
        Notify();
    }

    // ------------------------------------------------------------ slash shortcuts

    public List<Shortcut> Shortcuts { get; private set; } = new();
    public string ShortcutsJson { get; private set; } = "";

    /// <summary>Saves the shortcuts JSON. Returns an error text, or null on success.</summary>
    public string? SetShortcutsJson(string json)
    {
        var list = ShortcutHelper.Parse(json, out var error);
        if (error != null) return error;
        Shortcuts = list;
        ShortcutsJson = json ?? "";
        Preferences.Default.Set("shortcuts_json", ShortcutsJson);
        Notify();
        return null;
    }

    /// <summary>Replaces the whole library with this list (names must be unique and without spaces).</summary>
    public string? SaveShortcutList(IEnumerable<Shortcut> list) => SetShortcutsJson(ShortcutHelper.ToJson(list));

    public bool PromptsOpen { get; private set; }
    public void OpenPrompts() { PromptsOpen = true; if (IsNarrow) SidebarOpen = false; Notify(); }
    public void ClosePrompts() { PromptsOpen = false; Notify(); }

    /// <summary>Text the chat screen should put into the message box (consumed once by ChatApp).</summary>
    public string? PendingComposerText { get; private set; }
    public void UsePrompt(Shortcut sc)
    {
        PendingComposerText = "/" + sc.Name + " ";
        PromptsOpen = false;
        Notify();
    }
    public string? TakeComposerText() { var t = PendingComposerText; PendingComposerText = null; return t; }

    public void SetSystemPrompt(string text)
    {
        SystemPrompt = text;
        Preferences.Default.Set("system_prompt", text);
    }

    // ------------------------------------------------------------ provider selection

    public void SelectProvider(string? id)
    {
        var p = Providers.FirstOrDefault(x => x.Id == id);
        if (p == null) return;
        CurrentProviderId = p.Id;
        CurrentModel = PickModel(p);
        PersistSelection();
        Notify();
    }

    public void SelectModel(string? model)
    {
        CurrentModel = model ?? "";
        if (CurrentProviderId != null && !string.IsNullOrWhiteSpace(CurrentModel))
        {
            _modelByProvider[CurrentProviderId] = CurrentModel;
            SaveModelMap();
        }
        PersistSelection();
        Notify();
    }

    void PersistSelection()
    {
        ModelFavs.Touch(CurrentProviderId, CurrentModel);
        SaveModelFav();
        Preferences.Default.Set("provider", CurrentProviderId ?? "");
        Preferences.Default.Set("model", CurrentModel);
        if (Active != null)
        {
            Active.ProviderId = CurrentProviderId;
            Active.Model = CurrentModel;
            _ = _storage.SaveConversationsAsync(Conversations);
        }
    }

    // ------------------------------------------------------------ provider CRUD

    public async Task SaveProviderAsync(ProviderConfig cfg)
    {
        var copy = cfg.Clone();
        var idx = Providers.FindIndex(p => p.Id == copy.Id);
        if (idx >= 0) Providers[idx] = copy;
        else Providers.Add(copy);

        if (CurrentProvider == null)
        {
            CurrentProviderId = copy.Id;
            CurrentModel = FirstModel(copy);
        }
        else if (CurrentProviderId == copy.Id && string.IsNullOrWhiteSpace(CurrentModel))
        {
            CurrentModel = FirstModel(copy);
        }

        PersistSelection();
        Notify();
        await _storage.SaveProvidersAsync(Providers);
    }

    public async Task DeleteProviderAsync(string id)
    {
        Providers.RemoveAll(p => p.Id == id);
        _storage.DeleteSecret(id);
        if (_modelByProvider.Remove(id)) SaveModelMap();
        ModelFavs.DropProvider(id);
        SaveModelFav();

        if (CurrentProviderId == id)
        {
            var next = Providers.FirstOrDefault();
            CurrentProviderId = next?.Id;
            CurrentModel = PickModel(next);
            PersistSelection();
        }

        Notify();
        await _storage.SaveProvidersAsync(Providers);
    }

    public async Task<List<string>> FetchModelsAsync(ProviderConfig cfg, CancellationToken ct)
    {
        try
        {
            var provider = _factory.Create(cfg.Type);
            if (provider is ConnectorProvider cp)
            {
                try
                {
                    var lists = await cp.ListOptionListsAsync(cfg, ct);
                    foreach (var (k, v) in lists) cfg.ConnectorOptions[k] = v;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { _log.Error($"Fetching option lists from {cfg.Name} failed", ex); }
            }
            var list = await provider.ListModelsAsync(cfg, ct);
            _log.Info($"Fetched {list.Count} models from {cfg.Name}");
            return list;
        }
        catch (Exception ex)
        {
            _log.Error($"Fetching models from {cfg.Name} failed", ex);
            throw;
        }
    }

    // ------------------------------------------------------------ conversations

    public void NewChat()
    {
        Stop();
        SearchOpen = false;
        Active = null;
        DraftProjectId = null;
        DraftPersonaId = null;
        _draftApi = new(); _draftApiFor = "";
        _draftTemplate = null;
        _draftAgent = false;
        _draftAgentId = null;
        if (IsNarrow) SidebarOpen = false;
        Notify();
    }

    public void OpenConversation(Conversation c)
    {
        Stop();
        SearchOpen = false;
        Active = c;

        var provider = Providers.FirstOrDefault(p => p.Id == c.ProviderId);
        if (provider != null)
        {
            CurrentProviderId = provider.Id;
            CurrentModel = string.IsNullOrWhiteSpace(c.Model) ? FirstModel(provider) : c.Model;
            Preferences.Default.Set("provider", CurrentProviderId);
            Preferences.Default.Set("model", CurrentModel);
        }

        if (IsNarrow) SidebarOpen = false;
        Notify();
    }

    /// <summary>Every attachment in these messages, including edited versions and their tails.</summary>
    static IEnumerable<Attachment> AllAttachments(IEnumerable<ChatMessage> messages)
    {
        foreach (var m in messages)
        {
            foreach (var a in m.Attachments) yield return a;
            if (m.Versions == null) continue;
            foreach (var v in m.Versions)
            {
                foreach (var a in v.Attachments) yield return a;
                foreach (var a in AllAttachments(v.Tail)) yield return a;
            }
        }
    }

    // ------------------------------------------------------------ editing messages (versions)

    void SnapshotCurrent(ChatMessage msg, List<ChatMessage> tail)
    {
        msg.Versions ??= new List<MessageVersion>();
        if (msg.Versions.Count == 0) msg.Versions.Add(new MessageVersion());
        if (msg.VersionIndex >= msg.Versions.Count) msg.VersionIndex = msg.Versions.Count - 1;

        var slot = msg.Versions[msg.VersionIndex];
        slot.Content = msg.Content;
        slot.Attachments = msg.Attachments.ToList();
        slot.Tail = tail;
    }

    static void ClearActiveSlot(ChatMessage msg)
    {
        msg.Versions![msg.VersionIndex] = new MessageVersion();
    }

    /// <summary>Edits a user message: the old text and everything after it is kept as an earlier version.</summary>
    public async Task EditAndResendAsync(ChatMessage msg, string newText)
    {
        newText = (newText ?? string.Empty).Trim();
        if (IsStreaming || Active == null || msg.Role != "user") return;
        if (newText.Length == 0 && msg.Attachments.Count == 0) return;

        var err = ValidateSend();
        if (err != null) { SetNotice(err); return; }

        var conv = Active;
        var idx = conv.Messages.IndexOf(msg);
        if (idx < 0) return;

        InvalidateSummary(conv, idx);
        var tail = conv.Messages.Skip(idx + 1).ToList();
        SnapshotCurrent(msg, tail);
        conv.Messages.RemoveRange(idx + 1, conv.Messages.Count - idx - 1);

        msg.Versions!.Add(new MessageVersion());
        msg.VersionIndex = msg.Versions.Count - 1;
        msg.Content = newText;

        var provider = CurrentProvider!;
        conv.ProviderId = provider.Id;
        conv.Model = CurrentModel;
        Notice = null;

        var reply = new ChatMessage { Role = "assistant", Model = ReplyLabel(provider, CurrentModel) };
        conv.Messages.Add(reply);
        await RunTurnAsync(conv, reply, provider, CurrentModel);
    }

    /// <summary>Shows the previous (delta = -1) or next (delta = +1) version of an edited message.</summary>
    public async Task SwitchVersionAsync(ChatMessage msg, int delta)
    {
        if (IsStreaming || Active == null || msg.Versions == null) return;

        var conv = Active;
        var idx = conv.Messages.IndexOf(msg);
        if (idx < 0) return;

        var target = Math.Clamp(msg.VersionIndex + delta, 0, msg.Versions.Count - 1);
        if (target == msg.VersionIndex) return;

        InvalidateSummary(conv, idx);
        SnapshotCurrent(msg, conv.Messages.Skip(idx + 1).ToList());
        conv.Messages.RemoveRange(idx + 1, conv.Messages.Count - idx - 1);

        var v = msg.Versions[target];
        msg.VersionIndex = target;
        msg.Content = v.Content;
        msg.Attachments = v.Attachments.ToList();
        conv.Messages.AddRange(v.Tail);
        ClearActiveSlot(msg);

        Notify();
        await _storage.SaveConversationsAsync(Conversations);
    }

    public async Task TogglePinAsync(Conversation c)
    {
        c.Pinned = !c.Pinned;
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
    }

    public async Task RenameConversationAsync(Conversation c, string title)
    {
        title = (title ?? string.Empty).Trim();
        if (title.Length == 0 || title == c.Title) return;
        c.Title = title.Length > 80 ? title[..80] : title;
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
    }

    public async Task DeleteConversationAsync(Conversation c)
    {
        if (Active == c) { Stop(); Active = null; }
        Conversations.Remove(c);
        RecordDeleted("chat", c.Id);
        _storage.DeleteAttachments(AllAttachments(c.Messages).ToList());
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
        ScheduleSync();
    }

    public async Task ClearAllConversationsAsync()
    {
        Stop();
        Active = null;
        _storage.DeleteAttachments(AllAttachments(Conversations.SelectMany(c => c.Messages)).ToList());
        _storage.DeleteAttachments(Pending);
        Pending.Clear();
        foreach (var c in Conversations) RecordDeleted("chat", c.Id);
        Conversations.Clear();
        Notify();
        await _storage.SaveConversationsAsync(Conversations);
        ScheduleSync();
    }

    // ------------------------------------------------------------ sending

    /// <summary>Caption of an assistant reply; model-less (generator) providers show only the provider name.</summary>
    public static string ReplyLabel(ProviderConfig provider, string? model)
        => string.IsNullOrWhiteSpace(model) ? provider.Name : $"{provider.Name} · {model}";

    public string? ValidateSend()
    {
        if (CurrentProvider == null) return L["ابتدا از بخش تنظیمات یک API اضافه کنید."];
        if (string.IsNullOrWhiteSpace(CurrentModel) && !CurrentProvider.IsGenerator) return L["یک مدل انتخاب کنید (یا نام مدل را در تنظیمات وارد کنید)."];
        return null;
    }

    public async Task SendAsync(string text)
    {
        text = ShortcutHelper.Expand(text.Trim(), Shortcuts);
        if (IsStreaming || (text.Length == 0 && Pending.Count == 0)) return;

        var err = ValidateSend();
        if (err != null) { SetNotice(err); return; }

        StopSpeak();
        var provider = CurrentProvider!;
        Notice = null;

        var attachments = Pending.ToList();
        Pending.Clear();

        if (Active == null)
        {
            Active = new Conversation
            {
                Title = MakeTitle(text.Length > 0 ? text : attachments[0].Name),
                ProjectId = DraftProjectId,
                PersonaId = DraftPersonaId
            };
            DraftProjectId = null;
            DraftPersonaId = null;
            ApplyTemplateDraft(Active);
            Active.ArenaProviderId = _draftArenaProvider;
            Active.ArenaModel = _draftArenaModel;
            AdoptDraftApi(Active, provider);
            _draftArenaProvider = null; _draftArenaModel = "";
            Conversations.Insert(0, Active);
        }

        var conv = Active;
        conv.ProviderId = provider.Id;
        conv.Model = CurrentModel;
        conv.Messages.Add(new ChatMessage { Role = "user", Content = text, Attachments = attachments });

        var reply = new ChatMessage { Role = "assistant", Model = ReplyLabel(provider, CurrentModel) };
        conv.Messages.Add(reply);

        await RunTurnAsync(conv, reply, provider, CurrentModel);
    }

    public async Task RegenerateAsync()
    {
        if (IsStreaming || Active == null) return;

        var err = ValidateSend();
        if (err != null) { SetNotice(err); return; }

        var conv = Active;
        if (conv.Messages.Count == 0 || conv.Messages[^1].Role != "assistant") return;
        conv.Messages.RemoveAt(conv.Messages.Count - 1);
        if (conv.Messages.Count == 0 || conv.Messages[^1].Role != "user") return;

        var provider = CurrentProvider!;
        conv.ProviderId = provider.Id;
        conv.Model = CurrentModel;

        var reply = new ChatMessage { Role = "assistant", Model = ReplyLabel(provider, CurrentModel) };
        conv.Messages.Add(reply);
        Notice = null;

        await RunTurnAsync(conv, reply, provider, CurrentModel);
    }

    /// <summary>Progress line of a running async job (e.g. "running · 42% · 0:35"), shown in the waiting bubble.</summary>
    public string? GenStatus { get; private set; }

    public void Stop() { _cts?.Cancel(); _pairCts?.Cancel(); StopSpeak(); }

    static bool LooksLikeImageRejection(string error)
    {
        var e = error.ToLowerInvariant();
        return e.Contains("image") || e.Contains("vision") || e.Contains("multimodal") || e.Contains("multi-modal") ||
               e.Contains("modalit") || e.Contains("visual");
    }

    /// <summary>Stops sending the images of this chat (and its project) after the model refused them.</summary>
    async Task<bool> ExcludeImagesAsync(List<ChatMessage> history, Project? project)
    {
        var any = false;
        foreach (var a in history.SelectMany(m => m.Attachments).Where(a => a.Kind == "image" && !a.Excluded))
        { a.Excluded = true; any = true; }

        // versions of edited messages keep their own snapshots; leave those alone (they are not sent)
        if (project != null)
        {
            var changed = false;
            foreach (var a in project.Files.Where(a => a.Kind == "image" && !a.Excluded)) { a.Excluded = true; changed = true; }
            if (changed) { any = true; await _storage.SaveProjectsAsync(Projects); }
        }
        if (any) _log.Warn("Model rejected images; image attachments are excluded from now on.");
        return any;
    }

    async Task RunAsync(Conversation conv, ChatMessage reply, ProviderConfig provider, string model)
    {
        IsStreaming = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Notify();

        var history = conv.Messages.TakeWhile(m => !ReferenceEquals(m, reply)).ToList();
        var impl = _factory.Create(provider.Type);

        // project: extra instructions go to the system prompt, reference files go in front of the first message
        var project = ProjectOf(conv);
        var fileCount = history.Sum(m => m.Attachments.Count);
        _log.Info($"Request: {provider.Name} ({provider.Type}) / {model}, {history.Count} messages, {fileCount} attachments" +
                  (project != null ? $", project '{project.Name}'" : ""));
        var system = BuildSystem(provider, project, conv, model);

        // long chats: the older messages are replaced by a summary (a failure only means "send everything")
        InvalidateSummary(conv, history.Count);
        if (SummaryOpts.Enabled && !provider.IsGenerator)
        {
            try
            {
                GenStatus = L["📝 در حال خلاصه‌سازی گفتگو…"];
                Notify();
                await SummarizeAsync(conv, history, false, provider, model, ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log.Warn("Summary failed: " + ex.Message); }
            finally { GenStatus = null; }
        }
        var summaryOffset = 0;
        if (conv.SummaryUpTo > 0 && !string.IsNullOrWhiteSpace(conv.Summary) && conv.SummaryUpTo <= history.Count)
        {
            summaryOffset = conv.SummaryUpTo;
            history = history.Skip(conv.SummaryUpTo).ToList();
            system = string.Join("\n\n", new[] { system, SummaryHelper.SystemNote(conv.Summary) }.Where(x => !string.IsNullOrWhiteSpace(x)));
        }
        var windowed = ApplyWindow(conv, history, summaryOffset, true);
        history = windowed.History;
        if (windowed.Omitted > 0) system = string.Join("\n\n", new[] { system, ContextTrim.OmittedNote(summaryOffset + windowed.Omitted) }.Where(x => !string.IsNullOrWhiteSpace(x)));

        provider = WithGen(provider, conv);
        var kbToolHits = new List<KnowledgeHit>();
        _toolAllowAll = false;
        reply.Tools = null;
        reply.Plan = null;
        system = await PrepareToolsAsync(conv, provider, project, system, kbToolHits, ct, r => AddToolRecord(reply, r), reply);
        var keep = ToolHistory.Apply(history, ToolOpts, reply.Model, t => ToolMarks.Strip(MarkdownRenderer.StripThink(t)));
        history = ApplyLateTrim(keep.History);
        if (keep.Note.Length > 0) system = string.Join("\n\n", new[] { system, keep.Note }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (project is { Files.Count: > 0 })
            history.Insert(0, new ChatMessage
            {
                Role = "user",
                Content = "(Reference files of this project)",
                Attachments = project.Files
            });

        List<SearchResult>? found = null;
        var stopped = false;
        try
        {
            if (WebSearchOn && !provider.IsGenerator &&
                history.LastOrDefault(m => m.Role == "user")?.Content?.Trim() is { Length: > 0 } query)
            {
                GenStatus = L["🔎 در حال جستجو در وب..."];
                Notify();
                try
                {
                    using var sc = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    sc.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(SearchOpts.TimeoutSec, 5, 120) + (SearchOpts.PageCount > 0 ? Math.Clamp(SearchOpts.PageTimeoutSec, 3, 60) + 5 : 0)));
                    var q = query;
                    if (SearchOpts.QueryMode == "ai")
                        q = await BuildSearchQueryAsync(impl, provider, model, history, query, ct);
                    found = await Search.SearchAsync(SearchEngine, q, SearchKey, SearchBaseUrl, SearchOpts, sc.Token);
                    if (found.Count > 0 && SearchOpts.PageCount > 0)
                    {
                        GenStatus = L["📄 در حال خواندن صفحه‌ها..."];
                        Notify();
                        found = await Search.ReadPagesAsync(found, SearchOpts, sc.Token);
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    SetNotice(L["جستجوی وب ناموفق بود: "] + "timeout");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.Warn("Web search failed: " + ex.Message);
                    SetNotice(L["جستجوی وب ناموفق بود: "] + ex.Message);
                }
                GenStatus = null;
                if (found is { Count: > 0 })
                    system = string.Join("\n\n", new[] { system, WebSearchService.BuildContext(found, DateTime.Now, SearchOpts.PromptTemplate) }.Where(x => !string.IsNullOrWhiteSpace(x)));
            }

            // project knowledge: the best passages of the project's documents go with the question
            List<KnowledgeHit>? kbHits = null;
            var kbDocs = project != null && await HasKnowledgeAsync(project);
            if (project != null && !provider.IsGenerator && project.Knowledge.Mode != "off" && (kbDocs || project.Knowledge.IncludeChats))
            {
                if (project.Knowledge.Mode == "auto" &&
                    history.LastOrDefault(m => m.Role == "user")?.Content?.Trim() is { Length: > 0 } kq)
                {
                    GenStatus = L["📚 در حال جستجو در اسناد پروژه..."];
                    Notify();
                    try
                    {
                        var prev = history.Where(m => m.Role == "user").Reverse().Skip(1).FirstOrDefault()?.Content;
                        var qtext = kq.Length < 40 && !string.IsNullOrWhiteSpace(prev) ? prev.Trim() + "\n" + kq : kq;
                        kbHits = kbDocs ? await SearchKnowledgeAsync(project, qtext, project.Knowledge.TopK, ct) : new List<KnowledgeHit>();
                        if (project.Knowledge.IncludeChats)
                            kbHits.AddRange(SearchChats(project, conv, qtext, Math.Max(2, project.Knowledge.TopK / 2)));
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _log.Warn("Knowledge search failed: " + ex.Message);
                        SetNotice(L["جستجو در اسناد پروژه ناموفق بود: "] + ex.Message);
                    }
                    GenStatus = null;
                    if (kbHits is { Count: > 0 })
                        system = string.Join("\n\n", new[] { system, KnowledgePrompt.Context(kbHits, project.Knowledge.MaxContextChars) }.Where(x => !string.IsNullOrWhiteSpace(x)));
                }
            }

            // images generated by the model are stored as attachments of the reply
            async Task OnImage(string rawMime, byte[] data)
            {
                var (mime, meta) = MimeMeta.Split(rawMime);
                var n = reply.Attachments.Count + 1;
                var kind = mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "image"
                    : mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? "video"
                    : mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? "audio" : "file";
                var att = await _storage.SaveAttachmentAsync(
                    $"{kind}-{n}{(meta.TryGetValue("ext", out var gx) ? "." + gx : FileExportService.ExtensionFromMime(mime))}", mime, kind, data);
                if (meta.TryGetValue("seed", out var sd)) att.Seed = sd;
                reply.Attachments.Add(att);
                Notify();
            }

            await foreach (var chunk in impl.StreamAsync(provider, model, history, system, OnImage, ct))
            {
                if (chunk.StartsWith(ProviderStatus.Prefix, StringComparison.Ordinal))
                {
                    GenStatus = chunk[ProviderStatus.Prefix.Length..];
                    Notify();
                    continue;
                }
                reply.Content += chunk;

                // throttle UI updates to ~20/s
                if ((DateTime.UtcNow - _lastNotify).TotalMilliseconds > 50)
                {
                    _lastNotify = DateTime.UtcNow;
                    Notify();
                }
            }

            if (found is { Count: > 0 } && SearchOpts.ShowSources && !string.IsNullOrEmpty(reply.Content))
                reply.Content += WebSearchService.SourcesMarkdown(found, L["منابع"]);
            var kbShown = kbHits is { Count: > 0 } ? kbHits : kbToolHits.Count > 0 ? kbToolHits : null;
            if (kbShown != null && project!.Knowledge.ShowSources && !string.IsNullOrEmpty(reply.Content))
                reply.Content += KnowledgePrompt.SourcesMarkdown(kbShown, L["منابع اسناد پروژه"]);
        }
        catch (OperationCanceledException)
        {
            stopped = true; // user pressed stop
        }
        catch (Exception ex)
        {
            reply.ErrorText = ProviderHttp.Describe(ex);
            if (!provider.IsGenerator && LooksLikeImageRejection(reply.ErrorText) && await ExcludeImagesAsync(history, project))
                reply.ErrorText += "\n\n" + L["این مدل عکس را پشتیبانی نمی‌کند. عکس‌ها از ادامه‌ی گفتگو کنار گذاشته شدند؛ می‌توانید پیام متنی بفرستید یا مدل دیگری را انتخاب کنید."];
            _log.Error($"Request to {provider.Name} ({provider.Type}) / {model} failed", ex);
        }
        finally
        {
            IsStreaming = false;
            GenStatus = null;
            _cts?.Dispose();
            _cts = null;

            if (string.IsNullOrEmpty(reply.Content) && reply.ErrorText == null && reply.Attachments.Count == 0)
            {
                if (stopped && string.IsNullOrEmpty(reply.Pair?.Content)) conv.Messages.Remove(reply); // stopped before any text arrived -> drop the empty bubble
                else
                {
                    // the server answered but sent no text: say so instead of hiding the bubble
                    reply.ErrorText = L["مدل پاسخ خالی برگرداند. اگر مدل «تفکری» است، حداکثر طول پاسخ یا طول context مدل را بیشتر کنید؛ جزئیات در لاگ‌ها است."];
                    _log.Warn($"Empty answer from {provider.Name} / {model}");
                }
            }

            conv.Updated = DateTime.UtcNow;
            ScheduleSync();
            if (Conversations.Remove(conv)) Conversations.Insert(0, conv);

            Notify();
            await _storage.SaveConversationsAsync(Conversations);
        }
    }

    static void AddToolRecord(ChatMessage m, ToolRecord r)
    {
        m.Tools ??= new List<ToolRecord>();
        if (m.Tools.Count < ToolHistory.MaxRecordsPerMessage) m.Tools.Add(r);
    }

    /// <summary>Gives the (already copied) provider its tools for this chat and returns the system prompt with the tool notes added.</summary>
    /// <summary>Tools the model loaded in a chat (kept until the app closes, so they stay available in the next messages).</summary>
    readonly Dictionary<string, HashSet<string>> _loadedTools = new();

    async Task<string> PrepareToolsAsync(Conversation conv, ProviderConfig provider, Project? project, string system, List<KnowledgeHit> kbToolHits, CancellationToken ct, Action<ToolRecord>? onRecord = null, ChatMessage? agentTarget = null)
    {
        var agent = conv.Agent && agentTarget != null;
        if (ToolsApply(provider, PersonaOf(conv), agent ? true : conv.Tools))
        {
            provider.Tools = BuiltInTools.Build(ToolOpts, Search, SearchEngine, SearchKey, SearchBaseUrl, SearchOpts, null, MemoryTools(conv));
            provider.Tools.Approve = (tool, args) => ApproveToolAsync(tool, args, ct);
            provider.Tools.Log = m => _log.Warn(m);
            if (onRecord != null && ToolOpts.KeepInHistory)
                provider.Tools.Record = (n, a, r) => onRecord(ToolHistory.MakeRecord(n, a, r));
            if (ToolOpts.McpEnabled && McpServers.Count > 0)
                provider.Tools.Tools.AddRange(await BuildMcpToolsAsync(ct));
            if (ToolOpts.CustomEnabled && CustomTools.Count > 0)
                provider.Tools.Tools.AddRange(CustomToolBuilder.BuildAll(CustomTools, ToolOpts.Code, _http, provider.Tools.Tools.Select(x => x.Name).ToHashSet()));
            if (project != null && project.Knowledge.Mode == "tool" && await HasKnowledgeAsync(project))
                provider.Tools.Tools.Add(KnowledgeTool(project, kbToolHits));
            if (project != null && project.Knowledge.ChatTools)
                provider.Tools.Tools.AddRange(ChatTools(project, conv, kbToolHits));
            if (ToolOpts.AllChats)
                provider.Tools.Tools.AddRange(AllChatTools(conv, kbToolHits));
            if (project != null && project.Knowledge.FolderTools)
            {
                var ft = FolderTools(project).ToList();
                if (ft.Count > 0)
                {
                    provider.Tools.Tools.AddRange(ft);
                    system = string.Join("\n\n", new[] { system, "The project has a folder of documents. Read its files only with list_project_folder / read_project_file; do not use code execution to reach files outside of what the user asked." }.Where(x => !string.IsNullOrWhiteSpace(x)));
                }
            }
            var profile = agent ? AgentProfileOf(conv) : null;
            if (profile?.ToolGroups != null)
                provider.Tools.Tools.RemoveAll(t => !AgentProfiles.Allows(profile, t.Name, t.Source, t.Label));
            if (agent && provider.Tools.Tools.Count > 0)
            {
                provider.Tools.Tools.Add(PlanTool(conv, agentTarget!));
                provider.Tools.MaxRounds = Math.Max(provider.Tools.MaxRounds, AgentProfiles.EffectiveRounds(profile, ToolOpts.AgentRounds));
                var lastPlan = conv.Messages.TakeWhile(m => !ReferenceEquals(m, agentTarget)).LastOrDefault(m => m.Role == "assistant" && m.Plan != null)?.Plan;
                system = string.Join("\n\n", new[] { system, AgentPlan.SystemNote(lastPlan, ToolOpts.AgentPrompt), AgentProfiles.SystemText(profile) }.Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            if (ToolOpts.LazyLoad && provider.Tools.Tools.Count > 0)
            {
                if (!_loadedTools.TryGetValue(conv.Id, out var loadedNames)) _loadedTools[conv.Id] = loadedNames = new HashSet<string>();
                provider.Tools.OnLoaded = n => loadedNames.Add(n);
                var lazyNote = LazyTools.Apply(provider.Tools, loadedNames, ToolOpts.LazyMin);
                if (lazyNote.Length > 0) system = string.Join("\n\n", new[] { system, lazyNote }.Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            if (provider.Tools.Tools.Count == 0) provider.Tools = null;
            else if (!string.IsNullOrWhiteSpace(ToolOpts.ExtraPrompt))
                system = string.Join("\n\n", new[] { system, ToolOpts.ExtraPrompt }.Where(x => !string.IsNullOrWhiteSpace(x)));
        }
        return system;
    }

    string MakeTitle(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? DefaultTitle;
        return line.Length > 40 ? line[..40] + "…" : line;
    }
}
