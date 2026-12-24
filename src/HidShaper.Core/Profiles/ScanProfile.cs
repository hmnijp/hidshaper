using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Translation;
using HidShaper.Core.UsbIp;

namespace HidShaper.Core.Profiles;

public sealed class ScanAxis
{
    public required string Name { get; init; }

    /// <summary>Byte-aligned type (int16le, uint8, ...); empty for bit-packed variables.</summary>
    public required string Type { get; init; }

    public required int Offset { get; init; }

    /// <summary>Bit offset inside the byte at <see cref="Offset"/> for bit-packed variables.</summary>
    public int? BitOffset { get; init; }

    /// <summary>Bit width for bit-packed variables (4 for a hat, 10/12 for bit axes, ...).</summary>
    public int? Bits { get; init; }

    public bool Signed { get; init; }

    public required int LogicalMin { get; init; }
    public required int LogicalMax { get; init; }
    public required int UsagePage { get; init; }
    public required int Usage { get; init; }
    public bool Observed { get; set; }
    public int ObservedMin { get; set; }
    public int ObservedMax { get; set; }
    public bool Changed => Observed && ObservedMin != ObservedMax;
}

public sealed class ScanButton
{
    public required string Name { get; init; }
    public required int Bit { get; init; }
    public required int Usage { get; init; }
    public bool Observed { get; set; }
}

public sealed class ScanReport
{
    public required int Id { get; init; }
    public required int PayloadLength { get; init; }
    public required int Length { get; init; }
    public List<ScanAxis> Axes { get; } = [];
    public List<ScanButton> Buttons { get; } = [];
    public int ButtonsOffset { get; set; }
    public string ButtonsType { get; set; } = "";
}

/// <summary>
/// Builds a device JSON layout ("variables" + "buttons") from HID input capabilities and
/// optionally observes live reports during a scan to show which buttons/variables were used.
/// Device JSON carries only decoding info; logical ranges are diagnostics printed by the CLI.
/// </summary>
public sealed class ScanProfile
{
    private sealed record PendingButton(int ReportId, int AbsoluteBit, int Usage);

    private readonly List<ScanReport> _reports = [];
    private readonly Dictionary<int, ScanReport> _reportsById = new();
    private readonly List<string> _warnings = [];

    public bool UsesReportIds { get; private set; }

    public IReadOnlyList<ScanReport> Reports => _reports;

    public IReadOnlyList<string> Warnings => _warnings;

    public static ScanProfile FromCaps(IReadOnlyList<HidInputCap> caps)
    {
        var profile = new ScanProfile();
        profile.BuildFromCaps(caps);
        return profile;
    }

    /// <summary>Feeds a raw source report (report id byte first when the device uses report ids).</summary>
    public void Observe(ReadOnlySpan<byte> report)
    {
        if (report.Length == 0)
            return;

        if (UsesReportIds)
        {
            var id = report[0];
            ObservePayload(id, report[1..]);
        }
        else
        {
            ObservePayload(0, report);
        }
    }

    public void ObservePayload(int reportId, ReadOnlySpan<byte> payload)
    {
        if (!_reportsById.TryGetValue(reportId, out var report))
            return;

        foreach (var axis in report.Axes)
        {
            var value = ReadAxisValue(payload, axis, out var inRange);
            if (!inRange)
                continue;
            if (!axis.Observed)
            {
                axis.Observed = true;
                axis.ObservedMin = value;
                axis.ObservedMax = value;
            }
            else
            {
                if (value < axis.ObservedMin)
                    axis.ObservedMin = value;
                if (value > axis.ObservedMax)
                    axis.ObservedMax = value;
            }
        }

        if (report.Buttons.Count > 0 && report.ButtonsType.Length > 0)
        {
            var raw = ReportCodec.ReadUnsigned(payload, report.ButtonsOffset, report.ButtonsType);
            foreach (var button in report.Buttons)
            {
                if (button.Bit is >= 0 and < 64 && ((raw >> button.Bit) & 1) != 0)
                    button.Observed = true;
            }
        }
    }

    private static int ReadAxisValue(ReadOnlySpan<byte> payload, ScanAxis axis, out bool inRange)
    {
        inRange = false;
        if (axis.Bits is { } bits)
        {
            var bitOffset = axis.BitOffset ?? 0;
            var endByte = axis.Offset + (bitOffset + bits + 7) / 8;
            if (axis.Offset < 0 || axis.Offset >= payload.Length || endByte > payload.Length)
                return 0;
            inRange = true;
            return (int)ReportCodec.ReadBits(payload, axis.Offset, bitOffset, bits, axis.Signed);
        }

        var size = ReportCodec.TypeSize(axis.Type);
        if (size <= 0 || axis.Offset < 0 || axis.Offset + size > payload.Length)
            return 0;
        inRange = true;
        return (int)ReportCodec.ReadSigned(payload, axis.Offset, axis.Type);
    }

    public string BuildDeviceJson(HidDeviceInfo info, ReadOnlySpan<byte> descriptor, string id, string? label = null)
    {
        var baseNode = JsonNode.Parse(PassthroughProfileGenerator.BuildDeviceJson(info, descriptor, id, label))!.AsObject();
        var reportsArray = new JsonArray();
        foreach (var report in _reports)
        {
            if (report.Axes.Count > 0)
            {
                var variables = new JsonArray();
                foreach (var axis in report.Axes)
                {
                    var node = new JsonObject
                    {
                        ["name"] = axis.Name,
                        ["offset"] = axis.Offset,
                    };
                    if (axis.Bits is { } bits)
                    {
                        node["bitOffset"] = axis.BitOffset ?? 0;
                        node["bits"] = bits;
                        if (axis.Signed)
                            node["signed"] = true;
                    }
                    else
                    {
                        node["type"] = axis.Type;
                    }

                    variables.Add(node);
                }

                reportsArray.Add(new JsonObject
                {
                    ["id"] = report.Id,
                    ["kind"] = "variables",
                    ["length"] = report.Length,
                    ["variables"] = variables,
                });
            }

            if (report.Buttons.Count > 0)
            {
                var buttons = new JsonObject();
                foreach (var button in report.Buttons)
                    buttons[button.Name] = button.Bit;
                reportsArray.Add(new JsonObject
                {
                    ["id"] = report.Id,
                    ["kind"] = "buttons",
                    ["offset"] = report.ButtonsOffset,
                    ["type"] = report.ButtonsType,
                    ["length"] = report.Length,
                    ["buttons"] = buttons,
                });
            }
        }

        baseNode["reports"] = reportsArray;
        return baseNode.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static string BuildMonitorMappingJson(string deviceId, string mappingId)
    {
        var mapping = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["appVersion"] = AppVersion.CurrentText,
            ["bind"] = UsbIpNetwork.DefaultBind,
            ["port"] = UsbIpNetwork.DefaultPort,
            ["id"] = mappingId,
            ["label"] = $"Monitor {deviceId}",
            ["from"] = deviceId,
            ["mode"] = "monitor",
        };
        return mapping.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private void BuildFromCaps(IReadOnlyList<HidInputCap> caps)
    {
        UsesReportIds = caps.Any(c => c.ReportId != 0);

        // Payload length per report id from all input caps (including padding).
        var payloadBits = new Dictionary<int, int>();
        foreach (var cap in caps)
        {
            if (cap.ReportSize <= 0 || cap.ReportCount <= 0)
                continue;
            var bits = Math.Max(cap.LastBit + 1, cap.FirstBit + cap.ReportSize * cap.ReportCount);
            payloadBits[cap.ReportId] = payloadBits.TryGetValue(cap.ReportId, out var current)
                ? Math.Max(current, bits)
                : bits;
        }

        var pendingButtons = new List<PendingButton>();
        var axisNames = new HashSet<string>(StringComparer.Ordinal);
        var warnedPages = new HashSet<int>();

        foreach (var cap in caps)
        {
            if (cap.IsAlias || cap.IsPadding)
                continue;
            if (cap.ReportSize <= 0 || cap.ReportCount <= 0)
                continue;

            if (cap.IsButton || cap.UsagePage == 0x09)
            {
                for (var i = 0; i < cap.ReportCount; i++)
                {
                    var usage = cap.UsageMin + (cap.IsRange ? i : 0);
                    var absoluteBit = cap.FirstBit + i * cap.ReportSize;
                    pendingButtons.Add(new PendingButton(cap.ReportId, absoluteBit, usage));
                }

                continue;
            }

            var isDesktopAxis = cap.UsagePage == 0x01 && cap.UsageMin is >= 0x30 and <= 0x39;
            var isSimulationAxis = cap.UsagePage == 0x02 && cap.UsageMin is >= 0xB0 and <= 0xD0;
            if (isDesktopAxis || isSimulationAxis)
            {
                for (var i = 0; i < cap.ReportCount; i++)
                {
                    if (!cap.IsRange && i > 0)
                        break; // repeated usage without a range: one named variable is enough
                    var usage = cap.UsageMin + (cap.IsRange ? i : 0);
                    var valid = cap.UsagePage == 0x01
                        ? usage is >= 0x30 and <= 0x39
                        : usage is >= 0xB0 and <= 0xD0;
                    if (!valid)
                    {
                        AddWarning($"report {cap.ReportId}: usage 0x{cap.UsagePage:X2}/0x{usage:X2} is outside known axes; skipped");
                        continue;
                    }

                    AddAxis(cap, i, usage, payloadBits, axisNames);
                }

                continue;
            }

            if (cap.UsagePage == 0x07)
            {
                if (warnedPages.Add(0x07))
                    AddWarning("keyboard usage page (0x07) is not scanned; use the generic-keyboard rawinput profile");
            }
            else if (cap.UsagePage != 0x09 && cap.UsagePage != 0x02 && warnedPages.Add(cap.UsagePage))
            {
                AddWarning($"input usages on page 0x{cap.UsagePage:X2} are not supported by scan; skipped");
            }
            else if (cap.UsagePage == 0x02)
            {
                AddWarning($"report {cap.ReportId}: simulation usage 0x{cap.UsageMin:X2} is not a known axis; skipped");
            }
        }

        // Group buttons per report and compute byte offset / unsigned type.
        var buttonNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in pendingButtons.GroupBy(b => b.ReportId).OrderBy(g => g.Key))
        {
            var reportId = group.Key;
            var buttonList = group.OrderBy(b => b.AbsoluteBit).ThenBy(b => b.Usage).ToList();
            var minByte = buttonList.Min(b => b.AbsoluteBit) / 8;
            var maxBit = buttonList.Max(b => b.AbsoluteBit);
            var spanBytes = maxBit / 8 - minByte + 1;
            if (spanBytes > 8)
            {
                AddWarning($"report {reportId}: buttons span {spanBytes} bytes (>8); skipped");
                continue;
            }

            var report = GetOrCreateReport(reportId, payloadBits);
            report.ButtonsOffset = minByte;
            report.ButtonsType = spanBytes switch
            {
                1 => "uint8",
                2 => "uint16le",
                3 => "uint24le",
                4 => "uint32le",
                _ => "uint64le",
            };
            foreach (var pending in buttonList)
            {
                var baseName = pending.Usage > 0 ? $"btn{pending.Usage}" : $"btn{pending.AbsoluteBit + 1}";
                var name = UniqueName(baseName, buttonNames);
                report.Buttons.Add(new ScanButton
                {
                    Name = name,
                    Bit = pending.AbsoluteBit - minByte * 8,
                    Usage = pending.Usage,
                });
            }
        }

        foreach (var report in _reports.OrderBy(r => r.Id))
            report.Axes.Sort((a, b) =>
            {
                var byOffset = a.Offset.CompareTo(b.Offset);
                return byOffset != 0 ? byOffset : (a.BitOffset ?? 0).CompareTo(b.BitOffset ?? 0);
            });
    }

    private void AddAxis(
        HidInputCap cap,
        int index,
        int usage,
        Dictionary<int, int> payloadBits,
        HashSet<string> axisNames)
    {
        var absoluteBit = cap.FirstBit + index * cap.ReportSize;
        if (cap.ReportSize is <= 0 or > 32)
        {
            AddWarning($"report {cap.ReportId}: usage 0x{usage:X2} has {cap.ReportSize}-bit size (>32); skipped");
            return;
        }

        var report = GetOrCreateReport(cap.ReportId, payloadBits);
        var baseName = AxisName(cap.UsagePage, usage);
        var name = UniqueName(baseName, axisNames);
        var signed = cap.LogicalMin < 0;
        var byteAligned = absoluteBit % 8 == 0 && cap.ReportSize is 8 or 16 or 32;
        if (byteAligned)
        {
            var type = (cap.ReportSize, signed) switch
            {
                (8, true) => "int8",
                (8, false) => "uint8",
                (16, true) => "int16le",
                (16, false) => "uint16le",
                (32, true) => "int32le",
                _ => "uint32le",
            };
            report.Axes.Add(new ScanAxis
            {
                Name = name,
                Type = type,
                Offset = absoluteBit / 8,
                Signed = signed,
                LogicalMin = cap.LogicalMin,
                LogicalMax = cap.LogicalMax,
                UsagePage = cap.UsagePage,
                Usage = usage,
            });
            return;
        }

        report.Axes.Add(new ScanAxis
        {
            Name = name,
            Type = "",
            Offset = absoluteBit / 8,
            BitOffset = absoluteBit % 8,
            Bits = cap.ReportSize,
            Signed = signed,
            LogicalMin = cap.LogicalMin,
            LogicalMax = cap.LogicalMax,
            UsagePage = cap.UsagePage,
            Usage = usage,
        });
    }

    private ScanReport GetOrCreateReport(int reportId, Dictionary<int, int> payloadBits)
    {
        if (_reportsById.TryGetValue(reportId, out var existing))
            return existing;

        var bytes = (payloadBits.TryGetValue(reportId, out var bits) ? bits : 0);
        var payloadLength = Math.Max(1, (bytes + 7) / 8);
        var report = new ScanReport
        {
            Id = reportId,
            PayloadLength = payloadLength,
            Length = payloadLength + (reportId == 0 ? 0 : 1),
        };
        _reportsById[reportId] = report;
        _reports.Add(report);
        return report;
    }

    private static string AxisName(int usagePage, int usage)
    {
        if (usagePage == 0x02)
        {
            return usage switch
            {
                0xB0 => "aileron",
                0xB1 => "aileron_trim",
                0xB2 => "anti_torque",
                0xB3 => "autopilot",
                0xB4 => "chaff",
                0xB5 => "collective",
                0xB6 => "dive_brake",
                0xB7 => "countermeasures",
                0xB8 => "elevator",
                0xB9 => "elevator_trim",
                0xBA => "rudder",
                0xBB => "throttle",
                0xBC => "comm",
                0xBD => "flare",
                0xBE => "landing_gear",
                0xBF => "toe_brake",
                0xC0 => "trigger",
                0xC1 => "weapons_arm",
                0xC2 => "weapons_select",
                0xC3 => "flaps",
                0xC4 => "accelerator",
                0xC5 => "brake",
                0xC6 => "clutch",
                0xC7 => "shifter",
                0xC8 => "steering",
                0xC9 => "turret_direction",
                0xCA => "barrel_elevation",
                0xCB => "dive_plane",
                0xCC => "ballast",
                0xCD => "crank",
                0xCE => "handlebars",
                0xCF => "front_brake",
                0xD0 => "rear_brake",
                _ => "sim" + usage.ToString("x2", CultureInfo.InvariantCulture),
            };
        }

        return usage switch
        {
            0x30 => "x",
            0x31 => "y",
            0x32 => "z",
            0x33 => "rx",
            0x34 => "ry",
            0x35 => "rz",
            0x36 => "slider",
            0x37 => "dial",
            0x38 => "wheel",
            0x39 => "hat",
            _ => "axis" + usage.ToString("x2", CultureInfo.InvariantCulture),
        };
    }

    private static string UniqueName(string baseName, HashSet<string> used)
    {
        if (used.Add(baseName))
            return baseName;
        for (var suffix = 2; ; suffix++)
        {
            var candidate = $"{baseName}_{suffix}";
            if (used.Add(candidate))
                return candidate;
        }
    }

    private void AddWarning(string message)
    {
        if (!_warnings.Contains(message))
            _warnings.Add(message);
    }
}
