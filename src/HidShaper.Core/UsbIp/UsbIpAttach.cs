using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace HidShaper.Core.UsbIp;

/// <summary>
/// Runs <c>usbip.exe</c> from usbip-win2 to attach and detach the emulated device.
/// </summary>
/// <remarks>
/// usbip-win2 queues automatic reattach attempts when a connection drops; a
/// stale attempt fires on the next server start and plugs an extra device, so
/// every attach is bracketed by <c>attach --stop-all</c>.
/// </remarks>
public static partial class UsbIpAttach
{
    private static readonly TimeSpan AttachTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Default TCP port of a USB/IP server on the remote host.</summary>
    public const int DefaultRemotePort = 3240;

    public static bool IsValidHost(string? host) =>
        !string.IsNullOrWhiteSpace(host) && host.Length <= 253 && HostPattern().IsMatch(host);

    public static bool IsValidBusId(string? busId) =>
        !string.IsNullOrWhiteSpace(busId) && busId.Length <= 64 && BusIdPattern().IsMatch(busId);

    /// <summary>Arguments for attaching a remote device in low-latency mode once.</summary>
    public static string BuildAttachArguments(string host, int port, string busId) =>
        $"-t {port} attach -r {host} -b {busId} --receive-mode=low-latency --once";

    public static string? FindExecutable()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var candidates = new List<string>
        {
            Path.Combine(programFiles, "USBip", "usbip.exe"),
            Path.Combine(programFiles, "usbip-win2", "usbip.exe"),
        };

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                candidates.Add(Path.Combine(dir.Trim(), "usbip.exe"));
            }
            catch (ArgumentException)
            {
                // malformed PATH entry
            }
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Attaches the device in low-latency mode; returns false when it could not be attached.</summary>
    public static bool TryAttach(string host, int port, string busId, Action<string> log)
    {
        var executable = FindExecutable();
        if (executable is null)
        {
            log("usbip.exe not found (install usbip-win2); attach manually");
            return false;
        }

        StopAttachAttempts(executable, log);

        var args = BuildAttachArguments(host, port, busId);
        var (exitCode, output) = Execute(executable, args, AttachTimeout);
        if (exitCode != 0)
            log($"usbip attach failed (run as administrator?): {OneLine(output)}");
        else
            log($"usbip attach: {OneLine(output)}");

        // An attempt that fired during the attach window must not leave a duplicate.
        StopAttachAttempts(executable, log);
        return exitCode == 0;
    }

    public static void StopAttachAttempts(string executable, Action<string> log)
    {
        var (exitCode, output) = Execute(executable, "attach --stop-all", StopTimeout);
        if (exitCode != 0 && output.Length > 0)
            log($"usbip attach --stop-all: {OneLine(output)}");
    }

    /// <summary>Ports in <c>usbip port</c> output that point at this server/busid.</summary>
    public static IReadOnlyList<int> ParseAttachedPorts(string portOutput, string host, int port, string busId)
    {
        var needle = $"usbip://{host}:{port}/{busId}".ToLowerInvariant();
        var result = new List<int>();
        int? current = null;
        foreach (var raw in portOutput.Split('\n'))
        {
            var line = raw.Trim();
            var header = PortHeader().Match(line);
            if (header.Success)
            {
                current = int.Parse(header.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                continue;
            }

            if (current is { } number && line.ToLowerInvariant().Contains(needle, StringComparison.Ordinal))
            {
                result.Add(number);
                current = null;
            }
        }

        return result;
    }

    /// <summary>Detaches every imported port that points at this server/busid.</summary>
    public static int DetachAttached(string host, int port, string busId, Action<string> log)
    {
        var executable = FindExecutable();
        if (executable is null)
            return 0;

        var (_, portOutput) = Execute(executable, "port", StopTimeout);
        var detached = 0;
        foreach (var number in ParseAttachedPorts(portOutput, host, port, busId))
        {
            var (exitCode, output) = Execute(executable, $"detach -p {number}", StopTimeout);
            if (exitCode == 0)
            {
                detached++;
                log($"detached port {number}");
            }
            else
            {
                log($"usbip detach -p {number} failed: {OneLine(output)}");
            }
        }

        return detached;
    }

    private static string OneLine(string text) =>
        text.Trim().Replace("\r\n", " | ", StringComparison.Ordinal).Replace('\n', ' ');

    private static (int ExitCode, string Output) Execute(string executable, string arguments, TimeSpan timeout)
    {
        var info = new ProcessStartInfo(executable, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        try
        {
            using var process = Process.Start(info);
            if (process is null)
                return (-1, "cannot start the process");

            var output = new StringBuilder();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }

                return (-1, "timed out");
            }

            output.Append(stdout.GetAwaiter().GetResult());
            output.Append(stderr.GetAwaiter().GetResult());
            return (process.ExitCode, output.ToString().Trim());
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return (-1, ex.Message);
        }
    }

    [GeneratedRegex(@"^Port\s+(\d+)\s*:")]
    private static partial Regex PortHeader();

    [GeneratedRegex(@"^[A-Za-z0-9._:-]+$")]
    private static partial Regex HostPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
    private static partial Regex BusIdPattern();
}
