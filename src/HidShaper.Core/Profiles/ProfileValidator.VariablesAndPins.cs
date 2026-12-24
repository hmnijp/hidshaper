using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HidShaper.Core.UsbIp;

namespace HidShaper.Core.Profiles;

public static partial class ProfileValidator
{
    private static bool TryParseAxisModeName(string? name, out AxisMode mode)
    {
        switch (name)
        {
            case "absolute": mode = AxisMode.Absolute; return true;
            case "delta": mode = AxisMode.Delta; return true;
            case "velocity": mode = AxisMode.Velocity; return true;
            case "accumulate": mode = AxisMode.Accumulate; return true;
            case "follow" or "slew": mode = AxisMode.Follow; return true;
            case "spring" or "self-centering": mode = AxisMode.Spring; return true;
            case "step": mode = AxisMode.Step; return true;
            case "jog": mode = AxisMode.Jog; return true;
            case "combine": mode = AxisMode.Combine; return true;
            case "off": mode = AxisMode.Off; return true;
            default: mode = AxisMode.Absolute; return false;
        }
    }

    internal static bool TryParseValueType(string? name, out RuleValueType type, bool allowAuto = false)
    {
        switch (name)
        {
            case "float":
            case "double":
                type = RuleValueType.Float;
                return true;
            case "int":
            case "s32":
                type = RuleValueType.Int;
                return true;
            case "uint":
            case "u32":
                type = RuleValueType.UInt;
                return true;
            case "bool":
            case "bit":
                type = RuleValueType.Bool;
                return true;
            case "auto" when allowAuto:
                type = RuleValueType.Auto;
                return true;
            default:
                type = RuleValueType.Auto;
                return false;
        }
    }

    private static bool TryParseCombineOperation(string? name, out CombineOperation operation)
    {
        switch (name)
        {
            case "sum": operation = CombineOperation.Sum; return true;
            case "difference" or "diff" or "subtract": operation = CombineOperation.Difference; return true;
            case "average" or "avg": operation = CombineOperation.Average; return true;
            case "min": operation = CombineOperation.Min; return true;
            case "max": operation = CombineOperation.Max; return true;
            default: operation = CombineOperation.Sum; return false;
        }
    }

    internal static double AxisFieldRangeMax(DeviceDocument document, ReportField? field)
    {
        if (field is null)
            return 1;
        if (field.IsBitField)
        {
            var bits = field.Bits ?? 1;
            if (bits >= 31)
                return 2_000_000_000;
            return field.Signed ? (1 << (bits - 1)) - 1 : (1 << bits) - 1;
        }

        if (TryReportType(field.Type, out var size, out var signed))
        {
            if (signed)
                return size switch { 1 => 127, 2 => 32767, _ => 2_000_000_000 };
            return size switch { 1 => 255, 2 => 65535, _ => 2_000_000_000 };
        }

        return 1;
    }

    /// <summary>
    /// Parses the mapping "pins" block: named intermediate controls computed from raw source
    /// variables. Pins cannot reference other pins; names live in the source role namespace.
    /// </summary>
    internal static List<PinRule> ParsePins(
        MappingDocument m,
        IReadOnlyList<SourceRole> roles,
        bool roleMap,
        List<(string Where, string Message)> errors)
    {
        var pins = new List<PinRule>();
        if (m.Pins is not { Count: > 0 } definitions || roles.Count == 0)
            return pins;

        var qualifiedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, def) in definitions)
        {
            var where = $"pins.{key}";
            var ok = true;
            void PinErr(string suffix, string message)
            {
                errors.Add((suffix.Length == 0 ? where : $"{where}.{suffix}", message));
                ok = false;
            }

            SourceRole pinRole;
            string pinLocal;
            if (roleMap)
            {
                if (!TryResolveQualified(roles, key, out pinRole!, out pinLocal))
                {
                    PinErr("", $"multi-source pin '{key}' must be prefixed with '<role>:' matching a role in 'from'");
                    continue;
                }
            }
            else
            {
                pinRole = roles[0];
                pinLocal = key;
            }

            if (!ButtonPattern.IsMatch(pinLocal))
            {
                PinErr("", $"pin name '{pinLocal}' must match {ButtonPattern}");
                continue;
            }

            var qualifiedPin = pinRole.Prefix + pinLocal;
            if (!qualifiedNames.Add(qualifiedPin))
            {
                PinErr("", $"duplicate pin '{qualifiedPin}'");
                continue;
            }

            if (AxisNamesOf(pinRole.Document).Contains(pinLocal))
            {
                PinErr("", $"pin name '{key}' collides with source variable '{pinLocal}'");
                continue;
            }

            if (AllButtons(pinRole.Document).ContainsKey(pinLocal))
            {
                PinErr("", $"pin name '{key}' collides with source button '{pinLocal}'");
                continue;
            }

            if (string.IsNullOrWhiteSpace(def.From))
            {
                PinErr("from", "expected a raw source variable or button");
                continue;
            }

            var fromName = def.From.StartsWith('@') ? def.From[1..] : def.From;
            SourceRole fromRole;
            string rawName;
            if (roleMap)
            {
                if (!TryResolveQualified(roles, fromName, out fromRole!, out rawName))
                {
                    PinErr("from", $"pin source '{def.From}' must be prefixed with '<role>:' matching a role in 'from'");
                    continue;
                }
            }
            else
            {
                fromRole = roles[0];
                rawName = fromName;
            }

            var isSourceVariable = AxisNamesOf(fromRole.Document).Contains(rawName);
            var isSourceButton = AllButtons(fromRole.Document).ContainsKey(rawName);
            var isSourceKey = TryResolveKeySource(fromRole.Document, rawName, out _);
            if (!isSourceVariable && !isSourceButton && !isSourceKey)
            {
                PinErr("from", $"source device '{fromRole.Entry.Id}'" +
                               (fromRole.Prefixed ? $" (role '{fromRole.Role}')" : "") +
                               $" has no raw variable '{rawName}' (or source button/key)");
                continue;
            }

            ReportField? sourceField = null;
            if (isSourceVariable)
            {
                TryFindAxisField(fromRole.Document, rawName, out sourceField);
                if (sourceField is { Relative: true })
                {
                    PinErr("from", $"pins require an absolute source variable ('{rawName}' is relative)");
                    continue;
                }
            }

            var explicitType = (RuleValueType?)null;
            if (def.Type is not null)
            {
                if (!TryParseValueType(def.Type, out var parsedType, allowAuto: true) || parsedType == RuleValueType.Auto)
                    PinErr("type", "expected float, int, uint or bool");
                else
                    explicitType = parsedType;
            }

            var scale = 1.0;
            var scaleSet = def.Scale is not null;
            if (def.Scale is { } declaredScale)
            {
                if (declaredScale <= 0 || double.IsNaN(declaredScale) || double.IsInfinity(declaredScale))
                    PinErr("scale", "expected a positive number");
                else
                    scale = declaredScale;
            }

            var hasInputRange = false;
            var hasOutputRange = false;
            double inMin = 0, inMax = 0, outMin = 0, outMax = 0;
            bool ReadPinRange(double[]? values, string suffix, out double min, out double max)
            {
                min = 0;
                max = 0;
                if (values is null || values.Length != 2 ||
                    double.IsNaN(values[0]) || double.IsNaN(values[1]) ||
                    double.IsInfinity(values[0]) || double.IsInfinity(values[1]))
                {
                    PinErr(suffix, "expected [min, max] with two numbers");
                    return false;
                }

                min = values[0];
                max = values[1];
                if (min == max)
                {
                    PinErr(suffix, "range min and max must differ");
                    return false;
                }

                return true;
            }

            if (def.InputRange is not null && ReadPinRange(def.InputRange, "inputRange", out inMin, out inMax))
                hasInputRange = true;
            if (def.OutputRange is not null && ReadPinRange(def.OutputRange, "outputRange", out outMin, out outMax))
            {
                hasOutputRange = true;
                if (outMin > outMax)
                    PinErr("outputRange", "expected outputRange min <= max");
            }

            var offset = def.Offset;
            if (double.IsNaN(offset) || double.IsInfinity(offset))
                PinErr("offset", "expected a finite number");

            var deadzone = def.Deadzone ?? 0;
            if (deadzone is < 0 or > 0.95 || double.IsNaN(deadzone))
                PinErr("deadzone", "expected a number 0..0.95");

            var exponent = def.Exponent ?? 1;
            if (exponent <= 0 || exponent > 8 || double.IsNaN(exponent) || double.IsInfinity(exponent))
                PinErr("exponent", "expected a number 0..8 (exclusive of 0)");

            Dictionary<string, double>? map = null;
            if (def.Map is not null)
            {
                map = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var (rawKey, mapped) in def.Map)
                {
                    if (!int.TryParse(rawKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                        PinErr("map", $"map key '{rawKey}' must be an integer");
                    else if (double.IsNaN(mapped) || double.IsInfinity(mapped))
                        PinErr("map", $"map value for '{rawKey}' must be a finite number");
                    else
                        map[rawKey] = mapped;
                }

                if (def.Default is { } mapDefaultValue && (double.IsNaN(mapDefaultValue) || double.IsInfinity(mapDefaultValue)))
                    PinErr("default", "expected a finite number");
            }
            else if (def.Default is not null)
            {
                PinErr("default", "'default' requires 'map'");
            }

            if (def.In is { } inValues)
            {
                if (inValues.Length == 0)
                    PinErr("in", "expected at least one value");
                if (inValues.Any(v => double.IsNaN(v) || double.IsInfinity(v)))
                    PinErr("in", "expected finite numbers");
            }

            if (def.Min is { } minValue && (double.IsNaN(minValue) || double.IsInfinity(minValue)))
                PinErr("min", "expected a finite number");
            if (def.Max is { } maxValue && (double.IsNaN(maxValue) || double.IsInfinity(maxValue)))
                PinErr("max", "expected a finite number");
            if (def.Min is { } minBound && def.Max is { } maxBound && minBound > maxBound)
                PinErr("min", $"'min' ({minBound}) must not exceed 'max' ({maxBound})");

            var hasCondition = def.In is not null || def.Min is not null || def.Max is not null;
            if (scaleSet && (def.InputRange is not null || def.OutputRange is not null))
                PinErr("scale", "use either 'scale' or 'inputRange'/'outputRange', not both");
            if (def.OutputRange is not null && def.InputRange is null)
                PinErr("outputRange", "outputRange requires inputRange");
            if ((deadzone > 0 || Math.Abs(exponent - 1.0) > 1e-9) && !hasInputRange)
                PinErr("deadzone", "deadzone/exponent require inputRange");

            var hasNumericModifiers = scaleSet || def.InputRange is not null || def.OutputRange is not null ||
                                      def.Offset != 0 || def.Invert || deadzone > 0 ||
                                      Math.Abs(exponent - 1.0) > 1e-9 || def.Map is not null || def.Default is not null;
            if (hasCondition && hasNumericModifiers)
                PinErr("", "conditions ('in'/'min'/'max') cannot be combined with numeric modifiers; declare a separate numeric pin");

            if (!ok)
                continue;

            var type = explicitType ?? (hasCondition ? RuleValueType.Bool : RuleValueType.Float);
            var qualifiedFrom = fromRole.Prefix + rawName;
            var rawRangeMax = isSourceButton || isSourceKey ? 1.0 : AxisFieldRangeMax(fromRole.Document, sourceField);
            var rangeMax = 1.0;
            if (!hasCondition)
            {
                if (hasOutputRange)
                {
                    rangeMax = Math.Max(Math.Abs(outMin), Math.Abs(outMax));
                }
                else if (map is not null)
                {
                    var maxMap = map.Values.Select(Math.Abs).DefaultIfEmpty(0).Max();
                    if (def.Default is { } mapDefaultMag)
                        maxMap = Math.Max(maxMap, Math.Abs(mapDefaultMag));
                    rangeMax = Math.Max(1e-9, maxMap * scale);
                }
                else if (hasInputRange)
                {
                    rangeMax = Math.Max(1e-9, Math.Max(Math.Abs(inMin), Math.Abs(inMax)) * scale);
                }
                else
                {
                    rangeMax = Math.Max(1e-9, rawRangeMax * scale);
                }
            }

            var transform = new AxisRule
            {
                From = qualifiedFrom,
                To = qualifiedPin,
                Scale = scale,
                Invert = def.Invert,
                Mode = AxisMode.Absolute,
                Sources = [qualifiedFrom],
                InputMin = hasInputRange ? inMin : null,
                InputMax = hasInputRange ? inMax : null,
                OutputMin = hasOutputRange ? outMin : null,
                OutputMax = hasOutputRange ? outMax : null,
                Offset = offset,
                Map = map,
                MapDefault = def.Default,
                Deadzone = deadzone,
                Exponent = exponent,
            };

            pins.Add(new PinRule
            {
                Name = qualifiedPin,
                From = qualifiedFrom,
                Type = type,
                Transform = transform,
                In = def.In,
                Min = def.Min,
                Max = def.Max,
                RawRangeMax = rawRangeMax,
                RangeMax = rangeMax,
            });
        }

        return pins;
    }

}
