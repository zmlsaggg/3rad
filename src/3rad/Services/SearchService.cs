using System.IO;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ThreeRad.Services;

internal sealed record SearchResultItem(string Title, string Url, string Snippet, string Source);

internal sealed record BrowserSearchResponse(
    string Query,
    string WebSearchUrl,
    string? AnswerTitle,
    string? AnswerText,
    string? AnswerSource,
    string? AnswerUrl,
    IReadOnlyList<SearchResultItem> RelatedTopics,
    IReadOnlyList<SearchResultItem> EncyclopediaResults,
    bool UsedDuckDuckGo);

internal sealed class SearchService
{
    private static readonly HttpClient Client = new(
        new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip |
                                     DecompressionMethods.Deflate |
                                     DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(3)
        })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private const int MaxQueryLength = 256;
    private const int MaxRelatedTopics = 6;
    private const int MaxEncyclopediaResults = 8;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(6);

    public async Task<BrowserSearchResponse> SearchAsync(
        string query,
        string searchEngine,
        CancellationToken cancellationToken)
    {
        var normalizedQuery = query.Trim();
        if (normalizedQuery.Length is 0 or > MaxQueryLength)
            throw new ArgumentOutOfRangeException(nameof(query), "Поисковый запрос должен содержать от 1 до 256 символов.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);

        var encoded = Uri.EscapeDataString(normalizedQuery);
        var webSearchUrl = searchEngine == "brave"
            ? $"https://search.brave.com/search?q={encoded}"
            : $"https://duckduckgo.com/?q={encoded}";

        var instantAnswerTask = FetchInstantAnswerAsync(normalizedQuery, timeout.Token);
        var encyclopediaTask = FetchWikipediaAsync(normalizedQuery, timeout.Token);

        await Task.WhenAll(instantAnswerTask, encyclopediaTask).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var instantAnswer = await instantAnswerTask.ConfigureAwait(false);
        var encyclopedia = await encyclopediaTask.ConfigureAwait(false);

        return new BrowserSearchResponse(
            normalizedQuery,
            webSearchUrl,
            instantAnswer?.AnswerTitle,
            instantAnswer?.AnswerText,
            instantAnswer?.AnswerSource,
            instantAnswer?.AnswerUrl,
            instantAnswer?.RelatedTopics ?? Array.Empty<SearchResultItem>(),
            encyclopedia,
            instantAnswer is not null);
    }

    private static async Task<InstantAnswerData?> FetchInstantAnswerAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var url = "https://api.duckduckgo.com/?q=" + Uri.EscapeDataString(query) +
                  "&format=json&no_html=1&no_redirect=1&skip_disambig=1&t=3rad_browser";

        try
        {
            var json = await GetJsonAsync(url, cancellationToken).ConfigureAwait(false);
            if (json is null)
                return null;

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            var answerText = GetString(root, "AbstractText");
            var answerSource = GetString(root, "AbstractSource");
            var answerUrl = GetString(root, "AbstractURL");
            var answerTitle = GetString(root, "Heading");

            if (string.IsNullOrWhiteSpace(answerText))
            {
                answerText = GetString(root, "Definition");
                answerSource = GetString(root, "DefinitionSource") ?? answerSource;
                answerUrl = GetString(root, "DefinitionURL") ?? answerUrl;
            }

            if (string.IsNullOrWhiteSpace(answerText))
                answerText = GetString(root, "Answer");

            var related = new List<SearchResultItem>();
            if (root.TryGetProperty("RelatedTopics", out var topics) &&
                topics.ValueKind == JsonValueKind.Array)
            {
                foreach (var topic in topics.EnumerateArray())
                {
                    AddRelatedTopic(topic, related);
                    if (related.Count >= MaxRelatedTopics)
                        break;
                }
            }

            var hasAnswer = !string.IsNullOrWhiteSpace(answerText);
            if (!hasAnswer && related.Count == 0)
                return null;

            return new InstantAnswerData(
                hasAnswer ? answerTitle ?? query : null,
                hasAnswer ? answerText : null,
                hasAnswer ? answerSource : null,
                hasAnswer ? answerUrl : null,
                related);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<SearchResultItem>> FetchWikipediaAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var url = "https://ru.wikipedia.org/w/api.php?action=query&list=search&srsearch=" +
                  Uri.EscapeDataString(query) +
                  "&format=json&utf8=1&srlimit=" + MaxEncyclopediaResults;

        try
        {
            var json = await GetJsonAsync(url, cancellationToken).ConfigureAwait(false);
            if (json is null)
                return Array.Empty<SearchResultItem>();

            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("query", out var queryNode) ||
                !queryNode.TryGetProperty("search", out var searchNode) ||
                searchNode.ValueKind != JsonValueKind.Array)
                return Array.Empty<SearchResultItem>();

            var results = new List<SearchResultItem>();
            foreach (var item in searchNode.EnumerateArray())
            {
                var title = GetString(item, "title");
                if (string.IsNullOrWhiteSpace(title))
                    continue;

                var snippet = GetString(item, "snippet") ?? string.Empty;
                snippet = CleanWikiSnippet(snippet);

                var pageUrl = "https://ru.wikipedia.org/wiki/" +
                              Uri.EscapeDataString(title.Replace(' ', '_'));

                results.Add(new SearchResultItem(title, pageUrl, snippet, "Wikipedia"));
                if (results.Count >= MaxEncyclopediaResults)
                    break;
            }

            return results;
        }
        catch (OperationCanceledException)
        {
            return Array.Empty<SearchResultItem>();
        }
        catch (HttpRequestException)
        {
            return Array.Empty<SearchResultItem>();
        }
        catch (IOException)
        {
            return Array.Empty<SearchResultItem>();
        }
        catch (JsonException)
        {
            return Array.Empty<SearchResultItem>();
        }
    }

    private static async Task<string?> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("3rad/1.0 (+https://github.com/zmlsaggg/3rad)");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await Client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            return null;

        if (response.Content.Headers.ContentLength is > 1_000_000)
            return null;

        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void AddRelatedTopic(JsonElement element, List<SearchResultItem> results)
    {
        if (element.ValueKind != JsonValueKind.Object || results.Count >= MaxRelatedTopics)
            return;

        if (element.TryGetProperty("Topics", out var nested) &&
            nested.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in nested.EnumerateArray())
            {
                AddRelatedTopic(child, results);
                if (results.Count >= MaxRelatedTopics)
                    return;
            }

            return;
        }

        var text = GetString(element, "Text");
        var url = GetString(element, "FirstURL");
        if (string.IsNullOrWhiteSpace(text) || !IsSafeHttpUrl(url))
            return;

        var separator = text.IndexOf(" - ", StringComparison.Ordinal);
        var title = separator > 0 ? text[..separator].Trim() : text.Trim();
        var snippet = separator > 0 ? text[(separator + 3)..].Trim() : text.Trim();
        var source = new Uri(url!).Host;
        if (source.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            source = source[4..];

        results.Add(new SearchResultItem(title, url!, snippet, source));
    }

    private static string CleanWikiSnippet(string value)
    {
        var withoutTags = Regex.Replace(value, "<[^>]+>", " ");
        return WebUtility.HtmlDecode(Regex.Replace(withoutTags, @"\s+", " ")).Trim();
    }

    private static bool IsSafeHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    private static string? GetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value) ||
            value.ValueKind != JsonValueKind.String)
            return null;

        return value.GetString();
    }

    private sealed record InstantAnswerData(
        string? AnswerTitle,
        string? AnswerText,
        string? AnswerSource,
        string? AnswerUrl,
        IReadOnlyList<SearchResultItem> RelatedTopics);
}
