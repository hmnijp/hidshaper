using System.Globalization;
using HidShaper.App;
using HidShaper.Core.Profiles;
using HidShaper.Core.Sources;

namespace HidShaper.Cli;

internal static class ProfilesCommand
{
    public static int Run(IReadOnlyList<string> args, string? profilesDir)
    {
        if (args.Count == 0)
        {
            PrintUsage();
            return 1;
        }

        if (args[0] is "-h" or "--help")
        {
            PrintUsage();
            return 0;
        }

        var catalog = CommandSupport.Load(profilesDir);
        if (args[0] != "validate")
            CommandSupport.PrintLoadProblems(catalog);

        return args[0] switch
        {
            "list" => List(catalog),
            "show" => Show(catalog, args.Skip(1).ToList()),
            "validate" => Validate(catalog),
            _ => Unknown(args[0]),
        };
    }

    private static int List(ProfileCatalog catalog)
    {
        var rows = catalog.Mappings.Values
            .OrderBy(e => e.Id, StringComparer.Ordinal)
            .Select(e =>
            {
                var m = e.Document;
                var mode = "invalid";
                DeviceEntry? t = null;
                var toOk = string.IsNullOrWhiteSpace(m.To) || catalog.Devices.TryGetValue(m.To!, out t);
                if (toOk
                    && catalog.Devices.TryGetValue(m.From, out var f)
                    && ProfileValidator.TryResolveMode(f.Document, t?.Document, m.Mode, out var resolved, out _, m))
                    mode = resolved.ToString().ToLowerInvariant();
                return (IReadOnlyList<string>)[e.Id, mode, m.From, m.To ?? "", m.Label ?? ""];
            })
            .ToList();
        Table.Print(Console.Out, ["ID", "MODE", "FROM", "TO", "LABEL"], rows);
        return 0;
    }

    private static int Show(ProfileCatalog catalog, IReadOnlyList<string> args)
    {
        if (args.Count != 1)
        {
            Console.Error.WriteLine("error: usage: hidshaper profiles show <id>");
            return 1;
        }

        var id = args[0];
        if (!catalog.Mappings.TryGetValue(id, out var entry))
        {
            var available = catalog.Mappings.Count == 0 ? "(none)" : string.Join(", ", catalog.Mappings.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Console.Error.WriteLine($"error: unknown profile '{id}' (available: {available})");
            return 1;
        }

        var problems = ModuleCatalog.ValidateForMapping(catalog, entry);
        foreach (var p in problems)
            Console.Error.WriteLine($"{(p.Severity == ProblemSeverity.Error ? "error" : "warning")}: {p}");
        if (problems.Any(p => p.Severity == ProblemSeverity.Error))
            return 1;

        var r = ModuleCatalog.Resolve(catalog, id);
        var w = Console.Out;
        w.WriteLine($"profile:  {r.Id}");
        w.WriteLine($"label:    {r.Label ?? ""}");
        w.WriteLine($"mode:     {r.Mode.ToString().ToLowerInvariant()} (declared {entry.Document.Mode})");
        if (r.UsesRolePrefixes)
        {
            w.WriteLine("from:");
            foreach (var role in r.SourceRoles)
                w.WriteLine($"  {role.Role}: {DeviceLine(role.Entry)}");
        }
        else
        {
            w.WriteLine($"from:     {DeviceLine(r.FromEntry)}");
        }

        w.WriteLine($"to:       {(r.ToEntry is null ? "(none)" : DeviceLine(r.ToEntry))}");

        var description = ProfileDescriber.Describe(r);
        if (description.IsMonitor)
        {
            w.WriteLine("monitor:  raw reports are dumped; no target device is emulated");
            PrintTiming(w, r.Timing);
            return 0;
        }

        foreach (var section in description.Sections)
        {
            w.WriteLine($"{section.Title.ToLowerInvariant()} ({section.Rows.Count}):");
            w.WriteLine("  " + string.Join(" | ", section.Columns));
            foreach (var row in section.Rows)
                w.WriteLine("  " + string.Join(" | ", row));
        }

        PrintTiming(w, r.Timing);
        return 0;
    }

    private static void PrintTiming(TextWriter w, TimingBlock t)
    {
        var parts = new List<string>
        {
            $"reportIntervalMs={t.ReportIntervalMs.ToString(CultureInfo.InvariantCulture)}",
            $"longPressMs={t.LongPressMs.ToString(CultureInfo.InvariantCulture)}",
            $"shortPulseMs={t.ShortPulseMs.ToString(CultureInfo.InvariantCulture)}",
        };
        if (t.RelativeDecayMs > 0)
            parts.Add($"relativeDecayMs={t.RelativeDecayMs.ToString(CultureInfo.InvariantCulture)}");
        w.WriteLine("timing:      " + string.Join(" ", parts));
    }

    private static string DeviceLine(DeviceEntry entry)
    {
        var d = entry.Document;
        var label = string.IsNullOrWhiteSpace(d.Label) ? "" : $" ({d.Label})";
        string transport;
        if (d.Target is { } pr)
            transport = $"usbip {pr.Vid.ToUpperInvariant()}:{pr.Pid.ToUpperInvariant()}";
        else if (d.Source is { } rd)
            transport = SourceFactory.Describe(rd);
        else
            transport = "?";
        return $"{d.Id}{label} [{transport}]";
    }

    private static int Validate(ProfileCatalog catalog)
    {
        var report = ModuleCatalog.Validate(catalog);
        foreach (var p in report.Problems)
            Console.WriteLine($"{(p.Severity == ProblemSeverity.Error ? "error" : "warning")}: {p}");

        var summary = $"{catalog.Devices.Count} devices, {catalog.Mappings.Count} profiles, {report.ErrorCount} errors, {report.WarningCount} warnings";
        if (report.HasErrors)
        {
            Console.WriteLine($"FAILED: {summary}");
            return 1;
        }

        Console.WriteLine($"OK: {summary}");
        return 0;
    }

    private static int Unknown(string subcommand)
    {
        Console.Error.WriteLine($"error: unknown profiles subcommand '{subcommand}'");
        PrintUsage();
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("usage: hidshaper profiles list");
        Console.WriteLine("       hidshaper profiles show <id>");
        Console.WriteLine("       hidshaper profiles validate");
    }
}
