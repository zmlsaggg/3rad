using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ThreeRad;

public partial class UpdateProgressWindow : Window
{
    // The bar shows one overall 0-100% scale: the download fills the first part,
    // the install step fills the rest over an estimated time.
    // The download fills the whole bar, 0 to 100 %. Velopack applies the update after this process
    // exits and reports no progress for that step, so the bar is not stretched to fake one.
    private const double DownloadShare = 100d;
    private static readonly TimeSpan StallAfter = TimeSpan.FromSeconds(12);

    public event EventHandler? CancelRequested;

    private readonly string _version;

    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private double _downloadPercent;
    private DateTime _lastReportUtc = DateTime.UtcNow;
    private bool _applying;

    // Windows 11 22H2 (build 22621) and newer can draw the system acrylic behind a window.
    private const int AcrylicBuild = 22621;
    private const int DwmSystemBackdropType = 38;
    private const int DwmBackdropAcrylic = 3;
    private const int DwmWindowCornerPreference = 33;
    private const int DwmRound = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    public UpdateProgressWindow(string version)
    {
        InitializeComponent();
        _version = version;
        // On Windows 10 and older the panel stays a clear glass with no system backdrop: nothing is changed there.
        if (Environment.OSVersion.Version.Build >= AcrylicBuild)
        {
            // A transparent window cannot show the system backdrop, so the window is opaque and the backdrop
            // is drawn behind the transparent client area. Must be set before the window is shown.
            AllowsTransparency = false;
            Background = Brushes.Transparent;
            Panel.Background = new SolidColorBrush(Color.FromArgb(0x40, 0x14, 0x18, 0x22));
            SourceInitialized += (_, _) => ApplyAcrylic();
        }
        TitleText.Text = $"Обновление 3rad {version}";
        ProgressTrack.SizeChanged += (_, _) =>
        {
            if (!_applying)
                AnimateFill(OverallPercent(), 0.2);
        };
        Loaded += (_, _) =>
        {
            SpinnerRotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation
            {
                From = 0,
                To = 360,
                Duration = TimeSpan.FromSeconds(1.1),
                RepeatBehavior = RepeatBehavior.Forever
            });
        };
        _ticker.Tick += (_, _) => Tick();
        _ticker.Start();
    }

    private void ApplyAcrylic()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;
        // Extending the frame over the whole window lets the backdrop show through the transparent area.
        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        _ = DwmExtendFrameIntoClientArea(handle, ref margins);
        int backdrop = DwmBackdropAcrylic;
        _ = DwmSetWindowAttribute(handle, DwmSystemBackdropType, ref backdrop, sizeof(int));
        int round = DwmRound;
        _ = DwmSetWindowAttribute(handle, DwmWindowCornerPreference, ref round, sizeof(int));
    }

    protected override void OnClosed(EventArgs e)
    {
        _ticker.Stop();
        base.OnClosed(e);
    }

    public void Report(int percent)
    {
        if (_applying)
            return;
        _lastReportUtc = DateTime.UtcNow;
        // Progress never moves backwards, even if the updater reports a stale value.
        _downloadPercent = Math.Max(_downloadPercent, Math.Clamp(percent, 0, 100));
        AnimateFill(OverallPercent(), 0.45);
        StatusText.Text = _downloadPercent >= 100
            ? "Пакет загружен. Проверяем и подготавливаем…"
            : "Загрузка обновления…";
    }

    public void SetApplying()
    {
        if (_applying)
            return;
        _applying = true;
        // The download is complete: the bar runs on to 100 % instead of staying where the download stopped.
        AnimateFill(100d, 0.6);
        TitleText.Text = $"Установка 3rad {_version}";
        StatusText.Text = "Загрузка завершена. Устанавливаем, 3rad перезапустится автоматически.";
        CancelButton.IsEnabled = false;
        CancelButton.Content = "Установка";
    }

    private double OverallPercent() => _applying ? 100d : _downloadPercent * DownloadShare / 100d;

    private void AnimateFill(double overall, double seconds)
    {
        ProgressFill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation
        {
            To = Math.Max(0, ProgressTrack.ActualWidth * overall / 100d),
            Duration = TimeSpan.FromSeconds(seconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void Tick()
    {
        if (_applying)
        {
            PercentText.Text = "100%";
            EtaText.Text = "устанавливаем…";
            return;
        }

        PercentText.Text = Math.Round(OverallPercent()).ToString("0") + "%";
        if (_downloadPercent <= 0)
        {
            EtaText.Text = "подсчёт времени…";
        }
        else
        {
            // Remaining download time from the average speed so far, plus the install step.
            var elapsed = (DateTime.UtcNow - _startedUtc).TotalSeconds;
            var downloadLeft = elapsed * (100 - _downloadPercent) / _downloadPercent;
            EtaText.Text = "осталось ~" + FormatSeconds(downloadLeft);
        }

        if (_downloadPercent < 100 && DateTime.UtcNow - _lastReportUtc > StallAfter)
            StatusText.Text = "Сервер отвечает медленно. Загрузка продолжается, окно не закрывайте.";
    }

    private static string FormatSeconds(double seconds)
    {
        var total = (int)Math.Ceiling(Math.Max(1, seconds));
        return total < 60 ? total + " с" : $"{total / 60} мин {total % 60} с";
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) =>
        CancelRequested?.Invoke(this, EventArgs.Empty);
}
