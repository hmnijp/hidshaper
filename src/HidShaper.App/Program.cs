using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Threading.Tasks;
using HidShaper.Core.Storage;

namespace HidShaper.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        EnsureDefaultMappings(args);
        if (args.Length == 0 || args[0] == "--gui" || args[0] == "--autostart")
        {
            HideOwnedConsole();
            RunGui(args.Any(a => a == "--autostart"));
            return 0;
        }

        return HidShaper.Cli.Program.Run(args);
    }

    /// <summary>
    /// Extracts the mappings embedded in the executable when no profiles directory exists.
    /// Explicit --profiles / HIDSHAPER_PROFILES are never overridden.
    /// </summary>
    private static void EnsureDefaultMappings(string[] args)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HIDSHAPER_PROFILES")))
                return;
            if (args.Any(a => a == "--profiles" || a.StartsWith("--profiles=", StringComparison.Ordinal)))
                return;

            var paths = AppPaths.Current;
            var hasRoot = paths.ProfileRoots.Any(r =>
                Directory.Exists(Path.Combine(r, "devices")) || Directory.Exists(Path.Combine(r, "profiles")));
            if (hasRoot)
                return;

            MappingsBootstrap.ExtractEmbedded(typeof(Program).Assembly, MappingsBootstrap.ResourcePrefix, paths.ProfilesRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // best effort: commands will report the missing profiles directory
        }
    }

    /// <summary>
    /// The executable is a console app so CLI works normally in cmd/PowerShell.
    /// When started as GUI without a parent console (double-click), hide the
    /// console window created for this process.
    /// </summary>
    private static void HideOwnedConsole()
    {
        try
        {
            if (GetConsoleWindow() == IntPtr.Zero)
                return;
            var processes = new uint[4];
            var count = GetConsoleProcessList(processes, (uint)processes.Length);
            if (count != 1)
                return; // attached to an existing console: leave it alone
            ShowWindow(GetConsoleWindow(), SwHide);
            FreeConsole();
        }
        catch (Exception)
        {
        }
    }

    private const int SwHide = 0;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private static void RunGui(bool autoStart)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            TraceLog.Flush();
            AppLog.Crash(e.ExceptionObject as Exception, "AppDomain unhandled exception");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Crash(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("Themes/Modern.xaml", UriKind.Relative),
        });
        app.DispatcherUnhandledException += (_, e) =>
        {
            TraceLog.Flush();
            AppLog.Crash(e.Exception, "Dispatcher unhandled exception");
            MessageBox.Show(e.Exception.ToString(), "HidShaper", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
        try
        {
            app.Run(new MainWindow(autoStart));
        }
        finally
        {
            TraceLog.EndSession();
            AppLog.Shutdown();
        }
    }
}
