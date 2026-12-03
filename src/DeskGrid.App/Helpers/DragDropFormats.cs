using System.Diagnostics;
using System.IO;
using System.Windows;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Helpers;

public enum InternalDragSource
{
    Box,
    Dock
}

public sealed record InternalDragPayload(
    InternalDragSource Source,
    string? SourceBoxId,
    string ItemId,
    string TargetPath,
    string DisplayName,
    bool IsPinned = false);

public sealed record DroppedEntry(
    string TargetPath,
    string? DisplayName,
    bool IsSystemShellItem);

public static class DragDropFormats
{
    public const string InternalItemFormat = "DeskGrid.InternalDragPayload";
    public const string ShellIdListArrayFormat = "Shell IDList Array";

    public static DataObject CreateDataObject(InternalDragPayload payload)
    {
        var data = new DataObject();
        data.SetData(InternalItemFormat, payload);

        if (!string.IsNullOrWhiteSpace(payload.TargetPath) &&
            (File.Exists(payload.TargetPath) || Directory.Exists(payload.TargetPath)))
        {
            data.SetFileDropList([payload.TargetPath]);
        }

        return data;
    }

    public static InternalDragPayload? TryGetInternalPayload(IDataObject data)
    {
        if (data is null)
            return null;

        try
        {
            if (data.GetDataPresent(InternalItemFormat) &&
                data.GetData(InternalItemFormat) is InternalDragPayload payload)
            {
                return payload;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[DragDropFormats] Failed to read '{InternalItemFormat}': {ex}");
        }

        return null;
    }

    public static bool CanAcceptDrop(IDataObject data, bool allowSystemShellItems = true)
    {
        if (data is null)
            return false;

        var internalPayload = TryGetInternalPayload(data);
        if (internalPayload is not null && !string.IsNullOrWhiteSpace(internalPayload.TargetPath))
        {
            if (!allowSystemShellItems && SystemShellCatalog.IsShellClsidPath(internalPayload.TargetPath))
                return false;

            return true;
        }

        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop))
                return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[DragDropFormats] Failed to check FileDrop presence: {ex}");
        }

        if (allowSystemShellItems)
        {
            try
            {
                if (data.GetDataPresent(ShellIdListArrayFormat))
                    return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DragDropFormats] Failed to check '{ShellIdListArrayFormat}' presence: {ex}");
            }
        }

        return false;
    }

    public static IReadOnlyList<DroppedEntry> GetDroppedEntries(IDataObject data)
    {
        if (data is null)
            return Array.Empty<DroppedEntry>();

        var internalPayload = TryGetInternalPayload(data);
        if (internalPayload is not null && !string.IsNullOrWhiteSpace(internalPayload.TargetPath))
        {
            var isSystem = SystemShellCatalog.TryNormalizeShellPath(internalPayload.TargetPath, out var canonicalShell);
            var targetPath = isSystem ? canonicalShell : BoxManager.CleanTargetPath(internalPayload.TargetPath);
            if (!string.IsNullOrWhiteSpace(targetPath))
            {
                var displayName = string.IsNullOrWhiteSpace(internalPayload.DisplayName)
                    ? null
                    : internalPayload.DisplayName.Trim();
                return [new DroppedEntry(targetPath, displayName, isSystem)];
            }
        }

        var entries = new List<DroppedEntry>();
        var indexByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        void AddOrMerge(string? rawPath, string? displayName, bool isSystemHint)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                return;

            var isSystem = isSystemHint;
            string normalizedPath;
            if (SystemShellCatalog.TryNormalizeShellPath(rawPath, out var canonicalShell))
            {
                normalizedPath = canonicalShell;
                isSystem = true;
            }
            else
            {
                normalizedPath = BoxManager.CleanTargetPath(rawPath);
            }

            if (string.IsNullOrWhiteSpace(normalizedPath))
                return;

            var key = BoxManager.NormalizeTargetPathForComparison(normalizedPath);
            if (string.IsNullOrWhiteSpace(key))
                return;

            var cleanedName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();

            if (indexByKey.TryGetValue(key, out var existingIndex))
            {
                var existing = entries[existingIndex];
                var mergedName = !string.IsNullOrWhiteSpace(existing.DisplayName)
                    ? existing.DisplayName
                    : cleanedName;
                var mergedIsSystem = existing.IsSystemShellItem || isSystem;

                if (!string.Equals(existing.DisplayName, mergedName, StringComparison.Ordinal) ||
                    existing.IsSystemShellItem != mergedIsSystem)
                {
                    entries[existingIndex] = existing with
                    {
                        DisplayName = mergedName,
                        IsSystemShellItem = mergedIsSystem
                    };
                }
                return;
            }

            indexByKey[key] = entries.Count;
            entries.Add(new DroppedEntry(normalizedPath, cleanedName, isSystem));
        }

        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop) &&
                data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (var file in files)
                    AddOrMerge(file, displayName: null, isSystemHint: false);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[DragDropFormats] Failed to read FileDrop entries: {ex}");
        }

        var cidaBytes = TryReadShellIdListBytes(data);
        if (cidaBytes is { Length: > 0 })
        {
            var shellItems = ShellNamespaceHelper.ParseShellIdListArray(cidaBytes);
            foreach (var item in shellItems)
                AddOrMerge(item.TargetPath, item.DisplayName, item.IsSystemShellItem);
        }

        return entries;
    }

    public static string[] GetDroppedPaths(IDataObject data) =>
        GetDroppedEntries(data).Select(e => e.TargetPath).ToArray();

    private static byte[]? TryReadShellIdListBytes(IDataObject data)
    {
        try
        {
            if (!data.GetDataPresent(ShellIdListArrayFormat))
                return null;

            var raw = data.GetData(ShellIdListArrayFormat);
            switch (raw)
            {
                case byte[] bytes:
                    return bytes;
                case MemoryStream memoryStream:
                    return memoryStream.ToArray();
                case Stream stream:
                {
                    if (stream.CanSeek)
                        stream.Position = 0;

                    using var copy = new MemoryStream();
                    stream.CopyTo(copy);
                    return copy.ToArray();
                }
                default:
                    return null;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[DragDropFormats] Failed to read '{ShellIdListArrayFormat}': {ex}");
            return null;
        }
    }
}
