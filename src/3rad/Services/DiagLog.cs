using System.Diagnostics;
using System.Windows.Threading;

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

    private static bool _healthStarted;
    private static DateTime _lastBeat;
    private static DateTime _lastSnapshot;
    private static DispatcherTimer? _heartbeat;
    private static Func<string> _context = () => string.Empty;

    /// <summary>
    /// Starts a heartbeat on the UI thread. A late tick means the UI was blocked; it is logged with the
    /// process memory and window counts, so a slowdown that appears after hours can be matched to its time.
    /// Once every five minutes a health line is written as well.
    /// </summary>
    public static void StartHealthMonitor(Func<string> context)
    {
        if (_healthStarted)
            return;
        _healthStarted = true;
        _context = context;
        _lastBeat = DateTime.UtcNow;
        _lastSnapshot = DateTime.UtcNow;
        _heartbeat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _heartbeat.Tick += (_, _) => Beat();
        _heartbeat.Start();
    }

    private static void Beat()
    {
        var now = DateTime.UtcNow;
        var late = (now - _lastBeat).TotalMilliseconds - 500;
        _lastBeat = now;
        // A gap of a minute or more is the machine sleeping or hibernating, not a stalled UI.
        if (late > 60_000)
            Event($"resumed after a pause of {late / 1000:0} s (sleep or hibernation)");
        else if (late > 250)
            Event($"UI stall {late:0} ms; {Snapshot()}");
        if ((now - _lastSnapshot).TotalMinutes >= 5)
        {
            _lastSnapshot = now;
            Event("health: " + Snapshot());
        }
    }

    private static string Snapshot()
    {
        using var process = Process.GetCurrentProcess();
        var windows = System.Windows.Application.Current?.Windows.Count ?? 0;
        return $"workingSet={process.WorkingSet64 / 1048576} MB, threads={process.Threads.Count}, " +
               $"handles={process.HandleCount}, windows={windows}, {_context()}";
    }
}
