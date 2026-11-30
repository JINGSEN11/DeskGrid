using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public enum DesktopCategory
{
    Applications,
    Folders,
    Documents,
    Media,
    Archives,
    Others
}

public sealed record DesktopCategorySummary(
    DesktopCategory Category,
    string DefaultTitle,
    int ItemCount);

public sealed record DesktopScanEntry(
    string DisplayName,
    string FullPath,
    BoxItemKind Kind,
    DesktopCategory Category);

public sealed record DesktopScanResult(
    int TotalCount,
    IReadOnlyList<DesktopCategorySummary> CategorySummaries,
    IReadOnlyList<DesktopScanEntry> Entries);

/// <summary>
/// Scans user and public desktop directories and losslessly organizes shortcuts, folders, and files
/// into categorized virtual DeskGrid boxes without modifying or moving any files on disk.
/// </summary>
public static class DesktopOrganizerService
{
    private static readonly HashSet<string> ApplicationExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lnk", ".url", ".exe", ".appref-ms", ".bat", ".cmd", ".msi"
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
        ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso", ".cab", ".msix", ".appx"
    };

    private static readonly DesktopCategory[] CategoryDisplayOrder =
    [
        DesktopCategory.Applications,
        DesktopCategory.Folders,
        DesktopCategory.Documents,
        DesktopCategory.Media,
        DesktopCategory.Archives,
        DesktopCategory.Others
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

    public static DesktopScanResult ScanDesktop(IEnumerable<string>? desktopDirectories = null)
    {
        var dirs = desktopDirectories is not null
            ? desktopDirectories.Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : GetDefaultDesktopDirectories();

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

                    if (info.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                        info.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var normalizedPath = BoxManager.NormalizeTargetPathForComparison(info.FullName);
                    if (string.IsNullOrEmpty(normalizedPath) || !seenPaths.Add(normalizedPath))
                        continue;

                    var isDir = info is DirectoryInfo;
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

                    if (isShortcut)
                    {
                        if (displayName.Contains("DeskGrid", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (!seenShortcutNames.Add(displayName))
                            continue;
                    }

                    var category = ClassifyEntry(isDir, ext);
                    entries.Add(new DesktopScanEntry(displayName, info.FullName, kind, category));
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
        IEnumerable<string>? desktopDirectories = null)
    {
        var scan = ScanDesktop(desktopDirectories);
        return BuildOrganizedBoxes(scan, workAreaWidth, workAreaHeight, defaultOpacity, defaultIconSize);
    }

    public static List<BoxConfig> BuildOrganizedBoxes(
        DesktopScanResult scan,
        double? workAreaWidth = null,
        double? workAreaHeight = null,
        double defaultOpacity = 0.35,
        BoxIconSize defaultIconSize = BoxIconSize.Medium)
    {
        ArgumentNullException.ThrowIfNull(scan);

        var clampedOpacity = Math.Clamp(defaultOpacity, 0.15, 0.90);
        var grouped = new List<(DesktopCategory Category, List<DesktopScanEntry> Items)>();

        foreach (var category in CategoryDisplayOrder)
        {
            var items = scan.Entries
                .Where(e => e.Category == category)
                .OrderBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (items.Count > 0)
                grouped.Add((category, items));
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

        var maxColsByWidth = Math.Max(1, (int)Math.Floor((usableWidth + gapX) / (260.0 + gapX)));
        var preferredCols = grouped.Count <= 1 ? 1 : (grouped.Count <= 4 ? 2 : 3);
        var cols = Math.Clamp(preferredCols, 1, Math.Min(maxColsByWidth, grouped.Count));
        var rows = (int)Math.Ceiling((double)grouped.Count / cols);

        var maxBoxWidth = Math.Floor((usableWidth - gapX * (cols - 1)) / cols);
        var maxBoxHeight = Math.Floor((usableHeight - gapY * (rows - 1)) / rows);

        var boxWidth = Math.Clamp(340.0, Math.Min(240.0, maxBoxWidth), Math.Max(240.0, Math.Min(360.0, maxBoxWidth)));
        var boxHeight = Math.Clamp(260.0, Math.Min(180.0, maxBoxHeight), Math.Max(180.0, Math.Min(280.0, maxBoxHeight)));

        var boxes = new List<BoxConfig>(grouped.Count);
        for (var i = 0; i < grouped.Count; i++)
        {
            var (category, items) = grouped[i];
            var col = i % cols;
            var row = i / cols;

            var left = margin + col * (boxWidth + gapX);
            var top = margin + row * (boxHeight + gapY);

            var maxLeft = Math.Max(margin, safeWorkWidth - margin - boxWidth);
            var maxTop = Math.Max(margin, safeWorkHeight - dockReserve - boxHeight);
            left = Math.Clamp(left, margin, maxLeft);
            top = Math.Clamp(top, margin, maxTop);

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
                Title = GetCategoryTitle(category),
                Mode = BoxMode.Virtual,
                FolderPath = null,
                Left = left,
                Top = top,
                Width = boxWidth,
                Height = boxHeight,
                AutoFitHeight = false,
                IsCollapsed = false,
                IsLocked = false,
                IconSize = defaultIconSize,
                Opacity = clampedOpacity,
                SortMode = BoxSortMode.NameAsc,
                VirtualItems = virtualItems
            });
        }

        return boxes;
    }

    public static DesktopCategory ClassifyEntry(bool isDirectory, string? extension)
    {
        if (isDirectory)
            return DesktopCategory.Folders;

        if (string.IsNullOrWhiteSpace(extension))
            return DesktopCategory.Others;

        if (ApplicationExtensions.Contains(extension))
            return DesktopCategory.Applications;

        if (DocumentExtensions.Contains(extension))
            return DesktopCategory.Documents;

        if (MediaExtensions.Contains(extension))
            return DesktopCategory.Media;

        if (ArchiveExtensions.Contains(extension))
            return DesktopCategory.Archives;

        return DesktopCategory.Others;
    }

    public static string GetCategoryTitle(DesktopCategory category) => category switch
    {
        DesktopCategory.Applications => "应用程序",
        DesktopCategory.Folders => "文件夹",
        DesktopCategory.Documents => "文档资料",
        DesktopCategory.Media => "图片影音",
        DesktopCategory.Archives => "压缩归档",
        _ => "其他文件"
    };

    public static string GetCategoryBoxId(DesktopCategory category) => category switch
    {
        DesktopCategory.Applications => "box-auto-apps",
        DesktopCategory.Folders => "box-auto-folders",
        DesktopCategory.Documents => "box-auto-docs",
        DesktopCategory.Media => "box-auto-media",
        DesktopCategory.Archives => "box-auto-archives",
        _ => "box-auto-others"
    };
}
