using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public sealed class SystemShellIconTests
{
    [TestFact]
    public void SystemShellCatalog_NormalizesCanonicalClsidPathsAndRejectsMalformed()
    {
        // Canonical built-in paths and BuiltInItems catalog
        AssertEx.Equal(5, SystemShellCatalog.BuiltInItems.Count);

        AssertEx.True(SystemShellCatalog.TryNormalizeShellPath(SystemShellCatalog.ThisPcPath, out var canonicalThisPc));
        AssertEx.Equal(SystemShellCatalog.ThisPcPath, canonicalThisPc);

        // Lowercase, short :: prefix, quotes, whitespace, and trailing slashes
        AssertEx.True(SystemShellCatalog.TryNormalizeShellPath("  \"shell:::{20d04fe0-3aea-1069-a2d8-08002b30309d}\\\"  ", out var normalizedLower));
        AssertEx.Equal(SystemShellCatalog.ThisPcPath, normalizedLower);

        AssertEx.True(SystemShellCatalog.TryNormalizeShellPath("::{645ff040-5081-101b-9f08-00aa002f954e}/", out var normalizedRecycleBin));
        AssertEx.Equal(SystemShellCatalog.RecycleBinPath, normalizedRecycleBin);
        AssertEx.True(SystemShellCatalog.IsRecycleBinPath("::{645FF040-5081-101B-9F08-00AA002F954E}"));
        AssertEx.False(SystemShellCatalog.IsRecycleBinPath(SystemShellCatalog.ThisPcPath));

        // Control Panel category view alias (::{26EE0668-...} and ::\0 / ::/0)
        AssertEx.True(SystemShellCatalog.TryNormalizeShellPath("::{26EE0668-A00A-44D7-9371-BEB064C98683}", out var cpAlias1));
        AssertEx.Equal(SystemShellCatalog.ControlPanelPath, cpAlias1);

        AssertEx.True(SystemShellCatalog.TryNormalizeShellPath("::{26ee0668-a00a-44d7-9371-beb064c98683}\\0", out var cpAlias2));
        AssertEx.Equal(SystemShellCatalog.ControlPanelPath, cpAlias2);

        AssertEx.True(SystemShellCatalog.TryNormalizeShellPath("shell:::{26EE0668-A00A-44D7-9371-BEB064C98683}/0/", out var cpAlias3));
        AssertEx.Equal(SystemShellCatalog.ControlPanelPath, cpAlias3);

        // Built-in metadata lookup, default names, glyphs, and lowercase AppKey
        AssertEx.True(SystemShellCatalog.TryGetBuiltIn("::{20d04fe0-3aea-1069-a2d8-08002b30309d}", out var thisPcInfo));
        AssertEx.True(thisPcInfo is not null);
        AssertEx.Equal("此电脑", thisPcInfo!.DisplayName);
        AssertEx.Equal("\uE770", thisPcInfo.FallbackGlyph);
        AssertEx.Equal("回收站", SystemShellCatalog.GetDefaultDisplayName("::{645FF040-5081-101B-9F08-00AA002F954E}"));
        AssertEx.Equal("\uE74D", SystemShellCatalog.GetFallbackGlyph(SystemShellCatalog.RecycleBinPath));
        AssertEx.Equal("控制面板", SystemShellCatalog.GetDefaultDisplayName("::{26EE0668-A00A-44D7-9371-BEB064C98683}\\0"));
        AssertEx.Equal("\uE713", SystemShellCatalog.GetFallbackGlyph(SystemShellCatalog.ControlPanelPath));
        AssertEx.Equal(SystemShellCatalog.ThisPcPath.ToLowerInvariant(), SystemShellCatalog.BuildAppKey(SystemShellCatalog.ThisPcPath));

        // Arbitrary valid non-built-in CLSID is accepted with safe defaults
        const string customClsid = "::{12345678-1234-1234-1234-1234567890ab}";
        AssertEx.True(SystemShellCatalog.TryNormalizeShellPath(customClsid, out var normalizedCustom));
        AssertEx.Equal("shell:::{12345678-1234-1234-1234-1234567890AB}", normalizedCustom);
        AssertEx.False(SystemShellCatalog.TryGetBuiltIn(customClsid, out _));
        AssertEx.Equal("系统图标", SystemShellCatalog.GetDefaultDisplayName(customClsid));
        AssertEx.Equal("\uE770", SystemShellCatalog.GetFallbackGlyph(customClsid));

        // Reject malformed inputs, non-CLSID paths, and command injection payloads
        string?[] invalidInputs =
        [
            null,
            "",
            "   ",
            "shell:::bad",
            "::bad",
            "shell:::20D04FE0-3AEA-1069-A2D8-08002B30309D",
            "shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D} & calc.exe",
            "shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D} /select,C:\\Windows\\notepad.exe",
            "shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}\\subitem",
            "shell:::{ZZZZZZZZ-3AEA-1069-A2D8-08002B30309D}",
            @"C:\Windows\explorer.exe",
            "https://example.com"
        ];

        foreach (var invalid in invalidInputs)
        {
            AssertEx.False(SystemShellCatalog.TryNormalizeShellPath(invalid, out var rejected),
                $"Malformed or unsafe input should be rejected: <{invalid}>");
            AssertEx.Equal(string.Empty, rejected);
            AssertEx.False(SystemShellCatalog.IsShellClsidPath(invalid));
        }
    }

    [TestFact]
    public void VirtualBox_SupportsSystemShellIconsPersistenceDeduplicationAndMissingCleanup()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridShellBoxTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var portalDir = Path.Combine(tempDir, "portal");
            Directory.CreateDirectory(portalDir);

            var cfgSvc = new ConfigService(Path.Combine(tempDir, "cfg"));
            var cfg = new AppConfig();
            using var mgr = new BoxManager(cfg, cfgSvc);

            var portalBox = mgr.CreateBox("映射盒", BoxMode.FolderPortal, portalDir);
            var box = mgr.CreateBox("系统图标盒", BoxMode.Virtual);

            // Add built-in system shell icons using varied representations
            AssertEx.True(mgr.AddVirtualItem(box.Id, "  \"::{20d04fe0-3aea-1069-a2d8-08002b30309d}\\\"  "));
            AssertEx.True(mgr.AddVirtualItem(box.Id, SystemShellCatalog.RecycleBinPath, "回收站"));
            AssertEx.True(mgr.AddVirtualItem(box.Id, "::{26EE0668-A00A-44D7-9371-BEB064C98683}\\0"));

            // Deduplication across prefix, casing, quotes, trailing slash, and Control Panel alias
            AssertEx.False(mgr.AddVirtualItem(box.Id, SystemShellCatalog.ThisPcPath), "Duplicate This PC should be blocked.");
            AssertEx.False(mgr.AddVirtualItem(box.Id, "shell:::{645ff040-5081-101b-9f08-00aa002f954e}/"), "Duplicate Recycle Bin should be blocked.");
            AssertEx.False(mgr.AddVirtualItem(box.Id, SystemShellCatalog.ControlPanelPath), "Duplicate Control Panel should be blocked.");
            AssertEx.False(mgr.AddVirtualItem(box.Id, "::{26EE0668-A00A-44D7-9371-BEB064C98683}"), "Duplicate Control Panel alias should be blocked.");

            // System shell items are never covered by a FolderPortal box
            AssertEx.False(mgr.IsPathCoveredByFolderPortal(SystemShellCatalog.ThisPcPath));
            AssertEx.False(mgr.IsPathCoveredByFolderPortal(SystemShellCatalog.RecycleBinPath));
            AssertEx.True(portalBox.Mode == BoxMode.FolderPortal);

            // Verify item metadata (Folder kind, empty extension, canonical path, never missing)
            var items = mgr.GetItems(box.Id);
            AssertEx.Equal(3, items.Count);
            foreach (var item in items)
            {
                AssertEx.False(item.IsMissing, $"System shell item {item.DisplayName} must not be marked missing.");
                AssertEx.Equal(BoxItemKind.Folder, item.Kind);
                AssertEx.Equal(string.Empty, item.Extension);
            }

            var thisPcItem = items.Single(i => i.TargetPath == SystemShellCatalog.ThisPcPath);
            var recycleItem = items.Single(i => i.TargetPath == SystemShellCatalog.RecycleBinPath);
            var cpItem = items.Single(i => i.TargetPath == SystemShellCatalog.ControlPanelPath);
            AssertEx.Equal("此电脑", thisPcItem.DisplayName);
            AssertEx.Equal("回收站", recycleItem.DisplayName);
            AssertEx.Equal("控制面板", cpItem.DisplayName);

            // Rename a system shell item in virtual box
            AssertEx.True(mgr.RenameVirtualItem(box.Id, thisPcItem.Id, "我的电脑"));
            var renamedThisPc = mgr.GetItems(box.Id).Single(i => i.Id == thisPcItem.Id);
            AssertEx.Equal("我的电脑", renamedThisPc.DisplayName);
            AssertEx.Equal(SystemShellCatalog.ThisPcPath, renamedThisPc.TargetPath);

            // Add a missing disk file and verify RemoveMissingVirtualItems only deletes the broken file
            var missingFile = Path.Combine(tempDir, "does-not-exist.txt");
            AssertEx.True(mgr.AddVirtualItem(box.Id, missingFile));
            AssertEx.Equal(4, mgr.GetItems(box.Id).Count);

            var removedCount = mgr.RemoveMissingVirtualItems(box.Id);
            AssertEx.Equal(1, removedCount);
            AssertEx.Equal(3, mgr.GetItems(box.Id).Count);
            AssertEx.True(mgr.GetItems(box.Id).All(i => !i.IsMissing && SystemShellCatalog.IsShellClsidPath(i.TargetPath)));

            // Persist and reload via ConfigService to verify seamless JSON round-trip
            var reloadedCfg = cfgSvc.LoadOrCreate(() => new AppConfig());
            using var mgr2 = new BoxManager(reloadedCfg, cfgSvc);
            var reloadedItems = mgr2.GetItems(box.Id);
            AssertEx.Equal(3, reloadedItems.Count);
            AssertEx.Equal("我的电脑", reloadedItems.Single(i => i.TargetPath == SystemShellCatalog.ThisPcPath).DisplayName);
            AssertEx.Equal("回收站", reloadedItems.Single(i => i.TargetPath == SystemShellCatalog.RecycleBinPath).DisplayName);
            AssertEx.Equal("控制面板", reloadedItems.Single(i => i.TargetPath == SystemShellCatalog.ControlPanelPath).DisplayName);
            AssertEx.True(reloadedItems.All(i => !i.IsMissing));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void DockManager_SupportsSystemShellIconsDeduplicationAndNoExplorerCollision()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridShellDockTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfgSvc = new ConfigService(tempDir);
            var cfg = new AppConfig();
            var mgr = new DockManager(cfg, cfgSvc);

            // Pin system shell icons via varied spellings
            AssertEx.True(mgr.PinItem("::{20d04fe0-3aea-1069-a2d8-08002b30309d}", "此电脑"));
            AssertEx.True(mgr.PinItem(SystemShellCatalog.RecycleBinPath, "回收站"));
            AssertEx.True(mgr.PinItem("::{26EE0668-A00A-44D7-9371-BEB064C98683}\\0", "控制面板"));

            // Deduplication across prefixes, casing, quotes, trailing slashes, and aliases
            AssertEx.False(mgr.PinItem(SystemShellCatalog.ThisPcPath, "此电脑"));
            AssertEx.False(mgr.PinItem("  \"shell:::{645ff040-5081-101b-9f08-00aa002f954e}/\"  ", "回收站"));
            AssertEx.False(mgr.PinItem(SystemShellCatalog.ControlPanelPath, "控制面板"));
            AssertEx.False(mgr.PinItem("::{26EE0668-A00A-44D7-9371-BEB064C98683}", "控制面板"));
            AssertEx.Equal(3, cfg.Dock.PinnedItems.Count);

            // AppKeys must be canonical lowercase shell:::{clsid} and never collide with "explorer"
            AssertEx.Equal(SystemShellCatalog.ThisPcPath.ToLowerInvariant(), cfg.Dock.PinnedItems[0].AppKey);
            AssertEx.Equal(SystemShellCatalog.RecycleBinPath.ToLowerInvariant(), cfg.Dock.PinnedItems[1].AppKey);
            AssertEx.Equal(SystemShellCatalog.ControlPanelPath.ToLowerInvariant(), cfg.Dock.PinnedItems[2].AppKey);
            AssertEx.Equal(SystemShellCatalog.ControlPanelPath.ToLowerInvariant(),
                DockManager.NormalizeAppKey("::{26EE0668-A00A-44D7-9371-BEB064C98683}\\0"));

            // BuildSnapshot with running explorer.exe windows: must NOT merge into pinned system shell slots
            var runningWindows = new List<RunningWindowInfo>
            {
                new()
                {
                    Handle = 1001,
                    ProcessName = "explorer",
                    ExecutablePath = @"C:\Windows\explorer.exe",
                    AppKey = "explorer",
                    Title = "此电脑",
                    IsActive = true
                },
                new()
                {
                    Handle = 1002,
                    ProcessName = "explorer",
                    ExecutablePath = @"C:\Windows\explorer.exe",
                    AppKey = "explorer",
                    Title = "下载",
                    IsActive = false
                }
            };

            var snapshot = mgr.BuildSnapshot(runningWindows);
            AssertEx.Equal(3, snapshot.PinnedSlots.Count);
            foreach (var slot in snapshot.PinnedSlots)
            {
                AssertEx.Equal(0, slot.RunningCount, $"System shell slot '{slot.DisplayName}' must not match explorer.exe windows.");
                AssertEx.False(slot.IsActive);
                AssertEx.Equal(DockClickActionKind.Launch, DockManager.DecideClickAction(slot).Action);
            }

            AssertEx.Equal(1, snapshot.RunningOnlySlots.Count);
            AssertEx.Equal("explorer", snapshot.RunningOnlySlots[0].AppKey);
            AssertEx.Equal(2, snapshot.RunningOnlySlots[0].RunningCount);

            // Persist and reload via ConfigService
            var reloadedCfg = cfgSvc.LoadOrCreate(() => new AppConfig());
            var mgr2 = new DockManager(reloadedCfg, cfgSvc);
            AssertEx.Equal(3, reloadedCfg.Dock.PinnedItems.Count);
            AssertEx.Equal(SystemShellCatalog.ThisPcPath, reloadedCfg.Dock.PinnedItems[0].TargetPath);
            AssertEx.Equal(SystemShellCatalog.RecycleBinPath, reloadedCfg.Dock.PinnedItems[1].TargetPath);
            AssertEx.Equal(SystemShellCatalog.ControlPanelPath, reloadedCfg.Dock.PinnedItems[2].TargetPath);

            // Reloaded manager still deduplicates and supports unpinning
            AssertEx.False(mgr2.PinItem("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"));
            AssertEx.True(mgr2.UnpinItem(reloadedCfg.Dock.PinnedItems[1].Id));
            AssertEx.Equal(2, reloadedCfg.Dock.PinnedItems.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
