using Microsoft.Win32;
using System.Diagnostics;

namespace ThreeRad.Services;

/// <summary>
/// Registers 3rad as a web browser for the current user only (HKCU, no administrator rights).
/// Windows does not let an app make itself the default: the user confirms the choice in Settings.
/// </summary>
internal static class DefaultBrowserService
{
    private const string UrlProgId = "3rad.URL";
    private const string HtmlProgId = "3rad.HTML";
    private const string ClientKey = @"Software\Clients\StartMenuInternet\3rad";
    private const string CapabilitiesKey = ClientKey + @"\Capabilities";

    public static bool IsDefaultBrowser()
    {
        try
        {
            // Windows stores the user's choice here; the ProgId is readable without the protected hash.
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            return key?.GetValue("ProgId") as string == UrlProgId;
        }
        catch (Exception ex)
        {
            CrashLog.Write("default browser check", ex);
            return false;
        }
    }

    public static void Register(string exePath)
    {
        var quotedExe = "\"" + exePath + "\"";

        using (var url = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + UrlProgId))
        {
            url.SetValue("", "3rad URL");
            url.SetValue("URL Protocol", "");
        }
        SetOpenCommand(@"Software\Classes\" + UrlProgId, quotedExe + " \"%1\"", exePath);

        using (var html = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + HtmlProgId))
            html.SetValue("", "3rad HTML Document");
        SetOpenCommand(@"Software\Classes\" + HtmlProgId, quotedExe + " \"%1\"", exePath);

        using (var client = Registry.CurrentUser.CreateSubKey(ClientKey))
            client.SetValue("", "3rad");
        SetOpenCommand(ClientKey, quotedExe, exePath);

        using (var caps = Registry.CurrentUser.CreateSubKey(CapabilitiesKey))
        {
            caps.SetValue("ApplicationName", "3rad");
            caps.SetValue("ApplicationDescription", "Браузер 3rad");
            caps.SetValue("ApplicationIcon", exePath + ",0");
        }
        using (var urlAssoc = Registry.CurrentUser.CreateSubKey(CapabilitiesKey + @"\URLAssociations"))
        {
            urlAssoc.SetValue("http", UrlProgId);
            urlAssoc.SetValue("https", UrlProgId);
        }
        using (var fileAssoc = Registry.CurrentUser.CreateSubKey(CapabilitiesKey + @"\FileAssociations"))
        {
            fileAssoc.SetValue(".htm", HtmlProgId);
            fileAssoc.SetValue(".html", HtmlProgId);
        }
        using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue("3rad", CapabilitiesKey);
    }

    /// <summary>
    /// Opens Settings on the page of this app (Default apps → 3rad), where HTTP and HTTPS can be
    /// switched to 3rad. Windows does not allow an app to make this change silently.
    /// </summary>
    public static void OpenDefaultAppsSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=3rad") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            CrashLog.Write("open default apps for 3rad", ex);
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }
    }

    private static void SetOpenCommand(string progKey, string command, string exePath)
    {
        using var icon = Registry.CurrentUser.CreateSubKey(progKey + @"\DefaultIcon");
        icon.SetValue("", exePath + ",0");
        using var open = Registry.CurrentUser.CreateSubKey(progKey + @"\shell\open\command");
        open.SetValue("", command);
    }
}
