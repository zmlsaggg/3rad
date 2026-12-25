using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ThreeRad.Mobile;

internal sealed record MobileAddressSuggestion(
    string Label,
    string Detail,
    string Value,
    bool IsHistory,
    DateTimeOffset? VisitedAt = null);

/// <summary>
/// Local history suggestions are always available. Remote completions are opt-in and
/// are requested only from the user's selected general search provider.
/// </summary>
internal static class MobileAddressSuggestionService
{
    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("3rad-Mobile/1.0");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    public static async Task<IReadOnlyList<MobileAddressSuggestion>> GetRemoteAsync(
        string engineId, string query, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length < 2 ||
            query.Contains("://", StringComparison.Ordinal) ||
            query.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            return [];

        var escaped = Uri.EscapeDataString(query.Trim());
        var url = engineId switch
        {
            "duckduckgo" => $"https://ac.duckduckgo.com/ac/?q={escaped}&type=list",
            "google" => $"https://suggestqueries.google.com/complete/search?client=firefox&q={escaped}",
            "bing" => $"https://api.bing.com/osjson.aspx?query={escaped}",
            _ => null
        };
        if (url is null)
            return [];

        try
        {
            using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode ||
                response.Content.Headers.ContentLength is > 128 * 1024)
                return [];

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            while (true)
            {
                var read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken);
                if (read == 0) break;
                if (buffer.Length + read > 128 * 1024)
                    return [];
                await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
            }
            buffer.Position = 0;
            using var document = await JsonDocument.ParseAsync(
                buffer,
                new JsonDocumentOptions { MaxDepth = 8, CommentHandling = JsonCommentHandling.Disallow },
                cancellationToken);

            IEnumerable<string> values = engineId switch
            {
                "duckduckgo" => ParseDuckDuckGo(document.RootElement),
                "google" or "bing" => ParseOpenSearch(document.RootElement),
                _ => []
            };

            return values
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim())
                .Where(value => value.Length <= 256)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(6)
                .Select(value => new MobileAddressSuggestion(
                    value,
                    "Поисковый запрос",
                    value,
                    false))
                .ToArray();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        catch
        {
            // Search suggestions are optional. Network errors must not block navigation.
            return [];
        }
    }

    private static IEnumerable<string> ParseDuckDuckGo(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array)
            yield break;

        foreach (var item in root.EnumerateArray())
            if (item.ValueKind == JsonValueKind.Object &&
                item.TryGetProperty("phrase", out var phrase) &&
                phrase.ValueKind == JsonValueKind.String &&
                phrase.GetString() is { } value)
                yield return value;
    }

    private static IEnumerable<string> ParseOpenSearch(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 2 ||
            root[1].ValueKind != JsonValueKind.Array)
            yield break;

        foreach (var item in root[1].EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } value)
                yield return value;
    }

    public static bool LooksLikeAddress(string query)
    {
        var value = query.Trim();
        if (value.Length == 0)
            return false;
        if (value.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith(".onion", StringComparison.OrdinalIgnoreCase))
            return true;
        if (value.Any(char.IsWhiteSpace))
            return false;
        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            return true;
        if (value.Contains('/') || value.Contains(':') || value.Contains('@'))
            return true;
        return Uri.CheckHostName(value.TrimEnd('/')) != UriHostNameType.Unknown &&
               value.Contains('.');
    }
}
