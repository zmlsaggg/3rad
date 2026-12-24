using System.Windows.Media;

namespace ThreeRad.Themes;

internal sealed record BrowserTheme(
    string Id,
    string Name,
    Color Page,
    Color TabStrip,
    Color Toolbar,
    Color Address,
    Color Text,
    Color MutedText,
    Color Accent)
{
    public bool IsDark => ThemeColors.Luminance(Page) < 0.2;
}
