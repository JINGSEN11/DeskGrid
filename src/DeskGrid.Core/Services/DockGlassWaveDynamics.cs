namespace DeskGrid.Core.Services;

/// <summary>
/// Spring state for the Dock glass bulge: the along-axis center follows the pointer with
/// slight lag/overshoot and the amplitude bounces from 0 to its target on hover, then eases
/// back to rest on leave. Pure deterministic math (no timers or UI dependencies) so it can be
/// stepped by CompositionTarget.Rendering and unit tested.
/// </summary>
public sealed class DockGlassWaveDynamics
{
    public const double SettlePositionEpsilon = 0.05;
    public const double SettleVelocityEpsilon = 0.5;

    public const double CenterStiffness = 320.0;
    public const double CenterDampingRatio = 0.82;
    public const double AmplitudeStiffness = 240.0;
    public const double AmplitudeDampingRatio = 0.62;

    private const double MaxSubStepSeconds = 1.0 / 120.0;

    private double _center;
    private double _centerVelocity;
    private double _amplitude;
    private double _amplitudeVelocity;
    private double _targetCenter;
    private double _targetAmplitude;

    public double Center => _center;
    public double CenterVelocity => _centerVelocity;
    public double Amplitude => _amplitude;
    public double AmplitudeVelocity => _amplitudeVelocity;
    public double TargetCenter => _targetCenter;
    public double TargetAmplitude => _targetAmplitude;
    public bool IsPointerActive { get; private set; }

    /// <summary>
    /// Places the bulge at the pointer (canonical along-axis coordinate). On first contact while the
    /// surface is at rest the center snaps under the cursor so the bulge swells in place instead of
    /// sliding in from its previous location.
    /// </summary>
    public void SetPointer(double axisCoord, double maxAmplitude)
    {
        if (!double.IsFinite(axisCoord) || !double.IsFinite(maxAmplitude))
            return;

        var clampedMax = Math.Max(0.0, maxAmplitude);
        if (!IsPointerActive && _amplitude <= 0.5)
        {
            _center = axisCoord;
            _centerVelocity = 0.0;
        }

        IsPointerActive = true;
        _targetCenter = axisCoord;
        _targetAmplitude = clampedMax;
    }

    public void ReleasePointer()
    {
        IsPointerActive = false;
        _targetAmplitude = 0.0;
    }

    public void Reset()
    {
        IsPointerActive = false;
        _center = 0.0;
        _centerVelocity = 0.0;
        _amplitude = 0.0;
        _amplitudeVelocity = 0.0;
        _targetCenter = 0.0;
        _targetAmplitude = 0.0;
    }

    public bool IsSettled() =>
        Math.Abs(_targetAmplitude - _amplitude) <= SettlePositionEpsilon &&
        Math.Abs(_amplitudeVelocity) <= SettleVelocityEpsilon &&
        Math.Abs(_targetCenter - _center) <= SettlePositionEpsilon &&
        Math.Abs(_centerVelocity) <= SettleVelocityEpsilon;

    /// <summary>
    /// Advances the spring simulation by <paramref name="dt"/> seconds.
    /// Returns true while motion is still visible; false once snapped to rest.
    /// </summary>
    public bool Step(double dt)
    {
        if (!double.IsFinite(dt) || dt <= 0.0)
        {
            if (!IsSettled())
                return true;
            SnapToTarget();
            return false;
        }

        var clampedDt = Math.Min(dt, 0.05);
        var steps = Math.Max(1, (int)Math.Ceiling(clampedDt / MaxSubStepSeconds));
        var stepDt = clampedDt / steps;

        for (var i = 0; i < steps; i++)
        {
            StepAxis(ref _center, ref _centerVelocity, _targetCenter, CenterStiffness, CenterDampingRatio, stepDt);
            StepAxis(ref _amplitude, ref _amplitudeVelocity, _targetAmplitude, AmplitudeStiffness, AmplitudeDampingRatio, stepDt);
        }

        if (_amplitude < 0.0)
        {
            _amplitude = 0.0;
            if (_amplitudeVelocity < 0.0)
                _amplitudeVelocity = 0.0;
        }

        if (!IsSettled())
            return true;

        SnapToTarget();
        return false;
    }

    private void SnapToTarget()
    {
        _center = _targetCenter;
        _centerVelocity = 0.0;
        _amplitude = Math.Max(0.0, _targetAmplitude);
        _amplitudeVelocity = 0.0;
    }

    private static void StepAxis(
        ref double value,
        ref double velocity,
        double target,
        double stiffness,
        double dampingRatio,
        double dt)
    {
        var damping = 2.0 * dampingRatio * Math.Sqrt(stiffness);
        var acceleration = (target - value) * stiffness - velocity * damping;
        velocity += acceleration * dt;
        value += velocity * dt;
    }
}
