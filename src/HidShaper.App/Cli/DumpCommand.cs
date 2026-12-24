using System.Diagnostics;
using System.Globalization;
using System.Text;
using HidShaper.Core.Profiles;
using HidShaper.Core.Sources;

namespace HidShaper.Cli;

internal static class DumpCommand
{
    public static int Run(IReadOnlyList<string> args, string? profilesDir)
    {
        string? deviceId = null;
        double seconds = 0;
        var max = 0;
        string? outPath = null;
        var quiet = false;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "-h" or "--help":
                    PrintUsage();
                    return 0;

                case "--quiet":
                    quiet = true;
                    break;

                case "--seconds":
                    if (!TryValue(args, ref i, out var s) || !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) || seconds < 0)
                    {
                        Console.Error.WriteLine("error: --seconds expects a non-negative number");
                        return 1;
                    }

                    break;

                case "--max":
                    if (!TryValue(args, ref i, out var m) || !int.TryParse(m, NumberStyles.None, CultureInfo.InvariantCulture, out max) || max <= 0)
                    {
                        Console.Error.WriteLine("error: --max expects a positive integer");
                        return 1;
                    }

                    break;

                case "--out":
                    if (!TryValue(args, ref i, out var o) || o.Length == 0)
                    {
                        Console.Error.WriteLine("error: --out expects a file path");
                        return 1;
                    }

                    outPath = o;
                    break;

                default:
                    if (arg.StartsWith('-'))
                    {
                        Console.Error.WriteLine($"error: unknown option '{arg}'");
                        return 1;
                    }

                    if (deviceId is not null)
                    {
                        Console.Error.WriteLine($"error: unexpected argument '{arg}'");
                        return 1;
                    }

                    deviceId = arg;
                    break;
            }
        }

        if (deviceId is null)
        {
            PrintUsage();
            return 1;
        }

        var catalog = CommandSupport.Load(profilesDir);
        CommandSupport.PrintLoadProblems(catalog);
        if (!catalog.Devices.TryGetValue(deviceId, out var entry))
        {
            var available = catalog.Devices.Values
                .Where(e => e.Document.Source is not null)
                .Select(e => e.Id)
                .OrderBy(x => x, StringComparer.Ordinal);
            Console.Error.WriteLine($"error: unknown source device '{deviceId}' (available: {string.Join(", ", available)})");
            return 1;
        }

        var problems = ProfileValidator.ValidateDevice(entry).Where(p => p.Severity == ProblemSeverity.Error).ToList();
        if (problems.Count > 0)
        {
            foreach (var p in problems)
                Console.Error.WriteLine($"error: {p}");
            return 1;
        }

        ISourceDevice source;
        try
        {
            source = SourceFactory.Create(entry.Document);
        }
        catch (ProfileException ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }

        using (source)
        {
            try
            {
                source.Open();
            }
            catch (IOException ex)
            {
                Console.Error.WriteLine("error: " + ex.Message);
                return 1;
            }

            using var cts = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };
            Console.CancelKeyPress += onCancel;

            StreamWriter? file = null;
            try
            {
                if (outPath is not null)
                {
                    file = new StreamWriter(outPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
                    file.WriteLine(DumpFile.FormatHeader(entry.Document.Id, DateTimeOffset.Now));
                }

                if (!quiet)
                    Console.WriteLine($"dumping {source.Description}{(outPath is null ? "" : $" -> {outPath}")}; Ctrl+C to stop");

                var start = Stopwatch.GetTimestamp();
                var buffer = new byte[128];
                var count = 0;
                while (!cts.IsCancellationRequested)
                {
                    if (max > 0 && count >= max)
                        break;
                    if (seconds > 0 && Stopwatch.GetElapsedTime(start).TotalSeconds >= seconds)
                        break;

                    if (source.Read(buffer, 50, out var length) != SourceReadResult.Report)
                        continue;

                    var t = Stopwatch.GetElapsedTime(start).TotalSeconds;
                    var data = buffer.AsSpan(0, length);
                    if (!quiet)
                        Console.WriteLine(DumpFile.FormatConsole(t, data));
                    file?.WriteLine(DumpFile.FormatReport(t, data));
                    count++;
                }

                var elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
                var saved = outPath is null ? "" : $", saved: {outPath}";
                Console.WriteLine($"reports: {count}, duration: {elapsed.ToString("0.000", CultureInfo.InvariantCulture)}s{saved}");
                return 0;
            }
            catch (IOException ex)
            {
                Console.Error.WriteLine("error: " + ex.Message);
                return 1;
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
                file?.Dispose();
            }
        }
    }

    private static bool TryValue(IReadOnlyList<string> args, ref int i, out string value)
    {
        if (i + 1 >= args.Count)
        {
            value = "";
            return false;
        }

        value = args[++i];
        return true;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("usage: hidshaper dump <device-id> [--seconds N] [--max N] [--out FILE] [--quiet]");
        Console.WriteLine();
        Console.WriteLine("  Reads raw HID input reports from a device's 'source' block (see 'devices show <id>').");
        Console.WriteLine("  --seconds N   stop after N seconds (default: until Ctrl+C)");
        Console.WriteLine("  --max N       stop after N reports");
        Console.WriteLine("  --out FILE    also write a JSON Lines dump (for 'hidshaper replay')");
        Console.WriteLine("  --quiet       do not echo reports to the console");
    }
}
