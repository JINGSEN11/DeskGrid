using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public sealed class ConfigServiceTests
{
    [TestFact]
    public void SaveAndLoad_AtomicBackupAndCorruptRecovery()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            var initial = svc.LoadOrCreate(FirstRunInitializer.CreateDefaultConfig);
            AssertEx.Equal(2, initial.Boxes.Count);

            initial.Boxes[0].Title = "已修改的桌面";
            svc.Save(initial);

            initial.Boxes[0].Title = "第二次修改";
            svc.Save(initial);

            // Corrupt main config file; LoadOrCreate must recover from config.bak1.json
            File.WriteAllText(svc.ConfigFilePath, "{ broken json !!!");
            var recovered = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal("已修改的桌面", recovered.Boxes[0].Title, "Should recover from backup 1.");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void ExportAndImport_RoundTripPreservesBoxesAndDock()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            var cfg = FirstRunInitializer.CreateDefaultConfig();
            cfg.Dock.MagnificationScale = 1.55;
            cfg.Boxes.Add(new BoxConfig { Title = "项目区", Mode = BoxMode.Virtual });

            var exportFile = Path.Combine(tempDir, "backup.deskgrid");
            svc.ExportTo(exportFile, cfg);
            AssertEx.True(File.Exists(exportFile));

            var imported = svc.ImportFrom(exportFile);
            AssertEx.Equal(3, imported.Boxes.Count);
            AssertEx.Equal("项目区", imported.Boxes[2].Title);
            AssertEx.Near(1.55, imported.Dock.MagnificationScale);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void Migration_UpgradesSchemaV1HeavyOpacityToLiquidGlassV2()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var v1Json = """
            {
              "schemaVersion": 1,
              "appearance": { "defaultBoxOpacity": 0.78 },
              "boxes": [
                { "id": "box-desktop-portal", "title": "桌面文件", "opacity": 0.78, "left": 36, "top": 36, "width": 384, "height": 312 },
                { "id": "box-quick-virtual", "title": "常用快捷", "opacity": 0.78, "left": 444, "top": 36, "width": 348, "height": 312 }
              ]
            }
            """;
            File.WriteAllText(Path.Combine(tempDir, "config.json"), v1Json);

            var svc = new ConfigService(tempDir);
            var migrated = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(2, migrated.SchemaVersion);
            AssertEx.Near(0.35, migrated.Appearance.DefaultBoxOpacity);
            AssertEx.Near(0.35, migrated.Boxes[0].Opacity);
            AssertEx.Near(340, migrated.Boxes[0].Width);
            AssertEx.Near(260, migrated.Boxes[0].Height);
            AssertEx.Near(20, migrated.Boxes[1].Top - (migrated.Boxes[0].Top + migrated.Boxes[0].Height));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void FirstRunInitializer_HasSafeDefaultsAndFitsScreenBounds()
    {
        var cfg1080HiDpi = FirstRunInitializer.CreateDefaultConfig(1280, 680);
        AssertEx.False(cfg1080HiDpi.Behavior.LaunchAtStartup, "AutoStart must default to false.");
        AssertEx.False(cfg1080HiDpi.Dock.AutoHideSystemTaskbar, "AutoHideSystemTaskbar must default to false.");
        AssertEx.Equal(2, cfg1080HiDpi.Boxes.Count);

        foreach (var box in cfg1080HiDpi.Boxes)
        {
            AssertEx.True(box.Left >= 0 && box.Left + box.Width <= 1280, $"Box '{box.Title}' exceeds 1280 width.");
            AssertEx.True(box.Top >= 0 && box.Top + box.Height <= 680 - 96, $"Box '{box.Title}' overlaps Dock/bottom.");
        }

        foreach (var pinned in cfg1080HiDpi.Dock.PinnedItems)
        {
            AssertEx.True(
                File.Exists(pinned.TargetPath) || Directory.Exists(pinned.TargetPath),
                $"Default Dock item '{pinned.DisplayName}' must exist on disk: {pinned.TargetPath}");
        }

        var cfg4k = FirstRunInitializer.CreateDefaultConfig(2560, 1400);
        AssertEx.True(cfg4k.ShowDock, "ShowDock must default to true.");
        AssertEx.True(cfg4k.Dock.Enabled, "Dock.Enabled must default to true.");
        AssertEx.Near(340, cfg4k.Boxes[0].Width);
        AssertEx.Near(260, cfg4k.Boxes[0].Height);
        AssertEx.Near(316, cfg4k.Boxes[1].Top);
    }

    [TestFact]
    public void ShowDock_DefaultsToTrueAndPersistsAcrossSaveAndLoad()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            var cfg = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.True(cfg.ShowDock, "Default ShowDock must be true.");
            AssertEx.True(cfg.Dock.Enabled, "Default Dock.Enabled must be true.");

            cfg.ShowDock = false;
            svc.Save(cfg);

            var reloaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.False(reloaded.ShowDock, "Persisted ShowDock=false must reload as false.");
            AssertEx.False(reloaded.Dock.Enabled, "Dock.Enabled must stay synchronized with ShowDock.");

            // Legacy JSON without showDock field should migrate from dock.enabled
            File.WriteAllText(svc.ConfigFilePath, """{ "schemaVersion": 2, "dock": { "enabled": false } }""");
            var legacyLoaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.False(legacyLoaded.ShowDock, "Legacy dock.enabled=false must map to ShowDock=false.");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void DockClockSettings_HaveExpectedDefaultsAndPersistAcrossSaveAndLoad()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            var cfg = svc.LoadOrCreate(FirstRunInitializer.CreateDefaultConfig);

            AssertEx.True(cfg.Dock.ShowDockClock, "ShowDockClock must default to true.");
            AssertEx.True(cfg.Dock.ClockUse24Hour, "ClockUse24Hour must default to true.");
            AssertEx.False(cfg.Dock.ClockShowSeconds, "ClockShowSeconds must default to false.");
            AssertEx.True(cfg.Dock.ClockShowDate, "ClockShowDate must default to true.");

            cfg.Dock.ShowDockClock = false;
            cfg.Dock.ClockUse24Hour = false;
            cfg.Dock.ClockShowSeconds = true;
            cfg.Dock.ClockShowDate = false;
            svc.Save(cfg);

            var reloaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.False(reloaded.Dock.ShowDockClock);
            AssertEx.False(reloaded.Dock.ClockUse24Hour);
            AssertEx.True(reloaded.Dock.ClockShowSeconds);
            AssertEx.False(reloaded.Dock.ClockShowDate);

            // Legacy JSON without clock fields should fall back to defaults cleanly
            File.WriteAllText(svc.ConfigFilePath, """{ "schemaVersion": 2, "showDock": true, "dock": { "enableMagnification": true } }""");
            var legacy = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.True(legacy.Dock.ShowDockClock);
            AssertEx.True(legacy.Dock.ClockUse24Hour);
            AssertEx.False(legacy.Dock.ClockShowSeconds);
            AssertEx.True(legacy.Dock.ClockShowDate);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void DesktopOrganizerService_ScansBothDesktopsCategorizesNonEmptyBoxesAndFitsGridLayout()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "DeskGridOrganizeTests_" + Guid.NewGuid().ToString("N"));
        var personalDesktop = Path.Combine(tempRoot, "UserDesktop");
        var publicDesktop = Path.Combine(tempRoot, "PublicDesktop");
        try
        {
            Directory.CreateDirectory(personalDesktop);
            Directory.CreateDirectory(publicDesktop);

            // Personal desktop items
            File.WriteAllText(Path.Combine(personalDesktop, "Chrome.lnk"), "shortcut");
            File.WriteAllText(Path.Combine(personalDesktop, "DeskGrid.lnk"), "self-shortcut");
            File.WriteAllText(Path.Combine(personalDesktop, "desktop.ini"), "[.ShellClassInfo]");
            File.WriteAllText(Path.Combine(personalDesktop, "Report.pdf"), "pdf");
            File.WriteAllText(Path.Combine(personalDesktop, "Notes.md"), "markdown");
            File.WriteAllText(Path.Combine(personalDesktop, "Wallpaper.png"), "img");
            Directory.CreateDirectory(Path.Combine(personalDesktop, "Projects"));

            // Public desktop items (including duplicate shortcut name Chrome.lnk that should be deduplicated)
            File.WriteAllText(Path.Combine(publicDesktop, "Chrome.lnk"), "dup-shortcut");
            File.WriteAllText(Path.Combine(publicDesktop, "VSCode.lnk"), "vscode");
            File.WriteAllText(Path.Combine(publicDesktop, "Archive.zip"), "zip");

            var dirs = new[] { personalDesktop, publicDesktop };
            var scan = DesktopOrganizerService.ScanDesktop(dirs);

            // Expected: Chrome.lnk (OfficeAndCloud=1), VSCode.lnk (DevAndTools=1), Projects (Folders=1),
            // Report.pdf + Notes.md (Docs=2), Wallpaper.png (Media=1), Archive.zip (Archives=1) => Total = 7, non-empty categories = 6
            AssertEx.Equal(7, scan.TotalCount, "Should scan both desktops, skip desktop.ini & DeskGrid.lnk, and dedupe shortcut names.");
            AssertEx.Equal(6, scan.CategorySummaries.Count, "Only non-empty categories should appear.");

            var boxes = DesktopOrganizerService.OrganizeDesktop(
                workAreaWidth: 1280,
                workAreaHeight: 680,
                defaultOpacity: 0.35,
                defaultIconSize: BoxIconSize.Medium,
                desktopDirectories: dirs);

            AssertEx.Equal(6, boxes.Count);
            foreach (var box in boxes)
            {
                AssertEx.Equal(BoxMode.Virtual, box.Mode, "Organized boxes must be lossless Virtual boxes.");
                AssertEx.True(box.VirtualItems.Count > 0, $"Category box '{box.Title}' must be non-empty.");
                AssertEx.True(box.Left >= 0 && box.Left + box.Width <= 1280, $"Box '{box.Title}' exceeds 1280 width.");
                AssertEx.True(box.Top >= 0 && box.Top + box.Height <= 680 - 104, $"Box '{box.Title}' overlaps Dock reserve.");
            }

            // Verify zero files on disk were moved or deleted
            AssertEx.True(File.Exists(Path.Combine(personalDesktop, "Report.pdf")));
            AssertEx.True(File.Exists(Path.Combine(publicDesktop, "Archive.zip")));
            AssertEx.True(Directory.Exists(Path.Combine(personalDesktop, "Projects")));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestFact]
    public void FirstRunPrompt_LegacyUpgradeDefaultsTrueAndBothChoicesPersistCleanly()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "DeskGridFirstRunTests_" + Guid.NewGuid().ToString("N"));
        var cfgDir = Path.Combine(tempRoot, "cfg");
        var desktopDir = Path.Combine(tempRoot, "desktop");
        try
        {
            Directory.CreateDirectory(desktopDir);
            File.WriteAllText(Path.Combine(desktopDir, "AppA.lnk"), "a");
            File.WriteAllText(Path.Combine(desktopDir, "Doc1.docx"), "d");

            // 1. Brand new install has no persisted config and HasCompletedFirstRunPrompt = false
            var svc = new ConfigService(cfgDir);
            AssertEx.False(svc.HasPersistedConfig());

            var fresh = svc.LoadOrCreate(() => FirstRunInitializer.CreateFirstRunShellConfig(1920, 1040), out var createdNew);
            AssertEx.True(createdNew);
            AssertEx.False(fresh.HasCompletedFirstRunPrompt);
            AssertEx.Equal(0, fresh.Boxes.Count);

            // 2. User selects "Smart Organize Now" -> non-empty virtual boxes, HideNativeDesktopIcons=true, HasCompletedFirstRunPrompt=true
            FirstRunInitializer.ApplyFirstRunChoice(fresh, organizeDesktop: true, 1920, 1040, [desktopDir]);
            AssertEx.True(fresh.HasCompletedFirstRunPrompt);
            AssertEx.True(fresh.HideNativeDesktopIcons);
            AssertEx.Equal(2, fresh.Boxes.Count);
            AssertEx.True(fresh.Boxes.All(b => b.Mode == BoxMode.Virtual));
            AssertEx.False(fresh.Boxes.Any(b => b.Id == "box-desktop-portal"));

            svc.Save(fresh);
            var reloadedOrganized = svc.LoadOrCreate(() => new AppConfig(), out var createdOnReload);
            AssertEx.False(createdOnReload);
            AssertEx.True(reloadedOrganized.HasCompletedFirstRunPrompt);
            AssertEx.True(reloadedOrganized.HideNativeDesktopIcons);
            AssertEx.Equal(2, reloadedOrganized.Boxes.Count);

            // 3. User selects "Not Now, Use Default Layout" -> standard default boxes, HideNativeDesktopIcons=false, HasCompletedFirstRunPrompt=true
            var declined = FirstRunInitializer.CreateFirstRunShellConfig(1920, 1040);
            FirstRunInitializer.ApplyFirstRunChoice(declined, organizeDesktop: false, 1920, 1040, [desktopDir]);
            AssertEx.True(declined.HasCompletedFirstRunPrompt);
            AssertEx.False(declined.HideNativeDesktopIcons);
            AssertEx.Equal(2, declined.Boxes.Count);
            AssertEx.Equal("box-desktop-portal", declined.Boxes[0].Id);
            AssertEx.Equal("box-quick-virtual", declined.Boxes[1].Id);

            // 4. Existing legacy user upgrading without hasCompletedFirstRunPrompt in config.json -> treated as true
            File.WriteAllText(svc.ConfigFilePath, """{ "schemaVersion": 2, "showDock": true, "boxes": [] }""");
            var legacyLoaded = svc.LoadOrCreate(() => new AppConfig(), out var legacyCreatedNew);
            AssertEx.False(legacyCreatedNew);
            AssertEx.True(legacyLoaded.HasCompletedFirstRunPrompt, "Legacy config without flag must default to true to avoid interrupting existing users.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestFact]
    public void BoxViewMode_LegacyJsonDefaultsToGridAndListModePersistsAcrossSaveAndExportImport()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "DeskGridBoxViewModeTests_" + Guid.NewGuid().ToString("N"));
        var cfgDir = Path.Combine(tempRoot, "cfg");
        var exportPath = Path.Combine(tempRoot, "exported.json");
        try
        {
            Directory.CreateDirectory(cfgDir);
            var svc = new ConfigService(cfgDir);

            // 1. Legacy config.json without viewMode property must deserialize cleanly and default to Grid
            const string legacyJson = """
            {
              "schemaVersion": 2,
              "showDock": true,
              "boxes": [
                {
                  "id": "legacy-box-1",
                  "title": "旧版盒子",
                  "mode": "virtual",
                  "left": 36,
                  "top": 36,
                  "width": 340,
                  "height": 260,
                  "iconSize": "medium",
                  "opacity": 0.35,
                  "sortMode": "manual",
                  "virtualItems": []
                }
              ]
            }
            """;
            File.WriteAllText(svc.ConfigFilePath, legacyJson);

            var legacyLoaded = svc.LoadOrCreate(() => new AppConfig(), out var createdNew);
            AssertEx.False(createdNew);
            AssertEx.Equal(1, legacyLoaded.Boxes.Count);
            AssertEx.Equal(BoxViewMode.Grid, legacyLoaded.Boxes[0].ViewMode, "Legacy box config without viewMode must default to Grid.");

            // 2. Switching to List mode persists cleanly and survives Save -> Load & Export -> Import
            legacyLoaded.Boxes[0].ViewMode = BoxViewMode.List;
            legacyLoaded.Boxes.Add(new BoxConfig
            {
                Id = "grid-box-2",
                Title = "图标盒子",
                ViewMode = BoxViewMode.Grid
            });
            svc.Save(legacyLoaded);

            var rawJson = File.ReadAllText(svc.ConfigFilePath);
            AssertEx.True(rawJson.Contains("\"viewMode\": \"list\"", StringComparison.Ordinal));
            AssertEx.True(rawJson.Contains("\"viewMode\": \"grid\"", StringComparison.Ordinal));

            var reloaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(2, reloaded.Boxes.Count);
            AssertEx.Equal(BoxViewMode.List, reloaded.Boxes[0].ViewMode);
            AssertEx.Equal(BoxViewMode.Grid, reloaded.Boxes[1].ViewMode);

            svc.ExportTo(exportPath, reloaded);
            var imported = svc.ImportFrom(exportPath);
            AssertEx.Equal(BoxViewMode.List, imported.Boxes[0].ViewMode);
            AssertEx.Equal(BoxViewMode.Grid, imported.Boxes[1].ViewMode);

            // 3. Invalid enum value is sanitized back to Grid
            imported.Boxes[0].ViewMode = (BoxViewMode)99;
            svc.Save(imported);
            var sanitized = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(BoxViewMode.Grid, sanitized.Boxes[0].ViewMode);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
