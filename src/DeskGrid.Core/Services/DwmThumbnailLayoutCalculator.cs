namespace DeskGrid.Core.Services;

public readonly record struct ThumbnailFitResult(
    bool IsVisible,
    PhysicalRect DestinationRect,
    PhysicalRect SourceRect,
    bool HasSourceCrop)
{
    public static readonly ThumbnailFitResult Hidden = new(
        IsVisible: false,
        DestinationRect: default,
        SourceRect: default,
        HasSourceCrop: false);
}

/// <summary>
/// Pure layout math for aspect-ratio-preserving DWM thumbnail placement and scroll-viewport clipping.
/// </summary>
public static class DwmThumbnailLayoutCalculator
{
    public static ThumbnailFitResult CalculateFittedRect(
        int sourceWidth,
        int sourceHeight,
        PhysicalRect containerRect,
        PhysicalRect? clipViewportRect = null)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 ||
            containerRect.Width <= 0 || containerRect.Height <= 0)
        {
            return ThumbnailFitResult.Hidden;
        }

        var scale = Math.Min(
            (double)containerRect.Width / sourceWidth,
            (double)containerRect.Height / sourceHeight);

        var fittedWidth = Math.Clamp((int)Math.Round(sourceWidth * scale), 1, containerRect.Width);
        var fittedHeight = Math.Clamp((int)Math.Round(sourceHeight * scale), 1, containerRect.Height);

        var left = containerRect.Left + (containerRect.Width - fittedWidth) / 2;
        var top = containerRect.Top + (containerRect.Height - fittedHeight) / 2;
        var fittedRect = new PhysicalRect(left, top, left + fittedWidth, top + fittedHeight);
        var fullSourceRect = new PhysicalRect(0, 0, sourceWidth, sourceHeight);

        if (!clipViewportRect.HasValue)
            return new ThumbnailFitResult(true, fittedRect, fullSourceRect, HasSourceCrop: false);

        var clip = clipViewportRect.Value;
        var visLeft = Math.Max(fittedRect.Left, clip.Left);
        var visTop = Math.Max(fittedRect.Top, clip.Top);
        var visRight = Math.Min(fittedRect.Right, clip.Right);
        var visBottom = Math.Min(fittedRect.Bottom, clip.Bottom);

        if (visRight <= visLeft || visBottom <= visTop)
            return ThumbnailFitResult.Hidden;

        if (visLeft == fittedRect.Left &&
            visTop == fittedRect.Top &&
            visRight == fittedRect.Right &&
            visBottom == fittedRect.Bottom)
        {
            return new ThumbnailFitResult(true, fittedRect, fullSourceRect, HasSourceCrop: false);
        }

        var srcLeft = Math.Clamp(
            (int)Math.Round((visLeft - fittedRect.Left) * (double)sourceWidth / fittedWidth),
            0,
            Math.Max(0, sourceWidth - 1));
        var srcTop = Math.Clamp(
            (int)Math.Round((visTop - fittedRect.Top) * (double)sourceHeight / fittedHeight),
            0,
            Math.Max(0, sourceHeight - 1));
        var srcRight = Math.Clamp(
            (int)Math.Round((visRight - fittedRect.Left) * (double)sourceWidth / fittedWidth),
            srcLeft + 1,
            sourceWidth);
        var srcBottom = Math.Clamp(
            (int)Math.Round((visBottom - fittedRect.Top) * (double)sourceHeight / fittedHeight),
            srcTop + 1,
            sourceHeight);

        return new ThumbnailFitResult(
            IsVisible: true,
            DestinationRect: new PhysicalRect(visLeft, visTop, visRight, visBottom),
            SourceRect: new PhysicalRect(srcLeft, srcTop, srcRight, srcBottom),
            HasSourceCrop: true);
    }
}
