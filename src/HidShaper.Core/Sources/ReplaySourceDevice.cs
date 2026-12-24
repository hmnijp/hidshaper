using System.Diagnostics;

namespace HidShaper.Core.Sources;

/// <summary>Replays a dump file, honouring the original report timestamps.</summary>
public sealed class ReplaySourceDevice : ISourceDevice
{
    private readonly IReadOnlyList<DumpEntry> _entries;
    private readonly Stopwatch _clock = new();
    private int _index;

    public ReplaySourceDevice(IReadOnlyList<DumpEntry> entries, string description)
    {
        _entries = entries;
        Description = description;
    }

    public string Description { get; }

    public int Count => _entries.Count;

    public static ReplaySourceDevice FromFile(string path)
    {
        var content = DumpFile.Read(path);
        return new ReplaySourceDevice(content.Entries, $"replay \"{Path.GetFileName(path)}\"");
    }

    public void Open()
    {
        _index = 0;
        _clock.Restart();
    }

    public SourceReadResult Read(Span<byte> buffer, int timeoutMs, out int length)
    {
        length = 0;
        if (_index >= _entries.Count)
            return SourceReadResult.End;

        var entry = _entries[_index];
        var waitMs = (entry.T - _clock.Elapsed.TotalSeconds) * 1000.0;
        if (waitMs > 0)
        {
            if (timeoutMs >= 0 && waitMs > timeoutMs)
            {
                if (timeoutMs > 0)
                    Thread.Sleep(timeoutMs);
                return SourceReadResult.Timeout;
            }

            Thread.Sleep((int)Math.Ceiling(waitMs));
        }

        _index++;
        length = Math.Min(entry.Data.Length, buffer.Length);
        entry.Data.AsSpan(0, length).CopyTo(buffer);
        return SourceReadResult.Report;
    }

    public void WriteOutput(ReadOnlySpan<byte> report)
    {
    }

    public void WriteFeature(ReadOnlySpan<byte> report)
    {
    }

    public void Dispose()
    {
    }
}
