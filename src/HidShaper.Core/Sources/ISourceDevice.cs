namespace HidShaper.Core.Sources;

public enum SourceReadResult
{
    /// <summary>A report was read into the buffer.</summary>
    Report,

    /// <summary>No report arrived within the timeout.</summary>
    Timeout,

    /// <summary>The source has no more data (replay reached its end).</summary>
    End,
}

/// <summary>A physical or synthetic device that produces raw HID input reports.</summary>
public interface ISourceDevice : IDisposable
{
    /// <summary>Human-readable description, e.g. <c>hid 1234:5678 usage 0001/0004</c>.</summary>
    string Description { get; }

    void Open();

    /// <summary>
    /// Reads one input report (first byte is the report id).
    /// Throws <see cref="IOException"/> on device errors and <see cref="ObjectDisposedException"/> after cancellation.
    /// </summary>
    /// <param name="timeoutMs">Milliseconds to wait; -1 waits forever.</param>
    SourceReadResult Read(Span<byte> buffer, int timeoutMs, out int length);

    /// <summary>Writes an output report (e.g. LED state) to the source device.</summary>
    void WriteOutput(ReadOnlySpan<byte> report);

    /// <summary>Writes a feature report (e.g. display control, brightness) to the source device.</summary>
    void WriteFeature(ReadOnlySpan<byte> report);
}
