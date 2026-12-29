using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ThreeRad.Themes;

/// <summary>
/// Chrome wallpapers: the built-in noise texture and simple tiled patterns. Static wallpapers are frozen
/// brushes. Animated ones are image brushes that one timer moves about 11 times a second: the noise crawls
/// (a light, grainy shimmer) and the patterns drift. Only browser chrome uses them; web pages are not touched.
/// </summary>
internal static class Wallpapers
{
    public const string Noise = "noise";
    public const string Dots = "dots";
    public const string Stripes = "stripes";
    public const string Grid = "grid";

    private const int PatternTile = 48;
    private const double PatternStrength = 0.09;
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(90);
    private static readonly List<AnimatedWallpaper> Animated = [];
    private static readonly Random Jitter = new();
    private static DispatcherTimer? _timer;

    private sealed class AnimatedWallpaper(ImageBrush brush, bool drift, double period)
    {
        public ImageBrush Brush { get; } = brush;
        public bool Drift { get; } = drift;
        public double Period { get; } = period;
        public double X { get; set; }
        public double Y { get; set; }
    }

    /// <summary>Known wallpaper id, or the noise texture for anything unknown (imported themes can name any value).</summary>
    public static string Known(string? id) =>
        id is Dots or Stripes or Grid ? id : Noise;

    /// <summary>Forgets the animated wallpapers of the previous theme.</summary>
    public static void ClearAnimated()
    {
        Animated.Clear();
        _timer?.Stop();
    }

    public static Brush Create(Color page, Color ink, double grain, string wallpaper, bool animate)
    {
        var (pixels, size) = wallpaper switch
        {
            Dots => MakePattern(page, ink, (x, y) => DotMask(x, y)),
            Stripes => MakePattern(page, ink, (x, y) => (x + y) % 16 < 4 ? 1 : 0),
            Grid => MakePattern(page, ink, (x, y) => x % 24 == 0 || y % 24 == 0 ? 1 : 0),
            _ => MatteBrush.NoiseTile(page, grain)
        };

        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgr32, null, pixels, size * 4);
        bitmap.Freeze();
        var period = size / MatteBrush.DpiScale;
        var brush = new ImageBrush(bitmap)
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, period, period)
        };

        if (!animate)
        {
            brush.Freeze();
            return brush;
        }

        Animated.Add(new AnimatedWallpaper(brush, drift: wallpaper != Noise, period));
        Start();
        return brush;
    }

    private static (byte[] Pixels, int Size) MakePattern(Color page, Color ink, Func<int, int, double> mask)
    {
        var size = PatternTile;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var amount = mask(x, y) * PatternStrength;
                var i = (y * size + x) * 4;
                pixels[i] = MatteBrush.Blend(page.B, ink.B, amount);
                pixels[i + 1] = MatteBrush.Blend(page.G, ink.G, amount);
                pixels[i + 2] = MatteBrush.Blend(page.R, ink.R, amount);
                pixels[i + 3] = 255;
            }
        }
        return (pixels, size);
    }

    // A dot in the middle of each tile, softened at the edge.
    private static double DotMask(int x, int y)
    {
        var distance = Math.Sqrt((x - 24.0) * (x - 24.0) + (y - 24.0) * (y - 24.0));
        return Math.Clamp(2.6 - distance + 0.5, 0, 1);
    }

    private static void Start()
    {
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = Frame };
            _timer.Tick += (_, _) => Step();
        }
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    private static void Step()
    {
        // A minimized window draws nothing: skip the work until it is back.
        if (Application.Current?.MainWindow?.WindowState == WindowState.Minimized)
            return;

        foreach (var item in Animated)
        {
            if (item.Drift)
            {
                item.X = Wrap(item.X + 0.6, item.Period);
                item.Y = Wrap(item.Y + 0.3, item.Period);
            }
            else
            {
                // Noise: small random steps, so the grain keeps moving instead of sliding in one direction.
                item.X = Wrap(item.X + Jitter.Next(-2, 3), item.Period);
                item.Y = Wrap(item.Y + Jitter.Next(-2, 3), item.Period);
            }
            item.Brush.Viewport = new Rect(item.X, item.Y, item.Period, item.Period);
        }
    }

    private static double Wrap(double value, double period) => ((value % period) + period) % period;
}
