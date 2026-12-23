using System.Runtime.InteropServices;
using DeskGrid.Win32.Interop;
using Microsoft.Win32;

namespace DeskGrid.Win32.Services;

/// <summary>
/// Thin, fail-soft wrapper around DWM's undocumented live-preview entry point
/// (dwmapi.dll ordinal #113, commonly named DwmpActivateLivePreview) that mirrors the
/// Windows taskbar's Aero Peek-on-thumbnail-hover behavior. Unsupported builds or
/// failed calls silently skip the peek effect and circuit-break repeated failures.
/// </summary>
public static class DwmPeekService
{
    private const uint PeekTypeWindow = 3;
    private const string DwmRegistryKeyPath = @"Software\Microsoft\Windows\DWM";
    private const string EnableAeroPeekValueName = "EnableAeroPeek";
    private const long SettingCacheTtlMs = 5000;
    private const int CircuitBreakerFailureThreshold = 3;
    private const int HResultNotImpl = unchecked((int)0x80004001);
    private const int HResultDwmCompositionDisabled = unchecked((int)0x80263001);

    private static readonly object StateLock = new();
    private static bool _cachedAeroPeekEnabled = true;
    private static long _cachedAeroPeekAtMs = long.MinValue;
    private static volatile bool _livePreviewCircuitBroken;
    private static int _consecutiveStartFailures;
    private static nint _activeTargetHwnd;
    private static nint _activeCallingHwnd;

    [DllImport("dwmapi.dll", EntryPoint = "#113")]
    private static extern int DwmActivateLivePreview(int enable, nint targetHwnd, nint callingHwnd, uint peekType, nint extra);

    /// <summary>
    /// Returns true if the given HWND currently refers to an existing Win32 window.
    /// </summary>
    public static bool IsWindowAlive(nint hwnd) =>
        hwnd != 0 && NativeMethods.IsWindow(hwnd);

    /// <summary>
    /// Reads the user's Windows "Enable Peek" setting (HKCU\Software\Microsoft\Windows\DWM\EnableAeroPeek),
    /// cached for a short TTL to avoid repeated registry opens during rapid thumbnail hover.
    /// Missing value means enabled (Windows default).
    /// </summary>
    public static bool IsAeroPeekEnabled()
    {
        var now = Environment.TickCount64;
        lock (StateLock)
        {
            if (_cachedAeroPeekAtMs != long.MinValue && now - _cachedAeroPeekAtMs < SettingCacheTtlMs)
                return _cachedAeroPeekEnabled;
        }

        var enabled = ReadAeroPeekEnabledFromRegistry();
        lock (StateLock)
        {
            _cachedAeroPeekEnabled = enabled;
            _cachedAeroPeekAtMs = now;
        }

        return enabled;
    }

    private static bool ReadAeroPeekEnabledFromRegistry()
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
    /// When <paramref name="enable"/> is false, <paramref name="targetHwnd"/> may be 0 to cancel any active peek.
    /// </summary>
    public static bool TrySetWindowPeek(bool enable, nint targetHwnd, nint callingHwnd)
    {
        if (_livePreviewCircuitBroken)
        {
            if (!enable)
                ClearActivePeekState();
            return false;
        }

        if (enable && (targetHwnd == 0 || !NativeMethods.IsWindow(targetHwnd)))
            return false;

        try
        {
            var hr = DwmActivateLivePreview(enable ? 1 : 0, targetHwnd, callingHwnd, PeekTypeWindow, 0);
            if (hr >= 0)
            {
                lock (StateLock)
                {
                    _consecutiveStartFailures = 0;
                    if (enable)
                    {
                        _activeTargetHwnd = targetHwnd;
                        _activeCallingHwnd = callingHwnd;
                    }
                    else
                    {
                        _activeTargetHwnd = 0;
                        _activeCallingHwnd = 0;
                    }
                }

                return true;
            }

            if (enable)
            {
                if (hr is HResultNotImpl or HResultDwmCompositionDisabled)
                {
                    _livePreviewCircuitBroken = true;
                }
                else
                {
                    lock (StateLock)
                    {
                        if (++_consecutiveStartFailures >= CircuitBreakerFailureThreshold)
                            _livePreviewCircuitBroken = true;
                    }
                }
            }
            else
            {
                ClearActivePeekState();
            }

            return false;
        }
        catch (EntryPointNotFoundException)
        {
            _livePreviewCircuitBroken = true;
            ClearActivePeekState();
            return false;
        }
        catch (DllNotFoundException)
        {
            _livePreviewCircuitBroken = true;
            ClearActivePeekState();
            return false;
        }
        catch
        {
            if (!enable)
                ClearActivePeekState();
            return false;
        }
    }

    /// <summary>
    /// Process-wide safety cleanup: if any window is currently being Aero-Peeked, ends the peek
    /// immediately so crash dialogs, process exit, or unexpected teardown never leave the desktop
    /// stuck in transparent glass-outline mode.
    /// </summary>
    public static void EnsurePeekEnded()
    {
        nint target;
        nint calling;
        lock (StateLock)
        {
            target = _activeTargetHwnd;
            calling = _activeCallingHwnd;
            _activeTargetHwnd = 0;
            _activeCallingHwnd = 0;
        }

        if (target == 0 && calling == 0)
            return;

        if (!TrySetWindowPeek(enable: false, target, calling) && target != 0)
            TrySetWindowPeek(enable: false, targetHwnd: 0, callingHwnd: calling);
    }

    private static void ClearActivePeekState()
    {
        lock (StateLock)
        {
            _activeTargetHwnd = 0;
            _activeCallingHwnd = 0;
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
