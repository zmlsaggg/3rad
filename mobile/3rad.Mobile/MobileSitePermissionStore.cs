using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

internal enum MobileSitePermissionType
{
    Camera,
    Microphone,
    Location
}

internal enum MobileSitePermissionDecision
{
    Ask,
    Allow,
    Block
}

internal sealed record MobileSitePermissionEntry(
    string Origin,
    MobileSitePermissionDecision Camera,
    MobileSitePermissionDecision Microphone,
    MobileSitePermissionDecision Location,
    DateTime UpdatedUtc);

/// <summary>Encrypted per-origin site permission decisions for Android WebView.</summary>
internal sealed class MobileSitePermissionStore
{
    private const int MaximumOrigins = 300;
    private const string KeyName = "3rad.mobile.site-permissions-key.v1";
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("3RDSPM01");
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _path = Path.Combine(FileSystem.AppDataDirectory, "site-permissions.bin");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<MobileSitePermissionDecision> GetDecisionAsync(
        string origin, MobileSitePermissionType type)
    {
        var normalized = NormalizeOrigin(origin);
        if (normalized is null)
            return MobileSitePermissionDecision.Block;

        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            var entry = entries.FirstOrDefault(item =>
                item.Origin.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            return entry is null ? MobileSitePermissionDecision.Ask : Get(entry, type);
        }
        finally { _gate.Release(); }
    }

    public async Task SetDecisionAsync(
        string origin, MobileSitePermissionType type, MobileSitePermissionDecision decision)
    {
        var normalized = NormalizeOrigin(origin)
            ?? throw new InvalidDataException("Разрешения можно сохранять только для корректного HTTPS-origin.");
        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            var index = entries.FindIndex(item =>
                item.Origin.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            var entry = index >= 0
                ? entries[index]
                : new MobileSitePermissionEntry(
                    normalized,
                    MobileSitePermissionDecision.Ask,
                    MobileSitePermissionDecision.Ask,
                    MobileSitePermissionDecision.Ask,
                    DateTime.UtcNow);
            entry = Set(entry, type, decision) with { UpdatedUtc = DateTime.UtcNow };
            if (index >= 0) entries[index] = entry;
            else entries.Add(entry);

            entries = entries
                .OrderByDescending(item => item.UpdatedUtc)
                .Take(MaximumOrigins)
                .ToList();
            await WriteCoreAsync(entries);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<MobileSitePermissionEntry>> GetAllAsync()
    {
        await _gate.WaitAsync();
        try
        {
            return (await ReadCoreAsync())
                .OrderBy(item => item.Origin, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        finally { _gate.Release(); }
    }

    public async Task RemoveOriginAsync(string origin)
    {
        var normalized = NormalizeOrigin(origin);
        if (normalized is null)
            return;
        await _gate.WaitAsync();
        try
        {
            var entries = await ReadCoreAsync();
            entries.RemoveAll(item =>
                item.Origin.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            await WriteCoreAsync(entries);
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
        }
        finally { _gate.Release(); }
    }

    private async Task<List<MobileSitePermissionEntry>> ReadCoreAsync()
    {
        if (!File.Exists(_path))
            return [];

        var key = await GetKeyAsync(create: false);
        var envelope = await File.ReadAllBytesAsync(_path);
        var header = Magic.Length + NonceSize + TagSize;
        if (envelope.Length < header || !envelope.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(envelope);
            throw new InvalidDataException("Файл разрешений сайтов имеет неверный формат. Исходные данные сохранены.");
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
            var entries = JsonSerializer.Deserialize<List<MobileSitePermissionEntry>>(plaintext, JsonOptions) ?? [];
            return entries
                .Where(item => NormalizeOrigin(item.Origin) is not null)
                .Select(item => item with { Origin = NormalizeOrigin(item.Origin)! })
                .GroupBy(item => item.Origin, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(item => item.UpdatedUtc).First())
                .OrderByDescending(item => item.UpdatedUtc)
                .Take(MaximumOrigins)
                .ToList();
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException("Не удалось расшифровать разрешения сайтов. Файл не был перезаписан.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(envelope);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private async Task WriteCoreAsync(List<MobileSitePermissionEntry> entries)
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
            throw new InvalidDataException("Ключ разрешений сайтов повреждён.");
        }

        if (!create)
            throw new InvalidDataException("Ключ разрешений сайтов отсутствует. Зашифрованный файл сохранён без изменений.");

        var key = RandomNumberGenerator.GetBytes(32);
        await SecureStorage.Default.SetAsync(KeyName, Convert.ToBase64String(key));
        return key;
    }

    private static MobileSitePermissionDecision Get(
        MobileSitePermissionEntry entry, MobileSitePermissionType type) => type switch
    {
        MobileSitePermissionType.Camera => entry.Camera,
        MobileSitePermissionType.Microphone => entry.Microphone,
        MobileSitePermissionType.Location => entry.Location,
        _ => MobileSitePermissionDecision.Block
    };

    private static MobileSitePermissionEntry Set(
        MobileSitePermissionEntry entry,
        MobileSitePermissionType type,
        MobileSitePermissionDecision decision) => type switch
    {
        MobileSitePermissionType.Camera => entry with { Camera = decision },
        MobileSitePermissionType.Microphone => entry with { Microphone = decision },
        MobileSitePermissionType.Location => entry with { Location = decision },
        _ => entry
    };

    internal static string? NormalizeOrigin(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            string.IsNullOrWhiteSpace(uri.Host))
            return null;

        return uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
    }
}
