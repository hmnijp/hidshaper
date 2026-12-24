using System.Text.Json;
using System.Text.Json.Nodes;
using HidShaper.Core.UsbIp;

namespace HidShaper.Core.Profiles;

/// <summary>Turns a validated mapping file into a runtime-ready <see cref="ResolvedProfile"/>.</summary>
public static class ProfileResolver
{
    public static ResolvedProfile Resolve(
        ProfileCatalog catalog,
        string mappingId,
        IReadOnlyDictionary<string, JsonElement>? settingOverrides = null,
        IReadOnlyList<ProfileModuleDefinition>? modules = null)
    {
        if (!catalog.Mappings.TryGetValue(mappingId, out var entry))
        {
            var available = catalog.Mappings.Count == 0 ? "(none)" : string.Join(", ", catalog.Mappings.Keys);
            throw new ProfileException($"unknown profile '{mappingId}' (available: {available})");
        }

        var m = entry.Document;
        var roles = BuildRoles(catalog, m.From);
        DeviceEntry? toEntry = null;
        if (!string.IsNullOrWhiteSpace(m.To) && catalog.Devices.TryGetValue(m.To, out var foundTarget))
            toEntry = foundTarget;

        var rawDocs = RawProfileDocuments.Create(catalog, entry, roles, toEntry);
        var settings = ProfileSettings.BuildResolvedSettings(rawDocs, m.Settings ?? [], out var settingsError);
        if (settingsError.Length > 0)
            throw new ProfileException($"profile '{mappingId}': {settingsError}");

        var effectiveCatalog = catalog;
        var effectiveEntry = entry;
        if (settingOverrides is { Count: > 0 } &&
            TryApplyJsonOverrides(catalog, entry, roles, toEntry, rawDocs, settingOverrides,
                out var modifiedCatalog, out var modifiedEntry))
        {
            effectiveCatalog = modifiedCatalog!;
            effectiveEntry = modifiedEntry!;
        }

        var errors = ProfileValidator.ValidateForMapping(effectiveCatalog, effectiveEntry, modules)
            .Where(p => p.Severity == ProblemSeverity.Error)
            .ToList();
        if (errors.Count > 0)
            throw new ProfileException($"profile '{mappingId}' is not valid", errors);

        return ResolveCore(effectiveCatalog, effectiveEntry, settings, modules);

    }

    private static List<SourceRole> BuildRoles(ProfileCatalog catalog, MappingFrom from)
    {
        var roles = new List<SourceRole>();
        if (from.IsRoleMap)
        {
            foreach (var (role, id) in from.Roles)
            {
                if (!catalog.Devices.TryGetValue(id, out var entry))
                    throw new ProfileException($"unknown source device '{id}' for role '{role}'");
                roles.Add(new SourceRole(role, entry, true));
            }
        }
        else
        {
            if (!catalog.Devices.TryGetValue(from.SingleDevice, out var entry))
                throw new ProfileException($"unknown source device '{from.SingleDevice}'");
            roles.Add(new SourceRole("", entry, false));
        }

        return roles;
    }

    private static bool TryApplyJsonOverrides(
        ProfileCatalog catalog,
        MappingEntry entry,
        IReadOnlyList<SourceRole> roles,
        DeviceEntry? toEntry,
        RawProfileDocuments originalDocs,
        IReadOnlyDictionary<string, JsonElement> overrides,
        out ProfileCatalog? modifiedCatalog,
        out MappingEntry? modifiedEntry)
    {
        modifiedCatalog = null;
        modifiedEntry = null;
        if (entry.Document.Settings is not { Length: > 0 } definitions)
            return false;

        var mappingClone = (JsonObject)originalDocs.Mapping.DeepClone();
        var sourceClones = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (role, raw) in originalDocs.SourceByRole)
            sourceClones[role] = (JsonObject)raw.DeepClone();
        var targetClone = originalDocs.Target is null ? null : (JsonObject)originalDocs.Target.DeepClone();
        var changed = false;

        foreach (var setting in definitions)
        {
            if (setting.Binding is not null)
                continue;
            if (!overrides.TryGetValue(setting.Id, out var uiValue))
                continue;

            var normalizedUi = NormalizeUiValue(setting, uiValue);
            foreach (var target in setting.Targets)
            {
                if (!ProfileSettings.TryResolveScope(originalDocs, target, out var originalDoc, out var path, out var scopeError))
                    throw new ProfileException($"setting '{setting.Id}': {scopeError}");
                if (!JsonPath.TryResolve(originalDoc, path, out var originalNode, out var resolveError))
                    throw new ProfileException($"setting '{setting.Id}', target '{target}': {resolveError}");
                if (!ProfileSettings.TryConvertUiValue(setting, normalizedUi, originalNode, out var targetValue, out var convertError))
                    throw new ProfileException($"setting '{setting.Id}', target '{target}': {convertError}");

                JsonObject? clone;
                if (ReferenceEquals(originalDoc, originalDocs.Mapping))
                    clone = mappingClone;
                else if (ReferenceEquals(originalDoc, originalDocs.Target))
                    clone = targetClone;
                else
                {
                    var role = originalDocs.SourceByRole.FirstOrDefault(kv => ReferenceEquals(kv.Value, originalDoc)).Key;
                    clone = role is null ? null : sourceClones.GetValueOrDefault(role);
                }

                if (clone is null)
                    throw new ProfileException($"setting '{setting.Id}': cannot resolve target document for '{target}'");
                if (!JsonPath.TrySet(clone, path, targetValue, out var setError))
                    throw new ProfileException($"setting '{setting.Id}', target '{target}': {setError}");
                changed = true;
            }
        }

        if (!changed)
            return false;

        var mappingJson = mappingClone.ToJsonString();
        var mappingDocument = JsonSerializer.Deserialize<MappingDocument>(mappingJson, ProfileLoader.JsonOptions)
            ?? throw new ProfileException($"profile '{entry.Id}' became empty after settings overrides");
        var newMappingEntry = new MappingEntry(entry.Id, entry.File, mappingDocument, mappingClone);

        var deviceEntries = new Dictionary<string, DeviceEntry>(catalog.Devices, StringComparer.Ordinal);
        foreach (var role in roles)
        {
            var raw = sourceClones[role.Role];
            var document = JsonSerializer.Deserialize<DeviceDocument>(raw.ToJsonString(), ProfileLoader.JsonOptions)
                ?? throw new ProfileException($"device '{role.Entry.Id}' became empty after settings overrides");
            deviceEntries[role.Entry.Id] = new DeviceEntry(role.Entry.Id, role.Entry.File, document, raw);
        }

        if (toEntry is not null && targetClone is not null)
        {
            var document = JsonSerializer.Deserialize<DeviceDocument>(targetClone.ToJsonString(), ProfileLoader.JsonOptions)
                ?? throw new ProfileException($"device '{toEntry.Id}' became empty after settings overrides");
            deviceEntries[toEntry.Id] = new DeviceEntry(toEntry.Id, toEntry.File, document, targetClone);
        }

        var mappings = new Dictionary<string, MappingEntry>(catalog.Mappings, StringComparer.Ordinal)
        {
            [entry.Id] = newMappingEntry,
        };
        modifiedCatalog = new ProfileCatalog(catalog.Root, deviceEntries, mappings, catalog.Problems, catalog.Roots);
        modifiedEntry = newMappingEntry;
        return true;
    }

    private static JsonElement NormalizeUiValue(MappingSettingDefinition setting, JsonElement value)
    {
        if (setting.Type == "checkbox")
            return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value : JsonSerializer.SerializeToElement(false);

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number))
            return value;
        if (setting.Min is { } min)
            number = Math.Max(min, number);
        if (setting.Max is { } max)
            number = Math.Min(max, number);
        return JsonSerializer.SerializeToElement(number);
    }

    private static ResolvedProfile ResolveCore(
        ProfileCatalog catalog,
        MappingEntry entry,
        IReadOnlyList<ResolvedSetting> settings,
        IReadOnlyList<ProfileModuleDefinition>? modules)
    {
        var m = entry.Document;
        var sourceRoles = new List<SourceRole>();
        if (m.From.IsRoleMap)
        {
            foreach (var (role, id) in m.From.Roles)
                sourceRoles.Add(new SourceRole(role, catalog.Devices[id], true));
        }
        else
        {
            sourceRoles.Add(new SourceRole("", catalog.Devices[m.From], false));
        }

        var fromEntry = sourceRoles[0].Entry;
        DeviceEntry? toEntry = string.IsNullOrWhiteSpace(m.To) ? null : catalog.Devices[m.To!];
        var from = fromEntry.Document;
        var to = toEntry?.Document;
        var timing = m.Timing ?? new TimingBlock();
        var roleMap = m.From.IsRoleMap;

        BridgeMode mode;
        if (roleMap)
            mode = BridgeMode.Remap;
        else
            ProfileValidator.TryResolveMode(from, to, m.Mode, out mode, out _, m);

        var resolvedModules = ResolveModules(m, sourceRoles, modules);
        if (mode == BridgeMode.Monitor)
        {
            return new ResolvedProfile
            {
                Id = m.Id,
                Label = m.Label,
                FromEntry = fromEntry,
                SourceRoles = sourceRoles,
                ToEntry = null,
                Mode = mode,
                Features = new Dictionary<string, string>(),
                Axes = [],
                Buttons = new Dictionary<string, string>(),
                Timing = timing,
                Bind = m.Bind is not null && UsbIpNetwork.TryValidateBind(m.Bind, out _, out _)
                    ? m.Bind.Trim()
                    : UsbIpNetwork.DefaultBind,
                Port = m.Port is >= 0 and <= 65535 ? m.Port.Value : UsbIpNetwork.DefaultPort,
                Settings = settings,
                Modules = resolvedModules,
            };
        }

        var target = to ?? throw new ProfileException($"profile '{m.Id}' has no target device");

        var pinErrors = new List<(string Where, string Message)>();
        var pins = mode == BridgeMode.Passthrough
            ? new List<PinRule>()
            : ProfileValidator.ParsePins(m, sourceRoles, roleMap, pinErrors);
        if (pinErrors.Count > 0)
            throw new ProfileException(
                $"profile '{m.Id}' has invalid pins",
                pinErrors.Select(e => new ProfileProblem(entry.File, e.Where, e.Message)).ToList());

        var outputErrors = new List<(string Where, string Message)>();
        var outputs = ProfileValidator.ParseOutputs(m, from, target, roleMap, outputErrors);
        if (outputErrors.Count > 0)
            throw new ProfileException(
                $"profile '{m.Id}' has invalid outputs",
                outputErrors.Select(e => new ProfileProblem(entry.File, e.Where, e.Message)).ToList());

        // passthrough forwards source reports unchanged: no axis rules are used
        var axes = mode == BridgeMode.Passthrough
            ? new List<AxisRule>()
            : (roleMap
                    ? ProfileValidator.ParseRoleAxes(m.Variables, sourceRoles, target, [], pins)
                    : ProfileValidator.ParseAxes(m.Variables, from, target, [], pins))
                .Select(s => new AxisRule
                {
                    From = s.From,
                    To = s.To,
                    Scale = s.Scale,
                    Invert = s.Invert,
                    OutputType = s.OutputType,
                    Mode = s.Mode,
                    Deadzone = s.Deadzone,
                    Exponent = s.Exponent,
                    RampMs = s.RampMs,
                    ReleaseTimeoutMs = s.ReleaseTimeoutMs,
                    Sources = s.Sources is { Count: > 0 } ? s.Sources : [s.From],
                    InputMin = s.InputMin,
                    InputMax = s.InputMax,
                    OutputMin = s.OutputMin,
                    OutputMax = s.OutputMax,
                    Offset = s.Offset,
                    Map = s.Map,
                    MapDefault = s.MapDefault,
                    MaxRate = s.MaxRate,
                    SmoothingMs = s.SmoothingMs,
                    DecayMs = s.DecayMs,
                    Step = s.Step,
                    RepeatMs = s.RepeatMs,
                    HoldMs = s.HoldMs,
                    Operation = s.Operation,
                })
                .ToList();

        var buttonRules = new List<ButtonRule>();
        foreach (var (name, mapping) in m.Buttons ?? [])
        {
            var targetName = mapping.Target ?? mapping.To;
            if (string.IsNullOrEmpty(targetName))
                continue;
            var buttonMode = ButtonRuleMode.Level;
            if (mapping.Mode is not null)
                ProfileValidator.TryParseButtonMode(mapping.Mode, out buttonMode);
            var ruleFrom = mapping.From is { Length: > 0 } rawFrom
                ? (rawFrom.StartsWith('@') ? rawFrom[1..] : rawFrom)
                : null;
            buttonRules.Add(new ButtonRule
            {
                Name = name,
                From = ruleFrom,
                To = targetName,
                Mode = buttonMode,
                In = mapping.In,
                Min = mapping.Min,
                Max = mapping.Max,
                On = mapping.On,
                Off = mapping.Off,
                HoldMs = mapping.HoldMs,
                IntervalMs = mapping.IntervalMs,
                InitialDelayMs = mapping.InitialDelayMs,
                LongPressTo = mapping.LongPressTo is { Length: > 0 } lpTo ? lpTo.Trim() : null,
                LongPressKeyId = mapping.LongPressKeyId,
                LongPressMs = mapping.LongPressMs,
            });
        }

        IReadOnlyDictionary<string, string> features = new Dictionary<string, string>();
        if (!roleMap)
            features = new Dictionary<string, string>(m.Features ?? []);

        return new ResolvedProfile
        {
            Id = m.Id,
            Label = m.Label,
            FromEntry = fromEntry,
            SourceRoles = sourceRoles,
            ToEntry = toEntry,
            Mode = mode,
            Outputs = outputs,
            Features = features,
            Axes = axes,
            Buttons = buttonRules.Where(r => r.From is null).ToDictionary(r => r.Name, r => r.To, StringComparer.Ordinal),
            ButtonRules = buttonRules,
            Pins = pins,
            Timing = timing,
            Bind = m.Bind is not null && UsbIpNetwork.TryValidateBind(m.Bind, out _, out _)
                ? m.Bind.Trim()
                : UsbIpNetwork.DefaultBind,
            Port = m.Port is >= 0 and <= 65535 ? m.Port.Value : UsbIpNetwork.DefaultPort,
            Settings = settings,
            Modules = resolvedModules,
        };
    }

    private static List<ResolvedModule> ResolveModules(
        MappingDocument mapping,
        IReadOnlyList<SourceRole> roles,
        IReadOnlyList<ProfileModuleDefinition>? definitions)
    {
        var result = new List<ResolvedModule>();
        if (definitions is null || mapping.Modules is not { Count: > 0 } modules)
            return result;

        foreach (var (id, selection) in modules)
        {
            if (!selection.Enabled)
                continue;
            var definition = definitions.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));
            if (definition is null)
                continue;
            var options = selection.Options;
            var label = string.IsNullOrWhiteSpace(options.Label) ? definition.DefaultLabel : options.Label!;
            var rawOptions = options.Additional is { Count: > 0 } extra
                ? JsonSerializer.SerializeToElement(extra)
                : (JsonElement?)null;
            if (!definition.SupportsSource)
            {
                result.Add(new ResolvedModule(definition.Id, label, "", rawOptions));
                continue;
            }

            var role = ProfileModuleDefinition.ResolveRole(options.Source, roles)
                       ?? (roles.Count > 0 ? roles[0].Role : "");
            result.Add(new ResolvedModule(definition.Id, label, role, rawOptions));
        }

        return result;
    }
}
