using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using ThreeRad.Security;
using ThreeRad.Services;
using ThreeRad.Sync;
using ThreeRad.Themes;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Velopack;

namespace ThreeRad;

public partial class MainWindow : Window
{
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);
    private const double MinAiPanelWidth = 340;
    private static readonly object TouchKeyboardLaunchLock = new();
    private static DateTime _lastTouchKeyboardLaunchUtc = DateTime.MinValue;
    private static readonly TimeSpan TouchKeyboardLaunchCooldown = TimeSpan.FromSeconds(2);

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
    private readonly TorService _torService;
    private bool _torRoutingActive;
    private readonly AdultSiteFilter _adultSiteFilter;
    private readonly bool _isPrivateBrowsing;
    private readonly string? _privateProfilePath;
    private readonly HashSet<(CoreWebView2 Core, string Url)> _adultAllowedNavigations = new();
    private readonly SemaphoreSlim _sessionWriteGate = new(1, 1);
    private long _sessionWriteVersion;
    private readonly Dictionary<CoreWebView2, string> _torPendingNavigations = new();
    private readonly HashSet<CoreWebView2> _torStartingViews = new();
    private readonly HashSet<(CoreWebView2 Core, string Url)> _torAllowedNavigations = new();
    private string? _lastExternalUrl;
    private readonly BrowserSettings _settings;
    private readonly List<BrowserTab> _tabs = new();
    private readonly ObservableCollection<BrowserDownloadItem> _downloadItems = new();
    private readonly BrowserHistoryStore _historyStore;
    private readonly PasswordVault _passwordVault;
    private CancellationTokenSource? _addressSuggestionCancellation;
    private long _addressSuggestionVersion;
    private readonly DispatcherTimer _memoryTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _updateCheckTimer = new() { Interval = UpdateCheckInterval };
    private CoreWebView2Environment? _environment;
    private readonly Task<CoreWebView2Environment> _environmentTask;
    private BrowserTab? _activeTab;
    private readonly HashSet<string> _signedInAiServices = new();
    private readonly string _downloadsPath = ResolveDownloadsFolder();
    private readonly DispatcherTimer _zoomToastTimer = new() { Interval = TimeSpan.FromMilliseconds(1150) };
    private readonly BookmarkStore _bookmarkStore;
    private readonly FaviconStore _faviconStore;
    private bool _pageAskedToClose;
    private bool _restartForUpdate;
    private bool _closeConfirmed;
    private bool _extensionsStarted;
    private bool _nativeProfilePrivacyInitialized;
    private bool _nativeHistoryCleanupComplete;
    private CoreWebView2Profile? _webViewProfile;
    private string? _pendingStartupNavigation;

    private static string ResolveDownloadsFolder()
    {
        const string downloadsKnownFolder = "{374DE290-123F-4565-9164-39C4925E467B}";
        try
        {
            using var userShellFolders = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            var configured = userShellFolders?.GetValue(
                downloadsKnownFolder, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (!string.IsNullOrWhiteSpace(configured))
            {
                var expanded = Environment.ExpandEnvironmentVariables(configured.Trim());
                var fullPath = Path.GetFullPath(expanded);
                if (Path.IsPathRooted(fullPath))
                    return fullPath;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            // Fall back to the conventional profile folder if the per-user Known Folder value is unavailable.
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private string SettingsPath => Path.Combine(_dataRoot, "settings.json");
    private string ProfilePath => _privateProfilePath ?? Path.Combine(_dataRoot, "Profile");
    private string DownloadsPath => _downloadsPath;
    private string DownloadsHistoryPath => Path.Combine(_dataRoot, "downloads.json");
    private string SessionPath => Path.Combine(_dataRoot, "session.json");
    // Tabs with their titles. The older session.json (addresses only) is still read once, as a fallback.
    private string SessionTabsPath => Path.Combine(_dataRoot, "session-tabs.json");

    private BrowserTheme Theme => ThemeCatalog.Get(_settings.ThemeId, _settings.ImportedThemes);

    /// <summary>
    /// The start page draws a pattern itself (its CSS cannot use the WPF brush): the tile as a picture,
    /// its size, and the motion of one cycle. Null for the noise texture, which the page already shows.
    /// </summary>
    private object? PageWallpaperMessage()
    {
        var theme = Theme;
        var palette = new PagePalette(theme);
        // The noise texture shimmers in the browser window; the page builds the same frames from these values.
        if (theme.Wallpaper == Wallpapers.Noise)
        {
            if (!WallpaperAnimated)
                return null;
            return new { shimmer = new { page = "#" + ThemeColors.Hex(palette.Page), grain = palette.Grain, interval = 120 } };
        }
        var image = Wallpapers.TileDataUrl(palette.Page, palette.Text, theme.Wallpaper);
        if (image is null)
            return null;
        var (dx, dy, seconds) = Wallpapers.MotionOf(theme.Wallpaper);
        return new
        {
            image,
            tile = 48,
            dx,
            dy,
            seconds = WallpaperAnimated ? seconds : 0
        };
    }

    /// <summary>Animated wallpaper: off unless the user turned it on or the theme asks for it, and never with UI animations off.</summary>
    private bool WallpaperAnimated => _settings.AnimationsEnabled && Theme.Animatable &&
                                      (_settings.AnimateWallpaper ?? Theme.AnimatedByDefault);

    /// <summary>Takes links from later launches while this window is open.</summary>
    private Action<string>? _receiveLink;

    public MainWindow() : this(privateBrowsing: false, privateStartUrl: null) { }

    public MainWindow(bool privateBrowsing, string? privateStartUrl = null)
    {
        CrashLog.Info("MainWindow: constructor start");
        _isPrivateBrowsing = privateBrowsing;
        if (!privateBrowsing)
        {
            // Links from later launches (default browser, other programs) open here, in a new tab.
            _receiveLink = url => Dispatcher.BeginInvoke(() => _ = OpenExternalLinkAsync(url));
            LaunchArguments.Subscribe(_receiveLink);
        }
        _privateProfilePath = privateBrowsing
            ? Path.Combine(Path.GetTempPath(), "3rad-private-" + Guid.NewGuid().ToString("N"))
            : null;
        _pendingStartupNavigation = privateStartUrl;
        InitializeComponent();
        ReloadButton.Content = BuildReloadIcon();
        // On small or strongly scaled screens the default size would push the toolbar off screen.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        _settings = BrowserSettings.Load(SettingsPath);
        SearchEngines.SetCustom(_settings.CustomSearchEngines);
        if (_privateProfilePath is not null)
            Directory.CreateDirectory(_privateProfilePath);
        _torService = new TorService(_dataRoot);
        _adultSiteFilter = new AdultSiteFilter(_dataRoot);
        var privateDataRoot = _privateProfilePath ?? _dataRoot;
        _historyStore = new BrowserHistoryStore(Path.Combine(privateDataRoot, "history.db"));
        _bookmarkStore = new BookmarkStore(Path.Combine(privateDataRoot, "bookmarks.json"));
        _faviconStore = new FaviconStore(Path.Combine(privateDataRoot, "Favicons"));
        _passwordVault = new PasswordVault(Path.Combine(privateDataRoot, "passwords.json"));
        _extensions = new ExtensionManager(
            Path.Combine(AppContext.BaseDirectory, "extensions"), Path.Combine(privateDataRoot, "Extensions"),
            _isPrivateBrowsing ? [] : _settings.Extensions,
            () => { if (!_isPrivateBrowsing) _settings.Save(SettingsPath); });
        ThemeService.Apply(Theme, WallpaperAnimated);
        Motion.Enabled = _settings.AnimationsEnabled;

        Loaded += OnLoaded;
        DiagLog.StartHealthMonitor(() => $"tabs={_tabs.Count}");
        // The address-bar icon is set from code (site icon, lock or vector search). It needs the theme brushes,
        // which exist only after the XAML is loaded and the theme is applied, so it is set on Loaded.
        Loaded += (_, _) => UpdateSiteInfoButton();
        // The window appears only when the first page is ready (see RevealWindow), so users never see a
        // loading screen. Everything else keeps starting in the background.
        Opacity = 0;
        _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => Dispatcher.BeginInvoke(RevealWindow),
            TaskScheduler.Default);
        Closing += OnClosing;
        Closed += async (_, _) =>
        {
            if (_receiveLink is { } receiveLink)
                LaunchArguments.Unsubscribe(receiveLink);
            _memoryTimer.Stop();
            _updateCheckTimer.Stop();
            _zoomToastTimer.Stop();
            ZoomToastPopup.IsOpen = false;
            _torService.Dispose();
            if (_spareView is { } spare)
            {
                _spareView = null;
                spare.Dispose();
            }
            if (_isPrivateBrowsing)
                await CleanupPrivateProfileAsync();
        };
        PreviewKeyDown += OnPreviewKeyDown;
        Activated += (_, _) => _activatedUtc = DateTime.UtcNow;
        // Keyboard focus diagnostics: which element gets and loses focus, to find where typing is lost.
        AddHandler(System.Windows.Input.Keyboard.GotKeyboardFocusEvent,
            new System.Windows.Input.KeyboardFocusChangedEventHandler((_, e) =>
                DiagLog.Event("focus got: " + (e.NewFocus as FrameworkElement)?.GetType().Name + " " +
                                  (e.NewFocus as FrameworkElement)?.Name)), true);
        AddHandler(System.Windows.Input.Keyboard.LostKeyboardFocusEvent,
            new System.Windows.Input.KeyboardFocusChangedEventHandler((_, e) =>
                DiagLog.Event("focus lost: " + (e.OldFocus as FrameworkElement)?.GetType().Name + " " +
                                  (e.OldFocus as FrameworkElement)?.Name)), true);
        Activated += (_, _) => DiagLog.Event("window activated");
        Deactivated += (_, _) => DiagLog.Event("window deactivated");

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
        // The address text is grey until the field is used, then it takes the normal text colour.
        AddressBox.GotKeyboardFocus += (_, _) => AddressBox.Foreground = (Brush)FindResource("AppForeground");
        AddressBox.LostKeyboardFocus += (_, _) => AddressBox.Foreground = (Brush)FindResource("MutedForeground");
        AddressBox.TextChanged += AddressBox_TextChanged;
        ShieldButton.Click += (_, _) => ToggleTrackingProtection();
        SyncButton.Click += async (_, _) => await SyncDevicesAsync(SyncButton);
        CredentialAutofillButton.Click += async (_, _) => await FillSavedCredentialAsync();
        BookmarksBarCloseButton.Click += (_, _) =>
        {
            _settings.ShowBookmarksBar = false;
            if (!_isPrivateBrowsing)
                _settings.Save(SettingsPath);
            RefreshBookmarksBar();
        };
        BookmarkCurrentButton.Click += (_, _) => ToggleCurrentBookmark();
        // The flyout closes on the press itself (it stays open only while it has focus), so the click must not reopen it.
        DownloadsButton.PreviewMouseLeftButtonDown += (_, _) => _downloadsWasOpen = _downloadsFlyout is { IsOpen: true };
        DownloadsButton.Click += (_, _) =>
        {
            if (_downloadsWasOpen)
            {
                _downloadsWasOpen = false;
                return;
            }
            ToggleDownloadsFlyout();
        };
        StoreButton.Click += async (_, _) => await OpenStoreAsync();
        UpdateButton.Click += (_, _) => DismissUpdateNotice();
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        CloseButton.Click += (_, _) => Close();
        StateChanged += (_, _) => UpdateWindowControls();
        TabBar.AllowDrop = true;
        TabBar.Background = System.Windows.Media.Brushes.Transparent;
        TabBar.DragOver += TabBar_DragOver;
        TabBar.Drop += TabBar_Drop;
        BrowserHost.AllowDrop = true;
        BrowserHost.DragOver += BrowserHost_DragOver;
        BrowserHost.Drop += BrowserHost_Drop;
        UpdateWindowControls();
        InitializeMenu();
        InitializeAi();
        _zoomToastTimer.Tick += (_, _) =>
        {
            _zoomToastTimer.Stop();
            ZoomToastPopup.IsOpen = false;
        };
        ApplyUiScale();
        RefreshBookmarksBar();
        UpdateCurrentBookmarkButton();
        // Begin WebView2/Chromium startup while the WPF window and controls are still being built.
        // OnLoaded can then use the ready environment instead of starting the browser cold.
        CrashLog.Info("MainWindow: constructor done, starting WebView2 environment");
        _environmentTask = StartBrowserEnvironmentAsync();

        _memoryTimer.Tick += async (_, _) =>
        {
            try { await SuspendInactiveTabsAsync(); }
            catch (Exception ex) { CrashLog.Write("memory timer", ex); }
        };
        _memoryTimer.Start();
        _updateCheckTimer.Tick += async (_, _) =>
        {
            try
            {
                await CheckForUpdatesAsync(force: false);
                await UpdateExtensionsAsync(force: false);
            }
            catch (Exception ex) { CrashLog.Write("update timer", ex); }
        };
        UpdateProtectionButton();
    }

    private void WindowDragRegion_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        // Controls in the tab strip keep their own clicks. Empty title-bar space remains draggable.
        for (var current = e.OriginalSource as DependencyObject;
             current is not null && !ReferenceEquals(current, WindowDragRegion);
             current = current is Visual or Visual3D
                 ? VisualTreeHelper.GetParent(current)
                 : LogicalTreeHelper.GetParent(current))
        {
            if (current is ButtonBase or TextBoxBase or ScrollBar)
                return;
        }

        e.Handled = true;
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }

        DiagLog.Event("window drag (DragMove) from " + (e.OriginalSource as DependencyObject)?.GetType().Name);
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowFrame.KeepMaximizedInWorkArea(this);
        WindowFrame.Apply(this, Theme.IsDark);
        _displaySignature = DisplaySignature();
        InstallDisplayChangeHook();
    }

    // ---- Display mode / DPI changes ----
    // A game that switches the screen mode (e.g. a 4:3 custom resolution) makes the composition
    // surface of the visible WebView2 go blank while the page keeps running (audio continues).
    // After such a change, the visible view is re-attached and laid out again.

    private readonly DispatcherTimer _displayRecoveryTimer = new() { Interval = TimeSpan.FromMilliseconds(1200) };

    private void InstallDisplayChangeHook()
    {
        _displayRecoveryTimer.Tick += (_, _) =>
        {
            _displayRecoveryTimer.Stop();
            // Alt-tabbing out of a game sends display messages without a real change of screen mode.
            // Reloading every page for that is what users saw as "the page refreshes when I alt-tab".
            var signature = DisplaySignature();
            if (signature == _displaySignature)
                return;
            _displaySignature = signature;
            _ = RecreateViewsAfterDisplayChangeAsync();
        };
        if (System.Windows.PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source)
            source.AddHook(DisplayChangeHook);
    }

    private string? _displaySignature;

    private string DisplaySignature() =>
        $"{SystemParameters.PrimaryScreenWidth}x{SystemParameters.PrimaryScreenHeight}@{VisualTreeHelper.GetDpi(this).PixelsPerInchX}";

    private IntPtr DisplayChangeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_DISPLAYCHANGE = 0x007E;
        const int WM_DPICHANGED = 0x02E0;
        if (msg == WM_DISPLAYCHANGE || msg == WM_DPICHANGED)
        {
            // One pass after the mode switch settles. Re-running the same view does not help,
            // so the views themselves are rebuilt (see RecreateViewsAfterDisplayChangeAsync).
            _displayRecoveryTimer.Stop();
            _displayRecoveryTimer.Start();
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// After a display mode change the WebView2 surface can stay blank even after F5, while the page
    /// keeps running. Every tab's control is therefore rebuilt at its current address. The active tab
    /// reloads at once; the others reload when they are next shown. Form input on pages is not kept.
    /// </summary>
    private async Task RecreateViewsAfterDisplayChangeAsync()
    {
        try
        {
            var active = _activeTab;
            foreach (var tab in _tabs.ToArray())
            {
                if (tab.View is not { } view)
                    continue;
                tab.View = null;
                tab.HasCompletedFirstNavigation = false;
                tab.PendingNavigation = tab.Url;
                BrowserHost.Children.Remove(view);
                try
                {
                    view.Dispose();
                }
                catch (Exception ex)
                {
                    CrashLog.Write("display recovery: dispose view", ex);
                }
            }

            if (active is not null && _tabs.Contains(active))
                await ActivateTabAsync(active);
        }
        catch (Exception ex)
        {
            CrashLog.Write("display recovery", ex);
        }
    }

    private Task<CoreWebView2Environment> StartBrowserEnvironmentAsync()
    {
        try
        {
            Directory.CreateDirectory(_dataRoot);
            Directory.CreateDirectory(DownloadsPath);
            Directory.CreateDirectory(ProfilePath);
            _startupRestartFlags = BrowserFlags.SnapshotRestartFlags(_settings);
            // The PAC script is only passed when the user turned Tor routing on. Otherwise WebView2 keeps
            // using the system proxy (for example a VPN in system-proxy mode) for every site.
            _torRoutingActive = _settings.TorRoutingEnabled;
            IEnumerable<string> torArgs = _torRoutingActive
                ? new[] { $"--proxy-pac-url=\"{_torService.StartPacServer().AbsoluteUri}\"" }
                : Array.Empty<string>();
            var options = new CoreWebView2EnvironmentOptions(customSchemeRegistrations: [InternalPages.CreateScheme()])
            {
                AreBrowserExtensionsEnabled = !_isPrivateBrowsing,
                EnableTrackingPrevention = true,
                // Display language of WebView2 (its menus and dialogs). It follows Windows, as the 3rad UI does.
                Language = WebViewLanguage(),
                // Only .onion requests use the local SOCKS5 proxy, and only when Tor routing is enabled.
                // --proxy-pac-url is not in Microsoft's list of WebView2 flags; it is passed only for that case.
                AdditionalBrowserArguments = string.Join(" ", torArgs.Concat(BrowserFlags.WebViewSwitches(_settings)))
            };
            return CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: ProfilePath,
                options: options);
        }
        catch (Exception ex)
        {
            // Keep startup errors in the normal in-window WebView2 error message.
            return Task.FromException<CoreWebView2Environment>(ex);
        }
    }

    /// <summary>The Windows display language, so WebView2's own menus match the 3rad UI.</summary>
    private static string WebViewLanguage()
    {
        var name = System.Globalization.CultureInfo.CurrentUICulture.Name;
        return string.IsNullOrEmpty(name) ? "en-US" : name;
    }

    /// <summary>
    /// EnsureCoreWebView2Async cannot be cancelled. Disposing a control whose initialization is still running
    /// can leave a WebView2 process behind, so the control is disposed only after the initialization ends.
    /// </summary>
    private void DisposeViewWhenInitialized(WebView2CompositionControl view, Task initialization) =>
        _ = initialization.ContinueWith(_ => Dispatcher.BeginInvoke(() => view.Dispose()), TaskScheduler.Default);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_dataRoot);
            Directory.CreateDirectory(DownloadsPath);
            if (!_isPrivateBrowsing)
                LoadDownloadHistory();
            _ = _adultSiteFilter.RefreshAsync();
            _ = CheckForUpdatesAsync(force: true);
            CrashLog.Info("OnLoaded: waiting for WebView2 environment");
            // WebView2 can wait forever on a locked profile (for example after an unclean exit).
            // A bounded wait turns a silent hang into a message the user can act on.
            _environment = await _environmentTask.WaitAsync(TimeSpan.FromSeconds(45));
            CrashLog.Info("OnLoaded: WebView2 environment ready");
            StartSessionCookieSaving();

            if (_pendingStartupNavigation is { } pendingNavigation)
            {
                _pendingStartupNavigation = null;
                await CreateTabAsync(pendingNavigation);
            }
            else
            {
                var startupTabs = !_isPrivateBrowsing && _settings.RestoreTabsOnStartup ? LoadSession() : [];
                if (startupTabs.Count == 0)
                    startupTabs.Add(new SavedTab(InternalPages.StartUrl, null));
                // Restore tab headers immediately, with their saved titles and icons, but initialize only the
                // selected WebView2. Creating every renderer during startup needlessly serializes cold-start work.
                foreach (var startupTab in startupTabs)
                    await CreateTabAsync(startupTab.Url, activate: false, savedTitle: startupTab.Title);
                // A link opened from another program (3rad as default browser) gets its own tab.
                foreach (var pinnedUrl in _settings.PinnedTabUrls.ToArray())
                {
                    if (_tabs.FirstOrDefault(item => !item.IsPinned &&
                            string.Equals(item.Url, pinnedUrl, StringComparison.OrdinalIgnoreCase)) is { } match)
                        SetTabPinned(match, true);
                }
                if (LaunchArguments.TakeUrl() is { } externalUrl)
                    await CreateTabAsync(externalUrl);
                else if (_tabs.LastOrDefault() is { } lastTab)
                    await ActivateTabAsync(lastTab);
            }
            Activated += (_, _) => RefreshDefaultBrowserBar();
            RefreshDefaultBrowserBar();
            _updateCheckTimer.Start();
            _ = WarmSpareAfterDelayAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Write("OnLoaded startup", ex);
            var detail = ex is TimeoutException
                ? "WebView2 не ответил за 45 секунд. Закройте все окна msedgewebview2.exe в диспетчере задач и запустите 3rad снова."
                : ex.Message;
            RevealWindow();
            StartupMessage.Text =
                "Не удалось запустить WebView2. Установите Microsoft Edge WebView2 Runtime.\n\n" + detail;
            StartupMessage.Visibility = Visibility.Visible;
        }
    }

    // ---- Tabs ----

    private async Task CreateTabAsync(string url, Action<CoreWebView2>? attachToOpener = null, bool activate = true,
        string? savedTitle = null)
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

        var audioButton = new Button
        {
            Style = (Style)FindResource("ToolbarButton"),
            Content = "\uE767",
            Width = 20,
            Height = 20,
            FontSize = 10,
            Visibility = Visibility.Collapsed,
            ToolTip = "Звук вкладки"
        };
        var micIcon = new TextBlock
        {
            Text = "\uE720",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 10,
            Margin = new Thickness(3, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            ToolTip = "Вкладка использует микрофон"
        };
        var camIcon = new TextBlock
        {
            Text = "\uE722",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 10,
            Margin = new Thickness(2, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            ToolTip = "Вкладка использует камеру"
        };
        var faviconImage = new Image
        {
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        var fallbackIcon = new TextBlock
        {
            Text = "\uE774",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = (Brush)FindResource("MutedForeground")
        };
        var iconSlot = new Grid
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { fallbackIcon, faviconImage }
        };
        DockPanel.SetDock(iconSlot, Dock.Left);

        var indicators = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { audioButton, micIcon, camIcon }
        };
        DockPanel.SetDock(indicators, Dock.Left);

        var header = new Button
        {
            Style = (Style)FindResource("SoftButton"),
            BorderBrush = (Brush)FindResource("StrokeBrush"),
            BorderThickness = new Thickness(1),
            Content = new DockPanel { Children = { closeButton, indicators, iconSlot, title } },
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Width = 180,
            Height = 32,
            Margin = new Thickness(0, 0, 4, 0),
            Padding = new Thickness(10, 0, 3, 0),
            FontSize = 12.5
        };
        WindowChrome.SetIsHitTestVisibleInChrome(header, true);

        var tab = new BrowserTab(url, header, title)
        {
            Opener = attachToOpener is null ? null : _activeTab,
            AttachToOpener = attachToOpener
        };
        tab.AudioButton = audioButton;
        tab.MicIcon = micIcon;
        tab.CamIcon = camIcon;
        tab.FaviconImage = faviconImage;
        tab.FallbackIcon = fallbackIcon;
        tab.CloseButton = closeButton;
        // The icon comes from the disk cache for this site, so a restored tab shows it before its page loads.
        RefreshTabFavicon(tab, url);
        tab.Title = SessionTabTitle(url, savedTitle);

        // Drag a tab with the mouse to reorder it. A short press stays a normal click.
        Point? pressPoint = null;
        header.PreviewMouseLeftButtonDown += (_, e) => pressPoint = e.GetPosition(RootLayout);
        header.PreviewMouseLeftButtonUp += (_, _) => pressPoint = null;
        header.PreviewMouseMove += (_, e) =>
        {
            if (pressPoint is not { } start || e.LeftButton != MouseButtonState.Pressed || _tabDrag is not null)
                return;
            var now = e.GetPosition(RootLayout);
            if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            pressPoint = null;
            BeginTabDrag(tab, header, now);
        };
        audioButton.Click += (_, _) => ToggleTabMute(tab);
        header.Click += async (_, _) =>
        {
            // Releasing a drag over the header raises Click; activating then scrolled the strip back to the tab.
            if (DateTime.UtcNow < _suppressTabClickUntilUtc)
                return;
            await ActivateTabAsync(tab);
        };
        closeButton.Click += async (_, _) => await CloseTabAsync(tab);
        header.ContextMenu = BuildTabMenu(tab);
        header.MouseEnter += (_, _) => StartTabPreviewHover(tab, header);
        header.MouseLeave += (_, _) => StopTabPreviewHover(tab);

        // New tabs always open at the far right end of the bar.
        var insertAt = _tabs.Count;
        _tabs.Insert(insertAt, tab);
        TabBar.Children.Insert(insertAt, header);
        UpdateHeader(tab);
        Motion.Enter(header, offset: 5);
        _ = RevealWatchdogAsync(tab);
        if (activate)
            await ActivateTabAsync(tab);
    }

    /// <summary>Schemes a web page may open in a tab. Anything else is handed to other programs, which 3rad does not do from a page.</summary>
    private static bool IsPageScheme(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var parsed) &&
        parsed.Scheme is "http" or "https" or "about" or "blob" or "data";

    /// <summary>
    /// Schemes that must never be handed to the system from a page: they run code or open local files.
    /// </summary>
    private static readonly HashSet<string> BlockedExternalSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "file", "javascript", "vbscript", "data", "about", "blob", "res", "shell", "search", "search-ms",
        "ms-msdt", "ms-officecmd", "hcp", "mhtml", "view-source"
    };

    /// <summary>True when Windows has a program registered for the scheme (for example tg:, mailto:, zoommtg:).</summary>
    private static bool HasExternalHandler(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
            return false;
        var scheme = parsed.Scheme;
        if (BlockedExternalSchemes.Contains(scheme) || scheme is "http" or "https")
            return false;
        using var key = Registry.ClassesRoot.OpenSubKey(scheme);
        return key?.GetValue("URL Protocol") is not null;
    }

    /// <summary>Opens a link in the program Windows has for it. Returns false when the program could not start.</summary>
    private static bool OpenInOtherProgram(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            CrashLog.Write("open link in other program", ex);
            return false;
        }
    }

    private void HandleExternalLink(BrowserTab tab, CoreWebView2 core, string uri, bool userInitiated)
    {
        // Only a click on the page opens another program; a page cannot start one on its own.
        var opened = userInitiated && HasExternalHandler(uri) && OpenInOtherProgram(uri);
        Dispatcher.BeginInvoke(() =>
        {
            if (userInitiated && !opened)
                DialogWindow.Show(this, "Нет программы для этой ссылки",
                    "Windows не нашла приложение, которое открывает такие ссылки.",
                    accept: "Понятно");
            // A new tab that was only meant for this link shows the start page instead of an empty background.
            if (!tab.HasCompletedFirstNavigation && _tabs.Contains(tab) && tab.View?.CoreWebView2 is { } current)
                current.Navigate(InternalPages.StartUrl);
        });
    }

    /// <summary>
    /// A tab stays hidden until its first navigation finishes. A page that never finishes (a stalled server,
    /// a redirect into another app) would leave the tab on the background color, so it is shown after a while.
    /// </summary>
    private async Task RevealWatchdogAsync(BrowserTab tab)
    {
        await Task.Delay(TimeSpan.FromSeconds(12));
        if (!tab.HasCompletedFirstNavigation && _tabs.Contains(tab) && tab.View is not null && _activeTab == tab)
            RevealTabAfterFirstDocument(tab);
    }

    private async Task ActivateTabAsync(BrowserTab tab)
    {
        // Tab switching is driven by many UI events. A failure here must not tear down the
        // whole window; it is logged with enough state to find the broken step.
        try
        {
            await ActivateTabCoreAsync(tab);
        }
        catch (Exception ex)
        {
            CrashLog.Write(
                $"ActivateTabAsync (url='{tab.Url}', tabs={_tabs.Count}, view={(tab.View is null ? "null" : "set")}, " +
                $"addressBox={(AddressBox is null ? "null" : "ok")}, host={(BrowserHost is null ? "null" : "ok")}, " +
                $"credButton={(CredentialAutofillButton is null ? "null" : "ok")}, " +
                $"startupMsg={(StartupMessage is null ? "null" : "ok")}, header={(tab.Header is null ? "null" : "ok")})",
                ex);
        }
    }

    private static void ActivateStep(string name, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            CrashLog.Write($"ActivateTab step '{name}' failed", ex);
        }
    }

    private async Task ActivateTabCoreAsync(BrowserTab tab)
    {
        if (_environment is null || !_tabs.Contains(tab))
            return;

        // Capture the page being left while it is still on screen: that frame is the freshest preview.
        var leaving = _activeTab;
        if (leaving is not null && leaving != tab && !leaving.ViewLost && leaving.View?.CoreWebView2 is { } leavingCore)
            _ = CaptureTabPreviewAsync(leaving, leavingCore, delayMs: 0);

        if (_activeTab is not null)
            _activeTab.LastActiveUtc = DateTime.UtcNow;
        _activeTab = tab;
        if (BrowserHistoryStore.IsWebUrl(tab.Url) && !InternalPages.IsInternal(tab.Url))
            _lastExternalUrl = tab.Url;

        // A tab whose browser process died has a control that can no longer be used. It is removed here and
        // replaced by a new control below, which loads the page again.
        if (tab.ViewLost && tab.View is { } lostView)
        {
            tab.ViewLost = false;
            tab.View = null;
            tab.Crashed = false;
            tab.HasCompletedFirstNavigation = false;
            BrowserHost.Children.Remove(lostView);
            _ = Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    lostView.Dispose();
                }
                catch (Exception ex)
                {
                    CrashLog.Write("lost tab view dispose", ex);
                }
            });
        }

        // A page whose renderer died while it was in the background reloads when it is selected again.
        // Reloads are limited: a page whose renderer keeps dying (for example under heavy GPU load from a game)
        // would otherwise reload again on every switch. After the limit the user reloads it by hand.
        if (tab.Crashed && tab.View?.CoreWebView2 is { } crashedCore)
        {
            if (AllowAutoReload(tab))
            {
                tab.Crashed = false;
                crashedCore.Reload();
            }
            else
            {
                tab.View.Visibility = Visibility.Collapsed;
                StartupMessage.Text = Loc.T("ui.tabCrashed");
                StartupMessage.Visibility = Visibility.Visible;
            }
        }

        // The previous page stays on screen until the new one has painted. Hiding it first showed an
        // empty frame (the "blink"). The selected view is drawn on top; the rest are hidden afterwards.
        // Views are never re-parented, because WebView2 controls can lose their native surface then.
        foreach (var other in _tabs)
        {
            if (other != tab && other.View is not null)
                Panel.SetZIndex(other.View, 0);
        }
        if (tab.View is not null)
            Panel.SetZIndex(tab.View, 2);

        // Chrome updates must not stop the page from appearing: a failure in one of them used to leave
        // the tab without its view (blank tab). Each step is logged on its own.
        ActivateStep("headers", () => UpdateSelectedTabHeaders());
        ActivateStep("scroll", () => tab.Header.BringIntoView());
        ActivateStep("address", () => AddressBox.Text = tab.AddressOverride ?? InternalPages.GetAddress(tab.Url));
        CredentialAutofillButton.Visibility = Visibility.Collapsed;
        ActivateStep("bookmark", () => UpdateCurrentBookmarkButton());
        ActivateStep("siteInfo", () => UpdateSiteInfoButton());
        ActivateStep("title", () => UpdateWindowTitle());

        if (tab.View is null)
        {
            // A ready spare control skips the 1–2 s WebView2 start that made links open slowly.
            var spare = TakeSpareView();
            var view = spare ?? new WebView2CompositionControl
            {
                // Hidden (not Collapsed): WebView2 needs a laid-out control to initialize, but its
                // blank surface must not show before the first page is ready (black flash).
                Visibility = Visibility.Hidden
            };
            // PageBackground is a textured brush, not a SolidColorBrush, so read the solid PageColor.
            var pageColor = FindResource("PageColor") is Color themed ? themed : Color.FromRgb(0xF1, 0xF3, 0xF5);
            // A spare was given its color before initialization; changing it afterwards is not needed.
            if (spare is null)
                view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, pageColor.R, pageColor.G, pageColor.B);
            tab.View = view;
            if (spare is null)
                BrowserHost.Children.Add(view);
            else
                _ = WarmSpareAfterDelayAsync();

            var initialization = view.EnsureCoreWebView2Async(_environment);
            try
            {
                // Bounded: a WebView2 that never finishes must show an error, not an endless splash.
                CrashLog.Info("tab: creating WebView2 for " + tab.Url);
                await initialization.WaitAsync(TimeSpan.FromSeconds(30));
                CrashLog.Info("tab: WebView2 ready for " + tab.Url);
            }
            catch (Exception ex)
            {
                // Closing the tab while it starts can also end here.
                if (!_tabs.Contains(tab))
                    return;

                BrowserHost.Children.Remove(view);
                DisposeViewWhenInitialized(view, initialization);
                tab.View = null;
                StartupMessage.Text = ex is TimeoutException
                    ? "Вкладка не загрузилась за 30 секунд. Закройте msedgewebview2.exe в диспетчере задач и откройте вкладку снова."
                    : "Не удалось открыть вкладку: " + ex.Message;
                StartupMessage.Visibility = Visibility.Visible;
                return;
            }

            if (!_tabs.Contains(tab))
                return;

            ConfigureWebView(tab, view.CoreWebView2);
            InitializeNativeProfilePrivacy(view.CoreWebView2);
            RestoreSessionCookies(view.CoreWebView2);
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

        // The view is read once: it can be replaced while this method awaits.
        if (tab.View is not { } shown)
            return;

        if (tab.HasCompletedFirstNavigation)
        {
            shown.Visibility = Visibility.Visible;
            StartupMessage.Visibility = Visibility.Collapsed;
            shown.Focus();
            HideOtherViewsAfterPaint(tab);
        }
        UpdateNavigationButtons();

        // The user may have signed in to an AI service in another tab.
        if (InternalPages.IsSettings(tab.Url) && shown.CoreWebView2 is { } settingsCore)
            await RefreshAiAccountsAsync(settingsCore);
        if (!_isPrivateBrowsing && shown.CoreWebView2 is { } activeCore)
            _ = activeCore.ExecuteScriptAsync("window.__3radScanPasswordForm?.();");
    }

    private void InitializeNativeProfilePrivacy(CoreWebView2 core)
    {
        var profile = core.Profile;
        _webViewProfile = profile;

        // 3rad has its own encrypted password vault and encrypted visit history.
        // Do not let the embedded Chromium profile independently retain form details or credentials.
        profile.IsGeneralAutofillEnabled = false;
        profile.IsPasswordAutosaveEnabled = false;

        if (_nativeProfilePrivacyInitialized || _nativeHistoryCleanupComplete)
            return;
        _nativeProfilePrivacyInitialized = true;

        // Chromium also keeps an internal History database beside 3rad's encrypted history.
        // Kick off cleanup on the UI/COM apartment, but do not hold the first page behind it.
        // Cookies, site storage and AI sign-in sessions are intentionally untouched.
        _ = ClearNativeBrowsingHistoryAsync(profile);
    }

    private async Task ClearNativeBrowsingHistoryAsync(CoreWebView2Profile profile)
    {
        try
        {
            await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.BrowsingHistory);
            _nativeHistoryCleanupComplete = true;
        }
        catch
        {
            // Native history cleanup must not prevent the browser from opening. A later tab
            // initialization may retry if the profile was temporarily unavailable.
            _nativeProfilePrivacyInitialized = false;
        }
    }

    // Tabs whose reveal is already waiting for a frame; prevents a second reveal from racing the first.
    private readonly HashSet<BrowserTab> _revealPending = new();

    /// <summary>
    /// Shows the tab after the page has painted once. DOMContentLoaded fires before the stylesheet
    /// and theme colors apply, which is what users saw as a flash of unstyled or black content.
    /// </summary>
    private async Task RevealAfterFirstFrameAsync(BrowserTab tab, CoreWebView2 core)
    {
        if (tab.HasCompletedFirstNavigation || !_revealPending.Add(tab))
            return;
        try
        {
            await core.ExecuteScriptAsync("new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))")
                .WaitAsync(TimeSpan.FromMilliseconds(800));
        }
        catch (Exception)
        {
            // The page may be navigating away; reveal anyway so the tab is never stuck hidden.
        }
        finally
        {
            _revealPending.Remove(tab);
        }
        // One more render pass lets the browser composite the painted frame before the view is shown.
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        RevealTabAfterFirstDocument(tab);
    }

    // A hidden, already initialized WebView2 with no tab yet. The next new tab takes it.
    private WebView2CompositionControl? _spareView;
    private bool _spareReady;

    private WebView2CompositionControl? TakeSpareView()
    {
        if (_spareView is not { } view || !_spareReady)
            return null;
        _spareView = null;
        _spareReady = false;
        return view;
    }

    private async Task WarmSpareAfterDelayAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(2));
        if (Dispatcher.HasShutdownStarted || _environment is null || _spareView is not null)
            return;

        var view = new WebView2CompositionControl { Visibility = Visibility.Hidden };
        var pageColor = FindResource("PageColor") is Color themed ? themed : Color.FromRgb(0xF1, 0xF3, 0xF5);
        view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, pageColor.R, pageColor.G, pageColor.B);
        _spareView = view;
        BrowserHost.Children.Add(view);
        var initialization = view.EnsureCoreWebView2Async(_environment);
        try
        {
            await initialization.WaitAsync(TimeSpan.FromSeconds(30));
            if (_spareView == view)
                _spareReady = true;
        }
        catch (Exception ex)
        {
            // Warming is an optimization; a failure must not affect normal tab creation.
            CrashLog.Write("spare WebView2", ex);
            if (_spareView == view)
                _spareView = null;
            BrowserHost.Children.Remove(view);
            DisposeViewWhenInitialized(view, initialization);
        }
    }

    private void RevealTabAfterFirstDocument(BrowserTab tab)
    {
        if (tab.HasCompletedFirstNavigation)
            return;

        tab.HasCompletedFirstNavigation = true;
        if (_activeTab != tab || !_tabs.Contains(tab) || tab.View is null)
            return;

        tab.View.Visibility = Visibility.Visible;
        StartupMessage.Visibility = Visibility.Collapsed;
        RevealWindow();
        tab.View.Focus();
        HideOtherViewsAfterPaint(tab);
    }

    private bool _windowRevealed;

    /// <summary>Makes the window visible once, when its first page is painted (or after a fallback delay).</summary>
    private void RevealWindow()
    {
        if (_windowRevealed)
            return;
        _windowRevealed = true;
        Opacity = 1;
    }

    /// <summary>Hides the other tabs' views once the selected one has been drawn for a moment.</summary>
    private async void HideOtherViewsAfterPaint(BrowserTab tab)
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Task.Delay(60);
        if (_activeTab != tab || !_tabs.Contains(tab))
            return;
        foreach (var other in _tabs)
        {
            if (other != tab && other.View is not null)
                other.View.Visibility = Visibility.Collapsed;
        }
    }

    private void ConfigureWebView(BrowserTab tab, CoreWebView2 core)
    {
        ConfigurePageAccess(core, () => _tabs.Contains(tab), () => _ = CloseTabAsync(tab), tab);
        _ = PrepareLinkPreconnectAsync(core);
        core.Profile.DefaultDownloadFolderPath = DownloadsPath;
        core.Profile.PreferredTrackingPreventionLevel = TrackingLevel;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.UserAgent = BrandUserAgent(core.Settings.UserAgent);
        core.PermissionRequested += (_, args) =>
        {
            // Keep Chromium's normal per-site permission prompt unless the user disabled it.
            if (args.PermissionKind == CoreWebView2PermissionKind.Notifications && !_settings.SiteNotificationsEnabled)
                args.State = CoreWebView2PermissionState.Deny;
            else if (IsMediaBlockedFor(args.Uri, args.PermissionKind))
                args.State = CoreWebView2PermissionState.Deny;
        };
        core.IsDocumentPlayingAudioChanged += (_, _) => UpdateTabIndicators(tab);
        core.IsMutedChanged += (_, _) => UpdateTabIndicators(tab);
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(MediaWatchScript);
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(ClientHintsScript());
        // The setting is read when the page is created; it applies to pages opened after the change.
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(SearchPromoFilter.Script(_settings.SearchPromoFilterEnabled));

        core.Settings.IsScriptEnabled = IsScriptEnabledFor(core.Source);
        if (!_isPrivateBrowsing)
        {
            _ = core.AddScriptToExecuteOnDocumentCreatedAsync("""
                (() => {
                  if (window.top !== window || window.__3radPasswordCaptureInstalled) return;
                  window.__3radPasswordCaptureInstalled = true;
                  const visiblePassword = () => [...document.querySelectorAll('input[type="password"]:not([disabled])')]
                    .some(field => field.getClientRects().length && getComputedStyle(field).visibility !== 'hidden');
                  let lastPasswordState = null;
                  let scanScheduled = false;
                  const scanPasswordForm = () => {
                    if (scanScheduled) return;
                    scanScheduled = true;
                    requestAnimationFrame(() => {
                      scanScheduled = false;
                      const hasPassword = visiblePassword();
                      if (hasPassword === lastPasswordState) return;
                      lastPasswordState = hasPassword;
                      window.chrome?.webview?.postMessage({
                        type: 'credentialFormDetected', hasPassword
                      });
                    });
                  };
                  window.__3radScanPasswordForm = scanPasswordForm;
                  const installObserver = () => {
                    if (document.documentElement && !window.__3radPasswordObserver) {
                      window.__3radPasswordObserver = new MutationObserver(scanPasswordForm);
                      window.__3radPasswordObserver.observe(document.documentElement, {
                        childList: true, subtree: true, attributes: true,
                        attributeFilter: ['type', 'disabled', 'class', 'style']
                      });
                    }
                    scanPasswordForm();
                  };
                  if (document.readyState === 'loading')
                    document.addEventListener('DOMContentLoaded', installObserver, { once: true });
                  else installObserver();
                  document.addEventListener('focusin', scanPasswordForm, true);
                  document.addEventListener('input', scanPasswordForm, true);
                  document.addEventListener('submit', event => {
                    const form = event.target;
                    if (!(form instanceof HTMLFormElement)) return;
                    const fields = [...form.querySelectorAll('input:not([disabled]):not([type="hidden"])')]
                      .filter(field => field.getClientRects().length);
                    const password = fields.find(field => (field.type || '').toLowerCase() === 'password' && field.value);
                    if (!password) return;
                    const before = fields.filter(field =>
                      field !== password &&
                      ['text', 'email', 'tel'].includes((field.type || '').toLowerCase()) &&
                      !!(field.compareDocumentPosition(password) & Node.DOCUMENT_POSITION_FOLLOWING));
                    const username = before.find(field =>
                      /user|email|login|identifier/i.test([field.name, field.id, field.autocomplete].join(' '))) ||
                      before.at(-1);
                    window.chrome?.webview?.postMessage({
                      type: 'offerSaveCredential',
                      username: username?.value || '',
                      password: password.value
                    });
                  }, true);
                })();
                """);
        }

        // Keep the private start/settings scheme explicitly filtered; the wildcard also covers
        // normal web requests so DNT and NoScript policies are applied consistently.
        foreach (var filter in InternalPages.Filters)
            core.AddWebResourceRequestedFilter(filter, CoreWebView2WebResourceContext.All);
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
        {
            var requestUrl = args.Request.Uri;
            if (InternalPages.IsInternal(requestUrl))
            {
                args.Response = InternalPages.CreateResponse(
                    _environment!, requestUrl, new PagePalette(Theme), SearchTemplate, _extensions.FindIcon);
                return;
            }

            // Onion pages must not silently load clearnet resources: those requests would bypass
            // the Tor-only PAC rule and could expose the user's real IP to the third-party host.
            if (TorService.IsOnionUrl(tab.Url) && IsClearnetHttpResource(requestUrl))
            {
                args.Response = _environment!.CreateWebResourceResponse(
                    Stream.Null, 403, "Blocked to prevent leaving Tor", "Content-Type: text/plain; charset=utf-8");
                return;
            }

            if (_settings.DoNotTrackEnabled)
            {
                try { args.Request.Headers.SetHeader("DNT", "1"); }
                catch { /* Some Chromium-internal requests do not permit changing headers. */ }
            }

            // Client Hints only on top-level/frame documents: sub-resources are left untouched.
            if (args.ResourceContext == CoreWebView2WebResourceContext.Document)
            {
                try { args.Request.Headers.SetHeader("Sec-CH-UA", ClientHintBrandHeader()); }
                catch { /* Navigations that Chromium does not let us change keep their own hints. */ }
            }

            if (args.ResourceContext == CoreWebView2WebResourceContext.Script &&
                ShouldBlockNoScriptScript(core.Source, requestUrl))
            {
                args.Response = _environment!.CreateWebResourceResponse(
                    Stream.Null, 403, "Blocked by 3rad NoScript", "Content-Type: text/plain; charset=utf-8");
            }
        };

        core.NavigationStarting += (_, args) =>
        {
            // The 3rad search link is answered by the built-in search page, never by an outside site.
            if (InternalPages.OwnSearchDestination(args.Uri) is { } ownSearch)
            {
                args.Cancel = true;
                _ = Dispatcher.BeginInvoke(() => core.Navigate(ownSearch));
                return;
            }
            // Browser-engine pages (edge://downloads and the like) are shown as the 3rad page for the same purpose.
            if (InternalPages.BrowserEnginePageReplacement(args.Uri) is { } enginePage)
            {
                args.Cancel = true;
                _ = Dispatcher.BeginInvoke(() => core.Navigate(enginePage));
                return;
            }
            SetTabLoading(tab, true);
            if (InternalPages.IsInternal(args.Uri))
            {
                core.Settings.IsScriptEnabled = true;
                return;
            }

            // Links to other apps (tg://, mailto:, custom protocols) are not followed: the tab would wait forever.
            // Pages of installed extensions (options, popup) open in the tab like any other page.
            if (!IsPageScheme(args.Uri) && !_extensions.OwnsEnabledPage(args.Uri))
            {
                args.Cancel = true;
                HandleExternalLink(tab, core, args.Uri, args.IsUserInitiated);
                return;
            }

            if (TorService.IsOnionUrl(tab.Url) && IsClearnetHttpResource(args.Uri))
            {
                args.Cancel = true;
                SetTabLoading(tab, false);
                if (args.IsUserInitiated)
                {
                    Dispatcher.BeginInvoke(() => DialogWindow.Show(
                        this, "Ссылка покидает Tor",
                        "Переход на обычный сайт будет выполнен напрямую и раскроет ваш обычный IP. " +
                        "Скопируйте адрес и откройте его отдельно после закрытия onion-вкладки.",
                        accept: "Понятно"));
                }
                return;
            }

            core.Settings.IsScriptEnabled = IsScriptEnabledFor(args.Uri);
            if (_torAllowedNavigations.Remove((core, args.Uri)))
                return;

            if (!TorService.IsOnionUrl(args.Uri))
            {
                // A user-entered clearnet URL replaces any onion navigation still waiting for Tor.
                _torPendingNavigations.Remove(core);
                return;
            }

            args.Cancel = true;
            if (!_torRoutingActive)
            {
                // Without routing the .onion name would go out through the system DNS, so it is refused here.
                if (args.IsUserInitiated)
                    Dispatcher.BeginInvoke(() => DialogWindow.Show(
                        this, "Tor-маршрутизация выключена",
                        "Чтобы открывать .onion-адреса, включите «Маршрутизация Tor» в разделе «Tor» настроек и перезапустите 3rad.",
                        accept: "Понятно"));
                return;
            }
            _torPendingNavigations[core] = args.Uri;
            if (_torStartingViews.Add(core))
                _ = StartTorNavigationAsync(core);
        };

        core.WebMessageReceived += async (_, args) =>
        {
            if (HandleMediaReport(core, args.WebMessageAsJson))
                return;
            // Only 3rad's own pages may talk to the native browser process.
            if (InternalPages.IsSettings(args.Source))
                await HandleSettingsMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsExtensions(args.Source))
                await HandleExtensionsMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsDownloads(args.Source))
                await HandleDownloadsMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsHistory(args.Source))
                await HandleHistoryMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsStore(args.Source))
                await HandleStoreMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsFlags(args.Source))
                await HandleFlagsMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsAssistant(args.Source))
                await HandleAssistantMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsBookmarks(args.Source))
                await HandleBookmarksMessageAsync(core, args.WebMessageAsJson);
            else if (InternalPages.IsError(args.Source))
                HandleErrorMessage(core, args.WebMessageAsJson);
            else if (InternalPages.IsStart(args.Source))
                await HandleImageGenerationMessageAsync(core, args.WebMessageAsJson);
            else if (!_isPrivateBrowsing && BrowserHistoryStore.IsWebUrl(args.Source))
                await HandleWebsiteMessageAsync(core, args.Source, args.WebMessageAsJson);
        };

        
        // SourceChanged and HistoryChanged also cover navigation inside a page (pushState, #anchors),
        // which never raises NavigationCompleted.
        core.SourceChanged += (_, _) =>
        {
            // A tab that fell back to a blank page (for example after its page was discarded) keeps its address:
            // the page is loaded again instead of replacing the saved address with about:blank.
            if (core.Source == "about:blank" && BrowserHistoryStore.IsWebUrl(tab.Url))
            {
                core.Navigate(tab.Url);
                return;
            }
            var previousUrl = tab.Url;
            // The error page stands in for the failed address, so the tab keeps that address.
            tab.Url = InternalPages.IsError(core.Source) && _failedPages.TryGetValue(core, out var failed)
                ? failed.Url
                : core.Source;
            RefreshTabFavicon(tab, core.Source);
            if (!string.Equals(previousUrl, tab.Url, StringComparison.OrdinalIgnoreCase))
                tab.AddressOverride = null;
            if (BrowserHistoryStore.IsWebUrl(tab.Url) || InternalPages.IsInternal(tab.Url))
                SaveSession();
            if (!InternalPages.IsStart(core.Source))
                CancelImageRequestsFor(core);
            if (BrowserHistoryStore.IsWebUrl(core.Source) && !InternalPages.IsInternal(core.Source))
                _lastExternalUrl = core.Source;

            // Chromium leaves an extension's page for its own new tab page once the extension is gone or
            // switched off. WebView2 has no such page.
            if (tab.Url.StartsWith("chrome-search://", StringComparison.Ordinal))
                core.Navigate(InternalPages.StartUrl);
            if (_activeTab == tab)
            {
                CredentialAutofillButton.Visibility = Visibility.Collapsed;
                UpdateCurrentBookmarkButton();
                UpdateSiteInfoButton();
                if (!AddressBox.IsKeyboardFocused)
                    AddressBox.Text = tab.AddressOverride ?? InternalPages.GetAddress(tab.Url);
            }
        };
        core.HistoryChanged += (_, _) =>
        {
            if (_activeTab == tab)
                UpdateNavigationButtons();
        };
        core.DocumentTitleChanged += (_, _) => UpdateTitle(tab, core);
        core.FaviconChanged += (_, _) => _ = CaptureFaviconAsync(tab, core);
        core.ContextMenuRequested += (_, args) =>
        {
            if (args.ContextMenuTarget.Kind != CoreWebView2ContextMenuTargetKind.Image ||
                !args.ContextMenuTarget.HasSourceUri ||
                !Uri.TryCreate(args.ContextMenuTarget.SourceUri, UriKind.Absolute, out var imageUri) ||
                (imageUri.Scheme != Uri.UriSchemeHttps && imageUri.Scheme != Uri.UriSchemeHttp))
                return;

            var imageUrl = args.ContextMenuTarget.SourceUri;
            var searchItem = core.Environment.CreateContextMenuItem(
                "Поиск по картинке", null, CoreWebView2ContextMenuItemKind.Command);
            searchItem.CustomItemSelected += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                var target = "https://lens.google.com/upload?url=" + Uri.EscapeDataString(imageUrl);
                _ = CreateTabAsync(target);
            });
            args.MenuItems.Insert(0, searchItem);
        };
        core.DOMContentLoaded += (_, _) => _ = RevealAfterFirstFrameAsync(tab, core);
        // Lazy content (GitHub, arena.ai) keeps rendering after NavigationCompleted, so wait a little.
        core.NavigationCompleted += (_, _) =>
        {
            _ = CaptureTabPreviewAsync(tab, core, delayMs: 2500);
            _ = DetectPageThemeAsync(tab, core);
        };
        core.NavigationCompleted += (_, args) =>
        {
            DiagLog.End("navigation completed " + (InternalPages.IsInternal(tab.Url) ? tab.Url : "web page"));
            SetTabLoading(tab, false);
            if (args.IsSuccess)
            {
                _quietRetries.Remove(core);
                ApplySiteZoom(tab, core);
            }
            // A navigation cut short by F5, a reload or a popup the page opened is not a failure: the page on screen stays.
            if (!args.IsSuccess && IsInterruptedNavigation(core, args.WebErrorStatus, tab))
            {
                UpdateTitle(tab, core);
                return;
            }
            if (!args.IsSuccess && ShowOwnErrorPage(core, args.WebErrorStatus, tab.Url))
                return;
            UpdateTitle(tab, core);
            // A page that had crashed is back on screen once its reload completes.
            if (tab.Crashed)
            {
                tab.Crashed = false;
                if (_activeTab == tab && tab.View is not null)
                {
                    tab.View.Visibility = Visibility.Visible;
                    StartupMessage.Visibility = Visibility.Collapsed;
                }
            }
            _ = CaptureFaviconAsync(tab, core);
            core.Settings.IsScriptEnabled = IsScriptEnabledFor(core.Source);
            if (BrowserHistoryStore.IsWebUrl(core.Source) || InternalPages.IsInternal(core.Source))
                SaveSession();
            // Store only real web addresses, never internal app pages or data URLs.
            if (!_isPrivateBrowsing && BrowserHistoryStore.IsWebUrl(core.Source) &&
                !InternalPages.IsInternal(core.Source) && !_adultSiteFilter.IsAdultUrl(core.Source))
                _ = RecordVisitAsync(core.Source, core.DocumentTitle);
            // Pages restored from the back/forward cache keep the theme they were left with.
            SendTheme(core);
            // NavigationCompleted is also a fallback for error pages without DOMContentLoaded.
            // Waiting for a frame here too: revealing a view before it has painted showed a black flash.
            _ = RevealAfterFirstFrameAsync(tab, core);
        };

        core.ProcessFailed += (_, args) => OnTabProcessFailed(tab, args.ProcessFailedKind);

        tab.View!.GotFocus += (_, _) => SoftMenu.CloseOpen();

        if (!_extensionsStarted && !_isPrivateBrowsing)
        {
            _extensionsStarted = true;
            _ = StartExtensionsAsync(core.Profile);
        }
    }

    /// <summary>
    /// A navigation that was interrupted (cancelled, aborted, or unknown) while a page is already shown.
    /// Such an error is not a failed site, so the error page must not replace the page.
    /// </summary>
    private static bool IsInterruptedNavigation(CoreWebView2 core, CoreWebView2WebErrorStatus status, BrowserTab tab) =>
        // "Unknown" is what a site's own check page (a browser check or captcha) leaves behind. The site was
        // reached and is on screen, so it is not a failed connection even on the first navigation of a tab.
        status == CoreWebView2WebErrorStatus.Unknown && BrowserHistoryStore.IsWebUrl(core.Source) ||
        tab.HasCompletedFirstNavigation &&
        status is CoreWebView2WebErrorStatus.OperationCanceled or CoreWebView2WebErrorStatus.ConnectionAborted;

    /// <summary>
    /// Reacts to a process exit reported by WebView2. A renderer exit loses only that page: the tab is
    /// marked crashed and reloads when the user presses Reload or selects it again. A browser process exit
    /// affects every tab of the environment, so the user is asked to restart. Frame, GPU and utility exits
    /// are recovered by WebView2 itself.
    /// </summary>
    private void OnTabProcessFailed(BrowserTab tab, CoreWebView2ProcessFailedKind kind)
    {
        CrashLog.Write($"tab process failed: {kind}, url='{tab.Url}'", null);
        if (!_tabs.Contains(tab))
            return;

        switch (kind)
        {
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                tab.Crashed = true;
                if (_activeTab == tab && tab.View is not null)
                {
                    tab.View.Visibility = Visibility.Collapsed;
                    StartupMessage.Text = Loc.T("ui.tabCrashed");
                    StartupMessage.Visibility = Visibility.Visible;
                }
                break;
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                // Every control of this environment is affected. The control is replaced and the page loads again;
                // if that fails, the tab shows the start-up message instead.
                tab.ViewLost = true;
                if (_activeTab == tab)
                    _ = ActivateTabAsync(tab);
                break;
            default:
                break;
        }
    }

    // Rules shared by tabs and the AI panel.
    private void ConfigurePageAccess(CoreWebView2 core, Func<bool> isOpen, Action close, BrowserTab? ownerTab = null)
    {
        core.NavigationStarting += (_, args) =>
        {
            if (_adultAllowedNavigations.Remove((core, args.Uri)))
                return;

            if (!_isPrivateBrowsing && ownerTab is not null && _adultSiteFilter.IsAdultUrl(args.Uri) &&
                !_adultHostsAllowed.Contains(HostKey(args.Uri)))
            {
                args.Cancel = true;
                SetTabLoading(ownerTab, false);
                ShowAdultNotice(ownerTab, core, args.Uri);
                return;
            }

            // HTTPS-only upgrades the address; tracking parameters are removed from it. Both happen before
            // the page loads, so the tracking request is never sent. Redirects also raise NavigationStarting.
            var target = (_settings.HttpsOnlyEnabled ? GetSecureUrl(args.Uri) : null) ?? args.Uri;
            if (_settings.StripTrackingParameters && TrackingParameters.Strip(target) is { } clean)
                target = clean;
            if (target == args.Uri)
                return;

            args.Cancel = true;
            var destination = target;
            Dispatcher.BeginInvoke(() =>
            {
                if (isOpen())
                    core.Navigate(destination);
            });
        };

        core.NewWindowRequested += async (_, args) =>
        {
            args.Handled = true;
            // Pages open ad and tracker popups without a click. Each one becomes a tab with its own
            // WebView2 process, so a single page can flood the browser. Popups from a click still open.
            if (!args.IsUserInitiated)
                return;
            // The page keeps its link to the new tab: sign-in windows report back through it.
            using var deferral = args.GetDeferral();
            try
            {
                await CreateTabAsync(InternalPages.BrowserEnginePageReplacement(args.Uri) ?? args.Uri,
                    popup => args.NewWindow = popup);
            }
            catch (Exception ex)
            {
                // A popup that could not be attached (WebView2 error 0x8007139F) must not leave an error page:
                // the link still opens in a normal tab.
                CrashLog.Write("new window", ex);
                if (args.NewWindow is null)
                {
                    try { await CreateTabAsync(args.Uri); }
                    catch (Exception retry) { CrashLog.Write("new window fallback", retry); }
                }
            }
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

        core.DownloadStarting += (_, args) =>
        {
            // An extension package from the Chrome Web Store is installed by 3rad's own store path instead:
            // WebView2 cannot finish that download ("Download interrupted").
            if (TryInstallStorePackage(core, args))
                return;
            TrackDownload(args);
        };
    }

    // Addresses of recently closed tabs (Ctrl+Shift+T). Kept in memory only, never saved, never in private windows.
    private readonly List<string> _closedTabUrls = [];

    private void ReopenClosedTab()
    {
        if (_closedTabUrls.Count == 0)
            return;
        var url = _closedTabUrls[^1];
        _closedTabUrls.RemoveAt(_closedTabUrls.Count - 1);
        _ = CreateTabAsync(url);
    }

    private async Task CloseTabAsync(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
            return;
        if (!_isPrivateBrowsing && BrowserHistoryStore.IsWebUrl(tab.Url))
        {
            _closedTabUrls.Add(tab.Url);
            if (_closedTabUrls.Count > 20)
                _closedTabUrls.RemoveAt(0);
        }

        _tabs.RemoveAt(index);
        TabBar.Children.Remove(tab.Header);
        // Per-tab bookkeeping must go with the tab, or closed views and tabs stay referenced for the whole session.
        _autoReloads.Remove(tab);
        _revealPending.Remove(tab);
        if (tab.View is not null)
        {
            if (tab.View.CoreWebView2 is { } core)
            {
                _failedPages.Remove(core);
                _quietRetries.Remove(core);
                CancelImageRequestsFor(core);
                _torPendingNavigations.Remove(core);
                _torAllowedNavigations.RemoveWhere(item => ReferenceEquals(item.Core, core));
                // Pending adult-site confirmations hold the closed view; drop them with the tab.
                _adultAllowedNavigations.RemoveWhere(item => ReferenceEquals(item.Core, core));
            }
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

        SaveSession();
    }

    private void SwitchTab(int delta)
    {
        if (_tabs.Count < 2 || _activeTab is null)
            return;

        var next = (_tabs.IndexOf(_activeTab) + delta + _tabs.Count) % _tabs.Count;
        _ = ActivateTabAsync(_tabs[next]);
    }

    /// <summary>
    /// Asks the engine to trim the memory of background tabs (native WebView2 setting) and to
    /// return the active tab to normal size.
    /// </summary>
    private void ApplyMemoryTargets()
    {
        foreach (var tab in _tabs.ToArray())
        {
            if (tab.View?.CoreWebView2 is not { } core)
                continue;

            // Streams and video keep full resources in the background; they lag when throttled.
            var background = _settings.MemorySaverEnabled && BrowserFlags.IsOn(_settings, "tab-memory-target-low") &&
                             tab != _activeTab &&
                             !IsMediaTab(tab, core);
            var level = background ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
            if (core.MemoryUsageTargetLevel != level)
                core.MemoryUsageTargetLevel = level;
        }
    }

    // Suspended tabs keep their page and Back/Forward history; WebView2 resumes them when shown.
    private async Task SuspendInactiveTabsAsync()
    {
        ApplyMemoryTargets();
        if (!_settings.MemorySaverEnabled || !BrowserFlags.IsOn(_settings, "tab-auto-suspend"))
            return;

        var idleSince = DateTime.UtcNow.AddSeconds(-_settings.MemorySaverIdleSeconds);
        foreach (var tab in _tabs.ToArray())
        {
            if (tab == _activeTab || tab.LastActiveUtc > idleSince || IsMemorySaverExcluded(tab.Url))
                continue;
            // TrySuspendAsync is only valid while the view is hidden; on a visible view it throws.
            if (tab.View is not { } view || view.IsVisible ||
                view.CoreWebView2 is not { IsSuspended: false } core || IsMediaTab(tab, core))
                continue;

            try
            {
                // Returns false for tabs that are busy, for example playing audio.
                await core.TrySuspendAsync();
            }
            catch (Exception ex)
            {
                // Closing the tab during the call is expected; any other failure is kept in the log.
                if (_tabs.Contains(tab))
                    CrashLog.Write($"TrySuspendAsync failed for '{tab.Url}'", ex);
            }
        }
    }

    private static readonly Brush DarkPageOutline = CreateDarkPageOutline();

    private static Brush CreateDarkPageOutline()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xAD));
        brush.Freeze();
        return brush;
    }

    private void UpdateSelectedTabHeaders()
    {
        var outlinesOn = BrowserFlags.IsOn(_settings, "tab-accent-outline");
        foreach (var tab in _tabs)
        {
            var active = tab == _activeTab;
            tab.Header.SetResourceReference(ForegroundProperty, active ? "AppForeground" : "MutedForeground");
            if (active)
                tab.Header.SetResourceReference(BackgroundProperty, "ActiveTabBackground");
            else
                tab.Header.Background = Brushes.Transparent;

            // The active tab is outlined in the colour of its site. On dark pages the outline stays the same
            // width but uses a muted neutral grey, so a dark site's bright icon colour does not dominate.
            var outline = !outlinesOn ? null
                : tab.AccentBrush ?? (tab.PageIsDark ? DarkPageOutline : null);
            if (active && outline is { } accent)
            {
                tab.Header.BorderBrush = accent;
                tab.Header.BorderThickness = new Thickness(2.5);
            }
            else
            {
                tab.Header.SetResourceReference(BorderBrushProperty, "StrokeBrush");
                tab.Header.BorderThickness = new Thickness(1);
            }
        }
    }

    private void UpdateTitle(BrowserTab tab, CoreWebView2 core)
    {
        var previousTitle = tab.Title;
        tab.Title = InternalPages.IsStart(core.Source)
            ? BrowserTab.NewTabTitle
            : string.IsNullOrWhiteSpace(core.DocumentTitle) ? core.Source : core.DocumentTitle;
        UpdateHeader(tab);
        if (!string.Equals(previousTitle, tab.Title, StringComparison.Ordinal) &&
            (BrowserHistoryStore.IsWebUrl(core.Source) || InternalPages.IsInternal(core.Source)))
            SaveSession();
        if (_activeTab == tab)
            UpdateWindowTitle();
    }

    private static void UpdateHeader(BrowserTab tab)
    {
        tab.HeaderText.Text = tab.Title;
        tab.Header.ToolTip = tab.Title;
    }

    private void UpdateWindowTitle() => Title = _isPrivateBrowsing
        ? "3rad — Инкогнито — " + _activeTab?.Title
        : "3rad — " + _activeTab?.Title;

    // ---- Navigation ----

    private void AddressBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!AddressBox.IsKeyboardFocused)
            return;

        // Keep what the user typed for this tab, so switching tabs does not erase an unsent address.
        if (_activeTab is { } draftTab)
        {
            var typed = AddressBox.Text;
            draftTab.AddressOverride = typed == InternalPages.GetAddress(draftTab.Url) ? null : typed;
        }

        var query = AddressBox.Text.Trim();
        if (query.Length == 0 || SearchSuggestionService.LooksLikeAddress(query))
        {
            CloseAddressSuggestions();
            return;
        }

        _ = RefreshAddressSuggestionsAsync(query);
    }

    private async Task RefreshAddressSuggestionsAsync(string query)
    {
        _addressSuggestionCancellation?.Cancel();
        _addressSuggestionCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _addressSuggestionCancellation = cancellation;
        var version = Interlocked.Increment(ref _addressSuggestionVersion);

        try
        {
            await Task.Delay(150, cancellation.Token);
            var history = await Task.Run(() => _historyStore.Search(query, limit: 12), cancellation.Token);
            if (version != Volatile.Read(ref _addressSuggestionVersion) ||
                !AddressBox.IsKeyboardFocused ||
                !AddressBox.Text.Trim().Equals(query, StringComparison.Ordinal))
                return;

            var local = history
                .Where(entry => BrowserHistoryStore.IsWebUrl(entry.Url))
                .Select(entry =>
                {
                    var uri = new Uri(entry.Url);
                    var title = string.IsNullOrWhiteSpace(entry.Title) ? uri.Host : entry.Title;
                    return new SearchSuggestion(title, uri.Host + " · История", "history", entry.Url,
                        _faviconStore.GetDataUrl(entry.Url));
                })
                .Take(7)
                .ToList();

            ShowAddressSuggestions(local);
            if (_isPrivateBrowsing)
                return; // Never send private-window keystrokes to an external suggestion provider.
            var remote = await SearchSuggestionService.GetRemoteAsync(query, _settings.SearchEngine, cancellation.Token);
            if (version != Volatile.Read(ref _addressSuggestionVersion) ||
                !AddressBox.IsKeyboardFocused ||
                !AddressBox.Text.Trim().Equals(query, StringComparison.Ordinal))
                return;

            var combined = local.Concat(remote)
                .GroupBy(item => item.Kind == "history" ? item.Value : item.Text,
                    StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Take(10)
                .ToArray();
            ShowAddressSuggestions(combined);
        }
        catch (OperationCanceledException) { }
        catch
        {
            // Search suggestions are optional and must never interrupt address entry.
        }
    }

    private void ShowAddressSuggestions(IEnumerable<SearchSuggestion> suggestions)
    {
        var items = suggestions.ToArray();
        AddressSuggestionsList.ItemsSource = items;
        AddressSuggestionsList.SelectedIndex = -1;
        AddressSuggestionsPopup.IsOpen = items.Length > 0;
    }

    private void CloseAddressSuggestions()
    {
        AddressSuggestionsPopup.IsOpen = false;
        AddressSuggestionsList.SelectedIndex = -1;
        _addressSuggestionCancellation?.Cancel();
    }

    private void AddressSuggestionsList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (AddressSuggestionsList.SelectedItem is SearchSuggestion suggestion)
            NavigateFromSuggestion(suggestion);
    }

    private void NavigateFromSuggestion(SearchSuggestion suggestion)
    {
        CloseAddressSuggestions();
        var destination = suggestion.Kind == "history" && BrowserHistoryStore.IsWebUrl(suggestion.Value)
            ? suggestion.Value
            : ResolveAddress(suggestion.Text);

        if (_activeTab is { } tab)
            NavigateTab(tab, destination);
        else
            _pendingStartupNavigation = destination;
    }

    private void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (AddressSuggestionsPopup.IsOpen && e.Key is Key.Down or Key.Up)
        {
            e.Handled = true;
            var count = AddressSuggestionsList.Items.Count;
            if (count > 0)
            {
                var current = AddressSuggestionsList.SelectedIndex;
                if (current < 0)
                    AddressSuggestionsList.SelectedIndex = e.Key == Key.Down ? 0 : count - 1;
                else
                    AddressSuggestionsList.SelectedIndex = (current + (e.Key == Key.Down ? 1 : -1) + count) % count;
                AddressSuggestionsList.ScrollIntoView(AddressSuggestionsList.SelectedItem);
            }
            return;
        }

        if (e.Key == Key.Escape && AddressSuggestionsPopup.IsOpen)
        {
            e.Handled = true;
            CloseAddressSuggestions();
            return;
        }

        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        if (AddressSuggestionsPopup.IsOpen && AddressSuggestionsList.SelectedItem is SearchSuggestion selected)
        {
            NavigateFromSuggestion(selected);
            return;
        }

        var value = AddressBox.Text.Trim();
        if (value.Length == 0)
            return;

        CloseAddressSuggestions();
        var destination = ResolveAddress(value);
        if (_activeTab is not { } tab)
        {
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
        var defaultScheme = value.Contains(".onion", StringComparison.OrdinalIgnoreCase) ? "http://" : "https://";
        if (looksLikeAddress &&
            Uri.TryCreate(defaultScheme + value, UriKind.Absolute, out var probableUrl) &&
            Uri.CheckHostName(probableUrl.Host) != UriHostNameType.Unknown)
            return probableUrl.AbsoluteUri;

        return SearchEngines.BuildUrl(_settings.SearchEngine, Theme, value);
    }

    /// <summary>
    /// This computer itself. A local program (for example a local router on port 4000) speaks plain HTTP and never
    /// leaves the machine, so HTTPS-only does not upgrade these addresses. Browsers make the same exception.
    /// </summary>
    internal static bool IsLoopbackHost(string host)
    {
        var name = host.Trim('[', ']');
        return name.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
               name == "::1" ||
               System.Net.IPAddress.TryParse(name, out var address) && System.Net.IPAddress.IsLoopback(address);
    }

    private static string? GetSecureUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp ||
            uri.Host.EndsWith(".onion", StringComparison.OrdinalIgnoreCase) || IsLoopbackHost(uri.Host))
            return null;

        var builder = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps };
        if (uri.IsDefaultPort)
            builder.Port = -1;
        return builder.Uri.AbsoluteUri;
    }


    // Hosts the user chose to continue on, for this app session. Such a site is not asked about again.
    private readonly HashSet<string> _adultHostsAllowed = new(StringComparer.OrdinalIgnoreCase);
    // Hosts with a notice on screen. Navigations to them are blocked silently meanwhile.
    private readonly HashSet<string> _adultHostsPending = new(StringComparer.OrdinalIgnoreCase);
    private PendingAdultNotice? _adultNotice;

    private sealed record PendingAdultNotice(BrowserTab Tab, CoreWebView2 Core, string Url, string Host);

    private static string HostKey(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.IdnHost.TrimEnd('.').ToLowerInvariant() : url;

    private void ShowAdultNotice(BrowserTab tab, CoreWebView2 core, string url)
    {
        var host = HostKey(url);
        // One navigation can raise several events (redirects, frames). Ask once per host.
        if (!_tabs.Contains(tab) || !_adultHostsPending.Add(host))
            return;

        _adultNotice = new PendingAdultNotice(tab, core, url, host);
        AdultNoticeText.Text = "Сайт " + host + " внесён в список сайтов 18+. Открыть его в инкогнито или продолжить здесь?";
        AdultNoticeBar.Visibility = Visibility.Visible;
    }

    private void HideAdultNotice()
    {
        if (_adultNotice is { } notice)
            _adultHostsPending.Remove(notice.Host);
        _adultNotice = null;
        AdultNoticeBar.Visibility = Visibility.Collapsed;
    }

    private void AdultNoticePrivate_Click(object sender, RoutedEventArgs e)
    {
        if (_adultNotice is not { } notice)
            return;
        HideAdultNotice();
        var privateWindow = new MainWindow(privateBrowsing: true, privateStartUrl: notice.Url);
        privateWindow.Show();
        privateWindow.Activate();
    }

    private void AdultNoticeContinue_Click(object sender, RoutedEventArgs e)
    {
        if (_adultNotice is not { } notice)
            return;
        HideAdultNotice();
        _adultHostsAllowed.Add(notice.Host);
        if (_tabs.Contains(notice.Tab) && notice.Tab.View?.CoreWebView2 is { } core)
            core.Navigate(notice.Url);
    }

    private void AdultNoticeClose_Click(object sender, RoutedEventArgs e) => HideAdultNotice();

    private async Task RecordVisitAsync(string url, string title)
    {
        try
        {
            await Task.Run(() => _historyStore.RecordVisit(url, title));
            if (Dispatcher.HasShutdownStarted)
                return;
            // Rebuilding the 500-item history state on every page load was the main background load.
            // It is only needed when a history or new-tab page is open.
            if (!_tabs.Any(tab => tab.View?.CoreWebView2 is { } open &&
                                  (InternalPages.IsHistory(open.Source) || InternalPages.IsStart(open.Source))))
                return;

            var states = await Task.Run(() => (
                History: BuildHistoryState(),
                TopSites: _isPrivateBrowsing
                    ? Array.Empty<BrowserTopSite>()
                    : _historyStore.GetTopSites(50, _adultSiteFilter.IsAdultUrl)));

            if (Dispatcher.HasShutdownStarted)
                return;

            await Dispatcher.InvokeAsync(() =>
            {
                foreach (var tab in _tabs)
                {
                    if (tab.View?.CoreWebView2 is not { } core)
                        continue;
                    if (InternalPages.IsHistory(core.Source))
                        core.PostWebMessageAsJson(states.History);
                    else if (InternalPages.IsStart(core.Source))
                        PostTopSites(core, states.TopSites);
                }
            });
        }
        catch
        {
            // History is best-effort; slow or locked storage must not delay page navigation.
        }
    }

    private async Task SendTopSitesAsync(CoreWebView2 core)
    {
        if (!InternalPages.IsStart(core.Source))
            return;

        try
        {
            var sites = await Task.Run(() => _isPrivateBrowsing
                ? Array.Empty<BrowserTopSite>()
                : _historyStore.GetTopSites(50, _adultSiteFilter.IsAdultUrl));

            if (Dispatcher.HasShutdownStarted || !InternalPages.IsStart(core.Source))
                return;
            PostTopSites(core, sites);
        }
        catch
        {
            // A missing history database should not prevent the new-tab page from loading.
        }
    }

    /// <summary>Saves a new name and/or picture for a start-page tile. "keep" leaves the picture, "reset" removes it.</summary>
    private async Task EditTopSiteAsync(CoreWebView2 core, JsonElement root)
    {
        var domain = root.TryGetProperty("domain", out var domainElement) ? domainElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(domain) || domain.Length > 253)
            return;
        var key = domain.Trim().ToLowerInvariant();

        var title = root.TryGetProperty("title", out var titleElement) ? titleElement.GetString()?.Trim() : null;
        if (title is { Length: > 60 })
            title = title[..60];
        var iconChoice = root.TryGetProperty("iconDataUrl", out var iconElement) ? iconElement.GetString() : "keep";

        var existing = _settings.TopSiteOverrides.TryGetValue(key, out var current)
            ? current
            : new TopSiteOverride(null, null);
        string? icon = iconChoice switch
        {
            "reset" => null,
            "keep" or null => existing.IconDataUrl,
            _ when iconChoice?.StartsWith("data:image/png;base64,", StringComparison.Ordinal) == true && iconChoice.Length <= 200_000 => iconChoice,
            _ => existing.IconDataUrl
        };
        var newTitle = string.IsNullOrWhiteSpace(title) ? null : title;

        if (newTitle is null && icon is null)
            _settings.TopSiteOverrides.Remove(key);
        else
            _settings.TopSiteOverrides[key] = new TopSiteOverride(newTitle, icon);

        if (!_isPrivateBrowsing)
            _settings.Save(SettingsPath);
        await SendTopSitesAsync(core);
    }

    /// <summary>Starts Windows' touch keyboard without flooding the shell when focus changes.</summary>
    private static void OpenTouchKeyboard()
    {
        lock (TouchKeyboardLaunchLock)
        {
            var now = DateTime.UtcNow;
            if (now - _lastTouchKeyboardLaunchUtc < TouchKeyboardLaunchCooldown)
                return;

            _lastTouchKeyboardLaunchUtc = now;
            try
            {
                var tabTip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Common Files", "microsoft shared", "ink", "TabTip.exe");
                if (File.Exists(tabTip))
                    Process.Start(new ProcessStartInfo(tabTip) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                CrashLog.Write("touch keyboard", ex);
            }
        }
    }

    private static BrowserTopSite? CustomTopSiteEntry(CustomTopSite item)
    {
        if (!Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
            return null;
        var domain = uri.Host.ToLowerInvariant();
        var title = string.IsNullOrWhiteSpace(item.Title) ? domain : item.Title.Trim();
        return new BrowserTopSite(uri.AbsoluteUri, title, domain, 0);
    }

    private void PostTopSites(CoreWebView2 core, IReadOnlyList<BrowserTopSite> sites)
    {
        var hidden = new HashSet<string>(_settings.HiddenTopSites ?? [], StringComparer.OrdinalIgnoreCase);
        var order = (_settings.TopSitesOrder ?? [])
            .Select((domain, index) => new { Domain = domain, Index = index })
            .GroupBy(item => item.Domain, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Index, StringComparer.OrdinalIgnoreCase);
        // Tiles the user added come after history tiles unless the user reordered them.
        var custom = (_settings.CustomTopSites ?? [])
            .Select(item => CustomTopSiteEntry(item))
            .Where(item => item is not null)
            .Select(item => item!)
            .Where(item => !sites.Any(site => site.Domain.Equals(item.Domain, StringComparison.OrdinalIgnoreCase)));
        var visible = sites.Concat(custom)
            .Where(item => !hidden.Contains(item.Domain))
            .OrderBy(item => order.TryGetValue(item.Domain, out var index) ? index : int.MaxValue)
            .ThenByDescending(item => item.Visits)
            .Take(12)
            .Select(item =>
            {
                _settings.TopSiteOverrides.TryGetValue(item.Domain.ToLowerInvariant(), out var edit);
                return item with
                {
                    Title = string.IsNullOrWhiteSpace(edit?.Title) ? item.Title : edit!.Title!,
                    IconDataUrl = edit?.IconDataUrl ?? _faviconStore.GetDataUrl(item.Url)
                };
            })
            .ToArray();
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "topSites", items = visible }, JsonSerializerOptions.Web));
    }

    private async Task CleanupPrivateProfileAsync()
    {
        if (_privateProfilePath is null)
            return;

        foreach (var tab in _tabs)
        {
            try { tab.View?.Dispose(); } catch { }
        }

        // WebView2 releases the profile directory after its controllers shut down.
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (Directory.Exists(_privateProfilePath))
                    Directory.Delete(_privateProfilePath, recursive: true);
                return;
            }
            catch (IOException) { await Task.Delay(300); }
            catch (UnauthorizedAccessException) { await Task.Delay(300); }
        }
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

    // ---- Sound, microphone and camera indicators ----

    // Wraps getUserMedia in the top page and reports live microphone/camera tracks to the host.
    // Tracks are only counted as active while they are live, so a stopped call clears the icon.
    private const string MediaWatchScript = """
        (() => {
          if (window.top !== window || window.__3radMediaWatch) return;
          window.__3radMediaWatch = true;
          const md = navigator.mediaDevices;
          if (!md || typeof md.getUserMedia !== 'function') return;
          const streams = new Set();
          let last = '';
          let timer = 0;
          const report = () => {
            let audio = false, video = false;
            for (const s of streams) for (const t of s.getTracks()) {
              if (t.readyState !== 'live') continue;
              if (t.kind === 'audio') audio = true; else video = true;
            }
            const key = audio + '|' + video;
            if (key === last) return;
            last = key;
            try { window.chrome.webview.postMessage({ type: '3rad-media', audio: audio, video: video }); } catch (e) {}
          };
          const original = md.getUserMedia.bind(md);
          md.getUserMedia = async (constraints) => {
            const stream = await original(constraints);
            streams.add(stream);
            if (!timer) timer = setInterval(() => {
              for (const s of streams) if (s.getTracks().every(t => t.readyState !== 'live')) streams.delete(s);
              report();
            }, 1000);
            report();
            return stream;
          };
          window.__3radStopMedia = (kind) => {
            for (const s of streams) for (const t of s.getTracks()) if (kind === 'all' || t.kind === kind) t.stop();
            report();
          };
        })();
        """;

    private readonly HashSet<string> _blockedMedia = new();

    private static string MediaBlockKey(string host, CoreWebView2PermissionKind kind) =>
        host.ToLowerInvariant() + "|" + (kind == CoreWebView2PermissionKind.Camera ? "camera" : "microphone");

    private bool IsMediaBlockedFor(string uri, CoreWebView2PermissionKind kind)
    {
        if (kind is not (CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Camera))
            return false;
        return Uri.TryCreate(uri, UriKind.Absolute, out var parsed) &&
               _blockedMedia.Contains(MediaBlockKey(parsed.IdnHost, kind));
    }

    /// <returns>True when the message was a 3rad media report and has been handled.</returns>
    private bool HandleMediaReport(CoreWebView2 core, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("type", out var type) || type.GetString() != "3rad-media")
                return false;

            var tab = _tabs.FirstOrDefault(item => item.View?.CoreWebView2 == core);
            if (tab is null)
                return true;
            tab.MicActive = doc.RootElement.TryGetProperty("audio", out var audio) && audio.GetBoolean();
            tab.CamActive = doc.RootElement.TryGetProperty("video", out var video) && video.GetBoolean();
            UpdateTabIndicators(tab);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private void UpdateTabIndicators(BrowserTab tab)
    {
        var core = tab.View?.CoreWebView2;
        if (tab.AudioButton is not { } audio)
            return;

        var muted = core?.IsMuted ?? false;
        var playing = core?.IsDocumentPlayingAudio ?? false;
        FadeIndicator(audio, muted || playing);
        audio.Content = muted ? "\uE74F" : "\uE767";
        audio.ToolTip = muted ? "Звук выключен — нажмите, чтобы включить" : "Вкладка воспроизводит звук — нажмите, чтобы выключить";
        if (tab.MicIcon is { } mic)
            FadeIndicator(mic, tab.MicActive);
        if (tab.CamIcon is { } cam)
            FadeIndicator(cam, tab.CamActive);
    }

    private readonly HashSet<UIElement> _fadingOutIndicators = new();

    /// <summary>
    /// Shows an indicator with a short fade-in, and hides it with a slow fade-out (about 1.4 s),
    /// so a sound that stops does not make the icon blink off.
    /// </summary>
    private void FadeIndicator(UIElement element, bool visible)
    {
        if (visible)
        {
            _fadingOutIndicators.Remove(element);
            if (element.Visibility == Visibility.Visible && element.Opacity >= 1)
                return;
            if (element.Visibility != Visibility.Visible)
            {
                element.Visibility = Visibility.Visible;
                element.Opacity = 0;
            }
            element.BeginAnimation(UIElement.OpacityProperty,
                new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(250)));
            return;
        }

        if (element.Visibility != Visibility.Visible || !_fadingOutIndicators.Add(element))
            return;
        var fade = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(1400));
        fade.Completed += (_, _) =>
        {
            // A replaced animation does not raise Completed, so only a real fade-out reaches this point.
            _fadingOutIndicators.Remove(element);
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1;
            element.Visibility = Visibility.Collapsed;
        };
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void ToggleTabMute(BrowserTab tab)
    {
        if (tab.View?.CoreWebView2 is not { } core)
            return;
        core.IsMuted = !core.IsMuted;
        UpdateTabIndicators(tab);
    }

    private void SiteInfoSound_Click(object sender, RoutedEventArgs e)
    {
        SiteInfoPopup.IsOpen = false;
        if (_siteInfoCore is not { } core)
            return;
        core.IsMuted = !core.IsMuted;
    }

    private void SiteInfoMic_Click(object sender, RoutedEventArgs e) =>
        ToggleSiteMedia(CoreWebView2PermissionKind.Microphone, "audio");

    private void SiteInfoCam_Click(object sender, RoutedEventArgs e) =>
        ToggleSiteMedia(CoreWebView2PermissionKind.Camera, "video");

    /// <summary>Blocks or unblocks the camera/microphone for the current site for this session.
    /// Blocking also stops streams that are already running on the page.</summary>
    private void ToggleSiteMedia(CoreWebView2PermissionKind kind, string trackKind)
    {
        SiteInfoPopup.IsOpen = false;
        if (_siteInfoCore is not { } core || _siteInfoUri is not { } uri)
            return;

        var device = kind == CoreWebView2PermissionKind.Camera ? "Камера" : "Микрофон";
        var key = MediaBlockKey(uri.IdnHost, kind);
        if (_blockedMedia.Remove(key))
        {
            ShowNotice(device + ": снова спрашивать при запросе сайта");
            return;
        }

        _blockedMedia.Add(key);
        _ = core.ExecuteScriptAsync("window.__3radStopMedia && window.__3radStopMedia('" + trackKind + "')");
        ShowNotice(device + ": заблокирован для этого сайта до закрытия браузера");
    }

    // ---- Tab order, pinning and icons ----

    /// <summary>A single web link from the drag data (text from a browser tab, a copied address, a link).</summary>
    private static bool TryGetDroppedUrl(IDataObject data, out string url)
    {
        url = string.Empty;
        if (!data.GetDataPresent(DataFormats.UnicodeText) || data.GetData(DataFormats.UnicodeText) is not string text)
            return false;
        var candidate = text.Trim();
        if (candidate.Length == 0 || candidate.Contains('\n') || candidate.Contains('\r'))
            return false;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return false;
        url = uri.AbsoluteUri;
        return true;
    }

    /// <summary>Dropping a link on the tab bar opens it in a new tab.</summary>
    private void TabBar_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = TryGetDroppedUrl(e.Data, out _) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void TabBar_Drop(object sender, DragEventArgs e)
    {
        // Formats of the dropped data, so a dragged browser tab can be told apart from a plain link.
        CrashLog.Info("tab bar drop formats: " + string.Join(", ", e.Data.GetFormats()));
        if (TryGetDroppedUrl(e.Data, out var url))
            _ = CreateTabAsync(url);
        e.Handled = true;
    }

    /// <summary>Dropping a link on the page area replaces the address of the current tab.</summary>
    private void BrowserHost_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = TryGetDroppedUrl(e.Data, out _) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void BrowserHost_Drop(object sender, DragEventArgs e)
    {
        if (!TryGetDroppedUrl(e.Data, out var url))
            return;
        if (_activeTab?.View?.CoreWebView2 is { } core)
            core.Navigate(url);
        else
            _ = CreateTabAsync(url);
        e.Handled = true;
    }

    // ---- In-app tab drag: a copy of the tab follows the pointer and a gap shows where it will land. ----

    private sealed class TabDrag
    {
        public required BrowserTab Tab { get; init; }
        public required Button Header { get; init; }
        public required Border Gap { get; init; }
        public required FrameworkElement Ghost { get; init; }
        /// <summary>Transparent layer over the whole window that carries the ghost. It takes no part in the layout.</summary>
        public Canvas? Overlay { get; init; }
        public required Point GrabOffset { get; init; }
        public required MouseEventHandler Move { get; init; }
        public required MouseButtonEventHandler Up { get; init; }
        public int Target { get; set; }
        /// <summary>
        /// Where each other tab sat when the drag began (its centre in tab-bar coordinates). Fixed for the whole drag,
        /// so the drop place depends only on the pointer, not on the gap that moves through the bar.
        /// </summary>
        public List<(FrameworkElement Item, double Center)> Slots { get; } = new();
        /// <summary>The last pointer position over the tab bar; the drop position is computed from it on release.</summary>
        public Point LastBar { get; set; }
        /// <summary>Where the ghost should be; it eases towards this point every frame.</summary>
        public Point GhostAt { get; set; }
        public EventHandler? Smooth { get; set; }
        /// <summary>Ends the drag as soon as the mouse button is seen released, even if no release event arrives.</summary>
        public DispatcherTimer? Poll { get; set; }
        public bool Detached { get; set; }
        /// <summary>Re-computes the gap when the tab strip scrolls, since no mouse move arrives for a wheel scroll.</summary>
        public ScrollChangedEventHandler? Scrolled { get; set; }
        public Point LastScreen { get; set; }
        public Popup? Preview { get; set; }
    }

    private TabDrag? _tabDrag;
    private DateTime _suppressTabClickUntilUtc = DateTime.MinValue;

    private void BeginTabDrag(BrowserTab tab, Button header, Point pointer)
    {
        DiagLog.Event("tab drag begin: " + tab.Url);
        var origin = header.TranslatePoint(new Point(0, 0), RootLayout);
        // The ghost is a picture of the header taken now: the header is collapsed below, and a live
        // VisualBrush of a collapsed element would draw nothing.
        // The ghost is a plate with the tab's title, drawn from theme colours. It does not depend on a snapshot,
        // so it is always visible while the tab is carried.
        var ghost = new Border
        {
            IsHitTestVisible = false,
            Opacity = 0.92,
            Width = Math.Max(120, header.ActualWidth),
            Height = Math.Max(30, header.ActualHeight),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 0, 12, 0),
            Background = (Brush)FindResource("AddressBackground"),
            BorderBrush = (Brush)FindResource("StrokeBrush"),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = tab.HeaderText.Text,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource("AppForeground")
            }
        };
        // The overlay spans every row and column of the window, so the ghost's position is in window
        // coordinates. A Canvas reports no size to the Grid: moving the ghost no longer resizes the top rows,
        // which was what pushed the whole top bar down while dragging.
        var overlay = new Canvas { IsHitTestVisible = false, Background = Brushes.Transparent };
        Grid.SetRowSpan(overlay, Math.Max(1, RootLayout.RowDefinitions.Count));
        Grid.SetColumnSpan(overlay, Math.Max(1, RootLayout.ColumnDefinitions.Count));
        Panel.SetZIndex(overlay, 1000);
        overlay.Children.Add(ghost);
        Canvas.SetLeft(ghost, origin.X);
        Canvas.SetTop(ghost, origin.Y);
        // The place where the tab will land: a soft fill with no border, so it does not flash when it moves.
        var gap = new Border
        {
            Width = header.ActualWidth,
            Height = header.ActualHeight,
            Margin = header.Margin,
            CornerRadius = new CornerRadius(10),
            Background = (Brush)FindResource("HoverBackground")
        };
        // Where each other tab is now. Taken before the header is collapsed and before the gap is placed.
        var slots = TabBar.Children.OfType<FrameworkElement>()
            .Where(child => child != header)
            .Select(child => (Item: child, Center: child.TransformToAncestor(TabBar).Transform(new Point(0, 0)).X + child.ActualWidth / 2))
            .ToList();
        var startIndex = TabBar.Children.IndexOf(header);

        MouseEventHandler move = (_, e) => UpdateTabDrag(e);
        MouseButtonEventHandler up = (_, _) => EndTabDrag(commit: true);
        var drag = new TabDrag
        {
            Tab = tab,
            Header = header,
            Gap = gap,
            Ghost = ghost,
            Overlay = overlay,
            GrabOffset = new Point(pointer.X - origin.X, pointer.Y - origin.Y),
            Move = move,
            Up = up
        };
        drag.Slots.AddRange(slots);
        drag.Target = startIndex;
        drag.GhostAt = new Point(origin.X, origin.Y);
        drag.Smooth = (_, _) => SmoothGhost(drag);
        CompositionTarget.Rendering += drag.Smooth;
        _tabDrag = drag;
        // A release over the title bar is often swallowed by the window frame, so the button state is checked
        // while the tab is carried. Without this the drop waited for the next click.
        drag.Poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        drag.Poll.Tick += (_, _) =>
        {
            if (_tabDrag == drag && Mouse.LeftButton == MouseButtonState.Released)
                EndTabDrag(commit: true);
        };
        drag.Poll.Start();
        drag.Scrolled = (_, _) => RefreshTabDragFromMouse();
        TabScroller.ScrollChanged += drag.Scrolled;
        RootLayout.Children.Add(overlay);
        // The gap takes the header's place in the bar; the header itself is hidden while it is carried.
        TabBar.Children.Insert(TabBar.Children.IndexOf(header), gap);
        header.Visibility = Visibility.Collapsed;
        RootLayout.PreviewMouseMove += move;
        RootLayout.PreviewMouseLeftButtonUp += up;
        UpdateTabDrag(pointer, RootLayout.TranslatePoint(pointer, TabBar));
    }

    private void UpdateTabDrag(MouseEventArgs e) => UpdateTabDrag(e.GetPosition(RootLayout), e.GetPosition(TabBar));

    private void RefreshTabDragFromMouse()
    {
        if (_tabDrag is null)
            return;
        UpdateTabDrag(Mouse.GetPosition(RootLayout), Mouse.GetPosition(TabBar));
    }

    private void UpdateTabDrag(Point pointerRoot, Point pointerBar)
    {
        var drag = _tabDrag;
        if (drag is null)
            return;
        drag.LastScreen = RootLayout.PointToScreen(pointerRoot);
        // A tab leaves the window only when the pointer is well outside it. Small excursions (the frame, the
        // edge of the screen, a fast flick) must not detach it, otherwise the tab closes and jumps back.
        const double detachMargin = 40;
        var outside = pointerRoot.X < -detachMargin || pointerRoot.Y < -detachMargin ||
                      pointerRoot.X > RootLayout.ActualWidth + detachMargin ||
                      pointerRoot.Y > RootLayout.ActualHeight + detachMargin;
        if (outside)
        {
            if (!drag.Detached)
                BeginDetachedTabDrag(drag);
            UpdateDetachedTabDrag(drag, pointerRoot);
            return;
        }
        if (drag.Detached)
            ReattachTabDrag(drag);
        drag.LastBar = pointerBar;
        drag.GhostAt = new Point(pointerRoot.X - drag.GrabOffset.X, pointerRoot.Y - drag.GrabOffset.Y);

        var target = DropTarget(drag, pointerBar);
        // The gap moves only when the place really changes, and only then the bar is re-laid out.
        if (target == drag.Target && drag.Gap.Parent == TabBar)
            return;
        drag.Target = target;

        var others = TabBar.Children.OfType<FrameworkElement>()
            .Where(child => child != drag.Gap && child != drag.Header)
            .ToList();
        TabBar.Children.Remove(drag.Gap);
        var position = target < others.Count ? TabBar.Children.IndexOf(others[target]) : TabBar.Children.Count;
        TabBar.Children.Insert(position, drag.Gap);
    }

    /// <summary>Eases the ghost towards the pointer each frame, so it glides instead of jumping.</summary>
    private static void SmoothGhost(TabDrag drag)
    {
        if (drag.Detached)
            return;
        var x = Canvas.GetLeft(drag.Ghost);
        var y = Canvas.GetTop(drag.Ghost);
        if (double.IsNaN(x) || double.IsNaN(y))
        {
            x = drag.GhostAt.X;
            y = drag.GhostAt.Y;
        }
        var dx = drag.GhostAt.X - x;
        var dy = drag.GhostAt.Y - y;
        if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5)
        {
            x = drag.GhostAt.X;
            y = drag.GhostAt.Y;
        }
        else
        {
            x += dx * 0.35;
            y += dy * 0.35;
        }
        Canvas.SetLeft(drag.Ghost, x);
        Canvas.SetTop(drag.Ghost, y);
    }

    /// <summary>Where the dragged tab goes, counted among the other tabs. Pinned tabs stay in the pinned block.</summary>
    private int DropTarget(TabDrag drag, Point pointerBar)
    {
        var pinnedCount = _tabs.Count(item => item.IsPinned && item != drag.Tab);
        var target = drag.Slots.Count(slot => pointerBar.X > slot.Center);
        return drag.Tab.IsPinned
            ? Math.Clamp(target, 0, pinnedCount)
            : Math.Clamp(target, pinnedCount, drag.Slots.Count);
    }

    /// <summary>A picture of the element as it is drawn now, or null when it has no size yet.</summary>
    private static ImageSource? CaptureSnapshot(FrameworkElement element)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return null;
        var dpi = VisualTreeHelper.GetDpi(element);
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(element);
        bitmap.Freeze();
        return bitmap;
    }

    private void EndTabDrag(bool commit)
    {
        DiagLog.Event("tab drag end: commit=" + commit);
        var drag = _tabDrag;
        if (drag is null)
            return;
        _tabDrag = null;
        drag.Poll?.Stop();
        if (drag.Smooth is not null)
            CompositionTarget.Rendering -= drag.Smooth;
        if (drag.Scrolled is not null)
            TabScroller.ScrollChanged -= drag.Scrolled;
        if (commit && drag.Detached && ContainsScreenPoint(drag.LastScreen))
            ReattachTabDrag(drag);
        if (commit && !drag.Detached && _tabs.Contains(drag.Tab))
        {
            drag.Target = DropTarget(drag, Mouse.GetPosition(TabBar));
            DiagLog.Event($"tab drag drop: target={drag.Target}");
        }
        _suppressTabClickUntilUtc = DateTime.UtcNow.AddMilliseconds(300);
        RootLayout.PreviewMouseMove -= drag.Move;
        RootLayout.PreviewMouseLeftButtonUp -= drag.Up;
        if (drag.Overlay is not null)
            RootLayout.Children.Remove(drag.Overlay);
        TabBar.Children.Remove(drag.Gap);
        drag.Header.Visibility = Visibility.Visible;
        if (drag.Preview is not null)
            drag.Preview.IsOpen = false;
        if (drag.Detached)
        {
            if (commit)
                DropDetachedTab(drag);
            return;
        }
        if (commit && _tabs.Contains(drag.Tab))
            MoveTab(drag.Tab, drag.Target);
    }

    // ---- Tabs moved between windows: while the pointer is outside this window the tab follows as a label. ----
    // Releasing it over another 3rad window moves it there; releasing over the desktop opens it in a new window.
    // No OLE drag loop is used: that loop froze the window chrome.

    private void BeginDetachedTabDrag(TabDrag drag)
    {
        drag.Detached = true;
        drag.Ghost.Visibility = Visibility.Collapsed;
        TabBar.Children.Remove(drag.Gap);
        drag.Preview = new Popup
        {
            AllowsTransparency = true,
            Placement = PlacementMode.Relative,
            PlacementTarget = RootLayout,
            IsHitTestVisible = false,
            StaysOpen = true,
            Child = new Border
            {
                Background = (Brush)FindResource("ToolbarBackground"),
                BorderBrush = (Brush)FindResource("ActionBrush"),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 7, 12, 7),
                Opacity = 0.85,
                Child = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(drag.Tab.Title) ? drag.Tab.Url : drag.Tab.Title,
                    MaxWidth = 240,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = (Brush)FindResource("AppForeground"),
                },
            },
        };
        drag.Preview.IsOpen = true;
    }

    private void UpdateDetachedTabDrag(TabDrag drag, Point pointerRoot)
    {
        if (drag.Preview is null)
            return;
        drag.Preview.HorizontalOffset = pointerRoot.X + 14;
        drag.Preview.VerticalOffset = pointerRoot.Y + 10;
    }

    private void ReattachTabDrag(TabDrag drag)
    {
        drag.Detached = false;
        drag.Ghost.Visibility = Visibility.Visible;
        if (drag.Preview is not null)
            drag.Preview.IsOpen = false;
        drag.Preview = null;
    }

    private bool ContainsScreenPoint(Point screen)
    {
        var origin = RootLayout.PointToScreen(new Point(0, 0));
        var end = RootLayout.PointToScreen(new Point(RootLayout.ActualWidth, RootLayout.ActualHeight));
        return screen.X >= origin.X && screen.X <= end.X && screen.Y >= origin.Y && screen.Y <= end.Y;
    }

    private void DropDetachedTab(TabDrag drag)
    {
        var tab = drag.Tab;
        if (!_tabs.Contains(tab))
            return;
        var source = tab.View?.CoreWebView2?.Source;
        var url = string.IsNullOrEmpty(source) ? tab.Url : source;
        if (!BrowserHistoryStore.IsWebUrl(url))
            return;

        var screen = drag.LastScreen;
        // Released over this window: nothing to move, the tab stays where it is.
        if (ContainsScreenPoint(screen))
            return;
        // Other 3rad windows of the same kind (normal or private); a private tab never lands in a normal window.
        var target = Application.Current.Windows.OfType<MainWindow>()
            .FirstOrDefault(window => !ReferenceEquals(window, this) && window.IsVisible &&
                                      window._isPrivateBrowsing == _isPrivateBrowsing &&
                                      window.ContainsScreenPoint(screen));
        if (target is not null)
        {
            target.Activate();
            var toolbarTop = target.ToolbarBorder.PointToScreen(new Point(0, 0)).Y;
            if (screen.Y < toolbarTop)
                _ = target.ReceiveTabAsync(url, target.TabBar.PointFromScreen(screen));
            else if (target._activeTab?.View?.CoreWebView2 is { } core)
                core.Navigate(url);
            else
                _ = target.CreateTabAsync(url);
        }
        else
        {
            // Released over the desktop or another program: the tab opens in a window of its own.
            new MainWindow(privateBrowsing: _isPrivateBrowsing, privateStartUrl: url).Show();
        }
        _ = CloseTabAsync(tab);
    }

    /// <summary>Opens a tab moved from another window at the place where it was dropped on the tab bar.</summary>
    private async Task ReceiveTabAsync(string url, Point pointerBar)
    {
        var before = _tabs.Count;
        await CreateTabAsync(url);
        if (_tabs.Count != before + 1)
            return;
        var created = _tabs[^1];

        var target = 0;
        foreach (var child in TabBar.Children.OfType<FrameworkElement>().Where(child => child != created.Header))
        {
            var left = child.TransformToAncestor(TabBar).Transform(new Point(0, 0)).X;
            if (pointerBar.X > left + child.ActualWidth / 2)
                target++;
        }
        MoveTab(created, target);
    }


    /// <summary>Moves a tab to a position in the list (after the tab is removed from its old place).
    /// Pinned tabs stay in the pinned block at the start; the others stay after it.</summary>
    private void MoveTab(BrowserTab tab, int targetAfterRemoval)
    {
        var fromIndex = _tabs.IndexOf(tab);
        if (fromIndex < 0)
            return;
        _tabs.RemoveAt(fromIndex);
        var pinnedCount = _tabs.Count(item => item.IsPinned);
        var target = tab.IsPinned
            ? Math.Clamp(targetAfterRemoval, 0, pinnedCount)
            : Math.Clamp(targetAfterRemoval, pinnedCount, _tabs.Count);
        _tabs.Insert(target, tab);
        TabBar.Children.Remove(tab.Header);
        TabBar.Children.Insert(target, tab.Header);
        SaveSession();
    }

    private void SetTabPinned(BrowserTab tab, bool pinned)
    {
        if (tab.IsPinned == pinned || !_tabs.Contains(tab))
            return;
        tab.IsPinned = pinned;
        ApplyTabLayout(tab);
        // Pinned tabs go to the end of the pinned block; unpinned ones to the start of the rest.
        MoveTab(tab, _tabs.Count(item => item.IsPinned && item != tab));
        SavePinnedTabs();
    }

    private static void ApplyTabLayout(BrowserTab tab)
    {
        var pinned = tab.IsPinned;
        tab.Header.Width = pinned ? 40 : 180;
        tab.Header.Padding = pinned ? new Thickness(0) : new Thickness(10, 0, 3, 0);
        tab.Header.HorizontalContentAlignment = pinned ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        tab.HeaderText.Visibility = pinned ? Visibility.Collapsed : Visibility.Visible;
        if (tab.CloseButton is { } close)
            close.Visibility = pinned ? Visibility.Collapsed : Visibility.Visible;
    }

    private string ChromiumFullVersion => _environment?.BrowserVersionString ?? "0.0.0.0";

    private string ChromiumMajorVersion => ChromiumFullVersion.Split('.')[0];

    /// <summary>Sec-CH-UA: 3rad is the product, Chromium is kept as the engine base (as Chrome does).</summary>
    private string ClientHintBrandHeader() =>
        $"\"3rad\";v=\"1\", \"Chromium\";v=\"{ChromiumMajorVersion}\", \"Not?A_Brand\";v=\"99\"";

    /// <summary>Makes navigator.userAgentData report the same brands as the Sec-CH-UA header.</summary>
    private string ClientHintsScript() => """
        (() => {
          const real = navigator.userAgentData;
          if (!real) return;
          const brands = [{brand:'3rad',version:'1'},{brand:'Chromium',version:'__MAJOR__'},{brand:'Not?A_Brand',version:'99'}];
          const fullBrands = [{brand:'3rad',version:'1.0'},{brand:'Chromium',version:'__FULL__'},{brand:'Not?A_Brand',version:'99.0.0.0'}];
          const fake = {
            get brands() { return brands; },
            get mobile() { return real.mobile; },
            get platform() { return real.platform; },
            getHighEntropyValues(hints) {
              return real.getHighEntropyValues(hints).then(values => {
                const out = { ...values };
                if ('brands' in out) out.brands = brands;
                if ('fullVersionList' in out) out.fullVersionList = fullBrands;
                return out;
              });
            },
            toJSON() { return { brands, mobile: real.mobile, platform: real.platform }; }
          };
          Object.defineProperty(navigator, 'userAgentData', { get: () => fake, configurable: true });
        })();
        """.Replace("__MAJOR__", ChromiumMajorVersion).Replace("__FULL__", ChromiumFullVersion);

    /// <summary>
    /// Keeps the standard Chrome-compatible user agent (so sites work) but names the browser 3rad
    /// instead of Microsoft Edge.
    /// </summary>
    internal static string BrandUserAgent(string userAgent)
    {
        const string product = "3rad/1.0";
        if (string.IsNullOrWhiteSpace(userAgent))
            return product;
        var branded = System.Text.RegularExpressions.Regex.Replace(userAgent, @"\sEdg(A|iOS)?/[\d.]+", " " + product);
        return branded.Contains(product, StringComparison.Ordinal) ? branded : branded + " " + product;
    }

    private void SavePinnedTabs()
    {
        if (_isPrivateBrowsing)
            return;
        var urls = _tabs.Where(item => item.IsPinned).Select(item => item.Url).ToList();
        if (urls.SequenceEqual(_settings.PinnedTabUrls, StringComparer.OrdinalIgnoreCase))
            return;
        _settings.PinnedTabUrls = urls;
        _settings.Save(SettingsPath);
    }

    /// <summary>Shows the site's saved icon, or a globe (a home icon for the start page) when there is none.</summary>
    private void RefreshTabFavicon(BrowserTab tab, string? pageUrl)
    {
        if (tab.FaviconImage is null || tab.FallbackIcon is null)
            return;
        var path = string.IsNullOrEmpty(pageUrl) ? null : _faviconStore.GetFilePath(pageUrl);
        var image = path is null ? null : LoadFaviconImage(path);
        tab.AccentBrush = path is null || image is null || !BrowserFlags.IsOn(_settings, "tab-accent-outline")
            ? null
            : TabAccent.FromFile(path);
        UpdateSelectedTabHeaders();
        tab.FaviconImage.Source = image;
        tab.FaviconImage.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        tab.FallbackIcon.Visibility = image is null ? Visibility.Visible : Visibility.Collapsed;
        tab.FallbackIcon.Text = InternalPages.IsInternal(pageUrl) ? "\uE80F" : "\uE774";
        if (tab == _activeTab)
            UpdateSiteInfoButton();
    }

    private static BitmapImage? LoadFaviconImage(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 32;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex)
        {
            // The file may still be being written; the fallback icon is shown instead.
            CrashLog.Write("tab favicon", ex);
            return null;
        }
    }

    // ---- Default browser offer ----

    private bool _defaultBarFading;

    private void RefreshDefaultBrowserBar()
    {
        var isDefault = DefaultBrowserService.IsDefaultBrowser();
        if (isDefault && DefaultBrowserBar.Visibility == Visibility.Visible)
        {
            FadeOutDefaultBrowserBar();
            return;
        }

        var show = !_isPrivateBrowsing && !_settings.DefaultBrowserPromptDismissed && !isDefault;
        if (show && DefaultBrowserBar.Visibility != Visibility.Visible)
        {
            DefaultBrowserBar.BeginAnimation(UIElement.OpacityProperty, null);
            DefaultBrowserBar.Opacity = 1;
        }
        if (!show)
            DefaultBrowserBar.Visibility = Visibility.Collapsed;
        else
            DefaultBrowserBar.Visibility = Visibility.Visible;
    }

    /// <summary>After the user makes 3rad the default: confirm for a few seconds, then fade out gently.</summary>
    private async void FadeOutDefaultBrowserBar()
    {
        if (_defaultBarFading)
            return;
        _defaultBarFading = true;
        DefaultBrowserHint.Text = "Готово: 3rad теперь открывает ссылки по умолчанию.";
        DefaultBrowserHint.Visibility = Visibility.Visible;
        await Task.Delay(TimeSpan.FromSeconds(4));
        var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(1200));
        fade.Completed += (_, _) =>
        {
            DefaultBrowserBar.BeginAnimation(UIElement.OpacityProperty, null);
            DefaultBrowserBar.Visibility = Visibility.Collapsed;
            _defaultBarFading = false;
        };
        DefaultBrowserBar.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>Opens a link that another launch sent to this window, then brings the window forward.</summary>
    private async Task OpenExternalLinkAsync(string url)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(url) && BrowserHistoryStore.IsWebUrl(url))
            {
                await _environmentTask.WaitAsync(TimeSpan.FromSeconds(45));
                await CreateTabAsync(url);
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write("external link", ex);
        }

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void DefaultBrowserMake_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                ShowNotice("Не удалось определить путь к 3rad");
                return;
            }
            DefaultBrowserService.Register(exe);
            DefaultBrowserService.OpenDefaultAppsSettings();
            DefaultBrowserHint.Text = "В открывшихся настройках Windows выберите 3rad для HTTP и HTTPS.";
            DefaultBrowserHint.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            CrashLog.Write("default browser register", ex);
            ShowNotice("Не удалось открыть настройки браузера по умолчанию");
        }
    }

    private void DefaultBrowserClose_Click(object sender, RoutedEventArgs e)
    {
        DefaultBrowserBar.Visibility = Visibility.Collapsed;
        if (_isPrivateBrowsing)
            return;
        _settings.DefaultBrowserPromptDismissed = true;
        _settings.Save(SettingsPath);
    }

    // ---- Tab context menu and hover preview ----

    private BrowserTab? _previewTab;
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer _previewCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    private void StartTabPreviewHover(BrowserTab tab, Button header)
    {
        if (!BrowserFlags.IsOn(_settings, "tab-hover-preview"))
            return;

        // Moving across a small gap or child control must not flash the preview closed and open again.
        _previewCloseTimer.Stop();
        if (ReferenceEquals(_previewTab, tab) &&
            (_previewTimer.IsEnabled || (TabPreviewPopup.IsOpen && ReferenceEquals(TabPreviewPopup.PlacementTarget, header))))
            return;

        _previewTab = tab;
        _previewTimer.Stop();
        _previewTimer.Tick -= PreviewTimer_Tick;
        _previewTimer.Tick += PreviewTimer_Tick;
        _previewTimer.Tag = header;
        _previewTimer.Start();
    }

    private void StopTabPreviewHover(BrowserTab tab)
    {
        // A delayed MouseLeave from the previous tab must not close the next tab's preview.
        if (!ReferenceEquals(_previewTab, tab))
            return;

        _previewTimer.Stop();
        _previewCloseTimer.Stop();
        _previewCloseTimer.Tick -= PreviewCloseTimer_Tick;
        _previewCloseTimer.Tick += PreviewCloseTimer_Tick;
        _previewCloseTimer.Start();
    }

    private void PreviewCloseTimer_Tick(object? sender, EventArgs e)
    {
        _previewCloseTimer.Stop();
        _previewCloseTimer.Tick -= PreviewCloseTimer_Tick;
        if (_previewTab is { } tab && tab.Header.IsMouseOver)
            return;

        _previewTab = null;
        TabPreviewPopup.IsOpen = false;
    }

    private void PreviewTimer_Tick(object? sender, EventArgs e)
    {
        _previewTimer.Stop();
        if (_previewTab is not { } tab || !_tabs.Contains(tab) ||
            _previewTimer.Tag is not Button header || !header.IsMouseOver)
            return;

        TabPreviewImage.Source = tab.Preview;
        TabPreviewImage.Visibility = tab.Preview is null ? Visibility.Collapsed : Visibility.Visible;
        TabPreviewTitle.Text = tab.HeaderText.Text;
        TabPreviewUrl.Text = InternalPages.GetAddress(tab.Url);
        TabPreviewPopup.PlacementTarget = header;
        TabPreviewPopup.IsOpen = true;
    }

    /// <summary>Grabs a small thumbnail of the active page once it has painted; shown on hover later.</summary>
    private async Task CaptureTabPreviewAsync(BrowserTab tab, CoreWebView2 core, int delayMs)
    {
        try
        {
            if (delayMs > 0)
                await Task.Delay(delayMs);
            if ((delayMs > 0 && _activeTab != tab) || !_tabs.Contains(tab) || tab.View?.CoreWebView2 != core ||
                InternalPages.IsInternal(core.Source))
                return;

            using var stream = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 240;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            tab.Preview = image;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // The tab was closed, its view was released, or its browser process crashed while the capture was pending.
            // Nothing to show; the page is recovered when the tab is selected.
        }
        catch (Exception ex)
        {
            // A preview is cosmetic; a failed capture must never disturb browsing.
            CrashLog.Write("tab preview", ex);
        }
    }

    /// <summary>
    /// Reads the page background so dark sites do not get a bright outline from their icon.
    /// Unknown backgrounds are treated as light (the icon colour is used).
    /// </summary>
    private async Task DetectPageThemeAsync(BrowserTab tab, CoreWebView2 core)
    {
        try
        {
            var json = await core.ExecuteScriptAsync("""
                (() => {
                  const read = el => el ? getComputedStyle(el).backgroundColor : '';
                  let c = read(document.body);
                  if (!c || /transparent|rgba\(\s*0\s*,\s*0\s*,\s*0\s*,\s*0\s*\)/.test(c)) c = read(document.documentElement);
                  const m = c.match(/[\d.]+/g);
                  if (!m || m.length < 3 || (m.length > 3 && Number(m[3]) === 0)) return 'unknown';
                  const luminance = 0.2126 * Number(m[0]) + 0.7152 * Number(m[1]) + 0.0722 * Number(m[2]);
                  return luminance < 110 ? 'dark' : 'light';
                })()
                """);
            var result = JsonSerializer.Deserialize<string>(json);
            tab.PageIsDark = result == "dark";
            UpdateSelectedTabHeaders();
        }
        catch (Exception ex)
        {
            CrashLog.Write("page theme", ex);
        }
    }

    /// <summary>Right-click menu of a tab: larger rows with icons, grouped by purpose.</summary>
    // Outline icons for the tab menu (24-unit grid, stroked). Vector paths draw the same on every install.
    private const string MenuIconPin = "M12 17v5 M5 9l7-7 7 7 M8 9v5l-3 3h14l-3-3V9";
    private const string MenuIconUnpin = "M12 17v5 M5 9l7-7 7 7 M8 9v5l-3 3h14l-3-3V9 M3 3l18 18";
    private const string MenuIconRefresh = "M20 12a8 8 0 1 1-2.3-5.6 M20 4v5h-5";
    private const string MenuIconCopy = "M9 9h11v11H9z M5 15V5h10";
    private const string MenuIconPip = "M3 5h18v14H3z M12 12h6v4h-6z";
    private const string MenuIconWindow = "M14 4h6v6 M20 4l-8 8 M18 14v6H4V6h6";
    private const string MenuIconPrint = "M7 9V3h10v6 M6 18H4v-8h16v8h-2 M7 14h10v7H7z";
    private const string MenuIconCode = "M8 8l-4 4 4 4 M16 8l4 4-4 4 M14 5l-4 14";
    private const string MenuIconClose = "M6 6l12 12 M18 6L6 18";
    private const string MenuIconCloseOthers = "M4 6h9 M4 12h9 M4 18h9 M16 9l4 3-4 3";
    private const string MenuIconPrivate = "M4 14a8 8 0 0 1 16 0 M3 14h18 M8 18v2 M16 18v2";

    private ContextMenu BuildTabMenu(BrowserTab tab)
    {
        var menu = new ContextMenu
        {
            Background = (Brush)FindResource("PageBackground"),
            BorderBrush = (Brush)FindResource("StrokeBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            HasDropShadow = true,
            FontSize = 15,
            MinWidth = 300,
        };
        var iconBrush = (Brush)FindResource("MutedForeground");

        // A header row with the page's name, so the menu is clearly about this tab.
        var title = string.IsNullOrWhiteSpace(tab.Title) ? InternalPages.GetAddress(tab.Url) : tab.Title;
        menu.Items.Add(new MenuItem
        {
            Header = new TextBlock
            {
                Text = title,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 280,
            },
            IsEnabled = false,
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 4),
        });

        void Add(string header, Action action, string outline, bool enabled = true)
        {
            var item = new MenuItem
            {
                Header = header,
                IsEnabled = enabled,
                Height = 44,
                Padding = new Thickness(4, 0, 22, 0),
                Icon = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse(outline),
                    Stroke = iconBrush,
                    StrokeThickness = 1.6,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Width = 18,
                    Height = 18,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        void Group() => menu.Items.Add(new Separator { Margin = new Thickness(10, 6, 10, 6) });
        CoreWebView2? Core() => tab.View?.CoreWebView2;
        var isWeb = BrowserHistoryStore.IsWebUrl(tab.Url);

        Add(tab.IsPinned ? "Открепить вкладку" : "Закрепить вкладку", () => SetTabPinned(tab, !tab.IsPinned),
            tab.IsPinned ? MenuIconUnpin : MenuIconPin);
        Group();
        Add("Обновить", () => Core()?.Reload(), MenuIconRefresh, Core() is not null);
        Add("Дублировать вкладку", () => _ = CreateTabAsync(tab.Url), MenuIconCopy, isWeb);
        Add("Картинка в картинке", () => _ = EnterPictureInPictureAsync(tab), MenuIconPip, Core() is not null && isWeb);
        Group();
        Add("Открыть в новом окне", () => new MainWindow(privateBrowsing: false, privateStartUrl: tab.Url).Show(), MenuIconWindow, isWeb);
        Add("Открыть в окне инкогнито", () => new MainWindow(privateBrowsing: true, privateStartUrl: tab.Url).Show(), MenuIconPrivate, isWeb);
        Add("Копировать адрес", () => Clipboard.SetText(tab.Url), MenuIconCopy, isWeb);
        Add("Печать или PDF…", () => PrintPage(Core()), MenuIconPrint, isWeb && Core() is not null);
        Add("Исходный код (DevTools)", () => Core()?.OpenDevToolsWindow(), MenuIconCode, Core() is not null && isWeb);
        Group();
        Add("Закрыть вкладку", () => _ = CloseTabAsync(tab), MenuIconClose);
        Add("Закрыть остальные", () =>
        {
            foreach (var other in _tabs.Where(item => item != tab).ToArray())
                _ = CloseTabAsync(other);
        }, MenuIconCloseOthers, _tabs.Count > 1);
        var rightOfTab = _tabs.Skip(_tabs.IndexOf(tab) + 1).Where(item => !item.IsPinned).ToArray();
        Add("Закрыть вкладки справа", () =>
        {
            foreach (var other in rightOfTab)
                _ = CloseTabAsync(other);
        }, MenuIconClose, rightOfTab.Length > 0);
        return menu;
    }

    private async Task EnterPictureInPictureAsync(BrowserTab tab)
    {
        if (tab.View?.CoreWebView2 is not { } core)
            return;
        // Picks the video that is playing, or the first one. Sites may refuse without a user gesture.
        const string script = """
            (async () => {
              const videos = [...document.querySelectorAll('video')];
              const video = videos.find(v => !v.paused && !v.ended) || videos[0];
              if (!video || !document.pictureInPictureEnabled || video.disablePictureInPicture) return false;
              try { await video.requestPictureInPicture(); return true; } catch { return false; }
            })()
            """;
        var result = await core.ExecuteScriptAsync(script);
        if (result != "true")
            ShowNotice("На этой странице нет видео для картинки в картинке");
    }

    private static readonly SolidColorBrush InsecureBrush = CreateFrozenBrush(0xD9, 0x30, 0x25);

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>Lock in the address bar: closed for HTTPS, red and open for HTTP, search icon for app pages.</summary>
    private void UpdateSiteInfoButton()
    {
        UpdateReloadSpinner();
        var source = _activeTab?.View?.CoreWebView2?.Source ?? _activeTab?.Url ?? string.Empty;
        if (_activeTab is null || InternalPages.IsInternal(source) ||
            !Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            SiteInfoButton.Content = SiteInfoContent(null, SearchIconPath, (Brush)FindResource("MutedForeground"));
            SiteInfoButton.Foreground = (Brush)FindResource("MutedForeground");
            SiteInfoButton.ToolTip = "Поиск или адрес";
            SiteInfoButton.IsEnabled = false;
            return;
        }

        SiteInfoButton.IsEnabled = true;
        // The site's own icon is shown when it is known; the lock stays in the tooltip and the popup.
        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            SiteInfoButton.Content = SiteInfoContent(source, LockIconPath, (Brush)FindResource("AppForeground"));
            SiteInfoButton.Foreground = (Brush)FindResource("AppForeground");
            SiteInfoButton.ToolTip = "Соединение защищено (HTTPS)";
        }
        else
        {
            SiteInfoButton.Content = SiteInfoContent(source, LockIconPath, InsecureBrush);
            SiteInfoButton.Foreground = InsecureBrush;
            SiteInfoButton.ToolTip = "Соединение не защищено (HTTP)";
        }
    }

    // Vector outlines instead of font glyphs: they draw the same on every Windows install.
    private const string SearchIconPath = "M6.5,11.5 A4.5,4.5 0 1 0 6.5,2.5 A4.5,4.5 0 1 0 6.5,11.5 Z M10,10 L14.5,14.5";
    private const string LockIconPath = "M4,7 H12 V14 H4 Z M6,7 V5 A2,2 0 0 1 10,5 V7";
    private const string OpenLockIconPath = "M4,7 H12 V14 H4 Z M6,7 V5 A2,2 0 0 1 10,5";

    /// <summary>The site icon, or a vector outline (search for start pages, lock for sites) when there is none.</summary>
    private object SiteInfoContent(string? pageUrl, string outline, Brush brush)
    {
        var path = string.IsNullOrEmpty(pageUrl) ? null : _faviconStore.GetFilePath(pageUrl);
        var image = path is null ? null : LoadFaviconImage(path);
        if (image is not null)
            return new Image { Source = image, Width = 16, Height = 16, Stretch = Stretch.Uniform };
        return new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(outline),
            Stroke = brush,
            StrokeThickness = 1.4,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
    }

    private CoreWebView2? _siteInfoCore;
    private Uri? _siteInfoUri;

    private async void SiteInfoButton_Click(object sender, RoutedEventArgs e)
    {
        if (SiteInfoPopup.IsOpen)
        {
            SiteInfoPopup.IsOpen = false;
            return;
        }

        var core = _activeTab?.View?.CoreWebView2;
        if (core is null || !Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
            return;

        _siteInfoCore = core;
        _siteInfoUri = uri;
        var secure = uri.Scheme == Uri.UriSchemeHttps;
        SiteInfoHost.Text = uri.IdnHost;
        SiteInfoConnection.Text = secure
            ? "Подключение защищено (HTTPS): данные передаются в зашифрованном виде."
            : "Подключение не защищено (HTTP): пароли и cookies могут быть перехвачены в сети.";
        SiteInfoConnection.Foreground = secure ? (Brush)FindResource("MutedForeground") : InsecureBrush;
        SiteInfoLock.Data = Geometry.Parse(secure ? LockIconPath : OpenLockIconPath);
        SiteInfoLock.Stroke = secure ? (Brush)FindResource("MutedForeground") : InsecureBrush;
        SiteInfoUpgradeButton.Visibility = secure ? Visibility.Collapsed : Visibility.Visible;
        // A tick means "on": sound playing, microphone and camera allowed.
        SiteInfoSoundButton.Content = BuildToggleRow("Звук сайта", !core.IsMuted);
        SiteInfoMicButton.Content = BuildToggleRow("Микрофон",
            !_blockedMedia.Contains(MediaBlockKey(uri.IdnHost, CoreWebView2PermissionKind.Microphone)));
        SiteInfoCamButton.Content = BuildToggleRow("Камера",
            !_blockedMedia.Contains(MediaBlockKey(uri.IdnHost, CoreWebView2PermissionKind.Camera)));
        SiteInfoCookies.Text = "Считаю cookies…";
        SiteInfoCookieListScroll.Visibility = Visibility.Collapsed;
        SiteInfoPopup.IsOpen = true;

        var cookies = await core.CookieManager.GetCookiesAsync(string.Empty);
        if (_siteInfoCore != core)
            return;
        var own = cookies.Where(cookie => CookieBelongsTo(cookie.Domain, uri.IdnHost)).ToList();
        var third = cookies.Where(cookie => !CookieBelongsTo(cookie.Domain, uri.IdnHost)).ToList();
        var trackers = third.Count(cookie => IsKnownTracker(cookie.Domain));
        SiteInfoCookies.Text = own.Count + third.Count == 0
            ? "Cookies нет."
            : $"Cookies сайта: {own.Count}. Сторонних: {third.Count}, из них трекеров: {trackers}.";
        // Third-party cookies, trackers first. Names and domains only: cookie values are never shown.
        SiteInfoCookieRows.Children.Clear();
        var rows = third
            .OrderByDescending(cookie => IsKnownTracker(cookie.Domain))
            .Take(80)
            .ToList();
        foreach (var cookie in rows)
            SiteInfoCookieRows.Children.Add(BuildCookieRow(core, cookie));
        SiteInfoCookieListScroll.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>One third-party cookie with its own delete button; deleting removes only this cookie.</summary>
    private UIElement BuildCookieRow(CoreWebView2 core, CoreWebView2Cookie cookie)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock
        {
            Text = (IsKnownTracker(cookie.Domain) ? "трекер" : "сторонний") + " · " +
                   cookie.Domain.TrimStart('.') + " · " + cookie.Name,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("MutedForeground")
        };
        var delete = new Button
        {
            Content = "×",
            Width = 28,
            Height = 28,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(0),
            ToolTip = "Удалить эту cookie",
            Style = (Style)FindResource("SoftButton")
        };
        delete.Click += (_, _) =>
        {
            core.CookieManager.DeleteCookie(cookie);
            grid.Visibility = Visibility.Collapsed;
        };
        Grid.SetColumn(delete, 1);
        grid.Children.Add(label);
        grid.Children.Add(delete);
        return grid;
    }

    private static readonly string[] KnownTrackerDomains =
    [
        "google-analytics.com", "googletagmanager.com", "doubleclick.net", "facebook.net", "hotjar.com",
        "mixpanel.com", "criteo.com", "scorecardresearch.com", "adnxs.com", "taboola.com", "outbrain.com",
    ];

    /// <summary>A short list of well-known analytics and advertising domains. Not a complete tracker database.</summary>
    private static bool IsKnownTracker(string cookieDomain)
    {
        var domain = cookieDomain.TrimStart('.').ToLowerInvariant();
        return KnownTrackerDomains.Any(tracker =>
            domain == tracker || domain.EndsWith("." + tracker, StringComparison.Ordinal));
    }

    /// <summary>A setting row with a check box: a tick when it is on, an empty box when it is off.</summary>
    private object BuildToggleRow(string label, bool on)
    {
        var box = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1.6),
            BorderBrush = (Brush)FindResource("MutedForeground"),
            Background = on ? (Brush)FindResource("ActionBrush") : Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (on)
        {
            box.Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M4,9.5 L7.5,13 L14,5.5"),
                Stroke = (Brush)FindResource("PageBackground"),
                StrokeThickness = 2,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = 18,
                Height = 18,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                box,
                new TextBlock { Text = label, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }

    // ---- Reload button: turns while the active tab loads, including after F5 ----

    private readonly RotateTransform _reloadIconRotation = new();
    private bool _reloadSpinning;

    private object BuildReloadIcon() => new TextBlock
    {
        Text = "\uE72C",
        FontFamily = (FontFamily)FindResource("IconFont"),
        FontSize = 15,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        RenderTransformOrigin = new Point(0.5, 0.5),
        RenderTransform = _reloadIconRotation,
    };

    private void SetTabLoading(BrowserTab tab, bool loading)
    {
        tab.IsLoading = loading;
        if (ReferenceEquals(_activeTab, tab))
            UpdateReloadSpinner();
    }

    private void UpdateReloadSpinner()
    {
        var loading = _activeTab?.IsLoading == true;
        // A reload during a spin keeps the same turn going: the state does not change, so nothing restarts.
        if (loading == _reloadSpinning)
            return;
        _reloadSpinning = loading;
        if (loading)
        {
            _reloadIconRotation.BeginAnimation(RotateTransform.AngleProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9))
                {
                    RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                });
        }
        else
        {
            _reloadIconRotation.BeginAnimation(RotateTransform.AngleProperty, null);
            _reloadIconRotation.Angle = 0;
        }
    }
    private static bool CookieBelongsTo(string cookieDomain, string host)
    {
        var domain = cookieDomain.TrimStart('.').ToLowerInvariant();
        var site = host.ToLowerInvariant();
        return site == domain || site.EndsWith("." + domain, StringComparison.Ordinal);
    }

    private async void SiteInfoClearCookies_Click(object sender, RoutedEventArgs e)
    {
        SiteInfoPopup.IsOpen = false;
        if (_siteInfoCore is not { } core || _siteInfoUri is not { } uri)
            return;

        var manager = core.CookieManager;
        var removed = 0;
        foreach (var cookie in await manager.GetCookiesAsync(string.Empty))
        {
            if (!CookieBelongsTo(cookie.Domain, uri.IdnHost))
                continue;
            manager.DeleteCookie(cookie);
            removed++;
        }
        core.Reload();
        ShowNotice("Удалено cookies: " + removed);
    }

    private void SiteInfoUpgrade_Click(object sender, RoutedEventArgs e)
    {
        SiteInfoPopup.IsOpen = false;
        if (_siteInfoCore is not { } core || _siteInfoUri is not { } uri)
            return;
        var secure = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 };
        core.Navigate(secure.Uri.ToString());
    }

    private void SiteInfoPrivacy_Click(object sender, RoutedEventArgs e)
    {
        SiteInfoPopup.IsOpen = false;
        _ = OpenSettingsAsync("#privacy");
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
        await OpenInternalPageAsync(InternalPages.DownloadsUrl);
    }

    private Task OpenHistoryAsync() => OpenInternalPageAsync(InternalPages.HistoryUrl);

    private void TrackDownload(CoreWebView2DownloadStartingEventArgs args)
    {
        var path = GetDownloadPath(args.ResultFilePath);
        if (_settings.AskWhereToSaveDownloads)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Сохранить загрузку",
                FileName = Path.GetFileName(args.ResultFilePath),
                InitialDirectory = DownloadsPath,
                AddExtension = true,
                OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true)
            {
                args.Cancel = true;
                args.Handled = true;
                return;
            }
            path = dialog.FileName;
        }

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
            if (_isPrivateBrowsing ||
                (!File.Exists(DownloadsHistoryPath) && !File.Exists(DownloadsHistoryPath + ".enc")))
                return;
            var history = EncryptedJsonStore.LoadOrMigrate(
                DownloadsHistoryPath, static () => new List<DownloadHistoryEntry>());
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
        if (_isPrivateBrowsing)
            return;
        try
        {
            var history = _downloadItems
                .Take(150)
                .Select(item => item.ToHistory())
                .ToArray();
            EncryptedJsonStore.Save(DownloadsHistoryPath, history);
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
        downloadsPath = DownloadsPath,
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
            iconDataUrl = string.IsNullOrEmpty(item.SourceUri) ? null : _faviconStore.GetDataUrl(item.SourceUri),
            startedAt = item.StartedAt.ToString("dd.MM.yyyy HH:mm"),
            startedUtc = item.StartedUtc.ToString("o"),
            canOpen = item.CanOpen,
            canReveal = item.CanReveal,
            canCancel = item.CanCancel,
            canResume = item.CanResume,
            canDeleteFile = item.CanDeleteFile,
            fileDeleted = item.FileDeleted,
            previewDataUrl = GetDownloadPreview(item)
        })
    }, JsonSerializerOptions.Web);

    // Thumbnails for downloaded images, read once per file version and kept in memory.
    private readonly Dictionary<string, string> _downloadPreviewCache = new(StringComparer.OrdinalIgnoreCase);
    private const long MaxPreviewBytes = 3 * 1024 * 1024;
    private static readonly HashSet<string> PreviewExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };

    private string? GetDownloadPreview(BrowserDownloadItem item)
    {
        if (!item.CanOpen || !PreviewExtensions.Contains(Path.GetExtension(item.FilePath)))
            return null;
        try
        {
            var info = new FileInfo(item.FilePath);
            if (info.Length > MaxPreviewBytes)
                return null;
            var key = $"{item.FilePath}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
            if (_downloadPreviewCache.TryGetValue(key, out var cached))
                return cached;
            var mime = Path.GetExtension(item.FilePath).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".bmp" => "image/bmp",
                _ => "image/png"
            };
            var url = $"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(item.FilePath))}";
            _downloadPreviewCache[key] = url;
            return url;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private void SendDownloadsState()
    {
        if (_downloadsFlyout is { IsOpen: true })
            RebuildDownloadsFlyout();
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
            case "remove":
                // Removes only the list entry. The file on disk is kept.
                if (item.CanCancel)
                    item.Cancel();
                _downloadItems.RemoveAt(index);
                SaveDownloadHistory();
                SendDownloadsState();
                return;
            case "deleteFile":
                // Removes only the file. The entry stays and shows that the file was deleted.
                if (item.CanDeleteFile)
                {
                    try
                    {
                        File.Delete(item.FilePath);
                        item.MarkFileDeleted();
                    }
                    catch (IOException ex)
                    {
                        CrashLog.Write("download file delete", ex);
                        DialogWindow.Show(this, "Файл не удалён",
                            "Файл занят другой программой или недоступен.\n\n" + ex.Message, accept: "Понятно");
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        CrashLog.Write("download file delete", ex);
                        DialogWindow.Show(this, "Файл не удалён",
                            "Нет доступа к файлу.\n\n" + ex.Message, accept: "Понятно");
                    }
                }
                break;
            case "open" when item.CanOpen:
                OpenDownloadFile(item);
                break;
            case "reveal":
                RevealDownloadFile(item);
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
        items = _historyStore.Search(query, limit: 500).Select(entry => new
        {
            entry.Url,
            entry.Title,
            entry.LastVisitedUtc,
            entry.VisitCount,
            iconDataUrl = _faviconStore.GetDataUrl(entry.Url)
        })
    }, JsonSerializerOptions.Web);

    private async Task SendHistoryStateAsync(string? query = null)
    {
        var json = await Task.Run(() => BuildHistoryState(query));
        if (Dispatcher.HasShutdownStarted)
            return;

        foreach (var tab in _tabs)
        {
            if (tab.View?.CoreWebView2 is { } core && InternalPages.IsHistory(core.Source))
                core.PostWebMessageAsJson(json);
        }
    }

    private async Task PostHistoryStateAsync(CoreWebView2 core, string? query = null)
    {
        var json = await Task.Run(() => BuildHistoryState(query));
        if (Dispatcher.HasShutdownStarted || !InternalPages.IsHistory(core.Source))
            return;

        core.PostWebMessageAsJson(json);
    }

    private async Task HandleHistoryMessageAsync(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
        switch (type)
        {
            case "ready":
                await PostHistoryStateAsync(core);
                break;
            case "search":
                var query = root.TryGetProperty("query", out var queryElement) ? queryElement.GetString() : null;
                await PostHistoryStateAsync(core, query);
                break;
            case "clear":
                await Task.Run(() => _historyStore.Clear());
                await SendHistoryStateAsync();
                break;
            case "clearData":
                await ClearBrowsingDataAsync(root);
                break;
            case "open":
                var url = root.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;
                if (url is not null && BrowserHistoryStore.IsWebUrl(url) && _activeTab is { } tab)
                    NavigateTab(tab, url);
                break;
        }
    }

    private async Task<string> ImportBrowserDataAsync(BrowserImportRequest request)
    {
        var imported = await BrowserDataImportService.ReadAsync(request);
        var temporaryExtensionFolders = imported.Extensions
            .Where(item => item.Temporary)
            .Select(item => item.SourceDirectory)
            .Where(path => Path.GetFullPath(path).StartsWith(
                Path.GetFullPath(Path.Combine(Path.GetTempPath(), "3rad-firefox-xpi-import-")),
                StringComparison.OrdinalIgnoreCase))
            .ToArray();

        try
        {

        if (imported.History.Count > 0)
            await Task.Run(() => _historyStore.Import(imported.History));

        if (imported.Passwords.Count > 0)
        {
            if (!await EnsurePasswordVaultUnlockedAsync("Подтвердите импорт паролей в 3rad"))
                throw new OperationCanceledException("Импорт паролей отменён.");
            try
            {
                _passwordVault.Import(imported.Passwords);
            }
            finally
            {
                _passwordVault.Lock();
            }
        }

        var importedExtensions = 0;
        if (imported.Extensions.Count > 0)
        {
            if (_activeTab?.View?.CoreWebView2 is { } extensionCore)
                importedExtensions = await _extensions.ImportUnpackedAsync(extensionCore.Profile, imported.Extensions);
            else
                throw new InvalidOperationException("Сначала откройте обычную вкладку, чтобы добавить расширения в профиль.");
        }

        var cookieCounts = await ApplyCookiesAsync(imported.Cookies);
        var importedCookies = cookieCounts.Imported;
        var failedCookies = cookieCounts.Failed;

        await SendHistoryStateAsync();
        return $"Импорт завершён. История: {imported.History.Count:N0}; cookies: {importedCookies:N0}; пароли: {imported.Passwords.Count:N0}; расширения: {importedExtensions:N0}. " +
               $"Защита App-Bound пропустила cookies: {imported.SkippedAppBoundCookies:N0}, пароли: {imported.SkippedAppBoundPasswords:N0}. " +
               $"Не удалось расшифровать или добавить: cookies {imported.SkippedUndecryptableCookies + failedCookies:N0}, пароли {imported.SkippedUndecryptablePasswords:N0}. " +
               "После импорта cookies обновите открытую страницу сайта, чтобы применить новую сессию.";
        }
        finally
        {
            foreach (var folder in temporaryExtensionFolders)
            {
                try
                {
                    if (Directory.Exists(folder))
                        Directory.Delete(folder, recursive: true);
                }
                catch { }
            }
        }
    }

    private async Task<(int Imported, int Failed, string? FirstError)> ApplyCookiesAsync(
        IReadOnlyList<ImportedBrowserCookie> cookies)
    {
        if (cookies.Count == 0)
            return (0, 0, null);

        var core = _tabs.Select(tab => tab.View?.CoreWebView2).FirstOrDefault(view => view is not null);
        var cookieManager = core?.CookieManager;
        if (cookieManager is null)
            return (0, cookies.Count, "нет запущенного WebView2 (откройте вкладку и повторите)");

        var imported = 0;
        var failed = 0;
        string? firstError = null;
        var loggedFailures = 0;
        foreach (var sourceCookie in cookies)
        {
            try
            {
                var domain = sourceCookie.HostOnly
                    ? sourceCookie.Domain.TrimStart('.')
                    : sourceCookie.Domain.StartsWith(".", StringComparison.Ordinal)
                        ? sourceCookie.Domain
                        : "." + sourceCookie.Domain;
                var cookie = cookieManager.CreateCookie(
                    sourceCookie.Name, sourceCookie.Value, domain,
                    string.IsNullOrWhiteSpace(sourceCookie.Path) ? "/" : sourceCookie.Path);
                cookie.IsSecure = sourceCookie.Secure;
                cookie.IsHttpOnly = sourceCookie.HttpOnly;
                cookie.Expires = sourceCookie.ExpiresUtc ?? DateTime.MinValue;
                cookie.SameSite = sourceCookie.SameSite switch
                {
                    0 when sourceCookie.Secure => CoreWebView2CookieSameSiteKind.None,
                    2 => CoreWebView2CookieSameSiteKind.Strict,
                    _ => CoreWebView2CookieSameSiteKind.Lax
                };
                cookieManager.AddOrUpdateCookie(cookie);
                imported++;
            }
            catch (Exception ex)
            {
                failed++;
                firstError ??= ex.Message;
                // Keep the first few reasons so a failing file can be diagnosed from crash.log.
                if (loggedFailures++ < 5)
                    CrashLog.Write("cookie import: " + sourceCookie.Domain + " / " + sourceCookie.Name, ex);
            }
        }

        if (imported > 0)
        {
            var affected = cookies
                .Where(cookie => !string.IsNullOrWhiteSpace(cookie.Domain))
                .Select(cookie => cookie.Domain.TrimStart('.').ToLowerInvariant())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var tab in _tabs)
            {
                var tabCore = tab.View?.CoreWebView2;
                if (tabCore is null ||
                    !Uri.TryCreate(tabCore.Source, UriKind.Absolute, out var uri))
                    continue;

                var host = uri.IdnHost.ToLowerInvariant();
                if (affected.Any(domain =>
                        host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase)))
                    tabCore.Reload();
            }
        }

        return (imported, failed, firstError);
    }

    private async Task<string> ImportCookiesJsonAsync(string path)
    {
        var parsed = await Task.Run(() => BrowserCookieTransferService.ReadJson(path));

        // Cookies are written through a WebView2 profile, so a browser view must exist first.
        if (!_tabs.Any(tab => tab.View?.CoreWebView2 is not null))
            await CreateTabAsync(InternalPages.StartUrl);

        var (imported, failed, firstError) = await ApplyCookiesAsync(parsed.Cookies);

        var skipped = parsed.SkippedByReason.Values.Sum();
        var report = $"JSON импортирован. Записей в файле: {parsed.Found:N0}; пригодных: {parsed.Cookies.Count:N0}; " +
                     $"добавлено в профиль 3rad: {imported:N0}";
        if (skipped > 0)
        {
            var reasons = string.Join(", ", parsed.SkippedByReason.OrderByDescending(item => item.Value)
                .Select(item => $"{item.Key}: {item.Value:N0}"));
            report += $"; пропущено при разборе: {skipped:N0} ({reasons})";
        }
        if (failed > 0)
            report += $"; ошибок записи: {failed:N0}" + (firstError is null ? string.Empty : $" (первая: {firstError})");
        return report + ". Если сайт уже открыт, 3rad обновит затронутые вкладки.";
    }

    private async Task<string> ExportCookiesJsonAsync()
    {
        var core = _tabs.Select(tab => tab.View?.CoreWebView2).FirstOrDefault(view => view is not null);
        if (core is null)
            throw new InvalidOperationException("Сначала откройте обычную вкладку и дождитесь запуска WebView2.");

        // An empty URI asks WebView2 for every cookie in this profile, not only one origin.
        var cookies = await core.CookieManager.GetCookiesAsync(string.Empty);
        var exported = cookies.Select(cookie =>
        {
            DateTime? expires = cookie.Expires == DateTime.MinValue ? null : cookie.Expires.ToUniversalTime();
            var sameSite = cookie.SameSite switch
            {
                CoreWebView2CookieSameSiteKind.None => 0,
                CoreWebView2CookieSameSiteKind.Strict => 2,
                _ => 1
            };
            var domain = cookie.Domain ?? string.Empty;
            return new ImportedBrowserCookie(
                domain, cookie.Name, cookie.Value, cookie.Path, expires,
                cookie.IsSecure, cookie.IsHttpOnly, sameSite,
                !domain.StartsWith(".", StringComparison.Ordinal));
        }).ToArray();

        return BrowserCookieTransferService.WriteJson(exported);
    }

    private async Task CaptureFaviconAsync(BrowserTab tab, CoreWebView2 core)
    {
        if (_isPrivateBrowsing || !_tabs.Contains(tab) ||
            !BrowserHistoryStore.IsWebUrl(core.Source) ||
            string.IsNullOrWhiteSpace(core.FaviconUri))
            return;

        var pageUrl = core.Source;
        try
        {
            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream is null || core.Source != pageUrl)
                return;

            var dataUrl = await _faviconStore.SaveAsync(pageUrl, stream);
            if (string.IsNullOrWhiteSpace(dataUrl) || core.Source != pageUrl)
                return;

            if (Dispatcher.HasShutdownStarted)
                return;

            await Dispatcher.InvokeAsync(() =>
            {
                RefreshTabFavicon(tab, pageUrl);
                RefreshBookmarksBar();
                SendBookmarksState();
                foreach (var candidate in _tabs)
                {
                    if (candidate.View?.CoreWebView2 is { } page && InternalPages.IsStart(page.Source))
                        _ = SendTopSitesAsync(page);
                }
            });
        }
        catch
        {
            // A missing or malformed favicon must never affect navigation.
        }
    }

    private async Task<bool> EnsurePasswordVaultUnlockedAsync(string reason)
    {
        if (_passwordVault.IsUnlocked)
            return true;

        if (_settings.UseWindowsHelloForPasswords)
        {
            var result = await WindowsHelloService.VerifyAsync(this, reason);
            if (result == WindowsHelloOutcome.Declined)
                return false;

            if (result == WindowsHelloOutcome.Unavailable &&
                !DialogWindow.Show(this, "Windows Hello недоступен",
                    "Windows Hello не настроен или недоступен на этом устройстве. Разблокировать хранилище с защитой текущей учётной записи Windows?",
                    accept: "Продолжить", cancel: "Отмена"))
                return false;
        }

        try
        {
            _passwordVault.Unlock();
            return true;
        }
        catch (Exception ex)
        {
            DialogWindow.Show(this, "Не удалось открыть хранилище паролей",
                "Исходные зашифрованные данные сохранены. Проверьте, что вы вошли в Windows под той же учётной записью.\n\n" + ex.Message,
                accept: "Понятно");
            return false;
        }
    }

    private async Task OpenPasswordManagerAsync()
    {
        if (_isPrivateBrowsing ||
            !await EnsurePasswordVaultUnlockedAsync("Разблокируйте менеджер паролей 3rad"))
            return;

        try
        {
            // A site link in the list closes the dialog and opens that site in a new tab, after the dialog is gone.
            string? siteToOpen = null;
            var manager = new PasswordManagerWindow(_passwordVault)
            {
                Owner = this,
                OpenSite = host => siteToOpen = host
            };
            manager.ShowDialog();
            if (siteToOpen is { } host)
                _ = CreateTabAsync(host.Contains("://", StringComparison.Ordinal) ? host : "https://" + host);
        }
        finally
        {
            _passwordVault.Lock();
        }
    }

    private async Task SyncDevicesAsync(FrameworkElement? anchor = null)
    {
        if (_isPrivateBrowsing)
        {
            DialogWindow.Show(this, "Синхронизация недоступна",
                "Облачная синхронизация отключена в приватном окне.", accept: "Понятно");
            return;
        }

        if (string.IsNullOrWhiteSpace(Secrets.GoogleClientId))
        {
            DialogWindow.Show(this, "Google Sync не настроен",
                "Добавьте GOOGLE_CLIENT_ID и GOOGLE_CLIENT_SECRET в GitHub Actions Secrets и соберите новую версию 3rad.",
                accept: "Понятно");
            return;
        }

        var prompt = new SyncPromptWindow { Owner = this };
        prompt.PlaceUnderAnchor(anchor ?? MenuButton);
        if (prompt.ShowDialog() != true)
            return;

        if (!await EnsurePasswordVaultUnlockedAsync("Разблокируйте пароли перед синхронизацией"))
            return;

        try
        {
            var core = _tabs.Select(tab => tab.View?.CoreWebView2).FirstOrDefault(view => view is not null);
            if (core is null)
            {
                DialogWindow.Show(this, "Синхронизация недоступна",
                    "Сначала откройте обычную вкладку и дождитесь инициализации WebView2.", accept: "Понятно");
                return;
            }

            var nativeCookies = await core.CookieManager.GetCookiesAsync(string.Empty);
            var now = DateTime.UtcNow;
            var cookieTracker = new SyncCookieTracker(Path.Combine(_dataRoot, "sync-cookie-tracker.dpapi"));
            var localCookies = nativeCookies.Select(cookie => new SyncCookie(
                cookie.Name,
                cookie.Value,
                cookie.Domain,
                cookie.Path,
                cookie.IsSecure,
                cookie.IsHttpOnly,
                cookie.IsSession,
                (int)cookie.SameSite,
                cookie.IsSession ? null : DateTime.SpecifyKind(cookie.Expires, DateTimeKind.Utc),
                now));
            var local = new SyncPayload
            {
                DeviceId = SyncDeviceIdentity.GetOrCreate(_dataRoot),
                UpdatedUtc = now,
                History = _historyStore.ExportAll().Select(item =>
                    new SyncHistoryEntry(item.Url, item.Title, item.LastVisitedUtc, item.VisitCount)).ToList(),
                Credentials = _passwordVault.GetAll().Select(item =>
                    new SyncCredential(item.Host, item.Username, item.Password, item.DisplayName, item.UpdatedUtc)).ToList(),
                Cookies = cookieTracker.Stamp(localCookies).ToList(),
                Bookmarks = _bookmarkStore.ExportForSync().Select(item =>
                    new SyncBookmark(item.Id, item.Title, item.Url, item.ModifiedUtc, item.IsDeleted)).ToList()
            };

            var coordinator = new SyncCoordinator(_dataRoot);
            var merged = await coordinator.SynchronizeAsync(local, prompt.MasterPassword);
            _historyStore.Import(merged.History.Select(item =>
                new BrowserHistoryEntry(item.Url, item.Title, item.LastVisitedUtc, item.VisitCount)));
            _passwordVault.Import(merged.Credentials.Select(item =>
                new SavedCredential(item.Host, item.Username, item.Password, item.DisplayName, item.UpdatedUtc)));
            cookieTracker.RememberMerged(merged.Cookies);
            _bookmarkStore.Import(merged.Bookmarks.Select(item =>
                new BrowserBookmark(item.Id, item.Title, item.Url, item.UpdatedUtc, item.UpdatedUtc, item.IsDeleted)));
            RefreshBookmarksBar();
            SendBookmarksState();

            var importedCookies = 0;
            foreach (var item in merged.Cookies)
            {
                if (!item.IsSession && item.ExpiresUtc is { } expiry && expiry <= DateTime.UtcNow)
                    continue;
                try
                {
                    var cookie = core.CookieManager.CreateCookie(item.Name, item.Value, item.Domain, item.Path);
                    cookie.IsSecure = item.IsSecure;
                    cookie.IsHttpOnly = item.IsHttpOnly;
                    cookie.SameSite = (CoreWebView2CookieSameSiteKind)item.SameSite;
                    if (!item.IsSession && item.ExpiresUtc is { } expires)
                        cookie.Expires = DateTime.SpecifyKind(expires, DateTimeKind.Utc);
                    core.CookieManager.AddOrUpdateCookie(cookie);
                    importedCookies++;
                }
                catch
                {
                    // Ignore a malformed or platform-rejected cookie without aborting the whole merge.
                }
            }

            foreach (var tab in _tabs)
                tab.View?.CoreWebView2?.Reload();

            DialogWindow.Show(this, "Синхронизация завершена",
                $"Устройства объединены. История: {merged.History.Count:N0}; пароли: {merged.Credentials.Count:N0}; cookies: {importedCookies:N0}.\n\nДанные зашифрованы на устройстве до передачи в Google Drive.",
                accept: "Готово");
        }
        catch (Exception ex)
        {
            DialogWindow.Show(this, "Не удалось синхронизировать устройства",
                ex.Message, accept: "Понятно");
        }
        finally
        {
            _passwordVault.Lock();
        }
    }

    private async Task HandleWebsiteMessageAsync(CoreWebView2 core, string source, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        if (!root.TryGetProperty("type", out var type) || type.GetString() is not { } messageType)
            return;

        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            !Uri.TryCreate(core.Source, UriKind.Absolute, out var currentUri) ||
            !string.Equals(currentUri.Host, uri.Host, StringComparison.OrdinalIgnoreCase))
            return;

        if (messageType == "credentialFormDetected")
        {
            var hasPassword = root.TryGetProperty("hasPassword", out var formElement) && formElement.ValueKind == JsonValueKind.True;
            if (!_isPrivateBrowsing && _passwordVault.HasStoredData && _activeTab?.View?.CoreWebView2 == core)
                CredentialAutofillButton.Visibility = hasPassword ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (messageType != "offerSaveCredential")
            return;

        var username = root.TryGetProperty("username", out var userElement)
            ? userElement.GetString() ?? string.Empty : string.Empty;
        var password = root.TryGetProperty("password", out var passElement)
            ? passElement.GetString() ?? string.Empty : string.Empty;
        if (password.Length is 0 or > 4096 || username.Length > 512)
            return;

        await Dispatcher.Yield();
        if (!DialogWindow.Show(this, "Сохранить пароль?",
                $"Сохранить учётные данные для {uri.IdnHost}? 3rad сохранит пароль только в локальном зашифрованном хранилище.",
                accept: "Сохранить", cancel: "Не сейчас"))
            return;
        if (!await EnsurePasswordVaultUnlockedAsync("Подтвердите сохранение пароля в 3rad"))
            return;

        try
        {
            _passwordVault.Save(new SavedCredential(uri.IdnHost, username, password, uri.IdnHost, DateTime.UtcNow));
            DialogWindow.Show(this, "Пароль сохранён",
                "Запись добавлена в менеджер паролей 3rad.", accept: "Понятно");
        }
        catch (Exception ex)
        {
            DialogWindow.Show(this, "Не удалось сохранить пароль", ex.Message, accept: "Понятно");
        }
        finally
        {
            _passwordVault.Lock();
        }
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

        if (_isPrivateBrowsing)
        {
            DialogWindow.Show(this, "Пароли в инкогнито", "Сохранение и автозаполнение паролей в приватном окне отключены.", accept: "Понятно");
            return;
        }

        if (!await EnsurePasswordVaultUnlockedAsync($"Разблокируйте пароль для {uri.IdnHost}"))
            return;

        try
        {
            var matches = _passwordVault.FindForHost(uri.IdnHost);
            if (matches.Count == 0)
            {
                DialogWindow.Show(this, "Пароли для сайта", $"Для {uri.IdnHost} сохранённых учётных записей нет.", accept: "Понятно");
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

            var result = await core.ExecuteScriptAsync(script);
            if (result.Contains("password-field-not-found", StringComparison.Ordinal))
                DialogWindow.Show(this, "Пароли для сайта", "На странице не найдено поле пароля.", accept: "Понятно");
        }
        catch (Exception ex)
        {
            DialogWindow.Show(this, "Пароли для сайта", "Не удалось заполнить форму: " + ex.Message, accept: "Понятно");
        }
        finally
        {
            _passwordVault.Lock();
        }
    }

    private void OpenBrowserImport()
    {
        var dialog = new BrowserImportWindow(
            BrowserDataImportService.DetectProfiles(),
            ImportBrowserDataAsync,
            ImportCookiesJsonAsync,
            ExportCookiesJsonAsync)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    // ---- Settings ----

    private CoreWebView2TrackingPreventionLevel TrackingLevel =>
        _settings.TrackingProtectionLevel switch
        {
            "off" => CoreWebView2TrackingPreventionLevel.None,
            "basic" => CoreWebView2TrackingPreventionLevel.Basic,
            "balanced" => CoreWebView2TrackingPreventionLevel.Balanced,
            "strict" => CoreWebView2TrackingPreventionLevel.Strict,
            _ => _settings.TrackingProtectionEnabled
                ? CoreWebView2TrackingPreventionLevel.Strict
                : CoreWebView2TrackingPreventionLevel.None
        };

    private string SearchTemplate => SearchEngines.GetTemplate(_settings.SearchEngine, Theme);

    private Task OpenSettingsAsync(string section = "") => OpenInternalPageAsync(InternalPages.SettingsUrl, section);

    private async Task OpenInternalPageAsync(string page, string section = "")
    {
        DiagLog.Step("open page " + page);
        var tab = _tabs.FirstOrDefault(IsOpenIn) ??
                  (InternalPages.IsInternal(_activeTab?.Url) ? _activeTab : null) ??
                  _tabs.FirstOrDefault(item => InternalPages.IsInternal(item.Url));
        if (tab is null)
        {
            await CreateTabAsync(page + section);
            return;
        }

        await ActivateTabAsync(tab);
        DiagLog.Step("tab activated");
        if (tab.View?.CoreWebView2 is { } core && (section.Length > 0 || !IsOpenIn(tab)))
            core.Navigate(page + section);
        DiagLog.Step("navigate called");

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
            case "cookieSites":
                await PostCookieSitesAsync(core);
                break;
            case "deleteCookieSite":
                await DeleteSiteCookiesAsync(core, root.TryGetProperty("domain", out var domainElement)
                    ? domainElement.GetString() : null);
                await SaveSessionCookiesAsync();
                await PostCookieSitesAsync(core);
                break;
            case "openPasswordManager":
                if (_isPrivateBrowsing)
                {
                    DialogWindow.Show(this, "Менеджер паролей", "Менеджер паролей недоступен в приватном окне.", accept: "Понятно");
                    break;
                }
                await Dispatcher.Yield();
                await OpenPasswordManagerAsync();
                break;
            case "importBrowserData":
                if (_isPrivateBrowsing)
                {
                    DialogWindow.Show(this, "Импорт в инкогнито",
                        "Импорт профиля и сохранение паролей в приватном окне отключены.", accept: "Понятно");
                    break;
                }
                // Show the modal import wizard after the WebView2 message callback has unwound.
                await Dispatcher.Yield();
                OpenBrowserImport();
                break;
            case "importTheme":
                await Dispatcher.Yield();
                await ImportBrowserThemeAsync();
                break;
            case "openDownloads":
                await OpenDownloadsAsync();
                break;
            case "openBookmarks":
                await OpenBookmarksAsync();
                break;
            case "syncDevices":
                await Dispatcher.Yield();
                await SyncDevicesAsync();
                break;
            case "openPrivateWindow":
                OpenPrivateWindow();
                break;
            case "openHistory":
                await OpenHistoryAsync();
                break;
            case "trustCurrentSite":
                TrustCurrentSite();
                break;
            case "torInstall":
                await InstallTorFromSettingsAsync();
                break;
            case "torStart":
                await StartTorFromSettingsAsync();
                break;
            case "torReconnect":
                _torService.Stop();
                await StartTorFromSettingsAsync();
                break;
            case "torStop":
                _torService.Stop();
                SendSettingsState();
                break;
            case "addSearchEngine":
                {
                    var name = root.TryGetProperty("name", out var nameElement) ? nameElement.GetString()?.Trim() : null;
                    var template = SearchEngines.NormalizeCustomTemplate(
                        root.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null);
                    if (string.IsNullOrWhiteSpace(name) || name.Length > 40 || template is null)
                    {
                        ShowNotice("Введите название и адрес, начинающийся с https://");
                        break;
                    }
                    var engines = _settings.CustomSearchEngines.ToList();
                    engines.Add(new CustomSearchEngine("custom-" + Guid.NewGuid().ToString("N")[..10], name, template));
                    _settings.CustomSearchEngines = engines;
                    SaveCustomSearchEngines();
                    SendSettingsState();
                    break;
                }
            case "removeSearchEngine":
                {
                    var id = root.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
                    _settings.CustomSearchEngines = _settings.CustomSearchEngines.Where(engine => engine.Id != id).ToList();
                    if (_settings.SearchEngine == id)
                        _settings.SearchEngine = "duckduckgo";
                    SaveCustomSearchEngines();
                    SendSettingsState();
                    break;
                }
            case "update":
                // Always re-check first: a cached result may be an older release than the newest one.
                await CheckForUpdatesAsync(force: true);
                if (_availableUpdate is not null || _legacyUpdate is not null)
                    await InstallUpdateAsync();
                break;
            case "reportBug":
                OpenBugReport();
                break;
        }
    }

    private async Task<IReadOnlyList<SearchSuggestion>> GetStartPageSuggestionsAsync(
        string query, CancellationToken cancellationToken)
    {
        query = query.Trim();
        if (query.Length == 0 || query.Length > 120 || SearchSuggestionService.LooksLikeAddress(query))
            return [];

        var history = _isPrivateBrowsing
            ? Array.Empty<BrowserHistoryEntry>()
            : await Task.Run(() => _historyStore.Search(query, limit: 8), cancellationToken);

        return history
            .Where(entry => BrowserHistoryStore.IsWebUrl(entry.Url) &&
                            !_adultSiteFilter.IsAdultUrl(entry.Url))
            .Select(entry =>
            {
                var uri = new Uri(entry.Url);
                var title = string.IsNullOrWhiteSpace(entry.Title) ? uri.IdnHost : entry.Title;
                // The site's own icon when one was saved; the page draws a plain clock otherwise.
                return new SearchSuggestion(title, uri.IdnHost + " · История", "history", entry.Url,
                    _faviconStore.GetDataUrl(entry.Url));
            })
            .ToArray();
    }

    // Only the newest start-page query may reach the network; older keystrokes are cancelled.
    private CancellationTokenSource? _suggestionCts;

    private async Task SendStartPageSuggestionsAsync(
        CoreWebView2 core, string query, string requestId)
    {
        if (requestId.Length > 64 || !InternalPages.IsStart(core.Source))
            return;

        _suggestionCts?.Cancel();
        var cts = _suggestionCts = new CancellationTokenSource();

        // Local history is fast and is sent first, so the list appears without waiting for the network.
        var local = await GetStartPageSuggestionsAsync(query, CancellationToken.None);
        if (!InternalPages.IsStart(core.Source) || cts.IsCancellationRequested)
            return;

        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            type = "searchSuggestions",
            requestId,
            items = local
        }, JsonSerializerOptions.Web));

        if (_isPrivateBrowsing)
            return; // Private-mode search text stays inside the browser until the user submits it.
        var remote = await SearchSuggestionService.GetRemoteAsync(query, _settings.SearchEngine, cts.Token);
        if (!InternalPages.IsStart(core.Source) || cts.IsCancellationRequested)
            return;

        var items = local.Concat(remote)
            .GroupBy(item => item.Kind == "history" ? item.Value : item.Text,
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Take(10)
            .ToArray();

        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            type = "searchSuggestions",
            requestId,
            items
        }, JsonSerializerOptions.Web));
    }

    /// <summary>Adds a start-page tile for an http(s) address; the tile is shown again if it was removed.</summary>
    private async Task AddTopSiteAsync(CoreWebView2 core, JsonElement root)
    {
        if (_isPrivateBrowsing || !InternalPages.IsStart(core.Source)) return;
        if (!root.TryGetProperty("url", out var urlElement) || urlElement.ValueKind != JsonValueKind.String) return;
        var title = root.TryGetProperty("title", out var titleElement) && titleElement.ValueKind == JsonValueKind.String
            ? titleElement.GetString() ?? string.Empty
            : string.Empty;
        var entry = CustomTopSiteEntry(new CustomTopSite(urlElement.GetString() ?? string.Empty, title));
        if (entry is null) return;

        _settings.CustomTopSites ??= [];
        _settings.HiddenTopSites ??= [];
        _settings.HiddenTopSites.RemoveAll(item => item.Equals(entry.Domain, StringComparison.OrdinalIgnoreCase));
        if (_settings.CustomTopSites.Count < 50 &&
            !_settings.CustomTopSites.Any(item => CustomTopSiteEntry(item)?.Domain.Equals(entry.Domain, StringComparison.OrdinalIgnoreCase) == true))
            _settings.CustomTopSites.Add(new CustomTopSite(entry.Url, title));
        _settings.Save(SettingsPath);
        await SendTopSitesAsync(core);
    }

    private async Task UpdateTopSitesAsync(CoreWebView2 core, JsonElement root, string action)
    {
        if (_isPrivateBrowsing || !InternalPages.IsStart(core.Source)) return;
        static string NormalizeDomain(string? value)
        {
            var domain = (value ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
            return domain.Length is > 0 and <= 253 && Uri.CheckHostName(domain) != UriHostNameType.Unknown ? domain : string.Empty;
        }
        if (action == "removeTopSite")
        {
            if (!root.TryGetProperty("domain", out var element)) return;
            var domain = NormalizeDomain(element.GetString());
            if (domain.Length == 0) return;
            _settings.HiddenTopSites ??= [];
            _settings.TopSitesOrder ??= [];
            if (!_settings.HiddenTopSites.Contains(domain, StringComparer.OrdinalIgnoreCase)) _settings.HiddenTopSites.Add(domain);
            _settings.TopSitesOrder.RemoveAll(item => item.Equals(domain, StringComparison.OrdinalIgnoreCase));
            _settings.CustomTopSites ??= [];
            _settings.CustomTopSites.RemoveAll(item => CustomTopSiteEntry(item)?.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase) == true);
            if (_settings.HiddenTopSites.Count > 200) _settings.HiddenTopSites.RemoveRange(0, _settings.HiddenTopSites.Count - 200);
        }
        else
        {
            if (!root.TryGetProperty("domains", out var items) || items.ValueKind != JsonValueKind.Array) return;
            var ordered = new List<string>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                var domain = NormalizeDomain(item.GetString());
                if (domain.Length > 0 && !ordered.Contains(domain, StringComparer.OrdinalIgnoreCase)) ordered.Add(domain);
                if (ordered.Count >= 50) break;
            }
            _settings.TopSitesOrder = ordered;
        }
        _settings.Save(SettingsPath);
        await SendTopSitesAsync(core);
    }

    private async Task HandleImageGenerationMessageAsync(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        if (!root.TryGetProperty("type", out var typeElement))
            return;

        var type = typeElement.GetString();
        if (type == "assistantSearch")
        {
            var query = root.TryGetProperty("query", out var assistantQuery) ? assistantQuery.GetString() ?? string.Empty : string.Empty;
            var assistantRequestId = root.TryGetProperty("requestId", out var requestElement) ? requestElement.GetString() ?? string.Empty : string.Empty;
            await HandleAssistantSearchMessageAsync(core, query, assistantRequestId);
            return;
        }
        if (type == "openAssistant")
        {
            await OpenAssistantAsync(root.TryGetProperty("query", out var assistantQuery) ? assistantQuery.GetString() : null);
            return;
        }
        if (type is "removeTopSite" or "reorderTopSites")
        {
            await UpdateTopSitesAsync(core, root, type);
            return;
        }
        if (type == "addTopSite")
        {
            await AddTopSiteAsync(core, root);
            return;
        }
        if (type == "editTopSite")
        {
            await EditTopSiteAsync(core, root);
            return;
        }
        if (type == "focusSearch")
        {
            if (_settings.OnScreenKeyboardForSearch)
                _ = Task.Run(OpenTouchKeyboard);
            return;
        }
        if (type == "searchSuggest")
        {
            var query = root.TryGetProperty("query", out var queryElement) ? queryElement.GetString() : null;
            var suggestionRequestId = root.TryGetProperty("requestId", out var idElement) ? idElement.GetString() : null;
            if (!string.IsNullOrWhiteSpace(query) && !string.IsNullOrWhiteSpace(suggestionRequestId))
                await SendStartPageSuggestionsAsync(core, query, suggestionRequestId);
            return;
        }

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
        var scriptPolicyChanged = key is "noScriptEnabled" or "noScriptMode" or "trustedScriptSites";
        switch (key)
        {
            case "searchEngine":
                _settings.SearchEngine = value.GetString()!;
                break;
            case "themeId":
                var selectedTheme = value.GetString();
                if (ThemeCatalog.GetAll(_settings.ImportedThemes).Any(theme => theme.Id == selectedTheme))
                {
                    // The wallpaper switch belongs to one theme: a choice made in another theme must not
                    // keep an animated theme (badge "Animated") still. The new theme's default applies again.
                    if (!string.Equals(_settings.ThemeId, selectedTheme, StringComparison.OrdinalIgnoreCase))
                        _settings.AnimateWallpaper = null;
                    _settings.ThemeId = selectedTheme!;
                }
                break;
            case "animationsEnabled":
                _settings.AnimationsEnabled = value.GetBoolean();
                break;
            case "animateWallpaper":
                _settings.AnimateWallpaper = value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False
                    ? value.GetBoolean() : null;
                break;
            case "uiScale":
                _settings.UiScale = Math.Clamp(value.GetDouble(), 0.85, 1.25);
                break;
            case "showBookmarksBar":
                _settings.ShowBookmarksBar = value.GetBoolean();
                break;
            case "aiEnabled":
                _settings.AiEnabled = value.GetBoolean();
                break;
            case "stripTrackingParameters":
                _settings.StripTrackingParameters = value.GetBoolean();
                break;
            case "aiPinned":
                _settings.AiPinned = value.GetBoolean();
                UpdateAi();
                break;
            case "searchPromoFilterEnabled":
                _settings.SearchPromoFilterEnabled = value.GetBoolean();
                break;
            case "trackingProtectionEnabled":
                _settings.TrackingProtectionEnabled = value.GetBoolean();
                _settings.TrackingProtectionLevel = _settings.TrackingProtectionEnabled ? "strict" : "off";
                break;
            case "trackingProtectionLevel":
                _settings.TrackingProtectionLevel = value.GetString() switch
                {
                    "off" => "off",
                    "basic" => "basic",
                    "balanced" => "balanced",
                    _ => "strict"
                };
                _settings.TrackingProtectionEnabled = _settings.TrackingProtectionLevel != "off";
                break;
            case "httpsOnlyEnabled":
                _settings.HttpsOnlyEnabled = value.GetBoolean();
                break;
            case "doNotTrackEnabled":
                _settings.DoNotTrackEnabled = value.GetBoolean();
                break;
            case "torRoutingEnabled":
                _settings.TorRoutingEnabled = value.GetBoolean();
                break;
            case "noScriptEnabled":
                _settings.NoScriptEnabled = value.GetBoolean();
                break;
            case "noScriptMode":
                _settings.NoScriptMode = value.GetString() == "balanced" ? "balanced" : "strict";
                break;
            case "trustedScriptSites":
                _settings.TrustedScriptSites = ParseTrustedSites(value.GetString());
                break;
            case "restoreTabsOnStartup":
                _settings.RestoreTabsOnStartup = value.GetBoolean();
                break;
            case "tabsNextToCurrent":
                _settings.TabsNextToCurrent = value.GetBoolean();
                break;
            case "onScreenKeyboardForSearch":
                _settings.OnScreenKeyboardForSearch = value.GetBoolean();
                break;
            case "confirmCloseMultipleTabs":
                _settings.ConfirmCloseMultipleTabs = value.GetBoolean();
                break;
            case "siteNotificationsEnabled":
                _settings.SiteNotificationsEnabled = value.GetBoolean();
                break;
            case "askWhereToSaveDownloads":
                _settings.AskWhereToSaveDownloads = value.GetBoolean();
                break;
            case "useWindowsHelloForPasswords":
                _settings.UseWindowsHelloForPasswords = value.GetBoolean();
                break;
            case "torBridges":
                _settings.TorBridges = value.GetString() ?? "";
                break;
            case "memorySaverEnabled":
                _settings.MemorySaverEnabled = value.GetBoolean();
                break;
            case "memorySaverIdleSeconds":
                _settings.MemorySaverIdleSeconds = Math.Clamp(value.GetInt32(), 30, 600);
                break;
            case "memorySaverExclusions":
                _settings.MemorySaverExclusions = ParseTrustedSites(value.GetString());
                break;
        }

        SaveAndApplySettings();
        if (scriptPolicyChanged)
        {
            foreach (var tab in _tabs)
                if (tab.View?.CoreWebView2 is { } core && !InternalPages.IsInternal(core.Source))
                    core.Reload();
        }
    }

    private void SaveAndApplySettings()
    {
        if (!_isPrivateBrowsing)
            _settings.Save(SettingsPath);
        ThemeService.Apply(Theme, WallpaperAnimated);
        WindowFrame.Apply(this, Theme.IsDark);
        Motion.Enabled = _settings.AnimationsEnabled;
        ApplyUiScale();
        RefreshBookmarksBar();
        UpdateCurrentBookmarkButton();
        UpdateProtectionButton();
        UpdateAi();

        foreach (var tab in _tabs)
        {
            if (tab.View?.CoreWebView2 is not { } core)
                continue;

            core.Profile.PreferredTrackingPreventionLevel = TrackingLevel;
            core.Settings.IsScriptEnabled = IsScriptEnabledFor(core.Source);
            SendTheme(core);
            if (_settings.HttpsOnlyEnabled && GetSecureUrl(core.Source) is { } secureUrl)
                core.Navigate(secureUrl);
        }

        RefreshPinnedExtensions();
        SendSettingsState();
    }

    // Restyles an open built-in page in place and tells it which search engine to use.
    private void SendTheme(CoreWebView2 core)
    {
        if (!InternalPages.IsInternal(core.Source))
            return;

        var palette = new PagePalette(Theme);
        var pageWallpaper = PageWallpaperMessage();
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            type = "theme",
            colorScheme = palette.ColorScheme,
            variables = palette.CssVariables,
            wallpaper = pageWallpaper,
            searchUrl = SearchTemplate
        }));
        _ = SendTopSitesAsync(core);
    }

    private static async Task PrepareLinkPreconnectAsync(CoreWebView2 core)
    {
        const string script = """
            (() => {
              if (window.__threeRadPreconnectInstalled) return;
              window.__threeRadPreconnectInstalled = true;
              const origins = new Set();
              const warm = event => {
                const link = event.target?.closest?.('a[href]');
                if (!link || link.relList?.contains('noreferrer')) return;
                try {
                  const target = new URL(link.href, location.href);
                  if ((target.protocol !== 'https:' && target.protocol !== 'http:') ||
                      target.origin === location.origin || target.hostname.endsWith('.onion') ||
                      target.hostname === 'localhost' || target.hostname === '127.0.0.1' ||
                      origins.has(target.origin) || origins.size >= 6) return;
                  origins.add(target.origin);
                  const hint = document.createElement('link');
                  hint.rel = 'preconnect';
                  hint.href = target.origin;
                  hint.crossOrigin = 'anonymous';
                  (document.head || document.documentElement).append(hint);
                } catch { }
              };
              document.addEventListener('pointerover', warm, { capture: true, passive: true });
              document.addEventListener('focusin', warm, { capture: true, passive: true });
            })();
            """;
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync(script); }
        catch { /* Preconnect is only a latency hint; it must never delay page navigation. */ }
    }

    private void SaveCustomSearchEngines()
    {
        SearchEngines.SetCustom(_settings.CustomSearchEngines);
        if (!_isPrivateBrowsing)
            _settings.Save(SettingsPath);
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
        engines = SearchEngines.All.Select(engine => new { id = engine.Id, name = engine.Name, category = engine.Category }),
        customSearchEngines = _settings.CustomSearchEngines.Select(engine => new { id = engine.Id, name = engine.Name, url = engine.UrlTemplate }),
        themes = ThemeCatalog.GetAll(_settings.ImportedThemes).Select(theme => new
        {
            id = theme.Id,
            name = theme.Name,
            page = ThemeColors.Css(theme.Page),
            strip = ThemeColors.Css(theme.TabStrip),
            address = ThemeColors.Css(theme.Address),
            text = ThemeColors.Css(theme.Text),
            accent = ThemeColors.Css(theme.Accent),
            animated = theme.AnimatedByDefault,
            animatable = theme.Animatable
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
        tor = new
        {
            installed = _torService.IsInstalled,
            running = _torService.IsRunning,
            installing = _torService.IsInstalling,
            status = string.IsNullOrWhiteSpace(_torNavigationStatus) ? _torService.Status : _torNavigationStatus
        },
        settings = new
        {
            searchEngine = _settings.SearchEngine,
            themeId = Theme.Id,
            animationsEnabled = _settings.AnimationsEnabled,
            animateWallpaper = _settings.AnimateWallpaper ?? Theme.AnimatedByDefault,
            animatable = Theme.Animatable,
            uiScale = _settings.UiScale,
            showBookmarksBar = _settings.ShowBookmarksBar,
            aiEnabled = _settings.AiEnabled,
            trackingProtectionEnabled = _settings.TrackingProtectionEnabled,
            trackingProtectionLevel = TrackingLevel switch
            {
                CoreWebView2TrackingPreventionLevel.None => "off",
                CoreWebView2TrackingPreventionLevel.Basic => "basic",
                CoreWebView2TrackingPreventionLevel.Balanced => "balanced",
                _ => "strict"
            },
            httpsOnlyEnabled = _settings.HttpsOnlyEnabled,
            doNotTrackEnabled = _settings.DoNotTrackEnabled,
            torRoutingEnabled = _settings.TorRoutingEnabled,
            searchPromoFilterEnabled = _settings.SearchPromoFilterEnabled,
            stripTrackingParameters = _settings.StripTrackingParameters,
            aiPinned = _settings.AiPinned,
            noScriptEnabled = _settings.NoScriptEnabled,
            noScriptMode = _settings.NoScriptMode,
            trustedScriptSites = string.Join(Environment.NewLine, _settings.TrustedScriptSites),
            restoreTabsOnStartup = _settings.RestoreTabsOnStartup,
            tabsNextToCurrent = _settings.TabsNextToCurrent,
            onScreenKeyboardForSearch = _settings.OnScreenKeyboardForSearch,
            confirmCloseMultipleTabs = _settings.ConfirmCloseMultipleTabs,
            siteNotificationsEnabled = _settings.SiteNotificationsEnabled,
            askWhereToSaveDownloads = _settings.AskWhereToSaveDownloads,
            useWindowsHelloForPasswords = _settings.UseWindowsHelloForPasswords,
            torBridges = _settings.TorBridges,
            memorySaverEnabled = _settings.MemorySaverEnabled,
            memorySaverIdleSeconds = _settings.MemorySaverIdleSeconds,
            memorySaverExclusions = string.Join(Environment.NewLine, _settings.MemorySaverExclusions)
        }
    });

    // Sites whose background tabs keep playing or streaming. Never throttled or suspended.
    private static readonly string[] MediaHosts =
    [
        "twitch.tv", "kick.com", "youtube.com", "youtu.be", "youtube-nocookie.com", "rutube.ru",
        "vkvideo.ru", "vk.com", "ok.ru", "rumble.com", "dailymotion.com", "vimeo.com", "trovo.live",
        "bilibili.com", "nicovideo.jp", "netflix.com", "kinopoisk.ru", "more.tv", "okko.tv", "ivi.ru"
    ];

    private bool IsMediaTab(BrowserTab tab, CoreWebView2 core)
    {
        if (core.IsDocumentPlayingAudio)
            return true;
        if (!Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri))
            return false;
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        return MediaHosts.Any(media => host == media || host.EndsWith("." + media, StringComparison.Ordinal));
    }

    private bool IsMemorySaverExcluded(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        var host = uri.Host.TrimEnd('.').ToLowerInvariant();
        return _settings.MemorySaverExclusions.Any(entry =>
        {
            var wildcard = entry.StartsWith("*.", StringComparison.Ordinal);
            var allowedHost = (wildcard ? entry[2..] : entry).TrimEnd('.').ToLowerInvariant();
            return host.Equals(allowedHost, StringComparison.OrdinalIgnoreCase) ||
                wildcard && host.EndsWith("." + allowedHost, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static List<string> ParseTrustedSites(string? text)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (text ?? "").Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = raw.Trim().ToLowerInvariant();
            var wildcard = entry.StartsWith("*.", StringComparison.Ordinal);
            var host = wildcard ? entry[2..] : entry;
            if (host.Length is 0 or > 253 || host.Contains('*') ||
                host.StartsWith('.') || host.EndsWith('.') ||
                Uri.CheckHostName(host) != UriHostNameType.Dns)
                continue;

            var labels = host.Split('.');
            if (labels.Any(label => label.Length is 0 or > 63 ||
                label[0] == '-' || label[^1] == '-' ||
                label.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-')))
                continue;

            result.Add(wildcard ? "*." + host : host);
            if (result.Count >= 200) break;
        }

        return result.ToList();
    }

    private static bool IsClearnetHttpResource(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !TorService.IsOnionUrl(url);

    private bool IsTrustedScriptSite(string host)
    {
        var normalized = host.TrimEnd('.').ToLowerInvariant();
        return _settings.TrustedScriptSites.Any(entry =>
        {
            var allowed = entry.Trim().ToLowerInvariant();
            if (allowed.StartsWith("*.", StringComparison.Ordinal))
            {
                var suffix = allowed[1..]; // Includes leading dot: the apex is not trusted.
                return normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
            }

            // A plain entry trusts only that exact host. Subdomains require an explicit wildcard.
            return normalized.Equals(allowed, StringComparison.OrdinalIgnoreCase);
        });
    }

    private bool IsScriptEnabledFor(string? url)
    {
        if (InternalPages.IsInternal(url) || _extensions.OwnsEnabledPage(url ?? "") || !_settings.NoScriptEnabled ||
            !string.Equals(_settings.NoScriptMode, "strict", StringComparison.OrdinalIgnoreCase))
            return true;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsTrustedScriptSite(uri.Host);
    }

    private bool ShouldBlockNoScriptScript(string pageUrl, string resourceUrl)
    {
        if (!_settings.NoScriptEnabled || InternalPages.IsInternal(pageUrl) ||
            !Uri.TryCreate(pageUrl, UriKind.Absolute, out var pageUri) ||
            !Uri.TryCreate(resourceUrl, UriKind.Absolute, out var resourceUri))
            return false;

        if (pageUri.Host.Equals(resourceUri.Host, StringComparison.OrdinalIgnoreCase))
            return false;
        return !IsTrustedScriptSite(resourceUri.Host);
    }

    private async Task StartTorNavigationAsync(CoreWebView2 core)
    {
        try
        {
            var progress = new Progress<string>(message =>
            {
                _torNavigationStatus = message;
                SendSettingsState();
            });
            await _torService.StartAsync(_settings.TorBridges, progress);

            // Navigate only to the most recently requested onion URL. A later clearnet
            // navigation removes the pending entry and is never overwritten by this task.
            if (_tabs.Any(tab => tab.View?.CoreWebView2 == core) &&
                _torPendingNavigations.Remove(core, out var url))
            {
                _torAllowedNavigations.Add((core, url));
                core.Navigate(url);
            }
        }
        catch (Exception ex)
        {
            _torPendingNavigations.Remove(core);
            await Dispatcher.InvokeAsync(() => DialogWindow.Show(
                this, "Не удалось подключиться к Tor",
                ex.Message + Environment.NewLine + "Проверьте мосты в Настройки → Tor.",
                accept: "Понятно"));
        }
        finally
        {
            _torStartingViews.Remove(core);
            _torNavigationStatus = "";
            SendSettingsState();
        }
    }

    private string _torNavigationStatus = "";

    private async Task InstallTorFromSettingsAsync()
    {
        try
        {
            var progress = new Progress<string>(message =>
            {
                _torNavigationStatus = message;
                SendSettingsState();
            });
            await _torService.InstallAsync(progress);
            _torNavigationStatus = "Tor установлен";
        }
        catch (Exception ex) { _torNavigationStatus = "Ошибка установки Tor: " + ex.Message; }
        SendSettingsState();
    }

    private async Task StartTorFromSettingsAsync()
    {
        try
        {
            var progress = new Progress<string>(message =>
            {
                _torNavigationStatus = message;
                SendSettingsState();
            });
            await _torService.StartAsync(_settings.TorBridges, progress);
            _torNavigationStatus = _torService.Status;
        }
        catch (Exception ex) { _torNavigationStatus = "Ошибка Tor: " + ex.Message; }
        SendSettingsState();
    }

    private void TrustCurrentSite()
    {
        // The Settings page itself is internal; use the last real site tab if the current tab is 3rad://.
        var target = _activeTab is { } active && BrowserHistoryStore.IsWebUrl(active.Url) &&
                     !InternalPages.IsInternal(active.Url)
            ? active
            : _tabs.LastOrDefault(tab => tab.Url.Equals(_lastExternalUrl, StringComparison.OrdinalIgnoreCase));
        if (target?.View?.CoreWebView2 is not { } core ||
            !Uri.TryCreate(core.Source, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        if (!IsTrustedScriptSite(uri.Host))
        {
            _settings.TrustedScriptSites.Add(uri.Host.ToLowerInvariant());
            _settings.TrustedScriptSites = ParseTrustedSites(string.Join(Environment.NewLine, _settings.TrustedScriptSites));
            if (!_isPrivateBrowsing)
                _settings.Save(SettingsPath);
            core.Settings.IsScriptEnabled = true;
            core.Reload();
        }
        SendSettingsState();
    }

    private List<SavedTab> LoadSession()
    {
        try
        {
            List<SavedTab> saved;
            if (File.Exists(SessionTabsPath) || File.Exists(SessionTabsPath + ".enc"))
            {
                saved = EncryptedJsonStore.LoadOrMigrate(
                    SessionTabsPath, static () => new List<SavedTab>());
            }
            else if (File.Exists(SessionPath) || File.Exists(SessionPath + ".enc"))
            {
                saved = EncryptedJsonStore.LoadOrMigrate(
                    SessionPath, static () => new List<string>())
                    .Select(url => new SavedTab(url, null))
                    .ToList();
            }
            else
            {
                return [];
            }

            return saved.Where(tab => IsRestorableSessionUrl(tab.Url))
                .DistinctBy(tab => tab.Url, StringComparer.OrdinalIgnoreCase)
                .Take(40)
                .ToList();
        }
        catch { return []; }
    }

    private static bool IsRestorableSessionUrl(string? url) =>
        !string.IsNullOrEmpty(url) &&
        (InternalPages.IsInternal(url) || BrowserHistoryStore.IsWebUrl(url)) &&
        !url.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The title to show for a restored tab. A missing title shows the host instead of the full address.
    /// </summary>
    private static string SessionTabTitle(string url, string? savedTitle)
    {
        if (!string.IsNullOrWhiteSpace(savedTitle))
            return savedTitle;
        if (InternalPages.IsInternal(url))
            return BrowserTab.NewTabTitle;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)
            ? uri.Host
            : BrowserTab.NewTabTitle;
    }

    /// <summary>The title worth keeping: none for internal pages, unloaded tabs or titles that are only the address.</summary>
    private static string? TitleToSave(BrowserTab tab)
    {
        if (InternalPages.IsInternal(tab.Url) || string.IsNullOrWhiteSpace(tab.Title) ||
            tab.Title == BrowserTab.NewTabTitle || tab.Title == tab.Url)
            return null;
        return tab.Title;
    }

    private void SaveSession()
    {
        if (_isPrivateBrowsing)
            return;
        SavePinnedTabs();

        try
        {
            var tabs = _tabs
                .Where(tab => IsRestorableSessionUrl(tab.Url))
                .Select(tab => new SavedTab(tab.Url, TitleToSave(tab)))
                .DistinctBy(tab => tab.Url, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (_activeTab is { } active && tabs.FindIndex(tab => string.Equals(tab.Url, active.Url,
                    StringComparison.OrdinalIgnoreCase)) is var index and >= 0)
            {
                var activeSaved = tabs[index];
                tabs.RemoveAt(index);
                tabs.Add(activeSaved);
            }
            var snapshot = tabs.TakeLast(40).ToArray();
            var version = Interlocked.Increment(ref _sessionWriteVersion);

            _ = Task.Run(async () =>
            {
                await _sessionWriteGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (version != Volatile.Read(ref _sessionWriteVersion))
                        return;

                    EncryptedJsonStore.Save(SessionTabsPath, snapshot);
                }
                catch
                {
                    // A session file must never prevent browsing or shutdown.
                }
                finally
                {
                    _sessionWriteGate.Release();
                }
            });
        }
        catch
        {
            // Snapshotting should never prevent navigation.
        }
    }

    private void ToggleTrackingProtection()
    {
        _settings.TrackingProtectionLevel = TrackingLevel == CoreWebView2TrackingPreventionLevel.None
            ? "strict" : "off";
        _settings.TrackingProtectionEnabled = _settings.TrackingProtectionLevel != "off";
        SaveAndApplySettings();
    }

    private void UpdateProtectionButton()
    {
        var enabled = TrackingLevel != CoreWebView2TrackingPreventionLevel.None;
        ShieldButton.Opacity = enabled ? 1 : 0.4;
        ShieldButton.ToolTip = enabled
            ? $"Защита от отслеживания: {_settings.TrackingProtectionLevel}"
            : "Защита от отслеживания выключена";
    }

    // ---- AI panel ----

    private IEnumerable<AiService> VisibleAiServices =>
        AiServices.All.Where(service => !_settings.HiddenAiServices.Contains(service.Id));

    private void InitializeAi()
    {
        AiButton.Click += async (_, _) =>
        {
            // A panel that failed to start is shown with its error; the button retries it.
            if (AiPanel.IsVisible && AiPanel.Core is not null)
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
        AiButton.Visibility = _settings.AiEnabled && _settings.AiPinned ? Visibility.Visible : Visibility.Collapsed;
        if (!_settings.AiEnabled || VisibleAiServices.All(service => service.Id != AiPanel.ServiceId))
            CloseAi();
        else
            AiPanel.SetServices(VisibleAiServices);
    }

    private async Task OpenAiAsync(string? serviceId)
    {
        if (!_settings.AiEnabled)
            return;
        if (_environment is null)
        {
            DialogWindow.Show(this, "3rad ещё запускается", "Browser engine ещё не готов. Подождите несколько секунд и попробуйте снова.", accept: "Понятно");
            return;
        }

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

    /// <summary>Shows a short message in the existing toast popup.</summary>
    private void ShowNotice(string text)
    {
        ZoomToastText.Text = text;
        ZoomToastPopup.IsOpen = true;
        _zoomToastTimer.Stop();
        _zoomToastTimer.Start();
    }

    /// <summary>Saves a PNG of the visible page to the downloads folder (native WebView2 capture).</summary>
    private async Task SaveSnapshotAsync()
    {
        var core = _activeTab?.View?.CoreWebView2;
        if (core is null)
        {
            ShowNotice("Снимок недоступен на этой странице");
            return;
        }

        try
        {
            Directory.CreateDirectory(DownloadsPath);
            var name = $"3rad-snapshot-{DateTime.Now:yyyyMMdd-HHmmss}.png";
            var path = Path.Combine(DownloadsPath, name);
            await using var stream = File.Create(path);
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            ShowNotice("Снимок сохранён в загрузки");
        }
        catch (Exception ex)
        {
            CrashLog.Write("snapshot", ex);
            ShowNotice("Не удалось сохранить снимок");
        }
    }

    private void SetUpdateStatus(string status, bool busy)
    {
        _updateStatus = status;
        _updateBusy = busy;
        var hasUpdate = _availableUpdate is not null || _legacyUpdate is not null;
        var version = _availableUpdate?.TargetFullRelease.Version.ToString() ?? _legacyUpdate?.Version;

        // The toolbar notice is a close button now: it hides the notice for this version only.
        var dismissed = version is not null && version == _settings.DismissedUpdateVersion;
        UpdateButton.Visibility = hasUpdate && !dismissed ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.IsEnabled = !busy;
        UpdateButton.ToolTip = "Скрыть уведомление об обновлении " + version;

        // Keep the drop-down row in sync while a manual re-check is running.
        MenuUpdate.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
        MenuUpdate.Content = busy ? status : "Обновить до " + version;
        MenuUpdate.IsEnabled = !busy && hasUpdate;
        MenuCheckUpdates.IsEnabled = !busy;
        MenuCheckUpdates.ToolTip = busy ? status : "Повторно проверить обновления";
        SendSettingsState();
    }

    private void DismissUpdateNotice()
    {
        var version = _availableUpdate?.TargetFullRelease.Version.ToString() ?? _legacyUpdate?.Version;
        if (version is null)
            return;
        _settings.DismissedUpdateVersion = version;
        if (!_isPrivateBrowsing)
            _settings.Save(SettingsPath);
        UpdateButton.Visibility = Visibility.Collapsed;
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

    /// <summary>
    /// Opens a prefilled GitHub issue in a 3rad tab. Nothing is sent until the user presses
    /// "Submit" on GitHub, so the user can read and edit the report first.
    /// </summary>
    private void OpenBugReport()
    {
        var body = string.Join("\n", new[]
        {
            "Что произошло:",
            "",
            "Как воспроизвести:",
            "",
            "---",
            $"3rad {UpdateService.CurrentVersion}",
            $"WebView2 {_environment?.BrowserVersionString ?? "неизвестно"}",
            $"Windows {Environment.OSVersion.VersionString}",
            "",
            "Последние записи журнала:",
            "```",
            CrashLog.ReadTail(1500),
            "```"
        });
        var url = "https://github.com/zmlsaggg/3rad/issues/new?title="
            + Uri.EscapeDataString("[Баг] ")
            + "&body=" + Uri.EscapeDataString(body);
        _ = CreateTabAsync(url);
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
                    _restartForUpdate = true;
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
        using var cancellation = new CancellationTokenSource();
        var progressWindow = new UpdateProgressWindow(version) { Owner = this };
        progressWindow.CancelRequested += (_, _) => cancellation.Cancel();
        progressWindow.Show();

        SetUpdateStatus($"Скачиваем обновление {version}…", busy: true);
        try
        {
            CrashLog.Info($"update: download started {version}");
            var lastLoggedDecile = -1;
            await _updateService.DownloadUpdateAsync(update, percent =>
            {
                if (percent / 10 != lastLoggedDecile)
                {
                    lastLoggedDecile = percent / 10;
                    CrashLog.Info($"update: downloaded {percent}% of {version}");
                }
                Dispatcher.BeginInvoke(new Action(() => progressWindow.Report(percent)));
                Dispatcher.BeginInvoke(new Action(() =>
                    SetUpdateStatus($"Скачиваем обновление {version}: {percent} %", busy: true)));
            }, cancellation.Token);

            CrashLog.Info($"update: download finished, applying {version}");
            progressWindow.SetApplying();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            // Velopack performs the apply/restart in silent mode; only the 3rad window is shown.
            _updateService.ApplyUpdateAndRestart(update);
            _restartForUpdate = true;
            progressWindow.Close();
            Close();
        }
        catch (OperationCanceledException)
        {
            progressWindow.Close();
            SetAvailableUpdate(update);
        }
        catch (Exception ex)
        {
            progressWindow.Close();
            DialogWindow.Show(this, "Обновление не установлено",
                "Текущая версия 3rad не изменена.\n\n" + ex.Message, accept: "Понятно");
            SetAvailableUpdate(update);
        }
    }

    // ---- Menu ----

    private void InitializeMenu()
    {
        MenuButton.Click += (_, _) => OpenMenu();
        ExtensionsMenuButton.Click += (_, _) => OpenExtensionsMenu();
        ExtensionsMenuStore.Click += (_, _) =>
        {
            ExtensionsMenu.IsOpen = false;
            _ = OpenExtensionsAsync();
        };
        Deactivated += (_, _) => SoftMenu.CloseOpen();

        AddItem(MenuUpdate, async () =>
        {
            await CheckForUpdatesAsync(force: true);
            await InstallUpdateAsync();
        });
        MenuCheckUpdates.Click += async (_, _) => await CheckForUpdatesAsync(force: true);
        AddItem(MenuNewTab, () => _ = CreateTabAsync(InternalPages.StartUrl));
        AddItem(MenuDownloads, () => _ = OpenDownloadsAsync());
        AddItem(MenuSnapshot, () => _ = SaveSnapshotAsync());
        AddItem(MenuHistory, () => _ = OpenHistoryAsync());
        AddItem(MenuManagePasswords, () => _ = OpenPasswordManagerAsync());
        AddItem(MenuBookmarks, () => _ = OpenBookmarksAsync());
        AddItem(MenuSync, () => _ = SyncDevicesAsync(MenuButton));
        AddItem(MenuPrivateWindow, OpenPrivateWindow);
        AddItem(MenuAi, () => _ = _settings.AiEnabled ? OpenAiAsync(_settings.LastAiService) : OpenSettingsAsync("#ai"));
        AddItem(MenuExtensions, () => _ = OpenExtensionsAsync());
        AddItem(MenuStore, () => _ = OpenStoreAsync());
        AddItem(MenuAssistant, () => _ = OpenAssistantAsync());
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
            DiagLog.Begin("menu " + item.Name);
            AppMenu.IsOpen = false;
            action();
            DiagLog.Step("action returned");
        };
    }

    private void OpenMenu()
    {
        MenuUpdate.Visibility = _availableUpdate is null && _legacyUpdate is null ? Visibility.Collapsed : Visibility.Visible;
        var version = _availableUpdate?.TargetFullRelease.Version.ToString() ?? _legacyUpdate?.Version;
        MenuUpdate.Content = _updateBusy ? _updateStatus : "Обновить до " + version;
        MenuUpdate.IsEnabled = !_updateBusy && (_availableUpdate is not null || _legacyUpdate is not null);
        MenuVersionText.Text = "3rad " + UpdateService.CurrentVersion;
        MenuCheckUpdates.IsEnabled = !_updateBusy;
        MenuCheckUpdates.ToolTip = _updateBusy ? _updateStatus : "Повторно проверить обновления";
        MenuTracking.IsChecked = _settings.TrackingProtectionEnabled;
        MenuMemory.IsChecked = _settings.MemorySaverEnabled;

        AppMenu.IsOpen = true;
    }

    // ---- Window ----

    // The WebView2 control closes its whole window when a page calls window.close(). The event that
    // names the page comes right after, so the window waits for it before it closes.
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        _historyStore.Flush();
        if (!_restartForUpdate && !_closeConfirmed &&
            _settings.ConfirmCloseMultipleTabs && _tabs.Count > 1)
        {
            // WebView2 raises WindowCloseRequested just after WPF starts Closing.
            // Cancel now and yield once so the WebView2 event can mark this as a page-close
            // before showing the whole-browser confirmation.
            e.Cancel = true;
            await Dispatcher.InvokeAsync(() => { });
            if (_pageAskedToClose)
                return;

            var confirmed = DialogWindow.Show(this, "Закрытие 3rad",
                $"Открыто вкладок: {_tabs.Count}. Закрыть все?", accept: "Закрыть все", cancel: "Отмена");
            if (!confirmed)
                return;
        }

        // The close goes ahead from here: the extension popup is released before the window closes.
        _extensionPopup?.Shutdown();
        foreach (var request in _imageRequests.Values.ToArray())
            request.Source.Cancel();
        _addressSuggestionCancellation?.Cancel();

        if (!_isPrivateBrowsing)
        {
            RememberAiPanelWidth();
            SaveSession();
            _settings.Save(SettingsPath);
            _torService.Stop();
        }
        if (_closeConfirmed)
        {
            if (!_nativeHistoryCleanupComplete && _webViewProfile is { } profile)
            {
                e.Cancel = true;
                _nativeHistoryCleanupComplete = true;
                try
                {
                    // Do not remove cookies or site storage: existing website and AI sessions remain.
                    await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.BrowsingHistory);
                }
                catch
                {
                    // A cleanup error must not trap the user in an uncloseable window.
                }

                _nativeHistoryCleanupComplete = true;
                Close();
                return;
            }

            return;
        }

        e.Cancel = true;
        await Dispatcher.InvokeAsync(() =>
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

    /// <summary>When the window last became active. Key events right after a switch (Alt+Tab from a game) can be stale.</summary>
    private DateTime _activatedUtc = DateTime.MinValue;

    /// <summary>
    /// A key event is stale when the key is no longer held, or it arrived right after the window was activated.
    /// Leaving a game with Alt+Tab could otherwise reload the page on F5 in any tab.
    /// </summary>
    private bool IsStaleKeyEvent(Key key) =>
        !Keyboard.IsKeyDown(key) || (DateTime.UtcNow - _activatedUtc) < TimeSpan.FromMilliseconds(400);

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // With Alt held, WPF reports Key.System and puts the real key into SystemKey.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // A stale F5 (left over from Alt+Tab out of a game) must not reload the active tab.
        if (key == Key.F5 && IsStaleKeyEvent(key))
            return;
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
            case (ModifierKeys.Control | ModifierKeys.Shift, Key.N):
                e.Handled = true;
                OpenPrivateWindow();
                break;
            case (ModifierKeys.Control, Key.OemPlus):
            case (ModifierKeys.Control, Key.Add):
                e.Handled = true;
                ChangePageZoom(1);
                break;
            case (ModifierKeys.Control, Key.OemMinus):
            case (ModifierKeys.Control, Key.Subtract):
                e.Handled = true;
                ChangePageZoom(-1);
                break;
            case (ModifierKeys.Control, Key.D0):
            case (ModifierKeys.Control, Key.NumPad0):
                e.Handled = true;
                ChangePageZoom(0);
                break;
            case (ModifierKeys.Control, Key.J):
                e.Handled = true;
                await OpenDownloadsAsync();
                break;
            case (ModifierKeys.Control, Key.P):
                e.Handled = true;
                PrintPage(focused);
                break;
            case (ModifierKeys.Control | ModifierKeys.Shift, Key.T):
                e.Handled = true;
                ReopenClosedTab();
                break;
            case (ModifierKeys.Control | ModifierKeys.Shift, Key.A):
                e.Handled = true;
                ShowTabSearch();
                break;
            case (ModifierKeys.Control, Key.H):
                e.Handled = true;
                await OpenHistoryAsync();
                break;
            case (ModifierKeys.Control | ModifierKeys.Shift, Key.P):
                e.Handled = true;
                await FillSavedCredentialAsync();
                break;
            case (ModifierKeys.Control | ModifierKeys.Shift, Key.M):
                e.Handled = true;
                await OpenPasswordManagerAsync();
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
            case (ModifierKeys.None, Key.Escape) when AddressSuggestionsPopup.IsOpen:
                e.Handled = true;
                CloseAddressSuggestions();
                break;
            case (ModifierKeys.None, Key.Escape) when AddressBox.IsFocused:
                e.Handled = true;
                AddressBox.Text = InternalPages.GetAddress(_activeTab?.Url ?? string.Empty);
                _activeTab?.View?.Focus();
                break;
        }
    }
}
