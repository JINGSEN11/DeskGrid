using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DeskGrid.App.Helpers;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Views;

public partial class CategorizationGuideDialog : Window
{
    private sealed class CategoryRowBinding
    {
        public required DesktopCategory Category { get; init; }
        public required Border RowCard { get; init; }
        public required CheckBox ToggleCheck { get; init; }
        public required TextBox TitleTextBox { get; init; }
        public required string DefaultTitle { get; init; }
    }

    private readonly DesktopScanResult _scanResult;
    private readonly ThemePreference _themePreference;
    private readonly bool _showReplaceOption;
    private readonly List<CategoryRowBinding> _rows = [];

    public IReadOnlyList<DesktopCategorySelection> SelectedGroups { get; private set; } = [];
    public bool ReplaceExistingBoxes { get; private set; } = true;

    public CategorizationGuideDialog(
        DesktopScanResult scanResult,
        ThemePreference themePreference,
        bool showReplaceOption = false)
    {
        _scanResult = scanResult ?? throw new ArgumentNullException(nameof(scanResult));
        _themePreference = themePreference;
        _showReplaceOption = showReplaceOption;

        InitializeComponent();

        ReplaceExistingCheckBox.Visibility = _showReplaceOption ? Visibility.Visible : Visibility.Collapsed;
        ReplaceExistingCheckBox.IsChecked = true;

        ApplyResponsiveMaxHeight();
        ApplyThemeVisuals();
        PopulateCategoryRows();

        Loaded += (_, _) => BringToFrontAndFocus();
        ContentRendered += (_, _) => BringToFrontAndFocus();
    }

    private void ApplyResponsiveMaxHeight()
    {
        var workAreaHeight = SystemParameters.WorkArea.Height;
        if (workAreaHeight <= 0 || double.IsNaN(workAreaHeight) || double.IsInfinity(workAreaHeight))
            return;

        // Keep dialog comfortably within screen work area even on 150%/175% HiDPI laptops
        var dialogMaxHeight = Math.Clamp(workAreaHeight - 48.0, 420.0, 660.0);
        MaxHeight = dialogMaxHeight;

        var chromeReserve = _showReplaceOption ? 336.0 : 306.0;
        GroupsScrollViewer.MaxHeight = Math.Clamp(dialogMaxHeight - chromeReserve, 160.0, 340.0);
    }

    private void OnGroupsScrollViewerPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Prevent inner single-line TextBox PART_ContentHost from swallowing vertical wheel scrolling
        if (e.Delta == 0 || GroupsScrollViewer.ScrollableHeight <= 0)
            return;

        var targetOffset = Math.Clamp(
            GroupsScrollViewer.VerticalOffset - e.Delta * 0.45,
            0.0,
            GroupsScrollViewer.ScrollableHeight);
        GroupsScrollViewer.ScrollToVerticalOffset(targetOffset);
        e.Handled = true;
    }

    private void BringToFrontAndFocus()
    {
        DesktopHostService.BringWindowToForeground(this);
        Activate();
        Focus();
    }

    private void ApplyThemeVisuals()
    {
        var isDark = ThemePalette.IsDarkMode(_themePreference);

        if (isDark)
        {
            CardShadowBackdrop.Background = CreateFrozenBrush(Color.FromArgb(0xF0, 0x18, 0x1B, 0x23));
            CardSheenOverlay.Background = CreateSheenBrush(
                Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF));
            CardBorder.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));

            HeaderBadgeBorder.Background = CreateFrozenBrush(Color.FromArgb(0x28, 0x0A, 0x84, 0xFF));
            GuideTitleText.Foreground = CreateFrozenBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
            GuideSubtitleText.Foreground = CreateFrozenBrush(Color.FromRgb(0xA3, 0xAE, 0xBF));
            ScanSummaryText.Foreground = CreateFrozenBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            EmptyStateText.Foreground = CreateFrozenBrush(Color.FromRgb(0x9C, 0xA8, 0xBA));
            SafeHintText.Foreground = CreateFrozenBrush(Color.FromRgb(0x9C, 0xA8, 0xBA));
            ReplaceExistingCheckBox.Foreground = CreateFrozenBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            CloseButton.Foreground = CreateFrozenBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));

            ListContainerBorder.Background = CreateFrozenBrush(Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF));
            ListContainerBorder.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));

            CancelButton.Background = CreateFrozenBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            CancelButton.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            CancelButton.Foreground = CreateFrozenBrush(Color.FromRgb(0xE5, 0xE7, 0xEB));
        }
        else
        {
            CardShadowBackdrop.Background = CreateFrozenBrush(Color.FromArgb(0xF7, 0xF8, 0xFA, 0xFC));
            CardSheenOverlay.Background = CreateSheenBrush(
                Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF));
            CardBorder.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x24, 0x0F, 0x17, 0x2A));

            HeaderBadgeBorder.Background = CreateFrozenBrush(Color.FromArgb(0x1C, 0x0A, 0x84, 0xFF));
            GuideTitleText.Foreground = CreateFrozenBrush(Color.FromRgb(0x0F, 0x17, 0x2A));
            GuideSubtitleText.Foreground = CreateFrozenBrush(Color.FromRgb(0x47, 0x55, 0x69));
            ScanSummaryText.Foreground = CreateFrozenBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
            EmptyStateText.Foreground = CreateFrozenBrush(Color.FromRgb(0x64, 0x74, 0x8B));
            SafeHintText.Foreground = CreateFrozenBrush(Color.FromRgb(0x4B, 0x55, 0x63));
            ReplaceExistingCheckBox.Foreground = CreateFrozenBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
            CloseButton.Foreground = CreateFrozenBrush(Color.FromRgb(0x47, 0x55, 0x69));

            ListContainerBorder.Background = CreateFrozenBrush(Color.FromArgb(0x08, 0x0F, 0x17, 0x2A));
            ListContainerBorder.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x16, 0x0F, 0x17, 0x2A));

            CancelButton.Background = CreateFrozenBrush(Color.FromArgb(0x0D, 0x0F, 0x17, 0x2A));
            CancelButton.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x22, 0x0F, 0x17, 0x2A));
            CancelButton.Foreground = CreateFrozenBrush(Color.FromRgb(0x1F, 0x29, 0x37));
        }
    }

    private void PopulateCategoryRows()
    {
        _rows.Clear();
        GroupsStackPanel.Children.Clear();

        if (_scanResult.TotalCount <= 0 || _scanResult.CategorySummaries.Count == 0)
        {
            ScanSummaryText.Text = GetLocalizedString(
                "StrCatGuideEmpty",
                "当前桌面暂无待整理的文件或快捷方式。");
            GroupsScrollViewer.Visibility = Visibility.Collapsed;
            EmptyStateText.Visibility = Visibility.Visible;
            ConfirmButton.IsEnabled = false;
            return;
        }

        var summaryFmt = GetLocalizedString(
            "StrCatGuideScanSummaryFormat",
            "共扫描到 {0} 个桌面项目（个人桌面与公共桌面），以下为非空候选分组：");
        ScanSummaryText.Text = string.Format(summaryFmt, _scanResult.TotalCount);

        GroupsScrollViewer.Visibility = Visibility.Visible;
        EmptyStateText.Visibility = Visibility.Collapsed;

        var isDark = ThemePalette.IsDarkMode(_themePreference);
        var rowBg = CreateFrozenBrush(isDark
            ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
        var rowBorder = CreateFrozenBrush(isDark
            ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x1C, 0x0F, 0x17, 0x2A));
        var inputBg = CreateFrozenBrush(isDark
            ? Color.FromArgb(0x1E, 0x00, 0x00, 0x00)
            : Color.FromArgb(0xF5, 0xF1, 0xF5, 0xF9));
        var inputBorder = CreateFrozenBrush(isDark
            ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x28, 0x0F, 0x17, 0x2A));
        var inputFg = CreateFrozenBrush(isDark
            ? Color.FromRgb(0xF8, 0xFA, 0xFC)
            : Color.FromRgb(0x0F, 0x17, 0x2A));
        var previewFg = CreateFrozenBrush(isDark
            ? Color.FromRgb(0x94, 0xA3, 0xB8)
            : Color.FromRgb(0x64, 0x74, 0x8B));
        var badgeBg = CreateFrozenBrush(isDark
            ? Color.FromArgb(0x24, 0x6C, 0xD4, 0xFF)
            : Color.FromArgb(0x18, 0x0A, 0x84, 0xFF));
        var badgeFg = CreateFrozenBrush(isDark
            ? Color.FromRgb(0x93, 0xDD, 0xFF)
            : Color.FromRgb(0x07, 0x62, 0xC8));
        var iconFg = CreateFrozenBrush(isDark
            ? Color.FromRgb(0x6C, 0xD4, 0xFF)
            : Color.FromRgb(0x0A, 0x84, 0xFF));

        var countFmt = GetLocalizedString("StrCatGuideItemCountFormat", "{0} 项");
        var previewSeparator = GetLocalizedString("StrCatGuidePreviewSeparator", "、");
        var textBoxStyle = (Style)FindResource("GuideTitleTextBoxStyle");

        for (var i = 0; i < _scanResult.CategorySummaries.Count; i++)
        {
            var summary = _scanResult.CategorySummaries[i];
            var localizedTitle = GetLocalizedCategoryTitle(summary.Category, summary.DefaultTitle);

            var sampleNames = _scanResult.Entries
                .Where(e => e.Category == summary.Category)
                .OrderBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .Take(4)
                .Select(e => e.DisplayName)
                .ToList();
            var previewText = sampleNames.Count > 0
                ? string.Join(previewSeparator, sampleNames) + (summary.ItemCount > sampleNames.Count ? " ..." : string.Empty)
                : string.Empty;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var checkBox = new CheckBox
            {
                IsChecked = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 10, 0),
                Cursor = Cursors.Hand
            };
            Grid.SetColumn(checkBox, 0);
            grid.Children.Add(checkBox);

            var glyph = new TextBlock
            {
                Text = GetCategoryGlyph(summary.Category),
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 16,
                Foreground = iconFg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(glyph, 1);
            grid.Children.Add(glyph);

            var nameAndPreview = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };

            var titleBox = new TextBox
            {
                Text = localizedTitle,
                MaxLength = 32,
                Style = textBoxStyle,
                Background = inputBg,
                BorderBrush = inputBorder,
                Foreground = inputFg,
                CaretBrush = inputFg,
                ToolTip = GetLocalizedString("StrCatGuideNamePlaceholder", "输入盒子名称")
            };
            nameAndPreview.Children.Add(titleBox);

            if (!string.IsNullOrEmpty(previewText))
            {
                nameAndPreview.Children.Add(new TextBlock
                {
                    Text = previewText,
                    FontSize = 11.2,
                    Foreground = previewFg,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(2, 4, 0, 0)
                });
            }

            Grid.SetColumn(nameAndPreview, 2);
            grid.Children.Add(nameAndPreview);

            var countBadge = new Border
            {
                Background = badgeBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 4, 10, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = string.Format(countFmt, summary.ItemCount),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = badgeFg
                }
            };
            Grid.SetColumn(countBadge, 3);
            grid.Children.Add(countBadge);

            var rowCard = new Border
            {
                Background = rowBg,
                BorderBrush = rowBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, i == _scanResult.CategorySummaries.Count - 1 ? 0 : 8),
                Child = grid
            };

            var binding = new CategoryRowBinding
            {
                Category = summary.Category,
                RowCard = rowCard,
                ToggleCheck = checkBox,
                TitleTextBox = titleBox,
                DefaultTitle = localizedTitle
            };

            checkBox.Checked += (_, _) => UpdateRowVisualState(binding);
            checkBox.Unchecked += (_, _) => UpdateRowVisualState(binding);

            _rows.Add(binding);
            GroupsStackPanel.Children.Add(rowCard);
        }

        UpdateConfirmButtonState();
    }

    private void UpdateRowVisualState(CategoryRowBinding binding)
    {
        var isChecked = binding.ToggleCheck.IsChecked == true;
        binding.TitleTextBox.IsEnabled = isChecked;
        binding.RowCard.Opacity = isChecked ? 1.0 : 0.56;
        UpdateConfirmButtonState();
    }

    private void UpdateConfirmButtonState()
    {
        var selectedCount = _rows.Count(r => r.ToggleCheck.IsChecked == true);
        ConfirmButton.IsEnabled = selectedCount > 0;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        var selections = new List<DesktopCategorySelection>(_rows.Count);
        foreach (var row in _rows)
        {
            var isChecked = row.ToggleCheck.IsChecked == true;
            var title = string.IsNullOrWhiteSpace(row.TitleTextBox.Text)
                ? row.DefaultTitle
                : row.TitleTextBox.Text.Trim();
            selections.Add(new DesktopCategorySelection(row.Category, title, isChecked));
        }

        if (!selections.Any(s => s.IsSelected))
            return;

        SelectedGroups = selections;
        ReplaceExistingBoxes = !_showReplaceOption || ReplaceExistingCheckBox.IsChecked == true;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        SelectedGroups = [];
        DialogResult = false;
    }

    private void OnDialogPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            SelectedGroups = [];
            DialogResult = false;
        }
    }

    private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
            return;

        // Avoid dragging the window when clicking interactive controls (TextBox, CheckBox, Button)
        var src = e.OriginalSource as DependencyObject;
        while (src is not null)
        {
            if (src is TextBox or CheckBox or Button or System.Windows.Controls.Primitives.ScrollBar)
                return;
            src = VisualTreeHelper.GetParent(src);
        }

        try { DragMove(); } catch { }
    }

    public static string GetLocalizedCategoryTitle(DesktopCategory category, string fallback)
    {
        var key = category switch
        {
            DesktopCategory.GamesAndEntertainment => "StrCatGamesAndEntertainment",
            DesktopCategory.DevAndTools => "StrCatDevAndTools",
            DesktopCategory.PeripheralsAndSystem => "StrCatPeripheralsAndSystem",
            DesktopCategory.OfficeAndCloud => "StrCatOfficeAndCloud",
            DesktopCategory.Applications => "StrCatApplications",
            DesktopCategory.Documents => "StrCatDocuments",
            DesktopCategory.Media => "StrCatMedia",
            DesktopCategory.Archives => "StrCatArchives",
            _ => "StrCatFoldersAndOthers"
        };
        return GetLocalizedString(key, fallback);
    }

    private static string GetCategoryGlyph(DesktopCategory category) => category switch
    {
        DesktopCategory.GamesAndEntertainment => "\uE7FC",
        DesktopCategory.DevAndTools => "\uE943",
        DesktopCategory.PeripheralsAndSystem => "\uE90F",
        DesktopCategory.OfficeAndCloud => "\uE753",
        DesktopCategory.Applications => "\uE74C",
        DesktopCategory.Documents => "\uE8A5",
        DesktopCategory.Media => "\uEB9F",
        DesktopCategory.Archives => "\uE7B8",
        _ => "\uE8B7"
    };

    private static string GetLocalizedString(string resourceKey, string fallback)
    {
        if (Application.Current?.TryFindResource(resourceKey) is string localized &&
            !string.IsNullOrWhiteSpace(localized))
        {
            return localized;
        }

        return fallback;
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
