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
}
