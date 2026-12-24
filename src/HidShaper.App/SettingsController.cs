using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using HidShaper.Core.Profiles;
using HidShaper.Core.Runtime;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Storage;
using HidShaper.Core.Translation;

namespace HidShaper.App;

/// <summary>
/// Applies JSON-declared profile settings: stores user values/overrides in settings.json,
/// re-resolves the profile (hot-swapped into a running session) for mapping/target values,
/// and drives feature overrides and generic output overrides of the source device.
/// </summary>
internal sealed class SettingsController
{
    public const string OutputBindingPrefix = "output:";
    public const string DefaultOverrideLabel = "Override";

    private readonly SettingsStore _store;
    private readonly Action<string> _log;
    private readonly Func<BridgeSession?> _getSession;
    private readonly Func<HidDeviceInfo?> _getSourceInfo;
    private readonly Func<string, IReadOnlyDictionary<string, JsonElement>, ResolvedProfile?> _resolver;
    private readonly Action<ResolvedProfile> _onResolved;
    private readonly Action _onReloadPanel;
    private ResolvedProfile? _profile;

    public SettingsController(
        SettingsStore store,
        Action<string> log,
        Func<BridgeSession?> getSession,
        Func<HidDeviceInfo?> getSourceInfo,
        Func<string, IReadOnlyDictionary<string, JsonElement>, ResolvedProfile?> resolver,
        Action<ResolvedProfile> onResolved,
        Action onReloadPanel)
    {
        _store = store;
        _log = log;
        _getSession = getSession;
        _getSourceInfo = getSourceInfo;
        _resolver = resolver;
        _onResolved = onResolved;
        _onReloadPanel = onReloadPanel;
    }

    public ResolvedProfile? Profile => _profile;

    public string ManualOutputStatus { get; private set; } = "OFF";

    public void Load(ResolvedProfile? profile)
    {
        _profile = profile;
        UpdateOutputState();
    }

    public bool IsOverrideOn(ResolvedSetting setting) =>
        _profile is not null && _store.GetOverride(_profile.Id, setting.Definition.Id);

    public bool IsEffectivelyActive(ResolvedSetting setting)
    {
        var def = setting.Definition;
        if (def.Override)
            return IsOverrideOn(setting);
        return true;
    }

    public JsonElement GetValue(ResolvedSetting setting)
    {
        if (_profile is null)
            return setting.DefaultValue;
        var def = setting.Definition;
        if (def.Override && !IsOverrideOn(setting))
            return setting.DefaultValue;
        if (!_store.TryGetValue(_profile.Id, def.Id, out var raw))
            return setting.DefaultValue;
        return SettingsStore.ConvertToUi(def, raw, setting.DefaultValue);
    }

    public void SetOverride(ResolvedSetting setting, bool enabled)
    {
        if (_profile is null)
            return;
        var def = setting.Definition;
        _store.SetOverride(_profile.Id, def.Id, enabled);
        _store.Save();

        if (TryGetOutputBinding(def, out _))
        {
            ApplyOutputSetting(setting);
            return;
        }

        if (TryGetFeatureFieldSetting(def, out var feature, out var field))
        {
            if (enabled)
            {
                SetManualFeature(feature, field, GetFeatureRawValue(setting));
                SendFeatureReport(feature);
            }
            else
            {
                ClearManualFeature(feature, field);
            }

            return;
        }

        ReloadProfile();
    }

    public void SetValue(ResolvedSetting setting, JsonElement uiValue)
    {
        if (_profile is null)
            return;
        var def = setting.Definition;
        var raw = SettingsStore.ToRawValue(def, uiValue);
        _store.SetValue(_profile.Id, def.Id, raw);
        _store.Save();

        if (TryGetOutputBinding(def, out _))
        {
            ApplyOutputSetting(setting);
            return;
        }

        if (TryGetFeatureFieldSetting(def, out var feature, out var field))
        {
            if (IsEffectivelyActive(setting))
            {
                SetManualFeature(feature, field, GetFeatureRawValue(setting));
                SendFeatureReport(feature);
            }

            return;
        }

        ReloadProfile();
    }

    public void ResetProfile()
    {
        if (_profile is null)
            return;
        var profile = _profile;
        _store.ResetProfile(profile.Id);
        _store.Save();
        if (_getSession() is { } session)
        {
            foreach (var setting in profile.Settings)
            {
                if (TryGetFeatureFieldSetting(setting.Definition, out var feature, out var field))
                    session.SetManualSetting(feature, field, 0, false);
                if (TryGetOutputBinding(setting.Definition, out var outputVariable))
                    session.SetManualOutput(outputVariable, 0, false);
            }
        }

        ReloadProfile();
        _onReloadPanel();
    }

    public void ReloadProfile()
    {
        if (_profile is null)
            return;
        var profile = _profile;
        var resolved = _resolver(profile.Id, _store.EffectiveValues(profile));
        if (resolved is null)
            return;
        _profile = resolved;
        UpdateOutputState();
        _onResolved(resolved);
    }

    /// <summary>Applies manual feature/LED overrides to a freshly started or hot-swapped session.</summary>
    public void ApplyToSession(BridgeSession session)
    {
        if (_profile is null)
            return;

        var features = new List<string>();
        foreach (var setting in _profile.Settings)
        {
            if (!TryGetFeatureFieldSetting(setting.Definition, out var feature, out var field))
                continue;
            var active = IsEffectivelyActive(setting);
            session.SetManualSetting(feature, field, active ? GetFeatureRawValue(setting) : 0, active);
            if (active && !features.Contains(feature, StringComparer.Ordinal))
                features.Add(feature);
        }

        foreach (var feature in features)
            SendFeatureReport(feature, session);

        foreach (var setting in _profile.Settings)
        {
            if (TryGetOutputBinding(setting.Definition, out _))
                ApplyOutputSetting(setting, session);
        }

        UpdateOutputState();
    }

    /// <summary>Current raw integer value of a source feature field (manual override or JSON default).</summary>
    public int GetFeatureFieldRaw(string feature, string field)
    {
        if (_profile is not null)
        {
            foreach (var setting in _profile.Settings)
            {
                if (!TryGetFeatureFieldSetting(setting.Definition, out var f, out var name))
                    continue;
                if (f == feature && name == field)
                    return GetFeatureRawValue(setting);
            }

            if (_profile.From.Features?.Set is { } set &&
                set.TryGetValue(feature, out var def) &&
                def.Fields?.FirstOrDefault(f => f.Name == field) is { } featureField)
                return featureField.Default ?? 0;
        }

        return 0;
    }

    private static bool TryGetOutputBinding(MappingSettingDefinition def, out string variable)
    {
        variable = "";
        if (def.Binding is null || !def.Binding.StartsWith(OutputBindingPrefix, StringComparison.Ordinal))
            return false;
        variable = def.Binding[OutputBindingPrefix.Length..];
        return variable.Length > 0;
    }

    private void ApplyOutputSetting(ResolvedSetting setting, BridgeSession? session = null)
    {
        if (!TryGetOutputBinding(setting.Definition, out var variable))
            return;
        var raw = GetOutputRawValue(setting);
        var active = IsEffectivelyActive(setting);
        if (session is not null)
            session.SetManualOutput(variable, raw, active);
        else if (_getSession() is { } current)
            current.SetManualOutput(variable, raw, active);
        UpdateOutputState();
    }

    private int GetOutputRawValue(ResolvedSetting setting)
    {
        var ui = GetValue(setting);
        var def = setting.Definition;
        if (def.Type == "checkbox")
        {
            var isChecked = ui.ValueKind == JsonValueKind.True ||
                            (ui.ValueKind == JsonValueKind.Number && ui.TryGetInt32(out var n) && n != 0);
            var rawOn = def.Inverted ? !isChecked : isChecked;
            var value = rawOn ? def.OnValue ?? 1 : def.OffValue ?? 0;
            return (int)Math.Round(value, MidpointRounding.AwayFromZero);
        }

        var number = ui.ValueKind == JsonValueKind.Number && ui.TryGetDouble(out var d) ? d : 0;
        return (int)Math.Round(number * (def.Scale > 0 ? def.Scale : 1.0), MidpointRounding.AwayFromZero);
    }

    private void UpdateOutputState()
    {
        var any = _profile is not null && _profile.Settings.Any(setting =>
            TryGetOutputBinding(setting.Definition, out _) && IsEffectivelyActive(setting) && GetOutputRawValue(setting) != 0);
        ManualOutputStatus = any ? "ON" : "OFF";
    }

    public static bool TryParseFeatureTarget(MappingSettingDefinition def, out string feature, out string field)
    {
        feature = "";
        field = "";
        if (def.Binding is not null || def.Targets.Length == 0)
            return false;
        foreach (var target in def.Targets)
        {
            if (!target.StartsWith("from:features.set.", StringComparison.Ordinal))
                return false;
            var parts = target["from:".Length..].Split('.');
            if (parts.Length != 6 || parts[0] != "features" || parts[1] != "set" ||
                parts[3] != "fields" || parts[5] != "default")
                return false;
            if (parts[2].Length == 0 || parts[4].Length == 0)
                return false;
            if (feature.Length == 0)
            {
                feature = parts[2];
                field = parts[4];
            }
            else if (feature != parts[2] || field != parts[4])
            {
                return false;
            }
        }

        return feature.Length > 0;
    }

    private bool TryGetFeatureFieldSetting(MappingSettingDefinition def, out string feature, out string field)
    {
        feature = "";
        field = "";
        if (_profile is null || _profile.UsesRolePrefixes)
            return false;
        if (!TryParseFeatureTarget(def, out feature, out field))
            return false;
        if (_profile.From.Features?.Set is not { } set || !set.TryGetValue(feature, out var featureDef))
            return false;
        var fields = featureDef.Fields ?? [];
        if (int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
            index >= 0 && index < fields.Length)
        {
            field = fields[index].Name;
            return true;
        }

        var fieldName = field;
        return fields.Any(f => f.Name == fieldName);
    }

    private int GetFeatureRawValue(ResolvedSetting setting)
    {
        var ui = GetValue(setting);
        var def = setting.Definition;
        if (def.Type == "checkbox")
        {
            var isChecked = ui.ValueKind == JsonValueKind.True ||
                            (ui.ValueKind == JsonValueKind.Number && ui.TryGetInt32(out var n) && n != 0);
            var rawOn = def.Inverted ? !isChecked : isChecked;
            return rawOn ? 1 : 0;
        }

        var number = ui.ValueKind == JsonValueKind.Number && ui.TryGetDouble(out var d) ? d : 0;
        var raw = number * (def.Scale > 0 ? def.Scale : 1.0);
        return (int)Math.Round(raw, MidpointRounding.AwayFromZero);
    }

    private void SetManualFeature(string feature, string field, int value)
    {
        if (_getSession() is { } session)
            session.SetManualSetting(feature, field, value, true);
    }

    private void ClearManualFeature(string feature, string field)
    {
        if (_getSession() is { } session)
            session.SetManualSetting(feature, field, 0, false);
    }

    private Dictionary<string, int> BuildFeatureValues(string feature, FeatureReportDefinition definition)
    {
        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        var fields = definition.Fields ?? [];
        foreach (var field in fields)
            values[field.Name] = field.Default ?? 0;
        if (_profile is null)
            return values;

        foreach (var setting in _profile.Settings)
        {
            if (!TryGetFeatureFieldSetting(setting.Definition, out var f, out var name) ||
                f != feature ||
                !IsEffectivelyActive(setting))
                continue;
            if (fields.Any(x => x.Name == name))
                values[name] = GetFeatureRawValue(setting);
        }

        return values;
    }

    private void SendFeatureReport(string feature, BridgeSession? session = null)
    {
        if (_profile is null)
            return;
        if (_profile.From.Features?.Set is not { } set || !set.TryGetValue(feature, out var definition))
            return;
        var report = FeatureReportBuilder.Build(definition, BuildFeatureValues(feature, definition));
        if (session is not null)
        {
            session.SendSourceFeature(report);
            return;
        }

        if (_getSession() is { } active)
        {
            active.SendSourceFeature(report);
            return;
        }

        WriteSourceFeatureDirect(report);
    }

    private void WriteSourceFeatureDirect(byte[] report)
    {
        if (_getSourceInfo() is not { } info)
            return;
        try
        {
            using var source = SourceFactory.Create(info);
            source.Open();
            source.WriteFeature(report);
            _log($"setting: wrote {Convert.ToHexString(report).ToLowerInvariant()} to source");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ProfileException)
        {
            _log("error: " + ex.Message);
        }
    }

    private void WriteSourceOutputDirect(byte[] report)
    {
        if (_getSourceInfo() is not { } info)
            return;
        try
        {
            using var source = SourceFactory.Create(info);
            source.Open();
            source.WriteOutput(report);
            _log($"setting: wrote output {Convert.ToHexString(report).ToLowerInvariant()} to source");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ProfileException)
        {
            _log("error: " + ex.Message);
        }
    }
}
