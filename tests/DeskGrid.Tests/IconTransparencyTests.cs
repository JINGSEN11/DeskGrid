using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.Tests;

public sealed class IconTransparencyTests
{
    private const uint GR_GDIOBJECTS = 0;
    private const uint GR_USEROBJECTS = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, nint pfd, uint fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(nint hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint hdc, ref BITMAPINFOHEADER pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern nint CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[] lpBits);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint hObject);

    [DllImport("user32.dll")]
    private static extern nint CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(nint hProcess, uint uiFlags);

    [TestFact]
    public void IconBitmapConverter_PreservesAlphaSanitizesDirtyTransparentRgbAndHandlesOpaqueFallback()
    {
        // 1. 32bpp straight-alpha DIB with dirty white RGB (255,255,255,0) under transparent pixels
        var bih32 = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = 4,
            biHeight = -4,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };

        var hbmStraight = CreateDIBSection(0, ref bih32, 0, out var bitsStraight, 0, 0);
        AssertEx.True(hbmStraight != 0);
        try
        {
            var data = new byte[4 * 4 * 4];
            // Pixel 0: transparent with dirty white RGB
            data[0] = 255; data[1] = 255; data[2] = 255; data[3] = 0;
            // Pixel 1: semi-transparent red (straight alpha: R=255 > A=128)
            data[4] = 0; data[5] = 0; data[6] = 255; data[7] = 128;
            // Pixel 2: opaque green
            data[8] = 0; data[9] = 255; data[10] = 0; data[11] = 255;
            Marshal.Copy(data, 0, bitsStraight, data.Length);

            var converted = IconBitmapConverter.ConvertHBitmapToBitmapSource(hbmStraight, requireAlphaChannel: true);
            AssertEx.True(converted is not null);
            AssertEx.Equal(PixelFormats.Pbgra32, converted!.Format);
            AssertEx.True(converted.IsFrozen);

            var outPx = new byte[data.Length];
            converted.CopyPixels(outPx, 16, 0);

            // Dirty white RGB under A==0 must be scrubbed to (0,0,0,0)
            AssertEx.Equal((byte)0, outPx[0]);
            AssertEx.Equal((byte)0, outPx[1]);
            AssertEx.Equal((byte)0, outPx[2]);
            AssertEx.Equal((byte)0, outPx[3]);

            // Semi-transparent straight-alpha red must be premultiplied to (0,0,128,128)
            AssertEx.Equal((byte)0, outPx[4]);
            AssertEx.Equal((byte)0, outPx[5]);
            AssertEx.Equal((byte)128, outPx[6]);
            AssertEx.Equal((byte)128, outPx[7]);

            // Opaque green preserved exactly
            AssertEx.Equal((byte)0, outPx[8]);
            AssertEx.Equal((byte)255, outPx[9]);
            AssertEx.Equal((byte)0, outPx[10]);
            AssertEx.Equal((byte)255, outPx[11]);
        }
        finally
        {
            DeleteObject(hbmStraight);
        }

        // 2. 32bpp RGBX DIB (all A == 0): rejected when alpha required, opaque Pbgra32 when allowed
        var hbmRgbx = CreateDIBSection(0, ref bih32, 0, out var bitsRgbx, 0, 0);
        AssertEx.True(hbmRgbx != 0);
        try
        {
            var data = new byte[4 * 4 * 4];
            for (var i = 0; i < data.Length; i += 4)
            {
                data[i] = 30; data[i + 1] = 120; data[i + 2] = 210; data[i + 3] = 0;
            }
            Marshal.Copy(data, 0, bitsRgbx, data.Length);

            var rejected = IconBitmapConverter.ConvertHBitmapToBitmapSource(hbmRgbx, requireAlphaChannel: true);
            AssertEx.True(rejected is null, "32bpp RGBX bitmap without alpha must be rejected when alpha is required.");

            var opaque = IconBitmapConverter.ConvertHBitmapToBitmapSource(hbmRgbx, requireAlphaChannel: false);
            AssertEx.True(opaque is not null);
            AssertEx.Equal(PixelFormats.Pbgra32, opaque!.Format);
            var outPx = new byte[data.Length];
            opaque.CopyPixels(outPx, 16, 0);
            AssertEx.Equal((byte)255, outPx[3], "Opaque RGBX thumbnail must have alpha promoted to 255 instead of invisible 0.");
        }
        finally
        {
            DeleteObject(hbmRgbx);
        }

        // 3. 24bpp DIB: rejected when alpha required, promoted to opaque Pbgra32 when allowed
        var bih24 = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = 4,
            biHeight = -4,
            biPlanes = 1,
            biBitCount = 24,
            biCompression = 0
        };
        var hbm24 = CreateDIBSection(0, ref bih24, 0, out var bits24, 0, 0);
        AssertEx.True(hbm24 != 0);
        try
        {
            var raw24 = new byte[4 * 4 * 3];
            for (var i = 0; i < raw24.Length; i += 3)
            {
                raw24[i] = 10; raw24[i + 1] = 90; raw24[i + 2] = 180;
            }
            Marshal.Copy(raw24, 0, bits24, raw24.Length);

            AssertEx.True(IconBitmapConverter.ConvertHBitmapToBitmapSource(hbm24, requireAlphaChannel: true) is null);
            var ok24 = IconBitmapConverter.ConvertHBitmapToBitmapSource(hbm24, requireAlphaChannel: false);
            AssertEx.True(ok24 is not null);
            AssertEx.Equal(PixelFormats.Pbgra32, ok24!.Format);
        }
        finally
        {
            DeleteObject(hbm24);
        }

        // 4. Legacy 32bpp(A=0) + 1-bit AND mask HICON preserves transparent corners
        var bih16 = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = 16,
            biHeight = -16,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };
        var hColor = CreateDIBSection(0, ref bih16, 0, out var colorBits, 0, 0);
        var px = new byte[16 * 16 * 4];
        var mask = new byte[16 * 2];
        for (var y = 0; y < 16; y++)
        {
            ushort row = 0;
            for (var x = 0; x < 16; x++)
            {
                var inside = x >= 4 && x < 12 && y >= 4 && y < 12;
                var idx = (y * 16 + x) * 4;
                px[idx] = (byte)(inside ? 255 : 0);
                if (!inside) row |= (ushort)(1 << (15 - x));
            }
            mask[y * 2] = (byte)(row >> 8);
            mask[y * 2 + 1] = (byte)(row & 0xFF);
        }
        Marshal.Copy(px, 0, colorBits, px.Length);
        var hMask = CreateBitmap(16, 16, 1, 1, mask);
        var iconInfo = new ICONINFO { fIcon = true, hbmColor = hColor, hbmMask = hMask };
        var hIcon = CreateIconIndirect(ref iconInfo);
        DeleteObject(hColor);
        DeleteObject(hMask);

        try
        {
            var iconBmp = IconBitmapConverter.ConvertHIconToBitmapSource(hIcon);
            AssertEx.True(iconBmp is not null);
            AssertEx.Equal(PixelFormats.Pbgra32, iconBmp!.Format);
            var outBuf = new byte[16 * 16 * 4];
            iconBmp.CopyPixels(outBuf, 16 * 4, 0);
            AssertEx.Equal((byte)0, outBuf[3], "Masked corner pixel must remain transparent.");
            var centerIdx = (8 * 16 + 8) * 4;
            AssertEx.Equal((byte)255, outBuf[centerIdx + 3], "Unmasked center pixel must be opaque.");
            AssertEx.Equal((byte)255, outBuf[centerIdx], "Unmasked center pixel blue channel must be preserved.");
        }
        finally
        {
            DestroyIcon(hIcon);
        }

        // 5. 32bpp all-opaque HBITMAP (all A == 255 with solid black background) must be rejected
        //    when requireAlphaChannel is true so folder extraction falls back to masked system ImageList.
        var hbmAllOpaque = CreateDIBSection(0, ref bih32, 0, out var bitsOpaque, 0, 0);
        AssertEx.True(hbmAllOpaque != 0);
        try
        {
            var data = new byte[4 * 4 * 4];
            for (var i = 0; i < data.Length; i += 4)
            {
                // Solid black background with A == 255 everywhere, except one colored center pixel
                var isCenter = i == (5 * 4);
                data[i] = (byte)(isCenter ? 200 : 0);
                data[i + 1] = (byte)(isCenter ? 150 : 0);
                data[i + 2] = (byte)(isCenter ? 40 : 0);
                data[i + 3] = 255;
            }
            Marshal.Copy(data, 0, bitsOpaque, data.Length);

            var rejectedOpaque = IconBitmapConverter.ConvertHBitmapToBitmapSource(hbmAllOpaque, requireAlphaChannel: true);
            AssertEx.True(rejectedOpaque is null, "All-opaque 32bpp bitmap (no transparent pixels) must be rejected when requireAlphaChannel is true.");

            var allowedOpaque = IconBitmapConverter.ConvertHBitmapToBitmapSource(hbmAllOpaque, requireAlphaChannel: false);
            AssertEx.True(allowedOpaque is not null, "All-opaque 32bpp bitmap must still succeed when requireAlphaChannel is false.");
        }
        finally
        {
            DeleteObject(hbmAllOpaque);
        }

        // 6. 32bpp HICON where hbmColor has A == 255 everywhere (opaque black background)
        //    and transparency is stored solely in 1-bit hbmMask (regression for WIC black-background bug)
        var hColorOpaque = CreateDIBSection(0, ref bih16, 0, out var opaqueColorBits, 0, 0);
        var pxOpaque = new byte[16 * 16 * 4];
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var inside = x >= 4 && x < 12 && y >= 4 && y < 12;
                var idx = (y * 16 + x) * 4;
                pxOpaque[idx] = (byte)(inside ? 220 : 0);
                pxOpaque[idx + 1] = (byte)(inside ? 180 : 0);
                pxOpaque[idx + 2] = (byte)(inside ? 50 : 0);
                pxOpaque[idx + 3] = 255; // Opaque alpha everywhere!
            }
        }
        Marshal.Copy(pxOpaque, 0, opaqueColorBits, pxOpaque.Length);
        var hMaskOpaque = CreateBitmap(16, 16, 1, 1, mask);
        var opaqueIconInfo = new ICONINFO { fIcon = true, hbmColor = hColorOpaque, hbmMask = hMaskOpaque };
        var hOpaqueMaskedIcon = CreateIconIndirect(ref opaqueIconInfo);
        DeleteObject(hColorOpaque);
        DeleteObject(hMaskOpaque);

        try
        {
            var converted = IconBitmapConverter.ConvertHIconToBitmapSource(hOpaqueMaskedIcon);
            AssertEx.True(converted is not null);
            AssertEx.Equal(PixelFormats.Pbgra32, converted!.Format);
            var outBuf = new byte[16 * 16 * 4];
            converted.CopyPixels(outBuf, 16 * 4, 0);
            AssertEx.Equal((byte)0, outBuf[0], "Masked corner blue must be scrubbed to 0.");
            AssertEx.Equal((byte)0, outBuf[3], "Masked corner pixel must be transparent instead of opaque black.");
            var centerIdx = (8 * 16 + 8) * 4;
            AssertEx.Equal((byte)255, outBuf[centerIdx + 3], "Unmasked center pixel must stay opaque.");
            AssertEx.Equal((byte)220, outBuf[centerIdx], "Unmasked center pixel color must be preserved.");
        }
        finally
        {
            DestroyIcon(hOpaqueMaskedIcon);
        }
    }

    [TestFact]
    public void ShellIconService_PreservesTransparentBackgroundForFoldersCustomFoldersSystemShellAndShortcuts()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "DeskGridIconAlphaTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        var emptyDir = Path.Combine(tempRoot, "EmptyFolder");
        Directory.CreateDirectory(emptyDir);

        var nonEmptyDir = Path.Combine(tempRoot, "FolderWithFile");
        Directory.CreateDirectory(nonEmptyDir);
        File.WriteAllText(Path.Combine(nonEmptyDir, "readme.txt"), "DeskGrid icon test");

        // Custom-icon folder backed by a 24bpp+AND-mask 32x32 .ico
        var customIconDir = Path.Combine(tempRoot, "CustomIconFolder");
        Directory.CreateDirectory(customIconDir);
        var customIcoPath = Path.Combine(tempRoot, "custom24.ico");
        Write24BppMaskedIco(customIcoPath);
        var desktopIniPath = Path.Combine(customIconDir, "desktop.ini");
        File.WriteAllText(desktopIniPath, $"[.ShellClassInfo]\r\nIconResource={customIcoPath},0\r\n");
        File.SetAttributes(desktopIniPath, FileAttributes.Hidden | FileAttributes.System);
        File.SetAttributes(customIconDir, FileAttributes.System | FileAttributes.Directory);

        var folderLnk = Path.Combine(tempRoot, "FolderShortcut.lnk");
        var exeLnk = Path.Combine(tempRoot, "NotepadShortcut.lnk");
        RunOnSta(() =>
        {
            CreateLnk(folderLnk, nonEmptyDir);
            CreateLnk(exeLnk, @"C:\Windows\notepad.exe");
        });

        try
        {
            var svc = new ShellIconService();
            var targets = new (string Label, string Path)[]
            {
                ("EmptyFolder", emptyDir),
                ("NonEmptyFolder", nonEmptyDir),
                ("CustomIconFolder", customIconDir),
                ("WindowsFolder", @"C:\Windows"),
                ("ThisPC", SystemShellCatalog.ThisPcPath),
                ("RecycleBin", SystemShellCatalog.RecycleBinPath),
                ("ControlPanel", SystemShellCatalog.ControlPanelPath),
                ("FolderShortcut", folderLnk),
                ("ExeShortcut", exeLnk),
            };

            foreach (var (label, path) in targets)
            {
                var bmp = svc.GetIconForPathAsync(path, 128).GetAwaiter().GetResult();
                AssertEx.True(bmp is not null, $"{label}: icon should not be null.");
                AssertEx.Equal(PixelFormats.Pbgra32, bmp!.Format, $"{label}: icon must use Pbgra32.");
                AssertEx.True(bmp.IsFrozen, $"{label}: icon must be frozen for cross-thread WPF rendering.");

                var w = bmp.PixelWidth;
                var h = bmp.PixelHeight;
                var stride = w * 4;
                var pixels = new byte[stride * h];
                bmp.CopyPixels(pixels, stride, 0);

                // Verify transparent corners and zero dirty RGB under A == 0
                AssertEx.Equal((byte)0, pixels[3], $"{label}: top-left corner must be transparent.");
                AssertEx.Equal((byte)0, pixels[(w - 1) * 4 + 3], $"{label}: top-right corner must be transparent.");
                AssertEx.Equal((byte)0, pixels[((h - 1) * w) * 4 + 3], $"{label}: bottom-left corner must be transparent.");
                AssertEx.Equal((byte)0, pixels[((h - 1) * w + (w - 1)) * 4 + 3], $"{label}: bottom-right corner must be transparent.");

                var opaquePixels = 0;
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    var b = pixels[i];
                    var g = pixels[i + 1];
                    var r = pixels[i + 2];
                    var a = pixels[i + 3];
                    if (a == 0)
                    {
                        AssertEx.True(b == 0 && g == 0 && r == 0, $"{label}: transparent pixel must have zeroed RGB.");
                    }
                    else
                    {
                        AssertEx.True(b <= a && g <= a && r <= a, $"{label}: pixel must be valid premultiplied Pbgra32.");
                        if (a > 128)
                            opaquePixels++;
                    }
                }

                AssertEx.True(opaquePixels > 0, $"{label}: icon must contain visible non-transparent content.");
            }
        }
        finally
        {
            try
            {
                File.SetAttributes(customIconDir, FileAttributes.Normal);
                File.SetAttributes(desktopIniPath, FileAttributes.Normal);
            }
            catch { }

            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestFact]
    public void ShellIconService_RepeatedUncachedExtractionsDoNotLeakGdiOrUserHandles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DeskGridHandleLeakTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            var svc = new ShellIconService();
            string[] paths =
            [
                tempDir,
                @"C:\Windows",
                SystemShellCatalog.ThisPcPath,
                SystemShellCatalog.RecycleBinPath
            ];

            // Warm up COM / shell caches first
            foreach (var path in paths)
            {
                var warmed = svc.GetIconForPathAsync(path, 128).GetAwaiter().GetResult();
                AssertEx.True(warmed is not null);
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            using var currentProcess = Process.GetCurrentProcess();
            var proc = currentProcess.Handle;
            var gdiBefore = GetGuiResources(proc, GR_GDIOBJECTS);
            var userBefore = GetGuiResources(proc, GR_USEROBJECTS);

            for (var i = 0; i < 20; i++)
            {
                foreach (var path in paths)
                {
                    svc.InvalidateIconCacheForPath(path);
                    var bmp = svc.GetIconForPathAsync(path, 128).GetAwaiter().GetResult();
                    AssertEx.True(bmp is not null);
                }
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            var gdiAfter = GetGuiResources(proc, GR_GDIOBJECTS);
            var userAfter = GetGuiResources(proc, GR_USEROBJECTS);

            var gdiDelta = (int)gdiAfter - (int)gdiBefore;
            var userDelta = (int)userAfter - (int)userBefore;
            AssertEx.True(gdiDelta <= 2, $"Detected GDI handle leak: before={gdiBefore}, after={gdiAfter}, delta={gdiDelta}.");
            AssertEx.True(userDelta <= 2, $"Detected USER handle leak: before={userBefore}, after={userAfter}, delta={userDelta}.");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured is not null)
            throw captured;
    }

    private static void CreateLnk(string lnkPath, string targetPath)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(targetPath);
            ((IPersistFile)link).Save(lnkPath, true);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    private static void Write24BppMaskedIco(string icoPath)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)1);
        const int xorSize = 32 * 32 * 3;
        const int andSize = 32 * 4;
        const int imgSize = 40 + xorSize + andSize;
        bw.Write((byte)32); bw.Write((byte)32); bw.Write((byte)0); bw.Write((byte)0);
        bw.Write((ushort)1); bw.Write((ushort)24);
        bw.Write((uint)imgSize); bw.Write((uint)22);
        bw.Write((uint)40); bw.Write(32); bw.Write(64);
        bw.Write((ushort)1); bw.Write((ushort)24);
        bw.Write((uint)0); bw.Write((uint)(xorSize + andSize));
        bw.Write(0); bw.Write(0); bw.Write((uint)0); bw.Write((uint)0);

        for (var y = 0; y < 32; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                var inside = x >= 6 && x < 26 && y >= 6 && y < 26;
                bw.Write((byte)(inside ? 255 : 0));
                bw.Write((byte)(inside ? 140 : 0));
                bw.Write((byte)0);
            }
        }

        for (var y = 0; y < 32; y++)
        {
            uint rowMask = 0;
            for (var x = 0; x < 32; x++)
            {
                var inside = x >= 6 && x < 26 && y >= 6 && y < 26;
                if (!inside) rowMask |= 1u << (31 - x);
            }
            bw.Write((byte)((rowMask >> 24) & 0xFF));
            bw.Write((byte)((rowMask >> 16) & 0xFF));
            bw.Write((byte)((rowMask >> 8) & 0xFF));
            bw.Write((byte)(rowMask & 0xFF));
        }

        File.WriteAllBytes(icoPath, ms.ToArray());
    }
}
