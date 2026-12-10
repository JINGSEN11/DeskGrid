using System.ComponentModel;
using System.Runtime.CompilerServices;
using DeskGrid.Core.Services;
using DeskGrid.Win32.Services;

namespace DeskGrid.App.ViewModels;

public interface IControlCenterHostBridge
{
    bool IsDarkTheme { get; }
    bool IsFocusModeActive { get; }
    bool IsDockClockVisible { get; }
    bool IsTaskbarVisible { get; }
    void ToggleFocusMode();
    void ToggleDockClockVisibility();
    void SetTaskbarVisible(bool visible);
    void OpenSettings();
    void RegisterExcludedHwnd(nint hwnd);
    void UnregisterExcludedHwnd(nint hwnd);
}

/// <summary>
/// MVVM state & hardware coordinator for ControlCenterWindow.
/// Safely wraps CoreAudio, WMI/DDC-CI brightness, battery queries, and DeskGrid host toggles.
/// </summary>
public sealed class ControlCenterViewModel : INotifyPropertyChanged
{
    private readonly IControlCenterHostBridge _bridge;
    private readonly SystemAudioService _audioService;
    private readonly SystemBrightnessService _brightnessService;
    private readonly SystemBluetoothService _bluetoothService;

    private readonly object _brightnessWriteLock = new();
    private int? _pendingBrightnessTarget;
    private bool _brightnessWriterRunning;
    private int _brightnessQueryGeneration;
    private int _bluetoothQueryGeneration;
    private bool _isBluetoothToggleInFlight;

    private nint _currentMonitorHandle;
    private string? _currentMonitorDeviceName;
    private bool _allowUnmatchedWmiFallback = true;
    private BrightnessBackendKind _brightnessBackend = BrightnessBackendKind.None;
    private string? _brightnessWmiInstanceName;

    private bool _hasBattery;
    private int _batteryPercent;
    private bool _isBatteryCharging;
    private bool _isFocusModeActive;
    private bool _isDockClockVisible;
    private bool _isTaskbarVisible;

    private bool _isAudioAvailable = true;
    private int _volumePercent;
    private bool _isMuted;

    private bool _isBrightnessSupported;
    private int _brightnessPercent = 70;

    private bool _isBluetoothAvailable;
    private bool _isBluetoothOn;
    private bool _canToggleBluetooth;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ControlCenterViewModel(
        IControlCenterHostBridge bridge,
        SystemAudioService audioService,
        SystemBrightnessService brightnessService,
        SystemBluetoothService bluetoothService)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _audioService = audioService ?? throw new ArgumentNullException(nameof(audioService));
        _brightnessService = brightnessService ?? throw new ArgumentNullException(nameof(brightnessService));
        _bluetoothService = bluetoothService ?? throw new ArgumentNullException(nameof(bluetoothService));
    }

    public bool HasBattery
    {
        get => _hasBattery;
        private set => SetField(ref _hasBattery, value);
    }

    public int BatteryPercent
    {
        get => _batteryPercent;
        private set
        {
            if (SetField(ref _batteryPercent, value))
            {
                OnPropertyChanged(nameof(BatteryText));
                OnPropertyChanged(nameof(BatteryGlyph));
            }
        }
    }

    public bool IsBatteryCharging
    {
        get => _isBatteryCharging;
        private set
        {
            if (SetField(ref _isBatteryCharging, value))
                OnPropertyChanged(nameof(BatteryGlyph));
        }
    }

    public string BatteryText => $"{BatteryPercent}%";

    public string BatteryGlyph
    {
        get
        {
            if (IsBatteryCharging)
                return "\uE83E"; // BatteryCharging

            return BatteryPercent switch
            {
                >= 90 => "\uE83F", // Battery10
                >= 70 => "\uE85A", // Battery8
                >= 45 => "\uE857", // Battery5
                >= 20 => "\uE855", // Battery3
                _ => "\uE851"      // Battery1
            };
        }
    }

    public bool IsFocusModeActive
    {
        get => _isFocusModeActive;
        private set
        {
            if (SetField(ref _isFocusModeActive, value))
                OnPropertyChanged(nameof(FocusModeSubtitle));
        }
    }

    public string FocusModeSubtitle => IsFocusModeActive ? "已开启" : "一键净面";

    public bool IsDockClockVisible
    {
        get => _isDockClockVisible;
        private set
        {
            if (SetField(ref _isDockClockVisible, value))
                OnPropertyChanged(nameof(DockClockStatusSubtitle));
        }
    }

    public string DockClockStatusSubtitle => IsDockClockVisible ? "显示中" : "已隐藏";

    public bool IsTaskbarVisible
    {
        get => _isTaskbarVisible;
        private set
        {
            if (SetField(ref _isTaskbarVisible, value))
                OnPropertyChanged(nameof(TaskbarStatusText));
        }
    }

    public string TaskbarStatusText => IsTaskbarVisible ? "主副屏已显示" : "主副屏已隐藏";

    public bool IsAudioAvailable
    {
        get => _isAudioAvailable;
        private set => SetField(ref _isAudioAvailable, value);
    }

    public int VolumePercent
    {
        get => _volumePercent;
        private set
        {
            if (SetField(ref _volumePercent, value))
            {
                OnPropertyChanged(nameof(VolumeText));
                OnPropertyChanged(nameof(VolumeGlyph));
            }
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        private set
        {
            if (SetField(ref _isMuted, value))
            {
                OnPropertyChanged(nameof(VolumeText));
                OnPropertyChanged(nameof(VolumeGlyph));
            }
        }
    }

    public string VolumeText => !IsAudioAvailable ? "无设备" : (IsMuted ? "静音" : $"{VolumePercent}%");

    public string VolumeGlyph
    {
        get
        {
            if (!IsAudioAvailable || IsMuted || VolumePercent <= 0)
                return "\uE74F"; // Mute
            if (VolumePercent < 34)
                return "\uE993"; // Volume1
            if (VolumePercent < 68)
                return "\uE994"; // Volume2
            return "\uE995";     // Volume3
        }
    }

    public bool IsBrightnessSupported
    {
        get => _isBrightnessSupported;
        private set => SetField(ref _isBrightnessSupported, value);
    }

    public int BrightnessPercent
    {
        get => _brightnessPercent;
        private set
        {
            if (SetField(ref _brightnessPercent, value))
                OnPropertyChanged(nameof(BrightnessText));
        }
    }

    public string BrightnessText => $"{BrightnessPercent}%";

    public bool IsBluetoothAvailable
    {
        get => _isBluetoothAvailable;
        private set
        {
            if (SetField(ref _isBluetoothAvailable, value))
                OnPropertyChanged(nameof(BluetoothSubtitle));
        }
    }

    public bool IsBluetoothOn
    {
        get => _isBluetoothOn;
        private set
        {
            if (SetField(ref _isBluetoothOn, value))
                OnPropertyChanged(nameof(BluetoothSubtitle));
        }
    }

    public bool CanToggleBluetooth
    {
        get => _canToggleBluetooth;
        private set => SetField(ref _canToggleBluetooth, value);
    }

    public string BluetoothSubtitle => !IsBluetoothAvailable
        ? "不可用"
        : (IsBluetoothOn ? "已开启" : "已关闭");

    public void RefreshInstantStates()
    {
        IsFocusModeActive = _bridge.IsFocusModeActive;
        IsDockClockVisible = _bridge.IsDockClockVisible;
        IsTaskbarVisible = _bridge.IsTaskbarVisible;

        var battery = SystemBatteryService.QueryBatteryStatus();
        HasBattery = battery.HasBattery;
        BatteryPercent = battery.Percent;
        IsBatteryCharging = battery.IsCharging;

        var audio = _audioService.QueryMasterAudio();
        IsAudioAvailable = audio.IsAvailable;
        VolumePercent = audio.VolumePercent;
        IsMuted = audio.IsMuted;
    }

    public async Task RefreshBrightnessAsync(DisplayMonitorInfo monitor, bool allowUnmatchedWmiFallback)
    {
        var generation = Interlocked.Increment(ref _brightnessQueryGeneration);
        _currentMonitorHandle = monitor.Handle;
        _currentMonitorDeviceName = monitor.DeviceName;
        _allowUnmatchedWmiFallback = allowUnmatchedWmiFallback;

        SystemBrightnessStatus status;
        try
        {
            status = await Task.Run(() =>
                _brightnessService.QueryBrightness(monitor.Handle, monitor.DeviceName, allowUnmatchedWmiFallback));
        }
        catch
        {
            status = new SystemBrightnessStatus(false, 0, BrightnessBackendKind.None);
        }

        if (generation != Volatile.Read(ref _brightnessQueryGeneration))
            return;

        _brightnessBackend = status.Backend;
        _brightnessWmiInstanceName = status.WmiInstanceName;
        IsBrightnessSupported = status.IsSupported;
        if (status.IsSupported)
            BrightnessPercent = status.Percent;
    }

    public void ToggleFocusMode()
    {
        _bridge.ToggleFocusMode();
        SyncHostFlags();
    }

    public void ToggleDockClock()
    {
        _bridge.ToggleDockClockVisibility();
        SyncHostFlags();
    }

    public void SetTaskbarVisible(bool visible)
    {
        _bridge.SetTaskbarVisible(visible);
        SyncHostFlags();
    }

    public void ToggleTaskbar()
    {
        SetTaskbarVisible(!IsTaskbarVisible);
    }

    public async Task RefreshBluetoothAsync()
    {
        var generation = Interlocked.Increment(ref _bluetoothQueryGeneration);
        SystemBluetoothStatus status;
        try
        {
            status = await Task.Run(_bluetoothService.QueryBluetoothStatus);
        }
        catch
        {
            status = new SystemBluetoothStatus(false, false, false);
        }

        if (generation != Volatile.Read(ref _bluetoothQueryGeneration))
            return;

        ApplyBluetoothStatus(status);
    }

    public async Task<bool> TryToggleBluetoothAsync()
    {
        if (!IsBluetoothAvailable || !CanToggleBluetooth)
            return false;

        if (_isBluetoothToggleInFlight)
            return true;

        _isBluetoothToggleInFlight = true;
        var targetOn = !IsBluetoothOn;
        var generation = Interlocked.Increment(ref _bluetoothQueryGeneration);
        try
        {
            var updated = await Task.Run(() => _bluetoothService.SetBluetoothEnabled(targetOn));
            if (generation == Volatile.Read(ref _bluetoothQueryGeneration))
                ApplyBluetoothStatus(updated);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            _isBluetoothToggleInFlight = false;
        }
    }

    private void ApplyBluetoothStatus(SystemBluetoothStatus status)
    {
        IsBluetoothAvailable = status.IsAvailable;
        IsBluetoothOn = status.IsAvailable && status.IsOn;
        CanToggleBluetooth = status.IsAvailable && status.CanToggle;
    }

    public void OpenSettings() => _bridge.OpenSettings();

    public void OpenNetworkFlyout() => SystemShellActionService.OpenAvailableNetworks();

    public void OpenBluetoothSettings() => SystemShellActionService.OpenBluetoothSettings();

    public void OpenVolumeMixer() => SystemShellActionService.OpenVolumeMixer();

    public void ApplyUserVolume(int volumePercent)
    {
        var clamped = Math.Clamp(volumePercent, 0, 100);
        VolumePercent = clamped;
        if (clamped > 0 && IsMuted)
            IsMuted = false;

        if (!_audioService.SetMasterVolume(clamped, autoUnmuteWhenPositive: true))
        {
            var latest = _audioService.QueryMasterAudio();
            IsAudioAvailable = latest.IsAvailable;
            VolumePercent = latest.VolumePercent;
            IsMuted = latest.IsMuted;
        }
    }

    public void ToggleMute()
    {
        var updated = _audioService.ToggleMute();
        IsAudioAvailable = updated.IsAvailable;
        if (updated.IsAvailable)
        {
            VolumePercent = updated.VolumePercent;
            IsMuted = updated.IsMuted;
        }
    }

    public void ApplyUserBrightness(int percent)
    {
        if (!IsBrightnessSupported)
            return;

        var clamped = Math.Clamp(percent, 0, 100);
        BrightnessPercent = clamped;

        var hMonitor = _currentMonitorHandle;
        var backend = _brightnessBackend;
        var wmiInstance = _brightnessWmiInstanceName;

        bool shouldStartWorker = false;
        lock (_brightnessWriteLock)
        {
            _pendingBrightnessTarget = clamped;
            if (!_brightnessWriterRunning)
            {
                _brightnessWriterRunning = true;
                shouldStartWorker = true;
            }
        }

        if (!shouldStartWorker)
            return;

        _ = Task.Run(() => DrainBrightnessWrites(hMonitor, backend, wmiInstance));
    }

    public void SyncHostFlags()
    {
        IsFocusModeActive = _bridge.IsFocusModeActive;
        IsDockClockVisible = _bridge.IsDockClockVisible;
        IsTaskbarVisible = _bridge.IsTaskbarVisible;
    }

    private void DrainBrightnessWrites(nint hMonitor, BrightnessBackendKind backend, string? wmiInstance)
    {
        while (true)
        {
            int nextValue;
            lock (_brightnessWriteLock)
            {
                if (!_pendingBrightnessTarget.HasValue)
                {
                    _brightnessWriterRunning = false;
                    return;
                }

                nextValue = _pendingBrightnessTarget.Value;
                _pendingBrightnessTarget = null;
            }

            try
            {
                _brightnessService.SetBrightness(hMonitor, backend, nextValue, wmiInstance);
            }
            catch
            {
                // Hardware brightness calls must never propagate unhandled exceptions
            }
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
