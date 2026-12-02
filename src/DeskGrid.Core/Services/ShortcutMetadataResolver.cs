using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskGrid.Core.Services;

/// <summary>
/// Resolved metadata extracted from a desktop shortcut (.lnk / .url) or executable entry.
/// </summary>
public sealed record ShortcutMetadata(
    string? TargetPath = null,
    string? Arguments = null,
    string? WorkingDirectory = null,
    string? TargetUrl = null,
    string? UrlProtocol = null)
{
    public static ShortcutMetadata Empty { get; } = new();
}

/// <summary>
/// Resolves real target paths, arguments, and URL protocols from shortcut files.
/// </summary>
public interface IShortcutMetadataResolver
{
    ShortcutMetadata Resolve(string filePath);
}

/// <summary>
/// Default Windows shortcut resolver supporting .lnk (COM IShellLinkW) and .url (INI [InternetShortcut]) files.
/// Never throws on malformed or inaccessible files; safely falls back to empty metadata.
/// </summary>
public sealed partial class WindowsShortcutMetadataResolver : IShortcutMetadataResolver
{
    private const uint StgmRead = 0x00000000;
    private const uint SlgpRawPath = 0x00000004;
    private const int MaxUrlFileBytes = 64 * 1024;

    public static WindowsShortcutMetadataResolver Instance { get; } = new();

    private WindowsShortcutMetadataResolver()
    {
    }

    public ShortcutMetadata Resolve(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return ShortcutMetadata.Empty;

        var ext = Path.GetExtension(filePath);
        if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
            return ResolveUrlShortcut(filePath);

        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            return ResolveLnkShortcut(filePath);

        return new ShortcutMetadata(TargetPath: filePath);
    }

    public static ShortcutMetadata ResolveUrlShortcut(string urlFilePath)
    {
        try
        {
            if (!File.Exists(urlFilePath))
                return ShortcutMetadata.Empty;

            var info = new FileInfo(urlFilePath);
            if (info.Length <= 0 || info.Length > MaxUrlFileBytes)
                return ShortcutMetadata.Empty;

            string? urlValue = null;
            string? workingDir = null;

            foreach (var rawLine in File.ReadLines(urlFilePath, Encoding.UTF8))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#' || line[0] == '[')
                    continue;

                var eqIndex = line.IndexOf('=');
                if (eqIndex <= 0)
                    continue;

                var key = line[..eqIndex].Trim();
                var value = line[(eqIndex + 1)..].Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(value))
                    continue;

                if (urlValue is null && key.Equals("URL", StringComparison.OrdinalIgnoreCase))
                    urlValue = value;
                else if (workingDir is null && key.Equals("WorkingDirectory", StringComparison.OrdinalIgnoreCase))
                    workingDir = ExpandSafe(value);
            }

            if (string.IsNullOrWhiteSpace(urlValue))
                return new ShortcutMetadata(WorkingDirectory: workingDir);

            var protocol = ExtractUrlProtocol(urlValue);
            string? targetPath = null;

            if (Uri.TryCreate(urlValue, UriKind.Absolute, out var uri) && uri.IsFile)
                targetPath = uri.LocalPath;

            return new ShortcutMetadata(
                TargetPath: targetPath,
                WorkingDirectory: workingDir,
                TargetUrl: urlValue,
                UrlProtocol: protocol);
        }
        catch
        {
            return ShortcutMetadata.Empty;
        }
    }

    public static ShortcutMetadata ResolveLnkShortcut(string lnkFilePath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(lnkFilePath) || !File.Exists(lnkFilePath))
            return ShortcutMetadata.Empty;

        IShellLinkW? link = null;
        try
        {
            link = (IShellLinkW)new ShellLinkComObject();
            var persistFile = (IPersistFile)link;
            persistFile.Load(lnkFilePath, StgmRead);

            var targetSb = new StringBuilder(1024);
            link.GetPath(targetSb, targetSb.Capacity, 0, 0);
            var targetPath = targetSb.ToString().Trim();

            if (string.IsNullOrWhiteSpace(targetPath))
            {
                targetSb.Clear();
                link.GetPath(targetSb, targetSb.Capacity, 0, SlgpRawPath);
                targetPath = ExpandSafe(targetSb.ToString().Trim());
            }

            var argsSb = new StringBuilder(1024);
            link.GetArguments(argsSb, argsSb.Capacity);
            var arguments = argsSb.ToString().Trim();

            var workDirSb = new StringBuilder(1024);
            link.GetWorkingDirectory(workDirSb, workDirSb.Capacity);
            var workingDir = ExpandSafe(workDirSb.ToString().Trim());

            // Some launcher shortcuts embed protocol URIs inside Arguments or TargetPath
            // (e.g., steam.exe "steam://rungameid/730" or EpicGamesLauncher.exe -com.epicgames.launcher://...)
            var targetUrl = ExtractUrl(arguments) ?? ExtractUrl(targetPath);
            var protocol = ExtractUrlProtocol(targetUrl)
                ?? ExtractUrlProtocol(arguments)
                ?? ExtractUrlProtocol(targetPath);

            return new ShortcutMetadata(
                TargetPath: string.IsNullOrWhiteSpace(targetPath) ? null : targetPath,
                Arguments: string.IsNullOrWhiteSpace(arguments) ? null : arguments,
                WorkingDirectory: string.IsNullOrWhiteSpace(workingDir) ? null : workingDir,
                TargetUrl: targetUrl,
                UrlProtocol: protocol);
        }
        catch
        {
            return ShortcutMetadata.Empty;
        }
        finally
        {
            if (link is not null)
            {
                try { Marshal.ReleaseComObject(link); } catch { }
            }
        }
    }

    /// <summary>
    /// Extracts the normalized lowercase protocol prefix (e.g. "steam://", "com.epicgames.launcher://")
    /// from a URL or shortcut argument string, if present.
    /// </summary>
    public static string? ExtractUrlProtocol(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        var match = ProtocolSchemeRegex().Match(input);
        return match.Success
            ? match.Groups[1].Value.ToLowerInvariant() + "://"
            : null;
    }

    private static string? ExtractUrl(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        var match = FullUrlRegex().Match(input);
        return match.Success ? match.Value.TrimEnd('"', '\'', ',', ';') : null;
    }

    private static string ExpandSafe(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        try
        {
            return Environment.ExpandEnvironmentVariables(value);
        }
        catch
        {
            return value;
        }
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9+])([A-Za-z][A-Za-z0-9+.\-]{1,48})://", RegexOptions.CultureInvariant)]
    private static partial Regex ProtocolSchemeRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9+])[A-Za-z][A-Za-z0-9+.\-]{1,48}://[^\s""'<>]+", RegexOptions.CultureInvariant)]
    private static partial Regex FullUrlRegex();

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkComObject { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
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
    private interface IPersistFile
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
