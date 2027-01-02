using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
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
    private const double PopupMinWidth = 200, PopupMaxWidth = 800, PopupMinHeight = 100, PopupMaxHeight = 600;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr parent, IntPtr child);

    // Automatic closing starts only after the window has been active once. A window that never got focus
    // (the system refused the activation) must not close the moment it appears.
    private bool _wasActivated;
    private double _anchorRight;

    /// <summary>Raised when the popup is hidden, for any reason.</summary>
    public event Action? Gone;

    // One WebView2 serves every open of the popup. Creating a new controller for each click failed with
    // 0x8007139F, so the window and its view are kept and only shown and hidden.
    private static readonly SemaphoreSlim CreationGate = new(1, 1);
    private static DateTime _lastCreationUtc = DateTime.MinValue;
    private Task? _initialization;
    private string? _shimScriptId;
    private Action<string> _openTab = _ => { };
    private string _popupUrl = string.Empty;

    /// <summary>
    /// Where an extension's options page lives: its address, and whether the manifest asks for a tab
    /// (open_in_tab). Without that, the options page opens in this popup, as Chrome shows it in a small window.
    /// </summary>
    public Func<string, (string Url, bool InTab)?>? OptionsPageFor { get; set; }
    private bool _shutdown;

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
        // The owner's shutdown really closes the window; any other close only hides it.
        Closing += (_, e) =>
        {
            if (_shutdown)
                return;
            e.Cancel = true;
            CloseFor("close requested");
        };
    }

    /// <summary>Whether the popup is on screen.</summary>
    public bool IsOpen => IsVisible;

    /// <summary>Hides the popup as if the user had clicked elsewhere.</summary>
    public void Dismiss() => CloseFor("dismissed");

    /// <summary>
    /// Shows the popup under <paramref name="anchor"/>, right-aligned to it, and loads <paramref name="popupUrl"/>.
    /// Returns false when the view cannot be started; the caller then opens the page in a tab.
    /// <paramref name="activeUrl"/> and <paramref name="activeTitle"/> describe the page the user is on.
    /// </summary>
    public async Task<bool> OpenAsync(CoreWebView2Environment environment, string popupUrl, FrameworkElement anchor,
        string activeUrl, string activeTitle, Action<string> openTab)
    {
        _openTab = openTab;
        _popupUrl = popupUrl;
        _wasActivated = false;
        Frame.Background = (Brush)(Owner ?? Application.Current.MainWindow).FindResource("PopupBackground");
        Frame.BorderBrush = (Brush)(Owner ?? Application.Current.MainWindow).FindResource("StrokeBrush");
        PlaceUnder(anchor);
        Show();
        Activate();

        try
        {
            // Let the window finish its first layout and render before WebView2 is created.
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (!await EnsureViewAsync(environment))
                return false;

            var core = PopupView.CoreWebView2;
            // The shim describes the page the user is on now, so the script registered for the previous open goes away.
            if (_shimScriptId is not null)
                core.RemoveScriptToExecuteOnDocumentCreated(_shimScriptId);
            _shimScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildShimScript(activeUrl, activeTitle));
            // If the extension page itself cannot load, the popup gives way to a browser tab: the page still opens, with no error window.
            void OnFirstLoad(object? sender, CoreWebView2NavigationCompletedEventArgs args)
            {
                core.NavigationCompleted -= OnFirstLoad;
                if (args.IsSuccess)
                    return;
                // No error window: the extension page opens in a tab instead.
                CrashLog.Info("Extension popup page did not load; opened in a tab.");
                CloseFor("page did not load");
                _openTab(popupUrl);
            }
            core.NavigationCompleted += OnFirstLoad;
            core.Navigate(popupUrl);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException)
        {
            CrashLog.Write("Extension popup failed to start", ex);
            return false;
        }
    }

    private string? _failedUrl;

    /// <summary>Replaces the page with a message. The page opens in a tab only when the user asks for it.</summary>
    public void ShowError(string message, string url)
    {
        _failedUrl = url;
        ErrorText.Text = message;
        PopupView.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Visible;
        if (!IsVisible)
            Show();
    }

    private void OpenInTabButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_failedUrl is null)
            return;
        var url = _failedUrl;
        CloseFor("opened in tab");
        _openTab(url);
    }

    /// <summary>Creates the view once. Creations are spaced out and retried, since WebView2 rejects a creation made too soon after another.</summary>
    private async Task<bool> EnsureViewAsync(CoreWebView2Environment environment)
    {
        if (PopupView.CoreWebView2 is not null)
            return true;
        _initialization ??= InitializeViewAsync(environment);
        try
        {
            await _initialization;
            return PopupView.CoreWebView2 is not null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException or TimeoutException)
        {
            // The next open tries again.
            _initialization = null;
            CrashLog.Write("Extension popup view", ex);
            return false;
        }
    }

    private async Task InitializeViewAsync(CoreWebView2Environment environment)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await CreationGate.WaitAsync();
            try
            {
                var wait = _lastCreationUtc.AddMilliseconds(50) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait);
                _lastCreationUtc = DateTime.UtcNow;
                await PopupView.EnsureCoreWebView2Async(environment);
                ConfigureView(PopupView.CoreWebView2);
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException)
            {
                last = ex;
                CrashLog.Info($"Extension popup view: attempt {attempt} failed: {ex.Message}");
            }
            finally
            {
                CreationGate.Release();
            }
            await Task.Delay(300 * attempt);
        }
        throw last ?? new InvalidOperationException("The popup view could not be created.");
    }

    private void ConfigureView(CoreWebView2 core)
    {
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.UserAgent = MainWindow.BrandUserAgent(core.Settings.UserAgent);
        core.WebMessageReceived += (_, args) =>
        {
            // Only the extension's own page may talk to the browser, never a web page inside the popup.
            if (!args.Source.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase))
                return;
            HandleMessage(args.TryGetWebMessageAsString(), _openTab);
        };
        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (IsWebAddress(args.Uri))
                _openTab(args.Uri);
        };
        // A renderer that dies leaves the popup empty; it is hidden, and the next open loads it again.
        core.ProcessFailed += (_, args) =>
        {
            CrashLog.Write("Extension popup process failed: " + args.ProcessFailedKind, null);
            Dispatcher.BeginInvoke(() => CloseFor("process failed"));
        };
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
                        Resize(Math.Clamp(w.GetDouble(), PopupMinWidth, PopupMaxWidth), Math.Clamp(h.GetDouble(), PopupMinHeight, PopupMaxHeight));
                    break;
                case "openOptionsPage":
                    OpenOptionsPage(openTab);
                    break;
                case "openWindow":
                    if (root.TryGetProperty("url", out var wu) && wu.ValueKind == JsonValueKind.String)
                        OpenWindowRequest(wu.GetString() ?? string.Empty, openTab);
                    break;
                case "closeWindow":
                    Dispatcher.BeginInvoke(() => CloseFor("closed by its page"));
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
                            CloseFor("tab opened");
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

    /// <summary>chrome.runtime.openOptionsPage: the options page opens in this popup, or in a tab when the manifest asks for one.</summary>
    private void OpenOptionsPage(Action<string> openTab)
    {
        var id = ExtensionIdOfPopup();
        if (string.IsNullOrEmpty(id) || OptionsPageFor?.Invoke(id) is not { } options)
            return;
        OpenExtensionPage(id, options.Url, options.InTab, openTab, "options opened in tab");
    }

    private string ExtensionIdOfPopup() =>
        Uri.TryCreate(_popupUrl, UriKind.Absolute, out var popup) ? popup.Host : string.Empty;

    /// <summary>
    /// Shows another page of the same extension: in this popup, or in a tab when asked. Pages of other
    /// extensions and other schemes are refused here; web addresses open in a tab.
    /// </summary>
    private void OpenExtensionPage(string extensionId, string url, bool inTab, Action<string> openTab, string reason)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (url.StartsWith("chrome-extension://" + extensionId + "/", StringComparison.OrdinalIgnoreCase))
            {
                if (inTab)
                {
                    openTab(url);
                    CloseFor(reason);
                    return;
                }
                _popupUrl = url;
                _wasActivated = false;
                PopupView.CoreWebView2?.Navigate(url);
                return;
            }
            if (IsWebAddress(url))
            {
                openTab(url);
                CloseFor(reason);
            }
        });
    }

    /// <summary>chrome.windows.create from the popup page: the page opens in this popup (or a tab for web addresses).</summary>
    private void OpenWindowRequest(string url, Action<string> openTab)
    {
        var id = ExtensionIdOfPopup();
        if (string.IsNullOrEmpty(id) || string.IsNullOrWhiteSpace(url))
            return;
        OpenExtensionPage(id, url, inTab: false, openTab, "window opened in tab");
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
        if (!IsVisible)
            return;
        var self = new WindowInteropHelper(this).Handle;
        var foreground = GetForegroundWindow();
        // Focus inside this window (including its browser child windows) is not a reason to close.
        if (foreground == self || (foreground != IntPtr.Zero && IsChild(self, foreground)))
            return;
        CloseFor("focus moved elsewhere");
    }

    /// <summary>Hides the popup. The view stays alive for the next open.</summary>
    private void CloseFor(string reason)
    {
        if (!IsVisible)
            return;
        CrashLog.Info("Extension popup closed: " + reason);
        Hide();
        _wasActivated = false;
        Gone?.Invoke();
    }

    /// <summary>Called when the browser closes: the window and its view are released for good.</summary>
    public void Shutdown()
    {
        _shutdown = true;
        try
        {
            Close();
        }
        finally
        {
            ReleaseView();
        }
    }

    private void ReleaseView()
    {
        try
        {
            PopupView.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or COMException)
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
          // chrome.runtime.openOptionsPage asks the host, which knows the options page from the manifest.
          const installOptions = () => {
            const runtime = window.chrome && window.chrome.runtime;
            if (!runtime || runtime.__3radOptions) return !!runtime;
            runtime.__3radOptions = true;
            runtime.openOptionsPage = function (callback) {
              post({ type: 'openOptionsPage' });
              if (typeof callback === 'function') callback();
              return Promise.resolve();
            };
            return true;
          };
          installOptions();
          document.addEventListener('DOMContentLoaded', installOptions);

          // chrome.windows: the popup is the only window the page has, so new windows open in it, and closing one closes the popup.
          const installWindows = () => {
            const wins = window.chrome && window.chrome.windows;
            if (!wins || wins.__3radShim) return !!wins;
            wins.__3radShim = true;
            const stub = (url) => ({ id: 2, focused: true, type: 'popup', state: 'normal', incognito: false,
              top: 0, left: 0, tabs: url ? [{ id: 2, url: url, active: true }] : [] });
            const absolute = (value) => {
              try { return typeof value === 'string' && value ? new URL(value, location.href).href : ''; } catch (error) { return ''; }
            };
            const respond = (result, callback) => {
              if (typeof callback === 'function') callback(result);
              return Promise.resolve(result);
            };
            wins.create = function (props, callback) {
              const url = absolute(props && (Array.isArray(props.url) ? props.url[0] : props.url));
              if (url) post({ type: 'openWindow', url: url });
              return respond(stub(url), callback);
            };
            wins.getCurrent = function (info, callback) { return respond(stub(''), callback); };
            wins.getLastFocused = function (info, callback) { return respond(stub(''), callback); };
            wins.update = function (id, info, callback) { return respond(stub(''), callback); };
            wins.remove = function (id, callback) { post({ type: 'closeWindow' }); return respond(undefined, callback); };
            return true;
          };
          installWindows();
          document.addEventListener('DOMContentLoaded', installWindows);
          // A page that closes itself closes the popup, as a Chrome popup does.
          try { window.close = () => post({ type: 'closeWindow' }); } catch (error) { }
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
