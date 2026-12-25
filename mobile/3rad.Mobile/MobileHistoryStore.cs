using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

internal sealed record MobileHistoryEntry(string Url, string Title, DateTimeOffset VisitedAt);

/// <summary>Encrypted local browsing history. The AES-GCM key is protected by MAUI SecureStorage.</summary>
internal sealed class MobileHistoryStore
{
    private const int MaximumEntries = 500;
    private const string KeyName = "3rad.mobile.history-key.v1";
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("3RDHST01");
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _path = Path.Combine(FileSystem.AppDataDirectory, "history.bin");
    private readonly string _legacyPath = Path.Combine(FileSystem.AppDataDirectory, "history.json");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task RecordVisitAsync(string url, string title)
    {
        if (!IsWebUrl(url))
            return;

        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            entries.RemoveAll(entry => entry.Url.Equals(url, StringComparison.OrdinalIgnoreCase));
            entries.Insert(0, new MobileHistoryEntry(url, title, DateTimeOffset.UtcNow));
            entries = entries.Take(MaximumEntries).ToList();
            await WriteCoreAsync(entries);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<MobileHistoryEntry>> ExportAllAsync()
    {
        await _gate.WaitAsync();
        try { return (await ReadCoreAsync()).ToArray(); }
        finally { _gate.Release(); }
    }

    public async Task ImportAsync(IEnumerable<MobileHistoryEntry> imported)
    {
        ArgumentNullException.ThrowIfNull(imported);
        await _gate.WaitAsync();
        try
        {
            var merged = (await ReadCoreAsync()).Concat(imported)
                .Where(entry => IsWebUrl(entry.Url))
                .GroupBy(entry => entry.Url, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(entry => entry.VisitedAt).First())
                .OrderByDescending(entry => entry.VisitedAt)
                .Take(MaximumEntries)
                .ToList();
            await WriteCoreAsync(merged);
        }
        finally { _gate.Release(); }
    }


    public async Task<IReadOnlyList<MobileHistoryEntry>> SearchAsync(string query, int count = 6)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var terms = query.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            return entries
                .Where(entry => terms.All(term =>
                    entry.Url.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    entry.Title.Contains(term, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(entry => entry.VisitedAt)
                .Take(Math.Clamp(count, 1, 12))
                .ToArray();
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<MobileHistoryEntry>> GetRecentAsync(int count = 100)
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            return entries.Take(Math.Clamp(count, 1, MaximumEntries)).ToArray();
        }
        finally { _gate.Release(); }
    }

    public Task ClearAsync() => ClearAsync(null);

    public async Task ClearAsync(DateTimeOffset? since)
    {
        await _gate.WaitAsync();
        try
        {
            if (since is null)
            {
                if (File.Exists(_path))
                    File.Delete(_path);
                if (File.Exists(_legacyPath))
                    File.Delete(_legacyPath);
                return;
            }

            var entries = await ReadCoreAsync();
            entries.RemoveAll(entry => entry.VisitedAt >= since.Value);
            await WriteCoreAsync(entries);
        }
        finally { _gate.Release(); }
    }

    private async Task<List<MobileHistoryEntry>> ReadCoreAsync()
    {
        if (File.Exists(_path))
            return await ReadEncryptedAsync();

        if (!File.Exists(_legacyPath))
            return [];

        // One-time migration from the old plaintext JSON file. Keep the legacy copy
        // until the encrypted replacement has been flushed successfully.
        var legacyJson = await File.ReadAllTextAsync(_legacyPath);
        var legacyEntries = JsonSerializer.Deserialize<List<MobileHistoryEntry>>(legacyJson, JsonOptions) ?? [];
        legacyEntries = legacyEntries
            .Where(entry => entry is not null && IsWebUrl(entry.Url))
            .OrderByDescending(entry => entry.VisitedAt)
            .Take(MaximumEntries)
            .ToList();

        await WriteEncryptedAsync(legacyEntries);
        File.Delete(_legacyPath);
        return legacyEntries;
    }

    private async Task<List<MobileHistoryEntry>> ReadEncryptedAsync()
    {
        var key = await GetKeyAsync(create: false);
        var envelope = await File.ReadAllBytesAsync(_path);
        var header = Magic.Length + NonceSize + TagSize;
        if (envelope.Length < header || !envelope.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(envelope);
            throw new InvalidDataException("Файл истории имеет неверный формат. Исходные данные сохранены.");
        }

        var offset = Magic.Length;
        var nonce = envelope.AsSpan(offset, NonceSize).ToArray(); offset += NonceSize;
        var tag = envelope.AsSpan(offset, TagSize).ToArray(); offset += TagSize;
        var ciphertext = envelope.AsSpan(offset).ToArray();
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, Magic);
            var entries = JsonSerializer.Deserialize<List<MobileHistoryEntry>>(plaintext, JsonOptions) ?? [];
            // A crash between writing the encrypted file and deleting the legacy copy must
            // not leave the old plaintext history behind indefinitely.
            if (File.Exists(_legacyPath))
                File.Delete(_legacyPath);
            return entries;
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException("Не удалось расшифровать историю. Файл не был перезаписан.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(envelope);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private async Task WriteCoreAsync(List<MobileHistoryEntry> entries)
    {
        await WriteEncryptedAsync(entries);
        if (File.Exists(_legacyPath))
            File.Delete(_legacyPath);
    }

    private async Task WriteEncryptedAsync(List<MobileHistoryEntry> entries)
    {
        Directory.CreateDirectory(FileSystem.AppDataDirectory);
        var key = await GetKeyAsync(create: true);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(entries, JsonOptions);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var ciphertext = new byte[plaintext.Length];
        byte[]? envelope = null;
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, Magic);
            envelope = new byte[Magic.Length + NonceSize + TagSize + ciphertext.Length];
            var offset = 0;
            Magic.CopyTo(envelope, offset); offset += Magic.Length;
            nonce.CopyTo(envelope, offset); offset += NonceSize;
            tag.CopyTo(envelope, offset); offset += TagSize;
            ciphertext.CopyTo(envelope, offset);

            var temp = _path + ".tmp";
            await File.WriteAllBytesAsync(temp, envelope);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(ciphertext);
            if (envelope is not null)
                CryptographicOperations.ZeroMemory(envelope);
        }
    }

    private static async Task<byte[]> GetKeyAsync(bool create)
    {
        var stored = await SecureStorage.Default.GetAsync(KeyName);
        if (!string.IsNullOrWhiteSpace(stored))
        {
            var existing = Convert.FromBase64String(stored);
            if (existing.Length == 32)
                return existing;
            CryptographicOperations.ZeroMemory(existing);
            throw new InvalidDataException("Ключ шифрования истории повреждён.");
        }

        if (!create)
            throw new InvalidDataException("Ключ истории отсутствует. Зашифрованный файл сохранён без изменений.");

        var key = RandomNumberGenerator.GetBytes(32);
        await SecureStorage.Default.SetAsync(KeyName, Convert.ToBase64String(key));
        return key;
    }

    private static bool IsWebUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        string.IsNullOrEmpty(uri.UserInfo);
}
