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

        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new ConfigService(tempDir);
            var config = new AppConfig();
            config.DropShelf.UseGlassPillStyle = true;
            svc.Save(config);

            var reloaded = svc.LoadOrCreate(() => new AppConfig());
            AssertEx.True(reloaded.DropShelf.UseGlassPillStyle);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
