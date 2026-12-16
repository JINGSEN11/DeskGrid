using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

/// <summary>
/// Executes Windows 11 shell-level actions for Dock system entries and Control Center shortcuts.
/// </summary>
public static class SystemShellActionService
{
    private static readonly Guid ShellApplicationClsid = new("13709620-C279-11CE-A49E-444553540000");
    private static readonly Lazy<Type?> ShellApplicationType =
        new(() => Type.GetTypeFromCLSID(ShellApplicationClsid) ?? Type.GetTypeFromProgID("Shell.Application"));

    public static void OpenStartMenu()
    {
        try
        {
            NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, 0, 0);
            NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemShellActionService] OpenStartMenu failed: {ex.Message}");
        }
    }

    public static bool ToggleDesktop()
    {
        object? shellInstance = null;
        try
        {
            var shellType = ShellApplicationType.Value;
            if (shellType is not null)
            {
                shellInstance = Activator.CreateInstance(shellType);
                if (shellInstance is not null)
                {
                    shellType.InvokeMember(
                        "ToggleDesktop",
                        BindingFlags.InvokeMethod,
                        binder: null,
                        target: shellInstance,
                        args: null);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemShellActionService] Shell ToggleDesktop failed: {ex.Message}");
        }
        finally
        {
            if (shellInstance is not null && Marshal.IsComObject(shellInstance))
            {
                try { Marshal.ReleaseComObject(shellInstance); } catch { }
            }
        }

        // Fallback to Win+D shortcut if Shell COM automation is unavailable
        try
        {
            NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, 0, 0);
            NativeMethods.keybd_event(NativeMethods.VK_D, 0, 0, 0);
            NativeMethods.keybd_event(NativeMethods.VK_D, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
            NativeMethods.keybd_event(NativeMethods.VK_LWIN, 0, NativeMethods.KEYEVENTF_KEYUP, 0);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool OpenRecycleBin()
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = "shell:RecycleBinFolder",
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "shell:RecycleBinFolder",
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemShellActionService] OpenRecycleBin failed: {ex.Message}");
                return false;
            }
        }
    }

    public static bool IsRecycleBinFull()
    {
        try
        {
            var info = new NativeMethods.SHQUERYRBINFO
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.SHQUERYRBINFO>()
            };
            var hr = NativeMethods.SHQueryRecycleBin(null, ref info);
            return hr == 0 && info.i64NumItems > 0;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemShellActionService] SHQueryRecycleBin failed: {ex.Message}");
            return false;
        }
    }

    public static bool OpenAvailableNetworks() => LaunchShellUri("ms-availablenetworks:");

    public static bool OpenBluetoothSettings() => LaunchShellUri("ms-settings:bluetooth");

    public static bool OpenVolumeMixer() => LaunchShellUri("ms-settings:apps-volume");

    private static bool LaunchShellUri(string uri)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemShellActionService] Failed to launch '{uri}': {ex.Message}");
            return false;
        }
    }
}
