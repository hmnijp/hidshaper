using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HidShaper.Core.Storage;

namespace HidShaper.App;

/// <summary>
/// Application log file next to the executable. Optional ("Write log to file"), but
/// errors/warnings and unhandled exceptions force file logging with recent history.
/// </summary>
internal static class AppLog
{
    private const int HistoryLimit = 2000;
    private static readonly object Gate = new();
    private static readonly Queue<string> History = new();
    private static StreamWriter? _writer;
    private static bool _manualEnabled;
    private static bool _autoEnabled;

    public static string FilePath => AppPaths.Current.StatusLogPath;

    public static void SetEnabled(bool enabled)
    {
        lock (Gate)
        {
            _manualEnabled = enabled;
            if (enabled)
            {
                if (_writer is null)
                {
                    EnsureWriterLocked("file log enabled");
                    WriteHistoryLocked();
                }
            }
            else if (!_autoEnabled)
            {
                CloseWriterLocked();
            }
        }
    }

    public static void Add(string line, bool important)
    {
        lock (Gate)
        {
            History.Enqueue(line);
            while (History.Count > HistoryLimit)
                History.Dequeue();

            if (important && !_autoEnabled)
            {
                _autoEnabled = true;
                if (_writer is null)
                {
                    EnsureWriterLocked("error log (automatic)");
                    WriteHistoryLocked();
                }
                else
                {
                    WriteLineLocked(line);
                }

                return;
            }

            if (IsWriting)
                WriteLineLocked(line);
        }
    }

    public static void Crash(Exception? exception, string source)
    {
        lock (Gate)
        {
            _autoEnabled = true;
            EnsureWriterLocked("crash log");
            WriteLineLocked($"===== CRASH {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({source}) =====");
            WriteLineLocked(exception?.ToString() ?? "(no exception object)");
            WriteLineLocked("--- recent log ---");
            WriteHistoryLocked();
            FlushLocked();
        }
    }

    public static void Shutdown()
    {
        lock (Gate)
        {
            FlushLocked();
            CloseWriterLocked();
        }
    }

    private static bool IsWriting => _writer is not null;

    private static void EnsureWriterLocked(string reason)
    {
        if (_writer is not null)
            return;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                WriteLineLocked($"===== {reason} {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====");
                WriteLineLocked(
                    $"app: {typeof(AppLog).Assembly.GetName().Version} | os: {Environment.OSVersion} | dir: {AppPaths.Current.WriteRoot} (portable: {AppPaths.Current.IsPortable})");
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _writer = null;
                if (attempt == 0 && AppPaths.Current.TryFallbackToSystem(
                        ex.Message, message => History.Enqueue("warning: " + message)))
                    continue;
                return;
            }
        }
    }

    private static void WriteHistoryLocked()
    {
        if (_writer is null)
            return;
        foreach (var line in History)
            WriteLineLocked(line);
    }

    private static void WriteLineLocked(string line)
    {
        if (_writer is null)
            return;
        try
        {
            _writer.WriteLine(line);
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static void FlushLocked()
    {
        if (_writer is null)
            return;
        try
        {
            _writer.Flush();
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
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
