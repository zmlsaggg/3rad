using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Services;

namespace ThreeRad;

/// <summary>
/// The small window that shows an extension's popup under its toolbar button. It is a borderless
/// window with its own WebView2 in the browser's shared environment, so the extension keeps its
/// settings and storage. It closes as soon as the user clicks anywhere else, and it frees its
/// browser process when it closes.
/// </summary>
public partial class ExtensionPopupWindow : Window
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const double MinWidth = 200, MaxWidth = 800, MinHeight = 100, MaxHeight = 600;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr parent, IntPtr child);

    private bool _closing;
    // Automatic closing starts only after the window has been active once. A window that never got focus
    // (the system refused the activation) must not close the moment it appears.
    private bool _wasActivated;
    private double _anchorRight;

    /// <summary>Raised when the window has closed, for any reason.</summary>
    public event Action? Gone;

    public ExtensionPopupWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyRoundCorners();
        // Deactivation is checked a moment later: focus moving into the popup's own browser child window
        // must not count as leaving it. Only the foreground window decides.
        Activated += (_, _) => _wasActivated = true;
        Deactivated += (_, _) =>
        {
            if (_wasActivated)
                Dispatcher.BeginInvoke(new Action(CloseIfFocusLeft), System.Windows.Threading.DispatcherPriority.Background);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                CloseFor("Escape");
                e.Handled = true;
            }
        };
        Closed += (_, _) => ReleaseView();
    }

    /// <summary>
    /// Opens the popup under <paramref name="anchor"/>, right-aligned to it.
    /// <paramref name="activeUrl"/> and <paramref name="activeTitle"/> describe the page the user is on.
    /// </summary>
    public async Task OpenAsync(CoreWebView2Environment environment, string popupUrl, FrameworkElement anchor,
        string activeUrl, string activeTitle, Action<string> openTab)
    {
        Frame.Background = (Brush)(Owner ?? Application.Current.MainWindow).FindResource("PopupBackground");
        Frame.BorderBrush = (Brush)(Owner ?? Application.Current.MainWindow).FindResource("StrokeBrush");
        PlaceUnder(anchor);
        Show();
        Activate();

        try
        {
            // Let the window finish its first layout and render before WebView2 is created.
            // The popup failed to start (0x8007139F) right after it was shown.
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await PopupView.EnsureCoreWebView2Async(environment);
            if (_closing)
                return;
            var core = PopupView.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.UserAgent = MainWindow.BrandUserAgent(core.Settings.UserAgent);

            // The shim is registered before the first page loads, so the extension sees it from the start.
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildShimScript(activeUrl, activeTitle));

            core.WebMessageReceived += (_, args) =>
            {
                // Only the extension's own page may talk to the browser, never a web page inside the popup.
                if (!args.Source.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase))
                    return;
                HandleMessage(args.TryGetWebMessageAsString(), openTab);
            };
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (IsWebAddress(args.Uri))
                    openTab(args.Uri);
            };
            core.ProcessFailed += (_, _) => BeginInvokeClose();
            core.Navigate(popupUrl);
        }
        catch (Exception ex)
        {
            // Show the reason inside the window instead of closing it silently.
            CrashLog.Write("Extension popup failed to start", ex);
            PopupView.Visibility = Visibility.Collapsed;
            Frame.Child = new System.Windows.Controls.TextBlock
            {
                Text = "Не удалось открыть окно расширения. Подробности в crash.log.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(16),
                Foreground = (Brush)(Owner ?? Application.Current.MainWindow).FindResource("AppForeground")
            };
        }
    }

    private void PlaceUnder(FrameworkElement anchor)
    {
        // The anchor's corners in device pixels, converted to the window's device-independent units.
        var source = PresentationSource.FromVisual(anchor);
        if (source?.CompositionTarget is not { } target)
            return;
        var bottomRight = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
        var scaleX = target.TransformFromDevice.M11;
        var scaleY = target.TransformFromDevice.M22;
        _anchorRight = bottomRight.X * scaleX;
        Left = _anchorRight - Width;
        Top = bottomRight.Y * scaleY + 6;
        // Keep the window on the work area even when the button sits at the screen edge.
        var area = SystemParameters.WorkArea;
        if (Left < area.Left)
            Left = area.Left;
        if (Top + Height > area.Bottom)
            Top = Math.Max(area.Top, area.Bottom - Height);
    }

    private void HandleMessage(string? json, Action<string> openTab)
    {
        if (string.IsNullOrEmpty(json))
            return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
            switch (type)
            {
                case "resize":
                    if (root.TryGetProperty("width", out var w) && root.TryGetProperty("height", out var h) &&
                        w.ValueKind == JsonValueKind.Number && h.ValueKind == JsonValueKind.Number)
                        Resize(Math.Clamp(w.GetDouble(), MinWidth, MaxWidth), Math.Clamp(h.GetDouble(), MinHeight, MaxHeight));
                    break;
                case "createTab":
                    if (root.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String &&
                        IsWebAddress(u.GetString() ?? string.Empty))
                    {
                        var url = u.GetString()!;
                        // Opening the tab closes the popup, as Chrome does.
                        Dispatcher.BeginInvoke(() =>
                        {
                            openTab(url);
                            SafeClose();
                        });
                    }
                    break;
            }
        }
        catch (JsonException)
        {
            // A malformed message from an extension is ignored.
        }
    }

    private void Resize(double width, double height)
    {
        Width = width;
        Height = height;
        // The popup stays right-aligned to its button when it grows or shrinks.
        Left = _anchorRight - width;
    }

    private void ApplyRoundCorners()
    {
        // Windows 11 rounds the corners of a plain window; older systems ignore the attribute.
        var handle = new WindowInteropHelper(this).Handle;
        int preference = DwmwcpRound;
        _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref preference, sizeof(int));
    }

    private void CloseIfFocusLeft()
    {
        if (_closing || !IsVisible)
            return;
        var self = new WindowInteropHelper(this).Handle;
        var foreground = GetForegroundWindow();
        // Focus inside this window (including its browser child windows) is not a reason to close.
        if (foreground == self || (foreground != IntPtr.Zero && IsChild(self, foreground)))
            return;
        CloseFor("focus moved elsewhere");
    }

    private void CloseFor(string reason)
    {
        if (_closing)
            return;
        CrashLog.Info("Extension popup closed: " + reason);
        Close();
    }

    private void SafeClose()
    {
        if (!_closing)
            Close();
    }

    private void BeginInvokeClose() => Dispatcher.BeginInvoke(SafeClose);

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        base.OnClosed(e);
        Gone?.Invoke();
    }

    private void ReleaseView()
    {
        // The browser process of the popup ends with the window. Disposing here, not in the event
        // that closed the window, avoids disposing a control while its own event is still running.
        try
        {
            PopupView.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            CrashLog.Write("Extension popup dispose", ex);
        }
    }

    private static bool IsWebAddress(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// Gives the extension the page the user is on, as chrome.tabs.query would. Runs only on extension
    /// pages; a web page in the popup gets nothing. Values are JSON-encoded, so they cannot break the script.
    /// </summary>
    private static string BuildShimScript(string activeUrl, string activeTitle)
    {
        var url = JsonSerializer.Serialize(activeUrl);
        var title = JsonSerializer.Serialize(activeTitle);
        return $$"""
        (function () {
          if (window.top !== window || location.protocol !== 'chrome-extension:') return;
          const activeUrl = {{url}};
          const activeTitle = {{title}};
          const post = (message) => {
            try { window.chrome?.webview?.postMessage(JSON.stringify(message)); } catch (e) { /* host unavailable */ }
          };
          const installTabs = () => {
            const tabs = window.chrome && window.chrome.tabs;
            if (!tabs || tabs.__3radShim) return !!tabs;
            tabs.__3radShim = true;
            const original = typeof tabs.query === 'function' ? tabs.query.bind(tabs) : null;
            const activeTab = () => ({ id: 1, index: 0, windowId: 1, active: true, highlighted: true,
              pinned: false, incognito: false, url: activeUrl, title: activeTitle, status: 'complete' });
            tabs.query = function (info, callback) {
              const wantsActive = !!info && (info.active === true || info.currentWindow === true || info.lastFocusedWindow === true);
              if (!wantsActive && original) return original(info, callback);
              const result = [activeTab()];
              if (typeof callback === 'function') callback(result);
              return Promise.resolve(result);
            };
            tabs.create = function (props, callback) {
              const url = props && typeof props.url === 'string' ? props.url : '';
              if (/^https?:\/\//i.test(url)) post({ type: 'createTab', url });
              const tab = { id: 2, url };
              if (typeof callback === 'function') callback(tab);
              return Promise.resolve(tab);
            };
            return true;
          };
          // The extension APIs may appear after the first script runs, so the shim tries again as the page loads.
          installTabs();
          document.addEventListener('DOMContentLoaded', installTabs);
          window.addEventListener('load', installTabs);

          let lastW = 0, lastH = 0;
          const report = () => {
            const body = document.body;
            const html = document.documentElement;
            const w = Math.ceil(Math.max(body ? body.scrollWidth : 0, html.scrollWidth));
            const h = Math.ceil(Math.max(body ? body.scrollHeight : 0, html.scrollHeight));
            if (w === lastW && h === lastH) return;
            lastW = w; lastH = h;
            post({ type: 'resize', width: w, height: h });
          };
          document.addEventListener('DOMContentLoaded', () => {
            if (window.ResizeObserver) new ResizeObserver(report).observe(document.documentElement);
            report();
          });
        })();
        """;
    }
}
