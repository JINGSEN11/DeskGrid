using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskGrid.Win32.Services;

public enum NetworkConnectionKind
{
    Disconnected = 0,
    Wifi = 1,
    Ethernet = 2,
    Other = 3
}

public readonly record struct SystemNetworkStatus(
    bool IsConnected,
    bool IsWifiConnected,
    NetworkConnectionKind Kind,
    string? NetworkName);

public readonly record struct WlanConnectionProbe(
    bool IsConnected,
    string? Ssid);

public readonly record struct NetworkAdapterSnapshot(
    NetworkInterfaceType InterfaceType,
    OperationalStatus OperationalStatus,
    string Name,
    string Description,
    bool HasValidIpAddress,
    bool HasGateway);

/// <summary>
/// Queries Windows Wi-Fi and active network connectivity via native WlanApi (wlanapi.dll)
/// with NetworkInterface fallback. Never throws unhandled exceptions and deterministically
/// releases all native WLAN handles and memory buffers.
/// </summary>
public sealed class SystemNetworkService
{
    private const uint WlanApiClientVersion = 2;
    private const uint ErrorSuccess = 0;
    private const int WlanInterfaceStateConnected = 1;
    private const int WlanIntfOpcodeCurrentConnection = 7;

    private static readonly string[] VirtualAdapterTokens =
    [
        "vethernet",
        "hyper-v",
        "wsl",
        "loopback",
        "virtualbox",
        "vboxnet",
        "vmware",
        "pseudo",
        "teredo",
        "isatap",
        "npcap",
        "bluetooth",
        "docker",
        "tailscale",
        "wintun",
        "tap-windows"
    ];

    private static readonly string[] WifiAdapterTokens =
    [
        "wi-fi",
        "wifi",
        "wireless",
        "wlan",
        "802.11"
    ];

    public SystemNetworkStatus QueryNetworkStatus()
    {
        WlanConnectionProbe? wlanProbe = null;
        try
        {
            wlanProbe = TryQueryWlanApi();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemNetworkService] WlanApi query failed: {ex.Message}");
        }

        IReadOnlyList<NetworkAdapterSnapshot> adapters;
        try
        {
            adapters = SnapshotNetworkAdapters();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SystemNetworkService] NetworkInterface enumeration failed: {ex.Message}");
            adapters = Array.Empty<NetworkAdapterSnapshot>();
        }

        return EvaluateStatus(wlanProbe, adapters);
    }

    public static SystemNetworkStatus EvaluateStatus(
        WlanConnectionProbe? wlanProbe,
        IReadOnlyList<NetworkAdapterSnapshot>? adapters)
    {
        if (wlanProbe is { IsConnected: true })
        {
            var ssid = string.IsNullOrWhiteSpace(wlanProbe.Value.Ssid)
                ? null
                : wlanProbe.Value.Ssid.Trim();
            return new SystemNetworkStatus(
                IsConnected: true,
                IsWifiConnected: true,
                Kind: NetworkConnectionKind.Wifi,
                NetworkName: ssid);
        }

        if (adapters is null || adapters.Count == 0)
            return new SystemNetworkStatus(false, false, NetworkConnectionKind.Disconnected, null);

        NetworkAdapterSnapshot? bestEthernet = null;
        NetworkAdapterSnapshot? bestOther = null;

        foreach (var adapter in adapters)
        {
            if (adapter.OperationalStatus != OperationalStatus.Up)
                continue;

            if (adapter.InterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            if (IsVirtualAdapter(adapter.Name, adapter.Description))
                continue;

            if (!adapter.HasValidIpAddress && !adapter.HasGateway)
                continue;

            if (IsWifiAdapter(adapter))
            {
                return new SystemNetworkStatus(
                    IsConnected: true,
                    IsWifiConnected: true,
                    Kind: NetworkConnectionKind.Wifi,
                    NetworkName: null);
            }

            if (IsEthernetAdapter(adapter.InterfaceType))
            {
                if (bestEthernet is null || (adapter.HasGateway && !bestEthernet.Value.HasGateway))
                    bestEthernet = adapter;
            }
            else if (IsCellularOrOtherConnectedAdapter(adapter.InterfaceType))
            {
                if (bestOther is null || (adapter.HasGateway && !bestOther.Value.HasGateway))
                    bestOther = adapter;
            }
        }

        if (bestEthernet is { } eth)
        {
            return new SystemNetworkStatus(
                IsConnected: true,
                IsWifiConnected: false,
                Kind: NetworkConnectionKind.Ethernet,
                NetworkName: string.IsNullOrWhiteSpace(eth.Name) ? null : eth.Name.Trim());
        }

        if (bestOther is { } other)
        {
            return new SystemNetworkStatus(
                IsConnected: true,
                IsWifiConnected: false,
                Kind: NetworkConnectionKind.Other,
                NetworkName: string.IsNullOrWhiteSpace(other.Name) ? null : other.Name.Trim());
        }

        return new SystemNetworkStatus(false, false, NetworkConnectionKind.Disconnected, null);
    }

    private static bool IsWifiAdapter(NetworkAdapterSnapshot adapter)
    {
        if (adapter.InterfaceType == NetworkInterfaceType.Wireless80211)
            return true;

        return ContainsAnyToken(adapter.Name, WifiAdapterTokens) ||
               ContainsAnyToken(adapter.Description, WifiAdapterTokens);
    }

    private static bool IsEthernetAdapter(NetworkInterfaceType type) =>
        type is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx
            or NetworkInterfaceType.Ethernet3Megabit;

    private static bool IsCellularOrOtherConnectedAdapter(NetworkInterfaceType type) =>
        type is NetworkInterfaceType.Wwanpp
            or NetworkInterfaceType.Wwanpp2
            or NetworkInterfaceType.Ppp;

    private static bool IsVirtualAdapter(string? name, string? description) =>
        ContainsAnyToken(name, VirtualAdapterTokens) ||
        ContainsAnyToken(description, VirtualAdapterTokens);

    private static bool ContainsAnyToken(string? text, string[] tokens)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        foreach (var token in tokens)
        {
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static IReadOnlyList<NetworkAdapterSnapshot> SnapshotNetworkAdapters()
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces();
        var snapshots = new List<NetworkAdapterSnapshot>(interfaces.Length);

        foreach (var nic in interfaces)
        {
            try
            {
                var status = nic.OperationalStatus;
                var type = nic.NetworkInterfaceType;
                var name = nic.Name ?? string.Empty;
                var desc = nic.Description ?? string.Empty;

                var hasValidIp = false;
                var hasGateway = false;

                if (status == OperationalStatus.Up &&
                    type is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                {
                    var ipProps = nic.GetIPProperties();
                    foreach (var gw in ipProps.GatewayAddresses)
                    {
                        if (gw.Address is not null && !IPAddress.Any.Equals(gw.Address) && !IPAddress.IPv6Any.Equals(gw.Address))
                        {
                            hasGateway = true;
                            break;
                        }
                    }

                    foreach (var unicast in ipProps.UnicastAddresses)
                    {
                        if (IsUsableUnicastAddress(unicast.Address))
                        {
                            hasValidIp = true;
                            break;
                        }
                    }
                }

                snapshots.Add(new NetworkAdapterSnapshot(type, status, name, desc, hasValidIp, hasGateway));
            }
            catch
            {
                // Skip transient or disappearing adapters
            }
        }

        return snapshots;
    }

    private static bool IsUsableUnicastAddress(IPAddress? address)
    {
        if (address is null || IPAddress.IsLoopback(address))
            return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            if (bytes.Length != 4)
                return false;

            // Exclude 0.0.0.0 and APIPA 169.254.x.x link-local addresses
            if (bytes[0] == 0)
                return false;
            if (bytes[0] == 169 && bytes[1] == 254)
                return false;

            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !address.IsIPv6LinkLocal &&
                   !address.IsIPv6Multicast &&
                   !IPAddress.IPv6None.Equals(address) &&
                   !IPAddress.IPv6Any.Equals(address);
        }

        return false;
    }

    private static WlanConnectionProbe? TryQueryWlanApi()
    {
        nint clientHandle = 0;
        nint interfaceListPtr = 0;

        try
        {
            var openResult = WlanOpenHandle(WlanApiClientVersion, 0, out _, out clientHandle);
            if (openResult != ErrorSuccess || clientHandle == 0)
                return null;

            var enumResult = WlanEnumInterfaces(clientHandle, 0, out interfaceListPtr);
            if (enumResult != ErrorSuccess || interfaceListPtr == 0)
                return null;

            var count = Marshal.ReadInt32(interfaceListPtr, 0);
            if (count <= 0)
                return new WlanConnectionProbe(IsConnected: false, Ssid: null);

            // WLAN_INTERFACE_INFO_LIST header is 8 bytes (dwNumberOfItems + dwIndex)
            var itemOffset = 8;
            var infoSize = Marshal.SizeOf<WLAN_INTERFACE_INFO>();

            for (var i = 0; i < count; i++)
            {
                var itemPtr = interfaceListPtr + itemOffset + i * infoSize;
                var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(itemPtr);
                if (info.isState != WlanInterfaceStateConnected)
                    continue;

                var ssid = TryQueryConnectedSsid(clientHandle, info.InterfaceGuid);
                return new WlanConnectionProbe(IsConnected: true, Ssid: ssid);
            }

            return new WlanConnectionProbe(IsConnected: false, Ssid: null);
        }
        finally
        {
            if (interfaceListPtr != 0)
                WlanFreeMemory(interfaceListPtr);

            if (clientHandle != 0)
                WlanCloseHandle(clientHandle, 0);
        }
    }

    private static string? TryQueryConnectedSsid(nint clientHandle, Guid interfaceGuid)
    {
        nint dataPtr = 0;
        try
        {
            var res = WlanQueryInterface(
                clientHandle,
                ref interfaceGuid,
                WlanIntfOpcodeCurrentConnection,
                0,
                out var dataSize,
                out dataPtr,
                out _);

            if (res != ErrorSuccess || dataPtr == 0)
                return null;

            // WLAN_CONNECTION_ATTRIBUTES layout:
            //   offset 0:   int isState (4)
            //   offset 4:   int wlanConnectionMode (4)
            //   offset 8:   WCHAR strProfileName[256] (512)
            //   offset 520: uint dot11Ssid.uSSIDLength (4)
            //   offset 524: byte dot11Ssid.ucSSID[32] (32)
            if (dataSize >= 556)
            {
                var ssidLen = Marshal.ReadInt32(dataPtr, 520);
                if (ssidLen > 0 && ssidLen <= 32)
                {
                    var ssidBytes = new byte[ssidLen];
                    Marshal.Copy(dataPtr + 524, ssidBytes, 0, ssidLen);
                    var decoded = Encoding.UTF8.GetString(ssidBytes).Trim('\0', ' ');
                    if (!string.IsNullOrWhiteSpace(decoded))
                        return decoded;
                }
            }

            if (dataSize >= 520)
            {
                var profileName = Marshal.PtrToStringUni(dataPtr + 8, 256)?.TrimEnd('\0').Trim();
                if (!string.IsNullOrWhiteSpace(profileName))
                    return profileName;
            }

            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (dataPtr != 0)
                WlanFreeMemory(dataPtr);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WLAN_INTERFACE_INFO
    {
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strInterfaceDescription;
        public int isState;
    }

    [DllImport("wlanapi.dll", SetLastError = false)]
    private static extern uint WlanOpenHandle(
        uint dwClientVersion,
        nint pReserved,
        out uint pdwNegotiatedVersion,
        out nint phClientHandle);

    [DllImport("wlanapi.dll", SetLastError = false)]
    private static extern uint WlanCloseHandle(
        nint hClientHandle,
        nint pReserved);

    [DllImport("wlanapi.dll", SetLastError = false)]
    private static extern uint WlanEnumInterfaces(
        nint hClientHandle,
        nint pReserved,
        out nint ppInterfaceList);

    [DllImport("wlanapi.dll", SetLastError = false)]
    private static extern uint WlanQueryInterface(
        nint hClientHandle,
        ref Guid pInterfaceGuid,
        int OpCode,
        nint pReserved,
        out uint pdwDataSize,
        out nint ppData,
        out int pWlanOpcodeValueType);

    [DllImport("wlanapi.dll", SetLastError = false)]
    private static extern void WlanFreeMemory(nint pMemory);
}
