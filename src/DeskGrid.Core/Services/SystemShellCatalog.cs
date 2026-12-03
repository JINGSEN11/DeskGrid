namespace DeskGrid.Core.Services;

public sealed record SystemShellIconInfo(
    string Clsid,
    string ShellPath,
    string DisplayName,
    string FallbackGlyph);

public static class SystemShellCatalog
{
    public const string ThisPcPath = "shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    public const string RecycleBinPath = "shell:::{645FF040-5081-101B-9F08-00AA002F954E}";
    public const string ControlPanelPath = "shell:::{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}";
    public const string NetworkPath = "shell:::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}";
    public const string UserFilesPath = "shell:::{59031A47-3F72-44A7-89C5-5595FE6B30EE}";

    private const string ShellPrefix = "shell:::";
    private const string ShortShellPrefix = "::";
    private const string ControlPanelCategoryClsid = "{26EE0668-A00A-44D7-9371-BEB064C98683}";
    private const string DefaultDisplayName = "系统图标";
    private const string DefaultFallbackGlyph = "\uE770";

    private static readonly SystemShellIconInfo[] BuiltInArray =
    [
        new("{20D04FE0-3AEA-1069-A2D8-08002B30309D}", ThisPcPath, "此电脑", "\uE770"),
        new("{645FF040-5081-101B-9F08-00AA002F954E}", RecycleBinPath, "回收站", "\uE74D"),
        new("{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}", ControlPanelPath, "控制面板", "\uE713"),
        new("{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", NetworkPath, "网络", "\uE968"),
        new("{59031A47-3F72-44A7-89C5-5595FE6B30EE}", UserFilesPath, "用户文件夹", "\uE77B")
    ];

    private static readonly Dictionary<string, SystemShellIconInfo> BuiltInByPath =
        BuiltInArray.ToDictionary(item => item.ShellPath, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<SystemShellIconInfo> BuiltInItems => BuiltInArray;

    public static bool TryNormalizeShellPath(string? rawPath, out string canonicalShellPath)
    {
        canonicalShellPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        var trimmed = rawPath.Trim().Trim('"').Trim().TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(trimmed))
            return false;

        string guidPart;
        if (trimmed.StartsWith(ShellPrefix, StringComparison.OrdinalIgnoreCase))
        {
            guidPart = trimmed[ShellPrefix.Length..];
        }
        else if (trimmed.StartsWith(ShortShellPrefix, StringComparison.Ordinal))
        {
            guidPart = trimmed[ShortShellPrefix.Length..];
        }
        else
        {
            return false;
        }

        if (string.Equals(guidPart, ControlPanelCategoryClsid, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(guidPart, ControlPanelCategoryClsid + "\\0", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(guidPart, ControlPanelCategoryClsid + "/0", StringComparison.OrdinalIgnoreCase))
        {
            canonicalShellPath = ControlPanelPath;
            return true;
        }

        if (!Guid.TryParseExact(guidPart, "B", out var guid))
            return false;

        canonicalShellPath = ShellPrefix + guid.ToString("B").ToUpperInvariant();
        return true;
    }

    public static bool IsShellClsidPath(string? path) =>
        TryNormalizeShellPath(path, out _);

    public static bool IsRecycleBinPath(string? path) =>
        TryNormalizeShellPath(path, out var canonical) &&
        string.Equals(canonical, RecycleBinPath, StringComparison.OrdinalIgnoreCase);

    public static bool TryGetBuiltIn(string? path, out SystemShellIconInfo? info)
    {
        if (TryNormalizeShellPath(path, out var canonical) &&
            BuiltInByPath.TryGetValue(canonical, out var found))
        {
            info = found;
            return true;
        }

        info = null;
        return false;
    }

    public static string GetDefaultDisplayName(string? path) =>
        TryGetBuiltIn(path, out var info) && info is not null
            ? info.DisplayName
            : DefaultDisplayName;

    public static string GetFallbackGlyph(string? path) =>
        TryGetBuiltIn(path, out var info) && info is not null
            ? info.FallbackGlyph
            : DefaultFallbackGlyph;

    public static string BuildAppKey(string canonicalShellPath) =>
        TryNormalizeShellPath(canonicalShellPath, out var normalized)
            ? normalized.ToLowerInvariant()
            : string.IsNullOrWhiteSpace(canonicalShellPath)
                ? string.Empty
                : canonicalShellPath.Trim().ToLowerInvariant();
}
