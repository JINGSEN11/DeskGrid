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
