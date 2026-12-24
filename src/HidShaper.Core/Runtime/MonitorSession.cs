using System.Diagnostics;
using HidShaper.Core.Sources;

namespace HidShaper.Core.Runtime;

/// <summary>Lifecycle shared by the bridge and monitor sessions.</summary>
public interface IRunSession : IDisposable
{
    bool Finished { get; }

    double DurationSeconds { get; }

    event Action<string>? Log;

    void Start();

    void Stop();
}

/// <summary>
/// Monitor-only pipeline: reads raw reports from a source and writes a replay-compatible
/// JSON Lines dump (plus an optional raw trace callback). No USB/IP server or virtual
/// device is created.
/// </summary>
public sealed class MonitorSession : IRunSession
{
    private readonly ISourceDevice _source;
    private readonly string? _dumpPath;
    private readonly Action<byte[]>? _sourceTrace;
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Stopwatch _clock = new();
    private Thread? _reader;
    private StreamWriter? _dump;
    private long _reports;
    private volatile bool _finished;
    private bool _started;
    private bool _disposed;

    public MonitorSession(
        ISourceDevice source,
        string? dumpPath = null,
        Action<byte[]>? sourceTrace = null,
        string? deviceId = null)
    {
        _source = source;
        _dumpPath = string.IsNullOrWhiteSpace(dumpPath) ? null : dumpPath;
        _sourceTrace = sourceTrace;
        DeviceId = deviceId ?? "unknown";
    }

    public string DeviceId { get; }

    public string DumpPath => _dumpPath ?? "";

    public long Reports => Interlocked.Read(ref _reports);

    public bool Finished => _finished;

    public double DurationSeconds { get; private set; }

    public event Action<string>? Log;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
            return;

        _source.Open();
        try
        {
            if (_dumpPath is not null)
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(_dumpPath));
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                var stream = new FileStream(_dumpPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                _dump = new StreamWriter(stream, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
                _dump.WriteLine(DumpFile.FormatHeader(DeviceId, DateTimeOffset.Now));
            }
        }
        catch
        {
            _dump?.Dispose();
            _dump = null;
            _source.Dispose();
            throw;
        }

        _started = true;
        _clock.Restart();
        _reader = new Thread(ReaderLoop)
        {
            IsBackground = true,
            Name = "monitor-reader",
        };
        _reader.Start();
    }

    public void Stop()
    {
        _stop.Set();
        try
        {
            _source.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        _reader?.Join(TimeSpan.FromSeconds(2));
        if (_reader is null)
        {
            CloseDump();
            DurationSeconds = _clock.Elapsed.TotalSeconds;
            _finished = true;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
        CloseDump();
        _stop.Dispose();
    }

    private void ReaderLoop()
    {
        var buffer = new byte[256];
        var failures = 0;
        try
        {
            while (!_stop.IsSet)
            {
                SourceReadResult result;
                int length;
                try
                {
                    result = _source.Read(buffer, -1, out length);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (IOException ex)
                {
                    if (failures++ == 0)
                        Log?.Invoke($"warning: monitor source read failed: {ex.Message}");
                    if (_stop.Wait(10))
                        return;
                    continue;
                }

                if (result == SourceReadResult.End)
                    break;
                if (result != SourceReadResult.Report)
                    continue;

                failures = 0;
                var data = buffer.AsSpan(0, length).ToArray();
                var t = _clock.Elapsed.TotalSeconds;
                try
                {
                    _dump?.WriteLine(DumpFile.FormatReport(t, data));
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    Log?.Invoke($"warning: monitor dump write failed: {ex.Message}");
                    CloseDump();
                }

                Interlocked.Increment(ref _reports);
                if (_sourceTrace is not null)
                {
                    try
                    {
                        _sourceTrace(data);
                    }
                    catch (Exception)
                    {
                        // tracing must never take monitoring down
                    }
                }
            }
        }
        finally
        {
            CloseDump();
            DurationSeconds = _clock.Elapsed.TotalSeconds;
            _finished = true;
        }
    }

    private void CloseDump()
    {
        try
        {
            _dump?.Dispose();
        }
        catch (IOException)
        {
        }

        _dump = null;
    }
}
