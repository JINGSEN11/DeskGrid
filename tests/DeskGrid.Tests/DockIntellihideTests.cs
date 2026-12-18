using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;
using DeskGrid.Win32.Services;

namespace DeskGrid.Tests;

public sealed class DockIntellihideTests
{
    private const uint OwnPid = 1000;
    private const uint ExternalPid = 2000;

    private static readonly DisplayMonitorInfo PrimaryMonitor = new(
        DeviceName: @"\\.\DISPLAY1",
        Handle: 101,
        IsPrimary: true,
        BoundsPx: new PhysicalRect(0, 0, 1920, 1080),
        WorkingAreaPx: new PhysicalRect(0, 0, 1920, 1040),
        DpiScaleX: 1.0,
        DpiScaleY: 1.0);

    private static readonly DisplayMonitorInfo SecondaryRightMonitor = new(
        DeviceName: @"\\.\DISPLAY2",
        Handle: 202,
        IsPrimary: false,
        BoundsPx: new PhysicalRect(1920, 0, 3840, 1080),
        WorkingAreaPx: new PhysicalRect(1920, 0, 3840, 1040),
        DpiScaleX: 1.0,
        DpiScaleY: 1.0);

    // Centered bottom Dock pill on primary monitor (680..1240, 960..1026)
    private static readonly DockMonitorZone PrimaryBottomDockZone = new(
        MonitorHandle: PrimaryMonitor.Handle,
        MonitorBoundsPx: PrimaryMonitor.BoundsPx,
        DockBoundsPx: new PhysicalRect(680, 960, 1240, 1026));

    // Centered bottom Dock pill on secondary right monitor (2600..3160, 960..1026)
    private static readonly DockMonitorZone SecondaryBottomDockZone = new(
        MonitorHandle: SecondaryRightMonitor.Handle,
        MonitorBoundsPx: SecondaryRightMonitor.BoundsPx,
        DockBoundsPx: new PhysicalRect(2600, 960, 3160, 1026));

    private static IntellihideWindowCandidate MakeWindow(
        PhysicalRect bounds,
        nint handle = 5001,
        uint pid = ExternalPid,
        bool isVisible = true,
        bool isIconic = false,
        bool isCloaked = false,
        bool isToolWindow = false,
        bool isNoActivate = false,
        bool isAppWindow = false,
        bool isClickThroughLayered = false,
        bool hasCaption = true,
        bool hasThickFrame = true,
        string className = "Chrome_WidgetWin_1") =>
        new(
            Handle: handle,
            ProcessId: pid,
            IsVisible: isVisible,
            IsIconic: isIconic,
            IsCloaked: isCloaked,
            IsToolWindow: isToolWindow,
            IsNoActivate: isNoActivate,
            IsAppWindow: isAppWindow,
            IsClickThroughLayered: isClickThroughLayered,
            HasCaption: hasCaption,
            HasThickFrame: hasThickFrame,
            ClassName: className,
            VisibleBoundsPx: bounds);

    [TestFact]
    public void Intellihide_SplitScreenLeftRightAndQuarterSnap_TriggersAvoidance()
    {
        var zones = new[] { PrimaryBottomDockZone };

        // Left half Windows Snap (Win+Left): 0..960 x 0..1040 overlaps bottom Dock (680..1240, 960..1026)
        var leftSnapped = MakeWindow(new PhysicalRect(0, 0, 960, 1040), handle: 6001);
        var occludedLeft = DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [leftSnapped], OwnPid);
        AssertEx.True(occludedLeft.Contains(PrimaryMonitor.Handle), "Left half-screen snapped window must trigger Dock hide.");

        // Right half Windows Snap (Win+Right): 960..1920 x 0..1040 overlaps bottom Dock
        var rightSnapped = MakeWindow(new PhysicalRect(960, 0, 1920, 1040), handle: 6002);
        var occludedRight = DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [rightSnapped], OwnPid);
        AssertEx.True(occludedRight.Contains(PrimaryMonitor.Handle), "Right half-screen snapped window must trigger Dock hide.");

        // Bottom-left quarter snap: 0..960 x 520..1040 overlaps bottom Dock
        var bottomQuarter = MakeWindow(new PhysicalRect(0, 520, 960, 1040), handle: 6003);
        var occludedQuarter = DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [bottomQuarter], OwnPid);
        AssertEx.True(occludedQuarter.Contains(PrimaryMonitor.Handle), "Bottom quarter snapped window must trigger Dock hide.");

        // Top-left quarter snap: 0..960 x 0..520 does NOT reach bottom Dock
        var topQuarter = MakeWindow(new PhysicalRect(0, 0, 960, 520), handle: 6004);
        var occludedTopQuarter = DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [topQuarter], OwnPid);
        AssertEx.False(occludedTopQuarter.Contains(PrimaryMonitor.Handle), "Top quarter window above Dock must NOT hide Dock.");
    }

    [TestFact]
    public void Intellihide_MaximizedBorderlessAndD3DFullscreen_TriggerAvoidance()
    {
        var zones = new[] { PrimaryBottomDockZone };

        // Standard maximized window filling working area (0..1920 x 0..1040)
        var maximized = MakeWindow(new PhysicalRect(0, 0, 1920, 1040), handle: 7001);
        AssertEx.True(
            DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [maximized], OwnPid).Contains(PrimaryMonitor.Handle),
            "Maximized window must trigger Dock hide.");

        // Borderless fullscreen game/video (no caption, no thick frame, covers 0..1920 x 0..1080)
        var borderlessFullscreen = MakeWindow(
            new PhysicalRect(0, 0, 1920, 1080),
            handle: 7002,
            hasCaption: false,
            hasThickFrame: false);
        AssertEx.True(
            DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [borderlessFullscreen], OwnPid).Contains(PrimaryMonitor.Handle),
            "Borderless fullscreen window must trigger Dock hide.");

        // Exclusive D3D fullscreen reported by SHQueryUserNotificationState
        var occludedD3D = DockIntellihideEvaluator.EvaluateOccludedMonitors(
            zones,
            [],
            OwnPid,
            exclusiveD3DFullscreenMonitor: PrimaryMonitor.Handle);
        AssertEx.True(occludedD3D.Contains(PrimaryMonitor.Handle), "Exclusive D3D fullscreen must trigger Dock hide.");
    }

    [TestFact]
    public void Intellihide_NonOverlappingWindowAndInvalidUtilityWindows_DoNotHideDock()
    {
        var zones = new[] { PrimaryBottomDockZone };

        // Normal window above the visible Dock pill (bottom=950 < Dock top=960)
        var windowAboveDock = MakeWindow(new PhysicalRect(300, 100, 1500, 950), handle: 8001);
        AssertEx.False(
            DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [windowAboveDock], OwnPid).Contains(PrimaryMonitor.Handle),
            "Window that does not touch Dock pill must NOT hide Dock.");

        // Normal window dragged slightly into the Dock pill (bottom=961 > Dock top=960)
        var windowTouchingDock = MakeWindow(new PhysicalRect(300, 100, 1500, 961), handle: 8002);
        AssertEx.True(
            DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [windowTouchingDock], OwnPid).Contains(PrimaryMonitor.Handle),
            "Normal window dragged into Dock area must trigger Dock hide.");

        // Window to the left of Dock pill (right=680 == Dock left=680, zero overlap)
        var besideDock = MakeWindow(new PhysicalRect(100, 500, 680, 1020), handle: 8003);
        AssertEx.False(
            DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [besideDock], OwnPid).Contains(PrimaryMonitor.Handle),
            "Window merely touching Dock edge without overlapping must NOT hide Dock.");

        // Excluded invalid windows overlapping the Dock rect: invisible, minimized, cloaked, own-process,
        // shell/taskbar, tool window, small borderless IDE balloon/tooltip, and click-through layered overlay.
        var fullScreenRect = new PhysicalRect(0, 0, 1920, 1080);
        var invalidCandidates = new[]
        {
            MakeWindow(fullScreenRect, handle: 8101, isVisible: false),
            MakeWindow(fullScreenRect, handle: 8102, isIconic: true),
            MakeWindow(fullScreenRect, handle: 8103, isCloaked: true),
            MakeWindow(fullScreenRect, handle: 8104, pid: OwnPid),
            MakeWindow(fullScreenRect, handle: 8105, className: "Progman"),
            MakeWindow(fullScreenRect, handle: 8106, className: "WorkerW"),
            MakeWindow(fullScreenRect, handle: 8107, className: "Shell_TrayWnd"),
            MakeWindow(fullScreenRect, handle: 8108, className: "Shell_SecondaryTrayWnd"),
            MakeWindow(fullScreenRect, handle: 8109, isToolWindow: true),
            MakeWindow(fullScreenRect, handle: 8110, isNoActivate: true, isAppWindow: false),
            MakeWindow(fullScreenRect, handle: 8111, isClickThroughLayered: true),
            // Small borderless IDE bottom-left balloon/popup overlapping Dock region
            MakeWindow(new PhysicalRect(700, 950, 920, 1030), handle: 8112, hasCaption: false, hasThickFrame: false, className: "SunAwtWindow"),
            // Tiny tooltip window
            MakeWindow(new PhysicalRect(800, 970, 900, 1010), handle: 8113, className: "tooltips_class32")
        };

        var occludedByInvalid = DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, invalidCandidates, OwnPid);
        AssertEx.Equal(0, occludedByInvalid.Count, "Invisible, minimized, cloaked, own-process, shell, tool, and small borderless popup windows must never hide Dock.");

        // When IDEA main window is snapped AND a small IDE balloon appears above it, Dock MUST remain hidden.
        var ideaBalloon = MakeWindow(new PhysicalRect(20, 900, 240, 1020), handle: 8201, hasCaption: false, hasThickFrame: false, className: "SunAwtWindow");
        var ideaMainSnapped = MakeWindow(new PhysicalRect(0, 0, 960, 1040), handle: 8202, className: "SunAwtFrame");
        var occludedWithBalloon = DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [ideaBalloon, ideaMainSnapped], OwnPid);
        AssertEx.True(
            occludedWithBalloon.Contains(PrimaryMonitor.Handle),
            "IDE floating popup stealing focus must not prevent underlying snapped IDE window from keeping Dock hidden.");
    }

    [TestFact]
    public void Intellihide_MultiMonitorIsolation_WindowsOnOtherMonitorsDoNotInterfere()
    {
        var zones = new[] { PrimaryBottomDockZone, SecondaryBottomDockZone };

        // Maximized window ONLY on secondary monitor (1920..3840)
        var secondaryMax = MakeWindow(new PhysicalRect(1920, 0, 3840, 1040), handle: 9001);
        var occludedSecondaryOnly = DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [secondaryMax], OwnPid);
        AssertEx.False(occludedSecondaryOnly.Contains(PrimaryMonitor.Handle), "Window on Monitor 2 must NOT hide Monitor 1 Dock.");
        AssertEx.True(occludedSecondaryOnly.Contains(SecondaryRightMonitor.Handle), "Window on Monitor 2 must hide Monitor 2 Dock.");

        // Left-snapped window ONLY on primary monitor (0..960)
        var primarySnap = MakeWindow(new PhysicalRect(0, 0, 960, 1040), handle: 9002);
        var occludedPrimaryOnly = DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [primarySnap], OwnPid);
        AssertEx.True(occludedPrimaryOnly.Contains(PrimaryMonitor.Handle), "Snapped window on Monitor 1 must hide Monitor 1 Dock.");
        AssertEx.False(occludedPrimaryOnly.Contains(SecondaryRightMonitor.Handle), "Snapped window on Monitor 1 must NOT hide Monitor 2 Dock.");

        // Window on Monitor 2 that bleeds slightly across boundary into Monitor 1 (1880..2500) without reaching either Dock
        var boundaryWindow = MakeWindow(new PhysicalRect(1880, 100, 2500, 1040), handle: 9003);
        var occludedBoundary = DockIntellihideEvaluator.EvaluateOccludedMonitors(zones, [boundaryWindow], OwnPid);
        AssertEx.Equal(0, occludedBoundary.Count, "Cross-monitor window not overlapping either Dock must not hide either Dock.");

        // Verify CalculateDockPillBounds insets the transparent magnification headroom cleanly
        var metrics = DockLayoutMetrics.Calculate(dockScale: 1.0, maxMagnificationScale: 1.42, enableMagnification: true);
        var pill = DockPositionCalculator.CalculateDockPillBounds(
            PrimaryMonitor,
            metrics,
            windowDipWidth: 600,
            windowDipHeight: 120,
            autoHideSystemTaskbar: false,
            dockEdge: DockEdge.Bottom);
        AssertEx.True(pill.Top > 920, "Dock pill top must exclude transparent magnification headroom above the pill.");
        AssertEx.True(pill.Bottom < PrimaryMonitor.WorkingAreaPx.Bottom, "Dock pill bottom must exclude bottom drop-shadow margin.");
    }

    [TestFact]
    public void EdgeRevealAutoRetract_LeavesAfter250msAndCancelsOnReenterOrOverlay()
    {
        // Default hide debounce is 250ms
        AssertEx.Equal(250, DockEdgeRevealStateMachine.DefaultHideDelayMs);

        var dockPillRect = PrimaryBottomDockZone.DockBoundsPx; // (680, 960, 1240, 1026)

        // Buffered Dock hit area includes 10px margin around visible pill (670..1250, 950..1036)
        AssertEx.True(DockEdgeRevealStateMachine.IsCursorInsideDockArea(dockPillRect, 960, 990, bufferPx: 10));
        AssertEx.True(DockEdgeRevealStateMachine.IsCursorInsideDockArea(dockPillRect, 960, 950, bufferPx: 10), "10px top buffer should still count as inside Dock.");
        AssertEx.False(DockEdgeRevealStateMachine.IsCursorInsideDockArea(dockPillRect, 960, 949, bufferPx: 10), "11px outside top edge should count as outside Dock.");
        AssertEx.True(DockEdgeRevealStateMachine.IsCursorInsideDockArea(dockPillRect, 670, 990, bufferPx: 10));
        AssertEx.False(DockEdgeRevealStateMachine.IsCursorInsideDockArea(dockPillRect, 669, 990, bufferPx: 10));

        var sm = new DockEdgeRevealStateMachine();

        // 1. Intellihide activates -> Hidden
        var step = sm.Update(0, isFullscreenHiddenActive: true, revealOnBottomEdgeEnabled: true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.FullscreenHidden, step.State);

        // 2. Cursor touches bottom edge and dwells >= 135ms -> TemporarilyRevealed
        sm.Update(100, true, true, isCursorAtBottomEdge: true, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        step = sm.Update(235, true, true, isCursorAtBottomEdge: true, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, step.State);
        AssertEx.True(step.StateChanged);

        // 3. Cursor moves into Dock -> stays revealed
        step = sm.Update(400, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: true, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, step.State);
        AssertEx.False(sm.HasPendingTransition);

        // 4. Cursor leaves Dock -> starts 250ms debounce countdown
        step = sm.Update(500, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, step.State);
        AssertEx.True(sm.HasPendingTransition);

        // 5. At 680ms (180ms elapsed < 250ms), still visible; cursor re-enters Dock -> cancels hide timer!
        step = sm.Update(680, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: true, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, step.State);
        AssertEx.False(sm.HasPendingTransition, "Re-entering Dock during debounce must cancel pending retract.");

        // 6. Remains visible indefinitely while inside Dock
        step = sm.Update(1500, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: true, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, step.State);

        // 7. Cursor leaves Dock while a context/power/tray popup is open -> must NOT start retract
        step = sm.Update(1600, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: true);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, step.State);
        AssertEx.False(sm.HasPendingTransition);

        step = sm.Update(2500, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: true);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, step.State);

        // 8. Overlay closes while cursor remains outside Dock -> 250ms debounce starts and auto-retracts cleanly
        step = sm.Update(2600, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, step.State);
        AssertEx.True(sm.HasPendingTransition);

        step = sm.Update(2849, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, step.State);

        step = sm.Update(2850, true, true, isCursorAtBottomEdge: false, isCursorInsideDock: false, hasOpenInteractiveOverlay: false);
        AssertEx.Equal(DockEdgeRevealVisualState.FullscreenHidden, step.State);
        AssertEx.True(step.StateChanged, "Dock must automatically retract after 250ms leave debounce.");
        AssertEx.False(sm.HasPendingTransition);
    }

    [TestFact]
    public void AutoHideConfigJson_PreservesLegacyFieldNamesForBackwardsCompatibility()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridIntellihideConfig_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(
                svc.ConfigFilePath,
                """{ "schemaVersion": 2, "showDock": true, "dock": { "autoHideOnFullscreen": false, "revealDockOnBottomEdge": false } }""");

            var loaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.False(loaded.Dock.AutoHideOnFullscreen);
            AssertEx.False(loaded.Dock.RevealDockOnBottomEdge);

            loaded.Dock.AutoHideOnFullscreen = true;
            loaded.Dock.RevealDockOnBottomEdge = true;
            svc.Save(loaded);

            var rawJson = File.ReadAllText(svc.ConfigFilePath);
            AssertEx.True(rawJson.Contains("\"autoHideOnFullscreen\": true", StringComparison.Ordinal));
            AssertEx.True(rawJson.Contains("\"revealDockOnBottomEdge\": true", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void DockLayerMode_SkipsRedundantExStyleAndTopmostPromotion()
    {
        // Floating Dock extended style is idempotent once WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE is set and WS_EX_APPWINDOW cleared.
        var initialStyle = (nint)(NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_APPWINDOW);
        var computed = DesktopHostService.ComputeFloatingDockExStyle(initialStyle);
        AssertEx.True((computed & NativeMethods.WS_EX_TOOLWINDOW) != 0);
        AssertEx.True((computed & NativeMethods.WS_EX_NOACTIVATE) != 0);
        AssertEx.True((computed & NativeMethods.WS_EX_APPWINDOW) == 0);
        AssertEx.True((computed & NativeMethods.WS_EX_LAYERED) != 0);
        AssertEx.Equal(computed, DesktopHostService.ComputeFloatingDockExStyle(computed),
            "Recomputing floating dock ex-style on an already-configured HWND must be a no-op.");

        // Hidden windows must NEVER force HWND_TOPMOST promotion.
        AssertEx.False(DesktopHostService.ShouldPromoteDockToTopmost(
            isWindowVisible: false,
            isAlreadyTopmost: false,
            hadOwner: true,
            wasDesktopPinned: true,
            temporarilyTopmost: true));

        // Visible AlwaysOnTop Dock already topmost with no desktop owner skips redundant HWND_TOPMOST restacking.
        AssertEx.False(DesktopHostService.ShouldPromoteDockToTopmost(
            isWindowVisible: true,
            isAlreadyTopmost: true,
            hadOwner: false,
            wasDesktopPinned: false,
            temporarilyTopmost: false));

        // Visible Dock losing topmost, detaching desktop owner/DesktopOnly pin, or temporarily elevating over fullscreen still promotes.
        AssertEx.True(DesktopHostService.ShouldPromoteDockToTopmost(
            isWindowVisible: true,
            isAlreadyTopmost: false,
            hadOwner: false,
            wasDesktopPinned: false,
            temporarilyTopmost: false));
        AssertEx.True(DesktopHostService.ShouldPromoteDockToTopmost(
            isWindowVisible: true,
            isAlreadyTopmost: true,
            hadOwner: true,
            wasDesktopPinned: false,
            temporarilyTopmost: false));
        AssertEx.True(DesktopHostService.ShouldPromoteDockToTopmost(
            isWindowVisible: true,
            isAlreadyTopmost: true,
            hadOwner: false,
            wasDesktopPinned: true,
            temporarilyTopmost: false));
        AssertEx.True(DesktopHostService.ShouldPromoteDockToTopmost(
            isWindowVisible: true,
            isAlreadyTopmost: true,
            hadOwner: false,
            wasDesktopPinned: false,
            temporarilyTopmost: true));
    }

    [TestFact]
    public void DockSoftHide_TogglesClickThroughExStyleCleanlyAndCombinesWithTrayPeek()
    {
        var baseStyle = DesktopHostService.ComputeFloatingDockExStyle(NativeMethods.WS_EX_LAYERED);
        AssertEx.True((baseStyle & NativeMethods.WS_EX_TRANSPARENT) == 0);

        // Enabling click-through adds WS_EX_TRANSPARENT while preserving WS_EX_LAYERED/TOOLWINDOW/NOACTIVATE.
        var hiddenStyle = DesktopHostService.ComputeClickThroughExStyle(baseStyle, clickThrough: true);
        AssertEx.True((hiddenStyle & NativeMethods.WS_EX_TRANSPARENT) != 0);
        AssertEx.True((hiddenStyle & NativeMethods.WS_EX_LAYERED) != 0);
        AssertEx.True((hiddenStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0);
        AssertEx.True((hiddenStyle & NativeMethods.WS_EX_NOACTIVATE) != 0);
        AssertEx.Equal(hiddenStyle, DesktopHostService.ComputeClickThroughExStyle(hiddenStyle, clickThrough: true),
            "Re-enabling click-through on an already click-through HWND must be a no-op.");

        // Disabling click-through strips only WS_EX_TRANSPARENT and restores exact base style.
        var restoredStyle = DesktopHostService.ComputeClickThroughExStyle(hiddenStyle, clickThrough: false);
        AssertEx.Equal(baseStyle, restoredStyle);

        // Click-through stays active whenever EITHER Intellihide soft-hide OR tray-peek dodging is active.
        AssertEx.False(DesktopHostService.ShouldDockBeClickThrough(isIntellihideSoftHidden: false, isTrayPeekDodging: false));
        AssertEx.True(DesktopHostService.ShouldDockBeClickThrough(isIntellihideSoftHidden: true, isTrayPeekDodging: false));
        AssertEx.True(DesktopHostService.ShouldDockBeClickThrough(isIntellihideSoftHidden: false, isTrayPeekDodging: true));
        AssertEx.True(DesktopHostService.ShouldDockBeClickThrough(isIntellihideSoftHidden: true, isTrayPeekDodging: true));
    }
}
