using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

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
    public void DockConfig_EnableWheelDesktopSwitchDefaultsToTrue()
    {
        AssertEx.True(new DockConfig().EnableWheelDesktopSwitch);
        AssertEx.True(new AppConfig().Dock.EnableWheelDesktopSwitch);
    }
}
