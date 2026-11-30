using DeskGrid.Core.Abstractions;

namespace DeskGrid.Core.Services;

/// <summary>
/// Coordinates early restoration of the persisted "Hide Native Desktop Icons" preference on startup / autostart.
/// Attempts an immediate synchronous hide when SHELLDLL_DefView / SysListView32 is already available,
/// and otherwise retries asynchronously at a short interval (default 300ms, up to 5s) until Explorer is ready.
/// </summary>
public static class NativeIconRestoreCoordinator
{
    public const int DefaultRetryIntervalMs = 300;
    public const int DefaultMaxWaitMs = 5000;

    /// <summary>
    /// Attempts once to hide native desktop icons immediately if the desktop shell ListView is ready.
    /// Returns true once icons are confirmed hidden.
    /// </summary>
    public static bool TryHideImmediately(INativeDesktopIconService iconService)
    {
        ArgumentNullException.ThrowIfNull(iconService);
        if (!iconService.IsDesktopShellReady())
            return false;

        return !iconService.SetIconsVisible(false);
    }

    /// <summary>
    /// Polls until the desktop shell becomes ready and hides native desktop icons,
    /// stopping early once hidden, when <paramref name="shouldStillHide"/> returns false,
    /// when cancelled, or when <paramref name="maxWaitMs"/> elapses.
    /// </summary>
    public static async Task<bool> EnsureHiddenWithRetryAsync(
        INativeDesktopIconService iconService,
        Func<bool> shouldStillHide,
        int retryIntervalMs = DefaultRetryIntervalMs,
        int maxWaitMs = DefaultMaxWaitMs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(iconService);
        ArgumentNullException.ThrowIfNull(shouldStillHide);

        if (!shouldStillHide() || cancellationToken.IsCancellationRequested)
            return false;

        if (TryHideImmediately(iconService))
            return true;

        var safeInterval = Math.Max(10, retryIntervalMs);
        var safeMaxWait = Math.Max(0, maxWaitMs);
        var deadlineTick = Environment.TickCount64 + safeMaxWait;

        while (!cancellationToken.IsCancellationRequested &&
               shouldStillHide() &&
               Environment.TickCount64 < deadlineTick)
        {
            var remaining = (int)Math.Max(1, deadlineTick - Environment.TickCount64);
            var delayMs = Math.Min(safeInterval, remaining);
            try
            {
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            if (cancellationToken.IsCancellationRequested || !shouldStillHide())
                return false;

            if (TryHideImmediately(iconService))
                return true;
        }

        return false;
    }
}
