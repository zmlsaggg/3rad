using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Services;

namespace ThreeRad;

// "Clear browsing data" from the history page: a time range plus the kinds of data to remove.
public partial class MainWindow
{
    private async Task ClearBrowsingDataAsync(JsonElement root)
    {
        // Unknown ranges are ignored rather than treated as "all time".
        var range = root.TryGetProperty("range", out var rangeElement) && rangeElement.ValueKind == JsonValueKind.String
            ? rangeElement.GetString()
            : null;
        var window = range switch
        {
            "day" => TimeSpan.FromDays(1),
            "week" => TimeSpan.FromDays(7),
            "month" => TimeSpan.FromDays(30),
            "year" => TimeSpan.FromDays(365),
            "all" => (TimeSpan?)null,
            _ => null,
        };
        if (range is null || (range != "all" && window is null))
            return;

        // Null means no lower limit: everything is removed.
        var since = window is { } span ? DateTime.UtcNow - span : (DateTime?)null;
        var clearHistory = ReadFlag(root, "history");
        var clearDownloads = ReadFlag(root, "downloads");
        var clearCache = ReadFlag(root, "cache");
        var clearCookies = ReadFlag(root, "cookies");
        // The saved session cookies go too, or they would come back at the next start.
        if (clearCookies)
            SessionCookieStore.Delete(_dataRoot);

        if (clearHistory)
        {
            await Task.Run(() =>
            {
                if (since is { } from)
                    _historyStore.ClearSince(from);
                else
                    _historyStore.Clear();
            });
        }

        if (clearDownloads)
        {
            // Only the list is removed, never the downloaded files. A download still running is kept.
            var removable = _downloadItems
                .Where(item => item.State != nameof(CoreWebView2DownloadState.InProgress) &&
                               (since is null || item.StartedAt.ToUniversalTime() >= since.Value))
                .ToArray();
            foreach (var item in removable)
                _downloadItems.Remove(item);
            SaveDownloadHistory();
            SendDownloadsState();
        }

        // Native Chromium data: history, disk cache and cookies. Site storage is not touched here.
        CoreWebView2BrowsingDataKinds kinds = 0;
        if (clearHistory)
            kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
        if (clearCache)
            kinds |= CoreWebView2BrowsingDataKinds.DiskCache;
        if (clearCookies)
            kinds |= CoreWebView2BrowsingDataKinds.Cookies;

        if (kinds != 0 && _webViewProfile is { } profile)
        {
            try
            {
                if (since is { } from)
                    await profile.ClearBrowsingDataAsync(kinds, DateTime.SpecifyKind(from, DateTimeKind.Utc),
                        DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc));
                else
                    await profile.ClearBrowsingDataAsync(kinds);
            }
            catch (Exception ex)
            {
                // Reported in the log; the other kinds of data have already been handled above.
                CrashLog.Write("clear browsing data", ex);
            }
        }

        await SendHistoryStateAsync();
    }

    private static bool ReadFlag(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.True;
}
