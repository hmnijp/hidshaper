using HidShaper.Core.Profiles;

namespace HidShaper.Cli;

internal static class Program
{
    internal static int Run(string[] args)
    {
        // Global options come before the command; everything after the command belongs to it.
        string? profilesDir = null;
        var first = 0;
        for (; first < args.Length; first++)
        {
            var arg = args[first];
            if (arg == "--profiles")
            {
                if (first + 1 >= args.Length)
                {
                    Console.Error.WriteLine("error: --profiles requires a directory");
                    return 1;
                }

                profilesDir = args[++first];
            }
            else if (arg.StartsWith("--profiles=", StringComparison.Ordinal))
            {
                profilesDir = arg["--profiles=".Length..];
            }
            else if (arg is "-h" or "--help" or "/?")
            {
                PrintUsage(Console.Out);
                return 0;
            }
            else if (arg == "--version")
            {
                Console.WriteLine(HidShaper.Core.AppVersion.CurrentText);
                return 0;
            }
            else if (arg.StartsWith('-'))
            {
                Console.Error.WriteLine($"error: unknown option '{arg}'");
                return 1;
            }
            else
            {
                break;
            }
        }

        if (first >= args.Length)
        {
            PrintUsage(Console.Out);
            return 0;
        }

        var command = args[first];
        var rest = args.Skip(first + 1).ToList();
        try
        {
            return command switch
            {
                "devices" => DevicesCommand.Run(rest, profilesDir),
                "profiles" => ProfilesCommand.Run(rest, profilesDir),
                "dump" => DumpCommand.Run(rest, profilesDir),
                "replay" => ReplayCommand.Run(rest),
                "run" => RunCommand.Run(rest, profilesDir),
                "measure" => MeasureCommand.Run(rest, profilesDir),
                "deps" => DepsCommand.Run(rest),
                "help" => Help(),
                _ => Unknown(command),
            };
        }
        catch (ProfileException ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 2;
        }
    }

    private static int Help()
    {
        PrintUsage(Console.Out);
        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"error: unknown command '{command}'");
        PrintUsage(Console.Error);
        return 1;
    }

    private static void PrintUsage(TextWriter w)
    {
        w.WriteLine("hidshaper - universal HID translator & USB/IP emulator");
        w.WriteLine();
        w.WriteLine("usage:");
        w.WriteLine("  hidshaper [--profiles <dir>] profiles list");
        w.WriteLine("  hidshaper [--profiles <dir>] profiles show <id>");
        w.WriteLine("  hidshaper [--profiles <dir>] profiles validate");
        w.WriteLine("  hidshaper [--profiles <dir>] devices list");
        w.WriteLine("  hidshaper [--profiles <dir>] devices show <id>");
        w.WriteLine("  hidshaper [--profiles <dir>] devices detect [--all]");
        w.WriteLine("  hidshaper [--profiles <dir>] devices descriptor <source-device-id> [--id <new-device-id>]");
        w.WriteLine("  hidshaper [--profiles <dir>] dump <device-id> [--seconds N] [--max N] [--out FILE] [--quiet]");
        w.WriteLine("  hidshaper replay <dump-file> [--fast] [--quiet]");
        w.WriteLine("  hidshaper [--profiles <dir>] run <profile-id> [--port N] [--attach] [--stats] [--trace [FILE]] [--log FILE]");
        w.WriteLine("  hidshaper [--profiles <dir>] measure <profile-id> [--seconds N] [--port N] [--replay FILE] [--log FILE]");
        w.WriteLine("  hidshaper deps");
        w.WriteLine();
        w.WriteLine("options:");
        w.WriteLine("  --profiles <dir>  mappings directory with profiles/ and devices/ (default: ./mappings next to the exe or in the repo)");
        w.WriteLine("  --version         print version");
        w.WriteLine("  -h, --help        print this help");
        w.WriteLine();
        w.WriteLine("environment:");
        w.WriteLine("  HIDSHAPER_PROFILES  default profiles directory");
    }
}
