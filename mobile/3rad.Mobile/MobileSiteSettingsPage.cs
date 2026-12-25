using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobileSiteSettingsPage : ContentPage
{
    private static readonly string[] DecisionLabels = ["Спрашивать", "Разрешить", "Блокировать"];
    private readonly MobileBrowserSettings _settings;
    private readonly MobileSitePermissionStore _store;
    private readonly VerticalStackLayout _sites = new() { Spacing = 10 };
    private readonly Picker _cameraDefault = CreatePicker();
    private readonly Picker _microphoneDefault = CreatePicker();
    private readonly Picker _locationDefault = CreatePicker();

    public event EventHandler? SettingsChanged;
    public event Func<string, Task>? SitePermissionChanged;

    public MobileSiteSettingsPage(MobileBrowserSettings settings, MobileSitePermissionStore store)
    {
        _settings = settings;
        _store = store;
        Title = "Разрешения сайтов";
        BackgroundColor = Color.FromArgb("#101116");

        ConfigureDefaultPicker(_cameraDefault, settings.DefaultCameraPermission);
        ConfigureDefaultPicker(_microphoneDefault, settings.DefaultMicrophonePermission);
        ConfigureDefaultPicker(_locationDefault, settings.DefaultLocationPermission);

        var header = new VerticalStackLayout
        {
            Spacing = 5,
            Margin = new Thickness(18, 18, 18, 8),
            Children =
            {
                new Label { Text = "Разрешения сайтов", FontSize = 25, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = "Камера, микрофон и местоположение. Новые сайты по умолчанию спрашивают разрешение.", FontSize = 12, TextColor = Color.FromArgb("#9ca4b4") }
            }
        };

        var defaults = Card(
            new Label { Text = "ПО УМОЛЧАНИЮ ДЛЯ НОВЫХ САЙТОВ", FontSize = 10, FontAttributes = FontAttributes.Bold, CharacterSpacing = 1.2, TextColor = Color.FromArgb("#c8b7ff") },
            Field("Камера", _cameraDefault),
            Field("Микрофон", _microphoneDefault),
            Field("Местоположение", _locationDefault),
            new Label
            {
                Text = "Даже при разрешении сайта Android отдельно запросит системный доступ. Оба уровня должны быть разрешены.",
                FontSize = 11,
                TextColor = Color.FromArgb("#9ca4b4")
            },
            new Label
            {
                Text = "Ограничения Android WebView: web-push уведомления сайтам не предоставляются; ссылки target=_blank открываются в новой вкладке после действия пользователя, автоматические popup блокируются; автозапуск медиа требует действия пользователя. Загрузки обрабатываются отдельным менеджером.",
                FontSize = 11,
                TextColor = Color.FromArgb("#929baa")
            });

        _sites.Children.Add(new Label
        {
            Text = "СОХРАНЁННЫЕ РЕШЕНИЯ",
            FontSize = 10,
            FontAttributes = FontAttributes.Bold,
            CharacterSpacing = 1.2,
            TextColor = Color.FromArgb("#c8b7ff"),
            Margin = new Thickness(3, 5, 0, 1)
        });

        var reset = ActionButton("Сбросить все решения сайтов", ResetAllAsync, "#493039");
        var done = ActionButton("Готово", async () => await Navigation.PopModalAsync(), "#5147a8");
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Spacing = 13,
                Padding = new Thickness(16, 0, 16, 24),
                Children = { header, defaults, _sites, reset, done }
            }
        };

        _cameraDefault.SelectedIndexChanged += (_, _) =>
        {
            if (_cameraDefault.SelectedIndex < 0) return;
            _settings.DefaultCameraPermission = DecisionValue(_cameraDefault.SelectedIndex);
            SaveDefaults();
        };
        _microphoneDefault.SelectedIndexChanged += (_, _) =>
        {
            if (_microphoneDefault.SelectedIndex < 0) return;
            _settings.DefaultMicrophonePermission = DecisionValue(_microphoneDefault.SelectedIndex);
            SaveDefaults();
        };
        _locationDefault.SelectedIndexChanged += (_, _) =>
        {
            if (_locationDefault.SelectedIndex < 0) return;
            _settings.DefaultLocationPermission = DecisionValue(_locationDefault.SelectedIndex);
            SaveDefaults();
        };

        Appearing += async (_, _) => await RefreshAsync();
    }

    private void SaveDefaults()
    {
        _settings.Save();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task RefreshAsync()
    {
        _sites.Children.Clear();
        _sites.Children.Add(new Label
        {
            Text = "СОХРАНЁННЫЕ РЕШЕНИЯ",
            FontSize = 10,
            FontAttributes = FontAttributes.Bold,
            CharacterSpacing = 1.2,
            TextColor = Color.FromArgb("#c8b7ff"),
            Margin = new Thickness(3, 5, 0, 1)
        });

        IReadOnlyList<MobileSitePermissionEntry> entries;
        try { entries = await _store.GetAllAsync(); }
        catch (Exception ex)
        {
            _sites.Children.Add(new Label
            {
                Text = "Не удалось открыть хранилище разрешений: " + ex.Message,
                FontSize = 12,
                TextColor = Color.FromArgb("#ff9d9d")
            });
            return;
        }

        if (entries.Count == 0)
        {
            _sites.Children.Add(new Border
            {
                Padding = 18,
                BackgroundColor = Color.FromArgb("#1a1e27"),
                Stroke = Color.FromArgb("#303746"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
                Content = new Label
                {
                    Text = "Пока нет сохранённых разрешений. Когда сайт запросит камеру, микрофон или местоположение, решение появится здесь.",
                    FontSize = 12,
                    TextColor = Color.FromArgb("#aab2c0")
                }
            });
            return;
        }

        foreach (var entry in entries)
            _sites.Children.Add(CreateSiteCard(entry));
    }

    private View CreateSiteCard(MobileSitePermissionEntry entry)
    {
        var host = Uri.TryCreate(entry.Origin, UriKind.Absolute, out var uri)
            ? uri.Host
            : entry.Origin;
        var cardContent = new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                new Label { Text = host, FontSize = 15, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                PermissionField("Камера", entry, MobileSitePermissionType.Camera, entry.Camera),
                PermissionField("Микрофон", entry, MobileSitePermissionType.Microphone, entry.Microphone),
                PermissionField("Местоположение", entry, MobileSitePermissionType.Location, entry.Location)
            }
        };
        return Card(cardContent);
    }

    private View PermissionField(
        string title,
        MobileSitePermissionEntry entry,
        MobileSitePermissionType type,
        MobileSitePermissionDecision decision)
    {
        var picker = CreatePicker();
        picker.ItemsSource = DecisionLabels;
        picker.SelectedIndex = DecisionIndex(decision);
        picker.SelectedIndexChanged += async (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            try
            {
                await _store.SetDecisionAsync(entry.Origin, type, DecisionFromIndex(picker.SelectedIndex));
                if (SitePermissionChanged is { } changed)
                    await changed(entry.Origin);
                await RefreshAsync();
            }
            catch (Exception ex)
            {
                await DisplayAlertAsync("Разрешения сайтов", ex.Message, "Понятно");
                await RefreshAsync();
            }
        };
        return Field(title, picker);
    }

    private async Task ResetAllAsync()
    {
        var accepted = await DisplayAlertAsync(
            "Сбросить разрешения?",
            "Все сохранённые решения сайтов будут удалены. Новые запросы снова будут спрашивать разрешение.",
            "Сбросить",
            "Отмена");
        if (!accepted) return;
        try
        {
            await _store.ClearAsync();
#if ANDROID
            Android.Webkit.GeolocationPermissions.Instance.ClearAll();
#endif
            if (SitePermissionChanged is { } changed)
                await changed("*");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Разрешения сайтов", ex.Message, "Понятно");
        }
    }

    private static Picker CreatePicker()
    {
        var picker = new Picker
        {
            ItemsSource = DecisionLabels,
            TextColor = Colors.White,
            TitleColor = Color.FromArgb("#929baa"),
            BackgroundColor = Color.FromArgb("#20242e"),
            FontSize = 13,
            HeightRequest = 43
        };
        return picker;
    }

    private static void ConfigureDefaultPicker(Picker picker, string value)
    {
        picker.ItemsSource = DecisionLabels;
        picker.SelectedIndex = value switch
        {
            "allow" => 1,
            "block" => 2,
            _ => 0
        };
    }

    private static string DecisionValue(int index) => index switch
    {
        1 => "allow",
        2 => "block",
        _ => "ask"
    };

    private static int DecisionIndex(MobileSitePermissionDecision decision) => decision switch
    {
        MobileSitePermissionDecision.Allow => 1,
        MobileSitePermissionDecision.Block => 2,
        _ => 0
    };

    private static MobileSitePermissionDecision DecisionFromIndex(int index) => index switch
    {
        1 => MobileSitePermissionDecision.Allow,
        2 => MobileSitePermissionDecision.Block,
        _ => MobileSitePermissionDecision.Ask
    };

    private static View Field(string label, View input) => new VerticalStackLayout
    {
        Spacing = 5,
        Children =
        {
            new Label { Text = label, FontSize = 11, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#aab2c0") },
            input
        }
    };

    private static Border Card(params View[] children)
    {
        var stack = new VerticalStackLayout { Spacing = 13 };
        foreach (var child in children)
            stack.Children.Add(child);
        return new Border
        {
            Padding = 15,
            BackgroundColor = Color.FromArgb("#1a1e27"),
            Stroke = Color.FromArgb("#303746"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 17 },
            Content = stack
        };
    }

    private static Button ActionButton(string text, Func<Task> action, string background)
    {
        var button = new Button
        {
            Text = text,
            BackgroundColor = Color.FromArgb(background),
            TextColor = Colors.White,
            CornerRadius = 12,
            HeightRequest = 43,
            Padding = new Thickness(14, 8),
            FontSize = 12,
            FontAttributes = FontAttributes.Bold
        };
        button.Clicked += async (_, _) => await action();
        return button;
    }
}
