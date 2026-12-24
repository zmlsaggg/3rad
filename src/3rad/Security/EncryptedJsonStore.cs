using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ThreeRad.Security;

/// <summary>
/// AES-256-GCM encrypted JSON storage. Its random AES key is protected with
/// Windows DPAPI for the current Windows user.
/// This protects app-owned files at rest, not the WebView2 browser profile.
/// </summary>
internal static class EncryptedJsonStore
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int FormatVersion = 1;

    private static readonly byte[] KeyEntropy = Encoding.UTF8.GetBytes("3rad.local-key.v1");
    private static readonly byte[] AssociatedData = Encoding.UTF8.GetBytes("3rad.encrypted-json.v1");
    private static readonly object KeyGate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed record Envelope(int Version, string Nonce, string Tag, string Ciphertext);

    public static T LoadOrMigrate<T>(string legacyPath, Func<T> createDefault)
    {
        ArgumentNullException.ThrowIfNull(createDefault);

        var encryptedPath = legacyPath + ".enc";
        if (File.Exists(encryptedPath))
        {
            try
            {
                var encryptedBytes = File.ReadAllBytes(encryptedPath);
                byte[] plaintext;
                try
                {
                    plaintext = Decrypt(encryptedBytes, Path.GetDirectoryName(legacyPath)!);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(encryptedBytes);
                }
                T value;
                try
                {
                    value = JsonSerializer.Deserialize<T>(plaintext, JsonOptions)
                            ?? throw new InvalidDataException("Encrypted settings contain an empty document.");
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                }

                // If a previous process stopped after writing the encrypted replacement,
                // remove any stale plaintext predecessor now that the encrypted copy is verified.
                if (File.Exists(legacyPath))
                    SecureDeletePlaintextFile(legacyPath);
                return value;
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or InvalidDataException)
            {
                throw new InvalidDataException(
                    "3rad не смог расшифровать локальные настройки. Исходный файл сохранён; данные не будут сброшены автоматически.",
                    ex);
            }
        }

        if (File.Exists(legacyPath))
        {
            var legacyJson = File.ReadAllBytes(legacyPath);
            try
            {
                var value = JsonSerializer.Deserialize<T>(legacyJson, JsonOptions) ?? createDefault();
                Save(legacyPath, value);
                return value;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(legacyJson);
            }
        }

        return createDefault();
    }

    public static void Save<T>(string legacyPath, T value)
    {
        var directory = Path.GetDirectoryName(legacyPath)
                        ?? throw new ArgumentException("A settings directory is required.", nameof(legacyPath));
        Directory.CreateDirectory(directory);

        var plaintext = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        try
        {
            var encrypted = Encrypt(plaintext, directory);
            try
            {
                WriteAtomically(legacyPath + ".enc", encrypted);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encrypted);
            }

            // Remove an earlier plaintext settings file only after the encrypted
            // replacement has been committed successfully.
            if (File.Exists(legacyPath))
                SecureDeletePlaintextFile(legacyPath);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static byte[] Encrypt(byte[] plaintext, string directory)
    {
        var key = LoadOrCreateAesKey(directory);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[TagSize];

            using (var aes = new AesGcm(key, TagSize))
                aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData);

            var envelope = new Envelope(
                FormatVersion,
                Convert.ToBase64String(nonce),
                Convert.ToBase64String(tag),
                Convert.ToBase64String(ciphertext));

            return JsonSerializer.SerializeToUtf8Bytes(envelope);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] Decrypt(byte[] encrypted, string directory)
    {
        var envelope = JsonSerializer.Deserialize<Envelope>(encrypted)
                       ?? throw new InvalidDataException("Encrypted settings envelope is empty.");

        if (envelope.Version != FormatVersion)
            throw new InvalidDataException("Unsupported encrypted settings version: " + envelope.Version + ".");

        var nonce = Convert.FromBase64String(envelope.Nonce);
        var tag = Convert.FromBase64String(envelope.Tag);
        var ciphertext = Convert.FromBase64String(envelope.Ciphertext);

        if (nonce.Length != NonceSize || tag.Length != TagSize)
            throw new InvalidDataException("Encrypted settings have an invalid nonce or authentication tag.");

        var plaintext = new byte[ciphertext.Length];
        var key = LoadExistingAesKey(directory);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, AssociatedData);
            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(ciphertext);
        }
    }

    private static byte[] LoadExistingAesKey(string directory)
    {
        var protectedKeyPath = Path.Combine(directory, "settings.key.dpapi");
        if (!File.Exists(protectedKeyPath))
            throw new CryptographicException("The DPAPI-protected 3rad settings key is missing.");

        var protectedKey = File.ReadAllBytes(protectedKeyPath);
        try
        {
            var key = ProtectedData.Unprotect(
                protectedKey, KeyEntropy, DataProtectionScope.CurrentUser);

            if (key.Length != KeySize)
            {
                CryptographicOperations.ZeroMemory(key);
                throw new CryptographicException("The protected 3rad key has an invalid length.");
            }

            return key;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedKey);
        }
    }

    private static byte[] LoadOrCreateAesKey(string directory)
    {
        // Several app stores can be saved for the first time at the same time (history,
        // session, downloads and settings). Serialize key creation so they can never
        // encrypt files with different freshly generated keys.
        lock (KeyGate)
        {
            var protectedKeyPath = Path.Combine(directory, "settings.key.dpapi");
            if (File.Exists(protectedKeyPath))
            {
                var protectedKey = File.ReadAllBytes(protectedKeyPath);
                try
                {
                    var key = ProtectedData.Unprotect(
                        protectedKey, KeyEntropy, DataProtectionScope.CurrentUser);

                    if (key.Length != KeySize)
                    {
                        CryptographicOperations.ZeroMemory(key);
                        throw new CryptographicException("The protected 3rad key has an invalid length.");
                    }

                    return key;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(protectedKey);
                }
            }

            var newKey = RandomNumberGenerator.GetBytes(KeySize);
            var protectedNewKey = ProtectedData.Protect(
                newKey, KeyEntropy, DataProtectionScope.CurrentUser);
            try
            {
                WriteAtomically(protectedKeyPath, protectedNewKey);
                return newKey;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(newKey);
                throw;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(protectedNewKey);
            }
        }
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(
                       temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
                File.Replace(temporaryPath, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
            else
                File.Move(temporaryPath, path);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static void SecureDeletePlaintextFile(string path)
    {
        // Best effort only: SSD wear leveling and snapshots prevent guaranteed forensic erasure.
        try
        {
            if (!File.Exists(path))
                return;
            try
            {
                var length = new FileInfo(path).Length;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
                var zeros = new byte[8192];
                while (length > 0)
                {
                    var count = (int)Math.Min(zeros.Length, length);
                    stream.Write(zeros, 0, count);
                    length -= count;
                }
                stream.Flush(flushToDisk: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
