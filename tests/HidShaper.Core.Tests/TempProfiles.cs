using HidShaper.Core.Profiles;

namespace HidShaper.Core.Tests;

/// <summary>Copies the repo profiles into a temp dir so tests can mutate them freely.</summary>
internal sealed class TempProfiles : IDisposable
{
    private static readonly string SourceRoot = ProfileLocator.FindDefault()
        ?? throw new InvalidOperationException("profiles directory not found");

    public TempProfiles()
    {
        Root = Path.Combine(Path.GetTempPath(), "hidshaper-tests-" + Guid.NewGuid().ToString("N"));
        CopyDirectory(SourceRoot, Root);
    }

    public string Root { get; }

    public string PathOf(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    public TempProfiles Replace(string relative, string oldValue, string newValue)
    {
        var path = PathOf(relative);
        var text = File.ReadAllText(path);
        if (!text.Contains(oldValue, StringComparison.Ordinal))
            throw new InvalidOperationException($"'{oldValue}' not found in {relative}");
        File.WriteAllText(path, text.Replace(oldValue, newValue, StringComparison.Ordinal));
        return this;
    }

    public TempProfiles Add(string relative, string content)
    {
        var path = PathOf(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return this;
    }

    public ProfileCatalog Load() => ProfileLoader.Load(Root);

    public ValidationReport Validate(IReadOnlyList<ProfileModuleDefinition>? modules = null) =>
        ProfileValidator.Validate(Load(), modules);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var dir in Directory.GetDirectories(from))
            CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
