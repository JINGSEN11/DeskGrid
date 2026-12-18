using System.Runtime.InteropServices;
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
            if (_lastTrimUtc != DateTimeOffset.MinValue)
            {
                var elapsed = now - _lastTrimUtc;
                if (elapsed < _cooldown)
                {
                    // A debounced request that lands inside the cooldown window must not be
                    // silently dropped (that leaves the working set elevated until some later
                    // event); re-arm the one-shot timer for the remaining cooldown instead.
                    if (expectedGeneration.HasValue)
                    {
                        var remaining = _cooldown - elapsed;
                        if (remaining > TimeSpan.Zero)
                        {
                            try { _debounceTimer.Change(remaining, Timeout.InfiniteTimeSpan); } catch { }
                        }
                    }

                    return false;
                }
            }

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
    /// Returns true when the user has not produced any keyboard/mouse input for at least
    /// <paramref name="threshold"/>. Never throws.
    /// </summary>
    public static bool IsSystemIdleFor(TimeSpan threshold)
    {
        try
        {
            var info = new NativeMethods.LASTINPUTINFO
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.LASTINPUTINFO>()
            };
            if (!NativeMethods.GetLastInputInfo(ref info))
                return false;

            var idleMs = unchecked((uint)Environment.TickCount - info.dwTime);
            return idleMs >= threshold.TotalMilliseconds;
        }
        catch
        {
            return false;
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
