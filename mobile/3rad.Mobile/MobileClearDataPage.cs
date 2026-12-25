using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

/// <summary>
/// "Очистка данных" page. Each category is an independent switch. Time range (hour/day/week/all)
/// applies to history; passwords and download records are only cleared for "all time".
/// </summary>
internal sealed class MobileClearDataPage : ContentPage
{
    private readonly MobileHistoryStore _history;
    private readonly MobilePasswordVault _passwords;
    private readonly Picker _range = new();
    private readonly Switch _historySwitch = new() { IsToggled = true };
    private readonly Switch _cookiesSwitch = new() { IsToggled = true };
    private readonly Switch _cacheSwitch = new() { IsToggled = true };
    private readonly Switch _siteDataSwitch = new() { IsToggled = true };
    private readonly Switch _permissionsSwitch = new();
    private readonly Switch _passwordsSwitch = new();
    private readonly Switch _downloadsSwitch = new();
    private readonly Label _rangeNote = new();

    public event Action? Cleared;

    public MobileClearDataPage(MobileHistoryStore history, MobilePasswordVault passwords)
    {
        _history = history;
        _passwords = passwords;
        Title = "Очистка данных";
        BackgroundColor = Color.FromArgb("#101116");

        _range.Items.Add("За последний час");
        _range.Items.Add("За последний день");
        _range.Items.Add("За последнюю неделю");
        _range.Items.Add("За всё время");
        _range.SelectedIndex = 3;
        _range.TextColor = Colors.White;
        _range.BackgroundColor = Color.FromArgb("#1a1e27");
        _range.SelectedIndexChanged += (_, _) => UpdateRangeDependentControls();

        _rangeNote.FontSize = 11;
        _rangeNote.TextColor = Color.FromArgb("#aab2c0");

        var clearButton = new Button
        {
            Text = "Очистить выбранное",
            BackgroundColor = Color.FromArgb("#493039"),
            TextColor = Colors.White,
            CornerRadius = 12,
            HeightRequest = 46,
            FontAttributes = FontAttributes.Bold
        };
        clearButton.Clicked += async (_, _) => await ClearAsync();

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(16, 18),
                Spacing = 14,
                Children =
                {
                    Section("Период"),
                    Card(
                        Field("Удалить данные", _range),
                        _rangeNote),
                    Section("Данные браузера"),
                    Card(
                        Row("История посещений", "Список сайтов на этом устройстве.", _historySwitch),
                        Row("Cookies и вход в аккаунты", "Сессии сайтов. Очищается полностью, без выбора периода.", _cookiesSwitch),
                        Row("Кэш", "Кэш изображений, скриптов и страниц. Очищается полностью.", _cacheSwitch),
                        Row("Данные сайтов", "LocalStorage, WebSQL и кэш приложений сайтов. Очищается полностью.", _siteDataSwitch),
                        Row("Разрешения сайтов", "Камера, микрофон, геолокация, всплывающие окна.", _permissionsSwitch)),
                    Section("Сохранённые данные"),
                    Card(
                        Row("Сохранённые пароли", "Доступно только при периоде «За всё время».", _passwordsSwitch),
                        Row("Список загрузок", "Удаляет записи из 3rad. Сами файлы на устройстве остаются.", _downloadsSwitch)),
                    clearButton
                }
            }
        };

        UpdateRangeDependentControls();
    }

    private MobileClearRange SelectedRange => _range.SelectedIndex switch
    {
        0 => MobileClearRange.Hour,
        1 => MobileClearRange.Day,
        2 => MobileClearRange.Week,
        _ => MobileClearRange.All
    };

    private void UpdateRangeDependentControls()
    {
        var allTime = SelectedRange == MobileClearRange.All;
        _passwordsSwitch.IsEnabled = allTime;
        _downloadsSwitch.IsEnabled = allTime;
        if (!allTime)
        {
            _passwordsSwitch.IsToggled = false;
            _downloadsSwitch.IsToggled = false;
        }
        _rangeNote.Text = allTime
            ? "Период «За всё время» удаляет все выбранные категории."
            : "Период применяется к истории. Cookies, кэш и данные сайтов очищаются полностью.";
    }

    private async Task ClearAsync()
    {
        var options = new MobileClearOptions(
            History: _historySwitch.IsToggled,
            Cookies: _cookiesSwitch.IsToggled,
            Cache: _cacheSwitch.IsToggled,
            SiteData: _siteDataSwitch.IsToggled,
            Permissions: _permissionsSwitch.IsToggled,
            Passwords: _passwordsSwitch.IsToggled,
            Downloads: _downloadsSwitch.IsToggled,
            Range: SelectedRange);

        if (!(options.History || options.Cookies || options.Cache || options.SiteData ||
              options.Permissions || options.Passwords || options.Downloads))
        {
            await DisplayAlertAsync("Очистка данных", "Выберите хотя бы одну категорию.", "Понятно");
            return;
        }

        var confirmed = await DisplayAlertAsync(
            "Очистить данные?", "Выбранные данные будут удалены с устройства. Действие нельзя отменить.",
            "Очистить", "Отмена");
        if (!confirmed)
            return;

        try
        {
            var done = await MobileBrowserDataCleaner.ClearAsync(options, _history, _passwords);
            Cleared?.Invoke();
            var summary = done.Count == 0 ? "Ничего не выбрано." : "Очищено: " + string.Join(", ", done) + ".";
            await DisplayAlertAsync("Готово", summary, "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Ошибка", "Не удалось очистить данные: " + ex.Message, "Понятно");
        }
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

    private static View Field(string label, View input) => new VerticalStackLayout
    {
        Spacing = 6,
        Children =
        {
            new Label { Text = label, FontSize = 11, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#aab2c0") },
            input
        }
    };

    private static View Row(string title, string description, Switch control)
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
}
