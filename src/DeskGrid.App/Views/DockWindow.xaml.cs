using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskGrid.App.Controls;
using DeskGrid.App.Helpers;
using DeskGrid.Core.Abstractions;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;
using Microsoft.Win32;

namespace DeskGrid.App.Views;

public partial class DockWindow : Window
{
    private static readonly SolidColorBrush DangerMenuBrush = CreateFrozenBrush(Color.FromRgb(0xFF, 0x8A, 0x8A));
    private static readonly FontFamily IconFontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly AppConfig _appConfig;
    private readonly DockManager _dockManager;
    private readonly IWindowTracker _windowTracker;
    private readonly INativeDesktopIconService _nativeIcons;
    private readonly ShellIconService _shellService;
    private readonly DesktopHostService? _desktopHost;

    private readonly Action _onToggleNativeIcons;
    private readonly Action _onToggleBoxes;
    private readonly Action _onCreateBox;
    private readonly Action _onOpenSettings;
    private readonly Action _onShowSystemTaskbar;
    private readonly Action _onSafeExit;
    private readonly Action<FrameworkElement, FrameworkElement, DisplayMonitorInfo>? _onToggleControlCenter;
    private readonly Action? _onHideControlCenter;
    private readonly Func<Window, bool>? _isControlCenterOpenOnDock;
    private readonly Func<bool>? _isSystemTrayPopupOpen;
    private readonly Action<FrameworkElement, FrameworkElement, DisplayMonitorInfo>? _onToggleSystemTray;
    private readonly Action<DisplayMonitorInfo>? _onOpenStartMenu;
    private readonly Action? _onFileDialogClosed;
    private readonly Action<FrameworkElement, FrameworkElement, DisplayMonitorInfo>? _onToggleStartPanel;
    private readonly Func<Window, bool>? _isStartPanelOpenOnDock;
    private readonly Action? _onHideStartPanel;
    private readonly Action? _requestMemoryTrim;

    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _hoverPreviewOpenTimer;
    private readonly DispatcherTimer _hoverPreviewCloseTimer;
    private readonly DispatcherTimer _thumbnailPeekTimer;
    private readonly DispatcherTimer _thumbnailPeekLeaveTimer;
    private readonly DockEdgeRevealStateMachine _edgeRevealStateMachine = new();
    private readonly DockEdgeRevealStateMachine _desktopLayerRevealStateMachine = new();
    private readonly DockPositionGuard _positionGuard = new();
    private readonly List<(ContentControl IconHost, DockSlotItem Slot, int RequestPx, string RequestTag)> _deferredIconRequests = [];
    private CancellationTokenSource? _iconLoadCts = new();
    private bool _cleanedUp;
    private DisplayMonitorInfo _targetMonitor;
    private DockLayoutMetrics _layoutMetrics;
    private double _effectiveMaxMagnificationScale = 1.42;
    private PhysicalRect? _cachedWindowPhysicalRect;
    private PhysicalRect? _cachedDockPillPhysicalRect;
    private nint _registeredHwnd;
    private bool _isFullscreenOnMonitor;
    private bool _hasRenderedFirstFrame;
    private bool _isClosed;
    private bool _repositionScheduled;
    private bool _dpiRefreshScheduled;
    private bool _globalMouseDismissSubscribed;
    private bool _isPowerConfirmDialogOpen;
    private bool _suppressNextClockToggleOpen;
    private long _suppressClockToggleUntilTick;
    private int _fadeAnimationGeneration;
    private bool _isTrayPeekDodging;
    private bool _isIntellihideSoftHidden;

    private string _lastClockTimeText = string.Empty;
    private string _lastClockDateText = string.Empty;
    private string _lastClockTooltipText = string.Empty;
    private int _lastClockMinuteStamp = -1;
    private int _lastClockDayStamp = -1;
    private bool? _lastQuickToolsShowNative;
    private bool? _lastQuickToolsNativeVisible;
    private bool? _lastQuickToolsBoxesVisible;
    private ThemePreference? _lastQuickToolsTheme;

    private WindowListPopup? _activePopup;
    private string? _activePopupSlotId;
    private FrameworkElement? _activePopupAnchorTile;
    private bool _activePopupOpenedByClick;
    private nint _pendingThumbnailPeekHandle;
    private nint _activePeekWindowHandle;
    private Border? _pendingHoverPreviewTile;
    private string? _pendingHoverPreviewSlotId;
    private string? _suppressedHoverSlotId;
    private ContextMenu? _activeContextMenu;
    private long _activeContextMenuOpenedAt;
    private readonly StartMenuForegroundWatcher _contextMenuForegroundWatcher = new();
    private Point _dragStartPoint;
    private DockSlotItem? _dragCandidate;
    private Border? _dragCandidateTile;
    private bool _isDragging;
    private bool _pendingRefreshAfterDrag;
    private int _dragSourcePinnedIndex = -1;
    private bool _reorderCommittedDuringDrag;

    public event EventHandler? DockZoneChanged;
    public event EventHandler? WheelHitStateChanged;

    public DisplayMonitorInfo TargetMonitor => _targetMonitor;
    public bool IsClosed => _isClosed;
    public bool IsFullscreenHidden => _isFullscreenOnMonitor && _appConfig.Dock.AutoHideOnFullscreen;
    private bool IsDockVisuallyShown => IsVisible && !_isIntellihideSoftHidden;
    public bool IsTemporarilyRevealed =>
        _edgeRevealStateMachine.State == DockEdgeRevealVisualState.TemporarilyRevealed ||
        _desktopLayerRevealStateMachine.State == DockEdgeRevealVisualState.TemporarilyRevealed;
    public bool HasActiveEdgeRevealCountdown =>
        _edgeRevealStateMachine.HasPendingTransition ||
        _desktopLayerRevealStateMachine.HasPendingTransition;
    public bool NeedsEdgeRevealPolling =>
        !_isClosed &&
        _appConfig.ShowDock &&
        _appConfig.Dock.Enabled &&
        _appConfig.Dock.RevealDockOnBottomEdge &&
        (IsFullscreenHidden ||
         IsTemporarilyRevealed ||
         _appConfig.Dock.LayerMode == DockLayerMode.DesktopOnly);
    private bool HasActiveWindowPreviewPopup => _activePopup is { IsLoaded: true, IsVisible: true };

    public bool HasActiveOverlay =>
        PowerMenuPopup.IsOpen ||
        _isPowerConfirmDialogOpen ||
        (_activeContextMenu is { IsOpen: true }) ||
        HasActiveWindowPreviewPopup ||
        (_isControlCenterOpenOnDock?.Invoke(this) == true) ||
        (_isStartPanelOpenOnDock?.Invoke(this) == true) ||
        (_isSystemTrayPopupOpen?.Invoke() == true) ||
        _isTrayPeekDodging ||
        _isDragging;

    public DockWindow(
        AppConfig appConfig,
        DockManager dockManager,
        IWindowTracker windowTracker,
        INativeDesktopIconService nativeIcons,
        ShellIconService shellService,
        Action onToggleNativeIcons,
        Action onToggleBoxes,
        Action onCreateBox,
        Action onOpenSettings,
        Action onShowSystemTaskbar,
        Action onSafeExit,
        DisplayMonitorInfo? targetMonitor = null,
        DesktopHostService? desktopHost = null,
        Action<FrameworkElement, FrameworkElement, DisplayMonitorInfo>? onToggleControlCenter = null,
        Action? onHideControlCenter = null,
        Func<Window, bool>? isControlCenterOpenOnDock = null,
        Action<FrameworkElement, FrameworkElement, DisplayMonitorInfo>? onToggleSystemTray = null,
        Func<bool>? isSystemTrayPopupOpen = null,
        Action? onFileDialogClosed = null,
        Action<DisplayMonitorInfo>? onOpenStartMenu = null,
        Action<FrameworkElement, FrameworkElement, DisplayMonitorInfo>? onToggleStartPanel = null,
        Func<Window, bool>? isStartPanelOpenOnDock = null,
        Action? onHideStartPanel = null,
        Action? requestMemoryTrim = null)
    {
        InitializeComponent();

        _appConfig = appConfig;
        _dockManager = dockManager;
        _windowTracker = windowTracker;
        _nativeIcons = nativeIcons;
        _shellService = shellService;
        _desktopHost = desktopHost;
        _onToggleNativeIcons = onToggleNativeIcons;
        _onToggleBoxes = onToggleBoxes;
        _onCreateBox = onCreateBox;
        _onOpenSettings = onOpenSettings;
        _onShowSystemTaskbar = onShowSystemTaskbar;
        _onSafeExit = onSafeExit;
        _onToggleControlCenter = onToggleControlCenter;
        _onHideControlCenter = onHideControlCenter;
        _isControlCenterOpenOnDock = isControlCenterOpenOnDock;
        _onToggleSystemTray = onToggleSystemTray;
        _isSystemTrayPopupOpen = isSystemTrayPopupOpen;
        _onFileDialogClosed = onFileDialogClosed;
        _onOpenStartMenu = onOpenStartMenu;
        _onToggleStartPanel = onToggleStartPanel;
        _isStartPanelOpenOnDock = isStartPanelOpenOnDock;
        _onHideStartPanel = onHideStartPanel;
        _requestMemoryTrim = requestMemoryTrim;
        _targetMonitor = targetMonitor ?? DisplayMonitorService.GetPrimaryMonitor();
        Topmost = _appConfig.Dock.LayerMode != DockLayerMode.DesktopOnly;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var isVerticalInit = DockMagnificationCalculator.IsVerticalEdge(_appConfig.Dock.DockEdge);
        var initW = isVerticalInit ? 110.0 : 420.0;
        var initH = isVerticalInit ? 420.0 : 110.0;

        // Initialize DIP coordinates inside target monitor bounds before HWND creation to avoid primary-to-secondary flash
        var initialPlacement = DockPositionCalculator.CalculatePlacement(
            _targetMonitor,
            windowDipWidth: initW,
            windowDipHeight: initH,
            autoHideSystemTaskbar: _appConfig.Dock.AutoHideSystemTaskbar,
            dockEdge: _appConfig.Dock.DockEdge,
            offsetX: _appConfig.Dock.DockOffsetX,
            offsetY: _appConfig.Dock.DockOffsetY);
        Left = initialPlacement.DipLeft;
        Top = initialPlacement.DipTop;

        _layoutMetrics = ComputeCurrentLayoutMetrics(
            pinnedCount: _appConfig.Dock.PinnedItems.Count,
            runningCount: 0);
        ApplyLayoutMetricsToChrome(_layoutMetrics);

        _clockTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _clockTimer.Tick += OnClockTimerTick;

        _hoverPreviewOpenTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(DockPreviewHoverPolicy.HoverOpenDelayMs)
        };
        _hoverPreviewOpenTimer.Tick += OnHoverPreviewOpenTimerTick;

        _hoverPreviewCloseTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(DockPreviewHoverPolicy.HoverCloseGraceDelayMs)
        };
        _hoverPreviewCloseTimer.Tick += OnHoverPreviewCloseTimerTick;

        _thumbnailPeekTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(DockPeekPolicy.PeekDelayMs)
        };
        _thumbnailPeekTimer.Tick += OnThumbnailPeekTimerTick;

        _thumbnailPeekLeaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(DockPeekPolicy.PeekLeaveGraceMs)
        };
        _thumbnailPeekLeaveTimer.Tick += OnThumbnailPeekLeaveTimerTick;

        SourceInitialized += (_, _) =>
        {
            if (_isClosed)
                return;

            DesktopHostService.ConfigureFloatingDockWindow(this);
            SyncClickThroughState();
            ApplyEffectiveLayerMode();
            _registeredHwnd = new WindowInteropHelper(this).Handle;
            if (_registeredHwnd != 0)
            {
                _windowTracker.RegisterExcludedWindow(_registeredHwnd);
                DwmPeekService.TryExcludeWindowFromPeek(_registeredHwnd);
                NotifyWheelHitStateChanged();
            }

            // Pre-position HWND directly onto target monitor in physical coordinates before WPF completes layout/DPI negotiation
            _positionGuard.TryExecute(() =>
            {
                var vertical = DockMagnificationCalculator.IsVerticalEdge(_appConfig.Dock.DockEdge);
                var pre = DockPositionCalculator.CalculatePlacement(
                    _targetMonitor,
                    ActualWidth > 0 ? ActualWidth : (vertical ? 110 : 420),
                    ActualHeight > 0 ? ActualHeight : (vertical ? 420 : 110),
                    _appConfig.Dock.AutoHideSystemTaskbar,
                    _appConfig.Dock.DockEdge,
                    _appConfig.Dock.DockOffsetX,
                    _appConfig.Dock.DockOffsetY);
                DisplayMonitorService.MoveWindowPhysical(this, pre.PhysicalLeft, pre.PhysicalTop);
            });
        };
        Loaded += (_, _) =>
        {
            if (_isClosed)
                return;

            ApplySettings();
            RefreshDock();
            ScheduleReposition();
        };
        ContentRendered += (_, _) =>
        {
            if (_isClosed)
                return;

            _hasRenderedFirstFrame = true;
            ScheduleReposition();
            if (_deferredIconRequests.Count > 0)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, FlushDeferredIconLoads);
        };
        SizeChanged += (_, _) =>
        {
            if (!_isClosed && !_positionGuard.IsUpdatingPosition)
                ScheduleReposition();
        };
        LocationChanged += (_, _) =>
        {
            if (!_isClosed && IsLoaded && !_positionGuard.IsUpdatingPosition)
                ScheduleReposition();
        };
        Deactivated += (_, _) => OnDockWindowDeactivated();
        Closed += (_, _) => CleanupBeforeClose();
        PreviewMouseMove += OnDockGlassPreviewMouseMove;
        MouseLeave += OnDockGlassMouseLeave;
        _shellService.IconCacheInvalidated += OnShellIconCacheInvalidated;
    }

    private void OnDockGlassPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isClosed)
            return;

        var windowPoint = e.GetPosition(this);
        if (windowPoint.X < 0.0 || windowPoint.Y < 0.0 ||
            windowPoint.X > ActualWidth || windowPoint.Y > ActualHeight)
        {
            DockGlassSurface.OnPointerExited();
            return;
        }

        DockGlassSurface.OnPointerMoved(e.GetPosition(DockGlassSurface));
    }

    private void OnDockGlassMouseLeave(object sender, MouseEventArgs e)
    {
        DockGlassSurface.OnPointerExited();
    }

    private void OnShellIconCacheInvalidated(object? sender, string invalidatedPath)
    {
        if (_isClosed || string.IsNullOrWhiteSpace(invalidatedPath))
            return;

        var normalizedTarget = BoxManager.NormalizeTargetPathForComparison(invalidatedPath);
        if (string.IsNullOrEmpty(normalizedTarget))
            return;

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_isClosed)
                return;

            var hasMatchingPinned = _appConfig.Dock.PinnedItems.Any(p =>
                string.Equals(
                    BoxManager.NormalizeTargetPathForComparison(p.TargetPath),
                    normalizedTarget,
                    StringComparison.OrdinalIgnoreCase));

            if (hasMatchingPinned)
                RefreshDock(forceIconReload: true);
        });
    }

    private void OnClockTimerTick(object? sender, EventArgs e) => UpdateClockDisplay(force: false);

    /// <summary>
    /// Detaches all timers, CompositionTarget.Rendering hooks, window tracker registration,
    /// async icon callbacks, and overlays immediately so old Dock instances can be closed safely.
    /// </summary>
    public void CleanupBeforeClose()
    {
        if (_cleanedUp)
            return;
        _cleanedUp = true;
        _isClosed = true;
        _repositionScheduled = false;
        _dpiRefreshScheduled = false;
        _deferredIconRequests.Clear();
        PreviewMouseMove -= OnDockGlassPreviewMouseMove;
        MouseLeave -= OnDockGlassMouseLeave;
        _shellService.IconCacheInvalidated -= OnShellIconCacheInvalidated;
        UnsubscribeGlobalMouseDismiss();
        DesktopHostService.DetachDockLayerHook(this);

        var cts = _iconLoadCts;
        _iconLoadCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }

        if (_registeredHwnd != 0)
        {
            _windowTracker.UnregisterExcludedWindow(_registeredHwnd);
            _registeredHwnd = 0;
        }

        _clockTimer.Stop();
        _clockTimer.Tick -= OnClockTimerTick;
        _hoverPreviewOpenTimer.Stop();
        _hoverPreviewOpenTimer.Tick -= OnHoverPreviewOpenTimerTick;
        _hoverPreviewCloseTimer.Stop();
        _hoverPreviewCloseTimer.Tick -= OnHoverPreviewCloseTimerTick;
        _thumbnailPeekTimer.Stop();
        _thumbnailPeekTimer.Tick -= OnThumbnailPeekTimerTick;
        _thumbnailPeekLeaveTimer.Stop();
        _thumbnailPeekLeaveTimer.Tick -= OnThumbnailPeekLeaveTimerTick;
        CancelThumbnailPeek();

        PinnedPanel.DisposeResources();
        RunningPanel.DisposeResources();
        DockGlassSurface.DisposeResources();
        _contextMenuForegroundWatcher.Dispose();
        CancelFadeAnimation();
        if (_isTrayPeekDodging || _isIntellihideSoftHidden)
        {
            _isTrayPeekDodging = false;
            _isIntellihideSoftHidden = false;
            SyncClickThroughState();
        }
        ClosePowerMenuPopup(resetClockHighlight: true);
        CloseActiveContextMenu();
        DismissActiveWindowPopup();
        if (_isControlCenterOpenOnDock?.Invoke(this) == true)
            _onHideControlCenter?.Invoke();
        if (_isStartPanelOpenOnDock?.Invoke(this) == true)
            _onHideStartPanel?.Invoke();

        _dragCandidate = null;
        _dragCandidateTile = null;
        _pendingHoverPreviewTile = null;
        _pendingHoverPreviewSlotId = null;
        _activePopupAnchorTile = null;
        _activePopupOpenedByClick = false;
        DockZoneChanged = null;
        WheelHitStateChanged = null;
    }

    public void SetTargetMonitor(DisplayMonitorInfo monitor, bool smoothTransition = false)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        if (_isClosed)
            return;

        var monitorChanged =
            _targetMonitor.Handle != monitor.Handle ||
            !string.Equals(_targetMonitor.DeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase) ||
            _targetMonitor.BoundsPx != monitor.BoundsPx ||
            _targetMonitor.WorkingAreaPx != monitor.WorkingAreaPx ||
            Math.Abs(_targetMonitor.SafeDpiScaleX - monitor.SafeDpiScaleX) > 0.01 ||
            Math.Abs(_targetMonitor.SafeDpiScaleY - monitor.SafeDpiScaleY) > 0.01;

        _targetMonitor = monitor;
        if (!monitorChanged)
            return;

        _cachedWindowPhysicalRect = null;
        _cachedDockPillPhysicalRect = null;

        var refreshedMetrics = ComputeCurrentLayoutMetrics(
            pinnedCount: PinnedPanel.Children.Count,
            runningCount: RunningPanel.Children.Count);
        if (refreshedMetrics != _layoutMetrics ||
            Math.Abs(PinnedPanel.MaxScale - _effectiveMaxMagnificationScale) > 0.005)
        {
            _layoutMetrics = refreshedMetrics;
            ApplyLayoutMetricsToChrome(_layoutMetrics);
            PinnedPanel.DockScale = _layoutMetrics.Scale;
            PinnedPanel.MaxScale = _effectiveMaxMagnificationScale;
            RunningPanel.DockScale = _layoutMetrics.Scale;
            RunningPanel.MaxScale = _effectiveMaxMagnificationScale;
            ApplyMetricsToPanelTiles(PinnedPanel, _layoutMetrics);
            ApplyMetricsToPanelTiles(RunningPanel, _layoutMetrics);
            InvalidateMeasure();
            ScheduleReposition();
        }
        else
        {
            RepositionDock();
        }

        DockZoneChanged?.Invoke(this, EventArgs.Empty);

        if (smoothTransition && IsDockVisuallyShown && !IsFullscreenHidden)
        {
            _fadeAnimationGeneration++;
            var anim = new DoubleAnimation(0.80, 1.0, TimeSpan.FromMilliseconds(120))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, anim);
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_isClosed || !IsLoaded)
            return;

        if (Math.Abs(oldDpi.DpiScaleX - newDpi.DpiScaleX) < 0.01 &&
            Math.Abs(oldDpi.DpiScaleY - newDpi.DpiScaleY) < 0.01)
        {
            return;
        }

        // Never synchronously call UpdateLayout/SetWindowPos/COM icon loading inside WM_DPICHANGED
        // to eliminate cross-monitor DPI ping-pong deadlocks.
        if (_dpiRefreshScheduled)
            return;

        _dpiRefreshScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _dpiRefreshScheduled = false;
            if (_isClosed || !IsLoaded)
                return;

            if (_targetMonitor.Handle != 0 &&
                DisplayMonitorService.TryGetMonitorInfoByHandle(_targetMonitor.Handle, out var refreshed))
            {
                _targetMonitor = refreshed;
            }

            RefreshDock(forceIconReload: true);
            RepositionDock();
        });
    }

    private DockLayoutMetrics ComputeCurrentLayoutMetrics(
        double? overrideDockScale = null,
        double? overrideMaxMagScale = null,
        int? pinnedCount = null,
        int? runningCount = null)
    {
        var anchorRect = _appConfig.Dock.AutoHideSystemTaskbar
            ? _targetMonitor.BoundsPx
            : _targetMonitor.WorkingAreaPx;
        if (anchorRect.Width <= 0 || anchorRect.Height <= 0)
            anchorRect = _targetMonitor.BoundsPx;

        var workDipW = anchorRect.Width / _targetMonitor.SafeDpiScaleX;
        var workDipH = anchorRect.Height / _targetMonitor.SafeDpiScaleY;

        var constrained = DockLayoutMetrics.CalculateConstrained(
            requestedDockScale: overrideDockScale ?? _appConfig.Dock.DockScale,
            requestedMaxMagnificationScale: overrideMaxMagScale ?? _appConfig.Dock.MagnificationScale,
            enableMagnification: _appConfig.Dock.EnableMagnification,
            baseMagnificationRadius: _appConfig.Dock.MagnificationRadius,
            dockEdge: _appConfig.Dock.DockEdge,
            workAreaDipWidth: workDipW,
            workAreaDipHeight: workDipH,
            pinnedCount: pinnedCount ?? PinnedPanel?.Children.Count ?? _appConfig.Dock.PinnedItems.Count,
            runningCount: runningCount ?? RunningPanel?.Children.Count ?? 0,
            showClock: _appConfig.Dock.ShowDockClock,
            clockShowDate: _appConfig.Dock.ClockShowDate,
            clockShowSeconds: _appConfig.Dock.ClockShowSeconds,
            clockUse24Hour: _appConfig.Dock.ClockUse24Hour,
            quickToolCount: _appConfig.Dock.ShowDesktopIconsToggleButton ? 5 : 4,
            systemIconCount: _appConfig.Dock.ShowSystemTrayButton ? 2 : 1);

        _effectiveMaxMagnificationScale = constrained.EffectiveMaxMagnificationScale;
        return constrained.Metrics;
    }

    public void ApplyDockScale(double dockScale)
    {
        var clamped = DockLayoutMetrics.ClampScale(dockScale);
        _layoutMetrics = ComputeCurrentLayoutMetrics(
            overrideDockScale: clamped,
            pinnedCount: PinnedPanel.Children.Count,
            runningCount: RunningPanel.Children.Count);

        ApplyLayoutMetricsToChrome(_layoutMetrics);
        PinnedPanel.DockScale = _layoutMetrics.Scale;
        PinnedPanel.MaxScale = _effectiveMaxMagnificationScale;
        RunningPanel.DockScale = _layoutMetrics.Scale;
        RunningPanel.MaxScale = _effectiveMaxMagnificationScale;

        ApplyMetricsToPanelTiles(PinnedPanel, _layoutMetrics);
        ApplyMetricsToPanelTiles(RunningPanel, _layoutMetrics);

        InvalidateMeasure();
        ScheduleReposition();
    }

    public void ApplyMagnificationScale(double scale)
    {
        var clamped = Math.Clamp(scale, 1.05, 2.0);
        _layoutMetrics = ComputeCurrentLayoutMetrics(
            overrideMaxMagScale: clamped,
            pinnedCount: PinnedPanel.Children.Count,
            runningCount: RunningPanel.Children.Count);
        PinnedPanel.MaxScale = _effectiveMaxMagnificationScale;
        RunningPanel.MaxScale = _effectiveMaxMagnificationScale;
        var margins = _layoutMetrics.GetRootBufferMargins(_appConfig.Dock.DockEdge);
        DockRootGrid.Margin = new Thickness(margins.Left, margins.Top, margins.Right, margins.Bottom);
        InvalidateMeasure();
        ScheduleReposition();
    }

    public void ApplyDockOffset(int offsetX, int offsetY)
    {
        _appConfig.Dock.DockOffsetX = Math.Clamp(offsetX, DockConfig.MinDockOffset, DockConfig.MaxDockOffset);
        _appConfig.Dock.DockOffsetY = Math.Clamp(offsetY, DockConfig.MinDockOffset, DockConfig.MaxDockOffset);
        RepositionDock();
    }

    public void ApplyEffectiveLayerMode()
    {
        if (_isClosed)
            return;

        var desktopOnly = _appConfig.Dock.LayerMode == DockLayerMode.DesktopOnly;
        if (!desktopOnly)
            _desktopLayerRevealStateMachine.Reset(isFullscreenHidden: false);

        DesktopHostService.ApplyDockLayerMode(
            this,
            desktopOnly: desktopOnly,
            temporarilyTopmost: IsTemporarilyRevealed);
    }

    /// <summary>
    /// Ensures this Dock stays visible, hit-testable, and promoted to HWND_TOPMOST after the
    /// native system tray overflow closes so Explorer's Shell_TrayWnd wake cannot bury the Dock.
    /// </summary>
    public void EnsureVisibleAndTopmostAfterTrayDismiss()
    {
        if (_isClosed || !_appConfig.ShowDock || !_appConfig.Dock.Enabled)
            return;

        if (IsFullscreenHidden && !IsTemporarilyRevealed)
            return;

        if (_isTrayPeekDodging || _isIntellihideSoftHidden)
        {
            _isTrayPeekDodging = false;
            _isIntellihideSoftHidden = false;
            SyncClickThroughState();
        }

        if (!IsVisible)
            Show();

        if (Opacity < 0.99)
        {
            CancelFadeAnimation();
            Opacity = 1.0;
        }

        var desktopOnly = _appConfig.Dock.LayerMode == DockLayerMode.DesktopOnly;
        if (!desktopOnly || IsTemporarilyRevealed)
            DesktopHostService.PromoteDockToTopmost(this);
        else
            ApplyEffectiveLayerMode();
    }

    public void ApplySettings()
    {
        var edge = _appConfig.Dock.DockEdge;
        _layoutMetrics = ComputeCurrentLayoutMetrics(
            pinnedCount: PinnedPanel.Children.Count,
            runningCount: RunningPanel.Children.Count);
        ApplyLayoutMetricsToChrome(_layoutMetrics);

        PinnedPanel.DockEdge = edge;
        PinnedPanel.EnableMagnification = _appConfig.Dock.EnableMagnification;
        PinnedPanel.DockScale = _layoutMetrics.Scale;
        PinnedPanel.MaxScale = _effectiveMaxMagnificationScale;
        PinnedPanel.EffectRadius = _appConfig.Dock.MagnificationRadius;

        RunningPanel.DockEdge = edge;
        RunningPanel.EnableMagnification = _appConfig.Dock.EnableMagnification;
        RunningPanel.DockScale = _layoutMetrics.Scale;
        RunningPanel.MaxScale = _effectiveMaxMagnificationScale;
        RunningPanel.EffectRadius = _appConfig.Dock.MagnificationRadius;

        if (!_appConfig.Dock.EnableMagnification)
        {
            PinnedPanel.SmoothResetScales();
            RunningPanel.SmoothResetScales();
        }

        ApplyMetricsToPanelTiles(PinnedPanel, _layoutMetrics);
        ApplyMetricsToPanelTiles(RunningPanel, _layoutMetrics);

        ApplyClockSettings();
        UpdateQuickToolStates();
        if (IsFullscreenHidden && !_appConfig.Dock.RevealDockOnBottomEdge)
        {
            var wasTemporarilyRevealed = IsTemporarilyRevealed;
            _edgeRevealStateMachine.Reset(isFullscreenHidden: true);
            CancelFadeAnimation();
            RestoreDesktopLayerIfNeededBeforeHide(wasTemporarilyRevealed);
            SoftHideDockForIntellihide();
        }
        else if (!_appConfig.Dock.RevealDockOnBottomEdge)
        {
            _desktopLayerRevealStateMachine.Reset(isFullscreenHidden: false);
        }

        if (!_isIntellihideSoftHidden || _appConfig.Dock.LayerMode == DockLayerMode.DesktopOnly)
            ApplyEffectiveLayerMode();
        DismissActiveWindowPopup();

        // Wait for WPF layout pass so edge/orientation switches reposition with accurate post-layout dimensions
        InvalidateMeasure();
        ScheduleReposition();
    }

    private void ApplyLayoutMetricsToChrome(DockLayoutMetrics m)
    {
        var edge = _appConfig.Dock.DockEdge;
        var isVertical = DockMagnificationCalculator.IsVerticalEdge(edge);

        var buffers = m.GetRootBufferMargins(edge);
        DockRootGrid.Margin = new Thickness(buffers.Left, buffers.Top, buffers.Right, buffers.Bottom);

        DockGlassSurface.DockEdge = edge;
        DockGlassSurface.CornerRadius = m.PillCornerRadius;
        DockGlassSurface.DockScale = m.Scale;

        DockContentPanel.Orientation = isVertical ? Orientation.Vertical : Orientation.Horizontal;
        DockContentPanel.HorizontalAlignment = isVertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        DockContentPanel.VerticalAlignment = isVertical ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        DockContentPanel.Margin = isVertical
            ? new Thickness(m.PillPaddingVertical, m.PillPaddingHorizontal, m.PillPaddingVertical, m.PillPaddingHorizontal)
            : new Thickness(m.PillPaddingHorizontal, m.PillPaddingVertical, m.PillPaddingHorizontal, m.PillPaddingVertical);

        QuickToolsPanel.Orientation = isVertical ? Orientation.Vertical : Orientation.Horizontal;
        QuickToolsPanel.HorizontalAlignment = HorizontalAlignment.Center;
        QuickToolsPanel.VerticalAlignment = VerticalAlignment.Center;

        var showNativeIconsBtn = _appConfig.Dock.ShowDesktopIconsToggleButton;
        ApplyToolButtonMetrics(StartMenuButton, m, isFirst: true, isVertical);
        ToggleNativeIconsButton.Visibility = showNativeIconsBtn ? Visibility.Visible : Visibility.Collapsed;
        ApplyToolButtonMetrics(ToggleNativeIconsButton, m, isFirst: false, isVertical);
        ApplyToolButtonMetrics(ToggleBoxesButton, m, isFirst: false, isVertical);
        ApplyToolButtonMetrics(NewBoxButton, m, isFirst: false, isVertical);
        ApplyToolButtonMetrics(SettingsButton, m, isFirst: false, isVertical);

        var nativeIconsGlyphSize = Math.Round(Math.Max(13.0, m.ToolButtonFontSize * 1.12), 1);
        ToggleNativeIconsViewbox.Width = nativeIconsGlyphSize;
        ToggleNativeIconsViewbox.Height = nativeIconsGlyphSize;

        SystemIconsPanel.Orientation = isVertical ? Orientation.Vertical : Orientation.Horizontal;
        SystemIconsPanel.HorizontalAlignment = HorizontalAlignment.Center;
        SystemIconsPanel.VerticalAlignment = VerticalAlignment.Center;

        ApplyToolButtonMetrics(ControlCenterButton, m, isFirst: true, isVertical);

        var showTrayBtn = _appConfig.Dock.ShowSystemTrayButton;
        SystemTrayButton.Visibility = showTrayBtn ? Visibility.Visible : Visibility.Collapsed;
        ApplyToolButtonMetrics(SystemTrayButton, m, isFirst: false, isVertical);
        SystemTrayChevronGlyph.FontSize = Math.Round(Math.Max(11.0, m.ToolButtonFontSize * 0.88), 1);

        var startGlyphSize = Math.Round(Math.Max(11.0, m.ToolButtonFontSize * 0.94), 1);
        StartMenuIconPath.Width = startGlyphSize;
        StartMenuIconPath.Height = startGlyphSize;

        var ccGlyphSize = Math.Round(Math.Max(12.0, m.ToolButtonFontSize), 1);
        ControlCenterIconPath.Width = ccGlyphSize;
        ControlCenterIconPath.Height = ccGlyphSize;

        ApplyDividerMetrics(QuickToolsDivider, m, isVertical);
        ApplyDividerMetrics(RunningDivider, m, isVertical);
        ApplyDividerMetrics(SystemIconsDivider, m, isVertical);
        ApplyDividerMetrics(ClockDivider, m, isVertical);

        if (isVertical)
        {
            var compactTimeSize = (_appConfig.Dock.ClockShowSeconds || !_appConfig.Dock.ClockUse24Hour)
                ? Math.Max(9.0, Math.Round(9.5 * m.Scale, 1))
                : Math.Max(10.0, Math.Round(11.5 * m.Scale, 1));
            var compactDateSize = Math.Max(8.5, Math.Round(9.0 * m.Scale, 1));
            var padH = Math.Max(3.0, Math.Round(4.0 * m.Scale, 1));
            var padV = Math.Max(3.5, Math.Round(5.0 * m.Scale, 1));
            var baseColWidth = Math.Max(m.TileWidth, m.ToolButtonSize);

            DockClockButton.Padding = new Thickness(padH, padV, padH, padV);
            DockClockButton.HorizontalAlignment = HorizontalAlignment.Center;
            DockClockButton.VerticalAlignment = VerticalAlignment.Center;
            DockClockButton.MinWidth = Math.Round(baseColWidth);
            DockClockButton.MaxWidth = Math.Max(54.0, Math.Round(baseColWidth + 12.0 * m.Scale));
            ClockTimeText.FontSize = compactTimeSize;
            ClockDateText.FontSize = compactDateSize;
        }
        else
        {
            DockClockButton.Padding = new Thickness(m.ClockPaddingHorizontal, m.ClockPaddingVertical, m.ClockPaddingHorizontal, m.ClockPaddingVertical);
            DockClockButton.HorizontalAlignment = HorizontalAlignment.Center;
            DockClockButton.VerticalAlignment = VerticalAlignment.Center;
            DockClockButton.MinWidth = 0;
            DockClockButton.MaxWidth = double.PositiveInfinity;
            ClockTimeText.FontSize = m.ClockTimeFontSize;
            ClockDateText.FontSize = m.ClockDateFontSize;
        }

        DockClockButton.CornerRadius = new CornerRadius(m.ClockCornerRadius);
        ApplyPowerPopupPlacementForEdge(edge);
    }

    private void ApplyPowerPopupPlacementForEdge(DockEdge edge)
    {
        switch (edge)
        {
            case DockEdge.Top:
                PowerMenuPopup.Placement = PlacementMode.Bottom;
                PowerMenuPopup.HorizontalOffset = 0;
                PowerMenuPopup.VerticalOffset = 10;
                break;

            case DockEdge.Left:
                PowerMenuPopup.Placement = PlacementMode.Right;
                PowerMenuPopup.HorizontalOffset = 10;
                PowerMenuPopup.VerticalOffset = 0;
                break;

            case DockEdge.Right:
                PowerMenuPopup.Placement = PlacementMode.Left;
                PowerMenuPopup.HorizontalOffset = -10;
                PowerMenuPopup.VerticalOffset = 0;
                break;

            case DockEdge.Bottom:
            default:
                PowerMenuPopup.Placement = PlacementMode.Top;
                PowerMenuPopup.HorizontalOffset = 0;
                PowerMenuPopup.VerticalOffset = -10;
                break;
        }
    }

    private static void ApplyDividerMetrics(Border divider, DockLayoutMetrics m, bool isVertical)
    {
        if (isVertical)
        {
            divider.Width = m.DividerHeight;
            divider.Height = 1.0;
            divider.Margin = new Thickness(0, m.DividerHorizontalMargin, 0, m.DividerHorizontalMargin);
        }
        else
        {
            divider.Width = 1.0;
            divider.Height = m.DividerHeight;
            divider.Margin = new Thickness(m.DividerHorizontalMargin, 0, m.DividerHorizontalMargin, 0);
        }

        divider.HorizontalAlignment = HorizontalAlignment.Center;
        divider.VerticalAlignment = VerticalAlignment.Center;
    }

    private static void ApplyToolButtonMetrics(Button button, DockLayoutMetrics m, bool isFirst, bool isVertical)
    {
        button.Width = m.ToolButtonSize;
        button.Height = m.ToolButtonSize;
        button.FontSize = m.ToolButtonFontSize;
        button.Margin = isFirst
            ? new Thickness(0)
            : (isVertical ? new Thickness(0, m.ToolButtonSpacing, 0, 0) : new Thickness(m.ToolButtonSpacing, 0, 0, 0));
    }

    private void ApplyMetricsToPanelTiles(DockMagnifyingPanel panel, DockLayoutMetrics m)
    {
        foreach (var tile in panel.Children.OfType<Border>())
        {
            if (tile.Tag is DockSlotItem slot)
                ApplyTileLayoutMetrics(tile, slot, m);
        }
    }

    private void ApplyTileLayoutMetrics(Border tile, DockSlotItem slot, DockLayoutMetrics m)
    {
        var isVertical = DockMagnificationCalculator.IsVerticalEdge(_appConfig.Dock.DockEdge);
        tile.Width = m.TileWidth;
        tile.Height = m.TileHeight;
        tile.Margin = isVertical
            ? new Thickness(0, m.TileHorizontalMargin, 0, m.TileHorizontalMargin)
            : new Thickness(m.TileHorizontalMargin, 0, m.TileHorizontalMargin, 0);
        tile.Padding = new Thickness(m.TilePaddingHorizontal, m.TilePaddingTop, m.TilePaddingHorizontal, m.TilePaddingBottom);
        tile.CornerRadius = new CornerRadius(m.TileCornerRadius);

        if (tile.Child is Grid grid && grid.RowDefinitions.Count >= 2)
        {
            grid.RowDefinitions[1].Height = new GridLength(m.IndicatorRowHeight);

            if (grid.Children.Count >= 1 && grid.Children[0] is ContentControl iconHost)
            {
                if (iconHost.Content is Image img)
                {
                    img.Width = m.IconVisualSize;
                    img.Height = m.IconVisualSize;
                }
                else if (iconHost.Content is TextBlock glyph)
                {
                    glyph.FontSize = Math.Round(m.IconSize * 0.56, 1);
                }
            }

            if (grid.Children.Count >= 2 && grid.Children[1] is Border indicator)
            {
                indicator.Height = m.IndicatorHeight;
                indicator.CornerRadius = new CornerRadius(Math.Round(m.IndicatorHeight * 0.55, 1));
                ApplyIndicatorState(indicator, slot, m);
            }
        }
    }

    private void ApplyClockSettings()
    {
        var showClock = _appConfig.Dock.ShowDockClock;
        var vis = showClock ? Visibility.Visible : Visibility.Collapsed;
        ClockDivider.Visibility = vis;
        DockClockButton.Visibility = vis;

        if (showClock)
        {
            ClockDateText.Visibility = _appConfig.Dock.ClockShowDate ? Visibility.Visible : Visibility.Collapsed;
            UpdateClockDisplay(force: true);
            if (!_isIntellihideSoftHidden && !_clockTimer.IsEnabled)
                _clockTimer.Start();
        }
        else
        {
            _clockTimer.Stop();
            PowerMenuPopup.IsOpen = false;
        }
    }

    private void UpdateClockDisplay(bool force)
    {
        if (!_appConfig.Dock.ShowDockClock)
            return;

        var now = DateTime.Now;
        var minuteStamp = (now.Hour * 60) + now.Minute;
        var dayStamp = (now.Year * 400) + now.DayOfYear;
        if (!force && !_appConfig.Dock.ClockShowSeconds &&
            minuteStamp == _lastClockMinuteStamp &&
            dayStamp == _lastClockDayStamp)
        {
            return;
        }

        _lastClockMinuteStamp = minuteStamp;
        _lastClockDayStamp = dayStamp;

        var isVertical = DockMagnificationCalculator.IsVerticalEdge(_appConfig.Dock.DockEdge);
        var timeText = isVertical
            ? DockClockFormatter.FormatVerticalTime(now, _appConfig.Dock.ClockUse24Hour, _appConfig.Dock.ClockShowSeconds)
            : DockClockFormatter.FormatTime(now, _appConfig.Dock.ClockUse24Hour, _appConfig.Dock.ClockShowSeconds);
        var dateText = isVertical ? DockClockFormatter.FormatCompactDate(now) : DockClockFormatter.FormatDate(now);
        var tooltipText = DockClockFormatter.FormatTooltip(now, _appConfig.Dock.ClockUse24Hour);

        if (force || !string.Equals(_lastClockTimeText, timeText, StringComparison.Ordinal))
        {
            _lastClockTimeText = timeText;
            ClockTimeText.Text = timeText;
        }

        if (force || !string.Equals(_lastClockDateText, dateText, StringComparison.Ordinal))
        {
            _lastClockDateText = dateText;
            ClockDateText.Text = dateText;
        }

        if (force || !string.Equals(_lastClockTooltipText, tooltipText, StringComparison.Ordinal))
        {
            _lastClockTooltipText = tooltipText;
            DockClockButton.ToolTip = tooltipText;
        }
    }

    public void UpdateQuickToolStates()
    {
        var showNativeIconsBtn = _appConfig.Dock.ShowDesktopIconsToggleButton;
        var nativeVisible = _nativeIcons.AreIconsVisible();
        var boxesVisible = _appConfig.Behavior.BoxesVisible;
        var currentTheme = _appConfig.Appearance.Theme;

        if (_lastQuickToolsShowNative == showNativeIconsBtn &&
            _lastQuickToolsNativeVisible == nativeVisible &&
            _lastQuickToolsBoxesVisible == boxesVisible &&
            _lastQuickToolsTheme == currentTheme)
        {
            return;
        }

        _lastQuickToolsShowNative = showNativeIconsBtn;
        _lastQuickToolsNativeVisible = nativeVisible;
        _lastQuickToolsBoxesVisible = boxesVisible;
        _lastQuickToolsTheme = currentTheme;

        ToggleNativeIconsButton.Visibility = showNativeIconsBtn ? Visibility.Visible : Visibility.Collapsed;

        var nativeGeometryKey = nativeVisible ? "DgIconDesktopIconsVisible" : "DgIconDesktopIconsHidden";
        if (TryFindResource(nativeGeometryKey) is Geometry nativeGeometry)
            ToggleNativeIconsPath.Data = nativeGeometry;

        ToggleNativeIconsButton.Foreground = nativeVisible
            ? (Brush)FindResource("DgTextPrimaryBrush")
            : (Brush)FindResource("DgAccentBrush");
        ToggleNativeIconsButton.ToolTip = nativeVisible
            ? "点击隐藏系统原生桌面图标"
            : "原生桌面图标已隐藏（点击恢复显示）";

        ToggleBoxesButton.Foreground = boxesVisible
            ? (Brush)FindResource("DgTextPrimaryBrush")
            : (Brush)FindResource("DgAccentBrush");
        ToggleBoxesButton.ToolTip = boxesVisible
            ? "点击隐藏所有桌面盒子"
            : "桌面盒子已隐藏（点击恢复显示）";
    }

    public void RefreshDock(bool forceIconReload = false)
    {
        if (_isClosed)
            return;

        if (_isDragging)
        {
            _pendingRefreshAfterDrag = true;
            return;
        }

        var running = _windowTracker.GetRunningWindows();
        var snapshot = _dockManager.BuildSnapshot(running);

        // Recompute constrained adaptive layout whenever item count changes so vertical/horizontal Docks
        // never push QuickTools or the Clock capsule off-screen or stretch floor-to-ceiling.
        var nextMetrics = ComputeCurrentLayoutMetrics(
            pinnedCount: snapshot.PinnedSlots.Count,
            runningCount: snapshot.RunningOnlySlots.Count);
        var metricsChanged = nextMetrics != _layoutMetrics ||
                             Math.Abs(PinnedPanel.MaxScale - _effectiveMaxMagnificationScale) > 0.005;
        if (metricsChanged)
        {
            _layoutMetrics = nextMetrics;
            ApplyLayoutMetricsToChrome(_layoutMetrics);
            PinnedPanel.DockScale = _layoutMetrics.Scale;
            PinnedPanel.MaxScale = _effectiveMaxMagnificationScale;
            RunningPanel.DockScale = _layoutMetrics.Scale;
            RunningPanel.MaxScale = _effectiveMaxMagnificationScale;
        }

        var metrics = _layoutMetrics;
        var pinnedChanged = SyncPanelSlots(PinnedPanel, snapshot.PinnedSlots, metrics, forceIconReload);
        var runningChanged = SyncPanelSlots(RunningPanel, snapshot.RunningOnlySlots, metrics, forceIconReload);

        var prevDividerVis = RunningDivider.Visibility;
        RunningDivider.Visibility = snapshot.RunningOnlySlots.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateQuickToolStates();
        if (HasActiveWindowPreviewPopup && !string.IsNullOrEmpty(_activePopupSlotId))
        {
            var activeSlot = snapshot.PinnedSlots.FirstOrDefault(s => string.Equals(s.Id, _activePopupSlotId, StringComparison.Ordinal))
                ?? snapshot.RunningOnlySlots.FirstOrDefault(s => string.Equals(s.Id, _activePopupSlotId, StringComparison.Ordinal));
            if (activeSlot is null || activeSlot.RunningCount == 0)
            {
                DismissActiveWindowPopup();
            }
            else
            {
                if (_activePeekWindowHandle != 0 &&
                    (!activeSlot.RunningWindows.Any(w => w.Handle == _activePeekWindowHandle) ||
                     !DwmPeekService.IsWindowAlive(_activePeekWindowHandle)))
                {
                    CancelThumbnailPeek();
                }
                else if (_pendingThumbnailPeekHandle != 0 &&
                         (!activeSlot.RunningWindows.Any(w => w.Handle == _pendingThumbnailPeekHandle) ||
                          !DwmPeekService.IsWindowAlive(_pendingThumbnailPeekHandle)))
                {
                    _thumbnailPeekTimer.Stop();
                    _pendingThumbnailPeekHandle = 0;
                }
            }
        }
        else if (_activePeekWindowHandle != 0 || _pendingThumbnailPeekHandle != 0)
        {
            CancelThumbnailPeek();
        }
        if (pinnedChanged || runningChanged || metricsChanged || prevDividerVis != RunningDivider.Visibility)
        {
            InvalidateMeasure();
            ScheduleReposition();
        }
    }

    private bool SyncPanelSlots(
        DockMagnifyingPanel panel,
        IReadOnlyList<DockSlotItem> slots,
        DockLayoutMetrics metrics,
        bool forceIconReload)
    {
        var sameOrder = panel.Children.Count == slots.Count;
        if (sameOrder)
        {
            for (var i = 0; i < slots.Count; i++)
            {
                if (panel.Children[i] is not Border tile ||
                    tile.Tag is not DockSlotItem prev ||
                    !string.Equals(prev.Id, slots[i].Id, StringComparison.Ordinal))
                {
                    sameOrder = false;
                    break;
                }
            }
        }

        if (sameOrder)
        {
            for (var i = 0; i < slots.Count; i++)
            {
                var tile = (Border)panel.Children[i];
                var prev = (DockSlotItem)tile.Tag;
                UpdateDockSlotElement(tile, prev, slots[i], metrics, forceIconReload);
            }
            return false;
        }

        // Preserve surviving tiles so currently magnified icons can smoothly animate back to 1.0 instead of snapping
        var existingById = new Dictionary<string, Border>(StringComparer.Ordinal);
        foreach (var child in panel.Children.OfType<Border>())
        {
            if (child.Tag is DockSlotItem existingSlot)
                existingById.TryAdd(existingSlot.Id, child);
        }

        panel.Children.Clear();
        foreach (var slot in slots)
        {
            if (existingById.TryGetValue(slot.Id, out var reusedTile) && reusedTile.Tag is DockSlotItem prevSlot)
            {
                UpdateDockSlotElement(reusedTile, prevSlot, slot, metrics, forceIconReload);
                panel.Children.Add(reusedTile);
            }
            else
            {
                panel.Children.Add(BuildDockSlotElement(slot, metrics));
            }
        }

        panel.SmoothResetScales();
        return true;
    }

    public void ScheduleReposition()
    {
        if (_isClosed || _repositionScheduled)
            return;

        _repositionScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _repositionScheduled = false;
            if (!_isClosed && IsLoaded)
                RepositionDock();
        });
    }

    public void RepositionDock()
    {
        if (_isClosed || !IsLoaded || _positionGuard.IsUpdatingPosition)
            return;

        var dipWidth = ActualWidth;
        var dipHeight = ActualHeight;
        if (!double.IsFinite(dipWidth) || dipWidth <= 0 || !double.IsFinite(dipHeight) || dipHeight <= 0)
        {
            ScheduleReposition();
            return;
        }

        // Bind strictly to this DockWindow's target monitor work area via Win32 GetMonitorInfo
        // (NEVER SystemParameters.WorkArea, which pulls secondary-monitor docks back to primary).
        var monitor = _targetMonitor;
        if (monitor.Handle != 0 && DisplayMonitorService.TryGetMonitorInfoByHandle(monitor.Handle, out var liveTarget))
        {
            monitor = liveTarget;
            _targetMonitor = liveTarget;
        }
        else if (monitor.Handle == 0 && DisplayMonitorService.TryGetMonitorInfoForWindow(this, out var hostMonitor))
        {
            monitor = hostMonitor;
            _targetMonitor = hostMonitor;
        }

        var placement = DockPositionCalculator.CalculatePlacement(
            monitor,
            dipWidth,
            dipHeight,
            _appConfig.Dock.AutoHideSystemTaskbar,
            _appConfig.Dock.DockEdge,
            _appConfig.Dock.DockOffsetX,
            _appConfig.Dock.DockOffsetY);

        _positionGuard.TryExecute(() =>
        {
            var hasPhysicalRect = DisplayMonitorService.TryGetWindowPhysicalRect(this, out var currentRect);
            var currentMonitorHandle = DisplayMonitorService.GetWindowMonitorHandle(this);
            var onTargetMonitor = monitor.Handle == 0 || currentMonitorHandle == monitor.Handle;

            if (hasPhysicalRect)
            {
                _cachedWindowPhysicalRect = currentRect;
                if (onTargetMonitor &&
                    !DockPositionGuard.ShouldUpdatePhysicalPosition(currentRect, placement.PhysicalLeft, placement.PhysicalTop))
                {
                    return;
                }
            }

            if (DisplayMonitorService.MoveWindowPhysical(this, placement.PhysicalLeft, placement.PhysicalTop))
            {
                if (DisplayMonitorService.TryGetWindowPhysicalRect(this, out var updatedRect))
                    _cachedWindowPhysicalRect = updatedRect;
                else
                    _cachedWindowPhysicalRect = new PhysicalRect(
                        placement.PhysicalLeft,
                        placement.PhysicalTop,
                        placement.PhysicalLeft + placement.PhysicalWidth,
                        placement.PhysicalTop + placement.PhysicalHeight);
                return;
            }

            // Fallback when HWND is unavailable: apply DIP coordinates only if delta >= 0.5 DIP
            if (!DockPositionGuard.ShouldUpdateDipPosition(Left, Top, placement.DipLeft, placement.DipTop))
                return;

            Left = placement.DipLeft;
            Top = placement.DipTop;
        });

        UpdateCachedDockPillZone(dipWidth, dipHeight);
    }

    private void NotifyWheelHitStateChanged() =>
        WheelHitStateChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Exports this Dock's HWND and cached physical pill rectangle when it can safely accept
    /// mouse-wheel virtual desktop switching (visible, hit-testable, not soft-hidden, not dodging,
    /// and no interactive overlay/popup/drag active).
    /// </summary>
    public bool TryGetWheelHitTarget(out WheelHitTarget target)
    {
        target = default;
        if (_isClosed || !IsVisible || !IsHitTestVisible || _isIntellihideSoftHidden || _isTrayPeekDodging)
            return false;
        if (IsFullscreenHidden && !IsTemporarilyRevealed)
            return false;
        if (HasActiveOverlay)
            return false;

        var hwnd = _registeredHwnd != 0 ? _registeredHwnd : new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
            return false;

        if (_cachedDockPillPhysicalRect is { IsEmpty: false } cachedPillRect)
        {
            target = new WheelHitTarget(hwnd, cachedPillRect);
            return true;
        }

        if (IsLoaded && TryGetElementPhysicalBounds(DockPill, out var livePillRect))
        {
            _cachedDockPillPhysicalRect = livePillRect;
            target = new WheelHitTarget(hwnd, livePillRect);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Returns true when the given physical screen point (e.g. the mouse-wheel hook cursor position)
    /// lies on the visible, unobstructed Dock pill with no active overlay. Hidden / click-through /
    /// tray-peek / occluded (e.g. DesktopOnly behind normal windows) states return false.
    /// </summary>
    public bool IsScreenPointOnDockPill(int screenX, int screenY)
    {
        if (!TryGetWheelHitTarget(out var target))
            return false;

        return target.PillRect.Contains(screenX, screenY) &&
               DesktopHostService.IsCursorOverWindow(target.Hwnd, screenX, screenY);
    }

    public DockMonitorZone GetIntellihideDockZone()
    {
        if (!_isClosed && IsVisible && IsLoaded && TryGetElementPhysicalBounds(DockPill, out var livePillRect))
        {
            _cachedDockPillPhysicalRect = livePillRect;
            return new DockMonitorZone(_targetMonitor.Handle, _targetMonitor.BoundsPx, livePillRect);
        }

        if (_cachedDockPillPhysicalRect is { IsEmpty: false } cachedPillRect)
            return new DockMonitorZone(_targetMonitor.Handle, _targetMonitor.BoundsPx, cachedPillRect);

        var isVertical = DockMagnificationCalculator.IsVerticalEdge(_appConfig.Dock.DockEdge);
        var dipW = double.IsFinite(ActualWidth) && ActualWidth > 0 ? ActualWidth : (isVertical ? 110.0 : 420.0);
        var dipH = double.IsFinite(ActualHeight) && ActualHeight > 0 ? ActualHeight : (isVertical ? 420.0 : 110.0);

        var estimatedPill = DockPositionCalculator.CalculateDockPillBounds(
            _targetMonitor,
            _layoutMetrics,
            dipW,
            dipH,
            _appConfig.Dock.AutoHideSystemTaskbar,
            _appConfig.Dock.DockEdge,
            _appConfig.Dock.DockOffsetX,
            _appConfig.Dock.DockOffsetY);

        return new DockMonitorZone(_targetMonitor.Handle, _targetMonitor.BoundsPx, estimatedPill);
    }

    private void UpdateCachedDockPillZone(double dipWidth, double dipHeight)
    {
        PhysicalRect nextPillRect;
        if (IsVisible && IsLoaded && TryGetElementPhysicalBounds(DockPill, out var livePillRect))
        {
            nextPillRect = livePillRect;
        }
        else
        {
            nextPillRect = DockPositionCalculator.CalculateDockPillBounds(
                _targetMonitor,
                _layoutMetrics,
                dipWidth,
                dipHeight,
                _appConfig.Dock.AutoHideSystemTaskbar,
                _appConfig.Dock.DockEdge,
                _appConfig.Dock.DockOffsetX,
                _appConfig.Dock.DockOffsetY);
        }

        if (_cachedDockPillPhysicalRect != nextPillRect)
        {
            _cachedDockPillPhysicalRect = nextPillRect;
            DockZoneChanged?.Invoke(this, EventArgs.Empty);
            NotifyWheelHitStateChanged();
        }
    }

    public void SetFullscreenHidden(bool isFullscreenOnMonitor)
    {
        if (_isClosed)
            return;

        var previousFullscreen = _isFullscreenOnMonitor;
        _isFullscreenOnMonitor = isFullscreenOnMonitor;

        if (!_appConfig.ShowDock || !_appConfig.Dock.Enabled)
        {
            _edgeRevealStateMachine.Reset(isFullscreenHidden: false);
            HideDock();
            return;
        }

        var shouldHideForFullscreen = isFullscreenOnMonitor && _appConfig.Dock.AutoHideOnFullscreen;
        if (!shouldHideForFullscreen)
        {
            if (!previousFullscreen && IsDockVisuallyShown && _edgeRevealStateMachine.State == DockEdgeRevealVisualState.Normal)
                return;

            _edgeRevealStateMachine.Reset(isFullscreenHidden: false);
            RestoreNormalVisibility();
            return;
        }

        // Fullscreen/intellihide auto-hide is active on this monitor.
        // Never hide the Dock out from under an open interactive overlay (e.g., Control Center
        // when the user toggles Smart Auto-Hide ON); hold visible until the overlay dismisses.
        if (SmartAutoHideCoordinator.ShouldDeferHideForActiveOverlay(shouldHideForFullscreen, HasActiveOverlay))
        {
            if (_appConfig.Dock.RevealDockOnBottomEdge &&
                _edgeRevealStateMachine.State == DockEdgeRevealVisualState.Normal)
            {
                _edgeRevealStateMachine.HoldTemporarilyRevealed();
            }
            return;
        }

        if (!_appConfig.Dock.RevealDockOnBottomEdge ||
            _edgeRevealStateMachine.State == DockEdgeRevealVisualState.Normal)
        {
            var wasTemporarilyRevealed = IsTemporarilyRevealed;
            _edgeRevealStateMachine.Reset(isFullscreenHidden: true);
            CancelFadeAnimation();
            RestoreDesktopLayerIfNeededBeforeHide(wasTemporarilyRevealed);
            SoftHideDockForIntellihide();
        }
    }

    public void UpdateEdgeRevealTick(int cursorX, int cursorY, long nowMs)
    {
        if (_isClosed || !_appConfig.ShowDock || !_appConfig.Dock.Enabled)
            return;

        var isAtEdge = DockPositionCalculator.IsPointAtMonitorEdge(
            _targetMonitor,
            cursorX,
            cursorY,
            _appConfig.Dock.DockEdge,
            edgeTolerancePx: 2);

        var isInsideDock = false;
        if (IsDockVisuallyShown)
        {
            PhysicalRect dockVisibleRect;
            if (TryGetElementPhysicalBounds(DockPill, out var livePillRect))
            {
                _cachedDockPillPhysicalRect = livePillRect;
                dockVisibleRect = livePillRect;
            }
            else if (_cachedDockPillPhysicalRect is { IsEmpty: false } cachedPillRect)
            {
                dockVisibleRect = cachedPillRect;
            }
            else
            {
                dockVisibleRect = GetIntellihideDockZone().DockBoundsPx;
            }

            var dpiScale = Math.Max(_targetMonitor.SafeDpiScaleX, _targetMonitor.SafeDpiScaleY);
            var hitBufferPx = Math.Clamp(
                (int)Math.Round(DockEdgeRevealStateMachine.DefaultDockHitBufferPx * dpiScale),
                8,
                12);

            isInsideDock = DockEdgeRevealStateMachine.IsCursorInsideDockArea(
                dockVisibleRect,
                cursorX,
                cursorY,
                hitBufferPx);
        }

        // Branch 1: Fullscreen auto-hide reveal (temporary show + topmost above fullscreen app)
        if (IsFullscreenHidden || _edgeRevealStateMachine.State == DockEdgeRevealVisualState.TemporarilyRevealed)
        {
            _desktopLayerRevealStateMachine.Reset(isFullscreenHidden: false);
            var step = _edgeRevealStateMachine.Update(
                nowMs: nowMs,
                isFullscreenHiddenActive: _isFullscreenOnMonitor && _appConfig.Dock.AutoHideOnFullscreen,
                revealOnBottomEdgeEnabled: _appConfig.Dock.RevealDockOnBottomEdge,
                isCursorAtBottomEdge: isAtEdge,
                isCursorInsideDock: isInsideDock,
                hasOpenInteractiveOverlay: HasActiveOverlay);

            if (!step.StateChanged)
                return;

            switch (step.State)
            {
                case DockEdgeRevealVisualState.TemporarilyRevealed:
                    RevealTemporarilyOverFullscreen();
                    break;

                case DockEdgeRevealVisualState.FullscreenHidden:
                    HideBackToFullscreenQuietly();
                    break;

                case DockEdgeRevealVisualState.Normal:
                    RestoreNormalVisibility();
                    break;
            }
            return;
        }

        // Branch 2: DesktopOnly layer temporary topmost reveal on screen-edge hover
        if (_appConfig.Dock.LayerMode == DockLayerMode.DesktopOnly)
        {
            var desktopStep = _desktopLayerRevealStateMachine.Update(
                nowMs: nowMs,
                isFullscreenHiddenActive: _appConfig.Dock.RevealDockOnBottomEdge,
                revealOnBottomEdgeEnabled: _appConfig.Dock.RevealDockOnBottomEdge,
                isCursorAtBottomEdge: isAtEdge,
                isCursorInsideDock: isInsideDock,
                hasOpenInteractiveOverlay: HasActiveOverlay);

            if (desktopStep.StateChanged)
            {
                var temporarilyTopmost = desktopStep.State == DockEdgeRevealVisualState.TemporarilyRevealed;
                DesktopHostService.ApplyDockLayerMode(this, desktopOnly: true, temporarilyTopmost: temporarilyTopmost);
            }
        }
    }

    private void RevealTemporarilyOverFullscreen()
    {
        CancelFadeAnimation();
        var wasShown = IsDockVisuallyShown;

        _isIntellihideSoftHidden = false;
        SyncClickThroughState();

        if (!IsVisible)
        {
            Opacity = 0.0;
            Show();
        }
        else if (!wasShown)
        {
            Opacity = 0.0;
        }

        ApplyClockSettings();
        RepositionDock();
        DesktopHostService.ApplyDockLayerMode(
            this,
            desktopOnly: _appConfig.Dock.LayerMode == DockLayerMode.DesktopOnly,
            temporarilyTopmost: true);

        var anim = new DoubleAnimation(Opacity, 1.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, anim);
        NotifyWheelHitStateChanged();
    }

    private void HideBackToFullscreenQuietly()
    {
        if (!IsDockVisuallyShown)
        {
            RestoreDesktopLayerIfNeededBeforeHide(wasTemporarilyRevealed: true);
            return;
        }

        var generation = ++_fadeAnimationGeneration;
        var anim = new DoubleAnimation(Opacity, 0.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        anim.Completed += (_, _) =>
        {
            if (_isClosed || generation != _fadeAnimationGeneration)
                return;

            if (_edgeRevealStateMachine.State == DockEdgeRevealVisualState.FullscreenHidden)
            {
                BeginAnimation(OpacityProperty, null);
                RestoreDesktopLayerIfNeededBeforeHide(wasTemporarilyRevealed: true);
                SoftHideDockForIntellihide();
            }
        };
        BeginAnimation(OpacityProperty, anim);
    }

    /// <summary>
    /// Smoothly fades out the bottom primary Dock (and temporarily enables click-through)
    /// while the native Windows taskbar surfaces during System Tray Peek, then restores cleanly.
    /// </summary>
    public void SetTrayPeekDodging(bool peekingTaskbar)
    {
        if (_isClosed)
            return;

        var shouldDodge = SystemTrayPeekStateMachine.ShouldDockDodgeForTrayPeek(
            _appConfig.Dock.DockEdge,
            _targetMonitor.IsPrimary,
            peekingTaskbar);

        if (shouldDodge == _isTrayPeekDodging)
            return;

        _isTrayPeekDodging = shouldDodge;

        if (shouldDodge)
        {
            DismissActiveWindowPopup();
            PinnedPanel.SmoothResetScales();
            RunningPanel.SmoothResetScales();
            SyncClickThroughState();
            NotifyWheelHitStateChanged();

            if (!IsDockVisuallyShown)
                return;

            var generation = ++_fadeAnimationGeneration;
            var fadeOut = new DoubleAnimation(Opacity, 0.0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            fadeOut.Completed += (_, _) =>
            {
                if (_isClosed || generation != _fadeAnimationGeneration)
                    return;
                if (_isTrayPeekDodging)
                {
                    BeginAnimation(OpacityProperty, null);
                    Opacity = 0.0;
                }
            };
            BeginAnimation(OpacityProperty, fadeOut);
        }
        else
        {
            SyncClickThroughState();
            NotifyWheelHitStateChanged();

            if (!IsDockVisuallyShown || (IsFullscreenHidden && !IsTemporarilyRevealed))
                return;

            var generation = ++_fadeAnimationGeneration;
            var fadeIn = new DoubleAnimation(Opacity, 1.0, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            fadeIn.Completed += (_, _) =>
            {
                if (_isClosed || generation != _fadeAnimationGeneration)
                    return;
                if (!_isTrayPeekDodging && !_isIntellihideSoftHidden)
                {
                    BeginAnimation(OpacityProperty, null);
                    Opacity = 1.0;
                }
            };
            BeginAnimation(OpacityProperty, fadeIn);
        }
    }

    private void RestoreNormalVisibility()
    {
        CancelFadeAnimation();
        _isIntellihideSoftHidden = false;
        SyncClickThroughState();

        if (!IsVisible)
            Show();

        Opacity = _isTrayPeekDodging ? 0.0 : 1.0;

        var desktopOnly = _appConfig.Dock.LayerMode == DockLayerMode.DesktopOnly;
        var isPinnedToDesktop = DesktopHostService.IsDockPinnedToDesktop(this);
        var needsLayerSync = desktopOnly
            ? (!isPinnedToDesktop || Topmost)
            : (isPinnedToDesktop || !Topmost);
        if (needsLayerSync)
            ApplyEffectiveLayerMode();

        ApplyClockSettings();
        RepositionDock();
        NotifyWheelHitStateChanged();
    }

    private void CancelFadeAnimation()
    {
        _fadeAnimationGeneration++;
        BeginAnimation(OpacityProperty, null);
    }

    private void RestoreDesktopLayerIfNeededBeforeHide(bool wasTemporarilyRevealed)
    {
        if (_appConfig.Dock.LayerMode == DockLayerMode.DesktopOnly && (wasTemporarilyRevealed || Topmost))
            ApplyEffectiveLayerMode();
    }

    private void SyncClickThroughState()
    {
        var shouldClickThrough = DesktopHostService.ShouldDockBeClickThrough(_isIntellihideSoftHidden, _isTrayPeekDodging);
        IsHitTestVisible = !shouldClickThrough;
        DesktopHostService.SetWindowClickThrough(this, clickThrough: shouldClickThrough);
    }

    /// <summary>
    /// Hides the Dock for Intellihide/fullscreen auto-hide without calling <see cref="Window.Hide"/>
    /// or <see cref="Window.Show"/> later: preserves the HWND while setting Opacity = 0 and
    /// WS_EX_TRANSPARENT so clicks pass straight through and DWM Topmost Z-order for third-party
    /// floating overlays is never perturbed.
    /// </summary>
    private void SoftHideDockForIntellihide()
    {
        CancelFadeAnimation();
        _clockTimer.Stop();
        PinnedPanel.StopAndCleanup();
        RunningPanel.StopAndCleanup();
        DockGlassSurface.StopAndCleanup();
        PowerMenuPopup.IsOpen = false;
        CloseActiveContextMenu();
        DismissActiveWindowPopup();
        if (_isControlCenterOpenOnDock?.Invoke(this) == true)
            _onHideControlCenter?.Invoke();
        if (_isStartPanelOpenOnDock?.Invoke(this) == true)
            _onHideStartPanel?.Invoke();

        _isIntellihideSoftHidden = true;
        Opacity = 0.0;
        SyncClickThroughState();
        NotifyWheelHitStateChanged();
    }

    public void HideDock()
    {
        CancelFadeAnimation();
        _clockTimer.Stop();
        PinnedPanel.StopAndCleanup();
        RunningPanel.StopAndCleanup();
        DockGlassSurface.StopAndCleanup();
        PowerMenuPopup.IsOpen = false;
        CloseActiveContextMenu();
        DismissActiveWindowPopup();
        if (_isControlCenterOpenOnDock?.Invoke(this) == true)
            _onHideControlCenter?.Invoke();
        if (_isStartPanelOpenOnDock?.Invoke(this) == true)
            _onHideStartPanel?.Invoke();
        if (_isIntellihideSoftHidden)
        {
            _isIntellihideSoftHidden = false;
            SyncClickThroughState();
        }
        if (IsVisible)
            Hide();
        NotifyWheelHitStateChanged();
    }

    private int GetHighDpiDockIconRequestPixels(double iconSize)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var effectiveDpi = Math.Max(
            Math.Max(dpi.DpiScaleX, dpi.DpiScaleY),
            Math.Max(_targetMonitor.SafeDpiScaleX, _targetMonitor.SafeDpiScaleY));
        var maxScale = _appConfig.Dock.EnableMagnification ? Math.Clamp(_appConfig.Dock.MagnificationScale, 1.0, 1.45) : 1.0;
        return ShellIconService.ComputePhysicalIconPixels(iconSize * maxScale, effectiveDpi);
    }

    private Border BuildDockSlotElement(DockSlotItem slot, DockLayoutMetrics metrics)
    {
        var isVertical = DockMagnificationCalculator.IsVerticalEdge(_appConfig.Dock.DockEdge);
        var tile = new Border
        {
            Width = metrics.TileWidth,
            Height = metrics.TileHeight,
            Margin = isVertical
                ? new Thickness(0, metrics.TileHorizontalMargin, 0, metrics.TileHorizontalMargin)
                : new Thickness(metrics.TileHorizontalMargin, 0, metrics.TileHorizontalMargin, 0),
            Padding = new Thickness(metrics.TilePaddingHorizontal, metrics.TilePaddingTop, metrics.TilePaddingHorizontal, metrics.TilePaddingBottom),
            CornerRadius = new CornerRadius(metrics.TileCornerRadius),
            Background = slot.IsActive ? (Brush)FindResource("DgHoverBrush") : Brushes.Transparent,
            Cursor = Cursors.Hand,
            Tag = slot,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        ApplySlotTooltip(tile, slot);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(metrics.IndicatorRowHeight) });

        var iconHost = new ContentControl
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            IsTabStop = false
        };
        BindSlotIconAsync(iconHost, slot, metrics);
        Grid.SetRow(iconHost, 0);
        grid.Children.Add(iconHost);

        var indicator = new Border
        {
            Height = metrics.IndicatorHeight,
            CornerRadius = new CornerRadius(Math.Round(metrics.IndicatorHeight * 0.55, 1)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        ApplyIndicatorState(indicator, slot, metrics);
        Grid.SetRow(indicator, 1);
        grid.Children.Add(indicator);

        tile.Child = grid;

        tile.MouseEnter += (_, _) =>
        {
            if (tile.Tag is DockSlotItem current && !current.IsActive)
                tile.Background = (Brush)FindResource("DgHoverBrush");
            HandleSlotTileMouseEnter(tile);
        };
        tile.MouseLeave += (_, _) =>
        {
            if (tile.Tag is DockSlotItem current && !current.IsActive)
                tile.Background = Brushes.Transparent;
            HandleSlotTileMouseLeave(tile);
        };

        tile.MouseLeftButtonDown += (_, e) =>
        {
            _dragStartPoint = e.GetPosition(this);
            _dragCandidate = tile.Tag as DockSlotItem;
            _dragCandidateTile = tile;
            _isDragging = false;
        };

        tile.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate is null || _isDragging)
                return;

            var pt = e.GetPosition(this);
            var thresholdX = Math.Max(5.0, SystemParameters.MinimumHorizontalDragDistance);
            var thresholdY = Math.Max(5.0, SystemParameters.MinimumVerticalDragDistance);
            if (Math.Abs(pt.X - _dragStartPoint.X) < thresholdX &&
                Math.Abs(pt.Y - _dragStartPoint.Y) < thresholdY)
            {
                return;
            }

            var candidate = _dragCandidate;
            var draggedTile = _dragCandidateTile;
            if (!candidate.IsPinned && string.IsNullOrWhiteSpace(candidate.TargetPath))
            {
                _dragCandidate = null;
                _dragCandidateTile = null;
                return;
            }

            _isDragging = true;
            NotifyWheelHitStateChanged();
            _pendingRefreshAfterDrag = false;
            _reorderCommittedDuringDrag = false;
            _dragSourcePinnedIndex = candidate.IsPinned ? FindPinnedTileIndex(candidate.Id) : -1;
            DismissActiveWindowPopup();

            if (_dragSourcePinnedIndex >= 0)
            {
                PinnedPanel.BeginDragReorder();
                if (draggedTile is not null)
                    draggedTile.Opacity = 0.38;
            }

            try
            {
                var payload = new InternalDragPayload(
                    InternalDragSource.Dock,
                    null,
                    candidate.Id,
                    candidate.TargetPath,
                    candidate.DisplayName,
                    IsPinned: candidate.IsPinned);
                var data = DragDropFormats.CreateDataObject(payload);
                var allowedEffects = candidate.IsPinned
                    ? DragDropEffects.Move | DragDropEffects.Copy | DragDropEffects.Link
                    : DragDropEffects.Copy | DragDropEffects.Link;
                DragDrop.DoDragDrop(tile, data, allowedEffects);
            }
            finally
            {
                if (draggedTile is not null)
                    draggedTile.Opacity = 1.0;

                HidePinnedDropIndicator();
                if (_dragSourcePinnedIndex >= 0)
                    PinnedPanel.EndDragReorder(snapOffsets: _reorderCommittedDuringDrag);

                var needsRefresh = _pendingRefreshAfterDrag;
                _dragCandidate = null;
                _dragCandidateTile = null;
                _isDragging = false;
                _dragSourcePinnedIndex = -1;
                _reorderCommittedDuringDrag = false;
                _pendingRefreshAfterDrag = false;
                NotifyWheelHitStateChanged();

                if (needsRefresh)
                    RefreshDock();
            }
        };

        tile.MouseLeftButtonUp += (_, _) =>
        {
            var hadCandidate = _dragCandidate is not null;
            _dragCandidate = null;
            _dragCandidateTile = null;
            if (_isDragging || !hadCandidate) return;
            if (tile.Tag is DockSlotItem current)
                HandleSlotClick(current, tile);
        };

        tile.MouseRightButtonUp += (_, e) =>
        {
            if (tile.Tag is DockSlotItem current)
                ShowSlotContextMenu(current, tile);
            e.Handled = true;
        };

        return tile;
    }

    private void UpdateDockSlotElement(Border tile, DockSlotItem prev, DockSlotItem next, DockLayoutMetrics metrics, bool forceIconReload)
    {
        tile.Tag = next;
        ApplySlotTooltip(tile, next);
        tile.Background = next.IsActive || tile.IsMouseOver
            ? (Brush)FindResource("DgHoverBrush")
            : Brushes.Transparent;

        ApplyTileLayoutMetrics(tile, next, metrics);

        if (tile.Child is Grid grid && grid.Children.Count >= 2)
        {
            if (grid.Children[0] is ContentControl iconHost &&
                (forceIconReload ||
                 prev.PrimaryWindowHandle != next.PrimaryWindowHandle ||
                 prev.IsRunning != next.IsRunning ||
                 !string.Equals(prev.TargetPath, next.TargetPath, StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(prev.AppUserModelId, next.AppUserModelId, StringComparison.OrdinalIgnoreCase)))
            {
                BindSlotIconAsync(iconHost, next, metrics);
            }

            if (grid.Children[1] is Border indicator)
                ApplyIndicatorState(indicator, next, metrics);
        }
    }

    private void BindSlotIconAsync(ContentControl iconHost, DockSlotItem slot, DockLayoutMetrics metrics)
    {
        var requestPx = GetHighDpiDockIconRequestPixels(metrics.IconSize);
        var aumid = slot.AppUserModelId;
        var requestTag = $"{slot.Id}|{slot.PrimaryWindowHandle}|{slot.TargetPath}|{aumid}|{requestPx}";
        iconHost.Tag = requestTag;

        // Fast O(1) LRU cache hit on UI thread (zero blocking, zero flicker)
        var cacheHit = slot.IsRunning
            ? _shellService.TryGetCachedIconForWindow(slot.PrimaryWindowHandle, slot.TargetPath, requestPx, out var cachedBmp, aumid)
            : _shellService.TryGetCachedIconForPath(slot.TargetPath, requestPx, out cachedBmp);

        if (cacheHit && cachedBmp is not null)
        {
            iconHost.Content = CreateSlotIconImage(cachedBmp, metrics);
            return;
        }

        // Show lightweight glyph placeholder immediately while extracting icon asynchronously on background STA worker
        if (iconHost.Content is not Image)
            iconHost.Content = CreateSlotIconPlaceholder(slot, metrics);

        // Defer uncached Shell COM icon extraction until after ContentRendered so initial Dock paint appears immediately
        if (!_hasRenderedFirstFrame)
        {
            _deferredIconRequests.Add((iconHost, slot, requestPx, requestTag));
            return;
        }

        QueueSlotIconExtraction(iconHost, slot, requestPx, requestTag);
    }

    private void FlushDeferredIconLoads()
    {
        if (_isClosed || _deferredIconRequests.Count == 0)
            return;

        var pending = _deferredIconRequests.ToArray();
        _deferredIconRequests.Clear();

        foreach (var (iconHost, slot, requestPx, requestTag) in pending)
        {
            if (_isClosed)
                break;

            if (!Equals(iconHost.Tag, requestTag))
                continue;

            QueueSlotIconExtraction(iconHost, slot, requestPx, requestTag);
        }
    }

    private void QueueSlotIconExtraction(ContentControl iconHost, DockSlotItem slot, int requestPx, string requestTag)
    {
        var cts = _iconLoadCts;
        if (_isClosed || cts is null)
            return;

        var ct = cts.Token;
        var slotIsRunning = slot.IsRunning;
        var hwnd = slot.PrimaryWindowHandle;
        var targetPath = slot.TargetPath;
        var aumid = slot.AppUserModelId;

        _ = Task.Run(async () =>
        {
            BitmapSource? loaded = null;
            try
            {
                loaded = slotIsRunning
                    ? await _shellService.GetIconForWindowAsync(hwnd, targetPath, requestPx, aumid, ct).ConfigureAwait(false)
                    : await _shellService.GetIconForPathAsync(targetPath, requestPx, ct).ConfigureAwait(false);
            }
            catch
            {
                // Ignore cancelled or unreadable shell items
            }

            if (loaded is null || ct.IsCancellationRequested || _isClosed)
                return;

            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (_isClosed || ct.IsCancellationRequested)
                    return;
                if (!Equals(iconHost.Tag, requestTag))
                    return;

                iconHost.Content = CreateSlotIconImage(loaded, _layoutMetrics);
            });
        }, ct);
    }

    private static Image CreateSlotIconImage(BitmapSource bmp, DockLayoutMetrics metrics)
    {
        var img = new Image
        {
            Source = bmp,
            Width = metrics.IconVisualSize,
            Height = metrics.IconVisualSize,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    private TextBlock CreateSlotIconPlaceholder(DockSlotItem slot, DockLayoutMetrics metrics)
    {
        var glyph = SystemShellCatalog.IsShellClsidPath(slot.TargetPath)
            ? SystemShellCatalog.GetFallbackGlyph(slot.TargetPath)
            : (slot.Kind == BoxItemKind.Folder ? "\uE8B7" : "\uE756");

        return new TextBlock
        {
            Text = glyph,
            FontFamily = IconFontFamily,
            FontSize = Math.Round(metrics.IconSize * 0.56, 1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("DgAccentBrush")
        };
    }

    private void ApplyIndicatorState(Border indicator, DockSlotItem slot, DockLayoutMetrics metrics)
    {
        if (!slot.IsRunning)
        {
            indicator.Visibility = Visibility.Collapsed;
            return;
        }

        indicator.Visibility = Visibility.Visible;
        indicator.Width = slot.IsActive
            ? metrics.IndicatorActiveWidth
            : (slot.RunningCount > 1 ? metrics.IndicatorMultiWidth : metrics.IndicatorSingleWidth);
        indicator.Background = slot.IsActive
            ? (Brush)FindResource("DgAccentBrush")
            : (Brush)FindResource("DgTextSecondaryBrush");
    }

    private static void ApplySlotTooltip(Border tile, DockSlotItem slot)
    {
        var tooltip = BuildSlotTooltip(slot);
        tile.ToolTip = tooltip;
        ToolTipService.SetIsEnabled(tile, tooltip is not null);
    }

    private static string? BuildSlotTooltip(DockSlotItem slot) =>
        DockPreviewHoverPolicy.ShouldShowPlainTooltip(slot) ? slot.DisplayName : null;

    private void CancelPendingHoverOpen()
    {
        _hoverPreviewOpenTimer.Stop();
        _pendingHoverPreviewTile = null;
        _pendingHoverPreviewSlotId = null;
    }

    private void RestartHoverCloseGraceTimer()
    {
        if (_isClosed || !HasActiveWindowPreviewPopup)
            return;

        _hoverPreviewCloseTimer.Stop();
        _hoverPreviewCloseTimer.Interval = TimeSpan.FromMilliseconds(DockPreviewHoverPolicy.HoverCloseGraceDelayMs);
        _hoverPreviewCloseTimer.Start();
    }

    private void DismissActiveWindowPopup(bool stopHoverTimers = true)
    {
        _hoverPreviewCloseTimer.Stop();
        CancelThumbnailPeek();
        if (stopHoverTimers)
            CancelPendingHoverOpen();

        var popup = _activePopup;
        _activePopup = null;
        _activePopupSlotId = null;
        _activePopupAnchorTile = null;
        _activePopupOpenedByClick = false;

        if (popup is not null)
        {
            popup.PointerEntered -= OnActivePopupPointerEntered;
            popup.PointerLeft -= OnActivePopupPointerLeft;
            popup.ThumbnailPeekStarted -= OnPopupThumbnailPeekStarted;
            popup.ThumbnailPeekEnded -= OnPopupThumbnailPeekEnded;
            popup.ThumbnailPeekCanceled -= OnPopupThumbnailPeekCanceled;
            try { popup.Dismiss(); } catch { }
            _requestMemoryTrim?.Invoke();
        }

        UpdateGlobalMouseDismissSubscription();
    }

    private void HandleSlotTileMouseEnter(Border tile)
    {
        var slot = tile.Tag as DockSlotItem;
        var isBlocked =
            _isClosed ||
            _isDragging ||
            PowerMenuPopup.IsOpen ||
            _isPowerConfirmDialogOpen ||
            (_activeContextMenu is { IsOpen: true });

        var activeSlotId = HasActiveWindowPreviewPopup ? _activePopupSlotId : null;
        var decision = DockPreviewHoverPolicy.DecideHoverEnter(
            slot,
            activeSlotId,
            _suppressedHoverSlotId,
            isBlocked);

        if (decision.CancelPendingOpen)
            CancelPendingHoverOpen();

        if (decision.CancelCloseTimer)
            _hoverPreviewCloseTimer.Stop();

        if (decision.Action is DockHoverEnterActionKind.ScheduleOpen or DockHoverEnterActionKind.ScheduleSwitch &&
            slot is not null)
        {
            _pendingHoverPreviewTile = tile;
            _pendingHoverPreviewSlotId = slot.Id;
            _hoverPreviewOpenTimer.Interval = TimeSpan.FromMilliseconds(decision.DelayMs);
            _hoverPreviewOpenTimer.Start();
        }
    }

    private void HandleSlotTileMouseLeave(Border tile)
    {
        if (tile.Tag is DockSlotItem leftSlot &&
            string.Equals(_suppressedHoverSlotId, leftSlot.Id, StringComparison.Ordinal))
        {
            _suppressedHoverSlotId = null;
        }

        if (ReferenceEquals(_pendingHoverPreviewTile, tile))
            CancelPendingHoverOpen();

        var isPointerOverPopup = _activePopup is { IsPointerOverPopup: true };
        if (DockPreviewHoverPolicy.ShouldStartCloseGraceOnTileLeave(HasActiveWindowPreviewPopup, isPointerOverPopup))
            RestartHoverCloseGraceTimer();
    }

    private void OnHoverPreviewOpenTimerTick(object? sender, EventArgs e)
    {
        _hoverPreviewOpenTimer.Stop();

        var tile = _pendingHoverPreviewTile;
        var expectedSlotId = _pendingHoverPreviewSlotId;
        _pendingHoverPreviewTile = null;
        _pendingHoverPreviewSlotId = null;

        if (_isClosed ||
            _isDragging ||
            PowerMenuPopup.IsOpen ||
            _isPowerConfirmDialogOpen ||
            (_activeContextMenu is { IsOpen: true }) ||
            tile is not { IsLoaded: true, IsVisible: true, IsMouseOver: true } ||
            tile.Tag is not DockSlotItem currentSlot ||
            !string.Equals(currentSlot.Id, expectedSlotId, StringComparison.Ordinal) ||
            !DockPreviewHoverPolicy.CanShowHoverPreview(currentSlot))
        {
            if (HasActiveWindowPreviewPopup && _activePopup is not { IsPointerOverPopup: true })
                RestartHoverCloseGraceTimer();
            return;
        }

        ShowOrUpdateWindowPreviewPopup(currentSlot, tile, triggeredByClick: false);
    }

    private void OnHoverPreviewCloseTimerTick(object? sender, EventArgs e)
    {
        _hoverPreviewCloseTimer.Stop();

        var isPointerOverPopup = _activePopup is { IsPointerOverPopup: true };
        var isPointerOverActiveAnchor = _activePopupAnchorTile is { IsLoaded: true, IsVisible: true, IsMouseOver: true };
        var hasPendingSwitch = _hoverPreviewOpenTimer.IsEnabled && _pendingHoverPreviewTile is { IsMouseOver: true };

        if (DockPreviewHoverPolicy.ShouldDismissOnCloseGraceElapsed(
                HasActiveWindowPreviewPopup,
                isPointerOverPopup,
                isPointerOverActiveAnchor,
                hasPendingSwitch))
        {
            DismissActiveWindowPopup(stopHoverTimers: false);
        }
    }

    private void OnActivePopupPointerEntered(object? sender, EventArgs e)
    {
        _hoverPreviewCloseTimer.Stop();
        CancelPendingHoverOpen();
    }

    private void OnActivePopupPointerLeft(object? sender, EventArgs e)
    {
        var isPointerOverAnchor = _activePopupAnchorTile is { IsLoaded: true, IsVisible: true, IsMouseOver: true };
        if (DockPreviewHoverPolicy.ShouldStartCloseGraceOnPopupLeave(HasActiveWindowPreviewPopup, isPointerOverAnchor))
            RestartHoverCloseGraceTimer();
    }

    private void OnPopupThumbnailPeekStarted(object? sender, nint windowHandle)
    {
        if (_isClosed || !ReferenceEquals(sender, _activePopup))
            return;

        _thumbnailPeekTimer.Stop();
        _pendingThumbnailPeekHandle = 0;
        _thumbnailPeekLeaveTimer.Stop();

        if (windowHandle == 0)
            return;

        // Already peeking inside the popup: crossing from one thumbnail to another switches
        // immediately, matching the Windows taskbar's boundary-crossing behavior.
        if (_activePeekWindowHandle != 0)
        {
            if (_activePeekWindowHandle == windowHandle)
                return;
            if (!TryStartAeroPeekNow(windowHandle))
                EndActiveAeroPeek();
            return;
        }

        _pendingThumbnailPeekHandle = windowHandle;
        _thumbnailPeekTimer.Interval = TimeSpan.FromMilliseconds(DockPeekPolicy.PeekDelayMs);
        _thumbnailPeekTimer.Start();
    }

    private void OnPopupThumbnailPeekEnded(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _activePopup))
            return;

        _thumbnailPeekTimer.Stop();
        _pendingThumbnailPeekHandle = 0;
        if (_activePeekWindowHandle != 0)
        {
            _thumbnailPeekLeaveTimer.Stop();
            _thumbnailPeekLeaveTimer.Interval = TimeSpan.FromMilliseconds(DockPeekPolicy.PeekLeaveGraceMs);
            _thumbnailPeekLeaveTimer.Start();
        }
    }

    private void OnPopupThumbnailPeekCanceled(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _activePopup))
            return;

        CancelThumbnailPeek();
    }

    private void OnThumbnailPeekTimerTick(object? sender, EventArgs e)
    {
        _thumbnailPeekTimer.Stop();
        var targetHandle = _pendingThumbnailPeekHandle;
        _pendingThumbnailPeekHandle = 0;

        if (_isClosed || targetHandle == 0)
            return;

        TryStartAeroPeekNow(targetHandle);
    }

    private void OnThumbnailPeekLeaveTimerTick(object? sender, EventArgs e)
    {
        _thumbnailPeekLeaveTimer.Stop();
        EndActiveAeroPeek();
    }

    private bool TryStartAeroPeekNow(nint targetHandle)
    {
        if (_isClosed || targetHandle == 0)
            return false;

        var isPopupVisible = HasActiveWindowPreviewPopup && _activePopup is { IsPointerOverPopup: true };
        if (!DockPeekPolicy.CanStartPeek(targetHandle, DwmPeekService.IsAeroPeekEnabled(), isPopupVisible))
            return false;

        if (_activePeekWindowHandle == targetHandle)
            return true;

        var dockHwnd = _registeredHwnd != 0 ? _registeredHwnd : new WindowInteropHelper(this).Handle;
        if (!DwmPeekService.TrySetWindowPeek(enable: true, targetHandle, dockHwnd))
            return false;

        _activePeekWindowHandle = targetHandle;
        return true;
    }

    private void CancelThumbnailPeek()
    {
        _thumbnailPeekTimer.Stop();
        _thumbnailPeekLeaveTimer.Stop();
        _pendingThumbnailPeekHandle = 0;
        EndActiveAeroPeek();
    }

    private void EndActiveAeroPeek()
    {
        var activeHandle = _activePeekWindowHandle;
        if (activeHandle == 0)
            return;

        _activePeekWindowHandle = 0;
        var dockHwnd = _registeredHwnd != 0 ? _registeredHwnd : new WindowInteropHelper(this).Handle;
        DwmPeekService.TrySetWindowPeek(enable: false, activeHandle, dockHwnd);
    }

    private void HandleSlotClick(DockSlotItem slot, FrameworkElement anchor)
    {
        PowerMenuPopup.IsOpen = false;
        _onHideControlCenter?.Invoke();
        CancelPendingHoverOpen();
        _hoverPreviewCloseTimer.Stop();

        var activeSlotId = HasActiveWindowPreviewPopup ? _activePopupSlotId : null;
        var previewAction = DockPreviewHoverPolicy.DecideClickPreviewAction(slot, activeSlotId, _activePopupOpenedByClick);
        switch (previewAction)
        {
            case DockSlotPreviewClickActionKind.CollapseActivePreview:
                _suppressedHoverSlotId = slot.Id;
                DismissActiveWindowPopup();
                return;

            case DockSlotPreviewClickActionKind.OpenOrSwitchPreviewImmediately:
                _suppressedHoverSlotId = null;
                ShowOrUpdateWindowPreviewPopup(slot, anchor, triggeredByClick: true);
                return;

            case DockSlotPreviewClickActionKind.DismissHoverPreviewAndActivatePrimary:
            {
                // Hover preview must not swallow the user's click: dismiss it and treat the click as a
                // normal taskbar-style click (minimize the foreground window, or activate the primary one).
                if (slot.IsRunning)
                    _suppressedHoverSlotId = slot.Id;
                DismissActiveWindowPopup();
                var primaryDecision = DockManager.DecidePrimaryWindowAction(slot);
                if (primaryDecision.Action == DockClickActionKind.MinimizeWindow)
                    _windowTracker.MinimizeWindow(primaryDecision.WindowHandle);
                else if (primaryDecision.Action == DockClickActionKind.ActivateWindow)
                    _windowTracker.ActivateWindow(primaryDecision.WindowHandle);
                return;
            }
        }

        // Single-window or non-running slot: dismiss any active hover preview and run quick click action.
        if (slot.IsRunning)
            _suppressedHoverSlotId = slot.Id;
        DismissActiveWindowPopup();

        var decision = DockManager.DecideClickAction(slot);
        switch (decision.Action)
        {
            case DockClickActionKind.Launch:
                try { _shellService.OpenPath(slot.TargetPath, slot.Arguments); }
                catch (Exception ex)
                {
                    MessageBox.Show($"无法启动 \"{slot.DisplayName}\"：{ex.Message}", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                break;

            case DockClickActionKind.ActivateWindow:
                _windowTracker.ActivateWindow(decision.WindowHandle);
                break;

            case DockClickActionKind.MinimizeWindow:
                _windowTracker.MinimizeWindow(decision.WindowHandle);
                break;
        }
    }

    private void ShowOrUpdateWindowPreviewPopup(DockSlotItem slot, FrameworkElement anchor, bool triggeredByClick)
    {
        if (_isClosed || !DockPreviewHoverPolicy.CanShowHoverPreview(slot))
            return;

        PowerMenuPopup.IsOpen = false;
        _hoverPreviewCloseTimer.Stop();
        if (triggeredByClick)
        {
            PinnedPanel.SmoothResetScales();
            RunningPanel.SmoothResetScales();
        }

        var monitor = _targetMonitor;
        if (monitor.Handle != 0 && DisplayMonitorService.TryGetMonitorInfoByHandle(monitor.Handle, out var liveMonitor))
        {
            monitor = liveMonitor;
            _targetMonitor = liveMonitor;
        }

        PhysicalRect anchorRect;
        if (!TryGetElementPhysicalBounds(anchor, out anchorRect))
        {
            var topLeft = anchor.PointToScreen(new Point(0, 0));
            var bottomRight = anchor.PointToScreen(new Point(Math.Max(1, anchor.ActualWidth), Math.Max(1, anchor.ActualHeight)));
            anchorRect = new PhysicalRect(
                (int)Math.Round(Math.Min(topLeft.X, bottomRight.X)),
                (int)Math.Round(Math.Min(topLeft.Y, bottomRight.Y)),
                (int)Math.Round(Math.Max(topLeft.X, bottomRight.X)),
                (int)Math.Round(Math.Max(topLeft.Y, bottomRight.Y)));
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        var dpiX = Math.Max(0.5, dpi.DpiScaleX);
        var edge = _appConfig.Dock.DockEdge;
        var work = monitor.WorkingAreaPx.Width > 0 && monitor.WorkingAreaPx.Height > 0
            ? monitor.WorkingAreaPx
            : monitor.BoundsPx;

        var availableHorizontalPx = edge switch
        {
            DockEdge.Left => Math.Max(240, work.Right - anchorRect.Right - (int)Math.Round(26 * dpiX)),
            DockEdge.Right => Math.Max(240, anchorRect.Left - work.Left - (int)Math.Round(26 * dpiX)),
            _ => Math.Max(240, work.Width - (int)Math.Round(24 * dpiX))
        };
        var maxContentDipWidth = Math.Max(216.0, availableHorizontalPx / dpiX - 48.0);

        void RepositionPopup(WindowListPopup targetPopup)
        {
            var popupDpi = VisualTreeHelper.GetDpi(targetPopup);
            var scaleX = popupDpi.DpiScaleX > 0.1 ? popupDpi.DpiScaleX : dpiX;
            var scaleY = popupDpi.DpiScaleY > 0.1 ? popupDpi.DpiScaleY : Math.Max(0.5, dpi.DpiScaleY);

            var popupPhysW = (int)Math.Round(targetPopup.ActualWidth * scaleX);
            var popupPhysH = (int)Math.Round(targetPopup.ActualHeight * scaleY);
            if (popupPhysW <= 0 || popupPhysH <= 0)
                return;

            var (physLeft, physTop) = DockPositionCalculator.ClampPopupForDockEdge(
                monitor,
                anchorRect,
                edge,
                popupPhysW,
                popupPhysH,
                marginPx: (int)Math.Round(8 * scaleX),
                gapPx: (int)Math.Round(10 * Math.Max(scaleX, scaleY)));

            if (!DisplayMonitorService.MoveWindowPhysical(targetPopup, physLeft, physTop))
            {
                targetPopup.Left = physLeft / scaleX;
                targetPopup.Top = physTop / scaleY;
            }
        }

        // Reuse the open preview popup in-place when switching between running apps so DWM thumbnails
        // unregister/re-register cleanly without destroying and flickering the popup window.
        if (HasActiveWindowPreviewPopup && _activePopup is { } existingPopup)
        {
            CancelThumbnailPeek();
            _activePopupSlotId = slot.Id;
            _activePopupAnchorTile = anchor;
            _activePopupOpenedByClick = triggeredByClick;
            existingPopup.UpdateTarget(
                slot.DisplayName,
                slot.RunningWindows,
                enableThumbnailPreview: _appConfig.Dock.EnableWindowThumbnailPreview,
                maxContentDipWidth: maxContentDipWidth,
                onRepositionRequested: RepositionPopup);
            UpdateGlobalMouseDismissSubscription();
            return;
        }

        DismissActiveWindowPopup(stopHoverTimers: false);

        var popup = new WindowListPopup(
            slot.DisplayName,
            slot.RunningWindows,
            hwnd => _windowTracker.ActivateWindow(hwnd),
            hwnd => _windowTracker.CloseWindow(hwnd),
            enableThumbnailPreview: _appConfig.Dock.EnableWindowThumbnailPreview,
            shellIconService: _shellService,
            maxContentDipWidth: maxContentDipWidth,
            onRepositionRequested: RepositionPopup);

        _activePopup = popup;
        _activePopupSlotId = slot.Id;
        _activePopupAnchorTile = anchor;
        _activePopupOpenedByClick = triggeredByClick;
        popup.PointerEntered += OnActivePopupPointerEntered;
        popup.PointerLeft += OnActivePopupPointerLeft;
        popup.ThumbnailPeekStarted += OnPopupThumbnailPeekStarted;
        popup.ThumbnailPeekEnded += OnPopupThumbnailPeekEnded;
        popup.ThumbnailPeekCanceled += OnPopupThumbnailPeekCanceled;
        popup.Closed += (_, _) =>
        {
            popup.PointerEntered -= OnActivePopupPointerEntered;
            popup.PointerLeft -= OnActivePopupPointerLeft;
            popup.ThumbnailPeekStarted -= OnPopupThumbnailPeekStarted;
            popup.ThumbnailPeekEnded -= OnPopupThumbnailPeekEnded;
            popup.ThumbnailPeekCanceled -= OnPopupThumbnailPeekCanceled;
            if (ReferenceEquals(_activePopup, popup))
            {
                CancelThumbnailPeek();
                _activePopup = null;
                _activePopupSlotId = null;
                _activePopupAnchorTile = null;
                _activePopupOpenedByClick = false;
                _hoverPreviewCloseTimer.Stop();
                _requestMemoryTrim?.Invoke();
            }
            UpdateGlobalMouseDismissSubscription();
        };
        UpdateGlobalMouseDismissSubscription();

        popup.Show();
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void CloseActiveContextMenu()
    {
        var menu = _activeContextMenu;
        _activeContextMenu = null;
        _contextMenuForegroundWatcher.Stop();
        if (menu is not null)
        {
            try { menu.IsOpen = false; } catch { }
        }
        UpdateGlobalMouseDismissSubscription();
    }

    private void OpenActiveContextMenu(ContextMenu menu)
    {
        CloseActiveContextMenu();
        menu.Opened += OnActiveContextMenuOpened;
        menu.Closed += OnActiveContextMenuClosed;
        _activeContextMenu = menu;
        _activeContextMenuOpenedAt = Environment.TickCount64;
        menu.IsOpen = true;
        UpdateGlobalMouseDismissSubscription();
    }

    private void OnActiveContextMenuOpened(object sender, RoutedEventArgs e)
    {
        _activeContextMenuOpenedAt = Environment.TickCount64;
        _contextMenuForegroundWatcher.Start(OnContextMenuForegroundChanged);
        UpdateGlobalMouseDismissSubscription();
    }

    private void OnActiveContextMenuClosed(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu closed)
        {
            closed.Opened -= OnActiveContextMenuOpened;
            closed.Closed -= OnActiveContextMenuClosed;
            if (ReferenceEquals(_activeContextMenu, closed))
            {
                _activeContextMenu = null;
                _contextMenuForegroundWatcher.Stop();
            }
        }
        UpdateGlobalMouseDismissSubscription();
    }

    private void OnContextMenuForegroundChanged()
    {
        if (_isClosed || _activeContextMenu is not { IsOpen: true })
            return;

        // Skip the foreground notification raised synchronously by the menu surface itself.
        if (Environment.TickCount64 - _activeContextMenuOpenedAt < 120)
            return;

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_isClosed)
                return;
            if (_activeContextMenu is { IsOpen: true })
                CloseActiveContextMenu();
        });
    }

    private static bool TryGetContextMenuPhysicalRect(ContextMenu menu, out PhysicalRect rect)
    {
        rect = default;
        if (!menu.IsOpen || !menu.IsLoaded)
            return false;

        if (DisplayMonitorService.TryGetVisualHostPhysicalRect(menu, out rect))
            return true;

        if (!menu.IsVisible || menu.ActualWidth <= 0 || menu.ActualHeight <= 0 ||
            PresentationSource.FromVisual(menu) is null)
        {
            return false;
        }

        try
        {
            var topLeft = menu.PointToScreen(new Point(0, 0));
            var bottomRight = menu.PointToScreen(new Point(menu.ActualWidth, menu.ActualHeight));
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

    private void AppendDockSystemMenuItems(ContextMenu menu)
    {
        menu.Items.Add(new Separator());

        if (_appConfig.Dock.AutoHideSystemTaskbar)
        {
            var showTaskbarMi = new MenuItem { Header = "显示系统任务栏" };
            showTaskbarMi.Click += (_, _) =>
            {
                menu.IsOpen = false;
                _onShowSystemTaskbar();
            };
            menu.Items.Add(showTaskbarMi);
        }

        var safeExitMi = new MenuItem
        {
            Header = "安全退出 DeskGrid",
            Foreground = DangerMenuBrush,
            FontWeight = FontWeights.SemiBold
        };
        safeExitMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            _onSafeExit();
        };
        menu.Items.Add(safeExitMi);
    }

    private void OnDockBackgroundRightClick(object sender, MouseButtonEventArgs e)
    {
        PowerMenuPopup.IsOpen = false;
        CloseActiveContextMenu();
        DismissActiveWindowPopup();
        PinnedPanel.SmoothResetScales();
        RunningPanel.SmoothResetScales();

        var menu = ThemePalette.CreateThemedContextMenu();
        menu.Placement = PlacementMode.MousePoint;

        var addPinnedMi = new MenuItem { Header = "添加固定应用..." };
        addPinnedMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            PromptAddPinnedApps();
        };
        menu.Items.Add(addPinnedMi);

        menu.Items.Add(SystemShellMenuHelper.CreateAddSystemIconMenuItem(
            IsSystemShellPathPinned,
            info =>
            {
                menu.IsOpen = false;
                PinSystemShellIcon(info);
            }));

        menu.Items.Add(new Separator());

        var newBoxMi = new MenuItem { Header = "新建桌面盒子..." };
        newBoxMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            _onCreateBox();
        };
        menu.Items.Add(newBoxMi);

        var settingsMi = new MenuItem { Header = "偏好设置..." };
        settingsMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            _onOpenSettings();
        };
        menu.Items.Add(settingsMi);

        AppendDockSystemMenuItems(menu);

        menu.PlacementTarget = DockPill;
        OpenActiveContextMenu(menu);
        e.Handled = true;
    }

    private void PromptAddPinnedApps()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择要固定到 Dock 栏的应用或快捷方式",
            Filter = "应用程序与快捷方式 (*.exe;*.lnk)|*.exe;*.lnk|所有文件 (*.*)|*.*",
            Multiselect = true,
            DereferenceLinks = false
        };

        try
        {
            if (dlg.ShowDialog() == true)
            {
                var pinnedAny = false;
                foreach (var file in dlg.FileNames)
                {
                    if (PinDroppedOrSelectedPath(file, displayName: null))
                        pinnedAny = true;
                }

                if (pinnedAny)
                    RefreshDock();
            }
        }
        finally
        {
            _onFileDialogClosed?.Invoke();
        }
    }

    private bool IsSystemShellPathPinned(string shellPath)
    {
        var targetKey = BoxManager.NormalizeTargetPathForComparison(shellPath);
        if (string.IsNullOrEmpty(targetKey))
            return false;

        return _appConfig.Dock.PinnedItems.Any(p =>
            string.Equals(
                BoxManager.NormalizeTargetPathForComparison(p.TargetPath),
                targetKey,
                StringComparison.OrdinalIgnoreCase));
    }

    private void PinSystemShellIcon(SystemShellIconInfo info)
    {
        if (_dockManager.PinItem(info.ShellPath, info.DisplayName, resolvedExecutablePath: null))
            RefreshDock();
    }

    private bool PinDroppedOrSelectedPath(string path, string? displayName)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (SystemShellCatalog.IsShellClsidPath(path))
            return _dockManager.PinItem(path, displayName, resolvedExecutablePath: null);

        var resolved = path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            ? _shellService.ResolveShortcutTarget(path)
            : null;
        return _dockManager.PinItem(path, displayName, resolved);
    }

    private void ShowSlotContextMenu(DockSlotItem slot, FrameworkElement target)
    {
        PowerMenuPopup.IsOpen = false;
        DismissActiveWindowPopup();
        PinnedPanel.SmoothResetScales();
        RunningPanel.SmoothResetScales();
        var menu = ThemePalette.CreateThemedContextMenu();

        var targetPath = !string.IsNullOrWhiteSpace(slot.TargetPath)
            ? slot.TargetPath
            : slot.RunningWindows
                  .Select(w => UwpAppIdentity.TryNormalizeAumid(w.AppUserModelId, out var aumid)
                      ? UwpAppIdentity.BuildAppsFolderPath(aumid)
                      : (!UwpAppIdentity.IsApplicationFrameHostPath(w.ExecutablePath) ? w.ExecutablePath : null))
                  .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            var openNewMi = new MenuItem { Header = slot.IsRunning ? "打开新实例" : "打开" };
            openNewMi.Click += (_, _) =>
            {
                try { _shellService.OpenPath(targetPath, slot.Arguments); } catch { }
            };
            menu.Items.Add(openNewMi);

            if (SystemShellCatalog.IsRecycleBinPath(targetPath))
            {
                menu.Items.Add(SystemShellMenuHelper.CreateEmptyRecycleBinMenuItem(
                    _shellService,
                    onDialogOpening: () => _isPowerConfirmDialogOpen = true,
                    onDialogClosed: () => _isPowerConfirmDialogOpen = false));
            }
        }

        if (slot.IsPinned)
        {
            var unpinMi = new MenuItem { Header = "从 Dock 取消固定" };
            unpinMi.Click += (_, _) => _dockManager.UnpinItem(slot.Id);
            menu.Items.Add(unpinMi);
        }
        else
        {
            var pinMi = new MenuItem
            {
                Header = "固定到 Dock",
                IsEnabled = !string.IsNullOrWhiteSpace(targetPath)
            };
            pinMi.Click += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(targetPath))
                {
                    var resolved = targetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                        ? _shellService.ResolveShortcutTarget(targetPath)
                        : targetPath;
                    if (_dockManager.PinItem(targetPath, slot.DisplayName, resolved))
                        RefreshDock();
                }
            };
            menu.Items.Add(pinMi);
        }

        if (slot.IsRunning)
        {
            menu.Items.Add(new Separator());
            var closeAllMi = new MenuItem
            {
                Header = slot.RunningCount > 1 ? $"关闭全部 {slot.RunningCount} 个窗口" : "关闭窗口"
            };
            closeAllMi.Click += (_, _) =>
            {
                foreach (var w in slot.RunningWindows)
                    _windowTracker.CloseWindow(w.Handle);
            };
            menu.Items.Add(closeAllMi);
        }

        ApplyContextMenuPlacementForEdge(menu, target);
        OpenActiveContextMenu(menu);
    }

    private void ApplyContextMenuPlacementForEdge(ContextMenu menu, UIElement target)
    {
        menu.PlacementTarget = target;
        switch (_appConfig.Dock.DockEdge)
        {
            case DockEdge.Top:
                menu.Placement = PlacementMode.Bottom;
                menu.HorizontalOffset = 0;
                menu.VerticalOffset = 8;
                break;

            case DockEdge.Left:
                menu.Placement = PlacementMode.Right;
                menu.HorizontalOffset = 8;
                menu.VerticalOffset = 0;
                break;

            case DockEdge.Right:
                menu.Placement = PlacementMode.Left;
                menu.HorizontalOffset = -8;
                menu.VerticalOffset = 0;
                break;

            case DockEdge.Bottom:
            default:
                menu.Placement = PlacementMode.Top;
                menu.HorizontalOffset = 0;
                menu.VerticalOffset = -8;
                break;
        }
    }

    private void OnClockMouseEnter(object sender, MouseEventArgs e)
    {
        DockClockButton.Background = (Brush)FindResource("DgHoverBrush");
    }

    private void OnClockMouseLeave(object sender, MouseEventArgs e)
    {
        if (!PowerMenuPopup.IsOpen)
            DockClockButton.Background = Brushes.Transparent;
    }

    private void UpdateGlobalMouseDismissSubscription()
    {
        if (_desktopHost is null)
            return;

        var needsSubscription = !_isClosed &&
            (PowerMenuPopup.IsOpen || _activePopup is not null || _activeContextMenu is { IsOpen: true });
        if (needsSubscription && !_globalMouseDismissSubscribed)
        {
            _desktopHost.GlobalMouseButtonDown += OnGlobalMouseButtonDown;
            _globalMouseDismissSubscribed = true;
        }
        else if (!needsSubscription && _globalMouseDismissSubscribed)
        {
            _desktopHost.GlobalMouseButtonDown -= OnGlobalMouseButtonDown;
            _globalMouseDismissSubscribed = false;
        }

        NotifyWheelHitStateChanged();
    }

    private void UnsubscribeGlobalMouseDismiss()
    {
        if (_desktopHost is not null && _globalMouseDismissSubscribed)
        {
            _desktopHost.GlobalMouseButtonDown -= OnGlobalMouseButtonDown;
            _globalMouseDismissSubscribed = false;
        }
    }

    private void OnDockWindowDeactivated()
    {
        if (_isClosed || _isPowerConfirmDialogOpen)
            return;

        if (PowerMenuPopup.IsOpen)
            ClosePowerMenuPopup(resetClockHighlight: true);
        if (_activeContextMenu is { IsOpen: true })
            CloseActiveContextMenu();
    }

    private void OnGlobalMouseButtonDown(object? sender, GlobalMouseButtonEventArgs e)
    {
        if (_isClosed)
        {
            UnsubscribeGlobalMouseDismiss();
            return;
        }

        if (PowerMenuPopup.IsOpen)
        {
            PhysicalRect? popupRect = TryGetPowerPopupPhysicalRect(out var pr) ? pr : null;
            PhysicalRect? clockRect = TryGetElementPhysicalBounds(DockClockButton, out var cr) ? cr : null;

            if (PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
                    isPopupOpen: PowerMenuPopup.IsOpen,
                    isSuppressedByModalDialog: _isPowerConfirmDialogOpen,
                    clickScreenX: e.ScreenX,
                    clickScreenY: e.ScreenY,
                    popupBoundsPx: popupRect,
                    triggerBoundsPx: clockRect))
            {
                ClosePowerMenuPopup(resetClockHighlight: true);
            }
        }

        if (_activePopup is { IsLoaded: true, IsVisible: true } activeWindowPopup)
        {
            PhysicalRect? listPopupRect = activeWindowPopup.TryGetCardPhysicalRect(out var lr) ? lr : null;
            PhysicalRect? anchorTileRect = _activePopupAnchorTile is not null &&
                TryGetElementPhysicalBounds(_activePopupAnchorTile, out var ar)
                ? ar
                : null;
            if (PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
                    isPopupOpen: true,
                    isSuppressedByModalDialog: false,
                    clickScreenX: e.ScreenX,
                    clickScreenY: e.ScreenY,
                    popupBoundsPx: listPopupRect,
                    triggerBoundsPx: anchorTileRect))
            {
                DismissActiveWindowPopup();
            }
        }

        if (_activeContextMenu is { IsOpen: true } activeContextMenu &&
            Environment.TickCount64 - _activeContextMenuOpenedAt >= 120 &&
            TryGetContextMenuPhysicalRect(activeContextMenu, out var menuRect) &&
            PopupDismissEvaluator.ShouldDismissOnGlobalMouseDown(
                isPopupOpen: true,
                isSuppressedByModalDialog: false,
                clickScreenX: e.ScreenX,
                clickScreenY: e.ScreenY,
                popupBoundsPx: menuRect))
        {
            CloseActiveContextMenu();
        }

        UpdateGlobalMouseDismissSubscription();
    }

    private bool TryGetPowerPopupPhysicalRect(out PhysicalRect rect)
    {
        if (TryGetElementPhysicalBounds(PowerMenuCardBorder, out rect))
            return true;

        if (PowerMenuPopup.Child is Visual popupVisual &&
            DisplayMonitorService.TryGetVisualHostPhysicalRect(popupVisual, out rect))
        {
            return true;
        }

        rect = default;
        return false;
    }

    private static bool TryGetElementPhysicalBounds(FrameworkElement element, out PhysicalRect rect)
    {
        rect = default;
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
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

    private void ClosePowerMenuPopup(bool resetClockHighlight = false)
    {
        if (PowerMenuPopup.IsOpen)
            PowerMenuPopup.IsOpen = false;

        if (resetClockHighlight || !DockClockButton.IsMouseOver)
            DockClockButton.Background = Brushes.Transparent;

        UpdateGlobalMouseDismissSubscription();
    }

    private void OnPowerPopupOpened(object? sender, EventArgs e)
    {
        _suppressNextClockToggleOpen = false;
        DockClockButton.Background = (Brush)FindResource("DgHoverBrush");
        UpdateGlobalMouseDismissSubscription();
    }

    private void OnPowerPopupClosed(object? sender, EventArgs e)
    {
        // Guard against WPF StaysOpen="False" closing on MouseLeftButtonDown over DockClockButton
        // right before MouseLeftButtonUp fires OnClockClicked (which would otherwise immediately reopen it).
        if (DockClockButton.IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed)
        {
            _suppressNextClockToggleOpen = true;
            _suppressClockToggleUntilTick = Environment.TickCount64 + 350;
        }

        if (!DockClockButton.IsMouseOver)
            DockClockButton.Background = Brushes.Transparent;

        UpdateGlobalMouseDismissSubscription();
    }

    private void OnPowerPopupPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && PowerMenuPopup.IsOpen)
        {
            ClosePowerMenuPopup(resetClockHighlight: true);
            e.Handled = true;
        }
    }

    private void OnClockClicked(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _onHideControlCenter?.Invoke();
        PinnedPanel.SmoothResetScales();
        RunningPanel.SmoothResetScales();
        DismissActiveWindowPopup();

        if (_suppressNextClockToggleOpen)
        {
            var withinWindow = Environment.TickCount64 <= _suppressClockToggleUntilTick;
            _suppressNextClockToggleOpen = false;
            if (withinWindow)
            {
                if (!DockClockButton.IsMouseOver)
                    DockClockButton.Background = Brushes.Transparent;
                return;
            }
        }

        if (PowerMenuPopup.IsOpen)
        {
            ClosePowerMenuPopup(resetClockHighlight: false);
            return;
        }

        PowerMenuPopup.IsOpen = true;
    }

    private void OnPowerLockClick(object sender, RoutedEventArgs e)
    {
        ClosePowerMenuPopup(resetClockHighlight: true);
        SystemPowerService.LockScreen();
    }

    private void OnPowerSleepClick(object sender, RoutedEventArgs e)
    {
        ClosePowerMenuPopup(resetClockHighlight: true);
        SystemPowerService.Sleep();
    }

    private void OnPowerRestartClick(object sender, RoutedEventArgs e)
    {
        ClosePowerMenuPopup(resetClockHighlight: true);

        _isPowerConfirmDialogOpen = true;
        MessageBoxResult confirm;
        try
        {
            confirm = MessageBox.Show(
                "确定要立即重启计算机吗？请先保存所有未保存的工作。",
                "DeskGrid - 重启确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
        }
        finally
        {
            _isPowerConfirmDialogOpen = false;
        }

        if (confirm == MessageBoxResult.Yes)
        {
            try
            {
                SystemPowerService.Restart();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"执行重启失败：{ex.Message}", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void OnPowerShutdownClick(object sender, RoutedEventArgs e)
    {
        ClosePowerMenuPopup(resetClockHighlight: true);

        _isPowerConfirmDialogOpen = true;
        MessageBoxResult confirm;
        try
        {
            confirm = MessageBox.Show(
                "确定要立即关闭计算机吗？请先保存所有未保存的工作。",
                "DeskGrid - 关机确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
        }
        finally
        {
            _isPowerConfirmDialogOpen = false;
        }

        if (confirm == MessageBoxResult.Yes)
        {
            try
            {
                SystemPowerService.Shutdown();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"执行关机失败：{ex.Message}", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void OnStartMenuClick(object sender, RoutedEventArgs e)
    {
        PowerMenuPopup.IsOpen = false;
        CloseActiveContextMenu();
        DismissActiveWindowPopup();
        _onHideControlCenter?.Invoke();
        PinnedPanel.SmoothResetScales();
        RunningPanel.SmoothResetScales();
        var targetMonitor = ResolveLiveTargetMonitor();
        if (_onToggleStartPanel is not null)
            _onToggleStartPanel(StartMenuButton, DockPill, targetMonitor);
        else if (_onOpenStartMenu is not null)
            _onOpenStartMenu(targetMonitor);
        else
            SystemShellActionService.OpenStartMenu(targetMonitor);
    }

    private DisplayMonitorInfo ResolveLiveTargetMonitor()
    {
        if (_targetMonitor.Handle != 0)
            return _targetMonitor;

        var liveHandle = DisplayMonitorService.GetWindowMonitorHandle(this);
        return liveHandle != 0
            ? _targetMonitor with { Handle = liveHandle }
            : _targetMonitor;
    }

    private void OnToggleNativeIcons(object sender, RoutedEventArgs e)
    {
        _onToggleNativeIcons();
        UpdateQuickToolStates();
    }

    private void OnControlCenterClick(object sender, RoutedEventArgs e)
    {
        PowerMenuPopup.IsOpen = false;
        CloseActiveContextMenu();
        DismissActiveWindowPopup();
        _onHideStartPanel?.Invoke();
        PinnedPanel.SmoothResetScales();
        RunningPanel.SmoothResetScales();
        _onToggleControlCenter?.Invoke(ControlCenterButton, DockPill, _targetMonitor);
    }

    private void OnSystemTrayClick(object sender, RoutedEventArgs e)
    {
        PowerMenuPopup.IsOpen = false;
        CloseActiveContextMenu();
        DismissActiveWindowPopup();
        _onHideControlCenter?.Invoke();
        _onHideStartPanel?.Invoke();
        PinnedPanel.SmoothResetScales();
        RunningPanel.SmoothResetScales();
        _onToggleSystemTray?.Invoke(SystemTrayButton, DockPill, _targetMonitor);
    }

    private void OnToggleBoxes(object sender, RoutedEventArgs e)
    {
        _onToggleBoxes();
        UpdateQuickToolStates();
    }

    private void OnNewBox(object sender, RoutedEventArgs e)
    {
        PowerMenuPopup.IsOpen = false;
        _onHideControlCenter?.Invoke();
        _onCreateBox();
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        PowerMenuPopup.IsOpen = false;
        _onHideControlCenter?.Invoke();
        CloseActiveContextMenu();
        PinnedPanel.SmoothResetScales();
        RunningPanel.SmoothResetScales();
        DismissActiveWindowPopup();

        var menu = ThemePalette.CreateThemedContextMenu();
        ApplyContextMenuPlacementForEdge(menu, SettingsButton);

        var settingsMi = new MenuItem { Header = "偏好设置..." };
        settingsMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            _onOpenSettings();
        };
        menu.Items.Add(settingsMi);

        var addPinnedMi = new MenuItem { Header = "添加固定应用..." };
        addPinnedMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            PromptAddPinnedApps();
        };
        menu.Items.Add(addPinnedMi);

        menu.Items.Add(SystemShellMenuHelper.CreateAddSystemIconMenuItem(
            IsSystemShellPathPinned,
            info =>
            {
                menu.IsOpen = false;
                PinSystemShellIcon(info);
            }));

        var newBoxMi = new MenuItem { Header = "新建桌面盒子..." };
        newBoxMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            _onCreateBox();
        };
        menu.Items.Add(newBoxMi);

        AppendDockSystemMenuItems(menu);

        OpenActiveContextMenu(menu);
    }

    private int FindPinnedTileIndex(string itemId)
    {
        for (var i = 0; i < PinnedPanel.Children.Count; i++)
        {
            if (PinnedPanel.Children[i] is Border b &&
                b.Tag is DockSlotItem slot &&
                string.Equals(slot.Id, itemId, StringComparison.Ordinal))
            {
                return i;
            }
        }
        return -1;
    }

    private bool TryComputePinnedReorder(DragEventArgs e, string itemId, out int oldIndex, out int newIndex, out HorizontalDropTarget dropTarget)
    {
        oldIndex = _dragSourcePinnedIndex >= 0 ? _dragSourcePinnedIndex : FindPinnedTileIndex(itemId);
        newIndex = oldIndex;
        dropTarget = default;

        if (oldIndex < 0 || PinnedPanel.Children.Count == 0)
            return false;

        var ptInPinned = e.GetPosition(PinnedPanel);
        var isVertical = PinnedPanel.IsVerticalLayout;
        // Restrict strictly to the center PinnedPanel zone; exclude QuickToolsPanel, RunningPanel, and Clock
        var inPinnedZone = isVertical
            ? (ptInPinned.Y >= -6.0 &&
               ptInPinned.Y <= PinnedPanel.ActualHeight + 6.0 &&
               ptInPinned.X >= -28.0 &&
               ptInPinned.X <= PinnedPanel.ActualWidth + 28.0)
            : (ptInPinned.X >= -6.0 &&
               ptInPinned.X <= PinnedPanel.ActualWidth + 6.0 &&
               ptInPinned.Y >= -28.0 &&
               ptInPinned.Y <= PinnedPanel.ActualHeight + 28.0);
        if (!inPinnedZone)
            return false;

        var bounds = PinnedPanel.GetLayoutSlotBounds();
        if (bounds.Count == 0)
            return false;

        var pointerAxis = isVertical ? ptInPinned.Y : ptInPinned.X;
        dropTarget = DragReorderCalculator.ComputeHorizontalDropTarget(pointerAxis, bounds);
        newIndex = DragReorderCalculator.ResolveTargetIndex(oldIndex, dropTarget.InsertionSlot, bounds.Count);
        return true;
    }

    private void ShowPinnedDropIndicator(double indicatorCoord)
    {
        if (PinnedPanel.IsVerticalLayout)
        {
            var indicatorWidth = Math.Max(20.0, Math.Min(PinnedPanel.ActualWidth - 6.0, _layoutMetrics.IconSize * 0.88));
            PinnedDropIndicator.Width = indicatorWidth;
            PinnedDropIndicator.Height = 7.0;
            PinnedDropIndicatorInner.Width = double.NaN;
            PinnedDropIndicatorInner.Height = 2.5;
            PinnedDropIndicatorInner.HorizontalAlignment = HorizontalAlignment.Stretch;
            PinnedDropIndicatorInner.VerticalAlignment = VerticalAlignment.Center;
            PinnedDropIndicatorInner.Margin = new Thickness(2, 0, 2, 0);

            var left = Math.Max(0.0, (PinnedPanel.ActualWidth - indicatorWidth) * 0.5);
            Canvas.SetLeft(PinnedDropIndicator, Math.Round(left));
            Canvas.SetTop(PinnedDropIndicator, Math.Round(indicatorCoord - PinnedDropIndicator.Height * 0.5));
        }
        else
        {
            var indicatorHeight = Math.Max(20.0, Math.Min(PinnedPanel.ActualHeight - 6.0, _layoutMetrics.IconSize * 0.88));
            PinnedDropIndicator.Width = 7.0;
            PinnedDropIndicator.Height = indicatorHeight;
            PinnedDropIndicatorInner.Width = 2.5;
            PinnedDropIndicatorInner.Height = double.NaN;
            PinnedDropIndicatorInner.HorizontalAlignment = HorizontalAlignment.Center;
            PinnedDropIndicatorInner.VerticalAlignment = VerticalAlignment.Stretch;
            PinnedDropIndicatorInner.Margin = new Thickness(0, 2, 0, 2);

            var top = Math.Max(0.0, (PinnedPanel.ActualHeight - indicatorHeight) * 0.5 - 2.0);
            Canvas.SetLeft(PinnedDropIndicator, Math.Round(indicatorCoord - PinnedDropIndicator.Width * 0.5));
            Canvas.SetTop(PinnedDropIndicator, Math.Round(top));
        }

        PinnedDropIndicator.Visibility = Visibility.Visible;
    }

    private void HidePinnedDropIndicator()
    {
        PinnedDropIndicator.Visibility = Visibility.Collapsed;
    }

    private void OnDockDragEnter(object sender, DragEventArgs e) => OnDockDragOver(sender, e);

    private void OnDockDragOver(object sender, DragEventArgs e)
    {
        var internalPayload = DragDropFormats.TryGetInternalPayload(e.Data);
        if (internalPayload?.Source == InternalDragSource.Dock)
        {
            DockGlassSurface.SetResourceReference(DockGlassSurface.BorderBrushProperty, "DgGlassBorderBrush");

            if (internalPayload.IsPinned &&
                TryComputePinnedReorder(e, internalPayload.ItemId, out var oldIndex, out var newIndex, out var dropTarget))
            {
                e.Effects = DragDropEffects.Move;
                if (newIndex != oldIndex)
                {
                    PinnedPanel.SetDragInsertionSlot(dropTarget.InsertionSlot);
                    ShowPinnedDropIndicator(dropTarget.IndicatorX);
                }
                else
                {
                    PinnedPanel.SetDragInsertionSlot(null);
                    HidePinnedDropIndicator();
                }
            }
            else
            {
                // Explicitly forbid dropping into Quick Tools (left), Running Windows, or Clock (right) zones
                PinnedPanel.SetDragInsertionSlot(null);
                HidePinnedDropIndicator();
                e.Effects = DragDropEffects.None;
            }

            e.Handled = true;
            return;
        }

        HidePinnedDropIndicator();
        if (DragDropFormats.CanAcceptDrop(e.Data, allowSystemShellItems: true))
        {
            e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Link)
                ? DragDropEffects.Link
                : (e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.Move);
            DockGlassSurface.BorderBrush = (Brush)FindResource("DgAccentBrush");
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnDockDragLeave(object sender, DragEventArgs e)
    {
        DockGlassSurface.SetResourceReference(DockGlassSurface.BorderBrushProperty, "DgGlassBorderBrush");
        HidePinnedDropIndicator();
        PinnedPanel.SetDragInsertionSlot(null);
    }

    private void OnDockDrop(object sender, DragEventArgs e)
    {
        DockGlassSurface.SetResourceReference(DockGlassSurface.BorderBrushProperty, "DgGlassBorderBrush");
        HidePinnedDropIndicator();

        var internalPayload = DragDropFormats.TryGetInternalPayload(e.Data);
        if (internalPayload?.Source == InternalDragSource.Dock)
        {
            if (internalPayload.IsPinned &&
                TryComputePinnedReorder(e, internalPayload.ItemId, out var oldIndex, out var newIndex, out _) &&
                newIndex != oldIndex)
            {
                _reorderCommittedDuringDrag = true;
                _pendingRefreshAfterDrag = true;
                _dockManager.ReorderPinnedItem(oldIndex, newIndex);
            }
            else
            {
                PinnedPanel.SetDragInsertionSlot(null);
            }

            e.Handled = true;
            return;
        }

        var entries = DragDropFormats.GetDroppedEntries(e.Data);
        foreach (var entry in entries)
        {
            PinDroppedOrSelectedPath(entry.TargetPath, entry.DisplayName);
        }

        RefreshDock();
        e.Handled = true;
    }
}
