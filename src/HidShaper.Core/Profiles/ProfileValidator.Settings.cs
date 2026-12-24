using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HidShaper.Core.UsbIp;

namespace HidShaper.Core.Profiles;

public static partial class ProfileValidator
{
    internal static void ValidateSettings(
        ProfileCatalog catalog,
        MappingEntry entry,
        IReadOnlyList<SourceRole> roles,
        DeviceEntry? toEntry,
        Action<string, string> err)
    {
        var definitions = entry.Document.Settings ?? [];
        if (definitions.Length == 0)
            return;

        var docs = RawProfileDocuments.Create(catalog, entry, roles, toEntry);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < definitions.Length; i++)
        {
            var def = definitions[i];
            var where = $"settings[{i}]";
            if (!IdPattern.IsMatch(def.Id))
                err($"{where}.id", $"'{def.Id}' must match {IdPattern}");
            else if (!ids.Add(def.Id))
                err($"{where}.id", $"duplicate setting id '{def.Id}'");
            if (string.IsNullOrWhiteSpace(def.Label))
                err($"{where}.label", "required");
            if (def.Type is not ("range" or "number" or "checkbox"))
            {
                err($"{where}.type", $"unknown setting type '{def.Type}' (expected range, number or checkbox)");
                continue;
            }

            if (def.OverrideLabel is not null && string.IsNullOrWhiteSpace(def.OverrideLabel))
                err($"{where}.overrideLabel", "must not be empty");
            if (def.Inverted && def.Type != "checkbox")
                err($"{where}.inverted", "only valid for checkbox settings");
            if (def.Symmetric && def.Type == "checkbox")
                err($"{where}.symmetric", "only valid for numeric settings");

            if ((def.OnValue is not null || def.OffValue is not null) && def.Type != "checkbox")
                err($"{where}.onValue", "onValue/offValue are only valid for checkbox settings");

            if (def.Binding is not null)
            {
                if (!ProfileSettings.TryParseOutputBinding(def.Binding, out var outputVariable))
                {
                    err($"{where}.binding", $"unknown binding '{def.Binding}' (expected 'output:<variable>')");
                }
                else
                {
                    if (def.Targets.Length > 0)
                        err($"{where}.targets", $"binding '{def.Binding}' cannot be combined with 'targets'");
                    if (roles.Count > 1)
                        err($"{where}.binding", $"binding '{def.Binding}' is only supported for single-source profiles");
                    else if (!ProfileValidator.OutputVariablesOf(roles[0].Document).ContainsKey(outputVariable))
                        err($"{where}.binding", $"source device '{roles[0].Entry.Id}' has no output variable '{outputVariable}'");
                }
            }
            else
            {
                if (def.Targets.Length == 0)
                {
                    err($"{where}.targets", "at least one target or a binding is required");
                }
                else
                {
                    for (var t = 0; t < def.Targets.Length; t++)
                    {
                        var target = def.Targets[t];
                        var tw = $"{where}.targets[{t}]";
                        if (!ProfileSettings.TryResolveScope(docs, target, out _, out var path, out var scopeError))
                        {
                            err(tw, scopeError);
                            continue;
                        }

                        var root = docs.Mapping;
                        if (target.StartsWith("to:", StringComparison.Ordinal))
                            root = docs.Target!;
                        else if (target.StartsWith("from.", StringComparison.Ordinal))
                        {
                            var separator = target.IndexOf(':');
                            var role = target["from.".Length..separator];
                            root = docs.SourceByRole[role];
                        }
                        else if (target.StartsWith("from:", StringComparison.Ordinal))
                            root = docs.SourceByRole[roles[0].Role];

                        if (!JsonPath.TryResolve(root, path, out var node, out var pathError))
                        {
                            err(tw, $"'{target}': {pathError}");
                            continue;
                        }

                        if (def.Type == "checkbox")
                        {
                            if (!ProfileSettings.TryReadBoolLike(node, out _, out var boolError))
                                err(tw, $"'{target}': {boolError}");
                        }
                        else if (def.Symmetric)
                        {
                            if (node is not JsonArray range || range.Count != 2 ||
                                !ProfileSettings.TryReadNumber(range[0], out _) ||
                                !ProfileSettings.TryReadNumber(range[1], out _))
                                err(tw, $"'{target}': symmetric setting requires a two-element numeric array");
                        }
                        else if (!ProfileSettings.TryReadNumber(node, out _))
                        {
                            err(tw, $"'{target}': expected a numeric value");
                        }
                    }
                }
            }

            if (def.Type == "range")
            {
                if (def.Min is null || def.Max is null)
                    err($"{where}", "range settings require 'min' and 'max'");
                else if (def.Min >= def.Max)
                    err($"{where}", $"min {def.Min} must be less than max {def.Max}");
            }
            else if (def.Type == "number" && def.Min is { } min && def.Max is { } max && min >= max)
            {
                err($"{where}", $"min {min} must be less than max {max}");
            }

            if (def.Type != "checkbox")
            {
                if (def.Step <= 0 || double.IsNaN(def.Step) || double.IsInfinity(def.Step))
                    err($"{where}.step", "expected a positive number");
                if (def.Scale <= 0 || double.IsNaN(def.Scale) || double.IsInfinity(def.Scale))
                    err($"{where}.scale", "expected a positive number");
            }
        }
    }

}
