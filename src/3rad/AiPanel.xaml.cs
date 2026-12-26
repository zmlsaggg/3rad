using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Windows;
using System.Windows.Controls;
using ThreeRad.Services;

namespace ThreeRad;

/// <summary>
/// Shows one AI website next to the page. The browser view exists only while the panel is open, and
/// switching services reuses it, so at most one service is in memory.
/// </summary>
public partial class AiPanel : UserControl
{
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
            }
            catch (Exception ex)
            {
                // Closing the panel while it starts can also end here.
                CrashLog.Write("AI panel", ex);
                if (_view == view)
                {
                    Unload();
                    ErrorText.Text = "Не удалось открыть панель (" + ex.GetType().Name + "): " + ex.Message +
                                     "\n\nНажмите кнопку ИИ ещё раз, чтобы повторить. Подробности записаны в crash.log.";
                }
                return;
            }
        }

        // Null while the view is still starting; the call that created it navigates then.
        if (Core is not { } core)
            return;

        core.Navigate(_lastUrls.GetValueOrDefault(_service.Id, _service.Url));
        _view.Focus();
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
        view.GotFocus += (_, _) => SoftMenu.CloseOpen();
        core.SourceChanged += (_, _) =>
        {
            // Sign-in pages of other sites are not a place to return to.
            if (_service is not null && new Uri(core.Source).Host == new Uri(_service.Url).Host)
                _lastUrls[_service.Id] = core.Source;
        };
        core.NavigationCompleted += (_, _) => Navigated?.Invoke(core);
        core.HistoryChanged += (_, _) => Navigated?.Invoke(core);
        CoreCreated?.Invoke(core);
    }
}
