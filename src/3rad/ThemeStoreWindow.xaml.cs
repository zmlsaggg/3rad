using ThreeRad.Themes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ThreeRad;

public partial class ThemeStoreWindow : Window
{
    private readonly bool _animationsEnabled;
    private readonly Dictionary<string, Border> _cardBorders = new(StringComparer.OrdinalIgnoreCase);
    private string _selectedThemeId;

    internal string SelectedThemeId { get; private set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!WindowBackdrop.TryApply(this, ThemeService.IsDark(_selectedThemeId), transient: true))
            Background = (Brush)Application.Current.Resources["WindowFallbackBackground"];
    }

    internal ThemeStoreWindow(string currentThemeId, bool animationsEnabled)
    {
        InitializeComponent();
        _animationsEnabled = animationsEnabled;
        _selectedThemeId = currentThemeId;
        SelectedThemeId = currentThemeId;

        foreach (var theme in ThemeCatalog.All)
            ThemeCardsHost.Children.Add(BuildThemeCard(theme));

        RefreshSelection();

        ApplyButton.Click += (_, _) =>
        {
            SelectedThemeId = _selectedThemeId;
            DialogResult = true;
            Close();
        };
        CancelButton.Click += (_, _) =>
        {
            DialogResult = false;
            Close();
        };
    }

    private FrameworkElement BuildThemeCard(BrowserTheme theme)
    {
        var preview = new Border
        {
            Height = 96,
            CornerRadius = new CornerRadius(10),
            Background = new LinearGradientBrush(theme.PreviewStart, theme.PreviewEnd, 25),
            Padding = new Thickness(12),
            ClipToBounds = true
        };

        var mockWindow = new Border
        {
            Background = new SolidColorBrush(theme.ToolbarBackground),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(8, 7, 8, 7),
            VerticalAlignment = VerticalAlignment.Top
        };

        var mockStack = new StackPanel();
        var dots = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var color in new[] { "#FF6B78", "#FFC65C", "#65D9A5" })
        {
            dots.Children.Add(new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)!),
                Margin = new Thickness(0, 0, 4, 0)
            });
        }

        var address = new Border
        {
            Height = 15,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(theme.AddressBackground),
            Margin = new Thickness(0, 8, 0, 0),
            Child = new Border
            {
                Width = 54,
                Height = 3,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(theme.Accent),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(9, 0, 0, 0)
            }
        };
        mockStack.Children.Add(dots);
        mockStack.Children.Add(address);
        mockWindow.Child = mockStack;
        preview.Child = mockWindow;

        var title = new TextBlock
        {
            Text = theme.Name,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(theme.Text),
            Margin = new Thickness(0, 12, 0, 3)
        };
        var description = new TextBlock
        {
            Text = theme.Description,
            FontSize = 11,
            Foreground = new SolidColorBrush(theme.MutedText),
            TextWrapping = TextWrapping.Wrap,
            Height = 32
        };

        var content = new StackPanel();
        content.Children.Add(preview);
        content.Children.Add(title);
        content.Children.Add(description);

        var accentLine = new Border
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(theme.Accent),
            Margin = new Thickness(0, 10, 0, 0)
        };
        content.Children.Add(accentLine);

        var border = new Border
        {
            Width = 266,
            Margin = new Thickness(0, 0, 14, 14),
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb(
                ThemeService.IsDark(theme.AppBackground) ? (byte)0xE2 : (byte)0xD9,
                theme.AppBackground.R, theme.AppBackground.G, theme.AppBackground.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(
                0x70, theme.Border.R, theme.Border.G, theme.Border.B)),
            Child = content,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1)
        };
        _cardBorders[theme.Id] = border;

        var button = new Button
        {
            Content = border,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            Tag = theme.Id,
            ToolTip = theme.Description
        };
        button.Click += (_, _) =>
        {
            _selectedThemeId = theme.Id;
            RefreshSelection();
        };

        button.MouseEnter += (_, _) => AnimateCard(border, 1.018);
        button.MouseLeave += (_, _) => AnimateCard(border, 1.0);
        return button;
    }

    private void AnimateCard(Border card, double scale)
    {
        if (!_animationsEnabled)
            return;

        if (card.RenderTransform is not ScaleTransform transform)
            return;

        var duration = TimeSpan.FromMilliseconds(110);
        transform.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(scale, duration) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        transform.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(scale, duration) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }

    private void RefreshSelection()
    {
        foreach (var theme in ThemeCatalog.All)
        {
            if (!_cardBorders.TryGetValue(theme.Id, out var border))
                continue;

            var selected = string.Equals(theme.Id, _selectedThemeId, StringComparison.OrdinalIgnoreCase);
            border.BorderBrush = new SolidColorBrush(selected ? theme.Accent : theme.Border);
        }
    }
}
