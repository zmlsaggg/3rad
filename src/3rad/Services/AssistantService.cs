using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ThreeRad.Services;

public sealed record AssistantSource(string Title, string Url);

public sealed record AssistantAnswer(string? Text, IReadOnlyList<AssistantSource> Sources, string? Notice);

/// <summary>
/// AI mode: searches with the browser's chosen search engine, then asks a free model that needs no key
/// to write an answer from the results, with numbered sources. If the model is unavailable, the search
/// results are returned on their own.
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

    // Keyless, anonymous endpoints from the free-model list. Only one is listed there today; more can be added
    // here with a base URL and a model name, and are tried in order.
    private static readonly (string Name, string BaseUrl, string Model)[] Providers =
    [
        ("Vireonix", "https://vireonix.ai/v1", "auto")
    ];

    private static readonly Regex Link = new(
        "<a[^>]+href=\"(?<href>[^\"]+)\"[^>]*>(?<text>.*?)</a>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Tags = new("<[^>]+>", RegexOptions.Compiled);

    public static async Task<AssistantAnswer> AnswerAsync(string query, string searchTemplate, CancellationToken ct)
    {
        var searchUrl = searchTemplate.Replace("%s", Uri.EscapeDataString(query), StringComparison.Ordinal);
        var sources = await SearchAsync(searchUrl, ct);
        if (sources.Count == 0)
            return new AssistantAnswer(null, sources,
                "The search engine returned no results. It may be asking for a check in the browser.");

        var text = await AskModelAsync(query, sources, ct);
        return text is null
            ? new AssistantAnswer(null, sources, "No free model is answering right now. Showing the search results.")
            : new AssistantAnswer(text, sources, null);
    }

    private static async Task<List<AssistantSource>> SearchAsync(string searchUrl, CancellationToken ct)
    {
        var results = new List<AssistantSource>();
        if (!Uri.TryCreate(searchUrl, UriKind.Absolute, out var searchUri) || searchUri.Scheme != Uri.UriSchemeHttps)
            return results;

        try
        {
            // The request identifies itself as 3rad: no disguise as another browser.
            using var request = new HttpRequestMessage(HttpMethod.Get, searchUri);
            request.Headers.TryAddWithoutValidation("User-Agent", "3rad-browser (AI mode)");
            request.Headers.TryAddWithoutValidation("Accept", "text/html");
            using var response = await Http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return results;

            var html = await response.Content.ReadAsStringAsync(ct);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in Link.Matches(html))
            {
                var href = WebUtility.HtmlDecode(match.Groups["href"].Value);
                // Some engines wrap results in a redirect: /url?q=<target>.
                if (href.StartsWith("/url?", StringComparison.Ordinal))
                    href = Uri.UnescapeDataString(System.Web.HttpUtility.ParseQueryString(href)["q"] ?? string.Empty);
                if (!Uri.TryCreate(href, UriKind.Absolute, out var target) || target.Scheme != Uri.UriSchemeHttps)
                    continue;
                if (target.Host.Equals(searchUri.Host, StringComparison.OrdinalIgnoreCase) || !seen.Add(target.Host + target.AbsolutePath))
                    continue;

                var title = WebUtility.HtmlDecode(Tags.Replace(match.Groups["text"].Value, " ")).Trim();
                title = Regex.Replace(title, "\\s+", " ");
                if (title.Length < 12)
                    continue;

                results.Add(new AssistantSource(title.Length > 140 ? title[..140] : title, target.AbsoluteUri));
                if (results.Count == 8)
                    break;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            CrashLog.Info($"AI mode search failed: {ex.GetType().Name}");
        }
        return results;
    }

    private static async Task<string?> AskModelAsync(string query, IReadOnlyList<AssistantSource> sources, CancellationToken ct)
    {
        var context = new StringBuilder();
        for (var i = 0; i < sources.Count; i++)
            context.Append('[').Append(i + 1).Append("] ").Append(sources[i].Title).Append('\n').Append(sources[i].Url).Append("\n\n");

        var system = "Answer the user's question using only the numbered search results. " +
                     "Cite sources as [1], [2]. If the results do not answer it, say so. Be brief.";
        var user = $"Question: {query}\n\nSearch results:\n{context}";

        foreach (var (name, baseUrl, model) in Providers)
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
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
            {
                CrashLog.Info($"AI mode provider {name} failed: {ex.GetType().Name}");
            }
        }
        return null;
    }
}
