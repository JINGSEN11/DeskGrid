using System.Linq;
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

    public IReadOnlyList<StartMenuCategory> Categories => _config.StartMenu.Categories;

    /// <summary>Upper bound for a category display name (trimmed and clamped by the manager).</summary>
    public const int MaxCategoryNameLength = 12;

    /// <summary>Upper bound for an application display name set through the panel's rename action.</summary>
    public const int MaxItemNameLength = 32;

    public StartMenuManager(AppConfig config, ConfigService configService)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _configService = configService ?? throw new ArgumentNullException(nameof(configService));
        _config.StartMenu ??= new StartMenuConfig();
        _config.StartMenu.Items ??= [];
        _config.StartMenu.Categories ??= [];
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
    /// Renames an item's display name (trimmed and clamped to <see cref="MaxItemNameLength"/>).
    /// Returns false for blank names, unknown ids, or an unchanged name.
    /// </summary>
    public bool RenameItem(string itemId, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        var cleaned = name.Trim();
        if (cleaned.Length > MaxItemNameLength)
            cleaned = cleaned[..MaxItemNameLength];

        bool renamed = false;
        lock (_sync)
        {
            var item = _config.StartMenu.Items.FirstOrDefault(i => string.Equals(i.Id, itemId, StringComparison.Ordinal));
            if (item is null || string.Equals(item.DisplayName, cleaned, StringComparison.Ordinal))
                return false;

            item.DisplayName = cleaned;
            renamed = true;
        }

        if (renamed)
            SaveAndNotify();
        return renamed;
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

    // ===================================================================== Categories

    /// <summary>
    /// Adds a user-defined category tab. Returns null when the name is empty or the
    /// category limit (<see cref="StartMenuConfig.MaxCategoryCount"/>) is reached.
    /// </summary>
    public StartMenuCategory? AddCategory(string name)
    {
        var cleaned = NormalizeCategoryName(name);
        if (cleaned is null)
            return null;

        StartMenuCategory category;
        lock (_sync)
        {
            var categories = _config.StartMenu.Categories;
            if (categories.Count >= StartMenuConfig.MaxCategoryCount)
                return null;

            category = new StartMenuCategory { Name = cleaned };
            categories.Add(category);
        }

        SaveAndNotify();
        return category;
    }

    public bool RenameCategory(string categoryId, string name)
    {
        var cleaned = NormalizeCategoryName(name);
        if (cleaned is null)
            return false;

        bool renamed;
        lock (_sync)
        {
            var category = _config.StartMenu.Categories.FirstOrDefault(c => c.Id == categoryId);
            if (category is null || string.Equals(category.Name, cleaned, StringComparison.Ordinal))
                return false;
            category.Name = cleaned;
            renamed = true;
        }

        if (renamed)
            SaveAndNotify();
        return renamed;
    }

    /// <summary>
    /// Removes a category; every item that referenced it falls back to the "Apps" tab
    /// (its <see cref="StartMenuItem.CategoryId"/> becomes null).
    /// </summary>
    public bool MoveCategory(int oldIndex, int newIndex)
    {
        bool moved = false;
        lock (_sync)
        {
            var categories = _config.StartMenu.Categories;
            if (oldIndex < 0 || oldIndex >= categories.Count)
                return false;

            newIndex = Math.Clamp(newIndex, 0, categories.Count - 1);
            if (oldIndex == newIndex)
                return false;

            var category = categories[oldIndex];
            categories.RemoveAt(oldIndex);
            categories.Insert(newIndex, category);
            moved = true;
        }

        if (moved)
            SaveAndNotify();
        return moved;
    }

    /// <summary>
    /// Removes a category and returns a snapshot that can be passed to
    /// <see cref="RestoreCategory"/> to undo the removal.
    /// </summary>
    public CategoryRemovalSnapshot? RemoveCategoryWithSnapshot(string categoryId)
    {
        CategoryRemovalSnapshot? snapshot = null;
        lock (_sync)
        {
            var categories = _config.StartMenu.Categories;
            var index = categories.FindIndex(c => c.Id == categoryId);
            if (index < 0)
                return null;

            var category = categories[index];
            var affectedItemIds = new List<string>();
            foreach (var item in _config.StartMenu.Items)
            {
                if (item.CategoryId == categoryId)
                {
                    affectedItemIds.Add(item.Id);
                    item.CategoryId = null;
                }
            }

            categories.RemoveAt(index);
            snapshot = new CategoryRemovalSnapshot
            {
                CategoryId = category.Id,
                Name = category.Name,
                Index = index,
                AffectedItemIds = affectedItemIds
            };
        }

        SaveAndNotify();
        return snapshot;
    }

    /// <summary>
    /// Undoes a category removal: re-inserts the category at its original position and returns
    /// the items that are still uncategorized to it. Fails when the category already exists or
    /// the category limit is reached again.
    /// </summary>
    public bool RestoreCategory(CategoryRemovalSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        bool restored = false;
        lock (_sync)
        {
            var categories = _config.StartMenu.Categories;
            if (categories.Any(c => c.Id == snapshot.CategoryId))
                return false;
            if (categories.Count >= StartMenuConfig.MaxCategoryCount)
                return false;

            var category = new StartMenuCategory
            {
                Id = snapshot.CategoryId,
                Name = snapshot.Name
            };
            categories.Insert(Math.Clamp(snapshot.Index, 0, categories.Count), category);

            var affected = new HashSet<string>(snapshot.AffectedItemIds, StringComparer.Ordinal);
            foreach (var item in _config.StartMenu.Items)
            {
                if (affected.Contains(item.Id) && string.IsNullOrWhiteSpace(item.CategoryId))
                    item.CategoryId = snapshot.CategoryId;
            }
            restored = true;
        }

        if (restored)
            SaveAndNotify();
        return restored;
    }

    /// <summary>
    /// Removes a category; every item that referenced it falls back to the "Apps" tab
    /// (its <see cref="StartMenuItem.CategoryId"/> becomes null).
    /// </summary>
    public bool RemoveCategory(string categoryId) =>
        RemoveCategoryWithSnapshot(categoryId) is not null;

    /// <summary>
    /// Assigns an item to a category tab, or back to the "Apps" tab when
    /// <paramref name="categoryId"/> is null. Returns false for unknown ids.
    /// </summary>
    public bool MoveItemToCategory(string itemId, string? categoryId)
    {
        var normalizedCategoryId = string.IsNullOrWhiteSpace(categoryId) ? null : categoryId;

        lock (_sync)
        {
            if (normalizedCategoryId is not null &&
                !_config.StartMenu.Categories.Any(c => c.Id == normalizedCategoryId))
            {
                return false;
            }

            var item = _config.StartMenu.Items.FirstOrDefault(i => i.Id == itemId);
            if (item is null)
                return false;

            var currentCategoryId = string.IsNullOrWhiteSpace(item.CategoryId) ? null : item.CategoryId;
            if (string.Equals(currentCategoryId, normalizedCategoryId, StringComparison.Ordinal))
                return false;

            item.CategoryId = normalizedCategoryId;
        }

        SaveAndNotify();
        return true;
    }

    /// <summary>
    /// Moves an item within one category view: <paramref name="oldLocalIndex"/> and
    /// <paramref name="newLocalIndex"/> index into the items of <paramref name="categoryId"/>
    /// (null = the "Apps" tab, items without a category). The item keeps its relative
    /// position against items of other categories.
    /// </summary>
    public bool MoveItemWithinCategory(int oldLocalIndex, int newLocalIndex, string? categoryId)
    {
        bool moved = false;
        lock (_sync)
        {
            var items = _config.StartMenu.Items;
            var globals = new List<int>();
            for (var i = 0; i < items.Count; i++)
            {
                if (MatchesCategory(items[i], categoryId))
                    globals.Add(i);
            }

            if (oldLocalIndex < 0 || oldLocalIndex >= globals.Count)
                return false;

            newLocalIndex = Math.Clamp(newLocalIndex, 0, globals.Count - 1);
            if (oldLocalIndex == newLocalIndex)
                return false;

            var item = items[globals[oldLocalIndex]];
            items.Remove(item);

            // Recompute the category-local global indexes after the removal.
            var globalsAfter = new List<int>();
            for (var i = 0; i < items.Count; i++)
            {
                if (MatchesCategory(items[i], categoryId))
                    globalsAfter.Add(i);
            }

            int insertAt;
            if (newLocalIndex < globalsAfter.Count)
                insertAt = globalsAfter[newLocalIndex]; // land right before that item
            else
                insertAt = globalsAfter.Count > 0 ? globalsAfter[^1] + 1 : items.Count;

            items.Insert(insertAt, item);
            moved = true;
        }

        if (moved)
            SaveAndNotify();
        return moved;
    }

    private static bool MatchesCategory(StartMenuItem item, string? categoryId) =>
        string.IsNullOrWhiteSpace(categoryId)
            ? string.IsNullOrWhiteSpace(item.CategoryId)
            : string.Equals(item.CategoryId, categoryId, StringComparison.Ordinal);

    private static string? NormalizeCategoryName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var trimmed = name.Trim();
        return trimmed.Length > MaxCategoryNameLength ? trimmed[..MaxCategoryNameLength] : trimmed;
    }

    private void SaveAndNotify()
    {
        _configService.Save(_config);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Snapshot of a removed Start menu category, used to undo the deletion.</summary>
public sealed class CategoryRemovalSnapshot
{
    public required string CategoryId { get; init; }
    public required string Name { get; init; }
    /// <summary>Original position in the category list.</summary>
    public required int Index { get; init; }
    /// <summary>Items that belonged to the category when it was removed.</summary>
    public required List<string> AffectedItemIds { get; init; }
}
