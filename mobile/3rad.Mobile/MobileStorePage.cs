using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobileStorePage : ContentPage
{
    private sealed record Provider(string Category, string Name, string Description, string TrustNote, string Url);
    private readonly Action<string> _openUrl;
    private readonly SearchBar _search;
    private readonly VerticalStackLayout _items;
    private readonly List<Provider> _providers =
    [
        new("official", "Google Play", "Официальный магазин Android-приложений.", "Официальный каталог Google.", "https://play.google.com/store/apps"),
        new("open", "Uptodown", "Бесплатная самостоятельная публикация Android-приложений.", "Developer Console принимает APK от независимых авторов; публикация бесплатная.", "https://www.uptodown.dev/"),
        new("official", "Samsung Galaxy Store", "Официальный магазин приложений Samsung Galaxy.", "Подача бесплатна, нужна регистрация в Seller Portal и коммерческий статус продавца.", "https://seller.samsungapps.com/"),
        new("official", "Huawei AppGallery", "Официальный магазин приложений Huawei.", "Учётная запись разработчика бесплатна; требуется проверка личности и ревью приложения.", "https://developer.huawei.com/consumer/en/appgallery/"),
        new("alternative", "APKPure", "Сторонний каталог Android APK и обновлений приложений.", "Условия загрузки зависят от аккаунта и проверки каталога; сверяйте подпись и SHA-256.", "https://apkpure.com/"),
        new("alternative", "itch.io", "Бесплатная страница проекта с APK-файлом для Android.", "Самостоятельно загружаете файл и оформляете страницу; это не автоматический Android-магазин.", "https://itch.io/"),
        new("publisher", "GitHub Releases", "Оригинальные APK и контрольные суммы от автора проекта.", "Для 3rad используйте официальный репозиторий и SHA-256 релиза.", "https://github.com/zmlsaggg/3rad/releases")
    ];
    private string _category = "all";

    public MobileStorePage(Action<string> openUrl)
    {
        _openUrl = openUrl;
        Title = "Магазин";
        BackgroundColor = Color.FromArgb("#101116");

        var header = new VerticalStackLayout
        {
            Spacing = 5,
            Margin = new Thickness(16, 16, 16, 8),
            Children =
            {
                new Label { Text = "Каталоги Android", FontSize = 25, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = "Открывайте магазины и источники APK внутри 3rad.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
            }
        };
        _search = new SearchBar
        {
            Placeholder = "Найти площадку…",
            TextColor = Colors.White,
            PlaceholderColor = Color.FromArgb("#929baa"),
            BackgroundColor = Color.FromArgb("#20242e"),
            Margin = new Thickness(16, 0)
        };
        _search.TextChanged += (_, _) => RenderItems();

        var categories = new HorizontalStackLayout { Spacing = 7, Padding = new Thickness(16, 7) };
        foreach (var item in new[] { ("all", "Все"), ("official", "Официальные"), ("open", "Open Source"), ("alternative", "Альтернативные"), ("publisher", "Разработчики") })
        {
            var button = new Button
            {
                Text = item.Item2,
                FontSize = 11,
                Padding = new Thickness(12, 8),
                CornerRadius = 15,
                BackgroundColor = Color.FromArgb("#252b37"),
                TextColor = Colors.White
            };
            button.Clicked += (_, _) =>
            {
                _category = item.Item1;
                RenderItems();
            };
            categories.Children.Add(button);
        }

        _items = new VerticalStackLayout { Spacing = 10, Padding = new Thickness(16, 8, 16, 22) };
        var note = new Border
        {
            Padding = 13,
            Margin = new Thickness(16, 0, 16, 20),
            BackgroundColor = Color.FromArgb("#2b2630"),
            Stroke = Color.FromArgb("#59455f"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Content = new Label
            {
                Text = "Сторонние каталоги не являются частью 3rad. Перед установкой APK проверяйте подпись разработчика, SHA-256 и запрашиваемые разрешения. Самый надёжный источник — страница релизов автора.",
                FontSize = 11,
                TextColor = Color.FromArgb("#d0c4d6")
            }
        };

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 7,
                Children = { header, _search, new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = categories, HorizontalScrollBarVisibility = ScrollBarVisibility.Never }, _items, note }
            }
        };
        RenderItems();
    }

    private void RenderItems()
    {
        _items.Children.Clear();
        var query = _search.Text?.Trim() ?? string.Empty;
        var found = _providers.Where(item =>
            (_category == "all" || item.Category == _category) &&
            (query.Length == 0 || (item.Name + " " + item.Description).Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        foreach (var provider in found)
        {
            var name = new Label { Text = provider.Name, FontSize = 15, FontAttributes = FontAttributes.Bold, TextColor = Colors.White };
            var description = new Label { Text = provider.Description, FontSize = 12, TextColor = Color.FromArgb("#aab2c0") };
            var trust = new Label { Text = provider.TrustNote, FontSize = 10, TextColor = Color.FromArgb("#8f98a8") };
            var open = new Button
            {
                Text = "Открыть каталог",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                Padding = new Thickness(13, 8),
                CornerRadius = 12,
                BackgroundColor = Color.FromArgb("#40377d"),
                TextColor = Colors.White,
                HorizontalOptions = LayoutOptions.End
            };
            open.Clicked += (_, _) => _openUrl(provider.Url);
            var card = new Border
            {
                Padding = 14,
                BackgroundColor = Color.FromArgb("#1a1e27"),
                Stroke = Color.FromArgb("#303746"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
                Content = new VerticalStackLayout { Spacing = 7, Children = { name, description, trust, open } }
            };
            _items.Children.Add(card);
        }

        if (found.Length == 0)
            _items.Children.Add(new Label { Text = "Площадки не найдены.", TextColor = Color.FromArgb("#a5a9b5") });
    }
}
