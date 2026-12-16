using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DeskGrid.App.Helpers;
using DeskGrid.Core.Abstractions;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Views;

public partial class NotificationToastWindow : Window
{
    public const int DefaultDisplayDurationMs = 3500;

    private sealed class ToastBrushSet
    {
        public required Brush ShadowBg { get; init; }
        public required Brush SheenBg { get; init; }
        public required Brush BorderBrush { get; init; }
        public required Brush MessageFg { get; init; }
        public required Brush DividerBg { get; init; }
        public required Brush UndoBg { get; init; }
        public required Brush UndoFg { get; init; }
    }

    private static readonly ToastBrushSet DarkBrushes = new()
    {
        ShadowBg = CreateFrozenBrush(Color.FromArgb(0xEC, 0x1A, 0x1E, 0x28)),
        SheenBg = CreateSheenBrush(
            Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF),
            Color.FromArgb(0x04, 0xFF, 0xFF, 0xFF)),
        BorderBrush = CreateFrozenBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
        MessageFg = CreateFrozenBrush(Color.FromRgb(0xF8, 0xFA, 0xFC)),
        DividerBg = CreateFrozenBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
        UndoBg = CreateFrozenBrush(Color.FromArgb(0x28, 0x6C, 0xD4, 0xFF)),
        UndoFg = CreateFrozenBrush(Color.FromRgb(0x8E, 0xDC, 0xFF))
    };

    private static readonly ToastBrushSet LightBrushes = new()
    {
        ShadowBg = CreateFrozenBrush(Color.FromArgb(0xF5, 0xFA, 0xFC, 0xFF)),
        SheenBg = CreateSheenBrush(
            Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF),
            Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)),
        BorderBrush = CreateFrozenBrush(Color.FromArgb(0x24, 0x0F, 0x17, 0x2A)),
        MessageFg = CreateFrozenBrush(Color.FromRgb(0x0F, 0x17, 0x2A)),
        DividerBg = CreateFrozenBrush(Color.FromArgb(0x1E, 0x0F, 0x17, 0x2A)),
        UndoBg = CreateFrozenBrush(Color.FromArgb(0x1E, 0x0A, 0x84, 0xFF)),
        UndoFg = CreateFrozenBrush(Color.FromRgb(0x07, 0x62, 0xC8))
    };

    private readonly AppConfig _appConfig;
    private readonly IWindowTracker? _windowTracker;
    private readonly Action _onUndo;
    private readonly DispatcherTimer _autoDismissTimer;
    private nint _registeredHwnd;
    private bool _isClosing;
    private bool _undoInvoked;

    public NotificationToastWindow(
        string fileName,
        string boxTitle,
        AppConfig appConfig,
        Action onUndo,
        IWindowTracker? windowTracker = null)
    {
        _appConfig = appConfig ?? throw new ArgumentNullException(nameof(appConfig));
        _onUndo = onUndo ?? throw new ArgumentNullException(nameof(onUndo));
        _windowTracker = windowTracker;

        InitializeComponent();

        var fmt = GetLocalizedString("StrToastInboxAddedFormat", "✨ 已将「{0}」放入「{1}」");
        MessageText.Text = string.Format(fmt, fileName, boxTitle);
        ApplyThemeVisuals();

        _autoDismissTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(DefaultDisplayDurationMs)
        };
        _autoDismissTimer.Tick += OnAutoDismissTimerTick;

        SourceInitialized += OnToastSourceInitialized;
        Loaded += OnToastLoaded;
        SizeChanged += OnToastSizeChanged;
        Closed += OnToastClosed;
    }

    private void OnAutoDismissTimerTick(object? sender, EventArgs e)
    {
        _autoDismissTimer.Stop();
        DismissWithFade();
    }

    private void OnToastSizeChanged(object sender, SizeChangedEventArgs e) => RepositionBottomRight();

    private void OnToastSourceInitialized(object? sender, EventArgs e)
    {
        DesktopHostService.ConfigureNoActivateToastWindow(this);
        _registeredHwnd = new WindowInteropHelper(this).Handle;
        if (_registeredHwnd != 0)
            _windowTracker?.RegisterExcludedWindow(_registeredHwnd);
    }

    private void OnToastLoaded(object sender, RoutedEventArgs e)
    {
        RepositionBottomRight();
        PlayEntranceAnimation();
        _autoDismissTimer.Start();
    }

    private void ApplyThemeVisuals()
    {
        var palette = ThemePalette.IsDarkMode(_appConfig.Appearance.Theme) ? DarkBrushes : LightBrushes;
        CapsuleShadowBackdrop.Background = palette.ShadowBg;
        CapsuleSheenOverlay.Background = palette.SheenBg;
        CapsuleBorder.BorderBrush = palette.BorderBrush;
        MessageText.Foreground = palette.MessageFg;
        ActionDivider.Background = palette.DividerBg;
        UndoButton.Background = palette.UndoBg;
        UndoButton.Foreground = palette.UndoFg;
    }

    private void RepositionBottomRight()
    {
        var wa = SystemParameters.WorkArea;
        if (!double.IsFinite(wa.Width) || wa.Width <= 0 || !double.IsFinite(wa.Height) || wa.Height <= 0)
            return;

        var width = ActualWidth > 0 ? ActualWidth : 340.0;
        var height = ActualHeight > 0 ? ActualHeight : 66.0;

        var isDockVisible = _appConfig.ShowDock && _appConfig.Dock.Enabled;
        var (left, top) = ToastPositionCalculator.CalculateBottomRightPosition(
            new RectBounds(wa.Left, wa.Top, wa.Width, wa.Height),
            width,
            height,
            isDockVisible,
            _appConfig.Dock.DockEdge,
            _appConfig.Dock.DockScale);

        Left = left;
        Top = top;
    }

    private void PlayEntranceAnimation()
    {
        var fadeIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slideUp = new DoubleAnimation(10.0, 0.0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        ToastRootGrid.BeginAnimation(OpacityProperty, fadeIn);
        ToastSlideTransform.BeginAnimation(TranslateTransform.YProperty, slideUp);
    }

    public void DismissWithFade()
    {
        if (_isClosing)
            return;

        _isClosing = true;
        _autoDismissTimer.Stop();

        var fadeOut = new DoubleAnimation(ToastRootGrid.Opacity, 0.0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) =>
        {
            try { Close(); } catch { }
        };
        ToastRootGrid.BeginAnimation(OpacityProperty, fadeOut);
    }

    private void OnUndoClick(object sender, RoutedEventArgs e)
    {
        if (_undoInvoked)
            return;

        _undoInvoked = true;
        _autoDismissTimer.Stop();

        try { _onUndo(); } catch { }
        DismissWithFade();
    }

    private void OnToastMouseEnter(object sender, MouseEventArgs e)
    {
        if (!_isClosing)
            _autoDismissTimer.Stop();
    }

    private void OnToastMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isClosing)
        {
            _autoDismissTimer.Stop();
            _autoDismissTimer.Start();
        }
    }

    private void OnToastClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _autoDismissTimer.Stop();
        _autoDismissTimer.Tick -= OnAutoDismissTimerTick;
        SourceInitialized -= OnToastSourceInitialized;
        Loaded -= OnToastLoaded;
        SizeChanged -= OnToastSizeChanged;
        Closed -= OnToastClosed;
        ToastRootGrid.BeginAnimation(OpacityProperty, null);
        ToastSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        if (_registeredHwnd != 0)
        {
            _windowTracker?.UnregisterExcludedWindow(_registeredHwnd);
            _registeredHwnd = 0;
        }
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

    private static LinearGradientBrush CreateSheenBrush(Color top, Color bottom)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.1, 0.0),
            EndPoint = new Point(0.9, 1.0)
        };
        brush.GradientStops.Add(new GradientStop(top, 0.0));
        brush.GradientStops.Add(new GradientStop(bottom, 1.0));
        brush.Freeze();
        return brush;
    }
}
