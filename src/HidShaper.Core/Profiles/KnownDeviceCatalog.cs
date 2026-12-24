using System.Text.Json;
using System.Text.Json.Serialization;
using HidShaper.Core.Sources.Hid;

namespace HidShaper.Core.Profiles;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class KnownDevicesDocument
{
    public int SchemaVersion { get; init; } = 1;
    public KnownDeviceDocument[] Devices { get; init; } = [];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class KnownDeviceDocument
{
    public string Vid { get; init; } = "";
    public string Pid { get; init; } = "";
    public string? Vendor { get; init; }
    public string? Product { get; init; }
    public string? Family { get; init; }
    public string? Note { get; init; }
}

/// <summary>Commercial names for known VID/PID pairs (receivers, CAD devices, joysticks, ...).</summary>
public sealed record KnownDevice(ushort VendorId, ushort ProductId, string? Vendor, string? Product, string? Family, string? Note)
{
    public string Key => $"{VendorId:X4}:{ProductId:X4}";
}

/// <summary>
/// Loads <c>known-devices.json</c> from profile roots (built-in + user, earlier root wins).
/// Known devices are optional metadata: missing files are ignored, invalid entries are reported.
/// </summary>
public sealed class KnownDeviceCatalog
{
    public const string FileName = "known-devices.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private readonly Dictionary<(ushort Vid, ushort Pid), KnownDevice> _devices;

    private KnownDeviceCatalog(Dictionary<(ushort Vid, ushort Pid), KnownDevice> devices, IReadOnlyList<ProfileProblem> problems)
    {
        _devices = devices;
        Problems = problems;
    }

    public static KnownDeviceCatalog Empty { get; } = new([], []);

    public IReadOnlyList<ProfileProblem> Problems { get; }

    public int Count => _devices.Count;

    public KnownDevice? Find(ushort vendorId, ushort productId) =>
        _devices.TryGetValue((vendorId, productId), out var device) ? device : null;

    public static KnownDeviceCatalog Load(IReadOnlyList<string> profileRoots)
    {
        var devices = new Dictionary<(ushort, ushort), KnownDevice>();
        var problems = new List<ProfileProblem>();

        foreach (var root in profileRoots)
        {
            var path = Path.Combine(root, FileName);
            if (!File.Exists(path))
                continue;

            KnownDevicesDocument? document;
            try
            {
                document = JsonSerializer.Deserialize<KnownDevicesDocument>(File.ReadAllText(path), JsonOptions);
            }
            catch (JsonException ex)
            {
                var where = ex.Path is null or "$" ? "" : ex.Path;
                var loc = ex.LineNumber is { } line ? $"line {line + 1}, pos {ex.BytePositionInLine + 1}: " : "";
                problems.Add(new ProfileProblem(FileName, where, $"{loc}{ex.Message} ({path})"));
                continue;
            }
            catch (IOException ex)
            {
                problems.Add(new ProfileProblem(FileName, "", ex.Message));
                continue;
            }

            if (document is null)
            {
                problems.Add(new ProfileProblem(FileName, "", $"file is empty ({path})"));
                continue;
            }

            if (document.SchemaVersion != 1)
            {
                problems.Add(new ProfileProblem(FileName, "schemaVersion",
                    $"unsupported schema version {document.SchemaVersion} (expected 1)"));
                continue;
            }

            for (var i = 0; i < document.Devices.Length; i++)
            {
                var entry = document.Devices[i];
                var where = $"devices[{i}]";
                if (!HexUtil.TryParseUInt16(entry.Vid, out var vid))
                {
                    problems.Add(new ProfileProblem(FileName, $"{where}.vid", $"'{entry.Vid}' is not a 16-bit hex value"));
                    continue;
                }

                if (!HexUtil.TryParseUInt16(entry.Pid, out var pid))
                {
                    problems.Add(new ProfileProblem(FileName, $"{where}.pid", $"'{entry.Pid}' is not a 16-bit hex value"));
                    continue;
                }

                var known = new KnownDevice(vid, pid, Clean(entry.Vendor), Clean(entry.Product), Clean(entry.Family), Clean(entry.Note));
                if (devices.TryGetValue((vid, pid), out var existing))
                {
                    problems.Add(new ProfileProblem(FileName, $"{where}.vid:{entry.Vid}:{entry.Pid}",
                        $"duplicate known device {known.Key} in {path}; keeping {existing.Key} from an earlier root",
                        ProblemSeverity.Warning));
                    continue;
                }

                devices[(vid, pid)] = known;
            }
        }

        return new KnownDeviceCatalog(devices, problems);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
