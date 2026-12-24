using System;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using ThreeRad.Security;

namespace ThreeRad.Themes;

internal static class BrowserThemeImporter
{
    private const long MaximumManifestBytes = 2L * 1024 * 1024;

    public static ImportedBrowserTheme Import(string packagePath)
    {
        var ext = Path.GetExtension(packagePath);
        if (!ext.Equals(".crx", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".xpi", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Выберите пакет .crx (Chrome/Edge) или .xpi (Firefox).");
        var fallback = Path.GetFileNameWithoutExtension(packagePath);
        var manifest = ext.Equals(".crx", StringComparison.OrdinalIgnoreCase)
            ? ReadCrxManifest(packagePath) : ReadXpiManifest(packagePath);
        return ParseManifest(manifest, fallback);
    }

    private static string ReadCrxManifest(string path)
    {
        var temp = Path.Combine(Path.GetTempPath(), "3rad-theme-" + Guid.NewGuid().ToString("N"));
        try
        {
            CrxPackage.ExtractTheme(path, temp);
            var file = Path.Combine(temp, "manifest.json");
            if (!File.Exists(file)) throw new InvalidDataException("В CRX не найден manifest.json.");
            var info = new FileInfo(file);
            if (info.Length is <= 0 or > MaximumManifestBytes) throw new InvalidDataException("Манифест CRX пустой или слишком большой.");
            return File.ReadAllText(file, Encoding.UTF8);
        }
        finally { try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { } }
    }

    private static string ReadXpiManifest(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.GetEntry("manifest.json") ?? throw new InvalidDataException("В XPI не найден корневой manifest.json.");
        if (entry.Length is <= 0 or > MaximumManifestBytes || entry.CompressedLength <= 0 && entry.Length > 0 ||
            entry.CompressedLength > 0 && entry.Length / Math.Max(1, entry.CompressedLength) > 200)
            throw new InvalidDataException("Манифест XPI превышает безопасные ограничения.");
        using var source = entry.Open();
        using var output = new MemoryStream();
        var buffer = new byte[16384];
        for (int read; (read = source.Read(buffer, 0, buffer.Length)) > 0;)
        {
            if (output.Length + read > MaximumManifestBytes) throw new InvalidDataException("Манифест XPI слишком большой.");
            output.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static ImportedBrowserTheme ParseManifest(string json, string fallback)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        var root = doc.RootElement;
        if (!root.TryGetProperty("theme", out var theme) || theme.ValueKind != JsonValueKind.Object ||
            !theme.TryGetProperty("colors", out var colors) || colors.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("В пакете не объявлена цветовая палитра темы.");

        var name = root.TryGetProperty("name", out var nv) && nv.ValueKind == JsonValueKind.String ? nv.GetString() ?? fallback : fallback;
        if (name.StartsWith("__MSG_", StringComparison.Ordinal)) name = fallback;
        name = string.IsNullOrWhiteSpace(name) ? fallback : name.Trim();
        if (name.Length > 80) name = name[..80];

        var page = ReadColor(colors, "#F1F3F5", "ntp_background", "frame", "frame_inactive");
        var tabs = ReadColor(colors, "#E4E8EC", "frame", "frame_inactive", "tab_background");
        var toolbar = ReadColor(colors, "#F0F2F4", "toolbar", "frame");
        var address = ReadColor(colors, "#E9ECF1", "toolbar_field", "toolbar");
        var text = ReadColor(colors, "#25303A", "ntp_text", "textcolor", "toolbar_text", "tab_text");
        var muted = ReadColor(colors, "#687580", "bookmark_text", "tab_background_text", "toolbar_text");
        var accent = ReadColor(colors, "#8295A8", "tab_line", "accentcolor", "button_background_active", "button_background");
        var canonical = string.Join("|", name, page, tabs, toolbar, address, text, muted, accent);
        var id = "imported-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant()[..16];
        return new ImportedBrowserTheme(id, name, page, tabs, toolbar, address, text, muted, accent, DateTime.UtcNow);
    }

    private static string ReadColor(JsonElement colors, string fallback, params string[] keys)
    {
        foreach (var key in keys)
            if (colors.TryGetProperty(key, out var value) && TryColor(value, out var color))
                return color.ToString();
        return fallback;
    }

    private static bool TryColor(JsonElement value, out Color color)
    {
        color = Colors.Transparent;
        try
        {
            if (value.ValueKind == JsonValueKind.String)
            {
                var parsed = ColorConverter.ConvertFromString(value.GetString() ?? "");
                if (parsed is Color c) { color = c; return true; }
            }
            if (value.ValueKind == JsonValueKind.Array)
            {
                var parts = value.EnumerateArray().ToArray();
                if (parts.Length < 3 || parts.Take(3).Any(x => x.ValueKind != JsonValueKind.Number)) return false;
                color = Color.FromRgb((byte)Math.Clamp(parts[0].GetInt32(), 0, 255),
                    (byte)Math.Clamp(parts[1].GetInt32(), 0, 255), (byte)Math.Clamp(parts[2].GetInt32(), 0, 255));
                return true;
            }
        }
        catch { }
        return false;
    }
}
