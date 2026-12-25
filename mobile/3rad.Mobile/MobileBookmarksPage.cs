using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobileBookmarksPage : ContentPage
{
    private readonly Func<IReadOnlyList<MobileBookmarkEntry>> _getItems;
    private readonly Func<Task> _addCurrent;
    private readonly Func<MobileBookmarkEntry, Task> _open;
    private readonly Func<MobileBookmarkEntry, string, Task> _rename;
    private readonly Func<MobileBookmarkEntry, Task> _remove;
    private readonly VerticalStackLayout _list = new() { Spacing = 10, Padding = new Thickness(16, 8, 16, 24) };

    public MobileBookmarksPage(
        Func<IReadOnlyList<MobileBookmarkEntry>> getItems,
        Func<Task> addCurrent,
        Func<MobileBookmarkEntry, Task> open,
        Func<MobileBookmarkEntry, string, Task> rename,
        Func<MobileBookmarkEntry, Task> remove)
    {
        _getItems = getItems;
        _addCurrent = addCurrent;
        _open = open;
        _rename = rename;
        _remove = remove;
        Title = "Закладки";
        BackgroundColor = Color.FromArgb("#101116");

        var header = new VerticalStackLayout
        {
            Spacing = 5,
            Margin = new Thickness(16, 15, 16, 10),
            Children =
            {
                new Label { Text = "Ваши закладки", FontSize = 25, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = "Быстрый доступ к сохранённым страницам.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
            }
        };
        var add = new Button
        {
            Text = "＋  Добавить текущую страницу",
            BackgroundColor = Color.FromArgb("#5148ad"),
            TextColor = Colors.White,
            CornerRadius = 14,
            FontAttributes = FontAttributes.Bold,
            FontSize = 13,
            HeightRequest = 46,
            Margin = new Thickness(16, 0, 16, 7)
        };
        add.Clicked += async (_, _) =>
        {
            await _addCurrent();
            RefreshItems();
        };

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 0,
                Children = { header, add, _list }
            }
        };
        RefreshItems();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RefreshItems();
    }

    private void RefreshItems()
    {
        _list.Children.Clear();
        var items = _getItems();
        if (items.Count == 0)
        {
            _list.Children.Add(new Border
            {
                Padding = 22,
                BackgroundColor = Color.FromArgb("#1a1e27"),
                Stroke = Color.FromArgb("#303746"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
                Content = new VerticalStackLayout
                {
                    Spacing = 7,
                    Children =
                    {
                        new Label { Text = "☆", FontSize = 29, TextColor = Color.FromArgb("#b9a7ff") },
                        new Label { Text = "Пока нет закладок", FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                        new Label { Text = "Сохраните открытую страницу кнопкой со звездой возле адреса.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
                    }
                }
            });
            return;
        }

        foreach (var item in items)
        {
            var title = new Label
            {
                Text = item.Title,
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                TextColor = Colors.White,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var url = new Label
            {
                Text = item.Url,
                FontSize = 11,
                TextColor = Color.FromArgb("#929baa"),
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var details = new VerticalStackLayout { Spacing = 4, Children = { title, url } };
            var open = ActionButton("Открыть", "#453a8d");
            open.Clicked += async (_, _) => await _open(item);
            var rename = ActionButton("Переименовать", "#293140");
            rename.Clicked += async (_, _) =>
            {
                var value = await DisplayPromptAsync(
                    "Название закладки", "Введите новое название.",
                    accept: "Сохранить", cancel: "Отмена",
                    initialValue: item.Title, maxLength: 512);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    await _rename(item, value.Trim());
                    RefreshItems();
                }
            };
            var remove = ActionButton("Удалить", "#493039");
            remove.Clicked += async (_, _) =>
            {
                if (!await DisplayAlertAsync("Удалить закладку?", item.Title, "Удалить", "Отмена"))
                    return;
                await _remove(item);
                RefreshItems();
            };
            var actions = new FlexLayout
            {
                Direction = FlexDirection.Row,
                Wrap = FlexWrap.Wrap,
                JustifyContent = FlexJustify.Start,
                AlignItems = FlexAlignItems.Center,
                Children = { open, rename, remove }
            };
            var card = new Border
            {
                Padding = 14,
                BackgroundColor = Color.FromArgb("#1a1e27"),
                Stroke = Color.FromArgb("#303746"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
                Content = new VerticalStackLayout { Spacing = 10, Children = { details, actions } }
            };
            _list.Children.Add(card);
        }
    }

    private static Button ActionButton(string text, string background) => new()
    {
        Text = text,
        FontSize = 11,
        FontAttributes = FontAttributes.SemiBold,
        Padding = new Thickness(12, 7),
        Margin = new Thickness(0, 0, 6, 0),
        CornerRadius = 11,
        BackgroundColor = Color.FromArgb(background),
        TextColor = Colors.White
    };
}
