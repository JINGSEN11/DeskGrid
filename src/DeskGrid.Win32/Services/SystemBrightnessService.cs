using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

public enum BrightnessBackendKind
{
    None,
    DdcCi,
    WmiInternal,
    DualChannel
}

public readonly record struct SystemBrightnessStatus(
    bool IsSupported,
    int Percent,
    BrightnessBackendKind Backend,
    string? WmiInstanceName = null);

public readonly record struct WmiBrightnessSample(
    bool Active,
    int CurrentBrightness,
    string? InstanceName);

/// <summary>
/// Controls display brightness across both internal laptop displays
/// (root\WMI WmiMonitorBrightness / WmiMonitorBrightnessMethods)
/// and external DDC/CI monitors (EnumDisplayMonitors + dxva2.dll).
/// Strictly exception-safe: each screen is isolated with its own try-catch and
/// physical monitor handles are always released in finally blocks.
/// </summary>
public sealed class SystemBrightnessService
{
    private static readonly Lazy<Type?> SwbemLocatorType =
        new(() => Type.GetTypeFromProgID("WbemScripting.SWbemLocator"));

    public SystemBrightnessStatus QueryAllDisplaysBrightness(nint preferredMonitorHandle = 0)
    {
        var hasWmi = false;
        var wmiPercent = 0;
        string? primaryWmiInstance = null;
        var wmiInstances = new List<string>();

        try
        {
            hasWmi = TryQueryAllWmiDisplays(out wmiPercent, out wmiInstances);
            if (wmiInstances.Count > 0)
                primaryWmiInstance = wmiInstances[0];
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemBrightnessService] WMI query failed: {ex.Message}");
        }

        var hasDdcCi = false;
        int? preferredPercent = null;
        int? firstDdcPercent = null;

        var monitors = EnumerateDisplayMonitors();
        foreach (var (hMonitor, deviceName) in monitors)
        {
            try
            {
                var hardwareToken = TryGetMonitorHardwareToken(deviceName);
                if (hasWmi && MatchesAnyWmiInstance(hardwareToken, wmiInstances))
                {
                    if (hMonitor == preferredMonitorHandle && !preferredPercent.HasValue)
                        preferredPercent = wmiPercent;
                    continue;
                }

                if (TryQueryDdcCiBrightness(hMonitor, out var ddcPercent))
                {
                    hasDdcCi = true;
                    firstDdcPercent ??= ddcPercent;
                    if (hMonitor == preferredMonitorHandle)
                        preferredPercent = ddcPercent;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemBrightnessService] DDC/CI query failed for monitor {hMonitor}: {ex.Message}");
            }
        }

        if (!hasWmi && !hasDdcCi)
            return new SystemBrightnessStatus(false, 0, BrightnessBackendKind.None);

        var resolvedPercent = preferredPercent
            ?? (hasWmi ? wmiPercent : firstDdcPercent ?? 0);

        var backend = (hasWmi, hasDdcCi) switch
        {
            (true, true) => BrightnessBackendKind.DualChannel,
            (true, false) => BrightnessBackendKind.WmiInternal,
            _ => BrightnessBackendKind.DdcCi
        };

        return new SystemBrightnessStatus(
            IsSupported: true,
            Percent: Math.Clamp(resolvedPercent, 0, 100),
            Backend: backend,
            WmiInstanceName: primaryWmiInstance);
    }

    public bool SetAllDisplaysBrightness(int percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        var wmiUpdated = false;
        List<string> updatedWmiInstances = [];

        // Channel 1: Internal laptop panel(s) via WMI (WmiMonitorBrightnessMethods.WmiSetBrightness)
        try
        {
            wmiUpdated = TrySetAllWmiBrightness(clamped, out updatedWmiInstances);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemBrightnessService] WMI SetAllDisplaysBrightness failed: {ex.Message}");
        }

        // Channel 2: External displays via EnumDisplayMonitors + dxva2.dll (DDC/CI)
        var ddcUpdated = false;
        try
        {
            ddcUpdated = TrySetAllDdcCiBrightness(clamped, updatedWmiInstances);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemBrightnessService] DDC/CI SetAllDisplaysBrightness failed: {ex.Message}");
        }

        return wmiUpdated || ddcUpdated;
    }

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
        if (preferredBackend == BrightnessBackendKind.DualChannel)
            return SetAllDisplaysBrightness(percent);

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

            return SetAllDisplaysBrightness(clamped);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemBrightnessService] SetBrightness failed: {ex.Message}");
            return false;
        }
    }

    private static List<(nint Handle, string? DeviceName)> EnumerateDisplayMonitors()
    {
        var result = new List<(nint Handle, string? DeviceName)>();
        try
        {
            NativeMethods.EnumDisplayMonitors(
                0,
                0,
                (nint hMonitor, nint _, ref NativeMethods.RECT _, nint _) =>
                {
                    if (hMonitor != 0)
                    {
                        string? deviceName = null;
                        try
                        {
                            var mi = new NativeMethods.MONITORINFOEX
                            {
                                cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>()
                            };
                            if (NativeMethods.GetMonitorInfoEx(hMonitor, ref mi) &&
                                !string.IsNullOrWhiteSpace(mi.szDevice))
                            {
                                deviceName = mi.szDevice;
                            }
                        }
                        catch
                        {
                            // Keep handle even if MONITORINFOEX lookup fails
                        }

                        result.Add((hMonitor, deviceName));
                    }

                    return true;
                },
                0);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemBrightnessService] EnumDisplayMonitors failed: {ex.Message}");
        }

        return result;
    }

    private static bool TrySetAllDdcCiBrightness(int percent, IReadOnlyCollection<string> wmiUpdatedInstances)
    {
        var updatedAny = false;
        var monitors = EnumerateDisplayMonitors();

        foreach (var (hMonitor, deviceName) in monitors)
        {
            try
            {
                if (wmiUpdatedInstances.Count > 0)
                {
                    var hardwareToken = TryGetMonitorHardwareToken(deviceName);
                    if (MatchesAnyWmiInstance(hardwareToken, wmiUpdatedInstances))
                        continue;
                }

                if (TrySetDdcCiBrightness(hMonitor, percent))
                    updatedAny = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemBrightnessService] DDC/CI set failed for monitor {hMonitor}: {ex.Message}");
            }
        }

        return updatedAny;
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

                try
                {
                    if (NativeMethods.GetMonitorBrightness(pm.hPhysicalMonitor, out var min, out var cur, out var max) &&
                        max > min)
                    {
                        var normalized = (double)(cur - min) / (max - min) * 100.0;
                        percent = (int)Math.Clamp(Math.Round(normalized), 0, 100);
                        return true;
                    }
                }
                catch
                {
                    // Continue probing remaining physical monitors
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

                try
                {
                    if (NativeMethods.GetMonitorBrightness(pm.hPhysicalMonitor, out var min, out _, out var max) &&
                        max > min)
                    {
                        var target = min + (uint)Math.Round((max - min) * (percent / 100.0));
                        target = Math.Clamp(target, min, max);
                        if (NativeMethods.SetMonitorBrightness(pm.hPhysicalMonitor, target))
                            updatedAny = true;
                    }
                }
                catch
                {
                    // Unsupported physical monitor must never block sibling monitors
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

    private static bool TryQueryAllWmiDisplays(out int firstPercent, out List<string> activeInstanceNames)
    {
        firstPercent = 0;
        activeInstanceNames = [];

        object? locator = null;
        object? services = null;
        object? instances = null;
        System.Collections.IEnumerator? enumerator = null;

        try
        {
            var locatorType = SwbemLocatorType.Value;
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

            enumerator = enumerable.GetEnumerator();
            var foundAny = false;
            while (enumerator.MoveNext())
            {
                var item = enumerator.Current;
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

                    if (!foundAny)
                    {
                        firstPercent = currentVal;
                        foundAny = true;
                    }

                    if (instanceObj is string instName && !string.IsNullOrWhiteSpace(instName))
                        activeInstanceNames.Add(instName);
                }
                catch
                {
                    // Skip broken WMI instance without blocking other instances
                }
                finally
                {
                    ReleaseComQuietly(item);
                }
            }

            return foundAny;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (enumerator is IDisposable disposableEnum)
            {
                try { disposableEnum.Dispose(); } catch { }
            }
            ReleaseComQuietly(enumerator);
            ReleaseComQuietly(instances);
            ReleaseComQuietly(services);
            ReleaseComQuietly(locator);
        }
    }

    public static bool TrySelectWmiBrightness(
        IReadOnlyList<WmiBrightnessSample>? samples,
        string? hardwareToken,
        bool allowUnmatchedFallback,
        out int percent,
        out string? matchedInstanceName)
    {
        percent = 0;
        matchedInstanceName = null;

        if (samples is null || samples.Count == 0)
            return false;

        if (!allowUnmatchedFallback && string.IsNullOrEmpty(hardwareToken))
            return false;

        int? fallbackPercent = null;
        string? fallbackInstance = null;

        foreach (var sample in samples)
        {
            if (!sample.Active)
                continue;

            var currentVal = Math.Clamp(sample.CurrentBrightness, 0, 100);
            var instName = sample.InstanceName;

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

        if (fallbackPercent.HasValue && allowUnmatchedFallback)
        {
            percent = fallbackPercent.Value;
            matchedInstanceName = fallbackInstance;
            return true;
        }

        return false;
    }

    private static bool TryQueryWmiBrightness(
        string? monitorDeviceName,
        bool allowUnmatchedFallback,
        out int percent,
        out string? matchedInstanceName)
    {
        percent = 0;
        matchedInstanceName = null;

        var hardwareToken = TryGetMonitorHardwareToken(monitorDeviceName);
        if (!allowUnmatchedFallback && string.IsNullOrEmpty(hardwareToken))
            return false;

        object? locator = null;
        object? services = null;
        object? instances = null;
        System.Collections.IEnumerator? enumerator = null;

        try
        {
            var locatorType = SwbemLocatorType.Value;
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

            var samples = new List<WmiBrightnessSample>();
            enumerator = enumerable.GetEnumerator();

            while (enumerator.MoveNext())
            {
                var item = enumerator.Current;
                if (item is null)
                    continue;

                try
                {
                    var itemType = item.GetType();
                    var activeObj = itemType.InvokeMember("Active", BindingFlags.GetProperty, null, item, null);
                    var isActive = activeObj is not bool active || active;
                    if (!isActive)
                        continue;

                    var curObj = itemType.InvokeMember("CurrentBrightness", BindingFlags.GetProperty, null, item, null);
                    var instanceObj = itemType.InvokeMember("InstanceName", BindingFlags.GetProperty, null, item, null);
                    var currentVal = Math.Clamp(Convert.ToInt32(curObj), 0, 100);
                    var instName = instanceObj as string;

                    samples.Add(new WmiBrightnessSample(isActive, currentVal, instName));
                }
                catch
                {
                    // Skip unreadable WMI instance safely
                }
                finally
                {
                    ReleaseComQuietly(item);
                }
            }

            return TrySelectWmiBrightness(
                samples,
                hardwareToken,
                allowUnmatchedFallback,
                out percent,
                out matchedInstanceName);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (enumerator is IDisposable disposableEnum)
            {
                try { disposableEnum.Dispose(); } catch { }
            }
            ReleaseComQuietly(enumerator);
            ReleaseComQuietly(instances);
            ReleaseComQuietly(services);
            ReleaseComQuietly(locator);
        }
    }

    private static bool TrySetAllWmiBrightness(int percent, out List<string> updatedInstanceNames) =>
        TrySetWmiBrightnessCore(percent, targetInstanceName: null, out updatedInstanceNames);

    private static bool TrySetWmiBrightness(int percent, string? targetInstanceName) =>
        TrySetWmiBrightnessCore(percent, targetInstanceName, out _);

    private static bool TrySetWmiBrightnessCore(
        int percent,
        string? targetInstanceName,
        out List<string> updatedInstanceNames)
    {
        updatedInstanceNames = [];
        object? locator = null;
        object? services = null;
        object? instances = null;
        System.Collections.IEnumerator? enumerator = null;

        try
        {
            var locatorType = SwbemLocatorType.Value;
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

            var clamped = Math.Clamp(percent, 0, 100);
            var applied = false;
            enumerator = enumerable.GetEnumerator();

            while (enumerator.MoveNext())
            {
                var item = enumerator.Current;
                if (item is null)
                    continue;

                try
                {
                    var itemType = item.GetType();
                    var activeObj = itemType.InvokeMember("Active", BindingFlags.GetProperty, null, item, null);
                    if (activeObj is bool active && !active)
                        continue;

                    var instName = itemType.InvokeMember("InstanceName", BindingFlags.GetProperty, null, item, null) as string;
                    if (!string.IsNullOrEmpty(targetInstanceName) &&
                        !string.Equals(instName, targetInstanceName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (TryInvokeWmiSetBrightness(item, clamped))
                    {
                        applied = true;
                        if (!string.IsNullOrWhiteSpace(instName))
                            updatedInstanceNames.Add(instName);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[SystemBrightnessService] WMI instance set failed: {ex.Message}");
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
            if (enumerator is IDisposable disposableEnum)
            {
                try { disposableEnum.Dispose(); } catch { }
            }
            ReleaseComQuietly(enumerator);
            ReleaseComQuietly(instances);
            ReleaseComQuietly(services);
            ReleaseComQuietly(locator);
        }
    }

    private static bool TryInvokeWmiSetBrightness(object item, int clampedPercent)
    {
        var itemType = item.GetType();

        // Primary path: explicit named WMI InParameters via ExecMethod_
        // WmiSetBrightness(uint32 Timeout, uint8 Brightness)
        object? methods = null;
        object? method = null;
        object? inParamsClass = null;
        object? inParams = null;
        object? props = null;
        object? timeoutProp = null;
        object? brightnessProp = null;
        object? outParams = null;
        try
        {
            methods = itemType.InvokeMember("Methods_", BindingFlags.GetProperty, null, item, null);
            if (methods is not null)
            {
                method = methods.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, methods, ["WmiSetBrightness"]);
                if (method is not null)
                {
                    inParamsClass = method.GetType().InvokeMember("InParameters", BindingFlags.GetProperty, null, method, null);
                    if (inParamsClass is not null)
                    {
                        inParams = inParamsClass.GetType().InvokeMember("SpawnInstance_", BindingFlags.InvokeMethod, null, inParamsClass, null);
                        if (inParams is not null)
                        {
                            props = inParams.GetType().InvokeMember("Properties_", BindingFlags.GetProperty, null, inParams, null);
                            if (props is not null)
                            {
                                var propsType = props.GetType();
                                timeoutProp = propsType.InvokeMember("Item", BindingFlags.InvokeMethod, null, props, ["Timeout"]);
                                brightnessProp = propsType.InvokeMember("Item", BindingFlags.InvokeMethod, null, props, ["Brightness"]);
                                if (timeoutProp is not null && brightnessProp is not null)
                                {
                                    // Parameter order: Timeout (uint32), Brightness (uint8)
                                    timeoutProp.GetType().InvokeMember("Value", BindingFlags.SetProperty, null, timeoutProp, [1]);
                                    brightnessProp.GetType().InvokeMember("Value", BindingFlags.SetProperty, null, brightnessProp, [clampedPercent]);
                                    outParams = itemType.InvokeMember("ExecMethod_", BindingFlags.InvokeMethod, null, item, ["WmiSetBrightness", inParams]);
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemBrightnessService] WMI ExecMethod_ failed, falling back to direct InvokeMember: {ex.Message}");
        }
        finally
        {
            ReleaseComQuietly(outParams);
            ReleaseComQuietly(brightnessProp);
            ReleaseComQuietly(timeoutProp);
            ReleaseComQuietly(props);
            ReleaseComQuietly(inParams);
            ReleaseComQuietly(inParamsClass);
            ReleaseComQuietly(method);
            ReleaseComQuietly(methods);
        }

        // Fallback path: direct IDispatch call with Automation-safe int (VT_I4) arguments
        // Strict parameter order: (Timeout, Brightness)
        object? directResult = null;
        try
        {
            directResult = itemType.InvokeMember(
                "WmiSetBrightness",
                BindingFlags.InvokeMethod,
                null,
                item,
                [1, clampedPercent]);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemBrightnessService] Direct WmiSetBrightness failed: {ex.Message}");
            return false;
        }
        finally
        {
            ReleaseComQuietly(directResult);
        }
    }

    private static bool MatchesAnyWmiInstance(string? hardwareToken, IReadOnlyCollection<string> wmiInstanceNames)
    {
        if (string.IsNullOrEmpty(hardwareToken) || wmiInstanceNames.Count == 0)
            return false;

        foreach (var inst in wmiInstanceNames)
        {
            if (!string.IsNullOrEmpty(inst) &&
                inst.Contains(hardwareToken, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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
