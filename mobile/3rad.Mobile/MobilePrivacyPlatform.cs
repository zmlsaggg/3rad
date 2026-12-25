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
    private static MobileBrowserSettings _currentSettings = MobileBrowserSettings.Load();
    public static MobileBrowserSettings CurrentSettings => Volatile.Read(ref _currentSettings);

#if IOS || MACCATALYST
    private const string AppleTrackerRuleIdentifier = "3rad-known-trackers-v1";
    private static readonly Lazy<Task<WKContentRuleList?>> AppleTrackerRules =
        new(CompileAppleTrackerRulesAsync);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WKWebView, AppleRuleState>
        AppleRuleStates = new();

    private sealed class AppleRuleState
    {
        public bool IsAttached { get; set; }
    }

    private static Task<WKContentRuleList?> CompileAppleTrackerRulesAsync()
    {
        var triggers = MobilePrivacyPolicy.KnownTrackerHosts
            .Select(host => new Dictionary<string, object>
            {
                ["trigger"] = new Dictionary<string, object>
                {
                    ["url-filter"] = ".*",
                    ["if-domain"] = new[] { host, "*." + host }
                },
                ["action"] = new Dictionary<string, string> { ["type"] = "block" }
            })
            .ToArray();

        var json = System.Text.Json.JsonSerializer.Serialize(triggers);
        var completion = new TaskCompletionSource<WKContentRuleList?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        WKContentRuleListStore.DefaultStore.CompileContentRuleList(
            AppleTrackerRuleIdentifier, json,
            (ruleList, error) => completion.TrySetResult(error is null ? ruleList : null));
        return completion.Task;
    }

    private static async Task ApplyAppleTrackerRulesAsync(WKWebView webView, bool enabled)
    {
        WKContentRuleList? rules;
        try { rules = await AppleTrackerRules.Value.ConfigureAwait(false); }
        catch { return; }
        if (rules is null)
            return;

        await Microsoft.Maui.ApplicationModel.MainThread.InvokeOnMainThreadAsync(() =>
        {
            var state = AppleRuleStates.GetValue(webView, _ => new AppleRuleState());
            var controller = webView.Configuration.UserContentController;
            if (enabled && !state.IsAttached)
            {
                controller.AddContentRuleList(rules);
                state.IsAttached = true;
            }
            else if (!enabled && state.IsAttached)
            {
                controller.RemoveContentRuleList(rules);
                state.IsAttached = false;
            }
        }).ConfigureAwait(false);
    }
#endif

    public static Task PrepareAsync()
    {
#if ANDROID
        return MobileFilterListService.PrepareAsync();
#elif IOS || MACCATALYST
        return AppleTrackerRules.Value;
#else
        return Task.CompletedTask;
#endif
    }

    public static void Register()
    {
#if ANDROID
        WebViewHandler.Mapper.AppendToMapping("3radPrivacy", (handler, view) =>
        {
            if (handler is not WebViewHandler nativeHandler ||
                view is not Microsoft.Maui.Controls.WebView mauiView)
                return;

            try
            {
                var native = nativeHandler.PlatformView;
                native.Settings.MixedContentMode = MixedContentHandling.NeverAllow;
                native.Settings.AllowFileAccess = false;
                native.Settings.AllowContentAccess = false;
                native.Settings.AllowFileAccessFromFileURLs = false;
                native.Settings.AllowUniversalAccessFromFileURLs = false;
                native.Settings.JavaScriptCanOpenWindowsAutomatically = false;
                native.Settings.SetSupportMultipleWindows(false);
                native.Settings.SetGeolocationEnabled(true);
                native.Settings.MediaPlaybackRequiresUserGesture = true;
                native.Settings.DomStorageEnabled = true;
                if (OperatingSystem.IsAndroidVersionAtLeast(26))
                    native.Settings.SafeBrowsingEnabled = true;

                var initialSettings = MobileBrowserSettings.Load();
                Volatile.Write(ref _currentSettings, initialSettings);
                CookieManager.Instance?.SetAcceptThirdPartyCookies(native, !initialSettings.BlockThirdPartyCookies);

                native.SetWebViewClient(new MobilePrivacyWebViewClient(nativeHandler));
                native.SetWebChromeClient(new MobilePrivacyWebChromeClient(nativeHandler));
                MobileDownloadService.Attach(native);
                Apply(mauiView, mauiView.Source is UrlWebViewSource urlSource ? urlSource.Url : null);
            }
            catch
            {
                // A device-specific WebView setting must not prevent the browser from starting.
            }
        });
#elif IOS || MACCATALYST
        WebViewHandler.PlatformViewFactory = handler =>
        {
            var configuration = MauiWKWebView.CreateConfiguration();
            var webpagePreferences = configuration.DefaultWebpagePreferences ?? new WKWebpagePreferences();
            webpagePreferences.AllowsContentJavaScript = !MobileBrowserSettings.Load().NoScriptEnabled;
            configuration.DefaultWebpagePreferences = webpagePreferences;
            return new MauiWKWebView(CGRect.Empty, (WebViewHandler)handler, configuration);
        };

        WebViewHandler.Mapper.AppendToMapping("3radPrivacy", (handler, view) =>
        {
            if (view is not Microsoft.Maui.Controls.WebView mauiView)
                return;

            handler.PlatformView.AllowsBackForwardNavigationGestures = true;
            Apply(mauiView, mauiView.Source is UrlWebViewSource urlSource ? urlSource.Url : null);
        });
#endif
    }

    public static void Apply(Microsoft.Maui.Controls.WebView view, string? address)
    {
        var settings = MobileBrowserSettings.Load();
        Volatile.Write(ref _currentSettings, settings);
        var javascriptEnabled = settings.IsJavaScriptEnabledFor(address);
#if ANDROID
        try
        {
            if (view.Handler?.PlatformView is Android.Webkit.WebView native)
            {
                native.Settings.JavaScriptEnabled = javascriptEnabled;
                CookieManager.Instance?.SetAcceptThirdPartyCookies(native, !settings.BlockThirdPartyCookies);
            }
        }
        catch { }
#elif IOS || MACCATALYST
        try
        {
            if (view.Handler?.PlatformView is WKWebView native)
            {
                var webpagePreferences = native.Configuration.DefaultWebpagePreferences ?? new WKWebpagePreferences();
                webpagePreferences.AllowsContentJavaScript = javascriptEnabled;
                native.Configuration.DefaultWebpagePreferences = webpagePreferences;
                _ = ApplyAppleTrackerRulesAsync(native, settings.TrackingProtectionLevel != "off");
            }
        }
        catch { }
#endif
    }
}
