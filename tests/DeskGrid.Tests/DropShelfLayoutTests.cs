using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public static class DropShelfLayoutTests
{
    [TestFact]
    public static void CalculateTriggerPlacement_SnapsToRightAndLeftAcrossDpi()
    {
        AssertEx.Equal(4.0, DropShelfLayoutCalculator.DefaultTriggerWidthDip);

        var monitor150 = new DisplayMonitorInfo(
            DeviceName: "DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 2560, 1440),
            WorkingAreaPx: new PhysicalRect(0, 0, 2560, 1368),
            DpiScaleX: 1.5,
            DpiScaleY: 1.5);

        var rightTrigger = DropShelfLayoutCalculator.CalculateTriggerPlacement(monitor150, ShelfEdge.Right);
        AssertEx.Equal(6, rightTrigger.PhysicalWidth);
        AssertEx.Equal(2560, rightTrigger.PhysicalLeft + rightTrigger.PhysicalWidth);
        AssertEx.Equal((int)Math.Round(1368 * 0.60), rightTrigger.PhysicalHeight);
        AssertEx.True(rightTrigger.PhysicalTop >= 0);
        AssertEx.True(rightTrigger.PhysicalTop + rightTrigger.PhysicalHeight <= 1368);

        var leftTrigger = DropShelfLayoutCalculator.CalculateTriggerPlacement(monitor150, ShelfEdge.Left);
        AssertEx.Equal(0, leftTrigger.PhysicalLeft);
        AssertEx.Equal(6, leftTrigger.PhysicalWidth);

        var monitor125 = new DisplayMonitorInfo(
            DeviceName: "DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 2560, 1440),
            WorkingAreaPx: new PhysicalRect(0, 0, 2560, 1380),
            DpiScaleX: 1.25,
            DpiScaleY: 1.25);

        var rightTrigger125 = DropShelfLayoutCalculator.CalculateTriggerPlacement(monitor125, ShelfEdge.Right);
        AssertEx.Equal(5, rightTrigger125.PhysicalWidth);
        AssertEx.Equal(2560, rightTrigger125.PhysicalLeft + rightTrigger125.PhysicalWidth);
        AssertEx.Equal((int)Math.Round(1380 * 0.60), rightTrigger125.PhysicalHeight);
    }

    [TestFact]
    public static void CalculateShelfPlacement_ClampsWithinSecondaryMonitorNegativeCoords()
    {
        var secondary200 = new DisplayMonitorInfo(
            DeviceName: "DISPLAY2",
            Handle: 2,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(-3840, 0, 0, 2160),
            WorkingAreaPx: new PhysicalRect(-3840, 0, 0, 2064),
            DpiScaleX: 2.0,
            DpiScaleY: 2.0);

        var expandedRight = DropShelfLayoutCalculator.CalculateShelfPlacement(
            secondary200,
            ShelfEdge.Right,
            widthDip: 240,
            heightDip: 320);

        AssertEx.Equal(480, expandedRight.PhysicalWidth);
        AssertEx.Equal(640, expandedRight.PhysicalHeight);
        AssertEx.Equal(0, expandedRight.PhysicalLeft + expandedRight.PhysicalWidth);
        AssertEx.Equal(-480, expandedRight.PhysicalLeft);
        AssertEx.Near(-240.0, expandedRight.DipLeft, 0.01);

        var pillLeft = DropShelfLayoutCalculator.CalculateShelfPlacement(
            secondary200,
            ShelfEdge.Left,
            widthDip: 8,
            heightDip: 120);

        AssertEx.Equal(-3840, pillLeft.PhysicalLeft);
        AssertEx.Equal(16, pillLeft.PhysicalWidth);
        AssertEx.True(pillLeft.PhysicalTop >= 0);
        AssertEx.True(pillLeft.PhysicalTop + pillLeft.PhysicalHeight <= 2064);
    }

    [TestFact]
    public static void CalculateShelfPlacement_HonorsVerticalAnchorAndClampsAtEdges()
    {
        var monitor = new DisplayMonitorInfo(
            DeviceName: "DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 2560, 1440),
            WorkingAreaPx: new PhysicalRect(0, 0, 2560, 1368),
            DpiScaleX: 1.5,
            DpiScaleY: 1.5);

        // 240x320 DIP -> 360x480 px; work height 1368; anchor 0.25 -> center 342 -> top 102
        var quarter = DropShelfLayoutCalculator.CalculateShelfPlacement(
            monitor, ShelfEdge.Right, 240, 320, edgeMarginDip: 4, verticalAnchorRatio: 0.25);
        AssertEx.Equal(102, quarter.PhysicalTop);

        // Anchor clamping at top/bottom keeps the shelf inside the work area (with 12 DIP margin).
        var top = DropShelfLayoutCalculator.CalculateShelfPlacement(
            monitor, ShelfEdge.Left, 240, 320, edgeMarginDip: 4, verticalAnchorRatio: -1.0);
        AssertEx.Equal(18, top.PhysicalTop);

        var bottom = DropShelfLayoutCalculator.CalculateShelfPlacement(
            monitor, ShelfEdge.Right, 240, 320, edgeMarginDip: 4, verticalAnchorRatio: 2.0);
        AssertEx.Equal(1368 - 480 - 18, bottom.PhysicalTop);
    }

    [TestFact]
    public static void CalculateTriggerPlacement_FollowsVerticalAnchor()
    {
        var monitor = new DisplayMonitorInfo(
            DeviceName: "DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 2560, 1440),
            WorkingAreaPx: new PhysicalRect(0, 0, 2560, 1368),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        var centered = DropShelfLayoutCalculator.CalculateTriggerPlacement(monitor, ShelfEdge.Left, verticalAnchorRatio: 0.5);
        AssertEx.Equal(0, centered.PhysicalLeft);
        AssertEx.Equal((int)Math.Round(1368 * 0.5 - centered.PhysicalHeight / 2.0), centered.PhysicalTop);

        var lower = DropShelfLayoutCalculator.CalculateTriggerPlacement(
            monitor, ShelfEdge.Right, heightRatio: 0.25, verticalAnchorRatio: 0.75);
        var expectedCenter = 1368 * 0.75;
        AssertEx.Equal((int)Math.Round(expectedCenter - lower.PhysicalHeight / 2.0), lower.PhysicalTop);
        AssertEx.Equal(2560, lower.PhysicalLeft + lower.PhysicalWidth);

        // A tall trigger near the bottom is clamped inside the work area.
        var clamped = DropShelfLayoutCalculator.CalculateTriggerPlacement(monitor, ShelfEdge.Left, verticalAnchorRatio: 1.0);
        AssertEx.Equal(1368 - clamped.PhysicalHeight, clamped.PhysicalTop);
    }

    [TestFact]
    public static void CalculateShelfPlacement_ClampsOversizedHeightToWorkArea()
    {
        var smallMonitor = new DisplayMonitorInfo(
            DeviceName: "DISPLAY3",
            Handle: 3,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 800, 600),
            WorkingAreaPx: new PhysicalRect(0, 0, 800, 560),
            DpiScaleX: 1.25,
            DpiScaleY: 1.25);

        var placement = DropShelfLayoutCalculator.CalculateShelfPlacement(
            smallMonitor,
            ShelfEdge.Right,
            widthDip: 240,
            heightDip: 900,
            verticalMarginDip: 12);

        AssertEx.True(placement.PhysicalTop >= 0);
        AssertEx.True(placement.PhysicalTop + placement.PhysicalHeight <= 560);
        AssertEx.Equal(800, placement.PhysicalLeft + placement.PhysicalWidth);
    }

    [TestFact]
    public static void DropShelfRepositionState_CaptureFailure_NeverStaysActive()
    {
        var monitor = new DisplayMonitorInfo(
            DeviceName: "DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 2560, 1440),
            WorkingAreaPx: new PhysicalRect(0, 0, 2560, 1368),
            DpiScaleX: 1.5,
            DpiScaleY: 1.5);

        var state = new DropShelfRepositionState();
        var begun = state.TryBegin(startCursorY: 400, startTopPx: 300, initialAnchorRatio: 0.5, captureAcquired: false);

        AssertEx.False(begun, "TryBegin must fail when CaptureMouse fails.");
        AssertEx.False(state.IsActive, "IsActive must remain false when capture fails so auto-collapse is never blocked.");
        AssertEx.False(state.HasStarted);

        var step = state.Step(
            cursorY: 520,
            isLeftButtonPressed: true,
            monitor,
            ShelfEdge.Right,
            DropShelfLayoutCalculator.DefaultExpandedWidthDip,
            heightDip: 260,
            edgeMarginDip: 4.0,
            minVerticalDragDistanceDip: 4.0);
        AssertEx.False(step.Moved);
        AssertEx.False(step.ShouldFinish);
    }

    [TestFact]
    public static void DropShelfRepositionState_SubThresholdDragOut_RestartsAutoCollapseWithoutCommit()
    {
        // At 200% DPI, a 4 DIP drag threshold equals 8 physical pixels.
        var monitor200 = new DisplayMonitorInfo(
            DeviceName: "DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 3840, 2160),
            WorkingAreaPx: new PhysicalRect(0, 0, 3840, 2064),
            DpiScaleX: 2.0,
            DpiScaleY: 2.0);

        var state = new DropShelfRepositionState();
        AssertEx.True(state.TryBegin(startCursorY: 600, startTopPx: 500, initialAnchorRatio: 0.5, captureAcquired: true));

        // 6 physical pixels is < 8 px (4 DIP * 2.0), so drag must NOT start yet.
        var subThreshold = state.Step(
            cursorY: 606,
            isLeftButtonPressed: true,
            monitor200,
            ShelfEdge.Right,
            DropShelfLayoutCalculator.DefaultExpandedWidthDip,
            heightDip: 240,
            edgeMarginDip: 4.0,
            minVerticalDragDistanceDip: 4.0);
        AssertEx.False(subThreshold.Moved);
        AssertEx.False(state.HasStarted, "DPI-scaled threshold must require 8px at 200% DPI for 4 DIP minimum.");

        // User dragged horizontally outside the shelf and released left mouse button.
        var finish = state.Finish(
            commit: state.HasStarted,
            isExpanded: true,
            isMouseOver: false,
            isDragOverWindow: false,
            isDraggingOut: false);

        AssertEx.False(state.IsActive);
        AssertEx.True(finish.WasActive);
        AssertEx.False(finish.ShouldCommit);
        AssertEx.False(finish.ShouldStartSettleAnimation);
        AssertEx.True(finish.ShouldRestartAutoCollapse, "Releasing outside after a sub-threshold press must restart auto-collapse.");
    }

    [TestFact]
    public static void DropShelfRepositionState_MissedMouseUpOnMove_SignalsFinishAndRecovers()
    {
        var monitor = new DisplayMonitorInfo(
            DeviceName: "DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 1920, 1080),
            WorkingAreaPx: new PhysicalRect(0, 0, 1920, 1032),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        var state = new DropShelfRepositionState();
        AssertEx.True(state.TryBegin(startCursorY: 300, startTopPx: 250, initialAnchorRatio: 0.5, captureAcquired: true));

        var step = state.Step(
            cursorY: 320,
            isLeftButtonPressed: false,
            monitor,
            ShelfEdge.Right,
            DropShelfLayoutCalculator.DefaultExpandedWidthDip,
            heightDip: 220,
            edgeMarginDip: 4.0,
            minVerticalDragDistanceDip: 4.0);

        AssertEx.True(step.ShouldFinish, "Move with released left button must signal finish instead of getting stuck.");

        var finish = state.Finish(
            commit: state.HasStarted,
            isExpanded: true,
            isMouseOver: false,
            isDragOverWindow: false,
            isDraggingOut: false);
        AssertEx.False(state.IsActive);
        AssertEx.True(finish.ShouldRestartAutoCollapse);
    }

    [TestFact]
    public static void DropShelfRepositionState_DirectionUsesLastStep_AndClampedEdgeNoMoveSkipsCommit()
    {
        var monitor = new DisplayMonitorInfo(
            DeviceName: "DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 1920, 1080),
            WorkingAreaPx: new PhysicalRect(0, 0, 1920, 1032),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        // 1) Drag down 300px then pull back up 200px (total delta is still +100, but last direction is UP = -1).
        var state = new DropShelfRepositionState();
        AssertEx.True(state.TryBegin(startCursorY: 200, startTopPx: 200, initialAnchorRatio: 0.3, captureAcquired: true));

        var downStep = state.Step(500, true, monitor, ShelfEdge.Right, 240, 220, 4.0, 4.0);
        AssertEx.True(downStep.Moved);
        AssertEx.Equal(1, state.LastDragDirection);

        var upStep = state.Step(300, true, monitor, ShelfEdge.Right, 240, 220, 4.0, 4.0);
        AssertEx.True(upStep.Moved);
        AssertEx.Equal(-1, state.LastDragDirection, "Bounce direction must follow the last drag step, not cumulative delta from drag start.");

        var commitFinish = state.Finish(commit: true, isExpanded: true, isMouseOver: true, isDragOverWindow: false, isDraggingOut: false);
        AssertEx.True(commitFinish.ShouldCommit);
        AssertEx.True(commitFinish.ShouldStartSettleAnimation);

        // 2) Already at clamped bottom edge, dragging further down produces zero movement -> skip save & settle.
        var bottomPlacement = DropShelfLayoutCalculator.CalculateShelfPlacement(
            monitor, ShelfEdge.Right, 240, 220, edgeMarginDip: 4.0, verticalAnchorRatio: 1.0);
        AssertEx.True(state.TryBegin(startCursorY: 900, startTopPx: bottomPlacement.PhysicalTop, initialAnchorRatio: 1.0, captureAcquired: true));

        var pushPastEdge = state.Step(960, true, monitor, ShelfEdge.Right, 240, 220, 4.0, 4.0);
        AssertEx.False(pushPastEdge.Moved);
        AssertEx.False(state.HasMoved);

        var noOpFinish = state.Finish(commit: true, isExpanded: true, isMouseOver: false, isDragOverWindow: false, isDraggingOut: false);
        AssertEx.False(noOpFinish.ShouldCommit, "Pushing against an already-clamped edge without movement must not persist.");
        AssertEx.False(noOpFinish.ShouldStartSettleAnimation, "No-op edge push must not trigger bounce animation.");
        AssertEx.True(noOpFinish.ShouldRestartAutoCollapse);
    }

    [TestFact]
    public static void DropShelfRepositionState_FallsBackToBoundsWhenWorkingAreaHeightIsZero()
    {
        var badWorkMonitor = new DisplayMonitorInfo(
            DeviceName: "DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 1920, 1080),
            WorkingAreaPx: new PhysicalRect(0, 0, 1920, 0),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        var state = new DropShelfRepositionState();
        AssertEx.True(state.TryBegin(startCursorY: 300, startTopPx: 300, initialAnchorRatio: 0.5, captureAcquired: true));

        var step = state.Step(420, true, badWorkMonitor, ShelfEdge.Right, 240, 220, 4.0, 4.0);
        AssertEx.True(step.Moved, "ResolveWorkArea must fall back to BoundsPx when WorkingAreaPx.Height <= 0.");
        AssertEx.True(step.Placement is not null);
        AssertEx.Equal(420, step.Placement!.Value.PhysicalTop);
    }

    [TestFact]
    public static void CalculateSettleBounceTopPx_ClampsWithinWorkAreaAtTopAndBottomEdges()
    {
        var monitor = new DisplayMonitorInfo(
            DeviceName: "DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 1920, 1080),
            WorkingAreaPx: new PhysicalRect(0, 40, 1920, 1032),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        const int shelfHeight = 300;
        // At top edge (restTopPx = 40), upward direction (-1) at progress 1/6 (Sin(pi/2) = +1) would overshoot to 40 - 10 = 30.
        var topBounce = DropShelfLayoutCalculator.CalculateSettleBounceTopPx(
            monitor,
            restTopPx: 40,
            windowHeightPx: shelfHeight,
            direction: -1,
            amplitudePx: 14.0,
            progress: 1.0 / 6.0);
        AssertEx.Equal(40, topBounce, "Settle bounce must never overshoot above work.Top.");

        // At bottom edge (restTopPx = 1032 - 300 = 732), downward direction (+1) at progress 1/6 would overshoot into taskbar.
        var bottomBounce = DropShelfLayoutCalculator.CalculateSettleBounceTopPx(
            monitor,
            restTopPx: 732,
            windowHeightPx: shelfHeight,
            direction: 1,
            amplitudePx: 14.0,
            progress: 1.0 / 6.0);
        AssertEx.Equal(732, bottomBounce, "Settle bounce must never overshoot below work.Bottom - windowHeightPx.");
    }
}
