using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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

    private readonly IControlCenterHostBridge _bridge;
    private readonly ControlCenterViewModel _viewModel;
    private readonly DispatcherTimer _brightnessThrottleTimer;
    private int? _throttledBrightnessTarget;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private nint _registeredHwnd;
    private bool _isClosingPermanently;

    private FrameworkElement? _anchorButton;
    private FrameworkElement? _anchorDockPill;
    private DisplayMonitorInfo? _anchorMonitor;
    private DockEdge _anchorDockEdge = DockEdge.Bottom;

    public ControlCenterWindow(
        IControlCenterHostBridge bridge,
        SystemAudioService audioService,
        SystemBrightnessService brightnessService,
        SystemBluetoothService bluetoothService,
        SystemNetworkService? networkService = null)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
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

        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ControlCenterViewModel.IsMuted) or nameof(ControlCenterViewModel.IsAudioAvailable))
                UpdateVolumeFillBrush();
        };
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

        // Ensure layout is measured before initial placement
        if (!IsVisible)
        {
            Opacity = 0.0;
            Show();
        }

        ApplyDwmAcrylicChrome();
        UpdateLayout();
        PositionAnchoredAboveDock();
        Opacity = 1.0;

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
        if (IsVisible)
            Hide();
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
        _isClosingPermanently = true;
        FlushThrottledBrightness();
        _brightnessThrottleTimer.Stop();
        try { Close(); } catch { }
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

        FlushThrottledBrightness();
        _lastDeactivatedUtc = DateTime.UtcNow;
        if (IsVisible)
            Hide();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isClosingPermanently && IsVisible && _anchorButton is not null)
            PositionAnchoredAboveDock();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        FlushThrottledBrightness();
        _brightnessThrottleTimer.Stop();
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
            popupHeightDip = 320.0;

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
        if (dark)
        {
            Resources["CcOuterTintBrush"] = CreateFrozenBrush(Color.FromArgb(0x1A, 0x14, 0x18, 0x22));
            Resources["CcOuterBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
            Resources["CcCardBrush"] = CreateFrozenBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            Resources["CcCardHoverBrush"] = CreateFrozenBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            Resources["CcCardBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            Resources["CcCardActiveBrush"] = CreateFrozenBrush(Color.FromArgb(0x59, 0x0A, 0x84, 0xFF));
            Resources["CcCardActiveHoverBrush"] = CreateFrozenBrush(Color.FromArgb(0x73, 0x0A, 0x84, 0xFF));
            Resources["CcCardActiveBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x88, 0x6C, 0xD4, 0xFF));
            Resources["CcBadgeBgBrush"] = CreateFrozenBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
            Resources["CcPrimaryTextBrush"] = CreateFrozenBrush(Color.FromRgb(0xFA, 0xFC, 0xFF));
            Resources["CcSecondaryTextBrush"] = CreateFrozenBrush(Color.FromArgb(0xB8, 0xE6, 0xEC, 0xF5));
            Resources["CcActiveTextBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["CcSliderTrackBrush"] = CreateFrozenBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
            Resources["CcSliderBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
            Resources["CcSliderFillBrush"] = CreatePillGradient(
                Color.FromArgb(0x8F, 0x0A, 0x84, 0xFF),
                Color.FromArgb(0xB8, 0x45, 0xAC, 0xFF));
            Resources["CcSliderMutedFillBrush"] = CreateFrozenBrush(Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF));
            Resources["CcSwitchOffTrackBrush"] = CreateFrozenBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
            Resources["CcSwitchOnTrackBrush"] = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
        }
        else
        {
            Resources["CcOuterTintBrush"] = CreateFrozenBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
            Resources["CcOuterBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
            Resources["CcCardBrush"] = CreateFrozenBrush(Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF));
            Resources["CcCardHoverBrush"] = CreateFrozenBrush(Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF));
            Resources["CcCardBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x24, 0x0F, 0x17, 0x2A));
            Resources["CcCardActiveBrush"] = CreateFrozenBrush(Color.FromArgb(0xCC, 0x0A, 0x84, 0xFF));
            Resources["CcCardActiveHoverBrush"] = CreateFrozenBrush(Color.FromArgb(0xE0, 0x0A, 0x84, 0xFF));
            Resources["CcCardActiveBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x99, 0x0A, 0x84, 0xFF));
            Resources["CcBadgeBgBrush"] = CreateFrozenBrush(Color.FromArgb(0x18, 0x0F, 0x17, 0x2A));
            Resources["CcPrimaryTextBrush"] = CreateFrozenBrush(Color.FromRgb(0x11, 0x18, 0x27));
            Resources["CcSecondaryTextBrush"] = CreateFrozenBrush(Color.FromRgb(0x4B, 0x55, 0x63));
            Resources["CcActiveTextBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["CcSliderTrackBrush"] = CreateFrozenBrush(Color.FromArgb(0x1E, 0x0F, 0x17, 0x2A));
            Resources["CcSliderBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x24, 0x0F, 0x17, 0x2A));
            Resources["CcSliderFillBrush"] = CreatePillGradient(
                Color.FromArgb(0x58, 0x0A, 0x84, 0xFF),
                Color.FromArgb(0x78, 0x3B, 0x9B, 0xFF));
            Resources["CcSliderMutedFillBrush"] = CreateFrozenBrush(Color.FromArgb(0x26, 0x0F, 0x17, 0x2A));
            Resources["CcSwitchOffTrackBrush"] = CreateFrozenBrush(Color.FromArgb(0x2C, 0x0F, 0x17, 0x2A));
            Resources["CcSwitchOnTrackBrush"] = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
        }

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
