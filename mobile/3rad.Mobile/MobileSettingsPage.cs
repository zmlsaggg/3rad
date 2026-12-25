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

    public event EventHandler? SettingsChanged;
    public event EventHandler? HistoryCleared;
    public event EventHandler? FillPasswordRequested;
    public event Func<Task>? BookmarksRequested;
    public event Func<string, Task>? SyncRequested;

    public MobileSettingsPage(MobileBrowserSettings settings, MobileHistoryStore history, MobilePasswordVault passwordVault)
    {
        _settings = settings;
        _history = history;
        _passwordVault = passwordVault;
        Title = "Настройки 3rad";
        BackgroundColor = Color.FromArgb("#111216");

        _searchEngine.ItemsSource = SharedSearchEngineCatalog.All.Select(item => item.Name).ToList();
        _searchEngine.SelectedIndex = Math.Max(0, SharedSearchEngineCatalog.All.ToList()
            .FindIndex(item => item.Id == settings.SearchEngine));

        _trackingLevel.ItemsSource = new[] { "Выкл.", "Базовая", "Сбалансированная", "Строгая" };
        _trackingLevel.SelectedIndex = settings.TrackingProtectionLevel switch
        {
            "off" => 0, "basic" => 1, "strict" => 3, _ => 2
        };

        _uiScale.ItemsSource = new[] { "85%", "90%", "100%", "110%", "120%", "125%" };
        _uiScale.SelectedIndex = settings.UiScale switch
        {
            <= 0.87 => 0, <= 0.95 => 1, <= 1.04 => 2, <= 1.15 => 3, <= 1.22 => 4, _ => 5
        };

        _scriptMode.ItemsSource = new[] { "Сбалансированный", "Строгий" };
        _scriptMode.SelectedIndex = settings.NoScriptMode == "strict" ? 1 : 0;
        _noScript.IsToggled = settings.NoScriptEnabled;
        _httpsOnly.IsToggled = settings.HttpsOnlyEnabled;
        _thirdPartyCookies.IsToggled = settings.BlockThirdPartyCookies;
        _notifications.IsToggled = settings.NotificationsEnabled;
        _restoreTabs.IsToggled = settings.RestoreTabsOnStartup;
        _memorySaver.IsToggled = settings.MemorySaverEnabled;
        _trustedSites.Text = string.Join(Environment.NewLine, settings.TrustedScriptSites);

        var content = new VerticalStackLayout
        {
            Padding = new Thickness(18, 12),
            Spacing = 14,
            Children =
            {
                Section("Поиск"),
                Field("Поисковая система", _searchEngine),
                Section("Приватность и защита"),
                Field("Защита от отслеживания", _trackingLevel),
                Toggle("NoScript · блокировать JavaScript", _noScript),
                Field("Режим NoScript", _scriptMode),
                new Label
                {
                    Text = "Сбалансированный режим оставляет JavaScript включённым и опирается на фильтр известных трекеров. " +
                           "Строгий режим выключает JavaScript на недоверенных доменах.",
                    TextColor = Color.FromArgb("#9ca0ad"),
                    FontSize = 12
                },
                Field("Доверенные домены (один на строку)", _trustedSites),
                MakeButton("Сохранить доверенные домены", SaveTrustedSitesAsync),
                Toggle("Только HTTPS", _httpsOnly),
                Toggle("Блокировать сторонние cookie (Android)", _thirdPartyCookies),
                Section("Пароли"),
                MakeButton("Менеджер паролей", OpenPasswordManagerAsync),
                MakeButton("Заполнить пароль на текущем сайте", RequestFillPasswordAsync),
                new Label
                {
                    Text = "Пароли сохраняются только после подтверждения и хранятся локально в зашифрованном хранилище.",
                    TextColor = Color.FromArgb("#9ca0ad"),
                    FontSize = 12
                },
#if ANDROID
                Section("Синхронизация"),
                MakeButton("Синхронизация устройств", RequestSyncAsync),
                new Label
                {
                    Text = "История и сохранённые пароли шифруются на устройстве мастер-паролем перед отправкой в Google Drive.",
                    TextColor = Color.FromArgb("#9ca0ad"),
                    FontSize = 12
                },
#endif
                Section("Производительность"),
                Toggle("Экономия памяти · закрывать фоновые WebView", _memorySaver),
                Section("Удобство"),
                Field("Размер интерфейса", _uiScale),
                MakeButton("Закладки", RequestBookmarksAsync),
                Toggle("Восстанавливать вкладки при запуске", _restoreTabs),
                Section("Уведомления"),
                Toggle("Разрешить системные уведомления", _notifications),
                MakeButton("Проверить уведомления", TestNotificationsAsync),
                MakeButton("Очистить историю", ClearHistoryAsync),
                Section("Совместимость"),
                new Label
                {
                    Text = "Tor, .onion и расширения Chrome пока не переносятся в мобильный движок. " +
                           "Адреса .onion блокируются, чтобы не отправлять их в обычный DNS. " +
                           "Пароли доступны через отдельный зашифрованный менеджер.",
                    TextColor = Color.FromArgb("#a7adba"),
                    FontSize = 12
                },
                MakeButton("Готово", async () => await Navigation.PopModalAsync())
            }
        };

        Content = new ScrollView { Content = content };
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
        _noScript.Toggled += (_, e) => { _settings.NoScriptEnabled = e.Value; SaveSettings(); };
        _httpsOnly.Toggled += (_, e) => { _settings.HttpsOnlyEnabled = e.Value; SaveSettings(); };
        _thirdPartyCookies.Toggled += (_, e) => { _settings.BlockThirdPartyCookies = e.Value; SaveSettings(); };
        _restoreTabs.Toggled += (_, e) => { _settings.RestoreTabsOnStartup = e.Value; SaveSettings(); };
        _memorySaver.Toggled += (_, e) => { _settings.MemorySaverEnabled = e.Value; SaveSettings(); };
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

    private async Task RequestBookmarksAsync()
    {
        if (BookmarksRequested is { } handler)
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

    private async Task RequestFillPasswordAsync()
    {
        await Navigation.PopModalAsync();
        FillPasswordRequested?.Invoke(this, EventArgs.Empty);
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

    private static Label Section(string text) => new()
    {
        Text = text,
        FontSize = 16,
        FontAttributes = FontAttributes.Bold,
        TextColor = Colors.White,
        Margin = new Thickness(0, 8, 0, 0)
    };

    private static View Field(string label, View input) => new VerticalStackLayout
    {
        Spacing = 5,
        Children =
        {
            new Label { Text = label, FontSize = 13, TextColor = Color.FromArgb("#c4c8d1") },
            input
        }
    };

    private static View Toggle(string label, Switch value) => new Grid
    {
        ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
        Children =
        {
            new Label { Text = label, TextColor = Colors.White, VerticalOptions = LayoutOptions.Center, FontSize = 14 },
            value
        }
    }.AlsoSetColumn(value, 1);

    private static Button MakeButton(string text, Func<Task> action)
    {
        var button = new Button
        {
            Text = text,
            BackgroundColor = Color.FromArgb("#303746"),
            TextColor = Colors.White,
            CornerRadius = 12
        };
        button.Clicked += async (_, _) => await action();
        return button;
    }
}

internal static class MobileGridExtensions
{
    public static Grid AlsoSetColumn(this Grid grid, View view, int column)
    {
        Grid.SetColumn(view, column);
        return grid;
    }
}

internal sealed class MobileHistoryPage : ContentPage
{
    public MobileHistoryPage(
        IReadOnlyList<MobileHistoryEntry> entries,
        Func<MobileHistoryEntry, Task> open,
        Func<Task> clear)
    {
        Title = "История";
        BackgroundColor = Color.FromArgb("#111216");
        var list = new VerticalStackLayout { Padding = 16, Spacing = 8 };
        foreach (var entry in entries)
        {
            var button = new Button
            {
                Text = $"{entry.Title}\n{entry.Url}\n{entry.VisitedAt.ToLocalTime():g}",
                HorizontalOptions = LayoutOptions.Fill,
                BackgroundColor = Color.FromArgb("#252a34"),
                TextColor = Colors.White,
                CornerRadius = 12,
                FontSize = 12
            };
            button.Clicked += async (_, _) => await open(entry);
            list.Children.Add(button);
        }

        if (entries.Count == 0)
            list.Children.Add(new Label { Text = "История пока пуста.", TextColor = Colors.White });

        var clearButton = new Button
        {
            Text = "Очистить историю",
            BackgroundColor = Color.FromArgb("#493039"),
            TextColor = Colors.White
        };
        clearButton.Clicked += async (_, _) => await clear();
        list.Children.Add(clearButton);
        Content = new ScrollView { Content = list };
    }
}
