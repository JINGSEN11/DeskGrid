using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

/// <summary>
/// Directional magnification parameters for a given DockEdge:
/// RenderTransformOrigin (OriginX, OriginY) and unit wave-lift direction (LiftDirX, LiftDirY).
/// </summary>
public readonly record struct DockMagnificationVector(
    double OriginX,
    double OriginY,
    double LiftDirX,
    double LiftDirY,
    bool IsVertical);

public static class DockMagnificationCalculator
{
    public static bool IsVerticalEdge(DockEdge edge) =>
        edge is DockEdge.Left or DockEdge.Right;

    /// <summary>
    /// Returns the RenderTransformOrigin and inward wave-lift vector for each screen edge:
    /// Bottom -> upward (0, -1), Top -> downward (0, +1), Left -> rightward (+1, 0), Right -> leftward (-1, 0).
    /// </summary>
    public static DockMagnificationVector GetMagnificationVector(DockEdge edge) => edge switch
    {
        DockEdge.Top => new DockMagnificationVector(OriginX: 0.5, OriginY: 0.0, LiftDirX: 0.0, LiftDirY: 1.0, IsVertical: false),
        DockEdge.Left => new DockMagnificationVector(OriginX: 0.0, OriginY: 0.5, LiftDirX: 1.0, LiftDirY: 0.0, IsVertical: true),
        DockEdge.Right => new DockMagnificationVector(OriginX: 1.0, OriginY: 0.5, LiftDirX: -1.0, LiftDirY: 0.0, IsVertical: true),
        _ => new DockMagnificationVector(OriginX: 0.5, OriginY: 1.0, LiftDirX: 0.0, LiftDirY: -1.0, IsVertical: false)
    };

    /// <summary>
    /// Computes the inward translation offset (OffsetX, OffsetY) produced by icon magnification along the Dock edge's inward normal.
    /// </summary>
    public static (double OffsetX, double OffsetY) ComputeLiftOffset(
        DockEdge edge,
        double scale,
        double liftPixels)
    {
        if (!double.IsFinite(scale) || !double.IsFinite(liftPixels) || Math.Abs(scale - 1.0) <= 0.001 || liftPixels <= 0.0)
            return (0.0, 0.0);

        var vec = GetMagnificationVector(edge);
        var magnitude = (scale - 1.0) * liftPixels;
        return (vec.LiftDirX * magnitude, vec.LiftDirY * magnitude);
    }

    /// <summary>
    /// Computes smooth macOS-style cosine wave magnification scales for a horizontal or vertical strip of Dock icons.
    /// Returns 1.0 for every icon when disabled or when mouseX (pointer coordinate along the primary axis) is null.
    /// </summary>
    public static double[] ComputeScales(
        double? mouseX,
        IReadOnlyList<double> iconCentersX,
        bool enabled,
        double maxScale = 1.42,
        double radius = 130.0)
    {
        var count = iconCentersX.Count;
        var scales = new double[count];
        if (count == 0)
            return scales;

        if (iconCentersX is double[] array)
        {
            ComputeScalesInto(mouseX, array.AsSpan(), scales.AsSpan(), enabled, maxScale, radius);
            return scales;
        }

        var clampedMax = Math.Clamp(maxScale, 1.0, 2.0);
        if (!enabled || mouseX is null || clampedMax <= 1.001 || radius <= 1.0)
        {
            Array.Fill(scales, 1.0);
            return scales;
        }

        var mx = mouseX.Value;
        var delta = clampedMax - 1.0;

        for (var i = 0; i < count; i++)
        {
            var distance = Math.Abs(mx - iconCentersX[i]);
            if (distance >= radius)
            {
                scales[i] = 1.0;
            }
            else
            {
                // Smooth raised-cosine bell curve: 1.0 at distance=0, 0.0 at distance=radius, zero derivative at both ends
                var normalized = distance / radius;
                var weight = 0.5 * (1.0 + Math.Cos(Math.PI * normalized));
                scales[i] = 1.0 + delta * weight;
            }
        }

        return scales;
    }

    /// <summary>
    /// Zero-allocation span overload that writes magnification scales directly into <paramref name="destination"/>.
    /// </summary>
    public static void ComputeScalesInto(
        double? mouseX,
        ReadOnlySpan<double> iconCenters,
        Span<double> destination,
        bool enabled,
        double maxScale = 1.42,
        double radius = 130.0)
    {
        var count = Math.Min(iconCenters.Length, destination.Length);
        if (count == 0)
            return;

        var clampedMax = Math.Clamp(maxScale, 1.0, 2.0);
        if (!enabled || mouseX is null || clampedMax <= 1.001 || radius <= 1.0)
        {
            destination[..count].Fill(1.0);
            return;
        }

        var mx = mouseX.Value;
        var delta = clampedMax - 1.0;

        for (var i = 0; i < count; i++)
        {
            var distance = Math.Abs(mx - iconCenters[i]);
            if (distance >= radius)
            {
                destination[i] = 1.0;
            }
            else
            {
                var normalized = distance / radius;
                var weight = 0.5 * (1.0 + Math.Cos(Math.PI * normalized));
                destination[i] = 1.0 + delta * weight;
            }
        }
    }
}
