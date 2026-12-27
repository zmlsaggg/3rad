namespace ThreeRad.Services;

/// <summary>
/// Removes click and campaign tracking parameters (utm_*, fbclid, gclid, …) from a web address before the
/// page loads. Only these well-known names are removed; every other parameter stays, so sites keep working.
/// </summary>
internal static class TrackingParameters
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "dclid", "gbraid", "wbraid", "msclkid", "yclid", "igshid",
        "mc_eid", "mc_cid", "_hsenc", "_hsmi", "mkt_tok", "vero_id",
    };

    /// <summary>The address without tracking parameters, or null when there is nothing to remove.</summary>
    public static string? Strip(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;

        var queryStart = url.IndexOf('?', StringComparison.Ordinal);
        if (queryStart < 0)
            return null;

        var fragmentStart = url.IndexOf('#', queryStart, StringComparison.Ordinal);
        var queryEnd = fragmentStart >= 0 ? fragmentStart : url.Length;
        var fragment = fragmentStart >= 0 ? url[fragmentStart..] : string.Empty;

        var parts = url[(queryStart + 1)..queryEnd].Split('&', StringSplitOptions.RemoveEmptyEntries);
        var kept = parts.Where(part => !IsTracking(part)).ToArray();
        if (kept.Length == parts.Length)
            return null;

        var query = kept.Length == 0 ? string.Empty : "?" + string.Join('&', kept);
        return url[..queryStart] + query + fragment;
    }

    private static bool IsTracking(string part)
    {
        var equals = part.IndexOf('=', StringComparison.Ordinal);
        var name = equals >= 0 ? part[..equals] : part;
        return name.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) || Names.Contains(name);
    }
}
