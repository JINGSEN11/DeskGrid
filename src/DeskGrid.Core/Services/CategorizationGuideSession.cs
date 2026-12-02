using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public sealed class CategorizationGuideItem
{
    public DesktopScanEntry Entry { get; }
    public string NormalizedPath { get; }
    public string DisplayTitle { get; }
    public bool IsChecked { get; internal set; }

    internal CategorizationGuideItem(DesktopScanEntry entry, string normalizedPath, bool isChecked)
    {
        Entry = entry;
        NormalizedPath = normalizedPath;
        DisplayTitle = CategorizationGuideSession.GetSimplifiedDisplayName(entry);
        IsChecked = isChecked;
    }
}

public sealed class CategorizationGuideGroup
{
    private readonly List<CategorizationGuideItem> _items;

    public DesktopCategory Category { get; }
    public string DefaultTitle { get; }
    public string CustomTitle { get; internal set; }
    public bool IsSelected { get; internal set; }
    public IReadOnlyList<CategorizationGuideItem> Items => _items;
    public int TotalCount => _items.Count;
    public int SelectedCount => _items.Count(i => i.IsChecked);

    internal CategorizationGuideGroup(
        DesktopCategory category,
        string defaultTitle,
        List<CategorizationGuideItem> items)
    {
        Category = category;
        DefaultTitle = defaultTitle;
        CustomTitle = defaultTitle;
        _items = items;
        IsSelected = items.Any(i => i.IsChecked);
    }

    internal List<CategorizationGuideItem> MutableItems => _items;

    public string GetEffectiveTitle() =>
        string.IsNullOrWhiteSpace(CustomTitle) ? DefaultTitle : CustomTitle.Trim();
}

public sealed record CategorizationAddCandidate(
    DesktopScanEntry Entry,
    string NormalizedPath,
    DesktopCategory? SourceCategory,
    string? SourceGroupTitle,
    bool IsUnassignedOrUnchecked);

public sealed record CategorizationMigrationResult(
    bool Succeeded,
    DesktopCategory? MigratedFromCategory);

/// <summary>
/// Manages interactive item-level selection, zero-count auto-uncheck, and deduplicated cross-category
/// migration for the Desktop Categorization Guide dialog.
/// </summary>
public sealed class CategorizationGuideSession
{
    private readonly List<CategorizationGuideGroup> _groups = [];
    private readonly Dictionary<DesktopCategory, CategorizationGuideGroup> _groupMap = [];
    private readonly List<DesktopScanEntry> _unassignedEntries = [];

    public IReadOnlyList<CategorizationGuideGroup> Groups => _groups;
    public IReadOnlyList<DesktopScanEntry> UnassignedEntries => _unassignedEntries;
    public int TotalScannedCount { get; }
    public bool HasAnyConfirmedSelection => _groups.Any(g => g.IsSelected && g.SelectedCount > 0);

    public CategorizationGuideSession(
        DesktopScanResult scanResult,
        Func<DesktopCategory, string, string>? titleResolver = null)
    {
        ArgumentNullException.ThrowIfNull(scanResult);

        TotalScannedCount = scanResult.TotalCount;
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var summary in scanResult.CategorySummaries)
        {
            if (_groupMap.ContainsKey(summary.Category))
                continue;

            var title = titleResolver is not null
                ? titleResolver(summary.Category, summary.DefaultTitle)
                : summary.DefaultTitle;
            if (string.IsNullOrWhiteSpace(title))
                title = DesktopOrganizerService.GetCategoryTitle(summary.Category);

            var groupItems = new List<CategorizationGuideItem>();
            foreach (var entry in scanResult.Entries
                .Where(e => e.Category == summary.Category)
                .OrderBy(e => e.Kind == BoxItemKind.Folder ? 0 : 1)
                .ThenBy(GetSimplifiedDisplayName, StringComparer.CurrentCultureIgnoreCase))
            {
                var normalized = BoxManager.NormalizeTargetPathForComparison(entry.FullPath);
                if (string.IsNullOrEmpty(normalized) || !seenPaths.Add(normalized))
                    continue;

                groupItems.Add(new CategorizationGuideItem(entry, normalized, isChecked: true));
            }

            var group = new CategorizationGuideGroup(summary.Category, title, groupItems);
            _groups.Add(group);
            _groupMap[summary.Category] = group;
        }

        // Track any scanned desktop entries not assigned to a summary group as unassigned items
        foreach (var entry in scanResult.Entries
            .OrderBy(e => e.Kind == BoxItemKind.Folder ? 0 : 1)
            .ThenBy(GetSimplifiedDisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var normalized = BoxManager.NormalizeTargetPathForComparison(entry.FullPath);
            if (string.IsNullOrEmpty(normalized) || !seenPaths.Add(normalized))
                continue;

            _unassignedEntries.Add(entry);
        }
    }

    public CategorizationGuideGroup? GetGroup(DesktopCategory category) =>
        _groupMap.TryGetValue(category, out var group) ? group : null;

    public void SetCustomTitle(DesktopCategory category, string? customTitle)
    {
        if (_groupMap.TryGetValue(category, out var group))
            group.CustomTitle = customTitle ?? string.Empty;
    }

    public bool SetGroupSelected(DesktopCategory category, bool isSelected)
    {
        if (!_groupMap.TryGetValue(category, out var group))
            return false;

        if (!isSelected)
        {
            group.IsSelected = false;
            return true;
        }

        if (group.Items.Count == 0)
        {
            group.IsSelected = false;
            return false;
        }

        // Re-checking a group whose items were all unchecked re-selects all items in the group
        if (group.SelectedCount == 0)
        {
            foreach (var item in group.MutableItems)
                item.IsChecked = true;
        }

        group.IsSelected = true;
        return true;
    }

    public bool SetItemChecked(DesktopCategory category, string fullPath, bool isChecked)
    {
        if (!_groupMap.TryGetValue(category, out var group))
            return false;

        var normalized = BoxManager.NormalizeTargetPathForComparison(fullPath);
        if (string.IsNullOrEmpty(normalized))
            return false;

        var item = group.MutableItems.FirstOrDefault(i =>
            string.Equals(i.NormalizedPath, normalized, StringComparison.OrdinalIgnoreCase));
        if (item is null)
            return false;

        item.IsChecked = isChecked;

        if (group.SelectedCount == 0)
        {
            group.IsSelected = false;
        }
        else if (isChecked && !group.IsSelected)
        {
            group.IsSelected = true;
        }

        return true;
    }

    public IReadOnlyList<CategorizationAddCandidate> GetAddCandidates(
        DesktopCategory targetCategory,
        string? searchFilter = null)
    {
        var filter = string.IsNullOrWhiteSpace(searchFilter) ? null : searchFilter.Trim();
        var unassignedTier = new List<CategorizationAddCandidate>();
        var otherGroupTier = new List<CategorizationAddCandidate>();

        bool MatchesFilter(DesktopScanEntry entry, string? sourceTitle)
        {
            if (filter is null)
                return true;

            var simplified = GetSimplifiedDisplayName(entry);
            return simplified.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
                   entry.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
                   (!string.IsNullOrEmpty(sourceTitle) &&
                    sourceTitle.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
        }

        // 1. Truly unassigned desktop entries (not currently placed in any category group)
        foreach (var entry in _unassignedEntries)
        {
            if (!MatchesFilter(entry, null))
                continue;

            var normalized = BoxManager.NormalizeTargetPathForComparison(entry.FullPath);
            unassignedTier.Add(new CategorizationAddCandidate(
                entry,
                normalized,
                SourceCategory: null,
                SourceGroupTitle: null,
                IsUnassignedOrUnchecked: true));
        }

        // 2. Entries in other category groups (unchecked/inactive ones first, then active ones)
        foreach (var group in _groups)
        {
            if (group.Category == targetCategory)
                continue;

            var sourceTitle = group.GetEffectiveTitle();
            foreach (var item in group.Items)
            {
                if (!MatchesFilter(item.Entry, sourceTitle))
                    continue;

                var isInactive = !group.IsSelected || !item.IsChecked;
                var candidate = new CategorizationAddCandidate(
                    item.Entry,
                    item.NormalizedPath,
                    SourceCategory: group.Category,
                    SourceGroupTitle: sourceTitle,
                    IsUnassignedOrUnchecked: isInactive);

                if (isInactive)
                    unassignedTier.Add(candidate);
                else
                    otherGroupTier.Add(candidate);
            }
        }

        var result = new List<CategorizationAddCandidate>(unassignedTier.Count + otherGroupTier.Count);
        result.AddRange(unassignedTier
            .OrderBy(c => c.SourceCategory is null ? 0 : 1)
            .ThenBy(c => c.Entry.Kind == BoxItemKind.Folder ? 0 : 1)
            .ThenBy(c => GetSimplifiedDisplayName(c.Entry), StringComparer.CurrentCultureIgnoreCase));
        result.AddRange(otherGroupTier
            .OrderBy(c => c.Entry.Kind == BoxItemKind.Folder ? 0 : 1)
            .ThenBy(c => GetSimplifiedDisplayName(c.Entry), StringComparer.CurrentCultureIgnoreCase));
        return result;
    }

    public CategorizationMigrationResult AddOrMigrateItemToGroup(DesktopCategory targetCategory, string fullPath)
    {
        if (!_groupMap.TryGetValue(targetCategory, out var targetGroup))
            return new CategorizationMigrationResult(false, null);

        var normalized = BoxManager.NormalizeTargetPathForComparison(fullPath);
        if (string.IsNullOrEmpty(normalized))
            return new CategorizationMigrationResult(false, null);

        // Already in target group: ensure checked & group selected (prevent duplicate)
        var existingInTarget = targetGroup.MutableItems.FirstOrDefault(i =>
            string.Equals(i.NormalizedPath, normalized, StringComparison.OrdinalIgnoreCase));
        if (existingInTarget is not null)
        {
            existingInTarget.IsChecked = true;
            targetGroup.IsSelected = true;
            return new CategorizationMigrationResult(true, null);
        }

        // Check unassigned desktop pool first
        var unassignedIdx = _unassignedEntries.FindIndex(e =>
            string.Equals(
                BoxManager.NormalizeTargetPathForComparison(e.FullPath),
                normalized,
                StringComparison.OrdinalIgnoreCase));
        if (unassignedIdx >= 0)
        {
            var entry = _unassignedEntries[unassignedIdx];
            _unassignedEntries.RemoveAt(unassignedIdx);
            InsertItemSorted(targetGroup, new CategorizationGuideItem(entry, normalized, isChecked: true));
            targetGroup.IsSelected = true;
            return new CategorizationMigrationResult(true, null);
        }

        // Otherwise migrate from another category group (removing from source to prevent duplication)
        foreach (var sourceGroup in _groups)
        {
            if (sourceGroup.Category == targetCategory)
                continue;

            var sourceIdx = sourceGroup.MutableItems.FindIndex(i =>
                string.Equals(i.NormalizedPath, normalized, StringComparison.OrdinalIgnoreCase));
            if (sourceIdx < 0)
                continue;

            var movingItem = sourceGroup.MutableItems[sourceIdx];
            sourceGroup.MutableItems.RemoveAt(sourceIdx);

            // Auto-uncheck source group if its selected item count drops to zero
            if (sourceGroup.SelectedCount == 0)
                sourceGroup.IsSelected = false;

            movingItem.IsChecked = true;
            InsertItemSorted(targetGroup, movingItem);
            targetGroup.IsSelected = true;
            return new CategorizationMigrationResult(true, sourceGroup.Category);
        }

        return new CategorizationMigrationResult(false, null);
    }

    public IReadOnlyList<DesktopCategorySelection> BuildSelections()
    {
        var selections = new List<DesktopCategorySelection>(_groups.Count);
        foreach (var group in _groups)
        {
            var checkedEntries = group.Items
                .Where(i => i.IsChecked)
                .Select(i => i.Entry)
                .ToList();

            var isSelected = group.IsSelected && checkedEntries.Count > 0;
            selections.Add(new DesktopCategorySelection(
                group.Category,
                group.GetEffectiveTitle(),
                isSelected,
                isSelected ? checkedEntries : []));
        }

        return selections;
    }

    public static string GetSimplifiedDisplayName(DesktopScanEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return GetSimplifiedDisplayName(entry.DisplayName, entry.FullPath, entry.Kind);
    }

    public static string GetSimplifiedDisplayName(string? displayName, string? fullPath, BoxItemKind kind)
    {
        var rawDisplay = displayName?.Trim() ?? string.Empty;
        var rawPath = fullPath?.Trim() ?? string.Empty;

        // Preserve web URLs (http/https) when they are not local shortcut files
        if (kind == BoxItemKind.Url &&
            Uri.TryCreate(rawPath, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            return !string.IsNullOrWhiteSpace(rawDisplay) ? rawDisplay : rawPath;
        }

        var trimmedPath = rawPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fileNameFromPath = string.IsNullOrEmpty(trimmedPath) ? string.Empty : Path.GetFileName(trimmedPath);
        var looksLikePath = LooksLikeFilePath(rawDisplay);

        // Folders do not have file extensions (e.g. "v0.3.0" or "My.Project" must stay intact)
        if (kind == BoxItemKind.Folder)
        {
            if (!string.IsNullOrEmpty(rawDisplay) && !looksLikePath)
                return rawDisplay;

            return !string.IsNullOrEmpty(fileNameFromPath) ? fileNameFromPath : rawDisplay;
        }

        // Prefer an existing friendly display name (not a full path and not the raw filename-with-extension)
        if (!string.IsNullOrEmpty(rawDisplay) &&
            !looksLikePath &&
            (string.IsNullOrEmpty(fileNameFromPath) ||
             !string.Equals(rawDisplay, fileNameFromPath, StringComparison.OrdinalIgnoreCase) ||
             string.IsNullOrEmpty(Path.GetExtension(fileNameFromPath))))
        {
            if (rawDisplay.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                rawDisplay.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
            {
                var stem = Path.GetFileNameWithoutExtension(rawDisplay);
                if (!string.IsNullOrWhiteSpace(stem))
                    return stem;
            }

            return rawDisplay;
        }

        // Otherwise derive extension-less filename from FullPath (or rawDisplay as fallback)
        var sourceForStem = !string.IsNullOrEmpty(fileNameFromPath) ? fileNameFromPath : rawDisplay;
        if (string.IsNullOrEmpty(sourceForStem))
            return rawPath;

        var withoutExt = Path.GetFileNameWithoutExtension(sourceForStem);
        return !string.IsNullOrWhiteSpace(withoutExt) ? withoutExt : sourceForStem;
    }

    private static bool LooksLikeFilePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        return value.Contains('\\') ||
               value.Contains('/') ||
               (value.Length >= 2 && char.IsLetter(value[0]) && value[1] == ':');
    }

    private static void InsertItemSorted(CategorizationGuideGroup group, CategorizationGuideItem item)
    {
        group.MutableItems.Add(item);
        group.MutableItems.Sort((a, b) =>
        {
            var folderCmp = (a.Entry.Kind == BoxItemKind.Folder ? 0 : 1)
                .CompareTo(b.Entry.Kind == BoxItemKind.Folder ? 0 : 1);
            if (folderCmp != 0)
                return folderCmp;

            return StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayTitle, b.DisplayTitle);
        });
    }
}
