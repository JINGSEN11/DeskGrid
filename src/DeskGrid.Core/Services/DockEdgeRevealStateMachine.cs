namespace DeskGrid.Core.Services;

public enum DockEdgeRevealVisualState
{
    /// <summary>Not hidden by fullscreen; Dock follows normal visibility.</summary>
    Normal,

    /// <summary>Hidden due to an active fullscreen application on this monitor.</summary>
    FullscreenHidden,

    /// <summary>Temporarily revealed above the fullscreen app after bottom-edge dwell.</summary>
    TemporarilyRevealed
}

public readonly record struct DockEdgeRevealStep(
    DockEdgeRevealVisualState State,
    bool StateChanged);

/// <summary>
/// Deterministic per-monitor state machine governing screen-edge hotzone reveal
/// and debounced auto-retract when the Dock is auto-hidden by Intellihide or pinned to desktop.
/// </summary>
public sealed class DockEdgeRevealStateMachine
{
    public const int DefaultRevealDwellMs = 135;
    public const int DefaultHideDelayMs = 250;
    public const int DefaultDockHitBufferPx = 10;

    private readonly int _revealDwellMs;
    private readonly int _hideDelayMs;

    private long? _edgeEnterTimestampMs;
    private long? _dockLeaveTimestampMs;

    public DockEdgeRevealVisualState State { get; private set; } = DockEdgeRevealVisualState.Normal;

    /// <summary>
    /// True while a dwell-to-reveal or delay-to-hide countdown is actively ticking.
    /// Allows high-level cursor polling to skip completely when cursor coordinates are stationary and no timer is pending.
    /// </summary>
    public bool HasPendingTransition => _edgeEnterTimestampMs.HasValue || _dockLeaveTimestampMs.HasValue;

    public DockEdgeRevealStateMachine(
        int revealDwellMs = DefaultRevealDwellMs,
        int hideDelayMs = DefaultHideDelayMs)
    {
        _revealDwellMs = Math.Max(0, revealDwellMs);
        _hideDelayMs = Math.Max(0, hideDelayMs);
    }

    public static bool IsCursorInsideDockArea(
        PhysicalRect dockVisibleBoundsPx,
        int cursorX,
        int cursorY,
        int bufferPx = DefaultDockHitBufferPx)
    {
        if (dockVisibleBoundsPx.IsEmpty)
            return false;

        return dockVisibleBoundsPx.Expand(bufferPx).Contains(cursorX, cursorY);
    }

    public void Reset(bool isFullscreenHidden = false)
    {
        _edgeEnterTimestampMs = null;
        _dockLeaveTimestampMs = null;
        State = isFullscreenHidden
            ? DockEdgeRevealVisualState.FullscreenHidden
            : DockEdgeRevealVisualState.Normal;
    }

    /// <summary>
    /// Enters <see cref="DockEdgeRevealVisualState.TemporarilyRevealed"/> directly when
    /// Smart Auto-Hide becomes active while an interactive overlay (e.g., Control Center)
    /// is currently open on the Dock, so the Dock remains visible until the overlay closes
    /// and the cursor leaves the Dock area.
    /// </summary>
    public void HoldTemporarilyRevealed()
    {
        _edgeEnterTimestampMs = null;
        _dockLeaveTimestampMs = null;
        State = DockEdgeRevealVisualState.TemporarilyRevealed;
    }

    /// <summary>
    /// Advances the state machine based on current fullscreen status, cursor location, and open overlays.
    /// </summary>
    public DockEdgeRevealStep Update(
        long nowMs,
        bool isFullscreenHiddenActive,
        bool revealOnBottomEdgeEnabled,
        bool isCursorAtBottomEdge,
        bool isCursorInsideDock,
        bool hasOpenInteractiveOverlay)
    {
        var previous = State;

        if (!isFullscreenHiddenActive)
        {
            _edgeEnterTimestampMs = null;
            _dockLeaveTimestampMs = null;
            State = DockEdgeRevealVisualState.Normal;
            return new DockEdgeRevealStep(State, State != previous);
        }

        if (!revealOnBottomEdgeEnabled)
        {
            _edgeEnterTimestampMs = null;
            _dockLeaveTimestampMs = null;
            State = DockEdgeRevealVisualState.FullscreenHidden;
            return new DockEdgeRevealStep(State, State != previous);
        }

        if (State == DockEdgeRevealVisualState.Normal)
        {
            _edgeEnterTimestampMs = null;
            _dockLeaveTimestampMs = null;
            State = DockEdgeRevealVisualState.FullscreenHidden;
            return new DockEdgeRevealStep(State, State != previous);
        }

        if (State == DockEdgeRevealVisualState.FullscreenHidden)
        {
            _dockLeaveTimestampMs = null;
            if (isCursorAtBottomEdge)
            {
                _edgeEnterTimestampMs ??= nowMs;
                if (nowMs - _edgeEnterTimestampMs.Value >= _revealDwellMs)
                {
                    _edgeEnterTimestampMs = null;
                    State = DockEdgeRevealVisualState.TemporarilyRevealed;
                }
            }
            else
            {
                _edgeEnterTimestampMs = null;
            }

            return new DockEdgeRevealStep(State, State != previous);
        }

        // State == DockEdgeRevealVisualState.TemporarilyRevealed
        _edgeEnterTimestampMs = null;
        if (hasOpenInteractiveOverlay || isCursorInsideDock || isCursorAtBottomEdge)
        {
            _dockLeaveTimestampMs = null;
        }
        else
        {
            _dockLeaveTimestampMs ??= nowMs;
            if (nowMs - _dockLeaveTimestampMs.Value >= _hideDelayMs)
            {
                _dockLeaveTimestampMs = null;
                State = DockEdgeRevealVisualState.FullscreenHidden;
            }
        }

        return new DockEdgeRevealStep(State, State != previous);
    }
}
