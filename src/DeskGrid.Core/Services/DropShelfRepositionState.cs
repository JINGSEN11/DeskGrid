using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public readonly record struct DropShelfRepositionStepResult(
    bool Moved,
    bool ShouldFinish,
    bool Handled,
    DockWindowPlacement? Placement = null);

public readonly record struct DropShelfRepositionFinishResult(
    bool WasActive,
    bool ShouldCommit,
    double CommittedAnchorRatio,
    bool ShouldRevertPlacement,
    bool ShouldStartSettleAnimation,
    bool ShouldRestartAutoCollapse);

/// <summary>
/// Pure state machine for Drop Shelf vertical title-drag repositioning.
/// Extracted from WPF event handlers so capture-failure, sub-threshold drag-out,
/// DPI-scaled drag threshold, incremental bounce direction, and clamped no-op drags
/// are deterministic and unit-testable.
/// </summary>
public sealed class DropShelfRepositionState
{
    private const double MinThresholdDip = 3.0;

    private int _startCursorY;
    private int _lastCursorY;
    private int _startTopPx;
    private int _lastTopPx;

    public bool IsActive { get; private set; }
    public bool HasStarted { get; private set; }
    public bool HasMoved { get; private set; }
    public double AnchorRatio { get; private set; } = DropShelfSettings.DefaultVerticalAnchor;
    public int LastDragDirection { get; private set; } = 1;

    public bool TryBegin(int startCursorY, int startTopPx, double initialAnchorRatio, bool captureAcquired)
    {
        if (!captureAcquired)
        {
            Cancel();
            return false;
        }

        IsActive = true;
        HasStarted = false;
        HasMoved = false;
        _startCursorY = startCursorY;
        _lastCursorY = startCursorY;
        _startTopPx = startTopPx;
        _lastTopPx = startTopPx;
        AnchorRatio = DropShelfLayoutCalculator.ClampAnchorRatio(initialAnchorRatio);
        LastDragDirection = 1;
        return true;
    }

    public DropShelfRepositionStepResult Step(
        int cursorY,
        bool isLeftButtonPressed,
        DisplayMonitorInfo monitor,
        ShelfEdge edge,
        double widthDip,
        double heightDip,
        double edgeMarginDip,
        double minVerticalDragDistanceDip)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        if (!IsActive)
            return default;

        if (!isLeftButtonPressed)
            return new DropShelfRepositionStepResult(Moved: false, ShouldFinish: true, Handled: false);

        var stepDeltaY = cursorY - _lastCursorY;
        _lastCursorY = cursorY;
        if (stepDeltaY != 0)
            LastDragDirection = Math.Sign(stepDeltaY);

        var totalDeltaY = cursorY - _startCursorY;
        if (!HasStarted)
        {
            var safeMinDip = double.IsFinite(minVerticalDragDistanceDip) && minVerticalDragDistanceDip > 0
                ? minVerticalDragDistanceDip
                : MinThresholdDip;
            var thresholdPx = Math.Max(MinThresholdDip, safeMinDip) * monitor.SafeDpiScaleY;
            if (Math.Abs(totalDeltaY) < thresholdPx)
                return default;

            HasStarted = true;
        }

        var work = DropShelfLayoutCalculator.ResolveWorkArea(monitor);
        if (work.Height <= 0)
            return default;

        var desiredTopPx = _startTopPx + totalDeltaY;
        var (placement, anchorRatio) = DropShelfLayoutCalculator.CalculateShelfPlacementForDesiredTopPx(
            monitor,
            edge,
            widthDip,
            heightDip,
            desiredTopPx,
            edgeMarginDip: edgeMarginDip);

        if (placement.PhysicalTop == _lastTopPx)
            return new DropShelfRepositionStepResult(Moved: false, ShouldFinish: false, Handled: true);

        _lastTopPx = placement.PhysicalTop;
        HasMoved = true;
        AnchorRatio = anchorRatio;
        return new DropShelfRepositionStepResult(Moved: true, ShouldFinish: false, Handled: true, Placement: placement);
    }

    public DropShelfRepositionFinishResult Finish(
        bool commit,
        bool isExpanded,
        bool isMouseOver,
        bool isDragOverWindow,
        bool isDraggingOut)
    {
        var wasActive = IsActive;
        var wasStarted = HasStarted;
        var wasMoved = HasMoved;
        var finalAnchor = DropShelfLayoutCalculator.ClampAnchorRatio(AnchorRatio);

        IsActive = false;
        HasStarted = false;
        HasMoved = false;

        var shouldRestartAutoCollapse = isExpanded && !isMouseOver && !isDragOverWindow && !isDraggingOut;
        if (!wasActive)
        {
            return new DropShelfRepositionFinishResult(
                WasActive: false,
                ShouldCommit: false,
                CommittedAnchorRatio: finalAnchor,
                ShouldRevertPlacement: false,
                ShouldStartSettleAnimation: false,
                ShouldRestartAutoCollapse: shouldRestartAutoCollapse);
        }

        if (!wasStarted || !wasMoved)
        {
            return new DropShelfRepositionFinishResult(
                WasActive: true,
                ShouldCommit: false,
                CommittedAnchorRatio: finalAnchor,
                ShouldRevertPlacement: false,
                ShouldStartSettleAnimation: false,
                ShouldRestartAutoCollapse: shouldRestartAutoCollapse);
        }

        if (!commit)
        {
            return new DropShelfRepositionFinishResult(
                WasActive: true,
                ShouldCommit: false,
                CommittedAnchorRatio: finalAnchor,
                ShouldRevertPlacement: true,
                ShouldStartSettleAnimation: false,
                ShouldRestartAutoCollapse: shouldRestartAutoCollapse);
        }

        return new DropShelfRepositionFinishResult(
            WasActive: true,
            ShouldCommit: true,
            CommittedAnchorRatio: finalAnchor,
            ShouldRevertPlacement: false,
            ShouldStartSettleAnimation: true,
            ShouldRestartAutoCollapse: shouldRestartAutoCollapse);
    }

    public void Cancel()
    {
        IsActive = false;
        HasStarted = false;
        HasMoved = false;
    }
}
