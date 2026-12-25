using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobileDownloadsPage : ContentPage
{
    private readonly VerticalStackLayout _items = new() { Spacing = 10, Padding = new Thickness(16, 8, 16, 24) };
#if ANDROID
    public MobileDownloadsPage()
    {
        Title = "Загрузки";
        BackgroundColor = Color.FromArgb("#101116");
        var heading = new VerticalStackLayout
        {
            Spacing = 4,
            Margin = new Thickness(16, 15, 16, 5),
            Children =
            {
                new Label { Text = "Загрузки", FontSize = 25, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = "Файлы из 3rad сохраняются в системную папку Downloads.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
            }
        };
        var actions = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            Margin = new Thickness(16, 0, 16, 7)
        };
        var refresh = ActionButton("Обновить", "#2a3241");
        refresh.Clicked += (_, _) => RefreshItems();
        var clear = ActionButton("Очистить список", "#3b2932");
        clear.Clicked += async (_, _) =>
        {
            var accepted = await DisplayAlertAsync(
                "Очистить список?",
                "Из списка 3rad будут убраны только записи. Скачанные файлы останутся в папке Downloads.",
                "Очистить", "Отмена");
            if (!accepted) return;
            MobileDownloadService.ClearList();
            RefreshItems();
        };
        actions.Add(refresh, 0, 0);
        actions.Add(clear, 1, 0);
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 0,
                Children = { heading, actions, _items }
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
        _items.Children.Clear();
        var downloads = MobileDownloadService.GetDownloads();
        if (downloads.Count == 0)
        {
            _items.Children.Add(new Border
            {
                Padding = 20,
                BackgroundColor = Color.FromArgb("#1a1e27"),
                Stroke = Color.FromArgb("#303746"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
                Content = new VerticalStackLayout
                {
                    Spacing = 6,
                    Children =
                    {
                        new Label { Text = "↓", FontSize = 28, TextColor = Color.FromArgb("#b9a7ff") },
                        new Label { Text = "Пока нет загрузок", FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                        new Label { Text = "Когда сайт предложит скачать файл, Android Download Manager начнёт загрузку и покажет уведомление.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
                    }
                }
            });
            return;
        }

        foreach (var item in downloads)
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
                FontSize = 10,
                TextColor = Color.FromArgb("#929baa"),
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var progressText = item.TotalBytes > 0
                ? $"{item.StatusLabel} · {FormatBytes(item.DownloadedBytes)} / {FormatBytes(item.TotalBytes)}"
                : item.StatusLabel;
            var status = new Label { Text = progressText, FontSize = 11, TextColor = item.IsComplete ? Color.FromArgb("#9ee5c1") : Color.FromArgb("#b9a7ff") };
            var actions = new HorizontalStackLayout { Spacing = 7 };
            if (item.IsComplete)
            {
                var open = ActionButton("Открыть файл", "#42378a");
                open.Clicked += async (_, _) =>
                {
                    try { MobileDownloadService.Open(item.Id, item.MimeType); }
                    catch (Exception ex) { await DisplayAlertAsync("Не удалось открыть файл", ex.Message, "Понятно"); }
                };
                actions.Children.Add(open);
            }
            var card = new Border
            {
                Padding = 14,
                BackgroundColor = Color.FromArgb("#1a1e27"),
                Stroke = Color.FromArgb("#303746"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
                Content = new VerticalStackLayout { Spacing = 7, Children = { title, url, status, actions } }
            };
            _items.Children.Add(card);
        }
    }

    private static Button ActionButton(string text, string background) => new()
    {
        Text = text,
        FontSize = 11,
        FontAttributes = FontAttributes.SemiBold,
        Padding = new Thickness(13, 8),
        CornerRadius = 12,
        BackgroundColor = Color.FromArgb(background),
        TextColor = Colors.White
    };

    private static string FormatBytes(long bytes) =>
        bytes < 0 ? "—" : bytes < 1024 ? $"{bytes} B" :
        bytes < 1024 * 1024 ? $"{bytes / 1024d:0.#} KB" :
        $"{bytes / (1024d * 1024d):0.##} MB";
#else
    public MobileDownloadsPage()
    {
        Title = "Загрузки";
        BackgroundColor = Color.FromArgb("#101116");
        Content = new Label
        {
            Text = "Менеджер загрузок доступен в Android-сборке.",
            TextColor = Colors.White,
            Margin = 24
        };
    }
#endif
}
