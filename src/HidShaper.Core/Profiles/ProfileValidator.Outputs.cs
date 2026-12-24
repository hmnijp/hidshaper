using System.Globalization;

namespace HidShaper.Core.Profiles;

public static partial class ProfileValidator
{
    /// <summary>Named variables of "output" reports (host -> device), keyed by variable name.</summary>
    public static Dictionary<string, (ReportDefinition Report, ReportField Field)> OutputVariablesOf(DeviceDocument document)
    {
        var result = new Dictionary<string, (ReportDefinition, ReportField)>(StringComparer.Ordinal);
        foreach (var rep in document.Reports ?? [])
        {
            if ((rep.Kind ?? "variables") != "output")
                continue;
            foreach (var field in VariablesOf(rep))
                result[field.FieldName] = (rep, field);
        }

        return result;
    }

    /// <summary>
    /// Parses the mapping "outputs" block: key = source device output variable,
    /// from = target device output variable (data written by the host).
    /// </summary>
    internal static List<OutputRule> ParseOutputs(
        MappingDocument m,
        DeviceDocument from,
        DeviceDocument to,
        bool roleMap,
        List<(string Where, string Message)> errors)
    {
        var rules = new List<OutputRule>();
        if (m.Outputs is not { Count: > 0 } definitions)
            return rules;
        if (roleMap)
        {
            errors.Add(("outputs", "multi-source profiles do not support outputs"));
            return rules;
        }

        var sourceVars = OutputVariablesOf(from);
        var targetVars = OutputVariablesOf(to);
        foreach (var (toName, def) in definitions)
        {
            var where = $"outputs.{toName}";
            if (!sourceVars.ContainsKey(toName))
            {
                errors.Add((where, $"source device '{from.Id}' has no output variable '{toName}'"));
                continue;
            }

            var fromName = def.From?.StartsWith('@') == true ? def.From[1..] : def.From;
            if (string.IsNullOrWhiteSpace(fromName))
            {
                errors.Add(($"{where}.from", "expected a target output variable name"));
                continue;
            }

            if (!targetVars.ContainsKey(fromName))
            {
                errors.Add(($"{where}.from", $"target device '{to.Id}' has no output variable '{fromName}'"));
                continue;
            }

            var scale = 1.0;
            var scaleSet = def.Scale is not null;
            if (def.Scale is { } declaredScale && (declaredScale <= 0 || double.IsNaN(declaredScale) || double.IsInfinity(declaredScale)))
                errors.Add(($"{where}.scale", "expected a positive number"));
            else if (def.Scale is { } okScale)
                scale = okScale;

            double? inMin = null, inMax = null, outMin = null, outMax = null;
            if (def.InputRange is { } inputRange)
            {
                if (!TryReadOutputRange(inputRange, out var min, out var max))
                    errors.Add(($"{where}.inputRange", "expected [min, max] with two different numbers"));
                else
                {
                    inMin = min;
                    inMax = max;
                }
            }

            if (def.OutputRange is { } outputRange)
            {
                if (!TryReadOutputRange(outputRange, out var min, out var max))
                    errors.Add(($"{where}.outputRange", "expected [min, max] with two different numbers"));
                else if (min > max)
                    errors.Add(($"{where}.outputRange", "expected outputRange min <= max"));
                else
                {
                    outMin = min;
                    outMax = max;
                }
            }

            if (scaleSet && (def.InputRange is not null || def.OutputRange is not null))
                errors.Add((where, "use either 'scale' or 'inputRange'/'outputRange', not both"));
            if (def.OutputRange is not null && def.InputRange is null)
                errors.Add((where, "outputRange requires inputRange"));
            if (double.IsNaN(def.Offset) || double.IsInfinity(def.Offset))
                errors.Add(($"{where}.offset", "expected a finite number"));

            Dictionary<string, double>? map = null;
            if (def.Map is not null)
            {
                map = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var (key, value) in def.Map)
                {
                    if (!int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                        errors.Add(($"{where}.map", $"map key '{key}' must be an integer"));
                    else if (double.IsNaN(value) || double.IsInfinity(value))
                        errors.Add(($"{where}.map", $"map value for '{key}' must be a finite number"));
                    else
                        map[key] = value;
                }
            }

            var transform = new AxisRule
            {
                To = toName,
                From = fromName,
                Scale = scale,
                Invert = def.Invert,
                Mode = AxisMode.Absolute,
                Sources = [fromName],
                InputMin = inMin,
                InputMax = inMax,
                OutputMin = outMin,
                OutputMax = outMax,
                Offset = def.Offset,
                Map = map,
                MapDefault = def.Default,
            };
            rules.Add(new OutputRule { To = toName, From = fromName, Transform = transform });
        }

        return rules;
    }

    private static bool TryReadOutputRange(double[] range, out double min, out double max)
    {
        min = 0;
        max = 0;
        if (range.Length != 2 || double.IsNaN(range[0]) || double.IsNaN(range[1]) ||
            double.IsInfinity(range[0]) || double.IsInfinity(range[1]) || range[0] == range[1])
            return false;
        min = range[0];
        max = range[1];
        return true;
    }
}
