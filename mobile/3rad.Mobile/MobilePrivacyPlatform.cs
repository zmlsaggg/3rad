using Microsoft.Maui.Controls;
using Microsoft.Maui.Handlers;

#if ANDROID
using Android.Webkit;
using Microsoft.Maui.Platform;
#elif IOS || MACCATALYST
using CoreGraphics;
using Microsoft.Maui.Platform;
using WebKit;
#endif

namespace ThreeRad.Mobile;

internal static class MobilePrivacyPlatform
{
    public static void Register()
    {
#if ANDROID
        WebViewHandler.Mapper.AppendToMapping("3radPrivacy", (handler, view) =>
        {
            var native = handler.PlatformView;
            native.Settings.MixedContentMode = MixedContentHandling.NeverAllow;
            native.Settings.AllowFileAccess = false;
            native.Settings.AllowContentAccess = false;
            native.Settings.AllowFileAccessFromFileURLs = false;
            native.Settings.AllowUniversalAccessFromFileURLs = false;
            native.Settings.JavaScriptCanOpenWindowsAutomatically = false;
            native.Settings.DomStorageEnabled = true;
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                native.Settings.SafeBrowsingEnabled = true;

            if (MobileBrowserSettings.Load().BlockThirdPartyCookies)
                CookieManager.Instance.SetAcceptThirdPartyCookies(native, false);

            native.SetWebViewClient(new MobilePrivacyWebViewClient(handler));
            Apply(view, view.Source is UrlWebViewSource urlSource ? urlSource.Url : null);
        });
#elif IOS || MACCATALYST
        WebViewHandler.PlatformViewFactory = handler =>
        {
            var configuration = MauiWKWebView.CreateConfiguration();
            configuration.Preferences.JavaScriptEnabled = !MobileBrowserSettings.Load().NoScriptEnabled;
            return new MauiWKWebView(CGRect.Empty, (WebViewHandler)handler, configuration);
        };

        WebViewHandler.Mapper.AppendToMapping("3radPrivacy", (handler, view) =>
        {
            handler.PlatformView.AllowsBackForwardNavigationGestures = true;
            Apply(view, view.Source is UrlWebViewSource urlSource ? urlSource.Url : null);
        });
#endif
    }

    public static void Apply(Microsoft.Maui.Controls.WebView view, string? address)
    {
        var settings = MobileBrowserSettings.Load();
        var javascriptEnabled = settings.IsJavaScriptEnabledFor(address);
#if ANDROID
        if (view.Handler?.PlatformView is Android.Webkit.WebView native)
            native.Settings.JavaScriptEnabled = javascriptEnabled;
#elif IOS || MACCATALYST
        if (view.Handler?.PlatformView is WKWebView native)
            native.Configuration.Preferences.JavaScriptEnabled = javascriptEnabled;
#endif
    }
}
