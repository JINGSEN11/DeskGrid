using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using DeskGrid.App.Helpers;
using DeskGrid.Core.Abstractions;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Services;

public sealed class TrayIconController : IDisposable
{
    private static readonly Uri AppIconPackUri = new("pack://application:,,,/Assets/app.ico", UriKind.Absolute);

    private readonly NativeTrayIcon _trayIcon = new();
    private readonly INativeDesktopIconService _nativeIcons;
    private readonly Func<bool> _areBoxesVisible;
    private readonly Func<bool> _isDockVisible;
    private readonly Action _onCreateBox;
    private readonly Action _onToggleBoxes;
    private readonly Action _onToggleDock;
    private readonly Action _onToggleNativeIcons;
    private readonly Action _onRestoreTaskbar;
    private readonly Action _onOpenSettings;
    private readonly Action _onExit;
    private ContextMenu? _activeContextMenu;

    public TrayIconController(
        INativeDesktopIconService nativeIcons,
        Func<bool> areBoxesVisible,
        Func<bool> isDockVisible,
        Action onCreateBox,
        Action onToggleBoxes,
        Action onToggleDock,
        Action onToggleNativeIcons,
        Action onRestoreTaskbar,
        Action onOpenSettings,
        Action onExit)
    {
        _nativeIcons = nativeIcons;
        _areBoxesVisible = areBoxesVisible;
        _isDockVisible = isDockVisible;
        _onCreateBox = onCreateBox;
        _onToggleBoxes = onToggleBoxes;
        _onToggleDock = onToggleDock;
        _onToggleNativeIcons = onToggleNativeIcons;
        _onRestoreTaskbar = onRestoreTaskbar;
        _onOpenSettings = onOpenSettings;
        _onExit = onExit;

        _trayIcon.LeftDoubleClicked += OnTrayLeftDoubleClicked;
        _trayIcon.RightClicked += OnTrayRightClicked;
        _trayIcon.Show("DeskGrid - 桌面整理助手", LoadAppIconBytes());
    }

    private void OnTrayLeftDoubleClicked(object? sender, EventArgs e) => _onToggleBoxes();

    private void OnTrayRightClicked(object? sender, EventArgs e) => ShowFluentTrayMenu();

    /// <summary>
    /// Opens DeskGrid's own Fluent tray context menu directly at the specified physical screen
    /// coordinate, clamped inside the target monitor's working area.
    /// </summary>
    public void ShowTrayMenuAt(int physicalScreenX, int physicalScreenY)
    {
        _trayIcon.FocusHostWindow();
        ShowFluentTrayMenu((physicalScreenX, physicalScreenY));
    }

    private static byte[]? LoadAppIconBytes()
    {
        try
        {
            var streamInfo = Application.GetResourceStream(AppIconPackUri);
            if (streamInfo?.Stream is null)
                return null;

            using var stream = streamInfo.Stream;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private void ShowFluentTrayMenu((int X, int Y)? anchorScreenPx = null)
    {
        if (_activeContextMenu is not null)
        {
            _activeContextMenu.IsOpen = false;
            _activeContextMenu = null;
        }

        var menu = ThemePalette.CreateThemedContextMenu();
        menu.Placement = PlacementMode.MousePoint;
        nint popupHwnd = 0;
        menu.Opened += (_, _) =>
        {
            if (PresentationSource.FromVisual(menu) is HwndSource source && source.Handle != 0)
            {
                popupHwnd = source.Handle;
                if (anchorScreenPx.HasValue)
                {
                    var anchor = anchorScreenPx.Value;
                    CustomSystemTrayService.PositionOwnPopupMenuAt(source.Handle, anchor.X, anchor.Y);
                }
            }
        };
        var exitPending = false;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeContextMenu, menu))
                _activeContextMenu = null;
            if (exitPending)
            {
                exitPending = false;
                _onExit();
            }
        };

        var newBoxMi = new MenuItem { Header = "新建桌面盒子..." };
        newBoxMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            _onCreateBox();
        };
        menu.Items.Add(newBoxMi);

        var toggleBoxesMi = new MenuItem
        {
            Header = _areBoxesVisible() ? "隐藏所有桌面盒子" : "显示所有桌面盒子"
        };
        toggleBoxesMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            _onToggleBoxes();
        };
        menu.Items.Add(toggleBoxesMi);

        var toggleDockMi = new MenuItem
        {
            Header = _isDockVisible() ? "隐藏 Dock 栏" : "显示 Dock 栏"
        };
        toggleDockMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            _onToggleDock();
        };
        menu.Items.Add(toggleDockMi);

        var toggleNativeMi = new MenuItem
        {
            Header = _nativeIcons.AreIconsVisible() ? "隐藏系统原生桌面图标" : "显示系统原生桌面图标"
        };
        toggleNativeMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            _onToggleNativeIcons();
        };
        menu.Items.Add(toggleNativeMi);

        menu.Items.Add(new Separator());

        var restoreTaskbarMi = new MenuItem { Header = "恢复系统任务栏" };
        restoreTaskbarMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            _onRestoreTaskbar();
        };
        menu.Items.Add(restoreTaskbarMi);

        var settingsMi = new MenuItem { Header = "偏好设置..." };
        settingsMi.Click += (_, _) =>
        {
            menu.IsOpen = false;
            _onOpenSettings();
        };
        menu.Items.Add(settingsMi);

        menu.Items.Add(new Separator());

        var exitMi = new MenuItem { Header = "安全退出 DeskGrid" };
        exitMi.Click += (_, _) =>
        {
            // Exit only after the popup has actually closed (Closed event), otherwise the
            // tray menu HwndSource can outlive the shutdown and linger on screen. Hide the
            // popup HWND synchronously first so it vanishes immediately even if OnExit blocks.
            exitPending = true;
            SystemShellActionService.HideWindowImmediately(popupHwnd);
            menu.IsOpen = false;
        };
        menu.Items.Add(exitMi);

        _activeContextMenu = menu;
        menu.IsOpen = true;
    }

    public void Dispose()
    {
        _trayIcon.LeftDoubleClicked -= OnTrayLeftDoubleClicked;
        _trayIcon.RightClicked -= OnTrayRightClicked;
        if (_activeContextMenu is not null)
        {
            _activeContextMenu.IsOpen = false;
            _activeContextMenu = null;
        }
        _trayIcon.Dispose();
    }
}
