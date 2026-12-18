using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskGrid.App.Helpers;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;
using Microsoft.Win32;

namespace DeskGrid.App.Views;

/// <summary>
/// Lightweight Start panel opened from the Dock's Start button:
/// its own app grid (add / remove / drag to reorder) with search, a Run button that opens the
/// Windows Run dialog, and lock/sleep/restart/shutdown actions in the footer.
/// Uses DWM Acrylic (same chrome as ControlCenterWindow), closes on focus loss or Esc,
/// and releases its HWND once hidden so it holds no surface while idle.
/// </summary>
public partial class StartPanelWindow : Window
{
    private sealed class ThemeBrushSet
    {
        public required Brush Surface { get; init; }
        public required Brush Border { get; init; }
        public required Brush Card { get; init; }
        public required Brush CardHover { get; init; }
        public required Brush CardBorder { get; init; }
        public required Brush Input { get; init; }
        public required Brush TextPrimary { get; init; }
        public required Brush TextSecondary { get; init; }
        public required Brush Accent { get; init; }
        public required Brush Danger { get; init; }
        public required Brush DangerSoft { get; init; }
        public required Brush Remove { get; init; }
        public required Brush RemoveHalo { get; init; }
        public required Brush Ghost { get; init; }
        public required Brush GhostGlow { get; init; }
        public required Brush GhostBorder { get; init; }
        public required Brush Indicator { get; init; }
        public required Brush IndicatorGlow { get; init; }
    }

    private static readonly ThemeBrushSet DarkBrushSet = new()
    {
        Surface = CreateFrozenBrush(Color.FromArgb(0x1A, 0x14, 0x18, 0x22)),
        Border = CreateFrozenBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
        Card = CreateFrozenBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
        CardHover = CreateFrozenBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
        CardBorder = CreateFrozenBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
        Input = CreateFrozenBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
        TextPrimary = CreateFrozenBrush(Color.FromRgb(0xFA, 0xFC, 0xFF)),
        TextSecondary = CreateFrozenBrush(Color.FromArgb(0xB8, 0xE6, 0xEC, 0xF5)),
        Accent = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF)),
        Danger = CreateFrozenBrush(Color.FromRgb(0xFF, 0x8A, 0x8A)),
        DangerSoft = CreateFrozenBrush(Color.FromArgb(0x33, 0xFF, 0x8A, 0x8A)),
        Remove = CreateFrozenBrush(Color.FromRgb(0xE5, 0x48, 0x4D)),
        RemoveHalo = CreateFrozenBrush(Color.FromArgb(0x4D, 0xE5, 0x48, 0x4D)),
        Ghost = CreateFrozenBrush(Color.FromArgb(0xF0, 0x1B, 0x1F, 0x27)),
        GhostGlow = CreateFrozenBrush(Color.FromArgb(0x3D, 0x6C, 0xD4, 0xFF)),
        GhostBorder = CreateFrozenBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)),
        Indicator = CreateFrozenBrush(Color.FromRgb(0x6C, 0xD4, 0xFF)),
        IndicatorGlow = CreateFrozenBrush(Color.FromArgb(0x4D, 0x6C, 0xD4, 0xFF))
    };

    private static readonly ThemeBrushSet LightBrushSet = new()
    {
        Surface = CreateFrozenBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
        Border = CreateFrozenBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
        Card = CreateFrozenBrush(Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF)),
        CardHover = CreateFrozenBrush(Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF)),
        CardBorder = CreateFrozenBrush(Color.FromArgb(0x24, 0x0F, 0x17, 0x2A)),
        Input = CreateFrozenBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
        TextPrimary = CreateFrozenBrush(Color.FromRgb(0x11, 0x18, 0x27)),
        TextSecondary = CreateFrozenBrush(Color.FromRgb(0x4B, 0x55, 0x63)),
        Accent = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF)),
        Danger = CreateFrozenBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)),
        DangerSoft = CreateFrozenBrush(Color.FromArgb(0x1F, 0xC4, 0x2B, 0x1C)),
        Remove = CreateFrozenBrush(Color.FromRgb(0xE5, 0x48, 0x4D)),
        RemoveHalo = CreateFrozenBrush(Color.FromArgb(0x4D, 0xE5, 0x48, 0x4D)),
        Ghost = CreateFrozenBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF)),
        GhostGlow = CreateFrozenBrush(Color.FromArgb(0x2E, 0x0A, 0x84, 0xFF)),
        GhostBorder = CreateFrozenBrush(Color.FromArgb(0x33, 0x00, 0x00, 0x00)),
        Indicator = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF)),
        IndicatorGlow = CreateFrozenBrush(Color.FromArgb(0x38, 0x0A, 0x84, 0xFF))
    };

    private sealed class TileEntry
    {
        public required StartMenuItem Item { get; init; }
        public required Button Tile { get; init; }
        public required Image Icon { get; init; }
        public Button? RemoveBadge { get; init; }
        public bool IconLoaded { get; set; }
    }

    private sealed class PickerEntry
    {
        public required InstalledAppEntry App { get; init; }
        public required Button Tile { get; init; }
        public required Image Icon { get; init; }
        public required FrameworkElement CheckBadge { get; init; }
        public required string ComparisonKey { get; init; }
    }

    /// <summary>Floating copy of the dragged tile that tracks the pointer 1:1 (no easing while tracking).</summary>
    private sealed class DragGhostAdorner : Adorner
    {
        private readonly FrameworkElement _ghost;
        private Point _offset;

        public DragGhostAdorner(UIElement adornedElement, FrameworkElement ghost)
            : base(adornedElement)
        {
            _ghost = ghost;
            IsHitTestVisible = false;
            AddVisualChild(_ghost);
        }

        public void SetOffset(Point offset)
        {
            _offset = offset;
            InvalidateArrange();
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _ghost;
        protected override Size MeasureOverride(Size constraint)
        {
            _ghost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return new Size(0, 0);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _ghost.Arrange(new Rect(_offset, _ghost.DesiredSize));
            return finalSize;
        }
    }

    /// <summary>
    /// Slim vertical insertion bar shown in the gap between two tiles while reordering
    /// (mirrors the Dock's own drop indicator): muted wide glow + bright inner line.
    /// </summary>
    private sealed class DropIndicatorAdorner : Adorner
    {
        private const double IndicatorWidth = 7.0;
        private readonly Grid _visual;
        private readonly ScaleTransform _scale = new(1, 1);
        private Rect _rect;

        public DropIndicatorAdorner(UIElement adornedElement, Brush innerBrush, Brush glowBrush)
            : base(adornedElement)
        {
            _visual = new Grid
            {
                Width = IndicatorWidth,
                IsHitTestVisible = false,
                Opacity = 0,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _scale,
                Children =
                {
                    new Border
                    {
                        Width = IndicatorWidth,
                        CornerRadius = new CornerRadius(IndicatorWidth / 2.0),
                        Background = glowBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Stretch
                    },
                    new Border
                    {
                        Width = 2.5,
                        CornerRadius = new CornerRadius(1.25),
                        Background = innerBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Stretch,
                        Margin = new Thickness(0, 3, 0, 3)
                    }
                }
            };
            IsHitTestVisible = false;
            AddVisualChild(_visual);
        }

        /// <summary>
        /// Places the bar at <paramref name="rect"/> and springs it open: a new bar grows from a
        /// short pill, a bar moving to another slot pulses briefly (BackEase overshoot).
        /// </summary>
        public void ShowAt(Rect rect, bool pulse)
        {
            _rect = new Rect(rect.X, rect.Y, IndicatorWidth, rect.Height);
            var wasVisible = _visual.Opacity > 0.01;
            _visual.Opacity = 1;

            if (SystemParameters.ClientAreaAnimation)
            {
                _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _scale.ScaleX = 1;
                _scale.ScaleY = 1;

                var fromY = wasVisible && pulse ? 0.78 : 0.55;
                var fromX = wasVisible && pulse ? 0.92 : 0.7;
                var duration = TimeSpan.FromMilliseconds(wasVisible && pulse ? 180 : 210);
                _scale.BeginAnimation(
                    ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(fromY, 1.0, duration)
                    {
                        EasingFunction = new BackEase { Amplitude = 0.28, EasingMode = EasingMode.EaseOut }
                    });
                _scale.BeginAnimation(
                    ScaleTransform.ScaleXProperty,
                    new DoubleAnimation(fromX, 1.0, duration)
                    {
                        EasingFunction = new BackEase { Amplitude = 0.28, EasingMode = EasingMode.EaseOut }
                    });
            }

            InvalidateArrange();
        }

        public void Clear()
        {
            _visual.Opacity = 0;
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _visual;
        protected override Size MeasureOverride(Size constraint)
        {
            _visual.Measure(_rect.Size);
            return new Size(0, 0);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _visual.Arrange(_rect);
            return finalSize;
        }
    }

    private const int PickerChunkSize = 40;
    private const double PickerScrollLoadThreshold = 120.0;

    private readonly AppConfig _config;
    private readonly StartMenuManager _startMenuManager;
    private readonly ShellIconService _shellService;
    private readonly Action<nint> _registerExcludedHwnd;
    private readonly Action<nint> _unregisterExcludedHwnd;
    private readonly Action<DateTime>? _onDeactivatedUtc;
    private readonly Action? _onDismissed;
    private readonly Action? _requestMemoryTrim;
    private readonly List<TileEntry> _rootEntries = [];
    private readonly List<PickerEntry> _pickerEntries = [];
    private readonly List<InstalledAppEntry> _pickerFiltered = [];
    // Panel-local icon cache (cleared when leaving the picker / closing the panel); never
    // touches the shared global LRU so bulk picker icons cannot evict Dock/desktop icons.
    private readonly Dictionary<string, BitmapSource> _pickerIconCache = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<InstalledAppEntry> _allInstalledApps = [];
    private IReadOnlyList<InstalledAppEntry> _installedApps = [];
    private int _pickerMaterializedCount;
    private bool _pickerViewportFillScheduled;
    private bool _showHiddenSystemApps;
    private bool _removeMode;
    private bool _removeInProgress;

    private CancellationTokenSource? _iconCts;
    private CancellationTokenSource? _pickerIconCts;
    private readonly DockPositionGuard _positionGuard = new();
    private FrameworkElement? _anchorButton;
    private FrameworkElement? _anchorDockPill;
    private DisplayMonitorInfo? _anchorMonitor;
    private DockEdge _anchorDockEdge = DockEdge.Bottom;
    private nint _registeredHwnd;
    private bool _isClosingPermanently;
    private bool _releaseScheduled;
    private bool _dpiRepositionScheduled;
    private bool? _lastAppliedDarkTheme;
    private bool _contextMenuOpen;
    private bool _isModalOpen;
    private bool _isPickerOpen;
    private int _pickerGeneration;

    // Drag-to-reorder state (root view only)
    private TileEntry? _dragCandidate;
    private TileEntry? _dragEntry;
    private Point _dragStartPoint;
    private bool _isDragging;
    private bool _endingDrag;
    private int _dragIndex = -1;
    private int _previewFinalIndex = -1;
    private bool _previewShown;
    private Point _dragPointer;
    private Point _dragCenter0;
    private double _dragPitchX = 68.0;
    private double _dragPitchY = 74.0;
    private int _dragColumns = 1;
    private int _dragSlotCount;
    private double _dragTileWidth = 64.0;
    private double _dragTileHeight = 70.0;
    private DragGhostAdorner? _ghostAdorner;
    private DropIndicatorAdorner? _dropAdorner;
    private AdornerLayer? _dragAdornerLayer;
    private long _lastDragEndedAt;

    public bool IsPermanentlyClosed => _isClosingPermanently;

    private double CurrentIconDip =>
        StartMenuConfig.ClampIconSize(_config.StartMenu?.IconSize ?? StartMenuConfig.DefaultIconSize);

    private static double TileWidthForIcon(double iconDip) => iconDip + 34.0;

    private static double TileHeightForIcon(double iconDip) => iconDip + 40.0;

    public StartPanelWindow(
        AppConfig config,
        StartMenuManager startMenuManager,
        ShellIconService shellService,
        Action<nint> registerExcludedHwnd,
        Action<nint> unregisterExcludedHwnd,
        Action<DateTime>? onDeactivatedUtc = null,
        Action? onDismissed = null,
        Action? requestMemoryTrim = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _startMenuManager = startMenuManager ?? throw new ArgumentNullException(nameof(startMenuManager));
        _shellService = shellService ?? throw new ArgumentNullException(nameof(shellService));
        _registerExcludedHwnd = registerExcludedHwnd;
        _unregisterExcludedHwnd = unregisterExcludedHwnd;
        _onDeactivatedUtc = onDeactivatedUtc;
        _onDismissed = onDismissed;
        _requestMemoryTrim = requestMemoryTrim;

        InitializeComponent();
        ApplyThemeResources();

        SourceInitialized += OnSourceInitialized;
        Deactivated += OnWindowDeactivated;
        SizeChanged += OnWindowSizeChanged;
        Closed += OnWindowClosed;
    }

    public bool IsOpenOnDock(Window dockWindow) =>
        IsVisible &&
        _anchorButton is not null &&
        ReferenceEquals(Window.GetWindow(_anchorButton), dockWindow);

    public void OpenAnchored(
        FrameworkElement anchorButton,
        DisplayMonitorInfo monitor,
        DockEdge dockEdge,
        FrameworkElement? anchorDockPill = null)
    {
        if (_isClosingPermanently)
            return;

        _anchorButton = anchorButton;
        _anchorDockPill = anchorDockPill;
        _anchorMonitor = monitor;
        _anchorDockEdge = dockEdge;

        ApplyThemeResources();
        ShowRootView(reload: true);

        if (!IsVisible)
        {
            Opacity = 0.0;
            Show();
        }

        ApplyDwmAcrylicChrome();
        UpdateLayout();
        PositionNearDock();
        Opacity = 1.0;

        Activate();
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
    }

    public void HidePanel()
    {
        if (_contextMenuOpen || _isModalOpen)
            return;

        if (_isDragging)
            CancelDrag();

        var wasVisible = IsVisible;
        if (wasVisible)
            Hide();
        _anchorButton = null;
        _anchorDockPill = null;
        _anchorMonitor = null;
        if (wasVisible)
            _onDismissed?.Invoke();
        ScheduleSurfaceRelease();
    }

    public void SyncLiveState()
    {
        if (_isClosingPermanently)
            return;

        ApplyThemeResources();
        if (!IsVisible)
            return;

        ApplyDwmAcrylicChrome();
        if (!_isPickerOpen)
            ReloadStartItems();
    }

    public void ClosePermanently()
    {
        if (_isClosingPermanently)
            return;
        _isClosingPermanently = true;

        CancelDrag();
        CancelRootIconLoads();
        CancelPickerIconLoads();
        ReleaseVisualReferences();
        try { Close(); } catch { }
    }

    /// <summary>Drops the visual trees and item lists early so closed panels are collected promptly.</summary>
    private void ReleaseVisualReferences()
    {
        try
        {
            PinnedPanel.Children.Clear();
            PickerPanel.Children.Clear();
            PinnedPanel.UpdateLayout();
        }
        catch
        {
            // Best-effort cleanup
        }
        _rootEntries.Clear();
        _pickerEntries.Clear();
        _pickerFiltered.Clear();
        _pickerIconCache.Clear();
        _allInstalledApps = [];
        _installedApps = [];
        _pickerMaterializedCount = 0;
        _pickerViewportFillScheduled = false;
        _showHiddenSystemApps = false;
        _removeMode = false;
        _removeInProgress = false;
    }

    private void ScheduleSurfaceRelease()
    {
        if (_isClosingPermanently || _releaseScheduled)
            return;

        _releaseScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _releaseScheduled = false;
            if (!_isClosingPermanently && !IsVisible)
                ClosePermanently();
        });
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ApplyDwmAcrylicChrome();

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0 && _registeredHwnd == 0)
        {
            _registeredHwnd = hwnd;
            _registerExcludedHwnd(hwnd);
        }

        if (!_isClosingPermanently && _anchorMonitor is not null)
            PositionNearDock();
    }

    private void ApplyDwmAcrylicChrome()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
            return;

        if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: not null } source)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

        DwmBackdropService.ApplyAcrylicPopupChrome(hwnd, ThemePalette.IsDarkMode(_config.Appearance.Theme));
    }

    private void ApplyThemeResources()
    {
        var dark = ThemePalette.IsDarkMode(_config.Appearance.Theme);
        if (_lastAppliedDarkTheme == dark)
            return;

        _lastAppliedDarkTheme = dark;
        var palette = dark ? DarkBrushSet : LightBrushSet;

        Resources["SpSurfaceBrush"] = palette.Surface;
        Resources["SpBorderBrush"] = palette.Border;
        Resources["SpCardBrush"] = palette.Card;
        Resources["SpCardHoverBrush"] = palette.CardHover;
        Resources["SpCardBorderBrush"] = palette.CardBorder;
        Resources["SpInputBrush"] = palette.Input;
        Resources["SpTextPrimaryBrush"] = palette.TextPrimary;
        Resources["SpTextSecondaryBrush"] = palette.TextSecondary;
        Resources["SpAccentBrush"] = palette.Accent;
        Resources["SpDangerBrush"] = palette.Danger;
        Resources["SpDangerSoftBrush"] = palette.DangerSoft;
        Resources["SpRemoveBrush"] = palette.Remove;
        Resources["SpRemoveHaloBrush"] = palette.RemoveHalo;
        Resources["SpGhostBrush"] = palette.Ghost;
        Resources["SpGhostGlowBrush"] = palette.GhostGlow;
        Resources["SpGhostBorderBrush"] = palette.GhostBorder;
        Resources["SpIndicatorBrush"] = palette.Indicator;
        Resources["SpIndicatorGlowBrush"] = palette.IndicatorGlow;
    }

    // ===================================================================== Root view

    private void ShowRootView(bool reload)
    {
        var wasPickerOpen = _isPickerOpen;
        _isPickerOpen = false;
        CancelPickerIconLoads();
        _pickerGeneration++;
        PickerView.Visibility = Visibility.Collapsed;
        RootView.Visibility = Visibility.Visible;
        if (_pickerEntries.Count > 0 || PickerPanel.Children.Count > 0 ||
            _pickerFiltered.Count > 0 || _pickerIconCache.Count > 0 ||
            _installedApps.Count > 0 || _allInstalledApps.Count > 0)
        {
            PickerPanel.Children.Clear();
            _pickerEntries.Clear();
            _pickerFiltered.Clear();
            _pickerIconCache.Clear();
            _allInstalledApps = [];
            _installedApps = [];
            _pickerMaterializedCount = 0;
        }
        _showHiddenSystemApps = false;
        if (ShowSystemAppsToggle is not null)
        {
            ShowSystemAppsToggle.IsChecked = false;
            ShowSystemAppsToggle.ToolTip = "显示系统应用";
        }
        ResetRemoveModeState();
        if (wasPickerOpen)
            _requestMemoryTrim?.Invoke();

        if (SearchBox.Text.Length > 0)
        {
            SearchBox.Text = string.Empty; // triggers ApplyFilter
        }

        if (reload)
            ReloadStartItems();
        else
            ApplyFilter();
    }

    private void ReloadStartItems()
    {
        if (_isDragging)
            CancelDrag();

        CancelRootIconLoads();
        var cts = new CancellationTokenSource();
        _iconCts = cts;

        PinnedPanel.Children.Clear();
        _rootEntries.Clear();

        var pixelSize = ShellIconService.ComputePhysicalIconPixels(CurrentIconDip, _anchorMonitor?.SafeDpiScaleX ?? 1.0);
        foreach (var item in _startMenuManager.Items)
        {
            var (tile, iconImage, fallbackText, _, removeBadge) = BuildAppTile(item.DisplayName, isPicker: false);
            var entry = new TileEntry { Item = item, Tile = tile, Icon = iconImage, RemoveBadge = removeBadge };
            tile.Tag = entry;

            tile.Click += OnRootTileClick;
            tile.PreviewMouseLeftButtonDown += OnRootTileMouseDown;
            tile.PreviewMouseMove += OnRootTileMouseMove;
            tile.PreviewMouseLeftButtonUp += OnRootTileMouseUp;
            tile.LostMouseCapture += OnRootTileLostCapture;

            if (removeBadge is not null)
            {
                removeBadge.Tag = entry;
                removeBadge.Click += OnRemoveBadgeClick;
                removeBadge.MouseEnter += OnRemoveBadgeMouseEnter;
                removeBadge.MouseLeave += OnRemoveBadgeMouseLeave;
                removeBadge.PreviewMouseLeftButtonDown += OnRemoveBadgePreviewMouseDown;
                removeBadge.PreviewMouseLeftButtonUp += OnRemoveBadgePreviewMouseUp;
                if (_removeMode)
                {
                    removeBadge.Visibility = Visibility.Visible;
                    removeBadge.IsHitTestVisible = true;
                    removeBadge.Opacity = 1;
                    if (removeBadge.RenderTransform is ScaleTransform badgeScale)
                    {
                        badgeScale.ScaleX = 1;
                        badgeScale.ScaleY = 1;
                    }
                }
            }

            var menu = ThemePalette.CreateThemedContextMenu();
            menu.Opened += (_, _) => _contextMenuOpen = true;
            menu.Closed += (_, _) =>
            {
                _contextMenuOpen = false;
                if (!_isClosingPermanently && IsVisible && !IsActive)
                    PressDeactivation();
            };
            var removeItem = new MenuItem { Header = "从开始菜单移除" };
            removeItem.Click += (_, _) =>
            {
                _startMenuManager.RemoveItem(item.Id);
                ReloadStartItems();
            };
            menu.Items.Add(removeItem);
            tile.ContextMenu = menu;

            PinnedPanel.Children.Add(tile);
            _rootEntries.Add(entry);

            if (_shellService.TryGetCachedIconForPath(item.TargetPath, pixelSize, out var cachedIcon) && cachedIcon is not null)
            {
                iconImage.Source = cachedIcon;
                iconImage.Visibility = Visibility.Visible;
                fallbackText.Visibility = Visibility.Collapsed;
            }
            else
            {
                _ = LoadTileIconAsync(item.TargetPath, iconImage, fallbackText, pixelSize, cts.Token);
            }
        }

        ApplyFilter();
    }

    private (Button Tile, Image Icon, TextBlock Fallback, TextBlock Name, Button? RemoveBadge) BuildAppTile(string displayName, bool isPicker)
    {
        var rootIconDip = CurrentIconDip;
        var iconDip = isPicker ? Math.Max(16.0, rootIconDip - 4.0) : rootIconDip;
        var iconGridDip = iconDip + 2.0;
        var tileWidth = TileWidthForIcon(rootIconDip);
        var tileHeight = TileHeightForIcon(rootIconDip);
        var fallbackFontSize = Math.Clamp(iconDip * 0.5, 13.0, 22.0);

        var iconImage = new Image
        {
            Width = iconDip,
            Height = iconDip,
            Stretch = Stretch.Uniform,
            Visibility = Visibility.Collapsed
        };
        RenderOptions.SetBitmapScalingMode(iconImage, BitmapScalingMode.HighQuality);

        var fallbackText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(displayName) ? "?" : displayName.Trim()[..1].ToUpperInvariant(),
            FontSize = fallbackFontSize,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        fallbackText.SetResourceReference(TextBlock.ForegroundProperty, "SpTextPrimaryBrush");

        var iconGrid = new Grid { Width = iconGridDip, Height = iconGridDip };
        iconGrid.Children.Add(iconImage);
        iconGrid.Children.Add(fallbackText);

        var nameText = new TextBlock
        {
            Text = displayName,
            FontSize = 10,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 3, 0, 0)
        };
        nameText.SetResourceReference(TextBlock.ForegroundProperty, "SpTextPrimaryBrush");

        var content = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(iconGrid);
        content.Children.Add(nameText);

        Button? removeBadge = null;
        object tileContent = content;
        if (!isPicker)
        {
            var contentGrid = new Grid
            {
                Width = tileWidth - 6.0,
                Height = tileHeight - 9.0
            };
            contentGrid.Children.Add(content);

            removeBadge = new Button
            {
                Style = (Style)FindResource("SpRemoveBadgeStyle"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -5, -3, 0),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Focusable = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1, 1)
            };
            contentGrid.Children.Add(removeBadge);
            tileContent = contentGrid;
        }

        var tile = new Button
        {
            Style = (Style)FindResource("SpTileButtonStyle"),
            Width = tileWidth,
            Height = tileHeight,
            Content = tileContent,
            ToolTip = displayName
        };

        return (tile, iconImage, fallbackText, nameText, removeBadge);
    }

    private async Task LoadTileIconAsync(
        string targetPath,
        Image target,
        TextBlock fallback,
        int pixelSize,
        CancellationToken ct,
        Action? onLoaded = null)
    {
        BitmapSource? bitmap = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(targetPath))
                bitmap = await _shellService.GetIconForPathAsync(targetPath, pixelSize, ct).ConfigureAwait(false);
        }
        catch
        {
            // Unreadable shell item: keep the letter fallback
        }

        if (bitmap is null || ct.IsCancellationRequested || _isClosingPermanently)
            return;

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (ct.IsCancellationRequested || _isClosingPermanently)
                return;
            target.Source = bitmap;
            target.Visibility = Visibility.Visible;
            fallback.Visibility = Visibility.Collapsed;
            onLoaded?.Invoke();
        });
    }

    private void CancelRootIconLoads()
    {
        var cts = _iconCts;
        _iconCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    private void CancelPickerIconLoads()
    {
        var cts = _pickerIconCts;
        _pickerIconCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    private void OnRootTileClick(object sender, RoutedEventArgs e)
    {
        if (_removeMode || _removeInProgress)
            return;

        if (Environment.TickCount64 - _lastDragEndedAt < 250)
            return;

        if (sender is Button { Tag: TileEntry entry })
        {
            HidePanel();
            try
            {
                _shellService.OpenPath(entry.Item.TargetPath, entry.Item.Arguments);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"无法启动 \"{entry.Item.DisplayName}\"：{ex.Message}", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void ApplyFilter()
    {
        if (_isPickerOpen)
        {
            ApplyPickerFilter();
            return;
        }

        var query = SearchBox.Text.Trim();
        SearchPlaceholder.Text = "搜索应用...";
        SearchPlaceholder.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var visibleCount = 0;
        foreach (var entry in _rootEntries)
        {
            var match = query.Length == 0 ||
                        entry.Item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        entry.Item.TargetPath.Contains(query, StringComparison.OrdinalIgnoreCase);
            entry.Tile.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match)
                visibleCount++;
        }

        PinnedCountText.Text = _rootEntries.Count > 0
            ? (query.Length == 0 ? $"{_rootEntries.Count} 个" : $"{visibleCount} / {_rootEntries.Count} 个")
            : string.Empty;

        if (_rootEntries.Count == 0)
        {
            EmptyHint.Text = "还没有应用。点击右上角「添加」选择已安装的应用或浏览文件，也可以用鼠标拖动图标调整顺序。";
            EmptyHint.Visibility = Visibility.Visible;
        }
        else if (visibleCount == 0)
        {
            EmptyHint.Text = "没有匹配的应用。";
            EmptyHint.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyHint.Visibility = Visibility.Collapsed;
        }

        RemoveModeButton.IsEnabled = _rootEntries.Count > 0;
        if (_rootEntries.Count == 0 && _removeMode)
            ResetRemoveModeState();
    }

    // ===================================================================== Remove mode

    private void OnRemoveModeToggleClick(object sender, RoutedEventArgs e)
    {
        if (_removeInProgress)
        {
            RemoveModeButton.IsChecked = _removeMode;
            return;
        }

        SetRemoveMode(RemoveModeButton.IsChecked == true);
    }

    private void SetRemoveMode(bool active)
    {
        if (active && _rootEntries.Count == 0)
        {
            RemoveModeButton.IsChecked = false;
            return;
        }

        if (active && _isDragging)
            CancelDrag();

        var changed = _removeMode != active;
        _removeMode = active;
        RemoveModeButton.IsChecked = active;
        RemoveModeButton.ToolTip = active ? "退出移除模式" : "移除应用";

        if (!changed)
            return;

        var visibleIndex = 0;
        foreach (var entry in _rootEntries)
        {
            var badge = entry.RemoveBadge;
            if (badge is null)
                continue;

            if (active)
            {
                badge.Visibility = Visibility.Visible;
                badge.IsHitTestVisible = true;
                var delayMs = Math.Min(visibleIndex, 4) * 18;
                AnimateBadgeIn(badge, delayMs);
                if (entry.Tile.Visibility == Visibility.Visible)
                    visibleIndex++;
            }
            else
            {
                badge.IsHitTestVisible = false;
                AnimateBadgeOut(badge);
            }
        }
    }

    private void ResetRemoveModeState()
    {
        _removeMode = false;
        if (RemoveModeButton is not null)
        {
            RemoveModeButton.IsChecked = false;
            RemoveModeButton.ToolTip = "移除应用";
        }
    }

    private void OnRemoveBadgeMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is Button badge && _removeMode && badge.Visibility == Visibility.Visible)
            AnimateBadgeScale(badge, 1.12, 120);
    }

    private void OnRemoveBadgeMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is Button badge && badge.Visibility == Visibility.Visible)
            AnimateBadgeScale(badge, 1.0, 140);
    }

    private void OnRemoveBadgePreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button badge && _removeMode)
            AnimateBadgeScale(badge, 0.9, 90);
    }

    private void OnRemoveBadgePreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button badge && _removeMode)
            AnimateBadgeScale(badge, badge.IsMouseOver ? 1.12 : 1.0, 120);
    }

    private async void OnRemoveBadgeClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: TileEntry entry })
            return;
        if (!_removeMode || _removeInProgress || _isClosingPermanently || _isDragging)
            return;

        _removeInProgress = true;
        try
        {
            var tile = entry.Tile;
            if (SystemParameters.ClientAreaAnimation)
            {
                tile.RenderTransformOrigin = new Point(0.5, 0.5);
                var scale = new ScaleTransform(1, 1);
                tile.RenderTransform = scale;
                var duration = TimeSpan.FromMilliseconds(140);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.9, duration) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.9, duration) { EasingFunction = ease });
                tile.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, duration) { EasingFunction = ease });
                await Task.Delay(140);
            }

            if (_isClosingPermanently)
                return;

            var oldCenters = CaptureTileCenters();
            oldCenters.Remove(entry.Item.Id);
            _startMenuManager.RemoveItem(entry.Item.Id);
            ReloadStartItems();
            AnimateRemovedReflow(oldCenters);
        }
        finally
        {
            _removeInProgress = false;
        }
    }

    private void AnimateRemovedReflow(Dictionary<string, Point> oldCenters)
    {
        if (!SystemParameters.ClientAreaAnimation || _rootEntries.Count == 0)
            return;

        PinnedPanel.UpdateLayout();

        foreach (var entry in _rootEntries)
        {
            var tile = entry.Tile;
            if (tile.ActualWidth <= 0 || tile.ActualHeight <= 0)
                continue;
            if (!oldCenters.TryGetValue(entry.Item.Id, out var startCenter))
                continue;

            var origin = tile.TranslatePoint(new Point(0, 0), PinnedPanel);
            var endCenter = new Point(origin.X + tile.ActualWidth / 2.0, origin.Y + tile.ActualHeight / 2.0);
            var dx = startCenter.X - endCenter.X;
            var dy = startCenter.Y - endCenter.Y;
            if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5)
                continue;

            var transform = new TranslateTransform(dx, dy);
            tile.RenderTransform = transform;
            AnimateTransformTo(transform, 0, 0, 190, bounce: false, onCompleted: () =>
            {
                if (!_isDragging && ReferenceEquals(tile.RenderTransform, transform))
                    tile.RenderTransform = Transform.Identity;
            });
        }
    }

    private static ScaleTransform EnsureBadgeScale(Button badge)
    {
        if (badge.RenderTransform is ScaleTransform scale)
            return scale;

        scale = new ScaleTransform(1, 1);
        badge.RenderTransformOrigin = new Point(0.5, 0.5);
        badge.RenderTransform = scale;
        return scale;
    }

    private static void AnimateBadgeScale(Button badge, double targetScale, int durationMs)
    {
        var scale = EnsureBadgeScale(badge);
        var current = scale.ScaleX;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = current;
        scale.ScaleY = current;

        if (!SystemParameters.ClientAreaAnimation || durationMs <= 0)
        {
            scale.ScaleX = targetScale;
            scale.ScaleY = targetScale;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(durationMs);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(targetScale, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(targetScale, duration) { EasingFunction = ease });
    }

    private void AnimateBadgeIn(Button badge, int delayMs)
    {
        var scale = EnsureBadgeScale(badge);
        badge.BeginAnimation(UIElement.OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        badge.Opacity = 1;
        scale.ScaleX = 1;
        scale.ScaleY = 1;

        if (!SystemParameters.ClientAreaAnimation)
            return;

        var delay = delayMs > 0 ? TimeSpan.FromMilliseconds(delayMs) : TimeSpan.Zero;
        var duration = TimeSpan.FromMilliseconds(170);
        var scaleEase = new BackEase { Amplitude = 0.28, EasingMode = EasingMode.EaseOut };
        var fadeEase = new CubicEase { EasingMode = EasingMode.EaseOut };

        badge.Opacity = 0;
        scale.ScaleX = 0.72;
        scale.ScaleY = 0.72;

        var fade = new DoubleAnimation(0.0, 1.0, duration) { BeginTime = delay, EasingFunction = fadeEase };
        fade.Completed += (_, _) =>
        {
            if (!_removeMode || badge.Visibility != Visibility.Visible)
                return;
            badge.BeginAnimation(UIElement.OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            badge.Opacity = 1;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
        };
        badge.BeginAnimation(UIElement.OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.72, 1.0, duration) { BeginTime = delay, EasingFunction = scaleEase });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.72, 1.0, duration) { BeginTime = delay, EasingFunction = scaleEase });
    }

    private void AnimateBadgeOut(Button badge)
    {
        var scale = EnsureBadgeScale(badge);
        if (!SystemParameters.ClientAreaAnimation || badge.Visibility != Visibility.Visible)
        {
            badge.BeginAnimation(UIElement.OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            badge.Opacity = 1;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            badge.Visibility = Visibility.Collapsed;
            return;
        }

        // Sample current effective values so toggling mid-pop never jumps.
        var currentOpacity = badge.Opacity;
        var currentScale = scale.ScaleX;
        badge.BeginAnimation(UIElement.OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        badge.Opacity = currentOpacity;
        scale.ScaleX = currentScale;
        scale.ScaleY = currentScale;

        var duration = TimeSpan.FromMilliseconds(120);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(0.0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_removeMode || badge.Visibility != Visibility.Visible)
                return;
            badge.BeginAnimation(UIElement.OpacityProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            badge.Opacity = 1;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            badge.Visibility = Visibility.Collapsed;
        };
        badge.BeginAnimation(UIElement.OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.82, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.82, duration) { EasingFunction = ease });
    }

    // ===================================================================== Drag to reorder

    private void OnRootTileMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_isPickerOpen || _isDragging || _removeMode || _removeInProgress)
            return;

        // Reordering is disabled while a search filter is active (indices would be ambiguous)
        if (SearchBox.Text.Trim().Length > 0)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
            return;

        if (sender is Button { Tag: TileEntry entry })
        {
            _dragCandidate = entry;
            _dragStartPoint = e.GetPosition(PinnedPanel);
        }
    }

    private void OnRootTileMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidate is null)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragCandidate = null;
            return;
        }

        var position = e.GetPosition(PinnedPanel);
        if (!_isDragging)
        {
            var dx = Math.Abs(position.X - _dragStartPoint.X);
            var dy = Math.Abs(position.Y - _dragStartPoint.Y);
            if (dx < 6 && dy < 6)
                return;

            BeginDrag(_dragCandidate, position);
        }

        UpdateDrag(position);
        e.Handled = true;
    }

    private void OnRootTileMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        if (!_isDragging)
            return;

        e.Handled = true;
        EndDrag(commit: true);
    }

    private void OnRootTileLostCapture(object sender, MouseEventArgs e)
    {
        if (_isDragging && !_endingDrag)
            CancelDrag();
        _dragCandidate = null;
    }

    private void BeginDrag(TileEntry entry, Point pointer)
    {
        var index = _rootEntries.IndexOf(entry);
        if (index < 0)
            return;

        // Measure the resting grid once: the pointer is mapped to slot indices, never to the
        // (possibly mid-flight) visual positions of shifting tiles.
        var centers = new List<Point>(_rootEntries.Count);
        var tileWidth = entry.Tile.ActualWidth > 0 ? entry.Tile.ActualWidth : TileWidthForIcon(CurrentIconDip);
        var tileHeight = entry.Tile.ActualHeight > 0 ? entry.Tile.ActualHeight : TileHeightForIcon(CurrentIconDip);
        foreach (var candidate in _rootEntries)
        {
            var tile = candidate.Tile;
            if (tile.Visibility != Visibility.Visible || tile.ActualWidth <= 0 || tile.ActualHeight <= 0)
                continue;
            tileWidth = tile.ActualWidth;
            tileHeight = tile.ActualHeight;
            centers.Add(tile.TranslatePoint(new Point(tileWidth / 2.0, tileHeight / 2.0), PinnedPanel));
        }

        if (centers.Count == 0)
            return;

        _dragSlotCount = centers.Count;
        _dragTileWidth = tileWidth;
        _dragTileHeight = tileHeight;
        _dragCenter0 = centers[0];

        var firstY = centers[0].Y;
        var columns = 0;
        while (columns < centers.Count && Math.Abs(centers[columns].Y - firstY) <= 4.0)
            columns++;
        _dragColumns = Math.Max(1, columns);
        _dragPitchY = columns < centers.Count
            ? Math.Max(1.0, centers[columns].Y - firstY)
            : tileHeight + 4.0;
        _dragPitchX = columns >= 2
            ? Math.Max(1.0, centers[1].X - centers[0].X)
            : tileWidth + 4.0;

        _dragEntry = entry;
        _dragIndex = index;
        _previewFinalIndex = index;
        _previewShown = false;
        _dragPointer = pointer;
        _isDragging = true;
        entry.Tile.Opacity = 0.25;

        _dragAdornerLayer = AdornerLayer.GetAdornerLayer(PinnedPanel);
        if (_dragAdornerLayer is not null)
        {
            _ghostAdorner = new DragGhostAdorner(PinnedPanel, BuildGhost(entry));
            _dragAdornerLayer.Add(_ghostAdorner);

            var inner = (Brush)FindResource("SpIndicatorBrush");
            var glow = (Brush)FindResource("SpIndicatorGlowBrush");
            _dropAdorner = new DropIndicatorAdorner(PinnedPanel, inner, glow);
            _dragAdornerLayer.Add(_dropAdorner);
        }

        entry.Tile.CaptureMouse();
        UpdateDrag(pointer);
    }

    /// <summary>
    /// Floating copy of the dragged icon with a layered "liquid glass" look: soft accent glow,
    /// translucent body, top specular sheen and a bright rim (no expensive blur effect, so it
    /// costs no extra off-screen render targets). Springs up slightly when picked.
    /// </summary>
    private FrameworkElement BuildGhost(TileEntry entry)
    {
        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var iconDip = CurrentIconDip;
        var tileWidth = TileWidthForIcon(iconDip);
        var tileHeight = TileHeightForIcon(iconDip);

        var iconGrid = new Grid { Width = iconDip + 2.0, Height = iconDip + 2.0, HorizontalAlignment = HorizontalAlignment.Center };
        if (entry.Icon.Source is ImageSource source)
        {
            iconGrid.Children.Add(new Image
            {
                Source = source,
                Width = iconDip,
                Height = iconDip,
                Stretch = Stretch.Uniform
            });
        }
        else
        {
            var letter = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(entry.Item.DisplayName) ? "?" : entry.Item.DisplayName.Trim()[..1].ToUpperInvariant(),
                FontSize = Math.Clamp(iconDip * 0.5, 13.0, 22.0),
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource("SpTextPrimaryBrush")
            };
            iconGrid.Children.Add(letter);
        }

        var name = new TextBlock
        {
            Text = entry.Item.DisplayName,
            FontSize = 10,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 3, 0, 0),
            Foreground = (Brush)FindResource("SpTextPrimaryBrush")
        };
        stack.Children.Add(iconGrid);
        stack.Children.Add(name);

        var sheenBrush = new LinearGradientBrush(
            Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF),
            Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
            90.0);
        sheenBrush.Freeze();

        var root = new Grid
        {
            Width = tileWidth,
            Height = tileHeight,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        var scale = new ScaleTransform(0.98, 0.98);
        root.RenderTransform = scale;

        // Outer liquid glow + glass body + top sheen + accent rim
        root.Children.Add(new Border
        {
            Margin = new Thickness(-5),
            CornerRadius = new CornerRadius(12),
            Background = (Brush)FindResource("SpGhostGlowBrush")
        });
        root.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("SpGhostBrush"),
            BorderBrush = (Brush)FindResource("SpGhostBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = stack
        });
        root.Children.Add(new Border
        {
            Height = iconDip,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(8, 8, 2, 2),
            Margin = new Thickness(1, 1, 1, 0),
            Background = sheenBrush
        });
        root.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderBrush = (Brush)FindResource("SpAccentBrush"),
            BorderThickness = new Thickness(1),
            Opacity = 0.85
        });

        if (SystemParameters.ClientAreaAnimation)
        {
            var duration = TimeSpan.FromMilliseconds(170);
            var easeX = new BackEase { Amplitude = 0.16, EasingMode = EasingMode.EaseOut };
            var easeY = new BackEase { Amplitude = 0.16, EasingMode = EasingMode.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.04, duration) { EasingFunction = easeX });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.04, duration) { EasingFunction = easeY });
        }
        else
        {
            scale.ScaleX = 1.04;
            scale.ScaleY = 1.04;
        }

        return root;
    }

    private void UpdateDrag(Point pointer)
    {
        if (!_isDragging || _dragEntry is null)
            return;

        _dragPointer = pointer;
        _ghostAdorner?.SetOffset(new Point(pointer.X - _dragTileWidth / 2.0, pointer.Y - _dragTileHeight / 2.0));

        var finalIndex = ComputeFinalIndex(pointer);
        if (finalIndex != _previewFinalIndex)
            RetargetPreview(finalIndex);
    }

    /// <summary>
    /// Maps the pointer to the slot the dragged tile would occupy after the move:
    /// nearest row by vertical centre, then insertion before/after tiles by their centre X.
    /// </summary>
    private int ComputeFinalIndex(Point pointer)
    {
        if (_dragSlotCount <= 1 || _dragColumns <= 0)
            return _dragIndex;

        var rows = (_dragSlotCount + _dragColumns - 1) / _dragColumns;
        var row = (int)Math.Round((pointer.Y - _dragCenter0.Y) / Math.Max(1.0, _dragPitchY));
        row = Math.Clamp(row, 0, rows - 1);

        var rowStart = row * _dragColumns;
        var rowCount = Math.Min(_dragColumns, _dragSlotCount - rowStart);
        var slotInRow = 0;
        while (slotInRow < rowCount &&
               pointer.X > _dragCenter0.X + slotInRow * _dragPitchX)
        {
            slotInRow++;
        }

        var insertion = rowStart + slotInRow; // 0..Count
        var finalIndex = insertion > _dragIndex ? insertion - 1 : insertion;
        return Math.Clamp(finalIndex, 0, _dragSlotCount - 1);
    }

    private Point SlotCenter(int index)
    {
        if (_dragColumns <= 0 || _dragSlotCount <= 0)
            return _dragCenter0;

        var col = index % _dragColumns;
        var row = index / _dragColumns;
        return new Point(
            _dragCenter0.X + col * _dragPitchX,
            _dragCenter0.Y + row * _dragPitchY);
    }

    /// <summary>
    /// Live preview: tiles between the source and destination slide one slot over with a
    /// springy BackEase overshoot ("duang"), opening an empty slot at the destination;
    /// the accent capsule sits in that gap. Moving back retracts them smoothly.
    /// </summary>
    private void RetargetPreview(int finalIndex)
    {
        if (_dragEntry is null)
            return;

        _previewFinalIndex = finalIndex;
        var oldIndex = _dragIndex;
        var moving = finalIndex >= 0 && finalIndex != oldIndex;
        _dragEntry.Tile.Opacity = moving ? 0.0 : 0.25;

        for (var i = 0; i < _rootEntries.Count; i++)
        {
            var entry = _rootEntries[i];
            if (ReferenceEquals(entry, _dragEntry))
                continue;

            var newIndex = i;
            if (moving)
            {
                if (finalIndex < oldIndex)
                {
                    if (i >= finalIndex && i < oldIndex)
                        newIndex = i + 1;
                }
                else if (i > oldIndex && i <= finalIndex)
                {
                    newIndex = i - 1;
                }
            }

            var from = SlotCenter(i);
            var to = SlotCenter(newIndex);
            var dx = to.X - from.X;
            var dy = to.Y - from.Y;

            var transform = EnsureTranslate(entry.Tile);
            AnimateTransformTo(transform, dx, dy, 260, bounce: moving);
        }

        if (moving && _dropAdorner is not null)
        {
            var center = SlotCenter(finalIndex);
            var barHeight = Math.Max(36.0, _dragTileHeight - 12.0);
            var barRect = new Rect(center.X - 3.5, center.Y - barHeight / 2.0, 7.0, barHeight);
            _dropAdorner.ShowAt(barRect, pulse: _previewShown);
        }
        else
        {
            _dropAdorner?.Clear();
        }

        _previewShown = moving;
    }

    private static TranslateTransform EnsureTranslate(UIElement tile)
    {
        if (tile.RenderTransform is TranslateTransform existing)
            return existing;

        var created = new TranslateTransform(0, 0);
        tile.RenderTransform = created;
        return created;
    }

    /// <summary>
    /// Retargetable transform animation: samples the current animated value first, so rapid
    /// direction changes or a new drag mid-settle never jump. BackEase gives the overshoot
    /// bounce for tiles making room; PowerEase EaseOut is used for calm retraction/settling.
    /// </summary>
    private static void AnimateTransformTo(
        TranslateTransform transform,
        double targetX,
        double targetY,
        int durationMs,
        bool bounce,
        Action? onCompleted = null)
    {
        var currentX = transform.X;
        var currentY = transform.Y;
        transform.BeginAnimation(TranslateTransform.XProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        transform.X = currentX;
        transform.Y = currentY;

        if (!SystemParameters.ClientAreaAnimation ||
            durationMs <= 0 ||
            (Math.Abs(currentX - targetX) < 0.25 && Math.Abs(currentY - targetY) < 0.25))
        {
            transform.X = targetX;
            transform.Y = targetY;
            onCompleted?.Invoke();
            return;
        }

        EasingFunctionBase MakeEase() => bounce
            ? new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut }
            : new PowerEase { Power = 3.2, EasingMode = EasingMode.EaseOut };

        var duration = TimeSpan.FromMilliseconds(durationMs);
        var animX = new DoubleAnimation(targetX, duration) { EasingFunction = MakeEase() };
        var animY = new DoubleAnimation(targetY, duration) { EasingFunction = MakeEase() };
        if (onCompleted is not null)
            animX.Completed += (_, _) => onCompleted();
        transform.BeginAnimation(TranslateTransform.XProperty, animX);
        transform.BeginAnimation(TranslateTransform.YProperty, animY);
    }

    private void AnimatePreviewsToRest()
    {
        foreach (var entry in _rootEntries)
        {
            if (entry.Tile.RenderTransform is not TranslateTransform transform)
                continue;

            var tile = entry.Tile;
            AnimateTransformTo(transform, 0, 0, 180, bounce: false, onCompleted: () =>
            {
                if (!_isDragging && ReferenceEquals(tile.RenderTransform, transform))
                    tile.RenderTransform = Transform.Identity;
            });
        }
    }

    private Dictionary<string, Point> CaptureTileCenters()
    {
        var centers = new Dictionary<string, Point>(_rootEntries.Count, StringComparer.Ordinal);
        foreach (var entry in _rootEntries)
        {
            var tile = entry.Tile;
            if (tile.ActualWidth <= 0 || tile.ActualHeight <= 0)
                continue;
            var origin = tile.TranslatePoint(new Point(0, 0), PinnedPanel);
            centers[entry.Item.Id] = new Point(origin.X + tile.ActualWidth / 2.0, origin.Y + tile.ActualHeight / 2.0);
        }
        return centers;
    }

    private void EndDrag(bool commit)
    {
        if (!_isDragging)
            return;

        _endingDrag = true;
        var oldIndex = _dragIndex;
        var finalIndex = _previewFinalIndex;
        var draggedId = _dragEntry?.Item.Id;
        var releaseCenter = _dragPointer;
        var oldCenters = CaptureTileCenters();
        CleanupDrag();

        _lastDragEndedAt = Environment.TickCount64;
        if (commit && draggedId is not null && finalIndex >= 0 && finalIndex != oldIndex &&
            _startMenuManager.MoveItem(oldIndex, finalIndex))
        {
            ReloadStartItems();
            AnimateReorder(oldCenters, draggedId, releaseCenter);
        }
        else
        {
            AnimatePreviewsToRest();
        }
    }

    /// <summary>
    /// Release phase: tiles that were still mid-overshoot settle to their final slots with a
    /// strong ease-out; the newly built dragged tile springs from the release point into place.
    /// Skipped when Windows animations are disabled.
    /// </summary>
    private void AnimateReorder(Dictionary<string, Point> oldCenters, string draggedId, Point releaseCenter)
    {
        if (!SystemParameters.ClientAreaAnimation || _rootEntries.Count == 0)
            return;

        PinnedPanel.UpdateLayout();

        foreach (var entry in _rootEntries)
        {
            var tile = entry.Tile;
            if (tile.ActualWidth <= 0 || tile.ActualHeight <= 0)
                continue;

            var origin = tile.TranslatePoint(new Point(0, 0), PinnedPanel);
            var endCenter = new Point(origin.X + tile.ActualWidth / 2.0, origin.Y + tile.ActualHeight / 2.0);

            Point startCenter;
            var isDragged = string.Equals(entry.Item.Id, draggedId, StringComparison.Ordinal);
            if (isDragged)
                startCenter = releaseCenter;
            else if (!oldCenters.TryGetValue(entry.Item.Id, out startCenter))
                continue;

            var dx = startCenter.X - endCenter.X;
            var dy = startCenter.Y - endCenter.Y;
            if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5)
                continue;

            var transform = new TranslateTransform(dx, dy);
            tile.RenderTransform = transform;
            AnimateTransformTo(
                transform,
                0,
                0,
                isDragged ? 240 : 180,
                bounce: isDragged,
                onCompleted: () =>
                {
                    if (!_isDragging && ReferenceEquals(tile.RenderTransform, transform))
                        tile.RenderTransform = Transform.Identity;
                });
        }
    }

    private void CancelDrag()
    {
        if (!_isDragging)
            return;
        _endingDrag = true;
        CleanupDrag();
        AnimatePreviewsToRest();
    }

    private void CleanupDrag()
    {
        try
        {
            if (_dragEntry is not null)
            {
                _dragEntry.Tile.Opacity = 1.0;
                if (_dragEntry.Tile.IsMouseCaptured)
                    _dragEntry.Tile.ReleaseMouseCapture();
            }

            if (_ghostAdorner is not null && _dragAdornerLayer is not null)
                _dragAdornerLayer.Remove(_ghostAdorner);
            if (_dropAdorner is not null && _dragAdornerLayer is not null)
                _dragAdornerLayer.Remove(_dropAdorner);
        }
        catch
        {
            // Visual cleanup is best-effort
        }

        _ghostAdorner = null;
        _dropAdorner = null;
        _dragAdornerLayer = null;
        _dragEntry = null;
        _dragCandidate = null;
        _dragIndex = -1;
        _previewFinalIndex = -1;
        _previewShown = false;
        _dragSlotCount = 0;
        _isDragging = false;
        _endingDrag = false;
    }

    // ===================================================================== Add-app view (picker)

    private void OnAddAppClick(object sender, RoutedEventArgs e)
    {
        if (_isDragging)
            CancelDrag();
        if (_removeMode)
            SetRemoveMode(false);

        _isPickerOpen = true;
        RootView.Visibility = Visibility.Collapsed;
        PickerView.Visibility = Visibility.Visible;

        if (SearchBox.Text.Length > 0)
            SearchBox.Text = string.Empty;
        SearchPlaceholder.Text = "搜索已安装应用...";
        SearchPlaceholder.Visibility = Visibility.Visible;

        PickerPanel.Children.Clear();
        _pickerEntries.Clear();
        _pickerFiltered.Clear();
        _pickerIconCache.Clear();
        _allInstalledApps = [];
        _installedApps = [];
        _showHiddenSystemApps = false;
        ShowSystemAppsToggle.IsChecked = false;
        ShowSystemAppsToggle.ToolTip = "显示系统应用";
        _pickerMaterializedCount = 0;
        _pickerViewportFillScheduled = false;
        PickerCountText.Text = string.Empty;
        PickerEmptyHint.Text = "正在读取已安装的应用...";
        PickerEmptyHint.Visibility = Visibility.Visible;

        var generation = ++_pickerGeneration;
        _ = LoadInstalledAppsAsync(generation);
        SearchBox.Focus();
    }

    private async Task LoadInstalledAppsAsync(int generation)
    {
        IReadOnlyList<InstalledAppEntry> apps;
        try
        {
            apps = await Task.Run(() => InstalledAppCatalog.Enumerate(includeHidden: true)).ConfigureAwait(false);
        }
        catch
        {
            apps = [];
        }

        if (generation != _pickerGeneration || _isClosingPermanently)
            return;

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (generation != _pickerGeneration || _isClosingPermanently || !_isPickerOpen)
                return;
            PopulatePicker(apps);
        });
    }

    private void PopulatePicker(IReadOnlyList<InstalledAppEntry> apps)
    {
        _allInstalledApps = apps;
        UpdateInstalledAppScope();
        ApplyPickerFilter();
    }

    private void UpdateInstalledAppScope()
    {
        _installedApps = _showHiddenSystemApps
            ? _allInstalledApps
            : InstalledAppFilter.RemoveHidden(_allInstalledApps);
    }

    private void OnToggleSystemAppsClick(object sender, RoutedEventArgs e)
    {
        _showHiddenSystemApps = ShowSystemAppsToggle.IsChecked == true;
        ShowSystemAppsToggle.ToolTip = _showHiddenSystemApps ? "隐藏系统应用" : "显示系统应用";
        if (!_isPickerOpen)
            return;

        UpdateInstalledAppScope();
        ApplyPickerFilter();
        SearchBox.Focus();
    }

    private void MaterializePickerChunk()
    {
        var cts = _pickerIconCts;
        if (cts is null || cts.IsCancellationRequested || _isClosingPermanently)
            return;

        var start = _pickerMaterializedCount;
        var end = Math.Min(_pickerFiltered.Count, start + PickerChunkSize);
        if (start >= end)
            return;

        // Cap picker icons at 48px: crisp enough for the picker tile while avoiding
        // oversized shell image-list bitmaps (and 256px JUMBO allocations) on high-DPI monitors.
        var pickerIconDip = Math.Max(16.0, CurrentIconDip - 4.0);
        var pixelSize = Math.Min(48, ShellIconService.ComputePhysicalIconPixels(pickerIconDip, _anchorMonitor?.SafeDpiScaleX ?? 1.0));

        for (var i = start; i < end; i++)
        {
            var app = _pickerFiltered[i];
            var (tile, iconImage, fallbackText, _, _) = BuildAppTile(app.DisplayName, isPicker: true);
            tile.ToolTip = app.DisplayName;

            var contentPanel = (StackPanel)tile.Content;
            var iconGrid = (Grid)contentPanel.Children[0];

            var badge = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -3, -3, 0),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                Child = new TextBlock
                {
                    Text = "✓",
                    FontSize = 9,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            badge.SetResourceReference(Border.BackgroundProperty, "SpAccentBrush");
            iconGrid.Children.Add(badge);

            var key = BoxManager.NormalizeTargetPathForComparison(app.TargetPath);
            var entry = new PickerEntry
            {
                App = app,
                Tile = tile,
                Icon = iconImage,
                CheckBadge = badge,
                ComparisonKey = key
            };
            tile.Tag = entry;
            tile.Click += OnPickerTileClick;

            PickerPanel.Children.Add(tile);
            _pickerEntries.Add(entry);

            var cacheKey = key + "|" + pixelSize;
            if (_pickerIconCache.TryGetValue(cacheKey, out var cachedPickerIcon))
            {
                iconImage.Source = cachedPickerIcon;
                iconImage.Visibility = Visibility.Visible;
                fallbackText.Visibility = Visibility.Collapsed;
            }
            else
            {
                _ = LoadPickerIconAsync(app.TargetPath, iconImage, fallbackText, pixelSize, cacheKey, cts.Token);
            }
        }

        _pickerMaterializedCount = end;
        RefreshPickerChecks();
    }

    private async Task LoadPickerIconAsync(
        string targetPath,
        Image target,
        TextBlock fallback,
        int pixelSize,
        string cacheKey,
        CancellationToken ct)
    {
        BitmapSource? bitmap = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(targetPath))
                bitmap = await _shellService.GetTransientIconForPathAsync(targetPath, pixelSize, ct).ConfigureAwait(false);
        }
        catch
        {
            // Unreadable shell item: keep the letter fallback
        }

        if (bitmap is null || ct.IsCancellationRequested || _isClosingPermanently)
            return;

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (ct.IsCancellationRequested || _isClosingPermanently)
                return;
            _pickerIconCache[cacheKey] = bitmap;
            target.Source = bitmap;
            target.Visibility = Visibility.Visible;
            fallback.Visibility = Visibility.Collapsed;
        });
    }

    private void OnPickerScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_isPickerOpen || _pickerViewportFillScheduled || _pickerMaterializedCount >= _pickerFiltered.Count)
            return;

        if (e.ViewportHeight <= 0 || e.ExtentHeight <= 0)
            return;

        var nearBottom = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - PickerScrollLoadThreshold;
        var notScrollable = PickerScrollViewer.ScrollableHeight <= 0.5;
        if (!nearBottom && !notScrollable)
            return;

        // Defer to after the layout pass so appending tiles never mutates the visual tree
        // from inside ScrollViewer's arrange-time ScrollChanged notification.
        _pickerViewportFillScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _pickerViewportFillScheduled = false;
            if (!_isPickerOpen || _isClosingPermanently || _pickerMaterializedCount >= _pickerFiltered.Count)
                return;
            if (PickerScrollViewer.ViewportHeight <= 0)
                return;

            var shouldLoad = PickerScrollViewer.ScrollableHeight <= 0.5 ||
                PickerScrollViewer.VerticalOffset + PickerScrollViewer.ViewportHeight
                    >= PickerScrollViewer.ExtentHeight - PickerScrollLoadThreshold;
            if (shouldLoad)
                MaterializePickerChunk();
        });
    }

    private bool IsAppInStartMenu(string comparisonKey) =>
        _startMenuManager.Items.Any(i =>
            string.Equals(
                BoxManager.NormalizeTargetPathForComparison(i.TargetPath),
                comparisonKey,
                StringComparison.OrdinalIgnoreCase));

    private void OnPickerTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PickerEntry entry })
            return;

        var existing = _startMenuManager.Items.FirstOrDefault(i =>
            string.Equals(
                BoxManager.NormalizeTargetPathForComparison(i.TargetPath),
                entry.ComparisonKey,
                StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
            _startMenuManager.RemoveItem(existing.Id);
        else
            _startMenuManager.AddItem(entry.App.TargetPath, entry.App.DisplayName);

        RefreshPickerChecks();
        UpdatePickerSummary();
    }

    private void RefreshPickerChecks()
    {
        foreach (var entry in _pickerEntries)
            entry.CheckBadge.Visibility = IsAppInStartMenu(entry.ComparisonKey) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyPickerFilter()
    {
        var query = SearchBox.Text.Trim();
        SearchPlaceholder.Text = "搜索已安装应用...";
        SearchPlaceholder.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        _pickerFiltered.Clear();
        foreach (var app in _installedApps)
        {
            var match = query.Length == 0 ||
                        app.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        app.TargetPath.Contains(query, StringComparison.OrdinalIgnoreCase);
            if (match)
                _pickerFiltered.Add(app);
        }

        CancelPickerIconLoads();
        _pickerIconCts = new CancellationTokenSource();
        _pickerEntries.Clear();
        PickerPanel.Children.Clear();
        _pickerMaterializedCount = 0;
        _pickerViewportFillScheduled = false;
        PickerScrollViewer.ScrollToTop();

        MaterializePickerChunk();
        UpdatePickerSummary();
    }

    private void UpdatePickerSummary()
    {
        var visibleCount = _pickerFiltered.Count;
        PickerCountText.Text = _installedApps.Count > 0 ? $"{visibleCount} / {_installedApps.Count} 个" : string.Empty;

        if (_installedApps.Count == 0)
        {
            PickerEmptyHint.Text = _allInstalledApps.Count > 0
                ? "已隐藏全部系统内置应用，可点击右上角「显示系统应用」查看。"
                : "没有读取到已安装的应用，可以点击下方「浏览文件...」手动选择。";
            PickerEmptyHint.Visibility = Visibility.Visible;
        }
        else if (visibleCount == 0)
        {
            PickerEmptyHint.Text = "没有匹配的应用。";
            PickerEmptyHint.Visibility = Visibility.Visible;
        }
        else
        {
            PickerEmptyHint.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPickerBackClick(object sender, RoutedEventArgs e)
    {
        ShowRootView(reload: true);
        SearchBox.Focus();
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要添加到开始菜单的应用",
            Filter = "应用或快捷方式|*.exe;*.lnk;*.url;*.bat;*.cmd|所有文件|*.*",
            Multiselect = true,
            CheckFileExists = true
        };

        bool? accepted;
        _isModalOpen = true;
        try
        {
            accepted = dialog.ShowDialog(this);
        }
        catch
        {
            accepted = false;
        }
        finally
        {
            _isModalOpen = false;
            _requestMemoryTrim?.Invoke();
        }

        if (!IsActive && IsVisible)
        {
            try { Activate(); } catch { }
        }

        if (accepted == true)
        {
            foreach (var file in dialog.FileNames)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                _startMenuManager.AddItem(file, string.IsNullOrWhiteSpace(name) ? file : name);
            }

            RefreshPickerChecks();
            UpdatePickerSummary();
        }
    }

    // ===================================================================== Input & lifecycle

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (PinnedPanel is null)
            return;
        ApplyFilter();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        if (_isPickerOpen)
        {
            var firstPicker = _pickerEntries.FirstOrDefault(p => p.Tile.Visibility == Visibility.Visible);
            if (firstPicker is not null)
            {
                e.Handled = true;
                OnPickerTileClick(firstPicker.Tile, new RoutedEventArgs());
            }
            return;
        }

        var firstRoot = _rootEntries.FirstOrDefault(t => t.Tile.Visibility == Visibility.Visible);
        if (firstRoot is not null)
        {
            e.Handled = true;
            OnRootTileClick(firstRoot.Tile, new RoutedEventArgs());
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        if (_isDragging)
        {
            CancelDrag();
            e.Handled = true;
            return;
        }

        if (_removeMode)
        {
            SetRemoveMode(false);
            e.Handled = true;
            return;
        }

        if (_isPickerOpen)
        {
            ShowRootView(reload: true);
            e.Handled = true;
            return;
        }

        if (IsVisible)
        {
            HidePanel();
            e.Handled = true;
        }
    }

    private void PressDeactivation()
    {
        _onDeactivatedUtc?.Invoke(DateTime.UtcNow);
        HidePanel();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_isClosingPermanently || _contextMenuOpen || _isModalOpen || _isDragging)
            return;

        PressDeactivation();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isClosingPermanently && IsVisible && _anchorMonitor is not null)
            PositionNearDock();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosingPermanently = true;
        CancelDrag();
        CancelRootIconLoads();
        CancelPickerIconLoads();
        ReleaseVisualReferences();
        SourceInitialized -= OnSourceInitialized;
        Deactivated -= OnWindowDeactivated;
        SizeChanged -= OnWindowSizeChanged;
        Closed -= OnWindowClosed;
        _anchorButton = null;
        _anchorDockPill = null;
        _anchorMonitor = null;
        if (_registeredHwnd != 0)
        {
            _unregisterExcludedHwnd(_registeredHwnd);
            _registeredHwnd = 0;
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_isClosingPermanently || _anchorMonitor is null || _dpiRepositionScheduled)
            return;

        _dpiRepositionScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _dpiRepositionScheduled = false;
            if (_isClosingPermanently || !IsVisible || _anchorMonitor is null)
                return;

            UpdateLayout();
            PositionNearDock();
        });
    }

    /// <summary>
    /// Positions the Start panel in physical screen pixels on the target monitor using
    /// <see cref="DockPositionCalculator.CalculateStartPanelPlacement"/> (via <see cref="DockPositionCalculator.ClampPopupForDockEdge"/>)
    /// and <see cref="DisplayMonitorService.MoveWindowPhysical"/>, supporting all four dock edges
    /// and mixed-DPI multi-monitor layouts without cross-DPI flying or hardcoded dock clearance.
    /// </summary>
    private void PositionNearDock()
    {
        if (_isClosingPermanently || _anchorMonitor is null)
            return;

        _positionGuard.TryExecute(() =>
        {
            var monitor = _anchorMonitor;
            if (monitor is null)
                return;

            if (monitor.Handle != 0 && DisplayMonitorService.TryGetMonitorInfoByHandle(monitor.Handle, out var refreshed))
            {
                monitor = refreshed;
                _anchorMonitor = refreshed;
            }
            else if (monitor.Handle == 0 &&
                     (_anchorDockPill ?? _anchorButton) is { } anchorVisual &&
                     Window.GetWindow(anchorVisual) is { } anchorWindow &&
                     DisplayMonitorService.TryGetMonitorInfoForWindow(anchorWindow, out var windowMonitor))
            {
                monitor = windowMonitor;
                _anchorMonitor = windowMonitor;
            }

            PhysicalRect? anchorRectPx = null;
            if (TryGetElementPhysicalBounds(_anchorDockPill, out var pillRect))
                anchorRectPx = pillRect;
            else if (TryGetElementPhysicalBounds(_anchorButton, out var buttonRect))
                anchorRectPx = buttonRect;

            var panelWidthDip = ActualWidth > 0 ? ActualWidth : Width;
            var panelHeightDip = ActualHeight > 0 ? ActualHeight : Height;

            var placement = DockPositionCalculator.CalculateStartPanelPlacement(
                monitor,
                _anchorDockEdge,
                panelWidthDip,
                panelHeightDip,
                anchorRectPx);

            if (DisplayMonitorService.TryGetWindowPhysicalRect(this, out var currentRect) &&
                !DockPositionGuard.ShouldUpdatePhysicalPosition(currentRect, placement.PhysicalLeft, placement.PhysicalTop, thresholdPx: 0))
            {
                return;
            }

            if (!DisplayMonitorService.MoveWindowPhysical(this, placement.PhysicalLeft, placement.PhysicalTop))
            {
                Left = placement.DipLeft;
                Top = placement.DipTop;
            }
        });
    }

    private static bool TryGetElementPhysicalBounds(FrameworkElement? element, out PhysicalRect rect)
    {
        rect = default;
        if (element is null || !element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return false;
        if (PresentationSource.FromVisual(element) is null)
            return false;

        try
        {
            var topLeft = element.PointToScreen(new Point(0, 0));
            var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            var left = (int)Math.Floor(Math.Min(topLeft.X, bottomRight.X));
            var top = (int)Math.Floor(Math.Min(topLeft.Y, bottomRight.Y));
            var right = (int)Math.Ceiling(Math.Max(topLeft.X, bottomRight.X));
            var bottom = (int)Math.Ceiling(Math.Max(topLeft.Y, bottomRight.Y));
            if (right <= left || bottom <= top)
                return false;

            rect = new PhysicalRect(left, top, right, bottom);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ===================================================================== Footer actions

    private void OnRunClick(object sender, RoutedEventArgs e)
    {
        HidePanel();
        SystemShellActionService.OpenRunDialog();
    }

    private void OnLockClick(object sender, RoutedEventArgs e)
    {
        HidePanel();
        SystemPowerService.LockScreen();
    }

    private void OnSleepClick(object sender, RoutedEventArgs e)
    {
        HidePanel();
        SystemPowerService.Sleep();
    }

    private void OnRestartClick(object sender, RoutedEventArgs e)
    {
        HidePanel();
        ConfirmPowerAction(
            "确定要立即重启计算机吗？请先保存所有未保存的工作。",
            "DeskGrid - 重启确认",
            "执行重启失败",
            SystemPowerService.Restart);
    }

    private void OnShutdownClick(object sender, RoutedEventArgs e)
    {
        HidePanel();
        ConfirmPowerAction(
            "确定要立即关闭计算机吗？请先保存所有未保存的工作。",
            "DeskGrid - 关机确认",
            "执行关机失败",
            SystemPowerService.Shutdown);
    }

    private static void ConfirmPowerAction(string question, string caption, string failurePrefix, Action action)
    {
        var confirm = MessageBox.Show(question, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            action();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"{failurePrefix}：{ex.Message}", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
