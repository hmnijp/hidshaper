using HidShaper.Core.Profiles;

namespace HidShaper.Core.Translation;

/// <summary>
/// Profile-driven translation facade. Feed raw source reports into <see cref="SourceReport"/>
/// and call <see cref="Tick"/> periodically. Mapping mode "remap" is delegated to
/// <see cref="RemapEngine"/>; this class handles raw passthrough, LED, HID feature
/// reports and GET_REPORT answers.
/// </summary>
public sealed class Bridge : IFeatureReports, IOutputReports
{
    private readonly ResolvedProfile _profile;
    private readonly RemapEngine? _remap;
    private readonly Dictionary<string, (ReportDefinition Report, ReportField Field)> _sourceOutputs;
    private readonly Dictionary<string, (ReportDefinition Report, ReportField Field)> _targetOutputs;
    private readonly Dictionary<int, ReportDefinition> _targetOutputReports = new();
    private readonly Dictionary<int, ReportDefinition> _sourceOutputReports = new();
    private readonly Dictionary<int, byte[]> _targetOutputState = new();
    private readonly object _outputGate = new();
    private readonly Dictionary<string, int> _manualOutputValues = new(StringComparer.Ordinal);
    private ReportDefinition? _keepAliveReport;
    private bool _outputPending;
    private double _lastKeepAliveMs = double.NaN;
    private bool _keepAliveFlip;
    private readonly Dictionary<int, FeatureReportDefinition> _tgtFeatures = new();
    private readonly Dictionary<int, string> _tgtFeatureNames = new();
    private readonly Dictionary<int, (FeatureReportDefinition Target, FeatureReportDefinition Source, string SourceName)> _featureRoutes = new();
    private readonly object _featureGate = new();
    private readonly Dictionary<int, byte[]> _featureState = new();
    private readonly HashSet<int> _featureDirty = new();
    private readonly Dictionary<string, Dictionary<string, int>> _manualFeatureFields = new();

    public Bridge(ResolvedProfile profile)
    {
        _profile = profile;
        Mode = profile.Mode;
        if (Mode == BridgeMode.Remap)
            _remap = new RemapEngine(profile);

        var timing = profile.Timing;
        ReportIntervalMs = timing.ReportIntervalMs;
        LongPressMs = timing.LongPressMs;
        ShortPulseMs = timing.ShortPulseMs;

        var from = profile.From;
        var to = profile.To ?? throw new InvalidOperationException("monitor profiles do not use a bridge target");

        _sourceOutputs = ProfileValidator.OutputVariablesOf(from);
        _targetOutputs = ProfileValidator.OutputVariablesOf(to);
        foreach (var rep in from.Reports ?? [])
        {
            if ((rep.Kind ?? "variables") == "output")
                _sourceOutputReports[rep.Id] = rep;
        }

        foreach (var rep in to.Reports ?? [])
        {
            if ((rep.Kind ?? "variables") == "output")
                _targetOutputReports[rep.Id] = rep;
        }

        var sourceFeatures = from.Features?.Set ?? [];
        foreach (var (name, targetDef) in to.Features?.Set ?? [])
        {
            _tgtFeatures[targetDef.Id] = targetDef;
            _tgtFeatureNames[targetDef.Id] = name;
        }
        foreach (var (sourceName, targetName) in profile.Features)
        {
            if (!sourceFeatures.TryGetValue(sourceName, out var sourceDef))
                continue;
            if (!(to.Features?.Set ?? []).TryGetValue(targetName, out var targetDef))
                continue;
            _featureRoutes[targetDef.Id] = (targetDef, sourceDef, sourceName);
        }

        RefreshKeepAliveReport();
    }

    public ResolvedProfile Profile => _profile;

    public BridgeMode Mode { get; }

    /// <summary>Diagnostic messages for host feature reports (every id, including unknown ones).</summary>
    public event Action<string>? Log;

    /// <summary>
    /// Raised when a host request or a manual override left work for the next
    /// <see cref="Tick"/> (feature/output reports), so the pump can wake up instead of polling.
    /// </summary>
    public event Action? Wake;

    public bool Attached { get; private set; }

    public double ReportIntervalMs { get; set; }

    public double LongPressMs { get; set; }

    public double ShortPulseMs { get; set; }

    public void Attach()
    {
        Attached = true;
        _remap?.Attach();
    }

    public void Detach()
    {
        Attached = false;
        _remap?.Detach();
    }

    /// <summary>Consumes one raw report routed from a specific source role (multi-source profiles).</summary>
    public void SourceReport(string role, ReadOnlySpan<byte> report, double nowMs, BridgeOutput output)
    {
        if (_remap is not null)
        {
            if (Attached && report.Length > 0)
                _remap.SourceReport(role, report, nowMs, output);
            return;
        }

        SourceReport(report, nowMs, output);
    }

    /// <summary>Consumes one raw report from the source device (report id in byte 0).</summary>
    public void SourceReport(ReadOnlySpan<byte> report, double nowMs, BridgeOutput output)
    {
        if (report.Length == 0 || !Attached)
            return;

        if (_remap is not null)
        {
            _remap.SourceReport(report, nowMs, output);
            return;
        }

        if (Mode == BridgeMode.Passthrough)
            output.Reports.Add(report.ToArray());
    }

    /// <summary>Runs timers and emits due reports.</summary>
    public void Tick(double nowMs, BridgeOutput output)
    {
        if (!Attached)
            return;

        EmitSourceOutputs(nowMs, output);
        EmitSourceFeatures(output);
        _remap?.Tick(nowMs, output);
    }

    /// <summary>
    /// Earliest time at which <see cref="Tick"/> has work to do with no new source reports,
    /// or <see cref="double.PositiveInfinity"/> when the bridge can sleep until the next report.
    /// </summary>
    public double NextDueMs(double nowMs)
    {
        if (!Attached)
            return double.PositiveInfinity;

        var due = _remap?.NextDueMs(nowMs) ?? double.PositiveInfinity;
        bool outputPending;
        double keepAliveDue = double.PositiveInfinity;
        lock (_outputGate)
        {
            outputPending = _outputPending;
            if (_keepAliveReport is not null && _manualOutputValues.Count > 0 && !double.IsNaN(_lastKeepAliveMs))
                keepAliveDue = _lastKeepAliveMs + _keepAliveReport.KeepAlive!.PeriodMs;
        }

        if (outputPending)
            due = nowMs;
        else if (keepAliveDue < due)
            due = keepAliveDue;

        bool featurePending;
        lock (_featureGate)
            featurePending = _featureDirty.Count > 0;
        if (featurePending)
            due = nowMs;

        return due <= nowMs ? nowMs : due;
    }

    /// <summary>Answers GET_REPORT for the target device (payload without report id).</summary>
    public byte[]? GetReport(int reportId)
    {
        if (_remap is not null)
        {
            var mapped = _remap.GetReport(reportId);
            if (mapped is not null)
                return mapped;
        }

        if (_targetOutputReports.TryGetValue(reportId, out var outputReport))
        {
            var length = OutputPayloadLength(outputReport);
            lock (_outputGate)
            {
                var buf = new byte[length];
                if (_targetOutputState.TryGetValue(reportId, out var state))
                    state.AsSpan(0, Math.Min(state.Length, buf.Length)).CopyTo(buf);
                return buf;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public byte[]? GetFeatureReport(int reportId)
    {
        if (!_tgtFeatures.TryGetValue(reportId, out var target))
            return null;

        var length = Math.Max(0, ProfileValidator.FeatureReportLength(target) - 1);
        var result = new byte[length];
        lock (_featureGate)
        {
            if (_featureState.TryGetValue(reportId, out var state))
            {
                state.AsSpan(0, Math.Min(state.Length, length)).CopyTo(result);
                return result;
            }
        }

        var defaults = FeatureReportBuilder.Build(target, new Dictionary<string, int>());
        if (defaults.Length > 1)
            defaults.AsSpan(1, Math.Min(defaults.Length - 1, length)).CopyTo(result);
        return result;
    }

    /// <inheritdoc />
    public void SetOutputReport(int reportId, ReadOnlySpan<byte> payload)
    {
        if (!_targetOutputReports.TryGetValue(reportId, out var report))
            return;
        var length = OutputPayloadLength(report);
        var copy = new byte[length];
        payload[..Math.Min(payload.Length, length)].CopyTo(copy);
        var wake = false;
        lock (_outputGate)
        {
            _targetOutputState[reportId] = copy;
            if (_profile.Outputs.Count > 0)
            {
                _outputPending = true;
                wake = true;
            }
        }

        if (wake)
            Wake?.Invoke();
    }

    /// <summary>Sets or clears a manual value for a source output variable (settings override).</summary>
    public void SetManualOutput(string sourceVariable, int value, bool enabled)
    {
        lock (_outputGate)
        {
            if (enabled)
                _manualOutputValues[sourceVariable] = value;
            else
                _manualOutputValues.Remove(sourceVariable);
            _outputPending = true;
            _lastKeepAliveMs = double.NaN;
            RefreshKeepAliveReport();
        }

        Wake?.Invoke();
    }

    /// <inheritdoc />
    public void SetFeature(int reportId, ReadOnlySpan<byte> payload)
    {
        var hex = Convert.ToHexString(payload).ToLowerInvariant();
        if (!_tgtFeatures.TryGetValue(reportId, out var target))
        {
            Log?.Invoke($"feature: unknown id 0x{reportId:X2} len {payload.Length} data {hex}");
            return;
        }

        Log?.Invoke($"feature: set {_tgtFeatureNames.GetValueOrDefault(reportId, "?")} id 0x{reportId:X2} len {payload.Length} data {hex}");
        var payloadLength = Math.Max(0, ProfileValidator.FeatureReportLength(target) - 1);
        var copy = new byte[payloadLength];
        payload[..Math.Min(payload.Length, payloadLength)].CopyTo(copy);
        var dirty = false;
        lock (_featureGate)
        {
            _featureState[reportId] = copy;
            if (_featureRoutes.ContainsKey(reportId))
            {
                _featureDirty.Add(reportId);
                dirty = true;
            }
        }

        if (dirty)
            Wake?.Invoke();
    }

    /// <summary>Locks one source feature field to a manual value (ignores bridged values for it).</summary>
    public void SetManualFeatureField(string featureName, string fieldName, int value)
    {
        lock (_featureGate)
        {
            if (!_manualFeatureFields.TryGetValue(featureName, out var fields))
            {
                fields = new Dictionary<string, int>();
                _manualFeatureFields[featureName] = fields;
            }

            fields[fieldName] = value;
        }
    }

    /// <summary>Releases a source feature field back to the profile forwarding.</summary>
    public void ClearManualFeatureField(string featureName, string fieldName)
    {
        lock (_featureGate)
        {
            if (!_manualFeatureFields.TryGetValue(featureName, out var fields))
                return;
            fields.Remove(fieldName);
            if (fields.Count == 0)
                _manualFeatureFields.Remove(featureName);
        }
    }

    /// <summary>Copies manual feature/LED state when the bridge is hot-swapped.</summary>
    internal void CopyManualState(Bridge previous)
    {
        lock (previous._featureGate)
        {
            foreach (var (feature, fields) in previous._manualFeatureFields)
                _manualFeatureFields[feature] = new Dictionary<string, int>(fields);
        }

        lock (previous._outputGate)
        {
            _manualOutputValues.Clear();
            foreach (var (variable, value) in previous._manualOutputValues)
                _manualOutputValues[variable] = value;
            _outputPending = previous._outputPending;
        }

        RefreshKeepAliveReport();
    }

    /// <summary>
    /// Cache of the source output report that carries the manual keep-alive bit.
    /// Recomputed only when manual output overrides change, not on every tick.
    /// </summary>
    private void RefreshKeepAliveReport()
    {
        _keepAliveReport = null;
        foreach (var report in _sourceOutputReports.Values)
        {
            if (report.KeepAlive is not null && HasManualInReport(report))
            {
                _keepAliveReport = report;
                return;
            }
        }
    }

    private void EmitSourceFeatures(BridgeOutput output)
    {
        List<(FeatureReportDefinition Target, FeatureReportDefinition Source, byte[] Payload, Dictionary<string, int>? Manual)>? pending = null;
        lock (_featureGate)
        {
            if (_featureDirty.Count == 0)
                return;
            pending = [];
            foreach (var id in _featureDirty.OrderBy(i => i))
            {
                if (!_featureRoutes.TryGetValue(id, out var route))
                    continue;
                Dictionary<string, int>? manual = null;
                if (_manualFeatureFields.TryGetValue(route.SourceName, out var fields))
                {
                    manual = new Dictionary<string, int>(fields);
                    var sourceFields = route.Source.Fields ?? [];
                    if (sourceFields.Length > 0 && sourceFields.All(f => manual.ContainsKey(f.Name)))
                        continue; // the whole source feature is controlled manually
                }

                pending.Add((route.Target, route.Source, _featureState[id], manual));
            }

            _featureDirty.Clear();
        }

        foreach (var (target, source, payload, manual) in pending)
            output.SourceFeatureReports.Add(BuildSourceFeature(source, target, payload, manual));
    }

    private static byte[] BuildSourceFeature(
        FeatureReportDefinition source,
        FeatureReportDefinition target,
        byte[] targetPayload,
        Dictionary<string, int>? manual)
    {
        var report = new byte[ProfileValidator.FeatureReportLength(source)];
        report[0] = (byte)source.Id;
        var targetFields = target.Fields ?? [];
        foreach (var sf in source.Fields ?? [])
        {
            if (manual is not null && manual.TryGetValue(sf.Name, out var manualValue))
            {
                WriteSourceField(report, sf, (ulong)Math.Max(0, manualValue), applyMask: true);
                continue;
            }

            var tf = targetFields.FirstOrDefault(f => f.Name == sf.Name);
            if (tf is null)
                continue;

            if (sf.Bit is not null)
            {
                if (tf.Bit is not { } targetBit || tf.Offset >= targetPayload.Length)
                    continue;
                if (((targetPayload[tf.Offset] >> targetBit) & 1) != 0)
                    WriteSourceField(report, sf, 1, applyMask: false);
                continue;
            }

            if (sf.Type is null || tf.Type is null)
                continue;

            var value = ReportCodec.ReadUnsigned(targetPayload, tf.Offset, tf.Type);
            if (tf.Mask is { } targetMask)
                value &= (ulong)targetMask;
            value = ConvertFeatureValue(value, tf, sf);
            WriteSourceField(report, sf, value, applyMask: false);
        }

        return report;
    }

    private static void WriteSourceField(byte[] report, FeatureField field, ulong value, bool applyMask)
    {
        if (field.Bit is { } bit)
        {
            if (value != 0)
                report[1 + field.Offset] |= (byte)(1 << bit);
            return;
        }

        if (field.Type is null)
            return;
        if (applyMask && field.Mask is { } mask)
            value &= (ulong)mask;
        ReportCodec.WriteUnsigned(report.AsSpan(1), field.Offset, field.Type, value);
    }

    private static ulong ConvertFeatureValue(ulong value, FeatureField target, FeatureField source)
    {
        if (target.Range is { Length: 2 } targetRange && source.Range is { Length: 2 } sourceRange)
        {
            var (tmin, tmax) = (targetRange[0], targetRange[1]);
            var (smin, smax) = (sourceRange[0], sourceRange[1]);
            if (tmax != tmin)
            {
                var scaled = smin + ((double)value - tmin) * (smax - smin) / (tmax - tmin);
                var rounded = Math.Round(scaled, MidpointRounding.AwayFromZero);
                if (rounded < smin)
                    rounded = smin;
                else if (rounded > smax)
                    rounded = smax;
                value = (ulong)(long)rounded;
            }
        }
        else if (source.Range is { Length: 2 } onlySource)
        {
            if (value < (ulong)onlySource[0])
                value = (ulong)onlySource[0];
            else if (value > (ulong)onlySource[1])
                value = (ulong)onlySource[1];
        }

        if (source.Mask is { } sourceMask)
            value &= (ulong)sourceMask;
        return value;
    }

    private void EmitSourceOutputs(double nowMs, BridgeOutput output)
    {
        if ((_profile.Outputs.Count == 0 && _manualOutputValues.Count == 0) || _sourceOutputReports.Count == 0)
            return;

        lock (_outputGate)
        {
            var keepAliveReport = _keepAliveReport;
            var keepAliveDue = keepAliveReport is not null && _manualOutputValues.Count > 0 && !double.IsNaN(_lastKeepAliveMs) &&
                               nowMs - _lastKeepAliveMs >= keepAliveReport.KeepAlive!.PeriodMs;

            if (!_outputPending && !keepAliveDue)
                return;

            var pending = _outputPending;
            _outputPending = false;
            var keepAliveTick = !pending;

            var payloads = new Dictionary<int, byte[]>();
            foreach (var (id, report) in _sourceOutputReports)
                payloads[id] = new byte[OutputPayloadLength(report)];

            foreach (var rule in _profile.Outputs)
            {
                if (!_sourceOutputs.TryGetValue(rule.To, out var source) ||
                    !_targetOutputs.TryGetValue(rule.From, out var target))
                    continue;
                var targetPayload = GetTargetOutputPayload(target.Report);
                var raw = (double)ReportCodec.ReadField(targetPayload, target.Field);
                var value = RemapEngine.TransformValue(rule.Transform, raw, 1.0);
                ReportCodec.WriteField(payloads[source.Report.Id], source.Field, (int)Math.Round(value, MidpointRounding.AwayFromZero));
            }

            foreach (var (variable, value) in _manualOutputValues)
            {
                if (_sourceOutputs.TryGetValue(variable, out var source))
                    ReportCodec.WriteField(payloads[source.Report.Id], source.Field, value);
            }

            foreach (var (id, report) in _sourceOutputReports.OrderBy(kv => kv.Key))
            {
                if (keepAliveTick && (report.KeepAlive is null || !HasManualInReport(report)))
                    continue;
                var payload = payloads[id];
                var prefix = report.Id == 0 ? 0 : 1;
                var wire = new byte[prefix + payload.Length];
                if (prefix == 1)
                    wire[0] = (byte)id;
                payload.CopyTo(wire, prefix);
                if (keepAliveTick && report.KeepAlive is { } keepAlive)
                {
                    var index = prefix + keepAlive.Offset;
                    if (index >= 0 && index < wire.Length)
                    {
                        var bit = 1 << keepAlive.Bit;
                        if (_keepAliveFlip)
                            wire[index] |= (byte)bit;
                        else
                            wire[index] &= (byte)~bit;
                    }
                }

                output.SourceOutputReports.Add(wire);
            }

            if (keepAliveTick)
            {
                _keepAliveFlip = !_keepAliveFlip;
                _lastKeepAliveMs = nowMs;
            }
            else if (keepAliveReport is not null)
            {
                _lastKeepAliveMs = nowMs;
                _keepAliveFlip = true;
            }
            else
            {
                _lastKeepAliveMs = double.NaN;
            }
        }
    }

    private bool HasManualInReport(ReportDefinition report)
    {
        foreach (var variable in _manualOutputValues.Keys)
        {
            if (_sourceOutputs.TryGetValue(variable, out var source) && source.Report.Id == report.Id)
                return true;
        }

        return false;
    }

    private byte[] GetTargetOutputPayload(ReportDefinition report)
    {
        if (_targetOutputState.TryGetValue(report.Id, out var state))
            return state;
        return new byte[OutputPayloadLength(report)];
    }

    /// <summary>Payload size without the report id byte; report id 0 has no id byte on the wire.</summary>
    private static int OutputPayloadLength(ReportDefinition report) =>
        Math.Max(0, ProfileValidator.ReportLength(report) - (report.Id == 0 ? 0 : 1));

}
