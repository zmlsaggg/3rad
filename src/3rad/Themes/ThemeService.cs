using System.Windows;
using System.Windows.Media;

namespace ThreeRad.Themes;

internal static class ThemeService
{
    public static void Apply(BrowserTheme theme, bool animate = false)
    {
        var palette = new PagePalette(theme);
        var resources = Application.Current.Resources;

        Wallpapers.ClearAnimated();
        Brush Matte(Color color) => Wallpapers.Create(color, palette.Text, palette.Grain, theme.Wallpaper, animate);

        resources["PageBackground"] = Matte(palette.Page);
        // Solid copy for code that needs a color, not a brush (WebView2 background before first paint).
        resources["PageColor"] = palette.Page;
        resources["TabStripBackground"] = Matte(theme.TabStrip);
        resources["ActiveTabBackground"] = Matte(palette.SurfaceStrong);
        resources["ToolbarBackground"] = Matte(theme.Toolbar);
        resources["AddressBackground"] = Matte(theme.Address);
        resources["PopupBackground"] = Matte(palette.Surface);

        // Cards in popups and lists (suggestions, password entries): a surface one step above the popup.
        resources["ItemBackground"] = Matte(palette.SurfaceStrong);
        resources["AppForeground"] = Solid(palette.Text);
        resources["MutedForeground"] = Solid(palette.Muted);
        resources["AccentBrush"] = Solid(palette.Accent);
        resources["StrokeBrush"] = Solid(palette.Stroke);
        resources["HoverBackground"] = Solid(ThemeColors.WithAlpha(palette.Text, 0x16));
        resources["PressedBackground"] = Solid(ThemeColors.WithAlpha(palette.Text, 0x28));
        resources["ActionBrush"] = Solid(palette.Action);
        resources["OnActionBrush"] = Solid(palette.OnAction);
    }

    private static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
