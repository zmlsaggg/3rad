using System;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Media;
using System.Windows.Threading;

namespace ThreeRad;

public partial class UpdateProgressWindow : Window
{
    public event EventHandler? CancelRequested;

    private double _progress;
    private bool _applying;
    private DateTime _lastReportUtc = DateTime.UtcNow;
    // Shows a clear note instead of a frozen bar when the download pauses for a long time.
    private readonly DispatcherTimer _stallTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public UpdateProgressWindow(string version)
    {
        InitializeComponent();
        DescriptionText.Text = $"Загружаем обновление до версии {version}.";
        ProgressTrack.SizeChanged += (_, _) => UpdateProgressFill();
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
        _stallTimer.Tick += (_, _) =>
        {
            if (!_applying && _progress < 100 && DateTime.UtcNow - _lastReportUtc > TimeSpan.FromSeconds(12))
                StatusText.Text = "Сервер отвечает медленно. Загрузка продолжается, окно не закрывайте.";
        };
        _stallTimer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _stallTimer.Stop();
        base.OnClosed(e);
    }

    public void Report(int percent)
    {
        _applying = false;
        _lastReportUtc = DateTime.UtcNow;
        ProgressTranslation.BeginAnimation(TranslateTransform.XProperty, null);
        // Progress never moves backwards, even if the updater reports a stale value.
        _progress = Math.Max(_progress, Math.Clamp(percent, 0, 100));
        UpdateProgressFill();
        PercentText.Text = _progress.ToString("0") + "%";
        StatusText.Text = _progress >= 100
            ? "Пакет загружен. Проверяем и подготавливаем…"
            : "Загрузка обновления…";
    }

    private void UpdateProgressFill()
    {
        if (_applying)
            return;
        // Animate to each new value so the bar moves smoothly instead of jumping.
        var target = Math.Max(0, ProgressTrack.ActualWidth * _progress / 100d);
        ProgressFill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation
        {
            To = target,
            Duration = TimeSpan.FromMilliseconds(450),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    public void SetApplying()
    {
        _applying = true;
        _stallTimer.Stop();
        ProgressFill.BeginAnimation(FrameworkElement.WidthProperty, null);
        ProgressFill.Width = Math.Max(48, ProgressTrack.ActualWidth * 0.34);
        ProgressTranslation.X = -ProgressFill.Width;
        var animation = new DoubleAnimation
        {
            From = -ProgressFill.Width,
            To = ProgressTrack.ActualWidth,
            Duration = TimeSpan.FromSeconds(1.1),
            RepeatBehavior = RepeatBehavior.Forever
        };
        ProgressTranslation.BeginAnimation(TranslateTransform.XProperty, animation);
        PercentText.Text = "✓";
        TitleText.Text = "Почти готово";
        DescriptionText.Text = "Обновление подготовлено. 3rad перезапустится автоматически.";
        StatusText.Text = "Завершаем установку…";
        CancelButton.IsEnabled = false;
        CancelButton.Content = "Установка";
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) =>
        CancelRequested?.Invoke(this, EventArgs.Empty);
}
