using System.Buffers.Binary;
using System.Globalization;

namespace HidShaper.Core.UsbIp;

/// <summary>
/// State machine of the emulated device: host-facing input queue, parked
/// interrupt-IN URBs, control requests and the LED/ring mask.
/// </summary>
/// <remarks>
/// Replies go back on the connection that submitted the URB: the driver can
/// open a second IMPORT connection (reattach attempt) while the old one is
/// still carrying traffic, and a reply on the wrong socket would be lost.
/// </remarks>
public sealed class VirtualDevice
{
    private readonly record struct PendingReport(byte[] Data, double? SourceTimestampMs);

    private readonly record struct UrbWaiter(uint Sequence, int Length, double ParkedMs, IUrbChannel? Channel);

    private readonly object _gate = new();
    private readonly List<PendingReport> _pending = [];
    private readonly List<UrbWaiter> _waiters = [];
    private readonly List<IUrbChannel> _live = [];
    private readonly UsbDescriptorSet _descriptors;
    private readonly IFeatureReports? _features;
    private readonly IReadOnlySet<int> _outputReportIds;
    private readonly TextWriter? _trace;
    private readonly Action<string>? _log;
    private int _configuration;

    public VirtualDevice(
        UsbDescriptorSet descriptors,
        IFeatureReports? features = null,
        TextWriter? trace = null,
        Action<string>? log = null,
        IReadOnlyCollection<int>? outputReportIds = null)
    {
        _descriptors = descriptors;
        _features = features;
        _trace = trace;
        _log = log;
        _outputReportIds = new HashSet<int>(outputReportIds ?? []);
    }

    public UsbDescriptorSet Descriptors => _descriptors;

    /// <summary>True after the host selected a non-zero configuration.</summary>
    public bool Enabled
    {
        get { lock (_gate) return _configuration != 0; }
    }

    public int Configuration
    {
        get { lock (_gate) return _configuration; }
    }

    public long ReportsSent { get; private set; }

    public long UnlinkCount { get; private set; }

    public LatencyStats Stats { get; } = new();

    public int PendingCount
    {
        get { lock (_gate) return _pending.Count; }
    }

    public int WaiterCount
    {
        get { lock (_gate) return _waiters.Count; }
    }

    public int LiveConnectionCount
    {
        get { lock (_gate) return _live.Count; }
    }

    public void ConnectionOpened(IUrbChannel channel)
    {
        lock (_gate)
            _live.Add(channel);
    }

    public void ConnectionClosed(IUrbChannel channel)
    {
        lock (_gate)
        {
            // Only this connection's parked URBs are dropped: a short-lived
            // DEVLIST probe must not disturb a connection that is serving.
            _waiters.RemoveAll(w => ReferenceEquals(w.Channel, channel));
            _live.RemoveAll(c => ReferenceEquals(c, channel));

            if (_live.Count == 0)
            {
                _configuration = 0;
                _pending.Clear();
                _waiters.Clear();
            }
        }
    }

    /// <summary>
    /// Queues an input report for the host, or hands it to a parked URB.
    /// <paramref name="sourceTimestampMs"/> feeds the source-to-send latency stats.
    /// </summary>
    public void PushInput(ReadOnlySpan<byte> report, double? sourceTimestampMs = null)
    {
        if (!Enabled)
            return;

        lock (_gate)
        {
            if (_waiters.Count > 0)
            {
                var waiter = _waiters[0];
                _waiters.RemoveAt(0);
                var data = report.Length > waiter.Length ? report[..waiter.Length] : report;
                ReportsSent++;
                var sentAt = MonotonicTime.NowMs;
                SendReply(waiter.Channel, waiter.Sequence, UsbIpProtocol.StatusOk, data);
                Trace(data, sourceTimestampMs, sentAt);
                Stats.AddUrbWait(sentAt - waiter.ParkedMs);
                if (sourceTimestampMs is { } ts)
                    Stats.AddSend(sentAt - ts);
                return;
            }

            if (_pending.Count > 64)
                _pending.RemoveAt(0);
            _pending.Add(new PendingReport(report.ToArray(), sourceTimestampMs));
        }
    }

    /// <summary>Handles one CMD_SUBMIT; <paramref name="header"/> is the raw 48-byte command header.</summary>
    public void Submit(ReadOnlySpan<byte> header, ReadOnlySpan<byte> outData, IUrbChannel? channel)
    {
        var command = UsbIpFraming.Parse(header);
        var setup = header[40..48];

        if (command.IsControl)
        {
            var isIn = (setup[0] & 0x80) != 0;
            var (status, data) = HandleControl(setup, outData);
            ReadOnlySpan<byte> reply = isIn && status == UsbIpProtocol.StatusOk ? data : [];
            SendReply(channel, command.Sequence, status, reply);
            return;
        }

        if (command.BufferLength > UsbIpProtocol.MaxTransferLength)
        {
            SendReply(channel, command.Sequence, UsbIpProtocol.StatusStall, []);
            return;
        }

        var endpoint = command.EndpointAddress;
        if (endpoint == UsbIpProtocol.InterruptIn)
        {
            SubmitInterruptIn(command, channel);
            return;
        }

        if (endpoint == UsbIpProtocol.InterruptOut)
        {
            if (outData.Length > 0)
            {
                int reportId;
                ReadOnlySpan<byte> payload;
                if (_outputReportIds.Contains(0))
                {
                    reportId = 0;
                    payload = outData;
                }
                else if (outData.Length >= 2 && _outputReportIds.Contains(outData[0]))
                {
                    reportId = outData[0];
                    payload = outData[1..];
                }
                else
                {
                    reportId = outData[0];
                    payload = outData.Length > 1 ? outData[1..] : ReadOnlySpan<byte>.Empty;
                }

                if (_features is IOutputReports outputs)
                    outputs.SetOutputReport(reportId, payload);
                _log?.Invoke(
                    $"output: interrupt OUT id {reportId} {Convert.ToHexString(outData).ToLowerInvariant()}");
            }

            SendReply(channel, command.Sequence, UsbIpProtocol.StatusOk, []);
            return;
        }

        SendReply(channel, command.Sequence, UsbIpProtocol.StatusStall, []);
    }

    /// <summary>Handles CMD_UNLINK: drops the parked URB it refers to, then acknowledges.</summary>
    public void Unlink(ReadOnlySpan<byte> header, IUrbChannel? channel)
    {
        var command = UsbIpFraming.Parse(header);
        lock (_gate)
        {
            for (var i = 0; i < _waiters.Count; i++)
            {
                if (_waiters[i].Sequence != command.TargetSequence)
                    continue;
                _waiters.RemoveAt(i);
                break;
            }

            UnlinkCount++;
        }

        channel?.Send(UsbIpFraming.BuildUnlinkReply(command.Sequence));
    }

    /// <summary>Control pipe: standard and HID class requests.</summary>
    public (int Status, byte[] Data) HandleControl(ReadOnlySpan<byte> setup, ReadOnlySpan<byte> outData)
    {
        if (setup.Length < 8)
            return (UsbIpProtocol.StatusStall, []);

        var requestType = setup[0];
        var request = setup[1];
        var value = BinaryPrimitives.ReadUInt16LittleEndian(setup[2..]);
        var length = BinaryPrimitives.ReadUInt16LittleEndian(setup[6..]);
        var isIn = (requestType & 0x80) != 0;

        switch ((requestType >> 5) & 0x03)
        {
            case 0: // standard
                return HandleStandard(request, value, length, isIn);

            case 1 when (requestType & 0x1F) == 1: // class, interface
                return HandleClass(request, value, length, outData);

            default:
                return (UsbIpProtocol.StatusStall, []);
        }
    }

    private (int Status, byte[] Data) HandleStandard(byte request, ushort value, int length, bool isIn)
    {
        switch (request)
        {
            case 0x06: // GET_DESCRIPTOR
            {
                var type = (byte)(value >> 8);
                var index = (byte)(value & 0xFF);
                byte[]? data = type switch
                {
                    0x01 => _descriptors.DeviceDescriptor,
                    0x02 => _descriptors.ConfigurationDescriptor,
                    0x03 => _descriptors.StringDescriptor(index),
                    0x21 => _descriptors.HidClassDescriptor,
                    0x22 => _descriptors.HidReportDescriptor,
                    _ => null,
                };

                if (data is null)
                    return (UsbIpProtocol.StatusStall, []);
                return (UsbIpProtocol.StatusOk, data.Length > length ? data[..length] : data);
            }

            case 0x09: // SET_CONFIGURATION
                lock (_gate)
                    _configuration = value & 0xFF;
                return (UsbIpProtocol.StatusOk, []);

            case 0x08: // GET_CONFIGURATION
                return (UsbIpProtocol.StatusOk, [(byte)Configuration]);

            case 0x0A or 0x0B or 0x03 or 0x01 or 0x07:
                // interfaces, features, status of an endpoint: accepted, zeros when read
                return (UsbIpProtocol.StatusOk, isIn ? new byte[length] : []);

            case 0x00: // GET_STATUS
                return (UsbIpProtocol.StatusOk, [0, 0]);

            default:
                return (UsbIpProtocol.StatusStall, []);
        }
    }

    private (int Status, byte[] Data) HandleClass(byte request, ushort value, int length, ReadOnlySpan<byte> outData)
    {
        if (_log is not null)
        {
            var reportType = (byte)(value >> 8);
            var reportId = value & 0xFF;
            var data = outData.Length > 0
                ? $" data {Convert.ToHexString(outData).ToLowerInvariant()}"
                : "";
            _log(
                $"hid: class req 0x{request:X2} type 0x{reportType:X2} id 0x{reportId:X2} " +
                $"len {length}{data}");
        }

        switch (request)
        {
            case 0x0A or 0x0B: // SET_IDLE / SET_PROTOCOL
                return (UsbIpProtocol.StatusOk, []);

            case 0x09: // SET_REPORT: output (0x02) or feature (0x03)
            {
                var reportType = (byte)(value >> 8);
                var reportId = value & 0xFF;
                if (reportType is 0x02 or 0x03 && outData.Length > 0)
                {
                    var payload = outData;
                    if (reportType == 0x02 && reportId == 0 && _outputReportIds.Contains(0))
                    {
                        // Unnumbered output report: no report id byte on the wire.
                    }
                    else if (reportId == 0)
                    {
                        reportId = payload[0];
                        payload = payload[1..];
                    }
                    else if (payload.Length >= 2 && payload[0] == reportId)
                    {
                        // Windows sends the report buffer with the report id as its first byte.
                        payload = payload[1..];
                    }

                    if (reportType == 0x03)
                    {
                        _features?.SetFeature(reportId, payload);
                    }
                    else if (_features is IOutputReports outputs)
                    {
                        outputs.SetOutputReport(reportId, payload);
                        _log?.Invoke(
                            $"output: SET_REPORT id {reportId} " +
                            Convert.ToHexString(outData).ToLowerInvariant());
                    }
                }

                return (UsbIpProtocol.StatusOk, []);
            }

            case 0x01: // GET_REPORT
            {
                var reportType = (byte)(value >> 8);
                var reportId = value & 0xFF;
                var data = new byte[length];
                var payload = reportType == 0x03
                    ? _features?.GetFeatureReport(reportId)
                    : _features?.GetReport(reportId);
                if (payload is not null)
                    payload.AsSpan(0, Math.Min(payload.Length, data.Length)).CopyTo(data);
                return (UsbIpProtocol.StatusOk, data);
            }

            default:
                return (UsbIpProtocol.StatusStall, []);
        }
    }

    private void SubmitInterruptIn(UsbIpCommandHeader command, IUrbChannel? channel)
    {
        var length = (int)command.BufferLength;
        lock (_gate)
        {
            if (_pending.Count > 0)
            {
                var (data, sourceTimestamp) = _pending[0];
                _pending.RemoveAt(0);
                var reply = data.Length > length ? data.AsSpan(0, length) : data;
                ReportsSent++;
                var sentAt = MonotonicTime.NowMs;
                SendReply(channel, command.Sequence, UsbIpProtocol.StatusOk, reply);
                Trace(reply, sourceTimestamp, sentAt);
                if (sourceTimestamp is { } ts)
                    Stats.AddSend(sentAt - ts);
                return;
            }

            _waiters.Add(new UrbWaiter(command.Sequence, length, MonotonicTime.NowMs, channel));
        }
    }

    private static void SendReply(IUrbChannel? channel, uint sequence, int status, ReadOnlySpan<byte> data)
    {
        if (channel is null)
            return;

        var reply = new byte[UsbIpProtocol.HeaderLength + data.Length];
        UsbIpFraming.WriteReply(reply, UsbIpProtocol.RetSubmit, sequence, status, data.Length);
        data.CopyTo(reply.AsSpan(UsbIpProtocol.HeaderLength));
        channel.Send(reply);
    }

    private void Trace(ReadOnlySpan<byte> data, double? sourceTimestampMs, double sentAtMs)
    {
        if (_trace is null)
            return;

        try
        {
            _trace.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{sentAtMs:F6} {(sourceTimestampMs ?? -1):F6} {Convert.ToHexString(data).ToLowerInvariant()}"));
        }
        catch (IOException)
        {
            // tracing must never take the bridge down
        }
    }
}
