using System.Net.NetworkInformation;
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

        // Bottom Dock on primary monitor dodges; secondary monitors and non-bottom edges do NOT dodge
        AssertEx.True(SystemTrayPeekStateMachine.ShouldDockDodgeForTrayPeek(DockEdge.Bottom, isPrimaryMonitor: true, isPeekingTaskbar: true));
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
}
