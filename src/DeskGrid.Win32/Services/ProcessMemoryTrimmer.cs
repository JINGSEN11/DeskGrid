using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

/// <summary>
/// Event-driven Win32 working-set trimmer with debounce delay and cooldown protection.
/// Never runs on a periodic timer; callers explicitly trigger <see cref="RequestTrim"/>
/// at low-frequency idle boundaries (startup settled, file dialogs closed, Settings closed,
/// Dock rebuild / full config reload completed).
/// </summary>
public sealed class ProcessMemoryTrimmer : IDisposable
{
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(1800);
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromSeconds(15);

    private readonly object _syncRoot = new();
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly Func<bool> _trimExecutor;
    private readonly TimeSpan _defaultDelay;
    private readonly TimeSpan _cooldown;
    private readonly Timer _debounceTimer;

    private DateTimeOffset _lastTrimUtc = DateTimeOffset.MinValue;
    private long _pendingGeneration;
    private bool _isTrimming;
    private bool _disposed;

    public ProcessMemoryTrimmer(
        Func<DateTimeOffset>? utcNowProvider = null,
        Func<bool>? trimExecutor = null,
        TimeSpan? defaultDelay = null,
        TimeSpan? cooldown = null)
    {
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        _trimExecutor = trimExecutor ?? TrimCurrentProcessWorkingSet;

        var delay = defaultDelay ?? DefaultDelay;
        _defaultDelay = delay < TimeSpan.Zero ? TimeSpan.Zero : delay;

        var cd = cooldown ?? DefaultCooldown;
        _cooldown = cd < TimeSpan.Zero ? TimeSpan.Zero : cd;

        // Strictly one-shot timer (period is always Infinite); never fires periodically.
        _debounceTimer = new Timer(OnDebounceTimerElapsed, state: null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Schedules a debounced one-shot working-set trim after <paramref name="delayOverride"/>
    /// (defaults to ~1.8s so UI close animations finish undisturbed). Rapid consecutive requests
    /// reset the pending delay and coalesce into a single trim attempt.
    /// </summary>
    public bool RequestTrim(TimeSpan? delayOverride = null)
    {
        var delay = delayOverride ?? _defaultDelay;
        if (delay < TimeSpan.Zero)
            delay = TimeSpan.Zero;

        lock (_syncRoot)
        {
            if (_disposed)
                return false;

            _pendingGeneration++;
            try
            {
                _debounceTimer.Change(delay, Timeout.InfiniteTimeSpan);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Attempts to execute a working-set trim immediately while still enforcing the cooldown window
    /// and full exception safety.
    /// </summary>
    public bool TryTrimNow()
    {
        return TryExecuteTrim(expectedGeneration: null);
    }

    private void OnDebounceTimerElapsed(object? state)
    {
        long generation;
        lock (_syncRoot)
        {
            if (_disposed)
                return;

            generation = _pendingGeneration;
        }

        TryExecuteTrim(expectedGeneration: generation);
    }

    private bool TryExecuteTrim(long? expectedGeneration)
    {
        lock (_syncRoot)
        {
            if (_disposed || _isTrimming)
                return false;

            if (expectedGeneration.HasValue && expectedGeneration.Value != _pendingGeneration)
                return false;

            var now = ReadUtcNowSafe();
            if (_lastTrimUtc != DateTimeOffset.MinValue && (now - _lastTrimUtc) < _cooldown)
                return false;

            _isTrimming = true;
        }

        bool succeeded;
        try
        {
            succeeded = _trimExecutor();
        }
        catch
        {
            succeeded = false;
        }
        finally
        {
            lock (_syncRoot)
            {
                _isTrimming = false;
                if (!_disposed)
                    _lastTrimUtc = ReadUtcNowSafe();
            }
        }

        return succeeded;
    }

    private DateTimeOffset ReadUtcNowSafe()
    {
        try
        {
            return _utcNowProvider();
        }
        catch
        {
            return DateTimeOffset.UtcNow;
        }
    }

    /// <summary>
    /// Requests the Windows memory manager to trim cold pages from the current process working set
    /// using <c>SetProcessWorkingSetSizeEx(GetCurrentProcess(), -1, -1, 0)</c>. Never throws.
    /// </summary>
    public static bool TrimCurrentProcessWorkingSet()
    {
        try
        {
            var processHandle = NativeMethods.GetCurrentProcess();
            return NativeMethods.SetProcessWorkingSetSizeEx(
                processHandle,
                (nint)(-1),
                (nint)(-1),
                0);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            if (_disposed)
                return;

            _disposed = true;
            _pendingGeneration++;
            try
            {
                _debounceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
            catch
            {
                // Ignore timer teardown races.
            }

            try
            {
                _debounceTimer.Dispose();
            }
            catch
            {
                // Ignore timer disposal failures.
            }
        }
    }
}
