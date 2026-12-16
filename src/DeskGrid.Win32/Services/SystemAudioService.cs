using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeskGrid.Win32.Services;

public readonly record struct SystemAudioStatus(
    bool IsAvailable,
    int VolumePercent,
    bool IsMuted);

/// <summary>
/// Master audio volume and mute controller backed by Windows CoreAudio COM APIs.
/// Designed to degrade safely on systems without an active render endpoint.
/// </summary>
public sealed class SystemAudioService
{
    private const int RenderDataFlow = 0;
    private const int ConsoleRole = 0;
    private const int MultimediaRole = 1;
    private const uint ClsCtxAll = 0x17;

    private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Lazy<Type?> MmDeviceEnumeratorType = new(() => Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator));

    public SystemAudioStatus QueryMasterAudio()
    {
        return ExecuteWithEndpoint(
            endpoint =>
            {
                var scalarHr = endpoint.GetMasterVolumeLevelScalar(out var scalar);
                var muteHr = endpoint.GetMute(out var muted);
                if (scalarHr != 0 && muteHr != 0)
                    return new SystemAudioStatus(false, 0, false);

                var percent = (int)Math.Clamp(Math.Round(scalar * 100.0f), 0, 100);
                return new SystemAudioStatus(true, percent, muted);
            },
            fallback: new SystemAudioStatus(false, 0, false));
    }

    public bool SetMasterVolume(int volumePercent, bool autoUnmuteWhenPositive = true)
    {
        var clamped = Math.Clamp(volumePercent, 0, 100);
        var scalar = clamped / 100.0f;

        return ExecuteWithEndpoint(
            endpoint =>
            {
                var ctx = Guid.Empty;
                var hr = endpoint.SetMasterVolumeLevelScalar(scalar, ref ctx);
                if (hr != 0)
                    return false;

                if (autoUnmuteWhenPositive && clamped > 0 &&
                    endpoint.GetMute(out var isMuted) == 0 && isMuted)
                {
                    endpoint.SetMute(false, ref ctx);
                }

                return true;
            },
            fallback: false);
    }

    public bool SetMute(bool muted)
    {
        return ExecuteWithEndpoint(
            endpoint =>
            {
                var ctx = Guid.Empty;
                return endpoint.SetMute(muted, ref ctx) == 0;
            },
            fallback: false);
    }

    public SystemAudioStatus ToggleMute()
    {
        return ExecuteWithEndpoint(
            endpoint =>
            {
                var currentMuted = endpoint.GetMute(out var m) == 0 && m;
                var nextMuted = !currentMuted;
                var ctx = Guid.Empty;
                endpoint.SetMute(nextMuted, ref ctx);

                var scalar = endpoint.GetMasterVolumeLevelScalar(out var s) == 0 ? s : 0f;
                var percent = (int)Math.Clamp(Math.Round(scalar * 100.0f), 0, 100);
                return new SystemAudioStatus(true, percent, nextMuted);
            },
            fallback: new SystemAudioStatus(false, 0, false));
    }

    private static T ExecuteWithEndpoint<T>(Func<IAudioEndpointVolumeCom, T> action, T fallback)
    {
        IMmDeviceEnumeratorCom? enumerator = null;
        IMmDeviceCom? device = null;
        object? endpointObj = null;

        try
        {
            var enumeratorType = MmDeviceEnumeratorType.Value;
            if (enumeratorType is null)
                return fallback;

            enumerator = Activator.CreateInstance(enumeratorType) as IMmDeviceEnumeratorCom;
            if (enumerator is null)
                return fallback;

            var hr = enumerator.GetDefaultAudioEndpoint(RenderDataFlow, MultimediaRole, out device);
            if (hr != 0 || device is null)
                hr = enumerator.GetDefaultAudioEndpoint(RenderDataFlow, ConsoleRole, out device);

            if (hr != 0 || device is null)
                return fallback;

            var iid = IidAudioEndpointVolume;
            hr = device.Activate(ref iid, ClsCtxAll, 0, out endpointObj);
            if (hr != 0 || endpointObj is not IAudioEndpointVolumeCom endpoint)
                return fallback;

            return action(endpoint);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemAudioService] CoreAudio operation failed: {ex.Message}");
            return fallback;
        }
        finally
        {
            ReleaseComQuietly(endpointObj);
            ReleaseComQuietly(device);
            ReleaseComQuietly(enumerator);
        }
    }

    private static void ReleaseComQuietly(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
        {
            try { Marshal.ReleaseComObject(comObj); } catch { }
        }
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMmDeviceEnumeratorCom
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMmDeviceCom? endpoint);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMmDeviceCom
    {
        [PreserveSig]
        int Activate(
            ref Guid iid,
            uint clsCtx,
            nint activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object? activatedInterface);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCom
    {
        [PreserveSig] int RegisterControlChangeNotify(nint notify);
        [PreserveSig] int UnregisterControlChangeNotify(nint notify);
        [PreserveSig] int GetChannelCount(out uint channelCount);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channelNumber, float levelDb, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channelNumber, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channelNumber, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channelNumber, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
