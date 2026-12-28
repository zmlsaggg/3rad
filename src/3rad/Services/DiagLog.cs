using System.Diagnostics;

namespace ThreeRad.Services;

/// <summary>
/// Timing and focus markers written to crash.log with the DIAG prefix. Used to find where a click
/// (menu page, tab drag, keyboard input) spends its time or loses focus.
/// </summary>
internal static class DiagLog
{
    private static Stopwatch? _watch;
    private static string _label = "";

    /// <summary>Starts a timed sequence, for example a click on a menu item.</summary>
    public static void Begin(string label)
    {
        _label = label;
        _watch = Stopwatch.StartNew();
        CrashLog.Info($"DIAG {_label}: begin");
    }

    /// <summary>Writes one step with the time since Begin. Ignored when no sequence is running.</summary>
    public static void Step(string step)
    {
        if (_watch is null)
            return;
        CrashLog.Info($"DIAG {_label}: {step} +{_watch.ElapsedMilliseconds} ms");
    }

    /// <summary>Writes the last step and ends the sequence.</summary>
    public static void End(string step)
    {
        Step(step);
        _watch = null;
    }

    /// <summary>A single timestamped event with no sequence (focus changes, drag start and end).</summary>
    public static void Event(string message) => CrashLog.Info("DIAG " + message);
}
