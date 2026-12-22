using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Controls;

/// <summary>
/// Renders the Dock's liquid-glass capsule as a live vector outline whose screen-facing edge
/// swells into a smooth raised-cosine arc that follows the pointer with springy lag/overshoot,
/// together with a curving specular highlight, themed fill/sheen and layered shadow rims.
/// Subscribes to CompositionTarget.Rendering only while the wave is moving or settling and uses a
/// lightweight watchdog only while the bulge is raised, keeping idle CPU at 0%.
/// </summary>
public sealed class DockGlassSurface : FrameworkElement
{
    private const double CornerSampleStep = 2.5;
    private const double BumpSampleStep = 3.0;
    private const double EdgeSampleStep = 6.0;
    private const double RestAmplitudeEpsilon = 0.02;
    private const double OvershootAmplitudeFactor = 1.3;
    private const double PointerAxisEpsilon = 0.25;

    public static readonly DependencyProperty SurfaceBrushProperty = DependencyProperty.Register(
        nameof(SurfaceBrush),
        typeof(Brush),
        typeof(DockGlassSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SheenBrushProperty = DependencyProperty.Register(
        nameof(SheenBrush),
        typeof(Brush),
        typeof(DockGlassSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BorderBrushProperty = DependencyProperty.Register(
        nameof(BorderBrush),
        typeof(Brush),
        typeof(DockGlassSurface),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DockEdgeProperty = DependencyProperty.Register(
        nameof(DockEdge),
        typeof(DockEdge),
        typeof(DockGlassSurface),
        new FrameworkPropertyMetadata(DockEdge.Bottom, FrameworkPropertyMetadataOptions.AffectsRender, OnDockEdgeChanged));

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius),
        typeof(double),
        typeof(DockGlassSurface),
        new FrameworkPropertyMetadata(22.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DockScaleProperty = DependencyProperty.Register(
        nameof(DockScale),
        typeof(double),
        typeof(DockGlassSurface),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender, OnDockScaleChanged));

    private static readonly Pen OuterShadowPen = CreateFrozenPen(Color.FromArgb(0x12, 0x00, 0x00, 0x00), 6.0);
    private static readonly Pen InnerShadowPen = CreateFrozenPen(Color.FromArgb(0x24, 0x00, 0x00, 0x00), 2.4);
    private static readonly Brush BumpHighlightBrush = CreateBumpHighlightBrush();
    private static readonly TranslateTransform OuterShadowOffsetTransform = CreateFrozenTranslateTransform(0.0, 1.0);

    private readonly DockGlassWaveDynamics _wave = new();
    private readonly DispatcherTimer _hoverWatchdogTimer;

    private bool _isAnimating;
    private double _lastFrameTime;
    private double _lastPointerAxis;
    private bool _hasPointerSample;

    private StreamGeometry? _restGeometry;
    private double _restAlong;
    private double _restCross;
    private double _restCorner;
    private DockEdge _restEdge;

    public DockGlassSurface()
    {
        IsHitTestVisible = false;
        Focusable = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = false;

        _hoverWatchdogTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(160)
        };
        _hoverWatchdogTimer.Tick += OnHoverWatchdogTick;

        IsVisibleChanged += OnIsVisibleChanged;
        Unloaded += OnUnloaded;
    }

    public Brush? SurfaceBrush
    {
        get => (Brush?)GetValue(SurfaceBrushProperty);
        set => SetValue(SurfaceBrushProperty, value);
    }

    public Brush? SheenBrush
    {
        get => (Brush?)GetValue(SheenBrushProperty);
        set => SetValue(SheenBrushProperty, value);
    }

    public Brush? BorderBrush
    {
        get => (Brush?)GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    public DockEdge DockEdge
    {
        get => (DockEdge)GetValue(DockEdgeProperty);
        set => SetValue(DockEdgeProperty, value);
    }

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public double DockScale
    {
        get => (double)GetValue(DockScaleProperty);
        set => SetValue(DockScaleProperty, value);
    }

    private static void OnDockEdgeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DockGlassSurface surface && e.OldValue is DockEdge oldEdge && e.NewValue is DockEdge newEdge && oldEdge != newEdge)
            surface.ResetWaveState();
    }

    private static void OnDockScaleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DockGlassSurface surface)
            return;

        surface.InvalidateRestGeometry();
        if (surface._wave.IsPointerActive)
        {
            surface._wave.SetPointer(surface._wave.TargetCenter, DockGlassWaveCalculator.ComputeAmplitude(surface.DockScale));
            surface.StartAnimation();
        }
    }

    /// <summary>
    /// Feeds the pointer position (in this control's coordinates) into the bulge spring.
    /// </summary>
    public void OnPointerMoved(Point localPoint)
    {
        if (!IsVisible || ActualWidth <= 0 || ActualHeight <= 0)
            return;

        var actualAxis = DockGlassWaveCalculator.IsVerticalEdge(DockEdge) ? localPoint.Y : localPoint.X;
        _lastPointerAxis = actualAxis;
        _hasPointerSample = true;
        ApplyPointerAxis(actualAxis, startAnimation: true);
    }

    /// <summary>
    /// Releases the pointer: the bulge eases smoothly back to the flat capsule.
    /// </summary>
    public void OnPointerExited()
    {
        _hasPointerSample = false;
        var wasActive = _wave.IsPointerActive || _wave.Amplitude > 0.0 || Math.Abs(_wave.AmplitudeVelocity) > 0.01;
        _wave.ReleasePointer();
        StopWatchdog();
        if (wasActive)
            StartAnimation();
    }

    /// <summary>
    /// Immediately stops animation/watchdog and returns the surface to its rest shape.
    /// Called when the hosting Dock hides.
    /// </summary>
    public void StopAndCleanup()
    {
        StopWatchdog();
        StopAnimation();
        _wave.Reset();
        _hasPointerSample = false;
        InvalidateVisual();
    }

    /// <summary>
    /// Permanently tears down timers, rendering hooks and cached geometry when the Dock closes.
    /// </summary>
    public void DisposeResources()
    {
        StopAndCleanup();
        _hoverWatchdogTimer.Tick -= OnHoverWatchdogTick;
        IsVisibleChanged -= OnIsVisibleChanged;
        Unloaded -= OnUnloaded;
        InvalidateRestGeometry();
    }

    private void ResetWaveState()
    {
        StopWatchdog();
        StopAnimation();
        _wave.Reset();
        _hasPointerSample = false;
        InvalidateRestGeometry();
        InvalidateVisual();
    }

    private void InvalidateRestGeometry()
    {
        _restGeometry = null;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
            StopAndCleanup();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => StopAndCleanup();

    private void ApplyPointerAxis(double actualAxis, bool startAnimation)
    {
        var edge = DockEdge;
        var alongLength = DockGlassWaveCalculator.GetAlongLength(edge, ActualWidth, ActualHeight);
        var canonicalAlong = DockGlassWaveCalculator.ToCanonicalAlong(edge, actualAxis, alongLength);
        var targetAmplitude = DockGlassWaveCalculator.ComputeAmplitude(DockScale);

        // Skip redundant wake-ups when the cursor only moves across the Dock's short axis.
        if (_wave.IsPointerActive &&
            _wave.IsSettled() &&
            Math.Abs(_wave.TargetCenter - canonicalAlong) < 0.01 &&
            Math.Abs(_wave.TargetAmplitude - targetAmplitude) < 0.01)
        {
            return;
        }

        _wave.SetPointer(canonicalAlong, targetAmplitude);

        if (startAnimation || !_wave.IsSettled())
            StartAnimation();
    }

    private void StartAnimation()
    {
        StopWatchdog();
        if (_isAnimating)
            return;

        _isAnimating = true;
        _lastFrameTime = 0.0;
        CompositionTarget.Rendering += OnRenderingFrame;
    }

    private void StopAnimation()
    {
        if (!_isAnimating)
            return;

        _isAnimating = false;
        _lastFrameTime = 0.0;
        CompositionTarget.Rendering -= OnRenderingFrame;
    }

    private void StartWatchdogIfNeeded()
    {
        if (_wave.IsPointerActive && !_isAnimating && IsVisible && !_hoverWatchdogTimer.IsEnabled)
            _hoverWatchdogTimer.Start();
    }

    private void StopWatchdog()
    {
        if (_hoverWatchdogTimer.IsEnabled)
            _hoverWatchdogTimer.Stop();
    }

    private void OnHoverWatchdogTick(object? sender, EventArgs e)
    {
        if (!_wave.IsPointerActive || _isAnimating || !IsVisible)
        {
            StopWatchdog();
            return;
        }

        if (!TrySampleRealTimePointer(out var axis))
        {
            OnPointerExited();
            return;
        }

        if (!_hasPointerSample || Math.Abs(axis - _lastPointerAxis) >= 0.5)
        {
            _lastPointerAxis = axis;
            _hasPointerSample = true;
            ApplyPointerAxis(axis, startAnimation: true);
        }
    }

    private void OnRenderingFrame(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            StopAndCleanup();
            return;
        }

        var now = (e as RenderingEventArgs)?.RenderingTime.TotalSeconds ?? Environment.TickCount64 / 1000.0;
        var dt = _lastFrameTime <= 0.0 ? 1.0 / 60.0 : now - _lastFrameTime;
        _lastFrameTime = now;
        if (!double.IsFinite(dt) || dt <= 0.0)
            dt = 1.0 / 240.0;

        if (_wave.IsPointerActive)
        {
            if (TrySampleRealTimePointer(out var axis))
            {
                if (!_hasPointerSample || Math.Abs(axis - _lastPointerAxis) >= PointerAxisEpsilon)
                {
                    _lastPointerAxis = axis;
                    _hasPointerSample = true;
                    ApplyPointerAxis(axis, startAnimation: false);
                }
            }
            else
            {
                _hasPointerSample = false;
                _wave.ReleasePointer();
            }
        }

        var moving = _wave.Step(dt);
        InvalidateVisual();

        if (!moving)
        {
            StopAnimation();
            StartWatchdogIfNeeded();
        }
    }

    private bool TrySampleRealTimePointer(out double actualAxis)
    {
        actualAxis = 0.0;
        if (!IsVisible || ActualWidth <= 0.0 || ActualHeight <= 0.0)
            return false;

        if (PresentationSource.FromVisual(this) is not HwndSource hwndSource || hwndSource.Handle == 0)
            return false;

        if (!DesktopHostService.TryGetCursorScreenPosition(out var screenX, out var screenY))
            return false;

        // Cursor over another window / popup (context menu, start panel, ...) releases the bulge.
        if (!DesktopHostService.IsCursorOverWindow(hwndSource.Handle, screenX, screenY))
            return false;

        Point local;
        try
        {
            local = PointFromScreen(new Point(screenX, screenY));
        }
        catch
        {
            return false;
        }

        actualAxis = DockGlassWaveCalculator.IsVerticalEdge(DockEdge) ? local.Y : local.X;
        return true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 2.0 || height <= 2.0)
            return;

        var edge = DockEdge;
        var alongLength = DockGlassWaveCalculator.GetAlongLength(edge, width, height);
        var crossLength = DockGlassWaveCalculator.GetCrossLength(edge, width, height);
        var corner = Math.Clamp(CornerRadius, 0.0, Math.Min(alongLength, crossLength) * 0.5);

        var scale = DockScale;
        var maxAmplitude = DockGlassWaveCalculator.ComputeAmplitude(scale);
        var halfWidth = DockGlassWaveCalculator.ComputeHalfWidth(scale);

        var amplitude = _wave.Amplitude;
        if (!double.IsFinite(amplitude) || amplitude < 0.0)
            amplitude = 0.0;
        amplitude = Math.Min(amplitude, maxAmplitude * OvershootAmplitudeFactor);

        Geometry geometry;
        if (amplitude < RestAmplitudeEpsilon)
        {
            geometry = GetRestGeometry(edge, alongLength, crossLength, corner);
        }
        else
        {
            geometry = BuildOutlineGeometry(
                edge,
                alongLength,
                crossLength,
                corner,
                _wave.Center,
                amplitude,
                halfWidth);
        }

        // Layered ambient shadow rims hugging the live outline (no DropShadowEffect).
        dc.PushTransform(OuterShadowOffsetTransform);
        dc.DrawGeometry(null, OuterShadowPen, geometry);
        dc.Pop();
        dc.DrawGeometry(null, InnerShadowPen, geometry);

        // Glass fill.
        var surfaceBrush = SurfaceBrush;
        if (surfaceBrush is not null)
            dc.DrawGeometry(surfaceBrush, null, geometry);

        // Diagonal sheen + cursor-following bulge glow, clipped to the live glass silhouette.
        var sheenBrush = SheenBrush;
        if (sheenBrush is not null || amplitude > 0.05)
        {
            dc.PushClip(geometry);
            if (sheenBrush is not null)
            {
                var pad = amplitude + 2.0;
                dc.DrawRectangle(sheenBrush, null, new Rect(-pad, -pad, width + 2.0 * pad, height + 2.0 * pad));
            }

            if (amplitude > 0.05)
                DrawBumpHighlight(dc, edge, alongLength, crossLength, corner, _wave.Center, amplitude, halfWidth);
            dc.Pop();
        }

        // 1px luminous glass border following the same live outline.
        var borderBrush = BorderBrush;
        if (borderBrush is not null)
        {
            var borderPen = new Pen(borderBrush, 1.0)
            {
                LineJoin = PenLineJoin.Round
            };
            dc.DrawGeometry(null, borderPen, geometry);
        }
    }

    private StreamGeometry GetRestGeometry(DockEdge edge, double alongLength, double crossLength, double corner)
    {
        if (_restGeometry is not null &&
            _restEdge == edge &&
            Math.Abs(_restAlong - alongLength) < 0.01 &&
            Math.Abs(_restCross - crossLength) < 0.01 &&
            Math.Abs(_restCorner - corner) < 0.01)
        {
            return _restGeometry;
        }

        var geometry = BuildOutlineGeometry(edge, alongLength, crossLength, corner, 0.0, 0.0, 1.0);
        _restGeometry = geometry;
        _restEdge = edge;
        _restAlong = alongLength;
        _restCross = crossLength;
        _restCorner = corner;
        return geometry;
    }

    /// <summary>
    /// Builds the capsule outline in actual control coordinates. In canonical space the bulge sits on
    /// the v = 0 edge protruding toward -v; the canonical traversal (right edge down, bottom-right arc,
    /// bottom edge, bottom-left arc, left edge up, sampled bumped top edge) is mapped with a pure rotation
    /// for the active DockEdge, preserving clockwise arc sweep on all four edges.
    /// </summary>
    private static StreamGeometry BuildOutlineGeometry(
        DockEdge edge,
        double alongLength,
        double crossLength,
        double corner,
        double center,
        double amplitude,
        double halfWidth)
    {
        Point Map(double u, double v)
        {
            var p = DockGlassWaveCalculator.ToDockPoint(edge, alongLength, crossLength, u, v);
            return new Point(p.X, p.Y);
        }

        double CornerTop(double u) => ComputeCanonicalCornerTop(u, alongLength, corner);

        double VTop(double u)
        {
            var weight = amplitude > 0.0 && halfWidth > 0.0
                ? DockGlassWaveCalculator.ComputeBumpWeight(u - center, halfWidth)
                : 0.0;
            return CornerTop(u) - amplitude * weight;
        }

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(Map(alongLength, VTop(alongLength)), isFilled: true, isClosed: true);

            var rightBottom = crossLength - corner;
            var topAtRight = VTop(alongLength);
            if (rightBottom > topAtRight + 0.001)
                ctx.LineTo(Map(alongLength, rightBottom), isStroked: true, isSmoothJoin: false);

            if (corner > 0.05)
            {
                ctx.ArcTo(
                    Map(alongLength - corner, crossLength),
                    new Size(corner, corner),
                    0.0,
                    isLargeArc: false,
                    SweepDirection.Clockwise,
                    isStroked: true,
                    isSmoothJoin: false);
                ctx.LineTo(Map(corner, crossLength), isStroked: true, isSmoothJoin: false);
                ctx.ArcTo(
                    Map(0.0, crossLength - corner),
                    new Size(corner, corner),
                    0.0,
                    isLargeArc: false,
                    SweepDirection.Clockwise,
                    isStroked: true,
                    isSmoothJoin: false);
            }
            else
            {
                ctx.LineTo(Map(alongLength, crossLength), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(Map(0.0, crossLength), isStroked: true, isSmoothJoin: false);
            }

            ctx.LineTo(Map(0.0, VTop(0.0)), isStroked: true, isSmoothJoin: false);

            // Sampled top boundary from u = 0 to alongLength: denser under the bump and around both corners.
            var u = 0.0;
            var bumpStart = center - halfWidth;
            var bumpEnd = center + halfWidth;
            var hasBump = amplitude > 0.05 && halfWidth > 0.0;
            while (u < alongLength - 0.001)
            {
                var nearCorner = u < corner || u > alongLength - corner;
                var nearBump = hasBump && u >= bumpStart - BumpSampleStep && u <= bumpEnd;
                var step = nearCorner || nearBump ? BumpSampleStep : EdgeSampleStep;
                u = Math.Min(alongLength, u + step);
                ctx.LineTo(Map(u, VTop(u)), isStroked: true, isSmoothJoin: true);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private static void DrawBumpHighlight(
        DrawingContext dc,
        DockEdge edge,
        double alongLength,
        double crossLength,
        double corner,
        double center,
        double amplitude,
        double halfWidth)
    {
        var clampedCenter = Math.Clamp(center, 0.0, alongLength);
        var topOffset = corner > 0.0
            ? ComputeCanonicalCornerTop(clampedCenter, alongLength, corner)
            : 0.0;
        var crest = DockGlassWaveCalculator.ToDockPoint(edge, alongLength, crossLength, clampedCenter, topOffset - amplitude);
        var mag = DockMagnificationCalculator.GetMagnificationVector(edge);

        var inset = amplitude * 0.32 + 2.0;
        var glowCenter = new Point(
            crest.X - mag.LiftDirX * inset,
            crest.Y - mag.LiftDirY * inset);

        var alongRadius = Math.Max(24.0, halfWidth * 1.05);
        var crossRadius = Math.Max(8.0, amplitude * 1.55 + 5.0);
        var radiusX = mag.IsVertical ? crossRadius : alongRadius;
        var radiusY = mag.IsVertical ? alongRadius : crossRadius;

        dc.DrawEllipse(BumpHighlightBrush, null, glowCenter, radiusX, radiusY);
    }

    private static double ComputeCanonicalCornerTop(double u, double alongLength, double corner)
    {
        if (corner <= 0.0)
            return 0.0;
        if (u <= 0.0 || u >= alongLength)
            return corner;
        if (u < corner)
        {
            var d = corner - u;
            return corner - Math.Sqrt(Math.Max(0.0, corner * corner - d * d));
        }
        if (u > alongLength - corner)
        {
            var d = u - (alongLength - corner);
            return corner - Math.Sqrt(Math.Max(0.0, corner * corner - d * d));
        }
        return 0.0;
    }

    private static TranslateTransform CreateFrozenTranslateTransform(double offsetX, double offsetY)
    {
        var transform = new TranslateTransform(offsetX, offsetY);
        transform.Freeze();
        return transform;
    }

    private static Pen CreateFrozenPen(Color color, double thickness)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness)
        {
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    private static Brush CreateBumpHighlightBrush()
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x3C, 0xFF, 0xFF, 0xFF), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF), 0.45));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.0));
        brush.Freeze();
        return brush;
    }
}
