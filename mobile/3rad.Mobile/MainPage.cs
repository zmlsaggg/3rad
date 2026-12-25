using System.Text.Json;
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
    private readonly HorizontalStackLayout _tabsStrip;
    private readonly Grid _browserHost;
    private readonly Label _status;
    private readonly List<View> _scalableChrome = [];
    private readonly Button _backButton;
    private readonly Button _forwardButton;
    private readonly List<MobileBrowserTab> _tabs = [];
    private readonly MobileHistoryStore _historyStore = new();
    private readonly MobilePasswordVault _passwordVault = new();
    private readonly MobileBookmarkStore _bookmarkStore = new();
    private MobileBrowserSettings _settings = MobileBrowserSettings.Load();
    private MobileBrowserTab? _activeTab;
    private bool _restoring;

    public MainPage()
    {
        Title = "3rad";
        BackgroundColor = Color.FromArgb("#111216");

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

        _backButton = CreateToolbarButton("‹", "Назад");
        _forwardButton = CreateToolbarButton("›", "Вперёд");
        var reload = CreateToolbarButton("↻", "Обновить");
        var newTab = CreateToolbarButton("+", "Новая вкладка");
        var history = CreateToolbarButton("◷", "История");
        var settings = CreateToolbarButton("⚙", "Настройки");
        var sync = CreateToolbarButton("☁", "Синхронизация");
#if !ANDROID
        sync.IsVisible = false;
#endif
        var store = CreateToolbarButton("▦", "Магазин приложений и игр");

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
            Padding = new Thickness(12, 4, 12, 8),
            ColumnSpacing = 7,
            BackgroundColor = Color.FromArgb("#191b22")
        };
        addressRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        addressRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        addressRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        addressRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        addressRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        addressRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        _address.BackgroundColor = Color.FromArgb("#252832");
        _address.HeightRequest = 44;
        _address.Margin = 0;
        _address.TextColor = Colors.White;
        addressRow.Add(_address, 0, 0);
        addressRow.Add(newTab, 1, 0);
        addressRow.Add(history, 2, 0);
        addressRow.Add(settings, 3, 0);
        addressRow.Add(sync, 4, 0);
        addressRow.Add(store, 5, 0);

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
        root.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        root.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        root.Add(navigationRow, 0, 0);
        root.Add(addressRow, 0, 1);
        root.Add(tabsScroller, 0, 2);
        root.Add(_browserHost, 0, 3);
        root.Add(_status, 0, 4);
        _scalableChrome.AddRange([navigationRow, addressRow, tabsScroller, _status]);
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
        _address.Focused += (_, _) =>
        {
            _address.CursorPosition = 0;
            _address.SelectionLength = _address.Text?.Length ?? 0;
        };
        history.Clicked += async (_, _) => await OpenHistoryAsync();
        settings.Clicked += async (_, _) => await OpenSettingsAsync();
        sync.Clicked += async (_, _) =>
        {
            var masterPassword = await MobileSyncPasswordPage.ShowAsync(this);
            if (!string.IsNullOrEmpty(masterPassword))
                await SyncDevicesAsync(masterPassword);
        };
        store.Clicked += async (_, _) => await OpenStoreAsync();

        Appearing += async (_, _) =>
        {
            if (_tabs.Count == 0)
                await RestoreSessionAsync();
        };
    }

    private static Button CreateToolbarButton(string text, string hint) => new()
    {
        Text = text,
        FontSize = 18,
        WidthRequest = 40,
        HeightRequest = 40,
        Padding = 0,
        CornerRadius = 13,
        BackgroundColor = Color.FromArgb("#2b2f39"),
        TextColor = Colors.White,
    };

    private async Task RestoreSessionAsync()
    {
        if (_restoring)
            return;
        _restoring = true;
        try
        {
            await MobilePrivacyPlatform.PrepareAsync();
            var urls = new List<string>();
            if (_settings.RestoreTabsOnStartup)
            {
                try
                {
                    var json = Preferences.Default.Get("3rad.mobile.session.v1", string.Empty);
                    urls = string.IsNullOrWhiteSpace(json)
                        ? []
                        : JsonSerializer.Deserialize<List<string>>(json) ?? [];
                }
                catch { urls = []; }
            }

            urls = urls.Where(IsRestorableUrl)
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
                SelectTab(_tabs[^1]);
        }
        catch (Exception ex)
        {
            _status.Text = "Не удалось восстановить вкладки";
            await DisplayAlertAsync("Ошибка запуска 3rad", ex.Message, "Понятно");
        }
        finally { _restoring = false; }
    }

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
            SelectTab(tab);

        SaveSession();
    }

    private void SelectTab(MobileBrowserTab tab)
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
        foreach (var item in _tabs)
            if (item.Browser is not null)
                item.Browser.IsVisible = item == tab;

        TrimInactiveBrowsers(tab);
        _address.Text = tab.Url;
        _backButton.IsEnabled = tab.Browser?.CanGoBack == true;
        _forwardButton.IsEnabled = tab.Browser?.CanGoForward == true;
        _status.Text = string.IsNullOrWhiteSpace(tab.Title) ? "3rad" : tab.Title;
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
            item.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => SelectTab(tab)) });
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
            SelectTab(_tabs[Math.Min(index, _tabs.Count - 1)]);
        RefreshTabsStrip();
        SaveSession();
    }

    private void NavigateAddress()
    {
        var value = _address.Text?.Trim();
        if (string.IsNullOrWhiteSpace(value) || _activeTab is null)
            return;

        var destination = ResolveAddress(value);
        _address.Unfocus();
        try
        {
            EnsureBrowser(_activeTab).Source = destination;
        }
        catch (Exception ex)
        {
            _status.Text = "Не удалось перейти: " + ex.Message;
        }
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
            _status.Text = "Загрузка…";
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
                SaveSession();
            }

            if (_activeTab == tab)
            {
                _address.Text = tab.Url;
                _backButton.IsEnabled = tab.Browser?.CanGoBack == true;
                _forwardButton.IsEnabled = tab.Browser?.CanGoForward == true;
                _status.Text = args.Result == WebNavigationResult.Success ? tab.Title : "Не удалось открыть страницу";
            }
            RefreshTabsStrip();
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
                Bookmarks = _bookmarkStore.ExportForSync().Select(item =>
                    new SyncBookmark(item.Id, item.Title, item.Url, item.UpdatedUtc, item.IsDeleted)).ToList()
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

    private async Task OpenStoreAsync()
    {
        var page = new MobileStorePage(async url =>
        {
            await Navigation.PopModalAsync();
            if (_activeTab is null) await CreateTabAsync(url);
            else EnsureBrowser(_activeTab).Source = url;
        });
        await Navigation.PushModalAsync(new NavigationPage(page));
    }

    private async Task OpenSettingsAsync()
    {
        var page = new MobileSettingsPage(_settings, _historyStore, _passwordVault);
        page.SettingsChanged += (_, _) => ApplySettingsToTabs();
        page.BookmarksRequested += async () =>
        {
            await Navigation.PopModalAsync();
            await OpenBookmarksAsync();
        };
        page.FillPasswordRequested += async (_, _) => await FillSavedCredentialAsync();
        page.SyncRequested += async password => await SyncDevicesAsync(password);
        await Navigation.PushModalAsync(new NavigationPage(page));
    }

    private async Task OpenBookmarksAsync()
    {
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
                    SaveSession();
                }
            },
            item =>
            {
                _bookmarkStore.Delete(item.Id);
                return Task.CompletedTask;
            });
        await Navigation.PushModalAsync(new NavigationPage(page));
    }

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
        await Navigation.PushModalAsync(new NavigationPage(page));
    }

    private void ApplySettingsToTabs()
    {
        _settings = MobileBrowserSettings.Load();
        ApplyUiScale();
        foreach (var tab in _tabs)
        {
            if (tab.Browser is null || (_settings.MemorySaverEnabled && tab != _activeTab))
                continue;
            MobilePrivacyPlatform.Apply(tab.Browser, tab.Url);
            tab.Browser.Reload();
        }
        if (_activeTab is { } active)
            TrimInactiveBrowsers(active);
        _status.Text = $"Защита: {_settings.TrackingProtectionLevel}" +
                       (_settings.NoScriptEnabled ? " · NoScript" : "");
    }

    private void ApplyUiScale()
    {
        var scale = Math.Clamp(_settings.UiScale, 0.85, 1.25);
        foreach (var view in _scalableChrome)
            view.Scale = scale;
    }

    private void SaveSession()
    {
        try
        {
            var urls = _tabs.Select(tab => tab.Url)
                .Where(IsRestorableUrl)
                .Take(MaximumTabs)
                .ToList();
            Preferences.Default.Set("3rad.mobile.session.v1", JsonSerializer.Serialize(urls));
        }
        catch { }
    }

    // A WebView owns a Chromium/WebKit renderer and can consume substantial native
    // memory even when hidden. Tabs therefore keep metadata only until selected.
    // Memory saver keeps only the active renderer; disabling it retains one background renderer.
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
        MobilePasswordCapture.Attach(browser, (host, username, password) =>
            OfferSaveCredentialAsync(tab, host, username, password));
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

    private void TrimInactiveBrowsers(MobileBrowserTab active)
    {
        var inactiveToKeep = MobileBrowserSettings.Load().MemorySaverEnabled ? 0 : 1;
        var retained = _tabs.Where(t => t.Browser is not null && t != active)
            .TakeLast(inactiveToKeep)
            .ToHashSet();
        foreach (var tab in _tabs)
            if (tab != active && tab.Browser is not null && !retained.Contains(tab))
                ReleaseBrowser(tab);
    }

    private void ReleaseBrowser(MobileBrowserTab tab)
    {
        var browser = tab.Browser;
        if (browser is null)
            return;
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
    }
}
