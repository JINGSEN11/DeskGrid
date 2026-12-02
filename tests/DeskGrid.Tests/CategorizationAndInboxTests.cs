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
}
