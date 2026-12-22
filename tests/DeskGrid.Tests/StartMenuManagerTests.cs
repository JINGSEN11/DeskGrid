using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public sealed class StartMenuManagerTests
{
    private static (ConfigService ConfigService, AppConfig Config, string TempDir) CreateTemp()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridStartMenuTests_" + Guid.NewGuid().ToString("N"));
        var configService = new ConfigService(tempDir);
        var config = new AppConfig();
        return (configService, config, tempDir);
    }

    [TestFact]
    public void AddItem_DeduplicatesByTargetPath_AndPersists()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            AssertEx.True(manager.AddItem(@"C:\Apps\Notepad.exe", "记事本"));
            AssertEx.False(manager.AddItem(@"C:\Apps\notepad.exe", "记事本 2"), "duplicate path (case-insensitive) is rejected");
            AssertEx.Equal(1, manager.Items.Count);

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(1, reloaded.StartMenu.Items.Count);
            AssertEx.Equal("记事本", reloaded.StartMenu.Items[0].DisplayName);
            AssertEx.True(reloaded.StartMenu.Items[0].AppKey is not null);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void RenameItem_TrimsClampsPersistsAndRejectsInvalidInput()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            AssertEx.True(manager.AddItem(@"C:\Apps\A.exe", "旧名字"));
            var id = manager.Items[0].Id;

            AssertEx.False(manager.RenameItem(id, ""), "blank name is rejected");
            AssertEx.False(manager.RenameItem(id, "   "), "whitespace name is rejected");
            AssertEx.False(manager.RenameItem("ghost", "新名字"), "unknown id is rejected");
            AssertEx.False(manager.RenameItem(id, "旧名字"), "unchanged name is a no-op");
            AssertEx.True(manager.RenameItem(id, "  新名字  "));
            AssertEx.Equal("新名字", manager.Items[0].DisplayName);
            AssertEx.True(manager.RenameItem(id, new string('长', StartMenuManager.MaxItemNameLength + 5)));
            AssertEx.Equal(StartMenuManager.MaxItemNameLength, manager.Items[0].DisplayName.Length);

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(manager.Items[0].DisplayName, reloaded.StartMenu.Items[0].DisplayName);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void MoveItem_ReordersAndClampsAndPersists()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            manager.AddItem(@"C:\Apps\A.exe", "A");
            manager.AddItem(@"C:\Apps\B.exe", "B");
            manager.AddItem(@"C:\Apps\C.exe", "C");
            manager.AddItem(@"C:\Apps\D.exe", "D");

            AssertEx.True(manager.MoveItem(0, 2));
            AssertEx.Equal("B,C,A,D", string.Join(",", manager.Items.Select(i => i.DisplayName)));

            AssertEx.True(manager.MoveItem(3, 0));
            AssertEx.Equal("D,B,C,A", string.Join(",", manager.Items.Select(i => i.DisplayName)));

            AssertEx.False(manager.MoveItem(1, 1), "no-op move returns false");
            AssertEx.False(manager.MoveItem(9, 0), "out-of-range source returns false");
            AssertEx.True(manager.MoveItem(1, 99), "target is clamped to the last slot");
            AssertEx.Equal("D,C,A,B", string.Join(",", manager.Items.Select(i => i.DisplayName)));

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal("D,C,A,B", string.Join(",", reloaded.StartMenu.Items.Select(i => i.DisplayName)));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void RemoveItem_RemovesOnlyMatchingItem()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            manager.AddItem(@"C:\Apps\A.exe", "A");
            manager.AddItem(@"C:\Apps\B.exe", "B");
            var firstId = manager.Items[0].Id;

            AssertEx.False(manager.RemoveItem("missing"));
            AssertEx.True(manager.RemoveItem(firstId));
            AssertEx.Equal(1, manager.Items.Count);
            AssertEx.Equal("B", manager.Items[0].DisplayName);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void UseCustomStartPanel_DefaultsTrue_AndRoundTrips()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            AssertEx.True(new StartMenuConfig().UseCustomStartPanel, "default keeps the custom Start panel enabled");
            AssertEx.True(config.StartMenu.UseCustomStartPanel);

            config.StartMenu.UseCustomStartPanel = false;
            configService.Save(config);

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.False(reloaded.StartMenu.UseCustomStartPanel, "explicit false persists");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void UseCustomStartPanel_LegacyConfigWithoutField_DefaultsToTrue_AndNullStartMenuIsRepaired()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridStartMenuTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var configService = new ConfigService(tempDir);
            File.WriteAllText(configService.ConfigFilePath, "{ \"startMenu\": { \"items\": [] } }");

            var legacy = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.True(legacy.StartMenu.UseCustomStartPanel, "legacy config without the field defaults to true");

            File.WriteAllText(configService.ConfigFilePath, "{ \"startMenu\": null }");
            var repaired = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.True(repaired.StartMenu is not null);
            AssertEx.True(repaired.StartMenu?.UseCustomStartPanel == true);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void IconSize_DefaultsTo30_ClampsAndPersists()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            AssertEx.Equal(30, new StartMenuConfig().IconSize);

            config.StartMenu.IconSize = 44;
            configService.Save(config);
            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(44, reloaded.StartMenu.IconSize);

            reloaded.StartMenu.IconSize = 999;
            configService.Save(reloaded);
            AssertEx.Equal(44, configService.LoadOrCreate(() => new AppConfig()).StartMenu.IconSize);

            reloaded.StartMenu.IconSize = 5;
            configService.Save(reloaded);
            AssertEx.Equal(20, configService.LoadOrCreate(() => new AppConfig()).StartMenu.IconSize);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void IconSize_LegacyConfigWithoutField_DefaultsTo30()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridStartMenuTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var configService = new ConfigService(tempDir);
            File.WriteAllText(configService.ConfigFilePath, "{ \"startMenu\": { \"items\": [] } }");

            var legacy = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(30, legacy.StartMenu.IconSize);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void ConfigSanitize_RepairsMissingStartMenuItemFields()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridStartMenuTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var configService = new ConfigService(tempDir);
            var config = new AppConfig();
            config.StartMenu.Items.Add(new StartMenuItem { Id = "", DisplayName = "", TargetPath = @"C:\Apps\Game.exe" });
            config.StartMenu.Items.Add(new StartMenuItem { TargetPath = "" });
            configService.Save(config);

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(1, reloaded.StartMenu.Items.Count);
            AssertEx.True(!string.IsNullOrWhiteSpace(reloaded.StartMenu.Items[0].Id));
            AssertEx.True(!string.IsNullOrWhiteSpace(reloaded.StartMenu.Items[0].DisplayName));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    // ===================================================================== Categories

    [TestFact]
    public void MoveItemWithinCategory_ReordersWithinCategoryAndPreservesOthers()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            manager.AddItem(@"C:\Apps\A.exe", "A");
            manager.AddItem(@"C:\Apps\B.exe", "B");
            manager.AddItem(@"C:\Apps\C.exe", "C");
            manager.AddItem(@"C:\Apps\D.exe", "D");
            var cat = manager.AddCategory("工作")!;

            AssertEx.True(manager.MoveItemToCategory(manager.Items[0].Id, cat.Id));
            AssertEx.True(manager.MoveItemToCategory(manager.Items[1].Id, cat.Id));
            AssertEx.True(manager.MoveItemToCategory(manager.Items[2].Id, cat.Id));
            // Global order: A(cat), B(cat), C(cat), D(apps tab).

            AssertEx.True(manager.MoveItemWithinCategory(0, 2, cat.Id));
            AssertEx.Equal("B,C,A,D", string.Join(",", manager.Items.Select(i => i.DisplayName)));
            AssertEx.Equal("B,C,A", string.Join(",", manager.Items.Where(i => i.CategoryId == cat.Id).Select(i => i.DisplayName)));
            AssertEx.Equal("D", string.Join(",", manager.Items.Where(i => i.CategoryId is null).Select(i => i.DisplayName)));

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal("B,C,A,D", string.Join(",", reloaded.StartMenu.Items.Select(i => i.DisplayName)));
            AssertEx.Equal(1, reloaded.StartMenu.Categories.Count);
            AssertEx.Equal("工作", reloaded.StartMenu.Categories[0].Name);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void MoveItemWithinCategory_ClampsAndRejectsInvalidIndices()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            manager.AddItem(@"C:\Apps\A.exe", "A");
            manager.AddItem(@"C:\Apps\B.exe", "B");
            manager.AddItem(@"C:\Apps\C.exe", "C");
            var cat = manager.AddCategory("工具")!;
            foreach (var item in manager.Items)
                AssertEx.True(manager.MoveItemToCategory(item.Id, cat.Id));

            AssertEx.False(manager.MoveItemWithinCategory(1, 1, cat.Id), "no-op move returns false");
            AssertEx.False(manager.MoveItemWithinCategory(5, 0, cat.Id), "out-of-range source returns false");
            AssertEx.False(manager.MoveItemWithinCategory(0, 0, "ghost"), "unknown category returns false");
            AssertEx.True(manager.MoveItemWithinCategory(0, 99, cat.Id), "target is clamped to the last slot");
            AssertEx.Equal("B,C,A", string.Join(",", manager.Items.Select(i => i.DisplayName)));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void MoveItemWithinCategory_NullCategory_TouchesOnlyUncategorizedItems()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            manager.AddItem(@"C:\Apps\A.exe", "A");
            manager.AddItem(@"C:\Apps\B.exe", "B");
            manager.AddItem(@"C:\Apps\C.exe", "C");
            manager.AddItem(@"C:\Apps\D.exe", "D");
            var cat = manager.AddCategory("游戏")!;
            AssertEx.True(manager.MoveItemToCategory(manager.Items[0].Id, cat.Id));
            AssertEx.True(manager.MoveItemToCategory(manager.Items[3].Id, cat.Id));
            // Global order: A(cat), B, C, D(cat).

            AssertEx.True(manager.MoveItemWithinCategory(0, 1, null));
            AssertEx.Equal("A,C,B,D", string.Join(",", manager.Items.Select(i => i.DisplayName)));
            AssertEx.Equal("C,B", string.Join(",", manager.Items.Where(i => i.CategoryId is null).Select(i => i.DisplayName)));
            AssertEx.Equal("A,D", string.Join(",", manager.Items.Where(i => i.CategoryId == cat.Id).Select(i => i.DisplayName)));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void MoveItemToCategory_AssignsUnassignsAndRejectsUnknownIds()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            manager.AddItem(@"C:\Apps\A.exe", "A");
            var cat = manager.AddCategory("办公")!;
            var itemId = manager.Items[0].Id;

            var changedCount = 0;
            manager.Changed += (_, _) => changedCount++;

            AssertEx.False(manager.MoveItemToCategory(itemId, "ghost"), "unknown category is rejected");
            AssertEx.False(manager.MoveItemToCategory("ghost-item", cat.Id), "unknown item is rejected");
            AssertEx.False(manager.MoveItemToCategory(itemId, null), "already uncategorized with null is a no-op");
            AssertEx.False(manager.MoveItemToCategory(itemId, ""), "already uncategorized with empty string is a no-op");
            AssertEx.False(manager.MoveItemToCategory(itemId, "   "), "already uncategorized with whitespace is a no-op");
            AssertEx.Equal(0, changedCount, "no-op moves must not persist or raise Changed");
            AssertEx.True(manager.MoveItemToCategory(itemId, cat.Id));
            AssertEx.Equal(cat.Id, manager.Items[0].CategoryId);
            AssertEx.Equal(1, changedCount);
            AssertEx.False(manager.MoveItemToCategory(itemId, cat.Id), "unchanged category is a no-op");
            AssertEx.Equal(1, changedCount);
            AssertEx.True(manager.MoveItemToCategory(itemId, null), "null category returns the item to the Apps tab");
            AssertEx.True(manager.Items[0].CategoryId is null);
            AssertEx.Equal(2, changedCount);
            AssertEx.False(manager.MoveItemToCategory(itemId, "  "), "whitespace category after unassigning is a no-op");
            AssertEx.Equal(2, changedCount);

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.True(reloaded.StartMenu.Items[0].CategoryId is null);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void AddCategory_EnforcesLimitTrimsNameAndRejectsBlank()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);

            var trimmed = manager.AddCategory("1234567890123");
            AssertEx.True(trimmed is not null);
            AssertEx.Equal("123456789012", trimmed!.Name, "names longer than 12 chars are clamped");

            for (var i = 0; i < StartMenuConfig.MaxCategoryCount - 1; i++)
                AssertEx.True(manager.AddCategory("分类" + i) is not null);

            AssertEx.True(manager.AddCategory("第九个") is null, "the category limit is enforced");
            AssertEx.Equal(StartMenuConfig.MaxCategoryCount, manager.Categories.Count);
            AssertEx.True(manager.AddCategory("") is null, "blank name is rejected");
            AssertEx.True(manager.AddCategory("   ") is null, "whitespace name is rejected");

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(StartMenuConfig.MaxCategoryCount, reloaded.StartMenu.Categories.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void RenameCategory_UpdatesNameAndRejectsInvalidInput()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            var cat = manager.AddCategory("旧名")!;

            var changedCount = 0;
            manager.Changed += (_, _) => changedCount++;

            AssertEx.True(manager.RenameCategory(cat.Id, "  新名  "));
            AssertEx.Equal("新名", manager.Categories[0].Name, "name is trimmed on rename");
            AssertEx.Equal(1, changedCount);
            AssertEx.False(manager.RenameCategory(cat.Id, "新名"), "unchanged name returns false");
            AssertEx.False(manager.RenameCategory(cat.Id, "  新名  "), "unchanged trimmed name returns false");
            AssertEx.False(manager.RenameCategory(cat.Id, ""), "blank name is rejected");
            AssertEx.False(manager.RenameCategory("ghost", "名字"), "unknown id is rejected");
            AssertEx.Equal(1, changedCount, "rejected and no-op renames must not raise Changed");
            AssertEx.Equal("新名", manager.Categories[0].Name);

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal("新名", reloaded.StartMenu.Categories[0].Name);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void RemoveCategory_ReturnsItemsToAppsTab()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            manager.AddItem(@"C:\Apps\A.exe", "A");
            manager.AddItem(@"C:\Apps\B.exe", "B");
            manager.AddItem(@"C:\Apps\C.exe", "C");
            var cat1 = manager.AddCategory("工作")!;
            var cat2 = manager.AddCategory("游戏")!;
            AssertEx.True(manager.MoveItemToCategory(manager.Items[0].Id, cat1.Id));
            AssertEx.True(manager.MoveItemToCategory(manager.Items[1].Id, cat1.Id));
            AssertEx.True(manager.MoveItemToCategory(manager.Items[2].Id, cat2.Id));

            AssertEx.True(manager.RemoveCategory(cat1.Id));
            AssertEx.Equal(1, manager.Categories.Count);
            AssertEx.True(manager.Items[0].CategoryId is null, "items of the removed category fall back to the Apps tab");
            AssertEx.True(manager.Items[1].CategoryId is null);
            AssertEx.Equal(cat2.Id, manager.Items[2].CategoryId, "other categories keep their items");
            AssertEx.False(manager.RemoveCategory(cat1.Id), "removing twice returns false");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void Sanitize_StartMenuCategories_ClampsCountAndResetsOrphanedReferences()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridStartMenuTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var configService = new ConfigService(tempDir);
            var config = new AppConfig();
            var ids = new List<string>();
            for (var i = 0; i < 10; i++)
            {
                var category = new StartMenuCategory { Name = "分类" + i };
                ids.Add(category.Id);
                config.StartMenu.Categories.Add(category);
            }

            config.StartMenu.Items.Add(new StartMenuItem { DisplayName = "X", TargetPath = @"C:\Apps\X.exe", CategoryId = ids[8] });
            config.StartMenu.Items.Add(new StartMenuItem { DisplayName = "Y", TargetPath = @"C:\Apps\Y.exe", CategoryId = ids[2] });
            config.StartMenu.Items.Add(new StartMenuItem { DisplayName = "Z", TargetPath = @"C:\Apps\Z.exe", CategoryId = "ghost" });
            configService.Save(config);

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(StartMenuConfig.MaxCategoryCount, reloaded.StartMenu.Categories.Count, "categories beyond the limit are dropped");
            AssertEx.Equal(ids[2], reloaded.StartMenu.Items[1].CategoryId, "reference to a surviving category is kept");
            AssertEx.True(reloaded.StartMenu.Items[0].CategoryId is null, "reference to a dropped category resets to null");
            AssertEx.True(reloaded.StartMenu.Items[2].CategoryId is null, "ghost reference resets to null");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void Sanitize_StartMenuCategories_DeduplicatesIdsDropsUnnamedAndFillsMissingIds()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridStartMenuTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var configService = new ConfigService(tempDir);
            var config = new AppConfig();
            config.StartMenu.Categories.Add(new StartMenuCategory { Name = "重复", Id = "same-id" });
            config.StartMenu.Categories.Add(new StartMenuCategory { Name = "另一个重复", Id = "same-id" });
            config.StartMenu.Categories.Add(new StartMenuCategory { Name = "   ", Id = Guid.NewGuid().ToString("N") });
            config.StartMenu.Categories.Add(new StartMenuCategory { Name = "保留" });
            config.StartMenu.Categories.Add(new StartMenuCategory { Name = "补Id", Id = "" });
            configService.Save(config);

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(3, reloaded.StartMenu.Categories.Count);
            AssertEx.Equal("重复", reloaded.StartMenu.Categories[0].Name, "the first id occurrence wins");
            AssertEx.Equal("保留", reloaded.StartMenu.Categories[1].Name);
            AssertEx.Equal("补Id", reloaded.StartMenu.Categories[2].Name);
            AssertEx.True(!string.IsNullOrWhiteSpace(reloaded.StartMenu.Categories[2].Id), "missing ids are generated");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void MoveCategory_ReordersAndClampsAndPersists()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            var c1 = manager.AddCategory("一")!;
            var c2 = manager.AddCategory("二")!;
            var c3 = manager.AddCategory("三")!;

            AssertEx.False(manager.MoveCategory(0, 0), "no-op move returns false");
            AssertEx.False(manager.MoveCategory(-1, 0), "out-of-range source returns false");
            AssertEx.False(manager.MoveCategory(3, 0), "source beyond the list returns false");
            AssertEx.True(manager.MoveCategory(0, 2));
            AssertEx.Equal("二,三,一", string.Join(",", manager.Categories.Select(c => c.Name)));
            AssertEx.False(manager.MoveCategory(2, 99), "already at the clamped last slot is a no-op");
            AssertEx.True(manager.MoveCategory(1, 99), "target index is clamped to the last slot");
            AssertEx.Equal("二,一,三", string.Join(",", manager.Categories.Select(c => c.Name)));

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal("二,一,三", string.Join(",", reloaded.StartMenu.Categories.Select(c => c.Name)));
            AssertEx.Equal(c2.Id, reloaded.StartMenu.Categories[0].Id);
            AssertEx.Equal(c1.Id, reloaded.StartMenu.Categories[1].Id);
            AssertEx.Equal(c3.Id, reloaded.StartMenu.Categories[2].Id);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void RemoveCategoryWithSnapshot_AndRestoreCategory_RestoreOrderItemsAndPersistence()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            manager.AddItem(@"C:\Apps\A.exe", "A");
            manager.AddItem(@"C:\Apps\B.exe", "B");
            manager.AddItem(@"C:\Apps\C.exe", "C");
            var work = manager.AddCategory("工作")!;
            var game = manager.AddCategory("游戏")!;
            AssertEx.True(manager.MoveItemToCategory(manager.Items[0].Id, work.Id));
            AssertEx.True(manager.MoveItemToCategory(manager.Items[1].Id, work.Id));
            AssertEx.True(manager.MoveItemToCategory(manager.Items[2].Id, game.Id));

            var snapshot = manager.RemoveCategoryWithSnapshot(work.Id);
            AssertEx.True(snapshot is not null);
            AssertEx.Equal("工作", snapshot!.Name);
            AssertEx.Equal(0, snapshot.Index);
            AssertEx.Equal(2, snapshot.AffectedItemIds.Count);
            AssertEx.Equal(1, manager.Categories.Count);
            AssertEx.True(manager.Items[0].CategoryId is null);
            AssertEx.True(manager.Items[1].CategoryId is null);
            AssertEx.Equal(game.Id, manager.Items[2].CategoryId);

            AssertEx.True(manager.RestoreCategory(snapshot));
            AssertEx.Equal("工作,游戏", string.Join(",", manager.Categories.Select(c => c.Name)));
            AssertEx.Equal(work.Id, manager.Items[0].CategoryId);
            AssertEx.Equal(work.Id, manager.Items[1].CategoryId);
            AssertEx.Equal(game.Id, manager.Items[2].CategoryId);
            AssertEx.False(manager.RestoreCategory(snapshot), "restoring twice is rejected");

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal("工作,游戏", string.Join(",", reloaded.StartMenu.Categories.Select(c => c.Name)));
            AssertEx.Equal(work.Id, reloaded.StartMenu.Items[0].CategoryId);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void RestoreCategory_KeepsItemsRefiledMeanwhileAndRejectsWhenFull()
    {
        var (configService, config, tempDir) = CreateTemp();
        try
        {
            var manager = new StartMenuManager(config, configService);
            manager.AddItem(@"C:\Apps\A.exe", "A");
            manager.AddItem(@"C:\Apps\B.exe", "B");
            var work = manager.AddCategory("工作")!;
            var game = manager.AddCategory("游戏")!;
            AssertEx.True(manager.MoveItemToCategory(manager.Items[0].Id, work.Id));
            AssertEx.True(manager.MoveItemToCategory(manager.Items[1].Id, work.Id));

            var snapshot = manager.RemoveCategoryWithSnapshot(work.Id)!;
            // User re-files A into 游戏 before pressing undo.
            AssertEx.True(manager.MoveItemToCategory(manager.Items[0].Id, game.Id));

            AssertEx.True(manager.RestoreCategory(snapshot));
            AssertEx.Equal(game.Id, manager.Items[0].CategoryId, "items re-filed meanwhile are not overwritten");
            AssertEx.Equal(work.Id, manager.Items[1].CategoryId, "still-uncategorized items are restored");

            // Remove again, then fill the category list to the limit: undo must be rejected.
            var snapshot2 = manager.RemoveCategoryWithSnapshot(work.Id)!;
            while (manager.Categories.Count < StartMenuConfig.MaxCategoryCount)
                AssertEx.True(manager.AddCategory("填充" + manager.Categories.Count) is not null);
            AssertEx.False(manager.RestoreCategory(snapshot2), "restore fails when the category limit is reached");
            AssertEx.Equal(StartMenuConfig.MaxCategoryCount, manager.Categories.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void Sanitize_StartMenuCategories_TruncatesLongNamesAndNormalizesBlankReferences()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridStartMenuTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var configService = new ConfigService(tempDir);
            var config = new AppConfig();
            var category = new StartMenuCategory { Name = "  0123456789012345  " };
            config.StartMenu.Categories.Add(category);
            config.StartMenu.Items.Add(new StartMenuItem { DisplayName = "A", TargetPath = @"C:\Apps\A.exe", CategoryId = "   " });
            config.StartMenu.Items.Add(new StartMenuItem { DisplayName = "B", TargetPath = @"C:\Apps\B.exe", CategoryId = category.Id });
            configService.Save(config);

            var reloaded = configService.LoadOrCreate(() => new AppConfig());
            AssertEx.Equal(StartMenuManager.MaxCategoryNameLength, reloaded.StartMenu.Categories[0].Name.Length);
            AssertEx.Equal("012345678901", reloaded.StartMenu.Categories[0].Name, "names are trimmed then truncated to 12 chars");
            AssertEx.True(reloaded.StartMenu.Items[0].CategoryId is null, "blank category references normalize to null");
            AssertEx.Equal(category.Id, reloaded.StartMenu.Items[1].CategoryId);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
