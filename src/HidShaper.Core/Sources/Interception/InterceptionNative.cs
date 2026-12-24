using System.IO;
using System.Runtime.InteropServices;

namespace HidShaper.Core.Sources.Interception;

/// <summary>Checks whether interception.dll is available next to the app or on PATH.</summary>
public static class InterceptionEnvironment
{
    public const string NotInstalledHint =
        "Interception was not detected; install the Interception driver and interception.dll " +
        "(oblitum/Interception) next to the application or on PATH, then run as administrator.";

    public static bool IsAvailable() => FindLibrary() is not null;

    public static string? FindLibrary()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "interception.dll");
        if (File.Exists(local))
            return local;

        var envPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var path = Path.Combine(dir.Trim(), "interception.dll");
                if (File.Exists(path))
                    return path;
            }
            catch (ArgumentException)
            {
            }
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            var installed = Path.Combine(programFiles, "Interception", "interception.dll");
            if (File.Exists(installed))
                return installed;
        }

        return null;
    }
}

internal static class InterceptionNativeBackend
{
    public static readonly IInterceptionBackend Instance = new NativeBackend();

    private const string Library = "interception.dll";

    private sealed class NativeBackend : IInterceptionBackend
    {
        public IntPtr CreateContext() => interception_create_context();

        public void DestroyContext(IntPtr context) => interception_destroy_context(context);

        public IReadOnlyList<ushort> FindDevices(IntPtr context, bool mouse) =>
            mouse ? InterceptionConstants.MouseDevices().ToList() : InterceptionConstants.KeyboardDevices().ToList();

        public string GetHardwareId(IntPtr context, ushort device)
        {
            const uint bufferSize = 1024;
            var buffer = Marshal.AllocHGlobal((int)bufferSize);
            try
            {
                var copied = interception_get_hardware_id(context, device, buffer, bufferSize);
                return copied == 0 ? "" : Marshal.PtrToStringUni(buffer) ?? "";
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public bool SetFilter(IntPtr context, ushort device, ushort filter)
        {
            interception_set_filter(context, device, filter);
            return true;
        }

        public ushort Wait(IntPtr context, int timeoutMs)
        {
            var device = interception_wait_with_timeout(context, (uint)Math.Max(0, timeoutMs));
            return device is > 0 and <= byte.MaxValue ? (ushort)device : (ushort)0;
        }

        public InterceptionKeyStroke? ReceiveKey(IntPtr context, ushort device)
        {
            var buffer = Marshal.AllocHGlobal(32);
            try
            {
                var count = interception_receive(context, device, buffer, 1);
                if (count <= 0)
                    return null;
                return Marshal.PtrToStructure<InterceptionKeyStroke>(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public InterceptionMouseStroke? ReceiveMouse(IntPtr context, ushort device)
        {
            var buffer = Marshal.AllocHGlobal(32);
            try
            {
                var count = interception_receive(context, device, buffer, 1);
                if (count <= 0)
                    return null;
                return Marshal.PtrToStructure<InterceptionMouseStroke>(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public void SendKey(IntPtr context, ushort device, InterceptionKeyStroke stroke)
        {
            var buffer = Marshal.AllocHGlobal(32);
            try
            {
                Marshal.StructureToPtr(stroke, buffer, false);
                interception_send(context, device, buffer, 1);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public void SendMouse(IntPtr context, ushort device, InterceptionMouseStroke stroke)
        {
            var buffer = Marshal.AllocHGlobal(32);
            try
            {
                Marshal.StructureToPtr(stroke, buffer, false);
                interception_send(context, device, buffer, 1);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr interception_create_context();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void interception_destroy_context(IntPtr context);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint interception_get_hardware_id(
        IntPtr context, ushort device, IntPtr hardwareIdBuffer, uint bufferSize);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void interception_set_filter(IntPtr context, ushort device, ushort filter);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int interception_wait_with_timeout(IntPtr context, uint milliseconds);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int interception_receive(IntPtr context, ushort device, IntPtr stroke, uint strokeCount);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int interception_send(IntPtr context, ushort device, IntPtr stroke, uint strokeCount);
}
