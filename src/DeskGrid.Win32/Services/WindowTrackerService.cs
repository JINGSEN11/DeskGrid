using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using DeskGrid.Core.Abstractions;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

public sealed class WindowTrackerService : IWindowTracker
{
    private static readonly Type? VirtualDesktopManagerType =
        Type.GetTypeFromCLSID(NativeMethods.CLSID_VirtualDesktopManager);

    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly List<nint> _hooks = [];
    private readonly ConcurrentDictionary<uint, string> _processPathCache = new();
    private readonly ConcurrentDictionary<nint, (uint Pid, string Aumid)> _windowAumidCache = new();
    private readonly ConcurrentDictionary<nint, byte> _excludedHandles = new();
    private readonly object _lock = new();
    private readonly object _hookLock = new();
    private readonly HashSet<uint> _scratchActivePids = [];
    private readonly HashSet<nint> _scratchActiveHwnds = [];
    private readonly HashSet<nint> _scratchExcludedSnapshot = [];
    private NativeMethods.WinEventDelegate? _winEventDelegate;
    private Timer? _debounceTimer;
    private IReadOnlyList<RunningWindowInfo> _snapshot = [];
    private int _isRefreshing;
    private int _pendingRefreshRequested;
    private bool _disposed;

    public event EventHandler? WindowsChanged;

    internal int ActiveHookCount
    {
        get
        {
            lock (_hookLock)
                return _hooks.Count;
        }
    }

    public IReadOnlyList<RunningWindowInfo> GetRunningWindows()
    {
        lock (_lock)
            return _snapshot;
    }

    public void RegisterExcludedWindow(nint hwnd)
    {
        if (hwnd != 0)
            _excludedHandles[hwnd] = 1;
    }

    public void UnregisterExcludedWindow(nint hwnd)
    {
        if (hwnd != 0)
            _excludedHandles.TryRemove(hwnd, out _);
    }

    public void Start()
    {
        lock (_hookLock)
        {
            if (_disposed || _hooks.Count > 0) return;

            _debounceTimer = new Timer(_ => RefreshAndNotify(), null, Timeout.Infinite, Timeout.Infinite);
            _winEventDelegate = OnWinEvent;

            RegisterHookLocked(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND);
            RegisterHookLocked(NativeMethods.EVENT_SYSTEM_MINIMIZESTART, NativeMethods.EVENT_SYSTEM_MINIMIZEEND);
            RegisterHookLocked(NativeMethods.EVENT_OBJECT_CREATE, NativeMethods.EVENT_OBJECT_HIDE);
            RegisterHookLocked(NativeMethods.EVENT_OBJECT_NAMECHANGE, NativeMethods.EVENT_OBJECT_NAMECHANGE);
            RegisterHookLocked(NativeMethods.EVENT_OBJECT_CLOAKED, NativeMethods.EVENT_OBJECT_UNCLOAKED);

            // Kick off initial enumeration on a background thread instead of blocking UI startup
            _debounceTimer.Change(0, Timeout.Infinite);
        }
    }

    public void Stop()
    {
        lock (_hookLock)
        {
            foreach (var h in _hooks)
            {
                if (h != 0)
                    NativeMethods.UnhookWinEvent(h);
            }
            _hooks.Clear();
            _winEventDelegate = null;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }
    }

    public void ActivateWindow(nint hwnd)
    {
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
            return;

        if (NativeMethods.IsIconic(hwnd))
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);

        NativeMethods.SetForegroundWindow(hwnd);
        ScheduleRefresh();
    }

    public void MinimizeWindow(nint hwnd)
    {
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
            return;

        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_MINIMIZE);
        ScheduleRefresh();
    }

    public void CloseWindow(nint hwnd)
    {
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
            return;

        NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, 0, 0);
        ScheduleRefresh();
    }

    private void RegisterHookLocked(uint minEvent, uint maxEvent)
    {
        if (_winEventDelegate is null) return;
        var h = NativeMethods.SetWinEventHook(
            minEvent,
            maxEvent,
            0,
            _winEventDelegate,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        if (h != 0)
            _hooks.Add(h);
    }

    private void OnWinEvent(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || hwnd == 0 || idObject != 0 || idChild != 0)
            return;

        // Immediately discard any event targeting our own process or explicitly registered Dock/Box windows
        if (_excludedHandles.ContainsKey(hwnd))
            return;

        // Ignore child control name/create/show churn so background widgets do not trigger full EnumWindows scans
        if (eventType is NativeMethods.EVENT_OBJECT_CREATE
            or NativeMethods.EVENT_OBJECT_SHOW
            or NativeMethods.EVENT_OBJECT_NAMECHANGE)
        {
            var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
            if (root != 0 && root != hwnd)
                return;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == _ownProcessId)
            return;

        ScheduleRefresh();
    }

    private void ScheduleRefresh()
    {
        if (_disposed) return;
        try
        {
            _debounceTimer?.Change(90, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
            // Ignore races during shutdown
        }
    }

    private void RefreshAndNotify()
    {
        if (_disposed) return;

        if (Interlocked.Exchange(ref _isRefreshing, 1) != 0)
        {
            Interlocked.Exchange(ref _pendingRefreshRequested, 1);
            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _pendingRefreshRequested, 0);
                if (_disposed)
                    return;

                var foreground = NativeMethods.GetForegroundWindow();
                var windows = new List<RunningWindowInfo>(16);
                _scratchActivePids.Clear();
                _scratchActiveHwnds.Clear();
                _scratchExcludedSnapshot.Clear();
                foreach (var excluded in _excludedHandles.Keys)
                    _scratchExcludedSnapshot.Add(excluded);
                IReadOnlySet<nint>? excludedSnapshot = _scratchExcludedSnapshot.Count == 0
                    ? null
                    : _scratchExcludedSnapshot;

                using var virtualDesktopQuery = new LazyVirtualDesktopQuery();

                NativeMethods.EnumWindows((hwnd, _) =>
                {
                    if (!IsTrackableAppWindow(hwnd, excludedSnapshot, virtualDesktopQuery, out var pid, out var title, out var preResolvedExePath))
                        return true;

                    _scratchActivePids.Add(pid);
                    _scratchActiveHwnds.Add(hwnd);
                    var exePath = preResolvedExePath ?? ResolveProcessExecutablePath(pid);
                    var procName = !string.IsNullOrEmpty(exePath)
                        ? Path.GetFileNameWithoutExtension(exePath)
                        : title;

                    var appKey = DockManager.NormalizeAppKey(
                        string.IsNullOrEmpty(exePath) ? title : exePath);
                    string? appUserModelId = null;

                    // Resolve real AUMID for UWP / modern apps hosted inside ApplicationFrameHost.exe
                    // so different UWP apps never collide on ApplicationFrameHost.exe for Dock grouping or icons.
                    if (UwpAppIdentity.IsApplicationFrameHostPath(exePath) ||
                        UwpAppIdentity.IsApplicationFrameHostKey(appKey))
                    {
                        // Check per-HWND cache FIRST to avoid repeated COM IPropertyStore / OpenProcess churn on every title/focus change.
                        if (_windowAumidCache.TryGetValue(hwnd, out var cached) &&
                            cached.Pid == pid &&
                            !string.IsNullOrEmpty(cached.Aumid))
                        {
                            appUserModelId = cached.Aumid;
                        }
                        else
                        {
                            var resolvedAumid = UwpAppResolver.TryResolveWindowAumid(hwnd, pid);
                            if (!string.IsNullOrEmpty(resolvedAumid))
                            {
                                appUserModelId = resolvedAumid;
                                _windowAumidCache[hwnd] = (pid, resolvedAumid);
                            }
                        }

                        appKey = !string.IsNullOrEmpty(appUserModelId)
                            ? UwpAppIdentity.BuildAppKey(appUserModelId)
                            : "uwp:" + title.ToLowerInvariant();
                        procName = title;
                    }

                    windows.Add(new RunningWindowInfo
                    {
                        Handle = hwnd,
                        ProcessId = (int)pid,
                        Title = title,
                        ProcessName = procName,
                        ExecutablePath = exePath,
                        AppUserModelId = appUserModelId,
                        AppKey = appKey,
                        IsMinimized = NativeMethods.IsIconic(hwnd),
                        IsActive = hwnd == foreground
                    });

                    return true;
                }, 0);

                // Prune closed windows from AUMID cache so recycled HWNDs never inherit stale AUMIDs
                foreach (var cachedHwnd in _windowAumidCache.Keys)
                {
                    if (!_scratchActiveHwnds.Contains(cachedHwnd))
                        _windowAumidCache.TryRemove(cachedHwnd, out _);
                }

                // Trim dead PIDs from cache
                if (_processPathCache.Count > 64)
                {
                    foreach (var key in _processPathCache.Keys)
                    {
                        if (!_scratchActivePids.Contains(key))
                            _processPathCache.TryRemove(key, out _);
                    }
                }

                bool changed;
                lock (_lock)
                {
                    changed = !SnapshotsEqual(_snapshot, windows);
                    if (changed)
                        _snapshot = windows;
                }

                if (changed && !_disposed)
                    WindowsChanged?.Invoke(this, EventArgs.Empty);
            }
            while (!_disposed && Interlocked.Exchange(ref _pendingRefreshRequested, 0) != 0);
        }
        finally
        {
            Interlocked.Exchange(ref _isRefreshing, 0);
        }
    }

    private static bool SnapshotsEqual(IReadOnlyList<RunningWindowInfo> prev, IReadOnlyList<RunningWindowInfo> next)
    {
        if (prev.Count != next.Count)
            return false;

        for (var i = 0; i < prev.Count; i++)
        {
            var a = prev[i];
            var b = next[i];
            if (a.Handle != b.Handle ||
                a.ProcessId != b.ProcessId ||
                a.IsActive != b.IsActive ||
                a.IsMinimized != b.IsMinimized ||
                !string.Equals(a.AppKey, b.AppKey, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.AppUserModelId, b.AppUserModelId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.Title, b.Title, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsTrackableAppWindow(
        nint hwnd,
        IReadOnlySet<nint>? excludedHandles,
        LazyVirtualDesktopQuery virtualDesktopQuery,
        out uint pid,
        out string title,
        out string? preResolvedExePath)
    {
        pid = 0;
        title = string.Empty;
        preResolvedExePath = null;

        if (hwnd == 0 || (excludedHandles is not null && excludedHandles.Contains(hwnd)))
            return false;

        if (!NativeMethods.IsWindowVisible(hwnd))
            return false;

        NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        uint rootPid = 0;
        if (root != 0 && root != hwnd)
        {
            if (excludedHandles is not null && excludedHandles.Contains(root))
                return false;
            NativeMethods.GetWindowThreadProcessId(root, out rootPid);
        }

        var owner = NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER);
        uint ownerPid = 0;
        if (owner != 0)
        {
            if (excludedHandles is not null && excludedHandles.Contains(owner))
                return false;
            NativeMethods.GetWindowThreadProcessId(owner, out ownerPid);
        }

        // Strict exclusion: 100% filters out current process (primary DockWindow, all secondary DockWindows, boxes, popups)
        if (WindowExclusionFilter.ShouldExcludeWindow(hwnd, pid, _ownProcessId, excludedHandles, rootPid, ownerPid))
            return false;

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        var isToolWindow = (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0;
        if (isToolWindow)
            return false;

        var isAppWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
        var isNoActivate = (exStyle & NativeMethods.WS_EX_NOACTIVATE) != 0;
        if (isNoActivate && !isAppWindow)
            return false;

        var isIconic = NativeMethods.IsIconic(hwnd);
        var isOwnerVisible = owner != 0 && NativeMethods.IsWindowVisible(owner);
        var style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
        var hasStandardChrome =
            (style & (NativeMethods.WS_CAPTION | NativeMethods.WS_SYSMENU | NativeMethods.WS_MINIMIZEBOX)) != 0;

        var cloaked = 0;
        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out var rawCloaked, sizeof(int)) == 0)
            cloaked = rawCloaked;

        // Only query IVirtualDesktopManager when a minimized window is DWM-cloaked so we keep
        // minimized UWP/modern windows on the current desktop while excluding other virtual desktops.
        var isOnCurrentVirtualDesktop = true;
        if (cloaked != 0 && isIconic)
            isOnCurrentVirtualDesktop = virtualDesktopQuery.IsWindowOnCurrentDesktop(hwnd);

        var cls = NativeMethods.GetWindowClassName(hwnd);
        title = NativeMethods.GetWindowTitle(hwnd);

        string? fallbackProcessName = null;
        if (string.IsNullOrWhiteSpace(title) && (isIconic || isAppWindow))
        {
            preResolvedExePath = ResolveProcessExecutablePath(pid);
            if (!string.IsNullOrWhiteSpace(preResolvedExePath))
                fallbackProcessName = Path.GetFileNameWithoutExtension(preResolvedExePath);
        }

        var snapshot = new WindowTrackabilitySnapshot(
            IsVisible: true,
            IsIconic: isIconic,
            IsToolWindow: isToolWindow,
            IsAppWindow: isAppWindow,
            IsNoActivate: isNoActivate,
            HasStandardWindowChrome: hasStandardChrome,
            HasOwner: owner != 0,
            IsOwnerVisible: isOwnerVisible,
            DwmCloaked: cloaked,
            IsOnCurrentVirtualDesktop: isOnCurrentVirtualDesktop,
            Title: title,
            ClassName: cls,
            FallbackProcessName: fallbackProcessName);

        if (!WindowTrackabilityFilter.IsTrackable(snapshot))
            return false;

        if (string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(fallbackProcessName))
            title = fallbackProcessName;

        return true;
    }

    private sealed class LazyVirtualDesktopQuery : IDisposable
    {
        private bool _initialized;
        private NativeMethods.IVirtualDesktopManager? _manager;

        public bool IsWindowOnCurrentDesktop(nint hwnd)
        {
            if (!_initialized)
            {
                _initialized = true;
                try
                {
                    if (VirtualDesktopManagerType is not null)
                        _manager = Activator.CreateInstance(VirtualDesktopManagerType) as NativeMethods.IVirtualDesktopManager;
                }
                catch
                {
                    _manager = null;
                }
            }

            if (_manager is null)
                return true;

            try
            {
                var hr = _manager.IsWindowOnCurrentVirtualDesktop(hwnd, out var onCurrent);
                return hr == 0 ? onCurrent : true;
            }
            catch
            {
                return true;
            }
        }

        public void Dispose()
        {
            if (_manager is not null)
            {
                try
                {
                    if (Marshal.IsComObject(_manager))
                        Marshal.ReleaseComObject(_manager);
                }
                catch
                {
                    // Ignore COM teardown errors
                }
                _manager = null;
            }
        }
    }

    private string ResolveProcessExecutablePath(uint pid)
    {
        if (_processPathCache.TryGetValue(pid, out var cached))
            return cached;

        var path = string.Empty;
        var hProcess = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess != 0)
        {
            try
            {
                var sb = new StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                if (NativeMethods.QueryFullProcessImageName(hProcess, 0, sb, ref size))
                    path = sb.ToString(0, (int)size);
            }
            finally
            {
                NativeMethods.CloseHandle(hProcess);
            }
        }
        else
        {
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                path = proc.ProcessName;
            }
            catch
            {
                // Access denied or exited
            }
        }

        _processPathCache[pid] = path;
        return path;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        WindowsChanged = null;
        _processPathCache.Clear();
        _windowAumidCache.Clear();
        _excludedHandles.Clear();
        lock (_lock)
            _snapshot = [];
    }
}
