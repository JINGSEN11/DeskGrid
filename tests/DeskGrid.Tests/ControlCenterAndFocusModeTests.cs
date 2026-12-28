using System.Net.NetworkInformation;
using DeskGrid.Core.Abstractions;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;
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

        var dualStatus = brightnessService.QueryAllDisplaysBrightness(0);
        AssertEx.True(dualStatus.Percent >= 0 && dualStatus.Percent <= 100);

        var bluetoothService = new SystemBluetoothService();
        var bluetooth = bluetoothService.QueryBluetoothStatus();
        if (!bluetooth.IsAvailable)
            AssertEx.False(bluetooth.IsOn);

        var networkService = new SystemNetworkService();
        var network = networkService.QueryNetworkStatus();
        if (!network.IsConnected)
            AssertEx.False(network.IsWifiConnected);
    }

    [TestFact]
    public void SystemBrightnessService_TrySelectWmiBrightness_RespectsAllowUnmatchedFallbackAndHardwareMatch()
    {
        WmiBrightnessSample[] samples =
        [
            new(Active: false, CurrentBrightness: 20, InstanceName: @"DISPLAY\INACTIVE01\4&0000_0"),
            new(Active: true, CurrentBrightness: 65, InstanceName: @"DISPLAY\AUO403D\4&1234_0"),
            new(Active: true, CurrentBrightness: 82, InstanceName: @"DISPLAY\BOE09F1\4&5678_0")
        ];

        // 1. Missing hardware token with allowUnmatchedFallback = false must NOT fall back to an active WMI panel
        AssertEx.False(SystemBrightnessService.TrySelectWmiBrightness(
            samples,
            hardwareToken: null,
            allowUnmatchedFallback: false,
            out var nullTokenPercent,
            out var nullTokenInstance));
        AssertEx.Equal(0, nullTokenPercent);
        AssertEx.Equal(null, nullTokenInstance);

        // 2. Unmatched hardware token with allowUnmatchedFallback = false must also return false
        AssertEx.False(SystemBrightnessService.TrySelectWmiBrightness(
            samples,
            hardwareToken: "DELA0F1",
            allowUnmatchedFallback: false,
            out _,
            out _));

        // 3. Exact hardware token match succeeds even when allowUnmatchedFallback = false
        AssertEx.True(SystemBrightnessService.TrySelectWmiBrightness(
            samples,
            hardwareToken: "boe09f1",
            allowUnmatchedFallback: false,
            out var matchedPercent,
            out var matchedInstance));
        AssertEx.Equal(82, matchedPercent);
        AssertEx.Equal(@"DISPLAY\BOE09F1\4&5678_0", matchedInstance);

        // 4. Missing or unmatched hardware token falls back to the first active WMI panel when allowUnmatchedFallback = true
        AssertEx.True(SystemBrightnessService.TrySelectWmiBrightness(
            samples,
            hardwareToken: null,
            allowUnmatchedFallback: true,
            out var fallbackPercent,
            out var fallbackInstance));
        AssertEx.Equal(65, fallbackPercent);
        AssertEx.Equal(@"DISPLAY\AUO403D\4&1234_0", fallbackInstance);
    }

    [TestFact]
    public void SystemNetworkService_EvaluatesWifiEthernetVirtualAndDisconnectedStatesAccurately()
    {
        // 1. WlanApi connected Wi-Fi takes priority and preserves SSID
        var wlanConnected = SystemNetworkService.EvaluateStatus(
            new WlanConnectionProbe(IsConnected: true, Ssid: "Office_5G"),
            adapters: []);
        AssertEx.True(wlanConnected.IsConnected);
        AssertEx.True(wlanConnected.IsWifiConnected);
        AssertEx.Equal(NetworkConnectionKind.Wifi, wlanConnected.Kind);
        AssertEx.Equal("Office_5G", wlanConnected.NetworkName);

        // 2. WlanApi unavailable/disconnected -> falls back to active Wireless80211 adapter
        var nicWifi = SystemNetworkService.EvaluateStatus(
            new WlanConnectionProbe(IsConnected: false, Ssid: null),
            adapters:
            [
                new NetworkAdapterSnapshot(
                    NetworkInterfaceType.Wireless80211,
                    OperationalStatus.Up,
                    "WLAN",
                    "Intel(R) Wi-Fi 6E AX211",
                    HasValidIpAddress: true,
                    HasGateway: true)
            ]);
        AssertEx.True(nicWifi.IsConnected);
        AssertEx.True(nicWifi.IsWifiConnected);
        AssertEx.Equal(NetworkConnectionKind.Wifi, nicWifi.Kind);

        // 3. USB Wi-Fi dongle reporting Ethernet type but Wi-Fi description is still classified as Wi-Fi
        var dongleWifi = SystemNetworkService.EvaluateStatus(
            wlanProbe: null,
            adapters:
            [
                new NetworkAdapterSnapshot(
                    NetworkInterfaceType.Ethernet,
                    OperationalStatus.Up,
                    "Wi-Fi 2",
                    "Realtek USB Wireless LAN Adapter",
                    HasValidIpAddress: true,
                    HasGateway: false)
            ]);
        AssertEx.True(dongleWifi.IsConnected);
        AssertEx.True(dongleWifi.IsWifiConnected);
        AssertEx.Equal(NetworkConnectionKind.Wifi, dongleWifi.Kind);

        // 4. Wired Ethernet connected when Wi-Fi is down
        var wired = SystemNetworkService.EvaluateStatus(
            new WlanConnectionProbe(IsConnected: false, Ssid: null),
            adapters:
            [
                new NetworkAdapterSnapshot(
                    NetworkInterfaceType.Wireless80211,
                    OperationalStatus.Down,
                    "WLAN",
                    "Intel Wi-Fi",
                    HasValidIpAddress: false,
                    HasGateway: false),
                new NetworkAdapterSnapshot(
                    NetworkInterfaceType.GigabitEthernet,
                    OperationalStatus.Up,
                    "以太网",
                    "Realtek PCIe GbE Family Controller",
                    HasValidIpAddress: true,
                    HasGateway: true)
            ]);
        AssertEx.True(wired.IsConnected);
        AssertEx.False(wired.IsWifiConnected);
        AssertEx.Equal(NetworkConnectionKind.Ethernet, wired.Kind);
        AssertEx.Equal("以太网", wired.NetworkName);

        // 5. Virtual/loopback/tunnel adapters or APIPA-only adapters never cause false positives
        var virtualOnly = SystemNetworkService.EvaluateStatus(
            new WlanConnectionProbe(IsConnected: false, Ssid: null),
            adapters:
            [
                new NetworkAdapterSnapshot(NetworkInterfaceType.Loopback, OperationalStatus.Up, "Loopback", "Software Loopback", true, false),
                new NetworkAdapterSnapshot(NetworkInterfaceType.Ethernet, OperationalStatus.Up, "vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", true, true),
                new NetworkAdapterSnapshot(NetworkInterfaceType.Ethernet, OperationalStatus.Up, "VMware Network Adapter VMnet8", "VMware Virtual Ethernet", true, false),
                new NetworkAdapterSnapshot(NetworkInterfaceType.Wireless80211, OperationalStatus.Up, "WLAN", "Intel Wi-Fi", HasValidIpAddress: false, HasGateway: false)
            ]);
        AssertEx.False(virtualOnly.IsConnected);
        AssertEx.False(virtualOnly.IsWifiConnected);
        AssertEx.Equal(NetworkConnectionKind.Disconnected, virtualOnly.Kind);
    }

    [TestFact]
    public void DockConfig_ShowDesktopIconsToggleButton_DefaultsToFalseAndReducesQuickToolWidth()
    {
        var defaultConfig = FirstRunInitializer.CreateDefaultConfig(1920, 1080);
        AssertEx.False(defaultConfig.Dock.ShowDesktopIconsToggleButton);

        var threeTools = DockLayoutMetrics.CalculateConstrained(
            requestedDockScale: 1.0,
            requestedMaxMagnificationScale: 1.42,
            enableMagnification: true,
            baseMagnificationRadius: 130.0,
            dockEdge: DockEdge.Bottom,
            workAreaDipWidth: 1920,
            workAreaDipHeight: 1040,
            pinnedCount: 6,
            runningCount: 2,
            showClock: true,
            quickToolCount: 3,
            systemIconCount: 2);

        var fourTools = DockLayoutMetrics.CalculateConstrained(
            requestedDockScale: 1.0,
            requestedMaxMagnificationScale: 1.42,
            enableMagnification: true,
            baseMagnificationRadius: 130.0,
            dockEdge: DockEdge.Bottom,
            workAreaDipWidth: 1920,
            workAreaDipHeight: 1040,
            pinnedCount: 6,
            runningCount: 2,
            showClock: true,
            quickToolCount: 4,
            systemIconCount: 2);

        AssertEx.True(threeTools.EstimatedPillLengthDip < fourTools.EstimatedPillLengthDip);

        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            defaultConfig.Dock.ShowDesktopIconsToggleButton = true;
            svc.Save(defaultConfig);

            var reloaded = svc.LoadOrCreate(FirstRunInitializer.CreateDefaultConfig);
            AssertEx.True(reloaded.Dock.ShowDesktopIconsToggleButton);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestFact]
    public void SystemTrayPeekStateMachine_HandlesHiddenTaskbarPeekVisibleOverflowDebounceAndBottomDockDodge()
    {
        var sm = new SystemTrayPeekStateMachine(debounceMs: 250, openGraceMs: 700, externalBlurDelayMs: 220);
        var t0 = new DateTime(2026, 12, 13, 14, 0, 0, DateTimeKind.Utc);

        AssertEx.Equal(SystemTrayPeekState.Idle, sm.State);
        AssertEx.False(sm.IsActive);

        // 1. Taskbar hidden -> clicking tray button enters PeekingTaskbar + opens overflow
        var openPeek = sm.DecideToggle(isTaskbarHiddenByApp: true, isNativeOverflowVisible: false, t0);
        AssertEx.Equal(SystemTrayPeekAction.BeginTaskbarPeekAndOverflow, openPeek);
        AssertEx.Equal(SystemTrayPeekState.PeekingTaskbar, sm.State);
        AssertEx.True(sm.IsPeekingTaskbar);

        // v0.3.6+: Dock never hides/dodges during System Tray invocation on any monitor or edge
        AssertEx.False(SystemTrayPeekStateMachine.ShouldDockDodgeForTrayPeek(DockEdge.Bottom, isPrimaryMonitor: true, isPeekingTaskbar: true));
        AssertEx.False(SystemTrayPeekStateMachine.ShouldDockDodgeForTrayPeek(DockEdge.Bottom, isPrimaryMonitor: false, isPeekingTaskbar: true));
        AssertEx.False(SystemTrayPeekStateMachine.ShouldDockDodgeForTrayPeek(DockEdge.Top, isPrimaryMonitor: true, isPeekingTaskbar: true));
        AssertEx.False(SystemTrayPeekStateMachine.ShouldDockDodgeForTrayPeek(DockEdge.Left, isPrimaryMonitor: true, isPeekingTaskbar: true));
        AssertEx.False(SystemTrayPeekStateMachine.ShouldDockDodgeForTrayPeek(DockEdge.Right, isPrimaryMonitor: true, isPeekingTaskbar: true));
        AssertEx.False(SystemTrayPeekStateMachine.ShouldDockDodgeForTrayPeek(DockEdge.Bottom, isPrimaryMonitor: true, isPeekingTaskbar: false));

        // During initial 700ms grace period, even unfocused observations must NOT prematurely end Peek
        var idleObs = new SystemTrayPeekObservation(false, false, false, false);
        AssertEx.False(sm.EvaluateTick(idleObs, t0.AddMilliseconds(300)));
        AssertEx.False(sm.EvaluateTick(idleObs, t0.AddMilliseconds(699)));

        // After grace period, while overflow OR context menu OR tray focus OR cursor over taskbar is active -> stay open
        AssertEx.False(sm.EvaluateTick(new SystemTrayPeekObservation(true, false, false, false), t0.AddMilliseconds(900)));
        AssertEx.False(sm.EvaluateTick(new SystemTrayPeekObservation(false, false, true, false), t0.AddMilliseconds(1200)));
        AssertEx.False(sm.EvaluateTick(new SystemTrayPeekObservation(false, true, false, false), t0.AddMilliseconds(1500)));
        AssertEx.False(sm.EvaluateTick(new SystemTrayPeekObservation(false, false, false, true), t0.AddMilliseconds(1800)));

        // User moves away & focuses external window -> stays open until 220ms blur delay elapses, then auto-ends
        AssertEx.False(sm.EvaluateTick(idleObs, t0.AddMilliseconds(2000)));
        AssertEx.False(sm.EvaluateTick(idleObs, t0.AddMilliseconds(2219)));
        AssertEx.True(sm.EvaluateTick(idleObs, t0.AddMilliseconds(2220)));
        AssertEx.Equal(SystemTrayPeekState.Idle, sm.State);

        // 250ms debounce prevents accidental reopen right after dismissal
        AssertEx.Equal(
            SystemTrayPeekAction.IgnoreDebounced,
            sm.DecideToggle(isTaskbarHiddenByApp: true, isNativeOverflowVisible: false, t0.AddMilliseconds(2350)));

        // After 250ms, clicking opens cleanly again; second click while peeking closes immediately
        AssertEx.Equal(
            SystemTrayPeekAction.BeginTaskbarPeekAndOverflow,
            sm.DecideToggle(isTaskbarHiddenByApp: true, isNativeOverflowVisible: false, t0.AddMilliseconds(2500)));
        AssertEx.Equal(
            SystemTrayPeekAction.EndTaskbarPeek,
            sm.DecideToggle(isTaskbarHiddenByApp: true, isNativeOverflowVisible: true, t0.AddMilliseconds(2900)));
        AssertEx.Equal(SystemTrayPeekState.Idle, sm.State);

        // 2. External click dismissal ignores clicks inside tray/popup or trigger button, dismisses on outside click
        AssertEx.Equal(
            SystemTrayPeekAction.BeginTaskbarPeekAndOverflow,
            sm.DecideToggle(isTaskbarHiddenByApp: true, isNativeOverflowVisible: false, t0.AddMilliseconds(3300)));
        AssertEx.False(sm.NotifyExternalClick(t0.AddMilliseconds(3600), isClickInsideTrayOrPopup: true, isClickOnTriggerButton: false));
        AssertEx.False(sm.NotifyExternalClick(t0.AddMilliseconds(3650), isClickInsideTrayOrPopup: false, isClickOnTriggerButton: true));
        AssertEx.True(sm.NotifyExternalClick(t0.AddMilliseconds(3700), isClickInsideTrayOrPopup: false, isClickOnTriggerButton: false));
        AssertEx.Equal(SystemTrayPeekState.Idle, sm.State);

        // 3. Taskbar visible -> toggles OverflowOnly without taskbar Peek
        AssertEx.Equal(
            SystemTrayPeekAction.OpenOverflowOnly,
            sm.DecideToggle(isTaskbarHiddenByApp: false, isNativeOverflowVisible: false, t0.AddMilliseconds(4200)));
        AssertEx.Equal(SystemTrayPeekState.OverflowOnly, sm.State);
        AssertEx.False(sm.IsPeekingTaskbar);

        // Clicking again while in OverflowOnly closes overflow
        AssertEx.Equal(
            SystemTrayPeekAction.CloseOverflowOnly,
            sm.DecideToggle(isTaskbarHiddenByApp: false, isNativeOverflowVisible: true, t0.AddMilliseconds(4500)));
        AssertEx.Equal(SystemTrayPeekState.Idle, sm.State);
    }

    [TestFact]
    public void SystemTrayRecoveryCoordinator_HiddenTaskbar_OverflowCloseAndBlur_RehidesImmediatelyAndAt150ms400msAndRestoresDockTopmost()
    {
        var isTaskbarHidden = true;
        var monitorStarts = 0;
        var monitorStops = 0;
        var rehideCalls = 0;
        var restoreDockCalls = 0;
        var scheduled = new List<(int DelayMs, Action Callback)>();

        var sm = new SystemTrayPeekStateMachine(debounceMs: 250, openGraceMs: 700, externalBlurDelayMs: 220);
        var coordinator = new SystemTrayTaskbarRecoveryCoordinator(
            sm,
            isTaskbarHiddenByApp: () => isTaskbarHidden,
            startMonitoring: () => monitorStarts++,
            stopMonitoring: () => monitorStops++,
            rehideTaskbar: () => rehideCalls++,
            restorePrimaryDockTopmost: () => restoreDockCalls++,
            scheduleDelayed: (delayMs, cb) => scheduled.Add((delayMs, cb)));

        var t0 = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

        // 1. Taskbar hidden -> click Dock tray button -> enters PeekingTaskbar & starts short-lived monitor
        var openDecision = coordinator.HandleToggleClicked(isNativeOverflowVisible: false, t0);
        AssertEx.Equal(SystemTrayPeekAction.BeginTaskbarPeekAndOverflow, openDecision.Action);
        AssertEx.Equal(SystemTrayPeekState.PeekingTaskbar, coordinator.State);
        AssertEx.True(coordinator.IsMonitoringActive);
        AssertEx.Equal(1, monitorStarts);
        AssertEx.Equal(0, monitorStops);
        AssertEx.True(coordinator.CanWakeTaskbarForSession(openDecision.SessionGeneration));

        // 2. Overflow opens & gains focus -> stays active, no premature re-hide
        AssertEx.False(coordinator.HandleObservation(
            new SystemTrayPeekObservation(
                IsOverflowVisible: true,
                IsForegroundInTrayOrPopup: true,
                IsContextMenuOpen: false,
                IsCursorOverTaskbarOrOverflow: true,
                IsForegroundExternalWindow: false),
            t0.AddMilliseconds(80)));
        AssertEx.Equal(0, rehideCalls);
        AssertEx.Equal(0, restoreDockCalls);

        // 3. Overflow closes & focus moves to desktop/external window (even within 700ms grace period)
        //    -> immediately stops monitoring, re-hides taskbar + restores Dock Topmost at 0ms, and schedules 150ms & 400ms checks
        AssertEx.True(coordinator.HandleObservation(
            new SystemTrayPeekObservation(
                IsOverflowVisible: false,
                IsForegroundInTrayOrPopup: false,
                IsContextMenuOpen: false,
                IsCursorOverTaskbarOrOverflow: false,
                IsForegroundExternalWindow: true),
            t0.AddMilliseconds(320)));

        AssertEx.Equal(SystemTrayPeekState.Idle, coordinator.State);
        AssertEx.False(coordinator.IsMonitoringActive, "Short-lived monitor must stop immediately once overflow closes.");
        AssertEx.Equal(1, monitorStops);
        AssertEx.False(coordinator.CanWakeTaskbarForSession(openDecision.SessionGeneration), "Stale open session must not wake taskbar after dismissal.");
        AssertEx.Equal(1, rehideCalls, "Taskbar must re-hide immediately (0ms) on overflow dismissal.");
        AssertEx.Equal(1, restoreDockCalls, "Primary Dock Topmost Z-order must restore immediately (0ms).");
        AssertEx.Equal(2, scheduled.Count, "Must schedule exactly two anti-rebound follow-ups (150ms and 400ms).");
        AssertEx.Equal(150, scheduled[0].DelayMs);
        AssertEx.Equal(400, scheduled[1].DelayMs);

        // Execute 150ms and 400ms anti-rebound follow-ups
        scheduled[0].Callback();
        AssertEx.Equal(2, rehideCalls);
        AssertEx.Equal(2, restoreDockCalls);
        scheduled[1].Callback();
        AssertEx.Equal(3, rehideCalls);
        AssertEx.Equal(3, restoreDockCalls);
        scheduled.Clear();

        // 4. Win11 lingering overflow visible while focus moves to external window -> auto-dismisses after externalBlurDelayMs
        var secondOpen = coordinator.HandleToggleClicked(isNativeOverflowVisible: false, t0.AddMilliseconds(1000));
        AssertEx.Equal(SystemTrayPeekAction.BeginTaskbarPeekAndOverflow, secondOpen.Action);
        AssertEx.False(coordinator.HandleObservation(
            new SystemTrayPeekObservation(true, true, false, false, IsForegroundExternalWindow: false),
            t0.AddMilliseconds(1060)));
        AssertEx.False(coordinator.HandleObservation(
            new SystemTrayPeekObservation(true, false, false, false, IsForegroundExternalWindow: true),
            t0.AddMilliseconds(1200)));
        AssertEx.True(coordinator.HandleObservation(
            new SystemTrayPeekObservation(true, false, false, false, IsForegroundExternalWindow: true),
            t0.AddMilliseconds(1420)));
        AssertEx.False(coordinator.IsMonitoringActive);
        AssertEx.Equal(4, rehideCalls);
        AssertEx.Equal(4, restoreDockCalls);
        AssertEx.Equal(2, scheduled.Count);

        // 5. If user turns "Show System Taskbar" ON between 150ms and 400ms, the 400ms follow-up MUST NOT hide taskbar
        scheduled[0].Callback(); // 150ms fires while still hidden
        AssertEx.Equal(5, rehideCalls);
        isTaskbarHidden = false;
        coordinator.CancelPendingRecovery();
        scheduled[1].Callback(); // 400ms must be a no-op
        AssertEx.Equal(5, rehideCalls, "Pending 400ms anti-rebound check must not hide taskbar once user enabled showing it.");
        scheduled.Clear();

        // 6. External click dismissal when taskbar is hidden again triggers immediate + 150ms + 400ms recovery
        isTaskbarHidden = true;
        var thirdOpen = coordinator.HandleToggleClicked(isNativeOverflowVisible: false, t0.AddMilliseconds(2000));
        AssertEx.Equal(SystemTrayPeekAction.BeginTaskbarPeekAndOverflow, thirdOpen.Action);
        AssertEx.True(coordinator.HandleExternalClick(t0.AddMilliseconds(2250), isClickInsideTrayOrPopup: false, isClickOnTriggerButton: false));
        AssertEx.False(coordinator.IsMonitoringActive);
        AssertEx.Equal(6, rehideCalls);
        AssertEx.Equal(6, restoreDockCalls);
        AssertEx.Equal(2, scheduled.Count);

        // Opening tray again before 150ms cancels old anti-rebound callbacks
        var fourthOpen = coordinator.HandleToggleClicked(isNativeOverflowVisible: false, t0.AddMilliseconds(2600));
        AssertEx.Equal(SystemTrayPeekAction.BeginTaskbarPeekAndOverflow, fourthOpen.Action);
        scheduled[0].Callback();
        scheduled[1].Callback();
        AssertEx.Equal(6, rehideCalls, "Re-opening tray must invalidate prior session's pending anti-rebound checks.");

        // Second click toggle close -> TriggerPostCloseRecovery fires immediate + 150ms + 400ms
        scheduled.Clear();
        var closeDecision = coordinator.HandleToggleClicked(isNativeOverflowVisible: true, t0.AddMilliseconds(3000));
        AssertEx.Equal(SystemTrayPeekAction.EndTaskbarPeek, closeDecision.Action);
        AssertEx.False(coordinator.IsMonitoringActive);
        coordinator.TriggerPostCloseRecovery(closeDecision.SessionGeneration);
        AssertEx.Equal(7, rehideCalls);
        AssertEx.Equal(7, restoreDockCalls);
        AssertEx.Equal(2, scheduled.Count);
    }

    [TestFact]
    public void SystemTrayRecoveryCoordinator_VisibleTaskbar_NeverHidesTaskbarOrSchedulesAntiRebound()
    {
        var isTaskbarHidden = false;
        var monitorStarts = 0;
        var monitorStops = 0;
        var rehideCalls = 0;
        var restoreDockCalls = 0;
        var scheduled = new List<(int DelayMs, Action Callback)>();

        var sm = new SystemTrayPeekStateMachine(debounceMs: 250, openGraceMs: 700, externalBlurDelayMs: 220);
        var coordinator = new SystemTrayTaskbarRecoveryCoordinator(
            sm,
            isTaskbarHiddenByApp: () => isTaskbarHidden,
            startMonitoring: () => monitorStarts++,
            stopMonitoring: () => monitorStops++,
            rehideTaskbar: () => rehideCalls++,
            restorePrimaryDockTopmost: () => restoreDockCalls++,
            scheduleDelayed: (delayMs, cb) => scheduled.Add((delayMs, cb)));

        var t0 = new DateTime(2026, 12, 17, 11, 0, 0, DateTimeKind.Utc);

        // 1. User configured "Show System Taskbar" -> open tray enters OverflowOnly
        var openDecision = coordinator.HandleToggleClicked(isNativeOverflowVisible: false, t0);
        AssertEx.Equal(SystemTrayPeekAction.OpenOverflowOnly, openDecision.Action);
        AssertEx.Equal(SystemTrayPeekState.OverflowOnly, coordinator.State);
        AssertEx.True(coordinator.IsMonitoringActive);
        AssertEx.False(coordinator.CanWakeTaskbarForSession(openDecision.SessionGeneration));

        // 2. Overflow opens, then closes -> monitor stops cleanly, NEVER hides taskbar
        AssertEx.False(coordinator.HandleObservation(
            new SystemTrayPeekObservation(true, true, false, false, IsForegroundExternalWindow: false),
            t0.AddMilliseconds(60)));
        AssertEx.True(coordinator.HandleObservation(
            new SystemTrayPeekObservation(false, false, false, false, IsForegroundExternalWindow: true),
            t0.AddMilliseconds(260)));

        AssertEx.Equal(SystemTrayPeekState.Idle, coordinator.State);
        AssertEx.False(coordinator.IsMonitoringActive);
        AssertEx.Equal(1, monitorStarts);
        AssertEx.Equal(1, monitorStops);
        AssertEx.Equal(0, rehideCalls, "Visible taskbar mode must NEVER hide the native taskbar.");
        AssertEx.Equal(0, restoreDockCalls);
        AssertEx.Equal(0, scheduled.Count, "Visible taskbar mode must NOT schedule anti-rebound hide timers.");

        // 3. External click & second-click toggle close in visible taskbar mode also never hide taskbar
        var secondOpen = coordinator.HandleToggleClicked(isNativeOverflowVisible: false, t0.AddMilliseconds(700));
        AssertEx.Equal(SystemTrayPeekAction.OpenOverflowOnly, secondOpen.Action);
        AssertEx.True(coordinator.HandleExternalClick(t0.AddMilliseconds(950), isClickInsideTrayOrPopup: false, isClickOnTriggerButton: false));
        AssertEx.Equal(0, rehideCalls);
        AssertEx.Equal(0, scheduled.Count);

        var thirdOpen = coordinator.HandleToggleClicked(isNativeOverflowVisible: false, t0.AddMilliseconds(1400));
        AssertEx.Equal(SystemTrayPeekAction.OpenOverflowOnly, thirdOpen.Action);
        var closeDecision = coordinator.HandleToggleClicked(isNativeOverflowVisible: true, t0.AddMilliseconds(1600));
        AssertEx.Equal(SystemTrayPeekAction.CloseOverflowOnly, closeDecision.Action);
        coordinator.TriggerPostCloseRecovery(closeDecision.SessionGeneration);
        AssertEx.Equal(0, rehideCalls);
        AssertEx.Equal(0, scheduled.Count);
    }

    [TestFact]
    public void SystemTrayOverflowPlacement_AnchorsToClickedMonitorAcrossMixedDpiAndNegativeCoords()
    {
        var rightSecondary = new DisplayMonitorInfo(
            @"\.\DISPLAY2",
            2,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(2560, 0, 4480, 1080),
            WorkingAreaPx: new PhysicalRect(2560, 0, 4480, 1032),
            DpiScaleX: 1.0,
            DpiScaleY: 1.0);

        // Clicked tray button near bottom-center of external monitor (auto-hide taskbar ON)
        var triggerOnSecondary = new PhysicalRect(3500, 1012, 3536, 1048);
        var posSecondary = SystemTrayPeekStateMachine.CalculateOverflowPlacement(
            new SystemTrayOverflowAnchor(triggerOnSecondary, rightSecondary, DockEdge.Bottom, AutoHideSystemTaskbar: true),
            popupWidthPx: 220,
            popupHeightPx: 140);

        AssertEx.True(posSecondary.X >= rightSecondary.BoundsPx.Left && posSecondary.X + 220 <= rightSecondary.BoundsPx.Right,
            "Overflow X must stay inside the clicked external monitor.");
        AssertEx.Equal(3518 - 110, posSecondary.X, "Overflow must center over the clicked tray button.");
        AssertEx.Equal(1012 - 10 - 140, posSecondary.Y, "Overflow must open above the bottom Dock button.");

        // Negative-coordinate left secondary monitor with 150% DPI & corner clamping
        var leftSecondary = new DisplayMonitorInfo(
            @"\.\DISPLAY3",
            3,
            IsPrimary: false,
            BoundsPx: new PhysicalRect(-1920, 0, 0, 1080),
            WorkingAreaPx: new PhysicalRect(-1920, 0, 0, 1020),
            DpiScaleX: 1.5,
            DpiScaleY: 1.5);

        var triggerNearRightEdge = new PhysicalRect(-48, 960, -12, 996);
        var posClamped = SystemTrayPeekStateMachine.CalculateOverflowPlacement(
            new SystemTrayOverflowAnchor(triggerNearRightEdge, leftSecondary, DockEdge.Bottom, AutoHideSystemTaskbar: false),
            popupWidthPx: 240,
            popupHeightPx: 160);

        // 8 * 1.5 = 12px margin from right edge (0)
        AssertEx.Equal(-12 - 240, posClamped.X, "Overflow near monitor right edge must clamp cleanly inside negative monitor.");
        AssertEx.Equal(960 - 15 - 160, posClamped.Y, "Overflow gap must scale with monitor DPI.");

        // Top / Left / Right Dock edges
        var topPos = SystemTrayPeekStateMachine.CalculateOverflowPlacement(
            new SystemTrayOverflowAnchor(new PhysicalRect(3500, 20, 3536, 56), rightSecondary, DockEdge.Top, AutoHideSystemTaskbar: true),
            popupWidthPx: 200,
            popupHeightPx: 120);
        AssertEx.Equal(56 + 10, topPos.Y, "Top Dock must place overflow below trigger button.");

        var leftPos = SystemTrayPeekStateMachine.CalculateOverflowPlacement(
            new SystemTrayOverflowAnchor(new PhysicalRect(2572, 500, 2608, 536), rightSecondary, DockEdge.Left, AutoHideSystemTaskbar: true),
            popupWidthPx: 200,
            popupHeightPx: 120);
        AssertEx.Equal(2608 + 10, leftPos.X, "Left Dock must place overflow to the right of trigger button.");

        var rightPos = SystemTrayPeekStateMachine.CalculateOverflowPlacement(
            new SystemTrayOverflowAnchor(new PhysicalRect(4432, 500, 4468, 536), rightSecondary, DockEdge.Right, AutoHideSystemTaskbar: true),
            popupWidthPx: 200,
            popupHeightPx: 120);
        AssertEx.Equal(4432 - 10 - 200, rightPos.X, "Right Dock must place overflow to the left of trigger button.");
    }

    [TestFact]
    public void DockConfig_ShowSystemTrayButton_DefaultsTruePersistsAndUpdatesLayoutWidth()
    {
        var defaultConfig = FirstRunInitializer.CreateDefaultConfig(1920, 1080);
        AssertEx.True(defaultConfig.Dock.ShowSystemTrayButton, "ShowSystemTrayButton must default to true.");

        var twoSystemIcons = DockLayoutMetrics.CalculateConstrained(
            requestedDockScale: 1.0,
            requestedMaxMagnificationScale: 1.42,
            enableMagnification: true,
            baseMagnificationRadius: 130.0,
            dockEdge: DockEdge.Bottom,
            workAreaDipWidth: 1920,
            workAreaDipHeight: 1040,
            pinnedCount: 6,
            runningCount: 2,
            showClock: true,
            quickToolCount: 3,
            systemIconCount: 2);

        var threeSystemIcons = DockLayoutMetrics.CalculateConstrained(
            requestedDockScale: 1.0,
            requestedMaxMagnificationScale: 1.42,
            enableMagnification: true,
            baseMagnificationRadius: 130.0,
            dockEdge: DockEdge.Bottom,
            workAreaDipWidth: 1920,
            workAreaDipHeight: 1040,
            pinnedCount: 6,
            runningCount: 2,
            showClock: true,
            quickToolCount: 3,
            systemIconCount: 3);

        AssertEx.True(threeSystemIcons.EstimatedPillLengthDip > twoSystemIcons.EstimatedPillLengthDip);
        AssertEx.True(threeSystemIcons.EstimatedPillLengthDip <= threeSystemIcons.MaxAllowedPillLengthDip);

        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            defaultConfig.Dock.ShowSystemTrayButton = false;
            svc.Save(defaultConfig);

            var reloaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.False(reloaded.Dock.ShowSystemTrayButton);

            // Legacy JSON missing showSystemTrayButton must default cleanly to true
            File.WriteAllText(
                svc.ConfigFilePath,
                """{ "schemaVersion": 2, "showDock": true, "dock": { "showDockClock": true } }""");
            var legacy = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.True(legacy.Dock.ShowSystemTrayButton);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class StubFullscreenMonitor : IFullscreenMonitor
    {
        public event EventHandler<bool>? FullscreenStateChanged { add { } remove { } }
        public event EventHandler<IReadOnlySet<nint>>? FullscreenMonitorsChanged { add { } remove { } }

        public bool IsFullscreenActive => FullscreenMonitorHandles.Count > 0;
        public IReadOnlySet<nint> FullscreenMonitorHandles => _handles;
        private readonly HashSet<nint> _handles = [];

        public List<bool> SetEnabledCalls { get; } = [];
        public int RefreshNowCallCount { get; private set; }
        public int LastZoneCount { get; private set; }

        public bool IsMonitorFullscreen(nint monitorHandle) => _handles.Contains(monitorHandle);

        public void UpdateDockZones(IReadOnlyList<DockMonitorZone> zones) => LastZoneCount = zones.Count;

        public void SetEnabled(bool enabled)
        {
            SetEnabledCalls.Add(enabled);
            if (!enabled)
                _handles.Clear();
        }

        public void RefreshNow() => RefreshNowCallCount++;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    [TestFact]
    public void SmartAutoHideCoordinator_TogglesConfigPersistsSyncsMonitorAndPreservesActiveOverlaySafety()
    {
        // 1. Subtitle switching for both Chinese default/localized and English localized strings
        AssertEx.Equal("窗口重叠或全屏时隐藏", SmartAutoHideCoordinator.ResolveSubtitle(true));
        AssertEx.Equal("始终显示底部 Dock", SmartAutoHideCoordinator.ResolveSubtitle(false));
        AssertEx.Equal(
            "Hide on overlap or fullscreen",
            SmartAutoHideCoordinator.ResolveSubtitle(true, "Hide on overlap or fullscreen", "Always show Dock"));
        AssertEx.Equal(
            "Always show Dock",
            SmartAutoHideCoordinator.ResolveSubtitle(false, "Hide on overlap or fullscreen", "Always show Dock"));

        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridSmartAutoHide_" + Guid.NewGuid().ToString("N"));
        try
        {
            var configSvc = new ConfigService(tempDir);
            var config = FirstRunInitializer.CreateDefaultConfig(1920, 1080);
            config.ShowDock = true;
            config.Dock.Enabled = true;
            config.Dock.AutoHideOnFullscreen = false;

            using var monitor = new StubFullscreenMonitor();
            DockMonitorZone[] zones =
            [
                new(
                    MonitorHandle: 101,
                    MonitorBoundsPx: new PhysicalRect(0, 0, 1920, 1080),
                    DockBoundsPx: new PhysicalRect(660, 1004, 1260, 1072))
            ];

            // 2. Toggle OFF -> ON while Control Center is open (hasActiveOverlayOnTargetDock = true)
            var enableResult = SmartAutoHideCoordinator.ApplyToggle(
                config,
                monitor,
                zones,
                configSvc.Save,
                enabled: true,
                hasActiveOverlayOnTargetDock: true);

            AssertEx.True(enableResult.IsEnabled);
            AssertEx.True(enableResult.MonitorEnabled);
            AssertEx.True(enableResult.RequestedMonitorRefresh);
            AssertEx.False(enableResult.ShouldRestoreHiddenDocks);
            AssertEx.True(enableResult.ShouldDeferDockHideForActiveOverlay);
            AssertEx.True(config.Dock.AutoHideOnFullscreen);
            AssertEx.Equal(1, monitor.SetEnabledCalls.Count);
            AssertEx.True(monitor.SetEnabledCalls[0]);
            AssertEx.Equal(1, monitor.RefreshNowCallCount);
            AssertEx.Equal(1, monitor.LastZoneCount);

            // Persisted JSON reuses existing autoHideOnFullscreen field
            var reloadedOn = configSvc.LoadOrCreate(() => new AppConfig());
            AssertEx.True(reloadedOn.Dock.AutoHideOnFullscreen);

            // ActiveOverlay safety: Dock stays TemporarilyRevealed while Control Center is open,
            // then hides cleanly once Control Center closes and cursor leaves Dock
            var revealSm = new DockEdgeRevealStateMachine(revealDwellMs: 135, hideDelayMs: 250);
            AssertEx.True(SmartAutoHideCoordinator.ShouldDeferHideForActiveOverlay(shouldHideForFullscreen: true, hasActiveOverlay: true));
            revealSm.HoldTemporarilyRevealed();
            AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, revealSm.State);

            var stepWhileOpen = revealSm.Update(
                nowMs: 1000,
                isFullscreenHiddenActive: true,
                revealOnBottomEdgeEnabled: true,
                isCursorAtBottomEdge: false,
                isCursorInsideDock: false,
                hasOpenInteractiveOverlay: true);
            AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, stepWhileOpen.State);
            AssertEx.False(stepWhileOpen.StateChanged);

            // Control Center closes -> after 250ms leave delay, Dock auto-hides cleanly
            var stepDismissStart = revealSm.Update(1100, true, true, false, false, hasOpenInteractiveOverlay: false);
            AssertEx.Equal(DockEdgeRevealVisualState.TemporarilyRevealed, stepDismissStart.State);
            var stepDismissDone = revealSm.Update(1360, true, true, false, false, hasOpenInteractiveOverlay: false);
            AssertEx.Equal(DockEdgeRevealVisualState.FullscreenHidden, stepDismissDone.State);
            AssertEx.True(stepDismissDone.StateChanged);

            // 3. Toggle ON -> OFF while Dock was hidden: disables monitor without RefreshNow and restores Dock
            var disableResult = SmartAutoHideCoordinator.ApplyToggle(
                config,
                monitor,
                zones,
                configSvc.Save,
                enabled: false,
                hasActiveOverlayOnTargetDock: true);

            AssertEx.False(disableResult.IsEnabled);
            AssertEx.False(disableResult.MonitorEnabled);
            AssertEx.False(disableResult.RequestedMonitorRefresh);
            AssertEx.True(disableResult.ShouldRestoreHiddenDocks);
            AssertEx.False(disableResult.ShouldDeferDockHideForActiveOverlay);
            AssertEx.False(config.Dock.AutoHideOnFullscreen);
            AssertEx.Equal(2, monitor.SetEnabledCalls.Count);
            AssertEx.False(monitor.SetEnabledCalls[1]);
            AssertEx.Equal(1, monitor.RefreshNowCallCount, "Disabling Smart Auto-Hide must not trigger RefreshNow.");

            var reloadedOff = configSvc.LoadOrCreate(() => new AppConfig());
            AssertEx.False(reloadedOff.Dock.AutoHideOnFullscreen);

            // State machine immediately returns to Normal when isFullscreenHiddenActive becomes false
            var stepRestored = revealSm.Update(1400, isFullscreenHiddenActive: false, true, false, false, false);
            AssertEx.Equal(DockEdgeRevealVisualState.Normal, stepRestored.State);
            AssertEx.True(stepRestored.StateChanged);

            // 4. Taller Control Center height (with Smart Auto-Hide strip + Brightness + Volume) stays above Dock without clipping
            var workDip = new DipRect(0, 0, 1920, 1040);
            var dockPillDip = new DipRect(600, 964, 1320, 1030);
            var ccBtnDip = new DipRect(1220, 974, 1258, 1020);
            const double tallerPopupH = 408.0;
            var (_, topDip) = ControlCenterToggleGuard.ComputeAnchoredDipPosition(
                workDip, dockPillDip, ccBtnDip, DockEdge.Bottom, 276.0, tallerPopupH);
            AssertEx.True(topDip >= workDip.Top + 8.0, "Taller Control Center must remain inside top work area.");
            AssertEx.True(topDip + tallerPopupH <= dockPillDip.Top - 10.0 + 0.5, "Taller Control Center must not overlap the Dock.");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestFact]
    public void DwmBackdropService_ComputeAcrylicPopupStyle_ClearsSysMenuAndPreservesCaption()
    {
        var initial = (nint)(NativeMethods.WS_CAPTION | NativeMethods.WS_SYSMENU | NativeMethods.WS_MINIMIZEBOX);
        var updated = DwmBackdropService.ComputeAcrylicPopupStyle(initial);

        AssertEx.True((updated & NativeMethods.WS_SYSMENU) == 0, "Acrylic popup must strip WS_SYSMENU so no native close button appears.");
        AssertEx.True((updated & NativeMethods.WS_CAPTION) == NativeMethods.WS_CAPTION, "Acrylic popup must preserve WS_CAPTION so Win11 DWMSBT_TRANSIENTWINDOW stays active.");
        AssertEx.True((updated & NativeMethods.WS_MINIMIZEBOX) != 0, "Unrelated window styles must be preserved.");
        AssertEx.Equal(updated, DwmBackdropService.ComputeAcrylicPopupStyle(updated), "ComputeAcrylicPopupStyle must be idempotent.");
    }

    [TestFact]
    public void DwmBackdropService_ComputeAcrylicPopupExStyle_ClearsLayeredAndAppWindowAndSetsToolWindow()
    {
        var initial = (nint)(NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_APPWINDOW | NativeMethods.WS_EX_LAYERED);
        var updated = DwmBackdropService.ComputeAcrylicPopupExStyle(initial);

        AssertEx.True((updated & NativeMethods.WS_EX_TOOLWINDOW) != 0, "Acrylic popup must set WS_EX_TOOLWINDOW.");
        AssertEx.True((updated & NativeMethods.WS_EX_APPWINDOW) == 0, "Acrylic popup must clear WS_EX_APPWINDOW.");
        AssertEx.True((updated & NativeMethods.WS_EX_LAYERED) == 0, "Acrylic popup must clear WS_EX_LAYERED so Win11 DWMSBT_TRANSIENTWINDOW stays translucent.");
        AssertEx.True((updated & NativeMethods.WS_EX_TOPMOST) != 0, "Unrelated extended styles such as WS_EX_TOPMOST must be preserved.");
        AssertEx.Equal(updated, DwmBackdropService.ComputeAcrylicPopupExStyle(updated), "ComputeAcrylicPopupExStyle must be idempotent.");
    }

    [TestFact]
    public void DwmBackdropService_ComputeLayeredPopupExStyle_SetsToolWindowClearsAppWindowAndPreservesLayered()
    {
        var initial = (nint)(NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_APPWINDOW | NativeMethods.WS_EX_LAYERED);
        var updated = DwmBackdropService.ComputeLayeredPopupExStyle(initial);

        AssertEx.True((updated & NativeMethods.WS_EX_TOOLWINDOW) != 0, "Layered Win10 Start panel must set WS_EX_TOOLWINDOW so it stays out of Alt+Tab.");
        AssertEx.True((updated & NativeMethods.WS_EX_APPWINDOW) == 0, "Layered Win10 Start panel must clear WS_EX_APPWINDOW.");
        AssertEx.True((updated & NativeMethods.WS_EX_LAYERED) != 0, "Layered popup must preserve WS_EX_LAYERED for AllowsTransparency=True.");
        AssertEx.True((updated & NativeMethods.WS_EX_NOACTIVATE) == 0, "Start panel must not set WS_EX_NOACTIVATE so SearchBox can focus.");
        AssertEx.True((updated & NativeMethods.WS_EX_TOPMOST) != 0, "Unrelated extended styles such as WS_EX_TOPMOST must be preserved.");
        AssertEx.Equal(updated, DwmBackdropService.ComputeLayeredPopupExStyle(updated), "ComputeLayeredPopupExStyle must be idempotent.");
    }
}
