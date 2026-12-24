namespace HidShaper.Core.Profiles;

/// <summary>
/// Metadata and optional validation for a GUI module registered by the host or a module project.
/// Core only knows the module id and generic source rules; module-specific checks live in the module.
/// </summary>
public sealed record ProfileModuleDefinition(
    string Id,
    string DefaultLabel,
    bool SupportsSource,
    Action<ProfileModuleContext, Action<string, string>>? Validate = null)
{
    /// <summary>Resolves a module "source": empty/"from" means the primary source role.</summary>
    public static string? ResolveRole(string? source, IReadOnlyList<SourceRole> roles)
    {
        if (roles.Count == 0)
            return null;
        if (string.IsNullOrWhiteSpace(source) || string.Equals(source, "from", StringComparison.Ordinal))
            return roles[0].Role;
        return roles.Any(r => string.Equals(r.Role, source, StringComparison.Ordinal)) ? source : null;
    }
}

/// <summary>Context passed to a registered module's validation callback.</summary>
public sealed record ProfileModuleContext(
    string Where,
    ProfileModuleDefinition Definition,
    MappingEntry Entry,
    ModuleSelection Selection,
    SourceRole? Role);
