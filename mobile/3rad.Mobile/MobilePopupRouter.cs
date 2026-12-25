namespace ThreeRad.Mobile;

/// <summary>
/// Routes a WebView "new window" request (target="_blank" / window.open) to the tab manager so the
/// destination opens in a real 3rad tab instead of being silently dropped.
/// </summary>
internal static class MobilePopupRouter
{
    public static event Action<string>? NewTabRequested;

    public static void RequestNewTab(string url) => NewTabRequested?.Invoke(url);
}
