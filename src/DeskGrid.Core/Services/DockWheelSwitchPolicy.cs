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

    public void Reset() => _accumulatedDelta = 0;

    /// <summary>
    /// Feeds one wheel delta. Returns <see cref="DockWheelSwitchPolicy.PreviousDesktop"/> (-1) or
    /// <see cref="DockWheelSwitchPolicy.NextDesktop"/> (+1) when a full notch has accumulated and the
    /// cooldown has elapsed; otherwise null. Notches consumed during the cooldown are dropped rather
    /// than queued, so fast scrolling does not keep switching after the wheel stops.
    /// </summary>
    public int? OnWheel(int wheelDelta, long nowMs)
    {
        if (wheelDelta == 0)
            return null;

        _accumulatedDelta += wheelDelta;
        if (Math.Abs(_accumulatedDelta) < DockWheelSwitchPolicy.WheelNotchDelta)
            return null;

        var direction = DockWheelSwitchPolicy.MapDirection(_accumulatedDelta);
        _accumulatedDelta += _accumulatedDelta > 0
            ? -DockWheelSwitchPolicy.WheelNotchDelta
            : DockWheelSwitchPolicy.WheelNotchDelta;

        if (_lastSwitchAtMs is long last && nowMs - last < DockWheelSwitchPolicy.SwitchCooldownMs)
            return null;

        _lastSwitchAtMs = nowMs;
        return direction;
    }
}
