using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public enum SystemTrayPeekState
{
    Idle = 0,
    OverflowOnly = 1,
    PeekingTaskbar = 2
}

public enum SystemTrayPeekAction
{
    None = 0,
    OpenOverflowOnly = 1,
    CloseOverflowOnly = 2,
    BeginTaskbarPeekAndOverflow = 3,
    EndTaskbarPeek = 4,
    IgnoreDebounced = 5
}

public readonly record struct SystemTrayPeekObservation(
    bool IsOverflowVisible,
    bool IsForegroundInTrayOrPopup,
    bool IsContextMenuOpen,
    bool IsCursorOverTaskbarOrOverflow,
    bool IsForegroundExternalWindow = false);

public readonly record struct SystemTrayToggleDecision(
    SystemTrayPeekAction Action,
    long SessionGeneration);

public readonly record struct PhysicalPoint(int X, int Y);

public readonly record struct SystemTrayOverflowAnchor(
    PhysicalRect TriggerRectPx,
    DisplayMonitorInfo TargetMonitor,
    DockEdge DockEdge,
    bool AutoHideSystemTaskbar);

/// <summary>
/// Pure deterministic state machine governing the Dock System Tray entry across both
/// visible-taskbar mode (native overflow toggle) and hidden-taskbar mode (temporary taskbar Peek
/// + native overflow expansion with bottom-Dock dodge and automatic re-hide on focus loss).
/// </summary>
public sealed class SystemTrayPeekStateMachine
{
    public const double DefaultDebounceMs = 250.0;
    public const double DefaultOpenGraceMs = 700.0;
    public const double DefaultExternalBlurDelayMs = 220.0;

    private readonly double _debounceMs;
    private readonly double _openGraceMs;
    private readonly double _externalBlurDelayMs;

    private DateTime _openedUtc = DateTime.MinValue;
    private DateTime _lastDismissedUtc = DateTime.MinValue;
    private DateTime? _outsideSinceUtc;
    private bool _hasObservedOverflowVisible;
    private bool _hasObservedTrayFocus;

    public SystemTrayPeekStateMachine(
        double debounceMs = DefaultDebounceMs,
        double openGraceMs = DefaultOpenGraceMs,
        double externalBlurDelayMs = DefaultExternalBlurDelayMs)
    {
        _debounceMs = Math.Max(0.0, debounceMs);
        _openGraceMs = Math.Max(0.0, openGraceMs);
        _externalBlurDelayMs = Math.Max(0.0, externalBlurDelayMs);
    }

    public SystemTrayPeekState State { get; private set; } = SystemTrayPeekState.Idle;

    public bool IsActive => State != SystemTrayPeekState.Idle;

    public bool IsPeekingTaskbar => State == SystemTrayPeekState.PeekingTaskbar;

    public DateTime LastDismissedUtc => _lastDismissedUtc;

    public SystemTrayPeekAction DecideToggle(
        bool isTaskbarHiddenByApp,
        bool isNativeOverflowVisible,
        DateTime nowUtc)
    {
        if (State == SystemTrayPeekState.PeekingTaskbar)
        {
            TransitionToIdle(nowUtc);
            return SystemTrayPeekAction.EndTaskbarPeek;
        }

        if (State == SystemTrayPeekState.OverflowOnly || isNativeOverflowVisible)
        {
            TransitionToIdle(nowUtc);
            return SystemTrayPeekAction.CloseOverflowOnly;
        }

        if (_lastDismissedUtc != DateTime.MinValue)
        {
            var elapsedMs = (nowUtc - _lastDismissedUtc).TotalMilliseconds;
            if (elapsedMs >= 0.0 && elapsedMs < _debounceMs)
                return SystemTrayPeekAction.IgnoreDebounced;
        }

        _openedUtc = nowUtc;
        _outsideSinceUtc = null;
        _hasObservedOverflowVisible = false;
        _hasObservedTrayFocus = false;

        if (isTaskbarHiddenByApp)
        {
            State = SystemTrayPeekState.PeekingTaskbar;
            return SystemTrayPeekAction.BeginTaskbarPeekAndOverflow;
        }

        State = SystemTrayPeekState.OverflowOnly;
        return SystemTrayPeekAction.OpenOverflowOnly;
    }

    /// <summary>
    /// Evaluates periodic or WinEvent-driven tray/focus observations while Peek or OverflowOnly is active.
    /// Returns true when the active session should terminate (and re-hide taskbar / restore Dock if peeking).
    /// </summary>
    public bool EvaluateTick(SystemTrayPeekObservation observation, DateTime nowUtc)
    {
        if (State == SystemTrayPeekState.Idle)
            return false;

        if (observation.IsOverflowVisible)
            _hasObservedOverflowVisible = true;
        if (observation.IsForegroundInTrayOrPopup)
            _hasObservedTrayFocus = true;

        var hasObservedSessionReady = _hasObservedOverflowVisible || _hasObservedTrayFocus;

        // Allow native taskbar and Win11 XAML overflow flyout time to appear & acquire focus.
        // Once the overflow has already materialized and then closed/lost focus, do not stall for
        // the remainder of the open grace window.
        if (!hasObservedSessionReady && _openedUtc != DateTime.MinValue)
        {
            var sinceOpenMs = (nowUtc - _openedUtc).TotalMilliseconds;
            if (sinceOpenMs >= 0.0 && sinceOpenMs < _openGraceMs)
            {
                _outsideSinceUtc = null;
                return false;
            }
        }

        if (State == SystemTrayPeekState.OverflowOnly)
        {
            if (observation.IsContextMenuOpen)
            {
                _outsideSinceUtc = null;
                return false;
            }

            if (observation.IsOverflowVisible &&
                !(hasObservedSessionReady && observation.IsForegroundExternalWindow && !observation.IsForegroundInTrayOrPopup))
            {
                _outsideSinceUtc = null;
                return false;
            }

            TransitionToIdle(nowUtc);
            return true;
        }

        // PeekingTaskbar: if the overflow already appeared/focused and has now closed while focus
        // moved away to desktop/another app (or back to hidden Shell_TrayWnd), dismiss immediately
        // so Explorer's woken Shell_TrayWnd can be re-hidden with zero lag.
        if (hasObservedSessionReady &&
            !observation.IsOverflowVisible &&
            !observation.IsContextMenuOpen &&
            !observation.IsForegroundInTrayOrPopup &&
            !observation.IsCursorOverTaskbarOrOverflow &&
            observation.IsForegroundExternalWindow)
        {
            TransitionToIdle(nowUtc);
            return true;
        }

        // If the user explicitly focused an external window/desktop after the overflow opened
        // (even if Win11 XAML Island leaves TopLevelWindowForOverflowXamlIsland transiently visible/uncloaked),
        // treat the session as unfocused so it exits after externalBlurDelayMs instead of leaking forever.
        var overflowStillEngaged =
            observation.IsOverflowVisible &&
            !(hasObservedSessionReady &&
              observation.IsForegroundExternalWindow &&
              !observation.IsForegroundInTrayOrPopup &&
              !observation.IsContextMenuOpen);

        var isEngaged =
            overflowStillEngaged ||
            observation.IsContextMenuOpen ||
            observation.IsForegroundInTrayOrPopup ||
            observation.IsCursorOverTaskbarOrOverflow;

        if (isEngaged)
        {
            _outsideSinceUtc = null;
            return false;
        }

        if (!_outsideSinceUtc.HasValue)
        {
            _outsideSinceUtc = nowUtc;
            return false;
        }

        var outsideMs = (nowUtc - _outsideSinceUtc.Value).TotalMilliseconds;
        if (outsideMs >= _externalBlurDelayMs)
        {
            TransitionToIdle(nowUtc);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Immediately ends an active Peek/Overflow session when the user clicks outside
    /// both the taskbar/overflow area and the Dock trigger button.
    /// </summary>
    public bool NotifyExternalClick(DateTime nowUtc, bool isClickInsideTrayOrPopup, bool isClickOnTriggerButton)
    {
        if (State == SystemTrayPeekState.Idle)
            return false;

        if (isClickInsideTrayOrPopup || isClickOnTriggerButton)
            return false;

        // Ignore clicks during the initial 180ms synthetic-release window right after opening.
        if (_openedUtc != DateTime.MinValue)
        {
            var sinceOpenMs = (nowUtc - _openedUtc).TotalMilliseconds;
            if (sinceOpenMs >= 0.0 && sinceOpenMs < 180.0)
                return false;
        }

        TransitionToIdle(nowUtc);
        return true;
    }

    public void ForceReset(DateTime nowUtc)
    {
        TransitionToIdle(nowUtc);
    }

    /// <summary>
    /// v0.3.6+: The Dock stays visible and preserves its Z-order during System Tray overflow
    /// invocation because the overflow flyout anchors relative to the clicked Dock button
    /// without surfacing Shell_TrayWnd on top of the Dock.
    /// </summary>
    public static bool ShouldDockDodgeForTrayPeek(DockEdge dockEdge, bool isPrimaryMonitor, bool isPeekingTaskbar) =>
        false;

    /// <summary>
    /// Calculates the target physical pixel top-left coordinate for the native Windows system tray
    /// overflow flyout so it opens anchored to the clicked Dock button on any monitor and DPI.
    /// </summary>
    public static PhysicalPoint CalculateOverflowPlacement(
        SystemTrayOverflowAnchor anchor,
        int popupWidthPx,
        int popupHeightPx)
    {
        var monitor = anchor.TargetMonitor;
        var container = anchor.AutoHideSystemTaskbar ? monitor.BoundsPx : monitor.WorkingAreaPx;
        var dpiX = monitor.SafeDpiScaleX;
        var dpiY = monitor.SafeDpiScaleY;

        var safeW = Math.Max(1, popupWidthPx);
        var safeH = Math.Max(1, popupHeightPx);
        var gapX = Math.Max(6, (int)Math.Round(10.0 * dpiX));
        var gapY = Math.Max(6, (int)Math.Round(10.0 * dpiY));
        var marginX = Math.Max(4, (int)Math.Round(8.0 * dpiX));
        var marginY = Math.Max(4, (int)Math.Round(8.0 * dpiY));

        var trigger = anchor.TriggerRectPx;
        var triggerCenterX = trigger.Left + trigger.Width / 2;
        var triggerCenterY = trigger.Top + trigger.Height / 2;

        int rawX;
        int rawY;
        switch (anchor.DockEdge)
        {
            case DockEdge.Top:
                rawX = triggerCenterX - safeW / 2;
                rawY = trigger.Bottom + gapY;
                break;

            case DockEdge.Left:
                rawX = trigger.Right + gapX;
                rawY = triggerCenterY - safeH / 2;
                break;

            case DockEdge.Right:
                rawX = trigger.Left - gapX - safeW;
                rawY = triggerCenterY - safeH / 2;
                break;

            case DockEdge.Bottom:
            default:
                rawX = triggerCenterX - safeW / 2;
                rawY = trigger.Top - gapY - safeH;
                break;
        }

        var minX = container.Left + marginX;
        var maxX = container.Right - marginX - safeW;
        var clampedX = maxX >= minX
            ? Math.Clamp(rawX, minX, maxX)
            : container.Left;

        var minY = container.Top + marginY;
        var maxY = container.Bottom - marginY - safeH;
        var clampedY = maxY >= minY
            ? Math.Clamp(rawY, minY, maxY)
            : container.Top;

        return new PhysicalPoint(clampedX, clampedY);
    }

    private void TransitionToIdle(DateTime nowUtc)
    {
        State = SystemTrayPeekState.Idle;
        _outsideSinceUtc = null;
        _hasObservedOverflowVisible = false;
        _hasObservedTrayFocus = false;
        _lastDismissedUtc = nowUtc;
    }
}

/// <summary>
/// Deterministic coordinator governing the full lifecycle of Dock System Tray invocation:
/// short-lived overflow monitoring (stopped immediately on dismissal, never resident),
/// race-safe session generations, immediate Shell_TrayWnd re-hiding + 150ms/400ms anti-rebound
/// follow-ups, and primary Dock Topmost Z-order restoration when taskbar auto-hide is enabled.
/// Never hides the taskbar when the user has enabled showing the system taskbar.
/// </summary>
public sealed class SystemTrayTaskbarRecoveryCoordinator
{
    public static readonly int[] DefaultAntiReboundDelaysMs = [150, 400];

    private readonly SystemTrayPeekStateMachine _stateMachine;
    private readonly Func<bool> _isTaskbarHiddenByApp;
    private readonly Action _startMonitoring;
    private readonly Action _stopMonitoring;
    private readonly Action _rehideTaskbar;
    private readonly Action _restorePrimaryDockTopmost;
    private readonly Action<int, Action> _scheduleDelayed;
    private readonly int[] _antiReboundDelaysMs;

    private long _sessionGeneration;
    private long _recoveryGeneration;
    private bool _isMonitoringActive;

    public SystemTrayTaskbarRecoveryCoordinator(
        SystemTrayPeekStateMachine stateMachine,
        Func<bool> isTaskbarHiddenByApp,
        Action startMonitoring,
        Action stopMonitoring,
        Action rehideTaskbar,
        Action restorePrimaryDockTopmost,
        Action<int, Action> scheduleDelayed,
        int[]? antiReboundDelaysMs = null)
    {
        _stateMachine = stateMachine ?? throw new ArgumentNullException(nameof(stateMachine));
        _isTaskbarHiddenByApp = isTaskbarHiddenByApp ?? throw new ArgumentNullException(nameof(isTaskbarHiddenByApp));
        _startMonitoring = startMonitoring ?? throw new ArgumentNullException(nameof(startMonitoring));
        _stopMonitoring = stopMonitoring ?? throw new ArgumentNullException(nameof(stopMonitoring));
        _rehideTaskbar = rehideTaskbar ?? throw new ArgumentNullException(nameof(rehideTaskbar));
        _restorePrimaryDockTopmost = restorePrimaryDockTopmost ?? throw new ArgumentNullException(nameof(restorePrimaryDockTopmost));
        _scheduleDelayed = scheduleDelayed ?? throw new ArgumentNullException(nameof(scheduleDelayed));
        _antiReboundDelaysMs = antiReboundDelaysMs is { Length: > 0 }
            ? (int[])antiReboundDelaysMs.Clone()
            : DefaultAntiReboundDelaysMs;
    }

    public SystemTrayPeekStateMachine StateMachine => _stateMachine;
    public SystemTrayPeekState State => _stateMachine.State;
    public bool IsActive => _stateMachine.IsActive;
    public bool IsPeekingTaskbar => _stateMachine.IsPeekingTaskbar;
    public bool IsMonitoringActive => _isMonitoringActive;
    public long CurrentSessionGeneration => _sessionGeneration;

    public SystemTrayToggleDecision HandleToggleClicked(bool isNativeOverflowVisible, DateTime nowUtc)
    {
        var isTaskbarHiddenByApp = _isTaskbarHiddenByApp();
        var action = _stateMachine.DecideToggle(
            isTaskbarHiddenByApp: isTaskbarHiddenByApp,
            isNativeOverflowVisible: isNativeOverflowVisible,
            nowUtc: nowUtc);

        switch (action)
        {
            case SystemTrayPeekAction.BeginTaskbarPeekAndOverflow:
            case SystemTrayPeekAction.OpenOverflowOnly:
                _recoveryGeneration++;
                _sessionGeneration++;
                EnsureMonitoringStarted();
                return new SystemTrayToggleDecision(action, _sessionGeneration);

            case SystemTrayPeekAction.EndTaskbarPeek:
            case SystemTrayPeekAction.CloseOverflowOnly:
                _sessionGeneration++;
                EnsureMonitoringStopped();
                return new SystemTrayToggleDecision(action, _sessionGeneration);

            case SystemTrayPeekAction.IgnoreDebounced:
            case SystemTrayPeekAction.None:
            default:
                return new SystemTrayToggleDecision(action, _sessionGeneration);
        }
    }

    /// <summary>
    /// Guards asynchronous silent taskbar wake callbacks so a stale open attempt cannot wake
    /// Shell_TrayWnd after the tray session has already been dismissed or taskbar settings changed.
    /// </summary>
    public bool CanWakeTaskbarForSession(long sessionGeneration) =>
        sessionGeneration == _sessionGeneration &&
        _stateMachine.IsPeekingTaskbar &&
        _isTaskbarHiddenByApp();

    /// <summary>
    /// Evaluates a WinEvent or short-lived poll observation. When the overflow closes or loses
    /// focus, immediately stops monitoring and triggers taskbar re-hide + Dock Z-order recovery
    /// (only when taskbar is configured hidden).
    /// </summary>
    public bool HandleObservation(SystemTrayPeekObservation observation, DateTime nowUtc)
    {
        if (!_stateMachine.IsActive)
        {
            EnsureMonitoringStopped();
            return false;
        }

        if (!_stateMachine.EvaluateTick(observation, nowUtc))
            return false;

        _sessionGeneration++;
        EnsureMonitoringStopped();
        ExecuteRecoveryIfTaskbarHidden();
        return true;
    }

    /// <summary>
    /// Handles a global mouse down event outside the overflow/popup and trigger button.
    /// </summary>
    public bool HandleExternalClick(
        DateTime nowUtc,
        bool isClickInsideTrayOrPopup,
        bool isClickOnTriggerButton)
    {
        if (!_stateMachine.IsActive)
            return false;

        if (!_stateMachine.NotifyExternalClick(nowUtc, isClickInsideTrayOrPopup, isClickOnTriggerButton))
            return false;

        _sessionGeneration++;
        EnsureMonitoringStopped();
        ExecuteRecoveryIfTaskbarHidden();
        return true;
    }

    /// <summary>
    /// Ends the current session cleanly. Pass <paramref name="suppressTaskbarRehide"/> = true when
    /// the user is explicitly restoring/showing the system taskbar or during shutdown.
    /// </summary>
    public void EndSession(DateTime nowUtc, bool suppressTaskbarRehide = false)
    {
        _sessionGeneration++;
        EnsureMonitoringStopped();

        if (_stateMachine.IsActive)
            _stateMachine.ForceReset(nowUtc);

        if (suppressTaskbarRehide)
        {
            CancelPendingRecovery();
            return;
        }

        ExecuteRecoveryIfTaskbarHidden();
    }

    /// <summary>
    /// Runs immediate + 150ms/400ms anti-rebound recovery after an asynchronous native overflow close
    /// finishes, guarded by session generation so rapid re-opens are never disturbed.
    /// </summary>
    public void TriggerPostCloseRecovery(long expectedSessionGeneration)
    {
        if (expectedSessionGeneration != _sessionGeneration || _stateMachine.IsActive)
            return;

        ExecuteRecoveryIfTaskbarHidden();
    }

    /// <summary>
    /// Cancels any pending 150ms/400ms anti-rebound follow-up checks (e.g. when the user enables
    /// "Show System Taskbar" or during app shutdown).
    /// </summary>
    public void CancelPendingRecovery()
    {
        _recoveryGeneration++;
    }

    private void EnsureMonitoringStarted()
    {
        if (_isMonitoringActive)
            return;

        _isMonitoringActive = true;
        _startMonitoring();
    }

    private void EnsureMonitoringStopped()
    {
        if (!_isMonitoringActive)
            return;

        _isMonitoringActive = false;
        _stopMonitoring();
    }

    private void ExecuteRecoveryIfTaskbarHidden()
    {
        var recoveryGen = ++_recoveryGeneration;
        if (!_isTaskbarHiddenByApp())
            return;

        // Immediate pass (0ms): re-hide Shell_TrayWnd / Shell_SecondaryTrayWnd and promote primary Dock
        _rehideTaskbar();
        _restorePrimaryDockTopmost();

        // Anti-rebound follow-up passes (150ms, 400ms): counter Explorer's asynchronous taskbar re-show
        foreach (var delayMs in _antiReboundDelaysMs)
        {
            var capturedDelay = Math.Max(1, delayMs);
            _scheduleDelayed(capturedDelay, () =>
            {
                if (recoveryGen != _recoveryGeneration ||
                    _stateMachine.IsActive ||
                    !_isTaskbarHiddenByApp())
                {
                    return;
                }

                _rehideTaskbar();
                _restorePrimaryDockTopmost();
            });
        }
    }
}
