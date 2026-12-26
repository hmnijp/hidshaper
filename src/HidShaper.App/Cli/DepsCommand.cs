using HidShaper.Core.Dependencies;

namespace HidShaper.Cli;

internal static class DepsCommand
{
    public static int Run(IReadOnlyList<string> args)
    {
        if (args.Count > 0 && args[0] is "-h" or "--help")
        {
            PrintUsage();
            return 0;
        }

        if (args.Count > 0)
        {
            Console.Error.WriteLine($"error: unknown argument '{args[0]}'");
            PrintUsage();
            return 1;
        }

        var statuses = DependencyChecker.CheckRuntimeDependencies();
        var rows = statuses.Select(s => (IReadOnlyList<string>)
        [
            s.Name,
            s.Summary,
            DependencyChecker.Format(s.MinimumVersion),
            s.WingetId,
        ]).ToList();
        Table.Print(Console.Out, ["NAME", "STATUS", "MIN", "WINGET"], rows);
        Console.WriteLine();
        foreach (var status in statuses)
        {
            Console.WriteLine($"{status.Name}: {status.InstallCommand}");
            Console.WriteLine($"  homepage: {status.HomepageUrl}");
            Console.WriteLine($"  download: {status.DownloadUrl}");
            Console.WriteLine($"  releases: {status.ReleaseUrl}");
        }

        return 0;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("usage: hidshaper deps");
        Console.WriteLine();
        Console.WriteLine("  Checks external dependencies (usbip-win2, HidHide), prints versions and install hints.");
    }
}
