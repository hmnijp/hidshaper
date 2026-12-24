using System.Text.Json;
using System.Text.Json.Serialization;
using HidShaper.Core.Profiles.Json;

namespace HidShaper.Core.Profiles;

// JSON DTOs for device/profile files. See docs/settings.md for the schema.

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class DeviceDocument
{
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Minimum application version required by this file (e.g. "0.1.0").</summary>
    public string? AppVersion { get; init; }

    public string Id { get; init; } = "";
    public string? Label { get; init; }
    public SourceBlock? Source { get; init; }
    public TargetBlock? Target { get; init; }

    public ReportDefinition[] Reports { get; init; } = [];

    /// <summary>Optional custom keyboard usage names for "keys" reports; standard boot keyboard names are built in.</summary>
    public Dictionary<string, int> Keys { get; init; } = [];

    public Dictionary<string, int> KeyCodes { get; init; } = [];
    public KeyIdsBlock? KeyIds { get; init; }
    public FeaturesBlock? Features { get; init; }
    public LcdBlock? Lcd { get; init; }
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class LcdBlock
{
    /// <summary>Display content kind; currently "bitmap".</summary>
    public string Kind { get; init; } = "bitmap";

    public int Width { get; init; }
    public int Height { get; init; }

    /// <summary>Pixel format: "mono1", "gray8", "rgb565" or "rgb888".</summary>
    public string PixelFormat { get; init; } = "mono1";

    public LcdLayoutBlock? Layout { get; init; }
    public LcdTimingBlock? Timing { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class LcdLayoutBlock
{
    /// <summary>Rows per memory page for packed mono displays (default 8).</summary>
    public int? PageHeight { get; init; }

    /// <summary>Pixel bit order inside a column byte: "lsb-top" or "msb-top".</summary>
    public string? BitOrder { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class LcdTimingBlock
{
    /// <summary>Period for module-specific display keep-alive / maintenance reports (0 = off).</summary>
    public int KeepAlivePeriodMs { get; init; } = 5000;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class SourceBlock
{
    public string Transport { get; init; } = "hid";

    /// <summary>Optional USB vendor id (hex). Omitted fields are not matched.</summary>
    public string? Vid { get; init; }

    /// <summary>Optional USB product id (hex). Omitted fields are not matched.</summary>
    public string? Pid { get; init; }

    public string? UsagePage { get; init; }
    public string? Usage { get; init; }
    public int? Interface { get; init; }

    /// <summary>Explicit wildcard: matches any HID top-level collection.</summary>
    public bool Any { get; init; }

    /// <summary>Interception only: block original input while forwarding through the virtual device.</summary>
    public bool? SuppressOriginal { get; init; }

    /// <summary>USB/IP client: remote USB/IP server host (required for transport "usbip").</summary>
    public string? Host { get; init; }

    /// <summary>USB/IP client: remote TCP port (default 3240).</summary>
    public int? Port { get; init; }

    /// <summary>USB/IP client: exported device bus id on the remote server, e.g. "1-1".</summary>
    public string? BusId { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TargetBlock
{
    public string Transport { get; init; } = "usbip";
    public string Vid { get; init; } = "";
    public string Pid { get; init; } = "";
    public string BcdDevice { get; init; } = "0100";
    public string Manufacturer { get; init; } = "";
    public string Product { get; init; } = "";
    public string Serial { get; init; } = "";
    public HexBytes? HidReportDescriptor { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ReportDefinition
{
    public int Id { get; init; }

    /// <summary>"variables" (default), "buttons", "keys" or "output".</summary>
    public string? Kind { get; init; }

    /// <summary>"translation" or "rotation" for devices with separate translation/rotation reports.</summary>
    public string? Group { get; init; }

    /// <summary>Total report length including the report ID byte (id 0: payload only). Computed when omitted.</summary>
    public int? Length { get; init; }

    /// <summary>Payload offset for "buttons", "keys" and "output" reports (byte after the report ID).</summary>
    public int Offset { get; init; }

    /// <summary>Field type for "buttons", "keys" and "output" reports.</summary>
    public string? Type { get; init; }

    /// <summary>Number of usage slots in a "keys" report (keyboard rollover, usually 6).</summary>
    public int Count { get; init; } = 6;

    /// <summary>Variables of a "variables" report (decoding only, no range/semantics).</summary>
    public ReportField[] Variables { get; init; } = [];

    /// <summary>Per-report button map (name -> bit) for composite devices with several buttons reports.</summary>
    public Dictionary<string, int>? Buttons { get; init; }

    /// <summary>Named bits of an output field (e.g. ring_12h bit 0) for UI/metadata.</summary>
    public FeatureField[]? Bits { get; init; }

    /// <summary>Optional keep-alive padding bit for output reports (e.g. a device LED ring).</summary>
    public OutputKeepAlive? KeepAlive { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class OutputKeepAlive
{
    public int Offset { get; init; }
    public int Bit { get; init; }
    public int PeriodMs { get; init; } = 1500;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ReportField
{
    /// <summary>Variable name.</summary>
    public string? Name { get; init; }

    public int Offset { get; init; }

    /// <summary>Byte-aligned field type (int16le, uint8, ...); omitted for bit fields.</summary>
    public string? Type { get; init; }

    /// <summary>Bit offset inside the byte at <see cref="Offset"/> for bit-packed fields.</summary>
    public int? BitOffset { get; init; }

    /// <summary>Bit width for bit-packed fields (for example 4 for a hat, 12 for a 12-bit axis).</summary>
    public int? Bits { get; init; }

    /// <summary>Bit-packed field is a two's-complement signed value of <see cref="Bits"/> bits.</summary>
    public bool Signed { get; init; }

    /// <summary>True when the field carries a relative delta (mouse movement) instead of a state value.</summary>
    public bool Relative { get; init; }

    [JsonIgnore]
    public string FieldName => Name ?? "";

    [JsonIgnore]
    public bool IsBitField => Bits is > 0;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class KeyIdsBlock
{
    [JsonPropertyName("short")]
    public int ShortReport { get; init; }

    [JsonPropertyName("long")]
    public int LongReport { get; init; }

    public int Count { get; init; } = 6;

    /// <summary>Key id of bit N is <c>N + codeOffset</c> (the adapter uses 1).</summary>
    public int CodeOffset { get; init; } = 1;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class FeaturesBlock
{
    /// <summary>Named HID feature reports the host can set (e.g. display, brightness).</summary>
    public Dictionary<string, FeatureReportDefinition> Set { get; init; } = [];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class FeatureReportDefinition
{
    public int Id { get; init; }

    /// <summary>Total report length including the report id; computed from fields when omitted.</summary>
    public int? Length { get; init; }

    public FeatureField[] Fields { get; init; } = [];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class FeatureField
{
    public string Name { get; init; } = "";

    /// <summary>Payload offset (after the report id byte).</summary>
    public int Offset { get; init; }

    /// <summary>Bit number 0..7 for a one-bit field; null for a numeric field.</summary>
    public int? Bit { get; init; }

    /// <summary>Numeric field type (uint8 etc.); null for a bit field.</summary>
    public string? Type { get; init; }

    /// <summary>Bit mask applied to a numeric field value (e.g. 63).</summary>
    public int? Mask { get; init; }

    /// <summary>Logical value range [min, max] for scaling between devices.</summary>
    public int[]? Range { get; init; }

    /// <summary>Initial/manual default value for the field (within Range/Mask).</summary>
    public int? Default { get; init; }
}

/// <summary>
/// Mapping source: either a single device id string or an object of role -> device id.
/// Role maps prefix mapping source names with <c>role:</c>; string sources use bare names.
/// </summary>
[JsonConverter(typeof(MappingFromConverter))]
public sealed class MappingFrom
{
    public bool IsRoleMap { get; init; }
    public Dictionary<string, string> Roles { get; init; } = [];

    public string SingleDevice => Roles.TryGetValue("", out var id) ? id : "";

    public static MappingFrom FromString(string deviceId) => new()
    {
        IsRoleMap = false,
        Roles = new Dictionary<string, string>(StringComparer.Ordinal) { [""] = deviceId },
    };

    public static implicit operator string(MappingFrom from) => from.SingleDevice;

    public override string ToString() => IsRoleMap
        ? string.Join(", ", Roles.Select(kv => $"{kv.Key}={kv.Value}"))
        : SingleDevice;
}

public sealed class MappingFromConverter : JsonConverter<MappingFrom>
{
    public override MappingFrom Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return MappingFrom.FromString(reader.GetString() ?? "");

        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("'from' must be a device id string or a role -> device id object");

        var roles = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                return new MappingFrom { IsRoleMap = true, Roles = roles };
            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException("expected a role name in 'from' object");

            var role = reader.GetString() ?? "";
            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                throw new JsonException($"role '{role}' must map to a device id string");
            var id = reader.GetString() ?? "";
            if (!roles.TryAdd(role, id))
                throw new JsonException($"duplicate role '{role}' in 'from' object");
        }

        throw new JsonException("unterminated 'from' object");
    }

    public override void Write(Utf8JsonWriter writer, MappingFrom value, JsonSerializerOptions options)
    {
        if (!value.IsRoleMap)
        {
            writer.WriteStringValue(value.SingleDevice);
            return;
        }

        writer.WriteStartObject();
        foreach (var (role, id) in value.Roles)
            writer.WriteString(role, id);
        writer.WriteEndObject();
    }
}

/// <summary>
/// One entry of the mapping "buttons" block: either a plain target string ("btn1": "space")
/// or a rule object ({"from": "hat", "in": [1, 2, 8], "to": "home", "mode": "level"}).
/// </summary>
[JsonConverter(typeof(ButtonMappingValueConverter))]
public sealed class ButtonMappingValue
{
    /// <summary>Target for the plain string form.</summary>
    public string? Target { get; init; }

    /// <summary>Source variable (numeric or button); absent means the map key is the source button.</summary>
    public string? From { get; init; }

    public string? To { get; init; }

    /// <summary>Numeric condition: raw value is one of these.</summary>
    public double[]? In { get; init; }

    public double? Min { get; init; }
    public double? Max { get; init; }

    /// <summary>"level" (default), "switch", "toggle", "pulse" or "repeat".</summary>
    public string? Mode { get; init; }

    /// <summary>Switch mode: turn-on / turn-off thresholds.</summary>
    public double? On { get; init; }
    public double? Off { get; init; }

    public int HoldMs { get; init; }
    public int IntervalMs { get; init; }
    public int InitialDelayMs { get; init; }

    /// <summary>Long-press modifier: alternate target sent after holding the button.</summary>
    public string? LongPressTo { get; init; }

    /// <summary>Long-press modifier: send the primary target in the long key-id report (target with keyIds).</summary>
    public bool LongPressKeyId { get; init; }

    /// <summary>Long-press threshold in ms; null uses timing.longPressMs.</summary>
    public int? LongPressMs { get; init; }
}

public sealed class ButtonMappingValueConverter : JsonConverter<ButtonMappingValue>
{
    public override ButtonMappingValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return new ButtonMappingValue { Target = reader.GetString() ?? "" };
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("button mapping must be a target string or a rule object");

        string? target = null, from = null, to = null, mode = null;
        double[]? inValues = null;
        double? min = null, max = null, on = null, off = null;
        var holdMs = 0;
        var intervalMs = 0;
        var initialDelayMs = 0;
        string? longPressTo = null;
        var longPressKeyId = false;
        int? longPressMs = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return new ButtonMappingValue
                {
                    Target = target, From = from, To = to, In = inValues, Min = min, Max = max,
                    Mode = mode, On = on, Off = off, HoldMs = holdMs, IntervalMs = intervalMs,
                    InitialDelayMs = initialDelayMs,
                    LongPressTo = longPressTo, LongPressKeyId = longPressKeyId, LongPressMs = longPressMs,
                };
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException("expected a property name in button rule object");

            var name = reader.GetString() ?? "";
            if (!reader.Read())
                throw new JsonException("unterminated button rule object");

            switch (name)
            {
                case "from":
                    from = ReadString(ref reader, name);
                    break;
                case "to":
                    to = ReadString(ref reader, name);
                    break;
                case "mode":
                    mode = ReadString(ref reader, name);
                    break;
                case "in":
                    if (reader.TokenType != JsonTokenType.StartArray)
                        throw new JsonException("button rule 'in' must be an array of numbers");
                    var values = new List<double>();
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetDouble(out var n))
                            throw new JsonException("button rule 'in' must be an array of numbers");
                        values.Add(n);
                    }

                    inValues = values.ToArray();
                    break;
                case "min":
                    min = ReadNumber(ref reader, name);
                    break;
                case "max":
                    max = ReadNumber(ref reader, name);
                    break;
                case "on":
                    on = ReadNumber(ref reader, name);
                    break;
                case "off":
                    off = ReadNumber(ref reader, name);
                    break;
                case "holdMs":
                    holdMs = ReadInt(ref reader, name);
                    break;
                case "intervalMs":
                    intervalMs = ReadInt(ref reader, name);
                    break;
                case "initialDelayMs":
                    initialDelayMs = ReadInt(ref reader, name);
                    break;
                case "longPress":
                    ReadLongPress(ref reader, out longPressTo, out longPressKeyId, out longPressMs);
                    break;
                default:
                    throw new JsonException($"unknown button rule property '{name}'");
            }
        }

        throw new JsonException("unterminated button rule object");
    }

    private static void ReadLongPress(ref Utf8JsonReader reader, out string? to, out bool keyId, out int? ms)
    {
        to = null;
        keyId = false;
        ms = null;
        if (reader.TokenType == JsonTokenType.String)
        {
            to = reader.GetString() ?? "";
            return;
        }

        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("button rule 'longPress' must be a target string or an object");

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                return;
            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException("expected a property name in 'longPress' object");

            var name = reader.GetString() ?? "";
            if (!reader.Read())
                throw new JsonException("unterminated 'longPress' object");
            switch (name)
            {
                case "to":
                    to = ReadString(ref reader, "longPress.to");
                    break;
                case "keyId":
                    if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False))
                        throw new JsonException("button rule 'longPress.keyId' must be true or false");
                    keyId = reader.GetBoolean();
                    break;
                case "ms":
                    ms = ReadInt(ref reader, "longPress.ms");
                    break;
                default:
                    throw new JsonException($"unknown longPress property '{name}'");
            }
        }

        throw new JsonException("unterminated 'longPress' object");
    }

    private static string ReadString(ref Utf8JsonReader reader, string name)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException($"button rule '{name}' must be a string");
        return reader.GetString() ?? "";
    }

    private static double ReadNumber(ref Utf8JsonReader reader, string name)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetDouble(out var value))
            throw new JsonException($"button rule '{name}' must be a number");
        return value;
    }

    private static int ReadInt(ref Utf8JsonReader reader, string name)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var value))
            throw new JsonException($"button rule '{name}' must be an integer");
        return value;
    }

    public override void Write(Utf8JsonWriter writer, ButtonMappingValue value, JsonSerializerOptions options)
    {
        if (value.Target is not null && value.From is null && value.To is null && value.Mode is null &&
            value.In is null && value.Min is null && value.Max is null && value.On is null && value.Off is null &&
            value.HoldMs == 0 && value.IntervalMs == 0 && value.InitialDelayMs == 0 &&
            value.LongPressTo is null && !value.LongPressKeyId && value.LongPressMs is null)
        {
            writer.WriteStringValue(value.Target);
            return;
        }

        writer.WriteStartObject();
        if (value.From is not null) writer.WriteString("from", value.From);
        if (value.To is not null) writer.WriteString("to", value.To);
        if (value.Mode is not null) writer.WriteString("mode", value.Mode);
        if (value.In is not null)
        {
            writer.WritePropertyName("in");
            writer.WriteStartArray();
            foreach (var n in value.In) writer.WriteNumberValue(n);
            writer.WriteEndArray();
        }

        if (value.Min is { } min) writer.WriteNumber("min", min);
        if (value.Max is { } max) writer.WriteNumber("max", max);
        if (value.On is { } on) writer.WriteNumber("on", on);
        if (value.Off is { } off) writer.WriteNumber("off", off);
        if (value.HoldMs != 0) writer.WriteNumber("holdMs", value.HoldMs);
        if (value.IntervalMs != 0) writer.WriteNumber("intervalMs", value.IntervalMs);
        if (value.InitialDelayMs != 0) writer.WriteNumber("initialDelayMs", value.InitialDelayMs);
        if (value.LongPressTo is not null || value.LongPressKeyId || value.LongPressMs is not null)
        {
            if (value.LongPressTo is not null && !value.LongPressKeyId && value.LongPressMs is null)
            {
                writer.WriteString("longPress", value.LongPressTo);
            }
            else
            {
                writer.WritePropertyName("longPress");
                writer.WriteStartObject();
                if (value.LongPressTo is not null) writer.WriteString("to", value.LongPressTo);
                if (value.LongPressKeyId) writer.WriteBoolean("keyId", true);
                if (value.LongPressMs is { } lpMs) writer.WriteNumber("ms", lpMs);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndObject();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class MappingDocument
{
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Minimum application version required by this file (e.g. "0.1.0").</summary>
    public string? AppVersion { get; init; }

    public string Id { get; init; } = "";
    public string? Label { get; init; }
    public MappingFrom From { get; init; } = MappingFrom.FromString("");

    /// <summary>Target device id; omitted/empty for "monitor" profiles.</summary>
    public string? To { get; init; }

    /// <summary>Default USB/IP bind address for this profile (127.0.0.1 when omitted).</summary>
    public string? Bind { get; init; }

    /// <summary>Default USB/IP port for this profile (3241 when omitted).</summary>
    public int? Port { get; init; }

    /// <summary>"auto" (default), "passthrough", "remap" or "monitor".</summary>
    public string Mode { get; init; } = "auto";

    /// <summary>Source feature name -> target feature name (both from features.set).</summary>
    public Dictionary<string, string>? Features { get; init; }

    /// <summary>Output rules: source output variable -> transform of a target output variable.</summary>
    public Dictionary<string, OutputRuleDocument> Outputs { get; init; } = [];

    /// <summary>Named intermediate controls computed from raw source variables (arbitrary names).</summary>
    public Dictionary<string, PinDefinition> Pins { get; init; } = [];

    /// <summary>Absent or "same", or an object keyed by target variable name.</summary>
    public JsonElement? Variables { get; init; }

    /// <summary>Button rules: source button/variable -> target button or key (simple string or rule object).</summary>
    public Dictionary<string, ButtonMappingValue> Buttons { get; init; } = [];

    public TimingBlock? Timing { get; init; }

    /// <summary>User-adjustable settings rendered on the GUI Settings tab.</summary>
    public MappingSettingDefinition[] Settings { get; init; } = [];

    /// <summary>Optional GUI modules enabled for this profile (id -> true/false or options object).</summary>
    [JsonConverter(typeof(ModuleSelectionMapConverter))]
    public Dictionary<string, ModuleSelection>? Modules { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class OutputRuleDocument
{
    /// <summary>Target output variable name (data sent by the host).</summary>
    public string? From { get; init; }

    public double? Scale { get; init; }
    public double[]? InputRange { get; init; }
    public double[]? OutputRange { get; init; }
    public bool Invert { get; init; }
    public double Offset { get; init; }
    public Dictionary<string, double>? Map { get; init; }
    public double? Default { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class PinDefinition
{
    /// <summary>Raw source variable (role:variable for multi-source profiles).</summary>
    public string? From { get; init; }

    /// <summary>"float" (default for numeric), "int", "uint" or "bool" (default for conditions).</summary>
    public string? Type { get; init; }

    public double? Scale { get; init; }
    public double[]? InputRange { get; init; }
    public double[]? OutputRange { get; init; }
    public double Offset { get; init; }
    public bool Invert { get; init; }
    public double? Deadzone { get; init; }
    public double? Exponent { get; init; }

    /// <summary>Raw integer value -> number lookup.</summary>
    public Dictionary<string, double>? Map { get; init; }
    public double? Default { get; init; }

    /// <summary>Boolean condition: raw value is one of these.</summary>
    public double[]? In { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
}

public sealed class ModuleOptions
{
    /// <summary>Optional tab header override.</summary>
    public string? Label { get; init; }

    /// <summary>Source role for device-bound modules (omitted or "from" = primary source).</summary>
    public string? Source { get; init; }

    /// <summary>Arbitrary module-specific options; validated by the module itself.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Additional { get; init; }
}

public sealed class ModuleSelection
{
    public bool Enabled { get; init; } = true;
    public ModuleOptions Options { get; init; } = new();
}

public sealed class ModuleSelectionMapConverter : JsonConverter<Dictionary<string, ModuleSelection>>
{
    public override Dictionary<string, ModuleSelection> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("'modules' must be an object keyed by module id");

        var result = new Dictionary<string, ModuleSelection>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                return result;
            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException("expected a module id in 'modules' object");

            var id = reader.GetString() ?? "";
            if (!reader.Read())
                throw new JsonException("unterminated 'modules' object");

            ModuleSelection selection;
            switch (reader.TokenType)
            {
                case JsonTokenType.True:
                    selection = new ModuleSelection { Enabled = true };
                    break;
                case JsonTokenType.False:
                    selection = new ModuleSelection { Enabled = false };
                    break;
                case JsonTokenType.StartObject:
                    selection = new ModuleSelection
                    {
                        Enabled = true,
                        Options = JsonSerializer.Deserialize<ModuleOptions>(ref reader, options) ?? new ModuleOptions(),
                    };
                    break;
                default:
                    throw new JsonException($"module '{id}' must be true, false or an options object");
            }

            if (!result.TryAdd(id, selection))
                throw new JsonException($"duplicate module '{id}' in 'modules' object");
        }

        throw new JsonException("unterminated 'modules' object");
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, ModuleSelection> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (id, selection) in value)
        {
            if (!selection.Enabled)
            {
                writer.WriteBoolean(id, false);
            }
            else if (selection.Options.Label is null && selection.Options.Source is null &&
                     selection.Options.Additional is not { Count: > 0 })
            {
                writer.WriteBoolean(id, true);
            }
            else
            {
                writer.WritePropertyName(id);
                JsonSerializer.Serialize(writer, selection.Options, options);
            }
        }

        writer.WriteEndObject();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class MappingSettingDefinition
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public string? Section { get; init; }

    /// <summary>"range" (slider), "number" or "checkbox".</summary>
    public string Type { get; init; } = "range";

    /// <summary>Scoped JSON paths: mapping (default), from:, from.role:, to:.</summary>
    public string[] Targets { get; init; } = [];

    /// <summary>Runtime binding without a JSON target, currently "outputs".</summary>
    public string? Binding { get; init; }

    public double? Min { get; init; }
    public double? Max { get; init; }
    public double Step { get; init; } = 1;

    /// <summary>Conversion factor: jsonValue = uiValue * scale.</summary>
    public double Scale { get; init; } = 1;

    public string? Unit { get; init; }

    /// <summary>For checkbox: UI checked = raw on XOR inverted.</summary>
    public bool Inverted { get; init; }

    /// <summary>For numeric settings targeting a two-element range: write [-value, value].</summary>
    public bool Symmetric { get; init; }

    /// <summary>Raw output value for a checkbox output binding when checked (default 1).</summary>
    public double? OnValue { get; init; }

    /// <summary>Raw output value for a checkbox output binding when unchecked (default 0).</summary>
    public double? OffValue { get; init; }

    /// <summary>Show an Override switch column; unchecked settings use the JSON/driver value. Without it the setting always overrides the field.</summary>
    public bool Override { get; init; }

    public string? OverrideLabel { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TimingBlock
{
    public int ReportIntervalMs { get; init; } = 8;
    public int LongPressMs { get; init; } = 500;
    public int ShortPulseMs { get; init; } = 50;

    /// <summary>Time constant in ms for decaying absolute target variables driven by relative sources (0 = off).</summary>
    public int RelativeDecayMs { get; init; }
}
