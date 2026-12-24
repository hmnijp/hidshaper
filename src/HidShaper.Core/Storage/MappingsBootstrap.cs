using System.Reflection;
using System.Text;

namespace HidShaper.Core.Storage;

/// <summary>
/// Extracts built-in default mappings (devices/profiles/schemas/known-devices) embedded in the
/// executable into the write root's mappings directory when no mappings are available.
/// </summary>
public static class MappingsBootstrap
{
    public const string ResourcePrefix = "HidShaper.Mappings.";

    /// <summary>Extracts all resources of the given assembly whose names start with the prefix.</summary>
    public static int ExtractEmbedded(Assembly assembly, string resourcePrefix, string targetRoot, Action<string>? warning = null)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(resourcePrefix, StringComparison.Ordinal))
                continue;
            var relative = name[resourcePrefix.Length..].Replace('\\', '/').TrimStart('/');
            if (relative.Length == 0)
                continue;
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null)
            {
                warning?.Invoke($"embedded mapping resource '{name}' cannot be opened");
                continue;
            }

            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            files[relative] = memory.ToArray();
        }

        return ExtractFiles(files, targetRoot, warning);
    }

    /// <summary>Writes the given relative-path -> content map without overwriting existing files.</summary>
    public static int ExtractFiles(IReadOnlyDictionary<string, byte[]> files, string targetRoot, Action<string>? warning = null)
    {
        var root = Path.GetFullPath(targetRoot);
        var rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                         + Path.DirectorySeparatorChar;
        var written = 0;
        foreach (var (relative, data) in files.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var rel = relative.Replace('\\', '/').TrimStart('/');
            if (rel.Length == 0 || rel.Split('/').Any(part => part is "" or "." or ".."))
            {
                warning?.Invoke($"skipping unsafe embedded mapping path '{relative}'");
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                warning?.Invoke($"skipping embedded mapping outside target root: '{relative}'");
                continue;
            }

            if (File.Exists(target))
                continue;
            try
            {
                var directory = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                File.WriteAllBytes(target, data);
                written++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                warning?.Invoke($"cannot extract embedded mapping '{relative}': {ex.Message}");
            }
        }

        return written;
    }

    public static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
