using System.Globalization;
using System.Text;
using System.Text.Json;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Storage;

namespace HidShaper.Core.Profiles;

public sealed record GeneratedPassthroughProfile(
    string DeviceId,
    string MappingId,
    string DevicePath,
    string MappingPath);

/// <summary>
/// Builds a self-contained identity/passthrough device + mapping pair for any present HID
/// collection: the target copies VID/PID, strings and the HID report descriptor of the source.
/// </summary>
public static class PassthroughProfileGenerator
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    public static string AllocateDeviceId(HidDeviceInfo info, ProfileCatalog? catalog = null, string? devicesRoot = null)
    {
        var baseId = string.Create(
            CultureInfo.InvariantCulture,
            $"hid-{info.VendorId:x4}-{info.ProductId:x4}-{info.UsagePage:x4}-{info.Usage:x4}-{info.InterfaceNumber}");
        for (var suffix = 1; ; suffix++)
        {
            var id = suffix == 1 ? baseId : $"{baseId}-{suffix}";
            if (catalog?.Devices.ContainsKey(id) == true)
                continue;
            if (devicesRoot is not null && File.Exists(Path.Combine(devicesRoot, id + ".json")))
                continue;
            return id;
        }
    }

    public static string AllocateMappingId(string deviceId, ProfileCatalog? catalog = null, string? mappingsRoot = null)
    {
        var baseId = deviceId + "-passthrough";
        for (var suffix = 1; ; suffix++)
        {
            var id = suffix == 1 ? baseId : $"{baseId}-{suffix}";
            if (catalog?.Mappings.ContainsKey(id) == true)
                continue;
            if (mappingsRoot is not null && File.Exists(Path.Combine(mappingsRoot, id + ".json")))
                continue;
            return id;
        }
    }

    public static string BuildDeviceJson(HidDeviceInfo info, ReadOnlySpan<byte> descriptor, string id, string? label = null)
    {
        if (descriptor.Length == 0)
            throw new ArgumentException("HID report descriptor must not be empty", nameof(descriptor));
        if (descriptor.Length > HidReportDescriptorReader.MaxDescriptorLength)
            throw new ArgumentException(
                $"HID report descriptor is too long ({descriptor.Length} bytes, maximum {HidReportDescriptorReader.MaxDescriptorLength})",
                nameof(descriptor));

        var manufacturer = string.IsNullOrWhiteSpace(info.Manufacturer) ? "Unknown" : info.Manufacturer;
        var product = string.IsNullOrWhiteSpace(info.Product) ? "Unknown HID device" : info.Product;
        var serial = string.IsNullOrWhiteSpace(info.SerialNumber)
            ? $"HIDSHAPER{HexUtil.FormatUInt16(info.VendorId)}{HexUtil.FormatUInt16(info.ProductId)}"
            : info.SerialNumber;
        var device = new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["appVersion"] = AppVersion.CurrentText,
            ["id"] = id,
            ["label"] = label ?? $"{product} ({info.VidPid} {info.UsageText})",
            ["source"] = new Dictionary<string, object?>
            {
                ["transport"] = "hid",
                ["vid"] = HexUtil.FormatUInt16(info.VendorId),
                ["pid"] = HexUtil.FormatUInt16(info.ProductId),
                ["usagePage"] = HexUtil.FormatUInt16(info.UsagePage),
                ["usage"] = HexUtil.FormatUInt16(info.Usage),
                ["interface"] = info.InterfaceNumber,
            },
            ["target"] = new Dictionary<string, object?>
            {
                ["transport"] = "usbip",
                ["vid"] = HexUtil.FormatUInt16(info.VendorId),
                ["pid"] = HexUtil.FormatUInt16(info.ProductId),
                ["bcdDevice"] = HexUtil.FormatUInt16(info.VersionNumber),
                ["manufacturer"] = manufacturer,
                ["product"] = product,
                ["serial"] = serial,
                ["hidReportDescriptor"] = HexLines(descriptor),
            },
        };
        return JsonSerializer.Serialize(device, JsonOptions);
    }

    public static string BuildMappingJson(string deviceId, string mappingId, string? label = null)
    {
        var mapping = new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["appVersion"] = AppVersion.CurrentText,
            ["id"] = mappingId,
            ["label"] = label ?? $"Passthrough {deviceId}",
            ["from"] = deviceId,
            ["to"] = deviceId,
            ["mode"] = "passthrough",
            ["bind"] = HidShaper.Core.UsbIp.UsbIpNetwork.DefaultBind,
            ["port"] = HidShaper.Core.UsbIp.UsbIpNetwork.DefaultPort,
        };
        return JsonSerializer.Serialize(mapping, JsonOptions);
    }

    public static GeneratedPassthroughProfile Write(
        HidDeviceInfo info,
        ReadOnlySpan<byte> descriptor,
        AppPaths paths,
        ProfileCatalog? catalog = null)
    {
        Directory.CreateDirectory(paths.DevicesRoot);
        Directory.CreateDirectory(paths.MappingsRoot);
        var deviceId = AllocateDeviceId(info, catalog, paths.DevicesRoot);
        var mappingId = AllocateMappingId(deviceId, catalog, paths.MappingsRoot);
        var devicePath = Path.Combine(paths.DevicesRoot, deviceId + ".json");
        var mappingPath = Path.Combine(paths.MappingsRoot, mappingId + ".json");
        var deviceJson = BuildDeviceJson(info, descriptor, deviceId);
        var mappingJson = BuildMappingJson(deviceId, mappingId);

        File.WriteAllText(devicePath, deviceJson + Environment.NewLine, new UTF8Encoding(false));
        File.WriteAllText(mappingPath, mappingJson + Environment.NewLine, new UTF8Encoding(false));
        return new GeneratedPassthroughProfile(deviceId, mappingId, devicePath, mappingPath);
    }

    private static string[] HexLines(ReadOnlySpan<byte> bytes)
    {
        const int perLine = 16;
        var lines = new List<string>((bytes.Length + perLine - 1) / perLine);
        for (var i = 0; i < bytes.Length; i += perLine)
        {
            var count = Math.Min(perLine, bytes.Length - i);
            var line = new StringBuilder(count * 3 - 1);
            for (var j = 0; j < count; j++)
            {
                if (j > 0)
                    line.Append(' ');
                line.Append(bytes[i + j].ToString("x2", CultureInfo.InvariantCulture));
            }

            lines.Add(line.ToString());
        }

        return [.. lines];
    }
}
