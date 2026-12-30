using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ThreeRad.Services;

public sealed record AssistantSource(string Title, string Url);

public sealed record AssistantAnswer(string? Text, IReadOnlyList<AssistantSource> Sources, string? Notice);

/// <summary>
/// AI mode: searches with the chosen search engine and asks keyless free models (no account, no key) to write
/// a short answer with numbered sources. The providers race: the first answer wins. If no model answers, the
/// search results are returned on their own.
/// </summary>
internal static class AssistantService
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    // The only providers in the free-model catalog that take no key at all (anonymous guest access).
    private static readonly (string Name, string BaseUrl, string[] Models)[] Providers =
    [
        ("Vireonix", "https://vireonix.ai/v1", ["auto"]),
        ("Kilo Gateway", "https://ai-gateway.kilo.ai/api/v1", ["kilo-auto/free"])
    ];

    // Used when the chosen engine returns too little or blocks the request.
    private const string FallbackEngineTemplate = "https://html.duckduckgo.com/html/?q=%s";
    private const int WantedResults = 6;

    private static readonly Regex Tag = new("<(/?)([a-zA-Z][a-zA-Z0-9]*)([^>]*)>|([^<]+)", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex HrefAttr = new("\\shref\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)')", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ClassAttr = new("\\sclass\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)')", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Spaces = new("\\s+", RegexOptions.Compiled);
    private static readonly string[] ResultClassHints =
        ["result__a", "b_algo", "result-title", "result-header", "result-link", "OrganicTitle", "web-result", "snippet-title", "result__title"];
    private static readonly string[] BlockMarkers = ["unusual traffic", "are you a robot", "captcha", "verify you are human"];

    public static async Task<AssistantAnswer> AnswerAsync(string query, string searchTemplate, CancellationToken ct)
    {
        var sources = await SearchAsync(searchTemplate, query, ct);
        if (sources.Count < 3)
        {
            // The chosen engine blocked or returned little: add results from the fallback engine.
            foreach (var extra in await SearchAsync(FallbackEngineTemplate, query, ct))
                if (sources.All(s => s.Url != extra.Url))
                    sources.Add(extra);
        }
        if (sources.Count == 0)
            return new AssistantAnswer(null, sources,
                "The search engine returned no results. It may be asking for a check in the browser.");

        var text = await AskModelsAsync(query, sources, ct);
        return text is null
            ? new AssistantAnswer(null, sources, "No free model is answering right now. Showing the search results.")
            : new AssistantAnswer(text, sources, null);
    }

    private static async Task<List<AssistantSource>> SearchAsync(string template, string query, CancellationToken ct)
    {
        var results = new List<AssistantSource>();
        var searchUrl = template.Replace("%s", Uri.EscapeDataString(query), StringComparison.Ordinal);
        if (!Uri.TryCreate(searchUrl, UriKind.Absolute, out var searchUri) || searchUri.Scheme != Uri.UriSchemeHttps)
            return results;

        try
        {
            // Identifies itself as 3rad: no disguise as another browser.
            using var request = new HttpRequestMessage(HttpMethod.Get, searchUri);
            request.Headers.TryAddWithoutValidation("User-Agent", "3rad-browser (AI mode)");
            request.Headers.TryAddWithoutValidation("Accept", "text/html");
            using var response = await Http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return results;

            var html = await response.Content.ReadAsStringAsync(ct);
            if (BlockMarkers.Any(marker => html.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            {
                CrashLog.Info($"AI mode: {searchUri.Host} asked for a check; results skipped");
                return results;
            }

            foreach (var candidate in ExtractResults(html))
            {
                if (!Uri.TryCreate(candidate.Href, UriKind.Absolute, out var target) || target.Scheme != Uri.UriSchemeHttps)
                    continue;
                if (target.Host.Equals(searchUri.Host, StringComparison.OrdinalIgnoreCase) ||
                    results.Any(r => r.Url.Equals(target.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var title = Spaces.Replace(WebUtility.HtmlDecode(candidate.Title), " ").Trim();
                if (title.Length < 8)
                    continue;

                results.Add(new AssistantSource(title.Length > 140 ? title[..140] : title, target.AbsoluteUri));
                if (results.Count == WantedResults)
                    break;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            CrashLog.Info($"AI mode search failed ({searchUri.Host}): {ex.GetType().Name}");
        }
        return results;
    }

    private sealed record Candidate(string Href, string Title);

    /// <summary>
    /// Walks the HTML tags and keeps links that are headings, or carry a known result class. Works on the
    /// structure of the page rather than on one long pattern, so small markup changes do not break it.
    /// </summary>
    private static List<Candidate> ExtractResults(string html)
    {
        var found = new List<Candidate>();
        var headingDepth = 0;
        var skipDepth = 0;
        string? href = null;
        var anchorIsResult = false;
        var text = new StringBuilder();

        foreach (Match token in Tag.Matches(html))
        {
            if (token.Groups[4].Success)
            {
                if (href is not null && skipDepth == 0)
                    text.Append(token.Groups[4].Value);
                continue;
            }

            var closing = token.Groups[1].Value.Length > 0;
            var name = token.Groups[2].Value.ToLowerInvariant();
            var attributes = token.Groups[3].Value;

            if (name is "script" or "style")
            {
                skipDepth = closing ? Math.Max(0, skipDepth - 1) : skipDepth + 1;
                continue;
            }
            if (name is "h1" or "h2" or "h3")
            {
                headingDepth = closing ? Math.Max(0, headingDepth - 1) : headingDepth + 1;
                continue;
            }
            if (name != "a")
                continue;

            if (closing)
            {
                if (href is not null)
                {
                    var title = text.ToString();
                    if (anchorIsResult || headingDepth > 0)
                        found.Add(new Candidate(WebUtility.HtmlDecode(UnwrapRedirect(href)), title));
                }
                href = null;
                text.Clear();
                continue;
            }

            var hrefMatch = HrefAttr.Match(attributes);
            if (!hrefMatch.Success)
                continue;
            href = hrefMatch.Groups[1].Success ? hrefMatch.Groups[1].Value : hrefMatch.Groups[2].Value;
            var classMatch = ClassAttr.Match(attributes);
            var cls = classMatch.Success ? (classMatch.Groups[1].Success ? classMatch.Groups[1].Value : classMatch.Groups[2].Value) : string.Empty;
            anchorIsResult = ResultClassHints.Any(hint => cls.Contains(hint, StringComparison.OrdinalIgnoreCase));
            text.Clear();
        }
        return found;
    }

    /// <summary>Some engines send results through a redirect that carries the real address in a parameter.</summary>
    private static string UnwrapRedirect(string href)
    {
        var value = WebUtility.HtmlDecode(href);
        if (value.StartsWith("//", StringComparison.Ordinal))
            value = "https:" + value;
        else if (value.StartsWith("/url?", StringComparison.Ordinal))
            value = "https://www.google.com" + value;
        var query = value.IndexOf('?', StringComparison.Ordinal);
        if (query < 0)
            return value;
        var parts = System.Web.HttpUtility.ParseQueryString(value[(query + 1)..]);
        var target = parts["uddg"] ?? parts["q"];
        return !string.IsNullOrEmpty(target) && Uri.IsWellFormedUriString(target, UriKind.Absolute) ? target : value;
    }

    private static async Task<string?> AskModelsAsync(string query, IReadOnlyList<AssistantSource> sources, CancellationToken ct)
    {
        var context = new StringBuilder();
        for (var i = 0; i < sources.Count; i++)
            context.Append('[').Append(i + 1).Append("] ").Append(sources[i].Title).Append('\n').Append(sources[i].Url).Append("\n\n");

        var system = "Answer the user's question using only the numbered search results. " +
                     "Cite sources as [1], [2]. If the results do not answer it, say so. Be brief.";
        var user = $"Question: {query}\n\nSearch results:\n{context}";

        // Race the providers: the first usable answer wins, the rest are cancelled.
        using var race = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = Providers.Select(p => AskProviderAsync(p.Name, p.BaseUrl, p.Models, system, user, race.Token)).ToList();
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending);
            pending.Remove(done);
            var text = await done;
            if (text is not null)
            {
                race.Cancel();
                return text;
            }
        }
        return null;
    }

    private static async Task<string?> AskProviderAsync(string name, string baseUrl, string[] models, string system, string user, CancellationToken ct)
    {
        foreach (var model in models)
        {
            try
            {
                var body = JsonSerializer.Serialize(new
                {
                    model,
                    max_tokens = 600,
                    messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } }
                });
                using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/chat/completions")
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                using var response = await Http.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                    continue;

                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
                if (!string.IsNullOrWhiteSpace(content))
                    return content.Trim();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                                       ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                CrashLog.Info($"AI mode provider {name} failed: {ex.GetType().Name}");
            }
        }
        return null;
    }
}
