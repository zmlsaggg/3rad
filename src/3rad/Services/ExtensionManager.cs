using System.IO;
using Microsoft.Web.WebView2.Core;

namespace ThreeRad.Services;

internal static class ExtensionManager
{
    private sealed record ExtensionInfo(string Id, string Folder, string DisplayName);

    private static readonly ExtensionInfo[] BuiltInExtensions =
    {
        new("mnjggcdmjocbbbhaepdhchncahnbgone", "sponsorblock", "SponsorBlock"),
        new("ddkjiahejlhfcafbddmgiahcphecmpfh", "ublock-origin-lite", "uBlock Origin Lite")
    };

    public static async Task<IReadOnlyList<string>> EnsureInstalledAsync(
        CoreWebView2Profile profile,
        string bundledRoot,
        string installRoot)
    {
        var messages = new List<string>();
        Directory.CreateDirectory(installRoot);
        var installed = await profile.GetBrowserExtensionsAsync();

        foreach (var extension in BuiltInExtensions)
        {
            if (installed.Any(item => string.Equals(item.Id, extension.Id, StringComparison.OrdinalIgnoreCase)))
            {
                messages.Add($"{extension.DisplayName}: установлено");
                continue;
            }

            var source = Path.Combine(bundledRoot, extension.Folder);
            var manifest = Path.Combine(source, "manifest.json");
            if (!File.Exists(manifest))
            {
                messages.Add($"{extension.DisplayName}: пакет не найден (повторите Download-Extensions.ps1)");
                continue;
            }

            var destination = Path.Combine(installRoot, extension.Folder);
            if (!File.Exists(Path.Combine(destination, "manifest.json")))
            {
                if (Directory.Exists(destination))
                    Directory.Delete(destination, recursive: true);

                CopyDirectory(source, destination);
            }

            try
            {
                var added = await profile.AddBrowserExtensionAsync(destination);
                messages.Add($"{extension.DisplayName}: добавлено ({added.Id})");
                installed = await profile.GetBrowserExtensionsAsync();
            }
            catch (Exception ex)
            {
                messages.Add($"{extension.DisplayName}: не удалось добавить — {ex.Message}");
            }
        }

        return messages;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        foreach (var file in Directory.EnumerateFiles(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(file));
            File.Copy(file, target, overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}
