using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Windows.Security.Credentials.UI;

namespace ThreeRad.Services;

internal enum WindowsHelloOutcome
{
    Verified,
    Unavailable,
    Declined
}

internal static class WindowsHelloService
{
    public static async Task<WindowsHelloOutcome> VerifyAsync(Window owner, string reason)
    {
        try
        {
            var hwnd = new WindowInteropHelper(owner).Handle;
            if (hwnd == IntPtr.Zero)
                return WindowsHelloOutcome.Unavailable;

            var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(hwnd, reason);
            return result switch
            {
                UserConsentVerificationResult.Verified => WindowsHelloOutcome.Verified,
                UserConsentVerificationResult.DeviceNotPresent or
                UserConsentVerificationResult.NotConfiguredForUser or
                UserConsentVerificationResult.DisabledByPolicy => WindowsHelloOutcome.Unavailable,
                _ => WindowsHelloOutcome.Declined
            };
        }
        catch (Exception ex) when (ex is COMException or TypeLoadException or
                                   PlatformNotSupportedException or DllNotFoundException)
        {
            return WindowsHelloOutcome.Unavailable;
        }
    }
}
