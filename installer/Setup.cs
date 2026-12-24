using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("HidShaper Setup")]
[assembly: AssemblyProduct("HidShaper")]
[assembly: AssemblyDescription("HidShaper installer")]
[assembly: AssemblyCompany("hmnijp")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace HidShaperSetup
{
    internal static class Const
    {
        public const string AppName = "HidShaper";
        public const string AppExe = "hidshaper.exe";
        public const string UninstallExe = "Uninstall.exe";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\HidShaper";
        public const string Version = "1.0.0";
        public const string Publisher = "hmnijp";
        public const string DefaultDir = @"C:\Program Files\HidShaper";
        public const string Net8Page = "https://dotnet.microsoft.com/download/dotnet/8.0";
        public const string Net8Direct = "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe";
        public const string UsbIpWinget = "vadimgrn.usbip-win2";
        public const string UsbIpReleases = "https://github.com/vadimgrn/usbip-win2/releases";
        public const string HidHideWinget = "Nefarius.HidHide";
        public const string HidHideReleases = "https://github.com/nefarius/HidHide/releases";
        public static readonly Version Net8Min = new Version(8, 0, 0, 0);
        public static readonly Version UsbIpMin = new Version(0, 9, 8, 0);
        public static readonly Version UsbIpTested = new Version(0, 9, 8, 1);
        public static readonly Version HidHideMin = new Version(1, 4, 186, 0);
        public static readonly Version HidHideTested = new Version(1, 5, 230, 0);
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            bool silent = false;
            bool uninstall = false;
            bool noDeps = false;
            bool desktop = true;
            bool startMenu = true;
            bool launch = true;
            string dir = null;
            foreach (string a in args)
            {
                if (a == "--uninstall") uninstall = true;
                else if (a == "--silent" || a == "/S") silent = true;
                else if (a == "--no-deps") noDeps = true;
                else if (a == "--no-desktop") desktop = false;
                else if (a == "--no-startmenu") startMenu = false;
                else if (a == "--no-launch") launch = false;
                else if (a.StartsWith("--dir=")) dir = a.Substring(6).Trim('"');
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (uninstall)
                return Uninstaller.Run(silent);

            if (silent)
            {
                try
                {
                    string target = dir ?? Const.DefaultDir;
                    if (!noDeps)
                    {
                        if (!DependencyHelper.DotNet8Status().Supported)
                            DependencyHelper.InstallNet8(null);
                        if (!DependencyHelper.UsbIpStatus().Supported)
                            DependencyHelper.InstallUsbIp(null);
                    }
                    Installer.Install(target, desktop, startMenu, launch, null);
                    if (launch) Installer.StartApp(target);
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex.Message);
                    return 1;
                }
            }

            Application.Run(new SetupForm(dir ?? Const.DefaultDir));
            return 0;
        }
    }

    internal sealed class DependencyState
    {
        public bool Installed;
        public bool Supported;
        public Version Version;
        public string Summary;
    }

    internal static class DependencyHelper
    {
        public static Version ParseVersion(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            Match m = Regex.Match(text, @"[0-9]+(?:\.[0-9]+){1,3}");
            if (!m.Success) return null;
            Version v;
            if (!Version.TryParse(m.Value, out v)) return null;
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        }

        public static string Format(Version v)
        {
            string s = v.Major + "." + v.Minor + "." + Math.Max(0, v.Build);
            if (v.Revision > 0) s += "." + v.Revision;
            return s;
        }

        public static DependencyState DotNet8Status()
        {
            Version best = null;
            string[] roots =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.WindowsDesktop.App"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "dotnet", "shared", "Microsoft.WindowsDesktop.App"),
            };
            foreach (string root in roots)
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string d in Directory.GetDirectories(root))
                    {
                        Version v = ParseVersion(Path.GetFileName(d));
                        if (v != null && v.Major == 8 && (best == null || v > best)) best = v;
                    }
                }
                catch { }
            }
            return MakeState(best, Const.Net8Min, null, "not installed", "installed (version unknown)");
        }

        public static string FindUsbIp()
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string[] candidates =
            {
                Path.Combine(pf, "USBip", "usbip.exe"),
                Path.Combine(pf, "usbip-win2", "usbip.exe"),
            };
            foreach (string c in candidates)
            {
                try { if (File.Exists(c)) return c; } catch { }
            }
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(Path.PathSeparator))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    string c = Path.Combine(dir.Trim(), "usbip.exe");
                    if (File.Exists(c)) return c;
                }
                catch { }
            }
            return null;
        }

        public static string FindHidHideCli()
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string[] candidates =
            {
                Path.Combine(pf, "Nefarius Software Solutions", "HidHide", "HidHideCLI.exe"),
                Path.Combine(pf, "Nefarius Software Solutions", "HidHide", "x64", "HidHideCLI.exe"),
                Path.Combine(pf, "Nefarius Software Solutions", "HidHide", "x86", "HidHideCLI.exe"),
            };
            foreach (string c in candidates)
            {
                try { if (File.Exists(c)) return c; } catch { }
            }
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(Path.PathSeparator))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    string c = Path.Combine(dir.Trim(), "HidHideCLI.exe");
                    if (File.Exists(c)) return c;
                }
                catch { }
            }
            return null;
        }

        public static bool HidHideServiceInstalled()
        {
            foreach (string name in new[] { "HidHide", "HidHideFilter" })
            {
                try
                {
                    using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name))
                    {
                        if (key != null) return true;
                    }
                }
                catch { }
            }
            return false;
        }

        public static Version FileVersion(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return null;
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
                return ParseVersion(info.FileVersion) ?? ParseVersion(info.ProductVersion);
            }
            catch { return null; }
        }

        public static Version HidHideRegistryVersion()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Nefarius Software Solutions e.U.\HidHide\Version"))
                {
                    if (key == null) return null;
                    return ParseVersion(Convert.ToString(key.GetValue("")) ?? Convert.ToString(key.GetValue("Version")));
                }
            }
            catch { return null; }
        }

        public static DependencyState UsbIpStatus()
        {
            string exe = FindUsbIp();
            Version v = FileVersion(exe);
            return MakeState(exe == null ? null : (v ?? new Version(0, 0, 0, 0)), Const.UsbIpMin, exe,
                "not installed", "installed (version unknown)");
        }

        public static DependencyState HidHideStatus()
        {
            string cli = FindHidHideCli();
            Version v = FileVersion(cli) ?? HidHideRegistryVersion();
            bool installed = HidHideServiceInstalled() || cli != null;
            if (!installed)
                return new DependencyState { Installed = false, Supported = false, Summary = "not installed" };
            if (v == null)
                return new DependencyState { Installed = true, Supported = true, Summary = "installed (version unknown)" };
            bool ok = v >= Const.HidHideMin;
            return new DependencyState
            {
                Installed = true, Supported = ok, Version = v,
                Summary = ok ? "installed " + Format(v) : "installed " + Format(v) + " (outdated)"
            };
        }

        private static DependencyState MakeState(Version v, Version min, string path, string missingText, string unknownText)
        {
            if (v == null)
                return new DependencyState { Installed = false, Supported = false, Summary = missingText };
            if (v == new Version(0, 0, 0, 0) && path == null)
                return new DependencyState { Installed = false, Supported = false, Summary = missingText };
            if (v == new Version(0, 0, 0, 0))
                return new DependencyState { Installed = true, Supported = true, Summary = unknownText };
            bool ok = v >= min;
            return new DependencyState
            {
                Installed = true, Supported = ok, Version = v,
                Summary = ok ? "installed " + Format(v) : "installed " + Format(v) + " (outdated)"
            };
        }

        public static string FindWinget()
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(Path.PathSeparator))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    string c = Path.Combine(dir.Trim(), "winget.exe");
                    if (File.Exists(c)) return c;
                }
                catch { }
            }
            string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
            return File.Exists(local) ? local : null;
        }

        private static bool RunWinget(string packageId, Action<string> status)
        {
            string winget = FindWinget();
            if (winget == null) return false;
            if (status != null) status("Installing " + packageId + " via winget...");
            try
            {
                return RunProcess(winget,
                    "install --id " + packageId + " --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
                    false, status) == 0;
            }
            catch { return false; }
        }

        private static int RunProcess(string file, string arguments, bool visible, Action<string> status)
        {
            ProcessStartInfo info = new ProcessStartInfo(file, arguments);
            info.UseShellExecute = visible;
            info.CreateNoWindow = !visible;
            using (Process p = Process.Start(info))
            {
                if (p == null) return -1;
                DateTime deadline = DateTime.UtcNow.AddMinutes(15);
                while (!p.WaitForExit(1000))
                {
                    if (DateTime.UtcNow > deadline)
                    {
                        try { p.Kill(); } catch { }
                        return -1;
                    }
                }
                return p.ExitCode;
            }
        }

        private static string GitHubLatestX64Exe(string repo)
        {
            using (WebClient wc = new WebClient())
            {
                wc.Encoding = Encoding.UTF8;
                wc.Headers.Add("User-Agent", "HidShaper-Setup/1.0");
                string json = wc.DownloadString("https://api.github.com/repos/" + repo + "/releases/latest");
                MatchCollection matches = Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\"");
                foreach (Match m in matches)
                {
                    string url = m.Groups[1].Value;
                    string name;
                    try { name = Path.GetFileName(new Uri(url).AbsolutePath); } catch { continue; }
                    if (name.IndexOf("x64", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        return url;
                }
            }
            throw new InvalidOperationException("no x64 .exe asset in the latest release of " + repo);
        }

        private static string Download(string url, string fileName, Action<string> status)
        {
            string dir = Path.Combine(Path.GetTempPath(), "HidShaper-setup");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, fileName);
            if (status != null) status("Downloading " + fileName + "...");
            using (WebClient wc = new WebClient())
            {
                wc.Encoding = Encoding.UTF8;
                wc.Headers.Add("User-Agent", "HidShaper-Setup/1.0");
                wc.DownloadFile(url, file);
            }
            return file;
        }

        public static bool InstallNet8(Action<string> status)
        {
            if (RunWinget("Microsoft.DotNet.DesktopRuntime.8", status))
                return DotNet8Status().Supported;
            string file = Download(Const.Net8Direct, "windowsdesktop-runtime-8.0-win-x64.exe", status);
            if (status != null) status("Installing .NET 8 Desktop Runtime...");
            int code = RunProcess(file, "/install /quiet /norestart", false, status);
            return code == 0 || code == 3010;
        }

        public static bool InstallUsbIp(Action<string> status)
        {
            if (RunWinget(Const.UsbIpWinget, status))
                return UsbIpStatus().Supported;
            string url = GitHubLatestX64Exe("vadimgrn/usbip-win2");
            string file = Download(url, Path.GetFileName(new Uri(url).AbsolutePath), status);
            if (status != null) status("Installing usbip-win2...");
            int code = RunProcess(file, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", false, status);
            return code == 0 || code == 3010;
        }

        public static bool InstallHidHide(Action<string> status)
        {
            if (RunWinget(Const.HidHideWinget, status))
                return HidHideStatus().Supported;
            string url = GitHubLatestX64Exe("nefarius/HidHide");
            string file = Download(url, Path.GetFileName(new Uri(url).AbsolutePath), status);
            if (status != null) status("Running HidHide installer (follow its prompts)...");
            int code = RunProcess(file, "", true, status);
            return code == 0 || HidHideStatus().Installed;
        }
    }

    internal static class Installer
    {
        public static void Install(string dir, bool desktop, bool startMenu, bool launch, Action<string> status)
        {
            dir = Path.GetFullPath(dir);
            if (status != null) status("Preparing " + dir + "...");
            Directory.CreateDirectory(dir);

            foreach (Process p in Process.GetProcessesByName("hidshaper"))
            {
                try { p.Kill(); p.WaitForExit(3000); } catch { }
            }

            if (status != null) status("Extracting application...");
            ExtractPayload(dir, status);

            string setupExe = Process.GetCurrentProcess().MainModule.FileName;
            string uninstallPath = Path.Combine(dir, Const.UninstallExe);
            if (!string.Equals(Path.GetFullPath(setupExe), Path.GetFullPath(uninstallPath), StringComparison.OrdinalIgnoreCase))
                File.Copy(setupExe, uninstallPath, true);

            string exePath = Path.Combine(dir, Const.AppExe);
            if (desktop)
            {
                string commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                if (!string.IsNullOrEmpty(commonDesktop))
                    CreateShortcut(Path.Combine(commonDesktop, Const.AppName + ".lnk"), exePath, dir);
                string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!string.IsNullOrEmpty(userDesktop) && !string.Equals(commonDesktop, userDesktop, StringComparison.OrdinalIgnoreCase))
                    CreateShortcut(Path.Combine(userDesktop, Const.AppName + ".lnk"), exePath, dir);
            }
            if (startMenu)
            {
                string programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs");
                if (!string.IsNullOrEmpty(programs))
                {
                    Directory.CreateDirectory(programs);
                    CreateShortcut(Path.Combine(programs, Const.AppName + ".lnk"), exePath, dir);
                }
            }

            if (status != null) status("Registering in Apps & features...");
            long sizeKb = 0;
            try
            {
                foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    sizeKb += new FileInfo(f).Length;
                sizeKb = Math.Max(1, sizeKb / 1024);
            }
            catch { }

            using (RegistryKey key = Registry.LocalMachine.CreateSubKey(Const.UninstallKey))
            {
                key.SetValue("DisplayName", Const.AppName);
                key.SetValue("DisplayVersion", Const.Version);
                key.SetValue("Publisher", Const.Publisher);
                key.SetValue("InstallLocation", dir);
                key.SetValue("DisplayIcon", exePath + ",0");
                key.SetValue("UninstallString", "\"" + uninstallPath + "\" --uninstall");
                key.SetValue("QuietUninstallString", "\"" + uninstallPath + "\" --uninstall /S");
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                key.SetValue("EstimatedSize", (int)sizeKb, RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            if (status != null) status("Installation complete.");
        }

        public static void StartApp(string dir)
        {
            string exePath = Path.Combine(dir, Const.AppExe);
            if (File.Exists(exePath))
                Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = dir, UseShellExecute = true });
        }

        private static void ExtractPayload(string dir, Action<string> status)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string resource = null;
            foreach (string name in asm.GetManifestResourceNames())
            {
                if (name.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase)) { resource = name; break; }
            }
            if (resource == null) throw new InvalidOperationException("Installer payload is missing.");
            using (Stream s = asm.GetManifestResourceStream(resource))
            using (ZipArchive zip = new ZipArchive(s, ZipArchiveMode.Read))
            {
                string root = Path.GetFullPath(dir);
                if (!root.EndsWith(Path.DirectorySeparatorChar.ToString())) root += Path.DirectorySeparatorChar;
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                    if (string.IsNullOrEmpty(rel) || rel.EndsWith(Path.DirectorySeparatorChar.ToString())) continue;
                    string target = Path.GetFullPath(Path.Combine(dir, rel));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Bad payload entry: " + entry.FullName);
                    string parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    using (Stream input = entry.Open())
                    using (FileStream output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                        input.CopyTo(output);
                }
            }
        }

        private static void CreateShortcut(string lnkPath, string targetPath, string workingDir)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = workingDir;
            shortcut.IconLocation = targetPath + ",0";
            shortcut.Description = Const.AppName;
            shortcut.Save();
        }
    }

    internal static class Uninstaller
    {
        public static int Run(bool silent)
        {
            if (!silent)
            {
                DialogResult r = MessageBox.Show(
                    "Remove " + Const.AppName + " from this computer?",
                    Const.AppName + " Setup", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) return 0;
            }

            foreach (Process p in Process.GetProcessesByName("hidshaper"))
            {
                try { p.Kill(); p.WaitForExit(3000); } catch { }
            }

            RemoveFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), Const.AppName + ".lnk"));
            RemoveFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Const.AppName + ".lnk"));
            RemoveFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs", Const.AppName + ".lnk"));
            RemoveFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", Const.AppName + ".lnk"));

            try { Registry.LocalMachine.DeleteSubKeyTree(Const.UninstallKey, false); } catch { }

            string dir = null;
            try { dir = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName); } catch { }

            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                try
                {
                    foreach (string f in Directory.GetFiles(dir))
                    {
                        if (string.Equals(Path.GetFileName(f), Const.UninstallExe, StringComparison.OrdinalIgnoreCase)) continue;
                        try { File.Delete(f); } catch { }
                    }
                    foreach (string d in Directory.GetDirectories(dir))
                    {
                        try { Directory.Delete(d, true); } catch { }
                    }
                }
                catch { }

                try
                {
                    string exeName = Path.GetFileName(Process.GetCurrentProcess().MainModule.FileName);
                    string args = "/c ping 127.0.0.1 -n 2 >nul & del /f /q \"" + exeName + "\" & rmdir /s /q \"" + dir + "\"";
                    Process.Start(new ProcessStartInfo("cmd.exe", args)
                    {
                        WindowStyle = ProcessWindowStyle.Hidden,
                        CreateNoWindow = true,
                        UseShellExecute = false,
                    });
                }
                catch { }
            }

            if (!silent)
                MessageBox.Show(Const.AppName + " has been removed. User settings in %LOCALAPPDATA%\\HidShaper were kept.",
                    Const.AppName + " Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        private static void RemoveFile(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    internal sealed class SetupForm : Form
    {
        private sealed class DependencyRow
        {
            public CheckBox Check;
            public Label Status;
            public LinkLabel Link;
            public Func<Action<string>, bool> Install;
            public Func<DependencyState> CheckState;
            public bool DefaultChecked;
        }

        private readonly TextBox _dirBox;
        private readonly CheckBox _chkDesktop;
        private readonly CheckBox _chkStartMenu;
        private readonly CheckBox _chkLaunch;
        private readonly Button _btnInstall;
        private readonly Button _btnCancel;
        private readonly Button _btnBrowse;
        private readonly Label _status;
        private readonly List<DependencyRow> _rows = new List<DependencyRow>();

        public SetupForm(string initialDir)
        {
            Text = Const.AppName + " Setup";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(660, 500);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Label title = new Label();
            title.Text = "Install " + Const.AppName + " " + Const.Version;
            title.Font = new Font(Font.FontFamily, 14f, FontStyle.Bold);
            title.AutoSize = true;
            title.Location = new Point(18, 14);
            Controls.Add(title);

            Label hint = new Label();
            hint.Text = "The installer copies the application; configs and settings are stored in %LOCALAPPDATA%\\HidShaper. The application requires .NET 8 Desktop Runtime at run time; external tools can be selected below.";
            hint.AutoSize = false;
            hint.Size = new Size(620, 34);
            hint.Location = new Point(20, 46);
            Controls.Add(hint);

            GroupBox deps = new GroupBox();
            deps.Text = "Dependencies";
            deps.Location = new Point(20, 86);
            deps.Size = new Size(620, 214);
            Controls.Add(deps);

            AddDependencyRow(deps, 0, ".NET 8 Desktop Runtime (x64)", 8,
                "Minimum 8.0.x, tested with the current 8.0 release", Const.Net8Page,
                DependencyHelper.DotNet8Status, DependencyHelper.InstallNet8, true);
            AddDependencyRow(deps, 1, "usbip-win2 (required for USB/IP)", 76,
                "Minimum " + DependencyHelper.Format(Const.UsbIpMin) + ", tested " + DependencyHelper.Format(Const.UsbIpTested), Const.UsbIpReleases,
                DependencyHelper.UsbIpStatus, DependencyHelper.InstallUsbIp, true);
            AddDependencyRow(deps, 2, "HidHide (optional, hides HID devices)", 144,
                "Minimum " + DependencyHelper.Format(Const.HidHideMin) + ", tested " + DependencyHelper.Format(Const.HidHideTested), Const.HidHideReleases,
                DependencyHelper.HidHideStatus, DependencyHelper.InstallHidHide, false);

            Label dirLabel = new Label();
            dirLabel.Text = "Install folder:";
            dirLabel.AutoSize = true;
            dirLabel.Location = new Point(20, 314);
            Controls.Add(dirLabel);

            _dirBox = new TextBox();
            _dirBox.Text = initialDir;
            _dirBox.Location = new Point(20, 334);
            _dirBox.Width = 520;
            Controls.Add(_dirBox);

            _btnBrowse = new Button();
            _btnBrowse.Text = "Browse...";
            _btnBrowse.Location = new Point(548, 332);
            _btnBrowse.Width = 92;
            _btnBrowse.Click += BtnBrowse_Click;
            Controls.Add(_btnBrowse);

            _chkDesktop = new CheckBox();
            _chkDesktop.Text = "Create desktop shortcut";
            _chkDesktop.Checked = true;
            _chkDesktop.AutoSize = true;
            _chkDesktop.Location = new Point(20, 372);
            Controls.Add(_chkDesktop);

            _chkStartMenu = new CheckBox();
            _chkStartMenu.Text = "Create Start Menu shortcut";
            _chkStartMenu.Checked = true;
            _chkStartMenu.AutoSize = true;
            _chkStartMenu.Location = new Point(240, 372);
            Controls.Add(_chkStartMenu);

            _chkLaunch = new CheckBox();
            _chkLaunch.Text = "Launch " + Const.AppName + " after installation";
            _chkLaunch.Checked = true;
            _chkLaunch.AutoSize = true;
            _chkLaunch.Location = new Point(20, 398);
            Controls.Add(_chkLaunch);

            _status = new Label();
            _status.Text = "";
            _status.AutoSize = false;
            _status.Size = new Size(620, 20);
            _status.Location = new Point(20, 428);
            _status.ForeColor = Color.DimGray;
            Controls.Add(_status);

            _btnInstall = new Button();
            _btnInstall.Text = "Install";
            _btnInstall.Location = new Point(460, 458);
            _btnInstall.Width = 86;
            _btnInstall.Click += BtnInstall_Click;
            Controls.Add(_btnInstall);

            _btnCancel = new Button();
            _btnCancel.Text = "Cancel";
            _btnCancel.Location = new Point(554, 458);
            _btnCancel.Width = 86;
            _btnCancel.Click += delegate { Close(); };
            Controls.Add(_btnCancel);

            AcceptButton = _btnInstall;
            CancelButton = _btnCancel;
            RefreshDependencies();
        }

        private void AddDependencyRow(GroupBox group, int index, string text, int y, string tooltip, string url,
            Func<DependencyState> checkState, Func<Action<string>, bool> install, bool defaultChecked)
        {
            CheckBox check = new CheckBox();
            check.Text = text;
            check.AutoSize = true;
            check.Location = new Point(14, y + 24);
            group.Controls.Add(check);

            Label status = new Label();
            status.AutoSize = false;
            status.Size = new Size(230, 20);
            status.Location = new Point(250, y + 24);
            group.Controls.Add(status);

            LinkLabel link = new LinkLabel();
            link.Text = "Download";
            link.AutoSize = true;
            link.Location = new Point(492, y + 24);
            link.LinkClicked += delegate
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            };
            group.Controls.Add(link);

            Label note = new Label();
            note.Text = tooltip;
            note.AutoSize = true;
            note.ForeColor = Color.DimGray;
            note.Location = new Point(34, y + 44);
            group.Controls.Add(note);

            DependencyRow row = new DependencyRow();
            row.Check = check;
            row.Status = status;
            row.Link = link;
            row.CheckState = checkState;
            row.Install = install;
            row.DefaultChecked = defaultChecked;
            _rows.Add(row);
        }

        private void RefreshDependencies()
        {
            foreach (DependencyRow row in _rows)
            {
                DependencyState state = row.CheckState();
                row.Status.Text = state.Summary;
                bool needs = !state.Supported;
                row.Check.Enabled = needs;
                row.Check.Checked = needs && row.DefaultChecked;
                row.Status.ForeColor = needs ? Color.Firebrick : Color.DarkGreen;
            }
        }

        private void BtnBrowse_Click(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Select install folder";
                dlg.SelectedPath = _dirBox.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK) _dirBox.Text = dlg.SelectedPath;
            }
        }

        private void BtnInstall_Click(object sender, EventArgs e)
        {
            string dir = _dirBox.Text.Trim();
            if (string.IsNullOrEmpty(dir))
            {
                MessageBox.Show(this, "Please choose an install folder.", Const.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _btnInstall.Enabled = false;
            _btnCancel.Enabled = false;
            _btnBrowse.Enabled = false;
            _dirBox.Enabled = false;
            _chkDesktop.Enabled = false;
            _chkStartMenu.Enabled = false;
            _chkLaunch.Enabled = false;
            Application.DoEvents();
            try
            {
                foreach (DependencyRow row in _rows)
                {
                    if (!row.Check.Checked || !row.Check.Enabled) continue;
                    Action<string> setStatus = delegate(string msg)
                    {
                        _status.Text = msg;
                        Application.DoEvents();
                    };
                    row.Install(setStatus);
                    Application.DoEvents();
                    DependencyState state = row.CheckState();
                    row.Status.Text = state.Summary;
                    row.Status.ForeColor = state.Supported ? Color.DarkGreen : Color.DarkOrange;
                }
                RefreshDependencies();
                bool desktop = _chkDesktop.Checked;
                bool startMenu = _chkStartMenu.Checked;
                bool launch = _chkLaunch.Checked;
                Installer.Install(dir, desktop, startMenu, launch, delegate(string msg)
                {
                    _status.Text = msg;
                    Application.DoEvents();
                });
                if (launch) Installer.StartApp(dir);
                MessageBox.Show(this, Const.AppName + " " + Const.Version + " has been installed.", Const.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Installation failed:\n" + ex.Message, Const.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                _btnInstall.Enabled = true;
                _btnCancel.Enabled = true;
                _btnBrowse.Enabled = true;
                _dirBox.Enabled = true;
                _chkDesktop.Enabled = true;
                _chkStartMenu.Enabled = true;
                _chkLaunch.Enabled = true;
            }
        }
    }
}
