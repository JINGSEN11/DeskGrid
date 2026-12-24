using System.Collections.ObjectModel;
using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public sealed class DropShelfService
{
    public const long MaxTempImageBytes = 25L * 1024 * 1024;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico"
    };

    private readonly HashSet<string> _pathIndex = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<ShelfItem> Items { get; } = [];
    public string TempDirectory { get; }

    public event EventHandler? ItemsChanged;

    /// <summary>
    /// Raised whenever the set or order of pinned persistent paths changes
    /// (via <see cref="TogglePin"/>, removing a pinned item, <see cref="RemoveMissingItems"/>,
    /// or pruning invalid/duplicate entries during <see cref="RestorePinnedItems"/>).
    /// Carries the full current list of pinned source paths.
    /// </summary>
    public event EventHandler<IReadOnlyList<string>>? PinnedPathsChanged;

    public DropShelfService(string? customTempDirectory = null)
    {
        TempDirectory = string.IsNullOrWhiteSpace(customTempDirectory)
            ? Path.Combine(Path.GetTempPath(), "DeskGrid", "Shelf")
            : customTempDirectory;
    }

    public static ShelfEdge ResolveShelfEdge(DropShelfPreferredEdge preferredEdge, DockEdge dockEdge) =>
        preferredEdge switch
        {
            DropShelfPreferredEdge.Left => ShelfEdge.Left,
            DropShelfPreferredEdge.Right => ShelfEdge.Right,
            _ => dockEdge switch
            {
                DockEdge.Left => ShelfEdge.Right,
                DockEdge.Right => ShelfEdge.Left,
                _ => ShelfEdge.Right
            }
        };

    /// <summary>
    /// Adds a local file or folder path to the shelf.
    /// Returns <see langword="null"/> without modifying <see cref="Items"/> if the path is invalid,
    /// does not exist, or already exists on the shelf (case-insensitive on Windows, including pinned items).
    /// </summary>
    public ShelfItem? AddPath(
        string? rawPath,
        ShelfItemKind? kindOverride = null,
        bool isTempFile = false,
        string? displayNameOverride = null)
    {
        var normalized = NormalizePath(rawPath);
        if (string.IsNullOrWhiteSpace(normalized))
            return null;

        var isDirectory = Directory.Exists(normalized);
        var isFile = !isDirectory && File.Exists(normalized);
        if (!isDirectory && !isFile)
            return null;

        if (!_pathIndex.Add(normalized))
            return null;

        var kind = kindOverride ?? DetectKind(normalized, isDirectory);
        var fileSize = ResolveFileSize(normalized, isDirectory);
        var displayName = !string.IsNullOrWhiteSpace(displayNameOverride)
            ? displayNameOverride.Trim()
            : DeriveDisplayName(normalized);

        var item = new ShelfItem
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            DisplayName = displayName,
            SourcePath = normalized,
            IsTempFile = isTempFile,
            FileSize = fileSize,
            AddedAt = DateTimeOffset.Now
        };

        Items.Add(item);
        ItemsChanged?.Invoke(this, EventArgs.Empty);
        return item;
    }

    public int AddPaths(IEnumerable<string> paths)
    {
        if (paths is null)
            return 0;

        var added = 0;
        foreach (var path in paths)
        {
            if (AddPath(path) is not null)
                added++;
        }

        return added;
    }

    /// <summary>
    /// Toggles the pinned state of a persistent local item and reorders <see cref="Items"/> in-place
    /// via <see cref="ObservableCollection{T}.Move"/> so pinned items stay at the top.
    /// Rejects temporary items (<see cref="ShelfItem.IsTempFile"/> is <see langword="true"/>) and
    /// unknown IDs by returning <see langword="false"/> without firing events.
    /// </summary>
    public bool TogglePin(Guid id)
    {
        var index = FindItemIndex(id);
        if (index < 0)
            return false;

        var item = Items[index];
        if (item.IsTempFile)
            return false;

        var nextPinned = !item.IsPinned;
        item.IsPinned = nextPinned;

        var targetIndex = CountOtherPinnedItems(item.Id);
        if (index != targetIndex)
            Items.Move(index, targetIndex);

        ItemsChanged?.Invoke(this, EventArgs.Empty);
        NotifyPinnedPathsChanged();
        return true;
    }

    /// <summary>
    /// Restores persisted pinned paths on startup. Existing files/folders are added (or promoted
    /// to pinned if already present) at the top of <see cref="Items"/> with case-insensitive
    /// deduplication. Missing, blank, or duplicate paths are silently skipped and trigger
    /// <see cref="PinnedPathsChanged"/> so the caller can persist the cleaned list.
    /// </summary>
    public int RestorePinnedItems(IEnumerable<string>? paths)
    {
        if (paths is null)
            return 0;

        var seenInput = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var restoredCount = 0;
        var itemsChanged = false;
        var prunedInvalidOrDuplicate = false;

        foreach (var rawPath in paths)
        {
            var normalized = NormalizePath(rawPath);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                prunedInvalidOrDuplicate = true;
                continue;
            }

            if (!seenInput.Add(normalized))
            {
                prunedInvalidOrDuplicate = true;
                continue;
            }

            var isDirectory = Directory.Exists(normalized);
            var isFile = !isDirectory && File.Exists(normalized);
            if (!isDirectory && !isFile)
            {
                prunedInvalidOrDuplicate = true;
                continue;
            }

            if (_pathIndex.Contains(normalized))
            {
                var existingIndex = FindItemIndexByPath(normalized);
                if (existingIndex >= 0)
                {
                    var existing = Items[existingIndex];
                    if (existing.IsTempFile)
                    {
                        prunedInvalidOrDuplicate = true;
                    }
                    else if (!existing.IsPinned)
                    {
                        existing.IsPinned = true;
                        var targetIndex = CountOtherPinnedItems(existing.Id);
                        if (existingIndex != targetIndex)
                            Items.Move(existingIndex, targetIndex);
                        itemsChanged = true;
                        restoredCount++;
                    }
                }
                continue;
            }

            var item = new ShelfItem
            {
                Id = Guid.NewGuid(),
                Kind = DetectKind(normalized, isDirectory),
                DisplayName = DeriveDisplayName(normalized),
                SourcePath = normalized,
                IsTempFile = false,
                FileSize = ResolveFileSize(normalized, isDirectory),
                AddedAt = DateTimeOffset.Now,
                IsPinned = true
            };

            _pathIndex.Add(normalized);
            var insertIndex = CountPinnedItems();
            Items.Insert(insertIndex, item);
            itemsChanged = true;
            restoredCount++;
        }

        if (itemsChanged)
            ItemsChanged?.Invoke(this, EventArgs.Empty);

        if (prunedInvalidOrDuplicate)
            NotifyPinnedPathsChanged();

        return restoredCount;
    }

    public IReadOnlyList<string> GetPinnedPaths() =>
        Items
            .Where(item => item.IsPinned && !item.IsTempFile && !string.IsNullOrWhiteSpace(item.SourcePath))
            .Select(item => item.SourcePath)
            .ToArray();

    public ShelfItem AddTempImage(byte[] imageBytes, string extension = ".png", string? displayName = null)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        if (imageBytes.Length == 0)
            throw new ArgumentException("Image payload cannot be empty.", nameof(imageBytes));
        if (imageBytes.Length > MaxTempImageBytes)
            throw new ArgumentException($"Image payload exceeds maximum size of {MaxTempImageBytes} bytes.", nameof(imageBytes));

        var safeExt = NormalizeExtension(extension, ".png");
        var filePath = AllocateTempFilePath(safeExt);
        File.WriteAllBytes(filePath, imageBytes);

        var resolvedName = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileName(filePath)
            : displayName.Trim();

        return AddPath(filePath, ShelfItemKind.Image, isTempFile: true, displayNameOverride: resolvedName)
               ?? throw new InvalidOperationException("Failed to register temporary image item.");
    }

    public ShelfItem AddTempText(string text, string? displayName = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Text payload cannot be empty.", nameof(text));

        var filePath = AllocateTempFilePath(".txt");
        File.WriteAllText(filePath, text);

        var resolvedName = string.IsNullOrWhiteSpace(displayName)
            ? DeriveTextPreviewName(text, filePath)
            : displayName.Trim();

        return AddPath(filePath, ShelfItemKind.Text, isTempFile: true, displayNameOverride: resolvedName)
               ?? throw new InvalidOperationException("Failed to register temporary text item.");
    }

    public bool RemoveItem(Guid id)
    {
        var index = FindItemIndex(id);
        if (index < 0)
            return false;

        var item = Items[index];
        Items.RemoveAt(index);
        _pathIndex.Remove(item.SourcePath);

        if (item.IsTempFile)
            TryDeleteFile(item.SourcePath);

        ItemsChanged?.Invoke(this, EventArgs.Empty);
        if (item.IsPinned)
            NotifyPinnedPathsChanged();

        return true;
    }

    /// <summary>
    /// Clears all unpinned items and deletes their temporary files, while preserving pinned items.
    /// </summary>
    public void Clear()
    {
        var removedAny = false;
        var tempFiles = new List<string>();

        for (var i = Items.Count - 1; i >= 0; i--)
        {
            var item = Items[i];
            if (item.IsPinned)
                continue;

            Items.RemoveAt(i);
            _pathIndex.Remove(item.SourcePath);
            if (item.IsTempFile)
                tempFiles.Add(item.SourcePath);
            removedAny = true;
        }

        foreach (var file in tempFiles)
            TryDeleteFile(file);

        if (removedAny)
            ItemsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CleanupTempDirectory()
    {
        Clear();

        try
        {
            if (!Directory.Exists(TempDirectory))
                return;

            foreach (var file in Directory.EnumerateFiles(TempDirectory))
                TryDeleteFile(file);
        }
        catch
        {
            // Best-effort cleanup on shutdown.
        }
    }

    public int RemoveMissingItems()
    {
        var removedCount = 0;
        var removedPinned = false;

        for (var i = Items.Count - 1; i >= 0; i--)
        {
            var item = Items[i];
            if (File.Exists(item.SourcePath) || Directory.Exists(item.SourcePath))
                continue;

            Items.RemoveAt(i);
            _pathIndex.Remove(item.SourcePath);
            if (item.IsTempFile)
                TryDeleteFile(item.SourcePath);
            if (item.IsPinned)
                removedPinned = true;
            removedCount++;
        }

        if (removedCount > 0)
        {
            ItemsChanged?.Invoke(this, EventArgs.Empty);
            if (removedPinned)
                NotifyPinnedPathsChanged();
        }

        return removedCount;
    }

    public string[] GetAllSourcePaths() =>
        Items
            .Select(item => item.SourcePath)
            .Where(path => !string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path)))
            .ToArray();

    private void NotifyPinnedPathsChanged() =>
        PinnedPathsChanged?.Invoke(this, GetPinnedPaths());

    private int FindItemIndex(Guid id)
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].Id == id)
                return i;
        }

        return -1;
    }

    private int FindItemIndexByPath(string normalizedPath)
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (string.Equals(Items[i].SourcePath, normalizedPath, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    private int CountPinnedItems()
    {
        var count = 0;
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].IsPinned)
                count++;
        }

        return count;
    }

    private int CountOtherPinnedItems(Guid excludeId)
    {
        var count = 0;
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].IsPinned && Items[i].Id != excludeId)
                count++;
        }

        return count;
    }

    private string AllocateTempFilePath(string extension)
    {
        Directory.CreateDirectory(TempDirectory);
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var candidate = Path.Combine(TempDirectory, $"clip_{timestamp}{extension}");
        var suffix = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(TempDirectory, $"clip_{timestamp}_{suffix}{extension}");
            suffix++;
        }

        return candidate;
    }

    private static string NormalizePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return string.Empty;

        var cleaned = BoxManager.CleanTargetPath(rawPath).Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
            return string.Empty;

        try
        {
            var full = Path.GetFullPath(cleaned);
            // Strip trailing directory separators except for drive roots (e.g., C:\).
            var root = Path.GetPathRoot(full);
            if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full;
        }
        catch
        {
            return cleaned;
        }
    }

    private static ShelfItemKind DetectKind(string normalizedPath, bool isDirectory)
    {
        if (isDirectory)
            return ShelfItemKind.Folder;

        var ext = Path.GetExtension(normalizedPath);
        if (!string.IsNullOrEmpty(ext) && ImageExtensions.Contains(ext))
            return ShelfItemKind.Image;

        return ShelfItemKind.File;
    }

    private static long ResolveFileSize(string normalizedPath, bool isDirectory)
    {
        if (isDirectory)
            return 0;

        try
        {
            var info = new FileInfo(normalizedPath);
            return info.Exists ? info.Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static string DeriveDisplayName(string normalizedPath)
    {
        var name = Path.GetFileName(normalizedPath);
        return string.IsNullOrWhiteSpace(name) ? normalizedPath : name;
    }

    private static string DeriveTextPreviewName(string text, string fallbackFilePath)
    {
        var firstLine = text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(firstLine))
            return Path.GetFileName(fallbackFilePath);

        const int maxLen = 28;
        var preview = firstLine.Length > maxLen ? $"{firstLine[..maxLen]}…" : firstLine;
        return $"{preview}.txt";
    }

    private static string NormalizeExtension(string? extension, string fallback)
    {
        if (string.IsNullOrWhiteSpace(extension))
            return fallback;

        var trimmed = extension.Trim().TrimStart('.');
        var cleanChars = trimmed.Where(char.IsAsciiLetterOrDigit).Take(10).ToArray();
        return cleanChars.Length == 0 ? fallback : $".{new string(cleanChars)}";
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignore transient lock or already-deleted temp files.
        }
    }
}
