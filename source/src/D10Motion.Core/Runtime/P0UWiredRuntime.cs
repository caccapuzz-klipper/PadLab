// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Numerics;
using System.Text.Json;
using System.Diagnostics;
using D10Motion.Core.Infrastructure;
using D10Motion.Core.P0U;
using D10Motion.Core.Profiles;
using D10Motion.Protocol.Contracts;
using D10Motion.Protocol.Ipc;

namespace D10Motion.Core.Runtime;

public sealed record CalibrationPersistenceMutationSnapshot(
    bool WasWirelessDevice,
    string DeviceIdentity,
    MotionProfile Profile,
    CalibrationResult? PreviousCalibration,
    ThreeDimensionalCenterCalibration? PreviousThreeDimensionalCalibration);

public sealed record MotionRuntimeTransitionSnapshot(
    MotionProfile Profile,
    bool MotionInputEnabled,
    bool MotionOverrideEnabled,
    bool MotionWasEnabled,
    CalibrationResult SessionCalibration,
    ThreeDimensionalCenterCalibration? SessionThreeDimensionalCalibration,
    CalibrationResult? PersistedCalibration,
    bool HadDevice,
    bool WasWirelessDevice,
    string? CalibrationDeviceIdentity,
    string? CalibrationScopeToken,
    long CalibrationPersistenceGeneration,
    CalibrationPersistenceMutationSnapshot? CalibrationPersistenceMutation,
    double CalibrationProgress,
    int CalibrationSamples,
    Vector3? ControlCenter,
    bool ActivationToggleOn);

/// <summary>
/// P0U-6A unified wired/2.4G user-mode runtime.
/// Keeps ordinary input passthrough and rumble alive whenever the D10 is present,
/// while motion steering remains an explicit calibrated overlay controlled by the GUI.
/// </summary>
public sealed class P0UWiredRuntime : IAsyncDisposable, IDisposable
{
    private readonly object _stateGate = new();
    private readonly object _calibrationGate = new();
    private readonly object _diagnosticIoGate = new();
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly LogService _log;
    private readonly MotionCalibrationRepository _calibrations;
    private readonly WirelessAccelCalibrationRepository _wirelessAccelCalibrations;
    private readonly WiredAccelCalibrationRepository _wiredAccelCalibrations;
    private readonly CancellationTokenSource _lifetime = new();

    private Task? _connectionLoopTask;
    private ViGEmXbox360Output? _virtualOutput;
    private WinUsbDevice? _device;
    private MotionSteeringEngine? _engine;
    private D10RumbleBridge? _rumble;
    private readonly MotionSteeringSession _session;
    private MotionProfile _profile = MotionProfile.CreateDefault();
    private InputMappingProfile _inputMapping = InputMappingProfile.CreateDefault();
    private RuntimeSnapshot _snapshot = new()
    {
        State = MotionRuntimeState.Disconnected,
        DriverMode = "WinUSB",
        LastError = null
    };

    private bool _initialized;
    private bool _disposed;
    private bool _calibrating;
    private bool _motionWasEnabled;
    private double _calibrationProgress;
    private int _calibrationSamples;
    private string? _lastError;
    private RuntimeBlockingReason _blockingReason;
    private DateTimeOffset _connectionStartedAt;
    private const int MaxPendingDiagnosticCaptures = 4;
    private int _diagnosticCaptureActive;
    private long _diagnosticCaptureCount;
    private string? _lastDiagnosticTrigger;
    private string? _lastDiagnosticExport;
    private string? _lastDiagnosticError;
    private long _diagnosticOperationSequence;
    private long _lastDiagnosticStatusSequence;
    private readonly object _diagnosticStatusGate = new();
    private Task? _diagnosticCaptureTask;
    private Task? _feedbackExportTask;
    private bool _diagnosticIoClosing;
    private CalibrationResult? _wiredCalibration;
    private CalibrationResult? _wirelessCalibration;
    private string? _wiredCalibrationScopeToken;
    private string? _wirelessCalibrationScopeToken;
    private WirelessAccelCalibration? _wirelessAccelCalibration;
    private WiredAccelCalibration? _wiredAccelCalibration;
    private bool _wirelessHardwareCalibrationPendingRestart;
    private Guid? _wirelessHardwareCalibrationPendingAuthorityId;
    private WirelessHardwareCalibrationOrigin _wirelessHardwareCalibrationPendingOrigin;
    private DateTimeOffset? _wirelessHardwareCalibrationPendingCalibratedAt;
    private string? _wirelessAccelCalibrationBlockedReason;
    private string? _wirelessS4CalibrationBlockedReason;
    private bool _wiredHardwareCalibrationPendingRestart;
    private Guid? _wiredHardwareCalibrationPendingAuthorityId;
    private WiredHardwareCalibrationOrigin _wiredHardwareCalibrationPendingOrigin;
    private DateTimeOffset? _wiredHardwareCalibrationPendingCalibratedAt;
    private string? _wiredAccelCalibrationBlockedReason;
    private string? _wiredS4CalibrationBlockedReason;
    private long _calibrationPersistenceGeneration;
    private CalibrationPersistenceMutationSnapshot? _lastCalibrationPersistenceMutation;
    private long _shortcutGestureSequence;
    private int _lastShortcutGestureMode;
    private int _lastShortcutGestureDirection;

    public P0UWiredRuntime(LogService log)
    {
        _log = log;
        _session = new MotionSteeringSession(
            log.SessionStartedAtUtc,
            log.SessionId,
            log.ProcessId,
            () => log.DroppedPriorityFileEntries);
        _calibrations = new MotionCalibrationRepository(log);
        _wirelessAccelCalibrations = new WirelessAccelCalibrationRepository(log);
        _wiredAccelCalibrations = new WiredAccelCalibrationRepository(log);
    }

    public event Action<RuntimeSnapshot>? SnapshotChanged;

    public RuntimeSnapshot Snapshot
    {
        get
        {
            lock (_stateGate)
            {
                return _snapshot;
            }
        }
    }

    public void Initialize(MotionProfile profile, InputMappingProfile inputMapping)
    {
        ThrowIfDisposed();
        if (_initialized)
        {
            return;
        }

        _profile = profile.CloneValidated();
        _profile.MotionInputEnabled = false;
        _inputMapping = inputMapping.CloneValidated();
        _initialized = true;
        _log.Info("PadLab v0.4.2 unified user-mode core started: auto-detecting wired EP83 or 2.4G V0.5ae EP0 with unified ViGEm output and physical rumble return.");
        _log.Info($"EP81 normal input and EP02 rumble remain resident; wireless uses a fixed {WirelessReportRatePolicy.TotalBudgetHz}Hz shared schedule: {WirelessReportRatePolicy.FormalMotionRateHz}Hz motion + {WirelessReportRatePolicy.FormalSpecialRateHz}Hz M-group (3:2) when six-axis is enabled; six-axis is disabled by default.");
        _connectionLoopTask = Task.Run(() => ConnectionSupervisorAsync(_lifetime.Token));
    }

    public RuntimeSnapshot RefreshStatus()
    {
        ThrowIfDisposed();
        PublishCurrentSnapshot();
        return Snapshot;
    }

    public async Task<InstallWirelessAccelCalibrationResult> InstallWirelessAccelCalibrationAsync(
        InstallWirelessAccelCalibrationRequest request,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(request);

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WinUsbDevice device = _device
                ?? throw new InvalidOperationException("当前没有已打开的 D10 WinUSB 设备，不能安装无线三轴硬件校准。");
            string currentInstanceId = ValidateWirelessAccelCalibrationInstallContext(
                device.Kind,
                device.Path.InstanceId,
                _calibrating,
                _session.EngineeringFullCaptureEnabled,
                _session.HasEngineeringFullCaptureData,
                request.DeviceInstanceId);
            ValidateWirelessHardwareCalibrationExternalWriteAdmission(
                _engine?.HasWirelessHardwareCalibrationCapture == true,
                _wirelessHardwareCalibrationPendingRestart,
                _wirelessHardwareCalibrationPendingAuthorityId);

            WirelessAccelCalibration calibration = WirelessAccelCalibrationFitter.FitAndValidate(
                request.Poses,
                request.SourceCaptureSha256,
                DateTimeOffset.Now) with
            {
                Origin = WirelessHardwareCalibrationOrigin.ExternalPoseMeans,
                CalibrationAuthorityId = null,
                PoseMeans = request.Poses.ToArray(),
                SourceEvidenceKind = "external-pose-means-v1"
            };

            // Persistence commands must never cross the caller/server deadline and commit after
            // the response budget is already lost. Recheck before entering the repository
            // transaction; the repository rechecks again after Load and at the atomic commit.
            cancellationToken.ThrowIfCancellationRequested();

            string deviceIdentity = GetCalibrationDeviceIdentity(device);
            bool wroteCalibration = _wirelessAccelCalibrations.InstallIdempotent(
                deviceIdentity,
                calibration,
                cancellationToken,
                out WirelessAccelCalibration effectiveCalibration);
            if (wroteCalibration)
            {
                _log.Info(
                    $"Installed persistent 2.4G three-axis hardware calibration without hot-applying it: Device={currentInstanceId}, " +
                    $"Fingerprint={effectiveCalibration.Fingerprint}. Restart the GUI/Service to load the new hardware calibration, then run the stationary center calibration again.");
            }
            else
            {
                _log.Info(
                    $"Persistent 2.4G three-axis hardware calibration install request completed idempotently: Device={currentInstanceId}, " +
                    $"Fingerprint={effectiveCalibration.Fingerprint}; the same capture source is already installed, so no rewrite is required.");
            }

            _wirelessHardwareCalibrationPendingAuthorityId = null;
            _wirelessHardwareCalibrationPendingOrigin = effectiveCalibration.Origin;
            _wirelessHardwareCalibrationPendingCalibratedAt = effectiveCalibration.CalibratedAt;
            Volatile.Write(ref _wirelessHardwareCalibrationPendingRestart, true);
            PublishCurrentSnapshot();

            return new InstallWirelessAccelCalibrationResult(
                true,
                currentInstanceId,
                effectiveCalibration.Fingerprint,
                true,
                wroteCalibration
                    ? "无线三轴硬件校准已安全写入。当前会话不会热切换；请关闭并重新打开主 GUI，然后按正常流程重新做一次中心静止校准。"
                    : "同一份无线三轴硬件校准已经安装，本次请求已幂等确认且未重复写盘。请关闭并重新打开主 GUI，然后按正常流程重新做一次中心静止校准。");
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<BeginWirelessAccelCalibrationCaptureResult> BeginWirelessAccelCalibrationCaptureAsync(
        BeginWirelessAccelCalibrationCaptureRequest request,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(request);
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WinUsbDevice device = _device
                ?? throw new InvalidOperationException("当前没有已打开的 D10 WinUSB 设备，不能开始三轴硬件校准。");
            string currentInstanceId = ValidateWirelessAccelCalibrationInstallContext(
                device.Kind,
                device.Path.InstanceId,
                _calibrating,
                _session.EngineeringFullCaptureEnabled,
                _session.HasEngineeringFullCaptureData,
                request.DeviceInstanceId);
            ThrowIfWirelessHardwareCalibrationBlocked();
            if (_wirelessHardwareCalibrationPendingRestart)
                throw new InvalidOperationException("新的2.4G三轴硬件校准已写入但尚未重新加载；请完整退出并重新打开程序后再开始新的校准。");
            MotionSteeringEngine engine = _engine
                ?? throw new InvalidOperationException("当前 Engine 尚未就绪。");
            if (_profile.MotionInputEnabled || engine.IsMotionInputEnabled || engine.IsMotionOverrideEnabled)
                throw new InvalidOperationException("请先关闭六轴，再开始三轴硬件校准。");
            Guid sessionId = Guid.NewGuid();
            // P-A1.1: pose-stability monitoring must not trust an older/legacy ruler.
            // The historical 2026-09-27 capture contract used the nominal 8192-count scale;
            // fitting itself always consumes raw counts and remains authoritative.
            const double monitorCountsPerG = 8192.0;
            WirelessAccelCalibrationCaptureSnapshot capture =
                engine.BeginWirelessHardwareCalibrationCapture(sessionId, monitorCountsPerG);
            _lastError = null;
            PublishCurrentSnapshot();
            return new BeginWirelessAccelCalibrationCaptureResult(true, currentInstanceId, capture);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public WirelessAccelCalibrationCaptureSnapshot GetWirelessAccelCalibrationCapture(Guid sessionId)
    {
        ThrowIfDisposed();
        MotionSteeringEngine engine = _engine
            ?? throw new InvalidOperationException("D10 已断开，硬件校准会话不再存在。");
        return engine.GetWirelessHardwareCalibrationCapture(sessionId);
    }

    public async Task<WirelessAccelCalibrationCaptureSnapshot> CancelWirelessAccelCalibrationCaptureAsync(
        Guid sessionId,
        string message,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            MotionSteeringEngine engine = _engine
                ?? throw new InvalidOperationException("D10 已断开，硬件校准会话不再存在。");
            WirelessAccelCalibrationCaptureSnapshot result =
                engine.CancelWirelessHardwareCalibrationCapture(sessionId, message);
            _lastError = null;
            PublishCurrentSnapshot();
            return result;
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<CommitWirelessAccelCalibrationCaptureResult> CommitWirelessAccelCalibrationCaptureAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WinUsbDevice device = _device
                ?? throw new InvalidOperationException("D10 已断开，不能提交硬件校准。");
            if (device.Kind != D10DeviceKind.WirelessV05ae)
                throw new InvalidOperationException("当前不是 2.4G 无线设备。");
            ThrowIfWirelessHardwareCalibrationBlocked();
            MotionSteeringEngine engine = _engine
                ?? throw new InvalidOperationException("当前 Engine 尚未就绪。");
            WirelessHardwareCalibrationCaptureSession.CaptureCommitData data =
                engine.GetWirelessHardwareCalibrationCommitData(sessionId);

            WirelessAccelCalibration calibration = WirelessAccelCalibrationFitter.FitAndValidate(
                data.Poses,
                data.SourceEvidenceSha256,
                DateTimeOffset.Now) with
            {
                Origin = WirelessHardwareCalibrationOrigin.GuidedLiveCapture,
                CalibrationAuthorityId = data.SessionId,
                PoseMeans = data.Poses.ToArray(),
                SourceEvidenceKind = "guided-accepted-raw-v1"
            };

            cancellationToken.ThrowIfCancellationRequested();
            string deviceIdentity = GetCalibrationDeviceIdentity(device);
            _wirelessAccelCalibrations.InstallIdempotent(
                deviceIdentity,
                calibration,
                cancellationToken,
                out WirelessAccelCalibration effectiveCalibration);

            // From this point the durable commit is authoritative. Publish a correlation ID
            // before any non-durable session cleanup so a lost IPC response can be reconciled
            // from GetState rather than misreported as rollback/failure.
            Guid committedAuthorityId = effectiveCalibration.CalibrationAuthorityId ?? sessionId;
            _wirelessHardwareCalibrationPendingAuthorityId = committedAuthorityId;
            _wirelessHardwareCalibrationPendingOrigin = effectiveCalibration.Origin;
            _wirelessHardwareCalibrationPendingCalibratedAt = effectiveCalibration.CalibratedAt;
            Volatile.Write(ref _wirelessHardwareCalibrationPendingRestart, true);
            _lastError = null;

            try
            {
                engine.CompleteWirelessHardwareCalibrationCapture(sessionId);
            }
            catch (Exception cleanupEx)
            {
                // The 15th accepted pose already released the 198/132 acquisition lease.
                // A cleanup failure must not invert a successful atomic repository commit;
                // restart is mandatory and will discard the old Engine/session in all cases.
                _log.Warning(
                    $"Guided hardware calibration {sessionId} committed durably but in-memory session cleanup failed; " +
                    $"restart remains required. {cleanupEx.Message}");
            }

            try
            {
                PublishCurrentSnapshot();
            }
            catch (Exception snapshotEx)
            {
                // Durable repository success must never be inverted into an explicit Service
                // rejection by non-durable status publication. A lost/late client response can
                // still reconcile the AuthorityId after reconnect/reload.
                _log.Warning(
                    $"Guided hardware calibration {sessionId} committed durably but snapshot publication failed; " +
                    $"the durable AuthorityId remains authoritative. {snapshotEx.Message}");
            }

            return new CommitWirelessAccelCalibrationCaptureResult(
                true,
                device.Path.InstanceId,
                effectiveCalibration.Fingerprint,
                committedAuthorityId,
                true,
                "三轴硬件校准已安全写入。当前会话不会热切换；请完整退出并重新打开程序后，再执行中心静止校准。");
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<BeginWiredAccelCalibrationCaptureResult> BeginWiredAccelCalibrationCaptureAsync(
        BeginWiredAccelCalibrationCaptureRequest request,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(request);
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WinUsbDevice device = _device
                ?? throw new InvalidOperationException("当前没有已打开的 D10 WinUSB 设备，不能开始有线三轴硬件校准。");
            string currentInstanceId = ValidateWiredAccelCalibrationContext(
                device.Kind,
                device.Path.InstanceId,
                _calibrating,
                _session.EngineeringFullCaptureEnabled,
                _session.HasEngineeringFullCaptureData,
                request.DeviceInstanceId);
            ThrowIfWiredHardwareCalibrationBlocked();
            if (_wiredHardwareCalibrationPendingRestart)
                throw new InvalidOperationException("新的有线三轴硬件校准已写入但尚未重新加载；请完整退出并重新打开程序后再开始新的校准。");
            MotionSteeringEngine engine = _engine
                ?? throw new InvalidOperationException("当前 Engine 尚未就绪。");
            if (_profile.MotionInputEnabled || engine.IsMotionInputEnabled || engine.IsMotionOverrideEnabled)
                throw new InvalidOperationException("请先关闭六轴，再开始三轴硬件校准。");

            Guid sessionId = Guid.NewGuid();
            // P-A3: pose-stability monitoring must not trust an older/user-editable legacy ruler.
            // These are the existing wired nominal profile scales and are monitor-only;
            // the authoritative ellipsoid fit always consumes raw counts.
            const double monitorScaleX = 4165.0;
            const double monitorScaleY = 4217.0;
            const double monitorScaleZ = 4356.0;
            WiredAccelCalibrationCaptureSnapshot capture = engine.BeginWiredHardwareCalibrationCapture(
                sessionId,
                monitorScaleX,
                monitorScaleY,
                monitorScaleZ);
            _lastError = null;
            PublishCurrentSnapshot();
            return new BeginWiredAccelCalibrationCaptureResult(true, currentInstanceId, capture);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public WiredAccelCalibrationCaptureSnapshot GetWiredAccelCalibrationCapture(Guid sessionId)
    {
        ThrowIfDisposed();
        MotionSteeringEngine engine = _engine
            ?? throw new InvalidOperationException("D10 已断开，有线硬件校准会话不再存在。");
        return engine.GetWiredHardwareCalibrationCapture(sessionId);
    }

    public async Task<WiredAccelCalibrationCaptureSnapshot> CancelWiredAccelCalibrationCaptureAsync(
        Guid sessionId,
        string message,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            MotionSteeringEngine engine = _engine
                ?? throw new InvalidOperationException("D10 已断开，有线硬件校准会话不再存在。");
            WiredAccelCalibrationCaptureSnapshot result =
                engine.CancelWiredHardwareCalibrationCapture(sessionId, message);
            _lastError = null;
            PublishCurrentSnapshot();
            return result;
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<CommitWiredAccelCalibrationCaptureResult> CommitWiredAccelCalibrationCaptureAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WinUsbDevice device = _device
                ?? throw new InvalidOperationException("D10 已断开，不能提交有线硬件校准。");
            if (device.Kind != D10DeviceKind.WiredUsb)
                throw new InvalidOperationException("当前不是有线设备。");
            ThrowIfWiredHardwareCalibrationBlocked();
            MotionSteeringEngine engine = _engine
                ?? throw new InvalidOperationException("当前 Engine 尚未就绪。");
            WirelessHardwareCalibrationCaptureSession.CaptureCommitData data =
                engine.GetWiredHardwareCalibrationCommitData(sessionId);

            WiredAccelCalibrationPoseMean[] wiredPoses = data.Poses
                .Select(pose => new WiredAccelCalibrationPoseMean(
                    pose.PoseIndex, pose.SampleCount, pose.MeanAx, pose.MeanAy, pose.MeanAz))
                .ToArray();
            WiredAccelCalibration calibration = WiredAccelCalibrationFitter.FitAndValidate(
                wiredPoses,
                data.SourceEvidenceSha256,
                DateTimeOffset.Now) with
            {
                Origin = WiredHardwareCalibrationOrigin.GuidedLiveCapture,
                CalibrationAuthorityId = data.SessionId,
                PoseMeans = wiredPoses,
                SourceEvidenceKind = "guided-accepted-raw-v1"
            };

            cancellationToken.ThrowIfCancellationRequested();
            string deviceIdentity = GetCalibrationDeviceIdentity(device);
            _wiredAccelCalibrations.InstallIdempotent(
                deviceIdentity,
                calibration,
                cancellationToken,
                out WiredAccelCalibration effectiveCalibration);

            Guid committedAuthorityId = effectiveCalibration.CalibrationAuthorityId ?? sessionId;
            _wiredHardwareCalibrationPendingAuthorityId = committedAuthorityId;
            _wiredHardwareCalibrationPendingOrigin = effectiveCalibration.Origin;
            _wiredHardwareCalibrationPendingCalibratedAt = effectiveCalibration.CalibratedAt;
            Volatile.Write(ref _wiredHardwareCalibrationPendingRestart, true);
            _lastError = null;

            try
            {
                engine.CompleteWiredHardwareCalibrationCapture(sessionId);
            }
            catch (Exception cleanupEx)
            {
                _log.Warning(
                    $"Guided wired hardware calibration {sessionId} committed durably but in-memory session cleanup failed; " +
                    $"restart remains required. {cleanupEx.Message}");
            }

            try
            {
                PublishCurrentSnapshot();
            }
            catch (Exception snapshotEx)
            {
                _log.Warning(
                    $"Guided wired hardware calibration {sessionId} committed durably but snapshot publication failed; " +
                    $"the durable AuthorityId remains authoritative. {snapshotEx.Message}");
            }

            return new CommitWiredAccelCalibrationCaptureResult(
                true,
                device.Path.InstanceId,
                effectiveCalibration.Fingerprint,
                committedAuthorityId,
                true,
                "三轴硬件校准已安全写入。当前会话不会热切换；请完整退出并重新打开程序后，再执行中心静止校准。");
        }
        finally
        {
            _commandGate.Release();
        }
    }

    internal static string ValidateWiredAccelCalibrationContext(
        D10DeviceKind deviceKind,
        string? currentInstanceId,
        bool calibrating,
        bool engineeringFullCaptureEnabled,
        bool hasEngineeringFullCaptureData,
        string? requestedInstanceId)
    {
        if (deviceKind != D10DeviceKind.WiredUsb)
            throw new InvalidOperationException("当前不是有线 D10；拒绝开始有线三轴硬件校准。");
        if (calibrating)
            throw new InvalidOperationException("中心/陀螺静止校准正在进行中；请完成后再开始有线三轴硬件校准。");
        if (engineeringFullCaptureEnabled || hasEngineeringFullCaptureData)
            throw new InvalidOperationException("工程全量采集仍在进行或仍有待导出的工程数据；请先停止并完成导出，再开始有线三轴硬件校准。");

        string current = currentInstanceId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(current))
            throw new InvalidOperationException("当前有线设备缺少稳定 DeviceInstanceId；拒绝安装长期硬件校准。");
        string requested = requestedInstanceId?.Trim() ?? string.Empty;
        if (!string.Equals(current, requested, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"校准数据属于不同设备：Capture={requested}，Current={current}。拒绝跨设备安装。");
        return current;
    }

    internal static string ValidateWirelessAccelCalibrationInstallContext(
        D10DeviceKind deviceKind,
        string? currentInstanceId,
        bool calibrating,
        bool engineeringFullCaptureEnabled,
        bool hasEngineeringFullCaptureData,
        string? requestedInstanceId)
    {
        if (deviceKind != D10DeviceKind.WirelessV05ae)
        {
            throw new InvalidOperationException("当前不是 2.4G V0.5ae 接收器；拒绝安装无线三轴硬件校准。");
        }
        if (calibrating)
        {
            throw new InvalidOperationException("中心/陀螺静止校准正在进行中；请完成后再安装无线三轴硬件校准。");
        }
        if (engineeringFullCaptureEnabled || hasEngineeringFullCaptureData)
        {
            throw new InvalidOperationException("工程全量采集仍在进行或仍有待导出的工程数据；请先停止并完成导出，再安装无线三轴硬件校准。");
        }

        string current = currentInstanceId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(current))
        {
            throw new InvalidOperationException("当前无线设备缺少稳定 DeviceInstanceId；拒绝安装长期硬件校准。");
        }

        string requested = requestedInstanceId?.Trim() ?? string.Empty;
        if (!string.Equals(current, requested, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"校准数据属于不同设备：Capture={requested}，Current={current}。拒绝跨设备安装。");
        }
        return current;
    }

    internal static void ValidateWirelessHardwareCalibrationExternalWriteAdmission(
        bool guidedCaptureActive,
        bool pendingRestart,
        Guid? pendingAuthorityId)
    {
        if (guidedCaptureActive)
        {
            throw new InvalidOperationException(
                "Guided 2.4G 三轴硬件校准正在进行；拒绝由 external/research Method19 覆盖当前采集事务。");
        }
        if (pendingRestart && pendingAuthorityId is not null)
        {
            throw new InvalidOperationException(
                "Guided 2.4G 三轴硬件校准已持久化且等待重新加载；拒绝由 external/research Method19 在 reload 前覆盖该 AuthorityId。");
        }
    }

    internal static void ValidateEngineeringDiagnosticsEnableAdmission(bool guidedCaptureActive)
    {
        if (guidedCaptureActive)
        {
            throw new InvalidOperationException(
                "Guided 三轴硬件校准正在进行；请先完成或取消，再开启 Engineering Diagnostics。");
        }
    }

    public async Task<MacroRecordingSnapshot> StartMacroRecordingAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        bool acquired = await _commandGate.WaitAsync(TimeSpan.FromMilliseconds(750), cancellationToken).ConfigureAwait(false);
        if (!acquired)
        {
            throw new InvalidOperationException("后台运行状态正在切换，暂不能开始宏录制；请稍后重试。");
        }
        try
        {
            MotionSteeringEngine engine = _engine ??
                throw new InvalidOperationException("手柄尚未连接，无法开始录制宏。");
            MacroRecordingSnapshot snapshot = engine.StartMacroRecording();
            _log.Info("Macro recording started: InputMapping is temporarily bypassed for exclusive recording; physical input is still captured while ViGEm output remains Neutral; the profile is unchanged.");
            return snapshot;
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public MacroRecordingSnapshot GetMacroRecordingSnapshot()
    {
        ThrowIfDisposed();
        return _engine?.GetMacroRecordingSnapshot() ?? new MacroRecordingSnapshot(false, 0, Array.Empty<MacroRecordedControllerEvent>());
    }

    public MacroRecordingSnapshot StopMacroRecording(long expectedStartedQpc)
    {
        ThrowIfDisposed();
        // Stop is fail-closed and must not queue behind an unrelated runtime transition. It is
        // also generation-scoped: only the Pipe that owns expectedStartedQpc may stop that session.
        MotionSteeringEngine? engine = _engine;
        if (engine is null)
        {
            return new MacroRecordingSnapshot(false, 0, Array.Empty<MacroRecordedControllerEvent>());
        }

        MacroRecordingSnapshot snapshot = engine.StopMacroRecording(expectedStartedQpc);
        _log.Info($"Macro recording ended: captured {snapshot.Events.Count} controller edge events and restored the original InputMapping.");
        return snapshot;
    }

    public async Task ConfigureInputMappingAsync(
        InputMappingProfile inputMapping,
        CancellationToken cancellationToken = default,
        bool preserveMappingWhenUnchanged = false)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(inputMapping);
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            InputMappingProfile validated = inputMapping.CloneValidated();
            if (_engine?.IsMacroRecordingExclusive == true)
            {
                throw new InvalidOperationException("宏独占录制正在进行中，暂不能热更新按键映射。");
            }
            bool updateMapping = true;
            if (preserveMappingWhenUnchanged)
            {
                // Ordinary editor/cache commits do not restart unchanged mapping execution.
                // Explicit profile activation/reconciliation still performs the original handoff.
                InputMappingProfile before = _inputMapping.CloneValidated();
                before.Rumble = validated.Rumble;
                before.ModifiedAt = validated.ModifiedAt;
                updateMapping = JsonSerializer.Serialize(before, D10PipeProtocol.JsonOptions) !=
                    JsonSerializer.Serialize(validated, D10PipeProtocol.JsonOptions);
            }
            if (updateMapping) _engine?.UpdateInputMapping(validated);
            _inputMapping = validated;
            _rumble?.UpdateTuning(validated.Rumble);
            _log.Info("Button mapping/macro configuration hot-updated; normal axes, rumble, and the AME motion path were not restarted.");
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public MotionRuntimeTransitionSnapshot CaptureMotionTransitionSnapshot()
    {
        MotionSteeringEngine? engine = _engine;
        CalibrationResult? persistedCalibration = null;
        WinUsbDevice? device = _device;
        string? calibrationDeviceIdentity = device is null ? null : GetCalibrationDeviceIdentity(device);
        string? calibrationScopeToken = null;
        if (engine is not null && calibrationDeviceIdentity is not null)
        {
            calibrationScopeToken = TryGetCurrentCalibrationScopeToken(
                engine.DeviceKind,
                calibrationDeviceIdentity,
                _profile);
            if (TryGetSavedCalibration(engine.DeviceKind, calibrationDeviceIdentity, _profile, out CalibrationResult saved))
            {
                persistedCalibration = saved;
            }
        }

        return new MotionRuntimeTransitionSnapshot(
            _profile.CloneValidated(),
            engine?.IsMotionInputEnabled == true,
            engine?.IsMotionOverrideEnabled == true,
            _motionWasEnabled,
            _session.Calibration,
            engine?.ThreeDimensionalCenterCalibration,
            persistedCalibration,
            engine is not null,
            engine?.DeviceKind == D10DeviceKind.WirelessV05ae,
            calibrationDeviceIdentity,
            calibrationScopeToken,
            Interlocked.Read(ref _calibrationPersistenceGeneration),
            _lastCalibrationPersistenceMutation,
            _calibrationProgress,
            _calibrationSamples,
            engine?.ControlCenter,
            engine?.ActivationToggleOn == true);
    }

    public async Task RestoreMotionTransitionAsync(
        MotionRuntimeTransitionSnapshot baseline,
        string failureMessage,
        CalibrationPersistenceMutationSnapshot? persistedCalibrationMutation = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ThrowIfDisposed();
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RestoreMotionTransitionCoreAsync(
                baseline,
                failureMessage,
                persistedCalibrationMutation).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    private async Task RestoreMotionTransitionCoreAsync(
        MotionRuntimeTransitionSnapshot baseline,
        string? failureMessage,
        CalibrationPersistenceMutationSnapshot? persistedCalibrationMutation = null)
    {
        MotionSteeringEngine? engine = _engine;
        if (engine is not null && engine.IsMotionOverrideEnabled)
        {
            await engine.DisableMotionAsync(
                "Motion transition rollback restored the previous stable state.").ConfigureAwait(false);
        }

        if (engine is not null)
        {
            engine.UpdateProfile(baseline.Profile);
            engine.ConfigureMotionInput(
                baseline.MotionInputEnabled,
                baseline.Profile.WirelessMotionRateHz,
                baseline.Profile.WirelessSpecialRateHz);
            engine.RestoreThreeDimensionalCenterCalibration(
                baseline.SessionThreeDimensionalCalibration);
        }

        // Restore the Runtime-owned baseline fields before the only rollback step that may need
        // to wait for a brand-new MotionInput generation. If that fresh sample never arrives, the
        // Runtime must still keep the old Profile/calibration bookkeeping instead of remaining in
        // the failed transaction's temporary state.
        _profile = baseline.Profile.CloneValidated();
        _session.Calibration = baseline.SessionCalibration;
        _session.ThreeDimensionalCalibration = baseline.SessionThreeDimensionalCalibration;
        _calibrating = false;
        _calibrationProgress = baseline.CalibrationProgress;
        _calibrationSamples = baseline.CalibrationSamples;

        string? overlayRestoreError = null;
        if (engine is not null && baseline.MotionOverrideEnabled)
        {
            try
            {
                // A failed disable transaction can re-enable MotionInput and therefore create
                // a new input generation. Do not resurrect the old Running overlay until that
                // restored generation has produced its own fresh sample.
                await WaitForCurrentMotionInputGenerationAsync(
                    engine,
                    baseline.Profile.Ep83MotionFallbackTimeoutMs).ConfigureAwait(false);
                engine.EnableMotion(baseline.SessionCalibration, baseline.ControlCenter, baseline.ActivationToggleOn);
            }
            catch (Exception ex)
            {
                overlayRestoreError = ex.Message;
            }
        }

        bool overlayRestored = engine?.IsMotionOverrideEnabled == true;
        _motionWasEnabled = baseline.MotionOverrideEnabled ? overlayRestored : baseline.MotionWasEnabled;
        _lastError = string.IsNullOrWhiteSpace(overlayRestoreError)
            ? failureMessage
            : string.IsNullOrWhiteSpace(failureMessage)
                ? overlayRestoreError
                : $"{failureMessage}；恢复旧体感运行覆盖也失败：{overlayRestoreError}";
        MotionRuntimeState restoredState = engine is null
            ? MotionRuntimeState.Disconnected
            : overlayRestored
                ? MotionRuntimeState.Running
                : MotionRuntimeState.Connected;
        PublishCurrentSnapshot(restoredState);

        // Restore the in-memory calibration cache to the captured baseline regardless of whether
        // this transaction actually wrote calibration. Profile switches can change the cache scope
        // simply by reading an already-existing target calibration.
        if (baseline.HadDevice && !string.IsNullOrWhiteSpace(baseline.CalibrationDeviceIdentity))
        {
            D10DeviceKind baselineDeviceKind = baseline.WasWirelessDevice
                ? D10DeviceKind.WirelessV05ae
                : D10DeviceKind.WiredUsb;
            if (baselineDeviceKind == D10DeviceKind.WirelessV05ae &&
                !string.IsNullOrWhiteSpace(_wirelessS4CalibrationBlockedReason))
            {
                // The session-local 3D object can still be restored for the old running baseline,
                // but a newly blocked durable record must not be republished as saved authority.
                ClearSavedCalibrationAuthority(D10DeviceKind.WirelessV05ae);
            }
            else
            {
                SetSavedCalibrationNullable(
                    baselineDeviceKind,
                    baseline.CalibrationDeviceIdentity,
                    baseline.Profile,
                    baseline.PersistedCalibration,
                    baseline.SessionThreeDimensionalCalibration);
            }
        }

        // Durable calibration rollback is mutation-aware. Never infer a write from a scope change:
        // merely loading a pre-existing calibration for another Profile must not delete that file.
        if (persistedCalibrationMutation is not null)
        {
            D10DeviceKind mutationDeviceKind = persistedCalibrationMutation.WasWirelessDevice
                ? D10DeviceKind.WirelessV05ae
                : D10DeviceKind.WiredUsb;
            try
            {
                if (mutationDeviceKind == D10DeviceKind.WirelessV05ae)
                {
                    WirelessS4Calibration? previousWirelessS4 = BuildWirelessS4CalibrationOrNull(
                        persistedCalibrationMutation.PreviousCalibration,
                        persistedCalibrationMutation.PreviousThreeDimensionalCalibration);
                    _calibrations.RestoreWirelessS4(
                        persistedCalibrationMutation.DeviceIdentity,
                        _wirelessAccelCalibration,
                        previousWirelessS4);
                }
                else
                {
                    WiredS4Calibration? previousWiredS4 = BuildWiredS4CalibrationOrNull(
                        persistedCalibrationMutation.PreviousCalibration,
                        persistedCalibrationMutation.PreviousThreeDimensionalCalibration);
                    _calibrations.RestoreWiredS4(
                        persistedCalibrationMutation.DeviceIdentity,
                        _wiredAccelCalibration,
                        previousWiredS4);
                }

                // Restore target-scope cache first, then make the baseline scope visible last.
                SetSavedCalibrationNullable(
                    mutationDeviceKind,
                    persistedCalibrationMutation.DeviceIdentity,
                    persistedCalibrationMutation.Profile,
                    persistedCalibrationMutation.PreviousCalibration,
                    persistedCalibrationMutation.PreviousThreeDimensionalCalibration);
                if (baseline.HadDevice && !string.IsNullOrWhiteSpace(baseline.CalibrationDeviceIdentity))
                {
                    D10DeviceKind baselineDeviceKind = baseline.WasWirelessDevice
                        ? D10DeviceKind.WirelessV05ae
                        : D10DeviceKind.WiredUsb;
                    SetSavedCalibrationNullable(
                        baselineDeviceKind,
                        baseline.CalibrationDeviceIdentity,
                        baseline.Profile,
                        baseline.PersistedCalibration,
                        baseline.SessionThreeDimensionalCalibration);
                }
            }
            catch (Exception calibrationRestoreEx)
            {
                string persistenceError = $"恢复事务前校准持久化失败：{calibrationRestoreEx.Message}";
                _lastError = string.IsNullOrWhiteSpace(_lastError)
                    ? persistenceError
                    : $"{_lastError}；恢复事务前校准持久化也失败：{calibrationRestoreEx.Message}";
                if (mutationDeviceKind == D10DeviceKind.WirelessV05ae)
                {
                    ClearSavedCalibrationAuthority(mutationDeviceKind);
                    _wirelessS4CalibrationBlockedReason = persistenceError;
                }
                else
                {
                    ClearSavedCalibrationAuthority(mutationDeviceKind);
                    _wiredS4CalibrationBlockedReason = persistenceError;
                }
            }
        }

        if (persistedCalibrationMutation is not null)
        {
            // Full-S4 persistence for either transport changes durable/cache authority after the
            // legacy rollback publish. Publish the final truth only after rollback reaches its result.
            PublishCurrentSnapshot(restoredState);
        }
    }

    private async Task WaitForCurrentMotionInputGenerationAsync(
        MotionSteeringEngine engine,
        int freshnessTimeoutMilliseconds)
    {
        int timeoutMs = Math.Max(50, freshnessTimeoutMilliseconds);
        long deadlineQpc = Stopwatch.GetTimestamp() +
            (long)Math.Ceiling(timeoutMs * (double)Stopwatch.Frequency / 1000.0);
        while (Stopwatch.GetTimestamp() <= deadlineQpc)
        {
            if (engine.HasFreshMotionForCurrentInputGeneration(freshnessTimeoutMilliseconds))
            {
                return;
            }

            _lifetime.Token.ThrowIfCancellationRequested();
            await Task.Delay(5, _lifetime.Token).ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            "恢复旧体感运行状态失败：重新启用的六轴输入代未在新鲜度窗口内收到新样本。");
    }

    public async Task ConfigureMotionInputAsync(
        bool enabled,
        int motionRateHz,
        int specialRateHz,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        MotionRuntimeTransitionSnapshot baseline = CaptureMotionTransitionSnapshot();
        bool runtimeMutationStarted = false;
        try
        {
            var updated = _profile.CloneValidated();
            updated.MotionInputEnabled = enabled;
            updated.WirelessMotionRateHz = motionRateHz;
            updated.WirelessSpecialRateHz = specialRateHz;
            updated.Validate();
            if (enabled && _engine is { DeviceKind: D10DeviceKind.WirelessV05ae })
            {
                ThrowIfWirelessHardwareCalibrationProductEligible();
            }
            else if (enabled && _engine is { DeviceKind: D10DeviceKind.WiredUsb })
            {
                ThrowIfWiredHardwareCalibrationProductEligible();
            }
            runtimeMutationStarted = true;

            if (!enabled && _engine is not null)
            {
                await _engine.DisableMotionAsync(
                    "Six-axis motion was disabled by the GUI; normal input, M/M1/M2, and physical rumble remain active.").ConfigureAwait(false);
                _motionWasEnabled = false;
                _calibrating = false;
                _calibrationProgress = 0.0;
                _calibrationSamples = 0;
            }

            _profile = updated;
            _engine?.ConfigureMotionInput(enabled, motionRateHz, specialRateHz);
            _lastError = null;
            PublishCurrentSnapshot(_engine is null
                ? MotionRuntimeState.Disconnected
                : MotionRuntimeState.Connected);
        }
        catch (Exception ex)
        {
            if (runtimeMutationStarted)
            {
                await RestoreMotionTransitionCoreAsync(
                    baseline,
                    ex.Message,
                    persistedCalibrationMutation: null).ConfigureAwait(false);
            }
            else
            {
                _lastError = ex.Message;
                PublishCurrentSnapshot();
            }
            throw;
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task RecenterMotionAsync(CancellationToken cancellationToken = default)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            (_engine ?? throw new InvalidOperationException("D10 is disconnected.")).RecenterMotion();
            PublishCurrentSnapshot();
        }
        finally { _commandGate.Release(); }
    }

    public async Task StartMotionAsync(MotionProfile profile, bool forceRecalibration = false, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        MotionRuntimeTransitionSnapshot baseline = CaptureMotionTransitionSnapshot();
        bool runtimeMutationStarted = false;
        CalibrationPersistenceMutationSnapshot? calibrationPersistenceMutation = null;
        try
        {
            MotionSteeringEngine engine = _engine
                ?? throw new InvalidOperationException("D10 尚未以 WinUSB 连接，无法开始体感校准。");
            if (engine.DeviceKind == D10DeviceKind.WirelessV05ae)
            {
                ThrowIfWirelessHardwareCalibrationProductEligible();
            }
            else if (engine.DeviceKind == D10DeviceKind.WiredUsb)
            {
                ThrowIfWiredHardwareCalibrationProductEligible();
            }

            var validated = profile.CloneValidated();
            if (!forceRecalibration && !validated.AngleBindings.HasOutput() && (validated.MotionMode == MotionOutputMode.GyroStick ? !validated.GyroStickHorizontalEnabled && !validated.GyroStickVerticalEnabled : validated.MouseMotionMode ? !validated.MouseHorizontalEnabled && !validated.MouseVerticalEnabled : !validated.TiltHorizontalEnabled && !validated.TiltVerticalEnabled))
                throw new InvalidOperationException(validated.MotionMode == MotionOutputMode.GyroStick ? "请先启用至少一个角速度输出轴。" : validated.MouseMotionMode ? "请先启用至少一个鼠标输出轴。" : "请先启用至少一个倾斜方向，再启用六轴。");
            if (!validated.MotionInputEnabled || !engine.IsMotionInputEnabled)
                throw new InvalidOperationException("请先启用六轴，收到有效样本后再重新标定。");
            if (!engine.HasFreshMotionForCurrentInputGeneration(validated.Ep83MotionFallbackTimeoutMs))
                throw new InvalidOperationException("当前六轴启用代尚未收到新的有效运动样本，请稍后重试。");

            runtimeMutationStarted = true;

            // UpdateProfile is intentionally prohibited while the motion loop is active.
            // A manual recalibration is also a supported recovery action while motion is
            // already running, so stop only the overlay first, then apply the current
            // editor/Profile tuning before either loading or replacing calibration.
            if (engine.IsMotionOverrideEnabled)
            {
                await engine.DisableMotionAsync(forceRecalibration
                    ? "Ordinary stick mapping was temporarily restored before recalibration."
                    : "Ordinary stick mapping was temporarily restored before reapplying the saved calibration.").ConfigureAwait(false);
            }

            engine.UpdateProfile(validated);
            _profile = validated;
            _lastError = null;

            WinUsbDevice currentDevice = _device
                ?? throw new InvalidOperationException("D10 设备在体感启用事务中已断开。");
            string calibrationDeviceIdentity = GetCalibrationDeviceIdentity(currentDevice);
            RefreshSavedCalibration(engine.DeviceKind, calibrationDeviceIdentity, validated);
            if (engine.DeviceKind == D10DeviceKind.WirelessV05ae)
            {
                ThrowIfWirelessS4CalibrationBlocked();
            }
            else if (engine.DeviceKind == D10DeviceKind.WiredUsb)
            {
                ThrowIfWiredS4CalibrationBlocked();
            }

            CalibrationResult? previousTargetCalibration = TryGetSavedCalibration(
                engine.DeviceKind,
                calibrationDeviceIdentity,
                validated,
                out CalibrationResult targetCalibrationBeforeTransaction)
                ? targetCalibrationBeforeTransaction
                : null;
            ThreeDimensionalCenterCalibration? previousTargetThreeDimensionalCalibration =
                engine.ThreeDimensionalCenterCalibration;

            if (!forceRecalibration &&
                !engine.RequiresFreshThreeDimensionalCenterCalibration &&
                TryGetSavedCalibration(
                    engine.DeviceKind,
                    calibrationDeviceIdentity,
                    validated,
                    out CalibrationResult savedCalibration))
            {
                engine.EnableMotion(savedCalibration);
                _session.Calibration = savedCalibration;
                _motionWasEnabled = true;
                _calibrating = false;
                _calibrationProgress = 1.0;
                _calibrationSamples = savedCalibration.SampleCount;
                _log.Info($"Enabled motion using the saved { (engine.DeviceKind == D10DeviceKind.WiredUsb ? "Wired" : "2.4G") } calibration: Center={savedCalibration.CenterAngleDegrees:F3}°, GZ Bias={savedCalibration.GyroBiasGz:F3}, Samples={savedCalibration.SampleCount}.");
                PublishCurrentSnapshot(MotionRuntimeState.Running);
                return;
            }

            if (!forceRecalibration)
                throw new InvalidOperationException("Saved calibration is unavailable. Place the controller on a desk and run stationary calibration.");

            _calibrating = true;
            _calibrationProgress = 0.0;
            _calibrationSamples = 0;
            PublishCurrentSnapshot(MotionRuntimeState.Calibrating);

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            CalibrationResult calibration = await engine.CalibrateAsync(
                (progress, samples) =>
                {
                    _calibrationProgress = progress;
                    _calibrationSamples = samples;
                    PublishCurrentSnapshot(MotionRuntimeState.Calibrating);
                },
                linked.Token).ConfigureAwait(false);

            // Persistence is part of successful calibration. Record exactly what this transaction
            // replaced so a later Service-profile commit failure can restore the pre-existing target
            // scope instead of guessing from Profile/scope differences.
            ThreeDimensionalCenterCalibration? calibratedThreeDimensionalCenter =
                engine.ThreeDimensionalCenterCalibration;
            if (!calibratedThreeDimensionalCenter.HasValue)
            {
                throw new InvalidOperationException(
                    engine.DeviceKind == D10DeviceKind.WirelessV05ae
                        ? "2.4G S4完整中心标定完成后未返回三维中心校准，拒绝持久化不完整结果。"
                        : "有线 S4完整中心标定完成后未返回三维中心校准，拒绝持久化不完整结果。");
            }
            if (engine.DeviceKind == D10DeviceKind.WirelessV05ae)
            {
                MotionCalibrationRepository.ValidateWirelessS4Calibration(
                    new WirelessS4Calibration(calibration, calibratedThreeDimensionalCenter.Value));
            }
            else
            {
                MotionCalibrationRepository.ValidateWiredS4Calibration(
                    new WiredS4Calibration(calibration, calibratedThreeDimensionalCenter.Value));
            }

            var pendingCalibrationMutation = new CalibrationPersistenceMutationSnapshot(
                engine.DeviceKind == D10DeviceKind.WirelessV05ae,
                calibrationDeviceIdentity,
                validated.CloneValidated(),
                previousTargetCalibration,
                previousTargetThreeDimensionalCalibration);

            if (engine.DeviceKind == D10DeviceKind.WirelessV05ae)
            {
                _calibrations.ReplaceWirelessS4(
                    calibrationDeviceIdentity,
                    _wirelessAccelCalibration,
                    calibration,
                    calibratedThreeDimensionalCenter!.Value);
            }
            else
            {
                _calibrations.ReplaceWiredS4(
                    calibrationDeviceIdentity,
                    _wiredAccelCalibration,
                    calibration,
                    calibratedThreeDimensionalCenter!.Value);
            }
            // No throwing operation is allowed between canonical calibration commit and publishing
            // its rollback journal into Runtime transaction state.
            calibrationPersistenceMutation = pendingCalibrationMutation;
            _lastCalibrationPersistenceMutation = calibrationPersistenceMutation;
            Interlocked.Increment(ref _calibrationPersistenceGeneration);
            SetSavedCalibration(
                engine.DeviceKind,
                calibrationDeviceIdentity,
                validated,
                calibration,
                calibratedThreeDimensionalCenter);
            _session.Calibration = calibration;
            _profile.MotionInputEnabled = false;
            engine.ConfigureMotionInput(false, validated.WirelessMotionRateHz, validated.WirelessSpecialRateHz);
            _motionWasEnabled = false;
            _calibrating = false;
            _calibrationProgress = 1.0;
            _calibrationSamples = calibration.SampleCount;
            _log.Info($"P0U { (engine.DeviceKind == D10DeviceKind.WiredUsb ? "Wired" : "2.4G") } motion calibration completed and persisted: Center={calibration.CenterAngleDegrees:F3}°, GZ Bias={calibration.GyroBiasGz:F3}, Samples={calibration.SampleCount}.");
            PublishCurrentSnapshot(MotionRuntimeState.Connected);
        }
        catch (Exception ex)
        {
            if (runtimeMutationStarted)
            {
                try
                {
                    await RestoreMotionTransitionCoreAsync(
                        baseline,
                        ex.Message,
                        calibrationPersistenceMutation).ConfigureAwait(false);
                }
                catch (Exception rollbackEx)
                {
                    _lastError = $"{ex.Message}；恢复旧体感状态也失败：{rollbackEx.Message}";
                    _log.Error("P0U motion transaction failed and rollback also failed", rollbackEx);
                    PublishCurrentSnapshot(_engine is null ? MotionRuntimeState.Disconnected : MotionRuntimeState.Faulted);
                }
            }
            else
            {
                _lastError = ex.Message;
                PublishCurrentSnapshot();
            }

            _log.Error("P0U motion enable failed; attempted to restore the pre-operation stable state", ex);
            throw;
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<bool> PlayShortcutFeedbackAsync(
        D10ShortcutFeedbackPattern pattern,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        D10RumbleBridge? rumble = _rumble;
        if (rumble is null || !rumble.IsHealthy)
        {
            return false;
        }

        await rumble.PlayShortcutFeedbackAsync(pattern, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> TestRumbleAsync(byte left, byte right, RumbleTuning expected, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        D10RumbleBridge? rumble = _rumble;
        if (rumble is not { IsHealthy: true } || Snapshot.State is not (MotionRuntimeState.Connected or MotionRuntimeState.Running)) return false;
        await rumble.TestMotorsAsync(left, right, expected, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task StopMotionAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _calibrating = false;
            _calibrationProgress = 0.0;
            _calibrationSamples = 0;
            if (_engine is not null)
            {
                await _engine.DisableMotionAsync("Motion LX override was disabled by the GUI; normal input, rumble, and factory lighting shortcuts remain active.")
                    .ConfigureAwait(false);
            }

            _motionWasEnabled = false;
            _lastError = null;
            PublishCurrentSnapshot(_engine is null ? MotionRuntimeState.Disconnected : MotionRuntimeState.Connected);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    private void UpdateDiagnosticStatus(
        long sequence,
        string? trigger = null,
        bool setTrigger = false,
        string? exportPath = null,
        bool setExportPath = false,
        string? error = null,
        bool setError = false)
    {
        lock (_diagnosticStatusGate)
        {
            if (sequence < _lastDiagnosticStatusSequence)
            {
                return;
            }

            _lastDiagnosticStatusSequence = sequence;
            if (setTrigger) _lastDiagnosticTrigger = trigger;
            if (setExportPath) _lastDiagnosticExport = exportPath;
            if (setError) _lastDiagnosticError = error;
        }
    }

    public bool MarkDiagnosticEvent(string reason)
    {
        ThrowIfDisposed();
        if (_lifetime.IsCancellationRequested || string.IsNullOrWhiteSpace(reason))
        {
            return false;
        }

        string normalizedReason = reason.Trim();
        long operationSequence = Interlocked.Increment(ref _diagnosticOperationSequence);
        int pendingCaptures = Interlocked.Increment(ref _diagnosticCaptureActive);
        if (pendingCaptures > MaxPendingDiagnosticCaptures)
        {
            Interlocked.Decrement(ref _diagnosticCaptureActive);
            UpdateDiagnosticStatus(
                operationSequence,
                trigger: normalizedReason,
                setTrigger: true,
                error: "后台导出队列已满，诊断快照未被接受。",
                setError: true);
            PublishCurrentSnapshot();
            return false;
        }

        UpdateDiagnosticStatus(
            operationSequence,
            trigger: normalizedReason,
            setTrigger: true,
            error: null,
            setError: true);

        MotionSteeringSession session = _session;
        MotionSteeringSession.DiagnosticCaptureSnapshot frozenCapture;
        try
        {
            // Mark success is defined by freezing one in-memory cutoff-consistent snapshot.
            // CSV/ZIP work is deliberately deferred so slow storage cannot make the IPC lie.
            frozenCapture = session.FreezeDiagnosticCapture(normalizedReason);
        }
        catch (Exception ex)
        {
            UpdateDiagnosticStatus(operationSequence, error: ex.Message, setError: true);
            Interlocked.Decrement(ref _diagnosticCaptureActive);
            _log.Error("P0U diagnostic snapshot freeze failed", ex);
            PublishCurrentSnapshot();
            return false;
        }

        Exception? schedulingError = null;
        bool scheduled = false;
        lock (_diagnosticIoGate)
        {
            if (_diagnosticIoClosing)
            {
                UpdateDiagnosticStatus(
                    operationSequence,
                    error: "Runtime 正在关闭，诊断快照未进入导出队列。",
                    setError: true);
            }
            else
            {
                try
                {
                    Task previousExport = _diagnosticCaptureTask ?? Task.CompletedTask;
                    _diagnosticCaptureTask = previousExport.ContinueWith(
                        _ => ExportDiagnosticCapture(session, frozenCapture, operationSequence),
                        CancellationToken.None,
                        TaskContinuationOptions.None,
                        TaskScheduler.Default);
                    scheduled = true;
                }
                catch (Exception ex)
                {
                    UpdateDiagnosticStatus(operationSequence, error: ex.Message, setError: true);
                    schedulingError = ex;
                }
            }
        }

        if (!scheduled)
        {
            Interlocked.Decrement(ref _diagnosticCaptureActive);
            if (schedulingError is not null)
            {
                _log.Error("Failed to start the background export task for the P0U diagnostic snapshot", schedulingError);
            }
            PublishCurrentSnapshot();
            return false;
        }

        PublishCurrentSnapshot();
        return true;
    }

    private void ExportDiagnosticCapture(
        MotionSteeringSession session,
        MotionSteeringSession.DiagnosticCaptureSnapshot frozenCapture,
        long operationSequence)
    {
        try
        {
            string outputRoot = GetDiagnosticOutputRoot();
            Directory.CreateDirectory(outputRoot);
            DiagnosticCaptureResult capture = session.WriteDiagnosticCapture(outputRoot, frozenCapture);
            UpdateDiagnosticStatus(
                operationSequence,
                exportPath: capture.ZipPath,
                setExportPath: true,
                error: null,
                setError: true);
            Interlocked.Increment(ref _diagnosticCaptureCount);
            _log.Info(
                $"P0U diagnostic snapshot exported: {capture.ZipPath}; " +
                $"Output={capture.OutputRecords} Source={capture.MotionSourceRecords} " +
                $"Motion={capture.MotionRecords} Rumble={capture.RumbleRecords} " +
                $"Errors={capture.ErrorRecords} Wireless={capture.WirelessSlotRecords}.");
        }
        catch (Exception ex)
        {
            UpdateDiagnosticStatus(operationSequence, error: ex.Message, setError: true);
            _log.Error("P0U diagnostic snapshot export failed", ex);
        }
        finally
        {
            Interlocked.Decrement(ref _diagnosticCaptureActive);
            PublishCurrentSnapshot();
        }
    }

    public bool EnableEngineeringDiagnostics()
    {
        ThrowIfDisposed();
        if (_lifetime.IsCancellationRequested)
        {
            throw new InvalidOperationException("Runtime 正在关闭或切换官方模式，不能再开启 Engineering Diagnostics。");
        }
        ValidateEngineeringDiagnosticsEnableAdmission(
            _engine?.HasWirelessHardwareCalibrationCapture == true ||
            _engine?.HasWiredHardwareCalibrationCapture == true);

        bool changed;
        lock (_diagnosticIoGate)
        {
            if (_diagnosticIoClosing)
            {
                throw new InvalidOperationException("Runtime 正在关闭，不能再开启 Engineering Diagnostics。");
            }
            if (_feedbackExportTask is { IsCompleted: false })
            {
                throw new InvalidOperationException("上一份 Engineering Diagnostics 正在后台导出，请等待导出完成。");
            }
            if (_session.HasEngineeringFullCaptureData)
            {
                throw new InvalidOperationException("存在尚未成功导出的 Engineering Diagnostics 数据，请先重试导出。");
            }

            changed = _session.EnableEngineeringFullCapture();
        }
        if (changed)
        {
            _log.Info("Engineering Diagnostics explicitly enabled: bounded high-detail capture starts now; Stable mode keeps only the bounded rolling blackbox by default.");
            PublishCurrentSnapshot();
        }
        return changed;
    }

    /// <summary>
    /// Stops bounded high-detail Engineering capture and explicitly queues its export.
    /// Calling this again while stopped retries a retained failed export.
    /// </summary>
    public bool DisableEngineeringDiagnostics()
    {
        ThrowIfDisposed();
        bool changed;
        bool queued;
        lock (_diagnosticIoGate)
        {
            if (_diagnosticIoClosing)
            {
                throw new InvalidOperationException("Runtime 正在关闭，不能再提交 Engineering Diagnostics 导出。");
            }

            changed = _session.DisableEngineeringFullCapture();
            queued = QueueEngineeringExportLocked();
        }
        if (changed || queued)
        {
            _log.Info(queued
                ? "Engineering Diagnostics stopped; this capture was explicitly submitted for background export."
                : "Engineering Diagnostics stopped; there is currently no capture data to export.");
            PublishCurrentSnapshot();
        }
        return changed || queued;
    }

    /// <summary>
    /// Stops all user-mode ownership so an elevated helper can safely restore xusb22.
    /// </summary>
    public async Task PrepareForOfficialModeAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _log.Info("Preparing to switch to Windows official mode: stopping rumble, releasing the virtual controller, and closing the WinUSB handle.");
            PublishCurrentSnapshot(MotionRuntimeState.Stopping);
            _lifetime.Cancel();
        }
        finally
        {
            _commandGate.Release();
        }

        if (_connectionLoopTask is not null)
        {
            try { await _connectionLoopTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        // The device-release transaction ends here. Shutdown only closes diagnostics intake;
        // it must never create an Engineering export implicitly. Already accepted explicit
        // exports may continue in the background and do not delay the PrepareOfficialMode ACK.
        BeginDiagnosticIoShutdown();
        PublishCurrentSnapshot(MotionRuntimeState.Disconnected);
    }

    public async Task ShutdownAsync()
    {
        if (_disposed)
        {
            return;
        }

        _lifetime.Cancel();
        if (_connectionLoopTask is not null)
        {
            try { await _connectionLoopTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        Task[] diagnosticIo = BeginDiagnosticIoShutdown();
        if (diagnosticIo.Length > 0)
        {
            await Task.WhenAll(diagnosticIo).ConfigureAwait(false);
        }
    }

    private async Task ConnectionSupervisorAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await ConnectionLoopAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                _log.Error("P0U connection supervisor caught an unexpected loop failure", ex);
                PublishCurrentSnapshot(MotionRuntimeState.Faulted);
            }
            if (token.IsCancellationRequested)
            {
                break;
            }

            _lastError = "P0U connection loop ended unexpectedly; runtime supervisor is restarting it.";
            _log.Warning(_lastError);
            PublishCurrentSnapshot(MotionRuntimeState.Faulted);
            try
            {
                await Task.Delay(1000, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task ConnectionLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                WinUsbDevice? opened = null;
                try
                {
                    Interlocked.Increment(ref _session.ConnectionAttempts);
                    opened = WinUsbDevice.OpenUnique(message => _log.Info(message));
                }
                catch (InvalidOperationException ex) when (
                    ex.Message.StartsWith("No D10 WinUSB path was published", StringComparison.Ordinal))
                {
                    _blockingReason = RuntimeBlockingReason.None;
                    _lastError = null;
                    PublishCurrentSnapshot(MotionRuntimeState.Disconnected);
                    await Task.Delay(500, token).ConfigureAwait(false);
                    continue;
                }
                catch (D10WinUsbUnavailableException)
                {
                    // A generic USB interface can remain visible while xusb22 owns the device.
                    // This is a normal official-mode state rather than a P0U runtime fault.
                    _blockingReason = RuntimeBlockingReason.None;
                    _lastError = null;
                    PublishCurrentSnapshot(MotionRuntimeState.Disconnected);
                    await Task.Delay(500, token).ConfigureAwait(false);
                    continue;
                }
                catch (D10WirelessFirmwareUnsupportedException ex)
                {
                    _blockingReason = RuntimeBlockingReason.WirelessFirmwareUnsupported;
                    _lastError = ex.Message;
                    _log.Error("D10 2.4G receiver firmware capability is incompatible", ex);
                    PublishCurrentSnapshot(MotionRuntimeState.Faulted);
                    await Task.Delay(1000, token).ConfigureAwait(false);
                    continue;
                }
                catch (Exception ex)
                {
                    _blockingReason = RuntimeBlockingReason.None;
                    _lastError = ex.Message;
                    _log.Error("Failed to open the D10 WinUSB device", ex);
                    PublishCurrentSnapshot(MotionRuntimeState.Faulted);
                    await Task.Delay(1000, token).ConfigureAwait(false);
                    continue;
                }

                WinUsbDevice openedDevice = opened ?? throw new InvalidOperationException("D10 WinUSB open returned no device.");
                _blockingReason = RuntimeBlockingReason.None;
                MotionSteeringEngine? engine = null;
                D10RumbleBridge? rumble = null;
                bool createdVirtualOutput = false;
                try
                {
                    await _commandGate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        _profile.MotionInputEnabled = false;
                        string calibrationDeviceIdentity = GetCalibrationDeviceIdentity(openedDevice);
                        LoadWirelessAccelCalibrationForConnection(openedDevice.Kind, calibrationDeviceIdentity);
                        LoadWiredAccelCalibrationForConnection(openedDevice.Kind, calibrationDeviceIdentity);
                        _session.UpdateDiagnosticContext(
                            openedDevice.Path.DevicePath,
                            openedDevice.Path.InstanceId,
                            openedDevice.KindText,
                            openedDevice.Kind == D10DeviceKind.WiredUsb
                                ? "IF2/EP83"
                                : "EP0 330Hz weighted C0/5A + C0/5C",
                            _profile,
                            openedDevice.Kind,
                            GetWirelessAccelCalibration(openedDevice.Kind),
                            GetWiredAccelCalibration(openedDevice.Kind));
                        long connectionNumber = Interlocked.Increment(ref _session.SuccessfulConnections);
                        if (connectionNumber > 1)
                        {
                            Interlocked.Increment(ref _session.Reconnections);
                        }

                        _connectionStartedAt = DateTimeOffset.Now;
                        if (_virtualOutput is null)
                        {
                            _virtualOutput = new ViGEmXbox360Output();
                            _virtualOutput.Neutralize();
                            _session.LastOutputState = D10GamepadState.Neutral;
                            createdVirtualOutput = true;
                            _log.Info("Detected an available D10; created and neutralized the ViGEm virtual Xbox 360 controller.");
                        }

                        engine = new MotionSteeringEngine(
                            openedDevice,
                            _virtualOutput!,
                            _session,
                            _profile,
                            GetWirelessAccelCalibration(openedDevice.Kind),
                            GetWiredAccelCalibration(openedDevice.Kind),
                            _inputMapping,
                            HandleShortcutGesture,
                            message => _log.Info(message));
                        rumble = new D10RumbleBridge(openedDevice, _virtualOutput!, _session, _inputMapping.Rumble, message => _log.Info(message));
                        rumble.RumbleActiveChanged += engine.SetPhysicalRumbleActive;
                        engine.SetPhysicalRumbleActive(rumble.CurrentLargeMotor != 0 || rumble.CurrentSmallMotor != 0);
                        engine.ConfigureMotionInput(
                            _profile.MotionInputEnabled,
                            _profile.WirelessMotionRateHz,
                            _profile.WirelessSpecialRateHz);
                        _device = openedDevice;
                        _rumble = rumble;
                        _engine = engine;
                        _session.ThreeDimensionalCalibration = null;
                        _calibrating = false;
                        _motionWasEnabled = false;
                        _calibrationProgress = 0.0;
                        RefreshSavedCalibration(
                            openedDevice.Kind,
                            calibrationDeviceIdentity,
                            _profile);
                        if (TryGetSavedCalibration(
                                openedDevice.Kind,
                                calibrationDeviceIdentity,
                                _profile,
                                out CalibrationResult persistedCalibration))
                        {
                            _session.Calibration = persistedCalibration;
                            _calibrationSamples = persistedCalibration.SampleCount;
                        }
                        else
                        {
                            _session.Calibration = default;
                            _calibrationSamples = 0;
                        }
                        _lastError = _wirelessAccelCalibrationBlockedReason ??
                            _wirelessS4CalibrationBlockedReason ??
                            _wiredAccelCalibrationBlockedReason ??
                            _wiredS4CalibrationBlockedReason;
                        _log.Info(
                            $"D10 WinUSB connected: {openedDevice.Path.InstanceId}; " +
                            $"backend={ (openedDevice.Kind == D10DeviceKind.WiredUsb ? "USB wired / EP83" : "2.4G V0.5ae / C0-5A+C0-5C") }; motion source={engine.MotionSourceName}; " +
                            "EP81 normal input, virtual Xbox output, and the EP02 rumble bridge are active.");
                        PublishCurrentSnapshot(MotionRuntimeState.Connected);
                    }
                    finally
                    {
                        _commandGate.Release();
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    try { if (rumble is not null) await rumble.DisposeAsync().ConfigureAwait(false); } catch { }
                    try { if (engine is not null) await engine.DisposeAsync().ConfigureAwait(false); } catch { }
                    try { openedDevice.Dispose(); } catch { }
                    if (createdVirtualOutput)
                    {
                        try { _virtualOutput?.Dispose(); } catch { }
                        _virtualOutput = null;
                    }
                    throw;
                }
                catch (Exception ex)
                {
                    try { if (rumble is not null) await rumble.StopAsync().ConfigureAwait(false); } catch { }
                    try { if (engine is not null) await engine.StopAsync().ConfigureAwait(false); } catch { }
                    try { if (rumble is not null) await rumble.DisposeAsync().ConfigureAwait(false); } catch { }
                    try { if (engine is not null) await engine.DisposeAsync().ConfigureAwait(false); } catch { }
                    try { openedDevice.Dispose(); } catch { }
                    if (createdVirtualOutput)
                    {
                        try { _virtualOutput?.Dispose(); } catch { }
                        _virtualOutput = null;
                    }

                    _session.UpdateDiagnosticDisconnectedContext();
                    _blockingReason = ex is ViGEmBusMissingException
                        ? RuntimeBlockingReason.ViGEmBusMissing
                        : RuntimeBlockingReason.None;
                    _lastError = ex.Message;
                    _log.Error("Failed to initialize the D10 runtime path; resources were released and the connection will be retried", ex);
                    PublishCurrentSnapshot(MotionRuntimeState.Faulted);
                    await Task.Delay(1000, token).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    while (!token.IsCancellationRequested &&
                           engine is not null &&
                           !engine.CriticalCompletion.IsCompleted &&
                           rumble is not null &&
                           !rumble.FailureCompletion.IsCompleted)
                    {
                        PublishCurrentSnapshot();
                        await Task.Delay(100, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }

                if (!token.IsCancellationRequested)
                {
                    if (rumble?.FailureCompletion.IsCompleted == true)
                    {
                        _lastError = rumble.FailureReason ?? "EP02 rumble output became unhealthy.";
                    }
                    else if (engine?.CriticalCompletion.IsCompleted == true)
                    {
                        _lastError = "A critical D10 input/watchdog worker ended; recycling the WinUSB session.";
                    }
                    if (!string.IsNullOrWhiteSpace(_lastError))
                    {
                        _log.Warning(_lastError);
                        PublishCurrentSnapshot(MotionRuntimeState.Faulted);
                    }
                }

                await _commandGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    if (!token.IsCancellationRequested)
                    {
                        Interlocked.Increment(ref _session.DeviceDisconnects);
                        _log.Warning("D10 disconnected; the virtual controller was neutralized. Saved wired/2.4G complete S4.2 center calibrations remain valid; reconnect will revalidate and restore the complete center authority matching the current device/hardware calibration.");
                    }

                    _calibrating = false;
                    _motionWasEnabled = false;
                    _profile.MotionInputEnabled = false;
                    _calibrationProgress = 0.0;
                    _calibrationSamples = 0;

                    if (rumble is not null)
                    {
                        try { await rumble.StopAsync().ConfigureAwait(false); } catch { }
                    }
                    if (engine is not null)
                    {
                        try { await engine.StopAsync().ConfigureAwait(false); } catch { }
                    }

                    try { if (_virtualOutput is not null) { _virtualOutput.Neutralize(); _session.LastOutputState = D10GamepadState.Neutral; } } catch { }
                    try { if (rumble is not null) await rumble.DisposeAsync().ConfigureAwait(false); } catch { }
                    try { if (engine is not null) await engine.DisposeAsync().ConfigureAwait(false); } catch { }
                    opened.Dispose();

                    if (ReferenceEquals(_engine, engine)) _engine = null;
                    if (ReferenceEquals(_rumble, rumble)) _rumble = null;
                    if (ReferenceEquals(_device, opened)) _device = null;
                    _wirelessAccelCalibration = null;
                    _wirelessAccelCalibrationBlockedReason = null;
                    _wirelessS4CalibrationBlockedReason = null;
                    _wiredAccelCalibration = null;
                    _wiredAccelCalibrationBlockedReason = null;
                    _wiredS4CalibrationBlockedReason = null;
                    ClearSavedCalibrationAuthority(D10DeviceKind.WirelessV05ae);
                    ClearSavedCalibrationAuthority(D10DeviceKind.WiredUsb);
                    _session.UpdateDiagnosticDisconnectedContext();
                    PublishCurrentSnapshot(MotionRuntimeState.Disconnected);
                }
                finally
                {
                    _commandGate.Release();
                }

                if (!token.IsCancellationRequested)
                {
                    await Task.Delay(300, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            _log.Error("P0U connection loop exited unexpectedly", ex);
            PublishCurrentSnapshot(MotionRuntimeState.Faulted);
        }
        finally
        {
            await CleanupAllAsync().ConfigureAwait(false);
        }
    }

    private async Task CleanupAllAsync()
    {
        await _commandGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            MotionSteeringEngine? engine = _engine;
            D10RumbleBridge? rumble = _rumble;
            WinUsbDevice? device = _device;
            _engine = null;
            _rumble = null;
            _device = null;
            _wirelessAccelCalibration = null;
            _wirelessAccelCalibrationBlockedReason = null;
            _wirelessS4CalibrationBlockedReason = null;
            _wiredAccelCalibration = null;
            _wiredAccelCalibrationBlockedReason = null;
            _wiredS4CalibrationBlockedReason = null;
            ClearSavedCalibrationAuthority(D10DeviceKind.WirelessV05ae);
            ClearSavedCalibrationAuthority(D10DeviceKind.WiredUsb);
            _calibrating = false;
            _motionWasEnabled = false;
            _profile.MotionInputEnabled = false;

            try { if (rumble is not null) await rumble.StopAsync().ConfigureAwait(false); } catch { }
            try { if (engine is not null) await engine.StopAsync().ConfigureAwait(false); } catch { }
            try { if (_virtualOutput is not null) { _virtualOutput.Neutralize(); _session.LastOutputState = D10GamepadState.Neutral; } } catch { }
            try { if (rumble is not null) await rumble.DisposeAsync().ConfigureAwait(false); } catch { }
            try { if (engine is not null) await engine.DisposeAsync().ConfigureAwait(false); } catch { }
            try { device?.Dispose(); } catch { }
            _session.UpdateDiagnosticDisconnectedContext();
            try { _virtualOutput?.Dispose(); } catch { }
            _virtualOutput = null;
        }
        finally
        {
            _commandGate.Release();
        }
    }

    private void RefreshSavedCalibration(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile)
    {
        if (deviceKind == D10DeviceKind.WirelessV05ae)
        {
            // Clear branch authority without resolving a scope. In particular, a blocked hardware
            // ruler must never be collapsed to the legacy /8192 scope merely because its in-memory
            // calibration object is null.
            ClearSavedCalibrationAuthority(D10DeviceKind.WirelessV05ae);
            _wirelessS4CalibrationBlockedReason = null;
            _engine?.RestoreThreeDimensionalCenterCalibration(null);
            _session.ThreeDimensionalCalibration = null;

            if (!string.IsNullOrWhiteSpace(_wirelessAccelCalibrationBlockedReason))
            {
                return;
            }

            WirelessS4CalibrationLoadResult result =
                _calibrations.LoadWirelessS4(deviceIdentity, _wirelessAccelCalibration);
            switch (result.State)
            {
                case WirelessS4CalibrationLoadState.Loaded:
                    WirelessS4Calibration loaded = result.Calibration
                        ?? throw new InvalidOperationException("2.4G S4 LoadState=Loaded 但未返回完整中心校准。");
                    SetSavedCalibration(
                        deviceKind,
                        deviceIdentity,
                        profile,
                        loaded.LegacyCalibration,
                        loaded.ThreeDimensionalCalibration);
                    _engine?.RestoreThreeDimensionalCenterCalibration(loaded.ThreeDimensionalCalibration);
                    _session.ThreeDimensionalCalibration = loaded.ThreeDimensionalCalibration;
                    break;
                case WirelessS4CalibrationLoadState.Absent:
                    break;
                case WirelessS4CalibrationLoadState.Blocked:
                    _wirelessS4CalibrationBlockedReason =
                        result.Error ?? "2.4G S4完整中心校准不可用；为避免覆盖现有持久化证据，本次禁止重新标定写盘。";
                    _log.Warning(_wirelessS4CalibrationBlockedReason);
                    break;
                default:
                    throw new InvalidOperationException("未知2.4G S4完整中心校准加载状态。");
            }
            return;
        }

        ClearSavedCalibrationAuthority(D10DeviceKind.WiredUsb);
        _wiredS4CalibrationBlockedReason = null;
        _engine?.RestoreThreeDimensionalCenterCalibration(null);
        _session.ThreeDimensionalCalibration = null;

        if (!string.IsNullOrWhiteSpace(_wiredAccelCalibrationBlockedReason) ||
            _wiredAccelCalibration is null ||
            !_wiredAccelCalibration.ProductEligible)
        {
            return;
        }

        WiredS4CalibrationLoadResult wiredResult =
            _calibrations.LoadWiredS4(deviceIdentity, _wiredAccelCalibration);
        switch (wiredResult.State)
        {
            case WiredS4CalibrationLoadState.Loaded:
                WiredS4Calibration loaded = wiredResult.Calibration
                    ?? throw new InvalidOperationException("有线 S4 LoadState=Loaded 但未返回完整中心校准。");
                SetSavedCalibration(
                    deviceKind,
                    deviceIdentity,
                    profile,
                    loaded.LegacyCalibration,
                    loaded.ThreeDimensionalCalibration);
                _engine?.RestoreThreeDimensionalCenterCalibration(loaded.ThreeDimensionalCalibration);
                _session.ThreeDimensionalCalibration = loaded.ThreeDimensionalCalibration;
                break;
            case WiredS4CalibrationLoadState.Absent:
                break;
            case WiredS4CalibrationLoadState.Blocked:
                _wiredS4CalibrationBlockedReason =
                    wiredResult.Error ?? "有线 S4完整中心校准不可用；为避免覆盖现有持久化证据，本次禁止重新标定写盘。";
                _log.Warning(_wiredS4CalibrationBlockedReason);
                break;
            default:
                throw new InvalidOperationException("未知有线 S4完整中心校准加载状态。");
        }
    }

    private string? TryGetCurrentCalibrationScopeToken(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile)
    {
        if (deviceKind == D10DeviceKind.WiredUsb)
        {
            if (!string.IsNullOrWhiteSpace(_wiredAccelCalibrationBlockedReason) ||
                !string.IsNullOrWhiteSpace(_wiredS4CalibrationBlockedReason) ||
                _wiredAccelCalibration is null ||
                !_wiredAccelCalibration.ProductEligible)
            {
                return null;
            }
            return _calibrations.GetWiredS4ScopeToken(deviceIdentity, _wiredAccelCalibration);
        }
        if (!string.IsNullOrWhiteSpace(_wirelessAccelCalibrationBlockedReason) ||
            !string.IsNullOrWhiteSpace(_wirelessS4CalibrationBlockedReason))
        {
            return null;
        }
        return _calibrations.GetWirelessS4ScopeToken(deviceIdentity, _wirelessAccelCalibration);
    }

    private bool HasSavedCalibration(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile)
    {
        string? scopeToken = TryGetCurrentCalibrationScopeToken(deviceKind, deviceIdentity, profile);
        if (scopeToken is null)
        {
            return false;
        }

        lock (_calibrationGate)
        {
            return deviceKind == D10DeviceKind.WiredUsb
                ? string.Equals(_wiredCalibrationScopeToken, scopeToken, StringComparison.Ordinal) && _wiredCalibration.HasValue
                : string.Equals(_wirelessCalibrationScopeToken, scopeToken, StringComparison.Ordinal) && _wirelessCalibration.HasValue;
        }
    }

    private bool TryGetSavedCalibration(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        out CalibrationResult calibration)
    {
        string? scopeToken = TryGetCurrentCalibrationScopeToken(deviceKind, deviceIdentity, profile);
        if (scopeToken is null)
        {
            calibration = default;
            return false;
        }

        lock (_calibrationGate)
        {
            CalibrationResult? value = deviceKind == D10DeviceKind.WiredUsb
                ? string.Equals(_wiredCalibrationScopeToken, scopeToken, StringComparison.Ordinal) ? _wiredCalibration : null
                : string.Equals(_wirelessCalibrationScopeToken, scopeToken, StringComparison.Ordinal) ? _wirelessCalibration : null;
            if (value.HasValue)
            {
                calibration = value.Value;
                return true;
            }
        }

        calibration = default;
        return false;
    }

    private void SetSavedCalibration(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        CalibrationResult calibration,
        ThreeDimensionalCenterCalibration? threeDimensionalCalibration = null)
    {
        SetSavedCalibrationNullable(
            deviceKind,
            deviceIdentity,
            profile,
            calibration,
            threeDimensionalCalibration);
    }

    private void SetSavedCalibrationNullable(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        CalibrationResult? calibration,
        ThreeDimensionalCenterCalibration? threeDimensionalCalibration = null)
    {
        if (!calibration.HasValue)
        {
            ClearSavedCalibrationAuthority(deviceKind);
            return;
        }
        if (!threeDimensionalCalibration.HasValue)
        {
            throw new InvalidOperationException(
                deviceKind == D10DeviceKind.WiredUsb
                    ? "不能把缺少3D companion的有线校准发布为完整已保存 S4 authority。"
                    : "不能把缺少3D companion的2.4G校准发布为完整已保存 S4 authority。");
        }

        if (deviceKind == D10DeviceKind.WiredUsb)
        {
            ThrowIfWiredHardwareCalibrationBlocked();
            ThrowIfWiredS4CalibrationBlocked();
            if (_wiredAccelCalibration is null || !_wiredAccelCalibration.ProductEligible)
                throw new InvalidOperationException("有线正式硬件校准 authority 缺失，不能发布完整 S4 authority。");
            var fullCalibration = new WiredS4Calibration(
                calibration.Value,
                threeDimensionalCalibration.Value);
            MotionCalibrationRepository.ValidateWiredS4Calibration(fullCalibration);
            string wiredScopeToken = _calibrations.GetWiredS4ScopeToken(
                deviceIdentity,
                _wiredAccelCalibration);
            lock (_calibrationGate)
            {
                _wiredCalibration = calibration;
                _wiredCalibrationScopeToken = wiredScopeToken;
            }
            return;
        }

        ThrowIfWirelessHardwareCalibrationBlocked();
        ThrowIfWirelessS4CalibrationBlocked();
        var wirelessFullCalibration = new WirelessS4Calibration(
            calibration.Value,
            threeDimensionalCalibration.Value);
        MotionCalibrationRepository.ValidateWirelessS4Calibration(wirelessFullCalibration);
        string wirelessScopeToken =
            _calibrations.GetWirelessS4ScopeToken(deviceIdentity, _wirelessAccelCalibration);
        lock (_calibrationGate)
        {
            _wirelessCalibration = calibration;
            _wirelessCalibrationScopeToken = wirelessScopeToken;
        }
    }

    private void ClearSavedCalibrationAuthority(D10DeviceKind deviceKind)
    {
        lock (_calibrationGate)
        {
            if (deviceKind == D10DeviceKind.WiredUsb)
            {
                _wiredCalibration = null;
                _wiredCalibrationScopeToken = null;
            }
            else
            {
                _wirelessCalibration = null;
                _wirelessCalibrationScopeToken = null;
            }
        }
    }

    private static WirelessS4Calibration? BuildWirelessS4CalibrationOrNull(
        CalibrationResult? calibration,
        ThreeDimensionalCenterCalibration? threeDimensionalCalibration)
    {
        if (!calibration.HasValue && !threeDimensionalCalibration.HasValue)
        {
            return null;
        }
        if (!calibration.HasValue || !threeDimensionalCalibration.HasValue)
        {
            throw new InvalidOperationException("2.4G S4事务快照中的 legacy/3D 持久化 authority 不完整。");
        }
        var fullCalibration = new WirelessS4Calibration(
            calibration.Value,
            threeDimensionalCalibration.Value);
        MotionCalibrationRepository.ValidateWirelessS4Calibration(fullCalibration);
        return fullCalibration;
    }

    private static WiredS4Calibration? BuildWiredS4CalibrationOrNull(
        CalibrationResult? calibration,
        ThreeDimensionalCenterCalibration? threeDimensionalCalibration)
    {
        if (!calibration.HasValue && !threeDimensionalCalibration.HasValue)
            return null;
        if (!calibration.HasValue || !threeDimensionalCalibration.HasValue)
            throw new InvalidOperationException("有线 S4事务快照中的 legacy/3D 持久化 authority 不完整。");
        var fullCalibration = new WiredS4Calibration(
            calibration.Value,
            threeDimensionalCalibration.Value);
        MotionCalibrationRepository.ValidateWiredS4Calibration(fullCalibration);
        return fullCalibration;
    }

    private WirelessAccelCalibration? GetWirelessAccelCalibration(D10DeviceKind deviceKind) =>
        deviceKind == D10DeviceKind.WirelessV05ae ? _wirelessAccelCalibration : null;

    private WiredAccelCalibration? GetWiredAccelCalibration(D10DeviceKind deviceKind) =>
        deviceKind == D10DeviceKind.WiredUsb ? _wiredAccelCalibration : null;

    private void LoadWiredAccelCalibrationForConnection(
        D10DeviceKind deviceKind,
        string deviceIdentity)
    {
        _wiredAccelCalibration = null;
        _wiredAccelCalibrationBlockedReason = null;

        if (Volatile.Read(ref _wiredHardwareCalibrationPendingRestart))
        {
            if (deviceKind == D10DeviceKind.WiredUsb)
            {
                _log.Info("New wired three-axis hardware calibration was written. The current Service lifetime remains PendingRestart, so reconnecting the device will not load the new calibration. Fully exit and reopen the application.");
            }
            return;
        }

        _wiredHardwareCalibrationPendingAuthorityId = null;
        _wiredHardwareCalibrationPendingOrigin = WiredHardwareCalibrationOrigin.None;
        _wiredHardwareCalibrationPendingCalibratedAt = null;
        if (deviceKind != D10DeviceKind.WiredUsb)
            return;

        WiredAccelCalibrationLoadResult result = _wiredAccelCalibrations.Load(deviceIdentity);
        switch (result.State)
        {
            case WiredAccelCalibrationLoadState.Loaded:
                _wiredAccelCalibration = result.Calibration
                    ?? throw new InvalidOperationException("有线三轴硬件校准 LoadState=Loaded 但未返回校准参数。");
                _log.Info(
                    $"Wired three-axis hardware calibration bound to the current session: Fingerprint={_wiredAccelCalibration.Fingerprint}, " +
                    $"Origin={_wiredAccelCalibration.Origin}, ProductEligible={_wiredAccelCalibration.ProductEligible}.");
                break;
            case WiredAccelCalibrationLoadState.Absent:
                _log.Info("The current wired D10 has no formal Guided three-axis hardware calibration. The legacy MotionProfile calibration is retained only for internal compatibility and does not satisfy P-A3 user-facing six-axis eligibility.");
                break;
            case WiredAccelCalibrationLoadState.Blocked:
                _wiredAccelCalibrationBlockedReason =
                    result.Error ?? "有线三轴硬件校准不可用；为避免静默退回 legacy 尺子，六轴体感已关闭。";
                _log.Warning(_wiredAccelCalibrationBlockedReason);
                break;
            default:
                throw new InvalidOperationException("未知有线三轴硬件校准加载状态。");
        }
    }

    private void ThrowIfWiredHardwareCalibrationBlocked()
    {
        if (!string.IsNullOrWhiteSpace(_wiredAccelCalibrationBlockedReason))
            throw new InvalidOperationException(_wiredAccelCalibrationBlockedReason);
    }

    private void ThrowIfWiredHardwareCalibrationProductEligible()
    {
        ThrowIfWiredHardwareCalibrationBlocked();
        if (_wiredHardwareCalibrationPendingRestart)
            throw new InvalidOperationException("新的有线三轴硬件校准已写入但尚未重新加载；请完整退出并重新打开程序。");
        if (_wiredAccelCalibration is null || !_wiredAccelCalibration.ProductEligible)
            throw new InvalidOperationException("请先完成“校准有线手柄三轴硬件”，再启用或重新标定体感转向。");
    }

    private void ThrowIfWiredS4CalibrationBlocked()
    {
        if (!string.IsNullOrWhiteSpace(_wiredS4CalibrationBlockedReason))
            throw new InvalidOperationException(_wiredS4CalibrationBlockedReason);
    }

    private void LoadWirelessAccelCalibrationForConnection(
        D10DeviceKind deviceKind,
        string deviceIdentity)
    {
        _wirelessAccelCalibration = null;
        _wirelessAccelCalibrationBlockedReason = null;

        // PendingRestart is a Service-lifetime boundary, not merely a connection-lifetime flag.
        // A device disconnect/reconnect in the same Service process must not load the newly
        // committed ruler and silently bypass the required full restart.
        if (Volatile.Read(ref _wirelessHardwareCalibrationPendingRestart))
        {
            if (deviceKind == D10DeviceKind.WirelessV05ae)
            {
                _log.Info("New 2.4G three-axis hardware calibration was written. The current Service lifetime remains PendingRestart, so reconnecting the device will not load the new calibration. Fully exit and reopen the application.");
            }
            return;
        }

        _wirelessHardwareCalibrationPendingAuthorityId = null;
        _wirelessHardwareCalibrationPendingOrigin = WirelessHardwareCalibrationOrigin.None;
        _wirelessHardwareCalibrationPendingCalibratedAt = null;
        if (deviceKind != D10DeviceKind.WirelessV05ae)
        {
            return;
        }

        WirelessAccelCalibrationLoadResult result = _wirelessAccelCalibrations.Load(deviceIdentity);
        switch (result.State)
        {
            case WirelessAccelCalibrationLoadState.Loaded:
                _wirelessAccelCalibration = result.Calibration
                    ?? throw new InvalidOperationException("无线三轴硬件校准 LoadState=Loaded 但未返回校准参数。");
                _log.Info(
                    $"2.4G three-axis hardware calibration bound to the current session: Fingerprint={_wirelessAccelCalibration.Fingerprint}, " +
                    $"Origin={_wirelessAccelCalibration.Origin}, ProductEligible={_wirelessAccelCalibration.ProductEligible}.");
                break;
            case WirelessAccelCalibrationLoadState.Absent:
                _log.Info("The current 2.4G receiver/pairing has no formal Guided three-axis hardware calibration. Legacy /8192 is retained only for internal compatibility and does not satisfy formal user-facing six-axis eligibility.");
                break;
            case WirelessAccelCalibrationLoadState.Blocked:
                _wirelessAccelCalibrationBlockedReason =
                    result.Error ?? "2.4G三轴硬件校准不可用；为避免静默换回不同尺子，六轴体感已关闭。";
                _log.Warning(_wirelessAccelCalibrationBlockedReason);
                break;
            default:
                throw new InvalidOperationException("未知无线三轴硬件校准加载状态。");
        }
    }

    private void ThrowIfWirelessHardwareCalibrationBlocked()
    {
        if (!string.IsNullOrWhiteSpace(_wirelessAccelCalibrationBlockedReason))
        {
            throw new InvalidOperationException(_wirelessAccelCalibrationBlockedReason);
        }
    }

    private void ThrowIfWirelessHardwareCalibrationProductEligible()
    {
        ThrowIfWirelessHardwareCalibrationBlocked();
        if (_wirelessHardwareCalibrationPendingRestart)
            throw new InvalidOperationException("新的2.4G三轴硬件校准已写入但尚未重新加载；请完整退出并重新打开程序。");
        if (_wirelessAccelCalibration is null || !_wirelessAccelCalibration.ProductEligible)
            throw new InvalidOperationException("请先完成“校准 2.4G 手柄三轴硬件”，再启用或重新标定体感转向。");
    }

    private void ThrowIfWirelessS4CalibrationBlocked()
    {
        if (!string.IsNullOrWhiteSpace(_wirelessS4CalibrationBlockedReason))
        {
            throw new InvalidOperationException(_wirelessS4CalibrationBlockedReason);
        }
    }

    private static string GetCalibrationDeviceIdentity(WinUsbDevice device)
    {
        if (!string.IsNullOrWhiteSpace(device.Path.InstanceId))
        {
            return "INSTANCE:" + device.Path.InstanceId;
        }

        if (!string.IsNullOrWhiteSpace(device.Path.DevicePath))
        {
            // SetupDiGetDeviceInstanceId should normally succeed. A DevicePath fallback keeps
            // ordinary controller use available on unusual systems while still preventing a
            // transport-global calibration from leaking to another D10.
            return "PATH:" + device.Path.DevicePath;
        }

        throw new InvalidOperationException("D10 缺少可用于六轴校准绑定的设备身份。");
    }

    private static string GetCalibrationBranchName(D10DeviceKind deviceKind) =>
        deviceKind == D10DeviceKind.WiredUsb ? "Wired/有线" : "Wireless/2.4G";

    private void HandleShortcutGesture(D10ShortcutGesture gesture)
    {
        Volatile.Write(
            ref _lastShortcutGestureMode,
            gesture.Mode == D10ShortcutGestureMode.Long
                ? (int)D10ShortcutGestureModeSnapshot.Long
                : (int)D10ShortcutGestureModeSnapshot.Short);
        Volatile.Write(
            ref _lastShortcutGestureDirection,
            gesture.Direction switch
            {
                D10ShortcutDirection.Up => (int)D10ShortcutDirectionSnapshot.Up,
                D10ShortcutDirection.Right => (int)D10ShortcutDirectionSnapshot.Right,
                D10ShortcutDirection.Down => (int)D10ShortcutDirectionSnapshot.Down,
                D10ShortcutDirection.Left => (int)D10ShortcutDirectionSnapshot.Left,
                _ => (int)D10ShortcutDirectionSnapshot.None
            });
        long sequence = Interlocked.Increment(ref _shortcutGestureSequence);
        _log.Info($"Detected M+direction shortcut: {gesture.Mode}/{gesture.Direction}, Seq={sequence}.");
        PublishCurrentSnapshot();
    }

    private Task[] BeginDiagnosticIoShutdown()
    {
        lock (_diagnosticIoGate)
        {
            _diagnosticIoClosing = true;
            _session.DisableEngineeringFullCapture();
            bool discardedUnexportedEngineering =
                _session.HasEngineeringFullCaptureData &&
                (_feedbackExportTask is null || _feedbackExportTask.IsCompleted);
            if (discardedUnexportedEngineering)
            {
                _log.Warning("Unexported Engineering Diagnostics data remains while the runtime is shutting down; Shutdown/PrepareOfficialMode will not automatically retry or generate an export.");
            }

            var pending = new List<Task>(2);
            if (_diagnosticCaptureTask is not null && !_diagnosticCaptureTask.IsCompleted)
            {
                pending.Add(_diagnosticCaptureTask);
            }
            if (_feedbackExportTask is not null && !_feedbackExportTask.IsCompleted)
            {
                pending.Add(_feedbackExportTask);
            }
            return pending.ToArray();
        }
    }

    private bool QueueEngineeringExportLocked()
    {
        if (!_session.HasEngineeringFullCaptureData)
        {
            return false;
        }
        if (_feedbackExportTask is { IsCompleted: false })
        {
            return true;
        }

        MotionSteeringSession session = _session;
        long operationSequence = Interlocked.Increment(ref _diagnosticOperationSequence);
        UpdateDiagnosticStatus(
            operationSequence,
            trigger: "EngineeringCapture",
            setTrigger: true,
            error: null,
            setError: true);
        try
        {
            _feedbackExportTask = Task.Run(() => ExportEngineeringCaptureCore(session, operationSequence));
            return true;
        }
        catch (Exception ex)
        {
            _feedbackExportTask = null;
            UpdateDiagnosticStatus(operationSequence, error: ex.Message, setError: true);
            _log.Error("Engineering Diagnostics export task failed to start", ex);
            throw new InvalidOperationException("Engineering Diagnostics 导出任务提交失败；采集数据已保留，可重试。", ex);
        }
    }

    private void ExportEngineeringCaptureCore(MotionSteeringSession session, long operationSequence)
    {
        try
        {
            string outputRoot = Path.Combine(GetDiagnosticOutputRoot(), "Engineering");
            Directory.CreateDirectory(outputRoot);
            string feedbackPath = session.WriteAll(outputRoot);
            session.ClearEngineeringFullCaptureAfterSuccessfulExport();
            UpdateDiagnosticStatus(
                operationSequence,
                trigger: "EngineeringCapture",
                setTrigger: true,
                exportPath: feedbackPath,
                setExportPath: true,
                error: null,
                setError: true);
            _log.Info($"Engineering Diagnostics exported: {feedbackPath}");
        }
        catch (Exception ex)
        {
            UpdateDiagnosticStatus(
                operationSequence,
                trigger: "EngineeringCapture",
                setTrigger: true,
                error: ex.Message,
                setError: true);
            _log.Error("Engineering Diagnostics export failed; captured data retained for explicit retry", ex);
        }
        finally
        {
            PublishCurrentSnapshot();
        }
    }

    private (double Ep81AgeMs, bool Ep81Ready, bool SessionHealthy, bool MotionInputEnabled,
        bool Ep83Ready, bool MotionEnabled) ReadRuntimeReadiness(MotionSteeringSession session,
        MotionSteeringEngine? engine, D10RumbleBridge? rumble, WinUsbDevice? device, long now)
    {
        long ep81Qpc = Volatile.Read(ref session.LastValidEp81Qpc);
        double ep81AgeMs = ep81Qpc == 0 ? double.PositiveInfinity : (now - ep81Qpc) * 1000.0 / Stopwatch.Frequency;
        bool ep81Ready = device is not null && ep81AgeMs <= _profile.Ep81NeutralTimeoutMs;
        bool sessionHealthy =
            device is not null &&
            engine is not null &&
            !engine.CriticalCompletion.IsCompleted &&
            rumble is { IsHealthy: true };
        ep81Ready &= sessionHealthy;
        bool motionInputEnabled = sessionHealthy && engine?.IsMotionInputEnabled == true;
        bool ep83Ready = sessionHealthy && motionInputEnabled &&
            engine?.HasFreshMotionForCurrentInputGeneration(_profile.Ep83MotionFallbackTimeoutMs) == true;
        bool motionEnabled = sessionHealthy && engine?.IsMotionOverrideEnabled == true;
        return (ep81AgeMs, ep81Ready, sessionHealthy, motionInputEnabled, ep83Ready, motionEnabled);
    }

    public LivePreviewSnapshot GetLivePreview()
    {
        // Full-state publication owns runtime transitions, including explicitly forced states.
        RuntimeSnapshot published = Snapshot;
        MotionRuntimeState state = published.State;
        long now = Stopwatch.GetTimestamp();
        if (state is MotionRuntimeState.Stopping or MotionRuntimeState.Faulted or MotionRuntimeState.Disconnected)
            return LivePreviewSnapshot.FromSnapshot(published) with { SampleTimestamp = now };

        MotionSteeringSession session = _session;
        MotionSteeringEngine? engine = _engine;
        D10RumbleBridge? rumble = _rumble;
        WinUsbDevice? device = _device;
        MotionSourceRecord? sourceRecord = Volatile.Read(ref session.LastMotionSourceRecord);
        AccelDiagnosticObservation sourceAccel =
            sourceRecord is not null && device is not null
                ? AccelObservationInterpreter.GetAccelDiagnosticObservation(
                    sourceRecord.Axes,
                    _profile,
                    device.Kind,
                    GetWirelessAccelCalibration(device.Kind),
                    GetWiredAccelCalibration(device.Kind))
                : default;

        var (_, ep81Ready, sessionHealthy, _, ep83Ready, motionEnabled) = ReadRuntimeReadiness(session, engine, rumble, device, now);
        long ep83Qpc = Volatile.Read(ref session.LastValidEp83Qpc);
        double ep83AgeMs = ep83Qpc == 0 ? double.PositiveInfinity : (now - ep83Qpc) * 1000.0 / Stopwatch.Frequency;
        var live = engine?.GetLivePreviewState() ?? default;
        SteeringSample sample = live.Sample;
        var activation = live.Activation;
        var triggers = ep81Ready ? live.Triggers : default;
        D10GamepadState motionTargets = motionEnabled ? live.Targets : D10GamepadState.Neutral;
        D10GamepadState physical = ep81Ready ? live.Physical : D10GamepadState.Neutral;
        D10GamepadState applied = engine?.GetLastOutputState() ?? session.LastOutputState;

        return new LivePreviewSnapshot
        {
            State = state,
            RumbleBridgeActive = rumble is { IsHealthy: true },
            RumbleRequestedLarge = rumble?.RequestedLargeMotor ?? 0,
            RumbleRequestedSmall = rumble?.RequestedSmallMotor ?? 0,
            RumbleLargeMotor = rumble?.CurrentLargeMotor ?? 0,
            RumbleSmallMotor = rumble?.CurrentSmallMotor ?? 0,
            RumbleOutputSource = rumble?.OutputSource ?? "Game",
            Ep81Ready = ep81Ready,
            Ep83Ready = ep83Ready,
            VirtualControllerConnected = sessionHealthy && _virtualOutput is not null,
            MouseMotionMode = _profile.MouseMotionMode,
            MotionMode = _profile.MotionMode,
            GyroStickRightStick = _profile.GyroStickRightStick,
            MouseValidInputs = sessionHealthy ? activation.Valid : 0,
            MouseRawLT = ep81Ready ? activation.LT : (byte)0,
            MouseRawRT = ep81Ready ? activation.RT : (byte)0,
            LeftTriggerRuntime = triggers.Left,
            RightTriggerRuntime = triggers.Right,
            MouseOutputPermitted = motionEnabled && activation.Permitted,
            MouseVelocityX = motionEnabled && activation.Permitted && _profile.MouseMotionMode ? activation.VelocityX : 0,
            MouseVelocityY = motionEnabled && activation.Permitted && _profile.MouseMotionMode ? activation.VelocityY : 0,
            MouseDeltaX = motionEnabled && activation.Permitted && _profile.MouseMotionMode ? live.Mouse.DX : 0,
            MouseDeltaY = motionEnabled && activation.Permitted && _profile.MouseMotionMode ? live.Mouse.DY : 0,
            MotionOverrideEnabled = motionEnabled,
            TiltRightStick = _profile.TiltRightStick,
            TiltHorizontalEnabled = _profile.MotionMode == MotionOutputMode.Tilt && _profile.TiltHorizontalEnabled,
            TiltVerticalEnabled = _profile.MotionMode == MotionOutputMode.Tilt && _profile.TiltVerticalEnabled,
            VerticalAngleDegrees = sample.VerticalAngleDegrees,
            CalibrationProgress = _calibrationProgress,
            CalibrationSamples = _calibrationSamples,
            ControlAngleDegrees = sample.ControlAngleDegrees,
            FilteredAngleDegrees = sample.FilteredAngleDegrees,
            VelocityLeadGateActive = sample.VelocityLeadGateActive,
            VelocityLeadAngleDegrees = sample.VelocityLeadAngleDegrees,
            SteeringCurveName = string.IsNullOrWhiteSpace(sample.SteeringCurveName) ? "MidRangeBoost" : sample.SteeringCurveName,
            SteeringLinearNormalized = sample.SteeringLinearNormalized,
            SteeringCurveBoost = sample.SteeringCurveBoost,
            SteeringNormalized = sample.SteeringNormalized,
            GyroRateDegreesPerSecond = sample.GyroRateDegreesPerSecond,
            AccelMagnitudeG = sample.AccelMagnitudeG,
            RawDeltaTimeSeconds = sample.RawDeltaTimeSeconds,
            UsedDeltaTimeSeconds = sample.UsedDeltaTimeSeconds,
            MotionAxG = sourceAccel.Current.AxG,
            MotionAyG = sourceAccel.Current.AyG,
            MotionAzG = sourceAccel.Current.AzG,
            MotionProjectedAngleRawDegrees = sourceAccel.Current.AngleDegrees,
            MotionPlanarAxAzAngleDegrees = sourceAccel.PlanarAxAzAngleDegrees,
            MotionPitchAngleDegrees = sourceAccel.PitchAngleDegrees,
            TargetLx = motionTargets.LeftThumbX,
            TargetLy = motionTargets.LeftThumbY,
            TargetRx = motionTargets.RightThumbX,
            TargetRy = motionTargets.RightThumbY,
            AppliedLx = applied.LeftThumbX,
            AppliedLy = applied.LeftThumbY,
            AppliedRx = applied.RightThumbX,
            AppliedRy = applied.RightThumbY,
            PhysicalLx = physical.LeftThumbX,
            PhysicalLy = physical.LeftThumbY,
            PhysicalRx = physical.RightThumbX,
            PhysicalRy = physical.RightThumbY,
            TrajectoryState = string.IsNullOrWhiteSpace(sample.TrajectoryState) ? "—" : sample.TrajectoryState,
            TrajectoryResidualDps = sample.TrajectoryResidualDps,
            VibrationRmsDps = sample.VibrationRmsDps,
            VibrationStrength = sample.VibrationStrength,
            BaseVibrationGain = sample.BaseVibrationGain == 0.0 ? 1.0 : sample.BaseVibrationGain,
            LeadVibrationGain = sample.LeadVibrationGain == 0.0 ? 1.0 : sample.LeadVibrationGain,
            LastMotionConsumerSourceAgeMilliseconds = Volatile.Read(ref session.LastMotionConsumerSourceAgeMicroseconds) / 1000.0,
            LastMotionConsumerIntervalMilliseconds = Volatile.Read(ref session.LastMotionConsumerIntervalMicroseconds) / 1000.0,
            LastTargetAgeMilliseconds = ep83AgeMs is > 100000 ? 0.0 : ep83AgeMs,
            SampleTimestamp = now
        };
    }

    private void PublishCurrentSnapshot(MotionRuntimeState? forcedState = null)
    {
        MotionSteeringSession session = _session;
        MotionSteeringEngine? engine = _engine;
        D10RumbleBridge? rumble = _rumble;
        WinUsbDevice? device = _device;
        SteeringSample sample = session.LastMotionSample;
        MotionSourceRecord? sourceRecord = Volatile.Read(ref session.LastMotionSourceRecord);
        AccelDiagnosticObservation sourceAccel =
            sourceRecord is not null && device is not null
                ? AccelObservationInterpreter.GetAccelDiagnosticObservation(
                    sourceRecord.Axes,
                    _profile,
                    device.Kind,
                    GetWirelessAccelCalibration(device.Kind),
                    GetWiredAccelCalibration(device.Kind))
                : default;
        CalibrationResult calibration = session.Calibration;

        long now = Stopwatch.GetTimestamp();
        var (ep81AgeMs, ep81Ready, sessionHealthy, motionInputEnabled, ep83Ready, motionEnabled) =
            ReadRuntimeReadiness(session, engine, rumble, device, now);
        long ep83Qpc = Volatile.Read(ref session.LastValidEp83Qpc);
        // Raw EP83 age is diagnostic-only. Readiness remains generation-aware.
        double ep83AgeMs = ep83Qpc == 0 ? double.PositiveInfinity : (now - ep83Qpc) * 1000.0 / Stopwatch.Frequency;
        var activation = engine?.GetMouseActivationSnapshot() ?? default;
        (TriggerRuntimeSnapshot Left, TriggerRuntimeSnapshot Right) triggers = ep81Ready ? engine!.GetTriggerSnapshot() : default;
        D10GamepadState motionTargets = motionEnabled ? engine!.GetMotionTargets() : D10GamepadState.Neutral;
        D10GamepadState physical = ep81Ready ? engine!.GetLastPhysicalState() : D10GamepadState.Neutral;
        D10GamepadState applied = engine?.GetLastOutputState() ?? session.LastOutputState;

        MotionRuntimeState state = forcedState ??
            (device is not null && !sessionHealthy ? MotionRuntimeState.Faulted :
             _calibrating ? MotionRuntimeState.Calibrating :
             motionEnabled ? MotionRuntimeState.Running :
             sessionHealthy ? MotionRuntimeState.Connected :
             MotionRuntimeState.Disconnected);

        ulong validEp81 = ToUInt64(Interlocked.Read(ref session.ValidEp81Reports));
        ulong validEp83 = ToUInt64(Interlocked.Read(ref session.ValidEp83Reports));
        ulong outputCount = ToUInt64(Interlocked.Read(ref session.OutputSubmissions));
        ulong motionCount = ToUInt64(Interlocked.Read(ref session.MotionUpdates));
        ulong timeoutCount = ToUInt64(
            Interlocked.Read(ref session.Ep81ReadTimeouts) + Interlocked.Read(ref session.Ep83ReadTimeouts));
        ulong errorCount = ToUInt64(
            Interlocked.Read(ref session.Ep81ReadErrors) +
            Interlocked.Read(ref session.Ep83ReadErrors) +
            Interlocked.Read(ref session.RumbleWriteErrors));

        string? diagnosticTrigger;
        string? diagnosticExport;
        string? diagnosticError;
        lock (_diagnosticStatusGate)
        {
            diagnosticTrigger = _lastDiagnosticTrigger;
            diagnosticExport = _lastDiagnosticExport;
            diagnosticError = _lastDiagnosticError;
        }

        bool wirelessHardwareCalibrationPendingRestart =
            Volatile.Read(ref _wirelessHardwareCalibrationPendingRestart);
        bool wiredHardwareCalibrationPendingRestart =
            Volatile.Read(ref _wiredHardwareCalibrationPendingRestart);

        var snapshot = new RuntimeSnapshot
        {
            DriverMode = "WinUSB",
            ConnectionKind = device?.KindText ?? "Unknown",
            IsWirelessDevice = device?.Kind == D10DeviceKind.WirelessV05ae,
            MotionSource = session.MotionSourceName,
            VirtualControllerConnected = _virtualOutput is not null,
            RumbleBridgeActive = rumble is { IsHealthy: true },
            RumbleRequestedLarge = rumble?.RequestedLargeMotor ?? 0,
            RumbleRequestedSmall = rumble?.RequestedSmallMotor ?? 0,
            RumbleOutputSource = rumble?.OutputSource ?? "Game",
            RumbleLargeMotor = rumble?.CurrentLargeMotor ?? 0,
            RumbleSmallMotor = rumble?.CurrentSmallMotor ?? 0,
            RumbleFeedbackCount = ToUInt64(Interlocked.Read(ref session.RumbleFeedbackEvents)),
            RumbleWriteCount = ToUInt64(Interlocked.Read(ref session.RumbleWrites)),
            RumbleWriteErrorCount = ToUInt64(Interlocked.Read(ref session.RumbleWriteErrors)),
            Ep81ReportCount = validEp81,
            Ep83ReportCount = validEp83,
            C05AReportCount = ToUInt64(Interlocked.Read(ref session.C05AReports)),
            C05CReportCount = ToUInt64(Interlocked.Read(ref session.C05CReports)),
            WirelessRollingDeltaTotal = ToUInt64(Interlocked.Read(ref session.WirelessRollingDeltaTotal)),
            WirelessRollingCounter = Volatile.Read(ref session.LastWirelessRollingCounter),
            WirelessTimerType = session.WirelessTimerType,
            WirelessTimerCreationError = Volatile.Read(ref session.WirelessTimerCreationError),
            WirelessExecutedSlotCount = ToUInt64(Interlocked.Read(ref session.WirelessExecutedSlots)),
            WirelessFailedRequestSlotCount = ToUInt64(Interlocked.Read(ref session.WirelessFailedRequestSlots)),
            WirelessSkippedSlotCount = ToUInt64(Interlocked.Read(ref session.WirelessSkippedSlots)),
            WirelessSkippedMotionSlotCount = ToUInt64(Interlocked.Read(ref session.WirelessSkipped5ASlots)),
            WirelessSkippedSpecialSlotCount = ToUInt64(Interlocked.Read(ref session.WirelessSkipped5CSlots)),
            WirelessConfigurationGeneration = ToUInt64(Volatile.Read(ref session.WirelessConfigurationGeneration)),
            SpecialM = session.LastSpecialButtons.M,
            SpecialM1 = session.LastSpecialButtons.M1,
            SpecialM2 = session.LastSpecialButtons.M2,
            ShortcutGestureSequence = ToUInt64(Interlocked.Read(ref _shortcutGestureSequence)),
            ShortcutGestureMode = (D10ShortcutGestureModeSnapshot)Volatile.Read(ref _lastShortcutGestureMode),
            ShortcutGestureDirection = (D10ShortcutDirectionSnapshot)Volatile.Read(ref _lastShortcutGestureDirection),
            MotionUpdateCount = motionCount,
            MotionSourceSamplesOverwrittenBeforeFusion = ToUInt64(
                Interlocked.Read(ref session.MotionSourceSamplesOverwrittenBeforeFusion)),
            LastMotionSourceSequenceGap = Volatile.Read(ref session.LastMotionSourceSequenceGap),
            LastMotionConsumerSourceAgeMilliseconds =
                Volatile.Read(ref session.LastMotionConsumerSourceAgeMicroseconds) / 1000.0,
            LastMotionConsumerIntervalMilliseconds =
                Volatile.Read(ref session.LastMotionConsumerIntervalMicroseconds) / 1000.0,
            MotionConsumerQueueDepth = checked((int)Math.Clamp(
                Interlocked.Read(ref session.MotionConsumerQueueDepth),
                0,
                int.MaxValue)),
            MotionConsumerQueueHighWatermark = checked((int)Math.Clamp(
                Interlocked.Read(ref session.MotionConsumerQueueHighWatermark),
                0,
                int.MaxValue)),
            MotionConsumerQueueWakeups = ToUInt64(
                Interlocked.Read(ref session.MotionConsumerQueueWakeups)),
            MotionConsumerQueueBatches = ToUInt64(
                Interlocked.Read(ref session.MotionConsumerQueueBatches)),
            MotionConsumerQueueMaxBatchSize = checked((int)Math.Clamp(
                Interlocked.Read(ref session.MotionConsumerQueueMaxBatchSize),
                0,
                int.MaxValue)),
            MotionAxG = sourceAccel.Current.AxG,
            MotionAyG = sourceAccel.Current.AyG,
            MotionAzG = sourceAccel.Current.AzG,
            MotionProjectedAngleRawDegrees = sourceAccel.Current.AngleDegrees,
            MotionPlanarAxAzAngleDegrees = sourceAccel.PlanarAxAzAngleDegrees,
            MotionPitchAngleDegrees = sourceAccel.PitchAngleDegrees,
            OutputSubmissionCount = outputCount,
            WatchdogNeutralizations = ToUInt64(Interlocked.Read(ref session.WatchdogNeutralizations)),
            ReconnectCount = ToUInt64(Interlocked.Read(ref session.Reconnections)),
            FirmwareShortcutsPreserved = device is not null && ep81Ready,
            HasSavedMotionCalibration = device is not null && HasSavedCalibration(device.Kind, GetCalibrationDeviceIdentity(device), _profile),
            MotionCalibrationBranch = device is null ? "None" : GetCalibrationBranchName(device.Kind),
            RequiresRecalibration = device is not null && !HasSavedCalibration(device.Kind, GetCalibrationDeviceIdentity(device), _profile),
            State = state,
            OpenedDevicePath = device?.Path.DevicePath,
            OpenedDeviceInstanceId = device?.Path.InstanceId,
            DriverOpen = sessionHealthy,
            DevicePresent = device is not null,
            Ep83Ready = ep83Ready,
            Ep81Ready = ep81Ready,
            CaptureActive = sessionHealthy,
            MotionInputEnabled = motionInputEnabled,
            WirelessHardwareCalibrationState = GetWirelessHardwareCalibrationRuntimeState(device),
            WirelessHardwareCalibrationOrigin = wirelessHardwareCalibrationPendingRestart
                ? _wirelessHardwareCalibrationPendingOrigin
                : _wirelessAccelCalibration?.Origin ?? WirelessHardwareCalibrationOrigin.None,
            WirelessHardwareCalibrationProductEligible =
                device?.Kind == D10DeviceKind.WirelessV05ae &&
                !wirelessHardwareCalibrationPendingRestart &&
                string.IsNullOrWhiteSpace(_wirelessAccelCalibrationBlockedReason) &&
                _wirelessAccelCalibration?.ProductEligible == true,
            WirelessHardwareCalibrationAuthorityId = wirelessHardwareCalibrationPendingRestart
                ? _wirelessHardwareCalibrationPendingAuthorityId
                : _wirelessAccelCalibration?.CalibrationAuthorityId,
            WirelessHardwareCalibrationCalibratedAt = wirelessHardwareCalibrationPendingRestart
                ? _wirelessHardwareCalibrationPendingCalibratedAt
                : _wirelessAccelCalibration?.CalibratedAt,
            WiredHardwareCalibrationState = GetWiredHardwareCalibrationRuntimeState(device),
            WiredHardwareCalibrationOrigin = wiredHardwareCalibrationPendingRestart
                ? _wiredHardwareCalibrationPendingOrigin
                : _wiredAccelCalibration?.Origin ?? WiredHardwareCalibrationOrigin.None,
            WiredHardwareCalibrationProductEligible =
                device?.Kind == D10DeviceKind.WiredUsb &&
                !wiredHardwareCalibrationPendingRestart &&
                string.IsNullOrWhiteSpace(_wiredAccelCalibrationBlockedReason) &&
                _wiredAccelCalibration?.ProductEligible == true,
            WiredHardwareCalibrationAuthorityId = wiredHardwareCalibrationPendingRestart
                ? _wiredHardwareCalibrationPendingAuthorityId
                : _wiredAccelCalibration?.CalibrationAuthorityId,
            WiredHardwareCalibrationCalibratedAt = wiredHardwareCalibrationPendingRestart
                ? _wiredHardwareCalibrationPendingCalibratedAt
                : _wiredAccelCalibration?.CalibratedAt,
            WirelessEp0BudgetHz = _profile.WirelessEp0BudgetHz,
            WirelessMotionTargetRateHz = motionInputEnabled
                ? Volatile.Read(ref session.WirelessMotionTargetHz)
                : 0,
            WirelessSpecialTargetRateHz = motionInputEnabled
                ? Volatile.Read(ref session.WirelessSpecialTargetHz)
                : _profile.WirelessEp0BudgetHz,
            MouseMotionMode = _profile.MouseMotionMode,
            MotionMode = _profile.MotionMode,
            GyroStickRightStick = _profile.GyroStickRightStick,
            MouseValidInputs = sessionHealthy ? activation.Valid : 0,
            MousePressedInputs = sessionHealthy ? activation.Pressed : 0,
            MouseRawLT = activation.LT,
            MouseRawRT = activation.RT,
            LeftTriggerRuntime = triggers.Left,
            RightTriggerRuntime = triggers.Right,
            MouseOutputPermitted = motionEnabled && activation.Permitted,
            MouseVelocityX = motionEnabled && activation.Permitted && _profile.MouseMotionMode ? activation.VelocityX : 0,
            MouseVelocityY = motionEnabled && activation.Permitted && _profile.MouseMotionMode ? activation.VelocityY : 0,
            MouseDeltaX = motionEnabled && activation.Permitted && _profile.MouseMotionMode ? session.LastMouseMotion.DX : 0,
            MouseDeltaY = motionEnabled && activation.Permitted && _profile.MouseMotionMode ? session.LastMouseMotion.DY : 0,
            MotionOverrideEnabled = motionEnabled,
            LxOverrideEnabled = motionEnabled && _profile.MotionMode == MotionOutputMode.Tilt && !_profile.TiltRightStick && _profile.TiltHorizontalEnabled,
            TiltRightStick = _profile.TiltRightStick,
            TiltHorizontalEnabled = _profile.MotionMode == MotionOutputMode.Tilt && _profile.TiltHorizontalEnabled,
            TiltVerticalEnabled = _profile.MotionMode == MotionOutputMode.Tilt && _profile.TiltVerticalEnabled,
            VerticalAngleDegrees = sample.VerticalAngleDegrees,
            CalibrationProgress = _calibrationProgress,
            CalibrationSamples = _calibrationSamples,
            CenterAngleDegrees = calibration.CenterAngleDegrees,
            GyroBiasGz = calibration.GyroBiasGz,
            AccelAngleDegrees = sample.AccelAngleDegrees,
            AccelMagnitudeG = sample.AccelMagnitudeG,
            GyroRateDegreesPerSecond = sample.GyroRateDegreesPerSecond,
            RawDeltaTimeSeconds = sample.RawDeltaTimeSeconds,
            UsedDeltaTimeSeconds = sample.UsedDeltaTimeSeconds,
            FilteredAngleDegrees = sample.FilteredAngleDegrees,
            SmoothedGyroRateDegreesPerSecond = sample.SmoothedGyroRateDegreesPerSecond,
            VelocityLeadGateActive = sample.VelocityLeadGateActive,
            VelocityLeadAngleDegrees = sample.VelocityLeadAngleDegrees,
            ControlAngleDegrees = sample.ControlAngleDegrees,
            SteeringLinearNormalized = sample.SteeringLinearNormalized,
            SteeringCurveBoost = sample.SteeringCurveBoost,
            SteeringNormalized = sample.SteeringNormalized,
            SteeringCurveName = string.IsNullOrWhiteSpace(sample.SteeringCurveName) ? "MidRangeBoost" : sample.SteeringCurveName,
            TrajectoryState = string.IsNullOrWhiteSpace(sample.TrajectoryState) ? "—" : sample.TrajectoryState,
            TrajectoryResidualDps = sample.TrajectoryResidualDps,
            TrajectoryHeldSamples = sample.TrajectoryHeldSamples,
            TrajectoryConfirmedSamples = sample.TrajectoryConfirmedSamples,
            TrajectoryRejectedSamples = sample.TrajectoryRejectedSamples,
            VibrationRmsDps = sample.VibrationRmsDps,
            VibrationStrength = sample.VibrationStrength,
            BaseVibrationGain = sample.BaseVibrationGain == 0.0 ? 1.0 : sample.BaseVibrationGain,
            LeadVibrationGain = sample.LeadVibrationGain == 0.0 ? 1.0 : sample.LeadVibrationGain,
            TargetLx = motionTargets.LeftThumbX,
            TargetLy = motionTargets.LeftThumbY,
            TargetRx = motionTargets.RightThumbX,
            TargetRy = motionTargets.RightThumbY,
            AppliedLy = applied.LeftThumbY,
            AppliedRx = applied.RightThumbX,
            AppliedRy = applied.RightThumbY,
            PhysicalLx = physical.LeftThumbX,
            PhysicalLy = physical.LeftThumbY,
            PhysicalRx = physical.RightThumbX,
            PhysicalRy = physical.RightThumbY,
            AppliedLx = applied.LeftThumbX,
            SuccessCount = validEp83,
            ErrorCount = errorCount,
            TimeoutCount = timeoutCount,
            HeartbeatCount = outputCount,
            TargetSendCount = outputCount,
            KeepAliveCount = 0,
            LateHeartbeatCount = ToUInt64(Interlocked.Read(ref session.WatchdogNeutralizations)),
            DroppedTargetCount = 0,
            OutputQueueDepth = 0,
            OutputQueueHighWatermark = 0,
            LastOutputKind = motionEnabled
                ? $"EP81 + {session.MotionSourceName} motion tilt"
                : "EP81 physical passthrough",
            LastHeartbeatGapMilliseconds = ep81AgeMs is > 100000 ? 0.0 : ep81AgeMs,
            MaximumHeartbeatGapMilliseconds = _profile.Ep81NeutralTimeoutMs,
            LastHeartbeatAgeMilliseconds = ep81AgeMs is > 100000 ? 0.0 : ep81AgeMs,
            LastTargetAgeMilliseconds = ep83AgeMs is > 100000 ? 0.0 : ep83AgeMs,
            RejectedAccelSamples = sample.RejectedAccelSamples,
            RejectedGyroSamples = sample.RejectedGyroSamples,
            ClampedDeltaSamples = sample.ClampedDeltaSamples,
            LastDiagnosticReason = sample.DiagnosticReason,
            DiagnosticCsvPath = diagnosticExport,
            BlackBox = new BlackBoxStatus(
                Armed: true,
                CaptureActive: Volatile.Read(ref _diagnosticCaptureActive) != 0,
                EngineeringFullCaptureEnabled: _session.EngineeringFullCaptureEnabled,
                EngineeringFullCapturePendingExport: _session.HasEngineeringFullCaptureData && !_session.EngineeringFullCaptureEnabled,
                BufferedFrames: _session.BufferedFrameCount,
                BufferedSeconds: _session.BufferedSeconds,
                CaptureCount: ToUInt64(Interlocked.Read(ref _diagnosticCaptureCount)),
                LastTriggerReason: diagnosticTrigger,
                LastExportPath: diagnosticExport,
                LastExportError: diagnosticError,
                DirectoryPath: GetDiagnosticOutputRoot()),
            BlockingReason = _blockingReason,
            LastError = _lastError
        };

        lock (_stateGate)
        {
            _snapshot = snapshot;
        }

        SnapshotChanged?.Invoke(snapshot);
    }


    private WiredHardwareCalibrationRuntimeState GetWiredHardwareCalibrationRuntimeState(WinUsbDevice? device)
    {
        if (device?.Kind != D10DeviceKind.WiredUsb)
            return WiredHardwareCalibrationRuntimeState.NotApplicable;
        if (!string.IsNullOrWhiteSpace(_wiredAccelCalibrationBlockedReason))
            return WiredHardwareCalibrationRuntimeState.Blocked;
        if (Volatile.Read(ref _wiredHardwareCalibrationPendingRestart))
            return WiredHardwareCalibrationRuntimeState.PendingRestart;
        if (_engine?.HasWiredHardwareCalibrationCapture == true)
            return WiredHardwareCalibrationRuntimeState.Capturing;
        if (_wiredAccelCalibration is null)
            return WiredHardwareCalibrationRuntimeState.Absent;
        return _wiredAccelCalibration.ProductEligible
            ? WiredHardwareCalibrationRuntimeState.Loaded
            : WiredHardwareCalibrationRuntimeState.Legacy;
    }

    private WirelessHardwareCalibrationRuntimeState GetWirelessHardwareCalibrationRuntimeState(WinUsbDevice? device)
    {
        if (device?.Kind != D10DeviceKind.WirelessV05ae)
            return WirelessHardwareCalibrationRuntimeState.NotApplicable;
        if (!string.IsNullOrWhiteSpace(_wirelessAccelCalibrationBlockedReason))
            return WirelessHardwareCalibrationRuntimeState.Blocked;
        if (Volatile.Read(ref _wirelessHardwareCalibrationPendingRestart))
            return WirelessHardwareCalibrationRuntimeState.PendingRestart;
        if (_engine?.HasWirelessHardwareCalibrationCapture == true)
            return WirelessHardwareCalibrationRuntimeState.Capturing;
        if (_wirelessAccelCalibration is null)
            return WirelessHardwareCalibrationRuntimeState.Absent;
        return _wirelessAccelCalibration.ProductEligible
            ? WirelessHardwareCalibrationRuntimeState.Loaded
            : WirelessHardwareCalibrationRuntimeState.Legacy;
    }

    private static string GetDiagnosticOutputRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PadLab", "diagnostics");

    private static ulong ToUInt64(long value) => value <= 0 ? 0UL : checked((ulong)value);

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(P0UWiredRuntime));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await ShutdownAsync().ConfigureAwait(false);
        _disposed = true;
        _lifetime.Dispose();
        _commandGate.Dispose();
    }
}
