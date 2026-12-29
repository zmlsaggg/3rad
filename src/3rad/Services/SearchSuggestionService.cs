using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ThreeRad.Services;

internal sealed record SearchSuggestion(string Text, string Detail, string Kind, string Value, string? IconDataUrl = null)
{
    private const string PngPrefix = "data:image/png;base64,";
    private ImageSource? _icon;

    /// <summary>The site icon as a picture for the address-bar list. Not sent to web pages.</summary>
    [JsonIgnore]
    public ImageSource? Icon => _icon ??= DecodeIcon(IconDataUrl);

    private static ImageSource? DecodeIcon(string? dataUrl)
    {
        if (dataUrl is null || !dataUrl.StartsWith(PngPrefix, StringComparison.Ordinal))
            return null;
        try
        {
            var bytes = Convert.FromBase64String(dataUrl[PngPrefix.Length..]);
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 32;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>
/// Queries the selected search provider's lightweight suggestion endpoint.
/// Search text is sent only to that provider and is never stored by 3rad.
/// </summary>
internal static class SearchSuggestionService
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        ConnectTimeout = TimeSpan.FromMilliseconds(500),
        PooledConnectionLifetime = TimeSpan.FromMinutes(3)
    })
    {
        Timeout = TimeSpan.FromMilliseconds(1000)
    };

    public static async Task<IReadOnlyList<SearchSuggestion>> GetRemoteAsync(
        string query, string engineId, CancellationToken cancellationToken = default)
    {
        query = query.Trim();
        if (query.Length == 0 || query.Length > 120 || LooksLikeAddress(query))
            return [];

        var escaped = Uri.EscapeDataString(query);
        var endpoint = engineId.ToLowerInvariant() switch
        {
            "google" => "https://suggestqueries.google.com/complete/search?client=firefox&q=" + escaped,
            "bing" => "https://api.bing.com/osjson.aspx?query=" + escaped,
            "duckduckgo" => "https://ac.duckduckgo.com/ac/?q=" + escaped + "&type=list",
            _ => null
        };
        // Unsupported providers get no remote suggestions. Do not disclose their queries to
        // a different search company as an invisible fallback.
        if (endpoint is null)
            return [];

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.UserAgent.ParseAdd("3rad/0.1");
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await Client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(
                stream, new JsonDocumentOptions { MaxDepth = 8 }, cancellationToken).ConfigureAwait(false);

            var values = ExtractSuggestions(document.RootElement);
            return values
                .Select(value => value.Trim())
                .Where(value => value.Length > 0 && value.Length <= 160)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .Select(value => new SearchSuggestion(value, "Популярный запрос", "query", value))
                .ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        catch (HttpRequestException)
        {
            return [];
        }
        catch (TaskCanceledException)
        {
            return [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IEnumerable<string> ExtractSuggestions(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            // Google/Bing use [query, [suggestions, ...]], while DuckDuckGo returns
            // an array of objects such as [{ phrase: "..." }, ...].
            if (root.GetArrayLength() > 1 && root[1].ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root[1].EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
                        yield return text;
                    else if (item.ValueKind == JsonValueKind.Object &&
                             item.TryGetProperty("phrase", out var phrase) &&
                             phrase.ValueKind == JsonValueKind.String &&
                             phrase.GetString() is { } phraseText)
                        yield return phraseText;
                }
            }
            else
            {
                foreach (var item in root.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
                        yield return text;
                    else if (item.ValueKind == JsonValueKind.Object &&
                             item.TryGetProperty("phrase", out var phrase) &&
                             phrase.ValueKind == JsonValueKind.String &&
                             phrase.GetString() is { } phraseText)
                        yield return phraseText;
                }
            }
        }
        else if (root.ValueKind == JsonValueKind.Object &&
                 root.TryGetProperty("suggestions", out var suggestions) &&
                 suggestions.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in suggestions.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
                    yield return text;
        }
    }

    public static bool LooksLikeAddress(string value) =>
        !value.Any(char.IsWhiteSpace) &&
        (value.Contains('.') || value.Contains(':') ||
         value.StartsWith("localhost", StringComparison.OrdinalIgnoreCase));

}
