using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

/// <summary>
/// Owns the Start panel's application list (independent of the Dock's pinned items):
/// add / remove / reorder, persisted through ConfigService.
/// </summary>
public sealed class StartMenuManager
{
    private readonly AppConfig _config;
    private readonly ConfigService _configService;
    private readonly object _sync = new();

    public event EventHandler? Changed;

    public IReadOnlyList<StartMenuItem> Items => _config.StartMenu.Items;

    public StartMenuManager(AppConfig config, ConfigService configService)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _configService = configService ?? throw new ArgumentNullException(nameof(configService));
        _config.StartMenu ??= new StartMenuConfig();
        _config.StartMenu.Items ??= [];
    }

    public bool Contains(string? targetPath)
    {
        var key = BoxManager.NormalizeTargetPathForComparison(targetPath);
        if (string.IsNullOrEmpty(key))
            return false;

        lock (_sync)
        {
            return _config.StartMenu.Items.Any(i =>
                string.Equals(BoxManager.NormalizeTargetPathForComparison(i.TargetPath), key, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Adds a new application to the Start panel. Returns false when the path is invalid or already present.
    /// </summary>
    public bool AddItem(
        string targetPath,
        string? displayName = null,
        string? arguments = null,
        BoxItemKind? kind = null)
    {
        var cleaned = BoxManager.CleanTargetPath(targetPath);
        if (string.IsNullOrWhiteSpace(cleaned))
            return false;

        var key = BoxManager.NormalizeTargetPathForComparison(cleaned);
        if (string.IsNullOrEmpty(key))
            return false;

        lock (_sync)
        {
            var items = _config.StartMenu.Items;
            if (items.Any(i =>
                    string.Equals(BoxManager.NormalizeTargetPathForComparison(i.TargetPath), key, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            var itemKind = kind ?? BoxManager.DetectItemKind(cleaned);
            var name = !string.IsNullOrWhiteSpace(displayName)
                ? displayName.Trim()
                : BoxManager.DeriveDisplayName(cleaned, itemKind);

            items.Add(new StartMenuItem
            {
                Id = Guid.NewGuid().ToString("N"),
                DisplayName = name,
                TargetPath = cleaned,
                Arguments = arguments,
                AppKey = DockManager.NormalizeAppKey(cleaned),
                Kind = itemKind
            });
        }

        SaveAndNotify();
        return true;
    }

    public bool RemoveItem(string itemId)
    {
        bool removed;
        lock (_sync)
        {
            removed = _config.StartMenu.Items.RemoveAll(i => string.Equals(i.Id, itemId, StringComparison.Ordinal)) > 0;
        }

        if (removed)
            SaveAndNotify();
        return removed;
    }

    /// <summary>
    /// Moves the item at <paramref name="oldIndex"/> so that it ends up at <paramref name="newIndex"/>
    /// in the resulting list (0 .. Count-1).
    /// </summary>
    public bool MoveItem(int oldIndex, int newIndex)
    {
        bool moved = false;
        lock (_sync)
        {
            var items = _config.StartMenu.Items;
            if (oldIndex < 0 || oldIndex >= items.Count)
                return false;

            newIndex = Math.Clamp(newIndex, 0, items.Count - 1);
            if (oldIndex == newIndex)
                return false;

            var item = items[oldIndex];
            items.RemoveAt(oldIndex);
            items.Insert(newIndex, item);
            moved = true;
        }

        if (moved)
            SaveAndNotify();
        return moved;
    }

    private void SaveAndNotify()
    {
        _configService.Save(_config);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
