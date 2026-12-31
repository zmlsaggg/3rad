using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ThreeRad.Services;

public sealed record AssistantSource(string Title, string Url, string Snippet = "", string Excerpt = "");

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

    private sealed record Provider(string Name, string BaseUrl, string[] Models, bool FullChatUrl = false, string? Bearer = null);

    // Providers that take no key at all (anonymous guest access). Their limits and model lists change; checked 2026-12-30.
    private static readonly Provider[] PrimaryProviders =
    [
        new("Vireonix", "https://vireonix.ai/v1", ["auto"]),
        new("Kilo Gateway", "https://ai-gateway.kilo.ai/api/v1", ["kilo-auto/free"]),
        // Anonymous tier: small per-IP limit.
        new("OVHcloud AI Endpoints", "https://oai.endpoints.kepler.ai.cloud.ovh.net/v1", ["Meta-Llama-3_3-70B-Instruct", "gpt-oss-20b"])
    ];

    // Backups, asked only when every primary provider failed (for example answered 404). Pollinations takes the
    // request at its base address. AI Horde is a volunteer network: it takes the public anonymous key and its
    // model list is read from the service, since model names change.
    private static readonly Provider[] FallbackProviders =
    [
        new("Pollinations", "https://text.pollinations.ai/openai", ["openai"], FullChatUrl: true),
        new("AI Horde", "https://oai.aihorde.net/v1", [], Bearer: "0000000000")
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

    // Pages read for their text: the first few results, so answers come from content and not from titles alone.
    private const int PagesToRead = 3;
    private const int MaxPageBytes = 400_000;
    private const int MaxExcerptChars = 2000;
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(8);
    private static readonly Regex HiddenBlocks = new("<(script|style|noscript|svg|head|nav|footer|header|form|iframe|template)\\b[^>]*>.*?</\\1\\s*>", RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex BlockTags = new("</?(p|div|br|li|h[1-6]|tr|td|th|section|article|table|dd|dt|blockquote)\\b[^>]*>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AnyTag = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex MarkdownNoise = new("\\*\\*|__|^#+\\s*", RegexOptions.Compiled | RegexOptions.Multiline);

    public static async Task<AssistantAnswer> AnswerAsync(string query, string searchTemplate, CancellationToken ct, string history = "")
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

        sources = await ReadPagesAsync(sources, ct);

        var text = await AskModelsAsync(query, sources, ct, history);
        return text is null
            ? new AssistantAnswer(SummarizeWithoutModel(sources), sources, "Модель сейчас не ответила. Ниже — что нашлось в источниках.")
            : new AssistantAnswer(text, sources, null);
    }

    /// <summary>Reads the first results in parallel and attaches a text excerpt to each. Unreadable pages keep their snippet.</summary>
    private static async Task<List<AssistantSource>> ReadPagesAsync(List<AssistantSource> sources, CancellationToken ct)
    {
        var reads = sources.Take(PagesToRead).Select(async source =>
        {
            var excerpt = await FetchExcerptAsync(source.Url, ct);
            return source with { Excerpt = excerpt };
        }).ToList();
        var read = await Task.WhenAll(reads);
        var result = new List<AssistantSource>(read);
        result.AddRange(sources.Skip(PagesToRead));
        return result;
    }

    private static async Task<string> FetchExcerptAsync(string url, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(PageTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", "3rad-browser (AI mode)");
            request.Headers.TryAddWithoutValidation("Accept", "text/html");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType is { } type && !type.Contains("html", StringComparison.OrdinalIgnoreCase))
                return string.Empty;

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var buffer = new byte[MaxPageBytes];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total), timeout.Token);
                if (read == 0)
                    break;
                total += read;
            }
            var html = Encoding.UTF8.GetString(buffer, 0, total);
            if (BlockMarkers.Any(marker => html.Contains(marker, StringComparison.OrdinalIgnoreCase)))
                return string.Empty;
            return HtmlToText(html);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or InvalidOperationException or IOException)
        {
            return string.Empty;
        }
    }

    /// <summary>Plain text of a page: scripts, navigation and forms removed, one line per block, short lines dropped.</summary>
    internal static string HtmlToText(string html)
    {
        var text = HiddenBlocks.Replace(html, " ");
        text = BlockTags.Replace(text, "\n");
        text = WebUtility.HtmlDecode(AnyTag.Replace(text, " "));
        var lines = new List<string>();
        var length = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = Spaces.Replace(raw, " ").Trim();
            if (line.Length < 25 && !line.Any(char.IsDigit))
                continue;
            if (lines.Contains(line))
                continue;
            lines.Add(line);
            length += line.Length + 1;
            if (length >= MaxExcerptChars)
                break;
        }
        var joined = string.Join('\n', lines);
        return joined.Length > MaxExcerptChars ? joined[..MaxExcerptChars] : joined;
    }

    /// <summary>Used when no model answers: the snippets and excerpts that were found, with their source numbers.</summary>
    private static string? SummarizeWithoutModel(IReadOnlyList<AssistantSource> sources)
    {
        var lines = new List<string>();
        for (var i = 0; i < sources.Count && lines.Count < 4; i++)
        {
            var source = sources[i];
            var fact = string.IsNullOrWhiteSpace(source.Snippet) ? FirstSentence(source.Excerpt) : source.Snippet;
            if (!string.IsNullOrWhiteSpace(fact))
                lines.Add($"- {fact.Trim()} [{i + 1}]");
        }
        return lines.Count == 0 ? null : "Вот что нашлось в источниках:\n" + string.Join('\n', lines);
    }

    private static string FirstSentence(string text)
    {
        var line = text.Split('\n').FirstOrDefault(l => l.Length >= 40) ?? string.Empty;
        return line.Length > 280 ? line[..280] : line;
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

                var snippet = candidate.Snippet.Length > 300 ? candidate.Snippet[..300] : candidate.Snippet;
                results.Add(new AssistantSource(title.Length > 140 ? title[..140] : title, target.AbsoluteUri, snippet));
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

    private sealed record Candidate(string Href, string Title, string Snippet = "");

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
        // Text that follows a result link, before the next result, is its snippet.
        var snippet = new StringBuilder();
        var collecting = false;
        void FinishSnippet()
        {
            if (collecting && found.Count > 0)
            {
                var last = found[^1];
                found[^1] = last with { Snippet = Spaces.Replace(WebUtility.HtmlDecode(snippet.ToString()), " ").Trim() };
            }
            collecting = false;
            snippet.Clear();
        }

        foreach (Match token in Tag.Matches(html))
        {
            if (token.Groups[4].Success)
            {
                if (href is not null && skipDepth == 0)
                    text.Append(token.Groups[4].Value);
                else if (collecting && skipDepth == 0 && snippet.Length < 320)
                    snippet.Append(token.Groups[4].Value);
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
                    {
                        FinishSnippet();
                        found.Add(new Candidate(WebUtility.HtmlDecode(UnwrapRedirect(href)), title));
                        collecting = true;
                    }
                }
                href = null;
                text.Clear();
                continue;
            }

            var hrefMatch = HrefAttr.Match(attributes);
            if (!hrefMatch.Success)
                continue;
            if (collecting)
                FinishSnippet();
            href = hrefMatch.Groups[1].Success ? hrefMatch.Groups[1].Value : hrefMatch.Groups[2].Value;
            var classMatch = ClassAttr.Match(attributes);
            var cls = classMatch.Success ? (classMatch.Groups[1].Success ? classMatch.Groups[1].Value : classMatch.Groups[2].Value) : string.Empty;
            anchorIsResult = ResultClassHints.Any(hint => cls.Contains(hint, StringComparison.OrdinalIgnoreCase));
            text.Clear();
        }
        FinishSnippet();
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

    private static async Task<string?> AskModelsAsync(string query, IReadOnlyList<AssistantSource> sources, CancellationToken ct, string history = "")
    {
        var context = new StringBuilder();
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            context.Append('[').Append(i + 1).Append("] ").Append(source.Title).Append('\n').Append(source.Url).Append('\n');
            if (!string.IsNullOrWhiteSpace(source.Snippet))
                context.Append("Snippet: ").Append(source.Snippet).Append('\n');
            if (!string.IsNullOrWhiteSpace(source.Excerpt))
                context.Append("Page text:\n").Append(source.Excerpt).Append('\n');
            context.Append('\n');
        }

        var system = $"You are the answer engine of the 3rad browser. Today is {DateTime.UtcNow:yyyy-MM-dd}. " +
                     "Answer the question in the same language as the question. Use only the numbered sources. " +
                     "Start with the direct answer in one or two sentences, then add the key details as short bullet points when they help. " +
                     "Give concrete figures, dates and names when the sources contain them, with units and the date they refer to. " +
                     "Cite sources inline as [1], [2]. If the sources do not contain the answer, say what is missing and which source to open. " +
                     "Do not write a list of links, a sources section, headings or bold text.";
        var earlier = string.IsNullOrWhiteSpace(history)
            ? string.Empty
            : $"Earlier in this chat (context only, do not repeat it):\n{history}\n\n";
        var user = $"{earlier}Question: {query}\n\nSources:\n{context}";

        // Primary providers race: the first usable answer wins, the rest are cancelled. Backups are asked only if none answered.
        return await RaceAsync(PrimaryProviders, system, user, ct) ?? await RaceAsync(FallbackProviders, system, user, ct);
    }

    private static async Task<string?> RaceAsync(Provider[] providers, string system, string user, CancellationToken ct)
    {
        using var race = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = providers.Select(p => AskProviderAsync(p, system, user, race.Token)).ToList();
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

    private static async Task<string?> AskProviderAsync(Provider provider, string system, string user, CancellationToken ct)
    {
        try
        {
            var models = provider.Models.Length > 0 ? provider.Models : await DiscoverModelsAsync(provider, ct);
            foreach (var model in models)
            {
                var body = JsonSerializer.Serialize(new
                {
                    model,
                    max_tokens = 900,
                    messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } }
                });
                var url = provider.FullChatUrl ? provider.BaseUrl : provider.BaseUrl.TrimEnd('/') + "/chat/completions";
                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                if (provider.Bearer is not null)
                    request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + provider.Bearer);
                using var response = await Http.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                    continue;

                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
                if (!string.IsNullOrWhiteSpace(content))
                    return MarkdownNoise.Replace(content, string.Empty).Trim();
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
                                   ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            CrashLog.Info($"AI mode provider {provider.Name} failed: {ex.GetType().Name}");
        }
        return null;
    }

    /// <summary>Two text models from a provider's own list, for providers whose model names change.</summary>
    private static async Task<string[]> DiscoverModelsAsync(Provider provider, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, provider.BaseUrl.TrimEnd('/') + "/models");
        if (provider.Bearer is not null)
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + provider.Bearer);
        using var response = await Http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            return [];
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return doc.RootElement.GetProperty("data").EnumerateArray()
            .Select(item => item.TryGetProperty("id", out var id) ? id.GetString() : null)
            .OfType<string>()
            .Where(id => id.Length > 0)
            .Take(2)
            .ToArray();
    }
}
