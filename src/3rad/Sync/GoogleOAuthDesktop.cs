using System.IO;
using System.Net.Http;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ThreeRad.Sync;

internal sealed record GoogleTokenResponse(string AccessToken, string RefreshToken, DateTime ExpiresUtc);

/// <summary>Google's installed-desktop OAuth flow: system browser, loopback listener, state and PKCE S256.</summary>
internal sealed class GoogleOAuthDesktop
{
    private const string Scope = "https://www.googleapis.com/auth/drive.appdata";
    private const string AuthorizeEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private static readonly HttpClient Http = new();
    private readonly string _tokenPath;
    private readonly string _clientId;
    private readonly string _clientSecret;
    private GoogleTokenResponse? _cached;

    public GoogleOAuthDesktop(string tokenPath, string clientId, string clientSecret)
    {
        _tokenPath = tokenPath;
        _clientId = clientId;
        _clientSecret = clientSecret;
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        if (_cached is { } cached && cached.ExpiresUtc > DateTime.UtcNow.AddMinutes(2))
            return cached.AccessToken;

        var refreshToken = LoadRefreshToken();
        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            try
            {
                _cached = await RefreshAsync(refreshToken, cancellationToken);
                return _cached.AccessToken;
            }
            catch (GoogleOAuthException ex) when (ex.ErrorCode is "invalid_grant" or "invalid_client")
            {
                DeleteRefreshToken();
                _cached = null;
            }
        }

        _cached = await AuthorizeAsync(cancellationToken);
        return _cached.AccessToken;
    }

    private async Task<GoogleTokenResponse> AuthorizeAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_clientId))
            throw new InvalidOperationException("GOOGLE_CLIENT_ID не задан. Настройте OAuth Desktop client в GitHub Actions Secrets.");

        var port = GetFreeLoopbackPort();
        var redirectUri = $"http://127.0.0.1:{port}/";
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));

        using var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);
        listener.Start();

        var query = new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = Scope,
            ["access_type"] = "offline",
            ["prompt"] = "consent",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state
        };
        var authorizationUrl = AuthorizeEndpoint + "?" +
            string.Join("&", query.Select(pair =>
                Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));

        try
        {
            Process.Start(new ProcessStartInfo(authorizationUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Не удалось открыть системный браузер для Google OAuth.", ex);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        HttpListenerContext context;
        try
        {
            var pending = listener.GetContextAsync();
            // On timeout the listener is disposed and this request faults; observe it so no unobserved exception is raised.
            _ = pending.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            context = await pending.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Время авторизации Google истекло.");
        }

        var request = context.Request;
        var response = context.Response;
        try
        {
            var returnedState = request.QueryString["state"] ?? string.Empty;
            if (!FixedTimeEquals(state, returnedState))
                throw new InvalidOperationException("Google OAuth вернул неверный state.");
            if (!string.IsNullOrEmpty(request.QueryString["error"]))
                throw new GoogleOAuthException(request.QueryString["error"]!, "Google отклонил авторизацию.");
            var code = request.QueryString["code"];
            if (string.IsNullOrWhiteSpace(code))
                throw new InvalidOperationException("Google OAuth не вернул authorization code.");

            const string page = "<!doctype html><html><meta charset=utf-8><title>3rad</title>" +
                "<body style='font:16px Segoe UI,sans-serif;background:#111216;color:#f5f5f7;display:grid;place-items:center;height:90vh'>" +
                "<main><h2>3rad подключён к Google</h2><p>Можно вернуться в браузер. Это окно можно закрыть.</p></main></body></html>";
            var bytes = Encoding.UTF8.GetBytes(page);
            response.ContentType = "text/html; charset=utf-8";
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, cancellationToken);
            response.Close();

            var token = await ExchangeCodeAsync(code, verifier, redirectUri, cancellationToken);
            SaveRefreshToken(token.RefreshToken);
            return token;
        }
        finally
        {
            try { response.Close(); } catch { }
        }
    }

    private async Task<GoogleTokenResponse> ExchangeCodeAsync(
        string code, string verifier, string redirectUri, CancellationToken cancellationToken)
    {
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = redirectUri
        };
        if (!string.IsNullOrWhiteSpace(_clientSecret))
            fields["client_secret"] = _clientSecret;

        using var content = new FormUrlEncodedContent(fields);
        using var response = await Http.PostAsync(TokenEndpoint, content, cancellationToken);
        return await ReadTokenResponseAsync(response, refreshTokenFallback: null, cancellationToken);
    }

    private async Task<GoogleTokenResponse> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["refresh_token"] = refreshToken,
            ["grant_type"] = "refresh_token"
        };
        if (!string.IsNullOrWhiteSpace(_clientSecret))
            fields["client_secret"] = _clientSecret;

        using var content = new FormUrlEncodedContent(fields);
        using var response = await Http.PostAsync(TokenEndpoint, content, cancellationToken);
        return await ReadTokenResponseAsync(response, refreshToken, cancellationToken);
    }

    private static async Task<GoogleTokenResponse> ReadTokenResponseAsync(
        HttpResponseMessage response, string? refreshTokenFallback, CancellationToken cancellationToken)
    {
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!response.IsSuccessStatusCode)
        {
            var error = root.TryGetProperty("error", out var errorElement) ? errorElement.GetString() : null;
            var description = root.TryGetProperty("error_description", out var descElement) ? descElement.GetString() : null;
            throw new GoogleOAuthException(error ?? "oauth_error", description ?? $"Google OAuth: HTTP {(int)response.StatusCode}.");
        }

        var access = root.GetProperty("access_token").GetString() ?? throw new InvalidDataException("Google не вернул access_token.");
        var refresh = root.TryGetProperty("refresh_token", out var refreshElement)
            ? refreshElement.GetString() ?? refreshTokenFallback
            : refreshTokenFallback;
        if (string.IsNullOrWhiteSpace(refresh))
            throw new InvalidDataException("Google не вернул refresh_token. Повторите авторизацию с prompt=consent.");
        var expiresIn = root.TryGetProperty("expires_in", out var expiresElement) && expiresElement.ValueKind == JsonValueKind.Number && expiresElement.TryGetInt32(out var seconds) ? seconds : 3600;
        return new GoogleTokenResponse(access, refresh, DateTime.UtcNow.AddSeconds(Math.Max(60, expiresIn)));
    }

    private string? LoadRefreshToken()
    {
        if (!File.Exists(_tokenPath))
            return null;
        var protectedBytes = File.ReadAllBytes(_tokenPath);
        try
        {
            var clear = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(clear); }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
        catch (CryptographicException)
        {
            DeleteRefreshToken();
            return null;
        }
        finally { CryptographicOperations.ZeroMemory(protectedBytes); }
    }

    private void SaveRefreshToken(string refreshToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_tokenPath)!);
        var clear = Encoding.UTF8.GetBytes(refreshToken);
        try
        {
            var protectedBytes = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var temp = _tokenPath + ".tmp";
                File.WriteAllBytes(temp, protectedBytes);
                File.Move(temp, _tokenPath, overwrite: true);
            }
            finally { CryptographicOperations.ZeroMemory(protectedBytes); }
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private void DeleteRefreshToken()
    {
        try { if (File.Exists(_tokenPath)) File.Delete(_tokenPath); } catch { }
    }

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("3rad.google-refresh-token.v1");

    private static int GetFreeLoopbackPort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool FixedTimeEquals(string left, string right)
    {
        var a = Encoding.UTF8.GetBytes(left);
        var b = Encoding.UTF8.GetBytes(right);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}

internal sealed class GoogleOAuthException(string errorCode, string message) : Exception(message)
{
    public string ErrorCode { get; } = errorCode;
}
