#if ANDROID
using Android.Webkit;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Platform;

namespace ThreeRad.Mobile;

/// <summary>
/// Extends MAUI's WebChromeClient instead of replacing it, so file pickers and other built-in
/// behaviours keep working. Adds: (1) centralised site-permission handling for camera, microphone,
/// geolocation and notifications and (2) a real handler for window.open / target="_blank" that
/// opens the destination as a 3rad tab instead of dropping the navigation.
/// </summary>
internal sealed class MobilePrivacyWebChromeClient(WebViewHandler handler) : MauiWebChromeClient(handler)
{
    public override void OnPermissionRequest(PermissionRequest request)
    {
        try { _ = ResolvePermissionAsync(request); }
        catch { try { request.Deny(); } catch { } }
    }

    private async Task ResolvePermissionAsync(PermissionRequest request)
    {
        var host = HostFromUrl(request.Origin?.ToString());
        var store = MobileSitePermissionStore.Load();
        var grants = new List<string>();
        var denies = new List<string>();
        var asks = new List<(string Resource, MobilePermission Permission)>();

        foreach (var resource in request.GetResources())
        {
            var permission = MapResource(resource);
            if (permission is null) { grants.Add(resource); continue; }
            var decision = store.GetDecision(host, permission.Value);
            if (decision == MobilePermissionDecision.Allow) grants.Add(resource);
            else if (decision == MobilePermissionDecision.Block) denies.Add(resource);
            else asks.Add((resource, permission.Value));
        }

        foreach (var ask in asks)
            if (await ResolveAskAsync(host, ask.Permission))
                grants.Add(ask.Resource);
            else
                denies.Add(ask.Resource);

        if (denies.Count == 0 && grants.Count > 0)
            request.Grant(grants.ToArray());
        else
            request.Deny();
    }

    private async Task<bool> ResolveAskAsync(string host, MobilePermission permission)
    {
        if (permission == MobilePermission.Geolocation)
        {
            var status = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>().ConfigureAwait(false);
            if (status != PermissionStatus.Granted)
            {
                try { status = await Permissions.RequestAsync<Permissions.LocationWhenInUse>().ConfigureAwait(false); }
                catch { status = PermissionStatus.Denied; }
            }
            if (status != PermissionStatus.Granted)
                return false;
        }

        var label = permission switch
        {
            MobilePermission.Camera => "Камера",
            MobilePermission.Microphone => "Микрофон",
            MobilePermission.Geolocation => "Геолокация",
            MobilePermission.Notifications => "Уведомления",
            _ => permission.ToString()
        };
        return await PromptAsync(host, label).ConfigureAwait(false);
    }

    private static Task<bool> PromptAsync(string host, string label)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                var page = Application.Current?.Windows.FirstOrDefault()?.Page;
                if (page is null) { tcs.TrySetResult(false); return; }
                var result = await page.DisplayAlertAsync(
                    "Разрешение сайта", $"{label} · {host}", "Разрешить", "Запретить");
                tcs.TrySetResult(result);
            }
            catch { tcs.TrySetResult(false); }
        });
        return tcs.Task;
    }

    public override bool OnCreateWindow(Android.Webkit.WebView view, bool isDialog, bool isUserGesture, Android.OS.Message resultMsg)
    {
        try
        {
            var host = HostFromUrl(view.Url);
            var store = MobileSitePermissionStore.Load();
            var popups = store.GetDecision(host, MobilePermission.Popups);
            // Pop-ups are blocked by default. Only an explicit site "Allow" lets a script open a
            // window without a user gesture (click on a link, button, etc.).
            if (popups == MobilePermissionDecision.Block ||
                (popups != MobilePermissionDecision.Allow && !isUserGesture))
                return false;

            var transport = (Android.Webkit.WebView.WebViewTransport)resultMsg.Obj!;
            var temp = new Android.Webkit.WebView(view.Context!);
            temp.SetWebViewClient(new PopupCaptureClient(url => MobilePopupRouter.RequestNewTab(url)));
            transport.WebView = temp;
            resultMsg.SendToTarget();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static MobilePermission? MapResource(string resource) => resource switch
    {
        "android.webkit.resource.VIDEO_CAPTURE" => MobilePermission.Camera,
        "android.webkit.resource.AUDIO_CAPTURE" => MobilePermission.Microphone,
        "android.webkit.resource.GEOLOCATION" => MobilePermission.Geolocation,
        "android.webkit.resource.NOTIFICATIONS" => MobilePermission.Notifications,
        _ => null
    };

    private static string HostFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return string.Empty;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return uri.IdnHost;
        return url;
    }

    private sealed class PopupCaptureClient(Action<string> onUrl) : Android.Webkit.WebViewClient
    {
        public override bool ShouldOverrideUrlLoading(Android.Webkit.WebView view, IWebResourceRequest request)
        {
            var url = request?.Url?.ToString();
            if (!string.IsNullOrWhiteSpace(url))
                onUrl(url);
            try { view.Post(() => { try { view.Destroy(); } catch { } }); } catch { }
            return true;
        }
    }
}
#endif
