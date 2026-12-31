using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ThreeRad.Sync;

internal sealed record GoogleDriveFile(string Id, string Name, long Version);

/// <summary>Drive v3 client restricted to the hidden appDataFolder space.</summary>
internal sealed class GoogleDriveAppDataClient(HttpClient httpClient, Func<CancellationToken, Task<string>> getAccessToken)
{
    private const string ApiRoot = "https://www.googleapis.com/drive/v3";
    private const string UploadRoot = "https://www.googleapis.com/upload/drive/v3";

    public async Task<IReadOnlyList<GoogleDriveFile>> ListSyncFilesAsync(CancellationToken cancellationToken = default)
    {
        var query = "'appDataFolder' in parents and trashed = false";
        var url = ApiRoot + "/files?spaces=appDataFolder&pageSize=1000&fields=files(id,name,version)" +
                  "&q=" + Uri.EscapeDataString(query);
        using var request = await CreateAuthorizedRequestAsync(HttpMethod.Get, url, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        if (!document.RootElement.TryGetProperty("files", out var files))
            return [];

        return files.EnumerateArray()
            .Select(item => new GoogleDriveFile(
                item.GetProperty("id").GetString() ?? string.Empty,
                item.GetProperty("name").GetString() ?? string.Empty,
                ReadVersion(item)))
            .Where(item => item.Id.Length > 0 &&
                           (item.Name.Equals("sync.bin", StringComparison.OrdinalIgnoreCase) ||
                            (item.Name.StartsWith("sync-", StringComparison.OrdinalIgnoreCase) &&
                             item.Name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))))
            .ToArray();
    }

    public async Task<byte[]> DownloadAsync(string fileId, CancellationToken cancellationToken = default)
    {
        var url = ApiRoot + "/files/" + Uri.EscapeDataString(fileId) + "?alt=media";
        using var request = await CreateAuthorizedRequestAsync(HttpMethod.Get, url, cancellationToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    public async Task UploadAsync(string name, byte[] encryptedContent, CancellationToken cancellationToken = default)
    {
        var files = await ListSyncFilesAsync(cancellationToken);
        var existing = files.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var boundary = "3rad_" + Guid.NewGuid().ToString("N");
        var metadata = existing is null
            ? JsonSerializer.Serialize(new { name, parents = new[] { "appDataFolder" } })
            : JsonSerializer.Serialize(new { name });

        using var body = new MemoryStream();
        var header = Encoding.UTF8.GetBytes(
            $"--{boundary}\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n{metadata}\r\n" +
            $"--{boundary}\r\nContent-Type: application/octet-stream\r\n\r\n");
        await body.WriteAsync(header, cancellationToken);
        await body.WriteAsync(encryptedContent, cancellationToken);
        await body.WriteAsync(Encoding.UTF8.GetBytes($"\r\n--{boundary}--"), cancellationToken);
        body.Position = 0;

        var method = existing is null ? HttpMethod.Post : HttpMethod.Patch;
        var endpoint = existing is null
            ? UploadRoot + "/files?uploadType=multipart&fields=id,name,version"
            : UploadRoot + "/files/" + Uri.EscapeDataString(existing.Id) + "?uploadType=multipart&fields=id,name,version";
        using var request = await CreateAuthorizedRequestAsync(method, endpoint, cancellationToken);
        request.Content = new StreamContent(body);
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/related; boundary={boundary}");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private async Task<HttpRequestMessage> CreateAuthorizedRequestAsync(
        HttpMethod method, string url, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", await getAccessToken(cancellationToken));
        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new HttpRequestException(
            $"Google Drive вернул HTTP {(int)response.StatusCode}: {body}",
            null,
            response.StatusCode);
    }

    /// <summary>
    /// Drive returns "version" as a JSON string (for example "12"), not a number. Both forms are accepted.
    /// </summary>
    private static long ReadVersion(JsonElement item)
    {
        if (!item.TryGetProperty("version", out var version))
            return 0;
        if (version.ValueKind == JsonValueKind.Number && version.TryGetInt64(out var number))
            return number;
        return version.ValueKind == JsonValueKind.String && long.TryParse(version.GetString(), out var parsed) ? parsed : 0;
    }
}
