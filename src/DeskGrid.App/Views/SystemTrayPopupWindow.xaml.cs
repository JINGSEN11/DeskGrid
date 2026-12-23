using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using DeskGrid.App.Helpers;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Views;

/// <summary>
/// DeskGrid Acrylic custom system tray popup window replacing the default native overflow flyout.
/// Enforces:
/// - Zero-wake UIA enumeration + bounded LRU icon decoding
/// - Multi-monitor & cross-DPI exact anchoring centered above the clicked Dock tray button
/// - Zero-shadow Win11 DWM Acrylic chrome + double-ring glass border
/// - Strict 20MB idle memory budget via immediate Hide() + deferred background ClosePermanently()
/// </summary>
public partial class SystemTrayPopupWindow : Window
{
    private const int DoubleClickDisambiguationMs = 180;
    private const string DefaultNeutralTrayGlyph = "\uE737";

    private sealed class ThemeBrushSet
    {
        public required Brush OuterTint { get; init; }
        public required Brush OuterBorder { get; init; }
        public required Brush InnerRing { get; init; }
        public required Brush Tile { get; init; }
        public required Brush TileHover { get; init; }
        public required Brush TileBorder { get; init; }
        public required Brush TileHoverBorder { get; init; }
        public required Brush BadgeBg { get; init; }
        public required Brush HintBg { get; init; }
        public required Brush HintBorder { get; init; }
        public required Brush PrimaryText { get; init; }
        public required Brush SecondaryText { get; init; }
        public required Brush DangerText { get; init; }
    }

    private sealed class TrayTileDisplayItem
    {
        public required TrayIconEntry Entry { get; init; }
        public required string FullTooltip { get; init; }
        public BitmapSource? Icon => Entry.Icon;
        public string FallbackGlyph => !string.IsNullOrWhiteSpace(Entry.BuiltInGlyph)
            ? Entry.BuiltInGlyph!
            : DefaultNeutralTrayGlyph;
        public Visibility BitmapVisibility => Entry.Icon is not null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility GlyphVisibility => Entry.Icon is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static readonly ThemeBrushSet DarkBrushSet = new()
    {
        OuterTint = CreateFrozenBrush(Color.FromArgb(0x1C, 0x14, 0x18, 0x22)),
        OuterBorder = CreateFrozenBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
        InnerRing = CreateFrozenBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
        Tile = CreateFrozenBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
        TileHover = CreateFrozenBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)),
        TileBorder = CreateFrozenBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
        TileHoverBorder = CreateFrozenBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF)),
        BadgeBg = CreateFrozenBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
        HintBg = CreateFrozenBrush(Color.FromArgb(0x1E, 0x0A, 0x84, 0xFF)),
        HintBorder = CreateFrozenBrush(Color.FromArgb(0x48, 0x6C, 0xD4, 0xFF)),
        PrimaryText = CreateFrozenBrush(Color.FromRgb(0xFA, 0xFC, 0xFF)),
        SecondaryText = CreateFrozenBrush(Color.FromArgb(0xB8, 0xE6, 0xEC, 0xF5)),
        DangerText = CreateFrozenBrush(Color.FromRgb(0xFF, 0x8A, 0x8A))
    };

    private static readonly ThemeBrushSet LightBrushSet = new()
    {
        OuterTint = CreateFrozenBrush(Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF)),
        OuterBorder = CreateFrozenBrush(Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF)),
        InnerRing = CreateFrozenBrush(Color.FromArgb(0x20, 0x0F, 0x17, 0x2A)),
        Tile = CreateFrozenBrush(Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF)),
        TileHover = CreateFrozenBrush(Color.FromArgb(0x82, 0xFF, 0xFF, 0xFF)),
        TileBorder = CreateFrozenBrush(Color.FromArgb(0x22, 0x0F, 0x17, 0x2A)),
        TileHoverBorder = CreateFrozenBrush(Color.FromArgb(0x40, 0x0F, 0x17, 0x2A)),
        BadgeBg = CreateFrozenBrush(Color.FromArgb(0x18, 0x0F, 0x17, 0x2A)),
        HintBg = CreateFrozenBrush(Color.FromArgb(0x1A, 0x0A, 0x84, 0xFF)),
        HintBorder = CreateFrozenBrush(Color.FromArgb(0x44, 0x0A, 0x84, 0xFF)),
        PrimaryText = CreateFrozenBrush(Color.FromRgb(0x11, 0x18, 0x27)),
        SecondaryText = CreateFrozenBrush(Color.FromRgb(0x4B, 0x55, 0x63)),
        DangerText = CreateFrozenBrush(Color.FromRgb(0xC8, 0x32, 0x32))
    };

    private readonly CustomSystemTrayService _trayService;
    private readonly Func<bool> _isDarkTheme;
    private readonly Action<nint> _registerExcludedHwnd;
    private readonly Action<nint> _unregisterExcludedHwnd;
    private readonly Action<DateTime>? _onDeactivatedUtc;
    private readonly Action? _onDismissed;
    private readonly Action<FrameworkElement?, DisplayMonitorInfo?>? _onOpenNativeTray;
    private readonly Action<int, int>? _onShowOwnTrayMenuAt;
    private readonly Action? _requestMemoryTrim;
    private readonly PopupLifecycleGuard _lifecycleGuard = new();
    private readonly DispatcherTimer _singleClickTimer;

    private CancellationTokenSource? _loadCts;
    private ContextMenu? _activeContextMenu;
    private TrayIconEntry? _pendingSingleClickEntry;
    private FrameworkElement? _anchorButton;
    private FrameworkElement? _anchorDockPill;
    private DisplayMonitorInfo? _anchorMonitor;
    private DockEdge _anchorDockEdge = DockEdge.Bottom;
    private bool _autoHideSystemTaskbar;
    private nint _registeredHwnd;
    private bool? _lastAppliedDarkTheme;

    public bool IsPermanentlyClosed => _lifecycleGuard.IsPermanentlyClosed;
    public bool HasActiveContextMenu => _lifecycleGuard.IsContextMenuOpen || (_activeContextMenu is { IsOpen: true });

    public SystemTrayPopupWindow(
        CustomSystemTrayService trayService,
        Func<bool> isDarkTheme,
        Action<nint> registerExcludedHwnd,
        Action<nint> unregisterExcludedHwnd,
        Action<DateTime>? onDeactivatedUtc = null,
        Action? onDismissed = null,
        Action<FrameworkElement?, DisplayMonitorInfo?>? onOpenNativeTray = null,
        Action<int, int>? onShowOwnTrayMenuAt = null,
        Action? requestMemoryTrim = null)
    {
        _trayService = trayService ?? throw new ArgumentNullException(nameof(trayService));
        _isDarkTheme = isDarkTheme ?? throw new ArgumentNullException(nameof(isDarkTheme));
        _registerExcludedHwnd = registerExcludedHwnd ?? throw new ArgumentNullException(nameof(registerExcludedHwnd));
        _unregisterExcludedHwnd = unregisterExcludedHwnd ?? throw new ArgumentNullException(nameof(unregisterExcludedHwnd));
        _onDeactivatedUtc = onDeactivatedUtc;
        _onDismissed = onDismissed;
        _onOpenNativeTray = onOpenNativeTray;
        _onShowOwnTrayMenuAt = onShowOwnTrayMenuAt;
        _requestMemoryTrim = requestMemoryTrim;

        _singleClickTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(DoubleClickDisambiguationMs)
        };
        _singleClickTimer.Tick += OnSingleClickTimerTick;

        InitializeComponent();
        ApplyThemeResources();

        SourceInitialized += OnSourceInitialized;
        Deactivated += OnWindowDeactivated;
        SizeChanged += OnWindowSizeChanged;
        Closed += OnWindowClosed;
    }

    public bool IsOpenOnDock(Window dockWindow) =>
        (IsVisible || HasActiveContextMenu) &&
        _anchorButton is not null &&
        ReferenceEquals(Window.GetWindow(_anchorButton), dockWindow);

    public void OpenAnchored(
        FrameworkElement anchorButton,
        FrameworkElement anchorDockPill,
        DisplayMonitorInfo monitor,
        DockEdge dockEdge,
        bool autoHideSystemTaskbar)
    {
        if (_lifecycleGuard.IsPermanentlyClosed)
            return;

        _anchorButton = anchorButton;
        _anchorDockPill = anchorDockPill;
        _anchorMonitor = monitor;
        _anchorDockEdge = dockEdge;
        _autoHideSystemTaskbar = autoHideSystemTaskbar;

        ApplyThemeResources();

        if (!IsVisible)
        {
            // Place off-screen before Show() instead of setting Opacity = 0 so WPF never adds
            // WS_EX_LAYERED to this AllowsTransparency="False" Win11 DWM Acrylic popup.
            Left = -32000;
            Top = -32000;
            Show();
        }

        _lifecycleGuard.TryMarkShown();
        ApplyDwmAcrylicChrome();
        UpdateLayout();
        PositionAnchoredToDock();

        Activate();
        Focus();

        _ = RefreshIconsAsync(monitor.SafeDpiScaleX);
    }

    public void SyncThemeLive()
    {
        if (_lifecycleGuard.IsPermanentlyClosed)
            return;

        ApplyThemeResources();
        if (IsVisible)
            ApplyDwmAcrylicChrome();
    }

    public void HidePanel()
    {
        CancelPendingLoad();
        CancelPendingSingleClick();
        CloseActiveContextMenu();

        var (wasVisible, shouldScheduleRelease) = _lifecycleGuard.MarkHidden();
        if (IsVisible)
            Hide();

        ClearAnchorReferences();
        if (wasVisible)
        {
            _onDismissed?.Invoke();
            _requestMemoryTrim?.Invoke();
        }

        if (shouldScheduleRelease)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (_lifecycleGuard.TryConsumeScheduledRelease() && !IsVisible)
                    ClosePermanently();
            });
        }
    }

    public void ClosePermanently()
    {
        if (!_lifecycleGuard.TryBeginPermanentClose())
            return;

        CancelPendingLoad();
        CancelPendingSingleClick();
        CloseActiveContextMenu();
        if (IsVisible)
            try { Hide(); } catch { }
        DetachWindowChrome();
        try { Close(); } catch { }
        _requestMemoryTrim?.Invoke();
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

    private async Task RefreshIconsAsync(double dpiScale)
    {
        CancelPendingLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var token = cts.Token;

        LoadingStatusText.Visibility = Visibility.Visible;
        EmptyStatusText.Visibility = Visibility.Collapsed;
        IconsScrollViewer.Visibility = Visibility.Collapsed;
        ColdStartHintBorder.Visibility = Visibility.Collapsed;
        CountBadgeBorder.Visibility = Visibility.Collapsed;

        TrayEnumerationSnapshot snapshot;
        try
        {
            snapshot = await _trayService.EnumerateTrayIconsAsync(dpiScale, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            snapshot = new TrayEnumerationSnapshot([], IsOverflowColdStart: false);
        }

        if (token.IsCancellationRequested || _lifecycleGuard.IsPermanentlyClosed)
            return;

        await Dispatcher.InvokeAsync(() =>
        {
            if (token.IsCancellationRequested || _lifecycleGuard.IsPermanentlyClosed || !IsVisible)
                return;

            var fallbackName = GetLocalizedString("StrTrayFallbackItemName", "后台托盘项");
            var displayItems = new List<TrayTileDisplayItem>(snapshot.Items.Count);
            foreach (var entry in snapshot.Items)
            {
                var tooltip = !string.IsNullOrWhiteSpace(entry.RawTooltip)
                    ? entry.RawTooltip.Trim()
                    : (!string.IsNullOrWhiteSpace(entry.DisplayTitle) ? entry.DisplayTitle : fallbackName);
                displayItems.Add(new TrayTileDisplayItem
                {
                    Entry = entry,
                    FullTooltip = tooltip
                });
            }

            TrayIconsItemsControl.ItemsSource = displayItems;
            LoadingStatusText.Visibility = Visibility.Collapsed;

            if (displayItems.Count > 0)
            {
                IconsScrollViewer.Visibility = Visibility.Visible;
                EmptyStatusText.Visibility = Visibility.Collapsed;
                CountBadgeText.Text = displayItems.Count.ToString();
                CountBadgeBorder.Visibility = Visibility.Visible;
            }
            else
            {
                IconsScrollViewer.Visibility = Visibility.Collapsed;
                EmptyStatusText.Visibility = Visibility.Visible;
                CountBadgeBorder.Visibility = Visibility.Collapsed;
            }

            ColdStartHintBorder.Visibility = snapshot.IsOverflowColdStart
                ? Visibility.Visible
                : Visibility.Collapsed;

            UpdateLayout();
            PositionAnchoredToDock();
        }, DispatcherPriority.Loaded);
    }

    private void OnTrayTileMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TrayTileDisplayItem tile })
            return;

        e.Handled = true;
        CloseActiveContextMenu();

        if (e.ClickCount >= 2 ||
            (_pendingSingleClickEntry is not null && ReferenceEquals(_pendingSingleClickEntry, tile.Entry)))
        {
            CancelPendingSingleClick();
            HidePanel();
            _ = _trayService.InvokeDoubleClickAsync(tile.Entry);
            return;
        }

        _pendingSingleClickEntry = tile.Entry;
        _singleClickTimer.Stop();
        _singleClickTimer.Start();
    }

    private void OnSingleClickTimerTick(object? sender, EventArgs e)
    {
        _singleClickTimer.Stop();
        var entry = _pendingSingleClickEntry;
        _pendingSingleClickEntry = null;
        if (entry is null || _lifecycleGuard.IsPermanentlyClosed)
            return;

        HidePanel();
        _ = _trayService.InvokeLeftClickAsync(entry);
    }

    private void OnTrayTileMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not TrayTileDisplayItem tile)
            return;

        e.Handled = true;
        CancelPendingSingleClick();
        OpenTileContextMenu(element, tile.Entry);
    }

    private void OpenTileContextMenu(FrameworkElement placementTarget, TrayIconEntry entry)
    {
        CloseActiveContextMenu();

        var menu = ThemePalette.CreateThemedContextMenu();
        menu.PlacementTarget = placementTarget;
        menu.Placement = PlacementMode.MousePoint;

        var activateItem = new MenuItem
        {
            Header = GetLocalizedString("StrTrayMenuActivateWindow", "打开 / 激活主窗口"),
            IsEnabled = entry.CanActivateMainWindow
        };
        activateItem.Click += (_, _) =>
        {
            HidePanel();
            _ = _trayService.ActivateMainWindowOrInvokeAsync(entry);
        };
        menu.Items.Add(activateItem);

        var nativeMenuItem = new MenuItem
        {
            Header = GetLocalizedString("StrTrayMenuNativeContextMenu", "触发原生右键菜单"),
            IsEnabled = entry.HasNativeUiaElement ||
                        NativeContextMenuRelocationCalculator.ShouldUseOwnProcessDirectMenu(
                            entry.MatchedProcessId,
                            (uint)Environment.ProcessId)
        };
        nativeMenuItem.Click += (_, _) =>
        {
            HidePanel();
            _ = _trayService.TriggerNativeContextMenuAsync(entry, _onShowOwnTrayMenuAt);
        };
        menu.Items.Add(nativeMenuItem);

        menu.Items.Add(new Separator());

        var openLocationItem = new MenuItem
        {
            Header = GetLocalizedString("StrTrayMenuOpenFileLocation", "打开程序所在位置"),
            IsEnabled = entry.CanOpenFileLocation
        };
        openLocationItem.Click += (_, _) =>
        {
            HidePanel();
            _trayService.OpenFileLocation(entry);
        };
        menu.Items.Add(openLocationItem);

        var endProcessItem = new MenuItem
        {
            Header = GetLocalizedString("StrTrayMenuEndProcess", "结束进程"),
            IsEnabled = entry.CanTerminateProcess
        };
        if (Resources["TrayDangerTextBrush"] is Brush dangerBrush && entry.CanTerminateProcess)
            endProcessItem.Foreground = dangerBrush;
        endProcessItem.Click += (_, _) =>
        {
            _trayService.TryTerminateProcess(entry);
            HidePanel();
        };
        menu.Items.Add(endProcessItem);

        menu.Opened += OnContextMenuOpened;
        menu.Closed += OnContextMenuClosed;
        _activeContextMenu = menu;
        _lifecycleGuard.SetContextMenuOpen(true);
        menu.IsOpen = true;
    }

    private void OnContextMenuOpened(object sender, RoutedEventArgs e)
    {
        _lifecycleGuard.SetContextMenuOpen(true);
    }

    private void OnContextMenuClosed(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu)
        {
            menu.Opened -= OnContextMenuOpened;
            menu.Closed -= OnContextMenuClosed;
            if (ReferenceEquals(_activeContextMenu, menu))
                _activeContextMenu = null;
        }

        _lifecycleGuard.SetContextMenuOpen(false);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!_lifecycleGuard.IsPermanentlyClosed && IsVisible && !IsActive && !HasActiveContextMenu)
            {
                var nowUtc = DateTime.UtcNow;
                _onDeactivatedUtc?.Invoke(nowUtc);
                HidePanel();
            }
        });
    }

    private void CloseActiveContextMenu()
    {
        var menu = _activeContextMenu;
        _activeContextMenu = null;
        _lifecycleGuard.SetContextMenuOpen(false);
        if (menu is null)
            return;

        menu.Opened -= OnContextMenuOpened;
        menu.Closed -= OnContextMenuClosed;
        if (menu.IsOpen)
            menu.IsOpen = false;
    }

    private void OnOpenNativeTrayClick(object sender, RoutedEventArgs e)
    {
        var anchorButton = _anchorButton;
        var anchorMonitor = _anchorMonitor;
        HidePanel();
        _onOpenNativeTray?.Invoke(anchorButton, anchorMonitor);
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
    }

    private void ApplyDwmAcrylicChrome()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
            return;

        if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: not null } source)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

        DwmBackdropService.ApplyAcrylicPopupChrome(hwnd, _isDarkTheme());
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        var nowUtc = DateTime.UtcNow;
        if (!_lifecycleGuard.HandleDeactivated(nowUtc))
            return;

        _onDeactivatedUtc?.Invoke(nowUtc);
        HidePanel();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_lifecycleGuard.IsPermanentlyClosed && IsVisible && _anchorButton is not null)
            PositionAnchoredToDock();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _lifecycleGuard.TryBeginPermanentClose();
        CancelPendingLoad();
        CancelPendingSingleClick();
        CloseActiveContextMenu();
        DetachWindowChrome();

        _singleClickTimer.Tick -= OnSingleClickTimerTick;
        SourceInitialized -= OnSourceInitialized;
        Deactivated -= OnWindowDeactivated;
        SizeChanged -= OnWindowSizeChanged;
        Closed -= OnWindowClosed;

        TrayIconsItemsControl.ItemsSource = null;
        ClearAnchorReferences();

        if (_registeredHwnd != 0)
        {
            _unregisterExcludedHwnd(_registeredHwnd);
            _registeredHwnd = 0;
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (!_lifecycleGuard.IsPermanentlyClosed && IsVisible)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, PositionAnchoredToDock);
    }

    private void PositionAnchoredToDock()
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

        var containerPx = _autoHideSystemTaskbar || monitor.WorkingAreaPx.Width <= 0 || monitor.WorkingAreaPx.Height <= 0
            ? monitor.BoundsPx
            : monitor.WorkingAreaPx;

        var workTopLeftDip = transformFromDevice.Transform(new Point(containerPx.Left, containerPx.Top));
        var workBottomRightDip = transformFromDevice.Transform(new Point(containerPx.Right, containerPx.Bottom));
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
            popupHeightDip = 180.0;

        var (dipLeft, dipTop) = TrayPopupAnchorCalculator.ComputeAnchoredDipPosition(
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
        var dark = _isDarkTheme();
        if (_lastAppliedDarkTheme == dark)
            return;

        _lastAppliedDarkTheme = dark;
        var palette = dark ? DarkBrushSet : LightBrushSet;

        Resources["TrayOuterTintBrush"] = palette.OuterTint;
        Resources["TrayOuterBorderBrush"] = palette.OuterBorder;
        Resources["TrayInnerRingBrush"] = palette.InnerRing;
        Resources["TrayTileBrush"] = palette.Tile;
        Resources["TrayTileHoverBrush"] = palette.TileHover;
        Resources["TrayTileBorderBrush"] = palette.TileBorder;
        Resources["TrayTileHoverBorderBrush"] = palette.TileHoverBorder;
        Resources["TrayBadgeBgBrush"] = palette.BadgeBg;
        Resources["TrayHintBgBrush"] = palette.HintBg;
        Resources["TrayHintBorderBrush"] = palette.HintBorder;
        Resources["TrayPrimaryTextBrush"] = palette.PrimaryText;
        Resources["TraySecondaryTextBrush"] = palette.SecondaryText;
        Resources["TrayDangerTextBrush"] = palette.DangerText;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (HasActiveContextMenu)
            {
                CloseActiveContextMenu();
            }
            else
            {
                HidePanel();
            }
            e.Handled = true;
        }
    }

    private void CancelPendingLoad()
    {
        var cts = Interlocked.Exchange(ref _loadCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    private void CancelPendingSingleClick()
    {
        _singleClickTimer.Stop();
        _pendingSingleClickEntry = null;
    }

    private void ClearAnchorReferences()
    {
        _anchorButton = null;
        _anchorDockPill = null;
        _anchorMonitor = null;
    }

    private static string GetLocalizedString(string resourceKey, string fallback) =>
        Application.Current?.TryFindResource(resourceKey) as string ?? fallback;

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
