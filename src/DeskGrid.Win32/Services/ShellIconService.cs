using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;
using DeskGrid.Core.Abstractions;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

public sealed class ShellIconService : IFileOperationsService, IDisposable
{
    public const int DefaultMaxCacheEntries = 128;
    private const int MinHighResIconPx = 32;
    private const int MaxHighResIconPx = 128;
    private const int MaxTransientIconPx = 48;
    private const uint WindowIconTimeoutMs = 150;
    private static readonly Guid ShellItemImageFactoryGuid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    private sealed record LruEntry(string Key, BitmapSource Value);

    private readonly int _maxCacheEntries;
    private readonly object _lruLock = new();
    private readonly Dictionary<string, LinkedListNode<LruEntry>> _lruMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<LruEntry> _lruList = new();
    private readonly ConcurrentDictionary<string, Task<BitmapSource?>> _inFlightLoads = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<nint, string> _hwndAumidCache = new();

    // Dedicated background STA worker queue so IShellItemImageFactory / SHGetFileInfo COM calls
    // NEVER execute on or block the WPF UI thread. Lazily started on first async request to keep startup lean.
    private readonly BlockingCollection<Action> _staQueue = new();
    private readonly object _workerStartLock = new();
    private Thread? _staWorker;
    private volatile bool _disposed;

    public event EventHandler<string>? IconCacheInvalidated;

    public int MaxCacheEntries => _maxCacheEntries;

    public int CachedEntryCount
    {
        get
        {
            lock (_lruLock)
                return _lruMap.Count;
        }
    }

    public ShellIconService(int maxCacheEntries = DefaultMaxCacheEntries)
    {
        _maxCacheEntries = Math.Max(1, maxCacheEntries);
    }

    private void EnsureStaWorkerStarted()
    {
        if (_disposed || _staWorker is not null)
            return;

        lock (_workerStartLock)
        {
            if (_disposed || _staWorker is not null)
                return;

            var worker = new Thread(RunStaWorkerLoop)
            {
                Name = "DeskGrid.ShellIconStaWorker",
                IsBackground = true
            };
            if (OperatingSystem.IsWindows())
                worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            _staWorker = worker;
        }
    }

    private void RunStaWorkerLoop()
    {
        foreach (var work in _staQueue.GetConsumingEnumerable())
        {
            try
            {
                work();
            }
            catch
            {
                // Isolate individual shell extraction exceptions
            }
        }
    }

    private Task<T> RunOnStaWorkerAsync<T>(Func<T> func, CancellationToken cancellationToken)
    {
        if (_disposed)
            return Task.FromResult(default(T)!);

        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<T>(cancellationToken);

        EnsureStaWorkerStarted();
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _staQueue.Add(() =>
            {
                if (_disposed || cancellationToken.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(cancellationToken);
                    return;
                }

                try
                {
                    tcs.TrySetResult(func());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
        }
        catch (Exception) when (_disposed || _staQueue.IsAddingCompleted)
        {
            return Task.FromResult(default(T)!);
        }

        return tcs.Task;
    }

    /// <summary>
    /// Computes a crisp physical pixel size for shell icon extraction based on actual display size * DPI,
    /// snapping to compact native buckets (32/48/64/96/128) so 256x256 bitmaps never bloat working set.
    /// </summary>
    public static int ComputePhysicalIconPixels(double displayDipSize, double dpiScale = 1.0)
    {
        var safeDpi = Math.Max(1.0, dpiScale);
        var desired = (int)Math.Ceiling(Math.Max(16.0, displayDipSize) * safeDpi);
        if (desired <= 32) return 32;
        if (desired <= 48) return 48;
        if (desired <= 64) return 64;
        if (desired <= 96) return 96;
        return MaxHighResIconPx;
    }

    private bool TryGetFromLru(string cacheKey, out BitmapSource? icon)
    {
        lock (_lruLock)
        {
            if (_lruMap.TryGetValue(cacheKey, out var node))
            {
                _lruList.Remove(node);
                _lruList.AddFirst(node);
                icon = node.Value.Value;
                return true;
            }
        }

        icon = null;
        return false;
    }

    internal void PutInLru(string cacheKey, BitmapSource icon)
    {
        if (icon.CanFreeze && !icon.IsFrozen)
            icon.Freeze();

        lock (_lruLock)
        {
            if (_lruMap.TryGetValue(cacheKey, out var existing))
            {
                existing.Value = new LruEntry(cacheKey, icon);
                _lruList.Remove(existing);
                _lruList.AddFirst(existing);
                return;
            }

            var node = new LinkedListNode<LruEntry>(new LruEntry(cacheKey, icon));
            _lruList.AddFirst(node);
            _lruMap[cacheKey] = node;

            while (_lruMap.Count > _maxCacheEntries && _lruList.Last is { } oldest)
            {
                _lruList.RemoveLast();
                _lruMap.Remove(oldest.Value.Key);
            }
        }
    }

    public void ClearCache()
    {
        lock (_lruLock)
        {
            _lruMap.Clear();
            _lruList.Clear();
        }
        _hwndAumidCache.Clear();
    }

    /// <summary>
    /// Removes stale HWND-keyed icon and AUMID entries for windows that no longer exist.
    /// </summary>
    public int PruneDeadWindowEntries(Func<nint, bool>? isWindowAlive = null)
    {
        var checkAlive = isWindowAlive ?? NativeMethods.IsWindow;
        var removed = 0;

        foreach (var hwnd in _hwndAumidCache.Keys)
        {
            if (!checkAlive(hwnd) && _hwndAumidCache.TryRemove(hwnd, out _))
                removed++;
        }

        lock (_lruLock)
        {
            var node = _lruList.First;
            while (node is not null)
            {
                var next = node.Next;
                var key = node.Value.Key;
                if (key.StartsWith("hwnd:", StringComparison.OrdinalIgnoreCase))
                {
                    var sep = key.IndexOf('|', 5);
                    var slice = sep > 5 ? key.AsSpan(5, sep - 5) : key.AsSpan(5);
                    if (nint.TryParse(slice, out var hwnd) && !checkAlive(hwnd))
                    {
                        _lruList.Remove(node);
                        _lruMap.Remove(key);
                        removed++;
                    }
                }
                node = next;
            }
        }

        return removed;
    }

    internal static string BuildAumidCacheKey(string aumid, int requestPx) =>
        UwpAppIdentity.TryNormalizeAumid(aumid, out var normalized)
            ? $"aumid:{normalized.ToLowerInvariant()}|{requestPx}"
            : $"aumid:{aumid.Trim().ToLowerInvariant()}|{requestPx}";

    internal static string BuildPathCacheKey(string path, int requestPx)
    {
        if (UwpAppIdentity.TryExtractAumidFromAppsFolderPath(path, out var aumid))
            return BuildAumidCacheKey(aumid, requestPx);

        if (MsixAppIdentity.TryParseWindowsAppsExecutable(path, out var packageInfo))
            return $"msix:{packageInfo.PackageFullName.ToLowerInvariant()}\\{packageInfo.RelativeExecutablePath.ToLowerInvariant()}|{requestPx}";

        var normalized = SystemShellCatalog.TryNormalizeShellPath(path, out var canonicalShellPath)
            ? canonicalShellPath
            : path;
        return $"path:{normalized}|{requestPx}";
    }

    internal static string BuildWindowCacheKey(nint hwnd, int requestPx) => $"hwnd:{hwnd}|{requestPx}";

    internal static string ResolvePreferredWindowCacheKey(
        nint hwnd,
        string? fallbackExePath,
        string? appUserModelId,
        int requestPx)
    {
        if (TryExtractExplicitAumid(fallbackExePath, appUserModelId, out var aumid))
            return BuildAumidCacheKey(aumid, requestPx);

        if (!string.IsNullOrWhiteSpace(fallbackExePath) &&
            !UwpAppIdentity.IsApplicationFrameHostPath(fallbackExePath))
        {
            return BuildPathCacheKey(fallbackExePath, requestPx);
        }

        return BuildWindowCacheKey(hwnd, requestPx);
    }

    private static bool TryExtractExplicitAumid(string? fallbackExePath, string? appUserModelId, out string aumid)
    {
        if (UwpAppIdentity.TryNormalizeAumid(appUserModelId, out aumid))
            return true;

        if (UwpAppIdentity.TryExtractAumidFromAppsFolderPath(fallbackExePath, out aumid))
            return true;

        aumid = string.Empty;
        return false;
    }

    private void RememberHwndAumid(nint hwnd, string aumid)
    {
        if (hwnd == 0 || string.IsNullOrWhiteSpace(aumid))
            return;

        if (_hwndAumidCache.Count > 64)
        {
            foreach (var key in _hwndAumidCache.Keys)
            {
                if (!NativeMethods.IsWindow(key))
                    _hwndAumidCache.TryRemove(key, out _);
            }
        }

        _hwndAumidCache[hwnd] = aumid;
    }

    public void InvalidateIconCacheForPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        string normalizedPath;
        string prefix;
        string? secondaryInFlightPrefix = null;
        if (UwpAppIdentity.TryExtractAumidFromAppsFolderPath(path, out var aumid))
        {
            normalizedPath = UwpAppIdentity.BuildAppsFolderPath(aumid);
            var lowerAumid = aumid.ToLowerInvariant();
            prefix = $"aumid:{lowerAumid}|";
            secondaryInFlightPrefix = $"win-aumid:{lowerAumid}|";
        }
        else if (MsixAppIdentity.TryParseWindowsAppsExecutable(path, out var packageInfo))
        {
            normalizedPath = packageInfo.NormalizedExecutablePath;
            prefix = $"msix:{packageInfo.PackageFullName.ToLowerInvariant()}\\{packageInfo.RelativeExecutablePath.ToLowerInvariant()}|";
        }
        else
        {
            normalizedPath = SystemShellCatalog.TryNormalizeShellPath(path, out var canonicalShellPath)
                ? canonicalShellPath
                : path.Trim();
            prefix = $"path:{normalizedPath}|";
        }

        lock (_lruLock)
        {
            var keysToRemove = new List<string>();
            foreach (var key in _lruMap.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    keysToRemove.Add(key);
            }

            foreach (var key in keysToRemove)
            {
                if (_lruMap.Remove(key, out var node))
                    _lruList.Remove(node);
            }
        }

        foreach (var key in _inFlightLoads.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                (secondaryInFlightPrefix is not null && key.StartsWith(secondaryInFlightPrefix, StringComparison.OrdinalIgnoreCase)))
            {
                _inFlightLoads.TryRemove(key, out _);
            }
        }

        var handlers = IconCacheInvalidated;
        if (handlers is null)
            return;

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler<string>)handler)(this, normalizedPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ShellIconService] IconCacheInvalidated handler threw for '{normalizedPath}': {ex}");
            }
        }
    }

    public EmptyRecycleBinResult EmptyRecycleBin(nint ownerHwnd = 0, bool noConfirmation = true)
    {
        var result = ShellNamespaceHelper.EmptyRecycleBin(ownerHwnd, noConfirmation);
        if (result is EmptyRecycleBinResult.Emptied or EmptyRecycleBinResult.AlreadyEmpty)
            InvalidateIconCacheForPath(SystemShellCatalog.RecycleBinPath);

        return result;
    }

    /// <summary>
    /// Fast non-blocking O(1) LRU cache check for UI threads.
    /// </summary>
    public bool TryGetCachedIconForPath(string path, int pixelSize, out BitmapSource? icon)
    {
        icon = null;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var requestPx = Math.Clamp(pixelSize, MinHighResIconPx, MaxHighResIconPx);
        return TryGetFromLru(BuildPathCacheKey(path, requestPx), out icon);
    }

    /// <summary>
    /// Fast non-blocking O(1) LRU cache check for running window icons on UI threads.
    /// Isolates UWP apps hosted by ApplicationFrameHost.exe strictly by their AUMID.
    /// </summary>
    public bool TryGetCachedIconForWindow(
        nint hwnd,
        string? fallbackExePath,
        int pixelSize,
        out BitmapSource? icon,
        string? appUserModelId = null)
    {
        icon = null;
        var requestPx = Math.Clamp(pixelSize, MinHighResIconPx, MaxHighResIconPx);

        if (TryExtractExplicitAumid(fallbackExePath, appUserModelId, out var explicitAumid))
        {
            if (TryGetFromLru(BuildAumidCacheKey(explicitAumid, requestPx), out icon))
                return true;

            if (hwnd != 0 && TryGetFromLru(BuildWindowCacheKey(hwnd, requestPx), out icon))
                return true;

            return false;
        }

        if (UwpAppIdentity.IsApplicationFrameHostPath(fallbackExePath))
        {
            // Never share or read an icon cached under ApplicationFrameHost.exe.
            if (hwnd != 0 &&
                _hwndAumidCache.TryGetValue(hwnd, out var cachedAumid) &&
                TryGetFromLru(BuildAumidCacheKey(cachedAumid, requestPx), out icon))
            {
                return true;
            }

            if (hwnd != 0 && TryGetFromLru(BuildWindowCacheKey(hwnd, requestPx), out icon))
                return true;

            return false;
        }

        if (!string.IsNullOrWhiteSpace(fallbackExePath) &&
            TryGetFromLru(BuildPathCacheKey(fallbackExePath, requestPx), out icon))
        {
            return true;
        }

        if (hwnd != 0 && TryGetFromLru(BuildWindowCacheKey(hwnd, requestPx), out icon))
            return true;

        return false;
    }

    /// <summary>
    /// Asynchronously loads a shell icon on the dedicated background STA worker thread
    /// with LRU caching and in-flight deduplication (never blocks UI thread).
    /// </summary>
    public Task<BitmapSource?> GetIconForPathAsync(string path, int pixelSize = 128, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Task.FromResult<BitmapSource?>(null);

        var requestPx = Math.Clamp(pixelSize, MinHighResIconPx, MaxHighResIconPx);
        var cacheKey = BuildPathCacheKey(path, requestPx);
        if (TryGetFromLru(cacheKey, out var cached))
            return Task.FromResult<BitmapSource?>(cached);

        var loadTask = _inFlightLoads.GetOrAdd(cacheKey, _ => LoadPathIconCoreAsync(cacheKey, path, requestPx));
        return cancellationToken.CanBeCanceled
            ? loadTask.WaitAsync(cancellationToken)
            : loadTask;
    }

    /// <summary>
    /// Extracts an icon for a transient bulk UI surface (e.g. the Start panel's app picker)
    /// without reading or writing the global LRU cache, so bulk enumeration cannot evict hot
    /// Dock/desktop icons. Icon size is capped at 48px, and cancelling
    /// <paramref name="cancellationToken"/> skips queued work on the STA worker queue promptly.
    /// </summary>
    public async Task<BitmapSource?> GetTransientIconForPathAsync(
        string path,
        int pixelSize,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var requestPx = Math.Clamp(pixelSize, MinHighResIconPx, MaxTransientIconPx);
        if (cancellationToken.IsCancellationRequested)
            return null;

        try
        {
            return await RunOnStaWorkerAsync(
                () => ExtractIconForPathCore(path, requestPx),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Asynchronously loads a running window icon on the dedicated background STA worker thread
    /// with non-blocking SendMessageTimeout(SMTO_ABORTIFHUNG) and LRU caching.
    /// </summary>
    public Task<BitmapSource?> GetIconForWindowAsync(
        nint hwnd,
        string? fallbackExePath = null,
        int pixelSize = 128,
        CancellationToken cancellationToken = default) =>
        GetIconForWindowAsync(hwnd, fallbackExePath, pixelSize, appUserModelId: null, cancellationToken);

    /// <summary>
    /// Asynchronously loads a running window icon on the dedicated background STA worker thread,
    /// resolving UWP / ApplicationFrameHost.exe apps by AUMID via shell:AppsFolder\&lt;AUMID&gt;.
    /// </summary>
    public Task<BitmapSource?> GetIconForWindowAsync(
        nint hwnd,
        string? fallbackExePath,
        int pixelSize,
        string? appUserModelId,
        CancellationToken cancellationToken = default)
    {
        var requestPx = Math.Clamp(pixelSize, MinHighResIconPx, MaxHighResIconPx);
        if (TryGetCachedIconForWindow(hwnd, fallbackExePath, requestPx, out var cached, appUserModelId))
            return Task.FromResult<BitmapSource?>(cached);

        string dedupeKey;
        if (TryExtractExplicitAumid(fallbackExePath, appUserModelId, out var explicitAumid))
        {
            dedupeKey = $"win-aumid:{explicitAumid.ToLowerInvariant()}|{requestPx}";
        }
        else if (UwpAppIdentity.IsApplicationFrameHostPath(fallbackExePath))
        {
            dedupeKey = $"win-uwp:{hwnd}|{requestPx}";
        }
        else if (!string.IsNullOrWhiteSpace(fallbackExePath))
        {
            dedupeKey = $"win:{fallbackExePath}|{hwnd}|{requestPx}";
        }
        else
        {
            dedupeKey = BuildWindowCacheKey(hwnd, requestPx);
        }

        var loadTask = _inFlightLoads.GetOrAdd(
            dedupeKey,
            _ => LoadWindowIconCoreAsync(dedupeKey, hwnd, fallbackExePath, appUserModelId, requestPx));
        return cancellationToken.CanBeCanceled
            ? loadTask.WaitAsync(cancellationToken)
            : loadTask;
    }

    private async Task<BitmapSource?> LoadPathIconCoreAsync(string cacheKey, string path, int requestPx)
    {
        try
        {
            var icon = await RunOnStaWorkerAsync(() => ExtractIconForPathCore(path, requestPx), CancellationToken.None)
                .ConfigureAwait(false);
            if (icon is not null)
                PutInLru(cacheKey, icon);
            return icon;
        }
        finally
        {
            _inFlightLoads.TryRemove(cacheKey, out _);
        }
    }

    private async Task<BitmapSource?> LoadWindowIconCoreAsync(
        string dedupeKey,
        nint hwnd,
        string? fallbackExePath,
        string? appUserModelId,
        int requestPx)
    {
        try
        {
            return await RunOnStaWorkerAsync(
                () => ExtractIconForWindowCore(hwnd, fallbackExePath, appUserModelId, requestPx),
                CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _inFlightLoads.TryRemove(dedupeKey, out _);
        }
    }

    public BitmapSource? GetIconForPath(string path, int pixelSize = 128)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var requestPx = Math.Clamp(pixelSize, MinHighResIconPx, MaxHighResIconPx);
        var cacheKey = BuildPathCacheKey(path, requestPx);
        if (TryGetFromLru(cacheKey, out var cached))
            return cached;

        var icon = ExtractIconForPathCore(path, requestPx);
        if (icon is not null)
            PutInLru(cacheKey, icon);

        return icon;
    }

    public BitmapSource? GetIconForWindow(
        nint hwnd,
        string? fallbackExePath = null,
        int pixelSize = 128,
        string? appUserModelId = null)
    {
        var requestPx = Math.Clamp(pixelSize, MinHighResIconPx, MaxHighResIconPx);
        if (TryGetCachedIconForWindow(hwnd, fallbackExePath, requestPx, out var cached, appUserModelId))
            return cached;

        return ExtractIconForWindowCore(hwnd, fallbackExePath, appUserModelId, requestPx);
    }

    private BitmapSource? ExtractIconForWindowCore(
        nint hwnd,
        string? fallbackExePath,
        string? appUserModelId,
        int requestPx)
    {
        var hasExplicitAumid = TryExtractExplicitAumid(fallbackExePath, appUserModelId, out var effectiveAumid);
        var isHostProcess = UwpAppIdentity.IsApplicationFrameHostPath(fallbackExePath);

        if (!hasExplicitAumid && hwnd != 0)
        {
            if (isHostProcess)
            {
                var resolved = UwpAppResolver.TryResolveWindowAumid(hwnd);
                if (!string.IsNullOrEmpty(resolved))
                    effectiveAumid = resolved;
            }
            else if (string.IsNullOrWhiteSpace(fallbackExePath) &&
                     UwpAppResolver.IsApplicationFrameHostWindow(hwnd, out var hostPid))
            {
                isHostProcess = true;
                var resolved = UwpAppResolver.TryResolveWindowAumid(hwnd, hostPid);
                if (!string.IsNullOrEmpty(resolved))
                    effectiveAumid = resolved;
            }
        }

        if (!string.IsNullOrEmpty(effectiveAumid))
        {
            RememberHwndAumid(hwnd, effectiveAumid);
            var aumidKey = BuildAumidCacheKey(effectiveAumid, requestPx);
            if (TryGetFromLru(aumidKey, out var cachedAumidIcon))
                return cachedAumidIcon;

            var fromAumid = TryGetAppsFolderIcon(UwpAppIdentity.BuildAppsFolderPath(effectiveAumid), requestPx);
            if (fromAumid is not null)
            {
                PutInLru(aumidKey, fromAumid);
                return fromAumid;
            }
        }

        // Never extract or cache icons from ApplicationFrameHost.exe directly.
        if (!isHostProcess &&
            !string.IsNullOrWhiteSpace(fallbackExePath) &&
            !UwpAppIdentity.IsAppsFolderPath(fallbackExePath) &&
            File.Exists(fallbackExePath))
        {
            var pathKey = BuildPathCacheKey(fallbackExePath, requestPx);
            if (TryGetFromLru(pathKey, out var cachedExe))
                return cachedExe;

            var fromExe = ExtractIconForPathCore(fallbackExePath, requestPx);
            if (fromExe is not null)
            {
                PutInLru(pathKey, fromExe);
                return fromExe;
            }
        }

        if (hwnd == 0)
            return null;

        var winKey = BuildWindowCacheKey(hwnd, requestPx);
        if (TryGetFromLru(winKey, out var cachedWin))
            return cachedWin;

        var fromWin = ExtractIconFromWindowHandle(hwnd, requestPx);
        if (fromWin is not null)
            PutInLru(winKey, fromWin);
        return fromWin;
    }

    private static BitmapSource? ExtractIconForPathCore(string path, int requestPx)
    {
        BitmapSource? icon;
        if (SystemShellCatalog.TryNormalizeShellPath(path, out var canonicalShellPath))
        {
            icon = ShellNamespaceHelper.ExtractShellClsidIcon(canonicalShellPath, requestPx);
        }
        else if (UwpAppIdentity.TryNormalizeAppsFolderPath(path, out var canonicalAppsFolderPath))
        {
            icon = TryGetAppsFolderIcon(canonicalAppsFolderPath, requestPx);
        }
        else if (MsixAppIdentity.IsWindowsAppsExecutablePath(path))
        {
            icon = TryGetPackagedAppIcon(path, requestPx)
                ?? TryGetShellItemBitmap(path, requestPx)
                ?? TryGetShellImageListIcon(path, requestPx)
                ?? TryGetShGetFileInfoIcon(path, requestPx);
        }
        else
        {
            icon = TryGetShellItemBitmap(path, requestPx)
                ?? TryGetShellImageListIcon(path, requestPx)
                ?? TryGetShGetFileInfoIcon(path, requestPx);
        }

        if (icon is not null && icon.CanFreeze && !icon.IsFrozen)
            icon.Freeze();

        return icon;
    }

    private static BitmapSource? ExtractIconFromWindowHandle(nint hwnd, int requestPx)
    {
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
            return null;

        nint hIcon = QueryWindowIconNonBlocking(hwnd, NativeMethods.ICON_BIG);
        if (hIcon == 0)
            hIcon = QueryWindowIconNonBlocking(hwnd, NativeMethods.ICON_SMALL2);
        if (hIcon == 0)
            hIcon = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCL_HICON);
        if (hIcon == 0)
            hIcon = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCL_HICONSM);

        if (hIcon == 0)
            return null;

        // Shared window/class icon handle is owned by the target window/class; do not call DestroyIcon.
        return IconBitmapConverter.ConvertHIconToBitmapSource(hIcon, maxPixelSize: requestPx);
    }

    private static nint QueryWindowIconNonBlocking(nint hwnd, nint iconType)
    {
        var ok = NativeMethods.SendMessageTimeout(
            hwnd,
            NativeMethods.WM_GETICON,
            iconType,
            0,
            NativeMethods.SMTO_ABORTIFHUNG | NativeMethods.SMTO_NORMAL,
            WindowIconTimeoutMs,
            out var result);
        return ok != 0 ? (nint)result : 0;
    }

    private static bool IsIconOnlyFileExtension(string path)
    {
        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext))
            return false;

        return ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".url", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ico", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".bat", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".com", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".msi", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ps1", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".vbs", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".appref-ms", StringComparison.OrdinalIgnoreCase);
    }

    private static BitmapSource? TryGetPackagedAppIcon(string executablePath, int pixelSize)
    {
        if (!MsixAppIdentity.TryResolvePackageLogoPath(executablePath, pixelSize, out var logoPath))
            return null;

        return IconBitmapConverter.LoadImageFileToPbgra32(logoPath, maxPixelSize: pixelSize);
    }

    private static BitmapSource? TryGetAppsFolderIcon(string canonicalAppsFolderPath, int pixelSize)
    {
        if (!UwpAppIdentity.TryNormalizeAppsFolderPath(canonicalAppsFolderPath, out var normalizedPath))
            return null;

        NativeMethods.IShellItemImageFactory? factory = null;
        try
        {
            var hr = NativeMethods.SHCreateItemFromParsingName(
                normalizedPath,
                0,
                ShellItemImageFactoryGuid,
                out factory);
            if (hr != 0 || factory is null)
                return null;

            var size = new NativeMethods.SIZE { cx = pixelSize, cy = pixelSize };

            // Primary extraction: SIIGBF_ICONONLY + high-DPI sizing -> detached frozen Pbgra32 transparent icon.
            var icon = TryGetBitmapFromImageFactory(
                factory,
                size,
                NativeMethods.SIIGBF.SIIGBF_RESIZETOFIT | NativeMethods.SIIGBF.SIIGBF_BIGGERSIZEOK | NativeMethods.SIIGBF.SIIGBF_ICONONLY,
                requireAlphaChannel: true,
                rejectThumbnailFrame: true);

            // Secondary fallback for legacy/plated UWP tile icons without alpha or exact-size icon assets.
            icon ??= TryGetBitmapFromImageFactory(
                factory,
                size,
                NativeMethods.SIIGBF.SIIGBF_RESIZETOFIT | NativeMethods.SIIGBF.SIIGBF_ICONONLY,
                requireAlphaChannel: false,
                rejectThumbnailFrame: false);

            if (icon is not null && icon.CanFreeze && !icon.IsFrozen)
                icon.Freeze();

            return icon;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ShellIconService] Failed to extract AppsFolder icon for '{normalizedPath}': {ex.Message}");
            return null;
        }
        finally
        {
            if (factory is not null)
                Marshal.ReleaseComObject(factory);
        }
    }

    private static BitmapSource? TryGetBitmapFromImageFactory(
        NativeMethods.IShellItemImageFactory factory,
        NativeMethods.SIZE size,
        NativeMethods.SIIGBF flags,
        bool requireAlphaChannel,
        bool rejectThumbnailFrame)
    {
        nint hBitmap = 0;
        try
        {
            var hr = factory.GetImage(size, flags, out hBitmap);
            if (hr != 0 || hBitmap == 0)
                return null;

            return IconBitmapConverter.ConvertHBitmapToBitmapSource(
                hBitmap,
                requireAlphaChannel: requireAlphaChannel,
                rejectThumbnailFrame: rejectThumbnailFrame,
                maxPixelSize: Math.Max(size.cx, size.cy));
        }
        finally
        {
            if (hBitmap != 0)
                NativeMethods.DeleteObject(hBitmap);
        }
    }

    private static BitmapSource? TryGetShellItemBitmap(string path, int pixelSize)
    {
        var isDirectory = Directory.Exists(path);
        var isFile = !isDirectory && File.Exists(path);
        if (!isDirectory && !isFile)
            return null;

        // Directories (including custom-icon folders and system folders) and shortcuts/executables
        // must request SIIGBF_ICONONLY so Windows returns a clean transparent icon rather than a
        // thumbnail-cache folder preview with opaque/white-card artifacts.
        var iconOnly = isDirectory || IsIconOnlyFileExtension(path);

        nint hBitmap = 0;
        try
        {
            var hr = NativeMethods.SHCreateItemFromParsingName(path, 0, ShellItemImageFactoryGuid, out var factory);
            if (hr != 0 || factory is null)
                return null;

            try
            {
                var size = new NativeMethods.SIZE { cx = pixelSize, cy = pixelSize };
                var flags = NativeMethods.SIIGBF.SIIGBF_RESIZETOFIT | NativeMethods.SIIGBF.SIIGBF_BIGGERSIZEOK;
                if (iconOnly)
                    flags |= NativeMethods.SIIGBF.SIIGBF_ICONONLY;

                hr = factory.GetImage(size, flags, out hBitmap);
                if (hr != 0 || hBitmap == 0)
                    return null;

                return IconBitmapConverter.ConvertHBitmapToBitmapSource(
                    hBitmap,
                    requireAlphaChannel: iconOnly,
                    rejectThumbnailFrame: iconOnly,
                    maxPixelSize: pixelSize);
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != 0)
                NativeMethods.DeleteObject(hBitmap);
        }
    }

    private static BitmapSource? TryGetShellImageListIcon(string path, int pixelSize)
    {
        var shfi = new NativeMethods.SHFILEINFO();
        var flags = NativeMethods.SHGFI_SYSICONINDEX;
        uint attrs = 0;

        if (!File.Exists(path) && !Directory.Exists(path))
        {
            flags |= NativeMethods.SHGFI_USEFILEATTRIBUTES;
            attrs = string.IsNullOrEmpty(Path.GetExtension(path))
                ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY
                : NativeMethods.FILE_ATTRIBUTE_NORMAL;
        }

        try
        {
            var res = NativeMethods.SHGetFileInfo(path, attrs, ref shfi, (uint)Marshal.SizeOf(shfi), flags);
            if (res == 0)
                return null;

            return IconBitmapConverter.TryExtractFromSystemImageList(shfi.iIcon, pixelSize);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? TryGetShGetFileInfoIcon(string path, int maxPixelSize)
    {
        var shfi = new NativeMethods.SHFILEINFO();
        var flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON;
        uint attrs = 0;

        if (!File.Exists(path) && !Directory.Exists(path))
        {
            flags |= NativeMethods.SHGFI_USEFILEATTRIBUTES;
            attrs = string.IsNullOrEmpty(Path.GetExtension(path))
                ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY
                : NativeMethods.FILE_ATTRIBUTE_NORMAL;
        }

        NativeMethods.SHGetFileInfo(path, attrs, ref shfi, (uint)Marshal.SizeOf(shfi), flags);
        if (shfi.hIcon == 0)
            return null;

        try
        {
            return IconBitmapConverter.ConvertHIconToBitmapSource(shfi.hIcon, maxPixelSize: maxPixelSize);
        }
        catch
        {
            return null;
        }
        finally
        {
            NativeMethods.DestroyIcon(shfi.hIcon);
        }
    }

    public void OpenPath(string path, string? arguments = null, bool asAdmin = false)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        if (SystemShellCatalog.TryNormalizeShellPath(path, out var canonicalShellPath))
        {
            ShellNamespaceHelper.LaunchShellClsid(canonicalShellPath);
            return;
        }

        if (UwpAppIdentity.TryNormalizeAppsFolderPath(path, out var canonicalAppsFolderPath))
        {
            var uwpPsi = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = false
            };
            uwpPsi.ArgumentList.Add(canonicalAppsFolderPath);
            using var uwpProc = Process.Start(uwpPsi);
            return;
        }

        var psi = new ProcessStartInfo
        {
            FileName = path,
            Arguments = arguments ?? string.Empty,
            UseShellExecute = true
        };

        if (asAdmin)
            psi.Verb = "runas";

        if (File.Exists(path))
            psi.WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty;

        using var proc = Process.Start(psi);
    }

    public void RevealInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        if (File.Exists(path) || Directory.Exists(path))
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
        }
    }

    public bool MoveToRecycleBin(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
            return false;

        var op = new NativeMethods.SHFILEOPSTRUCT
        {
            wFunc = NativeMethods.FO_DELETE,
            pFrom = path + '\0' + '\0',
            fFlags = NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION | NativeMethods.FOF_SILENT | NativeMethods.FOF_NOERRORUI
        };

        var result = NativeMethods.SHFileOperation(ref op);
        var moved = result == 0 && !op.fAnyOperationsAborted;
        if (moved)
            InvalidateIconCacheForPath(SystemShellCatalog.RecycleBinPath);
        return moved;
    }

    public string? ResolveShortcutTarget(string lnkPath)
    {
        if (!File.Exists(lnkPath) || !lnkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            var link = (NativeMethods.IShellLinkW)new NativeMethods.ShellLink();
            try
            {
                var file = (NativeMethods.IPersistFile)link;
                file.Load(lnkPath, 0);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, 0, 0);
                var resolved = sb.ToString();
                return string.IsNullOrWhiteSpace(resolved) ? null : resolved;
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }
        catch
        {
            return null;
        }
    }

    public string RenameFileSystemEntry(string fullPath, string newName)
    {
        var sanitized = newName.Trim();
        if (string.IsNullOrWhiteSpace(sanitized) || sanitized.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("文件名包含非法字符。", nameof(newName));

        var parentDir = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("无法确定父目录。");

        var destination = Path.Combine(parentDir, sanitized);
        if (string.Equals(fullPath, destination, StringComparison.OrdinalIgnoreCase))
            return fullPath;

        if (Directory.Exists(fullPath))
            Directory.Move(fullPath, destination);
        else if (File.Exists(fullPath))
            File.Move(fullPath, destination);
        else
            throw new FileNotFoundException("找不到目标文件或目录。", fullPath);

        return destination;
    }

    public string TransferIntoFolder(string sourcePath, string destinationFolder, bool copy)
    {
        if (!Directory.Exists(destinationFolder))
            throw new DirectoryNotFoundException($"目标目录不存在: {destinationFolder}");

        var trimmed = sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        var destination = GetUniqueDestinationPath(destinationFolder, name);

        if (string.Equals(Path.GetFullPath(trimmed), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            return destination;

        var sameVolume = string.Equals(Path.GetPathRoot(trimmed), Path.GetPathRoot(destinationFolder), StringComparison.OrdinalIgnoreCase);
        var shouldCopy = copy || !sameVolume;

        if (Directory.Exists(trimmed))
        {
            if (shouldCopy)
                CopyDirectoryRecursive(trimmed, destination);
            else
                Directory.Move(trimmed, destination);
        }
        else if (File.Exists(trimmed))
        {
            if (shouldCopy)
                File.Copy(trimmed, destination);
            else
                File.Move(trimmed, destination);
        }

        return destination;
    }

    private static string GetUniqueDestinationPath(string folder, string name)
    {
        var candidate = Path.Combine(folder, name);
        if (!File.Exists(candidate) && !Directory.Exists(candidate))
            return candidate;

        var baseName = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 1; i < 1000; i++)
        {
            candidate = Path.Combine(folder, $"{baseName} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }

        return Path.Combine(folder, $"{baseName}_{Guid.NewGuid():N}{ext}");
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)));
        foreach (var dir in Directory.GetDirectories(sourceDir))
            CopyDirectoryRecursive(dir, Path.Combine(destDir, Path.GetFileName(dir)));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        IconCacheInvalidated = null;

        try { _staQueue.CompleteAdding(); } catch { }

        Thread? worker;
        lock (_workerStartLock)
        {
            worker = _staWorker;
            _staWorker = null;
        }

        if (worker is not null && worker.IsAlive && !ReferenceEquals(worker, Thread.CurrentThread))
        {
            try { worker.Join(millisecondsTimeout: 500); } catch { }
        }

        try { _staQueue.Dispose(); } catch { }

        _inFlightLoads.Clear();
        ClearCache();
    }
}
