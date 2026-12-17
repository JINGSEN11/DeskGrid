namespace DeskGrid.Core.Services;

public readonly record struct NativeContextMenuCandidate(
    nint Hwnd,
    string ClassName,
    uint ProcessId,
    PhysicalRect BoundsPx,
    bool IsVisible,
    bool IsPopupStyle,
    bool HasCaptionOrThickFrame,
    bool IsAppWindowStyle);

public readonly record struct NativeContextMenuRelocationDecision(
    bool ShouldMove,
    int TargetX,
    int TargetY,
    double DistanceFromCursorPx,
    bool IsOnTargetMonitor);

public enum SetWindowPosRelocationStatus
{
    Succeeded,
    BlockedByUipi,
    FailedOther
}

/// <summary>
/// Pure candidate filter and single-shot relocation calculator for native tray context menus
/// triggered via hidden-bridge UIA (<c>SetFocus + VK_APPS</c>).
/// Ensures menus that fly off to a screen corner or another monitor are pulled back cleanly
/// beside the user's original click coordinate while strictly staying inside the target
/// monitor's working area and never interfering with normal windows or already-nearby menus.
/// </summary>
public static class NativeContextMenuRelocationCalculator
{
    public const string StandardWin32MenuClass = "#32768";
    public const int Win32ErrorAccessDenied = 5;
    public const double DefaultMaxKeepDistancePx = 220.0;
    public const int DefaultCursorOffsetPx = 4;
    public const int DefaultEdgeMarginPx = 6;

    public const int MinStandardMenuWidthPx = 40;
    public const int MaxStandardMenuWidthPx = 800;
    public const int MinStandardMenuHeightPx = 24;
    public const int MaxStandardMenuHeightPx = 1200;

    public const int MinFallbackPopupWidthPx = 80;
    public const int MaxFallbackPopupWidthPx = 600;
    public const int MinFallbackPopupHeightPx = 40;
    public const int MaxFallbackPopupHeightPx = 900;

    private static readonly HashSet<string> ExcludedNonMenuClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "TopLevelWindowForOverflowXamlIsland",
        "NotifyIconOverflowWindow",
        "Progman",
        "WorkerW",
        "tooltips_class32",
        "SysShadow",
        "IME",
        "MSCTFIME UI",
        "GDI+ Hook Window Class"
    };

    private static readonly HashSet<string> ExcludedShellForegroundClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "TopLevelWindowForOverflowXamlIsland",
        "NotifyIconOverflowWindow",
        "Progman",
        "WorkerW",
        "Shell_InputSwitchTopLevelWindow",
        "Shell_InputSwitchDismissOverlayWindow",
        "TaskListThumbnailWnd",
        "Shell_LightDismissOverlay",
        "IME",
        "MSCTFIME UI"
    };

    /// <summary>
    /// Returns true when the clicked tray item belongs to DeskGrid itself and should open
    /// DeskGrid's own tray context menu directly at the click coordinate instead of routing
    /// through UIA <c>SetFocus + VK_APPS</c>.
    /// </summary>
    public static bool ShouldUseOwnProcessDirectMenu(int? matchedProcessId, uint ownProcessId)
    {
        return matchedProcessId.HasValue &&
               matchedProcessId.Value > 0 &&
               (uint)matchedProcessId.Value == ownProcessId;
    }

    /// <summary>
    /// Determines whether a foreground window observed after dispatching <c>VK_APPS</c> belongs
    /// to an external application whose PID should be dynamically adopted into the candidate
    /// target PID set (enabling relocation of custom non-<c>#32768</c> tray menus whose static
    /// tooltip could not be matched to a PID beforehand).
    /// </summary>
    public static bool ShouldAdoptForegroundProcessId(
        nint previousForegroundHwnd,
        nint currentForegroundHwnd,
        uint currentForegroundPid,
        string? currentForegroundClassName,
        uint ownProcessId)
    {
        if (currentForegroundHwnd == 0 || currentForegroundHwnd == previousForegroundHwnd)
            return false;

        if (currentForegroundPid <= 4 || currentForegroundPid == ownProcessId)
            return false;

        if (!string.IsNullOrWhiteSpace(currentForegroundClassName) &&
            ExcludedShellForegroundClasses.Contains(currentForegroundClassName))
        {
            return false;
        }

        return true;
    }

    public static SetWindowPosRelocationStatus ClassifySetWindowPosResult(bool ok, int lastWin32Error)
    {
        if (ok)
            return SetWindowPosRelocationStatus.Succeeded;

        return lastWin32Error == Win32ErrorAccessDenied
            ? SetWindowPosRelocationStatus.BlockedByUipi
            : SetWindowPosRelocationStatus.FailedOther;
    }

    /// <summary>
    /// Executes a single-shot <c>SetWindowPos</c> relocation without retries and classifies
    /// UIPI <c>ERROR_ACCESS_DENIED (5)</c> cleanly so elevated/SYSTEM menus terminate safely.
    /// </summary>
    public static SetWindowPosRelocationStatus TryRelocateSingleShot(
        nint hwnd,
        int targetX,
        int targetY,
        Func<nint, int, int, (bool Ok, int LastWin32Error)> setWindowPosInvoker)
    {
        ArgumentNullException.ThrowIfNull(setWindowPosInvoker);
        if (hwnd == 0)
            return SetWindowPosRelocationStatus.FailedOther;

        var (ok, lastWin32Error) = setWindowPosInvoker(hwnd, targetX, targetY);
        return ClassifySetWindowPosResult(ok, lastWin32Error);
    }

    /// <summary>
    /// Selects the safest newly appeared native context menu candidate:
    /// Priority 1: Standard Win32 menu (<c>#32768</c>) with valid menu dimensions.
    /// Priority 2 (conservative fallback): Visible top-level <c>WS_POPUP</c> belonging to the
    /// known target application PID, excluding standard app windows, fullscreen windows,
    /// DeskGrid itself, and Windows shell/taskbar windows.
    /// </summary>
    public static NativeContextMenuCandidate? SelectBestCandidate(
        IReadOnlyList<NativeContextMenuCandidate> newCandidates,
        IReadOnlySet<uint>? targetProcessIds,
        uint ownProcessId,
        PhysicalRect targetMonitorBoundsPx = default)
    {
        if (newCandidates is null || newCandidates.Count == 0)
            return null;

        NativeContextMenuCandidate? bestStandardMenu = null;
        NativeContextMenuCandidate? bestStandardMenuMatchingPid = null;
        NativeContextMenuCandidate? bestFallbackPopup = null;

        foreach (var candidate in newCandidates)
        {
            if (candidate.Hwnd == 0 || !candidate.IsVisible || candidate.ProcessId == 0 || candidate.ProcessId == ownProcessId)
                continue;

            if (IsStandardWin32MenuCandidate(candidate))
            {
                if (targetProcessIds is { Count: > 0 } && targetProcessIds.Contains(candidate.ProcessId))
                {
                    bestStandardMenuMatchingPid ??= candidate;
                }
                else
                {
                    bestStandardMenu ??= candidate;
                }
                continue;
            }

            if (bestFallbackPopup is null &&
                targetProcessIds is { Count: > 0 } &&
                targetProcessIds.Contains(candidate.ProcessId) &&
                IsConservativeFallbackPopupCandidate(candidate, targetMonitorBoundsPx))
            {
                bestFallbackPopup = candidate;
            }
        }

        return bestStandardMenuMatchingPid ?? bestStandardMenu ?? bestFallbackPopup;
    }

    public static bool IsStandardWin32MenuCandidate(NativeContextMenuCandidate candidate)
    {
        if (candidate.Hwnd == 0 || !candidate.IsVisible)
            return false;

        if (!string.Equals(candidate.ClassName, StandardWin32MenuClass, StringComparison.OrdinalIgnoreCase))
            return false;

        var w = candidate.BoundsPx.Width;
        var h = candidate.BoundsPx.Height;
        return w >= MinStandardMenuWidthPx && w <= MaxStandardMenuWidthPx &&
               h >= MinStandardMenuHeightPx && h <= MaxStandardMenuHeightPx;
    }

    public static bool IsConservativeFallbackPopupCandidate(
        NativeContextMenuCandidate candidate,
        PhysicalRect targetMonitorBoundsPx = default)
    {
        if (candidate.Hwnd == 0 || !candidate.IsVisible)
            return false;

        if (!candidate.IsPopupStyle || candidate.HasCaptionOrThickFrame || candidate.IsAppWindowStyle)
            return false;

        if (!string.IsNullOrEmpty(candidate.ClassName) && ExcludedNonMenuClasses.Contains(candidate.ClassName))
            return false;

        var w = candidate.BoundsPx.Width;
        var h = candidate.BoundsPx.Height;
        if (w < MinFallbackPopupWidthPx || w > MaxFallbackPopupWidthPx ||
            h < MinFallbackPopupHeightPx || h > MaxFallbackPopupHeightPx)
        {
            return false;
        }

        // Guard against fullscreen / near-fullscreen borderless popups on compact screens
        if (!targetMonitorBoundsPx.IsEmpty)
        {
            if (w >= targetMonitorBoundsPx.Width * 0.85 || h >= targetMonitorBoundsPx.Height * 0.85)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Decides whether a captured native context menu has flown off-target and computes
    /// its single-shot target top-left coordinate strictly clamped within <paramref name="targetWorkAreaPx"/>.
    /// </summary>
    public static NativeContextMenuRelocationDecision EvaluateRelocation(
        PhysicalRect menuRectPx,
        int originX,
        int originY,
        PhysicalRect targetWorkAreaPx,
        double maxKeepDistancePx = DefaultMaxKeepDistancePx,
        int cursorOffsetPx = DefaultCursorOffsetPx,
        int edgeMarginPx = DefaultEdgeMarginPx)
    {
        if (menuRectPx.IsEmpty || targetWorkAreaPx.IsEmpty)
            return new NativeContextMenuRelocationDecision(false, menuRectPx.Left, menuRectPx.Top, 0.0, true);

        var clampedCursorX = Math.Clamp(originX, menuRectPx.Left, Math.Max(menuRectPx.Left, menuRectPx.Right - 1));
        var clampedCursorY = Math.Clamp(originY, menuRectPx.Top, Math.Max(menuRectPx.Top, menuRectPx.Bottom - 1));
        double dx = originX - clampedCursorX;
        double dy = originY - clampedCursorY;
        var distancePx = Math.Sqrt(dx * dx + dy * dy);

        var centerX = menuRectPx.Left + menuRectPx.Width / 2;
        var centerY = menuRectPx.Top + menuRectPx.Height / 2;
        var isOnTargetMonitor = targetWorkAreaPx.Contains(centerX, centerY);

        var safeKeepDistance = Math.Max(0.0, maxKeepDistancePx);
        if (isOnTargetMonitor && distancePx <= safeKeepDistance)
        {
            return new NativeContextMenuRelocationDecision(
                ShouldMove: false,
                TargetX: menuRectPx.Left,
                TargetY: menuRectPx.Top,
                DistanceFromCursorPx: distancePx,
                IsOnTargetMonitor: true);
        }

        var (targetX, targetY) = ComputeClampedMenuPosition(
            menuRectPx.Width,
            menuRectPx.Height,
            originX,
            originY,
            targetWorkAreaPx,
            cursorOffsetPx,
            edgeMarginPx);

        return new NativeContextMenuRelocationDecision(
            ShouldMove: true,
            TargetX: targetX,
            TargetY: targetY,
            DistanceFromCursorPx: distancePx,
            IsOnTargetMonitor: isOnTargetMonitor);
    }

    /// <summary>
    /// Computes a menu's top-left physical coordinate beside <paramref name="originX"/>,
    /// <paramref name="originY"/>, automatically flipping left/up and clamping strictly inside
    /// <paramref name="targetWorkAreaPx"/>.
    /// </summary>
    public static (int TargetX, int TargetY) ComputeClampedMenuPosition(
        int menuWidthPx,
        int menuHeightPx,
        int originX,
        int originY,
        PhysicalRect targetWorkAreaPx,
        int cursorOffsetPx = DefaultCursorOffsetPx,
        int edgeMarginPx = DefaultEdgeMarginPx)
    {
        if (targetWorkAreaPx.IsEmpty)
            return (originX, originY);

        var safeOffset = Math.Max(0, cursorOffsetPx);
        var safeMargin = Math.Max(0, edgeMarginPx);
        var menuW = Math.Max(0, menuWidthPx);
        var menuH = Math.Max(0, menuHeightPx);

        var minX = targetWorkAreaPx.Left + safeMargin;
        var maxX = Math.Max(minX, targetWorkAreaPx.Right - safeMargin - menuW);
        var minY = targetWorkAreaPx.Top + safeMargin;
        var maxY = Math.Max(minY, targetWorkAreaPx.Bottom - safeMargin - menuH);

        // Prefer opening slightly down-right of the cursor; automatically flip left / up
        // when the menu would overflow the right or bottom edge of the target monitor.
        var desiredX = originX + safeOffset;
        if (desiredX + menuW > targetWorkAreaPx.Right - safeMargin)
            desiredX = originX - safeOffset - menuW;

        var desiredY = originY + safeOffset;
        if (desiredY + menuH > targetWorkAreaPx.Bottom - safeMargin)
            desiredY = originY - safeOffset - menuH;

        var targetX = Math.Clamp(desiredX, minX, maxX);
        var targetY = Math.Clamp(desiredY, minY, maxY);
        return (targetX, targetY);
    }
}
