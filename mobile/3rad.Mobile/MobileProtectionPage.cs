#if ANDROID
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobileProtectionPage : ContentPage
{
    private readonly MobileBrowserSettings _settings;
    private readonly Func<Task> _settingsChanged;
    private readonly Switch _enabled = CreateSwitch();
    private readonly Switch _easyList = CreateSwitch();
    private readonly Switch _easyPrivacy = CreateSwitch();
    private readonly Switch _malware = CreateSwitch();
    private readonly Editor _allowedSites = CreateEditor();
    private readonly Editor _customBlocked = CreateEditor();
    private readonly Label _summary = CreateSummaryLabel();
    private readonly VerticalStackLayout _listStatuses = new() { Spacing = 9 };
    private readonly Button _updateButton;

    public MobileProtectionPage(MobileBrowserSettings settings, Func<Task> settingsChanged)
    {
        _settings = settings;
        _settingsChanged = settingsChanged;
        Title = "Защита";
        BackgroundColor = Color.FromArgb("#101116");

        _enabled.IsToggled = settings.AdBlockingEnabled;
        _easyList.IsToggled = settings.EasyListEnabled;
        _easyPrivacy.IsToggled = settings.EasyPrivacyEnabled;
        _malware.IsToggled = settings.MalwareProtectionEnabled;
        _allowedSites.Text = string.Join(Environment.NewLine, settings.AdBlockAllowedSites);
        _customBlocked.Text = string.Join(Environment.NewLine, settings.CustomBlockedDomains);

        var header = new VerticalStackLayout
        {
            Spacing = 5,
            Margin = new Thickness(18, 18, 18, 8),
            Children =
            {
                new Label { Text = "Защита и фильтры", FontSize = 25, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = "Сетевая блокировка рекламы, трекеров и доменов с вредоносными сайтами.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
            }
        };

        var switches = Card(
            Toggle("Сетевая блокировка", "Отключает запросы к доменам из включённых списков.", _enabled),
            Toggle("EasyList", "Рекламные серверы и домены.", _easyList),
            Toggle("EasyPrivacy", "Известные домены аналитики и отслеживания.", _easyPrivacy),
            Toggle("URLhaus", "Блокировка доменов, связанных с распространением вредоносных файлов.", _malware));

        _listStatuses.Children.Add(new Label
        {
            Text = "СОСТОЯНИЕ СПИСКОВ",
            FontSize = 10,
            FontAttributes = FontAttributes.Bold,
            CharacterSpacing = 1.3,
            TextColor = Color.FromArgb("#c8b7ff"),
            Margin = new Thickness(3, 0, 0, 1)
        });

        _updateButton = ActionButton("Обновить списки", UpdateListsAsync, "#5147a8");
        var resetStats = ActionButton("Сбросить статистику", ResetStatistics, "#303849");
        var custom = Card(
            Section("Исключения"),
            Field("Разрешённые сайты · один домен на строку", _allowedSites),
            Field("Пользовательские блокировки · один домен на строку", _customBlocked),
            ActionButton("Сохранить правила", SaveSettingsAsync, "#303849"));

        var limitations = new Label
        {
            Text = "Поддерживается безопасный доменный поднабор ABP: ||domain^, отдельные third-party правила и hosts-файлы. Правила с URL-путями, типами ресурсов, скриптлетами и косметическими CSS-селекторами не применяются и считаются пропущенными. Поэтому это не полная реализация uBlock Origin. Списки обновляются с интервалом, ручное обновление доступно ниже.",
            FontSize = 11,
            TextColor = Color.FromArgb("#aab2c0"),
            Margin = new Thickness(4, 2, 4, 4)
        };

        var refreshStats = ActionButton("Обновить статистику", RefreshStatusAsync, "#303849");
        var done = ActionButton("Готово", async () => await Navigation.PopModalAsync(), "#5147a8");
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 13,
                Padding = new Thickness(16, 0, 16, 24),
                Children =
                {
                    header,
                    switches,
                    Card(Section("Статистика"), _summary, resetStats, refreshStats),
                    Card(_listStatuses),
                    _updateButton,
                    custom,
                    limitations,
                    done
                }
            }
        };

        _enabled.Toggled += async (_, _) => await SaveSettingsAsync();
        _easyList.Toggled += async (_, _) => await SaveSettingsAsync();
        _easyPrivacy.Toggled += async (_, _) => await SaveSettingsAsync();
        _malware.Toggled += async (_, _) => await SaveSettingsAsync();
        Appearing += async (_, _) => await RefreshStatusAsync();
    }

    private async Task SaveSettingsAsync()
    {
        _settings.AdBlockingEnabled = _enabled.IsToggled;
        _settings.EasyListEnabled = _easyList.IsToggled;
        _settings.EasyPrivacyEnabled = _easyPrivacy.IsToggled;
        _settings.MalwareProtectionEnabled = _malware.IsToggled;
        _settings.AdBlockAllowedSites = ParseDomains(_allowedSites.Text);
        _settings.CustomBlockedDomains = ParseDomains(_customBlocked.Text);
        _settings.Save();
        await _settingsChanged();
        await RefreshStatusAsync();
    }

    private async Task UpdateListsAsync()
    {
        _updateButton.IsEnabled = false;
        _updateButton.Text = "Загружаю списки…";
        try
        {
            await MobileFilterListService.UpdateNowAsync();
            await RefreshStatusAsync();
            await DisplayAlertAsync("Защита 3rad", "Загрузка фильтров завершена. Если какой-либо источник недоступен, сохранённая предыдущая версия списка продолжает работать.", "Понятно");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Не удалось обновить фильтры", ex.Message, "Понятно");
        }
        finally
        {
            _updateButton.IsEnabled = true;
            _updateButton.Text = "Обновить списки";
        }
    }

    private async Task RefreshStatusAsync()
    {
        var status = MobileFilterListService.GetStatus();
        _summary.Text =
            $"Заблокировано с запуска: {status.TotalBlocked:N0}\n" +
            $"Загружено поддерживаемых доменных правил: {status.TotalRules:N0}\n" +
            $"Последнее обновление: {(status.LastUpdateUtc is { } updated ? updated.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "ещё не выполнялось")}";

        _listStatuses.Children.Clear();
        _listStatuses.Children.Add(Section("СОСТОЯНИЕ СПИСКОВ"));
        foreach (var list in status.Lists)
        {
            var detail = list.IsLoaded
                ? $"{list.ParsedRules:N0} правил · {list.SkippedRules:N0} неподдерживаемых · {list.DownloadedBytes / 1024:N0} КБ"
                : "Список ещё не загружен";
            var updatedText = list.UpdatedUtc is { } date
                ? $" · {date.ToLocalTime():dd.MM.yyyy HH:mm}"
                : string.Empty;
            var errorText = string.IsNullOrWhiteSpace(list.LastError)
                ? string.Empty
                : "\nПоследняя ошибка: " + list.LastError;
            _listStatuses.Children.Add(new VerticalStackLayout
            {
                Spacing = 3,
                Children =
                {
                    new Label { Text = list.Name + updatedText, FontSize = 13, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                    new Label { Text = detail + errorText, FontSize = 10.5, TextColor = string.IsNullOrWhiteSpace(list.LastError) ? Color.FromArgb("#929baa") : Color.FromArgb("#ff9d9d") }
                }
            });
        }

        if (status.TopSources.Count > 0)
        {
            _listStatuses.Children.Add(new Label
            {
                Text = "БЛОКИРОВКИ ПО ИСТОЧНИКУ",
                FontSize = 10,
                FontAttributes = FontAttributes.Bold,
                CharacterSpacing = 1.2,
                TextColor = Color.FromArgb("#c8b7ff"),
                Margin = new Thickness(0, 7, 0, 0)
            });
            foreach (var source in status.TopSources)
                _listStatuses.Children.Add(new Label
                {
                    Text = $"{source.Source} · {source.Count:N0}",
                    FontSize = 11,
                    TextColor = Color.FromArgb("#aab2c0")
                });
        }

        if (status.TopSites.Count > 0)
        {
            _listStatuses.Children.Add(new Label
            {
                Text = "Чаще всего блокировались запросы со страниц:",
                FontSize = 11,
                TextColor = Color.FromArgb("#c8b7ff"),
                Margin = new Thickness(0, 6, 0, 0)
            });
            foreach (var site in status.TopSites)
                _listStatuses.Children.Add(new Label
                {
                    Text = $"{site.Host} · {site.Count:N0}",
                    FontSize = 11,
                    TextColor = Color.FromArgb("#aab2c0")
                });
        }
    }

    private Task ResetStatistics()
    {
        MobileFilterListService.ResetStatistics();
        return RefreshStatusAsync();
    }

    private static List<string> ParseDomains(string? text) =>
        (text ?? string.Empty)
            .Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim().TrimStart('*', '.').TrimEnd('.').ToLowerInvariant())
            .Where(value => value.Length is > 2 and <= 253 &&
                            Uri.CheckHostName(value) == UriHostNameType.Dns &&
                            value.Contains('.'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(500)
            .ToList();

    private static Switch CreateSwitch() => new()
    {
        OnColor = Color.FromArgb("#7765d7"),
        ThumbColor = Colors.White,
        Scale = 0.93
    };

    private static Editor CreateEditor() => new()
    {
        HeightRequest = 100,
        AutoSize = EditorAutoSizeOption.Disabled,
        BackgroundColor = Color.FromArgb("#20242e"),
        TextColor = Colors.White,
        PlaceholderColor = Color.FromArgb("#788293"),
        FontSize = 12
    };

    private static Label CreateSummaryLabel() => new()
    {
        FontSize = 12,
        TextColor = Color.FromArgb("#aab2c0")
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

    private static View Field(string label, View input) => new VerticalStackLayout
    {
        Spacing = 5,
        Children =
        {
            new Label { Text = label, FontSize = 11, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#aab2c0") },
            input
        }
    };

    private static View Section(string title) => new Label
    {
        Text = title.ToUpperInvariant(),
        FontSize = 10,
        FontAttributes = FontAttributes.Bold,
        CharacterSpacing = 1.3,
        TextColor = Color.FromArgb("#c8b7ff"),
        Margin = new Thickness(3, 0, 0, 0)
    };

    private static Border Card(params View[] children)
    {
        var stack = new VerticalStackLayout { Spacing = 13 };
        foreach (var child in children)
            stack.Children.Add(child);
        return new Border
        {
            Padding = 15,
            BackgroundColor = Color.FromArgb("#1a1e27"),
            Stroke = Color.FromArgb("#303746"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 17 },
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
            FontAttributes = FontAttributes.Bold
        };
        button.Clicked += async (_, _) => await action();
        return button;
    }
}
#endif
