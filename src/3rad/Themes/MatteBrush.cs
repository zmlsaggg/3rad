using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ThreeRad.Themes;

/// <summary>Bakes the noise texture of the built-in pages into a solid color.</summary>
internal static class MatteBrush
{
    private static readonly Lazy<(byte[] Pixels, int Size)> Noise = new(LoadNoise);

    // One texture pixel per screen pixel: scaled noise turns into blur.
    internal static readonly double DpiScale = VisualTreeHelper.GetDpi(new DrawingVisual()).DpiScaleX;

    public static Brush Create(Color color, double grain)
    {
        var (pixels, size) = NoiseTile(color, grain);
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgr32, null, pixels, size * 4);
        bitmap.Freeze();

        var brush = new ImageBrush(bitmap)
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, size / DpiScale, size / DpiScale)
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>The noise texture blended onto a color: BGRA pixels and the tile size in pixels.</summary>
    internal static (byte[] Pixels, int Size) NoiseTile(Color color, double grain, int shift = 0)
    {
        var (noise, size) = Noise.Value;
        var pixels = new byte[noise.Length];
        var count = noise.Length / 4;
        // A shift reads the same grain from another place: each shimmer frame is a different texture.
        var offset = ((shift % count) + count) % count;
        for (var p = 0; p < count; p++)
        {
            var i = p * 4;
            var source = ((p + offset) % count) * 4;
            var amount = noise[source + 3] / 255.0 * grain;
            pixels[i] = Blend(color.B, noise[source], amount);
            pixels[i + 1] = Blend(color.G, noise[source + 1], amount);
            pixels[i + 2] = Blend(color.R, noise[source + 2], amount);
        }
        return (pixels, size);
    }

    internal static byte Blend(byte from, byte to, double amount) =>
        (byte)Math.Round(from + (to - from) * amount);

    private static (byte[] Pixels, int Size) LoadNoise()
    {
        var image = new BitmapImage(new Uri("pack://application:,,,/Pages/noise.png"));
        var source = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[source.PixelWidth * source.PixelHeight * 4];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        return (pixels, source.PixelWidth);
    }
}
