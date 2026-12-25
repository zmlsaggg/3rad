#if ANDROID
using Android.Webkit;
using Java.Interop;
using Microsoft.Maui.ApplicationModel;

namespace ThreeRad.Mobile;

/// <summary>
/// JS bridge that reports whether a tab currently has audio/video actively playing. Allows the tab
/// lifecycle manager to avoid suspending a tab that is, for example, playing music in the background.
/// </summary>
public sealed class MobileTabMediaBridge(Action<bool> onPlayingChanged) : Java.Lang.Object
{
    [JavascriptInterface]
    [Export("setPlaying")]
    public void SetPlaying(bool playing)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try { onPlayingChanged(playing); }
            catch { /* A misbehaving page must never crash the browser through this bridge. */ }
        });
    }
}

internal static class MobileTabMediaScript
{
    public const string Inject = """
        (() => {
          if (window.__threeRadMediaHooked) return;
          window.__threeRadMediaHooked = true;
          const report = () => {
            let playing = false;
            document.querySelectorAll('audio, video').forEach(m => {
              if (!m.paused && !m.muted && !m.ended && m.readyState > 1) playing = true;
            });
            try { window.threeRadMedia.setPlaying(playing); } catch (e) {}
          };
          document.addEventListener('play', report, true);
          document.addEventListener('pause', report, true);
          document.addEventListener('volumechange', report, true);
          report();
        })();
        """;

    public static void Attach(Microsoft.Maui.Controls.WebView webView, Action<bool> onPlayingChanged)
    {
        if (webView.Handler?.PlatformView is not Android.Webkit.WebView native)
            return;
        try
        {
            var bridge = new MobileTabMediaBridge(onPlayingChanged);
            native.AddJavascriptInterface(bridge, "threeRadMedia");
        }
        catch
        {
            // Media detection is best-effort; a bridge failure must not stop page rendering.
        }
    }
}
#endif
