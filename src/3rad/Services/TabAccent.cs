using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ThreeRad.Services;

/// <summary>
/// Builds the outline colour of a tab from the site's favicon: one dominant colour gives a solid
/// outline, several strong hues (rainbow sites) give a gradient. Neutral icons return null.
/// </summary>
internal static class TabAccent
{
    private const int DecodeSize = 32;

    public static Brush? FromFile(string path)
    {
        try
        {
            var source = new BitmapImage();
            source.BeginInit();
            source.CacheOption = BitmapCacheOption.OnLoad;
            source.DecodePixelWidth = DecodeSize;
            source.UriSource = new Uri(path);
            source.EndInit();

            var pixels = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var width = pixels.PixelWidth;
            var height = pixels.PixelHeight;
            var data = new byte[width * height * 4];
            pixels.CopyPixels(data, width * 4, 0);
            return Build(data);
        }
        catch (Exception)
        {
            // A missing or unreadable icon simply means the default outline is used.
            return null;
        }
    }

    private static Brush? Build(byte[] bgra)
    {
        const int bins = 6;
        var weight = new double[bins];
        var red = new double[bins];
        var green = new double[bins];
        var blue = new double[bins];
        var opaque = 0;
        var colored = 0;

        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            var b = bgra[i];
            var g = bgra[i + 1];
            var r = bgra[i + 2];
            var a = bgra[i + 3];
            if (a < 128)
                continue;
            opaque++;

            var max = Math.Max(r, Math.Max(g, b));
            var min = Math.Min(r, Math.Min(g, b));
            if (max == 0)
                continue;
            var saturation = (double)(max - min) / max;
            var value = max / 255.0;
            if (saturation < 0.18 || value < 0.12)
                continue;

            double hue;
            var delta = max - min;
            if (max == r)
                hue = 60.0 * (((g - b) / (double)delta + 6) % 6);
            else if (max == g)
                hue = 60.0 * ((b - r) / (double)delta + 2);
            else
                hue = 60.0 * ((r - g) / (double)delta + 4);

            var bin = (int)(hue / 60.0) % bins;
            weight[bin] += saturation;
            red[bin] += r * saturation;
            green[bin] += g * saturation;
            blue[bin] += b * saturation;
            colored++;
        }

        // Mostly grey, black or white icons do not have a colour to borrow.
        if (opaque == 0 || colored < opaque * 0.03)
            return null;

        var total = weight.Sum();
        var strong = Enumerable.Range(0, bins)
            .Where(bin => weight[bin] >= total * 0.15)
            .OrderByDescending(bin => weight[bin])
            .Take(4)
            .OrderBy(bin => bin)
            .ToList();
        if (strong.Count == 0)
            return null;

        var colors = strong
            .Select(bin => Color.FromRgb(
                (byte)Math.Clamp(red[bin] / weight[bin], 0, 255),
                (byte)Math.Clamp(green[bin] / weight[bin], 0, 255),
                (byte)Math.Clamp(blue[bin] / weight[bin], 0, 255)))
            .ToList();

        Brush brush;
        if (colors.Count == 1)
        {
            brush = new SolidColorBrush(colors[0]);
        }
        else
        {
            var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            for (var i = 0; i < colors.Count; i++)
                gradient.GradientStops.Add(new GradientStop(colors[i], i / (double)(colors.Count - 1)));
            brush = gradient;
        }
        brush.Freeze();
        return brush;
    }
}
