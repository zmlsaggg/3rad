using System.Text.Json;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

internal sealed record MobileBookmarkEntry(
    string Id,
    string Title,
    string Url,
    DateTime UpdatedUtc,
    bool IsDeleted = false);

internal sealed class MobileBookmarkStore
{
    private const string StorageKey = "3rad.mobile.bookmarks.v1";
    private readonly object _gate = new();
    private List<MobileBookmarkEntry> _items;

    public MobileBookmarkStore()
    {
        try
        {
            var json = Preferences.Default.Get(StorageKey, string.Empty);
            _items = string.IsNullOrWhiteSpace(json)
                ? []
                : JsonSerializer.Deserialize<List<MobileBookmarkEntry>>(json) ?? [];
        }
        catch
        {
            _items = [];
        }

        _items = _items.Where(IsValid).ToList();
    }

    public IReadOnlyList<MobileBookmarkEntry> GetAll()
    {
        lock (_gate)
            return _items.Where(item => !item.IsDeleted)
                .OrderBy(item => item.Title, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public IReadOnlyList<MobileBookmarkEntry> ExportForSync()
    {
        lock (_gate)
            return _items.ToArray();
    }

    public bool Contains(string url)
    {
        lock (_gate)
            return _items.Any(item => !item.IsDeleted &&
                item.Url.Equals(url, StringComparison.OrdinalIgnoreCase));
    }

    public void AddOrUpdate(string title, string url)
    {
        if (!IsWebUrl(url))
            return;

        var normalizedTitle = string.IsNullOrWhiteSpace(title) ? new Uri(url).Host : title.Trim();
        if (normalizedTitle.Length > 512)
            normalizedTitle = normalizedTitle[..512];

        lock (_gate)
        {
            var now = DateTime.UtcNow;
            var index = _items.FindIndex(item => item.Url.Equals(url, StringComparison.OrdinalIgnoreCase));
            var item = index >= 0
                ? _items[index] with { Title = normalizedTitle, UpdatedUtc = now, IsDeleted = false }
                : new MobileBookmarkEntry(Guid.NewGuid().ToString("N"), normalizedTitle, url, now);
            if (index >= 0)
                _items[index] = item;
            else
                _items.Add(item);
            Persist();
        }
    }

    public void Delete(string id)
    {
        lock (_gate)
        {
            var index = _items.FindIndex(item => item.Id == id && !item.IsDeleted);
            if (index < 0)
                return;
            _items[index] = _items[index] with { IsDeleted = true, UpdatedUtc = DateTime.UtcNow };
            Persist();
        }
    }

    public void Import(IEnumerable<MobileBookmarkEntry> imported)
    {
        lock (_gate)
        {
            foreach (var item in imported.Where(IsValid))
            {
                var index = _items.FindIndex(existing =>
                    existing.Url.Equals(item.Url, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    _items.Add(item);
                else if (item.UpdatedUtc > _items[index].UpdatedUtc)
                    _items[index] = item;
            }
            Persist();
        }
    }

    private void Persist() => Preferences.Default.Set(StorageKey, JsonSerializer.Serialize(_items));

    private static bool IsValid(MobileBookmarkEntry? item) =>
        item is not null && !string.IsNullOrWhiteSpace(item.Id) &&
        !string.IsNullOrWhiteSpace(item.Title) && IsWebUrl(item.Url);

    private static bool IsWebUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        string.IsNullOrEmpty(uri.UserInfo);
}
