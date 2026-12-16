using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeskGrid.Win32.Services;

public readonly record struct SystemBluetoothStatus(
    bool IsAvailable,
    bool IsOn,
    bool CanToggle);

/// <summary>
/// Queries and toggles Windows 10/11 system Bluetooth radio power via the native
/// Bluetooth Radio Management COM server (BthRadioMedia.dll / IMediaRadioManager),
/// with safe fallback detection via BluetoothAPIs.dll. Never throws unhandled exceptions.
/// </summary>
public sealed class SystemBluetoothService
{
    private static readonly Guid ClsidBluetoothRadioManager = new("AFD198AC-5F30-4E89-A789-5DDF60A69366");
    private static readonly Lazy<Type?> BluetoothRadioManagerType = new(() => Type.GetTypeFromCLSID(ClsidBluetoothRadioManager));

    private enum DeviceRadioState
    {
        RadioOn = 0,
        SwRadioOff = 1,
        HwRadioOff = 2,
        SwHwRadioOff = 3,
        HwRadioOnUncontrollable = 4,
        RadioInvalid = 5,
        HwRadioOffUncontrollable = 6
    }

    public SystemBluetoothStatus QueryBluetoothStatus()
    {
        if (TryQueryViaRadioManager(out var status))
            return status;

        // Fallback presence probe via BluetoothAPIs.dll if BthRadioMedia COM is unavailable
        if (TryDetectBluetoothRadioViaWin32())
            return new SystemBluetoothStatus(IsAvailable: true, IsOn: true, CanToggle: false);

        return new SystemBluetoothStatus(IsAvailable: false, IsOn: false, CanToggle: false);
    }

    public SystemBluetoothStatus SetBluetoothEnabled(bool enable)
    {
        IMediaRadioManagerCom? manager = null;
        IRadioInstanceCollectionCom? collection = null;

        try
        {
            var type = BluetoothRadioManagerType.Value;
            if (type is null)
                return QueryBluetoothStatus();

            manager = Activator.CreateInstance(type) as IMediaRadioManagerCom;
            if (manager is null)
                return QueryBluetoothStatus();

            if (manager.GetRadioInstances(out collection) != 0 || collection is null)
                return QueryBluetoothStatus();

            if (collection.GetCount(out var count) != 0 || count == 0)
                return new SystemBluetoothStatus(IsAvailable: false, IsOn: false, CanToggle: false);

            var targetState = enable ? DeviceRadioState.RadioOn : DeviceRadioState.SwRadioOff;
            for (uint i = 0; i < count; i++)
            {
                IRadioInstanceCom? instance = null;
                try
                {
                    if (collection.GetAt(i, out instance) != 0 || instance is null)
                        continue;

                    if (instance.GetRadioState(out var current) != 0)
                        continue;

                    if (IsControllableState(current))
                        instance.SetRadioState(targetState, 5);
                }
                finally
                {
                    ReleaseComQuietly(instance);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemBluetoothService] SetBluetoothEnabled({enable}) failed: {ex.Message}");
        }
        finally
        {
            ReleaseComQuietly(collection);
            ReleaseComQuietly(manager);
        }

        return QueryBluetoothStatus();
    }

    private static bool TryQueryViaRadioManager(out SystemBluetoothStatus status)
    {
        status = new SystemBluetoothStatus(false, false, false);
        IMediaRadioManagerCom? manager = null;
        IRadioInstanceCollectionCom? collection = null;

        try
        {
            var type = BluetoothRadioManagerType.Value;
            if (type is null)
                return false;

            manager = Activator.CreateInstance(type) as IMediaRadioManagerCom;
            if (manager is null)
                return false;

            if (manager.GetRadioInstances(out collection) != 0 || collection is null)
                return false;

            if (collection.GetCount(out var count) != 0)
                return false;

            if (count == 0)
            {
                status = new SystemBluetoothStatus(IsAvailable: false, IsOn: false, CanToggle: false);
                return true;
            }

            var anyValid = false;
            var anyOn = false;
            var anyControllable = false;

            for (uint i = 0; i < count; i++)
            {
                IRadioInstanceCom? instance = null;
                try
                {
                    if (collection.GetAt(i, out instance) != 0 || instance is null)
                        continue;

                    if (instance.GetRadioState(out var state) != 0)
                        continue;

                    if (state == DeviceRadioState.RadioInvalid)
                        continue;

                    anyValid = true;
                    if (state is DeviceRadioState.RadioOn or DeviceRadioState.HwRadioOnUncontrollable)
                        anyOn = true;

                    if (IsControllableState(state))
                        anyControllable = true;
                }
                finally
                {
                    ReleaseComQuietly(instance);
                }
            }

            status = new SystemBluetoothStatus(IsAvailable: anyValid, IsOn: anyOn, CanToggle: anyControllable);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemBluetoothService] RadioManager query failed: {ex.Message}");
            return false;
        }
        finally
        {
            ReleaseComQuietly(collection);
            ReleaseComQuietly(manager);
        }
    }

    private static bool IsControllableState(DeviceRadioState state) =>
        state is DeviceRadioState.RadioOn or DeviceRadioState.SwRadioOff or DeviceRadioState.HwRadioOff or DeviceRadioState.SwHwRadioOff;

    private static bool TryDetectBluetoothRadioViaWin32()
    {
        nint hFind = 0;
        nint hRadio = 0;
        try
        {
            var findParams = new BLUETOOTH_FIND_RADIO_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>()
            };
            hFind = BluetoothFindFirstRadio(ref findParams, out hRadio);
            return hFind != 0 && hRadio != 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (hRadio != 0)
                try { CloseHandle(hRadio); } catch { }
            if (hFind != 0)
                try { BluetoothFindRadioClose(hFind); } catch { }
        }
    }

    private static void ReleaseComQuietly(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
        {
            try { Marshal.ReleaseComObject(comObj); } catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_FIND_RADIO_PARAMS
    {
        public uint dwSize;
    }

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    private static extern nint BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS pbtfrp, out nint phRadio);

    [DllImport("BluetoothAPIs.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindRadioClose(nint hFind);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [ComImport]
    [Guid("6CFDCAB5-FC47-42A5-9241-074B58830E73")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMediaRadioManagerCom
    {
        [PreserveSig] int GetRadioInstances(out IRadioInstanceCollectionCom? collection);
        [PreserveSig] int OnSystemRadioStateChange(int sysRadioState, uint timeoutSec);
    }

    [ComImport]
    [Guid("E5791FAE-5665-4ABC-A8E3-9D14B7106774")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRadioInstanceCollectionCom
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out IRadioInstanceCom? instance);
    }

    [ComImport]
    [Guid("70AA1C9E-F2B4-4C61-86D3-6B9FB75FD1A1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRadioInstanceCom
    {
        [PreserveSig] int GetRadioManagerSignature(out Guid signature);
        [PreserveSig] int GetInstanceSignature([MarshalAs(UnmanagedType.BStr)] out string id);
        [PreserveSig] int GetFriendlyName(uint lcid, [MarshalAs(UnmanagedType.BStr)] out string name);
        [PreserveSig] int GetRadioState(out DeviceRadioState radioState);
        [PreserveSig] int SetRadioState(DeviceRadioState radioState, uint timeoutSec);
        [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool IsMultiComm();
        [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool IsAssociatingDevice();
    }
}
