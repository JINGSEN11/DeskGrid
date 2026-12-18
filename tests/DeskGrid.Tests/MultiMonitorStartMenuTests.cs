using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public sealed class MultiMonitorStartMenuTests
{
    [TestFact]
    public void StartMenuTaskbarMatcher_MatchesPrimaryAndMultipleSecondaryMonitorsByExactHMonitorEvenWhenHidden()
    {
        var primaryMonitor = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY1",
            Handle: 0x100E1,
            IsPrimary: true,
            BoundsPx: new PhysicalRect(0, 0, 2560, 1440),
            WorkingAreaPx: new PhysicalRect(0, 0, 2560, 1440),
            DpiScaleX: 1.25,
            DpiScaleY: 1.25);

        var leftSecondaryMonitor = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY2",
            Handle: 0x100F7,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(-2560, 0, 0, 1600),
            WorkingAreaPx: new PhysicalRect(-2560, 0, 0, 1600),
            DpiScaleX: 1.5,
            DpiScaleY: 1.5);

        var rightSecondaryMonitor = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY3",
            Handle: 0x10113,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(2560, 0, 4480, 1080),
            WorkingAreaPx: new PhysicalRect(2560, 0, 4480, 1080),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        var taskbars = new[]
        {
            new TaskbarWindowDescriptor(
                Hwnd: 0x1013E,
                IsPrimaryTaskbar: true,
                MonitorHandle: primaryMonitor.Handle,
                BoundsPx: new PhysicalRect(2500, 0, 2560, 1440),
                IsVisible: false),
            new TaskbarWindowDescriptor(
                Hwnd: 0x20116,
                IsPrimaryTaskbar: false,
                MonitorHandle: leftSecondaryMonitor.Handle,
                BoundsPx: new PhysicalRect(-72, 0, 0, 1600),
                IsVisible: false),
            new TaskbarWindowDescriptor(
                Hwnd: 0x30220,
                IsPrimaryTaskbar: false,
                MonitorHandle: rightSecondaryMonitor.Handle,
                BoundsPx: new PhysicalRect(2560, 1032, 4480, 1080),
                IsVisible: false)
        };

        var primaryMatch = StartMenuTaskbarMatcher.MatchTargetTaskbar(taskbars, primaryMonitor);
        AssertEx.True(primaryMatch.IsMatched);
        AssertEx.Equal(TaskbarMatchSource.ExactMonitorHandle, primaryMatch.Source);
        AssertEx.Equal((nint)0x1013E, primaryMatch.MatchedTaskbar!.Value.Hwnd);

        var leftMatch = StartMenuTaskbarMatcher.MatchTargetTaskbar(taskbars, leftSecondaryMonitor);
        AssertEx.True(leftMatch.IsMatched);
        AssertEx.Equal(TaskbarMatchSource.ExactMonitorHandle, leftMatch.Source);
        AssertEx.Equal((nint)0x20116, leftMatch.MatchedTaskbar!.Value.Hwnd);

        var rightMatch = StartMenuTaskbarMatcher.MatchTargetTaskbar(taskbars, rightSecondaryMonitor);
        AssertEx.True(rightMatch.IsMatched);
        AssertEx.Equal(TaskbarMatchSource.ExactMonitorHandle, rightMatch.Source);
        AssertEx.Equal((nint)0x30220, rightMatch.MatchedTaskbar!.Value.Hwnd);
    }

    [TestFact]
    public void StartMenuTaskbarMatcher_FallsBackToPhysicalBoundsOverlapWhenMonitorHandleUnavailable()
    {
        var secondaryWithoutHandle = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY2",
            Handle: 0,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(-1920, 0, 0, 1080),
            WorkingAreaPx: new PhysicalRect(-1920, 0, 0, 1080),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        var taskbars = new[]
        {
            new TaskbarWindowDescriptor(
                Hwnd: 0xA001,
                IsPrimaryTaskbar: true,
                MonitorHandle: 0x1001,
                BoundsPx: new PhysicalRect(0, 1032, 1920, 1080),
                IsVisible: false),
            new TaskbarWindowDescriptor(
                Hwnd: 0xA002,
                IsPrimaryTaskbar: false,
                MonitorHandle: 0x1002,
                BoundsPx: new PhysicalRect(-1920, 1032, 0, 1080),
                IsVisible: false)
        };

        var match = StartMenuTaskbarMatcher.MatchTargetTaskbar(taskbars, secondaryWithoutHandle);
        AssertEx.True(match.IsMatched);
        AssertEx.Equal(TaskbarMatchSource.MonitorBoundsOverlap, match.Source);
        AssertEx.Equal((nint)0xA002, match.MatchedTaskbar!.Value.Hwnd);
    }

    [TestFact]
    public void StartMenuTaskbarMatcher_ReturnsEmptyForSecondaryMonitorWhenSecondaryTaskbarDisabled()
    {
        var secondaryMonitor = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY2",
            Handle: 0x2002,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(-1920, 0, 0, 1080),
            WorkingAreaPx: new PhysicalRect(-1920, 0, 0, 1080),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        // Windows setting "Show my taskbar on all displays" is OFF: only Shell_TrayWnd exists.
        var taskbars = new[]
        {
            new TaskbarWindowDescriptor(
                Hwnd: 0xB001,
                IsPrimaryTaskbar: true,
                MonitorHandle: 0x1001,
                BoundsPx: new PhysicalRect(0, 1032, 1920, 1080),
                IsVisible: true)
        };

        var secondaryMatch = StartMenuTaskbarMatcher.MatchTargetTaskbar(taskbars, secondaryMonitor);
        AssertEx.False(secondaryMatch.IsMatched, "Secondary monitor must not erroneously bind to primary Shell_TrayWnd.");
        AssertEx.Equal(TaskbarMatchSource.None, secondaryMatch.Source);

        // Primary monitor with missing handle & empty bounds still falls back cleanly to Shell_TrayWnd.
        var primaryFallback = StartMenuTaskbarMatcher.MatchTargetTaskbar(
            taskbars,
            targetMonitorHandle: 0,
            targetMonitorBoundsPx: default,
            isTargetPrimaryMonitor: true);
        AssertEx.True(primaryFallback.IsMatched);
        AssertEx.Equal(TaskbarMatchSource.PrimaryFallback, primaryFallback.Source);
        AssertEx.Equal((nint)0xB001, primaryFallback.MatchedTaskbar!.Value.Hwnd);
    }

    [TestFact]
    public void StartMenuTaskbarMatcher_PrefersMatchingPrimaryFlagAndIgnoresZeroHandles()
    {
        var taskbars = new[]
        {
            new TaskbarWindowDescriptor(0, IsPrimaryTaskbar: true, MonitorHandle: 0x555, BoundsPx: new PhysicalRect(0, 1000, 1920, 1080), IsVisible: true),
            new TaskbarWindowDescriptor(0xC001, IsPrimaryTaskbar: true, MonitorHandle: 0x555, BoundsPx: new PhysicalRect(0, 1000, 1920, 1080), IsVisible: true),
            new TaskbarWindowDescriptor(0xC002, IsPrimaryTaskbar: false, MonitorHandle: 0x555, BoundsPx: new PhysicalRect(0, 1000, 1920, 1080), IsVisible: false)
        };

        var secondaryPreferred = StartMenuTaskbarMatcher.MatchTargetTaskbar(
            taskbars,
            targetMonitorHandle: 0x555,
            targetMonitorBoundsPx: new PhysicalRect(0, 0, 1920, 1080),
            isTargetPrimaryMonitor: false);
        AssertEx.True(secondaryPreferred.IsMatched);
        AssertEx.Equal((nint)0xC002, secondaryPreferred.MatchedTaskbar!.Value.Hwnd);

        var primaryPreferred = StartMenuTaskbarMatcher.MatchTargetTaskbar(
            taskbars,
            targetMonitorHandle: 0x555,
            targetMonitorBoundsPx: new PhysicalRect(0, 0, 1920, 1080),
            isTargetPrimaryMonitor: true);
        AssertEx.True(primaryPreferred.IsMatched);
        AssertEx.Equal((nint)0xC001, primaryPreferred.MatchedTaskbar!.Value.Hwnd);

        AssertEx.False(StartMenuTaskbarMatcher.MatchTargetTaskbar([], targetMonitorHandle: 0x555).IsMatched);
    }

    [TestFact]
    public void StartMenuTaskbarGuardCoordinator_HiddenTaskbar_GuardsOpenAndRunsAntiReboundOnDismiss()
    {
        var isTaskbarHidden = true;
        var watchStarts = 0;
        var watchStops = 0;
        var rehideCalls = 0;
        var restoreDockCalls = 0;
        var scheduled = new List<(int DelayMs, Action Callback)>();

        var guard = new StartMenuTaskbarGuardCoordinator(
            isTaskbarHiddenByApp: () => isTaskbarHidden,
            rehideVisibleTaskbars: () =>
            {
                rehideCalls++;
                return true;
            },
            restoreDocksTopmost: () => restoreDockCalls++,
            startWatch: () => watchStarts++,
            stopWatch: () => watchStops++,
            scheduleDelayed: (delayMs, cb) => scheduled.Add((delayMs, cb)));

        var t0 = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

        // 1. Trigger Start Menu in hidden-taskbar mode -> starts watch and schedules early silent re-hide checks
        AssertEx.True(guard.NotifyStartMenuTriggered(t0));
        AssertEx.True(guard.IsWatching);
        AssertEx.Equal(1, watchStarts);
        AssertEx.Equal(0, watchStops);
        AssertEx.Equal(2, scheduled.Count);
        AssertEx.Equal(150, scheduled[0].DelayMs);
        AssertEx.Equal(400, scheduled[1].DelayMs);
        AssertEx.Equal(0, restoreDockCalls, "Must not steal Dock topmost while Start Menu is opening.");

        // Execute early 150ms silent visibility check -> re-hides any woken taskbar without promoting Dock
        scheduled[0].Callback();
        AssertEx.Equal(1, rehideCalls);
        AssertEx.Equal(0, restoreDockCalls);

        // 2. Start Menu becomes foreground -> stays watching
        AssertEx.False(guard.HandleForegroundObservation(isStartMenuForeground: true, t0.AddMilliseconds(200)));
        AssertEx.True(guard.IsWatching);
        AssertEx.True(guard.HasObservedStartMenuForeground);
        AssertEx.Equal(2, rehideCalls);
        AssertEx.Equal(0, restoreDockCalls);

        // 3. Start Menu closes (foreground moves to desktop/app) -> stops watch immediately,
        //    runs immediate re-hide + Dock topmost restore, and schedules 150ms & 400ms anti-rebound passes
        scheduled.Clear();
        AssertEx.True(guard.HandleForegroundObservation(isStartMenuForeground: false, t0.AddMilliseconds(1800)));
        AssertEx.False(guard.IsWatching);
        AssertEx.Equal(1, watchStops);
        AssertEx.Equal(3, rehideCalls);
        AssertEx.Equal(1, restoreDockCalls);
        AssertEx.Equal(2, scheduled.Count);
        AssertEx.Equal(150, scheduled[0].DelayMs);
        AssertEx.Equal(400, scheduled[1].DelayMs);

        scheduled[0].Callback();
        AssertEx.Equal(4, rehideCalls);
        AssertEx.Equal(2, restoreDockCalls);

        // 4. If user turns "Show System Taskbar" ON before 400ms pass, 400ms callback must be a no-op
        isTaskbarHidden = false;
        guard.Cancel();
        scheduled[1].Callback();
        AssertEx.Equal(4, rehideCalls);
        AssertEx.Equal(2, restoreDockCalls);
    }

    [TestFact]
    public void StartMenuTaskbarGuardCoordinator_VisibleTaskbar_NeverWatchesOrHidesTaskbar()
    {
        var watchStarts = 0;
        var rehideCalls = 0;
        var restoreDockCalls = 0;
        var scheduledCount = 0;

        var guard = new StartMenuTaskbarGuardCoordinator(
            isTaskbarHiddenByApp: () => false,
            rehideVisibleTaskbars: () =>
            {
                rehideCalls++;
                return true;
            },
            restoreDocksTopmost: () => restoreDockCalls++,
            startWatch: () => watchStarts++,
            stopWatch: () => { },
            scheduleDelayed: (_, _) => scheduledCount++);

        var t0 = new DateTime(2026, 12, 17, 12, 5, 0, DateTimeKind.Utc);
        AssertEx.False(guard.NotifyStartMenuTriggered(t0));
        AssertEx.False(guard.IsWatching);
        AssertEx.Equal(0, watchStarts);
        AssertEx.Equal(0, rehideCalls);
        AssertEx.Equal(0, restoreDockCalls);
        AssertEx.Equal(0, scheduledCount);
    }

    [TestFact]
    public void StartMenuTaskbarGuardCoordinator_TogglingStartClosedWithinGrace_StopsWatchAfterGraceAndRecovers()
    {
        var watchStops = 0;
        var rehideCalls = 0;
        var restoreDockCalls = 0;
        var scheduled = new List<(int DelayMs, Action Callback)>();

        var guard = new StartMenuTaskbarGuardCoordinator(
            isTaskbarHiddenByApp: () => true,
            rehideVisibleTaskbars: () =>
            {
                rehideCalls++;
                return false;
            },
            restoreDocksTopmost: () => restoreDockCalls++,
            startWatch: () => { },
            stopWatch: () => watchStops++,
            scheduleDelayed: (d, cb) => scheduled.Add((d, cb)),
            openGraceMs: 900);

        var t0 = new DateTime(2026, 12, 17, 12, 10, 0, DateTimeKind.Utc);
        AssertEx.True(guard.NotifyStartMenuTriggered(t0));
        scheduled.Clear();

        // Still inside 900ms open grace window without seeing Start Menu foreground -> keeps watching
        AssertEx.False(guard.HandleForegroundObservation(isStartMenuForeground: false, t0.AddMilliseconds(300)));
        AssertEx.True(guard.IsWatching);
        AssertEx.Equal(0, watchStops);

        // Once open grace expires -> stops watching cleanly and runs post-dismiss recovery
        AssertEx.True(guard.HandleForegroundObservation(isStartMenuForeground: false, t0.AddMilliseconds(950)));
        AssertEx.False(guard.IsWatching);
        AssertEx.Equal(1, watchStops);
        AssertEx.Equal(1, restoreDockCalls);
        AssertEx.Equal(2, scheduled.Count);
    }

    [TestFact]
    public void StartPanelPlacement_MixedDpiMultiMonitor_PositionsAllFourDockEdgesWithoutFlyingOrOverlap()
    {
        // Heterogeneous 4-monitor virtual desktop:
        // - Primary 4K @ 150%
        // - Left secondary (negative X) @ 100%
        // - Right secondary (large positive X) @ 200%
        // - Above-left secondary (negative X & Y) @ 125%
        var monitors = new[]
        {
            new DisplayMonitorInfo(
                DeviceName: @"\\.\DISPLAY1",
                Handle: 0x1001,
                IsPrimary: true,
                BoundsPx: new PhysicalRect(0, 0, 3840, 2160),
                WorkingAreaPx: new PhysicalRect(0, 0, 3840, 2088),
                DpiScaleX: 1.5,
                DpiScaleY: 1.5),
            new DisplayMonitorInfo(
                DeviceName: @"\\.\DISPLAY2",
                Handle: 0x1002,
                IsPrimary: false,
                BoundsPx: new PhysicalRect(-1920, 0, 0, 1080),
                WorkingAreaPx: new PhysicalRect(-1920, 0, 0, 1040),
                DpiScaleX: 1.0,
                DpiScaleY: 1.0),
            new DisplayMonitorInfo(
                DeviceName: @"\\.\DISPLAY3",
                Handle: 0x1003,
                IsPrimary: false,
                BoundsPx: new PhysicalRect(3840, 0, 7680, 2160),
                WorkingAreaPx: new PhysicalRect(3840, 0, 7680, 2064),
                DpiScaleX: 2.0,
                DpiScaleY: 2.0),
            new DisplayMonitorInfo(
                DeviceName: @"\\.\DISPLAY4",
                Handle: 0x1004,
                IsPrimary: false,
                BoundsPx: new PhysicalRect(-2560, -1440, 0, 0),
                WorkingAreaPx: new PhysicalRect(-2560, -1440, 0, -50),
                DpiScaleX: 1.25,
                DpiScaleY: 1.25)
        };

        const double panelDipW = 600.0;
        const double panelDipH = 500.0;
        const double marginDip = 8.0;
        const double gapDip = 10.0;

        foreach (var monitor in monitors)
        {
            var scaleX = monitor.SafeDpiScaleX;
            var scaleY = monitor.SafeDpiScaleY;
            var work = monitor.WorkingAreaPx;
            var expectedW = (int)Math.Round(panelDipW * scaleX);
            var expectedH = (int)Math.Round(panelDipH * scaleY);
            var marginPx = (int)Math.Round(marginDip * Math.Max(scaleX, scaleY));
            var gapPxX = (int)Math.Round(gapDip * scaleX);
            var gapPxY = (int)Math.Round(gapDip * scaleY);

            // Simulate a scaled Dock pill thickness (not hardcoded 72 DIP!) along each of the 4 edges.
            var pillThicknessX = (int)Math.Round(64.0 * scaleX);
            var pillThicknessY = (int)Math.Round(64.0 * scaleY);
            var pillLengthX = (int)Math.Round(520.0 * scaleX);
            var pillLengthY = (int)Math.Round(460.0 * scaleY);
            var centerX = work.Left + work.Width / 2;
            var centerY = work.Top + work.Height / 2;

            var edgePills = new (DockEdge Edge, PhysicalRect Pill)[]
            {
                (DockEdge.Bottom, new PhysicalRect(centerX - pillLengthX / 2, work.Bottom - pillThicknessY - marginPx, centerX + pillLengthX / 2, work.Bottom - marginPx)),
                (DockEdge.Top, new PhysicalRect(centerX - pillLengthX / 2, work.Top + marginPx, centerX + pillLengthX / 2, work.Top + marginPx + pillThicknessY)),
                (DockEdge.Left, new PhysicalRect(work.Left + marginPx, centerY - pillLengthY / 2, work.Left + marginPx + pillThicknessX, centerY + pillLengthY / 2)),
                (DockEdge.Right, new PhysicalRect(work.Right - marginPx - pillThicknessX, centerY - pillLengthY / 2, work.Right - marginPx, centerY + pillLengthY / 2))
            };

            foreach (var (edge, pill) in edgePills)
            {
                var placement = DockPositionCalculator.CalculateStartPanelPlacement(
                    monitor,
                    edge,
                    panelDipW,
                    panelDipH,
                    anchorRectPx: pill,
                    edgeMarginDip: marginDip,
                    dockGapDip: gapDip);

                AssertEx.Equal(expectedW, placement.PhysicalWidth);
                AssertEx.Equal(expectedH, placement.PhysicalHeight);

                var panelRect = new PhysicalRect(
                    placement.PhysicalLeft,
                    placement.PhysicalTop,
                    placement.PhysicalLeft + placement.PhysicalWidth,
                    placement.PhysicalTop + placement.PhysicalHeight);

                // Strictly clamped inside target monitor working area (never flies to primary or adjacent screen)
                AssertEx.True(panelRect.Left >= work.Left + marginPx, $"{monitor.DeviceName} {edge}: left {panelRect.Left} < min {work.Left + marginPx}");
                AssertEx.True(panelRect.Right <= work.Right - marginPx, $"{monitor.DeviceName} {edge}: right {panelRect.Right} > max {work.Right - marginPx}");
                AssertEx.True(panelRect.Top >= work.Top + marginPx, $"{monitor.DeviceName} {edge}: top {panelRect.Top} < min {work.Top + marginPx}");
                AssertEx.True(panelRect.Bottom <= work.Bottom - marginPx, $"{monitor.DeviceName} {edge}: bottom {panelRect.Bottom} > max {work.Bottom - marginPx}");
                AssertEx.False(panelRect.IntersectsWith(pill), $"{monitor.DeviceName} {edge}: panel must not overlap Dock pill.");

                // Verify exact edge-relative gap and axis centering
                var pillCenterX = (pill.Left + pill.Right) / 2;
                var pillCenterY = (pill.Top + pill.Bottom) / 2;
                switch (edge)
                {
                    case DockEdge.Bottom:
                        AssertEx.Equal(pillCenterX - expectedW / 2, placement.PhysicalLeft);
                        AssertEx.Equal(pill.Top - expectedH - gapPxY, placement.PhysicalTop);
                        break;
                    case DockEdge.Top:
                        AssertEx.Equal(pillCenterX - expectedW / 2, placement.PhysicalLeft);
                        AssertEx.Equal(pill.Bottom + gapPxY, placement.PhysicalTop);
                        break;
                    case DockEdge.Left:
                        AssertEx.Equal(pill.Right + gapPxX, placement.PhysicalLeft);
                        AssertEx.Equal(pillCenterY - expectedH / 2, placement.PhysicalTop);
                        break;
                    case DockEdge.Right:
                        AssertEx.Equal(pill.Left - expectedW - gapPxX, placement.PhysicalLeft);
                        AssertEx.Equal(pillCenterY - expectedH / 2, placement.PhysicalTop);
                        break;
                }

                // DIP fallback coordinates derive strictly from target monitor's SafeDpiScaleX/Y
                AssertEx.Near(Math.Round(placement.PhysicalLeft / scaleX, 2), placement.DipLeft, 0.01);
                AssertEx.Near(Math.Round(placement.PhysicalTop / scaleY, 2), placement.DipTop, 0.01);
            }
        }
    }

    [TestFact]
    public void StartPanelPlacement_HandlesEmptyWorkingAreaOffMonitorAnchorInvalidDpiAndCornerClamping()
    {
        // 1. Secondary monitor with empty WorkingAreaPx -> falls back to BoundsPx, invalid DPI -> SafeDpiScale = 1.0
        var fallbackMonitor = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY5",
            Handle: 0x2005,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(-1920, -1080, 0, 0),
            WorkingAreaPx: default,
            DpiScaleX: 0.0,
            DpiScaleY: double.NaN);

        // Stale anchor belonging to primary monitor [0..3840] must be ignored rather than pulling panel off-screen
        var stalePrimaryAnchor = new PhysicalRect(1400, 2000, 2400, 2080);

        foreach (var edge in new[] { DockEdge.Bottom, DockEdge.Top, DockEdge.Left, DockEdge.Right })
        {
            var p = DockPositionCalculator.CalculateStartPanelPlacement(
                fallbackMonitor,
                edge,
                panelDipWidth: 600,
                panelDipHeight: 500,
                anchorRectPx: stalePrimaryAnchor);

            AssertEx.Equal(600, p.PhysicalWidth);
            AssertEx.Equal(500, p.PhysicalHeight);
            AssertEx.True(p.PhysicalLeft >= fallbackMonitor.BoundsPx.Left + 8);
            AssertEx.True(p.PhysicalLeft + p.PhysicalWidth <= fallbackMonitor.BoundsPx.Right - 8);
            AssertEx.True(p.PhysicalTop >= fallbackMonitor.BoundsPx.Top + 8);
            AssertEx.True(p.PhysicalTop + p.PhysicalHeight <= fallbackMonitor.BoundsPx.Bottom - 8);
        }

        // Verify Left & Right edge fallbacks without a live anchor sit near Left / Right edges respectively (not bottom!)
        var leftFallback = DockPositionCalculator.CalculateStartPanelPlacement(fallbackMonitor, DockEdge.Left, 600, 500, anchorRectPx: null);
        var rightFallback = DockPositionCalculator.CalculateStartPanelPlacement(fallbackMonitor, DockEdge.Right, 600, 500, anchorRectPx: null);
        AssertEx.Equal(-1920 + 10, leftFallback.PhysicalLeft);
        AssertEx.Equal(0 - 600 - 10, rightFallback.PhysicalLeft);

        // 2. Asymmetric DPI + corner-offset Dock pill clamps strictly within working area on Left & Bottom edges
        var asymmetricMonitor = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY6",
            Handle: 0x2006,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(2560, 0, 4480, 1200),
            WorkingAreaPx: new PhysicalRect(2560, 0, 4480, 1140),
            DpiScaleX: 1.5,
            DpiScaleY: 1.25);

        // Left dock pill pushed near top-left corner -> panel vertical center would exceed work.Top + marginPx
        var topCornerLeftPill = new PhysicalRect(2572, 12, 2668, 120);
        var clampedLeft = DockPositionCalculator.CalculateStartPanelPlacement(
            asymmetricMonitor,
            DockEdge.Left,
            panelDipWidth: 600,
            panelDipHeight: 500,
            anchorRectPx: topCornerLeftPill);

        var expectedMarginPx = (int)Math.Round(8.0 * 1.5); // 12px
        var expectedGapLeftPx = (int)Math.Round(10.0 * 1.5); // 15px
        AssertEx.Equal(900, clampedLeft.PhysicalWidth);
        AssertEx.Equal(625, clampedLeft.PhysicalHeight);
        AssertEx.Equal(topCornerLeftPill.Right + expectedGapLeftPx, clampedLeft.PhysicalLeft);
        AssertEx.Equal(asymmetricMonitor.WorkingAreaPx.Top + expectedMarginPx, clampedLeft.PhysicalTop);

        // 3. Post-OnDpiChanged re-verification detects any >=1px physical drift and skips redundant move when exact
        var targetRect = new PhysicalRect(
            clampedLeft.PhysicalLeft,
            clampedLeft.PhysicalTop,
            clampedLeft.PhysicalLeft + clampedLeft.PhysicalWidth,
            clampedLeft.PhysicalTop + clampedLeft.PhysicalHeight);
        AssertEx.False(DockPositionGuard.ShouldUpdatePhysicalPosition(targetRect, clampedLeft.PhysicalLeft, clampedLeft.PhysicalTop, thresholdPx: 0));

        var driftedAfterWmDpiChanged = new PhysicalRect(
            targetRect.Left + 1,
            targetRect.Top,
            targetRect.Right + 1,
            targetRect.Bottom);
        AssertEx.True(DockPositionGuard.ShouldUpdatePhysicalPosition(driftedAfterWmDpiChanged, clampedLeft.PhysicalLeft, clampedLeft.PhysicalTop, thresholdPx: 0));
    }
}
