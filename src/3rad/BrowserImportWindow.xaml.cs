using System.IO;
using ThreeRad.Services;
using Microsoft.Win32;
using System.Windows;

namespace ThreeRad;

public partial class BrowserImportWindow : Window
{
    private readonly Func<BrowserImportRequest, Task<string>> _import;
    private readonly Func<string, Task<string>> _importCookiesJson;
    private readonly Func<Task<string>> _exportCookiesJson;
    private string? _passwordCsvPath;
    private string? _extensionManifestPath;

    internal BrowserImportWindow(
        IReadOnlyList<BrowserProfileInfo> sources,
        Func<BrowserImportRequest, Task<string>> import,
        Func<string, Task<string>> importCookiesJson,
        Func<Task<string>> exportCookiesJson)
    {
        InitializeComponent();
        _import = import;
        _importCookiesJson = importCookiesJson;
        _exportCookiesJson = exportCookiesJson;
        SourcePicker.ItemsSource = sources;
        if (sources.Count > 0)
            SourcePicker.SelectedIndex = 0;
        else
        {
            SourcePicker.Visibility = Visibility.Collapsed;
            NoSourcesText.Visibility = Visibility.Visible;
        }
    }

    private async void ImportCookiesJson_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите JSON-файл с cookies",
            Filter = "JSON-файлы (*.json)|*.json|Все файлы (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
            return;

        ImportCookiesJsonButton.IsEnabled = false;
        ExportCookiesJsonButton.IsEnabled = false;
        CookieJsonStatus.Text = "Читаем JSON и добавляем cookies в профиль 3rad…";
        try
        {
            CookieJsonStatus.Text = await _importCookiesJson(dialog.FileName);
        }
        catch (Exception ex)
        {
            CookieJsonStatus.Text = "Не удалось импортировать JSON: " + ex.Message;
        }
        finally
        {
            ImportCookiesJsonButton.IsEnabled = true;
            ExportCookiesJsonButton.IsEnabled = true;
        }
    }

    private async void ExportCookiesJson_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Экспортировать cookies 3rad в JSON",
            Filter = "JSON-файлы (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            FileName = "3rad-cookies.json",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        ImportCookiesJsonButton.IsEnabled = false;
        ExportCookiesJsonButton.IsEnabled = false;
        CookieJsonStatus.Text = "Собираем cookies из профиля 3rad…";
        try
        {
            var json = await _exportCookiesJson();
            await File.WriteAllTextAsync(dialog.FileName, json, new System.Text.UTF8Encoding(false));
            CookieJsonStatus.Text = $"Экспортировано в {Path.GetFileName(dialog.FileName)}. Файл содержит активные сессии.";
        }
        catch (Exception ex)
        {
            CookieJsonStatus.Text = "Не удалось экспортировать JSON: " + ex.Message;
        }
        finally
        {
            ImportCookiesJsonButton.IsEnabled = true;
            ExportCookiesJsonButton.IsEnabled = true;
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
