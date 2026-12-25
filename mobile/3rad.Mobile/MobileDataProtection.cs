using System.Security.Cryptography;
using System.Text;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

/// <summary>
/// Envelope encryption for local browser data on mobile. The AES-256-GCM key is anchored to the
/// OS credential store (Android Keystore / iOS Keychain) through MAUI SecureStorage, so history,
/// session state and other sensitive files are never written to disk as plaintext.
/// </summary>
internal static class MobileDataProtection
{
    private const string KeyName = "3rad.mobile.data-protection.v1";
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("3RDDP001");
    private const int NonceSize = 12;
    private const int TagSize = 16;

    public static async Task<byte[]> ProtectAsync(byte[] plaintext)
    {
        var key = await GetKeyAsync(create: true);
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
            return envelope;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static async Task<byte[]> UnprotectAsync(byte[] envelope)
    {
        var key = await GetKeyAsync(create: false);
        var header = Magic.Length + NonceSize + TagSize;
        if (envelope.Length < header || !envelope.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("Зашифрованные данные повреждены.");

        var offset = Magic.Length;
        var nonce = envelope.AsSpan(offset, NonceSize).ToArray(); offset += NonceSize;
        var tag = envelope.AsSpan(offset, TagSize).ToArray(); offset += TagSize;
        var ciphertext = envelope.AsSpan(offset).ToArray();
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, Magic);
            return plaintext;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(envelope);
            CryptographicOperations.ZeroMemory(ciphertext);
            // The caller owns `plaintext`; the caller is responsible for zeroing it after use.
        }
    }

    public static async Task<string> ProtectToStringAsync(string value) =>
        Convert.ToBase64String(await ProtectAsync(Encoding.UTF8.GetBytes(value)));

    public static async Task<string> UnprotectToStringAsync(string value)
    {
        var bytes = Convert.FromBase64String(value);
        return Encoding.UTF8.GetString(await UnprotectAsync(bytes));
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
            throw new InvalidDataException("Ключ защиты данных повреждён.");
        }

        if (!create)
            throw new InvalidDataException("Ключ защиты данных отсутствует. Сохранённые данные недоступны.");

        var key = RandomNumberGenerator.GetBytes(32);
        await SecureStorage.Default.SetAsync(KeyName, Convert.ToBase64String(key));
        return key;
    }
}
