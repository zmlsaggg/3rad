using System.Windows.Controls;
using System.Windows.Media;

namespace ThreeRad;

internal sealed class BrowserTab
{
    public BrowserTab(string url)
    {
        Url = url;
        LastActiveUtc = DateTime.UtcNow;
    }

    public string Url { get; set; }
    public string Title { get; set; } = "Новая вкладка";
    public Microsoft.Web.WebView2.Wpf.WebView2? View { get; set; }
    public Border? Header { get; set; }
    public TextBlock? HeaderText { get; set; }
    public DateTime LastActiveUtc { get; set; }
    public bool NeedsRestore { get; set; }
    public CancellationTokenSource? SearchCancellation { get; set; }
    public string? SearchRequestId { get; set; }
    public string? CurrentSearchQuery { get; set; }
}
