using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HidShaper.Core.Profiles;

internal sealed class RawProfileDocuments
{
    public required JsonObject Mapping { get; init; }
    public required IReadOnlyList<SourceRole> Roles { get; init; }
    public required Dictionary<string, JsonObject> SourceByRole { get; init; }
    public JsonObject? Target { get; init; }

    public static RawProfileDocuments Create(ProfileCatalog catalog, MappingEntry entry, IReadOnlyList<SourceRole> roles, DeviceEntry? toEntry)
    {
        var sourceByRole = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var role in roles)
            sourceByRole[role.Role] = role.Entry.Raw ?? ProfileSettings.RawOf(role.Document);

        return new RawProfileDocuments
        {
            Mapping = entry.Raw ?? ProfileSettings.RawOf(entry.Document),
            Roles = roles,
            SourceByRole = sourceByRole,
            Target = toEntry is null ? null : toEntry.Raw ?? ProfileSettings.RawOf(toEntry.Document),
        };
    }
}

internal static class ProfileSettings
{
    public const string OutputBindingPrefix = "output:";

    public static bool TryParseOutputBinding(string? binding, out string variable)
    {
        variable = "";
        if (binding is null || !binding.StartsWith(OutputBindingPrefix, StringComparison.Ordinal))
            return false;
        variable = binding[OutputBindingPrefix.Length..];
        return variable.Length > 0;
    }

    public static JsonObject RawOf(DeviceDocument document) =>
        JsonSerializer.SerializeToNode(document, ProfileLoader.RawJsonOptions) as JsonObject ?? new JsonObject();

    public static JsonObject RawOf(MappingDocument document) =>
        JsonSerializer.SerializeToNode(document, ProfileLoader.RawJsonOptions) as JsonObject ?? new JsonObject();

    public static bool TryResolveScope(
        RawProfileDocuments docs,
        string target,
        out JsonObject document,
        out string path,
        out string error)
    {
        document = docs.Mapping;
        path = target;
        error = "";

        if (target.StartsWith("mapping:", StringComparison.Ordinal))
        {
            path = target["mapping:".Length..];
        }
        else if (target.StartsWith("to:", StringComparison.Ordinal))
        {
            if (docs.Target is null)
            {
                error = $"target '{target}' requires a target device ('to')";
                return false;
            }

            document = docs.Target;
            path = target["to:".Length..];
        }
        else if (target.StartsWith("from.", StringComparison.Ordinal))
        {
            var separator = target.IndexOf(':');
            if (separator < 0)
            {
                error = $"target '{target}': expected 'from.<role>:<path>'";
                return false;
            }

            var role = target["from.".Length..separator];
            if (!docs.SourceByRole.TryGetValue(role, out var source))
            {
                error = $"target '{target}': source role '{role}' not found";
                return false;
            }

            document = source;
            path = target[(separator + 1)..];
        }
        else if (target.StartsWith("from:", StringComparison.Ordinal))
        {
            if (!docs.SourceByRole.TryGetValue(docs.Roles[0].Role, out var source))
            {
                error = $"target '{target}': source role not found";
                return false;
            }

            document = source;
            path = target["from:".Length..];
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            error = $"target '{target}' has an empty JSON path";
            return false;
        }

        return true;
    }

    public static bool TryGetDefaultUiValue(
        RawProfileDocuments docs,
        MappingSettingDefinition setting,
        out JsonElement value,
        out string error)
    {
        value = default;
        error = "";

        if (setting.Binding is not null)
        {
            if (!TryParseOutputBinding(setting.Binding, out _))
            {
                error = $"setting '{setting.Id}': unknown binding '{setting.Binding}'";
                return false;
            }

            if (setting.Type == "checkbox")
                value = JsonSerializer.SerializeToElement(false);
            else
                value = JsonSerializer.SerializeToElement(setting.Min ?? 0);
            return true;
        }

        if (setting.Targets.Length == 0)
        {
            error = $"setting '{setting.Id}' declares neither 'targets' nor 'binding'";
            return false;
        }

        var target = setting.Targets[0];
        if (!TryResolveScope(docs, target, out _, out var path, out error))
        {
            error = $"setting '{setting.Id}': {error}";
            return false;
        }

        var root = documentFor(docs, target);
        if (!JsonPath.TryResolve(root, path, out var node, out var pathError))
        {
            error = $"setting '{setting.Id}', target '{target}': {pathError}";
            return false;
        }

        if (setting.Type == "checkbox")
        {
            if (!TryReadBoolLike(node, out var rawOn, out error))
            {
                error = $"setting '{setting.Id}', target '{target}': {error}";
                return false;
            }

            var checkedValue = setting.Inverted ? !rawOn : rawOn;
            value = JsonSerializer.SerializeToElement(checkedValue);
            return true;
        }

        if (setting.Symmetric)
        {
            if (node is not JsonArray range || range.Count != 2 || !TryReadNumber(range[1], out var max))
            {
                error = $"setting '{setting.Id}', target '{target}': expected a two-element numeric array";
                return false;
            }

            value = JsonSerializer.SerializeToElement(Math.Abs(max) / setting.Scale);
            return true;
        }

        if (!TryReadNumber(node, out var number))
        {
            error = $"setting '{setting.Id}', target '{target}': expected a number";
            return false;
        }

        var ui = number / setting.Scale;
        value = JsonSerializer.SerializeToElement(ui);
        return true;
    }

    public static bool TryConvertUiValue(
        MappingSettingDefinition setting,
        JsonElement uiValue,
        JsonNode? originalTargetNode,
        out JsonNode? targetValue,
        out string error)
    {
        targetValue = null;
        error = "";
        if (setting.Type == "checkbox")
        {
            if (uiValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                error = $"setting '{setting.Id}': expected a boolean value";
                return false;
            }

            var ui = uiValue.GetBoolean();
            var rawOn = setting.Inverted ? !ui : ui;
            if (originalTargetNode is JsonValue original && original.TryGetValue<bool>(out _))
                targetValue = JsonValue.Create(rawOn);
            else
                targetValue = JsonValue.Create(rawOn ? 1L : 0L);
            return true;
        }

        if (uiValue.ValueKind != JsonValueKind.Number || !uiValue.TryGetDouble(out var uiNumber) ||
            double.IsNaN(uiNumber) || double.IsInfinity(uiNumber))
        {
            error = $"setting '{setting.Id}': expected a number";
            return false;
        }

        var raw = uiNumber * setting.Scale;
        var integerRange = originalTargetNode is JsonArray originalRange && originalRange.Count == 2 &&
                           originalRange.All(item => item is JsonValue value && TryIsInteger(value));
        if (setting.Symmetric)
        {
            targetValue = integerRange
                ? new JsonArray(JsonValue.Create(-(long)Math.Round(raw, MidpointRounding.AwayFromZero)),
                    JsonValue.Create((long)Math.Round(raw, MidpointRounding.AwayFromZero)))
                : new JsonArray(JsonValue.Create(-raw), JsonValue.Create(raw));
            return true;
        }

        if (originalTargetNode is JsonValue originalNumber && TryIsInteger(originalNumber))
            targetValue = JsonValue.Create((long)Math.Round(raw, MidpointRounding.AwayFromZero));
        else
            targetValue = JsonValue.Create(raw);
        return true;
    }

    public static bool TryReadNumber(JsonNode? node, out double number)
    {
        number = 0;
        if (node is not JsonValue value)
            return false;
        if (value.TryGetValue<double>(out number))
            return !double.IsNaN(number) && !double.IsInfinity(number);
        if (value.TryGetValue<long>(out var integer))
        {
            number = integer;
            return true;
        }

        if (value.TryGetValue<int>(out var smallInteger))
        {
            number = smallInteger;
            return true;
        }

        return false;
    }

    public static bool TryReadBoolLike(JsonNode? node, out bool value, out string error)
    {
        value = false;
        error = "";
        if (node is JsonValue scalar)
        {
            if (scalar.TryGetValue<bool>(out value))
                return true;
            if (scalar.TryGetValue<long>(out var number) && number is 0 or 1)
            {
                value = number != 0;
                return true;
            }

            if (scalar.TryGetValue<int>(out var smallNumber) && smallNumber is 0 or 1)
            {
                value = smallNumber != 0;
                return true;
            }
        }

        error = "expected true/false or 0/1";
        return false;
    }

    private static bool TryIsInteger(JsonValue value) =>
        value.TryGetValue<long>(out _) || value.TryGetValue<int>(out _);

    /// <summary>Parses "from:features.set.&lt;feature&gt;.fields.&lt;field&gt;.default".</summary>
    public static bool TryParseFeatureTarget(string target, out string feature, out string field)
    {
        feature = "";
        field = "";
        if (!target.StartsWith("from:", StringComparison.Ordinal))
            return false;
        var parts = target["from:".Length..].Split('.');
        if (parts.Length != 6 || parts[0] != "features" || parts[1] != "set" || parts[3] != "fields" || parts[5] != "default")
            return false;
        if (parts[2].Length == 0 || parts[4].Length == 0)
            return false;
        feature = parts[2];
        field = parts[4];
        return true;
    }

    public static List<ResolvedSetting> BuildResolvedSettings(
        RawProfileDocuments docs,
        IReadOnlyList<MappingSettingDefinition> definitions,
        out string error)
    {
        var result = new List<ResolvedSetting>();
        error = "";
        foreach (var definition in definitions)
        {
            if (!TryGetDefaultUiValue(docs, definition, out var value, out error))
                return result;
            result.Add(new ResolvedSetting(definition, value));
        }

        return result;
    }

    private static JsonObject documentFor(RawProfileDocuments docs, string target)
    {
        if (TryResolveScope(docs, target, out var document, out _, out _))
            return document;
        return docs.Mapping;
    }
}
