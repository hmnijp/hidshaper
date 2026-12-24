using System.Runtime.InteropServices;

namespace HidShaper.Core.Sources.Interception;

/// <summary>Interception API constants and stroke structures.</summary>
public static class InterceptionConstants
{
    public const ushort FilterAll = 0xFFFF;
    public const ushort MaxKeyboards = 10;
    public const int FirstKeyboardDevice = 1;
    public const int FirstMouseDevice = 11;

    public static bool IsMouseDevice(ushort device) => device >= FirstMouseDevice;

    public static IEnumerable<ushort> KeyboardDevices()
    {
        for (var i = 0; i < MaxKeyboards; i++)
            yield return (ushort)(FirstKeyboardDevice + i);
    }

    public static IEnumerable<ushort> MouseDevices()
    {
        for (var i = 0; i < MaxKeyboards; i++)
            yield return (ushort)(FirstMouseDevice + i);
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct InterceptionKeyStroke
{
    public ushort State;
    public ushort Flags;
    public ushort ScanCode;
    public ushort VKey;
    public uint Information;
}

[StructLayout(LayoutKind.Sequential)]
public struct InterceptionMouseStroke
{
    public ushort State;
    public ushort Flags;
    public short Rolling;
    public int X;
    public int Y;
    public uint Information;
}

/// <summary>
/// Abstraction over interception.dll so the device source can be tested with a fake backend.
/// Device ids: 1..10 keyboards, 11..20 mice.
/// </summary>
public interface IInterceptionBackend
{
    IntPtr CreateContext();

    void DestroyContext(IntPtr context);

    IReadOnlyList<ushort> FindDevices(IntPtr context, bool mouse);

    string GetHardwareId(IntPtr context, ushort device);

    bool SetFilter(IntPtr context, ushort device, ushort filter);

    ushort Wait(IntPtr context, int timeoutMs);

    InterceptionKeyStroke? ReceiveKey(IntPtr context, ushort device);

    InterceptionMouseStroke? ReceiveMouse(IntPtr context, ushort device);

    void SendKey(IntPtr context, ushort device, InterceptionKeyStroke stroke);

    void SendMouse(IntPtr context, ushort device, InterceptionMouseStroke stroke);
}
