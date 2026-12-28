namespace DeskGrid.Core.Models;

public enum ThemePreference
{
    System,
    Light,
    Dark
}

public enum BackdropPreference
{
    Acrylic,
    Mica
}

public enum BoxMode
{
    Virtual,
    FolderPortal
}

public enum BoxIconSize
{
    Small,
    Medium,
    Large
}

public enum BoxViewMode
{
    Grid,
    List
}

public enum BoxSortMode
{
    Manual,
    NameAsc,
    TypeAsc,
    DateModifiedDesc
}

public enum BoxItemKind
{
    File,
    Folder,
    Application,
    Url
}

public enum DockEdge
{
    Bottom,
    Top,
    Left,
    Right
}

public enum DockLayerMode
{
    AlwaysOnTop,
    DesktopOnly
}

public enum DropShelfPreferredEdge
{
    Auto,
    Left,
    Right
}

public sealed class DropShelfSettings
{
    public const int MinAutoCollapseDelayMs = 100;
    public const int MaxAutoCollapseDelayMs = 3000;
    public const int DefaultAutoCollapseDelayMs = 400;
    public const double MinVerticalAnchor = 0.0;
    public const double MaxVerticalAnchor = 1.0;
    public const double DefaultVerticalAnchor = 0.5;

    public bool IsEnabled { get; set; } = true;
    public DropShelfPreferredEdge PreferredEdge { get; set; } = DropShelfPreferredEdge.Auto;

    /// <summary>
    /// Normalized vertical anchor (0 = top of work area, 0.5 = center, 1 = bottom) shared by
    /// the edge trigger and the shelf; updated by dragging the expanded shelf header.
    /// </summary>
    public double VerticalAnchor { get; set; } = DefaultVerticalAnchor;

    /// <summary>
    /// When true, the collapsed Drop Shelf uses a taskbar/Dock-style translucent glass capsule
    /// that follows the dark/light theme; when false, the original solid accent pill is kept.
    /// </summary>
    public bool UseGlassPillStyle { get; set; } = false;

    public int AutoCollapseDelayMs { get; set; } = DefaultAutoCollapseDelayMs;
    public List<string> PinnedPaths { get; set; } = [];
}

public sealed class AppConfig
{
    public int SchemaVersion { get; set; } = 2;
    public bool ShowDock { get; set; } = true;
    public bool HideNativeDesktopIcons { get; set; } = false;
    public bool HasCompletedFirstRunPrompt { get; set; } = false;
    public AppearanceSettings Appearance { get; set; } = new();
    public BehaviorSettings Behavior { get; set; } = new();
    public DockConfig Dock { get; set; } = new();
    public StartMenuConfig StartMenu { get; set; } = new();
    public DropShelfSettings DropShelf { get; set; } = new();
    public List<BoxConfig> Boxes { get; set; } = [];
}

/// <summary>
/// Applications shown in the Start panel. Independent from the Dock's pinned items.
/// </summary>
public sealed class StartMenuConfig
{
    public const int MinIconSize = 20;
    public const int MaxIconSize = 44;
    public const int DefaultIconSize = 30;
    public const int MaxCategoryCount = 8;

    /// <summary>
    /// When true, the Dock Start button opens the custom Start panel.
    /// When false, it triggers the native Windows Start menu (upstream behavior).
    /// </summary>
    public bool UseCustomStartPanel { get; set; } = true;

    /// <summary>Root tile icon size in DIP (20-44, default 30). Clamped by Sanitize.</summary>
    public int IconSize { get; set; } = DefaultIconSize;

    public List<StartMenuItem> Items { get; set; } = [];

    /// <summary>
    /// User-defined categories shown as tabs next to the "Apps" tab in the Start panel.
    /// Items reference a category via <see cref="StartMenuItem.CategoryId"/>; items without
    /// a category (or with an orphaned id) are shown on the "Apps" tab.
    /// </summary>
    public List<StartMenuCategory> Categories { get; set; } = [];

    public static int ClampIconSize(int value) => Math.Clamp(value, MinIconSize, MaxIconSize);
}

public sealed class StartMenuItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string? Arguments { get; set; }
    public string? AppKey { get; set; }
    public BoxItemKind Kind { get; set; } = BoxItemKind.Application;

    /// <summary>Category tab this item belongs to; null/empty means the "Apps" tab.</summary>
    public string? CategoryId { get; set; }
}

/// <summary>
/// A user-defined Start panel category (tab). Colors are fixed by the two-tone
/// "convex" tab design (active tint vs. strip contrast), not per-category.
/// </summary>
public sealed class StartMenuCategory
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
}

public sealed class AppearanceSettings
{
    public ThemePreference Theme { get; set; } = ThemePreference.System;
    public BackdropPreference Backdrop { get; set; } = BackdropPreference.Acrylic;
    public double DefaultBoxOpacity { get; set; } = 0.35;
    public BoxIconSize DefaultIconSize { get; set; } = BoxIconSize.Medium;
}

public sealed class BehaviorSettings
{
    public bool LaunchAtStartup { get; set; } = false;
    public bool DoubleClickDesktopToToggleBoxes { get; set; } = true;
    public bool EnableGridSnap { get; set; } = true;
    public int GridSnapStep { get; set; } = 12;
    public bool BoxesVisible { get; set; } = true;
    public bool AutoRouteNewDesktopIconsToInbox { get; set; } = true;
}

public static class DockMultiMonitorModes
{
    public const string PrimaryOnly = "PrimaryOnly";
    public const string AllMonitors = "AllMonitors";
    public const string FollowMouse = "FollowMouse";

    public static string Normalize(string? mode)
    {
        if (string.Equals(mode, AllMonitors, StringComparison.OrdinalIgnoreCase))
            return AllMonitors;
        if (string.Equals(mode, FollowMouse, StringComparison.OrdinalIgnoreCase))
            return FollowMouse;
        return PrimaryOnly;
    }
}

public sealed class DockConfig
{
    public const int MinDockOffset = -500;
    public const int MaxDockOffset = 500;

    public bool Enabled { get; set; } = true;
    public DockEdge DockEdge { get; set; } = DockEdge.Bottom;
    public int DockOffsetX { get; set; } = 0;
    public int DockOffsetY { get; set; } = 0;
    public DockLayerMode LayerMode { get; set; } = DockLayerMode.AlwaysOnTop;
    public string MultiMonitorMode { get; set; } = DockMultiMonitorModes.PrimaryOnly;
    public double DockScale { get; set; } = 1.00;
    public bool EnableMagnification { get; set; } = true;
    public double MagnificationScale { get; set; } = 1.42;
    public double MagnificationRadius { get; set; } = 130.0;
    public double BaseIconSize { get; set; } = 44.0;
    public bool AutoHideOnFullscreen { get; set; } = true;
    public bool RevealDockOnBottomEdge { get; set; } = true;
    public bool AutoHideSystemTaskbar { get; set; } = false;
    public bool ShowDesktopIconsToggleButton { get; set; } = false;
    public bool ShowSystemTrayButton { get; set; } = true;
    public bool ShowDockClock { get; set; } = true;
    public bool ClockUse24Hour { get; set; } = true;
    public bool ClockShowSeconds { get; set; } = false;
    public bool ClockShowDate { get; set; } = true;
    public bool EnableWindowThumbnailPreview { get; set; } = true;
    public bool EnableWheelDesktopSwitch { get; set; } = true;
    public List<DockPinnedItem> PinnedItems { get; set; } = [];
}

public sealed class DockPinnedItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public string? Arguments { get; set; }
    public string? AppKey { get; set; }
    public BoxItemKind Kind { get; set; } = BoxItemKind.Application;
}

public sealed class BoxConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "新盒子";
    public BoxMode Mode { get; set; } = BoxMode.Virtual;
    public string? FolderPath { get; set; }
    public double Left { get; set; } = 36;
    public double Top { get; set; } = 36;
    public double Width { get; set; } = 340;
    public double Height { get; set; } = 260;
    public bool AutoFitHeight { get; set; } = false;
    public bool IsCollapsed { get; set; } = false;
    public bool IsLocked { get; set; } = false;
    public bool IsDefaultInbox { get; set; } = false;
    public BoxIconSize IconSize { get; set; } = BoxIconSize.Medium;
    public BoxViewMode ViewMode { get; set; } = BoxViewMode.Grid;
    public double Opacity { get; set; } = 0.35;
    public BoxSortMode SortMode { get; set; } = BoxSortMode.NameAsc;
    public List<VirtualBoxItemConfig> VirtualItems { get; set; } = [];
    public List<string> CustomItemOrder { get; set; } = [];
}

public sealed class VirtualBoxItemConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public BoxItemKind Kind { get; set; } = BoxItemKind.File;
}

public sealed class BoxItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public BoxItemKind Kind { get; set; } = BoxItemKind.File;
    public bool IsMissing { get; set; }
    public DateTime DateModified { get; set; }
    public string Extension { get; set; } = string.Empty;
}
