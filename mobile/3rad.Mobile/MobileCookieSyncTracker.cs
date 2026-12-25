using System.IO;
using Microsoft.Maui.Storage;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ThreeRad.Mobile;

internal sealed class MobileCookieSyncTracker
{
    private sealed class Entry
    {
        public string Fingerprint { get; set; } = string.Empty;
        public DateTime UpdatedUtc { get; set; }
    }

    private sealed class Data
    {
        public Dictionary<string, Entry> Items { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly string _path = Path.Combine(FileSystem.AppDataDirectory, "cookie-sync-index.json");

    public IReadOnlyList<ThreeRad.Sync.SyncCookie> Stamp(IEnumerable<ThreeRad.Sync.SyncCookie> cookies)
    {
        var data = Load();
        var now = DateTime.UtcNow;
        var stamped = new List<ThreeRad.Sync.SyncCookie>();
        foreach (var cookie in cookies)
        {
            var key = Key(cookie);
            var fingerprint = Fingerprint(cookie);
            var updated = data.Items.TryGetValue(key, out var previous) &&
                          previous.Fingerprint.Equals(fingerprint, StringComparison.Ordinal)
                ? previous.UpdatedUtc
                : now;
            data.Items[key] = new Entry { Fingerprint = fingerprint, UpdatedUtc = updated };
            stamped.Add(cookie with { UpdatedUtc = updated });
        }
        Save(data);
        return stamped;
    }

    public void RememberMerged(IEnumerable<ThreeRad.Sync.SyncCookie> cookies)
    {
        var data = Load();
        foreach (var cookie in cookies)
            data.Items[Key(cookie)] = new Entry { Fingerprint = Fingerprint(cookie), UpdatedUtc = cookie.UpdatedUtc };
        Save(data);
    }

    private Data Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<Data>(File.ReadAllText(_path)) ?? new Data();
        }
        catch { }
        return new Data();
    }

    private void Save(Data data)
    {
        Directory.CreateDirectory(FileSystem.AppDataDirectory);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data));
        File.Move(temp, _path, overwrite: true);
    }

    private static string Key(ThreeRad.Sync.SyncCookie cookie) =>
        cookie.Domain.ToLowerInvariant() + "\n" + cookie.Path + "\n" + cookie.Name;

    private static string Fingerprint(ThreeRad.Sync.SyncCookie cookie)
    {
        var text = string.Join("\n", cookie.Value, cookie.IsSecure, cookie.IsHttpOnly, cookie.IsSession,
            cookie.SameSite, cookie.ExpiresUtc?.ToUniversalTime().Ticks ?? 0);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
