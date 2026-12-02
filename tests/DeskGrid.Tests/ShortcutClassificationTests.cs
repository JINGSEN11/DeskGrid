using System.Runtime.InteropServices;
using System.Text;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public sealed class ShortcutClassificationTests
{
    private sealed class DictionaryShortcutResolver(Dictionary<string, ShortcutMetadata> map) : IShortcutMetadataResolver
    {
        public ShortcutMetadata Resolve(string filePath)
        {
            var fileName = Path.GetFileName(filePath);
            return map.TryGetValue(fileName, out var meta) ? meta : ShortcutMetadata.Empty;
        }
    }

    [TestFact]
    public void UrlShortcutParser_ExtractsGameAndToolProtocolsAndFileTargets()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridUrlParserTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);

            var steamUrl = Path.Combine(tempDir, "CS2.url");
            File.WriteAllText(steamUrl, "[InternetShortcut]\r\nURL=steam://rungameid/730\r\nIconIndex=0\r\n");

            var epicUrl = Path.Combine(tempDir, "Fortnite.url");
            File.WriteAllText(epicUrl, "[InternetShortcut]\r\nURL=com.epicgames.launcher://apps/fn?action=launch\r\n");

            var wegameUrl = Path.Combine(tempDir, "LOL.url");
            File.WriteAllText(wegameUrl, "[InternetShortcut]\r\nURL=wegame://start/26\r\n");

            var epicShortUrl = Path.Combine(tempDir, "AlanWake.url");
            File.WriteAllText(epicShortUrl, "[InternetShortcut]\r\nURL=epic://launch/aw2\r\n");

            var vscodeUrl = Path.Combine(tempDir, "OpenRepo.url");
            File.WriteAllText(vscodeUrl, "[InternetShortcut]\r\nURL=vscode://file/D:/Projects/DeskGrid\r\n");

            var steamMeta = WindowsShortcutMetadataResolver.ResolveUrlShortcut(steamUrl);
            AssertEx.Equal("steam://", steamMeta.UrlProtocol);
            AssertEx.Equal("steam://rungameid/730", steamMeta.TargetUrl);

            var epicMeta = WindowsShortcutMetadataResolver.ResolveUrlShortcut(epicUrl);
            AssertEx.Equal("com.epicgames.launcher://", epicMeta.UrlProtocol);

            var wegameMeta = WindowsShortcutMetadataResolver.ResolveUrlShortcut(wegameUrl);
            AssertEx.Equal("wegame://", wegameMeta.UrlProtocol);

            var epicShortMeta = WindowsShortcutMetadataResolver.ResolveUrlShortcut(epicShortUrl);
            AssertEx.Equal("epic://", epicShortMeta.UrlProtocol);

            var vscodeMeta = WindowsShortcutMetadataResolver.ResolveUrlShortcut(vscodeUrl);
            AssertEx.Equal("vscode://", vscodeMeta.UrlProtocol);

            var scan = DesktopOrganizerService.ScanDesktop([tempDir]);
            AssertEx.Equal(5, scan.TotalCount);
            AssertEx.Equal(2, scan.CategorySummaries.Count, "Should produce GamesAndEntertainment and DevAndTools only.");
            AssertEx.Equal(4, scan.Entries.Count(e => e.Category == DesktopCategory.GamesAndEntertainment));
            AssertEx.Equal(1, scan.Entries.Count(e => e.Category == DesktopCategory.DevAndTools));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void RealLnkShortcutParser_ResolvesTargetPathArgumentsAndProtocolViaCom()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridLnkComTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);

            // Create real Windows .lnk files using IShellLinkW pointing to real/fake install paths
            var dummyExe = Path.Combine(tempDir, "launcher.exe");
            File.WriteAllText(dummyExe, "placeholder");

            var gameLnk = Path.Combine(tempDir, "神秘作品.lnk");
            CreateRealLnk(gameLnk, dummyExe, arguments: "-com.epicgames.launcher://apps/mystery?action=launch", workingDir: @"D:\Epic Games\Mystery");

            var devLnk = Path.Combine(tempDir, "日常入口.lnk");
            CreateRealLnk(devLnk, dummyExe, arguments: string.Empty, workingDir: @"C:\Users\Dev\AppData\Local\Programs\Microsoft VS Code");

            var gameMeta = WindowsShortcutMetadataResolver.ResolveLnkShortcut(gameLnk);
            AssertEx.Equal("com.epicgames.launcher://", gameMeta.UrlProtocol);
            AssertEx.True(!string.IsNullOrWhiteSpace(gameMeta.TargetPath), "Real .lnk TargetPath should resolve.");

            var devMeta = WindowsShortcutMetadataResolver.ResolveLnkShortcut(devLnk);
            AssertEx.True(devMeta.WorkingDirectory?.Contains("Microsoft VS Code", StringComparison.OrdinalIgnoreCase) == true);

            var scan = DesktopOrganizerService.ScanDesktop([tempDir]);
            var gameEntry = scan.Entries.Single(e => e.DisplayName == "神秘作品");
            var devEntry = scan.Entries.Single(e => e.DisplayName == "日常入口");

            AssertEx.Equal(DesktopCategory.GamesAndEntertainment, gameEntry.Category);
            AssertEx.Equal("com.epicgames.launcher://", gameEntry.ResolvedUrlProtocol);
            AssertEx.Equal(DesktopCategory.DevAndTools, devEntry.Category);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void RuleEngine_EnforcesStrictStagePriority_ProtocolThenTargetPathThenDisplayNameThenFallback()
    {
        var engine = ShortcutClassificationEngine.Default;

        // 1. Protocol beats TargetPath and DisplayName
        var protoMatch = engine.Evaluate(new ShortcutClassificationContext(
            DisplayName: "微信文档",
            FullPath: @"C:\Users\Demo\Desktop\微信文档.url",
            Extension: ".url",
            Metadata: new ShortcutMetadata(
                TargetPath: @"C:\Program Files\Microsoft VS Code\Code.exe",
                TargetUrl: "steam://rungameid/570",
                UrlProtocol: "steam://")));
        AssertEx.Equal(DesktopCategory.GamesAndEntertainment, protoMatch.Category);
        AssertEx.Equal(ShortcutMatchStage.Protocol, protoMatch.Stage);

        // 2. TargetPath beats DisplayName (opaque game name inside SteamLibrary)
        var pathMatch = engine.Evaluate(new ShortcutClassificationContext(
            DisplayName: "我的快捷方式",
            FullPath: @"C:\Users\Demo\Desktop\我的快捷方式.lnk",
            Extension: ".lnk",
            Metadata: new ShortcutMetadata(
                TargetPath: @"D:\SteamLibrary\steamapps\common\HiddenGem\game.exe")));
        AssertEx.Equal(DesktopCategory.GamesAndEntertainment, pathMatch.Category);
        AssertEx.Equal(ShortcutMatchStage.TargetPath, pathMatch.Stage);

        // 3. DisplayName applies when neither protocol nor target path matches
        var nameMatch = engine.Evaluate(new ShortcutClassificationContext(
            DisplayName: "5E对战平台",
            FullPath: @"C:\Users\Demo\Desktop\5E对战平台.lnk",
            Extension: ".lnk",
            Metadata: new ShortcutMetadata(TargetPath: @"D:\Apps\Launcher\start.exe")));
        AssertEx.Equal(DesktopCategory.GamesAndEntertainment, nameMatch.Category);
        AssertEx.Equal(ShortcutMatchStage.DisplayName, nameMatch.Stage);

        // 4. Fallback to Applications ("常用软件") for regular unmatched app
        var fallbackMatch = engine.Evaluate(new ShortcutClassificationContext(
            DisplayName: "AcmeViewer",
            FullPath: @"C:\Users\Demo\Desktop\AcmeViewer.lnk",
            Extension: ".lnk",
            Metadata: new ShortcutMetadata(TargetPath: @"C:\Program Files\AcmeCorp\AcmeViewer\viewer.exe")));
        AssertEx.Equal(DesktopCategory.Applications, fallbackMatch.Category);
        AssertEx.Equal(ShortcutMatchStage.Fallback, fallbackMatch.Stage);
    }

    [TestFact]
    public void RuleEngine_ClassifiesAllFiveShortcutVerticalsAndAvoidsShortTokenFalsePositives()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridFiveGroupsTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);

            var files = new[]
            {
                // Games & Entertainment
                "SteamGame.url",
                "5E对战平台.lnk",
                // Dev & Tools
                "CodeEditor.lnk",
                "Docker Desktop.lnk",
                "Windows Terminal.lnk",
                // Peripherals & System
                "飞智空间站.lnk",
                "NVIDIA App.lnk",
                "控制面板.lnk",
                // Office & Cloud
                "百度网盘.lnk",
                "同步空间.lnk",
                "WPS Office.lnk",
                "飞书.lnk",
                "Google Chrome.lnk",
                // Fallback Common Apps (also testing false-positive resistance against "Program", "Knowledge", "Password", "Upstream")
                "MyPhotoTool.lnk",
                "KnowledgeBase.lnk",
                "PasswordVault.lnk",
                "UpstreamReader.lnk"
            };

            foreach (var f in files)
                File.WriteAllText(Path.Combine(tempDir, f), "placeholder");

            var resolver = new DictionaryShortcutResolver(new Dictionary<string, ShortcutMetadata>(StringComparer.OrdinalIgnoreCase)
            {
                ["SteamGame.url"] = new(TargetUrl: "steam://rungameid/1245620", UrlProtocol: "steam://"),
                ["5E对战平台.lnk"] = new(TargetPath: @"D:\5EClient\5EClient.exe"),
                ["CodeEditor.lnk"] = new(TargetPath: @"C:\Users\Dev\AppData\Local\Programs\Microsoft VS Code\Code.exe"),
                ["Docker Desktop.lnk"] = new(TargetPath: @"C:\Program Files\Docker\Docker\Docker Desktop.exe"),
                ["Windows Terminal.lnk"] = new(TargetPath: @"C:\Users\Dev\AppData\Local\Microsoft\WindowsApps\wt.exe"),
                ["飞智空间站.lnk"] = new(TargetPath: @"C:\Program Files\Flydigi\FlydigiSpaceStation.exe"),
                ["NVIDIA App.lnk"] = new(TargetPath: @"C:\Program Files\NVIDIA Corporation\NVIDIA App\NVIDIA App.exe"),
                ["控制面板.lnk"] = new(TargetPath: @"C:\Windows\System32\control.exe"),
                ["百度网盘.lnk"] = new(TargetPath: @"C:\Users\Dev\AppData\Roaming\baidu\BaiduNetdisk\BaiduNetdisk.exe"),
                ["同步空间.lnk"] = new(TargetPath: @"C:\Program Files\SyncSpace\SyncSpace.exe"),
                ["WPS Office.lnk"] = new(TargetPath: @"C:\Users\Dev\AppData\Local\Kingsoft\WPS Office\ksolaunch.exe"),
                ["飞书.lnk"] = new(TargetPath: @"C:\Users\Dev\AppData\Local\Feishu\Feishu.exe"),
                ["Google Chrome.lnk"] = new(TargetPath: @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
                // All 4 below live inside "Program Files" (contains "rog"!) or have tricky substrings, must stay in 常用软件!
                ["MyPhotoTool.lnk"] = new(TargetPath: @"C:\Program Files\MyPhotoTool\app.exe"),
                ["KnowledgeBase.lnk"] = new(TargetPath: @"C:\Program Files\KnowledgeBase\kb.exe"),
                ["PasswordVault.lnk"] = new(TargetPath: @"C:\Program Files\PasswordVault\vault.exe"),
                ["UpstreamReader.lnk"] = new(TargetPath: @"C:\Program Files\UpstreamReader\reader.exe")
            });

            var scan = DesktopOrganizerService.ScanDesktop([tempDir], shortcutResolver: resolver);
            AssertEx.Equal(17, scan.TotalCount);
            AssertEx.Equal(5, scan.CategorySummaries.Count, "All 5 shortcut vertical groups should be populated, and empty file groups hidden.");

            AssertEx.Equal(2, scan.Entries.Count(e => e.Category == DesktopCategory.GamesAndEntertainment));
            AssertEx.Equal(3, scan.Entries.Count(e => e.Category == DesktopCategory.DevAndTools));
            AssertEx.Equal(3, scan.Entries.Count(e => e.Category == DesktopCategory.PeripheralsAndSystem));
            AssertEx.Equal(5, scan.Entries.Count(e => e.Category == DesktopCategory.OfficeAndCloud));
            AssertEx.Equal(4, scan.Entries.Count(e => e.Category == DesktopCategory.Applications));

            // Verify summary display order matches design
            var orderedCategories = scan.CategorySummaries.Select(s => s.Category).ToArray();
            AssertEx.Equal(DesktopCategory.GamesAndEntertainment, orderedCategories[0]);
            AssertEx.Equal(DesktopCategory.DevAndTools, orderedCategories[1]);
            AssertEx.Equal(DesktopCategory.PeripheralsAndSystem, orderedCategories[2]);
            AssertEx.Equal(DesktopCategory.OfficeAndCloud, orderedCategories[3]);
            AssertEx.Equal(DesktopCategory.Applications, orderedCategories[4]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestFact]
    public void RuleEngine_SupportsCustomExtensibleRules()
    {
        var customEngine = ShortcutClassificationEngine.Default.WithAdditionalRules(
            new ShortcutCategoryRule(
                Category: DesktopCategory.DevAndTools,
                Priority: 1,
                ProtocolPrefixes: ["mycorp-ide://"],
                TargetPathKeywords: ["/internal-sdk/"],
                DisplayNameKeywords: ["内部研发工具"]));

        var byProto = customEngine.Evaluate(new ShortcutClassificationContext(
            "Launch", @"C:\Desktop\Launch.url", ".url",
            new ShortcutMetadata(TargetUrl: "mycorp-ide://open", UrlProtocol: "mycorp-ide://")));
        AssertEx.Equal(DesktopCategory.DevAndTools, byProto.Category);
        AssertEx.Equal(ShortcutMatchStage.Protocol, byProto.Stage);

        var byPath = customEngine.Evaluate(new ShortcutClassificationContext(
            "Runner", @"C:\Desktop\Runner.lnk", ".lnk",
            new ShortcutMetadata(TargetPath: @"D:\Tools\Internal-SDK\runner.exe")));
        AssertEx.Equal(DesktopCategory.DevAndTools, byPath.Category);
        AssertEx.Equal(ShortcutMatchStage.TargetPath, byPath.Stage);
    }

    private static void CreateRealLnk(string lnkPath, string targetPath, string arguments, string workingDir)
    {
        var link = (ITestShellLinkW)new TestShellLinkCom();
        try
        {
            link.SetPath(targetPath);
            if (!string.IsNullOrEmpty(arguments))
                link.SetArguments(arguments);
            if (!string.IsNullOrEmpty(workingDir))
                link.SetWorkingDirectory(workingDir);

            var persistFile = (ITestPersistFile)link;
            persistFile.Save(lnkPath, true);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class TestShellLinkCom { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface ITestShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, nint pfd, uint fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(nint hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface ITestPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig]
        int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
