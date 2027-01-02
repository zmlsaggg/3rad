using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using ThreeRad.Services;

namespace ThreeRad;

/// <summary>
/// The downloads flyout under the toolbar button: the latest downloads with open and show-in-folder actions,
/// and a button to the full downloads page. It closes on a click elsewhere.
/// </summary>
public partial class MainWindow
{
    private const int DownloadsFlyoutRows = 6;
    private Popup? _downloadsFlyout;
    private bool _downloadsWasOpen;

    private void ToggleDownloadsFlyout()
    {
        if (_downloadsFlyout is { IsOpen: true })
        {
            _downloadsFlyout.IsOpen = false;
            return;
        }

        _downloadsFlyout ??= new Popup
        {
            PlacementTarget = DownloadsButton,
            Placement = PlacementMode.Custom,
            StaysOpen = false,
            AllowsTransparency = true,
            // Right-aligned to the button, just below it.
            CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
                [new CustomPopupPlacement(new Point(targetSize.Width - popupSize.Width, targetSize.Height + 6), PopupPrimaryAxis.Horizontal)]
        };
        RebuildDownloadsFlyout();
        _downloadsFlyout.IsOpen = true;
    }

    private void RebuildDownloadsFlyout()
    {
        if (_downloadsFlyout is null)
            return;

        var panel = new StackPanel { Width = 360 };
        panel.Children.Add(new TextBlock
        {
            Text = "Загрузки",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(4, 2, 4, 8),
            Foreground = (Brush)FindResource("AppForeground")
        });

        var recent = _downloadItems.Take(DownloadsFlyoutRows).ToArray();
        if (recent.Length == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Загрузок пока нет",
                Margin = new Thickness(4, 4, 4, 8),
                Foreground = (Brush)FindResource("MutedForeground")
            });
        }
        foreach (var item in recent)
            panel.Children.Add(BuildDownloadsFlyoutRow(item));

        var all = FlyoutTextButton("Все загрузки");
        all.HorizontalAlignment = HorizontalAlignment.Stretch;
        all.Margin = new Thickness(0, 8, 0, 0);
        all.Click += async (_, _) =>
        {
            _downloadsFlyout!.IsOpen = false;
            await OpenDownloadsAsync();
        };
        panel.Children.Add(all);

        var flyoutRoot = new Border
        {
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(10),
            Background = (Brush)FindResource("PopupBackground"),
            BorderBrush = (Brush)FindResource("StrokeBrush"),
            BorderThickness = new Thickness(1),
            Child = panel
        };
        // The popup takes its font from its placement target, the Downloads button, whose toolbar style sets the
        // icon font. Text in this panel would then show boxes for Cyrillic, so the UI font is set on the panel itself.
        TextElement.SetFontFamily(flyoutRoot, new FontFamily("Segoe UI"));
        _downloadsFlyout.Child = flyoutRoot;
    }

    /// <summary>
    /// A text button for the flyout. The toolbar style is an icon button (icon font, 36x36), so text buttons
    /// take the UI font and an automatic size, otherwise Cyrillic shows as boxes and the labels are cut.
    /// </summary>
    private Button FlyoutTextButton(string text, bool enabled = true) => new()
    {
        Content = text,
        Style = (Style)FindResource("ToolbarButton"),
        FontFamily = new FontFamily("Segoe UI"),
        FontSize = 12,
        Width = double.NaN,
        Height = double.NaN,
        MinWidth = 0,
        Padding = new Thickness(10, 4, 10, 4),
        Margin = new Thickness(6, 0, 0, 0),
        IsEnabled = enabled,
        Foreground = (Brush)FindResource("AppForeground")
    };

    private UIElement BuildDownloadsFlyoutRow(BrowserDownloadItem item)
    {
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var open = FlyoutTextButton("Открыть", item.CanOpen);
        open.Click += (_, _) =>
        {
            _downloadsFlyout!.IsOpen = false;
            OpenDownloadFile(item);
        };
        var show = FlyoutTextButton("Показать", item.CanReveal);
        show.Click += (_, _) => RevealDownloadFile(item);
        actions.Children.Add(open);
        actions.Children.Add(show);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = item.FileName,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)FindResource("AppForeground")
        });
        text.Children.Add(new TextBlock
        {
            Text = item.StatusText + (string.IsNullOrEmpty(item.DetailText) ? "" : " · " + item.DetailText),
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (Brush)FindResource("MutedForeground")
        });

        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(actions);
        row.Children.Add(text);
        return row;
    }

    /// <summary>Opens a finished download with the file's default program.</summary>
    private void OpenDownloadFile(BrowserDownloadItem item)
    {
        if (!item.CanOpen)
        {
            ShowNotice("Файл ещё не готов");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo { FileName = item.FilePath, UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            CrashLog.Write("download open", ex);
            DialogWindow.Show(this, "Файл не открыт",
                "Windows не смогла открыть файл.\n\n" + ex.Message, accept: "Понятно");
        }
    }

    /// <summary>Selects the file in Explorer, or opens its folder when the file is gone.</summary>
    private void RevealDownloadFile(BrowserDownloadItem item)
    {
        try
        {
            if (File.Exists(item.FilePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{item.FilePath}\"",
                    UseShellExecute = true
                });
            }
            else if (Path.GetDirectoryName(item.FilePath) is { } folder && Directory.Exists(folder))
            {
                Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            CrashLog.Write("download reveal", ex);
        }
    }
}
