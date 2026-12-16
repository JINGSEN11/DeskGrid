namespace DeskGrid.Core.Services;

/// <summary>
/// Represents one active Dock's host monitor bounds and visible docking rectangle in physical pixels.
/// </summary>
public readonly record struct DockMonitorZone(
    nint MonitorHandle,
    PhysicalRect MonitorBoundsPx,
    PhysicalRect DockBoundsPx);

/// <summary>
/// Pure Win32-independent snapshot of a top-level window evaluated for Intellihide overlap.
/// </summary>
public readonly record struct IntellihideWindowCandidate(
    nint Handle,
    uint ProcessId,
    bool IsVisible,
    bool IsIconic,
    bool IsCloaked,
    bool IsToolWindow,
    bool IsNoActivate,
    bool IsAppWindow,
    bool IsClickThroughLayered,
    bool HasCaption,
    bool HasThickFrame,
    string ClassName,
    PhysicalRect VisibleBoundsPx,
    uint RootAncestorProcessId = 0,
    uint OwnerProcessId = 0);

/// <summary>
/// Pure Intellihide (smart avoidance) evaluator that determines whether any eligible visible
/// top-level window on the same display overlaps a Dock's docking zone.
/// </summary>
public static class DockIntellihideEvaluator
{
    public const int MinWindowWidthPx = 120;
    public const int MinWindowHeightPx = 120;
    public const int MinBorderlessPopupWidthPx = 260;
    public const int MinBorderlessPopupHeightPx = 180;

    public static bool IsIgnoredShellClass(string? className) =>
        !string.IsNullOrEmpty(className) && IsIgnoredShellClass(className.AsSpan());

    public static bool IsIgnoredShellClass(ReadOnlySpan<char> className)
    {
        if (className.IsEmpty)
            return false;

        return className.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("tooltips_class32", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("TopLevelWindowForOverflowXamlIsland", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("Xaml_WindowedPopupClass", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("Shell_InputSwitchTopLevelWindow", StringComparison.OrdinalIgnoreCase) ||
               className.Equals("TaskListThumbnailWnd", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsCandidateWindowEligible(
        IntellihideWindowCandidate candidate,
        uint ownProcessId,
        IReadOnlySet<nint>? excludedHandles = null)
    {
        if (candidate.Handle == 0 || !candidate.IsVisible || candidate.IsIconic || candidate.IsCloaked)
            return false;

        if (WindowExclusionFilter.ShouldExcludeWindow(
                candidate.Handle,
                candidate.ProcessId,
                ownProcessId,
                excludedHandles,
                candidate.RootAncestorProcessId,
                candidate.OwnerProcessId))
        {
            return false;
        }

        if (IsIgnoredShellClass(candidate.ClassName))
            return false;

        if (candidate.IsToolWindow)
            return false;

        if (candidate.IsNoActivate && !candidate.IsAppWindow)
            return false;

        if (candidate.IsClickThroughLayered)
            return false;

        var rect = candidate.VisibleBoundsPx;
        if (rect.Width < MinWindowWidthPx || rect.Height < MinWindowHeightPx)
            return false;

        // Exclude small borderless popups/balloons (e.g. IDE bottom-corner hint/notification popups)
        // while keeping full-size borderless apps, games, and resizable frameless windows.
        if (!candidate.HasCaption &&
            !candidate.HasThickFrame &&
            (rect.Width < MinBorderlessPopupWidthPx || rect.Height < MinBorderlessPopupHeightPx))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Returns true if the candidate window is eligible, intersects the monitor containing the Dock,
    /// and its portion on that monitor overlaps the Dock's visible docking rectangle.
    /// </summary>
    public static bool DoesWindowOverlapMonitorDock(
        IntellihideWindowCandidate candidate,
        DockMonitorZone zone,
        uint ownProcessId,
        IReadOnlySet<nint>? excludedHandles = null)
    {
        if (zone.MonitorBoundsPx.IsEmpty || zone.DockBoundsPx.IsEmpty)
            return false;

        if (!IsCandidateWindowEligible(candidate, ownProcessId, excludedHandles))
            return false;

        var onMonitorRect = candidate.VisibleBoundsPx.Intersect(zone.MonitorBoundsPx);
        if (onMonitorRect.IsEmpty)
            return false;

        return onMonitorRect.IntersectsWith(zone.DockBoundsPx);
    }

    /// <summary>
    /// Evaluates all target Dock monitor zones against a snapshot of top-level windows
    /// and returns the set of monitor handles whose Dock should hide to avoid overlap.
    /// </summary>
    public static HashSet<nint> EvaluateOccludedMonitors(
        IReadOnlyList<DockMonitorZone> zones,
        IReadOnlyList<IntellihideWindowCandidate> candidates,
        uint ownProcessId,
        IReadOnlySet<nint>? excludedHandles = null,
        nint? exclusiveD3DFullscreenMonitor = null)
    {
        var occluded = new HashSet<nint>();

        if (exclusiveD3DFullscreenMonitor is { } d3dMonitor && d3dMonitor != 0)
            occluded.Add(d3dMonitor);

        if (zones.Count == 0 || candidates.Count == 0)
            return occluded;

        for (var i = 0; i < zones.Count; i++)
        {
            var zone = zones[i];
            if (zone.MonitorHandle != 0 && occluded.Contains(zone.MonitorHandle))
                continue;

            for (var j = 0; j < candidates.Count; j++)
            {
                if (DoesWindowOverlapMonitorDock(candidates[j], zone, ownProcessId, excludedHandles))
                {
                    occluded.Add(zone.MonitorHandle);
                    break;
                }
            }
        }

        return occluded;
    }
}
