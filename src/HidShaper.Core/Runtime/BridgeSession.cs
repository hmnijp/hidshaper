using System.Collections.Concurrent;
using HidShaper.Core.Profiles;
using HidShaper.Core.Sources;
using HidShaper.Core.Translation;
using HidShaper.Core.UsbIp;
using HidShaper.Core.Win32;

namespace HidShaper.Core.Runtime;

/// <summary>
/// One running pipeline: source device -> bridge -> virtual device -> USB/IP
/// server. The reader thread blocks on the source, the loop thread wakes on a report,
/// a bridge wake-up or the nearest bridge deadline (timers, keep-alive, statistics).
/// Both threads are background threads; <see cref="Start"/> returns immediately.
/// </summary>
public sealed class BridgeSession : IRunSession
{
    private readonly record struct SourceReport(string Role, byte[] Data, double TimestampMs);

    private readonly record struct SourceBinding(string Role, ISourceDevice Device);

    private readonly IReadOnlyList<SourceBinding> _sources;
    private readonly BridgeSlot _slot = new();
    private volatile Bridge _bridge;
    private readonly int _intervalOverrideMs;
    private readonly UsbIpServer _server;
    private readonly TimerResolution _timer;
    private readonly Action<string, byte[]>? _sourceTrace;
    private readonly ConcurrentQueue<SourceReport> _queue = new();
    private readonly List<SourceReport> _batch = new(8);
    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEventSlim _stop = new(false);
    private volatile bool _completed;
    private const int QueueCapacity = 1024;
    private const double StatsWindowMs = 2000;
    private readonly object _sourceWriteGate = new();
    private readonly List<Thread> _readers = [];
    private Thread? _loop;
    private double _startedAtMs;
    private volatile bool _finished;
    private bool _started;
    private bool _disposed;
    private bool _ledWriteFailed;
    private int _endedReaders;

    public BridgeSession(
        ResolvedProfile profile,
        ISourceDevice source,
        string host,
        int port,
        string busId = "1-1",
        int intervalMs = 8,
        TextWriter? trace = null,
        Action<byte[]>? sourceTrace = null)
        : this(
            profile,
            [new SourceBinding(profile.SourceRoles.Count > 0 ? profile.SourceRoles[0].Role : "", source)],
            host,
            port,
            busId,
            intervalMs,
            trace,
            sourceTrace is null ? null : (_, data) => sourceTrace(data))
    {
    }

    /// <summary>Multi-source pipeline: one reader thread per role, reports routed to the bridge by role.</summary>
    public BridgeSession(
        ResolvedProfile profile,
        IReadOnlyList<(string Role, ISourceDevice Device)> sources,
        string host,
        int port,
        string busId = "1-1",
        int intervalMs = 8,
        TextWriter? trace = null,
        Action<string, byte[]>? sourceTrace = null)
        : this(
            profile,
            sources.Select(s => new SourceBinding(s.Role, s.Device)).ToList(),
            host,
            port,
            busId,
            intervalMs,
            trace,
            sourceTrace)
    {
    }

    private BridgeSession(
        ResolvedProfile profile,
        IReadOnlyList<SourceBinding> sources,
        string host,
        int port,
        string busId,
        int intervalMs,
        TextWriter? trace,
        Action<string, byte[]>? sourceTrace)
    {
        if (sources.Count == 0)
            throw new ProfileException($"profile '{profile.Id}' has no source devices");
        _sources = sources;
        _sourceTrace = sourceTrace;
        Host = host;
        var target = profile.To ?? throw new ProfileException("monitor profiles do not create a USB/IP device");
        Descriptors = UsbDescriptorSet.FromDevice(target);
        _timer = TimerResolution.Begin();
        _intervalOverrideMs = intervalMs > 0 ? intervalMs : 0;
        _bridge = CreateBridge(profile, _intervalOverrideMs);
        _bridge.Log += message => Log?.Invoke(message);
        _slot.Set(_bridge);
        var outputReportIds = (target.Reports ?? [])
            .Where(r => (r.Kind ?? "variables") == "output")
            .Select(r => r.Id)
            .ToArray();
        Device = new VirtualDevice(Descriptors, _slot, trace, message => Log?.Invoke(message), outputReportIds);
        _server = new UsbIpServer(Device, host, port, busId);
        _bridge.Wake += OnBridgeWake;
    }

    private static Bridge CreateBridge(ResolvedProfile profile, int intervalOverrideMs)
    {
        var bridge = new Bridge(profile);
        if (intervalOverrideMs > 0)
            bridge.ReportIntervalMs = intervalOverrideMs;
        return bridge;
    }

    /// <summary>Currently active resolved profile (may change after <see cref="UpdateProfile"/>).</summary>
    public ResolvedProfile Profile => _bridge.Profile;

    /// <summary>
    /// Hot-swaps the translation bridge with a re-resolved profile (live settings changes)
    /// without reattaching the virtual device or reopening the source devices.
    /// </summary>
    public void UpdateProfile(ResolvedProfile profile)
    {
        if (!string.Equals(profile.Id, _bridge.Profile.Id, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"cannot swap profile '{_bridge.Profile.Id}' with '{profile.Id}' in a running session");
        var next = CreateBridge(profile, _intervalOverrideMs);
        next.Log += message => Log?.Invoke(message);
        next.Wake += OnBridgeWake;
        if (_started)
            next.Attach();
        next.CopyManualState(_bridge);
        var previous = _bridge;
        _slot.Set(next);
        _bridge = next;
        previous.Wake -= OnBridgeWake;
        previous.Detach();
        SignalWake();
    }

    private void OnBridgeWake() => SignalWake();

    private void SignalWake()
    {
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private ISourceDevice PrimarySource => _sources[0].Device;

    public UsbDescriptorSet Descriptors { get; }

    public VirtualDevice Device { get; }

    public string Host { get; }

    public int Port => _server.Port;

    public string BusId => _server.BusId;

    public bool TimerActive => _timer.Active;

    /// <summary>True once the loop thread has exited (source ended or <see cref="Stop"/> was called).</summary>
    public bool Finished => _finished;

    /// <summary>Loop running time in seconds; valid after <see cref="Finished"/>.</summary>
    public double DurationSeconds { get; private set; }

    /// <summary>
    /// Raised on the loop thread every ~2 s: the formatted latency summary and
    /// queue sizes for the closed window.
    /// </summary>
    public event Action<string>? StatsWindow;

    /// <summary>Diagnostic messages (LED reports from the host and LED writes to the source).</summary>
    public event Action<string>? Log;

    /// <summary>
    /// Opens the source and binds the server. Throws <see cref="IOException"/> when the source
    /// cannot be opened and <see cref="System.Net.Sockets.SocketException"/> when the port is busy.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
            return;

        try
        {
            foreach (var binding in _sources)
                binding.Device.Open();
            _server.Start();
        }
        catch
        {
            foreach (var binding in _sources)
            {
                try
                {
                    binding.Device.Dispose();
                }
                catch (Exception)
                {
                }
            }

            throw;
        }

        _bridge.Attach();
        _started = true;
        _startedAtMs = MonotonicTime.NowMs;
        _endedReaders = 0;
        _completed = false;

        _readers.Clear();
        foreach (var binding in _sources)
        {
            var reader = new Thread(() => ReaderLoop(binding))
            {
                IsBackground = true,
                Name = binding.Role.Length > 0 ? $"source-reader-{binding.Role}" : "source-reader",
            };
            _readers.Add(reader);
            reader.Start();
        }

        _loop = new Thread(Loop)
        {
            IsBackground = true,
            Name = "bridge-loop",
        };
        _loop.Start();
    }

    /// <summary>Stops the loop, closes the source and the listener; safe to call more than once.</summary>
    public void Stop()
    {
        _stop.Set();
        SignalWake();
        foreach (var binding in _sources)
        {
            try
            {
                binding.Device.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        _loop?.Join(TimeSpan.FromSeconds(2));
        _server.Stop();
        foreach (var reader in _readers)
            reader.Join(TimeSpan.FromSeconds(1));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
        _bridge.Wake -= OnBridgeWake;
        _server.Dispose();
        _timer.Dispose();
        _stop.Dispose();
        _wake.Dispose();
    }

    private void ReaderLoop(SourceBinding binding)
    {
        var source = binding.Device;
        var buffer = new byte[256];
        var failures = 0;
        while (!_stop.IsSet)
        {
            SourceReadResult result;
            int length;
            try
            {
                result = source.Read(buffer, -1, out length);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (IOException ex)
            {
                if (failures++ == 0)
                {
                    var prefix = binding.Role.Length > 0 ? $" [{binding.Role}]" : "";
                    Console.Error.WriteLine($"warning: source{prefix} read failed: {ex.Message}");
                }

                if (_stop.Wait(10))
                    return;
                continue;
            }

            if (result == SourceReadResult.End)
            {
                if (Interlocked.Increment(ref _endedReaders) == _sources.Count)
                {
                    _completed = true;
                    SignalWake();
                }

                return;
            }

            if (result != SourceReadResult.Report)
                continue;

            var timestamp = MonotonicTime.NowMs;
            var item = new SourceReport(binding.Role, buffer.AsSpan(0, length).ToArray(), timestamp);
            if (_sourceTrace is not null)
            {
                try
                {
                    _sourceTrace(binding.Role, item.Data);
                }
                catch (Exception)
                {
                    // tracing must never take the bridge down
                }
            }

            while (!_stop.IsSet)
            {
                if (_queue.Count < QueueCapacity)
                {
                    _queue.Enqueue(item);
                    SignalWake();
                    break;
                }

                if (_stop.Wait(10))
                    return;
            }
        }
    }

    private void Loop()
    {
        var output = new BridgeOutput();
        var lastSourceTimestamp = new double?[3];
        var lastStatsAt = MonotonicTime.NowMs;
        var lastUnlinks = 0L;
        var waitHandles = new WaitHandle[] { _wake, _stop.WaitHandle };

        try
        {
            while (!_stop.IsSet)
            {
                var now = MonotonicTime.NowMs;
                var bridge = _bridge;

                _batch.Clear();
                while (_queue.TryDequeue(out var queued))
                    _batch.Add(queued);

                if (_batch.Count == 0 && _completed)
                    break;

                foreach (var item in _batch)
                {
                    var cls = ReportClass(item.Data);
                    if (cls > 0)
                        lastSourceTimestamp[cls] = item.TimestampMs;

                    output.Clear();
                    bridge.SourceReport(item.Role, item.Data, now, output);
                    foreach (var report in output.Reports)
                        Device.PushInput(report, item.TimestampMs);
                }

                var due = bridge.NextDueMs(now);
                var statsDue = lastStatsAt + StatsWindowMs;
                if (_batch.Count > 0 || due <= now || statsDue <= now)
                {
                    output.Clear();
                    bridge.Tick(now, output);
                    foreach (var report in output.Reports)
                    {
                        var cls = ReportClass(report);
                        Device.PushInput(report, cls > 0 ? lastSourceTimestamp[cls] : null);
                    }

                    foreach (var outputReport in output.SourceOutputReports)
                        WriteSourceLed(outputReport);
                    foreach (var featureReport in output.SourceFeatureReports)
                        WriteSourceFeature(featureReport);

                    if (now - lastStatsAt >= StatsWindowMs)
                    {
                        var window = (now - lastStatsAt) / 1000.0;
                        lastStatsAt = now;
                        var unlinks = Device.UnlinkCount;
                        StatsWindow?.Invoke(
                            $"{Device.Stats.FormatAndReset(window)} | pending={Device.PendingCount} " +
                            $"waiters={Device.WaiterCount} unlink={unlinks - lastUnlinks}");
                        lastUnlinks = unlinks;
                    }

                    continue;
                }

                var waitMs = WaitTimeout(now, bridge.NextDueMs(now), statsDue);
                if (waitMs == 0)
                    continue;

                WaitHandle.WaitAny(waitHandles, waitMs);
            }
        }
        finally
        {
            DurationSeconds = (MonotonicTime.NowMs - _startedAtMs) / 1000.0;
            _finished = true;
        }
    }

    private static int WaitTimeout(double nowMs, double dueMs, double statsDueMs)
    {
        var next = Math.Min(dueMs, statsDueMs);
        if (double.IsInfinity(next))
            return Timeout.Infinite;

        var delta = next - nowMs;
        if (delta <= 0)
            return 0;
        if (delta >= int.MaxValue)
            return int.MaxValue;
        return (int)Math.Ceiling(delta);
    }

    private void WriteSourceFeature(byte[] report)
    {
        try
        {
            lock (_sourceWriteGate)
                PrimarySource.WriteFeature(report);
            Log?.Invoke($"feature: wrote {Convert.ToHexString(report).ToLowerInvariant()} to source");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Log?.Invoke($"warning: source feature write failed: {ex.Message}");
        }
    }

    /// <summary>Locks or releases one source feature field for manual control from the Device tab.</summary>
    public void SetManualSetting(string featureName, string fieldName, int value, bool enabled)
    {
        var bridge = _bridge;
        if (enabled)
            bridge.SetManualFeatureField(featureName, fieldName, value);
        else
            bridge.ClearManualFeatureField(featureName, fieldName);
    }

    /// <summary>Writes a feature report directly to the primary source device, bypassing the profile mapping.</summary>
    public bool SendSourceFeature(byte[] report, bool log = true) =>
        SendSourceFeature(_sources[0].Role, report, log);

    /// <summary>Writes a feature report directly to the source device bound to the given role.</summary>
    public bool SendSourceFeature(string role, byte[] report, bool log = true)
    {
        var binding = _sources.FirstOrDefault(s => string.Equals(s.Role, role, StringComparison.Ordinal));
        if (binding.Device is null)
            return false;
        try
        {
            lock (_sourceWriteGate)
                binding.Device.WriteFeature(report);
            if (log)
                Log?.Invoke($"setting: wrote {Convert.ToHexString(report).ToLowerInvariant()} to source");
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Log?.Invoke($"warning: source setting write failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Writes an output report directly to the source device (Device tab LED ring).</summary>
    public bool SendSourceOutput(byte[] report)
    {
        try
        {
            lock (_sourceWriteGate)
                PrimarySource.WriteOutput(report);
            Log?.Invoke($"setting: wrote output {Convert.ToHexString(report).ToLowerInvariant()} to source");
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Log?.Invoke($"warning: source setting write failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Sets or clears a manual value for one source output variable.</summary>
    public void SetManualOutput(string sourceVariable, int value, bool enabled) =>
        _bridge.SetManualOutput(sourceVariable, value, enabled);

    private void WriteSourceLed(byte[] report)
    {
        try
        {
            lock (_sourceWriteGate)
                PrimarySource.WriteOutput(report);
            _ledWriteFailed = false;
            Log?.Invoke($"led: wrote output {Convert.ToHexString(report).ToLowerInvariant()} to source");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            if (_ledWriteFailed)
                return;
            _ledWriteFailed = true;
            Log?.Invoke($"warning: source LED write failed: {ex.Message}");
        }
    }

    /// <summary>0 = other, 1 = axes (reports 1/2), 2 = buttons (3/0x1C/0x1D).</summary>
    private static int ReportClass(byte[] report) => report.Length == 0 ? 0 : report[0] switch
    {
        1 or 2 => 1,
        3 or 0x1C or 0x1D => 2,
        _ => 0,
    };
}
