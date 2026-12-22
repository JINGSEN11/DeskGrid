using System.Runtime.InteropServices;
using DeskGrid.Win32.Interop;
using Microsoft.Win32;

namespace DeskGrid.Win32.Services;

/// <summary>
/// Thin, fail-soft wrapper around DWM's undocumented live-preview entry point
/// (dwmapi.dll ordinal #113, commonly named DwmpActivateLivePreview) that mirrors the
/// Windows taskbar's Aero Peek-on-thumbnail-hover behavior. Unsupported builds or
/// failed calls silently skip the peek effect.
/// </summary>
public static class DwmPeekService
{
    private const uint PeekTypeWindow = 3;
    private const string DwmRegistryKeyPath = @"Software\Microsoft\Windows\DWM";
    private const string EnableAeroPeekValueName = "EnableAeroPeek";

    [DllImport("dwmapi.dll", EntryPoint = "#113", SetLastError = true)]
    private static extern int DwmActivateLivePreview(int enable, nint targetHwnd, nint callingHwnd, uint peekType, nint extra);

    /// <summary>
    /// Reads the user's Windows "Enable Peek" setting (HKCU\Software\Microsoft\Windows\DWM\EnableAeroPeek).
    /// Missing value means enabled (Windows default).
    /// </summary>
    public static bool IsAeroPeekEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DwmRegistryKeyPath, writable: false);
            var value = key?.GetValue(EnableAeroPeekValueName);
            return value switch
            {
                int i => i != 0,
                long l => l != 0,
                _ => true
            };
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// Starts or stops a DWM peek of <paramref name="targetHwnd"/> (peekType 3 = window).
    /// <paramref name="callingHwnd"/> is the Dock window that should stay above the peek effect.
    /// </summary>
    public static bool TrySetWindowPeek(bool enable, nint targetHwnd, nint callingHwnd)
    {
        if (targetHwnd == 0)
            return false;

        try
        {
            var hr = DwmActivateLivePreview(enable ? 1 : 0, targetHwnd, callingHwnd, PeekTypeWindow, 0);
            return hr >= 0;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Prevents a window from fading to glass while another window is being peeked.
    /// </summary>
    public static bool TryExcludeWindowFromPeek(nint hwnd)
    {
        if (hwnd == 0)
            return false;

        try
        {
            var excluded = 1;
            return NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_EXCLUDED_FROM_PEEK, ref excluded, sizeof(int)) == 0;
        }
        catch
        {
            return false;
        }
    }
}
