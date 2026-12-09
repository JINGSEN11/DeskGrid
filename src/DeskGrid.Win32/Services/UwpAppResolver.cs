using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

/// <summary>
/// Resolves the real Application User Model ID (AUMID) for UWP / modern Windows apps hosted by
/// ApplicationFrameHost.exe using a dual-path strategy:
///   Path A: SHGetPropertyStoreForWindow + PKEY_AppUserModel_ID (works even when minimized/suspended).
///   Path B: EnumChildWindows (preferring Windows.UI.Core.CoreWindow with a distinct PID) +
///           OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION) + GetApplicationUserModelId.
/// All COM objects, PROPVARIANT buffers, and Win32 process handles are deterministically released.
/// </summary>
internal static class UwpAppResolver
{
    private const string CoreWindowClassName = "Windows.UI.Core.CoreWindow";
    private const uint InitialAumidBufferLength = 260;
    private const uint MaxAumidBufferLength = 4096;

    public static bool IsApplicationFrameHostWindow(nint hwnd, out uint pid)
    {
        pid = 0;
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
            return false;

        NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
        if (pid == 0)
            return false;

        var exePath = TryGetProcessImagePath(pid);
        return UwpAppIdentity.IsApplicationFrameHostPath(exePath);
    }

    public static string? TryResolveWindowAumid(nint hwnd, uint hostPid = 0)
    {
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
            return null;

        // Path A: Window property store (valid even when the UWP app is minimized or suspended).
        var fromPropertyStore = TryGetAumidFromWindowPropertyStore(hwnd);
        if (!string.IsNullOrEmpty(fromPropertyStore))
            return fromPropertyStore;

        // Path B: Enumerate child windows belonging to a different PID (e.g. CoreWindow) and query process AUMID.
        return TryGetAumidFromChildProcess(hwnd, hostPid);
    }

    internal static string? TryGetAumidFromWindowPropertyStore(nint hwnd)
    {
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
            return null;

        NativeMethods.IPropertyStore? store = null;
        try
        {
            var iid = NativeMethods.IID_IPropertyStore;
            var hr = NativeMethods.SHGetPropertyStoreForWindow(hwnd, ref iid, out store);
            if (hr != 0 || store is null)
                return null;

            var pkey = NativeMethods.PKEY_AppUserModel_ID;
            NativeMethods.PROPVARIANT propVar = default;
            try
            {
                hr = store.GetValue(ref pkey, out propVar);
                if (hr != 0)
                    return null;

                string? rawValue = propVar.vt switch
                {
                    NativeMethods.VT_LPWSTR when propVar.data1 != 0 => Marshal.PtrToStringUni(propVar.data1),
                    NativeMethods.VT_BSTR when propVar.data1 != 0 => Marshal.PtrToStringBSTR(propVar.data1),
                    _ => null
                };

                return UwpAppIdentity.TryNormalizeAumid(rawValue, out var normalized)
                    ? normalized
                    : null;
            }
            finally
            {
                _ = NativeMethods.PropVariantClear(ref propVar);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UwpAppResolver] SHGetPropertyStoreForWindow failed for hwnd 0x{hwnd:X}: {ex.Message}");
            return null;
        }
        finally
        {
            if (store is not null)
                Marshal.ReleaseComObject(store);
        }
    }

    internal static string? TryGetAumidFromChildProcess(nint hwnd, uint hostPid = 0)
    {
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
            return null;

        if (hostPid == 0)
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out hostPid);
            if (hostPid == 0)
                return null;
        }

        string? resolvedFromCoreWindow = null;
        var coreWindowPidsChecked = new HashSet<uint>();
        var fallbackChildPids = new List<uint>();
        var seenFallbackPids = new HashSet<uint>();

        NativeMethods.EnumChildWindows(hwnd, (childHwnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(childHwnd, out var childPid);
            if (childPid == 0 || childPid == hostPid)
                return true;

            var className = NativeMethods.GetWindowClassName(childHwnd);
            if (string.Equals(className, CoreWindowClassName, StringComparison.OrdinalIgnoreCase))
            {
                if (coreWindowPidsChecked.Add(childPid))
                {
                    var candidate = TryGetAumidFromProcessId(childPid);
                    if (!string.IsNullOrEmpty(candidate))
                    {
                        resolvedFromCoreWindow = candidate;
                        return false; // Stop enumeration immediately once CoreWindow AUMID is found.
                    }
                }
            }
            else if (seenFallbackPids.Add(childPid))
            {
                fallbackChildPids.Add(childPid);
            }

            return true;
        }, 0);

        if (!string.IsNullOrEmpty(resolvedFromCoreWindow))
            return resolvedFromCoreWindow;

        foreach (var childPid in fallbackChildPids)
        {
            if (coreWindowPidsChecked.Contains(childPid))
                continue;

            var candidate = TryGetAumidFromProcessId(childPid);
            if (!string.IsNullOrEmpty(candidate))
                return candidate;
        }

        return null;
    }

    internal static string? TryGetAumidFromProcessId(uint pid)
    {
        if (pid == 0)
            return null;

        var hProcess = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess == 0)
            return null;

        try
        {
            uint length = InitialAumidBufferLength;
            var buffer = new char[length];
            var result = NativeMethods.GetApplicationUserModelId(hProcess, ref length, buffer);
            if (result == NativeMethods.ERROR_INSUFFICIENT_BUFFER && length > 0 && length <= MaxAumidBufferLength)
            {
                buffer = new char[length];
                result = NativeMethods.GetApplicationUserModelId(hProcess, ref length, buffer);
            }

            if (result != NativeMethods.ERROR_SUCCESS || length == 0)
                return null;

            var charCount = (int)Math.Min(length, (uint)buffer.Length);
            while (charCount > 0 && buffer[charCount - 1] == '\0')
                charCount--;

            if (charCount <= 0)
                return null;

            var rawAumid = new string(buffer, 0, charCount);
            return UwpAppIdentity.TryNormalizeAumid(rawAumid, out var normalized)
                ? normalized
                : null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[UwpAppResolver] GetApplicationUserModelId failed for pid {pid}: {ex.Message}");
            return null;
        }
        finally
        {
            NativeMethods.CloseHandle(hProcess);
        }
    }

    private static string TryGetProcessImagePath(uint pid)
    {
        var hProcess = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess == 0)
            return string.Empty;

        try
        {
            var sb = new StringBuilder(1024);
            var size = (uint)sb.Capacity;
            return NativeMethods.QueryFullProcessImageName(hProcess, 0, sb, ref size)
                ? sb.ToString(0, (int)size)
                : string.Empty;
        }
        finally
        {
            NativeMethods.CloseHandle(hProcess);
        }
    }
}
