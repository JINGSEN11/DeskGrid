using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using DeskGrid.App.Helpers;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Views;

public sealed class DropShelfItemView
{
    private readonly ShelfItem _item;

    public DropShelfItemView(ShelfItem item, string metaText, ImageSource? icon)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        MetaText = metaText;
        Icon = icon;
    }

    public Guid Id => _item.Id;
    public ShelfItemKind Kind => _item.Kind;
    public string DisplayName => _item.DisplayName;
    public string SourcePath => _item.SourcePath;
    public bool IsTempFile => _item.IsTempFile;
    public bool IsPinned => _item.IsPinned;
    public bool CanPin => !_item.IsTempFile;
    public Visibility PinButtonVisibility => CanPin ? Visibility.Visible : Visibility.Collapsed;
    public string PinToolTip => IsPinned ? "取消固定" : "固定到暂存屉";
    public string PinAutomationName => IsPinned ? $"取消固定 {DisplayName}" : $"固定 {DisplayName}";
    public string MetaText { get; }
    public ImageSource? Icon { get; }
}

public partial class DropShelfWindow : Window
{
    private const int MaxIconPixelSize = 64;
    private const int MaxBitmapEncodeDimension = 2048;
    private const double MinExpandedHeightDip = 164.0;
    private const double MaxExpandedHeightDip = 420.0;
    private const double ItemRowHeightDip = 52.0;
    private const double ShelfSettleAmplitudeDip = 7.0;
    private static readonly TimeSpan ShelfSettleDuration = TimeSpan.FromMilliseconds(280);

    private readonly DropShelfService _service;
    private readonly ShellIconService _shellIconService;
    private readonly ObservableCollection<DropShelfItemView> _viewItems = [];
    private readonly Dictionary<Guid, ImageSource?> _iconCache = [];
    private readonly DispatcherTimer _autoCollapseTimer;

    private DropShelfSettings _settings;

    private DisplayMonitorInfo? _currentMonitor;
    private ShelfEdge _currentEdge = ShelfEdge.Right;
    private double _verticalAnchorRatio = DropShelfSettings.DefaultVerticalAnchor;
    private DropShelfVisualState _visualState = DropShelfVisualState.Hidden;
    private ThemePreference _themePreference = ThemePreference.System;
    private bool? _appliedDarkTheme;
    private bool _isDraggingOut;
    private bool _isDragOverWindow;
    private Point? _dragStartPoint;
    private DropShelfItemView? _pendingDragItem;
    private bool _pendingDragAll;

    private bool _isRepositioning;
    private bool _repositionStarted;
    private int _repositionStartCursorY;
    private int _repositionStartTopPx;
    private double _repositionAnchorRatio = DropShelfSettings.DefaultVerticalAnchor;
    private int _repositionDragDirection = 1;
    private int _lastRepositionTopPx;

    private bool _isShelfSettling;
    private long _settleStartTick;
    private int _settleRestLeftPx;
    private int _settleRestTopPx;
    private int _settleWidthPx;
    private int _settleHeightPx;
    private double _settleAmplitudePx;
    private int _settleDirection = 1;

    public DropShelfVisualState VisualState => _visualState;
    public event EventHandler<DropShelfVisualState>? VisualStateChanged;
    public event EventHandler<double>? VerticalAnchorCommitted;

    public DropShelfWindow(
        DropShelfService service,
        ShellIconService shellIconService,
        DropShelfSettings settings)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _shellIconService = shellIconService ?? throw new ArgumentNullException(nameof(shellIconService));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        InitializeComponent();
        ShelfItemsControl.ItemsSource = _viewItems;
        ApplyCollapsedPillStyle();

        _autoCollapseTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.AutoCollapseDelayMs,
                DropShelfSettings.MinAutoCollapseDelayMs,
                DropShelfSettings.MaxAutoCollapseDelayMs))
        };
        _autoCollapseTimer.Tick += OnAutoCollapseTimerTick;

        _service.ItemsChanged += OnServiceItemsChanged;
        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ApplyChrome();
        ApplyPlacementForCurrentState();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _autoCollapseTimer.Stop();
        StopShelfSettleAnimation();
        _isRepositioning = false;
        _service.ItemsChanged -= OnServiceItemsChanged;
        DesktopHostService.DetachNoActivateMessageHook(this);
        ReleaseUiReferences();
    }

    public void ApplyTheme(ThemePreference themePreference)
    {
        _themePreference = themePreference;
        var isDark = ThemePalette.IsDarkMode(themePreference);
        if (_appliedDarkTheme != isDark)
        {
            _appliedDarkTheme = isDark;
            // Layered transparent window: no DWM acrylic backdrop behind it, so use a slightly denser
            // tinted surface that approximates the Start panel's frosted translucent black/white look.
            // Frozen brushes avoid retaining unfrozen render resources and stop repeated allocations.
            Resources["DsOuterTintBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0xC8, 0x14, 0x18, 0x22) : Color.FromArgb(0xCC, 0xF5, 0xF7, 0xFC));
            Resources["DsOuterBorderBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x4A, 0x18, 0x22, 0x33));
            Resources["DsCardBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF));
            Resources["DsCardHoverBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF));
            Resources["DsCardBorderBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x26, 0x18, 0x22, 0x33));
            Resources["DsPinnedCardBorderBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x7A, 0x0A, 0x84, 0xFF) : Color.FromArgb(0x88, 0x0A, 0x84, 0xFF));
            Resources["DsPrimaryTextBrush"] = CreateFrozenBrush(isDark ? Color.FromRgb(0xFA, 0xFC, 0xFF) : Color.FromRgb(0x14, 0x19, 0x24));
            Resources["DsSecondaryTextBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0xB8, 0xE6, 0xEC, 0xF5) : Color.FromArgb(0xB8, 0x30, 0x3A, 0x4A));
            // Taskbar/Dock-style translucent glass capsule tokens (match ThemePalette.DgDockSurfaceBrush).
            Resources["DsPillGlassSurfaceBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x59, 0x12, 0x14, 0x1A) : Color.FromArgb(0x61, 0xFF, 0xFF, 0xFF));
            Resources["DsPillGlassBorderBrush"] = CreateFrozenBrush(isDark ? Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x4A, 0x18, 0x22, 0x33));
        }

        ApplyCollapsedPillStyle();
        ApplyChrome();
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void ApplyCollapsedPillStyle()
    {
        var useGlass = _settings.UseGlassPillStyle;
        CollapsedPillRoot.Background = (Brush)Resources[useGlass ? "DsPillGlassSurfaceBrush" : "DsAccentBrush"];
        CollapsedPillRoot.BorderBrush = (Brush)Resources[useGlass ? "DsPillGlassBorderBrush" : "DsPillAccentBorderBrush"];
    }

    private void ApplyChrome()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
            return;

        DesktopHostService.ConfigureNoActivateToolWindow(this);
        DesktopHostService.AttachNoActivateMessageHook(this);
    }

    public void UpdatePlacement(DisplayMonitorInfo monitor, ShelfEdge edge, double verticalAnchorRatio = DropShelfSettings.DefaultVerticalAnchor)
    {
        _currentMonitor = monitor;
        _currentEdge = edge;
        _verticalAnchorRatio = DropShelfLayoutCalculator.ClampAnchorRatio(verticalAnchorRatio);
        if (_visualState != DropShelfVisualState.Hidden)
            ApplyPlacementForCurrentState();
    }

    public void ExpandFromTrigger()
    {
        _autoCollapseTimer.Stop();
        _autoCollapseTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.AutoCollapseDelayMs,
            DropShelfSettings.MinAutoCollapseDelayMs,
            DropShelfSettings.MaxAutoCollapseDelayMs));
        SetVisualState(DropShelfVisualState.Expanded);
    }

    public void NotifyTriggerDragLeft()
    {
        if (_visualState == DropShelfVisualState.Expanded &&
            !_isDraggingOut &&
            !_isDragOverWindow &&
            !_isRepositioning &&
            !IsMouseOver)
        {
            StartAutoCollapseTimer();
        }
    }

    public void ForceHide()
    {
        _autoCollapseTimer.Stop();
        StopShelfSettleAnimation();
        SetVisualState(DropShelfVisualState.Hidden);
    }

    public void UpdateSettings(DropShelfSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        ApplyCollapsedPillStyle();
    }

    public void RefreshStateFromSettings()
    {
        _autoCollapseTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.AutoCollapseDelayMs,
            DropShelfSettings.MinAutoCollapseDelayMs,
            DropShelfSettings.MaxAutoCollapseDelayMs));

        if (!_settings.IsEnabled)
        {
            ForceHide();
            return;
        }

        if (_visualState == DropShelfVisualState.Hidden && _service.Items.Count > 0)
            SetVisualState(DropShelfVisualState.CollapsedPill);
    }

    private void OnServiceItemsChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            if (_service.Items.Count == 0)
            {
                _iconCache.Clear();
                _viewItems.Clear();
                UpdateHeaderAndVisibility();

                if (_visualState == DropShelfVisualState.CollapsedPill)
                {
                    SetVisualState(DropShelfVisualState.Hidden);
                    return;
                }

                if (!_isDragOverWindow && !IsMouseOver)
                    StartAutoCollapseTimer();
                return;
            }

            CollapsedPillRoot.ToolTip = $"暂存屉 ({_service.Items.Count}) - 移入展开";

            if (_visualState == DropShelfVisualState.Expanded)
            {
                RebuildViewItems();
                ApplyPlacementForCurrentState();
            }
            else
            {
                UpdateHeaderAndVisibility();
            }
        });
    }

    private void SetVisualState(DropShelfVisualState nextState)
    {
        if (_isRepositioning && nextState != DropShelfVisualState.Expanded)
        {
            _isRepositioning = false;
            _repositionStarted = false;
            if (Mouse.Captured is not null)
                Mouse.Capture(null);
        }

        StopShelfSettleAnimation();
        var previousState = _visualState;
        _visualState = nextState;

        switch (nextState)
        {
            case DropShelfVisualState.Hidden:
                _autoCollapseTimer.Stop();
                if (IsVisible)
                    Hide();
                ReleaseUiReferences();
                break;

            case DropShelfVisualState.Expanded:
                RebuildViewItems();
                ExpandedRoot.Visibility = Visibility.Visible;
                CollapsedPillRoot.Visibility = Visibility.Collapsed;
                if (!IsVisible)
                    Show();
                ApplyChrome();
                ApplyPlacementForCurrentState();
                DisplayMonitorService.SetWindowTopmostNoActivate(this, true);
                break;

            case DropShelfVisualState.CollapsedPill:
                if (_service.Items.Count == 0)
                {
                    SetVisualState(DropShelfVisualState.Hidden);
                    return;
                }

                ApplyCollapsedPillStyle();
                ExpandedRoot.Visibility = Visibility.Collapsed;
                CollapsedPillRoot.Visibility = Visibility.Visible;
                CollapsedPillRoot.ToolTip = $"暂存屉 ({_service.Items.Count}) - 移入展开";
                if (!IsVisible)
                    Show();
                ApplyChrome();
                ApplyPlacementForCurrentState();
                DisplayMonitorService.SetWindowTopmostNoActivate(this, true);
                break;
        }

        if (previousState != _visualState)
            VisualStateChanged?.Invoke(this, _visualState);
    }

    private void ApplyPlacementForCurrentState()
    {
        if (_currentMonitor is null)
            return;

        StopShelfSettleAnimation();
        var widthDip = _visualState == DropShelfVisualState.CollapsedPill
            ? DropShelfLayoutCalculator.DefaultCollapsedPillWidthDip
            : DropShelfLayoutCalculator.DefaultExpandedWidthDip;

        var heightDip = _visualState == DropShelfVisualState.CollapsedPill
            ? DropShelfLayoutCalculator.DefaultCollapsedPillHeightDip
            : CalculateExpandedHeightDip();

        var placement = DropShelfLayoutCalculator.CalculateShelfPlacement(
            _currentMonitor,
            _currentEdge,
            widthDip,
            heightDip,
            edgeMarginDip: _visualState == DropShelfVisualState.CollapsedPill ? 0.0 : 4.0,
            verticalAnchorRatio: _verticalAnchorRatio);

        // Keep WPF's logical size in sync with the physical placement. Otherwise WPF can keep
        // its initial 240 DIP width: the overflow is hidden past the right screen edge, but on
        // the left edge the collapsed pill expands into the screen and looks huge/thick.
        Width = widthDip;
        Height = heightDip;

        var moved = DisplayMonitorService.MoveAndResizeWindowPhysical(
            this,
            placement.PhysicalLeft,
            placement.PhysicalTop,
            placement.PhysicalWidth,
            placement.PhysicalHeight,
            topmost: true);

        if (!moved)
        {
            Left = placement.DipLeft;
            Top = placement.DipTop;
        }
    }

    private double CalculateExpandedHeightDip()
    {
        var count = _service.Items.Count;
        if (count == 0)
            return MinExpandedHeightDip;

        var desired = 96.0 + count * ItemRowHeightDip;
        return Math.Clamp(desired, MinExpandedHeightDip, MaxExpandedHeightDip);
    }

    private void RebuildViewItems()
    {
        var validIds = _service.Items.Select(i => i.Id).ToHashSet();
        var staleIds = _iconCache.Keys.Where(id => !validIds.Contains(id)).ToList();
        foreach (var staleId in staleIds)
            _iconCache.Remove(staleId);

        _viewItems.Clear();
        foreach (var item in _service.Items)
        {
            if (!_iconCache.TryGetValue(item.Id, out var icon))
            {
                icon = LoadFrozenIcon(item);
                _iconCache[item.Id] = icon;
            }

            _viewItems.Add(new DropShelfItemView(item, FormatMetaText(item), icon));
        }

        UpdateHeaderAndVisibility();
    }

    private void UpdateHeaderAndVisibility()
    {
        var count = _service.Items.Count;
        var pinnedCount = 0;
        for (var i = 0; i < count; i++)
        {
            if (_service.Items[i].IsPinned)
                pinnedCount++;
        }
        var unpinnedCount = count - pinnedCount;

        CountBadgeText.Text = count.ToString();
        DragAllText.Text = $"全部拖出 ({count})";
        var hasItems = count > 0;
        ClearButton.Content = pinnedCount > 0 ? "清空未固定" : "清空";
        ClearButton.Visibility = unpinnedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        DragAllHandle.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        ItemsScrollViewer.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        EmptyHintPanel.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ReleaseUiReferences()
    {
        _viewItems.Clear();
        _iconCache.Clear();
    }

    private ImageSource? LoadFrozenIcon(ShelfItem item)
    {
        if (item.Kind == ShelfItemKind.Image && File.Exists(item.SourcePath))
        {
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.DecodePixelWidth = MaxIconPixelSize;
                bitmap.UriSource = new Uri(item.SourcePath, UriKind.Absolute);
                bitmap.EndInit();
                if (bitmap.CanFreeze)
                    bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                // Fall back to Shell icon extraction.
            }
        }

        try
        {
            var icon = _shellIconService.GetIconForPath(item.SourcePath, pixelSize: MaxIconPixelSize);
            if (icon is not null && icon.CanFreeze && !icon.IsFrozen)
                icon.Freeze();
            return icon;
        }
        catch
        {
            return null;
        }
    }

    private static string FormatMetaText(ShelfItem item)
    {
        var baseText = item.Kind switch
        {
            ShelfItemKind.Folder => "文件夹",
            ShelfItemKind.Text => $"文本 · {FormatBytes(item.FileSize)}",
            ShelfItemKind.Image when item.IsTempFile => $"剪贴图片 · {FormatBytes(item.FileSize)}",
            _ => FormatBytes(item.FileSize)
        };
        return item.IsPinned ? $"已固定 · {baseText}" : baseText;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024)
            return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }

    private void StartAutoCollapseTimer()
    {
        _autoCollapseTimer.Stop();
        _autoCollapseTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_settings.AutoCollapseDelayMs,
            DropShelfSettings.MinAutoCollapseDelayMs,
            DropShelfSettings.MaxAutoCollapseDelayMs));
        _autoCollapseTimer.Start();
    }

    private void OnAutoCollapseTimerTick(object? sender, EventArgs e)
    {
        _autoCollapseTimer.Stop();
        if (_isDraggingOut || _isDragOverWindow || _isRepositioning || IsMouseOver)
            return;

        SetVisualState(_service.Items.Count > 0
            ? DropShelfVisualState.CollapsedPill
            : DropShelfVisualState.Hidden);
    }

    private void OnWindowMouseEnter(object sender, MouseEventArgs e)
    {
        _autoCollapseTimer.Stop();
        if (_visualState == DropShelfVisualState.CollapsedPill)
            SetVisualState(DropShelfVisualState.Expanded);
    }

    private void OnWindowMouseLeave(object sender, MouseEventArgs e)
    {
        if (_isDraggingOut || _isDragOverWindow || _isRepositioning)
            return;

        StartAutoCollapseTimer();
    }

    private void OnWindowDragEnter(object sender, DragEventArgs e)
    {
        _isDragOverWindow = true;
        _autoCollapseTimer.Stop();

        if (_visualState == DropShelfVisualState.CollapsedPill)
            SetVisualState(DropShelfVisualState.Expanded);

        e.Effects = !_isDraggingOut && CanAcceptDrop(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_isDraggingOut && CanAcceptDrop(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDragLeave(object sender, DragEventArgs e)
    {
        _isDragOverWindow = false;
        if (!_isDraggingOut && !IsMouseOver)
            StartAutoCollapseTimer();
    }

    public bool AcceptDroppedData(IDataObject data)
    {
        if (_isDraggingOut || data is null)
            return false;

        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop) &&
                data.GetData(DataFormats.FileDrop) is string[] files &&
                files.Length > 0)
            {
                _service.AddPaths(files);
                ExpandFromTrigger();
                return true;
            }

            if (data.GetDataPresent(DataFormats.Bitmap) &&
                data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
            {
                var pngBytes = EncodeBitmapToPng(bitmap);
                if (pngBytes.Length > 0 && pngBytes.Length <= DropShelfService.MaxTempImageBytes)
                {
                    _service.AddTempImage(pngBytes, ".png");
                    ExpandFromTrigger();
                    return true;
                }
            }

            if (data.GetDataPresent(DataFormats.UnicodeText) &&
                data.GetData(DataFormats.UnicodeText) is string text &&
                !string.IsNullOrWhiteSpace(text))
            {
                _service.AddTempText(text);
                ExpandFromTrigger();
                return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        _isDragOverWindow = false;
        e.Effects = AcceptDroppedData(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private static bool CanAcceptDrop(IDataObject data)
    {
        try
        {
            return data.GetDataPresent(DataFormats.FileDrop) ||
                   data.GetDataPresent(DataFormats.Bitmap) ||
                   data.GetDataPresent(DataFormats.UnicodeText);
        }
        catch
        {
            return false;
        }
    }

    private static byte[] EncodeBitmapToPng(BitmapSource source)
    {
        var toEncode = source;
        if (source.PixelWidth > MaxBitmapEncodeDimension || source.PixelHeight > MaxBitmapEncodeDimension)
        {
            var scale = Math.Min(
                (double)MaxBitmapEncodeDimension / source.PixelWidth,
                (double)MaxBitmapEncodeDimension / source.PixelHeight);
            var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            if (scaled.CanFreeze)
                scaled.Freeze();
            toEncode = scaled;
        }

        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(toEncode));
        encoder.Save(stream);
        return stream.ToArray();
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        _service.Clear();
    }

    private void OnTitleDragMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_visualState != DropShelfVisualState.Expanded ||
            _currentMonitor is null ||
            sender is not FrameworkElement dragArea)
        {
            return;
        }

        if (!DesktopHostService.TryGetCursorScreenPosition(out _, out var cursorY) ||
            !DisplayMonitorService.TryGetWindowPhysicalRect(this, out var rect))
        {
            return;
        }

        e.Handled = true;
        _autoCollapseTimer.Stop();
        StopShelfSettleAnimation();
        _isRepositioning = true;
        _repositionStarted = false;
        _repositionStartCursorY = cursorY;
        _repositionStartTopPx = rect.Top;
        _lastRepositionTopPx = rect.Top;
        _repositionAnchorRatio = _verticalAnchorRatio;
        _repositionDragDirection = 1;
        dragArea.CaptureMouse();
    }

    private void OnTitleDragMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isRepositioning ||
            e.LeftButton != MouseButtonState.Pressed ||
            _currentMonitor is null)
        {
            return;
        }

        if (!DesktopHostService.TryGetCursorScreenPosition(out _, out var cursorY))
            return;

        var deltaY = cursorY - _repositionStartCursorY;
        if (!_repositionStarted)
        {
            if (Math.Abs(deltaY) < Math.Max(3.0, SystemParameters.MinimumVerticalDragDistance))
                return;

            _repositionStarted = true;
        }

        if (deltaY != 0)
            _repositionDragDirection = Math.Sign(deltaY);

        var work = _currentMonitor.WorkingAreaPx.Width > 0
            ? _currentMonitor.WorkingAreaPx
            : _currentMonitor.BoundsPx;
        if (work.Height <= 0)
            return;

        var heightDip = CalculateExpandedHeightDip();
        var dpiY = _currentMonitor.SafeDpiScaleY;
        var physH = Math.Max(1, (int)Math.Round(heightDip * dpiY));
        var desiredTopPx = _repositionStartTopPx + deltaY;
        var desiredCenterY = desiredTopPx + physH / 2.0;
        var ratio = DropShelfLayoutCalculator.ClampAnchorRatio((desiredCenterY - work.Top) / work.Height);

        var placement = DropShelfLayoutCalculator.CalculateShelfPlacement(
            _currentMonitor,
            _currentEdge,
            DropShelfLayoutCalculator.DefaultExpandedWidthDip,
            heightDip,
            edgeMarginDip: 4.0,
            verticalAnchorRatio: ratio);

        e.Handled = true;
        if (placement.PhysicalTop == _lastRepositionTopPx)
            return;

        _lastRepositionTopPx = placement.PhysicalTop;
        _repositionAnchorRatio = DropShelfLayoutCalculator.ClampAnchorRatio(
            (placement.PhysicalTop + placement.PhysicalHeight / 2.0 - work.Top) / work.Height);

        DisplayMonitorService.MoveAndResizeWindowPhysical(
            this,
            placement.PhysicalLeft,
            placement.PhysicalTop,
            placement.PhysicalWidth,
            placement.PhysicalHeight,
            topmost: true);
    }

    private void OnTitleDragMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isRepositioning)
            return;

        e.Handled = true;
        FinishTitleDrag(commit: _repositionStarted);
    }

    private void OnTitleDragLostCapture(object sender, MouseEventArgs e)
    {
        if (_isRepositioning)
            FinishTitleDrag(commit: _repositionStarted);
    }

    private void FinishTitleDrag(bool commit)
    {
        var wasStarted = _repositionStarted;
        _isRepositioning = false;
        _repositionStarted = false;
        if (Mouse.Captured is not null)
            Mouse.Capture(null);

        if (!wasStarted)
            return;

        if (!commit)
        {
            ApplyPlacementForCurrentState();
            return;
        }

        _verticalAnchorRatio = DropShelfLayoutCalculator.ClampAnchorRatio(_repositionAnchorRatio);
        VerticalAnchorCommitted?.Invoke(this, _verticalAnchorRatio);
        StartShelfSettleAnimation();
        if (!IsMouseOver && !_isDragOverWindow)
            StartAutoCollapseTimer();
    }

    private void StartShelfSettleAnimation()
    {
        StopShelfSettleAnimation();
        if (_visualState != DropShelfVisualState.Expanded ||
            _currentMonitor is null ||
            !SystemParameters.ClientAreaAnimation ||
            !DisplayMonitorService.TryGetWindowPhysicalRect(this, out var rect) ||
            rect.IsEmpty)
        {
            return;
        }

        _settleRestLeftPx = rect.Left;
        _settleRestTopPx = rect.Top;
        _settleWidthPx = rect.Width;
        _settleHeightPx = rect.Height;
        _settleAmplitudePx = Math.Max(4.0, ShelfSettleAmplitudeDip * _currentMonitor.SafeDpiScaleY);
        _settleDirection = _repositionDragDirection >= 0 ? 1 : -1;
        _settleStartTick = Environment.TickCount64;
        _isShelfSettling = true;
        CompositionTarget.Rendering += OnShelfSettleRendering;
    }

    private void OnShelfSettleRendering(object? sender, EventArgs e)
    {
        if (!_isShelfSettling)
        {
            CompositionTarget.Rendering -= OnShelfSettleRendering;
            return;
        }

        var elapsed = Environment.TickCount64 - _settleStartTick;
        var duration = ShelfSettleDuration.TotalMilliseconds;
        if (elapsed >= duration)
        {
            StopShelfSettleAnimation();
            DisplayMonitorService.MoveAndResizeWindowPhysical(
                this,
                _settleRestLeftPx,
                _settleRestTopPx,
                _settleWidthPx,
                _settleHeightPx,
                topmost: true);
            return;
        }

        var progress = elapsed / duration;
        var decay = (1.0 - progress) * (1.0 - progress);
        var offset = _settleDirection *
                     _settleAmplitudePx *
                     Math.Sin(progress * Math.PI * 3.0) *
                     decay;
        var top = _settleRestTopPx + (int)Math.Round(offset);
        DisplayMonitorService.MoveAndResizeWindowPhysical(
            this,
            _settleRestLeftPx,
            top,
            _settleWidthPx,
            _settleHeightPx,
            topmost: true);
    }

    private void StopShelfSettleAnimation()
    {
        if (!_isShelfSettling)
            return;

        _isShelfSettling = false;
        CompositionTarget.Rendering -= OnShelfSettleRendering;
    }

    private void OnPinItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Guid id })
            _service.TogglePin(id);
        e.Handled = true;
    }

    private void OnRemoveItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Guid id })
            _service.RemoveItem(id);
        e.Handled = true;
    }

    private void OnDragAllMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(this);
        _pendingDragAll = true;
        _pendingDragItem = null;
    }

    private void OnDragAllMouseMove(object sender, MouseEventArgs e)
    {
        if (!_pendingDragAll || e.LeftButton != MouseButtonState.Pressed || _dragStartPoint is null)
            return;

        if (!ExceedsDragThreshold(_dragStartPoint.Value, e.GetPosition(this)))
            return;

        var paths = _service.GetAllSourcePaths();
        _pendingDragAll = false;
        _dragStartPoint = null;
        if (paths.Length == 0)
            return;

        ExecuteSafeCopyDrag(DragAllHandle, paths);
    }

    private void OnItemMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindParent<Button>(dep) is not null)
            return;

        if (sender is FrameworkElement { DataContext: DropShelfItemView item })
        {
            if (e.ClickCount == 2)
            {
                _pendingDragItem = null;
                _dragStartPoint = null;
                _pendingDragAll = false;
                OpenShelfItem(item);
                e.Handled = true;
                return;
            }

            if (e.ClickCount == 1)
            {
                _dragStartPoint = e.GetPosition(this);
                _pendingDragItem = item;
                _pendingDragAll = false;
            }
        }
    }

    private void OpenShelfItem(DropShelfItemView item)
    {
        var path = item.SourcePath;
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
        {
            _service.RemoveMissingItems();
            return;
        }

        try
        {
            using var _ = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true
            });
        }
        catch
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                _service.RemoveMissingItems();
        }
    }

    private void OnItemMouseMove(object sender, MouseEventArgs e)
    {
        if (_pendingDragItem is null || e.LeftButton != MouseButtonState.Pressed || _dragStartPoint is null)
            return;

        if (!ExceedsDragThreshold(_dragStartPoint.Value, e.GetPosition(this)))
            return;

        var item = _pendingDragItem;
        _pendingDragItem = null;
        _dragStartPoint = null;

        if (sender is DependencyObject dragSource && !string.IsNullOrWhiteSpace(item.SourcePath))
            ExecuteSafeCopyDrag(dragSource, [item.SourcePath]);
    }

    private void OnDragMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = null;
        _pendingDragItem = null;
        _pendingDragAll = false;
    }

    private void ExecuteSafeCopyDrag(DependencyObject dragSource, string[] paths)
    {
        _service.RemoveMissingItems();
        var validPaths = paths
            .Where(path => !string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path)))
            .ToArray();
        if (validPaths.Length == 0)
            return;

        _autoCollapseTimer.Stop();
        _isDraggingOut = true;
        try
        {
            var dataObject = new DataObject();
            dataObject.SetData(DataFormats.FileDrop, validPaths);
            DragDrop.DoDragDrop(dragSource, dataObject, DragDropEffects.Copy);
        }
        finally
        {
            _isDraggingOut = false;
            if (!IsMouseOver && !_isDragOverWindow)
                StartAutoCollapseTimer();
        }
    }

    private static bool ExceedsDragThreshold(Point start, Point current) =>
        Math.Abs(current.X - start.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(current.Y - start.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child is not null)
        {
            if (child is T match)
                return match;
            child = child is Visual or Visual3D
                ? VisualTreeHelper.GetParent(child)
                : LogicalTreeHelper.GetParent(child);
        }

        return null;
    }
}
