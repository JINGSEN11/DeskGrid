using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.Tests;

public sealed class CustomSystemTrayTests
{
    [TestFact]
    public void KnownFolderPathExpander_ExpandsGuidPrefixesAndHandlesEdgeCases()
    {
        var programFilesGuid = new Guid("6D809377-6AF0-444B-8957-A3773F02200E");
        var system32Guid = new Guid("1AC14E77-02E7-4E5D-B744-2EB1AE5198B7");

        string? Resolver(Guid g) =>
            g == programFilesGuid ? @"C:\Program Files" :
            g == system32Guid ? @"C:\Windows\System32" :
            null;

        var expandedStore = KnownFolderPathExpander.Expand(
            "{6D809377-6AF0-444B-8957-A3773F02200E}\\WindowsApps\\Snipaste\\snipaste.exe",
            Resolver);
        AssertEx.Equal(@"C:\Program Files\WindowsApps\Snipaste\snipaste.exe", expandedStore);

        var expandedSys = KnownFolderPathExpander.Expand(
            "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\SecurityHealthSystray.exe",
            Resolver);
        AssertEx.Equal(@"C:\Windows\System32\SecurityHealthSystray.exe", expandedSys);

        AssertEx.Equal(@"D:\Apps\Weixin\Weixin.exe", KnownFolderPathExpander.Expand(@"D:\Apps\Weixin\Weixin.exe", Resolver));
        AssertEx.Equal("{00000000-0000-0000-0000-000000000000}\\Unknown.exe",
            KnownFolderPathExpander.Expand("{00000000-0000-0000-0000-000000000000}\\Unknown.exe", Resolver));
        AssertEx.Equal(string.Empty, KnownFolderPathExpander.Expand("   ", Resolver));
    }

    [TestFact]
    public void SystemTrayCatalogMatcher_EnforcesPriorityOrderAcrossTooltipExeMetadataAndBuiltInRules()
    {
        var settings = new[]
        {
            new NotifyIconSettingRecord("s1", @"D:\Apps\Steam\steam.exe", @"D:\Apps\Steam\steam.exe", "Steam", "", 1, true, "Steam", "Steam Client"),
            new NotifyIconSettingRecord("s2", @"D:\Apps\QQ\QQ.exe", @"D:\Apps\QQ\QQ.exe", "", "", 1, true, "QQ", "QQ"),
            new NotifyIconSettingRecord("s3", @"D:\Apps\FlClash\FlClash.exe", @"D:\Apps\FlClash\FlClash.exe", "ЀЀЀЀЀЀЀЀЀЀ", "", -1, true, "speclash", "FlClash"),
            new NotifyIconSettingRecord("s4", @"C:\Program Files\Tailscale\tailscale-ipn.exe", @"C:\Program Files\Tailscale\tailscale-ipn.exe", "", "", -1, true, "Tailscale", "Tailscale GUI client"),
            new NotifyIconSettingRecord("s5", @"D:\Apps\IDEA\idea64.exe", @"D:\Apps\IDEA\idea64.exe", "", "", -1, true, "IntelliJ IDEA", "IntelliJ IDEA (GUI launcher)"),
            new NotifyIconSettingRecord("s6", @"C:\Windows\System32\DriverStore\NVDisplay.Container.exe", @"C:\Windows\System32\DriverStore\NVDisplay.Container.exe", "", "NVIDIA Corporation", -1, true),
            new NotifyIconSettingRecord("s7", @"C:\Program Files\Lenovo\LZTray.exe", @"C:\Program Files\Lenovo\LZTray.exe", "", "Lenovo", -1, true, "联想 Legion Zone", "联想 Legion Zone 托盘"),
            new NotifyIconSettingRecord("s8", @"C:\Windows\System32\SecurityHealthSystray.exe", @"C:\Windows\System32\SecurityHealthSystray.exe", "", "", -1, true, "Microsoft® Windows® Operating System", "Windows Security notification icon"),
            new NotifyIconSettingRecord("s9", @"D:\Apps\CloudMusic\cloudmusic.exe", @"D:\Apps\CloudMusic\cloudmusic.exe", "网易云音乐", "", -1, true, "NetEase Cloud Music", "NetEase Cloud Music")
        };

        var running = new[]
        {
            new RunningProcessSnapshot(1001, "steam", @"D:\Apps\Steam\steam.exe", "Steam", "Steam Client"),
            new RunningProcessSnapshot(1002, "QQ", @"D:\Apps\QQ\QQ.exe", "QQ", "QQ"),
            new RunningProcessSnapshot(1003, "FlClash", @"D:\Apps\FlClash\FlClash.exe", "speclash", "FlClash"),
            new RunningProcessSnapshot(1004, "tailscale-ipn", @"C:\Program Files\Tailscale\tailscale-ipn.exe", "Tailscale", "Tailscale GUI client"),
            new RunningProcessSnapshot(1005, "idea64", @"D:\Apps\IDEA\idea64.exe", "IntelliJ IDEA", "IntelliJ IDEA (GUI launcher)"),
            new RunningProcessSnapshot(1006, "NVDisplay.Container", @"C:\Windows\System32\DriverStore\NVDisplay.Container.exe"),
            new RunningProcessSnapshot(1007, "LZTray", @"C:\Program Files\Lenovo\LZTray.exe", "联想 Legion Zone", "联想 Legion Zone 托盘"),
            new RunningProcessSnapshot(1008, "SecurityHealthSystray", @"C:\Windows\System32\SecurityHealthSystray.exe", "Microsoft® Windows® Operating System", "Windows Security notification icon"),
            new RunningProcessSnapshot(1009, "cloudmusic", @"D:\Apps\CloudMusic\cloudmusic.exe", "NetEase Cloud Music", "NetEase Cloud Music")
        };

        // 1. Exact tooltip
        var steamExact = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("k1", "Steam", "Steam", TrayItemZone.Pinned, 0),
            settings,
            running);
        AssertEx.Equal(TrayMatchSource.ExactTooltip, steamExact.MatchSource);
        AssertEx.Equal(1001, steamExact.MatchedProcessId);

        // 2. Substring tooltip (dynamic music title)
        var musicDynamic = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("k2", "网易云音乐 空の箱", "网易云音乐 空の箱", TrayItemZone.Overflow, 1),
            settings,
            running);
        AssertEx.Equal(TrayMatchSource.SubstringTooltip, musicDynamic.MatchSource);
        AssertEx.Equal(1009, musicDynamic.MatchedProcessId);

        // 3. Executable name (short token QQ with boundary check, and FlClash with corrupted registry tip ignored)
        var qqMatch = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("k3", " QQ: 1095027769\n声音: 关闭", "QQ: 1095027769", TrayItemZone.Pinned, 2),
            settings,
            running);
        AssertEx.Equal(TrayMatchSource.ExecutableName, qqMatch.MatchSource);
        AssertEx.Equal(1002, qqMatch.MatchedProcessId);

        var clashMatch = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("k4", "궅젨ȉ FlClash", "궅젨ȉ FlClash", TrayItemZone.Overflow, 3),
            settings,
            running);
        AssertEx.Equal(TrayMatchSource.ExecutableName, clashMatch.MatchSource);
        AssertEx.Equal(1003, clashMatch.MatchedProcessId);

        // 4. Process / FileVersionInfo metadata (ProductName, FileDescription, Publisher brand token)
        var tailscaleMatch = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("k5", "Tailscale: Connected. Click for options.", "Tailscale: Connected. Click for options.", TrayItemZone.Overflow, 4),
            settings,
            running);
        AssertEx.Equal(TrayMatchSource.ProcessMetadata, tailscaleMatch.MatchSource);
        AssertEx.Equal(1004, tailscaleMatch.MatchedProcessId);

        var ideaMatch = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("k6", "IntelliJ IDEA 2026.2.3", "IntelliJ IDEA 2026.2.3", TrayItemZone.Overflow, 5),
            settings,
            running);
        AssertEx.Equal(TrayMatchSource.ProcessMetadata, ideaMatch.MatchSource);
        AssertEx.Equal(1005, ideaMatch.MatchedProcessId);

        var nvidiaMatch = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("k7", "NVIDIA GeForce RTX 4060 Laptop GPU", "NVIDIA GeForce RTX 4060 Laptop GPU", TrayItemZone.Overflow, 6),
            settings,
            running);
        AssertEx.Equal(TrayMatchSource.ProcessMetadata, nvidiaMatch.MatchSource);
        AssertEx.Equal(1006, nvidiaMatch.MatchedProcessId);

        var legionMatch = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("k8", "Legion Zone", "Legion Zone", TrayItemZone.Overflow, 7),
            settings,
            running);
        AssertEx.Equal(TrayMatchSource.ProcessMetadata, legionMatch.MatchSource);
        AssertEx.Equal(1007, legionMatch.MatchedProcessId);

        var securityMatch = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("k9", "Windows Security - No actions needed.", "Windows Security - No actions needed.", TrayItemZone.Overflow, 8),
            settings,
            running);
        AssertEx.Equal(TrayMatchSource.ProcessMetadata, securityMatch.MatchSource);
        AssertEx.Equal(1008, securityMatch.MatchedProcessId);

        // 5. Built-in Windows system rule
        var btMatch = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("k10", "Bluetooth Devices", "Bluetooth Devices", TrayItemZone.Overflow, 9),
            settings,
            running);
        AssertEx.Equal(TrayMatchSource.BuiltInSystemRule, btMatch.MatchSource);
        AssertEx.Equal("\uE702", btMatch.BuiltInGlyph);

        // 6. Unidentifiable dynamic tooltip degrades safely to None (no false match on QQ/etc.)
        var genericSync = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("k11", " 同步成功", "同步成功", TrayItemZone.Overflow, 10),
            settings,
            running);
        AssertEx.Equal(TrayMatchSource.None, genericSync.MatchSource);
    }

    [TestFact]
    public void SystemTrayCatalogMatcher_ColdStartInferredItems_DeduplicatesPinnedAndExcludesSystemHosts()
    {
        var alreadyMatched = new[]
        {
            new MatchedTrayItemMetadata(null, @"D:\Apps\Weixin\Weixin.exe", 2001, "Weixin", TrayMatchSource.ExecutableName)
        };

        var settings = new[]
        {
            new NotifyIconSettingRecord("r1", @"C:\Windows\explorer.exe", @"C:\Windows\explorer.exe", "", "Microsoft", -1, true),
            new NotifyIconSettingRecord("r2", @"D:\Apps\Weixin\Weixin.exe", @"D:\Apps\Weixin\Weixin.exe", "Weixin", "", 1, true),
            new NotifyIconSettingRecord("r3", @"D:\Apps\Everything\Everything.exe", @"D:\Apps\Everything\Everything.exe", "Everything", "", -1, true, "Everything"),
            new NotifyIconSettingRecord("r4", @"D:\Apps\FlClash\FlClash.exe", @"D:\Apps\FlClash\FlClash.exe", "ЀЀЀЀЀЀЀЀ", "", -1, true, "FlClash"),
            new NotifyIconSettingRecord("r5", @"D:\Apps\StoppedApp\Stopped.exe", @"D:\Apps\StoppedApp\Stopped.exe", "Stopped", "", -1, true)
        };

        var running = new[]
        {
            new RunningProcessSnapshot(100, "explorer", @"C:\Windows\explorer.exe"),
            new RunningProcessSnapshot(2001, "Weixin", @"D:\Apps\Weixin\Weixin.exe"),
            new RunningProcessSnapshot(2002, "Everything", @"D:\Apps\Everything\Everything.exe", "Everything"),
            new RunningProcessSnapshot(2003, "FlClash", @"D:\Apps\FlClash\FlClash.exe", "FlClash")
        };

        var inferred = SystemTrayCatalogMatcher.BuildColdStartInferredItems(alreadyMatched, settings, running);
        AssertEx.Equal(2, inferred.Count, "Should exclude explorer.exe, already-matched Weixin, and non-running StoppedApp.");
        AssertEx.Equal(TrayItemZone.Inferred, inferred[0].Raw.Zone);
        AssertEx.Equal("Everything", inferred[0].Raw.DisplayTitle);
        AssertEx.Equal("FlClash", inferred[1].Raw.DisplayTitle, "Corrupted registry tip must fall back to clean ProductName.");
    }

    [TestFact]
    public void TrayPopupAnchorCalculator_AnchorsCenteredAboveButtonAcrossMultiMonitorNegativeCoordsAndAllEdges()
    {
        // Secondary monitor to the left (negative DIP coordinates) with bottom Dock
        var secondaryWork = new DipRect(-1920, 0, 0, 1080);
        var secondaryPill = new DipRect(-1300, 1012, -620, 1072);
        var secondaryTrayBtn = new DipRect(-700, 1022, -668, 1054);

        var (secLeft, secTop) = TrayPopupAnchorCalculator.ComputeAnchoredDipPosition(
            secondaryWork,
            secondaryPill,
            secondaryTrayBtn,
            DockEdge.Bottom,
            popupWidthDip: 268,
            popupHeightDip: 180,
            marginDip: 8,
            gapDip: 10);

        AssertEx.Equal(-818.0, secLeft, "Should center horizontally above clicked button (-684 - 134 = -818).");
        AssertEx.Equal(822.0, secTop, "Should sit strictly above DockPill with 10 DIP gap (1012 - 180 - 10 = 822).");
        AssertEx.True(secLeft >= secondaryWork.Left + 8 && secLeft + 268 <= secondaryWork.Right - 8);
        AssertEx.True(secTop + 180 <= secondaryPill.Top - 10);

        // Near right edge clamping on primary monitor
        var primaryWork = new DipRect(0, 0, 1920, 1040);
        var rightEdgePill = new DipRect(1500, 976, 1910, 1032);
        var rightEdgeBtn = new DipRect(1870, 986, 1902, 1018);

        var (clampedLeft, clampedTop) = TrayPopupAnchorCalculator.ComputeAnchoredDipPosition(
            primaryWork,
            rightEdgePill,
            rightEdgeBtn,
            DockEdge.Bottom,
            popupWidthDip: 268,
            popupHeightDip: 200);

        AssertEx.Equal(1644.0, clampedLeft, "Must clamp inside primary monitor right margin (1920 - 268 - 8 = 1644).");
        AssertEx.Equal(766.0, clampedTop);

        // Top, Left, and Right Dock edges never overlap DockPill
        var topPill = new DipRect(600, 8, 1320, 68);
        var topBtn = new DipRect(1260, 18, 1292, 50);
        var (_, topEdgeY) = TrayPopupAnchorCalculator.ComputeAnchoredDipPosition(primaryWork, topPill, topBtn, DockEdge.Top, 268, 180);
        AssertEx.Equal(78.0, topEdgeY);

        var leftPill = new DipRect(8, 220, 68, 820);
        var leftBtn = new DipRect(18, 760, 50, 792);
        var (leftEdgeX, _) = TrayPopupAnchorCalculator.ComputeAnchoredDipPosition(primaryWork, leftPill, leftBtn, DockEdge.Left, 268, 180);
        AssertEx.Equal(78.0, leftEdgeX);

        var rightPill = new DipRect(1852, 220, 1912, 820);
        var rightBtn = new DipRect(1870, 760, 1902, 792);
        var (rightEdgeX, _) = TrayPopupAnchorCalculator.ComputeAnchoredDipPosition(primaryWork, rightPill, rightBtn, DockEdge.Right, 268, 180);
        AssertEx.Equal(1574.0, rightEdgeX);
    }

    [TestFact]
    public void SystemProcessSafetyGuard_BlocksExplorerCriticalSystemAndSelfProcessesWhileAllowingUserApps()
    {
        const int selfPid = 4242;

        AssertEx.False(SystemProcessSafetyGuard.CanSafelyTerminateProcess("explorer", @"C:\Windows\explorer.exe", 10844, selfPid));
        AssertEx.False(SystemProcessSafetyGuard.CanSafelyTerminateProcess("Explorer.exe", null, 10844, selfPid));
        AssertEx.False(SystemProcessSafetyGuard.CanSafelyTerminateProcess("dwm", @"C:\Windows\System32\dwm.exe", 900, selfPid));
        AssertEx.False(SystemProcessSafetyGuard.CanSafelyTerminateProcess("csrss", null, 500, selfPid));
        AssertEx.False(SystemProcessSafetyGuard.CanSafelyTerminateProcess("lsass", null, 600, selfPid));
        AssertEx.False(SystemProcessSafetyGuard.CanSafelyTerminateProcess("svchost", null, 1200, selfPid));
        AssertEx.False(SystemProcessSafetyGuard.CanSafelyTerminateProcess("SecurityHealthSystray", @"C:\Windows\System32\SecurityHealthSystray.exe", 3300, selfPid));
        AssertEx.False(SystemProcessSafetyGuard.CanSafelyTerminateProcess("DeskGrid", @"D:\DeskGrid.exe", 9999, selfPid));
        AssertEx.False(SystemProcessSafetyGuard.CanSafelyTerminateProcess("Weixin", @"D:\Weixin.exe", selfPid, selfPid), "Must never allow killing own PID.");
        AssertEx.False(SystemProcessSafetyGuard.CanSafelyTerminateProcess("System", null, 4, selfPid));

        AssertEx.True(SystemProcessSafetyGuard.CanSafelyTerminateProcess("Weixin", @"D:\Apps\Weixin\Weixin.exe", 7001, selfPid));
        AssertEx.True(SystemProcessSafetyGuard.CanSafelyTerminateProcess("FlClash.exe", @"D:\Apps\FlClash\FlClash.exe", 7002, selfPid));
        AssertEx.True(SystemProcessSafetyGuard.CanSafelyTerminateProcess(null, @"D:\Apps\Everything\Everything.exe", 7003, selfPid));
    }

    [TestFact]
    public void PopupLifecycleGuard_EnforcesIdempotentPermanentCloseAndContextMenuDeactivationSuppression()
    {
        var guard = new PopupLifecycleGuard();
        var t0 = new DateTime(2026, 12, 17, 1, 30, 0, DateTimeKind.Utc);

        AssertEx.True(guard.TryMarkShown());
        AssertEx.True(guard.IsVisible);

        // While ContextMenu is open, Window.Deactivated must NOT hide the popup
        guard.SetContextMenuOpen(true);
        AssertEx.False(guard.HandleDeactivated(t0));
        AssertEx.True(guard.IsVisible);

        // Once ContextMenu closes, Window.Deactivated hides cleanly
        guard.SetContextMenuOpen(false);
        AssertEx.True(guard.HandleDeactivated(t0.AddMilliseconds(200)));
        AssertEx.Equal(t0.AddMilliseconds(200), guard.LastDeactivatedUtc);

        // First Hide schedules background surface release; second Hide is a no-op for scheduling
        var (wasVisible1, shouldSchedule1) = guard.MarkHidden();
        AssertEx.True(wasVisible1);
        AssertEx.True(shouldSchedule1);
        AssertEx.False(guard.IsVisible);

        var (wasVisible2, shouldSchedule2) = guard.MarkHidden();
        AssertEx.False(wasVisible2);
        AssertEx.False(shouldSchedule2);

        // Background release runs and triggers permanent close exactly once (strictly idempotent)
        AssertEx.True(guard.TryConsumeScheduledRelease());
        AssertEx.True(guard.TryBeginPermanentClose());
        AssertEx.False(guard.TryBeginPermanentClose(), "Repeated ClosePermanently must be strictly idempotent.");
        AssertEx.False(guard.TryMarkShown(), "Permanently closed popup cannot be re-shown.");
        AssertEx.False(guard.TryConsumeScheduledRelease());
    }

    [TestFact]
    public void CustomSystemTrayService_DecodeFrozenPng_DownscalesAndFreezesForMemoryBudget()
    {
        // Generate an in-memory 64x64 BGRA PNG
        var wb = new WriteableBitmap(64, 64, 96, 96, PixelFormats.Bgra32, null);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(wb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        var pngBytes = ms.ToArray();

        var decoded = CustomSystemTrayService.DecodeFrozenPng(pngBytes, maxDecodePx: 32);
        AssertEx.True(decoded is not null, "Valid PNG bytes must decode cleanly.");
        AssertEx.True(decoded!.IsFrozen, "Decoded BitmapSource must be frozen for cross-thread sharing and zero leak.");
        AssertEx.True(decoded.PixelWidth <= 32 && decoded.PixelHeight <= 32, $"Expected <= 32px, got {decoded.PixelWidth}x{decoded.PixelHeight}.");
    }

    [TestFact]
    public void NativeContextMenuRelocation_KeepsMenuInPlaceWhenAlreadyNearCursorOnSameMonitor()
    {
        var workArea = new PhysicalRect(0, 0, 2560, 1440);
        var menuRect = new PhysicalRect(1210, 810, 1410, 1050); // 200x240 menu right next to (1200, 800)

        var decision = NativeContextMenuRelocationCalculator.EvaluateRelocation(
            menuRect,
            originX: 1200,
            originY: 800,
            targetWorkAreaPx: workArea);

        AssertEx.False(decision.ShouldMove, "Menu within 220px on the same monitor must stay in place without unnecessary jump.");
        AssertEx.True(decision.IsOnTargetMonitor);
        AssertEx.Equal(1210, decision.TargetX);
        AssertEx.Equal(810, decision.TargetY);
    }

    [TestFact]
    public void NativeContextMenuRelocation_PullsBackCornerOrOtherMonitorFlyawayMenuBesideCursor()
    {
        // Case 1: Menu flew to primary monitor bottom-left corner (46, 1200) while user clicked at (1400, 900)
        var primaryWork = new PhysicalRect(0, 0, 2560, 1440);
        var cornerMenu = new PhysicalRect(46, 1200, 246, 1420); // 200x220

        var primaryDecision = NativeContextMenuRelocationCalculator.EvaluateRelocation(
            cornerMenu,
            originX: 1400,
            originY: 900,
            targetWorkAreaPx: primaryWork);

        AssertEx.True(primaryDecision.ShouldMove);
        AssertEx.Equal(1404, primaryDecision.TargetX);
        AssertEx.Equal(904, primaryDecision.TargetY);

        // Case 2: User clicked on left secondary monitor (-900, 600), but menu spawned on primary monitor (46, 1200)
        var secondaryWork = new PhysicalRect(-2560, 0, 0, 1600);
        var crossMonitorDecision = NativeContextMenuRelocationCalculator.EvaluateRelocation(
            cornerMenu,
            originX: -900,
            originY: 600,
            targetWorkAreaPx: secondaryWork);

        AssertEx.True(crossMonitorDecision.ShouldMove);
        AssertEx.False(crossMonitorDecision.IsOnTargetMonitor);
        AssertEx.Equal(-896, crossMonitorDecision.TargetX);
        AssertEx.Equal(604, crossMonitorDecision.TargetY);
    }

    [TestFact]
    public void NativeContextMenuRelocation_FlipsLeftAndUpNearBottomRightMonitorEdgeToStayInsideWorkArea()
    {
        var secondaryWork = new PhysicalRect(-1920, 0, 0, 1080);
        var flyawayMenu = new PhysicalRect(40, 800, 260, 1060); // 220x260 menu on primary monitor

        // User clicked near bottom-right corner of secondary monitor (-60, 1010)
        var decision = NativeContextMenuRelocationCalculator.EvaluateRelocation(
            flyawayMenu,
            originX: -60,
            originY: 1010,
            targetWorkAreaPx: secondaryWork,
            cursorOffsetPx: 4,
            edgeMarginPx: 6);

        AssertEx.True(decision.ShouldMove);
        // Right overflow (-60 + 4 + 220 = 164 > -6) -> flips left: -60 - 4 - 220 = -284
        AssertEx.Equal(-284, decision.TargetX);
        // Bottom overflow (1010 + 4 + 260 = 1274 > 1074) -> flips up: 1010 - 4 - 260 = 746
        AssertEx.Equal(746, decision.TargetY);
        AssertEx.True(decision.TargetX >= secondaryWork.Left + 6 && decision.TargetX + 220 <= secondaryWork.Right - 6);
        AssertEx.True(decision.TargetY >= secondaryWork.Top + 6 && decision.TargetY + 260 <= secondaryWork.Bottom - 6);
    }

    [TestFact]
    public void NativeContextMenuRelocation_FiltersOversizedNonPopupShellAndOwnWindowsAndPrioritizesWin32Menu()
    {
        const uint ownPid = 5000;
        const uint targetPid = 7777;
        var targetPids = new HashSet<uint> { targetPid };
        var monitorBounds = new PhysicalRect(0, 0, 1920, 1080);

        var unsafeCandidates = new[]
        {
            // DeskGrid own window
            new NativeContextMenuCandidate(0x101, "#32768", ownPid, new PhysicalRect(10, 10, 210, 210), true, true, false, false),
            // Shell taskbar / overflow
            new NativeContextMenuCandidate(0x102, "Shell_TrayWnd", targetPid, new PhysicalRect(0, 1032, 300, 1080), true, true, false, false),
            new NativeContextMenuCandidate(0x103, "TopLevelWindowForOverflowXamlIsland", targetPid, new PhysicalRect(100, 700, 380, 940), true, true, false, false),
            // Non-popup main window with caption
            new NativeContextMenuCandidate(0x104, "Qt5QWindowIcon", targetPid, new PhysicalRect(100, 100, 400, 400), true, false, true, true),
            // Oversized popup (> 600px wide)
            new NativeContextMenuCandidate(0x105, "Chrome_WidgetWin_1", targetPid, new PhysicalRect(0, 0, 900, 600), true, true, false, false),
            // Unrelated PID custom popup
            new NativeContextMenuCandidate(0x106, "Qt5QWindowPopupDropShadowSaveBits", 9999, new PhysicalRect(50, 50, 250, 300), true, true, false, false)
        };

        var noneSelected = NativeContextMenuRelocationCalculator.SelectBestCandidate(
            unsafeCandidates,
            targetPids,
            ownPid,
            monitorBounds);
        AssertEx.False(noneSelected.HasValue, "Oversized, non-popup, shell, own-process, and unrelated-PID popups must be filtered out.");

        // Conservative fallback WS_POPUP belonging to target PID is accepted when no #32768 exists
        var fallbackPopup = new NativeContextMenuCandidate(
            0x201,
            "Qt5QWindowPopupDropShadowSaveBits",
            targetPid,
            new PhysicalRect(20, 800, 240, 1040),
            IsVisible: true,
            IsPopupStyle: true,
            HasCaptionOrThickFrame: false,
            IsAppWindowStyle: false);

        var selectedFallback = NativeContextMenuRelocationCalculator.SelectBestCandidate(
            [.. unsafeCandidates, fallbackPopup],
            targetPids,
            ownPid,
            monitorBounds);
        AssertEx.True(selectedFallback.HasValue);
        AssertEx.Equal((nint)0x201, selectedFallback!.Value.Hwnd);

        // Standard Win32 menu (#32768) always takes priority over WS_POPUP fallback
        var win32Menu = new NativeContextMenuCandidate(
            0x301,
            "#32768",
            targetPid,
            new PhysicalRect(40, 820, 220, 1040),
            IsVisible: true,
            IsPopupStyle: true,
            HasCaptionOrThickFrame: false,
            IsAppWindowStyle: false);

        var selectedStandard = NativeContextMenuRelocationCalculator.SelectBestCandidate(
            [fallbackPopup, win32Menu],
            targetPids,
            ownPid,
            monitorBounds);
        AssertEx.True(selectedStandard.HasValue);
        AssertEx.Equal((nint)0x301, selectedStandard!.Value.Hwnd);
    }

    [TestFact]
    public void NativeContextMenuRelocation_ExcludesSysShadowFromMenuCandidates()
    {
        const uint ownPid = 5000;
        const uint targetPid = 25376;
        var targetPids = new HashSet<uint> { targetPid };
        var monitorBounds = new PhysicalRect(0, 0, 2560, 1440);

        var sysShadow = new NativeContextMenuCandidate(
            Hwnd: 0xD0750,
            ClassName: "SysShadow",
            ProcessId: targetPid,
            BoundsPx: new PhysicalRect(96, 1131, 361, 1444),
            IsVisible: true,
            IsPopupStyle: true,
            HasCaptionOrThickFrame: false,
            IsAppWindowStyle: false);

        AssertEx.False(
            NativeContextMenuRelocationCalculator.IsConservativeFallbackPopupCandidate(sysShadow, monitorBounds),
            "SysShadow popup must be rejected so menu shadows are never relocated instead of real menus.");

        var selectedOnlyShadow = NativeContextMenuRelocationCalculator.SelectBestCandidate(
            [sysShadow],
            targetPids,
            ownPid,
            monitorBounds);
        AssertEx.False(selectedOnlyShadow.HasValue, "SysShadow alone must never be selected.");

        var customMenu = new NativeContextMenuCandidate(
            Hwnd: 0x1D08F2,
            ClassName: "MenuWnd",
            ProcessId: targetPid,
            BoundsPx: new PhysicalRect(147, 974, 410, 1439),
            IsVisible: true,
            IsPopupStyle: true,
            HasCaptionOrThickFrame: false,
            IsAppWindowStyle: false);

        var selectedWithRealMenu = NativeContextMenuRelocationCalculator.SelectBestCandidate(
            [sysShadow, customMenu],
            targetPids,
            ownPid,
            monitorBounds);
        AssertEx.True(selectedWithRealMenu.HasValue);
        AssertEx.Equal((nint)0x1D08F2, selectedWithRealMenu!.Value.Hwnd);
    }

    [TestFact]
    public void NativeContextMenuRelocation_DynamicForegroundPidAdoption_AllowsExternalAppsAndBlocksShellAndOwnPid()
    {
        const uint ownPid = 2452;
        const nint overflowHwnd = 0x70388;

        // Legitimate external tray app foreground windows (e.g. BaiduNetdisk Electron host / menu) are adopted
        AssertEx.True(NativeContextMenuRelocationCalculator.ShouldAdoptForegroundProcessId(
            overflowHwnd, 0x10586, 20072, "Electron_NotifyIconHostWindow", ownPid));
        AssertEx.True(NativeContextMenuRelocationCalculator.ShouldAdoptForegroundProcessId(
            0x10586, 0x1704C4, 20072, "Chrome_WidgetWin_1", ownPid));

        // Unchanged HWND or NULL HWND must not be adopted
        AssertEx.False(NativeContextMenuRelocationCalculator.ShouldAdoptForegroundProcessId(
            overflowHwnd, overflowHwnd, 20072, "Chrome_WidgetWin_1", ownPid));
        AssertEx.False(NativeContextMenuRelocationCalculator.ShouldAdoptForegroundProcessId(
            overflowHwnd, 0, 20072, "Chrome_WidgetWin_1", ownPid));

        // DeskGrid own PID and system/idle PIDs (<= 4) must be excluded
        AssertEx.False(NativeContextMenuRelocationCalculator.ShouldAdoptForegroundProcessId(
            overflowHwnd, 0xA085A, ownPid, "HwndWrapper[DeskGrid;;test]", ownPid));
        AssertEx.False(NativeContextMenuRelocationCalculator.ShouldAdoptForegroundProcessId(
            overflowHwnd, 0x1234, 0, "SomeWindow", ownPid));
        AssertEx.False(NativeContextMenuRelocationCalculator.ShouldAdoptForegroundProcessId(
            overflowHwnd, 0x1234, 4, "SomeWindow", ownPid));

        // Taskbar, desktop shell, overflow island, and input switcher classes must be excluded
        string[] blockedShellClasses =
        [
            "Shell_TrayWnd",
            "Shell_SecondaryTrayWnd",
            "TopLevelWindowForOverflowXamlIsland",
            "NotifyIconOverflowWindow",
            "Progman",
            "WorkerW",
            "Shell_InputSwitchTopLevelWindow"
        ];
        foreach (var shellClass in blockedShellClasses)
        {
            AssertEx.False(
                NativeContextMenuRelocationCalculator.ShouldAdoptForegroundProcessId(
                    overflowHwnd, 0x99999, 10684, shellClass, ownPid),
                $"Shell/desktop foreground class '{shellClass}' must never be adopted.");
        }

        // End-to-end check: once PID 20072 is dynamically adopted into an initially empty targetPids set,
        // Electron's Chrome_WidgetWin_1 popup becomes selectable as a conservative fallback candidate
        var targetPids = new HashSet<uint>();
        var baiduPopup = new NativeContextMenuCandidate(
            Hwnd: 0x1704C4,
            ClassName: "Chrome_WidgetWin_1",
            ProcessId: 20072,
            BoundsPx: new PhysicalRect(65, 775, 355, 1484),
            IsVisible: true,
            IsPopupStyle: true,
            HasCaptionOrThickFrame: false,
            IsAppWindowStyle: false);
        var monitorBounds = new PhysicalRect(0, 0, 2560, 1440);

        AssertEx.False(
            NativeContextMenuRelocationCalculator.SelectBestCandidate([baiduPopup], targetPids, ownPid, monitorBounds).HasValue,
            "Without dynamic PID adoption, custom popup with unmatched static PID is rejected.");

        if (NativeContextMenuRelocationCalculator.ShouldAdoptForegroundProcessId(
                overflowHwnd, 0x10586, 20072, "Electron_NotifyIconHostWindow", ownPid))
        {
            targetPids.Add(20072);
        }

        var adoptedSelected = NativeContextMenuRelocationCalculator.SelectBestCandidate(
            [baiduPopup], targetPids, ownPid, monitorBounds);
        AssertEx.True(adoptedSelected.HasValue);
        AssertEx.Equal((nint)0x1704C4, adoptedSelected!.Value.Hwnd);
    }

    [TestFact]
    public void NativeContextMenuRelocation_OwnProcessTrayItem_UsesDirectInPlaceMenuAndSkipsUia()
    {
        var ownPid = (uint)Environment.ProcessId;

        AssertEx.True(NativeContextMenuRelocationCalculator.ShouldUseOwnProcessDirectMenu((int)ownPid, ownPid));
        AssertEx.False(NativeContextMenuRelocationCalculator.ShouldUseOwnProcessDirectMenu(null, ownPid));
        AssertEx.False(NativeContextMenuRelocationCalculator.ShouldUseOwnProcessDirectMenu((int)ownPid + 100, ownPid));

        // Work-area clamping for own in-place menu near bottom-right corner
        var workArea = new PhysicalRect(0, 0, 2560, 1440);
        var (tx, ty) = NativeContextMenuRelocationCalculator.ComputeClampedMenuPosition(
            menuWidthPx: 286,
            menuHeightPx: 333,
            originX: 2500,
            originY: 1380,
            targetWorkAreaPx: workArea);
        AssertEx.True(tx >= workArea.Left + 6 && tx + 286 <= workArea.Right - 6, $"Expected clamped X inside workArea, got {tx}.");
        AssertEx.True(ty >= workArea.Top + 6 && ty + 333 <= workArea.Bottom - 6, $"Expected clamped Y inside workArea, got {ty}.");

        // TriggerNativeContextMenuAsync takes the direct callback path synchronously without UIA
        using var shellIconService = new ShellIconService();
        using var trayService = new CustomSystemTrayService(shellIconService);
        var ownEntry = new TrayIconEntry
        {
            RuntimeKey = "Overflow:own",
            RawTooltip = "DeskGrid - 桌面整理助手",
            DisplayTitle = "DeskGrid - 桌面整理助手",
            Zone = TrayItemZone.Overflow,
            MatchSource = TrayMatchSource.ExactTooltip,
            MatchedProcessId = (int)ownPid,
            MatchedProcessName = "DeskGrid"
        };

        var callbackCount = 0;
        var directResult = trayService
            .TriggerNativeContextMenuAsync(ownEntry, (_, _) => callbackCount++)
            .GetAwaiter()
            .GetResult();

        AssertEx.True(directResult, "Own-process tray entry must succeed via direct menu callback.");
        AssertEx.Equal(1, callbackCount, "Direct own-process tray menu callback must be invoked exactly once.");

        // When no direct callback is supplied for own-process entry, skip UIA cleanly and return false
        var noCallbackResult = trayService
            .TriggerNativeContextMenuAsync(ownEntry, onShowOwnTrayMenuAt: null)
            .GetAwaiter()
            .GetResult();
        AssertEx.False(noCallbackResult, "Own-process entry without direct callback must skip UIA instead of firing VK_APPS.");
    }

    [TestFact]
    public void NativeContextMenuRelocation_SetWindowPosUipiAccessDenied_TerminatesGracefullyWithoutRetry()
    {
        AssertEx.Equal(
            SetWindowPosRelocationStatus.Succeeded,
            NativeContextMenuRelocationCalculator.ClassifySetWindowPosResult(ok: true, lastWin32Error: 0));
        AssertEx.Equal(
            SetWindowPosRelocationStatus.BlockedByUipi,
            NativeContextMenuRelocationCalculator.ClassifySetWindowPosResult(ok: false, lastWin32Error: 5));
        AssertEx.Equal(
            SetWindowPosRelocationStatus.FailedOther,
            NativeContextMenuRelocationCalculator.ClassifySetWindowPosResult(ok: false, lastWin32Error: 1400));

        // Simulate elevated process (e.g. NVDisplay.Container) returning ERROR_ACCESS_DENIED (5)
        var invokeCount = 0;
        var status = NativeContextMenuRelocationCalculator.TryRelocateSingleShot(
            hwnd: 0x340A70,
            targetX: 2131,
            targetY: 1242,
            setWindowPosInvoker: (_, _, _) =>
            {
                invokeCount++;
                return (Ok: false, LastWin32Error: NativeContextMenuRelocationCalculator.Win32ErrorAccessDenied);
            });

        AssertEx.Equal(SetWindowPosRelocationStatus.BlockedByUipi, status);
        AssertEx.Equal(1, invokeCount, "UIPI ERROR_ACCESS_DENIED (5) must terminate immediately with zero retries.");
    }

    [TestFact]
    public void SystemTrayCatalogMatcher_DynamicStatusFallback_MatchesBaiduNetdiskWithExistenceGuardAndPreservesPriority()
    {
        var baiduMainSetting = new NotifyIconSettingRecord(
            SubKeyName: "5164041468513862363",
            RawExecutablePath: @"D:\SoftWare\BaiduNetdisk\BaiduNetdisk.exe",
            ResolvedExecutablePath: @"D:\SoftWare\BaiduNetdisk\BaiduNetdisk.exe",
            InitialTooltip: "百度网盘",
            Publisher: "",
            IsPromoted: null,
            HasIconSnapshot: true,
            ProductName: "BaiduYunGuanjia Application",
            FileDescription: "BaiduNetdisk");
        var baiduUniteSetting = new NotifyIconSettingRecord(
            SubKeyName: "10227289075556595145",
            RawExecutablePath: @"D:\SoftWare\BaiduNetdisk\module\BrowserEngine\BaiduNetdiskUnite.exe",
            ResolvedExecutablePath: @"D:\SoftWare\BaiduNetdisk\module\BrowserEngine\BaiduNetdiskUnite.exe",
            InitialTooltip: "",
            Publisher: "",
            IsPromoted: null,
            HasIconSnapshot: true,
            ProductName: "BaiduNetdiskUnite",
            FileDescription: "BaiduNetdiskUnite");
        var steamSetting = new NotifyIconSettingRecord(
            SubKeyName: "6961831084587549560",
            RawExecutablePath: @"D:\SoftWare\steam\steam.exe",
            ResolvedExecutablePath: @"D:\SoftWare\steam\steam.exe",
            InitialTooltip: "Steam - 正在同步",
            Publisher: "",
            IsPromoted: 1,
            HasIconSnapshot: true,
            ProductName: "Steam",
            FileDescription: "Steam");

        var baiduMainProc = new RunningProcessSnapshot(
            18716,
            "BaiduNetdisk",
            @"D:\SoftWare\BaiduNetdisk\BaiduNetdisk.exe",
            "BaiduYunGuanjia Application",
            "BaiduNetdisk");
        var baiduUniteProc = new RunningProcessSnapshot(
            20072,
            "BaiduNetdiskUnite",
            @"D:\SoftWare\BaiduNetdisk\module\BrowserEngine\BaiduNetdiskUnite.exe",
            "BaiduNetdiskUnite",
            "BaiduNetdiskUnite");
        var oneDriveProc = new RunningProcessSnapshot(
            9901,
            "OneDrive",
            @"C:\Users\Test\AppData\Local\Microsoft\OneDrive\OneDrive.exe",
            "Microsoft OneDrive",
            "Microsoft OneDrive");

        // 1. Leading-space " 同步成功" matches BaiduNetdisk when both settings and processes exist, preferring BaiduNetdisk.exe
        var matchedWithBoth = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("b1", " 同步成功", "同步成功", TrayItemZone.Overflow, 0),
            [baiduUniteSetting, baiduMainSetting, steamSetting],
            [baiduUniteProc, baiduMainProc, oneDriveProc]);
        AssertEx.Equal(TrayMatchSource.DynamicStatusRule, matchedWithBoth.MatchSource);
        AssertEx.Equal(@"D:\SoftWare\BaiduNetdisk\BaiduNetdisk.exe", matchedWithBoth.ResolvedExecutablePath);
        AssertEx.Equal(18716, matchedWithBoth.MatchedProcessId);
        AssertEx.Equal("5164041468513862363", matchedWithBoth.Setting?.SubKeyName);

        // 2. When only BaiduNetdiskUnite is running (no registry entry), still matches via running-process verification
        var matchedRunningOnly = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("b2", " 正在下载 2.4MB/s", "正在下载 2.4MB/s", TrayItemZone.Overflow, 1),
            [steamSetting],
            [baiduUniteProc]);
        AssertEx.Equal(TrayMatchSource.DynamicStatusRule, matchedRunningOnly.MatchSource);
        AssertEx.Equal(20072, matchedRunningOnly.MatchedProcessId);
        AssertEx.Equal(@"D:\SoftWare\BaiduNetdisk\module\BrowserEngine\BaiduNetdiskUnite.exe", matchedRunningOnly.ResolvedExecutablePath);

        // 3. When BaiduNetdisk is NOT running AND absent from NotifyIconSettings, "同步成功" must NOT falsely match
        var absentBaidu = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("b3", " 同步成功", "同步成功", TrayItemZone.Overflow, 2),
            [steamSetting],
            [oneDriveProc]);
        AssertEx.Equal(TrayMatchSource.None, absentBaidu.MatchSource);
        AssertEx.True(absentBaidu.MatchedProcessId is null);
        AssertEx.True(absentBaidu.ResolvedExecutablePath is null);

        // 4. ExactTooltip / SubstringTooltip / BuiltInSystemRule strictly outrank DynamicStatusRule
        var exactOtherSyncSetting = new NotifyIconSettingRecord(
            SubKeyName: "other-sync",
            RawExecutablePath: @"D:\Apps\OtherCloud\OtherCloud.exe",
            ResolvedExecutablePath: @"D:\Apps\OtherCloud\OtherCloud.exe",
            InitialTooltip: "同步成功",
            Publisher: "",
            IsPromoted: null,
            HasIconSnapshot: true);
        var exactWins = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("b4", " 同步成功", "同步成功", TrayItemZone.Overflow, 3),
            [baiduMainSetting, exactOtherSyncSetting],
            [baiduMainProc]);
        AssertEx.Equal(TrayMatchSource.ExactTooltip, exactWins.MatchSource);
        AssertEx.Equal(@"D:\Apps\OtherCloud\OtherCloud.exe", exactWins.ResolvedExecutablePath);

        var substrSteamWins = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("b5", "正在同步", "正在同步", TrayItemZone.Overflow, 4),
            [baiduMainSetting, steamSetting],
            [baiduMainProc]);
        AssertEx.Equal(TrayMatchSource.SubstringTooltip, substrSteamWins.MatchSource);
        AssertEx.Equal(@"D:\SoftWare\steam\steam.exe", substrSteamWins.ResolvedExecutablePath);

        var oneDriveWins = SystemTrayCatalogMatcher.MatchTrayItem(
            new RawTrayItemDescriptor("b6", "OneDrive - 正在同步", "OneDrive - 正在同步", TrayItemZone.Overflow, 5),
            [baiduMainSetting],
            [baiduMainProc, oneDriveProc]);
        AssertEx.Equal(TrayMatchSource.ProcessMetadata, oneDriveWins.MatchSource);
        AssertEx.Equal(9901, oneDriveWins.MatchedProcessId);
    }

    [TestFact]
    public void SystemTrayCatalogMatcher_EmptyTooltipResidualMatching_MatchesNtqqPrefersZoneAndPreventsDoubleConsume()
    {
        var settings = new[]
        {
            // System / excluded processes with empty InitialTooltip must be ignored
            new NotifyIconSettingRecord("sys1", @"C:\Windows\explorer.exe", @"C:\Windows\explorer.exe", "", "Microsoft", 1, true),
            new NotifyIconSettingRecord("sys2", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "", "Microsoft", 1, true),
            // Already matched by Pass 1 non-empty tooltip
            new NotifyIconSettingRecord("steam1", @"D:\Apps\Steam\steam.exe", @"D:\Apps\Steam\steam.exe", "Steam", "", 1, true, "Steam", "Steam Client"),
            // Duplicate subkeys for NTQQ (Pinned, empty InitialTooltip, IconSnapshot=true)
            new NotifyIconSettingRecord("qq-old", @"D:\Apps\QQ\QQ.exe", @"D:\Apps\QQ\QQ.exe", "", "Tencent", 1, false, "QQ", "QQ"),
            new NotifyIconSettingRecord("qq-live", @"D:\Apps\QQ\QQ.exe", @"D:\Apps\QQ\QQ.exe", "", "Tencent", 1, true, "QQ", "QQ"),
            // Overflow empty-tooltip app (IsPromoted != 1)
            new NotifyIconSettingRecord("ovf1", @"D:\Apps\Snipaste\Snipaste.exe", @"D:\Apps\Snipaste\Snipaste.exe", "", "", -1, true, "Snipaste", "Snipaste"),
            // Stopped app with empty tooltip must never match
            new NotifyIconSettingRecord("dead1", @"D:\Apps\StoppedApp\StoppedApp.exe", @"D:\Apps\StoppedApp\StoppedApp.exe", "", "", 1, true, "StoppedApp", "StoppedApp")
        };

        var running = new[]
        {
            new RunningProcessSnapshot(100, "explorer", @"C:\Windows\explorer.exe"),
            new RunningProcessSnapshot(101, "msedge", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"),
            new RunningProcessSnapshot(200, "steam", @"D:\Apps\Steam\steam.exe", "Steam", "Steam Client"),
            new RunningProcessSnapshot(201, "QQ", @"D:\Apps\QQ\QQ.exe", "QQ", "QQ"),
            new RunningProcessSnapshot(202, "Snipaste", @"D:\Apps\Snipaste\Snipaste.exe", "Snipaste", "Snipaste")
        };

        var rawItems = new[]
        {
            new RawTrayItemDescriptor("Pinned:1", "Steam", "Steam", TrayItemZone.Pinned, 0),
            new RawTrayItemDescriptor("Pinned:2", "", "", TrayItemZone.Pinned, 1),
            new RawTrayItemDescriptor("Overflow:1", "", "", TrayItemZone.Overflow, 0),
            // Extra empty-tooltip item after QQ & Snipaste are consumed must remain None (no double-consume of qq-old or system hosts)
            new RawTrayItemDescriptor("Pinned:3", "", "", TrayItemZone.Pinned, 2)
        };

        var matched = SystemTrayCatalogMatcher.MatchAllTrayItems(rawItems, settings, running);
        AssertEx.Equal(4, matched.Count);

        AssertEx.Equal(TrayMatchSource.ExactTooltip, matched[0].MatchSource);
        AssertEx.Equal(200, matched[0].MatchedProcessId);

        // Pinned empty item picks qq-live (IsPromoted==1 + HasIconSnapshot==true)
        AssertEx.Equal(TrayMatchSource.EmptyTooltipResidual, matched[1].MatchSource);
        AssertEx.Equal(201, matched[1].MatchedProcessId);
        AssertEx.Equal("qq-live", matched[1].Setting?.SubKeyName);

        // Overflow empty item picks ovf1 (IsPromoted!=1)
        AssertEx.Equal(TrayMatchSource.EmptyTooltipResidual, matched[2].MatchSource);
        AssertEx.Equal(202, matched[2].MatchedProcessId);
        AssertEx.Equal("ovf1", matched[2].Setting?.SubKeyName);

        // Third empty item must NOT double-consume qq-old or pick explorer/msedge/StoppedApp
        AssertEx.Equal(TrayMatchSource.None, matched[3].MatchSource);
        AssertEx.True(matched[3].MatchedProcessId is null);
    }

    [TestFact]
    public void SystemTrayCatalogMatcher_EmptyTooltipResidualMatching_CrossZoneFallbackRequiresUniqueCandidate()
    {
        var settingsSingle = new[]
        {
            new NotifyIconSettingRecord("qq-ovf", @"D:\Apps\QQ\QQ.exe", @"D:\Apps\QQ\QQ.exe", "", "Tencent", -1, true, "QQ", "QQ")
        };
        var settingsAmbiguous = new[]
        {
            new NotifyIconSettingRecord("qq-ovf", @"D:\Apps\QQ\QQ.exe", @"D:\Apps\QQ\QQ.exe", "", "Tencent", -1, true, "QQ", "QQ"),
            new NotifyIconSettingRecord("app2-ovf", @"D:\Apps\AppTwo\AppTwo.exe", @"D:\Apps\AppTwo\AppTwo.exe", "", "", -1, true, "AppTwo", "AppTwo")
        };
        var running = new[]
        {
            new RunningProcessSnapshot(301, "QQ", @"D:\Apps\QQ\QQ.exe", "QQ", "QQ"),
            new RunningProcessSnapshot(302, "AppTwo", @"D:\Apps\AppTwo\AppTwo.exe", "AppTwo", "AppTwo")
        };

        // Pinned empty item with no IsPromoted==1 candidate falls back when exactly 1 unconsumed running candidate exists
        var uniqueFallback = SystemTrayCatalogMatcher.MatchAllTrayItems(
            [new RawTrayItemDescriptor("Pinned:1", "", "", TrayItemZone.Pinned, 0)],
            settingsSingle,
            running);
        AssertEx.Equal(TrayMatchSource.EmptyTooltipResidual, uniqueFallback[0].MatchSource);
        AssertEx.Equal(301, uniqueFallback[0].MatchedProcessId);

        // When 2 unconsumed cross-zone candidates exist, must stay None instead of guessing
        var ambiguousFallback = SystemTrayCatalogMatcher.MatchAllTrayItems(
            [new RawTrayItemDescriptor("Pinned:1", "", "", TrayItemZone.Pinned, 0)],
            settingsAmbiguous,
            running);
        AssertEx.Equal(TrayMatchSource.None, ambiguousFallback[0].MatchSource);
    }

    [TestFact]
    public void SystemTrayCatalogMatcher_DisplayTitleBackfillAndSessionRuntimeHints_WorkEndToEnd()
    {
        var emptyRaw = new RawTrayItemDescriptor("Pinned:42.7", "", "", TrayItemZone.Pinned, 0);

        // 1. Setting.ProductName wins first
        var sProd = new NotifyIconSettingRecord("k1", @"D:\Apps\QQ\QQ.exe", @"D:\Apps\QQ\QQ.exe", "", "", 1, true, ProductName: "QQ", FileDescription: "QQ Client");
        var meta1 = new MatchedTrayItemMetadata(sProd, @"D:\Apps\QQ\QQ.exe", 401, "QQ", TrayMatchSource.EmptyTooltipResidual);
        AssertEx.Equal("QQ", CustomSystemTrayService.BuildEntry(emptyRaw, null, meta1, null).DisplayTitle);

        // 2. Running process ProductName when Setting.ProductName is blank
        var sNoProd = new NotifyIconSettingRecord("k2", @"D:\Apps\AppA\AppA.exe", @"D:\Apps\AppA\AppA.exe", "", "", 1, true, ProductName: null, FileDescription: "AppA Desc");
        var meta2 = new MatchedTrayItemMetadata(sNoProd, @"D:\Apps\AppA\AppA.exe", 402, "AppA", TrayMatchSource.EmptyTooltipResidual);
        var proc2 = new RunningProcessSnapshot(402, "AppA", @"D:\Apps\AppA\AppA.exe", ProductName: "AppA Pro", FileDescription: "AppA Proc Desc");
        AssertEx.Equal("AppA Pro", CustomSystemTrayService.BuildEntry(emptyRaw, null, meta2, null, [proc2]).DisplayTitle);

        // 3. FileDescription when both ProductNames are blank
        var proc3 = new RunningProcessSnapshot(403, "AppB", @"D:\Apps\AppB\AppB.exe", ProductName: null, FileDescription: "AppB Helper");
        var meta3 = new MatchedTrayItemMetadata(null, @"D:\Apps\AppB\AppB.exe", 403, "AppB", TrayMatchSource.DynamicStatusRule);
        AssertEx.Equal("AppB Helper", CustomSystemTrayService.BuildEntry(emptyRaw, null, meta3, null, [proc3]).DisplayTitle);

        // 4. EXE filename stem when all metadata is blank
        var proc4 = new RunningProcessSnapshot(404, "QQ", @"D:\Apps\QQ\QQ.exe");
        var meta4 = new MatchedTrayItemMetadata(null, @"D:\Apps\QQ\QQ.exe", 404, "QQ", TrayMatchSource.DynamicStatusRule);
        AssertEx.Equal("QQ", CustomSystemTrayService.BuildEntry(emptyRaw, null, meta4, null, [proc4]).DisplayTitle);

        // 5. Unmatched stays empty so UI can apply its localized fallback
        var metaNone = new MatchedTrayItemMetadata(null, null, null, null, TrayMatchSource.None);
        AssertEx.Equal(string.Empty, CustomSystemTrayService.BuildEntry(emptyRaw, null, metaNone, null).DisplayTitle);

        // 6. Session runtime-key hint matches only while learned process is running and respects bounded capacity
        using var shellIconService = new ShellIconService();
        using var trayService = new CustomSystemTrayService(shellIconService);
        trayService.RememberSessionRuntimeExeHint(emptyRaw.RuntimeKey, @"D:\Apps\QQ\QQ.exe");

        var hitRunning = trayService.TryMatchFromSessionRuntimeHint(emptyRaw, [sProd], [proc4]);
        AssertEx.True(hitRunning is not null);
        AssertEx.Equal(404, hitRunning!.MatchedProcessId);
        AssertEx.Equal(@"D:\Apps\QQ\QQ.exe", hitRunning.ResolvedExecutablePath);
        AssertEx.Equal("k1", hitRunning.Setting?.SubKeyName);

        var missStopped = trayService.TryMatchFromSessionRuntimeHint(emptyRaw, [sProd], []);
        AssertEx.True(missStopped is null, "Runtime-key session hint must not match once the process has exited.");
    }
}
