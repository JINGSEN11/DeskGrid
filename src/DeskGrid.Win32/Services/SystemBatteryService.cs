using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

public readonly record struct SystemBatteryStatus(
    bool HasBattery,
    int Percent,
    bool IsCharging,
    bool IsPluggedIn);

/// <summary>
/// Queries Windows battery presence, charge percentage, and AC charging state via GetSystemPowerStatus.
/// </summary>
public static class SystemBatteryService
{
    private const byte BatteryFlagCharging = 0x08;
    private const byte BatteryFlagNoSystemBattery = 0x80;
    private const byte ByteUnknown = 0xFF;

    public static SystemBatteryStatus QueryBatteryStatus()
    {
        try
        {
            if (!NativeMethods.GetSystemPowerStatus(out var status))
                return new SystemBatteryStatus(false, 0, false, false);

            var noBattery =
                (status.BatteryFlag & BatteryFlagNoSystemBattery) != 0 ||
                status.BatteryFlag == ByteUnknown ||
                status.BatteryLifePercent > 100;

            if (noBattery)
                return new SystemBatteryStatus(false, 0, false, status.ACLineStatus == 1);

            var percent = Math.Clamp((int)status.BatteryLifePercent, 0, 100);
            var isCharging = (status.BatteryFlag & BatteryFlagCharging) != 0;
            var isPluggedIn = status.ACLineStatus == 1;
            return new SystemBatteryStatus(true, percent, isCharging, isPluggedIn);
        }
        catch
        {
            return new SystemBatteryStatus(false, 0, false, false);
        }
    }
}
