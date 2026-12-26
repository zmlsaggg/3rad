namespace ThreeRad.Services;

/// <summary>
/// Appends unhandled exceptions to %LocalAppData%\3rad\crash.log. Logging must never throw,
/// otherwise a failure while reporting a crash would hide the original error.
/// </summary>
internal static class CrashLog
{
    private static readonly object Gate = new();

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "3rad", "crash.log");

    public static void Write(string source, Exception? error)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath,
                    $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {source}{Environment.NewLine}" +
                    $"{error?.ToString() ?? "(no exception object)"}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch
        {
            // Ignored on purpose: see the type summary.
        }
    }
}
