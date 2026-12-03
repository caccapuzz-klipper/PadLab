// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using D10MotionControl.Dialogs;
using D10MotionControl.Infrastructure;
using D10MotionControl.Localization;
using D10MotionControl.ViewModels;
using D10Motion.Protocol.Contracts;
using D10Motion.Protocol.Ipc;
using WpfBrush = System.Windows.Media.Brush;
using WpfDataObject = System.Windows.DataObject;
using WpfDataFormats = System.Windows.DataFormats;
using WpfDragDrop = System.Windows.DragDrop;
using WpfDragDropEffects = System.Windows.DragDropEffects;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfRadioButton = System.Windows.Controls.RadioButton;
using WpfColor = System.Windows.Media.Color;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfVerticalAlignment = System.Windows.VerticalAlignment;
using WpfRectangle = System.Windows.Shapes.Rectangle;
using IoPath = System.IO.Path;

using PadLab.Presentation;

namespace D10MotionControl;

public partial class MainWindow : Window
{
    private const int BlackBoxHotKeyId = 0xD105;
    private const int WmHotKey = 0x0312;
    private const int WmDeviceChange = 0x0219;
    private const int WmPowerBroadcast = 0x0218;
    private const int PbtApmSuspend = 0x0004;
    private const int PbtApmResumeSuspend = 0x0007;
    private const int PbtApmResumeAutomatic = 0x0012;
    private const int DbtDeviceNodesChanged = 0x0007;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VirtualKeyF8 = 0x77;
    private const string MappingDragDataFormat = "D10Motion.MappingTargetId";
    private const string AnalogBindingDragDataFormat = "D10Motion.AnalogBindingDefinition";
    private const string DigitalBindingDragDataFormat = "D10Motion.InputBindingDefinition";
    private const string MacroTimelineDragDataFormat = "D10Motion.MacroTimelineStep";

    private enum MappingTargetVisualState
    {
        Normal,
        Hover,
        Selected,
        Dimmed,
        DropCandidate
    }

    private enum GlobalGuiTransitionOwner
    {
        None,
        ProfileSwitch,
        MotionTransition,
        Exit
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    private readonly MainViewModel _viewModel;
    private readonly LocalizationService _localizationService;
    private readonly TrayIconManager _trayIcon;
    private bool _languageSwitchInProgress;
    private Func<string>? _macroEditorStatusResolver;
    private HwndSource? _windowSource;
    private bool _hotKeyRegistered;
    private bool _allowClose;
    // Exit only. Driver/Profile/Motion transactions are represented by _globalGuiTransitionOwner.
    private bool _exitInProgress;
    // Only the irreversible shutdown phase may suppress a later OS power notification.
    // Merely entering a reversible Exit admission must never swallow PBT_APMSUSPEND.
    private bool _exitShutdownCommitted;
    private bool _deviceSetupLaunchPending;
    private string? _deviceSetupRestoreTarget;
    private int _fatalSafeState;
    private GlobalGuiTransitionOwner _globalGuiTransitionOwner;
    private TaskCompletionSource<bool>? _globalGuiTransitionCompletion;
    private bool _calibrationFlowActive;
    private CancellationTokenSource? _deviceRefreshDebounce;
    private bool _deferredDeviceRefreshPending;
    private CancellationTokenSource? _mappingCompatibilityBannerCts;
    private DateTimeOffset _lastActivatedRefresh = DateTimeOffset.MinValue;
    private bool _initializationCompleted;
    private readonly CancellationTokenSource _applicationLifetime = new();
    private readonly CancellationTokenSource _startupCancellation = new();
    private readonly SemaphoreSlim _powerLifecycleGate = new(1, 1);
    private CancellationTokenSource? _powerResumeCancellation;
    private long _powerSuspendEpoch;
    private readonly DispatcherTimer _powerResumeRetryTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private Task? _initializationTask;
    // Power runtime availability and post-resume Profile reconciliation are separate states.
    // A restored Service must not remain globally treated as "suspended" only because a Macro
    // draft or another transient GUI condition delays the durable Workspace -> Runtime reconcile.
    private bool _powerRuntimeSuspended;
    private bool _powerResumeReconcilePending;
    private WpfPoint _mappingDragStartPoint;
    private D10InputSource? _mappingDragSource;
    private AnalogInputSource? _analogMappingDragSource;
    private FrameworkElement? _mappingDragSourceElement;
    private AnalogInputSource? _analogRightClickSource;
    private FrameworkElement? _analogRightClickElement;
    private D10InputSource? _digitalWheelRightClickSource;
    private FrameworkElement? _digitalWheelRightClickElement;
    private bool _syncingDigitalWheelRepeatPolicyUi;
    private bool _mappingDragWasStarted;
    private bool _suppressMappingClickOnRelease;
    private D10InputSource? _selectedMappingSource;
    private AnalogInputSource? _selectedAnalogMappingSource;
    private bool _isAnalogMappingMode;
    private Func<string>? _mappingInteractionHintResolver;
    private FrameworkElement? _selectedMappingTargetElement;
    private FrameworkElement? _hoveredMappingTargetElement;
    private FrameworkElement? _dragHoveredMappingTargetElement;
    private double _lastNormalOverviewImageWidth = 614.0;
    private double _lastNormalMappingViewboxWidth;
    private double _lastNormalMappingViewboxHeight;
    private double _lastNormalMappingSceneScale = 1.24;
    private bool _analogSettingsDragging;
    private WpfPoint _analogSettingsDragStartPoint;
    private double _analogSettingsDragStartLeft;
    private double _analogSettingsDragStartTop;
    private enum MacroRecordingSessionState
    {
        Idle,
        Starting,
        Active,
        Stopping,
        Recovering,
        Disconnected
    }

    private enum MacroDraftSessionStage
    {
        None,
        CreateName,
        CreateType,
        Editor
    }

    private MacroInputRecorder? _macroInputRecorder;
    private bool _macroModalKeyboardUiPassthrough;
    private readonly DispatcherTimer _macroRecordingTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private MacroRecordingSessionState _macroRecordingState;
    private long _macroRecordingGeneration;
    private bool _macroRecordingRefreshBusy;
    private long _macroRecordingStartedQpc;
    private long _macroRecordingBackendStartedQpc;
    private D10PipeClient? _macroRecordingClient;
    private CancellationTokenSource? _macroRecordingSessionCts;
    private CancellationTokenSource? _macroRecordingRefreshCts;
    private Task? _macroRecordingStartTask;
    private Task? _macroRecordingCloseTask;
    private bool _macroEditDisconnectedPending;
    private bool _macroEditCommitInProgress;
    private TaskCompletionSource<bool>? _macroEditCommitCompletion;
    private MacroDraftSessionStage _macroDraftStage;
    private AppPage? _macroPendingNavigationPage;
    private bool _macroNavigationResolutionInProgress;

    private bool IsMacroRecordingSessionEngaged =>
        _macroRecordingState is MacroRecordingSessionState.Starting
            or MacroRecordingSessionState.Active
            or MacroRecordingSessionState.Stopping
            or MacroRecordingSessionState.Recovering;

    private bool IsMacroDraftSessionActive =>
        _macroDraftStage != MacroDraftSessionStage.None && _macroEditCheckpoint is not null;

    private bool IsMacroProfileActivationBlocked =>
        IsMacroRecordingSessionEngaged || IsMacroDraftSessionActive;

    private bool IsGlobalGuiTransitionActive =>
        _globalGuiTransitionOwner != GlobalGuiTransitionOwner.None;

    private bool IsGlobalGuiTransitionOwnedBy(GlobalGuiTransitionOwner owner) =>
        _globalGuiTransitionOwner == owner;

    private bool IsFatalSafe => Volatile.Read(ref _fatalSafeState) != 0;

    private bool TryBeginGlobalGuiTransition(GlobalGuiTransitionOwner owner)
    {
        if (IsFatalSafe || owner == GlobalGuiTransitionOwner.None || IsGlobalGuiTransitionActive)
        {
            return false;
        }

        _globalGuiTransitionOwner = owner;
        _globalGuiTransitionCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // A durable Workspace writer may already be in its Service-cache leg when a global Runtime
        // transaction is admitted. Cancel only that disposable cache synchronization; the Workspace
        // commit itself remains authoritative and will be reconciled after the transaction releases.
        CancelEngineeringServiceCacheSynchronization();
        UpdateGlobalGuiTransitionUiState();
        return true;
    }

    private void EndGlobalGuiTransition(GlobalGuiTransitionOwner owner)
    {
        if (_globalGuiTransitionOwner != owner)
        {
            return;
        }

        TaskCompletionSource<bool>? completion = _globalGuiTransitionCompletion;
        _globalGuiTransitionCompletion = null;
        _globalGuiTransitionOwner = GlobalGuiTransitionOwner.None;
        UpdateGlobalGuiTransitionUiState();
        completion?.TrySetResult(true);

        // Global transactions may defer background obligations, but they must never silently
        // consume them. Replay from one authoritative release point instead of giving every
        // caller its own "was blocked" state machine. Use Dispatcher background priority so the
        // releasing transaction can finish its finally block before deferred work is admitted.
        _ = Dispatcher.BeginInvoke(
            new Action(ReplayDeferredGlobalGuiObligations),
            DispatcherPriority.Background);
    }

    private void UpdateGlobalGuiTransitionUiState()
    {
        bool busy = IsGlobalGuiTransitionActive;
        SidebarInteractionRoot.IsEnabled = !busy;
        MainInteractionRoot.IsEnabled = !busy;
        SetEngineeringProfileSwitchUiBusy(busy);
        UpdateLivePreviewSubscription();
    }

    private void ReplayDeferredGlobalGuiObligations()
    {
        if (!_initializationCompleted ||
            _powerRuntimeSuspended ||
            IsGlobalGuiTransitionActive ||
            _exitInProgress ||
            _applicationLifetime.IsCancellationRequested)
        {
            return;
        }

        ReplayEngineeringProfileDeferredWorkAfterGlobalTransition();

        if (_deferredDeviceRefreshPending)
        {
            _deferredDeviceRefreshPending = false;
            ScheduleAutoDeviceRefresh(TimeSpan.FromMilliseconds(50));
        }
    }
    private readonly ObservableCollection<MacroTimelineVisualItem> _macroRecordingLiveTimeline = new();
    private int _macroRecordingLastControllerEventCount = -1;
    private int _macroRecordingLastLocalEventCount = -1;
    private MacroPhase _macroEditorPhase = MacroPhase.Main;
    private MacroPlaybackMode _macroEditorPlaybackMode = MacroPlaybackMode.OnceOnPress;
    private bool _macroUpdatingPlaybackCombo;
    private bool _macroUpdatingDelayControls;
    private WpfPoint _macroTimelineDragStartPoint;
    private MacroStepEditorViewModel? _macroTimelinePointerStep;
    private MacroStepEditorViewModel? _macroSelectedTimelineStep;
    private MacroTimelineVisualItem? _macroSelectedDelayItem;
    private MacroTimelineVisualItem? _macroDropCandidateItem;
    private InputMappingEditCheckpoint? _macroEditCheckpoint;
    private bool _macroNavigationReentry;

    private sealed class MacroTargetChoice : INotifyPropertyChanged
    {
        private string _display;

        public MacroTargetChoice(string id, string display)
        {
            Id = id;
            _display = display;
        }

        public string Id { get; }
        public string Display
        {
            get => _display;
            private set
            {
                if (string.Equals(_display, value, StringComparison.Ordinal))
                {
                    return;
                }
                _display = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void RefreshDisplay(string display) => Display = display;
    }

    private sealed class MacroTimelineVisualItem : INotifyPropertyChanged
    {
        private bool _isSelected;
        private bool _showDropBefore;
        private bool _showDropAfter;

        internal MacroStepEditorViewModel? Step { get; init; }
        internal int EventIndex { get; init; } = -1;
        internal IReadOnlyList<MacroStepEditorViewModel> DelaySteps { get; set; } = Array.Empty<MacroStepEditorViewModel>();
        internal MacroStepEditorViewModel? NextEvent { get; init; }
        internal int DelayValue { get; set; }
        public bool IsDelayItem { get; init; }
        internal bool AutomaticDelay { get; set; }
        public string Label { get; init; } = string.Empty;
        public string DelayBeforeText { get; set; } = string.Empty;
        public string DelayKindText { get; set; } = string.Empty;
        internal void UpdateEditedDelay(MacroStepEditorViewModel step, int value)
        {
            DelaySteps = new[] { step };
            DelayValue = value;
            AutomaticDelay = false;
            IsStandaloneDelay = true;
            DelayBeforeText = $"{value} ms";
            DelayKindText = B3L("Loc.B3.Main.Macro.CustomDelay", "自定义等待");
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DelayBeforeText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DelayKindText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsStandaloneDelay)));
        }
        public bool ShowConnectorBefore { get; init; }
        public bool IsGamepad { get; init; }
        public bool IsKeyboard { get; init; }
        public bool IsMousePrimary { get; init; }
        public bool IsMouseLeft { get; init; }
        public bool IsMouseMiddle { get; init; }
        public bool IsMouseRight { get; init; }
        public bool IsFunctional { get; init; }
        public bool IsCombined { get; init; }
        public bool IsStandaloneDelay { get; set; }
        public bool IsPress { get; init; }
        public bool IsRelease { get; init; }
        public bool CanDrag => Step is not null && !IsStandaloneDelay;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public bool ShowDropBefore
        {
            get => _showDropBefore;
            set
            {
                if (_showDropBefore == value) return;
                _showDropBefore = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowDropBefore)));
            }
        }

        public bool ShowDropAfter
        {
            get => _showDropAfter;
            set
            {
                if (_showDropAfter == value) return;
                _showDropAfter = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowDropAfter)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed class MacroActionGroupModel
    {
        internal List<MacroStepEditorViewModel> PressSteps { get; } = new();
        internal HashSet<string> MemberIds { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> ReleasedIds { get; } = new(StringComparer.Ordinal);
        internal bool Sealed { get; set; }
    }

    private sealed class MacroCollapsedTokenModel
    {
        internal MacroActionGroupModel? Group { get; init; }
        internal MacroStepEditorViewModel? Step { get; init; }
        internal bool IsReleaseFallback { get; init; }
        internal bool IsExplicitDelay { get; init; }
    }

    public MainWindow(MainViewModel viewModel, LocalizationService localizationService)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _localizationService = localizationService ?? throw new ArgumentNullException(nameof(localizationService));
        DataContext = viewModel;
        InitializeDeviceScopeChrome();
        InitializeVibrationPage();
        _viewModel.InputMapping.EngineeringWorkspaceSaveHandler = PersistEngineeringWorkspaceAuthorityAsync;
        _viewModel.InputMapping.EngineeringWorkspaceDeferredSaveHandler = PersistEngineeringDeferredInputMappingAuthorityAsync;
        CaptureInitialEngineeringAutoSwitchForeground();
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _viewModel.ShortcutGestureReceived += ViewModel_ShortcutGestureReceived;
        _viewModel.InputMapping.EngineeringSnapshotChanged += InputMapping_EngineeringSnapshotChanged;
        _macroRecordingTimer.Tick += MacroRecordingTimer_Tick;
        _powerResumeRetryTimer.Tick += PowerResumeRetryTimer_Tick;
        AnalogScrollAxisSettingsPopup.DataContext = viewModel;
        _trayIcon = new TrayIconManager(
            () => Dispatcher.Invoke(RestoreFromTray),
            () => Dispatcher.Invoke(() => { _ = ExitApplicationAsync(); }));
        _trayIcon.Show();
        if (D10Motion.Protocol.Ipc.D10DeviceScope.InstanceId is { } scopedId)
        {
            _trayIcon.SetToolTip("PadLab — " + DescribeScopedDevice(scopedId));
        }

        IsVisibleChanged += (_, _) => UpdateLivePreviewSubscription();
        StateChanged += (_, _) => UpdateLivePreviewSubscription();
        Loaded += async (_, _) =>
        {
            UpdateLivePreviewSubscription();
            RefreshTiltResponseEditor();
            _initializationTask = InitializeApplicationAsync(_startupCancellation.Token);
            try
            {
                await _initializationTask;
            }
            catch (OperationCanceledException) when (_startupCancellation.IsCancellationRequested)
            {
            }
        };
        Activated += (_, _) =>
        {
            if (_initializationCompleted &&
                DateTimeOffset.UtcNow - _lastActivatedRefresh > TimeSpan.FromSeconds(2))
            {
                _lastActivatedRefresh = DateTimeOffset.UtcNow;
                ScheduleAutoDeviceRefresh(TimeSpan.FromMilliseconds(350));
            }
        };
        Deactivated += Window_Deactivated;
        SourceInitialized += OnSourceInitialized;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    private async Task InitializeApplicationAsync(CancellationToken cancellationToken)
    {
        await _viewModel.InitializeAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await InitializeEngineeringProfileAuthorityAsync();
        cancellationToken.ThrowIfCancellationRequested();
        _initializationCompleted = true;
        UpdateLivePreviewSubscription();
        if (!IsGlobalGuiTransitionActive &&
            !_exitInProgress &&
            !_powerRuntimeSuspended &&
            !_powerResumeReconcilePending &&
            !_applicationLifetime.IsCancellationRequested)
        {
            StartEngineeringAutoSwitchObserver();
        }
    }

    private void QueueMacroNavigationRequest(AppPage requestedPage)
    {
        _macroPendingNavigationPage = requestedPage;

        // Keep the draft visibly anchored to its calling page while its lifecycle decision is unresolved.
        _macroNavigationReentry = true;
        try
        {
            _viewModel.NavigateToPage(MacroOriginPage);
        }
        finally
        {
            _macroNavigationReentry = false;
        }

        if (!_macroNavigationResolutionInProgress)
        {
            _ = ResolveMacroNavigationRequestsAsync();
        }
    }

    private async Task ResolveMacroNavigationRequestsAsync()
    {
        if (_macroNavigationResolutionInProgress)
        {
            return;
        }

        _macroNavigationResolutionInProgress = true;
        try
        {
            while (_macroPendingNavigationPage is AppPage)
            {
                if (_macroEditCommitInProgress && _macroEditCommitCompletion is TaskCompletionSource<bool> commitCompletion)
                {
                    await commitCompletion.Task;
                }

                bool closed = MacroWorkspaceOverlay.Visibility != Visibility.Visible ||
                              await RequestMacroWorkspaceCloseAsync();
                if (!closed)
                {
                    // Cancel means cancel the navigation intent as well. A later click creates a new request.
                    _macroPendingNavigationPage = null;
                    return;
                }

                AppPage targetPage = _macroPendingNavigationPage ?? AppPage.InputMapping;
                _macroPendingNavigationPage = null;
                _macroNavigationReentry = true;
                try
                {
                    _viewModel.NavigateToPage(targetPage);
                }
                finally
                {
                    _macroNavigationReentry = false;
                }

                // Any request that arrived while close/commit was in flight replaced the pending
                // destination before targetPage was read, so the latest intent wins this resolution.
                break;
            }
        }
        finally
        {
            _macroNavigationResolutionInProgress = false;
            if (_macroPendingNavigationPage is not null &&
                MacroWorkspaceOverlay.Visibility == Visibility.Visible)
            {
                _ = ResolveMacroNavigationRequestsAsync();
            }
        }
    }

    private void HandleInputMappingPageLeave(AppPage requestedPage)
    {
        if (_viewModel.IsInputMappingPage)
        {
            return;
        }

        // Mapping quick actions/axis editors are page-scoped transient UI. Never let them survive
        // a navigation away from 按键与宏, even when Macro draft navigation later re-enters the page.
        CloseTransientMappingPopups();

        if (MacroWorkspaceOverlay.Visibility == Visibility.Visible && !_macroNavigationReentry && !_macroAngleOrigin.HasValue)
        {
            QueueMacroNavigationRequest(requestedPage);
        }
    }

    private bool CanEditInputMapping => _viewModel.CanEditInputMapping;

    private void MappingResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.InputMapping.ResetCommand.CanExecute(null))
        {
            return;
        }

        CloseTransientMappingPopups();
        if (!MappingResetDialog.Show(this))
        {
            return;
        }

        _viewModel.InputMapping.ResetCommand.Execute(null);
    }

    private void SecondaryActivationCapture_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleSecondaryActivationCapture();
    private void MouseInputCapture_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleMouseInputCapture();
    private void MouseTemporaryCapture_Click(object sender, RoutedEventArgs e) => _viewModel.ToggleMouseTemporaryCapture();

    private int _angleDirection;
    private int? _macroAngleOrigin;
    private bool _macroBindNewAngle;
    private AppPage MacroOriginPage => _macroAngleOrigin.HasValue ? AppPage.Motion : AppPage.InputMapping;
    private InputBindingKind _angleTargetKind;
    private bool _refreshingAngleEditor;
    private bool AngleEditorEditable => AngleBindingEditor?.Visibility == Visibility.Visible && !_refreshingAngleEditor && _viewModel.CanEditMotionParameters;
    private static string AngleDirectionName(int direction) => direction switch
    {
        0 => B4L("Loc.R9.Angle.Left", "左侧倾"), 1 => B4L("Loc.R9.Angle.Right", "右侧倾"),
        2 => B4L("Loc.R9.Angle.Forward", "前倾"), _ => B4L("Loc.R9.Angle.Back", "后倾")
    };
    private string AngleTargetName(MotionAngleBinding binding) => binding.Kind switch
    {
        InputBindingKind.Keyboard => B4L("Loc.B3.Mapping.Prefix.Keyboard", "键盘 · ") + InputMappingViewModel.GetKeyboardKeyDisplay((VirtualKeyboardKey)binding.Target, KeyboardModifier.None),
        InputBindingKind.Mouse => B4L("Loc.B3.Mapping.Prefix.Mouse", "鼠标 · ") + InputMappingViewModel.GetMouseActionDisplay((VirtualMouseAction)binding.Target),
        InputBindingKind.VirtualButton => B4L("Loc.B3.Mapping.Prefix.Gamepad", "手柄 · ") + InputMappingViewModel.GetVirtualButtonName((VirtualGamepadButton)binding.Target),
        InputBindingKind.Macro => B4L("Loc.R10.Angle.Macro", "宏") + " · " + (_viewModel.InputMapping.Macros.FirstOrDefault(m => m.Id == binding.MacroId)?.Name ?? B4L("Loc.R9.Angle.Unbound", "未绑定")),
        _ => B4L("Loc.R9.Angle.Unbound", "未绑定")
    };
    private void OpenAngleBindingEditor_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanEditMotionParameters) return;
        AngleBindingEditor.Visibility = Visibility.Visible;
        _angleDirection = 0;
        _angleTargetKind = _viewModel.AngleSettings.Get(0).Kind;
        RefreshAngleEditor();
    }
    private void CloseAngleBindingEditor(bool commit = false)
    {
        if (AngleBindingEditor.Visibility != Visibility.Visible) return;
        _viewModel.CancelAngleInputCapture();
        if (commit) CommitEngineeringProfileUiInputBarrier();
        AngleBindingEditor.Visibility = Visibility.Collapsed;
    }
    private void CloseAngleBindingEditor_Click(object sender, RoutedEventArgs e) => CloseAngleBindingEditor(true);
    private void AngleBindingBackdrop_Click(object sender, MouseButtonEventArgs e) => CloseAngleBindingEditor(true);
    private void RefreshAngleEditor()
    {
        _refreshingAngleEditor = true;
        try
        {
            MotionAngleSettings settings = _viewModel.AngleSettings;
            AngleGlobal.IsChecked = !settings.Hold; AngleHold.IsChecked = settings.Hold;
            AngleHoldSettings.Visibility = settings.Hold ? Visibility.Visible : Visibility.Collapsed;
            AngleActivationInput.ItemsSource = Enumerable.Range(0, 18).Select(i => new NamedOption<int>(i, i == 16 ? "LT" : i == 17 ? "RT" : InputMappingViewModel.GetSourceName((D10InputSource)i))).ToArray();
            AngleActivationInput.SelectedValue = settings.ActivationInput;
            AngleTriggerRow.Visibility = settings.ActivationInput >= 16 ? Visibility.Visible : Visibility.Collapsed;
            AngleTriggerThreshold.Value = settings.TriggerThresholdPercent;
            WpfRadioButton[] directions = [AngleDirection0, AngleDirection1, AngleDirection2, AngleDirection3];
            TextBlock[] summaries = [AngleDirectionSummary0, AngleDirectionSummary1, AngleDirectionSummary2, AngleDirectionSummary3];
            for (int i = 0; i < 4; i++)
            {
                MotionAngleBinding binding = settings.Get(i);
                directions[i].IsChecked = i == _angleDirection;
                summaries[i].Text = $"{AngleTargetName(binding)}\n{binding.Degrees}°";
            }
            MotionAngleBinding selected = settings.Get(_angleDirection);
            AngleSelectedDirection.Text = AngleDirectionName(_angleDirection);
            AngleTargetType.ItemsSource = new NamedOption<InputBindingKind>[]
            {
                new(InputBindingKind.Disabled, B4L("Loc.R9.Angle.Unbound", "未绑定")),
                new(InputBindingKind.Keyboard, B4L("Loc.R9.Angle.Keyboard", "键盘")),
                new(InputBindingKind.Mouse, B4L("Loc.R9.Angle.Mouse", "鼠标")),
                new(InputBindingKind.VirtualButton, B4L("Loc.R9.Angle.Gamepad", "手柄")),
                new(InputBindingKind.Macro, B4L("Loc.R10.Angle.Macro", "宏"))
            };
            AngleTargetType.SelectedValue = _angleTargetKind;
            AngleTarget.ItemsSource = _angleTargetKind switch
            {
                InputBindingKind.Keyboard => Enum.GetValues<VirtualKeyboardKey>().Where(x => x != VirtualKeyboardKey.None).Select(x => new NamedOption<int>((int)x, InputMappingViewModel.GetKeyboardKeyDisplay(x, KeyboardModifier.None))).ToArray(),
                InputBindingKind.Mouse => Enum.GetValues<VirtualMouseAction>().Where(InputMappingProfile.IsStatefulMouseButton).Select(x => new NamedOption<int>((int)x, InputMappingViewModel.GetMouseActionDisplay(x))).ToArray(),
                InputBindingKind.VirtualButton => Enum.GetValues<VirtualGamepadButton>().Select(x => new NamedOption<int>((int)x, InputMappingViewModel.GetVirtualButtonName(x))).ToArray(),
                InputBindingKind.Macro => _viewModel.InputMapping.Macros.Select(m => new NamedOption<Guid>(m.Id, m.Name)).ToArray(),
                _ => new[] { new NamedOption<int>(0, B4L("Loc.R9.Angle.Unbound", "未绑定")) }
            };
            AngleTarget.SelectedValue = selected.Kind == _angleTargetKind ?
                (_angleTargetKind == InputBindingKind.Macro ? (object?)selected.MacroId : selected.Target) : null;
            AngleCurrentTarget.Text = AngleTargetName(selected);
            AngleSingleActions.Visibility = _angleTargetKind == InputBindingKind.Macro ? Visibility.Collapsed : Visibility.Visible;
            AngleMacroActions.Visibility = _angleTargetKind == InputBindingKind.Macro ? Visibility.Visible : Visibility.Collapsed;
            AngleEditMacroButton.IsEnabled = AngleTarget.SelectedValue is Guid;
            RefreshAngleCapturePresentation();
            AngleTarget.IsEnabled = _angleTargetKind != InputBindingKind.Disabled;
            AngleDegrees.Value = selected.Degrees;
        }
        finally { _refreshingAngleEditor = false; }
    }
    private void AngleDirection_Click(object sender, RoutedEventArgs e)
    {
        if (!AngleEditorEditable) return;
        _viewModel.CancelAngleInputCapture();
        _angleDirection = int.Parse((string)((WpfRadioButton)sender).Tag, CultureInfo.InvariantCulture);
        _angleTargetKind = _viewModel.AngleSettings.Get(_angleDirection).Kind;
        RefreshAngleEditor();
    }
    private void AngleActivation_Click(object sender, RoutedEventArgs e)
    {
        if (!AngleEditorEditable) return;
        _viewModel.AngleSettings = _viewModel.AngleSettings with { Hold = AngleHold.IsChecked == true };
        RefreshAngleEditor();
    }
    private void AngleActivationInput_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!AngleEditorEditable || AngleActivationInput.SelectedValue is not int input) return;
        _viewModel.AngleSettings = _viewModel.AngleSettings with { ActivationInput = input };
        RefreshAngleEditor();
    }
    private void AngleTriggerThreshold_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AngleEditorEditable) _viewModel.AngleSettings = _viewModel.AngleSettings with { TriggerThresholdPercent = (int)e.NewValue };
    }
    private void AngleTargetType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!AngleEditorEditable || AngleTargetType.SelectedValue is not InputBindingKind kind) return;
        MotionAngleBinding old = _viewModel.AngleSettings.Get(_angleDirection);
        _viewModel.CancelAngleInputCapture();
        _angleTargetKind = kind;
        if (kind == InputBindingKind.Disabled && old.Kind != InputBindingKind.Disabled)
            _viewModel.AngleSettings = _viewModel.AngleSettings.WithDirection(_angleDirection, new MotionAngleBinding(InputBindingKind.Disabled, 0, old.Degrees));
        RefreshAngleEditor();
    }
    private void AngleTarget_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!AngleEditorEditable) return;
        MotionAngleBinding old = _viewModel.AngleSettings.Get(_angleDirection);
        if (_angleTargetKind == InputBindingKind.Macro && AngleTarget.SelectedValue is Guid id)
            _viewModel.AngleSettings = _viewModel.AngleSettings.WithDirection(_angleDirection, new MotionAngleBinding(InputBindingKind.Macro, 0, old.Degrees, id));
        else if (AngleTarget.SelectedValue is int target)
            _viewModel.AngleSettings = _viewModel.AngleSettings.WithDirection(_angleDirection, new MotionAngleBinding(_angleTargetKind, target, old.Degrees));
        else return;
        _viewModel.CancelAngleInputCapture();
        RefreshAngleEditor();
    }
    private void AngleDegrees_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!AngleEditorEditable) return;
        MotionAngleBinding old = _viewModel.AngleSettings.Get(_angleDirection);
        _viewModel.AngleSettings = _viewModel.AngleSettings.WithDirection(_angleDirection, old with { Degrees = (int)e.NewValue });
        TextBlock[] summaries = [AngleDirectionSummary0, AngleDirectionSummary1, AngleDirectionSummary2, AngleDirectionSummary3];
        summaries[_angleDirection].Text = $"{AngleTargetName(old)}\n{(int)e.NewValue}°";
    }
    private void RestoreAngleDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (!AngleEditorEditable) return;
        _viewModel.CancelAngleInputCapture();
        _viewModel.AngleSettings = new MotionAngleSettings();
        _angleTargetKind = InputBindingKind.Disabled;
        RefreshAngleEditor();
    }

    private void RefreshAngleCapturePresentation()
    {
        bool active = _viewModel.AngleCaptureInProgress;
        AngleCaptureRegion.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        // The cancel click must not steal capture focus before its Click handler runs.
        AngleCaptureButton.Focusable = !active;
        AngleCaptureButton.SetResourceReference(ContentControl.ContentProperty, active ? "Loc.R10.Angle.CancelCapture" : "Loc.R10.Angle.Capture");
    }

    private void AngleCaptureRegion_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _viewModel.CancelAngleInputCapture();
    }

    private void AngleCapture_Click(object sender, RoutedEventArgs e)
    {
        if (!AngleEditorEditable) return;
        if (_viewModel.AngleCaptureInProgress) { _viewModel.CancelAngleInputCapture(); return; }
        _viewModel.BeginAngleInputCapture(i =>
        {
            if (i >= 16 || !InputMappingProfile.TryGetPassThroughTarget((D10InputSource)i, out var target)) return false;
            BindCapturedAngle(InputBindingKind.VirtualButton, (int)target);
            return true;
        });
        AngleCaptureRegion.Focus();
    }

    private void BindCapturedAngle(InputBindingKind kind, int target)
    {
        MotionAngleBinding old = _viewModel.AngleSettings.Get(_angleDirection);
        _viewModel.CancelAngleInputCapture();
        _angleTargetKind = kind;
        _viewModel.AngleSettings = _viewModel.AngleSettings.WithDirection(_angleDirection, new MotionAngleBinding(kind, target, old.Degrees));
        RefreshAngleEditor();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AngleInputMessageSource { public int DeviceType; public int OriginId; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCurrentInputMessageSource(out AngleInputMessageSource source);

    private void AngleInputThreadFilter(ref MSG message, ref bool handled)
    {
        if (!handled && message.hwnd == _windowSource?.Handle &&
            TryCaptureAngleInput(message.message, message.wParam, message.lParam))
        {
            handled = true;
        }
    }

    private bool TryCaptureAngleInput(int message, IntPtr wParam, IntPtr lParam)
    {
        if (!_viewModel.AngleCaptureInProgress || !AngleEditorEditable) return false;
        bool keyboard = message is 0x0100 or 0x0104;
        bool mouse = message is 0x0201 or 0x0204 or 0x0207 or 0x020B;
        if ((!keyboard && !mouse) || !GetCurrentInputMessageSource(out var source)) return false;
        // Ignore synthetic presses in the GUI while waiting for a physical capture. A mapped
        // controller button may otherwise operate a GUI control before its snapshot is observed.
        if (source.OriginId == 2) return true;
        if (source.OriginId != 1) return false;
        if (keyboard)
        {
            long flags = lParam.ToInt64();
            if ((flags & (1L << 30)) != 0) return true;
            bool extended = (flags & (1L << 24)) != 0;
            int vk = wParam.ToInt32();
            vk = vk switch { 0x10 => ((flags >> 16) & 0xff) == 0x36 ? 0xA1 : 0xA0, 0x11 => extended ? 0xA3 : 0xA2, 0x12 => extended ? 0xA5 : 0xA4, _ => vk };
            if (MacroInputRecorder.TryMapKeyboardValue(vk, extended, out var key)) BindCapturedAngle(InputBindingKind.Keyboard, (int)key);
            return true;
        }
        HwndSource? window = _windowSource;
        if (window?.RootVisual is not UIElement root || window.CompositionTarget is not { } composition) return false;
        long coords = lParam.ToInt64();
        WpfPoint client = composition.TransformFromDevice.Transform(new WpfPoint((short)(coords & 0xffff), (short)((coords >> 16) & 0xffff)));
        WpfPoint local = AngleCaptureRegion.PointFromScreen(root.PointToScreen(client));
        if (local.X < 0 || local.Y < 0 || local.X >= AngleCaptureRegion.ActualWidth || local.Y >= AngleCaptureRegion.ActualHeight) return false;
        if (MacroInputRecorder.TryMapMouse(message, unchecked((uint)wParam.ToInt64()), out var action, out bool down) && down)
        {
            BindCapturedAngle(InputBindingKind.Mouse, (int)action);
            return true;
        }
        return false;
    }

    private void AngleSelectMacro_Click(object sender, RoutedEventArgs e)
    {
        if (!AngleEditorEditable) return;
        _viewModel.CancelAngleInputCapture();
        _angleTargetKind = InputBindingKind.Macro;
        RefreshAngleEditor();
    }

    private void AngleCreateMacro_Click(object sender, RoutedEventArgs e)
    {
        if (!AngleEditorEditable || !CanEditInputMapping || IsMacroDraftSessionActive) return;
        _macroAngleOrigin = _angleDirection;
        _macroBindNewAngle = true;
        CloseAngleBindingEditor(true);
        OpenMacroCreate_Click(sender, e);
    }

    private void AngleEditMacro_Click(object sender, RoutedEventArgs e)
    {
        if (!AngleEditorEditable || !CanEditInputMapping || IsMacroDraftSessionActive || AngleTarget.SelectedValue is not Guid id) return;
        var macro = _viewModel.InputMapping.Macros.FirstOrDefault(m => m.Id == id);
        if (macro is null) return;
        _macroAngleOrigin = _angleDirection;
        _macroBindNewAngle = false;
        CloseAngleBindingEditor(true);
        OpenMacroEditor(macro);
    }

    private void OpenMotionActivationEditor_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.BeginMotionActivationEditing();
        bool response = _viewModel.TiltMotionMode ? _viewModel.TiltResponseActivation : _viewModel.GyroStickMode ? _viewModel.GyroStickResponseActivation : _viewModel.MouseResponseActivation;
        MotionActivationEditorTitle.SetResourceReference(TextBlock.TextProperty, response ? "Loc.R7.MotionActivation.Settings" : "Loc.R7.MotionActivation.MultiplierSettings");
        MotionActivationEditor.Visibility = Visibility.Visible;
    }

    private void CloseMotionActivationEditor_Click(object sender, RoutedEventArgs e) => CloseMotionActivationEditor(true);
    private void MotionActivationBackdrop_Click(object sender, MouseButtonEventArgs e) => CloseMotionActivationEditor(true);

    private void CloseMotionActivationEditor(bool commitInput = false)
    {
        if (MotionActivationEditor.Visibility != Visibility.Visible) return;
        if (commitInput) CommitEngineeringProfileUiInputBarrier();
        MotionActivationEditor.Visibility = Visibility.Collapsed;
        _viewModel.EndMotionActivationEditing();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedPage) || e.PropertyName == nameof(MainViewModel.IsServiceConnected))
        {
            if (Dispatcher.CheckAccess()) UpdateLivePreviewSubscription();
            else Dispatcher.BeginInvoke(new Action(UpdateLivePreviewSubscription));
        }
        if (e.PropertyName == nameof(MainViewModel.VibrationPreview) || e.PropertyName == nameof(MainViewModel.IsVibrationPage))
        {
            if (Dispatcher.CheckAccess()) RefreshVibrationPreview();
            else Dispatcher.BeginInvoke(new Action(RefreshVibrationPreview));
        }
        if (e.PropertyName == nameof(MainViewModel.StickPreviewSnapshot) && IsVisible && WindowState != WindowState.Minimized && !IsGlobalGuiTransitionActive)
        {
            if (Dispatcher.CheckAccess()) RefreshStickPreview();
            else Dispatcher.BeginInvoke(new Action(RefreshStickPreview));
        }
        if (e.PropertyName == nameof(MainViewModel.AngleCaptureInProgress))
        {
            if (Dispatcher.CheckAccess()) RefreshAngleCapturePresentation();
            else Dispatcher.BeginInvoke(new Action(RefreshAngleCapturePresentation));
        }
        if (e.PropertyName == nameof(MainViewModel.IsMotionPage) && !_viewModel.IsMotionPage && _macroAngleOrigin.HasValue &&
            MacroWorkspaceOverlay.Visibility == Visibility.Visible && !_macroNavigationReentry)
        {
            QueueMacroNavigationRequest(_viewModel.SelectedPage);
            return;
        }
        if (e.PropertyName == nameof(MainViewModel.MotionMode) ||
            (e.PropertyName == nameof(MainViewModel.IsMotionPage) && !_viewModel.IsMotionPage) ||
            (e.PropertyName == nameof(MainViewModel.CanEditMotionParameters) && !_viewModel.CanEditMotionParameters))
        {
            if (Dispatcher.CheckAccess()) { CloseMotionActivationEditor(); CloseAngleBindingEditor(); }
            else Dispatcher.BeginInvoke(new Action(() => { CloseMotionActivationEditor(); CloseAngleBindingEditor(); }));
        }
        if (e.PropertyName == nameof(MainViewModel.MouseVelocityText) && IsVisible && WindowState != WindowState.Minimized && !IsGlobalGuiTransitionActive && _viewModel.IsMotionPage && _viewModel.MouseMotionMode)
        {
            if (Dispatcher.CheckAccess()) DrawMouseVelocity();
            else Dispatcher.BeginInvoke(new Action(DrawMouseVelocity));
        }
        if (e.PropertyName == nameof(MainViewModel.IsMotionPage))
        {
            if (_viewModel.IsMotionPage) RefreshTiltResponseEditor();
            else HideMotionSettingsBanner();
        }
        if (string.Equals(e.PropertyName, nameof(MainViewModel.IsInputMappingPage), StringComparison.Ordinal) &&
            !_viewModel.IsInputMappingPage)
        {
            AppPage requestedPage = _viewModel.SelectedPage;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => HandleInputMappingPageLeave(requestedPage)));
            }
            else
            {
                HandleInputMappingPageLeave(requestedPage);
            }
            return;
        }

        if (ShouldTrackEngineeringMotionProperty(e.PropertyName))
        {
            HandleActiveEngineeringMotionEditorChanged();
            if (!_suspendEngineeringProfileDraftSync && !_refreshingTiltSliders)
            {
                bool axisChanged = e.PropertyName == nameof(MainViewModel.TiltHorizontalEnabled) || e.PropertyName == nameof(MainViewModel.TiltVerticalEnabled);
                bool gyroAxisChanged = e.PropertyName == nameof(MainViewModel.GyroStickHorizontalEnabled) || e.PropertyName == nameof(MainViewModel.GyroStickVerticalEnabled) || e.PropertyName == nameof(MainViewModel.MotionMode);
                bool mouseAxisChanged = e.PropertyName == nameof(MainViewModel.MouseHorizontalEnabled) || e.PropertyName == nameof(MainViewModel.MouseVerticalEnabled);
                if (axisChanged || mouseAxisChanged || gyroAxisChanged || _viewModel.IsMotionPage)
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (axisChanged) SelectDefaultTiltCurveAxis();
                        if (mouseAxisChanged) SelectDefaultMouseCurveAxis();
                        if (gyroAxisChanged) SelectDefaultGyroStickCurveAxis();
                        RefreshTiltResponseEditor();
                    }), DispatcherPriority.DataBind);
            }
        }

        if (!string.Equals(e.PropertyName, nameof(MainViewModel.IsP0URuntimeDevicePresent), StringComparison.Ordinal) &&
            !string.Equals(e.PropertyName, nameof(MainViewModel.IsDriverOpen), StringComparison.Ordinal) &&
            !string.Equals(e.PropertyName, nameof(MainViewModel.IsServiceConnected), StringComparison.Ordinal))
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(HandleInputMappingDevicePresenceChanged));
            return;
        }

        HandleInputMappingDevicePresenceChanged();
    }

    private async void HandleInputMappingDevicePresenceChanged()
    {
        if (_powerRuntimeSuspended || IsGlobalGuiTransitionActive || _exitInProgress || _applicationLifetime.IsCancellationRequested)
        {
            _engineeringProfileReconcilePending = true;
            return;
        }

        bool deviceReady = _viewModel.CanCommitEngineeringProfile;
        if (!_initializationCompleted)
        {
            _engineeringProfileDeviceReady = deviceReady;
            return;
        }

        if (_viewModel.IsP0URuntimeDevicePresent)
        {
            if (_macroEditDisconnectedPending)
            {
                _macroEditDisconnectedPending = false;
                MacroDisconnectedPendingOverlay.Visibility = Visibility.Collapsed;
                SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.Reconnected", "手柄已重新连接，可以继续编辑宏草稿。"));
            }

            bool becameReady = deviceReady && !_engineeringProfileDeviceReady;
            _engineeringProfileDeviceReady = deviceReady;
            if (!deviceReady)
            {
                // A durable Workspace -> Service-cache reconciliation can become temporarily
                // ineligible while motion/calibration/another motion command owns the runtime.
                // Keep the independent retry alive instead of letting the one-shot timer die.
                if (_engineeringProfileReconcilePending && !_engineeringProfileReconcileAttemptInProgress)
                {
                    ScheduleEngineeringProfileReconcileRetry();
                }
                return;
            }

            bool retryDue = DateTimeOffset.UtcNow >= _engineeringProfileNextReconcileAttemptAt;
            if ((becameReady || _engineeringProfileReconcilePending) &&
                retryDue &&
                !_engineeringProfileReconcileAttemptInProgress)
            {
                _engineeringProfileReconcileAttemptInProgress = true;
                _engineeringProfileNextReconcileAttemptAt =
                    DateTimeOffset.UtcNow + EngineeringProfileReconcileRetryDelay;
                try
                {
                    if (_profileWorkspaceRequiresPayloadMigration && !_viewModel.InputMapping.IsLoaded)
                    {
                        try
                        {
                            using var loadTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            await _viewModel.InputMapping.EnsureLoadedAsync(loadTimeout.Token);
                        }
                        catch
                        {
                            // Supplemental-load failure is still a reconcile failure; keep the
                            // one-shot retry chain alive instead of leaving pending without a timer.
                            ScheduleEngineeringProfileReconcileRetry();
                            return;
                        }
                    }
                    if (_powerRuntimeSuspended || IsGlobalGuiTransitionActive || _exitInProgress || _applicationLifetime.IsCancellationRequested)
                    {
                        _engineeringProfileReconcilePending = true;
                        return;
                    }
                    TryMigrateLegacyEngineeringProfilePayloadsFromCurrentEditors();
                    bool reconciled = await ActivateEngineeringProfileAsync(
                        _engineeringActiveProfileId,
                        EngineeringProfileActivationMode.Reconcile,
                        showFailureBanner: false,
                        allowPowerLifecycleReconcile: true);
                    _engineeringProfileReconcilePending = !reconciled;
                    if (reconciled)
                    {
                        _engineeringProfileReconcileRetryTimer.Stop();
                        _engineeringProfileNextReconcileAttemptAt = DateTimeOffset.MinValue;
                    }
                    else
                    {
                        ScheduleEngineeringProfileReconcileRetry();
                    }
                }
                finally
                {
                    _engineeringProfileReconcileAttemptInProgress = false;
                }
            }
            return;
        }

        _engineeringProfileDeviceReady = false;
        _engineeringProfileReconcilePending = true;
        _engineeringProfileNextReconcileAttemptAt = DateTimeOffset.MinValue;

        if (IsMacroRecordingSessionEngaged)
        {
            _ = StopMacroRecordingSessionAsync(appendCapturedSteps: false);
        }

        if (MacroEditorPanel.Visibility == Visibility.Visible && _macroEditCheckpoint is not null)
        {
            _macroEditDisconnectedPending = true;
            MacroDisconnectedPendingOverlay.Visibility = Visibility.Visible;
            SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.Disconnected", "手柄已断开；当前宏草稿已冻结。可等待重连，或丢弃草稿退出。"));
        }

        // Never commit a half-edited value after the physical controller disappears.
        // Collapse every transient editor first, then clear both mouse and keyboard edit state.
        CloseTransientMappingPopups(commitFocusedPercentInput: false);
        HideMappingCompatibilityBanner();
        System.Windows.Input.Keyboard.ClearFocus();

        _mappingDragSource = null;
        _analogMappingDragSource = null;
        _mappingDragSourceElement = null;
        _mappingDragWasStarted = false;
        _suppressMappingClickOnRelease = false;
        _selectedMappingSource = null;
        _selectedAnalogMappingSource = null;
        _analogRightClickSource = null;
        _analogRightClickElement = null;
        _viewModel.InputMapping.ClearSelectedAnalogBinding();
        _selectedMappingTargetElement = null;
        _hoveredMappingTargetElement = null;
        _dragHoveredMappingTargetElement = null;
        MappingSelectedTargetText.Text = _isAnalogMappingMode ? B3L("Loc.B3.Main.Mapping.UnselectedAnalog", "未选择模拟轴") : B3L("Loc.B3.Main.Mapping.UnselectedDigital", "未选择物理按键");
        SetMappingInteractionHint(() => GetMappingInteractionHint(RearViewToggle.IsChecked == true));
        UpdateMappingTargetVisuals();
    }

    private void MappingPaletteTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfRadioButton tab || _isAnalogMappingMode)
        {
            return;
        }

        ApplyDigitalPaletteVisibility(tab.Tag?.ToString() ?? "buttons");
    }

    private void AnalogPaletteTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfRadioButton tab || !_isAnalogMappingMode)
        {
            return;
        }

        ApplyAnalogPaletteVisibility(tab.Tag?.ToString() ?? "analog-native");
    }

    private void ApplyDigitalPaletteVisibility(string category)
    {
        bool buttons = string.Equals(category, "buttons", StringComparison.OrdinalIgnoreCase);
        bool keyboard = string.Equals(category, "keyboard", StringComparison.OrdinalIgnoreCase);
        bool mouse = string.Equals(category, "mouse", StringComparison.OrdinalIgnoreCase);
        bool macros = string.Equals(category, "macros", StringComparison.OrdinalIgnoreCase);

        ButtonActionsPanel.Visibility = buttons ? Visibility.Visible : Visibility.Collapsed;
        StickDirectionPalettePanel.Visibility = Visibility.Collapsed;
        KeyboardActionsPanel.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        MouseActionsPanel.Visibility = mouse ? Visibility.Visible : Visibility.Collapsed;
        MacroActionsPanel.Visibility = macros ? Visibility.Visible : Visibility.Collapsed;
        AnalogNativeActionsPanel.Visibility = Visibility.Collapsed;
        AnalogMouseActionsPanel.Visibility = Visibility.Collapsed;
        AnalogMouseAxisActionsPanel.Visibility = Visibility.Collapsed;
    }

    private void ApplyAnalogPaletteVisibility(string category)
    {
        bool gamepadButtons = string.Equals(category, "analog-buttons", StringComparison.OrdinalIgnoreCase);
        bool mouseButtons = string.Equals(category, "analog-mouse-buttons", StringComparison.OrdinalIgnoreCase);
        bool keyboard = string.Equals(category, "analog-keyboard", StringComparison.OrdinalIgnoreCase);
        bool macros = string.Equals(category, "analog-macros", StringComparison.OrdinalIgnoreCase);
        bool native = string.Equals(category, "analog-native", StringComparison.OrdinalIgnoreCase);
        bool mouseAxis = string.Equals(category, "analog-mouse-axis", StringComparison.OrdinalIgnoreCase);

        // Analog mode deliberately reuses the existing discrete palettes for LT/RT,
        // while compatibility is enforced by CanAssignAnalogTarget at drop/click time.
        StickDirectionPalettePanel.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        ButtonActionsPanel.Visibility = gamepadButtons ? Visibility.Visible : Visibility.Collapsed;
        KeyboardActionsPanel.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        MouseActionsPanel.Visibility = Visibility.Collapsed;
        MacroActionsPanel.Visibility = macros ? Visibility.Visible : Visibility.Collapsed;
        AnalogNativeActionsPanel.Visibility = native ? Visibility.Visible : Visibility.Collapsed;
        AnalogMouseActionsPanel.Visibility = mouseButtons ? Visibility.Visible : Visibility.Collapsed;
        AnalogMouseAxisActionsPanel.Visibility = mouseAxis ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MappingModeSwitch_Click(object sender, RoutedEventArgs e)
    {
        _isAnalogMappingMode = MappingModeSwitch.IsChecked == true;
        ApplyMappingModePresentation();
    }

    private void ApplyMappingModePresentation()
    {
        DigitalPaletteTabs.Visibility = _isAnalogMappingMode ? Visibility.Collapsed : Visibility.Visible;
        AnalogPaletteTabs.Visibility = _isAnalogMappingMode ? Visibility.Visible : Visibility.Collapsed;
        DigitalMappingFooter.Visibility = Visibility.Visible;

        if (_isAnalogMappingMode)
        {
            string category = AnalogGamepadButtonPaletteTab.IsChecked == true
                ? "analog-buttons"
                : AnalogMouseButtonPaletteTab.IsChecked == true
                    ? "analog-mouse-buttons"
                    : AnalogKeyboardPaletteTab.IsChecked == true
                        ? "analog-keyboard"
                        : AnalogMacroPaletteTab.IsChecked == true
                            ? "analog-macros"
                            : AnalogNativePaletteTab.IsChecked == true
                                ? "analog-native"
                                : "analog-mouse-axis";
            ApplyAnalogPaletteVisibility(category);
        }
        else
        {
            string category = ButtonPaletteTab.IsChecked == true
                ? "buttons"
                : KeyboardPaletteTab.IsChecked == true
                    ? "keyboard"
                    : MousePaletteTab.IsChecked == true
                        ? "mouse"
                        : "macros";
            ApplyDigitalPaletteVisibility(category);
        }

        ButtonMappingModeLabel.Foreground = _isAnalogMappingMode
            ? (WpfBrush)FindResource("MutedBrush")
            : (WpfBrush)FindResource("TextBrush");
        AnalogMappingModeLabel.Foreground = _isAnalogMappingMode
            ? (WpfBrush)FindResource("TextBrush")
            : (WpfBrush)FindResource("MutedBrush");

        HideMappingCompatibilityBanner();
        ClearMappingSelection();
        ApplyMappingViewPresentation(RearViewToggle.IsChecked == true);
    }

    private void MappingViewToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfRadioButton toggle)
        {
            return;
        }

        bool rear = string.Equals(toggle.Tag?.ToString(), "rear", StringComparison.OrdinalIgnoreCase);
        ClearMappingSelection();
        ApplyMappingViewPresentation(rear);
    }

    private void ApplyMappingViewPresentation(bool rear)
    {
        FrontMappingView.Visibility = !_isAnalogMappingMode && !rear ? Visibility.Visible : Visibility.Collapsed;
        RearMappingView.Visibility = !_isAnalogMappingMode && rear ? Visibility.Visible : Visibility.Collapsed;
        AnalogFrontMappingView.Visibility = _isAnalogMappingMode && !rear ? Visibility.Visible : Visibility.Collapsed;
        AnalogRearMappingView.Visibility = _isAnalogMappingMode && rear ? Visibility.Visible : Visibility.Collapsed;
        SetMappingInteractionHint(() => GetMappingInteractionHint(RearViewToggle.IsChecked == true));
    }

    private void SetMappingInteractionHint(Func<string> resolver)
    {
        _mappingInteractionHintResolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        MappingInteractionHint.Text = resolver();
    }

    private string GetMappingInteractionHint(bool rear)
    {
        if (_isAnalogMappingMode)
        {
            return rear
                ? B3L("Loc.B3.Main.Mapping.AnalogRearHint", "模拟轴模式 · 背面：选择 LT / RT")
                : B3L("Loc.B3.Main.Mapping.AnalogFrontHint", "模拟轴模式 · 正面：选择左摇杆 / 右摇杆");
        }

        return rear
            ? B3L("Loc.B3.Main.Mapping.DigitalRearHint", "背面：选择 M1/M2 的按键轮廓、引导线或文字")
            : B3L("Loc.B3.Main.Mapping.DigitalFrontHint", "正面：选择按键轮廓、引导线或文字");
    }

    private void OpenMacroCreate_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditInputMapping || IsMacroDraftSessionActive)
        {
            return;
        }

        _macroEditCheckpoint = _viewModel.InputMapping.BeginDeferredEdit();
        _macroDraftStage = MacroDraftSessionStage.CreateName;
        MacroWorkspaceOverlay.Visibility = Visibility.Visible;
        MacroNameStepPanel.Visibility = Visibility.Visible;
        MacroTypeStepPanel.Visibility = Visibility.Collapsed;
        MacroEditorPanel.Visibility = Visibility.Collapsed;
        MacroDraftNameTextBox.Text = string.Empty;
        MacroDraftNameTextBox.BorderBrush = (WpfBrush)FindResource("BorderBrush");
        MacroDraftNameTextBox.ToolTip = null;
        MacroModeOnceRadio.IsChecked = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            MacroDraftNameTextBox.Focus();
            MacroDraftNameTextBox.CaretIndex = 0;
        }));
    }

    private async void CloseMacroWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (_macroDraftStage is MacroDraftSessionStage.CreateName or MacroDraftSessionStage.CreateType)
        {
            DiscardMacroDraftAndClose();
            return;
        }

        await RequestMacroWorkspaceCloseAsync();
    }

    private async Task<bool> RequestMacroWorkspaceCloseAsync()
    {
        if (_macroEditCommitInProgress)
        {
            return false;
        }

        if (_macroDraftStage is MacroDraftSessionStage.CreateName or MacroDraftSessionStage.CreateType)
        {
            return await RequestMacroCreateDraftExitAsync();
        }

        if (_macroDraftStage == MacroDraftSessionStage.Editor && _macroEditCheckpoint is not null)
        {
            return await RequestMacroEditorExitAsync();
        }

        if (IsMacroRecordingSessionEngaged)
        {
            await StopMacroRecordingSessionAsync(appendCapturedSteps: false);
        }

        CloseMacroWorkspaceVisual();
        return true;
    }

    private void CloseMacroWorkspaceVisual()
    {
        _macroDraftStage = MacroDraftSessionStage.None;
        HideMappingCompatibilityBanner();
        MacroWorkspaceOverlay.Visibility = Visibility.Collapsed;
        MacroNameStepPanel.Visibility = Visibility.Visible;
        MacroTypeStepPanel.Visibility = Visibility.Collapsed;
        MacroEditorPanel.Visibility = Visibility.Collapsed;
        MacroDisconnectedPendingOverlay.Visibility = Visibility.Collapsed;
        _macroEditDisconnectedPending = false;
        MacroAddActionPanel.Visibility = Visibility.Collapsed;
        _macroSelectedTimelineStep = null;
        _macroSelectedDelayItem = null;
        _macroTimelinePointerStep = null;
        _macroEditorStatusResolver = null;
        ClearMacroDropCandidate();
        int? returnDirection = _macroAngleOrigin;
        _macroAngleOrigin = null;
        _macroBindNewAngle = false;
        if (returnDirection is int direction && _viewModel.IsMotionPage && _viewModel.CanEditMotionParameters && _macroPendingNavigationPage is null)
        {
            _angleDirection = direction;
            _angleTargetKind = InputBindingKind.Macro;
            AngleBindingEditor.Visibility = Visibility.Visible;
            RefreshAngleEditor();
        }
    }

    private TaskCompletionSource<bool> BeginMacroEditCommitBarrier()
    {
        _macroEditCommitInProgress = true;
        MacroWorkspaceOverlay.IsEnabled = false;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _macroEditCommitCompletion = completion;
        return completion;
    }

    private void EndMacroEditCommitBarrier(TaskCompletionSource<bool> completion)
    {
        MacroWorkspaceOverlay.IsEnabled = true;
        _macroEditCommitInProgress = false;
        if (ReferenceEquals(_macroEditCommitCompletion, completion))
        {
            _macroEditCommitCompletion = null;
        }
        completion.TrySetResult(true);
    }

    private bool HasMacroCreateDraftChanges() =>
        _macroDraftStage == MacroDraftSessionStage.CreateType ||
        !string.IsNullOrWhiteSpace(MacroDraftNameTextBox.Text);

    private MacroPlaybackMode GetMacroCreateDraftPlaybackMode()
    {
        WpfRadioButton? selected = new[]
        {
            MacroModeOnceRadio,
            MacroModeHoldRadio,
            MacroModeToggleRadio,
            MacroModeSegmentedRadio,
            MacroModeToggleHoldRadio
        }.FirstOrDefault(radio => radio.IsChecked == true);

        return selected is not null && Enum.TryParse(selected.Tag?.ToString(), out MacroPlaybackMode mode)
            ? mode
            : MacroPlaybackMode.OnceOnPress;
    }

    private bool TryMaterializeMacroCreateDraft(out MacroEditorViewModel? macro)
    {
        macro = null;
        string typedName = MacroDraftNameTextBox.Text.Trim();
        string name = _macroDraftStage == MacroDraftSessionStage.CreateType
            ? MacroTypeDraftTitle.Text.Trim()
            : typedName.Length == 0 ? NextMacroDraftName() : typedName;

        if (_viewModel.InputMapping.Macros.Any(item =>
                string.Equals(item.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
        {
            MacroDraftNameTextBox.BorderBrush = (WpfBrush)FindResource("DangerBrush");
            MacroDraftNameTextBox.ToolTip = B3L("Loc.B3.Main.Macro.DuplicateName", "已经存在同名宏。");
            _macroDraftStage = MacroDraftSessionStage.CreateName;
            MacroNameStepPanel.Visibility = Visibility.Visible;
            MacroTypeStepPanel.Visibility = Visibility.Collapsed;
            MacroEditorPanel.Visibility = Visibility.Collapsed;
            MacroDraftNameTextBox.Focus();
            return false;
        }

        try
        {
            macro = _viewModel.InputMapping.CreateMacro(name, GetMacroCreateDraftPlaybackMode());
            return true;
        }
        catch (Exception ex)
        {
            MacroTypeDraftTitle.Text = B4Detail(ex.Message);
            return false;
        }
    }

    private void DiscardMacroDraftAndClose()
    {
        if (_macroEditCheckpoint is InputMappingEditCheckpoint checkpoint)
        {
            _viewModel.InputMapping.DiscardDeferredEdit(checkpoint);
            _macroEditCheckpoint = null;
        }
        CloseMacroWorkspaceVisual();
    }

    private async Task<bool> RequestMacroCreateDraftExitAsync()
    {
        if (_macroEditCheckpoint is not InputMappingEditCheckpoint checkpoint)
        {
            CloseMacroWorkspaceVisual();
            return true;
        }

        bool hasChanges = HasMacroCreateDraftChanges() || _viewModel.InputMapping.HasDeferredEditChanges(checkpoint);
        if (!hasChanges)
        {
            TaskCompletionSource<bool> completion = BeginMacroEditCommitBarrier();
            bool ended;
            try
            {
                ended = await _viewModel.InputMapping.CommitDeferredEditAsync(checkpoint);
            }
            finally
            {
                EndMacroEditCommitBarrier(completion);
            }
            if (!ended)
            {
                return false;
            }
            _macroEditCheckpoint = null;
            CloseMacroWorkspaceVisual();
            return true;
        }

        SaveChangesChoice choice = SaveChangesDialog.ShowForMacro(this);
        if (choice == SaveChangesChoice.Cancel)
        {
            return false;
        }
        if (choice == SaveChangesChoice.Discard)
        {
            DiscardMacroDraftAndClose();
            return true;
        }

        return await CommitMacroDraftAndCloseAsync();
    }

    private void CommitFocusedMacroEditorValues()
    {
        MacroEditorNameTextBox.GetBindingExpression(WpfTextBox.TextProperty)?.UpdateSource();
        CommitMacroStandardDelay();
        CommitMacroRepeatInterval();
    }

    private async Task<bool> CommitMacroDraftAndCloseAsync()
    {
        if (_macroEditCommitInProgress)
        {
            return false;
        }

        TaskCompletionSource<bool> completion = BeginMacroEditCommitBarrier();
        try
        {
            if (_macroDraftStage == MacroDraftSessionStage.Editor)
            {
                CommitFocusedMacroEditorValues();
                if (IsMacroRecordingSessionEngaged)
                {
                    await StopMacroRecordingSessionAsync(appendCapturedSteps: true);
                }
            }
            else if (_macroDraftStage is MacroDraftSessionStage.CreateName or MacroDraftSessionStage.CreateType)
            {
                if (!TryMaterializeMacroCreateDraft(out MacroEditorViewModel? createdMacro) || createdMacro is null)
                {
                    return false;
                }

                // Once the wizard draft has a real Mapping entity, keep it as the same draft
                // session. If the durable commit fails, the user remains in the editor and can retry
                // instead of creating a duplicate provisional macro on the next Save attempt.
                OpenMacroEditor(createdMacro);
            }

            if (_macroEditCheckpoint is InputMappingEditCheckpoint checkpoint)
            {
                bool saved = await _viewModel.InputMapping.CommitDeferredEditAsync(checkpoint);
                if (!saved)
                {
                    if (_macroDraftStage == MacroDraftSessionStage.Editor)
                    {
                        Func<string> mappingStatusResolver = _viewModel.InputMapping.CaptureStatusPresentationResolver();
                        SetMacroEditorStatus(() =>
                        {
                            string mappingStatus = mappingStatusResolver();
                            return string.IsNullOrWhiteSpace(mappingStatus)
                                ? B4L("Loc.B4.Main.Macro.SaveFailedRetry", "宏保存失败，请重试。")
                                : mappingStatus;
                        });
                    }
                    return false;
                }
                _macroEditCheckpoint = null;
            }

            CloseMacroWorkspaceVisual();
            return true;
        }
        finally
        {
            EndMacroEditCommitBarrier(completion);
        }
    }

    private async Task<bool> RequestMacroEditorExitAsync()
    {
        if (_macroEditCommitInProgress)
        {
            return false;
        }

        CommitFocusedMacroEditorValues();

        // Do not open the Save/Discard modal on top of an unfinished recording transition.
        // In particular, Starting may not have installed the local recorder yet, so there is no
        // modal keyboard passthrough owner to protect the dialog if Start completes underneath it.
        if (_macroRecordingState is MacroRecordingSessionState.Starting
            or MacroRecordingSessionState.Stopping
            or MacroRecordingSessionState.Recovering)
        {
            await StopMacroRecordingSessionAsync(appendCapturedSteps: false);
        }

        bool hasChanges = IsMacroRecordingSessionEngaged ||
                          (_macroEditCheckpoint is InputMappingEditCheckpoint checkpoint &&
                           _viewModel.InputMapping.HasDeferredEditChanges(checkpoint));

        if (!hasChanges)
        {
            if (_macroEditCheckpoint is InputMappingEditCheckpoint cleanCheckpoint)
            {
                bool ended;
                TaskCompletionSource<bool> completion = BeginMacroEditCommitBarrier();
                try
                {
                    // A clean Macro session can still inherit a pre-existing dirty Mapping, so
                    // ending the deferred session may perform a real Workspace commit. Give that
                    // path the same single-owner transaction guard as an explicit Macro Save.
                    ended = await _viewModel.InputMapping.CommitDeferredEditAsync(cleanCheckpoint);
                }
                finally
                {
                    EndMacroEditCommitBarrier(completion);
                }
                if (!ended)
                {
                    SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.CannotEndEditor", "宏编辑状态无法结束，请重试。"));
                    return false;
                }
                _macroEditCheckpoint = null;
            }
            CloseMacroWorkspaceVisual();
            return true;
        }

        SaveChangesChoice choice;
        SetMacroModalKeyboardUiPassthrough(true);
        try
        {
            choice = SaveChangesDialog.ShowForMacro(this);
        }
        finally
        {
            SetMacroModalKeyboardUiPassthrough(false);
        }
        if (choice == SaveChangesChoice.Cancel)
        {
            return false;
        }

        if (choice == SaveChangesChoice.Discard)
        {
            if (IsMacroRecordingSessionEngaged)
            {
                await StopMacroRecordingSessionAsync(appendCapturedSteps: false);
            }
            if (_macroEditCheckpoint is InputMappingEditCheckpoint discardCheckpoint)
            {
                _viewModel.InputMapping.DiscardDeferredEdit(discardCheckpoint);
                _macroEditCheckpoint = null;
            }
            CloseMacroWorkspaceVisual();
            return true;
        }

        return await CommitMacroDraftAndCloseAsync();
    }

    private async void MacroDisconnectedDiscard_Click(object sender, RoutedEventArgs e)
    {
        // The disconnected overlay can appear while a previously-owned Stop(true) is still
        // finalizing. Join that same close barrier before restoring the checkpoint, otherwise
        // the old finalizer could append captured steps after the user explicitly discarded them.
        await StopMacroRecordingSessionAsync(appendCapturedSteps: false);

        if (_macroEditCheckpoint is InputMappingEditCheckpoint checkpoint)
        {
            _viewModel.InputMapping.DiscardDeferredEdit(checkpoint);
            _macroEditCheckpoint = null;
        }
        _macroEditDisconnectedPending = false;
        MacroDisconnectedPendingOverlay.Visibility = Visibility.Collapsed;
        CloseMacroWorkspaceVisual();
    }

    private string NextMacroDraftName()
    {
        for (int index = 1; index <= 999; index++)
        {
            string candidate = B3LF("Loc.B3.Main.Macro.NewNameIndexed", $"新宏 {index}");
            if (!_viewModel.InputMapping.Macros.Any(macro =>
                    string.Equals(macro.Name.Trim(), candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }

        return B3L("Loc.B3.Main.Macro.NewName", "新宏");
    }

    private void MacroDraftNameTextBox_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            MacroNameNext_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DiscardMacroDraftAndClose();
            e.Handled = true;
        }
    }

    private void MacroNameNext_Click(object sender, RoutedEventArgs e)
    {
        string typedName = MacroDraftNameTextBox.Text.Trim();
        string name = typedName.Length == 0 ? NextMacroDraftName() : typedName;
        string? error = null;
        if (typedName.Length > 0 && _viewModel.InputMapping.Macros.Any(macro =>
                     string.Equals(macro.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
        {
            error = B3L("Loc.B3.Main.Macro.DuplicateName", "已经存在同名宏。");
        }

        if (error is not null)
        {
            MacroDraftNameTextBox.BorderBrush = (WpfBrush)FindResource("DangerBrush");
            MacroDraftNameTextBox.ToolTip = error;
            MacroDraftNameTextBox.Focus();
            return;
        }

        MacroDraftNameTextBox.BorderBrush = (WpfBrush)FindResource("BorderBrush");
        MacroDraftNameTextBox.ToolTip = null;
        MacroTypeDraftTitle.Text = name;
        _macroDraftStage = MacroDraftSessionStage.CreateType;
        MacroNameStepPanel.Visibility = Visibility.Collapsed;
        MacroTypeStepPanel.Visibility = Visibility.Visible;
        MacroModeOnceRadio.IsChecked = true;
    }

    private void MacroTypeBack_Click(object sender, RoutedEventArgs e)
    {
        _macroDraftStage = MacroDraftSessionStage.CreateName;
        MacroTypeStepPanel.Visibility = Visibility.Collapsed;
        MacroNameStepPanel.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(new Action(() => MacroDraftNameTextBox.Focus()));
    }

    private void MacroCreateConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (TryMaterializeMacroCreateDraft(out MacroEditorViewModel? macro) && macro is not null)
        {
            OpenMacroEditor(macro);
        }
    }

    private void EditMacroPaletteItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || !TryParseMacroTargetId(element.Tag?.ToString(), out Guid id))
        {
            return;
        }

        MacroEditorViewModel? macro = _viewModel.InputMapping.Macros.FirstOrDefault(item => item.Id == id);
        if (macro is not null)
        {
            OpenMacroEditor(macro);
        }
        e.Handled = true;
    }

    private void DeleteMacroPaletteItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || !TryParseMacroTargetId(element.Tag?.ToString(), out Guid id))
        {
            return;
        }

        MacroEditorViewModel? macro = _viewModel.InputMapping.Macros.FirstOrDefault(item => item.Id == id);
        if (macro is null)
        {
            return;
        }

        bool confirmed = ConfirmationDialog.ShowWarning(
            this,
            B3L("Loc.B3.Main.Macro.DeleteTitle", "删除宏"),
            B3LF("Loc.B3.Main.Macro.DeleteConfirm", $"确定删除『{macro.Name}』？\n\n已分配的手柄按键恢复默认，体感方向恢复未绑定。"),
            B3L("Loc.B3.Main.Common.Delete", "删除"));
        if (confirmed)
        {
            _viewModel.InputMapping.DeleteMacro(id);
        }
        e.Handled = true;
    }

    private void OpenMacroEditor(MacroEditorViewModel macro)
    {
        _macroEditCheckpoint ??= _viewModel.InputMapping.BeginDeferredEdit();
        _macroDraftStage = MacroDraftSessionStage.Editor;
        _viewModel.InputMapping.SelectedMacro = macro;
        MacroWorkspaceOverlay.Visibility = Visibility.Visible;
        MacroNameStepPanel.Visibility = Visibility.Collapsed;
        MacroTypeStepPanel.Visibility = Visibility.Collapsed;
        MacroEditorPanel.Visibility = Visibility.Visible;
        MacroDisconnectedPendingOverlay.Visibility = Visibility.Collapsed;
        _macroEditDisconnectedPending = false;
        MacroAddActionPanel.Visibility = Visibility.Collapsed;
        _macroSelectedTimelineStep = null;
        _macroSelectedDelayItem = null;
        _macroTimelinePointerStep = null;
        ClearMacroDropCandidate();
        _macroEditorPlaybackMode = macro.PlaybackMode;
        MacroActionVerbCombo.SelectedValue = macro.PlaybackMode == MacroPlaybackMode.ToggleHold ? "press" : "click";
        _macroEditorPhase = macro.PlaybackMode == MacroPlaybackMode.Segmented ? MacroPhase.Press : MacroPhase.Main;
        EnsureMacroActionChoices();
        _macroUpdatingPlaybackCombo = true;
        try
        {
            MacroPlaybackModeCombo.SelectedValue = macro.PlaybackMode;
        }
        finally
        {
            _macroUpdatingPlaybackCombo = false;
        }
        _macroUpdatingDelayControls = true;
        try
        {
            MacroStandardDelayTextBox.Text = macro.StandardDelayMilliseconds.ToString(CultureInfo.InvariantCulture);
            MacroRepeatIntervalTextBox.Text = macro.RepeatIntervalMilliseconds.ToString(CultureInfo.InvariantCulture);
            MacroStandardDelayRadio.IsChecked = !macro.UseRecordedDelays;
            MacroActualDelayRadio.IsChecked = macro.UseRecordedDelays;
            MacroShowPressReleaseCheckBox.IsChecked = macro.ShowPressRelease;
            MacroShowPressReleaseCheckBox.Visibility = macro.UseRecordedDelays ? Visibility.Collapsed : Visibility.Visible;
        }
        finally
        {
            _macroUpdatingDelayControls = false;
        }
        UpdateMacroPhasePresentation();
        RefreshMacroTimeline();
        SetMacroRecordingUi(active: false, newEventCount: 0);
        SetMacroEditorStatus(() => B3L("Loc.B3.Main.Macro.UnsavedDraft", "当前修改尚未保存。"));
    }

    private async void MacroEditorBack_Click(object sender, RoutedEventArgs e) =>
        await RequestMacroEditorExitAsync();

    private async void MacroEditorDone_Click(object sender, RoutedEventArgs e) =>
        await CommitMacroDraftAndCloseAsync();

    private void MacroPlaybackModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_macroUpdatingPlaybackCombo ||
            MacroEditorPanel.Visibility != Visibility.Visible ||
            _viewModel.InputMapping.SelectedMacro is not MacroEditorViewModel macro ||
            MacroPlaybackModeCombo.SelectedValue is not MacroPlaybackMode newMode ||
            newMode == _macroEditorPlaybackMode)
        {
            return;
        }

        MacroPlaybackMode oldMode = _macroEditorPlaybackMode;
        if (oldMode != MacroPlaybackMode.Segmented && newMode == MacroPlaybackMode.Segmented)
        {
            foreach (MacroStepEditorViewModel step in macro.Steps)
            {
                step.Phase = MacroPhase.Press;
            }
            _macroEditorPhase = MacroPhase.Press;
        }
        else if (oldMode == MacroPlaybackMode.Segmented && newMode != MacroPlaybackMode.Segmented)
        {
            foreach (MacroStepEditorViewModel step in macro.Steps)
            {
                step.Phase = MacroPhase.Main;
            }
            _macroEditorPhase = MacroPhase.Main;
        }

        macro.PlaybackMode = newMode;
        _macroEditorPlaybackMode = newMode;
        MacroActionVerbCombo.SelectedValue = newMode == MacroPlaybackMode.ToggleHold ? "press" : "click";
        if (newMode == MacroPlaybackMode.ToggleHold)
        {
            macro.ShowPressRelease = true;
            _macroUpdatingDelayControls = true;
            try
            {
                MacroShowPressReleaseCheckBox.IsChecked = true;
            }
            finally
            {
                _macroUpdatingDelayControls = false;
            }
        }
        if (newMode != MacroPlaybackMode.Segmented)
        {
            _macroEditorPhase = MacroPhase.Main;
        }
        UpdateMacroPhasePresentation();
        RefreshMacroTimeline();
    }

    private void UpdateMacroPhasePresentation()
    {
        MacroPlaybackMode mode = _viewModel.InputMapping.SelectedMacro?.PlaybackMode ?? MacroPlaybackMode.OnceOnPress;
        bool segmented = mode == MacroPlaybackMode.Segmented;
        bool repeating = mode is MacroPlaybackMode.WhileHeld or MacroPlaybackMode.ToggleLoop or MacroPlaybackMode.Segmented;
        MacroPhaseTabsPanel.Visibility = segmented ? Visibility.Visible : Visibility.Collapsed;
        MacroRepeatIntervalPanel.Visibility = repeating ? Visibility.Visible : Visibility.Collapsed;
        if (!segmented)
        {
            _macroEditorPhase = MacroPhase.Main;
            return;
        }

        MacroPhasePressTab.IsChecked = _macroEditorPhase == MacroPhase.Press;
        MacroPhaseHoldTab.IsChecked = _macroEditorPhase == MacroPhase.Hold;
        MacroPhaseReleaseTab.IsChecked = _macroEditorPhase == MacroPhase.Release;
    }

    private void MacroPhaseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfRadioButton radio && Enum.TryParse(radio.Tag?.ToString(), out MacroPhase phase))
        {
            _macroEditorPhase = phase;
            _macroSelectedTimelineStep = null;
        _macroSelectedDelayItem = null;
            ClearMacroDropCandidate();
            RefreshMacroTimeline();
        }
    }

    private void MacroAddActionToggle_Click(object sender, RoutedEventArgs e)
    {
        MacroAddActionPanel.Visibility = MacroAddActionPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void EnsureMacroActionChoices()
    {
        if (MacroGamepadTargetCombo.ItemsSource is null)
        {
            var choices = Enum.GetValues<VirtualGamepadButton>()
                .Select(button => new MacroTargetChoice("btn:" + button, InputMappingViewModel.GetVirtualButtonName(button)))
                .ToList();
            choices.Add(new MacroTargetChoice("trigger:LeftTrigger", "LT"));
            choices.Add(new MacroTargetChoice("trigger:RightTrigger", "RT"));
            MacroGamepadTargetCombo.ItemsSource = choices;
            MacroGamepadTargetCombo.SelectedIndex = 0;
        }

        if (MacroMouseTargetCombo.ItemsSource is null)
        {
            MacroMouseTargetCombo.ItemsSource = _viewModel.InputMapping.MousePaletteOptions
                .Where(option => TryParseMouseTargetId(option.Id, out VirtualMouseAction action) &&
                                 !InputMappingProfile.IsWheelMouseAction(action))
                .ToList();
            MacroMouseTargetCombo.SelectedIndex = 0;
        }

        if (MacroKeyboardTargetCombo.SelectedIndex < 0 && MacroKeyboardTargetCombo.Items.Count > 0)
        {
            MacroKeyboardTargetCombo.SelectedIndex = 0;
        }
    }

    private void MacroActionCategoryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MacroGamepadTargetCombo is null)
        {
            return;
        }

        string category = (MacroActionCategoryCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "gamepad";
        MacroGamepadTargetCombo.Visibility = category == "gamepad" ? Visibility.Visible : Visibility.Collapsed;
        MacroKeyboardTargetCombo.Visibility = category == "keyboard" ? Visibility.Visible : Visibility.Collapsed;
        MacroMouseTargetCombo.Visibility = category == "mouse" ? Visibility.Visible : Visibility.Collapsed;
        MacroDelayTextBox.Visibility = category == "delay" ? Visibility.Visible : Visibility.Collapsed;
        MacroActionVerbCombo.Visibility = category == "delay" ? Visibility.Collapsed : Visibility.Visible;
    }

    private void MacroAddActionConfirm_Click(object sender, RoutedEventArgs e)
    {
        MacroEditorViewModel? macro = _viewModel.InputMapping.SelectedMacro;
        if (macro is null)
        {
            return;
        }

        string category = (MacroActionCategoryCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "gamepad";
        MacroPhase phase = macro.PlaybackMode == MacroPlaybackMode.Segmented ? _macroEditorPhase : MacroPhase.Main;
        var definitions = new List<MacroStepDefinition>();

        if (category == "delay")
        {
            if (!TryReadDelay(MacroDelayTextBox.Text, out int delay))
            {
                SetMacroEditorStatus(() => B3L("Loc.B3.Main.Macro.DelayRange", "等待时间必须是 1～60000 ms 的整数。"));
                return;
            }
            definitions.Add(new MacroStepDefinition
            {
                Kind = MacroStepKind.Delay,
                Phase = phase,
                RecordedDelayMilliseconds = delay,
                DelayMilliseconds = delay,
                IsTimingBoundary = false
            });
        }
        else
        {
            string? targetId = category switch
            {
                "gamepad" => MacroGamepadTargetCombo.SelectedValue?.ToString(),
                "keyboard" => MacroKeyboardTargetCombo.SelectedValue?.ToString(),
                "mouse" => MacroMouseTargetCombo.SelectedValue?.ToString(),
                _ => null
            };
            if (string.IsNullOrWhiteSpace(targetId) || !TryBuildMacroTarget(targetId, phase, out MacroStepDefinition target))
            {
                SetMacroEditorStatus(() => B3L("Loc.B3.Main.Macro.SelectValidAction", "请选择有效动作。"));
                return;
            }

            string verb = (MacroActionVerbCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "click";
            if (verb == "click")
            {
                MacroStepDefinition press = target.Clone();
                press.Kind = MacroStepKind.Press;
                MacroStepDefinition release = target.Clone();
                release.Kind = MacroStepKind.Release;
                int standardDelay = macro.StandardDelayMilliseconds;
                definitions.Add(press);
                definitions.Add(new MacroStepDefinition
                {
                    Kind = MacroStepKind.Delay,
                    Phase = phase,
                    RecordedDelayMilliseconds = standardDelay,
                    DelayMilliseconds = standardDelay,
                    IsTimingBoundary = true
                });
                definitions.Add(release);
            }
            else
            {
                if (target.TargetKind == MacroStepTargetKind.MouseAction &&
                    !InputMappingProfile.IsMacroHoldableMouseAction(target.MouseAction))
                {
                    SetMacroEditorStatus(() => B3L("Loc.B3.Main.Macro.MouseHoldUnsupported", "该鼠标动作不支持保持按下/抬起状态。"));
                    return;
                }
                target.Kind = verb == "release" ? MacroStepKind.Release : MacroStepKind.Press;
                definitions.Add(target);
            }
        }

        if (macro.Steps.Count + definitions.Count > InputMappingProfile.MaxMacroSteps)
        {
            SetMacroEditorStatus(() => B3L("Loc.B3.Main.Macro.TooLarge", "宏内容过大，已达到内部安全上限。"));
            return;
        }

        _viewModel.InputMapping.AddMacroSteps(definitions);
        RefreshMacroTimeline();
        SetMacroEditorStatus(() => B3L("Loc.B3.Main.Macro.ActionAdded", "已添加动作。当前修改尚未保存。"));
    }

    private bool TryBuildMacroTarget(string targetId, MacroPhase phase, out MacroStepDefinition definition)
    {
        definition = new MacroStepDefinition { Phase = phase };
        if (targetId.StartsWith("btn:", StringComparison.Ordinal) &&
            Enum.TryParse(targetId[4..], out VirtualGamepadButton button))
        {
            definition.TargetKind = MacroStepTargetKind.GamepadButton;
            definition.Button = button;
            return true;
        }
        if (targetId.StartsWith("trigger:", StringComparison.Ordinal) &&
            Enum.TryParse(targetId[8..], out VirtualGamepadTrigger trigger) && trigger != VirtualGamepadTrigger.None)
        {
            definition.TargetKind = MacroStepTargetKind.GamepadTrigger;
            definition.Trigger = trigger;
            return true;
        }
        if (TryParseKeyboardTargetId(targetId, out VirtualKeyboardKey key, out KeyboardModifier modifiers))
        {
            definition.TargetKind = MacroStepTargetKind.KeyboardKey;
            definition.Key = key;
            definition.Modifiers = modifiers;
            return true;
        }
        if (TryParseMouseTargetId(targetId, out VirtualMouseAction mouseAction))
        {
            definition.TargetKind = MacroStepTargetKind.MouseAction;
            definition.MouseAction = mouseAction;
            return true;
        }
        return false;
    }

    private void MacroClear_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.InputMapping.SelectedMacro is null)
        {
            return;
        }
        _viewModel.InputMapping.ClearMacroPhase(
            _viewModel.InputMapping.SelectedMacro.PlaybackMode == MacroPlaybackMode.Segmented
                ? _macroEditorPhase
                : MacroPhase.Main);
        RefreshMacroTimeline();
        SetMacroEditorStatus(() => B3L("Loc.B3.Main.Macro.TimelineCleared", "当前时间线已清空。"));
    }

    private void MacroTimeline_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (Keyboard.FocusedElement is WpfTextBox || e.Key is not (Key.Delete or Key.Back) ||
            _macroRecordingState != MacroRecordingSessionState.Idle ||
            _viewModel.InputMapping.SelectedMacro is not MacroEditorViewModel macro)
            return;

        if (_macroSelectedDelayItem is MacroTimelineVisualItem delay)
            macro.EditTimelineDelay(GetActiveMacroPhase(), delay.DelaySteps, delay.NextEvent, delay.AutomaticDelay, null);
        else if (_macroSelectedTimelineStep is MacroStepEditorViewModel step)
            macro.DeleteTimelineEvent(step);
        else
            return;

        _macroSelectedTimelineStep = null;
        _macroSelectedDelayItem = null;
        RefreshMacroTimeline();
        e.Handled = true;
    }

    private void MacroDelaySelect_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: MacroTimelineVisualItem item }) return;
        _macroSelectedTimelineStep = null;
        _macroSelectedDelayItem = item;
        MacroTimelineItems.Focus();
        UpdateMacroTimelineSelectionVisuals();
        e.Handled = true;
    }

    private void MacroDelayValue_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBlock { Tag: MacroTimelineVisualItem item, Parent: Grid grid }) return;
        MacroDelaySelect_MouseDown(sender, e);
        WpfTextBox editor = grid.Children.OfType<WpfTextBox>().Single();
        editor.Text = item.DelayValue.ToString(CultureInfo.InvariantCulture);
        ((TextBlock)sender).Visibility = Visibility.Collapsed;
        editor.Visibility = Visibility.Visible;
        editor.Focus();
        editor.SelectAll();
    }

    private void MacroDelayEditor_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (sender is not WpfTextBox editor) return;
        if (e.Key == Key.Enter)
        {
            MacroTimelineItems.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            editor.Text = string.Empty;
            MacroTimelineItems.Focus();
            e.Handled = true;
        }
    }

    private void MacroDelayEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not WpfTextBox { Tag: MacroTimelineVisualItem item, Parent: Grid grid } editor ||
            editor.Visibility != Visibility.Visible) return;
        editor.Visibility = Visibility.Collapsed;
        grid.Children.OfType<TextBlock>().Single().Visibility = Visibility.Visible;
        if (TryReadDelay(editor.Text, out int value) && value != item.DelayValue &&
            _viewModel.InputMapping.SelectedMacro is MacroEditorViewModel macro)
        {
            MacroStepEditorViewModel replacement = macro.EditTimelineDelay(GetActiveMacroPhase(),
                item.DelaySteps, item.NextEvent, item.AutomaticDelay, value)!;
            item.UpdateEditedDelay(replacement, value);
        }
    }

    private void MacroTimelineEvent_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: MacroTimelineVisualItem item } || item.Step is null || item.IsStandaloneDelay)
        {
            return;
        }

        _macroSelectedDelayItem = null;
        _macroSelectedTimelineStep = item.Step;
        MacroTimelineItems.Focus();
        _macroTimelinePointerStep = item.Step;
        _macroTimelineDragStartPoint = e.GetPosition(this);
        UpdateMacroTimelineSelectionVisuals();
        e.Handled = true;
    }

    private void MacroTimelineEvent_PreviewMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            sender is not FrameworkElement { Tag: MacroTimelineVisualItem item } ||
            item.Step is null ||
            !item.CanDrag ||
            !ReferenceEquals(item.Step, _macroTimelinePointerStep))
        {
            return;
        }

        WpfPoint current = e.GetPosition(this);
        if (Math.Abs(current.X - _macroTimelineDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _macroTimelineDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var data = new WpfDataObject(MacroTimelineDragDataFormat, item.Step);
        try
        {
            WpfDragDrop.DoDragDrop((DependencyObject)sender, data, WpfDragDropEffects.Move);
        }
        finally
        {
            _macroTimelinePointerStep = null;
            ClearMacroDropCandidate();
        }
        e.Handled = true;
    }

    private void MacroTimelineEvent_DragOver(object sender, WpfDragEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: MacroTimelineVisualItem targetItem } targetElement ||
            targetItem.Step is null || targetItem.IsStandaloneDelay ||
            !e.Data.GetDataPresent(MacroTimelineDragDataFormat) ||
            e.Data.GetData(MacroTimelineDragDataFormat) is not MacroStepEditorViewModel sourceStep ||
            ReferenceEquals(sourceStep, targetItem.Step))
        {
            ClearMacroDropCandidate();
            e.Effects = WpfDragDropEffects.None;
            return;
        }

        bool after = e.GetPosition(targetElement).X >= targetElement.ActualWidth / 2.0;
        SetMacroDropCandidate(targetItem, after);
        e.Effects = WpfDragDropEffects.Move;
        e.Handled = true;
    }

    private void MacroTimelineDropSlot_DragOver(object sender, WpfDragEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MacroTimelineVisualItem } &&
            e.Data.GetDataPresent(MacroTimelineDragDataFormat))
        {
            e.Effects = WpfDragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void MacroTimelineEvent_Drop(object sender, WpfDragEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: MacroTimelineVisualItem targetItem } ||
            targetItem.Step is null || targetItem.IsStandaloneDelay ||
            !e.Data.GetDataPresent(MacroTimelineDragDataFormat) ||
            e.Data.GetData(MacroTimelineDragDataFormat) is not MacroStepEditorViewModel sourceStep)
        {
            ClearMacroDropCandidate();
            return;
        }

        bool after = targetItem.ShowDropAfter;
        MoveMacroEventToSlot(sourceStep, targetItem, after);
        ClearMacroDropCandidate();
        e.Effects = WpfDragDropEffects.Move;
        e.Handled = true;
    }

    private void MacroTimelineBlank_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _macroSelectedTimelineStep = null;
        _macroSelectedDelayItem = null;
        _macroTimelinePointerStep = null;
        ClearMacroDropCandidate();
        UpdateMacroTimelineSelectionVisuals();
    }

    private void UpdateMacroTimelineSelectionVisuals()
    {
        foreach (object item in MacroTimelineItems.Items)
        {
            if (item is MacroTimelineVisualItem visual)
            {
                visual.IsSelected = visual.IsDelayItem ? ReferenceEquals(visual, _macroSelectedDelayItem) :
                    visual.Step is not null && ReferenceEquals(visual.Step, _macroSelectedTimelineStep);
            }
        }
    }

    private void SetMacroDropCandidate(MacroTimelineVisualItem item, bool after)
    {
        if (!ReferenceEquals(_macroDropCandidateItem, item))
        {
            ClearMacroDropCandidate();
            _macroDropCandidateItem = item;
        }
        item.ShowDropBefore = !after;
        item.ShowDropAfter = after;
    }

    private void ClearMacroDropCandidate()
    {
        if (_macroDropCandidateItem is null)
        {
            return;
        }
        _macroDropCandidateItem.ShowDropBefore = false;
        _macroDropCandidateItem.ShowDropAfter = false;
        _macroDropCandidateItem = null;
    }

    private void MoveMacroEventToSlot(MacroStepEditorViewModel sourceStep, MacroTimelineVisualItem targetItem, bool after)
    {
        MacroEditorViewModel? macro = _viewModel.InputMapping.SelectedMacro;
        if (macro is null || sourceStep.IsDelay || targetItem.Step is null || targetItem.EventIndex < 0)
        {
            return;
        }

        MacroPhase phase = GetActiveMacroPhase();
        List<MacroStepEditorViewModel> phaseSteps = macro.Steps.Where(step => step.Phase == phase).ToList();
        List<MacroStepEditorViewModel> events = phaseSteps.Where(step => !step.IsDelay).ToList();
        int sourceIndex = events.IndexOf(sourceStep);
        if (sourceIndex < 0 || targetItem.EventIndex >= events.Count)
        {
            return;
        }

        int insertionIndex = targetItem.EventIndex + (after ? 1 : 0);
        events.RemoveAt(sourceIndex);
        if (sourceIndex < insertionIndex)
        {
            insertionIndex--;
        }
        insertionIndex = Math.Clamp(insertionIndex, 0, events.Count);
        events.Insert(insertionIndex, sourceStep);

        // Timing/manual-delay slots stay fixed. Reordering changes only the ordered input edges,
        // so a drag can no longer accidentally move or merge an unrelated delay boundary.
        int nextEvent = 0;
        var rebuilt = new List<MacroStepEditorViewModel>(phaseSteps.Count);
        foreach (MacroStepEditorViewModel step in phaseSteps)
        {
            rebuilt.Add(step.IsDelay ? step : events[nextEvent++]);
        }
        _viewModel.InputMapping.ReplaceMacroPhaseStepOrder(phase, rebuilt);

        _macroSelectedTimelineStep = sourceStep;
        RefreshMacroTimeline();
        SetMacroEditorStatus(() => B3L("Loc.B3.Main.Macro.OrderAdjusted", "已调整输入事件顺序；延迟位置保持不变。当前修改尚未保存。"));
    }

    private MacroPhase GetActiveMacroPhase() =>
        _viewModel.InputMapping.SelectedMacro?.PlaybackMode == MacroPlaybackMode.Segmented
            ? _macroEditorPhase
            : MacroPhase.Main;

    private void RefreshMacroTimeline()
    {
        MacroEditorViewModel? macro = _viewModel.InputMapping.SelectedMacro;
        if (macro is null)
        {
            MacroTimelineItems.ItemsSource = null;
            MacroTimelineEmptyPanel.Visibility = Visibility.Visible;
            MacroEditorSummaryText.Text = B3L("Loc.B3.Main.Macro.ZeroEvents", "0 个输入事件");
            return;
        }

        MacroPhase phase = GetActiveMacroPhase();
        List<MacroStepEditorViewModel> phaseSteps = macro.Steps.Where(step => step.Phase == phase).ToList();
        bool showRecordedDelays = macro.UseRecordedDelays;
        bool showPressRelease = macro.UseRecordedDelays || macro.ShowPressRelease;
        int standardDelay = macro.StandardDelayMilliseconds;
        List<MacroTimelineVisualItem> visualItems = BuildMacroTimelineVisualItems(phaseSteps, showRecordedDelays, showPressRelease, standardDelay);
        _macroSelectedDelayItem = null;
        MacroTimelineItems.ItemsSource = visualItems;
        int phaseEvents = phaseSteps.Count(step => !step.IsDelay);
        int totalEvents = macro.Steps.Count(step => !step.IsDelay);
        MacroTimelineEmptyPanel.Visibility = phaseSteps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MacroEditorSummaryText.Text = macro.PlaybackMode == MacroPlaybackMode.Segmented
            ? B3LF("Loc.B3.Main.Macro.PhaseSummary", $"共 {totalEvents} 个输入事件 · 当前阶段 {phaseEvents} 个")
            : B3LF("Loc.B3.Main.Macro.EventSummary", $"{totalEvents} 个输入事件 · {InputMappingViewModel.GetMacroPlaybackDisplay(macro.PlaybackMode)}");
        UpdateMacroTimelineSelectionVisuals();
    }

    private List<MacroTimelineVisualItem> BuildMacroTimelineVisualItems(
        IReadOnlyList<MacroStepEditorViewModel> phaseSteps,
        bool showRecordedDelays,
        bool showPressRelease,
        int standardDelay)
    {
        return showPressRelease
            ? BuildRawMacroTimelineVisualItems(phaseSteps, showRecordedDelays, standardDelay)
            : BuildCollapsedMacroTimelineVisualItems(phaseSteps, standardDelay);
    }

    private List<MacroTimelineVisualItem> BuildRawMacroTimelineVisualItems(
        IReadOnlyList<MacroStepEditorViewModel> phaseSteps,
        bool showRecordedDelays,
        int standardDelay)
    {
        var result = new List<MacroTimelineVisualItem>();
        var pending = new List<MacroStepEditorViewModel>();
        int eventIndex = 0;
        bool hasPreviousEvent = false;
        bool hasDelay = false;
        void FlushAutomatic(MacroStepEditorViewModel? nextEvent)
        {
            if (pending.Count > 0)
            {
                int delay = pending.Sum(step => MacroStepDefinition.ResolveDelay(step.IsTimingBoundary,
                    step.UseStandardDelayOverride, showRecordedDelays, step.RecordedDelayMilliseconds, standardDelay));
                result.Add(CreateDelayTimelineItem(pending.ToArray(), nextEvent, true, delay, showRecordedDelays));
                pending.Clear();
            }
        }
        foreach (MacroStepEditorViewModel step in phaseSteps)
        {
            if (step.IsDelay)
            {
                hasDelay = true;
                if (step.IsTimingBoundary) pending.Add(step);
                else
                {
                    FlushAutomatic(null);
                    result.Add(CreateDelayTimelineItem(new[] { step }, null, false, step.RecordedDelayMilliseconds));
                }
                continue;
            }
            FlushAutomatic(step);
            if (hasPreviousEvent && !hasDelay)
                result.Add(CreateDelayTimelineItem(Array.Empty<MacroStepEditorViewModel>(), step, true,
                    showRecordedDelays ? 0 : standardDelay, showRecordedDelays));
            result.Add(CreateMacroTimelineVisualItem(step, eventIndex++, false,
                ReferenceEquals(step, _macroSelectedTimelineStep)));
            hasPreviousEvent = true;
            hasDelay = false;
        }
        FlushAutomatic(null);
        return result;
    }

    private static MacroTimelineVisualItem CreateDelayTimelineItem(
        IReadOnlyList<MacroStepEditorViewModel> steps, MacroStepEditorViewModel? nextEvent,
        bool automatic, int delay, bool showRecorded = false) => new()
    {
        IsDelayItem = true, IsStandaloneDelay = !automatic, AutomaticDelay = automatic,
        DelaySteps = steps, NextEvent = nextEvent, DelayValue = delay,
        DelayBeforeText = $"{delay} ms",
        DelayKindText = !automatic ? B3L("Loc.B3.Main.Macro.CustomDelay", "自定义等待") :
            !showRecorded || (steps.Count > 0 && steps.All(step => step.UseStandardDelayOverride))
                ? B3L("Loc.B2.MainWindow.247", "标准延迟")
                : B3L("Loc.B2.MainWindow.248", "录制延迟")
    };

    private List<MacroTimelineVisualItem> BuildCollapsedMacroTimelineVisualItems(
        IReadOnlyList<MacroStepEditorViewModel> phaseSteps,
        int standardDelay)
    {
        _ = standardDelay; // Connector spacing is visual only; runtime timing remains independently resolved.
        var tokens = new List<MacroCollapsedTokenModel>();
        var groups = new List<MacroActionGroupModel>();
        MacroActionGroupModel? currentGroup = null;

        foreach (MacroStepEditorViewModel step in phaseSteps)
        {
            if (step.IsDelay)
            {
                if (!step.IsTimingBoundary)
                {
                    currentGroup = null;
                    tokens.Add(new MacroCollapsedTokenModel { Step = step, IsExplicitDelay = true });
                }
                continue;
            }

            if (step.Kind == MacroStepKind.Pulse)
            {
                currentGroup = null;
                tokens.Add(new MacroCollapsedTokenModel { Step = step });
                continue;
            }

            string identity = GetMacroTimelineIdentity(step);
            if (step.Kind == MacroStepKind.Press)
            {
                if (currentGroup is null || currentGroup.Sealed)
                {
                    currentGroup = new MacroActionGroupModel();
                    groups.Add(currentGroup);
                    tokens.Add(new MacroCollapsedTokenModel { Group = currentGroup });
                }

                if (currentGroup.MemberIds.Add(identity))
                {
                    currentGroup.PressSteps.Add(step);
                }
                continue;
            }

            if (step.Kind == MacroStepKind.Release)
            {
                MacroActionGroupModel? owner = groups.LastOrDefault(group =>
                    group.MemberIds.Contains(identity) && !group.ReleasedIds.Contains(identity));
                if (owner is not null)
                {
                    owner.ReleasedIds.Add(identity);
                    // GHUB-style cohort rule verified by the user's A/B/C experiment: the first
                    // release belonging to the current cohort seals its member list.
                    // A release from an older cohort must not seal a newer cohort that started afterwards.
                    if (ReferenceEquals(owner, currentGroup) && !owner.Sealed)
                    {
                        owner.Sealed = true;
                    }
                }
                else
                {
                    currentGroup = null;
                    tokens.Add(new MacroCollapsedTokenModel { Step = step, IsReleaseFallback = true });
                }
            }
        }

        var result = new List<MacroTimelineVisualItem>();
        foreach (MacroCollapsedTokenModel token in tokens)
        {
            bool connector = result.Count > 0;
            if (token.Group is MacroActionGroupModel group)
            {
                if (group.PressSteps.Count == 0)
                {
                    continue;
                }
                if (group.PressSteps.Count == 1)
                {
                    result.Add(CreateCollapsedSingleActionItem(group.PressSteps[0], connector));
                }
                else
                {
                    result.Add(new MacroTimelineVisualItem
                    {
                        Label = string.Join(" + ", group.PressSteps.Select(GetCompactMacroTimelineTargetLabel)),
                        IsCombined = true,
                        ShowConnectorBefore = connector
                    });
                }
                continue;
            }

            if (token.Step is not MacroStepEditorViewModel step)
            {
                continue;
            }
            if (token.IsExplicitDelay)
            {
                result.Add(CreateDelayTimelineItem(new[] { step }, null, false, step.RecordedDelayMilliseconds));
            }
            else if (token.IsReleaseFallback)
            {
                result.Add(CreateCollapsedReleaseFallback(step, connector));
            }
            else
            {
                result.Add(CreateCollapsedSingleActionItem(step, connector));
            }
        }

        return result;
    }

    private MacroTimelineVisualItem CreateCollapsedSingleActionItem(MacroStepEditorViewModel step, bool connectorBefore) =>
        CreateMacroTimelineVisualItemCore(
            step.TargetKind,
            step.Button,
            step.Trigger,
            step.Key,
            step.Modifiers,
            step.MouseAction,
            MacroStepKind.Pulse,
            step: null,
            eventIndex: -1,
            showConnectorBefore: connectorBefore,
            isSelected: false);

    private MacroTimelineVisualItem CreateCollapsedReleaseFallback(MacroStepEditorViewModel step, bool connectorBefore) => new()
    {
        Label = B3L("Loc.B3.Main.Macro.ReleasePrefix", "释放 ") + GetCompactMacroTimelineTargetLabel(step),
        IsCombined = true,
        ShowConnectorBefore = connectorBefore
    };

    private static string GetMacroTimelineIdentity(MacroStepEditorViewModel step) => step.TargetKind switch
    {
        MacroStepTargetKind.GamepadButton => "g:" + step.Button,
        MacroStepTargetKind.GamepadTrigger => "t:" + step.Trigger,
        MacroStepTargetKind.KeyboardKey => "k:" + step.Modifiers + ":" + step.Key,
        MacroStepTargetKind.MouseAction => "m:" + step.MouseAction,
        _ => "u:" + step.TargetKind
    };

    private static string GetCompactMacroTimelineTargetLabel(MacroStepEditorViewModel step) => step.TargetKind switch
    {
        MacroStepTargetKind.GamepadButton => GetCompactGamepadLabel(step.Button),
        MacroStepTargetKind.GamepadTrigger => step.Trigger == VirtualGamepadTrigger.LeftTrigger ? "LT" : "RT",
        MacroStepTargetKind.KeyboardKey => GetCompactKeyboardLabel(step.Key, step.Modifiers),
        MacroStepTargetKind.MouseAction => step.MouseAction switch
        {
            VirtualMouseAction.LeftButton => B3L("Loc.B3.Main.Macro.MouseLeft", "鼠标左键"),
            VirtualMouseAction.MiddleButton => B3L("Loc.B3.Main.Macro.MouseMiddle", "鼠标中键"),
            VirtualMouseAction.RightButton => B3L("Loc.B3.Main.Macro.MouseRight", "鼠标右键"),
            _ => InputMappingViewModel.GetMouseActionDisplay(step.MouseAction)
        },
        _ => B3L("Loc.B3.Main.Macro.GenericInput", "输入")
    };

    private MacroTimelineVisualItem CreateMacroTimelineVisualItem(
        MacroStepEditorViewModel step,
        int eventIndex,
        bool showConnectorBefore,
        bool isSelected)
    {
        return CreateMacroTimelineVisualItemCore(
            step.TargetKind,
            step.Button,
            step.Trigger,
            step.Key,
            step.Modifiers,
            step.MouseAction,
            step.Kind,
            step,
            eventIndex,
            showConnectorBefore,
            isSelected);
    }

    private MacroTimelineVisualItem CreateMacroTimelineVisualItemCore(
        MacroStepTargetKind targetKind,
        VirtualGamepadButton button,
        VirtualGamepadTrigger trigger,
        VirtualKeyboardKey key,
        KeyboardModifier modifiers,
        VirtualMouseAction mouseAction,
        MacroStepKind kind,
        MacroStepEditorViewModel? step,
        int eventIndex,
        bool showConnectorBefore,
        bool isSelected)
    {
        bool gamepad = targetKind is MacroStepTargetKind.GamepadButton or MacroStepTargetKind.GamepadTrigger;
        bool keyboard = targetKind == MacroStepTargetKind.KeyboardKey;
        bool primaryMouse = targetKind == MacroStepTargetKind.MouseAction &&
                            mouseAction is VirtualMouseAction.LeftButton or VirtualMouseAction.MiddleButton or VirtualMouseAction.RightButton;
        bool functional = targetKind == MacroStepTargetKind.MouseAction && !primaryMouse;

        string label = targetKind switch
        {
            MacroStepTargetKind.GamepadButton => GetCompactGamepadLabel(button),
            MacroStepTargetKind.GamepadTrigger => trigger == VirtualGamepadTrigger.LeftTrigger ? "LT" : "RT",
            MacroStepTargetKind.KeyboardKey => GetCompactKeyboardLabel(key, modifiers),
            MacroStepTargetKind.MouseAction when primaryMouse => string.Empty,
            MacroStepTargetKind.MouseAction => InputMappingViewModel.GetMouseActionDisplay(mouseAction),
            _ => B3L("Loc.B3.Main.Macro.GenericInput", "输入")
        };

        return new MacroTimelineVisualItem
        {
            Step = step,
            EventIndex = eventIndex,
            Label = label,
            ShowConnectorBefore = showConnectorBefore,
            IsGamepad = gamepad,
            IsKeyboard = keyboard,
            IsMousePrimary = primaryMouse,
            IsMouseLeft = mouseAction == VirtualMouseAction.LeftButton,
            IsMouseMiddle = mouseAction == VirtualMouseAction.MiddleButton,
            IsMouseRight = mouseAction == VirtualMouseAction.RightButton,
            IsFunctional = functional,
            IsPress = kind == MacroStepKind.Press,
            IsRelease = kind == MacroStepKind.Release,
            IsSelected = isSelected
        };
    }

    private static string GetCompactGamepadLabel(VirtualGamepadButton button) => button switch
    {
        VirtualGamepadButton.DpadUp => "↑",
        VirtualGamepadButton.DpadDown => "↓",
        VirtualGamepadButton.DpadLeft => "←",
        VirtualGamepadButton.DpadRight => "→",
        VirtualGamepadButton.Start => "START",
        VirtualGamepadButton.Back => "VIEW",
        VirtualGamepadButton.LeftThumb => "LS",
        VirtualGamepadButton.RightThumb => "RS",
        VirtualGamepadButton.LeftShoulder => "LB",
        VirtualGamepadButton.RightShoulder => "RB",
        _ => button.ToString()
    };

    private static string GetCompactKeyboardLabel(VirtualKeyboardKey key, KeyboardModifier modifiers)
    {
        string baseLabel = key switch
        {
            VirtualKeyboardKey.Backspace => "Bksp",
            VirtualKeyboardKey.LeftShift => "Shift",
            VirtualKeyboardKey.RightShift => "RShift",
            VirtualKeyboardKey.LeftControl => "Ctrl",
            VirtualKeyboardKey.RightControl => "RCtrl",
            VirtualKeyboardKey.LeftAlt => "Alt",
            VirtualKeyboardKey.RightAlt => "RAlt",
            VirtualKeyboardKey.LeftWindows => "Win",
            VirtualKeyboardKey.RightWindows => "RWin",
            VirtualKeyboardKey.Application => "Menu",
            VirtualKeyboardKey.PageUp => "PgUp",
            VirtualKeyboardKey.PageDown => "PgDn",
            VirtualKeyboardKey.ArrowUp => "↑",
            VirtualKeyboardKey.ArrowDown => "↓",
            VirtualKeyboardKey.ArrowLeft => "←",
            VirtualKeyboardKey.ArrowRight => "→",
            VirtualKeyboardKey.NumpadEnter => "Num↵",
            _ => InputMappingViewModel.GetKeyboardKeyDisplay(key, KeyboardModifier.None)
        };
        return modifiers.HasFlag(KeyboardModifier.Shift) ? "⇧" + baseLabel : baseLabel;
    }

    private void MacroDelayMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_macroUpdatingDelayControls || MacroEditorPanel?.Visibility != Visibility.Visible ||
            _viewModel.InputMapping.SelectedMacro is not MacroEditorViewModel macro)
        {
            return;
        }

        macro.UseRecordedDelays = MacroActualDelayRadio.IsChecked == true;
        MacroShowPressReleaseCheckBox.Visibility = macro.UseRecordedDelays ? Visibility.Collapsed : Visibility.Visible;
        RefreshMacroTimeline();
        bool useRecordedDelays = macro.UseRecordedDelays;
        int standardDelayMilliseconds = macro.StandardDelayMilliseconds;
        SetMacroEditorStatus(() => useRecordedDelays
            ? B3L("Loc.B3.Main.Macro.RecordedDelayMode", "已切换为录制延迟；显示原录制间隔及单项标准、自定义等待。")
            : B3LF("Loc.B3.Main.Macro.StandardDelayMode", $"已切换为标准延迟；自动间隔按 {standardDelayMilliseconds} ms 解析，自定义等待不变。"));
    }

    private void MacroShowPressReleaseCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_macroUpdatingDelayControls || MacroEditorPanel?.Visibility != Visibility.Visible ||
            _viewModel.InputMapping.SelectedMacro is not MacroEditorViewModel macro || macro.UseRecordedDelays)
        {
            return;
        }

        macro.ShowPressRelease = MacroShowPressReleaseCheckBox.IsChecked == true;
        _macroSelectedTimelineStep = null;
        _macroSelectedDelayItem = null;
        RefreshMacroTimeline();
        bool showPressRelease = macro.ShowPressRelease;
        SetMacroEditorStatus(() => showPressRelease
            ? B3L("Loc.B3.Main.Macro.ShowEdges", "标准延迟：显示每一个按下/抬起边沿。")
            : B3L("Loc.B3.Main.Macro.CollapseEdges", "标准延迟：按按下批次折叠显示组合动作；原始边沿数据不会被删除。"));
    }

    private void MacroStandardDelayTextBox_LostFocus(object sender, RoutedEventArgs e) =>
        CommitMacroStandardDelay();

    private void MacroStandardDelayTextBox_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitMacroStandardDelay();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void CommitMacroStandardDelay()
    {
        if (_viewModel.InputMapping.SelectedMacro is not MacroEditorViewModel macro)
        {
            return;
        }
        if (!TryReadDelay(MacroStandardDelayTextBox.Text, out int value))
        {
            MacroStandardDelayTextBox.Text = macro.StandardDelayMilliseconds.ToString(CultureInfo.InvariantCulture);
            SetMacroEditorStatus(() => B3L("Loc.B3.Main.Macro.StandardDelayRange", "标准延迟必须是 1～60000 ms 的整数。"));
            return;
        }

        macro.StandardDelayMilliseconds = value;
        MacroStandardDelayTextBox.Text = value.ToString(CultureInfo.InvariantCulture);
        RefreshMacroTimeline();
    }

    private void MacroRepeatIntervalTextBox_LostFocus(object sender, RoutedEventArgs e) =>
        CommitMacroRepeatInterval();

    private void MacroRepeatIntervalTextBox_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitMacroRepeatInterval();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void CommitMacroRepeatInterval()
    {
        if (_viewModel.InputMapping.SelectedMacro is not MacroEditorViewModel macro)
        {
            return;
        }
        if (!int.TryParse(MacroRepeatIntervalTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ||
            value is < 10 or > 60_000)
        {
            MacroRepeatIntervalTextBox.Text = macro.RepeatIntervalMilliseconds.ToString(CultureInfo.InvariantCulture);
            SetMacroEditorStatus(() => B3L("Loc.B3.Main.Macro.RepeatIntervalRange", "循环间隔必须是 10～60000 ms 的整数。"));
            return;
        }

        macro.RepeatIntervalMilliseconds = value;
        MacroRepeatIntervalTextBox.Text = value.ToString(CultureInfo.InvariantCulture);
    }

    private void SetMacroRecordingUi(bool active, int newEventCount)
    {
        MacroRecordButton.Content = active ? B3L("Loc.B3.Main.Macro.StopRecording", "■ 停止录制") : B3L("Loc.B3.Main.Macro.StartRecording", "● 开始录制");
        MacroRecordButton.IsEnabled = true;
        MacroPlaybackModeCombo.IsEnabled = !active;
        MacroEditorNameTextBox.IsEnabled = !active;
        MacroPhaseTabsPanel.IsEnabled = !active;
        MacroAddActionButton.IsEnabled = !active;
        MacroClearButton.IsEnabled = !active;
        MacroStandardDelayTextBox.IsEnabled = !active;
        MacroRepeatIntervalTextBox.IsEnabled = !active;
        MacroStandardDelayRadio.IsEnabled = !active;
        MacroActualDelayRadio.IsEnabled = !active;
        MacroShowPressReleaseCheckBox.IsEnabled = !active;
        MacroTimelineItems.IsHitTestVisible = !active;
        if (active)
        {
            MacroAddActionPanel.Visibility = Visibility.Collapsed;
            MacroContentSubtitleText.Text = B3LF("Loc.B3.Main.Macro.RecordingCount", $"● 正在录制 · 已新增 {newEventCount} 个输入事件");
            MacroContentSubtitleText.Foreground = (WpfBrush)FindResource("DangerBrush");
        }
        else
        {
            MacroContentSubtitleText.Text = B3L("Loc.B3.Main.Macro.RecordOrAdd", "录制一遍，或者手动添加动作");
            MacroContentSubtitleText.Foreground = (WpfBrush)FindResource("MutedBrush");
        }
    }

    private void ScrollMacroTimelineToEnd()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            MacroTimelineScrollViewer.UpdateLayout();
            MacroTimelineScrollViewer.ScrollToEnd();
        }), DispatcherPriority.Background);
    }

    private async void MacroRecordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_macroRecordingState == MacroRecordingSessionState.Active)
        {
            await StopMacroRecordingSessionAsync(appendCapturedSteps: true);
            return;
        }

        if (_macroRecordingState is not (MacroRecordingSessionState.Idle or MacroRecordingSessionState.Disconnected))
        {
            return;
        }

        await StartMacroRecordingSessionAsync();
    }

    private void SetMacroModalKeyboardUiPassthrough(bool enabled)
    {
        _macroModalKeyboardUiPassthrough = enabled;
        _macroInputRecorder?.SetModalKeyboardUiPassthrough(enabled);
    }

    private void FailOpenMacroRecordingInputForLifecycle()
    {
        // The GUI-local low-level hook has an independent lifetime from Service/Runtime. Power and
        // fatal teardown must release physical keyboard ownership synchronously, and cancellation
        // prevents an in-flight Start response from installing a new exclusive hook afterwards.
        _macroInputRecorder?.FailOpenForLifecycle();
        _macroRecordingSessionCts?.Cancel();
        _macroRecordingRefreshCts?.Cancel();
    }

    private async Task StartMacroRecordingSessionAsync()
    {
        if (_macroRecordingCloseTask is not null)
        {
            try { await _macroRecordingCloseTask; } catch { }
        }
        if (_macroRecordingState == MacroRecordingSessionState.Disconnected)
        {
            // Disconnected is a completed local teardown with an unconfirmed final backend
            // snapshot, not a permanent GUI tombstone. A new generation may retry the
            // dedicated pipe after the previous close barrier has fully completed.
            CompleteMacroRecordingSessionUi(MacroRecordingSessionState.Idle);
        }
        if (_macroRecordingState != MacroRecordingSessionState.Idle ||
            _viewModel.InputMapping.SelectedMacro is null)
        {
            return;
        }
        if (!_viewModel.CanRecordMacroInput)
        {
            SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.InputChainNotReady", "P0U 输入链未就绪，无法开始宏录制。"));
            return;
        }

        Task startTask = StartMacroRecordingSessionCoreAsync();
        _macroRecordingStartTask = startTask;
        try
        {
            await startTask;
        }
        finally
        {
            if (ReferenceEquals(_macroRecordingStartTask, startTask))
            {
                _macroRecordingStartTask = null;
            }
        }
    }

    private async Task StartMacroRecordingSessionCoreAsync()
    {
        long generation = ++_macroRecordingGeneration;
        _macroRecordingState = MacroRecordingSessionState.Starting;
        UpdateLivePreviewSubscription();
        SetMacroRecordingTransitionUi(B4L("Loc.B4.Main.Macro.Starting", "正在开始录制…"));

        var sessionCts = new CancellationTokenSource();
        var sessionClient = new D10PipeClient();
        var localRecorder = new MacroInputRecorder();
        _macroRecordingSessionCts?.Dispose();
        _macroRecordingSessionCts = sessionCts;
        _macroRecordingClient = sessionClient;

        bool startRequestIssued = false;
        bool startResponseReceived = false;
        bool backendOwnershipAcquired = false;
        long backendStartedQpc = 0;
        try
        {
            startRequestIssued = true;
            MacroRecordingSnapshot serviceSnapshot = await sessionClient.StartMacroRecordingAsync(sessionCts.Token);
            startResponseReceived = true;
            if (!serviceSnapshot.Active || serviceSnapshot.StartedQpc <= 0)
            {
                throw new InvalidOperationException(B4L("Loc.B4.Main.Macro.InvalidSession", "后台未返回有效的宏录制会话身份。"));
            }

            backendStartedQpc = serviceSnapshot.StartedQpc;
            backendOwnershipAcquired = true;
            _macroRecordingBackendStartedQpc = backendStartedQpc;

            if (generation != _macroRecordingGeneration ||
                _macroRecordingState != MacroRecordingSessionState.Starting ||
                sessionCts.IsCancellationRequested)
            {
                await JoinOrOwnFailedMacroRecordingStartCleanupAsync(
                    generation,
                    sessionClient,
                    localRecorder,
                    backendStartedQpc,
                    backendMayNeedTeardown: true,
                    statusResolver: () => B4L("Loc.B4.Main.Macro.StartCancelled", "宏录制开始已取消。"));
                return;
            }

            // Backend ownership is acquired first, then the local recorder arms on its dedicated
            // hook thread. The user-visible recording timeline starts only when both sides are
            // active; controller edges from the short Starting handoff window are filtered out.
            MacroCaptureExclusionRect? exclusion = TryGetScreenExclusionRect(MacroRecordButton);
            localRecorder.SetModalKeyboardUiPassthrough(_macroModalKeyboardUiPassthrough);
            localRecorder.Start(exclusion, suppressPhysicalKeyboardOutput: true);
            _macroRecordingStartedQpc = Math.Max(backendStartedQpc, localRecorder.ExclusiveActivatedQpc);
            _macroInputRecorder?.Dispose();
            _macroInputRecorder = localRecorder;

            _macroRecordingState = MacroRecordingSessionState.Active;
            SetMacroRecordingUi(active: true, newEventCount: 0);
            MacroTimelineEmptyPanel.Visibility = Visibility.Collapsed;
            MacroRecordButton.UpdateLayout();
            InitializeMacroRecordingLiveTimeline();
            _macroRecordingLastControllerEventCount = -1;
            _macroRecordingLastLocalEventCount = -1;
            _macroRecordingTimer.Start();
            await RefreshMacroRecordingLiveAsync();
            if (generation == _macroRecordingGeneration &&
                _macroRecordingState == MacroRecordingSessionState.Active)
            {
                SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.RecordingExclusive", "正在独占录制。键盘与手柄不会透传到其他应用；本程序自己的鼠标操作不会写入宏。新输入会继续追加并自动跟随。"));
            }
        }
        catch (OperationCanceledException) when (sessionCts.IsCancellationRequested)
        {
            bool backendMayNeedTeardown = backendOwnershipAcquired || (startRequestIssued && !startResponseReceived);
            await JoinOrOwnFailedMacroRecordingStartCleanupAsync(
                generation,
                sessionClient,
                localRecorder,
                backendStartedQpc,
                backendMayNeedTeardown,
                () => B4L("Loc.B4.Main.Macro.StartCancelled", "宏录制开始已取消。"));
        }
        catch (Exception ex)
        {
            // A Service-level rejection is a completed response and therefore cannot have granted
            // this Pipe ownership. Transport/timeout failure before a response is ambiguous: the
            // backend may already have started, so owner-pipe teardown must be confirmed read-only.
            bool backendMayNeedTeardown = backendOwnershipAcquired ||
                                          (startRequestIssued && !startResponseReceived && ex is not D10ServiceException);
            await JoinOrOwnFailedMacroRecordingStartCleanupAsync(
                generation,
                sessionClient,
                localRecorder,
                backendStartedQpc,
                backendMayNeedTeardown,
                () => B4LF("Loc.B4.Main.Macro.StartFailed", $"无法开始录制：{B4Detail(ex.Message)}"));
        }
    }

    private async Task JoinOrOwnFailedMacroRecordingStartCleanupAsync(
        long generation,
        D10PipeClient sessionClient,
        MacroInputRecorder localRecorder,
        long expectedStartedQpc,
        bool backendMayNeedTeardown,
        Func<string> statusResolver)
    {
        localRecorder.Dispose();
        if (ReferenceEquals(_macroInputRecorder, localRecorder))
        {
            _macroInputRecorder = null;
        }

        if (generation == _macroRecordingGeneration &&
            _macroRecordingState != MacroRecordingSessionState.Stopping)
        {
            _macroRecordingState = MacroRecordingSessionState.Recovering;
            SetMacroRecordingTransitionUi(B4L("Loc.B4.Main.Macro.Recovering", "正在恢复录制会话…"));
        }

        Task cleanupOwner = CompleteFailedMacroRecordingStartCleanupAsync(
            generation,
            sessionClient,
            expectedStartedQpc,
            backendMayNeedTeardown,
            statusResolver);

        // If Stop-during-Starting already owns _macroRecordingCloseTask, it is waiting for the
        // current Start task and therefore indirectly joins this cleanup. Otherwise publish this
        // cleanup itself as the close barrier so Back/Close/Exit cannot cross Recovering.
        bool ownsPublishedBarrier = false;
        if (_macroRecordingCloseTask is null)
        {
            _macroRecordingCloseTask = cleanupOwner;
            ownsPublishedBarrier = true;
        }

        try
        {
            await cleanupOwner;
        }
        finally
        {
            if (ownsPublishedBarrier && ReferenceEquals(_macroRecordingCloseTask, cleanupOwner))
            {
                _macroRecordingCloseTask = null;
            }
        }
    }

    private async Task CompleteFailedMacroRecordingStartCleanupAsync(
        long generation,
        D10PipeClient sessionClient,
        long expectedStartedQpc,
        bool backendMayNeedTeardown,
        Func<string> statusResolver)
    {
        bool backendConfirmedStopped = await CloseFailedMacroRecordingStartOwnerAsync(
            sessionClient,
            expectedStartedQpc,
            backendMayNeedTeardown);

        if (generation != _macroRecordingGeneration)
        {
            return;
        }

        _macroRecordingSessionCts?.Dispose();
        _macroRecordingSessionCts = null;
        _macroRecordingRefreshCts?.Dispose();
        _macroRecordingRefreshCts = null;
        CompleteMacroRecordingSessionUi(
            backendConfirmedStopped ? MacroRecordingSessionState.Idle : MacroRecordingSessionState.Disconnected);
        RefreshMacroTimeline();
        SetMacroEditorStatus(() => backendConfirmedStopped
            ? statusResolver()
            : statusResolver() + B4L("Loc.B4.Main.Macro.BackendExitUnconfirmedSuffix", " 后台最终退出状态无法确认；已进入断开保护状态。"));
    }

    private async Task<bool> CloseFailedMacroRecordingStartOwnerAsync(
        D10PipeClient sessionClient,
        long expectedStartedQpc,
        bool backendMayNeedTeardown)
    {
        if (!backendMayNeedTeardown)
        {
            await DisposeMacroRecordingClientAsync(sessionClient);
            if (ReferenceEquals(_macroRecordingClient, sessionClient))
            {
                _macroRecordingClient = null;
            }
            return true;
        }

        if (expectedStartedQpc > 0)
        {
            MacroRecordingSnapshot? snapshot = null;
            try
            {
                snapshot = await sessionClient.StopMacroRecordingAsync(CancellationToken.None);
            }
            catch
            {
                snapshot = await RecoverFinalMacroRecordingSnapshotAsync(sessionClient, expectedStartedQpc);
            }

            await DisposeMacroRecordingClientAsync(sessionClient);
            if (ReferenceEquals(_macroRecordingClient, sessionClient))
            {
                _macroRecordingClient = null;
            }
            return snapshot is { Active: false, StartedQpc: > 0 } &&
                   snapshot.StartedQpc == expectedStartedQpc;
        }

        // The Start request may have reached Service but lost its response, so GUI has no StartedQpc.
        // Closing the owner Pipe triggers Service-side generation-scoped teardown. A fresh read-only
        // Pipe may confirm that no backend recording remains, but must never Stop an unknown owner.
        await DisposeMacroRecordingClientAsync(sessionClient);
        if (ReferenceEquals(_macroRecordingClient, sessionClient))
        {
            _macroRecordingClient = null;
        }

        var recoveryClient = new D10PipeClient();
        try
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                MacroRecordingSnapshot snapshot = await recoveryClient.GetMacroRecordingAsync(CancellationToken.None);
                if (!snapshot.Active)
                {
                    return true;
                }
                await Task.Delay(80).ConfigureAwait(true);
            }
        }
        catch
        {
        }
        finally
        {
            await DisposeMacroRecordingClientAsync(recoveryClient);
        }
        return false;
    }

    private async Task StopMacroRecordingSessionAsync(bool appendCapturedSteps)
    {
        Task? existingClose = _macroRecordingCloseTask;
        if (existingClose is not null)
        {
            try { await existingClose; } catch { }
            return;
        }

        Task closeOwner = StopMacroRecordingSessionCoreAsync(appendCapturedSteps);
        _macroRecordingCloseTask = closeOwner;
        try
        {
            await closeOwner;
        }
        finally
        {
            if (ReferenceEquals(_macroRecordingCloseTask, closeOwner))
            {
                _macroRecordingCloseTask = null;
            }
        }
    }

    private async Task StopMacroRecordingSessionCoreAsync(bool appendCapturedSteps)
    {
        if (_macroRecordingState == MacroRecordingSessionState.Idle ||
            _macroRecordingState == MacroRecordingSessionState.Disconnected)
        {
            return;
        }

        if (_macroRecordingState == MacroRecordingSessionState.Starting)
        {
            // Claim cancellation ownership before signalling the Start token. If the backend Start
            // response wins the cancellation race, Start sees Stopping instead of Starting and
            // generation-scoped ForceClose tears that just-acquired backend session down rather
            // than publishing Active after the user has already requested Stop/Exit.
            long startingGeneration = _macroRecordingGeneration;
            _macroRecordingState = MacroRecordingSessionState.Stopping;
            SetMacroRecordingTransitionUi(B4L("Loc.B4.Main.Macro.CancellingStart", "正在取消录制启动…"));
            _macroRecordingSessionCts?.Cancel();
            Task? starting = _macroRecordingStartTask;
            if (starting is not null)
            {
                try { await starting; } catch { }
            }

            if (startingGeneration == _macroRecordingGeneration &&
                _macroRecordingState == MacroRecordingSessionState.Stopping)
            {
                D10PipeClient? startingClient = _macroRecordingClient;
                await DisposeMacroRecordingClientAsync(startingClient);
                if (ReferenceEquals(_macroRecordingClient, startingClient))
                {
                    _macroRecordingClient = null;
                }
                _macroRecordingSessionCts?.Dispose();
                _macroRecordingSessionCts = null;
                CompleteMacroRecordingSessionUi(MacroRecordingSessionState.Idle);
                SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.StartCancelled", "宏录制开始已取消。"));
            }
            return;
        }

        if (_macroRecordingState is MacroRecordingSessionState.Stopping or MacroRecordingSessionState.Recovering)
        {
            // Normally all callers reach this state through _macroRecordingCloseTask and wait
            // for its owner above. This remains a fail-closed guard for impossible reentry.
            return;
        }

        long generation = _macroRecordingGeneration;
        _macroRecordingState = MacroRecordingSessionState.Stopping;
        _macroRecordingTimer.Stop();
        _macroRecordingRefreshCts?.Cancel();
        SetMacroRecordingTransitionUi(B4L("Loc.B4.Main.Macro.Stopping", "正在停止录制…"));

        long stopRequestQpc = Stopwatch.GetTimestamp();
        IReadOnlyList<MacroCapturedInputEvent> localEvents = _macroInputRecorder?.StopAndSnapshot()
            ?? Array.Empty<MacroCapturedInputEvent>();
        string? localHealthError = _macroInputRecorder?.LastHealthError;
        _macroInputRecorder?.Dispose();
        _macroInputRecorder = null;

        D10PipeClient? sessionClient = _macroRecordingClient;
        MacroRecordingSnapshot? serviceSnapshot = null;
        Exception? primaryStopError = null;
        if (sessionClient is not null)
        {
            try
            {
                serviceSnapshot = await sessionClient.StopMacroRecordingAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                primaryStopError = ex;
                _macroRecordingState = MacroRecordingSessionState.Recovering;
                SetMacroRecordingTransitionUi(B4L("Loc.B4.Main.Macro.Recovering", "正在恢复录制会话…"));
                serviceSnapshot = await RecoverFinalMacroRecordingSnapshotAsync(
                    sessionClient,
                    _macroRecordingBackendStartedQpc);
            }
        }

        if (generation != _macroRecordingGeneration)
        {
            return;
        }

        bool backendConfirmedStopped =
            serviceSnapshot is { Active: false, StartedQpc: > 0 } &&
            serviceSnapshot.StartedQpc == _macroRecordingBackendStartedQpc;
        MacroRecordingSessionState finalState = backendConfirmedStopped
            ? MacroRecordingSessionState.Idle
            : MacroRecordingSessionState.Disconnected;
        await DisposeMacroRecordingClientAsync(sessionClient);
        _macroRecordingClient = null;
        _macroRecordingSessionCts?.Dispose();
        _macroRecordingSessionCts = null;
        _macroRecordingRefreshCts?.Dispose();
        _macroRecordingRefreshCts = null;

        // Keep Stopping/Recovering published until the final snapshot has been normalized,
        // validated and (when requested) appended. Exit/navigation/profile gates therefore wait
        // for the same close owner instead of observing a false Idle while finalization still runs.
        try
        {
            if (!backendConfirmedStopped)
            {
                RefreshMacroTimeline();
                ScrollMacroTimelineToEnd();
                string? primaryStopRawDetail = primaryStopError?.Message;
                Func<string> reasonResolver = string.IsNullOrWhiteSpace(primaryStopRawDetail)
                    ? () => B4L("Loc.B4.Main.Macro.BackendFinalUnknown", "后台最终状态无法确认")
                    : () => B4Detail(primaryStopRawDetail);
                SetMacroEditorStatus(() => B4LF("Loc.B4.Main.Macro.LocalAbortNoSnapshot", $"录制会话已在本地中止，但无法确认后台最终快照；本次不会伪造空的手柄录制数据。原因：{reasonResolver()}"));
                return;
            }

            if (!appendCapturedSteps)
            {
                RefreshMacroTimeline();
                ScrollMacroTimelineToEnd();
                if (!string.IsNullOrWhiteSpace(localHealthError))
                {
                    SetMacroEditorStatus(() => B4LF("Loc.B4.Main.Macro.HookCleanup", $"录制已停止；本地 Hook 收尾报告：{B4Detail(localHealthError)}"));
                }
                return;
            }

            long finalCutoffQpc = CalculateMacroRecordingFinalCutoffQpc(
                stopRequestQpc,
                serviceSnapshot!.Events,
                localEvents);
            List<MacroStepDefinition> steps = BuildRecordedMacroSteps(
                serviceSnapshot.Events,
                localEvents,
                finalCutoffQpc);
            MacroEditorViewModel? macro = _viewModel.InputMapping.SelectedMacro;
            if (macro is null)
            {
                return;
            }
            if (steps.Count == 0)
            {
                RefreshMacroTimeline();
                ScrollMacroTimelineToEnd();
                SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.NoInput", "录制结束，但没有捕获到可用输入。") +
                    (string.IsNullOrWhiteSpace(localHealthError) ? string.Empty : B4LF("Loc.B4.Main.Macro.HookSuffix", $" Hook：{B4Detail(localHealthError)}")));
                return;
            }
            if (macro.Steps.Count + steps.Count > InputMappingProfile.MaxMacroSteps)
            {
                RefreshMacroTimeline();
                SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.TooLargeResult", "录制结果过大，已超过内部安全上限；本次结果未写入。"));
                return;
            }
            MacroDefinition timingCandidate = macro.Build();
            timingCandidate.Steps.AddRange(steps.Select(step => step.Clone()));
            int totalDelay = 0;
            foreach (MacroPhase phase in Enum.GetValues<MacroPhase>())
            {
                totalDelay = checked(totalDelay + InputMappingProfile.CalculateEffectivePhaseDelay(timingCandidate, phase));
            }
            if (totalDelay > 120_000)
            {
                RefreshMacroTimeline();
                SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.WaitTooLong", "录制结果使当前模式下的单轮有效等待超过 120 秒；本次结果未写入。"));
                return;
            }

            _viewModel.InputMapping.AddMacroSteps(steps);
            RefreshMacroTimeline();
            ScrollMacroTimelineToEnd();
            int completedEventCount = steps.Count(step => step.Kind != MacroStepKind.Delay);
            SetMacroEditorStatus(() => B4LF("Loc.B4.Main.Macro.Completed", $"录制完成：已追加 {completedEventCount} 个输入事件。") +
                (string.IsNullOrWhiteSpace(localHealthError) ? string.Empty : B4LF("Loc.B4.Main.Macro.HookSuffix", $" Hook：{B4Detail(localHealthError)}")));
        }
        catch (Exception ex)
        {
            RefreshMacroTimeline();
            ScrollMacroTimelineToEnd();
            SetMacroEditorStatus(() => B4LF("Loc.B4.Main.Macro.FinishFailed", $"录制收尾失败，本次结果未继续提交：{B4Detail(ex.Message)}"));
        }
        finally
        {
            CompleteMacroRecordingSessionUi(finalState);
        }
    }

    private async Task<MacroRecordingSnapshot?> RecoverFinalMacroRecordingSnapshotAsync(
        D10PipeClient ownerClient,
        long expectedStartedQpc)
    {
        // Stop is a session-critical command. If the first request loses its pipe after the
        // backend has already acted, reconnect and read the retained final snapshot instead of
        // fabricating an empty controller event list. Disposing the original owner also triggers
        // the Service-side crash-safe owner teardown.
        try
        {
            MacroRecordingSnapshot snapshot = await ownerClient.GetMacroRecordingAsync(CancellationToken.None);
            if (snapshot.StartedQpc != expectedStartedQpc)
            {
                return null;
            }
            if (snapshot.Active)
            {
                snapshot = await ownerClient.StopMacroRecordingAsync(CancellationToken.None);
            }
            if (!snapshot.Active && snapshot.StartedQpc == expectedStartedQpc)
            {
                return snapshot;
            }
        }
        catch
        {
        }

        await DisposeMacroRecordingClientAsync(ownerClient);
        var recoveryClient = new D10PipeClient();
        try
        {
            // A recovery Pipe is deliberately read-only. Closing the original owner Pipe triggers
            // Service-side generation-scoped teardown; a non-owner must never gain authority to
            // Stop whatever recording happens to be current. Poll briefly for the retained final
            // snapshot instead.
            for (int attempt = 0; attempt < 6; attempt++)
            {
                MacroRecordingSnapshot snapshot = await recoveryClient.GetMacroRecordingAsync(CancellationToken.None);
                if (snapshot.StartedQpc != expectedStartedQpc)
                {
                    return null;
                }
                if (!snapshot.Active)
                {
                    return snapshot;
                }
                await Task.Delay(80).ConfigureAwait(true);
            }
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            await DisposeMacroRecordingClientAsync(recoveryClient);
        }
    }

    private static async Task DisposeMacroRecordingClientAsync(D10PipeClient? client)
    {
        if (client is null)
        {
            return;
        }
        try { await client.DisposeAsync(); } catch { }
    }

    private void CompleteMacroRecordingSessionUi(MacroRecordingSessionState finalState)
    {
        _macroRecordingState = finalState;
        UpdateLivePreviewSubscription();
        _macroRecordingTimer.Stop();
        _macroRecordingRefreshBusy = false;
        _macroRecordingLastControllerEventCount = -1;
        _macroRecordingLastLocalEventCount = -1;
        _macroRecordingStartedQpc = 0;
        _macroRecordingBackendStartedQpc = 0;
        SetMacroRecordingUi(active: false, newEventCount: 0);
    }

    private void SetMacroRecordingTransitionUi(string status)
    {
        MacroRecordButton.IsEnabled = false;
        MacroPlaybackModeCombo.IsEnabled = false;
        MacroEditorNameTextBox.IsEnabled = false;
        MacroPhaseTabsPanel.IsEnabled = false;
        MacroAddActionButton.IsEnabled = false;
        MacroClearButton.IsEnabled = false;
        MacroStandardDelayTextBox.IsEnabled = false;
        MacroRepeatIntervalTextBox.IsEnabled = false;
        MacroStandardDelayRadio.IsEnabled = false;
        MacroActualDelayRadio.IsEnabled = false;
        MacroShowPressReleaseCheckBox.IsEnabled = false;
        MacroTimelineItems.IsHitTestVisible = false;
        MacroContentSubtitleText.Text = status;
        MacroContentSubtitleText.Foreground = (WpfBrush)FindResource("DangerBrush");
    }

    private static long CalculateMacroRecordingFinalCutoffQpc(
        long stopRequestQpc,
        IReadOnlyList<MacroRecordedControllerEvent> controllerEvents,
        IReadOnlyList<MacroCapturedInputEvent> localEvents)
    {
        long cutoff = stopRequestQpc;
        foreach (MacroRecordedControllerEvent item in controllerEvents)
        {
            cutoff = Math.Max(cutoff, item.QpcTicks);
        }
        foreach (MacroCapturedInputEvent item in localEvents)
        {
            cutoff = Math.Max(cutoff, item.QpcTicks);
        }
        return cutoff;
    }

    private List<(long Qpc, MacroStepDefinition Step, string Identity, bool IsDown)> CollectRecordedMacroEvents(
        IReadOnlyList<MacroRecordedControllerEvent> controllerEvents,
        IReadOnlyList<MacroCapturedInputEvent> localEvents)
    {
        MacroPhase phase = GetActiveMacroPhase();
        var events = new List<(long Qpc, MacroStepDefinition Step, string Identity, bool IsDown)>();
        foreach (MacroRecordedControllerEvent item in controllerEvents)
        {
            if (_macroRecordingStartedQpc > 0 && item.QpcTicks < _macroRecordingStartedQpc)
            {
                continue;
            }
            MacroStepDefinition step = item.ControlKind == MacroRecordedControlKind.GamepadButton
                ? new MacroStepDefinition
                {
                    Kind = item.IsDown ? MacroStepKind.Press : MacroStepKind.Release,
                    TargetKind = MacroStepTargetKind.GamepadButton,
                    Button = item.Button,
                    Phase = phase
                }
                : new MacroStepDefinition
                {
                    Kind = item.IsDown ? MacroStepKind.Press : MacroStepKind.Release,
                    TargetKind = MacroStepTargetKind.GamepadTrigger,
                    Trigger = item.Trigger,
                    Phase = phase
                };
            string identity = item.ControlKind == MacroRecordedControlKind.GamepadButton
                ? "g:" + item.Button
                : "t:" + item.Trigger;
            events.Add((item.QpcTicks, step, identity, item.IsDown));
        }

        foreach (MacroCapturedInputEvent item in localEvents)
        {
            if (_macroRecordingStartedQpc > 0 && item.QpcTicks < _macroRecordingStartedQpc)
            {
                continue;
            }
            MacroStepDefinition step = new()
            {
                Kind = item.IsDown ? MacroStepKind.Press : MacroStepKind.Release,
                TargetKind = item.TargetKind,
                Button = item.Button,
                Trigger = item.Trigger,
                Key = item.Key,
                MouseAction = item.MouseAction,
                Phase = phase
            };
            string identity = item.TargetKind == MacroStepTargetKind.KeyboardKey
                ? "k:" + item.Key
                : "m:" + item.MouseAction;
            events.Add((item.QpcTicks, step, identity, item.IsDown));
        }

        // LINQ OrderBy is stable: identical QPC timestamps retain deterministic capture-list order.
        // List<T>.Sort is not stable and could randomly swap same-timestamp edges.
        return events.OrderBy(item => item.Qpc).ToList();
    }

    private static List<(long Qpc, MacroStepDefinition Step, string Identity, bool IsDown)> NormalizeRecordedMacroEvents(
        IReadOnlyList<(long Qpc, MacroStepDefinition Step, string Identity, bool IsDown)> events,
        MacroPlaybackMode playbackMode,
        bool synthesizeHeldReleases,
        long stopQpc)
    {
        var normalized = new List<(long Qpc, MacroStepDefinition Step, string Identity, bool IsDown)>();
        var held = new Dictionary<string, (MacroStepDefinition Step, long Qpc)>();
        bool holdOnly = playbackMode == MacroPlaybackMode.ToggleHold;
        foreach (var item in events)
        {
            if (item.IsDown)
            {
                if (held.ContainsKey(item.Identity))
                {
                    continue;
                }

                held[item.Identity] = (item.Step, item.Qpc);
                normalized.Add(item);
                continue;
            }

            // A hold macro keeps each target's first press for this capture, not its physical release.
            if (holdOnly || !held.Remove(item.Identity))
            {
                continue;
            }
            normalized.Add(item);
        }

        if (synthesizeHeldReleases && !holdOnly)
        {
            foreach (KeyValuePair<string, (MacroStepDefinition Step, long Qpc)> entry in held
                         .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                         .ToArray())
            {
                MacroStepDefinition release = entry.Value.Step.Clone();
                release.Kind = MacroStepKind.Release;
                normalized.Add((stopQpc, release, entry.Key, false));
            }
        }

        // Preserve the already-deterministic tie order established by CollectRecordedMacroEvents.
        return normalized.OrderBy(item => item.Qpc).ToList();
    }

    private List<MacroStepDefinition> BuildTimedRecordedMacroSteps(
        IReadOnlyList<(long Qpc, MacroStepDefinition Step, string Identity, bool IsDown)> normalized)
    {
        var result = new List<MacroStepDefinition>();
        long? previousQpc = null;
        MacroEditorViewModel? macro = _viewModel.InputMapping.SelectedMacro;
        int standardDelay = macro?.StandardDelayMilliseconds ?? ReadStandardDelay();
        bool useRecordedDelays = macro?.UseRecordedDelays == true;

        foreach (var item in normalized)
        {
            if (previousQpc is long previous)
            {
                int recordedDelay = (int)Math.Round(
                    (item.Qpc - previous) * 1000.0 / Stopwatch.Frequency,
                    MidpointRounding.AwayFromZero);
                if (recordedDelay >= 1)
                {
                    recordedDelay = Math.Clamp(recordedDelay, 1, 60_000);
                    result.Add(new MacroStepDefinition
                    {
                        Kind = MacroStepKind.Delay,
                        Phase = item.Step.Phase,
                        RecordedDelayMilliseconds = recordedDelay,
                        DelayMilliseconds = useRecordedDelays ? recordedDelay : standardDelay,
                        IsTimingBoundary = true
                    });
                }
            }

            result.Add(item.Step);
            previousQpc = item.Qpc;
        }
        return result;
    }

    private List<MacroStepDefinition> BuildRecordedMacroSteps(
        IReadOnlyList<MacroRecordedControllerEvent> controllerEvents,
        IReadOnlyList<MacroCapturedInputEvent> localEvents,
        long stopQpc)
    {
        List<(long Qpc, MacroStepDefinition Step, string Identity, bool IsDown)> events =
            CollectRecordedMacroEvents(controllerEvents, localEvents);
        if (events.Count == 0)
        {
            return new List<MacroStepDefinition>();
        }

        return BuildTimedRecordedMacroSteps(
            NormalizeRecordedMacroEvents(events, _macroEditorPlaybackMode, synthesizeHeldReleases: true, stopQpc: stopQpc));
    }

    private List<MacroStepDefinition> BuildLiveRecordedMacroSteps(
        IReadOnlyList<MacroRecordedControllerEvent> controllerEvents,
        IReadOnlyList<MacroCapturedInputEvent> localEvents)
    {
        List<(long Qpc, MacroStepDefinition Step, string Identity, bool IsDown)> events =
            CollectRecordedMacroEvents(controllerEvents, localEvents);
        if (events.Count == 0)
        {
            return new List<MacroStepDefinition>();
        }

        // Both surfaces use the same mode-specific capture semantics. Ordinary macros
        // synthesize held releases only on stop; hold macros keep press events only.
        return BuildTimedRecordedMacroSteps(
            NormalizeRecordedMacroEvents(events, _macroEditorPlaybackMode, synthesizeHeldReleases: false, stopQpc: 0));
    }

    private async void MacroRecordingTimer_Tick(object? sender, EventArgs e)
    {
        await RefreshMacroRecordingLiveAsync();
    }

    private void InitializeMacroRecordingLiveTimeline()
    {
        _macroRecordingLiveTimeline.Clear();
        MacroEditorViewModel? macro = _viewModel.InputMapping.SelectedMacro;
        if (macro is not null)
        {
            MacroPhase phase = GetActiveMacroPhase();
            List<MacroStepEditorViewModel> existing = macro.Steps
                .Where(step => step.Phase == phase)
                .ToList();
            foreach (MacroTimelineVisualItem item in BuildMacroTimelineVisualItems(
                         existing,
                         macro.UseRecordedDelays,
                         macro.UseRecordedDelays || macro.ShowPressRelease,
                         macro.StandardDelayMilliseconds))
            {
                _macroRecordingLiveTimeline.Add(item);
            }
        }
        MacroTimelineItems.ItemsSource = _macroRecordingLiveTimeline;
    }

    private static bool MacroTimelineVisualEquivalent(MacroTimelineVisualItem left, MacroTimelineVisualItem right) =>
        left.EventIndex == right.EventIndex &&
        string.Equals(left.Label, right.Label, StringComparison.Ordinal) &&
        string.Equals(left.DelayBeforeText, right.DelayBeforeText, StringComparison.Ordinal) &&
        string.Equals(left.DelayKindText, right.DelayKindText, StringComparison.Ordinal) &&
        left.ShowConnectorBefore == right.ShowConnectorBefore &&
        left.IsGamepad == right.IsGamepad &&
        left.IsKeyboard == right.IsKeyboard &&
        left.IsMousePrimary == right.IsMousePrimary &&
        left.IsMouseLeft == right.IsMouseLeft &&
        left.IsMouseMiddle == right.IsMouseMiddle &&
        left.IsMouseRight == right.IsMouseRight &&
        left.IsFunctional == right.IsFunctional &&
        left.IsCombined == right.IsCombined &&
        left.IsStandaloneDelay == right.IsStandaloneDelay &&
        left.IsDelayItem == right.IsDelayItem &&
        left.IsPress == right.IsPress &&
        left.IsRelease == right.IsRelease;

    private void SyncMacroRecordingLiveTimeline(IReadOnlyList<MacroTimelineVisualItem> next)
    {
        int common = 0;
        int shared = Math.Min(_macroRecordingLiveTimeline.Count, next.Count);
        while (common < shared && MacroTimelineVisualEquivalent(_macroRecordingLiveTimeline[common], next[common]))
        {
            common++;
        }

        while (_macroRecordingLiveTimeline.Count > common)
        {
            _macroRecordingLiveTimeline.RemoveAt(_macroRecordingLiveTimeline.Count - 1);
        }
        for (int i = common; i < next.Count; i++)
        {
            _macroRecordingLiveTimeline.Add(next[i]);
        }
    }

    private async Task RefreshMacroRecordingLiveAsync()
    {
        if (_macroRecordingState != MacroRecordingSessionState.Active || _macroRecordingRefreshBusy)
        {
            return;
        }

        MacroInputRecorder? localRecorder = _macroInputRecorder;
        if (localRecorder is null || !localRecorder.IsRunning || !string.IsNullOrWhiteSpace(localRecorder.LastHealthError))
        {
            string? hookRawDetail = localRecorder?.LastHealthError;
            Func<string> reasonResolver = string.IsNullOrWhiteSpace(hookRawDetail)
                ? () => B4L("Loc.B4.Main.Macro.HookStopped", "本地键盘/鼠标 Hook 已停止。")
                : () => B4LF("Loc.B4.Main.Macro.HookFault", $"本地键盘/鼠标 Hook 异常：{B4Detail(hookRawDetail)}");
            await AbortMacroRecordingSessionFromBackendLossAsync(
                _macroRecordingGeneration,
                reasonResolver);
            return;
        }

        D10PipeClient? client = _macroRecordingClient;
        if (client is null)
        {
            await AbortMacroRecordingSessionFromBackendLossAsync(
                _macroRecordingGeneration,
                () => B4L("Loc.B4.Main.Macro.ConnectionMissing", "录制专用连接不存在。"));
            return;
        }

        long generation = _macroRecordingGeneration;
        _macroRecordingRefreshBusy = true;
        var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(
            _macroRecordingSessionCts?.Token ?? CancellationToken.None);
        _macroRecordingRefreshCts?.Dispose();
        _macroRecordingRefreshCts = refreshCts;
        try
        {
            MacroRecordingSnapshot controller = await client.GetMacroRecordingAsync(refreshCts.Token);
            if (generation != _macroRecordingGeneration ||
                _macroRecordingState != MacroRecordingSessionState.Active)
            {
                return;
            }
            if (controller.StartedQpc != _macroRecordingBackendStartedQpc)
            {
                await AbortMacroRecordingSessionFromBackendLossAsync(
                    generation,
                    () => B4L("Loc.B4.Main.Macro.SessionChanged", "后台录制会话身份已变化。"));
                return;
            }
            if (!controller.Active)
            {
                await AbortMacroRecordingSessionFromBackendLossAsync(
                    generation,
                    () => B4L("Loc.B4.Main.Macro.SessionEnded", "后台已结束录制会话。"));
                return;
            }

            IReadOnlyList<MacroCapturedInputEvent> local = _macroInputRecorder?.Snapshot()
                ?? Array.Empty<MacroCapturedInputEvent>();
            int controllerCount = controller.Events.Count;
            int localCount = local.Count;
            if (controllerCount == _macroRecordingLastControllerEventCount &&
                localCount == _macroRecordingLastLocalEventCount)
            {
                return;
            }

            MacroEditorViewModel? macro = _viewModel.InputMapping.SelectedMacro;
            if (macro is null)
            {
                return;
            }
            List<MacroStepDefinition> steps = BuildLiveRecordedMacroSteps(controller.Events, local);
            MacroPhase phase = GetActiveMacroPhase();
            List<MacroStepEditorViewModel> existing = macro.Steps
                .Where(step => step.Phase == phase)
                .ToList();
            var combined = new List<MacroStepEditorViewModel>(existing);
            combined.AddRange(steps.Select(definition => new MacroStepEditorViewModel(definition)));
            var display = BuildMacroTimelineVisualItems(
                combined,
                macro.UseRecordedDelays,
                macro.ShowPressRelease || macro.UseRecordedDelays,
                macro.StandardDelayMilliseconds);
            if (generation != _macroRecordingGeneration ||
                _macroRecordingState != MacroRecordingSessionState.Active)
            {
                return;
            }
            SyncMacroRecordingLiveTimeline(display);
            if (!ReferenceEquals(MacroTimelineItems.ItemsSource, _macroRecordingLiveTimeline))
            {
                MacroTimelineItems.ItemsSource = _macroRecordingLiveTimeline;
            }

            _macroRecordingLastControllerEventCount = controllerCount;
            _macroRecordingLastLocalEventCount = localCount;
            int totalExisting = existing.Count(step => step.Kind != MacroStepKind.Delay);
            int newEvents = steps.Count(step => step.Kind != MacroStepKind.Delay);
            MacroEditorSummaryText.Text = totalExisting + newEvents == 0
                ? B4LF("Loc.B4.Main.Macro.ZeroEvents", $"0 个输入事件 · {InputMappingViewModel.GetMacroPlaybackDisplay(macro.PlaybackMode)}")
                : B4LF("Loc.B4.Main.Macro.EventSummary", $"{totalExisting + newEvents} 个输入事件 · {InputMappingViewModel.GetMacroPlaybackDisplay(macro.PlaybackMode)}");
            // Update only live counter text; do not reapply recording chrome on every preview tick.
            MacroContentSubtitleText.Text = B4LF("Loc.B4.Main.Macro.RecordingCount", $"● 正在录制 · 已新增 {newEvents} 个输入事件");
            ScrollMacroTimelineToEnd();
        }
        catch (OperationCanceledException) when (
            generation != _macroRecordingGeneration ||
            _macroRecordingState != MacroRecordingSessionState.Active ||
            refreshCts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (generation == _macroRecordingGeneration &&
                _macroRecordingState == MacroRecordingSessionState.Active)
            {
                string rawDetail = ex.Message;
                await AbortMacroRecordingSessionFromBackendLossAsync(generation, () => B4Detail(rawDetail));
            }
        }
        finally
        {
            if (ReferenceEquals(_macroRecordingRefreshCts, refreshCts))
            {
                _macroRecordingRefreshCts = null;
            }
            refreshCts.Dispose();
            _macroRecordingRefreshBusy = false;
        }
    }

    private async Task AbortMacroRecordingSessionFromBackendLossAsync(long generation, Func<string> reasonResolver)
    {
        Task? existingClose = _macroRecordingCloseTask;
        if (existingClose is not null)
        {
            try { await existingClose; } catch { }
            return;
        }

        Task closeOwner = AbortMacroRecordingSessionFromBackendLossCoreAsync(generation, reasonResolver);
        _macroRecordingCloseTask = closeOwner;
        try
        {
            await closeOwner;
        }
        finally
        {
            if (ReferenceEquals(_macroRecordingCloseTask, closeOwner))
            {
                _macroRecordingCloseTask = null;
            }
        }
    }

    private async Task AbortMacroRecordingSessionFromBackendLossCoreAsync(long generation, Func<string> reasonResolver)
    {
        if (generation != _macroRecordingGeneration ||
            _macroRecordingState is MacroRecordingSessionState.Idle or MacroRecordingSessionState.Disconnected)
        {
            return;
        }

        _macroRecordingState = MacroRecordingSessionState.Recovering;
        _macroRecordingTimer.Stop();
        _macroInputRecorder?.StopAndSnapshot();
        string? hookError = _macroInputRecorder?.LastHealthError;
        _macroInputRecorder?.Dispose();
        _macroInputRecorder = null;

        D10PipeClient? client = _macroRecordingClient;
        await DisposeMacroRecordingClientAsync(client);
        if (generation != _macroRecordingGeneration)
        {
            return;
        }
        _macroRecordingClient = null;
        _macroRecordingSessionCts?.Dispose();
        _macroRecordingSessionCts = null;
        CompleteMacroRecordingSessionUi(MacroRecordingSessionState.Disconnected);
        RefreshMacroTimeline();
        SetMacroEditorStatus(() => B4LF("Loc.B4.Main.Macro.SessionAborted", $"录制会话已中止：{reasonResolver()}") +
            (string.IsNullOrWhiteSpace(hookError) ? string.Empty : B4LF("Loc.B4.Main.Macro.HookSuffix", $" Hook：{B4Detail(hookError)}")));
    }

    private MacroCaptureExclusionRect? TryGetScreenExclusionRect(FrameworkElement element)
    {
        try
        {
            WpfPoint topLeft = element.PointToScreen(new WpfPoint(0, 0));
            WpfPoint bottomRight = element.PointToScreen(new WpfPoint(element.ActualWidth, element.ActualHeight));
            return new MacroCaptureExclusionRect(
                (int)Math.Floor(topLeft.X),
                (int)Math.Floor(topLeft.Y),
                (int)Math.Ceiling(bottomRight.X),
                (int)Math.Ceiling(bottomRight.Y));
        }
        catch
        {
            return null;
        }
    }

    private int ReadStandardDelay() => TryReadDelay(MacroStandardDelayTextBox.Text, out int value) ? value : 50;

    private static bool TryReadDelay(string? text, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value is >= 1 and <= 60_000;

    private void SetMacroEditorStatus(string text)
    {
        _macroEditorStatusResolver = null;
        MacroEditorStatusText.Text = text;
    }

    private void SetMacroEditorStatus(Func<string> resolver)
    {
        _macroEditorStatusResolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        MacroEditorStatusText.Text = resolver();
    }

    private static bool TryParseMacroTargetId(string? targetId, out Guid id)
    {
        id = Guid.Empty;
        return targetId is not null &&
               targetId.StartsWith("macro:", StringComparison.Ordinal) &&
               Guid.TryParseExact(targetId[6..], "N", out id);
    }

    private static bool TryParseMouseTargetId(string targetId, out VirtualMouseAction action)
    {
        action = VirtualMouseAction.None;
        return targetId.StartsWith("mouse:", StringComparison.Ordinal) &&
               Enum.TryParse(targetId[6..], out action) &&
               action != VirtualMouseAction.None;
    }

    private static bool TryParseKeyboardTargetId(
        string targetId,
        out VirtualKeyboardKey key,
        out KeyboardModifier modifiers)
    {
        key = VirtualKeyboardKey.None;
        modifiers = KeyboardModifier.None;
        if (!targetId.StartsWith("key:", StringComparison.Ordinal))
        {
            return false;
        }
        string payload = targetId[4..];
        int separator = payload.IndexOf('|');
        string keyText = separator < 0 ? payload : payload[..separator];
        string modifierText = separator < 0 ? string.Empty : payload[(separator + 1)..];
        if (!Enum.TryParse(keyText, out key) || key == VirtualKeyboardKey.None)
        {
            return false;
        }
        if (modifierText.Length > 0 && !Enum.TryParse(modifierText, out modifiers))
        {
            key = VirtualKeyboardKey.None;
            modifiers = KeyboardModifier.None;
            return false;
        }
        return true;
    }

    private void InputMappingLayoutGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyInputMappingResponsiveLayout(e.NewSize.Width);
    }

    private void ApplyInputMappingResponsiveLayout(double width)
    {
        // Normal-window presentation is the visual baseline.
        // Maximized mode must not let the Stretch=Both Viewbox enlarge the controller
        // beyond the last measured normal-window presentation.
        if (WindowState == WindowState.Maximized)
        {
            MappingPaletteColumn.Width = new GridLength(306);
            MappingColumnGap.Width = new GridLength(12);
            ApplyMappingFooterButtonScale(fontSize: 12.0, horizontalPadding: 7.0, verticalPadding: 6.0);
            ApplyMappingPaletteTypography(isMaximized: true);
            ApplyMaximizedMappingScenePresentation();
            return;
        }

        ReleaseMaximizedMappingScenePresentation();
        ApplyMappingPaletteTypography(isMaximized: false);

        double sceneScale;
        if (width < 1250)
        {
            MappingPaletteColumn.Width = new GridLength(267);
            MappingColumnGap.Width = new GridLength(8);
            ApplyMappingFooterButtonScale(fontSize: 10.5, horizontalPadding: 5.0, verticalPadding: 5.0);
            sceneScale = 1.22;
        }
        else if (width < 1500)
        {
            MappingPaletteColumn.Width = new GridLength(286);
            MappingColumnGap.Width = new GridLength(10);
            ApplyMappingFooterButtonScale(fontSize: 11.5, horizontalPadding: 6.0, verticalPadding: 5.5);
            sceneScale = 1.24;
        }
        else
        {
            MappingPaletteColumn.Width = new GridLength(306);
            MappingColumnGap.Width = new GridLength(12);
            ApplyMappingFooterButtonScale(fontSize: 12.5, horizontalPadding: 7.0, verticalPadding: 6.0);
            sceneScale = 1.10;
        }

        _lastNormalMappingSceneScale = sceneScale;
        ApplyMappingSceneScale(scale: sceneScale, translateY: 46.0);

        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(CaptureNormalMappingScenePresentation));
    }

    private void CaptureNormalMappingScenePresentation()
    {
        if (WindowState != WindowState.Normal || MappingDeviceViewbox is null)
        {
            return;
        }

        if (MappingDeviceViewbox.ActualWidth > 100.0 && MappingDeviceViewbox.ActualHeight > 100.0)
        {
            _lastNormalMappingViewboxWidth = MappingDeviceViewbox.ActualWidth;
            _lastNormalMappingViewboxHeight = MappingDeviceViewbox.ActualHeight;
        }
    }

    private void ApplyMaximizedMappingScenePresentation()
    {
        if (MappingDeviceViewbox is null)
        {
            return;
        }

        double width = _lastNormalMappingViewboxWidth;
        double height = _lastNormalMappingViewboxHeight;

        if (width <= 100.0 || height <= 100.0)
        {
            // Fallback only when no normal mapping layout has ever been measured.
            double restoreWidth = RestoreBounds.Width > 500.0 ? RestoreBounds.Width : 1280.0;
            double restoreHeight = RestoreBounds.Height > 500.0 ? RestoreBounds.Height : 820.0;
            width = Math.Clamp(restoreWidth - 500.0, 760.0, 1080.0);
            height = Math.Clamp(restoreHeight - 250.0, 430.0, 610.0);
        }

        MappingDeviceViewbox.HorizontalAlignment = WpfHorizontalAlignment.Center;
        MappingDeviceViewbox.VerticalAlignment = WpfVerticalAlignment.Center;
        MappingDeviceViewbox.Width = width;
        MappingDeviceViewbox.Height = height;
        ApplyMappingSceneScale(scale: _lastNormalMappingSceneScale, translateY: 46.0);
    }

    private void ReleaseMaximizedMappingScenePresentation()
    {
        if (MappingDeviceViewbox is null)
        {
            return;
        }

        MappingDeviceViewbox.ClearValue(FrameworkElement.WidthProperty);
        MappingDeviceViewbox.ClearValue(FrameworkElement.HeightProperty);
        MappingDeviceViewbox.HorizontalAlignment = WpfHorizontalAlignment.Stretch;
        MappingDeviceViewbox.VerticalAlignment = WpfVerticalAlignment.Stretch;
    }

    private void ApplyMappingPaletteTypography(bool isMaximized)
    {
        double itemFontSize = isMaximized ? 15.0 : 14.0;
        double tabFontSize = isMaximized ? 14.0 : 13.0;

        if (ButtonActionsPanel is not null)
        {
            ButtonActionsPanel.FontSize = itemFontSize;
        }

        if (KeyboardActionsPanel is not null)
        {
            KeyboardActionsPanel.FontSize = itemFontSize;
        }

        if (MouseActionsPanel is not null)
        {
            MouseActionsPanel.FontSize = itemFontSize;
        }

        if (AnalogMouseActionsPanel is not null)
        {
            AnalogMouseActionsPanel.FontSize = itemFontSize;
        }

        if (MacroActionsPanel is not null)
        {
            MacroActionsPanel.FontSize = itemFontSize;
        }

        if (ButtonPaletteTab is not null)
        {
            ButtonPaletteTab.FontSize = tabFontSize;
        }

        if (KeyboardPaletteTab is not null)
        {
            KeyboardPaletteTab.FontSize = tabFontSize;
        }

        if (MousePaletteTab is not null)
        {
            MousePaletteTab.FontSize = tabFontSize;
        }

        if (MacroPaletteTab is not null)
        {
            MacroPaletteTab.FontSize = tabFontSize;
        }

        // Analog mode has two compact rows, so it no longer needs undersized labels.
        // Keep the same readable category typography as button mode.
        if (AnalogGamepadButtonPaletteTab is not null) AnalogGamepadButtonPaletteTab.FontSize = tabFontSize;
        if (AnalogMouseButtonPaletteTab is not null) AnalogMouseButtonPaletteTab.FontSize = tabFontSize;
        if (AnalogKeyboardPaletteTab is not null) AnalogKeyboardPaletteTab.FontSize = tabFontSize;
        if (AnalogMacroPaletteTab is not null) AnalogMacroPaletteTab.FontSize = tabFontSize;
        if (AnalogNativePaletteTab is not null) AnalogNativePaletteTab.FontSize = tabFontSize;
        if (AnalogMouseAxisPaletteTab is not null) AnalogMouseAxisPaletteTab.FontSize = tabFontSize;

        if (AnalogNativeActionsPanel is not null) AnalogNativeActionsPanel.FontSize = itemFontSize;
        if (AnalogMouseAxisActionsPanel is not null) AnalogMouseAxisActionsPanel.FontSize = itemFontSize;
    }

    private void ApplyMappingSceneScale(double scale, double translateY)
    {
        if (MappingSceneScaleTransform is not null)
        {
            MappingSceneScaleTransform.ScaleX = scale;
            MappingSceneScaleTransform.ScaleY = scale;
        }

        if (MappingSceneTranslateTransform is not null)
        {
            MappingSceneTranslateTransform.Y = translateY;
        }
    }

    private void ApplyMappingFooterButtonScale(double fontSize, double horizontalPadding, double verticalPadding)
    {
        // Auto-save removes the explicit save button; only the reset action remains here.
        Thickness padding = new(horizontalPadding, verticalPadding, horizontalPadding, verticalPadding);
        double minHeight = Math.Max(30.0, (verticalPadding * 2.0) + fontSize + 3.0);

        if (MappingResetButton is not null)
        {
            MappingResetButton.FontSize = fontSize;
            MappingResetButton.Padding = padding;
            MappingResetButton.MinHeight = minHeight;
        }
    }

    private void MappingTarget_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && TryGetMappingSource(element, out _))
        {
            // Do not classify MouseDown as a click. The same gesture may become a drag.
            // MappingCanvas_PreviewMouseLeftButtonUp opens quick actions only when no drag began.
            MappingQuickActionsPopup.IsOpen = false;
            DigitalWheelSettingsPopup.IsOpen = false;
            e.Handled = true;
        }
    }

    private void AnalogMappingTarget_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isAnalogMappingMode ||
            sender is not FrameworkElement element ||
            !TryGetAnalogMappingSource(element, out _))
        {
            return;
        }

        MappingQuickActionsPopup.IsOpen = false;
        DigitalWheelSettingsPopup.IsOpen = false;
        CloseAnalogAxisParameterEditors();
        _analogRightClickSource = null;
        _analogRightClickElement = null;
        e.Handled = true;
    }

    private void MappingCanvas_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _analogRightClickSource = null;
        _analogRightClickElement = null;
        _digitalWheelRightClickSource = null;
        _digitalWheelRightClickElement = null;

        FrameworkElement? element = FindMappingTargetElement(e.OriginalSource as DependencyObject);
        if (element is null)
        {
            return;
        }

        if (_isAnalogMappingMode)
        {
            if (!TryGetAnalogMappingSource(element, out AnalogInputSource source))
            {
                return;
            }

            AnalogBindingRowViewModel row = GetAnalogBindingRow(source);
            if (!row.IsMouseAxis && !row.IsGamepadStick && !row.IsTriggerTunable && !row.IsStickDirections)
            {
                return;
            }

            MappingQuickActionsPopup.IsOpen = false;
            DigitalWheelSettingsPopup.IsOpen = false;
            CloseAnalogAxisParameterEditors();
            _analogRightClickSource = source;
            _analogRightClickElement = element;
            e.Handled = true;
            return;
        }

        if (!TryGetMappingSource(element, out D10InputSource digitalSource))
        {
            return;
        }

        ButtonBindingRowViewModel digitalRow = GetButtonBindingRow(digitalSource);
        if (!TryParseMouseTargetId(digitalRow.SelectedTargetId, out VirtualMouseAction action) ||
            !InputMappingProfile.IsWheelMouseAction(action))
        {
            return;
        }

        MappingQuickActionsPopup.IsOpen = false;
        DigitalWheelSettingsPopup.IsOpen = false;
        CloseAnalogAxisParameterEditors();
        _digitalWheelRightClickSource = digitalSource;
        _digitalWheelRightClickElement = element;
        e.Handled = true;
    }

    private void MappingCanvas_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isAnalogMappingMode)
        {
            if (_analogRightClickSource is not AnalogInputSource source ||
                _analogRightClickElement is not FrameworkElement element)
            {
                _analogRightClickSource = null;
                _analogRightClickElement = null;
                return;
            }

            FrameworkElement? releasedElement = FindMappingTargetElement(e.OriginalSource as DependencyObject);
            _analogRightClickSource = null;
            _analogRightClickElement = null;
            if (!ReferenceEquals(releasedElement, element) ||
                !TryGetAnalogMappingSource(element, out AnalogInputSource releasedSource) ||
                releasedSource != source)
            {
                return;
            }

            AnalogBindingRowViewModel row = GetAnalogBindingRow(source);
            if (!row.IsMouseAxis && !row.IsGamepadStick && !row.IsTriggerTunable && !row.IsStickDirections)
            {
                return;
            }

            SelectAnalogMappingSource(source, element, showQuickActions: false);
            string title = $"{InputMappingViewModel.GetAnalogSourceName(source)} · {row.DiagramTargetDisplay}";

            if (row.IsGamepadStick || row.IsTriggerTunable || row.IsStickDirections)
            {
                OpenStickTuning(row);
            }
            else if (row.IsMouseControl)
            {
                DigitalWheelSettingsPopup.IsOpen = false;
                AnalogScrollAxisSettingsPopup.IsOpen = false;
                AnalogMouseAxisSettingsTitle.Text = title;
                AnalogMouseControlSettingsOverlay.Visibility = Visibility.Visible;
                Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(() =>
                    {
                        CenterAnalogMouseControlSettingsOverlay();
                        RefreshAnalogResponseCurvePreview();
                    }));
            }
            else if (row.IsScrollAxis)
            {
                DigitalWheelSettingsPopup.IsOpen = false;
                EndAnalogMouseAxisSettingsDrag();
                AnalogMouseControlSettingsOverlay.Visibility = Visibility.Collapsed;
                AnalogScrollAxisSettingsTitle.Text = title;
                AnalogScrollAxisSettingsPopup.PlacementTarget = element;
                AnalogScrollAxisSettingsPopup.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                AnalogScrollAxisSettingsPopup.IsOpen = false;
                AnalogScrollAxisSettingsPopup.IsOpen = true;
            }

            e.Handled = true;
            return;
        }

        if (_digitalWheelRightClickSource is not D10InputSource digitalSource ||
            _digitalWheelRightClickElement is not FrameworkElement digitalElement)
        {
            _digitalWheelRightClickSource = null;
            _digitalWheelRightClickElement = null;
            return;
        }

        FrameworkElement? releasedDigitalElement = FindMappingTargetElement(e.OriginalSource as DependencyObject);
        _digitalWheelRightClickSource = null;
        _digitalWheelRightClickElement = null;
        if (!ReferenceEquals(releasedDigitalElement, digitalElement) ||
            !TryGetMappingSource(digitalElement, out D10InputSource releasedDigitalSource) ||
            releasedDigitalSource != digitalSource)
        {
            return;
        }

        ButtonBindingRowViewModel digitalRow = GetButtonBindingRow(digitalSource);
        if (!TryParseMouseTargetId(digitalRow.SelectedTargetId, out VirtualMouseAction digitalAction) ||
            !InputMappingProfile.IsWheelMouseAction(digitalAction))
        {
            return;
        }

        SelectMappingSource(digitalSource, digitalElement, showQuickActions: false);
        CloseAnalogAxisParameterEditors();
        _syncingDigitalWheelRepeatPolicyUi = true;
        try
        {
            DigitalWheelApplyAllCheckBox.IsChecked = _viewModel.InputMapping.DigitalWheelRepeatAllEnabled;
            DigitalWheelIntervalApplyAllCheckBox.IsChecked = _viewModel.InputMapping.DigitalWheelRepeatIntervalAllEnabled;
        }
        finally
        {
            _syncingDigitalWheelRepeatPolicyUi = false;
        }
        DigitalWheelSettingsTitle.Text = $"{InputMappingViewModel.GetSourceName(digitalSource)} · {digitalRow.DiagramTargetDisplay}";
        DigitalWheelSettingsPopup.DataContext = digitalRow;
        DigitalWheelSettingsPopup.PlacementTarget = digitalElement;
        DigitalWheelSettingsPopup.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        DigitalWheelSettingsPopup.IsOpen = false;
        DigitalWheelSettingsPopup.IsOpen = true;
        e.Handled = true;
    }

    private void DigitalWheelApplyAll_CheckedChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingDigitalWheelRepeatPolicyUi)
        {
            return;
        }

        bool enabled = DigitalWheelApplyAllCheckBox?.IsChecked == true;
        _syncingDigitalWheelRepeatPolicyUi = true;
        try
        {
            _viewModel.InputMapping.SetDigitalWheelRepeatAllEnabled(enabled);
        }
        finally
        {
            _syncingDigitalWheelRepeatPolicyUi = false;
        }
    }

    private void DigitalWheelIntervalApplyAll_CheckedChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingDigitalWheelRepeatPolicyUi ||
            DigitalWheelSettingsPopup.DataContext is not ButtonBindingRowViewModel row)
        {
            return;
        }

        bool enabled = DigitalWheelIntervalApplyAllCheckBox?.IsChecked == true;
        _syncingDigitalWheelRepeatPolicyUi = true;
        try
        {
            _viewModel.InputMapping.SetDigitalWheelRepeatIntervalAllEnabled(
                enabled,
                row.WheelRepeatIntervalMilliseconds);
        }
        finally
        {
            _syncingDigitalWheelRepeatPolicyUi = false;
        }
    }

    private void DigitalWheelIntervalResetDefault_Click(object sender, RoutedEventArgs e)
    {
        if (DigitalWheelSettingsPopup.DataContext is not ButtonBindingRowViewModel row)
        {
            return;
        }

        _viewModel.InputMapping.ResetDigitalWheelRepeatIntervalToDefault(row);
    }

    private void DigitalWheelResetAll_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.InputMapping.ResetAllDigitalWheelRepeatSettings();

        _syncingDigitalWheelRepeatPolicyUi = true;
        try
        {
            DigitalWheelApplyAllCheckBox.IsChecked = false;
            DigitalWheelIntervalApplyAllCheckBox.IsChecked = false;
        }
        finally
        {
            _syncingDigitalWheelRepeatPolicyUi = false;
        }
    }

    private void CenterAnalogMouseControlSettingsOverlay()
    {
        if (AnalogMouseControlSettingsOverlay.Visibility != Visibility.Visible)
        {
            return;
        }

        AnalogMouseControlSettingsOverlay.UpdateLayout();
        AnalogMouseAxisSettingsBorder.Measure(new WpfSize(double.PositiveInfinity, double.PositiveInfinity));
        double editorWidth = AnalogMouseAxisSettingsBorder.ActualWidth > 0
            ? AnalogMouseAxisSettingsBorder.ActualWidth
            : AnalogMouseAxisSettingsBorder.DesiredSize.Width;
        double editorHeight = AnalogMouseAxisSettingsBorder.ActualHeight > 0
            ? AnalogMouseAxisSettingsBorder.ActualHeight
            : AnalogMouseAxisSettingsBorder.DesiredSize.Height;

        double canvasWidth = AnalogMouseControlSettingsCanvas.ActualWidth;
        double canvasHeight = AnalogMouseControlSettingsCanvas.ActualHeight;
        Canvas.SetLeft(AnalogMouseAxisSettingsBorder, Math.Max(0.0, (canvasWidth - editorWidth) * 0.5));
        Canvas.SetTop(AnalogMouseAxisSettingsBorder, Math.Max(0.0, (canvasHeight - editorHeight) * 0.5));
    }

    private void AnalogMouseAxisSettingsDragHandle_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (AnalogMouseControlSettingsOverlay.Visibility != Visibility.Visible || sender is not FrameworkElement handle)
        {
            return;
        }

        _analogSettingsDragging = true;
        _analogSettingsDragStartPoint = e.GetPosition(AnalogMouseControlSettingsCanvas);
        _analogSettingsDragStartLeft = GetFiniteCanvasPosition(Canvas.GetLeft(AnalogMouseAxisSettingsBorder));
        _analogSettingsDragStartTop = GetFiniteCanvasPosition(Canvas.GetTop(AnalogMouseAxisSettingsBorder));
        handle.CaptureMouse();
        e.Handled = true;
    }

    private void AnalogMouseAxisSettingsDragHandle_PreviewMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (!_analogSettingsDragging || e.LeftButton != MouseButtonState.Pressed || sender is not FrameworkElement handle)
        {
            return;
        }

        WpfPoint current = e.GetPosition(AnalogMouseControlSettingsCanvas);
        double dx = current.X - _analogSettingsDragStartPoint.X;
        double dy = current.Y - _analogSettingsDragStartPoint.Y;
        double maxX = Math.Max(0.0, AnalogMouseControlSettingsCanvas.ActualWidth - AnalogMouseAxisSettingsBorder.ActualWidth);
        double maxY = Math.Max(0.0, AnalogMouseControlSettingsCanvas.ActualHeight - AnalogMouseAxisSettingsBorder.ActualHeight);
        Canvas.SetLeft(AnalogMouseAxisSettingsBorder, Math.Clamp(_analogSettingsDragStartLeft + dx, 0.0, maxX));
        Canvas.SetTop(AnalogMouseAxisSettingsBorder, Math.Clamp(_analogSettingsDragStartTop + dy, 0.0, maxY));
        e.Handled = true;
    }

    private static double GetFiniteCanvasPosition(double value) => double.IsNaN(value) || double.IsInfinity(value) ? 0.0 : value;

    private void AnalogMouseAxisSettingsDragHandle_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndAnalogMouseAxisSettingsDrag();
        e.Handled = true;
    }

    private void EndAnalogMouseAxisSettingsDrag()
    {
        _analogSettingsDragging = false;
        if (AnalogMouseAxisSettingsDragHandle.IsMouseCaptured)
        {
            AnalogMouseAxisSettingsDragHandle.ReleaseMouseCapture();
        }
    }

    private void AnalogMouseAxisSettingsClose_Click(object sender, RoutedEventArgs e)
    {
        CommitFocusedAnalogPercentInput();
        EndAnalogMouseAxisSettingsDrag();
        AnalogMouseControlSettingsOverlay.Visibility = Visibility.Collapsed;
    }

    private void AnalogMouseControlSettingsBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        CommitFocusedAnalogPercentInput();
        EndAnalogMouseAxisSettingsDrag();
        AnalogMouseControlSettingsOverlay.Visibility = Visibility.Collapsed;
        e.Handled = true;
    }

    private void CloseAnalogAxisParameterEditors(bool closeMouseControlOverlay = true)
    {
        CloseStickTuning();
        EndAnalogMouseAxisSettingsDrag();
        AnalogScrollAxisSettingsPopup.IsOpen = false;
        if (closeMouseControlOverlay)
        {
            AnalogMouseControlSettingsOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void AnalogMouseAxisSettingsReset_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditInputMapping ||
            _viewModel.InputMapping.SelectedAnalogBinding is not AnalogBindingRowViewModel row || !row.IsMouseAxis)
        {
            return;
        }

        CommitFocusedAnalogPercentInput();
        row.DeadzonePercent = 0.0;
        row.InvertX = false;
        row.InvertY = false;

        if (row.IsMouseControl)
        {
            row.SensitivityPercent = 135;
            row.LowSpeedEndPercent = 40;
            row.LowSpeedGainPercent = 90;
            row.MiddleGainPercent = 122.2936452316488;
            row.HighSpeedStartPercent = 80;
            row.HighSpeedGainStepPerPercent = 0.030;
        }
        else if (row.IsScrollAxis)
        {
            row.ScrollSensitivityPercent = 100;
        }

        RefreshAnalogResponseCurvePreview();
    }

    private AnalogBindingRowViewModel GetAnalogBindingRow(AnalogInputSource source) => source switch
    {
        AnalogInputSource.LeftStick => _viewModel.InputMapping.LeftStickAnalogBinding,
        AnalogInputSource.RightStick => _viewModel.InputMapping.RightStickAnalogBinding,
        AnalogInputSource.LeftTrigger => _viewModel.InputMapping.LeftTriggerAnalogBinding,
        AnalogInputSource.RightTrigger => _viewModel.InputMapping.RightTriggerAnalogBinding,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, null)
    };

    private ButtonBindingRowViewModel GetButtonBindingRow(D10InputSource source) =>
        _viewModel.InputMapping.Bindings.First(row => row.Source == source);

    private void MappingAction_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditInputMapping ||
            sender is not WpfButton button || button.Tag is not string targetId)
        {
            return;
        }

        if (_isAnalogMappingMode)
        {
            if (_selectedAnalogMappingSource is not AnalogInputSource analogSource)
            {
                SetMappingInteractionHint(() => B3L("Loc.B3.Main.Mapping.SelectAnalogFirst", "先在右侧选择一个模拟轴"));
                return;
            }

            ApplyAnalogMappingAction(analogSource, targetId);
            return;
        }

        if (_selectedMappingSource is not D10InputSource source)
        {
            SetMappingInteractionHint(() => B3L("Loc.B3.Main.Mapping.SelectDigitalFirst", "先在右侧选择一个物理按键"));
            return;
        }

        ApplyMappingAction(source, targetId);
        MappingQuickActionsPopup.IsOpen = false;
    }

    private void MappingCanvas_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _mappingDragStartPoint = e.GetPosition(this);
        _mappingDragWasStarted = false;
        _suppressMappingClickOnRelease = false;
        _mappingDragSource = null;
        _analogMappingDragSource = null;
        _mappingDragSourceElement = null;

        FrameworkElement? sourceElement = FindMappingTargetElement(e.OriginalSource as DependencyObject);
        if (sourceElement is null)
        {
            return;
        }

        if (_isAnalogMappingMode)
        {
            if (TryGetAnalogMappingSource(sourceElement, out AnalogInputSource analogSource))
            {
                _analogMappingDragSource = analogSource;
                _mappingDragSourceElement = sourceElement;
            }
        }
        else if (TryGetMappingSource(sourceElement, out D10InputSource source))
        {
            _mappingDragSource = source;
            _mappingDragSourceElement = sourceElement;
        }
    }

    private void MappingCanvas_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_mappingDragWasStarted || _suppressMappingClickOnRelease)
        {
            // DoDragDrop owns this release. Never turn a completed/cancelled drag into a click,
            // regardless of whether WPF routes MouseUp before or just after DoDragDrop returns.
            _suppressMappingClickOnRelease = false;
            e.Handled = true;
            return;
        }

        FrameworkElement? sourceElement = FindMappingTargetElement(e.OriginalSource as DependencyObject);
        if (sourceElement is not null)
        {
            if (_isAnalogMappingMode && TryGetAnalogMappingSource(sourceElement, out AnalogInputSource analogSource))
            {
                SelectAnalogMappingSource(analogSource, sourceElement, showQuickActions: true);
                e.Handled = true;
            }
            else if (!_isAnalogMappingMode && TryGetMappingSource(sourceElement, out D10InputSource source))
            {
                SelectMappingSource(source, sourceElement, showQuickActions: true);
                e.Handled = true;
            }
        }

        _mappingDragSource = null;
        _analogMappingDragSource = null;
        _mappingDragSourceElement = null;
    }

    private void MappingCanvas_PreviewMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            _mappingDragSourceElement is not FrameworkElement sourceElement)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _mappingDragSource = null;
                _analogMappingDragSource = null;
                _mappingDragSourceElement = null;
            }
            return;
        }

        bool hasDigitalSource = !_isAnalogMappingMode && _mappingDragSource is D10InputSource;
        bool hasAnalogSource = _isAnalogMappingMode && _analogMappingDragSource is AnalogInputSource;
        if (!hasDigitalSource && !hasAnalogSource)
        {
            return;
        }

        WpfPoint current = e.GetPosition(this);
        if (Math.Abs(current.X - _mappingDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _mappingDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _mappingDragWasStarted = true;
        _suppressMappingClickOnRelease = true;
        MappingQuickActionsPopup.IsOpen = false;
        CloseAnalogAxisParameterEditors();
        try
        {
            if (_isAnalogMappingMode && _analogMappingDragSource is AnalogInputSource analogSource)
            {
                AnalogBindingDefinition payload = _viewModel.InputMapping.GetDraggableAnalogBinding(analogSource);
                var data = new WpfDataObject(AnalogBindingDragDataFormat, payload);
                string preview = $"{InputMappingViewModel.GetPaletteSourceName(analogSource)} · {_viewModel.InputMapping.GetAnalogDiagramTargetDisplay(analogSource)}";
                RunMappingDrag(sourceElement, data, preview);
            }
            else if (_mappingDragSource is D10InputSource source)
            {
                InputBindingDefinition payload = _viewModel.InputMapping.GetDraggableDigitalBinding(source);
                var data = new WpfDataObject(DigitalBindingDragDataFormat, payload);
                string preview = $"{InputMappingViewModel.GetPaletteSourceName(source)} · {_viewModel.InputMapping.GetDiagramTargetDisplay(source)}";
                RunMappingDrag(sourceElement, data, preview);
            }
        }
        finally
        {
            _mappingDragSource = null;
            _analogMappingDragSource = null;
            _mappingDragSourceElement = null;
            _mappingDragWasStarted = false;
            ClearDragHover();
        }
    }

    private void MappingAction_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _mappingDragStartPoint = e.GetPosition(this);
    }

    private void MappingAction_PreviewMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (!CanEditInputMapping ||
            e.LeftButton != MouseButtonState.Pressed || sender is not WpfButton button || button.Tag is not string targetId)
        {
            return;
        }

        WpfPoint current = e.GetPosition(this);
        if (Math.Abs(current.X - _mappingDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _mappingDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var data = new WpfDataObject(MappingDragDataFormat, targetId);
        string preview = button.DataContext is BindingTargetOption option
            ? option.Display
            : string.Equals(targetId, "native", StringComparison.Ordinal)
                ? B3L("Loc.B3.Main.Mapping.KeepNativeAxis", "保持当前原生模拟轴")
                : targetId;
        RunMappingDrag(button, data, preview);
        ClearDragHover();
    }

    private void RunMappingDrag(UIElement dragSource, WpfDataObject data, string previewText)
    {
        ShowMappingDragPreview(previewText);
        dragSource.GiveFeedback += MappingDragSource_GiveFeedback;
        try
        {
            WpfDragDrop.DoDragDrop(dragSource, data, WpfDragDropEffects.Copy);
        }
        finally
        {
            dragSource.GiveFeedback -= MappingDragSource_GiveFeedback;
            HideMappingDragPreview();
        }
    }

    private void ShowMappingDragPreview(string previewText)
    {
        MappingDragPreviewText.Text = string.IsNullOrWhiteSpace(previewText) ? B3L("Loc.B3.Main.Mapping.Mapping", "映射") : previewText.Trim();
        MappingDragPreviewPopup.IsOpen = true;
        UpdateMappingDragPreviewPosition();
    }

    private void HideMappingDragPreview()
    {
        MappingDragPreviewPopup.IsOpen = false;
        MappingDragPreviewText.Text = string.Empty;
    }

    private void MappingDragSource_GiveFeedback(object sender, System.Windows.GiveFeedbackEventArgs e)
    {
        UpdateMappingDragPreviewPosition();
    }

    private void UpdateMappingDragPreviewPosition()
    {
        if (!MappingDragPreviewPopup.IsOpen || !GetCursorPos(out NativePoint cursor))
        {
            return;
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        MappingDragPreviewPopup.HorizontalOffset = (cursor.X / dpi.DpiScaleX) + 16.0;
        MappingDragPreviewPopup.VerticalOffset = (cursor.Y / dpi.DpiScaleY) + 18.0;
    }

    private void MappingCanvas_MouseMove(object sender, WpfMouseEventArgs e)
    {
        FrameworkElement? hovered = FindMappingTargetElement(e.OriginalSource as DependencyObject);
        if (ReferenceEquals(_hoveredMappingTargetElement, hovered))
        {
            return;
        }

        _hoveredMappingTargetElement = hovered;
        UpdateMappingTargetVisuals();
    }

    private void MappingCanvas_MouseLeave(object sender, WpfMouseEventArgs e)
    {
        if (_hoveredMappingTargetElement is null)
        {
            return;
        }

        _hoveredMappingTargetElement = null;
        UpdateMappingTargetVisuals();
    }

    private void MappingTargetGroup_DragEnter(object sender, WpfDragEventArgs e)
    {
        if (sender is not FrameworkElement element ||
            !TryGetMappingSource(element, out D10InputSource source) ||
            (!e.Data.GetDataPresent(MappingDragDataFormat) && !e.Data.GetDataPresent(DigitalBindingDragDataFormat)))
        {
            e.Effects = WpfDragDropEffects.None;
            return;
        }

        _dragHoveredMappingTargetElement = element;
        _hoveredMappingTargetElement = element;
        UpdateMappingTargetVisuals();
        SetMappingInteractionHint(() => B3LF("Loc.B3.Main.Mapping.ReleaseAssignDigital", $"松开以分配到 {InputMappingViewModel.GetSourceName(source)}"));
        e.Effects = WpfDragDropEffects.Copy;
        e.Handled = true;
    }

    private void MappingTargetGroup_DragLeave(object sender, WpfDragEventArgs e)
    {
        if (sender is FrameworkElement element && ReferenceEquals(_dragHoveredMappingTargetElement, element))
        {
            _dragHoveredMappingTargetElement = null;
            UpdateMappingTargetVisuals();
        }
    }

    private void MappingTargetGroup_Drop(object sender, WpfDragEventArgs e)
    {
        if (sender is not FrameworkElement element ||
            !TryGetMappingSource(element, out D10InputSource source))
        {
            e.Effects = WpfDragDropEffects.None;
            return;
        }

        bool applied = false;
        if (e.Data.GetDataPresent(DigitalBindingDragDataFormat) &&
            e.Data.GetData(DigitalBindingDragDataFormat) is InputBindingDefinition bindingPayload)
        {
            applied = _viewModel.InputMapping.TryAssignDigitalBinding(source, bindingPayload);
        }
        else if (e.Data.GetDataPresent(MappingDragDataFormat) &&
                 e.Data.GetData(MappingDragDataFormat) is string targetId)
        {
            ApplyMappingAction(source, targetId);
            applied = true;
        }

        if (!applied)
        {
            e.Effects = WpfDragDropEffects.None;
            return;
        }

        _dragHoveredMappingTargetElement = null;
        _hoveredMappingTargetElement = element;
        ClearMappingSelection();
        SetMappingInteractionHint(() => B3L("Loc.B3.Main.Mapping.UpdatedSaving", "映射已更新；正在自动保存并应用"));
        e.Effects = WpfDragDropEffects.Copy;
        e.Handled = true;
    }

    private void AnalogMappingTargetGroup_DragEnter(object sender, WpfDragEventArgs e)
    {
        if (!_isAnalogMappingMode ||
            sender is not FrameworkElement element ||
            !TryGetAnalogMappingSource(element, out AnalogInputSource source))
        {
            e.Effects = WpfDragDropEffects.None;
            return;
        }

        bool allowed;
        if (e.Data.GetDataPresent(AnalogBindingDragDataFormat) &&
            e.Data.GetData(AnalogBindingDragDataFormat) is AnalogBindingDefinition bindingPayload)
        {
            allowed = _viewModel.InputMapping.CanAssignAnalogBinding(source, bindingPayload);
        }
        else if (e.Data.GetDataPresent(MappingDragDataFormat) &&
                 e.Data.GetData(MappingDragDataFormat) is string targetId)
        {
            allowed = _viewModel.InputMapping.CanAssignAnalogTarget(source, targetId);
        }
        else
        {
            e.Effects = WpfDragDropEffects.None;
            return;
        }

        _dragHoveredMappingTargetElement = element;
        _hoveredMappingTargetElement = element;
        UpdateMappingTargetVisuals();

        SetMappingInteractionHint(() => allowed
            ? B3LF("Loc.B3.Main.Mapping.ReleaseAssignAnalog", $"松开以分配到 {InputMappingViewModel.GetAnalogSourceName(source)}")
            : B3L("Loc.B3.Main.Mapping.AnalogUnsupported", "当前模拟轴不支持此映射"));
        if (!allowed)
        {
            ShowMappingCompatibilityBanner(B3L("Loc.B3.Main.Mapping.AnalogUnsupported", "当前模拟轴不支持此映射"));
        }
        e.Effects = allowed ? WpfDragDropEffects.Copy : WpfDragDropEffects.None;
        e.Handled = true;
    }

    private void AnalogMappingTargetGroup_DragLeave(object sender, WpfDragEventArgs e)
    {
        MappingTargetGroup_DragLeave(sender, e);
    }

    private void AnalogMappingTargetGroup_Drop(object sender, WpfDragEventArgs e)
    {
        if (!CanEditInputMapping ||
            !_isAnalogMappingMode ||
            sender is not FrameworkElement element ||
            !TryGetAnalogMappingSource(element, out AnalogInputSource source))
        {
            e.Effects = WpfDragDropEffects.None;
            return;
        }

        _dragHoveredMappingTargetElement = null;
        _hoveredMappingTargetElement = element;

        bool applied;
        if (e.Data.GetDataPresent(AnalogBindingDragDataFormat) &&
            e.Data.GetData(AnalogBindingDragDataFormat) is AnalogBindingDefinition bindingPayload)
        {
            applied = _viewModel.InputMapping.TryCopyAnalogBinding(source, bindingPayload);
        }
        else if (e.Data.GetDataPresent(MappingDragDataFormat) &&
                 e.Data.GetData(MappingDragDataFormat) is string targetId)
        {
            applied = _viewModel.InputMapping.TryAssignAnalogTarget(source, targetId);
        }
        else
        {
            e.Effects = WpfDragDropEffects.None;
            return;
        }

        if (!applied)
        {
            ShowMappingCompatibilityBanner(B3L("Loc.B3.Main.Mapping.AnalogUnsupported", "当前模拟轴不支持此映射"));
            SetMappingInteractionHint(() => B3L("Loc.B3.Main.Mapping.AnalogUnsupported", "当前模拟轴不支持此映射"));
            UpdateMappingTargetVisuals();
            e.Effects = WpfDragDropEffects.None;
            e.Handled = true;
            return;
        }

        ClearMappingSelection();
        SetMappingInteractionHint(() => B3L("Loc.B3.Main.Mapping.UpdatedSaving", "映射已更新；正在自动保存并应用"));
        e.Effects = WpfDragDropEffects.Copy;
        e.Handled = true;
    }

    private void ApplyAnalogMappingAction(AnalogInputSource source, string targetId)
    {
        if (!CanEditInputMapping)
        {
            return;
        }

        if (!_viewModel.InputMapping.TryAssignAnalogTarget(source, targetId))
        {
            ShowMappingCompatibilityBanner(B3L("Loc.B3.Main.Mapping.AnalogUnsupported", "当前模拟轴不支持此映射"));
            SetMappingInteractionHint(() => B3L("Loc.B3.Main.Mapping.AnalogUnsupported", "当前模拟轴不支持此映射"));
            return;
        }

        string sourceName = InputMappingViewModel.GetAnalogSourceName(source);
        string targetName = _viewModel.InputMapping.GetAnalogTargetDisplay(source);
        MappingSelectedTargetText.Text = $"{sourceName} → {targetName}";
        SetMappingInteractionHint(() => B3L("Loc.B3.Main.Mapping.UpdatedSavingShort", "已更新；正在自动保存并应用"));
    }

    private async void ShowMappingCompatibilityBanner(string message)
    {
        _mappingCompatibilityBannerCts?.Cancel();
        _mappingCompatibilityBannerCts?.Dispose();
        _mappingCompatibilityBannerCts = new CancellationTokenSource();
        CancellationToken token = _mappingCompatibilityBannerCts.Token;

        var banner = IsMacroDraftSessionActive ? MacroCompatibilityBanner : MappingCompatibilityBanner;
        var text = IsMacroDraftSessionActive ? MacroCompatibilityBannerText : MappingCompatibilityBannerText;
        MappingCompatibilityBanner.Visibility = Visibility.Collapsed;
        MacroCompatibilityBanner.Visibility = Visibility.Collapsed;
        text.Text = message;
        banner.Visibility = Visibility.Visible;

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            if (!token.IsCancellationRequested)
            {
                banner.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer mapping feedback event or manually dismissed.
        }
    }

    private void HideMappingCompatibilityBanner()
    {
        _mappingCompatibilityBannerCts?.Cancel();
        _mappingCompatibilityBannerCts?.Dispose();
        _mappingCompatibilityBannerCts = null;
        if (MappingCompatibilityBanner is not null)
        {
            MappingCompatibilityBanner.Visibility = Visibility.Collapsed;
        }
        if (MacroCompatibilityBanner is not null)
        {
            MacroCompatibilityBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void DismissMappingCompatibilityBanner_Click(object sender, RoutedEventArgs e)
    {
        HideMappingCompatibilityBanner();
        e.Handled = true;
    }

    private void ApplyMappingAction(D10InputSource source, string targetId)
    {
        if (!CanEditInputMapping)
        {
            return;
        }

        if (!_viewModel.InputMapping.TryAssignTarget(source, targetId))
        {
            SetMappingInteractionHint(() => B3L("Loc.B3.Main.Mapping.ActionUnavailable", "该动作当前不可分配"));
            return;
        }

        string sourceName = InputMappingViewModel.GetSourceName(source);
        string targetName = _viewModel.InputMapping.GetTargetDisplay(source);
        MappingSelectedTargetText.Text = $"{sourceName} → {targetName}";
        SetMappingInteractionHint(() => B3L("Loc.B3.Main.Mapping.UpdatedSavingShort", "已更新；正在自动保存并应用"));
    }

    private void SelectMappingSource(D10InputSource source, FrameworkElement element, bool showQuickActions = true)
    {
        _selectedMappingSource = source;
        _selectedMappingTargetElement = element;
        _hoveredMappingTargetElement = element;
        UpdateMappingTargetVisuals();

        string sourceName = InputMappingViewModel.GetSourceName(source);
        MappingSelectedTargetText.Text = $"{sourceName} → {_viewModel.InputMapping.GetTargetDisplay(source)}";
        SetMappingInteractionHint(() => B3L("Loc.B3.Main.Mapping.ContinueOrCancel", "点击左侧动作继续分配；点击空白处取消选择"));

        if (showQuickActions)
        {
            MappingQuickActionsTitle.Text = sourceName;
            MappingQuickActionsPopup.PlacementTarget = element;
            MappingQuickActionsPopup.IsOpen = false;
            MappingQuickActionsPopup.IsOpen = true;
        }
    }

    private void SelectAnalogMappingSource(AnalogInputSource source, FrameworkElement element, bool showQuickActions = false)
    {
        CommitFocusedAnalogPercentInput();
        MappingQuickActionsPopup.IsOpen = false;
        CloseAnalogAxisParameterEditors();
        _selectedMappingSource = null;
        _selectedAnalogMappingSource = source;
        _viewModel.InputMapping.SelectAnalogBinding(source);
        _selectedMappingTargetElement = element;
        _hoveredMappingTargetElement = element;
        UpdateMappingTargetVisuals();

        string sourceName = InputMappingViewModel.GetAnalogSourceName(source);
        MappingSelectedTargetText.Text = $"{sourceName} → {_viewModel.InputMapping.GetAnalogTargetDisplay(source)}";
        SetMappingInteractionHint(() => source is AnalogInputSource.LeftStick or AnalogInputSource.RightStick
            ? B3L("Loc.B3.Main.Mapping.StickCompatibility", "摇杆支持手柄模拟轴 / 鼠标模拟轴 / 四方向映射；不支持单个离散按键目标")
            : B3L("Loc.B3.Main.Mapping.TriggerCompatibility", "LT/RT 支持线性扳机 / 手柄按键 / 鼠标按键 / 键盘按键 / 宏；鼠标模拟轴会被拒绝"));

        if (showQuickActions)
        {
            MappingQuickActionsTitle.Text = sourceName;
            MappingQuickActionsPopup.PlacementTarget = element;
            MappingQuickActionsPopup.IsOpen = false;
            MappingQuickActionsPopup.IsOpen = true;
        }
    }

    private void MappingQuickAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton button || button.Tag is not string targetId)
        {
            return;
        }

        if (_isAnalogMappingMode && _selectedAnalogMappingSource is AnalogInputSource analogSource)
        {
            string analogTargetId = targetId == "pass" ? "native" : targetId;
            ApplyAnalogMappingAction(analogSource, analogTargetId);
            MappingQuickActionsPopup.IsOpen = false;
            return;
        }

        if (_selectedMappingSource is not D10InputSource source)
        {
            return;
        }

        ApplyMappingAction(source, targetId);
        MappingQuickActionsPopup.IsOpen = false;
    }

    private void MappingCanvasBackground_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // A click that originated inside a physical mapping target is handled by
        // MappingTarget_MouseLeftButtonDown. Only a true canvas-background click
        // reaches here and clears the selected / dimmed visual state.
        MappingQuickActionsPopup.IsOpen = false;
        DigitalWheelSettingsPopup.IsOpen = false;
        CloseAnalogAxisParameterEditors();
        ClearMappingSelection();
        SetMappingInteractionHint(() => GetMappingInteractionHint(RearViewToggle.IsChecked == true));
    }

    private void ClearMappingSelection()
    {
        if (CanEditInputMapping)
        {
            CommitFocusedAnalogPercentInput();
        }
        MappingQuickActionsPopup.IsOpen = false;
        DigitalWheelSettingsPopup.IsOpen = false;
        CloseAnalogAxisParameterEditors();
        _analogRightClickSource = null;
        _analogRightClickElement = null;
        _digitalWheelRightClickSource = null;
        _digitalWheelRightClickElement = null;
        _selectedMappingSource = null;
        _selectedAnalogMappingSource = null;
        _viewModel.InputMapping.ClearSelectedAnalogBinding();
        _selectedMappingTargetElement = null;
        _hoveredMappingTargetElement = null;
        MappingSelectedTargetText.Text = _isAnalogMappingMode ? B3L("Loc.B3.Main.Mapping.UnselectedAnalog", "未选择模拟轴") : B3L("Loc.B3.Main.Mapping.UnselectedDigital", "未选择物理按键");
        UpdateMappingTargetVisuals();
    }

    private void ClearDragHover()
    {
        _dragHoveredMappingTargetElement = null;
        UpdateMappingTargetVisuals();
    }

    private void UpdateMappingTargetVisuals()
    {
        foreach (FrameworkElement element in GetMappingTargetElements())
        {
            MappingTargetVisualState state;
            if (ReferenceEquals(element, _dragHoveredMappingTargetElement))
            {
                state = MappingTargetVisualState.DropCandidate;
            }
            else if (ReferenceEquals(element, _selectedMappingTargetElement))
            {
                state = MappingTargetVisualState.Selected;
            }
            else if (ReferenceEquals(element, _hoveredMappingTargetElement))
            {
                state = MappingTargetVisualState.Hover;
            }
            else if (_selectedMappingTargetElement is not null)
            {
                state = MappingTargetVisualState.Dimmed;
            }
            else
            {
                state = MappingTargetVisualState.Normal;
            }

            ApplyMappingTargetVisualState(element, state);
        }
    }

    private void ApplyMappingTargetVisualState(FrameworkElement element, MappingTargetVisualState state)
    {
        WpfBrush text;
        WpfBrush line;
        WpfBrush fill;

        switch (state)
        {
            case MappingTargetVisualState.DropCandidate:
                text = ThemePalette.Brush("AccentTextBrush");
                line = ThemePalette.Brush("PrimaryBrush");
                fill = ThemePalette.Brush("MappingDropFillBrush");
                break;
            case MappingTargetVisualState.Selected:
                text = ThemePalette.Brush("AccentTextBrush");
                line = (WpfBrush)FindResource("PrimaryBrush");
                fill = ThemePalette.Brush("MappingSelectedFillBrush");
                break;
            case MappingTargetVisualState.Hover:
                text = ThemePalette.Brush("TextBrush");
                line = ThemePalette.Brush("PrimaryBrush");
                fill = ThemePalette.Brush("MappingHoverFillBrush");
                break;
            case MappingTargetVisualState.Dimmed:
                text = ThemePalette.Brush("MutedBrush");
                line = ThemePalette.Brush("LineBrush");
                fill = System.Windows.Media.Brushes.Transparent;
                break;
            default:
                text = ThemePalette.Brush("TextBrush");
                line = ThemePalette.Brush("IconOutlineBrush");
                fill = System.Windows.Media.Brushes.Transparent;
                break;
        }

        SetMappingTargetGroupVisual(element, text, line, fill);
    }

    private IEnumerable<FrameworkElement> GetMappingTargetElements()
    {
        DependencyObject firstRoot = _isAnalogMappingMode ? AnalogFrontMappingView : FrontMappingView;
        DependencyObject secondRoot = _isAnalogMappingMode ? AnalogRearMappingView : RearMappingView;

        foreach (DependencyObject child in EnumerateVisualTree(firstRoot))
        {
            if (child is FrameworkElement element && IsActiveMappingTargetElement(element))
            {
                yield return element;
            }
        }

        foreach (DependencyObject child in EnumerateVisualTree(secondRoot))
        {
            if (child is FrameworkElement element && IsActiveMappingTargetElement(element))
            {
                yield return element;
            }
        }
    }

    private FrameworkElement? FindMappingTargetElement(DependencyObject? origin)
    {
        DependencyObject? current = origin;
        while (current is not null)
        {
            if (current is FrameworkElement element && IsActiveMappingTargetElement(element))
            {
                return element;
            }

            if (current is FrameworkElement framework && framework.Parent is DependencyObject logicalParent)
            {
                current = logicalParent;
                continue;
            }

            try
            {
                current = VisualTreeHelper.GetParent(current);
            }
            catch (InvalidOperationException)
            {
                current = LogicalTreeHelper.GetParent(current);
            }
        }

        return null;
    }

    private bool IsActiveMappingTargetElement(FrameworkElement element) =>
        _isAnalogMappingMode
            ? TryGetAnalogMappingSource(element, out _)
            : TryGetMappingSource(element, out _);

    private static bool TryGetAnalogMappingSource(FrameworkElement element, out AnalogInputSource source)
    {
        const string prefix = "Analog:";
        string tag = element.Tag?.ToString() ?? string.Empty;
        if (!tag.StartsWith(prefix, StringComparison.Ordinal))
        {
            source = default;
            return false;
        }

        return Enum.TryParse(tag[prefix.Length..], out source);
    }

    private static void SetMappingTargetGroupVisual(
        DependencyObject root,
        WpfBrush textBrush,
        WpfBrush lineBrush,
        WpfBrush hotspotFill)
    {
        foreach (DependencyObject child in EnumerateVisualTree(root))
        {
            switch (child)
            {
                case TextBlock text:
                    text.Foreground = textBrush;
                    break;
                case Shape shape when string.Equals(shape.Tag?.ToString(), "MappingHotspot", StringComparison.Ordinal):
                    shape.Stroke = lineBrush;
                    shape.Fill = hotspotFill;
                    break;
                case Shape shape when shape.Opacity > 0.05:
                    shape.Stroke = lineBrush;
                    break;
            }
        }
    }

    private static IEnumerable<DependencyObject> EnumerateVisualTree(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (DependencyObject descendant in EnumerateVisualTree(child))
            {
                yield return descendant;
            }
        }
    }

    private static bool TryGetMappingSource(FrameworkElement element, out D10InputSource source) =>
        Enum.TryParse(element.Tag?.ToString(), out source);

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        _windowSource = HwndSource.FromHwnd(handle);
        _windowSource?.AddHook(WindowMessageHook);
        ComponentDispatcher.ThreadFilterMessage += AngleInputThreadFilter;
        _hotKeyRegistered = RegisterHotKey(
            handle,
            BlackBoxHotKeyId,
            ModControl | ModAlt | ModNoRepeat,
            VirtualKeyF8);
        _viewModel.ReportBlackBoxHotKeyRegistration(
            _hotKeyRegistered,
            _hotKeyRegistered ? 0 : Marshal.GetLastWin32Error());
    }

    private IntPtr WindowMessageHook(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message == WmHotKey && wParam.ToInt32() == BlackBoxHotKeyId)
        {
            _viewModel.MarkBlackBoxFromHotKey();
            handled = true;
        }
        else if (message == WmDeviceChange)
        {
            int eventCode = wParam.ToInt32();
            if (eventCode is DbtDeviceNodesChanged or DbtDeviceArrival or DbtDeviceRemoveComplete)
            {
                ScheduleAutoDeviceRefresh(TimeSpan.FromMilliseconds(650));
            }
        }
        else if (message == WmPowerBroadcast)
        {
            int eventCode = wParam.ToInt32();
            if (eventCode == PbtApmSuspend)
            {
                // The GUI-local Macro hook is independent from Service. Release keyboard ownership
                // synchronously before any bounded/asynchronous power teardown can be delayed.
                FailOpenMacroRecordingInputForLifecycle();

                // A new OS suspend outranks an in-flight resume probe. Cancel it before
                // queueing suspend so retry delays cannot keep the power gate occupied.
                Interlocked.Increment(ref _powerSuspendEpoch);
                CancelPowerResumeAttempt();
                _ = HandlePowerLifecycleAsync(suspending: true);
            }
            else if (eventCode is PbtApmResumeAutomatic or PbtApmResumeSuspend)
            {
                _ = HandlePowerLifecycleAsync(suspending: false);
            }
        }

        return IntPtr.Zero;
    }

    private void CancelPowerResumeAttempt()
    {
        CancellationTokenSource? cancellation = Interlocked.Exchange(ref _powerResumeCancellation, null);
        if (cancellation is null)
        {
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private bool IsPowerLifecycleInterrupted(long suspendEpoch) =>
        suspendEpoch != Volatile.Read(ref _powerSuspendEpoch) || _powerRuntimeSuspended;

    private async Task HandlePowerLifecycleAsync(bool suspending)
    {
        await _powerLifecycleGate.WaitAsync();
        bool resumeRuntimeReady = false;
        CancellationTokenSource? resumeCancellation = null;
        try
        {
            if (!suspending)
            {
                resumeCancellation = CancellationTokenSource.CreateLinkedTokenSource(_applicationLifetime.Token);
                CancellationTokenSource? prior = Interlocked.Exchange(ref _powerResumeCancellation, resumeCancellation);
                if (prior is not null && !ReferenceEquals(prior, resumeCancellation))
                {
                    try
                    {
                        prior.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }

            if (_exitShutdownCommitted ||
                _applicationLifetime.IsCancellationRequested)
            {
                return;
            }

            if (suspending)
            {
                if (_powerRuntimeSuspended)
                {
                    return;
                }

                // PBT_APMSUSPEND is an OS-owned, time-bounded lifecycle notification. Do not wait
                // behind a Profile/Motion GUI transaction (which may be sitting in a modal dialog).
                // Mark Runtime suspended first so no new ordinary transaction is admitted, preserve
                // all durable->Runtime obligations, then use FIX09's existing bounded shutdown path.
                _powerRuntimeSuspended = true;
                UpdateLivePreviewSubscription();
                _powerResumeReconcilePending = false;
                CancelEngineeringServiceCacheSynchronization();
                _powerResumeRetryTimer.Stop();
                if (_deviceRefreshDebounce is not null)
                {
                    _deferredDeviceRefreshPending = true;
                }
                _deviceRefreshDebounce?.Cancel();
                _deviceRefreshDebounce?.Dispose();
                _deviceRefreshDebounce = null;
                StopEngineeringAutoSwitchObserver();
                _engineeringProfileReconcilePending = true;
                await _viewModel.SuspendRuntimeAsync(_applicationLifetime.Token);
                return;
            }

            if (!_powerRuntimeSuspended && !_powerResumeReconcilePending)
            {
                return;
            }

            if (_powerRuntimeSuspended)
            {
                // Runtime recovery is independent from Profile reconciliation. Always call Resume
                // at least once because it also clears MainViewModel's lifecycle-suspended flag.
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    await _viewModel.ResumeRuntimeAsync(resumeCancellation!.Token);
                    if (_viewModel.IsServiceConnected)
                    {
                        break;
                    }

                    await Task.Delay(500 * (attempt + 1), resumeCancellation!.Token);
                }

                if (!_viewModel.IsServiceConnected)
                {
                    _powerResumeRetryTimer.Start();
                    return;
                }

                _powerRuntimeSuspended = false;
                UpdateLivePreviewSubscription();
                _powerResumeReconcilePending = true;
                _engineeringProfileReconcilePending = true;
                resumeRuntimeReady = true;
            }
            else
            {
                resumeRuntimeReady = _viewModel.IsServiceConnected;
            }
        }
        catch (OperationCanceledException) when (
            _applicationLifetime.IsCancellationRequested ||
            (!suspending && resumeCancellation?.IsCancellationRequested == true))
        {
            return;
        }
        finally
        {
            if (resumeCancellation is not null)
            {
                Interlocked.CompareExchange(ref _powerResumeCancellation, null, resumeCancellation);
                resumeCancellation.Dispose();
            }
            _powerLifecycleGate.Release();
        }

        if (suspending || !resumeRuntimeReady || _applicationLifetime.IsCancellationRequested)
        {
            return;
        }

        // Device changes and Profile reconciliation may have been deferred while Runtime was down.
        // They are replayable obligations, not reasons to keep the whole GUI logically suspended.
        ReplayDeferredGlobalGuiObligations();

        if (!_initializationCompleted)
        {
            _powerResumeReconcilePending = false;
            _powerResumeRetryTimer.Stop();
            return;
        }

        if (!_engineeringProfileReconcilePending)
        {
            _powerResumeReconcilePending = false;
            _powerResumeRetryTimer.Stop();
            StartEngineeringAutoSwitchObserver();
            return;
        }

        if (IsGlobalGuiTransitionActive || !_viewModel.CanCommitEngineeringProfile)
        {
            ScheduleEngineeringProfileReconcileRetry();
            _powerResumeRetryTimer.Start();
            return;
        }

        bool reconciled = await ActivateEngineeringProfileAsync(
            _engineeringActiveProfileId,
            EngineeringProfileActivationMode.Reconcile,
            showFailureBanner: false,
            allowPowerLifecycleReconcile: true);
        _engineeringProfileReconcilePending = !reconciled;
        if (!reconciled)
        {
            ScheduleEngineeringProfileReconcileRetry();
            _powerResumeRetryTimer.Start();
            return;
        }

        _engineeringProfileReconcileRetryTimer.Stop();
        _engineeringProfileNextReconcileAttemptAt = DateTimeOffset.MinValue;
        _powerResumeReconcilePending = false;
        _powerResumeRetryTimer.Stop();
        StartEngineeringAutoSwitchObserver();
    }

    private async void PowerResumeRetryTimer_Tick(object? sender, EventArgs e)
    {
        _powerResumeRetryTimer.Stop();
        if ((_powerRuntimeSuspended || _powerResumeReconcilePending) &&
            !_exitInProgress &&
            !_applicationLifetime.IsCancellationRequested)
        {
            await HandlePowerLifecycleAsync(suspending: false);
        }
    }

    private async void ToggleMotionInput_Click(object sender, RoutedEventArgs e)
    {
        if (await ToggleMotionInputCoreAsync(prepareGrip: true))
            await _viewModel.PlayShortcutFeedbackBestEffortAsync(D10ShortcutFeedbackPattern.MotionToggle);
    }

    private bool PrepareGrip(long powerSuspendEpoch)
    {
        bool ready = false;
        var progress = new CalibrationProgressDialog { Owner = this };
        progress.SetCaption(B4L("Loc.R4.Grip.PrepareTitle", "准备持握"));
        progress.Loaded += async (_, _) =>
        {
            try
            {
                long started = Stopwatch.GetTimestamp();
                int displayed = 0;
                using var frames = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / 60));
                do
                {
                    if (IsPowerLifecycleInterrupted(powerSuspendEpoch)) return;
                    double elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
                    if (elapsed >= 3.0) break;
                    int remaining = (int)Math.Ceiling(3.0 - elapsed);
                    if (remaining != displayed)
                    {
                        displayed = remaining;
                        progress.UpdateStage(B4L("Loc.R4.Grip.PrepareTitle", "准备持握"),
                            B4L("Loc.R4.Grip.PrepareBody", "请自然握住手柄，倒计时结束后确定操控中心。"), $"{remaining}");
                    }
                    progress.UpdateProgress(elapsed / 3.0);
                }
                while (await frames.WaitForNextTickAsync());
                ready = true;
            }
            finally { progress.Complete(ready); }
        };
        progress.ShowDialog();
        return ready;
    }

    private async Task<bool> RecenterMotionCoreAsync(bool prepareGrip)
    {
        if (IsMacroDraftSessionActive || _engineeringProfileSwitchInProgress || _powerRuntimeSuspended ||
            _powerResumeReconcilePending || _exitInProgress || _calibrationFlowActive ||
            !_viewModel.CanRecenterMotion || !TryBeginGlobalGuiTransition(GlobalGuiTransitionOwner.MotionTransition))
            return false;
        long epoch = Volatile.Read(ref _powerSuspendEpoch);
        try
        {
            if (prepareGrip && !PrepareGrip(epoch)) return false;
            if (IsPowerLifecycleInterrupted(epoch)) return false;
            bool success = await _viewModel.RecenterMotionAsync();
            return success && !IsPowerLifecycleInterrupted(epoch);
        }
        finally { EndGlobalGuiTransition(GlobalGuiTransitionOwner.MotionTransition); }
    }

    private async void RecenterMotion_Click(object sender, RoutedEventArgs e)
    {
        if (await RecenterMotionCoreAsync(prepareGrip: true))
            await _viewModel.PlayShortcutFeedbackBestEffortAsync(D10ShortcutFeedbackPattern.Short);
    }

    private async Task<bool> ToggleMotionInputCoreAsync(bool prepareGrip = false)
    {
        if (IsMacroDraftSessionActive)
        {
            return false;
        }

        if (_engineeringProfileSwitchInProgress ||
            _powerRuntimeSuspended ||
            _powerResumeReconcilePending ||
            IsGlobalGuiTransitionActive ||
            _exitInProgress ||
            _calibrationFlowActive ||
            !_viewModel.CanToggleMotionInputUi ||
            !TryBeginGlobalGuiTransition(GlobalGuiTransitionOwner.MotionTransition))
        {
            return false;
        }

        long powerSuspendEpoch = Volatile.Read(ref _powerSuspendEpoch);
        try
        {
            if (IsPowerLifecycleInterrupted(powerSuspendEpoch))
            {
                _engineeringProfileReconcilePending = true;
                return false;
            }

            if (_viewModel.MotionInputEnabled)
            {
                bool disabled = await _viewModel.SetMotionInputEnabledAsync(false);
                if (IsPowerLifecycleInterrupted(powerSuspendEpoch))
                {
                    _engineeringProfileReconcilePending = true;
                    return false;
                }
                return disabled;
            }

            if (!_viewModel.HasAngleOutput && (_viewModel.GyroStickMode ? !_viewModel.GyroStickHorizontalEnabled && !_viewModel.GyroStickVerticalEnabled : _viewModel.MouseMotionMode ? !_viewModel.MouseHorizontalEnabled && !_viewModel.MouseVerticalEnabled : !_viewModel.TiltHorizontalEnabled && !_viewModel.TiltVerticalEnabled))
            {
                NotificationDialog.ShowWarning(this,
                    B4L("Loc.R8.Tilt.NoAxisTitle", "未选择控制方向"),
                    _viewModel.GyroStickMode ? B4L("Loc.R5.GyroStick.NoAxis", "请先启用至少一个角速度输出轴。") : _viewModel.MouseMotionMode ? B4L("Loc.R3.Mouse.NoAxis", "请先启用至少一个鼠标输出轴。") : B4L("Loc.R8.Tilt.NoAxis", "请先启用至少一个倾斜方向，再启用六轴。"));
                return false;
            }

            // P-A3: wired and 2.4G expose the same user-side prerequisite. Legacy wired
            // MotionProfile scale remains internal compatibility only and cannot bypass the
            // formal guided hardware-calibration authority.
            if (!_viewModel.HardwareCalibrationProductEligible)
            {
                string connectionLabel = _viewModel.IsWirelessConnection ? "2.4G" : B4L("Loc.B4.Connection.Wired", "有线");
                NotificationDialog.ShowWarning(
                    this,
                    B4LF("Loc.B4.Main.Motion.HardwareRequiredTitle", $"请先完成 {connectionLabel} 手柄硬件校准"),
                    B4LF("Loc.B4.Main.Motion.HardwareRequiredBody", $"请先点击“{_viewModel.HardwareCalibrationActionText}”完成当前设备的硬件校准。校准成功后完整退出并重新打开程序，才能启用或重新标定体感转向。"));
                return false;
            }

            bool needsFirstCalibration = !_viewModel.HasSavedMotionCalibration;
            if (!needsFirstCalibration)
            {
            CommitEngineeringProfileUiInputBarrier();
            if (!FlushPendingEngineeringProfileDraftChanges())
            {
                NotificationDialog.ShowWarning(this, B4L("Loc.B4.Main.Motion.WorkspaceUnsavedTitle", "工作区尚未保存"), B4L("Loc.B4.Main.Motion.WorkspaceUnsavedEnable", "当前配置工作区无法可靠落盘，已取消六轴启用，避免后台状态领先于用户配置。"));
                return false;
            }
            if (prepareGrip && _viewModel.NeedsGripCenter && !PrepareGrip(powerSuspendEpoch)) return false;
            bool storedCalibrationFlowMotionInputWasEnabled = _viewModel.MotionInputEnabled;
            _calibrationFlowActive = true;
            bool success = false;
            bool powerInterrupted = false;
            try
            {
                bool enabled = await _viewModel.SetMotionInputEnabledAsync(true);
                powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                if (enabled && !powerInterrupted)
                {
                    bool ready = await _viewModel.WaitForMotionInputReadyAsync(TimeSpan.FromSeconds(6));
                    powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                    if (ready && !powerInterrupted)
                    {
                        bool started = await _viewModel.StartMotionUsingStoredCalibrationAsync();
                        powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                        if (started && !powerInterrupted)
                        {
                            success = await _viewModel.WaitForCalibrationCompletionAsync(TimeSpan.FromSeconds(3), expectRunning: true);
                            powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                            success &= !powerInterrupted;
                        }
                    }
                }
            }
            finally
            {
                if (powerInterrupted)
                {
                    _engineeringProfileReconcilePending = true;
                }
                else if (!success)
                {
                    string? failure = _viewModel.LastError;
                    await _viewModel.RollbackMotionInputAfterFailedEnableAsync(
                        storedCalibrationFlowMotionInputWasEnabled,
                        failure);
                }
                _calibrationFlowActive = false;
                FlushPendingEngineeringProfileDraftChanges();
            }

            if (!success && !powerInterrupted)
            {
                NotificationDialog.ShowWarning(
                    this,
                    B4L("Loc.B4.Main.Motion.EnableIncompleteTitle", "六轴启用未完成"),
                    string.IsNullOrWhiteSpace(_viewModel.LastError)
                        ? B4L("Loc.B4.Main.Motion.SavedCalibrationLoadFailed", "已保存校准未能正常载入，请使用“静止校准”修复后重试。")
                        : _viewModel.LastError);
            }
            return success;
        }

        // Only the first enable for the current wired/wireless branch needs the
        // stationary 3-second calibration prompt. Later enables use persisted data.
        CommitEngineeringProfileUiInputBarrier();
        if (!FlushPendingEngineeringProfileDraftChanges())
        {
            NotificationDialog.ShowWarning(this, B4L("Loc.B4.Main.Motion.WorkspaceUnsavedTitle", "工作区尚未保存"), B4L("Loc.B4.Main.Motion.FirstCalibrationWorkspaceUnsaved", "当前配置工作区无法可靠落盘，已取消首次校准，避免校准/后台状态领先于用户配置。"));
            return false;
        }
        _calibrationFlowActive = true;
        var prompt = new CalibrationPromptDialog { Owner = this };
        if (prompt.ShowDialog() != true)
        {
            _calibrationFlowActive = false;
            FlushPendingEngineeringProfileDraftChanges();
            return false;
        }
        if (IsPowerLifecycleInterrupted(powerSuspendEpoch))
        {
            _calibrationFlowActive = false;
            _engineeringProfileReconcilePending = true;
            return false;
        }

        bool motionInputWasEnabled = false;
        bool flowSucceeded = false;
        var returnPage = _viewModel.SelectedPage;
        var progress = new CalibrationProgressDialog { Owner = this };
        progress.Loaded += async (_, _) =>
        {
            bool success = false;
            bool powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
            try
            {
                progress.UpdateStage(
                    B4L("Loc.B4.Main.Motion.StartingTitle", "正在启动六轴"),
                    B4L("Loc.B4.Main.Motion.StartingBody", "当前连接方式还没有保存校准。请将手柄水平静止放置，程序收到真实六轴样本后会自动完成首次校准并保存。"),
                    B4L("Loc.B4.Main.Motion.StartingStage", "启动中"));
                progress.UpdateProgress(0.0);

                if (powerInterrupted)
                {
                    return;
                }

                bool enabled = await _viewModel.SetMotionInputEnabledAsync(true);
                powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                if (enabled && !powerInterrupted)
                {
                    var readyProgress = new Progress<double>(value =>
                        progress.UpdateProgress(value * 0.10));
                    bool ready = await _viewModel.WaitForMotionInputReadyAsync(
                        TimeSpan.FromSeconds(6),
                        readyProgress);
                    powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                    if (ready && !powerInterrupted)
                    {
                        progress.UpdateStage(
                            B4L("Loc.B4.Main.Motion.FirstGyroTitle", "正在首次校准陀螺仪"),
                            B4L("Loc.B4.Main.Motion.FirstGyroBody", "请不要触碰手柄、摇杆或按钮。校准成功后保存当前连接校准数据，六轴保持关闭。"),
                            B4L("Loc.B4.Main.Motion.CalibratingStage", "校准中"));
                        bool started = await _viewModel.StartMotionForCalibrationAsync();
                        powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                        if (started && !powerInterrupted)
                        {
                            var calibrationProgress = new Progress<double>(value =>
                                progress.UpdateProgress(0.10 + (value * 0.90)));
                            success = await _viewModel.WaitForCalibrationCompletionAsync(
                                TimeSpan.FromSeconds(15),
                                calibrationProgress);
                            powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                            success &= !powerInterrupted;
                        }
                    }
                }
            }
            finally
            {
                if (powerInterrupted)
                {
                    _engineeringProfileReconcilePending = true;
                }
                else if (!success)
                {
                    string? failure = _viewModel.LastError;
                    await _viewModel.RollbackMotionInputAfterFailedEnableAsync(
                        motionInputWasEnabled,
                        failure);
                }
                flowSucceeded = success && !powerInterrupted;
                _viewModel.NavigateToPage(returnPage);
                progress.Complete(success);
                _calibrationFlowActive = false;
                FlushPendingEngineeringProfileDraftChanges();
            }

            if (!success && !powerInterrupted)
            {
                NotificationDialog.ShowWarning(
                    this,
                    B4L("Loc.B4.Main.Motion.EnableIncompleteTitle", "六轴启用未完成"),
                    string.IsNullOrWhiteSpace(_viewModel.LastError)
                        ? B4L("Loc.B4.Main.Motion.EnableDataFailed", "六轴数据链或静止校准未能完成，请重试。")
                        : _viewModel.LastError);
            }
        };
            progress.ShowDialog();
            if (flowSucceeded)
                NotificationDialog.ShowSuccess(this, B4L("Loc.R4.Grip.CalibratedTitle", "静止校准完成"),
                    B4L("Loc.R4.Grip.CalibratedBody", "请自然握住手柄，短按 M＋↑ 或点击启用六轴。"));
            return false; // Calibration is not a successful motion toggle.
        }
        finally
        {
            EndGlobalGuiTransition(GlobalGuiTransitionOwner.MotionTransition);
        }
    }

    private async void ViewModel_ShortcutGestureReceived(
        D10ShortcutGestureModeSnapshot mode,
        D10ShortcutDirectionSnapshot direction)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(() =>
                ViewModel_ShortcutGestureReceived(mode, direction)));
            return;
        }

        if (mode == D10ShortcutGestureModeSnapshot.Short &&
            direction == D10ShortcutDirectionSnapshot.Up)
        {
            bool toggled = await ToggleMotionInputCoreAsync();
            if (toggled)
            {
                await _viewModel.PlayShortcutFeedbackBestEffortAsync(D10ShortcutFeedbackPattern.MotionToggle);
            }
            return;
        }

        bool switched = await HandleEngineeringShortcutGestureAsync(mode, direction);
        if (switched)
        {
            await _viewModel.PlayShortcutFeedbackBestEffortAsync(
                mode == D10ShortcutGestureModeSnapshot.Long
                    ? D10ShortcutFeedbackPattern.Long
                    : D10ShortcutFeedbackPattern.Short);
        }
    }

    private async void InstallWirelessHardwareCalibration_Click(object sender, RoutedEventArgs e)
    {
        if (IsMacroDraftSessionActive)
            return;

        if (!_viewModel.IsP0URuntimeDevicePresent || string.IsNullOrWhiteSpace(_viewModel.OpenedDeviceInstanceId))
        {
            NotificationDialog.ShowWarning(
                this,
                B4L("Loc.B4.Main.Motion.NoCalibratableTitle", "当前没有可校准的 D10"),
                B4L("Loc.B4.Main.Motion.NoCalibratableBody", "当前没有可用于现场三轴硬件校准的 D10 WinUSB 连接。"));
            return;
        }

        if (_viewModel.HardwareCalibrationPendingRestart)
        {
            NotificationDialog.ShowWarning(
                this,
                B4L("Loc.B4.Main.Motion.CalibrationSavedTitle", "校准已经保存"),
                B4L("Loc.B4.Main.Motion.CalibrationSavedBody", "新的三轴硬件校准已经写入，但当前后台仍在使用旧尺子。请完整退出并重新打开程序后，再继续中心静止标定。"));
            return;
        }

        if (_viewModel.HardwareCalibrationBlocked)
        {
            NotificationDialog.ShowError(
                this,
                B4L("Loc.B4.Main.Motion.CalibrationBlockedTitle", "硬件校准处于保护状态"),
                B4L("Loc.B4.Main.Motion.CalibrationBlockedBody", "现有硬件校准证据无法被安全读取或确认；本版本不会把 Blocked 当成未校准并直接覆盖。请先保留诊断证据并处理该状态。"));
            return;
        }

        if (!_viewModel.CanEditMotionParameters)
        {
            NotificationDialog.ShowWarning(
                this,
                B4L("Loc.B4.Main.Motion.CalibrationBusyTitle", "暂时无法校准"),
                B4L("Loc.B4.Main.Motion.CalibrationBusyBody", "请先关闭六轴运行，并等待当前校准/停止流程结束后再开始三轴硬件校准。"));
            return;
        }

        if (_calibrationFlowActive ||
            _powerRuntimeSuspended ||
            _powerResumeReconcilePending ||
            IsGlobalGuiTransitionActive ||
            !TryBeginGlobalGuiTransition(GlobalGuiTransitionOwner.MotionTransition))
        {
            return;
        }

        _calibrationFlowActive = true;
        try
        {
            bool recalibration = _viewModel.HardwareCalibrationHasExistingData;
            var dialog = new WirelessHardwareCalibrationDialog(
                _viewModel.OpenedDeviceInstanceId!,
                recalibration,
                _viewModel.IsWirelessConnection)
            {
                Owner = this
            };
            dialog.ShowDialog();

            if (!_powerRuntimeSuspended && !_powerResumeReconcilePending)
            {
                try { await _viewModel.AutoRefreshAsync(); } catch { }
            }
        }
        finally
        {
            _calibrationFlowActive = false;
            EndGlobalGuiTransition(GlobalGuiTransitionOwner.MotionTransition);
        }
    }

    private void EnableMotion_Click(object sender, RoutedEventArgs e)
    {
        if (IsMacroDraftSessionActive)
        {
            return;
        }

        if (!_viewModel.CanCalibrateMotion)
        {
            NotificationDialog.ShowWarning(
                this,
                B4L("Loc.B4.Main.Motion.RecalibrationUnavailableTitle", "暂时无法重新标定"),
                B4L("Loc.B4.Main.Motion.RecalibrationUnavailableBody", "当前 D10 尚未处于可用的 WinUSB 连接状态，或校准/停止流程仍在进行。 "));
            return;
        }

        if (_calibrationFlowActive ||
            _powerRuntimeSuspended ||
            _powerResumeReconcilePending ||
            IsGlobalGuiTransitionActive ||
            !TryBeginGlobalGuiTransition(GlobalGuiTransitionOwner.MotionTransition))
        {
            return;
        }

        long powerSuspendEpoch = Volatile.Read(ref _powerSuspendEpoch);
        try
        {
        if (IsPowerLifecycleInterrupted(powerSuspendEpoch))
        {
            _engineeringProfileReconcilePending = true;
            return;
        }
        CommitEngineeringProfileUiInputBarrier();
        if (!FlushPendingEngineeringProfileDraftChanges())
        {
            NotificationDialog.ShowWarning(this, B4L("Loc.B4.Main.Motion.WorkspaceUnsavedTitle", "工作区尚未保存"), B4L("Loc.B4.Main.Motion.RecalibrationWorkspaceUnsaved", "当前配置工作区无法可靠落盘，已取消重新标定，避免新校准领先于用户配置。"));
            return;
        }
        bool motionInputWasEnabled = _viewModel.MotionInputEnabled;
        _calibrationFlowActive = true;
        var prompt = new CalibrationPromptDialog { Owner = this };
        if (prompt.ShowDialog() != true)
        {
            _calibrationFlowActive = false;
            FlushPendingEngineeringProfileDraftChanges();
            return;
        }
        if (IsPowerLifecycleInterrupted(powerSuspendEpoch))
        {
            _calibrationFlowActive = false;
            _engineeringProfileReconcilePending = true;
            return;
        }

        var returnPage = _viewModel.SelectedPage;
        var progress = new CalibrationProgressDialog { Owner = this };
        progress.Loaded += async (_, _) =>
        {
            bool success = false;
            bool powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
            try
            {
                progress.UpdateStage(
                    B4L("Loc.B4.Main.Motion.RecalibrationPreparingTitle", "正在准备重新校准"),
                    B4L("Loc.B4.Main.Motion.RecalibrationPreparingBody", "请将手柄水平静止放置。程序会启用当前六轴数据链，然后完整替换当前有线/2.4G分支的旧校准数据。"),
                    B4L("Loc.B4.Main.Motion.PreparingStage", "准备中"));
                progress.UpdateProgress(0.0);

                if (powerInterrupted)
                {
                    return;
                }

                bool enabled = _viewModel.MotionInputEnabled || await _viewModel.SetMotionInputEnabledAsync(true);
                powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                if (enabled && !powerInterrupted)
                {
                    var readyProgress = new Progress<double>(value =>
                        progress.UpdateProgress(value * 0.10));
                    bool ready = await _viewModel.WaitForMotionInputReadyAsync(
                        TimeSpan.FromSeconds(6),
                        readyProgress);
                    powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                    if (ready && !powerInterrupted)
                    {
                        progress.UpdateStage(
                            B4L("Loc.B4.Main.Motion.RecalibratingGyroTitle", "正在重新校准陀螺仪"),
                            B4L("Loc.B4.Main.Motion.RecalibratingGyroBody", "请不要触碰手柄、摇杆或按钮。成功后替换当前连接分支的校准数据，六轴保持关闭。"),
                            B4L("Loc.B4.Main.Motion.CalibratingStage", "校准中"));
                        bool started = await _viewModel.StartMotionForCalibrationAsync();
                        powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                        if (started && !powerInterrupted)
                        {
                            var progressReporter = new Progress<double>(value =>
                                progress.UpdateProgress(0.10 + (value * 0.90)));
                            success = await _viewModel.WaitForCalibrationCompletionAsync(
                                TimeSpan.FromSeconds(15),
                                progressReporter);
                            powerInterrupted = IsPowerLifecycleInterrupted(powerSuspendEpoch);
                            success &= !powerInterrupted;
                        }
                    }
                }
            }
            finally
            {
                if (powerInterrupted)
                {
                    _engineeringProfileReconcilePending = true;
                }
                else if (!success)
                {
                    string? failure = _viewModel.LastError;
                    await _viewModel.RollbackMotionInputAfterFailedEnableAsync(
                        motionInputWasEnabled,
                        failure);
                }
                _viewModel.NavigateToPage(returnPage);
                progress.Complete(success);
                _calibrationFlowActive = false;
                FlushPendingEngineeringProfileDraftChanges();
            }

            if (success && !powerInterrupted)
                NotificationDialog.ShowSuccess(this, B4L("Loc.R4.Grip.CalibratedTitle", "静止校准完成"),
                    B4L("Loc.R4.Grip.CalibratedBody", "请自然握住手柄，短按 M＋↑ 或点击启用六轴。"));
            if (!success && !powerInterrupted)
            {
                NotificationDialog.ShowWarning(
                    this,
                    B4L("Loc.B4.Main.Motion.GyroIncompleteTitle", "陀螺仪校准未完成"),
                    string.IsNullOrWhiteSpace(_viewModel.LastError)
                        ? B4L("Loc.B4.Main.Motion.GyroIncompleteBody", "陀螺仪校准未能完成，旧校准不会被半写入覆盖，请重试。")
                        : _viewModel.LastError);
            }
        };
            progress.ShowDialog();
        }
        finally
        {
            EndGlobalGuiTransition(GlobalGuiTransitionOwner.MotionTransition);
        }
    }

    private void CloseTransientMappingPopups(bool commitFocusedPercentInput = true)
    {
        if (commitFocusedPercentInput)
        {
            CommitFocusedAnalogPercentInput();
        }

        MappingQuickActionsPopup.IsOpen = false;
        DigitalWheelSettingsPopup.IsOpen = false;
        EndAnalogMouseAxisSettingsDrag();
        CloseAnalogAxisParameterEditors();
        _analogRightClickSource = null;
        _analogRightClickElement = null;
        _digitalWheelRightClickSource = null;
        _digitalWheelRightClickElement = null;
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        _viewModel.CancelAngleInputCapture();
        // The compact scroll popup is transient and must not float over another foreground app.
        // MouseControl uses an in-window overlay, so it naturally stays with this GUI without OS-level topmost behavior.
        CommitFocusedAnalogPercentInput();
        EndAnalogMouseAxisSettingsDrag();
        MappingQuickActionsPopup.IsOpen = false;
        DigitalWheelSettingsPopup.IsOpen = false;
        AnalogScrollAxisSettingsPopup.IsOpen = false;
        _analogRightClickSource = null;
        _analogRightClickElement = null;
        _digitalWheelRightClickSource = null;
        _digitalWheelRightClickElement = null;
    }

    private void DarkModeSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.TrySetDarkMode(DarkModeSwitch.IsChecked == true))
        {
            ((App)System.Windows.Application.Current).ApplyTheme(_viewModel.DarkModeEnabled);
            _trayIcon.RefreshTheme();
        }
        else
        {
            DarkModeSwitch.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, _viewModel.DarkModeEnabled);
        }
    }

    private void LanguageSwitchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_languageSwitchInProgress)
        {
            return;
        }
        if (!CanBeginLanguageSwitch())
        {
            System.Media.SystemSounds.Beep.Play();
            return;
        }

        string targetLanguageCode = string.Equals(
            _localizationService.CurrentLanguageCode,
            LanguagePreferenceStore.EnglishLanguageCode,
            StringComparison.Ordinal)
            ? LanguagePreferenceStore.DefaultLanguageCode
            : LanguagePreferenceStore.EnglishLanguageCode;

        _languageSwitchInProgress = true;
        LanguageSwitchButton.IsEnabled = false;
        try
        {
            LanguageSwitchResult result = _localizationService.SwitchLanguage(
                targetLanguageCode,
                RefreshB6LivePresentation);
            if (!result.Succeeded)
            {
                string rawDetail = LocalizationService.UserFacingDetail(
                    result.Failure?.Message,
                    "Loc.B4.RawDetail.Generic",
                    "详细信息请查看诊断或日志中的原始记录。");
                string body = result.RollbackFailed
                    ? LocalizationService.FormatText(
                        "Loc.B6.LanguageSwitch.RollbackFailedBody",
                        "语言切换失败，且界面恢复未完整结束。为避免继续在不确定的显示状态下操作，请退出并重新启动程序。\n\n{0}",
                        rawDetail)
                    : LocalizationService.FormatText(
                        "Loc.B6.LanguageSwitch.FailedBody",
                        "界面语言未能切换；已恢复到切换前的语言。\n\n{0}",
                        rawDetail);
                NotificationDialog.ShowError(
                    this,
                    LocalizationService.GetText("Loc.B6.LanguageSwitch.FailedTitle", "语言切换失败"),
                    body);
            }
        }
        catch (Exception ex)
        {
            string rawDetail = LocalizationService.UserFacingDetail(
                ex.Message,
                "Loc.B4.RawDetail.Generic",
                "详细信息请查看诊断或日志中的原始记录。");
            NotificationDialog.ShowError(
                this,
                LocalizationService.GetText("Loc.B6.LanguageSwitch.FailedTitle", "语言切换失败"),
                LocalizationService.FormatText(
                    "Loc.B6.LanguageSwitch.FailedBody",
                    "界面语言未能切换；已恢复到切换前的语言。\n\n{0}",
                    rawDetail));
        }
        finally
        {
            LanguageSwitchButton.IsEnabled = true;
            _languageSwitchInProgress = false;
        }
    }

    private bool CanBeginLanguageSwitch()
    {
        if (!_initializationCompleted ||
            _exitInProgress ||
            _applicationLifetime.IsCancellationRequested ||
            IsFatalSafe ||
            _powerRuntimeSuspended ||
            _powerResumeReconcilePending ||
            IsGlobalGuiTransitionActive ||
            _calibrationFlowActive ||
            _engineeringProfileSwitchInProgress ||
            _engineeringProfileReconcileAttemptInProgress ||
            _engineeringAutoSwitchEvaluationInProgress ||
            _engineeringDeferredInputMappingCommitInProgress ||
            _macroEditCommitInProgress ||
            _macroNavigationResolutionInProgress ||
            IsMacroRecordingSessionEngaged ||
            _macroEditDisconnectedPending)
        {
            return false;
        }

        if (_macroDraftStage is MacroDraftSessionStage.CreateName or MacroDraftSessionStage.CreateType)
        {
            return false;
        }

        // A visible GUI error may intentionally carry raw/source-language evidence or an
        // in-flight rollback result. Do not rewrite or reinterpret that authority during a
        // presentation transaction; resolve/dismiss the error first, then switch language.
        if (_viewModel.ErrorVisibility == Visibility.Visible)
        {
            return false;
        }

        // The caption switch button is non-focusable so this check runs before any explicit
        // LostFocus commit. Do not let language switching commit motion/mapping/macro text edits.
        if (Keyboard.FocusedElement is WpfTextBox)
        {
            return false;
        }

        if (MappingQuickActionsPopup.IsOpen ||
            DigitalWheelSettingsPopup.IsOpen ||
            AnalogScrollAxisSettingsPopup.IsOpen ||
            MappingDragPreviewPopup.IsOpen ||
            AnalogMouseControlSettingsOverlay.Visibility == Visibility.Visible ||
            StickTuningOverlay.Visibility == Visibility.Visible ||
            MotionActivationEditor.Visibility == Visibility.Visible ||
            AngleBindingEditor.Visibility == Visibility.Visible ||
            _mappingDragWasStarted ||
            _mappingDragSourceElement is not null ||
            _analogSettingsDragging ||
            MappingCompatibilityBanner.Visibility == Visibility.Visible ||
            ProfileWorkspaceBanner.Visibility == Visibility.Visible ||
            MotionSettingsBanner.Visibility == Visibility.Visible ||
            MacroDisconnectedPendingOverlay.Visibility == Visibility.Visible)
        {
            return false;
        }

        if (GetProfileEngineeringFlyouts().Any(flyout => flyout.Visibility == Visibility.Visible))
        {
            return false;
        }

        return true;
    }

    private void RefreshB6LivePresentation()
    {
        // B6 integration is presentation-only. No semantic collection, selection, persistence,
        // profile activation, device, Service, calibration, driver or lifecycle authority may move here.
        RefreshB3EditableLocalizedPresentation();
        RefreshWindowChromeLocalizedPresentation();
        RefreshMacroIdleLocalizedPresentation();
        RefreshVibrationEditors();
        RefreshVibrationPreview();
        _trayIcon.RefreshLocalizedText();
    }

    private void RefreshWindowChromeLocalizedPresentation()
    {
        MaximizeRestoreButton.ToolTip = WindowState == WindowState.Maximized
            ? B4L("Loc.B4.Main.Window.Restore", "还原")
            : B4L("Loc.B4.Main.Window.Maximize", "最大化");
    }

    private void RefreshMacroIdleLocalizedPresentation()
    {
        if (MacroEditorPanel.Visibility != Visibility.Visible || IsMacroRecordingSessionEngaged)
        {
            return;
        }

        MacroRecordButton.Content = B3L("Loc.B3.Main.Macro.StartRecording", "● 开始录制");
        MacroContentSubtitleText.Text = B3L("Loc.B3.Main.Macro.RecordOrAdd", "录制一遍，或者手动添加动作");
        if (_macroEditorStatusResolver is not null)
        {
            MacroEditorStatusText.Text = _macroEditorStatusResolver();
        }
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
    {
        if (IsMacroRecordingSessionEngaged)
        {
            SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.HideBlocked", "独占录制期间不能隐藏窗口；请先停止录制。"));
            return;
        }
        CloseTransientMappingPopups();
        WindowState = WindowState.Minimized;
    }

    private void MaximizeRestoreWindow_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OverviewControllerImage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (WindowState == WindowState.Normal && OverviewControllerImage.IsVisible && e.NewSize.Width > 0)
        {
            _lastNormalOverviewImageWidth = e.NewSize.Width;
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            if (IsMacroRecordingSessionEngaged)
            {
                WindowState = WindowState.Normal;
                SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.HideBlocked", "独占录制期间不能隐藏窗口；请先停止录制。"));
                return;
            }
            CloseTransientMappingPopups();
        }

        if (MaximizeRestoreButton is not null)
        {
            MaximizeRestoreButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
            MaximizeRestoreButton.ToolTip = WindowState == WindowState.Maximized
                ? B4L("Loc.B4.Main.Window.Restore", "还原")
                : B4L("Loc.B4.Main.Window.Maximize", "最大化");
        }

        if (OverviewControllerImage is not null)
        {
            if (WindowState == WindowState.Maximized)
                OverviewControllerImage.MaxWidth = _lastNormalOverviewImageWidth;
            else if (WindowState == WindowState.Normal)
                OverviewControllerImage.ClearValue(FrameworkElement.MaxWidthProperty);
        }

        ApplyMaximizedWorkAreaHeight();

        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() =>
            {
                if (InputMappingLayoutGrid is not null)
                {
                    ApplyInputMappingResponsiveLayout(InputMappingLayoutGrid.ActualWidth);
                }
            }));
    }

    private void ApplyMaximizedWorkAreaHeight()
    {
        if (WindowState != WindowState.Maximized)
        {
            MaxHeight = double.PositiveInfinity;
            return;
        }

        // WindowStyle=None + custom WindowChrome can otherwise extend below the taskbar.
        // Constrain only the maximized height to the CURRENT monitor's working area.
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        System.Windows.Forms.Screen screen = System.Windows.Forms.Screen.FromHandle(handle);
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double scaleY = dpi.DpiScaleY <= 0.0 ? 1.0 : dpi.DpiScaleY;
        MaxHeight = screen.WorkingArea.Height / scaleY;
    }

    private async void ScheduleAutoDeviceRefresh(TimeSpan delay)
    {
        if (!_initializationCompleted || _exitInProgress || _applicationLifetime.IsCancellationRequested)
        {
            return;
        }

        if (_powerRuntimeSuspended || IsGlobalGuiTransitionActive)
        {
            _deferredDeviceRefreshPending = true;
            return;
        }

        _deviceRefreshDebounce?.Cancel();
        _deviceRefreshDebounce?.Dispose();
        var cancellation = new CancellationTokenSource();
        _deviceRefreshDebounce = cancellation;
        try
        {
            await Task.Delay(delay, cancellation.Token);
            if (_powerRuntimeSuspended || IsGlobalGuiTransitionActive)
            {
                _deferredDeviceRefreshPending = true;
                return;
            }

            if (!_exitInProgress && !_applicationLifetime.IsCancellationRequested)
            {
                _deferredDeviceRefreshPending = false;
                await _viewModel.AutoRefreshAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_deviceRefreshDebounce, cancellation))
            {
                _deviceRefreshDebounce = null;
            }
            cancellation.Dispose();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        e.Cancel = true;
        if (_exitInProgress || IsGlobalGuiTransitionActive)
        {
            return;
        }

        // Resolve the window-close intent before touching Macro draft state. Closing the window
        // to the tray is non-destructive: the visible draft remains owned by this process and must
        // resume exactly where it was when the window is restored. Only a real application Exit
        // checks for an open Macro draft in ExitApplicationAsync.
        var behavior = _viewModel.SavedCloseBehavior;
        if (!_viewModel.SavedSuppressClosePrompt)
        {
            var dialog = new CloseBehaviorDialog { Owner = this };
            SetMacroModalKeyboardUiPassthrough(true);
            try
            {
                if (dialog.ShowDialog() != true || dialog.SelectedBehavior is null)
                {
                    return;
                }
            }
            finally
            {
                SetMacroModalKeyboardUiPassthrough(false);
            }

            behavior = dialog.SelectedBehavior.Value;
            _viewModel.SetCloseBehaviorFromPrompt(behavior, dialog.SuppressFuturePrompt);
        }

        if (behavior == MainWindowCloseBehavior.MinimizeToTray)
        {
            MinimizeToTray();
            return;
        }

        _ = ExitApplicationAsync();
    }

    private void MinimizeToTray()
    {
        if (IsMacroRecordingSessionEngaged)
        {
            SetMacroEditorStatus(() => B4L("Loc.B4.Main.Macro.TrayBlocked", "独占录制期间不能隐藏到托盘；请先停止录制。"));
            Show();
            Activate();
            return;
        }
        CloseTransientMappingPopups();
        Hide();
        _trayIcon.Show();
    }

    /// <summary>Multi-controller: brings this device window back when its picker card is clicked.</summary>
    internal void ActivateFromDevicePicker() => RestoreFromTray();

    private void OnDevicesButtonClick(object sender, RoutedEventArgs e)
    {
        // Behaves like switching tab: the device list takes this window's place and this window
        // goes to the tray (its controller keeps running) until its card is clicked again.
        Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        DeviceCatalog.ShowPicker(bounds);
        MinimizeToTray();
    }

    private void InitializeDeviceScopeChrome()
    {
        if (!D10Motion.Protocol.Ipc.D10DeviceScope.IsScoped)
        {
            return;
        }

        bool english = string.Equals(
            _localizationService.CurrentLanguageCode,
            D10MotionControl.Localization.LanguagePreferenceStore.EnglishLanguageCode,
            StringComparison.Ordinal);
        DevicesButton.Content = english ? "← All devices" : "← 全部设备";
        DevicesButton.ToolTip = D10Motion.Protocol.Ipc.D10DeviceScope.InstanceId;
        DevicesButton.Visibility = Visibility.Visible;
        Title = "PadLab — " + DescribeScopedDevice(D10Motion.Protocol.Ipc.D10DeviceScope.InstanceId!);

        // Battery level published by this controller's Service (Switch mode only).
        string dataRoot = D10Motion.Protocol.Ipc.D10DeviceScope.DataRoot;
        var batteryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        void UpdateBattery()
        {
            D10Motion.Protocol.Ipc.BatteryStatus? battery = D10Motion.Protocol.Ipc.BatteryStatusStore.Read(dataRoot);
            BatteryText.Visibility = battery is null ? Visibility.Collapsed : Visibility.Visible;
            if (battery is not null)
            {
                BatteryText.Text = DevicePickerWindow.FormatBattery(battery, english);
                BatteryText.SetResourceReference(
                    TextBlock.ForegroundProperty,
                    battery.Level <= D10Motion.Protocol.Ipc.BatteryLevel.Critical ? "DangerBrush" : "SuccessBrush");
            }
        }

        batteryTimer.Tick += (_, _) => UpdateBattery();
        batteryTimer.Start();
        UpdateBattery();
    }

    private static string DescribeScopedDevice(string id)
    {
        if (id.Contains("VID_2345&PID_E062", StringComparison.OrdinalIgnoreCase)) return "D10 (2.4 GHz receiver)";
        if (id.StartsWith("HID", StringComparison.OrdinalIgnoreCase)) return "D10 (Switch Pro mode)";
        if (id.Contains("VID_11C0", StringComparison.OrdinalIgnoreCase)) return "D10 (USB)";
        return "D10 (Xbox mode)";
    }

    private void RestoreFromTray()
    {
        if (_exitInProgress)
        {
            return;
        }

        _trayIcon.Show();
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void DismissErrorBanner_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.DismissLastError();
    }

    private void OpenEmergencyToolbox_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new EmergencyToolboxDialog(
            () => new EmergencyRuntimeObservation(
                _viewModel.IsServiceConnected,
                _viewModel.IsDriverOpen,
                _viewModel.OpenedDeviceInstanceId,
                _viewModel.IsWirelessConnection),
            HandoffToDeviceSetupRestoreAsync,
            _applicationLifetime.Token)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private async void OpenDeviceSetup_Click(object sender, RoutedEventArgs e)
    {
        await HandoffToDeviceSetupAsync();
    }

    private Task<bool> HandoffToDeviceSetupRestoreAsync(string instanceId) =>
        HandoffToDeviceSetupAsync(instanceId);

    private async Task<bool> HandoffToDeviceSetupAsync(string? restoreTargetInstanceId = null)
    {
        if (_exitInProgress || IsGlobalGuiTransitionActive)
        {
            return false;
        }

        if (IsMacroDraftSessionActive)
        {
            RestoreFromTray();
            if (!await RequestMacroWorkspaceCloseAsync())
            {
                return false;
            }
        }

        _deviceSetupLaunchPending = true;
        _deviceSetupRestoreTarget = restoreTargetInstanceId;
        await ExitApplicationCoreAsync(shutdownApplication: true, allowInteractiveAbort: true);
        if (!_exitShutdownCommitted)
        {
            _deviceSetupLaunchPending = false;
            _deviceSetupRestoreTarget = null;
            return false;
        }
        return true;
    }

    private void AnalogPercentInput_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox textBox || textBox.Tag is not string tag)
        {
            return;
        }

        if (tag == "deadzone")
        {
            string proposed = BuildProposedText(textBox, e.Text);
            if (!IsValidDeadzoneNumericText(proposed))
            {
                e.Handled = true;
                ShowMappingCompatibilityBanner(B3L("Loc.B3.Main.Mapping.CenterLockNumeric", "摇杆死区仅支持数字和一位小数"));
            }
            return;
        }

        if (e.Text.Any(ch => !char.IsDigit(ch)))
        {
            e.Handled = true;
            ShowMappingCompatibilityBanner(B3L("Loc.B3.Main.Mapping.NumericOnly", "当前位置仅支持输入数字"));
        }
    }

    private void AnalogPercentInput_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox textBox || textBox.Tag is not string tag)
        {
            e.CancelCommand();
            return;
        }

        string? pasted = e.DataObject.GetData(WpfDataFormats.UnicodeText) as string
            ?? e.DataObject.GetData(WpfDataFormats.Text) as string;
        string pasteText = pasted ?? string.Empty;
        if (tag == "deadzone")
        {
            string proposed = BuildProposedText(textBox, pasteText);
            if (!IsValidDeadzoneNumericText(proposed))
            {
                e.CancelCommand();
                ShowMappingCompatibilityBanner(B3L("Loc.B3.Main.Mapping.CenterLockNumeric", "摇杆死区仅支持数字和一位小数"));
            }
            return;
        }

        if (string.IsNullOrEmpty(pasteText) || pasteText.Any(ch => !char.IsDigit(ch)))
        {
            e.CancelCommand();
            ShowMappingCompatibilityBanner(B3L("Loc.B3.Main.Mapping.NumericOnly", "当前位置仅支持输入数字"));
        }
    }

    private void AnalogPercentInput_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && sender is System.Windows.Controls.TextBox textBox)
        {
            e.Handled = true;
            CommitAnalogPercentInput(textBox);
            System.Windows.Input.Keyboard.ClearFocus();
        }
    }

    private void AnalogPercentInput_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox textBox)
        {
            CommitAnalogPercentInput(textBox);
        }
    }

    private void AnalogPercentSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // If a numeric editor still owns focus, commit it before the slider starts changing the
        // same property. This prevents a later LostFocus from restoring stale text over the drag.
        CommitFocusedAnalogPercentInput();
    }

    private void CommitFocusedAnalogPercentInput()
    {
        if (System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.TextBox textBox ||
            textBox.Tag is not string tag)
        {
            return;
        }

        if (tag is "mouse" or "scroll" or "deadzone")
        {
            CommitAnalogPercentInput(textBox);
        }
        else if (tag.StartsWith("curve-", StringComparison.Ordinal))
        {
            CommitAnalogCurveNumberInput(textBox);
        }
    }

    private static bool IsValidDeadzoneNumericText(string text)
    {
        if (text.Length == 0)
        {
            return true;
        }

        int dotIndex = text.IndexOf('.');
        if (dotIndex >= 0 && text.IndexOf('.', dotIndex + 1) >= 0)
        {
            return false;
        }

        string integerPart = dotIndex >= 0 ? text[..dotIndex] : text;
        string fractionPart = dotIndex >= 0 ? text[(dotIndex + 1)..] : string.Empty;
        if (integerPart.Length == 0 || integerPart.Any(ch => !char.IsDigit(ch)))
        {
            return false;
        }
        if (fractionPart.Length > 1 || fractionPart.Any(ch => !char.IsDigit(ch)))
        {
            return false;
        }
        return true;
    }

    private bool CommitAnalogPercentInput(System.Windows.Controls.TextBox textBox)
    {
        if (!CanEditInputMapping)
        {
            RefreshAnalogPercentInputTarget(textBox);
            return false;
        }

        if (_viewModel.InputMapping.SelectedAnalogBinding is not AnalogBindingRowViewModel row ||
            textBox.Tag is not string tag ||
            !(tag is "mouse" or "scroll" or "deadzone"))
        {
            return false;
        }

        string candidate = (textBox.Text ?? string.Empty).Trim().Replace(',', '.');
        if (candidate.Length == 0)
        {
            RefreshAnalogPercentInputTarget(textBox);
            return false;
        }

        if (tag == "deadzone")
        {
            if (!IsValidDeadzoneNumericText(candidate) ||
                !double.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, out double deadzone) ||
                !double.IsFinite(deadzone))
            {
                ShowMappingCompatibilityBanner(B3L("Loc.B3.Main.Mapping.CenterLockNumeric", "摇杆死区仅支持数字和一位小数"));
                RefreshAnalogPercentInputTarget(textBox);
                return false;
            }

            row.DeadzonePercent = Math.Round(
                Math.Clamp(deadzone, 0.0, 20.0),
                1,
                MidpointRounding.AwayFromZero);
        }
        else
        {
            if (candidate.Any(ch => !char.IsDigit(ch)) || !int.TryParse(candidate, out int value))
            {
                ShowMappingCompatibilityBanner(B3L("Loc.B3.Main.Mapping.NumericOnly", "当前位置仅支持输入数字"));
                RefreshAnalogPercentInputTarget(textBox);
                return false;
            }

            value = Math.Clamp(value, 10, 300);
            if (tag == "scroll")
            {
                row.ScrollSensitivityPercent = value;
            }
            else
            {
                row.SensitivityPercent = value;
            }
        }

        // Never assign TextBox.Text directly here: SetValue would replace the OneWay
        // binding, leaving the numeric display frozen while the Slider/runtime keeps moving.
        RefreshAnalogPercentInputTarget(textBox);
        RefreshAnalogResponseCurvePreview();
        return true;
    }

    private static void RefreshAnalogPercentInputTarget(System.Windows.Controls.TextBox textBox)
    {
        textBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateTarget();
    }

    private void AnalogCurveSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (DataContext is not MainViewModel)
        {
            return;
        }
        RefreshAnalogResponseCurvePreview();
    }

    private void AnalogResponseCurveCanvas_Loaded(object sender, RoutedEventArgs e) =>
        RefreshAnalogResponseCurvePreview();

    private void AnalogResponseCurveCanvas_SizeChanged(object sender, SizeChangedEventArgs e) =>
        RefreshAnalogResponseCurvePreview();

    private void AnalogCurveNumberInput_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox textBox || textBox.Tag is not string tag)
        {
            return;
        }

        bool decimalField = tag is "curve-middle-gain" or "curve-tail-step";
        string proposed = BuildProposedText(textBox, e.Text);
        if (!IsValidCurveNumericText(proposed, decimalField))
        {
            e.Handled = true;
            ShowMappingCompatibilityBanner(decimalField ? B3L("Loc.B3.Main.Mapping.DecimalTextOnly", "当前位置仅支持数字和一个小数点") : B3L("Loc.B3.Main.Mapping.IntegerTextOnly", "当前位置仅支持整数"));
        }
    }

    private void AnalogCurveNumberInput_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox textBox || textBox.Tag is not string tag)
        {
            e.CancelCommand();
            return;
        }

        string? pasted = e.DataObject.GetData(WpfDataFormats.UnicodeText) as string
            ?? e.DataObject.GetData(WpfDataFormats.Text) as string;
        bool decimalField = tag is "curve-middle-gain" or "curve-tail-step";
        string proposed = BuildProposedText(textBox, pasted ?? string.Empty);
        if (!IsValidCurveNumericText(proposed, decimalField))
        {
            e.CancelCommand();
            ShowMappingCompatibilityBanner(decimalField ? B3L("Loc.B3.Main.Mapping.DecimalTextOnly", "当前位置仅支持数字和一个小数点") : B3L("Loc.B3.Main.Mapping.IntegerTextOnly", "当前位置仅支持整数"));
        }
    }

    private static string BuildProposedText(System.Windows.Controls.TextBox textBox, string insertion)
    {
        string current = textBox.Text ?? string.Empty;
        int start = Math.Clamp(textBox.SelectionStart, 0, current.Length);
        int length = Math.Clamp(textBox.SelectionLength, 0, current.Length - start);
        return current.Remove(start, length).Insert(start, insertion);
    }

    private static bool IsValidCurveNumericText(string text, bool allowDecimal)
    {
        if (text.Length == 0)
        {
            return true;
        }
        int dotCount = 0;
        foreach (char ch in text)
        {
            if (char.IsDigit(ch))
            {
                continue;
            }
            if (allowDecimal && ch == '.' && ++dotCount == 1)
            {
                continue;
            }
            return false;
        }
        return true;
    }

    private void AnalogCurveNumberInput_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && sender is System.Windows.Controls.TextBox textBox)
        {
            e.Handled = true;
            CommitAnalogCurveNumberInput(textBox);
            System.Windows.Input.Keyboard.ClearFocus();
        }
    }

    private void AnalogCurveNumberInput_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox textBox)
        {
            CommitAnalogCurveNumberInput(textBox);
        }
    }

    private bool CommitAnalogCurveNumberInput(System.Windows.Controls.TextBox textBox)
    {
        if (!CanEditInputMapping)
        {
            RefreshAnalogPercentInputTarget(textBox);
            return false;
        }

        if (_viewModel.InputMapping.SelectedAnalogBinding is not AnalogBindingRowViewModel row ||
            textBox.Tag is not string tag ||
            !tag.StartsWith("curve-", StringComparison.Ordinal))
        {
            return false;
        }

        string candidate = (textBox.Text ?? string.Empty).Trim().Replace(',', '.');
        bool decimalField = tag is "curve-middle-gain" or "curve-tail-step";
        if (!IsValidCurveNumericText(candidate, decimalField) || candidate.Length == 0)
        {
            ShowMappingCompatibilityBanner(decimalField ? B3L("Loc.B3.Main.Mapping.ValidNumber", "请输入有效数字") : B3L("Loc.B3.Main.Mapping.ValidInteger", "请输入有效整数"));
            RefreshAnalogPercentInputTarget(textBox);
            return false;
        }

        bool applied;
        switch (tag)
        {
            case "curve-low-end" when int.TryParse(candidate, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lowEnd):
                row.LowSpeedEndPercent = Math.Clamp(lowEnd, 0, 70);
                applied = true;
                break;
            case "curve-high-start" when int.TryParse(candidate, NumberStyles.Integer, CultureInfo.InvariantCulture, out int highStart):
                row.HighSpeedStartPercent = Math.Clamp(highStart, Math.Max(50, row.LowSpeedEndPercent + 10), 100);
                applied = true;
                break;
            case "curve-low-gain" when int.TryParse(candidate, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lowGain):
                row.LowSpeedGainPercent = Math.Clamp(lowGain, 20, 120);
                applied = true;
                break;
            case "curve-middle-gain" when double.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, out double middleGain):
                row.MiddleGainPercent = Math.Clamp(middleGain, Math.Max(50.0, row.LowSpeedGainPercent), 200.0);
                applied = true;
                break;
            case "curve-tail-step" when double.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, out double tailStep):
                row.HighSpeedGainStepPerPercent = Math.Clamp(tailStep, 0.0, 0.100);
                applied = true;
                break;
            default:
                applied = false;
                break;
        }

        if (!applied)
        {
            ShowMappingCompatibilityBanner(B3L("Loc.B3.Main.Mapping.InvalidValue", "输入值无效"));
        }

        RefreshAnalogPercentInputTarget(textBox);
        RefreshAnalogResponseCurvePreview();
        return applied;
    }

    private void RefreshAnalogResponseCurvePreview()
    {
        if (AnalogResponseCurveCanvas is null ||
            DataContext is not MainViewModel vm ||
            vm.InputMapping.SelectedAnalogBinding is not AnalogBindingRowViewModel row ||
            !row.IsMouseControl)
        {
            return;
        }

        double width = AnalogResponseCurveCanvas.ActualWidth;
        double height = AnalogResponseCurveCanvas.ActualHeight;
        if (width < 80 || height < 60)
        {
            return;
        }

        AnalogResponseCurveCanvas.Children.Clear();
        const double left = 31;
        const double right = 16;
        const double top = 9;
        const double bottom = 35;
        double plotWidth = Math.Max(1, width - left - right);
        double plotHeight = Math.Max(1, height - top - bottom);

        double deadzone = row.DeadzonePercent / 100.0;
        double maxCurve = 1.0;
        for (int i = 0; i <= 200; i++)
        {
            double physical = i / 200.0;
            double effective = physical <= deadzone
                ? 0.0
                : (physical - deadzone) / Math.Max(0.0001, 1.0 - deadzone);
            maxCurve = Math.Max(maxCurve, row.EvaluateCurve(effective));
        }
        double yMax = Math.Max(1.20, Math.Ceiling(maxCurve * 10.0 + 1.0) / 10.0);

        WpfBrush gridBrush = ThemePalette.Brush("PlotGridBrush");
        WpfBrush mutedBrush = ThemePalette.Brush("MutedBrush");
        WpfBrush accentBrush = (WpfBrush)FindResource("PrimaryBrush");

        void AddLine(double x1, double y1, double x2, double y2, WpfBrush brush, double thickness = 1, double[]? dash = null)
        {
            var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = brush, StrokeThickness = thickness };
            if (dash is not null)
            {
                line.StrokeDashArray = new DoubleCollection(dash);
            }
            AnalogResponseCurveCanvas.Children.Add(line);
        }

        double MapX(double physical) => left + (Math.Clamp(physical, 0.0, 1.0) * plotWidth);
        double MapY(double output) => top + plotHeight - (Math.Clamp(output, 0.0, yMax) / yMax * plotHeight);

        for (int pct = 0; pct <= 100; pct += 25)
        {
            double x = MapX(pct / 100.0);
            AddLine(x, top, x, top + plotHeight, gridBrush);
            var label = new TextBlock { Text = pct.ToString(CultureInfo.InvariantCulture), FontSize = 8, Foreground = mutedBrush, Width = 32, TextAlignment = TextAlignment.Center };
            Canvas.SetLeft(label, x - 16);
            Canvas.SetTop(label, top + plotHeight + 3);
            AnalogResponseCurveCanvas.Children.Add(label);
        }

        AddLine(left, MapY(1.0), left + plotWidth, MapY(1.0), mutedBrush, 1, new double[] { 3, 3 });
        var hundred = new TextBlock { Text = "100%", FontSize = 8, Foreground = mutedBrush };
        Canvas.SetLeft(hundred, 0);
        Canvas.SetTop(hundred, MapY(1.0) - 6);
        AnalogResponseCurveCanvas.Children.Add(hundred);

        if (deadzone > 0)
        {
            var shade = new WpfRectangle
            {
                Width = Math.Max(1, MapX(deadzone) - left),
                Height = plotHeight,
                Fill = ThemePalette.Brush("CurveAreaBrush")
            };
            Canvas.SetLeft(shade, left);
            Canvas.SetTop(shade, top);
            AnalogResponseCurveCanvas.Children.Add(shade);
        }

        double lowBoundaryPhysical = deadzone + ((1.0 - deadzone) * row.LowSpeedEndPercent / 100.0);
        double highBoundaryPhysical = deadzone + ((1.0 - deadzone) * row.HighSpeedStartPercent / 100.0);
        AddLine(MapX(lowBoundaryPhysical), top, MapX(lowBoundaryPhysical), top + plotHeight, accentBrush, 1, new double[] { 2, 3 });
        AddLine(MapX(highBoundaryPhysical), top, MapX(highBoundaryPhysical), top + plotHeight, accentBrush, 1, new double[] { 2, 3 });

        var curve = new Polyline { Stroke = accentBrush, StrokeThickness = 2.2 };
        for (int i = 0; i <= 200; i++)
        {
            double physical = i / 200.0;
            double effective = physical <= deadzone
                ? 0.0
                : (physical - deadzone) / Math.Max(0.0001, 1.0 - deadzone);
            curve.Points.Add(new WpfPoint(MapX(physical), MapY(row.EvaluateCurve(effective))));
        }
        AnalogResponseCurveCanvas.Children.Add(curve);

        var xCaption = new TextBlock { Text = B3L("Loc.B3.Main.Mapping.PhysicalTravel", "实体行程 %"), FontSize = 10, Foreground = mutedBrush, Width = plotWidth, TextAlignment = TextAlignment.Center };
        Canvas.SetLeft(xCaption, left);
        Canvas.SetBottom(xCaption, 5);
        AnalogResponseCurveCanvas.Children.Add(xCaption);
    }

    private async Task ExitApplicationAsync()
    {
        if (_exitInProgress || IsGlobalGuiTransitionActive)
        {
            return;
        }

        if (IsMacroDraftSessionActive)
        {
            RestoreFromTray();
            ShowMappingCompatibilityBanner(B3L("Loc.B3.Main.Macro.FinishBeforeExit", "请先完成或取消当前宏编辑，再退出程序。"));
            return;
        }

        await ExitApplicationCoreAsync(shutdownApplication: true, allowInteractiveAbort: true);
    }

    internal Task PrepareForSessionEndingAsync() =>
        ExitApplicationCoreAsync(shutdownApplication: false, allowInteractiveAbort: false);

    internal bool IsLifecycleSmokeInitializationCompleted => _initializationCompleted;

    internal Task ExitForLifecycleSmokeAsync() =>
        ExitApplicationCoreAsync(shutdownApplication: true, allowInteractiveAbort: false);

    private async Task ExitApplicationCoreAsync(bool shutdownApplication, bool allowInteractiveAbort)
    {
        if (_exitInProgress)
        {
            return;
        }

        bool globalExitOwnerAcquired = false;
        if (allowInteractiveAbort)
        {
            if (!TryBeginGlobalGuiTransition(GlobalGuiTransitionOwner.Exit))
            {
                return;
            }
            globalExitOwnerAcquired = true;
        }

        _exitInProgress = true;
        UpdateLivePreviewSubscription();
        _exitShutdownCommitted = !allowInteractiveAbort;
        bool exitCommitted = !allowInteractiveAbort;
        bool powerGateAcquired = false;
        if (!allowInteractiveAbort)
        {
            _startupCancellation.Cancel();
            _applicationLifetime.Cancel();
        }
        StopEngineeringAutoSwitchObserver();
        SetEngineeringProfileSwitchUiBusy(true);
        try
        {
            Task? initializationTask = _initializationTask;
            if (initializationTask is not null)
            {
                try { await initializationTask; }
                catch (OperationCanceledException) when (_startupCancellation.IsCancellationRequested) { }
            }

            if (IsMacroRecordingSessionEngaged)
            {
                await StopMacroRecordingSessionAsync(appendCapturedSteps: false);
            }

            if (!await FlushEngineeringProfileDraftsForExitAsync())
            {
                if (allowInteractiveAbort)
                {
                    _exitInProgress = false;
                    _exitShutdownCommitted = false;
                    if (globalExitOwnerAcquired)
                    {
                        EndGlobalGuiTransition(GlobalGuiTransitionOwner.Exit);
                        globalExitOwnerAcquired = false;
                    }
                    SetEngineeringProfileSwitchUiBusy(false);
                    if (_initializationCompleted &&
                        !_powerRuntimeSuspended &&
                        !_powerResumeReconcilePending)
                    {
                        StartEngineeringAutoSwitchObserver();
                    }
                    NotificationDialog.ShowWarning(
                        this,
                        B4L("Loc.B4.Main.Exit.UnsavedTitle", "配置尚未可靠保存"),
                        B4L("Loc.B4.Main.Exit.UnsavedBody", "最后的配置草稿未能写入本地工作区，程序暂不退出。请处理保存错误后重试。"));
                    return;
                }
            }

            // Normal close stays reversible until the existing FIX07 draft barrier accepts it.
            // After that point, cancel/join all startup and power work before the final Service
            // probe so no lifecycle task can recreate the backend behind shutdown.
            exitCommitted = true;
            _exitShutdownCommitted = true;
            _startupCancellation.Cancel();
            _applicationLifetime.Cancel();
            await _powerLifecycleGate.WaitAsync();
            powerGateAcquired = true;
            _trayIcon.Hide();
            bool deviceSetupPrepared = await _viewModel.ExitApplicationAsync(prepareDeviceSetup: _deviceSetupLaunchPending);

            if (_deviceSetupLaunchPending)
            {
                if (!deviceSetupPrepared)
                {
                    NotificationDialog.ShowError(
                        this,
                        B4L("Loc.B4.Main.DeviceSetup.LaunchFailedTitle", "无法打开设备设置"),
                        B4L("Loc.B4.Main.DeviceSetup.ReleaseFailed", "PadLab Runtime 未能确认释放设备，本次未启动 Device Setup。"));
                }
                else
                {
                    DeviceSetupLaunchResult launch = new V5DeviceSetupRoute().LaunchIntegrated(_deviceSetupRestoreTarget, _localizationService.CurrentLanguageCode, _viewModel.DarkModeEnabled);
                    if (!launch.Success)
                    {
                        NotificationDialog.ShowError(
                            this,
                            B4L("Loc.B4.Main.DeviceSetup.LaunchFailedTitle", "无法打开设备设置"),
                            B4Detail(launch.Error));
                    }
                }
            }

            _allowClose = true;
            _trayIcon.Dispose();
            if (shutdownApplication)
            {
                System.Windows.Application.Current.Shutdown();
            }
        }
        catch (Exception ex)
        {
            if (allowInteractiveAbort && !exitCommitted)
            {
                _exitInProgress = false;
                _exitShutdownCommitted = false;
                if (globalExitOwnerAcquired)
                {
                    EndGlobalGuiTransition(GlobalGuiTransitionOwner.Exit);
                    globalExitOwnerAcquired = false;
                }
                SetEngineeringProfileSwitchUiBusy(false);
                _trayIcon.Show();
                if (_initializationCompleted &&
                    !_powerRuntimeSuspended &&
                    !_powerResumeReconcilePending)
                {
                    StartEngineeringAutoSwitchObserver();
                }
                NotificationDialog.ShowWarning(this, B4L("Loc.B4.Main.Exit.IncompleteTitle", "退出未完成"), B4Detail(ex.Message));
            }
            else
            {
                _allowClose = true;
                if (shutdownApplication)
                {
                    System.Windows.Application.Current.Shutdown();
                }
            }
        }
        finally
        {
            if (powerGateAcquired)
            {
                _powerLifecycleGate.Release();
            }
        }
    }

    internal bool EnterFatalSafeState()
    {
        if (Interlocked.Exchange(ref _fatalSafeState, 1) != 0)
        {
            return false;
        }

        // Unknown Dispatcher failures are no longer a recoverable UI condition. Close admission
        // before presenting the error so timers/debounce cannot start a new persistent write while
        // the modal dialog is open. Writes that already obtained a write lease may finish normally.
        _exitInProgress = true;
        _exitShutdownCommitted = true;
        _allowClose = true;
        _viewModel.EnterFatalWriteGuard();
        _startupCancellation.Cancel();
        _applicationLifetime.Cancel();
        StopLivePreview();
        _powerResumeRetryTimer.Stop();
        _macroRecordingTimer.Stop();
        FailOpenMacroRecordingInputForLifecycle();
        StopEngineeringAutoSwitchObserver();
        _engineeringProfileReconcileRetryTimer.Stop();
        _profileDraftAutoSaveTimer.Stop();
        _motionSettingsBannerTimer.Stop();
        _deviceRefreshDebounce?.Cancel();
        _mappingCompatibilityBannerCts?.Cancel();
        _macroRecordingSessionCts?.Cancel();
        _macroRecordingRefreshCts?.Cancel();
        CancelEngineeringServiceCacheSynchronization();
        return true;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        StopLivePreview();
        _motionSettingsBannerTimer.Stop();
        _applicationLifetime.Cancel();
        _startupCancellation.Cancel();
        _powerResumeRetryTimer.Stop();
        _powerResumeRetryTimer.Tick -= PowerResumeRetryTimer_Tick;
        StopEngineeringAutoSwitchObserver();
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _viewModel.ShortcutGestureReceived -= ViewModel_ShortcutGestureReceived;

        var handle = new WindowInteropHelper(this).Handle;
        if (_hotKeyRegistered && handle != IntPtr.Zero)
        {
            UnregisterHotKey(handle, BlackBoxHotKeyId);
            _hotKeyRegistered = false;
        }

        ComponentDispatcher.ThreadFilterMessage -= AngleInputThreadFilter;
        _windowSource?.RemoveHook(WindowMessageHook);
        _windowSource = null;
        _deviceRefreshDebounce?.Cancel();
        _deviceRefreshDebounce?.Dispose();
        _mappingCompatibilityBannerCts?.Cancel();
        _mappingCompatibilityBannerCts?.Dispose();
        _macroRecordingTimer.Stop();
        _macroRecordingTimer.Tick -= MacroRecordingTimer_Tick;
        _macroInputRecorder?.Dispose();
        _macroInputRecorder = null;
        _macroRecordingSessionCts?.Cancel();
        _macroRecordingSessionCts?.Dispose();
        _macroRecordingSessionCts = null;
        _macroRecordingRefreshCts?.Cancel();
        _macroRecordingRefreshCts?.Dispose();
        _macroRecordingRefreshCts = null;
        if (_macroRecordingClient is not null)
        {
            try { _macroRecordingClient.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
            _macroRecordingClient = null;
        }
        _trayIcon.Dispose();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(
        IntPtr windowHandle,
        int id,
        uint modifiers,
        uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr windowHandle, int id);
    private void RefreshB3EditableLocalizedPresentation()
    {
        // B3 owner-local refresh only. This method must never change selection, dirty/version,
        // autosave authority, profile activation, persisted names, device state, or lifecycle state.
        _viewModel.RefreshLocalizedPresentation();
        _viewModel.InputMapping.RefreshLocalizedText();

        if (MacroGamepadTargetCombo.ItemsSource is IEnumerable<MacroTargetChoice> macroChoices)
        {
            foreach (MacroTargetChoice choice in macroChoices)
            {
                if (choice.Id.StartsWith("btn:", StringComparison.Ordinal) &&
                    Enum.TryParse(choice.Id[4..], out VirtualGamepadButton button))
                {
                    choice.RefreshDisplay(InputMappingViewModel.GetVirtualButtonName(button));
                }
            }
        }

        if (_selectedMappingSource.HasValue)
        {
            D10InputSource source = _selectedMappingSource.Value;
            MappingSelectedTargetText.Text = $"{InputMappingViewModel.GetSourceName(source)} → {_viewModel.InputMapping.GetTargetDisplay(source)}";
        }
        else if (_selectedAnalogMappingSource.HasValue)
        {
            AnalogInputSource source = _selectedAnalogMappingSource.Value;
            MappingSelectedTargetText.Text = $"{InputMappingViewModel.GetAnalogSourceName(source)} → {_viewModel.InputMapping.GetAnalogTargetDisplay(source)}";
        }
        else
        {
            MappingSelectedTargetText.Text = _isAnalogMappingMode
                ? B3L("Loc.B3.Main.Mapping.UnselectedAnalog", "未选择模拟轴")
                : B3L("Loc.B3.Main.Mapping.UnselectedDigital", "未选择物理按键");
        }

        // Do not overwrite a transient compatibility/validation banner. It carries its own
        // current interaction state and will be regenerated by its B3 owner on the next action.
        if (MappingCompatibilityBanner.Visibility != Visibility.Visible)
        {
            if (_mappingInteractionHintResolver is not null)
            {
                MappingInteractionHint.Text = _mappingInteractionHintResolver();
            }
            else
            {
                SetMappingInteractionHint(() => GetMappingInteractionHint(RearViewToggle.IsChecked == true));
            }
        }

        if (MacroEditorPanel.Visibility == Visibility.Visible &&
            _macroRecordingState == MacroRecordingSessionState.Idle)
        {
            RefreshMacroTimeline();
        }

        RefreshProfileEngineeringLocalizedPresentation();
        RefreshTiltResponseEditor();
    }

    private static string B3L(string key, string fallback) => LocalizationService.GetText(key, fallback);
    private static string B3LF(string key, FormattableString fallback) => LocalizationService.FormatText(key, fallback);
    private static string B4L(string key, string fallback) => LocalizationService.GetText(key, fallback);
    private static string B4LF(string key, FormattableString fallback) => LocalizationService.FormatText(key, fallback);
    private static string B4Detail(string? raw) => LocalizationService.UserFacingDetail(
        raw,
        "Loc.B4.RawDetail.Generic",
        "详细信息请查看诊断或日志中的原始记录。");

    private void OpenBrandLegal_Click(object sender, RoutedEventArgs e)
    {
        string target = (string)((System.Windows.Documents.Hyperlink)sender).Tag!;
        string path = target.StartsWith("https://", StringComparison.Ordinal)
            ? target : System.IO.Path.Combine(AppContext.BaseDirectory, target);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            NotificationDialog.ShowError(this, LocalizationService.GetText("Loc.Brand.OpenFailed", "无法打开文件。"), ex.Message);
        }
    }
}
