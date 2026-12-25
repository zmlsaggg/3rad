using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobilePasswordManagerPage : ContentPage
{
    private readonly MobilePasswordVault _vault;
    private readonly VerticalStackLayout _items = new() { Spacing = 10, Padding = new Thickness(16, 8, 16, 24) };
    private readonly SearchBar _search = new()
    {
        Placeholder = "Поиск по сайту или логину",
        TextColor = Colors.White,
        PlaceholderColor = Color.FromArgb("#8f98a8"),
        BackgroundColor = Color.FromArgb("#20242e"),
        CancelButtonColor = Colors.White
    };
    private IReadOnlyList<MobilePasswordEntry> _entries = [];

    public MobilePasswordManagerPage(MobilePasswordVault vault)
    {
        _vault = vault;
        Title = "Пароли";
        BackgroundColor = Color.FromArgb("#101116");

        var header = new VerticalStackLayout
        {
            Spacing = 5,
            Margin = new Thickness(16, 15, 16, 7),
            Children =
            {
                new Label { Text = "Менеджер паролей", FontSize = 25, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = "Сохранённые учётные записи · локальное шифрование", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
            }
        };
        _search.Margin = new Thickness(16, 0, 16, 8);
        _search.TextChanged += (_, _) => RenderItems();

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 0,
                Children = { header, _search, _items }
            }
        };
        Loaded += async (_, _) => await RefreshAsync();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            _entries = await _vault.GetAllAsync();
            RenderItems();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Менеджер паролей", ex.Message, "Понятно");
        }
    }

    private void RenderItems()
    {
        _items.Children.Clear();
        var query = _search.Text?.Trim() ?? string.Empty;
        var entries = _entries.Where(item =>
            query.Length == 0 ||
            item.Host.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Username.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();

        _items.Children.Add(new Label
        {
            Text = $"СОХРАНЕНО ЗАПИСЕЙ  ·  {entries.Length:N0}",
            FontSize = 10,
            FontAttributes = FontAttributes.Bold,
            CharacterSpacing = 1.2,
            TextColor = Color.FromArgb("#c8b7ff"),
            Margin = new Thickness(3, 5, 0, 4)
        });

        if (entries.Length == 0)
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
                        new Label { Text = "◈", FontSize = 28, TextColor = Color.FromArgb("#b9a7ff") },
                        new Label { Text = query.Length == 0 ? "Паролей пока нет" : "Совпадений не найдено", FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                        new Label { Text = "При отправке формы входа 3rad предложит сохранить данные после подтверждения.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
                    }
                }
            });
            return;
        }

        foreach (var entry in entries)
        {
            var password = new Label
            {
                Text = "••••••••••••",
                FontSize = 12,
                TextColor = Color.FromArgb("#d0c8e8"),
                VerticalTextAlignment = TextAlignment.Center
            };
            var title = new Label
            {
                Text = string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.Host : entry.DisplayName,
                FontSize = 14,
                FontAttributes = FontAttributes.Bold,
                TextColor = Colors.White,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var site = new Label
            {
                Text = entry.Host,
                FontSize = 11,
                TextColor = Color.FromArgb("#aab2c0"),
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var user = new Label
            {
                Text = string.IsNullOrWhiteSpace(entry.Username) ? "Без имени пользователя" : entry.Username,
                FontSize = 12,
                TextColor = Color.FromArgb("#d5d9e0"),
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var toggle = ActionButton("Показать", "#2c3442");
            toggle.Clicked += (_, _) =>
            {
                var visible = password.Text != "••••••••••••";
                password.Text = visible ? "••••••••••••" : entry.Password;
                toggle.Text = visible ? "Показать" : "Скрыть";
            };
            var copy = ActionButton("Копировать", "#40377d");
            copy.Clicked += async (_, _) =>
            {
                try
                {
                    await Clipboard.Default.SetTextAsync(entry.Password);
                    await DisplayAlertAsync("Пароли", "Пароль скопирован в буфер обмена.", "Понятно");
                }
                catch (Exception ex)
                {
                    await DisplayAlertAsync("Не удалось скопировать пароль", ex.Message, "Понятно");
                }
            };
            var remove = ActionButton("Удалить", "#493039");
            remove.Clicked += async (_, _) =>
            {
                if (!await DisplayAlertAsync("Удалить пароль?", $"Удалить запись для {entry.Host}?", "Удалить", "Отмена"))
                    return;
                await _vault.DeleteAsync(entry);
                await RefreshAsync();
            };

            var actions = new FlexLayout
            {
                Direction = FlexDirection.Row,
                Wrap = FlexWrap.Wrap,
                AlignItems = FlexAlignItems.Center,
                Children = { toggle, copy, remove }
            };
            var card = new Border
            {
                Padding = 14,
                BackgroundColor = Color.FromArgb("#1a1e27"),
                Stroke = Color.FromArgb("#303746"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
                Content = new VerticalStackLayout
                {
                    Spacing = 7,
                    Children = { title, site, user, password, actions }
                }
            };
            _items.Children.Add(card);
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
