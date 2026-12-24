using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HidShaper.Core.UsbIp;

namespace HidShaper.Core.Profiles;

public static partial class ProfileValidator
{
    internal static List<AxisRuleSpec> ParseRoleAxes(
        JsonElement? axes,
        IReadOnlyList<SourceRole> roles,
        DeviceDocument to,
        List<(string Where, string Message)> errors,
        IReadOnlyList<PinRule>? pins = null)
    {
        var rules = new List<AxisRuleSpec>();
        var toAxes = AxisNamesOf(to);
        if (toAxes.Count == 0)
        {
            if (!IsSameAxes(axes))
                errors.Add(("variables", $"target device '{to.Id}' has no axes to map"));
            return rules;
        }

        if (IsSameAxes(axes))
            return rules;

        return ParseAxisRules(axes, roles, to, roleMap: true, errors, pins ?? []);
    }

    internal static List<AxisRuleSpec> ParseAxes(JsonElement? axes, DeviceDocument from, DeviceDocument to, List<(string Where, string Message)> errors, IReadOnlyList<PinRule>? pins = null)
    {
        var roles = new List<SourceRole> { new("", new DeviceEntry(from.Id, from.Id + ".json", from, null), false) };
        var rules = new List<AxisRuleSpec>();
        var fromAxes = AxisNamesOf(from);
        var toAxes = AxisNamesOf(to);

        var isSame = axes is null || axes.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;
        if (!isSame && axes!.Value.ValueKind == JsonValueKind.String)
        {
            if (axes.Value.GetString() == "same")
                isSame = true;
            else
            {
                errors.Add(("variables", $"expected \"same\" or a mapping object, got \"{axes.Value.GetString()}\""));
                return rules;
            }
        }

        if (isSame)
        {
            foreach (var axis in toAxes)
            {
                if (!fromAxes.Contains(axis))
                {
                    errors.Add(("variables", $"target variable '{axis}' has no same-named source control"));
                    continue;
                }

                rules.Add(new AxisRuleSpec(axis, axis, 1.0, false));
            }

            return rules;
        }

        return ParseAxisRules(axes, roles, to, roleMap: false, errors, pins ?? []);
    }

    private static List<AxisRuleSpec> ParseAxisRules(
        JsonElement? axes,
        IReadOnlyList<SourceRole> roles,
        DeviceDocument to,
        bool roleMap,
        List<(string Where, string Message)> errors,
        IReadOnlyList<PinRule> pins)
    {
        var rules = new List<AxisRuleSpec>();
        var toAxes = AxisNamesOf(to);
        if (axes is null || axes.Value.ValueKind != JsonValueKind.Object)
        {
            errors.Add(("variables", "expected \"same\" or an object keyed by target axis name"));
            return rules;
        }

        var seen = new HashSet<string>();
        foreach (var prop in axes.Value.EnumerateObject())
        {
            var where = $"variables.{prop.Name}";
            if (!toAxes.Contains(prop.Name))
            {
                errors.Add((where, $"target device '{to.Id}' has no axis '{prop.Name}'"));
                continue;
            }

            if (!seen.Add(prop.Name))
            {
                errors.Add((where, "duplicate axis"));
                continue;
            }

            var fromValues = new List<string>();
            var scale = 1.0;
            var scaleSet = false;
            var invert = false;
            var axisMode = AxisMode.Absolute;
            var outputType = RuleValueType.Auto;
            var deadzone = 0.0;
            var exponent = 1.0;
            var rampMs = 0;
            var releaseTimeoutMs = 0;
            double? inputMin = null, inputMax = null, outputMin = null, outputMax = null;
            var offset = 0.0;
            Dictionary<string, double>? map = null;
            double? mapDefault = null;
            var maxRate = 0.0;
            var smoothingMs = 0;
            var decayMs = 0;
            var step = 0.0;
            var repeatMs = 0;
            var holdMs = 0;
            var operation = CombineOperation.Sum;

            void AddFrom(JsonElement value, string pw)
            {
                if (value.ValueKind == JsonValueKind.String)
                {
                    fromValues.Add(value.GetString() ?? "");
                    return;
                }

                if (value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in value.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String)
                            errors.Add((pw, "expected an array of source variable names"));
                        else
                            fromValues.Add(item.GetString() ?? "");
                    }

                    return;
                }

                errors.Add((pw, "expected a source variable name or an array of names"));
            }

            bool ReadRange(JsonProperty p, string pw, out double min, out double max)
            {
                min = 0;
                max = 0;
                if (p.Value.ValueKind != JsonValueKind.Array || p.Value.GetArrayLength() != 2 ||
                    p.Value[0].ValueKind != JsonValueKind.Number || p.Value[1].ValueKind != JsonValueKind.Number ||
                    !p.Value[0].TryGetDouble(out min) || !p.Value[1].TryGetDouble(out max) ||
                    double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max))
                {
                    errors.Add((pw, "expected [min, max] with two numbers"));
                    return false;
                }

                if (min == max)
                {
                    errors.Add((pw, "range min and max must differ"));
                    return false;
                }

                return true;
            }

            bool ReadNonNegativeInt(JsonProperty p, string pw, int maxValue, out int value)
            {
                value = 0;
                if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out value) || value < 0 || value > maxValue)
                {
                    errors.Add((pw, $"expected an integer 0..{maxValue}"));
                    return false;
                }

                return true;
            }

            if (prop.Value.ValueKind == JsonValueKind.String)
            {
                if (roleMap)
                    errors.Add((where, "expected a role:variable source name or an object"));
                else
                    fromValues.Add(prop.Value.GetString() ?? "");
            }
            else if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in prop.Value.EnumerateObject())
                {
                    var pw = $"{where}.{p.Name}";
                    switch (p.Name)
                    {
                        case "from":
                            AddFrom(p.Value, pw);
                            break;

                        case "scale":
                            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDouble(out scale) ||
                                scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale))
                                errors.Add((pw, "expected a positive number"));
                            else
                                scaleSet = true;
                            break;

                        case "inputRange":
                            if (ReadRange(p, pw, out var imin, out var imax))
                            {
                                inputMin = imin;
                                inputMax = imax;
                            }

                            break;

                        case "outputRange":
                            if (ReadRange(p, pw, out var omin, out var omax))
                            {
                                if (omin > omax)
                                    errors.Add((pw, "expected outputRange min <= max"));
                                outputMin = omin;
                                outputMax = omax;
                            }

                            break;

                        case "invert":
                            if (p.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                                errors.Add((pw, "expected true or false"));
                            else
                                invert = p.Value.GetBoolean();
                            break;

                        case "offset":
                            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDouble(out offset) ||
                                double.IsNaN(offset) || double.IsInfinity(offset))
                                errors.Add((pw, "expected a number"));
                            break;

                        case "mode":
                            if (p.Value.ValueKind != JsonValueKind.String || !TryParseAxisModeName(p.Value.GetString(), out axisMode))
                            {
                                errors.Add((pw, "expected absolute, delta, velocity, accumulate, follow, slew, spring, step, jog, combine or off"));
                            }
                            break;

                        case "op":
                            if (p.Value.ValueKind != JsonValueKind.String || !TryParseCombineOperation(p.Value.GetString(), out operation))
                                errors.Add((pw, "expected sum, difference, average, min or max"));
                            break;

                        case "type":
                            if (p.Value.ValueKind != JsonValueKind.String || !TryParseValueType(p.Value.GetString(), out outputType, allowAuto: true))
                                errors.Add((pw, "expected float, int, uint or bool"));
                            break;

                        case "deadzone":
                            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDouble(out deadzone) ||
                                deadzone < 0 || deadzone > 0.95 || double.IsNaN(deadzone) || double.IsInfinity(deadzone))
                                errors.Add((pw, "expected a number 0..0.95"));
                            break;

                        case "exponent":
                            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDouble(out exponent) ||
                                exponent <= 0 || exponent > 8 || double.IsNaN(exponent) || double.IsInfinity(exponent))
                                errors.Add((pw, "expected a number 0..8 (exclusive of 0)"));
                            break;

                        case "rampMs":
                            ReadNonNegativeInt(p, pw, 10000, out rampMs);
                            break;

                        case "releaseTimeoutMs":
                            ReadNonNegativeInt(p, pw, 60000, out releaseTimeoutMs);
                            break;

                        case "maxRate":
                            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDouble(out maxRate) ||
                                maxRate < 0 || double.IsNaN(maxRate) || double.IsInfinity(maxRate))
                                errors.Add((pw, "expected a non-negative number (units per second)"));
                            break;

                        case "smoothingMs":
                            ReadNonNegativeInt(p, pw, 10000, out smoothingMs);
                            break;

                        case "decayMs":
                        case "returnMs":
                            ReadNonNegativeInt(p, pw, 60000, out decayMs);
                            break;

                        case "step":
                            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDouble(out step) ||
                                step <= 0 || double.IsNaN(step) || double.IsInfinity(step))
                                errors.Add((pw, "expected a positive number"));
                            break;

                        case "repeatMs":
                            ReadNonNegativeInt(p, pw, 60000, out repeatMs);
                            break;

                        case "holdMs":
                            ReadNonNegativeInt(p, pw, 60000, out holdMs);
                            break;

                        case "map":
                            if (p.Value.ValueKind != JsonValueKind.Object)
                            {
                                errors.Add((pw, "expected an object mapping raw integer values to numbers"));
                                break;
                            }

                            map = new Dictionary<string, double>(StringComparer.Ordinal);
                            foreach (var entry in p.Value.EnumerateObject())
                            {
                                if (!int.TryParse(entry.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                                    errors.Add((pw, $"map key '{entry.Name}' must be an integer"));
                                else if (entry.Value.ValueKind != JsonValueKind.Number || !entry.Value.TryGetDouble(out var mapped) ||
                                         double.IsNaN(mapped) || double.IsInfinity(mapped))
                                    errors.Add((pw, $"map value for '{entry.Name}' must be a number"));
                                else
                                    map[entry.Name] = mapped;
                            }

                            break;

                        case "default":
                            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetDouble(out var def) ||
                                double.IsNaN(def) || double.IsInfinity(def))
                                errors.Add((pw, "expected a number"));
                            else
                                mapDefault = def;
                            break;

                        default:
                            errors.Add((pw, $"unknown property '{p.Name}'"));
                            break;
                    }
                }
            }
            else
            {
                errors.Add((where, "expected a source variable name or an object"));
                continue;
            }

            if (axisMode == AxisMode.Off)
                continue;

            if (fromValues.Count == 0)
            {
                errors.Add((where, roleMap
                    ? "expected a role:variable source name (e.g. \"mouse:x\")"
                    : "expected a source variable name"));
                continue;
            }

            if (fromValues.Count > 1 && axisMode != AxisMode.Combine)
            {
                errors.Add((where, "multiple source variables require mode 'combine'"));
                continue;
            }

            if (axisMode == AxisMode.Combine && fromValues.Count < 2)
            {
                errors.Add((where, "combine mode requires at least two source variables"));
                continue;
            }

            if (scaleSet && (inputMin is not null || outputMin is not null))
            {
                errors.Add((where, "use either 'scale' or 'inputRange'/'outputRange', not both"));
                continue;
            }

            if (outputMin is not null && inputMin is null)
            {
                errors.Add((where, "outputRange requires inputRange"));
                continue;
            }

            var resolved = new List<(SourceRole Role, string Name)>();
            var sourceOk = true;
            for (var fi = 0; fi < fromValues.Count; fi++)
            {
                var rawFrom = fromValues[fi];
                var fromName = rawFrom.StartsWith('@') ? rawFrom[1..] : rawFrom;
                SourceRole sourceRole;
                string variableName;
                if (roleMap)
                {
                    if (!TryResolveQualified(roles, fromName, out sourceRole, out variableName))
                    {
                        errors.Add((where, $"source '{rawFrom}' must be prefixed with '<role>:' matching a role in 'from'"));
                        sourceOk = false;
                        continue;
                    }
                }
                else
                {
                    sourceRole = roles[0];
                    variableName = fromName;
                }

                var isRawVariable = AxisNamesOf(sourceRole.Document).Contains(variableName);
                var isSourceButton = AllButtons(sourceRole.Document).ContainsKey(variableName);
                var isSourceKey = TryResolveKeySource(sourceRole.Document, variableName, out _);
                var isPin = pins.Any(p => p.Name == sourceRole.Prefix + variableName);
                if (!isRawVariable && !isSourceButton && !isSourceKey && !isPin)
                {
                    errors.Add((where, $"source device '{sourceRole.Entry.Id}'" +
                                        (sourceRole.Prefixed ? $" (role '{sourceRole.Role}')" : "") +
                                        $" has no variable '{variableName}' (or button/key/pin)"));
                    sourceOk = false;
                    continue;
                }

                resolved.Add((sourceRole, variableName));
                fromValues[fi] = sourceRole.Prefix + variableName;
            }

            if (!sourceOk)
                continue;

            if ((deadzone > 0 || exponent != 1.0) && inputMin is null)
            {
                errors.Add((where, "deadzone/exponent require inputRange"));
                continue;
            }

            var velocityMode = axisMode == AxisMode.Velocity;
            if (velocityMode && outputMin is null && !scaleSet)
            {
                errors.Add((where, "velocity mode requires 'scale' or 'inputRange'/'outputRange'"));
                continue;
            }

            if (!ValidateAxisModeShape(where, prop.Name, axisMode, scale, outputMin, outputMax, step, resolved, to, errors))
                continue;

            rules.Add(new AxisRuleSpec(
                prop.Name, fromValues[0], scale, invert, axisMode, deadzone, exponent,
                rampMs, releaseTimeoutMs, fromValues, inputMin, inputMax, outputMin, outputMax, offset, map,
                mapDefault, maxRate, smoothingMs, decayMs, step, repeatMs, holdMs, operation, outputType));
        }

        return rules;
    }

    internal static bool TryFindAxisField(DeviceDocument document, string axis, out ReportField? field)
    {
        foreach (var f in AllVariables(document))
        {
            if (f.FieldName == axis)
            {
                field = f;
                return true;
            }
        }

        field = null;
        return false;
    }

    private static bool ValidateAxisModeShape(
        string where,
        string targetAxis,
        AxisMode mode,
        double scale,
        double? outputMin,
        double? outputMax,
        double step,
        IReadOnlyList<(SourceRole Role, string Name)> sources,
        DeviceDocument target,
        List<(string Where, string Message)> errors)
    {
        if (!TryFindAxisField(target, targetAxis, out var targetField))
        {
            errors.Add((where, $"target device '{target.Id}' has no axis '{targetAxis}'"));
            return false;
        }

        var targetRelative = targetField!.Relative;
        var sourceFields = sources.Select(s => ProfileValidator.AllVariables(s.Role.Document).FirstOrDefault(f => f.FieldName == s.Name)).ToList();
        var anyRelative = sourceFields.Any(f => f?.Relative == true);

        switch (mode)
        {
            case AxisMode.Velocity:
                if (!targetRelative)
                {
                    errors.Add((where, $"velocity mode requires a relative target axis ('{targetAxis}.relative' must be true)"));
                    return false;
                }

                if (anyRelative)
                {
                    errors.Add((where, "velocity mode requires absolute source variables"));
                    return false;
                }

                break;

            case AxisMode.Follow:
            case AxisMode.Spring:
                if (targetRelative)
                {
                    errors.Add((where, $"{mode.ToString().ToLowerInvariant()} mode requires an absolute target axis"));
                    return false;
                }

                break;

            case AxisMode.Accumulate:
                if (targetRelative)
                {
                    errors.Add((where, "accumulate mode requires an absolute target axis"));
                    return false;
                }

                break;

            case AxisMode.Step:
                if (step <= 0)
                {
                    errors.Add((where, "step mode requires 'step' > 0"));
                    return false;
                }

                break;

            case AxisMode.Jog:
                if (targetRelative)
                {
                    errors.Add((where, "jog mode requires an absolute target axis"));
                    return false;
                }

                if (step <= 0)
                {
                    errors.Add((where, "jog mode requires 'step' > 0"));
                    return false;
                }

                break;

            case AxisMode.Delta:
                if (targetRelative && anyRelative)
                {
                    // relative -> relative is just a scaled delta; allowed
                }

                break;
        }

        return true;
    }

}
