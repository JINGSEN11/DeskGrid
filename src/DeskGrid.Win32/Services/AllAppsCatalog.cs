using System.Globalization;
using System.IO;
using System.Text;
using DeskGrid.Core.Services;

namespace DeskGrid.Win32.Services;

/// <summary>
/// One top-level entry of the Start panel's "All apps" catalog: either a standalone app
/// (<see cref="TargetPath"/> set, <see cref="Children"/> empty) or an expandable folder group.
/// </summary>
public sealed record AllAppsItem(string DisplayName, string? TargetPath, IReadOnlyList<InstalledAppEntry> Children)
{
    public bool IsFolder => Children.Count > 0;
}

/// <summary>One alphabetic section of the "All apps" list ("A".."Z", and "#" for digits/symbols last).</summary>
public sealed record AllAppsGroup(string Letter, IReadOnlyList<AllAppsItem> Items);

/// <summary>
/// Builds the Start panel's read-only "All apps" catalog. The Start Menu \Programs folders are
/// scanned as-is so shortcuts stay grouped the way Windows groups them (one folder per installed
/// application, including its uninstaller / help shortcuts); packaged (UWP) apps that have no
/// Start Menu folder are appended as standalone entries.
/// Purely read-only and side-effect free; never touches the user's Start menu config.
/// </summary>
public static class AllAppsCatalog
{
    private static readonly string[] LaunchableExtensions = [".lnk", ".url", ".appref-ms"];

    private static readonly string[] UninstallKeywords = ["卸载", "uninstall", "反安装"];

    private static readonly string[] HelpKeywords = ["帮助", "help", "readme", "说明", "文档", "许可", "license"];

    /// <summary>Section that collects names starting with digits, symbols or unclassifiable characters.</summary>
    public const string SymbolGroupLetter = "#";

    /// <summary>Maximum subdirectory nesting depth scanned beneath a Start Menu app folder.</summary>
    public const int MaxDirectoryDepth = 8;

    private const int GbkCodePage = 936;

    // Start code (signed GB2312 code, see GetPinyinInitial) of each pinyin initial group.
    // Chinese pinyin has no I / U / V initials; Latin apps that start with those letters still
    // get their own A–Z section because GetGroupLetter handles ASCII directly.
    private static readonly int[] PinyinGroupStartCodes =
    [
        -20319, -20283, -19775, -19218, -18710, -18526, -18239, -17922, -17417, -16474,
        -16212, -15640, -15165, -14922, -14914, -14630, -14149, -14090, -13318, -12838,
        -12556, -11847, -11055
    ];

    private const string PinyinInitials = "ABCDEFGHJKLMNOPQRSTWXYZ";

    // First pinyin character of each initial group — used only as a collation anchor for Hanzi
    // outside GB2312 level-1, where zh-CN collation still orders by pinyin.
    private const string PinyinAnchors = "阿八擦搭蛾发噶哈击咔拉妈拿哦啪七然撒他挖昔压匝";

    private static readonly StringComparer PinyinAnchorComparer =
        StringComparer.Create(CultureInfo.GetCultureInfo("zh-CN"), ignoreCase: true);

    private static readonly Lazy<Encoding?> GbkEncoding = new(() =>
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(GbkCodePage);
        }
        catch
        {
            return null;
        }
    }, LazyThreadSafetyMode.PublicationOnly);

    private sealed class FolderBucket
    {
        public List<InstalledAppEntry> Entries { get; } = [];
        public HashSet<string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<AllAppsItem> Enumerate()
    {
        var scanned = ScanDirectories(GetStartMenuProgramsRoots());
        var packaged = EnumeratePackagedApps();
        return MergeFlatApps(scanned, packaged);
    }

    public static IReadOnlyList<string> GetStartMenuProgramsRoots()
    {
        var roots = new List<string>(2);
        foreach (var special in new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu })
        {
            var path = Environment.GetFolderPath(special);
            if (string.IsNullOrWhiteSpace(path))
                continue;

            var programs = Path.Combine(path, "Programs");
            if (Directory.Exists(programs))
                roots.Add(programs);
        }
        return roots;
    }

    /// <summary>
    /// Scans the given Start Menu "Programs" roots into top-level items. Exposed for tests.
    /// </summary>
    public static IReadOnlyList<AllAppsItem> ScanDirectories(IEnumerable<string> roots)
    {
        var folders = new Dictionary<string, FolderBucket>(StringComparer.OrdinalIgnoreCase);
        var loose = new List<InstalledAppEntry>();
        var looseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            foreach (var dir in SafeEnumerateDirectories(root))
            {
                var folderName = Path.GetFileName(dir).Trim();
                if (folderName.Length == 0 || IsHiddenOrSystem(dir))
                    continue;

                var entries = CollectLaunchableEntries(dir);
                if (entries.Count == 0)
                    continue;

                if (!folders.TryGetValue(folderName, out var bucket))
                {
                    bucket = new FolderBucket();
                    folders[folderName] = bucket;
                }

                foreach (var entry in entries)
                {
                    if (bucket.Names.Add(entry.DisplayName))
                        bucket.Entries.Add(entry);
                }
            }

            foreach (var file in SafeEnumerateFiles(root))
            {
                if (!IsLaunchableFile(file) || IsHiddenOrSystem(file))
                    continue;

                var name = Path.GetFileNameWithoutExtension(file).Trim();
                if (name.Length == 0 || !looseNames.Add(name))
                    continue;

                loose.Add(new InstalledAppEntry(name, file));
            }
        }

        var multiEntryFolderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (folderName, bucket) in folders)
        {
            if (bucket.Entries.Count > 1)
                multiEntryFolderNames.Add(folderName);
        }

        var promotedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<AllAppsItem>(folders.Count + loose.Count);
        foreach (var (folderName, bucket) in folders)
        {
            SortFolderEntries(bucket.Entries, folderName);
            if (bucket.Entries.Count == 1)
            {
                // A folder with a single shortcut is just that app; skip the wrapper.
                var only = bucket.Entries[0];
                if (!multiEntryFolderNames.Contains(only.DisplayName) && promotedNames.Add(only.DisplayName))
                    items.Add(new AllAppsItem(only.DisplayName, only.TargetPath, []));
            }
            else
            {
                items.Add(new AllAppsItem(folderName, null, bucket.Entries));
            }
        }

        foreach (var entry in loose)
        {
            // Some installers create both a folder and a loose shortcut with the same app name;
            // a multi-entry folder or promoted single-shortcut folder already covers the app.
            if (multiEntryFolderNames.Contains(entry.DisplayName) || promotedNames.Contains(entry.DisplayName))
                continue;
            items.Add(new AllAppsItem(entry.DisplayName, entry.TargetPath, []));
        }

        SortItems(items);
        return items;
    }

    /// <summary>
    /// Appends flat entries (packaged/UWP apps) that are not already reachable through a
    /// Start Menu folder, skipping names that already exist at the top level or inside a folder.
    /// </summary>
    public static IReadOnlyList<AllAppsItem> MergeFlatApps(
        IReadOnlyList<AllAppsItem> items,
        IReadOnlyList<InstalledAppEntry> flatEntries)
    {
        if (flatEntries.Count == 0)
            return items;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            names.Add(item.DisplayName);
            foreach (var child in item.Children)
                names.Add(child.DisplayName);
        }

        var merged = new List<AllAppsItem>(items);
        var added = false;
        foreach (var entry in flatEntries)
        {
            var name = (entry.DisplayName ?? string.Empty).Trim();
            if (name.Length == 0 || string.IsNullOrWhiteSpace(entry.TargetPath))
                continue;
            if (!names.Add(name))
                continue;

            merged.Add(new AllAppsItem(name, entry.TargetPath, []));
            added = true;
        }

        if (!added)
            return items;

        SortItems(merged);
        return merged;
    }

    /// <summary>
    /// Groups catalog items into Windows-style alphabetic sections: A–Z (Chinese names are filed
    /// under their pinyin initial and sorted together with Latin names) and a final "#" section
    /// for names that start with a digit or symbol.
    /// </summary>
    public static IReadOnlyList<AllAppsGroup> GroupItems(IReadOnlyList<AllAppsItem> items)
    {
        var buckets = new Dictionary<string, List<AllAppsItem>>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var letter = GetGroupLetter(item.DisplayName);
            if (!buckets.TryGetValue(letter, out var list))
            {
                list = [];
                buckets[letter] = list;
            }
            list.Add(item);
        }

        var comparer = StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true);
        var letters = buckets.Keys
            .OrderBy(GroupSortRank)
            .ThenBy(letter => letter, StringComparer.Ordinal)
            .ToArray();

        var groups = new List<AllAppsGroup>(letters.Length);
        foreach (var letter in letters)
        {
            var list = buckets[letter];
            list.Sort((a, b) => comparer.Compare(a.DisplayName, b.DisplayName));
            groups.Add(new AllAppsGroup(letter, list));
        }
        return groups;
    }

    /// <summary>
    /// Returns the section letter ("A".."Z") for a display name, or "#" when it starts with a
    /// digit, symbol, or a character outside GB2312 level-1 (rare Hanzi).
    /// </summary>
    public static string GetGroupLetter(string? displayName)
    {
        var name = (displayName ?? string.Empty).Trim();
        if (name.Length == 0)
            return SymbolGroupLetter;

        var ch = name[0];
        if (ch is >= 'a' and <= 'z')
            return char.ToUpperInvariant(ch).ToString();
        if (ch is >= 'A' and <= 'Z')
            return ch.ToString();
        if (ch is >= '\u4E00' and <= '\u9FFF')
        {
            var initial = GetPinyinInitial(ch);
            if (initial != '\0')
                return initial.ToString();
        }
        return SymbolGroupLetter;
    }

    private static int GroupSortRank(string letter) =>
        letter.Length == 1 && letter[0] is >= 'A' and <= 'Z'
            ? letter[0] - 'A'
            : 26;

    /// <summary>
    /// Maps a Hanzi to its pinyin initial using the GB2312 level-1 table (3755 chars ordered by
    /// pinyin). Level-2 / non-GBK2312 Hanzi fall back to their position against pinyin anchors
    /// under zh-CN collation; truly unclassifiable characters return '\0' (filed under "#").
    /// </summary>
    private static char GetPinyinInitial(char ch)
    {
        var gbk = GbkEncoding.Value;
        if (gbk is not null)
        {
            byte[] bytes;
            try
            {
                bytes = gbk.GetBytes(ch.ToString());
            }
            catch
            {
                bytes = [];
            }

            if (bytes.Length == 2)
            {
                var code = (bytes[0] << 8) | bytes[1];
                if (code >= 0xB0A1 && code <= 0xD7F9)
                {
                    var signedCode = code - 65536;
                    var index = 0;
                    for (var i = 0; i < PinyinGroupStartCodes.Length; i++)
                    {
                        if (signedCode >= PinyinGroupStartCodes[i])
                            index = i;
                        else
                            break;
                    }
                    return PinyinInitials[index];
                }
            }
        }

        return GuessPinyinInitialByCollation(ch);
    }

    private static char GuessPinyinInitialByCollation(char ch)
    {
        var text = ch.ToString();
        if (PinyinAnchorComparer.Compare(text, PinyinAnchors[0].ToString()) < 0)
            return '\0';

        var letter = PinyinInitials[0];
        for (var i = 1; i < PinyinAnchors.Length; i++)
        {
            if (PinyinAnchorComparer.Compare(text, PinyinAnchors[i].ToString()) >= 0)
                letter = PinyinInitials[i];
            else
                break;
        }
        return letter;
    }

    private static IReadOnlyList<InstalledAppEntry> EnumeratePackagedApps()
    {
        IReadOnlyList<InstalledAppEntry> all;
        try
        {
            all = InstalledAppCatalog.Enumerate(includeHidden: true);
        }
        catch
        {
            return [];
        }

        var result = new List<InstalledAppEntry>();
        foreach (var entry in all)
        {
            if (!UwpAppIdentity.IsAppsFolderPath(entry.TargetPath))
                continue;
            if (!UwpAppIdentity.TryExtractAumidFromAppsFolderPath(entry.TargetPath, out var aumid))
                continue;
            // Only packaged apps (family!appId); Win32 entries already surface as Start Menu shortcuts.
            if (aumid.IndexOf('!') < 0)
                continue;
            if (aumid.StartsWith("Microsoft.AutoGenerated.", StringComparison.OrdinalIgnoreCase))
                continue;
            if (InstalledAppFilter.IsHidden(entry))
                continue;

            result.Add(entry);
        }
        return result;
    }

    private static List<InstalledAppEntry> CollectLaunchableEntries(string dir)
    {
        var results = new List<InstalledAppEntry>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectLaunchableEntriesCore(dir, results, seenNames, depth: 0);
        return results;
    }

    private static void CollectLaunchableEntriesCore(
        string dir,
        List<InstalledAppEntry> results,
        HashSet<string> seenNames,
        int depth)
    {
        foreach (var file in SafeEnumerateFiles(dir))
        {
            if (!IsLaunchableFile(file) || IsHiddenOrSystem(file))
                continue;

            var name = Path.GetFileNameWithoutExtension(file).Trim();
            if (name.Length == 0 || !seenNames.Add(name))
                continue;

            results.Add(new InstalledAppEntry(name, file));
        }

        if (depth >= MaxDirectoryDepth)
            return;

        foreach (var subDir in SafeEnumerateDirectories(dir))
        {
            if (ShouldSkipSubDirectory(subDir))
                continue;
            CollectLaunchableEntriesCore(subDir, results, seenNames, depth + 1);
        }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string dir)
    {
        try { return Directory.EnumerateFiles(dir).ToArray(); }
        catch { return []; }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string dir)
    {
        try { return Directory.EnumerateDirectories(dir).ToArray(); }
        catch { return []; }
    }

    private static bool IsLaunchableFile(string path)
    {
        var ext = Path.GetExtension(path);
        foreach (var candidate in LaunchableExtensions)
        {
            if (ext.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsHiddenOrSystem(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool ShouldSkipSubDirectory(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static void SortFolderEntries(List<InstalledAppEntry> entries, string folderName)
    {
        var comparer = StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true);
        entries.Sort((a, b) =>
        {
            var rank = RankFolderEntry(a.DisplayName, folderName).CompareTo(RankFolderEntry(b.DisplayName, folderName));
            return rank != 0 ? rank : comparer.Compare(a.DisplayName, b.DisplayName);
        });
    }

    /// <summary>
    /// Orders shortcuts inside an app folder: the app itself first, then regular shortcuts,
    /// help/docs, and uninstallers last.
    /// </summary>
    private static int RankFolderEntry(string name, string folderName)
    {
        if (string.Equals(name, folderName, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (ContainsAny(name, UninstallKeywords))
            return 3;
        if (ContainsAny(name, HelpKeywords))
            return 2;
        return 1;
    }

    private static bool ContainsAny(string text, string[] keywords)
    {
        foreach (var keyword in keywords)
        {
            if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void SortItems(List<AllAppsItem> items)
    {
        var comparer = StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true);
        items.Sort((a, b) => comparer.Compare(a.DisplayName, b.DisplayName));
    }
}
