namespace DeskGrid.Core.Services;

public enum ShortcutMatchStage
{
    Fallback,
    Protocol,
    TargetPath,
    DisplayName
}

public sealed record ShortcutClassificationContext(
    string DisplayName,
    string FullPath,
    string? Extension,
    ShortcutMetadata Metadata);

public sealed record ShortcutCategoryRule(
    DesktopCategory Category,
    int Priority,
    IReadOnlyList<string> ProtocolPrefixes,
    IReadOnlyList<string> TargetPathKeywords,
    IReadOnlyList<string> DisplayNameKeywords);

public sealed record ShortcutClassificationMatch(
    DesktopCategory Category,
    ShortcutMatchStage Stage,
    string? MatchedToken);

/// <summary>
/// Extensible multi-stage rule engine that classifies desktop shortcuts and executables
/// in strict priority order:
/// 1) URL protocol features (e.g. steam://, epic://, wegame://)
/// 2) Resolved target installation path / URL keywords
/// 3) Display name keywords
/// 4) Fallback to DesktopCategory.Applications ("常用软件")
/// </summary>
public sealed class ShortcutClassificationEngine
{
    public static ShortcutClassificationEngine Default { get; } = new(CreateDefaultRules());

    private readonly IReadOnlyList<ShortcutCategoryRule> _rules;

    public IReadOnlyList<ShortcutCategoryRule> Rules => _rules;

    public ShortcutClassificationEngine(IEnumerable<ShortcutCategoryRule>? rules = null)
    {
        _rules = (rules ?? CreateDefaultRules())
            .OrderBy(r => r.Priority)
            .ToArray();
    }

    /// <summary>
    /// Creates a new engine instance by combining existing rules with additional custom rules.
    /// Lower Priority values are evaluated first within each matching stage.
    /// </summary>
    public ShortcutClassificationEngine WithAdditionalRules(params ShortcutCategoryRule[] extraRules)
    {
        ArgumentNullException.ThrowIfNull(extraRules);
        return new ShortcutClassificationEngine(_rules.Concat(extraRules));
    }

    public DesktopCategory Classify(ShortcutClassificationContext context) =>
        Evaluate(context).Category;

    public ShortcutClassificationMatch Evaluate(ShortcutClassificationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var metadata = context.Metadata ?? ShortcutMetadata.Empty;

        // Stage 1: URL protocol features (highest accuracy & priority)
        var protocol = NormalizeProtocol(metadata.UrlProtocol)
            ?? NormalizeProtocol(WindowsShortcutMetadataResolver.ExtractUrlProtocol(metadata.TargetUrl));
        if (!string.IsNullOrEmpty(protocol))
        {
            foreach (var rule in _rules)
            {
                foreach (var prefix in rule.ProtocolPrefixes)
                {
                    if (string.IsNullOrWhiteSpace(prefix))
                        continue;

                    var normalizedPrefix = NormalizeProtocol(prefix);
                    if (!string.IsNullOrEmpty(normalizedPrefix) &&
                        protocol.Equals(normalizedPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return new ShortcutClassificationMatch(rule.Category, ShortcutMatchStage.Protocol, normalizedPrefix);
                    }
                }
            }
        }

        // Stage 2: Resolved target install path / working directory / target URL keywords
        var targetSurface = BuildNormalizedTargetSurface(metadata);
        if (!string.IsNullOrEmpty(targetSurface))
        {
            foreach (var rule in _rules)
            {
                var hit = FindFirstKeywordMatch(targetSurface, rule.TargetPathKeywords);
                if (hit is not null)
                    return new ShortcutClassificationMatch(rule.Category, ShortcutMatchStage.TargetPath, hit);
            }
        }

        // Stage 3: Display name keywords
        var displayName = context.DisplayName?.Trim();
        if (!string.IsNullOrEmpty(displayName))
        {
            foreach (var rule in _rules)
            {
                var hit = FindFirstKeywordMatch(displayName, rule.DisplayNameKeywords);
                if (hit is not null)
                    return new ShortcutClassificationMatch(rule.Category, ShortcutMatchStage.DisplayName, hit);
            }
        }

        // Stage 4: Fallback to generic common apps
        return new ShortcutClassificationMatch(DesktopCategory.Applications, ShortcutMatchStage.Fallback, null);
    }

    private static string? NormalizeProtocol(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim().ToLowerInvariant();
        return trimmed.EndsWith("://", StringComparison.Ordinal)
            ? trimmed
            : trimmed.TrimEnd(':', '/') + "://";
    }

    private static string BuildNormalizedTargetSurface(ShortcutMetadata metadata)
    {
        var parts = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(metadata.TargetPath))
            parts.Add(metadata.TargetPath.Replace('\\', '/'));
        if (!string.IsNullOrWhiteSpace(metadata.WorkingDirectory))
            parts.Add(metadata.WorkingDirectory.Replace('\\', '/'));
        if (!string.IsNullOrWhiteSpace(metadata.TargetUrl))
            parts.Add(metadata.TargetUrl.Replace('\\', '/'));
        if (!string.IsNullOrWhiteSpace(metadata.Arguments))
            parts.Add(metadata.Arguments.Replace('\\', '/'));

        return parts.Count == 0 ? string.Empty : string.Join(" | ", parts);
    }

    private static string? FindFirstKeywordMatch(string haystack, IReadOnlyList<string> keywords)
    {
        foreach (var keyword in keywords)
        {
            if (string.IsNullOrWhiteSpace(keyword))
                continue;

            if (IsKeywordMatch(haystack, keyword))
                return keyword;
        }

        return null;
    }

    /// <summary>
    /// Matches keywords case-insensitively. For short pure-ASCII alphanumeric tokens (length <= 5),
    /// enforces ASCII alphanumeric word boundaries so short tokens like "rog", "edge", "word", "git",
    /// "tim", "arc", "obs", "steam" never falsely match unrelated words like "Program", "Knowledge",
    /// "Password", "Logitech", "Runtime", "Search", "Jobs", or "Upstream".
    /// </summary>
    internal static bool IsKeywordMatch(string haystack, string keyword)
    {
        if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(keyword))
            return false;

        if (!RequiresAsciiWordBoundary(keyword))
            return haystack.Contains(keyword, StringComparison.OrdinalIgnoreCase);

        var startIndex = 0;
        while (startIndex <= haystack.Length - keyword.Length)
        {
            var idx = haystack.IndexOf(keyword, startIndex, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return false;

            var leftOk = idx == 0 || !char.IsAsciiLetterOrDigit(haystack[idx - 1]);
            var rightIndex = idx + keyword.Length;
            var rightOk = rightIndex >= haystack.Length || !char.IsAsciiLetterOrDigit(haystack[rightIndex]);

            if (leftOk && rightOk)
                return true;

            startIndex = idx + 1;
        }

        return false;
    }

    private static bool RequiresAsciiWordBoundary(string keyword)
    {
        if (keyword.Length > 5)
            return false;

        foreach (var ch in keyword)
        {
            if (!char.IsAsciiLetterOrDigit(ch))
                return false;
        }

        return true;
    }

    public static IReadOnlyList<ShortcutCategoryRule> CreateDefaultRules() =>
    [
        // 1. 游戏与娱乐
        new ShortcutCategoryRule(
            Category: DesktopCategory.GamesAndEntertainment,
            Priority: 10,
            ProtocolPrefixes:
            [
                "steam://",
                "epic://",
                "com.epicgames.launcher://",
                "wegame://",
                "uplay://",
                "ubisoftconnect://",
                "battlenet://",
                "blizzard://",
                "origin://",
                "origin2://",
                "ea://",
                "riotclient://",
                "xbox://",
                "ms-xbox://",
                "gog://",
                "goggalaxy://",
                "itch://",
                "rockstargames://",
                "hyp://",
                "hoyoverse://",
                "mihoyo://",
                "tgp://",
                "wargaming://",
                "roblox-player://",
                "minecraft://",
                "playnite://",
                "5eplay://",
                "perfectworldarena://"
            ],
            TargetPathKeywords:
            [
                "steamapps", "steamlibrary", "steamclient", "/steam/", "steam.exe", "steampowered.com",
                "epic games", "epicgames", "wegame", "wegameapps", "rail_apps", "qqgame",
                "ubisoft", "uplay", "battle.net", "blizzard", "riot games", "riot client",
                "valorant", "league of legends", "electronic arts", "/ea games/", "eadesktop", "origin games",
                "gog galaxy", "gog games", "xboxgames", "playnite", "rockstar games",
                "hoyoverse", "hoyoplay", "mihoyo", "genshin", "star rail", "zenless", "wuthering waves", "kuro games",
                "minecraft", "hmcl", "pcl2", "prism launcher", "curseforge", "modrinth", "roblox",
                "5eclient", "5eplay", "5earena", "5e对战", "pwclient", "perfectworldarena", "faceit", "b5csgo",
                "uu.163", "leigod", "biubiu", "xunyou", "qiyou", "kook", "kaiheila", "discord", "teamspeak",
                "overwolf", "wemod", "cheat engine", "nexusmods", "mumu", "bluestacks", "ldplayer", "noxplayer", "gameloop",
                "/games/", "/pcgames/", "/my games/",
                "counter-strike", "dota 2", "cyberpunk", "elden ring", "black myth", "pubg", "naraka", "delta force",
                "call of duty", "red dead", "forza", "monster hunter", "baldurs gate", "palworld", "stardew",
                "terraria", "overwatch", "world of warcraft", "hearthstone", "diablo", "crossfire", "honkai",
                "cloudmusic", "qqmusic", "kugou", "kuwo", "spotify", "bilibili", "iqiyi", "youku", "qqlive",
                "douyin", "douyu", "huya", "twitch", "potplayer", "vlc"
            ],
            DisplayNameKeywords:
            [
                "steam", "epic games", "epicgames", "wegame", "ubisoft", "uplay", "battle.net", "战网",
                "origin", "ea app", "riot", "拳头", "gog galaxy", "xbox", "playnite", "米哈游", "hoyoplay",
                "网易发烧游戏", "方块游戏", "杉果", "taptap", "qq游戏",
                "5e", "5e对战", "5e平台", "5eplay", "完美世界竞技", "完美对战", "faceit", "b5对战",
                "uu加速器", "雷神加速器", "奇游", "迅游", "biubiu", "加速器",
                "discord", "kook", "开黑啦", "oopz", "teamspeak", "yy语音", "wemod", "风灵月影",
                "雷电模拟器", "mumu模拟器", "bluestacks", "蓝叠", "夜神模拟器",
                "英雄联盟", "无畏契约", "valorant", "cs2", "csgo", "counter-strike", "反恐精英", "dota",
                "绝地求生", "pubg", "永劫无间", "三角洲行动", "原神", "星穹铁道", "崩坏", "绝区零", "鸣潮",
                "黑神话", "赛博朋克", "艾尔登法环", "荒野大镖客", "侠盗猎车", "gta", "我的世界", "minecraft",
                "魔兽世界", "炉石传说", "守望先锋", "暗黑破坏神", "穿越火线", "地下城与勇士", "dnf",
                "apex", "彩虹六号", "命运2", "怪物猎人", "博德之门", "幻兽帕鲁", "星露谷", "泰拉瑞亚",
                "使命召唤", "战地", "逃离塔科夫", "roblox",
                "网易云音乐", "qq音乐", "酷狗音乐", "酷我音乐", "汽水音乐", "spotify", "apple music",
                "哔哩哔哩", "bilibili", "腾讯视频", "爱奇艺", "优酷", "芒果tv", "抖音", "快手", "斗鱼", "虎牙", "twitch",
                "potplayer", "vlc"
            ]),

        // 2. 开发与工具
        new ShortcutCategoryRule(
            Category: DesktopCategory.DevAndTools,
            Priority: 20,
            ProtocolPrefixes:
            [
                "vscode://",
                "vscode-insiders://",
                "cursor://",
                "windsurf://",
                "trae://",
                "antigravity://",
                "jetbrains://",
                "github-desktop://",
                "x-github-client://",
                "sourcetree://",
                "gitkraken://",
                "docker://",
                "postman://",
                "insomnia://",
                "apifox://",
                "ssh://",
                "sftp://",
                "git://",
                "zed://"
            ],
            TargetPathKeywords:
            [
                "microsoft vs code", "vscode", "code.exe", "code - insiders", "visual studio", "devenv.exe",
                "jetbrains", "idea64", "pycharm", "webstorm", "rider64", "clion", "goland", "datagrip", "phpstorm", "rubymine",
                "android studio", "studio64", "cursor", "windsurf", "trae", "antigravity", "zed.exe",
                "sublime text", "sublime_text", "notepad++", "hbuilder", "dev-c++", "codeblocks", "eclipse", "netbeans",
                "neovim", "nvim", "gvim", "emacs", "fleet", "helix", "typora", "obsidian", "logseq",
                "windowsterminal", "wt.exe", "powershell", "pwsh.exe", "cmd.exe", "git-bash", "git-cmd", "/git/",
                "mintty", "cmder", "conemu", "tabby", "alacritty", "wezterm", "hyper.exe", "warp",
                "mobaxterm", "xshell", "xftp", "finalshell", "securecrt", "putty", "winscp", "termius", "electerm", "windterm", "wsl.exe",
                "github desktop", "githubdesktop", "sourcetree", "gitkraken", "tortoisegit", "tortoisesvn", "smartgit",
                "docker desktop", "docker.exe", "podman", "rancher", "orbstack", "vmware", "virtualbox", "vagrant",
                "kubectl", "k9s", "minikube",
                "navicat", "dbeaver", "heidisql", "tableplus", "pgadmin", "mysql workbench",
                "sql server management studio", "ssms.exe", "mongodb compass", "studio 3t", "another redis", "tinyrdm", "sqlite",
                "postman", "apifox", "apipost", "insomnia", "bruno", "hoppscotch",
                "fiddler", "charles", "wireshark", "mitmproxy", "proxyman", "burpsuite", "reqable",
                "switchhosts", "ngrok", "tailscale", "zerotier", "clash", "v2ray", "mihomo", "flclash", "sing-box",
                "anaconda", "miniconda", "jupyter", "python", "nodejs", "dotnet", "mingw", "msys64", "cygwin", "cmake",
                "unity hub", "unreal", "godot", "blender", "figma", "linqpad", "ilspy", "dnspy", "dotpeek",
                "everything", "utools", "powertoys", "autohotkey", "beyond compare", "winmerge", "filezilla",
                "github.com", "gitlab.com", "stackoverflow.com", "localhost"
            ],
            DisplayNameKeywords:
            [
                "visual studio", "vs code", "vscode", "cursor", "windsurf", "trae", "antigravity",
                "intellij", "idea", "pycharm", "webstorm", "rider", "clion", "goland", "datagrip", "phpstorm",
                "android studio", "jetbrains", "sublime", "notepad++", "hbuilder", "eclipse", "dev-c++", "codeblocks",
                "neovim", "vim", "emacs", "zed", "fleet", "typora", "obsidian",
                "terminal", "终端", "powershell", "cmd", "命令提示符", "命令行",
                "git", "github", "gitlab", "sourcetree", "gitkraken", "tortoisegit", "docker", "podman", "wsl", "ubuntu", "debian",
                "mobaxterm", "xshell", "xftp", "finalshell", "putty", "winscp", "termius", "tabby", "electerm", "windterm",
                "vmware", "virtualbox", "虚拟机",
                "navicat", "dbeaver", "heidisql", "tableplus", "pgadmin", "mysql", "postgresql", "mongodb", "redis", "ssms", "sqlite",
                "postman", "apifox", "apipost", "insomnia", "fiddler", "charles", "wireshark", "reqable", "burp",
                "anaconda", "jupyter", "python", "node.js", "unity", "unreal", "godot", "figma",
                "beyond compare", "filezilla", "switchhosts", "everything", "utools", "powertoys", "clash", "v2ray"
            ]),

        // 3. 外设与系统
        new ShortcutCategoryRule(
            Category: DesktopCategory.PeripheralsAndSystem,
            Priority: 30,
            ProtocolPrefixes:
            [
                "ms-settings://",
                "windowsdefender://",
                "nvidia://",
                "razer://",
                "logioptionsplus://",
                "icue://",
                "armourycrate://"
            ],
            TargetPathKeywords:
            [
                "nvidia", "geforce", "nvcontainer", "amd/cnext", "radeon", "adrenalin", "intel/graphics", "intel arc",
                "realtek", "dolby", "nahimic", "sound blaster", "msi afterburner", "rivatuner", "msi center", "dragon center",
                "armoury crate", "gigabyte", "aorus", "lenovo/vantage", "legionzone", "alienware", "hp/omen", "omen gaming", "acer/predator",
                "hwinfo", "hwmonitor", "cpu-z", "gpu-z", "aida64", "crystaldisk", "furmark", "3dmark", "cinebench",
                "throttlestop", "fancontrol", "openrgb", "signalrgb", "wallpaper_engine", "translucenttb", "lively",
                "flydigi", "飞智", "logitech", "lghub", "logioptions", "setpoint", "razer", "synapse", "corsair", "icue",
                "steelseries", "hyperx", "ngenuity", "roccat", "zowie", "wooting", "keychron", "nuphy", "akko",
                "darmoshark", "mchose", "rapoo", "dareu", "ikbc", "varmilo", "glorious", "finalmouse", "pulsar", "lamzu",
                "8bitdo", "betop", "北通", "gamesir", "盖世小鸡", "ds4windows", "rewasd", "elgato", "wacom", "huion", "xp-pen",
                "voicemeeter", "fxsound", "equalizerapo", "streamdeck",
                "control.exe", "taskmgr.exe", "regedit.exe", "mmc.exe", "msconfig.exe", "services.msc", "devmgmt.msc", "diskmgmt.msc", "compmgmt.msc",
                "eventvwr", "perfmon", "sysinternals", "process explorer", "procexp", "procmon", "autoruns",
                "dism++", "geek uninstaller", "hibits", "bcuninstaller", "revo uninstaller", "ccleaner", "bleachbit",
                "spacesniffer", "wiztree", "treesize", "rufus", "ventoy", "balenaetcher", "diskgenius", "aomei", "macrium", "acronis",
                "huorong", "火绒", "360safe", "360sd", "duba", "qqpcmgr", "kaspersky", "malwarebytes", "bitdefender",
                "ludashi", "鲁大师", "图吧工具箱", "todesk", "sunlogin", "oray", "向日葵", "anydesk", "teamviewer",
                "parsec", "moonlight", "sunshine", "rustdesk",
                "snipaste", "pixpin", "sharex", "greenshot", "flameshot", "bandicam", "obs-studio", "obs64", "obs32",
                "7-zip", "winrar", "bandizip", "peazip", "nanazip",
                "internet download manager", "idman.exe", "motrix", "qbittorrent", "bitcomet",
                "listary", "quicklook", "copyq", "ditto"
            ],
            DisplayNameKeywords:
            [
                "nvidia", "geforce", "amd", "radeon", "intel", "显卡", "驱动", "声卡", "realtek", "dolby", "杜比",
                "afterburner", "小飞机", "msi center", "armoury crate", "奥创", "拯救者", "legion", "vantage", "联想电脑管家",
                "omen", "惠普游戏控制", "alienware", "外星人", "rog", "aorus", "技嘉", "微星", "华硕",
                "hwinfo", "cpu-z", "gpu-z", "aida64", "crystaldisk", "图吧工具箱", "鲁大师", "furmark", "3dmark",
                "openrgb", "signalrgb", "神光同步",
                "飞智", "flydigi", "罗技", "logitech", "g hub", "lghub", "logi options", "雷蛇", "razer", "雷云",
                "海盗船", "corsair", "icue", "赛睿", "steelseries", "极度未知", "hyperx", "wooting",
                "vgn", "vxe", "atk", "黑爵", "达尔优", "雷柏", "迈从", "北通", "八位堂", "8bitdo", "盖世小鸡",
                "手柄", "键鼠", "外设", "数位板", "wacom", "elgato", "voicemeeter", "fxsound", "ds4windows",
                "控制面板", "control panel", "任务管理器", "注册表", "设备管理器", "磁盘管理", "系统设置", "系统信息", "系统工具",
                "dism++", "geek", "卸载", "清理", "火绒", "安全卫士", "电脑管家", "360安全", "360杀毒", "360驱动", "360压缩", "卡巴斯基",
                "diskgenius", "分区助手", "rufus", "ventoy", "wiztree", "spacesniffer", "treesize", "process explorer", "autoruns", "sysinternals",
                "向日葵", "todesk", "anydesk", "teamviewer", "parsec", "moonlight", "rustdesk", "远程",
                "snipaste", "pixpin", "sharex", "截图", "obs", "obs studio", "bandizip", "winrar", "7-zip", "压缩",
                "motrix", "idm", "qbittorrent", "下载器", "wallpaper engine", "小红车"
            ]),

        // 4. 办公与网盘
        new ShortcutCategoryRule(
            Category: DesktopCategory.OfficeAndCloud,
            Priority: 40,
            ProtocolPrefixes:
            [
                "weixin://",
                "wechat://",
                "tencent://",
                "tim://",
                "feishu://",
                "lark://",
                "dingtalk://",
                "wxwork://",
                "msteams://",
                "slack://",
                "zoommtg://",
                "wemeet://",
                "baiduyunguanjia://",
                "baidunetdisk://",
                "aliyundrive://",
                "quarkdrive://",
                "onedrive://",
                "ms-word://",
                "ms-excel://",
                "ms-powerpoint://",
                "ms-outlook://",
                "onenote://",
                "notion://",
                "mailto://"
            ],
            TargetPathKeywords:
            [
                "baidunetdisk", "baiduyun", "pan.baidu.com", "aliyundrive", "alipan", "quarkclouddrive",
                "onedrive", "googledrive", "google/drive", "dropbox", "icloud", "jianguoyun", "nutstore", "坚果云",
                "ucdrive", "weiyun", "微云", "cloud189", "pikpak", "synology", "synologydrive", "ugreen", "绿联", "fnos", "飞牛",
                "nextcloud", "owncloud", "syncthing", "alist", "syncspace", "同步空间", "联想同步", "华为云盘", "小米云",
                "microsoft office", "winword.exe", "excel.exe", "powerpnt.exe", "outlook.exe", "onenote.exe", "visio.exe", "msaccess.exe",
                "wps office", "kingsoft", "ksolaunch", "wps.exe", "libreoffice", "onlyoffice",
                "foxit", "acrobat", "sumatrapdf", "pdfgear", "xmind", "mindmaster", "mindmanager",
                "notion", "wolai", "flowus", "yuque", "语雀", "yinxiang", "evernote", "youdaonote", "有道云笔记", "wiznote",
                "ticktick", "滴答清单", "todoist", "anki", "zotero", "cajviewer", "endnote", "calibre", "draw.io", "diagrams.net",
                "docs.qq.com", "docs.google.com", "feishu.cn",
                "tencent/wechat", "wechat.exe", "weixin.exe", "tencent/qq", "qq.exe", "qqnt", "tencent/tim", "tim.exe",
                "wxwork", "wecom", "feishu", "lark", "dingtalk", "dingding", "wemeet", "tencent meeting",
                "zoom.exe", "zoom/bin", "teams.exe", "ms-teams", "slack", "telegram", "whatsapp", "line.exe", "skype",
                "foxmail", "thunderbird", "mailspring", "netease/mailmaster", "网易邮箱",
                "google/chrome", "chrome.exe", "microsoft/edge", "msedge.exe", "mozilla firefox", "firefox.exe",
                "brave", "opera", "vivaldi", "arc.exe", "centbrowser", "360chrome", "360se", "qqbrowser",
                "sogouexplorer", "2345explorer", "ucbrowser", "quark.exe", "tor browser", "zen browser", "floorp", "waterfox"
            ],
            DisplayNameKeywords:
            [
                "百度网盘", "百度云", "阿里云盘", "夸克网盘", "迅雷云盘", "微云", "天翼云盘", "移动云盘", "123云盘", "115网盘",
                "坚果云", "onedrive", "google drive", "dropbox", "icloud", "同步空间", "网盘", "云盘",
                "群晖", "synology", "绿联云", "极空间", "飞牛", "pikpak", "mega", "nextcloud",
                "wps", "word", "excel", "powerpoint", "outlook", "onenote", "office", "visio", "libreoffice", "onlyoffice",
                "福昕", "foxit", "acrobat", "pdf", "xmind", "幕布", "思维导图", "mindmaster",
                "notion", "语雀", "有道云笔记", "印象笔记", "evernote", "滴答清单", "ticktick",
                "zotero", "caj", "知网", "腾讯文档", "金山文档", "石墨文档", "有道翻译", "deepl",
                "微信", "wechat", "企业微信", "wecom", "qq", "qqnt", "tim", "飞书", "feishu", "lark",
                "钉钉", "dingtalk", "腾讯会议", "wemeet", "zoom", "teams", "slack", "telegram", "电报", "whatsapp",
                "foxmail", "网易邮箱", "thunderbird", "邮箱",
                "chrome", "google chrome", "谷歌浏览器", "edge", "microsoft edge", "firefox", "火狐",
                "brave", "opera", "vivaldi", "arc", "百分浏览器", "夸克", "360浏览器", "360极速", "qq浏览器", "搜狗浏览器",
                "浏览器", "browser"
            ])
    ];
}
