using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Views;

public partial class WindowListPopup : Window
{
    private const double CardWidth = 186.0;
    private const double CardHeight = 136.0;
    private const double CardMargin = 5.0;
    private const double CardTopBarHeight = 26.0;
    private const double PreviewWidth = 170.0;
    private const double PreviewHeight = 100.0;
    private const int MaxVisibleCardsWithoutScroll = 4;
    private const double CardHoverScale = 1.022;

    private static readonly SolidColorBrush HighContrastTextBrush = CreateFrozenBrush(Color.FromRgb(0xF3, 0xF4, 0xF6));
    private static readonly SolidColorBrush SubtleTextBrush = CreateFrozenBrush(Color.FromArgb(0xCC, 0xF3, 0xF4, 0xF6));
    private static readonly SolidColorBrush CardBackgroundBrush = CreateFrozenBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardHoverBackgroundBrush = CreateFrozenBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardActiveBackgroundBrush = CreateFrozenBrush(Color.FromArgb(0x24, 0x60, 0xCD, 0xFF));
    private static readonly SolidColorBrush CardActiveHoverBackgroundBrush = CreateFrozenBrush(Color.FromArgb(0x32, 0x60, 0xCD, 0xFF));
    private static readonly SolidColorBrush CardBorderBrush = CreateFrozenBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardHoverBorderBrush = CreateFrozenBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CardActiveBorderBrush = CreateFrozenBrush(Color.FromArgb(0x88, 0x60, 0xCD, 0xFF));
    private static readonly SolidColorBrush CardActiveHoverBorderBrush = CreateFrozenBrush(Color.FromArgb(0xBF, 0x60, 0xCD, 0xFF));
    private static readonly SolidColorBrush PreviewSurfaceBrush = CreateFrozenBrush(Color.FromRgb(0x14, 0x18, 0x20));
    private static readonly SolidColorBrush PreviewBorderBrush = CreateFrozenBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush PlaceholderSurfaceBrush = CreateFrozenBrush(Color.FromRgb(0x17, 0x1B, 0x24));
    private static readonly SolidColorBrush MinimizedBadgeBackgroundBrush = CreateFrozenBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush MinimizedBadgeBorderBrush = CreateFrozenBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush HoverRowBrush = CreateFrozenBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush ActiveRowBrush = CreateFrozenBrush(Color.FromArgb(0x33, 0x60, 0xCD, 0xFF));
    private static readonly SolidColorBrush FallbackGlyphBrush = CreateFrozenBrush(Color.FromRgb(0x9C, 0xA8, 0xBA));
    private static readonly Geometry FallbackWindowGeometry = CreateFrozenGeometry(
        "M 2,3 H 14 A 1,1 0 0 1 15,4 V 12 A 1,1 0 0 1 14,13 H 2 A 1,1 0 0 1 1,12 V 4 A 1,1 0 0 1 2,3 Z M 1,6 H 15");

    private sealed class ThumbnailCardEntry
    {
        public required RunningWindowInfo WindowInfo { get; init; }
        public required Border CardBorder { get; init; }
        public required Border PreviewFrame { get; init; }
        public required Grid PlaceholderOverlay { get; init; }
        public required TextBlock PlaceholderStatusText { get; init; }
        public required ScaleTransform CardScale { get; init; }
        public nint ThumbnailHandle { get; set; }
    }

    private string _appName;
    private List<RunningWindowInfo> _windows;
    private readonly List<ThumbnailCardEntry> _cardEntries = [];
    private bool _enableThumbnailPreview;
    private readonly ShellIconService? _shellIconService;
    private readonly Action<nint> _onActivate;
    private readonly Action<nint> _onClose;
    private Action<WindowListPopup>? _onRepositionRequested;
    private readonly DwmThumbnailService _thumbnailService = new();
    private CancellationTokenSource _iconLoadCts = new();
    private int _targetGeneration;
    private bool _thumbnailsInitialized;
    private bool _thumbnailSyncScheduled;
    private bool _closing;

    public event EventHandler? PointerEntered;
    public event EventHandler? PointerLeft;
    public event EventHandler<nint>? ThumbnailPeekStarted;
    public event EventHandler? ThumbnailPeekEnded;
    public event EventHandler? ThumbnailPeekCanceled;

    public bool IsPointerOverPopup => !_closing && IsVisible && IsMouseOver;
    public int ActiveThumbnailCount => _thumbnailService.ActiveThumbnailCount;

    public WindowListPopup(
        string appName,
        IReadOnlyList<RunningWindowInfo> windows,
        Action<nint> onActivate,
        Action<nint> onClose,
        bool enableThumbnailPreview = true,
        ShellIconService? shellIconService = null,
        double? maxContentDipWidth = null,
        Action<WindowListPopup>? onRepositionRequested = null)
    {
        InitializeComponent();

        _appName = appName;
        _windows = [.. windows];
        _enableThumbnailPreview = enableThumbnailPreview;
        _shellIconService = shellIconService;
        _onActivate = onActivate;
        _onClose = onClose;
        _onRepositionRequested = onRepositionRequested;

        ConfigureModeLayout(maxContentDipWidth);
        UpdateHeaderTitle();
        PopulateWindowItems();

        SourceInitialized += OnPopupSourceInitialized;
        Loaded += OnPopupLoaded;
        ContentRendered += OnPopupContentRendered;
        SizeChanged += OnPopupGeometryChanged;
        LocationChanged += OnPopupGeometryChanged;
        IsVisibleChanged += OnPopupIsVisibleChanged;
        MouseEnter += (_, _) =>
        {
            if (!_closing)
                PointerEntered?.Invoke(this, EventArgs.Empty);
        };
        MouseLeave += (_, _) =>
        {
            if (!_closing)
            {
                RaiseThumbnailPeekCanceled();
                PointerLeft?.Invoke(this, EventArgs.Empty);
            }
        };
        Closing += OnPopupClosing;
    }

    /// <summary>
    /// Smoothly switches this open preview popup to a different running application without
    /// destroying and recreating the popup window. Unregisters all previous DWM thumbnail
    /// handles immediately before attaching thumbnails for the new target.
    /// </summary>
    public void UpdateTarget(
        string appName,
        IReadOnlyList<RunningWindowInfo> windows,
        bool enableThumbnailPreview,
        double? maxContentDipWidth = null,
        Action<WindowListPopup>? onRepositionRequested = null)
    {
        if (_closing)
            return;

        _targetGeneration++;
        _thumbnailSyncScheduled = false;

        // Always unregister every previous DWM thumbnail handle before rebuilding cards.
        ReleaseAllThumbnails();

        foreach (var entry in _cardEntries)
        {
            entry.CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            entry.CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }

        var oldCts = _iconLoadCts;
        _iconLoadCts = new CancellationTokenSource();
        try { oldCts.Cancel(); } catch { }
        try { oldCts.Dispose(); } catch { }

        _appName = appName;
        _windows = [.. windows];
        _enableThumbnailPreview = enableThumbnailPreview;
        _onRepositionRequested = onRepositionRequested;

        ThumbnailScrollViewer.ScrollToHorizontalOffset(0);
        CompactListScrollViewer.ScrollToVerticalOffset(0);

        ConfigureModeLayout(maxContentDipWidth);
        UpdateHeaderTitle();
        PopulateWindowItems();

        UpdateLayout();
        _onRepositionRequested?.Invoke(this);

        if (_enableThumbnailPreview && IsLoaded && IsVisible)
            ScheduleThumbnailSync();
    }

    private void ConfigureModeLayout(double? maxContentDipWidth)
    {
        if (_enableThumbnailPreview)
        {
            ThumbnailScrollViewer.Visibility = Visibility.Visible;
            CompactListScrollViewer.Visibility = Visibility.Collapsed;

            var fourCardsWidth = MaxVisibleCardsWithoutScroll * (CardWidth + CardMargin * 2);
            var clampedStripWidth = maxContentDipWidth.HasValue && double.IsFinite(maxContentDipWidth.Value)
                ? Math.Max(CardWidth + CardMargin * 2, Math.Min(fourCardsWidth, maxContentDipWidth.Value))
                : fourCardsWidth;

            ThumbnailScrollViewer.MaxWidth = clampedStripWidth;
            PopupCardBorder.MinWidth = CardWidth + 28;
            PopupCardBorder.MaxWidth = double.PositiveInfinity;
            PopupCardBorder.Padding = new Thickness(10, 9, 10, 9);
        }
        else
        {
            ThumbnailScrollViewer.Visibility = Visibility.Collapsed;
            CompactListScrollViewer.Visibility = Visibility.Visible;

            PopupCardBorder.MinWidth = 248;
            PopupCardBorder.MaxWidth = 368;
            PopupCardBorder.Padding = new Thickness(8);
        }
    }

    private void UpdateHeaderTitle()
    {
        AppHeaderText.Text = _windows.Count > 1
            ? $"{_appName}（{_windows.Count} 个窗口）"
            : _appName;
    }

    private void PopulateWindowItems()
    {
        ThumbnailCardsPanel.Children.Clear();
        WindowsListPanel.Children.Clear();
        _cardEntries.Clear();

        if (_enableThumbnailPreview)
        {
            foreach (var win in _windows)
            {
                var entry = BuildThumbnailCard(win);
                _cardEntries.Add(entry);
                ThumbnailCardsPanel.Children.Add(entry.CardBorder);
            }
        }
        else
        {
            foreach (var win in _windows)
                WindowsListPanel.Children.Add(BuildCompactRow(win));
        }
    }

    private ThumbnailCardEntry BuildThumbnailCard(RunningWindowInfo win)
    {
        var scaleTransform = new ScaleTransform(1.0, 1.0);
        var card = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            Margin = new Thickness(CardMargin),
            Padding = new Thickness(7, 2, 7, 4),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Background = win.IsActive ? CardActiveBackgroundBrush : CardBackgroundBrush,
            BorderBrush = win.IsActive ? CardActiveBorderBrush : CardBorderBrush,
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = scaleTransform,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        var layoutGrid = new Grid();
        layoutGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CardTopBarHeight) });
        layoutGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2) });
        layoutGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(PreviewHeight) });

        // Top bar (height 26px): small app icon + single-line ellipsis title + vector X close button
        var topBar = new Grid
        {
            Height = CardTopBarHeight,
            VerticalAlignment = VerticalAlignment.Center
        };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var smallIconHost = new ContentControl
        {
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Focusable = false,
            IsTabStop = false
        };
        Grid.SetColumn(smallIconHost, 0);

        var titleText = new TextBlock
        {
            Text = win.Title,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = HighContrastTextBrush,
            Margin = new Thickness(6, 0, 4, 0),
            ToolTip = win.Title
        };
        Grid.SetColumn(titleText, 1);

        var closeBtn = new Button
        {
            Style = (Style)FindResource("PopupCloseButtonStyle"),
            ToolTip = GetLocalizedString("StrPopupCloseWindowTooltip", "关闭此窗口"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(closeBtn, 2);

        topBar.Children.Add(smallIconHost);
        topBar.Children.Add(titleText);
        topBar.Children.Add(closeBtn);
        Grid.SetRow(topBar, 0);

        // Preview area (170x100, CornerRadius 8)
        var previewFrame = new Border
        {
            Width = PreviewWidth,
            Height = PreviewHeight,
            CornerRadius = new CornerRadius(8),
            Background = PreviewSurfaceBrush,
            BorderBrush = PreviewBorderBrush,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            SnapsToDevicePixels = true
        };

        var largeIconHost = new ContentControl
        {
            Width = 36,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            IsTabStop = false
        };

        var statusText = new TextBlock
        {
            Text = GetLocalizedString(
                win.IsMinimized ? "StrPopupWindowMinimized" : "StrPopupPreviewUnavailable",
                win.IsMinimized ? "已最小化" : "无法预览"),
            FontSize = 10.5,
            Foreground = SubtleTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var statusBadge = new Border
        {
            Margin = new Thickness(0, 7, 0, 0),
            Padding = new Thickness(8, 2, 8, 2),
            CornerRadius = new CornerRadius(6),
            Background = MinimizedBadgeBackgroundBrush,
            BorderBrush = MinimizedBadgeBorderBrush,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = statusText
        };

        var placeholderStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        placeholderStack.Children.Add(largeIconHost);
        placeholderStack.Children.Add(statusBadge);

        var placeholderOverlay = new Grid
        {
            Background = PlaceholderSurfaceBrush
        };
        placeholderOverlay.Children.Add(placeholderStack);

        previewFrame.Child = placeholderOverlay;
        Grid.SetRow(previewFrame, 2);

        layoutGrid.Children.Add(topBar);
        layoutGrid.Children.Add(previewFrame);
        card.Child = layoutGrid;

        BindWindowIconsAsync(win, smallIconHost, largeIconHost);

        var entry = new ThumbnailCardEntry
        {
            WindowInfo = win,
            CardBorder = card,
            PreviewFrame = previewFrame,
            PlaceholderOverlay = placeholderOverlay,
            PlaceholderStatusText = statusText,
            CardScale = scaleTransform
        };

        var pointerPressedOnCard = false;

        closeBtn.Click += (_, e) =>
        {
            e.Handled = true;
            pointerPressedOnCard = false;
            RaiseThumbnailPeekCanceled();
            HandleCloseWindowClicked(win.Handle, entry);
        };

        card.MouseEnter += (_, _) =>
        {
            card.Background = win.IsActive ? CardActiveHoverBackgroundBrush : CardHoverBackgroundBrush;
            card.BorderBrush = win.IsActive ? CardActiveHoverBorderBrush : CardHoverBorderBrush;
            AnimateCardScale(entry, CardHoverScale);
            RaiseThumbnailPeekStarted(win.Handle);
        };

        card.MouseLeave += (_, _) =>
        {
            pointerPressedOnCard = false;
            card.Background = win.IsActive ? CardActiveBackgroundBrush : CardBackgroundBrush;
            card.BorderBrush = win.IsActive ? CardActiveBorderBrush : CardBorderBrush;
            AnimateCardScale(entry, 1.0);
            RaiseThumbnailPeekEnded();
        };

        card.MouseLeftButtonDown += (_, _) =>
        {
            pointerPressedOnCard = !closeBtn.IsMouseOver;
            RaiseThumbnailPeekCanceled();
        };

        card.MouseLeftButtonUp += (_, _) =>
        {
            if (!pointerPressedOnCard || closeBtn.IsMouseOver)
            {
                pointerPressedOnCard = false;
                return;
            }

            pointerPressedOnCard = false;
            _onActivate(win.Handle);
            SafeClose();
        };

        return entry;
    }

    private Border BuildCompactRow(RunningWindowInfo win)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(8, 6, 6, 6),
            Margin = new Thickness(0, 1, 0, 1),
            Background = win.IsActive ? ActiveRowBrush : Brushes.Transparent,
            Cursor = Cursors.Hand
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var smallIconHost = new ContentControl
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Focusable = false,
            IsTabStop = false
        };
        Grid.SetColumn(smallIconHost, 0);

        var title = new TextBlock
        {
            Text = win.Title,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = HighContrastTextBrush,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = win.Title
        };
        Grid.SetColumn(title, 1);

        var closeBtn = new Button
        {
            Style = (Style)FindResource("PopupCloseButtonStyle"),
            ToolTip = GetLocalizedString("StrPopupCloseWindowTooltip", "关闭此窗口"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(closeBtn, 2);

        grid.Children.Add(smallIconHost);
        grid.Children.Add(title);
        grid.Children.Add(closeBtn);
        row.Child = grid;

        BindWindowIconsAsync(win, smallIconHost, largeIconHost: null);

        var pointerPressedOnRow = false;

        closeBtn.Click += (_, e) =>
        {
            e.Handled = true;
            pointerPressedOnRow = false;
            RaiseThumbnailPeekCanceled();
            HandleCloseWindowClicked(win.Handle, thumbnailEntry: null, compactRow: row);
        };

        row.MouseEnter += (_, _) =>
        {
            if (!win.IsActive)
                row.Background = HoverRowBrush;
            RaiseThumbnailPeekStarted(win.Handle);
        };
        row.MouseLeave += (_, _) =>
        {
            pointerPressedOnRow = false;
            if (!win.IsActive)
                row.Background = Brushes.Transparent;
            RaiseThumbnailPeekEnded();
        };
        row.MouseLeftButtonDown += (_, _) =>
        {
            pointerPressedOnRow = !closeBtn.IsMouseOver;
            RaiseThumbnailPeekCanceled();
        };
        row.MouseLeftButtonUp += (_, _) =>
        {
            if (!pointerPressedOnRow || closeBtn.IsMouseOver)
            {
                pointerPressedOnRow = false;
                return;
            }

            pointerPressedOnRow = false;
            _onActivate(win.Handle);
            SafeClose();
        };

        return row;
    }

    private void HandleCloseWindowClicked(
        nint hwnd,
        ThumbnailCardEntry? thumbnailEntry,
        Border? compactRow = null)
    {
        if (_closing)
            return;

        if (thumbnailEntry is not null && thumbnailEntry.ThumbnailHandle != 0)
        {
            _thumbnailService.Unregister(thumbnailEntry.ThumbnailHandle);
            thumbnailEntry.ThumbnailHandle = 0;
        }

        _onClose(hwnd);

        var idx = _windows.FindIndex(w => w.Handle == hwnd);
        if (idx >= 0)
            _windows.RemoveAt(idx);

        if (thumbnailEntry is not null)
        {
            _cardEntries.Remove(thumbnailEntry);
            ThumbnailCardsPanel.Children.Remove(thumbnailEntry.CardBorder);
        }
        else if (compactRow is not null)
        {
            WindowsListPanel.Children.Remove(compactRow);
        }

        if (_windows.Count == 0)
        {
            SafeClose();
            return;
        }

        UpdateHeaderTitle();
        UpdateLayout();
        _onRepositionRequested?.Invoke(this);

        if (_enableThumbnailPreview)
            ScheduleThumbnailSync();
    }

    private void RaiseThumbnailPeekStarted(nint windowHandle)
    {
        if (!_closing)
            ThumbnailPeekStarted?.Invoke(this, windowHandle);
    }

    private void RaiseThumbnailPeekEnded()
    {
        if (!_closing)
            ThumbnailPeekEnded?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseThumbnailPeekCanceled()
    {
        if (!_closing)
            ThumbnailPeekCanceled?.Invoke(this, EventArgs.Empty);
    }

    private void AnimateCardScale(ThumbnailCardEntry entry, double targetScale)
    {
        var generation = _targetGeneration;
        var animX = new DoubleAnimation(targetScale, TimeSpan.FromMilliseconds(105))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var animY = new DoubleAnimation(targetScale, TimeSpan.FromMilliseconds(105))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        // Attach CurrentTimeInvalidated to a single clock so DWM thumbnail sync runs once per frame, not twice.
        if (entry.ThumbnailHandle != 0)
        {
            animX.CurrentTimeInvalidated += (_, _) =>
            {
                if (generation == _targetGeneration && !_closing && IsVisible && entry.ThumbnailHandle != 0)
                    SyncSingleThumbnail(entry);
            };
        }

        entry.CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        entry.CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
    }

    private void BindWindowIconsAsync(
        RunningWindowInfo win,
        ContentControl smallIconHost,
        ContentControl? largeIconHost)
    {
        smallIconHost.Content = CreateFallbackWindowIcon(14);
        if (largeIconHost is not null)
            largeIconHost.Content = CreateFallbackWindowIcon(30);

        if (_shellIconService is null)
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var effectiveDpi = Math.Max(dpi.DpiScaleX, dpi.DpiScaleY);
        var requestPx = ShellIconService.ComputePhysicalIconPixels(largeIconHost is not null ? 36 : 16, effectiveDpi);
        if (_shellIconService.TryGetCachedIconForWindow(win.Handle, win.ExecutablePath, requestPx, out var cached, win.AppUserModelId) &&
            cached is not null)
        {
            ApplyBitmapToIconHosts(cached, smallIconHost, largeIconHost);
            return;
        }

        var generation = _targetGeneration;
        var ct = _iconLoadCts.Token;
        _ = Task.Run(async () =>
        {
            BitmapSource? loaded = null;
            try
            {
                loaded = await _shellIconService
                    .GetIconForWindowAsync(win.Handle, win.ExecutablePath, requestPx, win.AppUserModelId, ct)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Ignore cancelled or inaccessible window icon
            }

            if (loaded is null || ct.IsCancellationRequested || _closing)
                return;

            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (generation != _targetGeneration || _closing || ct.IsCancellationRequested)
                    return;
                ApplyBitmapToIconHosts(loaded, smallIconHost, largeIconHost);
            });
        }, ct);
    }

    private static void ApplyBitmapToIconHosts(
        BitmapSource bitmap,
        ContentControl smallIconHost,
        ContentControl? largeIconHost)
    {
        smallIconHost.Content = CreateIconImage(bitmap, 16);
        if (largeIconHost is not null)
            largeIconHost.Content = CreateIconImage(bitmap, 36);
    }

    private static Image CreateIconImage(BitmapSource bitmap, double size)
    {
        var img = new Image
        {
            Source = bitmap,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    private static Path CreateFallbackWindowIcon(double size)
    {
        return new Path
        {
            Data = FallbackWindowGeometry,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Stroke = FallbackGlyphBrush,
            StrokeThickness = 1.2,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private static Geometry CreateFrozenGeometry(string pathData)
    {
        var geometry = Geometry.Parse(pathData);
        if (geometry.CanFreeze)
            geometry.Freeze();
        return geometry;
    }

    private void OnPopupSourceInitialized(object? sender, EventArgs e)
    {
        if (_closing)
            return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0)
            DwmPeekService.TryExcludeWindowFromPeek(hwnd);
    }

    private void OnPopupLoaded(object sender, RoutedEventArgs e)
    {
        if (_closing)
            return;

        _onRepositionRequested?.Invoke(this);

        if (_enableThumbnailPreview)
            ScheduleThumbnailSync();
    }

    private void OnPopupContentRendered(object? sender, EventArgs e)
    {
        if (_closing)
            return;

        _onRepositionRequested?.Invoke(this);

        if (_enableThumbnailPreview)
            SyncAllThumbnails();
    }

    private void OnPopupGeometryChanged(object? sender, EventArgs e)
    {
        if (_closing || !IsLoaded || !IsVisible)
            return;

        if (_enableThumbnailPreview)
            ScheduleThumbnailSync();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_closing || !IsLoaded || !IsVisible)
            return;

        _onRepositionRequested?.Invoke(this);
        if (_enableThumbnailPreview)
            ScheduleThumbnailSync();
    }

    private void OnThumbnailStripPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (ThumbnailScrollViewer.ScrollableWidth <= 0)
            return;

        var targetOffset = ThumbnailScrollViewer.HorizontalOffset - e.Delta * 0.65;
        ThumbnailScrollViewer.ScrollToHorizontalOffset(
            Math.Clamp(targetOffset, 0, ThumbnailScrollViewer.ScrollableWidth));
        e.Handled = true;
    }

    private void OnThumbnailStripScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_closing || !_enableThumbnailPreview || !IsLoaded || !IsVisible)
            return;

        if (Math.Abs(e.HorizontalChange) > 0.01 || Math.Abs(e.ViewportWidthChange) > 0.01)
            SyncAllThumbnails();
    }

    private void ScheduleThumbnailSync()
    {
        if (_closing || !_enableThumbnailPreview || _thumbnailSyncScheduled)
            return;

        var generation = _targetGeneration;
        _thumbnailSyncScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _thumbnailSyncScheduled = false;
            if (generation == _targetGeneration && !_closing && IsLoaded && IsVisible)
                SyncAllThumbnails();
        });
    }

    public void SyncAllThumbnails()
    {
        if (_closing || !_enableThumbnailPreview || !IsLoaded || !IsVisible)
            return;

        if (!_thumbnailsInitialized)
        {
            _thumbnailsInitialized = true;
            foreach (var entry in _cardEntries)
                TryAttachThumbnail(entry);
        }

        foreach (var entry in _cardEntries)
            SyncSingleThumbnail(entry);
    }

    private void TryAttachThumbnail(ThumbnailCardEntry entry)
    {
        if (entry.ThumbnailHandle != 0)
        {
            _thumbnailService.Unregister(entry.ThumbnailHandle);
            entry.ThumbnailHandle = 0;
        }

        var sourceHwnd = entry.WindowInfo.Handle;
        if (entry.WindowInfo.IsMinimized || DwmThumbnailService.IsWindowMinimized(sourceHwnd))
        {
            ShowPlaceholder(entry, isMinimized: true);
            return;
        }

        if (_thumbnailService.TryRegister(this, sourceHwnd, out var handle))
        {
            entry.ThumbnailHandle = handle;
            entry.PlaceholderOverlay.Visibility = Visibility.Collapsed;
        }
        else
        {
            entry.ThumbnailHandle = 0;
            ShowPlaceholder(entry, isMinimized: DwmThumbnailService.IsWindowMinimized(sourceHwnd));
        }
    }

    private void SyncSingleThumbnail(ThumbnailCardEntry entry)
    {
        if (entry.ThumbnailHandle == 0)
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var borderInsetPx = Math.Max(1, (int)Math.Round(Math.Max(dpi.DpiScaleX, dpi.DpiScaleY)));

        var updated = _thumbnailService.UpdateThumbnailForElement(
            entry.ThumbnailHandle,
            this,
            entry.PreviewFrame,
            clipContainer: ThumbnailScrollViewer,
            insetPx: borderInsetPx,
            opacity: 255,
            visible: true);

        if (!updated)
        {
            _thumbnailService.Unregister(entry.ThumbnailHandle);
            entry.ThumbnailHandle = 0;
            ShowPlaceholder(entry, isMinimized: DwmThumbnailService.IsWindowMinimized(entry.WindowInfo.Handle));
        }
    }

    private void ShowPlaceholder(ThumbnailCardEntry entry, bool isMinimized)
    {
        entry.PlaceholderStatusText.Text = GetLocalizedString(
            isMinimized ? "StrPopupWindowMinimized" : "StrPopupPreviewUnavailable",
            isMinimized ? "已最小化" : "无法预览");
        entry.PlaceholderOverlay.Visibility = Visibility.Visible;
    }

    private void ReleaseAllThumbnails()
    {
        _thumbnailsInitialized = false;
        foreach (var entry in _cardEntries)
            entry.ThumbnailHandle = 0;
        _thumbnailService.UnregisterAll();
    }

    private void OnPopupIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
        {
            RaiseThumbnailPeekCanceled();
            ReleaseAllThumbnails();
        }
    }

    private void OnPopupClosing(object? sender, CancelEventArgs e)
    {
        _closing = true;
        ThumbnailPeekCanceled?.Invoke(this, EventArgs.Empty);
        ReleaseAllThumbnails();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        SourceInitialized -= OnPopupSourceInitialized;
        Loaded -= OnPopupLoaded;
        ContentRendered -= OnPopupContentRendered;
        SizeChanged -= OnPopupGeometryChanged;
        LocationChanged -= OnPopupGeometryChanged;
        IsVisibleChanged -= OnPopupIsVisibleChanged;
        Closing -= OnPopupClosing;

        foreach (var entry in _cardEntries)
        {
            entry.CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            entry.CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }

        try { _iconLoadCts.Cancel(); } catch { }
        try { _iconLoadCts.Dispose(); } catch { }
        ReleaseAllThumbnails();
        _thumbnailService.Dispose();
        ThumbnailCardsPanel.Children.Clear();
        WindowsListPanel.Children.Clear();
        _cardEntries.Clear();
        _windows.Clear();
        _onRepositionRequested = null;
        PointerEntered = null;
        PointerLeft = null;
        ThumbnailPeekStarted = null;
        ThumbnailPeekEnded = null;
        ThumbnailPeekCanceled = null;
        base.OnClosed(e);
    }

    private static string GetLocalizedString(string resourceKey, string fallback)
    {
        if (Application.Current?.TryFindResource(resourceKey) is string localized &&
            !string.IsNullOrWhiteSpace(localized))
        {
            return localized;
        }

        return fallback;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public void Dismiss() => SafeClose();

    public bool TryGetCardPhysicalRect(out PhysicalRect rect)
    {
        if (PopupCardBorder.IsVisible &&
            PopupCardBorder.ActualWidth > 0 &&
            PopupCardBorder.ActualHeight > 0 &&
            PresentationSource.FromVisual(PopupCardBorder) is not null)
        {
            try
            {
                var topLeft = PopupCardBorder.PointToScreen(new Point(0, 0));
                var bottomRight = PopupCardBorder.PointToScreen(new Point(PopupCardBorder.ActualWidth, PopupCardBorder.ActualHeight));
                var left = (int)Math.Floor(Math.Min(topLeft.X, bottomRight.X));
                var top = (int)Math.Floor(Math.Min(topLeft.Y, bottomRight.Y));
                var right = (int)Math.Ceiling(Math.Max(topLeft.X, bottomRight.X));
                var bottom = (int)Math.Ceiling(Math.Max(topLeft.Y, bottomRight.Y));
                if (right > left && bottom > top)
                {
                    rect = new PhysicalRect(left, top, right, bottom);
                    return true;
                }
            }
            catch
            {
                // Fall back to Win32 GetWindowRect below
            }
        }

        return DisplayMonitorService.TryGetWindowPhysicalRect(this, out rect);
    }

    private void OnPopupPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            SafeClose();
        }
    }

    private void OnPopupDeactivated(object? sender, EventArgs e) => SafeClose();

    private void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        ReleaseAllThumbnails();
        try { Close(); } catch { }
    }
}
