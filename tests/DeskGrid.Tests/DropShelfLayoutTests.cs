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
}
