using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

/// <summary>
/// Converts native Win32 HBITMAP and HICON handles into detached, frozen WPF Pbgra32 BitmapSource
/// instances while preserving the alpha channel, stripping dirty RGB under transparent pixels,
/// and enforcing strict GDI/COM resource cleanup.
/// </summary>
public static class IconBitmapConverter
{
    private static readonly Guid IidImageList = new("46EB5926-582E-4017-9FDF-E8998DAA0950");

    /// <summary>
    /// Extracts pixels from a Win32 HBITMAP via GetDIBits into a detached, frozen Pbgra32 BitmapSource.
    /// When <paramref name="maxPixelSize"/> is positive and the source exceeds that dimension,
    /// pixels are area-downsampled before creating the BitmapSource so oversized 256x256+ bitmaps
    /// are never retained in WPF/WIC memory.
    /// Does not take ownership of <paramref name="hBitmap"/>; caller must still call DeleteObject.
    /// </summary>
    public static BitmapSource? ConvertHBitmapToBitmapSource(
        nint hBitmap,
        bool requireAlphaChannel = false,
        bool rejectThumbnailFrame = false,
        int maxPixelSize = 0)
    {
        if (hBitmap == 0)
            return null;

        var bmp = new NativeMethods.BITMAP();
        if (NativeMethods.GetObject(hBitmap, Marshal.SizeOf<NativeMethods.BITMAP>(), ref bmp) == 0)
            return null;

        var width = bmp.bmWidth;
        var height = Math.Abs(bmp.bmHeight);
        if (width <= 0 || height <= 0)
            return null;

        int stride;
        int totalBytes;
        try
        {
            stride = checked(width * 4);
            totalBytes = checked(stride * height);
        }
        catch (OverflowException)
        {
            return null;
        }

        var pixels = new byte[totalBytes];
        var hdc = NativeMethods.CreateCompatibleDC(0);
        if (hdc == 0)
            return null;

        try
        {
            var bmi = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // Top-down scanlines
                biPlanes = 1,
                biBitCount = 32,
                biCompression = NativeMethods.BI_RGB
            };

            var scanLines = NativeMethods.GetDIBits(
                hdc,
                hBitmap,
                0,
                (uint)height,
                pixels,
                ref bmi,
                NativeMethods.DIB_RGB_COLORS);

            if (scanLines == 0)
                return null;
        }
        finally
        {
            NativeMethods.DeleteDC(hdc);
        }

        var hasNonZeroAlpha = false;
        var hasTransparentAlpha = false;
        var hasNonZeroRgb = false;
        var isStraightAlpha = false;

        if (bmp.bmBitsPixel == 32)
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var b = pixels[i];
                var g = pixels[i + 1];
                var r = pixels[i + 2];
                var a = pixels[i + 3];

                if (a != 0)
                {
                    hasNonZeroAlpha = true;
                    if (b > a || g > a || r > a)
                        isStraightAlpha = true;
                }

                if (a < 255)
                    hasTransparentAlpha = true;

                if (b != 0 || g != 0 || r != 0)
                    hasNonZeroRgb = true;
            }
        }
        else
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0)
                {
                    hasNonZeroRgb = true;
                    break;
                }
            }
        }

        if (bmp.bmBitsPixel == 32 && hasNonZeroAlpha)
        {
            // When transparent icon alpha is required (folders/shortcuts/icons), reject 32bpp bitmaps
            // that are 100% opaque (all A == 255, e.g. flattened black/solid background) so callers
            // fall back cleanly to the masked system image list.
            if (requireAlphaChannel && !hasTransparentAlpha)
                return null;

            if (rejectThumbnailFrame && HasExplorerSmallIconFrame(pixels, width, height))
                return null;

            SanitizeAndPremultiply(pixels, isStraightAlpha);
        }
        else
        {
            // No valid alpha channel present (24bpp/16bpp DIB or 32bpp RGBX with all A == 0).
            if (requireAlphaChannel || !hasNonZeroRgb)
                return null;

            for (var i = 3; i < pixels.Length; i += 4)
                pixels[i] = 255;
        }

        return CreateFrozenPbgra32BitmapSource(pixels, width, height, maxPixelSize);
    }

    /// <summary>
    /// Converts a Win32 HICON into a detached, frozen Pbgra32 BitmapSource preserving full alpha
    /// and 1-bit AND mask transparency (including 32bpp opaque-alpha HICONs whose background transparency
    /// is encoded solely in hbmMask, which WIC CreateBitmapSourceFromHIcon renders with a black background).
    /// When <paramref name="maxPixelSize"/> is positive, oversized icons are downscaled before creating
    /// the WPF BitmapSource.
    /// Does not take ownership of <paramref name="hIcon"/>; caller must still call DestroyIcon if it owns the handle.
    /// </summary>
    public static BitmapSource? ConvertHIconToBitmapSource(nint hIcon, int maxPixelSize = 0)
    {
        if (hIcon == 0)
            return null;

        var direct = TryConvertHIconViaGetIconInfo(hIcon, maxPixelSize);
        if (direct is not null)
            return direct;

        return ConvertHIconViaWic(hIcon, maxPixelSize);
    }

    private static BitmapSource? ConvertHIconViaWic(nint hIcon, int maxPixelSize)
    {
        try
        {
            var raw = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            return NormalizeToPbgra32(raw, maxPixelSize);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? TryConvertHIconViaGetIconInfo(nint hIcon, int maxPixelSize)
    {
        if (!NativeMethods.GetIconInfo(hIcon, out var iconInfo))
            return null;

        try
        {
            // Monochrome icons (hbmColor == 0) store AND+XOR stacked in hbmMask; let WIC handle them.
            if (iconInfo.hbmColor == 0)
                return null;

            var colorBmp = new NativeMethods.BITMAP();
            if (NativeMethods.GetObject(iconInfo.hbmColor, Marshal.SizeOf<NativeMethods.BITMAP>(), ref colorBmp) == 0)
                return null;

            var width = colorBmp.bmWidth;
            var height = Math.Abs(colorBmp.bmHeight);
            if (width <= 0 || height <= 0)
                return null;

            int stride;
            int totalBytes;
            try
            {
                stride = checked(width * 4);
                totalBytes = checked(stride * height);
            }
            catch (OverflowException)
            {
                return null;
            }

            var pixels = new byte[totalBytes];
            var hdc = NativeMethods.CreateCompatibleDC(0);
            if (hdc == 0)
                return null;

            byte[]? maskBytes = null;
            var maskStride = 0;
            var hasMaskTransparent = false;
            var hasMaskOpaque = false;

            try
            {
                var bmiColor = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // Top-down scanlines
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeMethods.BI_RGB
                };

                if (NativeMethods.GetDIBits(
                        hdc,
                        iconInfo.hbmColor,
                        0,
                        (uint)height,
                        pixels,
                        ref bmiColor,
                        NativeMethods.DIB_RGB_COLORS) == 0)
                {
                    return null;
                }

                if (iconInfo.hbmMask != 0)
                {
                    TryReadIconAndMask(
                        hdc,
                        iconInfo.hbmMask,
                        width,
                        height,
                        out maskBytes,
                        out maskStride,
                        out hasMaskTransparent,
                        out hasMaskOpaque);
                }
            }
            finally
            {
                NativeMethods.DeleteDC(hdc);
            }

            var hasNonZeroAlpha = false;
            var hasTransparentAlpha = false;
            var isStraightAlpha = false;

            if (colorBmp.bmBitsPixel == 32)
            {
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    var b = pixels[i];
                    var g = pixels[i + 1];
                    var r = pixels[i + 2];
                    var a = pixels[i + 3];

                    if (a != 0)
                    {
                        hasNonZeroAlpha = true;
                        if (b > a || g > a || r > a)
                            isStraightAlpha = true;
                    }

                    if (a < 255)
                        hasTransparentAlpha = true;
                }
            }

            if (colorBmp.bmBitsPixel == 32 && hasNonZeroAlpha && hasTransparentAlpha)
            {
                SanitizeAndPremultiply(pixels, isStraightAlpha);
            }
            else if (maskBytes is not null)
            {
                // Apply 1-bit AND mask when:
                // - color bitmap has no alpha channel (<=24bpp or 32bpp with all A == 0), OR
                // - color bitmap is 32bpp with all A == 255 while hbmMask encodes transparent background bits.
                var useMask = colorBmp.bmBitsPixel != 32 ||
                              !hasNonZeroAlpha ||
                              (hasMaskTransparent && hasMaskOpaque);

                if (useMask)
                {
                    ApplyAndMaskToPixels(pixels, width, height, maskBytes, maskStride);
                }
                else
                {
                    for (var i = 3; i < pixels.Length; i += 4)
                        pixels[i] = 255;
                }
            }
            else if (colorBmp.bmBitsPixel == 32 && hasNonZeroAlpha)
            {
                SanitizeAndPremultiply(pixels, isStraightAlpha);
            }
            else
            {
                return null;
            }

            return CreateFrozenPbgra32BitmapSource(pixels, width, height, maxPixelSize);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (iconInfo.hbmColor != 0)
                NativeMethods.DeleteObject(iconInfo.hbmColor);
            if (iconInfo.hbmMask != 0)
                NativeMethods.DeleteObject(iconInfo.hbmMask);
        }
    }

    private static bool TryReadIconAndMask(
        nint hdc,
        nint hbmMask,
        int expectedWidth,
        int expectedHeight,
        out byte[]? maskBytes,
        out int maskStride,
        out bool hasTransparentBits,
        out bool hasOpaqueBits)
    {
        maskBytes = null;
        maskStride = 0;
        hasTransparentBits = false;
        hasOpaqueBits = false;

        var maskBmp = new NativeMethods.BITMAP();
        if (NativeMethods.GetObject(hbmMask, Marshal.SizeOf<NativeMethods.BITMAP>(), ref maskBmp) == 0)
            return false;

        if (maskBmp.bmWidth != expectedWidth || Math.Abs(maskBmp.bmHeight) < expectedHeight)
            return false;

        int stride;
        int totalMaskBytes;
        try
        {
            stride = checked(((expectedWidth + 31) / 32) * 4);
            totalMaskBytes = checked(stride * expectedHeight);
        }
        catch (OverflowException)
        {
            return false;
        }

        var buffer = new byte[totalMaskBytes];
        var bmiMask = new NativeMethods.BITMAPINFO_1BPP
        {
            bmiHeader = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = expectedWidth,
                biHeight = -expectedHeight, // Top-down scanlines
                biPlanes = 1,
                biBitCount = 1,
                biCompression = NativeMethods.BI_RGB
            }
        };

        var lines = NativeMethods.GetDIBits(
            hdc,
            hbmMask,
            0,
            (uint)expectedHeight,
            buffer,
            ref bmiMask,
            NativeMethods.DIB_RGB_COLORS);

        if (lines == 0)
            return false;

        for (var y = 0; y < expectedHeight; y++)
        {
            var rowStart = y * stride;
            for (var x = 0; x < expectedWidth; x++)
            {
                var bitSet = (buffer[rowStart + (x >> 3)] & (0x80 >> (x & 7))) != 0;
                if (bitSet)
                    hasTransparentBits = true;
                else
                    hasOpaqueBits = true;
            }

            if (hasTransparentBits && hasOpaqueBits)
                break;
        }

        maskBytes = buffer;
        maskStride = stride;
        return true;
    }

    private static void ApplyAndMaskToPixels(
        byte[] pixels,
        int width,
        int height,
        byte[] maskBytes,
        int maskStride)
    {
        for (var y = 0; y < height; y++)
        {
            var pixelRow = y * width * 4;
            var maskRow = y * maskStride;
            for (var x = 0; x < width; x++)
            {
                var isTransparent = (maskBytes[maskRow + (x >> 3)] & (0x80 >> (x & 7))) != 0;
                var idx = pixelRow + x * 4;
                if (isTransparent)
                {
                    pixels[idx] = 0;
                    pixels[idx + 1] = 0;
                    pixels[idx + 2] = 0;
                    pixels[idx + 3] = 0;
                }
                else
                {
                    pixels[idx + 3] = 255;
                }
            }
        }
    }

    /// <summary>
    /// Extracts a transparent icon for the given shell system image list index using SHGetImageList.
    /// Automatically avoids tiny top-left-pinned legacy icons in SHIL_JUMBO by falling back to SHIL_EXTRALARGE.
    /// </summary>
    internal static BitmapSource? TryExtractFromSystemImageList(int sysIconIndex, int requestedPx)
    {
        if (sysIconIndex < 0)
            return null;

        if (requestedPx > 48)
        {
            var jumbo = TryGetIconFromImageList(NativeMethods.SHIL_JUMBO, sysIconIndex, maxPixelSize: 0);
            if (jumbo is not null)
            {
                if (!IsSmallIconInTopLeftCorner(jumbo))
                    return DownscalePbgra32IfNeeded(jumbo, requestedPx);

                // Small legacy icon (e.g. 32px/48px .ico) placed in the top-left corner of a 256x256 JUMBO slot:
                // prefer centered SHIL_EXTRALARGE (48x48), falling back to downscaled jumbo only if extra-large fails.
                var extraLarge = TryGetIconFromImageList(NativeMethods.SHIL_EXTRALARGE, sysIconIndex, requestedPx);
                if (extraLarge is not null)
                    return extraLarge;

                return DownscalePbgra32IfNeeded(jumbo, requestedPx);
            }
        }

        return TryGetIconFromImageList(NativeMethods.SHIL_EXTRALARGE, sysIconIndex, requestedPx)
            ?? TryGetIconFromImageList(NativeMethods.SHIL_LARGE, sysIconIndex, requestedPx);
    }

    private static BitmapSource? TryGetIconFromImageList(int imageListType, int sysIconIndex, int maxPixelSize)
    {
        NativeMethods.IImageList? imageList = null;
        nint hIcon = 0;
        try
        {
            var iid = IidImageList;
            var hr = NativeMethods.SHGetImageList(imageListType, ref iid, out imageList);
            if (hr != 0 || imageList is null)
                return null;

            hr = imageList.GetIcon(sysIconIndex, NativeMethods.ILD_TRANSPARENT, out hIcon);
            if (hr != 0 || hIcon == 0)
                return null;

            return ConvertHIconToBitmapSource(hIcon, maxPixelSize);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hIcon != 0)
                NativeMethods.DestroyIcon(hIcon);

            if (imageList is not null)
                Marshal.ReleaseComObject(imageList);
        }
    }

    /// <summary>
    /// Decodes a raster image file (e.g. an MSIX package Logo PNG) into a detached, frozen
    /// WPF Pbgra32 BitmapSource, preserving alpha and downscaling when larger than
    /// <paramref name="maxPixelSize"/>.
    /// </summary>
    internal static BitmapSource? LoadImageFileToPbgra32(string filePath, int maxPixelSize = 0)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
                return null;

            return NormalizeToPbgra32(decoder.Frames[0], maxPixelSize);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? NormalizeToPbgra32(BitmapSource source, int maxPixelSize = 0)
    {
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        if (width <= 0 || height <= 0)
            return null;

        BitmapSource bgraSource = source;
        var alreadyPremultiplied = source.Format == PixelFormats.Pbgra32;
        if (source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Pbgra32)
        {
            var converted = new FormatConvertedBitmap();
            converted.BeginInit();
            converted.Source = source;
            converted.DestinationFormat = PixelFormats.Pbgra32;
            converted.EndInit();
            bgraSource = converted;
            alreadyPremultiplied = true;
        }

        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        bgraSource.CopyPixels(pixels, stride, 0);

        if (alreadyPremultiplied)
        {
            // Ensure fully transparent pixels have zeroed RGB channels.
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] == 0)
                {
                    pixels[i] = 0;
                    pixels[i + 1] = 0;
                    pixels[i + 2] = 0;
                }
            }
        }
        else
        {
            // Bgra32 (straight alpha): zero RGB where alpha == 0 and premultiply semi-transparent pixels.
            SanitizeAndPremultiply(pixels, isStraightAlpha: true);
        }

        return CreateFrozenPbgra32BitmapSource(pixels, width, height, maxPixelSize);
    }

    private static BitmapSource DownscalePbgra32IfNeeded(BitmapSource source, int maxPixelSize)
    {
        if (maxPixelSize <= 0 || (source.PixelWidth <= maxPixelSize && source.PixelHeight <= maxPixelSize))
            return source;

        var width = source.PixelWidth;
        var height = source.PixelHeight;
        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        source.CopyPixels(pixels, stride, 0);
        return CreateFrozenPbgra32BitmapSource(pixels, width, height, maxPixelSize);
    }

    private static BitmapSource CreateFrozenPbgra32BitmapSource(
        byte[] pixels,
        int width,
        int height,
        int maxPixelSize)
    {
        var outWidth = width;
        var outHeight = height;
        var outPixels = pixels;

        if (maxPixelSize > 0 && (width > maxPixelSize || height > maxPixelSize))
        {
            var scale = Math.Min((double)maxPixelSize / width, (double)maxPixelSize / height);
            outWidth = Math.Max(1, (int)Math.Round(width * scale));
            outHeight = Math.Max(1, (int)Math.Round(height * scale));
            outPixels = DownscalePbgra32Box(pixels, width, height, outWidth, outHeight);
        }

        var stride = checked(outWidth * 4);
        var source = BitmapSource.Create(
            outWidth,
            outHeight,
            96.0,
            96.0,
            PixelFormats.Pbgra32,
            null,
            outPixels,
            stride);
        if (source.CanFreeze && !source.IsFrozen)
            source.Freeze();
        return source;
    }

    /// <summary>
    /// Area-averaging box downsampler for premultiplied Pbgra32 pixel buffers.
    /// Produces crisp anti-aliased icons while preserving exact premultiplied alpha invariants
    /// and leaving zero retained references to the original oversized buffer.
    /// </summary>
    internal static byte[] DownscalePbgra32Box(
        byte[] src,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight)
    {
        var dst = new byte[checked(dstWidth * dstHeight * 4)];
        var scaleX = (double)srcWidth / dstWidth;
        var scaleY = (double)srcHeight / dstHeight;

        for (var dy = 0; dy < dstHeight; dy++)
        {
            var sy0 = dy * scaleY;
            var sy1 = (dy + 1) * scaleY;
            var iy0 = (int)Math.Floor(sy0);
            var iy1 = Math.Min(srcHeight - 1, (int)Math.Ceiling(sy1) - 1);
            if (iy1 < iy0) iy1 = iy0;

            var dstRow = dy * dstWidth * 4;
            for (var dx = 0; dx < dstWidth; dx++)
            {
                var sx0 = dx * scaleX;
                var sx1 = (dx + 1) * scaleX;
                var ix0 = (int)Math.Floor(sx0);
                var ix1 = Math.Min(srcWidth - 1, (int)Math.Ceiling(sx1) - 1);
                if (ix1 < ix0) ix1 = ix0;

                double sumB = 0, sumG = 0, sumR = 0, sumA = 0, sumW = 0;
                for (var sy = iy0; sy <= iy1; sy++)
                {
                    var wy = Math.Min(sy + 1.0, sy1) - Math.Max(sy, sy0);
                    if (wy <= 0) continue;

                    var srcRow = sy * srcWidth * 4;
                    for (var sx = ix0; sx <= ix1; sx++)
                    {
                        var wx = Math.Min(sx + 1.0, sx1) - Math.Max(sx, sx0);
                        if (wx <= 0) continue;

                        var w = wx * wy;
                        var idx = srcRow + sx * 4;
                        sumB += src[idx] * w;
                        sumG += src[idx + 1] * w;
                        sumR += src[idx + 2] * w;
                        sumA += src[idx + 3] * w;
                        sumW += w;
                    }
                }

                var dIdx = dstRow + dx * 4;
                if (sumW <= 0)
                    continue;

                var a = (byte)Math.Clamp((int)Math.Round(sumA / sumW), 0, 255);
                if (a == 0)
                {
                    dst[dIdx] = 0;
                    dst[dIdx + 1] = 0;
                    dst[dIdx + 2] = 0;
                    dst[dIdx + 3] = 0;
                }
                else
                {
                    dst[dIdx] = (byte)Math.Clamp((int)Math.Round(sumB / sumW), 0, a);
                    dst[dIdx + 1] = (byte)Math.Clamp((int)Math.Round(sumG / sumW), 0, a);
                    dst[dIdx + 2] = (byte)Math.Clamp((int)Math.Round(sumR / sumW), 0, a);
                    dst[dIdx + 3] = a;
                }
            }
        }

        return dst;
    }

    private static void SanitizeAndPremultiply(byte[] pixels, bool isStraightAlpha)
    {
        if (isStraightAlpha)
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var a = pixels[i + 3];
                if (a == 0)
                {
                    pixels[i] = 0;
                    pixels[i + 1] = 0;
                    pixels[i + 2] = 0;
                }
                else if (a < 255)
                {
                    pixels[i] = (byte)((pixels[i] * a + 127) / 255);
                    pixels[i + 1] = (byte)((pixels[i + 1] * a + 127) / 255);
                    pixels[i + 2] = (byte)((pixels[i + 2] * a + 127) / 255);
                }
            }
        }
        else
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] == 0)
                {
                    pixels[i] = 0;
                    pixels[i + 1] = 0;
                    pixels[i + 2] = 0;
                }
            }
        }
    }

    /// <summary>
    /// Detects the hollow translucent frame Windows IShellItemImageFactory draws around small
    /// 32x32/48x48 icons when requested at 96px-256px: all four outer corners have faint border
    /// shadow alpha while an interior ring inside each corner is completely transparent (A == 0).
    /// </summary>
    private static bool HasExplorerSmallIconFrame(byte[] pixels, int width, int height)
    {
        if (width < 64 || height < 64)
            return false;

        byte AlphaAt(int x, int y) => pixels[(y * width + x) * 4 + 3];

        var c0 = AlphaAt(0, 0);
        var c1 = AlphaAt(width - 1, 0);
        var c2 = AlphaAt(0, height - 1);
        var c3 = AlphaAt(width - 1, height - 1);

        if (c0 is 0 or > 128 || c1 is 0 or > 128 || c2 is 0 or > 128 || c3 is 0 or > 128)
            return false;

        var insetX = Math.Max(6, width / 8);
        var insetY = Math.Max(6, height / 8);
        return AlphaAt(insetX, insetY) == 0 &&
               AlphaAt(width - 1 - insetX, insetY) == 0 &&
               AlphaAt(insetX, height - 1 - insetY) == 0 &&
               AlphaAt(width - 1 - insetX, height - 1 - insetY) == 0;
    }

    private static bool IsSmallIconInTopLeftCorner(BitmapSource bmp)
    {
        var width = bmp.PixelWidth;
        var height = bmp.PixelHeight;
        if (width < 96 || height < 96)
            return false;

        var stride = width * 4;
        var pixels = new byte[stride * height];
        bmp.CopyPixels(pixels, stride, 0);

        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * stride;
            for (var x = 0; x < width; x++)
            {
                if (pixels[rowOffset + x * 4 + 3] > 0)
                {
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }

        return maxX >= 0 && maxY >= 0 && maxX < width / 2 && maxY < height / 2;
    }
}
