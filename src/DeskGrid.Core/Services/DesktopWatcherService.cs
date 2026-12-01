using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public sealed class DesktopItemDetectedEventArgs : EventArgs
{
    public DesktopItemDetectedEventArgs(string fullPath, string displayName, BoxItemKind kind)
    {
        FullPath = fullPath;
        DisplayName = displayName;
        Kind = kind;
    }

    public string FullPath { get; }
    public string DisplayName { get; }
    public BoxItemKind Kind { get; }
}

/// <summary>
/// Monitors both the user's personal Desktop and the system Public\Desktop directories
/// for Created and Renamed entries, filtering temporary/system files with a 500ms debounce window.
/// </summary>
public sealed class DesktopWatcherService : IDisposable
{
    public const int DefaultDebounceMs = 500;

    private readonly IReadOnlyList<string>? _customDirectories;
    private readonly int _debounceMs;
    private readonly object _sync = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Dictionary<string, PendingDesktopEntry> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _flushTimer;
    private bool _isRunning;
    private bool _disposed;

    public event EventHandler<DesktopItemDetectedEventArgs>? DesktopItemDetected;

    public bool IsRunning
    {
        get
        {
            lock (_sync)
                return _isRunning && !_disposed;
        }
    }

    public DesktopWatcherService(IEnumerable<string>? watchDirectories = null, int debounceMs = DefaultDebounceMs)
    {
        _customDirectories = watchDirectories is not null
            ? watchDirectories.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : null;
        _debounceMs = Math.Clamp(debounceMs, 50, 5000);
        _flushTimer = new Timer(OnFlushTimerTick, null, Timeout.Infinite, Timeout.Infinite);
    }

    public static bool ShouldIgnorePath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return true;

        var trimmed = fullPath.Trim().TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(trimmed))
            return true;

        var lastSep = trimmed.LastIndexOfAny(['\\', '/']);
        var fileName = lastSep >= 0 ? trimmed[(lastSep + 1)..] : trimmed;
        if (string.IsNullOrWhiteSpace(fileName))
            return true;

        var isDir = Directory.Exists(trimmed);
        return DesktopOrganizerService.IsIgnoredDesktopEntryName(fileName, isDir);
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || _isRunning)
                return;

            var dirs = _customDirectories is not null
                ? _customDirectories.Where(Directory.Exists).ToList()
                : DesktopOrganizerService.GetDefaultDesktopDirectories();

            foreach (var dir in dirs)
            {
                try
                {
                    var watcher = new FileSystemWatcher(dir)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                    };

                    watcher.Created += OnFileCreated;
                    watcher.Renamed += OnFileRenamed;
                    watcher.Deleted += OnFileDeleted;
                    watcher.Error += OnWatcherError;
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch
                {
                    // Skip inaccessible directory safely
                }
            }

            _isRunning = true;
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (!_isRunning)
                return;

            _isRunning = false;
            _pending.Clear();
            TryChangeTimer(Timeout.Infinite);
            DisposeWatchersLocked();
        }
    }

    private void OnFileCreated(object sender, FileSystemEventArgs e)
    {
        EnqueuePath(e.FullPath);
    }

    private void OnFileRenamed(object sender, RenamedEventArgs e)
    {
        RemovePendingPath(e.OldFullPath);
        EnqueuePath(e.FullPath);
    }

    private void OnFileDeleted(object sender, FileSystemEventArgs e)
    {
        RemovePendingPath(e.FullPath);
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        // Silently ignore transient FileSystemWatcher buffer overflows without crashing host app
    }

    private void EnqueuePath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || ShouldIgnorePath(fullPath))
            return;

        var key = BoxManager.NormalizeTargetPathForComparison(fullPath);
        if (string.IsNullOrEmpty(key))
            return;

        lock (_sync)
        {
            if (_disposed || !_isRunning)
                return;

            var dueTick = Environment.TickCount64 + _debounceMs;
            _pending[key] = new PendingDesktopEntry(fullPath, dueTick);
            ScheduleNextFlushLocked();
        }
    }

    private void RemovePendingPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return;

        var key = BoxManager.NormalizeTargetPathForComparison(fullPath);
        if (string.IsNullOrEmpty(key))
            return;

        lock (_sync)
        {
            if (_pending.Remove(key))
                ScheduleNextFlushLocked();
        }
    }

    private void ScheduleNextFlushLocked()
    {
        if (_disposed || !_isRunning || _pending.Count == 0)
        {
            TryChangeTimer(Timeout.Infinite);
            return;
        }

        var now = Environment.TickCount64;
        var earliestDue = long.MaxValue;
        foreach (var entry in _pending.Values)
        {
            if (entry.DueTickMs < earliestDue)
                earliestDue = entry.DueTickMs;
        }

        var delayMs = (int)Math.Clamp(earliestDue - now, 15, _debounceMs);
        TryChangeTimer(delayMs);
    }

    private void OnFlushTimerTick(object? state)
    {
        List<string> readyPaths;
        lock (_sync)
        {
            if (_disposed || !_isRunning || _pending.Count == 0)
                return;

            var now = Environment.TickCount64;
            readyPaths = [];
            List<string>? keysToRemove = null;

            foreach (var (key, entry) in _pending)
            {
                if (entry.DueTickMs <= now)
                {
                    readyPaths.Add(entry.FullPath);
                    keysToRemove ??= [];
                    keysToRemove.Add(key);
                }
            }

            if (keysToRemove is not null)
            {
                foreach (var key in keysToRemove)
                    _pending.Remove(key);
            }

            ScheduleNextFlushLocked();
        }

        foreach (var fullPath in readyPaths)
        {
            TryEmitDetectedItem(fullPath);
        }
    }

    private void TryEmitDetectedItem(string fullPath)
    {
        try
        {
            if (ShouldIgnorePath(fullPath))
                return;

            var isDir = Directory.Exists(fullPath);
            var isFile = !isDir && File.Exists(fullPath);
            if (!isDir && !isFile)
                return;

            var attrs = File.GetAttributes(fullPath);
            if ((attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                return;

            var kind = isDir ? BoxItemKind.Folder : BoxManager.DetectItemKind(fullPath);
            var displayName = BoxManager.DeriveDisplayName(fullPath, kind);
            if (string.IsNullOrWhiteSpace(displayName))
                return;

            DesktopItemDetected?.Invoke(this, new DesktopItemDetectedEventArgs(fullPath, displayName, kind));
        }
        catch
        {
            // Skip inaccessible or transient file system entries safely
        }
    }

    private void TryChangeTimer(int dueTimeMs)
    {
        try
        {
            _flushTimer.Change(dueTimeMs, Timeout.Infinite);
        }
        catch
        {
            // Ignore during disposal
        }
    }

    private void DisposeWatchersLocked()
    {
        foreach (var watcher in _watchers)
        {
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Created -= OnFileCreated;
                watcher.Renamed -= OnFileRenamed;
                watcher.Deleted -= OnFileDeleted;
                watcher.Error -= OnWatcherError;
                watcher.Dispose();
            }
            catch
            {
                // Ignore teardown failures
            }
        }
        _watchers.Clear();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            _isRunning = false;
            _pending.Clear();
            DisposeWatchersLocked();
        }

        try { _flushTimer.Dispose(); } catch { }
    }

    private readonly record struct PendingDesktopEntry(string FullPath, long DueTickMs);
}
