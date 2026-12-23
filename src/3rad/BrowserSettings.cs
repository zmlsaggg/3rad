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
    public DateTime LastUpdateCheckUtc { get; set; }
    public string? AvailableUpdateVersion { get; set; }
    public string? AvailableUpdateSha256 { get; set; }

    public static BrowserSettings Load(string path) =>
        EncryptedJsonStore.LoadOrMigrate(path, static () => new BrowserSettings());

    public void Save(string path) => EncryptedJsonStore.Save(path, this);
}
