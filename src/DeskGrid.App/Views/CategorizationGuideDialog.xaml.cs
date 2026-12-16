using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using DeskGrid.App.Helpers;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Views;

public partial class CategorizationGuideDialog : Window
{
    private sealed class DialogThemeBrushes
    {
        public required Brush RowBg { get; init; }
        public required Brush RowBorder { get; init; }
        public required Brush RowExpandedBorder { get; init; }
        public required Brush InputBg { get; init; }
        public required Brush InputBorder { get; init; }
        public required Brush InputFg { get; init; }
        public required Brush PillBg { get; init; }
        public required Brush PillBorder { get; init; }
        public required Brush PillFg { get; init; }
        public required Brush PillExpandedBg { get; init; }
        public required Brush PillExpandedBorder { get; init; }
        public required Brush PillExpandedFg { get; init; }
        public required Brush PillZeroBg { get; init; }
        public required Brush PillZeroBorder { get; init; }
        public required Brush PillZeroFg { get; init; }
        public required Brush IconFg { get; init; }
        public required Brush DividerBg { get; init; }
        public required Brush ItemFg { get; init; }
        public required Brush ItemMutedFg { get; init; }
        public required Brush ItemRowHoverBg { get; init; }
        public required Brush DrawerSubPanelBg { get; init; }
        public required Brush DrawerSubPanelBorder { get; init; }
        public required Brush AddBtnBg { get; init; }
        public required Brush AddBtnBorder { get; init; }
        public required Brush AddBtnFg { get; init; }
        public required Brush SectionHeaderFg { get; init; }
        public required Brush CandidateBadgeBg { get; init; }
        public required Brush CandidateBadgeFg { get; init; }
        public required Brush UnassignedBadgeBg { get; init; }
        public required Brush UnassignedBadgeFg { get; init; }
    }

    private sealed class CategoryRowBinding
    {
        public required DesktopCategory Category { get; init; }
        public required Border RowCard { get; init; }
        public required CheckBox ToggleCheck { get; init; }
        public required TextBlock CategoryGlyph { get; init; }
        public required TextBox TitleTextBox { get; init; }
        public required Button CountPillButton { get; init; }
        public required TextBlock CountText { get; init; }
        public required TextBlock ChevronText { get; init; }
        public required Border DrawerClipHost { get; init; }
        public required StackPanel DrawerContentPanel { get; init; }
        public required ScrollViewer ItemsScrollViewer { get; init; }
        public required StackPanel ItemsStackPanel { get; init; }
        public required TextBlock DrawerEmptyText { get; init; }
        public required Button AddItemButton { get; init; }
        public required Border PickerPanel { get; init; }
        public required TextBox PickerSearchBox { get; init; }
        public required ScrollViewer CandidatesScrollViewer { get; init; }
        public required StackPanel CandidatesStackPanel { get; init; }

        public bool IsExpanded { get; set; }
        public bool IsPickerOpen { get; set; }
        public bool IsSyncingCheckState { get; set; }
        public int AnimationGeneration { get; set; }
    }

    private static readonly FontFamily IconFontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly DesktopScanResult _scanResult;
    private readonly ThemePreference _themePreference;
    private readonly bool _showReplaceOption;
    private readonly ShellIconService? _shellIconService;
    private readonly CategorizationGuideSession _session;
    private readonly CancellationTokenSource _iconLoadCts = new();
    private readonly List<CategoryRowBinding> _rows = [];
    private readonly Dictionary<DesktopCategory, CategoryRowBinding> _rowMap = [];

    private DialogThemeBrushes _palette = null!;
    private CategoryRowBinding? _expandedRow;
    private string _countFormat = "{0} 项";
    private double _itemsScrollMaxHeight = 180.0;
    private double _candidatesScrollMaxHeight = 204.0;

    public IReadOnlyList<DesktopCategorySelection> SelectedGroups { get; private set; } = [];
    public bool ReplaceExistingBoxes { get; private set; } = true;

    public CategorizationGuideDialog(
        DesktopScanResult scanResult,
        ThemePreference themePreference,
        bool showReplaceOption = false,
        ShellIconService? shellIconService = null)
    {
        _scanResult = scanResult ?? throw new ArgumentNullException(nameof(scanResult));
        _themePreference = themePreference;
        _showReplaceOption = showReplaceOption;
        _shellIconService = shellIconService;
        _session = new CategorizationGuideSession(_scanResult, GetLocalizedCategoryTitle);

        InitializeComponent();

        ReplaceExistingCheckBox.Visibility = _showReplaceOption ? Visibility.Visible : Visibility.Collapsed;
        ReplaceExistingCheckBox.IsChecked = true;

        ApplyResponsiveMaxHeight();
        ApplyThemeVisuals();
        PopulateCategoryRows();

        Loaded += (_, _) =>
        {
            EnsureWithinWorkArea();
            BringToFrontAndFocus();
        };
        ContentRendered += (_, _) =>
        {
            EnsureWithinWorkArea();
            BringToFrontAndFocus();
        };
        Closed += (_, _) =>
        {
            try { _iconLoadCts.Cancel(); } catch { }
            _iconLoadCts.Dispose();
            foreach (var row in _rows)
            {
                row.DrawerClipHost.BeginAnimation(HeightProperty, null);
                row.DrawerClipHost.BeginAnimation(OpacityProperty, null);
                row.ItemsStackPanel.Children.Clear();
                row.CandidatesStackPanel.Children.Clear();
            }
            GroupsStackPanel.Children.Clear();
            _rows.Clear();
            _rowMap.Clear();
            _expandedRow = null;
        };
    }

    private void ApplyResponsiveMaxHeight()
    {
        var workAreaHeight = SystemParameters.WorkArea.Height;
        if (workAreaHeight <= 0 || double.IsNaN(workAreaHeight) || double.IsInfinity(workAreaHeight))
            return;

        // Keep dialog comfortably within screen work area even on 150%/175% HiDPI laptops
        var dialogMaxHeight = Math.Clamp(workAreaHeight - 48.0, 420.0, 700.0);
        MaxHeight = dialogMaxHeight;

        var chromeReserve = _showReplaceOption ? 248.0 : 214.0;
        var groupsMaxHeight = Math.Clamp(dialogMaxHeight - chromeReserve, 200.0, 456.0);
        GroupsScrollViewer.MaxHeight = groupsMaxHeight;

        // Budget inner scroll viewport heights proportionally so active drawers stay compact and readable
        _itemsScrollMaxHeight = Math.Clamp(Math.Round(groupsMaxHeight * 0.48), 116.0, 196.0);
        _candidatesScrollMaxHeight = Math.Clamp(Math.Round(groupsMaxHeight * 0.56), 132.0, 236.0);
    }

    private void OnGroupsScrollViewerPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0)
            return;

        // Strictly contain mouse-wheel scrolling inside an active scrollable inner drawer list
        // so reaching the inner top/bottom boundary never fights with or jumps the outer category list.
        var innerScrollViewer = FindInnerScrollViewer(e.OriginalSource as DependencyObject);
        if (innerScrollViewer is not null &&
            innerScrollViewer.IsVisible &&
            innerScrollViewer.ScrollableHeight > 0.5)
        {
            var nextInner = Math.Clamp(
                innerScrollViewer.VerticalOffset - e.Delta * 0.45,
                0.0,
                innerScrollViewer.ScrollableHeight);
            if (Math.Abs(nextInner - innerScrollViewer.VerticalOffset) > 0.05)
                innerScrollViewer.ScrollToVerticalOffset(nextInner);

            e.Handled = true;
            return;
        }

        // Prevent inner single-line TextBox PART_ContentHost from swallowing vertical wheel scrolling
        if (GroupsScrollViewer.ScrollableHeight <= 0.5)
            return;

        var targetOffset = Math.Clamp(
            GroupsScrollViewer.VerticalOffset - e.Delta * 0.45,
            0.0,
            GroupsScrollViewer.ScrollableHeight);
        GroupsScrollViewer.ScrollToVerticalOffset(targetOffset);
        e.Handled = true;
    }

    private ScrollViewer? FindInnerScrollViewer(DependencyObject? source)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, GroupsScrollViewer))
        {
            if (current is ScrollViewer sv &&
                !string.Equals(sv.Name, "PART_ContentHost", StringComparison.Ordinal))
            {
                return sv;
            }

            current = GetParentObject(current);
        }

        return null;
    }

    private void EnsureWithinWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        if (!double.IsFinite(workArea.Width) || workArea.Width <= 0 ||
            !double.IsFinite(workArea.Height) || workArea.Height <= 0)
        {
            return;
        }

        var w = ActualWidth > 0 ? ActualWidth : Width;
        var h = ActualHeight > 0 ? ActualHeight : Math.Min(MaxHeight, 520.0);
        if (!double.IsFinite(w) || !double.IsFinite(h))
            return;

        var maxLeft = Math.Max(workArea.Left, workArea.Right - w);
        var maxTop = Math.Max(workArea.Top, workArea.Bottom - h);

        if (double.IsFinite(Left))
            Left = Math.Round(Math.Clamp(Left, workArea.Left, maxLeft));
        if (double.IsFinite(Top))
            Top = Math.Round(Math.Clamp(Top, workArea.Top, maxTop));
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
            ScanSummaryText.Foreground = CreateFrozenBrush(Color.FromRgb(0xB8, 0xC4, 0xD4));
            EmptyStateText.Foreground = CreateFrozenBrush(Color.FromRgb(0x9C, 0xA8, 0xBA));
            ReplaceExistingCheckBox.Foreground = CreateFrozenBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            CloseButton.Foreground = CreateFrozenBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));

            ListContainerBorder.Background = CreateFrozenBrush(Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF));
            ListContainerBorder.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));

            CancelButton.Background = CreateFrozenBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            CancelButton.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            CancelButton.Foreground = CreateFrozenBrush(Color.FromRgb(0xE5, 0xE7, 0xEB));

            _palette = new DialogThemeBrushes
            {
                RowBg = CreateFrozenBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
                RowBorder = CreateFrozenBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                RowExpandedBorder = CreateFrozenBrush(Color.FromArgb(0x52, 0x6C, 0xD4, 0xFF)),
                InputBg = CreateFrozenBrush(Color.FromArgb(0x1E, 0x00, 0x00, 0x00)),
                InputBorder = CreateFrozenBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                InputFg = CreateFrozenBrush(Color.FromRgb(0xF8, 0xFA, 0xFC)),
                PillBg = CreateFrozenBrush(Color.FromArgb(0x24, 0x6C, 0xD4, 0xFF)),
                PillBorder = CreateFrozenBrush(Color.FromArgb(0x38, 0x6C, 0xD4, 0xFF)),
                PillFg = CreateFrozenBrush(Color.FromRgb(0x93, 0xDD, 0xFF)),
                PillExpandedBg = CreateFrozenBrush(Color.FromArgb(0x42, 0x0A, 0x84, 0xFF)),
                PillExpandedBorder = CreateFrozenBrush(Color.FromArgb(0x88, 0x6C, 0xD4, 0xFF)),
                PillExpandedFg = CreateFrozenBrush(Color.FromRgb(0xF0, 0xF9, 0xFF)),
                PillZeroBg = CreateFrozenBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
                PillZeroBorder = CreateFrozenBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                PillZeroFg = CreateFrozenBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                IconFg = CreateFrozenBrush(Color.FromRgb(0x6C, 0xD4, 0xFF)),
                DividerBg = CreateFrozenBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
                ItemFg = CreateFrozenBrush(Color.FromRgb(0xEB, 0xF0, 0xF7)),
                ItemMutedFg = CreateFrozenBrush(Color.FromRgb(0x8A, 0x96, 0xA8)),
                ItemRowHoverBg = CreateFrozenBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
                DrawerSubPanelBg = CreateFrozenBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00)),
                DrawerSubPanelBorder = CreateFrozenBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
                AddBtnBg = CreateFrozenBrush(Color.FromArgb(0x1E, 0x0A, 0x84, 0xFF)),
                AddBtnBorder = CreateFrozenBrush(Color.FromArgb(0x44, 0x6C, 0xD4, 0xFF)),
                AddBtnFg = CreateFrozenBrush(Color.FromRgb(0x8A, 0xD8, 0xFF)),
                SectionHeaderFg = CreateFrozenBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                CandidateBadgeBg = CreateFrozenBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
                CandidateBadgeFg = CreateFrozenBrush(Color.FromRgb(0xB8, 0xC4, 0xD4)),
                UnassignedBadgeBg = CreateFrozenBrush(Color.FromArgb(0x26, 0xF5, 0x9E, 0x0B)),
                UnassignedBadgeFg = CreateFrozenBrush(Color.FromRgb(0xFD, 0xBA, 0x74))
            };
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
            ScanSummaryText.Foreground = CreateFrozenBrush(Color.FromRgb(0x47, 0x55, 0x69));
            EmptyStateText.Foreground = CreateFrozenBrush(Color.FromRgb(0x64, 0x74, 0x8B));
            ReplaceExistingCheckBox.Foreground = CreateFrozenBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
            CloseButton.Foreground = CreateFrozenBrush(Color.FromRgb(0x47, 0x55, 0x69));

            ListContainerBorder.Background = CreateFrozenBrush(Color.FromArgb(0x08, 0x0F, 0x17, 0x2A));
            ListContainerBorder.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x16, 0x0F, 0x17, 0x2A));

            CancelButton.Background = CreateFrozenBrush(Color.FromArgb(0x0D, 0x0F, 0x17, 0x2A));
            CancelButton.BorderBrush = CreateFrozenBrush(Color.FromArgb(0x22, 0x0F, 0x17, 0x2A));
            CancelButton.Foreground = CreateFrozenBrush(Color.FromRgb(0x1F, 0x29, 0x37));

            _palette = new DialogThemeBrushes
            {
                RowBg = CreateFrozenBrush(Color.FromArgb(0xD4, 0xFF, 0xFF, 0xFF)),
                RowBorder = CreateFrozenBrush(Color.FromArgb(0x1C, 0x0F, 0x17, 0x2A)),
                RowExpandedBorder = CreateFrozenBrush(Color.FromArgb(0x66, 0x0A, 0x84, 0xFF)),
                InputBg = CreateFrozenBrush(Color.FromArgb(0xF5, 0xF1, 0xF5, 0xF9)),
                InputBorder = CreateFrozenBrush(Color.FromArgb(0x28, 0x0F, 0x17, 0x2A)),
                InputFg = CreateFrozenBrush(Color.FromRgb(0x0F, 0x17, 0x2A)),
                PillBg = CreateFrozenBrush(Color.FromArgb(0x18, 0x0A, 0x84, 0xFF)),
                PillBorder = CreateFrozenBrush(Color.FromArgb(0x32, 0x0A, 0x84, 0xFF)),
                PillFg = CreateFrozenBrush(Color.FromRgb(0x07, 0x62, 0xC8)),
                PillExpandedBg = CreateFrozenBrush(Color.FromArgb(0x28, 0x0A, 0x84, 0xFF)),
                PillExpandedBorder = CreateFrozenBrush(Color.FromArgb(0x68, 0x0A, 0x84, 0xFF)),
                PillExpandedFg = CreateFrozenBrush(Color.FromRgb(0x05, 0x4E, 0xA6)),
                PillZeroBg = CreateFrozenBrush(Color.FromArgb(0x0E, 0x0F, 0x17, 0x2A)),
                PillZeroBorder = CreateFrozenBrush(Color.FromArgb(0x1A, 0x0F, 0x17, 0x2A)),
                PillZeroFg = CreateFrozenBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
                IconFg = CreateFrozenBrush(Color.FromRgb(0x0A, 0x84, 0xFF)),
                DividerBg = CreateFrozenBrush(Color.FromArgb(0x16, 0x0F, 0x17, 0x2A)),
                ItemFg = CreateFrozenBrush(Color.FromRgb(0x1E, 0x29, 0x3B)),
                ItemMutedFg = CreateFrozenBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                ItemRowHoverBg = CreateFrozenBrush(Color.FromArgb(0x0C, 0x0F, 0x17, 0x2A)),
                DrawerSubPanelBg = CreateFrozenBrush(Color.FromArgb(0xEB, 0xF1, 0xF5, 0xF9)),
                DrawerSubPanelBorder = CreateFrozenBrush(Color.FromArgb(0x1E, 0x0F, 0x17, 0x2A)),
                AddBtnBg = CreateFrozenBrush(Color.FromArgb(0x14, 0x0A, 0x84, 0xFF)),
                AddBtnBorder = CreateFrozenBrush(Color.FromArgb(0x38, 0x0A, 0x84, 0xFF)),
                AddBtnFg = CreateFrozenBrush(Color.FromRgb(0x07, 0x62, 0xC8)),
                SectionHeaderFg = CreateFrozenBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
                CandidateBadgeBg = CreateFrozenBrush(Color.FromArgb(0x12, 0x0F, 0x17, 0x2A)),
                CandidateBadgeFg = CreateFrozenBrush(Color.FromRgb(0x47, 0x55, 0x69)),
                UnassignedBadgeBg = CreateFrozenBrush(Color.FromArgb(0x1E, 0xD9, 0x77, 0x06)),
                UnassignedBadgeFg = CreateFrozenBrush(Color.FromRgb(0xB4, 0x53, 0x09))
            };
        }
    }

    private void PopulateCategoryRows()
    {
        _rows.Clear();
        _rowMap.Clear();
        _expandedRow = null;
        GroupsStackPanel.Children.Clear();

        if (_scanResult.TotalCount <= 0 || _session.Groups.Count == 0)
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
            "已扫描 {0} 个桌面项目");
        ScanSummaryText.Text = string.Format(summaryFmt, _scanResult.TotalCount);

        GroupsScrollViewer.Visibility = Visibility.Visible;
        EmptyStateText.Visibility = Visibility.Collapsed;

        _countFormat = GetLocalizedString("StrCatGuideItemCountFormat", "{0} 项");
        var textBoxStyle = (Style)FindResource("GuideTitleTextBoxStyle");
        var pillButtonStyle = (Style)FindResource("GuideCountPillButtonStyle");
        var addButtonStyle = (Style)FindResource("GuideAddItemButtonStyle");
        var searchBoxStyle = (Style)FindResource("GuideSearchTextBoxStyle");
        var thinScrollBarStyle = (Style)FindResource("DgThinScrollBar");

        var addItemLabel = GetLocalizedString("StrCatGuideAddItemButton", "+ 添加项目");
        var collapsePickerLabel = GetLocalizedString("StrCatGuideCollapsePicker", "收起");
        var searchPlaceholder = GetLocalizedString("StrCatGuideSearchPlaceholder", "搜索桌面项目...");
        var drawerEmptyLabel = GetLocalizedString("StrCatGuideDrawerEmpty", "当前分组暂无项目，可点击下方按钮添加");
        var pillTooltip = GetLocalizedString("StrCatGuideCountPillTooltip", "点击展开或收起分组项目明细");

        for (var i = 0; i < _session.Groups.Count; i++)
        {
            var group = _session.Groups[i];

            // Single-row vertically centered card header: [CheckBox] [Icon] [Editable Name] [Count Pill]
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var checkBox = new CheckBox
            {
                IsChecked = group.IsSelected,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 10, 0),
                Cursor = Cursors.Hand
            };
            Grid.SetColumn(checkBox, 0);
            headerGrid.Children.Add(checkBox);

            var glyph = new TextBlock
            {
                Text = GetCategoryGlyph(group.Category),
                FontFamily = IconFontFamily,
                FontSize = 16,
                Foreground = _palette.IconFg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(glyph, 1);
            headerGrid.Children.Add(glyph);

            var titleBox = new TextBox
            {
                Text = group.CustomTitle,
                MaxLength = 32,
                Style = textBoxStyle,
                Background = _palette.InputBg,
                BorderBrush = _palette.InputBorder,
                Foreground = _palette.InputFg,
                CaretBrush = _palette.InputFg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
                ToolTip = GetLocalizedString("StrCatGuideNamePlaceholder", "输入盒子名称")
            };
            Grid.SetColumn(titleBox, 2);
            headerGrid.Children.Add(titleBox);

            var countText = new TextBlock
            {
                Text = string.Format(_countFormat, group.SelectedCount),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };

            var chevronText = new TextBlock
            {
                Text = "▾",
                FontSize = 11.5,
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            var pillContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            pillContent.Children.Add(countText);
            pillContent.Children.Add(chevronText);

            var countPillButton = new Button
            {
                Style = pillButtonStyle,
                Background = _palette.PillBg,
                BorderBrush = _palette.PillBorder,
                Foreground = _palette.PillFg,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = pillTooltip,
                Content = pillContent
            };
            Grid.SetColumn(countPillButton, 3);
            headerGrid.Children.Add(countPillButton);

            // Expandable detail drawer beneath header
            var drawerContentPanel = new StackPanel();

            var divider = new Border
            {
                Height = 1,
                Background = _palette.DividerBg,
                Margin = new Thickness(0, 10, 0, 8),
                SnapsToDevicePixels = true
            };
            drawerContentPanel.Children.Add(divider);

            var itemsStackPanel = new StackPanel();
            var itemsScrollViewer = new ScrollViewer
            {
                MaxHeight = _itemsScrollMaxHeight,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                PanningMode = PanningMode.VerticalOnly,
                CanContentScroll = false,
                Padding = new Thickness(0, 0, 4, 0),
                Content = itemsStackPanel
            };
            itemsScrollViewer.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = thinScrollBarStyle;
            drawerContentPanel.Children.Add(itemsScrollViewer);

            var drawerEmptyText = new TextBlock
            {
                Text = drawerEmptyLabel,
                FontSize = 12,
                Foreground = _palette.ItemMutedFg,
                Margin = new Thickness(4, 4, 4, 4),
                Visibility = Visibility.Collapsed
            };
            drawerContentPanel.Children.Add(drawerEmptyText);

            var addItemButton = new Button
            {
                Style = addButtonStyle,
                Content = addItemLabel,
                Background = _palette.AddBtnBg,
                BorderBrush = _palette.AddBtnBorder,
                Foreground = _palette.AddBtnFg,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0)
            };
            drawerContentPanel.Children.Add(addItemButton);

            // Inline add-item picker panel (toggled by "+ 添加项目")
            var pickerSearchBox = new TextBox
            {
                Style = searchBoxStyle,
                Background = _palette.InputBg,
                BorderBrush = _palette.InputBorder,
                Foreground = _palette.InputFg,
                CaretBrush = _palette.InputFg,
                Tag = searchPlaceholder
            };

            var collapsePickerBtn = new Button
            {
                Style = addButtonStyle,
                Content = collapsePickerLabel,
                Background = _palette.CandidateBadgeBg,
                BorderBrush = _palette.DividerBg,
                Foreground = _palette.ItemFg,
                Margin = new Thickness(6, 0, 0, 0)
            };

            var pickerTopBar = new Grid();
            pickerTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pickerTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(pickerSearchBox, 0);
            Grid.SetColumn(collapsePickerBtn, 1);
            pickerTopBar.Children.Add(pickerSearchBox);
            pickerTopBar.Children.Add(collapsePickerBtn);

            var candidatesStackPanel = new StackPanel();
            var candidatesScrollViewer = new ScrollViewer
            {
                MaxHeight = _candidatesScrollMaxHeight,
                Margin = new Thickness(0, 6, 0, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                PanningMode = PanningMode.VerticalOnly,
                CanContentScroll = false,
                Padding = new Thickness(0, 0, 4, 0),
                Content = candidatesStackPanel
            };
            candidatesScrollViewer.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = thinScrollBarStyle;

            var pickerBody = new StackPanel();
            pickerBody.Children.Add(pickerTopBar);
            pickerBody.Children.Add(candidatesScrollViewer);

            var pickerPanel = new Border
            {
                Background = _palette.DrawerSubPanelBg,
                BorderBrush = _palette.DrawerSubPanelBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 8, 0, 2),
                Visibility = Visibility.Collapsed,
                Child = pickerBody
            };
            drawerContentPanel.Children.Add(pickerPanel);

            var drawerClipHost = new Border
            {
                ClipToBounds = true,
                Visibility = Visibility.Collapsed,
                Opacity = 0,
                Child = drawerContentPanel
            };

            var cardBody = new StackPanel();
            cardBody.Children.Add(headerGrid);
            cardBody.Children.Add(drawerClipHost);

            var rowCard = new Border
            {
                Background = _palette.RowBg,
                BorderBrush = _palette.RowBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, i == _session.Groups.Count - 1 ? 0 : 8),
                Child = cardBody
            };

            var binding = new CategoryRowBinding
            {
                Category = group.Category,
                RowCard = rowCard,
                ToggleCheck = checkBox,
                CategoryGlyph = glyph,
                TitleTextBox = titleBox,
                CountPillButton = countPillButton,
                CountText = countText,
                ChevronText = chevronText,
                DrawerClipHost = drawerClipHost,
                DrawerContentPanel = drawerContentPanel,
                ItemsScrollViewer = itemsScrollViewer,
                ItemsStackPanel = itemsStackPanel,
                DrawerEmptyText = drawerEmptyText,
                AddItemButton = addItemButton,
                PickerPanel = pickerPanel,
                PickerSearchBox = pickerSearchBox,
                CandidatesScrollViewer = candidatesScrollViewer,
                CandidatesStackPanel = candidatesStackPanel
            };

            checkBox.Checked += (_, _) => OnCategoryCheckChanged(binding, true);
            checkBox.Unchecked += (_, _) => OnCategoryCheckChanged(binding, false);
            titleBox.TextChanged += (_, _) => _session.SetCustomTitle(binding.Category, titleBox.Text);
            countPillButton.Click += (_, _) => ToggleAccordionRow(binding);
            addItemButton.Click += (_, _) => ToggleInlinePicker(binding);
            collapsePickerBtn.Click += (_, _) => SetInlinePickerOpen(binding, false);
            pickerSearchBox.TextChanged += (_, _) =>
            {
                if (binding.IsPickerOpen)
                    RefreshCandidatesList(binding);
            };
            pickerSearchBox.PreviewKeyDown += (_, keyArgs) =>
            {
                if (keyArgs.Key == Key.Enter)
                    keyArgs.Handled = true;
            };

            _rows.Add(binding);
            _rowMap[binding.Category] = binding;
            GroupsStackPanel.Children.Add(rowCard);

            SyncRowFromSession(binding, rebuildItemsIfExpanded: false);
        }

        UpdateConfirmButtonState();
    }

    private void OnCategoryCheckChanged(CategoryRowBinding binding, bool isChecked)
    {
        if (binding.IsSyncingCheckState)
            return;

        _session.SetGroupSelected(binding.Category, isChecked);
        SyncRowFromSession(binding, rebuildItemsIfExpanded: true);
    }

    private void ToggleAccordionRow(CategoryRowBinding target)
    {
        if (ReferenceEquals(_expandedRow, target))
        {
            CollapseRowAnimated(target);
            _expandedRow = null;
            return;
        }

        if (_expandedRow is not null)
        {
            CollapseRowAnimated(_expandedRow);
        }

        _expandedRow = target;
        RebuildDrawerItems(target);
        ExpandRowAnimated(target);
    }

    private void ExpandRowAnimated(CategoryRowBinding binding)
    {
        var generation = ++binding.AnimationGeneration;
        binding.IsExpanded = true;
        binding.ChevronText.Text = "▴";
        UpdateRowVisualChrome(binding);

        binding.DrawerClipHost.BeginAnimation(HeightProperty, null);
        binding.DrawerClipHost.BeginAnimation(OpacityProperty, null);
        binding.DrawerClipHost.Visibility = Visibility.Visible;

        var availableWidth = binding.RowCard.ActualWidth > 40
            ? binding.RowCard.ActualWidth - 26
            : Math.Max(320.0, Width - 108.0);
        binding.DrawerContentPanel.Measure(new Size(availableWidth, double.PositiveInfinity));
        var targetHeight = binding.DrawerContentPanel.DesiredSize.Height;

        if (targetHeight <= 1.0)
        {
            binding.DrawerClipHost.Height = double.NaN;
            binding.DrawerClipHost.Opacity = 1.0;
            return;
        }

        var heightAnim = new DoubleAnimation(0.0, targetHeight, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var opacityAnim = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        heightAnim.Completed += (_, _) =>
        {
            if (binding.AnimationGeneration != generation)
                return;

            binding.DrawerClipHost.BeginAnimation(HeightProperty, null);
            binding.DrawerClipHost.Height = double.NaN;
            binding.DrawerClipHost.Opacity = 1.0;
        };

        binding.DrawerClipHost.BeginAnimation(HeightProperty, heightAnim);
        binding.DrawerClipHost.BeginAnimation(OpacityProperty, opacityAnim);

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (binding.AnimationGeneration == generation && binding.IsExpanded)
                binding.RowCard.BringIntoView();
        });
    }

    private void CollapseRowAnimated(CategoryRowBinding binding)
    {
        var generation = ++binding.AnimationGeneration;
        SetInlinePickerOpen(binding, false);
        binding.IsExpanded = false;
        binding.ChevronText.Text = "▾";
        UpdateRowVisualChrome(binding);

        var startHeight = binding.DrawerClipHost.ActualHeight;
        binding.DrawerClipHost.BeginAnimation(HeightProperty, null);
        binding.DrawerClipHost.BeginAnimation(OpacityProperty, null);

        if (startHeight <= 1.0 || binding.DrawerClipHost.Visibility != Visibility.Visible)
        {
            binding.DrawerClipHost.Visibility = Visibility.Collapsed;
            binding.DrawerClipHost.Height = double.NaN;
            binding.DrawerClipHost.Opacity = 0.0;
            return;
        }

        var heightAnim = new DoubleAnimation(startHeight, 0.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        var opacityAnim = new DoubleAnimation(binding.DrawerClipHost.Opacity, 0.0, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };

        heightAnim.Completed += (_, _) =>
        {
            if (binding.AnimationGeneration != generation)
                return;

            binding.DrawerClipHost.BeginAnimation(HeightProperty, null);
            binding.DrawerClipHost.BeginAnimation(OpacityProperty, null);
            binding.DrawerClipHost.Visibility = Visibility.Collapsed;
            binding.DrawerClipHost.Height = double.NaN;
            binding.DrawerClipHost.Opacity = 0.0;
        };

        binding.DrawerClipHost.BeginAnimation(HeightProperty, heightAnim);
        binding.DrawerClipHost.BeginAnimation(OpacityProperty, opacityAnim);
    }

    private void RebuildDrawerItems(CategoryRowBinding binding)
    {
        var group = _session.GetGroup(binding.Category);
        if (group is null)
            return;

        binding.ItemsStackPanel.Children.Clear();

        if (group.Items.Count == 0)
        {
            binding.ItemsScrollViewer.Visibility = Visibility.Collapsed;
            binding.DrawerEmptyText.Visibility = binding.IsPickerOpen ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        // Keep item list collapsed while inline add-item picker is active to avoid 3-level nested scrolling
        binding.ItemsScrollViewer.Visibility = binding.IsPickerOpen ? Visibility.Collapsed : Visibility.Visible;
        binding.DrawerEmptyText.Visibility = Visibility.Collapsed;

        foreach (var item in group.Items)
        {
            var iconVisual = CreateEntryIconElement(item.Entry);
            var nameText = new TextBlock
            {
                Text = item.DisplayTitle,
                FontSize = 12.5,
                Foreground = item.IsChecked ? _palette.ItemFg : _palette.ItemMutedFg,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = item.Entry.FullPath
            };

            var contentGrid = new Grid();
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(iconVisual, 0);
            Grid.SetColumn(nameText, 1);
            contentGrid.Children.Add(iconVisual);
            contentGrid.Children.Add(nameText);

            var itemCheckBox = new CheckBox
            {
                IsChecked = item.IsChecked,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Content = contentGrid,
                ToolTip = item.Entry.FullPath
            };

            var rowBorder = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 1, 0, 1),
                ToolTip = item.Entry.FullPath,
                Child = itemCheckBox
            };

            rowBorder.MouseEnter += (_, _) => rowBorder.Background = _palette.ItemRowHoverBg;
            rowBorder.MouseLeave += (_, _) => rowBorder.Background = Brushes.Transparent;

            var capturedPath = item.Entry.FullPath;
            itemCheckBox.Checked += (_, _) =>
            {
                nameText.Foreground = _palette.ItemFg;
                _session.SetItemChecked(binding.Category, capturedPath, true);
                SyncRowFromSession(binding, rebuildItemsIfExpanded: false);
            };
            itemCheckBox.Unchecked += (_, _) =>
            {
                nameText.Foreground = _palette.ItemMutedFg;
                _session.SetItemChecked(binding.Category, capturedPath, false);
                SyncRowFromSession(binding, rebuildItemsIfExpanded: false);
            };

            binding.ItemsStackPanel.Children.Add(rowBorder);
        }
    }

    private void ToggleInlinePicker(CategoryRowBinding binding)
    {
        SetInlinePickerOpen(binding, !binding.IsPickerOpen);
    }

    private void SetInlinePickerOpen(CategoryRowBinding binding, bool open)
    {
        binding.IsPickerOpen = open;
        binding.PickerPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        binding.AddItemButton.Visibility = open ? Visibility.Collapsed : Visibility.Visible;

        if (open)
        {
            // Converge nested scroll layers: show only the focused candidate picker while adding items
            binding.ItemsScrollViewer.Visibility = Visibility.Collapsed;
            binding.DrawerEmptyText.Visibility = Visibility.Collapsed;

            // Ensure drawer height is Auto so inline picker expands naturally
            binding.DrawerClipHost.BeginAnimation(HeightProperty, null);
            binding.DrawerClipHost.Height = double.NaN;
            binding.PickerSearchBox.Text = string.Empty;
            RefreshCandidatesList(binding);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (binding.IsPickerOpen)
                {
                    binding.PickerSearchBox.Focus();
                    binding.PickerPanel.BringIntoView();
                }
            });
        }
        else
        {
            binding.CandidatesStackPanel.Children.Clear();
            if (binding.IsExpanded)
                RebuildDrawerItems(binding);
        }
    }

    private void RefreshCandidatesList(CategoryRowBinding binding)
    {
        binding.CandidatesStackPanel.Children.Clear();

        var search = binding.PickerSearchBox.Text;
        var candidates = _session.GetAddCandidates(binding.Category, search);

        if (candidates.Count == 0)
        {
            var emptyText = string.IsNullOrWhiteSpace(search)
                ? GetLocalizedString("StrCatGuideAddNoCandidates", "暂无可添加的其他桌面项目")
                : GetLocalizedString("StrCatGuideAddNoSearchMatch", "未找到匹配的桌面项目");

            binding.CandidatesStackPanel.Children.Add(new TextBlock
            {
                Text = emptyText,
                FontSize = 12,
                Foreground = _palette.ItemMutedFg,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(8, 12, 8, 12)
            });
            return;
        }

        var rowStyle = (Style)FindResource("GuideCandidateRowButtonStyle");
        var unassignedSectionText = GetLocalizedString("StrCatGuideUnassignedSection", "未分类 / 未选项目");
        var otherSectionText = GetLocalizedString("StrCatGuideOtherCategoriesSection", "其他分类（添加后自动迁移）");
        var unassignedBadgeText = GetLocalizedString("StrCatGuideUnassignedBadge", "未分类");
        var uncheckedFromFmt = GetLocalizedString("StrCatGuideUncheckedFromFormat", "未选 · {0}");

        var unassignedCandidates = candidates.Where(c => c.IsUnassignedOrUnchecked).ToList();
        var activeOtherCandidates = candidates.Where(c => !c.IsUnassignedOrUnchecked).ToList();

        void RenderSection(string header, List<CategorizationAddCandidate> list, bool addTopMargin)
        {
            if (list.Count == 0)
                return;

            binding.CandidatesStackPanel.Children.Add(new TextBlock
            {
                Text = header,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.SectionHeaderFg,
                Margin = new Thickness(4, addTopMargin ? 8 : 2, 4, 4)
            });

            foreach (var candidate in list)
            {
                var iconVisual = CreateEntryIconElement(candidate.Entry);

                var nameText = new TextBlock
                {
                    Text = CategorizationGuideSession.GetSimplifiedDisplayName(candidate.Entry),
                    FontSize = 12.2,
                    Foreground = _palette.ItemFg,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = candidate.Entry.FullPath
                };

                var badgeLabel = candidate.SourceCategory is null
                    ? unassignedBadgeText
                    : (candidate.IsUnassignedOrUnchecked
                        ? string.Format(uncheckedFromFmt, candidate.SourceGroupTitle)
                        : candidate.SourceGroupTitle ?? string.Empty);

                var sourceBadge = new Border
                {
                    Background = candidate.IsUnassignedOrUnchecked ? _palette.UnassignedBadgeBg : _palette.CandidateBadgeBg,
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(8, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = badgeLabel,
                        FontSize = 10.8,
                        Foreground = candidate.IsUnassignedOrUnchecked ? _palette.UnassignedBadgeFg : _palette.CandidateBadgeFg
                    }
                };

                var plusGlyph = new TextBlock
                {
                    Text = "+",
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = _palette.AddBtnFg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, -1, 2, 0)
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid.SetColumn(iconVisual, 0);
                Grid.SetColumn(nameText, 1);
                Grid.SetColumn(sourceBadge, 2);
                Grid.SetColumn(plusGlyph, 3);

                grid.Children.Add(iconVisual);
                grid.Children.Add(nameText);
                grid.Children.Add(sourceBadge);
                grid.Children.Add(plusGlyph);

                var btn = new Button
                {
                    Style = rowStyle,
                    Content = grid,
                    ToolTip = candidate.Entry.FullPath
                };

                var capturedPath = candidate.Entry.FullPath;
                btn.Click += (_, _) => OnAddCandidateClicked(binding, capturedPath);

                binding.CandidatesStackPanel.Children.Add(btn);
            }
        }

        RenderSection(unassignedSectionText, unassignedCandidates, addTopMargin: false);
        RenderSection(otherSectionText, activeOtherCandidates, addTopMargin: unassignedCandidates.Count > 0);
    }

    private void OnAddCandidateClicked(CategoryRowBinding targetBinding, string entryFullPath)
    {
        var result = _session.AddOrMigrateItemToGroup(targetBinding.Category, entryFullPath);
        if (!result.Succeeded)
            return;

        if (result.MigratedFromCategory is { } sourceCategory &&
            _rowMap.TryGetValue(sourceCategory, out var sourceRow))
        {
            SyncRowFromSession(sourceRow, rebuildItemsIfExpanded: true);
        }

        SyncRowFromSession(targetBinding, rebuildItemsIfExpanded: true);

        if (targetBinding.IsPickerOpen)
            RefreshCandidatesList(targetBinding);
    }

    private void SyncRowFromSession(CategoryRowBinding binding, bool rebuildItemsIfExpanded)
    {
        var group = _session.GetGroup(binding.Category);
        if (group is null)
            return;

        binding.IsSyncingCheckState = true;
        try
        {
            binding.ToggleCheck.IsChecked = group.IsSelected;
            binding.ToggleCheck.IsEnabled = group.TotalCount > 0;
        }
        finally
        {
            binding.IsSyncingCheckState = false;
        }

        binding.TitleTextBox.IsEnabled = group.IsSelected;
        binding.CategoryGlyph.Opacity = group.IsSelected ? 1.0 : 0.45;
        binding.CountText.Text = string.Format(_countFormat, group.SelectedCount);

        UpdateRowVisualChrome(binding);

        if (rebuildItemsIfExpanded && binding.IsExpanded)
            RebuildDrawerItems(binding);

        UpdateConfirmButtonState();
    }

    private void UpdateRowVisualChrome(CategoryRowBinding binding)
    {
        var group = _session.GetGroup(binding.Category);
        var selectedCount = group?.SelectedCount ?? 0;

        binding.RowCard.BorderBrush = binding.IsExpanded
            ? _palette.RowExpandedBorder
            : _palette.RowBorder;

        if (binding.IsExpanded)
        {
            binding.CountPillButton.Background = _palette.PillExpandedBg;
            binding.CountPillButton.BorderBrush = _palette.PillExpandedBorder;
            binding.CountPillButton.Foreground = _palette.PillExpandedFg;
        }
        else if (selectedCount <= 0)
        {
            binding.CountPillButton.Background = _palette.PillZeroBg;
            binding.CountPillButton.BorderBrush = _palette.PillZeroBorder;
            binding.CountPillButton.Foreground = _palette.PillZeroFg;
        }
        else
        {
            binding.CountPillButton.Background = _palette.PillBg;
            binding.CountPillButton.BorderBrush = _palette.PillBorder;
            binding.CountPillButton.Foreground = _palette.PillFg;
        }
    }

    private FrameworkElement CreateEntryIconElement(DesktopScanEntry entry)
    {
        var container = new Grid
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(4, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        var fallbackGlyph = new TextBlock
        {
            Text = GetItemKindGlyph(entry.Kind),
            FontFamily = IconFontFamily,
            FontSize = 13,
            Foreground = _palette.IconFg,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        container.Children.Add(fallbackGlyph);

        if (_shellIconService is null || string.IsNullOrWhiteSpace(entry.FullPath))
            return container;

        var image = new Image
        {
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            Visibility = Visibility.Collapsed
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        container.Children.Add(image);

        var dpi = VisualTreeHelper.GetDpi(this);
        var requestPx = ShellIconService.ComputePhysicalIconPixels(16, Math.Max(dpi.DpiScaleX, dpi.DpiScaleY));
        if (_shellIconService.TryGetCachedIconForPath(entry.FullPath, requestPx, out var cached) && cached is not null)
        {
            image.Source = cached;
            image.Visibility = Visibility.Visible;
            fallbackGlyph.Visibility = Visibility.Collapsed;
            return container;
        }

        var token = _iconLoadCts.Token;
        _ = LoadEntryIconAsync(entry.FullPath, requestPx, image, fallbackGlyph, token);
        return container;
    }

    private async Task LoadEntryIconAsync(
        string fullPath,
        int requestPx,
        Image image,
        TextBlock fallbackGlyph,
        CancellationToken cancellationToken)
    {
        if (_shellIconService is null)
            return;

        try
        {
            var icon = await _shellIconService.GetIconForPathAsync(fullPath, requestPx, cancellationToken);
            if (icon is null || cancellationToken.IsCancellationRequested)
                return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                    return;

                image.Source = icon;
                image.Visibility = Visibility.Visible;
                fallbackGlyph.Visibility = Visibility.Collapsed;
            }, DispatcherPriority.Background);
        }
        catch
        {
            // Keep clean Fluent fallback glyph on cancellation or inaccessible shell item
        }
    }

    private void UpdateConfirmButtonState()
    {
        ConfirmButton.IsEnabled = _session.HasAnyConfirmedSelection;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows)
            _session.SetCustomTitle(row.Category, row.TitleTextBox.Text);

        var selections = _session.BuildSelections();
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
            if (_expandedRow is { IsPickerOpen: true } rowWithPicker)
            {
                e.Handled = true;
                SetInlinePickerOpen(rowWithPicker, false);
                return;
            }

            e.Handled = true;
            SelectedGroups = [];
            DialogResult = false;
        }
    }

    private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
            return;

        // Avoid dragging the window when clicking interactive controls (TextBox, CheckBox, Button, ScrollBar, Thumb)
        var src = e.OriginalSource as DependencyObject;
        while (src is not null)
        {
            if (src is TextBox or CheckBox or Button
                or System.Windows.Controls.Primitives.ScrollBar
                or System.Windows.Controls.Primitives.Thumb)
                return;
            src = GetParentObject(src);
        }

        try { DragMove(); } catch { }
    }

    private static DependencyObject? GetParentObject(DependencyObject child)
    {
        if (child is Visual or Visual3D)
            return VisualTreeHelper.GetParent(child);

        return LogicalTreeHelper.GetParent(child);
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

    private static string GetItemKindGlyph(BoxItemKind kind) => kind switch
    {
        BoxItemKind.Folder => "\uE8B7",
        BoxItemKind.Url => "\uE774",
        BoxItemKind.Application => "\uE74C",
        _ => "\uE8A5"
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
