using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobilePasswordManagerPage : ContentPage
{
    private readonly MobilePasswordVault _vault;
    private readonly VerticalStackLayout _items = new() { Spacing = 10, Padding = new Thickness(16) };

    public MobilePasswordManagerPage(MobilePasswordVault vault)
    {
        _vault = vault;
        Title = "Менеджер паролей";
        BackgroundColor = Color.FromArgb("#111216");
        Content = new ScrollView { Content = _items };
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _items.Children.Clear();
        var entries = await _vault.GetAllAsync();
        _items.Children.Add(new Label
        {
            Text = $"Сохранено записей: {entries.Count}",
            TextColor = Colors.White,
            FontSize = 17,
            FontAttributes = FontAttributes.Bold
        });

        foreach (var entry in entries)
        {
            var title = new Label
            {
                Text = entry.Host,
                TextColor = Colors.White,
                FontSize = 15,
                FontAttributes = FontAttributes.Bold
            };
            var user = new Label
            {
                Text = string.IsNullOrWhiteSpace(entry.Username) ? "Без имени пользователя" : entry.Username,
                TextColor = Color.FromArgb("#a5a9b5"),
                FontSize = 12
            };
            var remove = new Button
            {
                Text = "Удалить",
                BackgroundColor = Color.FromArgb("#493039"),
                TextColor = Colors.White,
                CornerRadius = 10,
                FontSize = 12
            };
            remove.Clicked += async (_, _) =>
            {
                if (!await DisplayAlertAsync("Удалить пароль?", $"Удалить запись для {entry.Host}?", "Удалить", "Отмена"))
                    return;
                await _vault.DeleteAsync(entry);
                await RefreshAsync();
            };
            _items.Children.Add(new Border
            {
                Padding = 14,
                Stroke = Color.FromArgb("#343a46"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
                BackgroundColor = Color.FromArgb("#1a1d24"),
                Content = new VerticalStackLayout { Spacing = 6, Children = { title, user, remove } }
            });
        }

        if (entries.Count == 0)
            _items.Children.Add(new Label
            {
                Text = "Сохранённых паролей пока нет. При отправке формы входа 3rad предложит сохранить пароль.",
                TextColor = Color.FromArgb("#a5a9b5"),
                FontSize = 13
            });
    }
}
