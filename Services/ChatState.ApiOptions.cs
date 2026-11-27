using AiChat.Models;

namespace AiChat.Services;

/// <summary>Chat panel for the settings of a custom connector (mode, size, voice ...): changes apply to this chat, "save as default" writes them to the API.</summary>
public partial class ChatState
{
    Dictionary<string, string> _draftApi = new();
    string _draftApiFor = "";

    public bool ApiPanelOpen { get; private set; }
    public bool ApiBusy { get; private set; }
    public string? ApiError { get; private set; }

    ProviderConfig? ApiProvider => CurrentProvider is { Type: ProviderType.Custom } p ? p : null;

    /// <summary>The panel button is shown when the current API is a connector with at least one visible input.</summary>
    public bool ApiPanelAvailable => ApiProvider is { } p && ConnectorSpec.Inputs(p.ConnectorJson, ApiValues(p)).Any(i => !i.Hidden);

    /// <summary>The chat's own values for this API (the open chat, or the draft of a new one).</summary>
    Dictionary<string, string>? OverrideStore(ProviderConfig p, bool create)
    {
        if (Active != null)
        {
            if (Active.ApiOptionsFor != p.Id)
            {
                if (!create) return null;
                Active.ApiOptions = new();
                Active.ApiOptionsFor = p.Id;
            }
            return Active.ApiOptions ??= new();
        }
        if (_draftApiFor != p.Id)
        {
            if (!create) return null;
            _draftApi = new();
            _draftApiFor = p.Id;
        }
        return _draftApi;
    }

    /// <summary>The API's values with this chat's changes on top.</summary>
    public Dictionary<string, string> ApiValues(ProviderConfig p) => ApiOptions.Merge(p.ConnectorInputs, OverrideStore(p, false));

    public List<ConnInput> ApiInputs() => ApiProvider is { } p ? ConnectorSpec.Inputs(p.ConnectorJson, ApiValues(p)) : new();

    public string ApiValue(ConnInput i) => ApiProvider is { } p && ApiValues(p).TryGetValue(i.Id, out var v) ? v : i.Default;

    public List<string> ApiOptionList(string id) =>
        ApiProvider is { } p && p.ConnectorOptions.TryGetValue(id, out var l) ? l : new();

    /// <summary>True when this chat changed something compared with the API's saved values.</summary>
    public bool ApiChanged => ApiProvider is { } p && OverrideStore(p, false) is { Count: > 0 } o && o.Any(kv => !(p.ConnectorInputs.TryGetValue(kv.Key, out var b) && b == kv.Value));

    /// <summary>The provider as it is used in a chat: with the chat's own connector values.</summary>
    ProviderConfig Effective(ProviderConfig p, Conversation? conv)
    {
        if (p.Type != ProviderType.Custom || conv?.ApiOptions is not { Count: > 0 } o || conv.ApiOptionsFor != p.Id) return p;
        var c = p.Clone();
        c.ConnectorInputs = ApiOptions.Merge(p.ConnectorInputs, o);
        return c;
    }

    void AdoptDraftApi(Conversation c, ProviderConfig p)
    {
        if (_draftApiFor == p.Id && _draftApi.Count > 0)
        {
            c.ApiOptions = new Dictionary<string, string>(_draftApi);
            c.ApiOptionsFor = p.Id;
        }
        _draftApi = new();
        _draftApiFor = "";
    }

    void PersistApi()
    {
        if (Active != null) _ = _storage.SaveConversationsAsync(Conversations);
    }

    public void OpenApiPanel()
    {
        if (!ApiPanelAvailable) return;
        ApiPanelOpen = true;
        ApiError = null;
        PushBack(CloseApiPanel);
        Notify();
    }

    public void CloseApiPanel()
    {
        ApiPanelOpen = false;
        RemoveBack(CloseApiPanel);
        Notify();
    }

    public async Task SetApiOptionAsync(string id, string value)
    {
        if (ApiProvider is not { } p) return;
        var root = ConnectorSpec.TryParse(p.ConnectorJson, out _);
        var oldMode = ConnectorSpec.ChosenMode(root, ApiValues(p));
        OverrideStore(p, true)![id] = value;
        PersistApi();
        Notify();
        if (id == "mode" && root != null && oldMode != value)
        {
            var oldModels = ConnectorSpec.Resolve(root, new Dictionary<string, string> { ["mode"] = oldMode ?? "" })["models"]?.ToJsonString();
            var newModels = ConnectorSpec.Resolve(root, new Dictionary<string, string> { ["mode"] = value })["models"]?.ToJsonString();
            var newHasLists = ConnectorSpec.Inputs(p.ConnectorJson, new Dictionary<string, string> { ["mode"] = value }).Any(i => i.Dynamic);
            if (oldModels != newModels || newHasLists) await RefreshApiListsAsync();
        }
    }

    /// <summary>Fetches the model list (and server-filled lists such as voices) of the chat's current mode.</summary>
    public async Task RefreshApiListsAsync()
    {
        if (ApiProvider is not { } p || ApiBusy) return;
        ApiBusy = true;
        ApiError = null;
        Notify();
        try
        {
            var cfg = p.Clone();
            cfg.ConnectorInputs = ApiValues(p);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var list = await FetchModelsAsync(cfg, cts.Token);
            foreach (var (k, v) in cfg.ConnectorOptions) p.ConnectorOptions[k] = v;
            p.Models = list;
            p.ModelsMode = ConnectorSpec.ChosenMode(ConnectorSpec.TryParse(p.ConnectorJson, out _), cfg.ConnectorInputs) ?? "";
            p.DefaultModel = list.FirstOrDefault() ?? "";
            CurrentModel = p.DefaultModel;
            // a stored value that the fetched list does not contain (a voice of another account...) follows the list
            foreach (var inp in ConnectorSpec.Inputs(p.ConnectorJson, cfg.ConnectorInputs).Where(i => i.Dynamic))
                if (p.ConnectorOptions.TryGetValue(inp.Id, out var opts) && opts.Count > 0 &&
                    !opts.Select(o => ConnectorSpec.SplitOption(o).Value).Contains(cfg.ConnectorInputs.GetValueOrDefault(inp.Id, inp.Default)))
                    OverrideStore(p, true)![inp.Id] = ConnectorSpec.SplitOption(opts[0]).Value;
            PersistSelection();
            await _storage.SaveProvidersAsync(Providers);
            PersistApi();
        }
        catch (Exception ex)
        {
            ApiError = ProviderHttp.Describe(ex);
            p.Models = new();
            p.DefaultModel = "";
            CurrentModel = "";
            PersistSelection();
        }
        finally
        {
            ApiBusy = false;
            Notify();
        }
    }

    /// <summary>Writes this chat's values into the API itself (they become the default of every chat).</summary>
    public async Task SaveApiAsDefaultAsync()
    {
        if (ApiProvider is not { } p) return;
        p.ConnectorInputs = ApiValues(p);
        if (OverrideStore(p, false) is { } o) o.Clear();
        PersistApi();
        await _storage.SaveProvidersAsync(Providers);
        ShowToast(L["به‌عنوان پیش‌فرض این API ذخیره شد ✓"]);
        Notify();
    }

    /// <summary>Back to the API's saved values for this chat.</summary>
    public async Task ResetApiOptionsAsync()
    {
        if (ApiProvider is not { } p) return;
        var root = ConnectorSpec.TryParse(p.ConnectorJson, out _);
        var before = ConnectorSpec.ChosenMode(root, ApiValues(p));
        if (OverrideStore(p, false) is { } o) o.Clear();
        PersistApi();
        Notify();
        if (ConnectorSpec.ChosenMode(root, p.ConnectorInputs) != before) await RefreshApiListsAsync();
    }

    // ------------------------------------------------------------ saved combinations

    public IReadOnlyList<ApiPreset> ApiPresetList => ApiProvider?.ApiPresets ?? new List<ApiPreset>();

    public async Task SaveApiPresetAsync(string name)
    {
        name = name.Trim();
        if (ApiProvider is not { } p || name.Length == 0) return;
        var values = ApiOptions.Snapshot(ConnectorSpec.Inputs(p.ConnectorJson, ApiValues(p)), ApiValues(p), includeSeed: false);
        p.ApiPresets.RemoveAll(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        p.ApiPresets.Add(new ApiPreset { Name = name, Values = values });
        await _storage.SaveProvidersAsync(Providers);
        ShowToast(L["ترکیب ذخیره شد ✓"]);
        Notify();
    }

    /// <summary>What a saved combination would contain right now, as a short label.</summary>
    public string ApiSummaryNow() =>
        ApiProvider is { } p ? ApiOptions.Summary(ConnectorSpec.Inputs(p.ConnectorJson, ApiValues(p)), ApiValues(p), 8) : "";

    public async Task DeleteApiPresetAsync(string name)
    {
        if (ApiProvider is not { } p) return;
        p.ApiPresets.RemoveAll(x => x.Name == name);
        await _storage.SaveProvidersAsync(Providers);
        Notify();
    }

    public Task ApplyApiPresetAsync(string name) =>
        ApiProvider?.ApiPresets.FirstOrDefault(x => x.Name == name) is { } pr ? ApplyApiValuesAsync(pr.Values) : Task.CompletedTask;

    /// <summary>Applies a set of connector values to this chat (a saved combination, or the settings of an earlier answer).</summary>
    async Task ApplyApiValuesAsync(IReadOnlyDictionary<string, string> values)
    {
        if (ApiProvider is not { } p) return;
        var root = ConnectorSpec.TryParse(p.ConnectorJson, out _);
        var before = ConnectorSpec.ChosenMode(root, ApiValues(p));
        var store = OverrideStore(p, true)!;
        foreach (var (k, v) in values) store[k] = v;
        PersistApi();
        Notify();
        if (ConnectorSpec.ChosenMode(root, ApiValues(p)) != before) await RefreshApiListsAsync();
    }

    /// <summary>Applies the settings an answer was made with ("again with the same settings").</summary>
    public async Task UseApiSnapshotAsync(ChatMessage m)
    {
        if (m.ApiSnapshot is not { Count: > 0 } snap) return;
        if (ApiProvider == null) { SetNotice(L["API فعلی یک اتصال‌دهندهٔ سفارشی نیست."]); return; }
        await ApplyApiValuesAsync(snap);
        ShowToast(L["تنظیمات این پاسخ اعمال شد ✓"]);
    }

    /// <summary>The label of the chip under an answer ("Image · 16:9 · 2K"); empty when the answer has no stored settings.</summary>
    public string ApiSnapshotLabel(ChatMessage m) =>
        m.ApiSnapshot is { Count: > 0 } snap && ApiProvider is { } p
            ? ApiOptions.Summary(ConnectorSpec.Inputs(p.ConnectorJson, snap), snap) : "";

    void StampApiSnapshot(ChatMessage reply, ProviderConfig effective)
    {
        if (effective.Type != ProviderType.Custom) return;
        var inputs = ConnectorSpec.Inputs(effective.ConnectorJson, effective.ConnectorInputs);
        if (inputs.Count == 0) return;
        reply.ApiSnapshot = ApiOptions.Snapshot(inputs, effective.ConnectorInputs);
    }
}
