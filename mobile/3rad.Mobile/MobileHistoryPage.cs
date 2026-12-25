using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobileHistoryPage : ContentPage
{
    private readonly IReadOnlyList<MobileHistoryEntry> _entries;
    private readonly Func<MobileHistoryEntry, Task> _open;
    private readonly Func<Task> _clear;
    private readonly SearchBar _search = new()
    {
        Placeholder = "Поиск по истории",
        TextColor = Colors.White,
        PlaceholderColor = Color.FromArgb("#929baa"),
        BackgroundColor = Color.FromArgb("#20242e"),
        CancelButtonColor = Colors.White
    };
    private readonly VerticalStackLayout _items = new() { Spacing = 9, Padding = new Thickness(16, 8, 16, 24) };

    public MobileHistoryPage(
        IReadOnlyList<MobileHistoryEntry> entries,
        Func<MobileHistoryEntry, Task> open,
        Func<Task> clear)
    {
        _entries = entries;
        _open = open;
        _clear = clear;
        Title = "История";
        BackgroundColor = Color.FromArgb("#101116");

        var header = new VerticalStackLayout
        {
            Spacing = 4,
            Margin = new Thickness(16, 16, 16, 8),
            Children =
            {
                new Label { Text = "История", FontSize = 25, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = "Недавние страницы, открытые в 3rad.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
            }
        };
        _search.Margin = new Thickness(16, 0, 16, 8);
        _search.TextChanged += (_, _) => RenderItems();

        var clearHistoryButton = new Button
        {
            Text = "Очистить историю",
            BackgroundColor = Color.FromArgb("#493039"),
            TextColor = Colors.White,
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            CornerRadius = 12,
            HeightRequest = 42,
            Margin = new Thickness(16, 0, 16, 7)
        };
        clearHistoryButton.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Очистить историю?", "Удалить историю посещений на этом устройстве?", "Очистить", "Отмена"))
                return;
            await _clear();
        };

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 0,
                Children = { header, _search, clearHistoryButton, _items }
            }
        };
        RenderItems();
    }

    private void RenderItems()
    {
        _items.Children.Clear();
        var query = _search.Text?.Trim() ?? string.Empty;
        var found = _entries.Where(item =>
            query.Length == 0 ||
            item.Url.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();

        _items.Children.Add(new Label
        {
            Text = $"ПОСЕЩЕНИЯ  ·  {found.Length:N0}",
            FontSize = 10,
            FontAttributes = FontAttributes.Bold,
            CharacterSpacing = 1.2,
            TextColor = Color.FromArgb("#c8b7ff"),
            Margin = new Thickness(3, 5, 0, 4)
        });

        if (found.Length == 0)
        {
            _items.Children.Add(new Border
            {
                Padding = 21,
                BackgroundColor = Color.FromArgb("#1a1e27"),
                Stroke = Color.FromArgb("#303746"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 17 },
                Content = new VerticalStackLayout
                {
                    Spacing = 7,
                    Children =
                    {
                        new Label { Text = "◷", FontSize = 28, TextColor = Color.FromArgb("#b9a7ff") },
                        new Label { Text = query.Length == 0 ? "История пока пуста" : "Совпадений не найдено", FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                        new Label { Text = "Посещённые сайты появятся здесь.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
                    }
                }
            });
            return;
        }

        foreach (var entry in found)
        {
            var title = new Label
            {
                Text = string.IsNullOrWhiteSpace(entry.Title) ? entry.Url : entry.Title,
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                TextColor = Colors.White,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var url = new Label
            {
                Text = entry.Url,
                FontSize = 11,
                TextColor = Color.FromArgb("#9ca4b4"),
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var time = new Label
            {
                Text = entry.VisitedAt.ToLocalTime().ToString("g"),
                FontSize = 10,
                TextColor = Color.FromArgb("#7f8999")
            };
            var open = new Button
            {
                Text = "Открыть",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                Padding = new Thickness(12, 7),
                CornerRadius = 11,
                BackgroundColor = Color.FromArgb("#40377d"),
                TextColor = Colors.White,
                HorizontalOptions = LayoutOptions.End
            };
            open.Clicked += async (_, _) => await _open(entry);
            var card = new Border
            {
                Padding = 14,
                BackgroundColor = Color.FromArgb("#1a1e27"),
                Stroke = Color.FromArgb("#303746"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
                Content = new VerticalStackLayout { Spacing = 6, Children = { title, url, time, open } }
            };
            _items.Children.Add(card);
        }
    }
}
