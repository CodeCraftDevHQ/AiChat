using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;
using AiChat.Models;

namespace AiChat.Services;

/// <summary>Sync between devices: one encrypted file (chats + memory) on a WebDAV server, or exchanged by hand.</summary>
public partial class ChatState
{
    public string SyncUrl { get; private set; } = "";
    public string SyncUser { get; private set; } = "";
    public string SyncPassword { get; private set; } = "";
    public string SyncPassphrase { get; private set; } = "";
    public bool SyncAuto { get; private set; }
    public bool SyncBusy { get; private set; }
    public string? SyncStatus { get; private set; }
    public DateTime? SyncLast { get; private set; }

    readonly List<SyncTomb> _tombs = new();
    CancellationTokenSource? _syncDelay;

    public bool SyncConfigured => SyncPassphrase.Length > 0 && Uri.TryCreate(SyncUrl, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);

    async Task LoadSyncAsync()
    {
        SyncUrl = Preferences.Default.Get("sync_url", "");
        SyncUser = Preferences.Default.Get("sync_user", "");
        SyncAuto = Preferences.Default.Get("sync_auto", false);
        var ticks = Preferences.Default.Get("sync_last", 0L);
        SyncLast = ticks > 0 ? new DateTime(ticks, DateTimeKind.Utc) : null;
        SyncPassword = await _storage.LoadSyncSecretAsync("pass");
        SyncPassphrase = await _storage.LoadSyncSecretAsync("phrase");
        try
        {
            var json = Preferences.Default.Get("sync_tombs", "");
            if (!string.IsNullOrWhiteSpace(json)) _tombs.AddRange(JsonSerializer.Deserialize<List<SyncTomb>>(json) ?? new());
        }
        catch { }
    }

    public void SetSyncConfig(string url, string user, string password, string passphrase, bool auto)
    {
        SyncUrl = url.Trim();
        SyncUser = user.Trim();
        SyncPassword = password;
        SyncPassphrase = passphrase;
        SyncAuto = auto;
        Preferences.Default.Set("sync_url", SyncUrl);
        Preferences.Default.Set("sync_user", SyncUser);
        Preferences.Default.Set("sync_auto", auto);
        _ = _storage.SaveSyncSecretAsync("pass", password);
        _ = _storage.SaveSyncSecretAsync("phrase", passphrase);
        Notify();
    }

    void RecordDeleted(string kind, string id)
    {
        _tombs.RemoveAll(t => t.Kind == kind && t.Id == id);
        _tombs.Add(new SyncTomb { Kind = kind, Id = id, At = DateTime.UtcNow });
        if (_tombs.Count > 5000) _tombs.RemoveRange(0, _tombs.Count - 5000);
        try { Preferences.Default.Set("sync_tombs", JsonSerializer.Serialize(_tombs)); } catch { }
    }

    SyncPackage BuildSyncPackage() => new()
    {
        At = DateTime.UtcNow,
        Conversations = Conversations.ToList(),
        Memory = Memory.ToList(),
        Deleted = _tombs.ToList()
    };

    /// <summary>Puts the merged data in place of the local data.</summary>
    async Task ApplySyncAsync(SyncPackage merged)
    {
        var activeId = Active?.Id;
        Conversations = merged.Conversations.OrderByDescending(c => c.Updated).ToList();
        Memory = merged.Memory.ToList();
        Active = activeId == null ? null : Conversations.FirstOrDefault(c => c.Id == activeId);
        _tombs.Clear();
        _tombs.AddRange(merged.Deleted);
        try { Preferences.Default.Set("sync_tombs", JsonSerializer.Serialize(_tombs)); } catch { }
        await _storage.SaveConversationsAsync(Conversations);
        await _storage.SaveMemoryAsync(Memory);
        Notify();
    }

    HttpRequestMessage DavRequest(HttpMethod m)
    {
        var req = new HttpRequestMessage(m, SyncUrl);
        if (SyncUser.Length > 0)
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(SyncUser + ":" + SyncPassword)));
        return req;
    }

    /// <summary>Downloads the remote file, merges, saves locally and uploads when the server is behind.</summary>
    public async Task SyncNowAsync(bool silent = false)
    {
        if (SyncBusy) return;
        if (!SyncConfigured) { if (!silent) SyncStatus = L["ابتدا آدرس WebDAV و رمز همگام‌سازی را وارد کنید."]; Notify(); return; }
        if (IsStreaming) { if (!silent) SyncStatus = L["تا پایان پاسخ مدل صبر کنید."]; Notify(); return; }
        SyncBusy = true;
        if (!silent) SyncStatus = L["در حال همگام‌سازی..."];
        Notify();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            SyncPackage? remote = null;
            using (var get = DavRequest(HttpMethod.Get))
            using (var res = await _http.SendAsync(get, cts.Token))
            {
                if (res.StatusCode == System.Net.HttpStatusCode.NotFound) remote = null;
                else if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)res.StatusCode}");
                else
                {
                    var bytes = await res.Content.ReadAsByteArrayAsync(cts.Token);
                    remote = SyncJson.Unpack(bytes, SyncPassphrase);
                    if (remote == null) { SyncStatus = L["فایل همگام‌سازی خوانده نشد: رمز اشتباه است یا فایل خراب است."]; return; }
                }
            }

            var r = SyncMerge.Merge(BuildSyncPackage(), remote, DateTime.UtcNow);
            if (r.ChangedLocal) await ApplySyncAsync(r.Merged);
            if (r.ChangedRemote || remote == null)
            {
                using var put = DavRequest(HttpMethod.Put);
                put.Content = new ByteArrayContent(SyncJson.Pack(r.Merged, SyncPassphrase));
                using var pres = await _http.SendAsync(put, cts.Token);
                if (!pres.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)pres.StatusCode}");
            }
            SyncLast = DateTime.UtcNow;
            Preferences.Default.Set("sync_last", SyncLast.Value.Ticks);
            SyncStatus = L["همگام‌سازی انجام شد ✓"];
        }
        catch (Exception ex)
        {
            _log.Warn("Sync failed: " + ex.Message);
            SyncStatus = L["همگام‌سازی ناموفق بود: "] + ex.Message;
        }
        finally
        {
            SyncBusy = false;
            Notify();
        }
    }

    /// <summary>Automatic sync a little after the last change (only when switched on).</summary>
    void ScheduleSync()
    {
        if (!SyncAuto || !SyncConfigured) return;
        _syncDelay?.Cancel();
        var cts = _syncDelay = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(40), cts.Token);
                await MainThread.InvokeOnMainThreadAsync(() => SyncNowAsync(true));
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>On start: bring in what the other device wrote.</summary>
    public void SyncOnStart()
    {
        if (SyncAuto && SyncConfigured) _ = SyncNowAsync(true);
    }

    public async Task ExportSyncFileAsync()
    {
        if (SyncPassphrase.Length == 0) { SyncStatus = L["ابتدا رمز همگام‌سازی را وارد کنید."]; Notify(); return; }
        try
        {
            var data = SyncJson.Pack(BuildSyncPackage(), SyncPassphrase);
            await SaveBytesAsync($"AiChat-{DateTime.Now:yyyyMMdd-HHmm}.aisync", data);
        }
        catch (Exception ex)
        {
            _log.Error("Exporting the sync file failed", ex);
            SyncStatus = L["ذخیره ناموفق بود: "] + ex.Message;
            Notify();
        }
    }

    public async Task ImportSyncFileAsync(Stream stream)
    {
        if (SyncPassphrase.Length == 0) { SyncStatus = L["ابتدا رمز همگام‌سازی را وارد کنید."]; Notify(); return; }
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        var remote = SyncJson.Unpack(ms.ToArray(), SyncPassphrase);
        if (remote == null) { SyncStatus = L["فایل همگام‌سازی خوانده نشد: رمز اشتباه است یا فایل خراب است."]; Notify(); return; }
        var r = SyncMerge.Merge(BuildSyncPackage(), remote, DateTime.UtcNow);
        if (r.ChangedLocal) await ApplySyncAsync(r.Merged);
        SyncStatus = r.ChangedLocal ? L["ادغام انجام شد ✓"] : L["چیز تازه‌ای در فایل نبود."];
        Notify();
    }

    public Task ReportSyncErrorAsync(string message)
    {
        SyncStatus = L["خطا: "] + message;
        Notify();
        return Task.CompletedTask;
    }
}
