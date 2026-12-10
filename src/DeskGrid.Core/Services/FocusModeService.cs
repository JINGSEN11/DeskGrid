namespace DeskGrid.Core.Services;

/// <summary>
/// Captures element visibility states right before entering Focus Mode so exiting Focus Mode
/// restores strictly the elements that were originally visible.
/// </summary>
public sealed record FocusModeSnapshot(
    bool WereDesktopIconsVisible,
    bool WasTaskbarVisible,
    bool WereGridsVisible);

public sealed record FocusModeRestorePlan(
    bool RestoreDesktopIcons,
    bool RestoreTaskbar,
    bool RestoreGrids);

/// <summary>
/// Coordinates DeskGrid Focus Mode ("一键净面") with strict snapshot/restore semantics.
/// </summary>
public sealed class FocusModeService
{
    private FocusModeSnapshot? _snapshot;

    public bool IsFocusModeActive { get; private set; }
    public FocusModeSnapshot? CurrentSnapshot => _snapshot;

    public FocusModeSnapshot EnterFocusMode(
        bool areDesktopIconsVisible,
        bool isTaskbarVisible,
        bool areGridsVisible)
    {
        if (IsFocusModeActive && _snapshot is not null)
            return _snapshot;

        _snapshot = new FocusModeSnapshot(
            WereDesktopIconsVisible: areDesktopIconsVisible,
            WasTaskbarVisible: isTaskbarVisible,
            WereGridsVisible: areGridsVisible);
        IsFocusModeActive = true;
        return _snapshot;
    }

    public FocusModeRestorePlan ExitFocusMode()
    {
        if (!IsFocusModeActive || _snapshot is null)
        {
            IsFocusModeActive = false;
            _snapshot = null;
            return new FocusModeRestorePlan(false, false, false);
        }

        var snap = _snapshot;
        _snapshot = null;
        IsFocusModeActive = false;

        return new FocusModeRestorePlan(
            RestoreDesktopIcons: snap.WereDesktopIconsVisible,
            RestoreTaskbar: snap.WasTaskbarVisible,
            RestoreGrids: snap.WereGridsVisible);
    }

    public void Reset()
    {
        _snapshot = null;
        IsFocusModeActive = false;
    }
}
