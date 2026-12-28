using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using DeskGrid.App.Helpers;
using DeskGrid.App.Services;
using DeskGrid.App.ViewModels;
using DeskGrid.App.Views;
using DeskGrid.Core.Models;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;
using Microsoft.Win32;

namespace DeskGrid.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = "Local\\DeskGrid_SingleInstance_Mutex_v1";
    private const int FollowMouseSwitchDwellMs = 150;

    private Mutex? _singleInstanceMutex;
    private ConfigService _configService = null!;
    private AppConfig _config = null!;
    private BoxManager _boxManager = null!;
    private DockManager _dockManager = null!;
    private StartMenuManager _startMenuManager = null!;

    private readonly ShellIconService _shellService = new();
    private readonly NativeDesktopIconService _nativeIcons = new();
    private readonly DesktopHostService _desktopHost = new();
    private readonly WindowTrackerService _windowTracker = new();
    private readonly FullscreenMonitorService _fullscreenMonitor = new();
    private readonly StartupRegistryService _startupService = new();
    private readonly DesktopWatcherService _desktopWatcher = new();
    private readonly FocusModeService _focusModeService = new();
    private readonly SystemAudioService _audioService = new();
    private readonly SystemBrightnessService _brightnessService = new();
    private readonly SystemBluetoothService _bluetoothService = new();
    private readonly SystemNetworkService _networkService = new();
    private readonly SystemTrayService _systemTrayService = new();
    private readonly SystemTrayPeekStateMachine _trayPeekStateMachine = new();
    private SystemTrayTaskbarRecoveryCoordinator _trayRecoveryCoordinator = null!;
    private CustomSystemTrayService _customSystemTrayService = null!;
    private readonly StartMenuForegroundWatcher _startMenuForegroundWatcher = new();
    private readonly DockWheelSwitchAccumulator _dockWheelSwitchAccumulator = new();
    private StartMenuTaskbarGuardCoordinator _startMenuGuardCoordinator = null!;
    private readonly ProcessMemoryTrimmer _memoryTrimmer = new();
    private readonly DispatcherExceptionClassifier _dispatcherExceptionClassifier = new();
    private TaskbarService _taskbarService = null!;
    private TrayIconController? _trayController;

    private readonly Dictionary<string, DesktopBoxWindow> _boxWindows = new(StringComparer.Ordinal);
    private readonly List<DockWindow> _dockWindows = [];
    private ControlCenterWindow? _controlCenterWindow;
    private DateTime _lastControlCenterDeactivatedUtc = DateTime.MinValue;
    private StartPanelWindow? _startPanelWindow;
    private DateTime _lastStartPanelDeactivatedUtc = DateTime.MinValue;
    private SystemTrayPopupWindow? _systemTrayPopupWindow;
    private DateTime _lastSystemTrayPopupDeactivatedUtc = DateTime.MinValue;
    private SettingsWindow? _settingsWindow;
    private NotificationToastWindow? _activeToast;
    private DropShelfService? _dropShelfService;
    private DropShelfTriggerWindow? _dropShelfTriggerWindow;
    private DropShelfWindow? _dropShelfWindow;

    private DispatcherTimer? _followMouseTimer;
    private DispatcherTimer? _edgeRevealTimer;
    private DispatcherTimer? _trayPeekMonitorTimer;
    private DispatcherTimer? _startMenuWatchTimer;
    private DispatcherTimer? _idleMemoryTrimTimer;
    private readonly List<DispatcherTimer> _trayRecoveryTimers = [];
    private readonly List<DispatcherTimer> _startMenuGuardTimers = [];
    private FrameworkElement? _activeTrayTriggerButton;
    private bool _trayPeekGlobalClickSubscribed;
    private bool _trayEventSignalQueued;
    private bool _startMenuEventSignalQueued;
    private CancellationTokenSource? _nativeIconRestoreCts;
    private string? _pendingFollowMonitorDevice;
    private long _pendingFollowSinceMs;
    private int _lastFollowCursorX = int.MinValue;
    private int _lastFollowCursorY = int.MinValue;
    private int _lastEdgeCursorX = int.MinValue;
    private int _lastEdgeCursorY = int.MinValue;
    private int _dockRebuildGeneration;
    private string _activeMultiMonitorMode = string.Empty;
    private bool _activeDockEnabled;
    private bool _displaySettingsSubscribed;
    private bool _isAutostartLaunch;
    private bool _backgroundMonitorsStarted;
    private bool _firstRunPromptShown;
    private int _shutdownRequested;
    private int _showingRecoverableUiErrorDialog;
    private Task? _exitRestoreTask;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _isAutostartLaunch = e.Args.Any(arg =>
            string.Equals(arg, "--autostart", StringComparison.OrdinalIgnoreCase));

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show("DeskGrid 已在后台运行，请从系统托盘打开。", "DeskGrid", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        _configService = new ConfigService();
        _customSystemTrayService = new CustomSystemTrayService(_shellService);
        _taskbarService = new TaskbarService(_configService.ConfigDirectory);
        _trayRecoveryCoordinator = new SystemTrayTaskbarRecoveryCoordinator(
            _trayPeekStateMachine,
            isTaskbarHiddenByApp: () => _taskbarService?.IsHiddenByApp == true,
            startMonitoring: StartTrayPeekMonitor,
            stopMonitoring: StopTrayPeekMonitor,
            rehideTaskbar: RehideTaskbarAfterTrayDismiss,
            restorePrimaryDockTopmost: RestoreDocksTopmostAfterTrayDismiss,
            scheduleDelayed: ScheduleTrayRecoveryDelayed);
        _startMenuGuardCoordinator = new StartMenuTaskbarGuardCoordinator(
            isTaskbarHiddenByApp: () => _taskbarService?.IsHiddenByApp == true,
            rehideVisibleTaskbars: RehideVisibleTaskbarsDuringStartMenu,
            restoreDocksTopmost: RestoreDocksTopmostAfterTrayDismiss,
            startWatch: StartStartMenuTaskbarWatch,
            stopWatch: StopStartMenuTaskbarWatch,
            scheduleDelayed: ScheduleStartMenuGuardDelayed);

        // Safety: recover taskbar if a previous run terminated abnormally
        _taskbarService.RecoverFromCrashIfNeeded();

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                // Bounded wait only: a hung Explorer must never keep the process alive.
                var restoreTask = _exitRestoreTask ?? Task.Run(RestoreSystemStateCore);
                restoreTask.Wait(400);
            }
            catch
            {
                // Best-effort restore on process exit
            }
        };
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var hadPersistedConfig = _configService.HasPersistedConfig();
        _config = _configService.LoadOrCreate(() =>
            hadPersistedConfig
                ? FirstRunInitializer.CreateDefaultConfig(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height)
                : FirstRunInitializer.CreateFirstRunShellConfig(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height));

        // Earliest stage: restore persisted "Hide Native Desktop Icons" preference immediately
        // (with brief 300ms / 5s retry polling if Windows Explorer SHELLDLL_DefView is still initializing on boot).
        if (_config.HideNativeDesktopIcons)
            ApplyConfiguredNativeIconVisibility(retryIfNotReady: true);

        ThemePalette.ApplyToApplication(this, _config.Appearance.Theme);

        InitializeDomainAndUI();
    }

    private void AttachManagers()
    {
        _boxManager.BoxAdded += OnBoxManagerBoxAdded;
        _boxManager.BoxRemoved += OnBoxManagerBoxRemoved;
        _boxManager.BoxItemsChanged += OnBoxManagerBoxItemsChanged;
        _boxManager.DefaultInboxChanged += OnBoxManagerDefaultInboxChanged;
        _dockManager.DockChanged += OnDockManagerChanged;
    }

    private void DetachManagers()
    {
        if (_boxManager is not null)
        {
            _boxManager.BoxAdded -= OnBoxManagerBoxAdded;
            _boxManager.BoxRemoved -= OnBoxManagerBoxRemoved;
            _boxManager.BoxItemsChanged -= OnBoxManagerBoxItemsChanged;
            _boxManager.DefaultInboxChanged -= OnBoxManagerDefaultInboxChanged;
        }

        if (_dockManager is not null)
            _dockManager.DockChanged -= OnDockManagerChanged;
    }

    private void OnBoxManagerBoxAdded(object? sender, BoxConfig box) => Dispatcher.Invoke(() => SpawnBoxWindow(box));
    private void OnBoxManagerBoxRemoved(object? sender, string boxId) => Dispatcher.Invoke(() => CloseBoxWindow(boxId));
    private void OnBoxManagerBoxItemsChanged(object? sender, string boxId) => Dispatcher.Invoke(() =>
    {
        if (_boxWindows.TryGetValue(boxId, out var win))
            win.RefreshItems();
    });
    private void OnBoxManagerDefaultInboxChanged(object? sender, EventArgs e) => Dispatcher.Invoke(RefreshAllBoxVisuals);
    private void OnDockManagerChanged(object? sender, EventArgs e) => Dispatcher.Invoke(RefreshAllDocks);
    private void OnWindowTrackerWindowsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(DispatcherPriority.Background, RefreshAllDocks);
    private void OnFullscreenMonitorsChanged(object? sender, IReadOnlySet<nint> e) => Dispatcher.BeginInvoke(DispatcherPriority.Background, SyncFullscreenStateToDocks);
    private void OnEmptyDesktopDoubleClicked(object? sender, EventArgs e) => Dispatcher.Invoke(() =>
    {
        if (_config.Behavior.DoubleClickDesktopToToggleBoxes)
            ToggleAllBoxesVisibility();
    });

    private void OnGlobalMouseWheel(object? sender, GlobalMouseWheelEventArgs e)
    {
        if (!_config.ShowDock || !_config.Dock.Enabled || !_config.Dock.EnableWheelDesktopSwitch)
        {
            _dockWheelSwitchAccumulator.Reset();
            return;
        }

        if (SystemShellActionService.IsAnyDesktopSwitchModifierPressed())
        {
            _dockWheelSwitchAccumulator.Reset();
            return;
        }

        if (e.ResetAccumulatorBeforeHandling)
            _dockWheelSwitchAccumulator.Reset();

        var isOverDockPill = false;
        foreach (var dock in _dockWindows)
        {
            if (dock.IsScreenPointOnDockPill(e.ScreenX, e.ScreenY))
            {
                isOverDockPill = true;
                break;
            }
        }

        if (!isOverDockPill)
        {
            _dockWheelSwitchAccumulator.Reset();
            return;
        }

        var direction = _dockWheelSwitchAccumulator.OnWheel(e.WheelDelta, Environment.TickCount64);
        if (direction is int desktopDirection &&
            SystemShellActionService.SwitchVirtualDesktop(desktopDirection))
        {
            RequestMemoryTrim();
        }
    }

    private void OnFollowMouseTimerTick(object? sender, EventArgs e) => OnFollowMouseTick();
    private void OnEdgeRevealTimerTick(object? sender, EventArgs e) => OnEdgeRevealTick();
    private void OnTrayPeekMonitorTimerTick(object? sender, EventArgs e) => OnTrayPeekMonitorTick();
    private void OnStartMenuWatchTimerTick(object? sender, EventArgs e) => OnStartMenuWatchTick();

    private void InitializeDomainAndUI()
    {
        _boxManager = new BoxManager(_config, _configService);
        _dockManager = new DockManager(_config, _configService);
        _startMenuManager = new StartMenuManager(_config, _configService);

        AttachManagers();
        _desktopWatcher.DesktopItemDetected += OnDesktopItemDetected;

        _windowTracker.WindowsChanged += OnWindowTrackerWindowsChanged;
        _fullscreenMonitor.FullscreenMonitorsChanged += OnFullscreenMonitorsChanged;
        _desktopHost.EmptyDesktopDoubleClicked += OnEmptyDesktopDoubleClicked;
        _desktopHost.GlobalMouseWheel += OnGlobalMouseWheel;

        // Prime cached monitor geometry once at startup (zero GDI enumeration during timer ticks)
        DisplayMonitorService.RefreshMonitors();

        if (!_displaySettingsSubscribed)
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _displaySettingsSubscribed = true;
        }

        _followMouseTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(95)
        };
        _followMouseTimer.Tick += OnFollowMouseTimerTick;

        _edgeRevealTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(85)
        };
        _edgeRevealTimer.Tick += OnEdgeRevealTimerTick;

        // First-paint critical path: spawn desktop boxes & Dock windows immediately
        foreach (var box in _config.Boxes)
            SpawnBoxWindow(box);

        ScheduleRebuildDockWindows(refreshDisplayCache: false);
        EnsureDropShelfInitialized();
        SyncDropShelfState();

        // Spawn System Tray
        _trayController ??= new TrayIconController(
            _nativeIcons,
            () => _config.Behavior.BoxesVisible,
            () => _config.ShowDock,
            OpenCreateBoxDialog,
            ToggleAllBoxesVisibility,
            ToggleDockVisibility,
            ToggleNativeDesktopIcons,
            EmergencyRestoreSystemState,
            ShowSettingsWindow,
            ShutdownSafely);

        ApplySystemSettings();

        // Defer non-first-frame background hooks/monitors until right after initial windows render
        Dispatcher.BeginInvoke(
            _isAutostartLaunch ? DispatcherPriority.ApplicationIdle : DispatcherPriority.Background,
            StartDeferredBackgroundMonitors);

        if (!_config.HasCompletedFirstRunPrompt)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, ShowFirstRunWelcomePrompt);
        }
    }

    private void ShowFirstRunWelcomePrompt()
    {
        if (_firstRunPromptShown || _config is null || _config.HasCompletedFirstRunPrompt)
            return;

        _firstRunPromptShown = true;

        var scanResult = DesktopOrganizerService.ScanDesktop();
        var welcomeDialog = new FirstRunWelcomeDialog(scanResult, _config.Appearance.Theme);
        var startGuide = welcomeDialog.ShowDialog() == true && welcomeDialog.ShouldOrganizeDesktop;

        var workArea = SystemParameters.WorkArea;
        var appliedCustomGuide = false;

        if (startGuide && scanResult.TotalCount > 0)
        {
            var guideDialog = new CategorizationGuideDialog(
                scanResult,
                _config.Appearance.Theme,
                showReplaceOption: false,
                shellIconService: _shellService);

            if (guideDialog.ShowDialog() == true && guideDialog.SelectedGroups.Any(g => g.IsSelected))
            {
                var created = FirstRunInitializer.ApplyCategorizationSelections(
                    _config,
                    scanResult,
                    guideDialog.SelectedGroups,
                    replaceExistingBoxes: true,
                    workAreaWidth: workArea.Width,
                    workAreaHeight: workArea.Height);
                appliedCustomGuide = created > 0;
            }
        }

        if (!appliedCustomGuide)
        {
            FirstRunInitializer.ApplyFirstRunChoice(
                _config,
                organizeDesktop: false,
                workAreaWidth: workArea.Width,
                workAreaHeight: workArea.Height,
                preScanned: scanResult);
        }

        _configService.Save(_config);
        RebuildAllBoxWindows();

        if (appliedCustomGuide)
            ApplyConfiguredNativeIconVisibility(retryIfNotReady: true);
        else
            UpdateAllDockQuickToolStates();

        SyncDesktopWatcherState();

        if (_settingsWindow is { IsClosed: false, IsLoaded: true })
        {
            _settingsWindow.SyncFromConfig();
            if (appliedCustomGuide)
                _settingsWindow.WindowState = WindowState.Minimized;
        }
    }

    private void OpenCategorizationGuideFromSettings()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OpenCategorizationGuideFromSettings);
            return;
        }

        var ownerSettings = _settingsWindow is { IsClosed: false, IsLoaded: true, IsVisible: true } sw ? sw : null;
        var scanResult = DesktopOrganizerService.ScanDesktop();
        var guideDialog = new CategorizationGuideDialog(
            scanResult,
            _config.Appearance.Theme,
            showReplaceOption: _config.Boxes.Count > 0,
            shellIconService: _shellService);

        if (ownerSettings is not null)
        {
            guideDialog.Owner = ownerSettings;
            guideDialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            guideDialog.ShowInTaskbar = false;
        }

        bool? dialogResult;
        ownerSettings?.SetModalOverlayVisible(true);
        try
        {
            dialogResult = guideDialog.ShowDialog();
        }
        finally
        {
            ownerSettings?.SetModalOverlayVisible(false);
        }

        if (dialogResult != true || !guideDialog.SelectedGroups.Any(g => g.IsSelected))
            return;

        var workArea = SystemParameters.WorkArea;
        var createdCount = FirstRunInitializer.ApplyCategorizationSelections(
            _config,
            scanResult,
            guideDialog.SelectedGroups,
            replaceExistingBoxes: guideDialog.ReplaceExistingBoxes,
            workAreaWidth: workArea.Width,
            workAreaHeight: workArea.Height);

        if (createdCount <= 0)
            return;

        _configService.Save(_config);
        RebuildAllBoxWindows();
        ApplyConfiguredNativeIconVisibility(retryIfNotReady: true);
        UpdateAllDockQuickToolStates();
        SyncDesktopWatcherState();

        if (_settingsWindow is { IsClosed: false, IsLoaded: true })
        {
            _settingsWindow.SyncFromConfig();
            // Auto-minimize SettingsWindow so the newly generated Acrylic desktop boxes are immediately visible
            _settingsWindow.WindowState = WindowState.Minimized;
        }
    }

    private void RebuildAllBoxWindows()
    {
        foreach (var existing in _boxWindows.Values.ToList())
            existing.Close();
        _boxWindows.Clear();

        _boxManager.SyncWatchers();
        foreach (var box in _config.Boxes)
            SpawnBoxWindow(box);
    }

    private void RefreshAllBoxVisuals()
    {
        foreach (var win in _boxWindows.Values)
            win.ApplyVisualSettings();
    }

    private void SyncDesktopWatcherState()
    {
        if (_config is not null && _config.Behavior.AutoRouteNewDesktopIconsToInbox)
            _desktopWatcher.Start();
        else
            _desktopWatcher.Stop();
    }

    private void OnDesktopItemDetected(object? sender, DesktopItemDetectedEventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_config is null || _boxManager is null || !_config.Behavior.AutoRouteNewDesktopIconsToInbox)
                return;

            var routed = _boxManager.TryRouteNewDesktopItemToInbox(e.FullPath);
            if (routed is null)
                return;

            if (_config.Behavior.BoxesVisible && _boxWindows.TryGetValue(routed.BoxId, out var targetBoxWindow))
            {
                targetBoxWindow.PulseHighlight();
            }

            ShowInboxNotificationToast(routed);
        });
    }

    private void ShowInboxNotificationToast(DesktopInboxRouteResult routed)
    {
        if (_activeToast is not null)
        {
            var previous = _activeToast;
            _activeToast = null;
            try { previous.DismissWithFade(); } catch { }
        }

        var toast = new NotificationToastWindow(
            routed.DisplayName,
            routed.BoxTitle,
            _config,
            onUndo: () => _boxManager.RemoveVirtualItem(routed.BoxId, routed.ItemId),
            windowTracker: _windowTracker);

        toast.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeToast, toast))
                _activeToast = null;
        };

        _activeToast = toast;
        toast.Show();
    }

    private void StartDeferredBackgroundMonitors()
    {
        if (_backgroundMonitorsStarted)
            return;

        _backgroundMonitorsStarted = true;
        _windowTracker.Start();
        SyncDockZonesToFullscreenMonitor(refreshNow: false);
        _fullscreenMonitor.Start();
        _desktopHost.StartEmptyDesktopDoubleClickMonitor(Dispatcher);
        SyncDesktopWatcherState();

        RefreshAllDocks();
        SyncDockZonesToFullscreenMonitor(refreshNow: true);
        SyncFullscreenStateToDocks();

        // Trigger a single debounced working-set trim 4 seconds after startup settles
        _memoryTrimmer.RequestTrim(TimeSpan.FromSeconds(4));
        StartIdleMemoryTrimTimer();
    }

    private void RequestMemoryTrim() => _memoryTrimmer.RequestTrim();

    private void StartIdleMemoryTrimTimer()
    {
        if (_idleMemoryTrimTimer is not null)
            return;

        _idleMemoryTrimTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _idleMemoryTrimTimer.Tick += OnIdleMemoryTrimTimerTick;
        _idleMemoryTrimTimer.Start();
    }

    private void OnIdleMemoryTrimTimerTick(object? sender, EventArgs e)
    {
        // Only trim after a short pause in user input so hover/drag interactions never take
        // page-fault jank; the trimmer's own cooldown/debounce still applies.
        if (ProcessMemoryTrimmer.IsSystemIdleFor(TimeSpan.FromSeconds(10)))
            _memoryTrimmer.RequestTrim(TimeSpan.FromSeconds(1));
    }

    private void SpawnBoxWindow(BoxConfig box)
    {
        if (_boxWindows.ContainsKey(box.Id))
            return;

        var win = new DesktopBoxWindow(
            box,
            _config,
            _boxManager,
            _dockManager,
            _shellService,
            GetSiblingBounds,
            ShowDockBar,
            ShutdownSafely);

        _boxWindows[box.Id] = win;
        if (_config.Behavior.BoxesVisible)
            win.Show();
    }

    private void CloseBoxWindow(string boxId)
    {
        if (_boxWindows.Remove(boxId, out var win))
            win.Close();
    }

    private IEnumerable<RectBounds> GetSiblingBounds(string excludeBoxId)
    {
        foreach (var (id, win) in _boxWindows)
        {
            if (id == excludeBoxId) continue;
            yield return win.GetLogicalBounds();
        }
    }

    private void ToggleAllBoxesVisibility()
    {
        SetAllBoxesVisible(!_config.Behavior.BoxesVisible, persist: true);
    }

    private void SetAllBoxesVisible(bool visible, bool persist)
    {
        _config.Behavior.BoxesVisible = visible;
        if (persist)
            _configService.Save(_config);

        foreach (var win in _boxWindows.Values)
        {
            if (visible)
                win.Show();
            else
                win.Hide();
        }

        UpdateAllDockQuickToolStates();
        _controlCenterWindow?.SyncLiveState();
        _startPanelWindow?.SyncLiveState();
    }

    private void ToggleFocusMode()
    {
        if (!_focusModeService.IsFocusModeActive)
        {
            var desktopIconsVisible = _nativeIcons.AreIconsVisible();
            var taskbarVisible = _taskbarService.IsTaskbarCurrentlyVisible();
            var gridsVisible = _config.Behavior.BoxesVisible;

            _focusModeService.EnterFocusMode(
                areDesktopIconsVisible: desktopIconsVisible,
                isTaskbarVisible: taskbarVisible,
                areGridsVisible: gridsVisible);

            CancelNativeIconRestoreLoop();
            if (desktopIconsVisible)
                _nativeIcons.SetIconsVisible(false);

            if (taskbarVisible)
                _taskbarService.SetTaskbarHidden(true);

            if (gridsVisible)
                SetAllBoxesVisible(false, persist: false);
        }
        else
        {
            var restorePlan = _focusModeService.ExitFocusMode();

            if (restorePlan.RestoreDesktopIcons)
                _nativeIcons.SetIconsVisible(true);

            if (restorePlan.RestoreTaskbar)
            {
                CancelPendingTrayRecoveryTimers();
                _trayRecoveryCoordinator?.CancelPendingRecovery();
                _taskbarService.SetTaskbarHidden(false);
            }

            if (restorePlan.RestoreGrids)
                SetAllBoxesVisible(true, persist: false);
        }

        UpdateAllDockQuickToolStates();
        _controlCenterWindow?.SyncLiveState();
        _startPanelWindow?.SyncLiveState();

        if (_config.ShowDock)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (_config.ShowDock)
                {
                    DisplayMonitorService.RefreshMonitors();
                    RepositionAllDocks();
                }
            });
        }
    }

    private void SetSystemTaskbarVisibleFromControlCenter(bool visible)
    {
        if (visible)
            CancelStartMenuTaskbarGuard();
        EndSystemTrayPeekSession(closeNativeOverflow: false, suppressTaskbarRehide: visible);
        _config.Dock.AutoHideSystemTaskbar = !visible;
        _configService.Save(_config);
        _taskbarService.SetTaskbarHidden(!visible);

        if (_config.ShowDock)
        {
            DisplayMonitorService.RefreshMonitors();
            RepositionAllDocks();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (_config.ShowDock)
                {
                    DisplayMonitorService.RefreshMonitors();
                    RepositionAllDocks();
                }
            });
        }

        if (_settingsWindow is { IsClosed: false, IsLoaded: true })
            _settingsWindow.SyncFromConfig();
        _controlCenterWindow?.SyncLiveState();
        _startPanelWindow?.SyncLiveState();
    }

    private void SetSmartAutoHideEnabledFromControlCenter(bool enabled)
    {
        var zones = BuildCurrentDockMonitorZones();
        var hasActiveOverlay = _dockWindows.Any(d => !d.IsClosed && d.HasActiveOverlay);

        SmartAutoHideCoordinator.ApplyToggle(
            _config,
            _fullscreenMonitor,
            zones,
            _configService.Save,
            enabled,
            hasActiveOverlay);

        SyncFullscreenStateToDocks();

        if (_settingsWindow is { IsClosed: false, IsLoaded: true })
            _settingsWindow.SyncFromConfig();
        _controlCenterWindow?.SyncLiveState();
        _startPanelWindow?.SyncLiveState();
    }

    private void OnControlCenterDismissed()
    {
        if (_config is not null && _config.Dock.AutoHideOnFullscreen)
            SyncFullscreenStateToDocks();
        SyncWheelHitTargetsToDesktopHost();
    }

    private void ToggleDockClockVisibility()
    {
        _config.Dock.ShowDockClock = !_config.Dock.ShowDockClock;
        _configService.Save(_config);

        foreach (var dock in _dockWindows)
        {
            if (!dock.IsClosed)
                dock.ApplySettings();
        }

        if (_settingsWindow is { IsClosed: false, IsLoaded: true })
            _settingsWindow.SyncFromConfig();
        _controlCenterWindow?.SyncLiveState();
        _startPanelWindow?.SyncLiveState();
    }

    private void ToggleControlCenter(
        FrameworkElement anchorButton,
        FrameworkElement anchorDockPill,
        DisplayMonitorInfo monitor)
    {
        _systemTrayPopupWindow?.HidePanel();
        var isCurrentlyVisible = _controlCenterWindow is { IsPermanentlyClosed: false, IsVisible: true };
        var action = ControlCenterToggleGuard.DecideToggle(
            isCurrentlyVisible: isCurrentlyVisible,
            lastDeactivatedUtc: _lastControlCenterDeactivatedUtc,
            nowUtc: DateTime.UtcNow,
            debounceMs: ControlCenterToggleGuard.DefaultDeactivateDebounceMs);

        if (action == ControlCenterToggleAction.Close)
        {
            _controlCenterWindow?.HidePanel();
            return;
        }

        if (action == ControlCenterToggleAction.IgnoreDebounced)
            return;

        if (_controlCenterWindow is null || _controlCenterWindow.IsPermanentlyClosed)
        {
            var cc = new ControlCenterWindow(
                new ControlCenterHostBridge(this),
                _audioService,
                _brightnessService,
                _bluetoothService,
                _networkService,
                onDeactivatedUtc: utc => _lastControlCenterDeactivatedUtc = utc,
                onDismissed: OnControlCenterDismissed);
            cc.Closed += (_, _) =>
            {
                if (ReferenceEquals(_controlCenterWindow, cc))
                    _controlCenterWindow = null;
            };
            _controlCenterWindow = cc;
        }

        _controlCenterWindow.OpenAnchored(
            anchorButton,
            anchorDockPill,
            monitor,
            _config.Dock.DockEdge);
        SyncWheelHitTargetsToDesktopHost();
    }

    private void HideControlCenter()
    {
        _controlCenterWindow?.HidePanel();
        SyncWheelHitTargetsToDesktopHost();
    }

    private bool IsControlCenterOpenOnDock(Window dockWindow) =>
        _controlCenterWindow?.IsOpenOnDock(dockWindow) == true;

    private void ToggleStartPanel(
        FrameworkElement anchorButton,
        FrameworkElement anchorDockPill,
        DisplayMonitorInfo monitor)
    {
        if (_config.StartMenu is { UseCustomStartPanel: false })
        {
            HideStartPanel();
            OpenStartMenuFromDock(monitor);
            return;
        }

        var isCurrentlyVisible = _startPanelWindow is { IsPermanentlyClosed: false, IsVisible: true };
        var action = ControlCenterToggleGuard.DecideToggle(
            isCurrentlyVisible: isCurrentlyVisible,
            lastDeactivatedUtc: _lastStartPanelDeactivatedUtc,
            nowUtc: DateTime.UtcNow,
            debounceMs: ControlCenterToggleGuard.DefaultDeactivateDebounceMs);

        if (action == ControlCenterToggleAction.Close)
        {
            _startPanelWindow?.HidePanel();
            return;
        }

        if (action == ControlCenterToggleAction.IgnoreDebounced)
            return;

        if (_startPanelWindow is null || _startPanelWindow.IsPermanentlyClosed)
        {
            var sp = new StartPanelWindow(
                _config,
                _startMenuManager,
                _shellService,
                hwnd => _windowTracker.RegisterExcludedWindow(hwnd),
                hwnd => _windowTracker.UnregisterExcludedWindow(hwnd),
                onDeactivatedUtc: utc => _lastStartPanelDeactivatedUtc = utc,
                onDismissed: OnStartPanelDismissed,
                requestMemoryTrim: RequestMemoryTrim,
                pinToDock: (targetPath, displayName, resolved) =>
                    _dockManager.PinItem(targetPath, displayName, resolved));
            sp.Closed += (_, _) =>
            {
                if (ReferenceEquals(_startPanelWindow, sp))
                    _startPanelWindow = null;
                ScheduleOverlayCleanup();
            };
            _startPanelWindow = sp;
        }

        _startPanelWindow.OpenAnchored(anchorButton, monitor, _config.Dock.DockEdge, anchorDockPill);
        SyncWheelHitTargetsToDesktopHost();
    }

    private void HideStartPanel()
    {
        _startPanelWindow?.HidePanel();
        SyncWheelHitTargetsToDesktopHost();
    }

    private bool IsStartPanelOpenOnDock(Window dockWindow) =>
        _startPanelWindow?.IsOpenOnDock(dockWindow) == true;

    private void OnStartPanelDismissed()
    {
        if (_config is not null && _config.Dock.AutoHideOnFullscreen)
            SyncFullscreenStateToDocks();
        SyncWheelHitTargetsToDesktopHost();
    }

    private DateTime _lastOverlayCleanupUtc = DateTime.MinValue;

    /// <summary>
    /// Requests a lightweight working-set trim shortly after the Start panel closes.
    /// Picker memory is already bounded (incremental materialization, transient 48px icons,
    /// cancellation on close), so a blocking full GC per close is avoided to prevent UI jank;
    /// ProcessMemoryTrimmer enforces its own debounce and cooldown window.
    /// </summary>
    private void ScheduleOverlayCleanup()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastOverlayCleanupUtc).TotalMilliseconds < 1500)
            return;
        _lastOverlayCleanupUtc = now;

        _memoryTrimmer.RequestTrim(TimeSpan.FromMilliseconds(400));
    }

    private bool IsSystemTrayPopupOpen() =>
        (_systemTrayPopupWindow is { IsPermanentlyClosed: false } trayPopup &&
         (trayPopup.IsVisible || trayPopup.HasActiveContextMenu)) ||
        _trayPeekStateMachine.IsActive ||
        _systemTrayService.IsOverflowWindowVisible();

    // Win10 19045 等旧系统没有 Win11 22H2+ 的 XAML 溢出岛与 NotifyIconSettings。
    private static bool UsesNativeTrayOverflowFallback => Environment.OSVersion.Version.Build < 22621;

    private void OnSystemTrayPopupDismissed()
    {
        if (_config is not null && _config.Dock.AutoHideOnFullscreen)
            SyncFullscreenStateToDocks();
        SyncWheelHitTargetsToDesktopHost();
    }

    private void OpenStartMenuFromDock(DisplayMonitorInfo targetMonitor)
    {
        _systemTrayPopupWindow?.HidePanel();
        _startMenuGuardCoordinator.NotifyStartMenuTriggered(DateTime.UtcNow);
        _ = SystemShellActionService.OpenStartMenuAsync(targetMonitor);
    }

    private bool RehideVisibleTaskbarsDuringStartMenu()
    {
        if (_taskbarService is null || !_taskbarService.IsHiddenByApp)
            return false;

        return _taskbarService.RehideVisibleTaskbarsIfHidden();
    }

    private void StartStartMenuTaskbarWatch()
    {
        if (_startMenuWatchTimer is null)
        {
            _startMenuWatchTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _startMenuWatchTimer.Tick += OnStartMenuWatchTimerTick;
        }

        if (!_startMenuWatchTimer.IsEnabled)
            _startMenuWatchTimer.Start();

        _startMenuForegroundWatcher.Start(OnStartMenuForegroundWinEvent);
    }

    private void StopStartMenuTaskbarWatch()
    {
        _startMenuWatchTimer?.Stop();
        _startMenuForegroundWatcher.Stop();
        _startMenuEventSignalQueued = false;
    }

    private void OnStartMenuForegroundWinEvent()
    {
        if (_startMenuEventSignalQueued || !_startMenuGuardCoordinator.IsWatching)
            return;

        _startMenuEventSignalQueued = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            _startMenuEventSignalQueued = false;
            OnStartMenuWatchTick();
        });
    }

    private void OnStartMenuWatchTick()
    {
        if (!_startMenuGuardCoordinator.IsWatching)
        {
            StopStartMenuTaskbarWatch();
            return;
        }

        var isStartMenuFg = SystemShellActionService.IsForegroundStartMenuWindow();
        _startMenuGuardCoordinator.HandleForegroundObservation(isStartMenuFg, DateTime.UtcNow);
    }

    private void ScheduleStartMenuGuardDelayed(int delayMs, Action callback)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(1, delayMs))
        };

        void OnTick(object? s, EventArgs e)
        {
            timer.Tick -= OnTick;
            timer.Stop();
            _startMenuGuardTimers.Remove(timer);
            callback();
        }

        timer.Tick += OnTick;
        _startMenuGuardTimers.Add(timer);
        timer.Start();
    }

    private void CancelStartMenuTaskbarGuard()
    {
        _startMenuGuardCoordinator?.Cancel();
        for (var i = _startMenuGuardTimers.Count - 1; i >= 0; i--)
        {
            try { _startMenuGuardTimers[i].Stop(); } catch { }
        }
        _startMenuGuardTimers.Clear();
    }

    private void ToggleSystemTrayFromDock(
        FrameworkElement triggerButton,
        FrameworkElement anchorDockPill,
        DisplayMonitorInfo targetMonitor)
    {
        // v0.3.7 的自绘托盘弹窗依赖 Win11 22H2+ 的 XAML 溢出岛与 NotifyIconSettings 注册表；
        // Win10 上没有该结构会始终显示空列表，直接走原生溢出面板（与 v0.3.6 一致）。
        if (UsesNativeTrayOverflowFallback)
        {
            ToggleNativeSystemTrayOverflow(triggerButton, targetMonitor);
            return;
        }

        if (_trayRecoveryCoordinator.IsActive || _systemTrayService.IsOverflowWindowVisible())
        {
            EndSystemTrayPeekSession(closeNativeOverflow: true);
            return;
        }

        var isCurrentlyVisible = _systemTrayPopupWindow is { IsPermanentlyClosed: false } existing &&
                                 (existing.IsVisible || existing.HasActiveContextMenu);
        var action = ControlCenterToggleGuard.DecideToggle(
            isCurrentlyVisible: isCurrentlyVisible,
            lastDeactivatedUtc: _lastSystemTrayPopupDeactivatedUtc,
            nowUtc: DateTime.UtcNow,
            debounceMs: ControlCenterToggleGuard.DefaultDeactivateDebounceMs);

        if (action == ControlCenterToggleAction.Close)
        {
            _systemTrayPopupWindow?.HidePanel();
            return;
        }

        if (action == ControlCenterToggleAction.IgnoreDebounced)
            return;

        if (_systemTrayPopupWindow is null || _systemTrayPopupWindow.IsPermanentlyClosed)
        {
            var popup = new SystemTrayPopupWindow(
                _customSystemTrayService,
                isDarkTheme: () => ThemePalette.IsDarkMode(_config.Appearance.Theme),
                registerExcludedHwnd: hwnd => _windowTracker.RegisterExcludedWindow(hwnd),
                unregisterExcludedHwnd: hwnd => _windowTracker.UnregisterExcludedWindow(hwnd),
                onDeactivatedUtc: utc => _lastSystemTrayPopupDeactivatedUtc = utc,
                onDismissed: OnSystemTrayPopupDismissed,
                onOpenNativeTray: OpenNativeSystemTrayEscapeHatch,
                onShowOwnTrayMenuAt: (originX, originY) =>
                    Dispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        () => _trayController?.ShowTrayMenuAt(originX, originY)),
                requestMemoryTrim: RequestMemoryTrim);
            popup.Closed += (_, _) =>
            {
                if (ReferenceEquals(_systemTrayPopupWindow, popup))
                    _systemTrayPopupWindow = null;
                _memoryTrimmer.RequestTrim();
            };
            _systemTrayPopupWindow = popup;
        }

        _systemTrayPopupWindow.OpenAnchored(
            triggerButton,
            anchorDockPill,
            targetMonitor,
            _config.Dock.DockEdge,
            _config.Dock.AutoHideSystemTaskbar);
        SyncWheelHitTargetsToDesktopHost();
    }

    private void OpenNativeSystemTrayEscapeHatch(FrameworkElement? triggerButton, DisplayMonitorInfo? targetMonitor)
    {
        if (triggerButton is null || targetMonitor is null)
            return;

        ToggleNativeSystemTrayOverflow(triggerButton, targetMonitor);
    }

    private void ToggleNativeSystemTrayOverflow(FrameworkElement triggerButton, DisplayMonitorInfo targetMonitor)
    {
        var decision = _trayRecoveryCoordinator.HandleToggleClicked(
            isNativeOverflowVisible: _systemTrayService.IsOverflowWindowVisible(),
            nowUtc: DateTime.UtcNow);

        var anchor = BuildSystemTrayOverflowAnchor(triggerButton, targetMonitor);

        switch (decision.Action)
        {
            case SystemTrayPeekAction.BeginTaskbarPeekAndOverflow:
                CancelPendingTrayRecoveryTimers();
                _activeTrayTriggerButton = triggerButton;
                _ = OpenSystemTrayOverflowWithCleanupAsync(
                    decision.SessionGeneration,
                    anchor,
                    onNeedSilentTaskbarWake: () =>
                        _trayRecoveryCoordinator.CanWakeTaskbarForSession(decision.SessionGeneration) &&
                        _taskbarService.BeginTemporaryTrayPeek());
                break;

            case SystemTrayPeekAction.EndTaskbarPeek:
                CloseNativeOverflowAndRecover(decision.SessionGeneration);
                break;

            case SystemTrayPeekAction.OpenOverflowOnly:
                CancelPendingTrayRecoveryTimers();
                _activeTrayTriggerButton = triggerButton;
                _ = OpenSystemTrayOverflowWithCleanupAsync(
                    decision.SessionGeneration,
                    anchor,
                    onNeedSilentTaskbarWake: null);
                break;

            case SystemTrayPeekAction.CloseOverflowOnly:
                CloseNativeOverflowAndRecover(decision.SessionGeneration);
                break;

            case SystemTrayPeekAction.IgnoreDebounced:
            case SystemTrayPeekAction.None:
            default:
                break;
        }
    }

    private async Task OpenSystemTrayOverflowWithCleanupAsync(
        long sessionGeneration,
        SystemTrayOverflowAnchor? anchor,
        Func<bool>? onNeedSilentTaskbarWake)
    {
        var opened = await _systemTrayService.TryOpenOverflowAsync(
            initialDelayMs: 0,
            anchor: anchor,
            onNeedSilentTaskbarWake: onNeedSilentTaskbarWake,
            isSessionStillActive: () =>
                sessionGeneration == _trayRecoveryCoordinator.CurrentSessionGeneration &&
                _trayRecoveryCoordinator.IsActive).ConfigureAwait(false);

        if (!opened)
        {
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Normal,
                () =>
                {
                    if (sessionGeneration == _trayRecoveryCoordinator.CurrentSessionGeneration)
                        EndSystemTrayPeekSession(closeNativeOverflow: false);
                });
        }
    }

    private void CloseNativeOverflowAndRecover(long sessionGeneration)
    {
        _activeTrayTriggerButton = null;
        SetBottomDocksTrayPeekDodging(false);
        _ = CloseNativeOverflowAndRecoverAsync(sessionGeneration);
    }

    private async Task CloseNativeOverflowAndRecoverAsync(long sessionGeneration)
    {
        await _systemTrayService.TryCloseOverflowAsync().ConfigureAwait(false);
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Normal,
            () => _trayRecoveryCoordinator.TriggerPostCloseRecovery(sessionGeneration));
    }

    private SystemTrayOverflowAnchor? BuildSystemTrayOverflowAnchor(
        FrameworkElement triggerButton,
        DisplayMonitorInfo targetMonitor)
    {
        if (!TryGetElementScreenRect(triggerButton, out var triggerRect))
            return null;

        return new SystemTrayOverflowAnchor(
            TriggerRectPx: triggerRect,
            TargetMonitor: targetMonitor,
            DockEdge: _config.Dock.DockEdge,
            AutoHideSystemTaskbar: _config.Dock.AutoHideSystemTaskbar);
    }

    private static bool TryGetElementScreenRect(FrameworkElement? element, out PhysicalRect rect)
    {
        rect = default;
        if (element is null || !element.IsLoaded || !element.IsVisible ||
            element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            return false;
        }

        try
        {
            var topLeft = element.PointToScreen(new Point(0, 0));
            var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            var left = (int)Math.Round(Math.Min(topLeft.X, bottomRight.X));
            var top = (int)Math.Round(Math.Min(topLeft.Y, bottomRight.Y));
            var right = (int)Math.Round(Math.Max(topLeft.X, bottomRight.X));
            var bottom = (int)Math.Round(Math.Max(topLeft.Y, bottomRight.Y));
            if (right <= left || bottom <= top)
                return false;

            rect = new PhysicalRect(left, top, right, bottom);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void StartTrayPeekMonitor()
    {
        if (_trayPeekMonitorTimer is null)
        {
            _trayPeekMonitorTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            _trayPeekMonitorTimer.Tick += OnTrayPeekMonitorTimerTick;
        }

        if (!_trayPeekMonitorTimer.IsEnabled)
            _trayPeekMonitorTimer.Start();

        // Short-lived WinEventHook for immediate detection of overflow hide/cloak/destroy or
        // foreground focus loss; unhooked immediately in StopTrayPeekMonitor() when closed.
        _systemTrayService.StartOverflowWatch(OnTrayOverflowWinEventSignal);

        if (!_trayPeekGlobalClickSubscribed)
        {
            _desktopHost.GlobalMouseButtonDown += OnTrayPeekGlobalMouseButtonDown;
            _trayPeekGlobalClickSubscribed = true;
        }

        SyncWheelHitTargetsToDesktopHost();
    }

    private void StopTrayPeekMonitor()
    {
        _trayPeekMonitorTimer?.Stop();
        _systemTrayService.StopOverflowWatch();
        _trayEventSignalQueued = false;

        if (_trayPeekGlobalClickSubscribed)
        {
            _desktopHost.GlobalMouseButtonDown -= OnTrayPeekGlobalMouseButtonDown;
            _trayPeekGlobalClickSubscribed = false;
        }

        SyncWheelHitTargetsToDesktopHost();
    }

    private void OnTrayOverflowWinEventSignal()
    {
        if (_trayEventSignalQueued || !_trayRecoveryCoordinator.IsActive)
            return;

        _trayEventSignalQueued = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            _trayEventSignalQueued = false;
            OnTrayPeekMonitorTick();
        });
    }

    private void OnTrayPeekMonitorTick()
    {
        if (!_trayRecoveryCoordinator.IsActive)
        {
            StopTrayPeekMonitor();
            return;
        }

        var includeShellTaskbar = !_taskbarService.IsHiddenByApp;
        PhysicalRect? triggerKeepAliveRect = null;
        if (_activeTrayTriggerButton is not null &&
            TryGetElementScreenRect(_activeTrayTriggerButton, out var activeTriggerRect))
        {
            triggerKeepAliveRect = activeTriggerRect;
        }
        var observation = _systemTrayService.ObservePeekState(includeShellTaskbar, triggerKeepAliveRect);
        if (_trayRecoveryCoordinator.HandleObservation(observation, DateTime.UtcNow))
        {
            SetBottomDocksTrayPeekDodging(false);
            _activeTrayTriggerButton = null;
            CloseLegacyTrayOverflowOnDismiss(observation.IsOverflowVisible);
        }
    }

    private void OnTrayPeekGlobalMouseButtonDown(object? sender, GlobalMouseButtonEventArgs e)
    {
        if (!_trayRecoveryCoordinator.IsActive)
            return;

        var includeShellTaskbar = !_taskbarService.IsHiddenByApp;
        var isInsideTray = _systemTrayService.IsPointInsideTrayOrPopup(e.ScreenX, e.ScreenY, includeShellTaskbar);
        var isOnTrigger = IsPointInsideFrameworkElement(_activeTrayTriggerButton, e.ScreenX, e.ScreenY);
        if (_trayRecoveryCoordinator.HandleExternalClick(DateTime.UtcNow, isInsideTray, isOnTrigger))
        {
            SetBottomDocksTrayPeekDodging(false);
            _activeTrayTriggerButton = null;
            CloseLegacyTrayOverflowOnDismiss(isOverflowVisible: true);
        }
    }

    /// <summary>
    /// Win11 22H2+ 的 XAML 溢出面板在失焦时由 Explorer 自行收起；Win10 的
    /// NotifyIconOverflowWindow 通过隐藏任务栏的 BM_CLICK 打开时不会自动关闭，
    /// 因此会话结束时需要主动触发一次关闭。
    /// </summary>
    private void CloseLegacyTrayOverflowOnDismiss(bool isOverflowVisible)
    {
        if (!UsesNativeTrayOverflowFallback || !isOverflowVisible)
            return;

        _ = _systemTrayService.TryCloseOverflowAsync();
    }

    private void EndSystemTrayPeekSession(bool closeNativeOverflow, bool suppressTaskbarRehide = false)
    {
        if (_trayRecoveryCoordinator is null)
            return;

        if (closeNativeOverflow)
        {
            CancelPendingTrayRecoveryTimers();
            _trayRecoveryCoordinator.EndSession(DateTime.UtcNow, suppressTaskbarRehide: true);
            SetBottomDocksTrayPeekDodging(false);
            _activeTrayTriggerButton = null;

            if (!suppressTaskbarRehide)
                _ = CloseNativeOverflowAndRecoverAsync(_trayRecoveryCoordinator.CurrentSessionGeneration);
            else
                _ = _systemTrayService.TryCloseOverflowAsync();
            return;
        }

        if (suppressTaskbarRehide)
            CancelPendingTrayRecoveryTimers();

        _trayRecoveryCoordinator.EndSession(DateTime.UtcNow, suppressTaskbarRehide);
        SetBottomDocksTrayPeekDodging(false);
        _activeTrayTriggerButton = null;
    }

    private void RehideTaskbarAfterTrayDismiss()
    {
        if (_taskbarService is null || !_taskbarService.IsHiddenByApp)
            return;

        if (_taskbarService.IsTemporaryPeekActive)
            _taskbarService.EndTemporaryTrayPeek();
        else
            _taskbarService.RehideTaskbarIfHidden();
    }

    private void RestoreDocksTopmostAfterTrayDismiss()
    {
        // Prioritize primary monitor Dock (co-located with Shell_TrayWnd), then secondary Docks
        foreach (var dock in _dockWindows)
        {
            if (!dock.IsClosed && dock.TargetMonitor.IsPrimary)
                dock.EnsureVisibleAndTopmostAfterTrayDismiss();
        }

        foreach (var dock in _dockWindows)
        {
            if (!dock.IsClosed && !dock.TargetMonitor.IsPrimary)
                dock.EnsureVisibleAndTopmostAfterTrayDismiss();
        }
    }

    private void ScheduleTrayRecoveryDelayed(int delayMs, Action callback)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(1, delayMs))
        };

        void OnTick(object? s, EventArgs e)
        {
            timer.Tick -= OnTick;
            timer.Stop();
            _trayRecoveryTimers.Remove(timer);
            callback();
        }

        timer.Tick += OnTick;
        _trayRecoveryTimers.Add(timer);
        timer.Start();
    }

    private void CancelPendingTrayRecoveryTimers()
    {
        for (var i = _trayRecoveryTimers.Count - 1; i >= 0; i--)
        {
            try { _trayRecoveryTimers[i].Stop(); } catch { }
        }
        _trayRecoveryTimers.Clear();
    }

    private void SetBottomDocksTrayPeekDodging(bool peekingTaskbar)
    {
        foreach (var dock in _dockWindows)
        {
            if (!dock.IsClosed)
                dock.SetTrayPeekDodging(peekingTaskbar);
        }
    }

    private static bool IsPointInsideFrameworkElement(FrameworkElement? element, int screenX, int screenY)
    {
        if (element is null || !element.IsLoaded || !element.IsVisible ||
            element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            return false;
        }

        try
        {
            var topLeft = element.PointToScreen(new Point(0, 0));
            var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            var minX = Math.Min(topLeft.X, bottomRight.X);
            var maxX = Math.Max(topLeft.X, bottomRight.X);
            var minY = Math.Min(topLeft.Y, bottomRight.Y);
            var maxY = Math.Max(topLeft.Y, bottomRight.Y);
            return screenX >= minX && screenX <= maxX && screenY >= minY && screenY <= maxY;
        }
        catch
        {
            return false;
        }
    }

    private sealed class ControlCenterHostBridge(App app) : IControlCenterHostBridge
    {
        public bool IsDarkTheme => ThemePalette.IsDarkMode(app._config.Appearance.Theme);
        public bool IsFocusModeActive => app._focusModeService.IsFocusModeActive;
        public bool IsDockClockVisible => app._config.Dock.ShowDockClock;
        public bool IsTaskbarVisible => app._taskbarService.IsTaskbarCurrentlyVisible();
        public bool IsSmartAutoHideEnabled => app._config.Dock.AutoHideOnFullscreen;

        public void ToggleFocusMode() => app.ToggleFocusMode();
        public void ToggleDockClockVisibility() => app.ToggleDockClockVisibility();
        public void SetTaskbarVisible(bool visible) => app.SetSystemTaskbarVisibleFromControlCenter(visible);
        public void SetSmartAutoHideEnabled(bool enabled) => app.SetSmartAutoHideEnabledFromControlCenter(enabled);
        public void OpenSettings() => app.ShowSettingsWindow();
        public void RegisterExcludedHwnd(nint hwnd) => app._windowTracker.RegisterExcludedWindow(hwnd);
        public void UnregisterExcludedHwnd(nint hwnd) => app._windowTracker.UnregisterExcludedWindow(hwnd);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_config is null)
                return;

            ScheduleRebuildDockWindows(refreshDisplayCache: true);
            SyncDropShelfState();
        });
    }

    private void ToggleNativeDesktopIcons()
    {
        CancelNativeIconRestoreLoop();
        var nowVisible = _nativeIcons.ToggleIcons();
        _config.HideNativeDesktopIcons = !nowVisible;
        _configService.Save(_config);
        UpdateAllDockQuickToolStates();
        _controlCenterWindow?.SyncLiveState();
        _startPanelWindow?.SyncLiveState();
        if (_settingsWindow is { IsClosed: false, IsLoaded: true })
            _settingsWindow.SyncFromConfig();
    }

    private void CancelNativeIconRestoreLoop()
    {
        var cts = Interlocked.Exchange(ref _nativeIconRestoreCts, null);
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    private void ApplyConfiguredNativeIconVisibility(bool retryIfNotReady)
    {
        CancelNativeIconRestoreLoop();

        if (!_config.HideNativeDesktopIcons)
        {
            _nativeIcons.SetIconsVisible(true);
            UpdateAllDockQuickToolStates();
            return;
        }

        if (NativeIconRestoreCoordinator.TryHideImmediately(_nativeIcons))
        {
            UpdateAllDockQuickToolStates();
            return;
        }

        if (!retryIfNotReady)
            return;

        var cts = new CancellationTokenSource();
        _nativeIconRestoreCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            var hidden = await NativeIconRestoreCoordinator.EnsureHiddenWithRetryAsync(
                _nativeIcons,
                () => _config is not null && _config.HideNativeDesktopIcons,
                NativeIconRestoreCoordinator.DefaultRetryIntervalMs,
                NativeIconRestoreCoordinator.DefaultMaxWaitMs,
                token).ConfigureAwait(false);

            if (hidden && !token.IsCancellationRequested)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, UpdateAllDockQuickToolStates);
            }
        }, token);
    }

    private DockWindow CreateDockWindow(DisplayMonitorInfo monitor)
    {
        var dock = new DockWindow(
            _config,
            _dockManager,
            _windowTracker,
            _nativeIcons,
            _shellService,
            ToggleNativeDesktopIcons,
            ToggleAllBoxesVisibility,
            OpenCreateBoxDialog,
            ShowSettingsWindow,
            ShowSystemTaskbarAndDisableAutoHide,
            ShutdownSafely,
            monitor,
            _desktopHost,
            ToggleControlCenter,
            HideControlCenter,
            IsControlCenterOpenOnDock,
            ToggleSystemTrayFromDock,
            IsSystemTrayPopupOpen,
            RequestMemoryTrim,
            OpenStartMenuFromDock,
            ToggleStartPanel,
            IsStartPanelOpenOnDock,
            HideStartPanel,
            requestMemoryTrim: RequestMemoryTrim);
        dock.DockZoneChanged += OnDockZoneChanged;
        dock.WheelHitStateChanged += OnDockWheelHitStateChanged;
        return dock;
    }

    private void OnDockZoneChanged(object? sender, EventArgs e)
    {
        SyncDockZonesToFullscreenMonitor(refreshNow: false);
        SyncWheelHitTargetsToDesktopHost();
    }

    private void OnDockWheelHitStateChanged(object? sender, EventArgs e)
    {
        SyncWheelHitTargetsToDesktopHost();
    }

    private void SyncWheelHitTargetsToDesktopHost()
    {
        if (_config is null ||
            !_config.ShowDock ||
            !_config.Dock.Enabled ||
            !_config.Dock.EnableWheelDesktopSwitch ||
            _dockWindows.Count == 0)
        {
            _desktopHost.UpdateWheelHitTargets([]);
            _dockWheelSwitchAccumulator.Reset();
            return;
        }

        List<WheelHitTarget>? targets = null;
        foreach (var dock in _dockWindows)
        {
            if (dock.TryGetWheelHitTarget(out var target))
            {
                targets ??= new List<WheelHitTarget>(_dockWindows.Count);
                targets.Add(target);
            }
        }

        _desktopHost.UpdateWheelHitTargets(targets is { Count: > 0 } ? targets.ToArray() : []);
    }

    private List<DockMonitorZone> BuildCurrentDockMonitorZones()
    {
        var zones = new List<DockMonitorZone>(_dockWindows.Count);
        foreach (var dock in _dockWindows)
        {
            if (!dock.IsClosed)
                zones.Add(dock.GetIntellihideDockZone());
        }
        return zones;
    }

    private void SyncDockZonesToFullscreenMonitor(bool refreshNow)
    {
        var enabled = SmartAutoHideCoordinator.ResolveMonitorEnabled(_config);
        _fullscreenMonitor.SetEnabled(enabled);

        var zones = BuildCurrentDockMonitorZones();
        _fullscreenMonitor.UpdateDockZones(zones);
        if (refreshNow && enabled && zones.Count > 0)
            _fullscreenMonitor.RefreshNow();
    }

    private void CloseAndClearAllDockWindows()
    {
        try { _systemTrayPopupWindow?.ClosePermanently(); } catch { }
        _systemTrayPopupWindow = null;
        EndSystemTrayPeekSession(closeNativeOverflow: false);
        _followMouseTimer?.Stop();
        _edgeRevealTimer?.Stop();
        _pendingFollowMonitorDevice = null;
        _lastFollowCursorX = int.MinValue;
        _lastFollowCursorY = int.MinValue;
        _lastEdgeCursorX = int.MinValue;
        _lastEdgeCursorY = int.MinValue;

        foreach (var dock in _dockWindows.ToList())
        {
            try
            {
                dock.DockZoneChanged -= OnDockZoneChanged;
                dock.WheelHitStateChanged -= OnDockWheelHitStateChanged;
                var wasClosed = dock.IsClosed;
                dock.CleanupBeforeClose();
                if (!wasClosed)
                    dock.Close();
            }
            catch
            {
                // Ignore window teardown exceptions
            }
        }

        _dockWindows.Clear();
        _fullscreenMonitor.UpdateDockZones([]);
        SyncWheelHitTargetsToDesktopHost();
        _shellService.PruneDeadWindowEntries();
    }

    /// <summary>
    /// Safely tears down existing Dock instances (detaching all timers, rendering listeners,
    /// and window tracker handles) first, then schedules creation of fresh DockWindow instances
    /// asynchronously via Dispatcher.BeginInvoke so ComboBox.SelectionChanged or DisplaySettingsChanged
    /// never deadlocks inside a synchronous nested layout/redraw stack.
    /// </summary>
    private void ScheduleRebuildDockWindows(bool refreshDisplayCache)
    {
        var generation = ++_dockRebuildGeneration;
        var dockEnabled = _config.ShowDock && _config.Dock.Enabled;
        var mode = DockMultiMonitorModes.Normalize(_config.Dock.MultiMonitorMode);
        _activeDockEnabled = dockEnabled;
        _activeMultiMonitorMode = mode;

        // Always cleanly tear down and unsubscribe all existing Dock windows before creating replacements
        CloseAndClearAllDockWindows();

        if (!dockEnabled)
        {
            _memoryTrimmer.RequestTrim();
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (generation != _dockRebuildGeneration)
                return;

            if (!_config.ShowDock || !_config.Dock.Enabled)
                return;

            if (refreshDisplayCache)
                DisplayMonitorService.RefreshMonitors();

            var allMonitors = DisplayMonitorService.GetCachedMonitors();
            int? cursorX = null;
            int? cursorY = null;
            if (DesktopHostService.TryGetCursorScreenPosition(out var cx, out var cy))
            {
                cursorX = cx;
                cursorY = cy;
            }

            var currentMode = DockMultiMonitorModes.Normalize(_config.Dock.MultiMonitorMode);
            var targetMonitors = DockPositionCalculator.SelectTargetMonitors(allMonitors, currentMode, cursorX, cursorY);

            foreach (var monitor in targetMonitors)
            {
                var dock = CreateDockWindow(monitor);
                _dockWindows.Add(dock);
            }

            SyncDockZonesToFullscreenMonitor(refreshNow: true);

            foreach (var dock in _dockWindows)
            {
                var isFs = _fullscreenMonitor.IsMonitorFullscreen(dock.TargetMonitor.Handle);
                if (isFs && _config.Dock.AutoHideOnFullscreen)
                {
                    // Pre-enter Intellihide soft-hidden state (Opacity=0 + WS_EX_TRANSPARENT) before
                    // the single initial Show() so later Intellihide restores never call Window.Show().
                    dock.SetFullscreenHidden(true);
                }

                dock.Show();
            }

            UpdateDockMonitorTimers();
            SyncWheelHitTargetsToDesktopHost();
            _memoryTrimmer.RequestTrim();
        });
    }

    private void UpdateDockMonitorTimers()
    {
        var mode = DockMultiMonitorModes.Normalize(_config.Dock.MultiMonitorMode);
        var shouldFollowMouse = _config.ShowDock &&
                                _config.Dock.Enabled &&
                                mode == DockMultiMonitorModes.FollowMouse &&
                                _dockWindows.Count > 0;
        if (shouldFollowMouse)
        {
            if (_followMouseTimer is not null && !_followMouseTimer.IsEnabled)
                _followMouseTimer.Start();
        }
        else
        {
            _followMouseTimer?.Stop();
            _pendingFollowMonitorDevice = null;
        }

        var shouldPollEdgeReveal = _config.ShowDock &&
                                   _config.Dock.Enabled &&
                                   _config.Dock.RevealDockOnBottomEdge &&
                                   _dockWindows.Any(d => d.NeedsEdgeRevealPolling);
        if (shouldPollEdgeReveal)
        {
            if (_edgeRevealTimer is not null && !_edgeRevealTimer.IsEnabled)
                _edgeRevealTimer.Start();
        }
        else
        {
            _edgeRevealTimer?.Stop();
        }
    }

    private void SyncFullscreenStateToDocks()
    {
        if (!_config.ShowDock || !_config.Dock.Enabled)
        {
            foreach (var dock in _dockWindows)
                dock.HideDock();
            UpdateDockMonitorTimers();
            return;
        }

        foreach (var dock in _dockWindows)
        {
            if (dock.IsClosed)
                continue;

            var isMonitorFullscreen = _fullscreenMonitor.IsMonitorFullscreen(dock.TargetMonitor.Handle);
            dock.SetFullscreenHidden(isMonitorFullscreen);
        }

        UpdateDockMonitorTimers();
    }

    private void OnFollowMouseTick()
    {
        if (!_config.ShowDock || !_config.Dock.Enabled || _dockWindows.Count == 0)
            return;

        if (DockMultiMonitorModes.Normalize(_config.Dock.MultiMonitorMode) != DockMultiMonitorModes.FollowMouse)
            return;

        var dock = _dockWindows[0];
        if (dock.IsClosed || dock.HasActiveOverlay)
        {
            _pendingFollowMonitorDevice = null;
            return;
        }

        if (!DesktopHostService.TryGetCursorScreenPosition(out var cursorX, out var cursorY))
            return;

        // Skip all coordinate checks when cursor has not moved and no switch dwell is pending
        if (cursorX == _lastFollowCursorX && cursorY == _lastFollowCursorY && _pendingFollowMonitorDevice is null)
            return;

        _lastFollowCursorX = cursorX;
        _lastFollowCursorY = cursorY;

        // Pure in-memory Rect coordinate lookup (ZERO GDI / Screen.AllScreens enumeration)
        var monitors = DisplayMonitorService.GetCachedMonitors();
        var cursorMonitor = DockPositionCalculator.FindMonitorForPoint(monitors, cursorX, cursorY);
        if (cursorMonitor is null)
            return;

        var sameAsCurrent =
            string.Equals(cursorMonitor.DeviceName, dock.TargetMonitor.DeviceName, StringComparison.OrdinalIgnoreCase) &&
            (cursorMonitor.Handle == 0 || cursorMonitor.Handle == dock.TargetMonitor.Handle);

        if (sameAsCurrent)
        {
            _pendingFollowMonitorDevice = null;
            return;
        }

        var nowMs = Environment.TickCount64;
        if (!string.Equals(_pendingFollowMonitorDevice, cursorMonitor.DeviceName, StringComparison.OrdinalIgnoreCase))
        {
            _pendingFollowMonitorDevice = cursorMonitor.DeviceName;
            _pendingFollowSinceMs = nowMs;
            return;
        }

        if (nowMs - _pendingFollowSinceMs < FollowMouseSwitchDwellMs)
            return;

        _pendingFollowMonitorDevice = null;
        dock.SetTargetMonitor(cursorMonitor, smoothTransition: true);
        SyncDockZonesToFullscreenMonitor(refreshNow: true);
        var isFs = _fullscreenMonitor.IsMonitorFullscreen(cursorMonitor.Handle);
        dock.SetFullscreenHidden(isFs);
        UpdateDockMonitorTimers();
    }

    private void OnEdgeRevealTick()
    {
        if (!_config.ShowDock || !_config.Dock.Enabled || !_config.Dock.RevealDockOnBottomEdge)
        {
            _edgeRevealTimer?.Stop();
            return;
        }

        if (!DesktopHostService.TryGetCursorScreenPosition(out var cursorX, out var cursorY))
            return;

        var cursorMoved = cursorX != _lastEdgeCursorX || cursorY != _lastEdgeCursorY;
        _lastEdgeCursorX = cursorX;
        _lastEdgeCursorY = cursorY;

        var nowMs = Environment.TickCount64;
        var anyNeedsPolling = false;

        foreach (var dock in _dockWindows)
        {
            if (dock.IsClosed)
                continue;

            if (dock.NeedsEdgeRevealPolling)
            {
                anyNeedsPolling = true;
                if (!cursorMoved && !dock.HasActiveEdgeRevealCountdown && !dock.IsTemporarilyRevealed)
                    continue;

                dock.UpdateEdgeRevealTick(cursorX, cursorY, nowMs);
            }
        }

        if (!anyNeedsPolling)
            _edgeRevealTimer?.Stop();
    }

    private void RefreshAllDocks()
    {
        foreach (var dock in _dockWindows)
        {
            if (!dock.IsClosed)
                dock.RefreshDock();
        }

        SyncDropShelfState();
    }

    private void EnsureDropShelfInitialized()
    {
        _config.DropShelf ??= new DropShelfSettings();
        _config.DropShelf.PinnedPaths ??= [];

        if (_dropShelfService is null)
        {
            _dropShelfService = new DropShelfService();
            _dropShelfService.PinnedPathsChanged += OnDropShelfPinnedPathsChanged;
        }

        if (_dropShelfWindow is null)
        {
            _dropShelfWindow = new DropShelfWindow(_dropShelfService, _shellService, _config.DropShelf);
            _dropShelfWindow.VisualStateChanged += OnDropShelfVisualStateChanged;
            _dropShelfWindow.VerticalAnchorCommitted += OnDropShelfVerticalAnchorCommitted;
        }
        else
        {
            _dropShelfWindow.UpdateSettings(_config.DropShelf);
        }

        if (_dropShelfTriggerWindow is null)
        {
            _dropShelfTriggerWindow = new DropShelfTriggerWindow(
                onDragEntered: () => _dropShelfWindow?.ExpandFromTrigger(),
                onDropped: data => _dropShelfWindow?.AcceptDroppedData(data),
                onDragEnded: () =>
                {
                    _dropShelfWindow?.NotifyTriggerDragLeft();
                    SyncDropShelfTriggerVisibility();
                });
        }

        _dropShelfService.RestorePinnedItems(_config.DropShelf.PinnedPaths);
    }

    private void OnDropShelfPinnedPathsChanged(object? sender, IReadOnlyList<string> pinnedPaths)
    {
        if (_config is null || _configService is null)
            return;

        _config.DropShelf ??= new DropShelfSettings();
        _config.DropShelf.PinnedPaths = [.. pinnedPaths];
        _configService.Save(_config);
    }

    private void OnDropShelfVisualStateChanged(object? sender, DropShelfVisualState state)
    {
        SyncDropShelfTriggerVisibility();
    }

    private void OnDropShelfVerticalAnchorCommitted(object? sender, double anchor)
    {
        if (_config is null || _configService is null)
            return;

        _config.DropShelf ??= new DropShelfSettings();
        _config.DropShelf.VerticalAnchor = DropShelfLayoutCalculator.ClampAnchorRatio(anchor);
        _configService.Save(_config);
        SyncDropShelfState();
    }

    private void SyncDropShelfTriggerVisibility()
    {
        if (_config is null || _dropShelfTriggerWindow is null || _dropShelfWindow is null)
            return;

        if (_config.DropShelf.IsEnabled && _dropShelfTriggerWindow.IsDragActive)
            return;

        var showTrigger = _config.DropShelf.IsEnabled &&
                          _dropShelfWindow.VisualState == DropShelfVisualState.Hidden;
        _dropShelfTriggerWindow.SetTriggerActive(showTrigger);
    }

    private void SyncDropShelfState()
    {
        if (_config is null || _dropShelfWindow is null || _dropShelfTriggerWindow is null)
            return;

        _config.DropShelf ??= new DropShelfSettings();
        var monitor = DisplayMonitorService.GetPrimaryMonitor();
        var edge = DropShelfService.ResolveShelfEdge(_config.DropShelf.PreferredEdge, _config.Dock.DockEdge);
        var verticalAnchor = DropShelfLayoutCalculator.ClampAnchorRatio(_config.DropShelf.VerticalAnchor);

        _dropShelfTriggerWindow.UpdatePlacement(monitor, edge, verticalAnchor);

        _dropShelfWindow.ApplyTheme(_config.Appearance.Theme);
        _dropShelfWindow.UpdatePlacement(monitor, edge, verticalAnchor);
        _dropShelfWindow.RefreshStateFromSettings();

        SyncDropShelfTriggerVisibility();
    }

    private void UpdateAllDockQuickToolStates()
    {
        foreach (var dock in _dockWindows)
        {
            if (!dock.IsClosed)
                dock.UpdateQuickToolStates();
        }
    }

    private void RepositionAllDocks()
    {
        foreach (var dock in _dockWindows)
        {
            if (!dock.IsClosed)
                dock.RepositionDock();
        }
    }

    private void ToggleDockVisibility()
    {
        _config.ShowDock = !_config.ShowDock;
        _config.Dock.Enabled = _config.ShowDock;
        _configService.Save(_config);
        ApplyAllSettingsLive();
        if (_settingsWindow is { IsClosed: false, IsLoaded: true })
            _settingsWindow.SyncFromConfig();
    }

    private void ShowDockBar()
    {
        if (_config.ShowDock)
            return;

        _config.ShowDock = true;
        _config.Dock.Enabled = true;
        _configService.Save(_config);
        ApplyAllSettingsLive();
        if (_settingsWindow is { IsClosed: false, IsLoaded: true })
            _settingsWindow.SyncFromConfig();
    }

    private void ShowSystemTaskbarAndDisableAutoHide()
    {
        CancelStartMenuTaskbarGuard();
        EndSystemTrayPeekSession(closeNativeOverflow: false, suppressTaskbarRehide: true);
        _config.Dock.AutoHideSystemTaskbar = false;
        _configService.Save(_config);
        _taskbarService.RestoreTaskbar();

        if (_config.ShowDock)
        {
            DisplayMonitorService.RefreshMonitors();
            RepositionAllDocks();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (_config.ShowDock)
                {
                    DisplayMonitorService.RefreshMonitors();
                    RepositionAllDocks();
                }
            });
        }

        if (_settingsWindow is { IsClosed: false, IsLoaded: true })
            _settingsWindow.SyncFromConfig();
        _controlCenterWindow?.SyncLiveState();
        _startPanelWindow?.SyncLiveState();
    }

    private void OpenCreateBoxDialog()
    {
        var dlg = new CreateBoxDialog(RequestMemoryTrim);
        if (dlg.ShowDialog() == true)
        {
            if (!_config.Behavior.BoxesVisible)
                ToggleAllBoxesVisibility();

            _boxManager.CreateBox(dlg.BoxTitle, dlg.SelectedMode, dlg.SelectedFolderPath);
        }
    }

    public void ShowSettingsWindow()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(ShowSettingsWindow);
            return;
        }

        try
        {
            if (_settingsWindow is { IsClosed: false } existing && existing.IsLoaded)
            {
                existing.SyncFromConfig();
                if (existing.WindowState == WindowState.Minimized)
                    existing.WindowState = WindowState.Normal;
                if (!existing.IsVisible)
                    existing.Show();

                EnsureWindowInWorkArea(existing);
                ScheduleSettingsWindowActivation(existing);
                return;
            }

            // Discard any stale/closed instance before creating a fresh window
            _settingsWindow = null;

            var window = new SettingsWindow(
                _config,
                _configService,
                ApplyAllSettingsLive,
                ApplyGlobalBoxOpacityLive,
                ApplyDockScaleLive,
                ApplyDockMagnificationScaleLive,
                ApplyDockOffsetLive,
                ReplaceConfigAndReload,
                OpenCategorizationGuideFromSettings,
                EmergencyRestoreSystemState,
                ShutdownSafely,
                RequestMemoryTrim);

            // Never bind Owner to HWND_BOTTOM DesktopBoxWindow or WS_EX_NOACTIVATE DockWindow
            window.Owner = null;
            window.ShowInTaskbar = true;
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.WindowState = WindowState.Normal;
            EnsureWindowInWorkArea(window);

            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_settingsWindow, window))
                    _settingsWindow = null;
                _shellService.PruneDeadWindowEntries();
                _memoryTrimmer.RequestTrim();
            };

            _settingsWindow = window;
            window.Show();
            EnsureWindowInWorkArea(window);
            ScheduleSettingsWindowActivation(window);
        }
        catch (Exception ex)
        {
            _settingsWindow = null;
            var logPath = LogError("ShowSettingsWindow", ex);
            var details = string.IsNullOrEmpty(logPath)
                ? ex.Message
                : $"{ex.Message}\n\n错误日志：{logPath}";
            MessageBox.Show(
                $"无法打开偏好设置窗口：{details}",
                "DeskGrid",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void ScheduleSettingsWindowActivation(SettingsWindow window)
    {
        // Delay foreground activation to ApplicationIdle so closing ContextMenus or
        // WS_EX_NOACTIVATE Dock clicks cannot steal focus back from SettingsWindow.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (window.IsClosed || !window.IsLoaded)
                return;

            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;

            EnsureWindowInWorkArea(window);

            window.Topmost = true;
            window.Topmost = false;
            DesktopHostService.BringWindowToForeground(window);
            window.Activate();
            window.Focus();
        });
    }

    private static void EnsureWindowInWorkArea(Window window)
    {
        var workArea = SystemParameters.WorkArea;
        if (!double.IsFinite(workArea.Width) || workArea.Width <= 0 ||
            !double.IsFinite(workArea.Height) || workArea.Height <= 0)
        {
            return;
        }

        var width = window.ActualWidth > 0
            ? window.ActualWidth
            : (double.IsFinite(window.Width) && window.Width > 0 ? window.Width : 660.0);
        var height = window.ActualHeight > 0
            ? window.ActualHeight
            : (double.IsFinite(window.Height) && window.Height > 0 ? window.Height : 580.0);

        var maxLeft = Math.Max(workArea.Left, workArea.Right - width);
        var maxTop = Math.Max(workArea.Top, workArea.Bottom - height);

        var isLeftOutOfRange = !double.IsFinite(window.Left) ||
                               window.Left < workArea.Left ||
                               window.Left > maxLeft;
        var isTopOutOfRange = !double.IsFinite(window.Top) ||
                              window.Top < workArea.Top ||
                              window.Top > maxTop;

        if (isLeftOutOfRange)
        {
            var centeredLeft = workArea.Left + (workArea.Width - width) / 2.0;
            window.Left = Math.Round(Math.Clamp(centeredLeft, workArea.Left, maxLeft));
        }

        if (isTopOutOfRange)
        {
            var centeredTop = workArea.Top + (workArea.Height - height) / 2.0;
            window.Top = Math.Round(Math.Clamp(centeredTop, workArea.Top, maxTop));
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        var severity = _dispatcherExceptionClassifier.Evaluate(args.Exception, Environment.TickCount64);
        if (severity == DispatcherExceptionSeverity.RecoverableUi)
        {
            LogError("DispatcherUnhandledException[RecoverableUi]", args.Exception);
            args.Handled = true;

            if (Interlocked.CompareExchange(ref _showingRecoverableUiErrorDialog, 1, 0) == 0)
            {
                try
                {
                    MessageBox.Show(
                        $"操作未能完成：{args.Exception.Message}",
                        "DeskGrid",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                finally
                {
                    Volatile.Write(ref _showingRecoverableUiErrorDialog, 0);
                }
            }

            return;
        }

        try { DwmPeekService.EnsurePeekEnded(); } catch { }
        try { StopBackgroundServicesBeforeExit(requestTaskbarExitRestore: false); } catch { }
        // Explorer restore calls have no timeout; run them off the UI thread.
        _ = Task.Run(RestoreSystemStateCore);
        LogError("DispatcherUnhandledException[FatalOrUnknown]", args.Exception);
        MessageBox.Show(
            $"DeskGrid 遇到意外错误并已保护系统状态：{args.Exception.Message}",
            "DeskGrid",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        args.Handled = true;
    }

    private string? LogError(string context, Exception ex)
    {
        var message = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{context}] {ex}{Environment.NewLine}";
        Trace.WriteLine(message);
        try
        {
            var dir = _configService?.ConfigDirectory;
            if (string.IsNullOrWhiteSpace(dir))
                return null;

            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "deskgrid-error.log");
            File.AppendAllText(logPath, message);
            return logPath;
        }
        catch
        {
            return null;
        }
    }

    private void ApplyGlobalBoxOpacityLive(double opacity)
    {
        var clamped = Math.Clamp(opacity, 0.15, 0.90);
        foreach (var box in _config.Boxes)
            box.Opacity = clamped;

        foreach (var win in _boxWindows.Values)
            win.ApplyOpacity(clamped);
    }

    private void ApplyDockScaleLive(double scale)
    {
        var clamped = DockLayoutMetrics.ClampScale(scale);
        _config.Dock.DockScale = clamped;
        foreach (var dock in _dockWindows)
        {
            if (!dock.IsClosed)
                dock.ApplyDockScale(clamped);
        }
    }

    private void ApplyDockMagnificationScaleLive(double scale)
    {
        var clamped = Math.Clamp(scale, 1.05, 2.0);
        _config.Dock.MagnificationScale = clamped;
        foreach (var dock in _dockWindows)
        {
            if (!dock.IsClosed)
                dock.ApplyMagnificationScale(clamped);
        }
    }

    private void ApplyDockOffsetLive(int offsetX, int offsetY)
    {
        var clampedX = Math.Clamp(offsetX, DockConfig.MinDockOffset, DockConfig.MaxDockOffset);
        var clampedY = Math.Clamp(offsetY, DockConfig.MinDockOffset, DockConfig.MaxDockOffset);
        _config.Dock.DockOffsetX = clampedX;
        _config.Dock.DockOffsetY = clampedY;
        foreach (var dock in _dockWindows)
        {
            if (!dock.IsClosed)
                dock.ApplyDockOffset(clampedX, clampedY);
        }
    }

    private void ApplyAllSettingsLive()
    {
        ThemePalette.ApplyToApplication(this, _config.Appearance.Theme);
        if (_settingsWindow is { IsClosed: false })
            _settingsWindow.ApplyThemeVisuals();

        if (_config.StartMenu is { UseCustomStartPanel: false })
            HideStartPanel();

        foreach (var win in _boxWindows.Values)
            win.ApplyVisualSettings();

        var currentlyHidden = !_nativeIcons.AreIconsVisible();
        if (_config.HideNativeDesktopIcons != currentlyHidden)
            ApplyConfiguredNativeIconVisibility(retryIfNotReady: false);

        var desiredEnabled = _config.ShowDock && _config.Dock.Enabled;
        var desiredMode = DockMultiMonitorModes.Normalize(_config.Dock.MultiMonitorMode);
        var needsDockRebuild =
            desiredEnabled != _activeDockEnabled ||
            !string.Equals(desiredMode, _activeMultiMonitorMode, StringComparison.OrdinalIgnoreCase) ||
            (desiredEnabled && _dockWindows.Count == 0);

        if (needsDockRebuild)
        {
            ScheduleRebuildDockWindows(refreshDisplayCache: true);
            SyncDropShelfState();
        }
        else if (desiredEnabled)
        {
            foreach (var dock in _dockWindows)
            {
                if (!dock.IsClosed)
                {
                    dock.ApplySettings();
                    dock.ScheduleReposition();
                }
            }
            SyncDockZonesToFullscreenMonitor(refreshNow: true);
            SyncFullscreenStateToDocks();
        }
        else
        {
            SyncDockZonesToFullscreenMonitor(refreshNow: false);
        }

        ApplySystemSettings();
        SyncDesktopWatcherState();
        SyncWheelHitTargetsToDesktopHost();
        _controlCenterWindow?.SyncLiveState();
        _startPanelWindow?.SyncLiveState();
        _systemTrayPopupWindow?.SyncThemeLive();
    }

    private void ApplySystemSettings()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
                _startupService.SetEnabled(_config.Behavior.LaunchAtStartup, exePath);
        }
        catch
        {
            // Ignore registry failure
        }

        var wantTaskbarHidden = _config.ShowDock && _config.Dock.AutoHideSystemTaskbar;
        if (!wantTaskbarHidden)
        {
            CancelStartMenuTaskbarGuard();
            CancelPendingTrayRecoveryTimers();
            _trayRecoveryCoordinator?.CancelPendingRecovery();
            if (_trayPeekStateMachine.IsPeekingTaskbar)
                EndSystemTrayPeekSession(closeNativeOverflow: false, suppressTaskbarRehide: true);
        }

        var taskbarChanged = wantTaskbarHidden != _taskbarService.IsHiddenByApp;
        _taskbarService.SetTaskbarHidden(wantTaskbarHidden);

        if (taskbarChanged && _config.ShowDock)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (_config.ShowDock)
                {
                    DisplayMonitorService.RefreshMonitors();
                    RepositionAllDocks();
                    SyncDropShelfState();
                }
            });
        }

        SyncDropShelfState();
    }

    private void ReplaceConfigAndReload(AppConfig newConfig)
    {
        foreach (var win in _boxWindows.Values.ToList())
            win.Close();
        _boxWindows.Clear();

        CloseAndClearAllDockWindows();

        DetachManagers();
        _boxManager.Dispose();

        _config = newConfig;
        ThemePalette.ApplyToApplication(this, _config.Appearance.Theme);

        _boxManager = new BoxManager(_config, _configService);
        _dockManager = new DockManager(_config, _configService);
        _startMenuManager = new StartMenuManager(_config, _configService);
        AttachManagers();

        foreach (var box in _config.Boxes)
            SpawnBoxWindow(box);

        ScheduleRebuildDockWindows(refreshDisplayCache: true);
        EnsureDropShelfInitialized();
        SyncDropShelfState();
        ApplyConfiguredNativeIconVisibility(retryIfNotReady: false);
        ApplySystemSettings();
        SyncDesktopWatcherState();
        SyncWheelHitTargetsToDesktopHost();
        _memoryTrimmer.RequestTrim();
    }

    private void EmergencyRestoreSystemState()
    {
        CancelStartMenuTaskbarGuard();
        EndSystemTrayPeekSession(closeNativeOverflow: false, suppressTaskbarRehide: true);
        CancelNativeIconRestoreLoop();
        _focusModeService.Reset();
        _taskbarService.RestoreTaskbar();
        _nativeIcons.SetIconsVisible(true);
        _config.HideNativeDesktopIcons = false;
        _configService.Save(_config);
        UpdateAllDockQuickToolStates();
        _controlCenterWindow?.SyncLiveState();
        _startPanelWindow?.SyncLiveState();
        if (_settingsWindow is { IsClosed: false, IsLoaded: true })
            _settingsWindow.SyncFromConfig();
        RepositionAllDocks();
    }

    /// <summary>
    /// Fast, UI-thread-safe teardown of timers/hooks/guards. Deliberately performs NO
    /// cross-process Explorer calls and takes no locks shared with background timer callbacks,
    /// so it can never stall on a busy or hung shell.
    /// </summary>
    private void StopBackgroundServicesBeforeExit(bool requestTaskbarExitRestore)
    {
        try { DwmPeekService.EnsurePeekEnded(); } catch { }
        try { CancelStartMenuTaskbarGuard(); } catch { }
        try { StopStartMenuTaskbarWatch(); } catch { }
        try { _trayRecoveryCoordinator?.CancelPendingRecovery(); } catch { }
        try { CancelPendingTrayRecoveryTimers(); } catch { }
        try { StopTrayPeekMonitor(); } catch { }
        try { CancelNativeIconRestoreLoop(); } catch { }
        if (requestTaskbarExitRestore)
        {
            try { _taskbarService?.RequestExitRestore(); } catch { }
        }
    }

    /// <summary>
    /// Blocking Explorer/Win32 restore (native taskbar + desktop icons). Must ONLY run on a
    /// background thread: SHAppBarMessage / ShowWindow / SetWindowPos are synchronous calls
    /// into Explorer with no timeout and previously could freeze the UI thread during exit.
    /// </summary>
    private void RestoreSystemStateCore()
    {
        // Safety red line: always restore native taskbar, desktop icons, and end any active Aero Peek on exit,
        // WITHOUT overwriting _config.HideNativeDesktopIcons so user preference persists next launch.
        try { DwmPeekService.EnsurePeekEnded(); } catch { }
        try { _dropShelfService?.CleanupTempDirectory(); } catch { }
        try { _taskbarService?.RestoreIfHidden(); } catch { }
        try { _nativeIcons?.SetIconsVisible(true); } catch { }
    }

    private Task EnsureExitRestoreStarted() =>
        _exitRestoreTask ??= Task.Run(RestoreSystemStateCore);

    private void ShutdownSafely()
    {
        if (Interlocked.Exchange(ref _shutdownRequested, 1) != 0)
            return;

        StopBackgroundServicesBeforeExit(requestTaskbarExitRestore: true);
        // Restore the taskbar on a background thread while WPF closes the windows; the UI
        // thread never waits on Explorer here, so the exit can no longer freeze on screen.
        _ = EnsureExitRestoreStarted();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            StopBackgroundServicesBeforeExit(requestTaskbarExitRestore: true);

            try { _dropShelfTriggerWindow?.Close(); } catch { }
            _dropShelfTriggerWindow = null;
            if (_dropShelfWindow is not null)
            {
                try { _dropShelfWindow.VerticalAnchorCommitted -= OnDropShelfVerticalAnchorCommitted; } catch { }
            }
            try { _dropShelfWindow?.Close(); } catch { }
            _dropShelfWindow = null;
            if (_dropShelfService is not null)
            {
                try { _dropShelfService.PinnedPathsChanged -= OnDropShelfPinnedPathsChanged; } catch { }
                try { _dropShelfService.CleanupTempDirectory(); } catch { }
            }

            if (_displaySettingsSubscribed)
            {
                try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
                _displaySettingsSubscribed = false;
            }

            if (_followMouseTimer is not null)
            {
                try { _followMouseTimer.Stop(); } catch { }
                try { _followMouseTimer.Tick -= OnFollowMouseTimerTick; } catch { }
                _followMouseTimer = null;
            }

            if (_edgeRevealTimer is not null)
            {
                try { _edgeRevealTimer.Stop(); } catch { }
                try { _edgeRevealTimer.Tick -= OnEdgeRevealTimerTick; } catch { }
                _edgeRevealTimer = null;
            }

            if (_trayPeekMonitorTimer is not null)
            {
                try { _trayPeekMonitorTimer.Stop(); } catch { }
                try { _trayPeekMonitorTimer.Tick -= OnTrayPeekMonitorTimerTick; } catch { }
                _trayPeekMonitorTimer = null;
            }

            if (_startMenuWatchTimer is not null)
            {
                try { _startMenuWatchTimer.Stop(); } catch { }
                try { _startMenuWatchTimer.Tick -= OnStartMenuWatchTimerTick; } catch { }
                _startMenuWatchTimer = null;
            }

            if (_idleMemoryTrimTimer is not null)
            {
                try { _idleMemoryTrimTimer.Stop(); } catch { }
                try { _idleMemoryTrimTimer.Tick -= OnIdleMemoryTrimTimerTick; } catch { }
                _idleMemoryTrimTimer = null;
            }

            try { DetachManagers(); } catch { }
            try { _desktopWatcher.DesktopItemDetected -= OnDesktopItemDetected; } catch { }
            try { _windowTracker.WindowsChanged -= OnWindowTrackerWindowsChanged; } catch { }
            try { _fullscreenMonitor.FullscreenMonitorsChanged -= OnFullscreenMonitorsChanged; } catch { }
            try { _desktopHost.EmptyDesktopDoubleClicked -= OnEmptyDesktopDoubleClicked; } catch { }
            try { _desktopHost.GlobalMouseWheel -= OnGlobalMouseWheel; } catch { }

            try { CloseAndClearAllDockWindows(); } catch { }
            foreach (var boxWin in _boxWindows.Values.ToList())
            {
                try { boxWin.Close(); } catch { }
            }
            _boxWindows.Clear();

            try { _controlCenterWindow?.ClosePermanently(); } catch { }
            _controlCenterWindow = null;
            try { _startPanelWindow?.ClosePermanently(); } catch { }
            _startPanelWindow = null;
            try { _systemTrayPopupWindow?.ClosePermanently(); } catch { }
            _systemTrayPopupWindow = null;
            try { _activeToast?.Close(); } catch { }
            _activeToast = null;

            TryDispose(_desktopWatcher);
            TryDispose(_trayController);
            TryDispose(_startMenuForegroundWatcher);
            TryDispose(_customSystemTrayService);
            TryDispose(_systemTrayService);
            TryDispose(_desktopHost);
            TryDispose(_fullscreenMonitor);
            TryDispose(_windowTracker);
            TryDispose(_shellService);
            TryDispose(_boxManager);
            TryDispose(_memoryTrimmer);
            TryDispose(_singleInstanceMutex);
            // _taskbarService is intentionally not disposed on the UI thread (its Dispose/restore
            // calls into Explorer); the background exit restore already handled it.
        }
        catch
        {
            // Never let teardown exceptions abort application exit
        }
        finally
        {
            // Wait (bounded) for the background taskbar restore after windows are already closed;
            // if Explorer is hung, exit anyway and leave taskbar_hidden.flag for next-start recovery.
            try { EnsureExitRestoreStarted().Wait(1200); } catch { }
            try { base.OnExit(e); } catch { }
        }
    }

    private static void TryDispose(IDisposable? disposable)
    {
        if (disposable is null)
            return;
        try { disposable.Dispose(); } catch { }
    }
}
