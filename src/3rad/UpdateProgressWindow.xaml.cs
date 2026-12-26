using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ThreeRad;

public partial class UpdateProgressWindow : Window
{
    // The bar shows one overall 0-100% scale: the download fills the first part,
    // the install step fills the rest over an estimated time.
    private const double DownloadShare = 85d;
    private const double InstallSeconds = 12d;
    private static readonly TimeSpan StallAfter = TimeSpan.FromSeconds(12);

    public event EventHandler? CancelRequested;

    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private double _downloadPercent;
    private DateTime _lastReportUtc = DateTime.UtcNow;
    private DateTime? _applyStartedUtc;
    private bool _applying;

    public UpdateProgressWindow(string version)
    {
        InitializeComponent();
        DescriptionText.Text = $"Загружаем обновление до версии {version}.";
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
        _applyStartedUtc = DateTime.UtcNow;
        var from = OverallPercent();
        ProgressFill.BeginAnimation(FrameworkElement.WidthProperty, null);
        ProgressFill.Width = Math.Max(0, ProgressTrack.ActualWidth * from / 100d);
        ProgressFill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation
        {
            From = ProgressFill.Width,
            To = ProgressTrack.ActualWidth,
            Duration = TimeSpan.FromSeconds(InstallSeconds),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });
        TitleText.Text = "Почти готово";
        DescriptionText.Text = "Обновление подготовлено. 3rad перезапустится автоматически.";
        StatusText.Text = "Устанавливаем обновление…";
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
        if (_applying && _applyStartedUtc is { } applyStart)
        {
            var elapsed = (DateTime.UtcNow - applyStart).TotalSeconds;
            var fraction = Math.Clamp(elapsed / InstallSeconds, 0, 1);
            PercentText.Text = Math.Round(DownloadShare + (100 - DownloadShare) * fraction).ToString("0") + "%";
            EtaText.Text = fraction >= 1 ? "почти готово" : "осталось ~" + FormatSeconds(InstallSeconds * (1 - fraction));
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
            EtaText.Text = "осталось ~" + FormatSeconds(downloadLeft + InstallSeconds);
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
