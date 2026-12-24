using System.Globalization;

namespace HidShaper.Core.UsbIp;

/// <summary>
/// Cross-thread timing counters in milliseconds.
/// <para>
/// send: source report read -> RET_SUBMIT written to the socket (includes bridge
/// coalescing/rate limiting and URB queueing);
/// urb: interrupt-IN URB parked -> its reply written to the socket.
/// </para>
/// </summary>
public sealed class LatencyStats
{
    private readonly object _gate = new();
    private long _sendCount;
    private double _sendSum;
    private double _sendMax;
    private double _sendMin = double.PositiveInfinity;
    private long _urbCount;
    private double _urbSum;
    private double _urbMax;
    private double _urbMin = double.PositiveInfinity;

    public long SendCount
    {
        get { lock (_gate) return _sendCount; }
    }

    public long UrbCount
    {
        get { lock (_gate) return _urbCount; }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _sendCount = 0;
            _sendSum = 0;
            _sendMax = 0;
            _sendMin = double.PositiveInfinity;
            _urbCount = 0;
            _urbSum = 0;
            _urbMax = 0;
            _urbMin = double.PositiveInfinity;
        }
    }

    public void AddSend(double milliseconds)
    {
        lock (_gate)
        {
            _sendCount++;
            _sendSum += milliseconds;
            if (milliseconds > _sendMax)
                _sendMax = milliseconds;
            if (milliseconds < _sendMin)
                _sendMin = milliseconds;
        }
    }

    public void AddUrbWait(double milliseconds)
    {
        lock (_gate)
        {
            _urbCount++;
            _urbSum += milliseconds;
            if (milliseconds > _urbMax)
                _urbMax = milliseconds;
            if (milliseconds < _urbMin)
                _urbMin = milliseconds;
        }
    }

    /// <summary>One-line summary for the last window; counters are reset afterwards.</summary>
    public string FormatAndReset(double windowSeconds)
    {
        lock (_gate)
        {
            var parts = new List<string>(2);
            if (_sendCount > 0)
            {
                var hz = windowSeconds > 0 ? _sendCount / windowSeconds : 0;
                parts.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "src->send n={0} ({1:0} Hz) avg={2:0.00} max={3:0.00} ms",
                    _sendCount, hz, _sendSum / _sendCount, _sendMax));
            }

            if (_urbCount > 0)
            {
                parts.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "urb-wait n={0} avg={1:0.00} max={2:0.00} ms",
                    _urbCount, _urbSum / _urbCount, _urbMax));
            }

            if (parts.Count == 0)
                parts.Add("idle");

            Reset();
            return string.Join(" | ", parts);
        }
    }
}
