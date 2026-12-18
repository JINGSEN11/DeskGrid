using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public readonly record struct PhysicalRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
    public bool IsEmpty => Right <= Left || Bottom <= Top;

    public bool Contains(int x, int y) =>
        x >= Left && x < Right && y >= Top && y < Bottom;

    public bool IntersectsWith(PhysicalRect other) =>
        !IsEmpty &&
        !other.IsEmpty &&
        Left < other.Right &&
        Right > other.Left &&
        Top < other.Bottom &&
        Bottom > other.Top;

    public PhysicalRect Intersect(PhysicalRect other)
    {
        if (IsEmpty || other.IsEmpty)
            return default;

        var left = Math.Max(Left, other.Left);
        var top = Math.Max(Top, other.Top);
        var right = Math.Min(Right, other.Right);
        var bottom = Math.Min(Bottom, other.Bottom);
        return right > left && bottom > top
            ? new PhysicalRect(left, top, right, bottom)
            : default;
    }

    public PhysicalRect Expand(int marginPx)
    {
        if (IsEmpty)
            return default;

        var safeMargin = Math.Max(0, marginPx);
        return new PhysicalRect(
            Left - safeMargin,
            Top - safeMargin,
            Right + safeMargin,
            Bottom + safeMargin);
    }
}

public sealed record DisplayMonitorInfo(
    string DeviceName,
    nint Handle,
    bool IsPrimary,
    PhysicalRect BoundsPx,
    PhysicalRect WorkingAreaPx,
    double DpiScaleX,
    double DpiScaleY)
{
    public double SafeDpiScaleX => double.IsFinite(DpiScaleX) && DpiScaleX > 0.1 ? DpiScaleX : 1.0;
    public double SafeDpiScaleY => double.IsFinite(DpiScaleY) && DpiScaleY > 0.1 ? DpiScaleY : 1.0;
}

public readonly record struct DockWindowPlacement(
    int PhysicalLeft,
    int PhysicalTop,
    int PhysicalWidth,
    int PhysicalHeight,
    double DipLeft,
    double DipTop);

/// <summary>
/// Re-entrancy guard and minimum-delta position filter preventing cross-monitor DPI / layout
/// ping-pong loops when positioning primary or secondary DockWindow instances.
/// </summary>
public sealed class DockPositionGuard
{
    public const double DefaultDipThreshold = 0.5;
    public const int DefaultPhysicalThresholdPx = 1;

    private bool _isUpdatingPosition;

    public bool IsUpdatingPosition => _isUpdatingPosition;

    public bool TryExecute(Action updateAction)
    {
        ArgumentNullException.ThrowIfNull(updateAction);
        if (_isUpdatingPosition)
            return false;

        _isUpdatingPosition = true;
        try
        {
            updateAction();
            return true;
        }
        finally
        {
            _isUpdatingPosition = false;
        }
    }

    public static bool ShouldUpdateDipPosition(
        double currentLeft,
        double currentTop,
        double targetLeft,
        double targetTop,
        double threshold = DefaultDipThreshold)
    {
        if (!double.IsFinite(targetLeft) || !double.IsFinite(targetTop))
            return false;

        if (!double.IsFinite(currentLeft) || !double.IsFinite(currentTop))
            return true;

        return Math.Abs(currentLeft - targetLeft) >= threshold ||
               Math.Abs(currentTop - targetTop) >= threshold;
    }

    public static bool ShouldUpdatePhysicalPosition(
        PhysicalRect? currentRect,
        int targetLeft,
        int targetTop,
        int thresholdPx = DefaultPhysicalThresholdPx)
    {
        if (!currentRect.HasValue)
            return true;

        var safeThreshold = Math.Max(0, thresholdPx);
        return Math.Abs(currentRect.Value.Left - targetLeft) > safeThreshold ||
               Math.Abs(currentRect.Value.Top - targetTop) > safeThreshold;
    }
}

/// <summary>
/// Pure filter deciding whether a window handle must be excluded from Dock running-window tracking.
/// Guarantees all own-process windows (primary Dock, secondary Docks, boxes, popups) are 100% filtered.
/// </summary>
public static class WindowExclusionFilter
{
    public static bool ShouldExcludeWindow(
        nint hwnd,
        uint windowProcessId,
        uint ownProcessId,
        IReadOnlySet<nint>? excludedHandles = null,
        uint rootAncestorProcessId = 0,
        uint ownerProcessId = 0)
    {
        if (hwnd == 0)
            return true;

        if (windowProcessId == 0 || windowProcessId == ownProcessId)
            return true;

        if (rootAncestorProcessId != 0 && rootAncestorProcessId == ownProcessId)
            return true;

        if (ownerProcessId != 0 && ownerProcessId == ownProcessId)
            return true;

        if (excludedHandles is not null && excludedHandles.Contains(hwnd))
            return true;

        return false;
    }
}

public readonly record struct WindowTrackabilitySnapshot(
    bool IsVisible,
    bool IsIconic,
    bool IsToolWindow,
    bool IsAppWindow,
    bool IsNoActivate,
    bool HasStandardWindowChrome,
    bool HasOwner,
    bool IsOwnerVisible,
    int DwmCloaked,
    bool IsOnCurrentVirtualDesktop,
    string Title,
    string ClassName,
    string? FallbackProcessName = null);

/// <summary>
/// Pure policy determining whether an external top-level window should appear in the Dock.
/// Preserves minimized taskbar windows (including DWM-cloaked minimized UWP/modern apps on the
/// current virtual desktop, hidden-owner minimized main windows, and untitled minimized app windows)
/// while strictly excluding tray-hidden (SW_HIDE / !WS_VISIBLE), other-virtual-desktop,
/// suspended background UWP, and tool/overlay windows.
/// </summary>
public static class WindowTrackabilityFilter
{
    public static bool IsTrackable(WindowTrackabilitySnapshot s)
    {
        // Strictly excludes windows hidden to system tray (SW_HIDE clears WS_VISIBLE).
        if (!s.IsVisible)
            return false;

        if (s.IsToolWindow)
            return false;

        if (s.IsNoActivate && !s.IsAppWindow)
            return false;

        if (IsExcludedShellClass(s.ClassName))
            return false;

        if (s.HasOwner && !s.IsAppWindow)
        {
            // Owned dialogs of a visible parent window should not duplicate the parent on the Dock.
            if (s.IsOwnerVisible)
                return false;

            // Unminimized hidden-owner windows are typically intentional taskbar-hidden widgets/overlays.
            // Minimized hidden-owner windows (e.g. Delphi/WinForms/Qt main forms) must remain reachable.
            if (!s.IsIconic || !s.HasStandardWindowChrome)
                return false;
        }

        if (!s.IsOnCurrentVirtualDesktop)
            return false;

        if (s.DwmCloaked != 0 && !s.IsIconic)
            return false;

        if (!string.IsNullOrWhiteSpace(s.Title))
            return true;

        // Never track untitled UWP host frames (background/placeholder ApplicationFrameWindow).
        if (string.Equals(s.ClassName, "ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase))
            return false;

        return (s.IsIconic || s.IsAppWindow) &&
               (s.IsAppWindow || s.HasStandardWindowChrome) &&
               !string.IsNullOrWhiteSpace(s.FallbackProcessName);
    }

    private static bool IsExcludedShellClass(string? className)
    {
        if (string.IsNullOrEmpty(className))
            return false;

        return className.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase);
    }
}

public static class DockPositionCalculator
{
    /// <summary>
    /// Computes both exact physical pixel placement (for PerMonitorV2 SetWindowPos)
    /// and DPI-converted DIP placement anchored strictly to the target monitor's own bounds/working area
    /// along any of the 4 screen edges, applying clamped pixel fine-tuning offsets while preventing
    /// the Dock from ever being pushed off-screen.
    /// </summary>
    public static DockWindowPlacement CalculatePlacement(
        DisplayMonitorInfo monitor,
        double windowDipWidth,
        double windowDipHeight,
        bool autoHideSystemTaskbar,
        DockEdge dockEdge = DockEdge.Bottom,
        int offsetX = 0,
        int offsetY = 0)
    {
        var dpiX = monitor.SafeDpiScaleX;
        var dpiY = monitor.SafeDpiScaleY;

        var safeDipW = double.IsFinite(windowDipWidth) && windowDipWidth > 0 ? windowDipWidth : 0.0;
        var safeDipH = double.IsFinite(windowDipHeight) && windowDipHeight > 0 ? windowDipHeight : 0.0;

        var physW = (int)Math.Round(safeDipW * dpiX);
        var physH = (int)Math.Round(safeDipH * dpiY);

        var anchorRect = autoHideSystemTaskbar ? monitor.BoundsPx : monitor.WorkingAreaPx;
        if (anchorRect.Width <= 0 || anchorRect.Height <= 0)
            anchorRect = monitor.BoundsPx;

        var clampedOffsetX = Math.Clamp(offsetX, DockConfig.MinDockOffset, DockConfig.MaxDockOffset);
        var clampedOffsetY = Math.Clamp(offsetY, DockConfig.MinDockOffset, DockConfig.MaxDockOffset);
        var offsetPxX = (int)Math.Round(clampedOffsetX * dpiX);
        var offsetPxY = (int)Math.Round(clampedOffsetY * dpiY);

        int baseLeft;
        int baseTop;
        switch (dockEdge)
        {
            case DockEdge.Top:
                baseLeft = anchorRect.Left + (int)Math.Round((anchorRect.Width - physW) / 2.0);
                baseTop = autoHideSystemTaskbar ? monitor.BoundsPx.Top : anchorRect.Top;
                break;

            case DockEdge.Left:
                baseLeft = autoHideSystemTaskbar ? monitor.BoundsPx.Left : anchorRect.Left;
                baseTop = anchorRect.Top + (int)Math.Round((anchorRect.Height - physH) / 2.0);
                break;

            case DockEdge.Right:
                baseLeft = (autoHideSystemTaskbar ? monitor.BoundsPx.Right : anchorRect.Right) - physW;
                baseTop = anchorRect.Top + (int)Math.Round((anchorRect.Height - physH) / 2.0);
                break;

            case DockEdge.Bottom:
            default:
                baseLeft = anchorRect.Left + (int)Math.Round((anchorRect.Width - physW) / 2.0);
                baseTop = (autoHideSystemTaskbar ? monitor.BoundsPx.Bottom : anchorRect.Bottom) - physH;
                break;
        }

        var maxLeft = Math.Max(anchorRect.Left, anchorRect.Right - physW);
        var maxTop = Math.Max(anchorRect.Top, anchorRect.Bottom - physH);
        var physLeft = Math.Clamp(baseLeft + offsetPxX, anchorRect.Left, maxLeft);
        var physTop = Math.Clamp(baseTop + offsetPxY, anchorRect.Top, maxTop);

        return new DockWindowPlacement(
            PhysicalLeft: physLeft,
            PhysicalTop: physTop,
            PhysicalWidth: physW,
            PhysicalHeight: physH,
            DipLeft: Math.Round(physLeft / dpiX, 2),
            DipTop: Math.Round(physTop / dpiY, 2));
    }

    /// <summary>
    /// Computes the visible Dock pill rectangle in physical screen pixels by insetting
    /// the transparent root magnification/shadow buffer margins from the Dock window placement.
    /// </summary>
    public static PhysicalRect CalculateDockPillBounds(
        DisplayMonitorInfo monitor,
        DockLayoutMetrics metrics,
        double windowDipWidth,
        double windowDipHeight,
        bool autoHideSystemTaskbar,
        DockEdge dockEdge = DockEdge.Bottom,
        int offsetX = 0,
        int offsetY = 0)
    {
        var placement = CalculatePlacement(
            monitor,
            windowDipWidth,
            windowDipHeight,
            autoHideSystemTaskbar,
            dockEdge,
            offsetX,
            offsetY);

        var dpiX = monitor.SafeDpiScaleX;
        var dpiY = monitor.SafeDpiScaleY;
        var buffers = metrics.GetRootBufferMargins(dockEdge);

        var leftInset = (int)Math.Round(buffers.Left * dpiX);
        var topInset = (int)Math.Round(buffers.Top * dpiY);
        var rightInset = (int)Math.Round(buffers.Right * dpiX);
        var bottomInset = (int)Math.Round(buffers.Bottom * dpiY);

        var winLeft = placement.PhysicalLeft;
        var winTop = placement.PhysicalTop;
        var winRight = placement.PhysicalLeft + placement.PhysicalWidth;
        var winBottom = placement.PhysicalTop + placement.PhysicalHeight;

        var pillLeft = winLeft + leftInset;
        var pillTop = winTop + topInset;
        var pillRight = winRight - rightInset;
        var pillBottom = winBottom - bottomInset;

        if (pillRight <= pillLeft || pillBottom <= pillTop)
            return new PhysicalRect(winLeft, winTop, winRight, winBottom);

        return new PhysicalRect(pillLeft, pillTop, pillRight, pillBottom);
    }

    /// <summary>
    /// Backwards-compatible bottom-edge placement helper delegating to <see cref="CalculatePlacement"/>.
    /// </summary>
    public static DockWindowPlacement CalculateBottomPlacement(
        DisplayMonitorInfo monitor,
        double windowDipWidth,
        double windowDipHeight,
        bool autoHideSystemTaskbar) =>
        CalculatePlacement(
            monitor,
            windowDipWidth,
            windowDipHeight,
            autoHideSystemTaskbar,
            DockEdge.Bottom,
            offsetX: 0,
            offsetY: 0);

    /// <summary>
    /// Computes physical pixel placement (for PerMonitorV2 MoveWindowPhysical) and DIP fallback coordinates
    /// for StartPanelWindow anchored to the Dock across all four screen edges and mixed-DPI multi-monitor layouts.
    /// Reuses <see cref="ClampPopupForDockEdge"/> so no hardcoded dock clearance is needed.
    /// </summary>
    public static DockWindowPlacement CalculateStartPanelPlacement(
        DisplayMonitorInfo monitor,
        DockEdge dockEdge,
        double panelDipWidth,
        double panelDipHeight,
        PhysicalRect? anchorRectPx = null,
        double edgeMarginDip = 8.0,
        double dockGapDip = 10.0)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        var scaleX = monitor.SafeDpiScaleX;
        var scaleY = monitor.SafeDpiScaleY;

        var safeDipW = double.IsFinite(panelDipWidth) && panelDipWidth > 0 ? panelDipWidth : 600.0;
        var safeDipH = double.IsFinite(panelDipHeight) && panelDipHeight > 0 ? panelDipHeight : 500.0;
        var safeMarginDip = double.IsFinite(edgeMarginDip) && edgeMarginDip >= 0 ? edgeMarginDip : 8.0;
        var safeGapDip = double.IsFinite(dockGapDip) && dockGapDip >= 0 ? dockGapDip : 10.0;

        var popupPhysW = Math.Max(1, (int)Math.Round(safeDipW * scaleX));
        var popupPhysH = Math.Max(1, (int)Math.Round(safeDipH * scaleY));

        var isVerticalEdge = DockMagnificationCalculator.IsVerticalEdge(dockEdge);
        var marginPx = (int)Math.Round(safeMarginDip * Math.Max(scaleX, scaleY));
        var gapPx = (int)Math.Round(safeGapDip * (isVerticalEdge ? scaleX : scaleY));

        var work = monitor.WorkingAreaPx.Width > 0 && monitor.WorkingAreaPx.Height > 0
            ? monitor.WorkingAreaPx
            : monitor.BoundsPx;

        // Use the live Dock pill / Start button physical bounds when valid and on the target monitor;
        // otherwise synthesize a zero-thickness anchor along the target monitor's active edge so
        // ClampPopupForDockEdge still handles all four edges without any hardcoded dock clearance.
        PhysicalRect effectiveAnchor;
        if (anchorRectPx is { IsEmpty: false } liveAnchor &&
            (monitor.BoundsPx.IsEmpty || liveAnchor.IntersectsWith(monitor.BoundsPx)))
        {
            effectiveAnchor = liveAnchor;
        }
        else
        {
            effectiveAnchor = dockEdge switch
            {
                DockEdge.Top => new PhysicalRect(work.Left, work.Top, work.Right, work.Top),
                DockEdge.Left => new PhysicalRect(work.Left, work.Top, work.Left, work.Bottom),
                DockEdge.Right => new PhysicalRect(work.Right, work.Top, work.Right, work.Bottom),
                _ => new PhysicalRect(work.Left, work.Bottom, work.Right, work.Bottom)
            };
        }

        var (physLeft, physTop) = ClampPopupForDockEdge(
            monitor,
            effectiveAnchor,
            dockEdge,
            popupPhysW,
            popupPhysH,
            marginPx: marginPx,
            gapPx: gapPx);

        return new DockWindowPlacement(
            PhysicalLeft: physLeft,
            PhysicalTop: physTop,
            PhysicalWidth: popupPhysW,
            PhysicalHeight: popupPhysH,
            DipLeft: Math.Round(physLeft / scaleX, 2),
            DipTop: Math.Round(physTop / scaleY, 2));
    }

    /// <summary>
    /// Clamps a popup position (in physical pixels) within the target monitor's working area,
    /// opening inward away from the Dock's active screen edge (Bottom -> above, Top -> below, Left -> right, Right -> left).
    /// </summary>
    public static (int PhysicalLeft, int PhysicalTop) ClampPopupForDockEdge(
        DisplayMonitorInfo monitor,
        PhysicalRect anchorRectPx,
        DockEdge edge,
        int popupWidthPx,
        int popupHeightPx,
        int marginPx = 8,
        int gapPx = 10)
    {
        var work = monitor.WorkingAreaPx.Width > 0 && monitor.WorkingAreaPx.Height > 0
            ? monitor.WorkingAreaPx
            : monitor.BoundsPx;

        var minLeft = work.Left + marginPx;
        var maxLeft = Math.Max(minLeft, work.Right - popupWidthPx - marginPx);
        var minTop = work.Top + marginPx;
        var maxTop = Math.Max(minTop, work.Bottom - popupHeightPx - marginPx);

        var anchorCenterX = (anchorRectPx.Left + anchorRectPx.Right) / 2;
        var anchorCenterY = (anchorRectPx.Top + anchorRectPx.Bottom) / 2;

        int desiredLeft;
        int desiredTop;
        switch (edge)
        {
            case DockEdge.Top:
                desiredLeft = anchorCenterX - popupWidthPx / 2;
                desiredTop = anchorRectPx.Bottom + gapPx;
                break;

            case DockEdge.Left:
                desiredLeft = anchorRectPx.Right + gapPx;
                desiredTop = anchorCenterY - popupHeightPx / 2;
                break;

            case DockEdge.Right:
                desiredLeft = anchorRectPx.Left - popupWidthPx - gapPx;
                desiredTop = anchorCenterY - popupHeightPx / 2;
                break;

            case DockEdge.Bottom:
            default:
                desiredLeft = anchorCenterX - popupWidthPx / 2;
                desiredTop = anchorRectPx.Top - popupHeightPx - gapPx;
                break;
        }

        return (
            Math.Clamp(desiredLeft, minLeft, maxLeft),
            Math.Clamp(desiredTop, minTop, maxTop));
    }

    /// <summary>
    /// Clamps a popup position (in physical pixels) above an anchor within the target monitor's working area.
    /// </summary>
    public static (int PhysicalLeft, int PhysicalTop) ClampPopupAboveAnchor(
        DisplayMonitorInfo monitor,
        int anchorCenterX,
        int anchorTopY,
        int popupWidthPx,
        int popupHeightPx,
        int marginPx = 8,
        int verticalGapPx = 10)
    {
        var work = monitor.WorkingAreaPx.Width > 0 ? monitor.WorkingAreaPx : monitor.BoundsPx;
        var minLeft = work.Left + marginPx;
        var maxLeft = Math.Max(minLeft, work.Right - popupWidthPx - marginPx);
        var desiredLeft = anchorCenterX - popupWidthPx / 2;
        var left = Math.Clamp(desiredLeft, minLeft, maxLeft);

        var minTop = work.Top + marginPx;
        var desiredTop = anchorTopY - popupHeightPx - verticalGapPx;
        var top = Math.Max(minTop, desiredTop);
        return (left, top);
    }

    /// <summary>
    /// Selects the monitor containing the cursor (or nearest monitor if outside virtual bounds).
    /// </summary>
    public static DisplayMonitorInfo? FindMonitorForPoint(
        IReadOnlyList<DisplayMonitorInfo> monitors,
        int cursorX,
        int cursorY)
    {
        if (monitors.Count == 0)
            return null;

        foreach (var m in monitors)
        {
            if (m.BoundsPx.Contains(cursorX, cursorY))
                return m;
        }

        // Fallback to nearest monitor by squared distance to its bounding rectangle
        DisplayMonitorInfo? nearest = null;
        var bestDistSq = long.MaxValue;
        foreach (var m in monitors)
        {
            var clampedX = Math.Clamp(cursorX, m.BoundsPx.Left, Math.Max(m.BoundsPx.Left, m.BoundsPx.Right - 1));
            var clampedY = Math.Clamp(cursorY, m.BoundsPx.Top, Math.Max(m.BoundsPx.Top, m.BoundsPx.Bottom - 1));
            long dx = cursorX - clampedX;
            long dy = cursorY - clampedY;
            var distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                nearest = m;
            }
        }

        return nearest ?? monitors[0];
    }

    /// <summary>
    /// Returns true if the cursor physical coordinates lie within the monitor's specified edge hotzone (<= edgeTolerancePx).
    /// </summary>
    public static bool IsPointAtMonitorEdge(
        DisplayMonitorInfo monitor,
        int cursorX,
        int cursorY,
        DockEdge edge,
        int edgeTolerancePx = 2)
    {
        var bounds = monitor.BoundsPx;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return false;

        var safeTolerance = Math.Max(0, edgeTolerancePx);

        switch (edge)
        {
            case DockEdge.Top:
                if (cursorX < bounds.Left || cursorX >= bounds.Right)
                    return false;
                return cursorY >= bounds.Top && cursorY <= bounds.Top + safeTolerance;

            case DockEdge.Left:
                if (cursorY < bounds.Top || cursorY >= bounds.Bottom)
                    return false;
                return cursorX >= bounds.Left && cursorX <= bounds.Left + safeTolerance;

            case DockEdge.Right:
                if (cursorY < bounds.Top || cursorY >= bounds.Bottom)
                    return false;
                var rightPixel = bounds.Right - 1;
                return cursorX >= rightPixel - safeTolerance && cursorX <= bounds.Right;

            case DockEdge.Bottom:
            default:
                if (cursorX < bounds.Left || cursorX >= bounds.Right)
                    return false;
                var bottomPixel = bounds.Bottom - 1;
                return cursorY >= bottomPixel - safeTolerance && cursorY <= bounds.Bottom;
        }
    }

    /// <summary>
    /// Returns true if the cursor physical coordinates lie within the monitor's bottom edge hotzone (<= edgeTolerancePx).
    /// </summary>
    public static bool IsPointAtMonitorBottomEdge(
        DisplayMonitorInfo monitor,
        int cursorX,
        int cursorY,
        int edgeTolerancePx = 2) =>
        IsPointAtMonitorEdge(monitor, cursorX, cursorY, DockEdge.Bottom, edgeTolerancePx);

    /// <summary>
    /// Selects which monitors should host Dock instances for a given MultiMonitorMode.
    /// </summary>
    public static IReadOnlyList<DisplayMonitorInfo> SelectTargetMonitors(
        IReadOnlyList<DisplayMonitorInfo> allMonitors,
        string multiMonitorMode,
        int? cursorX = null,
        int? cursorY = null)
    {
        if (allMonitors.Count == 0)
            return [];

        var normalized = Models.DockMultiMonitorModes.Normalize(multiMonitorMode);
        if (normalized == Models.DockMultiMonitorModes.AllMonitors)
            return allMonitors;

        if (normalized == Models.DockMultiMonitorModes.FollowMouse && cursorX.HasValue && cursorY.HasValue)
        {
            var cursorMonitor = FindMonitorForPoint(allMonitors, cursorX.Value, cursorY.Value);
            if (cursorMonitor is not null)
                return [cursorMonitor];
        }

        var primary = allMonitors.FirstOrDefault(m => m.IsPrimary) ?? allMonitors[0];
        return [primary];
    }
}
