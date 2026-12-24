using ThreeRad.Security;
using ThreeRad.Themes;

namespace ThreeRad;

internal sealed class BrowserSettings
{
    public string SearchEngine { get; set; } = "duckduckgo";
    public string ThemeId { get; set; } = "chrome";
    public List<ImportedBrowserTheme> ImportedThemes { get; set; } = [];
    public bool AnimationsEnabled { get; set; } = true;
    public bool TrackingProtectionEnabled { get; set; } = true;
    // Empty means follow the legacy boolean until the user chooses a new explicit level.
    public string TrackingProtectionLevel { get; set; } = "";
    public bool HttpsOnlyEnabled { get; set; } = true;
    public bool DoNotTrackEnabled { get; set; } = true;
    public bool NoScriptEnabled { get; set; }
    public string NoScriptMode { get; set; } = "strict";
    public List<string> TrustedScriptSites { get; set; } = [];
    public bool RestoreTabsOnStartup { get; set; } = true;
    public bool TabsNextToCurrent { get; set; } = true;
    public bool ConfirmCloseMultipleTabs { get; set; } = true;
    public bool SiteNotificationsEnabled { get; set; } = true;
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

    public static BrowserSettings Load(string path) =>
        EncryptedJsonStore.LoadOrMigrate(path, static () => new BrowserSettings());

    public void Save(string path) => EncryptedJsonStore.Save(path, this);
}
