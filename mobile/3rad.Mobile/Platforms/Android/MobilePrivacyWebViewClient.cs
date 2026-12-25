using System.IO;
using Android.Webkit;
using Microsoft.Maui.Platform;
using Microsoft.Maui.Handlers;

namespace ThreeRad.Mobile;

/// <summary>
/// Extends MAUI's WebView client instead of replacing its navigation callbacks.
/// That keeps MAUI's Navigating/Navigated events working while blocking known trackers.
/// </summary>
internal sealed class MobilePrivacyWebViewClient(WebViewHandler handler) : MauiWebViewClient(handler)
{
    public override WebResourceResponse? ShouldInterceptRequest(Android.Webkit.WebView? view, IWebResourceRequest? request)
    {
        try
        {
            var settings = MobileBrowserSettings.Load();
            var requestUrl = request?.Url?.ToString();
            if (MobilePrivacyPolicy.IsBlockedTracker(requestUrl, view?.Url, settings))
            {
                MobilePrivacyPolicy.RecordBlocked();
                return new WebResourceResponse("text/plain", "utf-8", new MemoryStream());
            }
        }
        catch
        {
            // Privacy filtering is best-effort; never let a tracker-rule exception crash Chromium.
        }

        return base.ShouldInterceptRequest(view, request);
    }
}
