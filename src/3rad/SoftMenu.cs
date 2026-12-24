using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ThreeRad.Themes;

namespace ThreeRad;

/// <summary>A menu that drops from a button. The child uses the MenuCard style.</summary>
public sealed class SoftMenu : Popup
{
    // The transparent margin of MenuCard, which leaves room for its shadow.
    private const double ShadowMargin = 24;
    private const double Gap = 8;

    private static SoftMenu? _open;

    public SoftMenu()
    {
        StaysOpen = false;
        AllowsTransparency = true;
        Placement = PlacementMode.Custom;
        CustomPopupPlacementCallback = Place;
    }

    /// <summary>Lines the menu up with the right edge of the button instead of the left one.</summary>
    public bool AlignRight { get; set; }

    private FrameworkElement Button => (FrameworkElement)PlacementTarget;

    // Web pages belong to another native window, so clicking them does not close popups by itself.
    public static void CloseOpen()
    {
        if (_open is not null)
            _open.IsOpen = false;
    }

    protected override void OnOpened(EventArgs e)
    {
        _open = this;
        // The press that closes the menu must not reopen it.
        Button.IsHitTestVisible = false;
        Motion.Enter(Child, offset: -10);
        Child.Focus();
        base.OnOpened(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_open == this)
            _open = null;
        Button.IsHitTestVisible = true;
        base.OnClosed(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            IsOpen = false;
            Button.Focus();
        }

        base.OnPreviewKeyDown(e);
    }

    private CustomPopupPlacement[] Place(Size popup, Size target, Point offset)
    {
        var scale = target.Width / Button.ActualWidth;
        var x = AlignRight ? target.Width - popup.Width + ShadowMargin * scale : -ShadowMargin * scale;
        var y = target.Height + (Gap - ShadowMargin) * scale;
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }
}
