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

        var trimmed = rawPath.Trim();
        while (trimmed.Length >= 2 &&
               ((trimmed[0] == '"' && trimmed[^1] == '"') ||
                (trimmed[0] == '\'' && trimmed[^1] == '\'')))
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return trimmed;
    }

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
        Func<string, bool>? directoryExists = null)
    {
        normalizedFolderPath = NormalizeFolderPath(rawFolderPath);
        if (string.IsNullOrWhiteSpace(normalizedFolderPath))
            return BoxCreationValidationError.FolderPathEmpty;

        var existsCheck = directoryExists ?? Directory.Exists;
        return existsCheck(normalizedFolderPath)
            ? BoxCreationValidationError.None
            : BoxCreationValidationError.FolderNotFound;
    }

    public static BoxCreationValidationResult Validate(
        string? rawTitle,
        BoxMode mode,
        string? rawFolderPath,
        Func<string, bool>? directoryExists = null)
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
            var folderError = ValidateFolderPath(rawFolderPath, out var normalizedFolder, directoryExists);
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
