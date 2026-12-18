using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public readonly record struct DockRootBufferMargins(
    double Left,
    double Top,
    double Right,
    double Bottom);

public readonly record struct DockConstrainedLayoutResult(
    DockLayoutMetrics Metrics,
    double EffectiveScale,
    double EffectiveMaxMagnificationScale,
    double MaxAllowedPillLengthDip,
    double EstimatedPillLengthDip,
    double AxisSafetyMarginDip,
    bool WasConstrained);

/// <summary>
/// Computes proportional layout metrics and magnification headroom for DockWindow
/// across the supported DockScale range (0.70 - 1.30).
/// </summary>
public readonly record struct DockLayoutMetrics(
    double Scale,
    double IconSize,
    double IconVisualSize,
    double TileWidth,
    double TileHeight,
    double TileHorizontalMargin,
    double TilePaddingHorizontal,
    double TilePaddingTop,
    double TilePaddingBottom,
    double TileCornerRadius,
    double IndicatorRowHeight,
    double IndicatorHeight,
    double IndicatorActiveWidth,
    double IndicatorMultiWidth,
    double IndicatorSingleWidth,
    double ToolButtonSize,
    double ToolButtonFontSize,
    double ToolButtonSpacing,
    double DividerHeight,
    double DividerHorizontalMargin,
    double PillCornerRadius,
    double PillPaddingHorizontal,
    double PillPaddingVertical,
    double ClockTimeFontSize,
    double ClockDateFontSize,
    double ClockPaddingHorizontal,
    double ClockPaddingVertical,
    double ClockCornerRadius,
    double EffectiveMagnificationRadius,
    double MagnificationLiftPixels,
    double DragPartShiftPixels,
    double TopBufferHeight,
    double SideBufferWidth,
    double BottomBufferHeight)
{
    public const double MinScale = 0.70;
    public const double MaxScale = 1.30;
    public const double DefaultScale = 1.00;
    public const double ReferenceIconSize = 40.0;
    public const double MinAdaptiveScale = 0.40;

    public static double ClampScale(double dockScale)
    {
        if (!double.IsFinite(dockScale) || dockScale <= 0)
            return DefaultScale;

        return Math.Round(Math.Clamp(dockScale, MinScale, MaxScale), 2);
    }

    public static double ClampAdaptiveScale(double dockScale)
    {
        if (!double.IsFinite(dockScale) || dockScale <= 0)
            return DefaultScale;

        return Math.Round(Math.Clamp(dockScale, MinAdaptiveScale, MaxScale), 3);
    }

    public static double ComputeTopBufferHeight(
        double dockScale,
        double maxMagnificationScale,
        bool enableMagnification)
    {
        return ComputeTopBufferHeightUnclamped(ClampScale(dockScale), maxMagnificationScale, enableMagnification);
    }

    private static double ComputeTopBufferHeightUnclamped(
        double scale,
        double maxMagnificationScale,
        bool enableMagnification)
    {
        var tileHeight = Math.Round(ReferenceIconSize * scale + 14.0 * scale);
        var liftPx = 14.0 * scale;
        var effectiveMag = enableMagnification && double.IsFinite(maxMagnificationScale)
            ? Math.Clamp(maxMagnificationScale, 1.0, 2.0)
            : 1.0;

        // Icons scale from RenderTransformOrigin (0.5, 1.0) and lift upward by (s - 1) * liftPx.
        var upwardProtrusion = (effectiveMag - 1.0) * (tileHeight + liftPx);
        var minHeadroom = Math.Max(8.0, 10.0 * scale);
        // Reserve room for the cursor-following glass bulge (plus its rim/shadow allowance) on the inward edge.
        var glassBumpHeadroom = DockGlassWaveCalculator.ComputeHeadroom(scale);
        return Math.Ceiling(Math.Max(Math.Max(minHeadroom, upwardProtrusion + 8.0 * scale), glassBumpHeadroom));
    }

    public DockRootBufferMargins GetRootBufferMargins(DockEdge edge) => edge switch
    {
        DockEdge.Top => new DockRootBufferMargins(
            Left: SideBufferWidth,
            Top: BottomBufferHeight,
            Right: SideBufferWidth,
            Bottom: TopBufferHeight),
        DockEdge.Left => new DockRootBufferMargins(
            Left: BottomBufferHeight,
            Top: SideBufferWidth,
            Right: TopBufferHeight,
            Bottom: SideBufferWidth),
        DockEdge.Right => new DockRootBufferMargins(
            Left: TopBufferHeight,
            Top: SideBufferWidth,
            Right: BottomBufferHeight,
            Bottom: SideBufferWidth),
        _ => new DockRootBufferMargins(
            Left: SideBufferWidth,
            Top: TopBufferHeight,
            Right: SideBufferWidth,
            Bottom: BottomBufferHeight)
    };

    public static DockLayoutMetrics Calculate(
        double dockScale,
        double maxMagnificationScale = 1.42,
        bool enableMagnification = true,
        double baseMagnificationRadius = 130.0)
    {
        return CalculateInternal(
            scale: ClampScale(dockScale),
            spacingFactor: 1.0,
            maxMagnificationScale: maxMagnificationScale,
            enableMagnification: enableMagnification,
            baseMagnificationRadius: baseMagnificationRadius);
    }

    /// <summary>
    /// Computes adaptive Dock layout metrics constrained to the target monitor's working area along
    /// the active Dock edge. Preserves generous top/bottom floating safety margins in vertical (Left/Right)
    /// mode and prevents QuickTools or the Clock capsule from ever being pushed off-screen on any of the 4 edges.
    /// </summary>
    public static DockConstrainedLayoutResult CalculateConstrained(
        double requestedDockScale,
        double requestedMaxMagnificationScale,
        bool enableMagnification,
        double baseMagnificationRadius,
        DockEdge dockEdge,
        double workAreaDipWidth,
        double workAreaDipHeight,
        int pinnedCount,
        int runningCount,
        bool showClock,
        bool clockShowDate = true,
        bool clockShowSeconds = false,
        bool clockUse24Hour = true,
        int quickToolCount = 4,
        int systemIconCount = 2)
    {
        var baseScale = ClampScale(requestedDockScale);
        var safeRequestedMag = double.IsFinite(requestedMaxMagnificationScale)
            ? Math.Clamp(requestedMaxMagnificationScale, 1.05, 2.0)
            : 1.42;

        var isVertical = DockMagnificationCalculator.IsVerticalEdge(dockEdge);
        var axisWorkAreaDip = isVertical ? workAreaDipHeight : workAreaDipWidth;

        var safePinned = Math.Max(0, pinnedCount);
        var safeRunning = Math.Max(0, runningCount);
        var safeTools = Math.Max(0, quickToolCount);
        var safeSystemIcons = Math.Max(0, systemIconCount);

        var unconstrained = CalculateInternal(
            baseScale,
            spacingFactor: 1.0,
            safeRequestedMag,
            enableMagnification,
            baseMagnificationRadius);

        var unconstrainedLength = EstimatePillLengthDip(
            unconstrained,
            isVertical,
            safeTools,
            safePinned,
            safeRunning,
            showClock,
            clockShowDate,
            clockShowSeconds,
            clockUse24Hour,
            safeSystemIcons);

        if (!double.IsFinite(axisWorkAreaDip) || axisWorkAreaDip <= 200.0)
        {
            return new DockConstrainedLayoutResult(
                Metrics: unconstrained,
                EffectiveScale: unconstrained.Scale,
                EffectiveMaxMagnificationScale: enableMagnification ? safeRequestedMag : 1.0,
                MaxAllowedPillLengthDip: double.PositiveInfinity,
                EstimatedPillLengthDip: unconstrainedLength,
                AxisSafetyMarginDip: 0.0,
                WasConstrained: false);
        }

        // Maintain floating capsule aesthetic: vertical side docks always keep generous top & bottom screen safety margins
        var axisSafetyMarginDip = isVertical
            ? Math.Clamp(Math.Round(axisWorkAreaDip * 0.065), 36.0, 72.0)
            : Math.Clamp(Math.Round(axisWorkAreaDip * 0.03), 24.0, 56.0);

        var maxAllowedPillLength = isVertical
            ? Math.Max(180.0, Math.Min(axisWorkAreaDip - 2.0 * axisSafetyMarginDip, Math.Floor(axisWorkAreaDip * 0.86)))
            : Math.Max(220.0, axisWorkAreaDip - 2.0 * axisSafetyMarginDip);

        if (unconstrainedLength <= maxAllowedPillLength)
        {
            return new DockConstrainedLayoutResult(
                Metrics: unconstrained,
                EffectiveScale: unconstrained.Scale,
                EffectiveMaxMagnificationScale: enableMagnification ? safeRequestedMag : 1.0,
                MaxAllowedPillLengthDip: maxAllowedPillLength,
                EstimatedPillLengthDip: unconstrainedLength,
                AxisSafetyMarginDip: axisSafetyMarginDip,
                WasConstrained: false);
        }

        // Phase 1: Tighten inter-icon & divider spacing first while keeping user's requested icon scale
        const double minSpacingFactor = 0.45;
        var tightAtBaseScale = CalculateInternal(
            baseScale,
            spacingFactor: minSpacingFactor,
            safeRequestedMag,
            enableMagnification,
            baseMagnificationRadius);

        var tightLength = EstimatePillLengthDip(
            tightAtBaseScale,
            isVertical,
            safeTools,
            safePinned,
            safeRunning,
            showClock,
            clockShowDate,
            clockShowSeconds,
            clockUse24Hour,
            safeSystemIcons);

        if (tightLength <= maxAllowedPillLength)
        {
            var span = Math.Max(1.0, unconstrainedLength - tightLength);
            var neededFraction = Math.Clamp((maxAllowedPillLength - tightLength) / span, 0.0, 1.0);
            var spacingFactor = Math.Round(minSpacingFactor + neededFraction * (1.0 - minSpacingFactor), 2);
            var cappedMag = enableMagnification
                ? (isVertical ? Math.Min(safeRequestedMag, 1.32) : safeRequestedMag)
                : 1.0;

            var compactMetrics = CalculateInternal(
                baseScale,
                spacingFactor,
                cappedMag,
                enableMagnification,
                baseMagnificationRadius);

            var compactLen = EstimatePillLengthDip(
                compactMetrics,
                isVertical,
                safeTools,
                safePinned,
                safeRunning,
                showClock,
                clockShowDate,
                clockShowSeconds,
                clockUse24Hour,
                safeSystemIcons);

            return new DockConstrainedLayoutResult(
                Metrics: compactMetrics,
                EffectiveScale: compactMetrics.Scale,
                EffectiveMaxMagnificationScale: cappedMag,
                MaxAllowedPillLengthDip: maxAllowedPillLength,
                EstimatedPillLengthDip: compactLen,
                AxisSafetyMarginDip: axisSafetyMarginDip,
                WasConstrained: true);
        }

        // Phase 2: Proportionally reduce effective scale (with tight spacing & gentle magnification cap)
        var fitScale = Math.Clamp(
            Math.Round(baseScale * (maxAllowedPillLength / tightLength) * 0.985, 3),
            MinAdaptiveScale,
            baseScale);

        DockLayoutMetrics fittedMetrics = tightAtBaseScale;
        double fittedLength = tightLength;
        double effectiveMag = enableMagnification ? safeRequestedMag : 1.0;

        for (var iter = 0; iter < 4; iter++)
        {
            var scaleRatio = Math.Clamp(fitScale / Math.Max(0.01, baseScale), 0.0, 1.0);
            var magCap = isVertical
                ? Math.Round(1.18 + 0.14 * scaleRatio, 2)
                : Math.Round(1.24 + 0.16 * scaleRatio, 2);
            effectiveMag = enableMagnification
                ? Math.Clamp(Math.Min(safeRequestedMag, magCap), 1.08, 2.0)
                : 1.0;

            fittedMetrics = CalculateInternal(
                fitScale,
                spacingFactor: minSpacingFactor,
                effectiveMag,
                enableMagnification,
                baseMagnificationRadius);

            fittedLength = EstimatePillLengthDip(
                fittedMetrics,
                isVertical,
                safeTools,
                safePinned,
                safeRunning,
                showClock,
                clockShowDate,
                clockShowSeconds,
                clockUse24Hour,
                safeSystemIcons);

            if (fittedLength <= maxAllowedPillLength || fitScale <= MinAdaptiveScale + 0.001)
                break;

            var nextScale = Math.Clamp(
                Math.Round(fitScale * (maxAllowedPillLength / fittedLength) * 0.98, 3),
                MinAdaptiveScale,
                fitScale - 0.01);
            fitScale = nextScale;
        }

        return new DockConstrainedLayoutResult(
            Metrics: fittedMetrics,
            EffectiveScale: fittedMetrics.Scale,
            EffectiveMaxMagnificationScale: effectiveMag,
            MaxAllowedPillLengthDip: maxAllowedPillLength,
            EstimatedPillLengthDip: fittedLength,
            AxisSafetyMarginDip: axisSafetyMarginDip,
            WasConstrained: true);
    }

    public static double EstimatePillLengthDip(
        DockLayoutMetrics m,
        bool isVertical,
        int quickToolCount,
        int pinnedCount,
        int runningCount,
        bool showClock,
        bool clockShowDate = true,
        bool clockShowSeconds = false,
        bool clockUse24Hour = true,
        int systemIconCount = 0)
    {
        var pillBorder = 2.0;
        var pillPadding = 2.0 * m.PillPaddingHorizontal;

        var toolsLen = quickToolCount > 0
            ? quickToolCount * m.ToolButtonSize + Math.Max(0, quickToolCount - 1) * m.ToolButtonSpacing
            : 0.0;
        var toolsDividerLen = quickToolCount > 0 ? (1.0 + 2.0 * m.DividerHorizontalMargin) : 0.0;

        var slotSize = isVertical ? m.TileHeight : m.TileWidth;
        var slotStep = slotSize + 2.0 * m.TileHorizontalMargin;
        var pinnedLen = Math.Max(0, pinnedCount) * slotStep;
        var runningDividerLen = runningCount > 0 ? (1.0 + 2.0 * m.DividerHorizontalMargin) : 0.0;
        var runningLen = Math.Max(0, runningCount) * slotStep;

        var systemIconsDividerLen = systemIconCount > 0 ? (1.0 + 2.0 * m.DividerHorizontalMargin) : 0.0;
        var systemIconsLen = systemIconCount > 0
            ? systemIconCount * m.ToolButtonSize + Math.Max(0, systemIconCount - 1) * m.ToolButtonSpacing
            : 0.0;

        var clockDividerLen = showClock ? (1.0 + 2.0 * m.DividerHorizontalMargin) : 0.0;
        var clockLen = 0.0;
        if (showClock)
        {
            if (isVertical)
            {
                var padV = Math.Round(5.0 * m.Scale, 1);
                var compactTimeSize = (clockShowSeconds || !clockUse24Hour)
                    ? Math.Max(9.0, Math.Round(9.5 * m.Scale, 1))
                    : Math.Max(10.0, Math.Round(11.5 * m.Scale, 1));
                var compactDateSize = Math.Max(8.5, Math.Round(9.0 * m.Scale, 1));
                var timeLines = !clockUse24Hour ? 2 : 1;
                clockLen = 2.0 * padV + timeLines * (compactTimeSize * 1.38) + (clockShowDate ? (compactDateSize * 1.38 + 2.0) : 0.0);
            }
            else
            {
                var estimatedTextWidth = (clockShowSeconds || !clockUse24Hour ? 76.0 : 58.0) * Math.Max(0.75, m.Scale);
                clockLen = 2.0 * m.ClockPaddingHorizontal + estimatedTextWidth;
            }
        }

        return Math.Ceiling(pillBorder + pillPadding + toolsLen + toolsDividerLen + pinnedLen + runningDividerLen + runningLen + systemIconsDividerLen + systemIconsLen + clockDividerLen + clockLen);
    }

    private static DockLayoutMetrics CalculateInternal(
        double scale,
        double spacingFactor,
        double maxMagnificationScale,
        bool enableMagnification,
        double baseMagnificationRadius)
    {
        var safeScale = double.IsFinite(scale) ? Math.Clamp(scale, MinAdaptiveScale, MaxScale) : DefaultScale;
        var safeSpacing = double.IsFinite(spacingFactor) ? Math.Clamp(spacingFactor, 0.40, 1.0) : 1.0;

        var iconSize = Math.Round(ReferenceIconSize * safeScale, 1);
        var iconVisualSize = Math.Round(Math.Max(16.0, iconSize - 4.0 * safeScale), 1);
        var tileWidth = Math.Round(iconSize + 12.0 * safeScale);
        var tileHeight = Math.Round(iconSize + 14.0 * safeScale);
        var tileHorizontalMargin = Math.Round(Math.Max(1.0, 4.0 * safeScale * safeSpacing), 1);
        var tilePaddingHorizontal = Math.Round(Math.Max(2.0, 4.0 * safeScale), 1);
        var tilePaddingTop = Math.Round(Math.Max(2.0, 3.0 * safeScale), 1);
        var tilePaddingBottom = Math.Round(Math.Max(1.5, 2.0 * safeScale), 1);
        var tileCornerRadius = Math.Round(Math.Max(7.0, 12.0 * safeScale), 1);

        var indicatorRowHeight = Math.Round(Math.Max(4.5, 7.0 * safeScale), 1);
        var indicatorHeight = Math.Round(Math.Max(2.5, 3.5 * safeScale), 1);
        var indicatorActiveWidth = Math.Round(16.0 * safeScale, 1);
        var indicatorMultiWidth = Math.Round(12.0 * safeScale, 1);
        var indicatorSingleWidth = Math.Round(5.0 * safeScale, 1);

        var toolButtonSize = Math.Round(Math.Max(20.0, 38.0 * safeScale));
        var toolButtonFontSize = Math.Round(Math.Max(10.5, 16.0 * safeScale), 1);
        var toolButtonSpacing = Math.Round(Math.Max(1.0, 3.0 * safeScale * safeSpacing), 1);

        var dividerHeight = Math.Round(Math.Max(18.0, 28.0 * safeScale));
        var dividerHorizontalMargin = Math.Round(Math.Max(4.0, 10.0 * safeScale * safeSpacing), 1);

        var pillCornerRadius = Math.Round(Math.Max(14.0, 22.0 * safeScale), 1);
        var pillPaddingHorizontal = Math.Round(Math.Max(6.0, 12.0 * safeScale * (0.65 + 0.35 * safeSpacing)), 1);
        var pillPaddingVertical = Math.Round(Math.Max(5.0, 8.0 * safeScale), 1);

        var clockTimeFontSize = Math.Round(Math.Max(10.5, 13.0 * safeScale), 1);
        var clockDateFontSize = Math.Round(Math.Max(8.5, 10.0 * safeScale), 1);
        var clockPaddingHorizontal = Math.Round(Math.Max(6.0, 10.0 * safeScale * (0.65 + 0.35 * safeSpacing)), 1);
        var clockPaddingVertical = Math.Round(Math.Max(3.0, 4.0 * safeScale), 1);
        var clockCornerRadius = Math.Round(Math.Max(7.0, 10.0 * safeScale), 1);

        var safeRadius = double.IsFinite(baseMagnificationRadius)
            ? Math.Clamp(baseMagnificationRadius, 60.0, 260.0)
            : 130.0;
        var effectiveMagRadius = Math.Round(safeRadius * safeScale, 1);
        var magnificationLiftPixels = Math.Round(14.0 * safeScale, 1);
        var dragPartShiftPixels = Math.Round(6.0 * safeScale, 1);

        var topBufferHeight = ComputeTopBufferHeightUnclamped(safeScale, maxMagnificationScale, enableMagnification);
        var sideBufferWidth = Math.Ceiling(Math.Max(8.0, 10.0 * safeScale));
        var bottomBufferHeight = Math.Ceiling(Math.Max(6.0, 8.0 * safeScale));

        return new DockLayoutMetrics(
            Scale: safeScale,
            IconSize: iconSize,
            IconVisualSize: iconVisualSize,
            TileWidth: tileWidth,
            TileHeight: tileHeight,
            TileHorizontalMargin: tileHorizontalMargin,
            TilePaddingHorizontal: tilePaddingHorizontal,
            TilePaddingTop: tilePaddingTop,
            TilePaddingBottom: tilePaddingBottom,
            TileCornerRadius: tileCornerRadius,
            IndicatorRowHeight: indicatorRowHeight,
            IndicatorHeight: indicatorHeight,
            IndicatorActiveWidth: indicatorActiveWidth,
            IndicatorMultiWidth: indicatorMultiWidth,
            IndicatorSingleWidth: indicatorSingleWidth,
            ToolButtonSize: toolButtonSize,
            ToolButtonFontSize: toolButtonFontSize,
            ToolButtonSpacing: toolButtonSpacing,
            DividerHeight: dividerHeight,
            DividerHorizontalMargin: dividerHorizontalMargin,
            PillCornerRadius: pillCornerRadius,
            PillPaddingHorizontal: pillPaddingHorizontal,
            PillPaddingVertical: pillPaddingVertical,
            ClockTimeFontSize: clockTimeFontSize,
            ClockDateFontSize: clockDateFontSize,
            ClockPaddingHorizontal: clockPaddingHorizontal,
            ClockPaddingVertical: clockPaddingVertical,
            ClockCornerRadius: clockCornerRadius,
            EffectiveMagnificationRadius: effectiveMagRadius,
            MagnificationLiftPixels: magnificationLiftPixels,
            DragPartShiftPixels: dragPartShiftPixels,
            TopBufferHeight: topBufferHeight,
            SideBufferWidth: sideBufferWidth,
            BottomBufferHeight: bottomBufferHeight);
    }
}
