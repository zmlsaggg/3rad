using System.IO;

namespace ThreeRad.Services;

/// <summary>
/// Appends unhandled exceptions to %LocalAppData%\3rad\crash.log. Logging never throws, so a
/// failure while reporting a crash cannot hide the original error.
/// </summary>
internal static class CrashLog
{
    private static readonly object Gate = new object();

    public static string FilePath
    {
        get
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "3rad",
                "crash.log");
        }
    }

    public static void Write(string source, Exception? error)
    {
        try
        {
            string details = error == null ? "(no exception object)" : error.ToString();
            string text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + source + Environment.NewLine +
                          details + Environment.NewLine + Environment.NewLine;
            lock (Gate)
            {
                string path = FilePath;
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                File.AppendAllText(path, text);
            }
        }
        catch (Exception)
        {
            // Ignored on purpose: logging must not throw.
        }
    }
}
