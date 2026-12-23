using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ThreeRad.Themes;

/// <summary>
/// Uses native Windows 11 DWM materials without a custom blur loop or third-party
/// window framework. Returns false on unsupported Windows builds so callers can
/// retain their opaque theme background.
/// </summary>
internal static class WindowBackdrop
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmSystemBackdropMainWindow = 2;
    private const int DwmSystemBackdropTransientWindow = 3;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd, int attribute, ref int value, int valueSize);

    public static bool TryApply(Window window, bool dark, bool transient)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
            return false;

        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
                return false;

            var backdrop = transient
                ? DwmSystemBackdropTransientWindow
                : DwmSystemBackdropMainWindow;

            var result = DwmSetWindowAttribute(
                hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));

            if (result != 0)
                return false;

            var darkMode = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(
                hwnd, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));

            window.Background = Brushes.Transparent;
            return true;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }
}
