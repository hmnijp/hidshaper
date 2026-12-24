using HidShaper.Core.Dependencies;
using HidShaper.Core.Profiles;

namespace HidShaper.Cli;

internal static class CommandSupport
{
    public static ProfileCatalog Load(string? explicitDir)
    {
        if (!string.IsNullOrWhiteSpace(explicitDir))
            return ProfileLoader.Load(Path.GetFullPath(explicitDir));

        var roots = ProfileLocator.FindRoots();
        if (roots.Count == 0)
            throw new ProfileException("cannot find the profiles directory: pass --profiles <dir> or set HIDSHAPER_PROFILES");
        return ProfileLoader.LoadMany(roots);
    }

    public static void PrintLoadProblems(ProfileCatalog catalog)
    {
        foreach (var p in catalog.Problems)
            Console.Error.WriteLine($"warning: {p}");
    }

    public static string DescribeDependency(DependencyStatus status) =>
        $"{status.Name}: {status.Summary}; minimum {DependencyChecker.Format(status.MinimumVersion)}; " +
        $"install with: {status.InstallCommand} (or {status.ReleaseUrl})";

    public static void PrintDependencyWarnings(TextWriter writer, bool includeHidHide)
    {
        foreach (var status in DependencyChecker.CheckRuntimeDependencies())
        {
            if (status.Kind == DependencyKind.HidHide && !includeHidHide)
                continue;
            if (status.NeedsAttention)
                writer.WriteLine("warning: " + DescribeDependency(status));
        }
    }

    public static string Role(DeviceDocument d)
    {
        var roles = new List<string>();
        if (d.Source is not null)
            roles.Add("source");
        if (d.Target is not null)
            roles.Add("target");
        return string.Join('+', roles);
    }

    public static string DeviceTitle(DeviceDocument d) =>
        string.IsNullOrWhiteSpace(d.Label) ? d.Id : $"{d.Id} ({d.Label})";
}
