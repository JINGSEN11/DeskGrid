namespace DeskGrid.Core.Services;

/// <summary>
/// Coordinates deferred item-list refreshes for a desktop box window while an interactive
/// drag-and-drop or inline rename operation is in progress, coalescing any refresh requests
/// fired during the interaction (such as FileSystemWatcher or icon-cache invalidation events)
/// into a single refresh once all active guards complete.
/// </summary>
public sealed class BoxRefreshDeferralStateMachine
{
    public bool IsDragging { get; private set; }
    public bool IsRenaming { get; private set; }
    public bool IsDeferred => IsDragging || IsRenaming;
    public bool HasPendingRefresh { get; private set; }

    /// <summary>
    /// Attempts to start a refresh immediately. Returns <c>true</c> if no deferral guard is active
    /// (clearing any pending flag); returns <c>false</c> and records a pending refresh if a drag
    /// or inline rename is currently active.
    /// </summary>
    public bool TryBeginRefresh()
    {
        if (IsDeferred)
        {
            HasPendingRefresh = true;
            return false;
        }

        HasPendingRefresh = false;
        return true;
    }

    /// <summary>
    /// Marks that a refresh will be required once active deferral guards finish.
    /// </summary>
    public void MarkRefreshPending()
    {
        HasPendingRefresh = true;
    }

    public void BeginDrag()
    {
        if (!IsDeferred)
            HasPendingRefresh = false;

        IsDragging = true;
    }

    /// <summary>
    /// Ends an active drag operation. Returns <c>true</c> if a deferred refresh should now execute.
    /// </summary>
    public bool EndDrag()
    {
        IsDragging = false;
        return ConsumePendingRefreshIfReady();
    }

    public void BeginRename()
    {
        IsRenaming = true;
    }

    /// <summary>
    /// Ends an active inline rename operation. When <paramref name="forceRefresh"/> is <c>true</c>,
    /// marks a refresh as required (for example, to rebuild the visual tree after removing an
    /// inline editor) and returns <c>true</c> if no other deferral guard remains active.
    /// </summary>
    public bool EndRename(bool forceRefresh = false)
    {
        IsRenaming = false;
        if (forceRefresh)
            HasPendingRefresh = true;

        return ConsumePendingRefreshIfReady();
    }

    public void Reset()
    {
        IsDragging = false;
        IsRenaming = false;
        HasPendingRefresh = false;
    }

    private bool ConsumePendingRefreshIfReady()
    {
        if (IsDeferred || !HasPendingRefresh)
            return false;

        HasPendingRefresh = false;
        return true;
    }
}
