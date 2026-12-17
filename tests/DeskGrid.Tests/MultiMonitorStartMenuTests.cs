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
}
