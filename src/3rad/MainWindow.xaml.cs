using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using ThreeRad.Security;
using ThreeRad.Services;
using ThreeRad.Themes;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;

namespace ThreeRad;

public partial class MainWindow : Window
{
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);

    private readonly UpdateService _updateService = new();
    private UpdateManifest? _availableUpdate;
    private string _updateStatus = "Обновления проверяются автоматически";
    private bool _updateBusy;

    private readonly string _dataRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "3rad");
    private readonly BrowserSettings _settings;
    private readonly List<BrowserTab> _tabs = new();
    private readonly DispatcherTimer _memoryTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _updateCheckTimer = new() { Interval = UpdateCheckInterval };
    private CoreWebView2Environment? _environment;
    private BrowserTab? _activeTab;
    private bool _extensionsChecked;
    private IReadOnlyList<string> _extensionStatuses = ["Расширения проверяются…"];

    private string SettingsPath => Path.Combine(_dataRoot, "settings.json");
    private string ProfilePath => Path.Combine(_dataRoot, "Profile");
    private string DownloadsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    private BrowserTheme Theme => ThemeCatalog.Get(_settings.ThemeId);

    public MainWindow()
    {
        InitializeComponent();
        // On small or strongly scaled screens the default size would push the toolbar off screen.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        _settings = BrowserSettings.Load(SettingsPath);
        ThemeService.Apply(Theme);

        Loaded += OnLoaded;
        Closing += (_, _) =>
        {
            _memoryTimer.Stop();
            _updateCheckTimer.Stop();
            _settings.Save(SettingsPath);
        };
        PreviewKeyDown += OnPreviewKeyDown;

        NewTabButton.Click += async (_, _) => await CreateTabAsync(InternalPages.StartUrl);
        TabScroller.PreviewMouseWheel += (_, e) =>
        {
            TabScroller.ScrollToHorizontalOffset(TabScroller.HorizontalOffset - e.Delta);
            e.Handled = true;
        };
        BackButton.Click += (_, _) => NavigateBack();
        ForwardButton.Click += (_, _) => NavigateForward();
        ReloadButton.Click += (_, _) => _activeTab?.View?.CoreWebView2?.Reload();
        AddressBox.KeyDown += OnAddressKeyDown;
        ShieldButton.Click += (_, _) => ToggleTrackingProtection();
        DownloadsButton.Click += (_, _) => OpenDownloads();
        UpdateButton.Click += async (_, _) => await InstallUpdateAsync();
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        CloseButton.Click += (_, _) => Close();
        StateChanged += (_, _) => UpdateWindowControls();
        UpdateWindowControls();
        InitializeMenu();

        _memoryTimer.Tick += async (_, _) => await SuspendInactiveTabsAsync();
        _memoryTimer.Start();
        _updateCheckTimer.Tick += async (_, _) => await CheckForUpdatesAsync(force: false);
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

            var options = new CoreWebView2EnvironmentOptions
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

            await CreateTabAsync(InternalPages.StartUrl);
            _ = CheckForUpdatesAsync(force: false);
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

    private async Task CreateTabAsync(string url)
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
            Width = 28,
            Height = 28,
            FontSize = 10,
            ToolTip = "Закрыть вкладку (Ctrl+W)"
        };
        DockPanel.SetDock(closeButton, Dock.Right);

        var header = new Button
        {
            Style = (Style)FindResource("SoftButton"),
            Content = new DockPanel { Children = { closeButton, title } },
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Width = 220,
            Height = 38,
            Margin = new Thickness(0, 0, 6, 0),
            Padding = new Thickness(16, 0, 5, 0),
            FontSize = 13.5
        };
        WindowChrome.SetIsHitTestVisibleInChrome(header, true);

        var tab = new BrowserTab(url, header, title);
        header.Click += async (_, _) => await ActivateTabAsync(tab);
        closeButton.Click += async (_, _) => await CloseTabAsync(tab);

        _tabs.Add(tab);
        TabBar.Children.Add(header);
        UpdateHeader(tab);
        AnimateEntrance(header, new TranslateTransform(), offset: 5);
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
        AddressBox.Text = InternalPages.GetAddress(tab.Url);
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
            view.CoreWebView2.Navigate(tab.Url);
        }

        // Another tab may have been selected while this one was starting.
        if (_activeTab != tab)
            return;

        tab.View.Visibility = Visibility.Visible;
        StartupMessage.Visibility = Visibility.Collapsed;
        UpdateNavigationButtons();
        tab.View.Focus();
    }

    private void ConfigureWebView(BrowserTab tab, CoreWebView2 core)
    {
        core.Profile.DefaultDownloadFolderPath = DownloadsPath;
        core.Profile.PreferredTrackingPreventionLevel = TrackingLevel;
        core.Settings.IsStatusBarEnabled = false;

        core.AddWebResourceRequestedFilter(InternalPages.Filter, CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
            args.Response = InternalPages.CreateResponse(
                _environment!, args.Request.Uri, new PagePalette(Theme), SearchTemplate);

        core.WebMessageReceived += async (_, args) =>
        {
            // Only the settings page may talk to the browser.
            if (InternalPages.IsSettings(args.Source))
                await HandleSettingsMessageAsync(core, args.WebMessageAsJson);
        };

        core.NavigationStarting += (_, args) =>
        {
            if (!_settings.HttpsOnlyEnabled || GetSecureUrl(args.Uri) is not { } secureUrl)
                return;

            // Cancel the insecure request before navigating to the TLS equivalent.
            // This also applies to redirects because WebView2 raises NavigationStarting for them.
            args.Cancel = true;
            Dispatcher.BeginInvoke(() =>
            {
                if (_tabs.Contains(tab))
                    core.Navigate(secureUrl);
            });
        };

        // SourceChanged and HistoryChanged also cover navigation inside a page (pushState, #anchors),
        // which never raises NavigationCompleted.
        core.SourceChanged += (_, _) =>
        {
            tab.Url = core.Source;
            if (_activeTab == tab && !AddressBox.IsKeyboardFocused)
                AddressBox.Text = InternalPages.GetAddress(tab.Url);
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
            // Pages restored from the back/forward cache keep the theme they were left with.
            SendTheme(core);
        };

        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (!string.IsNullOrWhiteSpace(args.Uri))
                Dispatcher.BeginInvoke(async () => await CreateTabAsync(args.Uri));
        };

        core.DownloadStarting += (_, args) => args.ResultFilePath = GetDownloadPath(args.DownloadOperation.Uri);

        core.ProcessFailed += (_, _) =>
        {
            if (_activeTab == tab)
                Title = "3rad — ошибка процесса страницы";
        };

        // Clicking a page does not close popups by itself: it belongs to another native window.
        tab.View!.GotFocus += (_, _) => AppMenu.IsOpen = false;

        if (!_extensionsChecked)
        {
            _extensionsChecked = true;
            _ = InstallExtensionsAsync(core.Profile);
        }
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
            await ActivateTabAsync(_tabs[Math.Min(index, _tabs.Count - 1)]);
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
        tab.Title = InternalPages.IsInternal(core.Source) && !InternalPages.IsSettings(core.Source)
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

    private void AnimateEntrance(UIElement element, TranslateTransform transform, double offset)
    {
        if (!_settings.AnimationsEnabled)
            return;

        element.RenderTransform = transform;
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(170);
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        transform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(offset, 0, duration) { EasingFunction = ease });
    }

    // ---- Navigation ----

    private void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        var value = AddressBox.Text.Trim();
        if (value.Length == 0 || _activeTab?.View is not { CoreWebView2: { } core } view)
            return;

        core.Navigate(ResolveAddress(value));
        view.Focus();
    }

    private string ResolveAddress(string value)
    {
        if (value.Equals(InternalPages.SettingsAddress, StringComparison.OrdinalIgnoreCase))
            return InternalPages.SettingsUrl;

        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            return absolute.AbsoluteUri;

        if (!value.Contains(' ') && value.Contains('.') &&
            Uri.TryCreate("https://" + value, UriKind.Absolute, out var probableUrl))
            return probableUrl.AbsoluteUri;

        return SearchEngines.BuildUrl(_settings.SearchEngine, Theme, value);
    }

    private static string? GetSecureUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp
            ? new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri.AbsoluteUri
            : null;

    private void NavigateBack()
    {
        if (_activeTab?.View?.CoreWebView2 is { CanGoBack: true } core)
            core.GoBack();
    }

    private void NavigateForward()
    {
        if (_activeTab?.View?.CoreWebView2 is { CanGoForward: true } core)
            core.GoForward();
    }

    private void UpdateNavigationButtons()
    {
        var core = _activeTab?.View?.CoreWebView2;
        BackButton.IsEnabled = core?.CanGoBack == true;
        ForwardButton.IsEnabled = core?.CanGoForward == true;
    }

    private string GetDownloadPath(string url)
    {
        var fileName = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? Path.GetFileName(uri.LocalPath) : "";
        if (string.IsNullOrWhiteSpace(fileName))
            fileName = "download";

        var destination = Path.Combine(DownloadsPath, fileName);
        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var index = 1; File.Exists(destination); index++)
            destination = Path.Combine(DownloadsPath, $"{name} ({index}){extension}");

        return destination;
    }

    private void OpenDownloads()
    {
        Directory.CreateDirectory(DownloadsPath);
        Process.Start(new ProcessStartInfo { FileName = DownloadsPath, UseShellExecute = true });
    }

    // ---- Settings ----

    private CoreWebView2TrackingPreventionLevel TrackingLevel => _settings.TrackingProtectionEnabled
        ? CoreWebView2TrackingPreventionLevel.Strict
        : CoreWebView2TrackingPreventionLevel.None;

    private string SearchTemplate => SearchEngines.GetTemplate(_settings.SearchEngine, Theme);

    private async Task OpenSettingsAsync(string section = "")
    {
        var url = InternalPages.SettingsUrl + section;
        var tab = _tabs.FirstOrDefault(item => InternalPages.IsSettings(item.Url))
                  ?? (InternalPages.IsInternal(_activeTab?.Url) ? _activeTab : null);
        if (tab?.View?.CoreWebView2 is not { } core)
        {
            await CreateTabAsync(url);
            return;
        }

        await ActivateTabAsync(tab);
        if (section.Length > 0 || !InternalPages.IsSettings(tab.Url))
            core.Navigate(url);
    }

    private async Task HandleSettingsMessageAsync(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        switch (root.GetProperty("type").GetString())
        {
            case "ready":
                core.PostWebMessageAsJson(BuildSettingsState());
                break;
            case "set":
                ChangeSetting(root.GetProperty("key").GetString(), root.GetProperty("value"));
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
        UpdateProtectionButton();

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
        extensions = _extensionStatuses,
        update = new { version = _availableUpdate?.Version, busy = _updateBusy, status = _updateStatus },
        settings = new
        {
            searchEngine = _settings.SearchEngine,
            themeId = Theme.Id,
            animationsEnabled = _settings.AnimationsEnabled,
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

    private async Task InstallExtensionsAsync(CoreWebView2Profile profile)
    {
        try
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "extensions");
            var installed = Path.Combine(_dataRoot, "Extensions");
            _extensionStatuses = await ExtensionManager.EnsureInstalledAsync(profile, bundled, installed);
        }
        catch (Exception ex)
        {
            _extensionStatuses = ["Ошибка установки расширений: " + ex.Message];
        }

        SendSettingsState();
    }

    // ---- Updates ----

    private void SetUpdateStatus(string status, bool busy)
    {
        _updateStatus = status;
        _updateBusy = busy;
        UpdateButton.Visibility = _availableUpdate is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateButton.IsEnabled = !busy;
        UpdateButton.ToolTip = status;
        SendSettingsState();
    }

    private void SetAvailableUpdate(UpdateManifest? manifest)
    {
        _availableUpdate = manifest;
        SetUpdateStatus(
            manifest is null ? "Установлена последняя версия" : $"Доступна версия {manifest.Version}",
            busy: false);
    }

    private async Task CheckForUpdatesAsync(bool force)
    {
        if (_updateBusy)
            return;

        if (!force && DateTime.UtcNow - _settings.LastUpdateCheckUtc < UpdateCheckInterval)
        {
            if (Version.TryParse(_settings.AvailableUpdateVersion, out var cachedVersion) &&
                !string.IsNullOrWhiteSpace(_settings.AvailableUpdateSha256) &&
                cachedVersion > UpdateService.CurrentVersion)
            {
                SetAvailableUpdate(new UpdateManifest(
                    cachedVersion.ToString(), _settings.AvailableUpdateSha256, "v" + cachedVersion));
            }
            return;
        }

        SetUpdateStatus("Проверяем обновления…", busy: true);
        try
        {
            var manifest = await _updateService.CheckForUpdateAsync();
            var update = manifest.ParsedVersion > UpdateService.CurrentVersion ? manifest : null;
            _settings.LastUpdateCheckUtc = DateTime.UtcNow;
            _settings.AvailableUpdateVersion = update?.Version;
            _settings.AvailableUpdateSha256 = update?.Sha256;
            _settings.Save(SettingsPath);
            SetAvailableUpdate(update);
        }
        catch (Exception ex)
        {
            SetUpdateStatus("Не удалось проверить обновления: " + ex.Message, busy: false);
        }
    }

    private async Task InstallUpdateAsync()
    {
        if (_updateBusy || _availableUpdate is not { } manifest)
            return;

        if (!DialogWindow.Show(this, $"Обновить 3rad до {manifest.Version}?",
                "После загрузки браузер закроется и откроется установщик. Профиль, cookies, история и настройки сохранятся.",
                accept: "Загрузить", cancel: "Не сейчас"))
            return;

        SetUpdateStatus($"Загружаем версию {manifest.Version}…", busy: true);
        try
        {
            var installerPath = Path.Combine(_dataRoot, "Updates", $"3rad-Setup-{manifest.Version}.exe");
            await _updateService.DownloadAndVerifyInstallerAsync(manifest, installerPath);

            if (DialogWindow.Show(this, "Обновление готово",
                    "Файл проверен по SHA-256. Браузер закроется, а Windows попросит подтвердить установку.",
                    accept: "Установить", cancel: "Позже"))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = installerPath,
                    UseShellExecute = true,
                    Verb = "runas"
                });
                Close();
                return;
            }
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // The user declined the UAC prompt; the update stays available.
        }
        catch (Exception ex)
        {
            DialogWindow.Show(this, "Обновление не установлено",
                "Текущая версия 3rad не изменена.\n\n" + ex.Message, accept: "Понятно");
        }

        SetAvailableUpdate(manifest);
    }

    // ---- Menu ----

    private void InitializeMenu()
    {
        AppMenu.CustomPopupPlacementCallback = PlaceMenu;
        MenuButton.Click += (_, _) => OpenMenu();
        Deactivated += (_, _) => AppMenu.IsOpen = false;

        // The press that closes the menu must not reopen it.
        AppMenu.Opened += (_, _) => MenuButton.IsHitTestVisible = false;
        AppMenu.Closed += (_, _) => MenuButton.IsHitTestVisible = true;
        MenuPanel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;

            e.Handled = true;
            AppMenu.IsOpen = false;
            MenuButton.Focus();
        };

        AddItem(MenuUpdate, () => _ = InstallUpdateAsync());
        AddItem(MenuNewTab, () => _ = CreateTabAsync(InternalPages.StartUrl));
        AddItem(MenuDownloads, OpenDownloads);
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
        MenuUpdate.Visibility = _availableUpdate is null ? Visibility.Collapsed : Visibility.Visible;
        MenuUpdate.Content = "Обновить до " + _availableUpdate?.Version;
        MenuTracking.IsChecked = _settings.TrackingProtectionEnabled;
        MenuMemory.IsChecked = _settings.MemorySaverEnabled;

        AppMenu.IsOpen = true;
        AnimateEntrance(MenuPanel, MenuOffset, offset: -10);
        MenuPanel.Focus();
    }

    // Aligns the visible panel (without its shadow margin) with the right edge of the button.
    private CustomPopupPlacement[] PlaceMenu(Size popup, Size target, Point offset)
    {
        const double shadowMargin = 24;
        const double gap = 8;
        var scale = target.Width / MenuButton.ActualWidth;
        return
        [
            new CustomPopupPlacement(
                new Point(
                    target.Width - popup.Width + shadowMargin * scale,
                    target.Height + (gap - shadowMargin) * scale),
                PopupPrimaryAxis.Horizontal)
        ];
    }

    // ---- Window ----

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
                _activeTab?.View?.CoreWebView2?.Reload();
                break;
            case (ModifierKeys.Alt, Key.Left):
                e.Handled = true;
                NavigateBack();
                break;
            case (ModifierKeys.Alt, Key.Right):
                e.Handled = true;
                NavigateForward();
                break;
            case (ModifierKeys.None, Key.Escape) when AddressBox.IsFocused:
                e.Handled = true;
                AddressBox.Text = InternalPages.GetAddress(_activeTab?.Url ?? string.Empty);
                _activeTab?.View?.Focus();
                break;
        }
    }
}
