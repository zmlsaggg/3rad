using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace ThreeRad;

// Privacy settings: cookies grouped by the site that set them, with removal per site.
public partial class MainWindow
{
    private async Task PostCookieSitesAsync(CoreWebView2 core)
    {
        var cookies = await core.CookieManager.GetCookiesAsync(string.Empty);
        var sites = cookies
            .GroupBy(cookie => NormalizeCookieDomain(cookie.Domain), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Key.Length > 0)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new { domain = group.Key, count = group.Count() })
            .ToArray();
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "cookieSites", sites }));
    }

    /// <summary>
    /// Removes the cookies whose domain is exactly this one. Subdomains are listed separately, so removing
    /// one site's cookies does not sign the user out of others.
    /// </summary>
    private static async Task DeleteSiteCookiesAsync(CoreWebView2 core, string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
            return;
        var target = NormalizeCookieDomain(domain);
        if (target.Length == 0)
            return;

        var manager = core.CookieManager;
        foreach (var cookie in await manager.GetCookiesAsync(string.Empty))
        {
            if (string.Equals(NormalizeCookieDomain(cookie.Domain), target, StringComparison.OrdinalIgnoreCase))
                manager.DeleteCookie(cookie);
        }
    }

    private static string NormalizeCookieDomain(string? domain) =>
        (domain ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
}
