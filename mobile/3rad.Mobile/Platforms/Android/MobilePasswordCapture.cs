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
          let lastDetected = null;
          let scanQueued = false;
          const scan = () => {
            if (scanQueued) return;
            scanQueued = true;
            requestAnimationFrame(() => {
              scanQueued = false;
              const hasPassword = [...document.querySelectorAll('input[type="password"]:not([disabled])')]
                .some(field => field.getClientRects().length &&
                  getComputedStyle(field).visibility !== 'hidden');
              if (hasPassword === lastDetected) return;
              lastDetected = hasPassword;
              try { window.ThreeRad?.onPasswordFormDetected(Boolean(hasPassword)); } catch (_) {}
            });
          };
          const observe = () => {
            if (document.documentElement && !window.__threeRadPasswordObserver) {
              window.__threeRadPasswordObserver = new MutationObserver(scan);
              window.__threeRadPasswordObserver.observe(document.documentElement, {
                childList: true, subtree: true, attributes: true,
                attributeFilter: ['type', 'disabled', 'class', 'style']
              });
            }
            scan();
          };
          if (document.readyState === 'loading')
            document.addEventListener('DOMContentLoaded', observe, { once: true });
          else observe();
          document.addEventListener('focusin', scan, true);
          document.addEventListener('input', scan, true);
          document.addEventListener('submit', event => {
            const form = event.target;
            if (!(form instanceof HTMLFormElement) || !window.ThreeRad) return;
            const password = form.querySelector('input[type="password"]');
            if (!password || !password.value) return;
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

    public static void Attach(
        MauiWebView webView,
        Func<string, string, string, Task> onCredential,
        Action<bool> onPasswordFormDetected)
    {
        void AttachNative()
        {
            if (webView.Handler?.PlatformView is not Android.Webkit.WebView native)
                return;
            if (Bridges.TryGetValue(native, out _))
                return;
            try
            {
                var bridge = new MobilePasswordJsBridge(onCredential, onPasswordFormDetected);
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

public sealed class MobilePasswordJsBridge(
    Func<string, string, string, Task> onCredential,
    Action<bool> onPasswordFormDetected) : Java.Lang.Object
{
    [JavascriptInterface]
    [Export("onPasswordFormDetected")]
    public void OnPasswordFormDetected(bool hasPassword)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try { onPasswordFormDetected(hasPassword); }
            catch { }
        });
    }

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