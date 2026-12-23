using System.Windows;
using System.Windows.Media;

namespace ThreeRad.Themes;

internal static class ThemeService
{
    private static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    public static bool IsDark(Color color) =>
        (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) < 128;

    public static bool IsDark(string? themeId) =>
        IsDark(ThemeCatalog.Get(themeId).AppBackground);

    public static void Apply(string? themeId)
    {
        var theme = ThemeCatalog.Get(themeId);
        var resources = Application.Current.Resources;
        var glassCard = WithAlpha(theme.AppBackground, IsDark(theme.AppBackground) ? (byte)0xD8 : (byte)0xD6);
        var activeTab = WithAlpha(theme.AppBackground, IsDark(theme.AppBackground) ? (byte)0xDE : (byte)0xDF);
        var highlight = Color.FromArgb(0x28, 255, 255, 255);

        resources["AppBackground"] = Brush(theme.AppBackground);
        resources["WindowFallbackBackground"] = Brush(theme.AppBackground);
        resources["AppForeground"] = Brush(theme.Text);
        resources["MutedForeground"] = Brush(theme.MutedText);
        resources["TabStripBackground"] = Brush(theme.TabStripBackground);
        resources["ToolbarBackground"] = Brush(theme.ToolbarBackground);
        resources["AddressBackground"] = Brush(theme.AddressBackground);
        resources["AddressBorder"] = Brush(theme.Border);
        resources["AccentBrush"] = Brush(theme.Accent);
        resources["InactiveTabBackground"] = Brush(theme.InactiveTab);
        resources["ActiveTabBackground"] = Brush(activeTab);
        resources["ToolbarButtonForeground"] = Brush(theme.Text);
        resources["ToolbarButtonHover"] = Brush(theme.Hover);
        resources["ToolbarButtonPressed"] = Brush(theme.Pressed);
        resources["ToolbarButtonBackground"] = Brush(Colors.Transparent);
        resources["GlassCardBackground"] = Brush(glassCard);
        resources["GlassBorder"] = Brush(theme.Border);
        resources["GlassHighlight"] = Brush(highlight);
        resources["ThemeCardBackground"] = Brush(glassCard);
        resources["ThemeCardBorder"] = Brush(theme.Border);
    }
}
