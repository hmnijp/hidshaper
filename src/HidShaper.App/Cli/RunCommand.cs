using System.Globalization;
using System.Net.Sockets;
using System.Text;
using HidShaper.App;
using HidShaper.Core.Profiles;
using HidShaper.Core.Runtime;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.HidHide;
using HidShaper.Core.Sources.Interception;
using HidShaper.Core.UsbIp;

namespace HidShaper.Cli;

internal static class RunCommand
{
    private const int DefaultPort = 3241; // 3240 is usually taken by usbipd-win

    public static int Run(IReadOnlyList<string> args, string? profilesDir)
    {
        string? profileId = null;
        var bind = UsbIpNetwork.DefaultBind;
        var port = UsbIpNetwork.DefaultPort;
        var bindSpecified = false;
        var portSpecified = false;
        var attach = false;
        var stats = false;
        string? tracePath = null;
        var traceToConsole = false;
        string? replayPath = null;
        string? logPath = null;
        string? dumpPath = null;
        var intervalMs = 8;
        var sourceOverrides = new Dictionary<string, string>(StringComparer.Ordinal);
        string? singleSourceSelector = null;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "-h" or "--help":
                    PrintUsage();
                    return 0;

                case "--attach":
                    attach = true;
                    break;

                case "--stats":
                    stats = true;
                    break;

                case "--bind":
                    if (!TryValue(args, ref i, out bind) || bind.Length == 0 ||
                        !UsbIpNetwork.TryValidateBind(bind, out _, out var bindError))
                    {
                        Console.Error.WriteLine("error: --bind expects a valid IP address" +
                                                (bind.Length > 0 ? $" ({bind})" : ""));
                        return 1;
                    }

                    bindSpecified = true;
                    break;

                case "--port":
                    if (!TryValue(args, ref i, out var portText)
                        || !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port)
                        || port is < 0 or > 65535)
                    {
                        Console.Error.WriteLine("error: --port expects a number between 0 and 65535");
                        return 1;
                    }

                    portSpecified = true;
                    break;

                case "--interval-ms":
                    if (!TryValue(args, ref i, out var intervalText)
                        || !int.TryParse(intervalText, NumberStyles.None, CultureInfo.InvariantCulture, out intervalMs)
                        || intervalMs < 0)
                    {
                        Console.Error.WriteLine("error: --interval-ms expects a non-negative integer");
                        return 1;
                    }

                    break;

                case "--trace":
                    if (i + 1 < args.Count && (args[i + 1] == "-" || !args[i + 1].StartsWith('-')))
                    {
                        var traceValue = args[++i];
                        if (traceValue == "-")
                            traceToConsole = true;
                        else if (traceValue.Length == 0)
                        {
                            Console.Error.WriteLine("error: --trace expects a file path, '-' or nothing for console");
                            return 1;
                        }
                        else
                            tracePath = traceValue;
                    }
                    else
                    {
                        traceToConsole = true;
                    }

                    break;

                case "--replay":
                    if (!TryValue(args, ref i, out var replayValue) || replayValue.Length == 0)
                    {
                        Console.Error.WriteLine("error: --replay expects a dump file");
                        return 1;
                    }

                    replayPath = replayValue;
                    break;

                case "--log":
                    if (!TryValue(args, ref i, out var logValue) || logValue.Length == 0)
                    {
                        Console.Error.WriteLine("error: --log expects a file path");
                        return 1;
                    }

                    logPath = logValue;
                    break;

                case "--dump":
                    if (!TryValue(args, ref i, out var dumpValue) || dumpValue.Length == 0)
                    {
                        Console.Error.WriteLine("error: --dump expects a file path");
                        return 1;
                    }

                    dumpPath = dumpValue;
                    break;

                case "--source":
                    if (!TryValue(args, ref i, out var sourceValue) || sourceValue.Length == 0)
                    {
                        Console.Error.WriteLine("error: --source expects <role>=<device-id> for multi-source profiles or a selector for single-source profiles");
                        return 1;
                    }

                    var separator = sourceValue.IndexOf('=');
                    if (separator >= 0)
                    {
                        if (separator == 0 || separator >= sourceValue.Length - 1)
                        {
                            Console.Error.WriteLine("error: --source expects <role>=<device-id>");
                            return 1;
                        }

                        sourceOverrides[sourceValue[..separator]] = sourceValue[(separator + 1)..];
                    }
                    else
                    {
                        if (singleSourceSelector is not null)
                        {
                            Console.Error.WriteLine("error: only one --source/--device selector is allowed");
                            return 1;
                        }

                        singleSourceSelector = sourceValue;
                    }

                    break;

                case "--device":
                    if (!TryValue(args, ref i, out var deviceValue) || deviceValue.Length == 0)
                    {
                        Console.Error.WriteLine("error: --device expects a device id, VID:PID or HID path");
                        return 1;
                    }

                    if (singleSourceSelector is not null)
                    {
                        Console.Error.WriteLine("error: only one --source/--device selector is allowed");
                        return 1;
                    }

                    singleSourceSelector = deviceValue;
                    break;

                default:
                    if (arg.StartsWith('-'))
                    {
                        Console.Error.WriteLine($"error: unknown option '{arg}'");
                        return 1;
                    }

                    if (profileId is not null)
                    {
                        Console.Error.WriteLine($"error: unexpected argument '{arg}'");
                        return 1;
                    }

                    profileId = arg;
                    break;
            }
        }

        if (profileId is null)
        {
            PrintUsage();
            return 1;
        }

        ConsoleLog? log = null;
        if (logPath is not null)
        {
            try
            {
                log = ConsoleLog.Open(logPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine($"error: cannot write log '{logPath}': {ex.Message}");
                return 1;
            }
        }

        using var logScope = log;
        var catalog = CommandSupport.Load(profilesDir);
        CommandSupport.PrintLoadProblems(catalog);

        var profile = ModuleCatalog.Resolve(catalog, profileId);
        if (!bindSpecified)
            bind = profile.Bind;
        if (!portSpecified)
            port = profile.Port;
        var attachHost = UsbIpNetwork.AttachHost(bind);
        CommandSupport.PrintDependencyWarnings(Console.Out, SourceFactory.UsesTransport(profile, "hidhide"));
        if (SourceFactory.UsesTransport(profile, "interception"))
        {
            if (!InterceptionEnvironment.IsAvailable())
                Console.WriteLine("warning: " + InterceptionEnvironment.NotInstalledHint);
            if (profile.SourceRoles.Any(r =>
                    r.Document.Source is { } read &&
                    string.Equals(read.Transport, "interception", StringComparison.OrdinalIgnoreCase) &&
                    read.SuppressOriginal == true))
                Console.WriteLine("warning: intercept: suppressOriginal is enabled - the physical keyboard/mouse will not work until Stop.");
        }

        ISourceDevice? singleSource = null;
        List<(string Role, ISourceDevice Device)>? multiSources = null;
        var sourceDescriptions = new List<string>();
        try
        {
            if (profile.Mode == BridgeMode.Monitor)
            {
                singleSource = replayPath is null
                    ? CreateSingleSource(catalog, profile.From, singleSourceSelector)
                    : ReplaySourceDevice.FromFile(replayPath);
                sourceDescriptions.Add(singleSource.Description);
            }
            else if (profile.UsesRolePrefixes)
            {
                if (replayPath is not null)
                {
                    Console.Error.WriteLine("error: multi-source profiles do not support --replay");
                    return 1;
                }

                if (singleSourceSelector is not null)
                {
                    Console.Error.WriteLine("error: single-source selector requires a single-source profile; " +
                                            "use --source role=device for multi-source profiles");
                    return 1;
                }

                var unknownRole = sourceOverrides.Keys.FirstOrDefault(k => profile.SourceRoles.All(r => r.Role != k));
                if (unknownRole is not null)
                {
                    Console.Error.WriteLine($"error: unknown source role '{unknownRole}'");
                    return 1;
                }

                multiSources = [];
                foreach (var role in profile.SourceRoles)
                {
                    var document = role.Document;
                    if (sourceOverrides.TryGetValue(role.Role, out var overrideId))
                    {
                        if (!catalog.Devices.TryGetValue(overrideId, out var overrideEntry) || overrideEntry.Document.Source is null)
                            throw new ProfileException($"unknown source device '{overrideId}' for role '{role.Role}'");
                        document = overrideEntry.Document;
                    }

                    var roleDevice = SourceFactory.Create(document);
                    multiSources.Add((role.Role, roleDevice));
                    sourceDescriptions.Add($"{role.Role}: {roleDevice.Description}");
                }
            }
            else
            {
                if (sourceOverrides.Count > 0)
                    throw new ProfileException("--source role=device is only valid for multi-source profiles");
                singleSource = replayPath is null
                    ? CreateSingleSource(catalog, profile.From, singleSourceSelector)
                    : ReplaySourceDevice.FromFile(replayPath);
                sourceDescriptions.Add(singleSource.Description);
            }
        }
        catch (ProfileException ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"error: cannot read dump '{replayPath}': {ex.Message}");
            return 1;
        }

        var traceFile = tracePath is null
            ? null
            : new StreamWriter(tracePath, append: true, new UTF8Encoding(false)) { AutoFlush = true };
        using var traceScope = traceFile;
        TextWriter? traceWriter = traceFile ?? (traceToConsole ? Console.Out : null);
        if (profile.Mode == BridgeMode.Monitor)
            return RunMonitor(profile, singleSource!, dumpPath ?? "dump.jsonl", traceWriter, logPath);

        using var session = multiSources is not null
            ? new BridgeSession(profile, multiSources, bind, port, busId: "1-1", intervalMs: intervalMs, trace: traceWriter)
            : new BridgeSession(profile, singleSource!, bind, port, busId: "1-1", intervalMs: intervalMs, trace: traceWriter);

        try
        {
            session.Start();
        }
        catch (SocketException ex)
        {
            Console.Error.WriteLine($"error: cannot listen on {bind}:{port}: {ex.Message} (port busy? try --port {port + 1})");
            return 1;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }

        var descriptors = session.Descriptors;
        Console.WriteLine($"usb/ip  {bind}:{session.Port} busid {session.BusId}, presenting {profile.To!.Id} " +
                          $"{HexUtil.FormatUInt16(descriptors.VendorId)}:{HexUtil.FormatUInt16(descriptors.ProductId)} " +
                          $"\"{descriptors.Product}\"");
        Console.WriteLine($"profile {profile.Id} ({profile.Mode.ToString().ToLowerInvariant()}), " +
                          $"timer 1 ms: {(session.TimerActive ? "yes" : "no")}" +
                          (traceFile is not null ? $", trace {tracePath}" : traceToConsole ? ", trace console" : ""));
        foreach (var description in sourceDescriptions)
            Console.WriteLine($"source  {description}");
        if (logPath is not null)
            Console.WriteLine($"log     {logPath}");

        if (!UsbIpNetwork.IsLoopbackBind(bind))
        {
            var advertised = UsbIpNetwork.AdvertisedHost(bind);
            Console.WriteLine($"warning: USB/IP server is bound to {bind} without authentication or encryption; " +
                              "anyone who can reach this port receives the source input stream. " +
                              "Use a trusted LAN/firewall rule and return to 127.0.0.1 after testing.");
            Console.WriteLine($"attach  {UsbIpNetwork.UsbIpWinAttachCommand(advertised, session.Port, session.BusId)}");
            Console.WriteLine($"linux   {UsbIpNetwork.LinuxAttachCommand(advertised, session.BusId)} " +
                              $"(Linux usbip uses TCP 3240; use port 3240 or forward 3240 -> {session.Port})");
            Console.WriteLine($"firewall: allow inbound TCP {session.Port} on this machine for the test client");
        }

        if (attach)
            UsbIpAttach.TryAttach(attachHost, session.Port, session.BusId, Console.WriteLine);
        else
            Console.WriteLine($"attach  {UsbIpNetwork.UsbIpWinAttachCommand(attachHost, session.Port, session.BusId)}");

        if (stats)
            session.StatsWindow += Console.WriteLine;
        session.Log += Console.WriteLine;

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;

        try
        {
            while (!session.Finished && !cancellation.IsCancellationRequested)
                Thread.Sleep(20);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            session.Stop();
            if (attach)
            {
                UsbIpAttach.DetachAttached(attachHost, session.Port, session.BusId, Console.WriteLine);
                if (UsbIpAttach.FindExecutable() is { } executable)
                    UsbIpAttach.StopAttachAttempts(executable, Console.WriteLine);
            }
        }

        var device = session.Device;
        Console.WriteLine($"reports: {device.ReportsSent}, unlinks: {device.UnlinkCount}, " +
                          $"duration: {session.DurationSeconds.ToString("0.000", CultureInfo.InvariantCulture)}s");
        return 0;
    }

    private static int RunMonitor(
        ResolvedProfile profile,
        ISourceDevice source,
        string dumpPath,
        TextWriter? traceWriter,
        string? logPath)
    {
        var traceGate = new object();
        Action<byte[]>? sourceTrace = null;
        if (traceWriter is not null)
        {
            sourceTrace = data =>
            {
                lock (traceGate)
                    traceWriter.WriteLine("SRC " + Convert.ToHexString(data).ToLowerInvariant());
            };
        }

        using var session = new MonitorSession(source, dumpPath, sourceTrace, profile.From.Id);
        session.Log += Console.WriteLine;
        try
        {
            session.Start();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }

        Console.WriteLine($"monitor {source.Description}");
        Console.WriteLine($"profile {profile.Id} (monitor), no USB/IP device");
        Console.WriteLine($"dump    {Path.GetFullPath(dumpPath)}");
        if (logPath is not null)
            Console.WriteLine($"log     {logPath}");

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            while (!session.Finished && !cancellation.IsCancellationRequested)
                Thread.Sleep(20);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            session.Stop();
        }

        Console.WriteLine($"reports: {session.Reports}, duration: {session.DurationSeconds.ToString("0.000", CultureInfo.InvariantCulture)}s, " +
                          $"dump: {Path.GetFullPath(dumpPath)}");
        return 0;
    }

    private static ISourceDevice CreateSingleSource(ProfileCatalog catalog, DeviceDocument document, string? selector)
    {
        if (string.IsNullOrWhiteSpace(selector))
            return SourceFactory.Create(document);

        var trimmed = selector.Trim();
        if (catalog.Devices.TryGetValue(trimmed, out var overrideEntry) && overrideEntry.Document.Source is not null)
            return SourceFactory.Create(overrideEntry.Document);

        var info = SourceFactory.FindHid(document, trimmed);
        return SourceFactory.Create(document, info);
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
        Console.WriteLine("usage: hidshaper run <profile-id> [options]");
        Console.WriteLine();
        Console.WriteLine("  Reads the profile's source device and presents its target device over USB/IP.");
        Console.WriteLine();
        Console.WriteLine("  --port N          TCP port (default 3241; 3240 is usually taken by usbipd-win)");
        Console.WriteLine("  --bind ADDR       address to listen on (default 127.0.0.1)");
        Console.WriteLine("  --attach          run usbip.exe attach --receive-mode=low-latency after listening");
        Console.WriteLine("  --stats           print latency stats every 2 s");
        Console.WriteLine("  --trace [FILE]    log every sent input report as '<t_send> <t_src> <hex>';");
        Console.WriteLine("                    no FILE or '-' prints the trace to the console");
        Console.WriteLine("  --log FILE        append all console output to a file");
        Console.WriteLine("  --interval-ms N   minimum spacing between axis reports (default 8, 0 = off)");
        Console.WriteLine("  --replay FILE     feed a dump file instead of the source device");
        Console.WriteLine("  --dump FILE       monitor mode only: JSONL dump path (default dump.jsonl)");
        Console.WriteLine("  --source ROLE=ID  multi-source profile only: override the device for a role");
        Console.WriteLine("  --device SELECTOR single-source selector: catalog device id, VID:PID (1234:5678)");
        Console.WriteLine("                    or a unique HID path substring (vid_1234&pid_5678)");
        Console.WriteLine("  --source SELECTOR same as --device for single-source profiles");
        Console.WriteLine();
        Console.WriteLine("  Profiles with mode 'monitor' read the source and write only the dump; no USB/IP");
        Console.WriteLine("  server is started and --port/--bind/--attach are ignored.");
    }
}
