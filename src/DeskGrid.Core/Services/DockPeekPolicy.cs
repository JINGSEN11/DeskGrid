namespace DeskGrid.Core.Services;

/// <summary>
/// Pure policy for taskbar-style Aero Peek on hovered window-preview thumbnails.
/// </summary>
public static class DockPeekPolicy
{
    /// <summary>
    /// Rest time on a thumbnail before DWM peek kicks in (matches Windows' ~500ms taskbar peek delay).
    /// </summary>
    public const int PeekDelayMs = 500;

    /// <summary>
    /// Grace period when the pointer leaves a thumbnail so crossing the small gap to the next
    /// thumbnail keeps peek alive; re-entering another thumbnail within this window switches instantly.
    /// </summary>
    public const int PeekLeaveGraceMs = 150;

    public static bool CanStartPeek(
        nint targetWindowHandle,
        bool isAeroPeekEnabled,
        bool isPreviewPopupVisible) =>
        targetWindowHandle != 0 &&
        isAeroPeekEnabled &&
        isPreviewPopupVisible;
}
