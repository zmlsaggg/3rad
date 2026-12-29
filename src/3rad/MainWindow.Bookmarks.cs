using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Services;

namespace ThreeRad;

public partial class MainWindow
{
    private static readonly double[] BrowserZoomLevels =
        [0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0];

    private Task OpenBookmarksAsync() => OpenInternalPageAsync(InternalPages.BookmarksUrl);

    private void OpenPrivateWindow()
    {
        var privateWindow = new MainWindow(privateBrowsing: true, privateStartUrl: InternalPages.StartUrl);
        privateWindow.Show();
        privateWindow.Activate();
    }

    private void ApplyUiScale()
    {
        if (WindowDragRegion is null || ToolbarBorder is null)
            return;

        var scale = Math.Clamp(_settings.UiScale, 0.85, 1.25);
        WindowDragRegion.LayoutTransform = new ScaleTransform(scale, scale);
        ToolbarBorder.LayoutTransform = new ScaleTransform(scale, scale);
        BookmarksBarContainer.LayoutTransform = new ScaleTransform(scale, scale);
        if (WindowChrome.GetWindowChrome(this) is { } chrome)
            chrome.CaptionHeight = 44 * scale;
    }

    private const int MaxRememberedZooms = 200;

    /// <summary>Zoom is kept per site like Firefox does. Private windows keep nothing on disk.</summary>
    private void RememberSiteZoom(double factor)
    {
        if (_isPrivateBrowsing || _activeTab?.View?.CoreWebView2 is not { } core ||
            !BrowserHistoryStore.IsWebUrl(core.Source) || !Uri.TryCreate(core.Source, UriKind.Absolute, out var uri))
            return;

        var host = uri.Host;
        _settings.SiteZoom.Remove(host);
        if (Math.Abs(factor - 1.0) > 0.001)
        {
            _settings.SiteZoom[host] = factor;
            while (_settings.SiteZoom.Count > MaxRememberedZooms)
                _settings.SiteZoom.Remove(_settings.SiteZoom.Keys.First());
        }
        _settings.Save(SettingsPath);
    }

    /// <summary>On each finished page of a web address: the zoom remembered for that site, or 100%.</summary>
    private void ApplySiteZoom(BrowserTab tab, CoreWebView2 core)
    {
        if (tab.View is null || !BrowserHistoryStore.IsWebUrl(core.Source) ||
            !Uri.TryCreate(core.Source, UriKind.Absolute, out var uri))
            return;

        var factor = !_isPrivateBrowsing && _settings.SiteZoom.TryGetValue(uri.Host, out var saved) ? saved : 1.0;
        if (Math.Abs(tab.View.ZoomFactor - factor) > 0.001)
            tab.View.ZoomFactor = factor;
    }

    private void ChangePageZoom(int direction)
    {
        if (_activeTab?.View is not { } view)
            return;

        var current = view.ZoomFactor;
        var target = 1.0;
        if (direction > 0)
            target = BrowserZoomLevels.FirstOrDefault(value => value > current + 0.001, BrowserZoomLevels[^1]);
        else if (direction < 0)
            target = BrowserZoomLevels.LastOrDefault(value => value < current - 0.001, BrowserZoomLevels[0]);

        view.ZoomFactor = target;
        RememberSiteZoom(target);
        ZoomToastText.Text = target.ToString("0.##", CultureInfo.InvariantCulture) + "x";
        ZoomToastPopup.IsOpen = true;
        _zoomToastTimer.Stop();
        _zoomToastTimer.Start();
    }

    private void ToggleCurrentBookmark()
    {
        if (_isPrivateBrowsing || _activeTab is null)
            return;

        var url = _activeTab.View?.CoreWebView2?.Source ?? _activeTab.Url;
        if (!BrowserHistoryStore.IsWebUrl(url))
            return;

        var existing = _bookmarkStore.FindForUrl(url);
        if (existing is not null)
        {
            _bookmarkStore.Delete(existing.Id);
        }
        else
        {
            var title = string.IsNullOrWhiteSpace(_activeTab.Title)
                ? new Uri(url).IdnHost
                : _activeTab.Title;
            _bookmarkStore.AddOrUpdate(title, url);
        }

        RefreshBookmarksBar();
        UpdateCurrentBookmarkButton();
        SendBookmarksState();
    }

    private void AddCurrentPageToBookmarks()
    {
        if (_isPrivateBrowsing)
            return;

        var activeUrl = _activeTab?.View?.CoreWebView2?.Source ?? _activeTab?.Url;
        var url = BrowserHistoryStore.IsWebUrl(activeUrl ?? string.Empty)
            ? activeUrl!
            : _lastExternalUrl;
        if (string.IsNullOrWhiteSpace(url) || !BrowserHistoryStore.IsWebUrl(url))
            return;

        var sourceTab = _tabs.FirstOrDefault(tab =>
            string.Equals(tab.Url, url, StringComparison.OrdinalIgnoreCase));
        var title = sourceTab is null || string.IsNullOrWhiteSpace(sourceTab.Title)
            ? new Uri(url).IdnHost
            : sourceTab.Title;
        _bookmarkStore.AddOrUpdate(title, url);
        RefreshBookmarksBar();
        UpdateCurrentBookmarkButton();
        SendBookmarksState();
    }

    /// <summary>
    /// Bookmark ribbon (Lucide "bookmark", ISC licence): outline when the page is not saved,
    /// filled when it is. Vector, so it does not depend on which font has the glyph.
    /// </summary>
    private System.Windows.Shapes.Path CreateBookmarkIcon(bool filled)
    {
        var icon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M19 21l-7-4-7 4V5a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2v16z"),
            Width = 17,
            Height = 17,
            Stretch = Stretch.Uniform,
            StrokeThickness = 2.2,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        icon.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, "AppForeground");
        if (filled)
            icon.SetResourceReference(System.Windows.Shapes.Path.FillProperty, "AppForeground");
        else
            icon.Fill = Brushes.Transparent;
        return icon;
    }

    private void UpdateCurrentBookmarkButton()
    {
        if (BookmarkCurrentButton is null)
            return;

        if (_isPrivateBrowsing)
        {
            BookmarkCurrentButton.Visibility = Visibility.Collapsed;
            return;
        }

        BookmarkCurrentButton.Visibility = Visibility.Visible;
        var url = _activeTab?.View?.CoreWebView2?.Source ?? _activeTab?.Url ?? string.Empty;
        var saved = BrowserHistoryStore.IsWebUrl(url) && _bookmarkStore.FindForUrl(url) is not null;
        BookmarkCurrentButton.Content = CreateBookmarkIcon(saved);
        BookmarkCurrentButton.ToolTip = saved ? "Удалить из закладок" : "Добавить в закладки";
    }

    private void RefreshBookmarksBar()
    {
        if (BookmarksBar is null || BookmarksBarContainer is null)
            return;

        BookmarksBar.Children.Clear();
        if (_isPrivateBrowsing || !_settings.ShowBookmarksBar)
        {
            BookmarksBarContainer.Visibility = Visibility.Collapsed;
            return;
        }

        var bookmarks = _bookmarkStore.GetAll();
        foreach (var bookmark in bookmarks.Take(30))
        {
            var buttonContent = new StackPanel { Orientation = Orientation.Horizontal };
            var iconPath = _faviconStore.GetFilePath(bookmark.Url);
            if (iconPath is not null)
            {
                try
                {
                    var icon = new BitmapImage();
                    icon.BeginInit();
                    icon.UriSource = new Uri(iconPath, UriKind.Absolute);
                    icon.CacheOption = BitmapCacheOption.OnLoad;
                    icon.DecodePixelWidth = 24;
                    icon.EndInit();
                    buttonContent.Children.Add(new Image
                    {
                        Source = icon,
                        Width = 16,
                        Height = 16,
                        Margin = new Thickness(0, 0, 6, 0),
                        Stretch = Stretch.Uniform,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                catch
                {
                    // Show the bookmark title if the cached icon cannot be decoded.
                }
            }

            buttonContent.Children.Add(new TextBlock
            {
                Text = bookmark.Title,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            var button = new Button
            {
                Style = (Style)FindResource("ToolbarButton"),
                Content = buttonContent,
                ToolTip = bookmark.Url,
                Height = 28,
                MaxWidth = 190,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 5, 0),
                FontSize = 11.5
            };
            button.Click += async (_, _) => await CreateTabAsync(bookmark.Url);
            BookmarksBar.Children.Add(button);
        }

        if (bookmarks.Count > 0)
        {
            var more = new Button
            {
                Style = (Style)FindResource("ToolbarButton"),
                Content = "Все закладки",
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 11.5,
                ToolTip = "Открыть менеджер закладок"
            };
            more.Click += async (_, _) => await OpenBookmarksAsync();
            BookmarksBar.Children.Add(more);
        }

        BookmarksBarContainer.Visibility = bookmarks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private string BuildBookmarksState() => JsonSerializer.Serialize(new
    {
        type = "state",
        items = _bookmarkStore.GetAll().Select(bookmark => new
        {
            bookmark.Id,
            bookmark.Title,
            bookmark.Url,
            bookmark.CreatedUtc,
            bookmark.ModifiedUtc,
            bookmark.IsDeleted,
            iconDataUrl = _faviconStore.GetDataUrl(bookmark.Url)
        }).ToArray()
    }, JsonSerializerOptions.Web);

    private void SendBookmarksState()
    {
        var json = BuildBookmarksState();
        foreach (var tab in _tabs)
        {
            if (tab.View?.CoreWebView2 is { } core && InternalPages.IsBookmarks(core.Source))
                core.PostWebMessageAsJson(json);
        }
    }

    private async Task HandleBookmarksMessageAsync(CoreWebView2 core, string json)
    {
        if (_isPrivateBrowsing)
            return;

        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        if (!root.TryGetProperty("type", out var typeElement) || typeElement.GetString() is not { } type)
            return;

        switch (type)
        {
            case "ready":
                core.PostWebMessageAsJson(BuildBookmarksState());
                break;
            case "addCurrent":
                AddCurrentPageToBookmarks();
                break;
            case "open":
                if (root.TryGetProperty("url", out var urlElement) &&
                    urlElement.GetString() is { } url && BrowserHistoryStore.IsWebUrl(url))
                    await CreateTabAsync(url);
                break;
            case "export":
                ExportBookmarks();
                break;
            case "import":
                ImportBookmarks();
                break;
            case "delete":
                if (root.TryGetProperty("id", out var deleteId) && deleteId.GetString() is { } id)
                    _bookmarkStore.Delete(id);
                break;
            case "rename":
                if (root.TryGetProperty("id", out var renameId) && renameId.GetString() is { } renameKey &&
                    root.TryGetProperty("title", out var titleElement))
                    _bookmarkStore.Rename(renameKey, titleElement.GetString() ?? string.Empty);
                break;
        }

        RefreshBookmarksBar();
        UpdateCurrentBookmarkButton();
        SendBookmarksState();
    }
}
