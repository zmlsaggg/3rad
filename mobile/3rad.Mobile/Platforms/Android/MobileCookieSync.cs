using System.Globalization;
using Android.Webkit;
using ThreeRad.Sync;

namespace ThreeRad.Mobile;

internal static class MobileCookieSync
{
    public static IReadOnlyList<SyncCookie> Export(IEnumerable<string> urls)
    {
        var manager = CookieManager.Instance;
        if (manager is null)
            return [];
        var result = new List<SyncCookie>();
        var now = DateTime.UtcNow;
        foreach (var url in urls.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                continue;
            var header = manager.GetCookie(url);
            if (string.IsNullOrWhiteSpace(header))
                continue;

            foreach (var pair in header.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var separator = pair.IndexOf('=');
                if (separator <= 0)
                    continue;
                var name = pair[..separator].Trim();
                var value = pair[(separator + 1)..].Trim();
                if (name.Length == 0)
                    continue;

                result.Add(new SyncCookie(
                    name,
                    value,
                    uri.IdnHost,
                    DefaultPath(uri.AbsolutePath),
                    uri.Scheme == Uri.UriSchemeHttps,
                    true, // Conservative: native CookieManager does not expose HttpOnly metadata.
                    true, // Expiry/session metadata is not exposed by the public Android WebView API.
                    1,
                    null,
                    now,
                    url));
            }
        }
        return result
            .GroupBy(item => item.Domain + "\n" + item.Path + "\n" + item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.UpdatedUtc).First())
            .ToArray();
    }

    public static void Import(IEnumerable<SyncCookie> cookies)
    {
        var manager = CookieManager.Instance;
        if (manager is null)
            return;
        foreach (var cookie in cookies)
        {
            var sourceUrl = !string.IsNullOrWhiteSpace(cookie.SourceUrl)
                ? cookie.SourceUrl
                : $"{(cookie.IsSecure ? "https" : "http")}://{cookie.Domain.TrimStart('.')}{cookie.Path}";
            if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                continue;

            var parts = new List<string>
            {
                $"{cookie.Name}={cookie.Value}",
                "Path=" + (cookie.Path.StartsWith('/') ? cookie.Path : "/" + cookie.Path),
                "SameSite=" + SameSiteName(cookie.SameSite)
            };
            if (cookie.IsSecure || cookie.SameSite == 0) parts.Add("Secure");
            if (cookie.IsHttpOnly) parts.Add("HttpOnly");
            if (!cookie.IsSession && cookie.ExpiresUtc is { } expiry)
                parts.Add("Expires=" + expiry.ToUniversalTime().ToString("R", CultureInfo.InvariantCulture));

            try { manager.SetCookie(uri.ToString(), string.Join("; ", parts)); }
            catch { /* Skip a cookie rejected by Android's native cookie policy. */ }
        }
        manager.Flush();
    }

    private static string DefaultPath(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/')
            return "/";
        var lastSlash = path.LastIndexOf('/');
        return lastSlash <= 0 ? "/" : path[..lastSlash];
    }

    private static string SameSiteName(int value) => value switch
    {
        2 => "Strict",
        0 => "None",
        _ => "Lax"
    };
}
