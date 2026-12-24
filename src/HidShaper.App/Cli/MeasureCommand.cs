using System.Globalization;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using HidShaper.App;
using HidShaper.Core;
using HidShaper.Core.Profiles;
using HidShaper.Core.Runtime;
using HidShaper.Core.Sources;
using HidShaper.Core.Sources.Hid;
using HidShaper.Core.Sources.HidHide;
using HidShaper.Core.Sources.Interception;
using HidShaper.Core.UsbIp;

namespace HidShaper.Cli;

internal static class MeasureCommand
{
    private const int DefaultPort = 3241;
    private const double DeviceWaitMs = 15000;
    private const double SettleMs = 300;

    public static int Run(IReadOnlyList<string> args, string? profilesDir)
    {
        string? profileId = null;
        var host = UsbIpNetwork.DefaultBind;
        var port = UsbIpNetwork.DefaultPort;
        var hostSpecified = false;
        var portSpecified = false;
        double seconds = 6;
        string? replayPath = null;
        string? logPath = null;
        var intervalMs = 8;
        var attach = true;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "-h" or "--help":
                    PrintUsage();
                    return 0;

                case "--no-attach":
                    attach = false;
                    break;

                case "--host":
                    if (!TryValue(args, ref i, out host) || host.Length == 0 ||
                        !UsbIpNetwork.TryValidateBind(host, out _, out _))
                    {
                        Console.Error.WriteLine("error: --host expects a valid IP address");
                        return 1;
                    }

                    hostSpecified = true;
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

                case "--seconds":
                    if (!TryValue(args, ref i, out var secondsText)
                        || !double.TryParse(secondsText, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
                        || seconds <= 0 || seconds > 3600)
                    {
                        Console.Error.WriteLine("error: --seconds expects a positive number");
                        return 1;
                    }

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
            Console.Error.WriteLine("error: profile id is required (usage: hidshaper measure <profile-id> [options])");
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
        if (!hostSpecified)
            host = profile.Bind;
        if (!portSpecified)
            port = profile.Port;
        var attachHost = UsbIpNetwork.AttachHost(host);
        CommandSupport.PrintDependencyWarnings(Console.Error, SourceFactory.UsesTransport(profile, "hidhide"));
        if (SourceFactory.UsesTransport(profile, "interception") && !InterceptionEnvironment.IsAvailable())
            Console.Error.WriteLine("warning: " + InterceptionEnvironment.NotInstalledHint);

        if (attach && UsbIpAttach.FindExecutable() is null)
        {
            Console.Error.WriteLine("error: usbip.exe not found (install usbip-win2)");
            return 2;
        }

        ISourceDevice source;
        try
        {
            source = replayPath is null
                ? SourceFactory.Create(profile.From)
                : ReplaySourceDevice.FromFile(replayPath);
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

        using var trace = new TraceCollector();
        using var session = new BridgeSession(profile, source, host, port, busId: "1-1", intervalMs: intervalMs, trace: trace);
        try
        {
            session.Start();
        }
        catch (SocketException ex)
        {
            Console.Error.WriteLine($"error: cannot listen on {host}:{port}: {ex.Message} (port busy? try --port {port + 1})");
            return 1;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }

        var actualPort = session.Port;
        Console.WriteLine($"usb/ip  {host}:{actualPort} busid {session.BusId}, source {source.Description}");
        if (logPath is not null)
            Console.WriteLine($"log     {logPath}");
        if (!UsbIpNetwork.IsLoopbackBind(host))
        {
            var advertised = UsbIpNetwork.AdvertisedHost(host);
            Console.WriteLine($"warning: USB/IP server is bound to {host} without authentication or encryption; " +
                              "anyone who can reach this port receives the source input stream.");
            Console.WriteLine($"attach  {UsbIpNetwork.UsbIpWinAttachCommand(advertised, actualPort, session.BusId)}");
        }
        // With --attach our node is a new one; skip any physical device with the same VID/PID.
        var existingPaths = attach
            ? HidEnumerator.Enumerate()
                .Where(d => IsVirtualMatch(d, session.Descriptors))
                .Select(d => d.DevicePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        if (attach)
            UsbIpAttach.TryAttach(attachHost, actualPort, session.BusId, Console.WriteLine);

        try
        {
            var info = WaitForVirtualHid(session, DeviceWaitMs, existingPaths);
            if (info is null)
            {
                Console.Error.WriteLine($"error: the virtual HID device {session.Descriptors.VendorId:X4}:{session.Descriptors.ProductId:X4} " +
                                        "did not appear within 15 s");
                return 1;
            }

            Console.WriteLine($"reading {info.Product} ({info.VidPid}) \u201c{info.UsageText}\u201d for {seconds.ToString("0.#", CultureInfo.InvariantCulture)} s");
            Thread.Sleep((int)SettleMs);

            using var reader = new HidSourceDevice(info);
            // Reports sent before our handle existed are irrelevant and could shadow a
            // later identical report in the trace; match only what was sent from here on.
            var readingFromMs = MonotonicTime.NowMs;
            reader.Open();
            var samples = Collect(reader, session, seconds);

            var entries = trace.Snapshot();
            var (sendToRead, sourceToRead, unmatched) = Match(samples, entries, readingFromMs);
            Console.WriteLine();
            Console.WriteLine($"samples read: {samples.Count}, matched: {sendToRead.Count}, unmatched: {unmatched}");
            Print("server send -> hid read on virtual node", sendToRead);
            Print("source read -> hid read on virtual node", sourceToRead);
            return 0;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }
        finally
        {
            session.Stop();
            if (attach)
            {
                UsbIpAttach.DetachAttached(attachHost, actualPort, session.BusId, Console.WriteLine);
                if (UsbIpAttach.FindExecutable() is { } executable)
                    UsbIpAttach.StopAttachAttempts(executable, Console.WriteLine);
            }
        }
    }

    private static bool IsVirtualMatch(HidDeviceInfo info, UsbDescriptorSet descriptors)
    {
        if (info.VendorId != descriptors.VendorId || info.ProductId != descriptors.ProductId)
            return false;
        var usages = HidReportDescriptorUsages.TopLevel(descriptors.HidReportDescriptor);
        return usages.Count == 0 ||
               usages.Any(u => info.UsagePage == u.UsagePage && info.Usage == u.Usage);
    }

    private static HidDeviceInfo? WaitForVirtualHid(BridgeSession session, double timeoutMs, IReadOnlySet<string> excludePaths)
    {
        var deadline = MonotonicTime.NowMs + timeoutMs;
        var descriptors = session.Descriptors;
        while (MonotonicTime.NowMs < deadline && !session.Finished)
        {
            var match = HidEnumerator.Enumerate().FirstOrDefault(d =>
                IsVirtualMatch(d, descriptors) && !excludePaths.Contains(d.DevicePath));
            if (match is not null)
                return match;
            Thread.Sleep(200);
        }

        return null;
    }

    private static List<(double ReadMs, byte[] Data)> Collect(HidSourceDevice reader, BridgeSession session, double seconds)
    {
        var samples = new List<(double ReadMs, byte[] Data)>();
        var buffer = new byte[64];
        var endMs = MonotonicTime.NowMs + seconds * 1000.0;
        while (MonotonicTime.NowMs < endMs && !session.Finished)
        {
            if (reader.Read(buffer, 100, out var length) == SourceReadResult.Report)
                samples.Add((MonotonicTime.NowMs, buffer.AsSpan(0, length).ToArray()));
        }

        return samples;
    }

    private static (List<double> SendToRead, List<double> SourceToRead, int Unmatched) Match(
        IReadOnlyList<(double ReadMs, byte[] Data)> samples,
        IReadOnlyList<TraceCollector.Entry> entries,
        double notBeforeMs)
    {
        var sendToRead = new List<double>();
        var sourceToRead = new List<double>();
        var unmatched = 0;
        var pointer = 0;

        while (pointer < entries.Count && entries[pointer].SentMs < notBeforeMs)
            pointer++;

        foreach (var (readMs, data) in samples)
        {
            var hex = Convert.ToHexString(data).ToLowerInvariant();
            var index = -1;
            for (var i = pointer; i < entries.Count; i++)
            {
                if (entries[i].Hex == hex)
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                unmatched++;
                continue;
            }

            var entry = entries[index];
            sendToRead.Add(readMs - entry.SentMs);
            if (entry.SourceMs >= 0)
                sourceToRead.Add(readMs - entry.SourceMs);
            pointer = index + 1;
        }

        return (sendToRead, sourceToRead, unmatched);
    }

    private static void Print(string name, List<double> values)
    {
        if (values.Count == 0)
            return;

        values.Sort();
        var average = values.Sum() / values.Count;
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{name} (n={values.Count}): min={values[0]:0.00} avg={average:0.00} " +
            $"p50={Percentile(values, 50):0.00} p95={Percentile(values, 95):0.00} " +
            $"p99={Percentile(values, 99):0.00} max={values[^1]:0.00} ms"));
    }

    private static double Percentile(IReadOnlyList<double> sorted, double pct)
    {
        if (sorted.Count == 0)
            return 0;
        var k = Math.Min(sorted.Count - 1, Math.Max(0, (int)Math.Round(pct / 100.0 * (sorted.Count - 1), MidpointRounding.AwayFromZero)));
        return sorted[k];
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
        Console.WriteLine("usage: hidshaper measure <profile-id> [options]");
        Console.WriteLine();
        Console.WriteLine("  Measures end-to-end latency: attaches the virtual device, reads it through the HID");
        Console.WriteLine("  stack and compares each report with the moment the server wrote it.");
        Console.WriteLine("  Requires usbip-win2 and an elevated shell.");
        Console.WriteLine();
        Console.WriteLine("  profile-id        mapping to measure (required)");
        Console.WriteLine("  --host ADDR       server address (default 127.0.0.1)");
        Console.WriteLine("  --port N          TCP port (default 3241)");
        Console.WriteLine("  --seconds N       measurement window (default 6)");
        Console.WriteLine("  --interval-ms N   minimum spacing between axis reports (default 8)");
        Console.WriteLine("  --replay FILE     feed a dump file instead of the source device");
        Console.WriteLine("  --log FILE        append all console output to a file");
        Console.WriteLine("  --no-attach       the device is already attached manually");
    }
}

/// <summary>Collects the device trace lines ('t_send t_src report-hex', ms) in memory.</summary>
internal sealed class TraceCollector : TextWriter
{
    public readonly record struct Entry(double SentMs, double SourceMs, string Hex);

    private readonly object _gate = new();
    private readonly StringBuilder _line = new();
    private readonly List<Entry> _entries = [];

    public override Encoding Encoding => Encoding.ASCII;

    public override void Write(char value)
    {
        lock (_gate)
        {
            if (value == '\n')
                FlushLine();
            else if (value != '\r')
                _line.Append(value);
        }
    }

    public IReadOnlyList<Entry> Snapshot()
    {
        lock (_gate)
            return [.. _entries];
    }

    private void FlushLine()
    {
        if (_line.Length == 0)
            return;

        var text = _line.ToString();
        _line.Clear();
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3)
            return;
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var sent))
            return;
        if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var source))
            return;

        _entries.Add(new Entry(sent, source, parts[2]));
    }
}
