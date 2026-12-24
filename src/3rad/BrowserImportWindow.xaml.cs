using System.IO;
using ThreeRad.Services;
using Microsoft.Win32;
using System.Windows;

namespace ThreeRad;

public partial class BrowserImportWindow : Window
{
    private readonly Func<BrowserImportRequest, Task<string>> _import;
    private string? _passwordCsvPath;
    private string? _extensionManifestPath;

    internal BrowserImportWindow(
        IReadOnlyList<BrowserProfileInfo> sources,
        Func<BrowserImportRequest, Task<string>> import)
    {
        InitializeComponent();
        _import = import;
        SourcePicker.ItemsSource = sources;
        if (sources.Count > 0)
            SourcePicker.SelectedIndex = 0;
        else
        {
            SourcePicker.Visibility = Visibility.Collapsed;
            NoSourcesText.Visibility = Visibility.Visible;
        }
    }

    private void SelectCsv_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите CSV-файл с экспортированными паролями",
            Filter = "CSV-файлы (*.csv)|*.csv|Все файлы (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        _passwordCsvPath = dialog.FileName;
        CsvStatus.Text = Path.GetFileName(_passwordCsvPath);
        PasswordsCheck.IsChecked = true;
    }

    private void SelectExtensionManifest_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите manifest.json распакованного Web Extension",
            Filter = "manifest.json|manifest.json|Все файлы (*.*)|*.*",
            FileName = "manifest.json",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        _extensionManifestPath = dialog.FileName;
        ExtensionManifestStatus.Text = Path.GetFileName(Path.GetDirectoryName(_extensionManifestPath)) + " · manifest.json";
        ExtensionsCheck.IsChecked = true;
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var request = new BrowserImportRequest(
            SourcePicker.SelectedItem as BrowserProfileInfo,
            HistoryCheck.IsChecked == true,
            CookiesCheck.IsChecked == true,
            PasswordsCheck.IsChecked == true,
            _passwordCsvPath,
            ExtensionsCheck.IsChecked == true,
            _extensionManifestPath);

        if (!request.IncludeHistory && !request.IncludeCookies && !request.IncludePasswords && !request.IncludeExtensions)
        {
            StatusText.Text = "Выберите хотя бы один тип данных.";
            return;
        }

        ImportButton.IsEnabled = false;
        ImportProgress.Visibility = Visibility.Visible;
        ImportProgress.IsIndeterminate = true;
        StatusText.Text = "Читаем профиль и переносим данные…";

        try
        {
            StatusText.Text = await _import(request);
            ImportProgress.IsIndeterminate = false;
            ImportProgress.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не удалось выполнить импорт: " + ex.Message;
            ImportProgress.IsIndeterminate = false;
            ImportProgress.Visibility = Visibility.Collapsed;
        }
        finally
        {
            ImportButton.IsEnabled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
