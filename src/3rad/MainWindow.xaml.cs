using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using ThreeRad.Services;
using ThreeRad.Themes;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace ThreeRad;

public partial class MainWindow : Window
{
    private const string NewTabUrl = "3rad://newtab";
    private const string NewTabHtml = """
        <!doctype html>
        <html lang="ru">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1">
          <meta name="color-scheme" content="light dark">
          <title>Новая вкладка</title>
          <style>
            :root {
              color-scheme: __COLOR_SCHEME__;
              --page: __PAGE__;
              --glow: __GLOW__;
              --surface: __SURFACE__;
              --text: __TEXT__;
              --muted: __MUTED__;
              --stroke: __STROKE__;
              --accent: __ACCENT__;
            }
            * { box-sizing: border-box; }
            html, body { width: 100%; height: 100%; }
            body {
              margin: 0;
              display: grid;
              place-items: center;
              overflow: hidden;
              color: var(--text);
              font-family: "Segoe UI", Arial, sans-serif;
              background: radial-gradient(ellipse at 50% 30%, var(--glow), var(--page) 72%);
            }
            main {
              width: min(680px, calc(100vw - 40px));
              transform: translateY(-4vh);
            }
            .brand {
              margin: 0 0 34px;
              text-align: center;
              font-size: 46px;
              line-height: 1;
              font-weight: 650;
              letter-spacing: -2.8px;
              user-select: none;
            }
            form {
              height: 58px;
              display: flex;
              align-items: center;
              gap: 10px;
              padding: 6px 7px 6px 20px;
              border: 1px solid var(--stroke);
              border-radius: 19px;
              background: var(--surface);
              box-shadow: 0 12px 36px rgba(30, 42, 58, .08), inset 0 1px rgba(255,255,255,.42);
              backdrop-filter: blur(18px);
              transition: border-color .16s ease, box-shadow .16s ease, transform .16s ease;
            }
            form:focus-within {
              border-color: color-mix(in srgb, var(--accent) 46%, var(--stroke));
              box-shadow: 0 14px 40px rgba(30, 42, 58, .11), 0 0 0 3px color-mix(in srgb, var(--accent) 13%, transparent);
              transform: translateY(-1px);
            }
            input {
              min-width: 0;
              flex: 1;
              border: 0;
              outline: 0;
              background: transparent;
              color: var(--text);
              font: inherit;
              font-size: 16px;
            }
            input::placeholder { color: var(--muted); opacity: 1; }
            button {
              width: 44px;
              height: 44px;
              border: 0;
              border-radius: 14px;
              background: var(--accent);
              color: white;
              font: inherit;
              font-size: 22px;
              cursor: pointer;
              transition: filter .14s ease, transform .14s ease;
            }
            button:hover { filter: brightness(1.07); transform: translateY(-1px); }
            button:active { transform: scale(.97); }
            .hint {
              margin-top: 18px;
              color: var(--muted);
              text-align: center;
              font-size: 12px;
              letter-spacing: .15px;
            }
            @media (prefers-reduced-motion: reduce) {
              *, *::before, *::after { transition: none !important; }
            }
          </style>
        </head>
        <body>
          <main>
            <div class="brand">3rad</div>
            <form action="__SEARCH_ACTION__" method="get">
              <input name="q" type="search" placeholder="Поиск в интернете" aria-label="Поиск в интернете"
                     autocomplete="off" autofocus>
              <button type="submit" aria-label="Найти">↗</button>
            </form>
            <div class="hint">Введите запрос здесь или используйте адресную строку</div>
          </main>
        </body>
        </html>
        """;

    private string HomeUrl => NewTabUrl;
    private readonly string _dataRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "3rad");
    private readonly BrowserSettings _settings;
    private readonly List<BrowserTab> _tabs = new();
    private readonly DispatcherTimer _memoryTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private CoreWebView2Environment? _environment;
    private BrowserTab? _activeTab;
    private bool _extensionsChecked;
    private IReadOnlyList<string> _extensionStatuses = Array.Empty<string>();

    private string SettingsPath => Path.Combine(_dataRoot, "settings.json");
    private string ProfilePath => Path.Combine(_dataRoot, "Profile");
    private string DownloadsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyWindowBackdrop();
    }

    private void ApplyWindowBackdrop()
    {
        if (!WindowBackdrop.TryApply(this, ThemeService.IsDark(_settings.ThemeId), transient: false))
            Background = (Brush)Application.Current.Resources["WindowFallbackBackground"];
    }

    public MainWindow()
    {
        InitializeComponent();
        _settings = BrowserSettings.Load(SettingsPath);
        ThemeService.Apply(_settings.ThemeId);

        Loaded += OnLoaded;
        Closing += (_, _) => _settings.Save(SettingsPath);
        PreviewKeyDown += OnPreviewKeyDown;

        NewTabButton.Click += async (_, _) => await CreateTabAsync(HomeUrl);
        BackButton.Click += (_, _) => NavigateBack();
        ForwardButton.Click += (_, _) => NavigateForward();
        ReloadButton.Click += (_, _) => _activeTab?.View?.CoreWebView2?.Reload();
        AddressBox.KeyDown += OnAddressKeyDown;
        ShieldButton.Click += (_, _) => ToggleTrackingProtection();
        DownloadsButton.Click += (_, _) => OpenDownloads();
        MenuButton.Click += (_, _) => OpenMenu();
        MinimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeButton.Click += (_, _) =>
            WindowState = WindowState == WindowState.Maximized
                ? System.Windows.WindowState.Normal
                : System.Windows.WindowState.Maximized;
        CloseButton.Click += (_, _) => Close();
        StateChanged += (_, _) => UpdateWindowControls();
        UpdateWindowControls();

        foreach (var button in new[] { NewTabButton, BackButton, ForwardButton, ReloadButton, ShieldButton, DownloadsButton, MenuButton })
            AttachButtonMicroAnimation(button);

        _memoryTimer.Tick += async (_, _) => await EvictInactiveTabsAsync();
        _memoryTimer.Start();
        UpdateProtectionButton();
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

            StartupMessage.Visibility = Visibility.Collapsed;
            await CreateTabAsync(HomeUrl);
        }
        catch (Exception ex)
        {
            StartupMessage.Text = "Не удалось запустить WebView2. Установите Microsoft Edge WebView2 Runtime.\n" + ex.Message;
            MessageBox.Show(this,
                "Для работы 3rad нужен Microsoft Edge WebView2 Runtime.\n\n" + ex.Message,
                "3rad — ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task CreateTabAsync(string url)
    {
        if (_environment is null)
            return;

        var tab = new BrowserTab(url);
        var title = new TextBlock
        {
            Text = tab.Title,
            MaxWidth = 170,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 5, 0),
            FontSize = 12
        };
        tab.HeaderText = title;

        var selectButton = new Button
        {
            Content = title,
            Tag = tab,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand
        };
        selectButton.Click += async (_, _) => await ActivateTabAsync(tab);

        var closeButton = new Button
        {
            Content = "×",
            Tag = tab,
            Width = 25,
            Height = 25,
            Margin = new Thickness(2, 0, 3, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontSize = 16,
            Cursor = Cursors.Hand,
            ToolTip = "Закрыть вкладку"
        };
        closeButton.Click += async (_, _) => await CloseTabAsync(tab);

        var headerContent = new DockPanel();
        DockPanel.SetDock(closeButton, Dock.Right);
        headerContent.Children.Add(closeButton);
        headerContent.Children.Add(selectButton);

        tab.Header = new Border
        {
            Child = headerContent,
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            Margin = new Thickness(0, 0, 3, 0),
            Padding = new Thickness(2, 0, 1, 0)
        };
        WindowChrome.SetIsHitTestVisibleInChrome(tab.Header, true);
        WindowChrome.SetIsHitTestVisibleInChrome(selectButton, true);
        WindowChrome.SetIsHitTestVisibleInChrome(closeButton, true);

        _tabs.Add(tab);
        TabBar.Children.Add(tab.Header);
        AnimateTabEntrance(tab);
        await ActivateTabAsync(tab);
    }

    private async Task ActivateTabAsync(BrowserTab tab)
    {
        if (_environment is null || !_tabs.Contains(tab))
            return;

        _activeTab = tab;
        tab.LastActiveUtc = DateTime.UtcNow;

        // Keep initialized HwndHost controls in the same visual parent.
        // Re-parenting WebView2 controls between tabs can invalidate their native HWND.
        foreach (var child in BrowserHost.Children)
        {
            if (child is WebView2 inactiveView)
                inactiveView.Visibility = Visibility.Collapsed;
        }

        if (tab.View is null)
        {
            var view = new WebView2
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            tab.View = view;
            BrowserHost.Children.Add(view);

            try
            {
                await view.EnsureCoreWebView2Async(_environment);
                ConfigureWebView(tab, view);
            }
            catch (Exception ex)
            {
                BrowserHost.Children.Remove(view);
                view.Dispose();
                tab.View = null;
                StartupMessage.Text = "Не удалось инициализировать вкладку: " + ex.Message;
                StartupMessage.Visibility = Visibility.Visible;
                return;
            }
        }
        else if (!BrowserHost.Children.Contains(tab.View))
        {
            BrowserHost.Children.Add(tab.View);
        }

        tab.View.Visibility = Visibility.Visible;
        StartupMessage.Visibility = Visibility.Collapsed;
        UpdateSelectedTabHeaders();
        AddressBox.Text = GetAddressText(tab);
        UpdateNavigationButtons();

        if (tab.View?.CoreWebView2 is not null && tab.NeedsRestore)
        {
            tab.NeedsRestore = false;
            NavigateTab(tab, tab.View.CoreWebView2);
        }

        tab.View?.Focus();
    }

    private void ConfigureWebView(BrowserTab tab, WebView2 view)
    {
        var core = view.CoreWebView2;
        core.Profile.DefaultDownloadFolderPath = DownloadsPath;
        core.Profile.PreferredTrackingPreventionLevel = _settings.TrackingProtectionEnabled
            ? CoreWebView2TrackingPreventionLevel.Strict
            : CoreWebView2TrackingPreventionLevel.None;

        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.AreDefaultScriptDialogsEnabled = true;

        core.NavigationStarting += (_, args) =>
        {
            if (_settings.HttpsOnlyEnabled &&
                Uri.TryCreate(args.Uri, UriKind.Absolute, out var navigationUri) &&
                navigationUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                // Cancel the insecure request before navigating to the TLS equivalent.
                // This also applies to redirects because WebView2 raises NavigationStarting for them.
                args.Cancel = true;
                var secureUri = new UriBuilder(navigationUri)
                {
                    Scheme = Uri.UriSchemeHttps,
                    Port = -1
                }.Uri;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_tabs.Contains(tab) && tab.View == view)
                        core.Navigate(secureUri.AbsoluteUri);
                }));
                return;
            }

            if (IsBlankDocument(args.Uri))
            {
                tab.Url = NewTabUrl;
                if (_activeTab == tab)
                    AddressBox.Text = string.Empty;
            }
            else
            {
                tab.Url = args.Uri;
                if (_activeTab == tab)
                    AddressBox.Text = GetAddressText(tab);
            }
        };

        core.NavigationCompleted += (_, args) =>
        {
            if (_activeTab != tab)
                return;

            if (tab.Url == NewTabUrl && IsBlankDocument(core.Source))
            {
                tab.Title = "Новая вкладка";
                if (_activeTab == tab)
                {
                    AddressBox.Text = string.Empty;
                    Title = "3rad — Новая вкладка";
                }
            }
            else
            {
                tab.Url = core.Source;
                tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? tab.Url : core.DocumentTitle;
                AddressBox.Text = GetAddressText(tab);
                if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    Title = "3rad — не удалось загрузить страницу";
                else
                    Title = $"3rad — {tab.Title}";
            }

            UpdateHeader(tab);
            UpdateNavigationButtons();
        };

        core.DocumentTitleChanged += (_, _) =>
        {
            tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "Новая вкладка" : core.DocumentTitle;
            UpdateHeader(tab);
            if (_activeTab == tab)
                Title = $"3rad — {tab.Title}";
        };

        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (!string.IsNullOrWhiteSpace(args.Uri))
                Dispatcher.BeginInvoke(new Action(async () => await CreateTabAsync(args.Uri)));
        };

        core.DownloadStarting += (_, args) =>
        {
            var fileName = "download";
            if (Uri.TryCreate(args.DownloadOperation.Uri, UriKind.Absolute, out var downloadUri))
                fileName = Path.GetFileName(downloadUri.LocalPath);

            if (string.IsNullOrWhiteSpace(fileName))
                fileName = "download";

            var destination = Path.Combine(DownloadsPath, fileName);
            var name = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            var index = 1;
            while (File.Exists(destination))
            {
                destination = Path.Combine(DownloadsPath, $"{name} ({index++}){extension}");
            }
            args.ResultFilePath = destination;
        };

        core.ProcessFailed += (_, _) =>
        {
            if (_activeTab == tab)
                Title = "3rad — ошибка процесса страницы";
        };

        if (!_extensionsChecked)
        {
            _extensionsChecked = true;
            _ = InstallExtensionsAsync(core.Profile);
        }

        if (tab.NeedsRestore || string.IsNullOrWhiteSpace(core.Source) || core.Source == "about:blank")
        {
            tab.NeedsRestore = false;
            NavigateTab(tab, core);
        }
        else if (!string.IsNullOrWhiteSpace(tab.Url) && core.Source != tab.Url)
        {
            core.Navigate(tab.Url);
        }

        UpdateProtectionButton();
    }

    private string BuildNewTabHtml()
    {
        var dark = ThemeService.IsDark(_settings.ThemeId);
        return NewTabHtml
            .Replace("__SEARCH_ACTION__", _settings.SearchEngine == "brave"
                ? "https://search.brave.com/search"
                : "https://duckduckgo.com/")
            .Replace("__COLOR_SCHEME__", dark ? "dark" : "light")
            .Replace("__PAGE__", dark ? "#171b21" : "#eef1f5")
            .Replace("__GLOW__", dark ? "#29313c" : "#ffffff")
            .Replace("__SURFACE__", dark ? "rgba(36, 43, 53, .88)" : "rgba(255, 255, 255, .86)")
            .Replace("__TEXT__", dark ? "#edf1f6" : "#303844")
            .Replace("__MUTED__", dark ? "#a2adba" : "#778392")
            .Replace("__STROKE__", dark ? "rgba(255,255,255,.12)" : "rgba(42, 57, 75, .12)")
            .Replace("__ACCENT__", dark ? "#647f9b" : "#7189a3");
    }

    private static bool IsBlankDocument(string? source) =>
        string.IsNullOrWhiteSpace(source) ||
        source.Equals("about:blank", StringComparison.OrdinalIgnoreCase);

    private static string GetAddressText(BrowserTab? tab) =>
        tab is null || tab.Url == NewTabUrl ? string.Empty : tab.Url;

    private void NavigateTab(BrowserTab tab, CoreWebView2 core)
    {
        if (tab.Url == NewTabUrl)
            core.NavigateToString(BuildNewTabHtml());
        else
            core.Navigate(tab.Url);
    }

    private void UpdateWindowControls()
    {
        var maximized = WindowState == System.Windows.WindowState.Maximized;
        MaximizeButton.Content = maximized ? "❐" : "□";
        MaximizeButton.ToolTip = maximized ? "Восстановить" : "Развернуть";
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
            _extensionStatuses = new[] { "Ошибка установки расширений: " + ex.Message };
        }
    }

    private async Task NavigateAsync(string input)
    {
        var value = input.Trim();
        if (string.IsNullOrWhiteSpace(value))
            return;

        string target;
        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
        {
            target = absolute.ToString();
        }
        else if (!value.Contains(' ') && value.Contains('.') &&
                 Uri.TryCreate("https://" + value, UriKind.Absolute, out var probableUrl))
        {
            target = probableUrl.ToString();
        }
        else
        {
            target = BuildSearchUrl(value);
        }

        AddressBox.Text = target;
        _activeTab?.View?.CoreWebView2?.Navigate(target);
    }

    private async void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        await NavigateAsync(AddressBox.Text);
    }

    private void NavigateBack()
    {
        if (_activeTab?.View?.CoreWebView2?.CanGoBack == true)
            _activeTab.View.CoreWebView2.GoBack();
    }

    private void NavigateForward()
    {
        if (_activeTab?.View?.CoreWebView2?.CanGoForward == true)
            _activeTab.View.CoreWebView2.GoForward();
    }

    private void UpdateNavigationButtons()
    {
        BackButton.IsEnabled = _activeTab?.View?.CoreWebView2?.CanGoBack == true;
        ForwardButton.IsEnabled = _activeTab?.View?.CoreWebView2?.CanGoForward == true;
        ReloadButton.IsEnabled = _activeTab?.View?.CoreWebView2 is not null;
    }

    private void UpdateSelectedTabHeaders()
    {
        foreach (var tab in _tabs)
        {
            if (tab.Header is not null)
            {
                tab.Header.Background = (Brush)Application.Current.Resources[
                    tab == _activeTab ? "ActiveTabBackground" : "InactiveTabBackground"];
                tab.Header.BorderBrush = (Brush)Application.Current.Resources["AccentBrush"];
                tab.Header.BorderThickness = tab == _activeTab
                    ? new Thickness(0, 0, 0, 2)
                    : new Thickness(0);
            }
        }
    }

    private void AttachButtonMicroAnimation(Button button)
    {
        var transform = new ScaleTransform(1, 1);
        button.RenderTransformOrigin = new Point(0.5, 0.5);
        button.RenderTransform = transform;

        button.MouseEnter += (_, _) => AnimateButtonScale(transform, 1.055);
        button.MouseLeave += (_, _) => AnimateButtonScale(transform, 1.0);
    }

    private void AnimateButtonScale(ScaleTransform transform, double value)
    {
        if (!_settings.AnimationsEnabled)
            return;

        var animation = new System.Windows.Media.Animation.DoubleAnimation(
            value, TimeSpan.FromMilliseconds(95))
        {
            EasingFunction = new System.Windows.Media.Animation.QuadraticEase
            {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
            }
        };
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    private void AnimateTabEntrance(BrowserTab tab)
    {
        if (!_settings.AnimationsEnabled || tab.Header is null)
            return;

        var header = tab.Header;
        header.Opacity = 0;
        header.RenderTransform = new TranslateTransform(0, 5);

        header.BeginAnimation(OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new System.Windows.Media.Animation.QuadraticEase
                {
                    EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
                }
            });

        if (header.RenderTransform is TranslateTransform transform)
        {
            transform.BeginAnimation(TranslateTransform.YProperty,
                new System.Windows.Media.Animation.DoubleAnimation(5, 0, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new System.Windows.Media.Animation.QuadraticEase
                    {
                        EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
                    }
                });
        }
    }

    private void ApplyAppearance()
    {
        ThemeService.Apply(_settings.ThemeId);
        ApplyWindowBackdrop();
        UpdateSelectedTabHeaders();
        UpdateProtectionButton();
    }

    private void OpenThemeStore()
    {
        var store = new ThemeStoreWindow(_settings.ThemeId, _settings.AnimationsEnabled)
        {
            Owner = this
        };

        if (store.ShowDialog() == true)
        {
            _settings.ThemeId = store.SelectedThemeId;
            _settings.Save(SettingsPath);
            ApplyAppearance();
        }
    }

    private void UpdateHeader(BrowserTab tab)
    {
        if (tab.HeaderText is null)
            return;

        var text = string.IsNullOrWhiteSpace(tab.Title) ? "Новая вкладка" : tab.Title;
        tab.HeaderText.Text = text;
        tab.HeaderText.ToolTip = text;
    }

    private async Task CloseTabAsync(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
            return;

        if (tab.View is not null)
        {
            if (BrowserHost.Children.Contains(tab.View))
                BrowserHost.Children.Remove(tab.View);
            tab.View.Dispose();
            tab.View = null;
        }

        if (tab.Header is not null)
            TabBar.Children.Remove(tab.Header);
        _tabs.Remove(tab);

        if (_tabs.Count == 0)
        {
            Close();
            return;
        }

        if (_activeTab == tab)
        {
            _activeTab = null;
            var next = _tabs[Math.Min(index, _tabs.Count - 1)];
            await ActivateTabAsync(next);
        }
        else
        {
            UpdateSelectedTabHeaders();
        }
    }

    private async Task EvictInactiveTabsAsync()
    {
        if (!_settings.MemorySaverEnabled)
            return;

        var now = DateTime.UtcNow;
        foreach (var tab in _tabs.ToArray())
        {
            if (tab == _activeTab || tab.View is null)
                continue;

            if ((now - tab.LastActiveUtc).TotalSeconds < _settings.MemorySaverIdleSeconds)
                continue;

            try
            {
                var viewSource = tab.View.Source?.ToString();
                if (!(tab.Url == NewTabUrl && IsBlankDocument(viewSource)))
                    tab.Url = viewSource ?? tab.Url;

                if (tab.View.CoreWebView2 is not null)
                {
                    var coreSource = tab.View.CoreWebView2.Source;
                    if (!(tab.Url == NewTabUrl && IsBlankDocument(coreSource)))
                    {
                        tab.Title = tab.View.CoreWebView2.DocumentTitle;
                        tab.Url = coreSource;
                    }
                }

                if (BrowserHost.Children.Contains(tab.View))
                    BrowserHost.Children.Remove(tab.View);

                tab.View.Dispose();
                tab.View = null;
                tab.NeedsRestore = true;
                UpdateHeader(tab);
            }
            catch
            {
                // A failed eviction should not affect the active tab or browser session.
            }
        }

        await Task.CompletedTask;
    }

    private string BuildSearchUrl(string query)
    {
        var encoded = Uri.EscapeDataString(query);
        return _settings.SearchEngine switch
        {
            "brave" => "https://search.brave.com/search?q=" + encoded,
            _ => "https://duckduckgo.com/?q=" + encoded
        };
    }

    private void OpenSettings()
    {
        var window = new SettingsWindow(_settings, ApplyAppearance) { Owner = this };
        if (window.ShowDialog() == true)
        {
            _settings.Save(SettingsPath);
            ApplySettings();
            ApplyAppearance();
        }
    }

    private void ApplySettings()
    {
        var level = _settings.TrackingProtectionEnabled
            ? CoreWebView2TrackingPreventionLevel.Strict
            : CoreWebView2TrackingPreventionLevel.None;

        foreach (var tab in _tabs)
        {
            var core = tab.View?.CoreWebView2;
            if (core is null)
                continue;

            core.Profile.PreferredTrackingPreventionLevel = level;

            if (_settings.HttpsOnlyEnabled &&
                Uri.TryCreate(core.Source, UriKind.Absolute, out var currentUri) &&
                currentUri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                var secureUri = new UriBuilder(currentUri)
                {
                    Scheme = Uri.UriSchemeHttps,
                    Port = -1
                }.Uri;
                core.Navigate(secureUri.AbsoluteUri);
            }
        }

        UpdateProtectionButton();
    }

    private void ToggleTrackingProtection()
    {
        _settings.TrackingProtectionEnabled = !_settings.TrackingProtectionEnabled;
        _settings.Save(SettingsPath);
        ApplySettings();
    }

    private void UpdateProtectionButton()
    {
        ShieldButton.Content = _settings.TrackingProtectionEnabled ? "🛡" : "○";
        ShieldButton.ToolTip = _settings.TrackingProtectionEnabled
            ? "Защита от трекеров включена (Strict)"
            : "Защита от трекеров выключена";
    }

    private void OpenDownloads()
    {
        Directory.CreateDirectory(DownloadsPath);
        Process.Start(new ProcessStartInfo
        {
            FileName = DownloadsPath,
            UseShellExecute = true
        });
    }

    private void OpenMenu()
    {
        var menu = new ContextMenu();

        var settings = new MenuItem { Header = "Настройки…" };
        settings.Click += (_, _) => OpenSettings();
        menu.Items.Add(settings);

        var themes = new MenuItem { Header = "Магазин тем…" };
        themes.Click += (_, _) => OpenThemeStore();
        menu.Items.Add(themes);
        menu.Items.Add(new Separator());

        var tracking = new MenuItem
        {
            Header = "Строгая защита от отслеживания",
            IsCheckable = true,
            IsChecked = _settings.TrackingProtectionEnabled
        };
        tracking.Click += (_, _) => ToggleTrackingProtection();
        menu.Items.Add(tracking);

        var memory = new MenuItem
        {
            Header = $"Выгружать неактивные вкладки ({_settings.MemorySaverIdleSeconds} сек.)",
            IsCheckable = true,
            IsChecked = _settings.MemorySaverEnabled
        };
        memory.Click += (_, _) =>
        {
            _settings.MemorySaverEnabled = memory.IsChecked;
            _settings.Save(SettingsPath);
        };
        menu.Items.Add(memory);

        menu.Items.Add(new Separator());
        var extensions = new MenuItem { Header = "Встроенные расширения…" };
        extensions.Click += (_, _) =>
        {
            var report = _extensionStatuses.Count == 0
                ? "Расширения ещё проверяются или пакеты не были включены в сборку."
                : string.Join(Environment.NewLine, _extensionStatuses);
            MessageBox.Show(this, report, "3rad — расширения", MessageBoxButton.OK, MessageBoxImage.Information);
        };
        menu.Items.Add(extensions);

        var about = new MenuItem { Header = "О 3rad" };
        about.Click += (_, _) => MessageBox.Show(this,
            "3rad — лёгкий браузер на Chromium / WebView2.\n\nSponsorBlock · uBlock Origin Lite · Tracking Prevention",
            "О браузере", MessageBoxButton.OK, MessageBoxImage.Information);
        menu.Items.Add(about);

        MenuButton.ContextMenu = menu;
        menu.PlacementTarget = MenuButton;
        menu.IsOpen = true;
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.L:
                    AddressBox.Focus();
                    AddressBox.SelectAll();
                    e.Handled = true;
                    return;
                case Key.T:
                    await CreateTabAsync(HomeUrl);
                    e.Handled = true;
                    return;
                case Key.W:
                    if (_activeTab is not null)
                        await CloseTabAsync(_activeTab);
                    e.Handled = true;
                    return;
                case Key.R:
                    _activeTab?.View?.CoreWebView2?.Reload();
                    e.Handled = true;
                    return;
                case Key.Tab:
                    SwitchTab(Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift) ? -1 : 1);
                    e.Handled = true;
                    return;
                case Key.OemComma:
                    OpenSettings();
                    e.Handled = true;
                    return;
            }
        }

        if (e.Key == Key.F5)
        {
            _activeTab?.View?.CoreWebView2?.Reload();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && AddressBox.IsFocused)
        {
            AddressBox.Text = GetAddressText(_activeTab);
            BrowserHost.Focus();
        }
        else if (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            NavigateBack();
            e.Handled = true;
        }
        else if (e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            NavigateForward();
            e.Handled = true;
        }
    }

    private void SwitchTab(int delta)
    {
        if (_tabs.Count < 2 || _activeTab is null)
            return;

        var current = _tabs.IndexOf(_activeTab);
        var next = (current + delta + _tabs.Count) % _tabs.Count;
        _ = ActivateTabAsync(_tabs[next]);
    }
}
