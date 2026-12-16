using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskGrid.App.Helpers;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Views;

public partial class FirstRunWelcomeDialog : Window
{
    private readonly DesktopScanResult _scanResult;
    private readonly ThemePreference _themePreference;

    public bool ShouldOrganizeDesktop { get; private set; }

    public FirstRunWelcomeDialog(DesktopScanResult scanResult, ThemePreference themePreference)
    {
        _scanResult = scanResult ?? throw new ArgumentNullException(nameof(scanResult));
        _themePreference = themePreference;

        InitializeComponent();

        LoadAppLogo();
        ApplyThemeVisuals();
        PopulateScanSummary();

        Loaded += OnDialogLoaded;
        ContentRendered += OnDialogContentRendered;
    }

    private void OnDialogLoaded(object sender, RoutedEventArgs e)
    {
        BringToFrontAndFocus();
    }

    private void OnDialogContentRendered(object? sender, EventArgs e)
    {
        BringToFrontAndFocus();
    }

    private void BringToFrontAndFocus()
    {
        DesktopHostService.BringWindowToForeground(this);
        Activate();
        Focus();

        if (OrganizeNowButton.IsEnabled)
            OrganizeNowButton.Focus();
        else
            UseDefaultButton.Focus();
    }

    private void LoadAppLogo()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var decodePx = Math.Clamp((int)Math.Ceiling(56 * Math.Max(1.0, Math.Max(dpi.DpiScaleX, dpi.DpiScaleY))), 56, 128);
        var bmp = TryLoadAssetImage("app_256.png", decodePx);
        if (bmp is not null)
            AppLogoImage.Source = bmp;
    }

    protected override void OnClosed(EventArgs e)
    {
        Loaded -= OnDialogLoaded;
        ContentRendered -= OnDialogContentRendered;
        if (AppLogoImage is not null)
            AppLogoImage.Source = null;
        base.OnClosed(e);
    }

    private void ApplyThemeVisuals()
    {
        var isDark = ThemePalette.IsDarkMode(_themePreference);

        if (isDark)
        {
            CardShadowBackdrop.Background = CreateFrozenBrush(Color.FromArgb(0xEE, 0x18, 0x1B, 0x23));
            CardSheenOverlay.Background = CreateSheenBrush(
                Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF));
            CardBorder.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));

            WelcomeTitleText.Foreground = CreateFrozenBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
            WelcomeSubtitleText.Foreground = CreateFrozenBrush(Color.FromRgb(0xA3, 0xAE, 0xBF));
            ScanSummaryText.Foreground = CreateFrozenBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
            SafeHintText.Foreground = CreateFrozenBrush(Color.FromRgb(0x9C, 0xA8, 0xBA));
            CloseButton.Foreground = CreateFrozenBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));

            SummaryPanelBorder.Background = CreateFrozenBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
            SummaryPanelBorder.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
            SummaryDivider.Background = CreateFrozenBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));

            UseDefaultButton.Background = CreateFrozenBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            UseDefaultButton.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            UseDefaultButton.Foreground = CreateFrozenBrush(Color.FromRgb(0xE5, 0xE7, 0xEB));
        }
        else
        {
            CardShadowBackdrop.Background = CreateFrozenBrush(Color.FromArgb(0xF5, 0xF8, 0xFA, 0xFC));
            CardSheenOverlay.Background = CreateSheenBrush(
                Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF));
            CardBorder.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x24, 0x0F, 0x17, 0x2A));

            WelcomeTitleText.Foreground = CreateFrozenBrush(Color.FromRgb(0x0F, 0x17, 0x2A));
            WelcomeSubtitleText.Foreground = CreateFrozenBrush(Color.FromRgb(0x47, 0x55, 0x69));
            ScanSummaryText.Foreground = CreateFrozenBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
            SafeHintText.Foreground = CreateFrozenBrush(Color.FromRgb(0x4B, 0x55, 0x63));
            CloseButton.Foreground = CreateFrozenBrush(Color.FromRgb(0x47, 0x55, 0x69));

            SummaryPanelBorder.Background = CreateFrozenBrush(Color.FromArgb(0x0A, 0x0F, 0x17, 0x2A));
            SummaryPanelBorder.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x18, 0x0F, 0x17, 0x2A));
            SummaryDivider.Background = CreateFrozenBrush(Color.FromArgb(0x16, 0x0F, 0x17, 0x2A));

            UseDefaultButton.Background = CreateFrozenBrush(Color.FromArgb(0x0D, 0x0F, 0x17, 0x2A));
            UseDefaultButton.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x22, 0x0F, 0x17, 0x2A));
            UseDefaultButton.Foreground = CreateFrozenBrush(Color.FromRgb(0x1F, 0x29, 0x37));
        }
    }

    private void PopulateScanSummary()
    {
        if (_scanResult.TotalCount > 0)
        {
            var format = GetLocalizedString(
                "StrFirstRunScanSummaryFormat",
                "欢迎使用 DeskGrid！检测到桌面共有 {0} 个快捷方式与文件，是否立即按类型无损归类进毛玻璃盒子？（不改动磁盘原文件路径）");
            ScanSummaryText.Text = string.Format(format, _scanResult.TotalCount);

            var isDark = ThemePalette.IsDarkMode(_themePreference);
            var chipBg = CreateFrozenBrush(isDark
                ? Color.FromArgb(0x1F, 0x6C, 0xD4, 0xFF)
                : Color.FromArgb(0x1A, 0x0A, 0x84, 0xFF));
            var chipBorder = CreateFrozenBrush(isDark
                ? Color.FromArgb(0x38, 0x6C, 0xD4, 0xFF)
                : Color.FromArgb(0x32, 0x0A, 0x84, 0xFF));
            var chipFg = CreateFrozenBrush(isDark
                ? Color.FromRgb(0xA6, 0xE1, 0xFF)
                : Color.FromRgb(0x07, 0x62, 0xC8));

            CategoryChipsPanel.Children.Clear();
            foreach (var cat in _scanResult.CategorySummaries)
            {
                var displayTitle = CategorizationGuideDialog.GetLocalizedCategoryTitle(cat.Category, cat.DefaultTitle);
                var chip = new Border
                {
                    Background = chipBg,
                    BorderBrush = chipBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(9, 3, 9, 3),
                    Margin = new Thickness(0, 0, 6, 6),
                    Child = new TextBlock
                    {
                        Text = $"{displayTitle} · {cat.ItemCount}",
                        FontSize = 11.5,
                        FontWeight = FontWeights.Medium,
                        Foreground = chipFg
                    }
                };
                CategoryChipsPanel.Children.Add(chip);
            }

            CategoryChipsPanel.Visibility = _scanResult.CategorySummaries.Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
            OrganizeNowButton.IsEnabled = true;
        }
        else
        {
            ScanSummaryText.Text = GetLocalizedString(
                "StrFirstRunScanEmpty",
                "检测到当前桌面非常整洁，暂无待归类的快捷方式或文件。你可以直接使用标准默认布局开始体验。");
            CategoryChipsPanel.Visibility = Visibility.Collapsed;
            OrganizeNowButton.IsEnabled = false;
            OrganizeNowButton.IsDefault = false;
            UseDefaultButton.IsDefault = true;
        }
    }

    private void OnOrganizeNowClick(object sender, RoutedEventArgs e)
    {
        ShouldOrganizeDesktop = true;
        DialogResult = true;
    }

    private void OnUseDefaultClick(object sender, RoutedEventArgs e)
    {
        ShouldOrganizeDesktop = false;
        DialogResult = false;
    }

    private void OnDialogPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            ShouldOrganizeDesktop = false;
            DialogResult = false;
        }
    }

    private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not Button)
        {
            try { DragMove(); } catch { }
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

    private static BitmapImage? TryLoadAssetImage(string fileName, int decodePixelWidth)
    {
        try
        {
            var packUri = new Uri($"pack://application:,,,/Assets/{fileName}", UriKind.Absolute);
            var streamInfo = Application.GetResourceStream(packUri);
            if (streamInfo?.Stream is not null)
            {
                using var stream = streamInfo.Stream;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                if (decodePixelWidth > 0)
                    bmp.DecodePixelWidth = decodePixelWidth;
                bmp.StreamSource = stream;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }
        catch
        {
            // Fall through to disk lookup
        }

        try
        {
            var diskPath = Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
            if (File.Exists(diskPath))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                if (decodePixelWidth > 0)
                    bmp.DecodePixelWidth = decodePixelWidth;
                bmp.UriSource = new Uri(diskPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }
        catch
        {
            // Ignore missing asset
        }

        return null;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateSheenBrush(Color top, Color mid, Color bottom)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.15, 0.0),
            EndPoint = new Point(0.85, 1.0)
        };
        brush.GradientStops.Add(new GradientStop(top, 0.0));
        brush.GradientStops.Add(new GradientStop(mid, 0.4));
        brush.GradientStops.Add(new GradientStop(bottom, 1.0));
        brush.Freeze();
        return brush;
    }
}
