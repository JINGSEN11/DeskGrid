using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public enum DockHoverEnterActionKind
{
    None,
    CancelCloseOnly,
    ScheduleOpen,
    ScheduleSwitch
}

public readonly record struct DockHoverEnterDecision(
    DockHoverEnterActionKind Action,
    int DelayMs,
    bool CancelCloseTimer,
    bool CancelPendingOpen);

public enum DockSlotPreviewClickActionKind
{
    ExecuteStandardClickAndDismissPreview,
    OpenOrSwitchPreviewImmediately,
    CollapseActivePreview,
    DismissHoverPreviewAndActivatePrimary
}

/// <summary>
/// Pure timing and interaction policy for Dock hover window-preview popups:
/// - 400ms hover debounce when opening from idle (matches Windows' ~400ms taskbar thumbnail hover delay)
/// - 75ms fast switch when sliding horizontally across running apps while a preview is open
/// - 180ms grace period on leave so the pointer can cross the gap between Dock and preview popup
/// - Plain-text tooltip suppression for running apps (both single-window and multi-window)
/// </summary>
public static class DockPreviewHoverPolicy
{
    public const int HoverOpenDelayMs = 400;
    public const int HoverSwitchDelayMs = 75;
    public const int HoverCloseGraceDelayMs = 180;

    /// <summary>
    /// Running apps (1 or more windows) show the hover preview popup instead of a duplicate plain-text tooltip.
    /// Non-running pinned apps keep their plain-text name tooltip.
    /// </summary>
    public static bool ShouldShowPlainTooltip(DockSlotItem? slot) =>
        slot is not null && !slot.IsRunning;

    /// <summary>
    /// Both single-window and multi-window running apps support hover preview.
    /// </summary>
    public static bool CanShowHoverPreview(DockSlotItem? slot) =>
        slot is { IsRunning: true, RunningCount: > 0 };

    public static DockHoverEnterDecision DecideHoverEnter(
        DockSlotItem? hoveredSlot,
        string? activePopupSlotId,
        string? suppressedHoverSlotId,
        bool isBlockedByOverlayOrDrag)
    {
        if (isBlockedByOverlayOrDrag)
        {
            return new DockHoverEnterDecision(
                DockHoverEnterActionKind.None,
                DelayMs: 0,
                CancelCloseTimer: false,
                CancelPendingOpen: true);
        }

        if (!CanShowHoverPreview(hoveredSlot))
        {
            // Entering a non-running slot stops any pending open, while letting any active close grace timer finish.
            return new DockHoverEnterDecision(
                DockHoverEnterActionKind.None,
                DelayMs: 0,
                CancelCloseTimer: false,
                CancelPendingOpen: true);
        }

        var slotId = hoveredSlot!.Id;
        var hasActivePopup = !string.IsNullOrEmpty(activePopupSlotId);

        if (hasActivePopup && string.Equals(activePopupSlotId, slotId, StringComparison.Ordinal))
        {
            // Pointer moved back onto the active popup's anchor tile: keep popup open without re-triggering.
            return new DockHoverEnterDecision(
                DockHoverEnterActionKind.CancelCloseOnly,
                DelayMs: 0,
                CancelCloseTimer: true,
                CancelPendingOpen: true);
        }

        if (!string.IsNullOrEmpty(suppressedHoverSlotId) &&
            string.Equals(suppressedHoverSlotId, slotId, StringComparison.Ordinal))
        {
            return new DockHoverEnterDecision(
                DockHoverEnterActionKind.None,
                DelayMs: 0,
                CancelCloseTimer: false,
                CancelPendingOpen: true);
        }

        if (hasActivePopup)
        {
            // Fast switch when sliding from one running app to another while preview is already open.
            return new DockHoverEnterDecision(
                DockHoverEnterActionKind.ScheduleSwitch,
                DelayMs: HoverSwitchDelayMs,
                CancelCloseTimer: true,
                CancelPendingOpen: true);
        }

        return new DockHoverEnterDecision(
            DockHoverEnterActionKind.ScheduleOpen,
            DelayMs: HoverOpenDelayMs,
            CancelCloseTimer: false,
            CancelPendingOpen: true);
    }

    public static bool ShouldStartCloseGraceOnTileLeave(bool hasActivePopup, bool isPointerOverPopup) =>
        hasActivePopup && !isPointerOverPopup;

    public static bool ShouldStartCloseGraceOnPopupLeave(bool hasActivePopup, bool isPointerOverActiveAnchor) =>
        hasActivePopup && !isPointerOverActiveAnchor;

    public static bool ShouldDismissOnCloseGraceElapsed(
        bool hasActivePopup,
        bool isPointerOverPopup,
        bool isPointerOverActiveAnchor,
        bool hasPendingSwitch) =>
        hasActivePopup && !isPointerOverPopup && !isPointerOverActiveAnchor && !hasPendingSwitch;

    public static DockSlotPreviewClickActionKind DecideClickPreviewAction(
        DockSlotItem slot,
        string? activePopupSlotId,
        bool activePopupOpenedByClick = false)
    {
        var standardDecision = DockManager.DecideClickAction(slot);
        if (standardDecision.Action != DockClickActionKind.ShowWindowListPopup)
            return DockSlotPreviewClickActionKind.ExecuteStandardClickAndDismissPreview;

        if (!string.IsNullOrEmpty(activePopupSlotId) &&
            string.Equals(activePopupSlotId, slot.Id, StringComparison.Ordinal))
        {
            // Only a preview the user explicitly opened by clicking should toggle closed on the next click.
            // A hover-opened preview must not swallow the click: activate/minimize the app as a normal click would.
            return activePopupOpenedByClick
                ? DockSlotPreviewClickActionKind.CollapseActivePreview
                : DockSlotPreviewClickActionKind.DismissHoverPreviewAndActivatePrimary;
        }

        return DockSlotPreviewClickActionKind.OpenOrSwitchPreviewImmediately;
    }
}
