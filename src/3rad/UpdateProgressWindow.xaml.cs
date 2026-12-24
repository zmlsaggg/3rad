using System;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Media;

namespace ThreeRad;

public partial class UpdateProgressWindow : Window
{
    public event EventHandler? CancelRequested;

    private double _progress;
    private bool _applying;

    public UpdateProgressWindow(string version)
    {
        InitializeComponent();
        DescriptionText.Text = $"Загружаем обновление до версии {version}.";
        ProgressTrack.SizeChanged += (_, _) => UpdateProgressFill();
    }

    public void Report(int percent)
    {
        _applying = false;
        ProgressTranslation.BeginAnimation(TranslateTransform.XProperty, null);
        _progress = Math.Clamp(percent, 0, 100);
        UpdateProgressFill();
        PercentText.Text = _progress.ToString("0") + "%";
        StatusText.Text = _progress >= 100
            ? "Пакет загружен. Проверяем и подготавливаем…"
            : "Загрузка обновления…";
    }

    private void UpdateProgressFill()
    {
        if (!_applying)
            ProgressFill.Width = Math.Max(0, ProgressTrack.ActualWidth * _progress / 100d);
    }

    public void SetApplying()
    {
        _applying = true;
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
