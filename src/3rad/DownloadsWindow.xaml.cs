using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace ThreeRad;

public partial class DownloadsWindow : Window
{
    private readonly string _downloadsPath;

    internal DownloadsWindow(ObservableCollection<BrowserDownloadItem> items, string downloadsPath)
    {
        InitializeComponent();
        _downloadsPath = downloadsPath;
        DownloadsList.ItemsSource = items;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_downloadsPath);
        Process.Start(new ProcessStartInfo
        {
            FileName = _downloadsPath,
            UseShellExecute = true
        });
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (GetItem(sender) is not { CanOpen: true } item)
            return;

        Process.Start(new ProcessStartInfo
        {
            FileName = item.FilePath,
            UseShellExecute = true
        });
    }

    private void RevealFile_Click(object sender, RoutedEventArgs e)
    {
        if (GetItem(sender) is not { } item)
            return;

        if (File.Exists(item.FilePath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{item.FilePath}\"",
                UseShellExecute = true
            });
            return;
        }

        var directory = Path.GetDirectoryName(item.FilePath);
        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
    }

    private static BrowserDownloadItem? GetItem(object sender) =>
        (sender as FrameworkElement)?.DataContext as BrowserDownloadItem;
}
