using System.IO;
using System.Text.Json;

namespace ThreeRad;

internal sealed class BrowserSettings
{
    public string SearchEngine { get; set; } = "duckduckgo";
    public bool TrackingProtectionEnabled { get; set; } = true;
    public bool MemorySaverEnabled { get; set; } = true;
    public int MemorySaverIdleSeconds { get; set; } = 120;

    public static BrowserSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return new BrowserSettings();

            return JsonSerializer.Deserialize<BrowserSettings>(File.ReadAllText(path))
                   ?? new BrowserSettings();
        }
        catch
        {
            return new BrowserSettings();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true
        }));
    }
}
