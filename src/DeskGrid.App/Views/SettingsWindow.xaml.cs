using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskGrid.App.Helpers;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;
using Microsoft.Win32;

namespace DeskGrid.App.Views;

public partial class SettingsWindow : Window
{
    private const string GitHubRepoUrl = "https://github.com/JINGSEN11/DeskGrid";

    private readonly AppConfig _config;
    private readonly ConfigService _configService;
    private readonly Action _onSettingsApplied;
    private readonly Action<double> _onGlobalBoxOpacityChanged;
    private readonly Action<double> _onDockScaleChanged;
    private readonly Action<double> _onDockMagnificationScaleChanged;
    private readonly Action<int, int> _onDockOffsetChanged;
    private readonly Action<AppConfig> _onConfigReplaced;
    private readonly Action _onOpenCategorizationGuide;
    private readonly Action _onEmergencyRestore;
    private readonly Action _onSafeExit;
    private readonly Action? _onFileDialogClosed;
    private readonly DispatcherTimer _sliderSaveDebounceTimer;
    private bool _hasPendingSliderSave;
    private bool _loading = true;
    private bool _aboutAssetsLoaded;

    public bool IsClosed { get; private set; }

    public SettingsWindow(
        AppConfig config,
        ConfigService configService,
        Action onSettingsApplied,
        Action<double> onGlobalBoxOpacityChanged,
        Action<double> onDockScaleChanged,
        Action<double> onDockMagnificationScaleChanged,
        Action<int, int> onDockOffsetChanged,
        Action<AppConfig> onConfigReplaced,
        Action onOpenCategorizationGuide,
        Action onEmergencyRestore,
        Action onSafeExit,
        Action? onFileDialogClosed = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _configService = configService ?? throw new ArgumentNullException(nameof(configService));
        _onSettingsApplied = onSettingsApplied ?? throw new ArgumentNullException(nameof(onSettingsApplied));
        _onGlobalBoxOpacityChanged = onGlobalBoxOpacityChanged ?? throw new ArgumentNullException(nameof(onGlobalBoxOpacityChanged));
        _onDockScaleChanged = onDockScaleChanged ?? throw new ArgumentNullException(nameof(onDockScaleChanged));
        _onDockMagnificationScaleChanged = onDockMagnificationScaleChanged ?? throw new ArgumentNullException(nameof(onDockMagnificationScaleChanged));
        _onDockOffsetChanged = onDockOffsetChanged ?? throw new ArgumentNullException(nameof(onDockOffsetChanged));
        _onConfigReplaced = onConfigReplaced ?? throw new ArgumentNullException(nameof(onConfigReplaced));
        _onOpenCategorizationGuide = onOpenCategorizationGuide ?? throw new ArgumentNullException(nameof(onOpenCategorizationGuide));
        _onEmergencyRestore = onEmergencyRestore ?? throw new ArgumentNullException(nameof(onEmergencyRestore));
        _onSafeExit = onSafeExit ?? throw new ArgumentNullException(nameof(onSafeExit));
        _onFileDialogClosed = onFileDialogClosed;

        EnsureConfigSections();

        _sliderSaveDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        _sliderSaveDebounceTimer.Tick += OnSliderSaveDebounceTick;

        InitializeComponent();

        SourceInitialized += OnSettingsSourceInitialized;
        Loaded += OnSettingsLoaded;

        LoadControlsFromConfig();
        ApplyThemeVisuals();
        _loading = false;
    }

    private void OnSliderSaveDebounceTick(object? sender, EventArgs e) => FlushPendingSliderSave();

    private void OnSettingsSourceInitialized(object? sender, EventArgs e) => ApplyThemeVisuals();

    private void OnSettingsLoaded(object sender, RoutedEventArgs e) => ApplyThemeVisuals();

    public void ApplyThemeVisuals()
    {
        if (IsClosed)
            return;

        EnsureConfigSections();
        var themePref = _config.Appearance.Theme;
        if (Application.Current is not null)
            ThemePalette.ApplyToApplication(Application.Current, themePref);

        var targetThemeMode = ThemePalette.ToWpfThemeMode(themePref);
        if (ThemeMode != targetThemeMode)
            ThemeMode = targetThemeMode;

        var isDark = ThemePalette.IsDarkMode(themePref);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0)
        {
            DwmBackdropService.ApplyWindowChrome(
                hwnd,
                _config.Appearance.Backdrop,
                isDark,
                roundedCorners: true,
                applySystemBackdrop: false);
        }

        SetResourceReference(ForegroundProperty, "DgSettingsTextPrimaryBrush");
        InvalidateVisual();
    }

    public void SetModalOverlayVisible(bool isVisible)
    {
        if (IsClosed || ModalBackdropOverlay is null)
            return;

        ModalBackdropOverlay.BeginAnimation(OpacityProperty, null);

        if (isVisible)
        {
            ModalBackdropOverlay.Opacity = 0.0;
            ModalBackdropOverlay.Visibility = Visibility.Visible;

            var fadeIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            ModalBackdropOverlay.BeginAnimation(OpacityProperty, fadeIn);
        }
        else
        {
            ModalBackdropOverlay.Visibility = Visibility.Collapsed;
            ModalBackdropOverlay.Opacity = 1.0;
        }
    }

    public void SyncFromConfig()
    {
        if (IsClosed || !IsInitialized)
            return;

        _loading = true;
        try
        {
            LoadControlsFromConfig();
            ApplyThemeVisuals();
        }
        finally
        {
            _loading = false;
        }
    }

    private void EnsureConfigSections()
    {
        _config.Appearance ??= new AppearanceSettings();
        _config.Behavior ??= new BehaviorSettings();
        _config.Dock ??= new DockConfig();
        _config.Dock.PinnedItems ??= [];
        _config.StartMenu ??= new StartMenuConfig();
        _config.StartMenu.Items ??= [];
        _config.DropShelf ??= new DropShelfSettings();
        _config.Boxes ??= [];
    }

    private void LoadAboutAssets()
    {
        if (_aboutAssetsLoaded || IsClosed)
            return;

        _aboutAssetsLoaded = true;
        var dpi = VisualTreeHelper.GetDpi(this);
        var scale = Math.Max(1.0, Math.Max(dpi.DpiScaleX, dpi.DpiScaleY));
        var iconDecodePx = Math.Clamp((int)Math.Ceiling(56 * scale), 56, 128);
        var qrDecodePx = Math.Clamp((int)Math.Ceiling(260 * scale), 240, 420);

        var appIcon = TryLoadAssetImage("app_256.png", iconDecodePx);
        if (appIcon is not null && AboutAppIcon is not null)
            AboutAppIcon.Source = appIcon;

        var wechatQr = TryLoadAssetImage("donate_wechat.png", qrDecodePx);
        var xhsQr = TryLoadAssetImage("social_xhs.png", qrDecodePx);

        var hasWechat = wechatQr is not null;
        var hasXhs = xhsQr is not null;

        if (WechatQrImage is not null)
            WechatQrImage.Source = wechatQr;
        if (XhsQrImage is not null)
            XhsQrImage.Source = xhsQr;

        if (WechatQrCard is not null)
            WechatQrCard.Visibility = hasWechat ? Visibility.Visible : Visibility.Collapsed;
        if (XhsQrCard is not null)
            XhsQrCard.Visibility = hasXhs ? Visibility.Visible : Visibility.Collapsed;
        if (QrCardsContainer is not null)
            QrCardsContainer.Visibility = (hasWechat || hasXhs) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnWechatQrClick(object sender, MouseButtonEventArgs e)
    {
        if (WechatQrImage?.Source is not ImageSource source)
            return;

        OpenQrPreview(source, "请我喝杯咖啡 ☕ · 微信赞赏码");
        e.Handled = true;
    }

    private void OnXhsQrClick(object sender, MouseButtonEventArgs e)
    {
        if (XhsQrImage?.Source is not ImageSource source)
            return;

        OpenQrPreview(source, "关注小红书 @Coldie.");
        e.Handled = true;
    }

    private void OpenQrPreview(ImageSource source, string title)
    {
        if (QrPreviewOverlay is null || QrPreviewImage is null)
            return;

        QrPreviewImage.Source = source;
        if (QrPreviewTitleText is not null)
            QrPreviewTitleText.Text = title;

        QrPreviewOverlay.BeginAnimation(OpacityProperty, null);
        QrPreviewOverlay.Opacity = 0.0;
        QrPreviewOverlay.Visibility = Visibility.Visible;

        var fadeIn = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        QrPreviewOverlay.BeginAnimation(OpacityProperty, fadeIn);
    }

    private void CloseQrPreview()
    {
        if (QrPreviewOverlay is null || QrPreviewOverlay.Visibility != Visibility.Visible)
            return;

        QrPreviewOverlay.BeginAnimation(OpacityProperty, null);
        QrPreviewOverlay.Visibility = Visibility.Collapsed;
        QrPreviewOverlay.Opacity = 1.0;
    }

    private void OnCloseQrPreview(object sender, MouseButtonEventArgs e)
    {
        CloseQrPreview();
        e.Handled = true;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && QrPreviewOverlay is { Visibility: Visibility.Visible })
        {
            CloseQrPreview();
            e.Handled = true;
        }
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
            // Resource not embedded; fall through to disk lookup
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
            // Gracefully ignore missing or unreadable image
        }

        return null;
    }

    private void LoadControlsFromConfig()
    {
        EnsureConfigSections();

        ThemeCombo.SelectedIndex = _config.Appearance.Theme switch
        {
            ThemePreference.Light => 1,
            ThemePreference.Dark => 2,
            _ => 0
        };
        BackdropCombo.SelectedIndex = _config.Appearance.Backdrop == BackdropPreference.Mica ? 1 : 0;

        var defaultOpacity = double.IsFinite(_config.Appearance.DefaultBoxOpacity)
            ? Math.Clamp(_config.Appearance.DefaultBoxOpacity, OpacitySlider.Minimum, OpacitySlider.Maximum)
            : 0.35;
        OpacitySlider.Value = defaultOpacity;
        OpacityValueText.Text = $"{Math.Round(defaultOpacity * 100)}%";

        StartupCheck.IsChecked = _config.Behavior.LaunchAtStartup;
        HideNativeDesktopIconsCheck.IsChecked = _config.HideNativeDesktopIcons;
        AutoRouteNewDesktopIconsCheck.IsChecked = _config.Behavior.AutoRouteNewDesktopIconsToInbox;
        DoubleClickDesktopCheck.IsChecked = _config.Behavior.DoubleClickDesktopToToggleBoxes;
        GridSnapCheck.IsChecked = _config.Behavior.EnableGridSnap;

        EnableDropShelfCheck.IsChecked = _config.DropShelf.IsEnabled;
        DropShelfEdgeRow.IsEnabled = _config.DropShelf.IsEnabled;
        DropShelfGlassPillCheck.IsEnabled = _config.DropShelf.IsEnabled;
        DropShelfGlassPillCheck.IsChecked = _config.DropShelf.UseGlassPillStyle;
        DropShelfEdgeCombo.SelectedIndex = _config.DropShelf.PreferredEdge switch
        {
            DropShelfPreferredEdge.Left => 1,
            DropShelfPreferredEdge.Right => 2,
            _ => 0
        };

        ShowDockCheck.IsChecked = _config.ShowDock;
        DockOptionsPanel.IsEnabled = _config.ShowDock;

        DockEdgeCombo.SelectedIndex = _config.Dock.DockEdge switch
        {
            DockEdge.Top => 1,
            DockEdge.Left => 2,
            DockEdge.Right => 3,
            _ => 0
        };

        DockLayerModeCombo.SelectedIndex = _config.Dock.LayerMode == DockLayerMode.DesktopOnly ? 1 : 0;

        var offsetX = Math.Clamp(_config.Dock.DockOffsetX, DockConfig.MinDockOffset, DockConfig.MaxDockOffset);
        var offsetY = Math.Clamp(_config.Dock.DockOffsetY, DockConfig.MinDockOffset, DockConfig.MaxDockOffset);
        DockOffsetXSlider.Value = offsetX;
        DockOffsetYSlider.Value = offsetY;
        DockOffsetXValueText.Text = FormatPixelOffset(offsetX);
        DockOffsetYValueText.Text = FormatPixelOffset(offsetY);

        MultiMonitorModeCombo.SelectedIndex = DockMultiMonitorModes.Normalize(_config.Dock.MultiMonitorMode) switch
        {
            DockMultiMonitorModes.AllMonitors => 1,
            DockMultiMonitorModes.FollowMouse => 2,
            _ => 0
        };

        var dockScale = DockLayoutMetrics.ClampScale(_config.Dock.DockScale);
        DockScaleSlider.Value = dockScale;
        DockScaleValueText.Text = $"{Math.Round(dockScale * 100)}%";

        MagnificationCheck.IsChecked = _config.Dock.EnableMagnification;

        var magScale = double.IsFinite(_config.Dock.MagnificationScale)
            ? Math.Clamp(_config.Dock.MagnificationScale, MagScaleSlider.Minimum, MagScaleSlider.Maximum)
            : 1.42;
        MagScaleSlider.Value = magScale;
        MagScaleValueText.Text = $"{magScale:0.00}x";
        WindowThumbnailPreviewCheck.IsChecked = _config.Dock.EnableWindowThumbnailPreview;
        WheelDesktopSwitchCheck.IsChecked = _config.Dock.EnableWheelDesktopSwitch;
        ShowDockDesktopIconsButtonCheck.IsChecked = _config.Dock.ShowDesktopIconsToggleButton;
        ShowDockSystemTrayButtonCheck.IsChecked = _config.Dock.ShowSystemTrayButton;

        FullscreenHideCheck.IsChecked = _config.Dock.AutoHideOnFullscreen;
        RevealOnBottomEdgeCheck.IsChecked = _config.Dock.RevealDockOnBottomEdge;
        RevealOnBottomEdgeCheck.IsEnabled = _config.Dock.AutoHideOnFullscreen || _config.Dock.LayerMode == DockLayerMode.DesktopOnly;
        HideTaskbarCheck.IsChecked = _config.Dock.AutoHideSystemTaskbar;
        UpdateTaskbarHintVisibility(_config.Dock.AutoHideSystemTaskbar);

        ShowDockClockCheck.IsChecked = _config.Dock.ShowDockClock;
        ClockOptionsPanel.IsEnabled = _config.Dock.ShowDockClock;
        Clock24HourCheck.IsChecked = _config.Dock.ClockUse24Hour;
        ClockShowSecondsCheck.IsChecked = _config.Dock.ClockShowSeconds;
        ClockShowDateCheck.IsChecked = _config.Dock.ClockShowDate;

        UseCustomStartPanelCheck.IsChecked = _config.StartMenu.UseCustomStartPanel;
        var iconSize = StartMenuConfig.ClampIconSize(_config.StartMenu.IconSize);
        StartMenuIconSizeSlider.Value = iconSize;
        StartMenuIconSizeValueText.Text = $"{iconSize} px";
    }

    private void UpdateTaskbarHintVisibility(bool isHideTaskbarEnabled)
    {
        if (TaskbarUncheckedHintText is not null)
            TaskbarUncheckedHintText.Visibility = isHideTaskbarEnabled ? Visibility.Collapsed : Visibility.Visible;
        if (TaskbarCheckedHintText is not null)
            TaskbarCheckedHintText.Visibility = isHideTaskbarEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnOpacitySliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized) return;
        EnsureConfigSections();

        var opacity = Math.Round(OpacitySlider.Value, 2);
        _config.Appearance.DefaultBoxOpacity = opacity;
        OpacityValueText.Text = $"{Math.Round(opacity * 100)}%";

        // Immediately sync background brush opacity across all currently open DesktopBoxWindow instances
        _onGlobalBoxOpacityChanged(opacity);

        ScheduleDebouncedSliderSave();
    }

    private void OnDockScaleSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized) return;
        EnsureConfigSections();

        var scale = DockLayoutMetrics.ClampScale(DockScaleSlider.Value);
        _config.Dock.DockScale = scale;
        DockScaleValueText.Text = $"{Math.Round(scale * 100)}%";

        // Real-time proportional scaling preview across all visible Dock instances
        _onDockScaleChanged(scale);

        ScheduleDebouncedSliderSave();
    }

    private void OnMagScaleSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized) return;
        EnsureConfigSections();

        var scale = Math.Round(MagScaleSlider.Value, 2);
        _config.Dock.MagnificationScale = scale;
        MagScaleValueText.Text = $"{scale:0.00}x";

        // Lightweight live update without re-templating SettingsWindow or dropping Slider mouse capture
        _onDockMagnificationScaleChanged(scale);

        ScheduleDebouncedSliderSave();
    }

    private static string FormatPixelOffset(int px) =>
        px > 0 ? $"+{px} px" : $"{px} px";

    private void OnDockOffsetSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized) return;
        EnsureConfigSections();

        var offsetX = Math.Clamp((int)Math.Round(DockOffsetXSlider.Value), DockConfig.MinDockOffset, DockConfig.MaxDockOffset);
        var offsetY = Math.Clamp((int)Math.Round(DockOffsetYSlider.Value), DockConfig.MinDockOffset, DockConfig.MaxDockOffset);

        _config.Dock.DockOffsetX = offsetX;
        _config.Dock.DockOffsetY = offsetY;
        DockOffsetXValueText.Text = FormatPixelOffset(offsetX);
        DockOffsetYValueText.Text = FormatPixelOffset(offsetY);

        _onDockOffsetChanged(offsetX, offsetY);
        ScheduleDebouncedSliderSave();
    }

    private void OnStartMenuIconSizeSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized) return;
        EnsureConfigSections();

        var size = StartMenuConfig.ClampIconSize((int)Math.Round(StartMenuIconSizeSlider.Value));
        _config.StartMenu.IconSize = size;
        StartMenuIconSizeValueText.Text = $"{size} px";
        ScheduleDebouncedSliderSave();
    }

    private void OnResetDockOffset(object sender, RoutedEventArgs e)
    {
        EnsureConfigSections();

        _loading = true;
        try
        {
            DockOffsetXSlider.Value = 0;
            DockOffsetYSlider.Value = 0;
            DockOffsetXValueText.Text = FormatPixelOffset(0);
            DockOffsetYValueText.Text = FormatPixelOffset(0);
        }
        finally
        {
            _loading = false;
        }

        _config.Dock.DockOffsetX = 0;
        _config.Dock.DockOffsetY = 0;

        _sliderSaveDebounceTimer.Stop();
        _hasPendingSliderSave = false;
        _configService.Save(_config);
        _onDockOffsetChanged(0, 0);
    }

    private void ScheduleDebouncedSliderSave()
    {
        _hasPendingSliderSave = true;
        _sliderSaveDebounceTimer.Stop();
        _sliderSaveDebounceTimer.Start();
    }

    private void FlushPendingSliderSave()
    {
        _sliderSaveDebounceTimer?.Stop();
        if (!_hasPendingSliderSave)
            return;

        _hasPendingSliderSave = false;
        _configService.Save(_config);
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsInitialized) return;
        EnsureConfigSections();

        if (ThemeCombo.SelectedItem is ComboBoxItem themeItem && themeItem.Tag is string themeTag &&
            Enum.TryParse<ThemePreference>(themeTag, out var themePref))
        {
            _config.Appearance.Theme = themePref;
        }

        if (BackdropCombo.SelectedItem is ComboBoxItem bdItem && bdItem.Tag is string bdTag &&
            Enum.TryParse<BackdropPreference>(bdTag, out var bdPref))
        {
            _config.Appearance.Backdrop = bdPref;
        }

        _config.Behavior.LaunchAtStartup = StartupCheck.IsChecked == true;
        _config.HideNativeDesktopIcons = HideNativeDesktopIconsCheck.IsChecked == true;
        _config.Behavior.AutoRouteNewDesktopIconsToInbox = AutoRouteNewDesktopIconsCheck.IsChecked == true;
        _config.Behavior.DoubleClickDesktopToToggleBoxes = DoubleClickDesktopCheck.IsChecked == true;
        _config.Behavior.EnableGridSnap = GridSnapCheck.IsChecked == true;

        _config.DropShelf.IsEnabled = EnableDropShelfCheck.IsChecked == true;
        DropShelfEdgeRow.IsEnabled = _config.DropShelf.IsEnabled;
        DropShelfGlassPillCheck.IsEnabled = _config.DropShelf.IsEnabled;
        _config.DropShelf.UseGlassPillStyle = DropShelfGlassPillCheck.IsChecked == true;
        if (DropShelfEdgeCombo.SelectedItem is ComboBoxItem shelfEdgeItem &&
            shelfEdgeItem.Tag is string shelfEdgeTag &&
            Enum.TryParse<DropShelfPreferredEdge>(shelfEdgeTag, out var shelfPreferredEdge))
        {
            _config.DropShelf.PreferredEdge = shelfPreferredEdge;
        }

        _config.ShowDock = ShowDockCheck.IsChecked == true;
        _config.Dock.Enabled = _config.ShowDock;
        DockOptionsPanel.IsEnabled = _config.ShowDock;

        if (DockEdgeCombo.SelectedItem is ComboBoxItem edgeItem && edgeItem.Tag is string edgeTag &&
            Enum.TryParse<DockEdge>(edgeTag, out var dockEdge))
        {
            _config.Dock.DockEdge = dockEdge;
        }

        if (DockLayerModeCombo.SelectedItem is ComboBoxItem layerItem && layerItem.Tag is string layerTag &&
            Enum.TryParse<DockLayerMode>(layerTag, out var layerMode))
        {
            _config.Dock.LayerMode = layerMode;
        }

        _config.Dock.DockOffsetX = Math.Clamp((int)Math.Round(DockOffsetXSlider.Value), DockConfig.MinDockOffset, DockConfig.MaxDockOffset);
        _config.Dock.DockOffsetY = Math.Clamp((int)Math.Round(DockOffsetYSlider.Value), DockConfig.MinDockOffset, DockConfig.MaxDockOffset);
        DockOffsetXValueText.Text = FormatPixelOffset(_config.Dock.DockOffsetX);
        DockOffsetYValueText.Text = FormatPixelOffset(_config.Dock.DockOffsetY);

        if (MultiMonitorModeCombo.SelectedItem is ComboBoxItem monitorItem && monitorItem.Tag is string modeTag)
            _config.Dock.MultiMonitorMode = DockMultiMonitorModes.Normalize(modeTag);

        _config.Dock.DockScale = DockLayoutMetrics.ClampScale(DockScaleSlider.Value);
        DockScaleValueText.Text = $"{Math.Round(_config.Dock.DockScale * 100)}%";

        _config.Dock.EnableMagnification = MagnificationCheck.IsChecked == true;
        _config.Dock.MagnificationScale = Math.Round(MagScaleSlider.Value, 2);
        MagScaleValueText.Text = $"{_config.Dock.MagnificationScale:0.00}x";
        _config.Dock.EnableWindowThumbnailPreview = WindowThumbnailPreviewCheck.IsChecked == true;
        _config.Dock.EnableWheelDesktopSwitch = WheelDesktopSwitchCheck.IsChecked == true;
        _config.Dock.ShowDesktopIconsToggleButton = ShowDockDesktopIconsButtonCheck.IsChecked == true;
        _config.Dock.ShowSystemTrayButton = ShowDockSystemTrayButtonCheck.IsChecked == true;
        _config.Dock.AutoHideOnFullscreen = FullscreenHideCheck.IsChecked == true;
        RevealOnBottomEdgeCheck.IsEnabled = _config.Dock.AutoHideOnFullscreen || _config.Dock.LayerMode == DockLayerMode.DesktopOnly;
        _config.Dock.RevealDockOnBottomEdge = RevealOnBottomEdgeCheck.IsChecked == true;
        _config.Dock.AutoHideSystemTaskbar = HideTaskbarCheck.IsChecked == true;
        UpdateTaskbarHintVisibility(_config.Dock.AutoHideSystemTaskbar);

        _config.Dock.ShowDockClock = ShowDockClockCheck.IsChecked == true;
        ClockOptionsPanel.IsEnabled = _config.Dock.ShowDockClock;
        _config.Dock.ClockUse24Hour = Clock24HourCheck.IsChecked == true;
        _config.Dock.ClockShowSeconds = ClockShowSecondsCheck.IsChecked == true;
        _config.Dock.ClockShowDate = ClockShowDateCheck.IsChecked == true;

        _config.StartMenu.UseCustomStartPanel = UseCustomStartPanelCheck.IsChecked == true;

        _sliderSaveDebounceTimer.Stop();
        _hasPendingSliderSave = false;
        _configService.Save(_config);
        _onSettingsApplied();
        ApplyThemeVisuals();
    }

    private void OnOpenCategorizationGuide(object sender, RoutedEventArgs e)
    {
        FlushPendingSliderSave();
        _onOpenCategorizationGuide();
    }

    private void OnOpenGitHub(object sender, RoutedEventArgs e)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = GitHubRepoUrl,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[DeskGrid] Failed to open GitHub URL: {ex}");
            MessageBox.Show(this, $"无法打开浏览器：{ex.Message}", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnExportConfig(object sender, RoutedEventArgs e)
    {
        FlushPendingSliderSave();
        var dlg = new SaveFileDialog
        {
            Title = "导出 DeskGrid 配置",
            Filter = "DeskGrid 配置文件 (*.deskgrid)|*.deskgrid|JSON 文件 (*.json)|*.json",
            FileName = $"DeskGrid-Backup-{DateTime.Now:yyyyMMdd}.deskgrid"
        };

        try
        {
            if (dlg.ShowDialog(this) == true)
            {
                try
                {
                    _configService.ExportTo(dlg.FileName, _config);
                    MessageBox.Show(this, "配置导出成功。", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"导出失败：{ex.Message}", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
        finally
        {
            _onFileDialogClosed?.Invoke();
        }
    }

    private void OnImportConfig(object sender, RoutedEventArgs e)
    {
        _sliderSaveDebounceTimer.Stop();
        _hasPendingSliderSave = false;
        var dlg = new OpenFileDialog
        {
            Title = "导入 DeskGrid 配置",
            Filter = "DeskGrid 配置文件 (*.deskgrid;*.json)|*.deskgrid;*.json|所有文件 (*.*)|*.*"
        };

        try
        {
            if (dlg.ShowDialog(this) == true)
            {
                try
                {
                    var imported = _configService.ImportFrom(dlg.FileName);
                    _onConfigReplaced(imported);
                    MessageBox.Show(this, "配置导入成功，桌面与 Dock 已刷新。", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Information);
                    Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"导入失败：{ex.Message}", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
        finally
        {
            _onFileDialogClosed?.Invoke();
        }
    }

    private void OnOpenConfigFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = _configService.ConfigDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[DeskGrid] Failed to open config directory: {ex}");
            MessageBox.Show(this, $"无法打开配置目录：{ex.Message}", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnEmergencyRestore(object sender, RoutedEventArgs e)
    {
        _loading = true;
        HideTaskbarCheck.IsChecked = false;
        HideNativeDesktopIconsCheck.IsChecked = false;
        _config.Dock.AutoHideSystemTaskbar = false;
        _config.HideNativeDesktopIcons = false;
        UpdateTaskbarHintVisibility(false);
        _loading = false;

        _sliderSaveDebounceTimer.Stop();
        _hasPendingSliderSave = false;
        _configService.Save(_config);
        _onEmergencyRestore();
        MessageBox.Show(this, "已恢复系统任务栏与原生桌面图标显示。", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnResetDefaults(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            this,
            "确定重置为初始默认布局吗？（不会删除磁盘上的任何真实文件）",
            "DeskGrid",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm == MessageBoxResult.Yes)
        {
            _sliderSaveDebounceTimer.Stop();
            _hasPendingSliderSave = false;
            var fresh = FirstRunInitializer.CreateDefaultConfig(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);
            fresh.HasCompletedFirstRunPrompt = true;
            _configService.Save(fresh);
            _onConfigReplaced(fresh);
            Close();
        }
    }

    private void OnNavSectionChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || AppearanceSection is null || DockSection is null || StartMenuSection is null || BackupSection is null || AboutSection is null)
            return;

        AppearanceSection.Visibility = NavAppearanceRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        DockSection.Visibility = NavDockRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        StartMenuSection.Visibility = NavStartMenuRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BackupSection.Visibility = NavBackupRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        var showAbout = NavAboutRadio.IsChecked == true;
        AboutSection.Visibility = showAbout ? Visibility.Visible : Visibility.Collapsed;
        if (showAbout && !_aboutAssetsLoaded)
            LoadAboutAssets();
    }

    private void OnSafeExit(object sender, RoutedEventArgs e)
    {
        FlushPendingSliderSave();
        _onSafeExit();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e) => FlushPendingSliderSave();

    protected override void OnClosed(EventArgs e)
    {
        FlushPendingSliderSave();
        IsClosed = true;
        _sliderSaveDebounceTimer.Stop();
        _sliderSaveDebounceTimer.Tick -= OnSliderSaveDebounceTick;
        SourceInitialized -= OnSettingsSourceInitialized;
        Loaded -= OnSettingsLoaded;
        ModalBackdropOverlay?.BeginAnimation(OpacityProperty, null);
        QrPreviewOverlay?.BeginAnimation(OpacityProperty, null);
        if (AboutAppIcon is not null) AboutAppIcon.Source = null;
        if (WechatQrImage is not null) WechatQrImage.Source = null;
        if (XhsQrImage is not null) XhsQrImage.Source = null;
        if (QrPreviewImage is not null) QrPreviewImage.Source = null;
        base.OnClosed(e);
    }
}
