using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.Helpers;

public static class SystemShellMenuHelper
{
    public static MenuItem CreateAddSystemIconMenuItem(
        Func<string, bool> isAlreadyAdded,
        Action<SystemShellIconInfo> onAdd)
    {
        ArgumentNullException.ThrowIfNull(isAlreadyAdded);
        ArgumentNullException.ThrowIfNull(onAdd);

        var parentItem = new MenuItem { Header = "添加系统图标" };

        foreach (var info in SystemShellCatalog.BuiltInItems)
        {
            var alreadyAdded = isAlreadyAdded(info.ShellPath);
            var childItem = new MenuItem
            {
                Header = alreadyAdded ? $"{info.DisplayName}（已添加）" : info.DisplayName,
                IsEnabled = !alreadyAdded
            };

            if (!alreadyAdded)
            {
                var captured = info;
                childItem.Click += (_, _) => onAdd(captured);
            }

            parentItem.Items.Add(childItem);
        }

        return parentItem;
    }

    public static MenuItem CreateEmptyRecycleBinMenuItem(
        ShellIconService shellService,
        Action? onDialogOpening = null,
        Action? onDialogClosed = null,
        Action? onEmptied = null)
    {
        ArgumentNullException.ThrowIfNull(shellService);

        var menuItem = new MenuItem { Header = "清空回收站" };
        menuItem.Click += async (_, _) =>
        {
            var confirm = ShowProtectedDialog(
                "确定要永久清空回收站中的所有项目吗？此操作无法撤销。",
                "DeskGrid - 清空回收站",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                onDialogOpening,
                onDialogClosed);

            if (confirm != MessageBoxResult.Yes)
                return;

            EmptyRecycleBinResult result;
            try
            {
                result = await Task.Run(() => shellService.EmptyRecycleBin(0, noConfirmation: true));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemShellMenuHelper] Failed to empty recycle bin: {ex}");
                result = EmptyRecycleBinResult.Failed;
            }

            switch (result)
            {
                case EmptyRecycleBinResult.Emptied:
                    onEmptied?.Invoke();
                    break;

                case EmptyRecycleBinResult.AlreadyEmpty:
                    onEmptied?.Invoke();
                    ShowProtectedDialog(
                        "回收站已经是空的。",
                        "DeskGrid",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information,
                        onDialogOpening,
                        onDialogClosed);
                    break;

                case EmptyRecycleBinResult.Failed:
                    ShowProtectedDialog(
                        "清空回收站失败，请检查是否有文件正在被占用后重试。",
                        "DeskGrid",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning,
                        onDialogOpening,
                        onDialogClosed);
                    break;
            }
        };

        return menuItem;
    }

    private static MessageBoxResult ShowProtectedDialog(
        string message,
        string caption,
        MessageBoxButton button,
        MessageBoxImage image,
        Action? onDialogOpening,
        Action? onDialogClosed)
    {
        onDialogOpening?.Invoke();
        try
        {
            return MessageBox.Show(message, caption, button, image);
        }
        finally
        {
            onDialogClosed?.Invoke();
        }
    }
}
