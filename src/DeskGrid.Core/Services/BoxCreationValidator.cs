using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public enum BoxCreationValidationError
{
    None = 0,
    TitleEmpty = 1,
    FolderPathEmpty = 2,
    FolderNotFound = 3
}

public sealed record BoxCreationValidationResult(
    bool IsValid,
    string NormalizedTitle,
    string? NormalizedFolderPath,
    BoxCreationValidationError Error);

public static class BoxCreationValidator
{
    public static string NormalizeFolderPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return string.Empty;

        var trimmed = StripInvisibleFormattingChars(rawPath).Trim();
        if (string.IsNullOrEmpty(trimmed))
            return string.Empty;

        while (trimmed.Length >= 2 && HasMatchingWrapperQuotes(trimmed[0], trimmed[^1]))
        {
            trimmed = StripInvisibleFormattingChars(trimmed[1..^1]).Trim();
        }

        if (string.IsNullOrEmpty(trimmed))
            return string.Empty;

        if (trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(trimmed, UriKind.Absolute, out var fileUri) &&
            fileUri.IsFile &&
            !string.IsNullOrWhiteSpace(fileUri.LocalPath))
        {
            trimmed = fileUri.LocalPath.Trim();
        }

        if (trimmed.IndexOf('%') >= 0)
        {
            var expanded = Environment.ExpandEnvironmentVariables(trimmed).Trim();
            if (!string.IsNullOrEmpty(expanded))
                trimmed = expanded;
        }

        // Convert forward slashes to standard Windows directory separators for local/UNC paths
        if (trimmed.Contains('/', StringComparison.Ordinal))
            trimmed = trimmed.Replace('/', '\\');

        // Bare drive letter (e.g. "D:") must become root "D:\" rather than drive-relative CWD
        if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
            return trimmed + "\\";

        // Collapse redundant trailing separators while preserving drive roots ("C:\") and UNC prefix ("\\server\share")
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var uncRest = trimmed[2..].TrimEnd('\\');
            return string.IsNullOrEmpty(uncRest) ? string.Empty : @"\\" + uncRest;
        }

        var withoutTrailing = trimmed.TrimEnd('\\');
        if (withoutTrailing.Length == 2 && char.IsLetter(withoutTrailing[0]) && withoutTrailing[1] == ':')
            return withoutTrailing + "\\";

        return string.IsNullOrEmpty(withoutTrailing) ? trimmed : withoutTrailing;
    }

    private static bool HasMatchingWrapperQuotes(char start, char end) =>
        (start == '"' && end == '"') ||
        (start == '\'' && end == '\'') ||
        (start == '`' && end == '`') ||
        (start == '\u201C' && end == '\u201D') ||
        (start == '\u2018' && end == '\u2019');

    private static string StripInvisibleFormattingChars(string value)
    {
        var needsStrip = false;
        for (var i = 0; i < value.Length; i++)
        {
            if (IsInvisibleFormattingChar(value[i]))
            {
                needsStrip = true;
                break;
            }
        }

        if (!needsStrip)
            return value;

        var buffer = new char[value.Length];
        var len = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (!IsInvisibleFormattingChar(ch))
                buffer[len++] = ch;
        }

        return new string(buffer, 0, len);
    }

    private static bool IsInvisibleFormattingChar(char ch) =>
        ch is '\u200B' or '\u200C' or '\u200D' or '\u200E' or '\u200F'
            or '\u202A' or '\u202B' or '\u202C' or '\u202D' or '\u202E'
            or '\u2066' or '\u2067' or '\u2068' or '\u2069'
            or '\uFEFF';

    public static string? ExtractSuggestedBoxTitle(string? folderPath)
    {
        var normalized = NormalizeFolderPath(folderPath);
        if (string.IsNullOrWhiteSpace(normalized))
            return null;

        var trimmedEnd = normalized.TrimEnd('\\', '/');
        if (string.IsNullOrWhiteSpace(trimmedEnd))
            return normalized;

        var lastSep = trimmedEnd.LastIndexOfAny(['\\', '/']);
        var leaf = lastSep >= 0 ? trimmedEnd[(lastSep + 1)..] : trimmedEnd;
        return string.IsNullOrWhiteSpace(leaf) ? trimmedEnd : leaf;
    }

    public static BoxCreationValidationError ValidateFolderPath(
        string? rawFolderPath,
        out string normalizedFolderPath,
        Func<string, bool>? directoryExists = null,
        Func<string, string?>? resolveShortcutTarget = null)
    {
        normalizedFolderPath = NormalizeFolderPath(rawFolderPath);
        if (string.IsNullOrWhiteSpace(normalizedFolderPath))
            return BoxCreationValidationError.FolderPathEmpty;

        var existsCheck = directoryExists ?? DefaultDirectoryExists;
        if (existsCheck(normalizedFolderPath))
            return BoxCreationValidationError.None;

        // If the user provided a .lnk shortcut pointing to a directory, transparently resolve it.
        if (resolveShortcutTarget is not null &&
            normalizedFolderPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var target = NormalizeFolderPath(resolveShortcutTarget(normalizedFolderPath));
            if (!string.IsNullOrWhiteSpace(target) && existsCheck(target))
            {
                normalizedFolderPath = target;
                return BoxCreationValidationError.None;
            }
        }

        return BoxCreationValidationError.FolderNotFound;
    }

    private static bool DefaultDirectoryExists(string path)
    {
        try
        {
            if (Directory.Exists(path))
                return true;

            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.Directory) != 0;
        }
        catch
        {
            return false;
        }
    }

    public static BoxCreationValidationResult Validate(
        string? rawTitle,
        BoxMode mode,
        string? rawFolderPath,
        Func<string, bool>? directoryExists = null,
        Func<string, string?>? resolveShortcutTarget = null)
    {
        var title = rawTitle?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(title))
        {
            return new BoxCreationValidationResult(
                IsValid: false,
                NormalizedTitle: string.Empty,
                NormalizedFolderPath: null,
                Error: BoxCreationValidationError.TitleEmpty);
        }

        if (mode == BoxMode.FolderPortal)
        {
            var folderError = ValidateFolderPath(rawFolderPath, out var normalizedFolder, directoryExists, resolveShortcutTarget);
            if (folderError != BoxCreationValidationError.None)
            {
                return new BoxCreationValidationResult(
                    IsValid: false,
                    NormalizedTitle: title,
                    NormalizedFolderPath: string.IsNullOrEmpty(normalizedFolder) ? null : normalizedFolder,
                    Error: folderError);
            }

            return new BoxCreationValidationResult(
                IsValid: true,
                NormalizedTitle: title,
                NormalizedFolderPath: normalizedFolder,
                Error: BoxCreationValidationError.None);
        }

        return new BoxCreationValidationResult(
            IsValid: true,
            NormalizedTitle: title,
            NormalizedFolderPath: null,
            Error: BoxCreationValidationError.None);
    }
}
