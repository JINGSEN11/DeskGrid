using System.Collections.Specialized;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public static class DropShelfServiceTests
{
    private static string CreateTempTestDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "DeskGridTests", $"shelf_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    [TestFact]
    public static void AddPath_DeduplicatesAndDetectsKindAndSize()
    {
        var root = CreateTempTestDir();
        try
        {
            var filePath = Path.Combine(root, "report.pdf");
            File.WriteAllBytes(filePath, new byte[128]);
            var imagePath = Path.Combine(root, "photo.png");
            File.WriteAllBytes(imagePath, new byte[64]);
            var folderPath = Path.Combine(root, "MyFolder");
            Directory.CreateDirectory(folderPath);

            var shelfDir = Path.Combine(root, "Shelf");
            var service = new DropShelfService(shelfDir);

            var added1 = service.AddPath(filePath);
            var dup = service.AddPath(filePath.ToUpperInvariant());
            var addedImg = service.AddPath(imagePath);
            var addedDir = service.AddPath(folderPath + Path.DirectorySeparatorChar);

            AssertEx.True(added1 is not null);
            AssertEx.True(dup is null, "Duplicate path should be ignored.");
            AssertEx.Equal(ShelfItemKind.File, added1!.Kind);
            AssertEx.Equal(128L, added1.FileSize);
            AssertEx.False(added1.IsTempFile);

            AssertEx.True(addedImg is not null);
            AssertEx.Equal(ShelfItemKind.Image, addedImg!.Kind);

            AssertEx.True(addedDir is not null);
            AssertEx.Equal(ShelfItemKind.Folder, addedDir!.Kind);
            AssertEx.Equal(0L, addedDir.FileSize);

            AssertEx.Equal(3, service.Items.Count);
            AssertEx.Equal(3, service.GetAllSourcePaths().Length);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void AddTempTextAndImage_CreatesFilesAndDeletesOnRemoveOrClear()
    {
        var root = CreateTempTestDir();
        try
        {
            var shelfDir = Path.Combine(root, "Shelf");
            var service = new DropShelfService(shelfDir);

            var textItem = service.AddTempText("Hello Drop Shelf\nSecond line");
            var imageItem = service.AddTempImage([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], ".png");

            AssertEx.True(textItem.IsTempFile);
            AssertEx.Equal(ShelfItemKind.Text, textItem.Kind);
            AssertEx.True(File.Exists(textItem.SourcePath));
            AssertEx.True(textItem.SourcePath.StartsWith(shelfDir, StringComparison.OrdinalIgnoreCase));

            AssertEx.True(imageItem.IsTempFile);
            AssertEx.Equal(ShelfItemKind.Image, imageItem.Kind);
            AssertEx.True(File.Exists(imageItem.SourcePath));
            AssertEx.True(Path.GetFileName(imageItem.SourcePath).StartsWith("clip_", StringComparison.OrdinalIgnoreCase));

            AssertEx.True(service.RemoveItem(textItem.Id));
            AssertEx.False(File.Exists(textItem.SourcePath), "Removed temp text file must be deleted.");
            AssertEx.True(File.Exists(imageItem.SourcePath), "Remaining temp image file must stay.");

            service.Clear();
            AssertEx.Equal(0, service.Items.Count);
            AssertEx.False(File.Exists(imageItem.SourcePath), "Cleared temp image file must be deleted.");
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void RemoveItem_DoesNotDeleteUserSourceFile()
    {
        var root = CreateTempTestDir();
        try
        {
            var userFile = Path.Combine(root, "important.docx");
            File.WriteAllText(userFile, "do not delete");

            var service = new DropShelfService(Path.Combine(root, "Shelf"));
            var item = service.AddPath(userFile)!;

            AssertEx.True(service.RemoveItem(item.Id));
            AssertEx.True(File.Exists(userFile), "User source file must never be deleted.");

            service.AddPath(userFile);
            service.Clear();
            AssertEx.True(File.Exists(userFile), "User source file must never be deleted on clear.");
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void AddPath_RejectsNonExistentPaths()
    {
        var root = CreateTempTestDir();
        try
        {
            var service = new DropShelfService(Path.Combine(root, "Shelf"));
            var missingPath = Path.Combine(root, "does_not_exist.pdf");

            var added = service.AddPath(missingPath);
            AssertEx.True(added is null, "Non-existent path must be rejected.");
            AssertEx.Equal(0, service.Items.Count);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void RemoveMissingItems_CleansDeletedFileEntries()
    {
        var root = CreateTempTestDir();
        try
        {
            var fileKeep = Path.Combine(root, "keep.txt");
            var fileDelete = Path.Combine(root, "gone.txt");
            File.WriteAllText(fileKeep, "keep");
            File.WriteAllText(fileDelete, "gone");

            var service = new DropShelfService(Path.Combine(root, "Shelf"));
            service.AddPath(fileKeep);
            service.AddPath(fileDelete);
            AssertEx.Equal(2, service.Items.Count);

            File.Delete(fileDelete);
            AssertEx.Equal(1, service.GetAllSourcePaths().Length);

            var removed = service.RemoveMissingItems();
            AssertEx.Equal(1, removed);
            AssertEx.Equal(1, service.Items.Count);
            AssertEx.Equal(Path.GetFullPath(fileKeep), service.Items[0].SourcePath);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void AddTempImage_SanitizesTraversalExtension()
    {
        var root = CreateTempTestDir();
        try
        {
            var shelfDir = Path.Combine(root, "Shelf");
            var service = new DropShelfService(shelfDir);
            var item = service.AddTempImage([0x89, 0x50, 0x4E, 0x47], @"..\..\evil.exe");

            AssertEx.True(File.Exists(item.SourcePath));
            AssertEx.True(Path.GetFullPath(item.SourcePath).StartsWith(Path.GetFullPath(shelfDir), StringComparison.OrdinalIgnoreCase),
                "Sanitized temp file must stay inside Shelf directory.");
            AssertEx.False(item.SourcePath.Contains("..", StringComparison.Ordinal));
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void Clear_PreservesPinnedFileAndFolder_ClearsUnpinnedAndDeletesTempFiles()
    {
        var root = CreateTempTestDir();
        try
        {
            var pinnedFile = Path.Combine(root, "spec.md");
            var pinnedFolder = Path.Combine(root, "DocsFolder");
            var unpinnedFile = Path.Combine(root, "draft.txt");
            File.WriteAllText(pinnedFile, "# Spec");
            Directory.CreateDirectory(pinnedFolder);
            File.WriteAllText(unpinnedFile, "draft");

            var service = new DropShelfService(Path.Combine(root, "Shelf"));
            var fileItem = service.AddPath(pinnedFile)!;
            var folderItem = service.AddPath(pinnedFolder)!;
            var unpinnedItem = service.AddPath(unpinnedFile)!;
            var tempText = service.AddTempText("temporary note");
            var tempImage = service.AddTempImage([0x89, 0x50, 0x4E, 0x47], ".png");

            AssertEx.True(service.TogglePin(fileItem.Id));
            AssertEx.True(service.TogglePin(folderItem.Id));
            AssertEx.Equal(5, service.Items.Count);

            var pinnedChangedCount = 0;
            service.PinnedPathsChanged += (_, _) => pinnedChangedCount++;

            service.Clear();

            AssertEx.Equal(2, service.Items.Count, "Clear must retain only pinned items.");
            AssertEx.True(service.Items.All(i => i.IsPinned));
            AssertEx.Equal(fileItem.Id, service.Items[0].Id);
            AssertEx.Equal(folderItem.Id, service.Items[1].Id);
            AssertEx.False(service.Items.Any(i => i.Id == unpinnedItem.Id));
            AssertEx.False(File.Exists(tempText.SourcePath), "Unpinned temp text file must be deleted on Clear.");
            AssertEx.False(File.Exists(tempImage.SourcePath), "Unpinned temp image file must be deleted on Clear.");
            AssertEx.True(File.Exists(unpinnedFile), "Unpinned local user file must never be deleted on disk.");
            AssertEx.Equal(0, pinnedChangedCount, "Clear must not alter pinned paths.");
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void TogglePin_RejectsTempItemsWithoutFiringEvents()
    {
        var root = CreateTempTestDir();
        try
        {
            var service = new DropShelfService(Path.Combine(root, "Shelf"));
            var tempText = service.AddTempText("clipboard snippet");
            var tempImage = service.AddTempImage([0x89, 0x50, 0x4E, 0x47], ".png");

            var itemsChangedCount = 0;
            var pinnedChangedCount = 0;
            service.ItemsChanged += (_, _) => itemsChangedCount++;
            service.PinnedPathsChanged += (_, _) => pinnedChangedCount++;

            AssertEx.False(service.TogglePin(tempText.Id), "Temporary text item cannot be pinned.");
            AssertEx.False(service.TogglePin(tempImage.Id), "Temporary image item cannot be pinned.");
            AssertEx.False(service.TogglePin(Guid.NewGuid()), "Unknown id must return false.");
            AssertEx.False(tempText.IsPinned);
            AssertEx.False(tempImage.IsPinned);
            AssertEx.Equal(0, itemsChangedCount);
            AssertEx.Equal(0, pinnedChangedCount);
            AssertEx.Equal(0, service.GetPinnedPaths().Count);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void RestorePinnedItems_RestoresValid_FiltersMissing_AndDeduplicatesCaseInsensitively()
    {
        var root = CreateTempTestDir();
        try
        {
            var existingDoc = Path.Combine(root, "notes.docx");
            var existingFolder = Path.Combine(root, "Workspace");
            var missingFile = Path.Combine(root, "deleted.pdf");
            File.WriteAllText(existingDoc, "doc");
            Directory.CreateDirectory(existingFolder);

            var service = new DropShelfService(Path.Combine(root, "Shelf"));
            // Pre-add existingDoc as unpinned to verify case-insensitive deduplication with existing items
            var preExisting = service.AddPath(existingDoc)!;
            AssertEx.False(preExisting.IsPinned);

            var snapshots = new List<IReadOnlyList<string>>();
            service.PinnedPathsChanged += (_, paths) => snapshots.Add(paths);

            var restored = service.RestorePinnedItems([
                "   ",
                existingDoc.ToUpperInvariant(),
                missingFile,
                existingFolder,
                existingFolder.ToLowerInvariant() + Path.DirectorySeparatorChar
            ]);

            AssertEx.Equal(2, restored);
            AssertEx.Equal(2, service.Items.Count, "Duplicate and missing paths must not create extra entries.");
            AssertEx.True(service.Items[0].IsPinned);
            AssertEx.True(service.Items[1].IsPinned);
            AssertEx.Equal(Path.GetFullPath(existingDoc), service.Items[0].SourcePath);
            AssertEx.Equal(Path.GetFullPath(existingFolder), service.Items[1].SourcePath);

            AssertEx.Equal(1, snapshots.Count, "Pruning missing/duplicate/blank paths must trigger PinnedPathsChanged.");
            AssertEx.Equal(2, snapshots[0].Count);
            AssertEx.Equal(Path.GetFullPath(existingDoc), snapshots[0][0]);
            AssertEx.Equal(Path.GetFullPath(existingFolder), snapshots[0][1]);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void TogglePin_MovesInPlace_NotifiesPropertyChanged_AndPublishesFullPinnedPaths()
    {
        var root = CreateTempTestDir();
        try
        {
            var fileA = Path.Combine(root, "a.txt");
            var fileB = Path.Combine(root, "b.md");
            var fileC = Path.Combine(root, "c.pdf");
            File.WriteAllText(fileA, "a");
            File.WriteAllText(fileB, "b");
            File.WriteAllText(fileC, "c");

            var service = new DropShelfService(Path.Combine(root, "Shelf"));
            var itemA = service.AddPath(fileA)!;
            var itemB = service.AddPath(fileB)!;
            var itemC = service.AddPath(fileC)!;

            var collectionActions = new List<NotifyCollectionChangedAction>();
            service.Items.CollectionChanged += (_, e) => collectionActions.Add(e.Action);

            var propertyChangedNames = new List<string?>();
            itemC.PropertyChanged += (_, e) => propertyChangedNames.Add(e.PropertyName);

            var snapshots = new List<IReadOnlyList<string>>();
            service.PinnedPathsChanged += (_, paths) => snapshots.Add(paths);

            // Pin C -> moves to index 0 via ObservableCollection.Move
            AssertEx.True(service.TogglePin(itemC.Id));
            AssertEx.True(itemC.IsPinned);
            AssertEx.Equal(itemC.Id, service.Items[0].Id);
            AssertEx.True(propertyChangedNames.Contains(nameof(ShelfItem.IsPinned)));
            AssertEx.True(collectionActions.Contains(NotifyCollectionChangedAction.Move));
            AssertEx.False(collectionActions.Contains(NotifyCollectionChangedAction.Reset), "TogglePin must move in-place without rebuilding collection.");
            AssertEx.Equal(1, snapshots.Count);
            AssertEx.Equal(1, snapshots[0].Count);
            AssertEx.Equal(Path.GetFullPath(fileC), snapshots[0][0]);

            // Pin B -> moves to index 1 (below C, above unpinned A)
            AssertEx.True(service.TogglePin(itemB.Id));
            AssertEx.Equal(itemC.Id, service.Items[0].Id);
            AssertEx.Equal(itemB.Id, service.Items[1].Id);
            AssertEx.Equal(itemA.Id, service.Items[2].Id);
            AssertEx.Equal(2, snapshots.Count);
            AssertEx.Equal(2, snapshots[1].Count);
            AssertEx.Equal(Path.GetFullPath(fileC), snapshots[1][0]);
            AssertEx.Equal(Path.GetFullPath(fileB), snapshots[1][1]);

            // Unpin C -> moves below remaining pinned item B, and triggers PinnedPathsChanged with [B]
            AssertEx.True(service.TogglePin(itemC.Id));
            AssertEx.False(itemC.IsPinned);
            AssertEx.Equal(itemB.Id, service.Items[0].Id);
            AssertEx.Equal(itemC.Id, service.Items[1].Id);
            AssertEx.Equal(3, snapshots.Count);
            AssertEx.Equal(1, snapshots[2].Count);
            AssertEx.Equal(Path.GetFullPath(fileB), snapshots[2][0]);

            // Unpin B -> triggers PinnedPathsChanged with empty list
            AssertEx.True(service.TogglePin(itemB.Id));
            AssertEx.Equal(4, snapshots.Count);
            AssertEx.Equal(0, snapshots[3].Count);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void AddPath_DuplicateOfPinnedPath_DoesNotCreateDuplicate()
    {
        var root = CreateTempTestDir();
        try
        {
            var pinnedFolder = Path.Combine(root, "PinnedDir");
            Directory.CreateDirectory(pinnedFolder);

            var service = new DropShelfService(Path.Combine(root, "Shelf"));
            var item = service.AddPath(pinnedFolder)!;
            AssertEx.True(service.TogglePin(item.Id));

            var dupExact = service.AddPath(pinnedFolder);
            var dupUpperWithSlash = service.AddPath(pinnedFolder.ToUpperInvariant() + Path.DirectorySeparatorChar);

            AssertEx.True(dupExact is null, "Re-adding an already pinned path must return null.");
            AssertEx.True(dupUpperWithSlash is null, "Case/slash variant of pinned path must be deduplicated.");
            AssertEx.Equal(1, service.Items.Count);
            AssertEx.True(service.Items[0].IsPinned);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void RemoveMissingItems_WhenPinnedItemBecomesMissing_UpdatesPinnedPaths()
    {
        var root = CreateTempTestDir();
        try
        {
            var keepPinned = Path.Combine(root, "keep.md");
            var gonePinned = Path.Combine(root, "gone.pdf");
            File.WriteAllText(keepPinned, "keep");
            File.WriteAllText(gonePinned, "gone");

            var service = new DropShelfService(Path.Combine(root, "Shelf"));
            var keepItem = service.AddPath(keepPinned)!;
            var goneItem = service.AddPath(gonePinned)!;
            AssertEx.True(service.TogglePin(keepItem.Id));
            AssertEx.True(service.TogglePin(goneItem.Id));

            var snapshots = new List<IReadOnlyList<string>>();
            service.PinnedPathsChanged += (_, paths) => snapshots.Add(paths);

            File.Delete(gonePinned);
            var removed = service.RemoveMissingItems();

            AssertEx.Equal(1, removed);
            AssertEx.Equal(1, service.Items.Count);
            AssertEx.Equal(keepItem.Id, service.Items[0].Id);
            AssertEx.Equal(1, snapshots.Count, "Removing a missing pinned item must trigger PinnedPathsChanged.");
            AssertEx.Equal(1, snapshots[0].Count);
            AssertEx.Equal(Path.GetFullPath(keepPinned), snapshots[0][0]);

            // Removing the remaining pinned item manually also triggers PinnedPathsChanged with empty set
            AssertEx.True(service.RemoveItem(keepItem.Id));
            AssertEx.Equal(2, snapshots.Count);
            AssertEx.Equal(0, snapshots[1].Count);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    [TestFact]
    public static void ConfigService_Sanitize_FiltersBlankAndDeduplicatesPinnedPathsCaseInsensitively()
    {
        var root = CreateTempTestDir();
        try
        {
            var cfgDir = Path.Combine(root, "cfg");
            var svc = new ConfigService(cfgDir);

            var cfg = new AppConfig
            {
                DropShelf = new DropShelfSettings
                {
                    PinnedPaths =
                    [
                        "",
                        "   ",
                        @"  C:\Docs\Report.md  ",
                        @"c:\docs\report.md",
                        @"D:\Projects\DeskGrid\",
                        @"d:\projects\deskgrid",
                        @"C:\"
                    ]
                }
            };

            svc.Save(cfg);
            var reloaded = svc.LoadOrCreate(() => new AppConfig());

            AssertEx.Equal(3, reloaded.DropShelf.PinnedPaths.Count);
            AssertEx.Equal(@"C:\Docs\Report.md", reloaded.DropShelf.PinnedPaths[0]);
            AssertEx.Equal(@"D:\Projects\DeskGrid", reloaded.DropShelf.PinnedPaths[1]);
            AssertEx.Equal(@"C:\", reloaded.DropShelf.PinnedPaths[2]);
        }
        finally
        {
            TryDeleteDir(root);
        }
    }
}
