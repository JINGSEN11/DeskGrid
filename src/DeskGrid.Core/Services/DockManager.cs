using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public sealed class DockManager
{
    private readonly AppConfig _config;
    private readonly ConfigService _configService;
    private readonly object _orderLock = new();
    private readonly List<string> _runningAppFifoOrder = [];
    private readonly Dictionary<string, List<nint>> _windowHandleFifoOrder = new(StringComparer.OrdinalIgnoreCase);

    public event EventHandler? DockChanged;

    public DockConfig Settings => _config.Dock;

    public DockManager(AppConfig config, ConfigService configService)
    {
        _config = config;
        _configService = configService;
    }

    public static string NormalizeAppKey(string? pathOrName)
    {
        if (string.IsNullOrWhiteSpace(pathOrName))
            return string.Empty;

        var trimmed = pathOrName.Trim().Trim('"');

        if (SystemShellCatalog.TryNormalizeShellPath(trimmed, out var shellPath))
            return SystemShellCatalog.BuildAppKey(shellPath);

        if (UwpAppIdentity.TryExtractAumidFromAppsFolderPath(trimmed, out var aumid))
            return UwpAppIdentity.BuildAppKey(aumid);

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            return trimmed.ToLowerInvariant();
        }

        if (Directory.Exists(trimmed))
            return "dir:" + Path.GetFullPath(trimmed).TrimEnd('\\', '/').ToLowerInvariant();

        var fileName = Path.GetFileNameWithoutExtension(trimmed);
        return string.IsNullOrWhiteSpace(fileName)
            ? trimmed.ToLowerInvariant()
            : fileName.ToLowerInvariant();
    }

    public static string ResolveRunningWindowAppKey(RunningWindowInfo window)
    {
        if (UwpAppIdentity.TryNormalizeAumid(window.AppUserModelId, out var aumid))
            return UwpAppIdentity.BuildAppKey(aumid);

        if (!string.IsNullOrWhiteSpace(window.AppKey) &&
            !UwpAppIdentity.IsApplicationFrameHostKey(window.AppKey))
        {
            return window.AppKey;
        }

        if (UwpAppIdentity.IsApplicationFrameHostPath(window.ExecutablePath))
        {
            return !string.IsNullOrWhiteSpace(window.Title)
                ? "uwp:" + window.Title.Trim().ToLowerInvariant()
                : $"uwp-hwnd:{window.Handle}";
        }

        return NormalizeAppKey(string.IsNullOrWhiteSpace(window.ExecutablePath) ? window.Title : window.ExecutablePath);
    }

    public DockSnapshot BuildSnapshot(IReadOnlyList<RunningWindowInfo> runningWindows)
    {
        var groupedRunning = runningWindows
            .GroupBy(ResolveRunningWindowAppKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        lock (_orderLock)
        {
            // Stabilize per-app window order in FIFO first-seen order so activating a window does not reorder multi-window popups
            var activeAppKeys = new HashSet<string>(groupedRunning.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var staleKey in _windowHandleFifoOrder.Keys.Where(k => !activeAppKeys.Contains(k)).ToList())
                _windowHandleFifoOrder.Remove(staleKey);

            foreach (var (key, rawWindows) in groupedRunning)
            {
                groupedRunning[key] = OrderWindowsFifoLocked(key, rawWindows);
            }

            var matchedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pinnedSlots = new List<DockSlotItem>(_config.Dock.PinnedItems.Count);

            foreach (var pinned in _config.Dock.PinnedItems)
            {
                var key = string.IsNullOrWhiteSpace(pinned.AppKey)
                    ? NormalizeAppKey(pinned.TargetPath)
                    : pinned.AppKey;

                List<RunningWindowInfo> windows = [];
                if (!string.IsNullOrWhiteSpace(key) && groupedRunning.TryGetValue(key, out var found))
                {
                    windows = found;
                    matchedKeys.Add(key);
                }

                var pinnedAumid = UwpAppIdentity.TryExtractAumidFromAppsFolderPath(pinned.TargetPath, out var parsedPinnedAumid)
                    ? parsedPinnedAumid
                    : windows.FirstOrDefault(w => !string.IsNullOrWhiteSpace(w.AppUserModelId))?.AppUserModelId;

                pinnedSlots.Add(new DockSlotItem
                {
                    Id = pinned.Id,
                    AppKey = key,
                    DisplayName = pinned.DisplayName,
                    TargetPath = pinned.TargetPath,
                    AppUserModelId = pinnedAumid,
                    Arguments = pinned.Arguments,
                    Kind = pinned.Kind,
                    IsPinned = true,
                    IsActive = windows.Any(w => w.IsActive),
                    RunningWindows = windows
                });
            }

            // Collect currently active unpinned running app keys
            var currentRunningOnlyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, windows) in groupedRunning)
            {
                if (!matchedKeys.Contains(key) && windows.Count > 0)
                    currentRunningOnlyKeys.Add(key);
            }

            // Maintain strict FIFO order: remove closed or newly pinned apps, append newly opened apps to the tail
            _runningAppFifoOrder.RemoveAll(k => !currentRunningOnlyKeys.Contains(k));
            foreach (var (key, windows) in groupedRunning)
            {
                if (!matchedKeys.Contains(key) && windows.Count > 0 &&
                    !_runningAppFifoOrder.Contains(key, StringComparer.OrdinalIgnoreCase))
                {
                    _runningAppFifoOrder.Add(key);
                }
            }

            var runningOnlySlots = new List<DockSlotItem>(_runningAppFifoOrder.Count);
            foreach (var key in _runningAppFifoOrder)
            {
                if (!groupedRunning.TryGetValue(key, out var windows) || windows.Count == 0)
                    continue;

                var first = windows[0];
                var resolvedAumid = windows
                    .Select(w => UwpAppIdentity.TryNormalizeAumid(w.AppUserModelId, out var a) ? a : null)
                    .FirstOrDefault(a => !string.IsNullOrEmpty(a));
                var displayName = !string.IsNullOrWhiteSpace(first.ProcessName) &&
                                  !UwpAppIdentity.IsApplicationFrameHostKey(first.ProcessName)
                    ? first.ProcessName
                    : first.Title;
                var targetPath = !string.IsNullOrEmpty(resolvedAumid)
                    ? UwpAppIdentity.BuildAppsFolderPath(resolvedAumid)
                    : (UwpAppIdentity.IsApplicationFrameHostPath(first.ExecutablePath)
                        ? string.Empty
                        : first.ExecutablePath);

                runningOnlySlots.Add(new DockSlotItem
                {
                    Id = "run:" + key,
                    AppKey = key,
                    DisplayName = displayName,
                    TargetPath = targetPath,
                    AppUserModelId = resolvedAumid,
                    Kind = BoxItemKind.Application,
                    IsPinned = false,
                    IsActive = windows.Any(w => w.IsActive),
                    RunningWindows = windows
                });
            }

            return new DockSnapshot(pinnedSlots, runningOnlySlots);
        }
    }

    private List<RunningWindowInfo> OrderWindowsFifoLocked(string appKey, List<RunningWindowInfo> currentWindows)
    {
        if (!_windowHandleFifoOrder.TryGetValue(appKey, out var order))
        {
            order = [];
            _windowHandleFifoOrder[appKey] = order;
        }

        var byHandle = new Dictionary<nint, RunningWindowInfo>(currentWindows.Count);
        foreach (var w in currentWindows)
            byHandle.TryAdd(w.Handle, w);

        order.RemoveAll(h => !byHandle.ContainsKey(h));
        foreach (var w in currentWindows)
        {
            if (!order.Contains(w.Handle))
                order.Add(w.Handle);
        }

        var ordered = new List<RunningWindowInfo>(order.Count);
        foreach (var h in order)
        {
            if (byHandle.TryGetValue(h, out var info))
                ordered.Add(info);
        }
        return ordered;
    }

    public static DockClickDecision DecideClickAction(DockSlotItem slot)
    {
        if (slot.RunningWindows.Count == 0)
            return new DockClickDecision(DockClickActionKind.Launch);

        if (slot.RunningWindows.Count > 1)
            return new DockClickDecision(DockClickActionKind.ShowWindowListPopup);

        var single = slot.RunningWindows[0];
        if (single.IsActive && !single.IsMinimized)
            return new DockClickDecision(DockClickActionKind.MinimizeWindow, single.Handle);

        return new DockClickDecision(DockClickActionKind.ActivateWindow, single.Handle);
    }

    /// <summary>
    /// Primary-window click semantics for a multi-window app when its hover-opened preview is already
    /// visible: mirror the single-window toggle — minimize when one of its windows is foreground,
    /// otherwise bring forward the most relevant (first non-minimized) window.
    /// </summary>
    public static DockClickDecision DecidePrimaryWindowAction(DockSlotItem slot)
    {
        if (slot.RunningWindows.Count == 0)
            return new DockClickDecision(DockClickActionKind.Launch);

        var active = slot.RunningWindows.FirstOrDefault(w => w.IsActive && !w.IsMinimized);
        if (active is not null)
            return new DockClickDecision(DockClickActionKind.MinimizeWindow, active.Handle);

        var target = slot.RunningWindows.FirstOrDefault(w => !w.IsMinimized) ?? slot.RunningWindows[0];
        return new DockClickDecision(DockClickActionKind.ActivateWindow, target.Handle);
    }

    public bool PinItem(string targetPath, string? displayName = null, string? resolvedExecutablePath = null)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return false;

        var normalizedPath = BoxManager.CleanTargetPath(targetPath);
        if (string.IsNullOrWhiteSpace(normalizedPath))
            return false;

        var pathKey = BoxManager.NormalizeTargetPathForComparison(normalizedPath);
        var keySource = !string.IsNullOrWhiteSpace(resolvedExecutablePath) ? resolvedExecutablePath : normalizedPath;
        var appKey = NormalizeAppKey(keySource);

        if (_config.Dock.PinnedItems.Any(p =>
                string.Equals(BoxManager.NormalizeTargetPathForComparison(p.TargetPath), pathKey, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(appKey) && string.Equals(p.AppKey, appKey, StringComparison.OrdinalIgnoreCase))))
        {
            return false;
        }

        var kind = BoxManager.DetectItemKind(normalizedPath);
        var name = !string.IsNullOrWhiteSpace(displayName)
            ? displayName.Trim()
            : BoxManager.DeriveDisplayName(normalizedPath, kind);

        _config.Dock.PinnedItems.Add(new DockPinnedItem
        {
            Id = Guid.NewGuid().ToString("N"),
            DisplayName = name,
            TargetPath = normalizedPath,
            AppKey = appKey,
            Kind = kind
        });

        SaveAndNotify();
        return true;
    }

    public bool UnpinItem(string pinnedId)
    {
        var removed = _config.Dock.PinnedItems.RemoveAll(p => string.Equals(p.Id, pinnedId, StringComparison.Ordinal)) > 0;
        if (removed)
            SaveAndNotify();
        return removed;
    }

    public bool ReorderPinnedItem(int oldIndex, int newIndex)
    {
        lock (_orderLock)
        {
            var list = _config.Dock.PinnedItems;
            if (oldIndex < 0 || oldIndex >= list.Count || newIndex < 0 || newIndex >= list.Count || oldIndex == newIndex)
                return false;

            var item = list[oldIndex];
            list.RemoveAt(oldIndex);
            list.Insert(newIndex, item);
        }

        SaveAndNotify();
        return true;
    }

    public bool MovePinnedItem(int fromIndex, int toIndex) =>
        ReorderPinnedItem(fromIndex, toIndex);

    private void SaveAndNotify()
    {
        _configService.Save(_config);
        DockChanged?.Invoke(this, EventArgs.Empty);
    }
}
