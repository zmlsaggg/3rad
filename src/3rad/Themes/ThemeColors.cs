using System.Windows.Media;

namespace ThreeRad.Themes;

internal static class ThemeColors
{
    public static Color Mix(Color from, Color to, double amount)
    {
        byte Channel(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromRgb(Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B));
    }

    public static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    /// <summary>Moves a color towards another one until it is readable on the background.</summary>
    public static Color EnsureContrast(Color color, Color background, Color towards, double ratio)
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

    // WCAG 2 definitions. ScR/ScG/ScB are the linear-light channel values.
    public static double Luminance(Color color) =>
        0.2126 * color.ScR + 0.7152 * color.ScG + 0.0722 * color.ScB;

    private static double Contrast(Color first, Color second)
    {
        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    public static string Hex(Color color) => $"{color.R:X2}{color.G:X2}{color.B:X2}";

    public static string Css(Color color) => $"#{Hex(color)}{color.A:X2}";
}
