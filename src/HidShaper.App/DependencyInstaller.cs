using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HidShaper.Core.Dependencies;

namespace HidShaper.App;

internal sealed record DependencyInstallResult(bool Success, bool RebootRequired, string Message, string? ReleaseUrl = null);

/// <summary>
/// Installs runtime dependencies via winget (default) and falls back to the official
/// installer downloaded from GitHub releases when winget is unavailable or fails.
/// </summary>
internal static class DependencyInstaller
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("HidShaper/1.0");
        return client;
    }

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

    public static async Task<DependencyInstallResult> InstallAsync(
        DependencyKind kind,
        Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var winget = FindWinget();
        string wingetFailure;
        if (winget is not null)
        {
            progress?.Invoke($"Installing {KindName(kind)} via winget...");
            try
            {
                var result = await RunProcessAsync(
                    winget,
                    [
                        "install", "--id", KindWingetId(kind), "--exact", "--silent",
                        "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity",
                    ],
                    progress, cancellationToken, visible: false);
                if (result.ExitCode == 0)
                {
                    progress?.Invoke("winget finished.");
                    return new DependencyInstallResult(true, false, "Installed via winget.");
                }

                wingetFailure = $"winget exited with code {result.ExitCode}.";
            }
            catch (OperationCanceledException)
            {
                return new DependencyInstallResult(false, false, "Installation cancelled.");
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                wingetFailure = ex.Message;
            }
        }
        else
        {
            wingetFailure = "winget is not available.";
        }

        progress?.Invoke($"winget: {wingetFailure} Downloading the official installer...");
        try
        {
            return await InstallFromGitHubAsync(kind, progress, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new DependencyInstallResult(false, false, "Installation cancelled.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException or InvalidOperationException)
        {
            var status = kind switch
            {
                DependencyKind.UsbIpWin2 => DependencyChecker.CheckUsbIp(),
                _ => DependencyChecker.CheckHidHide(),
            };
            return new DependencyInstallResult(false, false,
                $"Installation failed: {ex.Message}. Open the download page manually: {status.ReleaseUrl}",
                status.ReleaseUrl);
        }
    }

    private static async Task<DependencyInstallResult> InstallFromGitHubAsync(
        DependencyKind kind,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        var (repo, assetPredicate, releaseUrl) = kind switch
        {
            DependencyKind.UsbIpWin2 => ("vadimgrn/usbip-win2", (Func<string, bool>)(n =>
                n.Contains("x64", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)),
                DependencyChecker.UsbIpReleaseUrl),
            _ => ("nefarius/HidHide", (Func<string, bool>)(n =>
                n.Contains("x64", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)),
                DependencyChecker.HidHideReleaseUrl),
        };

        using var json = JsonDocument.Parse(await Http.GetStringAsync(
            $"https://api.github.com/repos/{repo}/releases/latest", cancellationToken));
        var assets = json.RootElement.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Array
            ? assetsElement.EnumerateArray().ToList()
            : [];
        var asset = assets
            .Select(a => new
            {
                Name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                Url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "",
            })
            .FirstOrDefault(a => a.Url.Length > 0 && assetPredicate(a.Name))
            ?? throw new InvalidOperationException("no x64 .exe asset found in the latest GitHub release");

        var directory = Path.Combine(Path.GetTempPath(), "HidShaper-deps");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, Path.GetFileName(asset.Url));
        progress?.Invoke($"Downloading {Path.GetFileName(file)}...");
        using (var response = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output, cancellationToken);
        }

        progress?.Invoke($"Running {Path.GetFileName(file)}...");
        var result = kind == DependencyKind.UsbIpWin2
            ? await RunProcessAsync(file, ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"], progress, cancellationToken, visible: false)
            : await RunProcessAsync(file, [], progress, cancellationToken, visible: true);
        if (result.ExitCode is 0 or 3010)
        {
            var reboot = result.ExitCode == 3010;
            return new DependencyInstallResult(true, reboot,
                reboot ? "Installed; a reboot is required." : "Installed from the official installer.", releaseUrl);
        }

        return new DependencyInstallResult(false, false,
            $"Installer exited with code {result.ExitCode}. Open the download page manually: {releaseUrl}", releaseUrl);
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(
        string file,
        IReadOnlyList<string> arguments,
        Action<string>? progress,
        CancellationToken cancellationToken,
        bool visible)
    {
        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = visible,
            CreateNoWindow = !visible,
            RedirectStandardOutput = !visible,
            RedirectStandardError = !visible,
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"cannot start {file}");
        var output = new StringBuilder();
        if (!visible)
        {
            process.OutputDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data))
                    return;
                lock (output)
                    output.AppendLine(e.Data);
                progress?.Invoke(e.Data.Trim());
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data))
                    return;
                lock (output)
                    output.AppendLine(e.Data);
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception) { }
            throw;
        }

        lock (output)
            return (process.ExitCode, output.ToString());
    }

    private static string KindName(DependencyKind kind) =>
        kind == DependencyKind.UsbIpWin2 ? "usbip-win2" : "HidHide";

    private static string KindWingetId(DependencyKind kind) =>
        kind == DependencyKind.UsbIpWin2 ? DependencyChecker.UsbIpWingetId : DependencyChecker.HidHideWingetId;
}
