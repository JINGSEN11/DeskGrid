namespace DeskGrid.Core.Services;

public static class UwpAppIdentity
{
    public const string AppsFolderPrefix = "shell:AppsFolder\\";
    public const string AumidAppKeyPrefix = "aumid:";
    public const string ApplicationFrameHostExecutable = "ApplicationFrameHost.exe";
    public const string ApplicationFrameHostName = "applicationframehost";

    private const string AppsFolderAltPrefix = "shell:AppsFolder/";

    public static bool IsApplicationFrameHostPath(string? pathOrName)
    {
        if (string.IsNullOrWhiteSpace(pathOrName))
            return false;

        var trimmed = pathOrName.Trim().Trim('"').Trim();
        if (string.IsNullOrEmpty(trimmed))
            return false;

        var fileName = Path.GetFileName(trimmed.TrimEnd('\\', '/'));
        if (string.Equals(fileName, ApplicationFrameHostExecutable, StringComparison.OrdinalIgnoreCase))
            return true;

        var stem = Path.GetFileNameWithoutExtension(trimmed.TrimEnd('\\', '/'));
        return string.Equals(stem, ApplicationFrameHostName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsApplicationFrameHostKey(string? appKey) =>
        !string.IsNullOrWhiteSpace(appKey) &&
        string.Equals(appKey.Trim(), ApplicationFrameHostName, StringComparison.OrdinalIgnoreCase);

    public static bool TryNormalizeAumid(string? rawAumid, out string normalizedAumid)
    {
        normalizedAumid = string.Empty;
        if (string.IsNullOrWhiteSpace(rawAumid))
            return false;

        foreach (var ch in rawAumid)
        {
            if (char.IsControl(ch))
                return false;
        }

        var trimmed = rawAumid.Trim().Trim('"').Trim();
        if (string.IsNullOrEmpty(trimmed))
            return false;

        if (trimmed.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[AppsFolderPrefix.Length..].Trim();
        else if (trimmed.StartsWith(AppsFolderAltPrefix, StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[AppsFolderAltPrefix.Length..].Trim();

        if (string.IsNullOrEmpty(trimmed))
            return false;

        foreach (var ch in trimmed)
        {
            if (ch is '"' or '\'' or '&' or '|' or ';' or '<' or '>' or '`')
                return false;
        }

        normalizedAumid = trimmed;
        return true;
    }

    public static bool TryExtractAumidFromAppsFolderPath(string? rawPath, out string aumid)
    {
        aumid = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        var trimmed = rawPath.Trim().Trim('"').Trim();
        if (trimmed.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase))
            return TryNormalizeAumid(trimmed[AppsFolderPrefix.Length..], out aumid);

        if (trimmed.StartsWith(AppsFolderAltPrefix, StringComparison.OrdinalIgnoreCase))
            return TryNormalizeAumid(trimmed[AppsFolderAltPrefix.Length..], out aumid);

        return false;
    }

    public static bool TryNormalizeAppsFolderPath(string? rawPath, out string canonicalAppsFolderPath)
    {
        canonicalAppsFolderPath = string.Empty;
        if (!TryExtractAumidFromAppsFolderPath(rawPath, out var aumid))
            return false;

        canonicalAppsFolderPath = AppsFolderPrefix + aumid;
        return true;
    }

    public static bool IsAppsFolderPath(string? path) =>
        TryExtractAumidFromAppsFolderPath(path, out _);

    public static string BuildAppsFolderPath(string aumid) =>
        TryNormalizeAumid(aumid, out var normalized)
            ? AppsFolderPrefix + normalized
            : string.Empty;

    public static string BuildAppKey(string aumid) =>
        TryNormalizeAumid(aumid, out var normalized)
            ? AumidAppKeyPrefix + normalized.ToLowerInvariant()
            : string.Empty;
}
