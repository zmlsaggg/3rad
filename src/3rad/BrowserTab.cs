using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ThreeRad;

/// <summary>One tab in the saved session: its address and the title it had when the session was saved.</summary>
internal sealed record SavedTab(string Url, string? Title);

internal sealed class BrowserTab(string url, Button header, TextBlock headerText)
{
    /// <summary>Title of a tab whose page has not reported one yet.</summary>
    public const string NewTabTitle = "Новая вкладка";

    public string Url { get; set; } = url;
    public string? AddressOverride { get; set; }
    public string? PendingNavigation { get; set; }
    public string Title { get; set; } = NewTabTitle;
    public Button Header { get; } = header;
    public TextBlock HeaderText { get; } = headerText;
    public WebView2CompositionControl? View { get; set; }

    /// <summary>Pinned tabs sit at the start of the bar, narrow, with only the icon.</summary>
    public bool IsPinned { get; set; }
    public Image? FaviconImage { get; set; }
    /// <summary>True while the page is loading; the reload button turns while it is.</summary>
    public bool IsLoading { get; set; }
    /// <summary>Outline colour taken from the site icon; null when the icon is neutral or missing.</summary>
    public System.Windows.Media.Brush? AccentBrush { get; set; }
    /// <summary>True when the page background is dark; the outline then stays neutral.</summary>
    public bool PageIsDark { get; set; }
    public TextBlock? FallbackIcon { get; set; }
    public Button? CloseButton { get; set; }

    /// <summary>Header indicators: sound (mute toggle), microphone and camera in use.</summary>
    public Button? AudioButton { get; set; }
    public TextBlock? MicIcon { get; set; }
    public TextBlock? CamIcon { get; set; }
    public bool MicActive { get; set; }
    public bool CamActive { get; set; }

    /// <summary>Last captured thumbnail of the page, shown on hover. Null until the page has painted once.</summary>
    public System.Windows.Media.Imaging.BitmapSource? Preview { get; set; }

    /// <summary>The tab to return to when this one closes, for tabs opened by a page.</summary>
    public BrowserTab? Opener { get; init; }

    /// <summary>Hands the new browser view to the page that opened this tab, instead of navigating it.</summary>
    public Action<CoreWebView2>? AttachToOpener { get; set; }

    /// <summary>True after the first document has reached the DOM or navigation completion.</summary>
    public bool HasCompletedFirstNavigation { get; set; }

    /// <summary>True after the page's renderer process exited, until it is reloaded.</summary>
    public bool Crashed { get; set; }

    /// <summary>True when the browser process behind this tab's control died. The control is replaced when the tab is selected.</summary>
    public bool ViewLost { get; set; }

    public DateTime LastActiveUtc { get; set; } = DateTime.UtcNow;
}
