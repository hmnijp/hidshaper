using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HidShaper.Core.UsbIp;

namespace HidShaper.Core.Profiles;

internal sealed record AxisRuleSpec(
    string To,
    string From,
    double Scale,
    bool Invert,
    AxisMode Mode = AxisMode.Absolute,
    double Deadzone = 0,
    double Exponent = 1,
    int RampMs = 0,
    int ReleaseTimeoutMs = 0,
    IReadOnlyList<string>? Sources = null,
    double? InputMin = null,
    double? InputMax = null,
    double? OutputMin = null,
    double? OutputMax = null,
    double Offset = 0,
    IReadOnlyDictionary<string, double>? Map = null,
    double? MapDefault = null,
    double MaxRate = 0,
    int SmoothingMs = 0,
    int DecayMs = 0,
    double Step = 0,
    int RepeatMs = 0,
    int HoldMs = 0,
    CombineOperation Operation = CombineOperation.Sum,
    RuleValueType OutputType = RuleValueType.Auto);

/// <summary>Semantic validation of devices and mappings (load errors are in the catalog).</summary>
public static partial class ProfileValidator
{
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ButtonPattern = new("^[a-z0-9][a-z0-9_]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Variables declared by a report.</summary>
    public static ReportField[] VariablesOf(ReportDefinition rep) => rep.Variables ?? [];

    /// <summary>Standard keyboard usage names merged with device-specific custom names (only for devices with a keys report).</summary>
    public static Dictionary<string, int> KeyUsagesOf(DeviceDocument document)
    {
        if (!(document.Reports ?? []).Any(r => (r.Kind ?? "variables") == "keys"))
            return new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new Dictionary<string, int>(KeyboardUsages.Standard, StringComparer.Ordinal);
        foreach (var (name, usage) in document.Keys ?? [])
            result[name] = usage;
        return result;
    }

    /// <summary>Resolves a source key control written with the "key:" namespace (role prefix handled by the caller).</summary>
    internal static bool TryResolveKeySource(DeviceDocument document, string name, out string keyName)
    {
        const string prefix = "key:";
        keyName = name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : "";
        return keyName.Length > 0 && KeyUsagesOf(document).ContainsKey(keyName);
    }

    public static string FieldName(ReportField field) => field.FieldName;

    /// <summary>All variables of all axes reports in declaration order.</summary>
    public static IEnumerable<ReportField> AllVariables(DeviceDocument document) =>
        AxesReports(document).SelectMany(VariablesOf);

    public static ValidationReport Validate(ProfileCatalog catalog, IReadOnlyList<ProfileModuleDefinition>? modules = null)
    {
        var report = new ValidationReport();
        report.AddRange(catalog.Problems);
        foreach (var entry in catalog.Devices.Values)
            report.AddRange(ValidateDevice(entry));
        foreach (var entry in catalog.Mappings.Values)
            report.AddRange(ValidateMapping(catalog, entry, modules));
        return report;
    }

    /// <summary>Everything that can make one profile unusable: load, device and mapping problems.</summary>
    public static List<ProfileProblem> ValidateForMapping(
        ProfileCatalog catalog,
        MappingEntry entry,
        IReadOnlyList<ProfileModuleDefinition>? modules = null)
    {
        var problems = new List<ProfileProblem>();
        problems.AddRange(catalog.Problems);

        var m = entry.Document;
        var sourceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in m.From.Roles.Values)
        {
            if (!sourceIds.Add(id))
                continue;
            if (catalog.Devices.TryGetValue(id, out var fromEntry))
                problems.AddRange(ValidateDevice(fromEntry));
        }

        if (!string.IsNullOrEmpty(m.To) && !sourceIds.Contains(m.To) && catalog.Devices.TryGetValue(m.To, out var toEntry))
            problems.AddRange(ValidateDevice(toEntry));

        problems.AddRange(ValidateMapping(catalog, entry, modules));
        return problems;
    }

    public static List<ProfileProblem> ValidateDevice(DeviceEntry entry)
    {
        var problems = new List<ProfileProblem>();
        var file = entry.File;
        var d = entry.Document;

        void Err(string where, string message) => problems.Add(new ProfileProblem(file, where, message));

        if (d.SchemaVersion != 1)
            Err("schemaVersion", $"unsupported schema version {d.SchemaVersion} (expected 1)");

        ValidateAppVersion(d.AppVersion, Err);
        CheckId(d.Id, file, Err);

        if (d.Source is null && d.Target is null)
            Err("", "device has neither 'source' nor 'target' block");

        if (d.Source is { } rd)
        {
            var transport = rd.Transport.ToLowerInvariant();
            if (transport is not ("hid" or "rawinput" or "hidhide" or "interception" or "usbip"))
                Err("source.transport", $"unsupported source transport '{rd.Transport}' (supported: hid, rawinput, hidhide, interception, usbip)");
            if (rd.SuppressOriginal is not null && transport != "interception")
                Err("source.suppressOriginal", "only valid with transport \"interception\"");
            if (transport != "usbip")
            {
                if (rd.Host is not null)
                    Err("source.host", "only valid with transport \"usbip\"");
                if (rd.Port is not null)
                    Err("source.port", "only valid with transport \"usbip\"");
                if (rd.BusId is not null)
                    Err("source.busId", "only valid with transport \"usbip\"");
            }
            else
            {
                if (!UsbIpAttach.IsValidHost(rd.Host))
                    Err("source.host", "usbip requires a host name or IP address (letters, digits, '.', '_', ':', '-')");
                if (rd.Port is { } usbPort && usbPort is < 1 or > 65535)
                    Err("source.port", $"port {usbPort} out of range 1..65535");
                if (!UsbIpAttach.IsValidBusId(rd.BusId))
                    Err("source.busId", "usbip requires a valid busId (for example \"1-1\")");
                if (rd.Any)
                    Err("source.any", "usbip requires explicit local HID criteria; \"any\" is not supported");
                if (rd.Vid is null && rd.Pid is null &&
                    rd.UsagePage is null && rd.Usage is null && rd.Interface is null)
                    Err("source", "a 'usbip' source block needs at least one local HID criterion (vid, pid, usagePage, usage, interface) to find the attached device");
            }
            if (rd.Vid is not null && !HexUtil.TryParseUInt16(rd.Vid, out _))
                Err("source.vid", $"'{rd.Vid}' is not a 16-bit hex value");
            if (rd.Pid is not null && !HexUtil.TryParseUInt16(rd.Pid, out _))
                Err("source.pid", $"'{rd.Pid}' is not a 16-bit hex value");
            var usagePageOk = true;
            if (rd.UsagePage is not null && !HexUtil.TryParseUInt16(rd.UsagePage, out _))
            {
                Err("source.usagePage", $"'{rd.UsagePage}' is not a 16-bit hex value");
                usagePageOk = false;
            }

            var usageOk = true;
            if (rd.Usage is not null && !HexUtil.TryParseUInt16(rd.Usage, out _))
            {
                Err("source.usage", $"'{rd.Usage}' is not a 16-bit hex value");
                usageOk = false;
            }

            if (rd.Interface is { } itf && itf is < 0 or > 255)
                Err("source.interface", $"interface {itf} out of range 0..255");

            if (transport == "hid" &&
                rd.Vid is null && rd.Pid is null &&
                rd.UsagePage is null && rd.Usage is null && rd.Interface is null && !rd.Any)
                Err("source", "a 'hid' source block needs at least one criterion or \"any\": true");

            if (transport == "rawinput")
            {
                if (rd.Any)
                    Err("source.any", "raw input requires an explicit keyboard (0001/0006) or mouse (0001/0002) usage; \"any\" is not supported");
                if (rd.UsagePage is null || rd.Usage is null)
                {
                    Err("source.usage", "raw input requires usagePage and usage (0001/0006 keyboard or 0001/0002 mouse)");
                }
                else if (usagePageOk && usageOk &&
                         HexUtil.TryParseUInt16(rd.UsagePage, out var page) &&
                         HexUtil.TryParseUInt16(rd.Usage, out var usage) &&
                         (page != 0x0001 || usage is not (0x0006 or 0x0002)))
                {
                    Err("source.usage", $"raw input supports keyboard (0001/0006) and mouse (0001/0002); got {page:X4}/{usage:X4}");
                }
            }

            if (transport == "hidhide")
            {
                if (rd.Any)
                    Err("source.any", "hidhide requires explicit device criteria; \"any\" is not supported");
                if (rd.Vid is null && rd.Pid is null &&
                    rd.UsagePage is null && rd.Usage is null && rd.Interface is null)
                {
                    Err("source", "a 'hidhide' source block needs at least one device criterion (vid, pid, usagePage, usage, interface)");
                }
            }

            if (transport == "interception")
            {
                if (rd.Any)
                    Err("source.any", "interception requires an explicit keyboard (0001/0006) or mouse (0001/0002) usage; \"any\" is not supported");
                if (rd.UsagePage is null || rd.Usage is null)
                {
                    Err("source.usage", "interception requires usagePage and usage (0001/0006 keyboard or 0001/0002 mouse)");
                }
                else if (usagePageOk && usageOk &&
                         HexUtil.TryParseUInt16(rd.UsagePage, out var ipage) &&
                         HexUtil.TryParseUInt16(rd.Usage, out var iusage) &&
                         (ipage != 0x0001 || iusage is not (0x0006 or 0x0002)))
                {
                    Err("source.usage", $"interception supports keyboard (0001/0006) and mouse (0001/0002); got {ipage:X4}/{iusage:X4}");
                }
            }
        }

        if (d.Target is { } pr)
        {
            if (pr.Transport != "usbip")
                Err("target.transport", $"unsupported target transport '{pr.Transport}' (supported: usbip)");
            if (!HexUtil.TryParseUInt16(pr.Vid, out _))
                Err("target.vid", $"'{pr.Vid}' is not a 16-bit hex value");
            if (!HexUtil.TryParseUInt16(pr.Pid, out _))
                Err("target.pid", $"'{pr.Pid}' is not a 16-bit hex value");
            if (!HexUtil.TryParseUInt16(pr.BcdDevice, out _))
                Err("target.bcdDevice", $"'{pr.BcdDevice}' is not a 16-bit hex value");
            if (string.IsNullOrWhiteSpace(pr.Manufacturer))
                Err("target.manufacturer", "required");
            if (string.IsNullOrWhiteSpace(pr.Product))
                Err("target.product", "required");
            if (pr.HidReportDescriptor is null)
                Err("target.hidReportDescriptor", "required");
            else if (pr.HidReportDescriptor.Length == 0)
                Err("target.hidReportDescriptor", "must not be empty");
            else
            {
                if (pr.HidReportDescriptor.Length > 4096)
                    Err("target.hidReportDescriptor", $"descriptor is too long ({pr.HidReportDescriptor.Length} bytes)");
                if (pr.HidReportDescriptor.Bytes[0] is not (0x05 or 0x06))
                    Err("target.hidReportDescriptor", "HID report descriptor should start with Usage Page (05 xx or 06 xx xx)");
            }
        }

        var reports = d.Reports ?? [];
        var reportIds = new HashSet<int>();
        var reportKinds = new HashSet<(int Id, string Kind)>();
        var allAxes = new HashSet<string>();
        var buttonsReports = new List<(int Index, int Width)>();
        var hasKeysReport = false;

        for (var i = 0; i < reports.Length; i++)
        {
            var rep = reports[i];
            var where = $"reports[{i}]";

            var kind = rep.Kind ?? "variables";
            if (kind is not ("variables" or "buttons" or "keys" or "output"))
            {
                Err($"{where}.kind", $"unknown report kind '{rep.Kind}' (expected variables, buttons, keys or output)");
                continue;
            }

            if (rep.Id is < 0 or > 255)
            {
                Err($"{where}.id", $"report id {rep.Id} out of range 0..255 (0 = no report id byte)");
            }
            else if (!reportKinds.Add((rep.Id, kind)))
            {
                Err($"{where}.id", $"duplicate {kind} report for report id {rep.Id}");
            }
            else
            {
                reportIds.Add(rep.Id);
            }

            if (rep.Length is { } declared && declared is < 1 or > 64)
                Err($"{where}.length", $"length {declared} out of range 1..64");

            var fields = VariablesOf(rep);
            var end = 0;

            switch (kind)
            {
                case "variables":
                case "output":
                    if (fields.Length == 0)
                        Err($"{where}.variables", "variables report must declare at least one variable");
                    for (var j = 0; j < fields.Length; j++)
                    {
                        var f = fields[j];
                        var fw = $"{where}.variables[{j}]";
                        var fname = f.FieldName;
                        if (string.IsNullOrWhiteSpace(fname) || !ButtonPattern.IsMatch(fname))
                            Err($"{fw}.name", $"variable name '{fname}' must match {ButtonPattern}");
                        else if (!allAxes.Add(fname))
                            Err($"{fw}.name", $"variable '{fname}' is declared more than once");
                        if (f.Offset < 0)
                            Err($"{fw}.offset", "offset must be >= 0");
                        var isBitField = f.BitOffset is not null || f.Bits is not null || f.Signed;
                        if (isBitField)
                        {
                            if (f.Bits is not { } bits || bits is < 1 or > 32)
                                Err($"{fw}.bits", "bit field requires 'bits' in range 1..32");
                            else if (f.BitOffset is { } bo && bo is < 0 or > 7)
                                Err($"{fw}.bitOffset", "bitOffset must be 0..7");
                            if (f.Type is not null)
                                Err($"{fw}.type", "bit field must not declare 'type'");
                            if (f.Offset >= 0 && f.Bits is { } b)
                                end = Math.Max(end, f.Offset + (Math.Max(0, f.BitOffset ?? 0) + b + 7) / 8);
                            if (f.Relative && !f.Signed)
                                Err($"{fw}.relative", "relative bit fields must be signed");
                        }
                        else if (!TryReportType(f.Type, out var size, out var signed))
                        {
                            Err($"{fw}.type", $"unknown field type '{f.Type}'");
                            continue;
                        }
                        else
                        {
                            if (f.Relative && !signed)
                                Err($"{fw}.relative", "relative fields must be signed");
                            end = Math.Max(end, f.Offset + size);
                        }
                    }

                    break;

                case "buttons":
                    if (!TryReportType(rep.Type, out var buttonSize, out var buttonSigned) || buttonSigned || buttonSize > 8)
                    {
                        Err($"{where}.type", $"buttons report type must be an unsigned integer (uint24le, uint32le or uint64le), got '{rep.Type}'");
                        buttonsReports.Add((i, -1));
                        break;
                    }

                    buttonsReports.Add((i, buttonSize * 8));
                    if (rep.Offset < 0)
                        Err($"{where}.offset", "offset must be >= 0");
                    end = rep.Offset + buttonSize;
                    break;

                case "keys":
                    if (hasKeysReport)
                    {
                        Err(where, "duplicate keys report");
                        break;
                    }

                    hasKeysReport = true;
                    if (rep.Type != "uint8")
                        Err($"{where}.type", $"keys report type must be uint8 (got '{rep.Type}')");
                    if (rep.Count is < 1 or > 32)
                        Err($"{where}.count", $"count {rep.Count} out of range 1..32");
                    if (rep.Offset < 0)
                        Err($"{where}.offset", "offset must be >= 0");
                    end = rep.Offset + Math.Max(1, rep.Count);
                    break;

            }

            if (end <= 0)
                continue;

            var minLength = end + (rep.Id == 0 ? 0 : 1);
            if (minLength > 64)
                Err(where, $"report needs {minLength} bytes, maximum is 64");
            if (rep.Length is { } len && len < minLength)
                Err($"{where}.length", $"declared length {len} is too small: fields need {minLength} bytes" +
                                        (rep.Id == 0 ? " (no report id byte)" : " including the report id"));
        }

        var allButtonNames = new HashSet<string>(StringComparer.Ordinal);
        void ValidateButtonMap(Dictionary<string, int> map, int width, string prefix)
        {
            var usedBits = new Dictionary<int, string>();
            foreach (var (name, bit) in map)
            {
                var where = $"{prefix}.{name}";
                if (!ButtonPattern.IsMatch(name))
                    Err(where, $"button name '{name}' must match {ButtonPattern}");
                else if (allAxes.Contains(name))
                    Err(where, $"name '{name}' is already used by a variable");
                else if (!allButtonNames.Add(name))
                    Err(where, $"button name '{name}' is already declared");
                if (width > 0 && (bit < 0 || bit >= width))
                    Err(where, $"bit {bit} out of range 0..{width - 1}");
                else if (width > 0 && usedBits.TryGetValue(bit, out var other))
                    Err(where, $"bit {bit} is already used by button '{other}'");
                else if (width > 0)
                    usedBits[bit] = name;
            }
        }

        foreach (var (index, width) in buttonsReports)
        {
            var rep = reports[index];
            if (rep.Buttons is null or { Count: 0 })
            {
                Err($"reports[{index}].buttons", buttonsReports.Count > 1
                    ? "multiple buttons reports require a 'buttons' map on each buttons report"
                    : "buttons report is declared but the 'buttons' map is empty");
            }
            else
            {
                ValidateButtonMap(rep.Buttons, width, $"reports[{index}].buttons");
            }
        }

        var keys = d.Keys ?? [];
        var usedUsages = new Dictionary<int, string>();
        foreach (var (name, usage) in keys)
        {
            var where = $"keys.{name}";
            if (!ButtonPattern.IsMatch(name))
                Err(where, $"key name '{name}' must match {ButtonPattern}");
            else if (allButtonNames.Contains(name))
                Err(where, $"name '{name}' is already used in 'buttons'");
            if (!hasKeysReport)
                Err(where, $"key '{name}' is declared but the device has no keys report");
            if (usage is < 1 or > 255)
                Err(where, $"key usage {usage} out of range 1..255");
            else if (usedUsages.TryGetValue(usage, out var other))
                Err(where, $"key usage {usage} is already used by key '{other}'");
            else
                usedUsages[usage] = name;
        }

        if (d.KeyIds is { } k)
        {
            if (k.Count is < 1 or > 31)
                Err("keyIds.count", $"count {k.Count} out of range 1..31");
            if (k.ShortReport is < 1 or > 255)
                Err("keyIds.short", $"report id {k.ShortReport} out of range 1..255");
            if (k.LongReport is < 1 or > 255)
                Err("keyIds.long", $"report id {k.LongReport} out of range 1..255");
            if (k.ShortReport == k.LongReport)
                Err("keyIds.long", "short and long report ids must differ");
            if (reportIds.Contains(k.ShortReport))
                Err("keyIds.short", $"report id {k.ShortReport} is already declared in 'reports'");
            if (reportIds.Contains(k.LongReport))
                Err("keyIds.long", $"report id {k.LongReport} is already declared in 'reports'");
            if (k.CodeOffset is < 0 or > 65535)
                Err("keyIds.codeOffset", $"codeOffset {k.CodeOffset} out of range 0..65535");
        }

        var keyCodes = d.KeyCodes ?? [];
        var usedCodes = new Dictionary<int, string>();
        foreach (var (name, code) in keyCodes)
        {
            var where = $"keyCodes.{name}";
            if (!ButtonPattern.IsMatch(name))
                Err(where, $"button name '{name}' must match {ButtonPattern}");
            if (allButtonNames.Contains(name))
                Err(where, $"name '{name}' is already used in 'buttons'");
            if (d.KeyIds is null)
                Err(where, "keyCodes require a 'keyIds' block in the same device");
            if (code is < 1 or > 65535)
                Err(where, $"key code {code} out of range 1..65535");
            else if (usedCodes.TryGetValue(code, out var other))
                Err(where, $"key code {code} is already used by '{other}'");
            else
                usedCodes[code] = name;
        }

        if (d.Features is { } ft)
        {
            var setNames = new HashSet<string>();
            var setIds = new HashSet<int>();
            foreach (var (name, def) in ft.Set ?? [])
            {
                var where = $"features.set.{name}";
                if (!ButtonPattern.IsMatch(name))
                    Err(where, $"feature name '{name}' must match {ButtonPattern}");
                else if (!setNames.Add(name))
                    Err(where, $"duplicate feature '{name}'");

                if (def.Id is < 1 or > 255)
                    Err($"{where}.id", $"report id {def.Id} out of range 1..255");
                else if (!setIds.Add(def.Id))
                    Err($"{where}.id", $"duplicate feature report id {def.Id}");

                if (def.Length is { } declared && declared is < 2 or > 64)
                    Err($"{where}.length", $"length {declared} out of range 2..64");

                var fields = def.Fields ?? [];
                if (fields.Length == 0)
                    Err(where, "feature report must declare at least one field");

                var fieldNames = new HashSet<string>();
                var end = 0;
                for (var j = 0; j < fields.Length; j++)
                {
                    var f = fields[j];
                    var fw = $"{where}.fields[{j}]";
                    if (string.IsNullOrWhiteSpace(f.Name) || !ButtonPattern.IsMatch(f.Name))
                        Err($"{fw}.name", $"field name '{f.Name}' must match {ButtonPattern}");
                    else if (!fieldNames.Add(f.Name))
                        Err($"{fw}.name", $"duplicate field name '{f.Name}'");

                    if (f.Offset < 0)
                        Err($"{fw}.offset", "offset must be >= 0");

                    if (f.Bit is { } bit)
                    {
                        if (bit is < 0 or > 7)
                            Err($"{fw}.bit", $"bit {bit} out of range 0..7");
                        if (f.Type is not null)
                            Err($"{fw}.type", "bit field must not declare 'type'");
                        end = Math.Max(end, f.Offset + 1);
                    }
                    else
                    {
                        if (f.Type is null)
                        {
                            Err($"{fw}.type", "field needs either 'bit' or 'type'");
                        }
                        else if (!TryReportType(f.Type, out var size, out var signed))
                        {
                            Err($"{fw}.type", $"unknown field type '{f.Type}'");
                        }
                        else
                        {
                            if (signed)
                                Err($"{fw}.type", $"feature field type must be unsigned (got '{f.Type}')");
                            if (f.Mask is { } mask && mask is < 1 or > 255)
                                Err($"{fw}.mask", $"mask {mask} out of range 1..255");
                            end = Math.Max(end, f.Offset + size);
                        }
                    }

                    if (f.Range is { } valueRange)
                    {
                        if (valueRange.Length != 2 || valueRange[0] > valueRange[1] ||
                            valueRange[0] < 0 || valueRange[1] > 255)
                            Err($"{fw}.range", "expected [min, max] with 0 <= min <= max <= 255");
                    }

                    if (f.Default is { } defaultValue)
                    {
                        if (f.Bit is not null)
                        {
                            if (defaultValue is not (0 or 1))
                                Err($"{fw}.default", $"bit default must be 0 or 1 (got {defaultValue})");
                        }
                        else
                        {
                            if (defaultValue < 0)
                                Err($"{fw}.default", $"default must be >= 0 (got {defaultValue})");
                            if (f.Mask is { } defaultMask && (defaultValue & ~defaultMask) != 0)
                                Err($"{fw}.default", $"default {defaultValue} does not fit mask {defaultMask}");
                            if (f.Range is { Length: 2 } defaultRange &&
                                (defaultValue < defaultRange[0] || defaultValue > defaultRange[1]))
                                Err($"{fw}.default", $"default {defaultValue} is outside range [{defaultRange[0]}, {defaultRange[1]}]");
                        }
                    }
                }

                var minLength = end + 1;
                if (minLength > 64)
                    Err(where, $"feature report needs {minLength} bytes including the report id, maximum is 64");
                if (def.Length is { } len && len < minLength)
                    Err($"{where}.length", $"declared length {len} is too small: fields need {minLength} bytes including the report id");
            }
        }

        if (d.Lcd is { } lcd)
            ValidateLcd(lcd, Err);

        return problems;
    }

    private static void ValidateLcd(LcdBlock lcd, Action<string, string> err)
    {
        if (lcd.Kind != "bitmap")
            err("lcd.kind", $"unsupported display kind '{lcd.Kind}' (supported: bitmap)");
        if (lcd.Width is < 1 or > 4096)
            err("lcd.width", $"width {lcd.Width} out of range 1..4096");
        if (lcd.Height is < 1 or > 4096)
            err("lcd.height", $"height {lcd.Height} out of range 1..4096");
        if (lcd.PixelFormat is not ("mono1" or "gray8" or "rgb565" or "rgb888"))
            err("lcd.pixelFormat", $"unsupported pixel format '{lcd.PixelFormat}' (supported: mono1, gray8, rgb565, rgb888)");

        if (lcd.Layout is { } layout)
        {
            if (layout.PageHeight is { } pageHeight && pageHeight is < 1 or > 64)
                err("lcd.layout.pageHeight", $"pageHeight {pageHeight} out of range 1..64");
            if (layout.BitOrder is { } bitOrder && bitOrder is not ("lsb-top" or "msb-top"))
                err("lcd.layout.bitOrder", $"unknown bit order '{bitOrder}' (expected lsb-top or msb-top)");
        }

        if (lcd.Timing is { } timing && timing.KeepAlivePeriodMs is < 0 or > 600000)
            err("lcd.timing.keepAlivePeriodMs", $"expected 0..600000 (got {timing.KeepAlivePeriodMs})");
    }

    /// <summary>Total feature report length including the report id (declared or computed from fields).</summary>
    public static int FeatureReportLength(FeatureReportDefinition def)
    {
        if (def.Length is { } len)
            return len;
        var end = 0;
        foreach (var f in def.Fields ?? [])
        {
            var size = f.Type is not null && TryReportType(f.Type, out var s, out _) ? s : 1;
            end = Math.Max(end, f.Offset + size);
        }

        return end + 1;
    }

    public static List<ProfileProblem> ValidateMapping(
        ProfileCatalog catalog,
        MappingEntry entry,
        IReadOnlyList<ProfileModuleDefinition>? modules = null)
    {
        var problems = new List<ProfileProblem>();
        var file = entry.File;
        var m = entry.Document;

        void Err(string where, string message) => problems.Add(new ProfileProblem(file, where, message));

        if (m.SchemaVersion != 1)
            Err("schemaVersion", $"unsupported schema version {m.SchemaVersion} (expected 1)");

        ValidateAppVersion(m.AppVersion, Err);
        CheckId(m.Id, file, Err);

        if (m.Bind is not null && !UsbIpNetwork.TryValidateBind(m.Bind, out _, out var bindError))
            Err("bind", bindError);
        if (m.Port is { } bindPort && bindPort is < 0 or > 65535)
            Err("port", $"expected 0..65535 (got {bindPort})");

        if (m.Timing is { } tm)
        {
            if (tm.ReportIntervalMs is < 0 or > 1000)
                Err("timing.reportIntervalMs", $"expected 0..1000 (got {tm.ReportIntervalMs})");
            if (tm.LongPressMs is < 1 or > 10000)
                Err("timing.longPressMs", $"expected 1..10000 (got {tm.LongPressMs})");
            if (tm.ShortPulseMs is < 0 or > 1000)
                Err("timing.shortPulseMs", $"expected 0..1000 (got {tm.ShortPulseMs})");
            if (tm.RelativeDecayMs is < 0 or > 10000)
                Err("timing.relativeDecayMs", $"expected 0..10000 (got {tm.RelativeDecayMs})");
        }

        if (!TryResolveSourceRoles(catalog, m.From, out var sourceRoles, Err) || sourceRoles.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(m.To) && !catalog.Devices.ContainsKey(m.To))
                Err("to", $"unknown device '{m.To}'");
            return problems;
        }

        DeviceEntry? toEntry = null;
        if (!string.IsNullOrWhiteSpace(m.To))
        {
            if (!catalog.Devices.TryGetValue(m.To, out toEntry))
                Err("to", $"unknown device '{m.To}'");
        }

        var from = sourceRoles[0].Document;
        var to = toEntry?.Document;
        var roleMap = m.From.IsRoleMap;

        foreach (var role in sourceRoles)
        {
            if (role.Document.Source is null)
            {
                Err(role.Prefixed ? $"from.{role.Role}" : "from",
                    $"device '{role.Entry.Id}' has no 'source' block and cannot be a source");
            }
        }

        if (to is not null && to.Target is null)
            Err("to", $"device '{to.Id}' has no 'target' block and cannot be a target");

        var requested = string.IsNullOrWhiteSpace(m.Mode) ? "auto" : m.Mode;
        bool modeOk;
        BridgeMode mode;
        string modeError;
        if (roleMap)
        {
            mode = BridgeMode.Remap;
            if (to is null)
            {
                modeOk = false;
                modeError = "multi-source profiles require a target device ('to')";
            }
            else if (requested is "auto" or "remap")
            {
                modeOk = true;
                modeError = "";
            }
            else
            {
                modeOk = false;
                modeError = $"multi-source profiles support only remap mode (got '{requested}')";
            }
        }
        else
        {
            modeOk = TryResolveMode(from, to, m.Mode, out mode, out modeError, m);
        }

        if (!modeOk)
            Err("mode", modeError);

        ValidateSettings(catalog, entry, sourceRoles, toEntry, Err);
        ValidateModules(entry, sourceRoles, modules, Err);

        if (to is null)
        {
            if (modeOk && mode == BridgeMode.Monitor)
                ValidateMonitorRules(m, Err);
            return problems;
        }

        var pinErrors = new List<(string Where, string Message)>();
        var pins = ParsePins(m, sourceRoles, roleMap, pinErrors);
        foreach (var (where, message) in pinErrors)
            Err(where, message);

        var outputErrors = new List<(string Where, string Message)>();
        ParseOutputs(m, from, to, roleMap, outputErrors);
        foreach (var (where, message) in outputErrors)
            Err(where, message);

        var axesErrors = new List<(string Where, string Message)>();
        if (roleMap)
            ParseRoleAxes(m.Variables, sourceRoles, to, axesErrors, pins);
        else
            ParseAxes(m.Variables, from, to, axesErrors, pins);
        foreach (var (where, message) in axesErrors)
            Err(where, message);

        var buttons = m.Buttons ?? [];
        if (modeOk && mode == BridgeMode.Passthrough)
        {
            if (buttons.Count > 0)
                Err("buttons", "passthrough mode copies raw reports; button mappings are not supported");
            if (!IsSameAxes(m.Variables))
                Err("variables", "passthrough mode copies raw reports; explicit variable rules are not supported");
            if (m.Pins is { Count: > 0 })
                Err("pins", "passthrough mode copies raw reports; pins are not supported");
        }

        var remap = modeOk && mode == BridgeMode.Remap;
        var mappedTargets = new Dictionary<string, string>();
        var toButtons = AllButtons(to);
        var toKeys = KeyUsagesOf(to);
        var toCodes = to.KeyCodes ?? [];
        foreach (var (src, mapping) in buttons)
        {
            var where = $"buttons.{src}";
            var dst = mapping.Target ?? mapping.To ?? "";
            if (mapping.Target is not null && (mapping.From is not null || mapping.To is not null || mapping.Mode is not null ||
                                              mapping.In is not null || mapping.Min is not null || mapping.Max is not null ||
                                              mapping.On is not null || mapping.Off is not null ||
                                              mapping.LongPressTo is not null || mapping.LongPressKeyId || mapping.LongPressMs is not null))
            {
                Err(where, "use either a target string or a rule object, not both");
                continue;
            }

            if (string.IsNullOrWhiteSpace(dst))
            {
                Err(where, "button rule requires 'to' (target button or key name)");
                continue;
            }

            var buttonMode = ButtonRuleMode.Level;
            if (mapping.Mode is not null && !TryParseButtonMode(mapping.Mode, out buttonMode))
            {
                Err($"{where}.mode", $"unknown button mode '{mapping.Mode}' (expected level, switch, toggle, pulse or repeat)");
                continue;
            }

            var rawFrom = string.IsNullOrWhiteSpace(mapping.From) ? null : mapping.From;
            if (rawFrom is not null)
            {
                if (!remap)
                {
                    Err(where, "button rules with 'from' require remap mode");
                    continue;
                }

                var fromName = rawFrom.StartsWith('@') ? rawFrom[1..] : rawFrom;
                DeviceDocument sourceDoc;
                string variableName;
                var fromPrefix = "";
                if (roleMap)
                {
                    if (!TryResolveQualified(sourceRoles, fromName, out var role, out var variableName2))
                    {
                        Err(where, $"multi-source rule source '{rawFrom}' must be prefixed with '<role>:' matching a role in 'from'");
                        continue;
                    }

                    sourceDoc = role.Document;
                    variableName = variableName2;
                    fromPrefix = role.Prefix;
                }
                else
                {
                    sourceDoc = from;
                    variableName = fromName;
                }

                var isRaw = AxisNamesOf(sourceDoc).Contains(variableName);
                var isSourceButton = AllButtons(sourceDoc).ContainsKey(variableName);
                var isSourceKey = TryResolveKeySource(sourceDoc, variableName, out _);
                var pin = pins.FirstOrDefault(p => p.Name == fromPrefix + variableName);
                if (!isRaw && !isSourceButton && !isSourceKey && pin is null)
                {
                    Err(where, $"source device '{sourceDoc.Id}' has no variable, button, key or pin '{variableName}'");
                    continue;
                }

                var allowTruthy = isSourceButton || isSourceKey || pin is { Type: RuleValueType.Bool };
                if (!ValidateButtonCondition(where, mapping, buttonMode, allowTruthy, Err))
                    continue;
            }
            else
            {
                DeviceDocument sourceDoc = from;
                var sourceName = src;
                if (roleMap)
                {
                    if (!TryResolveQualified(sourceRoles, src, out var role, out var buttonName))
                    {
                        Err(where, $"multi-source button '{src}' must be prefixed with '<role>:' matching a role in 'from'");
                        continue;
                    }

                    sourceDoc = role.Document;
                    sourceName = buttonName;
                }

                var sourceIsKey = TryResolveKeySource(sourceDoc, sourceName, out _);
                if (!AllButtons(sourceDoc).ContainsKey(sourceName) && !sourceIsKey)
                {
                    Err(where, $"source device '{sourceDoc.Id}' has no button '{sourceName}' (or key)");
                    continue;
                }

                if (mapping.In is not null || mapping.Min is not null || mapping.Max is not null ||
                    mapping.On is not null || mapping.Off is not null)
                {
                    Err(where, "conditions (in/min/max/on/off) require 'from' a numeric source variable");
                    continue;
                }

                if (buttonMode == ButtonRuleMode.Switch)
                {
                    Err(where, "switch mode requires 'from' a numeric source variable with 'on'/'off' thresholds");
                    continue;
                }
            }

            var targetOk = toButtons.ContainsKey(dst)
                           || (remap && toKeys.ContainsKey(dst))
                           || (to.KeyIds is not null && toCodes.ContainsKey(dst));
            if (!targetOk)
            {
                Err(where, remap
                    ? $"target device '{to.Id}' has no button, key or key code '{dst}'"
                    : $"target device '{to.Id}' has no button '{dst}'");
                continue;
            }

            if (mappedTargets.TryGetValue(dst, out var other))
                Err(where, $"target '{dst}' is already mapped from '{other}'");
            else
                mappedTargets[dst] = src;

            var hasLongTo = !string.IsNullOrWhiteSpace(mapping.LongPressTo);
            var hasLongKeyId = mapping.LongPressKeyId;
            if (mapping.LongPressMs is { } lpMs && lpMs is < 1 or > 60000)
                Err($"{where}.longPress.ms", $"expected 1..60000 (got {lpMs})");
            if (hasLongTo && hasLongKeyId)
            {
                Err($"{where}.longPress", "use either 'to' or 'keyId', not both");
            }
            else if (mapping.LongPressMs is not null && !hasLongTo && !hasLongKeyId)
            {
                Err($"{where}.longPress", "expected 'to' or 'keyId'");
            }
            else if (hasLongTo || hasLongKeyId)
            {
                if (buttonMode != ButtonRuleMode.Level)
                    Err($"{where}.longPress", "longPress is only supported in level mode");

                if (hasLongKeyId)
                {
                    if (to.KeyIds is null)
                    {
                        Err($"{where}.longPress", "keyId longPress requires a target device with 'keyIds'");
                    }
                    else
                    {
                        var keyIds = to.KeyIds;
                        if (toButtons.TryGetValue(dst, out var bit))
                        {
                            if (bit >= 32 || bit + keyIds.CodeOffset > 65535)
                                Err($"{where}.longPress", $"target bit {bit} cannot be encoded as a key id");
                        }
                        else if (!toCodes.ContainsKey(dst))
                        {
                            Err($"{where}.longPress", $"mapped target '{dst}' has no key id (neither a target bit nor a key code)");
                        }
                    }
                }
                else
                {
                    var longTo = mapping.LongPressTo!.Trim();
                    if (!toButtons.ContainsKey(longTo) && !(remap && toKeys.ContainsKey(longTo)))
                        Err($"{where}.longPress", $"target device '{to.Id}' has no button or key '{longTo}'");

                    if (longTo == dst)
                        Err($"{where}.longPress", $"alternate target '{longTo}' is identical to the primary target");
                    if (mappedTargets.TryGetValue(longTo, out var longOther))
                        Err($"{where}.longPress", $"target '{longTo}' is already mapped from '{longOther}'");
                    else if (longTo != dst)
                        mappedTargets[longTo] = $"{src}.longPress";
                }
            }
        }

        if (roleMap)
        {
            if (m.Features is { Count: > 0 })
                Err("features", "multi-source profiles do not support feature forwarding");
        }
        else
        {
            var mappedFeatureTargets = new Dictionary<string, string>();
            foreach (var (src, dst) in m.Features ?? [])
            {
                var where = $"features.{src}";
                if (!(from.Features?.Set ?? []).ContainsKey(src))
                    Err(where, $"source device '{from.Id}' has no set feature '{src}'");
                if (!(to.Features?.Set ?? []).ContainsKey(dst))
                    Err(where, $"target device '{to.Id}' has no set feature '{dst}'");
                if (mappedFeatureTargets.TryGetValue(dst, out var other))
                    Err(where, $"target feature '{dst}' is already mapped from '{other}'");
                else
                    mappedFeatureTargets[dst] = src;
            }
        }

        return problems;
    }

    private static void ValidateAppVersion(string? appVersion, Action<string, string> err)
    {
        if (!AppVersion.IsValidProfileVersion(appVersion, out var error))
            err("appVersion", error);
    }

    internal static void ValidateModules(
        MappingEntry entry,
        IReadOnlyList<SourceRole> roles,
        IReadOnlyList<ProfileModuleDefinition>? definitions,
        Action<string, string> err)
    {
        if (entry.Document.Modules is not { Count: > 0 } modules)
            return;

        foreach (var (id, selection) in modules)
        {
            var where = $"modules.{id}";
            var options = selection.Options;
            if (options.Label is not null && string.IsNullOrWhiteSpace(options.Label))
                err($"{where}.label", "must not be empty");
            if (definitions is null)
                continue;

            var definition = definitions.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));
            if (definition is null)
            {
                err(where, $"unknown module '{id}' (supported: {string.Join(", ", definitions.Select(d => d.Id))})");
                continue;
            }

            if (!selection.Enabled)
                continue;

            SourceRole? role = null;
            if (!definition.SupportsSource)
            {
                if (options.Source is not null)
                    err($"{where}.source", $"not supported for module '{id}'");
            }
            else
            {
                var roleName = ProfileModuleDefinition.ResolveRole(options.Source, roles);
                if (roleName is null)
                    err($"{where}.source", $"unknown source role '{options.Source}'");
                else
                    role = roles.First(r => r.Role == roleName);
            }

            definition.Validate?.Invoke(
                new ProfileModuleContext(where, definition, entry, selection, role), err);
        }
    }

    internal static bool TryResolveSourceRoles(
        ProfileCatalog catalog, MappingFrom from, out List<SourceRole> roles, Action<string, string> err)
    {
        roles = [];
        if (!from.IsRoleMap)
        {
            var id = from.SingleDevice;
            if (!catalog.Devices.TryGetValue(id, out var entry))
            {
                err("from", $"unknown device '{id}'");
                return false;
            }

            roles.Add(new SourceRole("", entry, false));
            return true;
        }

        if (from.Roles.Count == 0)
        {
            err("from", "role map must declare at least one role");
            return false;
        }

        var ok = true;
        foreach (var (role, id) in from.Roles)
        {
            var where = $"from.{role}";
            if (string.IsNullOrWhiteSpace(role) || !ButtonPattern.IsMatch(role))
            {
                err(where, $"role name '{role}' must match {ButtonPattern}");
                ok = false;
            }

            if (!catalog.Devices.TryGetValue(id, out var entry))
            {
                err(where, $"unknown device '{id}'");
                ok = false;
                continue;
            }

            roles.Add(new SourceRole(role, entry, true));
        }

        return ok;
    }

    private static bool TryResolveQualified(IReadOnlyList<SourceRole> roles, string qualified, out SourceRole role, out string name)
    {
        role = null!;
        name = "";
        var separator = qualified.IndexOf(':');
        if (separator <= 0 || separator >= qualified.Length - 1)
            return false;
        var roleName = qualified[..separator];
        var found = roles.FirstOrDefault(r => r.Role == roleName);
        if (found is null)
            return false;
        role = found;
        name = qualified[(separator + 1)..];
        return true;
    }

    public static Dictionary<string, int> AllButtons(DeviceDocument device)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var rep in device.Reports ?? [])
        {
            if ((rep.Kind ?? "variables") != "buttons" || rep.Buttons is not { Count: > 0 })
                continue;
            foreach (var (name, bit) in rep.Buttons)
                result[name] = bit;
        }

        return result;
    }

    internal static Dictionary<string, int> ButtonsOfReport(DeviceDocument device, ReportDefinition rep) =>
        rep.Buttons is { Count: > 0 }
            ? new Dictionary<string, int>(rep.Buttons, StringComparer.Ordinal)
            : new Dictionary<string, int>(StringComparer.Ordinal);

    internal static void CheckId(string id, string file, Action<string, string> err)
    {
        if (!IdPattern.IsMatch(id))
            err("id", $"'{id}' must match {IdPattern}");
        var stem = Path.GetFileNameWithoutExtension(file);
        if (!string.IsNullOrEmpty(id) && id != stem)
            err("id", $"id '{id}' does not match file name '{stem}.json'");
    }

    /// <summary>Total report length including the report id (declared or computed from the layout).</summary>
    public static int ReportLength(ReportDefinition rep)
    {
        if (rep.Length is { } len)
            return len;

        var end = 0;
        switch (rep.Kind ?? "variables")
        {
            case "variables":
            case "output":
                foreach (var f in VariablesOf(rep))
                {
                    if (f.IsBitField)
                        end = Math.Max(end, f.Offset + ((f.BitOffset ?? 0) + (f.Bits ?? 0) + 7) / 8);
                    else if (TryReportType(f.Type, out var size, out _))
                        end = Math.Max(end, f.Offset + size);
                }

                break;

            case "buttons":
                if (TryReportType(rep.Type, out var bsize, out _))
                    end = rep.Offset + bsize;
                break;

            case "keys":
                end = rep.Offset + Math.Max(1, rep.Count);
                break;

        }

        return end + (rep.Id == 0 ? 0 : 1);
    }

    internal static bool IsSameAxes(JsonElement? axes)
    {
        if (axes is null)
            return true;
        var el = axes.Value;
        return el.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
               || (el.ValueKind == JsonValueKind.String && el.GetString() == "same");
    }

    public static bool TryReportType(string? type, out int size, out bool signed)
    {
        (size, signed) = type switch
        {
            "uint8" => (1, false),
            "int8" => (1, true),
            "uint24le" => (3, false),
            "int16le" or "int16be" => (2, true),
            "uint16le" or "uint16be" => (2, false),
            "int32le" or "int32be" => (4, true),
            "uint32le" or "uint32be" => (4, false),
            "uint64le" or "uint64be" => (8, false),
            _ => (0, false),
        };
        return size > 0;
    }

    internal static List<ReportDefinition> AxesReports(DeviceDocument d) =>
        (d.Reports ?? []).Where(r => (r.Kind ?? "variables") == "variables").ToList();

    internal static List<string> AxisNamesOf(DeviceDocument d)
    {
        var names = new List<string>();
        foreach (var f in AllVariables(d))
        {
            if (!names.Contains(f.FieldName))
                names.Add(f.FieldName);
        }

        return names;
    }

    private static bool HasRemapRules(MappingDocument? mapping) =>
        mapping is not null && (mapping.Buttons.Count > 0 ||
                                mapping.Pins is { Count: > 0 } || !IsSameAxes(mapping.Variables));

    public static bool TryResolveMode(
        DeviceDocument from,
        DeviceDocument? to,
        string? declared,
        out BridgeMode mode,
        out string error,
        MappingDocument? mapping = null)
    {
        mode = BridgeMode.Monitor;
        error = "";
        var requested = string.IsNullOrWhiteSpace(declared) ? "auto" : declared;

        if (requested == "monitor")
        {
            if (to is not null)
            {
                error = "monitor mode does not use a target ('to' must be omitted)";
                return false;
            }

            mode = BridgeMode.Monitor;
            return true;
        }

        if (to is null)
        {
            if (requested == "auto")
            {
                mode = BridgeMode.Monitor;
                return true;
            }

            error = $"mode '{requested}' requires a target device ('to')";
            return false;
        }

        switch (requested)
        {
            case "passthrough":
                if (!TryCheckPassthrough(from, to, out var passthroughError))
                {
                    error = passthroughError;
                    return false;
                }

                mode = BridgeMode.Passthrough;
                return true;

            case "remap":
                mode = BridgeMode.Remap;
                return true;

            case "auto":
                if (HasRemapRules(mapping))
                {
                    mode = BridgeMode.Remap;
                    return true;
                }

                if (TryCheckPassthrough(from, to, out var autoPassthroughError))
                {
                    mode = BridgeMode.Passthrough;
                    return true;
                }

                error = "cannot infer mode: target is neither a compatible raw passthrough device " +
                        "nor a remap target with mapping rules: " + autoPassthroughError;
                return false;

            default:
                error = $"unknown mode '{requested}' (expected auto, passthrough, remap or monitor)";
                return false;
        }
    }

    private static void ValidateMonitorRules(MappingDocument m, Action<string, string> err)
    {
        if (m.To is not null)
            err("to", "monitor mode does not use a target ('to' must be omitted)");
        if (m.Buttons is { Count: > 0 })
            err("buttons", "monitor mode does not map buttons");
        if (m.Pins is { Count: > 0 })
            err("pins", "monitor mode does not use pins");
        if (m.Buttons.Values.Any(b => b.LongPressTo is not null || b.LongPressKeyId || b.LongPressMs is not null))
            err("buttons", "monitor mode does not use long-press rules");
        if (!IsSameAxes(m.Variables))
            err("variables", "monitor mode does not use variable rules");
        if (m.Features is { Count: > 0 })
            err("features", "monitor mode does not forward features");
        if (m.Outputs is { Count: > 0 })
            err("outputs", "monitor mode does not use outputs");
    }

    /// <summary>
    /// Raw passthrough compatibility: input reports must use the same report ids and wire
    /// lengths (report id 0 means no id byte). Only report framing matters, not field names.
    /// </summary>
    internal static bool TryCheckPassthrough(DeviceDocument from, DeviceDocument to, out string error)
    {
        var source = InputFraming(from);
        var target = InputFraming(to);
        if (from.Id == to.Id && source.Count == 0 && target.Count == 0)
        {
            // Generated identity passthrough: the same descriptor is used on both sides,
            // so the raw input report framing is identical by construction.
            error = "";
            return true;
        }

        if (source.Count == 0)
        {
            error = $"passthrough requires declared input reports in source device '{from.Id}'";
            return false;
        }

        if (target.Count == 0)
        {
            error = $"passthrough requires declared input reports in target device '{to.Id}'";
            return false;
        }

        if (!source.Keys.OrderBy(i => i).SequenceEqual(target.Keys.OrderBy(i => i)))
        {
            error = $"passthrough requires matching input report ids: source [{FormatIds(source)}], target [{FormatIds(target)}]";
            return false;
        }

        foreach (var (id, sourceLength) in source.OrderBy(kv => kv.Key))
        {
            var targetLength = target[id];
            if (sourceLength != targetLength)
            {
                error = $"passthrough report {id} length differs: source {sourceLength}, target {targetLength}";
                return false;
            }
        }

        error = "";
        return true;
    }

    private static string FormatIds(Dictionary<int, int> framing) =>
        string.Join(", ", framing.Keys.OrderBy(i => i));

    private static Dictionary<int, int> InputFraming(DeviceDocument device)
    {
        var framing = new Dictionary<int, int>();
        foreach (var rep in device.Reports ?? [])
        {
            var kind = rep.Kind ?? "variables";
            if (kind is not ("variables" or "buttons" or "keys"))
                continue;
            var length = ReportLength(rep);
            framing[rep.Id] = framing.TryGetValue(rep.Id, out var current) ? Math.Max(current, length) : length;
        }

        return framing;
    }

    internal static bool TryParseButtonMode(string? name, out ButtonRuleMode mode)
    {
        switch (name)
        {
            case null or "level": mode = ButtonRuleMode.Level; return true;
            case "switch": mode = ButtonRuleMode.Switch; return true;
            case "toggle": mode = ButtonRuleMode.Toggle; return true;
            case "pulse": mode = ButtonRuleMode.Pulse; return true;
            case "repeat": mode = ButtonRuleMode.Repeat; return true;
            default: mode = ButtonRuleMode.Level; return false;
        }
    }

    private static bool ValidateButtonCondition(string where, ButtonMappingValue mapping, ButtonRuleMode mode, bool allowTruthy, Action<string, string> err)
    {
        var ok = true;
        if (mapping.In is { } inValues)
        {
            if (inValues.Length == 0)
            {
                err($"{where}.in", "expected at least one value");
                ok = false;
            }

            if (inValues.Any(v => double.IsNaN(v) || double.IsInfinity(v)))
            {
                err($"{where}.in", "expected finite numbers");
                ok = false;
            }
        }

        if (mapping.Min is { } min && mapping.Max is { } max && min > max)
        {
            err(where, $"'min' ({min}) must not exceed 'max' ({max})");
            ok = false;
        }

        if (mode == ButtonRuleMode.Switch)
        {
            if (mapping.On is not { } on || mapping.Off is not { } off)
            {
                err(where, "switch mode requires 'on' and 'off' thresholds");
                ok = false;
            }
            else if (off >= on)
            {
                err(where, $"'off' ({off}) must be less than 'on' ({on})");
                ok = false;
            }
        }
        else if (mapping.On is not null || mapping.Off is not null)
        {
            err(where, "'on'/'off' thresholds are only valid in switch mode");
            ok = false;
        }

        if (mode == ButtonRuleMode.Level && mapping.In is null && mapping.Min is null && mapping.Max is null && !allowTruthy)
        {
            err(where, "level rule with 'from' requires 'in', 'min' or 'max'");
            ok = false;
        }

        if (mapping.HoldMs < 0 || mapping.IntervalMs < 0 || mapping.InitialDelayMs < 0)
        {
            err(where, "holdMs/intervalMs/initialDelayMs must be >= 0");
            ok = false;
        }

        return ok;
    }
}
