using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AiChat.Models;

namespace AiChat.Services;

/// <summary>A deleted item: stops the other device from bringing it back.</summary>
public class SyncTomb
{
    /// <summary>"chat" or "mem".</summary>
    public string Kind { get; set; } = "chat";
    public string Id { get; set; } = "";
    public DateTime At { get; set; } = DateTime.UtcNow;
}

/// <summary>What is exchanged between devices (chats and long-term memory; API keys never).</summary>
public class SyncPackage
{
    public string App { get; set; } = "AiChat";
    public int Format { get; set; } = 1;
    public DateTime At { get; set; } = DateTime.UtcNow;
    public List<Conversation> Conversations { get; set; } = new();
    public List<MemoryItem> Memory { get; set; } = new();
    public List<SyncTomb> Deleted { get; set; } = new();
}

public class SyncResult
{
    public SyncPackage Merged { get; set; } = new();
    /// <summary>This device has to take over something from the other one.</summary>
    public bool ChangedLocal { get; set; }
    /// <summary>The other device (the remote file) is missing something this device has.</summary>
    public bool ChangedRemote { get; set; }
}

/// <summary>Pure merge of two devices' data: the newest version of every chat wins, deletions are remembered.</summary>
public static class SyncMerge
{
    public static readonly TimeSpan TombKeep = TimeSpan.FromDays(120);

    public static SyncResult Merge(SyncPackage local, SyncPackage? remote, DateTime now)
    {
        remote ??= new SyncPackage();

        // deletions: newest time per item
        var tombs = new Dictionary<string, SyncTomb>();
        foreach (var t in local.Deleted.Concat(remote.Deleted))
        {
            var key = t.Kind + ":" + t.Id;
            if (!tombs.TryGetValue(key, out var old) || t.At > old.At) tombs[key] = t;
        }
        foreach (var k in tombs.Where(x => now - x.Value.At > TombKeep).Select(x => x.Key).ToList()) tombs.Remove(k);

        // chats
        var chats = new Dictionary<string, Conversation>();
        foreach (var c in local.Conversations) chats[c.Id] = c;
        foreach (var c in remote.Conversations)
            if (!chats.TryGetValue(c.Id, out var mine) || c.Updated > mine.Updated) chats[c.Id] = c;
        foreach (var c in chats.Values.ToList())
            if (tombs.TryGetValue("chat:" + c.Id, out var t) && t.At >= c.Updated) chats.Remove(c.Id);

        // memory: union; a deleted item stays deleted
        var mem = new Dictionary<string, MemoryItem>();
        foreach (var m in local.Memory) mem[m.Id] = m;
        foreach (var m in remote.Memory) mem.TryAdd(m.Id, m);
        foreach (var id in mem.Keys.ToList())
            if (tombs.ContainsKey("mem:" + id)) mem.Remove(id);

        var merged = new SyncPackage
        {
            At = now,
            Conversations = chats.Values.OrderByDescending(c => c.Updated).ToList(),
            Memory = mem.Values.OrderBy(m => m.Created).ToList(),
            Deleted = tombs.Values.ToList()
        };
        return new SyncResult
        {
            Merged = merged,
            ChangedLocal = Differs(merged, local),
            ChangedRemote = Differs(merged, remote)
        };
    }

    static bool Differs(SyncPackage a, SyncPackage b)
    {
        if (a.Conversations.Count != b.Conversations.Count || a.Memory.Count != b.Memory.Count) return true;
        var bm = b.Conversations.ToDictionary(c => c.Id, c => c.Updated);
        foreach (var c in a.Conversations)
            if (!bm.TryGetValue(c.Id, out var u) || u != c.Updated) return true;
        var ids = b.Memory.Select(m => m.Id).ToHashSet();
        if (a.Memory.Any(m => !ids.Contains(m.Id))) return true;
        var bt = b.Deleted.Select(t => t.Kind + ":" + t.Id).ToHashSet();
        return a.Deleted.Any(t => !bt.Contains(t.Kind + ":" + t.Id));
    }
}

/// <summary>Passphrase encryption of the sync file: PBKDF2 + AES-256-CBC + HMAC-SHA256 (encrypt-then-MAC).</summary>
public static class SyncCrypto
{
    static readonly byte[] Magic = { (byte)'A', (byte)'I', (byte)'C', (byte)'S', 1 };
    const int Iterations = 200_000;

    static (byte[] enc, byte[] mac) Keys(string pass, byte[] salt)
    {
        var k = Rfc2898DeriveBytes.Pbkdf2(pass, salt, Iterations, HashAlgorithmName.SHA256, 64);
        return (k[..32], k[32..]);
    }

    public static byte[] Encrypt(byte[] plain, string pass)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var iv = RandomNumberGenerator.GetBytes(16);
        var (ek, mk) = Keys(pass, salt);
        using var aes = Aes.Create();
        aes.Key = ek;
        var cipher = aes.EncryptCbc(plain, iv, PaddingMode.PKCS7);
        var body = Magic.Concat(salt).Concat(iv).Concat(cipher).ToArray();
        var mac = HMACSHA256.HashData(mk, body);
        return body.Concat(mac).ToArray();
    }

    /// <summary>null = wrong passphrase or not a sync file.</summary>
    public static byte[]? Decrypt(byte[] data, string pass)
    {
        try
        {
            if (data.Length < Magic.Length + 16 + 16 + 16 + 32) return null;
            if (!data.AsSpan(0, Magic.Length).SequenceEqual(Magic)) return null;
            var salt = data[Magic.Length..(Magic.Length + 16)];
            var iv = data[(Magic.Length + 16)..(Magic.Length + 32)];
            var bodyLen = data.Length - 32;
            var (ek, mk) = Keys(pass, salt);
            var mac = HMACSHA256.HashData(mk, data.AsSpan(0, bodyLen));
            if (!CryptographicOperations.FixedTimeEquals(mac, data.AsSpan(bodyLen))) return null;
            using var aes = Aes.Create();
            aes.Key = ek;
            return aes.DecryptCbc(data.AsSpan(Magic.Length + 32, bodyLen - Magic.Length - 32), iv, PaddingMode.PKCS7);
        }
        catch { return null; }
    }
}

public static class SyncJson
{
    static readonly JsonSerializerOptions Opt = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static byte[] Pack(SyncPackage p, string pass) => SyncCrypto.Encrypt(JsonSerializer.SerializeToUtf8Bytes(p, Opt), pass);

    /// <summary>null = wrong passphrase / not a sync file / damaged.</summary>
    public static SyncPackage? Unpack(byte[] data, string pass)
    {
        var plain = SyncCrypto.Decrypt(data, pass);
        if (plain == null) return null;
        try
        {
            var p = JsonSerializer.Deserialize<SyncPackage>(plain, Opt);
            return p is { App: "AiChat" } ? p : null;
        }
        catch { return null; }
    }
}
