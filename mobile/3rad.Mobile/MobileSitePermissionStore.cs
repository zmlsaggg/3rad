using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

internal enum MobilePermission
{
    Camera,
    Microphone,
    Geolocation,
    Notifications,
    Autoplay,
    Popups,
    MultipleDownloads
}

internal enum MobilePermissionDecision
{
    Ask,
    Allow,
    Block
}

/// <summary>
/// Centralised, per-site permission policy for the mobile browser. Stores both the global default
/// per permission and per-site overrides (camera, microphone, geolocation, notifications, autoplay,
/// popups, multiple downloads). Not secret, persisted as JSON in app preferences.
/// </summary>
internal sealed class MobileSitePermissionStore
{
    private const string StorageKey = "3rad.mobile.site-permissions.v1";

    private static readonly Dictionary<MobilePermission, MobilePermissionDecision> DefaultPolicy = new()
    {
        [MobilePermission.Camera] = MobilePermissionDecision.Ask,
        [MobilePermission.Microphone] = MobilePermissionDecision.Ask,
        [MobilePermission.Geolocation] = MobilePermissionDecision.Ask,
        [MobilePermission.Notifications] = MobilePermissionDecision.Ask,
        [MobilePermission.Autoplay] = MobilePermissionDecision.Block,
        [MobilePermission.Popups] = MobilePermissionDecision.Block,
        [MobilePermission.MultipleDownloads] = MobilePermissionDecision.Ask,
    };

    // host (lowercased idn) -> permission -> decision
    private readonly Dictionary<string, Dictionary<MobilePermission, MobilePermissionDecision>> _overrides = new(StringComparer.OrdinalIgnoreCase);

    private MobileSitePermissionStore()
    {
        foreach (var pair in DefaultPolicy)
            _global[pair.Key] = pair.Value;
    }

    private readonly Dictionary<MobilePermission, MobilePermissionDecision> _global = new();

    public static MobileSitePermissionStore Load()
    {
        try
        {
            var json = Preferences.Default.Get(StorageKey, string.Empty);
            if (string.IsNullOrWhiteSpace(json))
                return new MobileSitePermissionStore();

            var dto = JsonSerializer.Deserialize<MobileSitePermissionStoreDto>(json);
            var store = new MobileSitePermissionStore();
            if (dto?.Global is not null)
                foreach (var pair in dto.Global)
                    if (Enum.TryParse<MobilePermission>(pair.Key, out var perm) &&
                        Enum.TryParse<MobilePermissionDecision>(pair.Value, out var decision))
                        store._global[perm] = decision;
            if (dto?.Overrides is not null)
                foreach (var host in dto.Overrides.Keys)
                {
                    var hostKey = Normalize(host);
                    foreach (var pair in dto.Overrides[host])
                        if (Enum.TryParse<MobilePermission>(pair.Key, out var perm) &&
                            Enum.TryParse<MobilePermissionDecision>(pair.Value, out var decision))
                            store.SetDecision(hostKey, perm, decision, persist: false);
                }
            return store;
        }
        catch
        {
            return new MobileSitePermissionStore();
        }
    }

    public void Save()
    {
        try
        {
            var dto = new MobileSitePermissionStoreDto
            {
                Global = _global.ToDictionary(p => p.Key.ToString(), p => p.Value.ToString()),
                Overrides = _overrides.ToDictionary(
                    p => p.Key,
                    p => p.Value.ToDictionary(k => k.Key.ToString(), k => k.Value.ToString()))
            };
            Preferences.Default.Set(StorageKey, JsonSerializer.Serialize(dto));
        }
        catch { /* A permission change must never crash the browser. */ }
    }

    public MobilePermissionDecision GetGlobalDefault(MobilePermission permission) =>
        _global.TryGetValue(permission, out var decision) ? decision : MobilePermissionDecision.Ask;

    public void SetGlobalDefault(MobilePermission permission, MobilePermissionDecision decision)
    {
        _global[permission] = decision;
        Save();
    }

    public IReadOnlyDictionary<MobilePermission, MobilePermissionDecision> GlobalDefaults =>
        new Dictionary<MobilePermission, MobilePermissionDecision>(_global);

    public MobilePermissionDecision GetDecision(string host, MobilePermission permission)
    {
        host = Normalize(host);
        if (_overrides.TryGetValue(host, out var perms) && perms.TryGetValue(permission, out var decision))
            return decision;
        return GetGlobalDefault(permission);
    }

    public void SetDecision(string host, MobilePermission permission, MobilePermissionDecision decision, bool persist = true)
    {
        host = Normalize(host);
        if (!_overrides.TryGetValue(host, out var perms))
            _overrides[host] = perms = new Dictionary<MobilePermission, MobilePermissionDecision>();
        perms[permission] = decision;
        if (persist)
            Save();
    }

    public void ResetHost(string host)
    {
        host = Normalize(host);
        _overrides.Remove(host);
        Save();
    }

    /// <summary>Removes all per-site overrides. Global defaults are kept.</summary>
    public void ClearSiteOverrides()
    {
        _overrides.Clear();
        Save();
    }

    public IReadOnlyList<string> GetHosts() =>
        _overrides.Keys.OrderBy(host => host, StringComparer.OrdinalIgnoreCase).ToArray();

    public IReadOnlyDictionary<MobilePermission, MobilePermissionDecision> GetHostDecisions(string host)
    {
        host = Normalize(host);
        return _overrides.TryGetValue(host, out var perms)
            ? new Dictionary<MobilePermission, MobilePermissionDecision>(perms)
            : new Dictionary<MobilePermission, MobilePermissionDecision>();
    }

    private static string Normalize(string host)
    {
        host = host.Trim().ToLowerInvariant();
        if (Uri.TryCreate(host.Contains("://", StringComparison.Ordinal) ? host : "https://" + host,
                UriKind.Absolute, out var uri))
            return uri.IdnHost.ToLowerInvariant();
        return host;
    }

    private sealed class MobileSitePermissionStoreDto
    {
        public Dictionary<string, string>? Global { get; set; }
        public Dictionary<string, Dictionary<string, string>>? Overrides { get; set; }
    }
}
