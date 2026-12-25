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

        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            MainThread.BeginInvokeOnMainThread(() => request.Deny());
            return;
        }

        _ = ResolveMediaPermissionAsync(request);
    }

    public override void OnGeolocationPermissionsShowPrompt(
        string? origin, GeolocationPermissions.ICallback? callback)
    {
        if (callback is null)
            return;

        _ = ResolveLocationPermissionAsync(origin, callback);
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
}

internal sealed record MobileSitePermissionGrant(bool Allowed, bool Retain);

internal static class MobileSitePermissionPrompt
{
    public static Func<string, MobileSitePermissionType, Task<MobileSitePermissionGrant>>? RequestAsync { get; set; }
}
