using System.Diagnostics;
using System.Windows.Automation;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

/// <summary>
/// Interacts with Windows 11 22H2+ (XAML Islands) and Windows 10 native system tray overflow
/// panels using built-in WPF UI Automation and Win32 P/Invoke (zero third-party NuGet dependencies).
/// </summary>
public sealed class SystemTrayService
{
    private const int HitMarginPx = 10;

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

    public bool IsOverflowWindowVisible() => FindVisibleOverflowWindow() != 0;

    public nint FindVisibleOverflowWindow()
    {
        // Win11 22H2+ XAML Islands overflow flyout
        var win11 = NativeMethods.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
        if (IsWindowVisiblyShown(win11))
            return win11;

        // Win10 / legacy overflow flyout
        var win10 = NativeMethods.FindWindow("NotifyIconOverflowWindow", null);
        if (IsWindowVisiblyShown(win10))
            return win10;

        return 0;
    }

    /// <summary>
    /// Asynchronously triggers the Windows native hidden-icons overflow flyout on a background thread
    /// so UI Automation COM calls never block the WPF UI dispatcher, then repositions it to the
    /// clicked Dock's monitor/button coordinates.
    /// </summary>
    public Task<bool> TryOpenOverflowAsync(
        int initialDelayMs = 0,
        SystemTrayOverflowAnchor? anchor = null,
        Func<bool>? onNeedSilentTaskbarWake = null)
    {
        return Task.Run(async () =>
        {
            try
            {
                if (initialDelayMs > 0)
                    await Task.Delay(initialDelayMs).ConfigureAwait(false);

                var overflowHwnd = FindVisibleOverflowWindow();
                if (overflowHwnd != 0)
                {
                    await RepositionOverflowWindowAsync(overflowHwnd, anchor).ConfigureAwait(false);
                    return true;
                }

                // Attempt 1: invoke chevron without surfacing Shell_TrayWnd (zero taskbar flash).
                if (TryInvokeChevronButton(requireVisibleShellTray: false))
                {
                    overflowHwnd = await WaitForOverflowWindowAsync(timeoutMs: 160).ConfigureAwait(false);
                    if (overflowHwnd != 0)
                    {
                        await RepositionOverflowWindowAsync(overflowHwnd, anchor).ConfigureAwait(false);
                        return true;
                    }
                }

                // Attempt 2: some Win11 XAML builds require Shell_TrayWnd to be momentarily shown
                // before the chevron InvokePattern or Win+B materializes the overflow flyout.
                if (onNeedSilentTaskbarWake is not null && onNeedSilentTaskbarWake())
                {
                    await Task.Delay(60).ConfigureAwait(false);
                    if (TryInvokeChevronButton(requireVisibleShellTray: true) || TryOpenViaKeyboardFallback())
                    {
                        overflowHwnd = await WaitForOverflowWindowAsync(timeoutMs: 360).ConfigureAwait(false);
                        if (overflowHwnd != 0)
                        {
                            await RepositionOverflowWindowAsync(overflowHwnd, anchor).ConfigureAwait(false);
                            return true;
                        }
                    }

                    return false;
                }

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

            await Task.Delay(20).ConfigureAwait(false);
        }

        return FindVisibleOverflowWindow();
    }

    private static async Task RepositionOverflowWindowAsync(nint overflowHwnd, SystemTrayOverflowAnchor? anchor)
    {
        if (overflowHwnd == 0 || anchor is null)
            return;

        ApplyOverflowPosition(overflowHwnd, anchor.Value);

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

    private static void ApplyOverflowPosition(nint overflowHwnd, SystemTrayOverflowAnchor anchor)
    {
        if (!NativeMethods.GetWindowRect(overflowHwnd, out var rc) || rc.Width <= 10 || rc.Height <= 10)
            return;

        var target = SystemTrayPeekStateMachine.CalculateOverflowPlacement(anchor, rc.Width, rc.Height);
        NativeMethods.SetWindowPos(
            overflowHwnd,
            0,
            target.X,
            target.Y,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Safely dismisses the Windows native hidden-icons overflow flyout without destroying Explorer's host window.
    /// </summary>
    public Task TryCloseOverflowAsync()
    {
        return Task.Run(() =>
        {
            try
            {
                var overflowHwnd = FindVisibleOverflowWindow();
                if (overflowHwnd == 0)
                    return;

                // Prefer invoking the native chevron toggle cleanly first
                if (TryInvokeChevronButton(requireVisibleShellTray: false))
                    return;

                // Safe fallback: if overflow currently holds focus, send Escape to collapse it cleanly
                if (NativeMethods.GetForegroundWindow() == overflowHwnd)
                {
                    NativeMethods.keybd_event(NativeMethods.VK_ESCAPE, 0, 0, 0);
                    NativeMethods.keybd_event(NativeMethods.VK_ESCAPE, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemTrayService] TryCloseOverflowAsync failed: {ex.Message}");
            }
        });
    }

    public SystemTrayPeekObservation ObservePeekState(bool includeShellTaskbar = true)
    {
        var overflowHwnd = FindVisibleOverflowWindow();
        var isOverflowVisible = overflowHwnd != 0;
        var shellTrayHwnd = includeShellTaskbar ? NativeMethods.FindWindow("Shell_TrayWnd", null) : 0;

        var isContextMenuOpen = DetectOpenContextMenu();
        var isForegroundInTray = IsForegroundWindowInTrayOrPopup(shellTrayHwnd, overflowHwnd, includeShellTaskbar);
        var isCursorOverTray = IsCursorOverTaskbarOrOverflow(shellTrayHwnd, overflowHwnd);

        return new SystemTrayPeekObservation(
            IsOverflowVisible: isOverflowVisible,
            IsForegroundInTrayOrPopup: isForegroundInTray,
            IsContextMenuOpen: isContextMenuOpen,
            IsCursorOverTaskbarOrOverflow: isCursorOverTray);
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

    private static bool IsForegroundWindowInTrayOrPopup(nint shellTrayHwnd, nint overflowHwnd, bool includeShellTaskbar)
    {
        var fg = NativeMethods.GetForegroundWindow();
        if (fg == 0)
            return false;

        return IsTrayOrPopupWindow(fg, shellTrayHwnd, overflowHwnd, includeShellTaskbar);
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
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == (uint)Environment.ProcessId)
            return false;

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

        foreach (var taskbarClass in ShellTaskbarClasses)
        {
            if (cls.Equals(taskbarClass, StringComparison.OrdinalIgnoreCase))
                return includeShellTaskbar;
        }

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

    private static bool IsCursorOverTaskbarOrOverflow(nint shellTrayHwnd, nint overflowHwnd)
    {
        if (!NativeMethods.GetCursorPos(out var pt))
            return false;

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
}
