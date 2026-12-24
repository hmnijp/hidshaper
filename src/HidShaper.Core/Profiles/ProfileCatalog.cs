using System.Text.Json.Nodes;

namespace HidShaper.Core.Profiles;

public sealed record DeviceEntry(string Id, string File, DeviceDocument Document, JsonObject? Raw = null);

public sealed record MappingEntry(string Id, string File, MappingDocument Document, JsonObject? Raw = null);

/// <summary>All devices and mappings loaded from one or more profiles directories.</summary>
public sealed class ProfileCatalog
{
    public ProfileCatalog(
        string root,
        IReadOnlyDictionary<string, DeviceEntry> devices,
        IReadOnlyDictionary<string, MappingEntry> mappings,
        IReadOnlyList<ProfileProblem> problems,
        IReadOnlyList<string>? roots = null)
    {
        Root = root;
        Roots = roots ?? [root];
        Devices = devices;
        Mappings = mappings;
        Problems = problems;
    }

    public string Root { get; }

    /// <summary>Directories that were loaded, in precedence order.</summary>
    public IReadOnlyList<string> Roots { get; }

    public IReadOnlyDictionary<string, DeviceEntry> Devices { get; }

    public IReadOnlyDictionary<string, MappingEntry> Mappings { get; }

    /// <summary>Problems found while reading files (I/O, JSON syntax, duplicate ids).</summary>
    public IReadOnlyList<ProfileProblem> Problems { get; }
}
