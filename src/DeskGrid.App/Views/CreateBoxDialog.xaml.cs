using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;
using Microsoft.Win32;

namespace DeskGrid.App.Views;

public partial class CreateBoxDialog : Window
{
    private const double DefaultMaxDialogHeight = 560.0;
    private const double MinDialogMaxHeight = 320.0;

    private readonly CreateBoxDialogViewModel _viewModel;
    private readonly Action? _onFileDialogClosed;
    private bool _titleAutoManaged = true;
    private bool _suppressManualTitleTracking;

    public string BoxTitle { get; private set; }
    public BoxMode SelectedMode { get; private set; } = BoxMode.Virtual;
    public string? SelectedFolderPath { get; private set; }

    public CreateBoxDialog(Action? onFileDialogClosed = null)
    {
        _onFileDialogClosed = onFileDialogClosed;
        var defaultTitle = GetLocalizedString("StrCreateBoxDefaultTitle", "常用工具");
        BoxTitle = defaultTitle;
        _viewModel = new CreateBoxDialogViewModel(defaultTitle);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        InitializeComponent();
        DataContext = _viewModel;

        Loaded += OnDialogLoaded;
        SizeChanged += OnDialogSizeChanged;
    }

    private void OnDialogLoaded(object sender, RoutedEventArgs e)
    {
        UpdateAdaptiveMaxHeight();
        EnsureDialogWithinWorkArea();
        Activate();
        TitleTextBox.SelectAll();
        TitleTextBox.Focus();
    }

    private void OnDialogSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded)
            return;

        EnsureDialogWithinWorkArea();
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        Loaded -= OnDialogLoaded;
        SizeChanged -= OnDialogSizeChanged;
        base.OnClosed(e);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CreateBoxDialogViewModel.BoxTitle))
        {
            if (!_suppressManualTitleTracking)
                _titleAutoManaged = string.IsNullOrWhiteSpace(_viewModel.BoxTitle);
        }
        else if (e.PropertyName == nameof(CreateBoxDialogViewModel.IsFolderPortalMode))
        {
            if (_viewModel.IsFolderPortalMode)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    UpdateAdaptiveMaxHeight();
                    EnsureDialogWithinWorkArea();
                    FolderPickerPanel.BringIntoView();
                });
            }
            else
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, EnsureDialogWithinWorkArea);
            }
        }
        else if (e.PropertyName is nameof(CreateBoxDialogViewModel.HasTitleError) or nameof(CreateBoxDialogViewModel.HasFolderError))
        {
            UpdateValidationFieldHighlights();
        }
    }

    private void OnBrowseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = GetLocalizedString("StrCreateBoxBrowseDialogTitle", "选择要映射到桌面的本地文件夹"),
            DereferenceLinks = true,
            Multiselect = false
        };

        var currentFolder = BoxCreationValidator.NormalizeFolderPath(
            !string.IsNullOrWhiteSpace(FolderPathTextBox.Text) ? FolderPathTextBox.Text : _viewModel.FolderPath);
        if (!string.IsNullOrWhiteSpace(currentFolder) && Directory.Exists(currentFolder))
            dialog.InitialDirectory = currentFolder;

        try
        {
            if (dialog.ShowDialog(this) == true)
            {
                var pickedPath = !string.IsNullOrWhiteSpace(dialog.FolderName)
                    ? dialog.FolderName
                    : dialog.FolderNames.FirstOrDefault();
                ApplySelectedFolderPath(pickedPath, isQuickFill: false);
            }
        }
        finally
        {
            _onFileDialogClosed?.Invoke();
        }
    }

    private void OnQuickFillDesktop(object sender, RoutedEventArgs e)
    {
        ApplySelectedFolderPath(ShellNamespaceHelper.GetDesktopFolderPath(), isQuickFill: true);
    }

    private void OnQuickFillDocuments(object sender, RoutedEventArgs e)
    {
        ApplySelectedFolderPath(ShellNamespaceHelper.GetDocumentsFolderPath(), isQuickFill: true);
    }

    private void OnQuickFillDownloads(object sender, RoutedEventArgs e)
    {
        ApplySelectedFolderPath(ShellNamespaceHelper.GetDownloadsFolderPath(), isQuickFill: true);
    }

    private void ApplySelectedFolderPath(string? rawPath, bool isQuickFill)
    {
        var validation = BoxCreationValidator.ValidateFolderPath(
            rawPath,
            out var normalized,
            resolveShortcutTarget: ShellNamespaceHelper.TryResolveShortcutTarget);

        // Always populate the input field when a non-empty path was returned so the user
        // can inspect/edit it rather than silently keeping FolderPath empty.
        if (!string.IsNullOrWhiteSpace(normalized))
            _viewModel.FolderPath = normalized;

        if (validation != BoxCreationValidationError.None)
        {
            _viewModel.FolderErrorMessage = isQuickFill
                ? GetLocalizedString("StrCreateBoxQuickFillUnavailableError", "未找到该系统目录，请点击「浏览...」手动选择")
                : GetLocalizedString("StrCreateBoxFolderNotFoundError", "指定的本地文件夹不存在，请重新输入或点击「浏览...」选择");
            FocusFolderInput();
            return;
        }

        _viewModel.FolderErrorMessage = string.Empty;

        if (_titleAutoManaged || string.IsNullOrWhiteSpace(_viewModel.BoxTitle))
        {
            var suggestedTitle = BoxCreationValidator.ExtractSuggestedBoxTitle(normalized);
            if (!string.IsNullOrWhiteSpace(suggestedTitle))
            {
                _suppressManualTitleTracking = true;
                try
                {
                    _viewModel.BoxTitle = suggestedTitle;
                    _titleAutoManaged = true;
                }
                finally
                {
                    _suppressManualTitleTracking = false;
                }
            }
        }
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        // Flush any pending TextBox bindings (e.g. IME composition or Enter key triggering IsDefault)
        TitleTextBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        FolderPathTextBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

        var rawTitle = !string.IsNullOrWhiteSpace(TitleTextBox.Text) ? TitleTextBox.Text : _viewModel.BoxTitle;
        if (!string.Equals(_viewModel.BoxTitle, rawTitle, StringComparison.Ordinal))
            _viewModel.BoxTitle = rawTitle;

        var trimmedTitle = rawTitle.Trim();
        var hasTitleError = string.IsNullOrWhiteSpace(trimmedTitle);
        _viewModel.TitleErrorMessage = hasTitleError
            ? GetLocalizedString("StrCreateBoxTitleRequiredError", "请输入盒子名称")
            : string.Empty;

        var isFolderPortalMode = FolderModeRadio.IsChecked == true || _viewModel.IsFolderPortalMode;
        if (_viewModel.IsFolderPortalMode != isFolderPortalMode)
            _viewModel.IsFolderPortalMode = isFolderPortalMode;

        string? normalizedFolder = null;
        var hasFolderError = false;

        if (isFolderPortalMode)
        {
            var rawFolderInput = !string.IsNullOrWhiteSpace(FolderPathTextBox.Text)
                ? FolderPathTextBox.Text
                : _viewModel.FolderPath;

            var folderValidation = BoxCreationValidator.ValidateFolderPath(
                rawFolderInput,
                out var cleanFolder,
                resolveShortcutTarget: ShellNamespaceHelper.TryResolveShortcutTarget);

            // Sync normalized path back to ViewModel & TextBox before setting any inline error
            if (!string.Equals(_viewModel.FolderPath, cleanFolder, StringComparison.Ordinal))
                _viewModel.FolderPath = cleanFolder;
            if (!string.Equals(FolderPathTextBox.Text, cleanFolder, StringComparison.Ordinal))
                FolderPathTextBox.Text = cleanFolder;

            if (folderValidation == BoxCreationValidationError.FolderPathEmpty)
            {
                hasFolderError = true;
                _viewModel.FolderErrorMessage = GetLocalizedString(
                    "StrCreateBoxFolderEmptyError",
                    "请选择一个有效的本地文件夹路径");
            }
            else if (folderValidation == BoxCreationValidationError.FolderNotFound)
            {
                hasFolderError = true;
                _viewModel.FolderErrorMessage = GetLocalizedString(
                    "StrCreateBoxFolderNotFoundError",
                    "指定的本地文件夹不存在，请重新输入或点击「浏览...」选择");
            }
            else
            {
                _viewModel.FolderErrorMessage = string.Empty;
                normalizedFolder = cleanFolder;
            }
        }
        else
        {
            _viewModel.FolderErrorMessage = string.Empty;
        }

        if (hasTitleError)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                EnsureDialogWithinWorkArea();
                TitleErrorText.BringIntoView();
                TitleTextBox.Focus();
                TitleTextBox.SelectAll();
            });
            return;
        }

        if (hasFolderError)
        {
            FocusFolderInput();
            return;
        }

        BoxTitle = trimmedTitle;
        SelectedMode = _viewModel.SelectedMode;
        SelectedFolderPath = _viewModel.IsFolderPortalMode ? normalizedFolder : null;
        DialogResult = true;
    }

    private void FocusFolderInput()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            UpdateAdaptiveMaxHeight();
            EnsureDialogWithinWorkArea();
            FolderErrorText.BringIntoView();
            FolderPathTextBox.Focus();
            if (!string.IsNullOrWhiteSpace(_viewModel.FolderPath))
                FolderPathTextBox.SelectAll();
        });
    }

    private void UpdateValidationFieldHighlights()
    {
        if (TitleTextBox is null || FolderPathTextBox is null)
            return;

        if (_viewModel.HasTitleError)
            TitleTextBox.SetResourceReference(Control.BorderBrushProperty, "DgDangerBrush");
        else
            TitleTextBox.ClearValue(Control.BorderBrushProperty);

        if (_viewModel.HasFolderError)
            FolderPathTextBox.SetResourceReference(Control.BorderBrushProperty, "DgDangerBrush");
        else
            FolderPathTextBox.ClearValue(Control.BorderBrushProperty);
    }

    private void UpdateAdaptiveMaxHeight()
    {
        var workArea = SystemParameters.WorkArea;
        if (!double.IsFinite(workArea.Height) || workArea.Height <= 0)
            return;

        var safeMaxHeight = Math.Min(DefaultMaxDialogHeight, Math.Max(MinDialogMaxHeight, workArea.Height - 48.0));
        if (Math.Abs(MaxHeight - safeMaxHeight) > 0.5)
            MaxHeight = safeMaxHeight;
    }

    private void EnsureDialogWithinWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        if (!double.IsFinite(workArea.Width) || workArea.Width <= 0 ||
            !double.IsFinite(workArea.Height) || workArea.Height <= 0)
        {
            return;
        }

        var currentHeight = ActualHeight;
        if (!double.IsFinite(currentHeight) || currentHeight <= 0)
            return;

        if (double.IsFinite(Top))
        {
            var maxTop = Math.Max(workArea.Top, workArea.Bottom - currentHeight);
            if (Top > maxTop)
                Top = Math.Round(maxTop);
            else if (Top < workArea.Top)
                Top = Math.Round(workArea.Top);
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
}

public sealed class CreateBoxDialogViewModel : INotifyPropertyChanged
{
    private string _boxTitle;
    private bool _isFolderPortalMode;
    private string _folderPath = string.Empty;
    private string _titleErrorMessage = string.Empty;
    private string _folderErrorMessage = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public CreateBoxDialogViewModel(string initialTitle)
    {
        _boxTitle = initialTitle;
    }

    public string BoxTitle
    {
        get => _boxTitle;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_boxTitle, next, StringComparison.Ordinal))
                return;

            _boxTitle = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TitlePlaceholderVisibility));

            if (!string.IsNullOrWhiteSpace(_boxTitle) && HasTitleError)
                TitleErrorMessage = string.Empty;
        }
    }

    public Visibility TitlePlaceholderVisibility =>
        string.IsNullOrEmpty(_boxTitle) ? Visibility.Visible : Visibility.Collapsed;

    public bool IsVirtualMode
    {
        get => !_isFolderPortalMode;
        set
        {
            if (value == !_isFolderPortalMode)
                return;

            _isFolderPortalMode = !value;
            NotifyModeChanged();
        }
    }

    public bool IsFolderPortalMode
    {
        get => _isFolderPortalMode;
        set
        {
            if (value == _isFolderPortalMode)
                return;

            _isFolderPortalMode = value;
            NotifyModeChanged();
        }
    }

    public BoxMode SelectedMode =>
        _isFolderPortalMode ? BoxMode.FolderPortal : BoxMode.Virtual;

    public Visibility FolderPickerVisibility =>
        _isFolderPortalMode ? Visibility.Visible : Visibility.Collapsed;

    public string FolderPath
    {
        get => _folderPath;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_folderPath, next, StringComparison.Ordinal))
                return;

            _folderPath = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FolderPlaceholderVisibility));
            OnPropertyChanged(nameof(FolderPathToolTip));

            if (HasFolderError)
                FolderErrorMessage = string.Empty;
        }
    }

    public Visibility FolderPlaceholderVisibility =>
        string.IsNullOrEmpty(_folderPath) ? Visibility.Visible : Visibility.Collapsed;

    public string? FolderPathToolTip =>
        string.IsNullOrWhiteSpace(_folderPath) ? null : _folderPath;

    public string TitleErrorMessage
    {
        get => _titleErrorMessage;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_titleErrorMessage, next, StringComparison.Ordinal))
                return;

            _titleErrorMessage = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasTitleError));
            OnPropertyChanged(nameof(TitleErrorVisibility));
        }
    }

    public bool HasTitleError => !string.IsNullOrWhiteSpace(_titleErrorMessage);

    public Visibility TitleErrorVisibility =>
        HasTitleError ? Visibility.Visible : Visibility.Collapsed;

    public string FolderErrorMessage
    {
        get => _folderErrorMessage;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_folderErrorMessage, next, StringComparison.Ordinal))
                return;

            _folderErrorMessage = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasFolderError));
            OnPropertyChanged(nameof(FolderErrorVisibility));
        }
    }

    public bool HasFolderError => !string.IsNullOrWhiteSpace(_folderErrorMessage);

    public Visibility FolderErrorVisibility =>
        HasFolderError ? Visibility.Visible : Visibility.Collapsed;

    private void NotifyModeChanged()
    {
        OnPropertyChanged(nameof(IsVirtualMode));
        OnPropertyChanged(nameof(IsFolderPortalMode));
        OnPropertyChanged(nameof(SelectedMode));
        OnPropertyChanged(nameof(FolderPickerVisibility));

        if (HasFolderError)
            FolderErrorMessage = string.Empty;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
