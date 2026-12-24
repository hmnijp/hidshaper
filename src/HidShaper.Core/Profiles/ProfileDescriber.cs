using System.Globalization;

namespace HidShaper.Core.Profiles;

public sealed record ProfileSection(string Title, IReadOnlyList<string> Columns, IReadOnlyList<string[]> Rows);

public sealed record ProfileDescription(
    string SourceName,
    string SourceHid,
    string TargetName,
    string TargetHid,
    string ModeText,
    bool IsMonitor,
    IReadOnlyList<ProfileSection> Sections,
    IReadOnlyList<(string Name, string Value)> Options);

/// <summary>Shared human-readable description of a resolved profile (used by CLI and GUI).</summary>
public static class ProfileDescriber
{
    public static ProfileDescription Describe(ResolvedProfile profile)
    {
        var to = profile.To;
        var sections = new List<ProfileSection>();
        AddSection(sections, "Buttons",
            ["Source", "Target", "Target HID", "Mode / Long press"],
            profile.ButtonRules.Select(rule =>
            {
                var mode = rule.Mode.ToString().ToLowerInvariant();
                if (rule.LongPressKeyId)
                    mode += ", longPress=keyId";
                else if (rule.LongPressTo is not null)
                    mode += $", longPress={rule.LongPressTo}";
                return new[] { rule.From ?? rule.Name, rule.To, TargetCode(to, rule.To), mode };
            }));

        AddSection(sections, "Variables",
            ["Source", "Target", "Mode / Transform", "Invert", "Output"],
            profile.Axes.Select(rule => new[]
            {
                rule.From,
                rule.To,
                TransformText(rule),
                rule.Invert ? "yes" : "no",
                rule.HasOutputRange
                    ? $"{FormatNumber(rule.OutputMin ?? 0)}..{FormatNumber(rule.OutputMax ?? 0)}"
                    : "-",
            }));

        AddSection(sections, "Pins",
            ["Pin", "From", "Type", "Transform"],
            profile.Pins.Select(pin => new[]
            {
                pin.Name,
                pin.From,
                pin.Type.ToString().ToLowerInvariant(),
                PinText(pin),
            }));

        AddSection(sections, "Long press",
            ["Rule", "Target", "Long press", "Threshold"],
            profile.ButtonRules.Where(r => r.HasLongPress).Select(rule => new[]
            {
                rule.Name,
                rule.To,
                rule.LongPressKeyId ? "keyId" : rule.LongPressTo ?? "-",
                rule.LongPressMs is { } ms
                    ? $"{ms.ToString(CultureInfo.InvariantCulture)} ms"
                    : $"default ({profile.Timing.LongPressMs.ToString(CultureInfo.InvariantCulture)} ms)",
            }));

        AddSection(sections, "Features",
            ["Source feature", "Target feature", "Fields"],
            profile.Features.Select(kv => new[]
            {
                kv.Key,
                kv.Value,
                FeatureFields(profile.From, kv.Key),
            }));

        AddSection(sections, "Outputs",
            ["Source output", "Target output", "Transform"],
            profile.Outputs.Select(rule => new[]
            {
                rule.To,
                rule.From,
                TransformText(rule.Transform),
            }));

        return new ProfileDescription(
            SourceName(profile.From),
            SourceHid(profile.From),
            to is null ? "(none - monitor only)" : DeviceName(to),
            to is null ? "no USB/IP target" : DeviceHid(to),
            profile.Mode.ToString().ToLowerInvariant(),
            profile.Mode == BridgeMode.Monitor,
            sections,
            Options(profile));
    }

    private static void AddSection(List<ProfileSection> sections, string title, string[] columns, IEnumerable<string[]> rows)
    {
        var list = rows.ToList();
        if (list.Count == 0)
            list.Add(columns.Select(_ => "(none)").ToArray());
        sections.Add(new ProfileSection(title, columns, list));
    }

    private static string SourceName(DeviceDocument d) => string.IsNullOrWhiteSpace(d.Label) ? d.Id : $"{d.Label} ({d.Id})";

    private static string DeviceName(DeviceDocument d) => string.IsNullOrWhiteSpace(d.Label) ? d.Id : $"{d.Label} ({d.Id})";

    private static string SourceHid(DeviceDocument d) => d.Source is { } rd ? SourceText(rd) : DeviceHid(d);

    private static string DeviceHid(DeviceDocument d)
    {
        if (d.Target is { } pr)
            return $"USB/IP {pr.Vid.ToUpperInvariant()}:{pr.Pid.ToUpperInvariant()}";
        return d.Source is { } rd ? SourceText(rd) : "-";
    }

    private static string SourceText(SourceBlock rd)
    {
        var parts = new List<string> { rd.Transport.ToLowerInvariant() };
        if (rd.Vid is not null || rd.Pid is not null)
            parts.Add($"{rd.Vid?.ToUpperInvariant() ?? "----"}:{rd.Pid?.ToUpperInvariant() ?? "----"}");
        if (rd.UsagePage is not null || rd.Usage is not null)
            parts.Add($"{rd.UsagePage?.ToUpperInvariant() ?? "----"}/{rd.Usage?.ToUpperInvariant() ?? "----"}");
        if (rd.Interface is { } itf)
            parts.Add($"iface {itf.ToString(CultureInfo.InvariantCulture)}");
        return string.Join(" ", parts);
    }

    private static string TargetCode(DeviceDocument? to, string target)
    {
        if (to is null)
            return "-";
        if (ProfileValidator.AllButtons(to).TryGetValue(target, out var bit))
            return $"button bit {bit.ToString(CultureInfo.InvariantCulture)}";
        if (ProfileValidator.KeyUsagesOf(to).TryGetValue(target, out var usage))
            return $"key usage {usage.ToString(CultureInfo.InvariantCulture)}";
        if ((to.KeyCodes ?? []).TryGetValue(target, out var code))
            return $"key code {code.ToString(CultureInfo.InvariantCulture)}";
        return "-";
    }

    private static string TransformText(AxisRule rule)
    {
        var parts = new List<string>();
        if (rule.Mode != AxisMode.Absolute)
            parts.Add(rule.Mode.ToString().ToLowerInvariant());
        if (rule.HasOutputRange)
        {
            parts.Add($"{FormatNumber(rule.InputMin ?? 0)}..{FormatNumber(rule.InputMax ?? 0)} -> " +
                      $"{FormatNumber(rule.OutputMin ?? 0)}..{FormatNumber(rule.OutputMax ?? 0)}");
        }
        else if (rule.Scale != 1.0)
        {
            parts.Add($"x{FormatNumber(rule.Scale)}");
        }

        if (rule.Deadzone > 0)
            parts.Add($"dz {FormatNumber(rule.Deadzone)}");
        if (Math.Abs(rule.Exponent - 1.0) > 1e-9)
            parts.Add($"exp {FormatNumber(rule.Exponent)}");
        if (rule.RampMs > 0)
            parts.Add($"ramp {rule.RampMs} ms");
        if (rule.Step > 0)
            parts.Add($"step {FormatNumber(rule.Step)}");
        if (rule.Sources.Count > 1)
            parts.Add($"sources [{string.Join(", ", rule.Sources)}]");
        return parts.Count == 0 ? "1:1" : string.Join(", ", parts);
    }

    private static string PinText(PinRule pin)
    {
        if (pin.HasCondition)
        {
            var parts = new List<string>();
            if (pin.In is { } inValues)
                parts.Add($"in [{string.Join(", ", inValues.Select(FormatNumber))}]");
            if (pin.Min is { } min)
                parts.Add($">= {FormatNumber(min)}");
            if (pin.Max is { } max)
                parts.Add($"<= {FormatNumber(max)}");
            return string.Join(" ", parts);
        }

        var transform = pin.Transform;
        var text = transform.HasOutputRange
            ? $"{FormatNumber(transform.InputMin ?? 0)}..{FormatNumber(transform.InputMax ?? 0)} -> " +
              $"{FormatNumber(transform.OutputMin ?? 0)}..{FormatNumber(transform.OutputMax ?? 0)}"
            : transform.Scale != 1.0 ? $"x{FormatNumber(transform.Scale)}" : "1:1";
        if (transform.Map is { Count: > 0 })
            text = $"map {transform.Map.Count} values, {text}";
        return text;
    }

    private static string FeatureFields(DeviceDocument source, string featureName)
    {
        if (!(source.Features?.Set ?? []).TryGetValue(featureName, out var def))
            return "-";
        return string.Join(", ", (def.Fields ?? []).Select(f =>
            f.Type is null ? f.Name : $"{f.Name}:{f.Type}" +
            (f.Range is { Length: 2 } r ? $" {r[0]}..{r[1]}" : "")));
    }

    private static IReadOnlyList<(string Name, string Value)> Options(ResolvedProfile profile)
    {
        var timing = profile.Timing;
        var options = new List<(string, string)>
        {
            ("bind", profile.Bind),
            ("port", profile.Port.ToString(CultureInfo.InvariantCulture)),
            ("reportIntervalMs", timing.ReportIntervalMs.ToString(CultureInfo.InvariantCulture)),
            ("longPressMs", timing.LongPressMs.ToString(CultureInfo.InvariantCulture)),
            ("shortPulseMs", timing.ShortPulseMs.ToString(CultureInfo.InvariantCulture)),
        };
        if (timing.RelativeDecayMs > 0)
            options.Add(("relativeDecayMs", timing.RelativeDecayMs.ToString(CultureInfo.InvariantCulture)));
        return options;
    }

    private static string FormatNumber(double value)
    {
        var rounded = Math.Round(value);
        return Math.Abs(value - rounded) < 1e-9
            ? ((long)rounded).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
