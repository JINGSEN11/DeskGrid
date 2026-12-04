using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public enum DesktopCategory
{
    GamesAndEntertainment,
    DevAndTools,
    PeripheralsAndSystem,
    OfficeAndCloud,
    Applications,
    Documents,
    Media,
    Archives,
    FoldersAndOthers
}

public sealed record DesktopCategorySummary(
    DesktopCategory Category,
    string DefaultTitle,
    int ItemCount);

public sealed record DesktopCategorySelection(
    DesktopCategory Category,
    string CustomTitle,
    bool IsSelected = true,
    IReadOnlyList<DesktopScanEntry>? SelectedEntries = null);

public sealed record DesktopScanEntry(
    string DisplayName,
    string FullPath,
    BoxItemKind Kind,
    DesktopCategory Category,
    string? ResolvedTargetPath = null,
    string? ResolvedUrlProtocol = null);

public sealed record DesktopScanResult(
    int TotalCount,
    IReadOnlyList<DesktopCategorySummary> CategorySummaries,
    IReadOnlyList<DesktopScanEntry> Entries);

public readonly record struct AdaptiveBoxDimensions(
    double Width,
    double Height,
    int ColumnsPerRow,
    int VisibleRows,
    double ExtraBottomPadding);

/// <summary>
/// Scans user and public desktop directories and losslessly organizes shortcuts, folders, and files
/// into user-selected categorized virtual DeskGrid boxes without modifying or moving any files on disk.
/// </summary>
public static class DesktopOrganizerService
{
    private static readonly HashSet<string> ApplicationExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lnk", ".url", ".exe", ".appref-ms", ".bat", ".cmd"
    };

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx",
        ".txt", ".md", ".rtf", ".csv", ".wps", ".et", ".dps", ".epub",
        ".odt", ".ods", ".odp", ".json", ".xml", ".yaml", ".yml",
        ".log", ".ini", ".conf", ".cs", ".py", ".js", ".ts", ".html", ".css", ".sql"
    };

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico", ".tif", ".tiff", ".heic", ".psd", ".raw",
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm",
        ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a"
    };

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso", ".cab", ".msix", ".appx", ".msi", ".msu"
    };

    private static readonly HashSet<string> IgnoredTempExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".crdownload", ".part"
    };

    private static readonly DesktopCategory[] CategoryDisplayOrder =
    [
        DesktopCategory.GamesAndEntertainment,
        DesktopCategory.DevAndTools,
        DesktopCategory.PeripheralsAndSystem,
        DesktopCategory.OfficeAndCloud,
        DesktopCategory.Applications,
        DesktopCategory.Documents,
        DesktopCategory.Media,
        DesktopCategory.Archives,
        DesktopCategory.FoldersAndOthers
    ];

    public static IReadOnlyList<string> GetDefaultDesktopDirectories()
    {
        var dirs = new List<string>(2);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(Environment.SpecialFolder folder)
        {
            try
            {
                var path = Environment.GetFolderPath(folder);
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path) && seen.Add(path))
                    dirs.Add(path);
            }
            catch
            {
                // Ignore inaccessible special folder
            }
        }

        TryAdd(Environment.SpecialFolder.DesktopDirectory);
        if (dirs.Count == 0)
            TryAdd(Environment.SpecialFolder.Desktop);
        TryAdd(Environment.SpecialFolder.CommonDesktopDirectory);

        return dirs;
    }

    public static bool IsIgnoredDesktopEntryName(string? name, bool isDirectory = false)
    {
        if (string.IsNullOrWhiteSpace(name))
            return true;

        var trimmed = name.Trim();
        if (trimmed.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("DeskGrid.exe", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!isDirectory)
        {
            var ext = Path.GetExtension(trimmed);
            if (!string.IsNullOrEmpty(ext) && IgnoredTempExtensions.Contains(ext))
                return true;

            if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
            {
                var stem = Path.GetFileNameWithoutExtension(trimmed);
                if (!string.IsNullOrWhiteSpace(stem) &&
                    stem.Contains("DeskGrid", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static DesktopScanResult ScanDesktop(
        IEnumerable<string>? desktopDirectories = null,
        IShortcutMetadataResolver? shortcutResolver = null,
        ShortcutClassificationEngine? classificationEngine = null)
    {
        var dirs = desktopDirectories is not null
            ? desktopDirectories.Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : GetDefaultDesktopDirectories();

        var resolver = shortcutResolver ?? WindowsShortcutMetadataResolver.Instance;
        var engine = classificationEngine ?? ShortcutClassificationEngine.Default;

        var entries = new List<DesktopScanEntry>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenShortcutNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in dirs)
        {
            IEnumerable<FileSystemInfo> fsEntries;
            try
            {
                fsEntries = new DirectoryInfo(dir).EnumerateFileSystemInfos();
            }
            catch
            {
                continue;
            }

            foreach (var info in fsEntries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                        continue;

                    var isDir = info is DirectoryInfo;
                    if (IsIgnoredDesktopEntryName(info.Name, isDir))
                        continue;

                    var normalizedPath = BoxManager.NormalizeTargetPathForComparison(info.FullName);
                    if (string.IsNullOrEmpty(normalizedPath) || !seenPaths.Add(normalizedPath))
                        continue;

                    var ext = isDir ? string.Empty : info.Extension;
                    var isShortcut = !isDir &&
                        (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                         ext.Equals(".url", StringComparison.OrdinalIgnoreCase));

                    var kind = isDir
                        ? BoxItemKind.Folder
                        : (ext.Equals(".url", StringComparison.OrdinalIgnoreCase)
                            ? BoxItemKind.Url
                            : BoxManager.DetectItemKind(info.FullName));

                    var displayName = BoxManager.DeriveDisplayName(info.FullName, kind);
                    if (string.IsNullOrWhiteSpace(displayName))
                        continue;

                    if (isShortcut && !seenShortcutNames.Add(displayName))
                        continue;

                    ShortcutMetadata? metadata = null;
                    if (!isDir && !string.IsNullOrWhiteSpace(ext) && ApplicationExtensions.Contains(ext))
                        metadata = resolver.Resolve(info.FullName);

                    var category = ClassifyEntry(isDir, ext, displayName, info.FullName, metadata, engine);
                    entries.Add(new DesktopScanEntry(
                        displayName,
                        info.FullName,
                        kind,
                        category,
                        ResolvedTargetPath: metadata?.TargetPath ?? metadata?.TargetUrl,
                        ResolvedUrlProtocol: metadata?.UrlProtocol));
                }
                catch
                {
                    // Skip unreadable entries safely
                }
            }
        }

        var summaries = new List<DesktopCategorySummary>();
        foreach (var cat in CategoryDisplayOrder)
        {
            var count = entries.Count(e => e.Category == cat);
            if (count > 0)
                summaries.Add(new DesktopCategorySummary(cat, GetCategoryTitle(cat), count));
        }

        return new DesktopScanResult(entries.Count, summaries, entries);
    }

    public static List<BoxConfig> OrganizeDesktop(
        double? workAreaWidth = null,
        double? workAreaHeight = null,
        double defaultOpacity = 0.35,
        BoxIconSize defaultIconSize = BoxIconSize.Medium,
        IEnumerable<string>? desktopDirectories = null,
        IEnumerable<DesktopCategorySelection>? selections = null)
    {
        var scan = ScanDesktop(desktopDirectories);
        return BuildOrganizedBoxes(scan, selections, workAreaWidth, workAreaHeight, defaultOpacity, defaultIconSize);
    }

    public static List<BoxConfig> BuildOrganizedBoxes(
        DesktopScanResult scan,
        double? workAreaWidth = null,
        double? workAreaHeight = null,
        double defaultOpacity = 0.35,
        BoxIconSize defaultIconSize = BoxIconSize.Medium)
    {
        return BuildOrganizedBoxes(scan, null, workAreaWidth, workAreaHeight, defaultOpacity, defaultIconSize);
    }

    public static List<BoxConfig> BuildOrganizedBoxes(
        DesktopScanResult scan,
        IEnumerable<DesktopCategorySelection>? selections,
        double? workAreaWidth = null,
        double? workAreaHeight = null,
        double defaultOpacity = 0.35,
        BoxIconSize defaultIconSize = BoxIconSize.Medium)
    {
        ArgumentNullException.ThrowIfNull(scan);

        var clampedOpacity = Math.Clamp(defaultOpacity, 0.15, 0.90);
        var grouped = new List<(DesktopCategory Category, string Title, List<DesktopScanEntry> Items)>();

        if (selections is not null)
        {
            var addedCategories = new HashSet<DesktopCategory>();
            var assignedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var sel in selections)
            {
                if (!sel.IsSelected || !addedCategories.Add(sel.Category))
                    continue;

                var candidateEntries = sel.SelectedEntries is not null
                    ? sel.SelectedEntries
                    : scan.Entries.Where(e => e.Category == sel.Category);

                var items = new List<DesktopScanEntry>();
                foreach (var entry in candidateEntries
                    .OrderBy(e => e.Kind == BoxItemKind.Folder ? 0 : 1)
                    .ThenBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase))
                {
                    if (entry is null || string.IsNullOrWhiteSpace(entry.FullPath))
                        continue;

                    var normalized = BoxManager.NormalizeTargetPathForComparison(entry.FullPath);
                    if (string.IsNullOrEmpty(normalized) || !assignedPaths.Add(normalized))
                        continue;

                    items.Add(entry);
                }

                if (items.Count == 0)
                    continue;

                var title = !string.IsNullOrWhiteSpace(sel.CustomTitle)
                    ? sel.CustomTitle.Trim()
                    : GetCategoryTitle(sel.Category);
                grouped.Add((sel.Category, title, items));
            }
        }
        else
        {
            foreach (var category in CategoryDisplayOrder)
            {
                var items = scan.Entries
                    .Where(e => e.Category == category)
                    .OrderBy(e => e.Kind == BoxItemKind.Folder ? 0 : 1)
                    .ThenBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                if (items.Count > 0)
                    grouped.Add((category, GetCategoryTitle(category), items));
            }
        }

        if (grouped.Count == 0)
            return [];

        const double margin = 36.0;
        const double gapX = 20.0;
        const double gapY = 20.0;
        const double dockReserve = 104.0;

        var safeWorkWidth = workAreaWidth is > 400 ? workAreaWidth.Value : 1920.0;
        var safeWorkHeight = workAreaHeight is > 300 ? workAreaHeight.Value : 1040.0;
        var usableWidth = Math.Max(280.0, safeWorkWidth - margin * 2);
        var usableHeight = Math.Max(260.0, safeWorkHeight - margin - dockReserve);

        var (tileOuterW, _, chromeH, _) = GetTileLayoutConstants(defaultIconSize);
        var standardColWidth = Math.Round(chromeH + 4 * tileOuterW);
        var wideColWidth = Math.Round(chromeH + 5 * tileOuterW);

        var maxColsByWidth = Math.Max(1, (int)Math.Floor((usableWidth + gapX) / (260.0 + gapX)));
        var preferredCols = grouped.Count <= 1 ? 1 : (grouped.Count <= 4 ? 2 : (grouped.Count <= 6 ? 3 : 4));
        var minCandidateCols = Math.Clamp(preferredCols, 1, Math.Min(maxColsByWidth, grouped.Count));
        var maxCandidateCols = Math.Clamp(Math.Min(maxColsByWidth, grouped.Count), minCandidateCols, Math.Max(minCandidateCols, 4));

        // Pick the fewest columns (>= preferredCols) that packs all adaptive boxes with least vertical overflow
        var bestCols = minCandidateCols;
        var bestOverflow = double.PositiveInfinity;
        List<int>[] bestColumnAssignments = [];

        for (var candidateCols = minCandidateCols; candidateCols <= maxCandidateCols; candidateCols++)
        {
            var slotMaxWidth = Math.Floor((usableWidth - gapX * (candidateCols - 1)) / candidateCols);
            var baseWidth = Math.Clamp(standardColWidth, Math.Min(240.0, slotMaxWidth), Math.Max(Math.Min(240.0, slotMaxWidth), slotMaxWidth));

            var colBuckets = new List<int>[candidateCols];
            var colHeights = new double[candidateCols];
            for (var c = 0; c < candidateCols; c++)
                colBuckets[c] = [];

            for (var i = 0; i < grouped.Count; i++)
            {
                var targetCol = 0;
                for (var c = 1; c < candidateCols; c++)
                {
                    if (colHeights[c] < colHeights[targetCol])
                        targetCol = c;
                }

                var dims = CalculateAdaptiveBoxDimensions(grouped[i].Items.Count, defaultIconSize, baseWidth, usableHeight);
                colHeights[targetCol] += (colBuckets[targetCol].Count > 0 ? gapY : 0.0) + dims.Height;
                colBuckets[targetCol].Add(i);
            }

            var maxColH = colHeights.Length > 0 ? colHeights.Max() : 0.0;
            var overflow = Math.Max(0.0, maxColH - usableHeight);
            if (overflow < bestOverflow - 1.0)
            {
                bestOverflow = overflow;
                bestCols = candidateCols;
                bestColumnAssignments = colBuckets;
                if (overflow <= 0.0)
                    break;
            }
        }

        // Determine per-column widths: allow columns hosting large (16+/20+ item) categories to expand to 5 icons/row
        var slotUniformMaxW = Math.Floor((usableWidth - gapX * (bestCols - 1)) / bestCols);
        var minAllowedColW = Math.Min(240.0, Math.Max(160.0, slotUniformMaxW));
        var colWidths = new double[bestCols];
        var colNeedsWide = new bool[bestCols];

        for (var c = 0; c < bestCols; c++)
        {
            colWidths[c] = Math.Clamp(standardColWidth, minAllowedColW, Math.Max(minAllowedColW, slotUniformMaxW));
            colNeedsWide[c] = bestColumnAssignments[c].Any(idx => grouped[idx].Items.Count >= 16);
        }

        var usedWidth = colWidths.Sum() + gapX * (bestCols - 1);
        var extraHorizontalBudget = Math.Max(0.0, usableWidth - usedWidth);
        if (extraHorizontalBudget > 0.0)
        {
            var wideColCount = colNeedsWide.Count(w => w);
            if (wideColCount > 0)
            {
                var perWideBonus = Math.Floor(extraHorizontalBudget / wideColCount);
                for (var c = 0; c < bestCols; c++)
                {
                    if (!colNeedsWide[c])
                        continue;

                    var desired = Math.Min(wideColWidth, colWidths[c] + perWideBonus);
                    colWidths[c] = Math.Max(colWidths[c], desired);
                }
            }
        }

        // Compute adaptive heights per column and compress cleanly if any column exceeds usableHeight
        var boxWidths = new double[grouped.Count];
        var boxHeights = new double[grouped.Count];
        var boxLefts = new double[grouped.Count];
        var boxTops = new double[grouped.Count];

        var currentColLeft = margin;
        for (var c = 0; c < bestCols; c++)
        {
            var indices = bestColumnAssignments[c];
            var colW = colWidths[c];

            if (indices.Count > 0)
            {
                var heights = new double[indices.Count];
                for (var k = 0; k < indices.Count; k++)
                {
                    var dims = CalculateAdaptiveBoxDimensions(grouped[indices[k]].Items.Count, defaultIconSize, colW, usableHeight);
                    heights[k] = dims.Height;
                }

                var totalGap = gapY * (indices.Count - 1);
                var maxTotalBoxHeight = Math.Max(indices.Count * 120.0, usableHeight - totalGap);
                var sumH = heights.Sum();
                if (sumH > maxTotalBoxHeight && sumH > 0.0)
                {
                    var minFloor = Math.Min(156.0, Math.Floor(maxTotalBoxHeight / indices.Count));
                    var excess = sumH - maxTotalBoxHeight;
                    var reducible = heights.Sum(h => Math.Max(0.0, h - minFloor));
                    if (reducible > 0.5)
                    {
                        var shrinkRatio = Math.Clamp(excess / reducible, 0.0, 1.0);
                        for (var k = 0; k < indices.Count; k++)
                        {
                            var above = Math.Max(0.0, heights[k] - minFloor);
                            heights[k] = Math.Floor(heights[k] - above * shrinkRatio);
                        }
                    }
                    else
                    {
                        var equalH = Math.Floor(maxTotalBoxHeight / indices.Count);
                        for (var k = 0; k < indices.Count; k++)
                            heights[k] = equalH;
                    }
                }

                var currentTop = margin;
                for (var k = 0; k < indices.Count; k++)
                {
                    var idx = indices[k];
                    var h = Math.Max(120.0, heights[k]);
                    var maxLeft = Math.Max(margin, safeWorkWidth - margin - colW);
                    var maxTop = Math.Max(margin, safeWorkHeight - dockReserve - h);

                    boxWidths[idx] = colW;
                    boxHeights[idx] = h;
                    boxLefts[idx] = Math.Clamp(currentColLeft, margin, maxLeft);
                    boxTops[idx] = Math.Clamp(currentTop, margin, maxTop);

                    currentTop += h + gapY;
                }
            }

            currentColLeft += colW + gapX;
        }

        var boxes = new List<BoxConfig>(grouped.Count);
        for (var i = 0; i < grouped.Count; i++)
        {
            var (category, title, items) = grouped[i];
            var virtualItems = items.Select(entry => new VirtualBoxItemConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                DisplayName = entry.DisplayName,
                TargetPath = entry.FullPath,
                Kind = entry.Kind
            }).ToList();

            boxes.Add(new BoxConfig
            {
                Id = GetCategoryBoxId(category),
                Title = title,
                Mode = BoxMode.Virtual,
                FolderPath = null,
                Left = boxLefts[i],
                Top = boxTops[i],
                Width = boxWidths[i],
                Height = boxHeights[i],
                AutoFitHeight = false,
                IsCollapsed = false,
                IsLocked = false,
                IsDefaultInbox = false,
                IconSize = defaultIconSize,
                Opacity = clampedOpacity,
                SortMode = BoxSortMode.NameAsc,
                VirtualItems = virtualItems
            });
        }

        return boxes;
    }

    /// <summary>
    /// Computes adaptive box width, height, and extra bottom padding based on the actual icon count
    /// and icon size so small categories stay compact (single-row) and large categories (20+ items)
    /// receive generous multi-row space without bottom-edge 2nd-line text clipping.
    /// </summary>
    public static AdaptiveBoxDimensions CalculateAdaptiveBoxDimensions(
        int itemCount,
        BoxIconSize iconSize,
        double maxAllowedWidth,
        double maxAllowedHeight)
    {
        var safeCount = Math.Max(1, itemCount);
        var safeMaxW = Math.Max(220.0, double.IsFinite(maxAllowedWidth) ? maxAllowedWidth : 360.0);
        var safeMaxH = Math.Max(148.0, double.IsFinite(maxAllowedHeight) ? maxAllowedHeight : 600.0);

        var (tileOuterW, tileOuterH, chromeH, chromeV) = GetTileLayoutConstants(iconSize);

        var maxIconsPerRow = Math.Max(2, (int)Math.Floor((safeMaxW - chromeH) / tileOuterW));
        var preferredIconsPerRow = safeCount >= 16 ? 5 : 4;
        var iconsPerRow = Math.Clamp(preferredIconsPerRow, 2, maxIconsPerRow);

        var requiredRows = (int)Math.Ceiling((double)safeCount / iconsPerRow);
        var maxVisibleRows = safeCount >= 20 ? 5 : (safeCount >= 13 ? 4 : (safeCount >= 5 ? 3 : 1));
        var visibleRows = Math.Clamp(requiredRows, 1, maxVisibleRows);

        // Add progressive bottom breathing room for multi-row / 20+ item boxes so 2-line icon labels never hug the bottom edge
        var extraBottomPadding = safeCount >= 20
            ? 14.0
            : (safeCount >= 13 ? 10.0 : (visibleRows >= 2 ? 6.0 : 0.0));

        var minW = Math.Min(240.0, safeMaxW);
        var desiredWidth = Math.Round(chromeH + iconsPerRow * tileOuterW);
        var finalWidth = Math.Clamp(desiredWidth, minW, safeMaxW);

        var minH = Math.Min(156.0, safeMaxH);
        var desiredHeight = Math.Round(chromeV + visibleRows * tileOuterH + extraBottomPadding);
        var finalHeight = Math.Clamp(desiredHeight, minH, safeMaxH);

        return new AdaptiveBoxDimensions(
            Width: finalWidth,
            Height: finalHeight,
            ColumnsPerRow: iconsPerRow,
            VisibleRows: visibleRows,
            ExtraBottomPadding: extraBottomPadding);
    }

    private static (double TileOuterW, double TileOuterH, double ChromeH, double ChromeV) GetTileLayoutConstants(BoxIconSize iconSize) => iconSize switch
    {
        // Matches DesktopBoxWindow tile geometry: tileWidth + 4px margin, icon + 2-line label + padding + border
        BoxIconSize.Small => (72.0, 92.0, 38.0, 62.0),
        BoxIconSize.Large => (102.0, 120.0, 38.0, 62.0),
        _ => (78.0, 104.0, 38.0, 62.0)
    };

    public static DesktopCategory ClassifyEntry(bool isDirectory, string? extension) =>
        ClassifyEntry(isDirectory, extension, displayName: null, fullPath: null, metadata: null, classificationEngine: null);

    public static DesktopCategory ClassifyEntry(
        bool isDirectory,
        string? extension,
        string? displayName,
        string? fullPath,
        ShortcutMetadata? metadata = null,
        ShortcutClassificationEngine? classificationEngine = null)
    {
        if (isDirectory)
            return DesktopCategory.FoldersAndOthers;

        if (string.IsNullOrWhiteSpace(extension))
            return DesktopCategory.FoldersAndOthers;

        if (ApplicationExtensions.Contains(extension))
        {
            var engine = classificationEngine ?? ShortcutClassificationEngine.Default;
            var context = new ShortcutClassificationContext(
                DisplayName: displayName ?? string.Empty,
                FullPath: fullPath ?? string.Empty,
                Extension: extension,
                Metadata: metadata ?? ShortcutMetadata.Empty);
            return engine.Classify(context);
        }

        if (DocumentExtensions.Contains(extension))
            return DesktopCategory.Documents;

        if (MediaExtensions.Contains(extension))
            return DesktopCategory.Media;

        if (ArchiveExtensions.Contains(extension))
            return DesktopCategory.Archives;

        return DesktopCategory.FoldersAndOthers;
    }

    public static string GetCategoryTitle(DesktopCategory category) => category switch
    {
        DesktopCategory.GamesAndEntertainment => "游戏与娱乐",
        DesktopCategory.DevAndTools => "开发与工具",
        DesktopCategory.PeripheralsAndSystem => "外设与系统",
        DesktopCategory.OfficeAndCloud => "办公与网盘",
        DesktopCategory.Applications => "常用软件",
        DesktopCategory.Documents => "文档与办公",
        DesktopCategory.Media => "图片与影音",
        DesktopCategory.Archives => "压缩与安装包",
        _ => "文件夹与其它"
    };

    public static string GetCategoryBoxId(DesktopCategory category) => category switch
    {
        DesktopCategory.GamesAndEntertainment => "box-auto-games",
        DesktopCategory.DevAndTools => "box-auto-dev-tools",
        DesktopCategory.PeripheralsAndSystem => "box-auto-peripherals-system",
        DesktopCategory.OfficeAndCloud => "box-auto-office-cloud",
        DesktopCategory.Applications => "box-auto-apps",
        DesktopCategory.Documents => "box-auto-docs",
        DesktopCategory.Media => "box-auto-media",
        DesktopCategory.Archives => "box-auto-archives",
        _ => "box-auto-folders-others"
    };
}
