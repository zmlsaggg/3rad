using System.Runtime.CompilerServices;
using Android.Runtime;
using Android.Webkit;
using Java.Interop;
using Microsoft.Maui.ApplicationModel;
using MauiWebView = Microsoft.Maui.Controls.WebView;

namespace ThreeRad.Mobile;

internal static class MobilePasswordCapture
{
    private static readonly ConditionalWeakTable<Android.Webkit.WebView, MobilePasswordJsBridge> Bridges = new();

    private const string CaptureScript = """
        (() => {
          if (window.top !== window || window.__threeRadPasswordCapture) return;
          window.__threeRadPasswordCapture = true;
          document.addEventListener('submit', event => {
            const form = event.target;
            if (!(form instanceof HTMLFormElement)) return;
            const password = form.querySelector('input[type="password"]');
            if (!password || !password.value || !window.ThreeRad) return;
            const username = form.querySelector(
              'input[autocomplete="username"], input[type="email"], input[type="text"]'
            );
            try {
              window.ThreeRad.offerSaveCredential(
                location.hostname,
                username ? username.value : '',
                password.value
              );
            } catch (_) {}
          }, true);
        })();
        """;

    public static void Attach(MauiWebView webView, Func<string, string, string, Task> onCredential)
    {
        void AttachNative()
        {
            if (webView.Handler?.PlatformView is not Android.Webkit.WebView native)
                return;
            if (Bridges.TryGetValue(native, out _))
                return;
            try
            {
                var bridge = new MobilePasswordJsBridge(onCredential);
                Bridges.Add(native, bridge);
                native.AddJavascriptInterface(bridge, "ThreeRad");
            }
            catch
            {
                // Password capture is optional; a bridge failure must not stop page rendering.
            }
        }

        webView.HandlerChanged += (_, _) => AttachNative();
        AttachNative();
    }

    public static Task<string> InjectAsync(MauiWebView webView) =>
        webView.EvaluateJavaScriptAsync(CaptureScript);

}

public sealed class MobilePasswordJsBridge(Func<string, string, string, Task> onCredential) : Java.Lang.Object
{
    [JavascriptInterface]
    [Export("offerSaveCredential")]
    public void OfferSaveCredential(string? host, string? username, string? password)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrEmpty(password) || password.Length > 4096)
            return;
        var safeUser = username is { Length: <= 512 } ? username : string.Empty;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try { await onCredential(host, safeUser, password); }
            catch { /* A website must never be able to crash the browser UI through this bridge. */ }
        });
    }
}