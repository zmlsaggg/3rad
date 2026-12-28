using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using ThreeRad.Services;

namespace ThreeRad;

// Small everyday tools: print or save as PDF, search open tabs, bookmark files in the standard HTML format.
public partial class MainWindow
{
    /// <summary>Opens the WebView2 print dialog. "Save as PDF" is one of its printers.</summary>
    private void PrintPage(CoreWebView2? core)
    {
        if (core is null || !BrowserHistoryStore.IsWebUrl(core.Source))
            return;
        core.ShowPrintUI(CoreWebView2PrintDialogKind.Browser);
    }

    private sealed record TabChoice(BrowserTab Tab, string Label);

    /// <summary>Find an open tab by its title or address and switch to it.</summary>
    private void ShowTabSearch()
    {
        var search = new TextBox { Margin = new Thickness(10), Padding = new Thickness(8, 6, 8, 6), FontSize = 14 };
        var list = new ListBox
        {
            Margin = new Thickness(10, 0, 10, 10),
            BorderThickness = new Thickness(0),
            DisplayMemberPath = nameof(TabChoice.Label),
            FontSize = 13
        };
        list.SetResourceReference(Control.BackgroundProperty, "ItemBackground");
        list.SetResourceReference(Control.ForegroundProperty, "AppForeground");

        void Fill()
        {
            var query = search.Text.Trim();
            list.Items.Clear();
            foreach (var tab in _tabs)
            {
                var title = string.IsNullOrWhiteSpace(tab.Title) ? tab.Url : tab.Title;
                if (query.Length > 0 && !title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !tab.Url.Contains(query, StringComparison.OrdinalIgnoreCase))
                    continue;
                list.Items.Add(new TabChoice(tab, title));
            }
            if (list.Items.Count > 0)
                list.SelectedIndex = 0;
        }

        var window = new Window
        {
            Title = "Поиск по вкладкам",
            Width = 520,
            Height = 420,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            Content = new DockPanel { Children = { search, list } }
        };
        DockPanel.SetDock(search, Dock.Top);
        window.SetResourceReference(Window.BackgroundProperty, "PageBackground");
        window.SetResourceReference(Window.ForegroundProperty, "AppForeground");

        TabChoice? chosen = null;
        void Choose()
        {
            if (list.SelectedItem is TabChoice choice)
            {
                chosen = choice;
                window.Close();
            }
        }

        search.TextChanged += (_, _) => Fill();
        search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && list.Items.Count > 0)
            {
                list.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                Choose();
                e.Handled = true;
            }
        };
        list.MouseDoubleClick += (_, _) => Choose();
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Choose();
                e.Handled = true;
            }
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                window.Close();
        };
        window.Loaded += (_, _) => search.Focus();
        Fill();
        window.ShowDialog();

        if (chosen is { } selected && _tabs.Contains(selected.Tab))
            _ = ActivateTabAsync(selected.Tab);
    }

    /// <summary>Writes all bookmarks as the standard "Netscape Bookmark" HTML file that Chrome, Edge, Firefox and others read.</summary>
    private void ExportBookmarks()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Экспорт закладок",
            FileName = "3rad-bookmarks.html",
            Filter = "Закладки HTML|*.html",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE NETSCAPE-Bookmark-file-1>\n<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">\n");
        sb.Append("<TITLE>Bookmarks</TITLE>\n<H1>Bookmarks</H1>\n<DL><p>\n");
        foreach (var bookmark in _bookmarkStore.GetAll())
        {
            var added = new DateTimeOffset(bookmark.CreatedUtc).ToUnixTimeSeconds();
            sb.Append($"    <DT><A HREF=\"{WebUtility.HtmlEncode(bookmark.Url)}\" ADD_DATE=\"{added}\">" +
                      $"{WebUtility.HtmlEncode(bookmark.Title)}</A>\n");
        }
        sb.Append("</DL><p>\n");
        File.WriteAllText(dialog.FileName, sb.ToString(), new UTF8Encoding(false));
        DialogWindow.Show(this, "Закладки экспортированы", $"Файл сохранён:\n{dialog.FileName}", accept: "Понятно");
    }

    /// <summary>Reads bookmarks from a browser's HTML export. Existing bookmarks with the same address are kept.</summary>
    private void ImportBookmarks()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт закладок",
            Filter = "Закладки HTML|*.html;*.htm",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
            return;

        string html;
        try
        {
            html = File.ReadAllText(dialog.FileName);
        }
        catch (IOException ex)
        {
            DialogWindow.Show(this, "Импорт не выполнен", ex.Message, accept: "Понятно");
            return;
        }

        var now = DateTime.UtcNow;
        var imported = new List<BrowserBookmark>();
        foreach (Match match in AnchorPattern().Matches(html))
        {
            var url = WebUtility.HtmlDecode(match.Groups["href"].Value).Trim();
            var title = WebUtility.HtmlDecode(StripTags(match.Groups["title"].Value)).Trim();
            if (!BrowserHistoryStore.IsWebUrl(url))
                continue;
            imported.Add(new BrowserBookmark(
                Guid.NewGuid().ToString("N"),
                string.IsNullOrWhiteSpace(title) ? url : title,
                url,
                now,
                now));
        }

        _bookmarkStore.Import(imported);
        RefreshBookmarksBar();
        UpdateCurrentBookmarkButton();
        SendBookmarksState();
        DialogWindow.Show(this, "Закладки импортированы",
            $"Найдено ссылок: {imported.Count}. Закладки с одинаковым адресом не дублируются.", accept: "Понятно");
    }

    private static string StripTags(string html) => Regex.Replace(html, "<[^>]+>", string.Empty);

    [GeneratedRegex("<A\\s[^>]*?HREF=\"(?<href>[^\"]+)\"[^>]*>(?<title>.*?)</A>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AnchorPattern();
}
