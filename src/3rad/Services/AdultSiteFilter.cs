using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Net.Http;

namespace ThreeRad.Services;

/// <summary>
/// A local, periodically refreshed adult-domain classifier. It only filters top-sites and offers
/// private browsing; it does not block navigation. The list is the porn-only variant, not a
/// general advertising or malware blocklist.
/// </summary>
internal sealed class AdultSiteFilter
{
    private const string ListUrl = "https://raw.githubusercontent.com/StevenBlack/hosts/master/alternates/porn-only/hosts";
    private const long MaximumListBytes = 10L * 1024 * 1024;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(24);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly string _cachePath;
    private readonly object _gate = new();
    private HashSet<string> _domains = new(StringComparer.OrdinalIgnoreCase);

    public AdultSiteFilter(string dataRoot)
    {
        var folder = Path.Combine(dataRoot, "Filters");
        Directory.CreateDirectory(folder);
        _cachePath = Path.Combine(folder, "adult-hosts.txt");
        LoadCache();
    }

    public bool IsAdultUrl(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return false;

        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (IsKnownGeneralSite(host))
            return false;
        lock (_gate)
        {
            for (var candidate = host; candidate.Length > 0;)
            {
                if (_domains.Contains(candidate))
                    return true;
                var dot = candidate.IndexOf('.');
                if (dot < 0)
                    break;
                candidate = candidate[(dot + 1)..];
            }
        }
        return false;
    }

    // Mainstream film, TV and video services that the porn-only hosts list sometimes contains by mistake.
    // A match covers the domain and its subdomains. "kinopoisk" matches in every country zone (kinopoisk.ru, .net…).
    private static readonly string[] GeneralSites =
    [
        "kinopoisk.ru", "kinopoisk.net", "kinopoisk.dev", "kinopoisk.com", "imdb.com", "themoviedb.org",
        "ivi.ru", "okko.tv", "more.tv", "wink.ru", "start.ru", "megogo.net", "rutube.ru", "youtube.com",
        "shikimori.one", "shikimori.me", "kp.ru", "kinobox.tv"
    ];

    /// <summary>True for a listed general site or any subdomain of one, or a host whose name is "kinopoisk".</summary>
    internal static bool IsKnownGeneralSite(string host)
    {
        if (host.Split('.').Contains("kinopoisk"))
            return true;
        foreach (var site in GeneralSites)
        {
            if (host == site || host.EndsWith("." + site, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (File.Exists(_cachePath) &&
                DateTime.UtcNow - File.GetLastWriteTimeUtc(_cachePath) < RefreshInterval)
                return;

            using var response = await Http.GetAsync(ListUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaximumListBytes)
                return;

            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new MemoryStream();
            var buffer = new byte[32 * 1024];
            for (int read; (read = await input.ReadAsync(buffer, cancellationToken)) > 0;)
            {
                if (output.Length + read > MaximumListBytes)
                    return;
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }

            var text = System.Text.Encoding.UTF8.GetString(output.ToArray());
            var parsed = Parse(text);
            if (parsed.Count < 1000)
                return;

            var temporary = _cachePath + ".tmp";
            await File.WriteAllTextAsync(temporary, text, cancellationToken);
            File.Move(temporary, _cachePath, overwrite: true);
            lock (_gate)
                _domains = parsed;
        }
        catch
        {
            // An unavailable remote list must never slow down or interrupt browsing.
        }
    }

    private void LoadCache()
    {
        try
        {
            if (!File.Exists(_cachePath))
                return;
            var info = new FileInfo(_cachePath);
            if (info.Length is <= 0 or > MaximumListBytes)
                return;
            var parsed = Parse(File.ReadAllText(_cachePath));
            if (parsed.Count > 0)
                _domains = parsed;
        }
        catch { }
    }

    private static HashSet<string> Parse(string text)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 ||
                parts[0] is not ("0.0.0.0" or "127.0.0.1" or "::"))
                continue;

            var domain = parts[1].TrimEnd('.').ToLowerInvariant();
            if (domain.Length is > 0 and <= 253 &&
                Uri.CheckHostName(domain) == UriHostNameType.Dns &&
                !domain.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                result.Add(domain);
        }
        return result;
    }
}
