using System;
using System.IO;
using System.Text;

namespace HidShaper.App;

/// <summary>
/// TextWriter passed to VirtualDevice.Trace. When "Trace" is checked prints the trace line
/// into the GUI log; when "Write Trace" is checked forwards the sent report to trace.log.
/// </summary>
internal sealed class SessionTraceWriter : TextWriter
{
    private readonly Func<bool> _windowEnabled;
    private readonly Action<string> _windowSink;

    public SessionTraceWriter(Func<bool> windowEnabled, Action<string> windowSink)
    {
        _windowEnabled = windowEnabled;
        _windowSink = windowSink;
    }

    public override Encoding Encoding => Encoding.UTF8;

    public override void WriteLine(string? value)
    {
        if (value is null)
            return;
        if (_windowEnabled())
            _windowSink(value);
        TraceLog.WriteTargetLine(value);
    }
}
