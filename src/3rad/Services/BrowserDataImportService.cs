using System.IO.Compression;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ThreeRad.Services;

internal sealed record BrowserProfileInfo(
    string BrowserName,
    string ProfileName,
    string UserDataPath,
    string ProfilePath)
{
    public string DisplayName => $"{BrowserName} · {ProfileName}";
    public string HistoryPath => Path.Combine(ProfilePath, "History");
    public string LoginDataPath => Path.Combine(ProfilePath, "Login Data");
    public string CookiesPath
    {
        get
        {
            if (BrowserName.Equals("Firefox", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(ProfilePath, "cookies.sqlite");

            var networkPath = Path.Combine(ProfilePath, "Network", "Cookies");
            return File.Exists(networkPath) ? networkPath : Path.Combine(ProfilePath, "Cookies");
        }
    }
    public string LocalStatePath => Path.Combine(UserDataPath, "Local State");
    public string ExtensionsPath => Path.Combine(ProfilePath, "Extensions");
}

internal sealed record BrowserImportRequest(
    BrowserProfileInfo? Profile,
    bool IncludeHistory,
    bool IncludeCookies,
    bool IncludePasswords,
    string? PasswordCsvPath,
    bool IncludeExtensions = false,
    string? ExtensionManifestPath = null);

internal sealed record ImportedBrowserExtension(
    string Id, string Name, string Version, string SourceDirectory, bool Temporary = false);

internal sealed record ImportedBrowserCookie(
    string Domain,
    string Name,
    string Value,
    string Path,
    DateTime? ExpiresUtc,
    bool Secure,
    bool HttpOnly,
    int SameSite,
    bool HostOnly = false);

internal sealed record BrowserImportData(
    IReadOnlyList<BrowserHistoryEntry> History,
    IReadOnlyList<ImportedBrowserCookie> Cookies,
    IReadOnlyList<SavedCredential> Passwords,
    IReadOnlyList<ImportedBrowserExtension> Extensions,
    int SkippedAppBoundCookies,
    int SkippedAppBoundPasswords,
    int SkippedUndecryptableCookies,
    int SkippedUndecryptablePasswords);

/// <summary>
/// Reads Chromium profile databases locally. App-Bound Encryption values are intentionally skipped:
/// only the source browser's trusted elevation service is allowed to decrypt those secrets.
/// </summary>
internal static class BrowserDataImportService
{
    private sealed record SecretResult(string? Value, bool AppBound, bool Failed);

    public static IReadOnlyList<BrowserProfileInfo> DetectProfiles()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var roots = new (string Name, string Path)[]
        {
            ("Google Chrome", Path.Combine(local, "Google", "Chrome", "User Data")),
            ("Google Chrome Beta", Path.Combine(local, "Google", "Chrome Beta", "User Data")),
            ("Google Chrome Dev", Path.Combine(local, "Google", "Chrome Dev", "User Data")),
            ("Google Chrome Canary", Path.Combine(local, "Google", "Chrome SxS", "User Data")),
            ("Microsoft Edge", Path.Combine(local, "Microsoft", "Edge", "User Data")),
            ("Microsoft Edge Beta", Path.Combine(local, "Microsoft", "Edge Beta", "User Data")),
            ("Microsoft Edge Dev", Path.Combine(local, "Microsoft", "Edge Dev", "User Data")),
            ("Microsoft Edge Canary", Path.Combine(local, "Microsoft", "Edge SxS", "User Data")),
            ("Brave", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data")),
            ("Brave Beta", Path.Combine(local, "BraveSoftware", "Brave-Browser-Beta", "User Data")),
            ("Brave Nightly", Path.Combine(local, "BraveSoftware", "Brave-Browser-Nightly", "User Data")),
            ("Yandex Browser", Path.Combine(local, "Yandex", "YandexBrowser", "User Data")),
            ("Opera", Path.Combine(roaming, "Opera Software", "Opera Stable")),
            ("Opera GX", Path.Combine(roaming, "Opera Software", "Opera GX Stable")),
            ("Opera Developer", Path.Combine(roaming, "Opera Software", "Opera Developer")),
            ("Vivaldi", Path.Combine(local, "Vivaldi", "User Data")),
            ("Vivaldi Snapshot", Path.Combine(local, "Vivaldi", "User Data Snapshot")),
            ("Chromium", Path.Combine(local, "Chromium", "User Data")),
            ("Firefox", Path.Combine(roaming, "Mozilla", "Firefox", "Profiles"))
        };

        var profiles = new List<BrowserProfileInfo>();
        foreach (var (name, root) in roots)
        {
            if (!Directory.Exists(root))
                continue;

            IEnumerable<string> directories;
            if (name.StartsWith("Opera", StringComparison.OrdinalIgnoreCase))
            {
                directories = [root];
            }
            else if (name.Equals("Firefox", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    directories = Directory.EnumerateDirectories(root).ToArray();
                }
                catch (IOException)
                {
                    continue;
                }
            }
            else
            {
                try
                {
                    directories = Directory.EnumerateDirectories(root)
                        .Where(path =>
                        {
                            var folder = Path.GetFileName(path);
                            return folder.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                                   folder.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) ||
                                   folder.Equals("Guest Profile", StringComparison.OrdinalIgnoreCase);
                        })
                        .ToArray();
                }
                catch (IOException)
                {
                    continue;
                }
            }

            foreach (var profilePath in directories)
            {
                if (!File.Exists(Path.Combine(profilePath, "History")) &&
                    !File.Exists(Path.Combine(profilePath, "Login Data")) &&
                    !File.Exists(Path.Combine(profilePath, "Network", "Cookies")) &&
                    !File.Exists(Path.Combine(profilePath, "Cookies")) &&
                    !File.Exists(Path.Combine(profilePath, "cookies.sqlite")) &&
                    !Directory.Exists(Path.Combine(profilePath, "Extensions")) &&
                    !HasXpiExtensions(Path.Combine(profilePath, "extensions")))
                    continue;

                var profileName = ReadProfileName(profilePath);
                profiles.Add(new BrowserProfileInfo(name, profileName, root, profilePath));
            }
        }

        return profiles
            .OrderBy(profile => profile.BrowserName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(profile => profile.ProfileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static Task<BrowserImportData> ReadAsync(BrowserImportRequest request, CancellationToken cancellationToken = default) =>
        Task.Run(() => ReadCore(request, cancellationToken), cancellationToken);

    private static BrowserImportData ReadCore(BrowserImportRequest request, CancellationToken token)
    {
        var history = new List<BrowserHistoryEntry>();
        var cookies = new List<ImportedBrowserCookie>();
        var passwords = new List<SavedCredential>();
        var extensions = new List<ImportedBrowserExtension>();
        var skippedAppCookies = 0;
        var skippedAppPasswords = 0;
        var skippedCookies = 0;
        var skippedPasswords = 0;

        byte[]? encryptionKey = request.Profile is null ? null : ReadLegacyMasterKey(request.Profile.LocalStatePath);
        try
        {
            if (request.Profile is { } profile)
            {
                if (request.IncludeHistory && File.Exists(profile.HistoryPath))
                    history.AddRange(ReadHistory(profile.HistoryPath, token));

                if (request.IncludeCookies && File.Exists(profile.CookiesPath))
                {
                    var cookieResult = profile.BrowserName.Equals("Firefox", StringComparison.OrdinalIgnoreCase)
                        ? ReadFirefoxCookies(profile.CookiesPath, token)
                        : ReadCookies(profile.CookiesPath, encryptionKey, token);
                    cookies.AddRange(cookieResult.Items);
                    skippedAppCookies += cookieResult.AppBound;
                    skippedCookies += cookieResult.Failed;
                }

                if (request.IncludePasswords && File.Exists(profile.LoginDataPath))
                {
                    var passwordResult = ReadPasswords(profile.LoginDataPath, encryptionKey, token);
                    passwords.AddRange(passwordResult.Items);
                    skippedAppPasswords += passwordResult.AppBound;
                    skippedPasswords += passwordResult.Failed;
                }

                if (request.IncludeExtensions && Directory.Exists(profile.ExtensionsPath))
                    extensions.AddRange(ReadExtensions(profile.ExtensionsPath, token));
            }

            if (request.IncludePasswords && !string.IsNullOrWhiteSpace(request.PasswordCsvPath))
                passwords.AddRange(ReadPasswordCsv(request.PasswordCsvPath!, token));

            if (request.IncludeExtensions && !string.IsNullOrWhiteSpace(request.ExtensionManifestPath))
                extensions.Add(ReadExternalExtension(request.ExtensionManifestPath!));

            var uniqueExtensions = extensions
                .GroupBy(item => item.SourceDirectory, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Take(256)
                .ToArray();

            return new BrowserImportData(
                history, cookies, passwords, uniqueExtensions,
                skippedAppCookies, skippedAppPasswords,
                skippedCookies, skippedPasswords);
        }
        finally
        {
            if (encryptionKey is not null)
                CryptographicOperations.ZeroMemory(encryptionKey);
        }
    }

    private static IReadOnlyList<ImportedBrowserExtension> ReadExtensions(string root, CancellationToken token)
    {
        var result = new List<ImportedBrowserExtension>();
        if (!Directory.Exists(root))
            return result;

        try
        {
            foreach (var extensionFolder in Directory.EnumerateDirectories(root))
            {
                token.ThrowIfCancellationRequested();
                if (IsReparsePoint(extensionFolder))
                    continue;

                var direct = TryReadExtension(extensionFolder, Path.GetFileName(extensionFolder));
                if (direct is not null)
                {
                    result.Add(direct);
                    continue;
                }

                IEnumerable<string> versions;
                try
                {
                    versions = Directory.EnumerateDirectories(extensionFolder)
                        .OrderByDescending(path => ParseExtensionVersion(Path.GetFileName(path)))
                        .ToArray();
                }
                catch (IOException) { continue; }

                foreach (var versionFolder in versions)
                {
                    token.ThrowIfCancellationRequested();
                    if (IsReparsePoint(versionFolder))
                        continue;
                    var candidate = TryReadExtension(versionFolder, Path.GetFileName(extensionFolder));
                    if (candidate is null)
                        continue;
                    result.Add(candidate);
                    break;
                }

                if (result.Count >= 256)
                    break;
            }

            // Firefox stores WebExtensions as signed .xpi archives rather than unpacked
            // Chromium-style folders. Extract only validated archives to a temporary directory;
            // MainWindow removes these temporary folders after copying into the 3rad profile.
            foreach (var xpi in Directory.EnumerateFiles(root, "*.xpi", SearchOption.TopDirectoryOnly).Take(256))
            {
                token.ThrowIfCancellationRequested();
                var imported = ReadXpiExtension(xpi, token);
                if (imported is not null)
                    result.Add(imported);
                if (result.Count >= 256)
                    break;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return result;
    }

    private static bool HasXpiExtensions(string directory)
    {
        try
        {
            return Directory.Exists(directory) &&
                   Directory.EnumerateFiles(directory, "*.xpi", SearchOption.TopDirectoryOnly).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static ImportedBrowserExtension? ReadXpiExtension(string archivePath, CancellationToken token)
    {
        const long maxArchiveBytes = 100L * 1024 * 1024;
        const long maxExpandedBytes = 100L * 1024 * 1024;
        const int maxEntries = 10000;
        var info = new FileInfo(archivePath);
        if (!info.Exists || info.Length is <= 0 or > maxArchiveBytes)
            return null;

        var destination = Path.Combine(Path.GetTempPath(), "3rad-firefox-xpi-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var archive = ZipFile.OpenRead(archivePath);
            if (archive.Entries.Count is 0 or > maxEntries)
                return null;

            Directory.CreateDirectory(destination);
            long expandedBytes = 0;
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
                if (unixType == 0xA000)
                    throw new InvalidDataException("XPI содержит символическую ссылку.");

                var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar)
                    .Replace('\\', Path.DirectorySeparatorChar);
                if (Path.IsPathRooted(relative))
                    throw new InvalidDataException("XPI содержит абсолютный путь.");

                var fullPath = Path.GetFullPath(Path.Combine(destination, relative));
                var prefix = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
                if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("XPI содержит выход за пределы архива.");

                if (entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                    entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(fullPath);
                    continue;
                }

                expandedBytes += entry.Length;
                if (expandedBytes > maxExpandedBytes)
                    throw new InvalidDataException("Распакованный XPI превышает 100 МБ.");

                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                using var input = entry.Open();
                using var output = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
            }

            var extension = TryReadExtension(destination, Path.GetFileNameWithoutExtension(archivePath));
            if (extension is null)
                throw new InvalidDataException("В XPI не найден совместимый WebExtension manifest.json.");

            return extension with { Temporary = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            try { if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true); } catch { }
            return null;
        }
        catch
        {
            try { if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true); } catch { }
            throw;
        }
    }

    private static ImportedBrowserExtension ReadExternalExtension(string manifestPath)
    {
        var fullPath = Path.GetFullPath(manifestPath);
        if (!Path.GetFileName(fullPath).Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(fullPath))
            throw new InvalidDataException("Для импорта расширения выберите корневой manifest.json.");

        return TryReadExtension(Path.GetDirectoryName(fullPath)!, Path.GetFileName(Path.GetDirectoryName(fullPath)!))
            ?? throw new InvalidDataException("В папке не найден совместимый manifest.json (Manifest V2/V3).");
    }

    private static ImportedBrowserExtension? TryReadExtension(string folder, string id)
    {
        try
        {
            if (IsReparsePoint(folder))
                return null;
            var manifestPath = Path.Combine(folder, "manifest.json");
            var info = new FileInfo(manifestPath);
            if (!info.Exists || info.Length is <= 0 or > 2 * 1024 * 1024)
                return null;

            using var json = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = json.RootElement;
            if (!root.TryGetProperty("manifest_version", out var manifestVersion) ||
                !manifestVersion.TryGetInt32(out var schema) || schema is not (2 or 3) ||
                !root.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("version", out var versionElement) || versionElement.ValueKind != JsonValueKind.String)
                return null;

            var name = nameElement.GetString() ?? string.Empty;
            var version = versionElement.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith("__MSG_", StringComparison.Ordinal) ||
                !Version.TryParse(version, out _))
                return null;

            return new ImportedBrowserExtension(id, name, version, Path.GetFullPath(folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static Version ParseExtensionVersion(string value) =>
        Version.TryParse(value, out var version) ? version : new Version(0, 0);

    private static IReadOnlyList<BrowserHistoryEntry> ReadHistory(string path, CancellationToken token)
    {
        var result = new List<BrowserHistoryEntry>();
        using var connection = OpenReadOnly(path);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT url, COALESCE(title, ''), last_visit_time, COALESCE(visit_count, 1)
            FROM urls
            WHERE last_visit_time > 0
            ORDER BY last_visit_time DESC
            LIMIT 20000;
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var url = reader.GetString(0);
            if (!BrowserHistoryStore.IsWebUrl(url))
                continue;

            var chromeTime = reader.GetInt64(2);
            DateTime visited;
            try { visited = DateTime.FromFileTimeUtc(checked(chromeTime * 10)); }
            catch (ArgumentOutOfRangeException) { continue; }
            catch (OverflowException) { continue; }

            result.Add(new BrowserHistoryEntry(
                url, reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                visited, Math.Max(1, reader.GetInt32(3))));
        }
        return result;
    }

    private static (List<ImportedBrowserCookie> Items, int AppBound, int Failed) ReadCookies(
        string path, byte[]? key, CancellationToken token)
    {
        var result = new List<ImportedBrowserCookie>();
        var appBound = 0;
        var failed = 0;
        using var connection = OpenReadOnly(path);
        var columns = GetColumns(connection, "cookies");
        if (!columns.Contains("host_key") || !columns.Contains("name"))
            return (result, appBound, failed);

        static string Column(HashSet<string> columns, string name, string fallback) =>
            columns.Contains(name) ? $"COALESCE({name}, {fallback})" : fallback;

        var encryptedColumn = columns.Contains("encrypted_value") ? "encrypted_value" : "NULL";
        var valueColumn = Column(columns, "value", "''");
        var pathColumn = Column(columns, "path", "'/'");
        var expiryColumn = Column(columns, "expires_utc", "0");
        var secureColumn = Column(columns, "is_secure", "0");
        var httpOnlyColumn = Column(columns, "is_httponly", "0");
        var sameSiteColumn = Column(columns, "samesite", "1");

        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT host_key, name, {valueColumn}, {encryptedColumn}, {pathColumn},
                   {expiryColumn}, {secureColumn}, {httpOnlyColumn}, {sameSiteColumn}
            FROM cookies;
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var domain = reader.GetString(0);
            var name = reader.GetString(1);
            if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(name))
                continue;

            var value = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            if (string.IsNullOrEmpty(value) && !reader.IsDBNull(3))
            {
                var encrypted = (byte[])reader[3];
                if (encrypted.Length == 0)
                    continue;

                var decrypted = DecryptSecret(encrypted, key);
                if (decrypted.AppBound) { appBound++; continue; }
                if (decrypted.Value is null) { failed++; continue; }
                value = decrypted.Value;
            }

            DateTime? expires = null;
            var chromeExpiry = reader.GetInt64(5);
            if (chromeExpiry > 0)
            {
                try
                {
                    var fileTime = checked(chromeExpiry * 10);
                    expires = DateTime.FromFileTimeUtc(fileTime);
                    if (expires <= DateTime.UtcNow)
                        continue;
                }
                catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
                {
                    continue;
                }
            }

            result.Add(new ImportedBrowserCookie(
                domain, name, value,
                reader.IsDBNull(4) ? "/" : reader.GetString(4),
                expires,
                reader.GetInt64(6) != 0,
                reader.GetInt64(7) != 0,
                checked((int)reader.GetInt64(8)),
                !domain.StartsWith(".", StringComparison.Ordinal)));
        }

        return (result, appBound, failed);
    }

    private static (List<ImportedBrowserCookie> Items, int AppBound, int Failed) ReadFirefoxCookies(
        string path, CancellationToken token)
    {
        var result = new List<ImportedBrowserCookie>();
        using var connection = OpenReadOnly(path);
        var columns = GetColumns(connection, "moz_cookies");
        if (!columns.Contains("host") || !columns.Contains("name") || !columns.Contains("value"))
            return (result, 0, 0);

        static string Column(HashSet<string> available, string name, string fallback) =>
            available.Contains(name) ? $"COALESCE({name}, {fallback})" : fallback;

        var pathColumn = Column(columns, "path", "'/'");
        var expiryColumn = Column(columns, "expiry", "0");
        var secureColumn = Column(columns, "isSecure", "0");
        var httpOnlyColumn = Column(columns, "isHttpOnly", "0");
        var sameSiteColumn = Column(columns, "sameSite", "1");

        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT host, name, value, {pathColumn}, {expiryColumn},
                   {secureColumn}, {httpOnlyColumn}, {sameSiteColumn}
            FROM moz_cookies;
            """;
        using var reader = command.ExecuteReader();
        var now = DateTimeOffset.UtcNow;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var domain = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
            var name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
            var value = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(name))
                continue;

            DateTime? expires = null;
            var unixExpiry = reader.GetInt64(4);
            if (unixExpiry > 0)
            {
                try
                {
                    var expiry = DateTimeOffset.FromUnixTimeSeconds(unixExpiry).UtcDateTime;
                    if (expiry <= now.UtcDateTime)
                        continue;
                    expires = expiry;
                }
                catch (ArgumentOutOfRangeException)
                {
                    continue;
                }
            }

            var secure = reader.GetInt64(5) != 0;
            var sameSite = checked((int)reader.GetInt64(7));
            if (sameSite == 0 && !secure)
                sameSite = 1;

            result.Add(new ImportedBrowserCookie(
                domain,
                name,
                value,
                reader.IsDBNull(3) ? "/" : reader.GetString(3),
                expires,
                secure,
                reader.GetInt64(6) != 0,
                sameSite,
                !domain.StartsWith(".", StringComparison.Ordinal)));
        }

        return (result, 0, 0);
    }

    private static (List<SavedCredential> Items, int AppBound, int Failed) ReadPasswords(
        string path, byte[]? key, CancellationToken token)
    {
        var result = new List<SavedCredential>();
        var appBound = 0;
        var failed = 0;
        using var connection = OpenReadOnly(path);
        var columns = GetColumns(connection, "logins");
        if (!columns.Contains("origin_url") || !columns.Contains("username_value") ||
            !columns.Contains("password_value"))
            return (result, appBound, failed);

        var displayColumn = columns.Contains("signon_realm") ? "COALESCE(signon_realm, '')" : "''";
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT origin_url, COALESCE(username_value, ''), password_value, {displayColumn}
            FROM logins
            WHERE password_value IS NOT NULL;
            """;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var origin = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
            var username = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
            var encrypted = (byte[])reader[2];
            if (encrypted.Length == 0)
                continue;

            var decrypted = DecryptSecret(encrypted, key);
            if (decrypted.AppBound) { appBound++; continue; }
            if (decrypted.Value is null) { failed++; continue; }

            if (TryGetHost(origin, out var host))
                result.Add(new SavedCredential(host, username, decrypted.Value,
                    reader.IsDBNull(3) ? host : reader.GetString(3), DateTime.UtcNow));
        }
        return (result, appBound, failed);
    }

    private static IReadOnlyList<SavedCredential> ReadPasswordCsv(string path, CancellationToken token)
    {
        var result = new List<SavedCredential>();
        if (!File.Exists(path))
            return result;

        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var headerLine = reader.ReadLine();
        if (headerLine is null)
            return result;

        var headers = ParseCsvLine(headerLine).Select(value => value.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToArray();
        var urlIndex = FindHeader(headers, "url", "origin", "website", "website address");
        var userIndex = FindHeader(headers, "username", "username_value", "user name", "login");
        var passIndex = FindHeader(headers, "password", "password_value");
        var nameIndex = FindHeader(headers, "name", "title", "app");
        if (urlIndex < 0 || userIndex < 0 || passIndex < 0)
            throw new InvalidDataException("CSV не похож на экспорт паролей: нужны столбцы URL, username и password.");

        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var fields = ParseCsvLine(line);
            var maxIndex = Math.Max(urlIndex, Math.Max(userIndex, passIndex));
            if (fields.Count <= maxIndex)
                continue;

            var url = fields[urlIndex].Trim();
            var username = fields[userIndex];
            var password = fields[passIndex];
            if (string.IsNullOrEmpty(password) || !TryGetHost(url, out var host))
                continue;

            var display = nameIndex >= 0 && fields.Count > nameIndex && !string.IsNullOrWhiteSpace(fields[nameIndex])
                ? fields[nameIndex]
                : host;
            result.Add(new SavedCredential(host, username, password, display, DateTime.UtcNow));
        }
        return result;
    }

    private static SecretResult DecryptSecret(byte[] encrypted, byte[]? key)
    {
        if (encrypted.Length >= 3)
        {
            var prefix = Encoding.ASCII.GetString(encrypted, 0, 3);
            if (prefix == "v20")
                return new SecretResult(null, AppBound: true, Failed: false);

            if (prefix is "v10" or "v11")
            {
                if (key is null || encrypted.Length < 3 + 12 + 16)
                    return new SecretResult(null, AppBound: false, Failed: true);

                var nonce = encrypted.AsSpan(3, 12).ToArray();
                var tag = encrypted.AsSpan(encrypted.Length - 16, 16).ToArray();
                var ciphertext = encrypted.AsSpan(15, encrypted.Length - 31).ToArray();
                var plaintext = new byte[ciphertext.Length];
                try
                {
                    using var aes = new AesGcm(key, 16);
                    aes.Decrypt(nonce, ciphertext, tag, plaintext);
                    return new SecretResult(Encoding.UTF8.GetString(plaintext), false, false);
                }
                catch (CryptographicException)
                {
                    return new SecretResult(null, false, true);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(nonce);
                    CryptographicOperations.ZeroMemory(tag);
                    CryptographicOperations.ZeroMemory(ciphertext);
                    CryptographicOperations.ZeroMemory(plaintext);
                }
            }
        }

        try
        {
            var plaintext = ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
            try { return new SecretResult(Encoding.UTF8.GetString(plaintext), false, false); }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }
        catch (CryptographicException)
        {
            return new SecretResult(null, false, true);
        }
    }

    private static byte[]? ReadLegacyMasterKey(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            if (!json.RootElement.TryGetProperty("os_crypt", out var osCrypt) ||
                !osCrypt.TryGetProperty("encrypted_key", out var keyElement))
                return null;

            var protectedKey = Convert.FromBase64String(keyElement.GetString() ?? string.Empty);
            try
            {
                if (protectedKey.Length <= 5 || Encoding.ASCII.GetString(protectedKey, 0, 5) != "DPAPI")
                    return null;
                return ProtectedData.Unprotect(
                    protectedKey.AsSpan(5).ToArray(),
                    optionalEntropy: null,
                    DataProtectionScope.CurrentUser);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(protectedKey);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or FormatException or CryptographicException)
        {
            return null;
        }
    }

    private static HashSet<string> GetColumns(SqliteConnection connection, string table)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(reader.GetString(1));
        return result;
    }

    private static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    private static string ReadProfileName(string profilePath)
    {
        var preferences = Path.Combine(profilePath, "Preferences");
        if (File.Exists(preferences))
        {
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(preferences));
                if (json.RootElement.TryGetProperty("profile", out var profile) &&
                    profile.TryGetProperty("name", out var name) &&
                    !string.IsNullOrWhiteSpace(name.GetString()))
                    return name.GetString()!;
            }
            catch (JsonException)
            {
                // Use the physical profile folder name.
            }
        }
        return Path.GetFileName(profilePath);
    }

    private static bool TryGetHost(string url, out string host)
    {
        host = string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return false;
        host = uri.Host.TrimStart('.').ToLowerInvariant();
        return host.Length > 0;
    }

    private static int FindHeader(IReadOnlyList<string> headers, params string[] aliases)
    {
        for (var i = 0; i < headers.Count; i++)
            if (aliases.Contains(headers[i], StringComparer.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    private static List<string> ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var character = line[i];
            if (character == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    value.Append('"');
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (character == ',' && !quoted)
            {
                fields.Add(value.ToString());
                value.Clear();
            }
            else
            {
                value.Append(character);
            }
        }
        fields.Add(value.ToString());
        return fields;
    }
}
