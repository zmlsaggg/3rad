using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobileBookmarksPage : ContentPage
{
    private readonly Func<IReadOnlyList<MobileBookmarkEntry>> _getItems;
    private readonly Func<Task> _addCurrent;
    private readonly Func<MobileBookmarkEntry, Task> _open;
    private readonly Func<MobileBookmarkEntry, Task> _remove;
    private readonly VerticalStackLayout _list = new() { Spacing = 9, Padding = new Thickness(16, 10) };

    public MobileBookmarksPage(
        Func<IReadOnlyList<MobileBookmarkEntry>> getItems,
        Func<Task> addCurrent,
        Func<MobileBookmarkEntry, Task> open,
        Func<MobileBookmarkEntry, Task> remove)
    {
        _getItems = getItems;
        _addCurrent = addCurrent;
        _open = open;
        _remove = remove;
        Title = "Закладки";
        BackgroundColor = Color.FromArgb("#111216");

        var add = new Button
        {
            Text = "＋ Добавить текущую страницу",
            BackgroundColor = Color.FromArgb("#4943ad"),
            TextColor = Colors.White,
            CornerRadius = 13,
            Margin = new Thickness(16, 12, 16, 4)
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
                Children = { add, _list }
            }
        };
        RefreshItems();
    }

    private void RefreshItems()
    {
        _list.Children.Clear();
        var items = _getItems();
        if (items.Count == 0)
        {
            _list.Children.Add(new Label
            {
                Text = "Закладок пока нет. Сохраните текущую страницу кнопкой выше.",
                TextColor = Color.FromArgb("#9ca0ad"),
                FontSize = 13,
                Margin = new Thickness(2, 20)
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
                TextColor = Color.FromArgb("#9ca0ad"),
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var details = new VerticalStackLayout { Spacing = 3, Children = { title, url } };
            var open = new Button
            {
                Text = "Открыть",
                BackgroundColor = Color.FromArgb("#343b4b"),
                TextColor = Colors.White,
                CornerRadius = 10,
                FontSize = 12,
                Padding = new Thickness(12, 6)
            };
            open.Clicked += async (_, _) => await _open(item);
            var remove = new Button
            {
                Text = "Удалить",
                BackgroundColor = Color.FromArgb("#493039"),
                TextColor = Colors.White,
                CornerRadius = 10,
                FontSize = 12,
                Padding = new Thickness(12, 6)
            };
            remove.Clicked += async (_, _) =>
            {
                await _remove(item);
                RefreshItems();
            };
            var actions = new HorizontalStackLayout { Spacing = 7, Children = { open, remove } };
            var card = new Border
            {
                Padding = 13,
                BackgroundColor = Color.FromArgb("#20242e"),
                Stroke = Color.FromArgb("#343b49"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 15 },
                Content = new VerticalStackLayout
                {
                    Spacing = 10,
                    Children = { details, actions }
                }
            };
            _list.Children.Add(card);
        }
    }
}
