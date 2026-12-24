using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Themes;

namespace ThreeRad.Services;

/// <summary>
/// Serves the start and settings pages from the app's resources under a private address. Real
/// addresses keep Back, Forward and Reload working, unlike pages loaded from a string.
/// </summary>
internal static class InternalPages
{
    // An IP literal: WebView2 waits for DNS on host names even though the request never leaves the app.
    private const string Origin = "https://0.0.0.1/";
    private const string HostMarker = "<!--3rad:host-->";

    public const string StartUrl = Origin;
    public const string SettingsUrl = Origin + "settings";
    public const string SettingsAddress = "3rad://settings";
    public const string Filter = Origin + "*";

    private static readonly Dictionary<string, (string Resource, string ContentType)> Files = new()
    {
        ["/"] = ("Pages/index.html", "text/html; charset=utf-8"),
        ["/settings"] = ("Pages/settings.html", "text/html; charset=utf-8"),
        ["/base.css"] = ("Pages/base.css", "text/css; charset=utf-8"),
        ["/noise.png"] = ("Pages/noise.png", "image/png"),
        ["/logo.png"] = ("branding/3rad-icon.png", "image/png")
    };

    public static bool IsInternal(string? url) =>
        url is not null && url.StartsWith(Origin, StringComparison.OrdinalIgnoreCase);

    public static bool IsSettings(string? url) =>
        url is not null && url.StartsWith(SettingsUrl, StringComparison.OrdinalIgnoreCase);

    public static bool IsStartPage(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host == "0.0.0.1" &&
        uri.AbsolutePath == "/";

    /// <summary>What the address field shows for a page.</summary>
    public static string GetAddress(string url) =>
        IsSettings(url) ? SettingsAddress : IsInternal(url) ? string.Empty : url;

    public static CoreWebView2WebResourceResponse CreateResponse(
        CoreWebView2Environment environment,
        string url,
        PagePalette palette,
        string searchTemplate)
    {
        if (!Files.TryGetValue(new Uri(url).AbsolutePath, out var file))
            return environment.CreateWebResourceResponse(Stream.Null, 404, "Not Found", string.Empty);

        var content = Read(file.Resource);
        if (file.ContentType.StartsWith("text/html", StringComparison.Ordinal))
        {
            var html = Encoding.UTF8.GetString(content).Replace(HostMarker, BuildHostHead(palette, searchTemplate));
            content = Encoding.UTF8.GetBytes(html);
        }

        // no-store: Back must render the current theme. frame-ancestors: sites cannot embed settings.
        return environment.CreateWebResourceResponse(
            new MemoryStream(content), 200, "OK",
            $"Content-Type: {file.ContentType}\r\n" +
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
