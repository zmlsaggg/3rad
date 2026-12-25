using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ThreeRad.Sync;

/// <summary>Tracks local cookie fingerprints so an unchanged cookie does not look newly modified on every sync.</summary>
internal sealed class SyncCookieTracker
{
    private sealed class TrackedCookie
    {
        public string Fingerprint { get; set; } = string.Empty;
        public DateTime UpdatedUtc { get; set; }
    }

    private sealed class TrackerData
    {
        public Dictionary<string, TrackedCookie> Items { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly string _path;
    private readonly object _gate = new();
    private TrackerData? _data;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("3rad.sync-cookie-tracker.v1");

    public SyncCookieTracker(string path) => _path = path;

    public IReadOnlyList<SyncCookie> Stamp(IEnumerable<SyncCookie> cookies)
    {
        lock (_gate)
        {
            var data = Data;
            var now = DateTime.UtcNow;
            var result = new List<SyncCookie>();
            foreach (var cookie in cookies)
            {
                var key = Key(cookie);
                var fingerprint = Fingerprint(cookie);
                var updated = data.Items.TryGetValue(key, out var previous) &&
                              previous.Fingerprint.Equals(fingerprint, StringComparison.Ordinal)
                    ? previous.UpdatedUtc
                    : now;
                data.Items[key] = new TrackedCookie { Fingerprint = fingerprint, UpdatedUtc = updated };
                result.Add(cookie with { UpdatedUtc = updated });
            }
            Save();
            return result;
        }
    }

    public void RememberMerged(IEnumerable<SyncCookie> cookies)
    {
        lock (_gate)
        {
            var data = Data;
            foreach (var cookie in cookies)
            {
                data.Items[Key(cookie)] = new TrackedCookie
                {
                    Fingerprint = Fingerprint(cookie),
                    UpdatedUtc = cookie.UpdatedUtc
                };
            }
            Save();
        }
    }

    private TrackerData Data
    {
        get
        {
            if (_data is not null)
                return _data;
            if (!File.Exists(_path))
                return _data = new TrackerData();
            var protectedBytes = File.ReadAllBytes(_path);
            try
            {
                var clear = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
                try
                {
                    return _data = JsonSerializer.Deserialize<TrackerData>(clear) ?? new TrackerData();
                }
                finally { CryptographicOperations.ZeroMemory(clear); }
            }
            catch
            {
                // A damaged tracker is metadata only; cookies remain in the browser profile.
                return _data = new TrackerData();
            }
            finally { CryptographicOperations.ZeroMemory(protectedBytes); }
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var clear = JsonSerializer.SerializeToUtf8Bytes(Data);
        try
        {
            var protectedBytes = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var temp = _path + ".tmp";
                File.WriteAllBytes(temp, protectedBytes);
                File.Move(temp, _path, overwrite: true);
            }
            finally { CryptographicOperations.ZeroMemory(protectedBytes); }
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private static string Key(SyncCookie cookie) =>
        cookie.Domain.Trim().ToLowerInvariant() + "\n" + cookie.Path + "\n" + cookie.Name;

    private static string Fingerprint(SyncCookie cookie)
    {
        var canonical = string.Join("\n",
            cookie.Value,
            cookie.IsSecure,
            cookie.IsHttpOnly,
            cookie.IsSession,
            cookie.SameSite,
            cookie.ExpiresUtc?.ToUniversalTime().Ticks ?? 0);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}
