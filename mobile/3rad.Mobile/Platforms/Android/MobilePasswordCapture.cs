using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Android.Runtime;
using Android.Webkit;
using Java.Interop;
using Microsoft.Maui.ApplicationModel;
using MauiWebView = Microsoft.Maui.Controls.WebView;

namespace ThreeRad.Mobile;

internal static class MobilePasswordCapture
{
    private sealed record BridgeState(MobilePasswordJsBridge Bridge, string NewTabToken);
    private static readonly ConditionalWeakTable<Android.Webkit.WebView, BridgeState> Bridges = new();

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

          // WebView does not implement MAUI's target=_blank window creation. Route
          // trusted link clicks into a real 3rad tab through the native bridge.
          const safeWebUrl = raw => {
            try {
              const parsed = new URL(raw, location.href);
              return parsed.protocol === 'https:' || parsed.protocol === 'http:' ? parsed.href : null;
            } catch (_) { return null; }
          };
          let lastTrustedGesture = 0;
          const markGesture = event => {
            if (event.isTrusted) lastTrustedGesture = performance.now();
          };
          document.addEventListener('pointerdown', markGesture, true);
          document.addEventListener('keydown', markGesture, true);
          document.addEventListener('click', event => {
            if (!event.isTrusted) return;
            const anchor = event.target instanceof Element
              ? event.target.closest('a[target="_blank"], a[target="_external"]')
              : null;
            if (!anchor) return;
            const url = safeWebUrl(anchor.href);
            if (!url || !window.ThreeRad?.openNewTab) return;
            event.preventDefault();
            event.stopImmediatePropagation();
            try { window.ThreeRad.openNewTab(url, newTabToken); } catch (_) {}
          }, true);
          const newTabToken = __3RAD_NEW_TAB_TOKEN__;
          window.open = function(rawUrl, target, ...rest) {
            if (rawUrl && performance.now() - lastTrustedGesture < 2000) {
              const url = safeWebUrl(rawUrl);
              if (url && window.ThreeRad?.openNewTab) {
                try { window.ThreeRad.openNewTab(url, newTabToken); } catch (_) {}
                return null;
              }
            }
            // Untrusted and automatic popups remain blocked.
            return null;
          };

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
        Action<bool> onPasswordFormDetected,
        Func<string, Task>? onNewTab = null)
    {
        void AttachNative()
        {
            if (webView.Handler?.PlatformView is not Android.Webkit.WebView native)
                return;
            if (Bridges.TryGetValue(native, out _))
                return;
            try
            {
                var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                var bridge = new MobilePasswordJsBridge(onCredential, onPasswordFormDetected, onNewTab, token);
                Bridges.Add(native, new BridgeState(bridge, token));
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

    public static Task<string> InjectAsync(MauiWebView webView)
    {
        if (webView.Handler?.PlatformView is not Android.Webkit.WebView native ||
            !Bridges.TryGetValue(native, out var state))
            return Task.FromResult(string.Empty);

        var script = CaptureScript.Replace(
            "__3RAD_NEW_TAB_TOKEN__",
            JsonSerializer.Serialize(state.NewTabToken),
            StringComparison.Ordinal);
        return webView.EvaluateJavaScriptAsync(script);
    }

}

public sealed class MobilePasswordJsBridge(
    Func<string, string, string, Task> onCredential,
    Action<bool> onPasswordFormDetected,
    Func<string, Task>? onNewTab = null,
    string newTabToken = "") : Java.Lang.Object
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
    [Export("openNewTab")]
    public void OpenNewTab(string? url, string? token)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 8192 || onNewTab is null ||
            string.IsNullOrEmpty(token) ||
            !CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(newTabToken),
                System.Text.Encoding.UTF8.GetBytes(token)))
            return;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try { await onNewTab(url); }
            catch { /* A website must never be able to crash the browser UI through this bridge. */ }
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