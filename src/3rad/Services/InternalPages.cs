using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Themes;

namespace ThreeRad.Services;

/// <summary>
/// Serves the browser's own pages from the app's resources under a private address. Real addresses
/// keep Back, Forward and Reload working, unlike pages loaded from a string.
/// </summary>
internal static class InternalPages
{
    // Settings and extensions use a scheme of our own: extensions and their filter lists only work on web
    // addresses, so they can neither block nor change these pages. It cannot be "3rad" because a scheme
    // has to start with a letter.
    private const string Scheme = "threerad";
    private const string Origin = Scheme + "://app/";

    // The start page loads a third-party script for image generation, so it must not share an origin with
    // the pages that control the browser. That service also accepts only web addresses for signing in.
    // An IP literal: WebView2 waits for DNS on host names even though the request never leaves the app.
    // Not 0.0.0.1: EasyPrivacy blocks it.
    public const string StartUrl = "https://0.3.3.3/";

    private const string ExtensionIconPath = "/extension-icon/";
    private const string HostMarker = "<!--3rad:host-->";

    public const string SettingsUrl = Origin + "settings";
    public const string ExtensionsUrl = Origin + "extensions";
    public const string DownloadsUrl = Origin + "downloads";
    public const string HistoryUrl = Origin + "history";
    public const string StoreUrl = Origin + "store";
    public const string BookmarksUrl = Origin + "bookmarks";
    public const string FlagsUrl = Origin + "flags";
    public const string AssistantUrl = Origin + "assistant";
    // The 3rad search: answered by a built-in page, so no outside site is asked for results.
    public const string SearchUrl = Origin + "search";
    private const string SearchAddress = "3rad://search";
    private const string OwnSearchPrefix = "https://zmlsaggg.github.io/3rad/";
    // Shown instead of WebView2's own error page, which carries Microsoft Edge branding.
    public const string ErrorUrl = Origin + "error";
    private const string SettingsAddress = "3rad://settings";
    private const string ExtensionsAddress = "3rad://extensions";
    private const string DownloadsAddress = "3rad://downloads";
    private const string HistoryAddress = "3rad://history";
    private const string StoreAddress = "3rad://store";
    private const string BookmarksAddress = "3rad://bookmarks";
    private const string FlagsAddress = "3rad://flags";
    private const string AssistantAddress = "3rad://assistant";
    public static readonly string[] Filters = [StartUrl + "*", Origin + "*"];

    private static readonly Dictionary<string, string> Pages = new()
    {
        [StartUrl] = "Pages/index.html",
        [SettingsUrl] = "Pages/settings.html",
        [ExtensionsUrl] = "Pages/extensions.html",
        [DownloadsUrl] = "Pages/downloads.html",
        [HistoryUrl] = "Pages/history.html",
        [StoreUrl] = "Pages/store.html",
        [BookmarksUrl] = "Pages/bookmarks.html",
        [FlagsUrl] = "Pages/flags.html",
        [SearchUrl] = "Pages/search.html",
        [AssistantUrl] = "Pages/assistant.html",
        [ErrorUrl] = "Pages/error.html"
    };

    private static readonly Dictionary<string, (string Resource, string ContentType)> Files = new()
    {
        ["/controls.css"] = ("Pages/controls.css", "text/css; charset=utf-8"),
        ["/base.css"] = ("Pages/base.css", "text/css; charset=utf-8"),
        ["/noise.png"] = ("Pages/noise.png", "image/png"),
        ["/logo-badge.png"] = ("Pages/logo-badge.png", "image/png"),
        ["/logo.png"] = ("branding/3rad-logo-full.png", "image/png"),
        ["/home-logo.png"] = ("branding/3rad-home-logo.png", "image/png")
    };

    public static CoreWebView2CustomSchemeRegistration CreateScheme() =>
        new(Scheme) { HasAuthorityComponent = true, TreatAsSecure = true };

    public static bool IsStart(string? url) =>
        IsExactWebAddress(url, StartUrl);

    public static bool IsInternal(string? url) =>
        IsStart(url) || IsStartAsset(url) ||
        IsSettings(url) || IsExtensions(url) || IsDownloads(url) ||
        IsHistory(url) || IsStore(url) || IsBookmarks(url) || IsFlags(url) || IsAssistant(url) || IsError(url) || IsSearch(url) || IsInternalAsset(url);

    private static bool IsStartAsset(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !Uri.TryCreate(StartUrl, UriKind.Absolute, out var trusted) ||
            !uri.Scheme.Equals(trusted.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals(trusted.Host, StringComparison.OrdinalIgnoreCase) ||
            uri.Port != trusted.Port || !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        return Files.ContainsKey(uri.AbsolutePath);
    }

    public static bool IsSettings(string? url) => IsExactInternalPage(url, "settings");
    public static bool IsExtensions(string? url) => IsExactInternalPage(url, "extensions");
    public static bool IsDownloads(string? url) => IsExactInternalPage(url, "downloads");
    public static bool IsHistory(string? url) => IsExactInternalPage(url, "history");
    public static bool IsStore(string? url) => IsExactInternalPage(url, "store");
    public static bool IsBookmarks(string? url) => IsExactInternalPage(url, "bookmarks");
    public static bool IsFlags(string? url) => IsExactInternalPage(url, "flags");
    public static bool IsError(string? url) => IsExactInternalPage(url, "error");
    public static bool IsAssistant(string? url) => IsExactInternalPage(url, "assistant");
    public static bool IsSearch(string? url) => IsExactInternalPage(url, "search");

    /// <summary>
    /// WebView2 and Chromium-based links can point at the browser's own pages (edge://, chrome://, msedge://).
    /// Those pages carry Microsoft Edge branding and do not exist in 3rad, so each one is replaced with the 3rad
    /// page for the same purpose, or with the start page. Returns null for every other address.
    /// </summary>
    public static string? BrowserEnginePageReplacement(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;
        if (uri.Scheme is not ("edge" or "msedge" or "microsoft-edge" or "chrome"))
            return null;
        return uri.Host.ToLowerInvariant() switch
        {
            "downloads" => DownloadsUrl,
            "history" => HistoryUrl,
            "settings" => SettingsUrl,
            "extensions" => ExtensionsUrl,
            "bookmarks" => BookmarksUrl,
            "flags" => FlagsUrl,
            _ => StartUrl
        };
    }

    /// <summary>
    /// The built-in search page for a link to the 3rad search (https://zmlsaggg.github.io/3rad/?q=...),
    /// or null when the link is not one. The query is taken from the link, nothing is sent anywhere else.
    /// </summary>
    public static string? OwnSearchDestination(string? url)
    {
        if (string.IsNullOrEmpty(url) || !url.StartsWith(OwnSearchPrefix, StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!part.StartsWith("q=", StringComparison.Ordinal))
                continue;
            var text = Uri.UnescapeDataString(part[2..].Replace('+', ' ')).Trim();
            return text.Length == 0 ? null : SearchUrl + "?q=" + Uri.EscapeDataString(text);
        }
        return null;
    }

    private static bool IsExactInternalPage(string? value, string page) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase) &&
        uri.Host.Equals("app", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.Equals("/" + page, StringComparison.Ordinal) &&
        string.IsNullOrEmpty(uri.UserInfo);

    private static bool IsExactWebAddress(string? value, string expected) =>
        Uri.TryCreate(value, UriKind.Absolute, out var actual) &&
        Uri.TryCreate(expected, UriKind.Absolute, out var trusted) &&
        actual.Scheme.Equals(trusted.Scheme, StringComparison.OrdinalIgnoreCase) &&
        actual.Host.Equals(trusted.Host, StringComparison.OrdinalIgnoreCase) &&
        actual.Port == trusted.Port &&
        actual.AbsolutePath == trusted.AbsolutePath &&
        string.IsNullOrEmpty(actual.UserInfo);

    private static bool IsInternalAsset(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals("app", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        return Files.ContainsKey(uri.AbsolutePath) ||
               uri.AbsolutePath.StartsWith(ExtensionIconPath, StringComparison.Ordinal);
    }

    /// <summary>What the address field shows for a page.</summary>
    public static string GetAddress(string url) =>
        IsSettings(url) ? SettingsAddress
        : IsExtensions(url) ? ExtensionsAddress
        : IsDownloads(url) ? DownloadsAddress
        : IsHistory(url) ? HistoryAddress
        : IsStore(url) ? StoreAddress
        : IsBookmarks(url) ? BookmarksAddress
        : IsFlags(url) ? FlagsAddress
        : IsAssistant(url) ? AssistantAddress
        : IsSearch(url) ? SearchAddress
        : IsInternal(url) ? string.Empty : url;

    /// <returns>The page that <see cref="GetAddress"/> shows as the given address, or null.</returns>
    public static string? FindByAddress(string address) =>
        address.Equals(SettingsAddress, StringComparison.OrdinalIgnoreCase) ? SettingsUrl
        : address.Equals(ExtensionsAddress, StringComparison.OrdinalIgnoreCase) ? ExtensionsUrl
        : address.Equals(DownloadsAddress, StringComparison.OrdinalIgnoreCase) ? DownloadsUrl
        : address.Equals(HistoryAddress, StringComparison.OrdinalIgnoreCase) ? HistoryUrl
        : address.Equals(StoreAddress, StringComparison.OrdinalIgnoreCase) ? StoreUrl
        : address.Equals(BookmarksAddress, StringComparison.OrdinalIgnoreCase) ? BookmarksUrl
        : address.Equals(AssistantAddress, StringComparison.OrdinalIgnoreCase) ? AssistantUrl
        : address.Equals(SearchAddress, StringComparison.OrdinalIgnoreCase) ? SearchUrl
        : address.Equals(FlagsAddress, StringComparison.OrdinalIgnoreCase) ||
          address.Equals("about:flags", StringComparison.OrdinalIgnoreCase) ? FlagsUrl
        : null;

    public static CoreWebView2WebResourceResponse CreateResponse(
        CoreWebView2Environment environment,
        string url,
        PagePalette palette,
        string searchTemplate,
        Func<string, string?> findExtensionIcon)
    {
        var address = new Uri(url);
        var path = address.AbsolutePath;
        if (path.StartsWith(ExtensionIconPath, StringComparison.Ordinal) &&
            findExtensionIcon(path[ExtensionIconPath.Length..]) is { } icon)
            return environment.CreateWebResourceResponse(
                new MemoryStream(File.ReadAllBytes(icon)), 200, "OK", "Content-Type: image/png");

        byte[] content;
        string contentType;
        if (Pages.TryGetValue(address.GetLeftPart(UriPartial.Path), out var page))
        {
            content = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Read(page))
                .Replace(HostMarker, BuildHostHead(palette, searchTemplate)));
            contentType = "text/html; charset=utf-8";
        }
        else if (Files.TryGetValue(path, out var file))
        {
            content = Read(file.Resource);
            contentType = file.ContentType;
        }
        else
        {
            return environment.CreateWebResourceResponse(Stream.Null, 404, "Not Found", string.Empty);
        }

        // no-store: Back must render the current theme. frame-ancestors: sites cannot embed settings.
        return environment.CreateWebResourceResponse(
            new MemoryStream(content), 200, "OK",
            $"Content-Type: {contentType}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Referrer-Policy: no-referrer\r\n" +
            BuildContentSecurityPolicy(address.GetLeftPart(UriPartial.Path)));
    }

    private static string BuildContentSecurityPolicy(string address)
    {
        if (IsStart(address))
        {
            // The start page deliberately loads third-party image providers. Keep that surface
            // separate, but disable plugin objects, base-URL rewriting and framing.
            return "Content-Security-Policy: img-src 'self' data: https:; object-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        }

        var imageSources = IsExtensions(address) || IsStore(address) || IsBookmarks(address)
            ? "'self' data: https:"
            : "'self' data:";
        return "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; " +
               "style-src 'self' 'unsafe-inline'; img-src " + imageSources + "; font-src 'self' data:; " +
               "connect-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
    }

    private static string BuildHostHead(PagePalette palette, string searchTemplate)
    {
        var variables = string.Join(" ", palette.CssVariables.Select(item => $"{item.Key}: {item.Value};"));
        var host = JsonSerializer.Serialize(new
        {
            searchUrl = searchTemplate,
            nativeImageGeneration = true
        });
        return $"<style>:root {{ color-scheme: {palette.ColorScheme}; {variables} }}</style>" +
               $"<script>window.threeRad = {host};</script>" +
               WallpaperScript;
    }

    /// <summary>
    /// The theme's pattern for every built-in page, the same way the start page takes it: the browser sends the tile
    /// as a PNG address and the page draws it behind its content (base.css). Runs before the page's own scripts.
    /// </summary>
    private const string WallpaperScript = """
        <script>
        (function () {
          const names = ['--wallpaper-image', '--wallpaper-size', '--wallpaper-shift', '--wallpaper-animation', '--wallpaper-opacity'];
          let shimmerKey = '', shimmerTimer = 0, shimmerFrames = [];
          function stopShimmer() { if (shimmerTimer) clearInterval(shimmerTimer); shimmerTimer = 0; }
          function applyShimmer(shimmer) {
            const root = document.documentElement;
            const hex = /^#[0-9a-f]{6}$/i.test(shimmer.page) ? shimmer.page : '#1b1b1b';
            const grain = Math.min(Math.max(Number(shimmer.grain) || 0, 0), 0.3);
            const key = hex + ':' + grain;
            if (key !== shimmerKey) {
              shimmerKey = key;
              const base = [1, 3, 5].map(i => parseInt(hex.substr(i, 2), 16));
              shimmerFrames = [];
              for (let f = 0; f < 8; f++) {
                const canvas = document.createElement('canvas');
                canvas.width = canvas.height = 96;
                const ctx = canvas.getContext('2d');
                const image = ctx.createImageData(96, 96);
                for (let i = 0; i < image.data.length; i += 4) {
                  const target = Math.random() < 0.5 ? 0 : 255;
                  const amount = Math.random() * grain;
                  for (let c = 0; c < 3; c++) image.data[i + c] = base[c] + (target - base[c]) * amount;
                  image.data[i + 3] = 255;
                }
                ctx.putImageData(image, 0, 0);
                shimmerFrames.push('url("' + canvas.toDataURL('image/png') + '")');
              }
            }
            stopShimmer();
            root.style.setProperty('--wallpaper-image', shimmerFrames[0]);
            root.style.setProperty('--wallpaper-size', '96px 96px');
            root.style.setProperty('--wallpaper-shift', '0px 0px');
            root.style.setProperty('--wallpaper-animation', 'none');
            root.style.setProperty('--wallpaper-opacity', '1');
            if (matchMedia('(prefers-reduced-motion: reduce)').matches) return;
            let index = 0;
            shimmerTimer = setInterval(() => {
              index = (index + 1) % shimmerFrames.length;
              root.style.setProperty('--wallpaper-image', shimmerFrames[index]);
            }, Math.min(Math.max(Number(shimmer.interval) || 120, 60), 1000));
          }
          function applyWallpaper(wallpaper) {
            const root = document.documentElement;
            if (wallpaper && wallpaper.shimmer && typeof wallpaper.shimmer === 'object') {
              applyShimmer(wallpaper.shimmer);
              return;
            }
            stopShimmer();
            if (!wallpaper || typeof wallpaper.image !== 'string' || !/^data:image\/png;base64,[A-Za-z0-9+/=]{1,200000}$/.test(wallpaper.image)) {
              names.forEach(name => root.style.removeProperty(name));
              return;
            }
            const tile = Math.min(Math.max(Number(wallpaper.tile) || 48, 8), 256);
            const dx = Math.min(Math.max(Number(wallpaper.dx) || 0, -4), 4) * tile;
            const dy = Math.min(Math.max(Number(wallpaper.dy) || 0, -4), 4) * tile;
            const seconds = Math.min(Math.max(Number(wallpaper.seconds) || 0, 0), 120);
            root.style.setProperty('--wallpaper-image', 'url("' + wallpaper.image + '")');
            root.style.setProperty('--wallpaper-size', tile + 'px ' + tile + 'px');
            root.style.setProperty('--wallpaper-shift', dx + 'px ' + dy + 'px');
            root.style.setProperty('--wallpaper-animation', seconds > 0 ? 'wallpaper-drift ' + seconds + 's linear infinite' : 'none');
            root.style.setProperty('--wallpaper-opacity', '1');
          }
          window.threeRadApplyWallpaper = applyWallpaper;
          window.chrome?.webview?.addEventListener('message', event => {
            const data = event.data || {};
            if (data.type === 'theme') applyWallpaper(data.wallpaper);
          });
        })();
        </script>
        """;

    private static byte[] Read(string resource)
    {
        using var stream = Application.GetResourceStream(
            new Uri("pack://application:,,,/" + resource))!.Stream;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
