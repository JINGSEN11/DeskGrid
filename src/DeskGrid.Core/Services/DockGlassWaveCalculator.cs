using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public readonly record struct DockGlassPoint(double X, double Y);

/// <summary>
/// Pure math for the Dock glass capsule's pointer-following bulge: a raised-cosine arc bump
/// on the screen-interior-facing edge of the pill.
/// Canonical outline space places the bump on the v = 0 (top) edge, protruding toward -v;
/// every DockEdge maps canonical space to control space using a pure rotation, so corner arcs
/// and stroke widths stay consistent on all four edges.
/// </summary>
public static class DockGlassWaveCalculator
{
    public const double BumpAmplitudePerScale = 10.0;
    public const double BumpHalfWidthPerScale = 84.0;
    public const double BumpRimAllowance = 8.0;

    public static double ComputeAmplitude(double dockScale)
    {
        var scale = DockLayoutMetrics.ClampScale(dockScale);
        return Math.Round(BumpAmplitudePerScale * scale, 2);
    }

    public static double ComputeHalfWidth(double dockScale)
    {
        var scale = DockLayoutMetrics.ClampScale(dockScale);
        return Math.Round(BumpHalfWidthPerScale * scale, 2);
    }

    /// <summary>
    /// Extra root-buffer headroom on the inward-facing side (TopBufferHeight) so the bulge,
    /// its luminous rim and the soft outer stroke are never clipped by the transparent window edge.
    /// </summary>
    public static double ComputeHeadroom(double dockScale)
    {
        return Math.Ceiling(ComputeAmplitude(dockScale) + BumpRimAllowance);
    }

    /// <summary>
    /// Raised-cosine bump profile: 1.0 at the pointer, falling smoothly to 0.0 with zero slope at |offset| = halfWidth.
    /// </summary>
    public static double ComputeBumpWeight(double offset, double halfWidth)
    {
        if (!double.IsFinite(offset) || !double.IsFinite(halfWidth) || halfWidth <= 0.0)
            return 0.0;

        var distance = Math.Abs(offset);
        if (distance >= halfWidth)
            return 0.0;

        return 0.5 * (1.0 + Math.Cos(Math.PI * distance / halfWidth));
    }

    public static bool IsVerticalEdge(DockEdge edge) => DockMagnificationCalculator.IsVerticalEdge(edge);

    public static double GetAlongLength(DockEdge edge, double width, double height) =>
        IsVerticalEdge(edge) ? height : width;

    public static double GetCrossLength(DockEdge edge, double width, double height) =>
        IsVerticalEdge(edge) ? width : height;

    /// <summary>
    /// Maps a pointer coordinate along the Dock's primary axis (X for horizontal docks, Y for vertical docks)
    /// into the canonical along-edge coordinate u used when building the glass outline.
    /// </summary>
    public static double ToCanonicalAlong(DockEdge edge, double actualAlong, double alongLength) => edge switch
    {
        DockEdge.Top => alongLength - actualAlong,
        DockEdge.Right => alongLength - actualAlong,
        _ => actualAlong
    };

    /// <summary>
    /// Maps a canonical point (u along the dock, v across; bulge on v = 0 protruding toward -v)
    /// into actual control coordinates for the given edge.
    /// Bottom: (u, v); Top: (alongLen - u, crossLen - v);
    /// Left: (crossLen - v, u); Right: (v, alongLen - u).
    /// All four mappings are pure rotations (no reflections).
    /// </summary>
    public static DockGlassPoint ToDockPoint(DockEdge edge, double alongLength, double crossLength, double u, double v) => edge switch
    {
        DockEdge.Top => new DockGlassPoint(alongLength - u, crossLength - v),
        DockEdge.Left => new DockGlassPoint(crossLength - v, u),
        DockEdge.Right => new DockGlassPoint(v, alongLength - u),
        _ => new DockGlassPoint(u, v)
    };
}
