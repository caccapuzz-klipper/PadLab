// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Numerics;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using D10Motion.Core.Profiles;
using D10Motion.Protocol.Contracts;
using D10Motion.Protocol.Ipc;

namespace D10Motion.Core.P0U;

internal sealed class MotionSteeringEngine : IAsyncDisposable
{
    private const int LegacyMotionTickMilliseconds = 10;
    private const int MotionStaleCheckMilliseconds = 25;
    private const int SpecialFreshnessTimeoutMilliseconds = 200;

    private readonly WinUsbDevice _device;
    private readonly PipeRecord _ep81;
    private readonly PipeRecord? _ep83;
    private readonly ViGEmXbox360Output _output;
    private readonly MotionSteeringSession _session;
    private readonly WirelessAccelCalibration? _wirelessAccelCalibration;
    private readonly WiredAccelCalibration? _wiredAccelCalibration;
    private readonly ButtonRemapEngine _buttonRemap;
    private readonly D10ShortcutGestureDetector _shortcutGestureDetector;
    private MotionProfile _profile;
    private bool RateMode => _profile.MotionMode != MotionOutputMode.Tilt;
    private bool GyroStickMode => _profile.MotionMode == MotionOutputMode.GyroStick;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _outputGate = new();
    private readonly object _stateGate = new();
    private readonly object _motionGate = new();
    private readonly ConcurrentQueue<MotionSnapshot> _motionQueue = new();
    private readonly AutoResetEvent _motionAvailable = new(false);
    private readonly object _wirelessConfigurationGate = new();
    private readonly object _wiredHardwareCalibrationGate = new();
    private readonly Task _ep81ReaderTask;
    private readonly Task _motionSourceTask;
    private readonly Task _watchdogTask;
    private readonly Task _criticalCompletion;
    private CancellationTokenSource? _motionStop;
    private Task? _motionTask;
    private SteeringFusionEngine? _activeFusion;
    private Vector3? _angleCenter, _angleGravity;
    private (double H, double V)? _anglePose;
    private bool _angleActivationPressed;
    private int _angleMask;

    internal static (double H, double V) RelativeAngles(Vector3 gravity, Vector3 center)
    {
        static double H(Vector3 g) => Math.Atan2(g.X, Math.Sqrt(g.Y*g.Y + g.Z*g.Z)) * 180 / Math.PI;
        Vector3 transverse = new(0, center.Z, -center.Y);
        Vector3 basis = transverse.LengthSquared() > 0 ? Vector3.Normalize(transverse) : Vector3.Zero;
        return (Math.Clamp(H(gravity) - H(center), -90, 90), Math.Asin(Math.Clamp(Vector3.Dot(gravity, basis), -1f, 1f)) * 180 / Math.PI);
    }

    internal static int AngleMask(MotionAngleSettings settings, double h, double v, int previous)
    {
        int result = 0;
        for (int i = 0; i < 4; i++)
        {
            MotionAngleBinding binding = settings.Get(i);
            double angle = i switch { 0 => h, 1 => -h, 2 => -v, _ => v };
            if (binding.Kind != InputBindingKind.Disabled && ((previous & (1 << i)) != 0 ? angle > binding.Degrees - 3 : angle >= binding.Degrees))
                result |= 1 << i;
        }
        return result;
    }

    private int RefreshAngleBindingsLocked(long now)
    {
        MotionAngleSettings settings = _profile.AngleBindings;
        if (!_motionOverrideEnabled || !settings.HasOutput() || IsMacroRecordingExclusive || _anglePose is not { } pose)
        {
            _angleActivationPressed = false;
            return _angleMask = 0;
        }
        _angleActivationPressed = !settings.Hold || ActivationPressed(settings.ActivationInput,
            ActivationInputValueLocked(settings.ActivationInput, MouseValidInputsLocked(now)), settings.TriggerThresholdPercent, _angleActivationPressed);
        return _angleMask = _angleActivationPressed ? AngleMask(settings, pose.H, pose.V, _angleMask) : 0;
    }

    private void ClearAnglePoseLocked()
    {
        _angleGravity = null;
        _anglePose = null;
        _angleMask = 0;
        _angleActivationPressed = false;
    }
    private D10GamepadState _physicalState;
    private short _motionTargetLx;
    private short _motionTargetY;
    private double _gyroStickVelocityX, _gyroStickVelocityY;
    private bool _motionOverrideEnabled;
    private bool _watchdogNeutral;
    private MotionSnapshot _latestMotion;
    private bool _hasMotion;
    private long _motionSourceSequence;
    private long _lastPublishedMotionQpc;
    private long _outputSequence;
    private long _motionSequence;
    private bool _motionQueueEnabled;
    private D10SpecialButtons _specialButtons;
    private const byte SpecialRearmM = 1 << 0;
    private const byte SpecialRearmM1 = 1 << 1;
    private const byte SpecialRearmM2 = 1 << 2;
    private const byte SpecialRearmAll = SpecialRearmM | SpecialRearmM1 | SpecialRearmM2;
    private long _lastValidSpecialQpc;
    private bool _specialFreshnessExpired;
    private byte _specialRearmMask;
    private bool _staleMShortcutBlockedUntilNeutral;
    // Once an M+D-pad shortcut candidate starts, keep suppressing physical D-pad
    // until all directions are released. This closes the release-order hole where
    // M could be released first and the still-held direction would otherwise leak
    // into the game for a few reports. No delay is added to ordinary D-pad input.
    private bool _shortcutDpadSuppressedUntilNeutral;
    private bool _motionInputEnabled;
    private long _motionInputGeneration;
    private long _motionInputEnabledSinceQpc;
    private long _lastCurrentMotionInputQpc;
    private long _lastCurrentMotionInputGeneration;
    private bool _physicalRumbleActive;
    private long _motorQuietAfterQpc;
    private readonly MouseOutput _motionMouseOutput = new();
    private bool _mouseActivationPressed;
    private bool _secondaryActivationPressed;
    private bool _activationToggleOn;
    private bool _activationToggleArmed;

    // All three modes use the same physical-input permission, but keep their own settings.
    private (int Mode, int First, int Threshold, int Second, int SecondThreshold) ActivationSettings => _profile.MotionMode switch
    {
        MotionOutputMode.Tilt => (_profile.TiltActivationMode, _profile.TiltActivationInput, _profile.TiltTriggerThresholdPercent, _profile.TiltSecondaryActivationInput, _profile.TiltSecondaryTriggerThresholdPercent),
        MotionOutputMode.GyroStick => (_profile.GyroStickActivationMode, _profile.GyroStickActivationInput, _profile.GyroStickTriggerThresholdPercent, _profile.GyroStickSecondaryActivationInput, _profile.GyroStickSecondaryTriggerThresholdPercent),
        _ => (_profile.MouseActivationMode, _profile.MouseActivationInput, _profile.MouseTriggerThresholdPercent, _profile.MouseSecondaryActivationInput, _profile.MouseSecondaryTriggerThresholdPercent)
    };

    private int ActivationInputValueLocked(int input, int valid) =>
        input >= 0 && (valid & (1 << input)) != 0 ? MouseInputValueLocked(input) : -1;

    private static bool ActivationPressed(int input, int value, int threshold, bool wasPressed) =>
        value >= 0 && (input >= 16 ? MouseTriggerPressed((byte)value, threshold, wasPressed) : value != 0);

    internal bool ActivationToggleOn
    {
        get { lock (_stateGate) return _activationToggleOn; }
    }
    private bool _mouseTemporaryPressed;
    private bool _mouseOutputPermitted;
    private long _mouseResumeQpc;

    // Bits 0..15 are the existing D10InputSource values; 16/17 are raw LT/RT.
    private int MouseValidInputsLocked(long now)
    {
        int valid = IsEp81FreshForShortcut(now) ? ((1 << 14) - 1) | (3 << 16) : 0;
        if (_specialButtons.M || _staleMShortcutBlockedUntilNeutral || _shortcutDpadSuppressedUntilNeutral)
            valid &= ~0xF;
        if (_lastValidSpecialQpc > 0 && !_specialFreshnessExpired &&
            (now - _lastValidSpecialQpc) * 1000.0 / Stopwatch.Frequency <= SpecialFreshnessTimeoutMilliseconds)
        {
            if ((_specialRearmMask & SpecialRearmM1) == 0) valid |= 1 << (int)D10InputSource.M1;
            if ((_specialRearmMask & SpecialRearmM2) == 0) valid |= 1 << (int)D10InputSource.M2;
        }
        return valid;
    }

    internal static bool MouseTriggerPressed(byte raw, int percent, bool wasPressed)
    {
        int press = (255 * percent + 99) / 100;
        return wasPressed ? raw > Math.Max(0, press - 5) : raw >= press;
    }

    private int MouseInputValueLocked(int input) => input switch
    {
        16 => _physicalState.LeftTrigger,
        17 => _physicalState.RightTrigger,
        _ => ButtonRemapEngine.IsSourcePressed((D10InputSource)input, _physicalState.Buttons, _specialButtons) ? 1 : 0
    };

    private void RefreshMouseActivationLocked(long now)
    {
        bool allowed = false;
        var settings = ActivationSettings;
        if (_motionOverrideEnabled)
        {
            if (settings.Mode == 0) allowed = true;
            else
            {
                int valid = MouseValidInputsLocked(now);
                int first = ActivationInputValueLocked(settings.First, valid);
                int second = ActivationInputValueLocked(settings.Second, valid);
                _mouseActivationPressed = ActivationPressed(settings.First, first, settings.Threshold, _mouseActivationPressed);
                _secondaryActivationPressed = ActivationPressed(settings.Second, second, settings.SecondThreshold, _secondaryActivationPressed);
                bool pressed = _mouseActivationPressed || _secondaryActivationPressed;
                bool released = !pressed && first >= 0 && (settings.Second < 0 || second >= 0);
                if (settings.Mode == 3)
                {
                    if (Volatile.Read(ref _macroRecordingExclusive)) _activationToggleArmed = false;
                    else if (released) _activationToggleArmed = true;
                    else if (pressed && _activationToggleArmed)
                    {
                        _activationToggleOn = !_activationToggleOn;
                        _activationToggleArmed = false;
                    }
                    else _activationToggleArmed = false;
                    allowed = (pressed || released) && _activationToggleOn;
                }
                else allowed = settings.Mode == 1 ? pressed : released;
            }
        }
        if (_motionOverrideEnabled && RateMode && (GyroStickMode ? _profile.GyroStickTemporaryMultiplierEnabled : _profile.MouseTemporaryMultiplierEnabled))
        {
            int input = (GyroStickMode ? _profile.GyroStickTemporaryMultiplierInput : _profile.MouseTemporaryMultiplierInput);
            bool valid = (MouseValidInputsLocked(now) & (1 << input)) != 0;
            int value = MouseInputValueLocked(input);
            _mouseTemporaryPressed = valid && (input >= 16
                ? MouseTriggerPressed((byte)value, (GyroStickMode ? _profile.GyroStickTemporaryTriggerThresholdPercent : _profile.MouseTemporaryTriggerThresholdPercent), _mouseTemporaryPressed)
                : value != 0);
        }
        else _mouseTemporaryPressed = false;
        allowed = allowed && !Volatile.Read(ref _macroRecordingExclusive);
        if (allowed && !_mouseOutputPermitted)
        {
            _mouseResumeQpc = now;
            _session.LastMouseMotion = default;
        }
        _mouseOutputPermitted = allowed;
        if (GyroStickMode && !allowed) _gyroStickVelocityX = _gyroStickVelocityY = 0;
    }

    internal (int Valid, int Pressed, byte LT, byte RT, bool Permitted, double VelocityX, double VelocityY) GetMouseActivationSnapshot()
    {
        lock (_stateGate)
        {
            long now = Stopwatch.GetTimestamp();
            int valid = MouseValidInputsLocked(now), pressed = 0;
            for (int i = 0; i < 18; i++)
                if ((valid & (1 << i)) != 0 && MouseInputValueLocked(i) >= (i >= 16 ? ButtonRemapEngine.AnalogTriggerPressThreshold : 1))
                    pressed |= 1 << i;
            var settings = ActivationSettings;
            bool firstValid = (valid & (1 << settings.First)) != 0;
            bool secondValid = settings.Second >= 0 && (valid & (1 << settings.Second)) != 0;
            bool anyPressed = (firstValid && _mouseActivationPressed) || (secondValid && _secondaryActivationPressed);
            bool allReleased = !anyPressed && firstValid && (settings.Second < 0 || secondValid);
            bool permitted = _mouseOutputPermitted && !Volatile.Read(ref _macroRecordingExclusive) && (settings.Mode switch
            {
                0 => true, 1 => anyPressed, 2 => allReleased, _ => anyPressed || allReleased
            });
            return (valid, pressed, _physicalState.LeftTrigger, _physicalState.RightTrigger, permitted,
                permitted ? _session.LastMouseMotion.VelocityX : 0, permitted ? _session.LastMouseMotion.VelocityY : 0);
        }
    }
    private bool _macroRecordingExclusive;
    private readonly object _macroRecordingTransitionGate = new();
    private WirelessSchedulerConfiguration _pendingWirelessConfiguration;
    private long _wirelessConfigurationGeneration;
    private WirelessHardwareCalibrationCaptureSession? _wirelessHardwareCalibrationCapture;
    private WirelessHardwareCalibrationCaptureSession? _wiredHardwareCalibrationCapture;
    private bool _disposed;
    private ThreeDimensionalCenterCalibration? _threeDimensionalCenterCalibration;

    internal MotionSteeringEngine(
        WinUsbDevice device,
        ViGEmXbox360Output output,
        MotionSteeringSession session,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration,
        WiredAccelCalibration? wiredAccelCalibration,
        InputMappingProfile inputMapping,
        Action<D10ShortcutGesture> shortcutGestureSink,
        Action<string> log)
    {
        _device = device;
        _ep81 = device.GetEp81InputPipe();
        _ep83 = device.TryGetEp83InputPipe();
        _output = output;
        _session = session;
        _profile = profile.CloneValidated();
        _wirelessAccelCalibration = wirelessAccelCalibration;
        _wiredAccelCalibration = wiredAccelCalibration;
        _buttonRemap = new ButtonRemapEngine(inputMapping);
        _shortcutGestureDetector = new D10ShortcutGestureDetector(shortcutGestureSink);
        _motionInputEnabled = _profile.MotionInputEnabled;
        _motionInputGeneration = _motionInputEnabled ? 1 : 0;
        _motionInputEnabledSinceQpc = _motionInputEnabled ? Stopwatch.GetTimestamp() : 0;
        _wirelessConfigurationGeneration = 1;
        _pendingWirelessConfiguration = new WirelessSchedulerConfiguration(
            _profile.MotionInputEnabled,
            _profile.WirelessMotionRateHz,
            _profile.WirelessSpecialRateHz,
            _wirelessConfigurationGeneration,
            Stopwatch.GetTimestamp());
        _log = log;

        _session.LastValidEp81Qpc = 0;
        _session.LastValidEp83Qpc = 0;

        // Switch Pro HID: one report carries buttons, sticks and IMU, so a single reader feeds
        // both the EP81 (physical state) and EP83 (motion) processing paths.
        _ep81ReaderTask = Task.Factory.StartNew(
            device.IsSwitchProHid ? SwitchProReaderLoop : Ep81ReaderLoop,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        Action motionSourceLoop =
            device.IsSwitchProHid || device.IsInputOnly
                ? WaitForStopLoop
                : device.Kind == D10DeviceKind.WiredUsb
                    ? WiredEp83ReaderLoop
                    : WirelessEp0ReaderLoop;
        _motionSourceTask = Task.Factory.StartNew(
            motionSourceLoop,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        _watchdogTask = Task.Run(WatchdogLoopAsync);
        _criticalCompletion = Task.WhenAny(_ep81ReaderTask, _motionSourceTask, _watchdogTask);
    }

    internal Task CriticalCompletion => _criticalCompletion;
    internal PipeRecord Ep81 => _ep81;
    internal PipeRecord? Ep83 => _ep83;
    internal D10DeviceKind DeviceKind => _device.Kind;
    internal string MotionSourceName => _session.MotionSourceName;
    internal D10SpecialButtons SpecialButtons
    {
        get
        {
            lock (_stateGate)
            {
                return _specialButtons;
            }
        }
    }

    internal bool IsMotionOverrideEnabled
    {
        get
        {
            lock (_stateGate)
            {
                return _motionOverrideEnabled;
            }
        }
    }

    private D10GamepadState ComposeMotion(D10GamepadState mapped) => _profile.MotionMode switch
    {
        MotionOutputMode.Tilt when _mouseOutputPermitted => mapped.WithTilt(_profile, _motionTargetLx, _motionTargetY),
        MotionOutputMode.GyroStick when _mouseOutputPermitted => mapped.WithGyroStick(_profile, _gyroStickVelocityX, _gyroStickVelocityY),
        _ => mapped
    };

    internal D10GamepadState GetMotionTargets()
    {
        lock (_stateGate)
        {
            return _motionOverrideEnabled ? ComposeMotion(D10GamepadState.Neutral) : D10GamepadState.Neutral;
        }
    }

    internal (TriggerRuntimeSnapshot Left, TriggerRuntimeSnapshot Right) GetTriggerSnapshot()
    {
        lock (_stateGate) return _buttonRemap.GetTriggerSnapshot();
    }

    internal (D10GamepadState Physical, D10GamepadState Targets,
        (TriggerRuntimeSnapshot Left, TriggerRuntimeSnapshot Right) Triggers,
        (int Valid, int Pressed, byte LT, byte RT, bool Permitted, double VelocityX, double VelocityY) Activation,
        SteeringSample Sample, MouseMotionResult Mouse)
        GetLivePreviewState()
    {
        lock (_stateGate)
            return (_physicalState, GetMotionTargets(), _buttonRemap.GetTriggerSnapshot(), GetMouseActivationSnapshot(), _session.LastMotionSample, _session.LastMouseMotion);
    }

    internal D10GamepadState GetLastPhysicalState()
    {
        lock (_stateGate) return _physicalState;
    }

    internal D10GamepadState GetLastOutputState()
    {
        lock (_outputGate)
        {
            return _session.LastOutputState;
        }
    }

    internal bool IsMotionInputEnabled => Volatile.Read(ref _motionInputEnabled);
    internal long MotionInputGeneration => Volatile.Read(ref _motionInputGeneration);
    internal bool RequiresFreshThreeDimensionalCenterCalibration =>
        (_device.Kind == D10DeviceKind.WirelessV05ae || _device.Kind == D10DeviceKind.WiredUsb) &&
        _threeDimensionalCenterCalibration is null;
    internal ThreeDimensionalCenterCalibration? ThreeDimensionalCenterCalibration =>
        _threeDimensionalCenterCalibration;

    internal void RestoreThreeDimensionalCenterCalibration(
        ThreeDimensionalCenterCalibration? calibration)
    {
        _threeDimensionalCenterCalibration = calibration;
        _session.ThreeDimensionalCalibration = calibration;
    }

    internal bool HasFreshMotionForCurrentInputGeneration(int timeoutMilliseconds)
    {
        if (!IsMotionInputEnabled)
        {
            return false;
        }

        long generation = Volatile.Read(ref _motionInputGeneration);
        long enabledSinceQpc = Volatile.Read(ref _motionInputEnabledSinceQpc);
        long observedGenerationBefore = Volatile.Read(ref _lastCurrentMotionInputGeneration);
        long qpc = Volatile.Read(ref _lastCurrentMotionInputQpc);
        long observedGenerationAfter = Volatile.Read(ref _lastCurrentMotionInputGeneration);
        if (generation <= 0 ||
            qpc <= 0 ||
            qpc < enabledSinceQpc ||
            observedGenerationBefore != generation ||
            observedGenerationAfter != generation)
        {
            return false;
        }

        double ageMs =
            (Stopwatch.GetTimestamp() - qpc) *
            1000.0 /
            Stopwatch.Frequency;
        return ageMs <= timeoutMilliseconds;
    }

    private void ApplyEffectiveSpecialButtonsLocked(D10SpecialButtons buttons, long qpc)
    {
        _specialButtons = buttons;
        _session.LastSpecialButtons = buttons;
        _shortcutGestureDetector.Update(buttons, qpc);

        bool hasDirection = buttons.Up || buttons.Right || buttons.Down || buttons.Left;
        if (buttons.M && hasDirection)
        {
            _shortcutDpadSuppressedUntilNeutral = true;
        }
        else if (!hasDirection)
        {
            _shortcutDpadSuppressedUntilNeutral = false;
        }
    }

    private bool IsEp81FreshForShortcut(long nowQpc)
    {
        long lastEp81Qpc = Volatile.Read(ref _session.LastValidEp81Qpc);
        if (lastEp81Qpc <= 0)
        {
            return false;
        }

        double ageMs =
            (nowQpc - lastEp81Qpc) *
            1000.0 /
            Stopwatch.Frequency;
        return ageMs <= _profile.Ep81NeutralTimeoutMs;
    }

    private void UpdateAuthoritativeSpecialButtonsLocked(D10SpecialButtons buttons, long qpc)
    {
        RefreshMouseActivationLocked(Stopwatch.GetTimestamp());
        _lastValidSpecialQpc = qpc;
        _specialFreshnessExpired = false;

        // Shortcut input is a cross-source chord: M comes from EP83/C0-5C while
        // directions come from EP81. Never let a fresh M transition combine with a
        // stale cached D-pad direction. If EP81 is not fresh, fail closed until the
        // detector later observes full M + D-pad neutral.
        if (!IsEp81FreshForShortcut(qpc))
        {
            _shortcutGestureDetector.BlockUntilNeutral();
        }

        // A Special freshness loss makes every M-group edge unknown until the authoritative
        // source has shown that exact button released. This also covers a button that was
        // physically pressed during the stale interval: the first recovered "true" sample is
        // state recovery, not a trustworthy rising edge. Per-button bits still avoid letting a
        // stale-held M1/M2 suppress a different button after that different button has been
        // authoritatively observed neutral.
        if (!buttons.M)
        {
            _specialRearmMask = (byte)(_specialRearmMask & ~SpecialRearmM);
        }
        if (!buttons.M1)
        {
            _specialRearmMask = (byte)(_specialRearmMask & ~SpecialRearmM1);
        }
        if (!buttons.M2)
        {
            _specialRearmMask = (byte)(_specialRearmMask & ~SpecialRearmM2);
        }

        bool hasDirection = buttons.Up || buttons.Right || buttons.Down || buttons.Left;
        if (buttons.M && (_specialRearmMask & SpecialRearmM) != 0)
        {
            // M became/continued held while Special continuity was unknown. Keep the modifier
            // chord quarantined so its D-pad half cannot leak into the game, and do not let the
            // recovered held state arm a shortcut until a real M release + D-pad neutral occurs.
            _staleMShortcutBlockedUntilNeutral = true;
            _shortcutGestureDetector.BlockUntilNeutral();
        }
        TryReleaseStaleMShortcutBlockLocked(hasDirection);

        buttons = buttons with
        {
            M = buttons.M && (_specialRearmMask & SpecialRearmM) == 0,
            M1 = buttons.M1 && (_specialRearmMask & SpecialRearmM1) == 0,
            M2 = buttons.M2 && (_specialRearmMask & SpecialRearmM2) == 0
        };

        ApplyEffectiveSpecialButtonsLocked(buttons, qpc);
        RefreshMouseActivationLocked(Stopwatch.GetTimestamp());
    }

    private void TryReleaseStaleMShortcutBlockLocked(bool hasDirection)
    {
        // A stale-held M remains quarantined until the authoritative Special source has
        // actually reported M released (which clears the M re-arm bit) and EP81 has
        // independently returned all D-pad directions to neutral. Either source may be
        // the one that observes the final half of that full-neutral condition.
        if (_staleMShortcutBlockedUntilNeutral &&
            (_specialRearmMask & SpecialRearmM) == 0 &&
            !hasDirection)
        {
            _staleMShortcutBlockedUntilNeutral = false;
        }
    }

    private bool ExpireSpecialButtonsIfStaleLocked(long nowQpc)
    {
        if (_lastValidSpecialQpc <= 0 || _specialFreshnessExpired)
        {
            return false;
        }

        double staleMs =
            (nowQpc - _lastValidSpecialQpc) *
            1000.0 /
            Stopwatch.Frequency;
        if (staleMs <= SpecialFreshnessTimeoutMilliseconds)
        {
            return false;
        }

        _specialFreshnessExpired = true;
        bool mWasHeld = _specialButtons.M;

        // Freshness loss destroys edge continuity for the complete M-group, even for a button
        // whose last known state was false: it may have been pressed during the stale interval.
        // Require one authoritative false for each button before that button can produce a new
        // edge. OR, never assign, so repeated stale/recovery flaps cannot clear an older block.
        _specialRearmMask |= SpecialRearmAll;
        if (mWasHeld)
        {
            _staleMShortcutBlockedUntilNeutral = true;
            _shortcutGestureDetector.BlockUntilNeutral();
        }

        D10SpecialButtons safeButtons = _specialButtons with
        {
            M = false,
            M1 = false,
            M2 = false
        };
        ApplyEffectiveSpecialButtonsLocked(safeButtons, nowQpc);
        return true;
    }

    internal void SetPhysicalRumbleActive(bool active)
    {
        if (!active && Volatile.Read(ref _physicalRumbleActive))
            Volatile.Write(ref _motorQuietAfterQpc, Stopwatch.GetTimestamp() + Stopwatch.Frequency / 5);
        Volatile.Write(ref _physicalRumbleActive, active);
    }

    internal WirelessAccelCalibrationCaptureSnapshot BeginWirelessHardwareCalibrationCapture(Guid sessionId, double monitorCountsPerG)
    {
        if (_device.Kind != D10DeviceKind.WirelessV05ae)
            throw new InvalidOperationException("当前不是 2.4G 无线设备，不能开始三轴硬件校准。");
        if (IsMotionInputEnabled)
            throw new InvalidOperationException("开始三轴硬件校准前必须先关闭六轴。");

        lock (_wirelessConfigurationGate)
        {
            if (_wirelessHardwareCalibrationCapture is not null)
                throw new InvalidOperationException("已有三轴硬件校准会话正在进行。");
            _wirelessHardwareCalibrationCapture = new WirelessHardwareCalibrationCaptureSession(sessionId, monitorCountsPerG);
            QueueWirelessConfigurationLocked(
                motionEnabled: true,
                WirelessReportRatePolicy.FormalMotionRateHz,
                WirelessReportRatePolicy.FormalSpecialRateHz);
            _log($"Wireless hardware calibration session {sessionId} acquired formal 198/132 raw acquisition lease.");
            return _wirelessHardwareCalibrationCapture.Snapshot();
        }
    }

    internal WirelessAccelCalibrationCaptureSnapshot GetWirelessHardwareCalibrationCapture(Guid sessionId)
    {
        lock (_wirelessConfigurationGate)
        {
            WirelessHardwareCalibrationCaptureSession session = RequireWirelessHardwareCalibrationCaptureLocked(sessionId);
            return session.Snapshot();
        }
    }

    internal WirelessAccelCalibrationCaptureSnapshot CancelWirelessHardwareCalibrationCapture(Guid sessionId, string message)
    {
        lock (_wirelessConfigurationGate)
        {
            WirelessHardwareCalibrationCaptureSession session = RequireWirelessHardwareCalibrationCaptureLocked(sessionId);
            WirelessAccelCalibrationCaptureSnapshot snapshot = session.Cancel(message);
            _wirelessHardwareCalibrationCapture = null;
            QueueWirelessConfigurationLocked(
                motionEnabled: IsMotionInputEnabled,
                _profile.WirelessMotionRateHz,
                _profile.WirelessSpecialRateHz);
            _log($"Wireless hardware calibration session {sessionId} released raw acquisition lease: {message}");
            return snapshot;
        }
    }

    internal WirelessHardwareCalibrationCaptureSession.CaptureCommitData GetWirelessHardwareCalibrationCommitData(Guid sessionId)
    {
        lock (_wirelessConfigurationGate)
        {
            return RequireWirelessHardwareCalibrationCaptureLocked(sessionId).GetCommitData();
        }
    }

    internal void CompleteWirelessHardwareCalibrationCapture(Guid sessionId)
    {
        lock (_wirelessConfigurationGate)
        {
            WirelessHardwareCalibrationCaptureSession session = RequireWirelessHardwareCalibrationCaptureLocked(sessionId);
            session.MarkCompleted();
            _wirelessHardwareCalibrationCapture = null;
            QueueWirelessConfigurationLocked(
                motionEnabled: IsMotionInputEnabled,
                _profile.WirelessMotionRateHz,
                _profile.WirelessSpecialRateHz);
        }
    }

    internal bool HasWirelessHardwareCalibrationCapture
    {
        get { lock (_wirelessConfigurationGate) return _wirelessHardwareCalibrationCapture is not null; }
    }

    internal WiredAccelCalibrationCaptureSnapshot BeginWiredHardwareCalibrationCapture(
        Guid sessionId,
        double monitorScaleX,
        double monitorScaleY,
        double monitorScaleZ)
    {
        if (_device.Kind != D10DeviceKind.WiredUsb)
            throw new InvalidOperationException("当前不是有线设备，不能开始三轴硬件校准。");
        if (IsMotionInputEnabled)
            throw new InvalidOperationException("开始三轴硬件校准前必须先关闭六轴。");

        lock (_wiredHardwareCalibrationGate)
        {
            if (_wiredHardwareCalibrationCapture is not null)
                throw new InvalidOperationException("已有有线三轴硬件校准会话正在进行。");
            _wiredHardwareCalibrationCapture = new WirelessHardwareCalibrationCaptureSession(
                sessionId, monitorScaleX, monitorScaleY, monitorScaleZ);
            _log($"Wired hardware calibration session {sessionId} attached to raw EP83 calibration feed while user motion remains disabled.");
            return ToWiredSnapshot(_wiredHardwareCalibrationCapture.Snapshot());
        }
    }

    internal WiredAccelCalibrationCaptureSnapshot GetWiredHardwareCalibrationCapture(Guid sessionId)
    {
        lock (_wiredHardwareCalibrationGate)
        {
            return ToWiredSnapshot(RequireWiredHardwareCalibrationCaptureLocked(sessionId).Snapshot());
        }
    }

    internal WiredAccelCalibrationCaptureSnapshot CancelWiredHardwareCalibrationCapture(Guid sessionId, string message)
    {
        lock (_wiredHardwareCalibrationGate)
        {
            WirelessHardwareCalibrationCaptureSession session = RequireWiredHardwareCalibrationCaptureLocked(sessionId);
            WiredAccelCalibrationCaptureSnapshot snapshot = ToWiredSnapshot(session.Cancel(message));
            _wiredHardwareCalibrationCapture = null;
            _log($"Wired hardware calibration session {sessionId} detached from raw EP83 calibration feed: {message}");
            return snapshot;
        }
    }

    internal WirelessHardwareCalibrationCaptureSession.CaptureCommitData GetWiredHardwareCalibrationCommitData(Guid sessionId)
    {
        lock (_wiredHardwareCalibrationGate)
        {
            return RequireWiredHardwareCalibrationCaptureLocked(sessionId).GetCommitData();
        }
    }

    internal void CompleteWiredHardwareCalibrationCapture(Guid sessionId)
    {
        lock (_wiredHardwareCalibrationGate)
        {
            WirelessHardwareCalibrationCaptureSession session = RequireWiredHardwareCalibrationCaptureLocked(sessionId);
            session.MarkCompleted();
            _wiredHardwareCalibrationCapture = null;
        }
    }

    internal bool HasWiredHardwareCalibrationCapture
    {
        get { lock (_wiredHardwareCalibrationGate) return _wiredHardwareCalibrationCapture is not null; }
    }

    private WirelessHardwareCalibrationCaptureSession RequireWiredHardwareCalibrationCaptureLocked(Guid sessionId)
    {
        WirelessHardwareCalibrationCaptureSession? session = _wiredHardwareCalibrationCapture;
        if (session is null || session.SessionId != sessionId)
            throw new InvalidOperationException("当前 Engine 不拥有指定有线三轴硬件校准会话。");
        return session;
    }

    private static WiredAccelCalibrationCaptureSnapshot ToWiredSnapshot(WirelessAccelCalibrationCaptureSnapshot snapshot)
    {
        WiredHardwareCalibrationCaptureStage stage = snapshot.Stage switch
        {
            WirelessAccelCalibrationCaptureStage.WaitingForStability => WiredHardwareCalibrationCaptureStage.WaitingForStability,
            WirelessAccelCalibrationCaptureStage.WaitingForMovement => WiredHardwareCalibrationCaptureStage.WaitingForMovement,
            WirelessAccelCalibrationCaptureStage.ReadyToCommit => WiredHardwareCalibrationCaptureStage.ReadyToCommit,
            WirelessAccelCalibrationCaptureStage.Completed => WiredHardwareCalibrationCaptureStage.Completed,
            WirelessAccelCalibrationCaptureStage.Cancelled => WiredHardwareCalibrationCaptureStage.Cancelled,
            WirelessAccelCalibrationCaptureStage.Interrupted => WiredHardwareCalibrationCaptureStage.Interrupted,
            WirelessAccelCalibrationCaptureStage.Failed => WiredHardwareCalibrationCaptureStage.Failed,
            _ => throw new InvalidOperationException($"Unsupported wired calibration stage mapping: {snapshot.Stage}.")
        };
        return new WiredAccelCalibrationCaptureSnapshot(
            snapshot.SessionId,
            stage,
            snapshot.CurrentPoseIndex,
            snapshot.AcceptedPoseCount,
            snapshot.StabilityProgress,
            snapshot.StabilityDeviationAvailable,
            snapshot.StabilityDeviationG,
            snapshot.StabilityLimitG,
            snapshot.StabilityResetSequence,
            snapshot.LastViolationDeviationG,
            snapshot.MovementRequired,
            snapshot.Message,
            snapshot.ReadyToCommit);
    }

    private WirelessHardwareCalibrationCaptureSession RequireWirelessHardwareCalibrationCaptureLocked(Guid sessionId)
    {
        WirelessHardwareCalibrationCaptureSession? session = _wirelessHardwareCalibrationCapture;
        if (session is null || session.SessionId != sessionId)
            throw new InvalidOperationException("当前 Engine 不拥有指定三轴硬件校准会话。");
        return session;
    }

    private void QueueWirelessConfigurationLocked(bool motionEnabled, int motionRateHz, int specialRateHz)
    {
        WirelessSchedulerConfiguration current = Volatile.Read(ref _pendingWirelessConfiguration);
        if (current.MotionEnabled == motionEnabled &&
            current.MotionRateHz == motionRateHz &&
            current.SpecialRateHz == specialRateHz)
        {
            return;
        }

        long generation = checked(++_wirelessConfigurationGeneration);
        var configuration = new WirelessSchedulerConfiguration(
            motionEnabled, motionRateHz, specialRateHz, generation, Stopwatch.GetTimestamp());
        configuration.Validate();
        Volatile.Write(ref _pendingWirelessConfiguration, configuration);
    }

    internal void ConfigureMotionInput(bool enabled, int motionRateHz, int specialRateHz)
    {
        if (motionRateHz < 100 || motionRateHz > 270)
            throw new ArgumentOutOfRangeException(nameof(motionRateHz));
        if (specialRateHz < 60 || specialRateHz > 230)
            throw new ArgumentOutOfRangeException(nameof(specialRateHz));
        if (motionRateHz + specialRateHz != WirelessSchedulerConfiguration.TotalBudgetHz)
            throw new InvalidOperationException("Wireless allocation must total 330Hz.");
        if (!WirelessReportRatePolicy.IsSupportedAllocation(motionRateHz, specialRateHz))
            throw new InvalidOperationException("Unsupported wireless allocation.");

        // Reject a user-motion enable before mutating any motion-generation state. The
        // calibration session owns raw 5A acquisition while user MotionInput remains OFF;
        // a failed enable request must not leave _motionInputEnabled/generation half-changed.
        if (enabled && _device.Kind == D10DeviceKind.WirelessV05ae)
        {
            lock (_wirelessConfigurationGate)
            {
                if (_wirelessHardwareCalibrationCapture is not null)
                    throw new InvalidOperationException("三轴硬件校准正在进行中；完成或取消后才能启用六轴。");
            }
        }
        if (enabled && _device.Kind == D10DeviceKind.WiredUsb)
        {
            lock (_wiredHardwareCalibrationGate)
            {
                if (_wiredHardwareCalibrationCapture is not null)
                    throw new InvalidOperationException("三轴硬件校准正在进行中；完成或取消后才能启用六轴。");
            }
        }

        bool previousEnabled = Volatile.Read(ref _motionInputEnabled);
        if (previousEnabled != enabled)
        {
            long generation = checked(Interlocked.Increment(ref _motionInputGeneration));
            long transitionQpc = Stopwatch.GetTimestamp();
            Volatile.Write(ref _motionInputEnabledSinceQpc, enabled ? transitionQpc : 0);
            Volatile.Write(ref _lastCurrentMotionInputQpc, 0);
            Volatile.Write(ref _lastCurrentMotionInputGeneration, 0);
            Volatile.Write(ref _motionInputEnabled, enabled);
            lock (_motionGate)
            {
                _latestMotion = default;
                _hasMotion = false;
            }
            ClearMotionQueue();
            _log(enabled
                ? $"Motion input generation {generation} enabled; waiting for a post-enable motion sample."
                : $"Motion input generation {generation} disabled; prior motion samples invalidated.");
        }
        else
        {
            Volatile.Write(ref _motionInputEnabled, enabled);
        }

        if (_device.Kind != D10DeviceKind.WirelessV05ae)
        {
            _log(enabled
                ? "Motion input enabled for wired IF2/EP83."
                : "Motion input disabled for wired IF2/EP83.");
            return;
        }

        lock (_wirelessConfigurationGate)
        {
            bool captureNeedsMotion = _wirelessHardwareCalibrationCapture?.AcquisitionRequired == true;
            bool schedulerMotionEnabled = enabled || captureNeedsMotion;
            int schedulerMotionRate = captureNeedsMotion ? WirelessReportRatePolicy.FormalMotionRateHz : motionRateHz;
            int schedulerSpecialRate = captureNeedsMotion ? WirelessReportRatePolicy.FormalSpecialRateHz : specialRateHz;
            QueueWirelessConfigurationLocked(schedulerMotionEnabled, schedulerMotionRate, schedulerSpecialRate);
        }

        _log(enabled
            ? $"Queued wireless user-motion allocation: {motionRateHz}Hz motion + {specialRateHz}Hz M-group."
            : _wirelessHardwareCalibrationCapture?.AcquisitionRequired == true
                ? "User motion remains disabled; hardware calibration owns the formal 198/132 raw acquisition lease."
                : "Queued wireless allocation: user motion disabled; C0/5C takes all 330Hz slots.");
    }

    internal void UpdateProfile(MotionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (_motionTask is { IsCompleted: false })
        {
            throw new InvalidOperationException(
                "Cannot change the motion profile while the motion loop is running.");
        }

        _profile = profile.CloneValidated();
        _session.UpdateDiagnosticProfileContext(_profile);
    }

    internal bool IsMacroRecordingExclusive =>
        Volatile.Read(ref _macroRecordingExclusive) || _buttonRemap.IsMacroRecording;

    internal void UpdateInputMapping(InputMappingProfile inputMapping)
    {
        ArgumentNullException.ThrowIfNull(inputMapping);
        _buttonRemap.UpdateProfile(inputMapping);
        _log("Input mapping updated live; sticks/triggers and AME motion state were not reconfigured.");
    }

    internal MacroRecordingSnapshot StartMacroRecording()
    {
        lock (_macroRecordingTransitionGate)
        {
            MacroRecordingSnapshot existing = _buttonRemap.GetMacroRecordingSnapshot();
            if (existing.Active)
            {
                // A second Pipe/GUI must not tear down the Exclusive flag of the session that
                // already owns recording. Preserve fail-closed Neutral output and reject reentry.
                Volatile.Write(ref _macroRecordingExclusive, true);
                throw new InvalidOperationException("宏录制已经在进行中。");
            }

            bool remapperRecordingStarted = false;
            Volatile.Write(ref _macroRecordingExclusive, true);
            lock (_stateGate) { ClearAnglePoseLocked(); RefreshMouseActivationLocked(Stopwatch.GetTimestamp()); }
            try
            {
                MacroRecordingSnapshot snapshot = _buttonRemap.StartMacroRecording();
                remapperRecordingStarted = true;
                // Recording is exclusive: capture physical state internally, but immediately silence
                // ViGEm. The submit path re-checks this flag under _outputGate, so an EP81 report that
                // was already being processed cannot leak a stale physical state after recording starts.
                lock (_outputGate)
                {
                    _output.Submit(D10GamepadState.Neutral);
                    _session.LastOutputState = D10GamepadState.Neutral;
                    _watchdogNeutral = false;
                }
                return snapshot;
            }
            catch
            {
                // Starting the remapper is itself a side effect. If the subsequent Neutral submit
                // fails, roll that side effect back before exposing Start failure to the caller;
                // otherwise the raw remapper can remain in recording bypass while Exclusive is false.
                if (remapperRecordingStarted)
                {
                    try { _buttonRemap.StopMacroRecording(); } catch { }
                }
                Volatile.Write(ref _macroRecordingExclusive, false);
                throw;
            }
        }
    }

    internal MacroRecordingSnapshot GetMacroRecordingSnapshot() => _buttonRemap.GetMacroRecordingSnapshot();

    internal MacroRecordingSnapshot StopMacroRecording(long expectedStartedQpc)
    {
        lock (_macroRecordingTransitionGate)
        {
            MacroRecordingSnapshot current = _buttonRemap.GetMacroRecordingSnapshot();
            if (expectedStartedQpc <= 0 || current.StartedQpc != expectedStartedQpc)
            {
                throw new InvalidOperationException("宏录制会话身份不匹配，拒绝停止其他会话。");
            }

            try
            {
                return current.Active ? _buttonRemap.StopMacroRecording() : current;
            }
            finally
            {
                // Only the owner generation that matched above may release Exclusive. A stale
                // Pipe/finally can therefore never neutralize or stop a later recording session.
                Volatile.Write(ref _macroRecordingExclusive, false);
            }
        }
    }

    internal async Task<CalibrationResult> CalibrateAsync(
        Action<double, int>? progress,
        CancellationToken token)
    {
        if (!IsMotionInputEnabled)
            throw new InvalidOperationException("六轴尚未启用，无法开始标定。");

        DisableMotionOverride(
            "Calibration started; ordinary mapped input remains active.",
            countFallback: false);

        var accumulator = new CalibrationAccumulator();
        var threeDimensionalAccumulator = new ThreeDimensionalCalibrationAccumulator();
        var watch = Stopwatch.StartNew();
        var noSampleWatch = Stopwatch.StartNew();
        long lastSequence = 0;
        long expectedInputGeneration = MotionInputGeneration;
        long nextTick = 0;

        while (watch.Elapsed.TotalSeconds < _profile.CenterCalibrationSeconds)
        {
            token.ThrowIfCancellationRequested();
            if (TryGetLatestMotion(out MotionSnapshot snapshot) &&
                snapshot.MotionInputGeneration == expectedInputGeneration &&
                snapshot.Sequence != lastSequence)
            {
                lastSequence = snapshot.Sequence;
                noSampleWatch.Restart();
                AccelObservation accel =
                    AccelObservationInterpreter.GetAccelObservation(snapshot.Axes, _profile, _device.Kind, _wirelessAccelCalibration, _wiredAccelCalibration);
                if (accel.MagnitudeG >= _profile.AccelMagnitudeMinG &&
                    accel.MagnitudeG <= _profile.AccelMagnitudeMaxG)
                {
                    accumulator.Add(accel.AngleDegrees, snapshot.Axes.Gz);
                    threeDimensionalAccumulator.Add(accel, snapshot.Axes);
                }
            }
            else if (noSampleWatch.ElapsedMilliseconds > 2000)
            {
                throw new InvalidOperationException(
                    "No usable motion sample arrived during calibration for more than 2 seconds.");
            }

            progress?.Invoke(
                Math.Clamp(
                    watch.Elapsed.TotalSeconds / _profile.CenterCalibrationSeconds,
                    0.0,
                    1.0),
                accumulator.SampleCount);

            nextTick += LegacyMotionTickMilliseconds;
            int remaining =
                checked((int)Math.Max(0, nextTick - watch.ElapsedMilliseconds));
            if (remaining > 0)
            {
                await Task.Delay(remaining, token).ConfigureAwait(false);
            }
            else if (
                watch.ElapsedMilliseconds - nextTick >
                LegacyMotionTickMilliseconds)
            {
                nextTick = watch.ElapsedMilliseconds;
            }
        }

        progress?.Invoke(1.0, accumulator.SampleCount);
        CalibrationResult result = accumulator.Complete();
        _threeDimensionalCenterCalibration = threeDimensionalAccumulator.CompleteThreeDimensional();
        _session.ThreeDimensionalCalibration = _threeDimensionalCenterCalibration;
        ThreeDimensionalCenterCalibration calibration3D = _threeDimensionalCenterCalibration.Value;
        _log(
            $"S4.2 full 3D center calibration ({_device.Kind}): " +
            $"GX={calibration3D.GyroBiasGx:F3}, GY={calibration3D.GyroBiasGy:F3}, GZ={calibration3D.GyroBiasGz:F3}, " +
            $"RefG=({calibration3D.ReferenceAccelXG:F6},{calibration3D.ReferenceAccelYG:F6},{calibration3D.ReferenceAccelZG:F6}), " +
            $"Samples={calibration3D.SampleCount}.");
        _session.Calibration = result;
        return result;
    }

    internal Vector3? ControlCenter
    {
        get { lock (_stateGate) return _motionOverrideEnabled ? (_activeFusion?.ControlCenter ?? _angleCenter) : null; }
    }

    internal void RecenterMotion()
    {
        lock (_stateGate)
        {
            if (!_motionOverrideEnabled || (_activeFusion is null && (!_profile.AngleBindings.HasOutput() || !_angleGravity.HasValue)))
                throw new InvalidOperationException("Motion is not running or has no valid grip pose.");
            Vector3 center;
            if (_activeFusion is not null)
            {
                center = _activeFusion.Recenter();
                _motionTargetLx = 0;
                _motionTargetY = 0;
                _session.LastMotionSample = default;
            }
            else { center = _angleGravity!.Value; _angleCenter = center; }
            _anglePose = (0, 0);
            _angleMask = 0;
            _buttonRemap.StopAngleMacros(false);
            _session.UpdateDiagnosticControlCenter(center);
            _log($"Motion recentered: ({center.X:F6},{center.Y:F6},{center.Z:F6}).");
        }
    }

    internal void EnableMotion(CalibrationResult calibration, Vector3? restoredCenter = null, bool toggleOn = false)
    {
        if (_motionTask is { IsCompleted: false })
        {
            throw new InvalidOperationException("Motion loop is already running.");
        }

        ThreeDimensionalCenterCalibration? threeDimensionalCalibration = null;
        if (_device.Kind is D10DeviceKind.WirelessV05ae or D10DeviceKind.WiredUsb)
        {
            threeDimensionalCalibration = _threeDimensionalCenterCalibration
                ?? throw new InvalidOperationException(
                    "S4.2 full-3D fusion requires a usable three-dimensional center in the current runtime session before enabling motion.");
        }

        MouseMotionMath? mouse = RateMode
            ? new MouseMotionMath(_device.Kind == D10DeviceKind.WirelessV05ae, _profile, threeDimensionalCalibration!.Value)
            : null;
        SteeringFusionEngine? fusion = mouse is not null ? null : threeDimensionalCalibration is { } calibration3D
            ? new SteeringFusionEngine(_profile, calibration3D)
            : new SteeringFusionEngine(_profile);
        fusion?.Reset();
        Vector3? angleCenter = null;
        if ((fusion is not null || _profile.AngleBindings.HasOutput()) && threeDimensionalCalibration.HasValue)
        {
            if (!TryGetLatestMotion(out MotionSnapshot grip) || grip.MotionInputGeneration != MotionInputGeneration ||
                (Stopwatch.GetTimestamp() - grip.QpcTicks) * 1000.0 / Stopwatch.Frequency > _profile.Ep83MotionFallbackTimeoutMs ||
                !HasFreshMotionForCurrentInputGeneration(_profile.Ep83MotionFallbackTimeoutMs))
                throw new InvalidOperationException("No current motion sample for grip center.");
            AccelObservation observation = AccelObservationInterpreter.GetAccelObservation(
                grip.Axes, _profile, _device.Kind, _wirelessAccelCalibration, _wiredAccelCalibration);
            if (!double.IsFinite(observation.MagnitudeG) || observation.MagnitudeG < _profile.AccelMagnitudeMinG ||
                observation.MagnitudeG > _profile.AccelMagnitudeMaxG)
                throw new InvalidOperationException("Hold the controller naturally and enable motion again.");
            Vector3 gripGravity = new((float)observation.AxG, (float)observation.AyG, (float)observation.AzG);
            if (fusion is not null)
            {
                fusion.InitializeGrip(gripGravity, restoredCenter);
                _session.UpdateDiagnosticControlCenter(fusion.ControlCenter);
            }
            else
            {
                if (_device.Kind == D10DeviceKind.WirelessV05ae)
                    gripGravity = new Vector3(gripGravity.X, -gripGravity.Z, gripGravity.Y);
                angleCenter = restoredCenter ?? Vector3.Normalize(gripGravity);
                _session.UpdateDiagnosticControlCenter(angleCenter);
            }
        }
        _motionStop?.Dispose();
        _motionStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        lock (_stateGate)
        {
            _motionTargetLx = 0;
            _motionTargetY = 0;
            _gyroStickVelocityX = _gyroStickVelocityY = 0;
            _session.LastMotionSample = default;
            _session.LastMouseMotion = default;
            _activeFusion = fusion;
            _angleCenter = angleCenter;
            ClearAnglePoseLocked();
            _motionOverrideEnabled = true;
            _session.MotionOverrideEnabled = true;
            _mouseTemporaryPressed = _mouseActivationPressed = _secondaryActivationPressed = _mouseOutputPermitted = false;
            _activationToggleOn = toggleOn;
            _activationToggleArmed = false;
            _mouseResumeQpc = 0;
            RefreshMouseActivationLocked(Stopwatch.GetTimestamp());
        }

        // P0.8: both transports consume every new motion sample through the same FIFO/event path.
        // Wired IF2/EP83 no longer falls back to legacy 10 ms latest-only polling.
        ClearMotionQueue();
        ResetMotionConsumerDiagnostics();
        _motionAvailable.Reset();
        Volatile.Write(ref _motionQueueEnabled, true);
        _log(_device.Kind == D10DeviceKind.WiredUsb
            ? "PadLab wired motion fusion enabled: IF2/EP83 FIFO + direct sample event wakeup; legacy 10ms latest-only polling is bypassed."
            : "PadLab wireless motion fusion enabled: C0/5A FIFO + direct sample event wakeup.");

        CancellationToken motionToken = _motionStop.Token;
        _motionTask = Task.Factory.StartNew(
            () => EventDrivenMotionLoop(calibration, threeDimensionalCalibration, fusion, mouse, motionToken),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    internal async Task DisableMotionAsync(
        string reason = "Motion override stopped.")
    {
        CancellationTokenSource? motionStop = _motionStop;
        Task? motionTask = _motionTask;
        _motionStop = null;
        _motionTask = null;

        Volatile.Write(ref _motionQueueEnabled, false);
        motionStop?.Cancel();
        if (RateMode)
            DisableMotionOverride(reason, countFallback: false);
        _motionAvailable.Set();
        if (motionTask is not null)
        {
            try
            {
                await motionTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        motionStop?.Dispose();
        ClearMotionQueue();
        if (!RateMode)
            DisableMotionOverride(reason, countFallback: false);
    }

    private void Ep81ReaderLoop()
    {
        byte[] buffer =
            new byte[Math.Max(D10Ep81Parser.ReportLength, (int)_ep81.MaximumPacketSize)];
        var failureBreaker = new UsbSessionFailureCircuitBreaker();

        while (!_stop.IsCancellationRequested)
        {
            bool ok = NativeMethods.WinUsb_ReadPipe(
                _ep81.InterfaceHandle,
                _ep81.PipeId,
                buffer,
                checked((uint)buffer.Length),
                out uint transferred,
                IntPtr.Zero);

            long inputQpc = Stopwatch.GetTimestamp();
            if (!ok)
            {
                int error = Marshal.GetLastWin32Error();
                if (_stop.IsCancellationRequested ||
                    error == NativeMethods.ERROR_OPERATION_ABORTED)
                {
                    break;
                }

                if (error == NativeMethods.ERROR_SEM_TIMEOUT)
                {
                    Interlocked.Increment(ref _session.Ep81ReadTimeouts);
                    if (failureBreaker.RegisterFailure(error, timeout: true, out _))
                    {
                        _session.RecordError(error, "EP81 sustained timeout breaker opened; recycling WinUSB session.");
                        break;
                    }
                    continue;
                }

                Interlocked.Increment(ref _session.Ep81ReadErrors);
                _session.RecordError(
                    error,
                    "EP81: " + NativeMethods.ErrorMessage(error));
                NeutralizeFromFailure();

                bool recycle = failureBreaker.RegisterFailure(error, timeout: false, out bool firstFailure);
                if (firstFailure)
                {
                    TryResetPipeAfterFailure(_ep81, "EP81");
                }
                if (recycle)
                {
                    _session.RecordError(error, "EP81 sustained transfer-error breaker opened; recycling WinUSB session.");
                    break;
                }

                Thread.Sleep(10);
                continue;
            }

            failureBreaker.Reset();

            if (transferred == 0)
            {
                continue;
            }

            Interlocked.Increment(ref _session.Ep81Reports);
            if (!D10Ep81Parser.TryParse(
                    buffer.AsSpan(0, checked((int)transferred)),
                    out D10GamepadState physical,
                    out string? parseError))
            {
                Interlocked.Increment(ref _session.InvalidEp81Reports);
                if (Interlocked.Read(ref _session.InvalidEp81Reports) <= 20)
                {
                    _session.RecordError(
                        0,
                        parseError ?? "Invalid EP81 report.");
                }

                continue;
            }

            ProcessPhysicalReport(physical, inputQpc);
        }
    }

    // Shared EP81 processing: physical state -> mapping/macros/motion compose -> ViGEm.
    private void ProcessPhysicalReport(D10GamepadState physical, long inputQpc)
    {
        Interlocked.Increment(ref _session.ValidEp81Reports);

        D10GamepadState outputState;
        bool motionEnabled;
        D10GamepadState motionTargets;
        int angleMask;
        lock (_stateGate)
        {
            // Publish the parsed EP81 state and its freshness timestamp as one state-gate
            // generation. A Special update must never observe a fresh EP81 timestamp while
            // still seeing the previous cached D-pad state.
            RefreshMouseActivationLocked(Stopwatch.GetTimestamp());
            _physicalState = physical;
            Volatile.Write(ref _session.LastValidEp81Qpc, inputQpc);
            bool physicalHasDirection =
                (physical.Buttons & 0x000F) != 0;
            TryReleaseStaleMShortcutBlockLocked(physicalHasDirection);
            // B1-01 is specifically the case where EP81 remains healthy while the
            // independent Special source stalls. Expire before consuming the cached
            // M/M1/M2 state so this safety path does not depend on the separately-known
            // watchdog worker supervision debt (B1-05).
            _ = ExpireSpecialButtonsIfStaleLocked(inputQpc);
            ApplyEffectiveSpecialButtonsLocked(_specialButtons.WithDirections(physical.Buttons), inputQpc);
            _session.LastPhysicalState = physical;
            motionEnabled = _motionOverrideEnabled;
            // M is a driver-level modifier for Profile/motion shortcuts. Suppress
            // D-pad before the normal mapping/macro engine while M is held, and keep
            // suppression latched until directions return neutral if M is released first.
            bool suppressShortcutDpad =
                _specialButtons.M ||
                _staleMShortcutBlockedUntilNeutral ||
                _shortcutDpadSuppressedUntilNeutral;
            ushort shortcutMask = suppressShortcutDpad ? (ushort)0x000F : (ushort)0x0000;
            D10GamepadState mappingInput = shortcutMask == 0
                ? physical
                : physical with { Buttons = (ushort)(physical.Buttons & ~shortcutMask) };
            RefreshMouseActivationLocked(Stopwatch.GetTimestamp());
            motionTargets = motionEnabled ? ComposeMotion(D10GamepadState.Neutral) : D10GamepadState.Neutral;
            if (motionEnabled && _profile.MouseMotionMode && (_profile.MouseHorizontalEnabled || _profile.MouseVerticalEnabled) && _mouseOutputPermitted && !IsMacroRecordingExclusive)
                mappingInput = mappingInput.MaskPhysicalSticks(_profile.MouseStickMask);
            angleMask = RefreshAngleBindingsLocked(inputQpc);
            D10GamepadState mapped = _buttonRemap.Process(
                mappingInput, _specialButtons, inputQpc, _anglePose.HasValue ? _profile.AngleBindings : null, angleMask, _angleActivationPressed);
            bool macroRecording = Volatile.Read(ref _macroRecordingExclusive);
            outputState = macroRecording
                ? D10GamepadState.Neutral
                : motionEnabled
                    ? ComposeMotion(mapped)
                    : mapped;
        }

        // Mirror every valid physical EP81 report into ViGEm. Deduplicating unchanged
        // states made continuous stick movement look fast while held buttons/triggers could
        // appear to update only at the consumer's own polling cadence.
        lock (_outputGate)
        {
            if (Volatile.Read(ref _macroRecordingExclusive))
            {
                outputState = D10GamepadState.Neutral;
            }
            _output.Submit(outputState);
            _session.LastOutputState = outputState;
            _watchdogNeutral = false;
        }

        long submittedQpc = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref _session.OutputSubmissions);
        double processingUs =
            (submittedQpc - inputQpc) *
            1_000_000.0 /
            Stopwatch.Frequency;
        double elapsedMs =
            (submittedQpc - _session.StartedQpc) *
            1000.0 /
            Stopwatch.Frequency;

        _session.RecordOutput(new OutputChangeRecord(
            Interlocked.Increment(ref _outputSequence),
            inputQpc,
            elapsedMs,
            physical,
            outputState,
            motionEnabled,
            motionTargets.LeftThumbX,
            motionTargets.LeftThumbY,
            motionTargets.RightThumbX,
            motionTargets.RightThumbY,
            processingUs) { AngleBindingMask = angleMask });
    }

    private void WaitForStopLoop()
    {
        _stop.Token.WaitHandle.WaitOne();
    }

    private void SwitchProReaderLoop()
    {
        SwitchProHidTransport transport = _device.SwitchPro;
        byte[] buffer = new byte[400];
        var failureBreaker = new UsbSessionFailureCircuitBreaker();
        long previousMotionQpc = 0;
        string batteryRoot = D10Motion.Protocol.Ipc.D10DeviceScope.DataRoot;
        int lastBatteryByte = -1;
        long lastBatteryWriteQpc = 0;

        try
        {
        while (!_stop.IsCancellationRequested)
        {
            int length;
            try
            {
                length = transport.ReadReport(buffer, 1000);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                if (_stop.IsCancellationRequested)
                {
                    break;
                }

                Interlocked.Increment(ref _session.Ep81ReadErrors);
                _session.RecordError(0, "Switch Pro HID read failed: " + ex.Message);
                NeutralizeFromFailure();
                break;
            }

            long qpc = Stopwatch.GetTimestamp();
            if (length == 0)
            {
                Interlocked.Increment(ref _session.Ep81ReadTimeouts);
                if (failureBreaker.RegisterFailure(NativeMethods.ERROR_SEM_TIMEOUT, timeout: true, out _))
                {
                    _session.RecordError(NativeMethods.ERROR_SEM_TIMEOUT, "Switch Pro HID sustained timeout breaker opened; recycling session.");
                    break;
                }

                continue;
            }

            failureBreaker.Reset();
            if (buffer[0] != SwitchProReportParser.FullReportId)
            {
                // Subcommand replies (0x21) and other report types carry no input state here.
                continue;
            }

            Interlocked.Increment(ref _session.Ep81Reports);
            Interlocked.Increment(ref _session.Ep83Reports);

            // Byte 2, high nibble: battery level (8 full, 6 medium, 4 low, 2 critical, 0 empty);
            // its lowest bit is set while charging. Published on change and every 5 s.
            if (length > 2)
            {
                int batteryByte = buffer[2] >> 4;
                if (batteryByte != lastBatteryByte ||
                    Stopwatch.GetElapsedTime(lastBatteryWriteQpc, qpc) > TimeSpan.FromSeconds(5))
                {
                    lastBatteryByte = batteryByte;
                    lastBatteryWriteQpc = qpc;
                    D10Motion.Protocol.Ipc.BatteryStatusStore.Write(
                        batteryRoot,
                        (D10Motion.Protocol.Ipc.BatteryLevel)(batteryByte & 0x0E),
                        (batteryByte & 0x01) != 0);
                }
            }

            long readMotionInputGeneration = MotionInputGeneration;
            var accelModel = new SwitchProReportParser.AccelModel(
                _profile.AccelOffsetX, _profile.AccelOffsetY, _profile.AccelOffsetZ,
                _profile.AccelScaleX, _profile.AccelScaleY, _profile.AccelScaleZ);
            if (!SwitchProReportParser.TryParse(
                    buffer.AsSpan(0, length),
                    transport.LeftStick,
                    transport.RightStick,
                    accelModel,
                    out D10GamepadState physical,
                    out MotionAxes axes,
                    out _,
                    out string? parseError))
            {
                Interlocked.Increment(ref _session.InvalidEp81Reports);
                if (Interlocked.Read(ref _session.InvalidEp81Reports) <= 20)
                {
                    _session.RecordError(0, parseError ?? "Invalid Switch Pro report.");
                }

                continue;
            }

            ProcessPhysicalReport(physical, qpc);

            // Keep motion timestamps strictly increasing for the consumers' interval checks.
            if (qpc <= previousMotionQpc)
            {
                qpc = previousMotionQpc + 1;
            }

            previousMotionQpc = qpc;
            ProcessWiredMotionSample(axes, qpc, readMotionInputGeneration);
        }
        }
        finally
        {
            // A disconnected controller must not keep showing its last battery level.
            D10Motion.Protocol.Ipc.BatteryStatusStore.Clear(batteryRoot);
        }
    }

    private void WiredEp83ReaderLoop()
    {
        PipeRecord ep83 = _ep83 ?? throw new InvalidOperationException(
            "Wired backend selected without IF2/EP83.");

        byte[] buffer =
            new byte[Math.Max(
                D10Ep83Parser.ExpectedReportLength,
                (int)ep83.MaximumPacketSize)];
        var failureBreaker = new UsbSessionFailureCircuitBreaker();

        while (!_stop.IsCancellationRequested)
        {
            long readMotionInputGeneration = MotionInputGeneration;
            bool ok = NativeMethods.WinUsb_ReadPipe(
                ep83.InterfaceHandle,
                ep83.PipeId,
                buffer,
                checked((uint)buffer.Length),
                out uint transferred,
                IntPtr.Zero);

            long qpc = Stopwatch.GetTimestamp();
            if (!ok)
            {
                int error = Marshal.GetLastWin32Error();
                if (_stop.IsCancellationRequested ||
                    error == NativeMethods.ERROR_OPERATION_ABORTED)
                {
                    break;
                }

                if (error == NativeMethods.ERROR_SEM_TIMEOUT)
                {
                    Interlocked.Increment(ref _session.Ep83ReadTimeouts);
                    if (failureBreaker.RegisterFailure(error, timeout: true, out _))
                    {
                        _session.RecordError(error, "EP83 sustained timeout breaker opened; recycling WinUSB session.");
                        break;
                    }
                    continue;
                }

                Interlocked.Increment(ref _session.Ep83ReadErrors);
                _session.RecordError(
                    error,
                    "EP83: " + NativeMethods.ErrorMessage(error));

                bool recycle = failureBreaker.RegisterFailure(error, timeout: false, out bool firstFailure);
                if (firstFailure)
                {
                    TryResetPipeAfterFailure(ep83, "EP83");
                }
                if (recycle)
                {
                    _session.RecordError(error, "EP83 sustained transfer-error breaker opened; recycling WinUSB session.");
                    break;
                }

                Thread.Sleep(10);
                continue;
            }

            failureBreaker.Reset();

            if (transferred == 0)
            {
                continue;
            }

            Interlocked.Increment(ref _session.Ep83Reports);
            if (D10Ep83Parser.IsCompositeRevisionReport(buffer.AsSpan(0, checked((int)transferred))))
            {
                // 11C0:5506 D10 revision: EP83 carries no IMU data and M/M1/M2 are not reported
                // over USB, so keep special-button freshness alive with a neutral state.
                lock (_stateGate)
                {
                    UpdateAuthoritativeSpecialButtonsLocked(
                        D10SpecialButtons.Neutral.WithDirections(_physicalState.Buttons),
                        qpc);
                }

                continue;
            }

            if (!D10Ep83Parser.TryParse(
                    buffer.AsSpan(0, checked((int)transferred)),
                    out MotionAxes axes,
                    out string? parseError))
            {
                Interlocked.Increment(ref _session.InvalidEp83Reports);
                if (Interlocked.Read(ref _session.InvalidEp83Reports) <= 20)
                {
                    _session.RecordError(
                        0,
                        parseError ?? "Invalid EP83 report.");
                }

                continue;
            }

            ProcessWiredMotionSample(axes, qpc, readMotionInputGeneration);
        }
    }

    // Shared wired motion processing: special buttons, hardware-calibration capture, motion publish.
    private void ProcessWiredMotionSample(MotionAxes axes, long qpc, long readMotionInputGeneration)
    {
        lock (_stateGate)
        {
            UpdateAuthoritativeSpecialButtonsLocked(axes.Buttons.WithDirections(_physicalState.Buttons), qpc);
        }

        lock (_wiredHardwareCalibrationGate)
        {
            _wiredHardwareCalibrationCapture?.AddSample(qpc, axes);
        }

        if (IsMotionInputEnabled)
        {
            PublishMotionSample(qpc, axes, 0, readMotionInputGeneration);
        }
    }

    private void WirelessEp0ReaderLoop()
    {
        bool rollingInitialized = false;
        byte previousRolling = 0;
        int skippedBeforeRequest = 0;
        var allocator = new WirelessWeightedSlotAllocator();
        WirelessSchedulerConfiguration? activeConfiguration = null;
        var failureBreaker = new UsbSessionFailureCircuitBreaker();

        HighResolutionSlotTimer slotTimer;
        try
        {
            slotTimer = HighResolutionSlotTimer.Create();
            _session.WirelessTimerType = slotTimer.TimerType;
            Volatile.Write(ref _session.WirelessTimerCreationError, 0);
        }
        catch (Win32Exception ex)
        {
            _session.WirelessTimerType = "Unavailable";
            Volatile.Write(ref _session.WirelessTimerCreationError, ex.NativeErrorCode);
            _session.RecordError(ex.NativeErrorCode, ex.Message);
            throw;
        }

        using (slotTimer)
        {
            long epochQpc = Stopwatch.GetTimestamp();
            long slotIndex = 1;

            _log(
                "Wireless EP0 scheduler started: high-resolution waitable timer, " +
                "absolute 330Hz QPC slots, weighted 5A/5C allocation, no debt replay.");

            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    long scheduledQpc = WirelessSlotClock.GetScheduledQpc(
                        epochQpc,
                        slotIndex,
                        Stopwatch.Frequency);
                    long nowQpc = Stopwatch.GetTimestamp();

                    // A target that was already missed before waiting is historical work.
                    // Advance both slot phase and weighted allocation, but never issue its USB request.
                    while (scheduledQpc <= nowQpc && !_stop.IsCancellationRequested)
                    {
                        ApplyPendingConfigurationForSlot(scheduledQpc);
                        WirelessRequestType skippedType = allocator.NextRequest();
                        Interlocked.Increment(ref _session.WirelessSkippedSlots);
                        if (skippedType == WirelessRequestType.Motion5A)
                        {
                            Interlocked.Increment(ref _session.WirelessSkipped5ASlots);
                        }
                        else
                        {
                            Interlocked.Increment(ref _session.WirelessSkipped5CSlots);
                        }

                        skippedBeforeRequest++;
                        slotIndex++;
                        scheduledQpc = WirelessSlotClock.GetScheduledQpc(
                            epochQpc,
                            slotIndex,
                            Stopwatch.Frequency);
                        nowQpc = Stopwatch.GetTimestamp();
                    }

                    if (_stop.IsCancellationRequested)
                    {
                        break;
                    }

                    slotTimer.WaitUntilQpc(scheduledQpc, _stop.Token);
                    ApplyPendingConfigurationForSlot(scheduledQpc);
                    WirelessRequestType requestType = allocator.NextRequest();
                    long currentSlotIndex = slotIndex++;
                    int skippedForThisRequest = skippedBeforeRequest;
                    skippedBeforeRequest = 0;
                    long requestAttemptSequence =
                        Interlocked.Increment(ref _session.WirelessExecutedSlots);
                    long requestStartQpc = Stopwatch.GetTimestamp();
                    long requestCompleteQpc;

                    if (requestType == WirelessRequestType.Motion5A)
                    {
                        long requestMotionInputGeneration = MotionInputGeneration;
                        byte[] report = _device.ReadVendorControl(
                            0x5A,
                            D10WirelessParser.MotionLength);
                        requestCompleteQpc = Stopwatch.GetTimestamp();
                        Interlocked.Increment(ref _session.C05AReports);
                        Interlocked.Increment(ref _session.Ep83Reports);

                        D10SpecialButtons buttons;
                        lock (_stateGate)
                        {
                            buttons = _specialButtons;
                        }

                        if (!D10WirelessParser.TryParseMotion(
                                report,
                                buttons,
                                out MotionAxes axes,
                                out string? parseError))
                        {
                            Interlocked.Increment(ref _session.InvalidEp83Reports);
                            if (Interlocked.Read(ref _session.InvalidEp83Reports) <= 20)
                            {
                                _session.RecordError(0, parseError ?? "Invalid C0/5A report.");
                            }
                        }
                        else
                        {
                            PublishMotionSample(
                                requestCompleteQpc,
                                axes,
                                activeConfiguration?.Generation ?? 0,
                                requestMotionInputGeneration);
                        }
                    }
                    else
                    {
                        byte[] report = _device.ReadVendorControl(
                            0x5C,
                            D10WirelessParser.RfMirrorLength);
                        requestCompleteQpc = Stopwatch.GetTimestamp();
                        Interlocked.Increment(ref _session.C05CReports);

                        D10SpecialButtons previous;
                        lock (_stateGate)
                        {
                            previous = _specialButtons;
                        }

                        if (!D10WirelessParser.TryParseRfMirror(
                                report,
                                previous,
                                out D10SpecialButtons buttons,
                                out byte rollingCounter,
                                out string? parseError))
                        {
                            Interlocked.Increment(ref _session.InvalidC05CReports);
                            if (Interlocked.Read(ref _session.InvalidC05CReports) <= 20)
                            {
                                _session.RecordError(0, parseError ?? "Invalid C0/5C report.");
                            }
                        }
                        else
                        {
                            lock (_stateGate)
                            {
                                UpdateAuthoritativeSpecialButtonsLocked(buttons.WithDirections(_physicalState.Buttons), requestCompleteQpc);
                            }

                            Volatile.Write(ref _session.LastWirelessRollingCounter, rollingCounter);
                            if (rollingInitialized)
                            {
                                int delta = (rollingCounter - previousRolling) & 0xFF;
                                Interlocked.Add(ref _session.WirelessRollingDeltaTotal, delta);
                            }
                            else
                            {
                                rollingInitialized = true;
                            }

                            previousRolling = rollingCounter;
                        }
                    }

                    _session.RecordWirelessSlot(new WirelessSlotRecord(
                        requestAttemptSequence,
                        currentSlotIndex,
                        scheduledQpc,
                        requestStartQpc,
                        requestCompleteQpc,
                        requestType,
                        skippedForThisRequest,
                        allocator.Generation,
                        allocator.MotionRateHz,
                        allocator.SpecialRateHz));
                    failureBreaker.Reset();
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                {
                    break;
                }
                catch (WinUsbTransferException ex)
                {
                    Interlocked.Increment(ref _session.WirelessFailedRequestSlots);
                    if (_stop.IsCancellationRequested ||
                        ex.ErrorCode == NativeMethods.ERROR_OPERATION_ABORTED)
                    {
                        break;
                    }

                    if (ex.ErrorCode == NativeMethods.ERROR_SEM_TIMEOUT)
                    {
                        Interlocked.Increment(ref _session.Ep83ReadTimeouts);
                        if (failureBreaker.RegisterFailure(ex.ErrorCode, timeout: true, out _))
                        {
                            _session.RecordError(
                                ex.ErrorCode,
                                "Wireless EP0 sustained timeout breaker opened; recycling WinUSB session.");
                            break;
                        }
                        continue;
                    }

                    Interlocked.Increment(ref _session.Ep83ReadErrors);
                    _session.RecordError(ex.ErrorCode, ex.Message);
                    if (failureBreaker.RegisterFailure(ex.ErrorCode, timeout: false, out _))
                    {
                        _session.RecordError(
                            ex.ErrorCode,
                            "Wireless EP0 sustained transfer-error breaker opened; recycling WinUSB session.");
                        break;
                    }

                    Thread.Sleep(3);
                }
                catch (IOException ex)
                {
                    Interlocked.Increment(ref _session.WirelessFailedRequestSlots);
                    if (_stop.IsCancellationRequested)
                    {
                        break;
                    }

                    Interlocked.Increment(ref _session.Ep83ReadErrors);
                    int error = Marshal.GetHRForException(ex);
                    _session.RecordError(error, ex.Message);
                    if (failureBreaker.RegisterFailure(error, timeout: false, out _))
                    {
                        _session.RecordError(
                            error,
                            "Wireless EP0 sustained I/O breaker opened; recycling WinUSB session.");
                        break;
                    }
                    Thread.Sleep(3);
                }
            }
        }

        void ApplyPendingConfigurationForSlot(long scheduledQpc)
        {
            WirelessSchedulerConfiguration pending =
                Volatile.Read(ref _pendingWirelessConfiguration);
            if (pending.RequestedQpc > scheduledQpc ||
                pending.Generation <= allocator.Generation)
            {
                return;
            }

            if (!allocator.ApplyConfiguration(pending))
            {
                return;
            }

            activeConfiguration = pending;
            Volatile.Write(ref _session.WirelessConfigurationGeneration, pending.Generation);
            Volatile.Write(ref _session.WirelessMotionTargetHz, pending.MotionRateHz);
            Volatile.Write(ref _session.WirelessSpecialTargetHz, pending.SpecialRateHz);
            Interlocked.Increment(ref _session.WirelessConfigurationChanges);
            _log(pending.MotionEnabled
                ? $"Applied wireless allocation generation {pending.Generation} at slot boundary: " +
                  $"{pending.MotionRateHz}/{pending.SpecialRateHz}Hz."
                : $"Applied wireless allocation generation {pending.Generation} at slot boundary: 0/330Hz active requests.");
        }
    }

    private void PublishMotionSample(
        long qpc,
        MotionAxes axes,
        long timingGeneration,
        long sourceMotionInputGeneration)
    {
        Interlocked.Increment(ref _session.ValidEp83Reports);
        Volatile.Write(ref _session.LastValidEp83Qpc, qpc);
        long sequence = Interlocked.Increment(ref _motionSourceSequence);
        long previousQpc = Interlocked.Exchange(ref _lastPublishedMotionQpc, qpc);
        double sourceIntervalUs = previousQpc <= 0 || qpc <= previousQpc
            ? 0.0
            : (qpc - previousQpc) * 1_000_000.0 / Stopwatch.Frequency;
        double elapsedMs =
            (qpc - _session.StartedQpc) * 1000.0 / Stopwatch.Frequency;
        _session.RecordMotionSource(new MotionSourceRecord(
            sequence,
            qpc,
            elapsedMs,
            sourceIntervalUs,
            timingGeneration,
            axes));

        bool releaseCalibrationAcquisition = false;
        lock (_wirelessConfigurationGate)
        {
            if (_wirelessHardwareCalibrationCapture is { } capture)
            {
                bool requiredBefore = capture.AcquisitionRequired;
                capture.AddSample(qpc, axes);
                releaseCalibrationAcquisition = requiredBefore && !capture.AcquisitionRequired;
                if (releaseCalibrationAcquisition)
                {
                    QueueWirelessConfigurationLocked(
                        motionEnabled: IsMotionInputEnabled,
                        _profile.WirelessMotionRateHz,
                        _profile.WirelessSpecialRateHz);
                }
            }
        }

        long motionInputGeneration = 0;
        if (Volatile.Read(ref _motionInputEnabled))
        {
            long enabledSinceQpc = Volatile.Read(ref _motionInputEnabledSinceQpc);
            long currentGeneration = Volatile.Read(ref _motionInputGeneration);
            if (enabledSinceQpc > 0 &&
                qpc >= enabledSinceQpc &&
                currentGeneration > 0 &&
                sourceMotionInputGeneration == currentGeneration)
            {
                motionInputGeneration = currentGeneration;
                // The USB read/request generation was captured before I/O began. Together with
                // the post-enable QPC cutoff, this prevents an in-flight read from an older
                // enable generation from being relabeled as a current-generation sample.
                // Publish QPC first and generation last so readiness readers can validate the pair.
                Volatile.Write(ref _lastCurrentMotionInputQpc, qpc);
                Volatile.Write(ref _lastCurrentMotionInputGeneration, currentGeneration);
            }
        }

        var snapshot = new MotionSnapshot(
            sequence,
            qpc,
            axes,
            timingGeneration,
            motionInputGeneration);
        lock (_motionGate)
        {
            _latestMotion = snapshot;
            _hasMotion = true;
        }

        if (Volatile.Read(ref _motionQueueEnabled))
        {
            _motionQueue.Enqueue(snapshot);
            long depth = Interlocked.Increment(ref _session.MotionConsumerQueueDepth);
            UpdateMaximum(ref _session.MotionConsumerQueueHighWatermark, depth);
            _motionAvailable.Set();
        }
    }

    private void EventDrivenMotionLoop(
        CalibrationResult calibration,
        ThreeDimensionalCenterCalibration? threeDimensionalCalibration,
        SteeringFusionEngine? fusion,
        MouseMotionMath? mouse,
        CancellationToken motionToken)
    {
        long expectedInputGeneration = MotionInputGeneration;
        long lastSequence = 0;
        long lastSourceQpc = 0;
        long lastConsumerQpc = 0;
        long lastTimingGeneration = 0;
        bool hasPreviousGyroTuple = false;
        short previousGx = 0;
        short previousGy = 0;
        short previousGz = 0;
        WaitHandle[] waitHandles =
        {
            _motionAvailable,
            motionToken.WaitHandle,
            _stop.Token.WaitHandle
        };

        try
        {
            while (!_stop.IsCancellationRequested &&
                   !motionToken.IsCancellationRequested)
            {
                int waitResult = WaitHandle.WaitAny(
                    waitHandles,
                    MotionStaleCheckMilliseconds);
                if (waitResult is 1 or 2)
                {
                    break;
                }

                if (waitResult == 0)
                {
                    Interlocked.Increment(ref _session.MotionConsumerQueueWakeups);
                }

                int batchSize = 0;
                while ((mouse is null || !motionToken.IsCancellationRequested) &&
                       _motionQueue.TryDequeue(out MotionSnapshot snapshot))
                {
                    long depth = Interlocked.Decrement(ref _session.MotionConsumerQueueDepth);
                    if (depth < 0)
                    {
                        Interlocked.Exchange(ref _session.MotionConsumerQueueDepth, 0);
                    }

                    if (snapshot.MotionInputGeneration != expectedInputGeneration)
                    {
                        continue;
                    }

                    batchSize++;
                    _ = ConsumeMotionSnapshot(
                        snapshot,
                        calibration,
                        threeDimensionalCalibration,
                        fusion,
                        mouse,
                        ref lastSequence,
                        ref lastSourceQpc,
                        ref lastConsumerQpc,
                        ref lastTimingGeneration,
                        ref hasPreviousGyroTuple,
                        ref previousGx,
                        ref previousGy,
                        ref previousGz);
                }

                if (batchSize > 0)
                {
                    Interlocked.Increment(ref _session.MotionConsumerQueueBatches);
                    UpdateMaximum(ref _session.MotionConsumerQueueMaxBatchSize, batchSize);
                }

                long lastMotion = Volatile.Read(ref _lastCurrentMotionInputQpc);
                double staleMs = lastMotion <= 0
                    ? double.PositiveInfinity
                    : (Stopwatch.GetTimestamp() - lastMotion) *
                      1000.0 /
                      Stopwatch.Frequency;
                if (staleMs > _profile.Ep83MotionFallbackTimeoutMs)
                {
                    DisableMotionOverride(
                        $"{MotionSourceName} stale for {staleMs:F1} ms; restored mapped stick input.",
                        countFallback: true);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _session.RecordError(0, $"PadLab event-driven fusion failed: {ex}");
            DisableMotionOverride(
                "PadLab event-driven fusion stopped after an internal error; restored mapped stick input.",
                countFallback: true);
        }
        finally
        {
            Volatile.Write(ref _motionQueueEnabled, false);
            ClearMotionQueue();
        }
    }

    private bool ConsumeMotionSnapshot(
        MotionSnapshot snapshot,
        CalibrationResult calibration,
        ThreeDimensionalCenterCalibration? threeDimensionalCalibration,
        SteeringFusionEngine? fusion,
        MouseMotionMath? mouse,
        ref long lastSequence,
        ref long lastSourceQpc,
        ref long lastConsumerQpc,
        ref long lastTimingGeneration,
        ref bool hasPreviousGyroTuple,
        ref short previousGx,
        ref short previousGy,
        ref short previousGz)
    {
        long sourceSequenceGap = lastSequence == 0
            ? 1
            : Math.Max(1, snapshot.Sequence - lastSequence);
        long overwrittenSourceSamples = Math.Max(0, sourceSequenceGap - 1);
        lastSequence = snapshot.Sequence;
        if (overwrittenSourceSamples > 0)
        {
            Interlocked.Add(
                ref _session.MotionSourceSamplesOverwrittenBeforeFusion,
                overwrittenSourceSamples);
        }
        Volatile.Write(ref _session.LastMotionSourceSequenceGap, sourceSequenceGap);

        if (snapshot.TimingGeneration > 0 &&
            snapshot.TimingGeneration != lastTimingGeneration)
        {
            lastTimingGeneration = snapshot.TimingGeneration;
            mouse?.ResetOutputInterval();
            lock (_stateGate)
            {
                ClearAnglePoseLocked();
                _buttonRemap.StopAngleMacros(true);
            }
            if (GyroStickMode) lock (_stateGate) { _gyroStickVelocityX = _gyroStickVelocityY = 0; }
            lastSourceQpc = snapshot.QpcTicks;
            hasPreviousGyroTuple = true;
            previousGx = snapshot.Axes.Gx;
            previousGy = snapshot.Axes.Gy;
            previousGz = snapshot.Axes.Gz;
            Volatile.Write(ref _session.LastMotionGenerationBaselineSequence, snapshot.Sequence);
            return false;
        }

        double dt =
            lastSourceQpc == 0 ||
            snapshot.QpcTicks <= lastSourceQpc
                ? 0.010
                : (snapshot.QpcTicks - lastSourceQpc) /
                  (double)Stopwatch.Frequency;
        lastSourceQpc = snapshot.QpcTicks;

        long consumerQpc;
        double consumerIntervalUs;

        AccelObservation accel =
            AccelObservationInterpreter.GetAccelObservation(
                snapshot.Axes,
                _profile,
                _device.Kind,
                _wirelessAccelCalibration,
                _wiredAccelCalibration);
        if (mouse is not null)
        {
            lock (_stateGate)
            {
                if (!_motionOverrideEnabled || Volatile.Read(ref _macroRecordingExclusive))
                {
                    mouse.ResetOutputInterval();
                    ClearAnglePoseLocked();
                    return false;
                }
                long now = Stopwatch.GetTimestamp();
                bool motorWindow = Volatile.Read(ref _physicalRumbleActive) ||
                    snapshot.QpcTicks < Volatile.Read(ref _motorQuietAfterQpc);
                RefreshMouseActivationLocked(now);
                mouse.TemporaryMultiplier = _mouseTemporaryPressed ? (GyroStickMode ? _profile.GyroStickTemporaryMultiplier : _profile.MouseTemporaryMultiplier) : 1;
                MouseMotionResult result = mouse.Step(snapshot.Axes, accel, snapshot.QpcTicks, motorWindow,
                    _mouseOutputPermitted, ActivationSettings.Mode == 0 ? 0 : _mouseResumeQpc);
                if (_profile.AngleBindings.HasOutput() && result.GravityValid && _angleCenter is { } center)
                {
                    _angleGravity = new Vector3((float)result.Gravity.X, (float)result.Gravity.Y, (float)result.Gravity.Z);
                    _anglePose = RelativeAngles(_angleGravity.Value, center);
                }
                else
                {
                    if (_anglePose.HasValue) _buttonRemap.StopAngleMacros(true);
                    ClearAnglePoseLocked();
                }
                var activation = ActivationSettings;
                int valid = MouseValidInputsLocked(now);
                result.ActivationInputValue = activation.Mode != 0 ? ActivationInputValueLocked(activation.First, valid) : -1;
                // Same output lock as macro recording's neutral commit, no independent mouse worker.
                lock (_outputGate)
                {
                    if (Volatile.Read(ref _macroRecordingExclusive))
                    {
                        mouse.ResetOutputInterval();
                        ClearAnglePoseLocked();
                        return false;
                    }
                    if (GyroStickMode)
                    {
                        _gyroStickVelocityX = result.StickVelocityX;
                        _gyroStickVelocityY = result.StickVelocityY;
                        // The target is calculated here; the EP81 path submits the actual controller report.
                    }
                    else result.OutputAccepted = result.OutputPermitted && _motionMouseOutput.MoveRelative(result.DX, result.DY);
                }
                double intervalUs = lastConsumerQpc <= 0 ? 0 : (now - lastConsumerQpc) * 1_000_000.0 / Stopwatch.Frequency;
                lastConsumerQpc = now;
                double sourceAgeUs = (now - snapshot.QpcTicks) * 1_000_000.0 / Stopwatch.Frequency;
                Volatile.Write(ref _session.LastMotionConsumerSourceAgeMicroseconds, (long)Math.Round(sourceAgeUs));
                Volatile.Write(ref _session.LastMotionConsumerIntervalMicroseconds, (long)Math.Round(intervalUs));
                Interlocked.Increment(ref _session.MotionUpdates);
                _session.LastMouseMotion = result;
                _session.RecordMotion(new MotionRecord(Interlocked.Increment(ref _motionSequence), snapshot.Sequence,
                    sourceSequenceGap, overwrittenSourceSamples, snapshot.TimingGeneration, snapshot.QpcTicks, now,
                    (now - _session.StartedQpc) * 1000.0 / Stopwatch.Frequency, sourceAgeUs, intervalUs,
                    snapshot.Axes, default) { Mouse = result, AngleH = _anglePose?.H, AngleV = _anglePose?.V, SecondaryActivationInputValue = activation.Mode != 0 ? ActivationInputValueLocked(activation.Second, valid) : -1 });
                if (!GyroStickMode && result.OutputPermitted && !result.OutputAccepted) throw new InvalidOperationException("鼠标体感发送失败，已停止六轴输出。");
            }
            return true;
        }
        double accelAngle =
            accel.AngleDegrees - calibration.CenterAngleDegrees;
        double gyroRate =
            (snapshot.Axes.Gz - calibration.GyroBiasGz) /
            _profile.GyroCountsPerDps;
        double gyroXRate = double.NaN;
        double gyroYRate = double.NaN;
        if (threeDimensionalCalibration is { } calibration3D)
        {
            gyroXRate =
                (snapshot.Axes.Gx - calibration3D.GyroBiasGx) /
                _profile.GyroCountsPerDps;
            gyroYRate =
                (snapshot.Axes.Gy - calibration3D.GyroBiasGy) /
                _profile.GyroCountsPerDps;
        }

        // FreshnessGuard1 formal baseline: 5A may transport the same Gyro XYZ register
        // snapshot more than once. Exact tuple equality is NOT treated as proof that
        // the sensor failed to sample; it is used only to deny a short-window
        // "second independent frame" confirmation inside GyroTrajectoryGate.
        bool independentGyroEvidence =
            !hasPreviousGyroTuple ||
            snapshot.Axes.Gx != previousGx ||
            snapshot.Axes.Gy != previousGy ||
            snapshot.Axes.Gz != previousGz;
        hasPreviousGyroTuple = true;
        previousGx = snapshot.Axes.Gx;
        previousGy = snapshot.Axes.Gy;
        previousGz = snapshot.Axes.Gz;

        // Keep the experiment isolated to the wireless path. Wired behavior remains
        // byte-for-byte equivalent at the decision point.
        bool freshnessGuardEnabled = _device.Kind == D10DeviceKind.WirelessV05ae;

        // P0.8 algorithm policy:
        // - Wireless: proven P1b periodic cancellation + motion-aware 8 ms detector only while
        //   the physical motors are actually non-zero.
        // - Wired: never enable the wireless 18-45 Hz cancellation path; keep only the same
        //   motion-aware fast detector to reduce P0.7a dynamic delay while retaining the original
        //   25 ms VibrationGuard detector at rest.
        bool rumbleActive = Volatile.Read(ref _physicalRumbleActive);
        bool wireless = _device.Kind == D10DeviceKind.WirelessV05ae;
        bool motorCancellationActive = wireless && rumbleActive;
        bool motionAwareFastDetectorEnabled = wireless ? rumbleActive : true;
        fusion!.SetExperimentalMotorCancellationActive(motorCancellationActive);
        fusion.SetExperimentalFastVibrationDetectorActive(motionAwareFastDetectorEnabled);

        SteeringSample sample;
        lock (_stateGate)
        {
            consumerQpc = Stopwatch.GetTimestamp();
            RefreshMouseActivationLocked(consumerQpc);
            consumerIntervalUs = lastConsumerQpc <= 0 || consumerQpc <= lastConsumerQpc
                ? 0.0
                : (consumerQpc - lastConsumerQpc) * 1_000_000.0 / Stopwatch.Frequency;
            lastConsumerQpc = consumerQpc;
            sample = fusion.Update(
                accelAngle,
                accel.MagnitudeG,
                gyroRate,
                dt,
                independentGyroEvidence,
                freshnessGuardEnabled,
                accel.AxG,
                accel.AyG,
                accel.AzG,
                gyroXRate,
                gyroYRate);
            short target =
                checked((short)Math.Clamp(
                    sample.TargetLx,
                    short.MinValue,
                    short.MaxValue));

            _motionTargetLx = target;
            _motionTargetY = (short)sample.TargetY;
            _session.LastMotionSample = sample;
            if (_motionOverrideEnabled && _profile.AngleBindings.HasOutput() && !IsMacroRecordingExclusive)
                _anglePose = (sample.FilteredAngleDegrees, sample.VerticalAngleDegrees);
            else ClearAnglePoseLocked();

            // Commit the record before recenter can close and prune its interpretation interval.
            long now = Stopwatch.GetTimestamp();
            double elapsedMs =
                (now - _session.StartedQpc) *
                1000.0 /
                Stopwatch.Frequency;
            double sourceAgeUs =
                (now - snapshot.QpcTicks) *
                1_000_000.0 /
                Stopwatch.Frequency;
            Volatile.Write(
                ref _session.LastMotionConsumerSourceAgeMicroseconds,
                checked((long)Math.Round(sourceAgeUs)));
            Volatile.Write(
                ref _session.LastMotionConsumerIntervalMicroseconds,
                checked((long)Math.Round(consumerIntervalUs)));
            Interlocked.Increment(ref _session.MotionUpdates);
            _session.RecordMotion(new MotionRecord(
                Interlocked.Increment(ref _motionSequence),
                snapshot.Sequence,
                sourceSequenceGap,
                overwrittenSourceSamples,
                snapshot.TimingGeneration,
                snapshot.QpcTicks,
                consumerQpc,
                elapsedMs,
                sourceAgeUs,
                consumerIntervalUs,
                snapshot.Axes,
                sample) { AngleH = _anglePose?.H, AngleV = _anglePose?.V, MotionOutputPermitted = _mouseOutputPermitted,
                    ActivationInputValue = ActivationSettings.Mode != 0 ? ActivationInputValueLocked(ActivationSettings.First, MouseValidInputsLocked(now)) : -1,
                    SecondaryActivationInputValue = ActivationSettings.Mode != 0 ? ActivationInputValueLocked(ActivationSettings.Second, MouseValidInputsLocked(now)) : -1 });
        }
        return true;
    }

    private void ClearMotionQueue()
    {
        while (_motionQueue.TryDequeue(out _))
        {
        }

        Interlocked.Exchange(ref _session.MotionConsumerQueueDepth, 0);
    }

    private void ResetMotionConsumerDiagnostics()
    {
        Interlocked.Exchange(ref _session.MotionSourceSamplesOverwrittenBeforeFusion, 0);
        Volatile.Write(ref _session.LastMotionSourceSequenceGap, 0);
        Volatile.Write(ref _session.LastMotionGenerationBaselineSequence, 0);
        Volatile.Write(ref _session.LastMotionConsumerSourceAgeMicroseconds, 0);
        Volatile.Write(ref _session.LastMotionConsumerIntervalMicroseconds, 0);
        Interlocked.Exchange(ref _session.MotionConsumerQueueDepth, 0);
        Interlocked.Exchange(ref _session.MotionConsumerQueueHighWatermark, 0);
        Interlocked.Exchange(ref _session.MotionConsumerQueueWakeups, 0);
        Interlocked.Exchange(ref _session.MotionConsumerQueueBatches, 0);
        Interlocked.Exchange(ref _session.MotionConsumerQueueMaxBatchSize, 0);
    }

    private static void UpdateMaximum(ref long target, long candidate)
    {
        long observed;
        do
        {
            observed = Interlocked.Read(ref target);
            if (candidate <= observed)
            {
                return;
            }
        } while (Interlocked.CompareExchange(ref target, candidate, observed) != observed);
    }

    private bool TryGetLatestMotion(out MotionSnapshot snapshot)
    {
        lock (_motionGate)
        {
            snapshot = _latestMotion;
            return _hasMotion;
        }
    }

    private void DisableMotionOverride(
        string reason,
        bool countFallback)
    {
        bool changed;
        lock (_stateGate)
        {
            changed = _motionOverrideEnabled;
            _motionOverrideEnabled = false;
            _angleCenter = null;
            ClearAnglePoseLocked();
            _buttonRemap.StopAngleMacros(false);
            _mouseTemporaryPressed = _mouseActivationPressed = _secondaryActivationPressed = _mouseOutputPermitted = false;
            _activationToggleOn = _activationToggleArmed = false;
            _motionTargetLx = 0;
            _motionTargetY = 0;
            _gyroStickVelocityX = _gyroStickVelocityY = 0;
            _session.MotionOverrideEnabled = false;
            _session.LastMouseMotion = default;
            if (changed)
            {
                _activeFusion = null;
                _session.UpdateDiagnosticControlCenter(null);
            }
        }

        if (changed || !countFallback)
        {
            _log(reason);
        }

        if (changed && countFallback)
        {
            Interlocked.Increment(ref _session.MotionFallbacks);
        }
    }

    private async Task WatchdogLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(10, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            long last =
                Volatile.Read(ref _session.LastValidEp81Qpc);
            double elapsedMs =
                (Stopwatch.GetTimestamp() - last) *
                1000.0 /
                Stopwatch.Frequency;
            if (elapsedMs <= _profile.Ep81NeutralTimeoutMs ||
                _watchdogNeutral)
            {
                continue;
            }

            ResetRemapperForRuntimeSafetyUnlessRecording();
            lock (_outputGate)
            {
                if (!_watchdogNeutral)
                {
                    _output.Neutralize();
                    _session.LastOutputState = D10GamepadState.Neutral;
                    _watchdogNeutral = true;
                    Interlocked.Increment(
                        ref _session.WatchdogNeutralizations);
                    Interlocked.Increment(
                        ref _session.OutputSubmissions);
                }
            }
        }
    }

    private void NeutralizeFromFailure()
    {
        ResetRemapperForRuntimeSafetyUnlessRecording();
        lock (_outputGate)
        {
            if (_watchdogNeutral)
            {
                return;
            }

            _output.Neutralize();
            _session.LastOutputState = D10GamepadState.Neutral;
            _watchdogNeutral = true;
            Interlocked.Increment(
                ref _session.WatchdogNeutralizations);
            Interlocked.Increment(
                ref _session.OutputSubmissions);
        }
    }

    private void TryResetPipeAfterFailure(PipeRecord pipe, string source)
    {
        try
        {
            if (!_device.TryResetPipe(pipe, out int resetError))
            {
                _session.RecordError(
                    resetError,
                    $"{source} WinUsb_ResetPipe failed: {NativeMethods.ErrorMessage(resetError)}");
            }
        }
        catch (Exception ex)
        {
            if (!_stop.IsCancellationRequested)
            {
                _session.RecordError(
                    Marshal.GetHRForException(ex),
                    $"{source} WinUsb_ResetPipe threw: {ex.Message}");
            }
        }
    }


    private void ResetRemapperForRuntimeSafetyUnlessRecording()
    {
        // Watchdog/read-error neutralization may happen while the Engine remains alive.
        // Destroying ButtonRemap recording state there would orphan the Pipe/StartedQpc owner
        // while _macroRecordingExclusive remained asserted. Serialize with Start/Stop and preserve
        // the active recording session; ViGEm is neutralized separately by the caller.
        lock (_macroRecordingTransitionGate)
        {
            if (Volatile.Read(ref _macroRecordingExclusive) || _buttonRemap.IsMacroRecording)
            {
                return;
            }

            lock (_stateGate) { _angleMask = 0; _angleActivationPressed = false; }
            _buttonRemap.ResetForRuntimeSafetyRecovery();
        }
    }

    internal async Task StopAsync()
    {
        Volatile.Write(ref _motionInputEnabled, false);

        if (_stop.IsCancellationRequested)
        {
            return;
        }

        await DisableMotionAsync().ConfigureAwait(false);
        lock (_macroRecordingTransitionGate)
        {
            _buttonRemap.Reset();
            Volatile.Write(ref _macroRecordingExclusive, false);
        }
        _stop.Cancel();
        _device.AbortPipe(_ep81);
        if (_ep83 is not null)
        {
            _device.AbortPipe(_ep83);
        }

        _device.CancelAllIo();
        var tasks = new List<Task>
        {
            _ep81ReaderTask,
            _motionSourceTask,
            _watchdogTask
        };

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        NeutralizeFromFailure();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _buttonRemap.Dispose();
        _motionAvailable.Dispose();
        _stop.Dispose();
    }

    private sealed class UsbSessionFailureCircuitBreaker
    {
        private const int TimeoutFailureThreshold = 3;
        private const int MinimumSustainedFailureCount = 3;
        private const int HardFailureCountLimit = 128;
        private const double SustainedFailureMilliseconds = 250.0;
        private int _consecutiveFailures;
        private long _firstFailureQpc;

        internal bool RegisterFailure(int errorCode, bool timeout, out bool firstFailure)
        {
            long now = Stopwatch.GetTimestamp();
            firstFailure = _consecutiveFailures == 0;
            if (firstFailure)
            {
                _firstFailureQpc = now;
            }
            _consecutiveFailures++;

            if (errorCode is NativeMethods.ERROR_DEVICE_NOT_CONNECTED or NativeMethods.ERROR_INVALID_HANDLE)
            {
                return true;
            }

            if (timeout)
            {
                return _consecutiveFailures >= TimeoutFailureThreshold;
            }

            double elapsedMilliseconds =
                (now - _firstFailureQpc) * 1000.0 / Stopwatch.Frequency;
            return _consecutiveFailures >= HardFailureCountLimit ||
                   (_consecutiveFailures >= MinimumSustainedFailureCount &&
                    elapsedMilliseconds >= SustainedFailureMilliseconds);
        }

        internal void Reset()
        {
            _consecutiveFailures = 0;
            _firstFailureQpc = 0;
        }
    }
}
