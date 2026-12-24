using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using ThreeRad.Security;
using ThreeRad.Services;
using ThreeRad.Themes;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Velopack;

namespace ThreeRad;

public partial class MainWindow : Window
{
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);
    private const double MinAiPanelWidth = 340;

    private readonly UpdateService _updateService = new();
    private readonly ImageGenerationService _imageGeneration = new();
    private readonly Dictionary<string, (CoreWebView2 Core, CancellationTokenSource Source)> _imageRequests = new();
    private UpdateInfo? _availableUpdate;
    private UpdateManifest? _legacyUpdate;
    private string _updateStatus = "Обновления проверяются автоматически";
    private bool _updateBusy;
    private DateTime _lastUpdateCheckUtc;

    private readonly string _dataRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "3rad");
    private readonly BrowserSettings _settings;
    private readonly List<BrowserTab> _tabs = new();
    private readonly ObservableCollection<BrowserDownloadItem> _downloadItems = new();
    private readonly BrowserHistoryStore _historyStore;
    private readonly PasswordVault _passwordVault;
    private readonly DispatcherTimer _memoryTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _updateCheckTimer = new() { Interval = UpdateCheckInterval };
    private CoreWebView2Environment? _environment;
    private BrowserTab? _activeTab;
    private readonly HashSet<string> _signedInAiServices = new();
    private bool _pageAskedToClose;
    private bool _closeConfirmed;
    private bool _extensionsStarted;
    private string? _pendingStartupNavigation;

    private string SettingsPath => Path.Combine(_dataRoot, "settings.json");
    private string ProfilePath => Path.Combine(_dataRoot, "Profile");
    private string DownloadsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    private string DownloadsHistoryPath => Path.Combine(_dataRoot, "downloads.json");

    private BrowserTheme Theme => ThemeCatalog.Get(_settings.ThemeId);

    public MainWindow()
    {
        InitializeComponent();
        // On small or strongly scaled screens the default size would push the toolbar off screen.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        _settings = BrowserSettings.Load(SettingsPath);
        _historyStore = new BrowserHistoryStore(Path.Combine(_dataRoot, "history.db"));
        _passwordVault = new PasswordVault(Path.Combine(_dataRoot, "passwords.json"));
        _extensions = new ExtensionManager(
            Path.Combine(AppContext.BaseDirectory, "extensions"), Path.Combine(_dataRoot, "Extensions"),
            _settings.Extensions, () => _settings.Save(SettingsPath));
        ThemeService.Apply(Theme);
        Motion.Enabled = _settings.AnimationsEnabled;

        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _memoryTimer.Stop();
            _updateCheckTimer.Stop();
        };
        PreviewKeyDown += OnPreviewKeyDown;

        NewTabButton.Click += async (_, _) => await CreateTabAsync(InternalPages.StartUrl);
        TabScroller.PreviewMouseWheel += (_, e) =>
        {
            TabScroller.ScrollToHorizontalOffset(TabScroller.HorizontalOffset - e.Delta);
            e.Handled = true;
        };
        BackButton.Click += (_, _) => NavigateBack(_activeTab?.View?.CoreWebView2);
        ForwardButton.Click += (_, _) => NavigateForward(_activeTab?.View?.CoreWebView2);
        ReloadButton.Click += (_, _) => _activeTab?.View?.CoreWebView2?.Reload();
        AddressBox.KeyDown += OnAddressKeyDown;
        ShieldButton.Click += (_, _) => ToggleTrackingProtection();
        DownloadsButton.Click += async (_, _) => await OpenDownloadsAsync();
        UpdateButton.Click += async (_, _) => await InstallUpdateAsync();
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        CloseButton.Click += (_, _) => Close();
        StateChanged += (_, _) => UpdateWindowControls();
        UpdateWindowControls();
        InitializeMenu();
        InitializeAi();

        _memoryTimer.Tick += async (_, _) => await SuspendInactiveTabsAsync();
        _memoryTimer.Start();
        _updateCheckTimer.Tick += async (_, _) =>
        {
            await CheckForUpdatesAsync(force: false);
            await UpdateExtensionsAsync(force: false);
        };
        UpdateProtectionButton();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowFrame.KeepMaximizedInWorkArea(this);
        WindowFrame.Apply(this, Theme.IsDark);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_dataRoot);
            Directory.CreateDirectory(DownloadsPath);
            LoadDownloadHistory();

            var options = new CoreWebView2EnvironmentOptions(customSchemeRegistrations: [InternalPages.CreateScheme()])
            {
                AreBrowserExtensionsEnabled = true,
                EnableTrackingPrevention = true,
                Language = "ru-RU",
                // Keep legacy TLS 1.0/1.1 connections disabled while allowing TLS 1.2 and 1.3.
                AdditionalBrowserArguments = "--ssl-version-min=tls1.2"
            };

            _environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: ProfilePath,
                options: options);

            var initialUrl = _pendingStartupNavigation ?? InternalPages.StartUrl;
            _pendingStartupNavigation = null;
            await CreateTabAsync(initialUrl);
            _ = CheckForUpdatesAsync(force: true);
            _updateCheckTimer.Start();
        }
        catch (Exception ex)
        {
            StartupMessage.Text =
                "Не удалось запустить WebView2. Установите Microsoft Edge WebView2 Runtime.\n\n" + ex.Message;
            StartupMessage.Visibility = Visibility.Visible;
        }
    }

    // ---- Tabs ----

    private async Task CreateTabAsync(string url, Action<CoreWebView2>? attachToOpener = null)
    {
        if (_environment is null)
            return;

        var title = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var closeButton = new Button
        {
            Style = (Style)FindResource("ToolbarButton"),
            Content = "\uE711",
            Width = 24,
            Height = 24,
            FontSize = 9,
            ToolTip = "Закрыть вкладку (Ctrl+W)"
        };
        DockPanel.SetDock(closeButton, Dock.Right);

        var header = new Button
        {
            Style = (Style)FindResource("SoftButton"),
            Content = new DockPanel { Children = { closeButton, title } },
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Width = 200,
            Height = 32,
            Margin = new Thickness(0, 0, 4, 0),
            Padding = new Thickness(12, 0, 4, 0),
            FontSize = 12.5
        };
        WindowChrome.SetIsHitTestVisibleInChrome(header, true);

        var tab = new BrowserTab(url, header, title)
        {
            Opener = attachToOpener is null ? null : _activeTab,
            AttachToOpener = attachToOpener
        };
        header.Click += async (_, _) => await ActivateTabAsync(tab);
        closeButton.Click += async (_, _) => await CloseTabAsync(tab);

        _tabs.Add(tab);
        TabBar.Children.Add(header);
        UpdateHeader(tab);
        Motion.Enter(header, offset: 5);
        await ActivateTabAsync(tab);
    }

    private async Task ActivateTabAsync(BrowserTab tab)
    {
        if (_environment is null || !_tabs.Contains(tab))
            return;

        if (_activeTab is not null)
            _activeTab.LastActiveUtc = DateTime.UtcNow;
        _activeTab = tab;

        // Keep initialized HwndHost controls in the same visual parent.
        // Re-parenting WebView2 controls between tabs can invalidate their native HWND.
        foreach (var other in _tabs)
        {
            if (other != tab && other.View is not null)
                other.View.Visibility = Visibility.Collapsed;
        }

        UpdateSelectedTabHeaders();
        tab.Header.BringIntoView();
        AddressBox.Text = tab.AddressOverride ?? InternalPages.GetAddress(tab.Url);
        UpdateWindowTitle();

        if (tab.View is null)
        {
            var view = new WebView2();
            tab.View = view;
            BrowserHost.Children.Add(view);

            try
            {
                await view.EnsureCoreWebView2Async(_environment);
            }
            catch (Exception ex)
            {
                // Closing the tab while it starts can also end here.
                if (!_tabs.Contains(tab))
                    return;

                BrowserHost.Children.Remove(view);
                view.Dispose();
                tab.View = null;
                StartupMessage.Text = "Не удалось открыть вкладку: " + ex.Message;
                StartupMessage.Visibility = Visibility.Visible;
                return;
            }

            if (!_tabs.Contains(tab))
                return;

            ConfigureWebView(tab, view.CoreWebView2);
            if (tab.PendingNavigation is { } pendingNavigation)
            {
                tab.PendingNavigation = null;
                tab.Url = pendingNavigation;
                view.CoreWebView2.Navigate(pendingNavigation);
            }
            else if (tab.AttachToOpener is { } attach)
            {
                tab.AttachToOpener = null;
                attach(view.CoreWebView2);
            }
            else
            {
                view.CoreWebView2.Navigate(tab.Url);
            }
        }

        // Another tab may have been selected while this one was starting.
        if (_activeTab != tab)
            return;

        tab.View.Visibility = Visibility.Visible;
        StartupMessage.Visibility = Visibility.Collapsed;
        UpdateNavigationButtons();
        tab.View.Focus();

        // The user may have signed in to an AI service in another tab.
        if (InternalPages.IsSettings(tab.Url))
            await RefreshAiAccountsAsync(tab.View.CoreWebView2);
    }

    private void ConfigureWebView(BrowserTab tab, CoreWebView2 core)
    {
        ConfigurePageAccess(core, () => _tabs.Contains(tab), () => _ = CloseTabAsync(tab));
        core.Profile.DefaultDownloadFolderPath = DownloadsPath;
        core.Profile.PreferredTrackingPreventionLevel = TrackingLevel;
        core.Settings.IsStatusBarEnabled = false;

        foreach (var filter in InternalPages.Filters)
            core.AddWebResourceRequestedFilter(filter, CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
            args.Response = InternalPages.CreateResponse(
                _environment!, args.Request.Uri, new PagePalette(Theme), SearchTemplate, _extensions.FindIcon);

        core.WebMessageReceived += async (_, args) =>
        {
            // Only 3rad's own pages may talk to the native browser process.
            if (InternalPages.IsSettings(args.Source))
                await HandleSettingsMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsExtensions(args.Source))
                await HandleExtensionsMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsDownloads(args.Source))
                await HandleDownloadsMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsHistory(args.Source))
                await HandleHistoryMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsStart(args.Source))
                await HandleImageGenerationMessageAsync(core, args.WebMessageAsJson);
        };

        
        // SourceChanged and HistoryChanged also cover navigation inside a page (pushState, #anchors),
        // which never raises NavigationCompleted.
        core.SourceChanged += (_, _) =>
        {
            var previousUrl = tab.Url;
            tab.Url = core.Source;
            if (!string.Equals(previousUrl, tab.Url, StringComparison.OrdinalIgnoreCase))
                tab.AddressOverride = null;
            if (!InternalPages.IsStart(core.Source))
                CancelImageRequestsFor(core);

            // Chromium leaves an extension's page for its own new tab page once the extension is gone or
            // switched off. WebView2 has no such page.
            if (tab.Url.StartsWith("chrome-search://", StringComparison.Ordinal))
                core.Navigate(InternalPages.StartUrl);
            if (_activeTab == tab && !AddressBox.IsKeyboardFocused)
                AddressBox.Text = tab.AddressOverride ?? InternalPages.GetAddress(tab.Url);
        };
        core.HistoryChanged += (_, _) =>
        {
            if (_activeTab == tab)
                UpdateNavigationButtons();
        };
        core.DocumentTitleChanged += (_, _) => UpdateTitle(tab, core);
        core.NavigationCompleted += (_, _) =>
        {
            UpdateTitle(tab, core);
            // Store only real web addresses, never internal app pages or data URLs.
            if (BrowserHistoryStore.IsWebUrl(core.Source) && !InternalPages.IsInternal(core.Source))
            {
                _historyStore.RecordVisit(core.Source, core.DocumentTitle);
                SendHistoryState();
            }
            // Pages restored from the back/forward cache keep the theme they were left with.
            SendTheme(core);
        };

        core.ProcessFailed += (_, _) =>
        {
            if (_activeTab == tab)
                Title = "3rad — ошибка процесса страницы";
        };

        tab.View!.GotFocus += (_, _) => SoftMenu.CloseOpen();

        if (!_extensionsStarted)
        {
            _extensionsStarted = true;
            _ = StartExtensionsAsync(core.Profile);
        }
    }

    // Rules shared by tabs and the AI panel.
    private void ConfigurePageAccess(CoreWebView2 core, Func<bool> isOpen, Action close)
    {
        core.NavigationStarting += (_, args) =>
        {
            if (!_settings.HttpsOnlyEnabled || GetSecureUrl(args.Uri) is not { } secureUrl)
                return;

            // Cancel the insecure request before navigating to the TLS equivalent.
            // This also applies to redirects because WebView2 raises NavigationStarting for them.
            args.Cancel = true;
            Dispatcher.BeginInvoke(() =>
            {
                if (isOpen())
                    core.Navigate(secureUrl);
            });
        };

        core.NewWindowRequested += async (_, args) =>
        {
            args.Handled = true;
            // The page keeps its link to the new tab: sign-in windows report back through it.
            using var deferral = args.GetDeferral();
            await CreateTabAsync(args.Uri, popup => args.NewWindow = popup);
        };

        // Sign-in windows close themselves. A view must not be disposed inside its own event.
        core.WindowCloseRequested += (_, _) =>
        {
            _pageAskedToClose = true;
            Dispatcher.BeginInvoke(() =>
            {
                _pageAskedToClose = false;
                close();
            });
        };

        core.DownloadStarting += (_, args) => TrackDownload(args);
    }

    private async Task CloseTabAsync(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
            return;

        _tabs.RemoveAt(index);
        TabBar.Children.Remove(tab.Header);
        if (tab.View is not null)
        {
            CancelImageRequestsFor(tab.View.CoreWebView2);
            BrowserHost.Children.Remove(tab.View);
            tab.View.Dispose();
        }

        if (_tabs.Count == 0)
        {
            Close();
            return;
        }

        if (_activeTab == tab)
        {
            _activeTab = null;
            await ActivateTabAsync(tab.Opener is { } opener && _tabs.Contains(opener)
                ? opener
                : _tabs[Math.Min(index, _tabs.Count - 1)]);
        }
    }

    private void SwitchTab(int delta)
    {
        if (_tabs.Count < 2 || _activeTab is null)
            return;

        var next = (_tabs.IndexOf(_activeTab) + delta + _tabs.Count) % _tabs.Count;
        _ = ActivateTabAsync(_tabs[next]);
    }

    // Suspended tabs keep their page and Back/Forward history; WebView2 resumes them when shown.
    private async Task SuspendInactiveTabsAsync()
    {
        if (!_settings.MemorySaverEnabled)
            return;

        var idleSince = DateTime.UtcNow.AddSeconds(-_settings.MemorySaverIdleSeconds);
        foreach (var tab in _tabs.ToArray())
        {
            if (tab == _activeTab || tab.LastActiveUtc > idleSince ||
                tab.View?.CoreWebView2 is not { IsSuspended: false } core)
                continue;

            try
            {
                // Returns false for tabs that are busy, for example playing audio.
                await core.TrySuspendAsync();
            }
            catch (Exception)
            {
                // The tab was shown or closed in the meantime.
            }
        }
    }

    private void UpdateSelectedTabHeaders()
    {
        foreach (var tab in _tabs)
        {
            var active = tab == _activeTab;
            tab.Header.SetResourceReference(ForegroundProperty, active ? "AppForeground" : "MutedForeground");
            if (active)
                tab.Header.SetResourceReference(BackgroundProperty, "ActiveTabBackground");
            else
                tab.Header.Background = Brushes.Transparent;
        }
    }

    private void UpdateTitle(BrowserTab tab, CoreWebView2 core)
    {
        tab.Title = InternalPages.IsStart(core.Source)
            ? "Новая вкладка"
            : string.IsNullOrWhiteSpace(core.DocumentTitle) ? core.Source : core.DocumentTitle;
        UpdateHeader(tab);
        if (_activeTab == tab)
            UpdateWindowTitle();
    }

    private static void UpdateHeader(BrowserTab tab)
    {
        tab.HeaderText.Text = tab.Title;
        tab.Header.ToolTip = tab.Title;
    }

    private void UpdateWindowTitle() => Title = "3rad — " + _activeTab?.Title;

    // ---- Navigation ----

    private void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        var value = AddressBox.Text.Trim();
        if (value.Length == 0)
            return;

        var destination = ResolveAddress(value);
        if (_activeTab is not { } tab)
        {
            // The window can receive input while WebView2 is still being initialized.
            _pendingStartupNavigation = destination;
            return;
        }

        NavigateTab(tab, destination);
    }

    private void NavigateTab(BrowserTab tab, string destination)
    {
        tab.AddressOverride = null;
        tab.Url = destination;

        if (tab.View is { CoreWebView2: { } core } view)
        {
            tab.PendingNavigation = null;
            core.Navigate(destination);
            view.Focus();
        }
        else
        {
            // WebView2 initialization is asynchronous; use the last address entered by the user.
            tab.PendingNavigation = destination;
        }
    }

    private string ResolveAddress(string value)
    {
        if (InternalPages.FindByAddress(value) is { } page)
            return page;

        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            return _settings.HttpsOnlyEnabled && absolute.Scheme == Uri.UriSchemeHttp
                ? GetSecureUrl(absolute.AbsoluteUri) ?? absolute.AbsoluteUri
                : absolute.AbsoluteUri;

        // A hostname with a path or port is still an address, not a search query.
        var looksLikeAddress = !value.Any(char.IsWhiteSpace) &&
            (value.Contains('.') || value.Contains(':') ||
             value.StartsWith("localhost", StringComparison.OrdinalIgnoreCase));
        if (looksLikeAddress &&
            Uri.TryCreate("https://" + value, UriKind.Absolute, out var probableUrl) &&
            Uri.CheckHostName(probableUrl.Host) != UriHostNameType.Unknown)
            return probableUrl.AbsoluteUri;

        return SearchEngines.BuildUrl(_settings.SearchEngine, Theme, value);
    }

    private static string? GetSecureUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp)
            return null;

        var builder = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps };
        if (uri.IsDefaultPort)
            builder.Port = -1;
        return builder.Uri.AbsoluteUri;
    }

    private static void NavigateBack(CoreWebView2? core)
    {
        if (core is { CanGoBack: true })
            core.GoBack();
    }

    private static void NavigateForward(CoreWebView2? core)
    {
        if (core is { CanGoForward: true })
            core.GoForward();
    }

    private void UpdateNavigationButtons()
    {
        var core = _activeTab?.View?.CoreWebView2;
        BackButton.IsEnabled = core?.CanGoBack == true;
        ForwardButton.IsEnabled = core?.CanGoForward == true;
    }

    /// <param name="suggestedPath">Chromium's choice: it knows the name given by the site and the file type.</param>
    private string GetDownloadPath(string suggestedPath)
    {
        var fileName = Path.GetFileName(suggestedPath);
        if (string.IsNullOrWhiteSpace(fileName))
            fileName = "download";

        var destination = Path.Combine(DownloadsPath, fileName);
        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var index = 1; File.Exists(destination); index++)
            destination = Path.Combine(DownloadsPath, $"{name} ({index}){extension}");

        return destination;
    }

    private async Task OpenDownloadsAsync()
    {
        Directory.CreateDirectory(DownloadsPath);
        var existing = _tabs.FirstOrDefault(tab => InternalPages.IsDownloads(tab.Url));
        if (existing is not null)
        {
            await ActivateTabAsync(existing);
            return;
        }

        // Downloads is a dedicated browser tab. Never replace the current page (including
        // internal start/settings pages) when the toolbar button is used.
        await CreateTabAsync(InternalPages.DownloadsUrl);
    }

    private async Task OpenHistoryAsync()
    {
        var existing = _tabs.FirstOrDefault(tab => InternalPages.IsHistory(tab.Url));
        if (existing is not null)
        {
            await ActivateTabAsync(existing);
            return;
        }

        await CreateTabAsync(InternalPages.HistoryUrl);
    }

    private void TrackDownload(CoreWebView2DownloadStartingEventArgs args)
    {
        var path = GetDownloadPath(args.ResultFilePath);
        args.ResultFilePath = path;
        args.Handled = true;

        var operation = args.DownloadOperation;
        var item = new BrowserDownloadItem(operation, path);
        _downloadItems.Insert(0, item);
        SaveDownloadHistory();
        SendDownloadsState();

        void RefreshDownload(object? sender, object eventArgs)
        {
            Dispatcher.BeginInvoke(() =>
            {
                item.Refresh();
                SaveDownloadHistory();
                SendDownloadsState();
            });
        }

        operation.BytesReceivedChanged += RefreshDownload;
        operation.StateChanged += RefreshDownload;
    }

    private void LoadDownloadHistory()
    {
        try
        {
            if (!File.Exists(DownloadsHistoryPath))
                return;

            var history = JsonSerializer.Deserialize<List<DownloadHistoryEntry>>(
                File.ReadAllText(DownloadsHistoryPath)) ?? [];
            foreach (var item in history
                         .Where(item => !string.IsNullOrWhiteSpace(item.FilePath))
                         .OrderByDescending(item => item.StartedAt)
                         .Take(150))
                _downloadItems.Add(new BrowserDownloadItem(item));
        }
        catch
        {
            // A damaged history file must never prevent the browser from starting.
        }
    }

    private void SaveDownloadHistory()
    {
        try
        {
            var history = _downloadItems
                .Take(150)
                .Select(item => item.ToHistory())
                .ToArray();
            File.WriteAllText(DownloadsHistoryPath, JsonSerializer.Serialize(history));
        }
        catch
        {
            // Downloading must continue even if the history cannot be written.
        }
    }

    // ---- History and downloads pages ----

    private string BuildDownloadsState() => JsonSerializer.Serialize(new
    {
        type = "state",
        items = _downloadItems.Select((item, index) => new
        {
            index,
            fileName = item.FileName,
            typeLabel = item.TypeLabel,
            state = item.State,
            statusText = item.StatusText,
            detailText = item.DetailText,
            progress = item.Progress,
            indeterminate = item.IsIndeterminate,
            sourceUri = item.SourceUri,
            startedAt = item.StartedAt.ToString("dd.MM.yyyy HH:mm"),
            canOpen = item.CanOpen,
            canReveal = item.CanReveal,
            canCancel = item.CanCancel,
            canResume = item.CanResume
        })
    }, JsonSerializerOptions.Web);

    private void SendDownloadsState()
    {
        var json = BuildDownloadsState();
        foreach (var tab in _tabs)
        {
            if (tab.View?.CoreWebView2 is { } core && InternalPages.IsDownloads(core.Source))
                core.PostWebMessageAsJson(json);
        }
    }

    private async Task HandleDownloadsMessageAsync(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;

        if (type == "ready")
        {
            core.PostWebMessageAsJson(BuildDownloadsState());
            return;
        }

        if (type == "openFolder")
        {
            Directory.CreateDirectory(DownloadsPath);
            Process.Start(new ProcessStartInfo { FileName = DownloadsPath, UseShellExecute = true });
            return;
        }

        if (type == "clear")
        {
            // Clear only the browser's list. Files remain in the Windows Downloads folder.
            _downloadItems.Clear();
            SaveDownloadHistory();
            SendDownloadsState();
            return;
        }

        if (!root.TryGetProperty("index", out var indexElement) ||
            !indexElement.TryGetInt32(out var index) ||
            index < 0 || index >= _downloadItems.Count)
            return;

        var item = _downloadItems[index];
        switch (type)
        {
            case "open" when item.CanOpen:
                Process.Start(new ProcessStartInfo { FileName = item.FilePath, UseShellExecute = true });
                break;
            case "reveal":
                if (File.Exists(item.FilePath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{item.FilePath}\"",
                        UseShellExecute = true
                    });
                }
                else if (Path.GetDirectoryName(item.FilePath) is { } folder && Directory.Exists(folder))
                {
                    Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
                }
                break;
            case "cancel":
                item.Cancel();
                break;
            case "resume":
                item.Resume();
                break;
        }

        item.Refresh();
        SaveDownloadHistory();
        SendDownloadsState();
        await Task.CompletedTask;
    }

    private string BuildHistoryState(string? query = null) => JsonSerializer.Serialize(new
    {
        type = "state",
        items = _historyStore.Search(query, limit: 500)
    }, JsonSerializerOptions.Web);

    private void SendHistoryState(string? query = null)
    {
        var json = BuildHistoryState(query);
        foreach (var tab in _tabs)
        {
            if (tab.View?.CoreWebView2 is { } core && InternalPages.IsHistory(core.Source))
                core.PostWebMessageAsJson(json);
        }
    }

    private async Task HandleHistoryMessageAsync(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
        switch (type)
        {
            case "ready":
                core.PostWebMessageAsJson(BuildHistoryState());
                break;
            case "search":
                var query = root.TryGetProperty("query", out var queryElement) ? queryElement.GetString() : null;
                core.PostWebMessageAsJson(BuildHistoryState(query));
                break;
            case "clear":
                _historyStore.Clear();
                SendHistoryState();
                break;
            case "open":
                var url = root.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;
                if (url is not null && BrowserHistoryStore.IsWebUrl(url) && _activeTab is { } tab)
                    NavigateTab(tab, url);
                break;
        }

        await Task.CompletedTask;
    }

    private async Task<string> ImportBrowserDataAsync(BrowserImportRequest request)
    {
        var imported = await BrowserDataImportService.ReadAsync(request);

        if (imported.History.Count > 0)
            await Task.Run(() => _historyStore.Import(imported.History));

        if (imported.Passwords.Count > 0)
            _passwordVault.Import(imported.Passwords);

        var cookieManager = _activeTab?.View?.CoreWebView2.CookieManager;
        var importedCookies = 0;
        var failedCookies = 0;
        if (imported.Cookies.Count > 0 && cookieManager is null)
            failedCookies = imported.Cookies.Count;
        else if (cookieManager is not null)
        {
            foreach (var sourceCookie in imported.Cookies)
            {
                try
                {
                    var cookie = cookieManager.CreateCookie(
                        sourceCookie.Name, sourceCookie.Value, sourceCookie.Domain, sourceCookie.Path);
                    cookie.IsSecure = sourceCookie.Secure;
                    cookie.IsHttpOnly = sourceCookie.HttpOnly;
                    cookie.Expires = sourceCookie.ExpiresUtc ?? DateTime.MinValue;
                    cookie.SameSite = sourceCookie.SameSite switch
                    {
                        0 when sourceCookie.Secure => CoreWebView2CookieSameSiteKind.None,
                        1 => CoreWebView2CookieSameSiteKind.Lax,
                        2 => CoreWebView2CookieSameSiteKind.Strict,
                        _ => CoreWebView2CookieSameSiteKind.Lax
                    };
                    cookieManager.AddOrUpdateCookie(cookie);
                    importedCookies++;
                }
                catch
                {
                    failedCookies++;
                }
            }
        }

        SendHistoryState();
        return $"Импорт завершён. История: {imported.History.Count:N0}; cookies: {importedCookies:N0}; пароли: {imported.Passwords.Count:N0}. " +
               $"Защита App-Bound пропустила cookies: {imported.SkippedAppBoundCookies:N0}, пароли: {imported.SkippedAppBoundPasswords:N0}. " +
               $"Не удалось расшифровать или добавить: cookies {imported.SkippedUndecryptableCookies + failedCookies:N0}, пароли {imported.SkippedUndecryptablePasswords:N0}. " +
               "После импорта cookies обновите открытую страницу сайта, чтобы применить новую сессию.";
    }

    private async Task FillSavedCredentialAsync()
    {
        if (_activeTab?.View?.CoreWebView2 is not { } core ||
            !Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            DialogWindow.Show(this, "Пароли для сайта", "Откройте сайт, для которого нужно заполнить сохранённые данные.", accept: "Понятно");
            return;
        }

        var matches = _passwordVault.FindForHost(uri.Host);
        if (matches.Count == 0)
        {
            DialogWindow.Show(this, "Пароли для сайта", $"Для {uri.Host} сохранённых учётных записей нет.", accept: "Понятно");
            return;
        }

        var picker = new CredentialPickerWindow(matches) { Owner = this };
        if (picker.ShowDialog() != true || picker.SelectedCredential is not { } credential)
            return;

        var payload = JsonSerializer.Serialize(new
        {
            username = credential.Username,
            password = credential.Password
        });
        var script = """
            (() => {
              const credential = __CREDENTIAL__;
              const visible = element => !!(element && element.getClientRects().length);
              const fields = [...document.querySelectorAll('input:not([disabled]):not([type="hidden"])')]
                .filter(visible);
              const password = fields.find(field => (field.type || '').toLowerCase() === 'password');
              if (!password) return 'password-field-not-found';
              const before = fields.filter(field =>
                field !== password &&
                ['text', 'email', 'tel'].includes((field.type || '').toLowerCase()) &&
                !!(field.compareDocumentPosition(password) & Node.DOCUMENT_POSITION_FOLLOWING));
              const username = before.find(field =>
                /user|email|login|identifier/i.test([field.name, field.id, field.autocomplete].join(' '))) ||
                before.at(-1);
              const setValue = (field, value) => {
                if (!field) return;
                const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
                if (setter) setter.call(field, value); else field.value = value;
                field.dispatchEvent(new Event('input', { bubbles: true }));
                field.dispatchEvent(new Event('change', { bubbles: true }));
              };
              if (username && !username.value) setValue(username, credential.username);
              setValue(password, credential.password);
              return 'filled';
            })();
            """.Replace("__CREDENTIAL__", payload, StringComparison.Ordinal);

        try
        {
            var result = await core.ExecuteScriptAsync(script);
            if (result.Contains("password-field-not-found", StringComparison.Ordinal))
                DialogWindow.Show(this, "Пароли для сайта", "На странице не найдено поле пароля.", accept: "Понятно");
        }
        catch (Exception ex)
        {
            DialogWindow.Show(this, "Пароли для сайта", "Не удалось заполнить форму: " + ex.Message, accept: "Понятно");
        }
    }

    private void OpenBrowserImport()
    {
        var dialog = new BrowserImportWindow(
            BrowserDataImportService.DetectProfiles(),
            ImportBrowserDataAsync)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    // ---- Settings ----

    private CoreWebView2TrackingPreventionLevel TrackingLevel => _settings.TrackingProtectionEnabled
        ? CoreWebView2TrackingPreventionLevel.Strict
        : CoreWebView2TrackingPreventionLevel.None;

    private string SearchTemplate => SearchEngines.GetTemplate(_settings.SearchEngine, Theme);

    private Task OpenSettingsAsync(string section = "") => OpenInternalPageAsync(InternalPages.SettingsUrl, section);

    private async Task OpenInternalPageAsync(string page, string section = "")
    {
        var tab = _tabs.FirstOrDefault(IsOpenIn) ?? (InternalPages.IsInternal(_activeTab?.Url) ? _activeTab : null);
        if (tab?.View?.CoreWebView2 is not { } core)
        {
            await CreateTabAsync(page + section);
            return;
        }

        await ActivateTabAsync(tab);
        if (section.Length > 0 || !IsOpenIn(tab))
            core.Navigate(page + section);

        bool IsOpenIn(BrowserTab item) => item.Url.StartsWith(page, StringComparison.Ordinal);
    }

    private async Task HandleSettingsMessageAsync(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        switch (root.GetProperty("type").GetString())
        {
            case "ready":
                core.PostWebMessageAsJson(BuildSettingsState());
                await RefreshAiAccountsAsync(core);
                break;
            case "set":
                ChangeSetting(root.GetProperty("key").GetString(), root.GetProperty("value"));
                // Sign-ins are not looked up while the AI panel is off.
                await RefreshAiAccountsAsync(core);
                break;
            case "aiShow":
                SetAiServiceVisible(root.GetProperty("id").GetString()!, root.GetProperty("value").GetBoolean());
                break;
            case "aiOpen":
                await OpenAiAsync(root.GetProperty("id").GetString());
                break;
            case "aiSignOut":
                await SignOutOfAiAsync(core, root.GetProperty("id").GetString()!);
                break;
            case "extensions":
                await OpenExtensionsAsync();
                break;
            case "importBrowserData":
                // Show the modal import wizard after the WebView2 message callback has unwound.
                await Dispatcher.Yield();
                OpenBrowserImport();
                break;
            case "openDownloads":
                await OpenDownloadsAsync();
                break;
            case "openHistory":
                await OpenHistoryAsync();
                break;
            case "hashFile":
                await HashFileAsync(core);
                break;
            case "update":
                if (_availableUpdate is null)
                    await CheckForUpdatesAsync(force: true);
                else
                    await InstallUpdateAsync();
                break;
        }
    }

    private async Task HandleImageGenerationMessageAsync(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        if (!root.TryGetProperty("type", out var typeElement))
            return;

        var type = typeElement.GetString();
        if (type == "shareAddress")
        {
            var url = root.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var shareUri) ||
                shareUri.Scheme != Uri.UriSchemeHttps ||
                !shareUri.Host.Equals("zmlsaggg.github.io", StringComparison.OrdinalIgnoreCase) ||
                !shareUri.AbsolutePath.StartsWith("/3rad/generated/", StringComparison.OrdinalIgnoreCase))
                return;

            var tab = _tabs.FirstOrDefault(item => item.View?.CoreWebView2 == core);
            if (tab is null || !InternalPages.IsStart(core.Source))
                return;

            tab.AddressOverride = shareUri.AbsoluteUri;
            if (_activeTab == tab)
                AddressBox.Text = tab.AddressOverride;
            return;
        }

        var requestId = root.TryGetProperty("requestId", out var requestIdElement)
            ? requestIdElement.GetString()
            : null;

        if (type == "cancelImage")
        {
            if (requestId is not null &&
                _imageRequests.TryGetValue(requestId, out var pending) &&
                pending.Core == core)
                pending.Source.Cancel();
            return;
        }

        if (type != "generateImage")
            return;

        var variant = root.TryGetProperty("variant", out var variantElement)
            ? variantElement.GetString()
            : null;
        var prompt = root.TryGetProperty("prompt", out var promptElement)
            ? promptElement.GetString()
            : null;

        if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64 ||
            string.IsNullOrWhiteSpace(variant) || string.IsNullOrWhiteSpace(prompt))
            return;

        bool CanReply() =>
            _tabs.Any(tab => tab.View?.CoreWebView2 == core) &&
            InternalPages.IsStart(core.Source);

        using var cancellation = new CancellationTokenSource();
        if (!_imageRequests.TryAdd(requestId, (core, cancellation)))
            return;

        var progress = new Progress<string>(status =>
        {
            if (CanReply())
            {
                core.PostWebMessageAsJson(JsonSerializer.Serialize(new
                {
                    type = "imageProgress",
                    requestId,
                    message = status
                }));
            }
        });

        try
        {
            var generated = await _imageGeneration.GenerateAsync(
                variant, prompt, progress, cancellation.Token);
            if (!CanReply())
                return;

            core.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                type = "imageResult",
                requestId,
                dataUrl = generated.ToDataUrl()
            }));
        }
        catch (OperationCanceledException)
        {
            if (CanReply())
                core.PostWebMessageAsJson(JsonSerializer.Serialize(new
                {
                    type = "imageError",
                    requestId,
                    message = "Генерация отменена."
                }));
        }
        catch (Exception ex)
        {
            if (CanReply())
                core.PostWebMessageAsJson(JsonSerializer.Serialize(new
                {
                    type = "imageError",
                    requestId,
                    message = ex.Message
                }));
        }
        finally
        {
            _imageRequests.Remove(requestId);
        }
    }

    private void CancelImageRequestsFor(CoreWebView2 core)
    {
        foreach (var request in _imageRequests.Values.Where(item => item.Core == core).ToArray())
            request.Source.Cancel();
    }

    private void ChangeSetting(string? key, JsonElement value)
    {
        switch (key)
        {
            case "searchEngine":
                _settings.SearchEngine = value.GetString()!;
                break;
            case "themeId":
                _settings.ThemeId = value.GetString()!;
                break;
            case "animationsEnabled":
                _settings.AnimationsEnabled = value.GetBoolean();
                break;
            case "aiEnabled":
                _settings.AiEnabled = value.GetBoolean();
                break;
            case "trackingProtectionEnabled":
                _settings.TrackingProtectionEnabled = value.GetBoolean();
                break;
            case "httpsOnlyEnabled":
                _settings.HttpsOnlyEnabled = value.GetBoolean();
                break;
            case "memorySaverEnabled":
                _settings.MemorySaverEnabled = value.GetBoolean();
                break;
            case "memorySaverIdleSeconds":
                _settings.MemorySaverIdleSeconds = Math.Clamp(value.GetInt32(), 30, 600);
                break;
        }

        SaveAndApplySettings();
    }

    private void SaveAndApplySettings()
    {
        _settings.Save(SettingsPath);
        ThemeService.Apply(Theme);
        WindowFrame.Apply(this, Theme.IsDark);
        Motion.Enabled = _settings.AnimationsEnabled;
        UpdateProtectionButton();
        UpdateAi();

        foreach (var tab in _tabs)
        {
            if (tab.View?.CoreWebView2 is not { } core)
                continue;

            core.Profile.PreferredTrackingPreventionLevel = TrackingLevel;
            SendTheme(core);
            if (_settings.HttpsOnlyEnabled && GetSecureUrl(core.Source) is { } secureUrl)
                core.Navigate(secureUrl);
        }

        SendSettingsState();
    }

    // Restyles an open built-in page in place and tells it which search engine to use.
    private void SendTheme(CoreWebView2 core)
    {
        if (!InternalPages.IsInternal(core.Source))
            return;

        var palette = new PagePalette(Theme);
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            type = "theme",
            colorScheme = palette.ColorScheme,
            variables = palette.CssVariables,
            searchUrl = SearchTemplate
        }));
    }

    private void SendSettingsState()
    {
        foreach (var tab in _tabs)
        {
            if (tab.View?.CoreWebView2 is { } core && InternalPages.IsSettings(core.Source))
                core.PostWebMessageAsJson(BuildSettingsState());
        }
    }

    private string BuildSettingsState() => JsonSerializer.Serialize(new
    {
        type = "state",
        version = UpdateService.CurrentVersion.ToString(),
        engines = SearchEngines.All.Select(engine => new { id = engine.Id, name = engine.Name }),
        themes = ThemeCatalog.All.Select(theme => new
        {
            id = theme.Id,
            name = theme.Name,
            page = ThemeColors.Css(theme.Page),
            strip = ThemeColors.Css(theme.TabStrip),
            address = ThemeColors.Css(theme.Address),
            text = ThemeColors.Css(theme.Text),
            accent = ThemeColors.Css(theme.Accent)
        }),
        aiServices = AiServices.All.Select(service => new
        {
            id = service.Id,
            name = service.Name,
            visible = !_settings.HiddenAiServices.Contains(service.Id),
            signedIn = service.SessionCookies.Length == 0 ? (bool?)null : _signedInAiServices.Contains(service.Id)
        }),
        extensions = new
        {
            installed = _extensions.Installed.Count,
            enabled = _extensions.Installed.Count(extension => extension.Enabled)
        },
        update = new { version = _availableUpdate?.TargetFullRelease.Version.ToString(), busy = _updateBusy, status = _updateStatus },
        settings = new
        {
            searchEngine = _settings.SearchEngine,
            themeId = Theme.Id,
            animationsEnabled = _settings.AnimationsEnabled,
            aiEnabled = _settings.AiEnabled,
            trackingProtectionEnabled = _settings.TrackingProtectionEnabled,
            httpsOnlyEnabled = _settings.HttpsOnlyEnabled,
            memorySaverEnabled = _settings.MemorySaverEnabled,
            memorySaverIdleSeconds = _settings.MemorySaverIdleSeconds
        }
    });

    private async Task HashFileAsync(CoreWebView2 core)
    {
        var dialog = new OpenFileDialog { Title = "Выберите файл для проверки" };
        if (dialog.ShowDialog(this) != true)
            return;

        SendHash("Считаем…", busy: true);
        try
        {
            var blake3 = await BrowserCrypto.HashFileBlake3Async(dialog.FileName);
            var sha256 = await BrowserCrypto.HashFileSha256Async(dialog.FileName);
            SendHash($"{Path.GetFileName(dialog.FileName)}\nBLAKE3   {blake3}\nSHA-256  {sha256}", busy: false);
        }
        catch (Exception ex)
        {
            SendHash("Не удалось прочитать файл: " + ex.Message, busy: false);
        }

        void SendHash(string text, bool busy)
        {
            // The tab may have been closed or have left the settings page in the meantime.
            if (_tabs.Any(tab => tab.View?.CoreWebView2 == core) && InternalPages.IsSettings(core.Source))
                core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "hash", busy, text }));
        }
    }

    private void ToggleTrackingProtection()
    {
        _settings.TrackingProtectionEnabled = !_settings.TrackingProtectionEnabled;
        SaveAndApplySettings();
    }

    private void UpdateProtectionButton()
    {
        ShieldButton.Opacity = _settings.TrackingProtectionEnabled ? 1 : 0.4;
        ShieldButton.ToolTip = _settings.TrackingProtectionEnabled
            ? "Защита от отслеживания включена"
            : "Защита от отслеживания выключена";
    }

    // ---- AI panel ----

    private IEnumerable<AiService> VisibleAiServices =>
        AiServices.All.Where(service => !_settings.HiddenAiServices.Contains(service.Id));

    private void InitializeAi()
    {
        AiButton.Click += async (_, _) =>
        {
            if (AiPanel.IsVisible)
                CloseAi();
            else
                await OpenAiAsync(_settings.LastAiService);
        };
        AiPanel.CloseRequested += CloseAi;
        AiPanel.ManageRequested += async () => await OpenSettingsAsync("#ai");
        AiPanel.ServiceRequested += async service => await OpenAiAsync(service.Id);
        AiPanel.MoveToTabRequested += async url =>
        {
            CloseAi();
            await CreateTabAsync(url);
        };
        AiPanel.CoreCreated += core => ConfigurePageAccess(core, () => AiPanel.Core == core, CloseAi);
        AiPanel.Navigated += async core => await RefreshAiAccountsAsync(core);

        // Leave room for the page when the window gets narrower.
        SizeChanged += (_, _) => AiColumn.MaxWidth = Math.Max(MinAiPanelWidth, ActualWidth - 410);
        UpdateAi();
    }

    private void UpdateAi()
    {
        AiButton.Visibility = _settings.AiEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (!_settings.AiEnabled || VisibleAiServices.All(service => service.Id != AiPanel.ServiceId))
            CloseAi();
        else
            AiPanel.SetServices(VisibleAiServices);
    }

    private async Task OpenAiAsync(string? serviceId)
    {
        if (_environment is null || !_settings.AiEnabled)
            return;

        var service = VisibleAiServices.FirstOrDefault(item => item.Id == serviceId) ?? VisibleAiServices.FirstOrDefault();
        if (service is null)
        {
            await OpenSettingsAsync("#ai");
            return;
        }

        if (!AiPanel.IsVisible)
        {
            AiColumn.MinWidth = MinAiPanelWidth;
            AiColumn.Width = new GridLength(Math.Max(MinAiPanelWidth, _settings.AiPanelWidth));
            AiSplitter.Visibility = Visibility.Visible;
            AiPanel.Visibility = Visibility.Visible;
        }

        _settings.LastAiService = service.Id;
        var shown = AiPanel.ShowAsync(_environment, service);
        AiPanel.SetServices(VisibleAiServices);
        await shown;
    }

    private void CloseAi()
    {
        if (AiPanel.Visibility != Visibility.Visible)
            return;

        RememberAiPanelWidth();
        AiPanel.Unload();
        AiPanel.Visibility = Visibility.Collapsed;
        AiSplitter.Visibility = Visibility.Collapsed;
        AiColumn.MinWidth = 0;
        AiColumn.Width = new GridLength(0);
    }

    private void RememberAiPanelWidth()
    {
        if (AiPanel.Visibility == Visibility.Visible)
            _settings.AiPanelWidth = AiColumn.ActualWidth;
    }

    private void SetAiServiceVisible(string id, bool visible)
    {
        _settings.HiddenAiServices.Remove(id);
        if (!visible)
            _settings.HiddenAiServices.Add(id);
        SaveAndApplySettings();
    }

    // Looks up which services have a sign-in cookie. The cookie values are not used.
    private async Task RefreshAiAccountsAsync(CoreWebView2 core)
    {
        if (!_settings.AiEnabled || !_tabs.Any(tab => InternalPages.IsSettings(tab.Url)))
            return;

        var changed = false;
        try
        {
            foreach (var service in AiServices.All.Where(service => service.SessionCookies.Length > 0))
            {
                var cookies = await core.CookieManager.GetCookiesAsync(service.Url);
                var signedIn = cookies.Any(cookie => service.SessionCookies.Any(prefix =>
                    cookie.Name.StartsWith(prefix, StringComparison.Ordinal)));
                changed |= signedIn ? _signedInAiServices.Add(service.Id) : _signedInAiServices.Remove(service.Id);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The page that was asked has been closed; the next one repeats the check.
        }

        if (changed)
            SendSettingsState();
    }

    private async Task SignOutOfAiAsync(CoreWebView2 core, string id)
    {
        // A dialog must not run its message loop inside the WebView2 event that asked for it.
        await Dispatcher.Yield();

        var service = AiServices.All.First(item => item.Id == id);
        var message = service.SharedAccount is null
            ? "Чаты останутся в аккаунте. Чтобы вернуться к ним, войдите снова."
            : $"{service.Name} использует общий аккаунт {service.SharedAccount}: вы выйдете и из других его сервисов в этом браузере.";
        if (!DialogWindow.Show(this, $"Выйти из {service.SharedAccount ?? service.Name}?", message, accept: "Выйти", cancel: "Отмена"))
            return;

        foreach (var url in service.SignInUrls.Prepend(service.Url))
        {
            foreach (var cookie in await core.CookieManager.GetCookiesAsync(url))
                core.CookieManager.DeleteCookie(cookie);
        }

        if (AiPanel.ServiceId == id)
            AiPanel.Core?.Reload();
        await RefreshAiAccountsAsync(core);
    }

    // ---- Updates ----

    private void SetUpdateStatus(string status, bool busy)
    {
        _updateStatus = status;
        _updateBusy = busy;
        UpdateButton.Visibility = _availableUpdate is null && _legacyUpdate is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateButton.IsEnabled = !busy;
        UpdateButton.ToolTip = status;
        SendSettingsState();
    }

    private void SetAvailableUpdate(UpdateInfo? update)
    {
        _availableUpdate = update;
        _legacyUpdate = null;
        var version = update?.TargetFullRelease.Version.ToString();
        SetUpdateStatus(
            update is null ? "Установлена последняя версия" : $"Доступна версия {version}",
            busy: false);
    }

    private void SetAvailableLegacyUpdate(UpdateManifest? manifest)
    {
        _availableUpdate = null;
        _legacyUpdate = manifest;
        SetUpdateStatus(
            manifest is null ? "Установлена последняя версия" : $"Доступна версия {manifest.Version}",
            busy: false);
    }

    private async Task CheckForUpdatesAsync(bool force)
    {
        if (_updateBusy)
            return;

        if (!force && DateTime.UtcNow - _lastUpdateCheckUtc < UpdateCheckInterval)
            return;

        _lastUpdateCheckUtc = DateTime.UtcNow;
        SetUpdateStatus("Проверяем обновления…", busy: true);
        try
        {
            if (_updateService.IsInstalled)
            {
                var update = await _updateService.CheckForUpdateAsync();
                SetAvailableUpdate(update);
            }
            else
            {
                // An existing Inno Setup build uses this bridge once to install the Velopack package.
                var legacy = await _updateService.CheckLegacyUpdateAsync();
                SetAvailableLegacyUpdate(
                    legacy is not null && legacy.ParsedVersion > UpdateService.CurrentVersion
                        ? legacy
                        : null);
            }
        }
        catch (Exception ex)
        {
            SetUpdateStatus("Не удалось проверить обновления: " + ex.Message, busy: false);
        }
    }

    private async Task InstallUpdateAsync()
    {
        if (_updateBusy)
            return;

        if (_legacyUpdate is { } legacy)
        {
            SetUpdateStatus($"Скачиваем переход на Velopack {legacy.Version}…", busy: true);
            try
            {
                var setupPath = Path.Combine(_dataRoot, "Updates", $"3rad-Setup-{legacy.Version}.exe");
                await _updateService.DownloadAndVerifyLegacySetupAsync(legacy, setupPath);
                if (DialogWindow.Show(this, "Переход на Velopack готов",
                        "Файл проверен по SHA-256. Это последнее обновление через старый установщик; Windows может один раз запросить подтверждение.",
                        accept: "Установить", cancel: "Позже"))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = setupPath,
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                    Close();
                    return;
                }
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // The user declined the one-time migration prompt.
            }
            catch (Exception ex)
            {
                DialogWindow.Show(this, "Переход не выполнен",
                    "Текущая версия 3rad не изменена.\n\n" + ex.Message, accept: "Понятно");
            }

            SetAvailableLegacyUpdate(legacy);
            return;
        }

        if (_availableUpdate is not { } update)
            return;

        var version = update.TargetFullRelease.Version.ToString();
        SetUpdateStatus($"Скачиваем обновление {version}…", busy: true);
        try
        {
            await _updateService.DownloadUpdateAsync(update, percent =>
                Dispatcher.BeginInvoke(new Action(() =>
                    SetUpdateStatus($"Скачиваем обновление {version}: {percent} %", busy: true))));

            // Velopack's helper replaces app files and relaunches 3rad without an installer wizard.
            _updateService.ApplyUpdateAndRestart(update);
        }
        catch (Exception ex)
        {
            DialogWindow.Show(this, "Обновление не установлено",
                "Текущая версия 3rad не изменена.\n\n" + ex.Message, accept: "Понятно");
            SetAvailableUpdate(update);
        }
    }

    // ---- Menu ----

    private void InitializeMenu()
    {
        MenuButton.Click += (_, _) => OpenMenu();
        Deactivated += (_, _) => SoftMenu.CloseOpen();

        AddItem(MenuUpdate, () => _ = InstallUpdateAsync());
        AddItem(MenuNewTab, () => _ = CreateTabAsync(InternalPages.StartUrl));
        AddItem(MenuDownloads, () => _ = OpenDownloadsAsync());
        AddItem(MenuHistory, () => _ = OpenHistoryAsync());
        AddItem(MenuPasswords, () => _ = FillSavedCredentialAsync());
        AddItem(MenuAi, () => _ = _settings.AiEnabled ? OpenAiAsync(_settings.LastAiService) : OpenSettingsAsync("#ai"));
        AddItem(MenuExtensions, () => _ = OpenExtensionsAsync());
        AddItem(MenuThemes, () => _ = OpenSettingsAsync("#look"));
        AddItem(MenuSettings, () => _ = OpenSettingsAsync());

        MenuTracking.Click += (_, _) => ToggleTrackingProtection();
        MenuMemory.Click += (_, _) =>
        {
            _settings.MemorySaverEnabled = MenuMemory.IsChecked == true;
            SaveAndApplySettings();
        };

        void AddItem(Button item, Action action) => item.Click += (_, _) =>
        {
            AppMenu.IsOpen = false;
            action();
        };
    }

    private void OpenMenu()
    {
        MenuUpdate.Visibility = _availableUpdate is null && _legacyUpdate is null ? Visibility.Collapsed : Visibility.Visible;
        var version = _availableUpdate?.TargetFullRelease.Version.ToString() ?? _legacyUpdate?.Version;
        MenuUpdate.Content = _updateBusy ? _updateStatus : "Обновить до " + version;
        MenuUpdate.IsEnabled = !_updateBusy;
        MenuTracking.IsChecked = _settings.TrackingProtectionEnabled;
        MenuMemory.IsChecked = _settings.MemorySaverEnabled;

        AppMenu.IsOpen = true;
    }

    // ---- Window ----

    // The WebView2 control closes its whole window when a page calls window.close(). The event that
    // names the page comes right after, so the window waits for it before it closes.
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        foreach (var request in _imageRequests.Values.ToArray())
            request.Source.Cancel();

        RememberAiPanelWidth();
        _settings.Save(SettingsPath);
        if (_closeConfirmed)
            return;

        e.Cancel = true;
        Dispatcher.BeginInvoke(() =>
        {
            if (_pageAskedToClose)
                return;

            _closeConfirmed = true;
            Close();
        });
    }

    private void UpdateWindowControls()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "Восстановить" : "Развернуть";
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // With Alt held, WPF reports Key.System and puts the real key into SystemKey.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var focused = AiPanel.IsKeyboardFocusWithin ? AiPanel.Core : _activeTab?.View?.CoreWebView2;
        switch (Keyboard.Modifiers, key)
        {
            case (ModifierKeys.Control, Key.L):
                e.Handled = true;
                AddressBox.Focus();
                AddressBox.SelectAll();
                break;
            case (ModifierKeys.Control, Key.T):
                e.Handled = true;
                await CreateTabAsync(InternalPages.StartUrl);
                break;
            case (ModifierKeys.Control, Key.J):
                e.Handled = true;
                await OpenDownloadsAsync();
                break;
            case (ModifierKeys.Control, Key.H):
                e.Handled = true;
                await OpenHistoryAsync();
                break;
            case (ModifierKeys.Control | ModifierKeys.Shift, Key.P):
                e.Handled = true;
                await FillSavedCredentialAsync();
                break;
            case (ModifierKeys.Control, Key.W):
                e.Handled = true;
                if (_activeTab is not null)
                    await CloseTabAsync(_activeTab);
                break;
            case (ModifierKeys.Control, Key.Tab):
                e.Handled = true;
                SwitchTab(1);
                break;
            case (ModifierKeys.Control | ModifierKeys.Shift, Key.Tab):
                e.Handled = true;
                SwitchTab(-1);
                break;
            case (ModifierKeys.Control, Key.OemComma):
                e.Handled = true;
                await OpenSettingsAsync();
                break;
            case (ModifierKeys.Control, Key.R):
            case (ModifierKeys.None, Key.F5):
                e.Handled = true;
                focused?.Reload();
                break;
            case (ModifierKeys.Alt, Key.Left):
                e.Handled = true;
                NavigateBack(focused);
                break;
            case (ModifierKeys.Alt, Key.Right):
                e.Handled = true;
                NavigateForward(focused);
                break;
            case (ModifierKeys.None, Key.Escape) when AddressBox.IsFocused:
                e.Handled = true;
                AddressBox.Text = InternalPages.GetAddress(_activeTab?.Url ?? string.Empty);
                _activeTab?.View?.Focus();
                break;
        }
    }
}
