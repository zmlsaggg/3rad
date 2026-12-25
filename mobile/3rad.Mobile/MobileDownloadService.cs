#if ANDROID
using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Net;
using Android.OS;
using Android.Provider;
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

    private sealed record TrackedDownload(
        long Id,
        string Title,
        string Url,
        string MimeType,
        string? UserAgent = null,
        string? Subfolder = null);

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
                results.Add(new MobileDownloadEntry(
                    item.Id,
                    item.Title,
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

    public static void CancelAndDelete(long id)
    {
        var manager = GetManager() ?? throw new InvalidOperationException("Системный диспетчер загрузок недоступен.");
        manager.Remove(new[] { id });
        Forget(id);
    }

    /// <summary>Removes the entry from 3rad without touching the downloaded file.</summary>
    public static void Forget(long id)
    {
        var tracked = LoadTracked();
        tracked.RemoveAll(item => item.Id == id);
        SaveTracked(tracked);
    }

    public static void Retry(long id)
    {
        var tracked = LoadTracked();
        var item = tracked.FirstOrDefault(entry => entry.Id == id)
            ?? throw new InvalidOperationException("Запись загрузки больше не найдена.");
        GetManager()?.Remove(new[] { id });
        Forget(id);
        var disposition = "attachment; filename=\"" +
                          item.Title.Replace("\\", "_").Replace("\"", "_") + "\"";
        Enqueue(item.Url, item.UserAgent, disposition, item.MimeType, item.Subfolder);
    }

    public static void Rename(long id, string requestedName)
    {
        var safeName = SanitizeFileName(requestedName);
        if (string.IsNullOrWhiteSpace(safeName))
            throw new InvalidOperationException("Укажи корректное имя файла.");

        var downloads = GetDownloads();
        var entry = downloads.FirstOrDefault(item => item.Id == id)
            ?? throw new InvalidOperationException("Загрузка не найдена.");
        if (!entry.IsComplete)
            throw new InvalidOperationException("Переименовать можно только завершённый файл.");

        if (entry.Title.Equals(safeName, StringComparison.Ordinal))
            return;

        var source = entry.LocalUri;
        if (string.IsNullOrWhiteSpace(source))
            throw new InvalidOperationException("Android не сообщил расположение файла.");

        var uri = Android.Net.Uri.Parse(source);
        var renamed = false;
        if (uri is not null && string.Equals(uri.Scheme, "content", StringComparison.OrdinalIgnoreCase))
        {
            var trackedItem = LoadTracked().FirstOrDefault(item => item.Id == id);
            var folder = MobileBrowserSettings.NormalizeDownloadsSubfolder(
                trackedItem?.Subfolder ?? MobileBrowserSettings.Load().DownloadsSubfolder);
            var existing = FindMediaStoreDownloadUri(entry.Title, folder);
            var conflict = FindMediaStoreDownloadUri(safeName, folder);
            if (conflict is not null)
                throw new IOException("Файл с таким именем уже существует в этой папке.");
            if (existing is null)
                throw new FileNotFoundException("Не удалось найти файл в системном каталоге загрузок.");

            using var values = new ContentValues();
            values.Put("_display_name", safeName);
            var count = Platform.AppContext.ContentResolver?.Update(existing, values, null, null) ?? 0;
            renamed = count > 0;
        }
        else if (uri is not null && string.Equals(uri.Scheme, "file", StringComparison.OrdinalIgnoreCase))
        {
            var oldPath = uri.Path;
            if (string.IsNullOrWhiteSpace(oldPath) || !File.Exists(oldPath))
                throw new FileNotFoundException("Исходный файл не найден.");
            var directory = Path.GetDirectoryName(oldPath)
                ?? throw new InvalidOperationException("Не удалось определить папку файла.");
            var newPath = Path.Combine(directory, safeName);
            if (File.Exists(newPath))
                throw new IOException("Файл с таким именем уже существует.");
            File.Move(oldPath, newPath);
            renamed = true;
        }

        if (!renamed)
            throw new InvalidOperationException("Android не разрешил переименование этого файла.");

        var tracked = LoadTracked();
        var index = tracked.FindIndex(item => item.Id == id);
        if (index >= 0)
        {
            tracked[index] = tracked[index] with { Title = safeName };
            SaveTracked(tracked);
        }
    }

    private static string SanitizeFileName(string? value)
    {
        var raw = Path.GetFileName((value ?? string.Empty).Trim());
        var name = new string(raw.Select(character =>
            char.IsLetterOrDigit(character) || character is ' ' or '.' or '-' or '_' or '(' or ')' or '[' or ']'
                ? character
                : '_').ToArray()).Trim(' ', '.');
        if (name.Length > 180)
        {
            var extension = Path.GetExtension(name);
            var stem = Path.GetFileNameWithoutExtension(name);
            name = stem[..Math.Min(stem.Length, Math.Max(1, 180 - extension.Length))] + extension;
        }
        return name is "." or ".." ? string.Empty : name;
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

    private static void Enqueue(
        string url,
        string? userAgent,
        string? contentDisposition,
        string? mimeType,
        string? subfolderOverride = null)
    {
        try
        {
            if (!System.Uri.TryCreate(url, UriKind.Absolute, out var parsedAddress) ||
                (parsedAddress.Scheme != System.Uri.UriSchemeHttps && parsedAddress.Scheme != System.Uri.UriSchemeHttp))
                throw new InvalidOperationException("Можно загружать только файлы по HTTP или HTTPS.");

            var manager = GetManager() ?? throw new InvalidOperationException("Системный диспетчер загрузок недоступен.");
            var fileName = URLUtil.GuessFileName(url, contentDisposition, mimeType);
            fileName = SanitizeFileName(fileName);
            if (string.IsNullOrWhiteSpace(fileName))
                fileName = "download-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");

            var settings = MobileBrowserSettings.Load();
            var folder = MobileBrowserSettings.NormalizeDownloadsSubfolder(
                subfolderOverride ?? settings.DownloadsSubfolder);
            fileName = FindAvailableFileName(fileName, folder);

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
                request.SetDestinationInExternalPublicDir(Android.OS.Environment.DirectoryDownloads, folder + "/" + fileName);
            else
                request.SetDestinationInExternalFilesDir(Platform.AppContext, Android.OS.Environment.DirectoryDownloads, folder + "/" + fileName);

            var id = manager.Enqueue(request);
            if (id <= 0)
                throw new InvalidOperationException("Системный диспетчер не принял загрузку.");
            var tracked = LoadTracked();
            tracked.RemoveAll(item => item.Id == id);
            tracked.Add(new TrackedDownload(
                id,
                fileName,
                url,
                string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType,
                userAgent,
                folder));
            SaveTracked(tracked);
        }
        catch (Exception ex)
        {
            DownloadFailed?.Invoke(ex.Message);
        }
    }

    private static Android.Net.Uri? FindMediaStoreDownloadUri(string fileName, string folder)
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.Q)
            return null;

        var collection = Android.Net.Uri.Parse("content://media/external/downloads");
        using var cursor = Platform.AppContext.ContentResolver?.Query(
            collection,
            ["_id"],
            "relative_path = ? AND _display_name = ?",
            [$"{Android.OS.Environment.DirectoryDownloads}/{folder}/", fileName],
            null);
        if (cursor?.MoveToFirst() != true)
            return null;

        var id = cursor.GetLong(0);
        return Android.Content.ContentUris.WithAppendedId(collection, id);
    }

    private static string FindAvailableFileName(string fileName, string folder)
    {
        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var trackedNames = LoadTracked()
            .Select(item => item.Title)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var context = Platform.AppContext;

        for (var index = 0; index < 500; index++)
        {
            var candidate = index == 0 ? fileName : $"{stem} ({index}){extension}";
            if (trackedNames.Contains(candidate))
                continue;

            if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
            {
                var collection = Android.Net.Uri.Parse("content://media/external/downloads");
                using var cursor = context.ContentResolver?.Query(
                    collection,
                    ["_id"],
                    "relative_path = ? AND _display_name = ?",
                    [$"{Android.OS.Environment.DirectoryDownloads}/{folder}/", candidate],
                    null);
                if (cursor?.MoveToFirst() == true)
                    continue;
            }
            else
            {
#pragma warning disable CA1416
                var root = Android.OS.Environment.GetExternalStoragePublicDirectory(Android.OS.Environment.DirectoryDownloads);
#pragma warning restore CA1416
                var path = Path.Combine(root?.AbsolutePath ?? string.Empty, folder, candidate);
                if (File.Exists(path))
                    continue;
            }

            return candidate;
        }

        throw new IOException("Не удалось подобрать свободное имя файла.");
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
