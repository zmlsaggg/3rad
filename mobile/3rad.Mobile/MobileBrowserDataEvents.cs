namespace ThreeRad.Mobile;

/// <summary>
/// Cross-thread coordination between browser subsystems. Android WebView cache clearing must run on
/// the live renderers owned by MainPage, so the Clear Browsing Data page raises an event that the
/// page handles locally.
/// </summary>
internal static class MobileBrowserDataEvents
{
    public static event Action? ClearWebViewCacheRequested;

    public static void RequestClearWebViewCache() => ClearWebViewCacheRequested?.Invoke();
}
