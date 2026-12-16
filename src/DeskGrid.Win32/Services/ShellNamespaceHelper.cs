using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

public sealed record ShellDroppedItem(
    string TargetPath,
    string? DisplayName,
    bool IsSystemShellItem);

public enum EmptyRecycleBinResult
{
    Emptied,
    AlreadyEmpty,
    Cancelled,
    Failed
}

public static class ShellNamespaceHelper
{
    private const int MinIconPx = 16;
    private const int MaxIconPx = 128;
    private const int HighResThresholdPx = 48;
    private const uint MaxCidaItemCount = 1024;
    private static readonly Guid ShellItemImageFactoryGuid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    public static BitmapSource? ExtractShellClsidIcon(string shellPath, int pixelSize = 128)
    {
        if (!SystemShellCatalog.TryNormalizeShellPath(shellPath, out var canonicalShellPath))
            return null;

        var requestedSize = pixelSize <= 0
            ? 128
            : Math.Clamp(pixelSize, MinIconPx, MaxIconPx);

        nint pidl = 0;
        try
        {
            var hr = NativeMethods.SHParseDisplayName(canonicalShellPath, 0, out pidl, 0, out _);
            if (hr != 0 || pidl == 0)
            {
                Debug.WriteLine($"[ShellNamespaceHelper] SHParseDisplayName failed for '{canonicalShellPath}' (HRESULT=0x{hr:X8}).");
                return null;
            }

            BitmapSource? icon = null;
            if (requestedSize > HighResThresholdPx)
                icon = TryExtractHighResIconFromPidl(pidl, requestedSize, canonicalShellPath);

            icon ??= TryExtractImageListIconFromPidl(pidl, requestedSize, canonicalShellPath);
            icon ??= TryExtractShGetFileInfoIconFromPidl(pidl, requestedSize, canonicalShellPath);

            if (icon is not null && icon.CanFreeze && !icon.IsFrozen)
                icon.Freeze();

            return icon;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ShellNamespaceHelper] ExtractShellClsidIcon failed for '{canonicalShellPath}': {ex}");
            return null;
        }
        finally
        {
            if (pidl != 0)
                NativeMethods.CoTaskMemFree(pidl);
        }
    }

    public static string? TryGetShellDisplayName(string shellPath)
    {
        if (!SystemShellCatalog.TryNormalizeShellPath(shellPath, out var canonicalShellPath))
            return null;

        nint pidl = 0;
        try
        {
            var hr = NativeMethods.SHParseDisplayName(canonicalShellPath, 0, out pidl, 0, out _);
            if (hr != 0 || pidl == 0)
            {
                Debug.WriteLine($"[ShellNamespaceHelper] SHParseDisplayName failed while querying display name for '{canonicalShellPath}' (HRESULT=0x{hr:X8}).");
                return null;
            }

            var displayName = TryGetNameFromPidl(pidl, NativeMethods.SIGDN.SIGDN_NORMALDISPLAY);
            if (!string.IsNullOrWhiteSpace(displayName))
                return displayName;

            var shfi = new NativeMethods.SHFILEINFO();
            var res = NativeMethods.SHGetFileInfo(
                pidl,
                0,
                ref shfi,
                (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
                NativeMethods.SHGFI_PIDL | NativeMethods.SHGFI_DISPLAYNAME);
            if (res != 0 && !string.IsNullOrWhiteSpace(shfi.szDisplayName))
                return shfi.szDisplayName.Trim();

            return null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ShellNamespaceHelper] TryGetShellDisplayName failed for '{canonicalShellPath}': {ex}");
            return null;
        }
        finally
        {
            if (pidl != 0)
                NativeMethods.CoTaskMemFree(pidl);
        }
    }

    public static IReadOnlyList<ShellDroppedItem> ParseShellIdListArray(byte[] cidaBytes)
    {
        if (cidaBytes is null || cidaBytes.Length < 12)
            return Array.Empty<ShellDroppedItem>();

        var span = cidaBytes.AsSpan();
        var cidl = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(0, 4));
        if (cidl == 0 || cidl > MaxCidaItemCount)
            return Array.Empty<ShellDroppedItem>();

        var offsetCount = (int)cidl + 1;
        var headerSize = 4 + offsetCount * 4;
        if (cidaBytes.Length < headerSize)
            return Array.Empty<ShellDroppedItem>();

        var parentOffsetRaw = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4, 4));
        if (parentOffsetRaw < (uint)headerSize || parentOffsetRaw >= (uint)cidaBytes.Length)
            return Array.Empty<ShellDroppedItem>();

        var parentOffset = (int)parentOffsetRaw;
        if (!IsValidItemIdList(span, parentOffset))
            return Array.Empty<ShellDroppedItem>();

        var childOffsets = new int[cidl];
        for (var i = 0; i < cidl; i++)
        {
            var childOffsetRaw = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(8 + i * 4, 4));
            if (childOffsetRaw < (uint)headerSize || childOffsetRaw >= (uint)cidaBytes.Length)
                return Array.Empty<ShellDroppedItem>();

            var childOffset = (int)childOffsetRaw;
            if (!IsValidItemIdList(span, childOffset))
                return Array.Empty<ShellDroppedItem>();

            childOffsets[i] = childOffset;
        }

        var results = new List<ShellDroppedItem>(childOffsets.Length);
        var handle = GCHandle.Alloc(cidaBytes, GCHandleType.Pinned);
        try
        {
            var basePtr = handle.AddrOfPinnedObject();
            var parentPtr = basePtr + parentOffset;

            foreach (var childOffset in childOffsets)
            {
                var childPtr = basePtr + childOffset;
                nint fullPidl = 0;
                try
                {
                    fullPidl = NativeMethods.ILCombine(parentPtr, childPtr);
                    if (fullPidl == 0)
                        continue;

                    var parsingName = TryGetNameFromPidl(fullPidl, NativeMethods.SIGDN.SIGDN_DESKTOPABSOLUTEPARSING);
                    if (string.IsNullOrWhiteSpace(parsingName))
                        continue;

                    var displayName = TryGetNameFromPidl(fullPidl, NativeMethods.SIGDN.SIGDN_NORMALDISPLAY);

                    if (SystemShellCatalog.TryNormalizeShellPath(parsingName, out var canonicalShellPath))
                    {
                        var resolvedDisplayName = string.IsNullOrWhiteSpace(displayName)
                            ? SystemShellCatalog.GetDefaultDisplayName(canonicalShellPath)
                            : displayName;
                        results.Add(new ShellDroppedItem(canonicalShellPath, resolvedDisplayName, IsSystemShellItem: true));
                    }
                    else if (!parsingName.StartsWith("::", StringComparison.Ordinal) &&
                             !parsingName.StartsWith("shell:::", StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(new ShellDroppedItem(
                            parsingName,
                            string.IsNullOrWhiteSpace(displayName) ? null : displayName,
                            IsSystemShellItem: false));
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[ShellNamespaceHelper] Failed to resolve PIDL item at offset {childOffset}: {ex}");
                }
                finally
                {
                    if (fullPidl != 0)
                        NativeMethods.ILFree(fullPidl);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ShellNamespaceHelper] ParseShellIdListArray failed: {ex}");
        }
        finally
        {
            if (handle.IsAllocated)
                handle.Free();
        }

        return results;
    }

    public static bool LaunchShellClsid(string shellPath)
    {
        if (!SystemShellCatalog.TryNormalizeShellPath(shellPath, out var canonicalShellPath))
            return false;

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = canonicalShellPath,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ShellNamespaceHelper] Failed to launch shell CLSID '{canonicalShellPath}': {ex}");
            return false;
        }
    }

    public static string GetDesktopFolderPath() =>
        TryGetKnownFolderPath(NativeMethods.FOLDERID_Desktop)
        ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    public static string GetDocumentsFolderPath() =>
        TryGetKnownFolderPath(NativeMethods.FOLDERID_Documents)
        ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    public static string GetDownloadsFolderPath()
    {
        var known = TryGetKnownFolderPath(NativeMethods.FOLDERID_Downloads);
        if (!string.IsNullOrWhiteSpace(known))
            return known;

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(userProfile)
            ? string.Empty
            : Path.Combine(userProfile, "Downloads");
    }

    public static string? TryGetKnownFolderPath(Guid folderId)
    {
        nint pathPtr = 0;
        try
        {
            var id = folderId;
            var hr = NativeMethods.SHGetKnownFolderPath(ref id, 0, 0, out pathPtr);
            if (hr != 0 || pathPtr == 0)
                return null;

            var value = Marshal.PtrToStringUni(pathPtr);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (pathPtr != 0)
                NativeMethods.CoTaskMemFree(pathPtr);
        }
    }

    public static string? TryResolveShortcutTarget(string lnkPath)
    {
        if (string.IsNullOrWhiteSpace(lnkPath) ||
            !lnkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(lnkPath))
        {
            return null;
        }

        NativeMethods.IShellLinkW? link = null;
        try
        {
            link = (NativeMethods.IShellLinkW)new NativeMethods.ShellLink();
            var file = (NativeMethods.IPersistFile)link;
            file.Load(lnkPath, 0);
            var sb = new StringBuilder(1024);
            link.GetPath(sb, sb.Capacity, 0, 0);
            var resolved = sb.ToString();
            return string.IsNullOrWhiteSpace(resolved) ? null : resolved;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (link is not null)
                Marshal.ReleaseComObject(link);
        }
    }

    public static EmptyRecycleBinResult EmptyRecycleBin(nint ownerHwnd = 0, bool noConfirmation = true)
    {
        try
        {
            var flags = noConfirmation ? NativeMethods.SHERB_NOCONFIRMATION : 0u;
            var hr = NativeMethods.SHEmptyRecycleBin(ownerHwnd, null, flags);
            return hr switch
            {
                0 => EmptyRecycleBinResult.Emptied,
                NativeMethods.HRESULT_E_UNEXPECTED => EmptyRecycleBinResult.AlreadyEmpty,
                NativeMethods.HRESULT_ERROR_CANCELLED => EmptyRecycleBinResult.Cancelled,
                _ => LogEmptyRecycleBinFailure(hr)
            };
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ShellNamespaceHelper] SHEmptyRecycleBin threw exception: {ex}");
            return EmptyRecycleBinResult.Failed;
        }
    }

    private static EmptyRecycleBinResult LogEmptyRecycleBinFailure(int hr)
    {
        Debug.WriteLine($"[ShellNamespaceHelper] SHEmptyRecycleBin failed with HRESULT=0x{hr:X8}.");
        return EmptyRecycleBinResult.Failed;
    }

    private static BitmapSource? TryExtractHighResIconFromPidl(nint pidl, int pixelSize, string canonicalShellPath)
    {
        NativeMethods.IShellItemImageFactory? factory = null;
        nint hBitmap = 0;
        try
        {
            var hr = NativeMethods.SHCreateItemFromIDList(pidl, ShellItemImageFactoryGuid, out factory);
            if (hr != 0 || factory is null)
            {
                Debug.WriteLine($"[ShellNamespaceHelper] SHCreateItemFromIDList failed for '{canonicalShellPath}' (HRESULT=0x{hr:X8}).");
                return null;
            }

            var size = new NativeMethods.SIZE { cx = pixelSize, cy = pixelSize };
            var flags = NativeMethods.SIIGBF.SIIGBF_RESIZETOFIT
                | NativeMethods.SIIGBF.SIIGBF_BIGGERSIZEOK
                | NativeMethods.SIIGBF.SIIGBF_ICONONLY;

            hr = factory.GetImage(size, flags, out hBitmap);
            if (hr != 0 || hBitmap == 0)
            {
                Debug.WriteLine($"[ShellNamespaceHelper] IShellItemImageFactory.GetImage failed for '{canonicalShellPath}' (HRESULT=0x{hr:X8}).");
                return null;
            }

            return IconBitmapConverter.ConvertHBitmapToBitmapSource(
                hBitmap,
                requireAlphaChannel: true,
                rejectThumbnailFrame: true,
                maxPixelSize: pixelSize);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ShellNamespaceHelper] High-res PIDL icon extraction failed for '{canonicalShellPath}': {ex}");
            return null;
        }
        finally
        {
            if (hBitmap != 0)
                NativeMethods.DeleteObject(hBitmap);

            if (factory is not null)
                Marshal.ReleaseComObject(factory);
        }
    }

    private static BitmapSource? TryExtractImageListIconFromPidl(nint pidl, int pixelSize, string canonicalShellPath)
    {
        var shfi = new NativeMethods.SHFILEINFO();
        try
        {
            var res = NativeMethods.SHGetFileInfo(
                pidl,
                0,
                ref shfi,
                (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
                NativeMethods.SHGFI_PIDL | NativeMethods.SHGFI_SYSICONINDEX);
            if (res == 0)
                return null;

            return IconBitmapConverter.TryExtractFromSystemImageList(shfi.iIcon, pixelSize);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ShellNamespaceHelper] ImageList PIDL icon extraction failed for '{canonicalShellPath}': {ex}");
            return null;
        }
    }

    private static BitmapSource? TryExtractShGetFileInfoIconFromPidl(nint pidl, int maxPixelSize, string canonicalShellPath)
    {
        var shfi = new NativeMethods.SHFILEINFO();
        try
        {
            var flags = NativeMethods.SHGFI_PIDL | NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON;
            var res = NativeMethods.SHGetFileInfo(
                pidl,
                0,
                ref shfi,
                (uint)Marshal.SizeOf<NativeMethods.SHFILEINFO>(),
                flags);
            if (res == 0 || shfi.hIcon == 0)
            {
                Debug.WriteLine($"[ShellNamespaceHelper] SHGetFileInfo(PIDL) returned no icon for '{canonicalShellPath}'.");
                return null;
            }

            return IconBitmapConverter.ConvertHIconToBitmapSource(shfi.hIcon, maxPixelSize: maxPixelSize);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ShellNamespaceHelper] SHGetFileInfo(PIDL) icon extraction failed for '{canonicalShellPath}': {ex}");
            return null;
        }
        finally
        {
            if (shfi.hIcon != 0)
                NativeMethods.DestroyIcon(shfi.hIcon);
        }
    }

    private static string? TryGetNameFromPidl(nint pidl, NativeMethods.SIGDN sigdn)
    {
        nint namePtr = 0;
        try
        {
            var hr = NativeMethods.SHGetNameFromIDList(pidl, sigdn, out namePtr);
            if (hr != 0 || namePtr == 0)
                return null;

            var value = Marshal.PtrToStringUni(namePtr);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ShellNamespaceHelper] SHGetNameFromIDList({sigdn}) failed: {ex}");
            return null;
        }
        finally
        {
            if (namePtr != 0)
                NativeMethods.CoTaskMemFree(namePtr);
        }
    }

    private static bool IsValidItemIdList(ReadOnlySpan<byte> buffer, int offset)
    {
        if (offset < 0 || offset > buffer.Length - 2)
            return false;

        var cursor = offset;
        while (cursor <= buffer.Length - 2)
        {
            var cb = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(cursor, 2));
            if (cb == 0)
                return true;

            if (cb < 2 || cb > buffer.Length - cursor)
                return false;

            cursor += cb;
        }

        return false;
    }
}
