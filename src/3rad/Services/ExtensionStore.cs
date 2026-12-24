using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace ThreeRad.Services;

internal sealed record StoreItem(
    string Id, string Name, string Icon, double? Rating, long? Users, string Summary, JsonElement Manifest);

internal sealed record StoreDetails(
    StoreItem Item, int? RatingCount, string Description, string Developer, string? Website, string Version,
    long Updated, string Size, string[] Screenshots);

/// <summary>
/// Reads the Chrome Web Store catalog through the same requests the store's own pages make. The
/// answers are arrays without field names, so the positions used here can change without notice.
/// </summary>
internal sealed class ExtensionStore
{
    private const string Endpoint =
        "https://chromewebstore.google.com/_/ChromeWebStoreConsumerFeUi/data/batchexecute?hl=ru&rt=c";

    private const string ListMethod = "zTyKYc";
    private const string DetailsMethod = "xY2Ddd";

    // Well-known extensions that work without a toolbar button, shown before the user searches.
    private static readonly string[] PopularIds =
    [
        "eimadpbcbfnmbkopoojfekhnkhdbieeh", // Dark Reader
        "bgnkhhnnamicmpeenaelnjfhikgbkllg", // AdGuard
        "gebbhagfogifgggkldgodflihgfeippi", // Return YouTube Dislike
        "ponfpcnoihfmfllpaingbgckeeldkhle", // Enhancer for YouTube
        "dhdgffkkebhmkfjojejmpbldmpobfkfo", // Tampermonkey
        "bpoadfkcbjbfhfodiogcnhhhpibjhbnh", // Immersive Translate
        "khncfooichmfjbepaaaebmommgaepoid", // Unhook
        "oldceeleldhonbafppcapldpdifcinji", // LanguageTool
        "nngceckbapebfimnlniiiahkandclblb", // Bitwarden
        "bnomihfieiccainjcjblhegjgglakjdd", // Improve YouTube
        "enamippconapkdmgfgjchkhakpfinmaj", // DeArrow
        "nffaoalbilbmmfgbnbgppjihopabppdk", // Video Speed Controller
        "clngdbkpkpeebahjckkjfobafhncgmne", // Stylus
        "edibdbjcniadpccecjdfdjjppcpchdlm", // I still don't care about cookies
        "pkehgijcmpdhfbdbbnkijodmdjhbjlgp", // Privacy Badger
        "ajopnjidmegmdimjlfnijceegpefgped", // BetterTTV
        "ammjkodgmmoknidbanneddgankgfejfh", // 7TV
        "dbepggeogbaibhgnhhndojpepiihcmeb", // Vimium
        "jinjaccalgkegednnccohejagnlnfdag", // Violentmonkey
        "kbfnbcaeplbcioakkpcpgfkobkghlhen", // Grammarly
        "ddkjiahejlhfcafbddmgiahcphecmpfh", // uBlock Origin Lite
        "mnjggcdmjocbbbhaepdhchncahnbgone"  // SponsorBlock
    ];

    private readonly HttpClient _client = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private IReadOnlyList<StoreItem>? _popular;

    public static bool IsId(string id) => id.Length == 32 && id.All(letter => letter is >= 'a' and <= 'p');

    public async Task<IReadOnlyList<StoreItem>> GetPopularAsync() =>
        _popular ??= (await GetPagesAsync(PopularIds)).Select(page => ReadItem(page[0])).ToArray();

    public async Task<IReadOnlyList<StoreItem>> GetCategoryAsync(string category) =>
        ReadItems(await CallAsync(ListMethod, [$"[[null,[[3,{JsonSerializer.Serialize(category)},null,null,2,[96]]]]]"]));

    public async Task<IReadOnlyList<StoreItem>> SearchAsync(string query)
    {
        // The store now and then answers a good query with an empty list, so an empty list is asked for again.
        for (var attempt = 1; ; attempt++)
        {
            var items = ReadItems(await CallAsync(
                ListMethod, [$"[[null,[null,null,null,[{JsonSerializer.Serialize(query)},[48]]]]]"]));
            if (items.Count > 0 || attempt == 3)
                return items;
        }
    }

    /// <returns>Null when the store does not offer the extension.</returns>
    public async Task<StoreDetails?> GetDetailsAsync(string id)
    {
        if ((await GetPagesAsync([id])).Select(page => (JsonElement?)page).SingleOrDefault() is not { } page)
            return null;

        return new StoreDetails(
            ReadItem(page[0]),
            ReadNumber(page[0][4]) is { } count ? (int)count : null,
            page[6].GetString() ?? string.Empty,
            page[10].ValueKind == JsonValueKind.Array ? page[10][5].GetString() ?? string.Empty : string.Empty,
            page[0][7].GetString(),
            page[13].GetString()!,
            page[14][0].GetInt64(),
            page[15].GetString() ?? string.Empty,
            page[5].ValueKind != JsonValueKind.Array
                ? []
                : page[5].EnumerateArray().Where(media => media[0].GetInt32() == 1).Select(media => media[1].GetString()!).ToArray());
    }

    /// <summary>Current store versions by extension ID. Extensions that left the store are missing.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetVersionsAsync(IEnumerable<string> ids) =>
        (await GetPagesAsync(ids)).ToDictionary(page => page[0][0].GetString()!, page => page[13].GetString()!);

    public async Task DownloadAsync(string id, string browserVersion, string path, Action<int> reportPercent)
    {
        const long maximumPackageBytes = 128L * 1024 * 1024;
        if (!IsId(id))
            throw new InvalidDataException("Некорректный ID расширения.");

        var url = "https://clients2.google.com/service/update2/crx?response=redirect&acceptformat=crx3" +
                  $"&prodversion={Uri.EscapeDataString(browserVersion)}&x=id%3D{id}%26installsource%3Dondemand%26uc";
        using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode == HttpStatusCode.NoContent)
            throw new InvalidDataException("Магазин не отдаёт расширение для этой версии WebView2.");
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > maximumPackageBytes)
            throw new InvalidDataException("Пакет расширения превышает допустимый размер 128 МБ.");

        await using var source = await response.Content.ReadAsStreamAsync();
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long received = 0;
        var reported = 0;
        var total = response.Content.Headers.ContentLength;
        for (int read; (read = await source.ReadAsync(buffer)) > 0;)
        {
            received += read;
            if (received > maximumPackageBytes)
                throw new InvalidDataException("Загрузка расширения превысила допустимый размер 128 МБ.");
            await target.WriteAsync(buffer.AsMemory(0, read));
            if (total is not { } length || length <= 0)
                continue;

            var percent = (int)(received * 100 / length);
            if (percent < reported + 5)
                continue;
            reported = percent;
            reportPercent(Math.Clamp(percent, 0, 100));
        }
    }

    private async Task<IEnumerable<JsonElement>> GetPagesAsync(IEnumerable<string> ids) =>
        (await CallAsync(DetailsMethod, ids.Select(id => JsonSerializer.Serialize(new[] { id })).ToArray()))
            .Where(page => page.ValueKind == JsonValueKind.Array);

    /// <summary>Sends several calls in one request. The answers keep the order of the calls.</summary>
    private async Task<JsonElement[]> CallAsync(string method, string[] arguments)
    {
        var calls = arguments.Select((argument, index) => new[] { method, argument, null, index.ToString() });
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["f.req"] = JsonSerializer.Serialize(new[] { calls })
        });
        using var response = await _client.PostAsync(Endpoint, form);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync();

        // Lines with JSON alternate with lines that hold their length.
        var answers = new JsonElement[arguments.Length];
        foreach (var line in text.Split('\n').Where(line => line.StartsWith("[[", StringComparison.Ordinal)))
        {
            foreach (var entry in JsonSerializer.Deserialize<JsonElement>(line).EnumerateArray())
            {
                if (entry[0].GetString() == "wrb.fr" && entry[2].GetString() is { } answer)
                    answers[int.Parse(entry[6].GetString()!)] = JsonSerializer.Deserialize<JsonElement>(answer);
            }
        }

        return answers;
    }

    private static IReadOnlyList<StoreItem> ReadItems(JsonElement[] answers) =>
        answers.SelectMany(FindItems).Select(ReadItem)
            // Themes and old apps cannot be installed into WebView2.
            .Where(item => !item.Manifest.TryGetProperty("theme", out _) && !item.Manifest.TryGetProperty("app", out _))
            .DistinctBy(item => item.Id)
            .ToArray();

    // Items sit at different depths in search results and categories.
    private static IEnumerable<JsonElement> FindItems(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
            return [];

        return element.GetArrayLength() > 18 && element[0].ValueKind == JsonValueKind.String && IsId(element[0].GetString()!)
            ? [element]
            : element.EnumerateArray().SelectMany(FindItems);
    }

    private static StoreItem ReadItem(JsonElement item) => new(
        item[0].GetString()!,
        item[2].GetString()!,
        item[1].GetString() ?? string.Empty,
        ReadNumber(item[3]),
        (long?)ReadNumber(item[14]),
        item[6].GetString() ?? string.Empty,
        JsonSerializer.Deserialize<JsonElement>(item[18].GetString()!, ExtensionManager.ManifestJson));

    private static double? ReadNumber(JsonElement element) =>
        element.ValueKind == JsonValueKind.Number ? element.GetDouble() : null;
}
