using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

public enum BrightnessBackendKind
{
    None,
    DdcCi,
    WmiInternal
}

public readonly record struct SystemBrightnessStatus(
    bool IsSupported,
    int Percent,
    BrightnessBackendKind Backend,
    string? WmiInstanceName = null);

/// <summary>
/// Controls display brightness across both DDC/CI external monitors (dxva2.dll)
/// and internal laptop displays (root\WMI WmiMonitorBrightness / WmiMonitorBrightnessMethods).
/// Strictly exception-safe: unsupported monitors collapse cleanly with IsSupported = false.
/// </summary>
public sealed class SystemBrightnessService
{
    public SystemBrightnessStatus QueryBrightness(nint hMonitor, string? monitorDeviceName = null, bool allowUnmatchedWmiFallback = true)
    {
        try
        {
            if (hMonitor != 0 && TryQueryDdcCiBrightness(hMonitor, out var ddcPercent))
            {
                return new SystemBrightnessStatus(
                    IsSupported: true,
                    Percent: ddcPercent,
                    Backend: BrightnessBackendKind.DdcCi);
            }

            if (TryQueryWmiBrightness(monitorDeviceName, allowUnmatchedWmiFallback, out var wmiPercent, out var instanceName))
            {
                return new SystemBrightnessStatus(
                    IsSupported: true,
                    Percent: wmiPercent,
                    Backend: BrightnessBackendKind.WmiInternal,
                    WmiInstanceName: instanceName);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemBrightnessService] QueryBrightness failed: {ex.Message}");
        }

        return new SystemBrightnessStatus(false, 0, BrightnessBackendKind.None);
    }

    public bool SetBrightness(
        nint hMonitor,
        BrightnessBackendKind preferredBackend,
        int percent,
        string? wmiInstanceName = null)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        try
        {
            if (preferredBackend == BrightnessBackendKind.DdcCi && hMonitor != 0)
            {
                if (TrySetDdcCiBrightness(hMonitor, clamped))
                    return true;
            }
            else if (preferredBackend == BrightnessBackendKind.WmiInternal)
            {
                if (TrySetWmiBrightness(clamped, wmiInstanceName))
                    return true;
            }

            if (hMonitor != 0 && TrySetDdcCiBrightness(hMonitor, clamped))
                return true;

            return TrySetWmiBrightness(clamped, wmiInstanceName);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemBrightnessService] SetBrightness failed: {ex.Message}");
            return false;
        }
    }

    private static bool TryQueryDdcCiBrightness(nint hMonitor, out int percent)
    {
        percent = 0;
        if (hMonitor == 0)
            return false;

        NativeMethods.PHYSICAL_MONITOR[]? monitors = null;
        try
        {
            if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var count) || count == 0)
                return false;

            monitors = new NativeMethods.PHYSICAL_MONITOR[count];
            if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
            {
                monitors = null;
                return false;
            }

            foreach (var pm in monitors)
            {
                if (pm.hPhysicalMonitor == 0)
                    continue;

                if (NativeMethods.GetMonitorBrightness(pm.hPhysicalMonitor, out var min, out var cur, out var max) &&
                    max > min)
                {
                    var normalized = (double)(cur - min) / (max - min) * 100.0;
                    percent = (int)Math.Clamp(Math.Round(normalized), 0, 100);
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            if (monitors is not null)
            {
                try { NativeMethods.DestroyPhysicalMonitors((uint)monitors.Length, monitors); } catch { }
            }
        }

        return false;
    }

    private static bool TrySetDdcCiBrightness(nint hMonitor, int percent)
    {
        if (hMonitor == 0)
            return false;

        NativeMethods.PHYSICAL_MONITOR[]? monitors = null;
        try
        {
            if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var count) || count == 0)
                return false;

            monitors = new NativeMethods.PHYSICAL_MONITOR[count];
            if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
            {
                monitors = null;
                return false;
            }

            var updatedAny = false;
            foreach (var pm in monitors)
            {
                if (pm.hPhysicalMonitor == 0)
                    continue;

                if (NativeMethods.GetMonitorBrightness(pm.hPhysicalMonitor, out var min, out _, out var max) &&
                    max > min)
                {
                    var target = min + (uint)Math.Round((max - min) * (percent / 100.0));
                    target = Math.Clamp(target, min, max);
                    if (NativeMethods.SetMonitorBrightness(pm.hPhysicalMonitor, target))
                        updatedAny = true;
                }
            }

            return updatedAny;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (monitors is not null)
            {
                try { NativeMethods.DestroyPhysicalMonitors((uint)monitors.Length, monitors); } catch { }
            }
        }
    }

    private static bool TryQueryWmiBrightness(
        string? monitorDeviceName,
        bool allowUnmatchedFallback,
        out int percent,
        out string? matchedInstanceName)
    {
        percent = 0;
        matchedInstanceName = null;

        object? locator = null;
        object? services = null;
        object? instances = null;

        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null)
                return false;

            locator = Activator.CreateInstance(locatorType);
            if (locator is null)
                return false;

            services = locatorType.InvokeMember(
                "ConnectServer",
                BindingFlags.InvokeMethod,
                null,
                locator,
                [".", @"root\WMI"]);
            if (services is null)
                return false;

            instances = services.GetType().InvokeMember(
                "InstancesOf",
                BindingFlags.InvokeMethod,
                null,
                services,
                ["WmiMonitorBrightness"]);
            if (instances is not System.Collections.IEnumerable enumerable)
                return false;

            var hardwareToken = TryGetMonitorHardwareToken(monitorDeviceName);
            int? fallbackPercent = null;
            string? fallbackInstance = null;

            foreach (var item in enumerable)
            {
                if (item is null)
                    continue;

                try
                {
                    var itemType = item.GetType();
                    var activeObj = itemType.InvokeMember("Active", BindingFlags.GetProperty, null, item, null);
                    if (activeObj is bool active && !active)
                        continue;

                    var curObj = itemType.InvokeMember("CurrentBrightness", BindingFlags.GetProperty, null, item, null);
                    var instanceObj = itemType.InvokeMember("InstanceName", BindingFlags.GetProperty, null, item, null);
                    var currentVal = Math.Clamp(Convert.ToInt32(curObj), 0, 100);
                    var instName = instanceObj as string;

                    if (!string.IsNullOrEmpty(hardwareToken) &&
                        !string.IsNullOrEmpty(instName) &&
                        instName.Contains(hardwareToken, StringComparison.OrdinalIgnoreCase))
                    {
                        percent = currentVal;
                        matchedInstanceName = instName;
                        return true;
                    }

                    fallbackPercent ??= currentVal;
                    fallbackInstance ??= instName;
                }
                finally
                {
                    ReleaseComQuietly(item);
                }
            }

            if (fallbackPercent.HasValue && (allowUnmatchedFallback || string.IsNullOrEmpty(hardwareToken)))
            {
                percent = fallbackPercent.Value;
                matchedInstanceName = fallbackInstance;
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseComQuietly(instances);
            ReleaseComQuietly(services);
            ReleaseComQuietly(locator);
        }
    }

    private static bool TrySetWmiBrightness(int percent, string? targetInstanceName)
    {
        object? locator = null;
        object? services = null;
        object? instances = null;

        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null)
                return false;

            locator = Activator.CreateInstance(locatorType);
            if (locator is null)
                return false;

            services = locatorType.InvokeMember(
                "ConnectServer",
                BindingFlags.InvokeMethod,
                null,
                locator,
                [".", @"root\WMI"]);
            if (services is null)
                return false;

            instances = services.GetType().InvokeMember(
                "InstancesOf",
                BindingFlags.InvokeMethod,
                null,
                services,
                ["WmiMonitorBrightnessMethods"]);
            if (instances is not System.Collections.IEnumerable enumerable)
                return false;

            var targetByte = (byte)Math.Clamp(percent, 0, 100);
            var applied = false;

            foreach (var item in enumerable)
            {
                if (item is null)
                    continue;

                try
                {
                    var itemType = item.GetType();
                    var activeObj = itemType.InvokeMember("Active", BindingFlags.GetProperty, null, item, null);
                    if (activeObj is bool active && !active)
                        continue;

                    if (!string.IsNullOrEmpty(targetInstanceName))
                    {
                        var instObj = itemType.InvokeMember("InstanceName", BindingFlags.GetProperty, null, item, null) as string;
                        if (!string.Equals(instObj, targetInstanceName, StringComparison.OrdinalIgnoreCase))
                            continue;
                    }

                    // WmiSetBrightness(uint32 Timeout, uint8 Brightness)
                    itemType.InvokeMember(
                        "WmiSetBrightness",
                        BindingFlags.InvokeMethod,
                        null,
                        item,
                        [1u, targetByte]);
                    applied = true;
                }
                finally
                {
                    ReleaseComQuietly(item);
                }
            }

            return applied;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseComQuietly(instances);
            ReleaseComQuietly(services);
            ReleaseComQuietly(locator);
        }
    }

    private static string? TryGetMonitorHardwareToken(string? monitorDeviceName)
    {
        if (string.IsNullOrWhiteSpace(monitorDeviceName))
            return null;

        try
        {
            var dd = new NativeMethods.DISPLAY_DEVICE
            {
                cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>()
            };
            if (!NativeMethods.EnumDisplayDevices(monitorDeviceName, 0, ref dd, 0))
                return null;

            if (string.IsNullOrWhiteSpace(dd.DeviceID))
                return null;

            // e.g. "MONITOR\AUO403D\{4d36e96e-...}" -> "AUO403D"
            var segments = dd.DeviceID.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            return segments.Length >= 2 ? segments[1] : null;
        }
        catch
        {
            return null;
        }
    }

    private static void ReleaseComQuietly(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
        {
            try { Marshal.ReleaseComObject(comObj); } catch { }
        }
    }
}
