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

    public static void Apply(string? themeId)
    {
        var theme = ThemeCatalog.Get(themeId);
        var resources = Application.Current.Resources;

        resources["AppBackground"] = Brush(theme.AppBackground);
        resources["AppForeground"] = Brush(theme.Text);
        resources["MutedForeground"] = Brush(theme.MutedText);
        resources["TabStripBackground"] = Brush(theme.TabStripBackground);
        resources["ToolbarBackground"] = Brush(theme.ToolbarBackground);
        resources["AddressBackground"] = Brush(theme.AddressBackground);
        resources["AddressBorder"] = Brush(theme.Border);
        resources["AccentBrush"] = Brush(theme.Accent);
        resources["InactiveTabBackground"] = Brush(theme.InactiveTab);
        resources["ActiveTabBackground"] = Brush(theme.AppBackground);
        resources["ToolbarButtonForeground"] = Brush(theme.Text);
        resources["ToolbarButtonHover"] = Brush(theme.Hover);
        resources["ToolbarButtonPressed"] = Brush(theme.Pressed);
        resources["ToolbarButtonBackground"] = Brush(Colors.Transparent);
        resources["ThemeCardBackground"] = Brush(theme.AppBackground);
        resources["ThemeCardBorder"] = Brush(theme.Border);
    }
}
