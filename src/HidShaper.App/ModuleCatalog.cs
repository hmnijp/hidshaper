using System;
using System.Collections.Generic;
using System.Text.Json;
using HidShaper.Core.Profiles;
using HidShaper.Module.SpacePilotLcd;
using HidShaper.Modules.Abstractions;

namespace HidShaper.App;

/// <summary>Built-in GUI modules and their profile metadata/validation.</summary>
internal static class ModuleCatalog
{
    public const string Settings = "settings";

    /// <summary>Registered modules in GUI tab order.</summary>
    public static readonly IReadOnlyList<ProfileModuleDefinition> Definitions =
    [
        new(Settings, "Settings", SupportsSource: false, Validate: ValidateSettings),
        SpacePilotLcdModule.Definition,
    ];

    /// <summary>Creates the built-in GUI module instances.</summary>
    public static IReadOnlyList<IAppModule> CreateModules() => [new SpacePilotLcdModule()];

    public static ValidationReport Validate(ProfileCatalog catalog) =>
        ProfileValidator.Validate(catalog, Definitions);

    public static List<ProfileProblem> ValidateForMapping(ProfileCatalog catalog, MappingEntry entry) =>
        ProfileValidator.ValidateForMapping(catalog, entry, Definitions);

    public static ResolvedProfile Resolve(
        ProfileCatalog catalog,
        string mappingId,
        IReadOnlyDictionary<string, JsonElement>? settingOverrides = null) =>
        ProfileResolver.Resolve(catalog, mappingId, settingOverrides, Definitions);

    private static void ValidateSettings(ProfileModuleContext context, Action<string, string> err)
    {
        if (context.Selection.Options.Additional is { Count: > 0 } extra)
            err(context.Where, $"unknown option(s) for module '{context.Definition.Id}': {string.Join(", ", extra.Keys)}");
        if ((context.Entry.Document.Settings ?? []).Length == 0)
            err(context.Where, $"module '{context.Definition.Id}' requires a non-empty 'settings' array");
    }
}
