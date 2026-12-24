using System;
using System.Globalization;
using System.IO;
using System.Text;
using HidShaper.Core.Storage;

namespace HidShaper.App;

/// <summary>
/// Device trace / code scanner file (trace.log in the application directory).
/// Logs every raw input report read from the source (SRC) and every report sent
/// to the virtual device (TGT), independent of the mapping.
/// </summary>
internal static class TraceLog
{
    private static readonly object Gate = new();
    private static StreamWriter? _writer;
    private static volatile bool _enabled;
    private static bool _sessionActive;
    private static bool _fileCreatedForSession;
    private static string _profile = "";
    private static string _source = "";

    public static string FilePath => AppPaths.Current.TraceLogPath;

    public static bool Enabled => _enabled;

    public static void BeginSession(string profile, string source)
    {
        lock (Gate)
        {
            _profile = profile;
            _source = source;
            _sessionActive = true;
            _fileCreatedForSession = false;
            CloseWriterLocked();
            if (_enabled)
                OpenForSessionLocked();
        }
    }

    public static void EndSession()
    {
        lock (Gate)
        {
            _sessionActive = false;
            _fileCreatedForSession = false;
            CloseWriterLocked();
        }
    }

    public static void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        lock (Gate)
        {
            if (enabled)
            {
                if (_sessionActive)
                    OpenForSessionLocked();
            }
            else
            {
                CloseWriterLocked();
            }
        }
    }

    public static void WriteSource(byte[] data) => WriteSource("", data);

    public static void WriteSource(string role, byte[] data)
    {
        if (!_enabled || data.Length == 0)
            return;
        var tag = string.IsNullOrEmpty(role) ? "SRC" : $"SRC[{role}]";
        Write(tag, Convert.ToHexString(data).ToLowerInvariant());
    }

    /// <summary>Accepts the VirtualDevice trace line "t_send t_src hex" and writes the hex as TGT.</summary>
    public static void WriteTargetLine(string line)
    {
        if (!_enabled)
            return;

        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hex = parts.Length >= 3
                  && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                  && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
            ? parts[2]
            : line.Trim();
        if (hex.Length > 0)
            Write("TGT", hex);
    }

    public static void Flush()
    {
        lock (Gate)
        {
            try
            {
                _writer?.Flush();
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private static void Write(string tag, string hex)
    {
        lock (Gate)
        {
            if (!_enabled)
                return;
            if (_sessionActive && _writer is null)
                OpenForSessionLocked();
            if (_writer is null)
                return;

            try
            {
                _writer.WriteLine(
                    $"{DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {tag} {hex}");
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private static void OpenForSessionLocked()
    {
        if (_writer is not null)
            return;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var mode = _fileCreatedForSession ? FileMode.Append : FileMode.Create;
                var stream = new FileStream(FilePath, mode, FileAccess.Write, FileShare.ReadWrite);
                _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                if (!_fileCreatedForSession)
                {
                    _fileCreatedForSession = true;
                    _writer.WriteLine("# HidShaper device trace / code scanner");
                    _writer.WriteLine($"# started: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
                    _writer.WriteLine($"# profile: {_profile}");
                    _writer.WriteLine($"# source:  {_source}");
                    _writer.WriteLine("# format:  HH:mm:ss.fff SRC[role] <hex> = raw input report from source; TGT <hex> = report sent to host");
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _writer = null;
                if (attempt == 0 && AppPaths.Current.TryFallbackToSystem(
                        ex.Message, message => AppLog.Add("warning: " + message, important: true)))
                    continue;
                return;
            }
        }
    }

    private static void CloseWriterLocked()
    {
        if (_writer is null)
            return;
        try
        {
            _writer.Dispose();
        }
        catch (IOException)
        {
        }

        _writer = null;
    }
}
