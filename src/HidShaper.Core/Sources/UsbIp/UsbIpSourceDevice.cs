using System.Diagnostics;
using HidShaper.Core.Profiles;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.UsbIp;

namespace HidShaper.Core.Sources.UsbIp;

/// <summary>
/// USB/IP client MVP: attaches a remote device with <c>usbip.exe attach</c> (usbip-win2),
/// waits for the new local HID collection matching the source criteria, and reads it through
/// the regular <see cref="HidSourceDevice"/>. On dispose it detaches its port and stops
/// scheduled reattach attempts.
/// </summary>
public sealed class UsbIpSourceDevice : ISourceDevice
{
    private const int DefaultWaitTimeoutMs = 15000;

    private readonly SourceBlock _read;
    private readonly string _host;
    private readonly int _port;
    private readonly string _busId;
    private readonly Action<string>? _log;
    private readonly TimeSpan _timeout;
    private HidDeviceInfo? _info;
    private HidSourceDevice? _inner;
    private bool _attached;
    private bool _disposed;

    public UsbIpSourceDevice(SourceBlock read, Action<string>? log = null, int timeoutMs = DefaultWaitTimeoutMs)
    {
        if (!string.Equals(read.Transport, "usbip", StringComparison.OrdinalIgnoreCase))
            throw new ProfileException($"usbip source requires source.transport \"usbip\" (got \"{read.Transport}\")");
        if (!UsbIpAttach.IsValidHost(read.Host))
            throw new ProfileException("usbip source block requires a valid 'host'");
        if (!UsbIpAttach.IsValidBusId(read.BusId))
            throw new ProfileException("usbip source block requires a valid 'busId'");
        if (read.Port is { } port && port is < 1 or > 65535)
            throw new ProfileException($"usbip source.port {port} out of range 1..65535");

        _read = read;
        _host = read.Host!;
        _port = read.Port ?? UsbIpAttach.DefaultRemotePort;
        _busId = read.BusId!;
        _log = log;
        _timeout = TimeSpan.FromMilliseconds(Math.Max(1, timeoutMs));
    }

    public string Description => _info is null
        ? $"usbip {_host}:{_port}/{_busId}"
        : $"usbip {_host}:{_port}/{_busId} -> hid {_info.VidPid} usage {_info.UsageText} \"{_info.Product}\"";

    public string Host => _host;

    public int Port => _port;

    public string BusId => _busId;

    public void Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_inner is not null)
            return;

        var executable = UsbIpAttach.FindExecutable()
            ?? throw new IOException(
                "usbip.exe not found (install usbip-win2); transport \"usbip\" uses usbip.exe for attach");
        var messages = new List<string>();
        void Log(string message)
        {
            messages.Add(message);
            _log?.Invoke(message);
        }

        // A stale attachment to the same remote device would make the new HID path
        // ambiguous, so detach it first; TryAttach also clears pending reattach attempts.
        UsbIpAttach.DetachAttached(_host, _port, _busId, Log);
        var existingPaths = HidEnumerator.Enumerate()
            .Select(d => d.DevicePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!UsbIpAttach.TryAttach(_host, _port, _busId, Log))
        {
            var detail = messages.LastOrDefault(m => m.Contains("failed", StringComparison.OrdinalIgnoreCase));
            throw new IOException(
                $"cannot attach remote USB/IP device {_host}:{_port}/{_busId} (run as administrator?)" +
                (string.IsNullOrEmpty(detail) ? "" : $": {detail}"));
        }

        _attached = true;
        try
        {
            var info = WaitForNewHid(existingPaths, _read, EnumerateHids, _timeout, cancelled: () => _disposed);
            if (info is null)
            {
                throw new IOException(
                    $"remote USB/IP device {_host}:{_port}/{_busId} did not appear as a matching local HID " +
                    $"within {_timeout.TotalSeconds:0.#} s ({SourceFactory.Describe(_read)})");
            }

            var inner = new HidSourceDevice(info);
            inner.Open();
            _info = info;
            _inner = inner;
        }
        catch
        {
            CleanupAttach(executable);
            throw;
        }
    }

    public SourceReadResult Read(Span<byte> buffer, int timeoutMs, out int length)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var inner = _inner ?? throw new InvalidOperationException("device is not open");
        return inner.Read(buffer, timeoutMs, out length);
    }

    public void WriteOutput(ReadOnlySpan<byte> report)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var inner = _inner ?? throw new InvalidOperationException("device is not open");
        inner.WriteOutput(report);
    }

    public void WriteFeature(ReadOnlySpan<byte> report)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var inner = _inner ?? throw new InvalidOperationException("device is not open");
        inner.WriteFeature(report);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        var inner = _inner;
        _inner = null;
        try
        {
            inner?.Dispose();
        }
        finally
        {
            var executable = UsbIpAttach.FindExecutable();
            if (executable is not null)
                CleanupAttach(executable);
            else
                _attached = false;
        }
    }

    private void CleanupAttach(string executable)
    {
        if (!_attached)
            return;
        _attached = false;
        void Log(string message) => _log?.Invoke(message);
        UsbIpAttach.DetachAttached(_host, _port, _busId, Log);
        UsbIpAttach.StopAttachAttempts(executable, Log);
    }

    /// <summary>
    /// Polls HID enumeration until a matching collection that was not present before
    /// the attach appears (existing local devices with the same VID/PID are skipped).
    /// </summary>
    public static HidDeviceInfo? WaitForNewHid(
        IReadOnlySet<string> existingPaths,
        SourceBlock read,
        Func<IReadOnlyList<HidDeviceInfo>> enumerate,
        TimeSpan timeout,
        int pollMs = 150,
        Func<bool>? cancelled = null)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            foreach (var info in enumerate())
            {
                if (!existingPaths.Contains(info.DevicePath) && SourceFactory.MatchesCriteria(read, info))
                    return info;
            }

            if (cancelled?.Invoke() == true || Stopwatch.GetElapsedTime(started) >= timeout)
                return null;
            Thread.Sleep(Math.Max(1, pollMs));
        }
    }

    private static IReadOnlyList<HidDeviceInfo> EnumerateHids() => HidEnumerator.Enumerate();
}
