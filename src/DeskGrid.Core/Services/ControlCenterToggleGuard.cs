using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public enum ControlCenterToggleAction
{
    Open,
    Close,
    IgnoreDebounced
}

public readonly record struct DipRect(double Left, double Top, double Right, double Bottom)
{
    public double Width => Math.Max(0.0, Right - Left);
    public double Height => Math.Max(0.0, Bottom - Top);
    public double CenterX => (Left + Right) * 0.5;
    public double CenterY => (Top + Bottom) * 0.5;
}

/// <summary>
/// Pure policy helpers for ControlCenterWindow focus-loss toggle interlock (250ms debounce)
/// and DPI-converted DIP placement relative to the Dock bar.
/// </summary>
public static class ControlCenterToggleGuard
{
    public const double DefaultDeactivateDebounceMs = 250.0;

    public static ControlCenterToggleAction DecideToggle(
        bool isCurrentlyVisible,
        DateTime lastDeactivatedUtc,
        DateTime nowUtc,
        double debounceMs = DefaultDeactivateDebounceMs)
    {
        if (isCurrentlyVisible)
            return ControlCenterToggleAction.Close;

        if (lastDeactivatedUtc != DateTime.MinValue)
        {
            var elapsedMs = (nowUtc - lastDeactivatedUtc).TotalMilliseconds;
            if (elapsedMs >= 0.0 && elapsedMs < debounceMs)
                return ControlCenterToggleAction.IgnoreDebounced;
        }

        return ControlCenterToggleAction.Open;
    }

    /// <summary>
    /// Computes clamped WPF logical (DIP) coordinates for ControlCenterWindow anchored to the Dock
    /// across all 4 screen edges after physical-to-DIP conversion via TransformFromDevice.
    /// </summary>
    public static (double Left, double Top) ComputeAnchoredDipPosition(
        DipRect workAreaDip,
        DipRect dockPillDip,
        DipRect anchorButtonDip,
        DockEdge dockEdge,
        double popupWidthDip,
        double popupHeightDip,
        double marginDip = 8.0,
        double gapDip = 10.0)
    {
        var safeW = double.IsFinite(popupWidthDip) && popupWidthDip > 0 ? popupWidthDip : 276.0;
        var safeH = double.IsFinite(popupHeightDip) && popupHeightDip > 0 ? popupHeightDip : 320.0;

        var minLeft = workAreaDip.Left + marginDip;
        var maxLeft = Math.Max(minLeft, workAreaDip.Right - safeW - marginDip);
        var minTop = workAreaDip.Top + marginDip;
        var maxTop = Math.Max(minTop, workAreaDip.Bottom - safeH - marginDip);

        double desiredLeft;
        double desiredTop;

        switch (dockEdge)
        {
            case DockEdge.Top:
                desiredLeft = anchorButtonDip.Right - safeW;
                desiredTop = dockPillDip.Bottom + gapDip;
                break;

            case DockEdge.Left:
                desiredLeft = dockPillDip.Right + gapDip;
                desiredTop = anchorButtonDip.CenterY - safeH * 0.5;
                break;

            case DockEdge.Right:
                desiredLeft = dockPillDip.Left - safeW - gapDip;
                desiredTop = anchorButtonDip.CenterY - safeH * 0.5;
                break;

            case DockEdge.Bottom:
            default:
                desiredLeft = anchorButtonDip.Right - safeW;
                desiredTop = dockPillDip.Top - safeH - gapDip;
                break;
        }

        return (
            Math.Round(Math.Clamp(desiredLeft, minLeft, maxLeft)),
            Math.Round(Math.Clamp(desiredTop, minTop, maxTop)));
    }
}
