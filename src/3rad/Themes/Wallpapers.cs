using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ThreeRad.Themes;

/// <summary>
/// Browser-chrome wallpapers: the built-in noise texture and tiled patterns.
/// Static wallpapers are frozen brushes. Animated ones move smoothly: the noise crawls (a timer nudges it),
/// and each pattern glides by exactly one tile per cycle, driven by WPF's own animation system, so the
/// movement is continuous and does not depend on a timer. Web pages are not touched by the animation.
/// </summary>
internal static class Wallpapers
{
    public const string Noise = "noise";
    public const string Dots = "dots";
    public const string Stripes = "stripes";
    public const string Grid = "grid";
    public const string Checker = "checker";
    public const string Chevron = "chevron";
    public const string Plus = "plus";
    public const string Waves = "waves";
    public const string Bricks = "bricks";
    public const string Rings = "rings";
    public const string Dashes = "dashes";
    public const string Crosshatch = "crosshatch";
    public const string Diamonds = "diamonds";
    public const string Confetti = "confetti";

    private const int PatternTile = 48;
    private const double PatternStrength = 0.09;
    // The animated noise swaps between a few prepared grain patterns: the picture changes at random, like grain shimmering.
    private const int ShimmerFrames = 8;
    private static readonly TimeSpan ShimmerInterval = TimeSpan.FromMilliseconds(120);
    private static readonly List<ShimmerNoise> Shimmering = [];
    private static readonly List<ImageBrush> Moving = [];
    private static readonly Random Jitter = new();
    private static DispatcherTimer? _timer;

    private sealed class ShimmerNoise(ImageBrush brush, BitmapSource[] frames)
    {
        public ImageBrush Brush { get; } = brush;
        public BitmapSource[] Frames { get; } = frames;
    }

    /// <summary>Known wallpaper id, or the noise texture for anything unknown (imported themes can name any value).</summary>
    public static string Known(string? id) =>
        id is Dots or Stripes or Grid or Checker or Chevron or Plus or Waves or Bricks or Rings or Dashes
            or Crosshatch or Diamonds or Confetti ? id : Noise;

    /// <summary>Forgets the animated wallpapers of the previous theme and stops their motion.</summary>
    public static void ClearAnimated()
    {
        foreach (var brush in Moving)
        {
            // A frozen brush cannot take an animation clock any more; there is nothing to stop on it.
            if (!brush.IsFrozen)
                brush.BeginAnimation(TileBrush.ViewportProperty, null);
        }
        Moving.Clear();
        Shimmering.Clear();
        _timer?.Stop();
    }

    public static Brush Create(Color page, Color ink, double grain, string wallpaper, bool animate)
    {
        if (animate && wallpaper == Noise)
            return CreateShimmer(page, grain);

        var (pixels, size) = Tile(page, ink, grain, wallpaper);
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

        StartPatternMotion(brush, wallpaper, period);
        return brush;
    }

    private static Brush CreateShimmer(Color page, double grain)
    {
        var frames = Enumerable.Range(0, ShimmerFrames).Select(_ => NoiseBitmap(page, grain, Jitter.Next(1 << 20))).ToArray();
        var period = frames[0].PixelWidth / MatteBrush.DpiScale;
        var brush = new ImageBrush(frames[0])
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, period, period)
        };
        Shimmering.Add(new ShimmerNoise(brush, frames));
        StartShimmer();
        return brush;
    }

    private static BitmapSource NoiseBitmap(Color page, double grain, int shift)
    {
        var (pixels, size) = MatteBrush.NoiseTile(page, grain, shift);
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgr32, null, pixels, size * 4);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>
    /// The tile as a PNG for the built-in start page, which draws its background itself. Null for the
    /// noise texture, which the page already has.
    /// </summary>
    public static string? TileDataUrl(Color page, Color ink, string wallpaper)
    {
        if (wallpaper == Noise)
            return null;
        var (pixels, size) = Tile(page, ink, 0, wallpaper);
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgr32, null, pixels, size * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return "data:image/png;base64," + Convert.ToBase64String(stream.ToArray());
    }

    /// <summary>Motion of a pattern for the start page: the shift of one full tile and its duration.</summary>
    public static (double Dx, double Dy, double Seconds) MotionOf(string wallpaper) => wallpaper switch
    {
        // Each pattern has its own direction, and together they cover all four sides and both diagonals.
        // Stripes keep their conveyor direction (right). A tile shift of 1 is one full tile, so the loop has no seam.
        Dots => (-1d, -1d, 14d),
        Stripes => (1d, 0d, 4d),
        Grid => (0d, -1d, 9d),
        Checker => (-1d, 0d, 6d),
        Chevron => (0d, 1d, 3d),
        Plus => (-1d, 1d, 10d),
        Waves => (-1d, 0d, 7d),
        Bricks => (0d, -1d, 12d),
        Rings => (1d, -1d, 9d),
        Dashes => (1d, 0d, 3d),
        Crosshatch => (1d, 1d, 8d),
        Diamonds => (0d, 1d, 6d),
        Confetti => (-1d, 1d, 18d),
        _ => (0d, 0d, 0d)
    };

    private static (byte[] Pixels, int Size) Tile(Color page, Color ink, double grain, string wallpaper) => wallpaper switch
    {
        Dots => MakePattern(page, ink, DotMask),
        Stripes => MakePattern(page, ink, (x, y) => (x + y) % 16 < 4 ? 1 : 0),
        Grid => MakePattern(page, ink, (x, y) => x % 24 == 0 || y % 24 == 0 ? 1 : 0),
        Checker => MakePattern(page, ink, (x, y) => (x / 12 + y / 12) % 2 == 0 ? 1 : 0),
        // Zigzag: each row is shifted by a triangle wave, so the lines form chevrons. Period 24 divides the tile.
        Chevron => MakePattern(page, ink, (x, y) => (x + Math.Abs(y % 24 - 12)) % 24 < 3 ? 1 : 0),
        // Sine-shaped lines: each row is pushed sideways by a sine that repeats every tile, so the lines wave.
        Waves => MakePattern(page, ink, (x, y) => Mod(x - 7 * Math.Sin(2 * Math.PI * y / PatternTile), 24) < 3 ? 1 : 0),
        // Running bond: horizontal joints every 12 px, and the vertical joints of each course are offset by half a brick.
        Bricks => MakePattern(page, ink, (x, y) => y % 12 < 2 ? 1 : (x + (y / 12 % 2) * 12) % 24 < 2 ? 1 : 0),
        // Concentric rings around the tile corners. The distance wraps with the tile, so the rings meet at the seams.
        Rings => MakePattern(page, ink, (x, y) =>
        {
            var dx = Mod(x + 24, PatternTile) - 24;
            var dy = Mod(y + 24, PatternTile) - 24;
            return Mod(Math.Sqrt(dx * dx + dy * dy), 12) < 1.6 ? 1 : 0;
        }),
        // Dashes on rows, every other row shifted by half a dash.
        Dashes => MakePattern(page, ink, (x, y) => y % 12 < 3 && Mod(x + (y / 12 % 2) * 6, 24) < 12 ? 1 : 0),
        // Two sets of diagonals crossing at right angles; the period 16 divides the tile.
        Crosshatch => MakePattern(page, ink, (x, y) => (x + y) % 16 < 2 || Mod(x - y, 16) < 2 ? 1 : 0),
        // Diamond outlines centred in each 16 px cell; the cells repeat exactly across the tile.
        Diamonds => MakePattern(page, ink, (x, y) =>
        {
            var d = Math.Abs(Mod(x, 16) - 8) + Math.Abs(Mod(y, 16) - 8);
            return d is >= 6d and < 8d ? 1 : 0;
        }),
        // Scattered dots: each 12 px cell holds at most one dot, placed by a hash of the cell.
        Confetti => MakePattern(page, ink, ConfettiMask),
        Plus => MakePattern(page, ink, (x, y) =>
        {
            var px = x % 24;
            var py = y % 24;
            var horizontal = (py is 11 or 12) && px is >= 6 and <= 17;
            var vertical = (px is 11 or 12) && py is >= 6 and <= 17;
            return horizontal || vertical ? 1 : 0;
        }),
        _ => MatteBrush.NoiseTile(page, grain)
    };

    private static void StartPatternMotion(ImageBrush brush, string wallpaper, double period)
    {
        var (dx, dy, seconds) = MotionOf(wallpaper);
        // One cycle moves the tile by exactly one period, so the loop has no visible seam.
        var animation = new RectAnimation(
            new Rect(0, 0, period, period),
            new Rect(dx * period, dy * period, period, period),
            TimeSpan.FromSeconds(seconds))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        // WPF may freeze a brush that is shared through resources; a frozen brush stays still instead of throwing.
        if (brush.IsFrozen)
            return;
        brush.BeginAnimation(TileBrush.ViewportProperty, animation);
        Moving.Add(brush);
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

    private static double ConfettiMask(int x, int y)
    {
        var cx = x / 12;
        var cy = y / 12;
        var h = CellHash(cx, cy);
        if (h % 3 == 0)
            return 0;
        var dotX = cx * 12 + 3 + (int)((h >> 3) % 6);
        var dotY = cy * 12 + 3 + (int)((h >> 7) % 6);
        var distance = Math.Sqrt((x - dotX) * (x - dotX) + (y - dotY) * (y - dotY));
        return distance < 1.8 ? 1 : 0;
    }

    private static uint CellHash(int x, int y)
    {
        unchecked
        {
            var h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return h ^ (h >> 16);
        }
    }

    // A dot in the middle of each tile, softened at the edge.
    private static double Mod(double value, double modulus) => ((value % modulus) + modulus) % modulus;

    private static double DotMask(int x, int y)
    {
        var distance = Math.Sqrt((x - 24.0) * (x - 24.0) + (y - 24.0) * (y - 24.0));
        return Math.Clamp(2.6 - distance + 0.5, 0, 1);
    }

    private static void StartShimmer()
    {
        if (_timer is null)
        {
            _timer = new DispatcherTimer { Interval = ShimmerInterval };
            _timer.Tick += (_, _) => StepShimmer();
        }
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    private static void StepShimmer()
    {
        // A minimized window draws nothing: skip the work until it is back.
        if (Application.Current?.MainWindow?.WindowState == WindowState.Minimized)
            return;

        for (var i = Shimmering.Count - 1; i >= 0; i--)
        {
            var item = Shimmering[i];
            // A frozen brush can no longer change: it stays on its current frame and is forgotten here,
            // instead of raising the same exception on every tick.
            if (item.Brush.IsFrozen)
            {
                Shimmering.RemoveAt(i);
                continue;
            }
            item.Brush.ImageSource = item.Frames[Jitter.Next(item.Frames.Length)];
        }
    }
}
