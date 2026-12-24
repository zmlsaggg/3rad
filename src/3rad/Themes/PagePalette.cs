using System.Windows.Media;

namespace ThreeRad.Themes;

/// <summary>
/// Colors derived from a browser theme and shared by the window and the built-in pages, so both
/// read as one surface. Variable names match web/base.css.
/// </summary>
internal sealed class PagePalette
{
    private static readonly Color Graphite = Color.FromRgb(0x18, 0x18, 0x1B);

    public PagePalette(BrowserTheme theme)
    {
        Dark = theme.IsDark;
        Page = theme.Page;
        Surface = ThemeColors.Mix(Page, Colors.White, Dark ? 0.07 : 0.80);
        SurfaceStrong = ThemeColors.Mix(Page, Colors.White, Dark ? 0.12 : 1.0);
        Text = theme.Text;

        // Small text needs more contrast than the theme's own muted tones give it, measured against
        // the least favorable background it can appear on.
        var backdrop = Dark ? SurfaceStrong : theme.Address;
        Muted = ThemeColors.EnsureContrast(theme.MutedText, backdrop, theme.Text, 5.0);
        Accent = ThemeColors.EnsureContrast(theme.Accent, backdrop, theme.Text, 4.5);
        Stroke = ThemeColors.WithAlpha(Dark ? Colors.White : theme.Text, Dark ? (byte)0x24 : (byte)0x26);
        Action = Dark ? theme.Text : Graphite;
        OnAction = Dark ? Page : Colors.White;
        Grain = Dark ? 0.07 : 0.055;
    }

    public bool Dark { get; }
    public Color Page { get; }
    public Color Surface { get; }
    public Color SurfaceStrong { get; }
    public Color Text { get; }
    public Color Muted { get; }
    public Color Accent { get; }
    public Color Stroke { get; }
    public Color Action { get; }
    public Color OnAction { get; }
    public double Grain { get; }

    public string ColorScheme => Dark ? "dark" : "light";

    public IReadOnlyDictionary<string, string> CssVariables => new Dictionary<string, string>
    {
        ["--page"] = ThemeColors.Css(Page),
        ["--glow"] = ThemeColors.Css(ThemeColors.Mix(Page, Colors.White, Dark ? 0.06 : 0.70)),
        ["--surface"] = ThemeColors.Css(Surface),
        ["--surface-strong"] = ThemeColors.Css(SurfaceStrong),
        ["--text"] = ThemeColors.Css(Text),
        ["--muted"] = ThemeColors.Css(Muted),
        ["--stroke"] = ThemeColors.Css(Stroke),
        ["--accent"] = ThemeColors.Css(Accent),
        ["--accent-soft"] = ThemeColors.Css(ThemeColors.WithAlpha(Accent, 0x33)),
        ["--action"] = ThemeColors.Css(Action),
        ["--on-action"] = ThemeColors.Css(OnAction),
        ["--grain"] = Grain.ToString(System.Globalization.CultureInfo.InvariantCulture)
    };
}
