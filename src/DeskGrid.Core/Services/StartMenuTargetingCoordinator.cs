namespace DeskGrid.Core.Services;

public readonly record struct TaskbarWindowDescriptor(
    nint Hwnd,
    bool IsPrimaryTaskbar,
    nint MonitorHandle,
    PhysicalRect BoundsPx,
    bool IsVisible);

public enum TaskbarMatchSource
{
    None = 0,
    ExactMonitorHandle = 1,
    MonitorBoundsOverlap = 2,
    PrimaryFallback = 3
}

public readonly record struct TaskbarMatchResult(
    TaskbarWindowDescriptor? MatchedTaskbar,
    TaskbarMatchSource Source)
{
    public bool IsMatched => MatchedTaskbar.HasValue && MatchedTaskbar.Value.Hwnd != 0;

    public static TaskbarMatchResult Empty => new(null, TaskbarMatchSource.None);
}

/// <summary>
/// Pure multi-monitor matcher resolving the native Windows taskbar window
/// (<c>Shell_TrayWnd</c> or <c>Shell_SecondaryTrayWnd</c>) belonging to a clicked Dock's monitor.
/// </summary>
public static class StartMenuTaskbarMatcher
{
    public static TaskbarMatchResult MatchTargetTaskbar(
        IReadOnlyList<TaskbarWindowDescriptor> taskbars,
        DisplayMonitorInfo targetMonitor)
    {
        ArgumentNullException.ThrowIfNull(targetMonitor);

        return MatchTargetTaskbar(
            taskbars,
            targetMonitor.Handle,
            targetMonitor.BoundsPx,
            targetMonitor.IsPrimary);
    }

    public static TaskbarMatchResult MatchTargetTaskbar(
        IReadOnlyList<TaskbarWindowDescriptor> taskbars,
        nint targetMonitorHandle,
        PhysicalRect targetMonitorBoundsPx = default,
        bool isTargetPrimaryMonitor = false)
    {
        if (taskbars is null || taskbars.Count == 0)
            return TaskbarMatchResult.Empty;

        // 1. Exact HMONITOR match (most reliable on Windows 10/11, even when taskbars are SW_HIDE).
        if (targetMonitorHandle != 0)
        {
            TaskbarWindowDescriptor? bestByHandle = null;
            var bestScore = int.MinValue;

            foreach (var candidate in taskbars)
            {
                if (candidate.Hwnd == 0 || candidate.MonitorHandle != targetMonitorHandle)
                    continue;

                var score = ScoreCandidateTieBreak(candidate, isTargetPrimaryMonitor);
                if (!bestByHandle.HasValue || score > bestScore)
                {
                    bestByHandle = candidate;
                    bestScore = score;
                }
            }

            if (bestByHandle.HasValue)
                return new TaskbarMatchResult(bestByHandle.Value, TaskbarMatchSource.ExactMonitorHandle);
        }

        // 2. Physical bounds overlap fallback (handles cases where HMONITOR is 0 or unavailable).
        if (!targetMonitorBoundsPx.IsEmpty)
        {
            TaskbarWindowDescriptor? bestByBounds = null;
            long bestArea = 0;
            var bestCenterInside = false;
            var bestTieScore = int.MinValue;

            foreach (var candidate in taskbars)
            {
                if (candidate.Hwnd == 0 || candidate.BoundsPx.IsEmpty)
                    continue;

                var intersection = candidate.BoundsPx.Intersect(targetMonitorBoundsPx);
                var area = (long)intersection.Width * intersection.Height;
                if (area <= 0)
                    continue;

                var centerX = candidate.BoundsPx.Left + candidate.BoundsPx.Width / 2;
                var centerY = candidate.BoundsPx.Top + candidate.BoundsPx.Height / 2;
                var centerInside = targetMonitorBoundsPx.Contains(centerX, centerY);
                var tieScore = ScoreCandidateTieBreak(candidate, isTargetPrimaryMonitor);

                var isBetter = !bestByBounds.HasValue ||
                               (centerInside && !bestCenterInside) ||
                               (centerInside == bestCenterInside && area > bestArea) ||
                               (centerInside == bestCenterInside && area == bestArea && tieScore > bestTieScore);

                if (isBetter)
                {
                    bestByBounds = candidate;
                    bestArea = area;
                    bestCenterInside = centerInside;
                    bestTieScore = tieScore;
                }
            }

            if (bestByBounds.HasValue)
                return new TaskbarMatchResult(bestByBounds.Value, TaskbarMatchSource.MonitorBoundsOverlap);
        }

        // 3. Primary-only fallback: only match Shell_TrayWnd when the clicked Dock is on the primary monitor.
        //    When a secondary monitor has no Shell_SecondaryTrayWnd (e.g. "Show taskbar on all displays" is OFF),
        //    return Empty so the caller cleanly falls back instead of targeting a different monitor's taskbar.
        if (isTargetPrimaryMonitor)
        {
            foreach (var candidate in taskbars)
            {
                if (candidate.Hwnd != 0 && candidate.IsPrimaryTaskbar)
                    return new TaskbarMatchResult(candidate, TaskbarMatchSource.PrimaryFallback);
            }
        }

        return TaskbarMatchResult.Empty;
    }

    private static int ScoreCandidateTieBreak(TaskbarWindowDescriptor candidate, bool isTargetPrimaryMonitor)
    {
        var score = 0;
        if (candidate.IsPrimaryTaskbar == isTargetPrimaryMonitor)
            score += 10;
        if (candidate.IsVisible)
            score += 2;
        return score;
    }
}

/// <summary>
/// Deterministic taskbar anti-rebound coordinator for Start Menu invocations when DeskGrid is
/// hiding the system taskbar. Never hides the taskbar when "Show System Taskbar" is enabled,
/// avoids stealing Dock topmost while Start Menu is open, and immediately re-hides any woken
/// <c>Shell_TrayWnd</c> / <c>Shell_SecondaryTrayWnd</c> with 150ms/400ms anti-rebound passes
/// when Start Menu closes.
/// </summary>
public sealed class StartMenuTaskbarGuardCoordinator
{
    public static readonly int[] DefaultAntiReboundDelaysMs = [150, 400];
    public const double DefaultOpenGraceMs = 900.0;
    public const double DefaultMaxWatchDurationMs = 60_000.0;

    private readonly Func<bool> _isTaskbarHiddenByApp;
    private readonly Func<bool> _rehideVisibleTaskbars;
    private readonly Action _restoreDocksTopmost;
    private readonly Action _startWatch;
    private readonly Action _stopWatch;
    private readonly Action<int, Action> _scheduleDelayed;
    private readonly int[] _antiReboundDelaysMs;
    private readonly double _openGraceMs;
    private readonly double _maxWatchDurationMs;

    private long _sessionGeneration;
    private long _recoveryGeneration;
    private bool _isWatching;
    private bool _hasObservedStartMenuForeground;
    private DateTime _triggeredUtc = DateTime.MinValue;

    public StartMenuTaskbarGuardCoordinator(
        Func<bool> isTaskbarHiddenByApp,
        Func<bool> rehideVisibleTaskbars,
        Action restoreDocksTopmost,
        Action startWatch,
        Action stopWatch,
        Action<int, Action> scheduleDelayed,
        int[]? antiReboundDelaysMs = null,
        double openGraceMs = DefaultOpenGraceMs,
        double maxWatchDurationMs = DefaultMaxWatchDurationMs)
    {
        _isTaskbarHiddenByApp = isTaskbarHiddenByApp ?? throw new ArgumentNullException(nameof(isTaskbarHiddenByApp));
        _rehideVisibleTaskbars = rehideVisibleTaskbars ?? throw new ArgumentNullException(nameof(rehideVisibleTaskbars));
        _restoreDocksTopmost = restoreDocksTopmost ?? throw new ArgumentNullException(nameof(restoreDocksTopmost));
        _startWatch = startWatch ?? throw new ArgumentNullException(nameof(startWatch));
        _stopWatch = stopWatch ?? throw new ArgumentNullException(nameof(stopWatch));
        _scheduleDelayed = scheduleDelayed ?? throw new ArgumentNullException(nameof(scheduleDelayed));
        _antiReboundDelaysMs = antiReboundDelaysMs is { Length: > 0 }
            ? (int[])antiReboundDelaysMs.Clone()
            : DefaultAntiReboundDelaysMs;
        _openGraceMs = Math.Max(0.0, openGraceMs);
        _maxWatchDurationMs = Math.Max(_openGraceMs, maxWatchDurationMs);
    }

    public bool IsWatching => _isWatching;
    public bool HasObservedStartMenuForeground => _hasObservedStartMenuForeground;
    public long CurrentSessionGeneration => _sessionGeneration;

    /// <summary>
    /// Starts short-lived taskbar rebound protection after clicking a Dock Start button.
    /// No-op when the system taskbar is not hidden by DeskGrid.
    /// </summary>
    public bool NotifyStartMenuTriggered(DateTime nowUtc)
    {
        if (!_isTaskbarHiddenByApp())
        {
            Cancel();
            return false;
        }

        var sessionGen = ++_sessionGeneration;
        _recoveryGeneration++;
        _triggeredUtc = nowUtc;
        _hasObservedStartMenuForeground = false;

        EnsureWatchStarted();

        // Silent early visibility guard while Start Menu opens: if Explorer transiently woke
        // Shell_TrayWnd or Shell_SecondaryTrayWnd, re-hide it immediately without promoting
        // the Dock above the Start Menu.
        foreach (var delayMs in _antiReboundDelaysMs)
        {
            var capturedDelay = Math.Max(1, delayMs);
            _scheduleDelayed(capturedDelay, () =>
            {
                if (sessionGen != _sessionGeneration || !_isTaskbarHiddenByApp())
                    return;

                _rehideVisibleTaskbars();
            });
        }

        return true;
    }

    /// <summary>
    /// Processes a foreground window observation (from WinEventHook or fallback poll tick).
    /// Returns true when the Start Menu session ended and post-close taskbar recovery was executed.
    /// </summary>
    public bool HandleForegroundObservation(bool isStartMenuForeground, DateTime nowUtc)
    {
        if (!_isWatching)
            return false;

        if (!_isTaskbarHiddenByApp())
        {
            Cancel();
            return false;
        }

        if (isStartMenuForeground)
        {
            _hasObservedStartMenuForeground = true;
            _rehideVisibleTaskbars();

            if (_triggeredUtc != DateTime.MinValue &&
                (nowUtc - _triggeredUtc).TotalMilliseconds >= _maxWatchDurationMs)
            {
                EnsureWatchStopped();
            }

            return false;
        }

        var elapsedMs = _triggeredUtc != DateTime.MinValue
            ? (nowUtc - _triggeredUtc).TotalMilliseconds
            : _openGraceMs;

        if (!_hasObservedStartMenuForeground && elapsedMs >= 0.0 && elapsedMs < _openGraceMs)
        {
            _rehideVisibleTaskbars();
            return false;
        }

        // Start Menu dismissed (or toggled closed): stop watching immediately and run
        // immediate + 150ms/400ms anti-rebound passes to prevent any taskbar residue.
        _sessionGeneration++;
        EnsureWatchStopped();
        ExecutePostDismissRecovery();
        return true;
    }

    /// <summary>
    /// Immediately cancels active watching and invalidates all pending anti-rebound callbacks
    /// (used when the user enables "Show System Taskbar" or during application shutdown).
    /// </summary>
    public void Cancel()
    {
        _sessionGeneration++;
        _recoveryGeneration++;
        _hasObservedStartMenuForeground = false;
        _triggeredUtc = DateTime.MinValue;
        EnsureWatchStopped();
    }

    private void ExecutePostDismissRecovery()
    {
        var recoveryGen = ++_recoveryGeneration;
        if (!_isTaskbarHiddenByApp())
            return;

        _rehideVisibleTaskbars();
        _restoreDocksTopmost();

        foreach (var delayMs in _antiReboundDelaysMs)
        {
            var capturedDelay = Math.Max(1, delayMs);
            _scheduleDelayed(capturedDelay, () =>
            {
                if (recoveryGen != _recoveryGeneration ||
                    _isWatching ||
                    !_isTaskbarHiddenByApp())
                {
                    return;
                }

                _rehideVisibleTaskbars();
                _restoreDocksTopmost();
            });
        }
    }

    private void EnsureWatchStarted()
    {
        if (_isWatching)
            return;

        _isWatching = true;
        _startWatch();
    }

    private void EnsureWatchStopped()
    {
        if (!_isWatching)
            return;

        _isWatching = false;
        _stopWatch();
    }
}
