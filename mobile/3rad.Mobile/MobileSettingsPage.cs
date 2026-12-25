using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using ThreeRad.Shared;

namespace ThreeRad.Mobile;

internal sealed class MobileSettingsPage : ContentPage
{
    private readonly MobileBrowserSettings _settings;
    private readonly MobileHistoryStore _history;
    private readonly MobilePasswordVault _passwordVault;
    private readonly Picker _searchEngine = new();
    private readonly Picker _trackingLevel = new();
    private readonly Picker _scriptMode = new();
    private readonly Picker _uiScale = new();
    private readonly Editor _trustedSites = new();
    private readonly Switch _noScript = new();
    private readonly Switch _httpsOnly = new();
    private readonly Switch _thirdPartyCookies = new();
    private readonly Switch _notifications = new();
    private readonly Switch _restoreTabs = new();
    private readonly Switch _memorySaver = new();
    private readonly Switch _remoteSearchSuggestions = new();
    private readonly Entry _downloadsSubfolder = new();

    public event EventHandler? SettingsChanged;
    public event EventHandler? HistoryCleared;
    public event Func<Task>? BookmarksRequested;
    public event Func<Task>? DownloadsRequested;
    public event Func<Task>? SiteSettingsRequested;
    public event Func<Task>? ClearBrowsingDataRequested;
    public event Func<Task>? ProtectionSettingsRequested;
    public event Func<Task>? DataTransferRequested;
    public event Func<string, Task>? SyncRequested;

    public MobileSettingsPage(
        MobileBrowserSettings settings,
        MobileHistoryStore history,
        MobilePasswordVault passwordVault)
    {
        _settings = settings;
        _history = history;
        _passwordVault = passwordVault;
        Title = "Настройки";
        BackgroundColor = Color.FromArgb("#101116");

        ConfigurePicker(_searchEngine);
        _searchEngine.ItemsSource = SharedSearchEngineCatalog.All.Select(item => item.Name).ToList();
        _searchEngine.SelectedIndex = Math.Max(0, SharedSearchEngineCatalog.All.ToList()
            .FindIndex(item => item.Id == settings.SearchEngine));

        ConfigurePicker(_trackingLevel);
        _trackingLevel.ItemsSource = new[] { "Выключено", "Базовая", "Сбалансированная", "Строгая" };
        _trackingLevel.SelectedIndex = settings.TrackingProtectionLevel switch
        {
            "off" => 0, "basic" => 1, "strict" => 3, _ => 2
        };

        ConfigurePicker(_uiScale);
        _uiScale.ItemsSource = new[] { "85%", "90%", "100%", "110%", "120%", "125%" };
        _uiScale.SelectedIndex = settings.UiScale switch
        {
            <= 0.87 => 0, <= 0.95 => 1, <= 1.04 => 2, <= 1.15 => 3, <= 1.22 => 4, _ => 5
        };

        ConfigurePicker(_scriptMode);
        _scriptMode.ItemsSource = new[] { "Сбалансированный", "Строгий" };
        _scriptMode.SelectedIndex = settings.NoScriptMode == "strict" ? 1 : 0;

        ConfigureSwitch(_noScript, settings.NoScriptEnabled);
        ConfigureSwitch(_httpsOnly, settings.HttpsOnlyEnabled);
        ConfigureSwitch(_thirdPartyCookies, settings.BlockThirdPartyCookies);
        ConfigureSwitch(_notifications, settings.NotificationsEnabled);
        ConfigureSwitch(_restoreTabs, settings.RestoreTabsOnStartup);
        ConfigureSwitch(_memorySaver, settings.MemorySaverEnabled);
        ConfigureSwitch(_remoteSearchSuggestions, settings.RemoteSearchSuggestionsEnabled);

        _downloadsSubfolder.Text = settings.DownloadsSubfolder;
        _downloadsSubfolder.Placeholder = "3rad";
        _downloadsSubfolder.TextColor = Colors.White;
        _downloadsSubfolder.PlaceholderColor = Color.FromArgb("#788293");
        _downloadsSubfolder.BackgroundColor = Color.FromArgb("#20242e");
        _downloadsSubfolder.FontSize = 13;
        _downloadsSubfolder.HeightRequest = 43;
        _downloadsSubfolder.MaxLength = 32;

        _trustedSites.Text = string.Join(Environment.NewLine, settings.TrustedScriptSites);
        _trustedSites.HeightRequest = 112;
        _trustedSites.AutoSize = EditorAutoSizeOption.Disabled;
        _trustedSites.BackgroundColor = Color.FromArgb("#20242e");
        _trustedSites.TextColor = Colors.White;
        _trustedSites.Placeholder = "example.com\n*.trusted.example";
        _trustedSites.PlaceholderColor = Color.FromArgb("#788293");

        var header = new VerticalStackLayout
        {
            Spacing = 5,
            Margin = new Thickness(18, 19, 18, 8),
            Children =
            {
                new Label { Text = "Настройки 3rad", FontSize = 26, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = "Управление браузером и защитой на устройстве.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
            }
        };

        var content = new VerticalStackLayout
        {
            Padding = new Thickness(16, 0, 16, 25),
            Spacing = 13,
            Children =
            {
                Section("Общие"),
                Card(
                    Field("Поисковая система", _searchEngine),
                    Field("Размер интерфейса", _uiScale),
                    Toggle("Восстанавливать вкладки при запуске", "Открыть последние страницы после перезапуска.", _restoreTabs),
                    Toggle("Удалённые поисковые подсказки", "Отправлять набираемый текст выбранной поисковой системе для автодополнения. Выключено — только локальная история.", _remoteSearchSuggestions),
                    new Label
                    {
                        Text = "Удалённые подсказки доступны для DuckDuckGo, Google и Bing. Для остальных поисковиков показываются только локальные результаты.",
                        FontSize = 10.5,
                        TextColor = Color.FromArgb("#929baa")
                    }),
                Section("Приватность и защита"),
                Card(
                    Field("Защита от отслеживания", _trackingLevel),
                    Toggle("NoScript · блокировать JavaScript", "Строгий режим выключает скрипты на недоверенных доменах.", _noScript),
                    Field("Режим NoScript", _scriptMode),
                    new Label
                    {
                        Text = "Сбалансированный режим оставляет JavaScript включённым и блокирует известные трекеры. Строгий режим отключает JavaScript, пока домен не добавлен в доверенные.",
                        FontSize = 11,
                        TextColor = Color.FromArgb("#9ca4b4")
                    },
                    Field("Доверенные домены · один на строку", _trustedSites),
                    ActionButton("Сохранить доверенные домены", SaveTrustedSitesAsync, "#303849"),
                    Toggle("Только HTTPS", "Автоматически повышать обычные HTTP-ссылки до HTTPS.", _httpsOnly)
#if ANDROID
                    ,
                    Toggle("Блокировать сторонние cookie", "Ограничивает сторонние cookie в Android WebView.", _thirdPartyCookies),
                    ActionButton("Настройки сайтов и разрешения", RequestSiteSettingsAsync, "#453b8d"),
                    ActionButton("Защита и фильтры", RequestProtectionSettingsAsync, "#453b8d")
#endif
                ),
                Section("Пароли и закладки"),
                Card(
                    ActionButton("Менеджер паролей", OpenPasswordManagerAsync, "#453b8d"),
                    new Label
                    {
                        Text = "Пароли сохраняются только после подтверждения и хранятся локально в зашифрованном хранилище.",
                        FontSize = 11,
                        TextColor = Color.FromArgb("#9ca4b4")
                    },
                    ActionButton("Открыть закладки", RequestBookmarksAsync, "#303849")),
#if ANDROID
                Section("Загрузки и перенос данных"),
                Card(
                    ActionButton("Открыть загрузки", RequestDownloadsAsync, "#303849"),
                    Field("Папка внутри Downloads", _downloadsSubfolder),
                    ActionButton("Сохранить папку загрузок", SaveDownloadsFolderAsync, "#303849"),
                    new Label
                    {
                        Text = "Android 10+: публичная папка Downloads/" + settings.DownloadsSubfolder + ". Android 9 и старше: изолированное хранилище приложения. При совпадении имён добавляется суффикс (1), (2) и т. д.",
                        FontSize = 10.5,
                        TextColor = Color.FromArgb("#929baa")
                    },
                    ActionButton("Импорт или экспорт браузерных данных", RequestDataTransferAsync, "#453b8d"),
                    new Label
                    {
                        Text = "Импорт доступен через экспортированные HTML-закладки и CSV-пароли. Android изолирует приватные профили приложений, поэтому 3rad не читает закрытые базы Chrome/Firefox напрямую.",
                        FontSize = 11,
                        TextColor = Color.FromArgb("#9ca4b4")
                    }),
                Section("Синхронизация устройств"),
                Card(
                    ActionButton("Синхронизировать с Google Drive", RequestSyncAsync, "#5147a8"),
                    new Label
                    {
                        Text = "История, пароли, cookies и закладки шифруются на устройстве мастер-паролем перед отправкой в скрытую папку appDataFolder вашего Google Drive. Настройки браузера и сами загруженные файлы не синхронизируются.",
                        FontSize = 11,
                        TextColor = Color.FromArgb("#9ca4b4")
                    }),
#endif
                Section("Производительность"),
                Card(
                    Toggle("Экономия памяти", "Приостанавливать неактивные страницы без выгрузки WebView; воспроизведение аудио и видео не прерывается.", _memorySaver)),
                Section("Уведомления и данные"),
                Card(
                    Toggle("Разрешить системные уведомления", "Управляется также настройками Android.", _notifications),
                    ActionButton("Проверить уведомления", TestNotificationsAsync, "#303849")
#if ANDROID
                    ,
                    ActionButton("Очистить данные браузера", RequestClearBrowsingDataAsync, "#493039")
#endif
                    ),
                Section("Ограничения мобильной версии"),
                Card(
                    new Label
                    {
                        Text = "Мобильный движок использует системный Android WebView. Установка расширений Chrome и маршрутизация через Tor здесь не поддерживаются. Отдельный режим инкогнито пока не включён, поскольку вкладки используют общее хранилище cookies Android WebView.",
                        FontSize = 11,
                        TextColor = Color.FromArgb("#aab2c0")
                    }),
                Section("О приложении"),
                Card(
                    ActionButton("Политика конфиденциальности", OpenPrivacyPolicyAsync, "#303849"),
                    ActionButton("Готово", async () => await Navigation.PopModalAsync(), "#5147a8"))
            }
        };

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 0,
                Children = { header, content }
            }
        };

        _searchEngine.SelectedIndexChanged += (_, _) =>
        {
            if (_searchEngine.SelectedIndex >= 0)
                _settings.SearchEngine = SharedSearchEngineCatalog.All[_searchEngine.SelectedIndex].Id;
            SaveSettings();
        };
        _trackingLevel.SelectedIndexChanged += (_, _) =>
        {
            _settings.TrackingProtectionLevel = _trackingLevel.SelectedIndex switch
            {
                0 => "off", 1 => "basic", 3 => "strict", _ => "balanced"
            };
            SaveSettings();
        };
        _scriptMode.SelectedIndexChanged += (_, _) =>
        {
            _settings.NoScriptMode = _scriptMode.SelectedIndex == 1 ? "strict" : "balanced";
            SaveSettings();
        };
        _uiScale.SelectedIndexChanged += (_, _) =>
        {
            _settings.UiScale = _uiScale.SelectedIndex switch
            {
                0 => 0.85, 1 => 0.9, 3 => 1.1, 4 => 1.2, 5 => 1.25, _ => 1.0
            };
            SaveSettings();
        };
        _noScript.Toggled += (_, e) => { _settings.NoScriptEnabled = e.Value; SaveSettings(); };
        _httpsOnly.Toggled += (_, e) => { _settings.HttpsOnlyEnabled = e.Value; SaveSettings(); };
        _thirdPartyCookies.Toggled += (_, e) => { _settings.BlockThirdPartyCookies = e.Value; SaveSettings(); };
        _restoreTabs.Toggled += (_, e) => { _settings.RestoreTabsOnStartup = e.Value; SaveSettings(); };
        _memorySaver.Toggled += (_, e) => { _settings.MemorySaverEnabled = e.Value; SaveSettings(); };
        _remoteSearchSuggestions.Toggled += (_, e) =>
        {
            _settings.RemoteSearchSuggestionsEnabled = e.Value;
            SaveSettings();
        };
        _notifications.Toggled += async (_, e) =>
        {
            _settings.NotificationsEnabled = e.Value;
            if (e.Value && !await MobileNotificationService.RequestPermissionAsync())
            {
                _settings.NotificationsEnabled = false;
                _notifications.IsToggled = false;
                await DisplayAlertAsync("Уведомления", "Системное разрешение не выдано. Его можно включить в настройках ОС.", "Понятно");
            }
            SaveSettings();
        };
        _trustedSites.TextChanged += (_, e) =>
        {
            _settings.TrustedScriptSites = ParseTrustedSites(e.NewTextValue);
            _settings.Save();
        };
    }

    private async Task RequestClearBrowsingDataAsync()
    {
        if (ClearBrowsingDataRequested is { } handler)
            await handler();
    }

    private async Task RequestProtectionSettingsAsync()
    {
        if (ProtectionSettingsRequested is { } handler)
            await handler();
    }

    private async Task RequestSiteSettingsAsync()
    {
        if (SiteSettingsRequested is { } handler)
            await handler();
    }

    private async Task RequestBookmarksAsync()
    {
        if (BookmarksRequested is { } handler)
            await handler();
    }

    private async Task SaveDownloadsFolderAsync()
    {
        _settings.DownloadsSubfolder =
            MobileBrowserSettings.NormalizeDownloadsSubfolder(_downloadsSubfolder.Text);
        _downloadsSubfolder.Text = _settings.DownloadsSubfolder;
        SaveSettings();
        await DisplayAlertAsync(
            "Папка загрузок",
            $"Android 10+: Downloads/{_settings.DownloadsSubfolder}. На старых версиях Android используется изолированная папка приложения.",
            "Понятно");
    }

    private async Task RequestDownloadsAsync()
    {
        if (DownloadsRequested is { } handler)
            await handler();
    }

    private async Task RequestDataTransferAsync()
    {
        if (DataTransferRequested is { } handler)
            await handler();
    }

    private async Task RequestSyncAsync()
    {
        var masterPassword = await MobileSyncPasswordPage.ShowAsync(this);
        if (string.IsNullOrEmpty(masterPassword))
            return;
        await Navigation.PopModalAsync();
        if (SyncRequested is { } handler)
            await handler(masterPassword);
    }

    private async Task OpenPasswordManagerAsync()
    {
        await Navigation.PushAsync(new MobilePasswordManagerPage(_passwordVault));
    }

    private void SaveSettings()
    {
        _settings.Save();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private Task SaveTrustedSitesAsync()
    {
        _settings.TrustedScriptSites = ParseTrustedSites(_trustedSites.Text);
        SaveSettings();
        return Task.CompletedTask;
    }

    private async Task OpenPrivacyPolicyAsync()
    {
        await Launcher.Default.OpenAsync("https://zmlsaggg.github.io/privacy.html");
    }

    private async Task TestNotificationsAsync()
    {
        var shown = await MobileNotificationService.ShowAsync("3rad", "Системные уведомления работают.");
        if (!shown)
            await DisplayAlertAsync("Уведомления", "Не удалось отправить уведомление. Проверьте разрешение в настройках ОС.", "Понятно");
    }

    private async Task ClearHistoryAsync()
    {
        var accepted = await DisplayAlertAsync("Очистить историю?", "История посещённых сайтов будет удалена с устройства.", "Очистить", "Отмена");
        if (!accepted) return;
        await _history.ClearAsync();
        HistoryCleared?.Invoke(this, EventArgs.Empty);
        await DisplayAlertAsync("История", "История очищена.", "OK");
    }

    private void ConfigurePicker(Picker picker)
    {
        picker.TextColor = Colors.White;
        picker.TitleColor = Color.FromArgb("#929baa");
        picker.BackgroundColor = Color.FromArgb("#20242e");
        picker.FontSize = 13;
        picker.HeightRequest = 45;
    }

    private static void ConfigureSwitch(Switch toggle, bool value)
    {
        toggle.IsToggled = value;
        toggle.OnColor = Color.FromArgb("#7765d7");
        toggle.ThumbColor = Colors.White;
        toggle.Scale = 0.93;
    }

    private static View Field(string label, View input) => new VerticalStackLayout
    {
        Spacing = 6,
        Children =
        {
            new Label { Text = label, FontSize = 11, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#aab2c0") },
            input
        }
    };

    private static View Toggle(string title, string description, Switch control)
    {
        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 12
        };
        grid.Add(new VerticalStackLayout
        {
            Spacing = 3,
            Children =
            {
                new Label { Text = title, FontSize = 13, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = description, FontSize = 10.5, TextColor = Color.FromArgb("#929baa") }
            }
        }, 0, 0);
        grid.Add(control, 1, 0);
        return grid;
    }

    private static View Section(string title) => new Label
    {
        Text = title.ToUpperInvariant(),
        FontSize = 10,
        FontAttributes = FontAttributes.Bold,
        CharacterSpacing = 1.5,
        TextColor = Color.FromArgb("#c8b7ff"),
        Margin = new Thickness(3, 8, 0, 0)
    };

    private static Border Card(params View[] children)
    {
        var stack = new VerticalStackLayout { Spacing = 14 };
        foreach (var child in children)
            stack.Children.Add(child);
        return new Border
        {
            Padding = 15,
            BackgroundColor = Color.FromArgb("#1a1e27"),
            Stroke = Color.FromArgb("#303746"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
            Content = stack
        };
    }

    private static Button ActionButton(string text, Func<Task> action, string background)
    {
        var button = new Button
        {
            Text = text,
            BackgroundColor = Color.FromArgb(background),
            TextColor = Colors.White,
            CornerRadius = 12,
            HeightRequest = 43,
            Padding = new Thickness(14, 8),
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Fill
        };
        button.Clicked += async (_, _) => await action();
        return button;
    }

    private static List<string> ParseTrustedSites(string? text) =>
        (text ?? "").Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim().ToLowerInvariant())
            .Where(value =>
            {
                var wildcard = value.StartsWith("*.", StringComparison.Ordinal);
                var host = wildcard ? value[2..] : value;
                return host.Length is > 0 and <= 253 &&
                       Uri.CheckHostName(host) == UriHostNameType.Dns &&
                       !host.Contains('*') &&
                       host.Split('.').All(label => label.Length is > 0 and <= 63 &&
                           label[0] != '-' && label[^1] != '-' &&
                           label.All(character => char.IsAsciiLetterOrDigit(character) || character == '-'));
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(200)
            .ToList();

}