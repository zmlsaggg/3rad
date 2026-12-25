using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ThreeRad.Services;

/// <summary>Small on-disk PNG favicon cache shared by the new-tab and bookmark pages.</summary>
internal sealed class FaviconStore
{
    private const int MaximumIconBytes = 256 * 1024;
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly string _directory;

    public FaviconStore(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(_directory);
    }

    public string? GetFilePath(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;

        var path = Path.Combine(_directory, GetFileName(uri.IdnHost));
        return File.Exists(path) ? path : null;
    }

    public string? GetDataUrl(string url)
    {
        var path = GetFilePath(url);
        if (path is null)
            return null;

        try
        {
            var info = new FileInfo(path);
            if (info.Length is < 8 or > MaximumIconBytes)
                return null;
            return "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(path));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<string?> SaveAsync(string url, Stream favicon)
    {
        ArgumentNullException.ThrowIfNull(favicon);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await favicon.ReadAsync(chunk.AsMemory(0, chunk.Length)).ConfigureAwait(false);
            if (read == 0)
                break;
            if (buffer.Length + read > MaximumIconBytes)
                return null;
            await buffer.WriteAsync(chunk.AsMemory(0, read)).ConfigureAwait(false);
        }

        var bytes = buffer.ToArray();
        if (bytes.Length < PngSignature.Length ||
            !bytes.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature))
            return null;

        Directory.CreateDirectory(_directory);
        var destination = Path.Combine(_directory, GetFileName(uri.IdnHost));
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes).ConfigureAwait(false);
            File.Move(temporary, destination, overwrite: true);
            return "data:image/png;base64," + Convert.ToBase64String(bytes);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static string GetFileName(string host)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(host.TrimEnd('.').ToLowerInvariant()));
        return Convert.ToHexString(bytes).ToLowerInvariant() + ".png";
    }
}
