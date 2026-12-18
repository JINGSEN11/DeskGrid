using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using DeskGrid.Core.Services;

namespace DeskGrid.Win32.Services;

public sealed record InstalledAppEntry(string DisplayName, string TargetPath);

/// <summary>
/// Enumerates installed applications shown in the Windows Start menu (shell:AppsFolder, with a
/// Start Menu shortcut scan as fallback) for the Start panel's "add app" view.
/// </summary>
public static class InstalledAppCatalog
{
    public static IReadOnlyList<InstalledAppEntry> Enumerate()
    {
        var entries = new List<InstalledAppEntry>();
        try
        {
            EnumerateAppsFolder(entries);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[InstalledAppCatalog] AppsFolder enumeration failed: {ex.Message}");
        }

        if (entries.Count == 0)
            EnumerateStartMenuShortcuts(entries);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<InstalledAppEntry>(entries.Count);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.DisplayName) || string.IsNullOrWhiteSpace(entry.TargetPath))
                continue;

            var key = BoxManager.NormalizeTargetPathForComparison(entry.TargetPath);
            if (string.IsNullOrEmpty(key) || !seen.Add(key))
                continue;

            result.Add(entry);
        }

        result.Sort((a, b) => StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true)
            .Compare(a.DisplayName, b.DisplayName));
        return result;
    }

    private static void EnumerateAppsFolder(List<InstalledAppEntry> entries)
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null)
            return;

        object? shell = null;
        object? folder = null;
        object? items = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell is null)
                return;

            dynamic dynamicShell = shell;
            folder = dynamicShell.NameSpace("shell:AppsFolder");
            if (folder is null)
                return;

            dynamic dynamicFolder = folder;
            items = dynamicFolder.Items();
            if (items is null)
                return;

            dynamic dynamicItems = items;
            int count = dynamicItems.Count;
            for (var i = 0; i < count; i++)
            {
                object? item = null;
                try
                {
                    item = dynamicItems.Item(i);
                    if (item is null)
                        continue;

                    dynamic dynamicItem = item;
                    string name = (dynamicItem.Name as string ?? string.Empty).Trim();
                    string rawPath = (dynamicItem.Path as string ?? string.Empty).Trim();
                    var target = NormalizeShellTarget(rawPath);
                    if (string.IsNullOrEmpty(target))
                        continue;

                    entries.Add(new InstalledAppEntry(name, target));
                }
                catch
                {
                    // Skip an unreadable shell item rather than aborting the whole list
                }
                finally
                {
                    if (item is not null && Marshal.IsComObject(item))
                    {
                        try { Marshal.FinalReleaseComObject(item); } catch { }
                    }
                }
            }
        }
        finally
        {
            ReleaseCom(items);
            ReleaseCom(folder);
            ReleaseCom(shell);
        }
    }

    private static string NormalizeShellTarget(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return string.Empty;

        var trimmed = Environment.ExpandEnvironmentVariables(rawPath.Trim().Trim('"'));
        if (string.IsNullOrEmpty(trimmed))
            return string.Empty;

        // Shell item id lists such as ::{4234D49B-...}\Microsoft.WindowsCalculator_...!App
        if (trimmed.StartsWith("::", StringComparison.Ordinal))
        {
            var slash = trimmed.LastIndexOf('\\');
            if (slash >= 0 && slash + 1 < trimmed.Length)
                trimmed = trimmed[(slash + 1)..];
            else
                return string.Empty;
        }

        if (Path.IsPathRooted(trimmed) || File.Exists(trimmed))
            return BoxManager.CleanTargetPath(trimmed);

        if (trimmed.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return BoxManager.CleanTargetPath(trimmed);

        // Application User Model ID (packaged / UWP app)
        var appsFolder = UwpAppIdentity.BuildAppsFolderPath(trimmed);
        return string.IsNullOrEmpty(appsFolder) ? string.Empty : BoxManager.CleanTargetPath(appsFolder);
    }

    private static void EnumerateStartMenuShortcuts(List<InstalledAppEntry> entries)
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
                {
                    var ext = Path.GetExtension(file);
                    if (!ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var name = Path.GetFileNameWithoutExtension(file);
                    entries.Add(new InstalledAppEntry(name, file));
                }
            }
            catch
            {
                // Ignore unreadable folders
            }
        }
    }

    private static void ReleaseCom(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            try { Marshal.FinalReleaseComObject(comObject); } catch { }
        }
    }
}
