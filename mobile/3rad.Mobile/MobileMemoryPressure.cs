namespace ThreeRad.Mobile;

/// <summary>
/// Memory-pressure levels forwarded from the Android activity. Used to drive "suspend background
/// tabs" behaviour without destroying WebViews on every tab switch.
/// </summary>
internal enum MemoryPressureLevel
{
    /// <summary>App moved to background or moderate trimming requested.</summary>
    Moderate,
    /// <summary>Low memory but not critical.</summary>
    Low,
    /// <summary>System is critically low on memory; suspend aggressively.</summary>
    Critical
}

internal static class MobileMemoryPressure
{
    public static event Action<MemoryPressureLevel>? Pressed;

    public static void Raise(MemoryPressureLevel level) => Pressed?.Invoke(level);
}
