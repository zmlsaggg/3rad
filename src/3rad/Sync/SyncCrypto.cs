using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ThreeRad.Sync;

/// <summary>Portable password-derived AES-256-GCM envelope for cloud sync payloads.</summary>
internal static class SyncCrypto
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("3RDSYNC1");
    private static readonly byte[] AssociatedData = Encoding.UTF8.GetBytes("3rad-cloud-sync-v1");
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;
    private const int Iterations = 100_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static byte[] Encrypt(SyncPayload payload, string masterPassword)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ValidatePassword(masterPassword);

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var ciphertext = new byte[plaintext.Length];
        var key = Rfc2898DeriveBytes.Pbkdf2(
            masterPassword, salt, Iterations, HashAlgorithmName.SHA256, KeySize);

        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData);

            var result = new byte[Magic.Length + SaltSize + NonceSize + TagSize + ciphertext.Length];
            var offset = 0;
            Magic.CopyTo(result, offset); offset += Magic.Length;
            salt.CopyTo(result, offset); offset += SaltSize;
            nonce.CopyTo(result, offset); offset += NonceSize;
            tag.CopyTo(result, offset); offset += TagSize;
            ciphertext.CopyTo(result, offset);
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(ciphertext);
        }
    }

    public static SyncPayload Decrypt(byte[] envelope, string masterPassword)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ValidatePassword(masterPassword);
        var headerSize = Magic.Length + SaltSize + NonceSize + TagSize;
        if (envelope.Length < headerSize || !envelope.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("Неверный формат зашифрованной синхронизации.");

        var offset = Magic.Length;
        var salt = envelope.AsSpan(offset, SaltSize).ToArray(); offset += SaltSize;
        var nonce = envelope.AsSpan(offset, NonceSize).ToArray(); offset += NonceSize;
        var tag = envelope.AsSpan(offset, TagSize).ToArray(); offset += TagSize;
        var ciphertext = envelope.AsSpan(offset).ToArray();
        var plaintext = new byte[ciphertext.Length];
        var key = Rfc2898DeriveBytes.Pbkdf2(
            masterPassword, salt, Iterations, HashAlgorithmName.SHA256, KeySize);

        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, AssociatedData);
            var payload = JsonSerializer.Deserialize<SyncPayload>(plaintext, JsonOptions)
                          ?? throw new InvalidDataException("Пакет синхронизации пуст.");
            if (payload.SchemaVersion != 1)
                throw new InvalidDataException("Версия пакета синхронизации не поддерживается.");
            return payload;
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException("Не удалось расшифровать синхронизацию. Проверьте мастер-пароль.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(ciphertext);
        }
    }

    private static void ValidatePassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 10)
            throw new ArgumentException("Мастер-пароль синхронизации должен содержать не менее 10 символов.", nameof(password));
    }
}
