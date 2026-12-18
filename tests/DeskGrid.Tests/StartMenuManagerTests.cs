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
}
