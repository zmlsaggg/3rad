using ThreeRad.Themes;

namespace ThreeRad.Services;

internal sealed record SearchEngine(string Id, string Name, string UrlTemplate);

internal static class SearchEngines
{
    private const string QueryPlaceholder = "%s";

    public static IReadOnlyList<SearchEngine> All { get; } = new[]
    {
        new SearchEngine("duckduckgo", "DuckDuckGo", "https://duckduckgo.com/?q=%s"),
        new SearchEngine("google", "Google", "https://www.google.com/search?q=%s"),
        new SearchEngine("yandex", "Яндекс", "https://yandex.ru/search/?text=%s"),
        new SearchEngine("bing", "Bing", "https://www.bing.com/search?q=%s"),
        new SearchEngine("brave", "Brave", "https://search.brave.com/search?q=%s")
    };

    public static string GetTemplate(string id, BrowserTheme theme)
    {
        var engine = All.FirstOrDefault(item => item.Id == id) ?? All[0];
        if (engine.Id != "duckduckgo")
            return engine.UrlTemplate;

        // Documented color parameters: duckduckgo.com/duckduckgo-help-pages/settings/params
        var background = ThemeColors.Hex(theme.Page);
        return $"{engine.UrlTemplate}{(theme.IsDark ? "&kae=d" : "")}&k7={background}&kj={background}";
    }

    public static string BuildUrl(string id, BrowserTheme theme, string query) =>
        GetTemplate(id, theme).Replace(QueryPlaceholder, Uri.EscapeDataString(query));
}
