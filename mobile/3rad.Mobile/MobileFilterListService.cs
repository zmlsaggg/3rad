#if ANDROID
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

internal sealed record MobileFilterDecision(bool Blocked, string Source, bool IsMalware = false);
internal sealed record MobileFilterListInfo(
    string Id,
    string Name,
    int ParsedRules,
    int SkippedRules,
    long DownloadedBytes,
    DateTimeOffset? UpdatedUtc,
    string? LastError,
    bool IsLoaded);
internal sealed record MobileBlockedSiteInfo(string Host, long Count);
internal sealed record MobileBlockedSourceInfo(string Source, long Count);
internal sealed record MobileProtectionStatus(
    long TotalBlocked,
    int TotalRules,
    DateTimeOffset? LastUpdateUtc,
    IReadOnlyList<MobileFilterListInfo> Lists,
    IReadOnlyList<MobileBlockedSiteInfo> TopSites,
    IReadOnlyList<MobileBlockedSourceInfo> TopSources);

/// <summary>
/// Lightweight network-domain filter for Android WebView. It intentionally parses only
/// domain-anchored ABP rules and hosts-format entries; unsupported path/resource/cosmetic
/// rules are counted and skipped rather than being broadened into dangerous host-wide blocks.
/// </summary>
internal static class MobileFilterListService
{
    private const string MetadataKey = "3rad.mobile.filter-lists-meta.v1";
    private const string LastAttemptKey = "3rad.mobile.filter-lists-attempt.v1";
    private const long MaximumListBytes = 16 * 1024 * 1024;
    private const int MaximumRulesPerList = 500_000;
    private static readonly SemaphoreSlim UpdateGate = new(1, 1);
    private static readonly string Root = Path.Combine(FileSystem.AppDataDirectory, "filters");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient Client = CreateClient();
    private static readonly ConcurrentDictionary<string, long> BlockedBySite = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, long> BlockedBySource = new(StringComparer.OrdinalIgnoreCase);
    private static long _totalBlocked;
    private static FilterSnapshot _snapshot = FilterSnapshot.Empty;

    private static readonly FilterSource[] Sources =
    [
        new("easylist", "EasyList", "https://easylist.to/easylist/easylist.txt", false, TimeSpan.FromDays(7)),
        new("easyprivacy", "EasyPrivacy", "https://easylist.to/easylist/easyprivacy.txt", false, TimeSpan.FromDays(7)),
        new("urlhaus", "URLhaus · malware", "https://malware-filter.gitlab.io/malware-filter/urlhaus-filter-agh-online.txt", true, TimeSpan.FromDays(1))
    ];

    private sealed record FilterSource(string Id, string Name, string Url, bool Malware, TimeSpan UpdateInterval);
    private sealed record PersistedSourceState(
        string Id,
        int ParsedRules,
        int SkippedRules,
        long DownloadedBytes,
        DateTimeOffset? UpdatedUtc,
        string? LastError);
    private sealed record PersistedMetadata(
        DateTimeOffset? LastUpdateUtc,
        List<PersistedSourceState> Sources);
    private sealed record ParsedList(
        HashSet<string> Blocks,
        HashSet<string> ThirdPartyOnly,
        HashSet<string> Exceptions,
        HashSet<string> PageExceptions,
        int SkippedRules);
    private sealed record FilterSnapshot(
        HashSet<string> EasyList,
        HashSet<string> EasyPrivacy,
        HashSet<string> MalwareDomains,
        HashSet<string> ThirdPartyOnly,
        HashSet<string> Exceptions,
        HashSet<string> PageExceptions,
        IReadOnlyList<MobileFilterListInfo> Lists,
        DateTimeOffset? LastUpdateUtc,
        int TotalRules)
    {
        public static FilterSnapshot Empty { get; } = new(
            new(StringComparer.OrdinalIgnoreCase),
            new(StringComparer.OrdinalIgnoreCase),
            new(StringComparer.OrdinalIgnoreCase),
            new(StringComparer.OrdinalIgnoreCase),
            new(StringComparer.OrdinalIgnoreCase),
            new(StringComparer.OrdinalIgnoreCase),
            [],
            null,
            0);
    }

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip |
                                     DecompressionMethods.Deflate |
                                     DecompressionMethods.Brotli
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("3rad-Mobile/1.0 (Android WebView filter updater)");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        return client;
    }

    public static async Task PrepareAsync()
    {
        await Task.Run(LoadSnapshotFromDisk);
        _ = Task.Run(MaybeUpdateAsync);
    }

    public static async Task UpdateNowAsync(CancellationToken cancellationToken = default)
    {
        await UpdateGate.WaitAsync(cancellationToken);
        try
        {
            await UpdateListsAsync(force: true, cancellationToken);
            LoadSnapshotFromDisk();
        }
        finally { UpdateGate.Release(); }
    }

    public static MobileProtectionStatus GetStatus()
    {
        var snapshot = Volatile.Read(ref _snapshot);
        var sites = BlockedBySite
            .OrderByDescending(item => item.Value)
            .Take(8)
            .Select(item => new MobileBlockedSiteInfo(item.Key, item.Value))
            .ToArray();
        var sources = BlockedBySource
            .OrderByDescending(item => item.Value)
            .Take(8)
            .Select(item => new MobileBlockedSourceInfo(item.Key, item.Value))
            .ToArray();
        return new MobileProtectionStatus(
            Interlocked.Read(ref _totalBlocked),
            snapshot.TotalRules,
            snapshot.LastUpdateUtc,
            snapshot.Lists,
            sites,
            sources);
    }

    public static void ResetStatistics()
    {
        Interlocked.Exchange(ref _totalBlocked, 0);
        BlockedBySite.Clear();
        BlockedBySource.Clear();
    }

    public static MobileFilterDecision CheckRequest(
        string? requestUrl,
        string? pageUrl,
        bool isMainFrame,
        MobileBrowserSettings settings)
    {
        if (!MobilePrivacyPolicy.IsHttpOrHttps(requestUrl) ||
            !Uri.TryCreate(requestUrl, UriKind.Absolute, out var request))
            return new(false, string.Empty);

        var requestHost = NormalizeHost(request.Host);
        if (requestHost.Length == 0)
            return new(false, string.Empty);

        var snapshot = Volatile.Read(ref _snapshot);
        var pageHost = Uri.TryCreate(pageUrl, UriKind.Absolute, out var page)
            ? NormalizeHost(page.Host)
            : string.Empty;

        // Threat-domain protection is independent from ad/tracker filtering and may
        // block a top-level navigation as well as a subresource.
        if (settings.MalwareProtectionEnabled &&
            MatchesDomain(snapshot.MalwareDomains, requestHost))
            return new(true, "URLhaus", true);

        if (MatchesAnyDomain(settings.AdBlockAllowedSites, pageHost) ||
            MatchesAnyDomain(settings.AdBlockAllowedSites, requestHost))
            return new(false, string.Empty);

        if (settings.AdBlockingEnabled &&
            MatchesAnyDomain(settings.CustomBlockedDomains, requestHost))
            return new(true, "Пользовательский фильтр");

        if (isMainFrame)
            return new(false, string.Empty);

        // Tracker protection's built-in emergency list remains active offline.
        if (MobilePrivacyPolicy.IsBlockedTracker(requestUrl, pageUrl, settings))
            return new(true, "Встроенная защита");

        if (!settings.AdBlockingEnabled)
            return new(false, string.Empty);

        if (MatchesDomain(snapshot.Exceptions, requestHost) ||
            MatchesDomain(snapshot.PageExceptions, pageHost))
            return new(false, string.Empty);

        var thirdParty = pageHost.Length > 0 &&
                         !IsSameSite(requestHost, pageHost);

        if (settings.EasyListEnabled &&
            MatchesDomain(snapshot.EasyList, requestHost) &&
            (settings.TrackingProtectionLevel == "strict" || thirdParty))
            return new(true, "EasyList");

        if (settings.EasyPrivacyEnabled &&
            MatchesDomain(snapshot.EasyPrivacy, requestHost) &&
            (settings.TrackingProtectionLevel == "strict" || thirdParty))
            return new(true, "EasyPrivacy");

        if (thirdParty && MatchesDomain(snapshot.ThirdPartyOnly, requestHost))
            return new(true, "EasyList / EasyPrivacy");

        return new(false, string.Empty);
    }

    public static void RecordBlocked(string? pageUrl, string source)
    {
        Interlocked.Increment(ref _totalBlocked);
        if (!string.IsNullOrWhiteSpace(source))
            BlockedBySource.AddOrUpdate(source, 1, (_, value) => value + 1);
        if (Uri.TryCreate(pageUrl, UriKind.Absolute, out var page))
        {
            var host = NormalizeHost(page.Host);
            // Bound the stats map so visiting many unique hosts cannot grow memory indefinitely.
            if (host.Length > 0 &&
                (BlockedBySite.ContainsKey(host) || BlockedBySite.Count < 512))
                BlockedBySite.AddOrUpdate(host, 1, (_, value) => value + 1);
        }
    }

    private static async Task MaybeUpdateAsync()
    {
        try
        {
            var lastAttempt = Preferences.Default.Get(LastAttemptKey, 0L);
            var last = lastAttempt > 0
                ? DateTimeOffset.FromUnixTimeSeconds(lastAttempt)
                : DateTimeOffset.MinValue;
            var meta = LoadMetadata();
            var now = DateTimeOffset.UtcNow;
            var stale = Sources.Any(source =>
            {
                var current = meta.Sources.FirstOrDefault(item =>
                    item.Id.Equals(source.Id, StringComparison.OrdinalIgnoreCase));
                return current is null || current.UpdatedUtc is null ||
                       !string.IsNullOrWhiteSpace(current.LastError) ||
                       now - current.UpdatedUtc.Value >= source.UpdateInterval;
            });
            if (!stale || now - last < TimeSpan.FromHours(6))
                return;

            await UpdateGate.WaitAsync();
            try { await UpdateListsAsync(force: false, CancellationToken.None); }
            finally { UpdateGate.Release(); }
            LoadSnapshotFromDisk();
        }
        catch
        {
            // Cached lists and the offline tracker list remain available on network failure.
        }
    }

    private static async Task UpdateListsAsync(bool force, CancellationToken cancellationToken)
    {
        Preferences.Default.Set(LastAttemptKey, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Directory.CreateDirectory(Root);
        var metadata = LoadMetadata();
        var state = metadata.Sources.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var changed = false;

        foreach (var source in Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existing = state.TryGetValue(source.Id, out var savedState) ? savedState : null;
            if (!force && existing?.UpdatedUtc is { } previous &&
                string.IsNullOrWhiteSpace(existing.LastError) &&
                DateTimeOffset.UtcNow - previous < source.UpdateInterval)
                continue;

            try
            {
                var response = await Client.GetAsync(source.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();

                if (response.Content.Headers.ContentLength is > MaximumListBytes)
                    throw new InvalidDataException("Список фильтров превышает допустимый размер 16 МБ.");

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var buffer = new MemoryStream();
                var chunk = new byte[64 * 1024];
                while (true)
                {
                    var read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken);
                    if (read == 0) break;
                    if (buffer.Length + read > MaximumListBytes)
                        throw new InvalidDataException("Список фильтров превышает допустимый размер 16 МБ.");
                    await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
                }

                var text = Encoding.UTF8.GetString(buffer.ToArray());
                if (text.Length < 100 || text.AsSpan(0, Math.Min(text.Length, 512)).IndexOf("<html".AsSpan(), StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new InvalidDataException("Источник вернул пустой файл или HTML-страницу вместо списка фильтров.");

                var parsed = ParseList(text, source.Malware);
                var accepted = parsed.Blocks.Count + parsed.ThirdPartyOnly.Count +
                               parsed.Exceptions.Count + parsed.PageExceptions.Count;
                if (accepted == 0)
                    throw new InvalidDataException("В списке не найдено ни одного поддерживаемого доменного правила.");

                var path = GetListPath(source.Id);
                var temp = path + ".tmp";
                await File.WriteAllTextAsync(temp, text, new UTF8Encoding(false), cancellationToken);
                File.Move(temp, path, overwrite: true);

                state[source.Id] = new PersistedSourceState(
                    source.Id,
                    accepted,
                    parsed.SkippedRules,
                    buffer.Length,
                    DateTimeOffset.UtcNow,
                    null);
                changed = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var old = state.TryGetValue(source.Id, out var current)
                    ? current
                    : new PersistedSourceState(source.Id, 0, 0, 0, null, null);
                state[source.Id] = old with { LastError = ex.Message };
            }
        }

        if (changed || state.Count > 0)
        {
            var saved = new PersistedMetadata(
                changed ? DateTimeOffset.UtcNow : metadata.LastUpdateUtc,
                state.Values.OrderBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToList());
            Preferences.Default.Set(MetadataKey, JsonSerializer.Serialize(saved, JsonOptions));
        }
    }

    private static void LoadSnapshotFromDisk()
    {
        try
        {
            Directory.CreateDirectory(Root);
            var easyList = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var easyPrivacy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var malware = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var thirdParty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var exceptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pageExceptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var meta = LoadMetadata();
            var info = new List<MobileFilterListInfo>();
            var total = 0;

            foreach (var source in Sources)
            {
                var path = GetListPath(source.Id);
                ParsedList parsed = new(
                    new(StringComparer.OrdinalIgnoreCase),
                    new(StringComparer.OrdinalIgnoreCase),
                    new(StringComparer.OrdinalIgnoreCase),
                    new(StringComparer.OrdinalIgnoreCase),
                    0);
                var loaded = false;
                long bytes = 0;
                if (File.Exists(path))
                {
                    try
                    {
                        var content = File.ReadAllText(path);
                        bytes = new FileInfo(path).Length;
                        parsed = ParseList(content, source.Malware);
                        loaded = true;
                    }
                    catch { loaded = false; }
                }

                if (source.Malware)
                    malware.UnionWith(parsed.Blocks);
                else if (source.Id == "easylist")
                    easyList.UnionWith(parsed.Blocks);
                else if (source.Id == "easyprivacy")
                    easyPrivacy.UnionWith(parsed.Blocks);

                thirdParty.UnionWith(parsed.ThirdPartyOnly);
                exceptions.UnionWith(parsed.Exceptions);
                pageExceptions.UnionWith(parsed.PageExceptions);
                total += parsed.Blocks.Count + parsed.ThirdPartyOnly.Count;

                var stored = meta.Sources.FirstOrDefault(item =>
                    item.Id.Equals(source.Id, StringComparison.OrdinalIgnoreCase));
                info.Add(new MobileFilterListInfo(
                    source.Id,
                    source.Name,
                    loaded ? parsed.Blocks.Count + parsed.ThirdPartyOnly.Count +
                             parsed.Exceptions.Count + parsed.PageExceptions.Count : 0,
                    loaded ? parsed.SkippedRules : stored?.SkippedRules ?? 0,
                    loaded ? bytes : stored?.DownloadedBytes ?? 0,
                    stored?.UpdatedUtc,
                    stored?.LastError,
                    loaded));
            }

            var snapshot = new FilterSnapshot(
                easyList, easyPrivacy, malware, thirdParty, exceptions, pageExceptions,
                info, meta.LastUpdateUtc, total);
            Volatile.Write(ref _snapshot, snapshot);
        }
        catch
        {
            // Keep the last in-memory snapshot if the cache cannot be reloaded.
        }
    }

    private static ParsedList ParseList(string content, bool malware)
    {
        var blocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var thirdPartyOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exceptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pageExceptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        var lineCount = 0;

        foreach (var raw in content.Split('\n'))
        {
            if (++lineCount > MaximumRulesPerList)
            {
                skipped++;
                break;
            }

            var line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('!') || line.StartsWith('#') ||
                line.StartsWith('['))
                continue;

            if (TryParseHostEntry(line, out var host))
            {
                blocks.Add(host);
                continue;
            }

            var isException = line.StartsWith("@@||", StringComparison.Ordinal);
            var pattern = isException ? line[4..] : line;
            if (!pattern.StartsWith("||", StringComparison.Ordinal))
            {
                skipped++;
                continue;
            }

            var optionIndex = pattern.IndexOf('$');
            var urlPattern = optionIndex >= 0 ? pattern[..optionIndex] : pattern;
            var options = optionIndex >= 0 ? pattern[(optionIndex + 1)..] : string.Empty;
            var remainder = urlPattern[2..];
            var caret = remainder.IndexOf('^');
            if (caret <= 0 || caret != remainder.Length - 1)
            {
                skipped++;
                continue;
            }

            var domain = NormalizeHost(remainder[..caret]);
            if (domain.Length == 0 || !IsValidFilterDomain(domain))
            {
                skipped++;
                continue;
            }

            if (isException)
            {
                if (options.Length == 0)
                    exceptions.Add(domain);
                else if (options.Equals("document", StringComparison.OrdinalIgnoreCase))
                    pageExceptions.Add(domain);
                else
                    skipped++;
                continue;
            }

            if (options.Length == 0)
                blocks.Add(domain);
            else if (options.Equals("third-party", StringComparison.OrdinalIgnoreCase))
                thirdPartyOnly.Add(domain);
            else if (options.Equals("~third-party", StringComparison.OrdinalIgnoreCase))
            {
                // First-party-only filters cannot be represented safely by the
                // request metadata exposed by all supported Android WebView versions.
                skipped++;
            }
            else
                skipped++;
        }

        return new ParsedList(blocks, thirdPartyOnly, exceptions, pageExceptions, skipped);
    }

    private static bool TryParseHostEntry(string line, out string host)
    {
        host = string.Empty;
        var value = line;
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[0] is "0.0.0.0" or "127.0.0.1" or "::" or "::1")
            value = parts[1];
        else if (parts.Length != 1)
            return false;

        if (value.Contains('/') || value.Contains(':') || value.Contains('*') ||
            value.StartsWith("||", StringComparison.Ordinal) ||
            value.StartsWith("@@", StringComparison.Ordinal))
            return false;

        var normalized = NormalizeHost(value);
        if (!IsValidFilterDomain(normalized))
            return false;

        host = normalized;
        return true;
    }

    private static bool IsValidFilterDomain(string host)
    {
        if (host.Length is < 2 or > 253)
            return false;
        var kind = Uri.CheckHostName(host);
        return kind == UriHostNameType.IPv4 ||
               (kind == UriHostNameType.Dns && host.Contains('.'));
    }

    private static string NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return string.Empty;
        return host.Trim().TrimEnd('.').ToLowerInvariant();
    }

    private static bool MatchesDomain(HashSet<string> domains, string host)
    {
        if (host.Length == 0)
            return false;
        if (Uri.CheckHostName(host) == UriHostNameType.IPv4)
            return domains.Contains(host);

        var current = host;
        while (true)
        {
            if (domains.Contains(current))
                return true;
            var dot = current.IndexOf('.');
            if (dot < 0 || dot == current.Length - 1)
                return false;
            current = current[(dot + 1)..];
        }
    }

    private static bool MatchesAnyDomain(IEnumerable<string> domains, string host)
    {
        if (host.Length == 0)
            return false;
        foreach (var item in domains)
        {
            var domain = NormalizeHost(item.StartsWith("*.", StringComparison.Ordinal) ? item[2..] : item);
            if (domain.Length > 0 &&
                (host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                 host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    private static readonly HashSet<string> MultiLabelPublicSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "co.uk", "org.uk", "gov.uk", "ac.uk", "com.au", "net.au", "org.au",
        "co.nz", "org.nz", "co.jp", "ne.jp", "or.jp", "com.br", "com.cn",
        "com.sg", "com.tr", "com.mx", "com.ar", "co.in", "co.za", "com.hk",
        "com.tw", "com.my", "com.ph", "com.pl", "com.ua", "com.ru"
    };

    private static bool IsSameSite(string first, string second)
    {
        if (Uri.CheckHostName(first) == UriHostNameType.IPv4 ||
            Uri.CheckHostName(second) == UriHostNameType.IPv4)
            return first.Equals(second, StringComparison.OrdinalIgnoreCase);

        static string Registrable(string host)
        {
            var labels = host.Split('.');
            if (labels.Length <= 2)
                return host;
            var suffix = string.Join(".", labels[^2], labels[^1]);
            var count = MultiLabelPublicSuffixes.Contains(suffix) ? 3 : 2;
            return string.Join(".", labels.TakeLast(Math.Min(count, labels.Length)));
        }
        return Registrable(first).Equals(Registrable(second), StringComparison.OrdinalIgnoreCase);
    }

    private static string GetListPath(string id) => Path.Combine(Root, id + ".txt");

    private static PersistedMetadata LoadMetadata()
    {
        try
        {
            var json = Preferences.Default.Get(MetadataKey, string.Empty);
            if (string.IsNullOrWhiteSpace(json))
                return new PersistedMetadata(null, []);
            var parsed = JsonSerializer.Deserialize<PersistedMetadata>(json, JsonOptions);
            return parsed is null
                ? new PersistedMetadata(null, [])
                : parsed with { Sources = parsed.Sources ?? [] };
        }
        catch { return new PersistedMetadata(null, []); }
    }
}
#endif
