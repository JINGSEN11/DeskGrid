using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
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
        public required Brush ChipActive { get; init; }
        public required Brush ChipActiveBorder { get; init; }
        public required Brush ChipDrop { get; init; }
        public required Brush ToastBackground { get; init; }
        public required Brush ToastBorder { get; init; }
        public required Brush ToastUndo { get; init; }
    }

    // Layered fallback (Windows 10 / no DWM system backdrop) has no real blur behind it,
    // so use slightly denser theme tints that approximate the acrylic look.
    private static readonly Brush LayeredDarkSurfaceBrush = CreateFrozenBrush(Color.FromArgb(0xC8, 0x14, 0x18, 0x22));
    private static readonly Brush LayeredLightSurfaceBrush = CreateFrozenBrush(Color.FromArgb(0xCC, 0xF5, 0xF7, 0xFC));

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
        IndicatorGlow = CreateFrozenBrush(Color.FromArgb(0x4D, 0x6C, 0xD4, 0xFF)),
        ChipActive = CreateFrozenBrush(Color.FromArgb(0x33, 0x0A, 0x84, 0xFF)),
        ChipActiveBorder = CreateFrozenBrush(Color.FromArgb(0x73, 0x0A, 0x84, 0xFF)),
        ChipDrop = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF)),
        ToastBackground = CreateFrozenBrush(Color.FromArgb(0xE6, 0x1B, 0x1F, 0x27)),
        ToastBorder = CreateFrozenBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
        ToastUndo = CreateFrozenBrush(Color.FromRgb(0x6C, 0xD4, 0xFF))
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
        IndicatorGlow = CreateFrozenBrush(Color.FromArgb(0x38, 0x0A, 0x84, 0xFF)),
        ChipActive = CreateFrozenBrush(Color.FromArgb(0x33, 0x0A, 0x84, 0xFF)),
        ChipActiveBorder = CreateFrozenBrush(Color.FromArgb(0x73, 0x0A, 0x84, 0xFF)),
        ChipDrop = CreateFrozenBrush(Color.FromRgb(0x00, 0x68, 0xD1)),
        ToastBackground = CreateFrozenBrush(Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF)),
        ToastBorder = CreateFrozenBrush(Color.FromArgb(0x1F, 0x0F, 0x17, 0x2A)),
        ToastUndo = CreateFrozenBrush(Color.FromRgb(0x00, 0x68, 0xD1))
    };

    private sealed class TileEntry
    {
        public required StartMenuItem Item { get; init; }
        public required Button Tile { get; init; }
        public required Image Icon { get; init; }
        public required TextBlock Name { get; init; }
        public Button? RemoveBadge { get; init; }
        public bool IconLoaded { get; set; }
    }

    /// <summary>One built category pill ("Apps" or a user category). Every pill is a drop target.</summary>
    private sealed class CategoryTabRef
    {
        public required RadioButton Chip { get; init; }
        public required TextBlock Label { get; init; }
        /// <summary>Null for the "Apps" pill (uncategorized items); the category id otherwise.</summary>
        public string? CategoryId { get; init; }
    }

    private sealed class PickerEntry
    {
        public required InstalledAppEntry App { get; init; }
        public required Button Tile { get; init; }
        public required Image Icon { get; init; }
        public required FrameworkElement CheckBadge { get; init; }
        public required string ComparisonKey { get; init; }
    }

    private sealed class AllAppsPendingIcon
    {
        public required string TargetPath { get; init; }
        public required Image Target { get; init; }
        public required TextBlock Fallback { get; init; }
        public required int PixelSize { get; init; }
        public required string CacheKey { get; init; }
    }

    private sealed class AllAppsChildEntry
    {
        public required InstalledAppEntry App { get; init; }
        public required Button Tile { get; init; }
        public required Image Icon { get; init; }
        public required TextBlock Fallback { get; init; }
    }

    /// <summary>One top-level row of the all-apps view (standalone app or expandable folder).</summary>
    private sealed class AllAppsRowEntry
    {
        public required AllAppsItem Item { get; init; }
        public required StackPanel Container { get; init; }
        public required Button HeaderButton { get; init; }
        public required RotateTransform ChevronRotate { get; init; }
        public WrapPanel? ChildrenPanel { get; set; }
        public List<AllAppsChildEntry> Children { get; } = [];
        public bool ChildrenBuilt { get; set; }
        public bool IsExpanded { get; set; }
    }

    /// <summary>Alphabetic section of the all-apps view (letter header + its rows).</summary>
    private sealed class AllAppsSection
    {
        public required TextBlock Header { get; init; }
        public List<AllAppsRowEntry> Rows { get; } = [];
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
    private const string DragDropChipTag = "Drop";
    private const string DragChipTag = "Drag";
    private const int CategoryEntranceTileCount = 8;
    private const double CategoryChipGap = 6.0;

    private readonly AppConfig _config;
    private readonly StartMenuManager _startMenuManager;
    private readonly ShellIconService _shellService;
    private readonly Action<nint> _registerExcludedHwnd;
    private readonly Action<nint> _unregisterExcludedHwnd;
    private readonly Action<DateTime>? _onDeactivatedUtc;
    private readonly Action? _onDismissed;
    private readonly Action? _requestMemoryTrim;
    private readonly Func<string, string, string?, bool>? _pinToDock;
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

    // All-apps view (read-only catalog grouped like the Windows Start menu)
    private const double AllAppsRowIconDip = 22.0;
    private const double AllAppsMiniIconDip = 12.0;
    private const double AllAppsIconPrefetchDip = 140.0;
    private bool _isAllAppsOpen;
    private int _allAppsGeneration;
    private bool _allAppsIconScanScheduled;
    private CancellationTokenSource? _allAppsIconCts;
    private IReadOnlyList<AllAppsItem> _allAppsItems = [];
    private readonly List<AllAppsRowEntry> _allAppsRows = [];
    private readonly List<AllAppsSection> _allAppsSections = [];
    private readonly List<AllAppsPendingIcon> _allAppsPendingIcons = [];
    // Panel-local icon cache (cleared when leaving the view / closing the panel); uses the
    // transient icon path so browsing all apps never evicts Dock/desktop icons from the shared LRU.
    private readonly Dictionary<string, BitmapSource> _allAppsIconCache = new(StringComparer.OrdinalIgnoreCase);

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

    // Start-menu category state (the "Apps" tab = null; otherwise the selected category id)
    private string? _selectedCategoryId;
    private readonly List<CategoryTabRef> _categoryTabs = [];
    private CategoryTabRef? _dragDropTab;

    // Inline category-name editing
    private string? _editingCategoryId;
    private TextBox? _categoryEditBox;
    private string? _editingCategoryOriginalName;
    private bool _finishingCategoryEdit;

    // Category chip drag-reorder
    private RadioButton? _chipDragCandidate;
    private Point _chipDragStartPoint;
    private bool _isChipDragging;
    private bool _endingChipDrag;
    private RadioButton? _chipDragChip;
    private CategoryTabRef? _chipDragTab;
    private List<CategoryTabRef> _chipDragTabs = [];
    private readonly List<double> _chipSlotCenters = [];
    private readonly List<double> _chipSlotWidths = [];
    private int _chipDragIndex = -1;
    private int _chipPreviewIndex = -1;
    private double _chipDragGrabOffsetX;
    private double _chipDragRestCenterX;
    private ScaleTransform? _chipDragScale;
    private TranslateTransform? _chipDragTranslate;
    private long _lastChipDragEndedAt;

    // Inline tile-name editing (rename from the tile context menu)
    private string? _editingTileItemId;
    private TextBox? _tileRenameBox;
    private Panel? _tileRenameParent;
    private int _tileRenameIndex = -1;
    private string? _editingTileOriginalName;
    private bool _finishingTileRename;
    private long _lastTileRenameEndedAt;

    // Category deletion toast (capsule above the footer with undo)
    private long _menuActionInvokedAt;
    private CategoryRemovalSnapshot? _pendingCategoryUndo;
    private DispatcherTimer? _categoryToastTimer;
    private int _categoryToastAnimationVersion;

    public bool IsPermanentlyClosed => _isClosingPermanently;

    private double CurrentIconDip =>
        StartMenuConfig.ClampIconSize(_config.StartMenu?.IconSize ?? StartMenuConfig.DefaultIconSize);

    private static double TileWidthForIcon(double iconDip) => iconDip + 34.0;

    private static double TileHeightForIcon(double iconDip) => iconDip + 40.0;

    private readonly bool _useLayeredRoundedChrome;

    public StartPanelWindow(
        AppConfig config,
        StartMenuManager startMenuManager,
        ShellIconService shellService,
        Action<nint> registerExcludedHwnd,
        Action<nint> unregisterExcludedHwnd,
        Action<DateTime>? onDeactivatedUtc = null,
        Action? onDismissed = null,
        Action? requestMemoryTrim = null,
        Func<string, string, string?, bool>? pinToDock = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _startMenuManager = startMenuManager ?? throw new ArgumentNullException(nameof(startMenuManager));
        _shellService = shellService ?? throw new ArgumentNullException(nameof(shellService));
        _registerExcludedHwnd = registerExcludedHwnd;
        _unregisterExcludedHwnd = unregisterExcludedHwnd;
        _onDeactivatedUtc = onDeactivatedUtc;
        _onDismissed = onDismissed;
        _requestMemoryTrim = requestMemoryTrim;
        _pinToDock = pinToDock;

        // Win11 22H2+ keeps native DWM Acrylic + system rounded corners via WindowChrome.
        // Older systems (Win10) use a layered transparent window with a self-drawn rounded
        // surface instead, avoiding the SCA-acrylic/WindowChrome first-frame black-window race.
        _useLayeredRoundedChrome = !DwmBackdropService.SupportsSystemBackdrop;

        InitializeComponent();

        if (_useLayeredRoundedChrome)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                CornerRadius = new CornerRadius(0),
                GlassFrameThickness = new Thickness(-1),
                ResizeBorderThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            });
        }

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
            // Place off-screen before Show() instead of setting Opacity = 0:
            // changing Window.Opacity on AllowsTransparency="False" forces WS_EX_LAYERED on the HWND,
            // which breaks Win11 DWMWA_SYSTEMBACKDROP_TYPE (DWMSBT_TRANSIENTWINDOW) and renders solid grey.
            Left = -32000;
            Top = -32000;
            Show();
        }

        ApplyDwmAcrylicChrome();
        UpdateLayout();
        PositionNearDock();

        Activate();
        SearchBox.Focus();
        Keyboard.Focus(SearchBox);
    }

    public void HidePanel()
    {
        if (_contextMenuOpen || _isModalOpen)
            return;

        if (_editingCategoryId is not null)
            FinishCategoryEdit(commit: true);
        if (_editingTileItemId is not null)
            FinishTileRename(commit: true);
        if (_isChipDragging)
            EndChipDrag(commit: false);
        if (_isDragging)
            CancelDrag();
        if (_isAllAppsOpen)
        {
            _isAllAppsOpen = false;
            _allAppsGeneration++;
            ResetAllAppsState();
            if (AllAppsView is not null)
                AllAppsView.Visibility = Visibility.Collapsed;
        }
        StopCategoryToastTimer();
        _pendingCategoryUndo = null;
        ResetCategoryToastVisual();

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
        if (!_isPickerOpen && !_isAllAppsOpen)
            ReloadStartItems();
    }

    public void ClosePermanently()
    {
        if (_isClosingPermanently)
            return;
        _isClosingPermanently = true;

        if (_editingCategoryId is not null)
            FinishCategoryEdit(commit: true);
        if (_editingTileItemId is not null)
            FinishTileRename(commit: true);
        if (_isChipDragging)
            EndChipDrag(commit: false);
        CancelDrag();
        CancelRootIconLoads();
        CancelPickerIconLoads();
        ReleaseVisualReferences();
        if (IsVisible)
            try { Hide(); } catch { }
        DetachWindowChrome();
        try { Close(); } catch { }
    }

    private void DetachWindowChrome()
    {
        try
        {
            if (WindowChrome.GetWindowChrome(this) is not null)
                WindowChrome.SetWindowChrome(this, null);
            ClearValue(WindowChrome.WindowChromeProperty);
        }
        catch
        {
            // Best-effort cleanup during teardown
        }
    }

    /// <summary>Drops the visual trees and item lists early so closed panels are collected promptly.</summary>
    private void ReleaseVisualReferences()
    {
        try
        {
            PinnedPanel.Children.Clear();
            CategoryTabPanel.Children.Clear();
            PickerPanel.Children.Clear();
            PinnedPanel.UpdateLayout();
        }
        catch
        {
            // Best-effort cleanup
        }
        _categoryTabs.Clear();
        _dragDropTab = null;
        _selectedCategoryId = null;
        _editingCategoryId = null;
        _categoryEditBox = null;
        _editingCategoryOriginalName = null;
        _finishingCategoryEdit = false;
        _editingTileItemId = null;
        _tileRenameBox = null;
        _tileRenameParent = null;
        _tileRenameIndex = -1;
        _editingTileOriginalName = null;
        _finishingTileRename = false;
        ResetChipDragState();
        _categoryToastAnimationVersion++;
        StopCategoryToastTimer();
        _pendingCategoryUndo = null;
        ResetCategoryToastVisual();
        _dragCandidate = null;
        _dragEntry = null;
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

        _isAllAppsOpen = false;
        _allAppsGeneration++;
        ResetAllAppsState();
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

        if (_useLayeredRoundedChrome)
        {
            DwmBackdropService.ApplyLayeredPopupToolWindowStyle(hwnd);
            return;
        }

        if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: not null } source)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

        DwmBackdropService.ApplyAcrylicPopupChrome(hwnd, ThemePalette.IsDarkMode(_config.Appearance.Theme));
    }

    private void ApplyThemeResources()
    {
        if (Application.Current is not null)
            ThemePalette.ApplyToApplication(Application.Current, _config.Appearance.Theme);

        var dark = ThemePalette.IsDarkMode(_config.Appearance.Theme);
        if (_lastAppliedDarkTheme == dark)
            return;

        _lastAppliedDarkTheme = dark;
        var palette = dark ? DarkBrushSet : LightBrushSet;

        Resources["SpSurfaceBrush"] = _useLayeredRoundedChrome
            ? (dark ? LayeredDarkSurfaceBrush : LayeredLightSurfaceBrush)
            : palette.Surface;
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
        Resources["SpChipActiveBrush"] = palette.ChipActive;
        Resources["SpChipActiveBorderBrush"] = palette.ChipActiveBorder;
        Resources["SpChipDropBrush"] = palette.ChipDrop;
        Resources["SpToastBrush"] = palette.ToastBackground;
        Resources["SpToastBorderBrush"] = palette.ToastBorder;
        Resources["SpToastUndoBrush"] = palette.ToastUndo;
    }

    // ===================================================================== Root view

    private void ShowRootView(bool reload)
    {
        var wasPickerOpen = _isPickerOpen;
        var wasAllAppsOpen = _isAllAppsOpen;
        _isPickerOpen = false;
        _isAllAppsOpen = false;
        _allAppsGeneration++;
        CancelPickerIconLoads();
        _pickerGeneration++;
        PickerView.Visibility = Visibility.Collapsed;
        ResetAllAppsState();
        AllAppsView.Visibility = Visibility.Collapsed;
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
        if (wasPickerOpen || wasAllAppsOpen)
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

    private void ReloadStartItems(bool rebuildTabs = true, bool animateEntrance = false)
    {
        if (_isDragging)
            CancelDrag();
        if (_isChipDragging)
            EndChipDrag(commit: false);
        if (rebuildTabs && _editingCategoryId is not null)
            FinishCategoryEdit(commit: true);
        if (_editingTileItemId is not null)
            FinishTileRename(commit: true);

        CancelRootIconLoads();
        var cts = new CancellationTokenSource();
        _iconCts = cts;

        PinnedPanel.Children.Clear();
        _rootEntries.Clear();

        if (rebuildTabs || _categoryTabs.Count == 0)
            RebuildCategoryTabs();
        else
            UpdateCategoryChipSelection();

        var pixelSize = ShellIconService.ComputePhysicalIconPixels(CurrentIconDip, _anchorMonitor?.SafeDpiScaleX ?? 1.0);
        foreach (var item in _startMenuManager.Items)
        {
            if (!MatchesSelectedCategory(item))
                continue;

            var (tile, iconImage, fallbackText, nameText, removeBadge) = BuildAppTile(item.DisplayName, isPicker: false);
            var entry = new TileEntry { Item = item, Tile = tile, Icon = iconImage, Name = nameText, RemoveBadge = removeBadge };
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

            tile.ContextMenu = BuildRootTileContextMenu(entry);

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
        if (animateEntrance)
            AnimateCategorySwitchEntrance();
    }

    private (Button Tile, Image Icon, TextBlock Fallback, TextBlock Name, Button? RemoveBadge) BuildAppTile(string displayName, bool isPicker, bool compact = false)
    {
        var rootIconDip = CurrentIconDip;
        var iconDip = compact
            ? Math.Max(16.0, rootIconDip - 8.0)
            : isPicker ? Math.Max(16.0, rootIconDip - 4.0) : rootIconDip;
        var iconGridDip = iconDip + 2.0;
        var tileWidth = TileWidthForIcon(compact ? iconDip : rootIconDip);
        var tileHeight = TileHeightForIcon(compact ? iconDip : rootIconDip);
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
        if (!isPicker && !compact)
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
        if (_editingTileItemId is not null)
            return;
        if (Environment.TickCount64 - _lastTileRenameEndedAt < 200)
            return;

        if (sender is Button { Tag: TileEntry entry })
        {
            HidePanel();
            LaunchTileEntry(entry, asAdmin: false);
        }
    }

    private void LaunchTileEntry(TileEntry entry, bool asAdmin)
    {
        try
        {
            _shellService.OpenPath(entry.Item.TargetPath, entry.Item.Arguments, asAdmin);
        }
        catch (Exception ex)
        {
            if (asAdmin && ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 })
                return; // User cancelled the UAC elevation prompt
            MessageBox.Show($"无法启动 \"{entry.Item.DisplayName}\"：{ex.Message}", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private ContextMenu BuildRootTileContextMenu(TileEntry entry)
    {
        var item = entry.Item;
        var menu = ThemePalette.CreateThemedContextMenu();
        WireContextMenuDismissTracking(menu);

        var openItem = new MenuItem { Header = "打开" };
        openItem.Click += (_, _) =>
        {
            DismissPanelAfterContextMenuAction();
            LaunchTileEntry(entry, asAdmin: false);
        };
        menu.Items.Add(openItem);

        if (CanRunAsAdmin(item.TargetPath))
        {
            var adminItem = new MenuItem { Header = "以管理员身份运行" };
            adminItem.Click += (_, _) =>
            {
                DismissPanelAfterContextMenuAction();
                LaunchTileEntry(entry, asAdmin: true);
            };
            menu.Items.Add(adminItem);
        }

        var pinItem = new MenuItem { Header = "固定到任务栏" };
        pinItem.Click += (_, _) =>
        {
            _menuActionInvokedAt = Environment.TickCount64;
            var resolved = ResolveShortcutTargetForPin(item.TargetPath);
            var pinned = _pinToDock?.Invoke(item.TargetPath, item.DisplayName, resolved) ?? false;
            ShowCategoryToast(pinned ? "已固定到任务栏" : "已在任务栏中固定", null);
        };
        menu.Items.Add(pinItem);

        var revealTarget = ResolveRevealTarget(item.TargetPath);
        if (revealTarget is not null)
        {
            var revealItem = new MenuItem { Header = "打开文件所在位置" };
            revealItem.Click += (_, _) =>
            {
                DismissPanelAfterContextMenuAction();
                _shellService.RevealInExplorer(revealTarget);
            };
            menu.Items.Add(revealItem);
        }

        var renameItem = new MenuItem { Header = "重命名" };
        renameItem.Click += (_, _) =>
        {
            _menuActionInvokedAt = Environment.TickCount64;
            BeginTileRename(entry);
        };
        menu.Items.Add(renameItem);

        menu.Items.Add(new Separator());

        var removeItem = new MenuItem { Header = "从开始菜单移除" };
        removeItem.Click += (_, _) =>
        {
            _menuActionInvokedAt = Environment.TickCount64;
            _startMenuManager.RemoveItem(item.Id);
            ReloadStartItems(rebuildTabs: false);
        };
        menu.Items.Add(removeItem);

        return menu;
    }

    /// <summary>
    /// Keeps the panel alive while a context menu is open and closes it on the next tick after
    /// the menu dismissed itself (unless a menu action was just invoked).
    /// </summary>
    private void WireContextMenuDismissTracking(ContextMenu menu)
    {
        menu.Opened += (_, _) => _contextMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _contextMenuOpen = false;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (Environment.TickCount64 - _menuActionInvokedAt < 600)
                    return;
                if (!_isClosingPermanently && IsVisible && !IsActive &&
                    _editingCategoryId is null && _editingTileItemId is null && !_isModalOpen)
                {
                    PressDeactivation();
                }
            });
        };
    }

    private void DismissPanelAfterContextMenuAction()
    {
        _menuActionInvokedAt = Environment.TickCount64;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_isClosingPermanently || !IsVisible)
                return;
            _contextMenuOpen = false;
            HidePanel();
        });
    }

    private static bool CanRunAsAdmin(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return false;
        if (SystemShellCatalog.IsShellClsidPath(targetPath) || UwpAppIdentity.IsAppsFolderPath(targetPath))
            return false;
        if (!File.Exists(targetPath))
            return false;

        var ext = Path.GetExtension(targetPath);
        return ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Resolves .lnk targets so DockManager can build a stable AppKey for pinning.</summary>
    private string? ResolveShortcutTargetForPin(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return null;
        if (SystemShellCatalog.IsShellClsidPath(targetPath) || UwpAppIdentity.IsAppsFolderPath(targetPath))
            return null;
        return targetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            ? _shellService.ResolveShortcutTarget(targetPath)
            : null;
    }

    private string? ResolveRevealTarget(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return null;
        if (SystemShellCatalog.IsShellClsidPath(targetPath) || UwpAppIdentity.IsAppsFolderPath(targetPath))
            return null;
        if (!File.Exists(targetPath) && !Directory.Exists(targetPath))
            return null;

        if (targetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = _shellService.ResolveShortcutTarget(targetPath);
            if (!string.IsNullOrWhiteSpace(resolved) &&
                (File.Exists(resolved) || Directory.Exists(resolved)))
            {
                return resolved;
            }
        }
        return targetPath;
    }

    private void ApplyFilter()
    {
        if (_isAllAppsOpen)
        {
            ApplyAllAppsFilter();
            return;
        }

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

        if (_rootEntries.Count == 0)
        {
            EmptyHint.Text = _selectedCategoryId is null
                ? "还没有应用。点击下方 ＋ 按钮选择已安装的应用或浏览文件，也可以用鼠标拖动图标调整顺序。"
                : "这个分类还没有应用。切到「应用」页，把应用拖到上方的分类标签即可归类。";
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

    // ===================================================================== Start menu categories

    /// <summary>True when the item belongs to the currently selected tab ("Apps" = no category).</summary>
    private bool MatchesSelectedCategory(StartMenuItem item) =>
        string.IsNullOrWhiteSpace(_selectedCategoryId)
            ? string.IsNullOrWhiteSpace(item.CategoryId)
            : string.Equals(item.CategoryId, _selectedCategoryId, StringComparison.Ordinal);

    /// <summary>Rebuilds the category pills: the "Apps" pill, one pill per category, then the trailing "+" capsule.</summary>
    private void RebuildCategoryTabs()
    {
        // Drop a selection that points at a category which no longer exists (e.g. config reload).
        if (_selectedCategoryId is not null &&
            !_startMenuManager.Categories.Any(c => string.Equals(c.Id, _selectedCategoryId, StringComparison.Ordinal)))
        {
            _selectedCategoryId = null;
        }

        CategoryTabPanel.Children.Clear();
        _categoryTabs.Clear();

        AddCategoryChip("应用", categoryId: null, onClick: () => SelectCategoryTab(null));

        foreach (var category in _startMenuManager.Categories)
        {
            var categoryId = category.Id;
            AddCategoryChip(category.Name, categoryId,
                onClick: () => SelectCategoryTab(categoryId),
                contextMenu: BuildCategoryContextMenu(categoryId));
        }

        // Children.Clear() above detached the trailing "+" capsule; re-attach it last so new
        // categories always append after the final pill. It stays out of _categoryTabs, so drag
        // reorder and app-drop hit testing never treat it as a category.
        CategoryTabPanel.Children.Add(AddCategoryButton);

        ScrollSelectedChipIntoView();
    }

    private void AddCategoryChip(string text, string? categoryId, Action onClick, ContextMenu? contextMenu = null)
    {
        var label = new TextBlock
        {
            Text = text,
            MaxWidth = 152,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var chip = new RadioButton
        {
            Style = (Style)FindResource("SpCategoryChipStyle"),
            Content = label,
            GroupName = "StartCategoryChip",
            IsChecked = string.Equals(categoryId, _selectedCategoryId, StringComparison.Ordinal),
            Margin = new Thickness(0, 0, CategoryChipGap, 0)
        };
        var tabRef = new CategoryTabRef { Chip = chip, CategoryId = categoryId, Label = label };
        if (categoryId is not null)
            UpdateCategoryChipToolTip(tabRef);

        chip.Click += (_, _) =>
        {
            if (_isChipDragging || Environment.TickCount64 - _lastChipDragEndedAt < 250)
                return;
            if (_editingCategoryId is not null &&
                string.Equals(_editingCategoryId, categoryId, StringComparison.Ordinal))
                return;

            AnimateChipPop(chip);
            // Clicking the already-selected custom category again starts inline rename.
            if (categoryId is not null &&
                string.Equals(_selectedCategoryId, categoryId, StringComparison.Ordinal))
            {
                BeginCategoryEdit(categoryId, select: false);
                return;
            }
            onClick();
        };
        if (categoryId is not null)
        {
            chip.PreviewMouseLeftButtonDown += OnCategoryChipPreviewMouseDown;
            chip.PreviewMouseMove += OnCategoryChipPreviewMouseMove;
            chip.PreviewMouseLeftButtonUp += OnCategoryChipPreviewMouseUp;
            chip.LostMouseCapture += OnCategoryChipLostCapture;
        }
        if (contextMenu is not null)
            chip.ContextMenu = contextMenu;

        CategoryTabPanel.Children.Add(chip);
        _categoryTabs.Add(tabRef);
    }

    private static void UpdateCategoryChipToolTip(CategoryTabRef tab)
    {
        if (tab.CategoryId is null)
            return;
        tab.Chip.ToolTip = $"{tab.Label.Text}\n再次点击重命名 · 右键更多";
    }

    /// <summary>Syncs the checked state of the existing pills without rebuilding them.</summary>
    private void UpdateCategoryChipSelection()
    {
        foreach (var tab in _categoryTabs)
            tab.Chip.IsChecked = string.Equals(tab.CategoryId, _selectedCategoryId, StringComparison.Ordinal);
    }

    private void ScrollSelectedChipIntoView()
    {
        var selected = _categoryTabs.FirstOrDefault(t => t.Chip.IsChecked == true);
        if (selected is null)
            return;

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_isClosingPermanently)
                return;
            try { selected.Chip.BringIntoView(); } catch { }
        });
    }

    private ContextMenu BuildCategoryContextMenu(string categoryId)
    {
        var menu = ThemePalette.CreateThemedContextMenu();
        menu.Opened += (_, _) => _contextMenuOpen = true;
        menu.Closed += (_, _) =>
        {
            _contextMenuOpen = false;
            // Defer: a menu click (rename / delete) runs around the same time; let its handler
            // record the action before deciding whether to dismiss the panel.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (Environment.TickCount64 - _menuActionInvokedAt < 600)
                    return;
                if (!_isClosingPermanently && IsVisible && !IsActive &&
                    _editingCategoryId is null && !_isModalOpen)
                {
                    PressDeactivation();
                }
            });
        };

        var renameItem = new MenuItem { Header = "重命名" };
        renameItem.Click += (_, _) =>
        {
            _menuActionInvokedAt = Environment.TickCount64;
            BeginCategoryEdit(categoryId, select: true);
        };
        menu.Items.Add(renameItem);

        var deleteItem = new MenuItem { Header = "删除分类" };
        deleteItem.Click += (_, _) =>
        {
            _menuActionInvokedAt = Environment.TickCount64;
            DeleteCategory(categoryId);
        };
        menu.Items.Add(deleteItem);

        return menu;
    }

    private void SelectCategoryTab(string? categoryId)
    {
        if (string.Equals(_selectedCategoryId, categoryId, StringComparison.Ordinal))
            return;

        _selectedCategoryId = categoryId;
        if (SearchBox.Text.Length > 0)
            SearchBox.Text = string.Empty; // a stale filter would hide the new category's apps
        UpdateCategoryChipSelection();
        ReloadStartItems(rebuildTabs: false, animateEntrance: true);
        ScrollSelectedChipIntoView();
    }

    /// <summary>Moves the drag-time "drop here" highlight (Tag="Drop") to the given pill.</summary>
    private void SetDragTabHighlight(CategoryTabRef? tab)
    {
        if (ReferenceEquals(_dragDropTab, tab))
            return;

        if (_dragDropTab is not null)
            _dragDropTab.Chip.Tag = null;
        _dragDropTab = tab;
        if (tab is not null)
            tab.Chip.Tag = DragDropChipTag;
    }

    /// <summary>Finds the drop-target pill under a pointer given in PinnedPanel coordinates.</summary>
    private CategoryTabRef? FindDropTabAt(Point pointer)
    {
        // Pills scrolled out of the chip row are clipped visually but keep their layout rect;
        // reject pointers outside the row's viewport so hidden pills cannot be "hit".
        if (CategoryTabScrollViewer.ActualWidth <= 0 || CategoryTabScrollViewer.ActualHeight <= 0)
            return null;
        var viewportOrigin = CategoryTabScrollViewer.TranslatePoint(new Point(0, 0), PinnedPanel);
        var viewport = new Rect(viewportOrigin.X, viewportOrigin.Y,
            CategoryTabScrollViewer.ActualWidth, CategoryTabScrollViewer.ActualHeight);
        if (!viewport.Contains(pointer))
            return null;

        foreach (var tab in _categoryTabs)
        {
            var chip = tab.Chip;
            if (chip.ActualWidth <= 0 || chip.ActualHeight <= 0)
                continue;

            var origin = chip.TranslatePoint(new Point(0, 0), PinnedPanel);
            if (new Rect(origin.X, origin.Y, chip.ActualWidth, chip.ActualHeight).Contains(pointer))
                return tab;
        }
        return null;
    }

    private void OnCategoryTabsMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (CategoryTabScrollViewer.ScrollableWidth <= 0.5)
            return;

        CategoryTabScrollViewer.ScrollToHorizontalOffset(
            CategoryTabScrollViewer.HorizontalOffset - e.Delta * 0.5);
        e.Handled = true;
    }

    private void OnAddCategoryTabClick(object sender, RoutedEventArgs e)
    {
        if (_editingCategoryId is not null)
            FinishCategoryEdit(commit: true);

        if (_startMenuManager.Categories.Count >= StartMenuConfig.MaxCategoryCount)
        {
            ShowCategoryToast($"最多只能创建 {StartMenuConfig.MaxCategoryCount} 个分类", null);
            return;
        }

        var category = _startMenuManager.AddCategory(CreateDefaultCategoryName());
        if (category is null)
            return;

        _selectedCategoryId = category.Id;
        if (SearchBox.Text.Length > 0)
            SearchBox.Text = string.Empty;
        ReloadStartItems(rebuildTabs: true, animateEntrance: true);
        ScrollSelectedChipIntoView();
        BeginCategoryEdit(category.Id, select: false);
    }

    private string CreateDefaultCategoryName()
    {
        const string baseName = "新分类";
        if (!_startMenuManager.Categories.Any(c => string.Equals(c.Name, baseName, StringComparison.OrdinalIgnoreCase)))
            return baseName;

        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{baseName} {i}";
            if (!_startMenuManager.Categories.Any(c => string.Equals(c.Name, candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }
        return baseName;
    }

    /// <summary>
    /// Deletes the category immediately and offers a 5-second undo toast above the footer
    /// (no confirmation dialog; the snapshot keeps the category order and affected items).
    /// </summary>
    private void DeleteCategory(string categoryId)
    {
        var snapshot = _startMenuManager.RemoveCategoryWithSnapshot(categoryId);
        if (snapshot is null)
            return;

        var wasSelected = string.Equals(_selectedCategoryId, categoryId, StringComparison.Ordinal);
        if (wasSelected)
            _selectedCategoryId = null;
        ReloadStartItems(rebuildTabs: true, animateEntrance: wasSelected);
        ShowCategoryToast($"已删除「{snapshot.Name}」", snapshot);
    }

    private void ShowCategoryToast(string message, CategoryRemovalSnapshot? undoSnapshot)
    {
        _pendingCategoryUndo = undoSnapshot;
        _categoryToastAnimationVersion++;
        StopCategoryToastTimer();

        CategoryToastText.Text = message;
        var canUndo = undoSnapshot is not null;
        CategoryToastSeparator.Visibility = canUndo ? Visibility.Visible : Visibility.Collapsed;
        CategoryToastUndoButton.Visibility = canUndo ? Visibility.Visible : Visibility.Collapsed;

        CategoryToast.Visibility = Visibility.Visible;
        CategoryToast.IsHitTestVisible = true;

        var translate = new TranslateTransform(0, 8);
        var scale = new ScaleTransform(0.92, 0.92);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        CategoryToast.RenderTransform = group;

        if (SystemParameters.ClientAreaAnimation)
        {
            CategoryToast.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                });
            var easeX = new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut };
            var easeY = new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1.0, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = easeX
            });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1.0, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = easeY
            });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new PowerEase { Power = 3.0, EasingMode = EasingMode.EaseOut }
            });
        }
        else
        {
            CategoryToast.BeginAnimation(UIElement.OpacityProperty, null);
            CategoryToast.Opacity = 1;
            CategoryToast.RenderTransform = Transform.Identity;
        }

        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(canUndo ? 5 : 3)
        };
        timer.Tick += OnCategoryToastTimerTick;
        _categoryToastTimer = timer;
        timer.Start();

        if (!IsActive && IsVisible)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (!_isClosingPermanently && IsVisible && !IsActive)
                {
                    try { Activate(); } catch { }
                }
            });
        }
    }

    private void OnCategoryToastUndoClick(object sender, RoutedEventArgs e)
    {
        var snapshot = _pendingCategoryUndo;
        if (snapshot is null)
            return;

        if (!_startMenuManager.RestoreCategory(snapshot))
        {
            ShowCategoryToast($"无法撤销：已达 {StartMenuConfig.MaxCategoryCount} 个分类上限", null);
            return;
        }

        StopCategoryToastTimer();
        BeginHideCategoryToast(clearPending: true);

        _selectedCategoryId = snapshot.CategoryId;
        if (SearchBox.Text.Length > 0)
            SearchBox.Text = string.Empty;
        ReloadStartItems(rebuildTabs: true, animateEntrance: true);
        ScrollSelectedChipIntoView();
    }

    private void OnCategoryToastTimerTick(object? sender, EventArgs e)
    {
        StopCategoryToastTimer();
        BeginHideCategoryToast(clearPending: true);
    }

    private void StopCategoryToastTimer()
    {
        var timer = _categoryToastTimer;
        _categoryToastTimer = null;
        if (timer is not null)
        {
            timer.Stop();
            timer.Tick -= OnCategoryToastTimerTick;
        }
    }

    private void BeginHideCategoryToast(bool clearPending)
    {
        if (clearPending)
            _pendingCategoryUndo = null;

        if (CategoryToast.Visibility != Visibility.Visible)
            return;

        _categoryToastAnimationVersion++;
        var version = _categoryToastAnimationVersion;
        StopCategoryToastTimer();
        CategoryToast.IsHitTestVisible = false;

        if (!SystemParameters.ClientAreaAnimation)
        {
            ResetCategoryToastVisual();
            return;
        }

        var fade = new DoubleAnimation(CategoryToast.Opacity, 0, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (_, _) =>
        {
            if (version != _categoryToastAnimationVersion)
                return;
            ResetCategoryToastVisual();
        };
        CategoryToast.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void ResetCategoryToastVisual()
    {
        try
        {
            CategoryToast.BeginAnimation(UIElement.OpacityProperty, null);
            if (CategoryToast.RenderTransform is TransformGroup group)
            {
                foreach (var child in group.Children)
                {
                    if (child is ScaleTransform scale)
                    {
                        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    }
                    else if (child is TranslateTransform translate)
                    {
                        translate.BeginAnimation(TranslateTransform.YProperty, null);
                    }
                }
            }
            CategoryToast.RenderTransform = Transform.Identity;
            CategoryToast.Opacity = 0;
            CategoryToast.Visibility = Visibility.Collapsed;
            CategoryToast.IsHitTestVisible = false;
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    // ===================================================================== Inline tile rename

    private void BeginTileRename(TileEntry entry)
    {
        if (_editingTileItemId is not null)
            FinishTileRename(commit: true);
        if (!_rootEntries.Contains(entry))
            return;

        var parent = entry.Name.Parent as Panel;
        if (parent is null)
            return;
        var index = parent.Children.IndexOf(entry.Name);
        if (index < 0)
            return;

        var box = new TextBox
        {
            Style = (Style)FindResource("SpTileRenameTextBoxStyle"),
            Text = entry.Item.DisplayName,
            MaxLength = StartMenuManager.MaxItemNameLength,
            Width = Math.Max(44.0, entry.Tile.Width - 10.0)
        };
        _editingTileItemId = entry.Item.Id;
        _editingTileOriginalName = entry.Item.DisplayName;
        _tileRenameBox = box;
        _tileRenameParent = parent;
        _tileRenameIndex = index;
        // UIElementCollection's indexer setter cannot overwrite an occupied slot; detach then insert.
        parent.Children.RemoveAt(index);
        parent.Children.Insert(index, box);
        box.KeyDown += OnTileRenameKeyDown;
        box.LostKeyboardFocus += OnTileRenameLostFocus;
        entry.Tile.ToolTip = null;

        if (!IsActive)
        {
            try { Activate(); } catch { }
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_isClosingPermanently || !ReferenceEquals(_tileRenameBox, box))
                return;
            try
            {
                if (!IsActive)
                    Activate();
                box.Focus();
                Keyboard.Focus(box);
                box.SelectAll();
            }
            catch
            {
                // Best-effort focus
            }
        });
    }

    private void OnTileRenameKeyDown(object sender, KeyEventArgs e)
    {
        if (_finishingTileRename || !ReferenceEquals(sender, _tileRenameBox))
            return;

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            FinishTileRename(commit: true);
        }
        else if (e.Key == Key.Space)
        {
            e.Handled = true;
            if (sender is TextBox box)
                InsertSpaceInTextBox(box);
        }
    }

    private static void InsertSpaceInTextBox(TextBox box)
    {
        var text = box.Text ?? string.Empty;
        var start = Math.Clamp(box.SelectionStart, 0, text.Length);
        var length = Math.Clamp(box.SelectionLength, 0, text.Length - start);
        if (box.MaxLength > 0 && text.Length - length >= box.MaxLength)
            return;

        box.Text = string.Concat(text.AsSpan(0, start), " ", text.AsSpan(start + length));
        box.SelectionStart = start + 1;
        box.SelectionLength = 0;
    }

    private void OnTileRenameLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_finishingTileRename || !ReferenceEquals(sender, _tileRenameBox))
            return;
        FinishTileRename(commit: true);
    }

    /// <summary>
    /// Ends inline app-name editing in place: commits the typed name (blank keeps the previous
    /// name) or restores it on cancel, then swaps the TextBox back for the tile label.
    /// </summary>
    private void FinishTileRename(bool commit)
    {
        if (_editingTileItemId is null || _tileRenameBox is null || _finishingTileRename)
            return;

        _finishingTileRename = true;
        try
        {
            var itemId = _editingTileItemId;
            var box = _tileRenameBox;
            var entry = _rootEntries.FirstOrDefault(e =>
                string.Equals(e.Item.Id, itemId, StringComparison.Ordinal));
            if (entry is not null)
            {
                if (commit)
                {
                    var newName = box.Text.Trim();
                    if (newName.Length > 0 &&
                        !string.Equals(newName, entry.Item.DisplayName, StringComparison.Ordinal))
                    {
                        if (_startMenuManager.RenameItem(itemId, newName))
                        {
                            var stored = _startMenuManager.Items
                                .FirstOrDefault(i => string.Equals(i.Id, itemId, StringComparison.Ordinal))?.DisplayName;
                            entry.Name.Text = string.IsNullOrEmpty(stored) ? newName : stored;
                        }
                    }
                    entry.Tile.ToolTip = entry.Name.Text;
                }
                else if (_editingTileOriginalName is not null)
                {
                    entry.Name.Text = _editingTileOriginalName;
                    entry.Tile.ToolTip = entry.Name.Text;
                }

                if (_tileRenameParent is not null && _tileRenameIndex >= 0 &&
                    _tileRenameIndex < _tileRenameParent.Children.Count &&
                    ReferenceEquals(_tileRenameParent.Children[_tileRenameIndex], box))
                {
                    _tileRenameParent.Children.RemoveAt(_tileRenameIndex);
                    _tileRenameParent.Children.Insert(_tileRenameIndex, entry.Name);
                }
            }
        }
        finally
        {
            _finishingTileRename = false;
            _editingTileItemId = null;
            _tileRenameBox = null;
            _tileRenameParent = null;
            _tileRenameIndex = -1;
            _editingTileOriginalName = null;
            _lastTileRenameEndedAt = Environment.TickCount64;
        }
    }

    // ===================================================================== Inline category editing

    private void BeginCategoryEdit(string categoryId, bool select)
    {
        _chipDragCandidate = null;
        if (_editingCategoryId is not null)
            FinishCategoryEdit(commit: true);

        if (select && !string.Equals(_selectedCategoryId, categoryId, StringComparison.Ordinal))
            SelectCategoryTab(categoryId);

        var tab = _categoryTabs.FirstOrDefault(t => string.Equals(t.CategoryId, categoryId, StringComparison.Ordinal));
        if (tab is null)
            return;

        var box = new TextBox
        {
            Style = (Style)FindResource("SpChipEditTextBoxStyle"),
            Text = tab.Label.Text,
            MaxLength = StartMenuManager.MaxCategoryNameLength
        };
        _editingCategoryId = categoryId;
        _editingCategoryOriginalName = tab.Label.Text;
        _categoryEditBox = box;
        tab.Chip.Content = box;
        box.KeyDown += OnCategoryEditKeyDown;
        box.LostKeyboardFocus += OnCategoryEditLostFocus;

        if (!IsActive)
        {
            try { Activate(); } catch { }
        }

        ScrollSelectedChipIntoView();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_isClosingPermanently || !ReferenceEquals(_categoryEditBox, box))
                return;
            try
            {
                if (!IsActive)
                    Activate();
                box.Focus();
                Keyboard.Focus(box);
                box.SelectAll();
            }
            catch
            {
                // Best-effort focus
            }
        });
    }

    private void OnCategoryEditKeyDown(object sender, KeyEventArgs e)
    {
        if (_finishingCategoryEdit || !ReferenceEquals(sender, _categoryEditBox))
            return;

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            FinishCategoryEdit(commit: true);
        }
        else if (e.Key == Key.Space)
        {
            // Insert manually so the key never bubbles to the RadioButton and toggles it.
            e.Handled = true;
            if (sender is TextBox box)
                InsertSpaceInTextBox(box);
        }
    }

    private void OnCategoryEditLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_finishingCategoryEdit || !ReferenceEquals(sender, _categoryEditBox))
            return;
        FinishCategoryEdit(commit: true);
    }

    /// <summary>
    /// Ends inline editing in place (no chip rebuild): commits the typed name (blank keeps the
    /// previous name) or restores it on cancel, then swaps the TextBox back for the TextBlock.
    /// </summary>
    private void FinishCategoryEdit(bool commit)
    {
        if (_editingCategoryId is null || _categoryEditBox is null || _finishingCategoryEdit)
            return;

        _finishingCategoryEdit = true;
        try
        {
            var categoryId = _editingCategoryId;
            var box = _categoryEditBox;
            var tab = _categoryTabs.FirstOrDefault(t => string.Equals(t.CategoryId, categoryId, StringComparison.Ordinal));
            if (tab is not null)
            {
                if (commit)
                {
                    var newName = box.Text.Trim();
                    if (newName.Length > 0 && !string.Equals(newName, tab.Label.Text, StringComparison.Ordinal))
                    {
                        if (_startMenuManager.RenameCategory(categoryId, newName))
                        {
                            var stored = _startMenuManager.Categories
                                .FirstOrDefault(c => string.Equals(c.Id, categoryId, StringComparison.Ordinal))?.Name;
                            if (!string.IsNullOrEmpty(stored))
                                tab.Label.Text = stored;
                            UpdateCategoryChipToolTip(tab);
                        }
                    }
                }
                else if (_editingCategoryOriginalName is not null)
                {
                    tab.Label.Text = _editingCategoryOriginalName;
                    UpdateCategoryChipToolTip(tab);
                }

                if (!ReferenceEquals(tab.Chip.Content, tab.Label))
                    tab.Chip.Content = tab.Label;
            }
        }
        finally
        {
            _finishingCategoryEdit = false;
            _editingCategoryId = null;
            _categoryEditBox = null;
            _editingCategoryOriginalName = null;
        }
    }

    // ===================================================================== Category chip drag-reorder

    private void OnCategoryChipPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _isChipDragging || _editingCategoryId is not null)
            return;
        if (sender is not RadioButton chip)
            return;
        var tab = _categoryTabs.FirstOrDefault(t => ReferenceEquals(t.Chip, chip));
        if (tab?.CategoryId is null)
            return;

        _chipDragCandidate = chip;
        _chipDragStartPoint = e.GetPosition(CategoryTabPanel);
    }

    private void OnCategoryChipPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _chipDragCandidate = null;
            return;
        }

        var position = e.GetPosition(CategoryTabPanel);
        if (!_isChipDragging)
        {
            if (_chipDragCandidate is null)
                return;
            if (Math.Abs(position.X - _chipDragStartPoint.X) < 6 &&
                Math.Abs(position.Y - _chipDragStartPoint.Y) < 6)
                return;

            var tab = _categoryTabs.FirstOrDefault(t => ReferenceEquals(t.Chip, _chipDragCandidate));
            if (tab?.CategoryId is null)
            {
                _chipDragCandidate = null;
                return;
            }
            BeginChipDrag(tab, position);
        }

        if (_isChipDragging)
        {
            UpdateChipDrag(position);
            e.Handled = true;
        }
    }

    private void OnCategoryChipPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _chipDragCandidate = null;
        if (!_isChipDragging)
            return;

        e.Handled = true;
        UpdateChipDrag(e.GetPosition(CategoryTabPanel));
        EndChipDrag(commit: true);
    }

    private void OnCategoryChipLostCapture(object sender, MouseEventArgs e)
    {
        if (_isChipDragging && !_endingChipDrag)
            EndChipDrag(commit: false);
        _chipDragCandidate = null;
    }

    private void BeginChipDrag(CategoryTabRef tab, Point pointer)
    {
        var customTabs = _categoryTabs.Where(t => t.CategoryId is not null).ToList();
        var index = customTabs.IndexOf(tab);
        if (index < 0)
            return;

        _chipDragTabs = customTabs;
        _chipDragTab = tab;
        _chipDragChip = tab.Chip;
        _chipDragIndex = index;
        _chipPreviewIndex = index;
        _chipSlotCenters.Clear();
        _chipSlotWidths.Clear();
        // Measure pure layout slots: drop any leftover pop/press/settle transform first.
        foreach (var t in customTabs)
            t.Chip.RenderTransform = Transform.Identity;
        foreach (var t in customTabs)
        {
            var origin = t.Chip.TranslatePoint(new Point(0, 0), CategoryTabPanel);
            _chipSlotWidths.Add(t.Chip.ActualWidth);
            _chipSlotCenters.Add(origin.X + t.Chip.ActualWidth / 2.0);
        }

        _chipDragRestCenterX = _chipSlotCenters[index];
        _chipDragGrabOffsetX = pointer.X - _chipDragRestCenterX;
        _isChipDragging = true;

        var chip = tab.Chip;
        chip.Tag = DragChipTag;
        chip.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform(1, 1);
        var translate = new TranslateTransform(0, 0);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        _chipDragScale = scale;
        _chipDragTranslate = translate;
        chip.RenderTransform = group;
        Panel.SetZIndex(chip, 100);
        chip.CaptureMouse();

        if (SystemParameters.ClientAreaAnimation)
        {
            scale.ScaleX = 0.98;
            scale.ScaleY = 0.98;
            var duration = TimeSpan.FromMilliseconds(170);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.06, duration)
            {
                EasingFunction = new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut }
            });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.06, duration)
            {
                EasingFunction = new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut }
            });
        }
        else
        {
            scale.ScaleX = 1.06;
            scale.ScaleY = 1.06;
        }

        UpdateChipDrag(pointer);
    }

    private void UpdateChipDrag(Point pointer)
    {
        if (!_isChipDragging || _chipDragTranslate is null || _chipDragChip is null)
            return;

        _chipDragTranslate.X = pointer.X - _chipDragGrabOffsetX - _chipDragRestCenterX;

        var finalIndex = ComputeChipFinalIndex(pointer);
        if (finalIndex != _chipPreviewIndex)
        {
            _chipPreviewIndex = finalIndex;
            RetargetChipPreview(finalIndex);
        }
    }

    private int ComputeChipFinalIndex(Point pointer)
    {
        var count = _chipDragTabs.Count;
        if (count <= 1)
            return 0;

        var insertion = 0;
        while (insertion < count && pointer.X > _chipSlotCenters[insertion])
            insertion++;

        var finalIndex = insertion > _chipDragIndex ? insertion - 1 : insertion;
        return Math.Clamp(finalIndex, 0, count - 1);
    }

    /// <summary>
    /// Live preview: chips between the source and target slot shift over with a springy
    /// BackEase overshoot, while the dragged chip itself tracks the pointer 1:1.
    /// </summary>
    private void RetargetChipPreview(int finalIndex)
    {
        var count = _chipDragTabs.Count;
        if (count <= 1 || _chipSlotCenters.Count != count)
            return;

        var order = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            if (i != _chipDragIndex)
                order.Add(i);
        }
        order.Insert(Math.Clamp(finalIndex, 0, order.Count), _chipDragIndex);

        var cursor = _chipSlotCenters[0] - _chipSlotWidths[0] / 2.0;
        var targets = new double[count];
        foreach (var idx in order)
        {
            targets[idx] = cursor + _chipSlotWidths[idx] / 2.0;
            cursor += _chipSlotWidths[idx] + CategoryChipGap;
        }

        for (var i = 0; i < count; i++)
        {
            if (i == _chipDragIndex)
                continue;

            var chip = _chipDragTabs[i].Chip;
            var dx = targets[i] - _chipSlotCenters[i];
            var transform = EnsureChipTranslate(chip);
            AnimateTransformTo(transform, dx, 0, 220, bounce: true, onCompleted: () =>
            {
                if (!_isChipDragging && ReferenceEquals(chip.RenderTransform, transform))
                    chip.RenderTransform = Transform.Identity;
            });
        }
    }

    private static TranslateTransform EnsureChipTranslate(RadioButton chip)
    {
        if (chip.RenderTransform is TranslateTransform existing)
            return existing;

        var created = new TranslateTransform(0, 0);
        chip.RenderTransform = created;
        return created;
    }

    private void EndChipDrag(bool commit)
    {
        if (!_isChipDragging)
            return;

        _endingChipDrag = true;
        var oldIndex = _chipDragIndex;
        var finalIndex = _chipPreviewIndex;
        var customTabs = _chipDragTabs.ToList();
        var dragTab = _chipDragTab;
        var dragChip = _chipDragChip;
        var dragScale = _chipDragScale;
        var dragTranslate = _chipDragTranslate;
        var dragGroup = dragChip?.RenderTransform as TransformGroup;

        // Capture where each chip is visually right now (rest slot + current offset) BEFORE
        // dropping transforms. Measuring new layout slots while the preview/drag transforms are
        // still applied would yield "old slot -> new slot" instead of "release point -> new slot".
        var oldVisualCenters = new Dictionary<RadioButton, double>(customTabs.Count);
        if (_chipSlotCenters.Count == customTabs.Count)
        {
            for (var i = 0; i < customTabs.Count; i++)
            {
                var chip = customTabs[i].Chip;
                double offset;
                if (ReferenceEquals(chip, dragChip))
                    offset = dragTranslate?.X ?? 0;
                else if (chip.RenderTransform is TranslateTransform previewTranslate)
                    offset = previewTranslate.X;
                else
                    offset = 0;
                oldVisualCenters[chip] = _chipSlotCenters[i] + offset;
            }
        }
        var draggedScaleNow = dragScale?.ScaleX ?? 1.06;

        if (dragChip is not null)
        {
            if (dragChip.IsMouseCaptured)
                dragChip.ReleaseMouseCapture();
            if (dragChip.Tag is string tag && tag == DragChipTag)
                dragChip.Tag = null;
        }
        ResetChipDragState();
        _lastChipDragEndedAt = Environment.TickCount64;

        var moved = commit &&
                    dragTab is not null &&
                    oldIndex >= 0 &&
                    finalIndex >= 0 &&
                    finalIndex != oldIndex &&
                    _startMenuManager.MoveCategory(oldIndex, finalIndex);

        if (moved)
        {
            // Drop preview/drag transforms first so the measured centers below are pure layout
            // slots, then reorder and compute the FLIP delta from the release-time visual centers.
            foreach (var t in customTabs)
                t.Chip.RenderTransform = Transform.Identity;

            // A previous settle may still hold a transform on the trailing "+" capsule; drop it
            // so the captured center is a pure layout slot, same rule as the chips above.
            if (AddCategoryButton.RenderTransform is TranslateTransform)
                AddCategoryButton.RenderTransform = Transform.Identity;

            var addBtnOldCenter = AddCategoryButton.TranslatePoint(new Point(0, 0), CategoryTabPanel).X
                + AddCategoryButton.ActualWidth / 2.0;

            ReorderCategoryChips(customTabs);
            CategoryTabPanel.UpdateLayout();

            // The capsule flows after the last chip, so slide it with the same FLIP spring the
            // chips use instead of letting it jump to its new slot.
            var addBtnNewCenter = AddCategoryButton.TranslatePoint(new Point(0, 0), CategoryTabPanel).X
                + AddCategoryButton.ActualWidth / 2.0;
            var addBtnDx = addBtnOldCenter - addBtnNewCenter;
            if (Math.Abs(addBtnDx) >= 0.5 && SystemParameters.ClientAreaAnimation)
            {
                var addBtnTranslate = new TranslateTransform(addBtnDx, 0);
                AddCategoryButton.RenderTransform = addBtnTranslate;
                AnimateTransformTo(addBtnTranslate, 0, 0, 220, bounce: true, onCompleted: () =>
                {
                    if (ReferenceEquals(AddCategoryButton.RenderTransform, addBtnTranslate))
                        AddCategoryButton.RenderTransform = Transform.Identity;
                });
            }

            foreach (var t in customTabs)
            {
                var chip = t.Chip;
                if (chip.ActualWidth <= 0 || !oldVisualCenters.TryGetValue(chip, out var oldCenter))
                    continue;

                var origin = chip.TranslatePoint(new Point(0, 0), CategoryTabPanel);
                var newCenter = origin.X + chip.ActualWidth / 2.0;
                var dx = oldCenter - newCenter;

                if (ReferenceEquals(chip, dragChip))
                {
                    chip.RenderTransformOrigin = new Point(0.5, 0.5);
                    var scale = new ScaleTransform(draggedScaleNow, draggedScaleNow);
                    var translate = new TranslateTransform(dx, 0);
                    var group = new TransformGroup();
                    group.Children.Add(scale);
                    group.Children.Add(translate);
                    chip.RenderTransform = group;

                    if (SystemParameters.ClientAreaAnimation)
                    {
                        scale.BeginAnimation(ScaleTransform.ScaleXProperty,
                            new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(240))
                            {
                                EasingFunction = new BackEase { Amplitude = 0.18, EasingMode = EasingMode.EaseOut }
                            });
                        scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                            new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(240))
                            {
                                EasingFunction = new BackEase { Amplitude = 0.18, EasingMode = EasingMode.EaseOut }
                            });
                    }
                    AnimateTransformTo(translate, 0, 0, 240, bounce: true, onCompleted: () =>
                    {
                        Panel.SetZIndex(chip, 0);
                        if (!_isChipDragging && ReferenceEquals(chip.RenderTransform, group))
                            chip.RenderTransform = Transform.Identity;
                    });
                }
                else
                {
                    var translate = new TranslateTransform(dx, 0);
                    chip.RenderTransform = translate;
                    AnimateTransformTo(translate, 0, 0, 190, bounce: false, onCompleted: () =>
                    {
                        if (!_isChipDragging && ReferenceEquals(chip.RenderTransform, translate))
                            chip.RenderTransform = Transform.Identity;
                    });
                }
            }
            return;
        }

        // Not moved (or cancelled): spring every chip back to its resting slot.
        foreach (var t in customTabs)
        {
            var chip = t.Chip;
            if (ReferenceEquals(chip, dragChip))
            {
                if (dragScale is not null)
                {
                    var current = dragScale.ScaleX;
                    dragScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    dragScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    if (SystemParameters.ClientAreaAnimation)
                    {
                        dragScale.ScaleX = current;
                        dragScale.ScaleY = current;
                        var easeX = new PowerEase { Power = 3.0, EasingMode = EasingMode.EaseOut };
                        var easeY = new PowerEase { Power = 3.0, EasingMode = EasingMode.EaseOut };
                        dragScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                            new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = easeX });
                        dragScale.BeginAnimation(ScaleTransform.ScaleYProperty,
                            new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = easeY });
                    }
                    else
                    {
                        dragScale.ScaleX = 1;
                        dragScale.ScaleY = 1;
                    }
                }

                if (dragTranslate is not null)
                {
                    AnimateTransformTo(dragTranslate, 0, 0, 190, bounce: false, onCompleted: () =>
                    {
                        Panel.SetZIndex(chip, 0);
                        if (!_isChipDragging && ReferenceEquals(chip.RenderTransform, dragGroup))
                            chip.RenderTransform = Transform.Identity;
                    });
                }
                else
                {
                    Panel.SetZIndex(chip, 0);
                }
            }
            else if (chip.RenderTransform is TranslateTransform translate)
            {
                AnimateTransformTo(translate, 0, 0, 180, bounce: false, onCompleted: () =>
                {
                    if (!_isChipDragging && ReferenceEquals(chip.RenderTransform, translate))
                        chip.RenderTransform = Transform.Identity;
                });
            }
        }
    }

    private void ReorderCategoryChips(List<CategoryTabRef> customTabs)
    {
        var appsTab = _categoryTabs.FirstOrDefault(t => t.CategoryId is null);
        var byId = new Dictionary<string, CategoryTabRef>(StringComparer.Ordinal);
        foreach (var t in customTabs)
        {
            if (t.CategoryId is not null)
                byId[t.CategoryId] = t;
        }

        var ordered = new List<CategoryTabRef>(customTabs.Count);
        foreach (var category in _startMenuManager.Categories)
        {
            if (byId.TryGetValue(category.Id, out var tab))
                ordered.Add(tab);
        }
        foreach (var t in customTabs)
        {
            if (!ordered.Contains(t))
                ordered.Add(t);
        }

        CategoryTabPanel.Children.Clear();
        if (appsTab is not null)
            CategoryTabPanel.Children.Add(appsTab.Chip);
        foreach (var t in ordered)
            CategoryTabPanel.Children.Add(t.Chip);
        // Keep the trailing "+" capsule last so reordered categories never push it off the row end.
        CategoryTabPanel.Children.Add(AddCategoryButton);

        _categoryTabs.Clear();
        if (appsTab is not null)
            _categoryTabs.Add(appsTab);
        _categoryTabs.AddRange(ordered);
    }

    private void ResetChipDragState()
    {
        _chipDragCandidate = null;
        _chipDragChip = null;
        _chipDragTab = null;
        _chipDragTabs = [];
        _chipSlotCenters.Clear();
        _chipSlotWidths.Clear();
        _chipDragIndex = -1;
        _chipPreviewIndex = -1;
        _chipDragScale = null;
        _chipDragTranslate = null;
        _isChipDragging = false;
        _endingChipDrag = false;
    }

    /// <summary>
    /// Click "duang": only the capsule background (and a soft accent halo) squash-and-springs
    /// with an overshoot; the label glyphs stay 1:1 so text never looks squashed or blurry.
    /// </summary>
    private static void AnimateChipPop(RadioButton chip)
    {
        if (!SystemParameters.ClientAreaAnimation)
            return;

        chip.ApplyTemplate();
        var bd = chip.Template.FindName("Bd", chip) as FrameworkElement;
        var halo = chip.Template.FindName("Halo", chip) as FrameworkElement;

        if (bd is not null)
            AnimateChipPill(bd);
        if (halo is not null)
            AnimateChipHalo(halo);
    }

    private static void AnimateChipPill(FrameworkElement bd)
    {
        bd.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform(0.86, 0.9);
        bd.RenderTransform = scale;

        var duration = TimeSpan.FromMilliseconds(380);
        var animX = new DoubleAnimationUsingKeyFrames { Duration = duration };
        animX.KeyFrames.Add(new EasingDoubleKeyFrame(1.14, KeyTime.FromPercent(0.28))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        animX.KeyFrames.Add(new EasingDoubleKeyFrame(0.955, KeyTime.FromPercent(0.60))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });
        animX.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        animX.Completed += (_, _) =>
        {
            if (!ReferenceEquals(bd.RenderTransform, scale))
                return;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            bd.RenderTransform = Transform.Identity;
        };

        var animY = new DoubleAnimationUsingKeyFrames { Duration = duration };
        animY.KeyFrames.Add(new EasingDoubleKeyFrame(1.08, KeyTime.FromPercent(0.28))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        animY.KeyFrames.Add(new EasingDoubleKeyFrame(0.98, KeyTime.FromPercent(0.60))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });
        animY.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
    }

    private static void AnimateChipHalo(FrameworkElement halo)
    {
        halo.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform(0.88, 0.88);
        halo.RenderTransform = scale;

        var duration = TimeSpan.FromMilliseconds(380);
        var fade = new DoubleAnimationUsingKeyFrames { Duration = duration };
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0.9, KeyTime.FromPercent(0.20))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromPercent(0.75))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        });
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));

        DoubleAnimationUsingKeyFrames MakeScaleAnim()
        {
            var anim = new DoubleAnimationUsingKeyFrames { Duration = duration };
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.18, KeyTime.FromPercent(0.36))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.06, KeyTime.FromPercent(0.68))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromPercent(1.0))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            return anim;
        }

        var animX = MakeScaleAnim();
        animX.Completed += (_, _) =>
        {
            if (!ReferenceEquals(halo.RenderTransform, scale))
                return;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            halo.BeginAnimation(UIElement.OpacityProperty, null);
            halo.RenderTransform = Transform.Identity;
            halo.Opacity = 0;
        };

        halo.BeginAnimation(UIElement.OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, MakeScaleAnim());
    }

    /// <summary>
    /// Light "duang" entrance for the first visible tiles after switching categories: each tile
    /// pops in with a small BackEase overshoot, staggered row-major. Only RenderTransform and
    /// Opacity are animated (no layout, no permanent objects); tiles that get replaced by a drag
    /// or reorder animation are left alone.
    /// </summary>
    private void AnimateCategorySwitchEntrance()
    {
        if (!SystemParameters.ClientAreaAnimation)
            return;

        var animated = 0;
        foreach (var entry in _rootEntries)
        {
            if (animated >= CategoryEntranceTileCount)
                break;
            var tile = entry.Tile;
            if (tile.Visibility != Visibility.Visible)
                continue;

            var delayMs = animated * 14;
            var delay = TimeSpan.FromMilliseconds(delayMs);
            var duration = TimeSpan.FromMilliseconds(230);

            tile.RenderTransformOrigin = new Point(0.5, 0.5);
            var scale = new ScaleTransform(0.92, 0.92);
            var translate = new TranslateTransform(0, 6);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(translate);
            tile.RenderTransform = group;
            tile.Opacity = 0;

            var scaleX = new DoubleAnimation(0.92, 1.0, duration)
            {
                BeginTime = delay,
                EasingFunction = new BackEase { Amplitude = 0.18, EasingMode = EasingMode.EaseOut }
            };
            scaleX.Completed += (_, _) =>
            {
                if (!ReferenceEquals(tile.RenderTransform, group))
                    return;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                translate.BeginAnimation(TranslateTransform.YProperty, null);
                tile.BeginAnimation(UIElement.OpacityProperty, null);
                tile.RenderTransform = Transform.Identity;
                tile.Opacity = 1;
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1.0, duration)
            {
                BeginTime = delay,
                EasingFunction = new BackEase { Amplitude = 0.18, EasingMode = EasingMode.EaseOut }
            });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(200))
            {
                BeginTime = delay,
                EasingFunction = new PowerEase { Power = 3.0, EasingMode = EasingMode.EaseOut }
            });
            tile.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160))
            {
                BeginTime = delay,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            animated++;
        }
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
        RemoveModeButton.ToolTip = active ? "完成管理" : "管理应用";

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
            RemoveModeButton.ToolTip = "管理应用";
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
            ReloadStartItems(rebuildTabs: false);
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
        if (_editingTileItemId is not null || _editingCategoryId is not null)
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
        if (_dragDropTab is null)
        {
            // Fast releases can skip the hover update; re-test the release point once.
            var releaseTab = FindDropTabAt(e.GetPosition(PinnedPanel));
            if (releaseTab is not null)
                SetDragTabHighlight(releaseTab);
        }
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
        entry.Tile.BeginAnimation(UIElement.OpacityProperty, null);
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

        // Hovering a category tab turns the release into "file under this category": park the
        // tile preview at its source slot and tint the tab instead of running the reorder preview.
        var dropTab = FindDropTabAt(pointer);
        if (!ReferenceEquals(dropTab, _dragDropTab))
        {
            SetDragTabHighlight(dropTab);
            if (dropTab is not null && _previewFinalIndex != _dragIndex)
                RetargetPreview(_dragIndex);
        }
        if (dropTab is not null)
            return;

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
        _dragEntry.Tile.BeginAnimation(UIElement.OpacityProperty, null);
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
        var dropTab = _dragDropTab;
        var oldCenters = CaptureTileCenters();
        CleanupDrag();

        _lastDragEndedAt = Environment.TickCount64;

        if (commit && dropTab is not null && draggedId is not null)
        {
            // Released over a tab: file the app under that category (null = the "Apps" tab).
            if (_startMenuManager.MoveItemToCategory(draggedId, dropTab.CategoryId))
                ReloadStartItems(rebuildTabs: false);
            else
                AnimatePreviewsToRest();
            return;
        }

        if (commit && draggedId is not null && finalIndex >= 0 && finalIndex != oldIndex &&
            _startMenuManager.MoveItemWithinCategory(oldIndex, finalIndex, _selectedCategoryId))
        {
            ReloadStartItems(rebuildTabs: false);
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
                _dragEntry.Tile.BeginAnimation(UIElement.OpacityProperty, null);
                _dragEntry.Tile.Opacity = 1.0;
                if (_dragEntry.Tile.IsMouseCaptured)
                    _dragEntry.Tile.ReleaseMouseCapture();
            }

            if (_ghostAdorner is not null && _dragAdornerLayer is not null)
                _dragAdornerLayer.Remove(_ghostAdorner);
            if (_dropAdorner is not null && _dragAdornerLayer is not null)
                _dragAdornerLayer.Remove(_dropAdorner);

            if (_dragDropTab is not null)
                _dragDropTab.Chip.Tag = null; // clear any drag-time drop highlight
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
        _dragDropTab = null;
        _dragSlotCount = 0;
        _isDragging = false;
        _endingDrag = false;
    }

    // ===================================================================== Add-app view (picker)

    private void OnAddAppClick(object sender, RoutedEventArgs e)
    {
        if (_isDragging)
            CancelDrag();
        if (_isChipDragging)
            EndChipDrag(commit: false);
        if (_editingCategoryId is not null)
            FinishCategoryEdit(commit: true);
        if (_editingTileItemId is not null)
            FinishTileRename(commit: true);
        BeginHideCategoryToast(clearPending: true);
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

    // ===================================================================== All-apps view

    private void OnAllAppsClick(object sender, RoutedEventArgs e)
    {
        if (_isDragging)
            CancelDrag();
        if (_isChipDragging)
            EndChipDrag(commit: false);
        if (_editingCategoryId is not null)
            FinishCategoryEdit(commit: true);
        if (_editingTileItemId is not null)
            FinishTileRename(commit: true);
        BeginHideCategoryToast(clearPending: true);
        if (_removeMode)
            SetRemoveMode(false);

        _isPickerOpen = false;
        _pickerGeneration++;
        CancelPickerIconLoads();
        PickerView.Visibility = Visibility.Collapsed;

        _isAllAppsOpen = true;
        RootView.Visibility = Visibility.Collapsed;
        AllAppsView.Visibility = Visibility.Visible;

        ResetAllAppsState();
        if (SearchBox.Text.Length > 0)
            SearchBox.Text = string.Empty; // triggers ApplyAllAppsFilter with no rows yet

        SearchPlaceholder.Text = "搜索所有应用...";
        SearchPlaceholder.Visibility = Visibility.Visible;
        AllAppsCountText.Text = string.Empty;
        AllAppsEmptyHint.Text = "正在读取所有应用...";
        AllAppsEmptyHint.Visibility = Visibility.Visible;
        AllAppsScrollViewer.ScrollToTop();

        var generation = ++_allAppsGeneration;
        _ = LoadAllAppsAsync(generation);
        SearchBox.Focus();
    }

    private async Task LoadAllAppsAsync(int generation)
    {
        IReadOnlyList<AllAppsItem> items;
        try
        {
            items = await Task.Run(AllAppsCatalog.Enumerate).ConfigureAwait(false);
        }
        catch
        {
            items = [];
        }

        if (generation != _allAppsGeneration || _isClosingPermanently)
            return;

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (generation != _allAppsGeneration || _isClosingPermanently || !_isAllAppsOpen)
                return;
            PopulateAllApps(items);
        });
    }

    private void PopulateAllApps(IReadOnlyList<AllAppsItem> items)
    {
        ResetAllAppsState();
        _allAppsItems = items;
        _allAppsIconCts = new CancellationTokenSource();

        foreach (var group in AllAppsCatalog.GroupItems(items))
        {
            var header = BuildAllAppsSectionHeader(group.Letter, _allAppsSections.Count == 0);
            var section = new AllAppsSection { Header = header };
            _allAppsSections.Add(section);
            AllAppsPanel.Children.Add(header);

            foreach (var item in group.Items)
            {
                var row = BuildAllAppsRow(item);
                section.Rows.Add(row);
                _allAppsRows.Add(row);
                AllAppsPanel.Children.Add(row.Container);
            }
        }

        ApplyAllAppsFilter();
    }

    private static TextBlock BuildAllAppsSectionHeader(string letter, bool isFirst)
    {
        var header = new TextBlock
        {
            Text = letter,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(10, isFirst ? 2 : 12, 0, 3),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        header.SetResourceReference(TextBlock.ForegroundProperty, "SpTextSecondaryBrush");
        return header;
    }

    private AllAppsRowEntry BuildAllAppsRow(AllAppsItem item)
    {
        var chevronRotate = new RotateTransform(0);
        var chevron = new TextBlock
        {
            Text = "\uE76C",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 0, 2, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = chevronRotate,
            Visibility = item.IsFolder ? Visibility.Visible : Visibility.Collapsed
        };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "SpTextSecondaryBrush");

        var nameText = new TextBlock
        {
            Text = item.DisplayName,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(10, 0, 0, 0)
        };
        nameText.SetResourceReference(TextBlock.ForegroundProperty, "SpTextPrimaryBrush");

        var iconHost = new Grid
        {
            Width = 28,
            Height = 28,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (item.IsFolder)
        {
            // 2×2 preview of the first four child icons (same language as the planned folder tile).
            var miniGrid = new Grid
            {
                Width = AllAppsMiniIconDip * 2 + 2,
                Height = AllAppsMiniIconDip * 2 + 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            miniGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            miniGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            miniGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            miniGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var count = Math.Min(4, item.Children.Count);
            for (var i = 0; i < count; i++)
            {
                var child = item.Children[i];
                var (cell, image, fallback) = BuildAllAppsIconCell(child.DisplayName, AllAppsMiniIconDip);
                Grid.SetRow(cell, i / 2);
                Grid.SetColumn(cell, i % 2);
                miniGrid.Children.Add(cell);
                EnqueueAllAppsIcon(child.TargetPath, image, fallback, AllAppsMiniIconDip);
            }
            iconHost.Children.Add(miniGrid);
        }
        else
        {
            var (cell, image, fallback) = BuildAllAppsIconCell(item.DisplayName, AllAppsRowIconDip);
            iconHost.Children.Add(cell);
            if (!string.IsNullOrWhiteSpace(item.TargetPath))
                EnqueueAllAppsIcon(item.TargetPath, image, fallback, AllAppsRowIconDip);
        }

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(iconHost, 0);
        Grid.SetColumn(nameText, 1);
        Grid.SetColumn(chevron, 2);
        content.Children.Add(iconHost);
        content.Children.Add(nameText);
        content.Children.Add(chevron);

        var header = new Button
        {
            Style = (Style)FindResource("SpAllAppsRowStyle"),
            Content = content,
            ToolTip = item.IsFolder ? $"{item.DisplayName}（{item.Children.Count} 项）" : item.DisplayName
        };

        var container = new StackPanel();
        container.Children.Add(header);

        var row = new AllAppsRowEntry
        {
            Item = item,
            Container = container,
            HeaderButton = header,
            ChevronRotate = chevronRotate
        };
        header.Tag = row;

        if (item.IsFolder)
        {
            header.Click += OnAllAppsFolderClick;
            header.ContextMenu = BuildAllAppsFolderContextMenu(row);
            var childrenPanel = new WrapPanel
            {
                Margin = new Thickness(30, 2, 0, 6),
                Visibility = Visibility.Collapsed,
                Opacity = 0
            };
            row.ChildrenPanel = childrenPanel;
            container.Children.Add(childrenPanel);
        }
        else
        {
            header.Click += OnAllAppsStandaloneClick;
            header.ContextMenu = BuildAllAppsEntryContextMenu(item.DisplayName, item.TargetPath);
        }

        return row;
    }

    private static (Grid Cell, Image Image, TextBlock Fallback) BuildAllAppsIconCell(string displayName, double dip)
    {
        var image = new Image
        {
            Width = dip,
            Height = dip,
            Stretch = Stretch.Uniform,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        var fallback = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(displayName) ? "?" : displayName.Trim()[..1].ToUpperInvariant(),
            FontSize = Math.Max(7.0, dip * 0.55),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        fallback.SetResourceReference(TextBlock.ForegroundProperty, "SpTextPrimaryBrush");

        var cell = new Grid
        {
            Width = dip + 1,
            Height = dip + 1,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        cell.Children.Add(image);
        cell.Children.Add(fallback);
        return (cell, image, fallback);
    }

    private void OnAllAppsStandaloneClick(object sender, RoutedEventArgs e)
    {
        if (_isClosingPermanently || sender is not Button { Tag: AllAppsRowEntry row })
            return;

        var target = row.Item.TargetPath;
        if (string.IsNullOrWhiteSpace(target))
            return;

        var name = row.Item.DisplayName;
        HidePanel();
        LaunchAllAppsTarget(name, target);
    }

    private void OnAllAppsChildClick(object sender, RoutedEventArgs e)
    {
        if (_isClosingPermanently || sender is not Button { Tag: AllAppsChildEntry entry })
            return;

        var target = entry.App.TargetPath;
        if (string.IsNullOrWhiteSpace(target))
            return;

        var name = entry.App.DisplayName;
        HidePanel();
        LaunchAllAppsTarget(name, target);
    }

    private void LaunchAllAppsTarget(string displayName, string targetPath, bool asAdmin = false)
    {
        try
        {
            _shellService.OpenPath(targetPath, null, asAdmin);
        }
        catch (Exception ex)
        {
            if (asAdmin && ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1223 })
                return; // User cancelled the UAC elevation prompt
            MessageBox.Show($"无法启动 \"{displayName}\"：{ex.Message}", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool IsAllAppsEntryInStartMenu(string? targetPath)
    {
        var key = BoxManager.NormalizeTargetPathForComparison(targetPath);
        if (string.IsNullOrEmpty(key))
            return false;

        return _startMenuManager.Items.Any(i =>
            string.Equals(
                BoxManager.NormalizeTargetPathForComparison(i.TargetPath),
                key,
                StringComparison.OrdinalIgnoreCase));
    }

    private ContextMenu BuildAllAppsEntryContextMenu(string displayName, string? targetPath)
    {
        var menu = ThemePalette.CreateThemedContextMenu();
        WireContextMenuDismissTracking(menu);

        var openItem = new MenuItem { Header = "打开" };
        openItem.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(targetPath))
                return;
            DismissPanelAfterContextMenuAction();
            LaunchAllAppsTarget(displayName, targetPath);
        };
        menu.Items.Add(openItem);

        if (CanRunAsAdmin(targetPath))
        {
            var adminItem = new MenuItem { Header = "以管理员身份运行" };
            adminItem.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(targetPath))
                    return;
                DismissPanelAfterContextMenuAction();
                LaunchAllAppsTarget(displayName, targetPath, asAdmin: true);
            };
            menu.Items.Add(adminItem);
        }

        var revealTarget = ResolveRevealTarget(targetPath);
        if (revealTarget is not null)
        {
            var revealItem = new MenuItem { Header = "打开文件所在位置" };
            revealItem.Click += (_, _) =>
            {
                DismissPanelAfterContextMenuAction();
                _shellService.RevealInExplorer(revealTarget);
            };
            menu.Items.Add(revealItem);
        }

        menu.Items.Add(new Separator());

        var addItem = new MenuItem { Header = "添加到开始菜单" };
        addItem.Click += (_, _) =>
        {
            _menuActionInvokedAt = Environment.TickCount64;
            if (string.IsNullOrWhiteSpace(targetPath))
                return;
            if (_startMenuManager.AddItem(targetPath, displayName))
                ShowCategoryToast("已添加到开始菜单", null);
        };
        menu.Opened += (_, _) =>
        {
            var exists = IsAllAppsEntryInStartMenu(targetPath);
            addItem.Header = exists ? "已在开始菜单中" : "添加到开始菜单";
            addItem.IsEnabled = !exists;
        };
        menu.Items.Add(addItem);

        return menu;
    }

    private ContextMenu BuildAllAppsFolderContextMenu(AllAppsRowEntry row)
    {
        var menu = ThemePalette.CreateThemedContextMenu();
        WireContextMenuDismissTracking(menu);

        var toggleItem = new MenuItem { Header = row.IsExpanded ? "收起" : "展开" };
        toggleItem.Click += (_, _) =>
        {
            _menuActionInvokedAt = Environment.TickCount64;
            ToggleAllAppsFolder(row);
        };
        menu.Opened += (_, _) =>
        {
            toggleItem.Header = row.IsExpanded ? "收起" : "展开";
            toggleItem.IsEnabled = SearchBox.Text.Trim().Length == 0;
        };
        menu.Items.Add(toggleItem);

        return menu;
    }

    private void OnAllAppsFolderClick(object sender, RoutedEventArgs e)
    {
        if (_isClosingPermanently || sender is not Button { Tag: AllAppsRowEntry row })
            return;

        ToggleAllAppsFolder(row);
    }

    private void ToggleAllAppsFolder(AllAppsRowEntry row)
    {
        // While searching, folders are force-expanded to reveal matches; ignore manual toggles.
        if (SearchBox.Text.Trim().Length > 0)
            return;

        row.IsExpanded = !row.IsExpanded;
        if (row.IsExpanded)
            EnsureAllAppsChildrenBuilt(row);

        ApplyAllAppsRowExpansion(row, animate: true);
        ScheduleAllAppsVisibleIconLoad();
    }

    private void EnsureAllAppsChildrenBuilt(AllAppsRowEntry row)
    {
        if (row.ChildrenBuilt || row.ChildrenPanel is null || !row.Item.IsFolder)
            return;

        row.ChildrenBuilt = true;
        foreach (var child in row.Item.Children)
        {
            var (tile, iconImage, fallbackText, _, _) = BuildAppTile(child.DisplayName, isPicker: true, compact: true);
            tile.ToolTip = child.DisplayName;

            var entry = new AllAppsChildEntry { App = child, Tile = tile, Icon = iconImage, Fallback = fallbackText };
            tile.Tag = entry;
            tile.Click += OnAllAppsChildClick;
            tile.ContextMenu = BuildAllAppsEntryContextMenu(child.DisplayName, child.TargetPath);

            row.Children.Add(entry);
            row.ChildrenPanel.Children.Add(tile);
            EnqueueAllAppsIcon(child.TargetPath, iconImage, fallbackText, iconImage.Width);
        }
    }

    private void ApplyAllAppsRowExpansion(AllAppsRowEntry row, bool animate)
    {
        if (row.ChildrenPanel is null)
            return;

        AnimateAllAppsChevron(row.ChevronRotate, row.IsExpanded ? 90.0 : 0.0, animate);

        var panel = row.ChildrenPanel;
        panel.BeginAnimation(UIElement.OpacityProperty, null);
        if (panel.RenderTransform is TranslateTransform existingTranslate)
            existingTranslate.BeginAnimation(TranslateTransform.YProperty, null);

        if (row.IsExpanded)
        {
            panel.Visibility = Visibility.Visible;
            if (animate && SystemParameters.ClientAreaAnimation)
                AnimateAllAppsChildrenIn(panel);
            else
            {
                panel.Opacity = 1;
                panel.RenderTransform = Transform.Identity;
            }
        }
        else
        {
            panel.Visibility = Visibility.Collapsed;
            panel.Opacity = 0;
            panel.RenderTransform = Transform.Identity;
        }
    }

    private static void AnimateAllAppsChevron(RotateTransform rotate, double targetAngle, bool animate)
    {
        var current = rotate.Angle;
        rotate.BeginAnimation(RotateTransform.AngleProperty, null);
        rotate.Angle = targetAngle;
        if (!animate || !SystemParameters.ClientAreaAnimation || Math.Abs(current - targetAngle) < 0.1)
            return;

        rotate.BeginAnimation(
            RotateTransform.AngleProperty,
            new DoubleAnimation(current, targetAngle, TimeSpan.FromMilliseconds(170))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
    }

    private static void AnimateAllAppsChildrenIn(FrameworkElement panel)
    {
        var translate = new TranslateTransform(0, 0);
        panel.RenderTransform = translate;
        panel.Opacity = 1;

        var duration = TimeSpan.FromMilliseconds(170);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        panel.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        translate.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(6, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    private void ApplyAllAppsFilter()
    {
        var query = SearchBox.Text.Trim();
        SearchPlaceholder.Text = "搜索所有应用...";
        SearchPlaceholder.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var visibleRows = 0;
        foreach (var section in _allAppsSections)
        {
            var sectionVisibleRows = 0;
            foreach (var row in section.Rows)
            {
                if (query.Length == 0)
                {
                    row.Container.Visibility = Visibility.Visible;
                    sectionVisibleRows++;
                    visibleRows++;
                    if (row.Item.IsFolder)
                    {
                        row.ChevronRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                        row.ChevronRotate.Angle = row.IsExpanded ? 90 : 0;
                        row.ChildrenPanel!.BeginAnimation(UIElement.OpacityProperty, null);
                        row.ChildrenPanel.Opacity = row.IsExpanded ? 1 : 0;
                        row.ChildrenPanel.Visibility = row.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
                        if (row.ChildrenBuilt)
                        {
                            foreach (var childEntry in row.Children)
                                childEntry.Tile.Visibility = Visibility.Visible;
                        }
                    }
                    continue;
                }

                if (row.Item.IsFolder)
                {
                    var nameMatch = row.Item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase);
                    List<InstalledAppEntry>? matchedChildren = null;
                    if (!nameMatch)
                    {
                        matchedChildren = [];
                        foreach (var child in row.Item.Children)
                        {
                            if (child.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                child.TargetPath.Contains(query, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedChildren.Add(child);
                            }
                        }
                        if (matchedChildren.Count == 0)
                        {
                            row.Container.Visibility = Visibility.Collapsed;
                            continue;
                        }
                    }

                    row.Container.Visibility = Visibility.Visible;
                    EnsureAllAppsChildrenBuilt(row);
                    foreach (var childEntry in row.Children)
                    {
                        childEntry.Tile.Visibility = nameMatch || (matchedChildren is not null && matchedChildren.Contains(childEntry.App))
                            ? Visibility.Visible
                            : Visibility.Collapsed;
                    }

                    row.ChildrenPanel!.Visibility = Visibility.Visible;
                    row.ChildrenPanel.BeginAnimation(UIElement.OpacityProperty, null);
                    row.ChildrenPanel.Opacity = 1;
                    row.ChevronRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                    row.ChevronRotate.Angle = 90;
                    sectionVisibleRows++;
                    visibleRows++;
                }
                else
                {
                    var match = row.Item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                (row.Item.TargetPath?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
                    row.Container.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                    if (match)
                    {
                        sectionVisibleRows++;
                        visibleRows++;
                    }
                }
            }

            section.Header.Visibility = sectionVisibleRows > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        UpdateAllAppsSummary(visibleRows, query.Length > 0);
        ScheduleAllAppsVisibleIconLoad();
    }

    private void UpdateAllAppsSummary(int visibleRows, bool filtering)
    {
        AllAppsCountText.Text = _allAppsRows.Count > 0
            ? (filtering ? $"{visibleRows} / {_allAppsRows.Count} 项" : $"{_allAppsRows.Count} 项")
            : string.Empty;

        if (_allAppsRows.Count == 0)
        {
            AllAppsEmptyHint.Text = "没有读取到开始菜单中的应用。";
            AllAppsEmptyHint.Visibility = Visibility.Visible;
        }
        else if (visibleRows == 0)
        {
            AllAppsEmptyHint.Text = "没有匹配的应用。";
            AllAppsEmptyHint.Visibility = Visibility.Visible;
        }
        else
        {
            AllAppsEmptyHint.Visibility = Visibility.Collapsed;
        }
    }

    private void OnAllAppsBackClick(object sender, RoutedEventArgs e)
    {
        ShowRootView(reload: true);
        SearchBox.Focus();
    }

    private void OnAllAppsScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isAllAppsOpen)
            ScheduleAllAppsVisibleIconLoad();
    }

    private void EnqueueAllAppsIcon(string targetPath, Image image, TextBlock fallback, double iconDip)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return;

        var pixelSize = ShellIconService.ComputePhysicalIconPixels(iconDip, _anchorMonitor?.SafeDpiScaleX ?? 1.0);
        var normalized = BoxManager.NormalizeTargetPathForComparison(targetPath);
        var key = (string.IsNullOrEmpty(normalized) ? targetPath : normalized) + "|" + pixelSize;

        if (_allAppsIconCache.TryGetValue(key, out var cached))
        {
            image.Source = cached;
            image.Visibility = Visibility.Visible;
            fallback.Visibility = Visibility.Collapsed;
            return;
        }

        _allAppsPendingIcons.Add(new AllAppsPendingIcon
        {
            TargetPath = targetPath,
            Target = image,
            Fallback = fallback,
            PixelSize = pixelSize,
            CacheKey = key
        });
    }

    /// <summary>Defers the viewport scan to after layout so positions are valid.</summary>
    private void ScheduleAllAppsVisibleIconLoad()
    {
        if (!_isAllAppsOpen || _allAppsIconScanScheduled || _allAppsPendingIcons.Count == 0)
            return;

        _allAppsIconScanScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            _allAppsIconScanScheduled = false;
            if (!_isAllAppsOpen || _isClosingPermanently)
                return;
            LoadVisibleAllAppsIcons();
        });
    }

    private void LoadVisibleAllAppsIcons()
    {
        var cts = _allAppsIconCts;
        if (cts is null || cts.IsCancellationRequested || _isClosingPermanently || _allAppsPendingIcons.Count == 0)
            return;

        if (!AllAppsPanel.IsArrangeValid)
        {
            try { AllAppsScrollViewer.UpdateLayout(); } catch { return; }
            if (!AllAppsPanel.IsArrangeValid)
                return;
        }

        var viewportHeight = AllAppsScrollViewer.ViewportHeight;
        if (viewportHeight <= 0)
            return;

        for (var i = _allAppsPendingIcons.Count - 1; i >= 0; i--)
        {
            var pending = _allAppsPendingIcons[i];
            // The Image itself starts Collapsed (letter fallback shows until it loads), so use the
            // fallback's visibility to tell whether the owning row/child is currently on screen.
            if (!pending.Fallback.IsVisible)
                continue;

            double top;
            try
            {
                top = pending.Target.TranslatePoint(new Point(0, 0), AllAppsScrollViewer).Y;
            }
            catch
            {
                continue;
            }

            var bottom = top + pending.Target.ActualHeight;
            if (bottom < -AllAppsIconPrefetchDip || top > viewportHeight + AllAppsIconPrefetchDip)
                continue;

            _allAppsPendingIcons.RemoveAt(i);
            _ = LoadAllAppsIconAsync(pending, cts.Token);
        }
    }

    private async Task LoadAllAppsIconAsync(AllAppsPendingIcon pending, CancellationToken ct)
    {
        BitmapSource? bitmap = null;
        try
        {
            bitmap = await _shellService.GetTransientIconForPathAsync(pending.TargetPath, pending.PixelSize, ct).ConfigureAwait(false);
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
            _allAppsIconCache[pending.CacheKey] = bitmap;
            pending.Target.Source = bitmap;
            pending.Target.Visibility = Visibility.Visible;
            pending.Fallback.Visibility = Visibility.Collapsed;
        });
    }

    private void CancelAllAppsIconLoads()
    {
        var cts = _allAppsIconCts;
        _allAppsIconCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    /// <summary>Drops the all-apps visual tree, pending icon loads and panel-local icon cache.</summary>
    private void ResetAllAppsState()
    {
        CancelAllAppsIconLoads();
        _allAppsItems = [];
        _allAppsRows.Clear();
        _allAppsSections.Clear();
        _allAppsPendingIcons.Clear();
        _allAppsIconCache.Clear();
        _allAppsIconScanScheduled = false;
        try { AllAppsPanel?.Children.Clear(); } catch { }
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

        if (_isAllAppsOpen)
        {
            foreach (var row in _allAppsRows)
            {
                if (row.Container.Visibility != Visibility.Visible)
                    continue;

                if (!row.Item.IsFolder)
                {
                    e.Handled = true;
                    OnAllAppsStandaloneClick(row.HeaderButton, new RoutedEventArgs());
                    return;
                }

                if (row.IsExpanded && row.ChildrenPanel?.Visibility == Visibility.Visible)
                {
                    var firstChild = row.Children.FirstOrDefault(c => c.Tile.Visibility == Visibility.Visible);
                    if (firstChild is not null)
                    {
                        e.Handled = true;
                        OnAllAppsChildClick(firstChild.Tile, new RoutedEventArgs());
                        return;
                    }
                }
            }
            return;
        }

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

    private void OnWindowPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Clicking anywhere outside an active inline editor commits it (covers non-focusable
        // background clicks that would otherwise leave the TextBox focused).
        if (_editingTileItemId is not null && _tileRenameBox is not null &&
            !IsDescendantOf(e.OriginalSource as DependencyObject, _tileRenameBox))
        {
            FinishTileRename(commit: true);
        }

        if (_editingCategoryId is not null && _categoryEditBox is not null &&
            !IsDescendantOf(e.OriginalSource as DependencyObject, _categoryEditBox))
        {
            FinishCategoryEdit(commit: true);
        }
    }

    private static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node, ancestor))
                return true;
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        if (_editingTileItemId is not null)
        {
            FinishTileRename(commit: false);
            e.Handled = true;
            return;
        }

        if (_editingCategoryId is not null)
        {
            FinishCategoryEdit(commit: false);
            e.Handled = true;
            return;
        }

        if (_isChipDragging)
        {
            EndChipDrag(commit: false);
            e.Handled = true;
            return;
        }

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

        if (_isAllAppsOpen)
        {
            ShowRootView(reload: true);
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
        DetachWindowChrome();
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

    private void OnSystemSettingsClick(object sender, RoutedEventArgs e)
    {
        HidePanel();
        SystemShellActionService.OpenSystemSettings();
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
