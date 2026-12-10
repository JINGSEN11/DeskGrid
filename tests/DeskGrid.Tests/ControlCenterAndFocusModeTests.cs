using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.Tests;

public sealed class ControlCenterAndFocusModeTests
{
    [TestFact]
    public void FocusModeService_RecordsSnapshotAndRestoresStrictlyOriginallyVisibleElements()
    {
        var service = new FocusModeService();
        AssertEx.False(service.IsFocusModeActive);

        // Scenario 1: Desktop icons visible, taskbar already hidden, grids visible
        var snap = service.EnterFocusMode(
            areDesktopIconsVisible: true,
            isTaskbarVisible: false,
            areGridsVisible: true);

        AssertEx.True(service.IsFocusModeActive);
        AssertEx.True(snap.WereDesktopIconsVisible);
        AssertEx.False(snap.WasTaskbarVisible);
        AssertEx.True(snap.WereGridsVisible);

        // Re-entering while active must NOT overwrite original snapshot
        var snapAgain = service.EnterFocusMode(false, false, false);
        AssertEx.True(snapAgain.WereDesktopIconsVisible);
        AssertEx.False(snapAgain.WasTaskbarVisible);
        AssertEx.True(snapAgain.WereGridsVisible);

        // Exiting must restore ONLY icons & grids; taskbar must stay hidden!
        var restore = service.ExitFocusMode();
        AssertEx.False(service.IsFocusModeActive);
        AssertEx.True(restore.RestoreDesktopIcons);
        AssertEx.False(restore.RestoreTaskbar);
        AssertEx.True(restore.RestoreGrids);

        // Scenario 2: Grids already hidden, desktop icons hidden, taskbar visible
        service.EnterFocusMode(false, true, false);
        var restore2 = service.ExitFocusMode();
        AssertEx.False(restore2.RestoreDesktopIcons);
        AssertEx.True(restore2.RestoreTaskbar);
        AssertEx.False(restore2.RestoreGrids);

        // Scenario 3: Exiting when inactive is a clean no-op
        var noop = service.ExitFocusMode();
        AssertEx.False(noop.RestoreDesktopIcons);
        AssertEx.False(noop.RestoreTaskbar);
        AssertEx.False(noop.RestoreGrids);
    }

    [TestFact]
    public void ControlCenterToggleGuard_Enforces250MsDeactivatedDebounceInterlock()
    {
        var t0 = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

        // Never deactivated -> opens immediately
        AssertEx.Equal(
            ControlCenterToggleAction.Open,
            ControlCenterToggleGuard.DecideToggle(false, DateTime.MinValue, t0));

        // Currently visible -> closes immediately regardless of timestamp
        AssertEx.Equal(
            ControlCenterToggleAction.Close,
            ControlCenterToggleGuard.DecideToggle(true, t0, t0.AddMilliseconds(20)));

        // Deactivated 40ms ago (user clicked Dock Control Center icon while open -> Deactivated fired first)
        AssertEx.Equal(
            ControlCenterToggleAction.IgnoreDebounced,
            ControlCenterToggleGuard.DecideToggle(false, t0, t0.AddMilliseconds(40)));

        // Boundary at 249ms -> still debounced
        AssertEx.Equal(
            ControlCenterToggleAction.IgnoreDebounced,
            ControlCenterToggleGuard.DecideToggle(false, t0, t0.AddMilliseconds(249)));

        // At 250ms -> allowed to reopen cleanly
        AssertEx.Equal(
            ControlCenterToggleAction.Open,
            ControlCenterToggleGuard.DecideToggle(false, t0, t0.AddMilliseconds(250)));
    }

    [TestFact]
    public void ControlCenterToggleGuard_ComputesAccurateHighDpiDipPlacementAcrossAllEdges()
    {
        // Simulate 4K display at 175% DPI scaling (3840x2160 physical -> 2194.29x1234.29 DIP)
        const double scale175 = 1.75;
        var workDip = new DipRect(0, 0, 3840.0 / scale175, 2088.0 / scale175);
        var dockPillDip = new DipRect(600, workDip.Bottom - 68, 1594, workDip.Bottom - 10);
        var ccButtonDip = new DipRect(1490, dockPillDip.Top + 10, 1528, dockPillDip.Bottom - 10);

        const double popupW = 276.0;
        const double popupH = 310.0;

        // Bottom edge: opens 10 DIP above Dock pill, right-aligned with Control Center button
        var (bLeft, bTop) = ControlCenterToggleGuard.ComputeAnchoredDipPosition(
            workDip, dockPillDip, ccButtonDip, DockEdge.Bottom, popupW, popupH);
        AssertEx.Near(Math.Round(ccButtonDip.Right - popupW), bLeft, 0.5);
        AssertEx.Near(Math.Round(dockPillDip.Top - popupH - 10.0), bTop, 0.5);
        AssertEx.True(bLeft >= workDip.Left + 8.0 && bLeft + popupW <= workDip.Right - 8.0);
        AssertEx.True(bTop >= workDip.Top + 8.0);

        // Top edge: opens 10 DIP below Dock pill
        var topDockDip = new DipRect(600, 10, 1594, 68);
        var topBtnDip = new DipRect(1490, 20, 1528, 58);
        var (_, tTop) = ControlCenterToggleGuard.ComputeAnchoredDipPosition(
            workDip, topDockDip, topBtnDip, DockEdge.Top, popupW, popupH);
        AssertEx.Near(Math.Round(topDockDip.Bottom + 10.0), tTop, 0.5);

        // Left edge: opens 10 DIP to the right of Dock pill
        var leftDockDip = new DipRect(10, 200, 68, 900);
        var leftBtnDip = new DipRect(20, 780, 58, 818);
        var (lLeft, _) = ControlCenterToggleGuard.ComputeAnchoredDipPosition(
            workDip, leftDockDip, leftBtnDip, DockEdge.Left, popupW, popupH);
        AssertEx.Near(Math.Round(leftDockDip.Right + 10.0), lLeft, 0.5);

        // Right edge: opens 10 DIP to the left of Dock pill
        var rightDockDip = new DipRect(workDip.Right - 68, 200, workDip.Right - 10, 900);
        var rightBtnDip = new DipRect(rightDockDip.Left + 10, 780, rightDockDip.Right - 10, 818);
        var (rLeft, _) = ControlCenterToggleGuard.ComputeAnchoredDipPosition(
            workDip, rightDockDip, rightBtnDip, DockEdge.Right, popupW, popupH);
        AssertEx.Near(Math.Round(rightDockDip.Left - popupW - 10.0), rLeft, 0.5);
    }

    [TestFact]
    public void DockLayoutMetrics_AccountsForRightSystemIconGroupWithinScreenConstraints()
    {
        var withoutSystem = DockLayoutMetrics.CalculateConstrained(
            requestedDockScale: 1.0,
            requestedMaxMagnificationScale: 1.42,
            enableMagnification: true,
            baseMagnificationRadius: 130.0,
            dockEdge: DockEdge.Bottom,
            workAreaDipWidth: 1920,
            workAreaDipHeight: 1040,
            pinnedCount: 8,
            runningCount: 3,
            showClock: true,
            quickToolCount: 4,
            systemIconCount: 0);

        var withRightSystemGroup = DockLayoutMetrics.CalculateConstrained(
            requestedDockScale: 1.0,
            requestedMaxMagnificationScale: 1.42,
            enableMagnification: true,
            baseMagnificationRadius: 130.0,
            dockEdge: DockEdge.Bottom,
            workAreaDipWidth: 1920,
            workAreaDipHeight: 1040,
            pinnedCount: 8,
            runningCount: 3,
            showClock: true,
            quickToolCount: 4,
            systemIconCount: 2);

        var withoutClock = DockLayoutMetrics.CalculateConstrained(
            requestedDockScale: 1.0,
            requestedMaxMagnificationScale: 1.42,
            enableMagnification: true,
            baseMagnificationRadius: 130.0,
            dockEdge: DockEdge.Bottom,
            workAreaDipWidth: 1920,
            workAreaDipHeight: 1040,
            pinnedCount: 8,
            runningCount: 3,
            showClock: false,
            quickToolCount: 4,
            systemIconCount: 2);

        var verticalCrowded = DockLayoutMetrics.CalculateConstrained(
            requestedDockScale: 1.0,
            requestedMaxMagnificationScale: 1.42,
            enableMagnification: true,
            baseMagnificationRadius: 130.0,
            dockEdge: DockEdge.Left,
            workAreaDipWidth: 1920,
            workAreaDipHeight: 1040,
            pinnedCount: 10,
            runningCount: 4,
            showClock: true,
            quickToolCount: 4,
            systemIconCount: 2);

        AssertEx.True(withRightSystemGroup.EstimatedPillLengthDip > withoutSystem.EstimatedPillLengthDip);
        AssertEx.True(withRightSystemGroup.EstimatedPillLengthDip <= withRightSystemGroup.MaxAllowedPillLengthDip);
        AssertEx.True(withoutClock.EstimatedPillLengthDip < withRightSystemGroup.EstimatedPillLengthDip);
        AssertEx.True(verticalCrowded.EstimatedPillLengthDip <= verticalCrowded.MaxAllowedPillLengthDip);
        AssertEx.Near(13.0, withRightSystemGroup.Metrics.ClockTimeFontSize, 0.01);
        AssertEx.Near(10.0, withRightSystemGroup.Metrics.ClockDateFontSize, 0.01);
    }

    [TestFact]
    public void HardwareServices_DegradeSafelyWithoutUnhandledExceptions()
    {
        var battery = SystemBatteryService.QueryBatteryStatus();
        AssertEx.True(battery.Percent >= 0 && battery.Percent <= 100);

        var brightnessService = new SystemBrightnessService();
        var unsupported = brightnessService.QueryBrightness(0, monitorDeviceName: null, allowUnmatchedWmiFallback: false);
        AssertEx.False(unsupported.IsSupported);

        var bluetoothService = new SystemBluetoothService();
        var bluetooth = bluetoothService.QueryBluetoothStatus();
        if (!bluetooth.IsAvailable)
            AssertEx.False(bluetooth.IsOn);
    }
}
