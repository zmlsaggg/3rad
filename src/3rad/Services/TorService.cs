using System.IO;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace ThreeRad.Services;

/// <summary>
/// Runs the official Tor Expert Bundle as a local SOCKS5 client. The PAC file routes only .onion
/// destinations through Tor; ordinary sites keep their normal WebView2 connection.
/// This does not turn WebView2 into Tor Browser or provide Tor Browser's fingerprint protections.
/// </summary>
internal sealed class TorService : IDisposable
{
    private const string BundleUrl =
        "https://dist.torproject.org/torbrowser/16.0.4/tor-expert-bundle-windows-x86_64-16.0.4.tar.gz";
    private const int SocksPort = 9151;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(4) };

    private readonly string _root;
    private readonly string _runtimeRoot;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;
    private string _status = "Tor ещё не установлен";
    private bool _disposed;

    public TorService(string dataRoot)
    {
        _root = Path.Combine(dataRoot, "TorBundle");
        _runtimeRoot = Path.Combine(dataRoot, "TorRuntime");
    }

    public string Status => _process is { HasExited: false } ? "Tor запущен · SOCKS5 127.0.0.1:9151" : _status;
    public bool IsInstalled => File.Exists(TorExecutable);
    public bool IsRunning => _process is { HasExited: false };
    public static bool IsOnionUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Host.EndsWith(".onion", StringComparison.OrdinalIgnoreCase);

    public static string PacFilePath(string dataRoot) =>
        Path.Combine(dataRoot, "onion-proxy.pac");

    public static void WritePacFile(string dataRoot)
    {
        Directory.CreateDirectory(dataRoot);
        var path = PacFilePath(dataRoot);
        const string pac = """
            function FindProxyForURL(url, host) {
              host = (host || "").toLowerCase();
              if (host === "localhost" || host === "127.0.0.1" || host === "::1") return "DIRECT";
              if (host.endsWith(".onion")) return "SOCKS5 127.0.0.1:9151";
              return "DIRECT";
            }
            """;
        File.WriteAllText(path, pac, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public async Task InstallAsync(IProgress<string>? progress = null, CancellationToken token = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(token);
        try { await InstallCoreAsync(progress, token); }
        finally { _gate.Release(); }
    }

    public async Task StartAsync(string bridgeText, IProgress<string>? progress = null, CancellationToken token = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(token);
        try
        {
            if (IsRunning && await IsSocksReadyAsync(token))
                return;

            StopCore();
            if (!IsInstalled)
                await InstallCoreAsync(progress, token);

            var torDirectory = Path.GetDirectoryName(TorExecutable)
                ?? throw new InvalidOperationException("Не найдена папка Tor Expert Bundle.");
            var transportExecutable = Directory.EnumerateFiles(_root, "lyrebird.exe", SearchOption.AllDirectories)
                .FirstOrDefault();
            var bridges = ParseBridgeLines(bridgeText);
            if (bridges.Count > 0 && transportExecutable is null)
                throw new InvalidOperationException("В сборке Tor не найден pluggable transport lyrebird.exe.");

            Directory.CreateDirectory(_runtimeRoot);
            var configPath = Path.Combine(_runtimeRoot, "torrc");
            var logPath = Path.Combine(_runtimeRoot, "tor.log");
            var dataPath = Path.Combine(_runtimeRoot, "data");
            Directory.CreateDirectory(dataPath);

            var config = new List<string>
            {
                "ClientOnly 1",
                $"DataDirectory {Quote(dataPath)}",
                $"SocksPort 127.0.0.1:{SocksPort}",
                "SafeSocks 1",
                "SocksPolicy accept 127.0.0.1",
                "SocksPolicy reject *",
                "AvoidDiskWrites 1",
                $"Log notice file {Quote(logPath)}"
            };

            var geoIp = Directory.EnumerateFiles(_root, "geoip", SearchOption.AllDirectories).FirstOrDefault();
            var geoIp6 = Directory.EnumerateFiles(_root, "geoip6", SearchOption.AllDirectories).FirstOrDefault();
            if (geoIp is not null) config.Add($"GeoIPFile {Quote(geoIp)}");
            if (geoIp6 is not null) config.Add($"GeoIPv6File {Quote(geoIp6)}");

            if (bridges.Count > 0)
            {
                config.Add("UseBridges 1");
                config.Add($"ClientTransportPlugin meek_lite,obfs4,snowflake,webtunnel exec {Quote(transportExecutable!)}");
                config.AddRange(bridges);
            }

            File.WriteAllLines(configPath, config, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            progress?.Report("Запускаем локальный Tor и проверяем SOCKS5…");

            var start = new ProcessStartInfo
            {
                FileName = TorExecutable,
                Arguments = $"-f {QuoteArgument(configPath)}",
                WorkingDirectory = torDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            _process = Process.Start(start) ?? throw new InvalidOperationException("Windows не запустил tor.exe.");

            var deadline = DateTime.UtcNow.AddMinutes(5);
            var socksReady = false;
            while (DateTime.UtcNow < deadline)
            {
                token.ThrowIfCancellationRequested();
                if (_process.HasExited)
                {
                    var log = ReadLogTail(logPath);
                    _status = "Tor завершился с ошибкой";
                    throw new InvalidOperationException("Tor не смог запуститься." +
                        (log.Length > 0 ? Environment.NewLine + log : ""));
                }

                if (!socksReady)
                {
                    socksReady = await IsSocksReadyAsync(token);
                    if (socksReady)
                    {
                        _status = "Tor SOCKS5 запущен · устанавливаем соединение с сетью…";
                        progress?.Report(_status);
                    }
                }

                // A listening SOCKS port alone does not mean Tor has finished bootstrapping.
                // Wait for the daemon's explicit 100% bootstrap notice before opening onion pages.
                if (socksReady && IsBootstrapped(logPath))
                {
                    _status = "Tor подключён · SOCKS5 127.0.0.1:9151";
                    progress?.Report(_status);
                    return;
                }

                await Task.Delay(500, token);
            }

            var tail = ReadLogTail(logPath);
            StopCore();
            _status = socksReady ? "Tor не подключился к сети" : "Tor не открыл SOCKS5-порт";
            var timeoutMessage = socksReady
                ? "Tor не завершил подключение к сети за 5 минут."
                : "Tor не открыл локальный SOCKS5-порт за 5 минут.";
            throw new TimeoutException(timeoutMessage +
                (tail.Length > 0 ? Environment.NewLine + tail : ""));
        }
        finally { _gate.Release(); }
    }

    public void Stop()
    {
        if (_disposed) return;
        StopCore();
        _status = "Tor остановлен";
    }

    private async Task InstallCoreAsync(IProgress<string>? progress, CancellationToken token)
    {
        if (IsInstalled)
        {
            _status = "Tor Expert Bundle установлен";
            return;
        }

        Directory.CreateDirectory(_root);
        var archive = Path.Combine(Path.GetTempPath(), "3rad-tor-expert-bundle.tar.gz");
        try
        {
            progress?.Report("Скачиваем официальный Tor Expert Bundle (около 23 МБ)…");
            using (var response = await Http.GetAsync(BundleUrl, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(token);
                await using var destination = new FileStream(archive, FileMode.Create, FileAccess.Write, FileShare.None);
                await source.CopyToAsync(destination, token);
            }

            progress?.Report("Распаковываем Tor и pluggable transports…");
            await Task.Run(() => ExtractSafely(archive, _root, token), token);
            if (!IsInstalled)
                throw new InvalidDataException("В архиве Tor Expert Bundle не найден tor.exe.");
            _status = "Tor Expert Bundle установлен";
            progress?.Report(_status);
        }
        finally
        {
            try { File.Delete(archive); } catch { }
        }
    }

    private static void ExtractSafely(string archivePath, string destinationRoot, CancellationToken token)
    {
        var root = Path.GetFullPath(destinationRoot);
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var input = File.OpenRead(archivePath);
        using var gzip = new GZipStream(input, CompressionMode.Decompress, leaveOpen: false);
        using var reader = new TarReader(gzip, leaveOpen: false);

        TarEntry? entry;
        while ((entry = reader.GetNextEntry(copyData: false)) is not null)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.Name.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('/') ||
                name.Split('/').Any(part => part is ".." or ".")) continue;

            var target = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                !target.Equals(root, StringComparison.OrdinalIgnoreCase))
                continue;

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                continue;

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (entry.DataStream is null) continue;
            using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            entry.DataStream.CopyTo(output);
        }
    }

    private static IReadOnlyList<string> ParseBridgeLines(string? text)
    {
        var result = new List<string>();
        foreach (var raw in (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.Length > 2048 || line.Any(character =>
                    char.IsControl(character) || character is '"' or '\\' or '#' or ';'))
                throw new InvalidDataException("Строка моста содержит недопустимые символы.");

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var hasPrefix = parts.Length > 0 && parts[0].Equals("Bridge", StringComparison.OrdinalIgnoreCase);
            var transport = parts.ElementAtOrDefault(hasPrefix ? 1 : 0);
            if (transport is null || !new[] { "obfs4", "snowflake", "webtunnel", "meek_lite" }
                    .Contains(transport, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Поддерживаются мосты obfs4, Snowflake, WebTunnel и meek_lite.");

            // Bridges copied directly from bridges.torproject.org often omit the torrc keyword.
            result.Add(hasPrefix ? line : "Bridge " + line);
        }
        return result.Distinct(StringComparer.Ordinal).ToArray();
    }

    private async Task<bool> IsSocksReadyAsync(CancellationToken token)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, SocksPort, token);
            return client.Connected;
        }
        catch (SocketException) { return false; }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    private static bool IsBootstrapped(string logPath)
    {
        try
        {
            return File.Exists(logPath) &&
                   File.ReadAllText(logPath).Contains("Bootstrapped 100%", StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static string Quote(string value) =>
        "\"" + value.Replace('\\', '/').Replace("\"", "\\\"") + "\"";

    private static string QuoteArgument(string value) =>
        "\"" + value.Replace("\"", "\\\"") + "\"";

    private static string ReadLogTail(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            var lines = File.ReadAllLines(path);
            return string.Join(Environment.NewLine, lines.TakeLast(12));
        }
        catch { return ""; }
    }

    private void StopCore()
    {
        var process = _process;
        _process = null;
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch { }
        finally { process.Dispose(); }
    }

    private string TorExecutable =>
        Directory.Exists(_root)
            ? Directory.EnumerateFiles(_root, "tor.exe", SearchOption.AllDirectories).FirstOrDefault() ?? ""
            : "";

    private static string QuoteArgumentForLog(string value) => value.Replace(Environment.NewLine, " ");

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(TorService));
    }

    public void Dispose()
    {
        if (_disposed) return;
        StopCore();
        _disposed = true;
        _gate.Dispose();
    }
}
