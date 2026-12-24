using ThreeRad.Themes;

namespace ThreeRad.Services;

internal sealed record SearchEngine(string Id, string Name, string Category, string UrlTemplate);

internal static class SearchEngines
{
    private const string QueryPlaceholder = "%s";

    // Engines are grouped for the Settings page. Keep existing IDs stable so saved preferences survive upgrades.
    public static IReadOnlyList<SearchEngine> All { get; } =
    [
        new("duckduckgo", "DuckDuckGo", "Общие", "https://duckduckgo.com/?q=%s"),
        new("google", "Google", "Общие", "https://www.google.com/search?q=%s"),
        new("yandex", "Яндекс", "Общие", "https://yandex.ru/search/?text=%s"),
        new("bing", "Bing", "Общие", "https://www.bing.com/search?q=%s"),
        new("brave", "Brave Search", "Общие", "https://search.brave.com/search?q=%s"),
        new("yahoo", "Yahoo", "Общие", "https://search.yahoo.com/search?p=%s"),
        new("mailru", "Поиск Mail.ru", "Общие", "https://go.mail.ru/search?q=%s"),
        new("rambler", "Rambler", "Общие", "https://nova.rambler.ru/search?query=%s"),
        new("aol", "AOL", "Общие", "https://search.aol.com/aol/search?q=%s"),
        new("ask", "Ask", "Общие", "https://www.ask.com/web?q=%s"),

        new("startpage", "Startpage", "Приватные", "https://www.startpage.com/sp/search?query=%s"),
        new("qwant", "Qwant", "Приватные", "https://www.qwant.com/?q=%s"),
        new("ecosia", "Ecosia", "Приватные", "https://www.ecosia.org/search?q=%s"),
        new("mojeek", "Mojeek", "Приватные", "https://www.mojeek.com/search?q=%s"),
        new("swisscows", "Swisscows", "Приватные", "https://swisscows.com/web?query=%s"),
        new("metager", "MetaGer", "Приватные", "https://metager.org/meta/meta.ger3?eingabe=%s"),
        new("searx", "SearXNG · searx.be", "Приватные", "https://searx.be/search?q=%s"),
        new("yep", "Yep", "Приватные", "https://yep.com/web?q=%s"),
        new("you", "You.com", "Приватные", "https://you.com/search?q=%s"),
        new("kagi", "Kagi", "Приватные", "https://kagi.com/search?q=%s"),

        new("naver", "Naver", "Региональные", "https://search.naver.com/search.naver?query=%s"),
        new("baidu", "Baidu", "Региональные", "https://www.baidu.com/s?wd=%s"),
        new("sogou", "Sogou", "Региональные", "https://www.sogou.com/web?query=%s"),
        new("seznam", "Seznam", "Региональные", "https://search.seznam.cz/?q=%s"),
        new("daum", "Daum", "Региональные", "https://search.daum.net/search?w=tot&q=%s"),
        new("goo", "Goo", "Региональные", "https://search.goo.ne.jp/web.jsp?MT=%s"),

        new("wikipedia", "Wikipedia", "Специализированные", "https://en.wikipedia.org/w/index.php?search=%s"),
        new("wikipedia-ru", "Википедия · RU", "Специализированные", "https://ru.wikipedia.org/w/index.php?search=%s"),
        new("github", "GitHub", "Специализированные", "https://github.com/search?q=%s"),
        new("stackoverflow", "Stack Overflow", "Специализированные", "https://stackoverflow.com/search?q=%s"),
        new("reddit", "Reddit", "Специализированные", "https://www.reddit.com/search/?q=%s"),
        new("youtube", "YouTube", "Специализированные", "https://www.youtube.com/results?search_query=%s"),
        new("scholar", "Google Scholar", "Специализированные", "https://scholar.google.com/scholar?q=%s"),
        new("pubmed", "PubMed", "Специализированные", "https://pubmed.ncbi.nlm.nih.gov/?term=%s"),
        new("semantic-scholar", "Semantic Scholar", "Специализированные", "https://www.semanticscholar.org/search?q=%s"),
        new("arxiv", "arXiv", "Специализированные", "https://arxiv.org/search/?query=%s&searchtype=all"),
        new("archive", "Internet Archive", "Специализированные", "https://archive.org/search?query=%s"),
        new("mdn", "MDN", "Специализированные", "https://developer.mozilla.org/en-US/search?q=%s"),
        new("wolfram", "WolframAlpha", "Специализированные", "https://www.wolframalpha.com/input?i=%s"),

        new("ahmia", "Ahmia · Tor", "Tor", "http://juhanurmihxlp77nkq76byazcldy2hlmovfu2epvl5ankdibsot4csyd.onion/search/?q=%s"),
        new("torch", "Torch · Tor", "Tor", "http://torchsfe235y6d7wguqo6g4ucxqq7frrm5fpgkjssdhthsq4kjmmisid.onion/?q=%s")
    ];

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
        GetTemplate(id, theme).Replace(QueryPlaceholder, Uri.EscapeDataString(query), StringComparison.Ordinal);
}
