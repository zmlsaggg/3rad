using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

internal sealed record MobilePasswordEntry(
    string Host, string Username, string Password, string DisplayName, DateTime UpdatedUtc);

/// <summary>Local mobile password vault. The AES key is kept by Android Keystore/iOS Keychain through MAUI SecureStorage.</summary>
internal sealed class MobilePasswordVault
{
    private const string KeyName = "3rad.mobile.password-vault.key.v1";
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("3RDPW001");
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly string _path = Path.Combine(FileSystem.AppDataDirectory, "password-vault.bin");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<MobilePasswordEntry>> GetAllAsync()
    {
        await _gate.WaitAsync();
        try { return (await LoadCoreAsync()).OrderBy(item => item.Host).ThenBy(item => item.Username).ToArray(); }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(MobilePasswordEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Host) || string.IsNullOrEmpty(entry.Password))
            throw new InvalidDataException("Укажите сайт и пароль.");
        await _gate.WaitAsync();
        try
        {
            var entries = await LoadCoreAsync();
            var normalized = entry with { Host = NormalizeHost(entry.Host), UpdatedUtc = DateTime.UtcNow };
            var key = Key(normalized.Host, normalized.Username);
            var index = entries.FindIndex(item => Key(item.Host, item.Username) == key);
            if (index >= 0) entries[index] = normalized;
            else entries.Add(normalized);
            await SaveCoreAsync(entries);
        }
        finally { _gate.Release(); }
    }

    public async Task ImportAsync(IEnumerable<MobilePasswordEntry> imported)
    {
        await _gate.WaitAsync();
        try
        {
            var merged = (await LoadCoreAsync()).ToDictionary(
                item => Key(item.Host, item.Username), StringComparer.OrdinalIgnoreCase);
            foreach (var item in imported)
            {
                if (string.IsNullOrWhiteSpace(item.Host) || string.IsNullOrEmpty(item.Password))
                    continue;
                var normalized = item with { Host = NormalizeHost(item.Host) };
                var key = Key(normalized.Host, normalized.Username);
                if (!merged.TryGetValue(key, out var current) || normalized.UpdatedUtc > current.UpdatedUtc)
                    merged[key] = normalized;
            }
            await SaveCoreAsync(merged.Values.ToList());
        }
        finally { _gate.Release(); }
    }

    public async Task DeleteAsync(MobilePasswordEntry entry)
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await LoadCoreAsync();
            entries.RemoveAll(item => Key(item.Host, item.Username).Equals(
                Key(entry.Host, entry.Username), StringComparison.OrdinalIgnoreCase));
            await SaveCoreAsync(entries);
        }
        finally { _gate.Release(); }
    }

    public async Task ClearAllAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (File.Exists(_path))
                File.Delete(_path);
            SecureStorage.Default.Remove(KeyName);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<MobilePasswordEntry>> FindForHostAsync(string host)
    {
        var normalized = NormalizeHost(host);
        var all = await GetAllAsync();
        return all.Where(item =>
            normalized.Equals(item.Host, StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith("." + item.Host, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private async Task<List<MobilePasswordEntry>> LoadCoreAsync()
    {
        if (!File.Exists(_path))
            return [];
        var key = await GetKeyAsync(create: false);
        var envelope = await File.ReadAllBytesAsync(_path);
        var header = Magic.Length + NonceSize + TagSize;
        if (envelope.Length < header || !envelope.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("Файл мобильного хранилища паролей повреждён.");

        var offset = Magic.Length;
        var nonce = envelope.AsSpan(offset, NonceSize).ToArray(); offset += NonceSize;
        var tag = envelope.AsSpan(offset, TagSize).ToArray(); offset += TagSize;
        var ciphertext = envelope.AsSpan(offset).ToArray();
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, Magic);
            return JsonSerializer.Deserialize<List<MobilePasswordEntry>>(plaintext, JsonOptions) ?? [];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(envelope);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private async Task SaveCoreAsync(List<MobilePasswordEntry> entries)
    {
        Directory.CreateDirectory(FileSystem.AppDataDirectory);
        var key = await GetKeyAsync(create: true);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(entries, JsonOptions);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var ciphertext = new byte[plaintext.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, Magic);
            var envelope = new byte[Magic.Length + NonceSize + TagSize + ciphertext.Length];
            var offset = 0;
            Magic.CopyTo(envelope, offset); offset += Magic.Length;
            nonce.CopyTo(envelope, offset); offset += NonceSize;
            tag.CopyTo(envelope, offset); offset += TagSize;
            ciphertext.CopyTo(envelope, offset);
            var temp = _path + ".tmp";
            await File.WriteAllBytesAsync(temp, envelope);
            File.Move(temp, _path, overwrite: true);
            CryptographicOperations.ZeroMemory(envelope);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(ciphertext);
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
            throw new InvalidDataException("Ключ мобильного хранилища повреждён.");
        }

        if (!create)
            throw new InvalidDataException("Ключ мобильного хранилища отсутствует. Зашифрованные пароли сохранены, но не могут быть открыты.");

        var key = RandomNumberGenerator.GetBytes(32);
        await SecureStorage.Default.SetAsync(KeyName, Convert.ToBase64String(key));
        return key;
    }

    private static string NormalizeHost(string host)
    {
        host = host.Trim().TrimStart('.').ToLowerInvariant();
        if (Uri.TryCreate(host.Contains("://", StringComparison.Ordinal) ? host : "https://" + host,
                UriKind.Absolute, out var uri))
            return uri.IdnHost.ToLowerInvariant();
        return host;
    }

    private static string Key(string host, string username) =>
        NormalizeHost(host) + "\n" + (username ?? string.Empty).Trim().ToLowerInvariant();
}
