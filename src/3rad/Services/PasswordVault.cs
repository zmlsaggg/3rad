using System.Security.Cryptography;
using ThreeRad.Security;

namespace ThreeRad.Services;

internal sealed record SavedCredential(string Host, string Username, string Password, string DisplayName, DateTime UpdatedUtc);

internal sealed class PasswordVaultData
{
    public List<SavedCredential> Credentials { get; set; } = [];
}

/// <summary>Encrypted local password vault. Secrets are protected with the same AES-GCM + DPAPI store as settings.</summary>
internal sealed class PasswordVault
{
    private readonly string _path;
    private readonly PasswordVaultData _data;

    public PasswordVault(string path)
    {
        _path = path;
        _data = EncryptedJsonStore.LoadOrMigrate(path, static () => new PasswordVaultData());
    }

    public int Count => _data.Credentials.Count;

    public void Import(IEnumerable<SavedCredential> imported)
    {
        var merged = _data.Credentials.ToDictionary(
            item => MakeKey(item.Host, item.Username),
            StringComparer.OrdinalIgnoreCase);

        foreach (var item in imported)
        {
            if (string.IsNullOrWhiteSpace(item.Host) || string.IsNullOrEmpty(item.Password))
                continue;

            merged[MakeKey(item.Host, item.Username)] = item;
        }

        _data.Credentials = merged.Values
            .OrderBy(item => item.Host, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Username, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Save();
    }

    public IReadOnlyList<SavedCredential> FindForHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return [];

        return _data.Credentials.Where(item =>
            host.Equals(item.Host, StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith("." + item.Host, StringComparison.OrdinalIgnoreCase))
            .Take(8)
            .ToArray();
    }

    public void Clear()
    {
        foreach (var item in _data.Credentials)
        {
            // The strings are immutable; dropping the references is the best available managed cleanup.
            _ = item.Password.Length;
        }
        _data.Credentials.Clear();
        Save();
    }

    private void Save() => EncryptedJsonStore.Save(_path, _data);

    private static string MakeKey(string host, string username) =>
        host.Trim().TrimStart('.').ToLowerInvariant() + "\n" + (username ?? string.Empty).Trim().ToLowerInvariant();
}
