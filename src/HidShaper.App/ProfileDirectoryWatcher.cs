using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Threading;

namespace HidShaper.App;

/// <summary>
/// Watches profile roots for JSON changes and invokes a debounced callback on the UI thread.
/// </summary>
internal sealed class ProfileDirectoryWatcher : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounce;
    private readonly Action _onChanged;
    private readonly Action<string> _onError;
    private readonly List<FileSystemWatcher> _watchers = [];
    private bool _disposed;

    public ProfileDirectoryWatcher(IEnumerable<string> roots, Action onChanged, Action<string> onError)
    {
        _onChanged = onChanged;
        _onError = onError;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _debounce = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500),
        };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            if (!_disposed)
                _onChanged();
        };

        foreach (var root in roots)
        {
            try
            {
                if (!Directory.Exists(root))
                    continue;
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    Filter = "*.json",
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName |
                                   NotifyFilters.CreationTime | NotifyFilters.Size | NotifyFilters.DirectoryName,
                };
                watcher.Changed += OnFileEvent;
                watcher.Created += OnFileEvent;
                watcher.Deleted += OnFileEvent;
                watcher.Renamed += OnRenamed;
                watcher.Error += OnWatcherError;
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _onError($"cannot watch profile directory '{root}': {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _debounce.Stop();
        foreach (var watcher in _watchers)
        {
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            catch (Exception)
            {
            }
        }

        _watchers.Clear();
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e) => Schedule();

    private void OnRenamed(object sender, RenamedEventArgs e) => Schedule();

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        var message = e.GetException()?.Message ?? "file watcher error";
        Schedule();
        if (!_disposed)
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_disposed)
                    _onError(message);
            }));
        }
    }

    private void Schedule()
    {
        if (_disposed)
            return;
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(new Action(Schedule));
            return;
        }

        _debounce.Stop();
        _debounce.Start();
    }
}
