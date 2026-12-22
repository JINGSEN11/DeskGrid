using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public sealed class DockGlassWaveTests
{
    private static readonly DockEdge[] AllEdges =
    [
        DockEdge.Bottom,
        DockEdge.Top,
        DockEdge.Left,
        DockEdge.Right
    ];

    [TestFact]
    public void BumpProfile_PeaksAtPointer_ZeroOutside_AndFlatAtBoundaries()
    {
        const double halfWidth = 80.0;
        AssertEx.Near(1.0, DockGlassWaveCalculator.ComputeBumpWeight(0.0, halfWidth));
        AssertEx.Near(0.5, DockGlassWaveCalculator.ComputeBumpWeight(halfWidth * 0.5, halfWidth));
        AssertEx.Near(0.5, DockGlassWaveCalculator.ComputeBumpWeight(-halfWidth * 0.5, halfWidth));
        AssertEx.Near(0.0, DockGlassWaveCalculator.ComputeBumpWeight(halfWidth, halfWidth));
        AssertEx.Near(0.0, DockGlassWaveCalculator.ComputeBumpWeight(-halfWidth * 1.5, halfWidth));
        AssertEx.Near(0.0, DockGlassWaveCalculator.ComputeBumpWeight(10.0, 0.0));
        AssertEx.Near(0.0, DockGlassWaveCalculator.ComputeBumpWeight(double.NaN, halfWidth));

        // Monotonically decreasing away from the pointer, with near-zero slope at the tail.
        var previous = 1.0;
        for (var d = 1.0; d <= halfWidth; d += 1.0)
        {
            var w = DockGlassWaveCalculator.ComputeBumpWeight(d, halfWidth);
            AssertEx.True(w <= previous + 1e-12, $"profile must be non-increasing at offset {d}");
            previous = w;
        }
        AssertEx.True(DockGlassWaveCalculator.ComputeBumpWeight(halfWidth - 0.5, halfWidth) < 0.001);
    }

    [TestFact]
    public void ScaleParameters_GrowMonotonically_AndHeadroomCoversOvershoot()
    {
        var small = DockGlassWaveCalculator.ComputeAmplitude(0.70);
        var normal = DockGlassWaveCalculator.ComputeAmplitude(1.00);
        var large = DockGlassWaveCalculator.ComputeAmplitude(1.30);
        AssertEx.True(small > 0 && small < normal && normal < large);
        AssertEx.Near(10.0, normal);

        var halfSmall = DockGlassWaveCalculator.ComputeHalfWidth(0.70);
        var halfNormal = DockGlassWaveCalculator.ComputeHalfWidth(1.00);
        var halfLarge = DockGlassWaveCalculator.ComputeHalfWidth(1.30);
        AssertEx.True(halfSmall > 0 && halfSmall < halfNormal && halfNormal < halfLarge);

        // Out-of-range scales clamp just like DockLayoutMetrics.
        AssertEx.Near(small, DockGlassWaveCalculator.ComputeAmplitude(0.10));
        AssertEx.Near(large, DockGlassWaveCalculator.ComputeAmplitude(5.0));

        foreach (var scale in new[] { 0.70, 1.00, 1.30 })
        {
            var amplitude = DockGlassWaveCalculator.ComputeAmplitude(scale);
            var headroom = DockGlassWaveCalculator.ComputeHeadroom(scale);
            AssertEx.True(headroom >= amplitude * 1.3, $"headroom must absorb spring overshoot at scale {scale}");

            // Even with magnification disabled the layout's inward root buffer must fit the bulge.
            var metrics = DockLayoutMetrics.Calculate(dockScale: scale, maxMagnificationScale: 1.42, enableMagnification: false);
            AssertEx.True(metrics.TopBufferHeight >= headroom,
                $"TopBufferHeight ({metrics.TopBufferHeight}) must cover glass headroom ({headroom}) at scale {scale}");
        }
    }

    [TestFact]
    public void EdgeMapping_ProjectsBumpTowardScreenInterior_AndIsPureRotation()
    {
        const double alongLength = 320.0;
        const double crossLength = 64.0;

        foreach (var edge in AllEdges)
        {
            var mag = DockMagnificationCalculator.GetMagnificationVector(edge);
            var basePoint = DockGlassWaveCalculator.ToDockPoint(edge, alongLength, crossLength, 120.0, 0.0);
            var bumpedPoint = DockGlassWaveCalculator.ToDockPoint(edge, alongLength, crossLength, 120.0, -5.0);
            var dx = (bumpedPoint.X - basePoint.X) / 5.0;
            var dy = (bumpedPoint.Y - basePoint.Y) / 5.0;
            AssertEx.Near(mag.LiftDirX, dx, 1e-9, $"bump direction X on {edge}");
            AssertEx.Near(mag.LiftDirY, dy, 1e-9, $"bump direction Y on {edge}");

            // Pure rotation: orthonormal basis with determinant +1 and zero translation error at the far corner.
            var origin = DockGlassWaveCalculator.ToDockPoint(edge, alongLength, crossLength, 0.0, 0.0);
            var uAxis = DockGlassWaveCalculator.ToDockPoint(edge, alongLength, crossLength, 1.0, 0.0);
            var vAxis = DockGlassWaveCalculator.ToDockPoint(edge, alongLength, crossLength, 0.0, 1.0);
            var ux = uAxis.X - origin.X;
            var uy = uAxis.Y - origin.Y;
            var vx = vAxis.X - origin.X;
            var vy = vAxis.Y - origin.Y;
            AssertEx.Near(1.0, ux * ux + uy * uy, 1e-9, $"u axis unit length on {edge}");
            AssertEx.Near(1.0, vx * vx + vy * vy, 1e-9, $"v axis unit length on {edge}");
            AssertEx.Near(0.0, ux * vx + uy * vy, 1e-9, $"u/v orthogonality on {edge}");
            AssertEx.Near(1.0, ux * vy - uy * vx, 1e-9, $"determinant must be +1 (no reflection) on {edge}");

            // Actual pointer coordinate along the dock axis round-trips into canonical u.
            var width = DockGlassWaveCalculator.IsVerticalEdge(edge) ? crossLength : alongLength;
            var height = DockGlassWaveCalculator.IsVerticalEdge(edge) ? alongLength : crossLength;
            var along = DockGlassWaveCalculator.GetAlongLength(edge, width, height);
            var cross = DockGlassWaveCalculator.GetCrossLength(edge, width, height);
            AssertEx.Near(alongLength, along);
            AssertEx.Near(crossLength, cross);

            foreach (var u in new[] { 0.0, 40.0, 120.0, alongLength })
            {
                var mapped = DockGlassWaveCalculator.ToDockPoint(edge, alongLength, crossLength, u, 0.0);
                var actualAxis = DockGlassWaveCalculator.IsVerticalEdge(edge) ? mapped.Y : mapped.X;
                var canonical = DockGlassWaveCalculator.ToCanonicalAlong(edge, actualAxis, alongLength);
                AssertEx.Near(u, canonical, 1e-9, $"along round-trip on {edge} at u={u}");
            }
        }
    }

    [TestFact]
    public void Dynamics_SnapsUnderPointerOnContact_SwellsWithOvershoot_AndSettles()
    {
        var wave = new DockGlassWaveDynamics();
        AssertEx.True(wave.IsSettled());

        wave.SetPointer(140.0, 10.0);
        AssertEx.True(wave.IsPointerActive);
        AssertEx.Near(140.0, wave.Center, 1e-9, "center snaps under cursor on first contact");
        AssertEx.Near(140.0, wave.TargetCenter, 1e-9);
        AssertEx.Near(10.0, wave.TargetAmplitude, 1e-9);

        var sawOvershoot = false;
        var settledFrame = -1;
        for (var frame = 0; frame < 600; frame++)
        {
            var moving = wave.Step(1.0 / 60.0);
            if (wave.Amplitude > 10.0 + 0.05)
                sawOvershoot = true;
            if (!moving)
            {
                settledFrame = frame;
                break;
            }
        }

        AssertEx.True(settledFrame >= 0, "spring must settle");
        AssertEx.True(sawOvershoot, "amplitude spring should overshoot slightly for a liquid bounce");
        AssertEx.Near(10.0, wave.Amplitude, 1e-9);
        AssertEx.Near(140.0, wave.Center, 1e-9);
        AssertEx.True(wave.IsSettled());
    }

    [TestFact]
    public void Dynamics_FollowsMovingPointerWithLag_ThenConverges()
    {
        var wave = new DockGlassWaveDynamics();
        wave.SetPointer(100.0, 10.0);
        for (var frame = 0; frame < 600 && wave.Step(1.0 / 60.0); frame++) { }
        AssertEx.Near(100.0, wave.Center, 1e-9);

        wave.SetPointer(220.0, 10.0);
        wave.Step(1.0 / 60.0);
        AssertEx.True(wave.Center > 100.0 && wave.Center < 220.0, $"center should lag behind pointer, got {wave.Center}");
        AssertEx.True(Math.Abs(wave.CenterVelocity) > 0.0);

        var settled = false;
        for (var frame = 0; frame < 600; frame++)
        {
            if (!wave.Step(1.0 / 60.0))
            {
                settled = true;
                break;
            }
        }
        AssertEx.True(settled);
        AssertEx.Near(220.0, wave.Center, 1e-9);
        AssertEx.Near(10.0, wave.Amplitude, 1e-9);
    }

    [TestFact]
    public void Dynamics_ReleaseEasesBackToRest_AndResetClearsState()
    {
        var wave = new DockGlassWaveDynamics();
        wave.SetPointer(90.0, 10.0);
        for (var frame = 0; frame < 600 && wave.Step(1.0 / 60.0); frame++) { }

        wave.ReleasePointer();
        AssertEx.False(wave.IsPointerActive);
        AssertEx.Near(0.0, wave.TargetAmplitude, 1e-9);

        var previous = wave.Amplitude;
        wave.Step(1.0 / 60.0);
        AssertEx.True(wave.Amplitude < previous && wave.Amplitude > 0.0, "amplitude should decay smoothly, not snap");

        var settled = false;
        for (var frame = 0; frame < 600; frame++)
        {
            if (!wave.Step(1.0 / 60.0))
            {
                settled = true;
                break;
            }
        }
        AssertEx.True(settled);
        AssertEx.Near(0.0, wave.Amplitude, 1e-9);
        AssertEx.Near(0.0, wave.AmplitudeVelocity, 1e-9);

        wave.SetPointer(30.0, 10.0);
        wave.Step(1.0 / 60.0);
        wave.Reset();
        AssertEx.False(wave.IsPointerActive);
        AssertEx.Near(0.0, wave.Amplitude, 1e-9);
        AssertEx.Near(0.0, wave.Center, 1e-9);
        AssertEx.Near(0.0, wave.TargetAmplitude, 1e-9);
        AssertEx.True(wave.IsSettled());
    }
}
