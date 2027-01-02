using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using ThreeRad.Services;

namespace ThreeRad;

/// <summary>
/// Shows one AI website next to the page. The browser view exists only while the panel is open, and
/// switching services reuses it, so at most one service is in memory.
/// </summary>
public partial class AiPanel : UserControl
{
    // E_ILLEGAL_STATE_CHANGE: the environment or control is in a transitional state.
    private const int StateBusyHResult = unchecked((int)0x8007139F);

    // Lets a service return to the chat it was left in. Kept until the browser closes.
    private readonly Dictionary<string, string> _lastUrls = new();
    private WebView2? _view;
    private AiService? _service;

    public AiPanel()
    {
        InitializeComponent();
        ClosePanelButton.Click += (_, _) => CloseRequested?.Invoke();
        ServiceButton.Click += (_, _) => ServiceMenu.IsOpen = true;
        ManageButton.Click += (_, _) =>
        {
            ServiceMenu.IsOpen = false;
            ManageRequested?.Invoke();
        };
        OpenInTabButton.Click += (_, _) =>
        {
            if (Core is { } core)
                MoveToTabRequested?.Invoke(core.Source);
        };
    }

    internal event Action? CloseRequested;
    internal event Action? ManageRequested;
    internal event Action<string>? MoveToTabRequested;
    internal event Action<AiService>? ServiceRequested;
    internal event Action<CoreWebView2>? CoreCreated;
    internal event Action<CoreWebView2>? Navigated;

    internal CoreWebView2? Core => _view?.CoreWebView2;

    internal string? ServiceId => _service?.Id;

    internal void SetServices(IEnumerable<AiService> services)
    {
        ServiceItems.Children.Clear();
        foreach (var service in services)
        {
            var item = new Button
            {
                Style = (Style)FindResource("MenuItemButton"),
                Content = service.Name,
                Tag = service == _service ? "\uE73E" : null
            };
            item.Click += (_, _) =>
            {
                ServiceMenu.IsOpen = false;
                ServiceRequested?.Invoke(service);
            };
            ServiceItems.Children.Add(item);
        }
    }

    internal async Task ShowAsync(CoreWebView2Environment environment, AiService service)
    {
        if (_view is not null && _service == service)
            return;

        _service = service;
        ServiceName.Text = service.Name;

        if (_view is null)
        {
            // A WebView2 created before its column has been measured cannot start (0x8007139F), so the
            // panel waits for layout first. The column opens in the same turn, which is why this is needed.
            await WaitForSizeAsync();
            if (_service is null)
                return;

            // WebView2 can fail to start while the shared profile is busy (another control
            // initializing, or a browser process restarting). That state is temporary, so the
            // panel retries with a fresh control instead of showing an error.
            const int maxAttempts = 5;
            for (var attempt = 1; ; attempt++)
            {
                var view = new WebView2();
                _view = view;
                ErrorText.Text = string.Empty;
                Host.Children.Add(view);
                try
                {
                    await view.EnsureCoreWebView2Async(environment);
                    if (_view != view)
                        return;
                    Configure(view);
                    break;
                }
                catch (COMException ex) when (ex.HResult == StateBusyHResult && attempt < maxAttempts && _view == view)
                {
                    CrashLog.Write("AI panel: start attempt " + attempt + " busy, retrying", ex);
                    // A control that failed to start must leave the tree before it is disposed.
                    _view = null;
                    Host.Children.Remove(view);
                    view.Dispose();
                    await Task.Delay(400 * attempt);
                    // The panel was closed, or the service changed, while waiting.
                    if (_view is not null || _service is null)
                        return;
                }
                catch (Exception ex)
                {
                    // Closing the panel while it starts can also end here.
                    CrashLog.Write("AI panel", ex);
                    if (_view == view)
                    {
                        Unload();
                        ErrorText.Text = "Не удалось запустить панель ИИ: " + ex.Message + "\n" +
                                         "Код " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8") +
                                         ". Нажмите кнопку ИИ ещё раз. Подробности также в crash.log.";
                    }
                    return;
                }
            }
        }

        // Null while the view is still starting; the call that created it navigates then.
        if (Core is not { } core)
            return;

        core.Navigate(_lastUrls.GetValueOrDefault(_service.Id, _service.Url));
        _view.Focus();
    }

    /// <summary>Waits (at most about a second) until the panel has been laid out with a real size.</summary>
    private async Task WaitForSizeAsync()
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            await Dispatcher.InvokeAsync(UpdateLayout, System.Windows.Threading.DispatcherPriority.Loaded);
            if (Host.ActualWidth > 0 && Host.ActualHeight > 0)
                return;
            await Task.Delay(25);
        }
    }

    /// <summary>Ends the browser process of the panel. Sign-ins stay in the browser profile.</summary>
    internal void Unload()
    {
        if (_view is null)
            return;

        var view = _view;
        _view = null;
        _service = null;
        Host.Children.Remove(view);
        view.Dispose();
    }

    private void Configure(WebView2 view)
    {
        var core = view.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.UserAgent = MainWindow.BrandUserAgent(core.Settings.UserAgent);
        view.GotFocus += (_, _) => SoftMenu.CloseOpen();
        core.SourceChanged += (_, _) =>
        {
            // Sign-in pages of other sites are not a place to return to.
            if (_service is not null && new Uri(core.Source).Host == new Uri(_service.Url).Host)
                _lastUrls[_service.Id] = core.Source;
        };
        core.ProcessFailed += (_, args) =>
        {
            // A crashed browser process leaves the control unusable; the next click starts a new one.
            CrashLog.Write("AI panel process failed: " + args.ProcessFailedKind, null);
            Dispatcher.BeginInvoke(() =>
            {
                Unload();
                ErrorText.Text = "Панель ИИ неожиданно остановилась. Нажмите кнопку ИИ, чтобы открыть её снова.";
            });
        };
        core.NavigationCompleted += (_, _) => Navigated?.Invoke(core);
        core.HistoryChanged += (_, _) => Navigated?.Invoke(core);
        CoreCreated?.Invoke(core);
    }
}
