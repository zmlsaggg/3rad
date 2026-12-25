using System.Text.Json;
using Microsoft.Maui.Storage;

namespace ThreeRad.Mobile;

/// <summary>
/// Platform-neutral browser preferences. Secrets such as passwords or session tokens must not
/// be stored here; those belong in SecureStorage.
/// </summary>
internal sealed class MobileBrowserSettings
{
    private const string StorageKey = "3rad.mobile.browser-settings.v1";

    public string SearchEngine { get; set; } = "duckduckgo";
    public bool RemoteSearchSuggestionsEnabled { get; set; }
    public string DownloadsSubfolder { get; set; } = "3rad";
    public string TrackingProtectionLevel { get; set; } = "balanced";
    public bool NoScriptEnabled { get; set; }
    public string NoScriptMode { get; set; } = "strict";
    public List<string> TrustedScriptSites { get; set; } = [];
    public bool HttpsOnlyEnabled { get; set; } = true;
    public bool BlockThirdPartyCookies { get; set; } = true;
    public bool NotificationsEnabled { get; set; } = true;
    public bool RestoreTabsOnStartup { get; set; } = true;
    public bool MemorySaverEnabled { get; set; } = true;
    public bool AdBlockingEnabled { get; set; } = true;
    public bool EasyListEnabled { get; set; } = true;
    public bool EasyPrivacyEnabled { get; set; } = true;
    public bool MalwareProtectionEnabled { get; set; } = true;
    public List<string> AdBlockAllowedSites { get; set; } = [];
    public List<string> CustomBlockedDomains { get; set; } = [];
    public string DefaultCameraPermission { get; set; } = "ask";
    public string DefaultMicrophonePermission { get; set; } = "ask";
    public string DefaultLocationPermission { get; set; } = "ask";
    public double UiScale { get; set; } = 1.0;

    public static MobileBrowserSettings Load()
    {
        try
        {
            var json = Preferences.Default.Get(StorageKey, string.Empty);
            if (string.IsNullOrWhiteSpace(json))
                return new MobileBrowserSettings();

            var settings = JsonSerializer.Deserialize<MobileBrowserSettings>(json) ?? new MobileBrowserSettings();
            if (settings.TrackingProtectionLevel is not ("off" or "basic" or "balanced" or "strict"))
                settings.TrackingProtectionLevel = "balanced";
            if (settings.NoScriptMode is not ("balanced" or "strict"))
                settings.NoScriptMode = "strict";
            settings.TrustedScriptSites ??= [];
            settings.DownloadsSubfolder = NormalizeDownloadsSubfolder(settings.DownloadsSubfolder);
            settings.AdBlockAllowedSites = NormalizeDomainList(settings.AdBlockAllowedSites);
            settings.CustomBlockedDomains = NormalizeDomainList(settings.CustomBlockedDomains);
            if (settings.DefaultCameraPermission is not ("ask" or "allow" or "block"))
                settings.DefaultCameraPermission = "ask";
            if (settings.DefaultMicrophonePermission is not ("ask" or "allow" or "block"))
                settings.DefaultMicrophonePermission = "ask";
            if (settings.DefaultLocationPermission is not ("ask" or "allow" or "block"))
                settings.DefaultLocationPermission = "ask";
            settings.UiScale = double.IsFinite(settings.UiScale) ? Math.Clamp(settings.UiScale, 0.85, 1.25) : 1.0;
            return settings;
        }
        catch
        {
            return new MobileBrowserSettings();
        }
    }

    public void Save()
    {
        Preferences.Default.Set(StorageKey, JsonSerializer.Serialize(this));
    }

    private static List<string> NormalizeDomainList(IEnumerable<string>? values) =>
        (values ?? [])
            .Select(value => value.Trim().TrimStart('*', '.').TrimEnd('.').ToLowerInvariant())
            .Where(value => value.Length is > 2 and <= 253 &&
                            Uri.CheckHostName(value) == UriHostNameType.Dns &&
                            value.Contains('.'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(500)
            .ToList();

    internal static string NormalizeDownloadsSubfolder(string? value)
    {
        var safe = new string((value ?? string.Empty)
            .Where(character => char.IsLetterOrDigit(character) || character is '-' or '_')
            .Take(32)
            .ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "3rad" : safe;
    }

    public bool IsTrustedScriptSite(string host)
    {
        var normalized = host.TrimEnd('.').ToLowerInvariant();
        return TrustedScriptSites.Any(entry =>
        {
            var allowed = entry.Trim().ToLowerInvariant();
            if (allowed.StartsWith("*.", StringComparison.Ordinal))
                return normalized.EndsWith(allowed[1..], StringComparison.OrdinalIgnoreCase);
            return normalized.Equals(allowed, StringComparison.OrdinalIgnoreCase);
        });
    }

    public bool IsJavaScriptEnabledFor(string? address)
    {
        if (!NoScriptEnabled || !string.Equals(NoScriptMode, "strict", StringComparison.Ordinal))
            return true;

        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && IsTrustedScriptSite(uri.Host);
    }

    public void AddTrustedSite(string host)
    {
        if (Uri.CheckHostName(host) != UriHostNameType.Dns)
            return;

        if (!IsTrustedScriptSite(host))
            TrustedScriptSites.Add(host.ToLowerInvariant());

        TrustedScriptSites = TrustedScriptSites
            .Select(value => value.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(200)
            .ToList();
        Save();
    }
}
