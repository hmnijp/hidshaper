using System.Text;

namespace HidShaper.Core.Storage;

/// <summary>
/// Portable-like storage layout. Everything is written next to the executable when that
/// directory is writable; otherwise the application falls back to
/// <c>%LOCALAPPDATA%\HidShaper</c>. Profiles are always read from both roots.
/// </summary>
public sealed class AppPaths
{
    public const string AppFolderName = "HidShaper";
    private readonly object _gate = new();
    private string _writeRoot;

    public AppPaths(string appRoot, string systemRoot, bool appWritable)
    {
        AppRoot = Path.GetFullPath(appRoot);
        SystemRoot = Path.GetFullPath(systemRoot);
        AppRootWritable = appWritable;
        _writeRoot = appWritable ? AppRoot : SystemRoot;
    }

    public static AppPaths Current { get; } = CreateDefault();

    public string AppRoot { get; }

    public string SystemRoot { get; }

    public string WriteRoot
    {
        get
        {
            lock (_gate)
                return _writeRoot;
        }
    }

    public bool AppRootWritable { get; }

    public bool IsPortable => Path.Equals(WriteRoot, AppRoot);

    public const string ProfilesFolderName = "mappings";

    public string ProfilesRoot => Path.Combine(WriteRoot, ProfilesFolderName);

    public string DevicesRoot => Path.Combine(ProfilesRoot, "devices");

    public string MappingsRoot => Path.Combine(ProfilesRoot, "profiles");

    public string AppProfilesRoot => Path.Combine(AppRoot, ProfilesFolderName);

    public string SystemProfilesRoot => Path.Combine(SystemRoot, ProfilesFolderName);

    public const string SpacePilotLcdSettingsFileName = "spacepilot-lcd.json";

    public const string SettingsFileName = "settings.json";

    public string SpacePilotLcdSettingsPath => ResolveFile(SpacePilotLcdSettingsFileName);

    public string SettingsPath => ResolveFile(SettingsFileName);

    public string StatusLogPath => ResolveFile("status.log");

    public string TraceLogPath => ResolveFile("trace.log");

    public string DumpPath => ResolveFile("dump.jsonl");

    /// <summary>
    /// Profile roots in precedence order: files next to the executable always win
    /// over %LOCALAPPDATA%, also for an installed copy where appdata is the write root.
    /// </summary>
    public IReadOnlyList<string> ProfileRoots =>
        [AppProfilesRoot, SystemProfilesRoot];

    /// <summary>Candidate files for a data file, in read order: app root first, then system root.</summary>
    public IReadOnlyList<string> ReadCandidates(string fileName) =>
        [Path.Combine(AppRoot, fileName), Path.Combine(SystemRoot, fileName)];

    public string? FindExistingFile(string fileName)
    {
        foreach (var path in ReadCandidates(fileName))
        {
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    /// <summary>
    /// Existing data file: app root first, then system root; otherwise the write root path.
    /// </summary>
    public string ResolveFile(string fileName) =>
        FindExistingFile(fileName) ?? Path.Combine(WriteRoot, fileName);

    public static AppPaths CreateDefault() => Create(
        AppContext.BaseDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName));

    public static AppPaths Create(string appRoot, string systemRoot)
    {
        appRoot = Path.GetFullPath(appRoot);
        systemRoot = Path.GetFullPath(systemRoot);
        // The default install folder C:\Program Files\HidShaper keeps user data in
        // %LOCALAPPDATA% (elevation would otherwise make the app directory writable).
        // Any other folder behaves as portable: data next to the exe when writable.
        var appWritable = !IsInstalledLocation(appRoot) && ProbeWritable(appRoot);
        return new AppPaths(appRoot, systemRoot, appWritable);
    }

    /// <summary>True when the path is the default installed folder: &lt;Program Files&gt;\HidShaper.</summary>
    public static bool IsInstalledLocation(string path)
    {
        try
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (string.IsNullOrWhiteSpace(programFiles))
                return false;
            var expected = Path.GetFullPath(Path.Combine(programFiles, AppFolderName))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var actual = Path.GetFullPath(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>Switches the write root to %LOCALAPPDATA% after an unexpected write failure.</summary>
    public bool TryFallbackToSystem(string reason, Action<string>? warning = null)
    {
        lock (_gate)
        {
            if (!Path.Equals(_writeRoot, AppRoot))
                return false;
            _writeRoot = SystemRoot;
        }

        warning?.Invoke($"cannot write to application directory ({reason}); using {SystemRoot}");
        return true;
    }

    /// <summary>
    /// Writes a small settings/text file to the resolved data file (an existing file next
    /// to the exe first, otherwise the write root). Falls back to the write root and then
    /// to %LOCALAPPDATA% on write failures.
    /// </summary>
    public bool TryWriteAllText(string fileName, string content, Action<string>? warning = null)
    {
        var first = ResolveFile(fileName);
        var firstError = "";
        if (TryWritePath(first, content, out firstError))
            return true;

        var second = Path.Combine(WriteRoot, fileName);
        if (!PathEquals(second, first) && TryWritePath(second, content, out var secondError))
        {
            warning?.Invoke($"cannot write {first} ({firstError}); using {second}");
            return true;
        }

        if (TryFallbackToSystem(firstError, warning))
        {
            var fallback = Path.Combine(SystemRoot, fileName);
            if (TryWritePath(fallback, content, out _))
                return true;
        }

        warning?.Invoke($"cannot write {fileName}: {firstError}");
        return false;
    }

    private static bool PathEquals(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static bool TryWritePath(string path, string content, out string error)
    {
        error = "";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool ProbeWritable(string directory)
    {
        string? probe = null;
        try
        {
            Directory.CreateDirectory(directory);
            probe = Path.Combine(directory, ".hidshaper-write-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
        finally
        {
            if (probe is not null)
            {
                try
                {
                    File.Delete(probe);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                }
            }
        }
    }
}
