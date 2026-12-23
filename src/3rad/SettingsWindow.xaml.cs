using Microsoft.Win32;
using ThreeRad.Security;
using ThreeRad.Themes;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace ThreeRad;

public partial class SettingsWindow : Window
{
    private readonly BrowserSettings _settings;
    private readonly Action _applyAppearance;
    private string _selectedThemeId;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!WindowBackdrop.TryApply(this, ThemeService.IsDark(_settings.ThemeId), transient: true))
            Background = (Brush)Application.Current.Resources["WindowFallbackBackground"];
    }

    internal SettingsWindow(BrowserSettings settings, Action applyAppearance)
    {
        InitializeComponent();
        _settings = settings;
        _applyAppearance = applyAppearance;
        _selectedThemeId = settings.ThemeId;

        SearchEngineBox.SelectedValue = settings.SearchEngine;
        TrackingProtectionBox.IsChecked = settings.TrackingProtectionEnabled;
        HttpsOnlyBox.IsChecked = settings.HttpsOnlyEnabled;
        MemorySaverBox.IsChecked = settings.MemorySaverEnabled;
        MemoryIntervalBox.SelectedValue = settings.MemorySaverIdleSeconds.ToString();
        MemoryIntervalBox.IsEnabled = MemorySaverBox.IsChecked == true;
        AnimationsBox.IsChecked = settings.AnimationsEnabled;
        ThemeNameText.Text = ThemeCatalog.Get(_selectedThemeId).Name;

        MemorySaverBox.Checked += (_, _) => MemoryIntervalBox.IsEnabled = true;
        MemorySaverBox.Unchecked += (_, _) => MemoryIntervalBox.IsEnabled = false;
        ThemeStoreButton.Click += (_, _) => OpenThemeStore();
        SaveButton.Click += (_, _) => SaveAndClose();
        CancelButton.Click += (_, _) =>
        {
            DialogResult = false;
            Close();
        };
        HashFileButton.Click += async (_, _) => await HashSelectedFileAsync();
    }

    private void OpenThemeStore()
    {
        var store = new ThemeStoreWindow(_selectedThemeId, AnimationsBox.IsChecked == true)
        {
            Owner = this
        };

        if (store.ShowDialog() == true)
        {
            _selectedThemeId = store.SelectedThemeId;
            ThemeNameText.Text = ThemeCatalog.Get(_selectedThemeId).Name;
        }
    }

    private void SaveAndClose()
    {
        _settings.SearchEngine = SearchEngineBox.SelectedValue as string ?? "duckduckgo";
        _settings.TrackingProtectionEnabled = TrackingProtectionBox.IsChecked == true;
        _settings.HttpsOnlyEnabled = HttpsOnlyBox.IsChecked == true;
        _settings.MemorySaverEnabled = MemorySaverBox.IsChecked == true;
        _settings.ThemeId = _selectedThemeId;
        _settings.AnimationsEnabled = AnimationsBox.IsChecked == true;

        if (int.TryParse(MemoryIntervalBox.SelectedValue as string, out var seconds))
            _settings.MemorySaverIdleSeconds = Math.Clamp(seconds, 30, 600);

        _applyAppearance();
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
