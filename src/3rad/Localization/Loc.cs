using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace ThreeRad;

/// <summary>
/// Interface strings for the language of the system. Each language is a JSON table embedded in the app.
/// A key missing in the chosen language falls back to English, and then to the key itself.
/// </summary>
internal static class Loc
{
    public const string Fallback = "en";
    private static readonly string[] Supported = ["en", "ru", "es", "zh-CN"];
    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, string> _active = new();

    /// <summary>Language used for the whole interface, for example "ru" or "zh-CN".</summary>
    public static string Language { get; private set; } = Fallback;

    public static void Initialize()
    {
        foreach (var language in Supported)
            Tables[language] = Load(language);
        Language = Resolve(CultureInfo.CurrentUICulture);
        _active = Tables[Language];
    }

    /// <summary>Maps a system culture to a supported language. Unknown languages use English.</summary>
    public static string Resolve(CultureInfo culture)
    {
        // Traditional Chinese is not shipped yet; Simplified is the closest supported table.
        if (culture.TwoLetterISOLanguageName == "zh")
            return "zh-CN";
        var code = culture.TwoLetterISOLanguageName;
        return Supported.Contains(code, StringComparer.OrdinalIgnoreCase) ? code : Fallback;
    }

    public static string T(string key)
    {
        if (_active.TryGetValue(key, out var text))
            return text;
        if (Tables.TryGetValue(Fallback, out var english) && english.TryGetValue(key, out var fallback))
            return fallback;
        return key;
    }

    private static Dictionary<string, string> Load(string language)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(language + ".json");
        if (stream is null)
            return new Dictionary<string, string>();
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>();
    }
}
