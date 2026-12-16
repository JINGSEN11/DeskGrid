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
    bool IsCursorOverTaskbarOrOverflow);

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

        if (isTaskbarHiddenByApp)
        {
            State = SystemTrayPeekState.PeekingTaskbar;
            return SystemTrayPeekAction.BeginTaskbarPeekAndOverflow;
        }

        State = SystemTrayPeekState.OverflowOnly;
        return SystemTrayPeekAction.OpenOverflowOnly;
    }

    /// <summary>
    /// Evaluates periodic tray/focus observations while Peek or OverflowOnly is active.
    /// Returns true when the active session should terminate (and re-hide taskbar / restore Dock if peeking).
    /// </summary>
    public bool EvaluateTick(SystemTrayPeekObservation observation, DateTime nowUtc)
    {
        if (State == SystemTrayPeekState.Idle)
            return false;

        // Allow native taskbar and Win11 XAML overflow flyout time to appear & acquire focus.
        if (_openedUtc != DateTime.MinValue)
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
            if (observation.IsOverflowVisible || observation.IsContextMenuOpen)
            {
                _outsideSinceUtc = null;
                return false;
            }

            TransitionToIdle(nowUtc);
            return true;
        }

        // PeekingTaskbar: remain visible while overflow is open, a tray menu/popup is open,
        // focus is on taskbar/tray popup, or cursor hovers over taskbar/overflow so the user can
        // freely move between overflow icons and pinned taskbar tray icons.
        var isEngaged =
            observation.IsOverflowVisible ||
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
        _lastDismissedUtc = nowUtc;
    }
}
