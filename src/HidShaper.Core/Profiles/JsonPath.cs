using System.Globalization;
using System.Text.Json.Nodes;

namespace HidShaper.Core.Profiles;

/// <summary>
/// Resolves and updates dotted JSON paths. Array elements can be selected by index
/// (<c>fields[0]</c>), by an explicit property match (<c>fields[name=value]</c>) or implicitly
/// by their <c>name</c> property (<c>fields.value</c>).
/// </summary>
public static class JsonPath
{
    private abstract record Step;

    private sealed record PropertyStep(string Name) : Step;

    private sealed record IndexStep(int Index) : Step;

    private sealed record MatchStep(string Property, string Value) : Step;

    public static bool TryResolve(JsonNode? root, string path, out JsonNode? node, out string error)
    {
        node = root;
        if (!TryParse(path, out var steps, out error))
            return false;

        foreach (var step in steps)
        {
            if (!TryStep(node, step, out node, out error))
                return false;
        }

        return true;
    }

    public static bool TrySet(JsonNode? root, string path, JsonNode? value, out string error)
    {
        if (!TryParse(path, out var steps, out error))
            return false;
        if (steps.Count == 0)
        {
            error = "empty JSON path";
            return false;
        }

        var parent = root;
        for (var i = 0; i < steps.Count - 1; i++)
        {
            if (!TryStep(parent, steps[i], out parent, out error))
                return false;
        }

        var last = steps[^1];
        switch (last)
        {
            case PropertyStep property when parent is JsonObject obj:
                if (!obj.ContainsKey(property.Name))
                {
                    error = $"path '{path}': property '{property.Name}' not found";
                    return false;
                }

                obj[property.Name] = value?.DeepClone();
                return true;

            case PropertyStep property when parent is JsonArray array:
                if (!TryFindNamedIndex(array, property.Name, path, out var implicitIndex, out error))
                    return false;
                array[implicitIndex] = value?.DeepClone();
                return true;

            case IndexStep index when parent is JsonArray arr:
                if (index.Index < 0 || index.Index >= arr.Count)
                {
                    error = $"path '{path}': index {index.Index} out of range";
                    return false;
                }

                arr[index.Index] = value?.DeepClone();
                return true;

            case MatchStep match when parent is JsonArray arr:
                if (!TryFindMatchIndex(arr, match.Property, match.Value, path, out var matchIndex, out error))
                    return false;
                arr[matchIndex] = value?.DeepClone();
                return true;

            default:
                error = $"path '{path}': cannot assign to this location";
                return false;
        }
    }

    private static bool TryStep(JsonNode? current, Step step, out JsonNode? next, out string error)
    {
        next = null;
        error = "";
        switch (step)
        {
            case PropertyStep property:
                if (current is JsonObject obj)
                {
                    if (!obj.TryGetPropertyValue(property.Name, out next))
                    {
                        error = $"property '{property.Name}' not found";
                        return false;
                    }

                    return true;
                }

                if (current is JsonArray array)
                {
                    if (!TryFindNamedIndex(array, property.Name, property.Name, out var index, out error))
                        return false;
                    next = array[index];
                    return true;
                }

                error = $"cannot read property '{property.Name}' from {Describe(current)}";
                return false;

            case IndexStep index:
                if (current is not JsonArray arr)
                {
                    error = $"cannot read index [{index.Index}] from {Describe(current)}";
                    return false;
                }

                if (index.Index < 0 || index.Index >= arr.Count)
                {
                    error = $"index {index.Index} out of range (count {arr.Count})";
                    return false;
                }

                next = arr[index.Index];
                return true;

            case MatchStep match:
                if (current is not JsonArray matchedArray)
                {
                    error = $"cannot read [{match.Property}={match.Value}] from {Describe(current)}";
                    return false;
                }

                if (!TryFindMatchIndex(matchedArray, match.Property, match.Value, match.Value, out var matchIndex, out error))
                    return false;
                next = matchedArray[matchIndex];
                return true;

            default:
                error = "unknown path step";
                return false;
        }
    }

    private static bool TryFindNamedIndex(JsonArray array, string name, string path, out int index, out string error)
    {
        var matches = new List<int>();
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is JsonObject obj &&
                obj.TryGetPropertyValue("name", out var nameNode) &&
                nameNode is JsonValue nameValue &&
                nameValue.TryGetValue<string>(out var text) &&
                string.Equals(text, name, StringComparison.Ordinal))
            {
                matches.Add(i);
            }
        }

        if (matches.Count == 1)
        {
            index = matches[0];
            error = "";
            return true;
        }

        index = -1;
        error = matches.Count == 0
            ? $"path '{path}': no array element with name '{name}'"
            : $"path '{path}': name '{name}' is ambiguous ({matches.Count} matches; use an index)";
        return false;
    }

    private static bool TryFindMatchIndex(JsonArray array, string property, string value, string path, out int index, out string error)
    {
        var matches = new List<int>();
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonObject obj || !obj.TryGetPropertyValue(property, out var valueNode))
                continue;
            if (valueNode is JsonValue scalar && scalar.TryGetValue<string>(out var text) &&
                string.Equals(text, value, StringComparison.Ordinal))
            {
                matches.Add(i);
            }
        }

        if (matches.Count == 1)
        {
            index = matches[0];
            error = "";
            return true;
        }

        index = -1;
        error = matches.Count == 0
            ? $"path '{path}': no array element with {property}='{value}'"
            : $"path '{path}': {property}='{value}' is ambiguous ({matches.Count} matches)";
        return false;
    }

    private static bool TryParse(string path, out List<Step> steps, out string error)
    {
        steps = [];
        error = "";
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "empty JSON path";
            return false;
        }

        var i = 0;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                i++;
                if (i >= path.Length)
                {
                    error = $"path '{path}': trailing '.'";
                    return false;
                }

                continue;
            }

            if (path[i] == '[')
            {
                var close = path.IndexOf(']', i + 1);
                if (close < 0)
                {
                    error = $"path '{path}': unterminated '['";
                    return false;
                }

                var content = path[(i + 1)..close].Trim();
                if (content.Length == 0)
                {
                    error = $"path '{path}': empty brackets";
                    return false;
                }

                if (int.TryParse(content, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                {
                    steps.Add(new IndexStep(index));
                }
                else
                {
                    var eq = content.IndexOf('=');
                    if (eq <= 0 || eq >= content.Length - 1)
                    {
                        error = $"path '{path}': invalid selector '[{content}]' (expected index or key=value)";
                        return false;
                    }

                    steps.Add(new MatchStep(content[..eq].Trim(), content[(eq + 1)..].Trim()));
                }

                i = close + 1;
                if (i < path.Length && path[i] is not ('.' or '['))
                {
                    error = $"path '{path}': expected '.' or '[' after ']'";
                    return false;
                }

                continue;
            }

            var start = i;
            while (i < path.Length && path[i] is not ('.' or '['))
                i++;
            var name = path[start..i];
            if (name.Length == 0)
            {
                error = $"path '{path}': empty property name";
                return false;
            }

            steps.Add(new PropertyStep(name));
            if (i < path.Length && path[i] == '.')
                i++;
        }

        if (steps.Count == 0)
        {
            error = $"path '{path}': no steps";
            return false;
        }

        return true;
    }

    private static string Describe(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        _ => "value",
    };
}
