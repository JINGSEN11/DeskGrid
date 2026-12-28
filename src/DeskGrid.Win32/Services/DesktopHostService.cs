using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

public sealed class GlobalMouseButtonEventArgs : EventArgs
{
    public GlobalMouseButtonEventArgs(int screenX, int screenY, bool isRightButton)
    {
        ScreenX = screenX;
        ScreenY = screenY;
        IsRightButton = isRightButton;
    }

    public int ScreenX { get; }
    public int ScreenY { get; }
    public bool IsRightButton { get; }
}

public readonly record struct WheelHitTarget(nint Hwnd, PhysicalRect PillRect);

public sealed class GlobalMouseWheelEventArgs : EventArgs
{
    public GlobalMouseWheelEventArgs(int screenX, int screenY, int wheelDelta, bool resetAccumulatorBeforeHandling = false)
    {
        ScreenX = screenX;
        ScreenY = screenY;
        WheelDelta = wheelDelta;
        ResetAccumulatorBeforeHandling = resetAccumulatorBeforeHandling;
    }

    public int ScreenX { get; }
    public int ScreenY { get; }

    /// <summary>Signed wheel delta: positive = scrolled up, negative = scrolled down (one notch = ±120).</summary>
    public int WheelDelta { get; }

    /// <summary>True when at least one off-Dock or modifier-held wheel event occurred since the last Dock hit.</summary>
    public bool ResetAccumulatorBeforeHandling { get; }
}

public sealed class DesktopHostService : IDisposable
{
    private static readonly ConcurrentDictionary<nint, byte> HookedDockHwnds = new();
    private static readonly ConcurrentDictionary<nint, byte> DesktopPinnedDockHwnds = new();
    private static readonly ConcurrentDictionary<nint, byte> HookedDesktopBoxHwnds = new();

    private nint _mouseHook;
    private NativeMethods.LowLevelMouseProc? _mouseProc;
    private long _lastClickTick;
    private NativeMethods.POINT _lastClickPoint;
    private Dispatcher? _dispatcher;
    private WheelHitTarget[] _wheelHitTargets = [];
    private int _wheelScrolledOutsideDock;
    private bool _disposed;

    public event EventHandler? EmptyDesktopDoubleClicked;
    public event EventHandler<GlobalMouseButtonEventArgs>? GlobalMouseButtonDown;
    public event EventHandler<GlobalMouseWheelEventArgs>? GlobalMouseWheel;

    /// <summary>
    /// Atomically publishes the current set of interactive Dock pill targets for lock-free
    /// synchronous hit-testing inside the low-level mouse wheel hook. Pass empty when the feature
    /// is disabled or all Docks are hidden/blocked by overlays.
    /// </summary>
    public void UpdateWheelHitTargets(WheelHitTarget[]? targets)
    {
        var snapshot = targets is { Length: > 0 } ? targets : [];
        Volatile.Write(ref _wheelHitTargets, snapshot);
        if (snapshot.Length == 0)
            Volatile.Write(ref _wheelScrolledOutsideDock, 1);
    }

    public static (nint DesktopHostParent, nint DefView, nint SysListView) FindDesktopShellWindows()
    {
        // Step 1: Check standard Progman host first.
        var progman = NativeMethods.FindWindow("Progman", null);
        if (progman != 0)
        {
            var defView = NativeMethods.FindWindowEx(progman, 0, "SHELLDLL_DefView", null);
            if (defView != 0)
            {
                var listView = NativeMethods.FindWindowEx(defView, 0, "SysListView32", null);
                return (progman, defView, listView);
            }
        }

        // Step 2: Explicitly iterate all top-level WorkerW windows (Win11 / dynamic wallpaper compatibility).
        nint workerW = 0;
        while ((workerW = NativeMethods.FindWindowEx(0, workerW, "WorkerW", null)) != 0)
        {
            var defView = NativeMethods.FindWindowEx(workerW, 0, "SHELLDLL_DefView", null);
            if (defView != 0)
            {
                var listView = NativeMethods.FindWindowEx(defView, 0, "SysListView32", null);
                return (workerW, defView, listView);
            }
        }

        // Step 3: Broad fallback across all top-level windows if hosted by another shell class.
        nint foundHost = 0;
        nint foundDefView = 0;
        nint foundListView = 0;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            var defView = NativeMethods.FindWindowEx(hwnd, 0, "SHELLDLL_DefView", null);
            if (defView != 0)
            {
                foundHost = hwnd;
                foundDefView = defView;
                foundListView = NativeMethods.FindWindowEx(defView, 0, "SysListView32", null);
                return false;
            }
            return true;
        }, 0);

        return (foundHost, foundDefView, foundListView);
    }

    /// <summary>
    /// Pins a WPF Window to the desktop Z-layer (above wallpaper/desktop icons, below normal app windows),
    /// hides it from Alt+Tab, and prevents Win+D (Show Desktop) from minimizing it.
    /// </summary>
    public static void AttachWindowToDesktopLayer(Window window)
    {
        var helper = new WindowInteropHelper(window);
        var hwnd = helper.Handle;
        if (hwnd == 0) return;

        // Hide from Alt+Tab and taskbar
        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle = (exStyle | NativeMethods.WS_EX_TOOLWINDOW) & ~NativeMethods.WS_EX_APPWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, exStyle);

        // Set owner to Progman/WorkerW hosting SHELLDLL_DefView so Win+D does NOT minimize this box
        var (desktopParent, _, _) = FindDesktopShellWindows();
        if (desktopParent != 0)
        {
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWLP_HWNDPARENT, desktopParent);
        }

        if (HookedDesktopBoxHwnds.TryAdd(hwnd, 0))
        {
            var source = HwndSource.FromHwnd(hwnd);
            source?.AddHook(DesktopLayerWndProc);
        }

        SendToBottom(hwnd);
    }

    public static void DetachDesktopLayerHook(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
            return;

        if (HookedDesktopBoxHwnds.TryRemove(hwnd, out _))
        {
            try
            {
                HwndSource.FromHwnd(hwnd)?.RemoveHook(DesktopLayerWndProc);
            }
            catch
            {
                // Ignore during shutdown
            }
        }
    }

    public static void SendToBottom(nint hwnd)
    {
        if (hwnd == 0) return;
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_BOTTOM,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    internal static nint ComputeClickThroughExStyle(nint currentExStyle, bool clickThrough) =>
        clickThrough
            ? (currentExStyle | NativeMethods.WS_EX_TRANSPARENT)
            : (currentExStyle & ~NativeMethods.WS_EX_TRANSPARENT);

    public static bool ShouldDockBeClickThrough(bool isIntellihideSoftHidden, bool isTrayPeekDodging) =>
        isIntellihideSoftHidden || isTrayPeekDodging;

    /// <summary>
    /// Toggles WS_EX_TRANSPARENT on a top-level WPF window so clicks pass through cleanly
    /// while the Dock is soft-hidden (Intellihide auto-hide or System Tray taskbar Peek).
    /// </summary>
    public static void SetWindowClickThrough(Window window, bool clickThrough)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
            return;

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        var updated = ComputeClickThroughExStyle(exStyle, clickThrough);

        if (updated != exStyle)
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, updated);
    }

    internal static nint ComputeFloatingDockExStyle(nint currentExStyle) =>
        (currentExStyle | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE) & ~NativeMethods.WS_EX_APPWINDOW;

    internal static bool ShouldPromoteDockToTopmost(
        bool isWindowVisible,
        bool isAlreadyTopmost,
        bool hadOwner,
        bool wasDesktopPinned,
        bool temporarilyTopmost)
    {
        if (!isWindowVisible)
            return false;

        return !isAlreadyTopmost || hadOwner || wasDesktopPinned || temporarilyTopmost;
    }

    public static bool IsDockPinnedToDesktop(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        return hwnd != 0 && DesktopPinnedDockHwnds.ContainsKey(hwnd);
    }

    public static void ConfigureFloatingDockWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        var updated = ComputeFloatingDockExStyle(exStyle);
        if (updated != exStyle)
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, updated);

        if (HookedDockHwnds.TryAdd(hwnd, 0))
        {
            var source = HwndSource.FromHwnd(hwnd);
            source?.AddHook(DockLayerWndProc);
        }
    }

    public static void ConfigureNoActivateToastWindow(Window window) =>
        ConfigureNoActivateToolWindow(window);

    /// <summary>
    /// Applies WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE and removes WS_EX_APPWINDOW so floating
    /// tool/trigger windows stay out of Alt+Tab and never steal foreground focus.
    /// </summary>
    public static void ConfigureNoActivateToolWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        var updated = ComputeFloatingDockExStyle(exStyle);
        if (updated != exStyle)
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, updated);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, byte> HookedNoActivateHwnds = new();

    public static void AttachNoActivateMessageHook(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
            return;

        if (!HookedNoActivateHwnds.TryAdd(hwnd, 0))
            return;

        var source = HwndSource.FromHwnd(hwnd);
        if (source is null)
        {
            HookedNoActivateHwnds.TryRemove(hwnd, out _);
            return;
        }

        source.AddHook(NoActivateWndProc);
    }

    public static void DetachNoActivateMessageHook(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
            return;

        if (!HookedNoActivateHwnds.TryRemove(hwnd, out _))
            return;

        var source = HwndSource.FromHwnd(hwnd);
        source?.RemoveHook(NoActivateWndProc);
    }

    private static nint NoActivateWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return NativeMethods.MA_NOACTIVATE;
        }

        if (msg == NativeMethods.WM_GETMINMAXINFO && lParam != 0)
        {
            // Borderless tool windows (Drop Shelf pill/trigger) resize far below the system's
            // minimum tracking size; without this, tiny widths near the left screen edge get
            // clamped to the default minimum window width and appear thick/large.
            var info = Marshal.PtrToStructure<NativeMethods.MINMAXINFO>(lParam);
            info.ptMinTrackSize.X = 1;
            info.ptMinTrackSize.Y = 1;
            if (info.ptMaxTrackSize.X <= 0)
                info.ptMaxTrackSize.X = 32767;
            if (info.ptMaxTrackSize.Y <= 0)
                info.ptMaxTrackSize.Y = 32767;
            Marshal.StructureToPtr(info, lParam, false);
            handled = true;
            return 0;
        }

        return 0;
    }

    /// <summary>
    /// Dynamically switches a DockWindow between AlwaysOnTop and DesktopOnly (HWND_BOTTOM + Win+D immune),
    /// or temporarily elevates a DesktopOnly Dock to HWND_TOPMOST during edge-hotzone reveal — all live without restart.
    /// </summary>
    public static void ApplyDockLayerMode(Window window, bool desktopOnly, bool temporarilyTopmost = false)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var pinToDesktop = desktopOnly && !temporarilyTopmost;

        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
        {
            window.Topmost = !pinToDesktop;
            return;
        }

        ConfigureFloatingDockWindow(window);

        if (pinToDesktop)
        {
            DesktopPinnedDockHwnds[hwnd] = 0;

            if (window.Topmost)
                window.Topmost = false;

            // Attach owner to Progman/WorkerW hosting SHELLDLL_DefView for Win+D Show Desktop immunity
            var (desktopParent, _, _) = FindDesktopShellWindows();
            if (desktopParent != 0)
            {
                var currentOwner = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWLP_HWNDPARENT);
                if (currentOwner != desktopParent)
                    NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWLP_HWNDPARENT, desktopParent);
            }

            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_NOTOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            SendToBottom(hwnd);
        }
        else
        {
            var wasDesktopPinned = DesktopPinnedDockHwnds.TryRemove(hwnd, out _);

            // Clear desktop owner so HWND_TOPMOST elevates freely above regular and fullscreen windows
            var currentOwner = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWLP_HWNDPARENT);
            var hadOwner = currentOwner != 0;
            if (hadOwner)
                NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWLP_HWNDPARENT, 0);

            var isWindowVisible = NativeMethods.IsWindowVisible(hwnd);
            if (!isWindowVisible)
                return;

            var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
            var isAlreadyTopmost = (exStyle & NativeMethods.WS_EX_TOPMOST) != 0;

            if (!window.Topmost)
                window.Topmost = true;

            if (ShouldPromoteDockToTopmost(
                    isWindowVisible,
                    isAlreadyTopmost,
                    hadOwner,
                    wasDesktopPinned,
                    temporarilyTopmost))
            {
                NativeMethods.SetWindowPos(
                    hwnd,
                    NativeMethods.HWND_TOPMOST,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
        }
    }

    /// <summary>
    /// Re-asserts HWND_TOPMOST (with SWP_SHOWWINDOW | SWP_NOACTIVATE) on a floating DockWindow
    /// without stealing foreground focus, ensuring it remains visible at the very front of the
    /// Z-order after Explorer's native system tray overflow closes and wakes/hides Shell_TrayWnd.
    /// </summary>
    public static void PromoteDockToTopmost(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
        {
            window.Topmost = true;
            return;
        }

        DesktopPinnedDockHwnds.TryRemove(hwnd, out _);
        ConfigureFloatingDockWindow(window);

        var currentOwner = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWLP_HWNDPARENT);
        if (currentOwner != 0)
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWLP_HWNDPARENT, 0);

        if (!window.Topmost)
            window.Topmost = true;

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE |
            NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_SHOWWINDOW);
    }

    public static void DetachDockLayerHook(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
            return;

        DesktopPinnedDockHwnds.TryRemove(hwnd, out _);
        if (HookedDockHwnds.TryRemove(hwnd, out _))
        {
            try
            {
                HwndSource.FromHwnd(hwnd)?.RemoveHook(DockLayerWndProc);
            }
            catch
            {
                // Ignore during shutdown
            }
        }
    }

    private static nint DockLayerWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_WINDOWPOSCHANGING && lParam != 0 && DesktopPinnedDockHwnds.ContainsKey(hwnd))
        {
            var pos = Marshal.PtrToStructure<NativeMethods.WINDOWPOS>(lParam);
            pos.hwndInsertAfter = NativeMethods.HWND_BOTTOM;
            Marshal.StructureToPtr(pos, lParam, false);
        }
        else if (msg == NativeMethods.WM_SYSCOMMAND && ((int)wParam & 0xFFF0) == NativeMethods.SC_MINIMIZE)
        {
            handled = true;
            return 0;
        }

        return 0;
    }

    public static void BringWindowToForeground(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
            return;

        if (NativeMethods.IsIconic(hwnd))
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW);
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_NOTOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_SHOWWINDOW);
        NativeMethods.SetForegroundWindow(hwnd);
    }

    public static bool TryGetCursorScreenPosition(out int x, out int y)
    {
        if (NativeMethods.GetCursorPos(out var pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    public static bool IsCursorOverWindow(nint targetHwnd, int screenX, int screenY)
    {
        if (targetHwnd == 0) return false;
        var hit = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = screenX, Y = screenY });
        if (hit == 0) return false;
        if (hit == targetHwnd) return true;
        return NativeMethods.GetAncestor(hit, NativeMethods.GA_ROOT) == targetHwnd;
    }

    private static nint DesktopLayerWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_WINDOWPOSCHANGING && lParam != 0)
        {
            var pos = Marshal.PtrToStructure<NativeMethods.WINDOWPOS>(lParam);
            pos.hwndInsertAfter = NativeMethods.HWND_BOTTOM;
            Marshal.StructureToPtr(pos, lParam, false);
        }
        else if (msg == NativeMethods.WM_SYSCOMMAND && ((int)wParam & 0xFFF0) == NativeMethods.SC_MINIMIZE)
        {
            handled = true;
            return 0;
        }

        return 0;
    }

    public void StartEmptyDesktopDoubleClickMonitor(Dispatcher dispatcher)
    {
        if (_mouseHook != 0) return;
        _dispatcher = dispatcher;
        _mouseProc = LowLevelMouseCallback;
        var moduleHandle = NativeMethods.GetModuleHandle(null);
        _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc, moduleHandle, 0);
    }

    public void StopEmptyDesktopDoubleClickMonitor()
    {
        if (_mouseHook != 0)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }
        _mouseProc = null;
    }

    private nint LowLevelMouseCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && lParam != 0)
        {
            var msg = (uint)wParam;
            var isLeftDown = msg == NativeMethods.WM_LBUTTONDOWN;
            var isRightDown = msg == NativeMethods.WM_RBUTTONDOWN;
            var isWheel = msg == NativeMethods.WM_MOUSEWHEEL;

            if (isWheel)
            {
                var targets = Volatile.Read(ref _wheelHitTargets);
                if (targets.Length > 0 && GlobalMouseWheel is not null)
                {
                    var hookStruct = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                    var delta = unchecked((short)(hookStruct.mouseData >> 16));
                    const uint injectedMask = NativeMethods.LLMHF_INJECTED | NativeMethods.LLMHF_LOWER_IL_INJECTED;
                    if (delta != 0 && (hookStruct.flags & injectedMask) == 0)
                    {
                        var pt = hookStruct.pt;
                        var hitDock = false;
                        for (var i = 0; i < targets.Length; i++)
                        {
                            var target = targets[i];
                            if (target.PillRect.Contains(pt.X, pt.Y) &&
                                IsCursorOverWindow(target.Hwnd, pt.X, pt.Y))
                            {
                                hitDock = true;
                                break;
                            }
                        }

                        if (hitDock && !SystemShellActionService.IsAnyDesktopSwitchModifierPressed())
                        {
                            var resetBeforeHandling = Interlocked.Exchange(ref _wheelScrolledOutsideDock, 0) != 0;
                            _dispatcher?.BeginInvoke(DispatcherPriority.Input, () =>
                                GlobalMouseWheel?.Invoke(
                                    this,
                                    new GlobalMouseWheelEventArgs(pt.X, pt.Y, delta, resetBeforeHandling)));
                            return (nint)1;
                        }

                        Volatile.Write(ref _wheelScrolledOutsideDock, 1);
                    }
                }
            }
            else if (isLeftDown || isRightDown)
            {
                var hookStruct = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                var pt = hookStruct.pt;

                if (GlobalMouseButtonDown is not null)
                {
                    _dispatcher?.BeginInvoke(DispatcherPriority.Input, () =>
                        GlobalMouseButtonDown?.Invoke(this, new GlobalMouseButtonEventArgs(pt.X, pt.Y, isRightDown)));
                }

                if (isLeftDown)
                {
                    var now = Environment.TickCount64;
                    var dblTime = NativeMethods.GetDoubleClickTime();

                    var dx = Math.Abs(pt.X - _lastClickPoint.X);
                    var dy = Math.Abs(pt.Y - _lastClickPoint.Y);

                    if (now - _lastClickTick <= dblTime && dx <= 6 && dy <= 6)
                    {
                        _lastClickTick = 0;
                        _dispatcher?.BeginInvoke(DispatcherPriority.Background, () => CheckAndRaiseEmptyDesktopDoubleClick(pt));
                    }
                    else
                    {
                        _lastClickTick = now;
                        _lastClickPoint = pt;
                    }
                }
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void CheckAndRaiseEmptyDesktopDoubleClick(NativeMethods.POINT pt)
    {
        var hitHwnd = NativeMethods.WindowFromPoint(pt);
        if (hitHwnd == 0) return;

        var cls = NativeMethods.GetWindowClassName(hitHwnd);
        var (_, defView, listView) = FindDesktopShellWindows();

        if (hitHwnd == listView || cls.Equals("SysListView32", StringComparison.OrdinalIgnoreCase))
        {
            // Verify this SysListView32 belongs to the desktop DefView
            var root = NativeMethods.GetAncestor(hitHwnd, NativeMethods.GA_ROOT);
            var rootCls = NativeMethods.GetWindowClassName(root);
            if (!rootCls.Equals("Progman", StringComparison.OrdinalIgnoreCase) &&
                !rootCls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Clicking empty desktop leaves 0 selected icons; clicking an icon selects it
            var sent = NativeMethods.SendMessageTimeout(
                hitHwnd,
                NativeMethods.LVM_GETSELECTEDCOUNT,
                0,
                0,
                NativeMethods.SMTO_ABORTIFHUNG | NativeMethods.SMTO_NORMAL,
                150,
                out var selectedCount);
            if (sent != 0 && selectedCount == 0)
                EmptyDesktopDoubleClicked?.Invoke(this, EventArgs.Empty);
        }
        else if (hitHwnd == defView ||
                 cls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
                 cls.Equals("Progman", StringComparison.OrdinalIgnoreCase))
        {
            EmptyDesktopDoubleClicked?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopEmptyDesktopDoubleClickMonitor();
        UpdateWheelHitTargets([]);
        _dispatcher = null;
        EmptyDesktopDoubleClicked = null;
        GlobalMouseButtonDown = null;
        GlobalMouseWheel = null;
    }
}
