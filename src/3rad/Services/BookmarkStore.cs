using System.IO;
using ThreeRad.Security;

namespace ThreeRad.Services;

internal sealed record BrowserBookmark(
    string Id,
    string Title,
    string Url,
    DateTime CreatedUtc,
    DateTime ModifiedUtc,
    bool IsDeleted = false,
    string? IconDataUrl = null);

/// <summary>Local bookmark collection protected by the same DPAPI-bound encrypted JSON store as browser settings.</summary>
internal sealed class BookmarkStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private List<BrowserBookmark> _items;

    public BookmarkStore(string path)
    {
        _path = path;
        _items = EncryptedJsonStore.LoadOrMigrate(path, static () => new List<BrowserBookmark>());
        _items = _items.Where(IsValid).ToList();
    }

    public IReadOnlyList<BrowserBookmark> GetAll()
    {
        lock (_gate)
            return _items.Where(item => !item.IsDeleted).OrderBy(item => item.Title, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public IReadOnlyList<BrowserBookmark> ExportForSync()
    {
        lock (_gate)
            return _items.ToArray();
    }

    public BrowserBookmark? FindForUrl(string url)
    {
        lock (_gate)
            return _items.FirstOrDefault(item => !item.IsDeleted && item.Url.Equals(url, StringComparison.OrdinalIgnoreCase));
    }

    public BrowserBookmark AddOrUpdate(string title, string url, string? iconDataUrl = null)
    {
        if (!BrowserHistoryStore.IsWebUrl(url) || url.Length > 8192)
            throw new InvalidDataException("Можно сохранять только обычные HTTP(S)-страницы.");

        var normalizedTitle = string.IsNullOrWhiteSpace(title) ? new Uri(url).IdnHost : title.Trim();
        if (normalizedTitle.Length > 512)
            normalizedTitle = normalizedTitle[..512];

        lock (_gate)
        {
            var now = DateTime.UtcNow;
            var index = _items.FindIndex(item => item.Url.Equals(url, StringComparison.OrdinalIgnoreCase));
            BrowserBookmark bookmark;
            if (index >= 0)
            {
                bookmark = _items[index] with
                {
                    Title = normalizedTitle,
                    ModifiedUtc = now,
                    IsDeleted = false,
                    IconDataUrl = iconDataUrl ?? _items[index].IconDataUrl
                };
                _items[index] = bookmark;
            }
            else
            {
                bookmark = new BrowserBookmark(Guid.NewGuid().ToString("N"), normalizedTitle, url, now, now,
                    IconDataUrl: iconDataUrl);
                _items.Add(bookmark);
            }
            Persist();
            return bookmark;
        }
    }

    public void Import(IEnumerable<BrowserBookmark> imported)
    {
        ArgumentNullException.ThrowIfNull(imported);
        lock (_gate)
        {
            foreach (var item in imported)
            {
                if (!IsValid(item))
                    continue;

                var index = _items.FindIndex(existing =>
                    existing.Url.Equals(item.Url, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    _items.Add(item);
                else if (item.ModifiedUtc > _items[index].ModifiedUtc)
                    _items[index] = item;
            }
            Persist();
        }
    }

    public void SetIconForUrl(string url, string iconDataUrl)
    {
        if (string.IsNullOrWhiteSpace(iconDataUrl) ||
            !iconDataUrl.StartsWith("data:image/png;base64,", StringComparison.Ordinal))
            return;

        lock (_gate)
        {
            var index = _items.FindIndex(item => !item.IsDeleted &&
                item.Url.Equals(url, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                return;
            _items[index] = _items[index] with
            {
                IconDataUrl = iconDataUrl,
                ModifiedUtc = DateTime.UtcNow
            };
            Persist();
        }
    }

    public void Rename(string id, string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return;
        var normalized = title.Trim();
        if (normalized.Length > 512)
            normalized = normalized[..512];

        lock (_gate)
        {
            var index = _items.FindIndex(item => item.Id == id);
            if (index < 0)
                return;
            _items[index] = _items[index] with { Title = normalized, ModifiedUtc = DateTime.UtcNow };
            Persist();
        }
    }

    public void Delete(string id)
    {
        lock (_gate)
        {
            var index = _items.FindIndex(item => item.Id == id && !item.IsDeleted);
            if (index >= 0)
                _items[index] = _items[index] with { IsDeleted = true, ModifiedUtc = DateTime.UtcNow };
            Persist();
        }
    }

    private void Persist() => EncryptedJsonStore.Save(_path, _items);

    private static bool IsValid(BrowserBookmark? item) =>
        item is not null &&
        !string.IsNullOrWhiteSpace(item.Id) &&
        !string.IsNullOrWhiteSpace(item.Title) &&
        BrowserHistoryStore.IsWebUrl(item.Url);
}
