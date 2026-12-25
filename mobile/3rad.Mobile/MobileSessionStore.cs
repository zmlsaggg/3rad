using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

/// <summary>Encrypted list of restorable mobile tab URLs. The AES-GCM key is protected by MAUI SecureStorage.</summary>
internal sealed class MobileSessionStore
{
    private const int MaximumTabs = 12;
    private const string KeyName = "3rad.mobile.session-key.v1";
    private const string LegacyPreferenceKey = "3rad.mobile.session.v1";
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("3RDSES01");
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly string _path = Path.Combine(FileSystem.AppDataDirectory, "session.bin");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IReadOnlyList<string>> LoadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (File.Exists(_path))
                return await ReadEncryptedAsync();

            var legacyJson = Preferences.Default.Get(LegacyPreferenceKey, string.Empty);
            if (string.IsNullOrWhiteSpace(legacyJson))
                return [];

            var legacy = JsonSerializer.Deserialize<List<string>>(legacyJson) ?? [];
            var urls = Normalize(legacy);
            await WriteEncryptedAsync(urls);
            Preferences.Default.Remove(LegacyPreferenceKey);
            return urls;
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(IEnumerable<string> urls)
    {
        ArgumentNullException.ThrowIfNull(urls);
        var normalized = Normalize(urls);
        await _gate.WaitAsync();
        try
        {
            await WriteEncryptedAsync(normalized);
            Preferences.Default.Remove(LegacyPreferenceKey);
        }
        finally { _gate.Release(); }
    }

    public async Task ClearAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (File.Exists(_path))
                File.Delete(_path);
            Preferences.Default.Remove(LegacyPreferenceKey);
        }
        finally { _gate.Release(); }
    }

    private async Task<IReadOnlyList<string>> ReadEncryptedAsync()
    {
        var key = await GetKeyAsync(create: false);
        var envelope = await File.ReadAllBytesAsync(_path);
        var header = Magic.Length + NonceSize + TagSize;
        if (envelope.Length < header || !envelope.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(envelope);
            throw new InvalidDataException("Файл сессии имеет неверный формат. Исходные данные сохранены.");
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
            var urls = JsonSerializer.Deserialize<List<string>>(plaintext) ?? [];
            Preferences.Default.Remove(LegacyPreferenceKey);
            return Normalize(urls);
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException("Не удалось расшифровать сессию вкладок. Файл не был перезаписан.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(envelope);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private async Task WriteEncryptedAsync(IReadOnlyList<string> urls)
    {
        Directory.CreateDirectory(FileSystem.AppDataDirectory);
        var key = await GetKeyAsync(create: true);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(urls);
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
            throw new InvalidDataException("Ключ шифрования сессии повреждён.");
        }

        if (!create)
            throw new InvalidDataException("Ключ сессии отсутствует. Зашифрованный файл сохранён без изменений.");

        var key = RandomNumberGenerator.GetBytes(32);
        await SecureStorage.Default.SetAsync(KeyName, Convert.ToBase64String(key));
        return key;
    }

    private static IReadOnlyList<string> Normalize(IEnumerable<string> urls) =>
        urls.Where(IsRestorableUrl)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaximumTabs)
            .ToArray();

    private static bool IsRestorableUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !uri.Host.EndsWith(".onion", StringComparison.OrdinalIgnoreCase) &&
        string.IsNullOrEmpty(uri.UserInfo);
}
