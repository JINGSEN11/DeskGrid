using DeskGrid.Core.Abstractions;
using DeskGrid.Core.Models;

namespace DeskGrid.Core.Services;

public readonly record struct SmartAutoHideToggleResult(
    bool IsEnabled,
    bool MonitorEnabled,
    bool RequestedMonitorRefresh,
    bool ShouldRestoreHiddenDocks,
    bool ShouldDeferDockHideForActiveOverlay);

/// <summary>
/// Pure coordinator for toggling Dock Smart Auto-Hide (<see cref="DockConfig.AutoHideOnFullscreen"/>)
/// from Control Center or Settings: updates config, persists changes, synchronizes
/// <see cref="IFullscreenMonitor"/>, and preserves ActiveOverlay safety so toggling ON while
/// Control Center is open never dismisses the Dock underneath the user.
/// </summary>
public static class SmartAutoHideCoordinator
{
    public const string DefaultSubtitleOnZh = "窗口重叠或全屏时隐藏";
    public const string DefaultSubtitleOffZh = "始终显示底部 Dock";

    public static bool ResolveMonitorEnabled(AppConfig? config) =>
        config is not null &&
        config.ShowDock &&
        config.Dock.Enabled &&
        config.Dock.AutoHideOnFullscreen;

    public static string ResolveSubtitle(
        bool isEnabled,
        string? localizedOnText = null,
        string? localizedOffText = null)
    {
        if (isEnabled)
            return !string.IsNullOrWhiteSpace(localizedOnText) ? localizedOnText : DefaultSubtitleOnZh;

        return !string.IsNullOrWhiteSpace(localizedOffText) ? localizedOffText : DefaultSubtitleOffZh;
    }

    public static bool ShouldDeferHideForActiveOverlay(bool shouldHideForFullscreen, bool hasActiveOverlay) =>
        shouldHideForFullscreen && hasActiveOverlay;

    public static SmartAutoHideToggleResult ApplyToggle(
        AppConfig config,
        IFullscreenMonitor fullscreenMonitor,
        IReadOnlyList<DockMonitorZone> dockZones,
        Action<AppConfig>? persistConfig,
        bool enabled,
        bool hasActiveOverlayOnTargetDock)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(fullscreenMonitor);
        ArgumentNullException.ThrowIfNull(dockZones);

        config.Dock.AutoHideOnFullscreen = enabled;
        persistConfig?.Invoke(config);

        var monitorEnabled = ResolveMonitorEnabled(config);
        fullscreenMonitor.SetEnabled(monitorEnabled);
        fullscreenMonitor.UpdateDockZones(dockZones);

        var requestedRefresh = false;
        if (monitorEnabled && dockZones.Count > 0)
        {
            fullscreenMonitor.RefreshNow();
            requestedRefresh = true;
        }

        return new SmartAutoHideToggleResult(
            IsEnabled: enabled,
            MonitorEnabled: monitorEnabled,
            RequestedMonitorRefresh: requestedRefresh,
            ShouldRestoreHiddenDocks: !enabled,
            ShouldDeferDockHideForActiveOverlay: enabled && hasActiveOverlayOnTargetDock);
    }
}
