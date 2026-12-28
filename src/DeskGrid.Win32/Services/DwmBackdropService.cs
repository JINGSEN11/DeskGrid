using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using DeskGrid.Core.Models;
using DeskGrid.Win32.Interop;

namespace DeskGrid.Win32.Services;

public static class DwmBackdropService
{
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    public static bool IsWindows11OrGreater => Environment.OSVersion.Version.Build >= 22000;
    public static bool SupportsSystemBackdrop => Environment.OSVersion.Version.Build >= 22621;

    public static void ApplyWindowChrome(
        nint hwnd,
        BackdropPreference backdrop,
        bool isDarkMode,
        bool roundedCorners = true,
        bool applySystemBackdrop = true)
    {
        if (hwnd == 0) return;

        var dark = isDarkMode ? 1 : 0;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        if (IsWindows11OrGreater && roundedCorners)
        {
            var corner = NativeMethods.DWMWCP_ROUND;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        }

        if (!applySystemBackdrop)
            return;

        if (SupportsSystemBackdrop)
        {
            var backdropType = backdrop == BackdropPreference.Mica
                ? NativeMethods.DWMSBT_MAINWINDOW
                : NativeMethods.DWMSBT_TRANSIENTWINDOW;
            NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int));
        }
        else
        {
            ApplyWin10AcrylicFallback(hwnd, isDarkMode);
        }
    }

    /// <summary>
    /// Computes the window style for borderless Win11 DWM Acrylic popup windows:
    /// strips WS_SYSMENU so Win32 does not paint a native close button in the non-client area,
    /// while preserving WS_CAPTION so Win11 DWMWA_SYSTEMBACKDROP_TYPE (DWMSBT_TRANSIENTWINDOW)
    /// remains active.
    /// </summary>
    internal static nint ComputeAcrylicPopupStyle(nint currentStyle) =>
        currentStyle & ~NativeMethods.WS_SYSMENU;

    /// <summary>
    /// Computes the extended window style for borderless Win11 DWM Acrylic popup windows:
    /// adds WS_EX_TOOLWINDOW and strips WS_EX_APPWINDOW and WS_EX_LAYERED, since WS_EX_LAYERED
    /// causes Win11 DWMWA_SYSTEMBACKDROP_TYPE (DWMSBT_TRANSIENTWINDOW) to degrade to opaque grey.
    /// </summary>
    internal static nint ComputeAcrylicPopupExStyle(nint currentExStyle) =>
        (currentExStyle | NativeMethods.WS_EX_TOOLWINDOW)
        & ~NativeMethods.WS_EX_APPWINDOW
        & ~NativeMethods.WS_EX_LAYERED;

    /// <summary>
    /// Computes the extended window style for borderless layered popup windows (e.g. Win10 / Win11 21H2
    /// Start panel fallback): adds WS_EX_TOOLWINDOW and strips WS_EX_APPWINDOW so the popup stays out
    /// of Alt+Tab while preserving WS_EX_LAYERED and normal activation (no WS_EX_NOACTIVATE).
    /// </summary>
    internal static nint ComputeLayeredPopupExStyle(nint currentExStyle) =>
        (currentExStyle | NativeMethods.WS_EX_TOOLWINDOW)
        & ~NativeMethods.WS_EX_APPWINDOW;

    /// <summary>
    /// Applies WS_EX_TOOLWINDOW (and strips WS_EX_APPWINDOW) to a layered transparent popup window
    /// without clearing WS_EX_LAYERED or blocking activation.
    /// </summary>
    public static void ApplyLayeredPopupToolWindowStyle(nint hwnd)
    {
        if (hwnd == 0) return;

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        var updatedExStyle = ComputeLayeredPopupExStyle(exStyle);
        if (updatedExStyle != exStyle)
        {
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, updatedExStyle);
            NativeMethods.SetWindowPos(
                hwnd,
                0,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
        }
    }

    /// <summary>
    /// Configures a borderless Win11 floating popup window with native DWM Acrylic
    /// (DWMSBT_TRANSIENTWINDOW = 3), Win11 rounded corners (DWMWCP_ROUND = 2),
    /// and full-window client glass frame extension.
    /// </summary>
    public static void ApplyAcrylicPopupChrome(nint hwnd, bool isDarkMode)
    {
        if (hwnd == 0) return;

        var frameChanged = false;

        var style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
        var updatedStyle = ComputeAcrylicPopupStyle(style);
        if (updatedStyle != style)
        {
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE, updatedStyle);
            frameChanged = true;
        }

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        var updatedExStyle = ComputeAcrylicPopupExStyle(exStyle);
        if (updatedExStyle != exStyle)
        {
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, updatedExStyle);
            if ((exStyle & NativeMethods.WS_EX_LAYERED) != 0)
                frameChanged = true;
        }

        if (frameChanged)
        {
            NativeMethods.SetWindowPos(
                hwnd,
                0,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
        }

        var margins = new NativeMethods.MARGINS
        {
            cxLeftWidth = -1,
            cxRightWidth = -1,
            cyTopHeight = -1,
            cyBottomHeight = -1
        };
        NativeMethods.DwmExtendFrameIntoClientArea(hwnd, ref margins);

        ApplyWindowChrome(
            hwnd,
            BackdropPreference.Acrylic,
            isDarkMode,
            roundedCorners: true,
            applySystemBackdrop: true);

        if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: not null } source)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
    }

    public static void ApplyWin10AcrylicFallback(nint hwnd, bool isDarkMode)
    {
        var accent = new NativeMethods.ACCENT_POLICY
        {
            AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND,
            AccentFlags = 2,
            GradientColor = isDarkMode ? 0xB8202020u : 0xB8F3F3F3u
        };

        var size = Marshal.SizeOf(accent);
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new NativeMethods.WINDOWCOMPOSITIONATTRIBDATA
            {
                Attribute = WCA_ACCENT_POLICY,
                SizeOfData = size,
                Data = ptr
            };
            NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }
}
