using System.Windows;
using System.Windows.Controls;

namespace ThreeRad;

public partial class SettingsWindow : Window
{
    private readonly BrowserSettings _settings;

    internal SettingsWindow(BrowserSettings settings)
    {
        InitializeComponent();
        _settings = settings;

        SearchEngineBox.SelectedValue = settings.SearchEngine;
        TrackingProtectionBox.IsChecked = settings.TrackingProtectionEnabled;
        MemorySaverBox.IsChecked = settings.MemorySaverEnabled;
        MemoryIntervalBox.SelectedValue = settings.MemorySaverIdleSeconds.ToString();
        MemoryIntervalBox.IsEnabled = MemorySaverBox.IsChecked == true;
        MemorySaverBox.Checked += (_, _) => MemoryIntervalBox.IsEnabled = true;
        MemorySaverBox.Unchecked += (_, _) => MemoryIntervalBox.IsEnabled = false;

        SaveButton.Click += (_, _) => SaveAndClose();
        CancelButton.Click += (_, _) =>
        {
            DialogResult = false;
            Close();
        };
    }

    private void SaveAndClose()
    {
        _settings.SearchEngine = SearchEngineBox.SelectedValue as string ?? "duckduckgo";
        _settings.TrackingProtectionEnabled = TrackingProtectionBox.IsChecked == true;
        _settings.MemorySaverEnabled = MemorySaverBox.IsChecked == true;

        if (int.TryParse(MemoryIntervalBox.SelectedValue as string, out var seconds))
            _settings.MemorySaverIdleSeconds = Math.Clamp(seconds, 30, 600);

        DialogResult = true;
        Close();
    }
}
