using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using HidShaper.Core.Storage;

namespace HidShaper.Core.Profiles;

/// <summary>Reads mappings/devices/*.json and mappings/profiles/*.json into a catalog.</summary>
public static class ProfileLoader
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static readonly JsonSerializerOptions RawJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static ProfileCatalog Load(string root) => LoadMany([root]);

    /// <summary>
    /// Loads several profile roots into one catalog. Earlier roots have priority on duplicate
    /// ids; conflicts are reported as warnings. Optional roots that do not exist (for example
    /// %LOCALAPPDATA% before the first generated profile) are skipped.
    /// </summary>
    public static ProfileCatalog LoadMany(IReadOnlyList<string> roots, Action<string>? warning = null)
    {
        var fullRoots = roots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (fullRoots.Count == 0)
            fullRoots.Add(Path.GetFullPath(Directory.GetCurrentDirectory()));

        var problems = new List<ProfileProblem>();
        var devices = new Dictionary<string, DeviceEntry>(StringComparer.Ordinal);
        var mappings = new Dictionary<string, MappingEntry>(StringComparer.Ordinal);
        var loaded = new List<string>();

        for (var rootIndex = 0; rootIndex < fullRoots.Count; rootIndex++)
        {
            var root = fullRoots[rootIndex];
            var primary = rootIndex == 0;
            var hasProfileDirs = Directory.Exists(Path.Combine(root, "devices"))
                                 || Directory.Exists(Path.Combine(root, "profiles"));
            if (!Directory.Exists(root))
            {
                if (fullRoots.Count == 1)
                    problems.Add(new ProfileProblem(root, "", "profiles directory not found"));
                continue;
            }

            if (!primary && !hasProfileDirs)
                continue;

            loaded.Add(root);
            foreach (var (path, display) in JsonFiles(Path.Combine(root, "devices"), "devices", optional: !primary, problems))
            {
                var (doc, raw) = ReadFile<DeviceDocument>(path, display, problems);
                if (doc is null)
                    continue;

                var id = string.IsNullOrWhiteSpace(doc.Id) ? Path.GetFileNameWithoutExtension(path) : doc.Id;
                if (devices.TryGetValue(id, out var existing))
                {
                    var message = $"duplicate device id '{id}' in {display} ({root}); keeping {existing.File}";
                    problems.Add(new ProfileProblem(display, "id", message, ProblemSeverity.Warning));
                    warning?.Invoke(message);
                    continue;
                }

                devices[id] = new DeviceEntry(doc.Id, display, doc, raw);
            }

            foreach (var (path, display) in JsonFiles(Path.Combine(root, "profiles"), "profiles", optional: !primary, problems))
            {
                var (doc, raw) = ReadFile<MappingDocument>(path, display, problems);
                if (doc is null)
                    continue;

                var id = string.IsNullOrWhiteSpace(doc.Id) ? Path.GetFileNameWithoutExtension(path) : doc.Id;
                if (mappings.TryGetValue(id, out var existing))
                {
                    var message = $"duplicate profile id '{id}' in {display} ({root}); keeping {existing.File}";
                    problems.Add(new ProfileProblem(display, "id", message, ProblemSeverity.Warning));
                    warning?.Invoke(message);
                    continue;
                }

                mappings[id] = new MappingEntry(doc.Id, display, doc, raw);
            }
        }

        var primaryRoot = loaded.Count > 0 ? loaded[0] : fullRoots[0];
        return new ProfileCatalog(primaryRoot, devices, mappings, problems, loaded.Count > 0 ? loaded : fullRoots);
    }

    private static IEnumerable<(string Path, string Display)> JsonFiles(
        string dir, string displayDir, bool optional, List<ProfileProblem> problems)
    {
        if (!Directory.Exists(dir))
        {
            if (!optional)
                problems.Add(new ProfileProblem(displayDir, "", "directory not found"));
            yield break;
        }

        var files = Directory.GetFiles(dir, "*.json")
            .Where(f => !f.EndsWith(".schema.json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files.Count == 0)
        {
            if (!optional)
                problems.Add(new ProfileProblem(displayDir, "", "no *.json files"));
            yield break;
        }

        foreach (var file in files)
            yield return (file, displayDir + "/" + Path.GetFileName(file));
    }

    private static (T? Document, JsonObject? Raw) ReadFile<T>(string path, string display, List<ProfileProblem> problems) where T : class
    {
        try
        {
            var text = File.ReadAllText(path);
            var doc = JsonSerializer.Deserialize<T>(text, JsonOptions);
            if (doc is null)
            {
                problems.Add(new ProfileProblem(display, "", "file is empty"));
                return (null, null);
            }

            var node = JsonNode.Parse(
                text,
                nodeOptions: new JsonNodeOptions { PropertyNameCaseInsensitive = false },
                documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
            return (doc, node as JsonObject);
        }
        catch (JsonException ex)
        {
            var where = ex.Path is null or "$" ? "" : ex.Path;
            var loc = ex.LineNumber is { } line ? $"line {line + 1}, pos {ex.BytePositionInLine + 1}: " : "";
            problems.Add(new ProfileProblem(display, where, loc + ex.Message));
            return (null, null);
        }
        catch (IOException ex)
        {
            problems.Add(new ProfileProblem(display, "", ex.Message));
            return (null, null);
        }
    }
}

/// <summary>Finds the default profiles directories (portable/system roots, exe-adjacent, repo root).</summary>
public static class ProfileLocator
{
    public const string DirectoryName = "mappings";

    /// <summary>Single directory override from HIDSHAPER_PROFILES, or the default search result.</summary>
    public static string? FindDefault()
    {
        var env = Environment.GetEnvironmentVariable("HIDSHAPER_PROFILES");
        if (!string.IsNullOrWhiteSpace(env))
        {
            if (Directory.Exists(Path.Combine(env, "devices")))
                return Path.GetFullPath(env);
            var nested = Path.Combine(env, DirectoryName);
            if (Directory.Exists(Path.Combine(nested, "devices")))
                return Path.GetFullPath(nested);
        }

        var baseDir = AppContext.BaseDirectory;
        var local = Path.Combine(baseDir, DirectoryName);
        if (Directory.Exists(Path.Combine(local, "devices")))
            return Path.GetFullPath(local);

        for (var dir = new DirectoryInfo(baseDir); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, DirectoryName);
            if (Directory.Exists(Path.Combine(candidate, "devices")))
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// Profile roots for the application: HIDSHAPER_PROFILES override, otherwise both the
    /// portable application root and %LOCALAPPDATA% in precedence order.
    /// </summary>
    public static List<string> FindRoots()
    {
        var env = Environment.GetEnvironmentVariable("HIDSHAPER_PROFILES");
        if (!string.IsNullOrWhiteSpace(env))
        {
            var single = FindDefault();
            return single is null ? [Path.GetFullPath(env)] : [single];
        }

        var paths = AppPaths.Current;
        var roots = paths.ProfileRoots
            .Where(r => Directory.Exists(Path.Combine(r, "devices")) || Directory.Exists(Path.Combine(r, "profiles")))
            .ToList();
        if (roots.Count > 0)
            return roots.Select(Path.GetFullPath).ToList();

        var fallback = FindDefault();
        return fallback is null ? [Path.GetFullPath(roots.Count > 0 ? roots[0] : Path.Combine(paths.AppRoot, DirectoryName))] : [fallback];
    }
}
