using ThreeRad.Shared;
using ThreeRad.Themes;

namespace ThreeRad.Services;

internal sealed record SearchEngine(string Id, string Name, string Category, string UrlTemplate);

internal static class SearchEngines
{
    public static IReadOnlyList<SearchEngine> All { get; } =
        SharedSearchEngineCatalog.All
            .Select(engine => new SearchEngine(engine.Id, engine.Name, engine.Category, engine.UrlTemplate))
            .ToArray();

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
