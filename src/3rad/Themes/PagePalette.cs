using System.Windows.Media;

namespace ThreeRad.Themes;

/// <summary>
/// CSS variables for the built-in start page, derived from the active browser theme so the page
/// and the window chrome read as one surface.
/// </summary>
internal sealed record PagePalette(string ColorScheme, IReadOnlyDictionary<string, string> Variables)
{
    private static readonly Color Graphite = Color.FromRgb(0x18, 0x18, 0x1B);

    public string ToCss() =>
        string.Join(" ", Variables.Select(variable => $"{variable.Key}: {variable.Value};"));

    public static PagePalette FromTheme(BrowserTheme theme)
    {
        var dark = ThemeService.IsDark(theme.AppBackground);

        // Same color as BrowserHost, so there is no visible seam around the WebView2 control.
        var page = theme.AppBackground;
        var surface = Mix(page, Colors.White, dark ? 0.07 : 0.80);
        var surfaceStrong = Mix(page, Colors.White, dark ? 0.12 : 1.0);

        // Theme accents and muted tones are tuned for large native surfaces. Small text needs more
        // contrast, measured against the least favorable background it can appear on.
        var textBackdrop = dark ? surfaceStrong : page;
        var muted = EnsureContrast(theme.MutedText, textBackdrop, theme.Text, 5.0);
        var accent = EnsureContrast(theme.Accent, textBackdrop, theme.Text, 4.5);

        return new PagePalette(dark ? "dark" : "light", new Dictionary<string, string>
        {
            ["--page"] = Css(page),
            ["--glow"] = Css(Mix(page, Colors.White, dark ? 0.06 : 0.70)),
            ["--surface"] = Css(surface),
            ["--surface-strong"] = Css(surfaceStrong),
            ["--text"] = Css(theme.Text),
            ["--muted"] = Css(muted),
            ["--stroke"] = Css(dark ? Colors.White : theme.Text, dark ? (byte)0x24 : (byte)0x26),
            ["--accent"] = Css(accent),
            ["--accent-soft"] = Css(accent, 0x33),
            ["--action"] = Css(dark ? theme.Text : Graphite),
            ["--on-action"] = Css(dark ? page : Colors.White)
        });
    }

    private static Color EnsureContrast(Color color, Color background, Color towards, double ratio)
    {
        const int steps = 20;
        for (var step = 0; step < steps; step++)
        {
            var candidate = Mix(color, towards, (double)step / steps);
            if (Contrast(candidate, background) >= ratio)
                return candidate;
        }

        return towards;
    }

    // WCAG 2 contrast ratio. ScR/ScG/ScB are the linear-light channel values.
    private static double Contrast(Color first, Color second)
    {
        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(Color color) =>
        0.2126 * color.ScR + 0.7152 * color.ScG + 0.0722 * color.ScB;

    private static Color Mix(Color from, Color to, double amount)
    {
        byte Channel(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromRgb(Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }

    private static string Css(Color color, byte alpha = 0xFF) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}{alpha:X2}";
}
