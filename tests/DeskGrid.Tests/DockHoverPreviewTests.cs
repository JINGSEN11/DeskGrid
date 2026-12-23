using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;
using DeskGrid.Win32.Services;

namespace DeskGrid.Tests;

public sealed class DockHoverPreviewTests
{
    private sealed class RecordingDwmThumbnailNative : IDwmThumbnailNative
    {
        private nint _nextHandle = 1000;
        public readonly HashSet<nint> LiveHandles = [];
        public readonly List<nint> RegisteredHandles = [];
        public readonly List<nint> UnregisteredHandles = [];
        public int DoubleUnregisterCount { get; private set; }
        public bool FailUpdateOnInit { get; set; }
        public bool FailQuerySourceSize { get; set; }
        public HashSet<nint> ValidWindows { get; } = [101, 102, 201, 202, 203, 301, 999];

        public bool IsWindow(nint hwnd) => ValidWindows.Contains(hwnd);
        public bool IsIconic(nint hwnd) => false;

        public int DwmRegisterThumbnail(nint hwndDestination, nint hwndSource, out nint phThumbnailId)
        {
            phThumbnailId = ++_nextHandle;
            LiveHandles.Add(phThumbnailId);
            RegisteredHandles.Add(phThumbnailId);
            return 0;
        }

        public int DwmUnregisterThumbnail(nint hThumbnailId)
        {
            if (!LiveHandles.Remove(hThumbnailId))
                DoubleUnregisterCount++;
            UnregisteredHandles.Add(hThumbnailId);
            return 0;
        }

        public int DwmUpdateThumbnailProperties(nint hThumbnailId, ref NativeMethods.DWM_THUMBNAIL_PROPERTIES ptnProperties)
        {
            if (FailUpdateOnInit && ptnProperties.fVisible == 0)
                return unchecked((int)0x80004005);
            return LiveHandles.Contains(hThumbnailId) ? 0 : unchecked((int)0x80070057);
        }

        public int DwmQueryThumbnailSourceSize(nint hThumbnail, out NativeMethods.SIZE pSize)
        {
            if (FailQuerySourceSize || !LiveHandles.Contains(hThumbnail))
            {
                pSize = default;
                return unchecked((int)0x80004005);
            }

            pSize = new NativeMethods.SIZE { cx = 1280, cy = 720 };
            return 0;
        }
    }

    private static DockSlotItem CreateSlot(string id, int windowCount, bool firstActive = false, bool firstMinimized = false)
    {
        var windows = new List<RunningWindowInfo>(windowCount);
        for (var i = 0; i < windowCount; i++)
        {
            windows.Add(new RunningWindowInfo
            {
                Handle = (nint)(1000 + i),
                ProcessName = id,
                ExecutablePath = $@"C:\Apps\{id}.exe",
                AppKey = id,
                Title = $"{id} Window {i + 1}",
                IsActive = i == 0 && firstActive,
                IsMinimized = i == 0 && firstMinimized
            });
        }

        return new DockSlotItem
        {
            Id = id,
            AppKey = id,
            DisplayName = id,
            TargetPath = $@"C:\Apps\{id}.exe",
            IsPinned = true,
            RunningWindows = windows
        };
    }

    [TestFact]
    public void DockPreviewHoverPolicy_HoverDebounceFastSwitchAndTooltipSuppression()
    {
        // Timing constants stay within required UX envelopes
        var switchDelayMs = DockPreviewHoverPolicy.HoverSwitchDelayMs;
        var closeGraceMs = DockPreviewHoverPolicy.HoverCloseGraceDelayMs;
        AssertEx.Equal(400, DockPreviewHoverPolicy.HoverOpenDelayMs);
        AssertEx.True(switchDelayMs is >= 50 and <= 100);
        AssertEx.True(closeGraceMs is >= 150 and <= 200);

        var idlePinned = CreateSlot("notepad", windowCount: 0);
        var singleRunning = CreateSlot("code", windowCount: 1, firstActive: true);
        var multiRunning = CreateSlot("chrome", windowCount: 3, firstActive: false);

        // Plain-text tooltip is suppressed for ALL running apps (both 1 window and multi-window)
        AssertEx.True(DockPreviewHoverPolicy.ShouldShowPlainTooltip(idlePinned));
        AssertEx.False(DockPreviewHoverPolicy.ShouldShowPlainTooltip(singleRunning));
        AssertEx.False(DockPreviewHoverPolicy.ShouldShowPlainTooltip(multiRunning));

        // Single-window and multi-window running apps both support hover preview
        AssertEx.False(DockPreviewHoverPolicy.CanShowHoverPreview(idlePinned));
        AssertEx.True(DockPreviewHoverPolicy.CanShowHoverPreview(singleRunning));
        AssertEx.True(DockPreviewHoverPolicy.CanShowHoverPreview(multiRunning));

        // 1. Entering a running app when no popup is open -> 400ms debounce (matches Windows taskbar hover delay)
        var initialEnter = DockPreviewHoverPolicy.DecideHoverEnter(
            singleRunning,
            activePopupSlotId: null,
            suppressedHoverSlotId: null,
            isBlockedByOverlayOrDrag: false);
        AssertEx.Equal(DockHoverEnterActionKind.ScheduleOpen, initialEnter.Action);
        AssertEx.Equal(400, initialEnter.DelayMs);
        AssertEx.False(initialEnter.CancelCloseTimer);

        // 2. Sliding horizontally to another running app while a preview is open -> fast 50~100ms switch
        var fastSwitch = DockPreviewHoverPolicy.DecideHoverEnter(
            multiRunning,
            activePopupSlotId: singleRunning.Id,
            suppressedHoverSlotId: null,
            isBlockedByOverlayOrDrag: false);
        AssertEx.Equal(DockHoverEnterActionKind.ScheduleSwitch, fastSwitch.Action);
        AssertEx.Equal(DockPreviewHoverPolicy.HoverSwitchDelayMs, fastSwitch.DelayMs);
        AssertEx.True(fastSwitch.CancelCloseTimer);

        // 3. Re-entering the active popup's own anchor tile -> cancels close grace without reopening
        var reenterSame = DockPreviewHoverPolicy.DecideHoverEnter(
            singleRunning,
            activePopupSlotId: singleRunning.Id,
            suppressedHoverSlotId: null,
            isBlockedByOverlayOrDrag: false);
        AssertEx.Equal(DockHoverEnterActionKind.CancelCloseOnly, reenterSame.Action);
        AssertEx.True(reenterSame.CancelCloseTimer);
        AssertEx.True(reenterSame.CancelPendingOpen);

        // 4. Sliding onto a non-running icon -> stops pending open, lets active close grace timer expire
        var enterIdle = DockPreviewHoverPolicy.DecideHoverEnter(
            idlePinned,
            activePopupSlotId: singleRunning.Id,
            suppressedHoverSlotId: null,
            isBlockedByOverlayOrDrag: false);
        AssertEx.Equal(DockHoverEnterActionKind.None, enterIdle.Action);
        AssertEx.False(enterIdle.CancelCloseTimer);
        AssertEx.True(enterIdle.CancelPendingOpen);

        // 5. Blocked during drag/context menu/power menu
        var blocked = DockPreviewHoverPolicy.DecideHoverEnter(
            multiRunning,
            activePopupSlotId: null,
            suppressedHoverSlotId: null,
            isBlockedByOverlayOrDrag: true);
        AssertEx.Equal(DockHoverEnterActionKind.None, blocked.Action);
        AssertEx.True(blocked.CancelPendingOpen);

        // 6. Suppressed after click-to-collapse until MouseLeave clears suppression
        var suppressed = DockPreviewHoverPolicy.DecideHoverEnter(
            multiRunning,
            activePopupSlotId: null,
            suppressedHoverSlotId: multiRunning.Id,
            isBlockedByOverlayOrDrag: false);
        AssertEx.Equal(DockHoverEnterActionKind.None, suppressed.Action);
    }

    [TestFact]
    public void DockPreviewHoverPolicy_CloseGracePeriodAndClickToggleBehavior()
    {
        // Close grace triggers when leaving tile (unless already inside popup) or leaving popup (unless back on anchor)
        AssertEx.True(DockPreviewHoverPolicy.ShouldStartCloseGraceOnTileLeave(hasActivePopup: true, isPointerOverPopup: false));
        AssertEx.False(DockPreviewHoverPolicy.ShouldStartCloseGraceOnTileLeave(hasActivePopup: true, isPointerOverPopup: true));
        AssertEx.False(DockPreviewHoverPolicy.ShouldStartCloseGraceOnTileLeave(hasActivePopup: false, isPointerOverPopup: false));

        AssertEx.True(DockPreviewHoverPolicy.ShouldStartCloseGraceOnPopupLeave(hasActivePopup: true, isPointerOverActiveAnchor: false));
        AssertEx.False(DockPreviewHoverPolicy.ShouldStartCloseGraceOnPopupLeave(hasActivePopup: true, isPointerOverActiveAnchor: true));

        // Close grace elapsed dismisses ONLY when pointer is outside popup, outside anchor, and no fast switch is pending
        AssertEx.True(DockPreviewHoverPolicy.ShouldDismissOnCloseGraceElapsed(
            hasActivePopup: true, isPointerOverPopup: false, isPointerOverActiveAnchor: false, hasPendingSwitch: false));
        AssertEx.False(DockPreviewHoverPolicy.ShouldDismissOnCloseGraceElapsed(
            hasActivePopup: true, isPointerOverPopup: true, isPointerOverActiveAnchor: false, hasPendingSwitch: false));
        AssertEx.False(DockPreviewHoverPolicy.ShouldDismissOnCloseGraceElapsed(
            hasActivePopup: true, isPointerOverPopup: false, isPointerOverActiveAnchor: true, hasPendingSwitch: false));
        AssertEx.False(DockPreviewHoverPolicy.ShouldDismissOnCloseGraceElapsed(
            hasActivePopup: true, isPointerOverPopup: false, isPointerOverActiveAnchor: false, hasPendingSwitch: true));

        // Left-click semantics
        var singleActive = CreateSlot("edge", windowCount: 1, firstActive: true, firstMinimized: false);
        var singleInactive = CreateSlot("notepad", windowCount: 1, firstActive: false, firstMinimized: true);
        var multiApp = CreateSlot("vscode", windowCount: 3, firstActive: false);

        // Single-window click always executes activate/minimize and dismisses any hover preview
        AssertEx.Equal(
            DockSlotPreviewClickActionKind.ExecuteStandardClickAndDismissPreview,
            DockPreviewHoverPolicy.DecideClickPreviewAction(singleActive, activePopupSlotId: singleActive.Id));
        AssertEx.Equal(DockClickActionKind.MinimizeWindow, DockManager.DecideClickAction(singleActive).Action);

        AssertEx.Equal(
            DockSlotPreviewClickActionKind.ExecuteStandardClickAndDismissPreview,
            DockPreviewHoverPolicy.DecideClickPreviewAction(singleInactive, activePopupSlotId: singleInactive.Id));
        AssertEx.Equal(DockClickActionKind.ActivateWindow, DockManager.DecideClickAction(singleInactive).Action);

        // Multi-window click toggles immediate expand / collapse only for a click-opened preview;
        // a hover-opened preview must not swallow the click (it activates the primary window instead)
        AssertEx.Equal(
            DockSlotPreviewClickActionKind.OpenOrSwitchPreviewImmediately,
            DockPreviewHoverPolicy.DecideClickPreviewAction(multiApp, activePopupSlotId: null));
        AssertEx.Equal(
            DockSlotPreviewClickActionKind.OpenOrSwitchPreviewImmediately,
            DockPreviewHoverPolicy.DecideClickPreviewAction(multiApp, activePopupSlotId: singleActive.Id));
        AssertEx.Equal(
            DockSlotPreviewClickActionKind.CollapseActivePreview,
            DockPreviewHoverPolicy.DecideClickPreviewAction(multiApp, activePopupSlotId: multiApp.Id, activePopupOpenedByClick: true));
        AssertEx.Equal(
            DockSlotPreviewClickActionKind.OpenOrSwitchPreviewImmediately,
            DockPreviewHoverPolicy.DecideClickPreviewAction(multiApp, activePopupSlotId: singleActive.Id, activePopupOpenedByClick: false));
        AssertEx.Equal(
            DockSlotPreviewClickActionKind.DismissHoverPreviewAndActivatePrimary,
            DockPreviewHoverPolicy.DecideClickPreviewAction(multiApp, activePopupSlotId: multiApp.Id, activePopupOpenedByClick: false));

        // Primary-window click semantics for multi-window apps (foreground window minimizes; otherwise activate first non-minimized)
        var multiActive = CreateSlot("browser", windowCount: 3, firstActive: true);
        var primaryMinimize = DockManager.DecidePrimaryWindowAction(multiActive);
        AssertEx.Equal(DockClickActionKind.MinimizeWindow, primaryMinimize.Action);
        AssertEx.Equal((nint)1000, primaryMinimize.WindowHandle);

        var primaryActivate = DockManager.DecidePrimaryWindowAction(multiApp);
        AssertEx.Equal(DockClickActionKind.ActivateWindow, primaryActivate.Action);
        AssertEx.Equal((nint)1000, primaryActivate.WindowHandle);

        var firstMinimized = CreateSlot("editor", windowCount: 2, firstActive: false, firstMinimized: true);
        var primaryMinimized = DockManager.DecidePrimaryWindowAction(firstMinimized);
        AssertEx.Equal(DockClickActionKind.ActivateWindow, primaryMinimized.Action);
        AssertEx.Equal((nint)1001, primaryMinimized.WindowHandle);

        // Edge cases: all windows minimized -> falls back to first window; second window active -> minimizes second; empty -> Launch
        var allMinimized = new DockSlotItem
        {
            Id = "all-min",
            AppKey = "all-min",
            DisplayName = "all-min",
            TargetPath = @"C:\Apps\all-min.exe",
            IsPinned = true,
            RunningWindows =
            [
                new RunningWindowInfo { Handle = (nint)2000, ProcessName = "all-min", ExecutablePath = @"C:\Apps\all-min.exe", AppKey = "all-min", Title = "W1", IsActive = false, IsMinimized = true },
                new RunningWindowInfo { Handle = (nint)2001, ProcessName = "all-min", ExecutablePath = @"C:\Apps\all-min.exe", AppKey = "all-min", Title = "W2", IsActive = false, IsMinimized = true }
            ]
        };
        var primaryAllMinimized = DockManager.DecidePrimaryWindowAction(allMinimized);
        AssertEx.Equal(DockClickActionKind.ActivateWindow, primaryAllMinimized.Action);
        AssertEx.Equal((nint)2000, primaryAllMinimized.WindowHandle);

        var secondActive = new DockSlotItem
        {
            Id = "second-active",
            AppKey = "second-active",
            DisplayName = "second-active",
            TargetPath = @"C:\Apps\second-active.exe",
            IsPinned = true,
            RunningWindows =
            [
                new RunningWindowInfo { Handle = (nint)3000, ProcessName = "second-active", ExecutablePath = @"C:\Apps\second-active.exe", AppKey = "second-active", Title = "W1", IsActive = false, IsMinimized = false },
                new RunningWindowInfo { Handle = (nint)3001, ProcessName = "second-active", ExecutablePath = @"C:\Apps\second-active.exe", AppKey = "second-active", Title = "W2", IsActive = true, IsMinimized = false }
            ]
        };
        var primarySecondActive = DockManager.DecidePrimaryWindowAction(secondActive);
        AssertEx.Equal(DockClickActionKind.MinimizeWindow, primarySecondActive.Action);
        AssertEx.Equal((nint)3001, primarySecondActive.WindowHandle);

        var noWindows = CreateSlot("idle-app", windowCount: 0);
        AssertEx.Equal(DockClickActionKind.Launch, DockManager.DecidePrimaryWindowAction(noWindows).Action);

        // Global mouse-down must NOT prematurely dismiss when clicking the active anchor tile itself
        var popupBounds = new PhysicalRect(200, 700, 600, 860);
        var anchorTileBounds = new PhysicalRect(350, 900, 410, 960);
        AssertEx.False(PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
            isPopupOpen: true,
            isSuppressedByModalDialog: false,
            clickScreenX: 380,
            clickScreenY: 930,
            popupBoundsPx: popupBounds,
            triggerBoundsPx: anchorTileBounds));
        AssertEx.True(PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
            isPopupOpen: true,
            isSuppressedByModalDialog: false,
            clickScreenX: 50,
            clickScreenY: 50,
            popupBoundsPx: popupBounds,
            triggerBoundsPx: anchorTileBounds));
    }

    [TestFact]
    public void DwmThumbnailService_PairedRegisterAndUnregisterAcrossRapidSwitchesFailuresAndDispose()
    {
        var fakeNative = new RecordingDwmThumbnailNative();
        const nint destHwnd = 999;

        using (var service = new DwmThumbnailService(fakeNative))
        {
            // Simulate 50 rapid hover switches across 3 apps (single-window and multi-window)
            nint[][] appWindowGroups =
            [
                [101, 102],
                [201, 202, 203],
                [301]
            ];

            for (var cycle = 0; cycle < 50; cycle++)
            {
                service.UnregisterAll();
                AssertEx.Equal(0, service.ActiveThumbnailCount);
                AssertEx.Equal(0, fakeNative.LiveHandles.Count);

                var group = appWindowGroups[cycle % appWindowGroups.Length];
                foreach (var srcHwnd in group)
                {
                    AssertEx.True(service.TryRegister(destHwnd, srcHwnd, out var handle));
                    AssertEx.True(handle != 0);
                }

                AssertEx.Equal(group.Length, service.ActiveThumbnailCount);
                AssertEx.Equal(group.Length, fakeNative.LiveHandles.Count);
            }

            // Failure during initial DwmUpdateThumbnailProperties must still unregister the newly allocated handle
            fakeNative.FailUpdateOnInit = true;
            AssertEx.False(service.TryRegister(destHwnd, 101, out var failedInitHandle));
            AssertEx.Equal((nint)0, failedInitHandle);
            fakeNative.FailUpdateOnInit = false;

            // Failure during DwmQueryThumbnailSourceSize must still unregister the newly allocated handle
            fakeNative.FailQuerySourceSize = true;
            AssertEx.False(service.TryRegister(destHwnd, 101, out var failedSizeHandle));
            AssertEx.Equal((nint)0, failedSizeHandle);
            fakeNative.FailQuerySourceSize = false;
        }

        // After Dispose: every single DwmRegisterThumbnail call was paired with exactly one DwmUnregisterThumbnail
        AssertEx.Equal(0, fakeNative.LiveHandles.Count);
        AssertEx.Equal(0, fakeNative.DoubleUnregisterCount);
        AssertEx.Equal(fakeNative.RegisteredHandles.Count, fakeNative.UnregisteredHandles.Count);
        AssertEx.True(fakeNative.RegisteredHandles.Count > 100);
    }
}
