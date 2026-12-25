namespace ThreeRad.Mobile;

internal enum MobileClearRange
{
    Hour,
    Day,
    Week,
    All
}

internal sealed record MobileClearOptions(
    bool History,
    bool Cookies,
    bool Cache,
    bool SiteData,
    bool Permissions,
    bool Passwords,
    bool Downloads,
    MobileClearRange Range);

/// <summary>
/// Single entry point for "Clear Browsing Data". Each category is cleared independently.
/// Time range applies to history only. Android WebView does not expose per-time-range deletion
/// for cookies, cache or site storage, so those are cleared in full when selected. The UI states
/// this explicitly.
/// </summary>
internal static class MobileBrowserDataCleaner
{
    public static TimeSpan? ToWindow(MobileClearRange range) => range switch
    {
        MobileClearRange.Hour => TimeSpan.FromHours(1),
        MobileClearRange.Day => TimeSpan.FromDays(1),
        MobileClearRange.Week => TimeSpan.FromDays(7),
        _ => null
    };

    public static async Task<IReadOnlyList<string>> ClearAsync(
        MobileClearOptions options,
        MobileHistoryStore history,
        MobilePasswordVault passwords)
    {
        var done = new List<string>();

        if (options.History)
        {
            var window = ToWindow(options.Range);
            if (window is { } span)
                await history.ClearSinceAsync(DateTimeOffset.UtcNow - span);
            else
                await history.ClearAsync();
            done.Add("история");
        }

        if (options.Cookies)
        {
            ClearCookies();
            done.Add("cookies и вход в аккаунты");
        }

        if (options.Cache)
        {
            MobileBrowserDataEvents.RequestClearWebViewCache();
            done.Add("кэш");
        }

        if (options.SiteData)
        {
            ClearSiteStorage();
            done.Add("данные сайтов");
        }

        if (options.Permissions)
        {
            var store = MobileSitePermissionStore.Load();
            store.ClearSiteOverrides();
            done.Add("разрешения сайтов");
        }

        // Passwords and download records are not time-scoped; they are cleared only for "All time".
        if (options.Passwords && options.Range == MobileClearRange.All)
        {
            foreach (var entry in await passwords.GetAllAsync())
                await passwords.DeleteAsync(entry);
            done.Add("сохранённые пароли");
        }

        if (options.Downloads && options.Range == MobileClearRange.All)
        {
            // Removes the 3rad download list only. Files already saved to the device are kept.
            MobileDownloadService.ClearList();
            done.Add("список загрузок");
        }

        return done;
    }

    private static void ClearCookies()
    {
#if ANDROID
        try
        {
            var manager = Android.Webkit.CookieManager.Instance;
            manager?.RemoveAllCookies(null);
            manager?.Flush();
        }
        catch { }
#endif
    }

    private static void ClearSiteStorage()
    {
#if ANDROID
        try { Android.Webkit.WebStorage.Instance?.DeleteAllData(); }
        catch { }
#endif
    }
}
