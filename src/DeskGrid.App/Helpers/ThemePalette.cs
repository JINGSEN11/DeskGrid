using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskGrid.Core.Models;
using Microsoft.Win32;

namespace DeskGrid.App.Helpers;

public static class ThemePalette
{
    public static readonly FontFamily UiFontFamily = new("Segoe UI Variable Text, Microsoft YaHei UI, SimSun");

    public static ContextMenu CreateThemedContextMenu()
    {
        var menu = new ContextMenu
        {
            FontFamily = UiFontFamily,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        if (Application.Current?.TryFindResource("DgContextMenuStyle") is Style menuStyle)
            menu.Style = menuStyle;

        if (Application.Current?.TryFindResource("DgMenuItemStyle") is Style itemStyle)
            menu.Resources[typeof(MenuItem)] = itemStyle;

        if (Application.Current?.TryFindResource("DgMenuSeparatorStyle") is Style sepStyle)
            menu.Resources[MenuItem.SeparatorStyleKey] = sepStyle;

        TextOptions.SetTextFormattingMode(menu, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(menu, TextRenderingMode.Grayscale);
        return menu;
    }
    public static bool IsDarkMode(ThemePreference preference)
    {
        if (preference == ThemePreference.Dark) return true;
        if (preference == ThemePreference.Light) return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int i)
                return i == 0;
        }
        catch
        {
            // Fallback to dark Liquid Glass aesthetic
        }

        return true;
    }

    public static ThemeMode ToWpfThemeMode(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => ThemeMode.Light,
        ThemePreference.Dark => ThemeMode.Dark,
        _ => ThemeMode.System
    };

    private static ThemePreference? _lastAppliedPreference;
    private static bool? _lastAppliedDark;

    public static void ApplyToApplication(Application app, ThemePreference preference)
    {
        var dark = IsDarkMode(preference);
        var targetThemeMode = ToWpfThemeMode(preference);
        if (_lastAppliedPreference == preference &&
            _lastAppliedDark == dark &&
            app.ThemeMode == targetThemeMode &&
            app.Resources.Contains("DgDockSurfaceBrush") &&
            app.Resources.Contains("DgMenuSurfaceBrush"))
        {
            return;
        }

        _lastAppliedPreference = preference;
        _lastAppliedDark = dark;

        if (app.ThemeMode != targetThemeMode)
            app.ThemeMode = targetThemeMode;

        var res = app.Resources;
        if (dark)
        {
            // Liquid Glass Dark: rgba(18, 20, 26, 0.35)
            res["DgDockSurfaceBrush"] = CreateFrozenBrush(Color.FromArgb(0x59, 0x12, 0x14, 0x1A));
            res["DgGlassSheenBrush"] = CreateLiquidSheenBrush(
                Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x06, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF));
            // 1px Apple-style diagonal luminous glass border: rgba(255,255,255,0.35) -> rgba(255,255,255,0.08)
            res["DgGlassBorderBrush"] = CreateDiagonalGlassBorderBrush(
                Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            res["DgBorderBrush"] = res["DgGlassBorderBrush"];
            res["DgDividerBrush"] = CreateFrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
            // Hover pill: rgba(255, 255, 255, 0.14)
            res["DgHoverBrush"] = CreateFrozenBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            res["DgHoverBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
            res["DgSelectedBrush"] = CreateFrozenBrush(Color.FromArgb(0x40, 0x60, 0xCD, 0xFF));
            res["DgTextPrimaryBrush"] = CreateFrozenBrush(Color.FromRgb(0xFA, 0xFC, 0xFF));
            res["DgTextSecondaryBrush"] = CreateFrozenBrush(Color.FromArgb(0xCC, 0xE6, 0xEC, 0xF5));
            res["DgAccentBrush"] = CreateFrozenBrush(Color.FromRgb(0x6C, 0xD4, 0xFF));
            res["DgAccentMutedBrush"] = CreateFrozenBrush(Color.FromArgb(0x34, 0x6C, 0xD4, 0xFF));
            res["DgPopupBrush"] = CreateFrozenBrush(Color.FromArgb(0xCC, 0x16, 0x18, 0x20));
            res["DgDangerBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0x7A, 0x7A));

            // Unified Primary Accent & Low-Saturation Danger semantic tokens (Dark Mode)
            res["DgAccentFillBrush"] = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
            res["DgAccentHoverBrush"] = CreateFrozenBrush(Color.FromRgb(0x22, 0x94, 0xFF));
            res["DgAccentPressedBrush"] = CreateFrozenBrush(Color.FromRgb(0x00, 0x70, 0xE0));
            res["DgAccentForegroundOnFillBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["DgAccentTextBrush"] = CreateFrozenBrush(Color.FromRgb(0x6C, 0xD4, 0xFF));
            res["DgAccentSubtleBrush"] = CreateFrozenBrush(Color.FromArgb(0x24, 0x0A, 0x84, 0xFF));
            res["DgAccentBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x52, 0x6C, 0xD4, 0xFF));

            res["DgDangerOutlineForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xE0, 0x7A, 0x7A));
            res["DgDangerOutlineBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x0A, 0xE0, 0x7A, 0x7A));
            res["DgDangerOutlineBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x48, 0xE0, 0x7A, 0x7A));
            res["DgDangerOutlineHoverBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x1E, 0xE0, 0x7A, 0x7A));
            res["DgDangerOutlineHoverBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x80, 0xE0, 0x7A, 0x7A));
            res["DgDangerOutlinePressedBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x30, 0xE0, 0x7A, 0x7A));

            // Unified Fluent Control & Frosted ComboBox Popup tokens (Dark Mode)
            res["DgControlBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
            res["DgControlHoverBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            res["DgControlPressedBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF));
            res["DgControlBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
            res["DgControlHoverBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
            res["DgControlForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xF3, 0xF4, 0xF6));
            res["DgControlDisabledForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x6E, 0x77, 0x85));
            res["DgControlTrackBrush"] = CreateFrozenBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
            res["DgControlThumbBackgroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x2B, 0x30, 0x3B));
            res["DgControlThumbBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF));
            res["DgComboPopupSurfaceBrush"] = CreateFrozenBrush(Color.FromArgb(0xEB, 0x1B, 0x1F, 0x27));
            res["DgComboPopupBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
            res["DgComboItemHoverBrush"] = CreateFrozenBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
            res["DgComboItemSelectedBrush"] = CreateFrozenBrush(Color.FromArgb(0x24, 0x0A, 0x84, 0xFF));
            res["DgComboItemForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xF3, 0xF4, 0xF6));
            res["DgComboItemHighlightForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));

            // Unified Frosted Glass Menu Palette (Dark Mode)
            res["DgMenuSurfaceBrush"] = CreateFrozenBrush(Color.FromArgb(0xE6, 0x1E, 0x22, 0x2A));
            res["DgMenuBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF));
            res["DgMenuHoverBrush"] = CreateFrozenBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
            res["DgMenuForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xF3, 0xF4, 0xF6));
            res["DgMenuHighlightForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["DgMenuDisabledForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x7A, 0x82, 0x90));
            res["DgMenuSeparatorBrush"] = CreateFrozenBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));

            // SettingsWindow dedicated high-contrast palette (Dark Mode)
            res["DgSettingsNavForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xD1, 0xD5, 0xDB));
            res["DgSettingsNavHoverForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["DgSettingsNavHoverBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            res["DgSettingsNavSelectedForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["DgSettingsNavSelectedBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            res["DgSettingsTextPrimaryBrush"] = CreateFrozenBrush(Color.FromRgb(0xF3, 0xF4, 0xF6));
            res["DgSettingsTextSecondaryBrush"] = CreateFrozenBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
            res["DgSettingsCardBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF));
            res["DgSettingsCardBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
            res["DgSettingsDividerBrush"] = CreateFrozenBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
            res["DgSettingsBadgeBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x38, 0x0A, 0x84, 0xFF));
            res["DgSettingsBadgeForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x6C, 0xD4, 0xFF));
            res["DgSettingsModalOverlayBrush"] = CreateFrozenBrush(Color.FromArgb(0x78, 0x00, 0x00, 0x00));
        }
        else
        {
            // Liquid Glass Light: rgba(255, 255, 255, 0.38)
            res["DgDockSurfaceBrush"] = CreateFrozenBrush(Color.FromArgb(0x61, 0xFF, 0xFF, 0xFF));
            res["DgGlassSheenBrush"] = CreateLiquidSheenBrush(
                Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF));
            res["DgGlassBorderBrush"] = CreateDiagonalGlassBorderBrush(
                Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            res["DgBorderBrush"] = res["DgGlassBorderBrush"];
            res["DgDividerBrush"] = CreateFrozenBrush(Color.FromArgb(0x34, 0x00, 0x00, 0x00));
            // Hover pill: subtle luminous white highlight
            res["DgHoverBrush"] = CreateFrozenBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF));
            res["DgHoverBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
            res["DgSelectedBrush"] = CreateFrozenBrush(Color.FromArgb(0x36, 0x00, 0x78, 0xD4));
            res["DgTextPrimaryBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["DgTextSecondaryBrush"] = CreateFrozenBrush(Color.FromArgb(0xDC, 0xF5, 0xF7, 0xFA));
            res["DgAccentBrush"] = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
            res["DgAccentMutedBrush"] = CreateFrozenBrush(Color.FromArgb(0x2A, 0x0A, 0x84, 0xFF));
            res["DgPopupBrush"] = CreateFrozenBrush(Color.FromArgb(0xCC, 0xF4, 0xF6, 0xFA));
            res["DgDangerBrush"] = CreateFrozenBrush(Color.FromRgb(0xD9, 0x2D, 0x20));

            // Unified Primary Accent & Low-Saturation Danger semantic tokens (Light Mode)
            res["DgAccentFillBrush"] = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
            res["DgAccentHoverBrush"] = CreateFrozenBrush(Color.FromRgb(0x1B, 0x8E, 0xFF));
            res["DgAccentPressedBrush"] = CreateFrozenBrush(Color.FromRgb(0x00, 0x68, 0xD1));
            res["DgAccentForegroundOnFillBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["DgAccentTextBrush"] = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
            res["DgAccentSubtleBrush"] = CreateFrozenBrush(Color.FromArgb(0x1A, 0x0A, 0x84, 0xFF));
            res["DgAccentBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x4A, 0x0A, 0x84, 0xFF));

            res["DgDangerOutlineForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xB8, 0x42, 0x45));
            res["DgDangerOutlineBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x08, 0xB8, 0x42, 0x45));
            res["DgDangerOutlineBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x4C, 0xB8, 0x42, 0x45));
            res["DgDangerOutlineHoverBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x16, 0xB8, 0x42, 0x45));
            res["DgDangerOutlineHoverBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x7E, 0xB8, 0x42, 0x45));
            res["DgDangerOutlinePressedBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x24, 0xB8, 0x42, 0x45));

            // Unified Fluent Control & Frosted ComboBox Popup tokens (Light Mode)
            res["DgControlBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
            res["DgControlHoverBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF));
            res["DgControlPressedBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0xB8, 0xF1, 0xF5, 0xF9));
            res["DgControlBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x26, 0x0F, 0x17, 0x2A));
            res["DgControlHoverBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x42, 0x0F, 0x17, 0x2A));
            res["DgControlForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x11, 0x18, 0x27));
            res["DgControlDisabledForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
            res["DgControlTrackBrush"] = CreateFrozenBrush(Color.FromArgb(0x24, 0x0F, 0x17, 0x2A));
            res["DgControlThumbBackgroundBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
            res["DgControlThumbBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x28, 0x0F, 0x17, 0x2A));
            res["DgComboPopupSurfaceBrush"] = CreateFrozenBrush(Color.FromArgb(0xF4, 0xF8, 0xFA, 0xFC));
            res["DgComboPopupBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x22, 0x0F, 0x17, 0x2A));
            res["DgComboItemHoverBrush"] = CreateFrozenBrush(Color.FromArgb(0x10, 0x0F, 0x17, 0x2A));
            res["DgComboItemSelectedBrush"] = CreateFrozenBrush(Color.FromArgb(0x18, 0x0A, 0x84, 0xFF));
            res["DgComboItemForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x11, 0x18, 0x27));
            res["DgComboItemHighlightForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x0F, 0x17, 0x2A));

            // Unified Frosted Glass Menu Palette (Light Mode)
            res["DgMenuSurfaceBrush"] = CreateFrozenBrush(Color.FromArgb(0xF4, 0xF8, 0xFA, 0xFC));
            res["DgMenuBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x22, 0x0F, 0x17, 0x2A));
            res["DgMenuHoverBrush"] = CreateFrozenBrush(Color.FromArgb(0x12, 0x0F, 0x17, 0x2A));
            res["DgMenuForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x11, 0x18, 0x27));
            res["DgMenuHighlightForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x0F, 0x17, 0x2A));
            res["DgMenuDisabledForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
            res["DgMenuSeparatorBrush"] = CreateFrozenBrush(Color.FromArgb(0x18, 0x0F, 0x17, 0x2A));

            // SettingsWindow dedicated high-contrast palette (Light Mode)
            res["DgSettingsNavForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x37, 0x41, 0x51));
            res["DgSettingsNavHoverForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x11, 0x18, 0x27));
            res["DgSettingsNavHoverBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x0D, 0x00, 0x00, 0x00));
            res["DgSettingsNavSelectedForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x11, 0x18, 0x27));
            res["DgSettingsNavSelectedBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x17, 0x00, 0x00, 0x00));
            res["DgSettingsTextPrimaryBrush"] = CreateFrozenBrush(Color.FromRgb(0x11, 0x18, 0x27));
            res["DgSettingsTextSecondaryBrush"] = CreateFrozenBrush(Color.FromRgb(0x4B, 0x55, 0x63));
            res["DgSettingsCardBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x08, 0x00, 0x00, 0x00));
            res["DgSettingsCardBorderBrush"] = CreateFrozenBrush(Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
            res["DgSettingsDividerBrush"] = CreateFrozenBrush(Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
            res["DgSettingsBadgeBackgroundBrush"] = CreateFrozenBrush(Color.FromArgb(0x1F, 0x0A, 0x84, 0xFF));
            res["DgSettingsBadgeForegroundBrush"] = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
            res["DgSettingsModalOverlayBrush"] = CreateFrozenBrush(Color.FromArgb(0x66, 0x0F, 0x17, 0x2A));
        }
    }

    public static SolidColorBrush CreateTintedSurfaceBrush(bool isDark, double opacity)
    {
        // Map user opacity cleanly: Dark default 0.35 -> rgba(18,20,26,0.35); Light default -> slightly brighter 0.38
        var effectiveOpacity = isDark
            ? Math.Clamp(opacity, 0.15, 0.88)
            : Math.Clamp(opacity + 0.03, 0.18, 0.90);
        var alpha = (byte)Math.Round(effectiveOpacity * 255);
        var color = isDark
            ? Color.FromArgb(alpha, 0x12, 0x14, 0x1A)
            : Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF);
        return CreateFrozenBrush(color);
    }

    private static LinearGradientBrush CreateDiagonalGlassBorderBrush(Color topLeft, Color mid, Color bottomRight)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        brush.GradientStops.Add(new GradientStop(topLeft, 0.0));
        brush.GradientStops.Add(new GradientStop(mid, 0.48));
        brush.GradientStops.Add(new GradientStop(bottomRight, 1.0));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateLiquidSheenBrush(Color top, Color mid, Color bottom)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.15, 0.0),
            EndPoint = new Point(0.85, 1.0)
        };
        brush.GradientStops.Add(new GradientStop(top, 0.0));
        brush.GradientStops.Add(new GradientStop(mid, 0.38));
        brush.GradientStops.Add(new GradientStop(bottom, 1.0));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}
