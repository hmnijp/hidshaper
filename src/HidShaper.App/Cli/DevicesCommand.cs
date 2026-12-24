using System.Diagnostics;
using System.Globalization;
using HidShaper.Core.Profiles;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Storage;

namespace HidShaper.Cli;

internal static class DevicesCommand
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
        CommandSupport.PrintLoadProblems(catalog);
        return args[0] switch
        {
            "list" => List(catalog),
            "show" => Show(catalog, args.Skip(1).ToList()),
            "detect" => Detect(catalog, args.Skip(1).ToList()),
            "descriptor" => Descriptor(catalog, args.Skip(1).ToList()),
            "scan" => Scan(catalog, args.Skip(1).ToList()),
            _ => Unknown(args[0]),
        };
    }

    private static int Scan(ProfileCatalog catalog, IReadOnlyList<string> args)
    {
        string? selector = null;
        string? newId = null;
        string? label = null;
        var seconds = 15;
        var force = false;
        var verbose = false;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--id":
                    if (i + 1 >= args.Count || args[i + 1].Length == 0)
                    {
                        Console.Error.WriteLine("error: --id expects a device id");
                        return 1;
                    }

                    newId = args[++i];
                    break;

                case "--label":
                    if (i + 1 >= args.Count || args[i + 1].Length == 0)
                    {
                        Console.Error.WriteLine("error: --label expects a text");
                        return 1;
                    }

                    label = args[++i];
                    break;

                case "--seconds":
                    if (i + 1 >= args.Count ||
                        !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out seconds) ||
                        seconds is < 1 or > 600)
                    {
                        Console.Error.WriteLine("error: --seconds expects an integer between 1 and 600");
                        return 1;
                    }

                    i++;
                    break;

                case "--force":
                    force = true;
                    break;

                case "--verbose":
                    verbose = true;
                    break;

                default:
                    if (arg.StartsWith('-'))
                    {
                        Console.Error.WriteLine($"error: unknown option '{arg}'");
                        return 1;
                    }

                    if (selector is not null)
                    {
                        Console.Error.WriteLine($"error: unexpected argument '{arg}'");
                        return 1;
                    }

                    selector = arg;
                    break;
            }
        }

        if (selector is null)
        {
            Console.Error.WriteLine("error: usage: hidshaper devices scan <selector> [--id <device-id>] [--label <text>] [--seconds N] [--force] [--verbose]");
            return 1;
        }

        HidDeviceInfo info;
        try
        {
            if (catalog.Devices.TryGetValue(selector, out var entry) && entry.Document.Source is not null)
            {
                info = SourceFactory.FindHid(entry.Document);
            }
            else
            {
                var all = HidEnumerator.Enumerate();
                info = SourceFactory.SelectHid(all, selector);
            }
        }
        catch (Exception ex) when (ex is ProfileException or IOException)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }

        if (HidAccessDeniedException.IsSystemKeyboardOrMouse(info))
        {
            Console.Error.WriteLine(
                "error: Windows does not allow raw HID reads of system keyboard/mouse collections; " +
                "use the generic-keyboard / generic-mouse profiles (transport \"rawinput\") instead of scanning.");
            return 1;
        }

        byte[] descriptor;
        IReadOnlyList<HidInputCap> caps;
        try
        {
            descriptor = HidReportDescriptorReader.Read(info);
            caps = HidReportDescriptorReader.ReadInputCaps(info);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }

        if (verbose)
        {
            Console.WriteLine("input capabilities:");
            foreach (var cap in caps)
            {
                var usage = cap.IsRange ? $"0x{cap.UsageMin:X2}..0x{cap.UsageMax:X2}" : $"0x{cap.UsageMin:X2}";
                var flags = cap.IsButton ? "button" : cap.IsPadding ? "padding" : cap.IsAlias ? "alias" : "value";
                Console.WriteLine(
                    $"  report {cap.ReportId}: page 0x{cap.UsagePage:X2} usage {usage}, bits {cap.FirstBit}..{cap.LastBit}" +
                    $" ({cap.ReportSize} x {cap.ReportCount}), logical {cap.LogicalMin}..{cap.LogicalMax}, {flags}");
            }
        }

        var scan = ScanProfile.FromCaps(caps);
        foreach (var warning in scan.Warnings)
            Console.Error.WriteLine("warning: " + warning);
        if (scan.Reports.Count == 0)
        {
            Console.Error.WriteLine("error: no supported input reports were found in the HID descriptor");
            return 1;
        }

        Console.Error.WriteLine(
            $"scanning {info.VidPid} usage {info.UsageText} \"{info.Product}\" for {seconds}s; " +
            "press buttons and move axes (Ctrl+C to finish early)...");
        Console.Error.Flush();

        var reportCount = 0;
        using var source = new HidSourceDevice(info);
        try
        {
            source.Open();
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, e) =>
            {
                e.Cancel = true;
                cancellation.Cancel();
            };
            Console.CancelKeyPress += onCancel;
            try
            {
                var clock = Stopwatch.StartNew();
                var buffer = new byte[128];
                while (!cancellation.IsCancellationRequested && clock.Elapsed.TotalSeconds < seconds)
                {
                    var remaining = (int)Math.Max(1, (seconds - clock.Elapsed.TotalSeconds) * 1000);
                    var result = source.Read(buffer, Math.Min(remaining, 50), out var length);
                    if (result != SourceReadResult.Report || length <= 0)
                        continue;
                    scan.Observe(buffer.AsSpan(0, length));
                    reportCount++;
                }
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }

        Console.WriteLine($"device  {info.VidPid} usage {info.UsageText} \"{info.Product}\" ({info.InterfaceNumber})");
        Console.WriteLine($"reports observed: {reportCount}");
        if (reportCount == 0)
            Console.WriteLine("note: no input reports were observed; layout is taken from HID capabilities only");
        foreach (var report in scan.Reports)
        {
            Console.WriteLine($"report {report.Id}: payload {report.PayloadLength} bytes, length {report.Length}");
            foreach (var axis in report.Axes)
            {
                var observed = axis.Observed
                    ? $"{axis.ObservedMin}..{axis.ObservedMax}{(axis.Changed ? " (changed)" : "")}"
                    : "not moved";
                var layout = axis.Bits is { } bits
                    ? $"bit {axis.Offset * 8 + (axis.BitOffset ?? 0)} ({bits} bits{(axis.Signed ? " signed" : "")})"
                    : $"offset {axis.Offset}, {axis.Type}";
                Console.WriteLine(
                    $"  var {axis.Name}: {layout}, usage {axis.UsagePage:X2}/{axis.Usage:X2}, " +
                    $"logical {axis.LogicalMin}..{axis.LogicalMax}, observed {observed}");
            }

            foreach (var button in report.Buttons)
                Console.WriteLine($"  button {button.Name}: bit {button.Bit} (usage {button.Usage}), {(button.Observed ? "pressed" : "not pressed")}");
        }

        try
        {
            var result = ScanProfileWriter.Write(
                info, descriptor, scan, AppPaths.Current, catalog, newId, label, force);
            Console.WriteLine($"device  {result.DevicePath}");
            Console.WriteLine($"mapping {result.MappingPath}");
            Console.WriteLine($"profile {result.MappingId}");
            return 0;
        }
        catch (Exception ex) when (ex is ProfileException or ArgumentException or IOException)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }
    }

    private static int Descriptor(ProfileCatalog catalog, IReadOnlyList<string> args)
    {
        string? sourceId = null;
        string? newId = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "--id")
            {
                if (i + 1 >= args.Count || args[i + 1].Length == 0)
                {
                    Console.Error.WriteLine("error: --id expects a device id");
                    return 1;
                }

                newId = args[++i];
                continue;
            }

            if (args[i].StartsWith('-'))
            {
                Console.Error.WriteLine($"error: unknown option '{args[i]}'");
                return 1;
            }

            if (sourceId is not null)
            {
                Console.Error.WriteLine($"error: unexpected argument '{args[i]}'");
                return 1;
            }

            sourceId = args[i];
        }

        if (sourceId is null)
        {
            Console.Error.WriteLine("error: usage: hidshaper devices descriptor <source-device-id> [--id <new-device-id>]");
            return 1;
        }

        if (!catalog.Devices.TryGetValue(sourceId, out var entry))
        {
            Console.Error.WriteLine($"error: unknown device '{sourceId}'");
            return 1;
        }

        if (entry.Document.Source is null)
        {
            Console.Error.WriteLine($"error: device '{sourceId}' has no 'source' block");
            return 1;
        }

        try
        {
            var info = SourceFactory.FindHid(entry.Document);
            var descriptor = HidReportDescriptorReader.Read(info);
            var id = newId ?? PassthroughProfileGenerator.AllocateDeviceId(info, catalog);
            Console.Error.WriteLine($"# captured {info.VidPid} usage {info.UsageText} \"{info.Product}\": {descriptor.Length} bytes");
            Console.WriteLine(PassthroughProfileGenerator.BuildDeviceJson(info, descriptor, id));
            return 0;
        }
        catch (Exception ex) when (ex is ProfileException or IOException or ArgumentException)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }
    }

    private static int Detect(ProfileCatalog catalog, IReadOnlyList<string> args)
    {
        var all = false;
        foreach (var arg in args)
        {
            if (arg == "--all")
            {
                all = true;
                continue;
            }

            Console.Error.WriteLine($"error: unknown option '{arg}'");
            return 1;
        }

        List<HidDeviceInfo> found;
        try
        {
            found = HidEnumerator.Enumerate();
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }

        var readers = catalog.Devices.Values.Where(e => e.Document.Source is not null).ToList();
        var known = KnownDeviceCatalog.Load(catalog.Roots);
        foreach (var problem in known.Problems)
            Console.Error.WriteLine($"warning: {problem}");
        var rows = new List<IReadOnlyList<string>>();
        var entries = found
            .Select(info => (
                Info: info,
                Explanation: HidUsageNames.Explain(info, known.Find(info.VendorId, info.ProductId)),
                Matches: readers
                    .Where(e => SourceFactory.Matches(e.Document.Source!, info))
                    .OrderByDescending(e => SourceFactory.Specificity(e.Document.Source!))
                    .ThenBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                    .ToList()))
            .Where(e => all || e.Matches.Count > 0)
            .OrderBy(e => e.Explanation.IsInputDevice && e.Matches.Any(m => SourceFactory.Specificity(m.Document.Source!) > 0) ? 0 : e.Explanation.IsInputDevice ? 1 : 2)
            .ThenBy(e => e.Info.Manufacturer, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Info.Product, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Info.VendorId)
            .ThenBy(e => e.Info.ProductId)
            .ThenBy(e => e.Info.UsagePage)
            .ThenBy(e => e.Info.Usage)
            .ThenBy(e => e.Info.InterfaceNumber);

        foreach (var (info, explanation, matches) in entries)
        {
            var specific = matches
                .Where(e => SourceFactory.Specificity(e.Document.Source!) > 0)
                .Select(e => e.Id)
                .ToList();
            var deviceColumn = specific.Count > 0
                ? string.Join(", ", specific)
                : matches.Count > 0 ? "any-hid (monitor)" : "-";
            var description = explanation.Note is null
                ? explanation.Category
                : $"{explanation.Category} ({explanation.Note})";
            rows.Add(
            [
                info.VidPid,
                info.UsageText,
                info.InterfaceNumber.ToString(CultureInfo.InvariantCulture),
                explanation.Vendor,
                explanation.Product,
                description,
                deviceColumn,
            ]);
        }

        if (rows.Count == 0)
        {
            Console.WriteLine("(no matching HID devices; use --all to list every HID collection)");
            return 0;
        }

        Table.Print(Console.Out, ["VID:PID", "USAGE", "IFACE", "VENDOR", "PRODUCT", "DESCRIPTION", "DEVICE"], rows);
        return 0;
    }

    private static int List(ProfileCatalog catalog)
    {
        var rows = catalog.Devices.Values
            .OrderBy(e => e.Id, StringComparer.Ordinal)
            .Select(e =>
            {
                var d = e.Document;
                var vid = (d.Target?.Vid ?? d.Source?.Vid ?? "").ToUpperInvariant();
                var pid = (d.Target?.Pid ?? d.Source?.Pid ?? "").ToUpperInvariant();
                var role = CommandSupport.Role(d);
                return (IReadOnlyList<string>)[e.Id, role.Length > 0 ? role : "-", vid + ":" + pid, d.Label ?? ""];
            })
            .ToList();
        Table.Print(Console.Out, ["ID", "ROLES", "VID:PID", "LABEL"], rows);
        return 0;
    }

    private static int Show(ProfileCatalog catalog, IReadOnlyList<string> args)
    {
        if (args.Count != 1)
        {
            Console.Error.WriteLine("error: usage: hidshaper devices show <id>");
            return 1;
        }

        if (!catalog.Devices.TryGetValue(args[0], out var entry))
        {
            var available = catalog.Devices.Count == 0 ? "(none)" : string.Join(", ", catalog.Devices.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Console.Error.WriteLine($"error: unknown device '{args[0]}' (available: {available})");
            return 1;
        }

        var problems = ProfileValidator.ValidateDevice(entry);
        foreach (var p in problems)
            Console.Error.WriteLine($"{(p.Severity == ProblemSeverity.Error ? "error" : "warning")}: {p}");

        var d = entry.Document;
        var w = Console.Out;
        w.WriteLine($"id:          {d.Id}");
        w.WriteLine($"label:       {d.Label ?? ""}");

        if (d.Source is { } rd)
            w.WriteLine($"source:      {SourceFactory.Describe(rd)}");

        if (d.Target is { } pr)
        {
            w.WriteLine($"target:      {pr.Transport} vid={pr.Vid.ToUpperInvariant()} pid={pr.Pid.ToUpperInvariant()} bcd={pr.BcdDevice.ToUpperInvariant()}");
            w.WriteLine($"             manufacturer: {pr.Manufacturer}");
            w.WriteLine($"             product:      {pr.Product}");
            if (pr.Serial.Length > 0)
                w.WriteLine($"             serial:       {pr.Serial}");
            if (pr.HidReportDescriptor is { } desc)
            {
                w.WriteLine($"             hid report descriptor: {desc.Length} bytes");
                foreach (var line in HexLines(desc.Bytes, 16))
                    w.WriteLine("  " + line);
            }
        }

        var reports = d.Reports ?? [];
        if (reports.Length > 0)
        {
            w.WriteLine("reports:");
            var rows = reports
                .Select(r => (IReadOnlyList<string>)
                [
                    r.Id.ToString(CultureInfo.InvariantCulture),
                    r.Kind ?? "variables",
                    r.Group ?? "",
                    ProfileValidator.ReportLength(r).ToString(CultureInfo.InvariantCulture),
                    Layout(r),
                ])
                .ToList();
            Table.Print(Console.Out, ["ID", "KIND", "GROUP", "LEN", "LAYOUT"], rows);
        }

        foreach (var report in reports.Where(r => (r.Kind ?? "variables") == "buttons" && r.Buttons is { Count: > 0 }))
        {
            var buttons = report.Buttons!;
            w.WriteLine($"buttons report {report.Id} ({buttons.Count}):");
            foreach (var line in Table.Wrap(buttons.OrderBy(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}")))
                w.WriteLine(line);
        }

        if (d.KeyCodes is { Count: > 0 } keyCodes)
        {
            w.WriteLine($"keyCodes ({keyCodes.Count}):");
            foreach (var line in Table.Wrap(keyCodes.OrderBy(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}")))
                w.WriteLine(line);
        }

        if (d.KeyIds is { } k)
            w.WriteLine($"keyIds:      short={k.ShortReport} long={k.LongReport} count={k.Count} codeOffset={k.CodeOffset}");

        return problems.Any(p => p.Severity == ProblemSeverity.Error) ? 1 : 0;
    }

    private static string Layout(ReportDefinition rep) => (rep.Kind ?? "variables") switch
    {
        "variables" => string.Join(", ", ProfileValidator.VariablesOf(rep).Select(f =>
            f.IsBitField
                ? $"{f.FieldName}@{f.Offset}:bit{f.BitOffset ?? 0}+{f.Bits}{(f.Signed ? "/signed" : "")}{(f.Relative ? "/rel" : "")}"
                : $"{f.FieldName}@{f.Offset}:{f.Type}{(f.Relative ? "/rel" : "")}")),
        "keys" => $"{rep.Type} x{rep.Count} at offset {rep.Offset}",
        _ => $"{rep.Type} at offset {rep.Offset}",
    };

    private static IEnumerable<string> HexLines(byte[] bytes, int perLine)
    {
        for (var i = 0; i < bytes.Length; i += perLine)
            yield return string.Join(' ', bytes.Skip(i).Take(perLine).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }

    private static int Unknown(string subcommand)
    {
        Console.Error.WriteLine($"error: unknown devices subcommand '{subcommand}'");
        PrintUsage();
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("usage: hidshaper devices list");
        Console.WriteLine("       hidshaper devices show <id>");
        Console.WriteLine("       hidshaper devices detect [--all]");
        Console.WriteLine("       hidshaper devices descriptor <source-device-id> [--id <new-device-id>]");
        Console.WriteLine("       hidshaper devices scan <selector> [--id <device-id>] [--label <text>] [--seconds N] [--force] [--verbose]");
        Console.WriteLine();
        Console.WriteLine("  descriptor reads the HID report descriptor of the matched device and prints a");
        Console.WriteLine("  generated passthrough device JSON with 'source', 'target' and the descriptor.");
        Console.WriteLine("  scan reads input capabilities, observes live reports while you press buttons / move");
        Console.WriteLine("  axes, and writes mappings/devices/<id>.json plus a <id>-monitor profile template.");
    }
}
