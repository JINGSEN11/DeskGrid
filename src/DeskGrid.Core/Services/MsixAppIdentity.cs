using System.Xml;
using System.Xml.Linq;

namespace DeskGrid.Core.Services;

public sealed record WindowsAppsExecutableInfo(
    string PackageRoot,
    string PackageFullName,
    string RelativeExecutablePath,
    string NormalizedExecutablePath,
    string ManifestPath);

public readonly record struct ManifestLogoCandidate(string RelativePath, int BaseSize);

/// <summary>
/// Recognizes MSIX / Microsoft Store FullTrust executables installed under WindowsApps,
/// parses their package AppxManifest.xml, and selects the best-matching Logo PNG variant
/// (preferring unplated Square44x44Logo targetsize/scale assets closest to the requested size).
/// </summary>
public static class MsixAppIdentity
{
    private const string ManifestFileName = "AppxManifest.xml";
    private const string ProgramFilesWindowsAppsSegment = @"\Program Files\WindowsApps\";
    private const string RootWindowsAppsSegment = @"\WindowsApps\";

    public static bool IsWindowsAppsExecutablePath(string? path) =>
        TryParseWindowsAppsExecutable(path, out _);

    public static bool TryParseWindowsAppsExecutable(string? path, out WindowsAppsExecutableInfo info)
    {
        info = null!;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        foreach (var ch in path)
        {
            if (char.IsControl(ch))
                return false;
        }

        var trimmed = path.Trim().Trim('"').Trim();
        if (trimmed.Length < 10)
            return false;

        if (trimmed.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("http:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var normalized = trimmed.Replace('/', '\\');

        // Require a local drive root like "C:\"
        if (!char.IsAsciiLetter(normalized[0]) || normalized[1] != ':' || normalized[2] != '\\')
            return false;

        string windowsAppsRoot;
        int afterRootIndex;
        if (normalized.AsSpan(2).StartsWith(ProgramFilesWindowsAppsSegment, StringComparison.OrdinalIgnoreCase))
        {
            afterRootIndex = 2 + ProgramFilesWindowsAppsSegment.Length;
            windowsAppsRoot = normalized[..(afterRootIndex - 1)];
        }
        else if (normalized.AsSpan(2).StartsWith(RootWindowsAppsSegment, StringComparison.OrdinalIgnoreCase))
        {
            afterRootIndex = 2 + RootWindowsAppsSegment.Length;
            windowsAppsRoot = normalized[..(afterRootIndex - 1)];
        }
        else
        {
            return false;
        }

        var remainder = normalized[afterRootIndex..];
        var sepIndex = remainder.IndexOf('\\');
        if (sepIndex <= 0 || sepIndex >= remainder.Length - 1)
            return false;

        var packageFullName = remainder[..sepIndex];
        var relativeExe = remainder[(sepIndex + 1)..];

        if (packageFullName is "." or ".." ||
            !relativeExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            HasTraversalOrEmptySegment(relativeExe))
        {
            return false;
        }

        var packageRoot = $"{windowsAppsRoot}\\{packageFullName}";
        var normalizedExePath = $"{packageRoot}\\{relativeExe}";
        var manifestPath = $"{packageRoot}\\{ManifestFileName}";

        info = new WindowsAppsExecutableInfo(
            packageRoot,
            packageFullName,
            relativeExe,
            normalizedExePath,
            manifestPath);
        return true;
    }

    public static bool TryResolvePackageLogoPath(
        string? executablePath,
        int requestedPixelSize,
        out string logoPath)
    {
        logoPath = string.Empty;
        if (!TryParseWindowsAppsExecutable(executablePath, out var info))
            return false;

        if (!File.Exists(info.ManifestPath))
            return false;

        string manifestXml;
        try
        {
            manifestXml = File.ReadAllText(info.ManifestPath);
        }
        catch
        {
            return false;
        }

        var candidates = ParseManifestLogoCandidates(manifestXml, info.RelativeExecutablePath);
        foreach (var candidate in candidates)
        {
            var resolved = SelectBestLogoVariant(
                info.PackageRoot,
                candidate.RelativePath,
                candidate.BaseSize,
                requestedPixelSize);
            if (!string.IsNullOrEmpty(resolved))
            {
                logoPath = resolved;
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<ManifestLogoCandidate> ParseManifestLogoCandidates(
        string manifestXml,
        string? relativeExecutablePath = null)
    {
        if (string.IsNullOrWhiteSpace(manifestXml))
            return [];

        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using var stringReader = new StringReader(manifestXml);
            using var xmlReader = XmlReader.Create(stringReader, settings);
            doc = XDocument.Load(xmlReader);
        }
        catch
        {
            return [];
        }

        var root = doc.Root;
        if (root is null)
            return [];

        var applications = root
            .Elements()
            .Where(e => e.Name.LocalName == "Applications")
            .SelectMany(e => e.Elements().Where(a => a.Name.LocalName == "Application"))
            .ToList();

        var selectedApp = SelectApplicationElement(applications, relativeExecutablePath);

        var results = new List<ManifestLogoCandidate>(4);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string? rawValue, int baseSize)
        {
            if (string.IsNullOrWhiteSpace(rawValue))
                return;

            var normalized = rawValue.Trim().Replace('/', '\\').TrimStart('\\');
            if (normalized.Length == 0 || seen.Add(normalized))
                results.Add(new ManifestLogoCandidate(normalized, baseSize));
        }

        if (selectedApp is not null)
        {
            var visualElements = selectedApp
                .Elements()
                .FirstOrDefault(e => e.Name.LocalName == "VisualElements");
            if (visualElements is not null)
            {
                AddCandidate(GetAttributeValueIgnoreCase(visualElements, "Square44x44Logo"), 44);
                AddCandidate(GetAttributeValueIgnoreCase(visualElements, "Square30x30Logo"), 30);
                AddCandidate(GetAttributeValueIgnoreCase(visualElements, "SmallLogo"), 30);
                AddCandidate(GetAttributeValueIgnoreCase(visualElements, "Square150x150Logo"), 150);
                AddCandidate(GetAttributeValueIgnoreCase(visualElements, "Logo"), 150);
            }
        }

        var packageLogo = root
            .Elements()
            .Where(e => e.Name.LocalName == "Properties")
            .SelectMany(e => e.Elements().Where(p => p.Name.LocalName == "Logo"))
            .Select(e => e.Value)
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        AddCandidate(packageLogo, 50);

        return results;
    }

    public static string? SelectBestLogoVariant(
        string packageRoot,
        string relativeLogoPath,
        int baseSize,
        int requestedPixelSize)
    {
        if (string.IsNullOrWhiteSpace(packageRoot) || string.IsNullOrWhiteSpace(relativeLogoPath))
            return null;

        var safeBaseSize = Math.Max(16, baseSize);
        var safeTargetPx = Math.Max(16, requestedPixelSize);
        var normalizedRelative = relativeLogoPath.Trim().Replace('/', '\\').TrimStart('\\');
        if (normalizedRelative.Length == 0 ||
            Path.IsPathRooted(normalizedRelative) ||
            HasTraversalOrEmptySegment(normalizedRelative))
        {
            return null;
        }

        string fullPackageRoot;
        string fullBasePath;
        try
        {
            fullPackageRoot = Path.GetFullPath(packageRoot).TrimEnd('\\') + '\\';
            fullBasePath = Path.GetFullPath(Path.Combine(fullPackageRoot, normalizedRelative));
        }
        catch
        {
            return null;
        }

        if (!fullBasePath.StartsWith(fullPackageRoot, StringComparison.OrdinalIgnoreCase))
            return null;

        var logoDir = Path.GetDirectoryName(fullBasePath);
        if (string.IsNullOrEmpty(logoDir) || !Directory.Exists(logoDir))
            return null;

        var baseStem = Path.GetFileNameWithoutExtension(fullBasePath);
        var baseExt = Path.GetExtension(fullBasePath);
        if (string.IsNullOrEmpty(baseStem))
            return null;

        if (string.IsNullOrEmpty(baseExt))
            baseExt = ".png";

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(logoDir);
        }
        catch
        {
            return null;
        }

        var stemDotPrefix = baseStem + ".";
        LogoVariant? best = null;

        foreach (var file in files)
        {
            var ext = Path.GetExtension(file);
            if (!ext.Equals(baseExt, StringComparison.OrdinalIgnoreCase))
                continue;

            var stem = Path.GetFileNameWithoutExtension(file);
            string qualifierSuffix;
            if (stem.Equals(baseStem, StringComparison.OrdinalIgnoreCase))
            {
                qualifierSuffix = string.Empty;
            }
            else if (stem.StartsWith(stemDotPrefix, StringComparison.OrdinalIgnoreCase))
            {
                qualifierSuffix = stem[stemDotPrefix.Length..];
            }
            else
            {
                continue;
            }

            string fullCandidate;
            try
            {
                fullCandidate = Path.GetFullPath(file);
            }
            catch
            {
                continue;
            }

            if (!fullCandidate.StartsWith(fullPackageRoot, StringComparison.OrdinalIgnoreCase))
                continue;

            var variant = ParseLogoVariant(fullCandidate, qualifierSuffix, safeBaseSize, safeTargetPx);
            if (best is null || CompareVariants(variant, best.Value) < 0)
                best = variant;
        }

        return best?.FullPath;
    }

    private static XElement? SelectApplicationElement(
        List<XElement> applications,
        string? relativeExecutablePath)
    {
        if (applications.Count == 0)
            return null;

        if (!string.IsNullOrWhiteSpace(relativeExecutablePath))
        {
            var normalizedTarget = relativeExecutablePath.Trim().Replace('/', '\\').TrimStart('\\');
            var exact = applications.FirstOrDefault(app =>
            {
                var exeAttr = GetAttributeValueIgnoreCase(app, "Executable");
                if (string.IsNullOrWhiteSpace(exeAttr))
                    return false;

                var normalizedExe = exeAttr.Trim().Replace('/', '\\').TrimStart('\\');
                return string.Equals(normalizedExe, normalizedTarget, StringComparison.OrdinalIgnoreCase);
            });
            if (exact is not null)
                return exact;
        }

        var visible = applications.FirstOrDefault(app =>
        {
            var visual = app.Elements().FirstOrDefault(e => e.Name.LocalName == "VisualElements");
            var appListEntry = visual is null ? null : GetAttributeValueIgnoreCase(visual, "AppListEntry");
            return !string.Equals(appListEntry, "none", StringComparison.OrdinalIgnoreCase);
        });

        return visible ?? applications[0];
    }

    private static string? GetAttributeValueIgnoreCase(XElement element, string attributeName) =>
        element.Attributes()
            .FirstOrDefault(a => string.Equals(a.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase))
            ?.Value;

    private static bool HasTraversalOrEmptySegment(string relativePath)
    {
        var segments = relativePath.Split('\\');
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment is "." or "..")
                return true;
        }
        return false;
    }

    private readonly record struct LogoVariant(
        string FullPath,
        int EffectivePx,
        bool MeetsTarget,
        bool IsTargetSize,
        int UnplatedRank,
        int ThemeRank,
        bool IsHighContrast);

    private static LogoVariant ParseLogoVariant(
        string fullPath,
        string qualifierSuffix,
        int baseSize,
        int targetPx)
    {
        var targetSize = 0;
        var scale = 0;
        var unplatedRank = 1; // 0 = altform-unplated, 1 = standard/unqualified, 2 = altform-lightunplated
        var themeRank = 0;    // 0 = neutral, 1 = dark, 2 = light
        var isHighContrast = false;

        if (!string.IsNullOrEmpty(qualifierSuffix))
        {
            var tokens = qualifierSuffix.Split(['.', '_'], StringSplitOptions.RemoveEmptyEntries);
            foreach (var rawToken in tokens)
            {
                var token = rawToken.Trim();
                if (token.StartsWith("targetsize-", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(token.AsSpan("targetsize-".Length), out var parsedTarget) &&
                    parsedTarget > 0)
                {
                    targetSize = parsedTarget;
                }
                else if (token.StartsWith("scale-", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(token.AsSpan("scale-".Length), out var parsedScale) &&
                         parsedScale > 0)
                {
                    scale = parsedScale;
                }
                else if (token.Equals("altform-unplated", StringComparison.OrdinalIgnoreCase))
                {
                    unplatedRank = 0;
                }
                else if (token.Equals("altform-lightunplated", StringComparison.OrdinalIgnoreCase))
                {
                    unplatedRank = 2;
                }
                else if (token.Equals("contrast-high", StringComparison.OrdinalIgnoreCase) ||
                         token.Equals("contrast-black", StringComparison.OrdinalIgnoreCase) ||
                         token.Equals("contrast-white", StringComparison.OrdinalIgnoreCase))
                {
                    isHighContrast = true;
                }
                else if (token.Equals("theme-dark", StringComparison.OrdinalIgnoreCase))
                {
                    themeRank = 1;
                }
                else if (token.Equals("theme-light", StringComparison.OrdinalIgnoreCase))
                {
                    themeRank = 2;
                }
            }
        }

        int effectivePx;
        bool isTargetSize;
        if (targetSize > 0)
        {
            effectivePx = targetSize;
            isTargetSize = true;
        }
        else if (scale > 0)
        {
            effectivePx = Math.Max(1, (int)Math.Round(baseSize * (scale / 100.0)));
            isTargetSize = false;
        }
        else
        {
            effectivePx = baseSize;
            isTargetSize = false;
        }

        return new LogoVariant(
            fullPath,
            effectivePx,
            MeetsTarget: effectivePx >= targetPx,
            IsTargetSize: isTargetSize,
            UnplatedRank: unplatedRank,
            ThemeRank: themeRank,
            IsHighContrast: isHighContrast);
    }

    private static int CompareVariants(LogoVariant a, LogoVariant b)
    {
        var contrastCmp = a.IsHighContrast.CompareTo(b.IsHighContrast);
        if (contrastCmp != 0)
            return contrastCmp;

        var meetsCmp = b.MeetsTarget.CompareTo(a.MeetsTarget);
        if (meetsCmp != 0)
            return meetsCmp;

        if (a.MeetsTarget)
        {
            var unplatedCmp = a.UnplatedRank.CompareTo(b.UnplatedRank);
            if (unplatedCmp != 0)
                return unplatedCmp;

            var themeCmp = a.ThemeRank.CompareTo(b.ThemeRank);
            if (themeCmp != 0)
                return themeCmp;

            var targetCmp = b.IsTargetSize.CompareTo(a.IsTargetSize);
            if (targetCmp != 0)
                return targetCmp;

            var sizeCmp = a.EffectivePx.CompareTo(b.EffectivePx);
            if (sizeCmp != 0)
                return sizeCmp;
        }
        else
        {
            var sizeCmp = b.EffectivePx.CompareTo(a.EffectivePx);
            if (sizeCmp != 0)
                return sizeCmp;

            var unplatedCmp = a.UnplatedRank.CompareTo(b.UnplatedRank);
            if (unplatedCmp != 0)
                return unplatedCmp;

            var themeCmp = a.ThemeRank.CompareTo(b.ThemeRank);
            if (themeCmp != 0)
                return themeCmp;

            var targetCmp = b.IsTargetSize.CompareTo(a.IsTargetSize);
            if (targetCmp != 0)
                return targetCmp;
        }

        return string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase);
    }
}
