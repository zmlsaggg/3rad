namespace ThreeRad.Mobile;

internal static class MobilePrivacyPolicy
{
    private static readonly HashSet<string> TrackerHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "doubleclick.net", "googlesyndication.com", "google-analytics.com",
        "googletagmanager.com", "adservice.google.com", "connect.facebook.net",
"analytics.twitter.com", "ads-twitter.com",
        "scorecardresearch.com", "quantserve.com", "hotjar.com",
        "segment.io", "mixpanel.com", "clarity.ms", "taboola.com",
        "outbrain.com", "criteo.com", "adnxs.com", "amazon-adsystem.com"
    };

    public static IReadOnlyCollection<string> KnownTrackerHosts => TrackerHosts;

    public static bool IsHttpOrHttps(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    public static bool IsOnion(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Host.EndsWith(".onion", StringComparison.OrdinalIgnoreCase);

    public static bool IsBlockedTracker(string? requestUrl, string? pageUrl, MobileBrowserSettings settings)
    {
        if (!IsHttpOrHttps(requestUrl) ||
            settings.TrackingProtectionLevel == "off" ||
            !Uri.TryCreate(requestUrl, UriKind.Absolute, out var request))
            return false;

        var host = request.Host.TrimEnd('.').ToLowerInvariant();
        var tracker = TrackerHosts.Any(domain =>
            host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));

        if (!tracker)
            return false;

        if (settings.TrackingProtectionLevel == "strict")
            return true;

        if (settings.TrackingProtectionLevel == "basic")
            return true;

        // Balanced: only block known tracker domains when requested from another site.
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var page))
            return false;

        return !request.Host.Equals(page.Host, StringComparison.OrdinalIgnoreCase);
    }
}
