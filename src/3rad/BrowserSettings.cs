using ThreeRad.Security;
using ThreeRad.Services;
using ThreeRad.Themes;

namespace ThreeRad;

internal sealed class BrowserSettings
{
    public string SearchEngine { get; set; } = "duckduckgo";
    public string ThemeId { get; set; } = "chrome";
    public List<ImportedBrowserTheme> ImportedThemes { get; set; } = [];
    public bool AnimationsEnabled { get; set; } = true;
    /// <summary>Wallpaper animation. Null follows the theme (third-party themes may start animated).</summary>
    public bool? AnimateWallpaper { get; set; }
    /// <summary>Page zoom remembered per site (host to factor). Only changed zoom is stored.</summary>
    public Dictionary<string, double> SiteZoom { get; set; } = new();
    public double UiScale { get; set; } = 1.0;
    public bool ShowBookmarksBar { get; set; } = true;
    public List<string> TopSitesOrder { get; set; } = [];
    public List<string> HiddenTopSites { get; set; } = [];
    /// <summary>Start-page tiles the user added by hand (the "+" tile).</summary>
    public List<CustomTopSite> CustomTopSites { get; set; } = [];
    public bool TrackingProtectionEnabled { get; set; } = true;
    // Empty means follow the legacy boolean until the user chooses a new explicit level.
    public string TrackingProtectionLevel { get; set; } = "";
    public bool HttpsOnlyEnabled { get; set; } = true;
    public bool DoNotTrackEnabled { get; set; } = true;

    /// <summary>Routes .onion through the local Tor SOCKS proxy. Off by default: the PAC script it needs
    /// replaces the system proxy for every site, so VPN apps in system-proxy mode would be bypassed.</summary>
    public bool TorRoutingEnabled { get; set; } = false;
    public bool NoScriptEnabled { get; set; }
    public string NoScriptMode { get; set; } = "strict";
    public List<string> TrustedScriptSites { get; set; } = [];
    public bool RestoreTabsOnStartup { get; set; } = true;
    public bool TabsNextToCurrent { get; set; } = true;
    public bool ConfirmCloseMultipleTabs { get; set; } = true;
    public bool SiteNotificationsEnabled { get; set; } = true;
    /// <summary>Hide promotions of other browsers on the result pages of built-in search engines.</summary>
    public bool SearchPromoFilterEnabled { get; set; } = true;
    /// <summary>Remove click and campaign tracking parameters (utm_*, fbclid, …) from addresses before loading.</summary>
    public bool StripTrackingParameters { get; set; } = true;
    /// <summary>Show the AI button on the toolbar. Off by default; the AI panel stays available from the menu.</summary>
    public bool AiPinned { get; set; }
    /// <summary>The user closed the "make 3rad your default browser" offer.</summary>
    public bool DefaultBrowserPromptDismissed { get; set; }
    /// <summary>Version whose toolbar update notice the user closed.</summary>
    public string? DismissedUpdateVersion { get; set; }
    /// <summary>Addresses of the pinned tabs, restored at the start of the bar.</summary>
    public List<string> PinnedTabUrls { get; set; } = [];
    /// <summary>Search engines the user added by address.</summary>
    public List<CustomSearchEngine> CustomSearchEngines { get; set; } = [];
    /// <summary>Per-site overrides for start-page tiles, keyed by domain.</summary>
    public Dictionary<string, TopSiteOverride> TopSiteOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Open the Windows touch keyboard when the start-page search field gets focus.</summary>
    public bool OnScreenKeyboardForSearch { get; set; }
    /// <summary>Format version of <see cref="FlagValues"/>; see BrowserFlags.CurrentVersion.</summary>
    public int FlagsVersion { get; set; }
    /// <summary>Flag ID to "default", "enabled" or "disabled". Values equal to the default are not stored.</summary>
    public Dictionary<string, string> FlagValues { get; set; } = new(StringComparer.Ordinal);
    public bool AskWhereToSaveDownloads { get; set; }
    public bool UseWindowsHelloForPasswords { get; set; }
    public string TorBridges { get; set; } = "";
    public bool MemorySaverEnabled { get; set; } = true;
    public int MemorySaverIdleSeconds { get; set; } = 120;
    public List<string> MemorySaverExclusions { get; set; } = [];
    public bool AiEnabled { get; set; }
    public List<string> HiddenAiServices { get; set; } = [];
    public string? LastAiService { get; set; }
    public double AiPanelWidth { get; set; } = 440;
    /// <summary>Installed extensions: store ID to the ID the browser profile uses.</summary>
    public Dictionary<string, string> Extensions { get; set; } = [];
    public List<string> PinnedExtensions { get; set; } = [];
    public DateTime LastExtensionCheckUtc { get; set; }
    public DateTime LastUpdateCheckUtc { get; set; }
    public string? AvailableUpdateVersion { get; set; }
    public string? AvailableUpdateSha256 { get; set; }

    public static BrowserSettings Load(string path)
    {
        var settings = EncryptedJsonStore.LoadOrMigrate(path, static () => new BrowserSettings());
        settings.UiScale = double.IsFinite(settings.UiScale) ? Math.Clamp(settings.UiScale, 0.85, 1.25) : 1.0;
        settings.PinnedExtensions ??= [];
        settings.Extensions ??= [];
        settings.TopSitesOrder ??= [];
        settings.HiddenTopSites ??= [];
        settings.CustomTopSites ??= [];
        settings.TopSiteOverrides ??= new(StringComparer.OrdinalIgnoreCase);
        settings.FlagValues ??= new(StringComparer.Ordinal);
        if (settings.FlagsVersion < BrowserFlags.CurrentVersion)
            BrowserFlags.Migrate(settings);
        return settings;
    }

    public void Save(string path) => EncryptedJsonStore.Save(path, this);
}

/// <summary>A search engine added by the user. UrlTemplate contains %s where the query goes.</summary>
public sealed record CustomSearchEngine(string Id, string Name, string UrlTemplate);

/// <summary>User changes to one start-page tile. Null means "not changed".</summary>
public sealed record TopSiteOverride(string? Title, string? IconDataUrl);

/// <summary>A start-page tile added by the user: the address and an optional name.</summary>
public sealed record CustomTopSite(string Url, string Title);
