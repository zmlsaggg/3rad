using Microsoft.Win32;
using ThreeRad.Security;
using System.IO;
using System.Windows;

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
        HttpsOnlyBox.IsChecked = settings.HttpsOnlyEnabled;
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
        HashFileButton.Click += async (_, _) => await HashSelectedFileAsync();
    }

    private void SaveAndClose()
    {
        _settings.SearchEngine = SearchEngineBox.SelectedValue as string ?? "duckduckgo";
        _settings.TrackingProtectionEnabled = TrackingProtectionBox.IsChecked == true;
        _settings.HttpsOnlyEnabled = HttpsOnlyBox.IsChecked == true;
        _settings.MemorySaverEnabled = MemorySaverBox.IsChecked == true;

        if (int.TryParse(MemoryIntervalBox.SelectedValue as string, out var seconds))
            _settings.MemorySaverIdleSeconds = Math.Clamp(seconds, 30, 600);

        DialogResult = true;
        Close();
    }

    private async Task HashSelectedFileAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите файл для проверки",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
            return;

        HashFileButton.IsEnabled = false;
        HashResultsBox.Text = "Вычисление BLAKE3 и SHA-256…";
        try
        {
            var path = dialog.FileName;
            var blake3 = await BrowserCrypto.HashFileBlake3Async(path);
            var sha256 = await BrowserCrypto.HashFileSha256Async(path);

            HashResultsBox.Text =
                "Файл: " + Path.GetFileName(path) + Environment.NewLine +
                "BLAKE3: " + blake3 + Environment.NewLine +
                "SHA-256: " + sha256;
        }
        catch (Exception ex)
        {
            HashResultsBox.Text = "Не удалось вычислить хеш: " + ex.Message;
        }
        finally
        {
            HashFileButton.IsEnabled = true;
        }
    }
}
