using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace ThreeRad.Services;

internal sealed record UpdateManifest(string Version, string Sha256, string Tag)
{
    public Version ParsedVersion =>
        System.Version.TryParse(Version, out var parsed)
            ? parsed
            : new Version(0, 0);
}

internal sealed class UpdateService
{
    private const string ManifestUrl =
        "https://github.com/zmlsaggg/3rad/releases/latest/download/3rad-update.json";

    private const long MaximumInstallerBytes = 250L * 1024 * 1024;

    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.GZip |
                                 System.Net.DecompressionMethods.Deflate |
                                 System.Net.DecompressionMethods.Brotli,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(8)
    })
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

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

    public async Task<UpdateManifest> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ManifestUrl);
        request.Headers.UserAgent.ParseAdd("3rad-UpdateCheck/1.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.CacheControl = new CacheControlHeaderValue
        {
            NoCache = true,
            NoStore = true
        };

        using var response = await Client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is > 64 * 1024)
            throw new InvalidDataException("Слишком большой файл манифеста обновления.");

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);

        var manifest = await JsonSerializer.DeserializeAsync<UpdateManifest>(
            stream,
            JsonOptions,
            cancellationToken).ConfigureAwait(false);

        if (manifest is null ||
            !System.Version.TryParse(manifest.Version, out _) ||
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

    public async Task<string> DownloadAndVerifyInstallerAsync(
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
        using var downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        downloadTimeout.CancelAfter(TimeSpan.FromMinutes(15));
        var downloadToken = downloadTimeout.Token;

        try
        {
            var setupDownloadUrl =
                $"https://github.com/zmlsaggg/3rad/releases/download/{manifest.Tag}/3rad-Setup.exe";
            using var request = new HttpRequestMessage(HttpMethod.Get, setupDownloadUrl);
            request.Headers.UserAgent.ParseAdd("3rad-Updater/1.0");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

            using var response = await Client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                downloadToken).ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength is > MaximumInstallerBytes)
                throw new InvalidDataException("Размер установщика превышает допустимый предел.");

            await using var input = await response.Content.ReadAsStreamAsync(downloadToken)
                .ConfigureAwait(false);
            await using (var output = new FileStream(
                partialPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 64 * 1024,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[64 * 1024];
                long totalBytes = 0;

                while (true)
                {
                    var read = await input.ReadAsync(buffer, downloadToken).ConfigureAwait(false);
                    if (read == 0)
                        break;

                    totalBytes += read;
                    if (totalBytes > MaximumInstallerBytes)
                        throw new InvalidDataException("Загруженный установщик превышает допустимый размер.");

                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), downloadToken)
                        .ConfigureAwait(false);
                }

                await output.FlushAsync(downloadToken).ConfigureAwait(false);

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
                // Leave cleanup for the next update attempt if the file is temporarily locked.
            }

            throw;
        }
    }

}
