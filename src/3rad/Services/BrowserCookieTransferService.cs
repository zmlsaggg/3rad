using System.IO;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ThreeRad.Services;

/// <summary>
/// Imports/exports the common JSON cookie shape used by browser cookie extensions.
/// Cookie files contain live session credentials and must be treated as secrets.
/// </summary>
internal static class BrowserCookieTransferService
{
    private const long MaximumFileBytes = 16L * 1024 * 1024;
    private const int MaximumCookieCount = 100_000;

    private static readonly JsonSerializerOptions ExportOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    /// <summary>Result of reading a cookie JSON file, including why records were skipped.</summary>
    public sealed record CookieJsonImport(
        IReadOnlyList<ImportedBrowserCookie> Cookies,
        int Found,
        IReadOnlyDictionary<string, int> SkippedByReason);

    public static CookieJsonImport ReadJson(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Файл cookies JSON не найден.", path);

        var info = new FileInfo(path);
        if (info.Length <= 0 || info.Length > MaximumFileBytes)
            throw new InvalidDataException("Файл cookies JSON пустой или превышает 16 МБ.");

        using var document = JsonDocument.Parse(
            File.ReadAllBytes(path),
            new JsonDocumentOptions { MaxDepth = 24, CommentHandling = JsonCommentHandling.Skip });

        var array = FindCookieArray(document.RootElement);
        if (array.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Ожидается JSON-массив cookies или объект с полем cookies.");

        var now = DateTime.UtcNow;
        var result = new List<ImportedBrowserCookie>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
        var found = 0;
        void Skip(string reason)
        {
            skipped[reason] = skipped.GetValueOrDefault(reason) + 1;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (result.Count >= MaximumCookieCount)
                throw new InvalidDataException("В файле слишком много cookies (лимит 100 000).");
            found++;
            if (item.ValueKind != JsonValueKind.Object)
            {
                Skip("запись не является объектом");
                continue;
            }

            var name = ReadString(item, "name", "Name", "cookieName");
            if (string.IsNullOrWhiteSpace(name))
            {
                Skip("нет поля name");
                continue;
            }
            if (!IsValidCookieName(name))
            {
                Skip("недопустимое имя cookie");
                continue;
            }

            var value = ReadString(item, "value", "Value") ?? string.Empty;
            if (value.Contains('\r') || value.Contains('\n') || value.Contains('\0'))
            {
                Skip("значение содержит перевод строки");
                continue;
            }

            var rawDomain = ReadString(item, "domain", "host", "host_key", "domainKey", "hostKey");
            var url = ReadString(item, "url", "origin", "originUrl");
            if (string.IsNullOrWhiteSpace(rawDomain))
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var origin) ||
                    (origin.Scheme != Uri.UriSchemeHttp && origin.Scheme != Uri.UriSchemeHttps))
                {
                    Skip("нет поля domain и корректного url");
                    continue;
                }
                rawDomain = origin.IdnHost;
            }

            var hostOnlyValue = ReadBoolean(item, "hostOnly", "host_only", "host-only");
            var hostOnly = hostOnlyValue ?? !rawDomain.StartsWith(".", StringComparison.Ordinal);
            if (!TryNormalizeDomain(rawDomain, hostOnly, out var domain, out hostOnly))
            {
                Skip("недопустимый домен");
                continue;
            }

            var cookiePath = ReadString(item, "path", "Path") ?? "/";
            if (string.IsNullOrWhiteSpace(cookiePath) || !cookiePath.StartsWith("/", StringComparison.Ordinal))
                cookiePath = "/";

            var secure = ReadBoolean(item, "secure", "isSecure", "secureOnly", "is_secure") ?? false;
            var httpOnly = ReadBoolean(item, "httpOnly", "httponly", "isHttpOnly", "is_httponly") ?? false;
            var expires = ReadExpiry(item);
            var isSession = ReadBoolean(item, "session", "isSession", "is_session") ?? false;
            if (isSession)
                expires = null;
            if (expires is { } expiry && expiry <= now)
            {
                Skip("срок действия истёк");
                continue;
            }

            var sameSite = ReadSameSite(item);
            if (sameSite == 0 && !secure)
                sameSite = 1;

            var cookie = new ImportedBrowserCookie(
                domain, name, value, cookiePath, expires, secure, httpOnly, sameSite, hostOnly);
            var key = domain + "\n" + name + "\n" + cookiePath;
            if (seen.Add(key))
                result.Add(cookie);
            else
                Skip("повтор (тот же домен, имя и путь)");
        }

        if (result.Count == 0)
            throw new InvalidDataException("Не найдено ни одной пригодной cookie. Проверьте формат JSON и поля domain/name/value.");
        return new CookieJsonImport(result, found, skipped);
    }

    public static string WriteJson(IEnumerable<ImportedBrowserCookie> cookies)
    {
        ArgumentNullException.ThrowIfNull(cookies);
        var items = cookies
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Name))
            .Select(item => new CookieJsonItem(
                item.HostOnly ? item.Domain.TrimStart('.') :
                    item.Domain.StartsWith(".", StringComparison.Ordinal) ? item.Domain : "." + item.Domain,
                item.HostOnly,
                item.Name,
                item.Value,
                string.IsNullOrWhiteSpace(item.Path) ? "/" : item.Path,
                item.ExpiresUtc is { } expiry ? new DateTimeOffset(expiry.ToUniversalTime()).ToUnixTimeSeconds() : null,
                item.ExpiresUtc is null,
                item.Secure,
                item.HttpOnly,
                item.SameSite switch { 0 => "no_restriction", 2 => "strict", _ => "lax" }))
            .ToArray();

        return JsonSerializer.Serialize(items, ExportOptions);
    }

    private static JsonElement FindCookieArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
            return root;
        if (root.ValueKind != JsonValueKind.Object)
            return default;

        foreach (var name in new[] { "cookies", "Cookies", "items", "data" })
        {
            if (TryGetProperty(root, name, out var value))
            {
                if (value.ValueKind == JsonValueKind.Array)
                    return value;
                if (value.ValueKind == JsonValueKind.Object)
                {
                    var nested = FindCookieArray(value);
                    if (nested.ValueKind == JsonValueKind.Array)
                        return nested;
                }
            }
        }

        return default;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? ReadString(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryGetProperty(element, name, out var value))
                continue;
            if (value.ValueKind == JsonValueKind.String)
                return value.GetString();
            if (value.ValueKind == JsonValueKind.Number)
                return value.GetRawText();
        }
        return null;
    }

    private static bool? ReadBoolean(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!TryGetProperty(element, name, out var value))
                continue;
            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return value.GetBoolean();
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
                return number != 0;
            if (value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString();
                if (bool.TryParse(text, out var parsed))
                    return parsed;
                if (text == "1") return true;
                if (text == "0") return false;
            }
        }
        return null;
    }

    private static DateTime? ReadExpiry(JsonElement element)
    {
        if (TryGetProperty(element, "expires_utc", out var chromeTime) &&
            chromeTime.ValueKind == JsonValueKind.Number &&
            chromeTime.TryGetInt64(out var fileTime) && fileTime > 0)
        {
            try { return DateTime.FromFileTimeUtc(checked(fileTime * 10)); }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException) { return null; }
        }

        foreach (var name in new[] { "expirationDate", "expires", "expiry", "expiresUtc", "expiration" })
        {
            if (!TryGetProperty(element, name, out var value))
                continue;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
            {
                if (number <= 0)
                    return null;
                try
                {
                    if (number > 100_000_000_000d)
                        number /= 1000d;
                    return DateTimeOffset.FromUnixTimeMilliseconds(checked((long)Math.Round(number * 1000d))).UtcDateTime;
                }
                catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
                {
                    return null;
                }
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString();
                if (string.IsNullOrWhiteSpace(text) || text.Equals("session", StringComparison.OrdinalIgnoreCase))
                    return null;
                if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                    return parsed.UtcDateTime;
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric) && numeric > 0)
                {
                    try
                    {
                        if (numeric > 100_000_000_000d)
                            numeric /= 1000d;
                        return DateTimeOffset.FromUnixTimeMilliseconds(checked((long)Math.Round(numeric * 1000d))).UtcDateTime;
                    }
                    catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
                    {
                        return null;
                    }
                }
            }
        }

        return null;
    }

    private static int ReadSameSite(JsonElement element)
    {
        if (!TryGetProperty(element, "sameSite", out var value) &&
            !TryGetProperty(element, "same_site", out value) &&
            !TryGetProperty(element, "samesite", out value))
            return 1;

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var numeric))
            return numeric switch { 0 => 0, 1 => 1, 2 => 2, _ => 1 };

        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return text?.Trim().ToLowerInvariant() switch
        {
            "none" or "no_restriction" or "no-restriction" or "0" => 0,
            "strict" or "2" => 2,
            "lax" or "1" or "unspecified" => 1,
            _ => 1
        };
    }

    private static bool IsValidCookieName(string value)
    {
        if (value.Length > 4096 || value[0] == ' ')
            return false;
        const string separators = "()<>@,;:\\\"/[]?={} \t";
        return value.All(character => character > 0x20 && character < 0x7f && !separators.Contains(character));
    }

    private static bool TryNormalizeDomain(string raw, bool hostOnlyHint, out string domain, out bool hostOnly)
    {
        domain = string.Empty;
        hostOnly = hostOnlyHint;
        var candidate = raw.Trim();
        if (Uri.TryCreate(candidate, UriKind.Absolute, out var parsed) &&
            (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
        {
            candidate = parsed.IdnHost;
            hostOnly = true;
        }

        candidate = candidate.TrimStart('.');
        if (candidate.Length is 0 or > 253 ||
            candidate.Contains('/') || candidate.Contains(':') ||
            candidate.Any(char.IsWhiteSpace) || candidate.Contains('@'))
            return false;

        try { candidate = new IdnMapping().GetAscii(candidate).ToLowerInvariant(); }
        catch (ArgumentException) { return false; }
        if (Uri.CheckHostName(candidate) == UriHostNameType.Unknown)
            return false;

        if (!hostOnly && IPAddress.TryParse(candidate, out _))
            hostOnly = true;

        domain = hostOnly ? candidate : "." + candidate;
        return true;
    }

    private sealed record CookieJsonItem(
        string Domain,
        bool HostOnly,
        string Name,
        string Value,
        string Path,
        long? ExpirationDate,
        bool Session,
        bool Secure,
        bool HttpOnly,
        string SameSite);
}
