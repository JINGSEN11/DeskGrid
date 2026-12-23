namespace DeskGrid.Core.Services;

/// <summary>
/// Pure policy for switching Windows virtual desktops by scrolling the mouse wheel over the Dock pill.
/// Scrolling up (positive wheel delta) switches to the previous (left) desktop; scrolling down
/// switches to the next (right) desktop. There is deliberately no wrap-around: Windows' own
/// Ctrl+Win+Left/Right shortcut is a no-op at the first/last desktop.
/// </summary>
public static class DockWheelSwitchPolicy
{
    public const int WheelNotchDelta = 120;
    public const int SwitchCooldownMs = 300;
    public const int IdleResetMs = 450;
    public const int PreviousDesktop = -1;
    public const int NextDesktop = 1;

    public static int MapDirection(int wheelDelta) =>
        wheelDelta > 0 ? PreviousDesktop : NextDesktop;
}

/// <summary>
/// Accumulates wheel deltas (precision touchpads emit fractions of a notch), maps notches to desktop
/// switches and throttles rapid bursts so a single spin doesn't flip through every desktop.
/// </summary>
public sealed class DockWheelSwitchAccumulator
{
    private int _accumulatedDelta;
    private long? _lastSwitchAtMs;
    private long? _lastWheelAtMs;

    public void Reset()
    {
        _accumulatedDelta = 0;
        _lastWheelAtMs = null;
    }

    /// <summary>
    /// Feeds one wheel delta. Returns <see cref="DockWheelSwitchPolicy.PreviousDesktop"/> (-1) or
    /// <see cref="DockWheelSwitchPolicy.NextDesktop"/> (+1) when a full notch has accumulated and the
    /// cooldown has elapsed; otherwise null. All deltas received during cooldown are discarded and
    /// clear any remainder so free-spin wheels or touchpad inertia cannot queue delayed or reversed
    /// switches; fractional remainders also decay after <see cref="DockWheelSwitchPolicy.IdleResetMs"/>.
    /// </summary>
    public int? OnWheel(int wheelDelta, long nowMs)
    {
        if (wheelDelta == 0)
            return null;

        if (_lastSwitchAtMs is long last && nowMs - last < DockWheelSwitchPolicy.SwitchCooldownMs)
        {
            _accumulatedDelta = 0;
            _lastWheelAtMs = nowMs;
            return null;
        }

        if (_lastWheelAtMs is long lastWheel && nowMs - lastWheel >= DockWheelSwitchPolicy.IdleResetMs)
            _accumulatedDelta = 0;

        _lastWheelAtMs = nowMs;
        _accumulatedDelta += wheelDelta;
        if (Math.Abs(_accumulatedDelta) < DockWheelSwitchPolicy.WheelNotchDelta)
            return null;

        var direction = DockWheelSwitchPolicy.MapDirection(_accumulatedDelta);
        _accumulatedDelta = 0;
        _lastSwitchAtMs = nowMs;
        return direction;
    }
}
