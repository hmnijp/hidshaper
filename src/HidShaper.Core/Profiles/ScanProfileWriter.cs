using System.Text;
using System.Text.RegularExpressions;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Storage;

namespace HidShaper.Core.Profiles;

public sealed record GeneratedScanProfile(
    string DeviceId,
    string MappingId,
    string DevicePath,
    string MappingPath);

/// <summary>Writes a scanned device JSON and a valid monitor mapping template.</summary>
public static class ScanProfileWriter
{
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static GeneratedScanProfile Write(
        HidDeviceInfo info,
        ReadOnlySpan<byte> descriptor,
        ScanProfile profile,
        AppPaths paths,
        ProfileCatalog? catalog = null,
        string? id = null,
        string? label = null,
        bool force = false)
    {
        var deviceId = string.IsNullOrWhiteSpace(id)
            ? PassthroughProfileGenerator.AllocateDeviceId(info, catalog, paths.DevicesRoot)
            : id.Trim();
        if (!IdPattern.IsMatch(deviceId))
            throw new ArgumentException($"device id '{deviceId}' must match {IdPattern}");

        var devicePath = Path.Combine(paths.DevicesRoot, deviceId + ".json");
        if (File.Exists(devicePath) && !force)
            throw new ProfileException($"device '{deviceId}' already exists ({devicePath}); use --force or another --id");

        var mappingId = deviceId + "-monitor";
        for (var suffix = 1; ; suffix++)
        {
            var candidate = suffix == 1 ? deviceId + "-monitor" : $"{deviceId}-monitor-{suffix}";
            if (catalog?.Mappings.ContainsKey(candidate) == true)
                continue;
            if (File.Exists(Path.Combine(paths.MappingsRoot, candidate + ".json")))
                continue;
            mappingId = candidate;
            break;
        }

        var mappingPath = Path.Combine(paths.MappingsRoot, mappingId + ".json");
        Directory.CreateDirectory(paths.DevicesRoot);
        Directory.CreateDirectory(paths.MappingsRoot);
        var deviceJson = profile.BuildDeviceJson(info, descriptor, deviceId, label);
        var mappingJson = ScanProfile.BuildMonitorMappingJson(deviceId, mappingId);
        File.WriteAllText(devicePath, deviceJson + Environment.NewLine, new UTF8Encoding(false));
        File.WriteAllText(mappingPath, mappingJson + Environment.NewLine, new UTF8Encoding(false));
        return new GeneratedScanProfile(deviceId, mappingId, devicePath, mappingPath);
    }
}
