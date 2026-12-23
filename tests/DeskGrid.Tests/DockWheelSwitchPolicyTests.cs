using System.Runtime.InteropServices;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Tests;

public sealed class DockWheelSwitchPolicyTests
{
    [TestFact]
    public void MapDirection_ScrollUpIsPreviousAndScrollDownIsNext()
    {
        AssertEx.Equal(DockWheelSwitchPolicy.PreviousDesktop, DockWheelSwitchPolicy.MapDirection(120));
        AssertEx.Equal(DockWheelSwitchPolicy.PreviousDesktop, DockWheelSwitchPolicy.MapDirection(240));
        AssertEx.Equal(DockWheelSwitchPolicy.NextDesktop, DockWheelSwitchPolicy.MapDirection(-120));
        AssertEx.Equal(-1, DockWheelSwitchPolicy.PreviousDesktop);
        AssertEx.Equal(1, DockWheelSwitchPolicy.NextDesktop);
        AssertEx.Equal(300, DockWheelSwitchPolicy.SwitchCooldownMs);
        AssertEx.Equal(450, DockWheelSwitchPolicy.IdleResetMs);
    }

    [TestFact]
    public void Accumulator_FiresOncePerFullNotchAndAccumulatesSmallDeltas()
    {
        var accumulator = new DockWheelSwitchAccumulator();

        // Precision touchpad fractions below one notch do not trigger yet.
        AssertEx.Equal<int?>(null, accumulator.OnWheel(30, 0));
        AssertEx.Equal<int?>(null, accumulator.OnWheel(30, 10));
        AssertEx.Equal<int?>(null, accumulator.OnWheel(30, 20));
        AssertEx.Equal<int?>(DockWheelSwitchPolicy.PreviousDesktop, accumulator.OnWheel(30, 30));

        // Wheel down -> next desktop, after the cooldown.
        AssertEx.Equal<int?>(DockWheelSwitchPolicy.NextDesktop, accumulator.OnWheel(-120, 400));
    }

    [TestFact]
    public void Accumulator_ThrottlesBurstsAndDropsNotchesDuringCooldown()
    {
        var accumulator = new DockWheelSwitchAccumulator();
        AssertEx.Equal<int?>(DockWheelSwitchPolicy.NextDesktop, accumulator.OnWheel(-120, 1000));
        AssertEx.Equal<int?>(null, accumulator.OnWheel(-120, 1100));
        AssertEx.Equal<int?>(null, accumulator.OnWheel(-120, 1250));
        AssertEx.Equal<int?>(null, accumulator.OnWheel(-120, 1299));
        AssertEx.Equal<int?>(DockWheelSwitchPolicy.NextDesktop, accumulator.OnWheel(-120, 1300));
    }

    [TestFact]
    public void Accumulator_ClearsLargeBurstAndCooldownInertiaWithoutResidualOrReversedSwitch()
    {
        var accumulator = new DockWheelSwitchAccumulator();

        // Free-spin wheel single large burst (-360) fires once and clears all residual delta.
        AssertEx.Equal<int?>(DockWheelSwitchPolicy.NextDesktop, accumulator.OnWheel(-360, 1000));
        // More large bursts and sub-notch inertia during cooldown are completely discarded.
        AssertEx.Equal<int?>(null, accumulator.OnWheel(-240, 1080));
        AssertEx.Equal<int?>(null, accumulator.OnWheel(-30, 1150));
        AssertEx.Equal<int?>(null, accumulator.OnWheel(-30, 1200));
        AssertEx.Equal<int?>(null, accumulator.OnWheel(-30, 1260));

        // After cooldown, a tiny nudge must NOT fire from leftover cooldown delta.
        AssertEx.Equal<int?>(null, accumulator.OnWheel(-30, 1320));

        // After idle pause, scrolling in the opposite direction (+120) must fire PreviousDesktop, never reversed.
        AssertEx.Equal<int?>(DockWheelSwitchPolicy.PreviousDesktop, accumulator.OnWheel(120, 1800));
    }

    [TestFact]
    public void Accumulator_IdlePauseResetsFractionalRemainder()
    {
        var accumulator = new DockWheelSwitchAccumulator();

        AssertEx.Equal<int?>(null, accumulator.OnWheel(90, 1000));
        // Pause >= IdleResetMs (450ms) clears the stale +90 remainder.
        AssertEx.Equal<int?>(null, accumulator.OnWheel(30, 1450));
        // Another +90 within the active window completes the fresh notch.
        AssertEx.Equal<int?>(DockWheelSwitchPolicy.PreviousDesktop, accumulator.OnWheel(90, 1500));
    }

    [TestFact]
    public void Accumulator_OppositeDeltasCancelAndResetClearsRemainder()
    {
        var accumulator = new DockWheelSwitchAccumulator();
        AssertEx.Equal<int?>(null, accumulator.OnWheel(90, 0));
        AssertEx.Equal<int?>(null, accumulator.OnWheel(-90, 10));
        AssertEx.Equal<int?>(null, accumulator.OnWheel(90, 20));
        AssertEx.Equal<int?>(DockWheelSwitchPolicy.PreviousDesktop, accumulator.OnWheel(30, 30));

        accumulator.Reset();
        AssertEx.Equal<int?>(null, accumulator.OnWheel(90, 1000));
        accumulator.Reset();
        AssertEx.Equal<int?>(null, accumulator.OnWheel(90, 1010));
        AssertEx.Equal<int?>(DockWheelSwitchPolicy.PreviousDesktop, accumulator.OnWheel(30, 1020));
    }

    [TestFact]
    public void NativeInputStruct_MatchesWin32AbiSize()
    {
        var expectedSize = nint.Size == 8 ? 40 : 28;
        AssertEx.Equal(expectedSize, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    [TestFact]
    public void DockConfig_EnableWheelDesktopSwitchDefaultsToTrue()
    {
        AssertEx.True(new DockConfig().EnableWheelDesktopSwitch);
        AssertEx.True(new AppConfig().Dock.EnableWheelDesktopSwitch);
    }
}
