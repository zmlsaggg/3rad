using Microsoft.Maui.Controls;
using Microsoft.Maui.Layouts;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobileDownloadsPage : ContentPage
{
    private readonly VerticalStackLayout _items = new() { Spacing = 10, Padding = new Thickness(16, 8, 16, 24) };
#if ANDROID
    private readonly Entry _search = new()
    {
        Placeholder = "Поиск по имени файла или адресу",
        PlaceholderColor = Color.FromArgb("#788293"),
        TextColor = Colors.White,
        BackgroundColor = Color.FromArgb("#20242e"),
        FontSize = 12,
        ClearButtonVisibility = ClearButtonVisibility.WhileEditing,
        Margin = new Thickness(16, 0, 16, 8)
    };
#endif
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
                new Label { Text = $"Файлы из 3rad сохраняются в Downloads/{MobileBrowserSettings.Load().DownloadsSubfolder}. Доступны поиск, отмена, повтор, переименование и удаление.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") },
                new Label { Text = "Пауза/возобновление не поддерживаются системным Android DownloadManager; для этого нужен отдельный движок загрузок.", FontSize = 10.5, TextColor = Color.FromArgb("#929baa") }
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
        _search.TextChanged += (_, _) => RefreshItems();
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 0,
                Children = { heading, _search, actions, _items }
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
        var query = _search.Text?.Trim() ?? string.Empty;
        var downloads = MobileDownloadService.GetDownloads()
            .Where(item => string.IsNullOrEmpty(query) ||
                           item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                           item.Url.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (downloads.Length == 0)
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
                        new Label { Text = string.IsNullOrWhiteSpace(query) ? "Пока нет загрузок" : "Ничего не найдено", FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                        new Label { Text = string.IsNullOrWhiteSpace(query) ? "Когда сайт предложит скачать файл, Android Download Manager начнёт загрузку и покажет уведомление. В этом списке отображаются задания, созданные 3rad." : "Измените поисковый запрос или очистите поле поиска.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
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
            var actions = new FlexLayout
            {
                Direction = FlexDirection.Row,
                Wrap = FlexWrap.Wrap,
                JustifyContent = FlexJustify.Start,
                AlignItems = FlexAlignItems.Center
            };
            if (item.IsComplete)
            {
                var open = ActionButton("Открыть", "#42378a");
                open.Clicked += async (_, _) =>
                {
                    try { MobileDownloadService.Open(item.Id, item.MimeType); }
                    catch (Exception ex) { await DisplayAlertAsync("Не удалось открыть файл", ex.Message, "Понятно"); }
                };
                actions.Children.Add(open);

                var rename = ActionButton("Переименовать", "#303849");
                rename.Clicked += async (_, _) =>
                {
                    var requested = await DisplayPromptAsync(
                        "Переименовать файл",
                        "Новое имя файла (расширение можно сохранить или изменить):",
                        "Сохранить",
                        "Отмена",
                        initialValue: item.Title,
                        maxLength: 180);
                    if (string.IsNullOrWhiteSpace(requested)) return;
                    try { MobileDownloadService.Rename(item.Id, requested); RefreshItems(); }
                    catch (Exception ex) { await DisplayAlertAsync("Не удалось переименовать файл", ex.Message, "Понятно"); }
                };
                actions.Children.Add(rename);

                var delete = ActionButton("Удалить файл", "#493039");
                delete.Clicked += async (_, _) =>
                {
                    var accepted = await DisplayAlertAsync(
                        "Удалить скачанный файл?",
                        $"Файл «{item.Title}» будет удалён из папки загрузок.",
                        "Удалить",
                        "Отмена");
                    if (!accepted) return;
                    try { MobileDownloadService.CancelAndDelete(item.Id); RefreshItems(); }
                    catch (Exception ex) { await DisplayAlertAsync("Не удалось удалить файл", ex.Message, "Понятно"); }
                };
                actions.Children.Add(delete);
            }
            else if (item.Status == 16)
            {
                var retry = ActionButton("Повторить", "#42378a");
                retry.Clicked += async (_, _) =>
                {
                    try { MobileDownloadService.Retry(item.Id); RefreshItems(); }
                    catch (Exception ex) { await DisplayAlertAsync("Не удалось повторить загрузку", ex.Message, "Понятно"); }
                };
                actions.Children.Add(retry);
            }
            else
            {
                var cancel = ActionButton("Отменить", "#493039");
                cancel.Clicked += async (_, _) =>
                {
                    var accepted = await DisplayAlertAsync(
                        "Отменить загрузку?",
                        $"Загрузка «{item.Title}» будет отменена, а временный файл удалён.",
                        "Отменить",
                        "Назад");
                    if (!accepted) return;
                    try { MobileDownloadService.CancelAndDelete(item.Id); RefreshItems(); }
                    catch (Exception ex) { await DisplayAlertAsync("Не удалось отменить загрузку", ex.Message, "Понятно"); }
                };
                actions.Children.Add(cancel);
            }

            if (item.IsComplete || item.Status == 16)
            {
                var forget = ActionButton("Убрать запись", "#303849");
                forget.Clicked += (_, _) =>
                {
                    MobileDownloadService.Forget(item.Id);
                    RefreshItems();
                };
                actions.Children.Add(forget);
            }

            if (item.TotalBytes > 0 && !item.IsComplete)
            {
                var progress = new ProgressBar
                {
                    Progress = Math.Clamp(item.DownloadedBytes / (double)item.TotalBytes, 0, 1),
                    ProgressColor = Color.FromArgb("#8f7cf4"),
                    BackgroundColor = Color.FromArgb("#303746")
                };
                var cardContent = new VerticalStackLayout { Spacing = 7, Children = { title, url, status, progress, actions } };
                var progressCard = new Border
                {
                    Padding = 14,
                    BackgroundColor = Color.FromArgb("#1a1e27"),
                    Stroke = Color.FromArgb("#303746"),
                    StrokeThickness = 1,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
                    Content = cardContent
                };
                _items.Children.Add(progressCard);
                continue;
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
        FontAttributes = FontAttributes.Bold,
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
