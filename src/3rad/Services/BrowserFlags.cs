namespace ThreeRad.Services;

/// <summary>Whether a flag controls 3rad's own code or a WebView2 browser switch.</summary>
internal enum FlagCategory { Own, WebView2 }

/// <summary>Live flags take effect at once; restart flags need a new WebView2 environment.</summary>
internal enum FlagKind { Live, Restart }

/// <param name="WebViewArgument">Browser switch name (without dashes) for WebView2 flags; null for own flags.</param>
internal sealed record FlagDefinition(
    string Id,
    FlagCategory Category,
    FlagKind Kind,
    bool DefaultOn,
    string? WebViewArgument = null);

/// <summary>
/// Registry of 3rad's experimental flags. Values are stored in <see cref="ThreeRad.BrowserSettings.FlagValues"/>,
/// the same file as every other setting, so there is one source of configuration.
/// Only flags listed here are accepted; an unknown ID or value is refused.
/// </summary>
internal static class BrowserFlags
{
    public const int CurrentVersion = 1;

    public const string OptionDefault = "default";
    public const string OptionEnabled = "enabled";
    public const string OptionDisabled = "disabled";

    // WebView2 switches are taken only from Microsoft's "WebView2 browser flags" list
    // (learn.microsoft.com/microsoft-edge/webview2/concepts/webview-features-flags). Each has a documented
    // effect, and all of them are off by default.
    public static readonly IReadOnlyList<FlagDefinition> All =
    [
        new("tab-accent-outline", FlagCategory.Own, FlagKind.Live, DefaultOn: true),
        new("tab-hover-preview", FlagCategory.Own, FlagKind.Live, DefaultOn: true),
        new("tab-auto-suspend", FlagCategory.Own, FlagKind.Live, DefaultOn: true),
        new("tab-memory-target-low", FlagCategory.Own, FlagKind.Live, DefaultOn: true),
        new("webview-disable-gpu", FlagCategory.WebView2, FlagKind.Restart, DefaultOn: false, WebViewArgument: "disable-gpu"),
        new("webview-enhanced-tracking", FlagCategory.WebView2, FlagKind.Restart, DefaultOn: false,
            WebViewArgument: "msEnhancedTrackingPreventionEnabled"),
        new("webview-smartscreen", FlagCategory.WebView2, FlagKind.Restart, DefaultOn: false,
            WebViewArgument: "msSmartScreenProtection"),
        new("webview-code-cache", FlagCategory.WebView2, FlagKind.Restart, DefaultOn: false,
            WebViewArgument: "msWebView2CodeCache"),
    ];

    public static FlagDefinition? Find(string? id) =>
        id is null ? null : All.FirstOrDefault(flag => flag.Id == id);

    public static bool IsValidOption(string? option) =>
        option is OptionDefault or OptionEnabled or OptionDisabled;

    /// <summary>The stored option, or "default" when the user has not chosen one.</summary>
    public static string GetOption(BrowserSettings settings, string id) =>
        settings.FlagValues.TryGetValue(id, out var option) && IsValidOption(option) ? option : OptionDefault;

    /// <summary>Whether the flag is switched on right now (its stored value, or its default).</summary>
    public static bool IsOn(BrowserSettings settings, string id)
    {
        var definition = Find(id);
        if (definition is null)
            return false;

        return GetOption(settings, id) switch
        {
            OptionEnabled => true,
            OptionDisabled => false,
            _ => definition.DefaultOn,
        };
    }

    /// <summary>Browser switches for the enabled WebView2 flags, with leading dashes.</summary>
    public static IEnumerable<string> WebViewSwitches(BrowserSettings settings) =>
        All.Where(flag => flag.WebViewArgument is not null && IsOn(settings, flag.Id))
            .Select(flag => "--" + flag.WebViewArgument);

    /// <summary>On/off state of every restart flag, recorded when the WebView2 environment is created.</summary>
    public static Dictionary<string, bool> SnapshotRestartFlags(BrowserSettings settings) =>
        All.Where(flag => flag.Kind == FlagKind.Restart)
            .ToDictionary(flag => flag.Id, flag => IsOn(settings, flag.Id));

    /// <summary>Sets one flag. Returns false with an error code when the ID or the option is not allowed.</summary>
    public static bool TrySet(BrowserSettings settings, string? id, string? option, out string error)
    {
        if (Find(id) is null)
        {
            error = "unknown-flag";
            return false;
        }

        if (!IsValidOption(option))
        {
            error = "invalid-option";
            return false;
        }

        if (option == OptionDefault)
            settings.FlagValues.Remove(id!);
        else
            settings.FlagValues[id!] = option!;

        error = string.Empty;
        return true;
    }

    public static void Reset(BrowserSettings settings, string id) => settings.FlagValues.Remove(id);

    public static void ResetAll(BrowserSettings settings) => settings.FlagValues.Clear();

    /// <summary>Brings a settings file from an older format to the current one and drops unknown entries.</summary>
    public static void Migrate(BrowserSettings settings)
    {
        foreach (var key in settings.FlagValues.Keys.ToArray())
        {
            if (Find(key) is null || !IsValidOption(settings.FlagValues[key]))
                settings.FlagValues.Remove(key);
        }

        settings.FlagsVersion = CurrentVersion;
    }
}
