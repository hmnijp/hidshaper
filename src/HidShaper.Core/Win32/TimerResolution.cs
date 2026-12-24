using System.Runtime.InteropServices;

namespace HidShaper.Core.Win32;

/// <summary>
/// Requests a 1 ms system timer resolution for the lifetime of the instance.
/// Without it the default ~15.6 ms tick makes 8 ms report pacing and 1 ms waits
/// inaccurate, which shows up as jitter in the host application.
/// </summary>
public sealed class TimerResolution : IDisposable
{
    private const uint OneMillisecond = 1;

    private bool _active;

    private TimerResolution(bool active) => _active = active;

    public bool Active => _active;

    public static TimerResolution Begin()
    {
        if (!OperatingSystem.IsWindows())
            return new TimerResolution(false);

        try
        {
            return new TimerResolution(TimeBeginPeriod(OneMillisecond) == 0);
        }
        catch (DllNotFoundException)
        {
            return new TimerResolution(false);
        }
        catch (EntryPointNotFoundException)
        {
            return new TimerResolution(false);
        }
    }

    public void Dispose()
    {
        if (!_active)
            return;
        _active = false;
        try
        {
            TimeEndPeriod(OneMillisecond);
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint milliseconds);
}
