using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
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
    private const long MaximumArchiveBytes = 64L * 1024 * 1024;
    private const long MaximumExpandedBytes = 512L * 1024 * 1024;
    private const long MaximumEntryBytes = 128L * 1024 * 1024;
    private const int MaximumArchiveEntries = 20_000;
    private const string ExpectedBundleSha256 = "a604c095282582fb7a466a47c945715f0ea148cbe8bbfe71a070970c702dbbd9";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(4) };

    private readonly string _root;
    private readonly string _runtimeRoot;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly int _socksPort;
    private TcpListener? _pacListener;
    private CancellationTokenSource? _pacCancellation;
    private Task? _pacServerTask;
    private Process? _process;
    private TorProcessJob? _processJob;
    private string _status = "Tor ещё не установлен";
    private bool _disposed;

    public TorService(string dataRoot)
    {
        _root = Path.Combine(dataRoot, "TorBundle");
        // torrc includes private bridge addresses and tor.log can record bridge endpoints.
        // Keep runtime state in a per-instance temp directory and remove it when Tor stops.
        _runtimeRoot = Path.Combine(Path.GetTempPath(), "3rad-tor-runtime-" + Guid.NewGuid().ToString("N"));
        _socksPort = FindFreeLoopbackPort();
    }

    public string Status => _process is { HasExited: false }
        ? $"Tor запущен · SOCKS5 127.0.0.1:{_socksPort}" : _status;
    public bool IsInstalled => File.Exists(TorExecutable);
    public bool IsRunning => _process is { HasExited: false };
    public bool IsInstalling { get; private set; }
    public static bool IsOnionUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Host.TrimEnd('.').EndsWith(".onion", StringComparison.OrdinalIgnoreCase);

    private static int FindFreeLoopbackPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private string BuildPacContents() => string.Join("\n", new[]
    {
        "function FindProxyForURL(url, host) {",
        "  host = (host || \"\").toLowerCase().replace(/\\.$/, \"\");",
        "  if (host === \"localhost\" || host === \"127.0.0.1\" || host === \"::1\") return \"DIRECT\";",
        $"  if (host.endsWith(\".onion\")) return \"SOCKS5 127.0.0.1:{_socksPort}\";",
        "  return \"DIRECT\";",
        "}"
    });

    public Uri StartPacServer()
    {
        ThrowIfDisposed();
        if (_pacListener is not null)
        {
            var active = (IPEndPoint)_pacListener.LocalEndpoint;
            return new Uri($"http://127.0.0.1:{active.Port}/onion-proxy.pac");
        }

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(8);
        _pacListener = listener;
        _pacCancellation = new CancellationTokenSource();
        _pacServerTask = Task.Run(() => ServePacRequestsAsync(listener, _pacCancellation.Token));
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        return new Uri($"http://127.0.0.1:{endpoint.Port}/onion-proxy.pac");
    }

    /// <summary>Serves PAC over a loopback HTTP endpoint and never binds to a public interface.</summary>
    private async Task ServePacRequestsAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (token.IsCancellationRequested) { break; }

            // Each connection gets its own task. Browsers open speculative connections for PAC;
            // one silent client must not block the accept loop and stall every network request.
            _ = Task.Run(() => ServePacClientAsync(client, token), token);
        }
    }

    private async Task ServePacClientAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                idle.CancelAfter(TimeSpan.FromSeconds(5));
                var readToken = idle.Token;

                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync(readToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine)) return;
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(readToken).ConfigureAwait(false))) { }

                var ok = requestLine.StartsWith("GET /onion-proxy.pac ", StringComparison.Ordinal);
                var body = Encoding.UTF8.GetBytes(ok ? BuildPacContents() : "Not Found");
                var header = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {(ok ? "200 OK" : "404 Not Found")}\r\n" +
                    $"Content-Type: {(ok ? "application/x-ns-proxy-autoconfig" : "text/plain")}\r\n" +
                    $"Content-Length: {body.Length}\r\n" +
                    "Cache-Control: no-store\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header, token).ConfigureAwait(false);
                await stream.WriteAsync(body, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // Browser PAC probes can disconnect once the response is received, or stay idle.
            }
        }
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
            if (IsRunning && await IsSocksReadyAsync(token) &&
                IsBootstrapped(Path.Combine(_runtimeRoot, "tor.log")))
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
                $"SocksPort 127.0.0.1:{_socksPort}",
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

            // Tor validates its own configuration first. A bad option then reports its name instead of an empty log.
            var verify = new ProcessStartInfo
            {
                FileName = TorExecutable,
                Arguments = $"--verify-config -f {QuoteArgument(configPath)}",
                WorkingDirectory = torDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var check = Process.Start(verify) ?? throw new InvalidOperationException("Windows не запустил tor.exe."))
            {
                var checkOutput = check.StandardOutput.ReadToEndAsync(token);
                var checkErrors = check.StandardError.ReadToEndAsync(token);
                await check.WaitForExitAsync(token);
                if (check.ExitCode != 0)
                {
                    var text = (await checkOutput) + Environment.NewLine + (await checkErrors);
                    var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).TakeLast(8);
                    throw new InvalidOperationException("Tor отклонил настройки (код 0x" + check.ExitCode.ToString("X") + ")." +
                        Environment.NewLine + string.Join(Environment.NewLine, lines));
                }
            }

            progress?.Report("Запускаем локальный Tor и проверяем SOCKS5…");

            // Output is kept so that an early exit says why, even when Tor fails before it writes its log.
            var startupOutput = new List<string>();
            var startupLock = new object();
            void Keep(object? _, DataReceivedEventArgs args)
            {
                if (args.Data is null) return;
                lock (startupLock) startupOutput.Add(args.Data);
            }
            var start = new ProcessStartInfo
            {
                FileName = TorExecutable,
                Arguments = $"-f {QuoteArgument(configPath)}",
                WorkingDirectory = torDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            _process = Process.Start(start) ?? throw new InvalidOperationException("Windows не запустил tor.exe.");
            _process.OutputDataReceived += Keep;
            _process.ErrorDataReceived += Keep;
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            // KILL_ON_JOB_CLOSE also terminates lyrebird.exe if 3rad is force-closed or crashes.
            _processJob = TorProcessJob.TryCreateAndAssign(_process);

            var deadline = DateTime.UtcNow.AddMinutes(5);
            var socksReady = false;
            while (DateTime.UtcNow < deadline)
            {
                token.ThrowIfCancellationRequested();
                if (_process.HasExited)
                {
                    var log = ReadLogTail(logPath);
                    string printed;
                    lock (startupLock) printed = string.Join(Environment.NewLine, startupOutput.TakeLast(8));
                    _status = "Tor завершился с ошибкой";
                    var details = string.Join(Environment.NewLine, new[] { log, printed }.Where(part => part.Length > 0));
                    throw new InvalidOperationException("Tor не смог запуститься (код 0x" + _process.ExitCode.ToString("X") + ")." +
                        (details.Length > 0 ? Environment.NewLine + details : ""));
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
                    _status = $"Tor подключён · SOCKS5 127.0.0.1:{_socksPort}";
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
        catch (OperationCanceledException)
        {
            StopCore();
            _status = "Запуск Tor отменён";
            throw;
        }
        catch
        {
            StopCore();
            throw;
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

        IsInstalling = true;
        var staging = _root + ".new";
        var archive = Path.Combine(Path.GetTempPath(), "3rad-tor-" + Guid.NewGuid().ToString("N") + ".tar.gz");
        try
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
            Directory.CreateDirectory(staging);

            progress?.Report("Скачиваем официальный Tor Expert Bundle…");
            using (var response = await Http.GetAsync(BundleUrl, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is > MaximumArchiveBytes)
                    throw new InvalidDataException("Архив Tor превышает допустимый размер 64 МБ.");

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var source = await response.Content.ReadAsStreamAsync(token);
                await using var destination = new FileStream(
                    archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.WriteThrough);
                var buffer = new byte[81920];
                long received = 0;
                for (int read; (read = await source.ReadAsync(buffer, token)) > 0;)
                {
                    received += read;
                    if (received > MaximumArchiveBytes)
                        throw new InvalidDataException("Загрузка Tor превысила допустимый размер 64 МБ.");
                    hash.AppendData(buffer, 0, read);
                    await destination.WriteAsync(buffer.AsMemory(0, read), token);
                }
                destination.Flush(flushToDisk: true);

                var actualHash = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                if (!actualHash.Equals(ExpectedBundleSha256, StringComparison.Ordinal))
                    throw new CryptographicException("SHA-256 архива Tor не совпадает с опубликованной контрольной суммой Tor Project.");
            }

            progress?.Report("Проверяем архив и распаковываем Tor…");
            await Task.Run(() => ExtractSafely(archive, staging, token), token);
            if (!Directory.EnumerateFiles(staging, "tor.exe", SearchOption.AllDirectories).Any())
                throw new InvalidDataException("В архиве Tor Expert Bundle не найден tor.exe.");

            // Keep the previous install untouched until the verified staging folder is complete.
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
            Directory.Move(staging, _root);
            _status = "Tor Expert Bundle установлен и проверен";
            progress?.Report(_status);
        }
        finally
        {
            IsInstalling = false;
            try { File.Delete(archive); } catch { }
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { }
        }
    }

    private static void ExtractSafely(string archivePath, string destinationRoot, CancellationToken token)
    {
        if (new FileInfo(archivePath).Length > MaximumArchiveBytes)
            throw new InvalidDataException("Архив Tor превышает допустимый размер.");

        var root = Path.GetFullPath(destinationRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var input = File.OpenRead(archivePath);
        using var gzip = new GZipStream(input, CompressionMode.Decompress, leaveOpen: false);
        using var reader = new TarReader(gzip, leaveOpen: false);

        TarEntry? entry;
        var entryCount = 0;
        long totalWritten = 0;
        while ((entry = reader.GetNextEntry(copyData: false)) is not null)
        {
            token.ThrowIfCancellationRequested();
            if (++entryCount > MaximumArchiveEntries)
                throw new InvalidDataException("В архиве Tor слишком много элементов.");

            var name = entry.Name.Replace('\\', '/');
            var parts = name.Split('/');
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('/') || Path.IsPathRooted(name) ||
                name.Contains(':') || parts.Any(part => part is ".." or "."))
                throw new InvalidDataException("В архиве Tor обнаружен недопустимый путь.");

            var target = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Путь элемента архива выходит за пределы папки Tor.");

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            // Do not materialize links, devices, sparse files, or other special archive entries.
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                continue;
            if (entry.Length < 0 || entry.Length > MaximumEntryBytes ||
                totalWritten + entry.Length > MaximumExpandedBytes)
                throw new InvalidDataException("Распакованный архив Tor превышает допустимый размер.");

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (entry.DataStream is null)
            {
                if (entry.Length == 0) { using var empty = File.Create(target); continue; }
                throw new InvalidDataException("В архиве Tor отсутствует поток данных файла.");
            }

            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            long entryWritten = 0;
            for (int read; (read = entry.DataStream.Read(buffer, 0, buffer.Length)) > 0;)
            {
                entryWritten += read;
                totalWritten += read;
                if (entryWritten > MaximumEntryBytes || totalWritten > MaximumExpandedBytes)
                    throw new InvalidDataException("Распакованный архив Tor превышает допустимый размер.");
                output.Write(buffer, 0, read);
            }

            if (entryWritten != entry.Length)
                throw new InvalidDataException("Длина файла в архиве Tor не совпадает с заголовком.");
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
            await client.ConnectAsync(IPAddress.Loopback, _socksPort, token);
            return client.Connected;
        }
        catch (SocketException) { return false; }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    private static string ReadRecentLogText(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var count = (int)Math.Min(stream.Length, 64 * 1024);
            stream.Seek(-count, SeekOrigin.End);
            var bytes = new byte[count];
            var read = stream.Read(bytes, 0, count);
            return Encoding.UTF8.GetString(bytes, 0, read);
        }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    private static bool IsBootstrapped(string logPath) =>
        ReadRecentLogText(logPath).Contains("Bootstrapped 100%", StringComparison.OrdinalIgnoreCase);

    private static string Quote(string value) =>
        "\"" + value.Replace('\\', '/').Replace("\"", "\\\"") + "\"";

    private static string QuoteArgument(string value) =>
        "\"" + value.Replace("\"", "\\\"") + "\"";

    private static string ReadLogTail(string path)
    {
        try
        {
            return string.Join(Environment.NewLine,
                ReadRecentLogText(path).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).TakeLast(12));
        }
        catch { return ""; }
    }

    private void StopCore()
    {
        var process = _process;
        var job = _processJob;
        _process = null;
        _processJob = null;
        try
        {
            if (process is not null && !process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch { }
        finally
        {
            // Closing the job handle is the final kill-on-close guarantee for every child process.
            job?.Dispose();
            process?.Dispose();
            try
            {
                if (Directory.Exists(_runtimeRoot))
                    Directory.Delete(_runtimeRoot, recursive: true);
            }
            catch
            {
                // The runtime contains bridge/configuration state; cleanup is best-effort on Windows.
            }
        }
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
        try { _pacCancellation?.Cancel(); } catch { }
        try { _pacListener?.Stop(); } catch { }
        try { _pacServerTask?.Wait(TimeSpan.FromSeconds(1)); } catch { }
        _pacCancellation?.Dispose();
        _gate.Dispose();
    }
}
