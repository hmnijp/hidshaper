using System.Text.Json;
using System.Text.Json.Nodes;
using HidShaper.Core.Profiles;

namespace HidShaper.Core.Storage;

/// <summary>
/// Persists user setting values and "Override" switch states per profile in
/// <c>settings.json</c>. Values are stored in the raw JSON units of their targets
/// (before any UI <c>scale</c> conversion).
/// </summary>
public sealed class SettingsStore
{
    private sealed class ProfileState
    {
        public Dictionary<string, JsonElement> Values { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, bool> Overrides { get; } = new(StringComparer.Ordinal);
    }

    private readonly string _path;
    private readonly Action<string>? _warn;
    private readonly Dictionary<string, ProfileState> _profiles = new(StringComparer.Ordinal);

    private SettingsStore(string path, Action<string>? warn)
    {
        _path = path;
        _warn = warn;
    }

    public static SettingsStore Load(string path, Action<string>? warning = null)
    {
        var store = new SettingsStore(path, warning);
        store.LoadCore();
        return store;
    }

    public string FilePath => _path;

    /// <summary>Last selected profile id in the GUI (stored next to the profile settings).</summary>
    public string? SelectedProfile { get; set; }

    /// <summary>Last selected source device path in the GUI (used by --autostart).</summary>
    public string? SelectedSource { get; set; }

    public bool TryGetValue(string profileId, string settingId, out JsonElement value)
    {
        if (_profiles.TryGetValue(profileId, out var state) && state.Values.TryGetValue(settingId, out value))
            return true;
        value = default;
        return false;
    }

    public bool GetOverride(string profileId, string settingId) =>
        _profiles.TryGetValue(profileId, out var state) &&
        state.Overrides.TryGetValue(settingId, out var enabled) &&
        enabled;

    public void SetValue(string profileId, string settingId, JsonElement rawValue)
    {
        StateOf(profileId).Values[settingId] = rawValue;
    }

    public void SetOverride(string profileId, string settingId, bool enabled)
    {
        StateOf(profileId).Overrides[settingId] = enabled;
    }

    public void ResetProfile(string profileId)
    {
        _profiles.Remove(profileId);
    }

    /// <summary>
    /// Converts stored raw values into the UI-unit overrides dictionary expected by
    /// <see cref="ProfileResolver.Resolve"/>. Enabled override settings and all settings
    /// without an override switch are included (using their JSON default when unchanged).
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement> EffectiveValues(ResolvedProfile profile)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        _profiles.TryGetValue(profile.Id, out var state);
        foreach (var resolved in profile.Settings)
        {
            var def = resolved.Definition;
            if (def.Binding is not null)
                continue;

            // A declared "override" setting applies only while its checkbox is on;
            // a setting without "override" always overrides the data field.
            if (def.Override && !GetOverride(profile.Id, def.Id))
                continue;

            if (state is null || !state.Values.TryGetValue(def.Id, out var raw))
            {
                result[def.Id] = resolved.DefaultValue;
                continue;
            }

            result[def.Id] = ConvertToUi(def, raw, resolved.DefaultValue);
        }

        return result;
    }

    public void Save()
    {
        var root = new JsonObject
        {
            ["schemaVersion"] = 1,
        };
        if (!string.IsNullOrWhiteSpace(SelectedProfile))
            root["selectedProfile"] = SelectedProfile;
        if (!string.IsNullOrWhiteSpace(SelectedSource))
            root["selectedSource"] = SelectedSource;
        root["profiles"] = new JsonObject();
        var profilesNode = (JsonObject)root["profiles"]!;
        foreach (var (profileId, state) in _profiles.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var valuesNode = new JsonObject();
            foreach (var (settingId, value) in state.Values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                valuesNode[settingId] = JsonNode.Parse(value.GetRawText());
            var overridesNode = new JsonObject();
            foreach (var (settingId, enabled) in state.Overrides.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                overridesNode[settingId] = enabled;
            profilesNode[profileId] = new JsonObject
            {
                ["values"] = valuesNode,
                ["overrides"] = overridesNode,
            };
        }

        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(_path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _warn?.Invoke($"cannot save settings to {_path}: {ex.Message}");
        }
    }

    private void LoadCore()
    {
        if (!File.Exists(_path))
            return;

        try
        {
            var text = File.ReadAllText(_path);
            if (JsonNode.Parse(text) is not JsonObject root)
                throw new JsonException("settings file must contain a JSON object");
            if (root["selectedProfile"] is JsonValue selectedProfile &&
                selectedProfile.TryGetValue<string>(out var selectedId) &&
                !string.IsNullOrWhiteSpace(selectedId))
                SelectedProfile = selectedId;
            if (root["selectedSource"] is JsonValue selectedSource &&
                selectedSource.TryGetValue<string>(out var sourcePath) &&
                !string.IsNullOrWhiteSpace(sourcePath))
                SelectedSource = sourcePath;
            if (root["profiles"] is not JsonObject profiles)
                return;

            foreach (var (profileId, profileNode) in profiles)
            {
                if (profileNode is not JsonObject profileObject)
                    continue;
                var state = StateOf(profileId);
                if (profileObject["values"] is JsonObject values)
                {
                    foreach (var (settingId, valueNode) in values)
                    {
                        if (valueNode is null)
                            continue;
                        using var document = JsonDocument.Parse(valueNode.ToJsonString());
                        state.Values[settingId] = document.RootElement.Clone();
                    }
                }

                if (profileObject["overrides"] is JsonObject overrides)
                {
                    foreach (var (settingId, enabledNode) in overrides)
                    {
                        if (enabledNode is JsonValue scalar && scalar.TryGetValue<bool>(out var enabled))
                            state.Overrides[settingId] = enabled;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _profiles.Clear();
            SelectedProfile = null;
            SelectedSource = null;
            _warn?.Invoke($"cannot read settings from {_path}: {ex.Message}");
        }
    }

    private ProfileState StateOf(string profileId)
    {
        if (!_profiles.TryGetValue(profileId, out var state))
        {
            state = new ProfileState();
            _profiles[profileId] = state;
        }

        return state;
    }

    /// <summary>Converts a stored raw target value into UI units (bool for checkboxes, scaled number otherwise).</summary>
    public static JsonElement ConvertToUi(
        MappingSettingDefinition definition,
        JsonElement rawValue,
        JsonElement defaultValue)
    {
        if (definition.Type == "checkbox")
        {
            var rawOn = ReadRawBool(rawValue);
            var ui = definition.Inverted ? !rawOn : rawOn;
            return JsonSerializer.SerializeToElement(ui);
        }

        if (rawValue.ValueKind == JsonValueKind.Number && rawValue.TryGetDouble(out var raw))
        {
            var scale = definition.Scale > 0 ? definition.Scale : 1.0;
            return JsonSerializer.SerializeToElement(raw / scale);
        }

        return defaultValue;
    }

    /// <summary>Converts a UI value into the raw JSON target value stored in settings.json.</summary>
    public static JsonElement ToRawValue(MappingSettingDefinition definition, JsonElement uiValue)
    {
        if (definition.Type == "checkbox")
        {
            var ui = uiValue.ValueKind == JsonValueKind.True ||
                     (uiValue.ValueKind == JsonValueKind.Number && uiValue.TryGetInt32(out var number) && number != 0);
            var rawOn = definition.Inverted ? !ui : ui;
            return JsonSerializer.SerializeToElement(rawOn);
        }

        if (uiValue.ValueKind == JsonValueKind.Number && uiValue.TryGetDouble(out var uiNumber))
        {
            var scale = definition.Scale > 0 ? definition.Scale : 1.0;
            return JsonSerializer.SerializeToElement(uiNumber * scale);
        }

        return uiValue.Clone();
    }

    private static bool ReadRawBool(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return value.GetBoolean();
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return number != 0;
        if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed))
            return parsed;
        return false;
    }
}
