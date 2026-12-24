using System.Collections.Concurrent;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Sources.RawInput;

namespace HidShaper.Core.Sources.Interception;

/// <summary>
/// Keyboard/mouse source backed by the Interception filter driver (interception.dll).
/// Events are converted to boot reports through the shared <see cref="BootKeyboardReportBuilder"/>
/// and <see cref="BootMouseReportBuilder"/>. With <c>suppressOriginal</c> strokes are not sent
/// back to Windows, so input is delivered only through the virtual device.
/// </summary>
public sealed class InterceptionSourceDevice : ISourceDevice
{
    private readonly HidDeviceInfo _info;
    private readonly bool _suppressOriginal;
    private readonly bool _keyboard;
    private readonly IInterceptionBackend _backend;
    private readonly BlockingCollection<byte[]> _reports = new(new ConcurrentQueue<byte[]>(), 2048);
    private readonly BootKeyboardReportBuilder _keyboardBuilder = new();
    private readonly BootMouseReportBuilder _mouseBuilder = new();
    private readonly List<ushort> _matchedDevices = [];

    private IntPtr _context;
    private Thread? _thread;
    private volatile bool _disposed;
    private bool _opened;

    public InterceptionSourceDevice(HidDeviceInfo info, bool suppressOriginal)
        : this(info, suppressOriginal, InterceptionNativeBackend.Instance)
    {
    }

    public InterceptionSourceDevice(HidDeviceInfo info, bool suppressOriginal, IInterceptionBackend backend)
    {
        if (info.UsagePage != 0x0001 || info.Usage is not (0x0006 or 0x0002))
            throw new NotSupportedException(
                $"interception supports keyboard (0001/0006) and mouse (0001/0002); got {info.UsageText} ({info.Product})");
        _info = info;
        _suppressOriginal = suppressOriginal;
        _keyboard = info.Usage == 0x0006;
        _backend = backend;
    }

    public string Description =>
        $"interception {_info.VidPid} usage {_info.UsageText} \"{_info.Product}\"" +
        (_suppressOriginal ? " (suppress original)" : "");

    public bool SuppressOriginal => _suppressOriginal;

    public void Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_opened)
            return;

        try
        {
            _context = _backend.CreateContext();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new IOException(InterceptionEnvironment.NotInstalledHint, ex);
        }

        if (_context == IntPtr.Zero)
            throw new IOException($"cannot create Interception context (driver not installed or not running as administrator). {InterceptionEnvironment.NotInstalledHint}");

        try
        {
            var matched = new List<ushort>();
            foreach (var device in _backend.FindDevices(_context, mouse: !_keyboard))
            {
                var hardwareId = _backend.GetHardwareId(_context, device);
                if (MatchesHardwareId(hardwareId, _info))
                    matched.Add(device);
            }

            if (matched.Count == 0)
            {
                throw new IOException(
                    $"Interception device not found for {_info.VidPid} usage {_info.UsageText} ({_info.DevicePath}). " +
                    InterceptionEnvironment.NotInstalledHint);
            }

            foreach (var device in matched)
                _backend.SetFilter(_context, device, InterceptionConstants.FilterAll);
            _matchedDevices.AddRange(matched);
        }
        catch
        {
            _backend.DestroyContext(_context);
            _context = IntPtr.Zero;
            throw;
        }

        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = _keyboard ? "interception-keyboard" : "interception-mouse",
        };
        _thread.Start();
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
        if (_thread is not null && !_thread.Join(TimeSpan.FromSeconds(2)))
        {
            if (_context != IntPtr.Zero)
            {
                _backend.DestroyContext(_context);
                _context = IntPtr.Zero;
            }
            _thread.Join(TimeSpan.FromSeconds(1));
        }

        if (_context != IntPtr.Zero)
        {
            _backend.DestroyContext(_context);
            _context = IntPtr.Zero;
        }

        try
        {
            _reports.CompleteAdding();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public static RawKeyboardInput ToKeyboardInput(InterceptionKeyStroke stroke)
    {
        // Key state bits (state and flags are combined for compatibility across interception versions).
        var bits = (ushort)(stroke.State | stroke.Flags);
        var flags = 0;
        if ((bits & 0x0001) != 0)
            flags |= RawInputFlags.KeyBreak;
        if ((bits & 0x0002) != 0)
            flags |= RawInputFlags.KeyE0;
        if ((bits & 0x0004) != 0)
            flags |= RawInputFlags.KeyE1;
        return new RawKeyboardInput(stroke.ScanCode, (ushort)flags, stroke.VKey);
    }

    public static RawMouseInput ToMouseInput(InterceptionMouseStroke stroke)
    {
        var flags = (stroke.Flags & 0x0001) != 0 ? RawInputFlags.MouseMoveAbsolute : (ushort)0;
        return new RawMouseInput(flags, stroke.State, stroke.Rolling, stroke.X, stroke.Y);
    }

    private static bool MatchesHardwareId(string hardwareId, HidDeviceInfo info)
    {
        if (string.IsNullOrWhiteSpace(hardwareId))
            return false;
        var vid = $"VID_{info.VendorId:X4}";
        var pid = $"PID_{info.ProductId:X4}";
        return hardwareId.Contains(vid, StringComparison.OrdinalIgnoreCase) &&
               hardwareId.Contains(pid, StringComparison.OrdinalIgnoreCase);
    }

    private void Loop()
    {
        while (!_disposed)
        {
            ushort device;
            try
            {
                device = _backend.Wait(_context, 50);
            }
            catch (Exception)
            {
                break;
            }

            if (device == 0)
                continue;
            if (!_matchedDevices.Contains(device))
                continue;

            try
            {
                if (_keyboard)
                {
                    var stroke = _backend.ReceiveKey(_context, device);
                    if (stroke is null)
                        continue;
                    if (!_suppressOriginal)
                        _backend.SendKey(_context, device, stroke.Value);
                    var report = _keyboardBuilder.Process(ToKeyboardInput(stroke.Value));
                    if (report is not null)
                        _reports.TryAdd(report);
                }
                else
                {
                    var stroke = _backend.ReceiveMouse(_context, device);
                    if (stroke is null)
                        continue;
                    if (!_suppressOriginal)
                        _backend.SendMouse(_context, device, stroke.Value);
                    foreach (var report in _mouseBuilder.Process(ToMouseInput(stroke.Value)))
                        _reports.TryAdd(report);
                }
            }
            catch (Exception)
            {
                // Driver/context errors end the loop; Read then times out/ends.
                break;
            }
        }
    }
}
