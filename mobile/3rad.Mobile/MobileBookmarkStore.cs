using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

internal sealed record MobileBookmarkEntry(
    string Id,
    string Title,
    string Url,
    DateTime UpdatedUtc,
    bool IsDeleted = false);

/// <summary>Bookmark store encrypted with a per-install AES-GCM key held by Android Keystore/iOS Keychain.</summary>
internal sealed class MobileBookmarkStore
{
    private const string StorageKey = "3rad.mobile.bookmarks.v1";
    private const string KeyName = "3rad.mobile.bookmarks-key.v1";
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("3RDBMK01");
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;
    private readonly string _path = Path.Combine(FileSystem.AppDataDirectory, "bookmarks.bin");
    private readonly object _gate = new();
    private List<MobileBookmarkEntry> _items = [];
    private byte[]? _key;
    private bool _initialized;

    public async Task InitializeAsync()
    {
        if (_initialized)
            return;

        var storedKey = await SecureStorage.Default.GetAsync(KeyName);
        if (!string.IsNullOrWhiteSpace(storedKey))
        {
            _key = Convert.FromBase64String(storedKey);
            if (_key.Length != KeySize)
                throw new InvalidDataException("Ключ закладок повреждён.");
        }
        else
        {
            if (File.Exists(_path))
                throw new InvalidDataException("Ключ шифрования закладок отсутствует. Файл сохранён без изменений.");
            _key = RandomNumberGenerator.GetBytes(KeySize);
            await SecureStorage.Default.SetAsync(KeyName, Convert.ToBase64String(_key));
        }

        if (File.Exists(_path))
        {
            _items = Decrypt(File.ReadAllBytes(_path));
        }
        else
        {
            // Migrate bookmarks saved by earlier builds in MAUI Preferences into the encrypted file.
            var legacy = Preferences.Default.Get(StorageKey, string.Empty);
            if (!string.IsNullOrWhiteSpace(legacy))
            {
                try { _items = JsonSerializer.Deserialize<List<MobileBookmarkEntry>>(legacy) ?? []; }
                catch { _items = []; }
                _items = _items.Where(IsValid).ToList();
                Persist();
                Preferences.Default.Remove(StorageKey);
            }
        }

        _items = _items.Where(IsValid).ToList();
        _initialized = true;
    }

    public IReadOnlyList<MobileBookmarkEntry> GetAll()
    {
        EnsureInitialized();
        lock (_gate)
            return _items.Where(item => !item.IsDeleted)
                .OrderBy(item => item.Title, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public IReadOnlyList<MobileBookmarkEntry> ExportForSync()
    {
        EnsureInitialized();
        lock (_gate)
            return _items.ToArray();
    }

    public MobileBookmarkEntry? FindForUrl(string url)
    {
        EnsureInitialized();
        lock (_gate)
            return _items.FirstOrDefault(item => !item.IsDeleted &&
                item.Url.Equals(url, StringComparison.OrdinalIgnoreCase));
    }

    public bool Contains(string url)
    {
        EnsureInitialized();
        lock (_gate)
            return _items.Any(item => !item.IsDeleted &&
                item.Url.Equals(url, StringComparison.OrdinalIgnoreCase));
    }

    public void AddOrUpdate(string title, string url)
    {
        EnsureInitialized();
        if (!IsWebUrl(url))
            return;

        var normalizedTitle = NormalizeTitle(title, url);
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            var index = _items.FindIndex(item => item.Url.Equals(url, StringComparison.OrdinalIgnoreCase));
            var item = index >= 0
                ? _items[index] with { Title = normalizedTitle, UpdatedUtc = now, IsDeleted = false }
                : new MobileBookmarkEntry(Guid.NewGuid().ToString("N"), normalizedTitle, url, now);
            if (index >= 0)
                _items[index] = item;
            else
                _items.Add(item);
            Persist();
        }
    }

    public void Rename(string id, string title)
    {
        EnsureInitialized();
        if (string.IsNullOrWhiteSpace(title))
            return;
        lock (_gate)
        {
            var index = _items.FindIndex(item => item.Id == id && !item.IsDeleted);
            if (index < 0)
                return;
            _items[index] = _items[index] with
            {
                Title = title.Trim().Length > 512 ? title.Trim()[..512] : title.Trim(),
                UpdatedUtc = DateTime.UtcNow
            };
            Persist();
        }
    }

    public void Delete(string id)
    {
        EnsureInitialized();
        lock (_gate)
        {
            var index = _items.FindIndex(item => item.Id == id && !item.IsDeleted);
            if (index < 0)
                return;
            _items[index] = _items[index] with { IsDeleted = true, UpdatedUtc = DateTime.UtcNow };
            Persist();
        }
    }

    public void Import(IEnumerable<MobileBookmarkEntry> imported)
    {
        EnsureInitialized();
        ArgumentNullException.ThrowIfNull(imported);
        lock (_gate)
        {
            foreach (var item in imported.Where(IsValid))
            {
                var index = _items.FindIndex(existing =>
                    existing.Url.Equals(item.Url, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    _items.Add(item);
                else if (item.UpdatedUtc > _items[index].UpdatedUtc)
                    _items[index] = item;
            }
            Persist();
        }
    }

    private void EnsureInitialized()
    {
        if (!_initialized || _key is null)
            throw new InvalidOperationException("Хранилище закладок ещё не инициализировано.");
    }

    private void Persist()
    {
        if (_key is null)
            throw new InvalidOperationException("Ключ шифрования закладок отсутствует.");

        Directory.CreateDirectory(FileSystem.AppDataDirectory);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(_items);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var ciphertext = new byte[plaintext.Length];
        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, Magic);
            var envelope = new byte[Magic.Length + NonceSize + TagSize + ciphertext.Length];
            var offset = 0;
            Magic.CopyTo(envelope, offset); offset += Magic.Length;
            nonce.CopyTo(envelope, offset); offset += NonceSize;
            tag.CopyTo(envelope, offset); offset += TagSize;
            ciphertext.CopyTo(envelope, offset);
            var temp = _path + ".tmp";
            File.WriteAllBytes(temp, envelope);
            File.Move(temp, _path, overwrite: true);
            CryptographicOperations.ZeroMemory(envelope);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(ciphertext);
        }
    }

    private List<MobileBookmarkEntry> Decrypt(byte[] envelope)
    {
        if (_key is null)
            throw new InvalidOperationException("Ключ шифрования закладок отсутствует.");
        var header = Magic.Length + NonceSize + TagSize;
        if (envelope.Length < header || !envelope.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("Файл закладок имеет неверный формат.");

        var offset = Magic.Length;
        var nonce = envelope.AsSpan(offset, NonceSize).ToArray(); offset += NonceSize;
        var tag = envelope.AsSpan(offset, TagSize).ToArray(); offset += TagSize;
        var ciphertext = envelope.AsSpan(offset).ToArray();
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, Magic);
            return JsonSerializer.Deserialize<List<MobileBookmarkEntry>>(plaintext) ?? [];
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException("Не удалось расшифровать закладки. Данные не были перезаписаны.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(envelope);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static string NormalizeTitle(string title, string url)
    {
        var normalized = string.IsNullOrWhiteSpace(title) ? new Uri(url).Host : title.Trim();
        return normalized.Length > 512 ? normalized[..512] : normalized;
    }

    private static bool IsValid(MobileBookmarkEntry? item) =>
        item is not null && !string.IsNullOrWhiteSpace(item.Id) &&
        !string.IsNullOrWhiteSpace(item.Title) && IsWebUrl(item.Url);

    private static bool IsWebUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        string.IsNullOrEmpty(uri.UserInfo);
}
