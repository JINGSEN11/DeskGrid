using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.Tests;

public sealed class MsixIconResolutionTests
{
    private const string MuseExePath = @"C:\Program Files\WindowsApps\Facebook.Muse_7.16.0.0_x64__8xx8rvfyw5nnt\Muse.Root.exe";
    private const string MuseChromeHostPath = @"C:\Program Files\WindowsApps\Facebook.Muse_7.16.0.0_x64__8xx8rvfyw5nnt\Muse.ChromeHost.exe";
    private const string OtherAppExePath = @"C:\Program Files\WindowsApps\VendorA.Sample_1.0.0.0_x64__aaa111\App.exe";
    private const string AnotherAppExePath = @"C:\Program Files\WindowsApps\VendorB.Sample_2.0.0.0_x64__bbb222\App.exe";

    [TestFact]
    public void MsixAppIdentity_RecognizesValidWindowsAppsPaths()
    {
        AssertEx.True(MsixAppIdentity.TryParseWindowsAppsExecutable(MuseExePath, out var muse));
        AssertEx.Equal(@"C:\Program Files\WindowsApps\Facebook.Muse_7.16.0.0_x64__8xx8rvfyw5nnt", muse.PackageRoot);
        AssertEx.Equal("Facebook.Muse_7.16.0.0_x64__8xx8rvfyw5nnt", muse.PackageFullName);
        AssertEx.Equal("Muse.Root.exe", muse.RelativeExecutablePath);
        AssertEx.Equal(MuseExePath, muse.NormalizedExecutablePath);
        AssertEx.Equal(@"C:\Program Files\WindowsApps\Facebook.Muse_7.16.0.0_x64__8xx8rvfyw5nnt\AppxManifest.xml", muse.ManifestPath);

        // Quotes, whitespace, and forward slashes
        var quotedSlash = "  \"c:/program files/windowsapps/Facebook.Muse_7.16.0.0_x64__8xx8rvfyw5nnt/Muse.Root.exe\"  ";
        AssertEx.True(MsixAppIdentity.TryParseWindowsAppsExecutable(quotedSlash, out var normalized));
        AssertEx.Equal(muse.PackageFullName, normalized.PackageFullName);
        AssertEx.Equal("Muse.Root.exe", normalized.RelativeExecutablePath);

        // Non-C drive WindowsApps root and nested executable
        var nestedPath = @"D:\WindowsApps\Vendor.App_1.2.3.0_x64__xyz999\bin\MyApp.exe";
        AssertEx.True(MsixAppIdentity.TryParseWindowsAppsExecutable(nestedPath, out var nested));
        AssertEx.Equal(@"D:\WindowsApps\Vendor.App_1.2.3.0_x64__xyz999", nested.PackageRoot);
        AssertEx.Equal("Vendor.App_1.2.3.0_x64__xyz999", nested.PackageFullName);
        AssertEx.Equal(@"bin\MyApp.exe", nested.RelativeExecutablePath);
        AssertEx.Equal(@"D:\WindowsApps\Vendor.App_1.2.3.0_x64__xyz999\AppxManifest.xml", nested.ManifestPath);
    }

    [TestFact]
    public void MsixAppIdentity_RejectsNonWindowsAppsAndInvalidPaths()
    {
        string?[] nonWindowsAppsPaths =
        [
            null,
            "",
            "   ",
            @"C:\Windows\notepad.exe",
            @"C:\Windows\System32\ApplicationFrameHost.exe",
            @"C:\Program Files\WindowsAppsFake\Foo_1.0.0.0_x64__abc\App.exe",
            @"C:\Users\Vincent\WindowsApps\Foo_1.0.0.0_x64__abc\App.exe",
            @"C:\Program Files\SomeApp\WindowsApps\Foo_1.0.0.0_x64__abc\App.exe",
            @"C:\Program Files\WindowsApps\",
            @"C:\Program Files\WindowsApps\Facebook.Muse_7.16.0.0_x64__8xx8rvfyw5nnt",
            @"C:\Program Files\WindowsApps\Facebook.Muse_7.16.0.0_x64__8xx8rvfyw5nnt\Assets\Square44x44Logo.png",
            @"C:\Program Files\WindowsApps\Foo_1.0.0.0_x64__abc\..\Bar\App.exe",
            @"\\server\share\WindowsApps\Foo_1.0.0.0_x64__abc\App.exe",
            @"shell:AppsFolder\Facebook.Muse_8xx8rvfyw5nnt!App",
            "C:\\Program Files\\WindowsApps\\Foo\\App.exe\r\n"
        ];

        foreach (var path in nonWindowsAppsPaths)
        {
            AssertEx.False(MsixAppIdentity.IsWindowsAppsExecutablePath(path), $"Should NOT classify as WindowsApps exe: <{path}>");
        }
    }

    [TestFact]
    public void MsixAppIdentity_ParsesManifestLogoCandidates_MatchingExecutableAndFallbacks()
    {
        const string manifest = """
            <?xml version="1.0" encoding="utf-8"?>
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                     xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10">
              <Identity Name="Facebook.Muse" Publisher="CN=Test" Version="7.16.0.0" />
              <Properties>
                <Logo>Assets\StoreLogo.png</Logo>
              </Properties>
              <Applications>
                <Application Id="ChromeHost" Executable="Muse.ChromeHost.exe" EntryPoint="Windows.FullTrustApplication">
                  <uap:VisualElements DisplayName="Helper" Square44x44Logo="Assets\Helper44.png" AppListEntry="none" />
                </Application>
                <Application Id="App" Executable="bin\Muse.Root.exe" EntryPoint="Windows.FullTrustApplication">
                  <uap:VisualElements DisplayName="Muse"
                                      Square150x150Logo="Assets\Square150x150Logo.png"
                                      Square44x44Logo="Assets\Square44x44Logo.png" />
                </Application>
              </Applications>
            </Package>
            """;

        // Exact executable match picks its own VisualElements, prioritizing Square44x44Logo over Square150x150Logo
        var appCandidates = MsixAppIdentity.ParseManifestLogoCandidates(manifest, "bin/Muse.Root.exe");
        AssertEx.Equal(3, appCandidates.Count);
        AssertEx.Equal(@"Assets\Square44x44Logo.png", appCandidates[0].RelativePath);
        AssertEx.Equal(44, appCandidates[0].BaseSize);
        AssertEx.Equal(@"Assets\Square150x150Logo.png", appCandidates[1].RelativePath);
        AssertEx.Equal(150, appCandidates[1].BaseSize);
        AssertEx.Equal(@"Assets\StoreLogo.png", appCandidates[2].RelativePath);

        // Exact match for helper executable selects helper's VisualElements
        var helperCandidates = MsixAppIdentity.ParseManifestLogoCandidates(manifest, "Muse.ChromeHost.exe");
        AssertEx.Equal(@"Assets\Helper44.png", helperCandidates[0].RelativePath);

        // Unlisted executable skips AppListEntry="none" and picks the visible primary Application
        var fallbackCandidates = MsixAppIdentity.ParseManifestLogoCandidates(manifest, "OtherLauncher.exe");
        AssertEx.Equal(@"Assets\Square44x44Logo.png", fallbackCandidates[0].RelativePath);

        // Legacy Win8.1 manifest without uap namespace
        const string legacyManifest = """
            <Package xmlns="http://schemas.microsoft.com/appx/2010/manifest">
              <Applications>
                <Application Id="App" Executable="Legacy.exe">
                  <VisualElements SmallLogo="Assets\Small.png" Logo="Assets\Tile.png" />
                </Application>
              </Applications>
            </Package>
            """;
        var legacyCandidates = MsixAppIdentity.ParseManifestLogoCandidates(legacyManifest, "Legacy.exe");
        AssertEx.Equal(2, legacyCandidates.Count);
        AssertEx.Equal(@"Assets\Small.png", legacyCandidates[0].RelativePath);
        AssertEx.Equal(@"Assets\Tile.png", legacyCandidates[1].RelativePath);

        // Malformed XML fails safely
        AssertEx.Equal(0, MsixAppIdentity.ParseManifestLogoCandidates("<not valid xml", "App.exe").Count);

        // DTD payload is prohibited
        const string dtdManifest = "<!DOCTYPE foo [<!ENTITY xxe 'bar'>]><Package>&xxe;</Package>";
        AssertEx.Equal(0, MsixAppIdentity.ParseManifestLogoCandidates(dtdManifest, "App.exe").Count);
    }

    [TestFact]
    public void MsixAppIdentity_SelectsBestLogoVariant_ForTargetSizeScaleAndUnplated()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridMsixLogoTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var assetsDir = Path.Combine(tempDir, "Assets");
            Directory.CreateDirectory(assetsDir);

            // Case 1: targetsize + altform-unplated vs lightunplated vs scale vs high contrast vs decoy file
            string[] museStyleFiles =
            [
                "Square44x44Logo.png",
                "Square44x44Logo.scale-100.png",
                "Square44x44Logo.scale-150.png",
                "Square44x44Logo.scale-200.png",
                "Square44x44Logo.scale-400.png",
                "Square44x44Logo.targetsize-16_altform-unplated.png",
                "Square44x44Logo.targetsize-48_altform-lightunplated.png",
                "Square44x44Logo.targetsize-48_altform-unplated.png",
                "Square44x44Logo.targetsize-256_altform-lightunplated.png",
                "Square44x44Logo.targetsize-256_altform-unplated.png",
                "Square44x44Logo.contrast-high_scale-200.png",
                "Square44x44LogoExtra.png"
            ];
            foreach (var name in museStyleFiles)
                File.WriteAllBytes(Path.Combine(assetsDir, name), [0]);

            var pick48 = MsixAppIdentity.SelectBestLogoVariant(tempDir, @"Assets\Square44x44Logo.png", 44, 48);
            AssertEx.Equal(Path.Combine(assetsDir, "Square44x44Logo.targetsize-48_altform-unplated.png"), pick48);

            var pick128 = MsixAppIdentity.SelectBestLogoVariant(tempDir, @"Assets\Square44x44Logo.png", 44, 128);
            AssertEx.Equal(Path.Combine(assetsDir, "Square44x44Logo.targetsize-256_altform-unplated.png"), pick128);

            // Case 2: scale-only variants (including when unqualified base file does not exist)
            var scaleOnlyDir = Path.Combine(tempDir, "ScaleOnly");
            Directory.CreateDirectory(scaleOnlyDir);
            string[] scaleFiles =
            [
                "Square44x44Logo.scale-100.png", // 44px
                "Square44x44Logo.scale-125.png", // 55px
                "Square44x44Logo.scale-150.png", // 66px
                "Square44x44Logo.scale-200.png", // 88px
                "Square44x44Logo.scale-400.png"  // 176px
            ];
            foreach (var name in scaleFiles)
                File.WriteAllBytes(Path.Combine(scaleOnlyDir, name), [0]);

            AssertEx.Equal(
                Path.Combine(scaleOnlyDir, "Square44x44Logo.scale-150.png"),
                MsixAppIdentity.SelectBestLogoVariant(tempDir, @"ScaleOnly\Square44x44Logo.png", 44, 64));
            AssertEx.Equal(
                Path.Combine(scaleOnlyDir, "Square44x44Logo.scale-400.png"),
                MsixAppIdentity.SelectBestLogoVariant(tempDir, @"ScaleOnly\Square44x44Logo.png", 44, 96));
            AssertEx.Equal(
                Path.Combine(scaleOnlyDir, "Square44x44Logo.scale-400.png"),
                MsixAppIdentity.SelectBestLogoVariant(tempDir, @"ScaleOnly\Square44x44Logo.png", 44, 256));

            // Path traversal must be rejected
            AssertEx.True(MsixAppIdentity.SelectBestLogoVariant(tempDir, @"..\outside.png", 44, 64) is null);

            // Missing logo returns null so caller falls back to Square150x150Logo
            AssertEx.True(MsixAppIdentity.SelectBestLogoVariant(tempDir, @"Assets\Missing.png", 44, 64) is null);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void ShellIconService_IsolatesCacheKeysForDifferentMsixPackagesAndSharesRunningAndPinned()
    {
        const int requestPx = 128;

        var museKey = ShellIconService.BuildPathCacheKey(MuseExePath, requestPx);
        var museChromeKey = ShellIconService.BuildPathCacheKey(MuseChromeHostPath, requestPx);
        var otherKey = ShellIconService.BuildPathCacheKey(OtherAppExePath, requestPx);
        var anotherKey = ShellIconService.BuildPathCacheKey(AnotherAppExePath, requestPx);

        AssertEx.True(museKey.StartsWith("msix:", StringComparison.OrdinalIgnoreCase));
        AssertEx.False(string.Equals(museKey, museChromeKey, StringComparison.OrdinalIgnoreCase));
        AssertEx.False(string.Equals(otherKey, anotherKey, StringComparison.OrdinalIgnoreCase),
            "Different MSIX packages sharing the exe name App.exe must not collide.");

        // Slash/case/quote normalization produces identical cache key
        var museSlashKey = ShellIconService.BuildPathCacheKey($"  \"{MuseExePath.Replace('\\', '/').ToUpperInvariant()}\"  ", requestPx);
        AssertEx.Equal(museKey, museSlashKey);

        var svc = new ShellIconService();
        var museBmp = CreateSolidTestBitmap(r: 20, g: 120, b: 240);
        var otherBmp = CreateSolidTestBitmap(r: 240, g: 80, b: 40);
        var anotherBmp = CreateSolidTestBitmap(r: 60, g: 200, b: 90);

        svc.PutInLru(museKey, museBmp);
        svc.PutInLru(otherKey, otherBmp);
        svc.PutInLru(anotherKey, anotherBmp);

        // Both pinned (TryGetCachedIconForPath) and running (TryGetCachedIconForWindow) hit the same MSIX cache entry
        AssertEx.True(svc.TryGetCachedIconForPath(MuseExePath, requestPx, out var pinnedMuse));
        AssertEx.True(ReferenceEquals(museBmp, pinnedMuse));

        AssertEx.True(svc.TryGetCachedIconForWindow(4001, MuseExePath, requestPx, out var runningMuse, appUserModelId: null));
        AssertEx.True(ReferenceEquals(museBmp, runningMuse));

        AssertEx.True(svc.TryGetCachedIconForWindow(4002, OtherAppExePath, requestPx, out var runningOther, appUserModelId: null));
        AssertEx.True(ReferenceEquals(otherBmp, runningOther));

        AssertEx.True(svc.TryGetCachedIconForWindow(4003, AnotherAppExePath, requestPx, out var runningAnother, appUserModelId: null));
        AssertEx.True(ReferenceEquals(anotherBmp, runningAnother));

        // Invalidating one package only evicts that package
        svc.InvalidateIconCacheForPath(OtherAppExePath);
        AssertEx.False(svc.TryGetCachedIconForPath(OtherAppExePath, requestPx, out _));
        AssertEx.True(svc.TryGetCachedIconForPath(AnotherAppExePath, requestPx, out var stillAnother));
        AssertEx.True(ReferenceEquals(anotherBmp, stillAnother));
        AssertEx.True(svc.TryGetCachedIconForPath(MuseExePath, requestPx, out var stillMuse));
        AssertEx.True(ReferenceEquals(museBmp, stillMuse));
    }

    [TestFact]
    public void IconBitmapConverter_LoadsPngToFrozenPremultipliedPbgra32AndDownscales()
    {
        var tempPng = Path.Combine(Path.GetTempPath(), "DeskGridMsixPng_" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            const int srcSize = 256;
            const int stride = srcSize * 4;
            var pixels = new byte[stride * srcSize];
            // Fill center with semi-transparent red (straight alpha Bgra32)
            for (var y = 64; y < 192; y++)
            {
                for (var x = 64; x < 192; x++)
                {
                    var idx = y * stride + x * 4;
                    pixels[idx] = 0;     // B
                    pixels[idx + 1] = 0; // G
                    pixels[idx + 2] = 255; // R
                    pixels[idx + 3] = 128; // A
                }
            }

            var srcBmp = BitmapSource.Create(srcSize, srcSize, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(srcBmp));
            using (var fs = File.Create(tempPng))
                encoder.Save(fs);

            var loaded = IconBitmapConverter.LoadImageFileToPbgra32(tempPng, maxPixelSize: 128);
            AssertEx.True(loaded is not null);
            AssertEx.Equal(PixelFormats.Pbgra32, loaded!.Format);
            AssertEx.True(loaded.IsFrozen);
            AssertEx.Equal(128, loaded.PixelWidth);
            AssertEx.Equal(128, loaded.PixelHeight);

            var outPixels = new byte[128 * 128 * 4];
            loaded.CopyPixels(outPixels, 128 * 4, 0);

            // Outer corner must be fully transparent with zeroed RGB
            AssertEx.Equal((byte)0, outPixels[3]);
            AssertEx.Equal((byte)0, outPixels[2]);

            // Center pixel must be premultiplied (R <= A, A > 0)
            var centerIdx = (64 * 128 + 64) * 4;
            var a = outPixels[centerIdx + 3];
            var r = outPixels[centerIdx + 2];
            AssertEx.True(a > 100 && a < 160, $"Expected semi-transparent alpha near 128, got {a}.");
            AssertEx.True(r <= a, $"Expected premultiplied R ({r}) <= A ({a}).");
        }
        finally
        {
            if (File.Exists(tempPng))
                File.Delete(tempPng);
        }
    }

    [TestFact]
    public void ShellIconService_ResolvesMusePackageIconEndToEndWhenInstalled()
    {
        if (!File.Exists(MuseExePath))
            return;

        AssertEx.True(MsixAppIdentity.TryResolvePackageLogoPath(MuseExePath, 128, out var logoPath));
        AssertEx.True(logoPath.EndsWith("Square44x44Logo.targetsize-256_altform-unplated.png", StringComparison.OrdinalIgnoreCase),
            $"Unexpected Muse logo variant selected: {logoPath}");

        var svc = new ShellIconService();
        var icon = svc.GetIconForPath(MuseExePath, 128);
        AssertEx.True(icon is not null);
        AssertEx.Equal(PixelFormats.Pbgra32, icon!.Format);
        AssertEx.True(icon.IsFrozen);
        AssertEx.Equal(128, icon.PixelWidth);
        AssertEx.Equal(128, icon.PixelHeight);

        AssertEx.True(svc.TryGetCachedIconForWindow(9999, MuseExePath, 128, out var cachedForWindow, appUserModelId: null));
        AssertEx.True(ReferenceEquals(icon, cachedForWindow));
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
