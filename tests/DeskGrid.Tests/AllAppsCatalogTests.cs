using System.Diagnostics;
using DeskGrid.Win32.Services;

namespace DeskGrid.Tests;

public sealed class AllAppsCatalogTests
{
    private static string CreateTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "DeskGridAllAppsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Touch(string root, string relativePath)
    {
        var full = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, []);
    }

    private static void DeleteTempRoot(string root)
    {
        try { Directory.Delete(root, recursive: true); } catch { }
    }

    [TestFact]
    public void FolderGroupsMainHelpAndUninstall_NonLaunchableFilesIgnored()
    {
        var root = CreateTempRoot();
        try
        {
            Touch(root, @"Example App\Example App.lnk");
            Touch(root, @"Example App\卸载 Example App.lnk");
            Touch(root, @"Example App\帮助.lnk");
            Touch(root, @"Example App\readme.txt");
            Touch(root, @"Example App\manual.chm");

            var items = AllAppsCatalog.ScanDirectories([root]);

            AssertEx.Equal(1, items.Count);
            var folder = items[0];
            AssertEx.True(folder.IsFolder);
            AssertEx.Equal("Example App", folder.DisplayName);
            AssertEx.Equal(3, folder.Children.Count);
            AssertEx.Equal("Example App", folder.Children[0].DisplayName);
            AssertEx.Equal("帮助", folder.Children[1].DisplayName);
            AssertEx.Equal("卸载 Example App", folder.Children[2].DisplayName);
            AssertEx.Equal(
                Path.Combine(root, "Example App", "Example App.lnk"),
                folder.Children[0].TargetPath);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [TestFact]
    public void SingleShortcutFolder_IsPromotedToStandaloneApp()
    {
        var root = CreateTempRoot();
        try
        {
            Touch(root, @"单应用\OnlyApp.lnk");

            var items = AllAppsCatalog.ScanDirectories([root]);

            AssertEx.Equal(1, items.Count);
            var item = items[0];
            AssertEx.False(item.IsFolder);
            AssertEx.Equal("OnlyApp", item.DisplayName);
            AssertEx.Equal(Path.Combine(root, "单应用", "OnlyApp.lnk"), item.TargetPath);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [TestFact]
    public void SingleShortcutFolderWithSameName_IsPromotedAndDeduplicatesLooseShortcut()
    {
        var root = CreateTempRoot();
        try
        {
            Touch(root, @"Visual Studio Code\Visual Studio Code.lnk");

            var singleOnly = AllAppsCatalog.ScanDirectories([root]);

            AssertEx.Equal(1, singleOnly.Count);
            AssertEx.False(singleOnly[0].IsFolder);
            AssertEx.Equal("Visual Studio Code", singleOnly[0].DisplayName);
            AssertEx.Equal(
                Path.Combine(root, "Visual Studio Code", "Visual Studio Code.lnk"),
                singleOnly[0].TargetPath);

            // Adding a loose shortcut with the same name must deduplicate cleanly instead of
            // dropping both or emitting duplicates.
            Touch(root, "Visual Studio Code.lnk");

            var withLoose = AllAppsCatalog.ScanDirectories([root]);

            AssertEx.Equal(1, withLoose.Count);
            AssertEx.False(withLoose[0].IsFolder);
            AssertEx.Equal("Visual Studio Code", withLoose[0].DisplayName);
            AssertEx.Equal(
                Path.Combine(root, "Visual Studio Code", "Visual Studio Code.lnk"),
                withLoose[0].TargetPath);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [TestFact]
    public void NestedSubdirectories_AreClampedAtMaxDirectoryDepth()
    {
        var root = CreateTempRoot();
        try
        {
            var appDir = Path.Combine(root, "DeepApp");
            Touch(root, @"DeepApp\RootShortcut.lnk");

            var current = appDir;
            for (var depth = 1; depth <= AllAppsCatalog.MaxDirectoryDepth + 2; depth++)
            {
                current = Path.Combine(current, $"L{depth}");
                Directory.CreateDirectory(current);
                if (depth == AllAppsCatalog.MaxDirectoryDepth)
                    File.WriteAllBytes(Path.Combine(current, "AtLimit.lnk"), []);
                else if (depth == AllAppsCatalog.MaxDirectoryDepth + 1)
                    File.WriteAllBytes(Path.Combine(current, "BeyondLimit.lnk"), []);
            }

            var items = AllAppsCatalog.ScanDirectories([root]);

            AssertEx.Equal(1, items.Count);
            AssertEx.True(items[0].IsFolder);
            var childNames = items[0].Children.Select(c => c.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            AssertEx.True(childNames.Contains("RootShortcut"), "depth-0 shortcut is included");
            AssertEx.True(childNames.Contains("AtLimit"), "shortcut at MaxDirectoryDepth is included");
            AssertEx.False(childNames.Contains("BeyondLimit"), "shortcut deeper than MaxDirectoryDepth is skipped");
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [TestFact]
    public void SubdirectoryReparsePoints_AreSkippedIncludingCircularJunctions()
    {
        var root = CreateTempRoot();
        var external = CreateTempRoot();
        var loopJunction = Path.Combine(root, "LoopApp", "SelfLoop");
        var externalJunction = Path.Combine(root, "LoopApp", "ExternalLink");
        try
        {
            Touch(root, @"LoopApp\LoopApp.lnk");
            Touch(root, @"LoopApp\Help.lnk");
            Touch(external, "ExternalSecret.lnk");

            if (!TryCreateJunction(loopJunction, Path.Combine(root, "LoopApp")) ||
                !TryCreateJunction(externalJunction, external))
            {
                return;
            }

            AssertEx.True(
                (File.GetAttributes(loopJunction) & FileAttributes.ReparsePoint) != 0,
                "test junction must carry ReparsePoint attribute");

            var items = AllAppsCatalog.ScanDirectories([root]);

            AssertEx.Equal(1, items.Count);
            AssertEx.True(items[0].IsFolder);
            AssertEx.Equal("LoopApp", items[0].DisplayName);
            AssertEx.Equal(2, items[0].Children.Count);
            AssertEx.False(
                items[0].Children.Any(c => string.Equals(c.DisplayName, "ExternalSecret", StringComparison.OrdinalIgnoreCase)),
                "reparse-point subdirectory targets must not be traversed");
        }
        finally
        {
            try { if (Directory.Exists(loopJunction)) Directory.Delete(loopJunction, recursive: false); } catch { }
            try { if (Directory.Exists(externalJunction)) Directory.Delete(externalJunction, recursive: false); } catch { }
            DeleteTempRoot(root);
            DeleteTempRoot(external);
        }
    }

    private static bool TryCreateJunction(string linkPath, string targetPath)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (proc is null)
                return false;
            proc.WaitForExit(5000);
            return proc.ExitCode == 0 && Directory.Exists(linkPath);
        }
        catch
        {
            return false;
        }
    }

    [TestFact]
    public void EmptyFoldersAndNonLaunchableFiles_AreIgnored()
    {
        var root = CreateTempRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "EmptyFolder"));
            Touch(root, "desktop.ini");
            Touch(root, "说明.txt");
            Touch(root, "readme.chm");
            Touch(root, @"OnlyDocs\notes.txt");
            Touch(root, @"OnlyDocs\help.chm");

            var items = AllAppsCatalog.ScanDirectories([root]);

            AssertEx.Equal(0, items.Count);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [TestFact]
    public void TopLevelItems_MixFoldersAndLooseShortcuts_Alphabetically()
    {
        var root = CreateTempRoot();
        try
        {
            Touch(root, @"Beta\Beta.lnk");
            Touch(root, @"Beta\Uninstall Beta.lnk");
            Touch(root, "Alpha.lnk");
            Touch(root, "Gamma.url");
            Touch(root, "Delta.appref-ms");

            var items = AllAppsCatalog.ScanDirectories([root]);

            AssertEx.Equal(4, items.Count);
            AssertEx.Equal("Alpha", items[0].DisplayName);
            AssertEx.False(items[0].IsFolder);
            AssertEx.Equal("Beta", items[1].DisplayName);
            AssertEx.True(items[1].IsFolder);
            AssertEx.Equal("Delta", items[2].DisplayName);
            AssertEx.Equal("Gamma", items[3].DisplayName);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [TestFact]
    public void MultipleRoots_MergeSameFolderAndDeduplicateNames()
    {
        var root1 = CreateTempRoot();
        var root2 = CreateTempRoot();
        try
        {
            Touch(root1, @"Tools\App.lnk");
            Touch(root1, "Loose.lnk");
            Touch(root2, @"Tools\App.lnk");
            Touch(root2, @"Tools\Uninstall Tools.lnk");
            Touch(root2, "Loose.lnk");
            Touch(root2, "Other.url");

            var items = AllAppsCatalog.ScanDirectories([root1, root2]);

            AssertEx.Equal(3, items.Count);
            AssertEx.Equal("Loose", items[0].DisplayName);
            AssertEx.Equal("Other", items[1].DisplayName);
            AssertEx.Equal("Tools", items[2].DisplayName);
            AssertEx.True(items[2].IsFolder);
            AssertEx.Equal(2, items[2].Children.Count);
            AssertEx.Equal("App", items[2].Children[0].DisplayName);
            AssertEx.Equal("Uninstall Tools", items[2].Children[1].DisplayName);
        }
        finally
        {
            DeleteTempRoot(root1);
            DeleteTempRoot(root2);
        }
    }

    [TestFact]
    public void LooseShortcutWithSameNameAsFolder_IsDroppedInFavorOfFolder()
    {
        var root = CreateTempRoot();
        try
        {
            Touch(root, @"示例应用\示例应用.lnk");
            Touch(root, @"示例应用\卸载示例应用.lnk");
            Touch(root, "示例应用.lnk");

            var items = AllAppsCatalog.ScanDirectories([root]);

            AssertEx.Equal(1, items.Count);
            AssertEx.True(items[0].IsFolder);
            AssertEx.Equal("示例应用", items[0].DisplayName);
            AssertEx.Equal(2, items[0].Children.Count);
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    [TestFact]
    public void GetGroupLetter_LatinChineseDigitsAndSymbols()
    {
        AssertEx.Equal("A", AllAppsCatalog.GetGroupLetter("Alpha Tool"));
        AssertEx.Equal("W", AllAppsCatalog.GetGroupLetter("writer"));
        AssertEx.Equal("A", AllAppsCatalog.GetGroupLetter("阿波罗工具"));
        AssertEx.Equal("B", AllAppsCatalog.GetGroupLetter("白云记事"));
        AssertEx.Equal("B", AllAppsCatalog.GetGroupLetter("笔记工具"));
        AssertEx.Equal("C", AllAppsCatalog.GetGroupLetter("创意工具"));
        AssertEx.Equal("D", AllAppsCatalog.GetGroupLetter("电脑工具"));
        AssertEx.Equal("F", AllAppsCatalog.GetGroupLetter("飞鸟工具"));
        AssertEx.Equal("J", AllAppsCatalog.GetGroupLetter("记事工具"));
        AssertEx.Equal("K", AllAppsCatalog.GetGroupLetter("看图工具"));
        AssertEx.Equal("T", AllAppsCatalog.GetGroupLetter("通讯工具"));
        AssertEx.Equal("W", AllAppsCatalog.GetGroupLetter("网页工具"));
        AssertEx.Equal("X", AllAppsCatalog.GetGroupLetter("学习软件"));
        AssertEx.Equal("Z", AllAppsCatalog.GetGroupLetter("桌面工具"));
        // GB2312 level-2 Hanzi (not in the pinyin-ordered level-1 table) use the collation fallback.
        AssertEx.Equal("J", AllAppsCatalog.GetGroupLetter("飓风工具"));
        AssertEx.Equal("M", AllAppsCatalog.GetGroupLetter("淼淼工具"));
        AssertEx.Equal("X", AllAppsCatalog.GetGroupLetter("鑫鑫工具"));
        AssertEx.Equal("#", AllAppsCatalog.GetGroupLetter("5号工具"));
        AssertEx.Equal("#", AllAppsCatalog.GetGroupLetter("7号工具"));
        AssertEx.Equal("#", AllAppsCatalog.GetGroupLetter("【示例】安装选项"));
        AssertEx.Equal("#", AllAppsCatalog.GetGroupLetter(""));
    }

    [TestFact]
    public void GroupItems_PutsEnglishAndChineseTogether_AndSymbolsLast()
    {
        var items = new List<AllAppsItem>
        {
            new("网页工具", @"C:\Start\web.lnk", []),
            new("阿波罗工具", null, [new("阿波罗工具", @"C:\Start\a.lnk"), new("卸载阿波罗工具", @"C:\Start\b.lnk")]),
            new("5号工具", @"C:\Start\5.lnk", []),
            new("Alpha Tool", @"C:\Start\alpha.lnk", []),
            new("Xenon", @"C:\Start\xenon.lnk", []),
            new("白云记事", null, [new("白云记事", @"C:\Start\c.lnk"), new("卸载白云记事", @"C:\Start\d.lnk")]),
            new("7号工具", null, [new("7号工具", @"C:\Start\e.lnk"), new("7号工具帮助", @"C:\Start\f.lnk")]),
            new("Writer", @"C:\Start\writer.lnk", [])
        };

        var groups = AllAppsCatalog.GroupItems(items);

        AssertEx.Equal("A,B,W,X,#", string.Join(",", groups.Select(g => g.Letter)));

        var aGroup = groups[0].Items;
        AssertEx.Equal(2, aGroup.Count);
        AssertEx.True(aGroup.Any(i => i.DisplayName == "Alpha Tool"));
        AssertEx.True(aGroup.Any(i => i.DisplayName == "阿波罗工具"));
        AssertEx.Equal("白云记事", groups[1].Items[0].DisplayName);
        var wGroup = groups[2].Items;
        AssertEx.Equal(2, wGroup.Count);
        AssertEx.True(wGroup.Any(i => i.DisplayName == "网页工具"));
        AssertEx.True(wGroup.Any(i => i.DisplayName == "Writer"));
        AssertEx.Equal("Xenon", groups[3].Items[0].DisplayName);

        var symbolGroup = groups[4].Items;
        AssertEx.Equal(2, symbolGroup.Count);
        AssertEx.True(symbolGroup.Any(i => i.DisplayName == "5号工具"));
        AssertEx.True(symbolGroup.Any(i => i.DisplayName == "7号工具"));
    }

    [TestFact]
    public void MergeFlatApps_SkipsNamesAlreadyPresent_AndSorts()
    {
        var items = new List<AllAppsItem>
        {
            new("Example App", null,
            [
                new InstalledAppEntry("Example App", @"C:\Start\Example App\Example App.lnk"),
                new InstalledAppEntry("卸载 Example App", @"C:\Start\Example App\卸载 Example App.lnk")
            ]),
            new("Notes", @"C:\Start\Notes.lnk", [])
        };

        var flat = new List<InstalledAppEntry>
        {
            new("Example App", @"shell:AppsFolder\Microsoft.AutoGenerated.{AAAA}"),
            new("卸载 Example App", @"shell:AppsFolder\Microsoft.AutoGenerated.{BBBB}"),
            new("Calendar", @"shell:AppsFolder\Microsoft.WindowsCalendar_8wekyb3d8bbwe!App")
        };

        var merged = AllAppsCatalog.MergeFlatApps(items, flat);

        AssertEx.Equal(3, merged.Count);
        AssertEx.Equal("Calendar", merged[0].DisplayName);
        AssertEx.False(merged[0].IsFolder);
        AssertEx.Equal(@"shell:AppsFolder\Microsoft.WindowsCalendar_8wekyb3d8bbwe!App", merged[0].TargetPath);
        AssertEx.Equal("Example App", merged[1].DisplayName);
        AssertEx.True(merged[1].IsFolder);
        AssertEx.Equal("Notes", merged[2].DisplayName);
    }

    [TestFact]
    public void MergeFlatApps_WithNoNewEntries_ReturnsOriginalList()
    {
        var items = new List<AllAppsItem> { new("Notes", @"C:\Start\Notes.lnk", []) };
        var flat = new List<InstalledAppEntry> { new("Notes", @"shell:AppsFolder\Microsoft.AutoGenerated.{AAAA}") };

        var merged = AllAppsCatalog.MergeFlatApps(items, flat);

        AssertEx.Equal(1, merged.Count);
        AssertEx.Equal("Notes", merged[0].DisplayName);
    }
}
