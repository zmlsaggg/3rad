using ThreeRad.Shared;
using ThreeRad.Themes;

namespace ThreeRad.Services;

internal sealed record SearchEngine(string Id, string Name, string Category, string UrlTemplate);

internal static class SearchEngines
{
    private static IReadOnlyList<SearchEngine> _custom = [];

    /// <summary>Built-in engines followed by the user's own engines (category "Свои").</summary>
    public static IReadOnlyList<SearchEngine> All =>
        SharedSearchEngineCatalog.All
            .Select(engine => new SearchEngine(engine.Id, engine.Name, engine.Category, engine.UrlTemplate))
            .Concat(_custom)
            .ToArray();

    public static void SetCustom(IEnumerable<CustomSearchEngine> engines) =>
        _custom = engines.Select(engine => new SearchEngine(engine.Id, engine.Name, "Свои", engine.UrlTemplate)).ToArray();

    /// <summary>
    /// Validates a user-supplied search address. It must be http(s) and must contain the query
    /// placeholder %s (a "q" parameter is added when it does not). Returns null when invalid.
    /// </summary>
    public static string? NormalizeCustomTemplate(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
            return null;

        var template = uri.AbsoluteUri;
        if (template.Contains("%s", StringComparison.Ordinal))
            return template;
        return template + (uri.Query.Length > 0 ? "&q=%s" : "?q=%s");
    }

    public static string GetTemplate(string id, BrowserTheme theme)
    {
        var engine = All.FirstOrDefault(item => item.Id == id) ?? All[0];
        if (engine.Id != "duckduckgo")
            return engine.UrlTemplate;

        // Documented DuckDuckGo theme parameters.
        var background = ThemeColors.Hex(theme.Page);
        return $"{engine.UrlTemplate}{(theme.IsDark ? "&kae=d" : "")}&k7={background}&kj={background}";
    }

    public static string BuildUrl(string id, BrowserTheme theme, string query) =>
        GetTemplate(id, theme).Replace("%s", Uri.EscapeDataString(query), StringComparison.Ordinal);
}
