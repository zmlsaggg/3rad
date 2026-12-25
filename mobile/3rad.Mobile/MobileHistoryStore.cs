using System.Text;
using System.Text.Json;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

internal sealed record MobileHistoryEntry(string Url, string Title, DateTimeOffset VisitedAt);

/// <summary>
/// Browsing history stored as an AES-GCM envelope (see MobileDataProtection). Earlier builds wrote
/// plaintext history.json; that file is migrated into the encrypted store on first access and then
/// deleted.
/// </summary>
internal sealed class MobileHistoryStore
{
    private const int MaximumEntries = 500;
    private readonly string _path = Path.Combine(FileSystem.AppDataDirectory, "history.enc");
    private readonly string _legacyPath = Path.Combine(FileSystem.AppDataDirectory, "history.json");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task RecordVisitAsync(string url, string title)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            entries.RemoveAll(entry => entry.Url.Equals(url, StringComparison.OrdinalIgnoreCase));
            entries.Insert(0, new MobileHistoryEntry(url, title, DateTimeOffset.UtcNow));
            await WriteCoreAsync(entries.Take(MaximumEntries).ToList());
        }
        catch (IOException) { }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<MobileHistoryEntry>> ExportAllAsync()
    {
        await _gate.WaitAsync();
        try { return (await ReadCoreAsync()).ToArray(); }
        finally { _gate.Release(); }
    }

    public async Task ImportAsync(IEnumerable<MobileHistoryEntry> imported)
    {
        await _gate.WaitAsync();
        try
        {
            var merged = (await ReadCoreAsync()).Concat(imported)
                .Where(entry => Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri) &&
                                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                .GroupBy(entry => entry.Url, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(entry => entry.VisitedAt).First())
                .OrderByDescending(entry => entry.VisitedAt)
                .Take(MaximumEntries)
                .ToList();
            await WriteCoreAsync(merged);
        }
        catch (IOException) { }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<MobileHistoryEntry>> GetRecentAsync(int count = 100)
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            return entries.Take(Math.Clamp(count, 1, MaximumEntries)).ToArray();
        }
        finally { _gate.Release(); }
    }

    public async Task ClearSinceAsync(DateTimeOffset since)
    {
        await _gate.WaitAsync();
        try
        {
            var kept = (await ReadCoreAsync()).Where(entry => entry.VisitedAt < since).ToList();
            await WriteCoreAsync(kept);
        }
        catch (IOException) { }
        finally { _gate.Release(); }
    }

    public async Task ClearAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (File.Exists(_path)) File.Delete(_path);
            if (File.Exists(_legacyPath)) File.Delete(_legacyPath);
        }
        catch (IOException) { }
        finally { _gate.Release(); }
    }

    private async Task WriteCoreAsync(List<MobileHistoryEntry> entries)
    {
        Directory.CreateDirectory(FileSystem.AppDataDirectory);
        var plaintext = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entries));
        var envelope = await MobileDataProtection.ProtectAsync(plaintext);
        var temp = _path + ".tmp";
        await File.WriteAllBytesAsync(temp, envelope);
        File.Move(temp, _path, overwrite: true);
    }

    private async Task<List<MobileHistoryEntry>> ReadCoreAsync()
    {
        if (File.Exists(_path))
        {
            try
            {
                var envelope = await File.ReadAllBytesAsync(_path);
                var plaintext = await MobileDataProtection.UnprotectAsync(envelope);
                try
                {
                    return JsonSerializer.Deserialize<List<MobileHistoryEntry>>(plaintext) ?? [];
                }
                finally
                {
                    Array.Clear(plaintext);
                }
            }
            catch
            {
                // Unreadable or key lost: start with an empty history rather than crash.
                return [];
            }
        }

        // One-time migration from the legacy plaintext file.
        if (File.Exists(_legacyPath))
        {
            try
            {
                await using var stream = File.OpenRead(_legacyPath);
                var legacy = await JsonSerializer.DeserializeAsync<List<MobileHistoryEntry>>(stream) ?? [];
                stream.Close();
                var trimmed = legacy.Take(MaximumEntries).ToList();
                await WriteCoreAsync(trimmed);
                File.Delete(_legacyPath);
                return trimmed;
            }
            catch
            {
                return [];
            }
        }

        return [];
    }
}
