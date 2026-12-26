using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HidShaper.Core.Dependencies;

namespace HidShaper.App;

internal sealed record DependencyInstallResult(bool Success, bool RebootRequired, string Message, string? ReleaseUrl = null);

/// <summary>
/// Installs runtime dependencies by running winget in a visible console window.
/// HidShaper does not download or execute installers itself.
/// </summary>
internal static class DependencyInstaller
{
    public static string? FindWinget()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), "winget.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
            }
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var alias = Path.Combine(local, "Microsoft", "WindowsApps", "winget.exe");
        return File.Exists(alias) ? alias : null;
    }

    public static bool IsWingetAvailable() => FindWinget() is not null;

    public static string BuildWingetArguments(DependencyKind kind) =>
        $"install --id {KindWingetId(kind)} -e --accept-package-agreements --accept-source-agreements";

    public static async Task<DependencyInstallResult> InstallAsync(
        DependencyKind kind,
        Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var winget = FindWinget();
        var status = GetStatus(kind);
        if (winget is null)
        {
            return new DependencyInstallResult(false, false,
                $"winget is not available. Download and install {KindName(kind)} manually using the direct link above, then press Recheck.",
                status.ReleaseUrl);
        }

        progress?.Invoke($"Installing {KindName(kind)} with winget in a separate window...");
        try
        {
            var info = new ProcessStartInfo(winget)
            {
                UseShellExecute = true,
                Arguments = BuildWingetArguments(kind),
                WindowStyle = ProcessWindowStyle.Normal,
            };
            using var process = Process.Start(info) ?? throw new InvalidOperationException($"cannot start {winget}");
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                throw;
            }

            if (process.ExitCode == 0)
            {
                var after = GetStatus(kind);
                if (after.Supported)
                    return new DependencyInstallResult(true, false, "Installed with winget.");

                return new DependencyInstallResult(false, false,
                    $"winget finished, but {KindName(kind)} is still not detected. Use the direct download link above or press Recheck after a reboot.",
                    after.ReleaseUrl);
            }

            return new DependencyInstallResult(false, false,
                $"winget exited with code {process.ExitCode}. Use the direct download link above, then press Recheck.",
                status.ReleaseUrl);
        }
        catch (OperationCanceledException)
        {
            return new DependencyInstallResult(false, false, "Installation cancelled.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return new DependencyInstallResult(false, false,
                $"Cannot run winget: {ex.Message}. Use the direct download link above, then press Recheck.",
                status.ReleaseUrl);
        }
    }

    private static DependencyStatus GetStatus(DependencyKind kind) =>
        kind == DependencyKind.UsbIpWin2 ? DependencyChecker.CheckUsbIp() : DependencyChecker.CheckHidHide();

    private static string KindName(DependencyKind kind) =>
        kind == DependencyKind.UsbIpWin2 ? "usbip-win2" : "HidHide";

    private static string KindWingetId(DependencyKind kind) =>
        kind == DependencyKind.UsbIpWin2 ? DependencyChecker.UsbIpWingetId : DependencyChecker.HidHideWingetId;
}
