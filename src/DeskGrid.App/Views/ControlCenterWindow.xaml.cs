using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using DeskGrid.App.ViewModels;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Views;

/// <summary>
/// DeskGrid Acrylic Bento Control Center floating panel.
/// Enforces:
/// - Win11 native DWM Acrylic (DWMSBT_TRANSIENTWINDOW = 3) + rounded corners (DWMWCP_ROUND = 2)
/// - 250ms Window.Deactivated debounce interlock via _lastDeactivatedUtc
/// - High-DPI physical-to-DIP coordinate conversion via PresentationSource.CompositionTarget.TransformFromDevice
/// </summary>
public partial class ControlCenterWindow : Window
{
    private const int BrightnessThrottleIntervalMs = 100;

    private sealed class ThemeBrushSet
    {
        public required Brush OuterTint { get; init; }
        public required Brush OuterBorder { get; init; }
        public required Brush Card { get; init; }
        public required Brush CardHover { get; init; }
        public required Brush CardBorder { get; init; }
        public required Brush CardActive { get; init; }
        public required Brush CardActiveHover { get; init; }
        public required Brush CardActiveBorder { get; init; }
        public required Brush BadgeBg { get; init; }
        public required Brush PrimaryText { get; init; }
        public required Brush SecondaryText { get; init; }
        public required Brush ActiveText { get; init; }
        public required Brush SliderTrack { get; init; }
        public required Brush SliderBorder { get; init; }
        public required Brush SliderFill { get; init; }
        public required Brush SliderMutedFill { get; init; }
        public required Brush SwitchOffTrack { get; init; }
        public required Brush SwitchOnTrack { get; init; }
    }

    private static readonly ThemeBrushSet DarkBrushSet = new()
    {
        OuterTint = CreateFrozenBrush(Color.FromArgb(0x1A, 0x14, 0x18, 0x22)),
        OuterBorder = CreateFrozenBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
        Card = CreateFrozenBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
        CardHover = CreateFrozenBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
        CardBorder = CreateFrozenBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
        CardActive = CreateFrozenBrush(Color.FromArgb(0x59, 0x0A, 0x84, 0xFF)),
        CardActiveHover = CreateFrozenBrush(Color.FromArgb(0x73, 0x0A, 0x84, 0xFF)),
        CardActiveBorder = CreateFrozenBrush(Color.FromArgb(0x88, 0x6C, 0xD4, 0xFF)),
        BadgeBg = CreateFrozenBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
        PrimaryText = CreateFrozenBrush(Color.FromRgb(0xFA, 0xFC, 0xFF)),
        SecondaryText = CreateFrozenBrush(Color.FromArgb(0xB8, 0xE6, 0xEC, 0xF5)),
        ActiveText = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
        SliderTrack = CreateFrozenBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)),
        SliderBorder = CreateFrozenBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF)),
        SliderFill = CreatePillGradient(
            Color.FromArgb(0x8F, 0x0A, 0x84, 0xFF),
            Color.FromArgb(0xB8, 0x45, 0xAC, 0xFF)),
        SliderMutedFill = CreateFrozenBrush(Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF)),
        SwitchOffTrack = CreateFrozenBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
        SwitchOnTrack = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF))
    };

    private static readonly ThemeBrushSet LightBrushSet = new()
    {
        OuterTint = CreateFrozenBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
        OuterBorder = CreateFrozenBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
        Card = CreateFrozenBrush(Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF)),
        CardHover = CreateFrozenBrush(Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF)),
        CardBorder = CreateFrozenBrush(Color.FromArgb(0x24, 0x0F, 0x17, 0x2A)),
        CardActive = CreateFrozenBrush(Color.FromArgb(0xCC, 0x0A, 0x84, 0xFF)),
        CardActiveHover = CreateFrozenBrush(Color.FromArgb(0xE0, 0x0A, 0x84, 0xFF)),
        CardActiveBorder = CreateFrozenBrush(Color.FromArgb(0x99, 0x0A, 0x84, 0xFF)),
        BadgeBg = CreateFrozenBrush(Color.FromArgb(0x18, 0x0F, 0x17, 0x2A)),
        PrimaryText = CreateFrozenBrush(Color.FromRgb(0x11, 0x18, 0x27)),
        SecondaryText = CreateFrozenBrush(Color.FromRgb(0x4B, 0x55, 0x63)),
        ActiveText = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)),
        SliderTrack = CreateFrozenBrush(Color.FromArgb(0x1E, 0x0F, 0x17, 0x2A)),
        SliderBorder = CreateFrozenBrush(Color.FromArgb(0x24, 0x0F, 0x17, 0x2A)),
        SliderFill = CreatePillGradient(
            Color.FromArgb(0x58, 0x0A, 0x84, 0xFF),
            Color.FromArgb(0x78, 0x3B, 0x9B, 0xFF)),
        SliderMutedFill = CreateFrozenBrush(Color.FromArgb(0x26, 0x0F, 0x17, 0x2A)),
        SwitchOffTrack = CreateFrozenBrush(Color.FromArgb(0x2C, 0x0F, 0x17, 0x2A)),
        SwitchOnTrack = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF))
    };

    private readonly IControlCenterHostBridge _bridge;
    private readonly ControlCenterViewModel _viewModel;
    private readonly DispatcherTimer _brightnessThrottleTimer;
    private readonly Action<DateTime>? _onDeactivatedUtc;
    private readonly Action? _onDismissed;
    private int? _throttledBrightnessTarget;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private nint _registeredHwnd;
    private bool _isClosingPermanently;
    private bool _releaseScheduled;
    private bool? _lastAppliedDarkTheme;

    public bool IsPermanentlyClosed => _isClosingPermanently;

    private FrameworkElement? _anchorButton;
    private FrameworkElement? _anchorDockPill;
    private DisplayMonitorInfo? _anchorMonitor;
    private DockEdge _anchorDockEdge = DockEdge.Bottom;

    public ControlCenterWindow(
        IControlCenterHostBridge bridge,
        SystemAudioService audioService,
        SystemBrightnessService brightnessService,
        SystemBluetoothService bluetoothService,
        SystemNetworkService? networkService = null,
        Action<DateTime>? onDeactivatedUtc = null,
        Action? onDismissed = null)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _onDeactivatedUtc = onDeactivatedUtc;
        _onDismissed = onDismissed;
        _viewModel = new ControlCenterViewModel(bridge, audioService, brightnessService, bluetoothService, networkService);
        DataContext = _viewModel;

        _brightnessThrottleTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(BrightnessThrottleIntervalMs)
        };
        _brightnessThrottleTimer.Tick += OnBrightnessThrottleTimerTick;

        InitializeComponent();
        ApplyThemeResources();

        SourceInitialized += OnSourceInitialized;
        Deactivated += OnWindowDeactivated;
        SizeChanged += OnWindowSizeChanged;
        Closed += OnWindowClosed;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ControlCenterViewModel.IsMuted) or nameof(ControlCenterViewModel.IsAudioAvailable))
            UpdateVolumeFillBrush();
    }

    public bool IsOpenOnDock(Window dockWindow) =>
        IsVisible &&
        _anchorButton is not null &&
        ReferenceEquals(Window.GetWindow(_anchorButton), dockWindow);

    /// <summary>
    /// Toggles visibility with strict 250ms Window.Deactivated debounce interlock so clicking
    /// the Dock Control Center icon while open never causes a close-then-reopen flicker.
    /// </summary>
    public void ToggleAnchored(
        FrameworkElement anchorButton,
        FrameworkElement anchorDockPill,
        DisplayMonitorInfo monitor,
        DockEdge dockEdge)
    {
        if (_isClosingPermanently)
            return;

        var action = ControlCenterToggleGuard.DecideToggle(
            isCurrentlyVisible: IsVisible,
            lastDeactivatedUtc: _lastDeactivatedUtc,
            nowUtc: DateTime.UtcNow,
            debounceMs: ControlCenterToggleGuard.DefaultDeactivateDebounceMs);

        if (action == ControlCenterToggleAction.Close)
        {
            HidePanel();
            return;
        }

        if (action == ControlCenterToggleAction.IgnoreDebounced)
            return;

        OpenAnchored(anchorButton, anchorDockPill, monitor, dockEdge);
    }

    public void OpenAnchored(
        FrameworkElement anchorButton,
        FrameworkElement anchorDockPill,
        DisplayMonitorInfo monitor,
        DockEdge dockEdge)
    {
        if (_isClosingPermanently)
            return;

        _anchorButton = anchorButton;
        _anchorDockPill = anchorDockPill;
        _anchorMonitor = monitor;
        _anchorDockEdge = dockEdge;

        ApplyThemeResources();
        _viewModel.RefreshInstantStates();
        UpdateVolumeFillBrush();

        // Place off-screen before Show() so layout is measured without flashing and without setting
        // Window.Opacity < 1 (which forces WS_EX_LAYERED on AllowsTransparency="False" and breaks Win11 Acrylic).
        if (!IsVisible)
        {
            Left = -32000;
            Top = -32000;
            Show();
        }

        ApplyDwmAcrylicChrome();
        UpdateLayout();
        PositionAnchoredAboveDock();

        Activate();
        Focus();

        // Query monitor brightness, Bluetooth radio, and network connectivity asynchronously so native calls never stall the UI thread
        _ = RefreshBrightnessAndRepositionAsync(monitor);
        _ = _viewModel.RefreshBluetoothAsync();
        _ = _viewModel.RefreshNetworkAsync();
    }

    public void HidePanel()
    {
        FlushThrottledBrightness();
        var wasVisible = IsVisible;
        if (wasVisible)
            Hide();
        ClearAnchorReferences();
        if (wasVisible)
            _onDismissed?.Invoke();
        ScheduleSurfaceRelease();
    }

    private void ScheduleSurfaceRelease()
    {
        if (_isClosingPermanently || _releaseScheduled)
            return;

        _releaseScheduled = true;
        // Release the native HWND + DWM Acrylic backdrop + WPF MilCore composition surface
        // once the current input/deactivation frame unwinds, so hidden popups hold 0 off-screen GPU/RAM surfaces.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _releaseScheduled = false;
            if (!_isClosingPermanently && !IsVisible)
                ClosePermanently();
        });
    }

    private void ClearAnchorReferences()
    {
        // Release visual tree references into DockWindow so rebuilt/closed DockWindows can be GC'd immediately.
        _anchorButton = null;
        _anchorDockPill = null;
        _anchorMonitor = null;
    }

    public void SyncLiveState()
    {
        if (_isClosingPermanently)
            return;

        ApplyThemeResources();
        if (IsVisible)
        {
            _viewModel.SyncHostFlags();
            ApplyDwmAcrylicChrome();
            _ = _viewModel.RefreshNetworkAsync();
        }
    }

    public void ClosePermanently()
    {
        if (_isClosingPermanently)
            return;
        _isClosingPermanently = true;
        FlushThrottledBrightness();
        _brightnessThrottleTimer.Stop();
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

    private async Task RefreshBrightnessAndRepositionAsync(DisplayMonitorInfo monitor)
    {
        await _viewModel.RefreshBrightnessAsync(monitor);
        if (_isClosingPermanently || !IsVisible)
            return;

        await Dispatcher.InvokeAsync(() =>
        {
            if (!_isClosingPermanently && IsVisible)
            {
                UpdateLayout();
                PositionAnchoredAboveDock();
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ApplyDwmAcrylicChrome();

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0 && _registeredHwnd == 0)
        {
            _registeredHwnd = hwnd;
            _bridge.RegisterExcludedHwnd(hwnd);
        }
    }

    private void ApplyDwmAcrylicChrome()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
            return;

        if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: not null } source)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

        DwmBackdropService.ApplyAcrylicPopupChrome(hwnd, _bridge.IsDarkTheme);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_isClosingPermanently)
            return;

        var nowUtc = DateTime.UtcNow;
        _lastDeactivatedUtc = nowUtc;
        _onDeactivatedUtc?.Invoke(nowUtc);
        HidePanel();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isClosingPermanently && IsVisible && _anchorButton is not null)
            PositionAnchoredAboveDock();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosingPermanently = true;
        FlushThrottledBrightness();
        _brightnessThrottleTimer.Stop();
        _brightnessThrottleTimer.Tick -= OnBrightnessThrottleTimerTick;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        DataContext = null;
        DetachWindowChrome();
        SourceInitialized -= OnSourceInitialized;
        Deactivated -= OnWindowDeactivated;
        SizeChanged -= OnWindowSizeChanged;
        Closed -= OnWindowClosed;
        ClearAnchorReferences();
        if (_registeredHwnd != 0)
        {
            _bridge.UnregisterExcludedHwnd(_registeredHwnd);
            _registeredHwnd = 0;
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (!_isClosingPermanently && IsVisible)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, PositionAnchoredAboveDock);
        }
    }

    /// <summary>
    /// Converts physical screen pixel coordinates (PointToScreen & monitor WorkingAreaPx)
    /// into WPF logical DIP coordinates via PresentationSource.CompositionTarget.TransformFromDevice,
    /// guaranteeing exact alignment at 100%, 125%, 150%, 175%, and 200% DPI scaling.
    /// </summary>
    private void PositionAnchoredAboveDock()
    {
        if (_anchorButton is null || _anchorDockPill is null || _anchorMonitor is null)
            return;

        if (!_anchorButton.IsVisible || _anchorButton.ActualWidth <= 0 || _anchorButton.ActualHeight <= 0)
            return;

        var source = PresentationSource.FromVisual(this) ?? PresentationSource.FromVisual(_anchorButton);
        var transformFromDevice = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;

        var monitor = _anchorMonitor;
        if (monitor.Handle != 0 && DisplayMonitorService.TryGetMonitorInfoByHandle(monitor.Handle, out var refreshed))
        {
            monitor = refreshed;
            _anchorMonitor = refreshed;
        }

        Point btnTopLeftPx;
        Point btnBottomRightPx;
        Point pillTopLeftPx;
        Point pillBottomRightPx;
        try
        {
            btnTopLeftPx = _anchorButton.PointToScreen(new Point(0, 0));
            btnBottomRightPx = _anchorButton.PointToScreen(new Point(_anchorButton.ActualWidth, _anchorButton.ActualHeight));

            if (_anchorDockPill.IsVisible && _anchorDockPill.ActualWidth > 0 && _anchorDockPill.ActualHeight > 0)
            {
                pillTopLeftPx = _anchorDockPill.PointToScreen(new Point(0, 0));
                pillBottomRightPx = _anchorDockPill.PointToScreen(new Point(_anchorDockPill.ActualWidth, _anchorDockPill.ActualHeight));
            }
            else
            {
                pillTopLeftPx = btnTopLeftPx;
                pillBottomRightPx = btnBottomRightPx;
            }
        }
        catch
        {
            return;
        }

        var workPx = monitor.WorkingAreaPx.Width > 0 && monitor.WorkingAreaPx.Height > 0
            ? monitor.WorkingAreaPx
            : monitor.BoundsPx;

        var workTopLeftDip = transformFromDevice.Transform(new Point(workPx.Left, workPx.Top));
        var workBottomRightDip = transformFromDevice.Transform(new Point(workPx.Right, workPx.Bottom));
        var btnTopLeftDip = transformFromDevice.Transform(btnTopLeftPx);
        var btnBottomRightDip = transformFromDevice.Transform(btnBottomRightPx);
        var pillTopLeftDip = transformFromDevice.Transform(pillTopLeftPx);
        var pillBottomRightDip = transformFromDevice.Transform(pillBottomRightPx);

        var workDip = new DipRect(
            Math.Min(workTopLeftDip.X, workBottomRightDip.X),
            Math.Min(workTopLeftDip.Y, workBottomRightDip.Y),
            Math.Max(workTopLeftDip.X, workBottomRightDip.X),
            Math.Max(workTopLeftDip.Y, workBottomRightDip.Y));

        var pillDip = new DipRect(
            Math.Min(pillTopLeftDip.X, pillBottomRightDip.X),
            Math.Min(pillTopLeftDip.Y, pillBottomRightDip.Y),
            Math.Max(pillTopLeftDip.X, pillBottomRightDip.X),
            Math.Max(pillTopLeftDip.Y, pillBottomRightDip.Y));

        var buttonDip = new DipRect(
            Math.Min(btnTopLeftDip.X, btnBottomRightDip.X),
            Math.Min(btnTopLeftDip.Y, btnBottomRightDip.Y),
            Math.Max(btnTopLeftDip.X, btnBottomRightDip.X),
            Math.Max(btnTopLeftDip.Y, btnBottomRightDip.Y));

        var popupWidthDip = ActualWidth > 0 ? ActualWidth : Width;
        var popupHeightDip = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;
        if (!double.IsFinite(popupHeightDip) || popupHeightDip <= 0)
            popupHeightDip = 376.0;

        var (dipLeft, dipTop) = ControlCenterToggleGuard.ComputeAnchoredDipPosition(
            workDip,
            pillDip,
            buttonDip,
            _anchorDockEdge,
            popupWidthDip,
            popupHeightDip,
            marginDip: 8.0,
            gapDip: 10.0);

        Left = dipLeft;
        Top = dipTop;
    }

    private void ApplyThemeResources()
    {
        var dark = _bridge.IsDarkTheme;
        if (_lastAppliedDarkTheme == dark)
        {
            UpdateVolumeFillBrush();
            return;
        }

        _lastAppliedDarkTheme = dark;
        var palette = dark ? DarkBrushSet : LightBrushSet;

        Resources["CcOuterTintBrush"] = palette.OuterTint;
        Resources["CcOuterBorderBrush"] = palette.OuterBorder;
        Resources["CcCardBrush"] = palette.Card;
        Resources["CcCardHoverBrush"] = palette.CardHover;
        Resources["CcCardBorderBrush"] = palette.CardBorder;
        Resources["CcCardActiveBrush"] = palette.CardActive;
        Resources["CcCardActiveHoverBrush"] = palette.CardActiveHover;
        Resources["CcCardActiveBorderBrush"] = palette.CardActiveBorder;
        Resources["CcBadgeBgBrush"] = palette.BadgeBg;
        Resources["CcPrimaryTextBrush"] = palette.PrimaryText;
        Resources["CcSecondaryTextBrush"] = palette.SecondaryText;
        Resources["CcActiveTextBrush"] = palette.ActiveText;
        Resources["CcSliderTrackBrush"] = palette.SliderTrack;
        Resources["CcSliderBorderBrush"] = palette.SliderBorder;
        Resources["CcSliderFillBrush"] = palette.SliderFill;
        Resources["CcSliderMutedFillBrush"] = palette.SliderMutedFill;
        Resources["CcSwitchOffTrackBrush"] = palette.SwitchOffTrack;
        Resources["CcSwitchOnTrackBrush"] = palette.SwitchOnTrack;

        UpdateVolumeFillBrush();
    }

    private void UpdateVolumeFillBrush()
    {
        if (VolumeSlider is null)
            return;

        var key = (!_viewModel.IsAudioAvailable || _viewModel.IsMuted)
            ? "CcSliderMutedFillBrush"
            : "CcSliderFillBrush";

        if (Resources[key] is Brush brush)
            VolumeSlider.FillBrush = brush;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HidePanel();
            e.Handled = true;
        }
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        HidePanel();
        _viewModel.OpenSettings();
    }

    private void OnFocusModeClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ToggleFocusMode();
    }

    private void OnToggleDockClockClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ToggleDockClock();
    }

    private void OnNetworkClick(object sender, RoutedEventArgs e)
    {
        HidePanel();
        _viewModel.OpenNetworkFlyout();
    }

    private async void OnBluetoothClick(object sender, RoutedEventArgs e)
    {
        if (await _viewModel.TryToggleBluetoothAsync())
            return;

        HidePanel();
        _viewModel.OpenBluetoothSettings();
    }

    private void OnBluetoothRightClick(object sender, MouseButtonEventArgs e)
    {
        HidePanel();
        _viewModel.OpenBluetoothSettings();
        e.Handled = true;
    }

    private void OnVolumeMixerClick(object sender, RoutedEventArgs e)
    {
        HidePanel();
        _viewModel.OpenVolumeMixer();
        e.Handled = true;
    }

    private void OnTaskbarCardClicked(object sender, MouseButtonEventArgs e)
    {
        if (TaskbarToggleSwitch.IsMouseOver)
            return;

        _viewModel.ToggleTaskbar();
        e.Handled = true;
    }

    private void OnTaskbarSwitchClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ToggleTaskbar();
        e.Handled = true;
    }

    private void OnSmartAutoHideCardClicked(object sender, MouseButtonEventArgs e)
    {
        if (SmartAutoHideToggleSwitch.IsMouseOver)
            return;

        _viewModel.ToggleSmartAutoHide();
        e.Handled = true;
    }

    private void OnSmartAutoHideSwitchClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ToggleSmartAutoHide();
        e.Handled = true;
    }

    private void OnBrightnessUserValueChanged(object? sender, double newValue)
    {
        var target = Math.Clamp((int)Math.Round(newValue), 0, 100);
        _viewModel.PreviewUserBrightness(target);
        _throttledBrightnessTarget = target;

        if (!_brightnessThrottleTimer.IsEnabled)
            _brightnessThrottleTimer.Start();
    }

    private void OnBrightnessThrottleTimerTick(object? sender, EventArgs e)
    {
        _brightnessThrottleTimer.Stop();
        FlushThrottledBrightness();
    }

    private void FlushThrottledBrightness()
    {
        _brightnessThrottleTimer.Stop();
        if (!_throttledBrightnessTarget.HasValue)
            return;

        var target = _throttledBrightnessTarget.Value;
        _throttledBrightnessTarget = null;
        _viewModel.ApplyUserBrightness(target);
    }

    private void OnVolumeUserValueChanged(object? sender, double newValue)
    {
        _viewModel.ApplyUserVolume((int)Math.Round(newValue));
    }

    private void OnMuteButtonClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ToggleMute();
        e.Handled = true;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreatePillGradient(Color start, Color end)
    {
        var brush = new LinearGradientBrush(start, end, new Point(0, 0.5), new Point(1, 0.5));
        brush.Freeze();
        return brush;
    }
}
