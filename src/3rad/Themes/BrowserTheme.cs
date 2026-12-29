using System.Windows.Media;

namespace ThreeRad.Themes;

internal sealed record ImportedBrowserTheme(
    string Id, string Name, string Page, string TabStrip, string Toolbar, string Address,
    string Text, string MutedText, string Accent, DateTime ImportedAtUtc,
    string? Wallpaper = null, bool AnimatedByDefault = false);

internal sealed record BrowserTheme(
    string Id,
    string Name,
    Color Page,
    Color TabStrip,
    Color Toolbar,
    Color Address,
    Color Text,
    Color MutedText,
    Color Accent,
    /// <summary>Chrome wallpaper: "noise" (default texture) or a pattern from <see cref="Wallpapers"/>.</summary>
    string Wallpaper = Wallpapers.Noise,
    /// <summary>Third-party themes may ask for animation by default; built-in themes never do.</summary>
    bool AnimatedByDefault = false,
    /// <summary>False for themes that are meant to stay still: they have no animation switch at all.</summary>
    bool Animatable = true)
{
    public bool IsDark => ThemeColors.Luminance(Page) < 0.2;
}
