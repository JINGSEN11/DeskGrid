using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace DeskGrid.App.Controls;

/// <summary>
/// Minimalist thumb-free rounded capsule slider (Pill Slider) for ControlCenterWindow
/// volume and brightness controls. Uses a crisp RectangleGeometry clip so the active fill bar
/// follows the rounded pill boundary without any circular thumb or VisualBrush rasterization blur.
/// </summary>
public sealed class PillSlider : RangeBase
{
    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(
            nameof(CornerRadius),
            typeof(double),
            typeof(PillSlider),
            new PropertyMetadata(10.0, OnVisualPropertyChanged));

    public static readonly DependencyProperty TrackBrushProperty =
        DependencyProperty.Register(
            nameof(TrackBrush),
            typeof(Brush),
            typeof(PillSlider),
            new PropertyMetadata(null));

    public static readonly DependencyProperty TrackBorderBrushProperty =
        DependencyProperty.Register(
            nameof(TrackBorderBrush),
            typeof(Brush),
            typeof(PillSlider),
            new PropertyMetadata(null));

    public static readonly DependencyProperty FillBrushProperty =
        DependencyProperty.Register(
            nameof(FillBrush),
            typeof(Brush),
            typeof(PillSlider),
            new PropertyMetadata(null));

    public static readonly DependencyProperty FillEdgeGlowBrushProperty =
        DependencyProperty.Register(
            nameof(FillEdgeGlowBrush),
            typeof(Brush),
            typeof(PillSlider),
            new PropertyMetadata(null));

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush? TrackBorderBrush
    {
        get => (Brush?)GetValue(TrackBorderBrushProperty);
        set => SetValue(TrackBorderBrushProperty, value);
    }

    public Brush? FillBrush
    {
        get => (Brush?)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public Brush? FillEdgeGlowBrush
    {
        get => (Brush?)GetValue(FillEdgeGlowBrushProperty);
        set => SetValue(FillEdgeGlowBrushProperty, value);
    }

    public event EventHandler<double>? UserValueChanged;

    private Border? _clipHost;
    private Border? _fillBar;
    private bool _isDragging;
    private double _lastClipWidth = -1;
    private double _lastClipHeight = -1;
    private double _lastClipRadius = -1;

    static PillSlider()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(PillSlider),
            new FrameworkPropertyMetadata(typeof(PillSlider)));
        MinimumProperty.OverrideMetadata(typeof(PillSlider), new FrameworkPropertyMetadata(0.0));
        MaximumProperty.OverrideMetadata(typeof(PillSlider), new FrameworkPropertyMetadata(100.0));
    }

    public PillSlider()
    {
        Cursor = Cursors.Hand;
        Focusable = true;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        SizeChanged += (_, _) => UpdateFillGeometry();
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _clipHost = GetTemplateChild("PART_ClipHost") as Border;
        _fillBar = GetTemplateChild("PART_FillBar") as Border;
        UpdateFillGeometry();
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        UpdateFillGeometry();
    }

    protected override void OnMinimumChanged(double oldMinimum, double newMinimum)
    {
        base.OnMinimumChanged(oldMinimum, newMinimum);
        UpdateFillGeometry();
    }

    protected override void OnMaximumChanged(double oldMaximum, double newMaximum)
    {
        base.OnMaximumChanged(oldMaximum, newMaximum);
        UpdateFillGeometry();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsEnabled)
            return;

        Focus();
        _isDragging = true;
        CaptureMouse();
        UpdateValueFromPoint(e.GetPosition(this), notifyUser: true);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_isDragging || !IsEnabled)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndDrag();
            return;
        }

        UpdateValueFromPoint(e.GetPosition(this), notifyUser: true);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_isDragging)
        {
            UpdateValueFromPoint(e.GetPosition(this), notifyUser: true);
            EndDrag();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _isDragging = false;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!IsEnabled || e.Delta == 0)
            return;

        var step = Math.Max(1.0, (Maximum - Minimum) * 0.04);
        var next = Math.Clamp(Value + (e.Delta > 0 ? step : -step), Minimum, Maximum);
        if (Math.Abs(next - Value) > 0.001)
        {
            Value = next;
            UserValueChanged?.Invoke(this, next);
        }
        e.Handled = true;
    }

    private void EndDrag()
    {
        _isDragging = false;
        if (IsMouseCaptured)
            ReleaseMouseCapture();
    }

    private void UpdateValueFromPoint(Point pt, bool notifyUser)
    {
        var width = ActualWidth;
        if (!double.IsFinite(width) || width <= 1.0)
            return;

        var ratio = Math.Clamp(pt.X / width, 0.0, 1.0);
        var span = Math.Max(0.0001, Maximum - Minimum);
        var next = Math.Round(Minimum + ratio * span);
        next = Math.Clamp(next, Minimum, Maximum);

        if (Math.Abs(next - Value) > 0.001)
        {
            Value = next;
            if (notifyUser)
                UserValueChanged?.Invoke(this, next);
        }
    }

    private void UpdateFillGeometry()
    {
        var width = _clipHost?.ActualWidth > 0 ? _clipHost.ActualWidth : ActualWidth;
        var height = _clipHost?.ActualHeight > 0 ? _clipHost.ActualHeight : ActualHeight;

        if (_clipHost is not null && width > 0 && height > 0)
        {
            var r = Math.Clamp(CornerRadius, 0.0, Math.Min(width, height) * 0.5);
            if (Math.Abs(width - _lastClipWidth) > 0.05 ||
                Math.Abs(height - _lastClipHeight) > 0.05 ||
                Math.Abs(r - _lastClipRadius) > 0.05)
            {
                _lastClipWidth = width;
                _lastClipHeight = height;
                _lastClipRadius = r;
                var clip = new RectangleGeometry(new Rect(0, 0, width, height), r, r);
                clip.Freeze();
                _clipHost.Clip = clip;
            }
        }

        if (_fillBar is not null && width > 0)
        {
            var span = Maximum - Minimum;
            var ratio = span > 0 ? Math.Clamp((Value - Minimum) / span, 0.0, 1.0) : 0.0;
            _fillBar.Width = Math.Round(width * ratio, 1);
        }
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PillSlider slider)
            slider.UpdateFillGeometry();
    }
}
