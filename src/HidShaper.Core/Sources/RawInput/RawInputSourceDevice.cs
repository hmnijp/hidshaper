using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using HidShaper.Core.Sources.Hid;

namespace HidShaper.Core.Sources.RawInput;

/// <summary>
/// Reads a physical keyboard or mouse through Windows Raw Input (WM_INPUT with
/// RIDEV_INPUTSINK) and exposes synthesized boot reports as an <see cref="ISourceDevice"/>.
/// Windows blocks direct HID reads of system keyboard/mouse collections, so this transport
/// is the driverless way to feed generic keyboard/mouse profiles.
/// </summary>
public sealed class RawInputSourceDevice : ISourceDevice
{
    private const string WindowClassName = "HidShaperRawInputSink";

    private static readonly object WindowGate = new();
    private static readonly Dictionary<IntPtr, RawInputSourceDevice> Windows = new();
    private static RawInputNative.WndProcDelegate? _wndProc;
    private static bool _classRegistered;

    private readonly HidDeviceInfo _info;
    private readonly bool _keyboard;
    private readonly BlockingCollection<byte[]> _reports = new(new ConcurrentQueue<byte[]>(), 2048);
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly BootKeyboardReportBuilder _keyboardBuilder = new();
    private readonly BootMouseReportBuilder _mouseBuilder = new();
    private readonly HashSet<IntPtr> _matchedDevices = [];

    private Thread? _thread;
    private IntPtr _hwnd;
    private string? _openError;
    private bool _registered;
    private bool _opened;
    private volatile bool _disposed;

    public RawInputSourceDevice(HidDeviceInfo info)
    {
        if (info.UsagePage != 0x0001 || info.Usage is not (0x0006 or 0x0002))
            throw new NotSupportedException(
                $"rawinput supports keyboard (0001/0006) and mouse (0001/0002); got {info.UsageText} ({info.Product})");
        _info = info;
        _keyboard = info.Usage == 0x0006;
    }

    public string Description => $"rawinput {_info.VidPid} usage {_info.UsageText} \"{_info.Product}\"";

    public void Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_opened)
            return;

        _openError = null;
        _ready.Reset();
        _thread = new Thread(MessageThread)
        {
            IsBackground = true,
            Name = _keyboard ? "rawinput-keyboard" : "rawinput-mouse",
        };
        _thread.Start();
        if (!_ready.Wait(5000))
            throw new IOException("raw input thread did not start within 5 seconds");
        if (_openError is not null)
            throw new IOException(_openError);
        _opened = true;
    }

    public SourceReadResult Read(Span<byte> buffer, int timeoutMs, out int length)
    {
        length = 0;
        if (_disposed && _reports.Count == 0)
            return SourceReadResult.End;

        byte[]? report;
        try
        {
            if (timeoutMs < 0)
            {
                report = _reports.Take();
            }
            else
            {
                if (!_reports.TryTake(out report, timeoutMs))
                    return _disposed || _reports.IsCompleted ? SourceReadResult.End : SourceReadResult.Timeout;
            }
        }
        catch (InvalidOperationException)
        {
            return SourceReadResult.End;
        }

        length = Math.Min(report.Length, buffer.Length);
        report.AsSpan(0, length).CopyTo(buffer);
        return length > 0 ? SourceReadResult.Report : SourceReadResult.Timeout;
    }

    public void WriteOutput(ReadOnlySpan<byte> report)
    {
    }

    public void WriteFeature(ReadOnlySpan<byte> report)
    {
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        var hwnd = _hwnd;
        if (hwnd != IntPtr.Zero)
            RawInputNative.PostMessageW(hwnd, RawInputNative.WmClose, IntPtr.Zero, IntPtr.Zero);
        _thread?.Join(TimeSpan.FromSeconds(2));
        try
        {
            _reports.CompleteAdding();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void MessageThread()
    {
        IntPtr hwnd = IntPtr.Zero;
        var usage = (ushort)_info.Usage;
        var deviceSize = (uint)Marshal.SizeOf<RawInputNative.RawInputDevice>();
        try
        {
            EnsureWindowClass();
            var instance = RawInputNative.GetModuleHandleW(null);
            hwnd = RawInputNative.CreateWindowExW(
                0, WindowClassName, "HidShaper raw input", 0,
                0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowEx failed");

            _hwnd = hwnd;
            lock (WindowGate)
                Windows[hwnd] = this;

            FindDeviceHandles();
            if (_matchedDevices.Count == 0)
                throw new IOException($"raw input device not found: {_info.VidPid} {_info.UsageText} ({_info.DevicePath})");

            var devices = new[]
            {
                new RawInputNative.RawInputDevice
                {
                    UsagePage = 0x0001,
                    Usage = usage,
                    Flags = RawInputNative.RidevInputSink,
                    Target = hwnd,
                },
            };
            if (!RawInputNative.RegisterRawInputDevices(devices, 1, deviceSize))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterRawInputDevices failed");
            _registered = true;
            _ready.Set();

            while (RawInputNative.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                RawInputNative.TranslateMessage(ref msg);
                RawInputNative.DispatchMessageW(ref msg);
            }
        }
        catch (Exception ex)
        {
            _openError = ex.Message;
            _ready.Set();
        }
        finally
        {
            if (_registered)
            {
                var remove = new[]
                {
                    new RawInputNative.RawInputDevice
                    {
                        UsagePage = 0x0001,
                        Usage = usage,
                        Flags = RawInputNative.RidevRemove,
                        Target = IntPtr.Zero,
                    },
                };
                RawInputNative.RegisterRawInputDevices(remove, 1, deviceSize);
                _registered = false;
            }

            if (hwnd != IntPtr.Zero)
            {
                lock (WindowGate)
                    Windows.Remove(hwnd);
                RawInputNative.DestroyWindow(hwnd);
            }

            _hwnd = IntPtr.Zero;
        }
    }

    private void FindDeviceHandles()
    {
        _matchedDevices.Clear();
        var size = (uint)Marshal.SizeOf<RawInputNative.RawInputDeviceList>();
        uint count = 0;
        RawInputNative.GetRawInputDeviceList(IntPtr.Zero, ref count, size);
        if (count == 0)
            return;

        var buffer = Marshal.AllocHGlobal((int)(count * size));
        try
        {
            if (RawInputNative.GetRawInputDeviceList(buffer, ref count, size) == uint.MaxValue)
                return;

            var expectedType = _keyboard ? RawInputNative.RimTypeKeyboard : RawInputNative.RimTypeMouse;
            var expectedPath = NormalizePath(_info.DevicePath);
            var vidPid = $"VID_{_info.VendorId:X4}&PID_{_info.ProductId:X4}";
            for (var i = 0; i < count; i++)
            {
                var entry = Marshal.PtrToStructure<RawInputNative.RawInputDeviceList>(
                    buffer + (int)(i * size));
                if (entry.Type != expectedType)
                    continue;

                var name = GetDeviceName(entry.Device);
                if (name is null)
                    continue;
                if (string.Equals(NormalizePath(name), expectedPath, StringComparison.OrdinalIgnoreCase))
                    _matchedDevices.Add(entry.Device);
            }

            if (_matchedDevices.Count == 0)
            {
                // Raw Input device names can differ in prefix/casing from SetupAPI HID paths;
                // fall back to VID/PID + top-level usage type.
                for (var i = 0; i < count; i++)
                {
                    var entry = Marshal.PtrToStructure<RawInputNative.RawInputDeviceList>(
                        buffer + (int)(i * size));
                    if (entry.Type != expectedType)
                        continue;
                    var name = GetDeviceName(entry.Device);
                    if (name is not null && name.Contains(vidPid, StringComparison.OrdinalIgnoreCase))
                        _matchedDevices.Add(entry.Device);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? GetDeviceName(IntPtr device)
    {
        uint chars = 0;
        RawInputNative.GetRawInputDeviceInfoW(device, RawInputNative.RidiDeviceName, IntPtr.Zero, ref chars);
        if (chars == 0)
            chars = 512;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var buffer = Marshal.AllocHGlobal((int)chars * 2);
            try
            {
                var copied = RawInputNative.GetRawInputDeviceInfoW(device, RawInputNative.RidiDeviceName, buffer, ref chars);
                if (copied == uint.MaxValue)
                    continue;
                return Marshal.PtrToStringUni(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return null;
    }

    private static string NormalizePath(string path) => path.Replace('/', '\\').TrimEnd('\0');

    private void HandleRawInput(IntPtr lParam)
    {
        try
        {
            var headerSize = (uint)Marshal.SizeOf<RawInputNative.RawInputHeader>();
            uint size = 0;
            RawInputNative.GetRawInputData(lParam, RawInputNative.RidInput, IntPtr.Zero, ref size, headerSize);
            if (size == 0 || size == uint.MaxValue)
                return;

            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                var copied = RawInputNative.GetRawInputData(lParam, RawInputNative.RidInput, buffer, ref size, headerSize);
                if (copied == 0 || copied == uint.MaxValue)
                    return;

                var header = Marshal.PtrToStructure<RawInputNative.RawInputHeader>(buffer);
                if (!_matchedDevices.Contains(header.Device))
                    return;

                var data = buffer + (int)headerSize;
                if (header.Type == RawInputNative.RimTypeKeyboard)
                {
                    var scan = (ushort)Marshal.ReadInt16(data, 0);
                    var flags = (ushort)Marshal.ReadInt16(data, 2);
                    var vkey = (ushort)Marshal.ReadInt16(data, 6);
                    var report = _keyboardBuilder.Process(new RawKeyboardInput(scan, flags, vkey));
                    if (report is not null)
                        _reports.TryAdd(report);
                }
                else if (header.Type == RawInputNative.RimTypeMouse)
                {
                    var flags = (ushort)Marshal.ReadInt16(data, 0);
                    var buttonFlags = (ushort)Marshal.ReadInt16(data, 4);
                    var buttonData = Marshal.ReadInt16(data, 6);
                    var dx = Marshal.ReadInt32(data, 12);
                    var dy = Marshal.ReadInt32(data, 16);
                    foreach (var report in _mouseBuilder.Process(new RawMouseInput(flags, buttonFlags, buttonData, dx, dy)))
                        _reports.TryAdd(report);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception)
        {
            // Never let a malformed raw input packet take down the message loop.
        }
    }

    private static void EnsureWindowClass()
    {
        lock (WindowGate)
        {
            if (_classRegistered)
                return;
            _wndProc = WindowProc;
            var windowClass = new RawInputNative.WndClassEx
            {
                CbSize = (uint)Marshal.SizeOf<RawInputNative.WndClassEx>(),
                WndProc = _wndProc,
                Instance = RawInputNative.GetModuleHandleW(null),
                ClassName = WindowClassName,
            };
            var atom = RawInputNative.RegisterClassExW(ref windowClass);
            if (atom == 0)
            {
                var error = Marshal.GetLastWin32Error();
                if (error != 1410) // ERROR_CLASS_ALREADY_EXISTS
                    throw new Win32Exception(error, "RegisterClassEx failed");
            }

            _classRegistered = true;
        }
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == RawInputNative.WmInput)
        {
            RawInputSourceDevice? target;
            lock (WindowGate)
                Windows.TryGetValue(hwnd, out target);
            target?.HandleRawInput(lParam);
            return IntPtr.Zero;
        }

        if (msg == RawInputNative.WmClose)
        {
            RawInputNative.PostQuitMessage(0);
            return IntPtr.Zero;
        }

        if (msg == 0x0002) // WM_DESTROY
        {
            RawInputNative.PostQuitMessage(0);
            return IntPtr.Zero;
        }

        return RawInputNative.DefWindowProcW(hwnd, msg, wParam, lParam);
    }
}
