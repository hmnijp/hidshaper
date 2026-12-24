using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace HidShaper.App;

/// <summary>
/// Per-user Windows startup registration via Task Scheduler (ONLOGON, highest privileges).
/// Scheduled tasks with "Run with highest privileges" launch the elevated GUI at logon
/// without showing a UAC prompt. A legacy HKCU Run value from older builds is removed.
/// </summary>
internal static class StartupRegistration
{
    private const string TaskNamePrefix = "HidShaper";
    private const string LegacyRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string LegacyValueName = "HidShaper";

    public static string ExecutablePath =>
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "hidshaper.exe");

    public static string Command => $"\"{ExecutablePath}\" --autostart";

    public static string TaskName => $"{TaskNamePrefix}-{CurrentUserSid()}";

    public static bool IsEnabled()
    {
        var (exitCode, _) = RunSchtasks("/Query", "/TN", TaskName);
        if (exitCode == 0)
        {
            DeleteLegacyRunValue();
            return true;
        }

        if (!LegacyRunExists())
            return false;

        // Migrate the old HKCU Run registration (which caused a UAC prompt at logon) to a
        // Task Scheduler ONLOGON task with highest privileges.
        try
        {
            Enable();
            return IsTaskPresent();
        }
        catch (Exception)
        {
            return LegacyRunExists();
        }
    }

    public static void Enable()
    {
        var (exitCode, output) = RunSchtasks(
            "/Create",
            "/TN", TaskName,
            "/TR", Command,
            "/SC", "ONLOGON",
            "/RL", "HIGHEST",
            "/F");
        if (exitCode != 0)
            throw new InvalidOperationException(DescribeFailure("schtasks /Create", exitCode, output));
        DeleteLegacyRunValue();
    }

    public static void Disable()
    {
        var (exitCode, output) = RunSchtasks("/Delete", "/TN", TaskName, "/F");
        if (exitCode != 0 && IsTaskPresent())
            throw new InvalidOperationException(DescribeFailure("schtasks /Delete", exitCode, output));
        DeleteLegacyRunValue();
    }

    private static bool IsTaskPresent() => RunSchtasks("/Query", "/TN", TaskName).ExitCode == 0;

    private static bool LegacyRunExists()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, writable: false);
            return key?.GetValue(LegacyValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private static void DeleteLegacyRunValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, writable: true);
            key?.DeleteValue(LegacyValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }
    }

    private static string CurrentUserSid()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User?.Value;
            if (!string.IsNullOrWhiteSpace(sid))
                return sid;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
        }

        var name = Environment.UserName;
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name)
            builder.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_');
        return builder.Length == 0 ? "user" : builder.ToString();
    }

    private static (int ExitCode, string Output) RunSchtasks(params string[] arguments)
    {
        var systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var executable = Path.Combine(systemDirectory, "schtasks.exe");
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(startInfo)
                                ?? throw new InvalidOperationException("cannot start schtasks.exe");
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15_000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                }

                throw new TimeoutException("schtasks.exe timed out");
            }

            var output = string.Join(" ", new[] { stdout.Trim(), stderr.Trim() },
                StringSplitOptions.RemoveEmptyEntries);
            return (process.ExitCode, output);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return (-1, ex.Message);
        }
    }

    private static string DescribeFailure(string action, int exitCode, string output) =>
        string.IsNullOrWhiteSpace(output)
            ? $"{action} failed with exit code {exitCode}"
            : $"{action} failed ({exitCode}): {output}";
}
