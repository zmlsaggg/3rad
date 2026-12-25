using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobileDataTransferPage : ContentPage
{
    private readonly Func<Task<int>> _importBookmarks;
    private readonly Func<Task<int>> _importPasswords;
    private readonly Func<Task> _exportBookmarks;
    private readonly Label _status = new()
    {
        Text = "Файлы обрабатываются локально на устройстве.",
        FontSize = 11,
        TextColor = Color.FromArgb("#9ca4b4")
    };

    public MobileDataTransferPage(
        Func<Task<int>> importBookmarks,
        Func<Task<int>> importPasswords,
        Func<Task> exportBookmarks)
    {
        _importBookmarks = importBookmarks;
        _importPasswords = importPasswords;
        _exportBookmarks = exportBookmarks;
        Title = "Перенос данных";
        BackgroundColor = Color.FromArgb("#101116");

        var header = new VerticalStackLayout
        {
            Spacing = 5,
            Margin = new Thickness(18, 18, 18, 12),
            Children =
            {
                new Label { Text = "Перенос данных", FontSize = 25, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = "Заберите закладки и сохранённые логины из другого браузера.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
            }
        };

        var info = new Border
        {
            Padding = 15,
            BackgroundColor = Color.FromArgb("#222238"),
            Stroke = Color.FromArgb("#50468c"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
            Content = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    new Label { Text = "Как это работает на Android", FontSize = 14, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                    new Label
                    {
                        Text = "Android изолирует приватные данные приложений, поэтому 3rad не может прочитать закрытый профиль Chrome, Firefox или Edge. Сначала экспортируйте данные в файл из исходного браузера, затем выберите файл здесь.",
                        FontSize = 12,
                        TextColor = Color.FromArgb("#c6c1d5")
                    }
                }
            }
        };

        var bookmarksCard = Card(
            "Закладки",
            "Импортируйте HTML-файл закладок, экспортированный из Chrome, Edge или Firefox. Существующие записи объединяются, дубликаты по URL не создаются.",
            ActionButton("Выбрать HTML-файл", "#493f91", async () =>
            {
                try
                {
                    var count = await _importBookmarks();
                    _status.Text = count > 0 ? $"Обработано закладок: {count:N0}." : "Импорт закладок отменён или новых записей не найдено.";
                }
                catch (Exception ex) { await ShowErrorAsync(ex); }
            }));

        var passwordsCard = Card(
            "Пароли",
            "Импорт CSV из менеджера паролей Chrome/Edge/Firefox. Пароли записываются в локальное зашифрованное хранилище 3rad.",
            ActionButton("Выбрать CSV-файл", "#493f91", async () =>
            {
                try
                {
                    var count = await _importPasswords();
                    _status.Text = count > 0 ? $"Импортировано записей паролей: {count:N0}." : "Импорт паролей отменён или подходящих записей не найдено.";
                }
                catch (Exception ex) { await ShowErrorAsync(ex); }
            }),
            new Label
            {
                Text = "Важно: экспортированный CSV содержит пароли в открытом виде. Не отправляйте его другим людям и удалите после импорта.",
                FontSize = 11,
                TextColor = Color.FromArgb("#e4bd8e")
            });

        var exportCard = Card(
            "Экспорт закладок",
            "Создайте переносимый HTML-файл и отправьте его через системное меню Android.",
            ActionButton("Экспортировать HTML", "#293548", async () =>
            {
                try
                {
                    await _exportBookmarks();
                    _status.Text = "Открыто системное меню отправки файла.";
                }
                catch (Exception ex) { await ShowErrorAsync(ex); }
            }));

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 12,
                Padding = new Thickness(16, 0, 16, 26),
                Children = { header, info, bookmarksCard, passwordsCard, exportCard, _status }
            }
        };
    }

    private static Border Card(string title, string description, params View[] actions)
    {
        var stack = new VerticalStackLayout { Spacing = 9 };
        stack.Children.Add(new Label { Text = title, FontSize = 15, FontAttributes = FontAttributes.Bold, TextColor = Colors.White });
        stack.Children.Add(new Label { Text = description, FontSize = 12, TextColor = Color.FromArgb("#aab2c0") });
        foreach (var action in actions)
            stack.Children.Add(action);

        return new Border
        {
            Padding = 15,
            BackgroundColor = Color.FromArgb("#1a1e27"),
            Stroke = Color.FromArgb("#303746"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
            Content = stack
        };
    }

    private static Button ActionButton(string text, string background, Func<Task> action)
    {
        var button = new Button
        {
            Text = text,
            FontSize = 12,
            FontAttributes = FontAttributes.SemiBold,
            HeightRequest = 43,
            CornerRadius = 12,
            BackgroundColor = Color.FromArgb(background),
            TextColor = Colors.White
        };
        button.Clicked += async (_, _) => await action();
        return button;
    }

    private async Task ShowErrorAsync(Exception exception)
    {
        _status.Text = "Не удалось выполнить перенос данных.";
        await DisplayAlertAsync("Перенос данных", exception.Message, "Понятно");
    }
}
