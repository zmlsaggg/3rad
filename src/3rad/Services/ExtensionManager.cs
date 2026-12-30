using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Security;

namespace ThreeRad.Services;

internal sealed record InstalledExtension(
    string Id, string Name, string Version, bool Enabled, bool BuiltIn, string? OptionsUrl, string? PopupUrl);

/// <summary>
/// Installs extensions into the browser profile. WebView2 loads them from unpacked folders and keeps
/// their settings under an ID of its own; <paramref name="profileIds"/> maps store IDs to those.
/// </summary>
internal sealed class ExtensionManager(
    string bundledRoot, string installRoot, Dictionary<string, string> profileIds, Action saveProfileIds)
{
    /// <summary>Chromium accepts comments in manifests.</summary>
    public static readonly JsonSerializerOptions ManifestJson =
        new() { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static readonly Dictionary<string, string> BuiltInFolders = new()
    {
        ["ddkjiahejlhfcafbddmgiahcphecmpfh"] = "ublock-origin-lite",
        ["mnjggcdmjocbbbhaepdhchncahnbgone"] = "sponsorblock"
    };

    private readonly SemaphoreSlim _gate = new(1);

    public IReadOnlyList<InstalledExtension> Installed { get; private set; } = [];

    /// <summary>Puts the bundled extensions into a new profile and repairs entries the profile has lost.</summary>
    public Task StartAsync(CoreWebView2Profile profile) => RunAsync(profile, async () =>
    {
        // First-run extension setup can copy thousands of small files. Do it off the WPF
        // dispatcher so the first top-level Navigate() is not held up by disk I/O.
        await Task.Run(() =>
        {
            Directory.CreateDirectory(installRoot);
            FinishInterruptedInstalls();
            foreach (var (id, _) in BuiltInFolders)
            {
                var bundled = Path.Combine(bundledRoot, BuiltInFolders[id]);
                if (!HasManifest(GetFolder(id)) && HasManifest(bundled))
                {
                    DeleteFolder(GetFolder(id));
                    CopyFolder(bundled, GetFolder(id));
                }
            }
        });

        var present = (await profile.GetBrowserExtensionsAsync()).Select(extension => extension.Id).ToHashSet();
        foreach (var id in BuiltInFolders.Keys.Union(profileIds.Keys).ToArray())
        {
            if (profileIds.TryGetValue(id, out var profileId) && present.Contains(profileId))
                continue;

            if (HasManifest(GetFolder(id)))
                await AddToProfileAsync(profile, id);
            else
                profileIds.Remove(id);
        }
    });

    /// <summary>Installs an extension from the store or updates it, keeping its settings.</summary>
    public Task InstallAsync(
        CoreWebView2Profile profile, ExtensionStore store, string id, string browserVersion, Action<int> reportPercent) =>
        RunAsync(profile, async () =>
        {
            var folder = GetFolder(id);
            var package = folder + ".crx";
            var fresh = folder + ".new";
            try
            {
                DeleteFolder(fresh);
                await store.DownloadAsync(id, browserVersion, package, reportPercent);
                await Task.Run(() =>
                {
                    var key = CrxPackage.Extract(package, id, fresh);
                    // The key gives the extension its store ID, which websites may address it by. Built-in
                    // extensions came without it, and adding it now would drop the settings saved so far.
                    if (!BuiltInFolders.ContainsKey(id))
                        WriteKey(fresh, key);
                });
                await ReplaceAsync(profile, id, fresh);
            }
            finally
            {
                File.Delete(package);
                DeleteFolder(fresh);
            }
        });

    /// <returns>IDs of the installed extensions that have a newer version in the store.</returns>
    public async Task<IReadOnlyList<string>> FindUpdatesAsync(ExtensionStore store)
    {
        var latest = await store.GetVersionsAsync(Installed.Select(extension => extension.Id));
        return Installed
            .Where(extension => latest.TryGetValue(extension.Id, out var version) &&
                                ParseVersion(version) > ParseVersion(extension.Version))
            .Select(extension => extension.Id)
            .ToArray();
    }

    public Task SetEnabledAsync(CoreWebView2Profile profile, string id, bool enabled) => RunAsync(profile, async () =>
        await (await FindAsync(profile, id) ?? await AddToProfileAsync(profile, id)).EnableAsync(enabled));

    public Task RemoveAsync(CoreWebView2Profile profile, string id) => RunAsync(profile, async () =>
    {
        if (await FindAsync(profile, id) is { } extension)
            await extension.RemoveAsync();
        profileIds.Remove(id);
        DeleteFolder(GetFolder(id));
    });

    public async Task<int> ImportUnpackedAsync(CoreWebView2Profile profile, IEnumerable<ImportedBrowserExtension> candidates)
    {
        var imported = 0;
        var list = candidates.Take(256).ToArray();
        await RunAsync(profile, async () =>
        {
            foreach (var candidate in list)
            {
                if (!Directory.Exists(candidate.SourceDirectory) || !HasManifest(candidate.SourceDirectory))
                    continue;

                var identity = candidate.Id + "\n" + candidate.Version + "\n" + Path.GetFullPath(candidate.SourceDirectory);
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant()[..20];
                var id = "imported-" + hash;
                var destination = GetFolder(id);
                if (HasManifest(destination))
                    continue;

                try
                {
                    await Task.Run(() => CopyFolderSafely(candidate.SourceDirectory, destination));
                    var manifest = ReadManifest(destination);
                    if (manifest["manifest_version"]?.GetValue<int>() is not (2 or 3) ||
                        manifest["name"] is null || manifest["version"] is null)
                        throw new InvalidDataException("Расширение не содержит совместимый манифест.");

                    var added = await AddToProfileAsync(profile, id);
                    await added.EnableAsync(false);
                    imported++;
                }
                catch
                {
                    profileIds.Remove(id);
                    DeleteFolder(destination);
                }
            }
        });
        return imported;
    }

    /// <returns>The path of the extension's icon, or null.</returns>
    public string? FindIcon(string id)
    {
        if (!Installed.Any(extension => extension.Id == id) ||
            ReadManifest(GetFolder(id))["icons"] is not JsonObject { Count: > 0 } icons)
            return null;

        var folder = Path.GetFullPath(GetFolder(id)).TrimEnd(Path.DirectorySeparatorChar) +
                     Path.DirectorySeparatorChar;
        var largest = icons.MaxBy(icon => int.TryParse(icon.Key, out var size) ? size : 0).Value!.GetValue<string>();
        var relative = largest.TrimStart('/', '\\');
        var path = Path.GetFullPath(Path.Combine(folder, relative));
        return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
    }

    // One change at a time: each of them moves folders or edits the profile.
    private async Task RunAsync(CoreWebView2Profile profile, Func<Task> change)
    {
        await _gate.WaitAsync();
        try
        {
            await change();
        }
        finally
        {
            try
            {
                saveProfileIds();
                await RefreshAsync(profile);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private async Task RefreshAsync(CoreWebView2Profile profile)
    {
        var loaded = (await profile.GetBrowserExtensionsAsync()).ToDictionary(extension => extension.Id);
        Installed = profileIds.Where(entry => HasManifest(GetFolder(entry.Key))).Select(entry =>
        {
            var (id, profileId) = entry;
            var manifest = ReadManifest(GetFolder(id));
            var extension = loaded.GetValueOrDefault(profileId);
            return new InstalledExtension(
                id,
                extension?.Name ?? manifest["name"]!.GetValue<string>(),
                manifest["version"]!.GetValue<string>(),
                extension?.IsEnabled == true,
                BuiltInFolders.ContainsKey(id),
                GetPage(manifest["options_ui"]?["page"] ?? manifest["options_page"]),
                GetPage((manifest["action"] ?? manifest["browser_action"])?["default_popup"]));

            string? GetPage(JsonNode? page) =>
                page?.GetValue<string>() is { Length: > 0 } path ? $"chrome-extension://{profileId}/{path.TrimStart('/')}" : null;
        }).ToArray();
    }

    /// <summary>
    /// True when the address is a page of an installed, enabled extension (chrome-extension://{profile id}/...).
    /// Only such pages may open in a tab; other chrome-extension addresses stay blocked.
    /// </summary>
    public bool OwnsEnabledPage(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) ||
            !parsed.Scheme.Equals("chrome-extension", StringComparison.OrdinalIgnoreCase))
            return false;
        return Installed.Any(extension => extension.Enabled &&
            profileIds.TryGetValue(extension.Id, out var profileId) &&
            profileId.Equals(parsed.Host, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<CoreWebView2BrowserExtension?> FindAsync(CoreWebView2Profile profile, string id) =>
        (await profile.GetBrowserExtensionsAsync())
        .FirstOrDefault(extension => extension.Id == profileIds.GetValueOrDefault(id));

    private async Task<CoreWebView2BrowserExtension> AddToProfileAsync(CoreWebView2Profile profile, string id)
    {
        var added = await profile.AddBrowserExtensionAsync(GetFolder(id));
        profileIds[id] = added.Id;
        return added;
    }

    // The folder keeps its name, because the profile remembers the path.
    private async Task ReplaceAsync(CoreWebView2Profile profile, string id, string fresh)
    {
        var folder = GetFolder(id);
        var previous = folder + ".old";
        var disabled = await FindAsync(profile, id) is { IsEnabled: false };

        DeleteFolder(previous);
        if (Directory.Exists(folder))
            Directory.Move(folder, previous);
        try
        {
            Directory.Move(fresh, folder);
            var added = await AddToProfileAsync(profile, id);
            if (disabled)
                await added.EnableAsync(false);
        }
        catch when (Directory.Exists(previous))
        {
            DeleteFolder(folder);
            Directory.Move(previous, folder);
            await AddToProfileAsync(profile, id);
            throw;
        }
        catch
        {
            DeleteFolder(folder);
            throw;
        }

        DeleteFolder(previous);
    }

    private void FinishInterruptedInstalls()
    {
        foreach (var previous in Directory.GetDirectories(installRoot, "*.old"))
        {
            if (!HasManifest(Path.ChangeExtension(previous, null)))
            {
                DeleteFolder(Path.ChangeExtension(previous, null));
                Directory.Move(previous, Path.ChangeExtension(previous, null));
            }
            else
            {
                DeleteFolder(previous);
            }
        }

        foreach (var fresh in Directory.GetDirectories(installRoot, "*.new"))
            DeleteFolder(fresh);
    }

    /// <summary>Text of a file inside an installed extension, or null when it is missing or lies outside its folder.</summary>
    public string? ReadPackageText(string id, string relativePath)
    {
        if (!Installed.Any(extension => extension.Id == id))
            return null;
        var folder = Path.GetFullPath(GetFolder(id)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(folder, relativePath.TrimStart('/', '\\')));
        if (!path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) || !File.Exists(path) || new FileInfo(path).Length > 2_000_000)
            return null;
        return File.ReadAllText(path);
    }

    /// <summary>
    /// What the manifest asks for: permission names ("cookies", "scripting", "activeTab") and host patterns
    /// ("https://*.example.com/*", "&lt;all_urls&gt;").
    /// </summary>
    public (HashSet<string> Names, List<string> Hosts) Permissions(string id)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var hosts = new List<string>();
        try
        {
            var manifest = ReadManifest(GetFolder(id));
            foreach (var source in new[] { "permissions", "host_permissions" })
            {
                if (manifest[source] is not JsonArray list)
                    continue;
                foreach (var node in list)
                {
                    var text = node?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(text))
                        continue;
                    if (source == "host_permissions" || text.Contains("://", StringComparison.Ordinal) || text == "<all_urls>")
                        hosts.Add(text);
                    else
                        names.Add(text);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or FormatException)
        {
            CrashLog.Write("extension permissions", ex);
        }
        return (names, hosts);
    }

    private string GetFolder(string id) => Path.Combine(installRoot, BuiltInFolders.GetValueOrDefault(id, id));

    private static bool HasManifest(string folder) => File.Exists(Path.Combine(folder, "manifest.json"));

    private static JsonNode ReadManifest(string folder) =>
        JsonSerializer.Deserialize<JsonNode>(File.ReadAllText(Path.Combine(folder, "manifest.json")), ManifestJson)!;

    private static void WriteKey(string folder, byte[] key)
    {
        var manifest = ReadManifest(folder);
        manifest["key"] = Convert.ToBase64String(key);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), manifest.ToJsonString());
    }

    private static Version ParseVersion(string version) =>
        Version.TryParse(version.Contains('.') ? version : version + ".0", out var parsed) ? parsed : new Version(0, 0);

    private static void DeleteFolder(string folder)
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    private static void CopyFolderSafely(string source, string destination)
    {
        const int maxFiles = 10000;
        const long maxBytes = 100L * 1024 * 1024;
        var count = 0;
        long totalBytes = 0;

        void CopyDirectory(string from, string to)
        {
            if ((File.GetAttributes(from) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Символические ссылки в пакете расширения не поддерживаются.");

            Directory.CreateDirectory(to);
            foreach (var entry in Directory.EnumerateFileSystemEntries(from))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Пакет расширения содержит символическую ссылку.");

                var target = Path.Combine(to, Path.GetFileName(entry));
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    CopyDirectory(entry, target);
                    continue;
                }

                var info = new FileInfo(entry);
                count++;
                totalBytes += info.Length;
                if (count > maxFiles || totalBytes > maxBytes)
                    throw new InvalidDataException("Пакет расширения превышает ограничения (10 000 файлов / 100 МБ).");
                File.Copy(entry, target, overwrite: false);
            }
        }

        CopyDirectory(Path.GetFullPath(source), Path.GetFullPath(destination));
    }

    private static void CopyFolder(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        foreach (var directory in Directory.EnumerateDirectories(source))
            CopyFolder(directory, Path.Combine(destination, Path.GetFileName(directory)));
    }
}
