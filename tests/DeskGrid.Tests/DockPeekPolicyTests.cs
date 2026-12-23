using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public sealed class DockPeekPolicyTests
{
    [TestFact]
    public void DockPeekPolicy_RequiresTargetWindowSystemSettingAndVisiblePopup()
    {
        AssertEx.Equal(500, DockPeekPolicy.PeekDelayMs);
        AssertEx.Equal(150, DockPeekPolicy.PeekLeaveGraceMs);

        AssertEx.True(DockPeekPolicy.CanStartPeek((nint)1234, isAeroPeekEnabled: true, isPreviewPopupVisible: true));
        AssertEx.False(DockPeekPolicy.CanStartPeek(0, isAeroPeekEnabled: true, isPreviewPopupVisible: true));
        AssertEx.False(DockPeekPolicy.CanStartPeek((nint)1234, isAeroPeekEnabled: false, isPreviewPopupVisible: true));
        AssertEx.False(DockPeekPolicy.CanStartPeek((nint)1234, isAeroPeekEnabled: true, isPreviewPopupVisible: false));
    }
}
