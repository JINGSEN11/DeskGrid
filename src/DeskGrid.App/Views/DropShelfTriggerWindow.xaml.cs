using System.Windows;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Views;

public partial class DropShelfTriggerWindow : Window
{
    private readonly Action _onDragEntered;
    private readonly Action<IDataObject>? _onDropped;
    private readonly Action? _onDragEnded;
    private ShelfEdge _currentEdge = ShelfEdge.Right;
    private DisplayMonitorInfo? _currentMonitor;
    private double _verticalAnchorRatio = DropShelfSettings.DefaultVerticalAnchor;
    private bool _isDragActive;

    public bool IsDragActive => _isDragActive;

    public DropShelfTriggerWindow(
        Action onDragEntered,
        Action<IDataObject>? onDropped = null,
        Action? onDragEnded = null)
    {
        _onDragEntered = onDragEntered ?? throw new ArgumentNullException(nameof(onDragEntered));
        _onDropped = onDropped;
        _onDragEnded = onDragEnded;
        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        DesktopHostService.ConfigureNoActivateToolWindow(this);
        DesktopHostService.AttachNoActivateMessageHook(this);

        if (_currentMonitor is not null)
            ApplyPlacement(_currentMonitor, _currentEdge);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        DesktopHostService.DetachNoActivateMessageHook(this);
    }

    public void UpdatePlacement(DisplayMonitorInfo monitor, ShelfEdge edge, double verticalAnchorRatio = DropShelfSettings.DefaultVerticalAnchor)
    {
        _currentMonitor = monitor;
        _currentEdge = edge;
        _verticalAnchorRatio = DropShelfLayoutCalculator.ClampAnchorRatio(verticalAnchorRatio);
        ApplyPlacement(monitor, edge);
    }

    public void SetTriggerActive(bool active)
    {
        if (active)
        {
            if (!IsVisible)
                Show();

            if (_currentMonitor is not null)
                ApplyPlacement(_currentMonitor, _currentEdge);

            DesktopHostService.ConfigureNoActivateToolWindow(this);
            DisplayMonitorService.SetWindowTopmostNoActivate(this, true);
        }
        else
        {
            _isDragActive = false;
            if (IsVisible)
                Hide();
        }
    }

    private void ApplyPlacement(DisplayMonitorInfo monitor, ShelfEdge edge)
    {
        var placement = DropShelfLayoutCalculator.CalculateTriggerPlacement(monitor, edge, verticalAnchorRatio: _verticalAnchorRatio);
        Width = DropShelfLayoutCalculator.DefaultTriggerWidthDip;
        Height = Math.Max(40.0, placement.PhysicalHeight / monitor.SafeDpiScaleY);

        var moved = DisplayMonitorService.MoveAndResizeWindowPhysical(
            this,
            placement.PhysicalLeft,
            placement.PhysicalTop,
            placement.PhysicalWidth,
            placement.PhysicalHeight,
            topmost: true);

        if (!moved)
        {
            Left = placement.DipLeft;
            Top = placement.DipTop;
        }
    }

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        e.Effects = HasSupportedPayload(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;

        if (e.Effects == DragDropEffects.Copy)
        {
            _isDragActive = true;
            _onDragEntered();
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = HasSupportedPayload(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        if (!_isDragActive)
            return;

        _isDragActive = false;
        _onDragEnded?.Invoke();
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        var hadDrag = _isDragActive;
        _isDragActive = false;

        if (!HasSupportedPayload(e.Data))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            if (hadDrag)
                _onDragEnded?.Invoke();
            return;
        }

        _onDropped?.Invoke(e.Data);
        _onDragEnded?.Invoke();
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private static bool HasSupportedPayload(IDataObject data)
    {
        try
        {
            return data.GetDataPresent(DataFormats.FileDrop) ||
                   data.GetDataPresent(DataFormats.Bitmap) ||
                   data.GetDataPresent(DataFormats.UnicodeText);
        }
        catch
        {
            return false;
        }
    }
}
