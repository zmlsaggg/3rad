using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;

namespace ThreeRad;

internal sealed class BrowserTab(string url, Button header, TextBlock headerText)
{
    public string Url { get; set; } = url;
    public string Title { get; set; } = "Новая вкладка";
    public Button Header { get; } = header;
    public TextBlock HeaderText { get; } = headerText;
    public WebView2? View { get; set; }
    public DateTime LastActiveUtc { get; set; } = DateTime.UtcNow;
}
