using System.Runtime.InteropServices;
using DeskGrid.Core.Abstractions;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

/// <summary>
/// Per-monitor Intellihide (smart avoidance) monitor service.
/// Detects whether any eligible visible top-level window on the same display overlaps
/// a Dock's docking region (covering split-screen Snap, maximized, fullscreen, and dragged windows),
/// driven by lightweight WinEventHooks with coalesced debouncing plus a low-frequency fallback timer.
/// </summary>
public sealed class FullscreenMonitorService : IFullscreenMonitor
{
    private const int EventDebounceMs = 110;
    private const int FallbackPollIntervalMs = 1500;

    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private readonly object _stateLock = new();
    private readonly object _hookLock = new();
    private readonly List<nint> _hooks = [];
    private readonly HashSet<nint> _scratchOccludedMonitors = [];
    private readonly NativeMethods.EnumWindowsProc _enumWindowsCallback;

    private NativeMethods.WinEventDelegate? _winEventDelegate;
    private Timer? _fallbackTimer;
    private Timer? _eventDebounceTimer;
    private DockMonitorZone[] _dockZones = [];
    private DockMonitorZone[] _currentPollZones = [];
    private HashSet<nint> _occludedMonitors = [];
    private bool _enabled = true;
    private bool _isAnyOccluded;
    private int _eventScheduled;
    private int _isPolling;
    private int _pendingPoll;
    private bool _disposed;

    public FullscreenMonitorService()
    {
        _enumWindowsCallback = EvaluateTopLevelWindowForOcclusion;
    }

    internal int ActiveHookCount
    {
        get
        {
            lock (_hookLock)
                return _hooks.Count;
        }
    }

    public event EventHandler<bool>? FullscreenStateChanged;
    public event EventHandler<IReadOnlySet<nint>>? FullscreenMonitorsChanged;

    public bool IsFullscreenActive
    {
        get
        {
            lock (_stateLock)
                return _isAnyOccluded;
        }
    }

    public IReadOnlySet<nint> FullscreenMonitorHandles
    {
        get
        {
            lock (_stateLock)
                return new HashSet<nint>(_occludedMonitors);
        }
    }

    public bool IsMonitorFullscreen(nint monitorHandle)
    {
        lock (_stateLock)
        {
            if (monitorHandle == 0)
                return _isAnyOccluded;

            return _occludedMonitors.Contains(monitorHandle);
        }
    }

    public void UpdateDockZones(IReadOnlyList<DockMonitorZone> zones)
    {
        ArgumentNullException.ThrowIfNull(zones);

        var next = zones.Count == 0 ? [] : zones.ToArray();
        bool changed;
        lock (_stateLock)
        {
            changed = !ZonesEqual(_dockZones, next);
            if (changed)
                _dockZones = next;
        }

        if (changed && !_disposed)
            ScheduleEventPoll(immediate: true);
    }

    public void SetEnabled(bool enabled)
    {
        bool changed;
        lock (_stateLock)
        {
            changed = _enabled != enabled;
            _enabled = enabled;
        }

        if (!changed || _disposed)
            return;

        if (!enabled)
        {
            ApplyDetectedMonitors([]);
        }
        else
        {
            ScheduleEventPoll(immediate: true);
        }
    }

    public void RefreshNow()
    {
        if (_disposed)
            return;

        PollOcclusionState();
    }

    public void Start()
    {
        lock (_hookLock)
        {
            if (_disposed || _fallbackTimer is not null)
                return;

            _eventDebounceTimer = new Timer(_ => OnEventDebounceElapsed(), null, Timeout.Infinite, Timeout.Infinite);
            _winEventDelegate = OnWinEvent;

            RegisterHookLocked(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND);
            RegisterHookLocked(NativeMethods.EVENT_SYSTEM_MOVESIZESTART, NativeMethods.EVENT_SYSTEM_MOVESIZEEND);
            RegisterHookLocked(NativeMethods.EVENT_SYSTEM_MINIMIZESTART, NativeMethods.EVENT_SYSTEM_MINIMIZEEND);
            RegisterHookLocked(NativeMethods.EVENT_OBJECT_CREATE, NativeMethods.EVENT_OBJECT_HIDE);
            RegisterHookLocked(NativeMethods.EVENT_OBJECT_LOCATIONCHANGE, NativeMethods.EVENT_OBJECT_LOCATIONCHANGE);
            RegisterHookLocked(NativeMethods.EVENT_OBJECT_CLOAKED, NativeMethods.EVENT_OBJECT_UNCLOAKED);

            // Low-frequency fallback timer for edge cases that do not emit standard WinEvents (e.g. exclusive D3D).
            _fallbackTimer = new Timer(_ => PollOcclusionState(), null, 250, FallbackPollIntervalMs);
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

            _eventDebounceTimer?.Dispose();
            _eventDebounceTimer = null;
            _fallbackTimer?.Dispose();
            _fallbackTimer = null;
            Interlocked.Exchange(ref _eventScheduled, 0);
        }
    }

    private void RegisterHookLocked(uint minEvent, uint maxEvent)
    {
        if (_winEventDelegate is null)
            return;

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

        bool isEnabled;
        lock (_stateLock)
            isEnabled = _enabled && _dockZones.Length > 0;

        if (!isEnabled)
            return;

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == _ownProcessId)
            return;

        ScheduleEventPoll(immediate: false);
    }

    private void ScheduleEventPoll(bool immediate)
    {
        if (_disposed)
            return;

        var timer = _eventDebounceTimer;
        if (timer is null)
            return;

        if (immediate)
        {
            Interlocked.Exchange(ref _eventScheduled, 1);
            try
            {
                timer.Change(0, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
                Interlocked.Exchange(ref _eventScheduled, 0);
            }
            return;
        }

        // Coalesce rapid WinEvent bursts (e.g. continuous window drags) into a single scheduled check.
        if (Interlocked.CompareExchange(ref _eventScheduled, 1, 0) == 0)
        {
            try
            {
                timer.Change(EventDebounceMs, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
                Interlocked.Exchange(ref _eventScheduled, 0);
            }
        }
    }

    private void OnEventDebounceElapsed()
    {
        Interlocked.Exchange(ref _eventScheduled, 0);
        PollOcclusionState();
    }

    private void PollOcclusionState()
    {
        if (_disposed)
            return;

        if (Interlocked.Exchange(ref _isPolling, 1) != 0)
        {
            Interlocked.Exchange(ref _pendingPoll, 1);
            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _pendingPoll, 0);
                if (_disposed)
                    return;

                DockMonitorZone[] zones;
                bool isEnabled;
                lock (_stateLock)
                {
                    isEnabled = _enabled;
                    zones = _dockZones;
                }

                if (!isEnabled || zones.Length == 0)
                {
                    _scratchOccludedMonitors.Clear();
                    ApplyDetectedMonitors(_scratchOccludedMonitors);
                    continue;
                }

                DetectOccludedMonitorsIntoScratch(zones);
                ApplyDetectedMonitors(_scratchOccludedMonitors);
            }
            while (!_disposed && Interlocked.Exchange(ref _pendingPoll, 0) != 0);
        }
        finally
        {
            _currentPollZones = [];
            Interlocked.Exchange(ref _isPolling, 0);
        }
    }

    private void ApplyDetectedMonitors(HashSet<nint> detectedMonitors)
    {
        var detectedAny = detectedMonitors.Count > 0;
        bool anyChanged;
        bool setChanged;
        HashSet<nint>? snapshotForEvent = null;

        lock (_stateLock)
        {
            anyChanged = detectedAny != _isAnyOccluded;
            setChanged = !_occludedMonitors.SetEquals(detectedMonitors);
            if (setChanged)
            {
                _occludedMonitors.Clear();
                foreach (var monitor in detectedMonitors)
                    _occludedMonitors.Add(monitor);

                if (FullscreenMonitorsChanged is not null)
                    snapshotForEvent = new HashSet<nint>(_occludedMonitors);
            }
            _isAnyOccluded = detectedAny;
        }

        if (setChanged && snapshotForEvent is not null && !_disposed)
            FullscreenMonitorsChanged?.Invoke(this, snapshotForEvent);
        if (anyChanged && !_disposed)
            FullscreenStateChanged?.Invoke(this, detectedAny);
    }

    private void DetectOccludedMonitorsIntoScratch(DockMonitorZone[] zones)
    {
        _scratchOccludedMonitors.Clear();
        _currentPollZones = zones;

        // 1. Exclusive D3D fullscreen check (only QUNS_RUNNING_D3D_FULL_SCREEN; ignores Focus Assist / QUNS_BUSY).
        if (NativeMethods.SHQueryUserNotificationState(out var state) == 0 &&
            state == NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN)
        {
            var fg = NativeMethods.GetForegroundWindow();
            var d3dMonitor = fg != 0
                ? NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST)
                : NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
            if (d3dMonitor != 0)
                _scratchOccludedMonitors.Add(d3dMonitor);
        }

        if (AllZonesOccluded(zones, _scratchOccludedMonitors))
            return;

        // 2. Enumerate visible top-level windows using cached delegate & thread-local buffers (zero per-window allocations).
        NativeMethods.EnumWindows(_enumWindowsCallback, 0);
    }

    private bool EvaluateTopLevelWindowForOcclusion(nint hwnd, nint _)
    {
        var zones = _currentPollZones;
        if (hwnd == 0 || zones.Length == 0 || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
            return true;

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == _ownProcessId)
            return true;

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
            return true;

        var isAppWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
        var isNoActivate = (exStyle & NativeMethods.WS_EX_NOACTIVATE) != 0;
        if (isNoActivate && !isAppWindow)
            return true;

        if ((exStyle & NativeMethods.WS_EX_LAYERED) != 0 &&
            (exStyle & NativeMethods.WS_EX_TRANSPARENT) != 0)
        {
            return true;
        }

        // Fast bounding-box rejection via GetWindowRect before invoking heavier DWM/class/ancestor queries.
        if (!NativeMethods.GetWindowRect(hwnd, out var rawRect) ||
            rawRect.Width < DockIntellihideEvaluator.MinWindowWidthPx ||
            rawRect.Height < DockIntellihideEvaluator.MinWindowHeightPx)
        {
            return true;
        }

        var rawBounds = new PhysicalRect(rawRect.Left, rawRect.Top, rawRect.Right, rawRect.Bottom);
        var mayOverlapAnyUnoccludedZone = false;
        for (var i = 0; i < zones.Length; i++)
        {
            var zone = zones[i];
            if (zone.MonitorHandle != 0 && _scratchOccludedMonitors.Contains(zone.MonitorHandle))
                continue;

            var onMonitor = rawBounds.Intersect(zone.MonitorBoundsPx);
            if (!onMonitor.IsEmpty && onMonitor.IntersectsWith(zone.DockBoundsPx))
            {
                mayOverlapAnyUnoccludedZone = true;
                break;
            }
        }

        if (!mayOverlapAnyUnoccludedZone)
            return true;

        if (IsWindowCloaked(hwnd))
            return true;

        var clsSpan = NativeMethods.GetWindowClassNameSpan(hwnd);
        if (DockIntellihideEvaluator.IsIgnoredShellClass(clsSpan))
            return true;

        if (!TryGetVisibleWindowRect(hwnd, out var visibleRect))
            return true;

        var style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE).ToInt64();
        var hasCaption = (style & NativeMethods.WS_CAPTION) == NativeMethods.WS_CAPTION;
        var hasThickFrame = (style & NativeMethods.WS_THICKFRAME) != 0;

        uint rootPid = 0;
        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        if (root != 0 && root != hwnd)
            NativeMethods.GetWindowThreadProcessId(root, out rootPid);

        uint ownerPid = 0;
        var owner = NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER);
        if (owner != 0)
            NativeMethods.GetWindowThreadProcessId(owner, out ownerPid);

        var candidate = new IntellihideWindowCandidate(
            Handle: hwnd,
            ProcessId: pid,
            IsVisible: true,
            IsIconic: false,
            IsCloaked: false,
            IsToolWindow: false,
            IsNoActivate: isNoActivate,
            IsAppWindow: isAppWindow,
            IsClickThroughLayered: false,
            HasCaption: hasCaption,
            HasThickFrame: hasThickFrame,
            ClassName: string.Empty,
            VisibleBoundsPx: visibleRect,
            RootAncestorProcessId: rootPid,
            OwnerProcessId: ownerPid);

        if (!DockIntellihideEvaluator.IsCandidateWindowEligible(candidate, _ownProcessId))
            return true;

        for (var i = 0; i < zones.Length; i++)
        {
            var zone = zones[i];
            if (zone.MonitorHandle != 0 && _scratchOccludedMonitors.Contains(zone.MonitorHandle))
                continue;

            if (DockIntellihideEvaluator.DoesWindowOverlapMonitorDock(candidate, zone, _ownProcessId))
                _scratchOccludedMonitors.Add(zone.MonitorHandle);
        }

        // Early exit as soon as every active Dock monitor is already occluded.
        return !AllZonesOccluded(zones, _scratchOccludedMonitors);
    }

    private static bool AllZonesOccluded(DockMonitorZone[] zones, HashSet<nint> occludedMonitors)
    {
        for (var i = 0; i < zones.Length; i++)
        {
            if (!occludedMonitors.Contains(zones[i].MonitorHandle))
                return false;
        }
        return zones.Length > 0;
    }

    private static bool ZonesEqual(DockMonitorZone[] a, DockMonitorZone[] b)
    {
        if (a.Length != b.Length)
            return false;

        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i])
                return false;
        }
        return true;
    }

    private static bool TryGetVisibleWindowRect(nint hwnd, out PhysicalRect rect)
    {
        if (NativeMethods.DwmGetWindowAttributeRect(
                hwnd,
                NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                out NativeMethods.RECT dwmRect,
                Marshal.SizeOf<NativeMethods.RECT>()) == 0 &&
            dwmRect.Width > 0 &&
            dwmRect.Height > 0)
        {
            rect = new PhysicalRect(dwmRect.Left, dwmRect.Top, dwmRect.Right, dwmRect.Bottom);
            return true;
        }

        if (NativeMethods.GetWindowRect(hwnd, out var winRect) &&
            winRect.Width > 0 &&
            winRect.Height > 0)
        {
            rect = new PhysicalRect(winRect.Left, winRect.Top, winRect.Right, winRect.Bottom);
            return true;
        }

        rect = default;
        return false;
    }

    private static bool IsWindowCloaked(nint hwnd)
    {
        return NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 &&
               cloaked != 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        FullscreenStateChanged = null;
        FullscreenMonitorsChanged = null;
        lock (_stateLock)
        {
            _dockZones = [];
            _occludedMonitors.Clear();
            _isAnyOccluded = false;
        }
    }
}
