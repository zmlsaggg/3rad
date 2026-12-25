namespace ThreeRad.Mobile;

internal static class MobilePrivacyPolicy
{
    // A curated static blocklist of common advertising, analytics and tracking hosts. This is a
    // first line of defence on Android (the desktop build uses uBlock Origin Lite + Tracking
    // Prevention). For full coverage, updatable EasyList/EasyPrivacy feeds are a planned P1 upgrade;
    // see the roadmap. Requests blocked here are counted in BlockedRequestCount.
    private static readonly HashSet<string> TrackerHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "doubleclick.net", "googlesyndication.com", "google-analytics.com",
        "googletagmanager.com", "adservice.google.com", "connect.facebook.net",
        "analytics.twitter.com", "ads-twitter.com", "scorecardresearch.com",
        "quantserve.com", "hotjar.com", "segment.io", "mixpanel.com",
        "clarity.ms", "taboola.com", "outbrain.com", "criteo.com",
        "adnxs.com", "amazon-adsystem.com", "adform.net", "adition.net",
        "adscale.de", "adspirit.de", "adsrvr.org", "adtech.de",
        "advertising.com", "appnexus.com", "bat.bing.com", "beacons.gcp.gvt2.com",
        "bluekai.com", "casalemedia.com", "chartbeat.com", "clicktale.net",
        "criteo.com", "crwdcntrl.net", "dotmetrics.net", "everesttech.net",
        "exelator.com", "facebook.net", "fbcdn.net", "foursquare.com",
        "gemius.pl", "googleadservices.com", "googleads.g.doubleclick.net",
        "googletagservices.com", "innovid.com", "krxd.net", "livestream.com",
        "mathtag.com", "moatads.com", "mparticle.com", "neustar.biz",
        "newrelic.com", "openx.net", "optimizely.com", "pardot.com",
        "pixel.mathtag.com", "plausible.io", "pubmatic.com", "rubiconproject.com",
        "scorecardresearch.com", "serving-sys.com", "smartadserver.com",
        "snapchat.com", "spotx.tv", "tiktok.com", "tns-counter.ru",
        "top.mail.ru", "trustarc.com", "turn.com", "vk.com",
        "webtrends.com", "yandex.ru", "yandex.net", "ynadex.ru",
        "zedo.com", "zkcdn.com", "zopim.com"
    };

    private static long _blockedRequestCount;

    public static IReadOnlyCollection<string> KnownTrackerHosts => TrackerHosts;

    public static long BlockedRequestCount => Interlocked.Read(ref _blockedRequestCount);

    internal static void RecordBlocked() => Interlocked.Increment(ref _blockedRequestCount);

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

        if (settings.TrackingProtectionLevel is "strict" or "basic")
            return true;

        // Balanced: only block known tracker domains when requested from another site.
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var page))
            return false;

        return !request.Host.Equals(page.Host, StringComparison.OrdinalIgnoreCase);
    }
}
