using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public static class DropShelfLayoutCalculator
{
    public const double DefaultTriggerWidthDip = 4.0;
    public const double DefaultTriggerHeightRatio = 0.60;
    public const double DefaultExpandedWidthDip = 240.0;
    public const double DefaultCollapsedPillWidthDip = 8.0;
    public const double DefaultCollapsedPillHeightDip = 120.0;

    public static DockWindowPlacement CalculateTriggerPlacement(
        DisplayMonitorInfo monitor,
        ShelfEdge edge,
        double triggerWidthDip = DefaultTriggerWidthDip,
        double heightRatio = DefaultTriggerHeightRatio,
        double verticalAnchorRatio = DropShelfSettings.DefaultVerticalAnchor)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        var dpiX = monitor.SafeDpiScaleX;
        var dpiY = monitor.SafeDpiScaleY;
        var work = ResolveWorkArea(monitor);

        var safeWidthDip = double.IsFinite(triggerWidthDip) && triggerWidthDip > 0
            ? triggerWidthDip
            : DefaultTriggerWidthDip;
        var safeRatio = double.IsFinite(heightRatio)
            ? Math.Clamp(heightRatio, 0.1, 1.0)
            : DefaultTriggerHeightRatio;

        var physW = Math.Clamp((int)Math.Round(safeWidthDip * dpiX), 1, Math.Max(1, work.Width));
        var physH = Math.Clamp((int)Math.Round(work.Height * safeRatio), 1, Math.Max(1, work.Height));

        var physLeft = edge == ShelfEdge.Left
            ? work.Left
            : work.Right - physW;
        var anchorRatio = ClampAnchorRatio(verticalAnchorRatio);
        var anchorCenterY = work.Top + work.Height * anchorRatio;
        var physTop = (int)Math.Round(anchorCenterY - physH / 2.0);

        var maxLeft = Math.Max(work.Left, work.Right - physW);
        var maxTop = Math.Max(work.Top, work.Bottom - physH);
        physLeft = Math.Clamp(physLeft, work.Left, maxLeft);
        physTop = Math.Clamp(physTop, work.Top, maxTop);

        return new DockWindowPlacement(
            PhysicalLeft: physLeft,
            PhysicalTop: physTop,
            PhysicalWidth: physW,
            PhysicalHeight: physH,
            DipLeft: Math.Round(physLeft / dpiX, 2),
            DipTop: Math.Round(physTop / dpiY, 2));
    }

    public static DockWindowPlacement CalculateShelfPlacement(
        DisplayMonitorInfo monitor,
        ShelfEdge edge,
        double widthDip,
        double heightDip,
        double edgeMarginDip = 0.0,
        double verticalMarginDip = 12.0,
        double verticalAnchorRatio = DropShelfSettings.DefaultVerticalAnchor)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        var work = ResolveWorkArea(monitor);
        var anchorRatio = ClampAnchorRatio(verticalAnchorRatio);
        var (dpiX, dpiY, physW, physH, physLeft, minTop, maxTop) = ComputeShelfGeometry(
            monitor,
            work,
            edge,
            widthDip,
            heightDip,
            edgeMarginDip,
            verticalMarginDip);

        var anchorCenterY = work.Top + work.Height * anchorRatio;
        var physTop = Math.Clamp((int)Math.Round(anchorCenterY - physH / 2.0), minTop, maxTop);

        return new DockWindowPlacement(
            PhysicalLeft: physLeft,
            PhysicalTop: physTop,
            PhysicalWidth: physW,
            PhysicalHeight: physH,
            DipLeft: Math.Round(physLeft / dpiX, 2),
            DipTop: Math.Round(physTop / dpiY, 2));
    }

    public static (DockWindowPlacement Placement, double AnchorRatio) CalculateShelfPlacementForDesiredTopPx(
        DisplayMonitorInfo monitor,
        ShelfEdge edge,
        double widthDip,
        double heightDip,
        int desiredTopPx,
        double edgeMarginDip = 0.0,
        double verticalMarginDip = 12.0)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        var work = ResolveWorkArea(monitor);
        var (dpiX, dpiY, physW, physH, physLeft, minTop, maxTop) = ComputeShelfGeometry(
            monitor,
            work,
            edge,
            widthDip,
            heightDip,
            edgeMarginDip,
            verticalMarginDip);

        var physTop = Math.Clamp(desiredTopPx, minTop, maxTop);
        var anchorRatio = work.Height > 0
            ? ClampAnchorRatio((physTop + physH / 2.0 - work.Top) / work.Height)
            : DropShelfSettings.DefaultVerticalAnchor;

        var placement = new DockWindowPlacement(
            PhysicalLeft: physLeft,
            PhysicalTop: physTop,
            PhysicalWidth: physW,
            PhysicalHeight: physH,
            DipLeft: Math.Round(physLeft / dpiX, 2),
            DipTop: Math.Round(physTop / dpiY, 2));

        return (placement, anchorRatio);
    }

    public static int CalculateSettleBounceTopPx(
        DisplayMonitorInfo monitor,
        int restTopPx,
        int windowHeightPx,
        int direction,
        double amplitudePx,
        double progress)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        var work = ResolveWorkArea(monitor);
        var safeProgress = double.IsFinite(progress) ? Math.Clamp(progress, 0.0, 1.0) : 1.0;
        var safeAmplitude = double.IsFinite(amplitudePx) && amplitudePx > 0 ? amplitudePx : 0.0;
        var sign = direction >= 0 ? 1 : -1;
        var decay = (1.0 - safeProgress) * (1.0 - safeProgress);
        var offset = sign * safeAmplitude * Math.Sin(safeProgress * Math.PI * 3.0) * decay;
        var unclampedTop = restTopPx + (int)Math.Round(offset);

        var safeHeight = Math.Max(1, windowHeightPx);
        var minTop = work.Top;
        var maxTop = Math.Max(work.Top, work.Bottom - safeHeight);
        return Math.Clamp(unclampedTop, minTop, maxTop);
    }

    public static double ClampAnchorRatio(double verticalAnchorRatio) =>
        double.IsFinite(verticalAnchorRatio)
            ? Math.Clamp(verticalAnchorRatio, DropShelfSettings.MinVerticalAnchor, DropShelfSettings.MaxVerticalAnchor)
            : DropShelfSettings.DefaultVerticalAnchor;

    public static PhysicalRect ResolveWorkArea(DisplayMonitorInfo monitor) =>
        monitor.WorkingAreaPx.Width > 0 && monitor.WorkingAreaPx.Height > 0
            ? monitor.WorkingAreaPx
            : monitor.BoundsPx;

    private static (double DpiX, double DpiY, int PhysW, int PhysH, int PhysLeft, int MinTop, int MaxTop) ComputeShelfGeometry(
        DisplayMonitorInfo monitor,
        PhysicalRect work,
        ShelfEdge edge,
        double widthDip,
        double heightDip,
        double edgeMarginDip,
        double verticalMarginDip)
    {
        var dpiX = monitor.SafeDpiScaleX;
        var dpiY = monitor.SafeDpiScaleY;

        var safeWidthDip = double.IsFinite(widthDip) && widthDip > 0 ? widthDip : DefaultExpandedWidthDip;
        var safeHeightDip = double.IsFinite(heightDip) && heightDip > 0 ? heightDip : 220.0;
        var safeEdgeMarginPx = (int)Math.Round(Math.Max(0.0, edgeMarginDip) * dpiX);
        var safeVerticalMarginPx = (int)Math.Round(Math.Max(0.0, verticalMarginDip) * dpiY);

        var maxAvailableW = Math.Max(1, work.Width - safeEdgeMarginPx);
        var maxAvailableH = Math.Max(1, work.Height - safeVerticalMarginPx * 2);

        var physW = Math.Clamp((int)Math.Round(safeWidthDip * dpiX), 1, maxAvailableW);
        var physH = Math.Clamp((int)Math.Round(safeHeightDip * dpiY), 1, maxAvailableH > 0 ? maxAvailableH : work.Height);

        var physLeft = edge == ShelfEdge.Left
            ? work.Left + safeEdgeMarginPx
            : work.Right - physW - safeEdgeMarginPx;

        var minLeft = work.Left;
        var maxLeft = Math.Max(work.Left, work.Right - physW);
        var clampedVerticalMargin = Math.Min(safeVerticalMarginPx, Math.Max(0, (work.Height - physH) / 2));
        var minTop = work.Top + clampedVerticalMargin;
        var maxTop = Math.Max(minTop, work.Bottom - physH - clampedVerticalMargin);

        physLeft = Math.Clamp(physLeft, minLeft, maxLeft);
        return (dpiX, dpiY, physW, physH, physLeft, minTop, maxTop);
    }
}
