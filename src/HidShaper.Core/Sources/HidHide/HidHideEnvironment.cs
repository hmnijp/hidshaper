using System.IO;
using Microsoft.Win32;

namespace HidShaper.Core.Sources.HidHide;

/// <summary>
/// Best-effort detection of the HidHide filter driver (Nefarius). HidHide is optional and
/// never required at profile load time; it is checked when a profile using
/// <c>transport: "hidhide"</c> starts.
/// </summary>
public static class HidHideEnvironment
{
    public const string AccessDeniedHint =
        "HidHide does not hide the device or this application is not in HidHide's allow-list; " +
        "configure HidHide (hide the device and allow-list hidshaper.exe), " +
        "physically reconnect the device (unplug/replug) after enabling hiding/starting the server, " +
        "then press Refresh in the GUI and retry Start. " +
        "HidHide only hides HIDClass devices (gamepads, joysticks, vendor collections); " +
        "system keyboards/mice cannot be read this way, use source.transport \"rawinput\" for them.";

    public const string NotInstalledHint =
        "HidHide was not detected; install HidHide (Nefarius Software Solutions) and allow-list this application, " +
        "or use source.transport \"rawinput\" for system keyboard/mouse profiles.";

    private static readonly string[] ServiceNames = ["HidHide", "HidHideFilter"];

    public static bool IsInstalled()
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var name in ServiceNames)
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(
                        $@"SYSTEM\CurrentControlSet\Services\{name}", writable: false);
                    if (key is not null)
                        return true;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                }
            }
        }

        return FindCli() is not null;
    }

    public static string? FindCli()
    {
        var roots = new List<string>();
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programFiles))
            roots.Add(programFiles);
        if (!string.IsNullOrWhiteSpace(programFilesX86))
            roots.Add(programFilesX86);

        foreach (var root in roots)
        {
            foreach (var relative in new[]
                     {
                         Path.Combine("Nefarius Software Solutions", "HidHide", "HidHideCLI.exe"),
                         Path.Combine("Nefarius Software Solutions", "HidHide", "x64", "HidHideCLI.exe"),
                         Path.Combine("Nefarius Software Solutions", "HidHide", "x86", "HidHideCLI.exe"),
                     })
            {
                var path = Path.Combine(root, relative);
                if (File.Exists(path))
                    return path;
            }
        }

        var envPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var path = Path.Combine(dir.Trim(), "HidHideCLI.exe");
                if (File.Exists(path))
                    return path;
            }
            catch (ArgumentException)
            {
            }
        }

        return null;
    }
}
