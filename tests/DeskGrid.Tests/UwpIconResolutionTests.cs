using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.Tests;

public sealed class UwpIconResolutionTests
{
    private const string HostExePath = @"C:\Windows\System32\ApplicationFrameHost.exe";
    private const string SettingsAumid = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
    private const string CalculatorAumid = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
    private const string StoreAumid = "Microsoft.WindowsStore_8wekyb3d8bbwe!App";

    [TestFact]
    public void UwpAppIdentity_RecognizesHostProcessNormalizesAumidAndAppsFolderPaths()
    {
        // ApplicationFrameHost detection across path variations
        AssertEx.True(UwpAppIdentity.IsApplicationFrameHostPath(HostExePath));
        AssertEx.True(UwpAppIdentity.IsApplicationFrameHostPath("  \"c:/windows/system32/applicationframehost.exe\"  "));
        AssertEx.True(UwpAppIdentity.IsApplicationFrameHostPath("ApplicationFrameHost.exe"));
        AssertEx.True(UwpAppIdentity.IsApplicationFrameHostPath("ApplicationFrameHost"));
        AssertEx.False(UwpAppIdentity.IsApplicationFrameHostPath(@"C:\Windows\notepad.exe"));
        AssertEx.False(UwpAppIdentity.IsApplicationFrameHostPath(UwpAppIdentity.BuildAppsFolderPath(SettingsAumid)));
        AssertEx.False(UwpAppIdentity.IsApplicationFrameHostPath(null));
        AssertEx.False(UwpAppIdentity.IsApplicationFrameHostPath("   "));

        // AUMID and shell:AppsFolder normalization
        AssertEx.True(UwpAppIdentity.TryNormalizeAumid($"  {CalculatorAumid}  ", out var normalizedCalc));
        AssertEx.Equal(CalculatorAumid, normalizedCalc);

        AssertEx.True(UwpAppIdentity.TryNormalizeAppsFolderPath($"shell:AppsFolder/{CalculatorAumid}", out var canonicalCalcPath));
        AssertEx.Equal($"shell:AppsFolder\\{CalculatorAumid}", canonicalCalcPath);

        AssertEx.True(UwpAppIdentity.TryExtractAumidFromAppsFolderPath($"  \"SHELL:APPSFOLDER\\{SettingsAumid}\"  ", out var extractedSettings));
        AssertEx.Equal(SettingsAumid, extractedSettings);

        AssertEx.Equal($"aumid:{CalculatorAumid.ToLowerInvariant()}", UwpAppIdentity.BuildAppKey(CalculatorAumid));
        AssertEx.Equal($"aumid:{CalculatorAumid.ToLowerInvariant()}", DockManager.NormalizeAppKey(canonicalCalcPath));

        // Reject malformed or injection payloads
        string?[] invalidAumids =
        [
            null,
            "",
            "   ",
            "shell:AppsFolder\\",
            "Microsoft.Calc!App & cmd.exe",
            "Microsoft.Calc!App|whoami",
            "Microsoft.Calc!App;calc",
            "Microsoft.Calc!App\r\n"
        ];
        foreach (var bad in invalidAumids)
        {
            AssertEx.False(UwpAppIdentity.TryNormalizeAumid(bad, out _), $"Should reject invalid AUMID: <{bad}>");
        }
    }

    [TestFact]
    public void ShellIconService_IsolatesCacheKeysForDifferentAumidsUnderSameApplicationFrameHost()
    {
        const int requestPx = 128;

        var settingsKey = ShellIconService.ResolvePreferredWindowCacheKey(1001, HostExePath, SettingsAumid, requestPx);
        var calcKey = ShellIconService.ResolvePreferredWindowCacheKey(1002, HostExePath, CalculatorAumid, requestPx);
        var storeKey = ShellIconService.ResolvePreferredWindowCacheKey(1003, HostExePath, StoreAumid, requestPx);
        var unresolvedKey1 = ShellIconService.ResolvePreferredWindowCacheKey(1004, HostExePath, null, requestPx);
        var unresolvedKey2 = ShellIconService.ResolvePreferredWindowCacheKey(1005, HostExePath, null, requestPx);

        // Every UWP app must get its own AUMID cache key and NEVER share ApplicationFrameHost.exe
        AssertEx.Equal(ShellIconService.BuildAumidCacheKey(SettingsAumid, requestPx), settingsKey);
        AssertEx.Equal(ShellIconService.BuildAumidCacheKey(CalculatorAumid, requestPx), calcKey);
        AssertEx.Equal(ShellIconService.BuildAumidCacheKey(StoreAumid, requestPx), storeKey);
        AssertEx.False(string.Equals(settingsKey, calcKey, StringComparison.OrdinalIgnoreCase));
        AssertEx.False(string.Equals(calcKey, storeKey, StringComparison.OrdinalIgnoreCase));
        AssertEx.False(settingsKey.Contains("applicationframehost", StringComparison.OrdinalIgnoreCase));
        AssertEx.False(calcKey.Contains("applicationframehost", StringComparison.OrdinalIgnoreCase));
        AssertEx.False(unresolvedKey1.Contains("applicationframehost", StringComparison.OrdinalIgnoreCase));
        AssertEx.False(string.Equals(unresolvedKey1, unresolvedKey2, StringComparison.OrdinalIgnoreCase));

        // Pinned shell:AppsFolder\<AUMID> path cache key must match running AUMID cache key (case-insensitive)
        var pinnedCalcPathKey = ShellIconService.BuildPathCacheKey($"shell:AppsFolder\\{CalculatorAumid.ToUpperInvariant()}", requestPx);
        AssertEx.Equal(calcKey, pinnedCalcPathKey);

        // Seed distinct bitmaps into LRU (including a poisoned ApplicationFrameHost.exe path entry)
        var svc = new ShellIconService();
        var settingsBmp = CreateSolidTestBitmap(r: 220, g: 40, b: 40);
        var calcBmp = CreateSolidTestBitmap(r: 40, g: 200, b: 60);
        var storeBmp = CreateSolidTestBitmap(r: 40, g: 120, b: 230);
        var poisonedHostBmp = CreateSolidTestBitmap(r: 255, g: 255, b: 255);

        svc.PutInLru(settingsKey, settingsBmp);
        svc.PutInLru(calcKey, calcBmp);
        svc.PutInLru(storeKey, storeBmp);
        svc.PutInLru(ShellIconService.BuildPathCacheKey(HostExePath, requestPx), poisonedHostBmp);

        // Each UWP app retrieves ONLY its own cached icon, even when sharing HostExePath
        AssertEx.True(svc.TryGetCachedIconForWindow(1001, HostExePath, requestPx, out var gotSettings, SettingsAumid));
        AssertEx.True(ReferenceEquals(settingsBmp, gotSettings), "Settings window must hit Settings AUMID icon.");

        AssertEx.True(svc.TryGetCachedIconForWindow(1002, HostExePath, requestPx, out var gotCalc, CalculatorAumid));
        AssertEx.True(ReferenceEquals(calcBmp, gotCalc), "Calculator window must hit Calculator AUMID icon.");

        AssertEx.True(svc.TryGetCachedIconForWindow(1003, HostExePath, requestPx, out var gotStore, StoreAumid));
        AssertEx.True(ReferenceEquals(storeBmp, gotStore), "Store window must hit Store AUMID icon.");

        // Pinned shell:AppsFolder\<AUMID> lookup shares the same AUMID icon cache
        AssertEx.True(svc.TryGetCachedIconForPath(UwpAppIdentity.BuildAppsFolderPath(CalculatorAumid), requestPx, out var gotPinnedCalc));
        AssertEx.True(ReferenceEquals(calcBmp, gotPinnedCalc), "Pinned UWP app must hit the same AUMID cache.");

        // Unknown UWP AUMID or unresolved ApplicationFrameHost window must NEVER read the poisoned host exe entry
        AssertEx.False(svc.TryGetCachedIconForWindow(1004, HostExePath, requestPx, out var gotUnknown, "Microsoft.Windows.Photos_8wekyb3d8bbwe!App"));
        AssertEx.True(gotUnknown is null);

        AssertEx.False(svc.TryGetCachedIconForWindow(1005, HostExePath, requestPx, out var gotNoAumid, appUserModelId: null));
        AssertEx.True(gotNoAumid is null);

        // Invalidating Calculator's AppsFolder path must only evict Calculator, preserving Settings & Store
        svc.InvalidateIconCacheForPath(UwpAppIdentity.BuildAppsFolderPath(CalculatorAumid));
        AssertEx.False(svc.TryGetCachedIconForWindow(1002, HostExePath, requestPx, out _, CalculatorAumid));
        AssertEx.True(svc.TryGetCachedIconForWindow(1001, HostExePath, requestPx, out var stillSettings, SettingsAumid));
        AssertEx.True(ReferenceEquals(settingsBmp, stillSettings));
        AssertEx.True(svc.TryGetCachedIconForWindow(1003, HostExePath, requestPx, out var stillStore, StoreAumid));
        AssertEx.True(ReferenceEquals(storeBmp, stillStore));
    }

    [TestFact]
    public void DockManager_IsolatesUwpAppsByAumidUnderSameApplicationFrameHostAndMatchesPinnedApps()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridUwpDockTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfgSvc = new ConfigService(tempDir);
            var cfg = new AppConfig();
            var mgr = new DockManager(cfg, cfgSvc);

            var runningWindows = new List<RunningWindowInfo>
            {
                new()
                {
                    Handle = 2001,
                    ProcessId = 8000,
                    Title = "设置",
                    ProcessName = "ApplicationFrameHost",
                    ExecutablePath = HostExePath,
                    AppUserModelId = SettingsAumid,
                    AppKey = "applicationframehost", // Intentionally stale host key to verify AUMID override
                    IsActive = true
                },
                new()
                {
                    Handle = 2002,
                    ProcessId = 8000,
                    Title = "计算器",
                    ProcessName = "计算器",
                    ExecutablePath = HostExePath,
                    AppUserModelId = CalculatorAumid,
                    AppKey = string.Empty,
                    IsActive = false
                },
                new()
                {
                    Handle = 2003,
                    ProcessId = 8000,
                    Title = "计算器 - 科学型",
                    ProcessName = "计算器",
                    ExecutablePath = HostExePath,
                    AppUserModelId = CalculatorAumid.ToUpperInvariant(),
                    AppKey = string.Empty,
                    IsActive = false
                },
                new()
                {
                    Handle = 2004,
                    ProcessId = 8000,
                    Title = "Microsoft Store",
                    ProcessName = "Microsoft Store",
                    ExecutablePath = HostExePath,
                    AppUserModelId = StoreAumid,
                    AppKey = UwpAppIdentity.BuildAppKey(StoreAumid),
                    IsActive = false
                }
            };

            var snap1 = mgr.BuildSnapshot(runningWindows);
            AssertEx.Equal(0, snap1.PinnedSlots.Count);
            AssertEx.Equal(3, snap1.RunningOnlySlots.Count, "Settings, Calculator, and Store must never merge under ApplicationFrameHost.");

            var settingsSlot = snap1.RunningOnlySlots[0];
            AssertEx.Equal(UwpAppIdentity.BuildAppKey(SettingsAumid), settingsSlot.AppKey);
            AssertEx.Equal(UwpAppIdentity.BuildAppsFolderPath(SettingsAumid), settingsSlot.TargetPath);
            AssertEx.Equal(SettingsAumid, settingsSlot.AppUserModelId);
            AssertEx.Equal("设置", settingsSlot.DisplayName);
            AssertEx.Equal(1, settingsSlot.RunningCount);

            var calcSlot = snap1.RunningOnlySlots[1];
            AssertEx.Equal(UwpAppIdentity.BuildAppKey(CalculatorAumid), calcSlot.AppKey);
            AssertEx.Equal(UwpAppIdentity.BuildAppsFolderPath(CalculatorAumid), calcSlot.TargetPath);
            AssertEx.Equal(2, calcSlot.RunningCount, "Two windows with the same Calculator AUMID must group into one Dock slot.");

            var storeSlot = snap1.RunningOnlySlots[2];
            AssertEx.Equal(UwpAppIdentity.BuildAppKey(StoreAumid), storeSlot.AppKey);
            AssertEx.Equal(UwpAppIdentity.BuildAppsFolderPath(StoreAumid), storeSlot.TargetPath);
            AssertEx.Equal(1, storeSlot.RunningCount);

            // Pin Calculator via shell:AppsFolder\<AUMID> and verify deduplication + running window matching
            AssertEx.True(mgr.PinItem(calcSlot.TargetPath, "计算器"));
            AssertEx.False(mgr.PinItem($"shell:AppsFolder/{CalculatorAumid.ToLowerInvariant()}", "计算器"));

            var snap2 = mgr.BuildSnapshot(runningWindows);
            AssertEx.Equal(1, snap2.PinnedSlots.Count);
            AssertEx.Equal(2, snap2.PinnedSlots[0].RunningCount);
            AssertEx.Equal(CalculatorAumid, snap2.PinnedSlots[0].AppUserModelId);
            AssertEx.Equal(2, snap2.RunningOnlySlots.Count, "Settings and Store remain separate unpinned slots.");

            // Unresolved ApplicationFrameHost window (null AUMID) must not emit HostExePath as TargetPath or merge with others
            var unresolvedSnap = mgr.BuildSnapshot(
            [
                new RunningWindowInfo
                {
                    Handle = 3001,
                    ProcessId = 8000,
                    Title = "未知应用 A",
                    ProcessName = "ApplicationFrameHost",
                    ExecutablePath = HostExePath,
                    AppUserModelId = null,
                    AppKey = "applicationframehost"
                },
                new RunningWindowInfo
                {
                    Handle = 3002,
                    ProcessId = 8000,
                    Title = "未知应用 B",
                    ProcessName = "ApplicationFrameHost",
                    ExecutablePath = HostExePath,
                    AppUserModelId = null,
                    AppKey = "applicationframehost"
                }
            ]);
            AssertEx.Equal(2, unresolvedSnap.RunningOnlySlots.Count);
            AssertEx.Equal(string.Empty, unresolvedSnap.RunningOnlySlots[0].TargetPath);
            AssertEx.Equal(string.Empty, unresolvedSnap.RunningOnlySlots[1].TargetPath);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void ShellIconService_ExtractsTransparentPbgra32IconForSystemUwpAppViaAppsFolder()
    {
        var svc = new ShellIconService();

        // Windows Settings is present on all Windows 10/11 installations.
        var settingsIcon = svc.GetIconForWindowAsync(
            hwnd: 0,
            fallbackExePath: HostExePath,
            pixelSize: 128,
            appUserModelId: SettingsAumid).GetAwaiter().GetResult();

        AssertEx.True(settingsIcon is not null, "Windows Settings UWP icon should be extracted via shell:AppsFolder.");
        AssertEx.Equal(PixelFormats.Pbgra32, settingsIcon!.Format);
        AssertEx.True(settingsIcon.IsFrozen, "Extracted UWP icon must be frozen for cross-thread WPF use.");

        var w = settingsIcon.PixelWidth;
        var h = settingsIcon.PixelHeight;
        AssertEx.True(w >= 32 && h >= 32, $"Unexpected Settings icon dimensions: {w}x{h}.");

        var stride = w * 4;
        var pixels = new byte[stride * h];
        settingsIcon.CopyPixels(pixels, stride, 0);

        var visiblePixels = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var b = pixels[i];
            var g = pixels[i + 1];
            var r = pixels[i + 2];
            var a = pixels[i + 3];
            if (a == 0)
            {
                AssertEx.True(b == 0 && g == 0 && r == 0, "Transparent pixel must have zeroed RGB.");
            }
            else
            {
                AssertEx.True(b <= a && g <= a && r <= a, "Pixel must be valid premultiplied Pbgra32.");
                if (a > 128)
                    visiblePixels++;
            }
        }
        AssertEx.True(visiblePixels > 0, "Extracted Settings icon must contain visible non-transparent pixels.");

        // Both running-window lookup (with ApplicationFrameHost.exe) and pinned-path lookup hit the same AUMID cache entry
        AssertEx.True(svc.TryGetCachedIconForWindow(0, HostExePath, 128, out var cachedByWindow, SettingsAumid));
        AssertEx.True(ReferenceEquals(settingsIcon, cachedByWindow));

        AssertEx.True(svc.TryGetCachedIconForPath(UwpAppIdentity.BuildAppsFolderPath(SettingsAumid), 128, out var cachedByPath));
        AssertEx.True(ReferenceEquals(settingsIcon, cachedByPath));

        // Must NOT fall back to extracting ApplicationFrameHost.exe generic icon when AUMID is absent
        var unresolvedHostIcon = svc.GetIconForWindowAsync(
            hwnd: 0,
            fallbackExePath: HostExePath,
            pixelSize: 128,
            appUserModelId: null).GetAwaiter().GetResult();
        AssertEx.True(unresolvedHostIcon is null, "ApplicationFrameHost.exe without resolvable AUMID/HWND must not extract host exe generic icon.");
    }

    private static BitmapSource CreateSolidTestBitmap(byte r, byte g, byte b)
    {
        const int size = 16;
        const int stride = size * 4;
        var pixels = new byte[stride * size];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }
}
