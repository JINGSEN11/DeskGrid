using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public static class DropShelfEdgeResolverTests
{
    [TestFact]
    public static void ResolveShelfEdge_AutoAvoidsLeftAndRightDock()
    {
        AssertEx.Equal(ShelfEdge.Right, DropShelfService.ResolveShelfEdge(DropShelfPreferredEdge.Auto, DockEdge.Left));
        AssertEx.Equal(ShelfEdge.Left, DropShelfService.ResolveShelfEdge(DropShelfPreferredEdge.Auto, DockEdge.Right));
        AssertEx.Equal(ShelfEdge.Right, DropShelfService.ResolveShelfEdge(DropShelfPreferredEdge.Auto, DockEdge.Bottom));
        AssertEx.Equal(ShelfEdge.Right, DropShelfService.ResolveShelfEdge(DropShelfPreferredEdge.Auto, DockEdge.Top));
    }

    [TestFact]
    public static void ResolveShelfEdge_ManualOverridesDockEdge()
    {
        AssertEx.Equal(ShelfEdge.Left, DropShelfService.ResolveShelfEdge(DropShelfPreferredEdge.Left, DockEdge.Left));
        AssertEx.Equal(ShelfEdge.Left, DropShelfService.ResolveShelfEdge(DropShelfPreferredEdge.Left, DockEdge.Right));
        AssertEx.Equal(ShelfEdge.Right, DropShelfService.ResolveShelfEdge(DropShelfPreferredEdge.Right, DockEdge.Right));
        AssertEx.Equal(ShelfEdge.Right, DropShelfService.ResolveShelfEdge(DropShelfPreferredEdge.Right, DockEdge.Left));
    }

    [TestFact]
    public static void DropShelfSettings_GlassPillStyleDefaultsOffAndPersists()
    {
        AssertEx.False(new DropShelfSettings().UseGlassPillStyle);
        AssertEx.Near(0.5, new DropShelfSettings().VerticalAnchor);

        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            var config = new AppConfig();
            config.DropShelf.UseGlassPillStyle = true;
            config.DropShelf.VerticalAnchor = 0.72;
            svc.Save(config);

            var reloaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.True(reloaded.DropShelf.UseGlassPillStyle);
            AssertEx.Near(0.72, reloaded.DropShelf.VerticalAnchor);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public static void DropShelfSettings_VerticalAnchorSanitizesOutOfRangeAndMissing()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(Path.Combine(tempDir, "config.json"), """{ "dropShelf": { "verticalAnchor": 5.0 } }""");
            var svc = new ConfigService(tempDir);
            var clampedHigh = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.Near(1.0, clampedHigh.DropShelf.VerticalAnchor);

            File.WriteAllText(Path.Combine(tempDir, "config.json"), """{ "dropShelf": { "verticalAnchor": -2.0 } }""");
            var clampedLow = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.Near(0.0, clampedLow.DropShelf.VerticalAnchor);

            File.WriteAllText(Path.Combine(tempDir, "config.json"), """{ "dropShelf": { } }""");
            var missing = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.Near(0.5, missing.DropShelf.VerticalAnchor);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
