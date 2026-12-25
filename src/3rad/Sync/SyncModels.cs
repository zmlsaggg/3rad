namespace ThreeRad.Sync;

internal sealed record SyncHistoryEntry(string Url, string Title, DateTime LastVisitedUtc, int VisitCount);
internal sealed record SyncBookmark(string Id, string Title, string Url, DateTime UpdatedUtc, bool IsDeleted = false);
internal sealed record SyncCredential(string Host, string Username, string Password, string DisplayName, DateTime UpdatedUtc);

internal sealed record SyncCookie(
    string Name,
    string Value,
    string Domain,
    string Path,
    bool IsSecure,
    bool IsHttpOnly,
    bool IsSession,
    int SameSite,
    DateTime? ExpiresUtc,
    DateTime UpdatedUtc,
    string SourceUrl = "");

internal sealed class SyncPayload
{
    public int SchemaVersion { get; set; } = 1;
    public string DeviceId { get; set; } = string.Empty;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public List<SyncHistoryEntry> History { get; set; } = [];
    public List<SyncCredential> Credentials { get; set; } = [];
    public List<SyncCookie> Cookies { get; set; } = [];
    public List<SyncBookmark> Bookmarks { get; set; } = [];
}

internal static class SyncMerge
{
    public static SyncPayload Merge(IEnumerable<SyncPayload> payloads, string currentDeviceId)
    {
        var sources = payloads.Where(item => item is not null).ToArray();
        var history = sources.SelectMany(item => item.History ?? [])
            .Where(item => item is not null && IsWebUrl(item.Url))
            .GroupBy(item => item.Url, StringComparer.Ordinal)
            .Select(group =>
            {
                var latest = group.OrderByDescending(item => item.LastVisitedUtc).First();
                return latest with { VisitCount = Math.Max(1, group.Max(item => item.VisitCount)) };
            })
            .OrderByDescending(item => item.LastVisitedUtc)
            .ToList();

        var credentials = sources.SelectMany(item => item.Credentials ?? [])
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Host) && !string.IsNullOrEmpty(item.Password))
            .GroupBy(item => CredentialKey(item.Host, item.Username), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.UpdatedUtc).First())
            .OrderBy(item => item.Host, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Username, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var bookmarks = sources.SelectMany(item => item.Bookmarks ?? [])
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Id) &&
                           !string.IsNullOrWhiteSpace(item.Title) && IsWebUrl(item.Url))
            .GroupBy(item => item.Url, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.UpdatedUtc).First())
            .OrderBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var cookies = sources.SelectMany(item => item.Cookies ?? [])
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Name) &&
                           !string.IsNullOrWhiteSpace(item.Domain) && !string.IsNullOrWhiteSpace(item.Path))
            .GroupBy(item => CookieKey(item), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.UpdatedUtc).First())
            .ToList();

        return new SyncPayload
        {
            SchemaVersion = 1,
            DeviceId = currentDeviceId,
            UpdatedUtc = sources.Select(item => item.UpdatedUtc).DefaultIfEmpty(DateTime.UtcNow).Max(),
            History = history,
            Credentials = credentials,
            Cookies = cookies,
            Bookmarks = bookmarks
        };
    }

    private static bool IsWebUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        string.IsNullOrEmpty(uri.UserInfo);

    private static string CredentialKey(string host, string username) =>
        host.Trim().TrimStart('.').ToLowerInvariant() + "\n" + (username ?? string.Empty).Trim().ToLowerInvariant();

    private static string CookieKey(SyncCookie cookie) =>
        cookie.Domain.Trim().ToLowerInvariant() + "\n" + cookie.Path + "\n" + cookie.Name;
}
