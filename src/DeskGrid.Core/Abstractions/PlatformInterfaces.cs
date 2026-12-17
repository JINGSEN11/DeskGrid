using DeskGrid.Core.Models;
using DeskGrid.Core.Services;

namespace DeskGrid.Core.Abstractions;

public interface IWindowTracker : IDisposable
{
    event EventHandler? WindowsChanged;
    IReadOnlyList<RunningWindowInfo> GetRunningWindows();
    void RegisterExcludedWindow(nint hwnd);
    void UnregisterExcludedWindow(nint hwnd);
    void Start();
    void Stop();
    void ActivateWindow(nint hwnd);
    void MinimizeWindow(nint hwnd);
    void CloseWindow(nint hwnd);
}

public interface INativeDesktopIconService
{
    bool IsDesktopShellReady();
    bool AreIconsVisible();
    bool SetIconsVisible(bool visible);
    bool ToggleIcons();
}

public interface ITaskbarService : IDisposable
{
    bool IsHiddenByApp { get; }
    bool IsTemporaryPeekActive { get; }
    bool IsTaskbarCurrentlyVisible();
    void SetTaskbarHidden(bool hidden);
    bool BeginTemporaryTrayPeek();
    void EndTemporaryTrayPeek();
    bool RehideTaskbarIfHidden();
    bool RehideVisibleTaskbarsIfHidden();
    void RestoreTaskbar();
    void RestoreIfHidden();
    void RecoverFromCrashIfNeeded();
}

public interface IFullscreenMonitor : IDisposable
{
    event EventHandler<bool>? FullscreenStateChanged;
    event EventHandler<IReadOnlySet<nint>>? FullscreenMonitorsChanged;
    bool IsFullscreenActive { get; }
    IReadOnlySet<nint> FullscreenMonitorHandles { get; }
    bool IsMonitorFullscreen(nint monitorHandle);
    void UpdateDockZones(IReadOnlyList<DockMonitorZone> zones);
    void SetEnabled(bool enabled);
    void RefreshNow();
    void Start();
    void Stop();
}

public interface IStartupService
{
    bool IsEnabled();
    void SetEnabled(bool enabled, string executablePath);
}

public interface IFileOperationsService
{
    void OpenPath(string path, string? arguments = null, bool asAdmin = false);
    void RevealInExplorer(string path);
    bool MoveToRecycleBin(string path);
    string? ResolveShortcutTarget(string lnkPath);
    string RenameFileSystemEntry(string fullPath, string newName);
    string TransferIntoFolder(string sourcePath, string destinationFolder, bool copy);
}
