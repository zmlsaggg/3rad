using System.Text.Json;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

internal sealed record MobileHistoryEntry(string Url, string Title, DateTimeOffset VisitedAt);

internal sealed class MobileHistoryStore
{
    private const int MaximumEntries = 500;
    private readonly string _path = Path.Combine(FileSystem.AppDataDirectory, "history.json");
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
            entries = entries.Take(MaximumEntries).ToList();
            Directory.CreateDirectory(FileSystem.AppDataDirectory);
            await File.WriteAllTextAsync(_path, JsonSerializer.Serialize(entries));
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
            Directory.CreateDirectory(FileSystem.AppDataDirectory);
            await File.WriteAllTextAsync(_path, JsonSerializer.Serialize(merged));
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

    public async Task ClearAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (File.Exists(_path))
                File.Delete(_path);
        }
        catch (IOException) { }
        finally { _gate.Release(); }
    }

    private async Task<List<MobileHistoryEntry>> ReadCoreAsync()
    {
        if (!File.Exists(_path))
            return [];

        try
        {
            await using var stream = File.OpenRead(_path);
            return await JsonSerializer.DeserializeAsync<List<MobileHistoryEntry>>(stream) ?? [];
        }
        catch
        {
            return [];
        }
    }
}
