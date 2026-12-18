using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

public sealed record InstalledAppEntry(string DisplayName, string TargetPath);

/// <summary>
/// Enumerates installed applications shown in the Windows Start menu (shell:AppsFolder, with a
/// Start Menu shortcut scan as fallback) for the Start panel's "add app" view.
/// Uses SHGetKnownFolderItem + IEnumShellItems directly (no dynamic / Shell.Application COM
/// automation) on a short-lived STA thread so the DLR and Shell automation DLLs are never
/// loaded into the process and shell objects are released immediately after enumeration.
/// </summary>
public static class InstalledAppCatalog
{
    private static readonly Guid BhidEnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");

    public static IReadOnlyList<InstalledAppEntry> Enumerate(bool includeHidden = false)
    {
        var all = EnumerateAll();
        return includeHidden ? all : InstalledAppFilter.RemoveHidden(all);
    }

    private static IReadOnlyList<InstalledAppEntry> EnumerateAll()
    {
        // Shell namespace enumeration must run on an STA thread; reuse the caller's when it
        // already is an STA thread, otherwise spin up a short-lived one just for this call.
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return EnumerateOnStaThread();

        IReadOnlyList<InstalledAppEntry>? result = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = EnumerateOnStaThread();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        })
        {
            Name = "DeskGrid.InstalledAppCatalog",
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (error is not null)
            throw error;

        return result ?? [];
    }

    private static IReadOnlyList<InstalledAppEntry> EnumerateOnStaThread()
    {
        var entries = new List<InstalledAppEntry>();
        var comInitialized = false;
        try
        {
            var hrCoInit = NativeMethods.CoInitializeEx(
                0,
                NativeMethods.COINIT_APARTMENTTHREADED | NativeMethods.COINIT_DISABLE_OLE1DDE);
            comInitialized = hrCoInit >= 0;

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
        }
        finally
        {
            if (comInitialized)
            {
                try { NativeMethods.CoUninitialize(); } catch { }
            }
        }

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
        NativeMethods.IShellItem? appsFolder = null;
        NativeMethods.IEnumShellItems? enumItems = null;
        try
        {
            var rfid = NativeMethods.FOLDERID_AppsFolder;
            var iidShellItem = typeof(NativeMethods.IShellItem).GUID;
            var hr = NativeMethods.SHGetKnownFolderItem(rfid, 0, 0, iidShellItem, out appsFolder);
            if (hr != 0 || appsFolder is null)
                return;

            var bhidEnumItems = BhidEnumItems;
            var iidEnumShellItems = typeof(NativeMethods.IEnumShellItems).GUID;
            hr = appsFolder.BindToHandler(0, ref bhidEnumItems, ref iidEnumShellItems, out enumItems);
            if (hr != 0 || enumItems is null)
                return;

            while (true)
            {
                NativeMethods.IShellItem? item = null;
                try
                {
                    hr = enumItems.Next(1, out item, out var fetched);
                    if (hr != 0 || fetched == 0 || item is null)
                        break;

                    var name = GetDisplayName(item, NativeMethods.SIGDN.SIGDN_NORMALDISPLAY).Trim();
                    var rawPath = GetDisplayName(item, NativeMethods.SIGDN.SIGDN_DESKTOPABSOLUTEPARSING).Trim();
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
                    ReleaseCom(item);
                }
            }
        }
        finally
        {
            ReleaseCom(enumItems);
            ReleaseCom(appsFolder);
        }
    }

    private static string GetDisplayName(NativeMethods.IShellItem item, NativeMethods.SIGDN sigdn)
    {
        try
        {
            var hr = item.GetDisplayName(sigdn, out var value);
            return hr == 0 && value is not null ? value : string.Empty;
        }
        catch
        {
            return string.Empty;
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
