using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.Tests;

public sealed class MemoryAndResourceLifecycleTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint hdc, ref BITMAPINFOHEADER pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint hObject);

    [TestFact]
    public void ShellIconService_EnforcesLruCapacityLimitAndEvictsOldestEntries()
    {
        using var svc = new ShellIconService(maxCacheEntries: 3);
        AssertEx.Equal(3, svc.MaxCacheEntries);

        var b1 = CreateFrozenBitmap(16, 16, 200, 10, 10);
        var b2 = CreateFrozenBitmap(16, 16, 10, 200, 10);
        var b3 = CreateFrozenBitmap(16, 16, 10, 10, 200);
        var b4 = CreateFrozenBitmap(16, 16, 200, 200, 10);

        var k1 = ShellIconService.BuildPathCacheKey(@"C:\Apps\one.exe", 64);
        var k2 = ShellIconService.BuildPathCacheKey(@"C:\Apps\two.exe", 64);
        var k3 = ShellIconService.BuildPathCacheKey(@"C:\Apps\three.exe", 64);
        var k4 = ShellIconService.BuildPathCacheKey(@"C:\Apps\four.exe", 64);

        svc.PutInLru(k1, b1);
        svc.PutInLru(k2, b2);
        svc.PutInLru(k3, b3);
        AssertEx.Equal(3, svc.CachedEntryCount);

        // Touch k1 so k2 becomes the least-recently-used entry
        AssertEx.True(svc.TryGetCachedIconForPath(@"C:\Apps\one.exe", 64, out var hit1));
        AssertEx.True(ReferenceEquals(b1, hit1));

        // Adding k4 must evict k2 while preserving k1, k3, k4
        svc.PutInLru(k4, b4);
        AssertEx.Equal(3, svc.CachedEntryCount);
        AssertEx.False(svc.TryGetCachedIconForPath(@"C:\Apps\two.exe", 64, out _), "Least-recently-used entry must be evicted.");
        AssertEx.True(svc.TryGetCachedIconForPath(@"C:\Apps\one.exe", 64, out _), "Recently touched entry must remain cached.");
        AssertEx.True(svc.TryGetCachedIconForPath(@"C:\Apps\three.exe", 64, out _));
        AssertEx.True(svc.TryGetCachedIconForPath(@"C:\Apps\four.exe", 64, out _));

        // Overwriting an existing key must not grow entry count
        var b4Updated = CreateFrozenBitmap(16, 16, 128, 128, 128);
        svc.PutInLru(k4, b4Updated);
        AssertEx.Equal(3, svc.CachedEntryCount);
        AssertEx.True(svc.TryGetCachedIconForPath(@"C:\Apps\four.exe", 64, out var gotUpdated));
        AssertEx.True(ReferenceEquals(b4Updated, gotUpdated));
    }

    [TestFact]
    public void ShellIconService_PruneDeadWindowEntries_RemovesOnlyClosedHwndKeys()
    {
        using var svc = new ShellIconService(maxCacheEntries: 16);
        var bmp = CreateFrozenBitmap(16, 16, 80, 160, 240);

        svc.PutInLru(ShellIconService.BuildWindowCacheKey(1001, 64), bmp);
        svc.PutInLru(ShellIconService.BuildWindowCacheKey(2002, 64), bmp);
        svc.PutInLru(ShellIconService.BuildPathCacheKey(@"C:\Apps\keep.exe", 64), bmp);
        AssertEx.Equal(3, svc.CachedEntryCount);

        var pruned = svc.PruneDeadWindowEntries(hwnd => hwnd == 2002);
        AssertEx.Equal(1, pruned);
        AssertEx.Equal(2, svc.CachedEntryCount);

        AssertEx.False(svc.TryGetCachedIconForWindow(1001, null, 64, out _));
        AssertEx.True(svc.TryGetCachedIconForWindow(2002, null, 64, out _));
        AssertEx.True(svc.TryGetCachedIconForPath(@"C:\Apps\keep.exe", 64, out _));
    }

    [TestFact]
    public void ShellIconService_Dispose_ClearsCachesReleasesEventHandlersAndIsIdempotent()
    {
        var svc = new ShellIconService(maxCacheEntries: 8);
        var bmp = CreateFrozenBitmap(16, 16, 255, 128, 0);
        svc.PutInLru(ShellIconService.BuildPathCacheKey(@"C:\Apps\sample.exe", 64), bmp);

        var callbackInvocations = 0;
        svc.IconCacheInvalidated += (_, _) => callbackInvocations++;

        svc.Dispose();
        AssertEx.Equal(0, svc.CachedEntryCount);

        // Dispose must clear event handlers and remain safe when called repeatedly
        svc.InvalidateIconCacheForPath(@"C:\Apps\sample.exe");
        AssertEx.Equal(0, callbackInvocations);

        svc.Dispose();
        AssertEx.Equal(0, svc.CachedEntryCount);
    }

    [TestFact]
    public void IconBitmapConverter_DownscalesOversizedBitmapsToRequestedMaxPixelSizeAndPreservesPbgra32Invariants()
    {
        // Verify ComputePhysicalIconPixels stays bounded at <= 128px even at 200% DPI
        AssertEx.Equal(32, ShellIconService.ComputePhysicalIconPixels(16, 1.5));
        AssertEx.Equal(48, ShellIconService.ComputePhysicalIconPixels(32, 1.25));
        AssertEx.Equal(64, ShellIconService.ComputePhysicalIconPixels(44, 1.25));
        AssertEx.Equal(96, ShellIconService.ComputePhysicalIconPixels(48, 1.5));
        AssertEx.Equal(128, ShellIconService.ComputePhysicalIconPixels(80, 2.0));

        // Build a 256x256 straight-alpha DIB with transparent corners and opaque interior
        const int srcSize = 256;
        var bih = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = srcSize,
            biHeight = -srcSize,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        var hbm = CreateDIBSection(0, ref bih, 0, out var bits, 0, 0);
        AssertEx.True(hbm != 0);
        try
        {
            var raw = new byte[srcSize * srcSize * 4];
            for (var y = 0; y < srcSize; y++)
            {
                for (var x = 0; x < srcSize; x++)
                {
                    var idx = (y * srcSize + x) * 4;
                    var inside = x >= 32 && x < srcSize - 32 && y >= 32 && y < srcSize - 32;
                    if (inside)
                    {
                        raw[idx] = 220;
                        raw[idx + 1] = 140;
                        raw[idx + 2] = 60;
                        raw[idx + 3] = 255;
                    }
                    else
                    {
                        // Dirty RGB under A==0 to verify scrubbing survives downscale
                        raw[idx] = 255;
                        raw[idx + 1] = 255;
                        raw[idx + 2] = 255;
                        raw[idx + 3] = 0;
                    }
                }
            }
            Marshal.Copy(raw, 0, bits, raw.Length);

            var downscaled = IconBitmapConverter.ConvertHBitmapToBitmapSource(
                hbm,
                requireAlphaChannel: true,
                rejectThumbnailFrame: false,
                maxPixelSize: 64);

            AssertEx.True(downscaled is not null);
            AssertEx.Equal(64, downscaled!.PixelWidth);
            AssertEx.Equal(64, downscaled.PixelHeight);
            AssertEx.Equal(PixelFormats.Pbgra32, downscaled.Format);
            AssertEx.True(downscaled.IsFrozen);

            var outPixels = new byte[64 * 64 * 4];
            downscaled.CopyPixels(outPixels, 64 * 4, 0);

            // Corners remain fully transparent with zeroed RGB
            AssertEx.Equal((byte)0, outPixels[0]);
            AssertEx.Equal((byte)0, outPixels[3]);

            // Center remains opaque with preserved blue channel
            var centerIdx = (32 * 64 + 32) * 4;
            AssertEx.Equal((byte)255, outPixels[centerIdx + 3]);
            AssertEx.Equal((byte)220, outPixels[centerIdx]);

            // Every pixel obeys Pbgra32 premultiplied invariants
            for (var i = 0; i < outPixels.Length; i += 4)
            {
                var a = outPixels[i + 3];
                if (a == 0)
                {
                    AssertEx.True(outPixels[i] == 0 && outPixels[i + 1] == 0 && outPixels[i + 2] == 0);
                }
                else
                {
                    AssertEx.True(outPixels[i] <= a && outPixels[i + 1] <= a && outPixels[i + 2] <= a);
                }
            }
        }
        finally
        {
            DeleteObject(hbm);
        }
    }

    [TestFact]
    public void FullscreenMonitorService_StartStopDispose_DoesNotDuplicateOrLeakWinEventHooks()
    {
        var svc = new FullscreenMonitorService();
        var notifications = 0;
        svc.FullscreenStateChanged += (_, _) => notifications++;

        svc.Start();
        var initialHooks = svc.ActiveHookCount;
        AssertEx.True(initialHooks > 0, "Start should register WinEvent hooks.");

        // Calling Start again must not register duplicate hooks
        svc.Start();
        AssertEx.Equal(initialHooks, svc.ActiveHookCount);

        svc.Stop();
        AssertEx.Equal(0, svc.ActiveHookCount);

        svc.Dispose();
        svc.Dispose(); // Idempotent
        AssertEx.Equal(0, svc.ActiveHookCount);

        // Start after Dispose must remain a no-op
        svc.Start();
        AssertEx.Equal(0, svc.ActiveHookCount);
        AssertEx.False(svc.IsFullscreenActive);
        AssertEx.Equal(0, notifications);
    }

    [TestFact]
    public void WindowTrackerService_StartStopDispose_DoesNotDuplicateOrLeakWinEventHooks()
    {
        var svc = new WindowTrackerService();
        svc.RegisterExcludedWindow(12345);

        svc.Start();
        var initialHooks = svc.ActiveHookCount;
        AssertEx.True(initialHooks > 0, "Start should register WinEvent hooks.");

        // Calling Start again must not duplicate hooks
        svc.Start();
        AssertEx.Equal(initialHooks, svc.ActiveHookCount);

        svc.Stop();
        AssertEx.Equal(0, svc.ActiveHookCount);

        svc.Dispose();
        svc.Dispose(); // Idempotent
        AssertEx.Equal(0, svc.ActiveHookCount);
        AssertEx.Equal(0, svc.GetRunningWindows().Count);

        // Start after Dispose must remain a no-op
        svc.Start();
        AssertEx.Equal(0, svc.ActiveHookCount);
    }

    [TestFact]
    public void DockMagnificationCalculator_ComputeScalesInto_MatchesComputeScales()
    {
        double[] centers = [25, 75, 125, 175, 225];
        var expected = DockMagnificationCalculator.ComputeScales(120, centers, enabled: true, maxScale: 1.45, radius: 130);
        var actual = new double[centers.Length];
        DockMagnificationCalculator.ComputeScalesInto(120, centers, actual, enabled: true, maxScale: 1.45, radius: 130);

        for (var i = 0; i < centers.Length; i++)
            AssertEx.Near(expected[i], actual[i], 1e-9);

        DockMagnificationCalculator.ComputeScalesInto(null, centers, actual, enabled: true, maxScale: 1.45, radius: 130);
        for (var i = 0; i < centers.Length; i++)
            AssertEx.Near(1.0, actual[i], 1e-9);
    }

    [TestFact]
    public void DockIntellihideEvaluator_SpanOverload_MatchesStringOverload()
    {
        string[] samples =
        [
            "",
            "Progman",
            "workerw",
            "Shell_TrayWnd",
            "TopLevelWindowForOverflowXamlIsland",
            "Chrome_WidgetWin_1",
            "Notepad"
        ];

        foreach (var sample in samples)
        {
            AssertEx.Equal(
                DockIntellihideEvaluator.IsIgnoredShellClass(sample),
                DockIntellihideEvaluator.IsIgnoredShellClass(sample.AsSpan()),
                $"Mismatch for class name '{sample}'.");
        }
    }

    [TestFact]
    public void ProcessMemoryTrimmer_RequestTrim_DebouncesRapidCallsIntoSingleExecution()
    {
        var trimCount = 0;
        using var trimmedSignal = new ManualResetEventSlim(false);
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        using var trimmer = new ProcessMemoryTrimmer(
            utcNowProvider: () => now,
            trimExecutor: () =>
            {
                Interlocked.Increment(ref trimCount);
                trimmedSignal.Set();
                return true;
            },
            defaultDelay: TimeSpan.FromMilliseconds(90),
            cooldown: TimeSpan.Zero);

        // Rapidly request 5 trims within ~40ms — must coalesce into a single debounced execution
        for (var i = 0; i < 5; i++)
        {
            AssertEx.True(trimmer.RequestTrim());
            Thread.Sleep(10);
        }

        AssertEx.True(trimmedSignal.Wait(TimeSpan.FromSeconds(2)), "Debounced trim should fire after delay.");
        // Wait past another debounce interval to verify strictly one-shot (non-periodic) behavior
        Thread.Sleep(160);
        AssertEx.Equal(1, Volatile.Read(ref trimCount));
    }

    [TestFact]
    public void ProcessMemoryTrimmer_EnforcesCooldownWindowAndAllowsExecutionAfterCooldown()
    {
        var trimCount = 0;
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var debouncedSignal = new ManualResetEventSlim(false);

        using var trimmer = new ProcessMemoryTrimmer(
            utcNowProvider: () => now,
            trimExecutor: () =>
            {
                var count = Interlocked.Increment(ref trimCount);
                if (count >= 3)
                    debouncedSignal.Set();
                return true;
            },
            defaultDelay: TimeSpan.FromMilliseconds(40),
            cooldown: TimeSpan.FromSeconds(15));

        // First call executes immediately
        AssertEx.True(trimmer.TryTrimNow());
        AssertEx.Equal(1, trimCount);

        // Calls within the 15s cooldown window must be deduplicated/skipped
        now = now.AddSeconds(5);
        AssertEx.False(trimmer.TryTrimNow());
        now = now.AddSeconds(9.9);
        AssertEx.False(trimmer.TryTrimNow());
        AssertEx.Equal(1, trimCount);

        // Debounced request firing while still inside cooldown must also be skipped
        AssertEx.True(trimmer.RequestTrim(TimeSpan.FromMilliseconds(30)));
        Thread.Sleep(100);
        AssertEx.Equal(1, Volatile.Read(ref trimCount));

        // Once 15s cooldown has elapsed, immediate trim succeeds again
        now = now.AddSeconds(0.2);
        AssertEx.True(trimmer.TryTrimNow());
        AssertEx.Equal(2, trimCount);

        // Advance past cooldown again and verify debounced RequestTrim executes
        now = now.AddSeconds(16);
        AssertEx.True(trimmer.RequestTrim(TimeSpan.FromMilliseconds(30)));
        AssertEx.True(debouncedSignal.Wait(TimeSpan.FromSeconds(2)), "Trim after cooldown should execute.");
        AssertEx.Equal(3, Volatile.Read(ref trimCount));
    }

    [TestFact]
    public void ProcessMemoryTrimmer_DefersDebouncedRequestUntilCooldownElapses()
    {
        var trimCount = 0;
        using var secondTrimSignal = new ManualResetEventSlim(false);

        using var trimmer = new ProcessMemoryTrimmer(
            trimExecutor: () =>
            {
                var count = Interlocked.Increment(ref trimCount);
                if (count >= 2)
                    secondTrimSignal.Set();
                return true;
            },
            defaultDelay: TimeSpan.FromMilliseconds(20),
            cooldown: TimeSpan.FromMilliseconds(180));

        AssertEx.True(trimmer.TryTrimNow());
        AssertEx.Equal(1, trimCount);

        // Requested during cooldown: skipped immediately, but re-armed to run after cooldown.
        AssertEx.True(trimmer.RequestTrim(TimeSpan.FromMilliseconds(10)));
        AssertEx.True(secondTrimSignal.Wait(TimeSpan.FromSeconds(3)), "Deferred trim should execute after cooldown.");
        AssertEx.Equal(2, Volatile.Read(ref trimCount));
    }

    [TestFact]
    public void ProcessMemoryTrimmer_SwallowsExecutorExceptionsSafely()
    {
        var attemptCount = 0;
        var shouldThrow = true;
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var recoveredSignal = new ManualResetEventSlim(false);

        using var trimmer = new ProcessMemoryTrimmer(
            utcNowProvider: () => now,
            trimExecutor: () =>
            {
                Interlocked.Increment(ref attemptCount);
                if (shouldThrow)
                    throw new UnauthorizedAccessException("Simulated access denied on working set trim.");

                recoveredSignal.Set();
                return true;
            },
            defaultDelay: TimeSpan.FromMilliseconds(30),
            cooldown: TimeSpan.FromSeconds(15));

        // Synchronous path must swallow exception and return false
        AssertEx.False(trimmer.TryTrimNow());
        AssertEx.Equal(1, Volatile.Read(ref attemptCount));

        // Debounced background path must also swallow exception without crashing
        now = now.AddSeconds(20);
        AssertEx.True(trimmer.RequestTrim(TimeSpan.FromMilliseconds(30)));
        Thread.Sleep(120);
        AssertEx.Equal(2, Volatile.Read(ref attemptCount));

        // Trimmer remains healthy and succeeds once executor stops throwing after cooldown
        shouldThrow = false;
        now = now.AddSeconds(20);
        AssertEx.True(trimmer.RequestTrim(TimeSpan.FromMilliseconds(30)));
        AssertEx.True(recoveredSignal.Wait(TimeSpan.FromSeconds(2)), "Trimmer should recover cleanly after prior exceptions.");
        AssertEx.Equal(3, Volatile.Read(ref attemptCount));
    }

    [TestFact]
    public void ProcessMemoryTrimmer_Dispose_CancelsPendingTrimAndIsIdempotent()
    {
        var trimCount = 0;
        var trimmer = new ProcessMemoryTrimmer(
            trimExecutor: () =>
            {
                Interlocked.Increment(ref trimCount);
                return true;
            },
            defaultDelay: TimeSpan.FromMilliseconds(120),
            cooldown: TimeSpan.Zero);

        AssertEx.True(trimmer.RequestTrim());
        trimmer.Dispose();
        trimmer.Dispose(); // Idempotent

        // Requests after Dispose must be rejected cleanly
        AssertEx.False(trimmer.RequestTrim());
        AssertEx.False(trimmer.TryTrimNow());

        Thread.Sleep(220);
        AssertEx.Equal(0, Volatile.Read(ref trimCount));
    }

    private static BitmapSource CreateFrozenBitmap(int width, int height, byte r, byte g, byte b)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }

        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }
}
