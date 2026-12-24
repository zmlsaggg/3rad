using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ThreeRad.Themes;

internal static class Motion
{
    public static bool Enabled { get; set; } = true;

    /// <summary>Fades an element in while it slides into place.</summary>
    public static void Enter(UIElement element, double offset)
    {
        if (!Enabled)
            return;

        var transform = new TranslateTransform();
        element.RenderTransform = transform;
        element.BeginAnimation(UIElement.OpacityProperty, Animate(0, 1));
        transform.BeginAnimation(TranslateTransform.YProperty, Animate(offset, 0));
    }

    private static DoubleAnimation Animate(double from, double to) =>
        new(from, to, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
}
