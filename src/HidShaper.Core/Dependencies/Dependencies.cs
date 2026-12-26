using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using HidShaper.Core.Sources.HidHide;
using HidShaper.Core.UsbIp;
using Microsoft.Win32;

namespace HidShaper.Core.Dependencies;

public enum DependencyKind
{
    UsbIpWin2,
    HidHide,
}

/// <summary>Status of one external dependency at runtime.</summary>
public sealed record DependencyStatus(
    DependencyKind Kind,
    string Id,
    string Name,
    string Description,
    Version MinimumVersion,
    string WingetId,
    string HomepageUrl,
    string ReleaseUrl,
    string DownloadUrl,
    string InstallCommand,
    bool Installed,
    Version? InstalledVersion,
    bool Supported,
    bool Outdated,
    string? Path,
    string Summary)
{
    public bool NeedsAttention => !Installed || Outdated;
}

/// <summary>Detection and minimum-version rules for usbip-win2 and HidHide.</summary>
public static partial class DependencyChecker
{
    public const string UsbIpWingetId = "vadimgrn.usbip-win2";
    public const string HidHideWingetId = "Nefarius.HidHide";
    public const string DotNet8WingetId = "Microsoft.DotNet.DesktopRuntime.8";
    public const string UsbIpHomepageUrl = "https://github.com/vadimgrn/usbip-win2";
    public const string HidHideHomepageUrl = "https://github.com/nefarius/HidHide";
    public const string DotNet8HomepageUrl = "https://dotnet.microsoft.com/download/dotnet/8.0";
    public const string UsbIpReleaseUrl = "https://github.com/vadimgrn/usbip-win2/releases";
    public const string HidHideReleaseUrl = "https://github.com/nefarius/HidHide/releases";
    public const string UsbIpDownloadUrl =
        "https://github.com/vadimgrn/usbip-win2/releases/download/v.0.9.8.1/USBip-0.9.8.1-x64.exe";
    public const string HidHideDownloadUrl =
        "https://github.com/nefarius/HidHide/releases/download/v1.5.230.0/HidHide_1.5.230_x64.exe";
    public const string DotNet8DownloadUrl =
        "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe";

    /// <summary>First usbip-win2 release with --receive-mode=low-latency.</summary>
    public static readonly Version UsbIpMinimumVersion = new(0, 9, 8, 0);
    public static readonly Version UsbIpRecommendedVersion = new(0, 9, 8, 1);

    /// <summary>HidHide 1.4.186 is the first 1.4 line release with the current watchdog/CLI layout.</summary>
    public static readonly Version HidHideMinimumVersion = new(1, 4, 186, 0);

    public static string WingetCommand(string wingetId) =>
        $"winget install --id {wingetId} -e --accept-package-agreements --accept-source-agreements";

    public static IReadOnlyList<DependencyStatus> CheckRuntimeDependencies() => [CheckUsbIp(), CheckHidHide()];

    public static DependencyStatus CheckUsbIp(string? path = null, Version? version = null, bool? installed = null)
    {
        if (path is null && version is null && installed is null)
        {
            path = UsbIpAttach.FindExecutable();
            version = GetUsbIpVersion(path);
        }

        return Evaluate(
            DependencyKind.UsbIpWin2, "usbip-win2", "usbip-win2", "USB/IP for Windows",
            UsbIpMinimumVersion, UsbIpWingetId, UsbIpHomepageUrl, UsbIpReleaseUrl,
            UsbIpDownloadUrl, path, version, installed);
    }

    public static DependencyStatus CheckHidHide(string? path = null, Version? version = null, bool? installed = null)
    {
        if (path is null && version is null && installed is null)
        {
            installed = HidHideEnvironment.IsInstalled();
            path = HidHideEnvironment.FindCli();
            version = path is not null ? GetFileVersion(path) : ReadHidHideRegistryVersion();
        }
        else if (installed is null)
        {
            installed = path is not null || version is not null;
        }

        return Evaluate(
            DependencyKind.HidHide, "hidhide", "HidHide", "Hides HID devices from other applications",
            HidHideMinimumVersion, HidHideWingetId, HidHideHomepageUrl,
            HidHideReleaseUrl, HidHideDownloadUrl, path, version, installed);
    }

    public static DependencyStatus Evaluate(
        DependencyKind kind,
        string id,
        string name,
        string description,
        Version minimumVersion,
        string wingetId,
        string homepageUrl,
        string releaseUrl,
        string downloadUrl,
        string? path,
        Version? installedVersion,
        bool? installed = null)
    {
        var isInstalled = installed ?? (path is not null || installedVersion is not null);
        var normalized = installedVersion is null ? null : Normalize(installedVersion);
        var minimum = Normalize(minimumVersion);
        var outdated = isInstalled && normalized is not null && normalized < minimum;
        var supported = isInstalled && !outdated;
        var summary = !isInstalled
            ? "not installed"
            : normalized is null
                ? "installed (version unknown)"
                : outdated
                    ? $"installed {Format(normalized)} (outdated)"
                    : $"installed {Format(normalized)}";
        if (supported && kind == DependencyKind.UsbIpWin2 && normalized is not null &&
            normalized < Normalize(UsbIpRecommendedVersion))
        {
            summary += " (0.9.8.1+ recommended)";
        }

        return new DependencyStatus(
            kind, id, name, description, minimum, wingetId, homepageUrl, releaseUrl,
            downloadUrl, WingetCommand(wingetId), isInstalled, normalized, supported, outdated, path, summary);
    }

    public static Version? GetUsbIpVersion(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        var fileVersion = GetFileVersion(path);
        if (fileVersion is not null)
            return fileVersion;

        try
        {
            var info = new ProcessStartInfo(path, "--version")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(info);
            if (process is null)
                return null;
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(3000))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }
            return ParseVersion(output) ?? ParseVersion(error);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    public static Version? GetFileVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return ParseVersion(info.FileVersion) ?? ParseVersion(info.ProductVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return null;
        }
    }

    private static Version? ReadHidHideRegistryVersion()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Nefarius Software Solutions e.U.\HidHide\Version", writable: false);
            if (key is null)
                return null;
            foreach (var valueName in new[] { "", "Version" })
            {
                if (key.GetValue(valueName) is { } value && ParseVersion(Convert.ToString(value, CultureInfo.InvariantCulture)) is { } parsed)
                    return parsed;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }

        return null;
    }

    /// <summary>Extracts the first dotted numeric version from text (e.g. "0.9.8.1", "USBip 0.9.8.1").</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var matches = VersionPattern().Matches(text);
        if (matches.Count == 0)
            return null;
        return Version.TryParse(matches[0].Value, out var parsed) ? Normalize(parsed) : null;
    }

    public static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    public static string Format(Version version)
    {
        var text = $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        return version.Revision > 0 ? text + "." + version.Revision : text;
    }

    [GeneratedRegex(@"[0-9]+(?:\.[0-9]+){1,3}")]
    private static partial Regex VersionPattern();
}
