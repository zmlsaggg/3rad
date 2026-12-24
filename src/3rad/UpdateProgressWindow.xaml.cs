using System;
using System.Windows;

namespace ThreeRad;

public partial class UpdateProgressWindow : Window
{
    public event EventHandler? CancelRequested;

    public UpdateProgressWindow(string version)
    {
        InitializeComponent();
        DescriptionText.Text = $"Загружаем обновление до версии {version}.";
    }

    public void Report(int percent)
    {
        var value = Math.Clamp(percent, 0, 100);
        UpdateProgress.IsIndeterminate = false;
        UpdateProgress.Value = value;
        PercentText.Text = value + "%";
        StatusText.Text = value >= 100 ? "Пакет загружен. Проверяем и подготавливаем…" : "Загрузка обновления…";
    }

    public void SetApplying()
    {
        UpdateProgress.IsIndeterminate = true;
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
