using DeskGrid.Core.Abstractions;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public sealed class DockEnhancementTests
{
    [TestFact]
    public void MultiMonitorPositioning_CalculatesMixedDpiAndNegativeCoordinatesAccurately()
    {
        var leftSecondary = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY2",
            Handle: 2002,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(-1920, 0, 0, 1080),
            WorkingAreaPx: new PhysicalRect(-1920, 0, 0, 1040),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        var primary4k = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY1",
            Handle: 1001,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 3840, 2160),
            WorkingAreaPx: new PhysicalRect(0, 0, 3840, 2088),
            DpiScaleX: 1.5,
            DpiScaleY: 1.5);

        var monitors = new[] { leftSecondary, primary4k };

        // PrimaryOnly returns only primary
        var primarySelection = DockPositionCalculator.SelectTargetMonitors(monitors, DockMultiMonitorModes.PrimaryOnly);
        AssertEx.Equal(1, primarySelection.Count);
        AssertEx.Equal(primary4k.DeviceName, primarySelection[0].DeviceName);

        // AllMonitors returns every monitor
        var allSelection = DockPositionCalculator.SelectTargetMonitors(monitors, DockMultiMonitorModes.AllMonitors);
        AssertEx.Equal(2, allSelection.Count);

        // FollowMouse picks monitor containing cursor
        var followLeft = DockPositionCalculator.SelectTargetMonitors(monitors, DockMultiMonitorModes.FollowMouse, -800, 500);
        AssertEx.Equal(1, followLeft.Count);
        AssertEx.Equal(leftSecondary.DeviceName, followLeft[0].DeviceName);

        var followRight = DockPositionCalculator.SelectTargetMonitors(monitors, DockMultiMonitorModes.FollowMouse, 1200, 900);
        AssertEx.Equal(1, followRight.Count);
        AssertEx.Equal(primary4k.DeviceName, followRight[0].DeviceName);

        // Mixed-DPI bottom placement on 4K 150% primary (working area bottom = 2088)
        var placement4kWork = DockPositionCalculator.CalculateBottomPlacement(primary4k, windowDipWidth: 600, windowDipHeight: 120, autoHideSystemTaskbar: false);
        AssertEx.Equal(900, placement4kWork.PhysicalWidth);
        AssertEx.Equal(180, placement4kWork.PhysicalHeight);
        AssertEx.Equal(1470, placement4kWork.PhysicalLeft); // (3840 - 900) / 2
        AssertEx.Equal(1908, placement4kWork.PhysicalTop);  // 2088 - 180
        AssertEx.Near(980.0, placement4kWork.DipLeft, 0.01);
        AssertEx.Near(1272.0, placement4kWork.DipTop, 0.01);

        // AutoHideSystemTaskbar anchors to full monitor bottom (2160)
        var placement4kFull = DockPositionCalculator.CalculateBottomPlacement(primary4k, windowDipWidth: 600, windowDipHeight: 120, autoHideSystemTaskbar: true);
        AssertEx.Equal(1980, placement4kFull.PhysicalTop); // 2160 - 180

        // Secondary monitor with negative X coordinates
        var placementLeft = DockPositionCalculator.CalculateBottomPlacement(leftSecondary, windowDipWidth: 600, windowDipHeight: 120, autoHideSystemTaskbar: false);
        AssertEx.Equal(-1260, placementLeft.PhysicalLeft); // -1920 + (1920 - 600) / 2
        AssertEx.Equal(920, placementLeft.PhysicalTop);    // 1040 - 120

        // Multi-window popup clamped strictly inside secondary monitor bounds
        var (popupLeft, popupTop) = DockPositionCalculator.ClampPopupAboveAnchor(
            leftSecondary,
            anchorCenterX: -1910,
            anchorTopY: 960,
            popupWidthPx: 260,
            popupHeightPx: 140);
        AssertEx.Equal(-1912, popupLeft); // -1920 + 8 margin
        AssertEx.Equal(810, popupTop);    // 960 - 140 - 10
    }

    [TestFact]
    public void MultiMonitorPositioning_ReentrancyGuardAndThresholdPreventCrossDpiAndNegativeCoordLoops()
    {
        // Secondary monitor with negative X and negative Y coordinates and 125% DPI (above-left of primary)
        var topLeftSecondary = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY3",
            Handle: 3003,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(-2560, -1440, 0, 0),
            WorkingAreaPx: new PhysicalRect(-2560, -1440, 0, -50),
            DpiScaleX: 1.25,
            DpiScaleY: 1.25);

        // Secondary monitor to the right of primary with 200% HiDPI scaling
        var rightHiDpiSecondary = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY4",
            Handle: 4004,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(3840, 0, 7680, 2160),
            WorkingAreaPx: new PhysicalRect(3840, 0, 7680, 2064),
            DpiScaleX: 2.0,
            DpiScaleY: 2.0);

        // Verify negative X & Y secondary placement stays strictly within its own working area (never pulled toward primary 0,0)
        var topLeftPlacement = DockPositionCalculator.CalculateBottomPlacement(
            topLeftSecondary,
            windowDipWidth: 500,
            windowDipHeight: 100,
            autoHideSystemTaskbar: false);
        AssertEx.Equal(625, topLeftPlacement.PhysicalWidth);
        AssertEx.Equal(125, topLeftPlacement.PhysicalHeight);
        AssertEx.Equal(-1592, topLeftPlacement.PhysicalLeft); // -2560 + round((2560 - 625) / 2) = -1592
        AssertEx.Equal(-175, topLeftPlacement.PhysicalTop);   // -50 - 125
        AssertEx.True(topLeftPlacement.PhysicalLeft >= topLeftSecondary.WorkingAreaPx.Left);
        AssertEx.True(topLeftPlacement.PhysicalLeft + topLeftPlacement.PhysicalWidth <= topLeftSecondary.WorkingAreaPx.Right);
        AssertEx.True(topLeftPlacement.PhysicalTop >= topLeftSecondary.WorkingAreaPx.Top);
        AssertEx.True(topLeftPlacement.PhysicalTop + topLeftPlacement.PhysicalHeight <= topLeftSecondary.WorkingAreaPx.Bottom);

        // Verify 200% HiDPI secondary monitor placement
        var hiDpiPlacement = DockPositionCalculator.CalculateBottomPlacement(
            rightHiDpiSecondary,
            windowDipWidth: 500,
            windowDipHeight: 100,
            autoHideSystemTaskbar: false);
        AssertEx.Equal(1000, hiDpiPlacement.PhysicalWidth);
        AssertEx.Equal(200, hiDpiPlacement.PhysicalHeight);
        AssertEx.Equal(5260, hiDpiPlacement.PhysicalLeft); // 3840 + (3840 - 1000) / 2
        AssertEx.Equal(1864, hiDpiPlacement.PhysicalTop);  // 2064 - 200
        AssertEx.Near(2630.0, hiDpiPlacement.DipLeft, 0.01);
        AssertEx.Near(932.0, hiDpiPlacement.DipTop, 0.01);

        // 1. Re-entrancy lock blocks recursive positioning triggered by SizeChanged / LocationChanged / OnDpiChanged
        var guard = new DockPositionGuard();
        var outerExecutions = 0;
        var nestedExecutions = 0;

        var outerRan = guard.TryExecute(() =>
        {
            outerExecutions++;
            AssertEx.True(guard.IsUpdatingPosition);

            // Simulate nested re-entrant callbacks firing during SetWindowPos / Left / Top mutation
            var nested1 = guard.TryExecute(() => nestedExecutions++);
            var nested2 = guard.TryExecute(() => nestedExecutions++);
            AssertEx.False(nested1);
            AssertEx.False(nested2);
        });

        AssertEx.True(outerRan);
        AssertEx.Equal(1, outerExecutions);
        AssertEx.Equal(0, nestedExecutions);
        AssertEx.False(guard.IsUpdatingPosition);

        // Lock must always release cleanly even if an exception is thrown
        var threw = false;
        try
        {
            guard.TryExecute(() => throw new InvalidOperationException("Simulated Win32 error"));
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        AssertEx.True(threw);
        AssertEx.False(guard.IsUpdatingPosition);

        // 2. Minimum change threshold (< 0.5 DIP and <= 1px physical) prevents rounding ping-pong loops
        AssertEx.False(DockPositionGuard.ShouldUpdateDipPosition(100.0, 200.0, 100.0, 200.0));
        AssertEx.False(DockPositionGuard.ShouldUpdateDipPosition(100.0, 200.0, 100.49, 199.51));
        AssertEx.True(DockPositionGuard.ShouldUpdateDipPosition(100.0, 200.0, 100.5, 200.0));
        AssertEx.True(DockPositionGuard.ShouldUpdateDipPosition(100.0, 200.0, 100.0, 200.5));
        AssertEx.True(DockPositionGuard.ShouldUpdateDipPosition(double.NaN, double.NaN, -1273.6, -140.0));
        AssertEx.False(DockPositionGuard.ShouldUpdateDipPosition(100.0, 200.0, double.NaN, 200.0));

        var currentSecondaryRect = new PhysicalRect(
            topLeftPlacement.PhysicalLeft,
            topLeftPlacement.PhysicalTop,
            topLeftPlacement.PhysicalLeft + topLeftPlacement.PhysicalWidth,
            topLeftPlacement.PhysicalTop + topLeftPlacement.PhysicalHeight);

        AssertEx.False(DockPositionGuard.ShouldUpdatePhysicalPosition(currentSecondaryRect, topLeftPlacement.PhysicalLeft, topLeftPlacement.PhysicalTop));
        AssertEx.False(DockPositionGuard.ShouldUpdatePhysicalPosition(currentSecondaryRect, topLeftPlacement.PhysicalLeft + 1, topLeftPlacement.PhysicalTop - 1));
        AssertEx.True(DockPositionGuard.ShouldUpdatePhysicalPosition(currentSecondaryRect, topLeftPlacement.PhysicalLeft + 2, topLeftPlacement.PhysicalTop));
        AssertEx.True(DockPositionGuard.ShouldUpdatePhysicalPosition(null, topLeftPlacement.PhysicalLeft, topLeftPlacement.PhysicalTop));
    }

    [TestFact]
    public void WindowExclusionFilter_ExcludesAllOwnProcessPrimaryAndSecondaryDocks()
    {
        const uint ownPid = 4242;
        const uint chromePid = 9999;
        var excludedHandles = new HashSet<nint> { 1001, 1002, 1003 };

        // Zero handle or zero PID always excluded
        AssertEx.True(WindowExclusionFilter.ShouldExcludeWindow(0, chromePid, ownPid, excludedHandles));
        AssertEx.True(WindowExclusionFilter.ShouldExcludeWindow(5001, 0, ownPid, excludedHandles));

        // Main Dock and all secondary Dock handles owned by current process are 100% excluded
        AssertEx.True(WindowExclusionFilter.ShouldExcludeWindow(1001, ownPid, ownPid, excludedHandles));
        AssertEx.True(WindowExclusionFilter.ShouldExcludeWindow(1002, ownPid, ownPid, excludedHandles));
        AssertEx.True(WindowExclusionFilter.ShouldExcludeWindow(2001, ownPid, ownPid, null));

        // Explicitly registered Dock HWND is excluded even if PID lookup returned another value
        AssertEx.True(WindowExclusionFilter.ShouldExcludeWindow(1003, chromePid, ownPid, excludedHandles));

        // Child/owned windows whose root ancestor or owner belongs to DeskGrid process are excluded
        AssertEx.True(WindowExclusionFilter.ShouldExcludeWindow(6001, chromePid, ownPid, excludedHandles, rootAncestorProcessId: ownPid));
        AssertEx.True(WindowExclusionFilter.ShouldExcludeWindow(6002, chromePid, ownPid, excludedHandles, ownerProcessId: ownPid));

        // Normal external app windows are tracked
        AssertEx.False(WindowExclusionFilter.ShouldExcludeWindow(7001, chromePid, ownPid, excludedHandles));
    }

    [TestFact]
    public void WindowTrackabilityFilter_PreservesMinimizedTaskbarWindowsWhileExcludingTrayHiddenAndOtherDesktops()
    {
        // 1. Minimized UWP / ApplicationFrameWindow cloaked by Shell on CURRENT virtual desktop -> MUST be tracked
        var minimizedUwp = new WindowTrackabilitySnapshot(
            IsVisible: true,
            IsIconic: true,
            IsToolWindow: false,
            IsAppWindow: false,
            IsNoActivate: false,
            HasStandardWindowChrome: true,
            HasOwner: false,
            IsOwnerVisible: false,
            DwmCloaked: 2, // DWM_CLOAKED_SHELL
            IsOnCurrentVirtualDesktop: true,
            Title: "设置",
            ClassName: "ApplicationFrameWindow");
        AssertEx.True(WindowTrackabilityFilter.IsTrackable(minimizedUwp), "Minimized DWM-cloaked UWP window on current desktop must appear in Dock.");

        // 2. Minimized window on ANOTHER virtual desktop -> excluded
        var otherDesktopMinimized = minimizedUwp with { IsOnCurrentVirtualDesktop = false };
        AssertEx.False(WindowTrackabilityFilter.IsTrackable(otherDesktopMinimized), "Minimized window on another virtual desktop must be excluded.");

        // 3. Suspended/pre-launched non-minimized cloaked UWP window -> excluded
        var suspendedUwp = minimizedUwp with { IsIconic = false };
        AssertEx.False(WindowTrackabilityFilter.IsTrackable(suspendedUwp), "Non-minimized cloaked suspended UWP frame must stay excluded.");

        // 4. Tray-minimized window (SW_HIDE clears WS_VISIBLE) -> excluded even if IsIconic is true
        var trayHidden = new WindowTrackabilitySnapshot(
            IsVisible: false,
            IsIconic: true,
            IsToolWindow: false,
            IsAppWindow: true,
            IsNoActivate: false,
            HasStandardWindowChrome: true,
            HasOwner: false,
            IsOwnerVisible: false,
            DwmCloaked: 0,
            IsOnCurrentVirtualDesktop: true,
            Title: "WeChat",
            ClassName: "WeChatMainWndForPC");
        AssertEx.False(WindowTrackabilityFilter.IsTrackable(trayHidden), "Tray-hidden (SW_HIDE) window must remain excluded.");

        // 5. Minimized main window with invisible hidden owner (e.g. Delphi/WinForms/Qt) -> MUST be tracked
        var hiddenOwnerMinimized = new WindowTrackabilitySnapshot(
            IsVisible: true,
            IsIconic: true,
            IsToolWindow: false,
            IsAppWindow: false,
            IsNoActivate: false,
            HasStandardWindowChrome: true,
            HasOwner: true,
            IsOwnerVisible: false,
            DwmCloaked: 0,
            IsOnCurrentVirtualDesktop: true,
            Title: "Legacy Tool",
            ClassName: "TMainForm");
        AssertEx.True(WindowTrackabilityFilter.IsTrackable(hiddenOwnerMinimized), "Minimized standard window with hidden owner must remain reachable in Dock.");

        // 6. Unminimized floating widget with hidden owner (no WS_EX_APPWINDOW) -> excluded
        var hiddenOwnerWidget = hiddenOwnerMinimized with { IsIconic = false };
        AssertEx.False(WindowTrackabilityFilter.IsTrackable(hiddenOwnerWidget), "Unminimized hidden-owner floating widget must stay excluded.");

        // 7. Owned dialog whose parent window is visible -> excluded
        var ownedDialog = hiddenOwnerMinimized with { IsOwnerVisible = true };
        AssertEx.False(WindowTrackabilityFilter.IsTrackable(ownedDialog), "Owned dialog of a visible parent window must stay excluded.");

        // 8. Untitled minimized standard Win32 window with process name fallback -> tracked; untitled UWP frame -> excluded
        var untitledMinimizedApp = new WindowTrackabilitySnapshot(
            IsVisible: true,
            IsIconic: true,
            IsToolWindow: false,
            IsAppWindow: false,
            IsNoActivate: false,
            HasStandardWindowChrome: true,
            HasOwner: false,
            IsOwnerVisible: false,
            DwmCloaked: 0,
            IsOnCurrentVirtualDesktop: true,
            Title: string.Empty,
            ClassName: "Chrome_WidgetWin_1",
            FallbackProcessName: "CustomApp");
        AssertEx.True(WindowTrackabilityFilter.IsTrackable(untitledMinimizedApp), "Untitled minimized standard app with resolved process name must appear in Dock.");

        var untitledUwp = untitledMinimizedApp with { ClassName = "ApplicationFrameWindow", FallbackProcessName = "ApplicationFrameHost" };
        AssertEx.False(WindowTrackabilityFilter.IsTrackable(untitledUwp), "Untitled UWP ApplicationFrameWindow placeholder must stay excluded.");

        // 9. Tool window and shell windows always excluded
        AssertEx.False(WindowTrackabilityFilter.IsTrackable(untitledMinimizedApp with { IsToolWindow = true, Title = "Tool" }));
        AssertEx.False(WindowTrackabilityFilter.IsTrackable(untitledMinimizedApp with { ClassName = "Shell_TrayWnd", Title = "Taskbar" }));
    }

    [TestFact]
    public void DockLayoutMetrics_ClampsScaleAndReservesUnclippedTopHeadroom()
    {
        AssertEx.Near(0.70, DockLayoutMetrics.ClampScale(0.10));
        AssertEx.Near(1.30, DockLayoutMetrics.ClampScale(2.50));
        AssertEx.Near(1.00, DockLayoutMetrics.ClampScale(double.NaN));
        AssertEx.Near(1.00, DockLayoutMetrics.ClampScale(double.PositiveInfinity));
        AssertEx.Near(1.00, DockLayoutMetrics.ClampScale(-1.0));
        AssertEx.Near(0.85, DockLayoutMetrics.ClampScale(0.854));

        var small = DockLayoutMetrics.Calculate(dockScale: 0.70, maxMagnificationScale: 1.42, enableMagnification: true);
        var normal = DockLayoutMetrics.Calculate(dockScale: 1.00, maxMagnificationScale: 1.42, enableMagnification: true);
        var large = DockLayoutMetrics.Calculate(dockScale: 1.30, maxMagnificationScale: 1.70, enableMagnification: true);

        // Reference 40px * DockScale
        AssertEx.Near(28.0, small.IconSize);
        AssertEx.Near(40.0, normal.IconSize);
        AssertEx.Near(52.0, large.IconSize);

        // Monotonic scaling across visual elements
        AssertEx.True(small.TileWidth < normal.TileWidth && normal.TileWidth < large.TileWidth);
        AssertEx.True(small.TileHorizontalMargin < normal.TileHorizontalMargin && normal.TileHorizontalMargin < large.TileHorizontalMargin);
        AssertEx.True(small.DividerHeight < normal.DividerHeight && normal.DividerHeight < large.DividerHeight);
        AssertEx.True(small.ClockTimeFontSize < normal.ClockTimeFontSize && normal.ClockTimeFontSize < large.ClockTimeFontSize);
        AssertEx.True(small.PillPaddingHorizontal < normal.PillPaddingHorizontal && normal.PillPaddingHorizontal < large.PillPaddingHorizontal);
        AssertEx.True(small.EffectiveMagnificationRadius < normal.EffectiveMagnificationRadius && normal.EffectiveMagnificationRadius < large.EffectiveMagnificationRadius);

        // Even at max DockScale (1.30) + max MagnificationScale (1.70), top buffer must exceed upward protrusion
        var maxProtrusion = (1.70 - 1.0) * (large.TileHeight + large.MagnificationLiftPixels);
        AssertEx.True(large.TopBufferHeight > maxProtrusion,
            $"TopBufferHeight ({large.TopBufferHeight}) must exceed max upward protrusion ({maxProtrusion}).");
    }

    [TestFact]
    public void BottomEdgeHotzoneAndStateMachine_HandlesDwellAutoHideOverlaysAndPerMonitorIsolation()
    {
        var monA = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 1920, 1080),
            WorkingAreaPx: new PhysicalRect(0, 0, 1920, 1040),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        var monB = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY2",
            Handle: 2,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(1920, 0, 3840, 1080),
            WorkingAreaPx: new PhysicalRect(1920, 0, 3840, 1040),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        // Bottom edge hotzone checks (<= 2px from bottom pixel 1079 -> 1077..1079)
        AssertEx.True(DockPositionCalculator.IsPointAtMonitorBottomEdge(monA, 960, 1079, edgeTolerancePx: 2));
        AssertEx.True(DockPositionCalculator.IsPointAtMonitorBottomEdge(monA, 960, 1077, edgeTolerancePx: 2));
        AssertEx.False(DockPositionCalculator.IsPointAtMonitorBottomEdge(monA, 960, 1076, edgeTolerancePx: 2));
        AssertEx.False(DockPositionCalculator.IsPointAtMonitorBottomEdge(monA, 2500, 1079, edgeTolerancePx: 2));
        AssertEx.True(DockPositionCalculator.IsPointAtMonitorBottomEdge(monB, 2500, 1079, edgeTolerancePx: 2));

        var smA = new DockEdgeRevealStateMachine(revealDwellMs: 135, hideDelayMs: 350);
        var smB = new DockEdgeRevealStateMachine(revealDwellMs: 135, hideDelayMs: 350);

        // Enter fullscreen on Monitor A only; Monitor B stays Normal
        var sA = smA.Update(0, isFullscreenHiddenActive: true, revealOnBottomEdgeEnabled: true, false, false, false);
        var sB = smB.Update(0, isFullscreenHiddenActive: false, revealOnBottomEdgeEnabled: true, false, false, false);
        AssertEx.Equal(DockEdgeRevealVisualState.FullscreenHidden, sA.State);
        AssertEx.Equal(DockEdgeRevealVisualState.Normal, sB.State);

        // Brief brush of bottom edge (< 135ms) must NOT trigger reveal
        AssertEx.False(smA.HasPendingTransition);
        smA.Update(100, true, true, isCursorAtBottomEdge: true, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.True(smA.HasPendingTransition);
        sA = smA.Update(200, true, true, isCursorAtBottomEdge: true, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.FullscreenHidden, sA.State);

        // Leave edge -> dwell timer resets
        smA.Update(220, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.False(smA.HasPendingTransition);

        // Re-enter edge and dwell >= 135ms -> reveals
        smA.Update(300, true, true, isCursorAtBottomEdge: true, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        sA = smA.Update(435, true, true, isCursorAtBottomEdge: true, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, sA.State);
        AssertEx.True(sA.StateChanged);

        // Cursor moves into Dock -> remains revealed indefinitely
        sA = smA.Update(1200, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: true, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, sA.State);

        // Cursor leaves Dock, but a menu/popup is open -> must NOT hide even after > 350ms
        smA.Update(1300, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: true);
        sA = smA.Update(2000, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: true);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, sA.State);

        // Overlay closes while cursor is outside Dock -> stays visible before 350ms, hides at >= 350ms
        sA = smA.Update(2100, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, sA.State);
        sA = smA.Update(2449, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, sA.State);
        sA = smA.Update(2450, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.FullscreenHidden, sA.State);
        AssertEx.True(sA.StateChanged);

        // If RevealDockOnBottomEdge is disabled, sustained dwell never reveals
        smA.Update(3000, true, revealOnBottomEdgeEnabled: false, isCursorAtBottomEdge: true, false, false);
        sA = smA.Update(3500, true, revealOnBottomEdgeEnabled: false, isCursorAtBottomEdge: true, false, false);
        AssertEx.Equal(DockEdgeRevealVisualState.FullscreenHidden, sA.State);

        // Fullscreen exits -> returns to Normal
        sA = smA.Update(3600, isFullscreenHiddenActive: false, revealOnBottomEdgeEnabled: true, false, false, false);
        AssertEx.Equal(DockEdgeRevealVisualState.Normal, sA.State);
        AssertEx.True(sA.StateChanged);
    }

    [TestFact]
    public void DockV030Settings_PersistSanitizeAndFallbackCleanly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            var cfg = svc.LoadOrCreate(FirstRunInitializer.CreateDefaultConfig);

            AssertEx.Equal(DockMultiMonitorModes.PrimaryOnly, cfg.Dock.MultiMonitorMode);
            AssertEx.Near(1.00, cfg.Dock.DockScale);
            AssertEx.True(cfg.Dock.RevealDockOnBottomEdge);

            cfg.Dock.MultiMonitorMode = DockMultiMonitorModes.AllMonitors;
            cfg.Dock.DockScale = 1.24;
            cfg.Dock.RevealDockOnBottomEdge = false;
            svc.Save(cfg);

            var reloaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(DockMultiMonitorModes.AllMonitors, reloaded.Dock.MultiMonitorMode);
            AssertEx.Near(1.24, reloaded.Dock.DockScale);
            AssertEx.False(reloaded.Dock.RevealDockOnBottomEdge);

            // Invalid/out-of-range values sanitize cleanly
            File.WriteAllText(
                svc.ConfigFilePath,
                """{ "schemaVersion": 2, "showDock": true, "dock": { "multiMonitorMode": "UnknownMode", "dockScale": 3.5 } }""");
            var sanitized = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(DockMultiMonitorModes.PrimaryOnly, sanitized.Dock.MultiMonitorMode);
            AssertEx.Near(1.30, sanitized.Dock.DockScale);
            AssertEx.True(sanitized.Dock.RevealDockOnBottomEdge);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void PopupDismissEvaluator_DismissesOnExternalClicksAndExcludesPopupTriggerAndConfirmModal()
    {
        // Primary monitor power popup card + Dock clock trigger button
        var powerCard = new PhysicalRect(1600, 760, 1780, 960);
        var clockTrigger = new PhysicalRect(1660, 976, 1750, 1024);

        // Clicking empty desktop or another window dismisses immediately
        AssertEx.True(PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
            isPopupOpen: true, isSuppressedByModalDialog: false,
            clickScreenX: 500, clickScreenY: 400,
            popupBoundsPx: powerCard, triggerBoundsPx: clockTrigger));

        // Clicking inside the power popup card must NOT dismiss on mouse-down
        AssertEx.False(PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
            isPopupOpen: true, isSuppressedByModalDialog: false,
            clickScreenX: 1680, clickScreenY: 840,
            popupBoundsPx: powerCard, triggerBoundsPx: clockTrigger));

        // Clicking on the Dock clock trigger button must NOT dismiss on mouse-down (lets toggle click close cleanly)
        AssertEx.False(PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
            isPopupOpen: true, isSuppressedByModalDialog: false,
            clickScreenX: 1700, clickScreenY: 1000,
            popupBoundsPx: powerCard, triggerBoundsPx: clockTrigger));

        // While restart/shutdown confirmation modal is open, external clicks must be suppressed
        AssertEx.False(PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
            isPopupOpen: true, isSuppressedByModalDialog: true,
            clickScreenX: 500, clickScreenY: 400,
            popupBoundsPx: powerCard, triggerBoundsPx: clockTrigger));

        // Closed popup never triggers dismiss
        AssertEx.False(PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
            isPopupOpen: false, isSuppressedByModalDialog: false,
            clickScreenX: 500, clickScreenY: 400,
            popupBoundsPx: powerCard, triggerBoundsPx: clockTrigger));

        // Secondary monitor with negative coordinates (WindowListPopup without trigger exclusion)
        var secondaryListPopup = new PhysicalRect(-1200, 780, -900, 940);
        AssertEx.False(PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
            isPopupOpen: true, isSuppressedByModalDialog: false,
            clickScreenX: -1050, clickScreenY: 850,
            popupBoundsPx: secondaryListPopup));
        AssertEx.True(PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
            isPopupOpen: true, isSuppressedByModalDialog: false,
            clickScreenX: -1500, clickScreenY: 500,
            popupBoundsPx: secondaryListPopup));
        AssertEx.True(PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
            isPopupOpen: true, isSuppressedByModalDialog: false,
            clickScreenX: 900, clickScreenY: 500,
            popupBoundsPx: secondaryListPopup));
    }

    [TestFact]
    public void FourEdgeDockPlacementAndOffsets_AlignEdgesApplyOffsetsAndClampWithinScreenBounds()
    {
        var primary = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY1",
            Handle: 1001,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 1920, 1080),
            WorkingAreaPx: new PhysicalRect(0, 0, 1920, 1040),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        // Bottom: centered horizontally, anchored to working area bottom
        var bottom = DockPositionCalculator.CalculatePlacement(primary, 600, 100, autoHideSystemTaskbar: false, DockEdge.Bottom, 0, 0);
        AssertEx.Equal(660, bottom.PhysicalLeft); // (1920 - 600) / 2
        AssertEx.Equal(940, bottom.PhysicalTop);  // 1040 - 100

        // Bottom with pixel offsets (+120 X, -40 Y floats higher & right)
        var bottomOffset = DockPositionCalculator.CalculatePlacement(primary, 600, 100, autoHideSystemTaskbar: false, DockEdge.Bottom, 120, -40);
        AssertEx.Equal(780, bottomOffset.PhysicalLeft);
        AssertEx.Equal(900, bottomOffset.PhysicalTop);

        // Bottom with extreme positive Y (+500) must clamp to bottom edge and NEVER push Dock off-screen
        var bottomClamped = DockPositionCalculator.CalculatePlacement(primary, 600, 100, autoHideSystemTaskbar: false, DockEdge.Bottom, 9999, 9999);
        AssertEx.Equal(1160, bottomClamped.PhysicalLeft); // 660 + 500 = 1160 (<= 1320)
        AssertEx.Equal(940, bottomClamped.PhysicalTop);   // clamped to 1040 - 100

        // Top: centered horizontally, anchored to top edge; negative Y clamps to top edge (0)
        var top = DockPositionCalculator.CalculatePlacement(primary, 600, 100, autoHideSystemTaskbar: false, DockEdge.Top, -80, 24);
        AssertEx.Equal(580, top.PhysicalLeft);
        AssertEx.Equal(24, top.PhysicalTop);

        var topClamped = DockPositionCalculator.CalculatePlacement(primary, 600, 100, autoHideSystemTaskbar: false, DockEdge.Top, 0, -250);
        AssertEx.Equal(0, topClamped.PhysicalTop);

        // Left: anchored to left edge, centered vertically; negative X clamps to left edge
        var left = DockPositionCalculator.CalculatePlacement(primary, 100, 500, autoHideSystemTaskbar: false, DockEdge.Left, 18, -60);
        AssertEx.Equal(18, left.PhysicalLeft);
        AssertEx.Equal(210, left.PhysicalTop); // (1040 - 500)/2 = 270; 270 - 60 = 210

        var leftClamped = DockPositionCalculator.CalculatePlacement(primary, 100, 500, autoHideSystemTaskbar: false, DockEdge.Left, -400, -500);
        AssertEx.Equal(0, leftClamped.PhysicalLeft);
        AssertEx.Equal(0, leftClamped.PhysicalTop);

        // Right: anchored to right edge, centered vertically; positive X clamps to right edge
        var right = DockPositionCalculator.CalculatePlacement(primary, 100, 500, autoHideSystemTaskbar: false, DockEdge.Right, -20, 50);
        AssertEx.Equal(1800, right.PhysicalLeft); // 1920 - 100 - 20
        AssertEx.Equal(320, right.PhysicalTop);   // 270 + 50

        var rightClamped = DockPositionCalculator.CalculatePlacement(primary, 100, 500, autoHideSystemTaskbar: false, DockEdge.Right, 500, 500);
        AssertEx.Equal(1820, rightClamped.PhysicalLeft); // 1920 - 100
        AssertEx.Equal(540, rightClamped.PhysicalTop);   // 1040 - 500

        // Negative-coordinate secondary monitor with 150% DPI on Right edge
        var negMonitor = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY2",
            Handle: 2002,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(-2560, 0, 0, 1440),
            WorkingAreaPx: new PhysicalRect(-2560, 0, 0, 1380),
            DpiScaleX: 1.5,
            DpiScaleY: 1.5);

        var negLeft = DockPositionCalculator.CalculatePlacement(negMonitor, 100, 400, autoHideSystemTaskbar: false, DockEdge.Left, -500, 0);
        AssertEx.Equal(-2560, negLeft.PhysicalLeft);
        AssertEx.Equal(150, negLeft.PhysicalWidth);
        AssertEx.Equal(600, negLeft.PhysicalHeight);
        AssertEx.Equal(390, negLeft.PhysicalTop); // (1380 - 600) / 2
    }

    [TestFact]
    public void FourEdgeHotzoneAndPopupPlacement_AdaptToAllScreenEdges()
    {
        var mon = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY1",
            Handle: 1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 1920, 1080),
            WorkingAreaPx: new PhysicalRect(0, 0, 1920, 1040),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        // Edge hotzone tests for all 4 edges
        AssertEx.True(DockPositionCalculator.IsPointAtMonitorEdge(mon, 960, 1079, DockEdge.Bottom, 2));
        AssertEx.False(DockPositionCalculator.IsPointAtMonitorEdge(mon, 960, 0, DockEdge.Bottom, 2));

        AssertEx.True(DockPositionCalculator.IsPointAtMonitorEdge(mon, 960, 0, DockEdge.Top, 2));
        AssertEx.True(DockPositionCalculator.IsPointAtMonitorEdge(mon, 960, 2, DockEdge.Top, 2));
        AssertEx.False(DockPositionCalculator.IsPointAtMonitorEdge(mon, 960, 3, DockEdge.Top, 2));

        AssertEx.True(DockPositionCalculator.IsPointAtMonitorEdge(mon, 0, 500, DockEdge.Left, 2));
        AssertEx.True(DockPositionCalculator.IsPointAtMonitorEdge(mon, 2, 500, DockEdge.Left, 2));
        AssertEx.False(DockPositionCalculator.IsPointAtMonitorEdge(mon, 3, 500, DockEdge.Left, 2));

        AssertEx.True(DockPositionCalculator.IsPointAtMonitorEdge(mon, 1919, 500, DockEdge.Right, 2));
        AssertEx.True(DockPositionCalculator.IsPointAtMonitorEdge(mon, 1917, 500, DockEdge.Right, 2));
        AssertEx.False(DockPositionCalculator.IsPointAtMonitorEdge(mon, 1916, 500, DockEdge.Right, 2));

        // Popup inward expansion for all 4 edges
        var anchor = new PhysicalRect(500, 500, 560, 560);
        var (bLeft, bTop) = DockPositionCalculator.ClampPopupForDockEdge(mon, anchor, DockEdge.Bottom, 200, 120, marginPx: 8, gapPx: 10);
        AssertEx.Equal(430, bLeft); // center 530 - 100
        AssertEx.Equal(370, bTop);  // 500 - 120 - 10 (upward)

        var (tLeft, tTop) = DockPositionCalculator.ClampPopupForDockEdge(mon, anchor, DockEdge.Top, 200, 120, marginPx: 8, gapPx: 10);
        AssertEx.Equal(430, tLeft);
        AssertEx.Equal(570, tTop);  // 560 + 10 (downward)

        var (lLeft, lTop) = DockPositionCalculator.ClampPopupForDockEdge(mon, anchor, DockEdge.Left, 200, 120, marginPx: 8, gapPx: 10);
        AssertEx.Equal(570, lLeft); // 560 + 10 (rightward)
        AssertEx.Equal(470, lTop);  // center 530 - 60

        var (rLeft, rTop) = DockPositionCalculator.ClampPopupForDockEdge(mon, anchor, DockEdge.Right, 200, 120, marginPx: 8, gapPx: 10);
        AssertEx.Equal(290, rLeft); // 500 - 200 - 10 (leftward)
        AssertEx.Equal(470, rTop);
    }

    [TestFact]
    public void VerticalAndHorizontalMagnificationVectors_AndRootBufferMarginsMatchDockEdge()
    {
        // Bottom -> upward (0, -1), origin (0.5, 1.0)
        var vBottom = DockMagnificationCalculator.GetMagnificationVector(DockEdge.Bottom);
        AssertEx.False(vBottom.IsVertical);
        AssertEx.Near(0.5, vBottom.OriginX);
        AssertEx.Near(1.0, vBottom.OriginY);
        AssertEx.Near(0.0, vBottom.LiftDirX);
        AssertEx.Near(-1.0, vBottom.LiftDirY);

        // Top -> downward (0, +1), origin (0.5, 0.0)
        var vTop = DockMagnificationCalculator.GetMagnificationVector(DockEdge.Top);
        AssertEx.False(vTop.IsVertical);
        AssertEx.Near(0.5, vTop.OriginX);
        AssertEx.Near(0.0, vTop.OriginY);
        AssertEx.Near(0.0, vTop.LiftDirX);
        AssertEx.Near(1.0, vTop.LiftDirY);

        // Left -> rightward (+1, 0), origin (0.0, 0.5)
        var vLeft = DockMagnificationCalculator.GetMagnificationVector(DockEdge.Left);
        AssertEx.True(vLeft.IsVertical);
        AssertEx.Near(0.0, vLeft.OriginX);
        AssertEx.Near(0.5, vLeft.OriginY);
        AssertEx.Near(1.0, vLeft.LiftDirX);
        AssertEx.Near(0.0, vLeft.LiftDirY);

        // Right -> leftward (-1, 0), origin (1.0, 0.5)
        var vRight = DockMagnificationCalculator.GetMagnificationVector(DockEdge.Right);
        AssertEx.True(vRight.IsVertical);
        AssertEx.Near(1.0, vRight.OriginX);
        AssertEx.Near(0.5, vRight.OriginY);
        AssertEx.Near(-1.0, vRight.LiftDirX);
        AssertEx.Near(0.0, vRight.LiftDirY);

        // Lift offset vectors at scale=1.5, lift=14px => magnitude 7.0 along inward normal
        var (lx, ly) = DockMagnificationCalculator.ComputeLiftOffset(DockEdge.Left, 1.5, 14.0);
        AssertEx.Near(7.0, lx);
        AssertEx.Near(0.0, ly);

        var (rx, ry) = DockMagnificationCalculator.ComputeLiftOffset(DockEdge.Right, 1.5, 14.0);
        AssertEx.Near(-7.0, rx);
        AssertEx.Near(0.0, ry);

        var (tx, ty) = DockMagnificationCalculator.ComputeLiftOffset(DockEdge.Top, 1.5, 14.0);
        AssertEx.Near(0.0, tx);
        AssertEx.Near(7.0, ty);

        var (bx, by) = DockMagnificationCalculator.ComputeLiftOffset(DockEdge.Bottom, 1.5, 14.0);
        AssertEx.Near(0.0, bx);
        AssertEx.Near(-7.0, by);

        // Vertical axis cosine wave scales (Y coordinates)
        var yCenters = new double[] { 40, 100, 160, 220 };
        var vScales = DockMagnificationCalculator.ComputeScales(mouseX: 100, iconCentersX: yCenters, enabled: true, maxScale: 1.5, radius: 120);
        AssertEx.Near(1.5, vScales[1]);
        AssertEx.Near(vScales[0], vScales[2]);
        AssertEx.Near(1.0, vScales[3]);

        // Root headroom margins place magnification buffer on the inward side
        var metrics = DockLayoutMetrics.Calculate(dockScale: 1.0, maxMagnificationScale: 1.5, enableMagnification: true);
        AssertEx.Near(metrics.TopBufferHeight, metrics.GetRootBufferMargins(DockEdge.Bottom).Top);
        AssertEx.Near(metrics.TopBufferHeight, metrics.GetRootBufferMargins(DockEdge.Top).Bottom);
        AssertEx.Near(metrics.TopBufferHeight, metrics.GetRootBufferMargins(DockEdge.Left).Right);
        AssertEx.Near(metrics.TopBufferHeight, metrics.GetRootBufferMargins(DockEdge.Right).Left);

        // Compact date format for narrow vertical Dock
        AssertEx.Equal("11/30", DockClockFormatter.FormatCompactDate(new DateTime(2026, 11, 30, 17, 25, 0)));
    }

    [TestFact]
    public void DockV030EdgeLayerAndNativeIconPersistence_RoundTripAndSanitizeCleanly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            var cfg = svc.LoadOrCreate(FirstRunInitializer.CreateDefaultConfig);

            // Defaults
            AssertEx.Equal(DockEdge.Bottom, cfg.Dock.DockEdge);
            AssertEx.Equal(0, cfg.Dock.DockOffsetX);
            AssertEx.Equal(0, cfg.Dock.DockOffsetY);
            AssertEx.Equal(DockLayerMode.AlwaysOnTop, cfg.Dock.LayerMode);
            AssertEx.False(cfg.HideNativeDesktopIcons);

            // Persist modified v0.3.0 fields
            cfg.HideNativeDesktopIcons = true;
            cfg.Dock.DockEdge = DockEdge.Left;
            cfg.Dock.DockOffsetX = 32;
            cfg.Dock.DockOffsetY = -140;
            cfg.Dock.LayerMode = DockLayerMode.DesktopOnly;
            svc.Save(cfg);

            var reloaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.True(reloaded.HideNativeDesktopIcons);
            AssertEx.Equal(DockEdge.Left, reloaded.Dock.DockEdge);
            AssertEx.Equal(32, reloaded.Dock.DockOffsetX);
            AssertEx.Equal(-140, reloaded.Dock.DockOffsetY);
            AssertEx.Equal(DockLayerMode.DesktopOnly, reloaded.Dock.LayerMode);

            // Out-of-range offsets clamp to [-500, 500] and legacy config without new fields defaults cleanly
            File.WriteAllText(
                svc.ConfigFilePath,
                """{ "schemaVersion": 2, "showDock": true, "dock": { "dockEdge": "right", "dockOffsetX": 999, "dockOffsetY": -999, "layerMode": "desktopOnly" } }""");
            var clamped = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.False(clamped.HideNativeDesktopIcons);
            AssertEx.Equal(DockEdge.Right, clamped.Dock.DockEdge);
            AssertEx.Equal(500, clamped.Dock.DockOffsetX);
            AssertEx.Equal(-500, clamped.Dock.DockOffsetY);
            AssertEx.Equal(DockLayerMode.DesktopOnly, clamped.Dock.LayerMode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class FakeNativeDesktopIconService : INativeDesktopIconService
    {
        private int _readyAfterChecks;
        private int _checks;

        public FakeNativeDesktopIconService(int readyAfterChecks)
        {
            _readyAfterChecks = readyAfterChecks;
        }

        public bool IconsVisible { get; private set; } = true;
        public int ReadinessChecks => _checks;

        public bool IsDesktopShellReady()
        {
            _checks++;
            return _checks >= _readyAfterChecks;
        }

        public bool AreIconsVisible() => IconsVisible;

        public bool SetIconsVisible(bool visible)
        {
            if (_checks < _readyAfterChecks)
                return true;
            IconsVisible = visible;
            return IconsVisible;
        }

        public bool ToggleIcons() => SetIconsVisible(!IconsVisible);
    }

    [TestFact]
    public async Task NativeIconRestoreCoordinator_RetriesUntilDesktopShellReadyAndRespectsCancellation()
    {
        // Case 1: Shell already ready -> hides immediately on first attempt
        var readySvc = new FakeNativeDesktopIconService(readyAfterChecks: 1);
        AssertEx.True(NativeIconRestoreCoordinator.TryHideImmediately(readySvc));
        AssertEx.False(readySvc.IconsVisible);

        // Case 2: Shell becomes ready on 3rd poll (simulating Explorer boot startup delay)
        var delayedSvc = new FakeNativeDesktopIconService(readyAfterChecks: 3);
        var shouldHide = true;
        var hidden = await NativeIconRestoreCoordinator.EnsureHiddenWithRetryAsync(
            delayedSvc,
            () => shouldHide,
            retryIntervalMs: 15,
            maxWaitMs: 1500);
        AssertEx.True(hidden);
        AssertEx.False(delayedSvc.IconsVisible);
        AssertEx.True(delayedSvc.ReadinessChecks >= 3);

        // Case 3: User toggles preference off (or exits) before shell becomes ready -> stops cleanly
        var neverReadySvc = new FakeNativeDesktopIconService(readyAfterChecks: 999);
        using var cts = new CancellationTokenSource(50);
        var cancelledResult = await NativeIconRestoreCoordinator.EnsureHiddenWithRetryAsync(
            neverReadySvc,
            () => true,
            retryIntervalMs: 15,
            maxWaitMs: 2000,
            cancellationToken: cts.Token);
        AssertEx.False(cancelledResult);
        AssertEx.True(neverReadySvc.IconsVisible);
    }

    [TestFact]
    public void DwmThumbnailLayoutCalculator_PreservesAspectRatioCentersAndClipsToScrollViewport()
    {
        var container = new PhysicalRect(100, 50, 270, 150); // 170 x 100

        // 16:9 landscape source -> fits width 170, height 96, vertically centered (+2)
        var landscape = DwmThumbnailLayoutCalculator.CalculateFittedRect(1920, 1080, container);
        AssertEx.True(landscape.IsVisible);
        AssertEx.False(landscape.HasSourceCrop);
        AssertEx.Equal(170, landscape.DestinationRect.Width);
        AssertEx.Equal(96, landscape.DestinationRect.Height);
        AssertEx.Equal(100, landscape.DestinationRect.Left);
        AssertEx.Equal(52, landscape.DestinationRect.Top);

        // Portrait source (600x1000) -> fits height 100, width 60, horizontally centered (+55)
        var portrait = DwmThumbnailLayoutCalculator.CalculateFittedRect(600, 1000, container);
        AssertEx.True(portrait.IsVisible);
        AssertEx.False(portrait.HasSourceCrop);
        AssertEx.Equal(60, portrait.DestinationRect.Width);
        AssertEx.Equal(100, portrait.DestinationRect.Height);
        AssertEx.Equal(155, portrait.DestinationRect.Left);
        AssertEx.Equal(50, portrait.DestinationRect.Top);

        // Ultra-wide source (3440x1440) -> fits width 170, height 71, vertically centered (+14)
        var ultrawide = DwmThumbnailLayoutCalculator.CalculateFittedRect(3440, 1440, container);
        AssertEx.True(ultrawide.IsVisible);
        AssertEx.Equal(170, ultrawide.DestinationRect.Width);
        AssertEx.Equal(71, ultrawide.DestinationRect.Height);
        AssertEx.Equal(64, ultrawide.DestinationRect.Top);

        // Invalid dimensions return Hidden
        AssertEx.False(DwmThumbnailLayoutCalculator.CalculateFittedRect(0, 1080, container).IsVisible);
        AssertEx.False(DwmThumbnailLayoutCalculator.CalculateFittedRect(1920, 0, container).IsVisible);
        AssertEx.False(DwmThumbnailLayoutCalculator.CalculateFittedRect(1920, 1080, new PhysicalRect(10, 10, 10, 100)).IsVisible);

        // Fully inside viewport -> no source crop
        var wideViewport = new PhysicalRect(0, 0, 800, 300);
        var unclipped = DwmThumbnailLayoutCalculator.CalculateFittedRect(1600, 1000, container, wideViewport);
        AssertEx.True(unclipped.IsVisible);
        AssertEx.False(unclipped.HasSourceCrop);
        AssertEx.Equal(160, unclipped.DestinationRect.Width);
        AssertEx.Equal(100, unclipped.DestinationRect.Height);

        // Completely outside scroll viewport -> Hidden
        var offRightViewport = new PhysicalRect(300, 0, 800, 300);
        AssertEx.False(DwmThumbnailLayoutCalculator.CalculateFittedRect(1600, 1000, container, offRightViewport).IsVisible);

        // Partially clipped on the left (fitted rect is 105..265, viewport starts at 185 -> right half visible)
        var leftClippedViewport = new PhysicalRect(185, 0, 800, 300);
        var leftClipped = DwmThumbnailLayoutCalculator.CalculateFittedRect(1600, 1000, container, leftClippedViewport);
        AssertEx.True(leftClipped.IsVisible);
        AssertEx.True(leftClipped.HasSourceCrop);
        AssertEx.Equal(185, leftClipped.DestinationRect.Left);
        AssertEx.Equal(265, leftClipped.DestinationRect.Right);
        AssertEx.Equal(800, leftClipped.SourceRect.Left);
        AssertEx.Equal(1600, leftClipped.SourceRect.Right);

        // Partially clipped on the right (fitted rect is 105..265, viewport ends at 185 -> left half visible)
        var rightClippedViewport = new PhysicalRect(0, 0, 185, 300);
        var rightClipped = DwmThumbnailLayoutCalculator.CalculateFittedRect(1600, 1000, container, rightClippedViewport);
        AssertEx.True(rightClipped.IsVisible);
        AssertEx.True(rightClipped.HasSourceCrop);
        AssertEx.Equal(105, rightClipped.DestinationRect.Left);
        AssertEx.Equal(185, rightClipped.DestinationRect.Right);
        AssertEx.Equal(0, rightClipped.SourceRect.Left);
        AssertEx.Equal(800, rightClipped.SourceRect.Right);
    }

    [TestFact]
    public void WindowThumbnailPreviewConfig_DefaultsToTruePersistsAndFallsBackOnLegacyJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            var cfg = svc.LoadOrCreate(FirstRunInitializer.CreateDefaultConfig);
            AssertEx.True(cfg.Dock.EnableWindowThumbnailPreview, "EnableWindowThumbnailPreview must default to true.");

            cfg.Dock.EnableWindowThumbnailPreview = false;
            svc.Save(cfg);

            var reloaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.False(reloaded.Dock.EnableWindowThumbnailPreview, "Persisted false value must reload cleanly.");

            // Legacy JSON without enableWindowThumbnailPreview falls back to true
            File.WriteAllText(
                svc.ConfigFilePath,
                """{ "schemaVersion": 2, "showDock": true, "dock": { "enableMagnification": true } }""");
            var legacy = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.True(legacy.Dock.EnableWindowThumbnailPreview, "Legacy JSON missing field must default to true.");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void DockConstrainedLayout_EnforcesVerticalFloatingMarginsAndKeepsToolsAndClockOnScreenAcrossAllFourEdges()
    {
        // 1. Crowded Left/Right vertical Dock on 1920x1080@100% (workAreaH = 1040) and 1920x1080@150% (workAreaH = 693)
        foreach (var edge in new[] { DockEdge.Left, DockEdge.Right })
        {
            var dense1080 = DockLayoutMetrics.CalculateConstrained(
                requestedDockScale: 1.0,
                requestedMaxMagnificationScale: 1.50,
                enableMagnification: true,
                baseMagnificationRadius: 130.0,
                dockEdge: edge,
                workAreaDipWidth: 1920,
                workAreaDipHeight: 1040,
                pinnedCount: 10,
                runningCount: 6,
                showClock: true);

            AssertEx.True(dense1080.WasConstrained, $"{edge} Dock with 16 icons must activate floating length constraint.");
            AssertEx.True(dense1080.AxisSafetyMarginDip >= 36.0, "Vertical Dock must preserve generous top & bottom floating safety margins.");
            AssertEx.True(dense1080.MaxAllowedPillLengthDip <= 1040 - 2 * dense1080.AxisSafetyMarginDip);
            AssertEx.True(dense1080.EstimatedPillLengthDip <= dense1080.MaxAllowedPillLengthDip,
                $"{edge} pill height ({dense1080.EstimatedPillLengthDip}) must stay within floating budget ({dense1080.MaxAllowedPillLengthDip}) so Clock stays visible.");
            AssertEx.True(dense1080.EffectiveScale < 1.0, "Dense vertical Dock should adapt scale smoothly.");
            AssertEx.True(dense1080.EffectiveMaxMagnificationScale <= 1.35, "Constrained vertical Dock should cap magnification smoothly.");

            var denseHiDpi = DockLayoutMetrics.CalculateConstrained(
                requestedDockScale: 1.0,
                requestedMaxMagnificationScale: 1.42,
                enableMagnification: true,
                baseMagnificationRadius: 130.0,
                dockEdge: edge,
                workAreaDipWidth: 1280,
                workAreaDipHeight: 693,
                pinnedCount: 8,
                runningCount: 6,
                showClock: true);

            AssertEx.True(denseHiDpi.WasConstrained);
            AssertEx.True(denseHiDpi.AxisSafetyMarginDip >= 36.0);
            AssertEx.True(denseHiDpi.EstimatedPillLengthDip <= denseHiDpi.MaxAllowedPillLengthDip,
                $"HiDPI {edge} pill height ({denseHiDpi.EstimatedPillLengthDip}) must stay within floating budget ({denseHiDpi.MaxAllowedPillLengthDip}).");
        }

        // 2. Crowded Top/Bottom horizontal Dock on narrow 1280px screen keeps QuickTools & Clock on-screen
        foreach (var edge in new[] { DockEdge.Top, DockEdge.Bottom })
        {
            var denseHorizontal = DockLayoutMetrics.CalculateConstrained(
                requestedDockScale: 1.10,
                requestedMaxMagnificationScale: 1.42,
                enableMagnification: true,
                baseMagnificationRadius: 130.0,
                dockEdge: edge,
                workAreaDipWidth: 1280,
                workAreaDipHeight: 680,
                pinnedCount: 12,
                runningCount: 10,
                showClock: true);

            AssertEx.True(denseHorizontal.WasConstrained, $"{edge} Dock with 22 icons on 1280px must compact to keep Clock on-screen.");
            AssertEx.True(denseHorizontal.EstimatedPillLengthDip <= denseHorizontal.MaxAllowedPillLengthDip,
                $"{edge} pill width ({denseHorizontal.EstimatedPillLengthDip}) must stay within budget ({denseHorizontal.MaxAllowedPillLengthDip}).");
        }

        // 3. Moderate item count remains unconstrained at exact user DockScale across all 4 edges
        foreach (var edge in new[] { DockEdge.Bottom, DockEdge.Top, DockEdge.Left, DockEdge.Right })
        {
            var moderate = DockLayoutMetrics.CalculateConstrained(
                requestedDockScale: 1.0,
                requestedMaxMagnificationScale: 1.42,
                enableMagnification: true,
                baseMagnificationRadius: 130.0,
                dockEdge: edge,
                workAreaDipWidth: 1920,
                workAreaDipHeight: 1040,
                pinnedCount: 4,
                runningCount: 2,
                showClock: true);

            AssertEx.False(moderate.WasConstrained, $"Moderate 6-icon Dock on {edge} should stay at full user scale.");
            AssertEx.Near(1.0, moderate.EffectiveScale);
            AssertEx.Near(1.42, moderate.EffectiveMaxMagnificationScale);
        }

        // 4. Vertical clock formatting splits 12-hour AM/PM cleanly onto 2 lines to prevent narrow column clipping
        var sampleTime = new DateTime(2026, 12, 4, 18, 45, 9);
        AssertEx.Equal("18:45", DockClockFormatter.FormatVerticalTime(sampleTime, use24Hour: true, showSeconds: false));
        AssertEx.Equal("18:45:09", DockClockFormatter.FormatVerticalTime(sampleTime, use24Hour: true, showSeconds: true));
        AssertEx.Equal("6:45\nPM", DockClockFormatter.FormatVerticalTime(sampleTime, use24Hour: false, showSeconds: false));
        AssertEx.Equal("6:45:09\nPM", DockClockFormatter.FormatVerticalTime(sampleTime, use24Hour: false, showSeconds: true));
    }
}
