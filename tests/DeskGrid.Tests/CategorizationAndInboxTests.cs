using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public sealed class CategorizationAndInboxTests
{
    [TestFact]
    public void CategorizationGuide_FiltersDeskGridExeAndCreatesOnlyCheckedCustomNamedBoxes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "DeskGridCatGuideTests_" + Guid.NewGuid().ToString("N"));
        var personalDesktop = Path.Combine(tempRoot, "UserDesktop");
        var publicDesktop = Path.Combine(tempRoot, "PublicDesktop");
        try
        {
            Directory.CreateDirectory(personalDesktop);
            Directory.CreateDirectory(publicDesktop);

            // Ignored entries
            File.WriteAllText(Path.Combine(personalDesktop, "desktop.ini"), "[.ShellClassInfo]");
            File.WriteAllText(Path.Combine(personalDesktop, "DeskGrid.exe"), "binary");
            File.WriteAllText(Path.Combine(personalDesktop, "DeskGrid.lnk"), "shortcut");
            File.WriteAllText(Path.Combine(personalDesktop, "dl.crdownload"), "temp");
            File.WriteAllText(Path.Combine(personalDesktop, "work.tmp"), "temp");
            File.WriteAllText(Path.Combine(personalDesktop, "movie.part"), "temp");

            // Categorized entries across groups (Steam + Discord -> GamesAndEntertainment)
            File.WriteAllText(Path.Combine(personalDesktop, "Steam.lnk"), "app");
            File.WriteAllText(Path.Combine(publicDesktop, "Discord.lnk"), "app");
            File.WriteAllText(Path.Combine(personalDesktop, "Spec.docx"), "doc");
            File.WriteAllText(Path.Combine(personalDesktop, "Cover.png"), "media");
            File.WriteAllText(Path.Combine(publicDesktop, "Installer.msi"), "installer");
            Directory.CreateDirectory(Path.Combine(personalDesktop, "MyFolder"));
            File.WriteAllText(Path.Combine(personalDesktop, "custom.xyz"), "other");

            var scan = DesktopOrganizerService.ScanDesktop([personalDesktop, publicDesktop]);
            AssertEx.Equal(7, scan.TotalCount, "Should exclude desktop.ini, DeskGrid.exe, DeskGrid.lnk, and temp files.");
            AssertEx.Equal(5, scan.CategorySummaries.Count, "Should produce only the 5 non-empty groups and hide empty ones.");
            AssertEx.Equal("游戏与娱乐", DesktopOrganizerService.GetCategoryTitle(DesktopCategory.GamesAndEntertainment));
            AssertEx.Equal("开发与工具", DesktopOrganizerService.GetCategoryTitle(DesktopCategory.DevAndTools));
            AssertEx.Equal("外设与系统", DesktopOrganizerService.GetCategoryTitle(DesktopCategory.PeripheralsAndSystem));
            AssertEx.Equal("办公与网盘", DesktopOrganizerService.GetCategoryTitle(DesktopCategory.OfficeAndCloud));
            AssertEx.Equal("常用软件", DesktopOrganizerService.GetCategoryTitle(DesktopCategory.Applications));
            AssertEx.Equal("文档与办公", DesktopOrganizerService.GetCategoryTitle(DesktopCategory.Documents));
            AssertEx.Equal("图片与影音", DesktopOrganizerService.GetCategoryTitle(DesktopCategory.Media));
            AssertEx.Equal("压缩与安装包", DesktopOrganizerService.GetCategoryTitle(DesktopCategory.Archives));
            AssertEx.Equal("文件夹与其它", DesktopOrganizerService.GetCategoryTitle(DesktopCategory.FoldersAndOthers));

            // User checks ONLY GamesAndEntertainment (renamed "游戏") and Documents (renamed "工作"), unchecks the rest
            var selections = new[]
            {
                new DesktopCategorySelection(DesktopCategory.GamesAndEntertainment, "游戏", IsSelected: true),
                new DesktopCategorySelection(DesktopCategory.Documents, "工作", IsSelected: true),
                new DesktopCategorySelection(DesktopCategory.Media, "图片与影音", IsSelected: false),
                new DesktopCategorySelection(DesktopCategory.Archives, "压缩与安装包", IsSelected: false),
                new DesktopCategorySelection(DesktopCategory.FoldersAndOthers, "文件夹与其它", IsSelected: false)
            };

            var config = FirstRunInitializer.CreateFirstRunShellConfig(1920, 1040);
            var created = FirstRunInitializer.ApplyCategorizationSelections(
                config,
                scan,
                selections,
                replaceExistingBoxes: true,
                workAreaWidth: 1920,
                workAreaHeight: 1040);

            AssertEx.Equal(2, created);
            AssertEx.Equal(2, config.Boxes.Count);
            AssertEx.True(config.HideNativeDesktopIcons);
            AssertEx.True(config.HasCompletedFirstRunPrompt);
            AssertEx.Equal("游戏", config.Boxes[0].Title);
            AssertEx.Equal(2, config.Boxes[0].VirtualItems.Count);
            AssertEx.Equal("工作", config.Boxes[1].Title);
            AssertEx.Equal(1, config.Boxes[1].VirtualItems.Count);
            AssertEx.True(config.Boxes.All(b => b.Mode == BoxMode.Virtual));

            // Original files on disk remain completely untouched
            AssertEx.True(File.Exists(Path.Combine(personalDesktop, "Spec.docx")));
            AssertEx.True(File.Exists(Path.Combine(publicDesktop, "Installer.msi")));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestFact]
    public void DefaultInbox_MutualExclusivityFallbackFolderPortalExclusionDedupeAndUndo()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "DeskGridInboxTests_" + Guid.NewGuid().ToString("N"));
        var cfgDir = Path.Combine(tempRoot, "cfg");
        var desktopDir = Path.Combine(tempRoot, "Desktop");
        var otherDir = Path.Combine(tempRoot, "Other");
        try
        {
            Directory.CreateDirectory(desktopDir);
            Directory.CreateDirectory(otherDir);

            var newFile = Path.Combine(desktopDir, "FreshNote.txt");
            File.WriteAllText(newFile, "hello inbox");

            var cfgSvc = new ConfigService(cfgDir);
            var cfg = new AppConfig();
            using var mgr = new BoxManager(cfg, cfgSvc);

            // 1. No Virtual boxes at all -> returns null and NEVER auto-creates a box
            AssertEx.True(mgr.ResolveDefaultInboxBox() is null);
            AssertEx.True(mgr.TryRouteNewDesktopItemToInbox(newFile) is null);
            AssertEx.Equal(0, cfg.Boxes.Count);

            // 2. Two virtual boxes, both IsDefaultInbox = false -> falls back to first Virtual box
            var boxA = mgr.CreateBox("工作", BoxMode.Virtual);
            var boxB = mgr.CreateBox("收集箱", BoxMode.Virtual);
            AssertEx.False(boxA.IsDefaultInbox);
            AssertEx.False(boxB.IsDefaultInbox);
            AssertEx.Equal(boxA.Id, mgr.ResolveDefaultInboxBox()?.Id);

            // 3. Designate boxB as default inbox -> mutually exclusive with boxA & persists
            AssertEx.True(mgr.SetDefaultInboxBox(boxB.Id, true));
            AssertEx.False(boxA.IsDefaultInbox);
            AssertEx.True(boxB.IsDefaultInbox);
            AssertEx.Equal(boxB.Id, mgr.ResolveDefaultInboxBox()?.Id);

            // Switch to boxA -> boxB automatically unchecked
            AssertEx.True(mgr.SetDefaultInboxBox(boxA.Id, true));
            AssertEx.True(boxA.IsDefaultInbox);
            AssertEx.False(boxB.IsDefaultInbox);

            // Route new desktop file -> lands in boxA, dedupes repeat call, and Undo removes virtual item only
            var routed = mgr.TryRouteNewDesktopItemToInbox(newFile);
            AssertEx.True(routed is not null);
            AssertEx.Equal(boxA.Id, routed!.BoxId);
            AssertEx.Equal("工作", routed.BoxTitle);
            AssertEx.Equal("FreshNote.txt", routed.DisplayName);
            AssertEx.True(mgr.TryRouteNewDesktopItemToInbox(newFile) is null, "Duplicate path must be deduplicated.");

            // Undo removes virtual reference without touching disk file
            AssertEx.True(mgr.RemoveVirtualItem(routed.BoxId, routed.ItemId));
            AssertEx.Equal(0, mgr.GetItems(boxA.Id).Count);
            AssertEx.True(File.Exists(newFile), "Undo MUST NOT delete the real desktop file.");

            // 4. Setting disabled -> routing returns null
            cfg.Behavior.AutoRouteNewDesktopIconsToInbox = false;
            AssertEx.True(mgr.TryRouteNewDesktopItemToInbox(newFile) is null);
            cfg.Behavior.AutoRouteNewDesktopIconsToInbox = true;

            // 5. File already covered by a FolderPortal box pointing to Desktop -> skip virtual inbox routing
            var portalBox = mgr.CreateBox("桌面目录", BoxMode.FolderPortal, desktopDir);
            AssertEx.False(mgr.SetDefaultInboxBox(portalBox.Id, true), "FolderPortal box cannot be default virtual inbox.");
            AssertEx.True(mgr.IsPathCoveredByFolderPortal(newFile));
            AssertEx.True(mgr.TryRouteNewDesktopItemToInbox(newFile) is null);

            // File in another folder not covered by portal -> still routes cleanly
            var otherFile = Path.Combine(otherDir, "PublicApp.lnk");
            File.WriteAllText(otherFile, "shortcut");
            var routedOther = mgr.TryRouteNewDesktopItemToInbox(otherFile);
            AssertEx.True(routedOther is not null);
            AssertEx.Equal(boxA.Id, routedOther!.BoxId);

            // 6. Sanitize enforces single IsDefaultInbox on Virtual boxes only
            boxA.IsDefaultInbox = true;
            boxB.IsDefaultInbox = true;
            portalBox.IsDefaultInbox = true;
            cfgSvc.Save(cfg);
            var reloaded = cfgSvc.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(1, reloaded.Boxes.Count(b => b.IsDefaultInbox));
            AssertEx.False(reloaded.Boxes.First(b => b.Mode == BoxMode.FolderPortal).IsDefaultInbox);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestFact]
    public async Task DesktopWatcherService_FiltersIgnoredEntriesAndDebouncesCreatedAndRenamed()
    {
        // Static filter checks
        AssertEx.True(DesktopWatcherService.ShouldIgnorePath(@"C:\Users\Demo\Desktop\desktop.ini"));
        AssertEx.True(DesktopWatcherService.ShouldIgnorePath(@"C:\Users\Demo\Desktop\DeskGrid.exe"));
        AssertEx.True(DesktopWatcherService.ShouldIgnorePath(@"C:\Users\Demo\Desktop\DeskGrid.lnk"));
        AssertEx.True(DesktopWatcherService.ShouldIgnorePath(@"C:\Users\Demo\Desktop\download.tmp"));
        AssertEx.True(DesktopWatcherService.ShouldIgnorePath(@"C:\Users\Demo\Desktop\installer.crdownload"));
        AssertEx.True(DesktopWatcherService.ShouldIgnorePath(@"C:\Users\Demo\Desktop\movie.part"));
        AssertEx.False(DesktopWatcherService.ShouldIgnorePath(@"C:\Users\Demo\Desktop\Report.pdf"));
        AssertEx.False(DesktopWatcherService.ShouldIgnorePath(@"C:\Users\Public\Desktop\VSCode.lnk"));

        var tempRoot = Path.Combine(Path.GetTempPath(), "DeskGridWatcherTests_" + Guid.NewGuid().ToString("N"));
        var personalDesktop = Path.Combine(tempRoot, "UserDesktop");
        var publicDesktop = Path.Combine(tempRoot, "PublicDesktop");
        try
        {
            Directory.CreateDirectory(personalDesktop);
            Directory.CreateDirectory(publicDesktop);

            var detected = new List<string>();
            var detectedLock = new object();
            var twoDetectedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            using var watcher = new DesktopWatcherService([personalDesktop, publicDesktop], debounceMs: 120);
            watcher.DesktopItemDetected += (_, e) =>
            {
                lock (detectedLock)
                {
                    detected.Add(Path.GetFileName(e.FullPath));
                    if (detected.Count >= 2)
                        twoDetectedTcs.TrySetResult();
                }
            };
            watcher.Start();
            AssertEx.True(watcher.IsRunning);

            // Ignored files must not fire
            File.WriteAllText(Path.Combine(personalDesktop, "desktop.ini"), "ignored");
            File.WriteAllText(Path.Combine(personalDesktop, "DeskGrid.exe"), "ignored");
            File.WriteAllText(Path.Combine(personalDesktop, "partial.tmp"), "ignored");

            // Created in Public desktop -> fires
            File.WriteAllText(Path.Combine(publicDesktop, "PublicTool.txt"), "ok");

            // Browser download flow: Created as .crdownload (ignored) -> Renamed to .pdf (fires)
            var tempDl = Path.Combine(personalDesktop, "Guide.pdf.crdownload");
            var finalDl = Path.Combine(personalDesktop, "Guide.pdf");
            File.WriteAllText(tempDl, "downloading");
            File.Move(tempDl, finalDl);

            var completed = await Task.WhenAny(twoDetectedTcs.Task, Task.Delay(3000));
            AssertEx.True(ReferenceEquals(completed, twoDetectedTcs.Task), "Watcher should detect both Created and Renamed desktop files.");

            // Wait briefly to confirm ignored files did not sneak through
            await Task.Delay(250);

            lock (detectedLock)
            {
                AssertEx.Equal(2, detected.Count, $"Expected exactly 2 detected items, got: {string.Join(", ", detected)}");
                AssertEx.True(detected.Contains("PublicTool.txt"));
                AssertEx.True(detected.Contains("Guide.pdf"));
            }

            watcher.Stop();
            AssertEx.False(watcher.IsRunning);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestFact]
    public void ToastPositionCalculator_AvoidsDockOnBottomAndRightAndClampsInWorkArea()
    {
        var workArea = new RectBounds(0, 0, 1920, 1040);

        // Bottom Dock visible -> toast elevated above Dock clearance
        var bottomDock = ToastPositionCalculator.CalculateBottomRightPosition(
            workArea, toastWidthDip: 340, toastHeightDip: 60,
            isDockVisible: true, DockEdge.Bottom, dockScale: 1.0);
        AssertEx.Near(1920 - 340 - 18, bottomDock.Left);
        AssertEx.True(bottomDock.Top <= 1040 - 60 - 90, $"Toast top ({bottomDock.Top}) should clear Bottom Dock.");

        // Right Dock visible -> toast shifted left of Right Dock
        var rightDock = ToastPositionCalculator.CalculateBottomRightPosition(
            workArea, toastWidthDip: 340, toastHeightDip: 60,
            isDockVisible: true, DockEdge.Right, dockScale: 1.0);
        AssertEx.True(rightDock.Left <= 1920 - 340 - 90, $"Toast left ({rightDock.Left}) should clear Right Dock.");
        AssertEx.Near(1040 - 60 - 18, rightDock.Top);

        // Top Dock or Dock hidden -> standard bottom-right margin
        var topDock = ToastPositionCalculator.CalculateBottomRightPosition(
            workArea, toastWidthDip: 340, toastHeightDip: 60,
            isDockVisible: true, DockEdge.Top, dockScale: 1.0);
        AssertEx.Near(1920 - 340 - 18, topDock.Left);
        AssertEx.Near(1040 - 60 - 18, topDock.Top);

        var hiddenDock = ToastPositionCalculator.CalculateBottomRightPosition(
            workArea, toastWidthDip: 340, toastHeightDip: 60,
            isDockVisible: false, DockEdge.Bottom, dockScale: 1.0);
        AssertEx.Near(topDock.Left, hiddenDock.Left);
        AssertEx.Near(topDock.Top, hiddenDock.Top);
    }

    [TestFact]
    public void AutoRouteNewDesktopIconsSetting_DefaultsTruePersistsAndFallsBackOnLegacyJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridAutoRouteTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            var cfg = svc.LoadOrCreate(FirstRunInitializer.CreateDefaultConfig);
            AssertEx.True(cfg.Behavior.AutoRouteNewDesktopIconsToInbox);

            cfg.Behavior.AutoRouteNewDesktopIconsToInbox = false;
            svc.Save(cfg);

            var reloaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.False(reloaded.Behavior.AutoRouteNewDesktopIconsToInbox);

            // Legacy JSON without field defaults to true
            File.WriteAllText(svc.ConfigFilePath, """{ "schemaVersion": 2, "behavior": { "enableGridSnap": true } }""");
            var legacy = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.True(legacy.Behavior.AutoRouteNewDesktopIconsToInbox);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void CategorizationGuideSession_SupportsPerItemToggleZeroAutoUncheckMigrationAndExactBoxGeneration()
    {
        var entries = new List<DesktopScanEntry>
        {
            new("Steam", @"C:\Users\Demo\Desktop\Steam.lnk", BoxItemKind.Application, DesktopCategory.GamesAndEntertainment),
            new("5E对战平台", @"C:\Users\Demo\Desktop\5E对战平台.lnk", BoxItemKind.Application, DesktopCategory.GamesAndEntertainment),
            new("VS Code", @"C:\Users\Demo\Desktop\VS Code.lnk", BoxItemKind.Application, DesktopCategory.DevAndTools),
            new("Spec.docx", @"C:\Users\Demo\Desktop\Spec.docx", BoxItemKind.File, DesktopCategory.Documents),
            new("LooseNote.txt", @"C:\Users\Demo\Desktop\LooseNote.txt", BoxItemKind.File, DesktopCategory.FoldersAndOthers)
        };

        // Intentionally omit FoldersAndOthers from summaries so LooseNote.txt starts in the unassigned pool
        var summaries = new List<DesktopCategorySummary>
        {
            new(DesktopCategory.GamesAndEntertainment, "游戏与娱乐", 2),
            new(DesktopCategory.DevAndTools, "开发与工具", 1),
            new(DesktopCategory.Documents, "文档与办公", 1)
        };

        var scan = new DesktopScanResult(entries.Count, summaries, entries);
        var session = new CategorizationGuideSession(scan);

        AssertEx.Equal(3, session.Groups.Count);
        AssertEx.Equal(1, session.UnassignedEntries.Count);
        AssertEx.True(session.HasAnyConfirmedSelection);

        var games = session.GetGroup(DesktopCategory.GamesAndEntertainment)!;
        var dev = session.GetGroup(DesktopCategory.DevAndTools)!;
        var docs = session.GetGroup(DesktopCategory.Documents)!;

        AssertEx.Equal(2, games.SelectedCount);
        AssertEx.Equal(1, dev.SelectedCount);
        AssertEx.Equal(1, docs.SelectedCount);

        // 1. Uncheck one item in Games -> count updates to 1, group stays checked
        AssertEx.True(session.SetItemChecked(DesktopCategory.GamesAndEntertainment, @"C:\Users\Demo\Desktop\5E对战平台.lnk", false));
        AssertEx.Equal(1, games.SelectedCount);
        AssertEx.True(games.IsSelected);

        // 2. Uncheck the only item in Documents -> count hits 0, Documents auto-unchecks
        AssertEx.True(session.SetItemChecked(DesktopCategory.Documents, @"C:\Users\Demo\Desktop\Spec.docx", false));
        AssertEx.Equal(0, docs.SelectedCount);
        AssertEx.False(docs.IsSelected, "Category must auto-uncheck when selected item count reaches 0.");

        // 3. Candidates for Games should list unassigned LooseNote.txt and unchecked Spec.docx first, then active VS Code
        var candidates = session.GetAddCandidates(DesktopCategory.GamesAndEntertainment);
        AssertEx.Equal(3, candidates.Count);
        AssertEx.Equal("LooseNote.txt", candidates[0].Entry.DisplayName);
        AssertEx.True(candidates[0].IsUnassignedOrUnchecked);
        AssertEx.True(candidates[0].SourceCategory is null);
        AssertEx.Equal("Spec.docx", candidates[1].Entry.DisplayName);
        AssertEx.True(candidates[1].IsUnassignedOrUnchecked);
        AssertEx.Equal(DesktopCategory.Documents, candidates[1].SourceCategory);
        AssertEx.Equal("VS Code", candidates[2].Entry.DisplayName);
        AssertEx.False(candidates[2].IsUnassignedOrUnchecked);

        // Search filter matches display name
        var filtered = session.GetAddCandidates(DesktopCategory.GamesAndEntertainment, "code");
        AssertEx.Equal(1, filtered.Count);
        AssertEx.Equal("VS Code", filtered[0].Entry.DisplayName);

        // 4. Add unassigned item to Games -> removed from unassigned pool, added checked to Games
        var addUnassigned = session.AddOrMigrateItemToGroup(DesktopCategory.GamesAndEntertainment, @"C:\Users\Demo\Desktop\LooseNote.txt");
        AssertEx.True(addUnassigned.Succeeded);
        AssertEx.True(addUnassigned.MigratedFromCategory is null);
        AssertEx.Equal(0, session.UnassignedEntries.Count);
        AssertEx.Equal(2, games.SelectedCount);

        // 5. Migrate VS Code from DevAndTools into Games -> removed from DevAndTools (auto-unchecks DevAndTools), no duplicates
        var migrate = session.AddOrMigrateItemToGroup(DesktopCategory.GamesAndEntertainment, @"C:\Users\Demo\Desktop\VS Code.lnk");
        AssertEx.True(migrate.Succeeded);
        AssertEx.Equal(DesktopCategory.DevAndTools, migrate.MigratedFromCategory);
        AssertEx.Equal(0, dev.TotalCount);
        AssertEx.Equal(0, dev.SelectedCount);
        AssertEx.False(dev.IsSelected, "Source category must auto-uncheck after its last item is migrated out.");
        AssertEx.False(session.SetGroupSelected(DesktopCategory.DevAndTools, true), "Empty category cannot be checked.");
        AssertEx.Equal(3, games.SelectedCount);

        // Re-adding an already present item does NOT duplicate
        var dupAttempt = session.AddOrMigrateItemToGroup(DesktopCategory.GamesAndEntertainment, @"C:\Users\Demo\Desktop\VS Code.lnk");
        AssertEx.True(dupAttempt.Succeeded);
        AssertEx.Equal(4, games.TotalCount); // Steam (checked), 5E (unchecked), LooseNote (checked), VS Code (checked)
        AssertEx.Equal(3, games.SelectedCount);

        // Re-checking Documents while all items are unchecked re-checks its items
        AssertEx.True(session.SetGroupSelected(DesktopCategory.Documents, true));
        AssertEx.True(docs.IsSelected);
        AssertEx.Equal(1, docs.SelectedCount);

        // Uncheck Documents again so only Games is generated
        AssertEx.True(session.SetGroupSelected(DesktopCategory.Documents, false));
        session.SetCustomTitle(DesktopCategory.GamesAndEntertainment, "我的游戏");

        // 6. Confirm -> only checked categories and only checked items within them are generated
        var selections = session.BuildSelections();
        var config = FirstRunInitializer.CreateFirstRunShellConfig(1920, 1040);
        var created = FirstRunInitializer.ApplyCategorizationSelections(
            config,
            scan,
            selections,
            replaceExistingBoxes: true,
            workAreaWidth: 1920,
            workAreaHeight: 1040);

        AssertEx.Equal(1, created);
        AssertEx.Equal(1, config.Boxes.Count);
        AssertEx.Equal("我的游戏", config.Boxes[0].Title);
        AssertEx.Equal(3, config.Boxes[0].VirtualItems.Count);
        var names = config.Boxes[0].VirtualItems.Select(i => i.DisplayName).ToHashSet(StringComparer.Ordinal);
        AssertEx.True(names.Contains("Steam"));
        AssertEx.True(names.Contains("LooseNote.txt"));
        AssertEx.True(names.Contains("VS Code"));
        AssertEx.False(names.Contains("5E对战平台"), "Unchecked item must not be generated into the virtual box.");
    }

    [TestFact]
    public void CategorizationGuide_SimplifiesDisplayNamesForUrlShortcutsAndFilesWhilePreservingFriendlyNamesAndFolders()
    {
        // 1. BoxManager.DeriveDisplayName must strip path and .url extension for local .url files,
        //    while preserving actual http/https URLs and regular filenames.
        AssertEx.Equal(
            "Kingdom Rush Vengeance",
            BoxManager.DeriveDisplayName(@"C:\Users\Demo\Desktop\Kingdom Rush Vengeance.url", BoxItemKind.Url));
        AssertEx.Equal(
            "Steam",
            BoxManager.DeriveDisplayName(@"C:\Users\Demo\Desktop\Steam.lnk", BoxItemKind.Application));
        AssertEx.Equal(
            "https://github.com/JINGSEN11/DeskGrid",
            BoxManager.DeriveDisplayName("https://github.com/JINGSEN11/DeskGrid", BoxItemKind.Url));
        AssertEx.Equal(
            "Spec.docx",
            BoxManager.DeriveDisplayName(@"C:\Users\Demo\Desktop\Spec.docx", BoxItemKind.File));

        // 2. ScanDesktop produces clean DisplayName for .url shortcuts
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridUrlDisplayNameTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var urlPath = Path.Combine(tempDir, "Kingdom Rush Vengeance.url");
            File.WriteAllText(urlPath, "[InternetShortcut]\r\nURL=steam://rungameid/1367550\r\n");

            var scan = DesktopOrganizerService.ScanDesktop([tempDir]);
            var urlEntry = scan.Entries.Single();
            AssertEx.Equal("Kingdom Rush Vengeance", urlEntry.DisplayName);
            AssertEx.Equal(urlPath, urlEntry.FullPath);
            AssertEx.Equal(DesktopCategory.GamesAndEntertainment, urlEntry.Category);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }

        // 3. CategorizationGuideSession.GetSimplifiedDisplayName handles all edge cases uniformly
        AssertEx.Equal("Kingdom Rush Vengeance", CategorizationGuideSession.GetSimplifiedDisplayName(
            @"C:\Users\Demo\Desktop\Kingdom Rush Vengeance.url",
            @"C:\Users\Demo\Desktop\Kingdom Rush Vengeance.url",
            BoxItemKind.Url));
        AssertEx.Equal("Steam", CategorizationGuideSession.GetSimplifiedDisplayName(
            "Steam",
            @"C:\Users\Demo\Desktop\Steam.lnk",
            BoxItemKind.Application));
        AssertEx.Equal("Node.js", CategorizationGuideSession.GetSimplifiedDisplayName(
            "Node.js",
            @"C:\Users\Demo\Desktop\Node.js.lnk",
            BoxItemKind.Application));
        AssertEx.Equal("Spec", CategorizationGuideSession.GetSimplifiedDisplayName(
            "Spec.docx",
            @"C:\Users\Demo\Desktop\Spec.docx",
            BoxItemKind.File));
        AssertEx.Equal("Report.v2", CategorizationGuideSession.GetSimplifiedDisplayName(
            "Report.v2.pdf",
            @"C:\Users\Demo\Desktop\Report.v2.pdf",
            BoxItemKind.File));
        AssertEx.Equal("My.Project", CategorizationGuideSession.GetSimplifiedDisplayName(
            "My.Project",
            @"C:\Users\Demo\Desktop\My.Project",
            BoxItemKind.Folder));
        AssertEx.Equal(".gitignore", CategorizationGuideSession.GetSimplifiedDisplayName(
            ".gitignore",
            @"C:\Users\Demo\Desktop\.gitignore",
            BoxItemKind.File));
        AssertEx.Equal("Visual Studio Code", CategorizationGuideSession.GetSimplifiedDisplayName(
            "Visual Studio Code",
            @"C:\Users\Demo\Desktop\Code.lnk",
            BoxItemKind.Application));
    }

    [TestFact]
    public void AdaptiveBoxSizing_ScalesCompactlyForSmallGroupsAndExpandsWithPaddingForLargeGroups()
    {
        // 1. Direct adaptive dimension scaling by item count (Medium icon size)
        var smallDims = DesktopOrganizerService.CalculateAdaptiveBoxDimensions(2, BoxIconSize.Medium, maxAllowedWidth: 460, maxAllowedHeight: 900);
        var mediumDims = DesktopOrganizerService.CalculateAdaptiveBoxDimensions(7, BoxIconSize.Medium, maxAllowedWidth: 460, maxAllowedHeight: 900);
        var largeDims = DesktopOrganizerService.CalculateAdaptiveBoxDimensions(12, BoxIconSize.Medium, maxAllowedWidth: 460, maxAllowedHeight: 900);
        var hugeDims = DesktopOrganizerService.CalculateAdaptiveBoxDimensions(24, BoxIconSize.Medium, maxAllowedWidth: 460, maxAllowedHeight: 900);

        AssertEx.Equal(1, smallDims.VisibleRows, "1-4 items should use a compact single-row height.");
        AssertEx.True(smallDims.Height < 190, $"Small group height ({smallDims.Height}) should be compact.");
        AssertEx.Equal(2, mediumDims.VisibleRows);
        AssertEx.True(mediumDims.Height > smallDims.Height + 60, "2-row group must be taller than 1-row group.");
        AssertEx.Equal(3, largeDims.VisibleRows);
        AssertEx.True(largeDims.Height > mediumDims.Height + 60, "3-row group must be taller than 2-row group.");
        AssertEx.Equal(5, hugeDims.ColumnsPerRow, "20+ item group should allocate wider 5-column layout when space allows.");
        AssertEx.Equal(5, hugeDims.VisibleRows);
        AssertEx.True(hugeDims.Width > smallDims.Width, "20+ item group should receive wider area than small group.");
        AssertEx.True(hugeDims.Height > largeDims.Height + 100, "20+ item group should receive larger height.");
        AssertEx.True(hugeDims.ExtraBottomPadding >= 14.0, "20+ item group must add generous bottom padding to avoid 2nd-line text clipping.");

        // 2. End-to-end heterogeneous BuildOrganizedBoxes on 1920x1040 and compact 1280x680
        var entries = new List<DesktopScanEntry>();
        for (var i = 0; i < 2; i++)
            entries.Add(new($"Doc{i}.pdf", $@"C:\Desktop\Doc{i}.pdf", BoxItemKind.File, DesktopCategory.Documents));
        for (var i = 0; i < 3; i++)
            entries.Add(new($"Pic{i}.png", $@"C:\Desktop\Pic{i}.png", BoxItemKind.File, DesktopCategory.Media));
        for (var i = 0; i < 8; i++)
            entries.Add(new($"Tool{i}", $@"C:\Desktop\Tool{i}.lnk", BoxItemKind.Application, DesktopCategory.DevAndTools));
        for (var i = 0; i < 24; i++)
            entries.Add(new($"Game{i}", $@"C:\Desktop\Game{i}.lnk", BoxItemKind.Application, DesktopCategory.GamesAndEntertainment));

        var summaries = new List<DesktopCategorySummary>
        {
            new(DesktopCategory.GamesAndEntertainment, "游戏与娱乐", 24),
            new(DesktopCategory.DevAndTools, "开发与工具", 8),
            new(DesktopCategory.Documents, "文档与办公", 2),
            new(DesktopCategory.Media, "图片与影音", 3)
        };
        var scan = new DesktopScanResult(entries.Count, summaries, entries);

        foreach (var (workW, workH) in new[] { (1920.0, 1040.0), (1280.0, 680.0) })
        {
            var boxes = DesktopOrganizerService.BuildOrganizedBoxes(scan, workAreaWidth: workW, workAreaHeight: workH);
            AssertEx.Equal(4, boxes.Count);

            var gamesBox = boxes.Single(b => b.Id == DesktopOrganizerService.GetCategoryBoxId(DesktopCategory.GamesAndEntertainment));
            var docsBox = boxes.Single(b => b.Id == DesktopOrganizerService.GetCategoryBoxId(DesktopCategory.Documents));

            AssertEx.True(gamesBox.Height > docsBox.Height, $"24-item box ({gamesBox.Height}) must be taller than 2-item box ({docsBox.Height}) on {workW}x{workH}.");

            foreach (var box in boxes)
            {
                AssertEx.True(box.Left >= 0 && box.Left + box.Width <= workW, $"Box '{box.Title}' out of X bounds on {workW}x{workH}.");
                AssertEx.True(box.Top >= 0 && box.Top + box.Height <= workH - 104, $"Box '{box.Title}' overlaps Dock reserve on {workW}x{workH}.");
            }

            // Verify zero pairwise overlap between generated boxes
            for (var a = 0; a < boxes.Count; a++)
            {
                for (var b = a + 1; b < boxes.Count; b++)
                {
                    var ba = boxes[a];
                    var bb = boxes[b];
                    var overlapsX = ba.Left < bb.Left + bb.Width && bb.Left < ba.Left + ba.Width;
                    var overlapsY = ba.Top < bb.Top + bb.Height && bb.Top < ba.Top + ba.Height;
                    AssertEx.False(overlapsX && overlapsY, $"Boxes '{ba.Title}' and '{bb.Title}' must not overlap on {workW}x{workH}.");
                }
            }
        }
    }
}
