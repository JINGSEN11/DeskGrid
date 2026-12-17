using System.IO;
using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public enum TrayItemZone
{
    Pinned = 0,
    Overflow = 1,
    Inferred = 2
}

public enum TrayMatchSource
{
    None = 0,
    ExactTooltip = 1,
    SubstringTooltip = 2,
    ExecutableName = 3,
    ProcessMetadata = 4,
    BuiltInSystemRule = 5,
    ColdStartInferred = 6,
    DynamicStatusRule = 7
}

public sealed record NotifyIconSettingRecord(
    string SubKeyName,
    string RawExecutablePath,
    string ResolvedExecutablePath,
    string InitialTooltip,
    string Publisher,
    int? IsPromoted,
    bool HasIconSnapshot,
    string? ProductName = null,
    string? FileDescription = null);

public sealed record RunningProcessSnapshot(
    int ProcessId,
    string ProcessName,
    string ExecutablePath,
    string? ProductName = null,
    string? FileDescription = null);

public sealed record RawTrayItemDescriptor(
    string RuntimeKey,
    string RawTooltip,
    string DisplayTitle,
    TrayItemZone Zone,
    int OrderIndex);

public sealed record MatchedTrayItemMetadata(
    NotifyIconSettingRecord? Setting,
    string? ResolvedExecutablePath,
    int? MatchedProcessId,
    string? MatchedProcessName,
    TrayMatchSource MatchSource,
    string? BuiltInGlyph = null);

/// <summary>
/// Expands Windows KnownFolder GUID prefixes (<c>{GUID}\SubPath</c>) stored inside
/// <c>HKCU\Control Panel\NotifyIconSettings\*\ExecutablePath</c>.
/// </summary>
public static class KnownFolderPathExpander
{
    public static string Expand(string? rawPath, Func<Guid, string?> resolveKnownFolder)
    {
        ArgumentNullException.ThrowIfNull(resolveKnownFolder);

        if (string.IsNullOrWhiteSpace(rawPath))
            return string.Empty;

        var trimmed = rawPath.Trim();
        if (trimmed[0] != '{')
            return trimmed;

        var closeBrace = trimmed.IndexOf('}');
        if (closeBrace <= 1)
            return trimmed;

        var guidText = trimmed[..(closeBrace + 1)];
        if (!Guid.TryParse(guidText, out var folderId))
            return trimmed;

        var resolvedFolder = resolveKnownFolder(folderId);
        if (string.IsNullOrWhiteSpace(resolvedFolder))
            return trimmed;

        var remainder = trimmed[(closeBrace + 1)..].TrimStart('\\', '/');
        if (string.IsNullOrEmpty(remainder))
            return resolvedFolder;

        return Path.Combine(resolvedFolder, remainder);
    }
}

/// <summary>
/// Pure multi-stage matcher correlating live UIA <c>NotifyItemIcon</c> entries against
/// <c>HKCU\Control Panel\NotifyIconSettings</c>, running process version metadata, and
/// built-in Windows shell tray entries, plus cold-start fallback inference.
/// </summary>
public static class SystemTrayCatalogMatcher
{
    private sealed record DynamicStatusFallbackRule(
        string[] ExactStatusPhrases,
        string[] ContainsKeywords,
        string[] ProcessStemCandidates);

    private static readonly (string[] Keywords, string Glyph, string? ProcessHint)[] BuiltInSystemRules =
    [
        (["bluetooth devices", "蓝牙设备", "藍牙裝置"], "\uE702", null),
        (["windows security", "windows 安全", "windows 安全性"], "\uE83D", "SecurityHealthSystray"),
        (["safely remove hardware", "安全删除硬件", "安全地移除硬體"], "\uE88E", null),
        (["touch keyboard", "触摸键盘"], "\uE765", null),
        (["onedrive"], "\uE753", "OneDrive")
    ];

    // Extensible last-resort rules for apps whose live tray tooltip turns into pure status text.
    // Every rule MUST pass an existence check against NotifyIconSettings or runningProcesses so
    // generic status phrases never falsely match unrelated apps when the target app is absent.
    private static readonly DynamicStatusFallbackRule[] DynamicStatusFallbackRules =
    [
        new(
            ExactStatusPhrases:
            [
                "同步成功",
                "正在同步",
                "同步暂停",
                "已暂停同步",
                "未登录",
                "正在上传",
                "正在下载"
            ],
            ContainsKeywords:
            [
                "百度网盘",
                "BaiduNetdisk"
            ],
            // Prefer BaiduNetdisk.exe first (main executable with rich embedded icon set),
            // falling back to BaiduNetdiskUnite.exe (Electron tray host with colorful icon & IconSnapshot).
            ProcessStemCandidates:
            [
                "BaiduNetdisk",
                "BaiduNetdiskUnite"
            ])
    ];

    private static readonly HashSet<string> ColdStartExcludedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer",
        "svchost",
        "runtimebroker",
        "sihost",
        "shellexperiencehost",
        "startmenuexperiencehost",
        "searchhost",
        "searchapp",
        "taskhostw",
        "ctfmon",
        "dllhost",
        "conhost",
        "officeclicktorun",
        "java",
        "javaw",
        "msedge",
        "chrome",
        "firefox",
        "tabby"
    };

    public static string CleanTooltipTitle(string? rawTooltip)
    {
        if (string.IsNullOrWhiteSpace(rawTooltip))
            return string.Empty;

        var lines = rawTooltip.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var cleaned = StripLeadingNoise(line.Trim());
            if (!string.IsNullOrWhiteSpace(cleaned))
                return cleaned;
        }

        return rawTooltip.Trim();
    }

    public static MatchedTrayItemMetadata MatchTrayItem(
        RawTrayItemDescriptor raw,
        IReadOnlyList<NotifyIconSettingRecord> settings,
        IReadOnlyList<RunningProcessSnapshot> runningProcesses)
    {
        ArgumentNullException.ThrowIfNull(raw);
        settings ??= [];
        runningProcesses ??= [];

        var fullClean = (raw.RawTooltip ?? string.Empty).Trim();
        var firstLine = CleanTooltipTitle(raw.RawTooltip);

        var runningByPath = new Dictionary<string, RunningProcessSnapshot>(StringComparer.OrdinalIgnoreCase);
        var runningByName = new Dictionary<string, RunningProcessSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in runningProcesses)
        {
            if (!string.IsNullOrWhiteSpace(proc.ExecutablePath) && !runningByPath.ContainsKey(proc.ExecutablePath))
                runningByPath[proc.ExecutablePath] = proc;

            var normalizedName = NormalizeProcessName(proc.ProcessName);
            if (!string.IsNullOrEmpty(normalizedName) && !runningByName.ContainsKey(normalizedName))
                runningByName[normalizedName] = proc;
        }

        // Priority 1: Exact InitialTooltip match
        NotifyIconSettingRecord? exactBest = null;
        var exactScore = int.MinValue;
        foreach (var setting in settings)
        {
            var tip = (setting.InitialTooltip ?? string.Empty).Trim();
            if (tip.Length == 0)
                continue;

            if (tip.Equals(fullClean, StringComparison.OrdinalIgnoreCase) ||
                tip.Equals(firstLine, StringComparison.OrdinalIgnoreCase))
            {
                var score = ScoreSettingCandidate(setting, runningByPath, runningByName);
                if (exactBest is null || score > exactScore)
                {
                    exactBest = setting;
                    exactScore = score;
                }
            }
        }

        if (exactBest is not null)
            return BuildResultFromSetting(exactBest, TrayMatchSource.ExactTooltip, runningByPath, runningByName);

        // Priority 2: Substring InitialTooltip match (handles dynamic tooltips like "Steam - 正在同步" or "网易云音乐 歌曲名")
        NotifyIconSettingRecord? substrBest = null;
        var substrScore = int.MinValue;
        foreach (var setting in settings)
        {
            var tip = (setting.InitialTooltip ?? string.Empty).Trim();
            if (tip.Length < 2 || IsCorruptedTooltip(tip))
                continue;

            var matched = firstLine.Contains(tip, StringComparison.OrdinalIgnoreCase) ||
                          (firstLine.Length >= 2 && tip.Contains(firstLine, StringComparison.OrdinalIgnoreCase));
            if (!matched)
                continue;

            var score = ScoreSettingCandidate(setting, runningByPath, runningByName) + Math.Min(tip.Length, 40);
            if (substrBest is null || score > substrScore)
            {
                substrBest = setting;
                substrScore = score;
            }
        }

        if (substrBest is not null)
            return BuildResultFromSetting(substrBest, TrayMatchSource.SubstringTooltip, runningByPath, runningByName);

        // Priority 3: Executable filename match (e.g. QQ.exe -> "QQ: ...", Weixin.exe -> "Weixin", FlClash.exe -> "... FlClash")
        NotifyIconSettingRecord? exeBest = null;
        var exeScore = int.MinValue;
        foreach (var setting in settings)
        {
            var exeName = ExtractExeStem(setting.ResolvedExecutablePath);
            if (exeName.Length < 2)
                continue;

            if (MatchesTokenOrSubstring(firstLine, exeName) || MatchesTokenOrSubstring(fullClean, exeName))
            {
                var score = ScoreSettingCandidate(setting, runningByPath, runningByName) + Math.Min(exeName.Length, 32);
                if (exeBest is null || score > exeScore)
                {
                    exeBest = setting;
                    exeScore = score;
                }
            }
        }

        if (exeBest is not null)
            return BuildResultFromSetting(exeBest, TrayMatchSource.ExecutableName, runningByPath, runningByName);

        // Priority 4: Process & FileVersionInfo metadata (ProductName / FileDescription / Publisher)
        NotifyIconSettingRecord? metaBest = null;
        var metaScore = int.MinValue;
        foreach (var setting in settings)
        {
            var proc = FindMatchingRunningProcess(setting.ResolvedExecutablePath, runningByPath, runningByName);
            var matchStrength = EvaluateMetadataMatchStrength(
                firstLine,
                fullClean,
                setting.ProductName ?? proc?.ProductName,
                setting.FileDescription ?? proc?.FileDescription,
                setting.Publisher);

            if (matchStrength <= 0)
                continue;

            var score = ScoreSettingCandidate(setting, runningByPath, runningByName) + matchStrength;
            if (metaBest is null || score > metaScore)
            {
                metaBest = setting;
                metaScore = score;
            }
        }

        if (metaBest is not null)
            return BuildResultFromSetting(metaBest, TrayMatchSource.ProcessMetadata, runningByPath, runningByName);

        // Also check running processes directly when no NotifyIconSettings entry matched
        RunningProcessSnapshot? directProcBest = null;
        var directProcScore = int.MinValue;
        foreach (var proc in runningProcesses)
        {
            var stem = NormalizeProcessName(proc.ProcessName);
            var score = 0;
            if (stem.Length >= 2 && MatchesTokenOrSubstring(firstLine, stem))
                score = 60 + Math.Min(stem.Length, 24);
            else
                score = EvaluateMetadataMatchStrength(firstLine, fullClean, proc.ProductName, proc.FileDescription, null);

            if (score > 0 && (directProcBest is null || score > directProcScore))
            {
                directProcBest = proc;
                directProcScore = score;
            }
        }

        if (directProcBest is not null)
        {
            return new MatchedTrayItemMetadata(
                Setting: null,
                ResolvedExecutablePath: string.IsNullOrWhiteSpace(directProcBest.ExecutablePath) ? null : directProcBest.ExecutablePath,
                MatchedProcessId: directProcBest.ProcessId,
                MatchedProcessName: directProcBest.ProcessName,
                MatchSource: TrayMatchSource.ProcessMetadata);
        }

        // Priority 5: Built-in Windows shell tray items (e.g. Bluetooth Devices, Windows Security, Safely Remove Hardware)
        foreach (var (keywords, glyph, processHint) in BuiltInSystemRules)
        {
            foreach (var kw in keywords)
            {
                if (firstLine.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    fullClean.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    RunningProcessSnapshot? hintedProc = null;
                    if (!string.IsNullOrEmpty(processHint))
                        runningByName.TryGetValue(processHint, out hintedProc);

                    return new MatchedTrayItemMetadata(
                        Setting: null,
                        ResolvedExecutablePath: hintedProc?.ExecutablePath,
                        MatchedProcessId: hintedProc?.ProcessId,
                        MatchedProcessName: hintedProc?.ProcessName,
                        MatchSource: TrayMatchSource.BuiltInSystemRule,
                        BuiltInGlyph: glyph);
                }
            }
        }

        // Priority 6: Dynamic pure-status tooltip fallback with mandatory NotifyIconSettings / running-process
        // existence verification (e.g. BaiduNetdisk turning its live tooltip into " 同步成功").
        var dynamicMatch = TryMatchDynamicStatusFallback(
            fullClean,
            firstLine,
            settings,
            runningByPath,
            runningByName);
        if (dynamicMatch is not null)
            return dynamicMatch;

        return new MatchedTrayItemMetadata(
            Setting: null,
            ResolvedExecutablePath: null,
            MatchedProcessId: null,
            MatchedProcessName: null,
            MatchSource: TrayMatchSource.None);
    }

    private static MatchedTrayItemMetadata? TryMatchDynamicStatusFallback(
        string fullClean,
        string firstLine,
        IReadOnlyList<NotifyIconSettingRecord> settings,
        Dictionary<string, RunningProcessSnapshot> runningByPath,
        Dictionary<string, RunningProcessSnapshot> runningByName)
    {
        if (string.IsNullOrEmpty(fullClean) && string.IsNullOrEmpty(firstLine))
            return null;

        foreach (var rule in DynamicStatusFallbackRules)
        {
            if (!MatchesDynamicStatusRuleText(fullClean, firstLine, rule))
                continue;

            // 1. Prefer a verified NotifyIconSettings record whose EXE stem matches this rule
            //    (scoring running processes highest and breaking ties by ProcessStemCandidates priority).
            NotifyIconSettingRecord? bestSetting = null;
            var bestScore = int.MinValue;
            foreach (var setting in settings)
            {
                var stem = ExtractExeStem(setting.ResolvedExecutablePath);
                var stemPriorityIdx = FindCandidateStemIndex(stem, rule.ProcessStemCandidates);
                if (stemPriorityIdx < 0)
                    continue;

                var priorityBonus = (rule.ProcessStemCandidates.Length - stemPriorityIdx) * 40;
                var score = ScoreSettingCandidate(setting, runningByPath, runningByName) + priorityBonus;
                if (bestSetting is null || score > bestScore)
                {
                    bestSetting = setting;
                    bestScore = score;
                }
            }

            if (bestSetting is not null)
                return BuildResultFromSetting(bestSetting, TrayMatchSource.DynamicStatusRule, runningByPath, runningByName);

            // 2. Otherwise verify against currently running processes in stem priority order.
            foreach (var candidateStem in rule.ProcessStemCandidates)
            {
                if (runningByName.TryGetValue(candidateStem, out var proc))
                {
                    return new MatchedTrayItemMetadata(
                        Setting: null,
                        ResolvedExecutablePath: string.IsNullOrWhiteSpace(proc.ExecutablePath) ? null : proc.ExecutablePath,
                        MatchedProcessId: proc.ProcessId,
                        MatchedProcessName: proc.ProcessName,
                        MatchSource: TrayMatchSource.DynamicStatusRule);
                }
            }
        }

        return null;
    }

    private static bool MatchesDynamicStatusRuleText(
        string fullClean,
        string firstLine,
        DynamicStatusFallbackRule rule)
    {
        foreach (var phrase in rule.ExactStatusPhrases)
        {
            if (MatchesStatusPhrase(fullClean, phrase) || MatchesStatusPhrase(firstLine, phrase))
                return true;
        }

        foreach (var kw in rule.ContainsKeywords)
        {
            if (fullClean.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                firstLine.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesStatusPhrase(string text, string phrase)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(phrase))
            return false;

        if (text.Equals(phrase, StringComparison.OrdinalIgnoreCase))
            return true;

        // Also allow trailing progress/count detail separated by space or punctuation
        // (e.g. "正在同步 3/5", "正在下载: 2.4MB/s", "正在上传...").
        if (text.StartsWith(phrase, StringComparison.OrdinalIgnoreCase) && text.Length > phrase.Length)
        {
            var next = text[phrase.Length];
            return char.IsWhiteSpace(next) ||
                   next is ':' or '：' or '-' or '(' or '（' or '.' or '…' or '·' ||
                   char.IsDigit(next);
        }

        return false;
    }

    private static int FindCandidateStemIndex(string stem, string[] candidates)
    {
        if (string.IsNullOrEmpty(stem))
            return -1;

        for (var i = 0; i < candidates.Length; i++)
        {
            if (stem.Equals(candidates[i], StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    /// <summary>
    /// Builds conservative cold-start inferred items when Explorer has not yet materialized
    /// <c>TopLevelWindowForOverflowXamlIsland</c>, deduplicating against already-enumerated
    /// UIA items and excluding noisy Windows shell/system processes.
    /// </summary>
    public static IReadOnlyList<(RawTrayItemDescriptor Raw, MatchedTrayItemMetadata Metadata)> BuildColdStartInferredItems(
        IReadOnlyList<MatchedTrayItemMetadata> alreadyMatchedUiaItems,
        IReadOnlyList<NotifyIconSettingRecord> settings,
        IReadOnlyList<RunningProcessSnapshot> runningProcesses,
        int maxItems = 16)
    {
        if (settings is null || settings.Count == 0 || runningProcesses is null || runningProcesses.Count == 0)
            return [];

        var matchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matchedProcNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (alreadyMatchedUiaItems is not null)
        {
            foreach (var m in alreadyMatchedUiaItems)
            {
                if (!string.IsNullOrWhiteSpace(m.ResolvedExecutablePath))
                    matchedPaths.Add(m.ResolvedExecutablePath);
                var stem = NormalizeProcessName(m.MatchedProcessName);
                if (!string.IsNullOrEmpty(stem))
                    matchedProcNames.Add(stem);
            }
        }

        var runningByPath = new Dictionary<string, RunningProcessSnapshot>(StringComparer.OrdinalIgnoreCase);
        var runningByName = new Dictionary<string, RunningProcessSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in runningProcesses)
        {
            if (!string.IsNullOrWhiteSpace(proc.ExecutablePath) && !runningByPath.ContainsKey(proc.ExecutablePath))
                runningByPath[proc.ExecutablePath] = proc;
            var stem = NormalizeProcessName(proc.ProcessName);
            if (!string.IsNullOrEmpty(stem) && !runningByName.ContainsKey(stem))
                runningByName[stem] = proc;
        }

        var seenStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inferred = new List<(RawTrayItemDescriptor, MatchedTrayItemMetadata)>();
        var idx = 0;

        foreach (var setting in settings)
        {
            if (inferred.Count >= Math.Max(1, maxItems))
                break;

            var proc = FindMatchingRunningProcess(setting.ResolvedExecutablePath, runningByPath, runningByName);
            if (proc is null)
                continue;

            var stem = NormalizeProcessName(proc.ProcessName);
            if (string.IsNullOrEmpty(stem) ||
                ColdStartExcludedProcesses.Contains(stem) ||
                matchedProcNames.Contains(stem) ||
                !seenStems.Add(stem))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(setting.ResolvedExecutablePath) &&
                matchedPaths.Contains(setting.ResolvedExecutablePath))
            {
                continue;
            }

            var display = PickColdStartDisplayTitle(setting, proc);
            var raw = new RawTrayItemDescriptor(
                RuntimeKey: $"inferred:{stem}:{proc.ProcessId}",
                RawTooltip: display,
                DisplayTitle: display,
                Zone: TrayItemZone.Inferred,
                OrderIndex: idx++);

            var meta = new MatchedTrayItemMetadata(
                Setting: setting,
                ResolvedExecutablePath: !string.IsNullOrWhiteSpace(setting.ResolvedExecutablePath)
                    ? setting.ResolvedExecutablePath
                    : proc.ExecutablePath,
                MatchedProcessId: proc.ProcessId,
                MatchedProcessName: proc.ProcessName,
                MatchSource: TrayMatchSource.ColdStartInferred);

            inferred.Add((raw, meta));
        }

        return inferred;
    }

    private static string PickColdStartDisplayTitle(NotifyIconSettingRecord setting, RunningProcessSnapshot proc)
    {
        var tip = CleanTooltipTitle(setting.InitialTooltip);
        if (!string.IsNullOrWhiteSpace(tip) && !IsCorruptedTooltip(tip))
            return tip;

        if (!string.IsNullOrWhiteSpace(setting.ProductName))
            return setting.ProductName.Trim();
        if (!string.IsNullOrWhiteSpace(proc.ProductName))
            return proc.ProductName.Trim();
        if (!string.IsNullOrWhiteSpace(setting.FileDescription))
            return setting.FileDescription.Trim();
        if (!string.IsNullOrWhiteSpace(proc.FileDescription))
            return proc.FileDescription.Trim();

        return NormalizeProcessName(proc.ProcessName);
    }

    private static MatchedTrayItemMetadata BuildResultFromSetting(
        NotifyIconSettingRecord setting,
        TrayMatchSource source,
        Dictionary<string, RunningProcessSnapshot> runningByPath,
        Dictionary<string, RunningProcessSnapshot> runningByName)
    {
        var proc = FindMatchingRunningProcess(setting.ResolvedExecutablePath, runningByPath, runningByName);
        var resolvedPath = !string.IsNullOrWhiteSpace(setting.ResolvedExecutablePath)
            ? setting.ResolvedExecutablePath
            : proc?.ExecutablePath;

        return new MatchedTrayItemMetadata(
            Setting: setting,
            ResolvedExecutablePath: string.IsNullOrWhiteSpace(resolvedPath) ? null : resolvedPath,
            MatchedProcessId: proc?.ProcessId,
            MatchedProcessName: proc?.ProcessName ?? ExtractExeStem(resolvedPath),
            MatchSource: source);
    }

    private static int ScoreSettingCandidate(
        NotifyIconSettingRecord setting,
        Dictionary<string, RunningProcessSnapshot> runningByPath,
        Dictionary<string, RunningProcessSnapshot> runningByName)
    {
        var score = 0;
        if (FindMatchingRunningProcess(setting.ResolvedExecutablePath, runningByPath, runningByName) is not null)
            score += 200;
        if (!string.IsNullOrWhiteSpace(setting.ResolvedExecutablePath))
            score += 30;
        if (setting.HasIconSnapshot)
            score += 20;
        if (setting.IsPromoted == 1)
            score += 10;
        return score;
    }

    private static RunningProcessSnapshot? FindMatchingRunningProcess(
        string? resolvedExePath,
        Dictionary<string, RunningProcessSnapshot> runningByPath,
        Dictionary<string, RunningProcessSnapshot> runningByName)
    {
        if (!string.IsNullOrWhiteSpace(resolvedExePath))
        {
            if (runningByPath.TryGetValue(resolvedExePath, out var exact))
                return exact;

            var stem = ExtractExeStem(resolvedExePath);
            if (!string.IsNullOrEmpty(stem) && runningByName.TryGetValue(stem, out var byName))
                return byName;
        }

        return null;
    }

    private static int EvaluateMetadataMatchStrength(
        string firstLine,
        string fullText,
        string? productName,
        string? fileDescription,
        string? publisher)
    {
        var best = 0;

        best = Math.Max(best, ScoreDescriptivePhrase(firstLine, fullText, productName, baseBonus: 80));
        best = Math.Max(best, ScoreDescriptivePhrase(firstLine, fullText, fileDescription, baseBonus: 65));

        if (!string.IsNullOrWhiteSpace(publisher))
        {
            var pub = publisher.Trim();
            if (!IsGenericWindowsPublisher(pub))
            {
                best = Math.Max(best, ScoreDescriptivePhrase(firstLine, fullText, pub, baseBonus: 45));

                // Check leading brand token (e.g. "NVIDIA" from "NVIDIA Corporation")
                var spaceIdx = pub.IndexOf(' ');
                if (spaceIdx >= 3)
                {
                    var brandToken = pub[..spaceIdx];
                    if (!IsGenericWindowsPublisher(brandToken) &&
                        MatchesTokenOrSubstring(firstLine, brandToken))
                    {
                        best = Math.Max(best, 40 + Math.Min(brandToken.Length, 20));
                    }
                }
            }
        }

        return best;
    }

    private static int ScoreDescriptivePhrase(string firstLine, string fullText, string? phrase, int baseBonus)
    {
        if (string.IsNullOrWhiteSpace(phrase))
            return 0;

        var trimmed = phrase.Trim();
        if (trimmed.Length < 3 || IsGenericWindowsPublisher(trimmed))
            return 0;

        if (firstLine.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
            fullText.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return baseBonus + Math.Min(trimmed.Length, 32);
        }

        // Handle prefixes like "Windows Security - No actions needed." matching "Windows Security notification icon"
        // or "Legion Zone" matching "联想 Legion Zone"
        if (firstLine.Length >= 4 && trimmed.Contains(firstLine, StringComparison.OrdinalIgnoreCase))
            return baseBonus - 10 + Math.Min(firstLine.Length, 24);

        var dashIndex = firstLine.IndexOf(" - ", StringComparison.Ordinal);
        if (dashIndex >= 4)
        {
            var leadingSegment = firstLine[..dashIndex].Trim();
            if (leadingSegment.Length >= 4 && trimmed.Contains(leadingSegment, StringComparison.OrdinalIgnoreCase))
                return baseBonus - 5 + Math.Min(leadingSegment.Length, 24);
        }

        return 0;
    }

    private static bool IsGenericWindowsPublisher(string text) =>
        text.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("Microsoft Corporation", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("Microsoft Windows", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Windows® Operating System", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("Windows Explorer", StringComparison.OrdinalIgnoreCase);

    private static bool MatchesTokenOrSubstring(string haystack, string needle)
    {
        if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(needle))
            return false;

        var idx = haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return false;

        // For short 2-3 character ASCII stems (e.g. "QQ"), require non-letter boundaries so
        // "QQ" matches "QQ: 12345" or "QQ" without false-matching random words.
        if (needle.Length <= 3 && IsAllAsciiLetters(needle))
        {
            while (idx >= 0)
            {
                var beforeOk = idx == 0 || !char.IsLetter(haystack[idx - 1]);
                var afterIdx = idx + needle.Length;
                var afterOk = afterIdx >= haystack.Length || !char.IsLetter(haystack[afterIdx]);
                if (beforeOk && afterOk)
                    return true;

                idx = haystack.IndexOf(needle, idx + 1, StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        return true;
    }

    private static bool IsAllAsciiLetters(string value)
    {
        foreach (var ch in value)
        {
            if (ch is < 'A' or > 'z' or (> 'Z' and < 'a'))
                return false;
        }
        return value.Length > 0;
    }

    private static bool IsCorruptedTooltip(string tip)
    {
        if (tip.Length < 4)
            return false;

        var sameCharRun = 1;
        for (var i = 1; i < tip.Length; i++)
        {
            if (tip[i] == tip[i - 1])
            {
                sameCharRun++;
                if (sameCharRun >= 6)
                    return true;
            }
            else
            {
                sameCharRun = 1;
            }
        }

        return false;
    }

    private static string StripLeadingNoise(string text)
    {
        var i = 0;
        while (i < text.Length && (char.IsControl(text[i]) || text[i] == '\uFFFD' || text[i] == '\u200B' || text[i] == '\u200E' || text[i] == '\u200F'))
            i++;

        return i > 0 ? text[i..].Trim() : text;
    }

    private static string ExtractExeStem(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return string.Empty;

        try
        {
            return Path.GetFileNameWithoutExtension(exePath).Trim();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string NormalizeProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return string.Empty;

        var trimmed = processName.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }
}

/// <summary>
/// Multi-monitor, DPI-converted DIP placement calculator for <c>SystemTrayPopupWindow</c>.
/// Anchors centered directly above/below/beside the clicked Dock tray button while never
/// overlapping the Dock pill or escaping the target monitor's working area.
/// </summary>
public static class TrayPopupAnchorCalculator
{
    public static (double Left, double Top) ComputeAnchoredDipPosition(
        DipRect workAreaDip,
        DipRect dockPillDip,
        DipRect anchorButtonDip,
        DockEdge dockEdge,
        double popupWidthDip,
        double popupHeightDip,
        double marginDip = 8.0,
        double gapDip = 10.0)
    {
        var safeW = double.IsFinite(popupWidthDip) && popupWidthDip > 0 ? popupWidthDip : 268.0;
        var safeH = double.IsFinite(popupHeightDip) && popupHeightDip > 0 ? popupHeightDip : 180.0;

        var minLeft = workAreaDip.Left + marginDip;
        var maxLeft = Math.Max(minLeft, workAreaDip.Right - safeW - marginDip);
        var minTop = workAreaDip.Top + marginDip;
        var maxTop = Math.Max(minTop, workAreaDip.Bottom - safeH - marginDip);

        double desiredLeft;
        double desiredTop;

        switch (dockEdge)
        {
            case DockEdge.Top:
                desiredLeft = anchorButtonDip.CenterX - safeW * 0.5;
                desiredTop = Math.Max(dockPillDip.Bottom, anchorButtonDip.Bottom) + gapDip;
                break;

            case DockEdge.Left:
                desiredLeft = Math.Max(dockPillDip.Right, anchorButtonDip.Right) + gapDip;
                desiredTop = anchorButtonDip.CenterY - safeH * 0.5;
                break;

            case DockEdge.Right:
                desiredLeft = Math.Min(dockPillDip.Left, anchorButtonDip.Left) - safeW - gapDip;
                desiredTop = anchorButtonDip.CenterY - safeH * 0.5;
                break;

            case DockEdge.Bottom:
            default:
                desiredLeft = anchorButtonDip.CenterX - safeW * 0.5;
                desiredTop = Math.Min(dockPillDip.Top, anchorButtonDip.Top) - safeH - gapDip;
                break;
        }

        return (
            Math.Round(Math.Clamp(desiredLeft, minLeft, maxLeft)),
            Math.Round(Math.Clamp(desiredTop, minTop, maxTop)));
    }
}

/// <summary>
/// Guards the "End Process" action in the custom system tray context menu so critical
/// Windows shell, security, kernel, and DeskGrid's own process can never be terminated.
/// </summary>
public static class SystemProcessSafetyGuard
{
    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system",
        "idle",
        "registry",
        "memory compression",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "lsaiso",
        "svchost",
        "dwm",
        "explorer",
        "sihost",
        "fontdrvhost",
        "taskhostw",
        "runtimebroker",
        "shellexperiencehost",
        "startmenuexperiencehost",
        "searchhost",
        "searchapp",
        "ctfmon",
        "audiodg",
        "conhost",
        "dllhost",
        "spoolsv",
        "wudfhost",
        "applicationframehost",
        "textinputhost",
        "lockapp",
        "smartscreen",
        "securityhealthservice",
        "securityhealthsystray",
        "msmpeng",
        "nissrv",
        "taskmgr",
        "deskgrid"
    };

    public static bool CanSafelyTerminateProcess(
        string? processName,
        string? executablePath,
        int processId,
        int currentProcessId)
    {
        if (processId <= 4 || processId == currentProcessId)
            return false;

        var normalizedName = NormalizeName(processName);
        if (string.IsNullOrEmpty(normalizedName) && !string.IsNullOrWhiteSpace(executablePath))
        {
            try { normalizedName = NormalizeName(Path.GetFileNameWithoutExtension(executablePath)); }
            catch { normalizedName = string.Empty; }
        }

        if (string.IsNullOrEmpty(normalizedName))
            return false;

        if (ProtectedProcessNames.Contains(normalizedName))
            return false;

        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            try
            {
                var exeStem = NormalizeName(Path.GetFileNameWithoutExtension(executablePath));
                if (!string.IsNullOrEmpty(exeStem) && ProtectedProcessNames.Contains(exeStem))
                    return false;
            }
            catch
            {
                // Ignore malformed path
            }
        }

        return true;
    }

    private static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        var trimmed = name.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^4]
            : trimmed;
    }
}

/// <summary>
/// Pure idempotent lifecycle guard for transient acrylic popups (like <c>SystemTrayPopupWindow</c>)
/// ensuring zero-latency Hide + deferred permanent HWND/DWM destruction, safe ContextMenu
/// deactivation suppression, and strictly single-execution cleanup.
/// </summary>
public sealed class PopupLifecycleGuard
{
    public bool IsVisible { get; private set; }
    public bool IsPermanentlyClosed { get; private set; }
    public bool IsReleaseScheduled { get; private set; }
    public bool IsContextMenuOpen { get; private set; }
    public DateTime LastDeactivatedUtc { get; private set; } = DateTime.MinValue;

    public bool TryMarkShown()
    {
        if (IsPermanentlyClosed)
            return false;

        IsVisible = true;
        return true;
    }

    public void SetContextMenuOpen(bool isOpen)
    {
        IsContextMenuOpen = isOpen;
    }

    /// <summary>
    /// Handles window deactivation. Returns true if the popup should hide immediately;
    /// returns false if already closed or suppressed because a child ContextMenu is open.
    /// </summary>
    public bool HandleDeactivated(DateTime nowUtc)
    {
        if (IsPermanentlyClosed || IsContextMenuOpen)
            return false;

        LastDeactivatedUtc = nowUtc;
        return true;
    }

    /// <summary>
    /// Marks the popup hidden and indicates whether background permanent destruction
    /// should be scheduled.
    /// </summary>
    public (bool WasVisible, bool ShouldScheduleRelease) MarkHidden()
    {
        var wasVisible = IsVisible;
        IsVisible = false;
        IsContextMenuOpen = false;

        if (IsPermanentlyClosed || IsReleaseScheduled)
            return (wasVisible, false);

        IsReleaseScheduled = true;
        return (wasVisible, true);
    }

    /// <summary>
    /// Executes when the background release callback runs. Returns true only if the popup
    /// is still hidden and not yet permanently closed.
    /// </summary>
    public bool TryConsumeScheduledRelease()
    {
        IsReleaseScheduled = false;
        return !IsPermanentlyClosed && !IsVisible;
    }

    /// <summary>
    /// Idempotently marks the popup permanently closed. Returns true only on the first call.
    /// </summary>
    public bool TryBeginPermanentClose()
    {
        if (IsPermanentlyClosed)
            return false;

        IsPermanentlyClosed = true;
        IsVisible = false;
        IsReleaseScheduled = false;
        IsContextMenuOpen = false;
        return true;
    }
}
