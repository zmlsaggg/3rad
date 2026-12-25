#if ANDROID
using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Net;
using Android.OS;
using Android.Webkit;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

internal sealed record MobileDownloadEntry(
    long Id,
    string Title,
    string Url,
    string MimeType,
    int Status,
    long DownloadedBytes,
    long TotalBytes,
    string? LocalUri)
{
    public bool IsComplete => Status == 8;
    public string StatusLabel => Status switch
    {
        1 => "В очереди",
        2 => "Загрузка",
        4 => "Ожидание сети",
        8 => "Готово",
        16 => "Ошибка загрузки",
        _ => "Состояние неизвестно"
    };
}

internal static class MobileDownloadService
{
    private const string StorageKey = "3rad.mobile.downloads.v1";
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Android.Webkit.WebView, DownloadListener> Listeners = new();

    private sealed record TrackedDownload(long Id, string Title, string Url, string MimeType);

    public static event Action<string>? DownloadFailed;

    public static void Attach(Android.Webkit.WebView webView)
    {
        if (Listeners.TryGetValue(webView, out _))
            return;

        var listener = new DownloadListener();
        Listeners.Add(webView, listener);
        webView.SetDownloadListener(listener);
    }

    public static IReadOnlyList<MobileDownloadEntry> GetDownloads()
    {
        var tracked = LoadTracked();
        if (tracked.Count == 0)
            return [];

        var manager = GetManager();
        if (manager is null)
            return tracked.Select(item => new MobileDownloadEntry(
                item.Id, item.Title, item.Url, item.MimeType, 16, 0, -1, null)).ToArray();

        var results = new List<MobileDownloadEntry>(tracked.Count);
        foreach (var item in tracked.OrderByDescending(item => item.Id))
        {
            try
            {
                using var query = new DownloadManager.Query().SetFilterById(item.Id);
                using var cursor = manager.InvokeQuery(query);
                if (cursor is null || !cursor.MoveToFirst())
                {
                    results.Add(new MobileDownloadEntry(item.Id, item.Title, item.Url, item.MimeType, 16, 0, -1, null));
                    continue;
                }

                var status = ReadInt(cursor, DownloadManager.ColumnStatus);
                var downloaded = ReadLong(cursor, DownloadManager.ColumnBytesDownloadedSoFar);
                var total = ReadLong(cursor, DownloadManager.ColumnTotalSizeBytes);
                var localUri = ReadString(cursor, DownloadManager.ColumnLocalUri);
                var displayTitle = ReadString(cursor, DownloadManager.ColumnTitle);
                results.Add(new MobileDownloadEntry(
                    item.Id,
                    string.IsNullOrWhiteSpace(displayTitle) ? item.Title : displayTitle,
                    item.Url,
                    item.MimeType,
                    status,
                    downloaded,
                    total,
                    localUri));
            }
            catch
            {
                results.Add(new MobileDownloadEntry(item.Id, item.Title, item.Url, item.MimeType, 16, 0, -1, null));
            }
        }
        return results;
    }

    public static void Open(long id, string mimeType)
    {
        var manager = GetManager() ?? throw new InvalidOperationException("Системный диспетчер загрузок недоступен.");
        var uri = manager.GetUriForDownloadedFile(id)
                   ?? throw new InvalidOperationException("Файл ещё не готов или был удалён.");
        var intent = new Intent(Intent.ActionView);
        intent.SetDataAndType(uri, string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission);
        intent.AddFlags(ActivityFlags.NewTask);
        Platform.AppContext.StartActivity(Intent.CreateChooser(intent, "Открыть файл"));
    }

    /// <summary>
    /// Clears 3rad's visible download history. By default, files and active system
    /// downloads remain untouched. Removal of files requires explicit opt-in.
    /// </summary>
    public static void ClearList(bool deleteDownloadedFiles = false)
    {
        if (deleteDownloadedFiles)
        {
            var tracked = LoadTracked();
            if (tracked.Count > 0)
            {
                var manager = GetManager()
                    ?? throw new InvalidOperationException("Системный диспетчер загрузок недоступен.");
                manager.Remove(tracked.Select(item => item.Id).ToArray());
            }
        }

        Preferences.Default.Remove(StorageKey);
    }

    private static void Enqueue(string url, string? userAgent, string? contentDisposition, string? mimeType)
    {
        try
        {
            if (!System.Uri.TryCreate(url, UriKind.Absolute, out var parsedAddress) ||
                (parsedAddress.Scheme != System.Uri.UriSchemeHttps && parsedAddress.Scheme != System.Uri.UriSchemeHttp))
                throw new InvalidOperationException("Можно загружать только файлы по HTTP или HTTPS.");

            var manager = GetManager() ?? throw new InvalidOperationException("Системный диспетчер загрузок недоступен.");
            var fileName = URLUtil.GuessFileName(url, contentDisposition, mimeType);
            fileName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or "..")
                fileName = "download-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");

            var request = new DownloadManager.Request(Android.Net.Uri.Parse(url));
            request.SetTitle(fileName);
            request.SetDescription("Загрузка из 3rad");
            request.SetNotificationVisibility(DownloadVisibility.VisibleNotifyCompleted);
            request.SetAllowedOverMetered(true);
            request.SetAllowedOverRoaming(false);

            if (!string.IsNullOrWhiteSpace(userAgent))
                request.AddRequestHeader("User-Agent", userAgent);
            var cookies = CookieManager.Instance?.GetCookie(url);
            if (!string.IsNullOrWhiteSpace(cookies))
                request.AddRequestHeader("Cookie", cookies);

            if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
                request.SetDestinationInExternalPublicDir(Android.OS.Environment.DirectoryDownloads, fileName);
            else
                request.SetDestinationInExternalFilesDir(Platform.AppContext, Android.OS.Environment.DirectoryDownloads, fileName);

            var id = manager.Enqueue(request);
            var tracked = LoadTracked();
            tracked.RemoveAll(item => item.Id == id);
            tracked.Add(new TrackedDownload(
                id,
                fileName,
                url,
                string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType));
            SaveTracked(tracked);
        }
        catch (Exception ex)
        {
            DownloadFailed?.Invoke(ex.Message);
        }
    }

    private static DownloadManager? GetManager() =>
        Platform.AppContext.GetSystemService(Context.DownloadService) as DownloadManager;

    private static List<TrackedDownload> LoadTracked()
    {
        try
        {
            var json = Preferences.Default.Get(StorageKey, string.Empty);
            return string.IsNullOrWhiteSpace(json)
                ? []
                : JsonSerializer.Deserialize<List<TrackedDownload>>(json) ?? [];
        }
        catch { return []; }
    }

    private static void SaveTracked(List<TrackedDownload> items)
    {
        if (items.Count > 250)
            items = items.OrderByDescending(item => item.Id).Take(250).ToList();
        Preferences.Default.Set(StorageKey, JsonSerializer.Serialize(items));
    }

    private static string? ReadString(Android.Database.ICursor cursor, string column)
    {
        var index = cursor.GetColumnIndex(column);
        return index >= 0 && !cursor.IsNull(index) ? cursor.GetString(index) : null;
    }

    private static int ReadInt(Android.Database.ICursor cursor, string column)
    {
        var index = cursor.GetColumnIndex(column);
        return index >= 0 && !cursor.IsNull(index) ? cursor.GetInt(index) : 0;
    }

    private static long ReadLong(Android.Database.ICursor cursor, string column)
    {
        var index = cursor.GetColumnIndex(column);
        return index >= 0 && !cursor.IsNull(index) ? cursor.GetLong(index) : -1;
    }

    private sealed class DownloadListener : Java.Lang.Object, IDownloadListener
    {
        public void OnDownloadStart(
            string? url,
            string? userAgent,
            string? contentDisposition,
            string? mimetype,
            long contentLength)
        {
            if (!string.IsNullOrWhiteSpace(url))
                Enqueue(url, userAgent, contentDisposition, mimetype);
        }
    }
}
#else
namespace ThreeRad.Mobile;

internal sealed record MobileDownloadEntry(long Id, string Title, string Url, string MimeType, int Status, long DownloadedBytes, long TotalBytes, string? LocalUri)
{
    public bool IsComplete => Status == 8;
    public string StatusLabel => IsComplete ? "Готово" : "Недоступно на этой платформе";
}

internal static class MobileDownloadService
{
    public static event Action<string>? DownloadFailed;
    public static IReadOnlyList<MobileDownloadEntry> GetDownloads() => [];
    public static void ClearList(bool deleteDownloadedFiles = false) { }
    public static void Open(long id, string mimeType) => throw new PlatformNotSupportedException("Загрузки управляются системой на этой платформе.");
}
#endif
