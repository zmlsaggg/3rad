using System.IO;
using System.Security.Cryptography;
using ThreeRad.Security;

namespace ThreeRad.Services;

internal sealed record SavedCredential(
    string Host, string Username, string Password, string DisplayName, DateTime UpdatedUtc)
{
    /// <summary>First letter for the list avatar. Not stored.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Initial
    {
        get
        {
            var text = (string.IsNullOrWhiteSpace(DisplayName) ? Host : DisplayName).Trim();
            return text.Length == 0 ? "?" : char.ToUpperInvariant(text[0]).ToString();
        }
    }
}

internal sealed class PasswordVaultData
{
    public List<SavedCredential> Credentials { get; set; } = [];
}

/// <summary>
/// A lazy, DPAPI-bound encrypted vault. The content is decrypted only after an explicit unlock
/// and its in-memory copy can be discarded when the manager closes.
/// </summary>
internal sealed class PasswordVault
{
    private readonly string _path;
    private PasswordVaultData? _data;

    public PasswordVault(string path) => _path = path;

    public bool IsUnlocked => _data is not null;
    public bool HasStoredData => File.Exists(_path + ".enc") || File.Exists(_path);
    public int Count => Data.Credentials.Count;

    public void Unlock() =>
        _data ??= EncryptedJsonStore.LoadOrMigrate(_path, static () => new PasswordVaultData());

    public void Lock() => _data = null;

    public IReadOnlyList<SavedCredential> GetAll() =>
        Data.Credentials
            .OrderBy(item => item.Host, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Username, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public void Save(SavedCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        var host = NormalizeHost(credential.Host);
        if (host.Length == 0 || credential.Password.Length == 0)
            throw new InvalidDataException("Укажите сайт и пароль.");

        var saved = credential with { Host = host, UpdatedUtc = DateTime.UtcNow };
        var key = MakeKey(host, saved.Username);
        var data = Data;
        var index = data.Credentials.FindIndex(item =>
            MakeKey(item.Host, item.Username).Equals(key, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
            data.Credentials[index] = saved;
        else
            data.Credentials.Add(saved);
        Persist();
    }

    public void Import(IEnumerable<SavedCredential> imported)
    {
        var data = Data;
        var merged = data.Credentials.ToDictionary(
            item => MakeKey(item.Host, item.Username),
            StringComparer.OrdinalIgnoreCase);

        foreach (var item in imported)
        {
            if (string.IsNullOrWhiteSpace(item.Host) || string.IsNullOrEmpty(item.Password))
                continue;
            var host = NormalizeHost(item.Host);
            if (host.Length == 0)
                continue;
            var key = MakeKey(host, item.Username);
            var normalized = item with { Host = host };
            if (!merged.TryGetValue(key, out var current) || normalized.UpdatedUtc > current.UpdatedUtc)
                merged[key] = normalized;
        }

        data.Credentials = merged.Values
            .OrderBy(item => item.Host, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Username, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Persist();
    }

    public IReadOnlyList<SavedCredential> FindForHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return [];

        var normalized = NormalizeHost(host);
        return Data.Credentials.Where(item =>
                normalized.Equals(item.Host, StringComparison.OrdinalIgnoreCase) ||
                normalized.EndsWith("." + item.Host, StringComparison.OrdinalIgnoreCase))
            .Take(8)
            .ToArray();
    }

    public void Delete(string host, string username)
    {
        var key = MakeKey(NormalizeHost(host), username);
        Data.Credentials.RemoveAll(item =>
            MakeKey(item.Host, item.Username).Equals(key, StringComparison.OrdinalIgnoreCase));
        Persist();
    }

    public void Clear()
    {
        Data.Credentials.Clear();
        Persist();
    }

    private PasswordVaultData Data =>
        _data ?? throw new InvalidOperationException("Хранилище паролей заблокировано.");

    private void Persist() => EncryptedJsonStore.Save(_path, Data);

    private static string NormalizeHost(string value)
    {
        var input = (value ?? string.Empty).Trim();
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            return uri.IdnHost.TrimEnd('.').ToLowerInvariant();

        input = input.TrimStart('.').TrimEnd('.').ToLowerInvariant();
        return Uri.CheckHostName(input) == UriHostNameType.Dns ? input : string.Empty;
    }

    private static string MakeKey(string host, string username) =>
        host.Trim().TrimStart('.').ToLowerInvariant() + "\n" +
        (username ?? string.Empty).Trim().ToLowerInvariant();
}
