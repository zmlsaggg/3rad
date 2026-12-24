using ThreeRad.Security;

namespace ThreeRad;

internal sealed class BrowserSettings
{
    public string SearchEngine { get; set; } = "duckduckgo";
    public string ThemeId { get; set; } = "chrome";
    public bool AnimationsEnabled { get; set; } = true;
    public bool TrackingProtectionEnabled { get; set; } = true;
    public bool HttpsOnlyEnabled { get; set; } = true;
    public bool MemorySaverEnabled { get; set; } = true;
    public int MemorySaverIdleSeconds { get; set; } = 120;
    public bool AiEnabled { get; set; }
    public List<string> HiddenAiServices { get; set; } = [];
    public string? LastAiService { get; set; }
    public double AiPanelWidth { get; set; } = 440;
    /// <summary>Installed extensions: store ID to the ID the browser profile uses.</summary>
    public Dictionary<string, string> Extensions { get; set; } = [];
    public DateTime LastExtensionCheckUtc { get; set; }
    public DateTime LastUpdateCheckUtc { get; set; }
    public string? AvailableUpdateVersion { get; set; }
    public string? AvailableUpdateSha256 { get; set; }

    public static BrowserSettings Load(string path) =>
        EncryptedJsonStore.LoadOrMigrate(path, static () => new BrowserSettings());

    public void Save(string path) => EncryptedJsonStore.Save(path, this);
}
