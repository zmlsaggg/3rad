using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

/// <summary>
/// "Настройки сайтов": global defaults per permission and per-site overrides. Used by the WebView
/// permission prompt, the pop-up blocker and the autoplay policy.
/// </summary>
internal sealed class MobileSiteSettingsPage : ContentPage
{
    private static readonly (MobilePermission Permission, string Label)[] Permissions =
    [
        (MobilePermission.Camera, "Камера"),
        (MobilePermission.Microphone, "Микрофон"),
        (MobilePermission.Geolocation, "Геолокация"),
        (MobilePermission.Notifications, "Уведомления"),
        (MobilePermission.Autoplay, "Автовоспроизведение со звуком"),
        (MobilePermission.Popups, "Всплывающие окна"),
        (MobilePermission.MultipleDownloads, "Несколько загрузок"),
    ];

    private static readonly (MobilePermissionDecision Decision, string Label)[] Decisions =
    [
        (MobilePermissionDecision.Ask, "Спрашивать"),
        (MobilePermissionDecision.Allow, "Разрешить"),
        (MobilePermissionDecision.Block, "Блокировать"),
    ];

    private readonly MobileSitePermissionStore _store = MobileSitePermissionStore.Load();
    private readonly VerticalStackLayout _defaults = new() { Spacing = 10 };
    private readonly VerticalStackLayout _sites = new() { Spacing = 8 };
    private readonly Entry _host = new() { Placeholder = "example.com", TextColor = Colors.White, BackgroundColor = Color.FromArgb("#101116") };
    private readonly Picker _sitePermission = new();
    private readonly Picker _siteDecision = new();

    public MobileSiteSettingsPage()
    {
        Title = "Настройки сайтов";
        BackgroundColor = Color.FromArgb("#101116");

        foreach (var (_, label) in Permissions)
            _sitePermission.Items.Add(label);
        _sitePermission.SelectedIndex = 0;
        foreach (var (_, label) in Decisions)
            _siteDecision.Items.Add(label);
        _siteDecision.SelectedIndex = 2;
        _sitePermission.TextColor = Colors.White;
        _siteDecision.TextColor = Colors.White;
        _sitePermission.BackgroundColor = Color.FromArgb("#1a1e27");
        _siteDecision.BackgroundColor = Color.FromArgb("#1a1e27");

        var saveButton = new Button
        {
            Text = "Сохранить для сайта",
            BackgroundColor = Color.FromArgb("#5147a8"),
            TextColor = Colors.White,
            CornerRadius = 12,
            HeightRequest = 43
        };
        saveButton.Clicked += (_, _) => SaveSiteOverride();

        var resetButton = new Button
        {
            Text = "Сбросить все исключения сайтов",
            BackgroundColor = Color.FromArgb("#493039"),
            TextColor = Colors.White,
            CornerRadius = 12,
            HeightRequest = 43
        };
        resetButton.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Сбросить исключения?", "Индивидуальные правила для всех сайтов будут удалены.", "Сбросить", "Отмена"))
                return;
            _store.ClearSiteOverrides();
            Refresh();
        };

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(16, 18),
                Spacing = 14,
                Children =
                {
                    Section("По умолчанию"),
                    Card(_defaults),
                    Section("Правило для сайта"),
                    Card(
                        Field("Сайт", _host),
                        Field("Разрешение", _sitePermission),
                        Field("Действие", _siteDecision),
                        saveButton),
                    Section("Исключения"),
                    Card(_sites, resetButton)
                }
            }
        };

        Refresh();
    }

    private void Refresh()
    {
        _defaults.Children.Clear();
        foreach (var (permission, label) in Permissions)
        {
            var picker = new Picker { TextColor = Colors.White, BackgroundColor = Color.FromArgb("#1a1e27") };
            foreach (var (_, text) in Decisions)
                picker.Items.Add(text);
            picker.SelectedIndex = Array.FindIndex(Decisions, d => d.Decision == _store.GetGlobalDefault(permission));
            var captured = permission;
            picker.SelectedIndexChanged += (_, _) =>
            {
                if (picker.SelectedIndex >= 0)
                    _store.SetGlobalDefault(captured, Decisions[picker.SelectedIndex].Decision);
            };
            _defaults.Children.Add(Field(label, picker));
        }

        _sites.Children.Clear();
        var hosts = _store.GetHosts();
        if (hosts.Count == 0)
        {
            _sites.Children.Add(new Label { Text = "Индивидуальных правил нет.", FontSize = 12, TextColor = Color.FromArgb("#929baa") });
            return;
        }

        foreach (var host in hosts)
        {
            var summary = string.Join(", ", _store.GetHostDecisions(host).Select(pair =>
                $"{PermissionLabel(pair.Key)}: {DecisionLabel(pair.Value)}"));
            var remove = new Button
            {
                Text = "Удалить",
                BackgroundColor = Color.FromArgb("#303849"),
                TextColor = Colors.White,
                CornerRadius = 10,
                HeightRequest = 36,
                FontSize = 11
            };
            var capturedHost = host;
            remove.Clicked += (_, _) =>
            {
                _store.ResetHost(capturedHost);
                Refresh();
            };
            _sites.Children.Add(new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
                ColumnSpacing = 10,
                Children =
                {
                    new VerticalStackLayout
                    {
                        Spacing = 2,
                        Children =
                        {
                            new Label { Text = host, FontSize = 13, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                            new Label { Text = summary, FontSize = 10.5, TextColor = Color.FromArgb("#929baa") }
                        }
                    }.Column(0),
                    remove.Column(1)
                }
            });
        }
    }

    private void SaveSiteOverride()
    {
        var host = _host.Text?.Trim();
        if (string.IsNullOrWhiteSpace(host) || _sitePermission.SelectedIndex < 0 || _siteDecision.SelectedIndex < 0)
            return;
        _store.SetDecision(host, Permissions[_sitePermission.SelectedIndex].Permission, Decisions[_siteDecision.SelectedIndex].Decision);
        _host.Text = string.Empty;
        Refresh();
    }

    private static string PermissionLabel(MobilePermission permission) =>
        Array.Find(Permissions, p => p.Permission == permission).Label ?? permission.ToString();

    private static string DecisionLabel(MobilePermissionDecision decision) =>
        Array.Find(Decisions, d => d.Decision == decision).Label ?? decision.ToString();

    private static View Section(string title) => new Label
    {
        Text = title.ToUpperInvariant(),
        FontSize = 10,
        FontAttributes = FontAttributes.Bold,
        CharacterSpacing = 1.5,
        TextColor = Color.FromArgb("#c8b7ff"),
        Margin = new Thickness(3, 8, 0, 0)
    };

    private static Border Card(params View[] children)
    {
        var stack = new VerticalStackLayout { Spacing = 14 };
        foreach (var child in children)
            stack.Children.Add(child);
        return new Border
        {
            Padding = 15,
            BackgroundColor = Color.FromArgb("#1a1e27"),
            Stroke = Color.FromArgb("#303746"),
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
            Content = stack
        };
    }

    private static View Field(string label, View input) => new VerticalStackLayout
    {
        Spacing = 6,
        Children =
        {
            new Label { Text = label, FontSize = 11, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#aab2c0") },
            input
        }
    };
}

internal static class MobileViewExtensions
{
    // Grid placement helper for a single-row layout.
    public static T Column<T>(this T view, int column) where T : View
    {
        Grid.SetColumn(view, column);
        return view;
    }
}
