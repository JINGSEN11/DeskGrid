using System.Diagnostics;
using System.Windows.Automation;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

/// <summary>
/// Interacts with Windows 11 22H2+ (XAML Islands) and Windows 10 native system tray overflow
/// panels using built-in WPF UI Automation and Win32 P/Invoke (zero third-party NuGet dependencies).
/// </summary>
public sealed class SystemTrayService : IDisposable
{
    private const int HitMarginPx = 10;

    private readonly object _watchLock = new();
    private readonly List<nint> _watchHooks = [];
    private NativeMethods.WinEventDelegate? _watchDelegate;
    private Action? _onOverflowStateChanged;
    private volatile nint _trackedOverflowHwnd;
    private bool _disposed;

    private static readonly string[] OverflowAndPopupClasses =
    [
        "TopLevelWindowForOverflowXamlIsland",
        "NotifyIconOverflowWindow",
        "Xaml_WindowedPopupClass",
        "#32768"
    ];

    private static readonly string[] ShellTaskbarClasses =
    [
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd"
    ];

    // Desktop host windows (WorkerW has WS_POPUP | WS_EX_TOOLWINDOW) must never be treated as tray popups.
    private static readonly string[] NonTrayWindowClasses =
    [
        "Progman",
        "WorkerW",
        "SHELLDLL_DefView",
        "SysListView32",
        "FolderView"
    ];

    private static readonly string[] ChevronNameKeywords =
    [
        "显示隐藏的图标",
        "show hidden icons",
        "notification chevron",
        "系统托盘溢出",
        "system tray overflow"
    ];

    /// <summary>
    /// Starts a short-lived WinEventHook watch (must be called on the UI message-loop thread)
    /// for foreground focus changes and overflow window hide/destroy/cloak events.
    /// Must be stopped via <see cref="StopOverflowWatch"/> as soon as the overflow closes.
    /// </summary>
    public void StartOverflowWatch(Action onOverflowStateChanged)
    {
        ArgumentNullException.ThrowIfNull(onOverflowStateChanged);

        lock (_watchLock)
        {
            if (_disposed)
                return;

            StopOverflowWatchLocked();

            _onOverflowStateChanged = onOverflowStateChanged;
            _trackedOverflowHwnd = FindVisibleOverflowWindow();
            _watchDelegate = OnOverflowWinEvent;

            RegisterWatchHookLocked(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND);
            RegisterWatchHookLocked(NativeMethods.EVENT_OBJECT_DESTROY, NativeMethods.EVENT_OBJECT_HIDE);
            RegisterWatchHookLocked(NativeMethods.EVENT_OBJECT_CLOAKED, NativeMethods.EVENT_OBJECT_CLOAKED);
        }
    }

    /// <summary>
    /// Immediately unhooks all short-lived overflow WinEventHooks so zero background hooks remain
    /// once the native tray overflow panel closes.
    /// </summary>
    public void StopOverflowWatch()
    {
        lock (_watchLock)
        {
            StopOverflowWatchLocked();
        }
    }

    private void RegisterWatchHookLocked(uint minEvent, uint maxEvent)
    {
        if (_watchDelegate is null)
            return;

        var hook = NativeMethods.SetWinEventHook(
            minEvent,
            maxEvent,
            0,
            _watchDelegate,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        if (hook != 0)
            _watchHooks.Add(hook);
    }

    private void StopOverflowWatchLocked()
    {
        foreach (var hook in _watchHooks)
        {
            if (hook != 0)
                NativeMethods.UnhookWinEvent(hook);
        }
        _watchHooks.Clear();
        _watchDelegate = null;
        _onOverflowStateChanged = null;
        _trackedOverflowHwnd = 0;
    }

    private void OnOverflowWinEvent(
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

        var callback = _onOverflowStateChanged;
        if (callback is null)
            return;

        if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND)
        {
            callback();
            return;
        }

        // For HIDE / DESTROY / CLOAKED events, only signal when the affected HWND is our
        // tracked overflow flyout or a known native tray overflow/popup window class.
        var tracked = _trackedOverflowHwnd;
        if (tracked != 0 && hwnd == tracked)
        {
            callback();
            return;
        }

        var cls = NativeMethods.GetWindowClassName(hwnd);
        foreach (var popupClass in OverflowAndPopupClasses)
        {
            if (cls.Equals(popupClass, StringComparison.OrdinalIgnoreCase))
            {
                callback();
                return;
            }
        }
    }

    public bool IsOverflowWindowVisible() => FindVisibleOverflowWindow() != 0;

    public nint FindVisibleOverflowWindow()
    {
        // Win11 22H2+ XAML Islands overflow flyout
        var win11 = NativeMethods.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
        if (IsWindowVisiblyShown(win11))
        {
            _trackedOverflowHwnd = win11;
            return win11;
        }

        // Win10 / legacy overflow flyout
        var win10 = NativeMethods.FindWindow("NotifyIconOverflowWindow", null);
        if (IsWindowVisiblyShown(win10))
        {
            _trackedOverflowHwnd = win10;
            return win10;
        }

        return 0;
    }

    /// <summary>
    /// Asynchronously triggers the Windows native hidden-icons overflow flyout on a background thread
    /// so UI Automation COM calls never block the WPF UI dispatcher, then repositions it to the
    /// clicked Dock's monitor/button coordinates when supported by Explorer.
    /// </summary>
    public Task<bool> TryOpenOverflowAsync(
        int initialDelayMs = 0,
        SystemTrayOverflowAnchor? anchor = null,
        Func<bool>? onNeedSilentTaskbarWake = null,
        Func<bool>? isSessionStillActive = null)
    {
        return Task.Run(async () =>
        {
            try
            {
                if (initialDelayMs > 0)
                    await Task.Delay(initialDelayMs).ConfigureAwait(false);

                if (isSessionStillActive is not null && !isSessionStillActive())
                    return false;

                var overflowHwnd = FindVisibleOverflowWindow();
                if (overflowHwnd != 0)
                {
                    await RepositionOverflowWindowAsync(overflowHwnd, anchor).ConfigureAwait(false);
                    return true;
                }

                // Win10 keeps NotifyIconOverflowWindow alive while hidden; pre-position it so the
                // first visible frame lands at the Dock button instead of flashing elsewhere.
                if (anchor is not null)
                {
                    var legacyOverflow = NativeMethods.FindWindow("NotifyIconOverflowWindow", null);
                    if (legacyOverflow != 0 && !NativeMethods.IsWindowVisible(legacyOverflow))
                        ApplyOverflowPosition(legacyOverflow, anchor.Value);
                }

                // Attempt 1: invoke chevron without surfacing Shell_TrayWnd (zero taskbar flash).
                if (TryInvokeChevronButton(requireVisibleShellTray: false))
                {
                    overflowHwnd = await WaitForOverflowWindowAsync(timeoutMs: 160).ConfigureAwait(false);
                    if (isSessionStillActive is not null && !isSessionStillActive())
                        return false;
                    if (overflowHwnd != 0)
                    {
                        await RepositionOverflowWindowAsync(overflowHwnd, anchor).ConfigureAwait(false);
                        return true;
                    }
                }

                if (isSessionStillActive is not null && !isSessionStillActive())
                    return false;

                // Attempt 2: some Win11 XAML builds require Shell_TrayWnd to be momentarily shown
                // before the chevron InvokePattern or Win+B materializes the overflow flyout.
                if (onNeedSilentTaskbarWake is not null && onNeedSilentTaskbarWake())
                {
                    await Task.Delay(60).ConfigureAwait(false);
                    if (isSessionStillActive is not null && !isSessionStillActive())
                        return false;

                    if (TryInvokeChevronButton(requireVisibleShellTray: true) || TryOpenViaKeyboardFallback())
                    {
                        overflowHwnd = await WaitForOverflowWindowAsync(timeoutMs: 360).ConfigureAwait(false);
                        if (isSessionStillActive is not null && !isSessionStillActive())
                            return false;
                        if (overflowHwnd != 0)
                        {
                            await RepositionOverflowWindowAsync(overflowHwnd, anchor).ConfigureAwait(false);
                            return true;
                        }
                    }

                    return false;
                }

                if (isSessionStillActive is not null && !isSessionStillActive())
                    return false;

                // Taskbar already visible: fall back to Win+B -> Space if UIA missed the chevron.
                if (TryOpenViaKeyboardFallback())
                {
                    overflowHwnd = await WaitForOverflowWindowAsync(timeoutMs: 300).ConfigureAwait(false);
                    if (overflowHwnd != 0)
                    {
                        await RepositionOverflowWindowAsync(overflowHwnd, anchor).ConfigureAwait(false);
                        return true;
                    }
                }

                return false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemTrayService] TryOpenOverflowAsync failed: {ex.Message}");
                return false;
            }
        });
    }

    private async Task<nint> WaitForOverflowWindowAsync(int timeoutMs)
    {
        var deadline = Environment.TickCount64 + Math.Max(20, timeoutMs);
        while (Environment.TickCount64 <= deadline)
        {
            var hwnd = FindVisibleOverflowWindow();
            if (hwnd != 0)
                return hwnd;

            await Task.Delay(5).ConfigureAwait(false);
        }

        return FindVisibleOverflowWindow();
    }

    /// <summary>
    /// Attempts to anchor the native overflow flyout near the clicked Dock button (including on
    /// secondary monitors).
    /// Note on Windows 11 XAML Island constraints: <c>TopLevelWindowForOverflowXamlIsland</c> is
    /// owned/anchored by Explorer's primary <c>Shell_TrayWnd</c>. On multi-monitor or mixed-DPI
    /// setups, Explorer's XAML Island layout pass may reject cross-monitor <c>SetWindowPos</c> or
    /// snap the flyout back to the primary taskbar. To avoid visible flicker, spurious dismissal,
    /// or abnormal occlusion, we check whether the first move took effect and perform at most one
    /// 60ms post-animation settle correction (never looping against Explorer).
    /// </summary>
    private static async Task RepositionOverflowWindowAsync(nint overflowHwnd, SystemTrayOverflowAnchor? anchor)
    {
        if (overflowHwnd == 0 || anchor is null)
            return;

        var firstMoveAccepted = ApplyOverflowPosition(overflowHwnd, anchor.Value);
        if (!firstMoveAccepted)
            return;

        // Explorer's Win11 XAML flyout entrance can snap back to the primary taskbar on frame 1;
        // verify once after a short settle delay without looping (avoiding flicker).
        await Task.Delay(60).ConfigureAwait(false);
        if (!IsWindowVisiblyShown(overflowHwnd))
            return;

        if (NativeMethods.GetWindowRect(overflowHwnd, out var rc) && rc.Width > 10 && rc.Height > 10)
        {
            var target = SystemTrayPeekStateMachine.CalculateOverflowPlacement(anchor.Value, rc.Width, rc.Height);
            if (Math.Abs(rc.Left - target.X) > 4 || Math.Abs(rc.Top - target.Y) > 4)
                ApplyOverflowPosition(overflowHwnd, anchor.Value);
        }
    }

    private static bool ApplyOverflowPosition(nint overflowHwnd, SystemTrayOverflowAnchor anchor)
    {
        if (!NativeMethods.GetWindowRect(overflowHwnd, out var beforeRc) || beforeRc.Width <= 10 || beforeRc.Height <= 10)
            return false;

        var target = SystemTrayPeekStateMachine.CalculateOverflowPlacement(anchor, beforeRc.Width, beforeRc.Height);
        if (Math.Abs(beforeRc.Left - target.X) <= 4 && Math.Abs(beforeRc.Top - target.Y) <= 4)
            return true;

        var moved = NativeMethods.SetWindowPos(
            overflowHwnd,
            0,
            target.X,
            target.Y,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        if (!moved)
            return false;

        // If Explorer's Win11 XAML Island synchronously blocked the cross-monitor move (rect unchanged),
        // do not retry and fight Explorer to avoid flicker or abnormal Z-order/occlusion artifacts.
        if (NativeMethods.GetWindowRect(overflowHwnd, out var afterRc))
        {
            var stayedPut = Math.Abs(afterRc.Left - beforeRc.Left) <= 2 && Math.Abs(afterRc.Top - beforeRc.Top) <= 2;
            if (stayedPut)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Safely dismisses the Windows native hidden-icons overflow flyout without destroying Explorer's host window.
    /// Prefers VK_ESCAPE when the overflow already holds foreground focus so we avoid unnecessarily
    /// re-invoking Shell_TrayWnd's chevron (which would wake the hidden taskbar on Windows 11).
    /// </summary>
    public Task TryCloseOverflowAsync()
    {
        return Task.Run(async () =>
        {
            try
            {
                var overflowHwnd = FindVisibleOverflowWindow();
                if (overflowHwnd == 0)
                    return;

                var fg = NativeMethods.GetForegroundWindow();
                var fgRoot = fg != 0 ? NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOT) : 0;
                if (fg == overflowHwnd || fgRoot == overflowHwnd)
                {
                    NativeMethods.keybd_event(NativeMethods.VK_ESCAPE, 0, 0, 0);
                    NativeMethods.keybd_event(NativeMethods.VK_ESCAPE, 0, NativeMethods.KEYEVENTF_KEYUP, 0);

                    await Task.Delay(50).ConfigureAwait(false);
                    if (!IsWindowVisiblyShown(overflowHwnd))
                        return;
                }

                // Fallback: invoke the native chevron toggle cleanly if Escape did not collapse it
                if (TryInvokeChevronButton(requireVisibleShellTray: false))
                    return;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemTrayService] TryCloseOverflowAsync failed: {ex.Message}");
            }
        });
    }

    public SystemTrayPeekObservation ObservePeekState(bool includeShellTaskbar = true, PhysicalRect? keepAliveRectPx = null)
    {
        var overflowHwnd = FindVisibleOverflowWindow();
        var isOverflowVisible = overflowHwnd != 0;
        var shellTrayHwnd = includeShellTaskbar ? NativeMethods.FindWindow("Shell_TrayWnd", null) : 0;

        var isContextMenuOpen = DetectOpenContextMenu();
        var fg = NativeMethods.GetForegroundWindow();
        var isForegroundInTray = fg != 0 && IsTrayOrPopupWindow(fg, shellTrayHwnd, overflowHwnd, includeShellTaskbar);
        var isCursorOverTray = IsCursorOverTaskbarOrOverflow(shellTrayHwnd, overflowHwnd, keepAliveRectPx);
        var isForegroundExternal = false;

        if (fg != 0 && !isForegroundInTray && !isContextMenuOpen && !IsOwnProcessWindow(fg))
        {
            var isFgShellTaskbar = IsShellTaskbarWindow(fg);
            // Focus moved to desktop (Progman/WorkerW) or another app window, OR in hidden-taskbar
            // mode the overflow closed and Explorer bounced focus back onto the woken Shell_TrayWnd.
            isForegroundExternal = !isFgShellTaskbar || (!includeShellTaskbar && !isOverflowVisible);
        }

        return new SystemTrayPeekObservation(
            IsOverflowVisible: isOverflowVisible,
            IsForegroundInTrayOrPopup: isForegroundInTray,
            IsContextMenuOpen: isContextMenuOpen,
            IsCursorOverTaskbarOrOverflow: isCursorOverTray,
            IsForegroundExternalWindow: isForegroundExternal);
    }

    public bool IsPointInsideTrayOrPopup(int screenX, int screenY, bool includeShellTaskbar = true)
    {
        var shellTray = includeShellTaskbar ? NativeMethods.FindWindow("Shell_TrayWnd", null) : 0;
        if (includeShellTaskbar && IsPointInsideWindowRect(shellTray, screenX, screenY, marginPx: HitMarginPx))
            return true;

        var overflow = FindVisibleOverflowWindow();
        if (IsPointInsideWindowRect(overflow, screenX, screenY, marginPx: HitMarginPx))
            return true;

        var hitHwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = screenX, Y = screenY });
        if (hitHwnd != 0)
        {
            var root = NativeMethods.GetAncestor(hitHwnd, NativeMethods.GA_ROOT);
            var target = root != 0 ? root : hitHwnd;
            if (IsTrayOrPopupWindow(target, shellTray, overflow, includeShellTaskbar))
                return true;
        }

        return false;
    }

    private static bool TryInvokeChevronButton(bool requireVisibleShellTray = true)
    {
        var shellTrayHwnd = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (shellTrayHwnd == 0)
            return false;
        if (requireVisibleShellTray && !NativeMethods.IsWindowVisible(shellTrayHwnd))
            return false;

        // Path 1: Win11 22H2+ UI Automation on Shell_TrayWnd (XAML Islands chevron button)
        try
        {
            var trayElement = AutomationElement.FromHandle(shellTrayHwnd);
            if (trayElement is not null)
            {
                var chevron = FindWin11OverflowChevron(trayElement);
                if (chevron is not null && TryInvokeAutomationElement(chevron))
                    return true;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemTrayService] UIA chevron lookup failed: {ex.Message}");
        }

        // Path 2: Win10 / classic Explorer TrayNotifyWnd -> Button
        try
        {
            var trayNotify = NativeMethods.FindWindowEx(shellTrayHwnd, 0, "TrayNotifyWnd", null);
            if (trayNotify != 0)
            {
                var button = NativeMethods.FindWindowEx(trayNotify, 0, "Button", null);
                if (button != 0)
                {
                    NativeMethods.PostMessage(button, NativeMethods.BM_CLICK, 0, 0);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemTrayService] Win10 TrayNotifyWnd fallback failed: {ex.Message}");
        }

        return false;
    }

    private static AutomationElement? FindWin11OverflowChevron(AutomationElement trayRoot)
    {
        // 1. Most reliable Win11 22H2/23H2/24H2/25H2 class name for the overflow chevron
        var byClass = trayRoot.FindFirst(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.ChevronIconView"));
        if (byClass is not null)
            return byClass;

        // 2. Fallback: scan Buttons under Shell_TrayWnd for localized chevron name or SystemTrayIcon chevron
        var buttons = trayRoot.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));

        AutomationElement? systemTrayIconFallback = null;
        foreach (AutomationElement button in buttons)
        {
            try
            {
                var name = button.Current.Name ?? string.Empty;
                foreach (var kw in ChevronNameKeywords)
                {
                    if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                        return button;
                }

                if (systemTrayIconFallback is null &&
                    string.Equals(button.Current.AutomationId, "SystemTrayIcon", StringComparison.OrdinalIgnoreCase))
                {
                    // Guard: only treat SystemTrayIcon as chevron candidate if it is not a known status icon
                    var className = button.Current.ClassName ?? string.Empty;
                    if (className.Contains("Chevron", StringComparison.OrdinalIgnoreCase))
                        systemTrayIconFallback = button;
                }
            }
            catch
            {
                // Ignore transient UIA elements that disappear mid-walk
            }
        }

        return systemTrayIconFallback;
    }

    private static bool TryInvokeAutomationElement(AutomationElement element)
    {
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invokeObj) &&
            invokeObj is InvokePattern invoke)
        {
            invoke.Invoke();
            return true;
        }

        if (element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggleObj) &&
            toggleObj is TogglePattern toggle)
        {
            toggle.Toggle();
            return true;
        }

        // Some Win11 XAML builds wrap the clickable Button directly around or inside ChevronIconView
        var childButton = element.FindFirst(
            TreeScope.Children,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        if (childButton is not null &&
            childButton.TryGetCurrentPattern(InvokePattern.Pattern, out var childInvokeObj) &&
            childInvokeObj is InvokePattern childInvoke)
        {
            childInvoke.Invoke();
            return true;
        }

        var parent = TreeWalker.ControlViewWalker.GetParent(element);
        if (parent is not null &&
            parent.TryGetCurrentPattern(InvokePattern.Pattern, out var parentInvokeObj) &&
            parentInvokeObj is InvokePattern parentInvoke)
        {
            parentInvoke.Invoke();
            return true;
        }

        return false;
    }

    private bool TryOpenViaKeyboardFallback()
    {
        var shellTrayHwnd = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (shellTrayHwnd == 0 || !NativeMethods.IsWindowVisible(shellTrayHwnd))
            return false;

        NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, 0, 0);
        NativeMethods.keybd_event(NativeMethods.VK_B, 0, 0, 0);
        NativeMethods.keybd_event(NativeMethods.VK_B, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
        NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_KEYUP, 0);

        Thread.Sleep(90);

        if (IsOverflowWindowVisible())
            return true;

        var fg = NativeMethods.GetForegroundWindow();
        if (fg == shellTrayHwnd || NativeMethods.GetAncestor(fg, NativeMethods.GA_ROOT) == shellTrayHwnd)
        {
            NativeMethods.keybd_event(NativeMethods.VK_SPACE, 0, 0, 0);
            NativeMethods.keybd_event(NativeMethods.VK_SPACE, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
            return true;
        }

        return false;
    }

    private static bool IsWindowVisiblyShown(nint hwnd)
    {
        if (hwnd == 0 || !NativeMethods.IsWindowVisible(hwnd))
            return false;

        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 &&
            cloaked != 0)
        {
            return false;
        }

        return NativeMethods.GetWindowRect(hwnd, out var rc) && rc.Width > 10 && rc.Height > 10;
    }

    private static bool DetectOpenContextMenu()
    {
        var win32Menu = NativeMethods.FindWindow("#32768", null);
        if (win32Menu != 0 && NativeMethods.IsWindowVisible(win32Menu))
            return true;

        var gti = new NativeMethods.GUITHREADINFO
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.GUITHREADINFO>()
        };
        if (NativeMethods.GetGUIThreadInfo(0, ref gti) &&
            (gti.flags & (NativeMethods.GUI_INMENUMODE | NativeMethods.GUI_POPUPMENUMODE)) != 0)
        {
            return true;
        }

        return false;
    }

    private static bool IsOwnProcessWindow(nint hwnd)
    {
        if (hwnd == 0)
            return false;

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    private static bool IsShellTaskbarWindow(nint hwnd)
    {
        if (hwnd == 0)
            return false;

        if (MatchesShellTaskbarClass(NativeMethods.GetWindowClassName(hwnd)))
            return true;

        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        return root != 0 && root != hwnd && MatchesShellTaskbarClass(NativeMethods.GetWindowClassName(root));
    }

    private static bool MatchesShellTaskbarClass(string cls)
    {
        foreach (var taskbarClass in ShellTaskbarClasses)
        {
            if (cls.Equals(taskbarClass, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsTrayOrPopupWindow(nint hwnd, nint shellTrayHwnd, nint overflowHwnd, bool includeShellTaskbar)
    {
        if (hwnd == 0)
            return false;

        if (overflowHwnd != 0 && hwnd == overflowHwnd)
            return true;

        if (includeShellTaskbar && shellTrayHwnd != 0 && hwnd == shellTrayHwnd)
            return true;

        var root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        if (root != 0)
        {
            if (overflowHwnd != 0 && root == overflowHwnd)
                return true;
            if (includeShellTaskbar && shellTrayHwnd != 0 && root == shellTrayHwnd)
                return true;
        }

        // Never treat DeskGrid's own windows (DockWindow / DesktopBoxWindow) as native tray popups.
        if (IsOwnProcessWindow(hwnd))
            return false;

        // Check root window class BEFORE generic substring heuristics so child windows of
        // Shell_TrayWnd (e.g. TrayNotifyWnd / XAML input hosts) never falsely keep a hidden-taskbar
        // Peek session alive via the "Tray" substring match.
        if (root != 0 && root != hwnd)
        {
            var rootCls = NativeMethods.GetWindowClassName(root);
            if (MatchesShellTaskbarClass(rootCls))
                return includeShellTaskbar;

            foreach (var nonTrayClass in NonTrayWindowClasses)
            {
                if (rootCls.Equals(nonTrayClass, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }

        var cls = NativeMethods.GetWindowClassName(hwnd);
        foreach (var nonTrayClass in NonTrayWindowClasses)
        {
            if (cls.Equals(nonTrayClass, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        foreach (var popupClass in OverflowAndPopupClasses)
        {
            if (cls.Equals(popupClass, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (MatchesShellTaskbarClass(cls))
            return includeShellTaskbar;

        // Recognize custom-drawn tray context menus & flyouts (WeChat, QQ, Steam, Electron, Qt, WinUI)
        if (cls.Contains("Menu", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Popup", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Flyout", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Tray", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Only match generic popup toolwindows when they are TOPMOST (real tray context menus),
        // preventing desktop host / wallpaper / widget windows from trapping the session.
        var style = (uint)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        if ((style & NativeMethods.WS_POPUP) != 0 &&
            (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0 &&
            (exStyle & NativeMethods.WS_EX_TOPMOST) != 0 &&
            (exStyle & NativeMethods.WS_EX_APPWINDOW) == 0)
        {
            return true;
        }

        return false;
    }

    private static bool IsCursorOverTaskbarOrOverflow(
        nint shellTrayHwnd,
        nint overflowHwnd,
        PhysicalRect? keepAliveRectPx = null)
    {
        if (!NativeMethods.GetCursorPos(out var pt))
            return false;

        // The Dock's ^ trigger button counts as part of the tray hit area so the overflow
        // stays open while the cursor is still resting on the button after clicking it.
        if (keepAliveRectPx is { } keepAlive &&
            pt.X >= keepAlive.Left - HitMarginPx &&
            pt.X <= keepAlive.Right + HitMarginPx &&
            pt.Y >= keepAlive.Top - HitMarginPx &&
            pt.Y <= keepAlive.Bottom + HitMarginPx)
        {
            return true;
        }

        return IsPointInsideWindowRect(shellTrayHwnd, pt.X, pt.Y, marginPx: HitMarginPx) ||
               IsPointInsideWindowRect(overflowHwnd, pt.X, pt.Y, marginPx: HitMarginPx);
    }

    private static bool IsPointInsideWindowRect(nint hwnd, int x, int y, int marginPx)
    {
        if (hwnd == 0 || !NativeMethods.IsWindowVisible(hwnd))
            return false;

        if (!NativeMethods.GetWindowRect(hwnd, out var rc) || rc.Width <= 0 || rc.Height <= 0)
            return false;

        return x >= rc.Left - marginPx &&
               x <= rc.Right + marginPx &&
               y >= rc.Top - marginPx &&
               y <= rc.Bottom + marginPx;
    }

    public void Dispose()
    {
        lock (_watchLock)
        {
            if (_disposed)
                return;

            _disposed = true;
            StopOverflowWatchLocked();
        }
    }
}
