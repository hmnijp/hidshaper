using HidShaper.Core.UsbIp;

namespace HidShaper.Core.Profiles;

public enum BridgeMode
{
    Monitor,
    Passthrough,
    Remap,
}

public enum AxisMode
{
    Absolute,
    Delta,
    Velocity,
    Accumulate,
    Follow,
    Spring,
    Step,
    Jog,
    Combine,
    Off,
}

public enum CombineOperation
{
    Sum,
    Difference,
    Average,
    Min,
    Max,
}

public enum ButtonRuleMode
{
    Level,
    Switch,
    Toggle,
    Pulse,
    Repeat,
}

/// <summary>Explicit output value type (analogue of lcec halType).</summary>
public enum RuleValueType
{
    Auto,
    Float,
    Int,
    UInt,
    Bool,
}

/// <summary>Output forwarding rule: source device output variable <- target device output variable.</summary>
public sealed class OutputRule
{
    public required string To { get; init; }
    public required string From { get; init; }
    public required AxisRule Transform { get; init; }
}

/// <summary>Named intermediate control computed from one raw source variable.</summary>
public sealed class PinRule
{
    public required string Name { get; init; }
    public required string From { get; init; }
    public RuleValueType Type { get; init; } = RuleValueType.Float;

    /// <summary>Numeric transform (Mode=Absolute, To=Name, From=From); unused for condition pins.</summary>
    public required AxisRule Transform { get; init; }

    /// <summary>Boolean condition on the raw value; null fields are ignored.</summary>
    public double[]? In { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public bool HasCondition => In is not null || Min is not null || Max is not null;

    /// <summary>Full-scale raw range of the source variable.</summary>
    public double RawRangeMax { get; init; } = 1;

    /// <summary>Full-scale magnitude of the computed pin (used when a rule normalizes the pin).</summary>
    public double RangeMax { get; init; } = 1;
}

/// <summary>One continuous mapping rule: target control <- source variable(s) with modifiers.</summary>
public sealed class AxisRule
{
    public required string From { get; init; }
    public required string To { get; init; }

    /// <summary>All source variables (more than one for "combine").</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];

    public double Scale { get; init; } = 1.0;
    public bool Invert { get; init; }

    /// <summary>Explicit output value type (float/int/uint/bool); Auto keeps the default rounding.</summary>
    public RuleValueType OutputType { get; init; } = RuleValueType.Auto;

    public AxisMode Mode { get; init; } = AxisMode.Absolute;

    /// <summary>Raw input range for unit normalization (deadzone/exponent and range mapping).</summary>
    public double? InputMin { get; init; }
    public double? InputMax { get; init; }

    /// <summary>Target output range (for velocity: speed range in units per second).</summary>
    public double? OutputMin { get; init; }
    public double? OutputMax { get; init; }

    /// <summary>Additive raw offset applied before scale/range mapping.</summary>
    public double Offset { get; init; }

    /// <summary>Optional lookup raw value (as integer string) -> numeric value.</summary>
    public IReadOnlyDictionary<string, double>? Map { get; init; }
    public double? MapDefault { get; init; }

    /// <summary>Normalized dead zone 0..0.95.</summary>
    public double Deadzone { get; init; }

    public double Exponent { get; init; } = 1.0;
    public int RampMs { get; init; }
    public int ReleaseTimeoutMs { get; init; }

    /// <summary>follow/slew: maximum target change per second (0 = unlimited).</summary>
    public double MaxRate { get; init; }

    /// <summary>follow: low-pass time constant in ms (0 = off).</summary>
    public int SmoothingMs { get; init; }

    /// <summary>spring/accumulate: exponential return-to-zero time constant in ms (0 = off).</summary>
    public int DecayMs { get; init; }

    /// <summary>step/jog: quantization or pulse size.</summary>
    public double Step { get; init; }

    /// <summary>jog: time between pulses while held.</summary>
    public int RepeatMs { get; init; }

    /// <summary>jog/pulse: pulse duration.</summary>
    public int HoldMs { get; init; }

    public CombineOperation Operation { get; init; } = CombineOperation.Sum;

    public bool HasInputRange => InputMin is not null && InputMax is not null;
    public bool HasOutputRange => OutputMin is not null && OutputMax is not null;
}

/// <summary>Discrete mapping rule for buttons/keys (simple string mappings become Level rules).</summary>
public sealed class ButtonRule
{
    /// <summary>Rule key in the profile JSON (source button name for simple rules).</summary>
    public required string Name { get; init; }

    /// <summary>Numeric source variable; null means the source is the button named by <see cref="Name"/>.</summary>
    public string? From { get; init; }

    public required string To { get; init; }
    public ButtonRuleMode Mode { get; init; } = ButtonRuleMode.Level;

    public double[]? In { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }

    /// <summary>Switch hysteresis thresholds: on &gt; off.</summary>
    public double? On { get; init; }
    public double? Off { get; init; }

    public int HoldMs { get; init; }
    public int IntervalMs { get; init; }
    public int InitialDelayMs { get; init; }

    /// <summary>Long-press modifier: alternate target after holding.</summary>
    public string? LongPressTo { get; init; }

    /// <summary>Long-press modifier: primary target goes to the long key-id report (target with keyIds).</summary>
    public bool LongPressKeyId { get; init; }

    /// <summary>Long-press threshold in ms; null uses timing.longPressMs.</summary>
    public int? LongPressMs { get; init; }

    public bool HasLongPress => LongPressTo is not null || LongPressKeyId;

    public bool FromButton => From is null;
}

/// <summary>One enabled GUI module resolved for a profile. Module-specific options are raw JSON.</summary>
public sealed record ResolvedModule(string Id, string Label, string Role, System.Text.Json.JsonElement? Options);

/// <summary>One declared setting with its default value in UI units (number or bool).</summary>
public sealed record ResolvedSetting(MappingSettingDefinition Definition, System.Text.Json.JsonElement DefaultValue);

/// <summary>One source device bound to a role (role name is empty for string "from").</summary>
public sealed record SourceRole(string Role, DeviceEntry Entry, bool Prefixed)
{
    public DeviceDocument Document => Entry.Document;
    public string Prefix => Prefixed ? Role + ":" : "";
}

/// <summary>A validated mapping with its devices and parsed options.</summary>
public sealed class ResolvedProfile
{
    public required string Id { get; init; }
    public string? Label { get; init; }
    public required DeviceEntry FromEntry { get; init; }

    /// <summary>All source devices in declaration order; single-source profiles have one role.</summary>
    public IReadOnlyList<SourceRole> SourceRoles { get; init; } = [];

    /// <summary>Target device; null for "monitor" profiles that only dump the source.</summary>
    public DeviceEntry? ToEntry { get; init; }

    public DeviceDocument From => FromEntry.Document;

    public DeviceDocument? To => ToEntry?.Document;

    public bool IsMultiSource => SourceRoles.Count > 1;

    /// <summary>True for role-map "from" objects (mapping source names are prefixed with role:).</summary>
    public bool UsesRolePrefixes => SourceRoles.Any(r => r.Prefixed);
    public BridgeMode Mode { get; init; }
    public IReadOnlyList<OutputRule> Outputs { get; init; } = [];
    public required IReadOnlyDictionary<string, string> Features { get; init; }
    public required IReadOnlyList<AxisRule> Axes { get; init; }
    public required IReadOnlyDictionary<string, string> Buttons { get; init; }

    /// <summary>All button rules including advanced modes (level/switch/toggle/pulse/repeat).</summary>
    public IReadOnlyList<ButtonRule> ButtonRules { get; init; } = [];

    /// <summary>Named intermediate pins computed from raw source variables.</summary>
    public IReadOnlyList<PinRule> Pins { get; init; } = [];

    public required TimingBlock Timing { get; init; }

    /// <summary>Default USB/IP bind address from the profile.</summary>
    public string Bind { get; init; } = UsbIpNetwork.DefaultBind;

    /// <summary>Default USB/IP port from the profile.</summary>
    public int Port { get; init; } = UsbIpNetwork.DefaultPort;

    /// <summary>Declared profile settings and their JSON defaults (UI units).</summary>
    public IReadOnlyList<ResolvedSetting> Settings { get; init; } = [];

    /// <summary>Enabled GUI modules in the host's module registry order.</summary>
    public IReadOnlyList<ResolvedModule> Modules { get; init; } = [];
}
