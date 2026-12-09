using System.Windows;
using System.Windows.Interop;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

internal interface IDwmThumbnailNative
{
    bool IsWindow(nint hwnd);
    bool IsIconic(nint hwnd);
    int DwmRegisterThumbnail(nint hwndDestination, nint hwndSource, out nint phThumbnailId);
    int DwmUnregisterThumbnail(nint hThumbnailId);
    int DwmUpdateThumbnailProperties(nint hThumbnailId, ref NativeMethods.DWM_THUMBNAIL_PROPERTIES ptnProperties);
    int DwmQueryThumbnailSourceSize(nint hThumbnail, out NativeMethods.SIZE pSize);
}

internal sealed class Win32DwmThumbnailNative : IDwmThumbnailNative
{
    public static readonly Win32DwmThumbnailNative Instance = new();

    public bool IsWindow(nint hwnd) => NativeMethods.IsWindow(hwnd);
    public bool IsIconic(nint hwnd) => NativeMethods.IsIconic(hwnd);
    public int DwmRegisterThumbnail(nint hwndDestination, nint hwndSource, out nint phThumbnailId) =>
        NativeMethods.DwmRegisterThumbnail(hwndDestination, hwndSource, out phThumbnailId);
    public int DwmUnregisterThumbnail(nint hThumbnailId) =>
        NativeMethods.DwmUnregisterThumbnail(hThumbnailId);
    public int DwmUpdateThumbnailProperties(nint hThumbnailId, ref NativeMethods.DWM_THUMBNAIL_PROPERTIES ptnProperties) =>
        NativeMethods.DwmUpdateThumbnailProperties(hThumbnailId, ref ptnProperties);
    public int DwmQueryThumbnailSourceSize(nint hThumbnail, out NativeMethods.SIZE pSize) =>
        NativeMethods.DwmQueryThumbnailSourceSize(hThumbnail, out pSize);
}

/// <summary>
/// Manages native Win32 Desktop Window Manager (DWM) live window thumbnails composited onto a WPF host window.
/// Preserves source aspect ratio with client-area-only rendering and guarantees safe handle cleanup.
/// </summary>
public sealed class DwmThumbnailService : IDisposable
{
    private readonly IDwmThumbnailNative _native;
    private readonly object _syncLock = new();
    private readonly Dictionary<nint, nint> _registeredThumbnails = [];
    private bool _disposed;

    public DwmThumbnailService()
        : this(Win32DwmThumbnailNative.Instance)
    {
    }

    internal DwmThumbnailService(IDwmThumbnailNative native)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
    }

    public int ActiveThumbnailCount
    {
        get
        {
            lock (_syncLock)
                return _registeredThumbnails.Count;
        }
    }

    public static bool IsWindowMinimized(nint sourceHwnd) =>
        sourceHwnd != 0 && NativeMethods.IsWindow(sourceHwnd) && NativeMethods.IsIconic(sourceHwnd);

    public static bool IsValidSourceWindow(nint sourceHwnd) =>
        sourceHwnd != 0 && NativeMethods.IsWindow(sourceHwnd);

    public bool TryRegister(Window destinationWindow, nint sourceHwnd, out nint thumbnailHandle)
    {
        ArgumentNullException.ThrowIfNull(destinationWindow);
        var destinationHwnd = new WindowInteropHelper(destinationWindow).Handle;
        return TryRegister(destinationHwnd, sourceHwnd, out thumbnailHandle);
    }

    public bool TryRegister(nint destinationHwnd, nint sourceHwnd, out nint thumbnailHandle)
    {
        thumbnailHandle = 0;

        if (destinationHwnd == 0 ||
            sourceHwnd == 0 ||
            destinationHwnd == sourceHwnd ||
            !_native.IsWindow(destinationHwnd) ||
            !_native.IsWindow(sourceHwnd) ||
            _native.IsIconic(sourceHwnd))
        {
            return false;
        }

        lock (_syncLock)
        {
            if (_disposed)
                return false;
        }

        nint registered = 0;
        try
        {
            var hr = _native.DwmRegisterThumbnail(destinationHwnd, sourceHwnd, out registered);
            if (hr != 0 || registered == 0)
                return false;

            // Configure client-area-only and keep hidden until initial rcDestination is calculated.
            var initProps = new NativeMethods.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = NativeMethods.DWM_TNP_SOURCECLIENTAREAONLY | NativeMethods.DWM_TNP_VISIBLE,
                fSourceClientAreaOnly = 1,
                fVisible = 0
            };
            if (_native.DwmUpdateThumbnailProperties(registered, ref initProps) != 0)
            {
                SafeUnregisterNative(registered);
                return false;
            }

            if (_native.DwmQueryThumbnailSourceSize(registered, out var sourceSize) != 0 ||
                sourceSize.cx <= 0 ||
                sourceSize.cy <= 0)
            {
                SafeUnregisterNative(registered);
                return false;
            }

            lock (_syncLock)
            {
                if (_disposed)
                {
                    SafeUnregisterNative(registered);
                    return false;
                }

                _registeredThumbnails[registered] = sourceHwnd;
            }

            thumbnailHandle = registered;
            return true;
        }
        catch
        {
            if (registered != 0)
                SafeUnregisterNative(registered);
            return false;
        }
    }

    public bool TryQuerySourceSize(nint thumbnailHandle, out int width, out int height)
    {
        width = 0;
        height = 0;

        if (thumbnailHandle == 0 || !IsTracked(thumbnailHandle))
            return false;

        try
        {
            if (_native.DwmQueryThumbnailSourceSize(thumbnailHandle, out var size) == 0 &&
                size.cx > 0 &&
                size.cy > 0)
            {
                width = size.cx;
                height = size.cy;
                return true;
            }
        }
        catch
        {
            // Ignore transient DWM errors when source window closes concurrently
        }

        return false;
    }

    public bool UpdateThumbnailRect(
        nint thumbnailHandle,
        PhysicalRect destinationRect,
        PhysicalRect? clipViewportRect = null,
        byte opacity = 255,
        bool visible = true)
    {
        if (thumbnailHandle == 0 || !TryGetSourceHandle(thumbnailHandle, out var sourceHwnd))
            return false;

        try
        {
            if (!visible ||
                destinationRect.Width <= 0 ||
                destinationRect.Height <= 0 ||
                !_native.IsWindow(sourceHwnd) ||
                _native.IsIconic(sourceHwnd))
            {
                var hideProps = new NativeMethods.DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = NativeMethods.DWM_TNP_VISIBLE,
                    fVisible = 0
                };
                _native.DwmUpdateThumbnailProperties(thumbnailHandle, ref hideProps);
                return !visible;
            }

            if (_native.DwmQueryThumbnailSourceSize(thumbnailHandle, out var srcSize) != 0 ||
                srcSize.cx <= 0 ||
                srcSize.cy <= 0)
            {
                var hideProps = new NativeMethods.DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = NativeMethods.DWM_TNP_VISIBLE,
                    fVisible = 0
                };
                _native.DwmUpdateThumbnailProperties(thumbnailHandle, ref hideProps);
                return false;
            }

            var fit = DwmThumbnailLayoutCalculator.CalculateFittedRect(
                srcSize.cx,
                srcSize.cy,
                destinationRect,
                clipViewportRect);

            if (!fit.IsVisible)
            {
                var hideProps = new NativeMethods.DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = NativeMethods.DWM_TNP_VISIBLE,
                    fVisible = 0
                };
                return _native.DwmUpdateThumbnailProperties(thumbnailHandle, ref hideProps) == 0;
            }

            var flags =
                NativeMethods.DWM_TNP_RECTDESTINATION |
                NativeMethods.DWM_TNP_OPACITY |
                NativeMethods.DWM_TNP_VISIBLE |
                NativeMethods.DWM_TNP_SOURCECLIENTAREAONLY;

            if (fit.HasSourceCrop)
                flags |= NativeMethods.DWM_TNP_RECTSOURCE;

            var props = new NativeMethods.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = flags,
                rcDestination = new NativeMethods.RECT
                {
                    Left = fit.DestinationRect.Left,
                    Top = fit.DestinationRect.Top,
                    Right = fit.DestinationRect.Right,
                    Bottom = fit.DestinationRect.Bottom
                },
                rcSource = new NativeMethods.RECT
                {
                    Left = fit.SourceRect.Left,
                    Top = fit.SourceRect.Top,
                    Right = fit.SourceRect.Right,
                    Bottom = fit.SourceRect.Bottom
                },
                opacity = opacity,
                fVisible = 1,
                fSourceClientAreaOnly = 1
            };

            return _native.DwmUpdateThumbnailProperties(thumbnailHandle, ref props) == 0;
        }
        catch
        {
            return false;
        }
    }

    public bool UpdateThumbnailForElement(
        nint thumbnailHandle,
        Window destinationWindow,
        FrameworkElement targetElement,
        FrameworkElement? clipContainer = null,
        int insetPx = 0,
        byte opacity = 255,
        bool visible = true)
    {
        ArgumentNullException.ThrowIfNull(destinationWindow);
        ArgumentNullException.ThrowIfNull(targetElement);

        if (!visible)
            return UpdateThumbnailRect(thumbnailHandle, default, null, opacity, visible: false);

        if (!TryGetElementRectRelativeToWindow(destinationWindow, targetElement, out var destRect))
            return UpdateThumbnailRect(thumbnailHandle, default, null, opacity, visible: false);

        if (insetPx > 0 && destRect.Width > insetPx * 2 && destRect.Height > insetPx * 2)
        {
            destRect = new PhysicalRect(
                destRect.Left + insetPx,
                destRect.Top + insetPx,
                destRect.Right - insetPx,
                destRect.Bottom - insetPx);
        }

        PhysicalRect? clipRect = null;
        if (clipContainer is not null &&
            TryGetElementRectRelativeToWindow(destinationWindow, clipContainer, out var viewportRect))
        {
            clipRect = viewportRect;
        }

        return UpdateThumbnailRect(thumbnailHandle, destRect, clipRect, opacity, visible: true);
    }

    public static bool TryGetElementRectRelativeToWindow(
        Window window,
        FrameworkElement element,
        out PhysicalRect relativeRect)
    {
        relativeRect = default;

        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return false;

        if (PresentationSource.FromVisual(element) is null)
            return false;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
            return false;

        if (!NativeMethods.GetWindowRect(hwnd, out var winRect))
            return false;

        try
        {
            var topLeft = element.PointToScreen(new Point(0, 0));
            var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));

            var left = (int)Math.Round(Math.Min(topLeft.X, bottomRight.X) - winRect.Left);
            var top = (int)Math.Round(Math.Min(topLeft.Y, bottomRight.Y) - winRect.Top);
            var right = (int)Math.Round(Math.Max(topLeft.X, bottomRight.X) - winRect.Left);
            var bottom = (int)Math.Round(Math.Max(topLeft.Y, bottomRight.Y) - winRect.Top);

            if (right <= left || bottom <= top)
                return false;

            relativeRect = new PhysicalRect(left, top, right, bottom);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Unregister(nint thumbnailHandle)
    {
        if (thumbnailHandle == 0)
            return;

        bool removed;
        lock (_syncLock)
        {
            removed = _registeredThumbnails.Remove(thumbnailHandle);
        }

        if (removed)
            SafeUnregisterNative(thumbnailHandle);
    }

    public void UnregisterAll()
    {
        nint[] handles;
        lock (_syncLock)
        {
            if (_registeredThumbnails.Count == 0)
                return;

            handles = [.. _registeredThumbnails.Keys];
            _registeredThumbnails.Clear();
        }

        foreach (var handle in handles)
            SafeUnregisterNative(handle);
    }

    private bool IsTracked(nint thumbnailHandle)
    {
        lock (_syncLock)
            return !_disposed && _registeredThumbnails.ContainsKey(thumbnailHandle);
    }

    private bool TryGetSourceHandle(nint thumbnailHandle, out nint sourceHwnd)
    {
        lock (_syncLock)
        {
            if (!_disposed && _registeredThumbnails.TryGetValue(thumbnailHandle, out sourceHwnd))
                return true;
        }

        sourceHwnd = 0;
        return false;
    }

    private void SafeUnregisterNative(nint thumbnailHandle)
    {
        if (thumbnailHandle == 0)
            return;

        try
        {
            _native.DwmUnregisterThumbnail(thumbnailHandle);
        }
        catch
        {
            // Ignore cleanup errors if window or DWM session already ended
        }
    }

    public void Dispose()
    {
        lock (_syncLock)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        UnregisterAll();
        GC.SuppressFinalize(this);
    }

    ~DwmThumbnailService()
    {
        UnregisterAll();
    }
}
