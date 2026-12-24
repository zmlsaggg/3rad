using System.Windows.Media;

namespace ThreeRad.Themes;

internal sealed record ImportedBrowserTheme(
    string Id, string Name, string Page, string TabStrip, string Toolbar, string Address,
    string Text, string MutedText, string Accent, DateTime ImportedAtUtc);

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
