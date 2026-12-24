using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ThreeRad.Themes;

/// <summary>Native window details WPF does not cover for a borderless window.</summary>
internal static class WindowFrame
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const int MonitorDefaultToNearest = 2;
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmWindowCornerPreference = 33;
    private const int DwmCornerRound = 2;

    /// <summary>Rounds the corners (Windows 11) and matches the system frame to the theme.</summary>
    public static void Apply(Window window, bool dark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;

        // Older Windows versions reject unknown attributes, which is fine to ignore.
        var darkMode = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref darkMode, sizeof(int));
        var corners = DwmCornerRound;
        _ = DwmSetWindowAttribute(handle, DwmWindowCornerPreference, ref corners, sizeof(int));
    }

    /// <summary>
    /// Keeps a maximized window inside the work area. Windows sizes borderless windows to the whole
    /// monitor, which hides the taskbar and pushes the edges off screen.
    /// </summary>
    public static void KeepMaximizedInWorkArea(Window window) =>
        HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook(
            (IntPtr handle, int message, IntPtr _, IntPtr data, ref bool handled) =>
            {
                if (message != WmGetMinMaxInfo)
                    return IntPtr.Zero;

                var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (!GetMonitorInfo(MonitorFromWindow(handle, MonitorDefaultToNearest), ref monitor))
                    return IntPtr.Zero;

                var scale = System.Windows.Media.VisualTreeHelper.GetDpi(window);
                var info = Marshal.PtrToStructure<MinMaxInfo>(data);
                info.MaxPosition.X = monitor.Work.Left - monitor.Bounds.Left;
                info.MaxPosition.Y = monitor.Work.Top - monitor.Bounds.Top;
                info.MaxSize.X = monitor.Work.Right - monitor.Work.Left;
                info.MaxSize.Y = monitor.Work.Bottom - monitor.Work.Top;
                info.MinTrackSize.X = (int)(window.MinWidth * scale.DpiScaleX);
                info.MinTrackSize.Y = (int)(window.MinHeight * scale.DpiScaleY);
                Marshal.StructureToPtr(info, data, fDeleteOld: false);
                handled = true;
                return IntPtr.Zero;
            });

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Bounds;
        public NativeRect Work;
        public int Flags;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
