using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Velopack;
using Velopack.Sources;

namespace ThreeRad.Services;

internal sealed record UpdateManifest(string Version, string Sha256, string Tag)
{
    public Version ParsedVersion =>
        System.Version.TryParse(Version, out var parsed) ? parsed : new Version(0, 0);
}

internal sealed class UpdateService
{
    // Static Velopack feed avoids the shared unauthenticated GitHub Releases API quota.
    private const string ReleaseFeedUrl = "https://github.com/zmlsaggg/3rad/releases/latest/download/";
    private const string LegacyManifestUrl =
        "https://github.com/zmlsaggg/3rad/releases/latest/download/3rad-update.json";
    private const long MaximumInstallerBytes = 250L * 1024 * 1024;

    // Velopack applies up to 10 delta packages by default, so a user several releases behind
    // downloads many small steps. Falling back to the full latest package after one delta
    // installs the newest build directly.
    private readonly UpdateManager _manager = new(
        new SimpleWebSource(ReleaseFeedUrl),
        new UpdateOptions { MaximumDeltasBeforeFallback = 1 });

    private static readonly HttpClient LegacyClient = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip |
                                 DecompressionMethods.Deflate |
                                 DecompressionMethods.Brotli,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(8)
    })
    {
        Timeout = TimeSpan.FromMinutes(15)
    };

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public bool IsInstalled => _manager.IsInstalled;

    public static Version CurrentVersion
    {
        get
        {
            var version = typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 1, 0);
            return new Version(
                Math.Max(0, version.Major),
                Math.Max(0, version.Minor),
                Math.Max(0, version.Build));
        }
    }

    public Task<UpdateInfo?> CheckForUpdateAsync() =>
        _manager.CheckForUpdatesAsync();

    public Task DownloadUpdateAsync(
        UpdateInfo update,
        Action<int>? progress = null,
        CancellationToken cancellationToken = default) =>
        _manager.DownloadUpdatesAsync(update, progress, cancellationToken);

    // Keep the update experience inside 3rad. The updater helper must not show its
    // own legacy progress dialog after the modern in-app progress window has completed.
    public void ApplyUpdateAndRestart(UpdateInfo update) =>
        _manager.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: true, restart: true);

    /// <summary>
    /// One-time bridge for installations created by the former Inno Setup pipeline.
    /// Once the user installs Velopack, all future updates use UpdateManager.
    /// </summary>
    public async Task<UpdateManifest?> CheckLegacyUpdateAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LegacyManifestUrl);
        request.Headers.UserAgent.ParseAdd("3rad-LegacyMigration/1.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };

        using var response = await LegacyClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is > 64 * 1024)
            throw new InvalidDataException("Слишком большой файл манифеста обновления.");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        var manifest = await JsonSerializer.DeserializeAsync<UpdateManifest>(
            stream, JsonOptions, cancellationToken).ConfigureAwait(false);

        if (manifest is null ||
            !Version.TryParse(manifest.Version, out _) ||
            string.IsNullOrWhiteSpace(manifest.Tag) ||
            manifest.Tag != "v" + manifest.Version ||
            string.IsNullOrWhiteSpace(manifest.Sha256) ||
            manifest.Sha256.Length != 64 ||
            !manifest.Sha256.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException("Манифест обновления 3rad имеет неверный формат.");
        }

        return manifest;
    }

    public async Task<string> DownloadAndVerifyLegacySetupAsync(
        UpdateManifest manifest,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var directory = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("Не удалось определить папку для установщика.", nameof(destinationPath));

        Directory.CreateDirectory(directory);
        var partialPath = destinationPath + ".download";
        try
        {
            var url = $"https://github.com/zmlsaggg/3rad/releases/download/{manifest.Tag}/3rad-Setup.exe";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("3rad-LegacyMigration/1.0");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

            using var response = await LegacyClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength is > MaximumInstallerBytes)
                throw new InvalidDataException("Размер установщика превышает допустимый предел.");

            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            await using (var output = new FileStream(
                partialPath, FileMode.Create, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[64 * 1024];
                long totalBytes = 0;
                while (true)
                {
                    var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    totalBytes += read;
                    if (totalBytes > MaximumInstallerBytes)
                        throw new InvalidDataException("Загруженный установщик превышает допустимый размер.");

                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                var actualHash = hash.GetHashAndReset();
                var expectedHash = Convert.FromHexString(manifest.Sha256);
                if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
                    throw new InvalidDataException("SHA-256 установщика не совпадает с манифестом. Файл не будет запущен.");
            }

            File.Move(partialPath, destinationPath, overwrite: true);
            return destinationPath;
        }
        catch
        {
            try
            {
                if (File.Exists(partialPath))
                    File.Delete(partialPath);
            }
            catch
            {
                // Leave cleanup for a later attempt if the file is temporarily locked.
            }

            throw;
        }
    }
}
