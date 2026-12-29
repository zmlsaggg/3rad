using System.IO;

namespace ThreeRad.Services;

/// <summary>
/// Appends diagnostics to %LocalAppData%\3rad\crash.log: unhandled exceptions and startup stages.
/// Logging never throws, so a failure while reporting cannot hide the original problem.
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
        Append("ERROR " + source, error == null ? "(no exception object)" : error.ToString());
    }

    /// <summary>Records a startup stage with a timestamp, so a hang shows where it stopped.</summary>
    public static void Info(string message)
    {
        Append("INFO " + message, null);
    }

    /// <summary>Last characters of the log, with the Windows profile folder replaced by a placeholder.</summary>
    public static string ReadTail(int maxChars)
    {
        try
        {
            if (!File.Exists(FilePath))
                return "(журнал пуст)";
            var text = File.ReadAllText(FilePath)
                .Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%",
                    StringComparison.OrdinalIgnoreCase);
            return text.Length <= maxChars ? text : text[^maxChars..];
        }
        catch (Exception)
        {
            return "(журнал недоступен)";
        }
    }

    // The log is append-only; without a cap a session with many repeated errors grew it without limit,
    // and every write (on the UI thread) and every bug report read got slower with it.
    private const long MaxLogBytes = 2L * 1024 * 1024;

    private static void RotateIfLarge(string path)
    {
        try
        {
            if (new FileInfo(path) is { Exists: true, Length: > MaxLogBytes })
                File.Move(path, Path.ChangeExtension(path, ".old.log"), overwrite: true);
        }
        catch (IOException)
        {
            // Rotation is housekeeping; if it fails the log simply keeps growing for now.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Log files are meant to be shared for support, so the query string and fragment of any address are removed:
    /// they often carry sign-in codes and tokens. The host and path stay, which is enough to find the problem.
    /// </summary>
    internal static string Redact(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"(https?://[^\s'""<>?#]+)[?#][^\s'""<>]*", "$1?…");

    private static void Append(string header, string? details)
    {
        try
        {
            string text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + Redact(header) + Environment.NewLine;
            if (details != null)
                text += Redact(details) + Environment.NewLine;
            text += Environment.NewLine;

            lock (Gate)
            {
                string path = FilePath;
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                RotateIfLarge(path);
                File.AppendAllText(path, text);
            }
        }
        catch (Exception)
        {
            // Ignored on purpose: logging must not throw.
        }
    }
}
