using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

public enum StartMenuTriggerMethod
{
    None = 0,
    UiaDesktopBridgeToggle = 1,
    UiaTaskbarToggle = 2,
    LegacyStartButtonClick = 3,
    KeyboardLWinFallback = 4,
    SysCommandTaskListFallback = 5
}

public readonly record struct StartMenuTriggerResult(
    bool Triggered,
    StartMenuTriggerMethod Method,
    nint MatchedTaskbarHwnd,
    TaskbarMatchSource MatchSource);

/// <summary>
/// Executes Windows 11 shell-level actions for Dock system entries and Control Center shortcuts.
/// </summary>
public static class SystemShellActionService
{
    private const string DesktopWindowContentBridgeClass = "Windows.UI.Composition.DesktopWindowContentBridge";

    private static readonly Guid ShellApplicationClsid = new("13709620-C279-11CE-A49E-444553540000");
    private static readonly Lazy<Type?> ShellApplicationType =
        new(() => Type.GetTypeFromCLSID(ShellApplicationClsid) ?? Type.GetTypeFromProgID("Shell.Application"));

    private static readonly string[] LocalizedStartButtonNames =
    [
        "Start",
        "开始",
        "開始",
        "スタート",
        "시작"
    ];

    private static readonly string[] StartMenuHostProcessNames =
    [
        "StartMenuExperienceHost.exe",
        "SearchHost.exe",
        "SearchApp.exe",
        "ShellExperienceHost.exe"
    ];

    private static readonly string[] StartMenuHostWindowClasses =
    [
        "Windows.UI.Core.CoreWindow",
        "ApplicationFrameWindow",
        "XamlExplorerHostIslandWindow"
    ];

    private static int _startMenuTriggerInFlight;

    public static void OpenStartMenu() => OpenStartMenu(targetMonitor: null);

    public static void OpenStartMenu(DisplayMonitorInfo? targetMonitor)
    {
        _ = OpenStartMenuAsync(targetMonitor);
    }

    public static Task<StartMenuTriggerResult> OpenStartMenuAsync(DisplayMonitorInfo? targetMonitor = null)
    {
        return targetMonitor is not null
            ? OpenStartMenuForMonitorAsync(
                targetMonitor.Handle,
                targetMonitor.BoundsPx,
                targetMonitor.IsPrimary)
            : OpenStartMenuForMonitorAsync(
                targetMonitorHandle: 0,
                targetMonitorBoundsPx: default,
                isTargetPrimaryMonitor: false);
    }

    /// <summary>
    /// Opens or toggles the Windows Start Menu on the monitor hosting the clicked Dock without
    /// blocking the WPF UI thread.
    /// <para>
    /// On Windows 11 (including 24H2/25H2 Build 26200), querying the taskbar's child
    /// <c>Windows.UI.Composition.DesktopWindowContentBridge</c> via UI Automation exposes
    /// <c>StartButton</c> (<see cref="TogglePattern"/>) even while <c>Shell_TrayWnd</c> or
    /// <c>Shell_SecondaryTrayWnd</c> is hidden (<c>SW_HIDE</c>), enabling targeted secondary-monitor
    /// Start Menu invocation without waking or flashing the hidden native taskbar.
    /// </para>
    /// <para>
    /// When no native taskbar exists on the target secondary monitor (e.g. Windows setting
    /// "Show my taskbar on all displays" is disabled) or UIA is unavailable, degrades cleanly
    /// to <c>VK_LWIN</c> without flickering workarounds.
    /// </para>
    /// </summary>
    public static Task<StartMenuTriggerResult> OpenStartMenuForMonitorAsync(
        nint targetMonitorHandle,
        PhysicalRect targetMonitorBoundsPx = default,
        bool isTargetPrimaryMonitor = false)
    {
        if (Interlocked.CompareExchange(ref _startMenuTriggerInFlight, 1, 0) != 0)
            return Task.FromResult(new StartMenuTriggerResult(false, StartMenuTriggerMethod.None, 0, TaskbarMatchSource.None));

        return Task.Run(() =>
        {
            try
            {
                return ExecuteOpenStartMenu(targetMonitorHandle, targetMonitorBoundsPx, isTargetPrimaryMonitor);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemShellActionService] OpenStartMenu failed: {ex.Message}");
                return new StartMenuTriggerResult(false, StartMenuTriggerMethod.None, 0, TaskbarMatchSource.None);
            }
            finally
            {
                Interlocked.Exchange(ref _startMenuTriggerInFlight, 0);
            }
        });
    }

    internal static IReadOnlyList<TaskbarWindowDescriptor> EnumerateTaskbarWindows()
    {
        var list = new List<TaskbarWindowDescriptor>(4);

        var primary = NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (primary != 0)
            list.Add(BuildTaskbarDescriptor(primary, isPrimaryTaskbar: true));

        nint secondary = 0;
        while ((secondary = NativeMethods.FindWindowEx(0, secondary, "Shell_SecondaryTrayWnd", null)) != 0)
            list.Add(BuildTaskbarDescriptor(secondary, isPrimaryTaskbar: false));

        return list;
    }

    public static bool IsForegroundStartMenuWindow()
    {
        var fg = NativeMethods.GetForegroundWindow();
        if (fg == 0)
            return false;

        var cls = NativeMethods.GetWindowClassName(fg);
        var classMatches = false;
        foreach (var candidateClass in StartMenuHostWindowClasses)
        {
            if (cls.Equals(candidateClass, StringComparison.OrdinalIgnoreCase))
            {
                classMatches = true;
                break;
            }
        }

        if (!classMatches)
            return false;

        NativeMethods.GetWindowThreadProcessId(fg, out var pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId)
            return false;

        var exeName = TryGetProcessFileName(pid);
        if (string.IsNullOrEmpty(exeName))
            return false;

        foreach (var hostName in StartMenuHostProcessNames)
        {
            if (exeName.Equals(hostName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static StartMenuTriggerResult ExecuteOpenStartMenu(
        nint targetMonitorHandle,
        PhysicalRect targetMonitorBoundsPx,
        bool isTargetPrimaryMonitor)
    {
        var hasTargetMonitor = targetMonitorHandle != 0 || !targetMonitorBoundsPx.IsEmpty || isTargetPrimaryMonitor;
        var match = TaskbarMatchResult.Empty;

        if (hasTargetMonitor)
        {
            var taskbars = EnumerateTaskbarWindows();
            match = StartMenuTaskbarMatcher.MatchTargetTaskbar(
                taskbars,
                targetMonitorHandle,
                targetMonitorBoundsPx,
                isTargetPrimaryMonitor);

            if (match.IsMatched &&
                TryTriggerStartOnTaskbar(match.MatchedTaskbar!.Value.Hwnd, out var method))
            {
                return new StartMenuTriggerResult(
                    Triggered: true,
                    Method: method,
                    MatchedTaskbarHwnd: match.MatchedTaskbar.Value.Hwnd,
                    MatchSource: match.Source);
            }
        }

        // Clean, flicker-free fallback when no secondary taskbar exists (e.g. "Show taskbar on all displays" OFF)
        // or UIA failed on the matched taskbar.
        if (TrySendLWinFallback())
        {
            return new StartMenuTriggerResult(
                Triggered: true,
                Method: StartMenuTriggerMethod.KeyboardLWinFallback,
                MatchedTaskbarHwnd: match.IsMatched ? match.MatchedTaskbar!.Value.Hwnd : 0,
                MatchSource: match.Source);
        }

        var fallbackTray = match.IsMatched
            ? match.MatchedTaskbar!.Value.Hwnd
            : NativeMethods.FindWindow("Shell_TrayWnd", null);
        if (fallbackTray != 0 &&
            NativeMethods.PostMessage(fallbackTray, NativeMethods.WM_SYSCOMMAND, NativeMethods.SC_TASKLIST, 0))
        {
            return new StartMenuTriggerResult(
                Triggered: true,
                Method: StartMenuTriggerMethod.SysCommandTaskListFallback,
                MatchedTaskbarHwnd: fallbackTray,
                MatchSource: match.Source);
        }

        return new StartMenuTriggerResult(
            Triggered: false,
            Method: StartMenuTriggerMethod.None,
            MatchedTaskbarHwnd: match.IsMatched ? match.MatchedTaskbar!.Value.Hwnd : 0,
            MatchSource: match.Source);
    }

    private static TaskbarWindowDescriptor BuildTaskbarDescriptor(nint hwnd, bool isPrimaryTaskbar)
    {
        var hMonitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var bounds = NativeMethods.GetWindowRect(hwnd, out var rc)
            ? new PhysicalRect(rc.Left, rc.Top, rc.Right, rc.Bottom)
            : default;
        var isVisible = NativeMethods.IsWindowVisible(hwnd);

        return new TaskbarWindowDescriptor(
            Hwnd: hwnd,
            IsPrimaryTaskbar: isPrimaryTaskbar,
            MonitorHandle: hMonitor,
            BoundsPx: bounds,
            IsVisible: isVisible);
    }

    private static bool TryTriggerStartOnTaskbar(nint taskbarHwnd, out StartMenuTriggerMethod method)
    {
        method = StartMenuTriggerMethod.None;
        if (taskbarHwnd == 0 || !NativeMethods.IsWindow(taskbarHwnd))
            return false;

        // Path 1: Win11 XAML Islands DesktopWindowContentBridge child.
        // Works BOTH when the taskbar is visible AND when hidden via SW_HIDE without waking the taskbar.
        nint bridge = 0;
        while ((bridge = NativeMethods.FindWindowEx(taskbarHwnd, bridge, DesktopWindowContentBridgeClass, null)) != 0)
        {
            if (TryTriggerStartViaUiaRoot(bridge))
            {
                method = StartMenuTriggerMethod.UiaDesktopBridgeToggle;
                return true;
            }
        }

        // Path 2: Direct taskbar root UIA (covers visible Win11/Win10 taskbars without a separate bridge match).
        if (TryTriggerStartViaUiaRoot(taskbarHwnd))
        {
            method = StartMenuTriggerMethod.UiaTaskbarToggle;
            return true;
        }

        // Path 3: Classic Win10 / legacy Explorer child "Start" window.
        var startChild = NativeMethods.FindWindowEx(taskbarHwnd, 0, "Start", null);
        if (startChild != 0)
        {
            if (TryTriggerStartViaUiaRoot(startChild))
            {
                method = StartMenuTriggerMethod.UiaTaskbarToggle;
                return true;
            }

            if (NativeMethods.IsWindowVisible(startChild) &&
                NativeMethods.PostMessage(startChild, NativeMethods.BM_CLICK, 0, 0))
            {
                method = StartMenuTriggerMethod.LegacyStartButtonClick;
                return true;
            }
        }

        return false;
    }

    private static bool TryTriggerStartViaUiaRoot(nint rootHwnd)
    {
        try
        {
            var root = AutomationElement.FromHandle(rootHwnd);
            if (root is null)
                return false;

            var startButton = FindStartButtonElement(root);
            return startButton is not null && TryTriggerStartAutomationElement(startButton);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemShellActionService] UIA StartButton lookup failed for 0x{rootHwnd:X}: {ex.Message}");
            return false;
        }
    }

    private static AutomationElement? FindStartButtonElement(AutomationElement root)
    {
        // 1. Primary locale-independent Win11 AutomationId ("StartButton")
        var byId = root.FindFirst(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "StartButton"));
        if (byId is not null)
            return byId;

        // 2. Check root itself (e.g. when root is the legacy Win10 Start button HWND)
        try
        {
            if (MatchesStartButtonIdentity(root.Current.AutomationId, root.Current.Name))
                return root;
        }
        catch
        {
            // Ignore transient UIA access failure
        }

        // 3. Fallback scan of Button descendants with exact localized Start names or Start AutomationId
        var buttons = root.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        foreach (AutomationElement button in buttons)
        {
            try
            {
                if (MatchesStartButtonIdentity(button.Current.AutomationId, button.Current.Name))
                    return button;
            }
            catch
            {
                // Ignore transient elements removed mid-walk
            }
        }

        return null;
    }

    private static bool MatchesStartButtonIdentity(string? automationId, string? name)
    {
        if (!string.IsNullOrWhiteSpace(automationId) &&
            (automationId.Equals("StartButton", StringComparison.OrdinalIgnoreCase) ||
             automationId.Equals("Start", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(name))
            return false;

        var trimmed = name.Trim();
        foreach (var localizedName in LocalizedStartButtonNames)
        {
            if (trimmed.Equals(localizedName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool TryTriggerStartAutomationElement(AutomationElement element)
    {
        // Win11 StartButton is a ToggleButton exposing TogglePattern (not InvokePattern).
        if (element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggleObj) &&
            toggleObj is TogglePattern toggle)
        {
            toggle.Toggle();
            return true;
        }

        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out var invokeObj) &&
            invokeObj is InvokePattern invoke)
        {
            invoke.Invoke();
            return true;
        }

        var childButton = element.FindFirst(
            TreeScope.Children,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        if (childButton is not null)
        {
            if (childButton.TryGetCurrentPattern(TogglePattern.Pattern, out var childToggleObj) &&
                childToggleObj is TogglePattern childToggle)
            {
                childToggle.Toggle();
                return true;
            }

            if (childButton.TryGetCurrentPattern(InvokePattern.Pattern, out var childInvokeObj) &&
                childInvokeObj is InvokePattern childInvoke)
            {
                childInvoke.Invoke();
                return true;
            }
        }

        var parent = TreeWalker.ControlViewWalker.GetParent(element);
        if (parent is not null)
        {
            if (parent.TryGetCurrentPattern(TogglePattern.Pattern, out var parentToggleObj) &&
                parentToggleObj is TogglePattern parentToggle)
            {
                parentToggle.Toggle();
                return true;
            }

            if (parent.TryGetCurrentPattern(InvokePattern.Pattern, out var parentInvokeObj) &&
                parentInvokeObj is InvokePattern parentInvoke)
            {
                parentInvoke.Invoke();
                return true;
            }
        }

        return false;
    }

    private static bool TrySendLWinFallback()
    {
        try
        {
            NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, 0, 0);
            NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemShellActionService] VK_LWIN fallback failed: {ex.Message}");
            return false;
        }
    }

    private static string? TryGetProcessFileName(uint pid)
    {
        var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == 0)
            return null;

        try
        {
            var sb = new StringBuilder(260);
            var len = (uint)sb.Capacity;
            if (!NativeMethods.QueryFullProcessImageName(handle, 0, sb, ref len) || len == 0)
                return null;

            return Path.GetFileName(sb.ToString(0, (int)len));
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

    /// <summary>
    /// Opens Windows' native Run dialog (the Win+R dialog) for the Start panel's Run button.
    /// </summary>
    public static void OpenRunDialog()
    {
        try
        {
            NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, 0, 0);
            NativeMethods.keybd_event(NativeMethods.VK_R, 0, 0, 0);
            NativeMethods.keybd_event(NativeMethods.VK_R, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
            NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemShellActionService] OpenRunDialog failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Returns true if any physical modifier key (Ctrl, Shift, Alt, Left/Right Win) is currently held.
    /// </summary>
    public static bool IsAnyDesktopSwitchModifierPressed() =>
        IsVirtualKeyDown(NativeMethods.VK_CONTROL) ||
        IsVirtualKeyDown(NativeMethods.VK_SHIFT) ||
        IsVirtualKeyDown(NativeMethods.VK_MENU) ||
        IsVirtualKeyDown(NativeMethods.VK_LWIN) ||
        IsVirtualKeyDown(NativeMethods.VK_RWIN);

    private static bool IsVirtualKeyDown(int vk) =>
        (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// Switches the Windows virtual desktop by atomically synthesizing Ctrl+Win+Left/Right via SendInput.
    /// Direction &lt; 0 = previous (left), otherwise next (right). Windows itself stops at the
    /// first/last desktop, so there is no wrap-around. Skips injection if any physical modifier key is held.
    /// </summary>
    public static bool SwitchVirtualDesktop(int direction)
    {
        if (IsAnyDesktopSwitchModifierPressed())
            return false;

        var arrowVk = (ushort)(direction < 0 ? NativeMethods.VK_LEFT : NativeMethods.VK_RIGHT);
        try
        {
            var inputs = new NativeMethods.INPUT[]
            {
                CreateKeyInput(NativeMethods.VK_LWIN, NativeMethods.KEYEVENTF_EXTENDEDKEY),
                CreateKeyInput(NativeMethods.VK_LCONTROL, 0),
                CreateKeyInput(arrowVk, NativeMethods.KEYEVENTF_EXTENDEDKEY),
                CreateKeyInput(arrowVk, NativeMethods.KEYEVENTF_EXTENDEDKEY | NativeMethods.KEYEVENTF_KEYUP),
                CreateKeyInput(NativeMethods.VK_LCONTROL, NativeMethods.KEYEVENTF_KEYUP),
                CreateKeyInput(NativeMethods.VK_LWIN, NativeMethods.KEYEVENTF_EXTENDEDKEY | NativeMethods.KEYEVENTF_KEYUP)
            };

            var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
            return sent == inputs.Length;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemShellActionService] SwitchVirtualDesktop failed: {ex.Message}");
            return false;
        }
    }

    private static NativeMethods.INPUT CreateKeyInput(ushort vk, uint flags) =>
        new()
        {
            type = NativeMethods.INPUT_KEYBOARD,
            u = new NativeMethods.INPUTUNION
            {
                ki = new NativeMethods.KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = 0
                }
            }
        };

    public static bool ToggleDesktop()
    {
        object? shellInstance = null;
        try
        {
            var shellType = ShellApplicationType.Value;
            if (shellType is not null)
            {
                shellInstance = Activator.CreateInstance(shellType);
                if (shellInstance is not null)
                {
                    shellType.InvokeMember(
                        "ToggleDesktop",
                        BindingFlags.InvokeMethod,
                        binder: null,
                        target: shellInstance,
                        args: null);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemShellActionService] Shell ToggleDesktop failed: {ex.Message}");
        }
        finally
        {
            if (shellInstance is not null && Marshal.IsComObject(shellInstance))
            {
                try { Marshal.ReleaseComObject(shellInstance); } catch { }
            }
        }

        // Fallback to Win+D shortcut if Shell COM automation is unavailable
        try
        {
            NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, 0, 0);
            NativeMethods.keybd_event(NativeMethods.VK_D, 0, 0, 0);
            NativeMethods.keybd_event(NativeMethods.VK_D, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
            NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool OpenRecycleBin()
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = "shell:RecycleBinFolder",
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "shell:RecycleBinFolder",
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemShellActionService] OpenRecycleBin failed: {ex.Message}");
                return false;
            }
        }
    }

    public static bool IsRecycleBinFull()
    {
        try
        {
            var info = new NativeMethods.SHQUERYRBINFO
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.SHQUERYRBINFO>()
            };
            var hr = NativeMethods.SHQueryRecycleBin(null, ref info);
            return hr == 0 && info.i64NumItems > 0;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemShellActionService] SHQueryRecycleBin failed: {ex.Message}");
            return false;
        }
    }

    public static bool OpenAvailableNetworks() => LaunchShellUri("ms-availablenetworks:");

    public static bool OpenBluetoothSettings() => LaunchShellUri("ms-settings:bluetooth");

    public static bool OpenVolumeMixer() => LaunchShellUri("ms-settings:apps-volume");

    /// <summary>Opens the Windows Settings app (ms-settings:) — used by the Start panel settings button.</summary>
    public static bool OpenSystemSettings() => LaunchShellUri("ms-settings:");

    /// <summary>
    /// Synchronously hides a popup/menu window at the Win32 level. Used right before exiting so
    /// a WPF ContextMenu popup disappears immediately even if the UI thread is about to block.
    /// </summary>
    public static void HideWindowImmediately(nint hwnd)
    {
        if (hwnd == 0)
            return;
        try
        {
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
            NativeMethods.SetWindowPos(
                hwnd,
                0,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE |
                NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOZORDER |
                NativeMethods.SWP_NOACTIVATE |
                NativeMethods.SWP_HIDEWINDOW);
        }
        catch
        {
            // Best-effort hide
        }
    }

    private static bool LaunchShellUri(string uri)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemShellActionService] Failed to launch '{uri}': {ex.Message}");
            return false;
        }
    }
}

/// <summary>
/// Short-lived WinEventHook listener for <c>EVENT_SYSTEM_FOREGROUND</c> used exclusively while
/// monitoring a Start Menu invocation in hidden-taskbar mode. Immediately unhooks on stop/dispose
/// so zero background hooks persist once Start Menu closes.
/// </summary>
public sealed class StartMenuForegroundWatcher : IDisposable
{
    private readonly object _lock = new();
    private nint _foregroundHook;
    private NativeMethods.WinEventDelegate? _delegate;
    private Action? _onForegroundChanged;
    private bool _disposed;

    public void Start(Action onForegroundChanged)
    {
        ArgumentNullException.ThrowIfNull(onForegroundChanged);

        lock (_lock)
        {
            if (_disposed)
                return;

            StopLocked();

            _onForegroundChanged = onForegroundChanged;
            _delegate = OnWinEvent;
            _foregroundHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                0,
                _delegate,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            StopLocked();
        }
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
        if (_disposed || eventType != NativeMethods.EVENT_SYSTEM_FOREGROUND || idObject != 0 || idChild != 0)
            return;

        _onForegroundChanged?.Invoke();
    }

    private void StopLocked()
    {
        if (_foregroundHook != 0)
        {
            NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = 0;
        }

        _delegate = null;
        _onForegroundChanged = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
                return;

            _disposed = true;
            StopLocked();
        }
    }
}
