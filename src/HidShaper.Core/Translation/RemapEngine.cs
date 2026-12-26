using System.Globalization;
using HidShaper.Core.Profiles;

namespace HidShaper.Core.Translation;

/// <summary>
/// Generic decode -> mapping rules -> encode engine for "remap" mode. Source devices expose
/// named variables/buttons/keys (possibly prefixed by role); profiles map them to target axes,
/// buttons and keys with scale/ranges, lookup maps, velocity/stateful modes and button modes.
/// </summary>
internal sealed class RemapEngine
{
    private enum ControlKind
    {
        Variable,
        Button,
        Key,
        Pin,
    }

    private sealed class AxisRuntime
    {
        public int LastAbsTransform;
        public int AbsAccum;
        public double ModeValue;
        public double JogNextMs = double.PositiveInfinity;
        public int JogDir;
        public double VelocityAccum;
        public double RampElapsed;
        public int VelocityDelta;
    }

    private sealed class ButtonRuleRuntime
    {
        public bool Prev;
        public bool Active;
        public bool LongActive;
        public bool Toggled;
        public bool SwitchOn;
        public double PressStart;
        public double PulseEnd = double.NegativeInfinity;
        public double NextStart = double.PositiveInfinity;
    }

    private sealed record ButtonRuntimeEntry(ButtonRule Rule, ButtonRuleRuntime Runtime);

    private sealed record SourceAxis(string QualifiedName, ReportField? Field, bool Relative, double DefaultRangeMax);

    private sealed record ControlDescriptor(string QualifiedName, ControlKind Kind, int RoleIndex, double RangeMax);

    private sealed class ControlState
    {
        public double Value;
        public double Delta;
        public double LastMs;
        public bool HasValue;
    }

    private sealed record SourceButtons(int Offset, string Type, IReadOnlyList<(string Name, int Bit)> Names);

    private sealed record SourceKeys(int Offset, int Count);

    private sealed class RoleLayout
    {
        public required string Role { get; init; }
        public required string Prefix { get; init; }
        public required int Index { get; init; }
        public bool UsesReportIds { get; set; }
        public Dictionary<int, List<SourceAxis>> VariablesByReport { get; } = new();
        public Dictionary<int, SourceButtons> ButtonsByReport { get; } = new();
        public Dictionary<int, SourceKeys> KeysByReport { get; } = new();
        public Dictionary<int, string> KeyNamesByCode { get; } = new();
        public List<int> PressedCodes { get; } = [];
    }

    private sealed class TargetAxis
    {
        public required string Axis { get; init; }
        public required ReportField Field { get; init; }
        public required AxisRule Rule { get; init; }
        public required IReadOnlyList<SourceAxis> Sources { get; init; }
        public AxisRuntime Runtime { get; } = new();
        public SourceAxis Source => Sources[0];
        public bool TargetRelative => Field.Relative;
        public bool AllSourcesRelative => Sources.All(s => s.Relative);
    }

    private sealed class TargetReport
    {
        public int Id { get; init; }
        public int WireLength { get; set; }
        public bool HasButtons { get; set; }
        public int ButtonsOffset { get; set; }
        public string ButtonsType { get; set; } = "";
        public Dictionary<string, int> Buttons { get; } = new(StringComparer.Ordinal);
        public bool HasKeys { get; set; }
        public int KeysOffset { get; set; }
        public int KeysCount { get; set; }
        public List<TargetAxis> Axes { get; } = [];

        public bool HasVelocityAxis => Axes.Any(a => a.Rule.Mode == AxisMode.Velocity);
        public bool UsesIdByte => Id != 0;
        public int PayloadLength => WireLength - (UsesIdByte ? 1 : 0);
    }

    private readonly ResolvedProfile _profile;
    private readonly DeviceDocument _to;
    private readonly bool _passThrough;
    private readonly double _decayMs;
    private readonly double _emitIntervalMs;
    private readonly List<RoleLayout> _roles = [];
    private readonly Dictionary<string, RoleLayout> _rolesByRole = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SourceAxis> _sourceAxes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ControlDescriptor> _controls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ControlState> _states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _toButtons;
    private readonly Dictionary<string, int> _toKeys;
    private readonly Dictionary<string, int> _toCodes;
    private readonly KeyIdsBlock? _toKeyIds;
    private readonly Dictionary<int, string> _toKeyNamesByCode = new();
    private readonly Dictionary<int, TargetReport> _targetReports = new();
    private readonly List<TargetAxis> _allTargetAxes = [];

    private readonly Dictionary<int, byte[]> _lastWire = new();
    private readonly Dictionary<int, byte[]> _lastPayload = new();
    private readonly List<ButtonRuntimeEntry> _buttonRules = [];

    private readonly HashSet<string> _mappedSourceButtons = new(StringComparer.Ordinal);
    private readonly HashSet<string> _mappedSourceKeys = new(StringComparer.Ordinal);

    private bool _hasVelocityAxis;
    private bool _velocityWasActive;
    private bool _dirty;
    private bool _hasNewInput;
    private double _lastTickMs = double.NaN;
    private double _lastEmitMs = double.NegativeInfinity;

    public RemapEngine(ResolvedProfile profile)
    {
        _profile = profile;
        _to = profile.To ?? throw new InvalidOperationException("remap profile requires a target device");
        _decayMs = Math.Max(0, profile.Timing.RelativeDecayMs);
        _emitIntervalMs = Math.Max(1, profile.Timing.ReportIntervalMs);
        _toButtons = ProfileValidator.AllButtons(_to);
        _toKeys = ProfileValidator.KeyUsagesOf(_to);
        _toCodes = new Dictionary<string, int>(_to.KeyCodes ?? [], StringComparer.Ordinal);
        _toKeyIds = _to.KeyIds;
        foreach (var (name, code) in _toKeys)
            _toKeyNamesByCode[code] = name;

        var sourceRoles = profile.SourceRoles.Count > 0
            ? profile.SourceRoles
            : [new SourceRole("", profile.FromEntry, false)];
        _passThrough = !sourceRoles.Any(r => r.Prefixed);

        foreach (var role in sourceRoles)
            AddRole(role);
        foreach (var pin in profile.Pins)
            RegisterControl(new ControlDescriptor(pin.Name, ControlKind.Pin, 0, pin.RangeMax));

        foreach (var rule in profile.ButtonRules)
            _buttonRules.Add(new ButtonRuntimeEntry(rule, new ButtonRuleRuntime()));

        foreach (var rule in profile.ButtonRules)
        {
            var sourceName = rule.From ?? rule.Name;
            if (FindControl(sourceName) is { } control)
            {
                if (control.Kind == ControlKind.Button)
                    _mappedSourceButtons.Add(sourceName);
                else if (control.Kind == ControlKind.Key)
                    _mappedSourceKeys.Add(sourceName);
            }
        }

        BuildTargetLayout();
    }

    public bool Attached { get; private set; }

    public void Attach()
    {
        Attached = true;
        ResetState();
        _dirty = true;
    }

    public void Detach()
    {
        Attached = false;
        ResetState();
        _dirty = false;
    }

    public void SourceReport(string role, ReadOnlySpan<byte> report, double nowMs, BridgeOutput output)
    {
        if (!Attached || report.Length == 0)
            return;
        if (!_rolesByRole.TryGetValue(role, out var layout))
            return;

        var reportId = 0;
        var payload = report;
        if (layout.UsesReportIds)
        {
            reportId = report[0];
            payload = report[1..];
        }

        var any = false;
        if (layout.ButtonsByReport.TryGetValue(reportId, out var buttons))
        {
            var raw = ReportCodec.ReadUnsigned(payload, buttons.Offset, buttons.Type);
            foreach (var (name, bit) in buttons.Names)
            {
                var pressed = bit is >= 0 and < 64 && ((raw >> bit) & 1) != 0;
                var state = State(layout.Prefix + name);
                state.Value = pressed ? 1 : 0;
                state.LastMs = nowMs;
                state.HasValue = true;
            }

            any = true;
        }

        if (layout.KeysByReport.TryGetValue(reportId, out var keys))
        {
            layout.PressedCodes.Clear();
            foreach (var descriptor in _controls.Values)
            {
                if (descriptor.Kind == ControlKind.Key && descriptor.RoleIndex == layout.Index)
                {
                    var keyState = State(descriptor.QualifiedName);
                    keyState.Value = 0;
                    keyState.LastMs = nowMs;
                    keyState.HasValue = true;
                }
            }

            for (var i = 0; i < keys.Count; i++)
            {
                var offset = keys.Offset + i;
                if (offset < 0 || offset >= payload.Length)
                    continue;
                var code = payload[offset];
                if (code == 0)
                    continue;
                layout.PressedCodes.Add(code);
                if (layout.KeyNamesByCode.TryGetValue(code, out var keyName))
                {
                    var keyState = State(KeyControlName(layout.Prefix, keyName));
                    keyState.Value = 1;
                    keyState.LastMs = nowMs;
                    keyState.HasValue = true;
                }
            }

            any = true;
        }

        if (layout.VariablesByReport.TryGetValue(reportId, out var variables))
        {
            foreach (var variable in variables)
            {
                var value = (int)ReportCodec.ReadField(payload, variable.Field!);
                var state = State(variable.QualifiedName);
                state.LastMs = nowMs;
                state.HasValue = true;
                if (!variable.Relative)
                    state.Value = value;
                else
                {
                    state.Delta += value;
                    IntegrateRelativeSource(variable, value);
                }
            }

            any = true;
        }

        if (_profile.Pins.Count > 0)
            UpdatePins();

        if (any)
        {
            _dirty = true;
            _hasNewInput = true;
        }
    }

    private static string KeyControlName(string prefix, string name) => prefix + "key:" + name;

    private void RegisterControl(ControlDescriptor descriptor)
    {
        _controls[descriptor.QualifiedName] = descriptor;
        _states[descriptor.QualifiedName] = new ControlState();
    }

    private ControlDescriptor? FindControl(string qualified) =>
        _controls.TryGetValue(qualified, out var descriptor) ? descriptor : null;

    private ControlState State(string qualified)
    {
        if (!_states.TryGetValue(qualified, out var state))
        {
            state = new ControlState();
            _states[qualified] = state;
        }

        return state;
    }

    private void UpdatePins()
    {
        foreach (var pin in _profile.Pins)
        {
            var fromState = State(pin.From);
            var pinState = State(pin.Name);
            pinState.Value = EvaluatePin(pin, fromState.Value);
            pinState.LastMs = fromState.LastMs;
            pinState.HasValue = fromState.HasValue;
        }
    }

    private static double EvaluatePin(PinRule pin, double raw)
    {
        double value;
        if (pin.HasCondition)
        {
            value = PinConditionMatches(pin, raw) ? 1 : 0;
        }
        else
        {
            value = TransformValue(pin.Transform, raw, pin.RawRangeMax);
        }

        return ApplyValueType(pin.Type, value);
    }

    private static bool PinConditionMatches(PinRule pin, double raw)
    {
        if (pin.In is { } inValues && inValues.Any(v => Math.Abs(v - raw) < 1e-9))
            return true;
        if (pin.In is not null && pin.Min is null && pin.Max is null)
            return false;
        if (pin.Min is { } min && raw < min)
            return false;
        if (pin.Max is { } max && raw > max)
            return false;
        return pin.Min is not null || pin.Max is not null;
    }

    private static double ApplyValueType(RuleValueType type, double value) => type switch
    {
        RuleValueType.Bool => Math.Abs(value) > 1e-9 ? 1 : 0,
        RuleValueType.Int => Math.Round(value, MidpointRounding.AwayFromZero),
        RuleValueType.UInt => Math.Max(0, Math.Round(value, MidpointRounding.AwayFromZero)),
        _ => value,
    };

    private double GetSourceNumeric(string qualified) => State(qualified).Value;

    public void SourceReport(ReadOnlySpan<byte> report, double nowMs, BridgeOutput output) =>
        SourceReport("", report, nowMs, output);

    public void Tick(double nowMs, BridgeOutput output)
    {
        if (!Attached)
            return;

        var forceEmit = _hasNewInput || double.IsNegativeInfinity(_lastEmitMs);
        _hasNewInput = false;
        var rawDt = double.IsNaN(_lastTickMs) ? 0 : Math.Max(0, nowMs - _lastTickMs);
        _lastTickMs = nowMs;

        if (EvaluateButtonRules(nowMs))
            _dirty = true;

        var velocityActive = false;
        if (_hasVelocityAxis)
        {
            velocityActive = IntegrateVelocity(nowMs, Math.Min(rawDt, 100));
            if (velocityActive || _velocityWasActive)
                _dirty = true;
            _velocityWasActive = velocityActive;
        }

        if (rawDt > 0 && UpdateStatefulAxes(nowMs, rawDt, decayLegacy: !forceEmit))
            _dirty = true;

        if (!_dirty)
            return;
        if (!forceEmit && nowMs - _lastEmitMs < _emitIntervalMs)
            return;

        _dirty = false;
        _lastEmitMs = nowMs;

        ResolveTargetInput(out var targetKeys, out var targetButtons, out var shortCodes, out var longCodes);

        foreach (var target in _targetReports.Values.OrderBy(r => r.Id))
        {
            var wire = BuildReport(target, targetKeys, targetButtons);
            var repeatVelocityDelta = target.HasVelocityAxis &&
                target.Axes.Any(a => a.Rule.Mode == AxisMode.Velocity && a.Runtime.VelocityDelta != 0);
            if (repeatVelocityDelta ||
                !_lastWire.TryGetValue(target.Id, out var last) ||
                !wire.AsSpan().SequenceEqual(last))
            {
                output.Reports.Add(wire);
                _lastWire[target.Id] = wire;
            }
        }

        EmitKeyIdReports(shortCodes, longCodes, output);
        ResetCycleState();
    }

    /// <summary>
    /// Earliest time at which <see cref="Tick"/> still has work to do (button timers,
    /// stateful axes, throttled emission), or infinity when waiting for the next source
    /// report is enough. Used by the session loop to sleep instead of polling every millisecond.
    /// </summary>
    public double NextDueMs(double nowMs)
    {
        if (!Attached)
            return double.PositiveInfinity;

        var due = double.PositiveInfinity;
        if (_hasNewInput || double.IsNegativeInfinity(_lastEmitMs))
            due = nowMs;
        else if (_dirty)
            due = _lastEmitMs + _emitIntervalMs;

        foreach (var entry in _buttonRules)
        {
            var rule = entry.Rule;
            var runtime = entry.Runtime;
            switch (rule.Mode)
            {
                case ButtonRuleMode.Level when rule.HasLongPress && runtime.Prev && !runtime.LongActive:
                    due = Math.Min(due, runtime.PressStart + (rule.LongPressMs ?? _profile.Timing.LongPressMs));
                    break;

                case ButtonRuleMode.Pulse when runtime.Active:
                    due = Math.Min(due, runtime.PulseEnd);
                    break;

                case ButtonRuleMode.Repeat when runtime.Prev:
                    due = Math.Min(due, runtime.NextStart);
                    if (runtime.Active)
                        due = Math.Min(due, runtime.PulseEnd);
                    break;
            }
        }

        foreach (var axis in _allTargetAxes)
        {
            var rule = axis.Rule;
            var runtime = axis.Runtime;
            if (rule.Mode == AxisMode.Jog)
            {
                if (!axis.TargetRelative && runtime.JogDir != 0)
                    due = Math.Min(due, runtime.JogNextMs);
                continue;
            }

            if (axis.TargetRelative)
            {
                if (rule.Mode != AxisMode.Velocity)
                    continue;
                if (CurrentVelocity(axis, nowMs) != 0)
                {
                    due = Math.Min(due, nowMs + _emitIntervalMs);
                    if (rule.ReleaseTimeoutMs > 0)
                        due = Math.Min(due, EarliestRelease(axis, rule.ReleaseTimeoutMs));
                }
                else if (_velocityWasActive)
                {
                    due = Math.Min(due, nowMs);
                }

                continue;
            }

            if (rule.Mode is AxisMode.Spring or AxisMode.Follow)
            {
                due = Math.Min(due, StatefulAxisDue(axis, nowMs));
                continue;
            }

            if (rule.Mode is AxisMode.Absolute or AxisMode.Delta or AxisMode.Accumulate &&
                axis.AllSourcesRelative && runtime.AbsAccum != 0)
            {
                var tau = rule.DecayMs > 0 ? rule.DecayMs : _decayMs;
                if (tau > 0)
                    due = Math.Min(due, nowMs + _emitIntervalMs);
            }
        }

        return due;
    }

    private double CurrentVelocity(TargetAxis axis, double nowMs)
    {
        if (IsReleased(axis, nowMs))
            return 0;
        var raw = CombinedRaw(axis, useDelta: false);
        return TransformValue(axis.Rule, raw, axis.Source.DefaultRangeMax);
    }

    private double StatefulAxisDue(TargetAxis axis, double nowMs)
    {
        var rule = axis.Rule;
        var current = axis.Runtime.ModeValue;
        var stale = rule.Mode == AxisMode.Spring && IsReleased(axis, nowMs);
        var desired = stale ? 0 : AxisDirectValue(axis);
        var limit = AxisLimit(rule, axis.Field);
        var currentRounded = (int)Math.Round(Math.Clamp(current, -limit, limit), MidpointRounding.AwayFromZero);
        var desiredRounded = (int)Math.Round(Math.Clamp(desired, -limit, limit), MidpointRounding.AwayFromZero);
        var due = double.PositiveInfinity;
        if (currentRounded != desiredRounded)
            due = nowMs + _emitIntervalMs;
        if (rule.Mode == AxisMode.Spring && rule.ReleaseTimeoutMs > 0 && !stale)
        {
            var release = EarliestRelease(axis, rule.ReleaseTimeoutMs);
            if (release < due)
                due = release;
        }

        return due;
    }

    private bool IsReleased(TargetAxis axis, double nowMs)
    {
        var timeout = axis.Rule.ReleaseTimeoutMs;
        if (timeout <= 0)
            return false;
        var sources = axis.Sources;
        for (var i = 0; i < sources.Count; i++)
        {
            if (!_states.TryGetValue(sources[i].QualifiedName, out var state) ||
                !state.HasValue ||
                nowMs - state.LastMs > timeout)
                return true;
        }

        return false;
    }

    private double EarliestRelease(TargetAxis axis, int timeoutMs)
    {
        var due = double.PositiveInfinity;
        var sources = axis.Sources;
        for (var i = 0; i < sources.Count; i++)
        {
            if (_states.TryGetValue(sources[i].QualifiedName, out var state) && state.HasValue)
                due = Math.Min(due, state.LastMs + timeoutMs);
        }

        return due;
    }

    private void EmitChangedWire(int reportId, byte[] wire, BridgeOutput output)
    {
        if (_lastWire.TryGetValue(reportId, out var last) && wire.AsSpan().SequenceEqual(last))
            return;
        _lastWire[reportId] = wire;
        output.Reports.Add(wire);
    }

    private void EmitKeyIdReports(List<int> shortCodes, List<int> longCodes, BridgeOutput output)
    {
        if (_toKeyIds is not { } keyIds)
            return;
        var longWire = BuildKeyIdWire(keyIds.LongReport, longCodes, keyIds.Count);
        EmitChangedWire(keyIds.LongReport, longWire, output);
        var shortWire = BuildKeyIdWire(keyIds.ShortReport, shortCodes, keyIds.Count);
        EmitChangedWire(keyIds.ShortReport, shortWire, output);
    }

    private static byte[] BuildKeyIdWire(int reportId, List<int> codes, int count)
    {
        var wire = new byte[1 + count * 2];
        wire[0] = (byte)reportId;
        for (var i = 0; i < codes.Count && i < count; i++)
        {
            wire[1 + i * 2] = (byte)codes[i];
            wire[2 + i * 2] = (byte)(codes[i] >> 8);
        }

        return wire;
    }

    private void ResetCycleState()
    {
        foreach (var state in _states.Values)
            state.Delta = 0;
        foreach (var axis in _allTargetAxes)
            axis.Runtime.VelocityDelta = 0;
    }

    private bool IntegrateVelocity(double nowMs, double dt)
    {
        var anyMotion = false;
        foreach (var axis in _allTargetAxes)
        {
            if (axis.Rule.Mode != AxisMode.Velocity)
                continue;

            var rule = axis.Rule;
            var released = rule.ReleaseTimeoutMs > 0 &&
                axis.Sources.Any(s =>
                {
                    var state = State(s.QualifiedName);
                    return !state.HasValue || nowMs - state.LastMs > rule.ReleaseTimeoutMs;
                });
            var raw = released ? 0 : CombinedRaw(axis, useDelta: false);
            var velocity = TransformValue(rule, raw, axis.Source.DefaultRangeMax);
            if (velocity == 0)
            {
                axis.Runtime.RampElapsed = 0;
                axis.Runtime.VelocityAccum = 0;
                continue;
            }

            anyMotion = true;
            var ramp = 1.0;
            if (rule.RampMs > 0)
            {
                var elapsed = axis.Runtime.RampElapsed + dt;
                axis.Runtime.RampElapsed = elapsed;
                ramp = Math.Min(1.0, elapsed / rule.RampMs);
            }

            var accum = axis.Runtime.VelocityAccum + velocity * ramp * dt / 1000.0;
            var whole = Math.Truncate(accum);
            accum -= whole;
            if (whole != 0)
            {
                var limit = AxisLimit(rule, axis.Field);
                if (Math.Abs(whole) > limit)
                {
                    whole = Math.Sign(whole) * limit;
                    accum = 0;
                }

                axis.Runtime.VelocityDelta += (int)whole;
            }

            axis.Runtime.VelocityAccum = accum;
        }

        return anyMotion || _allTargetAxes.Any(a => a.Rule.Mode == AxisMode.Velocity && a.Runtime.VelocityDelta != 0);
    }

    private bool UpdateStatefulAxes(double nowMs, double dt, bool decayLegacy)
    {
        var changed = false;
        foreach (var axis in _allTargetAxes)
        {
            var rule = axis.Rule;
            if (axis.TargetRelative)
                continue;

            switch (rule.Mode)
            {
                case AxisMode.Follow:
                {
                    var limit = AxisLimit(rule, axis.Field);
                    var desired = AxisDirectValue(axis);
                    var current = axis.Runtime.ModeValue;
                    var next = desired;
                    if (rule.SmoothingMs > 0)
                    {
                        var alpha = 1.0 - Math.Exp(-dt / rule.SmoothingMs);
                        next = current + (desired - current) * alpha;
                    }

                    if (rule.MaxRate > 0)
                    {
                        var maxDelta = rule.MaxRate * dt / 1000.0;
                        var delta = next - current;
                        if (Math.Abs(delta) > maxDelta)
                            next = current + Math.Sign(delta) * maxDelta;
                    }

                    next = Math.Clamp(next, -limit, limit);
                    if (next != current)
                    {
                        axis.Runtime.ModeValue = next;
                        changed = true;
                    }

                    break;
                }

                case AxisMode.Spring:
                {
                    var limit = AxisLimit(rule, axis.Field);
                    var stale = rule.ReleaseTimeoutMs > 0 &&
                        axis.Sources.Any(s =>
                        {
                            var state = State(s.QualifiedName);
                            return !state.HasValue || nowMs - state.LastMs > rule.ReleaseTimeoutMs;
                        });
                    var desired = stale ? 0 : AxisDirectValue(axis);
                    var current = axis.Runtime.ModeValue;
                    var tau = rule.DecayMs > 0 ? rule.DecayMs : 100.0;
                    var alpha = 1.0 - Math.Exp(-dt / tau);
                    var next = current + (desired - current) * alpha;
                    if (desired == 0 && Math.Abs(next) < 0.5)
                        next = 0;
                    next = Math.Clamp(next, -limit, limit);
                    if (next != current)
                    {
                        axis.Runtime.ModeValue = next;
                        changed = true;
                    }

                    break;
                }

                case AxisMode.Jog:
                {
                    var limit = AxisLimit(rule, axis.Field);
                    var raw = CombinedRaw(axis, useDelta: false);
                    var dir = raw > 0 ? 1 : raw < 0 ? -1 : 0;
                    var prevDir = axis.Runtime.JogDir;
                    var current = axis.Runtime.AbsAccum;
                    var pulse = (int)Math.Round(rule.Step, MidpointRounding.AwayFromZero);
                    if (pulse == 0)
                        pulse = 1;
                    if (dir != 0)
                    {
                        if (dir != prevDir)
                        {
                            current = Clamp(current + dir * pulse, limit);
                            axis.Runtime.JogNextMs = nowMs + Math.Max(1, rule.RepeatMs);
                            changed = true;
                        }
                        else
                        {
                            if (nowMs >= axis.Runtime.JogNextMs)
                            {
                                current = Clamp(current + dir * pulse, limit);
                                axis.Runtime.JogNextMs = nowMs + Math.Max(1, rule.RepeatMs);
                                changed = true;
                            }
                        }

                        axis.Runtime.JogDir = dir;
                    }
                    else if (prevDir != 0)
                    {
                        axis.Runtime.JogDir = 0;
                        axis.Runtime.JogNextMs = double.PositiveInfinity;
                    }

                    axis.Runtime.AbsAccum = current;
                    break;
                }

                case AxisMode.Absolute:
                case AxisMode.Delta:
                case AxisMode.Accumulate:
                {
                    if (!axis.AllSourcesRelative || !decayLegacy)
                        break;
                    var limit = AxisLimit(rule, axis.Field);
                    var current = axis.Runtime.AbsAccum;
                    if (current == 0)
                        break;
                    var tau = rule.DecayMs > 0 ? rule.DecayMs : _decayMs;
                    if (tau <= 0)
                        break;
                    var factor = Math.Exp(-dt / tau);
                    var next = (int)Math.Round(current * factor, MidpointRounding.AwayFromZero);
                    if (Math.Abs(next) < 1)
                        next = 0;
                    if (next == current)
                        break;
                    axis.Runtime.AbsAccum = Clamp(next, limit);
                    changed = true;
                    break;
                }
            }
        }

        return changed;
    }

    private bool EvaluateButtonRules(double nowMs)
    {
        var changed = false;
        foreach (var entry in _buttonRules)
        {
            var rule = entry.Rule;
            var runtime = entry.Runtime;
            var condition = EvaluateButtonCondition(entry, nowMs);
            var prev = runtime.Prev;
            var activeBefore = runtime.Active;
            var longBefore = runtime.LongActive;
            var active = false;
            var longActive = false;

            switch (rule.Mode)
            {
                case ButtonRuleMode.Level:
                    if (rule.LongPressTo is not null || rule.LongPressKeyId)
                    {
                        var threshold = rule.LongPressMs ?? _profile.Timing.LongPressMs;
                        if (condition)
                        {
                            if (!prev)
                                runtime.PressStart = nowMs;
                            var held = nowMs - runtime.PressStart;
                            if (held >= threshold)
                                longActive = true;
                            else
                                active = true;
                        }
                    }
                    else
                    {
                        active = condition;
                    }

                    break;

                case ButtonRuleMode.Switch:
                    active = condition;
                    break;

                case ButtonRuleMode.Toggle:
                    if (condition && !prev)
                        runtime.Toggled = !runtime.Toggled;
                    active = runtime.Toggled;
                    break;

                case ButtonRuleMode.Pulse:
                {
                    var hold = rule.HoldMs > 0 ? rule.HoldMs : 50.0;
                    if (condition && !prev)
                        runtime.PulseEnd = nowMs + hold;
                    active = condition && nowMs < runtime.PulseEnd;
                    break;
                }

                case ButtonRuleMode.Repeat:
                {
                    var hold = rule.HoldMs > 0 ? rule.HoldMs : 50.0;
                    var interval = rule.IntervalMs > 0 ? rule.IntervalMs : 50.0;
                    if (condition)
                    {
                        if (!prev)
                        {
                            runtime.PulseEnd = nowMs + hold;
                            runtime.NextStart = nowMs + Math.Max(1, rule.InitialDelayMs > 0 ? rule.InitialDelayMs : interval);
                        }
                        else if (nowMs >= runtime.NextStart)
                        {
                            runtime.PulseEnd = nowMs + hold;
                            runtime.NextStart = nowMs + Math.Max(1, interval);
                        }

                        active = nowMs < runtime.PulseEnd;
                    }
                    else
                    {
                        runtime.PulseEnd = double.NegativeInfinity;
                        runtime.NextStart = double.PositiveInfinity;
                    }

                    break;
                }
            }

            runtime.Prev = condition;
            runtime.Active = active;
            runtime.LongActive = longActive;
            if (active != activeBefore || longActive != longBefore)
                changed = true;
        }

        return changed;
    }

    private bool EvaluateButtonCondition(ButtonRuntimeEntry entry, double nowMs)
    {
        var rule = entry.Rule;
        var runtime = entry.Runtime;
        if (rule.From is null)
            return State(rule.Name).Value != 0;

        var value = GetSourceNumeric(rule.From);
        if (rule.Mode == ButtonRuleMode.Switch && rule.On is { } on && rule.Off is { } off)
        {
            var next = runtime.SwitchOn ? value >= off : value >= on;
            runtime.SwitchOn = next;
            return next;
        }

        if (rule.In is not null || rule.Min is not null || rule.Max is not null)
        {
            if (rule.In is { } inValues && inValues.Any(v => Math.Abs(v - value) < 1e-9))
                return true;
            if (rule.In is not null && rule.Min is null && rule.Max is null)
                return false;
            if (rule.Min is { } min && value < min)
                return false;
            if (rule.Max is { } max && value > max)
                return false;
            return rule.Min is not null || rule.Max is not null;
        }

        return value != 0;
    }

    public byte[]? GetReport(int reportId)
    {
        if (_lastPayload.TryGetValue(reportId, out var payload))
            return payload.ToArray();
        if (_targetReports.TryGetValue(reportId, out var target))
            return new byte[Math.Max(0, target.PayloadLength)];
        return null;
    }

    private void AddRole(SourceRole role)
    {
        var layout = new RoleLayout { Role = role.Role, Prefix = role.Prefix, Index = _roles.Count };
        foreach (var (name, code) in ProfileValidator.KeyUsagesOf(role.Document))
        {
            layout.KeyNamesByCode[code] = name;
            RegisterControl(new ControlDescriptor(KeyControlName(role.Prefix, name), ControlKind.Key, layout.Index, 1.0));
        }

        foreach (var rep in role.Document.Reports ?? [])
        {
            var kind = rep.Kind ?? "variables";
            if (kind is not ("variables" or "buttons" or "keys"))
                continue;
            if (rep.Id != 0)
                layout.UsesReportIds = true;

            switch (kind)
            {
                case "variables":
                    if (!layout.VariablesByReport.TryGetValue(rep.Id, out var variables))
                    {
                        variables = [];
                        layout.VariablesByReport[rep.Id] = variables;
                    }

                    foreach (var field in ProfileValidator.VariablesOf(rep))
                    {
                        var variable = new SourceAxis(
                            role.Prefix + field.FieldName,
                            field,
                            field.Relative,
                            ProfileValidator.AxisFieldRangeMax(role.Document, field));
                        variables.Add(variable);
                        _sourceAxes[variable.QualifiedName] = variable;
                        RegisterControl(new ControlDescriptor(variable.QualifiedName, ControlKind.Variable, layout.Index, variable.DefaultRangeMax));
                    }

                    break;

                case "buttons":
                    var names = new List<(string Name, int Bit)>();
                    foreach (var (name, bit) in ProfileValidator.ButtonsOfReport(role.Document, rep))
                        names.Add((name, bit));
                    layout.ButtonsByReport[rep.Id] = new SourceButtons(rep.Offset, rep.Type ?? "", names);
                    foreach (var (name, _) in names)
                    {
                        var qualified = layout.Prefix + name;
                        RegisterControl(new ControlDescriptor(qualified, ControlKind.Button, layout.Index, 1.0));
                    }

                    break;

                case "keys":
                    layout.KeysByReport[rep.Id] = new SourceKeys(rep.Offset, Math.Max(1, rep.Count));
                    break;
            }
        }

        _roles.Add(layout);
        _rolesByRole[layout.Role] = layout;
    }

    private void IntegrateRelativeSource(SourceAxis sourceAxis, int delta)
    {
        foreach (var target in _allTargetAxes)
        {
            if (target.TargetRelative || !target.AllSourcesRelative)
                continue;
            if (target.Sources.Count != 1 || target.Sources[0].QualifiedName != sourceAxis.QualifiedName)
                continue;
            if (target.Rule.Mode is AxisMode.Velocity or AxisMode.Follow or AxisMode.Spring or AxisMode.Jog)
                continue;

            var value = TransformValue(target.Rule, delta, sourceAxis.DefaultRangeMax);
            if (target.Rule.Mode == AxisMode.Step && target.Rule.Step > 0)
                value = SafeRound(value / target.Rule.Step) * target.Rule.Step;
            var current = target.Runtime.AbsAccum;
            var limit = AxisLimit(target.Rule, target.Field);
            var next = Clamp(current + (int)Math.Round(value, MidpointRounding.AwayFromZero), limit);
            target.Runtime.AbsAccum = next;
        }
    }

    private void ResolveTargetInput(
        out List<string> targetKeys,
        out HashSet<string> targetButtons,
        out List<int> shortCodes,
        out List<int> longCodes)
    {
        targetKeys = [];
        targetButtons = new HashSet<string>(StringComparer.Ordinal);
        shortCodes = [];
        longCodes = [];

        foreach (var entry in _buttonRules)
        {
            var rule = entry.Rule;
            var active = entry.Runtime.Active;
            var longActive = entry.Runtime.LongActive;
            if (longActive && rule.LongPressKeyId)
            {
                AddKeyCode(rule.To, longCodes);
                continue;
            }

            if (active)
                AddDestination(rule.To, targetKeys, targetButtons, shortCodes);
            if (longActive && rule.LongPressTo is { } longTo)
                AddDestination(longTo, targetKeys, targetButtons, shortCodes);
        }

        foreach (var layout in _roles)
        {
            foreach (var descriptor in _controls.Values)
            {
                if (descriptor.Kind != ControlKind.Button || descriptor.RoleIndex != layout.Index)
                    continue;
                if (State(descriptor.QualifiedName).Value == 0)
                    continue;
                var qualified = descriptor.QualifiedName;
                var name = qualified[layout.Prefix.Length..];
                if (!_mappedSourceButtons.Contains(qualified) &&
                    _passThrough && (_toKeys.ContainsKey(name) || _toButtons.ContainsKey(name)))
                    AddDestination(name, targetKeys, targetButtons, shortCodes);
            }

            foreach (var code in layout.PressedCodes)
            {
                string? destination = null;
                if (layout.KeyNamesByCode.TryGetValue(code, out var name))
                {
                    var qualifiedKey = KeyControlName(layout.Prefix, name);
                    if (!_mappedSourceKeys.Contains(qualifiedKey) &&
                        _passThrough && (_toKeys.ContainsKey(name) || _toButtons.ContainsKey(name)))
                        destination = name;
                }
                else if (_passThrough && _toKeyNamesByCode.TryGetValue(code, out var sameCode))
                {
                    destination = sameCode;
                }

                AddDestination(destination, targetKeys, targetButtons, shortCodes);
            }
        }

        if (_toKeyIds is not null && shortCodes.Count > 1)
        {
            var order = new Dictionary<int, int>();
            foreach (var rule in _profile.ButtonRules)
            {
                if (rule.From is not null || !TryGetTargetCode(rule.To, out var code))
                    continue;
                if (!order.ContainsKey(code))
                    order[code] = SourceButtonBit(rule.Name);
            }

            shortCodes.Sort((a, b) =>
                order.GetValueOrDefault(a, int.MaxValue).CompareTo(order.GetValueOrDefault(b, int.MaxValue)));
        }
    }

    private int SourceButtonBit(string qualifiedName)
    {
        foreach (var layout in _roles)
        {
            string name;
            if (layout.Prefix.Length > 0)
            {
                if (!qualifiedName.StartsWith(layout.Prefix, StringComparison.Ordinal))
                    continue;
                name = qualifiedName[layout.Prefix.Length..];
            }
            else
            {
                if (qualifiedName.Contains(':'))
                    continue;
                name = qualifiedName;
            }

            foreach (var buttons in layout.ButtonsByReport.Values)
            {
                foreach (var (buttonName, bit) in buttons.Names)
                {
                    if (buttonName == name)
                        return bit;
                }
            }
        }

        return int.MaxValue;
    }

    private void AddDestination(
        string? destination,
        List<string> targetKeys,
        HashSet<string> targetButtons,
        List<int> shortCodes)
    {
        if (destination is null)
            return;
        if (_toKeys.ContainsKey(destination))
        {
            if (!targetKeys.Contains(destination, StringComparer.Ordinal))
                targetKeys.Add(destination);
            return;
        }

        if (_toButtons.ContainsKey(destination))
        {
            targetButtons.Add(destination);
            AddKeyCode(destination, shortCodes);
        }
        else if (_toKeyIds is not null && _toCodes.ContainsKey(destination))
        {
            AddKeyCode(destination, shortCodes);
        }
    }

    private bool TryGetTargetCode(string destination, out int code)
    {
        code = 0;
        if (_toKeyIds is not { } keyIds)
            return false;
        if (_toButtons.TryGetValue(destination, out var bit) && bit is >= 0 and < 32)
        {
            code = bit + keyIds.CodeOffset;
            return true;
        }

        return _toCodes.TryGetValue(destination, out code);
    }

    private void AddKeyCode(string destination, List<int> codes)
    {
        if (!TryGetTargetCode(destination, out var code))
            return;
        if (code > 0 && !codes.Contains(code))
            codes.Add(code);
    }

    private byte[] BuildReport(
        TargetReport target,
        IReadOnlyList<string> targetKeys,
        IReadOnlySet<string> targetButtons)
    {
        var payload = new byte[Math.Max(0, target.PayloadLength)];

        if (target.HasButtons)
        {
            ulong mask = 0;
            foreach (var (name, bit) in target.Buttons)
            {
                if (bit is >= 0 and < 64 && targetButtons.Contains(name))
                    mask |= 1UL << bit;
            }

            ReportCodec.WriteUnsigned(payload, target.ButtonsOffset, target.ButtonsType, mask);
        }

        if (target.HasKeys)
        {
            var slot = 0;
            foreach (var name in targetKeys)
            {
                if (slot >= target.KeysCount)
                    break;
                if (!_toKeys.TryGetValue(name, out var code))
                    continue;
                var slotOffset = target.KeysOffset + slot;
                if (slotOffset >= 0 && slotOffset < payload.Length)
                    payload[slotOffset] = (byte)code;
                slot++;
            }
        }

        foreach (var axis in target.Axes)
        {
            var rule = axis.Rule;
            var limit = AxisLimit(rule, axis.Field);
            double value;

            if (axis.TargetRelative)
            {
                if (rule.Mode == AxisMode.Velocity)
                {
                    value = axis.Runtime.VelocityDelta;
                }
                else if (rule.Mode == AxisMode.Delta && !axis.AllSourcesRelative && axis.Sources.Count == 1 && !axis.Source.Relative)
                {
                    var raw = CombinedRaw(axis, useDelta: false);
                    var current = (int)Math.Round(TransformValue(rule, raw, axis.Source.DefaultRangeMax), MidpointRounding.AwayFromZero);
                    var previous = axis.Runtime.LastAbsTransform;
                    value = Clamp(current - previous, limit);
                    axis.Runtime.LastAbsTransform = current;
                }
                else
                {
                    var raw = CombinedRaw(axis, useDelta: axis.AllSourcesRelative);
                    value = TransformValue(rule, raw, axis.Source.DefaultRangeMax);
                    if (rule.Mode == AxisMode.Step && rule.Step > 0)
                        value = SafeRound(value / rule.Step) * rule.Step;
                }
            }
            else
            {
                switch (rule.Mode)
                {
                    case AxisMode.Velocity:
                        value = 0;
                        break;

                    case AxisMode.Follow:
                    case AxisMode.Spring:
                        value = axis.Runtime.ModeValue;
                        break;

                    case AxisMode.Jog:
                    case AxisMode.Accumulate:
                        value = axis.AllSourcesRelative || rule.Mode == AxisMode.Jog
                            ? axis.Runtime.AbsAccum
                            : TransformValue(rule, CombinedRaw(axis, useDelta: false), axis.Source.DefaultRangeMax);
                        break;

                    case AxisMode.Absolute:
                    case AxisMode.Delta:
                        if (axis.AllSourcesRelative)
                        {
                            value = axis.Runtime.AbsAccum;
                        }
                        else
                        {
                            value = TransformValue(rule, CombinedRaw(axis, useDelta: false), axis.Source.DefaultRangeMax);
                            if (rule.Step > 0)
                                value = SafeRound(value / rule.Step) * rule.Step;
                        }

                        break;

                    case AxisMode.Combine:
                        value = TransformValue(rule, CombinedRaw(axis, useDelta: axis.AllSourcesRelative), axis.Source.DefaultRangeMax);
                        if (rule.Step > 0)
                            value = SafeRound(value / rule.Step) * rule.Step;
                        break;

                    case AxisMode.Step:
                        value = TransformValue(rule, CombinedRaw(axis, useDelta: axis.AllSourcesRelative), axis.Source.DefaultRangeMax);
                        if (rule.Step > 0)
                            value = SafeRound(value / rule.Step) * rule.Step;
                        break;

                    default:
                        value = 0;
                        break;
                }
            }

            value = ApplyValueType(rule.OutputType, value);
            var rounded = Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), limit);
            ReportCodec.WriteField(payload, axis.Field, rounded);
        }

        var wire = new byte[target.WireLength];
        var offset = 0;
        if (target.UsesIdByte)
        {
            if (wire.Length > 0)
                wire[0] = (byte)target.Id;
            offset = 1;
        }

        if (wire.Length > offset)
            payload.AsSpan(0, Math.Min(payload.Length, wire.Length - offset)).CopyTo(wire.AsSpan(offset));
        _lastPayload[target.Id] = payload;
        return wire;
    }

    private double AxisDirectValue(TargetAxis axis)
    {
        var raw = CombinedRaw(axis, useDelta: false);
        var value = TransformValue(axis.Rule, raw, axis.Source.DefaultRangeMax);
        if (axis.Rule.Step > 0 && axis.Rule.Mode is AxisMode.Absolute or AxisMode.Step or AxisMode.Combine)
            value = SafeRound(value / axis.Rule.Step) * axis.Rule.Step;
        return value;
    }

    private double CombinedRaw(TargetAxis axis, bool useDelta)
    {
        if (axis.Sources.Count == 1)
        {
            var source = axis.Sources[0];
            return source.Relative ? State(source.QualifiedName).Delta
                : GetSourceNumeric(source.QualifiedName);
        }

        var values = new List<double>(axis.Sources.Count);
        foreach (var source in axis.Sources)
            values.Add(useDelta || source.Relative
                ? State(source.QualifiedName).Delta
                : GetSourceNumeric(source.QualifiedName));
        return axis.Rule.Operation switch
        {
            CombineOperation.Sum => values.Sum(),
            CombineOperation.Difference => values[0] - values.Skip(1).Sum(),
            CombineOperation.Average => values.Average(),
            CombineOperation.Min => values.Min(),
            CombineOperation.Max => values.Max(),
            _ => values.Sum(),
        };
    }

    private void BuildTargetLayout()
    {
        foreach (var rep in _to.Reports ?? [])
        {
            var kind = rep.Kind ?? "variables";
            if (kind is not ("variables" or "buttons" or "keys"))
                continue;
            if (!_targetReports.TryGetValue(rep.Id, out var target))
            {
                target = new TargetReport { Id = rep.Id };
                _targetReports[rep.Id] = target;
            }

            target.WireLength = Math.Max(target.WireLength, ProfileValidator.ReportLength(rep));
            switch (kind)
            {
                case "buttons":
                    target.HasButtons = true;
                    target.ButtonsOffset = rep.Offset;
                    target.ButtonsType = rep.Type ?? "";
                    foreach (var (name, bit) in ProfileValidator.ButtonsOfReport(_to, rep))
                        target.Buttons[name] = bit;
                    break;

                case "keys":
                    target.HasKeys = true;
                    target.KeysOffset = rep.Offset;
                    target.KeysCount = Math.Max(1, rep.Count);
                    break;

                case "variables":
                    foreach (var field in ProfileValidator.VariablesOf(rep))
                    {
                        var rule = _profile.Axes.FirstOrDefault(r => r.To == field.FieldName);
                        if (rule is null)
                            continue;
                        SourceAxis? ResolveSource(string name)
                        {
                            if (_sourceAxes.TryGetValue(name, out var rawSource))
                                return rawSource;
                            if (FindControl(name) is { } control)
                                return new SourceAxis(control.QualifiedName, null, false, control.RangeMax);
                            return null;
                        }

                        var sources = new List<SourceAxis>();
                        foreach (var sourceName in rule.Sources.Count > 0 ? rule.Sources : [rule.From])
                        {
                            if (ResolveSource(sourceName) is { } source)
                                sources.Add(source);
                        }

                        if (sources.Count == 0 || sources.Count != (rule.Sources.Count > 0 ? rule.Sources.Count : 1))
                            continue;
                        var axis = new TargetAxis { Axis = field.FieldName, Field = field, Rule = rule, Sources = sources };
                        target.Axes.Add(axis);
                        _allTargetAxes.Add(axis);
                    }

                    break;
            }
        }

        _hasVelocityAxis = _allTargetAxes.Any(a => a.Rule.Mode == AxisMode.Velocity);

        foreach (var target in _targetReports.Values)
        {
            var minimum = target.UsesIdByte ? 1 : 0;
            if (target.HasButtons)
            {
                var size = ProfileValidator.TryReportType(target.ButtonsType, out var s, out _) ? s : 1;
                minimum = Math.Max(minimum, target.ButtonsOffset + size + (target.UsesIdByte ? 1 : 0));
            }

            if (target.HasKeys)
                minimum = Math.Max(minimum, target.KeysOffset + target.KeysCount + (target.UsesIdByte ? 1 : 0));
            foreach (var axis in target.Axes)
                minimum = Math.Max(minimum, FieldEnd(axis.Field) + (target.UsesIdByte ? 1 : 0));
            target.WireLength = Math.Max(target.WireLength, minimum);
        }
    }

    private void ResetState()
    {
        foreach (var role in _roles)
            role.PressedCodes.Clear();
        foreach (var state in _states.Values)
        {
            state.Value = 0;
            state.Delta = 0;
            state.LastMs = 0;
            state.HasValue = false;
        }

        _lastWire.Clear();
        _lastPayload.Clear();
        foreach (var axis in _allTargetAxes)
        {
            var runtime = axis.Runtime;
            runtime.LastAbsTransform = 0;
            runtime.AbsAccum = 0;
            runtime.ModeValue = 0;
            runtime.JogNextMs = double.PositiveInfinity;
            runtime.JogDir = 0;
            runtime.VelocityAccum = 0;
            runtime.RampElapsed = 0;
            runtime.VelocityDelta = 0;
        }

        foreach (var entry in _buttonRules)
        {
            var runtime = entry.Runtime;
            runtime.Prev = false;
            runtime.Active = false;
            runtime.LongActive = false;
            runtime.Toggled = false;
            runtime.SwitchOn = false;
            runtime.PressStart = 0;
            runtime.PulseEnd = double.NegativeInfinity;
            runtime.NextStart = double.PositiveInfinity;
        }
        _hasNewInput = false;
        _velocityWasActive = false;
        _lastTickMs = double.NaN;
        _lastEmitMs = double.NegativeInfinity;
    }

    /// <summary>
    /// Evaluates a rule for a raw source value: map/default -> offset -> invert -> scale or
    /// inputRange/outputRange -> deadzone/exponent curve. For velocity mode the result is
    /// target units per second (outputRange is the speed range).
    /// </summary>
    internal static double TransformValue(AxisRule rule, double raw, double defaultRangeMax)
    {
        if (rule.Map is not null)
        {
            var key = ((long)Math.Round(raw)).ToString(CultureInfo.InvariantCulture);
            raw = rule.Map.TryGetValue(key, out var mapped) ? mapped : rule.MapDefault ?? 0;
        }

        var value = raw + rule.Offset;
        if (rule.Invert)
            value = -value;

        var hasCurve = rule.Deadzone > 0 || Math.Abs(rule.Exponent - 1.0) > 1e-9;
        if (rule.HasOutputRange)
        {
            var inMin = rule.InputMin!.Value;
            var inMax = rule.InputMax!.Value;
            var span = inMax - inMin;
            if (Math.Abs(span) < 1e-12)
                return rule.OutputMin!.Value;
            var u = (value - inMin) / span;
            var centered = Math.Clamp(u * 2.0 - 1.0, -1.0, 1.0);
            if (hasCurve)
                centered = ApplyCurve(centered, rule);
            return rule.OutputMin!.Value + (centered + 1.0) / 2.0 * (rule.OutputMax!.Value - rule.OutputMin!.Value);
        }

        if (hasCurve)
        {
            var rangeMax = rule.InputMin is not null && rule.InputMax is not null
                ? Math.Max(Math.Abs(rule.InputMin.Value), Math.Abs(rule.InputMax.Value))
                : defaultRangeMax;
            var norm = rangeMax <= 1e-9 ? 0 : Math.Clamp(value / rangeMax, -1.0, 1.0);
            norm = ApplyCurve(norm, rule);
            return norm * rangeMax * rule.Scale;
        }

        return value * rule.Scale;
    }

    private static double ApplyCurve(double norm, AxisRule rule)
    {
        var magnitude = Math.Abs(norm);
        var deadzone = Math.Clamp(rule.Deadzone, 0.0, 0.95);
        if (magnitude <= deadzone)
            return 0;
        magnitude = (magnitude - deadzone) / (1.0 - deadzone);
        magnitude = Math.Pow(magnitude, rule.Exponent <= 0 ? 1.0 : rule.Exponent);
        return norm < 0 ? -magnitude : magnitude;
    }

    private static double SafeRound(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return 0;
        return Math.Round(value, MidpointRounding.AwayFromZero);
    }

    private static int FieldEnd(ReportField field)
    {
        if (field.IsBitField)
            return field.Offset + ((field.BitOffset ?? 0) + (field.Bits ?? 0) + 7) / 8;
        var size = ReportCodec.TypeSize(field.Type);
        return field.Offset + Math.Max(1, size);
    }

    private static int AxisLimit(AxisRule rule, ReportField targetField)
    {
        var typeLimit = 2_000_000_000;
        if (targetField.IsBitField)
        {
            var bits = targetField.Bits ?? 1;
            if (bits < 31)
                typeLimit = targetField.Signed ? (1 << (bits - 1)) - 1 : (1 << bits) - 1;
        }
        else if (ProfileValidator.TryReportType(targetField.Type, out var size, out var signed))
        {
            typeLimit = (size, signed) switch
            {
                (1, true) => 127,
                (1, false) => 255,
                (2, true) => 32767,
                (2, false) => 65535,
                _ => 2_000_000_000,
            };
        }

        return Math.Max(1, typeLimit);
    }

    private static int Clamp(int value, int limit) => value > limit ? limit : value < -limit ? -limit : value;
}
