// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using D10Motion.Protocol.Contracts;
using D10Motion.Protocol.Ipc;
using D10MotionControl.Infrastructure;
using D10MotionControl.Localization;

namespace D10MotionControl.ViewModels;

// Presentation only: the existing MotionProfile remains in physical units.
public sealed class MotionDisplayScale : System.Windows.Data.IValueConverter
{
    private static double ReciprocalNumerator(string propertyName) => propertyName switch
    {
        "FullScaleDegrees" or "VerticalFullScaleDegrees" or "LinkedFullScaleDegrees" => 3500,
        "GyroStickFullScaleX" or "GyroStickFullScaleY" or "LinkedGyroStickFullScale" => 18000,
        _ => 0
    };
    private static bool IsMouse(string propertyName) => propertyName is
        "MouseMotionSensitivityX" or "MouseMotionSensitivityY" or "LinkedMouseSensitivity";
    public static bool IsConverted(string propertyName) => ReciprocalNumerator(propertyName) != 0 ||
        IsMouse(propertyName) || propertyName == "GyroStickOuterPercent";
    public static double ToDisplay(string propertyName, double value)
    {
        double numerator = ReciprocalNumerator(propertyName);
        if (numerator != 0) return numerator / value;
        if (IsMouse(propertyName)) return value * 10;
        return propertyName == "GyroStickOuterPercent" ? 100 - value : value;
    }
    public static double ToRaw(string propertyName, double value)
    {
        if (!double.IsFinite(value)) return value;
        double numerator = ReciprocalNumerator(propertyName);
        if (numerator != 0) return numerator / value;
        if (IsMouse(propertyName)) return value / 10;
        return propertyName == "GyroStickOuterPercent" ? 100 - value : value;
    }
    public static double ToRaw(string propertyName, double value, double rawMinimum, double rawMaximum)
    {
        // A slider endpoint represents the exact original bound, not its rounded inverse.
        if (value == ToDisplay(propertyName, rawMinimum)) return rawMinimum;
        if (value == ToDisplay(propertyName, rawMaximum)) return rawMaximum;
        return ToRaw(propertyName, value);
    }
    public static string Format(string propertyName, double raw)
    {
        double display = ToDisplay(propertyName, raw);
        return display.ToString(IsConverted(propertyName) && Math.Abs(display) >= .01 ? "0.##" : "G", CultureInfo.CurrentCulture);
    }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => Format((string)parameter, (double)value);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => System.Windows.Data.Binding.DoNothing; // All edits use the existing validated commit handler.
}

internal sealed class GuiFatalWriteGuard
{
    private readonly object _sync = new();
    private bool _engaged;

    internal IDisposable? TryEnterWrite()
    {
        lock (_sync)
        {
            return _engaged ? null : new AdmittedWriteLease();
        }
    }

    internal bool Engage()
    {
        lock (_sync)
        {
            if (_engaged)
            {
                return false;
            }
            _engaged = true;
            return true;
        }
    }

    internal bool IsEngaged()
    {
        lock (_sync)
        {
            return _engaged;
        }
    }

    private sealed class AdmittedWriteLease : IDisposable
    {
        public void Dispose()
        {
            // Admission is decided atomically before fatal latch. An admitted write may finish;
            // the lease deliberately does not reopen admission when it completes.
        }
    }
}

public sealed class MainViewModel : ObservableObject
{
    private const int MaximumLogLines = 180;
    private const string ExpectedServiceCompatibilityId = "P0.8-RumbleTuning1";
    private const string EngineeringDiagnosticsCapability = "EngineeringDiagnosticsToggle1";

    private readonly D10PipeClient _client;
    private readonly ServiceProcessLauncher _launcher;
    private readonly UiSettingsStore _uiSettingsStore;
    private readonly V5DeviceSetupRoute _deviceSetupRoute;
    private UiSettings _uiSettings;
    private readonly GuiFatalWriteGuard _fatalWriteGuard = new();
    private CancellationTokenSource? _pollCancellation;
    private Task? _pollTask;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _engineeringMotionSaveGate = new(1, 1);
    private CancellationTokenSource? _refreshOperationCancellation;
    private int _runtimeLifecycleSuspended;
    private int _applicationExiting;
    private bool _profileInitialized;
    private bool _engineeringProfileAuthorityActive;
    private readonly Queue<string> _logLines = new();
    private MotionProfile _profile;
    private RuntimeSnapshot _snapshot = new();
    private LivePreviewSnapshot? _livePreview;
    private LivePreviewSnapshot _ordinaryPreview = LivePreviewSnapshot.FromSnapshot(new RuntimeSnapshot());
    public LivePreviewSnapshot? VibrationPreview => _livePreview;
    public LivePreviewSnapshot StickPreviewSnapshot => _livePreview ?? _ordinaryPreview;

    public void ApplyLivePreview(LivePreviewSnapshot? preview)
    {
        _livePreview = preview;
        NotifyLivePreviewProperties();
    }

    private void NotifyLivePreviewProperties()
    {
        if (IsMotionPage)
        {
            if (TiltMotionMode)
            {
                OnPropertyChanged(nameof(TiltOutputPermitted));
                OnPropertyChanged(nameof(TiltOutputPaused));
                OnPropertyChanged(nameof(TiltTriggerTravelText));
                OnPropertyChanged(nameof(TiltSecondaryTriggerTravelText));
                OnPropertyChanged(nameof(TiltPreviewX));
                OnPropertyChanged(nameof(TiltPreviewY));
                OnPropertyChanged(nameof(TiltAngleText));
                OnPropertyChanged(nameof(TiltActiveAxesText));
                OnPropertyChanged(nameof(TiltTargetText));
                OnPropertyChanged(nameof(TiltAppliedText));
            }
            if (GyroStickMode)
            {
                OnPropertyChanged(nameof(GyroStickOutputPermitted));
                OnPropertyChanged(nameof(GyroStickTargetText));
                OnPropertyChanged(nameof(GyroStickAppliedText));
                OnPropertyChanged(nameof(GyroStickOutputPaused));
                OnPropertyChanged(nameof(GyroStickTriggerTravelText));
                OnPropertyChanged(nameof(GyroStickTemporaryTriggerTravelText));
                OnPropertyChanged(nameof(GyroStickPreviewX));
                OnPropertyChanged(nameof(GyroStickPreviewY));
                OnPropertyChanged(nameof(GyroStickTargetPreviewX));
                OnPropertyChanged(nameof(GyroStickTargetPreviewY));
                OnPropertyChanged(nameof(GyroStickSecondaryTriggerTravelText));
            }
            if (MouseMotionMode)
            {
                OnPropertyChanged(nameof(MouseMotionDeltaText));
                OnPropertyChanged(nameof(MouseVelocityX));
                OnPropertyChanged(nameof(MouseVelocityY));
                OnPropertyChanged(nameof(MouseVelocityText));
                OnPropertyChanged(nameof(MouseOutputPermitted));
                OnPropertyChanged(nameof(MouseOutputPaused));
                OnPropertyChanged(nameof(MouseSecondaryTriggerTravelText));
                OnPropertyChanged(nameof(MouseTriggerTravelText));
                OnPropertyChanged(nameof(MouseTemporaryTriggerTravelText));
            }
        }
        if (IsDiagnosticsPage)
        {
            OnPropertyChanged(nameof(FilteredAngleText));
            OnPropertyChanged(nameof(VelocityLeadGateText));
            OnPropertyChanged(nameof(VelocityLeadAngleText));
            OnPropertyChanged(nameof(ControlAngleText));
            OnPropertyChanged(nameof(SteeringCurveText));
            OnPropertyChanged(nameof(GyroRateText));
            OnPropertyChanged(nameof(AccelMagnitudeText));
            OnPropertyChanged(nameof(SampleDeltaText));
            OnPropertyChanged(nameof(MotionAxisEvidenceText));
            OnPropertyChanged(nameof(MotionConsumerEvidenceText));
            OnPropertyChanged(nameof(TargetAgeText));
            OnPropertyChanged(nameof(TargetLxText));
            OnPropertyChanged(nameof(AppliedLxText));
            OnPropertyChanged(nameof(TrajectoryText));
            OnPropertyChanged(nameof(VibrationText));
        }
        if (IsInputMappingPage) OnPropertyChanged(nameof(StickPreviewSnapshot));
        if (IsVibrationPage) OnPropertyChanged(nameof(VibrationPreview));
    }
    private AppPage _selectedPage = AppPage.Overview;
    private bool _serviceConnected;
    private bool _engineeringDiagnosticsSupported;
    private DateTimeOffset _serviceStartedAt;
    private string _backendName = "PadLab v0.4.2 · Unified User-Mode Core";
    private string _selectedDeviceInstanceId = string.Empty;
    private string _logPath = string.Empty;

    private double _fullScaleDegrees;
    private int _mouseActivationMode;
    private int _mouseActivationInput = 16;
    private int _mouseTriggerThresholdPercent = 15;
    private bool _mouseCaptureInProgress, _mouseCaptureArmed;
    private bool _mouseHorizontalEnabled = true;
    private bool _mouseVerticalEnabled = true;
    private double _mouseLowSpeedCutoff = 0.5;
    private bool _mouseAccelerationEnabled = false;
    private double _mouseAccelerationStartDps = 30;
    private double _mouseAccelerationEndDps = 180;
    private double _mouseAccelerationMultiplier = 2;
    private bool _mouseTemporaryMultiplierEnabled = false;
    private int _mouseTemporaryMultiplierInput = 16;
    private double _mouseTemporaryMultiplier = 0.5;
    private int _mouseTemporaryTriggerThresholdPercent = 15;
    private MotionOutputMode _motionMode;
    private int _gyroStickSpace = 2; // 0 local, 1 world, 2 player
    private double _gyroStickFullScaleX = 180.0;
    private double _gyroStickFullScaleY = 180.0;
    private bool _gyroStickInvertX = false;
    private bool _gyroStickInvertY = false;
    private int _gyroStickActivationMode;
    private int _gyroStickActivationInput = 16; // D10InputSource 0..15, LT=16, RT=17
    private int _gyroStickTriggerThresholdPercent = 15;
    private bool _gyroStickHorizontalEnabled = true;
    private bool _gyroStickVerticalEnabled = true;
    private double _gyroStickLowSpeedCutoff = 0.5;
    private bool _gyroStickAccelerationEnabled = false;
    private double _gyroStickAccelerationStartDps = 30;
    private double _gyroStickAccelerationEndDps = 180;
    private double _gyroStickAccelerationMultiplier = 2;
    private bool _gyroStickTemporaryMultiplierEnabled = false;
    private int _gyroStickTemporaryMultiplierInput = 16;
    private double _gyroStickTemporaryMultiplier = 0.5;
    private int _gyroStickTemporaryTriggerThresholdPercent = 15;
    private bool _gyroStickRightStick = true;
    private bool _gyroStickKeepMappedStick = true;
    private double _gyroStickZeroDps = 0;
    private double _gyroStickInnerPercent = 0;
    private double _gyroStickOuterPercent = 0;
    private double _gyroStickPower = 1;
    private int _tiltActivationMode;
    private int _tiltActivationInput = 16;
    private int _tiltTriggerThresholdPercent = 15;
    private int _tiltSecondaryActivationInput = -1;
    private int _tiltSecondaryTriggerThresholdPercent = 15;
    private int _mouseSecondaryActivationInput = -1;
    private int _mouseSecondaryTriggerThresholdPercent = 15;
    private int _gyroStickSecondaryActivationInput = -1;
    private int _gyroStickSecondaryTriggerThresholdPercent = 15;
    private bool _mouseCaptureSecondary;
    private bool _mouseCaptureTemporary;
    private bool _tiltKeepMappedStick = false;
    private int _mouseStickMask = 0;
    private int _mouseMotionSpace = 2;
    private double _mouseMotionSensitivityX = 10.0;
    private double _mouseMotionSensitivityY = 10.0;
    private bool _mouseMotionInvertX = false;
    private bool _mouseMotionInvertY = false;
    private bool _tiltRightStick = false;
    private bool _tiltHorizontalEnabled = false;
    private bool _tiltVerticalEnabled = false;
    private bool _tiltHorizontalInverted = false;
    private bool _tiltVerticalInverted = false;
    private double _verticalFullScaleDegrees = 35.0;
    private double _verticalDeadzoneDegrees = 0.0;
    private bool _verticalMidRangeBoostEnabled = false;
    private double _verticalMidRangeBoostStartDegrees = 0.0;
    private double _verticalMidRangeBoostStrength = 0.08;

    private double _deadzoneDegrees;
    private double _filterTauSeconds;
    private double _gyroCountsPerDps;
    private bool _velocityLeadEnabled;
    private double _velocityLeadTimeSeconds;
    private double _velocityLeadMaximumDegrees;
    private bool _midRangeBoostEnabled;
    private double _midRangeBoostStartDegrees;
    private double _midRangeBoostStrength;
    private string _logText = string.Empty;
    private string _profileName;
    private CloseBehaviorOption _selectedCloseBehaviorOption;
    private bool _suppressClosePrompt;
    private string _uiSettingsStatusText = string.Empty;
    private LocalizedMessage? _uiSettingsStatusPresentation;
    private readonly GuiErrorAuthority _guiErrorAuthority = new();
    private int _motionCommandInFlightCount;
    private int _wirelessMotionRateHz = WirelessReportRatePolicy.FormalMotionRateHz;
    private int _wirelessSpecialRateHz = WirelessReportRatePolicy.FormalSpecialRateHz;
    private bool _shortcutGestureSequenceInitialized;
    private ulong _lastShortcutGestureSequence;
    private IReadOnlyList<DriverDeviceInfo> _driverDevices = Array.Empty<DriverDeviceInfo>();

    public MainViewModel(
        D10PipeClient client,
        ServiceProcessLauncher launcher,
        UiSettingsStore uiSettingsStore,
        V5DeviceSetupRoute deviceSetupRoute)
    {
        _client = client;
        _launcher = launcher;
        _uiSettingsStore = uiSettingsStore;
        _deviceSetupRoute = deviceSetupRoute;
        _uiSettings = uiSettingsStore.Load();
        _profile = MotionProfile.CreateDefault();
        InputMapping = new InputMappingViewModel(_client, _fatalWriteGuard);

        _fullScaleDegrees = _profile.FullScaleDegrees;
        _deadzoneDegrees = _profile.DeadzoneDegrees;
        _filterTauSeconds = _profile.FilterTauSeconds;
        _gyroCountsPerDps = _profile.GyroCountsPerDps;
        _velocityLeadEnabled = _profile.VelocityLeadEnabled;
        _velocityLeadTimeSeconds = _profile.VelocityLeadTimeSeconds;
        _velocityLeadMaximumDegrees = _profile.VelocityLeadMaximumDegrees;
        _midRangeBoostEnabled = _profile.MidRangeBoostEnabled;
        _midRangeBoostStartDegrees = _profile.MidRangeBoostStartDegrees;
        _midRangeBoostStrength = _profile.MidRangeBoostStrength;
        _profileName = _profile.Name;
        _selectedCloseBehaviorOption = CloseBehaviorOptions.FirstOrDefault(
            option => option.Value == _uiSettings.CloseBehavior) ?? CloseBehaviorOptions[0];
        _suppressClosePrompt = _uiSettings.SuppressClosePrompt;

        RefreshCommand = new AsyncRelayCommand(RefreshAsync, CanRefresh);
        EnableCommand = new AsyncRelayCommand(EnableAsync, CanEnable);
        StopCommand = new AsyncRelayCommand(StopAsync, CanStop);
        MarkBlackBoxCommand = new AsyncRelayCommand(MarkBlackBoxAsync, CanMarkBlackBox);
        EnableEngineeringDiagnosticsCommand = new AsyncRelayCommand(EnableEngineeringDiagnosticsAsync, CanEnableEngineeringDiagnostics);
        ToggleMotionInputCommand = new AsyncRelayCommand(ToggleMotionInputAsync, CanToggleMotionInputCommand);
        NavigateCommand = new RelayCommand(Navigate);
        OpenLogFolderCommand = new RelayCommand(_ => OpenLogFolder(), _ => !string.IsNullOrWhiteSpace(_logPath));
        SaveUiSettingsCommand = new RelayCommand(_ => SaveUiSettings());

        AppendLog("Connecting to D10MotionService…");
    }

    public InputMappingViewModel InputMapping { get; }


    public event Action<D10ShortcutGestureModeSnapshot, D10ShortcutDirectionSnapshot>? ShortcutGestureReceived;

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand EnableCommand { get; }
    public AsyncRelayCommand StopCommand { get; }
    public AsyncRelayCommand MarkBlackBoxCommand { get; }
    public AsyncRelayCommand EnableEngineeringDiagnosticsCommand { get; }
    public AsyncRelayCommand ToggleMotionInputCommand { get; }
    public RelayCommand NavigateCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand SaveUiSettingsCommand { get; }

    public IReadOnlyList<CloseBehaviorOption> CloseBehaviorOptions { get; } = new[]
    {
        new CloseBehaviorOption(
            MainWindowCloseBehavior.MinimizeToTray,
            "Loc.B4.Settings.Close.Minimize.Title",
            "最小化当前程序",
            "Loc.B4.Settings.Close.Minimize.Description",
            "关闭主窗口后保持后台与 GUI 运行，可从右下角托盘图标重新打开或退出。"),
        new CloseBehaviorOption(
            MainWindowCloseBehavior.ExitApplication,
            "Loc.B4.Settings.Close.Exit.Title",
            "退出主程序",
            "Loc.B4.Settings.Close.Exit.Description",
            "关闭 GUI 和后台服务；虚拟手柄会安全释放，但 D10 仍保持 WinUSB 绑定。如需恢复 Windows 官方模式，请打开“设备模式设置”。")
    };

    public CloseBehaviorOption SelectedCloseBehaviorOption
    {
        get => _selectedCloseBehaviorOption;
        set
        {
            if (value is null)
            {
                return;
            }

            if (SetProperty(ref _selectedCloseBehaviorOption, value))
            {
                UiSettingsStatusText = string.Empty;
                OnPropertyChanged(nameof(SelectedCloseBehaviorDescription));
            }
        }
    }

    public string SelectedCloseBehaviorDescription => SelectedCloseBehaviorOption.Description;

    public bool SuppressClosePrompt
    {
        get => _suppressClosePrompt;
        set
        {
            if (SetProperty(ref _suppressClosePrompt, value))
            {
                UiSettingsStatusText = string.Empty;
            }
        }
    }

    public string UiSettingsStatusText
    {
        get => _uiSettingsStatusPresentation?.Resolve() ?? _uiSettingsStatusText;
        private set
        {
            bool hadPresentation = _uiSettingsStatusPresentation is not null;
            _uiSettingsStatusPresentation = null;
            bool changed = SetProperty(ref _uiSettingsStatusText, value);
            if (hadPresentation && !changed)
            {
                OnPropertyChanged(nameof(UiSettingsStatusText));
            }
        }
    }

    private void SetUiSettingsStatus(LocalizedMessage? presentation)
    {
        _uiSettingsStatusPresentation = presentation;
        _uiSettingsStatusText = string.Empty;
        OnPropertyChanged(nameof(UiSettingsStatusText));
    }

    public bool DarkModeEnabled => _uiSettings.DarkModeEnabled;
    public MainWindowCloseBehavior SavedCloseBehavior => _uiSettings.CloseBehavior;
    public bool SavedSuppressClosePrompt => _uiSettings.SuppressClosePrompt;

    public string ProfileName
    {
        get => _profileName;
        set => SetProperty(ref _profileName, value);
    }

    public MotionOutputMode MotionMode
    {
        get => _motionMode;
        set
        {
            if (!SetProperty(ref _motionMode, value)) return;
            CancelMouseInputCapture();
            OnPropertyChanged(nameof(MouseMotionMode));
            OnPropertyChanged(nameof(TiltMotionMode));
            OnPropertyChanged(nameof(NeedsGripCenter));
            OnPropertyChanged(nameof(GyroStickMode));
            OnPropertyChanged(nameof(CanRecenterMotion));
        }
    }
    private MotionAngleSettings _angleSettings = new();
    public MotionAngleSettings AngleSettings
    {
        get => _angleSettings;
        set
        {
            if (!SetProperty(ref _angleSettings, value)) return;
            OnPropertyChanged(nameof(AngleBindingsEnabled));
            OnPropertyChanged(nameof(HasAngleOutput));
            OnPropertyChanged(nameof(NeedsGripCenter));
            OnPropertyChanged(nameof(CanRecenterMotion));
        }
    }
    public bool AngleBindingsEnabled { get => AngleSettings.Enabled; set => AngleSettings = AngleSettings with { Enabled = value }; }
    public bool HasAngleOutput => AngleSettings.HasOutput();
    public bool NeedsGripCenter => TiltMotionMode || HasAngleOutput;
    public bool MouseMotionMode { get => MotionMode == MotionOutputMode.Mouse; set { if (value) MotionMode = MotionOutputMode.Mouse; } }
    public bool GyroStickMode { get => MotionMode == MotionOutputMode.GyroStick; set { if (value) MotionMode = MotionOutputMode.GyroStick; } }

    public int GyroStickSpace { get => _gyroStickSpace; set { SetProperty(ref _gyroStickSpace, value); } }
    public double GyroStickFullScaleX { get => _gyroStickFullScaleX; set { SetProperty(ref _gyroStickFullScaleX, value); } }
    public double GyroStickFullScaleY { get => _gyroStickFullScaleY; set { SetProperty(ref _gyroStickFullScaleY, value); } }
    public bool GyroStickInvertX { get => _gyroStickInvertX; set { SetProperty(ref _gyroStickInvertX, value); } }
    public bool GyroStickInvertY { get => _gyroStickInvertY; set { SetProperty(ref _gyroStickInvertY, value); } }
    public int GyroStickActivationMode { get => _gyroStickActivationMode; set { if (SetProperty(ref _gyroStickActivationMode, value)) { OnPropertyChanged(nameof(GyroStickGlobalActivation)); OnPropertyChanged(nameof(GyroStickResponseActivation)); OnPropertyChanged(nameof(GyroStickHoldEnable)); OnPropertyChanged(nameof(GyroStickHoldPause)); OnPropertyChanged(nameof(GyroStickToggleActivation)); if (value == 0 && !_mouseCaptureTemporary) CancelMouseInputCapture(); } } }
    public int GyroStickActivationInput { get => _gyroStickActivationInput; set { if (SetProperty(ref _gyroStickActivationInput, value)) { if (GyroStickSecondaryActivationInput == value) GyroStickSecondaryActivationInput = -1; OnPropertyChanged(nameof(GyroStickTriggerSelected)); OnPropertyChanged(nameof(GyroStickTriggerTravelText)); } } }
    public int GyroStickTriggerThresholdPercent { get => _gyroStickTriggerThresholdPercent; set { SetProperty(ref _gyroStickTriggerThresholdPercent, value); } }
    public bool GyroStickHorizontalEnabled { get => _gyroStickHorizontalEnabled; set { SetProperty(ref _gyroStickHorizontalEnabled, value); } }
    public bool GyroStickVerticalEnabled { get => _gyroStickVerticalEnabled; set { SetProperty(ref _gyroStickVerticalEnabled, value); } }
    public double GyroStickLowSpeedCutoff { get => _gyroStickLowSpeedCutoff; set { SetProperty(ref _gyroStickLowSpeedCutoff, value); } }
    public bool GyroStickAccelerationEnabled { get => _gyroStickAccelerationEnabled; set { SetProperty(ref _gyroStickAccelerationEnabled, value); } }
    public double GyroStickAccelerationStartDps { get => _gyroStickAccelerationStartDps; set { SetProperty(ref _gyroStickAccelerationStartDps, value); } }
    public double GyroStickAccelerationEndDps { get => _gyroStickAccelerationEndDps; set { SetProperty(ref _gyroStickAccelerationEndDps, value); } }
    public double GyroStickAccelerationMultiplier { get => _gyroStickAccelerationMultiplier; set { SetProperty(ref _gyroStickAccelerationMultiplier, value); } }
    public bool GyroStickTemporaryMultiplierEnabled { get => _gyroStickTemporaryMultiplierEnabled; set { if (SetProperty(ref _gyroStickTemporaryMultiplierEnabled, value)) {  if (!value && _mouseCaptureTemporary) CancelMouseInputCapture(); } } }
    public int GyroStickTemporaryMultiplierInput { get => _gyroStickTemporaryMultiplierInput; set { if (SetProperty(ref _gyroStickTemporaryMultiplierInput, value)) { OnPropertyChanged(nameof(GyroStickTemporaryTriggerSelected)); OnPropertyChanged(nameof(GyroStickTemporaryTriggerTravelText)); } } }
    public double GyroStickTemporaryMultiplier { get => _gyroStickTemporaryMultiplier; set { SetProperty(ref _gyroStickTemporaryMultiplier, value); } }
    public int GyroStickTemporaryTriggerThresholdPercent { get => _gyroStickTemporaryTriggerThresholdPercent; set { SetProperty(ref _gyroStickTemporaryTriggerThresholdPercent, value); } }
    public bool GyroStickRightStick { get => _gyroStickRightStick; set { if (SetProperty(ref _gyroStickRightStick, value)) { OnPropertyChanged(nameof(GyroStickLeftStick)); OnPropertyChanged(nameof(GyroStickPreviewX)); OnPropertyChanged(nameof(GyroStickPreviewY)); OnPropertyChanged(nameof(GyroStickTargetPreviewX)); OnPropertyChanged(nameof(GyroStickTargetPreviewY)); OnPropertyChanged(nameof(GyroStickTargetText)); OnPropertyChanged(nameof(GyroStickAppliedText)); } } }
    public bool GyroStickKeepMappedStick { get => _gyroStickKeepMappedStick; set { SetProperty(ref _gyroStickKeepMappedStick, value); } }
    public double GyroStickZeroDps { get => _gyroStickZeroDps; set { SetProperty(ref _gyroStickZeroDps, value); } }
    public double GyroStickInnerPercent { get => _gyroStickInnerPercent; set { SetProperty(ref _gyroStickInnerPercent, value); } }
    public double GyroStickOuterPercent { get => _gyroStickOuterPercent; set { SetProperty(ref _gyroStickOuterPercent, value); } }
    public double GyroStickPower { get => _gyroStickPower; set { SetProperty(ref _gyroStickPower, value); } }
    public bool GyroStickLeftStick { get => !GyroStickRightStick; set { if (value) GyroStickRightStick = false; } }
    public bool GyroStickGlobalActivation { get => GyroStickActivationMode == 0; set { if (value) GyroStickActivationMode = 0; } }
    public bool GyroStickResponseActivation { get => GyroStickActivationMode != 0; set { if (value && GyroStickActivationMode == 0) GyroStickActivationMode = 1; } }
    public bool GyroStickHoldEnable { get => GyroStickActivationMode == 1; set { if (value) GyroStickActivationMode = 1; } }
    public bool GyroStickHoldPause { get => GyroStickActivationMode == 2; set { if (value) GyroStickActivationMode = 2; } }
    public bool GyroStickTriggerSelected => GyroStickActivationInput is 16 or 17;
    public bool GyroStickTemporaryTriggerSelected => GyroStickTemporaryMultiplierInput is 16 or 17;
    public string GyroStickTriggerTravelText => GyroStickTriggerSelected && (StickPreviewSnapshot.MouseValidInputs & (1 << GyroStickActivationInput)) != 0
        ? $"{(GyroStickActivationInput == 16 ? StickPreviewSnapshot.MouseRawLT : StickPreviewSnapshot.MouseRawRT) * 100.0 / 255:F1}%" : "—";
    public string GyroStickTemporaryTriggerTravelText => GyroStickTemporaryTriggerSelected && (StickPreviewSnapshot.MouseValidInputs & (1 << GyroStickTemporaryMultiplierInput)) != 0
        ? $"{(GyroStickTemporaryMultiplierInput == 16 ? StickPreviewSnapshot.MouseRawLT : StickPreviewSnapshot.MouseRawRT) * 100.0 / 255:F1}%" : "—";
    public bool GyroStickOutputPermitted => StickPreviewSnapshot.State == MotionRuntimeState.Running && StickPreviewSnapshot.MotionMode == MotionOutputMode.GyroStick && StickPreviewSnapshot.MouseOutputPermitted;
    public bool GyroStickOutputPaused => StickPreviewSnapshot.State == MotionRuntimeState.Running && StickPreviewSnapshot.MotionMode == MotionOutputMode.GyroStick && !GyroStickOutputPermitted;
    private bool PreviewGyroRight => StickPreviewSnapshot.MotionOverrideEnabled && StickPreviewSnapshot.MotionMode == MotionOutputMode.GyroStick ? StickPreviewSnapshot.GyroStickRightStick : GyroStickRightStick;
    public string GyroStickTargetText => !StickPreviewSnapshot.VirtualControllerConnected ? "—" :
        $"X {(GyroStickOutputPermitted ? (PreviewGyroRight ? StickPreviewSnapshot.TargetRx : StickPreviewSnapshot.TargetLx) : 0)} / Y {(GyroStickOutputPermitted ? (PreviewGyroRight ? StickPreviewSnapshot.TargetRy : StickPreviewSnapshot.TargetLy) : 0)}";
    public string GyroStickAppliedText => !StickPreviewSnapshot.VirtualControllerConnected ? "—" :
        $"X {(PreviewGyroRight ? StickPreviewSnapshot.AppliedRx : StickPreviewSnapshot.AppliedLx)} / Y {(PreviewGyroRight ? StickPreviewSnapshot.AppliedRy : StickPreviewSnapshot.AppliedLy)}";
    public double GyroStickPreviewX => 104.0 + 96.0 * (StickPreviewSnapshot.VirtualControllerConnected ? (PreviewGyroRight ? StickPreviewSnapshot.AppliedRx : StickPreviewSnapshot.AppliedLx) : 0) / 32768.0;
    public double GyroStickPreviewY => 104.0 - 96.0 * (StickPreviewSnapshot.VirtualControllerConnected ? (PreviewGyroRight ? StickPreviewSnapshot.AppliedRy : StickPreviewSnapshot.AppliedLy) : 0) / 32768.0;
    public double GyroStickTargetPreviewX => 105.0 + 96.0 * (GyroStickOutputPermitted ? (PreviewGyroRight ? StickPreviewSnapshot.TargetRx : StickPreviewSnapshot.TargetLx) : 0) / 32768.0;
    public double GyroStickTargetPreviewY => 105.0 - 96.0 * (GyroStickOutputPermitted ? (PreviewGyroRight ? StickPreviewSnapshot.TargetRy : StickPreviewSnapshot.TargetLy) : 0) / 32768.0;

    public int MouseActivationMode
    {
        get => _mouseActivationMode;
        set
        {
            if (!SetProperty(ref _mouseActivationMode, value)) return;
            if (value == 0 && !_mouseCaptureTemporary) CancelMouseInputCapture();
            OnPropertyChanged(nameof(MouseGlobalActivation));
            OnPropertyChanged(nameof(MouseResponseActivation));
            OnPropertyChanged(nameof(MouseHoldEnable));
            OnPropertyChanged(nameof(MouseHoldPause)); OnPropertyChanged(nameof(MouseToggleActivation));
        }
    }
    public bool MouseGlobalActivation { get => MouseActivationMode == 0; set { if (value) MouseActivationMode = 0; } }
    public bool MouseResponseActivation { get => MouseActivationMode != 0; set { if (value && MouseActivationMode == 0) MouseActivationMode = 1; } }
    public bool MouseHoldEnable { get => MouseActivationMode == 1; set { if (value) MouseActivationMode = 1; } }
    public bool MouseHoldPause { get => MouseActivationMode == 2; set { if (value) MouseActivationMode = 2; } }
    public int MouseActivationInput
    {
        get => _mouseActivationInput;
        set { if (SetProperty(ref _mouseActivationInput, value)) { if (MouseSecondaryActivationInput == value) MouseSecondaryActivationInput = -1; OnPropertyChanged(nameof(MouseTriggerSelected)); OnPropertyChanged(nameof(MouseTriggerTravelText)); } }
    }
    public int MouseTriggerThresholdPercent
    {
        get => _mouseTriggerThresholdPercent;
        set => SetProperty(ref _mouseTriggerThresholdPercent, value);
    }
    public bool MouseTriggerSelected => MouseActivationInput is 16 or 17;
    public string MouseTriggerTravelText => (StickPreviewSnapshot.MouseValidInputs & (1 << MouseActivationInput)) != 0 && MouseTriggerSelected
        ? $"{(MouseActivationInput == 16 ? StickPreviewSnapshot.MouseRawLT : StickPreviewSnapshot.MouseRawRT) * 100.0 / 255:F1}%" : "—";
    public bool MouseOutputPermitted => StickPreviewSnapshot.State == MotionRuntimeState.Running && StickPreviewSnapshot.MouseMotionMode && StickPreviewSnapshot.MouseOutputPermitted;
    public bool MouseOutputPaused => StickPreviewSnapshot.State == MotionRuntimeState.Running && StickPreviewSnapshot.MouseMotionMode && !MouseOutputPermitted;
    public int TiltActivationMode { get => _tiltActivationMode; set { if (SetProperty(ref _tiltActivationMode, value)) { OnPropertyChanged(nameof(TiltGlobalActivation)); OnPropertyChanged(nameof(TiltResponseActivation)); OnPropertyChanged(nameof(TiltHoldEnable)); OnPropertyChanged(nameof(TiltHoldPause)); OnPropertyChanged(nameof(TiltToggleActivation)); if (value == 0 && !_mouseCaptureTemporary) CancelMouseInputCapture(); } } }
    public int TiltActivationInput { get => _tiltActivationInput; set { if (SetProperty(ref _tiltActivationInput, value)) { if (TiltSecondaryActivationInput == value) TiltSecondaryActivationInput = -1; OnPropertyChanged(nameof(TiltTriggerSelected)); OnPropertyChanged(nameof(TiltTriggerTravelText)); } } }
    public int TiltTriggerThresholdPercent { get => _tiltTriggerThresholdPercent; set => SetProperty(ref _tiltTriggerThresholdPercent, value); }
    public bool TiltGlobalActivation { get => TiltActivationMode == 0; set { if (value) TiltActivationMode = 0; } }
    public bool TiltResponseActivation { get => TiltActivationMode != 0; set { if (value && TiltActivationMode == 0) TiltActivationMode = 1; } }
    public bool TiltHoldEnable { get => TiltActivationMode == 1; set { if (value) TiltActivationMode = 1; } }
    public bool TiltHoldPause { get => TiltActivationMode == 2; set { if (value) TiltActivationMode = 2; } }
    public bool TiltTriggerSelected => TiltActivationInput is 16 or 17;
    public string TiltTriggerTravelText => ActivationTriggerTravel(TiltActivationInput);
    public bool TiltOutputPermitted => StickPreviewSnapshot.State == MotionRuntimeState.Running && StickPreviewSnapshot.MotionMode == MotionOutputMode.Tilt && StickPreviewSnapshot.MouseOutputPermitted;
    public bool TiltOutputPaused => StickPreviewSnapshot.State == MotionRuntimeState.Running && StickPreviewSnapshot.MotionMode == MotionOutputMode.Tilt && !TiltOutputPermitted;
    public bool TiltToggleActivation { get => TiltActivationMode == 3; set { if (value) TiltActivationMode = 3; } }
    public int TiltSecondaryActivationInput
    {
        get => _tiltSecondaryActivationInput;
        set
        {
            int next = value == TiltActivationInput ? -1 : value;
            if (SetProperty(ref _tiltSecondaryActivationInput, next))
            {
                OnPropertyChanged(nameof(TiltSecondaryTriggerSelected));
                OnPropertyChanged(nameof(TiltSecondaryTriggerTravelText));
            }
            OnPropertyChanged(nameof(TiltSecondaryActivationIndex));
        }
    }
    public int TiltSecondaryActivationIndex { get => TiltSecondaryActivationInput < 0 ? 18 : TiltSecondaryActivationInput; set => TiltSecondaryActivationInput = value == 18 ? -1 : value; }
    public int TiltSecondaryTriggerThresholdPercent { get => _tiltSecondaryTriggerThresholdPercent; set => SetProperty(ref _tiltSecondaryTriggerThresholdPercent, value); }
    public bool TiltSecondaryTriggerSelected => TiltSecondaryActivationInput is 16 or 17;
    public string TiltSecondaryTriggerTravelText => ActivationTriggerTravel(TiltSecondaryActivationInput);
    public bool MouseToggleActivation { get => MouseActivationMode == 3; set { if (value) MouseActivationMode = 3; } }
    public int MouseSecondaryActivationInput
    {
        get => _mouseSecondaryActivationInput;
        set
        {
            int next = value == MouseActivationInput ? -1 : value;
            if (SetProperty(ref _mouseSecondaryActivationInput, next))
            {
                OnPropertyChanged(nameof(MouseSecondaryTriggerSelected));
                OnPropertyChanged(nameof(MouseSecondaryTriggerTravelText));
            }
            OnPropertyChanged(nameof(MouseSecondaryActivationIndex));
        }
    }
    public int MouseSecondaryActivationIndex { get => MouseSecondaryActivationInput < 0 ? 18 : MouseSecondaryActivationInput; set => MouseSecondaryActivationInput = value == 18 ? -1 : value; }
    public int MouseSecondaryTriggerThresholdPercent { get => _mouseSecondaryTriggerThresholdPercent; set => SetProperty(ref _mouseSecondaryTriggerThresholdPercent, value); }
    public bool MouseSecondaryTriggerSelected => MouseSecondaryActivationInput is 16 or 17;
    public string MouseSecondaryTriggerTravelText => ActivationTriggerTravel(MouseSecondaryActivationInput);
    public bool GyroStickToggleActivation { get => GyroStickActivationMode == 3; set { if (value) GyroStickActivationMode = 3; } }
    public int GyroStickSecondaryActivationInput
    {
        get => _gyroStickSecondaryActivationInput;
        set
        {
            int next = value == GyroStickActivationInput ? -1 : value;
            if (SetProperty(ref _gyroStickSecondaryActivationInput, next))
            {
                OnPropertyChanged(nameof(GyroStickSecondaryTriggerSelected));
                OnPropertyChanged(nameof(GyroStickSecondaryTriggerTravelText));
            }
            OnPropertyChanged(nameof(GyroStickSecondaryActivationIndex));
        }
    }
    public int GyroStickSecondaryActivationIndex { get => GyroStickSecondaryActivationInput < 0 ? 18 : GyroStickSecondaryActivationInput; set => GyroStickSecondaryActivationInput = value == 18 ? -1 : value; }
    public int GyroStickSecondaryTriggerThresholdPercent { get => _gyroStickSecondaryTriggerThresholdPercent; set => SetProperty(ref _gyroStickSecondaryTriggerThresholdPercent, value); }
    public bool GyroStickSecondaryTriggerSelected => GyroStickSecondaryActivationInput is 16 or 17;
    public string GyroStickSecondaryTriggerTravelText => ActivationTriggerTravel(GyroStickSecondaryActivationInput);
    private string ActivationTriggerTravel(int input) => input is 16 or 17 && (StickPreviewSnapshot.MouseValidInputs & (1 << input)) != 0
        ? $"{(input == 16 ? StickPreviewSnapshot.MouseRawLT : StickPreviewSnapshot.MouseRawRT) * 100.0 / 255:F1}%" : "—";
    private bool _secondaryActivationEditorExpanded;
    public bool SecondaryActivationEditorExpanded
    {
        get => _secondaryActivationEditorExpanded;
        set
        {
            if (!SetProperty(ref _secondaryActivationEditorExpanded, value) || value) return;
            if (SecondaryActivationCaptureInProgress) CancelMouseInputCapture();
            if (TiltMotionMode) TiltSecondaryActivationInput = -1;
            else if (GyroStickMode) GyroStickSecondaryActivationInput = -1;
            else MouseSecondaryActivationInput = -1;
        }
    }
    public void BeginMotionActivationEditing()
    {
        int input = TiltMotionMode ? TiltSecondaryActivationInput : GyroStickMode ? GyroStickSecondaryActivationInput : MouseSecondaryActivationInput;
        SetProperty(ref _secondaryActivationEditorExpanded, input >= 0, nameof(SecondaryActivationEditorExpanded));
    }
    public void EndMotionActivationEditing()
    {
        CancelMouseInputCapture();
        SetProperty(ref _secondaryActivationEditorExpanded, false, nameof(SecondaryActivationEditorExpanded));
    }
    private Func<int, bool>? _angleInputCapture;
    public bool AngleCaptureInProgress => _angleInputCapture is not null;
    public void BeginAngleInputCapture(Func<int, bool> accept)
    {
        CancelMouseInputCapture();
        _angleInputCapture = accept;
        _mouseCaptureTemporary = _mouseCaptureSecondary = false;
        _mouseCaptureArmed = false;
        _mouseCaptureInProgress = true;
        OnPropertyChanged(nameof(AngleCaptureInProgress));
    }
    public void CancelAngleInputCapture()
    {
        if (AngleCaptureInProgress) CancelMouseInputCapture();
    }
    public bool MouseCaptureInProgress => _mouseCaptureInProgress && !AngleCaptureInProgress && !_mouseCaptureTemporary && !_mouseCaptureSecondary;
    public bool SecondaryActivationCaptureInProgress => _mouseCaptureInProgress && _mouseCaptureSecondary;
    public void ToggleMouseInputCapture() => ToggleMouseCapture(false, false);
    public void ToggleSecondaryActivationCapture() => ToggleMouseCapture(false, true);
    public void ToggleMouseTemporaryCapture() => ToggleMouseCapture(true, false);
    private void ToggleMouseCapture(bool temporary, bool secondary)
    {
        if (_mouseCaptureInProgress && _mouseCaptureTemporary == temporary && _mouseCaptureSecondary == secondary) { CancelMouseInputCapture(); return; }
        _mouseCaptureTemporary = temporary;
        _mouseCaptureSecondary = secondary;
        _mouseCaptureArmed = false;
        _mouseCaptureInProgress = true;
        OnPropertyChanged(nameof(MouseCaptureInProgress));
        OnPropertyChanged(nameof(SecondaryActivationCaptureInProgress));
        OnPropertyChanged(nameof(MouseTemporaryCaptureInProgress));
    }
    private void CancelMouseInputCapture()
    {
        if (!_mouseCaptureInProgress) return;
        _mouseCaptureInProgress = _mouseCaptureArmed = false;
        bool wasAngleCapture = AngleCaptureInProgress;
        _angleInputCapture = null;
        if (wasAngleCapture) OnPropertyChanged(nameof(AngleCaptureInProgress));
        OnPropertyChanged(nameof(MouseCaptureInProgress));
        OnPropertyChanged(nameof(SecondaryActivationCaptureInProgress));
        OnPropertyChanged(nameof(MouseTemporaryCaptureInProgress));
    }
    private void ObserveMouseInputCapture()
    {
        if (!_mouseCaptureInProgress) return;
        if (!CanEditMotionParameters || !IsMotionPage || (!AngleCaptureInProgress && !(_mouseCaptureTemporary
            ? !TiltMotionMode && (GyroStickMode ? GyroStickTemporaryMultiplierEnabled : MouseTemporaryMultiplierEnabled)
            : TiltMotionMode ? TiltResponseActivation : GyroStickMode ? GyroStickResponseActivation : MouseResponseActivation)))
        { CancelMouseInputCapture(); return; }
        int pressed = _snapshot.MousePressedInputs & _snapshot.MouseValidInputs;
        if (!_mouseCaptureArmed)
        {
            if (_snapshot.MouseValidInputs != 0 && pressed == 0) _mouseCaptureArmed = true;
            return;
        }
        if (pressed == 0 || (pressed & (pressed - 1)) != 0) return;
        for (int i = 0; i < 18; i++)
            if ((pressed & (1 << i)) != 0)
            {
                if (_angleInputCapture is { } accept)
                {
                    if (accept(i)) CancelMouseInputCapture();
                    return;
                }
                if (_mouseCaptureSecondary)
                {
                    if (i == (TiltMotionMode ? TiltActivationInput : GyroStickMode ? GyroStickActivationInput : MouseActivationInput)) return;
                    if (TiltMotionMode) TiltSecondaryActivationInput = i;
                    else if (GyroStickMode) GyroStickSecondaryActivationInput = i;
                    else MouseSecondaryActivationInput = i;
                }
                else if (TiltMotionMode) TiltActivationInput = i;
                else if (GyroStickMode) { if (_mouseCaptureTemporary) GyroStickTemporaryMultiplierInput = i; else GyroStickActivationInput = i; }
                else { if (_mouseCaptureTemporary) MouseTemporaryMultiplierInput = i; else MouseActivationInput = i; }
                CancelMouseInputCapture(); break;
            }
    }

    public bool MouseHorizontalEnabled { get => _mouseHorizontalEnabled; set => SetProperty(ref _mouseHorizontalEnabled, value); }
    public bool MouseVerticalEnabled { get => _mouseVerticalEnabled; set => SetProperty(ref _mouseVerticalEnabled, value); }
    public double MouseLowSpeedCutoff { get => _mouseLowSpeedCutoff; set => SetProperty(ref _mouseLowSpeedCutoff, value); }
    public bool MouseAccelerationEnabled { get => _mouseAccelerationEnabled; set => SetProperty(ref _mouseAccelerationEnabled, value); }
    public double MouseAccelerationStartDps { get => _mouseAccelerationStartDps; set => SetProperty(ref _mouseAccelerationStartDps, value); }
    public double MouseAccelerationEndDps { get => _mouseAccelerationEndDps; set => SetProperty(ref _mouseAccelerationEndDps, value); }
    public double MouseAccelerationMultiplier { get => _mouseAccelerationMultiplier; set => SetProperty(ref _mouseAccelerationMultiplier, value); }
    public bool MouseTemporaryMultiplierEnabled { get => _mouseTemporaryMultiplierEnabled; set { if (SetProperty(ref _mouseTemporaryMultiplierEnabled, value) && !value && _mouseCaptureTemporary) CancelMouseInputCapture(); } }
    public int MouseTemporaryMultiplierInput { get => _mouseTemporaryMultiplierInput; set { if (SetProperty(ref _mouseTemporaryMultiplierInput, value)) { OnPropertyChanged(nameof(MouseTemporaryTriggerSelected)); OnPropertyChanged(nameof(MouseTemporaryTriggerTravelText)); } } }
    public double MouseTemporaryMultiplier { get => _mouseTemporaryMultiplier; set => SetProperty(ref _mouseTemporaryMultiplier, value); }
    public int MouseTemporaryTriggerThresholdPercent { get => _mouseTemporaryTriggerThresholdPercent; set => SetProperty(ref _mouseTemporaryTriggerThresholdPercent, value); }
    public bool MouseTemporaryTriggerSelected => MouseTemporaryMultiplierInput is 16 or 17;
    public string MouseTemporaryTriggerTravelText => MouseTemporaryTriggerSelected && (StickPreviewSnapshot.MouseValidInputs & (1 << MouseTemporaryMultiplierInput)) != 0
        ? $"{(MouseTemporaryMultiplierInput == 16 ? StickPreviewSnapshot.MouseRawLT : StickPreviewSnapshot.MouseRawRT) * 100.0 / 255:F1}%" : "—";
    public bool MouseTemporaryCaptureInProgress => _mouseCaptureInProgress && _mouseCaptureTemporary;
    public double MouseVelocityX => MouseOutputPermitted ? StickPreviewSnapshot.MouseVelocityX : 0;
    public double MouseVelocityY => MouseOutputPermitted ? StickPreviewSnapshot.MouseVelocityY : 0;
    public string MouseVelocityText => $"X {MouseVelocityX:F1} / Y {MouseVelocityY:F1} counts/s";
    public bool TiltKeepMappedStick
    {
        get => _tiltKeepMappedStick;
        set => SetProperty(ref _tiltKeepMappedStick, value);
    }

    public int MouseStickMask
    {
        get => _mouseStickMask;
        set => SetProperty(ref _mouseStickMask, value);
    }

    public int MouseMotionSpace
    {
        get => _mouseMotionSpace;
        set => SetProperty(ref _mouseMotionSpace, value);
    }

    public double MouseMotionSensitivityX
    {
        get => _mouseMotionSensitivityX;
        set => SetProperty(ref _mouseMotionSensitivityX, value);
    }

    public double MouseMotionSensitivityY
    {
        get => _mouseMotionSensitivityY;
        set => SetProperty(ref _mouseMotionSensitivityY, value);
    }

    public bool MouseMotionInvertX
    {
        get => _mouseMotionInvertX;
        set => SetProperty(ref _mouseMotionInvertX, value);
    }

    public bool MouseMotionInvertY
    {
        get => _mouseMotionInvertY;
        set => SetProperty(ref _mouseMotionInvertY, value);
    }

    public bool TiltMotionMode
    {
        get => MotionMode == MotionOutputMode.Tilt;
        set { if (value) MotionMode = MotionOutputMode.Tilt; }
    }
    public bool CanRecenterMotion => IsMotionRunning && NeedsGripCenter;
    public string MouseMotionDeltaText => StickPreviewSnapshot.State == MotionRuntimeState.Running && StickPreviewSnapshot.MouseMotionMode
        ? $"ΔX {StickPreviewSnapshot.MouseDeltaX} / ΔY {StickPreviewSnapshot.MouseDeltaY}"
        : "—";

    public bool TiltRightStick
    {
        get => _tiltRightStick;
        set { if (SetProperty(ref _tiltRightStick, value)) { OnPropertyChanged(nameof(TiltLeftStick)); OnPropertyChanged(nameof(TiltPreviewX)); OnPropertyChanged(nameof(TiltPreviewY)); } }
    }

    public bool TiltHorizontalEnabled
    {
        get => _tiltHorizontalEnabled;
        set => SetProperty(ref _tiltHorizontalEnabled, value);
    }

    public bool TiltVerticalEnabled
    {
        get => _tiltVerticalEnabled;
        set => SetProperty(ref _tiltVerticalEnabled, value);
    }

    public bool TiltHorizontalInverted
    {
        get => _tiltHorizontalInverted;
        set => SetProperty(ref _tiltHorizontalInverted, value);
    }

    public bool TiltVerticalInverted
    {
        get => _tiltVerticalInverted;
        set => SetProperty(ref _tiltVerticalInverted, value);
    }

    public double VerticalFullScaleDegrees
    {
        get => _verticalFullScaleDegrees;
        set => SetProperty(ref _verticalFullScaleDegrees, value);
    }

    public double VerticalDeadzoneDegrees
    {
        get => _verticalDeadzoneDegrees;
        set => SetProperty(ref _verticalDeadzoneDegrees, value);
    }

    public bool VerticalMidRangeBoostEnabled
    {
        get => _verticalMidRangeBoostEnabled;
        set => SetProperty(ref _verticalMidRangeBoostEnabled, value);
    }

    public double VerticalMidRangeBoostStartDegrees
    {
        get => _verticalMidRangeBoostStartDegrees;
        set => SetProperty(ref _verticalMidRangeBoostStartDegrees, value);
    }

    public double VerticalMidRangeBoostStrength
    {
        get => _verticalMidRangeBoostStrength;
        set => SetProperty(ref _verticalMidRangeBoostStrength, value);
    }

    public bool TiltLeftStick
    {
        get => !TiltRightStick;
        set { if (value) TiltRightStick = false; }
    }
    public double TiltPreviewX => StickPreviewSnapshot.VirtualControllerConnected
        ? 104.0 + 96.0 * ((StickPreviewSnapshot.MotionOverrideEnabled ? StickPreviewSnapshot.TiltRightStick : TiltRightStick) ? StickPreviewSnapshot.AppliedRx : StickPreviewSnapshot.AppliedLx) / 32768.0
        : 104.0;
    public double TiltPreviewY => StickPreviewSnapshot.VirtualControllerConnected
        ? 104.0 - 96.0 * ((StickPreviewSnapshot.MotionOverrideEnabled ? StickPreviewSnapshot.TiltRightStick : TiltRightStick) ? StickPreviewSnapshot.AppliedRy : StickPreviewSnapshot.AppliedLy) / 32768.0
        : 104.0;
    public string TiltAngleText => StickPreviewSnapshot.VirtualControllerConnected && StickPreviewSnapshot.MotionOverrideEnabled
        ? $"X {StickPreviewSnapshot.ControlAngleDegrees:F2}° / Y {StickPreviewSnapshot.VerticalAngleDegrees:F2}°"
        : "—";
    public string TiltActiveAxesText => !StickPreviewSnapshot.VirtualControllerConnected || !StickPreviewSnapshot.MotionOverrideEnabled ? "—" :
        string.Join(" + ", new[] {
            StickPreviewSnapshot.TiltHorizontalEnabled ? (StickPreviewSnapshot.TiltRightStick ? "RX" : "LX") : "",
            StickPreviewSnapshot.TiltVerticalEnabled ? (StickPreviewSnapshot.TiltRightStick ? "RY" : "LY") : ""
        }.Where(axis => axis.Length > 0));
    public string TiltTargetText => StickPreviewSnapshot.VirtualControllerConnected
        ? $"LX {StickPreviewSnapshot.TargetLx} / LY {StickPreviewSnapshot.TargetLy} / RX {StickPreviewSnapshot.TargetRx} / RY {StickPreviewSnapshot.TargetRy}"
        : "—";
    public string TiltAppliedText => StickPreviewSnapshot.VirtualControllerConnected
        ? $"LX {StickPreviewSnapshot.AppliedLx} / LY {StickPreviewSnapshot.AppliedLy} / RX {StickPreviewSnapshot.AppliedRx} / RY {StickPreviewSnapshot.AppliedRy}"
        : "—";

    public double FullScaleDegrees
    {
        get => _fullScaleDegrees;
        set => SetProperty(ref _fullScaleDegrees, value);
    }

    public double DeadzoneDegrees
    {
        get => _deadzoneDegrees;
        set => SetProperty(ref _deadzoneDegrees, value);
    }

    public double FilterTauSeconds
    {
        get => _filterTauSeconds;
        set => SetProperty(ref _filterTauSeconds, value);
    }

    public double GyroCountsPerDps
    {
        get => _gyroCountsPerDps;
        set => SetProperty(ref _gyroCountsPerDps, value);
    }

    public bool VelocityLeadEnabled
    {
        get => _velocityLeadEnabled;
        set => SetProperty(ref _velocityLeadEnabled, value);
    }

    public double VelocityLeadTimeSeconds
    {
        get => _velocityLeadTimeSeconds;
        set => SetProperty(ref _velocityLeadTimeSeconds, value);
    }

    public double VelocityLeadMaximumDegrees
    {
        get => _velocityLeadMaximumDegrees;
        set => SetProperty(ref _velocityLeadMaximumDegrees, value);
    }

    public bool MidRangeBoostEnabled
    {
        get => _midRangeBoostEnabled;
        set => SetProperty(ref _midRangeBoostEnabled, value);
    }

    public double MidRangeBoostStartDegrees
    {
        get => _midRangeBoostStartDegrees;
        set => SetProperty(ref _midRangeBoostStartDegrees, value);
    }

    public double MidRangeBoostStrength
    {
        get => _midRangeBoostStrength;
        set => SetProperty(ref _midRangeBoostStrength, value);
    }

    public int WirelessMotionRateHz => _wirelessMotionRateHz;

    public int WirelessSpecialRateHz => _wirelessSpecialRateHz;

    public int WirelessEp0BudgetHz => WirelessReportRatePolicy.TotalBudgetHz;
    public bool MotionInputEnabled => _snapshot.MotionInputEnabled;
    public bool IsMotionCommandInFlight => Volatile.Read(ref _motionCommandInFlightCount) > 0;
    public bool HasSavedMotionCalibration => _snapshot.HasSavedMotionCalibration;
    public string MotionCalibrationBranch => _snapshot.MotionCalibrationBranch switch
    {
        "Wired/有线" => B4L("Loc.B4.Connection.Wired", "有线"),
        "Wireless/2.4G" => B4L("Loc.B4.Connection.Wireless", "2.4G"),
        _ => _snapshot.MotionCalibrationBranch
    };
    public bool IsWirelessConnection => _snapshot.IsWirelessDevice;
    public string? OpenedDeviceInstanceId => _snapshot.OpenedDeviceInstanceId;
    public bool WirelessHardwareCalibrationProductEligible => _snapshot.WirelessHardwareCalibrationProductEligible;
    public WirelessHardwareCalibrationRuntimeState WirelessHardwareCalibrationState => _snapshot.WirelessHardwareCalibrationState;
    public bool WiredHardwareCalibrationProductEligible => _snapshot.WiredHardwareCalibrationProductEligible;
    public WiredHardwareCalibrationRuntimeState WiredHardwareCalibrationState => _snapshot.WiredHardwareCalibrationState;
    public string WirelessHardwareCalibrationStatusText => _snapshot.WirelessHardwareCalibrationState switch
    {
        WirelessHardwareCalibrationRuntimeState.Absent => B4L("Loc.B4.Status.Hardware.Wireless.Absent", "当前 2.4G 设备尚未完成硬件校准"),
        WirelessHardwareCalibrationRuntimeState.Legacy when
            _snapshot.WirelessHardwareCalibrationOrigin == WirelessHardwareCalibrationOrigin.ExternalPoseMeans
                => B4L("Loc.B4.Status.Hardware.Wireless.ExternalLegacy", "检测到工程/外部硬件校准，不属于正式用户校准，请重新校准"),
        WirelessHardwareCalibrationRuntimeState.Legacy => B4L("Loc.B4.Status.Hardware.Legacy", "检测到旧版硬件校准，请重新执行当前校准"),
        WirelessHardwareCalibrationRuntimeState.Capturing => B4L("Loc.B4.Status.Hardware.Wireless.Capturing", "正在校准当前 2.4G 设备"),
        WirelessHardwareCalibrationRuntimeState.PendingRestart => B4L("Loc.B4.Status.Hardware.PendingRestart", "校准已保存，重新打开程序后生效"),
        WirelessHardwareCalibrationRuntimeState.Loaded when _snapshot.WirelessHardwareCalibrationProductEligible => B4L("Loc.B4.Status.Hardware.Wireless.Loaded", "当前 2.4G 设备硬件校准已加载"),
        WirelessHardwareCalibrationRuntimeState.Blocked => B4L("Loc.B4.Status.Hardware.Blocked", "硬件校准数据不可用，已进入保护状态"),
        _ => B4L("Loc.B4.Status.Hardware.Wireless.NotRequired", "当前连接不需要 2.4G 硬件校准")
    };
    public Visibility WirelessAllocationVisibility => IsWirelessConnection
        ? Visibility.Visible
        : Visibility.Collapsed;
    public Visibility HardwareCalibrationVisibility => IsP0URuntimeDevicePresent
        ? Visibility.Visible
        : Visibility.Collapsed;
    public bool HardwareCalibrationProductEligible => IsWirelessConnection
        ? _snapshot.WirelessHardwareCalibrationProductEligible
        : _snapshot.WiredHardwareCalibrationProductEligible;
    public bool HardwareCalibrationPendingRestart => IsWirelessConnection
        ? _snapshot.WirelessHardwareCalibrationState == WirelessHardwareCalibrationRuntimeState.PendingRestart
        : _snapshot.WiredHardwareCalibrationState == WiredHardwareCalibrationRuntimeState.PendingRestart;
    public bool HardwareCalibrationBlocked => IsWirelessConnection
        ? _snapshot.WirelessHardwareCalibrationState == WirelessHardwareCalibrationRuntimeState.Blocked
        : _snapshot.WiredHardwareCalibrationState == WiredHardwareCalibrationRuntimeState.Blocked;
    public bool HardwareCalibrationHasExistingData => IsWirelessConnection
        ? _snapshot.WirelessHardwareCalibrationState is WirelessHardwareCalibrationRuntimeState.Loaded or WirelessHardwareCalibrationRuntimeState.Legacy
        : _snapshot.WiredHardwareCalibrationState is WiredHardwareCalibrationRuntimeState.Loaded or WiredHardwareCalibrationRuntimeState.Legacy;
    public string HardwareCalibrationSectionTitle => IsWirelessConnection
        ? B4L("Loc.B4.Hardware.Section.Wireless", "2.4G 手柄硬件校准")
        : B4L("Loc.B4.Hardware.Section.Wired", "有线手柄硬件校准");
    public string HardwareCalibrationActionText => IsWirelessConnection
        ? B4L("Loc.B4.Hardware.Action.Wireless", "校准 2.4G 手柄三轴硬件")
        : B4L("Loc.B4.Hardware.Action.Wired", "校准有线手柄三轴硬件");
    public string HardwareCalibrationStatusText => IsWirelessConnection
        ? WirelessHardwareCalibrationStatusText
        : _snapshot.WiredHardwareCalibrationState switch
        {
            WiredHardwareCalibrationRuntimeState.Absent => B4L("Loc.B4.Status.Hardware.Wired.Absent", "当前有线设备尚未完成硬件校准"),
            WiredHardwareCalibrationRuntimeState.Legacy => B4L("Loc.B4.Status.Hardware.Legacy", "检测到旧版硬件校准，请重新执行当前校准"),
            WiredHardwareCalibrationRuntimeState.Capturing => B4L("Loc.B4.Status.Hardware.Wired.Capturing", "正在校准当前有线设备"),
            WiredHardwareCalibrationRuntimeState.PendingRestart => B4L("Loc.B4.Status.Hardware.PendingRestart", "校准已保存，重新打开程序后生效"),
            WiredHardwareCalibrationRuntimeState.Loaded when _snapshot.WiredHardwareCalibrationProductEligible => B4L("Loc.B4.Status.Hardware.Wired.Loaded", "当前有线设备硬件校准已加载"),
            WiredHardwareCalibrationRuntimeState.Blocked => B4L("Loc.B4.Status.Hardware.Blocked", "硬件校准数据不可用，已进入保护状态"),
            _ => B4L("Loc.B4.Status.Hardware.Wired.MissingFormal", "当前连接尚未建立正式硬件校准")
        };
    public string MotionInputToggleText => MotionInputEnabled
        ? B4L("Loc.B4.Motion.Toggle.Disable", "停止体感")
        : B4L("Loc.B4.Motion.Toggle.Enable", "启用体感");
    public string MotionInputStatusText => MotionInputEnabled
        ? IsMotionRunning
            ? B4L("Loc.B4.Motion.Status.Running", "六轴已启用，体感转向正在运行")
            : IsEp83Ready
                ? HasSavedMotionCalibration
                    ? B4L("Loc.B4.Motion.Status.ApplyingSaved", "六轴数据已就绪，正在应用已保存校准")
                    : B4L("Loc.B4.Motion.Status.WaitFirstCalibration", "六轴采集已启用，等待静止校准")
                : B4L("Loc.B4.Motion.Status.WaitSamples", "正在等待有效六轴样本…")
        : HasSavedMotionCalibration
            ? B4L("Loc.R4.Grip.Ready", "已校准 · 六轴未开启，请自然握持后开启")
        : IsWirelessConnection
            ? B4L("Loc.B4.Motion.Status.DisabledWireless", "六轴未启用；M / M1 / M2 使用完整 330Hz")
            : B4L("Loc.B4.Motion.Status.Disabled", "六轴未启用");
    public string WirelessAllocationSummary => MotionInputEnabled
        ? B4LF("Loc.B4.Motion.Allocation.Enabled", $"目标：六轴 {WirelessMotionRateHz}Hz，M / M1 / M2 {WirelessSpecialRateHz}Hz，总计 330Hz")
        : B4L("Loc.B4.Motion.Allocation.Disabled", "六轴 0Hz，M / M1 / M2 330Hz");
    public bool CanCalibrateMotion =>
        !IsMotionCommandInFlight &&
        IsP0URuntimeDevicePresent &&
        _snapshot.DriverOpen &&
        HardwareCalibrationProductEligible &&
        _snapshot.State is not MotionRuntimeState.Calibrating and not MotionRuntimeState.Stopping;
    public bool CanToggleMotionInputUi =>
        !IsMotionCommandInFlight &&
        IsP0URuntimeDevicePresent &&
        _snapshot.State is not MotionRuntimeState.Calibrating and not MotionRuntimeState.Stopping;
    public bool CanEditMotionParameters =>
        !IsMotionCommandInFlight &&
        !MotionInputEnabled &&
        !IsMotionRunning &&
        !IsMotionCalibrating;
    public bool CanCommitEngineeringProfile =>
        !IsMotionCommandInFlight &&
        IsP0URuntimeDevicePresent &&
        _snapshot.DriverOpen &&
        !MotionInputEnabled &&
        !IsMotionRunning &&
        !IsMotionCalibrating &&
        _snapshot.State is not MotionRuntimeState.Stopping;

    public AppPage SelectedPage
    {
        get => _selectedPage;
        private set
        {
            if (!SetProperty(ref _selectedPage, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsOverviewPage));
            OnPropertyChanged(nameof(IsMotionPage));
            OnPropertyChanged(nameof(IsVibrationPage));
            OnPropertyChanged(nameof(IsInputMappingPage));
            OnPropertyChanged(nameof(IsProfilesPage));
            OnPropertyChanged(nameof(IsDiagnosticsPage));
            OnPropertyChanged(nameof(IsSettingsPage));
            OnPropertyChanged(nameof(CurrentPageTitle));
            OnPropertyChanged(nameof(CurrentPageSubtitle));
            OnPropertyChanged(nameof(HeaderActionsVisibility));
        }
    }

    public bool IsOverviewPage => SelectedPage == AppPage.Overview;
    public bool IsVibrationPage => SelectedPage == AppPage.Vibration;
    public bool IsMotionPage => SelectedPage == AppPage.Motion;
    public bool IsInputMappingPage => SelectedPage == AppPage.InputMapping;
    public bool IsProfilesPage => SelectedPage == AppPage.Profiles;
    public bool IsDiagnosticsPage => SelectedPage == AppPage.Diagnostics;
    public bool IsSettingsPage => SelectedPage == AppPage.Settings;

    public string CurrentPageTitle => SelectedPage switch
    {
        AppPage.Vibration => B4L("Loc.Rumble.Title", "震动调校"),
        AppPage.Overview => B4L("Loc.B4.Page.Overview.Title", "设备概览"),
        AppPage.Motion => B4L("Loc.B4.Page.Motion.Title", "体感控制"),
        AppPage.InputMapping => LocalizationService.GetText("Loc.B3.Page.InputMapping.Title", "按键与宏"),
        AppPage.Profiles => LocalizationService.GetText("Loc.B3.Page.Profiles.Title", "配置文件"),
        AppPage.Diagnostics => B4L("Loc.B4.Page.Diagnostics.Title", "设备诊断"),
        AppPage.Settings => B4L("Loc.B4.Page.Settings.Title", "程序设置"),
        _ => "PadLab"
    };

    public string CurrentPageSubtitle => SelectedPage switch
    {
        AppPage.Vibration => B4L("Loc.Rumble.Subtitle", "调整游戏震动与操作反馈"),
        AppPage.Overview => B4L("Loc.B4.Page.Overview.Subtitle", "查看设备预览和当前连接状态"),
        AppPage.Motion => B4L("Loc.B4.Page.Motion.Subtitle", "调整统一低延迟赛车转向参数"),
        AppPage.InputMapping => string.Empty,
        AppPage.Profiles => LocalizationService.GetText("Loc.B3.Page.Profiles.Subtitle", "管理配置、软件关联与快捷切换"),
        AppPage.Diagnostics => B4L("Loc.B4.Page.Diagnostics.Subtitle", "检查WinUSB、自动后端、运动源、ViGEm、震动与融合链路"),
        AppPage.Settings => B4L("Loc.B4.Page.Settings.Subtitle", "管理后台、用户态核心和设备模式设置"),
        _ => string.Empty
    };

    public void RefreshLocalizedPresentation()
    {
        // Presentation-only notifications. No runtime/device/profile/persistence action is performed here.
        foreach (string propertyName in B4LocalizedPropertyNames)
        {
            OnPropertyChanged(propertyName);
        }
        foreach (CloseBehaviorOption option in CloseBehaviorOptions)
        {
            option.RefreshLocalizedPresentation();
        }
        OnPropertyChanged(nameof(SelectedCloseBehaviorDescription));
        OnPropertyChanged(nameof(UiSettingsStatusText));
        InputMapping.RefreshLocalizedText();
    }

    public Visibility HeaderActionsVisibility => IsOverviewPage || IsVibrationPage ? Visibility.Collapsed : Visibility.Visible;

    public bool IsServiceConnected => _serviceConnected;
    public bool IsDriverOpen => _snapshot.DriverOpen;
    public bool IsPhysicalDevicePresent => _driverDevices.Count > 0;
    public bool IsP0URuntimeDevicePresent => _serviceConnected && _snapshot.DevicePresent;
    public bool CanEditInputMapping => _snapshot.DevicePresent || IsOfficialMode;
    public bool CanRecordMacroInput =>
        IsP0URuntimeDevicePresent &&
        _snapshot.DriverOpen &&
        _snapshot.Ep81Ready;
    public bool IsEp83Ready => _snapshot.Ep83Ready;
    public bool IsEp81Ready => _snapshot.Ep81Ready;
    public bool IsMotionRunning => _snapshot.State == MotionRuntimeState.Running;
    public bool IsMotionCalibrating => _snapshot.State == MotionRuntimeState.Calibrating;
    public bool IsInputPathReady => _snapshot.Ep81Ready && (!MotionInputEnabled || _snapshot.Ep83Ready);
    public bool CanEnableMotion => CanEnable();
    public string InputPathStatusText
    {
        get
        {
            if (IsOfficialMode)
            {
                return B4L("Loc.B4.InputPath.Official", "官方 xusb22 输入链已接管；P0U 体感链未启动");
            }
            if (!_snapshot.DriverOpen)
            {
                return B4L("Loc.B4.InputPath.WaitWinUsb", "等待 D10 以 WinUSB 模式连接");
            }
            if (!_snapshot.Ep81Ready)
            {
                return B4L("Loc.B4.InputPath.WaitEp81", "WinUSB 已打开，正在等待 EP81 普通输入报告");
            }
            if (!MotionInputEnabled)
            {
                return IsWirelessConnection
                    ? B4L("Loc.B4.InputPath.Ep81ReadyWirelessOff", "EP81 普通输入与 M / M1 / M2 已就绪；六轴当前关闭")
                    : B4L("Loc.B4.InputPath.Ep81ReadyOff", "EP81 普通输入已就绪；六轴当前关闭");
            }
            if (!_snapshot.Ep83Ready)
            {
                return B4LF("Loc.B4.InputPath.WaitMotionSource", $"EP81 已就绪，正在等待 {_snapshot.MotionSource} 有效六轴样本");
            }
            return _snapshot.RequiresRecalibration
                ? B4LF("Loc.B4.InputPath.NoSavedCalibration", $"EP81/{_snapshot.MotionSource} 已就绪；当前 {MotionCalibrationBranch} 尚无保存校准")
                : B4LF("Loc.B4.InputPath.ReadyWithCalibration", $"EP81 普通输入与 {_snapshot.MotionSource} 六轴均已就绪；已有 {MotionCalibrationBranch} 校准");
        }
    }
    public string ServiceConnectionText => IsOfficialMode
        ? B4L("Loc.B4.Service.OfficialNoService", "官方模式，无需 P0U 后台")
        : _serviceConnected ? B4L("Loc.B4.Service.Online", "后台在线") : B4L("Loc.B4.Service.Offline", "后台未连接");
    public string BackendText => IsOfficialMode
        ? B4L("Loc.B4.Backend.Official", "Windows xusb22 官方后端")
        : string.IsNullOrWhiteSpace(_backendName) ? "—" : _backendName;
    public string ConnectionMethodText
    {
        get
        {
            if (IsOfficialMode)
            {
                return B4L("Loc.B4.DriverMode.Official", "官方 xusb22");
            }

            if (string.IsNullOrWhiteSpace(_snapshot.ConnectionKind))
            {
                return B4L("Loc.B4.DriverMode.WaitDetect", "P0U WinUSB / 等待识别");
            }

            if (_snapshot.ConnectionKind.Equals("USB有线 / EP83", StringComparison.Ordinal))
            {
                return B4L("Loc.B4.Connection.Method.Wired", "USB有线 / EP83");
            }

            if (_snapshot.ConnectionKind.Equals("2.4G V0.5ae / C0-5A+C0-5C", StringComparison.Ordinal))
            {
                return B4L("Loc.B4.Connection.Method.Wireless", "2.4G V0.5ae / C0-5A+C0-5C");
            }

            return _snapshot.ConnectionKind;
        }
    }
    public string ServiceStartedText => _serviceStartedAt == default
        ? "—"
        : _serviceStartedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
    public string ServiceUptimeText
    {
        get
        {
            if (!_serviceConnected || _serviceStartedAt == default)
            {
                return "—";
            }

            var uptime = DateTimeOffset.Now - _serviceStartedAt;
            if (uptime < TimeSpan.Zero)
            {
                uptime = TimeSpan.Zero;
            }

            string clock = uptime.ToString(@"hh\:mm\:ss");
            return uptime.TotalDays >= 1
                ? B4LF("Loc.B4.Service.UptimeDays", $"{(int)uptime.TotalDays} 天 {clock}")
                : clock;
        }
    }
    public string LogPathText => string.IsNullOrWhiteSpace(_logPath) ? "—" : _logPath;
    public string ProfileMetadataText =>
        B4LF("Loc.B4.Profile.Metadata", $"ID {_profile.Id.ToString("N")[..8]} · 修改于 {_profile.ModifiedAt.LocalDateTime:yyyy-MM-dd HH:mm}");
    public string RuntimeStateText => IsOfficialMode
        ? B4L("Loc.B4.Runtime.Official", "Windows 官方模式")
        : _snapshot.State switch
        {
            MotionRuntimeState.Disconnected => B4L("Loc.B4.Runtime.Disconnected", "未连接"),
            MotionRuntimeState.Connected when !MotionInputEnabled => B4L("Loc.B4.Runtime.ConnectedOff", "已连接，六轴未启用"),
            MotionRuntimeState.Connected when !_snapshot.Ep83Ready => B4L("Loc.B4.Runtime.Starting", "正在启动六轴…"),
            MotionRuntimeState.Connected => HasSavedMotionCalibration
                ? B4L("Loc.B4.Runtime.ApplySaved", "已连接，等待应用已保存校准")
                : B4L("Loc.B4.Runtime.WaitFirst", "已连接，等待首次静止标定"),
            MotionRuntimeState.Calibrating => B4L("Loc.B4.Runtime.Calibrating", "正在静止标定"),
            MotionRuntimeState.Running => B4L("Loc.B4.Runtime.Running", "六轴已启用，体感运行中"),
            MotionRuntimeState.Stopping => B4L("Loc.B4.Runtime.Stopping", "正在停止"),
            MotionRuntimeState.Faulted => B4L("Loc.B4.Runtime.Faulted", "故障，覆盖已停止"),
            _ => _snapshot.State.ToString()
        };

    public bool IsOfficialMode => _snapshot.DriverMode.Equals("xusb22", StringComparison.OrdinalIgnoreCase);
    public string DriverStatusText => IsOfficialMode
        ? B4L("Loc.B4.Driver.Status.Official", "Windows 官方 xusb22 正在管理实体手柄")
        : _snapshot.DriverOpen
            ? B4L("Loc.B4.Driver.Status.WinUsbOpen", "WinUSB 设备句柄已打开")
            : B4L("Loc.B4.Driver.Status.NotHeld", "P0U 当前未持有 WinUSB 设备");
    public string DeviceStatusText => IsOfficialMode
        ? B4L("Loc.B4.Device.Status.Official", "D10 已连接，当前为 Windows 官方模式")
        : IsP0URuntimeDevicePresent
            ? B4LF("Loc.B4.Device.Status.P0U", $"D10 {ConnectionKindDisplay} 已连接并由 P0U 接管")
            : IsPhysicalDevicePresent
                ? B4L("Loc.B4.Device.Status.PhysicalOnly", "D10 实体连接存在，但当前 P0U Runtime 未接管")
                : B4L("Loc.B4.Device.Status.None", "未检测到 D10 实体连接");
    public string DriverModeText => IsOfficialMode
        ? B4L("Loc.B4.DriverMode.Native", "xusb22（Windows 官方模式）")
        : IsP0URuntimeDevicePresent
            ? B4L("Loc.B4.DriverMode.P0U", "WinUSB（PadLab 模式）")
            : string.IsNullOrWhiteSpace(_snapshot.DriverMode)
                ? B4L("Loc.B4.Common.NotDetected", "未检测到")
                : _snapshot.DriverMode;
    public string VirtualControllerStatusText => _snapshot.VirtualControllerConnected
        ? B4L("Loc.B4.Virtual.Connected", "ViGEm Xbox 360 已连接")
        : B4L("Loc.B4.Virtual.NotCreated", "虚拟手柄未创建");
    public string RumbleBridgeStatusText => _snapshot.RumbleBridgeActive
        ? B4LF("Loc.B4.Rumble.Enabled", $"已启用；电机 {_snapshot.RumbleLargeMotor}/{_snapshot.RumbleSmallMotor}；写入 {_snapshot.RumbleWriteCount:N0}，错误 {_snapshot.RumbleWriteErrorCount:N0}")
        : B4L("Loc.B4.Common.Disabled", "未启用");
    public string FirmwareShortcutStatusText => IsOfficialMode
        ? B4L("Loc.B4.Shortcut.Official", "官方模式：由手柄固件直接处理")
        : _snapshot.FirmwareShortcutsPreserved
            ? B4L("Loc.B4.Shortcut.Preserved", "已保留（由手柄固件处理）")
            : IsP0URuntimeDevicePresent
                ? B4L("Loc.B4.Shortcut.WaitEp81", "等待 EP81 输入链启动")
                : B4L("Loc.B4.Shortcut.Unavailable", "P0U 未连接时不可用");
    public string HotplugStatusText => _snapshot.RequiresRecalibration
        ? B4LF("Loc.B4.Hotplug.NoSaved", $"当前连接分支尚无保存校准；重连 {_snapshot.ReconnectCount:N0} 次；看门狗归零 {_snapshot.WatchdogNeutralizations:N0} 次")
        : B4LF("Loc.B4.Hotplug.Persisted", $"校准已持久化，热插拔无需重新标定；重连 {_snapshot.ReconnectCount:N0} 次；看门狗归零 {_snapshot.WatchdogNeutralizations:N0} 次");
    public string Ep83StatusText => _snapshot.Ep83Ready ? B4L("Loc.B4.Common.Ready", "已就绪") : B4L("Loc.B4.Common.NotReady", "未就绪");
    public string Ep81StatusText => _snapshot.Ep81Ready ? B4L("Loc.B4.Common.Ready", "已就绪") : B4L("Loc.B4.Common.NotReady", "未就绪");
    public string OpenedDevicePath => _snapshot.OpenedDevicePath ?? "—";

    public string CalibrationText => !MotionInputEnabled
        ? HasSavedMotionCalibration
            ? B4LF("Loc.B4.Calibration.DisabledSaved", $"六轴未启用；{MotionCalibrationBranch} 校准已保存")
            : B4LF("Loc.B4.Calibration.DisabledMissing", $"六轴未启用；{MotionCalibrationBranch} 尚未校准")
        : _snapshot.State == MotionRuntimeState.Calibrating
            ? B4LF("Loc.B4.Calibration.Progress", $"{_snapshot.CalibrationProgress:P0}，有效样本 {_snapshot.CalibrationSamples}")
            : _snapshot.CalibrationSamples > 0
                ? B4LF("Loc.B4.Calibration.Complete", $"完成：Center={_snapshot.CenterAngleDegrees:F2}°，GZ Bias={_snapshot.GyroBiasGz:F2}")
                : B4L("Loc.B4.Calibration.None", "未标定");

    public string FilteredAngleText => $"{StickPreviewSnapshot.FilteredAngleDegrees,8:F2}°";
    public string VelocityLeadGateText => StickPreviewSnapshot.VelocityLeadGateActive
        ? B4L("Loc.R6.Diagnostics.State.Active", "活跃")
        : B4L("Loc.R6.Diagnostics.State.Idle", "空闲");
    public string VelocityLeadAngleText => $"{StickPreviewSnapshot.VelocityLeadAngleDegrees,8:F2}°";
    public string ControlAngleText => $"{StickPreviewSnapshot.ControlAngleDegrees,8:F2}°";
    public string SteeringCurveText =>
        $"{StickPreviewSnapshot.SteeringCurveName}: {StickPreviewSnapshot.SteeringLinearNormalized:P1} " +
        $"{StickPreviewSnapshot.SteeringCurveBoost:+0.0%;-0.0%;+0.0%} → {StickPreviewSnapshot.SteeringNormalized:P1}";
    public string GyroRateText => $"{StickPreviewSnapshot.GyroRateDegreesPerSecond,8:F2}°/s";
    public string AccelMagnitudeText => $"{StickPreviewSnapshot.AccelMagnitudeG:F3} g";
    public string SampleDeltaText => $"{StickPreviewSnapshot.RawDeltaTimeSeconds * 1000.0:F1} → {StickPreviewSnapshot.UsedDeltaTimeSeconds * 1000.0:F1} ms";
    public string MotionConsumerEvidenceText => B4LF(
        "Loc.B4.Diagnostics.MotionConsumer",
        $"跨度 {_snapshot.LastMotionSourceSequenceGap}（累计缺口 {_snapshot.MotionSourceSamplesOverwrittenBeforeFusion:N0}）；年龄 {StickPreviewSnapshot.LastMotionConsumerSourceAgeMilliseconds:F2} ms；间隔 {StickPreviewSnapshot.LastMotionConsumerIntervalMilliseconds:F2} ms；FIFO {_snapshot.MotionConsumerQueueDepth}/{_snapshot.MotionConsumerQueueHighWatermark}，最大批次 {_snapshot.MotionConsumerQueueMaxBatchSize}；唤醒/批次 {_snapshot.MotionConsumerQueueWakeups:N0}/{_snapshot.MotionConsumerQueueBatches:N0}");
    public string MotionAxisEvidenceText => B4LF(
        "Loc.B4.Diagnostics.MotionAxis",
        $"g={StickPreviewSnapshot.MotionAxG:+0.000;-0.000;0.000}/{StickPreviewSnapshot.MotionAyG:+0.000;-0.000;0.000}/{StickPreviewSnapshot.MotionAzG:+0.000;-0.000;0.000}；投影/平面/俯仰={StickPreviewSnapshot.MotionProjectedAngleRawDegrees:F1}/{StickPreviewSnapshot.MotionPlanarAxAzAngleDegrees:F1}/{StickPreviewSnapshot.MotionPitchAngleDegrees:F1}°");
    public string TargetLxText => StickPreviewSnapshot.TargetLx.ToString("N0");
    public string AppliedLxText => StickPreviewSnapshot.AppliedLx.ToString("N0");
    public string SuccessCountText => _snapshot.SuccessCount.ToString("N0");
    public string TimeoutCountText => _snapshot.TimeoutCount.ToString("N0");
    public string HeartbeatGapText => $"{_snapshot.LastHeartbeatGapMilliseconds:F1} / {_snapshot.MaximumHeartbeatGapMilliseconds:F1} ms";
    public string HeartbeatCountText => B4LF("Loc.B4.Diagnostics.Heartbeat", $"{_snapshot.HeartbeatCount:N0}（目标 {_snapshot.TargetSendCount:N0} / 保活 {_snapshot.KeepAliveCount:N0} / 延迟 {_snapshot.LateHeartbeatCount:N0}）");
    public string OutputModeText => _snapshot.LastOutputKind switch
    {
        "EP81 physical passthrough" => B4L("Loc.R6.Diagnostics.Output.PhysicalPassthrough", "EP81 实体输入直通"),
        string value when value.StartsWith("EP81 + ", StringComparison.Ordinal) && value.EndsWith(" motion tilt", StringComparison.Ordinal) =>
            B4LF("Loc.R2.Tilt.OutputMode", $"EP81 + {value[7..^12]} 倾斜体感"),
        _ => _snapshot.LastOutputKind
    };
    public string OutputQueueText => B4LF("Loc.B4.Diagnostics.OutputQueue", $"提交 {_snapshot.OutputSubmissionCount:N0}；EP81 {_snapshot.Ep81ReportCount:N0}；EP83 {_snapshot.Ep83ReportCount:N0}");
    public string TrajectoryText => B4LF(
        "Loc.R6.Diagnostics.Trajectory.Format",
        $"{LocalizeTrajectoryState(StickPreviewSnapshot.TrajectoryState)}；残差={StickPreviewSnapshot.TrajectoryResidualDps:F1}°/s；保持/确认/拒绝={_snapshot.TrajectoryHeldSamples:N0}/{_snapshot.TrajectoryConfirmedSamples:N0}/{_snapshot.TrajectoryRejectedSamples:N0}");
    public string VibrationText => B4LF("Loc.R6.Diagnostics.Vibration", $"RMS={StickPreviewSnapshot.VibrationRmsDps:F1}°/s，强度={StickPreviewSnapshot.VibrationStrength:P0}，增益={StickPreviewSnapshot.BaseVibrationGain:F2}/{StickPreviewSnapshot.LeadVibrationGain:F2}");
    private static string LocalizeTrajectoryState(string state) => state switch
    {
        "HardReject" => B4L("Loc.R6.Diagnostics.Trajectory.HardReject", "强拒绝"),
        "PreviousRejected+HardReject" => B4L("Loc.R6.Diagnostics.Trajectory.PreviousRejectedHardReject", "前帧拒绝 + 强拒绝"),
        "ConfirmedFromSecondFrame" => B4L("Loc.R6.Diagnostics.Trajectory.ConfirmedFromSecondFrame", "第二帧确认"),
        "Accepted" => B4L("Loc.R6.Diagnostics.Trajectory.Accepted", "已接受"),
        "PreviousRejected+Accepted" => B4L("Loc.R6.Diagnostics.Trajectory.PreviousRejectedAccepted", "前帧拒绝 + 已接受"),
        "HoldForNextFrame" => B4L("Loc.R6.Diagnostics.Trajectory.HoldForNextFrame", "等待下一帧"),
        "PreviousRejected+Hold" => B4L("Loc.R6.Diagnostics.Trajectory.PreviousRejectedHold", "前帧拒绝 + 等待"),
        _ => state
    };

    public string TargetAgeText => $"{StickPreviewSnapshot.LastTargetAgeMilliseconds:F1} ms";
    public string RejectedAccelText => _snapshot.RejectedAccelSamples.ToString("N0");
    public string RejectedGyroText => _snapshot.RejectedGyroSamples.ToString("N0");
    public string ClampedDeltaText => _snapshot.ClampedDeltaSamples.ToString("N0");
    public string LastDiagnosticText => _snapshot.LastDiagnosticReason ?? B4L("Loc.B4.Common.None", "无");
    public string DiagnosticCsvText => string.IsNullOrWhiteSpace(_snapshot.DiagnosticCsvPath)
        ? B4L("Loc.B4.Diagnostics.BufferHint", "诊断缓冲随运行持续更新；可随时导出快照 ZIP。")
        : _snapshot.DiagnosticCsvPath;
    public string BlackBoxStateText => _snapshot.BlackBox.LastExportError is not null
        ? B4L("Loc.B4.Diagnostics.ExportFailed", "诊断导出最近一次失败")
        : _snapshot.BlackBox.CaptureActive
            ? B4L("Loc.B4.Diagnostics.Exporting", "正在导出诊断快照")
            : _snapshot.BlackBox.Armed
                ? B4LF("Loc.B4.Diagnostics.Armed", $"诊断缓冲已启用；累计导出 {_snapshot.BlackBox.CaptureCount:N0} 次")
                : B4L("Loc.B4.Diagnostics.NotArmed", "诊断缓冲尚未启用");
    public string BlackBoxBufferText => B4LF("Loc.B4.Diagnostics.BufferStats", $"缓冲帧 {_snapshot.BlackBox.BufferedFrames:N0}；覆盖约 {_snapshot.BlackBox.BufferedSeconds:F1} 秒");
    public string EngineeringDiagnosticsText => !_engineeringDiagnosticsSupported
        ? B4L("Loc.B4.Engineering.Unsupported", "工程全量采集：当前后台不支持（请重启到 Batch11 后台）")
        : _snapshot.BlackBox.EngineeringFullCaptureEnabled
            ? B4L("Loc.B4.Engineering.Enabled", "工程全量采集：已开启；停止时显式提交后台导出")
            : _snapshot.BlackBox.EngineeringFullCapturePendingExport
                ? B4L("Loc.B4.Engineering.Pending", "工程全量采集：已停止；数据等待导出完成或可显式重试")
                : B4L("Loc.B4.Engineering.Disabled", "工程全量采集：关闭（Stable 默认）");
    public string EngineeringDiagnosticsActionText => _snapshot.BlackBox.EngineeringFullCaptureEnabled
        ? B4L("Loc.B4.Engineering.Action.StopExport", "停止并导出工程采集")
        : _snapshot.BlackBox.EngineeringFullCapturePendingExport
            ? B4L("Loc.B4.Engineering.Action.Retry", "重试导出工程采集")
            : B4L("Loc.B4.Engineering.Action.Enable", "开启工程全量采集");
    public string BlackBoxLastTriggerText => _snapshot.BlackBox.LastTriggerReason ?? "—";
    public string BlackBoxExportText => _snapshot.BlackBox.LastExportError ?? _snapshot.BlackBox.LastExportPath ?? "—";
    public string LastError => _guiErrorAuthority.Resolve(_snapshot.LastError, _snapshot.BlockingReason);
    public Visibility ErrorVisibility =>
        _guiErrorAuthority.IsVisible(_snapshot.LastError, _snapshot.BlockingReason)
            ? Visibility.Visible
            : Visibility.Collapsed;
    public Visibility AutoSaveManualRetryVisibility =>
        ErrorVisibility == Visibility.Visible && _guiErrorAuthority.SupportsManualSave(_snapshot.LastError, _snapshot.BlockingReason)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public void DismissLastError()
    {
        if (!_guiErrorAuthority.Dismiss(_snapshot.LastError))
        {
            return;
        }

        OnPropertyChanged(nameof(ErrorVisibility));
        OnPropertyChanged(nameof(AutoSaveManualRetryVisibility));
    }

    public void ReportEngineeringAutoSaveFailure(string detail, LocalizedMessage? presentation = null)
    {
        string rawIdentity = string.IsNullOrWhiteSpace(detail) ? "UNKNOWN" : detail.Trim();
        string rawDetail = string.IsNullOrWhiteSpace(detail)
            ? B4L("Loc.B4.Error.Unknown", "未知错误")
            : detail.Trim();
        _guiErrorAuthority.ApplyLocal(
            LocalErrorOwner.EngineeringAutoSave,
            rawIdentity,
            new LocalizedMessage(
                "Loc.B4.Error.EngineeringAutoSave",
                "自动保存失败：{0}",
                (object?)presentation ?? new UserFacingRawDetail(rawDetail, "Loc.B4.Error.LocalGeneric", "操作未完成；请查看诊断或日志中的原始详情。")),
            supportsManualSave: true);
        OnPropertyChanged(nameof(LastError));
        OnPropertyChanged(nameof(ErrorVisibility));
        OnPropertyChanged(nameof(AutoSaveManualRetryVisibility));
    }

    public void ClearEngineeringWorkspaceSaveError()
    {
        ApplyLocalError(LocalErrorOwner.EngineeringAutoSave, null);
    }

    public string LogText
    {
        get => _logText;
        private set => SetProperty(ref _logText, value);
    }

    public void SetCloseBehaviorFromPrompt(MainWindowCloseBehavior behavior, bool suppressFuturePrompt)
    {
        if (!suppressFuturePrompt)
        {
            return;
        }

        var option = CloseBehaviorOptions.First(item => item.Value == behavior);
        SelectedCloseBehaviorOption = option;
        SuppressClosePrompt = true;
        SaveUiSettings();
    }

    private void SaveUiSettings()
    {
        using IDisposable? writeLease = _fatalWriteGuard.TryEnterWrite();
        if (writeLease is null)
        {
            return;
        }

        try
        {
            var settings = new UiSettings
            {
                CloseBehavior = SelectedCloseBehaviorOption.Value,
                SuppressClosePrompt = SuppressClosePrompt,
                DarkModeEnabled = _uiSettings.DarkModeEnabled
            };
            _uiSettingsStore.Save(settings);
            _uiSettings = settings;
            SetUiSettingsStatus(new LocalizedMessage(
                "Loc.B4.Settings.Saved",
                "界面设置已保存。"));
            OnPropertyChanged(nameof(SavedCloseBehavior));
            OnPropertyChanged(nameof(SavedSuppressClosePrompt));
        }
        catch (Exception ex)
        {
            SetUiSettingsStatus(new LocalizedMessage(
                "Loc.B4.Settings.SaveFailed",
                "保存失败：{0}",
                new UserFacingRawDetail(
                    ex.Message,
                    "Loc.B4.RawDetail.Generic",
                    "详细信息请查看诊断或日志中的原始记录。")));
        }
    }

    public bool TrySetDarkMode(bool enabled)
    {
        using IDisposable? writeLease = _fatalWriteGuard.TryEnterWrite();
        if (writeLease is null)
            return false;

        try
        {
            var settings = new UiSettings
            {
                CloseBehavior = _uiSettings.CloseBehavior,
                SuppressClosePrompt = _uiSettings.SuppressClosePrompt,
                DarkModeEnabled = enabled
            };
            _uiSettingsStore.Save(settings);
            _uiSettings = settings;
            OnPropertyChanged(nameof(DarkModeEnabled));
            SetUiSettingsStatus(new LocalizedMessage("Loc.B4.Settings.Saved", "界面设置已保存。"));
            return true;
        }
        catch (Exception ex)
        {
            SetUiSettingsStatus(new LocalizedMessage(
                "Loc.B4.Settings.SaveFailed",
                "保存失败：{0}",
                new UserFacingRawDetail(ex.Message, "Loc.B4.RawDetail.Generic", "详细信息请查看诊断或日志中的原始记录。")));
            return false;
        }
    }

    public void MarkBlackBoxFromHotKey()
    {
        _ = MarkBlackBoxCoreAsync("ManualHotkey Ctrl+Alt+F8");
    }

    public void ReportBlackBoxHotKeyRegistration(bool success, int errorCode)
    {
        if (success)
        {
            AppendLog("P0U diagnostic snapshot hotkey registered: Ctrl+Alt+F8.");
        }
        else
        {
            AppendLog($"P0U diagnostic snapshot hotkey registration failed: Win32={errorCode}; the UI button is still available.");
        }
    }

public async Task InitializeAsync(CancellationToken applicationLifetime = default)
{
    using var initializationTimeout = CancellationTokenSource.CreateLinkedTokenSource(applicationLifetime);
    initializationTimeout.CancelAfter(TimeSpan.FromSeconds(10));
    CancellationToken initializationToken = initializationTimeout.Token;
    bool refreshGateAcquired = false;
    CancellationTokenSource? refreshOperation = null;
    try
    {
        await _refreshGate.WaitAsync(initializationToken);
        refreshGateAcquired = true;
        refreshOperation = CancellationTokenSource.CreateLinkedTokenSource(initializationToken);
        Volatile.Write(ref _refreshOperationCancellation, refreshOperation);
        CancellationToken runtimeToken = refreshOperation.Token;
        if (IsRuntimeLifecycleBlocked)
        {
            return;
        }

        DriverModeQueryResult mode = await _deviceSetupRoute.QueryCurrentModeAsync(runtimeToken);
        if (IsRuntimeLifecycleBlocked)
        {
            return;
        }
        ApplyDriverInventory(mode);

        if (!mode.DevicePresent && !string.IsNullOrWhiteSpace(mode.Error))
        {
            await StopP0UBackendForNonP0UModeAsync();
            ApplyConnectionError(new InvalidOperationException($"设备识别失败：{mode.Error}"), new LocalizedMessage("Loc.R1.Connection.Detection", "设备识别失败：{0}", RawDetail(mode.Error)));
            return;
        }

        if (!mode.DevicePresent)
        {
            await StopP0UBackendForNonP0UModeAsync();
            ApplyNoDeviceState();
            return;
        }

        if (mode.Ambiguous)
        {
            await StopP0UBackendForNonP0UModeAsync();
            ApplyAmbiguousDriverMode(mode);
            return;
        }

        if (!string.IsNullOrWhiteSpace(mode.InstanceId))
        {
            _selectedDeviceInstanceId = mode.InstanceId;
        }

        if (mode.RequiresDeviceSetup)
        {
            await StopP0UBackendForNonP0UModeAsync();
            ApplyDeviceSetupRequiredState(mode);
            return;
        }

        if (mode.DevicePresent && mode.Service.Equals("xusb22", StringComparison.OrdinalIgnoreCase))
        {
            await StopP0UBackendForNonP0UModeAsync();
            ApplyOfficialModeState(mode);
            return;
        }

        if (mode.DevicePresent &&
            !mode.Service.Equals("WinUSB", StringComparison.OrdinalIgnoreCase))
        {
            await StopP0UBackendForNonP0UModeAsync();
            ApplyUnsupportedDriverMode(mode);
            return;
        }

        if (!string.IsNullOrWhiteSpace(mode.Error))
        {
            AppendLog($"Device-mode precheck did not complete: {mode.Error}; continuing to try the P0U service.");
        }

        await ConnectWithAutoStartAsync(runtimeToken);
        if (IsRuntimeLifecycleBlocked)
        {
            return;
        }
        var state = await _client.GetStateAsync(runtimeToken);
        state = await EnsureMotionInputOffForFreshGuiSessionAsync(
            state,
            runtimeToken);
        if (IsRuntimeLifecycleBlocked)
        {
            return;
        }
        ApplyServiceState(state, initializeProfile: true);
        StartPollingIfNeeded();
    }
    catch (OperationCanceledException) when (applicationLifetime.IsCancellationRequested)
    {
        throw;
    }
    catch (OperationCanceledException) when (IsRuntimeLifecycleBlocked)
    {
        // Suspend/exit owns the visible state and backend teardown.
    }
    catch (OperationCanceledException)
    {
        ApplyConnectionError(new TimeoutException("程序初始化超过 10 秒，已结束等待；可稍后点击“刷新设备”重试。"), new LocalizedMessage("Loc.B4.Error.InitTimeout", "程序初始化超过 10 秒，已结束等待；可稍后点击“刷新设备”重试。"));
    }
    catch (TimeoutException ex)
    {
        ApplyConnectionError(ex);
    }
    catch (Exception ex)
    {
        ApplyConnectionError(ex);
    }
    finally
    {
        if (refreshOperation is not null)
        {
            Interlocked.CompareExchange(ref _refreshOperationCancellation, null, refreshOperation);
            refreshOperation.Dispose();
        }
        if (refreshGateAcquired)
        {
            _refreshGate.Release();
        }
    }
}

internal bool EnterFatalWriteGuard()
{
    bool first = _fatalWriteGuard.Engage();
    Interlocked.Exchange(ref _applicationExiting, 1);
    Interlocked.Exchange(ref _runtimeLifecycleSuspended, 1);
    CancelRefreshOperation();
    InputMapping.EnterFatalWriteGuard();
    return first;
}

internal bool IsFatalWriteGuardEngaged => _fatalWriteGuard.IsEngaged();

internal IDisposable? TryEnterGuiWrite() => _fatalWriteGuard.TryEnterWrite();

public void BeginShutdown()
{
    _pollCancellation?.Cancel();
    CancelRefreshOperation();
}

public async Task<bool> ExitApplicationAsync(bool prepareDeviceSetup = false, CancellationToken cancellationToken = default)
{
    Interlocked.Exchange(ref _applicationExiting, 1);
    Interlocked.Exchange(ref _runtimeLifecycleSuspended, 1);
    CancelRefreshOperation();
    bool refreshGateAcquired = false;
    bool deviceSetupPrepared = !prepareDeviceSetup;
    try
    {
        await StopPollingAsync();

        using var shutdownTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        shutdownTimeout.CancelAfter(TimeSpan.FromMilliseconds(2500));
        await _refreshGate.WaitAsync(shutdownTimeout.Token);
        refreshGateAcquired = true;
        bool serviceDefinitelyAbsent = IsServiceProcessDefinitelyAbsentForFinalExit();
        bool shouldProbeExistingService = _client.IsConnected || !serviceDefinitelyAbsent;
        if (prepareDeviceSetup && serviceDefinitelyAbsent)
        {
            deviceSetupPrepared = true;
        }

        if (shouldProbeExistingService &&
            await TryConnectExistingServiceAsync(shutdownTimeout.Token))
        {
            if (prepareDeviceSetup)
            {
                PrepareOfficialModeResult result = await _client.PrepareOfficialModeAsync(shutdownTimeout.Token);
                deviceSetupPrepared = result.Accepted;
            }
            else
            {
                await _client.ShutdownServiceAsync(shutdownTimeout.Token);
            }
        }
    }
    catch (Exception ex)
    {
        AppendLog($"Service shutdown request failed: {ex.Message}");
    }
    finally
    {
        if (refreshGateAcquired)
        {
            _refreshGate.Release();
        }
        await ShutdownAsync();
    }

    return deviceSetupPrepared;
}

public async Task SuspendRuntimeAsync(CancellationToken cancellationToken = default)
{
    Interlocked.Exchange(ref _runtimeLifecycleSuspended, 1);
    CancelRefreshOperation();
    bool refreshGateAcquired = false;
    try
    {
        await StopPollingAsync();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(2000));
        await _refreshGate.WaitAsync(timeout.Token);
        refreshGateAcquired = true;
        if (await TryConnectExistingServiceAsync(timeout.Token))
        {
            await _client.ShutdownServiceAsync(timeout.Token);
        }
    }
    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
    {
        AppendLog($"Service stop before Windows suspend was not fully confirmed: {ex.Message}");
    }
    finally
    {
        _serviceConnected = false;
        _guiErrorAuthority.RuntimePresentation = null;
        _snapshot = _snapshot with
        {
            State = MotionRuntimeState.Disconnected,
            DriverOpen = false,
            Ep81Ready = false,
            Ep83Ready = false,
            VirtualControllerConnected = false,
            RumbleBridgeActive = false,
            MotionInputEnabled = false,
            LxOverrideEnabled = false,
        MotionOverrideEnabled = false,
            CaptureActive = false,
            LastError = null
        };
        NotifySnapshotProperties();
        RaiseCommandStates();
        if (refreshGateAcquired)
        {
            _refreshGate.Release();
        }
    }
}

public Task ResumeRuntimeAsync(CancellationToken cancellationToken = default)
{
    if (Volatile.Read(ref _applicationExiting) != 0)
    {
        return Task.CompletedTask;
    }

    Interlocked.Exchange(ref _runtimeLifecycleSuspended, 0);
    return RefreshCoreAsync(automatic: true, cancellationToken: cancellationToken);
}

private bool IsRuntimeLifecycleBlocked =>
    Volatile.Read(ref _runtimeLifecycleSuspended) != 0 ||
    Volatile.Read(ref _applicationExiting) != 0;

private void CancelRefreshOperation()
{
    try
    {
        Volatile.Read(ref _refreshOperationCancellation)?.Cancel();
    }
    catch (ObjectDisposedException)
    {
        // The operation won its completion race and already released its owned CTS.
    }
}

private static bool IsServiceProcessDefinitelyAbsentForFinalExit()
{
    Process[] processes;
    try
    {
        processes = Process.GetProcessesByName("D10MotionService");
    }
    catch
    {
        // Process census is only an optimization hint. Unknown must preserve the
        // existing bounded reconnect/shutdown path rather than weakening cleanup.
        return false;
    }

    try
    {
        return processes.Length == 0;
    }
    finally
    {
        foreach (Process process in processes)
        {
            process.Dispose();
        }
    }
}

private async Task<bool> TryConnectExistingServiceAsync(CancellationToken cancellationToken)
{
    if (_client.IsConnected)
    {
        try
        {
            await VerifyServiceCompatibilityAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ServiceCompatibilityException)
        {
            // A live but incompatible Service must remain a hard error. Reconnecting to the
            // same process cannot make its frozen compatibility identity acceptable.
            throw;
        }
        catch
        {
            // NamedPipeClientStream.IsConnected can remain true until the next failed I/O.
            // D10PipeClient has now discarded that stale generation; continue into the bounded
            // fresh-connect probe instead of letting GUI exit/suspend skip a live Service.
        }
    }

    for (int attempt = 0; attempt < 5; attempt++)
    {
        try
        {
            await _client.ConnectAsync(350, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            if (attempt < 4)
            {
                await Task.Delay(100, cancellationToken);
            }
            continue;
        }

        await VerifyServiceCompatibilityAsync(cancellationToken);
        return true;
    }

    return false;
}

public async Task ShutdownAsync()
{
    Interlocked.Exchange(ref _applicationExiting, 1);
    Interlocked.Exchange(ref _runtimeLifecycleSuspended, 1);
    CancelRefreshOperation();
    await StopPollingAsync();
}

private async Task StopPollingAsync()
{
    BeginShutdown();
    var cancellation = _pollCancellation;
    var pollTask = _pollTask;
    _pollCancellation = null;
    _pollTask = null;

    try
    {
        if (pollTask is not null)
        {
            try { await pollTask; }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppendLog($"The service polling task ended unexpectedly; lifecycle cleanup continues: {ex.Message}");
            }
        }
    }
    finally
    {
        cancellation?.Dispose();
    }
}

private async Task StopP0UBackendForNonP0UModeAsync()
{
    await StopPollingAsync();
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
        if (!_client.IsConnected)
        {
            await _client.ConnectAsync(250, timeout.Token);
        }

        if (_client.IsConnected)
        {
            await _client.ShutdownServiceAsync(timeout.Token);
            await Task.Delay(100);
        }
    }
    catch (OperationCanceledException)
    {
        // No reachable service is the normal state in official xusb22 mode.
    }
    catch (IOException)
    {
        // A stale service may close the pipe immediately after acknowledging shutdown.
    }
    catch (Exception ex)
    {
        AppendLog($"Non-fatal error while stopping the previous P0U service: {ex.Message}");
    }

    _serviceConnected = false;
}

private async Task<D10ServiceState> EnsureMotionInputOffForFreshGuiSessionAsync(
    D10ServiceState state,
    CancellationToken cancellationToken)
{
    if (!state.Snapshot.MotionInputEnabled && !state.Snapshot.MotionOverrideEnabled)
    {
        return state;
    }

    AppendLog("A new GUI session detected stale motion state; forcing the default disabled state and neutralizing motion output.");
    D10ServiceState disabled = await _client.ConfigureMotionInputAsync(
        false,
        state.Profile.WirelessMotionRateHz,
        state.Profile.WirelessSpecialRateHz,
        cancellationToken);
    _profile.MotionInputEnabled = false;
    return disabled;
}

private void StartPollingIfNeeded()
{
    if (IsRuntimeLifecycleBlocked || _pollTask is not null)
    {
        return;
    }

    _pollCancellation = new CancellationTokenSource();
    _pollTask = PollServiceAsync(_pollCancellation.Token);
}

private void ApplyNoDeviceState()
{
    _engineeringDiagnosticsSupported = false;
    _selectedDeviceInstanceId = string.Empty;
    _guiErrorAuthority.RuntimePresentation = null;
    _snapshot = _snapshot with
    {
        State = MotionRuntimeState.Disconnected,
        DriverMode = "None",
        IsWirelessDevice = false,
        DriverOpen = false,
        DevicePresent = false,
        Ep81Ready = false,
        Ep83Ready = false,
        VirtualControllerConnected = false,
        RumbleBridgeActive = false,
        MotionInputEnabled = false,
        LxOverrideEnabled = false,
        MotionOverrideEnabled = false,
        FirmwareShortcutsPreserved = true,
        OpenedDevicePath = null,
        OpenedDeviceInstanceId = null,
        LastError = null
    };
    AppendLog("Manual refresh: no physical D10 connection detected.");
    NotifySnapshotProperties();
    RaiseCommandStates();
}

private void ApplyOfficialModeState(DriverModeQueryResult mode)
{
    _serviceConnected = false;
    _engineeringDiagnosticsSupported = false;
    _selectedDeviceInstanceId = mode.InstanceId;
    _guiErrorAuthority.RuntimePresentation = null;
    _snapshot = _snapshot with
    {
        State = MotionRuntimeState.Disconnected,
        DriverMode = "xusb22",
        IsWirelessDevice = false,
        DriverOpen = false,
        DevicePresent = false,
        Ep81Ready = false,
        Ep83Ready = false,
        VirtualControllerConnected = false,
        RumbleBridgeActive = false,
        MotionInputEnabled = false,
        LxOverrideEnabled = false,
        MotionOverrideEnabled = false,
        FirmwareShortcutsPreserved = true,
        OpenedDevicePath = mode.InstanceId,
        OpenedDeviceInstanceId = mode.InstanceId,
        LastError = null
    };
    AppendLog($"Detected D10 official xusb22 mode: {mode.InstanceId}. The P0U service was not started.");
    NotifySnapshotProperties();
    RaiseCommandStates();
}

private void ApplyAmbiguousDriverMode(DriverModeQueryResult mode)
{
    _serviceConnected = false;
    _engineeringDiagnosticsSupported = false;
    _selectedDeviceInstanceId = string.Empty;
    _snapshot = _snapshot with
    {
        State = MotionRuntimeState.Faulted,
        DriverMode = "Ambiguous",
        IsWirelessDevice = false,
        DriverOpen = false,
        DevicePresent = true,
        Ep81Ready = false,
        Ep83Ready = false,
        VirtualControllerConnected = false,
        RumbleBridgeActive = false,
        MotionInputEnabled = false,
        LxOverrideEnabled = false,
        MotionOverrideEnabled = false,
        OpenedDevicePath = null,
        OpenedDeviceInstanceId = null,
        LastError = string.IsNullOrWhiteSpace(mode.Error)
            ? $"检测到 {mode.DeviceCount} 个 D10 顶层设备，P0U 已拒绝自动选择。"
            : mode.Error
    };
    _guiErrorAuthority.RuntimePresentation = new LocalizedMessage(
        "Loc.R1.Connection.Ambiguous", "检测到 {0} 个已验证 D10；正常 Runtime 不自动选择。", mode.DeviceCount);
    AppendLog($"Detected {mode.DeviceCount} verified D10 devices; the normal runtime does not select automatically.");
    NotifySnapshotProperties();
    RaiseCommandStates();
}

private void ApplyDeviceSetupRequiredState(DriverModeQueryResult mode)
{
    _serviceConnected = false;
    _engineeringDiagnosticsSupported = false;
    _selectedDeviceInstanceId = mode.InstanceId;
    _snapshot = _snapshot with
    {
        State = MotionRuntimeState.Disconnected,
        DriverMode = "SetupRequired",
        IsWirelessDevice = false,
        DriverOpen = false,
        DevicePresent = false,
        Ep81Ready = false,
        Ep83Ready = false,
        VirtualControllerConnected = false,
        RumbleBridgeActive = false,
        MotionInputEnabled = false,
        LxOverrideEnabled = false,
        MotionOverrideEnabled = false,
        OpenedDevicePath = mode.InstanceId,
        OpenedDeviceInstanceId = mode.InstanceId,
        LastError = "The current driver state must be completed through Device Setup."
    };
    _guiErrorAuthority.RuntimePresentation = new LocalizedMessage("Loc.V5.DeviceSetup.Required", "设备驱动状态需要通过“设备模式设置”完成收口。");
    AppendLog(_snapshot.LastError);
    NotifySnapshotProperties();
    RaiseCommandStates();
}

private void ApplyUnsupportedDriverMode(DriverModeQueryResult mode)
{
    _serviceConnected = false;
    _engineeringDiagnosticsSupported = false;
    _selectedDeviceInstanceId = mode.InstanceId;
    _snapshot = _snapshot with
    {
        State = MotionRuntimeState.Disconnected,
        DriverMode = mode.Service,
        IsWirelessDevice = false,
        DriverOpen = false,
        DevicePresent = false,
        Ep81Ready = false,
        Ep83Ready = false,
        VirtualControllerConnected = false,
        RumbleBridgeActive = false,
        MotionInputEnabled = false,
        LxOverrideEnabled = false,
        MotionOverrideEnabled = false,
        OpenedDevicePath = mode.InstanceId,
        OpenedDeviceInstanceId = mode.InstanceId,
        LastError = $"D10 当前驱动服务为 {mode.Service}；仅支持 WinUSB 或官方 xusb22。"
    };
    _guiErrorAuthority.RuntimePresentation = new LocalizedMessage("Loc.R1.Connection.UnsupportedDriver", "D10 当前驱动服务为 {0}；仅支持 WinUSB 或官方 xusb22。", mode.Service);
    NotifySnapshotProperties();
    RaiseCommandStates();
}

private async Task VerifyServiceCompatibilityAsync(CancellationToken cancellationToken)
{
    PingResult ping = await _client.PingAsync(cancellationToken);
    if (!string.Equals(ping.ServiceVersion, ExpectedServiceCompatibilityId, StringComparison.Ordinal))
    {
        throw new ServiceCompatibilityException(
            $"检测到不兼容的后台：兼容身份={ping.ServiceVersion}；PadLab v0.4.2 要求兼容身份 {ExpectedServiceCompatibilityId}。请关闭全部旧版D10Motion进程后重新运行。",
            new LocalizedMessage("Loc.R1.Connection.Incompatible", "检测到不兼容的后台：兼容身份={0}；PadLab v0.4.2 要求兼容身份 {1}。请关闭全部旧版D10Motion进程后重新运行。", ping.ServiceVersion, ExpectedServiceCompatibilityId));
    }
    string expectedBuildId = D10BuildIdentity.EntryAssemblyReleaseBuildId;
    if (!string.Equals(ping.ReleaseBuildId, expectedBuildId, StringComparison.Ordinal))
    {
        throw new ServiceCompatibilityException(
            $"检测到不同发行构建的后台：Service={ping.ReleaseBuildId}，GUI={expectedBuildId}。请正常退出旧后台后重新启动当前版本。",
            new LocalizedMessage("Loc.R1.Connection.BuildMismatch", "检测到不同发行构建的后台：Service={0}，GUI={1}。请正常退出旧后台后重新启动当前版本。", ping.ReleaseBuildId, expectedBuildId));
    }

    _engineeringDiagnosticsSupported = ping.Capabilities?.Any(
        x => string.Equals(x, EngineeringDiagnosticsCapability, StringComparison.Ordinal)) == true;
}

private sealed class ServiceCompatibilityException : InvalidOperationException
{
    internal ServiceCompatibilityException(string message, LocalizedMessage presentation) : base(message)
    {
        Presentation = presentation;
    }

    internal LocalizedMessage Presentation { get; }
}

private async Task ConnectWithAutoStartAsync(CancellationToken cancellationToken = default)
{
    cancellationToken.ThrowIfCancellationRequested();
    if (IsRuntimeLifecycleBlocked)
    {
        throw new OperationCanceledException("Runtime lifecycle is suspended or exiting.", cancellationToken);
    }

    try
    {
        await _client.ConnectAsync(500, cancellationToken);
        await VerifyServiceCompatibilityAsync(cancellationToken);
        return;
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch
    {
    }

    cancellationToken.ThrowIfCancellationRequested();
    if (IsRuntimeLifecycleBlocked)
    {
        throw new OperationCanceledException("Runtime lifecycle is suspended or exiting.", cancellationToken);
    }

    if (!_launcher.TryStartAdjacentService(out var launchError))
    {
        // A same-user Service can own the machine mutex before its pipe is ready. Give that
        // owner a short bounded connection window before surfacing the cross-user/session
        // dead-zone diagnosis; this avoids misclassifying an ordinary startup overlap.
        if (launchError?.StartsWith("D10 P0U 机器级硬件 owner 已被占用", StringComparison.Ordinal) == true)
        {
            for (int ownerAttempt = 0; ownerAttempt < 8; ownerAttempt++)
            {
                await Task.Delay(200, cancellationToken);
                try
                {
                    await _client.ConnectAsync(500, cancellationToken);
                    await VerifyServiceCompatibilityAsync(cancellationToken);
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                }
            }
        }
        throw new InvalidOperationException(launchError ?? "无法启动 D10MotionService。");
    }

    Exception? lastError = null;
    for (var attempt = 0; attempt < 20; attempt++)
    {
        await Task.Delay(150, cancellationToken);
        try
        {
            await _client.ConnectAsync(500, cancellationToken);
            await VerifyServiceCompatibilityAsync(cancellationToken);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            lastError = ex;
        }
    }

    string lastDetail = lastError?.Message ?? "未知错误";
    throw new InvalidOperationException(
        $"D10MotionService 已启动，但 GUI 无法建立命名管道连接。最后错误：{lastDetail}",
        lastError);
}

private async Task PollServiceAsync(CancellationToken cancellationToken)
{
    int consecutiveRecoveryFailures = 0;
    while (!cancellationToken.IsCancellationRequested)
    {
        try
        {
            var state = await _client.GetStateAsync(cancellationToken).ConfigureAwait(false);
            PostPollingState(state, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            break;
        }
        catch (Exception ex)
        {
            if (cancellationToken.IsCancellationRequested || IsRuntimeLifecycleBlocked)
            {
                break;
            }

            PostPollingError(ex, cancellationToken);

            try
            {
                int delayMilliseconds = Math.Min(
                    5000,
                    500 * (1 << Math.Min(consecutiveRecoveryFailures, 3)));
                await Task.Delay(delayMilliseconds, cancellationToken).ConfigureAwait(false);
                using var recoveryTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                recoveryTimeout.CancelAfter(TimeSpan.FromSeconds(6));
                await ConnectWithAutoStartAsync(recoveryTimeout.Token).ConfigureAwait(false);
                D10ServiceState recovered = await _client.GetStateAsync(recoveryTimeout.Token).ConfigureAwait(false);
                consecutiveRecoveryFailures = 0;
                PostPollingState(recovered, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception recoveryEx)
            {
                if (cancellationToken.IsCancellationRequested || IsRuntimeLifecycleBlocked)
                {
                    break;
                }
                consecutiveRecoveryFailures++;
                PostPollingError(recoveryEx, cancellationToken);
            }
        }

        if (!cancellationToken.IsCancellationRequested && !IsRuntimeLifecycleBlocked)
        {
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }
}

private void PostPollingState(D10ServiceState state, CancellationToken cancellationToken)
{
    if (cancellationToken.IsCancellationRequested || IsRuntimeLifecycleBlocked)
    {
        return;
    }

    System.Windows.Application? application = System.Windows.Application.Current;
    if (application is null)
    {
        return;
    }

    _ = application.Dispatcher.InvokeAsync(() =>
    {
        if (!cancellationToken.IsCancellationRequested && !IsRuntimeLifecycleBlocked)
        {
            ApplyServiceState(state, initializeProfile: false);
        }
    });
}

private void PostPollingError(Exception error, CancellationToken cancellationToken)
{
    if (cancellationToken.IsCancellationRequested || IsRuntimeLifecycleBlocked)
    {
        return;
    }

    System.Windows.Application? application = System.Windows.Application.Current;
    if (application is null)
    {
        return;
    }

    _ = application.Dispatcher.InvokeAsync(() =>
    {
        if (!cancellationToken.IsCancellationRequested && !IsRuntimeLifecycleBlocked)
        {
            ApplyConnectionError(error);
        }
    });
}

private void Navigate(object? parameter)
{
    if (parameter is string name && Enum.TryParse<AppPage>(name, ignoreCase: true, out var page))
    {
        SelectedPage = page;
    }
}

private void OpenLogFolder()
{
    try
    {
        string? directory;
        if (File.Exists(_logPath))
        {
            directory = Path.GetDirectoryName(_logPath);
        }
        else if (Directory.Exists(_logPath))
        {
            directory = _logPath;
        }
        else
        {
            directory = Path.GetDirectoryName(_logPath);
        }

        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            ApplyLocalizedError(LocalErrorOwner.LogFolder, "Loc.B4.Error.LogFolderMissing", "日志目录尚不存在。");
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"")
        {
            UseShellExecute = true
        });
        ApplyLocalError(LocalErrorOwner.LogFolder, null);
    }
    catch (Exception ex)
    {
        ApplyLocalizedError(LocalErrorOwner.LogFolder, "Loc.B4.Error.LogFolderOpenFailed", $"无法打开日志目录：{RawDetail(ex.Message)}");
    }
}

private Task RefreshAsync() => RefreshCoreAsync(automatic: false);

public Task AutoRefreshAsync() => RefreshCoreAsync(automatic: true);

private async Task RefreshCoreAsync(bool automatic, CancellationToken cancellationToken = default)
{
    if (IsRuntimeLifecycleBlocked)
    {
        return;
    }

    if (!await _refreshGate.WaitAsync(0))
    {
        return;
    }

    CancellationTokenSource? refreshOperation = null;
    try
    {
        refreshOperation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Volatile.Write(ref _refreshOperationCancellation, refreshOperation);
        CancellationToken runtimeToken = refreshOperation.Token;
        if (IsRuntimeLifecycleBlocked)
        {
            return;
        }

        if (automatic && _snapshot.State is MotionRuntimeState.Calibrating or MotionRuntimeState.Stopping)
        {
            return;
        }

        DriverModeQueryResult mode = await _deviceSetupRoute.QueryCurrentModeAsync(runtimeToken);
        if (automatic && !mode.DevicePresent && string.IsNullOrWhiteSpace(mode.Error))
        {
            await Task.Delay(350, runtimeToken);
            mode = await _deviceSetupRoute.QueryCurrentModeAsync(runtimeToken);
        }
        if (IsRuntimeLifecycleBlocked)
        {
            return;
        }
        ApplyDriverInventory(mode);

        if (!mode.DevicePresent && !string.IsNullOrWhiteSpace(mode.Error))
        {
            if (!automatic)
            {
                await StopP0UBackendForNonP0UModeAsync();
            }
            if (automatic)
            {
                ApplyLocalizedError(LocalErrorOwner.DeviceRefresh, "Loc.B4.Error.DeviceAutoDetectFailed", $"设备自动识别失败：{RawDetail(mode.Error)}");
            }
            else
            {
                ApplyLocalizedError(LocalErrorOwner.DeviceRefresh, "Loc.B4.Error.DeviceManualRefreshFailed", $"刷新设备失败：{RawDetail(mode.Error)}");
            }
            return;
        }

        if (!mode.DevicePresent)
        {
            await StopP0UBackendForNonP0UModeAsync();
            ApplyNoDeviceState();
            return;
        }

        if (mode.Ambiguous)
        {
            await StopP0UBackendForNonP0UModeAsync();
            ApplyAmbiguousDriverMode(mode);
            return;
        }

        if (!string.IsNullOrWhiteSpace(mode.InstanceId))
        {
            _selectedDeviceInstanceId = mode.InstanceId;
        }

        if (mode.RequiresDeviceSetup)
        {
            await StopP0UBackendForNonP0UModeAsync();
            ApplyDeviceSetupRequiredState(mode);
            return;
        }

        if (mode.Service.Equals("xusb22", StringComparison.OrdinalIgnoreCase))
        {
            await StopP0UBackendForNonP0UModeAsync();
            ApplyOfficialModeState(mode);
            return;
        }

        if (!mode.Service.Equals("WinUSB", StringComparison.OrdinalIgnoreCase))
        {
            await StopP0UBackendForNonP0UModeAsync();
            ApplyUnsupportedDriverMode(mode);
            return;
        }

        using var backendTimeout = CancellationTokenSource.CreateLinkedTokenSource(runtimeToken);
        backendTimeout.CancelAfter(TimeSpan.FromSeconds(6));
        if (!_serviceConnected)
        {
            await ConnectWithAutoStartAsync(backendTimeout.Token);
            if (IsRuntimeLifecycleBlocked)
            {
                return;
            }
            D10ServiceState initialState = await _client.GetStateAsync(backendTimeout.Token);
            initialState = await EnsureMotionInputOffForFreshGuiSessionAsync(
                initialState,
                backendTimeout.Token);
            if (IsRuntimeLifecycleBlocked)
            {
                return;
            }
            ApplyServiceState(initialState, initializeProfile: !_profileInitialized);
            await InputMapping.EnsureLoadedAsync(backendTimeout.Token);
            StartPollingIfNeeded();
            ApplyLocalError(LocalErrorOwner.DeviceRefresh, null);
            return;
        }

        D10ServiceState state = await _client.RefreshAsync(backendTimeout.Token);
        if (IsRuntimeLifecycleBlocked)
        {
            return;
        }
        ApplyServiceState(state, initializeProfile: false);
        await InputMapping.EnsureLoadedAsync(backendTimeout.Token);
        StartPollingIfNeeded();
        ApplyLocalError(LocalErrorOwner.DeviceRefresh, null);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (OperationCanceledException) when (IsRuntimeLifecycleBlocked)
    {
        // Suspend/exit owns the visible state and backend teardown.
    }
    catch (OperationCanceledException)
    {
        ApplyLocalizedError(LocalErrorOwner.DeviceRefresh, "Loc.B4.Error.DeviceRefreshTimeout", "D10已识别，但P0U后台在6秒内没有返回；设备识别结果不会被改写为未连接。");
    }
    catch (TimeoutException ex)
    {
        ApplyLocalError(LocalErrorOwner.DeviceRefresh, ex.Message);
    }
    catch (Exception ex)
    {
        if (automatic)
        {
            ApplyLocalizedError(LocalErrorOwner.DeviceRefresh, "Loc.B4.Error.DeviceAutoRefreshFailed", $"设备自动刷新失败：{RawDetail(ex.Message)}");
        }
        else
        {
            ApplyConnectionError(ex);
        }
    }
    finally
    {
        if (refreshOperation is not null)
        {
            Interlocked.CompareExchange(ref _refreshOperationCancellation, null, refreshOperation);
            refreshOperation.Dispose();
        }
        _refreshGate.Release();
    }
}

private async Task ToggleMotionInputAsync()
{
    await SetMotionInputEnabledAsync(!MotionInputEnabled);
}

public async Task<bool> PlayShortcutFeedbackBestEffortAsync(D10ShortcutFeedbackPattern pattern)
{
    try
    {
        PlayShortcutFeedbackResult result = await _client.PlayShortcutFeedbackAsync(pattern);
        if (!result.Accepted)
        {
            AppendLog("Shortcut action completed, but the physical rumble bridge is unavailable; rumble feedback was not played.");
        }
        return result.Accepted;
    }
    catch (Exception ex)
    {
        // Feedback is confirmation only. Never turn an already-successful shortcut
        // action into a GUI error banner because the physical rumble write failed.
        AppendLog($"Shortcut rumble feedback did not complete: {ex.Message}");
        return false;
    }
}

private void EnterMotionCommandUiScope()
{
    if (Interlocked.Increment(ref _motionCommandInFlightCount) == 1)
    {
        NotifyMotionCommandUiScopeChanged();
    }
}

private void ExitMotionCommandUiScope()
{
    int remaining = Interlocked.Decrement(ref _motionCommandInFlightCount);
    if (remaining <= 0)
    {
        Interlocked.Exchange(ref _motionCommandInFlightCount, 0);
        NotifyMotionCommandUiScopeChanged();
    }
}

private void NotifyMotionCommandUiScopeChanged()
{
    OnPropertyChanged(nameof(IsMotionCommandInFlight));
    OnPropertyChanged(nameof(CanCalibrateMotion));
    OnPropertyChanged(nameof(CanToggleMotionInputUi));
    OnPropertyChanged(nameof(CanEditMotionParameters));
    RaiseCommandStates();
}

public async Task<bool> SetMotionInputEnabledAsync(bool enabled)
{
    EnterMotionCommandUiScope();
    try
    {
        D10ServiceState state = await _client.ConfigureMotionInputAsync(
            enabled,
            WirelessReportRatePolicy.FormalMotionRateHz,
            WirelessReportRatePolicy.FormalSpecialRateHz);
        _profile.MotionInputEnabled = enabled;
        _profile.WirelessEp0BudgetHz = WirelessReportRatePolicy.TotalBudgetHz;
        _profile.WirelessMotionRateHz = WirelessReportRatePolicy.FormalMotionRateHz;
        _profile.WirelessSpecialRateHz = WirelessReportRatePolicy.FormalSpecialRateHz;
        ApplyServiceState(state, initializeProfile: false);
        ApplyLocalError(LocalErrorOwner.MotionInput, null);
        return state.Snapshot.MotionInputEnabled == enabled;
    }
    catch (Exception ex)
    {
        // A motion transition can fail after the Service has already restored the prior
        // stable state (for example, profile persistence failure). Do not manufacture a
        // fake Service disconnect here; the normal poll/connection layer owns connectivity.
        ApplyLocalError(LocalErrorOwner.MotionInput, ex.Message);
        return false;
    }
    finally
    {
        ExitMotionCommandUiScope();
    }
}

public async Task RollbackMotionInputAfterFailedEnableAsync(
    bool wasEnabledBefore,
    string? failureMessage)
{
    if (wasEnabledBefore)
    {
        if (!string.IsNullOrWhiteSpace(failureMessage))
        {
            ApplyLocalError(LocalErrorOwner.MotionInput, failureMessage);
        }
        return;
    }

    string? rollbackFailure = null;
    EnterMotionCommandUiScope();
    try
    {
        D10ServiceState state = await _client.ConfigureMotionInputAsync(
            false,
            WirelessReportRatePolicy.FormalMotionRateHz,
            WirelessReportRatePolicy.FormalSpecialRateHz);
        _profile.MotionInputEnabled = false;
        ApplyServiceState(state, initializeProfile: false);
    }
    catch (Exception rollbackEx)
    {
        AppendLog($"The disable rollback after motion-enable failure also did not complete: {rollbackEx.Message}");
        rollbackFailure = rollbackEx.Message;
    }
    finally
    {
        ExitMotionCommandUiScope();
    }

    if (!string.IsNullOrWhiteSpace(rollbackFailure))
    {
        if (string.IsNullOrWhiteSpace(failureMessage))
        {
            ApplyLocalizedError(
                LocalErrorOwner.MotionInput,
                "Loc.B4.Error.MotionEnableRollbackFailed",
                $"六轴启用流程未完成；自动恢复关闭状态失败：{RawDetail(rollbackFailure)}");
        }
        else
        {
            ApplyLocalizedError(
                LocalErrorOwner.MotionInput,
                "Loc.B4.Error.MotionEnableAndRollbackFailed",
                $"六轴启用失败：{RawDetail(failureMessage)}；自动恢复关闭状态失败：{RawDetail(rollbackFailure)}");
        }
    }
    else if (string.IsNullOrWhiteSpace(failureMessage))
    {
        ApplyLocalizedError(LocalErrorOwner.MotionInput, "Loc.B4.Error.MotionEnableRollbackRestored", "六轴启用流程未完成，已恢复为关闭状态。");
    }
    else
    {
        ApplyLocalError(LocalErrorOwner.MotionInput, failureMessage);
    }
}

public async Task<bool> WaitForMotionInputReadyAsync(
    TimeSpan timeout,
    IProgress<double>? progress = null)
{
    long startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
    while (System.Diagnostics.Stopwatch.GetElapsedTime(startedAt) < timeout)
    {
        try
        {
            D10ServiceState state = await _client.GetStateAsync();
            ApplyServiceState(state, initializeProfile: false);

            if (!state.Snapshot.DevicePresent || !state.Snapshot.DriverOpen)
            {
                ApplyLocalizedError(LocalErrorOwner.MotionInput, "Loc.B4.Error.MotionDisconnected", "D10 WinUSB 连接已断开，无法启动六轴数据链。");
                return false;
            }

            if (!state.Snapshot.MotionInputEnabled)
            {
                ApplyLocalizedError(LocalErrorOwner.MotionInput, "Loc.B4.Error.MotionNotHeld", "后台未保持六轴启用状态。");
                return false;
            }

            if (state.Snapshot.Ep83Ready)
            {
                progress?.Report(1.0);
                ApplyLocalError(LocalErrorOwner.MotionInput, null);
                return true;
            }

            if (state.Snapshot.State == MotionRuntimeState.Faulted)
            {
                if (string.IsNullOrWhiteSpace(state.Snapshot.LastError))
                {
                    ApplyLocalizedError(LocalErrorOwner.MotionInput, "Loc.B4.Error.MotionStartFailed", "六轴数据链启动失败。");
                }
                else
                {
                    ApplyLocalError(LocalErrorOwner.MotionInput, null);
                }
                return false;
            }

            double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            progress?.Report(Math.Clamp(elapsed / Math.Max(1.0, timeout.TotalMilliseconds), 0.0, 0.95));
        }
        catch (Exception ex)
        {
            ApplyConnectionError(ex);
            return false;
        }

        if (progress is null) { await Task.Delay(100); continue; }
        long windowStart = System.Diagnostics.Stopwatch.GetTimestamp();
        using var frames = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / 60));
        while (System.Diagnostics.Stopwatch.GetElapsedTime(windowStart).TotalMilliseconds < 100 &&
               System.Diagnostics.Stopwatch.GetElapsedTime(startedAt) < timeout && await frames.WaitForNextTickAsync())
            progress.Report(Math.Clamp(System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds /
                Math.Max(1.0, timeout.TotalMilliseconds), 0.0, 0.95));
    }

    if (IsWirelessConnection)
    {
        ApplyLocalizedError(LocalErrorOwner.MotionInput, "Loc.B4.Error.MotionWirelessTimeout", "无线六轴启动超时：未收到有效 C0/5A 样本。请重启手柄后重试。");
    }
    else
    {
        ApplyLocalizedError(LocalErrorOwner.MotionInput, "Loc.B4.Error.MotionWiredTimeout", "有线六轴启动超时：未收到有效 EP83 样本。请重新插拔手柄后重试。");
    }
    return false;
}

private async Task EnableAsync()
{
    await StartMotionForCalibrationAsync();
}

public async Task<bool> StartMotionUsingStoredCalibrationAsync()
{
    EnterMotionCommandUiScope();
    try
    {
        if (!MotionInputEnabled || !_snapshot.Ep83Ready)
        {
            ApplyLocalizedError(LocalErrorOwner.MotionRuntime, "Loc.B4.Error.MotionEnableFirst", "请先启用六轴并等待有效样本，再启动体感。 ");
            return false;
        }
        var profile = BuildProfileFromEditor();
        profile.MotionInputEnabled = true;
        var state = await _client.StartMotionAsync(profile);
        _profile = profile;
        ApplyServiceState(state, initializeProfile: false);
        ApplyLocalError(LocalErrorOwner.MotionRuntime, null);
        return true;
    }
    catch (Exception ex)
    {
        ApplyLocalError(LocalErrorOwner.MotionRuntime, ex.Message);
        return false;
    }
    finally
    {
        ExitMotionCommandUiScope();
    }
}

public async Task<bool> RecenterMotionAsync()
{
    EnterMotionCommandUiScope();
    try
    {
        var state = await _client.RecenterMotionAsync();
        ApplyServiceState(state, initializeProfile: false);
        ApplyLocalError(LocalErrorOwner.MotionRuntime, null);
        return state.Snapshot.MotionOverrideEnabled;
    }
    catch (Exception ex)
    {
        ApplyLocalError(LocalErrorOwner.MotionRuntime, ex.Message);
        return false;
    }
    finally { ExitMotionCommandUiScope(); }
}

public async Task<bool> StartMotionForCalibrationAsync()
{
    EnterMotionCommandUiScope();
    try
    {
        if (!MotionInputEnabled || !_snapshot.Ep83Ready)
        {
            ApplyLocalizedError(LocalErrorOwner.Calibration, "Loc.B4.Error.CalibrationEnableFirst", "请先启用六轴并等待有效样本，再开始静止标定。");
            return false;
        }
        var profile = BuildProfileFromEditor();
        profile.MotionInputEnabled = true;
        var state = await _client.RecalibrateMotionAsync(profile);
        _profile = profile;
        ApplyServiceState(state, initializeProfile: false);
        ApplyLocalError(LocalErrorOwner.Calibration, null);
        return true;
    }
    catch (Exception ex)
    {
        ApplyLocalError(LocalErrorOwner.Calibration, ex.Message);
        return false;
    }
    finally
    {
        ExitMotionCommandUiScope();
    }
}

public async Task<InstallWirelessAccelCalibrationResult> InstallWirelessAccelCalibrationAsync(
    InstallWirelessAccelCalibrationRequest request,
    CancellationToken cancellationToken = default)
{
    ArgumentNullException.ThrowIfNull(request);
    EnterMotionCommandUiScope();
    try
    {
        InstallWirelessAccelCalibrationResult result =
            await _client.InstallWirelessAccelCalibrationAsync(request, cancellationToken);
        ApplyLocalError(LocalErrorOwner.Calibration, null);
        return result;
    }
    catch (Exception ex)
    {
        ApplyLocalError(LocalErrorOwner.Calibration, ex.Message);
        throw;
    }
    finally
    {
        ExitMotionCommandUiScope();
    }
}

public async Task<bool> WaitForCalibrationCompletionAsync(
    TimeSpan timeout,
    IProgress<double>? progress = null,
    bool expectRunning = false)
{
    var deadline = DateTimeOffset.UtcNow + timeout;
    await using var previewClient = new D10PipeClient();
    while (DateTimeOffset.UtcNow < deadline)
    {
        double? ordinaryProgress = null;
        try
        {
            var state = await _client.GetStateAsync();
            ApplyServiceState(state, initializeProfile: false);

            if (!string.IsNullOrWhiteSpace(state.Snapshot.LastError) &&
                state.Snapshot.State is MotionRuntimeState.Connected or MotionRuntimeState.Running or MotionRuntimeState.Faulted)
            {
                ApplyLocalError(LocalErrorOwner.Calibration, null);
                return false;
            }

            if (expectRunning
                ? state.Snapshot.State == MotionRuntimeState.Running && state.Snapshot.MotionOverrideEnabled
                : state.Snapshot.State == MotionRuntimeState.Connected && state.Snapshot.HasSavedMotionCalibration &&
                    !state.Snapshot.MotionInputEnabled && !state.Snapshot.MotionOverrideEnabled &&
                    state.Snapshot.CalibrationProgress >= 1.0)
            {
                _profile = state.Profile.CloneValidated();
                progress?.Report(1.0);
                ApplyLocalError(LocalErrorOwner.Calibration, null);
                return true;
            }

            if (state.Snapshot.State == MotionRuntimeState.Calibrating)
            {
                // Keep 100% reserved for the completed operation after the Service commit.
                ordinaryProgress = Math.Min(state.Snapshot.CalibrationProgress, 0.99);
            }

            if (state.Snapshot.State is MotionRuntimeState.Faulted or MotionRuntimeState.Disconnected)
            {
                if (string.IsNullOrWhiteSpace(state.Snapshot.LastError))
                {
                    ApplyLocalizedError(LocalErrorOwner.Calibration, "Loc.B4.Error.CalibrationFailed", "陀螺仪校准未能完成。");
                }
                else
                {
                    ApplyLocalError(LocalErrorOwner.Calibration, null);
                }
                return false;
            }

        }
        catch (Exception ex)
        {
            ApplyConnectionError(ex);
            return false;
        }

        if (progress is null) { await Task.Delay(100); continue; }
        // Completion remains owned by the full-state poll. Only presentation is sampled faster.
        long windowStart = System.Diagnostics.Stopwatch.GetTimestamp();
        using var frames = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / 60));
        while (System.Diagnostics.Stopwatch.GetElapsedTime(windowStart).TotalMilliseconds < 100 &&
               await frames.WaitForNextTickAsync())
        {
            try
            {
                var live = await previewClient.GetLivePreviewAsync();
                if (live.State == MotionRuntimeState.Calibrating)
                    progress.Report(Math.Min(live.CalibrationProgress, 0.99));
            }
            catch
            {
                if (ordinaryProgress is double value) progress.Report(value);
                break;
            } // full-state poll retains connection and completion authority
        }
    }

    if (expectRunning)
        ApplyLocalizedError(LocalErrorOwner.MotionRuntime, "Loc.R4.Grip.EnableTimeout", "六轴启用超时，请自然握住手柄后重试。");
    else
        ApplyLocalizedError(LocalErrorOwner.Calibration, "Loc.B4.Error.CalibrationTimeout", "陀螺仪校准超时，请确认手柄保持水平静止后重试。");
    return false;
}

public void NavigateToPage(AppPage page)
{
    SelectedPage = page;
}

private async Task StopAsync()
{
    try
    {
        var state = await _client.StopMotionAsync();
        ApplyServiceState(state, initializeProfile: false);
    }
    catch (Exception ex)
    {
        ApplyConnectionError(ex);
    }
}

private Task MarkBlackBoxAsync() => MarkBlackBoxCoreAsync("ManualButton");

private async Task EnableEngineeringDiagnosticsAsync()
{
    try
    {
        if (!_engineeringDiagnosticsSupported)
        {
            ApplyLocalizedError(LocalErrorOwner.EngineeringDiagnostics, "Loc.B4.Error.EngineeringUnsupported", "当前运行的 D10MotionService 不支持 Batch11 Engineering Diagnostics；请关闭旧后台并重新启动当前版本。");
            return;
        }

        if (_snapshot.BlackBox.EngineeringFullCaptureEnabled ||
            _snapshot.BlackBox.EngineeringFullCapturePendingExport)
        {
            await _client.DisableEngineeringDiagnosticsAsync();
        }
        else
        {
            await _client.EnableEngineeringDiagnosticsAsync();
        }
        var state = await _client.RefreshAsync();
        ApplyServiceState(state, initializeProfile: false);
    }
    catch (Exception ex)
    {
        ApplyConnectionError(ex);
    }
}

private async Task MarkBlackBoxCoreAsync(string reason)
{
    try
    {
        MarkBlackBoxResult result = await _client.MarkBlackBoxAsync(reason);
        if (!result.Accepted)
        {
            ApplyLocalizedError(LocalErrorOwner.DiagnosticsSnapshot, "Loc.B4.Error.DiagnosticQueueFull", "诊断快照未被接受：后台导出队列已满或 Runtime 正在关闭，请稍后重试。");
            AppendLog("P0U diagnostic snapshot mark was rejected: the service export queue is full or Runtime is shutting down.");
            return;
        }

        AppendLog("P0U diagnostic snapshot was frozen and queued for service export.");
    }
    catch (Exception ex)
    {
        ApplyConnectionError(ex);
    }
}

    private MotionProfile BuildProfileFromEditor()
    {
        var profile = _profile.CloneValidated();
        profile.Name = string.IsNullOrWhiteSpace(ProfileName)
            ? throw new InvalidOperationException("配置名称不能为空。")
            : ProfileName.Trim();
        profile.ModifiedAt = DateTimeOffset.Now;
        profile.MotionMode = MotionMode;
        profile.AngleBindings = AngleSettings;
        profile.TiltActivationMode = TiltActivationMode;
        profile.TiltActivationInput = TiltActivationInput;
        profile.TiltTriggerThresholdPercent = TiltTriggerThresholdPercent;
        profile.TiltSecondaryActivationInput = TiltSecondaryActivationInput;
        profile.TiltSecondaryTriggerThresholdPercent = TiltSecondaryTriggerThresholdPercent;
        profile.GyroStickSpace = GyroStickSpace;
        profile.GyroStickFullScaleX = GyroStickFullScaleX;
        profile.GyroStickFullScaleY = GyroStickFullScaleY;
        profile.GyroStickInvertX = GyroStickInvertX;
        profile.GyroStickInvertY = GyroStickInvertY;
        profile.GyroStickActivationMode = GyroStickActivationMode;
        profile.GyroStickActivationInput = GyroStickActivationInput;
        profile.GyroStickTriggerThresholdPercent = GyroStickTriggerThresholdPercent;
        profile.GyroStickSecondaryActivationInput = GyroStickSecondaryActivationInput;
        profile.GyroStickSecondaryTriggerThresholdPercent = GyroStickSecondaryTriggerThresholdPercent;
        profile.GyroStickHorizontalEnabled = GyroStickHorizontalEnabled;
        profile.GyroStickVerticalEnabled = GyroStickVerticalEnabled;
        profile.GyroStickLowSpeedCutoff = GyroStickLowSpeedCutoff;
        profile.GyroStickAccelerationEnabled = GyroStickAccelerationEnabled;
        profile.GyroStickAccelerationStartDps = GyroStickAccelerationStartDps;
        profile.GyroStickAccelerationEndDps = GyroStickAccelerationEndDps;
        profile.GyroStickAccelerationMultiplier = GyroStickAccelerationMultiplier;
        profile.GyroStickTemporaryMultiplierEnabled = GyroStickTemporaryMultiplierEnabled;
        profile.GyroStickTemporaryMultiplierInput = GyroStickTemporaryMultiplierInput;
        profile.GyroStickTemporaryMultiplier = GyroStickTemporaryMultiplier;
        profile.GyroStickTemporaryTriggerThresholdPercent = GyroStickTemporaryTriggerThresholdPercent;
        profile.GyroStickRightStick = GyroStickRightStick;
        profile.GyroStickKeepMappedStick = GyroStickKeepMappedStick;
        profile.GyroStickZeroDps = GyroStickZeroDps;
        profile.GyroStickInnerPercent = GyroStickInnerPercent;
        profile.GyroStickOuterPercent = GyroStickOuterPercent;
        profile.GyroStickPower = GyroStickPower;
        profile.TiltKeepMappedStick = TiltKeepMappedStick;
        profile.MouseStickMask = MouseStickMask;
        profile.MouseActivationMode = MouseActivationMode;
        profile.MouseActivationInput = MouseActivationInput;
        profile.MouseTriggerThresholdPercent = MouseTriggerThresholdPercent;
        profile.MouseSecondaryActivationInput = MouseSecondaryActivationInput;
        profile.MouseSecondaryTriggerThresholdPercent = MouseSecondaryTriggerThresholdPercent;
        profile.MouseHorizontalEnabled = MouseHorizontalEnabled;
        profile.MouseVerticalEnabled = MouseVerticalEnabled;
        profile.MouseLowSpeedCutoff = MouseLowSpeedCutoff;
        profile.MouseAccelerationEnabled = MouseAccelerationEnabled;
        profile.MouseAccelerationStartDps = MouseAccelerationStartDps;
        profile.MouseAccelerationEndDps = MouseAccelerationEndDps;
        profile.MouseAccelerationMultiplier = MouseAccelerationMultiplier;
        profile.MouseTemporaryMultiplierEnabled = MouseTemporaryMultiplierEnabled;
        profile.MouseTemporaryMultiplierInput = MouseTemporaryMultiplierInput;
        profile.MouseTemporaryMultiplier = MouseTemporaryMultiplier;
        profile.MouseTemporaryTriggerThresholdPercent = MouseTemporaryTriggerThresholdPercent;
        profile.MouseMotionSpace = MouseMotionSpace;
        profile.MouseMotionSensitivityX = MouseMotionSensitivityX;
        profile.MouseMotionSensitivityY = MouseMotionSensitivityY;
        profile.MouseMotionInvertX = MouseMotionInvertX;
        profile.MouseMotionInvertY = MouseMotionInvertY;
        profile.TiltRightStick = TiltRightStick;
        profile.TiltHorizontalEnabled = TiltHorizontalEnabled;
        profile.TiltVerticalEnabled = TiltVerticalEnabled;
        profile.TiltHorizontalInverted = TiltHorizontalInverted;
        profile.TiltVerticalInverted = TiltVerticalInverted;
        profile.VerticalFullScaleDegrees = VerticalFullScaleDegrees;
        profile.VerticalDeadzoneDegrees = VerticalDeadzoneDegrees;
        profile.VerticalMidRangeBoostEnabled = VerticalMidRangeBoostEnabled;
        profile.VerticalMidRangeBoostStartDegrees = VerticalMidRangeBoostStartDegrees;
        profile.VerticalMidRangeBoostStrength = VerticalMidRangeBoostStrength;
        profile.FullScaleDegrees = FullScaleDegrees;
        profile.DeadzoneDegrees = DeadzoneDegrees;
        profile.FilterTauSeconds = FilterTauSeconds;
        profile.GyroCountsPerDps = GyroCountsPerDps;
        profile.VelocityLeadEnabled = VelocityLeadEnabled;
        profile.VelocityLeadTimeSeconds = VelocityLeadTimeSeconds;
        profile.VelocityLeadMaximumDegrees = VelocityLeadMaximumDegrees;
        profile.MidRangeBoostEnabled = MidRangeBoostEnabled;
        profile.MidRangeBoostStartDegrees = MidRangeBoostStartDegrees;
        profile.MidRangeBoostStrength = MidRangeBoostStrength;
        profile.CenterCalibrationSeconds = 3.0;
        profile.MotionInputEnabled = MotionInputEnabled;
        profile.WirelessEp0BudgetHz = WirelessReportRatePolicy.TotalBudgetHz;
        profile.WirelessMotionRateHz = WirelessReportRatePolicy.FormalMotionRateHz;
        profile.WirelessSpecialRateHz = WirelessReportRatePolicy.FormalSpecialRateHz;
        profile.OutputCurve = MidRangeBoostEnabled ? "MidRangeBoost" : "Linear";
        profile.OutputLimit = 1.0;
        profile.Validate();
        return profile;
    }

    internal double HorizontalFullScaleEditMaximum => FullScaleDegrees > 90.0 ? 180.0 : 90.0;

    internal (double Minimum, double Maximum) MotionDisplayRawRange(string propertyName) => propertyName switch
    {
        "FullScaleDegrees" => (Math.Max(5, Math.BitIncrement(Math.Max(DeadzoneDegrees, MidRangeBoostStartDegrees))), HorizontalFullScaleEditMaximum),
        "VerticalFullScaleDegrees" => (Math.Max(5, Math.BitIncrement(Math.Max(VerticalDeadzoneDegrees, VerticalMidRangeBoostStartDegrees))), 90),
        "LinkedFullScaleDegrees" => (Math.Max(5, Math.BitIncrement(Math.Max(Math.Max(DeadzoneDegrees, VerticalDeadzoneDegrees),
            Math.Max(MidRangeBoostStartDegrees, VerticalMidRangeBoostStartDegrees)))), 90),
        "MouseMotionSensitivityX" or "MouseMotionSensitivityY" or "LinkedMouseSensitivity" => (.01, 100),
        "GyroStickFullScaleX" or "GyroStickFullScaleY" or "LinkedGyroStickFullScale" => (30, 300),
        "GyroStickOuterPercent" => (0, 20),
        _ => throw new ArgumentOutOfRangeException(nameof(propertyName))
    };

    internal double MotionDisplayRawValue(string propertyName) => propertyName switch
    {
        "FullScaleDegrees" => FullScaleDegrees,
        "VerticalFullScaleDegrees" => VerticalFullScaleDegrees,
        "MouseMotionSensitivityX" => MouseMotionSensitivityX,
        "MouseMotionSensitivityY" => MouseMotionSensitivityY,
        "GyroStickFullScaleX" => GyroStickFullScaleX,
        "GyroStickFullScaleY" => GyroStickFullScaleY,
        "GyroStickOuterPercent" => GyroStickOuterPercent,
        _ => throw new ArgumentOutOfRangeException(nameof(propertyName))
    };

    public bool TryCommitEngineeringMotionNumericEdit(string propertyName, double value, out LocalizedMessage? error)
    {
        try
        {
            if (!double.IsFinite(value))
            {
                error = new LocalizedMessage("Loc.R1.MotionValidation.Finite", "请输入有限的数字。");
                return false;
            }

            MotionProfile candidate = BuildProfileFromEditor();
            if (propertyName == nameof(FullScaleDegrees) && value > HorizontalFullScaleEditMaximum)
                throw new MotionNumericValidationException(nameof(FullScaleDegrees), "横向满输出角超出可编辑范围。");
            switch (propertyName)
            {
                case "LinkedFullScaleDegrees": candidate.FullScaleDegrees = candidate.VerticalFullScaleDegrees = value; break;
                case "LinkedDeadzoneDegrees": candidate.DeadzoneDegrees = candidate.VerticalDeadzoneDegrees = value; break;
                case "LinkedMidRangeBoostStartDegrees": candidate.MidRangeBoostStartDegrees = candidate.VerticalMidRangeBoostStartDegrees = value; break;
                case "LinkedMidRangeBoostStrength": candidate.MidRangeBoostStrength = candidate.VerticalMidRangeBoostStrength = value; break;
                case "LinkedMidRangeBoostEnabled": candidate.MidRangeBoostEnabled = candidate.VerticalMidRangeBoostEnabled = value != 0; candidate.OutputCurve = value != 0 ? "MidRangeBoost" : "Linear"; break;
                case nameof(GyroStickFullScaleX): candidate.GyroStickFullScaleX = value; break;
                case nameof(GyroStickFullScaleY): candidate.GyroStickFullScaleY = value; break;
                case nameof(GyroStickLowSpeedCutoff): candidate.GyroStickLowSpeedCutoff = value; break;
                case nameof(GyroStickAccelerationStartDps): candidate.GyroStickAccelerationStartDps = value; break;
                case nameof(GyroStickAccelerationEndDps): candidate.GyroStickAccelerationEndDps = value; break;
                case nameof(GyroStickAccelerationMultiplier): candidate.GyroStickAccelerationMultiplier = value; break;
                case nameof(GyroStickTemporaryMultiplier): candidate.GyroStickTemporaryMultiplier = value; break;
                case nameof(GyroStickZeroDps): candidate.GyroStickZeroDps = value; break;
                case nameof(GyroStickInnerPercent): candidate.GyroStickInnerPercent = value; break;
                case nameof(GyroStickOuterPercent): candidate.GyroStickOuterPercent = value; break;
                case nameof(GyroStickPower): candidate.GyroStickPower = value; break;
                case "LinkedGyroStickFullScale": candidate.GyroStickFullScaleX = candidate.GyroStickFullScaleY = value; break;
                case nameof(MouseMotionSensitivityX): candidate.MouseMotionSensitivityX = value; break;
                case "LinkedMouseSensitivity": candidate.MouseMotionSensitivityX = candidate.MouseMotionSensitivityY = value; break;
                case nameof(MouseLowSpeedCutoff): candidate.MouseLowSpeedCutoff = value; break;
                case nameof(MouseAccelerationStartDps): candidate.MouseAccelerationStartDps = value; break;
                case nameof(MouseAccelerationEndDps): candidate.MouseAccelerationEndDps = value; break;
                case nameof(MouseAccelerationMultiplier): candidate.MouseAccelerationMultiplier = value; break;
                case nameof(MouseTemporaryMultiplier): candidate.MouseTemporaryMultiplier = value; break;
                case nameof(MouseMotionSensitivityY): candidate.MouseMotionSensitivityY = value; break;
                case nameof(VerticalFullScaleDegrees): candidate.VerticalFullScaleDegrees = value; break;
                case nameof(VerticalDeadzoneDegrees): candidate.VerticalDeadzoneDegrees = value; break;
                case nameof(VerticalMidRangeBoostStartDegrees): candidate.VerticalMidRangeBoostStartDegrees = value; break;
                case nameof(VerticalMidRangeBoostStrength): candidate.VerticalMidRangeBoostStrength = value; break;
                case nameof(FullScaleDegrees): candidate.FullScaleDegrees = value; break;
                case nameof(DeadzoneDegrees): candidate.DeadzoneDegrees = value; break;
                case nameof(FilterTauSeconds): candidate.FilterTauSeconds = value; break;
                case nameof(GyroCountsPerDps): candidate.GyroCountsPerDps = value; break;
                case nameof(VelocityLeadTimeSeconds): candidate.VelocityLeadTimeSeconds = value; break;
                case nameof(VelocityLeadMaximumDegrees): candidate.VelocityLeadMaximumDegrees = value; break;
                case nameof(MidRangeBoostStartDegrees): candidate.MidRangeBoostStartDegrees = value; break;
                case nameof(MidRangeBoostStrength): candidate.MidRangeBoostStrength = value; break;
                default: error = new LocalizedMessage("Loc.R1.MotionValidation.Unknown", "未知的六轴参数。"); return false;
            }
            candidate.Validate();

            switch (propertyName)
            {
                case "LinkedFullScaleDegrees": FullScaleDegrees = VerticalFullScaleDegrees = value; break;
                case "LinkedDeadzoneDegrees": DeadzoneDegrees = VerticalDeadzoneDegrees = value; break;
                case "LinkedMidRangeBoostStartDegrees": MidRangeBoostStartDegrees = VerticalMidRangeBoostStartDegrees = value; break;
                case "LinkedMidRangeBoostStrength": MidRangeBoostStrength = VerticalMidRangeBoostStrength = value; break;
                case "LinkedMidRangeBoostEnabled": MidRangeBoostEnabled = VerticalMidRangeBoostEnabled = value != 0; break;
                case nameof(GyroStickFullScaleX): GyroStickFullScaleX = value; break;
                case nameof(GyroStickFullScaleY): GyroStickFullScaleY = value; break;
                case nameof(GyroStickLowSpeedCutoff): GyroStickLowSpeedCutoff = value; break;
                case nameof(GyroStickAccelerationStartDps): GyroStickAccelerationStartDps = value; break;
                case nameof(GyroStickAccelerationEndDps): GyroStickAccelerationEndDps = value; break;
                case nameof(GyroStickAccelerationMultiplier): GyroStickAccelerationMultiplier = value; break;
                case nameof(GyroStickTemporaryMultiplier): GyroStickTemporaryMultiplier = value; break;
                case nameof(GyroStickZeroDps): GyroStickZeroDps = value; break;
                case nameof(GyroStickInnerPercent): GyroStickInnerPercent = value; break;
                case nameof(GyroStickOuterPercent): GyroStickOuterPercent = value; break;
                case nameof(GyroStickPower): GyroStickPower = value; break;
                case "LinkedGyroStickFullScale": GyroStickFullScaleX = GyroStickFullScaleY = value; break;
                case nameof(MouseMotionSensitivityX): MouseMotionSensitivityX = value; break;
                case "LinkedMouseSensitivity": MouseMotionSensitivityX = MouseMotionSensitivityY = value; break;
                case nameof(MouseLowSpeedCutoff): MouseLowSpeedCutoff = value; break;
                case nameof(MouseAccelerationStartDps): MouseAccelerationStartDps = value; break;
                case nameof(MouseAccelerationEndDps): MouseAccelerationEndDps = value; break;
                case nameof(MouseAccelerationMultiplier): MouseAccelerationMultiplier = value; break;
                case nameof(MouseTemporaryMultiplier): MouseTemporaryMultiplier = value; break;
                case nameof(MouseMotionSensitivityY): MouseMotionSensitivityY = value; break;
                case nameof(VerticalFullScaleDegrees): VerticalFullScaleDegrees = value; break;
                case nameof(VerticalDeadzoneDegrees): VerticalDeadzoneDegrees = value; break;
                case nameof(VerticalMidRangeBoostStartDegrees): VerticalMidRangeBoostStartDegrees = value; break;
                case nameof(VerticalMidRangeBoostStrength): VerticalMidRangeBoostStrength = value; break;
                case nameof(FullScaleDegrees): FullScaleDegrees = value; break;
                case nameof(DeadzoneDegrees): DeadzoneDegrees = value; break;
                case nameof(FilterTauSeconds): FilterTauSeconds = value; break;
                case nameof(GyroCountsPerDps): GyroCountsPerDps = value; break;
                case nameof(VelocityLeadTimeSeconds): VelocityLeadTimeSeconds = value; break;
                case nameof(VelocityLeadMaximumDegrees): VelocityLeadMaximumDegrees = value; break;
                case nameof(MidRangeBoostStartDegrees): MidRangeBoostStartDegrees = value; break;
                case nameof(MidRangeBoostStrength): MidRangeBoostStrength = value; break;
            }

            error = null;
            return true;
        }
        catch (MotionNumericValidationException ex)
        {
            error = new LocalizedMessage("Loc.R1.MotionValidation." + ex.PropertyName, ex.Message);
            return false;
        }
        catch (Exception ex)
        {
            error = new LocalizedMessage("Loc.B4.Error.LocalDetail", "{0}",
                new UserFacingRawDetail(ex.Message, "Loc.B4.Profile.Validation.Invalid", "参数值无效。"));
            return false;
        }
    }

    public MotionProfile CaptureEngineeringMotionSnapshot(string profileName)
    {
        return CaptureEngineeringMotionSnapshotCore(profileName, allowRecovery: true);
    }

    internal MotionProfile CaptureCurrentEngineeringMotionSnapshot(string profileName)
        => CaptureEngineeringMotionSnapshotCore(profileName, allowRecovery: false);

    private MotionProfile CaptureEngineeringMotionSnapshotCore(string profileName, bool allowRecovery)
    {
        MotionProfile snapshot;
        try
        {
            snapshot = BuildProfileFromEditor();
        }
        catch when (allowRecovery)
        {
            snapshot = _profile.CloneValidated();
        }

        if (!string.IsNullOrWhiteSpace(profileName))
        {
            snapshot.Name = profileName.Trim();
        }

        // Motion on/off is a global runtime state controlled by M+短按↑ / GUI, never a Profile attribute.
        snapshot.MotionInputEnabled = false;
        snapshot.ModifiedAt = DateTimeOffset.Now;
        snapshot.Validate();
        return snapshot;
    }

    internal void RestoreEngineeringMotionDefaults()
    {
        MotionProfile profile = CaptureCurrentEngineeringMotionSnapshot(ProfileName);
        MotionProfile defaults = MotionProfile.CreateDefault();
        if (GyroStickMode)
        {
            profile.GyroStickFullScaleX = defaults.GyroStickFullScaleX;
            profile.GyroStickFullScaleY = defaults.GyroStickFullScaleY;
            profile.GyroStickInvertX = defaults.GyroStickInvertX;
            profile.GyroStickInvertY = defaults.GyroStickInvertY;
            profile.GyroStickHorizontalEnabled = defaults.GyroStickHorizontalEnabled;
            profile.GyroStickVerticalEnabled = defaults.GyroStickVerticalEnabled;
            profile.GyroStickLowSpeedCutoff = defaults.GyroStickLowSpeedCutoff;
            profile.GyroStickAccelerationEnabled = defaults.GyroStickAccelerationEnabled;
            profile.GyroStickAccelerationStartDps = defaults.GyroStickAccelerationStartDps;
            profile.GyroStickAccelerationEndDps = defaults.GyroStickAccelerationEndDps;
            profile.GyroStickAccelerationMultiplier = defaults.GyroStickAccelerationMultiplier;
            profile.GyroStickTemporaryMultiplierEnabled = defaults.GyroStickTemporaryMultiplierEnabled;
            profile.GyroStickTemporaryMultiplierInput = defaults.GyroStickTemporaryMultiplierInput;
            profile.GyroStickTemporaryMultiplier = defaults.GyroStickTemporaryMultiplier;
            profile.GyroStickTemporaryTriggerThresholdPercent = defaults.GyroStickTemporaryTriggerThresholdPercent;
            profile.GyroStickZeroDps = defaults.GyroStickZeroDps;
            profile.GyroStickInnerPercent = defaults.GyroStickInnerPercent;
            profile.GyroStickOuterPercent = defaults.GyroStickOuterPercent;
            profile.GyroStickPower = defaults.GyroStickPower;
            LoadEngineeringMotionSnapshot(profile, profile.Name);
            return;
        }
        if (MouseMotionMode)
        {
            profile.MouseMotionSensitivityX = defaults.MouseMotionSensitivityX;
            profile.MouseMotionSensitivityY = defaults.MouseMotionSensitivityY;
            profile.MouseMotionInvertX = defaults.MouseMotionInvertX;
            profile.MouseMotionInvertY = defaults.MouseMotionInvertY;
            profile.MouseHorizontalEnabled = defaults.MouseHorizontalEnabled;
            profile.MouseVerticalEnabled = defaults.MouseVerticalEnabled;
            profile.MouseLowSpeedCutoff = defaults.MouseLowSpeedCutoff;
            profile.MouseAccelerationEnabled = defaults.MouseAccelerationEnabled;
            profile.MouseAccelerationStartDps = defaults.MouseAccelerationStartDps;
            profile.MouseAccelerationEndDps = defaults.MouseAccelerationEndDps;
            profile.MouseAccelerationMultiplier = defaults.MouseAccelerationMultiplier;
            profile.MouseTemporaryMultiplierEnabled = defaults.MouseTemporaryMultiplierEnabled;
            profile.MouseTemporaryMultiplierInput = defaults.MouseTemporaryMultiplierInput;
            profile.MouseTemporaryMultiplier = defaults.MouseTemporaryMultiplier;
            profile.MouseTemporaryTriggerThresholdPercent = defaults.MouseTemporaryTriggerThresholdPercent;
            LoadEngineeringMotionSnapshot(profile, profile.Name);
            return;
        }
        profile.TiltKeepMappedStick = defaults.TiltKeepMappedStick;
        profile.TiltRightStick = defaults.TiltRightStick;
        profile.TiltHorizontalEnabled = defaults.TiltHorizontalEnabled;
        profile.TiltVerticalEnabled = defaults.TiltVerticalEnabled;
        profile.TiltHorizontalInverted = defaults.TiltHorizontalInverted;
        profile.TiltVerticalInverted = defaults.TiltVerticalInverted;
        profile.VerticalFullScaleDegrees = defaults.VerticalFullScaleDegrees;
        profile.VerticalDeadzoneDegrees = defaults.VerticalDeadzoneDegrees;
        profile.VerticalMidRangeBoostEnabled = defaults.VerticalMidRangeBoostEnabled;
        profile.VerticalMidRangeBoostStartDegrees = defaults.VerticalMidRangeBoostStartDegrees;
        profile.VerticalMidRangeBoostStrength = defaults.VerticalMidRangeBoostStrength;
        profile.FullScaleDegrees = defaults.FullScaleDegrees;
        profile.DeadzoneDegrees = defaults.DeadzoneDegrees;
        profile.FilterTauSeconds = defaults.FilterTauSeconds;
        profile.GyroCountsPerDps = defaults.GyroCountsPerDps;
        profile.VelocityLeadEnabled = defaults.VelocityLeadEnabled;
        profile.VelocityLeadTimeSeconds = defaults.VelocityLeadTimeSeconds;
        profile.VelocityLeadMaximumDegrees = defaults.VelocityLeadMaximumDegrees;
        profile.MidRangeBoostEnabled = defaults.MidRangeBoostEnabled;
        profile.MidRangeBoostStartDegrees = defaults.MidRangeBoostStartDegrees;
        profile.MidRangeBoostStrength = defaults.MidRangeBoostStrength;
        profile.OutputCurve = defaults.OutputCurve;
        LoadEngineeringMotionSnapshot(profile, profile.Name);
    }

    public void LoadEngineeringMotionSnapshot(MotionProfile profile, string profileName)
    {
        MotionProfile snapshot = (profile ?? MotionProfile.CreateDefault()).CloneValidated();
        snapshot.MotionInputEnabled = false;
        if (!string.IsNullOrWhiteSpace(profileName))
        {
            snapshot.Name = profileName.Trim();
        }

        _profile = snapshot.CloneValidated();
        _engineeringProfileAuthorityActive = true;
        CancelMouseInputCapture();
        MotionMode = _profile.MotionMode;
        AngleSettings = _profile.AngleBindings;
        TiltActivationMode = _profile.TiltActivationMode;
        TiltActivationInput = _profile.TiltActivationInput;
        TiltTriggerThresholdPercent = _profile.TiltTriggerThresholdPercent;
        TiltSecondaryActivationInput = _profile.TiltSecondaryActivationInput;
        TiltSecondaryTriggerThresholdPercent = _profile.TiltSecondaryTriggerThresholdPercent;
        GyroStickSpace = _profile.GyroStickSpace;
        GyroStickFullScaleX = _profile.GyroStickFullScaleX;
        GyroStickFullScaleY = _profile.GyroStickFullScaleY;
        GyroStickInvertX = _profile.GyroStickInvertX;
        GyroStickInvertY = _profile.GyroStickInvertY;
        GyroStickActivationMode = _profile.GyroStickActivationMode;
        GyroStickActivationInput = _profile.GyroStickActivationInput;
        GyroStickTriggerThresholdPercent = _profile.GyroStickTriggerThresholdPercent;
        GyroStickSecondaryActivationInput = _profile.GyroStickSecondaryActivationInput;
        GyroStickSecondaryTriggerThresholdPercent = _profile.GyroStickSecondaryTriggerThresholdPercent;
        GyroStickHorizontalEnabled = _profile.GyroStickHorizontalEnabled;
        GyroStickVerticalEnabled = _profile.GyroStickVerticalEnabled;
        GyroStickLowSpeedCutoff = _profile.GyroStickLowSpeedCutoff;
        GyroStickAccelerationEnabled = _profile.GyroStickAccelerationEnabled;
        GyroStickAccelerationStartDps = _profile.GyroStickAccelerationStartDps;
        GyroStickAccelerationEndDps = _profile.GyroStickAccelerationEndDps;
        GyroStickAccelerationMultiplier = _profile.GyroStickAccelerationMultiplier;
        GyroStickTemporaryMultiplierEnabled = _profile.GyroStickTemporaryMultiplierEnabled;
        GyroStickTemporaryMultiplierInput = _profile.GyroStickTemporaryMultiplierInput;
        GyroStickTemporaryMultiplier = _profile.GyroStickTemporaryMultiplier;
        GyroStickTemporaryTriggerThresholdPercent = _profile.GyroStickTemporaryTriggerThresholdPercent;
        GyroStickRightStick = _profile.GyroStickRightStick;
        GyroStickKeepMappedStick = _profile.GyroStickKeepMappedStick;
        GyroStickZeroDps = _profile.GyroStickZeroDps;
        GyroStickInnerPercent = _profile.GyroStickInnerPercent;
        GyroStickOuterPercent = _profile.GyroStickOuterPercent;
        GyroStickPower = _profile.GyroStickPower;
        TiltKeepMappedStick = _profile.TiltKeepMappedStick;
        MouseStickMask = _profile.MouseStickMask;
        MouseActivationMode = _profile.MouseActivationMode;
        MouseActivationInput = _profile.MouseActivationInput;
        MouseTriggerThresholdPercent = _profile.MouseTriggerThresholdPercent;
        MouseSecondaryActivationInput = _profile.MouseSecondaryActivationInput;
        MouseSecondaryTriggerThresholdPercent = _profile.MouseSecondaryTriggerThresholdPercent;
        MouseHorizontalEnabled = _profile.MouseHorizontalEnabled;
        MouseVerticalEnabled = _profile.MouseVerticalEnabled;
        MouseLowSpeedCutoff = _profile.MouseLowSpeedCutoff;
        MouseAccelerationEnabled = _profile.MouseAccelerationEnabled;
        MouseAccelerationStartDps = _profile.MouseAccelerationStartDps;
        MouseAccelerationEndDps = _profile.MouseAccelerationEndDps;
        MouseAccelerationMultiplier = _profile.MouseAccelerationMultiplier;
        MouseTemporaryMultiplierEnabled = _profile.MouseTemporaryMultiplierEnabled;
        MouseTemporaryMultiplierInput = _profile.MouseTemporaryMultiplierInput;
        MouseTemporaryMultiplier = _profile.MouseTemporaryMultiplier;
        MouseTemporaryTriggerThresholdPercent = _profile.MouseTemporaryTriggerThresholdPercent;
        MouseMotionSpace = _profile.MouseMotionSpace;
        MouseMotionSensitivityX = _profile.MouseMotionSensitivityX;
        MouseMotionSensitivityY = _profile.MouseMotionSensitivityY;
        MouseMotionInvertX = _profile.MouseMotionInvertX;
        MouseMotionInvertY = _profile.MouseMotionInvertY;
        TiltRightStick = _profile.TiltRightStick;
        TiltHorizontalEnabled = _profile.TiltHorizontalEnabled;
        TiltVerticalEnabled = _profile.TiltVerticalEnabled;
        TiltHorizontalInverted = _profile.TiltHorizontalInverted;
        TiltVerticalInverted = _profile.TiltVerticalInverted;
        VerticalFullScaleDegrees = _profile.VerticalFullScaleDegrees;
        VerticalDeadzoneDegrees = _profile.VerticalDeadzoneDegrees;
        VerticalMidRangeBoostEnabled = _profile.VerticalMidRangeBoostEnabled;
        VerticalMidRangeBoostStartDegrees = _profile.VerticalMidRangeBoostStartDegrees;
        VerticalMidRangeBoostStrength = _profile.VerticalMidRangeBoostStrength;
        FullScaleDegrees = _profile.FullScaleDegrees;
        DeadzoneDegrees = _profile.DeadzoneDegrees;
        FilterTauSeconds = _profile.FilterTauSeconds;
        GyroCountsPerDps = _profile.GyroCountsPerDps;
        VelocityLeadEnabled = _profile.VelocityLeadEnabled;
        VelocityLeadTimeSeconds = _profile.VelocityLeadTimeSeconds;
        VelocityLeadMaximumDegrees = _profile.VelocityLeadMaximumDegrees;
        MidRangeBoostEnabled = _profile.MidRangeBoostEnabled;
        MidRangeBoostStartDegrees = _profile.MidRangeBoostStartDegrees;
        MidRangeBoostStrength = _profile.MidRangeBoostStrength;
        ProfileName = _profile.Name;
        _profileInitialized = true;
    }

    public async Task<MotionProfile?> CommitEngineeringMotionProfileAsync(
        MotionProfile requestedProfile,
        CancellationToken cancellationToken = default)
    {
        await _engineeringMotionSaveGate.WaitAsync(cancellationToken);
        try
        {
            if (!CanCommitEngineeringProfile)
            {
                ApplyLocalizedError(LocalErrorOwner.EngineeringProfile, "Loc.B4.Error.ProfileMotionBusy", "当前体感状态不允许切换配置；请先关闭六轴并等待校准/停止流程完成。");
                return null;
            }

            using IDisposable? writeLease = _fatalWriteGuard.TryEnterWrite();
            if (writeLease is null)
            {
                return null;
            }
            MotionProfile requested = (requestedProfile ?? MotionProfile.CreateDefault()).CloneValidated();
            requested.MotionInputEnabled = false;
            D10ServiceState state = await _client.SaveProfileAsync(requested, cancellationToken);
            MotionProfile verified = state.Profile.CloneValidated();
            verified.MotionInputEnabled = false;
            if (!EngineeringMotionProfilesEquivalent(requested, verified))
            {
                throw new InvalidDataException("后台六轴配置读回与事务目标不一致。");
            }

            ApplyServiceState(state, initializeProfile: false);
            _profile = verified.CloneValidated();
            _engineeringProfileAuthorityActive = true;
            ApplyLocalError(LocalErrorOwner.EngineeringProfile, null);
            return verified;
        }
        catch (Exception ex)
        {
            ApplyLocalizedError(LocalErrorOwner.EngineeringProfile, "Loc.B4.Error.ProfileSwitchFailed", $"配置切换失败：{RawDetail(ex.Message)}");
            return null;
        }
        finally
        {
            _engineeringMotionSaveGate.Release();
        }
    }

    private static bool EngineeringMotionProfilesEquivalent(MotionProfile left, MotionProfile right)
    {
        MotionProfile normalizedLeft = left.CloneValidated();
        MotionProfile normalizedRight = right.CloneValidated();
        normalizedLeft.ModifiedAt = DateTimeOffset.UnixEpoch;
        normalizedRight.ModifiedAt = DateTimeOffset.UnixEpoch;
        normalizedLeft.MotionInputEnabled = false;
        normalizedRight.MotionInputEnabled = false;
        return string.Equals(
            JsonSerializer.Serialize(normalizedLeft, D10PipeProtocol.JsonOptions),
            JsonSerializer.Serialize(normalizedRight, D10PipeProtocol.JsonOptions),
            StringComparison.Ordinal);
    }

    public Task<bool> TryPersistEngineeringMotionSnapshotAsync(
        string profileName,
        CancellationToken cancellationToken = default)
    {
        MotionProfile profile = CaptureEngineeringMotionSnapshot(profileName);
        return TryPersistEngineeringMotionSnapshotAsync(profile, cancellationToken);
    }

    public async Task<bool> TryPersistEngineeringMotionSnapshotAsync(
        MotionProfile requestedProfile,
        CancellationToken cancellationToken = default)
    {
        bool saveGateAcquired = false;
        try
        {
            await _engineeringMotionSaveGate.WaitAsync(cancellationToken);
            saveGateAcquired = true;
            // Profile-engine autosave must stay silent while the runtime path is unavailable.
            // The Workspace already owns the user's durable payload; Service persistence here is
            // only a last-applied cache synchronization of that exact durable snapshot.
            if (!_serviceConnected || !_snapshot.DevicePresent || !_snapshot.DriverOpen)
            {
                return false;
            }

            if (IsMotionCommandInFlight || MotionInputEnabled || IsMotionCalibrating || IsMotionRunning)
            {
                AppendLog("Engineering motion-profile service-cache sync is skipped while motion input is enabled; reconcile after motion is disabled.");
                return false;
            }

            using IDisposable? writeLease = _fatalWriteGuard.TryEnterWrite();
            if (writeLease is null)
            {
                return false;
            }
            MotionProfile profile = (requestedProfile ?? MotionProfile.CreateDefault()).CloneValidated();
            profile.MotionInputEnabled = false;
            D10ServiceState state = await _client.SaveProfileAsync(profile, cancellationToken);
            MotionProfile verified = state.Profile.CloneValidated();
            verified.MotionInputEnabled = false;
            if (!EngineeringMotionProfilesEquivalent(profile, verified))
            {
                throw new InvalidDataException("后台六轴配置读回与工作区 durable snapshot 不一致。");
            }

            // Engineering Workspace remains authoritative. ApplyServiceState intentionally does not
            // replace _profile while that authority is active, so a slower cache sync cannot rewind
            // a newer editor draft.
            ApplyServiceState(state, initializeProfile: false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (ex is TimeoutException && (!_serviceConnected || !_snapshot.DevicePresent || !_snapshot.DriverOpen))
            {
                return false;
            }

            if (ex is D10ServiceException &&
                ex.Message.Contains("暂不能保存六轴配置", StringComparison.Ordinal))
            {
                AppendLog("Profile cache sync was deferred during the motion transaction; the current motion transaction owns the final commit.");
                return false;
            }

            AppendLog($"Engineering motion-profile service-cache sync failed: {ex.Message}");
            return false;
        }
        finally
        {
            if (saveGateAcquired)
            {
                _engineeringMotionSaveGate.Release();
            }
        }
    }

    public async Task DrainEngineeringMotionSaveAsync(CancellationToken cancellationToken = default)
    {
        await _engineeringMotionSaveGate.WaitAsync(cancellationToken);
        _engineeringMotionSaveGate.Release();
    }

    private bool CanRefresh() =>
        _snapshot.State is not MotionRuntimeState.Running and
        not MotionRuntimeState.Calibrating and
        not MotionRuntimeState.Stopping;

    private bool CanEnable() => CanCalibrateMotion;

    private bool CanToggleMotionInputCommand() => CanToggleMotionInputUi;

    private bool CanStop() =>
        _snapshot.State is MotionRuntimeState.Running or MotionRuntimeState.Stopping;

    private bool CanMarkBlackBox() => _serviceConnected;
    private bool CanEnableEngineeringDiagnostics() =>
        _serviceConnected && _engineeringDiagnosticsSupported;

private void ApplyServiceState(D10ServiceState state, bool initializeProfile)
{
    _serviceConnected = true;
    _serviceStartedAt = state.ServiceStartedAt;
    _backendName = state.BackendName;
    _logPath = state.LogPath;
    _guiErrorAuthority.RuntimePresentation = null;
    _snapshot = state.Snapshot;
    ProcessShortcutGestureSnapshot(_snapshot);
    ApplyRuntimeConnectionKindToDriverInventory();
    SetWirelessAllocationRaw(
        state.Profile.WirelessMotionRateHz,
        state.Profile.WirelessSpecialRateHz);
    if (!string.IsNullOrWhiteSpace(_snapshot.OpenedDeviceInstanceId))
    {
        _selectedDeviceInstanceId = _snapshot.OpenedDeviceInstanceId;
    }
    if (initializeProfile && !_profileInitialized)
    {
        _profile = state.Profile.CloneValidated();
        CancelMouseInputCapture();
        MotionMode = _profile.MotionMode;
        AngleSettings = _profile.AngleBindings;
        TiltActivationMode = _profile.TiltActivationMode;
        TiltActivationInput = _profile.TiltActivationInput;
        TiltTriggerThresholdPercent = _profile.TiltTriggerThresholdPercent;
        TiltSecondaryActivationInput = _profile.TiltSecondaryActivationInput;
        TiltSecondaryTriggerThresholdPercent = _profile.TiltSecondaryTriggerThresholdPercent;
        GyroStickSpace = _profile.GyroStickSpace;
        GyroStickFullScaleX = _profile.GyroStickFullScaleX;
        GyroStickFullScaleY = _profile.GyroStickFullScaleY;
        GyroStickInvertX = _profile.GyroStickInvertX;
        GyroStickInvertY = _profile.GyroStickInvertY;
        GyroStickActivationMode = _profile.GyroStickActivationMode;
        GyroStickActivationInput = _profile.GyroStickActivationInput;
        GyroStickTriggerThresholdPercent = _profile.GyroStickTriggerThresholdPercent;
        GyroStickSecondaryActivationInput = _profile.GyroStickSecondaryActivationInput;
        GyroStickSecondaryTriggerThresholdPercent = _profile.GyroStickSecondaryTriggerThresholdPercent;
        GyroStickHorizontalEnabled = _profile.GyroStickHorizontalEnabled;
        GyroStickVerticalEnabled = _profile.GyroStickVerticalEnabled;
        GyroStickLowSpeedCutoff = _profile.GyroStickLowSpeedCutoff;
        GyroStickAccelerationEnabled = _profile.GyroStickAccelerationEnabled;
        GyroStickAccelerationStartDps = _profile.GyroStickAccelerationStartDps;
        GyroStickAccelerationEndDps = _profile.GyroStickAccelerationEndDps;
        GyroStickAccelerationMultiplier = _profile.GyroStickAccelerationMultiplier;
        GyroStickTemporaryMultiplierEnabled = _profile.GyroStickTemporaryMultiplierEnabled;
        GyroStickTemporaryMultiplierInput = _profile.GyroStickTemporaryMultiplierInput;
        GyroStickTemporaryMultiplier = _profile.GyroStickTemporaryMultiplier;
        GyroStickTemporaryTriggerThresholdPercent = _profile.GyroStickTemporaryTriggerThresholdPercent;
        GyroStickRightStick = _profile.GyroStickRightStick;
        GyroStickKeepMappedStick = _profile.GyroStickKeepMappedStick;
        GyroStickZeroDps = _profile.GyroStickZeroDps;
        GyroStickInnerPercent = _profile.GyroStickInnerPercent;
        GyroStickOuterPercent = _profile.GyroStickOuterPercent;
        GyroStickPower = _profile.GyroStickPower;
        TiltKeepMappedStick = _profile.TiltKeepMappedStick;
        MouseStickMask = _profile.MouseStickMask;
        MouseActivationMode = _profile.MouseActivationMode;
        MouseActivationInput = _profile.MouseActivationInput;
        MouseTriggerThresholdPercent = _profile.MouseTriggerThresholdPercent;
        MouseSecondaryActivationInput = _profile.MouseSecondaryActivationInput;
        MouseSecondaryTriggerThresholdPercent = _profile.MouseSecondaryTriggerThresholdPercent;
        MouseHorizontalEnabled = _profile.MouseHorizontalEnabled;
        MouseVerticalEnabled = _profile.MouseVerticalEnabled;
        MouseLowSpeedCutoff = _profile.MouseLowSpeedCutoff;
        MouseAccelerationEnabled = _profile.MouseAccelerationEnabled;
        MouseAccelerationStartDps = _profile.MouseAccelerationStartDps;
        MouseAccelerationEndDps = _profile.MouseAccelerationEndDps;
        MouseAccelerationMultiplier = _profile.MouseAccelerationMultiplier;
        MouseTemporaryMultiplierEnabled = _profile.MouseTemporaryMultiplierEnabled;
        MouseTemporaryMultiplierInput = _profile.MouseTemporaryMultiplierInput;
        MouseTemporaryMultiplier = _profile.MouseTemporaryMultiplier;
        MouseTemporaryTriggerThresholdPercent = _profile.MouseTemporaryTriggerThresholdPercent;
        MouseMotionSpace = _profile.MouseMotionSpace;
        MouseMotionSensitivityX = _profile.MouseMotionSensitivityX;
        MouseMotionSensitivityY = _profile.MouseMotionSensitivityY;
        MouseMotionInvertX = _profile.MouseMotionInvertX;
        MouseMotionInvertY = _profile.MouseMotionInvertY;
        TiltRightStick = _profile.TiltRightStick;
        TiltHorizontalEnabled = _profile.TiltHorizontalEnabled;
        TiltVerticalEnabled = _profile.TiltVerticalEnabled;
        TiltHorizontalInverted = _profile.TiltHorizontalInverted;
        TiltVerticalInverted = _profile.TiltVerticalInverted;
        VerticalFullScaleDegrees = _profile.VerticalFullScaleDegrees;
        VerticalDeadzoneDegrees = _profile.VerticalDeadzoneDegrees;
        VerticalMidRangeBoostEnabled = _profile.VerticalMidRangeBoostEnabled;
        VerticalMidRangeBoostStartDegrees = _profile.VerticalMidRangeBoostStartDegrees;
        VerticalMidRangeBoostStrength = _profile.VerticalMidRangeBoostStrength;
        FullScaleDegrees = _profile.FullScaleDegrees;
        DeadzoneDegrees = _profile.DeadzoneDegrees;
        FilterTauSeconds = _profile.FilterTauSeconds;
        GyroCountsPerDps = _profile.GyroCountsPerDps;
        VelocityLeadEnabled = _profile.VelocityLeadEnabled;
        VelocityLeadTimeSeconds = _profile.VelocityLeadTimeSeconds;
        VelocityLeadMaximumDegrees = _profile.VelocityLeadMaximumDegrees;
        MidRangeBoostEnabled = _profile.MidRangeBoostEnabled;
        MidRangeBoostStartDegrees = _profile.MidRangeBoostStartDegrees;
        MidRangeBoostStrength = _profile.MidRangeBoostStrength;
        ProfileName = _profile.Name;
        _profileInitialized = true;
    }

    if (!_engineeringProfileAuthorityActive)
    {
        _profile = state.Profile.CloneValidated();
    }
    ObserveMouseInputCapture();
    LogText = string.Join(Environment.NewLine, state.RecentLogLines);
    NotifySnapshotProperties();
    RaiseCommandStates();
}

private void ProcessShortcutGestureSnapshot(RuntimeSnapshot snapshot)
{
    ulong sequence = snapshot.ShortcutGestureSequence;
    if (!_shortcutGestureSequenceInitialized || sequence < _lastShortcutGestureSequence)
    {
        _shortcutGestureSequenceInitialized = true;
        _lastShortcutGestureSequence = sequence;
        return;
    }

    if (sequence == _lastShortcutGestureSequence)
    {
        return;
    }

    _lastShortcutGestureSequence = sequence;
    if (snapshot.ShortcutGestureMode != D10ShortcutGestureModeSnapshot.None &&
        snapshot.ShortcutGestureDirection != D10ShortcutDirectionSnapshot.None)
    {
        ShortcutGestureReceived?.Invoke(snapshot.ShortcutGestureMode, snapshot.ShortcutGestureDirection);
    }
}

private void ApplyConnectionError(Exception exception, LocalizedMessage? detail = null)
{
    _serviceConnected = false;
    _engineeringDiagnosticsSupported = false;
    _snapshot = _snapshot with
    {
        DriverOpen = false,
        DevicePresent = false,
        Ep81Ready = false,
        Ep83Ready = false,
        VirtualControllerConnected = false,
        RumbleBridgeActive = false,
        IsWirelessDevice = false,
        MotionInputEnabled = false,
        LxOverrideEnabled = false,
        MotionOverrideEnabled = false,
        State = MotionRuntimeState.Disconnected,
        LastError = $"无法连接 D10MotionService：{exception.Message}"
    };
    _guiErrorAuthority.RuntimePresentation = new LocalizedMessage("Loc.R1.Connection.Failed", "无法连接 D10MotionService：{0}",
        (object?)detail ?? (exception is ServiceCompatibilityException compatibility ? (object)compatibility.Presentation : RawDetail(exception.Message)));
    NotifySnapshotProperties();
    RaiseCommandStates();
}

    private enum LocalErrorOwner
    {
        LogFolder,
        DeviceRefresh,
        MotionInput,
        MotionRuntime,
        Calibration,
        EngineeringDiagnostics,
        DiagnosticsSnapshot,
        EngineeringProfile,
        EngineeringAutoSave
    }

    private sealed class GuiErrorAuthority
    {
        private LocalErrorOwner? _localOwner;
        private string _localIdentity = string.Empty;
        private LocalizedMessage? _localPresentation;
        private bool _localSupportsManualSave;
        private string _observedRuntimeMessage = string.Empty;
        public LocalizedMessage? RuntimePresentation { get; set; }
        private string _dismissedKey = string.Empty;

        public string Resolve(string? runtimeMessage, RuntimeBlockingReason blockingReason)
        {
            if (_localPresentation is not null)
            {
                return _localPresentation.Resolve();
            }

            return blockingReason switch
            {
                RuntimeBlockingReason.ViGEmBusMissing => B4L(
                    "Loc.V3_1.Error.ViGEmBusMissing",
                    "未检测到 ViGEmBus，PadLab 无法创建虚拟 Xbox 360 手柄。请先安装 ViGEmBus，然后重新启动 PadLab。"),
                RuntimeBlockingReason.WirelessFirmwareUnsupported => B4L(
                    "Loc.V3_1.Error.WirelessFirmwareUnsupported",
                    "当前 2.4G 接收器固件能力不受支持。PadLab 需要 V0.5ae（C0/5A + C0/5C）；请完成接收器固件更新后重新连接。"),
                _ => RuntimePresentation?.Resolve() ?? LocalizationService.UserFacingDetail(
                    runtimeMessage,
                    "Loc.B4.Error.RuntimeGeneric",
                    "后台报告了运行时错误；请查看诊断或日志中的原始详情。")
            };
        }

        public bool IsVisible(string? runtimeMessage, RuntimeBlockingReason blockingReason)
        {
            string message = Resolve(runtimeMessage, blockingReason);
            return !string.IsNullOrWhiteSpace(message) &&
                !string.Equals(CurrentKey(runtimeMessage), _dismissedKey, StringComparison.Ordinal);
        }

        public bool SupportsManualSave(string? runtimeMessage, RuntimeBlockingReason blockingReason) =>
            _localPresentation is not null &&
            _localSupportsManualSave &&
            IsVisible(runtimeMessage, blockingReason);

        public bool ApplyLocal(
            LocalErrorOwner owner,
            string? identity,
            LocalizedMessage? presentation,
            bool supportsManualSave)
        {
            if (presentation is null || string.IsNullOrWhiteSpace(identity))
            {
                if (_localOwner != owner)
                {
                    return false;
                }

                bool changed = _localOwner is not null || _localPresentation is not null;
                if (changed)
                {
                    ClearDismissalForCurrentLocal();
                }
                _localOwner = null;
                _localIdentity = string.Empty;
                _localPresentation = null;
                _localSupportsManualSave = false;
                return changed;
            }

            bool stateChanged =
                _localOwner != owner ||
                !string.Equals(_localIdentity, identity, StringComparison.Ordinal) ||
                !string.Equals(_localPresentation?.Key, presentation.Key, StringComparison.Ordinal) ||
                _localSupportsManualSave != supportsManualSave;
            if (stateChanged)
            {
                ClearDismissalForCurrentLocal();
            }
            _localOwner = owner;
            _localIdentity = identity;
            _localPresentation = presentation;
            _localSupportsManualSave = supportsManualSave;
            return stateChanged;
        }

        private void ClearDismissalForCurrentLocal()
        {
            if (_localOwner is not LocalErrorOwner owner || string.IsNullOrWhiteSpace(_localIdentity))
            {
                return;
            }

            string currentLocalKey = $"local:{owner}:{_localIdentity}";
            if (string.Equals(_dismissedKey, currentLocalKey, StringComparison.Ordinal))
            {
                _dismissedKey = string.Empty;
            }
        }

        public bool Dismiss(string? runtimeMessage)
        {
            string key = CurrentKey(runtimeMessage);
            if (string.IsNullOrWhiteSpace(key))
            {
                return false;
            }

            _dismissedKey = key;
            return true;
        }

        public void ObserveRuntime(string? runtimeMessage)
        {
            string normalized = string.IsNullOrWhiteSpace(runtimeMessage) ? string.Empty : runtimeMessage;
            if (!string.Equals(_observedRuntimeMessage, normalized, StringComparison.Ordinal))
            {
                string previousRuntimeKey = string.IsNullOrWhiteSpace(_observedRuntimeMessage)
                    ? string.Empty
                    : "runtime:" + _observedRuntimeMessage;
                if (string.Equals(_dismissedKey, previousRuntimeKey, StringComparison.Ordinal))
                {
                    _dismissedKey = string.Empty;
                }
                _observedRuntimeMessage = normalized;
            }

            if (string.IsNullOrWhiteSpace(CurrentRawAuthority(runtimeMessage)))
            {
                _dismissedKey = string.Empty;
            }
        }

        private string CurrentRawAuthority(string? runtimeMessage) =>
            _localPresentation is not null && !string.IsNullOrWhiteSpace(_localIdentity)
                ? _localIdentity
                : runtimeMessage ?? string.Empty;

        private string CurrentKey(string? runtimeMessage)
        {
            if (_localPresentation is not null && _localOwner is LocalErrorOwner owner && !string.IsNullOrWhiteSpace(_localIdentity))
            {
                return $"local:{owner}:{_localIdentity}";
            }

            return string.IsNullOrWhiteSpace(runtimeMessage)
                ? string.Empty
                : "runtime:" + runtimeMessage;
        }
    }

    private static int RoundToTen(int value) =>
        checked((int)(Math.Round(value / 10.0, MidpointRounding.AwayFromZero) * 10));

    private void SetWirelessAllocationRaw(int motion, int special)
    {
        bool formal =
            motion == WirelessReportRatePolicy.FormalMotionRateHz &&
            special == WirelessReportRatePolicy.FormalSpecialRateHz;
        if (!formal)
        {
            motion = Math.Clamp(RoundToTen(motion), 100, 270);
            special = WirelessReportRatePolicy.TotalBudgetHz - motion;
        }
        bool motionChanged = SetProperty(ref _wirelessMotionRateHz, motion, nameof(WirelessMotionRateHz));
        bool specialChanged = SetProperty(ref _wirelessSpecialRateHz, special, nameof(WirelessSpecialRateHz));
        if (motionChanged || specialChanged)
        {
            OnPropertyChanged(nameof(WirelessAllocationSummary));
        }
    }

    private static readonly string[] B4LocalizedPropertyNames =
    {
        nameof(CurrentPageTitle), nameof(CurrentPageSubtitle), nameof(WirelessHardwareCalibrationStatusText),
        nameof(HardwareCalibrationSectionTitle), nameof(HardwareCalibrationActionText), nameof(HardwareCalibrationStatusText),
        nameof(MotionInputToggleText), nameof(MotionInputStatusText), nameof(WirelessAllocationSummary), nameof(InputPathStatusText), nameof(MotionCalibrationBranch),
        nameof(ServiceConnectionText), nameof(BackendText), nameof(ConnectionMethodText), nameof(ServiceStartedText),
        nameof(ServiceUptimeText), nameof(LogPathText), nameof(ProfileMetadataText), nameof(RuntimeStateText),
        nameof(DriverStatusText), nameof(DeviceStatusText), nameof(DriverModeText), nameof(VirtualControllerStatusText),
        nameof(RumbleBridgeStatusText), nameof(FirmwareShortcutStatusText), nameof(HotplugStatusText), 
          nameof(Ep83StatusText), nameof(Ep81StatusText),
        nameof(CalibrationText), nameof(MotionConsumerEvidenceText), nameof(MotionAxisEvidenceText), nameof(HeartbeatCountText),
        nameof(VelocityLeadGateText), nameof(OutputModeText), nameof(TrajectoryText),
        nameof(OutputQueueText), nameof(VibrationText), nameof(LastDiagnosticText), nameof(DiagnosticCsvText),
        nameof(BlackBoxStateText), nameof(BlackBoxBufferText), nameof(EngineeringDiagnosticsText), nameof(EngineeringDiagnosticsActionText),
        nameof(LastError), nameof(ErrorVisibility), nameof(AutoSaveManualRetryVisibility)
    };

    private string ConnectionKindDisplay => IsWirelessConnection
        ? B4L("Loc.B4.Connection.Wireless", "2.4G")
        : B4L("Loc.B4.Connection.Wired", "有线");


    private static string B4L(string key, string fallback) => LocalizationService.GetText(key, fallback);
    private static string B4LF(string key, FormattableString fallback) => LocalizationService.FormatText(key, fallback);

    private void ApplyRuntimeConnectionKindToDriverInventory()
    {
        string? openedInstanceId = _snapshot.OpenedDeviceInstanceId;
        if (string.IsNullOrWhiteSpace(openedInstanceId) ||
            string.IsNullOrWhiteSpace(_snapshot.ConnectionKind) ||
            _driverDevices.Count == 0)
        {
            return;
        }

        bool isWired = _snapshot.ConnectionKind.Contains("Wired", StringComparison.OrdinalIgnoreCase) ||
            _snapshot.ConnectionKind.Contains("有线", StringComparison.OrdinalIgnoreCase);
        string normalizedKind = isWired ? "Wired" : "Receiver24G";
        string normalizedDisplay = isWired ? "D10 有线手柄" : "D10 2.4G 接收器";
        bool changed = false;

        DriverDeviceInfo[] updated = _driverDevices
            .Select(device =>
            {
                if (!device.InstanceId.Equals(openedInstanceId, StringComparison.OrdinalIgnoreCase))
                {
                    return device;
                }

                changed |= !device.ConnectionKind.Equals(normalizedKind, StringComparison.OrdinalIgnoreCase) ||
                    !device.DisplayName.Equals(normalizedDisplay, StringComparison.Ordinal);
                return device with
                {
                    ConnectionKind = normalizedKind,
                    DisplayName = normalizedDisplay
                };
            })
            .ToArray();

        if (!changed)
        {
            return;
        }

        _driverDevices = updated;
        OnPropertyChanged(nameof(DriverDevices));
    }

    private void ApplyDriverInventory(DriverModeQueryResult mode)
    {
        _driverDevices = mode.Devices ?? Array.Empty<DriverDeviceInfo>();
        if (_driverDevices.Count == 1)
        {
            _selectedDeviceInstanceId = _driverDevices[0].InstanceId;
        }
        OnPropertyChanged(nameof(DriverDevices));
        OnPropertyChanged(nameof(IsPhysicalDevicePresent));
    }

    public IReadOnlyList<DriverDeviceInfo> DriverDevices => _driverDevices;

    private static UserFacingRawDetail RawDetail(string? raw) => new(
        raw,
        "Loc.B4.RawDetail.Generic",
        "详细信息请查看诊断或日志中的原始记录。");

    private void ApplyLocalizedError(
        LocalErrorOwner owner,
        string key,
        string fallback,
        bool offerManualSave = false)
    {
        _guiErrorAuthority.ApplyLocal(
            owner,
            key,
            new LocalizedMessage(key, fallback),
            offerManualSave);
        OnPropertyChanged(nameof(LastError));
        OnPropertyChanged(nameof(ErrorVisibility));
        OnPropertyChanged(nameof(AutoSaveManualRetryVisibility));
    }

    private void ApplyLocalizedError(
        LocalErrorOwner owner,
        string key,
        FormattableString fallback,
        bool offerManualSave = false)
    {
        string identity = key + "|" + string.Join("|", fallback.GetArguments().Select(argument =>
            argument is UserFacingRawDetail detail ? detail.RawDetail : Convert.ToString(argument, CultureInfo.InvariantCulture)));
        _guiErrorAuthority.ApplyLocal(
            owner,
            identity,
            new LocalizedMessage(key, fallback.Format, fallback.GetArguments()),
            offerManualSave);
        OnPropertyChanged(nameof(LastError));
        OnPropertyChanged(nameof(ErrorVisibility));
        OnPropertyChanged(nameof(AutoSaveManualRetryVisibility));
    }

    private void ApplyLocalError(
        LocalErrorOwner owner,
        string? message,
        bool offerManualSave = false)
    {
        LocalizedMessage? presentation = string.IsNullOrWhiteSpace(message)
            ? null
            : new LocalizedMessage(
                "Loc.B4.Error.LocalDetail",
                "{0}",
                new UserFacingRawDetail(
                    message,
                    "Loc.B4.Error.LocalGeneric",
                    "操作未完成；请查看诊断或日志中的原始详情。"));
        if (!_guiErrorAuthority.ApplyLocal(owner, message, presentation, offerManualSave))
        {
            return;
        }

        OnPropertyChanged(nameof(LastError));
        OnPropertyChanged(nameof(ErrorVisibility));
        OnPropertyChanged(nameof(AutoSaveManualRetryVisibility));
    }

    private void AppendLog(string line)
    {
        _logLines.Enqueue(line);
        while (_logLines.Count > MaximumLogLines)
        {
            _logLines.Dequeue();
        }

        var builder = new StringBuilder();
        foreach (var item in _logLines)
        {
            builder.AppendLine(item);
        }

        LogText = builder.ToString();
    }

    private void NotifySnapshotProperties()
    {
        _ordinaryPreview = LivePreviewSnapshot.FromSnapshot(_snapshot);
        if (!_serviceConnected || !_snapshot.DevicePresent) _livePreview = null;
        // Runtime/service state and semantic GUI errors have separate authority.
        // A runtime refresh may reveal or clear its own error, but it cannot clear a
        // semantic local error owned by an unrelated GUI operation.
        _guiErrorAuthority.ObserveRuntime(_snapshot.LastError);

        OnPropertyChanged(nameof(IsServiceConnected));
        if (_livePreview is null) NotifyLivePreviewProperties();
        OnPropertyChanged(nameof(IsDriverOpen));
        OnPropertyChanged(nameof(IsPhysicalDevicePresent));
        OnPropertyChanged(nameof(IsP0URuntimeDevicePresent));
        OnPropertyChanged(nameof(CanEditInputMapping));
        OnPropertyChanged(nameof(CanRecordMacroInput));
        OnPropertyChanged(nameof(IsEp83Ready));
        OnPropertyChanged(nameof(IsEp81Ready));
        OnPropertyChanged(nameof(IsMotionRunning));
        OnPropertyChanged(nameof(CanRecenterMotion));
        OnPropertyChanged(nameof(IsMotionCalibrating));
        OnPropertyChanged(nameof(IsInputPathReady));
        OnPropertyChanged(nameof(InputPathStatusText));
        OnPropertyChanged(nameof(CanEnableMotion));
        OnPropertyChanged(nameof(MotionInputEnabled));
        OnPropertyChanged(nameof(HasSavedMotionCalibration));
        OnPropertyChanged(nameof(MotionCalibrationBranch));
        OnPropertyChanged(nameof(MotionInputToggleText));
        OnPropertyChanged(nameof(MotionInputStatusText));
        OnPropertyChanged(nameof(WirelessAllocationSummary));
        OnPropertyChanged(nameof(IsWirelessConnection));
        OnPropertyChanged(nameof(WirelessAllocationVisibility));
        OnPropertyChanged(nameof(OpenedDeviceInstanceId));
        OnPropertyChanged(nameof(WirelessHardwareCalibrationProductEligible));
        OnPropertyChanged(nameof(WirelessHardwareCalibrationState));
        OnPropertyChanged(nameof(WirelessHardwareCalibrationStatusText));
        OnPropertyChanged(nameof(WiredHardwareCalibrationProductEligible));
        OnPropertyChanged(nameof(WiredHardwareCalibrationState));
        OnPropertyChanged(nameof(HardwareCalibrationVisibility));
        OnPropertyChanged(nameof(HardwareCalibrationProductEligible));
        OnPropertyChanged(nameof(HardwareCalibrationPendingRestart));
        OnPropertyChanged(nameof(HardwareCalibrationBlocked));
        OnPropertyChanged(nameof(HardwareCalibrationHasExistingData));
        OnPropertyChanged(nameof(HardwareCalibrationSectionTitle));
        OnPropertyChanged(nameof(HardwareCalibrationActionText));
        OnPropertyChanged(nameof(HardwareCalibrationStatusText));
        OnPropertyChanged(nameof(CanCalibrateMotion));
        OnPropertyChanged(nameof(CanToggleMotionInputUi));
        OnPropertyChanged(nameof(CanEditMotionParameters));
        OnPropertyChanged(nameof(ServiceConnectionText));
        OnPropertyChanged(nameof(BackendText));
        OnPropertyChanged(nameof(ConnectionMethodText));
        OnPropertyChanged(nameof(ServiceStartedText));
        OnPropertyChanged(nameof(ServiceUptimeText));
        OnPropertyChanged(nameof(LogPathText));
        OnPropertyChanged(nameof(ProfileMetadataText));
        OnPropertyChanged(nameof(RuntimeStateText));
        OnPropertyChanged(nameof(IsOfficialMode));
        OnPropertyChanged(nameof(DriverStatusText));
        OnPropertyChanged(nameof(DeviceStatusText));
        OnPropertyChanged(nameof(DriverModeText));
        OnPropertyChanged(nameof(VirtualControllerStatusText));
        OnPropertyChanged(nameof(RumbleBridgeStatusText));
        OnPropertyChanged(nameof(FirmwareShortcutStatusText));
        OnPropertyChanged(nameof(HotplugStatusText));
        OnPropertyChanged(nameof(Ep83StatusText));
        OnPropertyChanged(nameof(Ep81StatusText));
        OnPropertyChanged(nameof(OpenedDevicePath));
        OnPropertyChanged(nameof(CalibrationText));

        OnPropertyChanged(nameof(SuccessCountText));
        OnPropertyChanged(nameof(TimeoutCountText));
        OnPropertyChanged(nameof(HeartbeatGapText));
        OnPropertyChanged(nameof(HeartbeatCountText));
        OnPropertyChanged(nameof(OutputModeText));
        OnPropertyChanged(nameof(OutputQueueText));
        OnPropertyChanged(nameof(RejectedAccelText));
        OnPropertyChanged(nameof(RejectedGyroText));
        OnPropertyChanged(nameof(ClampedDeltaText));
        OnPropertyChanged(nameof(LastDiagnosticText));
        OnPropertyChanged(nameof(DiagnosticCsvText));
        OnPropertyChanged(nameof(BlackBoxStateText));
        OnPropertyChanged(nameof(BlackBoxBufferText));
        OnPropertyChanged(nameof(EngineeringDiagnosticsText));
        OnPropertyChanged(nameof(EngineeringDiagnosticsActionText));
        OnPropertyChanged(nameof(BlackBoxLastTriggerText));
        OnPropertyChanged(nameof(BlackBoxExportText));
        OnPropertyChanged(nameof(LastError));
        OnPropertyChanged(nameof(ErrorVisibility));
        OnPropertyChanged(nameof(AutoSaveManualRetryVisibility));
    }

    private void RaiseCommandStates()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        EnableCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanEnableMotion));
        StopCommand.RaiseCanExecuteChanged();
        MarkBlackBoxCommand.RaiseCanExecuteChanged();
        EnableEngineeringDiagnosticsCommand.RaiseCanExecuteChanged();
        ToggleMotionInputCommand.RaiseCanExecuteChanged();
        OpenLogFolderCommand.RaiseCanExecuteChanged();
    }
}
