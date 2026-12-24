using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

public sealed class MainPage : ContentPage
{
    private const string HomeUrl = "https://zmlsaggg.github.io/3rad/";
    private readonly WebView _browser;
    private readonly Entry _address;
    private readonly Button _backButton;
    private readonly Button _forwardButton;

    public MainPage()
    {
        Title = "3rad";
        BackgroundColor = Color.FromArgb("#17181b");

        _address = new Entry
        {
            Placeholder = "Адрес или поисковый запрос",
            TextColor = Colors.White,
            PlaceholderColor = Color.FromArgb("#a3a5ad"),
            BackgroundColor = Color.FromArgb("#26282e"),
            ReturnType = ReturnType.Go,
            ClearButtonVisibility = ClearButtonVisibility.WhileEditing,
            FontSize = 14
        };
        _backButton = CreateNavButton("‹");
        _forwardButton = CreateNavButton("›");
        var reloadButton = CreateNavButton("↻");
        var goButton = new Button
        {
            Text = "Перейти",
            Padding = new Thickness(12, 8),
            CornerRadius = 14,
            BackgroundColor = Color.FromArgb("#e6e7ea"),
            TextColor = Color.FromArgb("#17181b"),
            FontAttributes = FontAttributes.Bold,
            FontSize = 13
        };

        var toolbar = new Grid
        {
            Padding = new Thickness(10, 8),
            ColumnSpacing = 6,
            BackgroundColor = Color.FromArgb("#1d1f24")
        };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        toolbar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        toolbar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        toolbar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        toolbar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        toolbar.Add(_backButton, 0, 0);
        toolbar.Add(_forwardButton, 1, 0);
        toolbar.Add(reloadButton, 2, 0);
        toolbar.Add(_address, 3, 0);
        toolbar.Add(goButton, 4, 0);

        _browser = new WebView
        {
            Source = HomeUrl,
            BackgroundColor = Color.FromArgb("#17181b")
        };
        _browser.Navigated += (_, e) =>
        {
            _backButton.IsEnabled = _browser.CanGoBack;
            _forwardButton.IsEnabled = _browser.CanGoForward;
            if (Uri.TryCreate(e.Url, UriKind.Absolute, out var uri))
                _address.Text = uri.AbsoluteUri;
        };

        _backButton.Clicked += (_, _) =>
        {
            if (_browser.CanGoBack) _browser.GoBack();
        };
        _forwardButton.Clicked += (_, _) =>
        {
            if (_browser.CanGoForward) _browser.GoForward();
        };
        reloadButton.Clicked += (_, _) => _browser.Reload();
        goButton.Clicked += (_, _) => NavigateAddress();
        _address.Completed += (_, _) => NavigateAddress();

        var navigation = new Grid();
        navigation.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        navigation.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        navigation.Add(toolbar, 0, 0);
        navigation.Add(_browser, 0, 1);
        Content = navigation;
    }

    private void NavigateAddress()
    {
        var value = _address.Text?.Trim();
        if (string.IsNullOrWhiteSpace(value))
            return;

        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
        {
            _browser.Source = absolute.AbsoluteUri;
            return;
        }

        if (!value.Contains(' ') && value.Contains('.') &&
            Uri.TryCreate("https://" + value, UriKind.Absolute, out var probable))
        {
            _browser.Source = probable.AbsoluteUri;
            return;
        }

        _browser.Source = "https://duckduckgo.com/?q=" + Uri.EscapeDataString(value);
    }

    private static Button CreateNavButton(string text) => new()
    {
        Text = text,
        FontSize = 22,
        WidthRequest = 42,
        HeightRequest = 42,
        Padding = 0,
        CornerRadius = 14,
        BackgroundColor = Color.FromArgb("#2b2d33"),
        TextColor = Colors.White
    };
}
