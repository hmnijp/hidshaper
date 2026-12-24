using System.Diagnostics;
using System.Globalization;
using HidShaper.Core.Sources;

namespace HidShaper.Cli;

internal static class ReplayCommand
{
    public static int Run(IReadOnlyList<string> args)
    {
        string? path = null;
        var fast = false;
        var quiet = false;

        foreach (var arg in args)
        {
            switch (arg)
            {
                case "-h" or "--help":
                    PrintUsage();
                    return 0;
                case "--fast":
                    fast = true;
                    break;
                case "--quiet":
                    quiet = true;
                    break;
                default:
                    if (arg.StartsWith('-'))
                    {
                        Console.Error.WriteLine($"error: unknown option '{arg}'");
                        return 1;
                    }

                    if (path is not null)
                    {
                        Console.Error.WriteLine($"error: unexpected argument '{arg}'");
                        return 1;
                    }

                    path = arg;
                    break;
            }
        }

        if (path is null)
        {
            PrintUsage();
            return 1;
        }

        DumpFile.DumpContent content;
        try
        {
            content = DumpFile.Read(path);
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }

        if (content.Header is { } header)
            Console.WriteLine($"dump: device={header.Device} start={header.Start:O} reports={content.Entries.Count}");

        var count = 0;
        if (fast)
        {
            foreach (var entry in content.Entries)
            {
                if (!quiet)
                    Console.WriteLine(DumpFile.FormatConsole(entry.T, entry.Data));
                count++;
            }

            Console.WriteLine($"replayed {count} reports");
            return 0;
        }

        using var source = new ReplaySourceDevice(content.Entries, $"replay \"{Path.GetFileName(path)}\"");
        source.Open();
        var buffer = new byte[128];
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            var result = source.Read(buffer, 50, out var length);
            if (result == SourceReadResult.End)
                break;
            if (result != SourceReadResult.Report)
                continue;
            if (!quiet)
                Console.WriteLine(DumpFile.FormatConsole(Stopwatch.GetElapsedTime(start).TotalSeconds, buffer.AsSpan(0, length)));
            count++;
        }

        var elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
        Console.WriteLine($"replayed {count} reports in {elapsed.ToString("0.000", CultureInfo.InvariantCulture)}s");
        return 0;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("usage: hidshaper replay <dump-file> [--fast] [--quiet]");
        Console.WriteLine();
        Console.WriteLine("  Prints reports from a 'hidshaper dump --out' file; without --fast the original timestamps are reproduced.");
    }
}
