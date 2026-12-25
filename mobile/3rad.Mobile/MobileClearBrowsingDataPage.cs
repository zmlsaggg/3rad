using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed record MobileClearBrowsingDataOptions(
    DateTimeOffset? HistorySinceUtc,
    bool ClearHistory,
    bool ClearCookies,
    bool ClearCache,
    bool ClearSiteData,
    bool ClearSitePermissions,
    bool ClearPasswords,
    bool ClearTabSession,
    bool ClearDownloadHistory,
    bool DeleteDownloadedFiles);

internal sealed class MobileClearBrowsingDataPage : ContentPage
{
    private readonly Func<MobileClearBrowsingDataOptions, Task> _clear;
    private readonly Picker _timeRange = new()
    {
        ItemsSource = new[] { "За последний час", "За последние сутки", "За последние 7 дней", "За всё время" },
        SelectedIndex = 3,
        TextColor = Colors.White,
        TitleColor = Color.FromArgb("#929baa"),
        BackgroundColor = Color.FromArgb("#20242e"),
        FontSize = 13,
        HeightRequest = 45
    };

    private readonly Switch _history = CreateSwitch(true);
    private readonly Switch _cookies = CreateSwitch(true);
    private readonly Switch _cache = CreateSwitch(true);
    private readonly Switch _siteData = CreateSwitch(true);
    private readonly Switch _permissions = CreateSwitch(false);
    private readonly Switch _passwords = CreateSwitch(false);
    private readonly Switch _session = CreateSwitch(false);
    private readonly Switch _downloadHistory = CreateSwitch(false);
    private readonly Switch _downloadedFiles = CreateSwitch(false);
    private readonly Button _clearButton;

    public MobileClearBrowsingDataPage(Func<MobileClearBrowsingDataOptions, Task> clear)
    {
        _clear = clear;
        Title = "Очистка данных";
        BackgroundColor = Color.FromArgb("#101116");

        var header = new VerticalStackLayout
        {
            Spacing = 5,
            Margin = new Thickness(18, 18, 18, 8),
            Children =
            {
                new Label { Text = "Очистка данных браузера", FontSize = 24, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = "Отметь только то, что действительно нужно удалить. Пароли и скачанные файлы по умолчанию не затрагиваются.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
            }
        };

        var historyOptions = Card(
            Section("История"),
            Toggle("История посещений", "Удаляет записи посещённых страниц за выбранный период.", _history),
            Field("Период", _timeRange));

        var websiteOptions = Card(
            Section("Данные сайтов"),
            Toggle("Cookies", "Удаляет все cookies общего профиля WebView. Для токенов авторизации в LocalStorage дополнительно выбери «Данные сайтов».", _cookies),
            Toggle("Кэш и временные файлы", "Удаляет HTTP-кэш WebView для всех сайтов.", _cache),
            Toggle("Данные сайтов и LocalStorage", "Удаляет HTML5 Web Storage и legacy WebSQL для всего профиля. IndexedDB и OPFS системный WebView не очищает этим API.", _siteData),
            Toggle("Разрешения сайтов", "Сбрасывает сохранённые решения камеры, микрофона и геолокации.", _permissions));

        var personalOptions = Card(
            Section("Локальные данные"),
            Toggle("Сохранённые пароли", "Удаляет зашифрованное хранилище паролей 3rad.", _passwords),
            Toggle("Сохранённая сессия вкладок", "Стирает список URL для восстановления при следующем запуске. Текущие вкладки не закрываются.", _session));

        var downloadOptions = Card(
            Section("Загрузки"),
            Toggle("История загрузок 3rad", "Удаляет только список загрузок внутри браузера.", _downloadHistory),
            Toggle("Скачанные файлы", "Удаляет файлы только заданий, отслеживаемых 3rad, и отменяет эти задания в системном Download Manager. Отдельное подтверждение.", _downloadedFiles));

        var note = new Label
        {
            Text = "Важно: Android WebView очищает cookies, кэш и WebStorage только целиком, без фильтра по возрасту. WebStorage включает HTML5 Web Storage и legacy WebSQL, но не гарантирует удаление IndexedDB/OPFS. Период применяется только к истории посещений.",
            FontSize = 11,
            TextColor = Color.FromArgb("#c8b7ff"),
            Margin = new Thickness(4, 2, 4, 4)
        };

        _clearButton = ActionButton("Очистить выбранные данные", ClearAsync, "#493039");
        var cancel = ActionButton("Отмена", async () => await Navigation.PopModalAsync(), "#303849");
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 13,
                Padding = new Thickness(16, 0, 16, 24),
                Children = { header, historyOptions, websiteOptions, personalOptions, downloadOptions, note, _clearButton, cancel }
            }
        };

        foreach (var toggle in new[]
                 {
                     _history, _cookies, _cache, _siteData, _permissions,
                     _passwords, _session, _downloadHistory, _downloadedFiles
                 })
            toggle.Toggled += (_, _) => UpdateClearButton();

        UpdateClearButton();
    }

    private async Task ClearAsync()
    {
        var selected = SelectedOptions();
        if (!selected.Any)
            return;

        var description = string.Join("\n", selected.Labels);
        var warning = selected.Options.DeleteDownloadedFiles
            ? "\n\nВнимание: системный Download Manager также отменит незавершённые загрузки и удалит файлы, связанные с выбранными заданиями."
            : string.Empty;
        var accepted = await DisplayAlertAsync(
            "Очистить выбранные данные?",
            description + warning,
            "Очистить",
            "Отмена");
        if (!accepted)
            return;

        _clearButton.IsEnabled = false;
        try
        {
            await _clear(selected.Options);
            await DisplayAlertAsync("3rad", "Выбранные данные очищены.", "Понятно");
            await Navigation.PopModalAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Не удалось очистить данные", ex.Message, "Понятно");
        }
        finally
        {
            UpdateClearButton();
        }
    }

    private (MobileClearBrowsingDataOptions Options, List<string> Labels, bool Any) SelectedOptions()
    {
        DateTimeOffset? since = _timeRange.SelectedIndex switch
        {
            0 => DateTimeOffset.UtcNow.AddHours(-1),
            1 => DateTimeOffset.UtcNow.AddDays(-1),
            2 => DateTimeOffset.UtcNow.AddDays(-7),
            _ => null
        };
        var options = new MobileClearBrowsingDataOptions(
            since,
            _history.IsToggled,
            _cookies.IsToggled,
            _cache.IsToggled,
            _siteData.IsToggled,
            _permissions.IsToggled,
            _passwords.IsToggled,
            _session.IsToggled,
            _downloadHistory.IsToggled,
            _downloadedFiles.IsToggled);
        var labels = new List<string>();
        if (options.ClearHistory) labels.Add("История посещений");
        if (options.ClearCookies) labels.Add("Cookies общего WebView профиля");
        if (options.ClearCache) labels.Add("Кэш и временные файлы");
        if (options.ClearSiteData) labels.Add("Данные сайтов и LocalStorage");
        if (options.ClearSitePermissions) labels.Add("Разрешения сайтов");
        if (options.ClearPasswords) labels.Add("Сохранённые пароли");
        if (options.ClearTabSession) labels.Add("Сохранённая сессия вкладок");
        if (options.ClearDownloadHistory) labels.Add("История загрузок 3rad");
        if (options.DeleteDownloadedFiles) labels.Add("Файлы заданий 3rad + отмена этих загрузок");
        return (options, labels, labels.Count > 0);
    }

    private void UpdateClearButton() =>
        _clearButton.IsEnabled = SelectedOptions().Any;

    private static Switch CreateSwitch(bool initial)
    {
        var toggle = new Switch
        {
            IsToggled = initial,
            OnColor = Color.FromArgb("#7765d7"),
            ThumbColor = Colors.White,
            Scale = 0.93
        };
        return toggle;
    }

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
        CharacterSpacing = 1.4,
        TextColor = Color.FromArgb("#c8b7ff"),
        Margin = new Thickness(3, 0, 0, 0)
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
            HeightRequest = 45,
            Padding = new Thickness(14, 8),
            FontSize = 12,
            FontAttributes = FontAttributes.Bold
        };
        button.Clicked += async (_, _) => await action();
        return button;
    }
}
