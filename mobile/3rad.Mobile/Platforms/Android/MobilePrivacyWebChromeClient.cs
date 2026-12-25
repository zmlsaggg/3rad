using Android.Webkit;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;

namespace ThreeRad.Mobile;

/// <summary>Applies explicit, per-origin decisions before granting device access to a website.</summary>
internal sealed class MobilePrivacyWebChromeClient(IWebViewHandler handler) : MauiWebChromeClient(handler)
{
    public override void OnPermissionRequest(PermissionRequest? request)
    {
        if (request is null)
            return;

        _ = ResolveMediaPermissionAsync(request);
    }

    public override void OnGeolocationPermissionsShowPrompt(
        string? origin, GeolocationPermissions.ICallback? callback)
    {
        if (callback is null)
            return;

        _ = ResolveLocationPermissionAsync(origin, callback);
    }

    /// <summary>
    /// window.open / target="_blank" from a real user gesture opens a new 3rad tab. Scripted pop-ups
    /// without a gesture are blocked.
    /// </summary>
    public override bool OnCreateWindow(
        Android.Webkit.WebView? view, bool isDialog, bool isUserGesture, Android.OS.Message? resultMsg)
    {
        if (view is null || resultMsg is null || !isUserGesture)
            return false;
        try
        {
            if (resultMsg.Obj is not Android.Webkit.WebView.WebViewTransport transport)
                return false;
            var capture = new Android.Webkit.WebView(view.Context!);
            capture.SetWebViewClient(new PopupCaptureClient(MobilePopupRouter.RequestNewTab));
            transport.WebView = capture;
            resultMsg.SendToTarget();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task ResolveMediaPermissionAsync(PermissionRequest request)
    {
        try
        {
            var origin = MobileSitePermissionStore.NormalizeOrigin(request.Origin?.ToString());
            var resources = request.GetResources() ?? [];
            if (origin is null || resources.Length == 0)
            {
                await MainThread.InvokeOnMainThreadAsync(() => request.Deny());
                return;
            }

            var types = new List<MobileSitePermissionType>();
            foreach (var resource in resources)
            {
                if (resource.Equals(PermissionRequest.ResourceVideoCapture, StringComparison.OrdinalIgnoreCase))
                    types.Add(MobileSitePermissionType.Camera);
                else if (resource.Equals(PermissionRequest.ResourceAudioCapture, StringComparison.OrdinalIgnoreCase))
                    types.Add(MobileSitePermissionType.Microphone);
                else
                {
                    // Unknown WebView capabilities are denied rather than implicitly approved.
                    await MainThread.InvokeOnMainThreadAsync(() => request.Deny());
                    return;
                }
            }

            foreach (var type in types.Distinct())
            {
                var grant = await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    var prompt = MobileSitePermissionPrompt.RequestAsync;
                    return prompt is null
                        ? new MobileSitePermissionGrant(false, false)
                        : await prompt(origin, type);
                });
                if (!grant.Allowed)
                {
                    await MainThread.InvokeOnMainThreadAsync(() => request.Deny());
                    return;
                }
            }

            await MainThread.InvokeOnMainThreadAsync(() => request.Grant(resources));
        }
        catch
        {
            try { await MainThread.InvokeOnMainThreadAsync(() => request.Deny()); }
            catch { }
        }
    }

    private static async Task ResolveLocationPermissionAsync(
        string? origin, GeolocationPermissions.ICallback callback)
    {
        var normalized = MobileSitePermissionStore.NormalizeOrigin(origin);
        if (normalized is null)
        {
            await MainThread.InvokeOnMainThreadAsync(() => callback.Invoke(origin, false, false));
            return;
        }

        try
        {
            var grant = await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var prompt = MobileSitePermissionPrompt.RequestAsync;
                return prompt is null
                    ? new MobileSitePermissionGrant(false, false)
                    : await prompt(normalized, MobileSitePermissionType.Location);
            });
            await MainThread.InvokeOnMainThreadAsync(
                () => callback.Invoke(normalized, grant.Allowed, grant.Allowed && grant.Retain));
        }
        catch
        {
            try { await MainThread.InvokeOnMainThreadAsync(() => callback.Invoke(normalized, false, false)); }
            catch { }
        }
    }

    /// <summary>Reads the target URL of a new window and closes the temporary WebView.</summary>
    private sealed class PopupCaptureClient(Action<string> onUrl) : Android.Webkit.WebViewClient
    {
        public override bool ShouldOverrideUrlLoading(Android.Webkit.WebView? view, IWebResourceRequest? request)
        {
            var url = request?.Url?.ToString();
            if (!string.IsNullOrWhiteSpace(url))
                onUrl(url);
            try { view?.Post(new Java.Lang.Runnable(() => view.Destroy())); }
            catch { }
            return true;
        }
    }

}

internal sealed record MobileSitePermissionGrant(bool Allowed, bool Retain);

internal static class MobileSitePermissionPrompt
{
    public static Func<string, MobileSitePermissionType, Task<MobileSitePermissionGrant>>? RequestAsync { get; set; }
}
