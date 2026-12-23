using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;
using Microsoft.Win32;

namespace DeskGrid.Win32.Services;

public sealed class TrayIconEntry
{
    public required string RuntimeKey { get; init; }
    public int[]? RuntimeId { get; init; }
    public required string RawTooltip { get; init; }
    public required string DisplayTitle { get; init; }
    public required TrayItemZone Zone { get; init; }
    public required TrayMatchSource MatchSource { get; init; }
    public string? RegistrySubKeyName { get; init; }
    public string? ResolvedExecutablePath { get; init; }
    public int? MatchedProcessId { get; init; }
    public string? MatchedProcessName { get; init; }
    public bool HasIconSnapshot { get; init; }
    public string? BuiltInGlyph { get; init; }
    public BitmapSource? Icon { get; init; }

    public bool HasNativeUiaElement => Zone != TrayItemZone.Inferred;

    public bool CanOpenFileLocation =>
        !string.IsNullOrWhiteSpace(ResolvedExecutablePath) && File.Exists(ResolvedExecutablePath);

    public bool CanActivateMainWindow =>
        MatchedProcessId.HasValue || !string.IsNullOrWhiteSpace(ResolvedExecutablePath) || HasNativeUiaElement;

    public bool CanTerminateProcess =>
        MatchedProcessId.HasValue &&
        SystemProcessSafetyGuard.CanSafelyTerminateProcess(
            MatchedProcessName,
            ResolvedExecutablePath,
            MatchedProcessId.Value,
            Environment.ProcessId);
}

public sealed record TrayEnumerationSnapshot(
    IReadOnlyList<TrayIconEntry> Items,
    bool IsOverflowColdStart);

/// <summary>
/// Zero-wake Windows 11 custom system tray enumeration, icon decoding, and interaction forwarding service.
/// Strictly on-demand (zero persistent background polling timers or hooks) with bounded LRU icon caches
/// to protect DeskGrid's ~20MB idle memory budget.
/// </summary>
public sealed class CustomSystemTrayService : IDisposable
{
    private const string DesktopWindowContentBridgeClass = "Windows.UI.Composition.DesktopWindowContentBridge";
    private const string NotifyIconSettingsSubKeyPath = @"Control Panel\NotifyIconSettings";
    private const int DefaultMaxSnapshotCacheEntries = 48;
    private const int DefaultMaxFileMetaCacheEntries = 128;
    private const int DefaultMaxSessionTooltipHints = 32;
    private const int DefaultMaxSessionRuntimeHints = 32;
    private static readonly TimeSpan RegistryCacheTtl = TimeSpan.FromSeconds(20);

    private static readonly HashSet<string> NonMainWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "IME",
        "MSCTFIME UI",
        "GDI+ Hook Window Class",
        "CicMarshalWndClass",
        "DummyDWMListenerWindow",
        "EdgeUiInputTopWndClass",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Progman",
        "WorkerW"
    };

    private sealed record SnapshotLruEntry(string Key, BitmapSource Value);
    private sealed record CachedFileVersionMeta(string? ProductName, string? FileDescription);

    private readonly ShellIconService _shellIconService;
    private readonly int _maxSnapshotCacheEntries;

    private readonly object _registryLock = new();
    private IReadOnlyList<NotifyIconSettingRecord> _cachedSettings = [];
    private DateTime _cachedSettingsUtc = DateTime.MinValue;
    private int _cachedSettingsSubKeyCount = -1;

    private readonly object _knownFolderLock = new();
    private readonly Dictionary<Guid, string?> _knownFolderCache = [];

    private readonly object _fileMetaLock = new();
    private readonly Dictionary<string, CachedFileVersionMeta> _fileMetaCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _snapshotLruLock = new();
    private readonly Dictionary<string, LinkedListNode<SnapshotLruEntry>> _snapshotLruMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<SnapshotLruEntry> _snapshotLruList = new();

    private readonly object _sessionHintLock = new();
    private readonly Dictionary<string, string> _sessionTooltipExeHints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _sessionRuntimeExeHints = new(StringComparer.OrdinalIgnoreCase);

    private volatile bool _disposed;

    public CustomSystemTrayService(
        ShellIconService shellIconService,
        int maxSnapshotCacheEntries = DefaultMaxSnapshotCacheEntries)
    {
        _shellIconService = shellIconService ?? throw new ArgumentNullException(nameof(shellIconService));
        _maxSnapshotCacheEntries = Math.Max(8, maxSnapshotCacheEntries);
    }

    /// <summary>
    /// On-demand background-thread enumeration of pinned (<c>Shell_TrayWnd</c> bridge) and
    /// overflow (<c>TopLevelWindowForOverflowXamlIsland</c> bridge) tray items without waking
    /// any hidden native taskbar or overflow window.
    /// </summary>
    public Task<TrayEnumerationSnapshot> EnumerateTrayIconsAsync(
        double dpiScale = 1.0,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed)
                return new TrayEnumerationSnapshot([], IsOverflowColdStart: false);

            var targetIconPx = ShellIconService.ComputePhysicalIconPixels(22.0, dpiScale);
            var rawItems = new List<(RawTrayItemDescriptor Descriptor, int[]? RuntimeId)>(24);

            // 1. Pinned icons under Shell_TrayWnd -> DesktopWindowContentBridge (works while SW_HIDE)
            var mainTray = NativeMethods.FindWindow("Shell_TrayWnd", null);
            if (mainTray != 0)
            {
                EnumerateBridgeNotifyIcons(mainTray, TrayItemZone.Pinned, rawItems, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 2. Overflow icons under TopLevelWindowForOverflowXamlIsland -> DesktopWindowContentBridge
            var overflowWindow = NativeMethods.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
            var isOverflowColdStart = overflowWindow == 0;
            if (overflowWindow != 0)
            {
                var beforeCount = rawItems.Count;
                EnumerateBridgeNotifyIcons(overflowWindow, TrayItemZone.Overflow, rawItems, cancellationToken);
                if (rawItems.Count == beforeCount)
                {
                    // Check whether Explorer created the window shell without an instantiated bridge yet
                    var bridge = NativeMethods.FindWindowEx(overflowWindow, 0, DesktopWindowContentBridgeClass, null);
                    if (bridge == 0)
                        isOverflowColdStart = true;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            var settings = GetNotifyIconSettingsCached();
            var runningProcesses = CollectRunningProcessSnapshots();

            var entries = new List<TrayIconEntry>(rawItems.Count + 8);
            var pass1Matches = new List<(RawTrayItemDescriptor Raw, MatchedTrayItemMetadata Metadata)>(rawItems.Count);
            var pass1RuntimeIds = new List<int[]?>(rawItems.Count);

            // Pass 1: Match all non-empty tooltips and live session hints first so consumed apps are recorded.
            foreach (var (raw, runtimeId) in rawItems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var meta = SystemTrayCatalogMatcher.MatchTrayItem(raw, settings, runningProcesses);
                if (meta.MatchSource == TrayMatchSource.None)
                {
                    meta = TryMatchFromSessionRuntimeHint(raw, settings, runningProcesses)
                           ?? TryMatchFromSessionTooltipHint(raw, settings, runningProcesses)
                           ?? meta;
                }

                pass1Matches.Add((raw, meta));
                pass1RuntimeIds.Add(runtimeId);
            }

            // Pass 2: Residual matching for empty-tooltip items (e.g. NTQQ with empty szTip).
            SystemTrayCatalogMatcher.ApplyEmptyTooltipResidualMatching(pass1Matches, settings, runningProcesses);

            var matchedMetaForDedup = new List<MatchedTrayItemMetadata>(pass1Matches.Count);
            for (var i = 0; i < pass1Matches.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (raw, meta) = pass1Matches[i];
                matchedMetaForDedup.Add(meta);

                var icon = await ResolveIconAsync(meta, targetIconPx, cancellationToken).ConfigureAwait(false);
                entries.Add(BuildEntry(raw, pass1RuntimeIds[i], meta, icon, runningProcesses));
            }

            // 3. Cold-start fallback when Explorer hasn't instantiated TopLevelWindowForOverflowXamlIsland yet
            if (isOverflowColdStart)
            {
                var inferred = SystemTrayCatalogMatcher.BuildColdStartInferredItems(
                    matchedMetaForDedup,
                    settings,
                    runningProcesses);
                foreach (var (raw, meta) in inferred)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var icon = await ResolveIconAsync(meta, targetIconPx, cancellationToken).ConfigureAwait(false);
                    entries.Add(BuildEntry(raw, runtimeId: null, meta, icon, runningProcesses));
                }
            }

            return new TrayEnumerationSnapshot(entries, isOverflowColdStart);
        }, cancellationToken);
    }

    /// <summary>
    /// Zero-wake left single-click via UIA <see cref="InvokePattern.Invoke"/>.
    /// Does not wake <c>Shell_TrayWnd</c> or move the mouse cursor.
    /// </summary>
    public Task<bool> InvokeLeftClickAsync(TrayIconEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Task.Run(async () =>
        {
            if (_disposed)
                return false;

            if (!entry.HasNativeUiaElement)
                return TryActivateProcessMainWindowCore(entry.MatchedProcessId, entry.ResolvedExecutablePath);

            try
            {
                var element = FindLiveAutomationElement(entry);
                if (element is null)
                    return TryActivateProcessMainWindowCore(entry.MatchedProcessId, entry.ResolvedExecutablePath);

                var shouldLearnRuntimeHint = ShouldLearnSessionHint(entry);
                var beforeFg = shouldLearnRuntimeHint ? NativeMethods.GetForegroundWindow() : 0;

                NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invokeObj) &&
                    invokeObj is InvokePattern invoke)
                {
                    invoke.Invoke();
                    if (shouldLearnRuntimeHint)
                        await ObserveForegroundAndRememberSessionHintAsync(entry, beforeFg).ConfigureAwait(false);
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CustomSystemTrayService] InvokeLeftClickAsync failed for '{entry.DisplayTitle}': {ex.Message}");
            }

            return TryActivateProcessMainWindowCore(entry.MatchedProcessId, entry.ResolvedExecutablePath);
        });
    }

    /// <summary>
    /// Left double-click: invokes UIA first, then if the matched process still has not acquired
    /// foreground focus after a brief settle window, activates/restores its main window directly
    /// (covering classic Win32 tray apps that strictly require <c>WM_LBUTTONDBLCLK</c>).
    /// </summary>
    public Task<bool> InvokeDoubleClickAsync(TrayIconEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Task.Run(async () =>
        {
            if (_disposed)
                return false;

            var shouldLearnRuntimeHint = ShouldLearnSessionHint(entry);
            var beforeFg = shouldLearnRuntimeHint ? NativeMethods.GetForegroundWindow() : 0;
            var invoked = false;
            if (entry.HasNativeUiaElement)
            {
                try
                {
                    var element = FindLiveAutomationElement(entry);
                    if (element is not null &&
                        element.TryGetCurrentPattern(InvokePattern.Pattern, out var invokeObj) &&
                        invokeObj is InvokePattern invoke)
                    {
                        NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                        invoke.Invoke();
                        invoked = true;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[CustomSystemTrayService] Double-click UIA invoke failed for '{entry.DisplayTitle}': {ex.Message}");
                }
            }

            if (invoked)
            {
                await Task.Delay(90).ConfigureAwait(false);
                if (shouldLearnRuntimeHint)
                {
                    var learned = TryCaptureAdoptedForegroundHint(entry, beforeFg);
                    if (!learned)
                        await ObserveForegroundAndRememberSessionHintAsync(entry, beforeFg, maxPolls: 3).ConfigureAwait(false);
                }

                if (IsProcessCurrentlyForeground(entry.MatchedProcessId, entry.ResolvedExecutablePath))
                    return true;
            }

            return TryActivateProcessMainWindowCore(entry.MatchedProcessId, entry.ResolvedExecutablePath) || invoked;
        });
    }

    /// <summary>
    /// Context menu action 1: Activates/restores the matched process's main window;
    /// falls back to UIA Invoke if no top-level window is matched.
    /// </summary>
    public Task<bool> ActivateMainWindowOrInvokeAsync(TrayIconEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Task.Run(() =>
        {
            if (_disposed)
                return false;

            if (TryActivateProcessMainWindowCore(entry.MatchedProcessId, entry.ResolvedExecutablePath))
                return true;

            if (entry.HasNativeUiaElement)
            {
                try
                {
                    var element = FindLiveAutomationElement(entry);
                    if (element is not null &&
                        element.TryGetCurrentPattern(InvokePattern.Pattern, out var invokeObj) &&
                        invokeObj is InvokePattern invoke)
                    {
                        NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                        invoke.Invoke();
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[CustomSystemTrayService] ActivateMainWindow UIA fallback failed: {ex.Message}");
                }
            }

            return false;
        });
    }

    /// <summary>
    /// Context menu action 2: Triggers the target tray app's native context menu via
    /// UIA <c>SetFocus + VK_APPS</c> without waking <c>Shell_TrayWnd</c>, then runs a short-lived
    /// (≤480ms) capture window to detect newly spawned menus that flew off to a screen corner or
    /// another monitor, pulling them back beside the original click cursor with a single
    /// flicker-free <c>SetWindowPos</c> and restoring any Explorer-displaced cursor position.
    /// When the clicked tray entry belongs to DeskGrid itself, bypasses UIA completely and invokes
    /// <paramref name="onShowOwnTrayMenuAt"/> directly at the original physical cursor coordinate.
    /// </summary>
    public Task<bool> TriggerNativeContextMenuAsync(
        TrayIconEntry entry,
        Action<int, int>? onShowOwnTrayMenuAt = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (_disposed)
            return Task.FromResult(false);

        // Capture exact physical cursor coordinate synchronously at click time before async scheduling.
        var hadOriginalCursor = NativeMethods.GetCursorPos(out var originalCursor);
        var ownPid = (uint)Environment.ProcessId;

        // DeskGrid's own tray entry: open our Fluent tray menu directly in place instead of
        // routing through hidden overflow UIA SetFocus + VK_APPS (which warps cursor to bottom-left).
        if (NativeContextMenuRelocationCalculator.ShouldUseOwnProcessDirectMenu(entry.MatchedProcessId, ownPid))
        {
            if (onShowOwnTrayMenuAt is not null)
            {
                onShowOwnTrayMenuAt(originalCursor.X, originalCursor.Y);
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        return Task.Run(async () =>
        {
            if (_disposed || !entry.HasNativeUiaElement)
                return false;

            const int cursorRestoreDelayMs = 60;
            const int menuCaptureTimeoutMs = 480;
            const int menuCapturePollIntervalMs = 22;

            try
            {
                var element = FindLiveAutomationElement(entry);
                if (element is null)
                    return false;

                var targetPids = ResolveCandidateProcessIdsUint(entry.MatchedProcessId, entry.ResolvedExecutablePath);
                var (targetWorkArea, targetMonitorBounds) = hadOriginalCursor
                    ? ResolveTargetMonitorAreas(originalCursor.X, originalCursor.Y)
                    : (default, default);

                // Snapshot existing visible popup/menu HWNDs before trigger so only newly spawned menus match.
                var existingPopupHwnds = CaptureVisiblePopupWindowHandles(ownPid);

                NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
                element.SetFocus();
                await Task.Delay(35).ConfigureAwait(false);

                var lastObservedFg = NativeMethods.GetForegroundWindow();
                NativeMethods.keybd_event(NativeMethods.VK_APPS, 0, 0, 0);
                NativeMethods.keybd_event(NativeMethods.VK_APPS, 0, NativeMethods.KEYEVENTF_KEYUP, 0);

                var triggerSentTick = Environment.TickCount64;
                var cursorRestoreDueTick = triggerSentTick + cursorRestoreDelayMs;
                var captureDeadlineTick = triggerSentTick + menuCaptureTimeoutMs;
                var cursorRestored = false;

                while (Environment.TickCount64 <= captureDeadlineTick)
                {
                    await Task.Delay(menuCapturePollIntervalMs).ConfigureAwait(false);

                    // Dynamically adopt newly focused external process PID after VK_APPS so custom
                    // non-#32768 tray menus whose static tooltip could not match a PID are still captured.
                    var currentFg = NativeMethods.GetForegroundWindow();
                    if (currentFg != lastObservedFg)
                    {
                        NativeMethods.GetWindowThreadProcessId(currentFg, out var fgPid);
                        var fgClass = currentFg != 0 ? NativeMethods.GetWindowClassName(currentFg) : string.Empty;
                        if (NativeContextMenuRelocationCalculator.ShouldAdoptForegroundProcessId(
                                lastObservedFg,
                                currentFg,
                                fgPid,
                                fgClass,
                                ownPid))
                        {
                            targetPids.Add(fgPid);
                            if (entry.MatchSource == TrayMatchSource.None ||
                                string.IsNullOrWhiteSpace(entry.RawTooltip) ||
                                string.IsNullOrWhiteSpace(entry.ResolvedExecutablePath))
                            {
                                var fgExePath = TryQueryProcessImagePath(fgPid);
                                RememberSessionTooltipExeHint(entry.RawTooltip, fgExePath);
                                if (ShouldLearnSessionHint(entry))
                                    RememberSessionRuntimeExeHint(entry.RuntimeKey, fgExePath);
                            }
                        }

                        lastObservedFg = currentFg;
                    }

                    if (hadOriginalCursor && !targetWorkArea.IsEmpty)
                    {
                        var newCandidates = EnumerateNewMenuCandidates(existingPopupHwnds, targetPids, ownPid);
                        var selected = NativeContextMenuRelocationCalculator.SelectBestCandidate(
                            newCandidates,
                            targetPids,
                            ownPid,
                            targetMonitorBounds);

                        if (selected.HasValue)
                        {
                            var decision = NativeContextMenuRelocationCalculator.EvaluateRelocation(
                                selected.Value.BoundsPx,
                                originalCursor.X,
                                originalCursor.Y,
                                targetWorkArea);

                            if (decision.ShouldMove)
                            {
                                // Single-shot flicker-free move; gracefully exit on UIPI ERROR_ACCESS_DENIED (5)
                                // without retrying, raising dialogs, or throwing.
                                _ = NativeContextMenuRelocationCalculator.TryRelocateSingleShot(
                                    selected.Value.Hwnd,
                                    decision.TargetX,
                                    decision.TargetY,
                                    static (hwnd, x, y) =>
                                    {
                                        Marshal.SetLastPInvokeError(0);
                                        var ok = NativeMethods.SetWindowPos(
                                            hwnd,
                                            0,
                                            x,
                                            y,
                                            0,
                                            0,
                                            NativeMethods.SWP_NOSIZE |
                                            NativeMethods.SWP_NOZORDER |
                                            NativeMethods.SWP_NOACTIVATE);
                                        return (ok, ok ? 0 : Marshal.GetLastWin32Error());
                                    });
                            }

                            RestoreDisplacedCursor(originalCursor);
                            cursorRestored = true;
                            break;
                        }
                    }

                    if (!cursorRestored && hadOriginalCursor && Environment.TickCount64 >= cursorRestoreDueTick)
                    {
                        RestoreDisplacedCursor(originalCursor);
                        cursorRestored = true;
                    }
                }

                if (!cursorRestored && hadOriginalCursor)
                    RestoreDisplacedCursor(originalCursor);

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CustomSystemTrayService] TriggerNativeContextMenuAsync failed for '{entry.DisplayTitle}': {ex.Message}");
                return false;
            }
        });
    }

    /// <summary>
    /// Positions a DeskGrid-owned WPF popup/menu window beside physical screen coordinates
    /// (<paramref name="originX"/>, <paramref name="originY"/>), strictly clamped inside the
    /// target monitor's working area.
    /// </summary>
    public static bool PositionOwnPopupMenuAt(nint popupHwnd, int originX, int originY)
    {
        if (popupHwnd == 0 || !NativeMethods.IsWindow(popupHwnd))
            return false;

        var (targetWorkArea, _) = ResolveTargetMonitorAreas(originX, originY);
        if (targetWorkArea.IsEmpty)
            return false;

        if (!NativeMethods.GetWindowRect(popupHwnd, out var rc) || rc.Width <= 0 || rc.Height <= 0)
            return false;

        var (targetX, targetY) = NativeContextMenuRelocationCalculator.ComputeClampedMenuPosition(
            rc.Width,
            rc.Height,
            originX,
            originY,
            targetWorkArea);

        return NativeMethods.SetWindowPos(
            popupHwnd,
            0,
            targetX,
            targetY,
            0,
            0,
            NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOZORDER |
            NativeMethods.SWP_NOACTIVATE);
    }

    private static void RestoreDisplacedCursor(NativeMethods.POINT originalCursor)
    {
        if (NativeMethods.GetCursorPos(out var currentCursor) &&
            (Math.Abs(currentCursor.X - originalCursor.X) > 4 ||
             Math.Abs(currentCursor.Y - originalCursor.Y) > 4))
        {
            NativeMethods.SetCursorPos(originalCursor.X, originalCursor.Y);
        }
    }

    private static (PhysicalRect WorkAreaPx, PhysicalRect MonitorBoundsPx) ResolveTargetMonitorAreas(int screenX, int screenY)
    {
        var hMon = NativeMethods.MonitorFromPoint(
            new NativeMethods.POINT { X = screenX, Y = screenY },
            NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (hMon != 0 && DisplayMonitorService.TryGetMonitorInfoByHandle(hMon, out var monitor))
        {
            var work = !monitor.WorkingAreaPx.IsEmpty ? monitor.WorkingAreaPx : monitor.BoundsPx;
            return (work, monitor.BoundsPx);
        }

        return (default, default);
    }

    private static HashSet<uint> ResolveCandidateProcessIdsUint(int? preferredPid, string? exePath)
    {
        var result = new HashSet<uint>();
        foreach (var pid in ResolveCandidatePids(preferredPid, exePath))
        {
            if (pid > 4)
                result.Add((uint)pid);
        }
        return result;
    }

    private static HashSet<nint> CaptureVisiblePopupWindowHandles(uint ownPid)
    {
        var snapshot = new HashSet<nint>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == 0 || !NativeMethods.IsWindowVisible(hwnd))
                return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == ownPid)
                return true;

            var style = (uint)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
            var isPopup = (style & NativeMethods.WS_POPUP) != 0;
            if (isPopup ||
                NativeMethods.GetWindowClassNameSpan(hwnd).Equals(
                    NativeContextMenuRelocationCalculator.StandardWin32MenuClass,
                    StringComparison.OrdinalIgnoreCase))
            {
                snapshot.Add(hwnd);
            }

            return true;
        }, 0);
        return snapshot;
    }

    private static List<NativeContextMenuCandidate> EnumerateNewMenuCandidates(
        HashSet<nint> existingPopupHwnds,
        HashSet<uint> targetProcessIds,
        uint ownPid)
    {
        var candidates = new List<NativeContextMenuCandidate>(4);
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == 0 || existingPopupHwnds.Contains(hwnd) || !NativeMethods.IsWindowVisible(hwnd))
                return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == ownPid)
                return true;

            var clsSpan = NativeMethods.GetWindowClassNameSpan(hwnd);
            var isStandardMenu = clsSpan.Equals(
                NativeContextMenuRelocationCalculator.StandardWin32MenuClass,
                StringComparison.OrdinalIgnoreCase);

            var style = (uint)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
            var isPopup = (style & NativeMethods.WS_POPUP) != 0;

            if (!isStandardMenu && !(isPopup && targetProcessIds.Contains(pid)))
                return true;

            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 &&
                cloaked != 0)
            {
                return true;
            }

            if (!NativeMethods.GetWindowRect(hwnd, out var rc) || rc.Width <= 0 || rc.Height <= 0)
                return true;

            var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
            var hasCaptionOrThickFrame = (style & (NativeMethods.WS_CAPTION | NativeMethods.WS_THICKFRAME)) != 0;
            var isAppWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;

            candidates.Add(new NativeContextMenuCandidate(
                Hwnd: hwnd,
                ClassName: isStandardMenu ? NativeContextMenuRelocationCalculator.StandardWin32MenuClass : new string(clsSpan),
                ProcessId: pid,
                BoundsPx: new PhysicalRect(rc.Left, rc.Top, rc.Right, rc.Bottom),
                IsVisible: true,
                IsPopupStyle: isPopup,
                HasCaptionOrThickFrame: hasCaptionOrThickFrame,
                IsAppWindowStyle: isAppWindow));

            return true;
        }, 0);

        return candidates;
    }

    /// <summary>
    /// Context menu action 3: Opens Explorer selecting the matched executable on disk
    /// (all native Process handles strictly disposed via <c>using</c>).
    /// </summary>
    public bool OpenFileLocation(TrayIconEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.ResolvedExecutablePath) || !File.Exists(entry.ResolvedExecutablePath))
            return false;

        try
        {
            _shellIconService.RevealInExplorer(entry.ResolvedExecutablePath);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomSystemTrayService] OpenFileLocation failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Context menu action 4: Safely terminates the matched user application process after
    /// verifying <see cref="SystemProcessSafetyGuard"/> (strictly blocking <c>explorer.exe</c>,
    /// critical Windows processes, and DeskGrid itself).
    /// </summary>
    public bool TryTerminateProcess(TrayIconEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.MatchedProcessId.HasValue)
            return false;

        var targetPid = entry.MatchedProcessId.Value;
        if (!SystemProcessSafetyGuard.CanSafelyTerminateProcess(
                entry.MatchedProcessName,
                entry.ResolvedExecutablePath,
                targetPid,
                Environment.ProcessId))
        {
            return false;
        }

        try
        {
            using var proc = Process.GetProcessById(targetPid);
            if (proc.HasExited)
                return false;

            // Re-validate live process name against safety guard to defeat PID reuse races
            if (!SystemProcessSafetyGuard.CanSafelyTerminateProcess(
                    proc.ProcessName,
                    entry.ResolvedExecutablePath,
                    proc.Id,
                    Environment.ProcessId))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(entry.MatchedProcessName))
            {
                var expected = entry.MatchedProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? entry.MatchedProcessName[..^4]
                    : entry.MatchedProcessName;
                if (!proc.ProcessName.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            proc.Kill(entireProcessTree: false);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomSystemTrayService] TryTerminateProcess failed for PID {targetPid}: {ex.Message}");
            return false;
        }
    }

    public void ClearCaches()
    {
        lock (_snapshotLruLock)
        {
            _snapshotLruMap.Clear();
            _snapshotLruList.Clear();
        }

        lock (_fileMetaLock)
        {
            _fileMetaCache.Clear();
        }

        lock (_registryLock)
        {
            _cachedSettings = [];
            _cachedSettingsUtc = DateTime.MinValue;
            _cachedSettingsSubKeyCount = -1;
        }

        lock (_sessionHintLock)
        {
            _sessionTooltipExeHints.Clear();
            _sessionRuntimeExeHints.Clear();
        }
    }

    private static bool ShouldLearnSessionHint(TrayIconEntry entry) =>
        entry.MatchSource == TrayMatchSource.None || string.IsNullOrWhiteSpace(entry.RawTooltip);

    private async Task ObserveForegroundAndRememberSessionHintAsync(
        TrayIconEntry entry,
        nint beforeFg,
        int maxPolls = 5)
    {
        for (var i = 0; i < maxPolls && !_disposed; i++)
        {
            await Task.Delay(50).ConfigureAwait(false);
            if (TryCaptureAdoptedForegroundHint(entry, beforeFg))
                return;
        }
    }

    private bool TryCaptureAdoptedForegroundHint(TrayIconEntry entry, nint beforeFg)
    {
        var currentFg = NativeMethods.GetForegroundWindow();
        if (currentFg == 0 || currentFg == beforeFg)
            return false;

        NativeMethods.GetWindowThreadProcessId(currentFg, out var fgPid);
        var fgClass = NativeMethods.GetWindowClassName(currentFg);
        var ownPid = (uint)Environment.ProcessId;
        if (!NativeContextMenuRelocationCalculator.ShouldAdoptForegroundProcessId(
                beforeFg,
                currentFg,
                fgPid,
                fgClass,
                ownPid))
        {
            return false;
        }

        var fgExePath = TryQueryProcessImagePath(fgPid);
        if (string.IsNullOrWhiteSpace(fgExePath))
            return false;

        RememberSessionRuntimeExeHint(entry.RuntimeKey, fgExePath);
        RememberSessionTooltipExeHint(entry.RawTooltip, fgExePath);
        return true;
    }

    internal void RememberSessionRuntimeExeHint(string? runtimeKey, string? exePath)
    {
        if (string.IsNullOrWhiteSpace(runtimeKey) || string.IsNullOrWhiteSpace(exePath))
            return;

        lock (_sessionHintLock)
        {
            if (!_sessionRuntimeExeHints.ContainsKey(runtimeKey) &&
                _sessionRuntimeExeHints.Count >= DefaultMaxSessionRuntimeHints)
            {
                _sessionRuntimeExeHints.Clear();
            }

            _sessionRuntimeExeHints[runtimeKey] = exePath;
        }
    }

    internal MatchedTrayItemMetadata? TryMatchFromSessionRuntimeHint(
        RawTrayItemDescriptor raw,
        IReadOnlyList<NotifyIconSettingRecord> settings,
        IReadOnlyList<RunningProcessSnapshot> runningProcesses)
    {
        if (string.IsNullOrWhiteSpace(raw.RuntimeKey))
            return null;

        string? hintedExePath;
        lock (_sessionHintLock)
        {
            if (!_sessionRuntimeExeHints.TryGetValue(raw.RuntimeKey, out hintedExePath) ||
                string.IsNullOrWhiteSpace(hintedExePath))
            {
                return null;
            }
        }

        var hintedStem = Path.GetFileNameWithoutExtension(hintedExePath);
        RunningProcessSnapshot? matchedProc = null;
        foreach (var proc in runningProcesses)
        {
            if (!string.IsNullOrWhiteSpace(proc.ExecutablePath) &&
                proc.ExecutablePath.Equals(hintedExePath, StringComparison.OrdinalIgnoreCase))
            {
                matchedProc = proc;
                break;
            }

            if (matchedProc is null &&
                !string.IsNullOrEmpty(hintedStem) &&
                proc.ProcessName.Equals(hintedStem, StringComparison.OrdinalIgnoreCase))
            {
                matchedProc = proc;
            }
        }

        // Only apply a runtime-key hint while the learned process is still running.
        if (matchedProc is null)
            return null;

        NotifyIconSettingRecord? matchedSetting = null;
        foreach (var setting in settings)
        {
            if (string.IsNullOrWhiteSpace(setting.ResolvedExecutablePath))
                continue;

            var exactMatch = setting.ResolvedExecutablePath.Equals(hintedExePath, StringComparison.OrdinalIgnoreCase);
            var stemMatch = !exactMatch && !string.IsNullOrEmpty(hintedStem) &&
                            Path.GetFileNameWithoutExtension(setting.ResolvedExecutablePath)
                                .Equals(hintedStem, StringComparison.OrdinalIgnoreCase);
            if (!exactMatch && !stemMatch)
                continue;

            if (matchedSetting is null ||
                (exactMatch && !matchedSetting.ResolvedExecutablePath.Equals(hintedExePath, StringComparison.OrdinalIgnoreCase)) ||
                (setting.HasIconSnapshot && !matchedSetting.HasIconSnapshot))
            {
                matchedSetting = setting;
            }
        }

        return new MatchedTrayItemMetadata(
            Setting: matchedSetting,
            ResolvedExecutablePath: !string.IsNullOrWhiteSpace(matchedSetting?.ResolvedExecutablePath)
                ? matchedSetting.ResolvedExecutablePath
                : hintedExePath,
            MatchedProcessId: matchedProc.ProcessId,
            MatchedProcessName: matchedProc.ProcessName,
            MatchSource: TrayMatchSource.DynamicStatusRule);
    }

    private void RememberSessionTooltipExeHint(string? rawTooltip, string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return;

        var normalizedTip = SystemTrayCatalogMatcher.CleanTooltipTitle(rawTooltip);
        if (!IsMeaningfulSessionTooltip(normalizedTip))
            return;

        lock (_sessionHintLock)
        {
            if (!_sessionTooltipExeHints.ContainsKey(normalizedTip) &&
                _sessionTooltipExeHints.Count >= DefaultMaxSessionTooltipHints)
            {
                _sessionTooltipExeHints.Clear();
            }

            _sessionTooltipExeHints[normalizedTip] = exePath;
        }
    }

    private MatchedTrayItemMetadata? TryMatchFromSessionTooltipHint(
        RawTrayItemDescriptor raw,
        IReadOnlyList<NotifyIconSettingRecord> settings,
        IReadOnlyList<RunningProcessSnapshot> runningProcesses)
    {
        var normalizedTip = SystemTrayCatalogMatcher.CleanTooltipTitle(raw.RawTooltip);
        if (!IsMeaningfulSessionTooltip(normalizedTip))
            return null;

        string? hintedExePath;
        lock (_sessionHintLock)
        {
            if (!_sessionTooltipExeHints.TryGetValue(normalizedTip, out hintedExePath) ||
                string.IsNullOrWhiteSpace(hintedExePath))
            {
                return null;
            }
        }

        var hintedStem = Path.GetFileNameWithoutExtension(hintedExePath);
        RunningProcessSnapshot? matchedProc = null;
        foreach (var proc in runningProcesses)
        {
            if (!string.IsNullOrWhiteSpace(proc.ExecutablePath) &&
                proc.ExecutablePath.Equals(hintedExePath, StringComparison.OrdinalIgnoreCase))
            {
                matchedProc = proc;
                break;
            }

            if (matchedProc is null &&
                !string.IsNullOrEmpty(hintedStem) &&
                proc.ProcessName.Equals(hintedStem, StringComparison.OrdinalIgnoreCase))
            {
                matchedProc = proc;
            }
        }

        NotifyIconSettingRecord? matchedSetting = null;
        foreach (var setting in settings)
        {
            if (!string.IsNullOrWhiteSpace(setting.ResolvedExecutablePath) &&
                setting.ResolvedExecutablePath.Equals(hintedExePath, StringComparison.OrdinalIgnoreCase))
            {
                matchedSetting = setting;
                break;
            }
        }

        // Only apply the session hint if the process is currently running or backed by a verified setting
        if (matchedProc is null && matchedSetting is null)
            return null;

        return new MatchedTrayItemMetadata(
            Setting: matchedSetting,
            ResolvedExecutablePath: hintedExePath,
            MatchedProcessId: matchedProc?.ProcessId,
            MatchedProcessName: matchedProc?.ProcessName ?? hintedStem,
            MatchSource: TrayMatchSource.DynamicStatusRule);
    }

    private static bool IsMeaningfulSessionTooltip(string normalizedTip)
    {
        if (string.IsNullOrWhiteSpace(normalizedTip))
            return false;

        foreach (var ch in normalizedTip)
        {
            if (char.IsLetterOrDigit(ch))
                return true;
        }

        return false;
    }

    private void EnumerateBridgeNotifyIcons(
        nint parentHwnd,
        TrayItemZone zone,
        List<(RawTrayItemDescriptor Descriptor, int[]? RuntimeId)> output,
        CancellationToken cancellationToken)
    {
        nint bridge = 0;
        var orderIndex = 0;
        while ((bridge = NativeMethods.FindWindowEx(parentHwnd, bridge, DesktopWindowContentBridgeClass, null)) != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var root = AutomationElement.FromHandle(bridge);
                if (root is null)
                    continue;

                var items = root.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon"));
                foreach (AutomationElement element in items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var rawName = element.Current.Name ?? string.Empty;
                        var displayTitle = SystemTrayCatalogMatcher.CleanTooltipTitle(rawName);
                        int[]? runtimeId = null;
                        try { runtimeId = element.GetRuntimeId(); } catch { }

                        var runtimeKey = runtimeId is { Length: > 0 }
                            ? $"{zone}:{string.Join('.', runtimeId)}"
                            : $"{zone}:{orderIndex}:{rawName}";

                        output.Add((
                            new RawTrayItemDescriptor(
                                RuntimeKey: runtimeKey,
                                RawTooltip: rawName,
                                DisplayTitle: displayTitle,
                                Zone: zone,
                                OrderIndex: orderIndex++),
                            runtimeId));
                    }
                    catch
                    {
                        // Ignore transient UIA element disappearance mid-walk
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CustomSystemTrayService] Bridge UIA scan failed for 0x{bridge:X}: {ex.Message}");
            }
        }
    }

    private AutomationElement? FindLiveAutomationElement(TrayIconEntry entry)
    {
        var parentHwnd = entry.Zone == TrayItemZone.Pinned
            ? NativeMethods.FindWindow("Shell_TrayWnd", null)
            : NativeMethods.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
        if (parentHwnd == 0)
            return null;

        nint bridge = 0;
        AutomationElement? nameFallback = null;
        while ((bridge = NativeMethods.FindWindowEx(parentHwnd, bridge, DesktopWindowContentBridgeClass, null)) != 0)
        {
            try
            {
                var root = AutomationElement.FromHandle(bridge);
                if (root is null)
                    continue;

                var items = root.FindAll(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon"));
                foreach (AutomationElement element in items)
                {
                    try
                    {
                        if (entry.RuntimeId is { Length: > 0 })
                        {
                            var rt = element.GetRuntimeId();
                            if (rt is not null && rt.SequenceEqual(entry.RuntimeId))
                                return element;
                        }

                        if (nameFallback is null)
                        {
                            var currentName = element.Current.Name ?? string.Empty;
                            if (string.Equals(currentName, entry.RawTooltip, StringComparison.Ordinal) ||
                                (!string.IsNullOrEmpty(entry.DisplayTitle) &&
                                 string.Equals(
                                     SystemTrayCatalogMatcher.CleanTooltipTitle(currentName),
                                     entry.DisplayTitle,
                                     StringComparison.OrdinalIgnoreCase)))
                            {
                                nameFallback = element;
                            }
                        }
                    }
                    catch
                    {
                        // Ignore stale element
                    }
                }
            }
            catch
            {
                // Ignore transient UIA COM exception
            }
        }

        return nameFallback;
    }

    private IReadOnlyList<NotifyIconSettingRecord> GetNotifyIconSettingsCached()
    {
        var nowUtc = DateTime.UtcNow;
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(NotifyIconSettingsSubKeyPath);
            if (root is null)
                return [];

            var subKeyNames = root.GetSubKeyNames();
            lock (_registryLock)
            {
                if (_cachedSettings.Count > 0 &&
                    _cachedSettingsSubKeyCount == subKeyNames.Length &&
                    (nowUtc - _cachedSettingsUtc) < RegistryCacheTtl)
                {
                    return _cachedSettings;
                }
            }

            var records = new List<NotifyIconSettingRecord>(subKeyNames.Length);
            foreach (var subName in subKeyNames)
            {
                try
                {
                    using var sk = root.OpenSubKey(subName);
                    if (sk is null)
                        continue;

                    var rawExe = sk.GetValue("ExecutablePath") as string ?? string.Empty;
                    var resolvedExe = KnownFolderPathExpander.Expand(rawExe, ResolveKnownFolderPath);
                    var initialTip = sk.GetValue("InitialTooltip") as string ?? string.Empty;
                    var publisher = sk.GetValue("Publisher") as string ?? string.Empty;
                    int? isPromoted = sk.GetValue("IsPromoted") is int prom ? prom : null;
                    var hasSnapshot = sk.GetValueKindOrDefault("IconSnapshot") == RegistryValueKind.Binary;

                    string? productName = null;
                    string? fileDescription = null;
                    if (!string.IsNullOrWhiteSpace(resolvedExe))
                    {
                        var meta = GetCachedFileVersionMeta(resolvedExe);
                        productName = meta?.ProductName;
                        fileDescription = meta?.FileDescription;
                    }

                    records.Add(new NotifyIconSettingRecord(
                        SubKeyName: subName,
                        RawExecutablePath: rawExe,
                        ResolvedExecutablePath: resolvedExe,
                        InitialTooltip: initialTip,
                        Publisher: publisher,
                        IsPromoted: isPromoted,
                        HasIconSnapshot: hasSnapshot,
                        ProductName: productName,
                        FileDescription: fileDescription));
                }
                catch
                {
                    // Skip unreadable registry subkey
                }
            }

            var snapshot = records.ToArray();
            lock (_registryLock)
            {
                _cachedSettings = snapshot;
                _cachedSettingsUtc = nowUtc;
                _cachedSettingsSubKeyCount = subKeyNames.Length;
            }

            return snapshot;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CustomSystemTrayService] Failed reading NotifyIconSettings: {ex.Message}");
            lock (_registryLock)
            {
                return _cachedSettings;
            }
        }
    }

    private IReadOnlyList<RunningProcessSnapshot> CollectRunningProcessSnapshots()
    {
        var list = new List<RunningProcessSnapshot>(64);
        var processes = Process.GetProcesses();
        foreach (var proc in processes)
        {
            try
            {
                var pid = proc.Id;
                if (pid <= 4)
                    continue;

                var procName = proc.ProcessName;
                var exePath = TryQueryProcessImagePath((uint)pid) ?? string.Empty;
                var meta = !string.IsNullOrWhiteSpace(exePath) ? GetCachedFileVersionMeta(exePath) : null;

                list.Add(new RunningProcessSnapshot(
                    ProcessId: pid,
                    ProcessName: procName,
                    ExecutablePath: exePath,
                    ProductName: meta?.ProductName,
                    FileDescription: meta?.FileDescription));
            }
            catch
            {
                // Access denied or exited mid-scan
            }
            finally
            {
                proc.Dispose();
            }
        }

        return list;
    }

    private async Task<BitmapSource?> ResolveIconAsync(
        MatchedTrayItemMetadata meta,
        int targetIconPx,
        CancellationToken cancellationToken)
    {
        var exePath = meta.ResolvedExecutablePath;
        var hasValidExe = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
        var hasEmbeddedExeIcon = hasValidExe && HasEmbeddedExecutableIcon(exePath!);

        // 1. Prefer crisp high-res EXE icon when the executable actually contains an embedded icon resource
        if (hasEmbeddedExeIcon)
        {
            var exeIcon = await _shellIconService
                .GetIconForPathAsync(exePath!, targetIconPx, cancellationToken)
                .ConfigureAwait(false);
            if (exeIcon is not null)
                return exeIcon;
        }

        // 2. Decode Explorer's cached NotifyIconSettings IconSnapshot PNG (bounded LRU + DecodePixelWidth + Freeze)
        if (meta.Setting is { HasIconSnapshot: true, SubKeyName.Length: > 0 } setting)
        {
            var snapshotIcon = TryGetOrDecodeIconSnapshot(setting.SubKeyName, targetIconPx);
            if (snapshotIcon is not null)
                return snapshotIcon;
        }

        // 3. Fallback to ShellIconService for valid paths even without embedded icon count (e.g. Store/shortcut wrappers)
        if (hasValidExe)
        {
            var fallbackExeIcon = await _shellIconService
                .GetIconForPathAsync(exePath!, targetIconPx, cancellationToken)
                .ConfigureAwait(false);
            if (fallbackExeIcon is not null)
                return fallbackExeIcon;
        }

        return null;
    }

    private BitmapSource? TryGetOrDecodeIconSnapshot(string subKeyName, int maxDecodePx)
    {
        var cacheKey = $"{subKeyName}|{maxDecodePx}";
        lock (_snapshotLruLock)
        {
            if (_snapshotLruMap.TryGetValue(cacheKey, out var node))
            {
                _snapshotLruList.Remove(node);
                _snapshotLruList.AddFirst(node);
                return node.Value.Value;
            }
        }

        byte[]? pngBytes;
        try
        {
            using var sk = Registry.CurrentUser.OpenSubKey($@"{NotifyIconSettingsSubKeyPath}\{subKeyName}");
            pngBytes = sk?.GetValue("IconSnapshot") as byte[];
        }
        catch
        {
            return null;
        }

        if (pngBytes is null || pngBytes.Length < 24)
            return null;

        var decoded = DecodeFrozenPng(pngBytes, maxDecodePx);
        if (decoded is null)
            return null;

        lock (_snapshotLruLock)
        {
            if (_snapshotLruMap.TryGetValue(cacheKey, out var existing))
            {
                existing.Value = new SnapshotLruEntry(cacheKey, decoded);
                _snapshotLruList.Remove(existing);
                _snapshotLruList.AddFirst(existing);
                return decoded;
            }

            var newNode = new LinkedListNode<SnapshotLruEntry>(new SnapshotLruEntry(cacheKey, decoded));
            _snapshotLruList.AddFirst(newNode);
            _snapshotLruMap[cacheKey] = newNode;

            while (_snapshotLruMap.Count > _maxSnapshotCacheEntries && _snapshotLruList.Last is { } oldest)
            {
                _snapshotLruList.RemoveLast();
                _snapshotLruMap.Remove(oldest.Value.Key);
            }
        }

        return decoded;
    }

    internal static BitmapSource? DecodeFrozenPng(byte[] bytes, int maxDecodePx)
    {
        try
        {
            var safeMaxPx = Math.Clamp(maxDecodePx, 16, 64);
            var pngWidth = TryReadPngWidth(bytes);

            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (pngWidth > safeMaxPx || pngWidth <= 0)
                bmp.DecodePixelWidth = safeMaxPx;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static int TryReadPngWidth(byte[] bytes)
    {
        // Standard PNG signature (8 bytes) + IHDR chunk length/type (8 bytes) + 4-byte big-endian width
        if (bytes.Length >= 24 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[12] == (byte)'I' && bytes[13] == (byte)'H' && bytes[14] == (byte)'D' && bytes[15] == (byte)'R')
        {
            return (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        }

        return 0;
    }

    private static bool HasEmbeddedExecutableIcon(string exePath)
    {
        try
        {
            return NativeMethods.ExtractIconEx(exePath, -1, 0, 0, 0) > 0;
        }
        catch
        {
            return false;
        }
    }

    private string? ResolveKnownFolderPath(Guid folderId)
    {
        lock (_knownFolderLock)
        {
            if (_knownFolderCache.TryGetValue(folderId, out var cached))
                return cached;
        }

        string? resolved = null;
        var guidCopy = folderId;
        if (NativeMethods.SHGetKnownFolderPath(ref guidCopy, 0, 0, out var ptr) == 0 && ptr != 0)
        {
            try
            {
                resolved = Marshal.PtrToStringUni(ptr);
            }
            finally
            {
                NativeMethods.CoTaskMemFree(ptr);
            }
        }

        lock (_knownFolderLock)
        {
            _knownFolderCache[folderId] = resolved;
        }

        return resolved;
    }

    private CachedFileVersionMeta? GetCachedFileVersionMeta(string exePath)
    {
        lock (_fileMetaLock)
        {
            if (_fileMetaCache.TryGetValue(exePath, out var cached))
                return cached;
        }

        CachedFileVersionMeta? meta = null;
        try
        {
            if (File.Exists(exePath))
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                meta = new CachedFileVersionMeta(
                    string.IsNullOrWhiteSpace(info.ProductName) ? null : info.ProductName.Trim(),
                    string.IsNullOrWhiteSpace(info.FileDescription) ? null : info.FileDescription.Trim());
            }
        }
        catch
        {
            // Ignore unreadable file metadata
        }

        lock (_fileMetaLock)
        {
            if (_fileMetaCache.Count >= DefaultMaxFileMetaCacheEntries)
                _fileMetaCache.Clear();
            _fileMetaCache[exePath] = meta ?? new CachedFileVersionMeta(null, null);
        }

        return meta;
    }

    private static string? TryQueryProcessImagePath(uint pid)
    {
        var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == 0)
            return null;

        try
        {
            var sb = new StringBuilder(320);
            var len = (uint)sb.Capacity;
            if (!NativeMethods.QueryFullProcessImageName(handle, 0, sb, ref len) || len == 0)
                return null;

            return sb.ToString(0, (int)len);
        }
        catch
        {
            return null;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    private static bool IsProcessCurrentlyForeground(int? expectedPid, string? expectedExePath)
    {
        var fg = NativeMethods.GetForegroundWindow();
        if (fg == 0)
            return false;

        NativeMethods.GetWindowThreadProcessId(fg, out var fgPid);
        if (fgPid == 0)
            return false;

        if (expectedPid.HasValue && fgPid == (uint)expectedPid.Value)
            return true;

        if (!string.IsNullOrWhiteSpace(expectedExePath))
        {
            var fgPath = TryQueryProcessImagePath(fgPid);
            if (!string.IsNullOrWhiteSpace(fgPath) &&
                fgPath.Equals(expectedExePath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryActivateProcessMainWindowCore(int? preferredPid, string? exePath)
    {
        var candidatePids = ResolveCandidatePids(preferredPid, exePath);
        if (candidatePids.Count == 0)
            return false;

        nint bestVisibleWindow = 0;
        nint bestHiddenWindow = 0;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
                return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (!candidatePids.Contains((int)pid))
                return true;

            var cls = NativeMethods.GetWindowClassName(hwnd);
            if (NonMainWindowClasses.Contains(cls))
                return true;

            var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
            var style = (uint)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
            var isToolWindow = (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0 &&
                               (exStyle & NativeMethods.WS_EX_APPWINDOW) == 0;
            if (isToolWindow)
                return true;

            var hasTitle = NativeMethods.GetWindowTextLength(hwnd) > 0;
            var hasChrome = (style & (NativeMethods.WS_CAPTION | NativeMethods.WS_SYSMENU)) != 0 ||
                            (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;

            if (NativeMethods.IsWindowVisible(hwnd))
            {
                if (hasTitle || hasChrome)
                {
                    bestVisibleWindow = hwnd;
                    return false;
                }
            }
            else if (bestHiddenWindow == 0 && (hasTitle || hasChrome))
            {
                if (NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER) == 0)
                    bestHiddenWindow = hwnd;
            }

            return true;
        }, 0);

        var targetHwnd = bestVisibleWindow != 0 ? bestVisibleWindow : bestHiddenWindow;
        if (targetHwnd == 0)
            return false;

        NativeMethods.GetWindowThreadProcessId(targetHwnd, out var targetPid);
        NativeMethods.AllowSetForegroundWindow(targetPid > 0 ? (int)targetPid : NativeMethods.ASFW_ANY);

        if (NativeMethods.IsIconic(targetHwnd))
            NativeMethods.ShowWindow(targetHwnd, NativeMethods.SW_RESTORE);
        else if (!NativeMethods.IsWindowVisible(targetHwnd))
            NativeMethods.ShowWindow(targetHwnd, NativeMethods.SW_SHOW);

        NativeMethods.SetForegroundWindow(targetHwnd);
        return true;
    }

    private static HashSet<int> ResolveCandidatePids(int? preferredPid, string? exePath)
    {
        var pids = new HashSet<int>();
        if (preferredPid.HasValue && preferredPid.Value > 4)
            pids.Add(preferredPid.Value);

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            var stem = Path.GetFileNameWithoutExtension(exePath);
            if (!string.IsNullOrWhiteSpace(stem))
            {
                try
                {
                    var procs = Process.GetProcessesByName(stem);
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (p.Id > 4)
                                pids.Add(p.Id);
                        }
                        finally
                        {
                            p.Dispose();
                        }
                    }
                }
                catch
                {
                    // Ignore
                }
            }
        }

        return pids;
    }

    internal static TrayIconEntry BuildEntry(
        RawTrayItemDescriptor raw,
        int[]? runtimeId,
        MatchedTrayItemMetadata meta,
        BitmapSource? icon,
        IReadOnlyList<RunningProcessSnapshot>? runningProcesses = null)
    {
        var displayTitle = SystemTrayCatalogMatcher.ResolveDisplayTitle(raw, meta, runningProcesses);
        return new TrayIconEntry
        {
            RuntimeKey = raw.RuntimeKey,
            RuntimeId = runtimeId,
            RawTooltip = raw.RawTooltip,
            DisplayTitle = displayTitle,
            Zone = raw.Zone,
            MatchSource = meta.MatchSource,
            RegistrySubKeyName = meta.Setting?.SubKeyName,
            ResolvedExecutablePath = meta.ResolvedExecutablePath,
            MatchedProcessId = meta.MatchedProcessId,
            MatchedProcessName = meta.MatchedProcessName,
            HasIconSnapshot = meta.Setting?.HasIconSnapshot == true,
            BuiltInGlyph = meta.BuiltInGlyph,
            Icon = icon
        };
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        ClearCaches();
        lock (_knownFolderLock)
        {
            _knownFolderCache.Clear();
        }
    }
}

internal static class RegistryKeyExtensions
{
    public static RegistryValueKind? GetValueKindOrDefault(this RegistryKey key, string name)
    {
        try
        {
            return key.GetValueKind(name);
        }
        catch
        {
            return null;
        }
    }
}
