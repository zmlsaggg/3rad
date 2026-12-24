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
    private const string SettingsAddress = "3rad://settings";
    private const string ExtensionsAddress = "3rad://extensions";
    private const string DownloadsAddress = "3rad://downloads";
    private const string HistoryAddress = "3rad://history";
    private const string StoreAddress = "3rad://store";
    public static readonly string[] Filters = [StartUrl + "*", Origin + "*"];

    private static readonly Dictionary<string, string> Pages = new()
    {
        [StartUrl] = "Pages/index.html",
        [SettingsUrl] = "Pages/settings.html",
        [ExtensionsUrl] = "Pages/extensions.html",
        [DownloadsUrl] = "Pages/downloads.html",
        [HistoryUrl] = "Pages/history.html",
        [StoreUrl] = "Pages/store.html"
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
        url is not null && url.StartsWith(StartUrl, StringComparison.OrdinalIgnoreCase);

    public static bool IsInternal(string? url) =>
        IsStart(url) || url is not null && url.StartsWith(Origin, StringComparison.OrdinalIgnoreCase);

    public static bool IsSettings(string? url) =>
        url is not null && url.StartsWith(SettingsUrl, StringComparison.OrdinalIgnoreCase);

    public static bool IsExtensions(string? url) =>
        url is not null && url.StartsWith(ExtensionsUrl, StringComparison.OrdinalIgnoreCase);

    public static bool IsDownloads(string? url) =>
        url is not null && url.StartsWith(DownloadsUrl, StringComparison.OrdinalIgnoreCase);

    public static bool IsHistory(string? url) =>
        url is not null && url.StartsWith(HistoryUrl, StringComparison.OrdinalIgnoreCase);

    public static bool IsStore(string? url) =>
        url is not null && url.StartsWith(StoreUrl, StringComparison.OrdinalIgnoreCase);

    /// <summary>What the address field shows for a page.</summary>
    public static string GetAddress(string url) =>
        IsSettings(url) ? SettingsAddress
        : IsExtensions(url) ? ExtensionsAddress
        : IsDownloads(url) ? DownloadsAddress
        : IsHistory(url) ? HistoryAddress
        : IsStore(url) ? StoreAddress
        : IsInternal(url) ? string.Empty : url;

    /// <returns>The page that <see cref="GetAddress"/> shows as the given address, or null.</returns>
    public static string? FindByAddress(string address) =>
        address.Equals(SettingsAddress, StringComparison.OrdinalIgnoreCase) ? SettingsUrl
        : address.Equals(ExtensionsAddress, StringComparison.OrdinalIgnoreCase) ? ExtensionsUrl
        : address.Equals(DownloadsAddress, StringComparison.OrdinalIgnoreCase) ? DownloadsUrl
        : address.Equals(HistoryAddress, StringComparison.OrdinalIgnoreCase) ? HistoryUrl
        : address.Equals(StoreAddress, StringComparison.OrdinalIgnoreCase) ? StoreUrl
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
            "Content-Security-Policy: frame-ancestors 'none'");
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
               $"<script>window.threeRad = {host};</script>";
    }

    private static byte[] Read(string resource)
    {
        using var stream = Application.GetResourceStream(
            new Uri("pack://application:,,,/" + resource))!.Stream;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
