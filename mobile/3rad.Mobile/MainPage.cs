using System.Text.Json;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Storage;
using ThreeRad.Shared;
using ThreeRad.Sync;

namespace ThreeRad.Mobile;

public sealed class MainPage : ContentPage
{
    private const int MaximumTabs = 12;
    private readonly Entry _address;
    private readonly VerticalStackLayout _addressSuggestions;
    private readonly HorizontalStackLayout _tabsStrip;
    private readonly Grid _browserHost;
    private readonly Label _status;
    private readonly List<View> _scalableChrome = [];
    private readonly Button _backButton;
    private readonly Button _forwardButton;
    private readonly Button _autofillButton;
    private readonly Button _bookmarkButton;
    private readonly List<MobileBrowserTab> _tabs = [];
    private readonly MobileHistoryStore _historyStore = new();
    private readonly MobileSessionStore _sessionStore = new();
    private readonly MobileSitePermissionStore _sitePermissionStore = new();
    private readonly MobilePasswordVault _passwordVault = new();
    private readonly MobileBookmarkStore _bookmarkStore = new();
    private MobileBrowserSettings _settings = MobileBrowserSettings.Load();
    private MobileBrowserTab? _activeTab;
    private bool _restoring;
    private bool _sessionRestoreBlocked;
    private bool _bookmarksReady;
    private string? _bookmarkStoreError;
    private CancellationTokenSource? _addressSuggestionCancellation;
    private bool _suppressAddressSuggestions;

    public MainPage()
    {
        Title = "3rad";
        MobilePopupRouter.NewTabRequested += url =>
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (IsRestorableUrl(url))
                    _ = CreateTabAsync(url, activate: true);
            });
#if ANDROID
        MobileMemoryPressure.Pressed += level =>
            MainThread.BeginInvokeOnMainThread(() => _ = OnMemoryPressureAsync(level));
#endif
        NavigationPage.SetHasNavigationBar(this, false);
        BackgroundColor = Color.FromArgb("#101116");

        _address = new Entry
        {
            Placeholder = "Адрес или поисковый запрос",
            TextColor = Colors.White,
            PlaceholderColor = Color.FromArgb("#9296a2"),
            BackgroundColor = Color.FromArgb("#252830"),
            ReturnType = ReturnType.Go,
            ClearButtonVisibility = ClearButtonVisibility.WhileEditing,
            FontSize = 14,
            HorizontalOptions = LayoutOptions.Fill
        };

        _backButton = CreateToolbarButton("icon_back.svg", "Назад");
        _forwardButton = CreateToolbarButton("icon_forward.svg", "Вперёд");
        var reload = CreateToolbarButton("icon_reload.svg", "Обновить");
        var newTab = CreateToolbarButton("icon_plus.svg", "Новая вкладка");
        _autofillButton = CreateToolbarButton("icon_key.svg", "Заполнить сохранённый пароль");
        _autofillButton.IsVisible = false;
        _bookmarkButton = CreateToolbarButton("icon_star.svg", "Добавить закладку");
        var history = CreateActionButton("icon_history.svg", "История");
        var downloads = CreateActionButton("icon_download.svg", "Загрузки");
        var settings = CreateActionButton("icon_settings.svg", "Настройки");
        var sync = CreateActionButton("icon_sync.svg", "Синхронизация");
#if !ANDROID
        sync.IsVisible = false;
#endif
        var store = CreateActionButton("icon_store.svg", "Приложения");
        var import = CreateActionButton("icon_transfer.svg", "Перенос данных");

        // Mirror the desktop browser hierarchy while adapting its controls to touch:
        // navigation controls first, then a rounded address field and secondary actions.
        var navigationRow = new Grid
        {
            Padding = new Thickness(12, 8, 12, 4),
            ColumnSpacing = 8,
            BackgroundColor = Color.FromArgb("#191b22")
        };
        navigationRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        navigationRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        navigationRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        navigationRow.Add(_backButton, 0, 0);
        navigationRow.Add(_forwardButton, 1, 0);
        navigationRow.Add(reload, 2, 0);

        var addressRow = new Grid
        {
            Padding = new Thickness(12, 5, 12, 7),
            ColumnSpacing = 7,
            BackgroundColor = Color.FromArgb("#191b22")
        };
        addressRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        addressRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        addressRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        addressRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        _address.BackgroundColor = Colors.Transparent;
        _address.HeightRequest = 42;
        _address.Margin = 0;
        _address.TextColor = Colors.White;
        _address.FontSize = 14;
        var addressPill = new Border
        {
            Padding = new Thickness(11, 0),
            Stroke = Color.FromArgb("#363c4a"),
            StrokeThickness = 1,
            BackgroundColor = Color.FromArgb("#20242e"),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
            Content = _address
        };
        addressRow.Add(addressPill, 0, 0);
        addressRow.Add(_autofillButton, 1, 0);
        addressRow.Add(_bookmarkButton, 2, 0);
        addressRow.Add(newTab, 3, 0);

        _addressSuggestions = new VerticalStackLayout
        {
            IsVisible = false,
            Spacing = 2,
            Padding = new Thickness(12, 0, 12, 8),
            BackgroundColor = Color.FromArgb("#191b22")
        };
        var addressSection = new VerticalStackLayout
        {
            Spacing = 0,
            BackgroundColor = Color.FromArgb("#191b22"),
            Children = { addressRow, _addressSuggestions }
        };

        var actions = new HorizontalStackLayout { Spacing = 7, Padding = new Thickness(12, 5) };
        actions.Children.Add(history);
        actions.Children.Add(downloads);
        actions.Children.Add(store);
        actions.Children.Add(import);
        actions.Children.Add(sync);
        actions.Children.Add(settings);
        var actionsScroller = new ScrollView
        {
            Orientation = ScrollOrientation.Horizontal,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
            VerticalScrollBarVisibility = ScrollBarVisibility.Never,
            Content = actions,
            BackgroundColor = Color.FromArgb("#14171e"),
            HeightRequest = 64
        };

        _tabsStrip = new HorizontalStackLayout { Spacing = 6, Padding = new Thickness(8, 5) };
        var tabsScroller = new ScrollView
        {
            Orientation = ScrollOrientation.Horizontal,
            Content = _tabsStrip,
            BackgroundColor = Color.FromArgb("#15171c"),
            HeightRequest = 46
        };

        _browserHost = new Grid { BackgroundColor = Color.FromArgb("#101116") };
        _status = new Label
        {
            Text = "3rad · готов",
            FontSize = 11,
            TextColor = Color.FromArgb("#9ca0ad"),
            Padding = new Thickness(12, 5),
            BackgroundColor = Color.FromArgb("#1b1e25")
        };

        var root = new Grid { RowSpacing = 0 };
        root.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        root.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        root.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        root.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        root.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        root.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        root.Add(navigationRow, 0, 0);
        root.Add(addressSection, 0, 1);
        root.Add(actionsScroller, 0, 2);
        root.Add(tabsScroller, 0, 3);
        root.Add(_browserHost, 0, 4);
        root.Add(_status, 0, 5);
        _scalableChrome.AddRange([navigationRow, addressSection, actionsScroller, tabsScroller, _status]);
        ApplyUiScale();
        Content = root;

        _backButton.Clicked += (_, _) =>
        {
            if (_activeTab?.Browser?.CanGoBack == true)
                _activeTab.Browser.GoBack();
        };
        _forwardButton.Clicked += (_, _) =>
        {
            if (_activeTab?.Browser?.CanGoForward == true)
                _activeTab.Browser.GoForward();
        };
        reload.Clicked += (_, _) => _activeTab?.Browser?.Reload();
        newTab.Clicked += async (_, _) => await CreateTabAsync("https://zmlsaggg.github.io/3rad/");
        _address.Completed += (_, _) => NavigateAddress();
        _address.TextChanged += async (_, e) =>
        {
            if (!_suppressAddressSuggestions)
                await RefreshAddressSuggestionsAsync(e.NewTextValue);
        };
        _address.Focused += async (_, _) =>
        {
            _address.CursorPosition = 0;
            _address.SelectionLength = _address.Text?.Length ?? 0;
            if (!_suppressAddressSuggestions)
                await RefreshAddressSuggestionsAsync(_address.Text);
        };
        _address.Unfocused += (_, _) =>
        {
            CancelAddressSuggestions();
            _addressSuggestions.IsVisible = false;
        };
        history.Clicked += async (_, _) => await OpenHistoryAsync();
        downloads.Clicked += async (_, _) => await OpenDownloadsAsync();
        settings.Clicked += async (_, _) => await OpenSettingsAsync();
        import.Clicked += async (_, _) => await OpenDataTransferAsync();
        _autofillButton.Clicked += async (_, _) => await FillSavedCredentialAsync();
        _bookmarkButton.Clicked += (_, _) => ToggleCurrentBookmark();
        sync.Clicked += async (_, _) =>
        {
            var masterPassword = await MobileSyncPasswordPage.ShowAsync(this);
            if (!string.IsNullOrEmpty(masterPassword))
                await SyncDevicesAsync(masterPassword);
        };
        store.Clicked += async (_, _) => await OpenStoreAsync();
        MobileDownloadService.DownloadFailed += message =>
            Dispatcher.Dispatch(async () => await DisplayAlertAsync("Загрузка не началась", message, "Понятно"));

        Appearing += async (_, _) =>
        {
            if (_tabs.Count == 0)
                await RestoreSessionAsync();
        };
#if ANDROID
        MainActivity.BrowserAppActiveChanged += OnApplicationActivityChanged;
        MobileSitePermissionPrompt.RequestAsync = RequestSitePermissionAsync;
#endif
    }

    private static Button CreateToolbarButton(string icon, string hint)
    {
        var button = new Button
        {
            ImageSource = ImageSource.FromFile(icon),
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 9,
            CornerRadius = 13,
            BackgroundColor = Color.FromArgb("#2b2f39")
        };
        SemanticProperties.SetDescription(button, hint);
        return button;
    }

    // Startup must reach a usable browser quickly. Heavy work (filter-list parsing, secure-storage
    // key creation on first launch) is bounded by timeouts and never blocks the first tab for long.
    private async Task RestoreSessionAsync()
    {
        if (_restoring)
            return;
        _restoring = true;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            // Filter lists keep loading in the background; wait at most 1.5 s so the first page
            // is usually filtered without delaying the window.
            var filtersReady = Task.WhenAny(MobilePrivacyPlatform.PrepareAsync(), Task.Delay(TimeSpan.FromSeconds(1.5)));

            var bookmarksReady = LoadBookmarksSafeAsync();
            var sessionLoad = LoadSessionSafeAsync();
            await Task.WhenAll(filtersReady, bookmarksReady, sessionLoad);
            StartupTrace("state ready", clock);

            var (sessionUrls, sessionError) = await sessionLoad;
            if (sessionError is not null)
            {
                // Never overwrite an unreadable encrypted session with a fresh empty session.
                _sessionRestoreBlocked = true;
                await DisplayAlertAsync(
                    "Сессия вкладок недоступна",
                    sessionError.Message + "\n\nФайл сессии сохранён без изменений. Вы можете продолжить просмотр, но текущая сессия не будет перезаписана.",
                    "Понятно");
            }

            var urls = (_settings.RestoreTabsOnStartup ? sessionUrls : new List<string>())
                .Where(IsRestorableUrl)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaximumTabs)
                .ToList();
            if (urls.Count == 0)
                urls.Add("https://zmlsaggg.github.io/3rad/");

            foreach (var url in urls)
                await CreateTabAsync(url, activate: false);

            // Let the first MAUI frame settle before creating the native Chromium view.
            await Task.Delay(200);
            if (_tabs.Count > 0)
                await SelectTabAsync(_tabs[^1]);
            StartupTrace("first tab selected", clock);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("3rad startup failed: " + ex);
            _status.Text = "Не удалось восстановить вкладки";
            await DisplayAlertAsync("Ошибка запуска 3rad", ex.Message, "Понятно");
        }
        finally { _restoring = false; }
    }

    private async Task LoadBookmarksSafeAsync()
    {
        try
        {
            await _bookmarkStore.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(10));
            _bookmarksReady = true;
        }
        catch (Exception bookmarkError)
        {
            // A damaged, locked or slow bookmark store must never prevent the browser from opening.
            _bookmarkStoreError = bookmarkError.Message;
            _bookmarksReady = false;
        }
    }

    private async Task<(List<string> Urls, Exception? Error)> LoadSessionSafeAsync()
    {
        try
        {
            var urls = (await _sessionStore.LoadAsync().WaitAsync(TimeSpan.FromSeconds(10))).ToList();
            return (urls, null);
        }
        catch (Exception error)
        {
            return (new List<string>(), error);
        }
    }

    private static void StartupTrace(string stage, System.Diagnostics.Stopwatch clock) =>
        System.Diagnostics.Debug.WriteLine($"3rad startup: {stage} at {clock.ElapsedMilliseconds} ms");

    private static bool IsRestorableUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !uri.Host.EndsWith(".onion", StringComparison.OrdinalIgnoreCase);

    private async Task CreateTabAsync(string url, bool activate = true)
    {
        if (_tabs.Count >= MaximumTabs)
        {
            await DisplayAlertAsync("Вкладки", $"Можно открыть не более {MaximumTabs} вкладок.", "Понятно");
            return;
        }

        var tab = new MobileBrowserTab(url);
        _tabs.Add(tab);
        RefreshTabsStrip();

        if (activate)
            await SelectTabAsync(tab);

        await SaveSessionAsync();
    }

    private async Task SelectTabAsync(MobileBrowserTab tab)
    {
        if (!_tabs.Contains(tab))
            return;

        _activeTab = tab;
        try { EnsureBrowser(tab); }
        catch (Exception ex)
        {
            _status.Text = "Не удалось создать WebView: " + ex.Message;
            return;
        }

#if ANDROID
        // Fire-and-forget: media probing runs JavaScript in pages and must not hold up tab selection.
        _ = SafeRefreshAndroidTabLifecycleAsync();
#endif
        foreach (var item in _tabs)
            if (item.Browser is not null)
                item.Browser.IsVisible = item == tab;

        _address.Text = tab.Url;
        _backButton.IsEnabled = tab.Browser?.CanGoBack == true;
        _forwardButton.IsEnabled = tab.Browser?.CanGoForward == true;
        _status.Text = string.IsNullOrWhiteSpace(tab.Title) ? "3rad" : tab.Title;
        UpdateBookmarkButton(tab);
        _autofillButton.IsVisible = false;
        RefreshTabsStrip();
    }

    private void RefreshTabsStrip()
    {
        _tabsStrip.Children.Clear();
        foreach (var tab in _tabs)
        {
            var active = tab == _activeTab;
            var title = string.IsNullOrWhiteSpace(tab.Title) ? "Новая вкладка" : tab.Title;
            if (title.Length > 19) title = title[..18] + "…";
            var initial = Uri.TryCreate(tab.Url, UriKind.Absolute, out var tabUri) &&
                          !string.IsNullOrWhiteSpace(tabUri.Host)
                ? tabUri.Host[0].ToString().ToUpperInvariant()
                : "3";

            var favicon = new Border
            {
                WidthRequest = 25,
                HeightRequest = 25,
                StrokeThickness = 0,
                BackgroundColor = active
                    ? Color.FromArgb("#514BB1")
                    : Color.FromArgb("#343A48"),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
                Content = new Label
                {
                    Text = initial,
                    FontSize = 12,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = Colors.White,
                    HorizontalTextAlignment = TextAlignment.Center,
                    VerticalTextAlignment = TextAlignment.Center
                }
            };

            var titleLabel = new Label
            {
                Text = title,
                FontSize = 12,
                FontAttributes = active ? FontAttributes.Bold : FontAttributes.None,
                TextColor = active ? Colors.White : Color.FromArgb("#B8BECA"),
                LineBreakMode = LineBreakMode.TailTruncation,
                VerticalTextAlignment = TextAlignment.Center,
                MaxLines = 1,
                WidthRequest = 105
            };

            var close = new Button
            {
                Text = "×",
                FontSize = 16,
                WidthRequest = 27,
                HeightRequest = 30,
                Padding = 0,
                CornerRadius = 9,
                BackgroundColor = Colors.Transparent,
                TextColor = active ? Color.FromArgb("#D8D5FF") : Color.FromArgb("#8991A0")
            };
            close.Clicked += async (_, _) => await CloseTabAsync(tab);

            var content = new HorizontalStackLayout
            {
                Spacing = 8,
                Padding = new Thickness(9, 0, 5, 0),
                VerticalOptions = LayoutOptions.Center,
                Children = { favicon, titleLabel, close }
            };
            var item = new Border
            {
                WidthRequest = 180,
                HeightRequest = 42,
                Margin = new Thickness(0, 0, 5, 0),
                Padding = 0,
                Stroke = active ? Color.FromArgb("#625BCE") : Color.FromArgb("#303642"),
                StrokeThickness = active ? 1.4 : 1,
                BackgroundColor = active ? Color.FromArgb("#292D3C") : Color.FromArgb("#1B1F27"),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 13 },
                Content = content
            };
            item.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () => await SelectTabAsync(tab))
            });
            _tabsStrip.Children.Add(item);
        }
    }

    private async Task CloseTabAsync(MobileBrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
            return;

        _tabs.RemoveAt(index);
        ReleaseBrowser(tab);
        if (_tabs.Count == 0)
        {
            await CreateTabAsync("https://zmlsaggg.github.io/3rad/");
            return;
        }

        if (_activeTab == tab)
            await SelectTabAsync(_tabs[Math.Min(index, _tabs.Count - 1)]);
        RefreshTabsStrip();
        await SaveSessionAsync();
    }

    private void NavigateAddress()
    {
        var value = _address.Text?.Trim();
        if (string.IsNullOrWhiteSpace(value) || _activeTab is null)
            return;

        CancelAddressSuggestions();
        _addressSuggestions.IsVisible = false;
        _address.Unfocus();
        var destination = ResolveAddress(value);
        try
        {
            EnsureBrowser(_activeTab).Source = destination;
        }
        catch (Exception ex)
        {
            _status.Text = "Не удалось перейти: " + ex.Message;
        }
    }


    private async Task RefreshAddressSuggestionsAsync(string? input)
    {
        var query = input?.Trim() ?? string.Empty;
        CancelAddressSuggestions();

        if (!_address.IsFocused || query.Length < 2)
        {
            _addressSuggestions.IsVisible = false;
            return;
        }

        var looksLikeAddress = MobileAddressSuggestionService.LooksLikeAddress(query);
        var cancellation = new CancellationTokenSource();
        _addressSuggestionCancellation = cancellation;
        try
        {
            await Task.Delay(180, cancellation.Token);
            var results = new List<MobileAddressSuggestion>();
            var history = await _historyStore.SearchAsync(query, 5);
            foreach (var entry in history)
            {
                if (!Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri))
                    continue;

                var detail = uri.Host + uri.AbsolutePath;
                results.Add(new MobileAddressSuggestion(
                    string.IsNullOrWhiteSpace(entry.Title) ? uri.Host : entry.Title,
                    detail,
                    entry.Url,
                    true,
                    entry.VisitedAt));
            }

            // Remote suggestions are opt-in and are never requested for URL-like input.
            if (_settings.RemoteSearchSuggestionsEnabled && !looksLikeAddress)
            {
                var remote = await MobileAddressSuggestionService.GetRemoteAsync(
                    _settings.SearchEngine,
                    query,
                    cancellation.Token);
                foreach (var suggestion in remote)
                {
                    if (results.Any(item => !item.IsHistory &&
                                            item.Value.Equals(suggestion.Value, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    results.Add(suggestion);
                }
            }

            cancellation.Token.ThrowIfCancellationRequested();
            if (!_address.IsFocused ||
                !string.Equals(_address.Text?.Trim(), query, StringComparison.Ordinal))
                return;

            _addressSuggestions.Children.Clear();
            foreach (var suggestion in results.Take(9))
                _addressSuggestions.Children.Add(CreateAddressSuggestionView(suggestion));

            _addressSuggestions.IsVisible = results.Count > 0;
        }
        catch (OperationCanceledException) { }
        catch
        {
            _addressSuggestions.IsVisible = false;
        }
        finally
        {
            if (ReferenceEquals(_addressSuggestionCancellation, cancellation))
                _addressSuggestionCancellation = null;
            cancellation.Dispose();
        }
    }

    private View CreateAddressSuggestionView(MobileAddressSuggestion suggestion)
    {
        var detail = suggestion.IsHistory
            ? "История · " + suggestion.Detail
            : suggestion.Detail;
        var card = new Border
        {
            Padding = new Thickness(12, 8),
            BackgroundColor = Color.FromArgb("#20242e"),
            Stroke = Color.FromArgb("#303746"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 11 },
            Content = new VerticalStackLayout
            {
                Spacing = 2,
                Children =
                {
                    new Label
                    {
                        Text = suggestion.Label,
                        FontSize = 13,
                        TextColor = Colors.White,
                        LineBreakMode = LineBreakMode.TailTruncation
                    },
                    new Label
                    {
                        Text = detail,
                        FontSize = 10,
                        TextColor = Color.FromArgb("#929baa"),
                        LineBreakMode = LineBreakMode.TailTruncation
                    }
                }
            }
        };
        card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(() => SelectAddressSuggestion(suggestion))
        });
        return card;
    }

    private void SelectAddressSuggestion(MobileAddressSuggestion suggestion)
    {
        CancelAddressSuggestions();
        _addressSuggestions.IsVisible = false;
        _suppressAddressSuggestions = true;
        try { _address.Text = suggestion.Value; }
        finally { _suppressAddressSuggestions = false; }
        NavigateAddress();
    }

    private void CancelAddressSuggestions()
    {
        var previous = _addressSuggestionCancellation;
        _addressSuggestionCancellation = null;
        if (previous is null)
            return;
        try { previous.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private string ResolveAddress(string value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            return absolute.AbsoluteUri;

        var defaultScheme = value.Contains(".onion", StringComparison.OrdinalIgnoreCase)
            ? "http://"
            : "https://";
        if (!value.Any(char.IsWhiteSpace) && Uri.TryCreate(defaultScheme + value, UriKind.Absolute, out var probable) &&
            Uri.CheckHostName(probable.Host) != UriHostNameType.Unknown)
            return probable.AbsoluteUri;

        return SharedSearchEngineCatalog.BuildUrl(_settings.SearchEngine, value);
    }

    private void OnNavigating(MobileBrowserTab tab, WebNavigatingEventArgs args)
    {
        if (tab.Browser is { } browser)
            MobilePrivacyPlatform.Apply(browser, args.Url);

        if (MobilePrivacyPolicy.IsOnion(args.Url))
        {
            args.Cancel = true;
            _status.Text = "Tor недоступен в мобильной сборке";
            Dispatcher.Dispatch(async () =>
                await DisplayAlertAsync("Tor", "Мобильная версия пока не маршрутизирует трафик через Tor. " +
                    "Адрес .onion не будет отправлен в обычный DNS.", "Понятно"));
            return;
        }

        if (_settings.HttpsOnlyEnabled &&
            Uri.TryCreate(args.Url, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttp)
        {
            args.Cancel = true;
            var secure = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = uri.IsDefaultPort ? -1 : uri.Port };
            Dispatcher.Dispatch(() => EnsureBrowser(tab).Source = secure.Uri.AbsoluteUri);
            return;
        }

        if (_activeTab == tab)
        {
            _autofillButton.IsVisible = false;
            _status.Text = "Загрузка…";
        }
    }

    private async Task OnNavigatedAsync(MobileBrowserTab tab, WebNavigatedEventArgs args)
    {
        try
        {
            if (Uri.TryCreate(args.Url, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                tab.Url = uri.AbsoluteUri;
                tab.Title = uri.Host;
                await _historyStore.RecordVisitAsync(tab.Url, tab.Title);
#if ANDROID
                if (tab.Browser is { } currentBrowser)
                {
                    try { await MobilePasswordCapture.InjectAsync(currentBrowser); }
                    catch { /* Password capture must not interrupt page navigation. */ }
                }
#endif
                await SaveSessionAsync();
            }

            if (_activeTab == tab)
            {
                _address.Text = tab.Url;
                UpdateBookmarkButton(tab);
                _backButton.IsEnabled = tab.Browser?.CanGoBack == true;
                _forwardButton.IsEnabled = tab.Browser?.CanGoForward == true;
                _status.Text = args.Result == WebNavigationResult.Success ? tab.Title : "Не удалось открыть страницу";
            }
            RefreshTabsStrip();
#if ANDROID
            await RefreshAndroidTabLifecycleAsync(appInBackground: false);
#endif
        }
        catch (Exception ex)
        {
            if (_activeTab == tab)
                _status.Text = "Ошибка вкладки: " + ex.Message;
        }
    }

    private async Task SyncDevicesAsync(string masterPassword)
    {
#if ANDROID
        try
        {
            var history = await _historyStore.ExportAllAsync();
            var passwords = await _passwordVault.GetAllAsync();
            var urls = history.Select(item => item.Url)
                .Append(_activeTab?.Url ?? string.Empty)
                .Where(url => !string.IsNullOrWhiteSpace(url))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            var cookieTracker = new MobileCookieSyncTracker();
            var localCookies = cookieTracker.Stamp(MobileCookieSync.Export(urls));
            var now = DateTime.UtcNow;
            var local = new SyncPayload
            {
                DeviceId = SyncDeviceIdentity.GetOrCreate(FileSystem.AppDataDirectory),
                UpdatedUtc = now,
                History = history.Select(item => new SyncHistoryEntry(
                    item.Url, item.Title, item.VisitedAt.UtcDateTime, 1)).ToList(),
                Credentials = passwords.Select(item => new SyncCredential(
                    item.Host, item.Username, item.Password, item.DisplayName, item.UpdatedUtc)).ToList(),
                Cookies = localCookies.ToList(),
                Bookmarks = _bookmarksReady
                    ? _bookmarkStore.ExportForSync().Select(item =>
                        new SyncBookmark(item.Id, item.Title, item.Url, item.UpdatedUtc, item.IsDeleted)).ToList()
                    : []
            };

            var coordinator = new MobileSyncCoordinator(
                cancellationToken => MainActivity.RequestDriveAccessAsync(cancellationToken));
            var merged = await coordinator.SynchronizeAsync(local, masterPassword);
            await _historyStore.ImportAsync(merged.History.Select(item =>
                new MobileHistoryEntry(item.Url, item.Title,
                    new DateTimeOffset(DateTime.SpecifyKind(item.LastVisitedUtc, DateTimeKind.Utc)))));
            await _passwordVault.ImportAsync(merged.Credentials.Select(item =>
                new MobilePasswordEntry(item.Host, item.Username, item.Password, item.DisplayName, item.UpdatedUtc)));
            cookieTracker.RememberMerged(merged.Cookies);
            MobileCookieSync.Import(merged.Cookies);
            if (_bookmarksReady)
                _bookmarkStore.Import(merged.Bookmarks.Select(item =>
                    new MobileBookmarkEntry(item.Id, item.Title, item.Url, item.UpdatedUtc, item.IsDeleted)));

            await DisplayAlertAsync(
                "Синхронизация завершена",
                $"Устройства объединены. История: {merged.History.Count:N0}; пароли: {merged.Credentials.Count:N0}; cookies: {merged.Cookies.Count:N0}.\n" +
                "Ограничение Android: системный WebView не раскрывает исходные cookie-атрибуты. Cookies переносятся по посещённым URL с безопасными значениями HttpOnly/Session; отдельные сайты могут попросить войти повторно.",
                "Готово");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Не удалось синхронизировать устройства", ex.Message, "Понятно");
        }
#else
        await DisplayAlertAsync(
            "Синхронизация",
            "Google Drive Sync на мобильных устройствах сейчас доступен в Android-сборке.",
            "Понятно");
#endif
    }

    private async Task OfferSaveCredentialAsync(
        MobileBrowserTab tab, string submittedHost, string username, string password)
    {
        if (tab.Browser is null || string.IsNullOrWhiteSpace(password) ||
            !Uri.TryCreate(tab.Url, UriKind.Absolute, out var currentUri) ||
            (currentUri.Scheme != Uri.UriSchemeHttp && currentUri.Scheme != Uri.UriSchemeHttps))
            return;

        if (!string.Equals(currentUri.IdnHost, submittedHost.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase))
            return;

        var accepted = await DisplayAlertAsync(
            "Сохранить пароль?",
            $"Сохранить учётные данные для {currentUri.IdnHost}? Пароль останется в зашифрованном хранилище 3rad.",
            "Сохранить",
            "Не сейчас");
        if (!accepted)
            return;

        try
        {
            await _passwordVault.SaveAsync(new MobilePasswordEntry(
                currentUri.IdnHost,
                username.Trim(),
                password,
                currentUri.IdnHost,
                DateTime.UtcNow));
            _status.Text = "Пароль сохранён";
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Не удалось сохранить пароль", ex.Message, "Понятно");
        }
    }

    private async Task FillSavedCredentialAsync()
    {
        var activeTab = _activeTab;
        if (activeTab?.Browser is null ||
            !Uri.TryCreate(activeTab.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        var matches = await _passwordVault.FindForHostAsync(uri.IdnHost);
        if (matches.Count == 0)
        {
            await DisplayAlertAsync("Пароли", $"Для {uri.IdnHost} сохранённых паролей нет.", "Понятно");
            return;
        }

        MobilePasswordEntry selected;
        if (matches.Count == 1)
        {
            selected = matches[0];
        }
        else
        {
            var labels = matches.Select(item =>
                string.IsNullOrWhiteSpace(item.Username) ? "(без имени)" : item.Username).ToArray();
            var choice = await DisplayActionSheetAsync("Выберите учётную запись", "Отмена", null, labels);
            var index = Array.IndexOf(labels, choice);
            if (index < 0)
                return;
            selected = matches[index];
        }

        var usernameJson = JsonSerializer.Serialize(selected.Username);
        var passwordJson = JsonSerializer.Serialize(selected.Password);
        var script = """
            (() => {
              const user = document.querySelector('input[autocomplete="username"], input[type="email"], input[type="text"]');
              const pass = document.querySelector('input[type="password"]');
              if (!pass) return 'no-password-field';
              if (user) {
                user.value = __THREERAD_USERNAME__;
                user.dispatchEvent(new Event('input', { bubbles: true }));
                user.dispatchEvent(new Event('change', { bubbles: true }));
              }
              pass.value = __THREERAD_PASSWORD__;
              pass.dispatchEvent(new Event('input', { bubbles: true }));
              pass.dispatchEvent(new Event('change', { bubbles: true }));
              return 'filled';
            })();
            """
            .Replace("__THREERAD_USERNAME__", usernameJson, StringComparison.Ordinal)
            .Replace("__THREERAD_PASSWORD__", passwordJson, StringComparison.Ordinal);
        try
        {
            var result = await activeTab.Browser.EvaluateJavaScriptAsync(script);
            if (result.Contains("no-password-field", StringComparison.Ordinal))
                await DisplayAlertAsync("Пароли", "На странице не найдено поле пароля.", "Понятно");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Не удалось заполнить пароль", ex.Message, "Понятно");
        }
    }

    // Vector icons from Resources/Icons (one stroke style), shown above the label like the desktop menu.
    private static Button CreateActionButton(string icon, string label)
    {
        var button = new Button
        {
            Text = label,
            ImageSource = ImageSource.FromFile(icon),
            ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Top, 4),
            FontSize = 11,
            WidthRequest = 78,
            HeightRequest = 68,
            Padding = new Thickness(4, 6),
            CornerRadius = 14,
            BackgroundColor = Color.FromArgb("#20242e"),
            TextColor = Color.FromArgb("#e8e4f2"),
            LineBreakMode = LineBreakMode.TailTruncation
        };
        SemanticProperties.SetDescription(button, label);
        return button;
    }

    private void UpdateBookmarkButton(MobileBrowserTab? tab)
    {
        if (tab is null || !Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            _bookmarkButton.IsVisible = false;
            return;
        }

        _bookmarkButton.IsVisible = true;
        if (!_bookmarksReady)
        {
            _bookmarkButton.IsVisible = false;
            return;
        }
        var saved = _bookmarkStore.FindForUrl(tab.Url) is not null;
        _bookmarkButton.ImageSource = ImageSource.FromFile(saved ? "icon_star_filled.svg" : "icon_star.svg");
        _bookmarkButton.BackgroundColor = saved ? Color.FromArgb("#453a8d") : Color.FromArgb("#2b2f39");
    }

    private void ToggleCurrentBookmark()
    {
        if (_activeTab is null || !Uri.TryCreate(_activeTab.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        if (!_bookmarksReady)
        {
            _ = DisplayAlertAsync("Закладки недоступны", _bookmarkStoreError ?? "Хранилище закладок не открыто.", "Понятно");
            return;
        }
        var existing = _bookmarkStore.FindForUrl(_activeTab.Url);
        if (existing is not null)
            _bookmarkStore.Delete(existing.Id);
        else
            _bookmarkStore.AddOrUpdate(_activeTab.Title, _activeTab.Url);

        UpdateBookmarkButton(_activeTab);
    }

    private async Task UpdateAutofillButtonAsync(MobileBrowserTab tab, bool hasPasswordForm)
    {
        if (!hasPasswordForm ||
            !Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            if (_activeTab == tab)
                _autofillButton.IsVisible = false;
            return;
        }

        try
        {
            var matches = await _passwordVault.FindForHostAsync(uri.IdnHost);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (_activeTab == tab)
                    _autofillButton.IsVisible = matches.Count > 0;
            });
        }
        catch
        {
            if (_activeTab == tab)
                _autofillButton.IsVisible = false;
        }
    }

    private async Task<int> ImportBookmarksFileAsync()
    {
        if (!_bookmarksReady)
            throw new InvalidOperationException(_bookmarkStoreError ?? "Хранилище закладок не открыто.");
        var file = await PickDataFileAsync("Выберите HTML-файл закладок", ".html", ".htm");
        if (file is null)
            return 0;

        var html = await ReadLimitedTextAsync(file, 10 * 1024 * 1024);
        var imported = ParseBookmarksHtml(html);
        var now = DateTime.UtcNow;
        _bookmarkStore.Import(imported.Select(item => new MobileBookmarkEntry(
            Guid.NewGuid().ToString("N"), item.Title, item.Url, now)));
        return imported.Count;
    }

    private async Task<int> ImportPasswordsFileAsync()
    {
        var accepted = await DisplayAlertAsync(
            "Импорт паролей",
            "CSV-экспорт браузера содержит пароли в открытом виде. Продолжайте только для файла, которому доверяете. После импорта удалите CSV из Downloads и корзины.",
            "Выбрать CSV", "Отмена");
        if (!accepted)
            return 0;

        var file = await PickDataFileAsync("Выберите CSV с паролями", ".csv");
        if (file is null)
            return 0;

        var csv = await ReadLimitedTextAsync(file, 5 * 1024 * 1024);
        var imported = ParsePasswordsCsv(csv);
        if (imported.Count == 0)
            return 0;
        await _passwordVault.ImportAsync(imported);
        return imported.Count;
    }

    private async Task ExportBookmarksFileAsync()
    {
        if (!_bookmarksReady)
            throw new InvalidOperationException(_bookmarkStoreError ?? "Хранилище закладок не открыто.");
        var bookmarks = _bookmarkStore.GetAll();
        if (bookmarks.Count == 0)
        {
            await DisplayAlertAsync("Экспорт закладок", "Сначала добавьте хотя бы одну закладку.", "Понятно");
            return;
        }

        var html = new System.Text.StringBuilder();
        html.AppendLine("<!DOCTYPE NETSCAPE-Bookmark-file-1>");
        html.AppendLine("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">");
        html.AppendLine("<TITLE>3rad Bookmarks</TITLE><H1>Bookmarks</H1><DL><p>");
        foreach (var item in bookmarks)
        {
            var title = System.Net.WebUtility.HtmlEncode(item.Title);
            var url = System.Net.WebUtility.HtmlEncode(item.Url);
            html.Append("<DT><A HREF=\"").Append(url).Append("\">").Append(title).AppendLine("</A>");
        }
        html.AppendLine("</DL><p>");

        var path = Path.Combine(FileSystem.CacheDirectory, "3rad-bookmarks.html");
        await File.WriteAllTextAsync(path, html.ToString(), System.Text.Encoding.UTF8);
        await Share.Default.RequestAsync(new ShareFileRequest(
            "Экспорт закладок 3rad",
            new ShareFile(path, "text/html")));
    }

    private static async Task<string> ReadLimitedTextAsync(FileResult file, int maximumBytes)
    {
        await using var input = await file.OpenReadAsync();
        using var output = new MemoryStream();
        var buffer = new byte[32 * 1024];
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length));
            if (read == 0)
                break;
            if (output.Length + read > maximumBytes)
                throw new InvalidDataException($"Файл слишком большой (максимум {maximumBytes / (1024 * 1024)} МБ).");
            await output.WriteAsync(buffer.AsMemory(0, read));
        }

        return System.Text.Encoding.UTF8.GetString(output.ToArray());
    }

    private static async Task<FileResult?> PickDataFileAsync(string title, params string[] extensions)
    {
        var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = title });
        if (file is null)
            return null;
        var extension = Path.GetExtension(file.FileName);
        if (!extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Выберите файл с расширением " + string.Join(", ", extensions) + ".");
        return file;
    }

    private static List<(string Title, string Url)> ParseBookmarksHtml(string html)
    {
        const string pattern = """<A\b[^>]*?HREF\s*=\s*(?:"(?<url>[^"]*)"|'(?<url>[^']*)'|(?<url>[^\s>]+))[^>]*>(?<title>.*?)</A>""";
        var matches = System.Text.RegularExpressions.Regex.Matches(
            html, pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.Singleline |
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var results = new List<(string Title, string Url)>();
        foreach (System.Text.RegularExpressions.Match match in matches)
        {
            var urlText = System.Net.WebUtility.HtmlDecode(match.Groups["url"].Value.Trim());
            if (!Uri.TryCreate(urlText, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(uri.UserInfo))
                continue;
            var rawTitle = System.Text.RegularExpressions.Regex.Replace(match.Groups["title"].Value, "<[^>]+>", string.Empty);
            var title = System.Net.WebUtility.HtmlDecode(rawTitle).Trim();
            if (string.IsNullOrWhiteSpace(title))
                title = uri.Host;
            if (title.Length > 512)
                title = title[..512];
            results.Add((title, uri.AbsoluteUri));
            if (results.Count >= 5000)
                break;
        }
        return results
            .GroupBy(item => item.Url, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
    }

    private static List<MobilePasswordEntry> ParsePasswordsCsv(string csv)
    {
        var rows = ParseCsvRows(csv);
        if (rows.Count < 2)
            return [];

        var headers = rows[0].Select(value => value.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToArray();
        var urlIndex = FindHeader(headers, "url", "origin", "website", "hostname");
        var usernameIndex = FindHeader(headers, "username", "user name", "login", "user");
        var passwordIndex = FindHeader(headers, "password", "pass");
        var nameIndex = FindHeader(headers, "name", "title", "site");
        if (urlIndex < 0 || usernameIndex < 0 || passwordIndex < 0)
            throw new InvalidDataException("CSV не похож на экспорт паролей Chrome/Edge/Firefox: нужны столбцы URL, username и password.");

        var now = DateTime.UtcNow;
        var results = new List<MobilePasswordEntry>();
        foreach (var row in rows.Skip(1))
        {
            if (row.Count <= Math.Max(urlIndex, Math.Max(usernameIndex, passwordIndex)))
                continue;
            var urlText = row[urlIndex].Trim();
            if (!Uri.TryCreate(urlText.Contains("://", StringComparison.Ordinal) ? urlText : "https://" + urlText,
                    UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                string.IsNullOrWhiteSpace(row[passwordIndex]))
                continue;
            var username = row[usernameIndex].Trim();
            var title = nameIndex >= 0 && row.Count > nameIndex && !string.IsNullOrWhiteSpace(row[nameIndex])
                ? row[nameIndex].Trim()
                : uri.IdnHost;
            results.Add(new MobilePasswordEntry(uri.IdnHost, username, row[passwordIndex], title, now));
            if (results.Count >= 5000)
                break;
        }
        return results
            .GroupBy(item => item.Host + "\n" + item.Username, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
    }

    private static int FindHeader(IReadOnlyList<string> headers, params string[] candidates)
    {
        for (var index = 0; index < headers.Count; index++)
            if (candidates.Contains(headers[index], StringComparer.OrdinalIgnoreCase))
                return index;
        return -1;
    }

    private static List<List<string>> ParseCsvRows(string input)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new System.Text.StringBuilder();
        var quoted = false;
        for (var index = 0; index < input.Length; index++)
        {
            var character = input[index];
            if (quoted)
            {
                if (character == '"' && index + 1 < input.Length && input[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else if (character == '"')
                    quoted = false;
                else
                    field.Append(character);
            }
            else if (character == '"' && field.Length == 0)
                quoted = true;
            else if (character == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (character is '\r' or '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                if (row.Any(value => value.Length > 0))
                    rows.Add(row);
                row = [];
                if (character == '\r' && index + 1 < input.Length && input[index + 1] == '\n')
                    index++;
            }
            else
                field.Append(character);
        }
        if (quoted)
            throw new InvalidDataException("CSV содержит незакрытое поле в кавычках.");
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows;
    }

    private async Task OpenStoreAsync()
    {
        var page = new MobileStorePage(async url =>
        {
            await Navigation.PopModalAsync();
            if (_activeTab is null) await CreateTabAsync(url);
            else EnsureBrowser(_activeTab).Source = url;
        });
        await Navigation.PushModalAsync(CreateStyledNavigationPage(page));
    }

    private async Task OpenSettingsAsync()
    {
        var page = new MobileSettingsPage(_settings, _historyStore, _passwordVault);
        page.SettingsChanged += (_, _) => ApplySettingsToTabs();
#if ANDROID
        page.ClearBrowsingDataRequested += async () =>
        {
            await Navigation.PopModalAsync();
            await OpenClearBrowsingDataAsync();
        };
        page.SiteSettingsRequested += async () =>
        {
            await Navigation.PopModalAsync();
            await OpenSiteSettingsAsync();
        };
        page.ProtectionSettingsRequested += async () =>
        {
            await Navigation.PopModalAsync();
            await OpenProtectionSettingsAsync();
        };
#endif
        page.BookmarksRequested += async () =>
        {
            await Navigation.PopModalAsync();
            await OpenBookmarksAsync();
        };
        page.DownloadsRequested += async () =>
        {
            await Navigation.PopModalAsync();
            await OpenDownloadsAsync();
        };
        page.DataTransferRequested += async () =>
        {
            await Navigation.PopModalAsync();
            await OpenDataTransferAsync();
        };
        page.SyncRequested += async password => await SyncDevicesAsync(password);
        await Navigation.PushModalAsync(CreateStyledNavigationPage(page));
    }

    private async Task OpenClearBrowsingDataAsync()
    {
        var page = new MobileClearBrowsingDataPage(ClearBrowsingDataAsync);
        await Navigation.PushModalAsync(CreateStyledNavigationPage(page));
    }

    private async Task ClearBrowsingDataAsync(MobileClearBrowsingDataOptions options)
    {
        if (options.ClearHistory)
            await _historyStore.ClearAsync(options.HistorySinceUtc);

        if (options.ClearPasswords)
            await _passwordVault.ClearAllAsync();

        if (options.ClearTabSession)
        {
            await _sessionStore.ClearAsync();
            // The currently open tabs stay alive, but this process will not write the
            // session back after the user explicitly removed it.
            _sessionRestoreBlocked = true;
        }

        if (options.ClearSitePermissions)
        {
            await _sitePermissionStore.ClearAsync();
#if ANDROID
            Android.Webkit.GeolocationPermissions.Instance.ClearAll();
#endif
        }

#if ANDROID
        if (options.ClearCookies)
        {
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Android.Webkit.CookieManager.Instance?.RemoveAllCookies(new CookieRemovalCallback(completed));
            Android.Webkit.CookieManager.Instance?.Flush();
            if (Android.Webkit.CookieManager.Instance is not null)
                await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }

        foreach (var tab in _tabs)
        {
            if (tab.Browser?.Handler?.PlatformView is not Android.Webkit.WebView native)
                continue;
            if (options.ClearHistory)
                native.ClearHistory();
            if (options.ClearCache)
                native.ClearCache(true);
            if (options.ClearSiteData)
                native.ClearFormData();
        }

        if (options.ClearSiteData)
            Android.Webkit.WebStorage.Instance?.DeleteAllData();

        if (options.ClearDownloadHistory || options.DeleteDownloadedFiles)
            MobileDownloadService.ClearList(options.DeleteDownloadedFiles);

        if (options.ClearCookies || options.ClearCache || options.ClearSiteData)
        {
            foreach (var tab in _tabs)
                if (tab.Browser is not null)
                    tab.Browser.Reload();
        }
#else
        if (options.ClearCookies || options.ClearCache || options.ClearSiteData ||
            options.ClearDownloadHistory || options.DeleteDownloadedFiles)
            throw new PlatformNotSupportedException("Очистка данных системного WebView доступна в Android-сборке.");
#endif
    }

#if ANDROID
    private sealed class CookieRemovalCallback(TaskCompletionSource<bool> completion)
        : Java.Lang.Object, Android.Webkit.IValueCallback
    {
        public void OnReceiveValue(Java.Lang.Object? value) => completion.TrySetResult(true);
    }
#endif

#if ANDROID
    private async Task OpenProtectionSettingsAsync()
    {
        var page = new MobileProtectionPage(_settings, () =>
        {
            ApplySettingsToTabs();
            return Task.CompletedTask;
        });
        await Navigation.PushModalAsync(CreateStyledNavigationPage(page));
    }

    private async Task OpenSiteSettingsAsync()
    {
        var page = new MobileSiteSettingsPage(_settings, _sitePermissionStore);
        page.SettingsChanged += (_, _) => ApplySettingsToTabs();
        page.SitePermissionChanged += ReloadSitePermissionOriginAsync;
        await Navigation.PushModalAsync(CreateStyledNavigationPage(page));
    }

    private async Task ReloadSitePermissionOriginAsync(string origin)
    {
        try
        {
            if (origin == "*")
                Android.Webkit.GeolocationPermissions.Instance.ClearAll();
            else
                Android.Webkit.GeolocationPermissions.Instance.Clear(origin);
        }
        catch { }

        foreach (var tab in _tabs)
        {
            if (tab.Browser is null)
                continue;
            var tabOrigin = MobileSitePermissionStore.NormalizeOrigin(tab.Url);
            if (origin == "*" || string.Equals(origin, tabOrigin, StringComparison.OrdinalIgnoreCase))
                tab.Browser.Reload();
        }
        await Task.CompletedTask;
    }

    private async Task OpenNewTabFromPageAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.Host.EndsWith(".onion", StringComparison.OrdinalIgnoreCase))
            return;

        await CreateTabAsync(uri.AbsoluteUri);
    }

    private async Task<MobileSitePermissionGrant> RequestSitePermissionAsync(
        string origin, MobileSitePermissionType type)
    {
        var normalized = MobileSitePermissionStore.NormalizeOrigin(origin);
        if (normalized is null)
            return new MobileSitePermissionGrant(false, false);

        MobileSitePermissionDecision decision;
        try { decision = await _sitePermissionStore.GetDecisionAsync(normalized, type); }
        catch { return new MobileSitePermissionGrant(false, false); }

        var retain = decision != MobileSitePermissionDecision.Ask;
        if (decision == MobileSitePermissionDecision.Ask)
        {
            var defaultValue = type switch
            {
                MobileSitePermissionType.Camera => _settings.DefaultCameraPermission,
                MobileSitePermissionType.Microphone => _settings.DefaultMicrophonePermission,
                MobileSitePermissionType.Location => _settings.DefaultLocationPermission,
                _ => "block"
            };
            decision = defaultValue switch
            {
                "allow" => MobileSitePermissionDecision.Allow,
                "block" => MobileSitePermissionDecision.Block,
                _ => MobileSitePermissionDecision.Ask
            };

            if (decision == MobileSitePermissionDecision.Ask)
            {
                var feature = type switch
                {
                    MobileSitePermissionType.Camera => "камеру",
                    MobileSitePermissionType.Microphone => "микрофон",
                    MobileSitePermissionType.Location => "местоположение",
                    _ => "устройство"
                };
                var choice = await DisplayActionSheetAsync(
                    $"{new Uri(normalized).Host} запрашивает доступ к функции «{feature}»",
                    "Отмена",
                    null,
                    "Разрешить один раз",
                    "Всегда разрешать",
                    "Блокировать");
                if (choice == "Разрешить один раз")
                {
                    decision = MobileSitePermissionDecision.Allow;
                    retain = false;
                }
                else if (choice == "Всегда разрешать")
                {
                    decision = MobileSitePermissionDecision.Allow;
                    retain = true;
                    await _sitePermissionStore.SetDecisionAsync(normalized, type, decision);
                }
                else if (choice == "Блокировать")
                {
                    decision = MobileSitePermissionDecision.Block;
                    retain = true;
                    await _sitePermissionStore.SetDecisionAsync(normalized, type, decision);
                }
                else
                {
                    return new MobileSitePermissionGrant(false, false);
                }
            }
        }

        if (decision != MobileSitePermissionDecision.Allow)
            return new MobileSitePermissionGrant(false, retain);

        var systemGranted = type switch
        {
            MobileSitePermissionType.Camera => await EnsureAndroidPermissionAsync<Permissions.Camera>(),
            MobileSitePermissionType.Microphone => await EnsureAndroidPermissionAsync<Permissions.Microphone>(),
            MobileSitePermissionType.Location => await EnsureAndroidPermissionAsync<Permissions.LocationWhenInUse>(),
            _ => false
        };
        return new MobileSitePermissionGrant(systemGranted, retain);
    }

    private static async Task<bool> EnsureAndroidPermissionAsync<TPermission>()
        where TPermission : Permissions.BasePlatformPermission, new()
    {
        try
        {
            var status = await Permissions.CheckStatusAsync<TPermission>();
            if (status != PermissionStatus.Granted)
                status = await Permissions.RequestAsync<TPermission>();
            return status == PermissionStatus.Granted;
        }
        catch { return false; }
    }
#endif

    private async Task OpenBookmarksAsync()
    {
        if (!_bookmarksReady)
        {
            await DisplayAlertAsync("Закладки недоступны", _bookmarkStoreError ?? "Хранилище закладок не открыто.", "Понятно");
            return;
        }
        var page = new MobileBookmarksPage(
            () => _bookmarkStore.GetAll(),
            () =>
            {
                var url = _activeTab?.Url ?? string.Empty;
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    _bookmarkStore.AddOrUpdate(_activeTab?.Title ?? uri.Host, url);
                return Task.CompletedTask;
            },
            async item =>
            {
                await Navigation.PopModalAsync();
                if (_activeTab is null)
                    await CreateTabAsync(item.Url);
                else
                {
                    _activeTab.Url = item.Url;
                    if (_activeTab.Browser is null)
                        EnsureBrowser(_activeTab);
                    else
                        _activeTab.Browser.Source = item.Url;
                    await SaveSessionAsync();
                }
            },
            (item, title) =>
            {
                _bookmarkStore.Rename(item.Id, title);
                return Task.CompletedTask;
            },
            item =>
            {
                _bookmarkStore.Delete(item.Id);
                return Task.CompletedTask;
            });
        await Navigation.PushModalAsync(CreateStyledNavigationPage(page));
    }

    private async Task OpenDownloadsAsync()
    {
        await Navigation.PushModalAsync(CreateStyledNavigationPage(new MobileDownloadsPage()));
    }

    private async Task OpenDataTransferAsync()
    {
        var page = new MobileDataTransferPage(
            ImportBookmarksFileAsync,
            ImportPasswordsFileAsync,
            ExportBookmarksFileAsync);
        await Navigation.PushModalAsync(CreateStyledNavigationPage(page));
    }

    private NavigationPage CreateStyledNavigationPage(Page page) => new(page)
    {
        BarBackgroundColor = Color.FromArgb("#151820"),
        BarTextColor = Colors.White
    };

    private async Task OpenHistoryAsync()
    {
        var entries = await _historyStore.GetRecentAsync(100);
        var page = new MobileHistoryPage(entries, async entry =>
        {
            await Navigation.PopModalAsync();
            if (_activeTab is null)
                await CreateTabAsync(entry.Url);
            else
                EnsureBrowser(_activeTab).Source = entry.Url;
        }, async () =>
        {
            await _historyStore.ClearAsync();
            await Navigation.PopModalAsync();
        });
        await Navigation.PushModalAsync(CreateStyledNavigationPage(page));
    }

    private void ApplySettingsToTabs()
    {
        _settings = MobileBrowserSettings.Load();
        ApplyUiScale();
        foreach (var tab in _tabs)
            if (tab.Browser is not null)
                MobilePrivacyPlatform.Apply(tab.Browser, tab.Url);

#if ANDROID
        if (_activeTab is not null)
            _ = RefreshAndroidTabLifecycleAsync(appInBackground: false);
#endif
        _status.Text = $"Защита: {_settings.TrackingProtectionLevel}" +
                       (_settings.NoScriptEnabled ? " · NoScript" : "");
    }

    private void ApplyUiScale()
    {
        var scale = Math.Clamp(_settings.UiScale, 0.85, 1.25);
        foreach (var view in _scalableChrome)
            view.Scale = scale;
    }

    private async Task SaveSessionAsync()
    {
        if (_sessionRestoreBlocked)
            return;

        try
        {
            var urls = _tabs.Select(tab => tab.Url)
                .Where(IsRestorableUrl)
                .Take(MaximumTabs)
                .ToList();
            await _sessionStore.SaveAsync(urls);
        }
        catch { }
    }

    // Keep each tab's WebView alive during ordinary tab switching. Hiding a tab
    // does not preserve its DOM/runtime if the native view is disposed.
    private WebView EnsureBrowser(MobileBrowserTab tab)
    {
        if (tab.Browser is not null)
            return tab.Browser;

        var browser = new WebView
        {
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            BackgroundColor = Color.FromArgb("#101116")
        };
        tab.Browser = browser;
        browser.Navigating += (_, e) => OnNavigating(tab, e);
        browser.Navigated += async (_, e) => await OnNavigatedAsync(tab, e);
        browser.ProcessTerminated += (_, _) =>
        {
            if (_activeTab == tab)
                _status.Text = "Процесс страницы завершился · обновите вкладку";
        };
#if ANDROID
        MobilePasswordCapture.Attach(
            browser,
            (host, username, password) => OfferSaveCredentialAsync(tab, host, username, password),
            hasPassword => _ = UpdateAutofillButtonAsync(tab, hasPassword),
            OpenNewTabFromPageAsync);
#endif
        var navigationStarted = false;
        void StartNavigation()
        {
            if (navigationStarted || browser.Handler is null)
                return;
            navigationStarted = true;
            try
            {
                MobilePrivacyPlatform.Apply(browser, tab.Url);
                browser.Source = tab.Url;
            }
            catch (Exception ex)
            {
                if (_activeTab == tab)
                    _status.Text = "Не удалось открыть вкладку: " + ex.Message;
            }
        }
        browser.HandlerChanged += (_, _) => StartNavigation();
        _browserHost.Add(browser);
        browser.IsVisible = true;
        StartNavigation();
        return browser;
    }

#if ANDROID
    private void OnApplicationActivityChanged(bool isActive)
    {
        Dispatcher.Dispatch(async () =>
            await RefreshAndroidTabLifecycleAsync(appInBackground: !isActive));
    }

    /// <summary>
    /// Under critical OS memory pressure, release hidden renderers that are not playing media.
    /// Tabs keep their URL and reload when selected. Low pressure is handled by the pause logic.
    /// </summary>
    private async Task OnMemoryPressureAsync(MemoryPressureLevel level)
    {
        if (level != MemoryPressureLevel.Critical)
            return;
        foreach (var tab in _tabs.ToList())
        {
            if (tab == _activeTab || tab.Browser is null)
                continue;
            var playing = await GetMediaPlaybackStateAsync(tab.Browser);
            if (playing == false)
                ReleaseBrowser(tab);
        }
    }

    private async Task SafeRefreshAndroidTabLifecycleAsync()
    {
        try { await RefreshAndroidTabLifecycleAsync(appInBackground: false); }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine("3rad lifecycle: " + error); }
    }

    private async Task RefreshAndroidTabLifecycleAsync(bool appInBackground)
    {
        foreach (var tab in _tabs)
        {
            var browser = tab.Browser;
            if (browser is null ||
                browser.Handler?.PlatformView is not Android.Webkit.WebView native)
                continue;

            var shouldPause = appInBackground ||
                              (_settings.MemorySaverEnabled && tab != _activeTab);
            if (!shouldPause)
            {
                if (tab.IsPaused)
                {
                    native.OnResume();
                    tab.IsPaused = false;
                }
                continue;
            }

            // Do not suspend a tab while it is actively playing audio or video.
            // If script evaluation is unavailable, keep the page running rather than
            // risk interrupting media or losing work.
            var mediaState = await GetMediaPlaybackStateAsync(browser);
            if (mediaState is null || mediaState.Value)
            {
                if (tab.IsPaused)
                {
                    native.OnResume();
                    tab.IsPaused = false;
                }
                continue;
            }

            if (!tab.IsPaused)
            {
                native.OnPause();
                tab.IsPaused = true;
            }
        }
    }

    private static async Task<bool?> GetMediaPlaybackStateAsync(WebView browser)
    {
        try
        {
            var result = await browser.EvaluateJavaScriptAsync(
                "(()=>{const scan=d=>{" +
                "if([...d.querySelectorAll('audio,video')].some(x=>!x.paused&&!x.ended&&x.readyState>2))return true;" +
                "for(const f of d.querySelectorAll('iframe')){" +
                "const u=(f.src||'').toLowerCase();" +
                "if(/youtube(-nocookie)?\\.com|youtu\\.be|vimeo\\.com|player\\.twitch\\.tv|twitch\\.tv|soundcloud\\.com|spotify\\.com|dailymotion\\.com|rutube\\.ru|vk\\.com\\/video|ok\\.ru\\/video|kick\\.com|streamable\\.com/.test(u))return true;" +
                "try{if(f.contentDocument&&scan(f.contentDocument))return true;}catch(_){}" +
                "}" +
                "return false;};return scan(document)?'playing':'idle';})()");
            if (result?.Contains("playing", StringComparison.OrdinalIgnoreCase) == true)
                return true;
            if (result?.Contains("idle", StringComparison.OrdinalIgnoreCase) == true)
                return false;
        }
        catch { }
        return null;
    }
#endif

    private void ReleaseBrowser(MobileBrowserTab tab)
    {
        var browser = tab.Browser;
        if (browser is null)
            return;
#if ANDROID
        try
        {
            if (browser.Handler?.PlatformView is Android.Webkit.WebView native)
                native.OnPause();
        }
        catch { }
#endif
        try { _browserHost.Children.Remove(browser); }
        catch { }
        try { browser.Handler?.DisconnectHandler(); }
        catch { }
        tab.Browser = null;
    }

    private sealed class MobileBrowserTab(string url)
    {
        public WebView? Browser { get; set; }
        public string Url { get; set; } = url;
        public string Title { get; set; } = string.Empty;
        public bool IsPaused { get; set; }
    }
}
