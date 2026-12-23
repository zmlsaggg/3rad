using System.Windows.Media;

namespace ThreeRad.Themes;

internal sealed record BrowserTheme(
    string Id,
    string Name,
    string Description,
    Color AppBackground,
    Color TabStripBackground,
    Color ToolbarBackground,
    Color AddressBackground,
    Color Text,
    Color MutedText,
    Color Accent,
    Color Border,
    Color Hover,
    Color Pressed,
    Color InactiveTab,
    Color PreviewStart,
    Color PreviewEnd);
