using System.Diagnostics;

namespace HidShaper.Core;

/// <summary>
/// Monotonic millisecond clock shared by the bridge, the virtual device and the
/// server. Values are only comparable with each other, never with wall time.
/// </summary>
public static class MonotonicTime
{
    private static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

    public static double NowMs => Stopwatch.GetTimestamp() * MsPerTick;
}
