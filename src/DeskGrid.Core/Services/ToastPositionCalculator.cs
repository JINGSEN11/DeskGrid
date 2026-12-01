using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

/// <summary>
/// Computes bottom-right work-area placement for floating notification toast capsules
/// while automatically avoiding overlap with the Dock bar on any screen edge.
/// </summary>
public static class ToastPositionCalculator
{
    public const double DefaultEdgeMarginDip = 18.0;
    public const double DefaultDockGapDip = 14.0;

    public static (double Left, double Top) CalculateBottomRightPosition(
        RectBounds workAreaDip,
        double toastWidthDip,
        double toastHeightDip,
        bool isDockVisible,
        DockEdge dockEdge,
        double dockScale = 1.0,
        double edgeMarginDip = DefaultEdgeMarginDip)
    {
        var safeW = Math.Max(1.0, toastWidthDip);
        var safeH = Math.Max(1.0, toastHeightDip);
        var clampedScale = DockLayoutMetrics.ClampScale(dockScale);

        var rightClearance = edgeMarginDip;
        var bottomClearance = edgeMarginDip;

        if (isDockVisible)
        {
            // Estimate visible Dock pill thickness + outer shadow gutter for the active scale
            var dockThickness = Math.Round(84.0 * clampedScale) + DefaultDockGapDip;
            if (dockEdge == DockEdge.Bottom)
                bottomClearance = Math.Max(bottomClearance, dockThickness);
            else if (dockEdge == DockEdge.Right)
                rightClearance = Math.Max(rightClearance, dockThickness);
        }

        var rawLeft = workAreaDip.Right - safeW - rightClearance;
        var rawTop = workAreaDip.Bottom - safeH - bottomClearance;

        var maxLeft = Math.Max(workAreaDip.Left, workAreaDip.Right - safeW);
        var maxTop = Math.Max(workAreaDip.Top, workAreaDip.Bottom - safeH);

        var left = Math.Round(Math.Clamp(rawLeft, workAreaDip.Left, maxLeft));
        var top = Math.Round(Math.Clamp(rawTop, workAreaDip.Top, maxTop));
        return (left, top);
    }
}
