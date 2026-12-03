// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using D10Motion.Core.Infrastructure;
using D10Motion.Core.Profiles;
using D10Motion.Core.Runtime;
using D10Motion.Protocol.Contracts;
using D10Motion.Protocol.Ipc;

namespace D10Motion.Service;

internal sealed class D10ServiceApplication : IAsyncDisposable
{
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly LogService _log;
    private readonly ProfileRepository _profiles;
    private readonly InputMappingRepository _inputMappings;
    private readonly P0UWiredRuntime _runtime;
    private readonly string _backendName;
    private readonly RecentLogBuffer _recentLogs;
    private readonly Action _requestShutdown;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationTokenSource _shutdownDelayLifetime = new();
    private readonly object _shutdownDelayGate = new();
    private MotionProfile _profile;
    private InputMappingProfile _inputMapping;
    private long _profileGeneration;
    private long _inputMappingGeneration;
    private Task? _motionStartTask;
    private Task? _shutdownDelayTask;
    private MotionConfigureVisibleState? _motionConfigureVisibleState;
    private int _disposeStarted;

    private sealed record MotionConfigureVisibleState(
        RuntimeSnapshot Snapshot,
        MotionProfile Profile);

    public D10ServiceApplication(
        LogService log,
        ProfileRepository profiles,
        InputMappingRepository inputMappings,
        P0UWiredRuntime runtime,
        string backendName,
        RecentLogBuffer recentLogs,
        Action requestShutdown)
    {
        _log = log;
        _profiles = profiles;
        _inputMappings = inputMappings;
        _runtime = runtime;
        _backendName = backendName;
        _recentLogs = recentLogs;
        _requestShutdown = requestShutdown;
        _profile = profiles.LoadOrCreateDefault();
        _profile.MotionInputEnabled = false;
        _inputMapping = inputMappings.LoadOrCreateDefault();
        StartedAt = DateTimeOffset.Now;
    }

    public DateTimeOffset StartedAt { get; }

    public void Initialize()
    {
        _log.Info($"D10MotionService / PadLab v0.4.2 started. IPC v53; ReleaseBuildId={D10BuildIdentity.EntryAssemblyReleaseBuildId}; InputMapping Schema22, wireless 198/132 + FreshnessGuard1, RawWheelFinal1, AME, buttons/macros, Profile, and six-axis runtime behavior retain the established compatibility semantics.");
        _runtime.Initialize(_profile, _inputMapping);
        _runtime.RefreshStatus();
    }

    public LivePreviewSnapshot GetLivePreview()
    {
        MotionConfigureVisibleState? configureVisible = Volatile.Read(ref _motionConfigureVisibleState);
        LivePreviewSnapshot preview = configureVisible is null
            ? _runtime.GetLivePreview() : LivePreviewSnapshot.FromSnapshot(configureVisible.Snapshot);
        if (configureVisible is null && _motionStartTask is { IsCompleted: false } &&
            preview.State is MotionRuntimeState.Connected or MotionRuntimeState.Running)
            preview = preview with { State = MotionRuntimeState.Calibrating, CalibrationProgress = Math.Min(preview.CalibrationProgress, 0.99) };
        return preview;
    }

    public D10ServiceState GetState()
    {
        MotionConfigureVisibleState? configureVisible = Volatile.Read(ref _motionConfigureVisibleState);
        RuntimeSnapshot snapshot = configureVisible?.Snapshot ?? _runtime.Snapshot;
        if (configureVisible is null &&
            _motionStartTask is { IsCompleted: false } &&
            snapshot.State is MotionRuntimeState.Connected or MotionRuntimeState.Running)
        {
            snapshot = snapshot with
            {
                State = MotionRuntimeState.Calibrating,
                CalibrationProgress = Math.Min(snapshot.CalibrationProgress, 0.99),
                LastError = null
            };
        }
        MotionProfile reportedProfile = (configureVisible?.Profile ?? _profile).CloneValidated();
        reportedProfile.MotionInputEnabled = snapshot.MotionInputEnabled;
        return new D10ServiceState(
            snapshot,
            reportedProfile,
            _log.LogPath,
            _recentLogs.Snapshot(),
            StartedAt,
            _backendName);
    }

    public async Task<D10ServiceState> RefreshAsync(CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _runtime.RefreshStatus();
            return GetState();
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<D10ServiceState> ConfigureMotionInputAsync(
        ConfigureMotionInputRequest request,
        CancellationToken cancellationToken)
    {
        MotionProfile previousProfile;
        MotionProfile updated;
        MotionRuntimeTransitionSnapshot runtimeBaseline;
        RuntimeSnapshot visibleBaseline;
        long expectedProfileGeneration;

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_motionStartTask is { IsCompleted: false })
            {
                throw new InvalidOperationException("体感启用/校准事务正在进行中，暂不能切换六轴输入状态。");
            }

            previousProfile = _profile.CloneValidated();
            expectedProfileGeneration = _profileGeneration;
            updated = _profile.CloneValidated();
            updated.MotionInputEnabled = request.Enabled;
            updated.WirelessMotionRateHz = request.MotionRateHz;
            updated.WirelessSpecialRateHz = request.SpecialRateHz;
            updated.ModifiedAt = DateTimeOffset.Now;
            updated.Validate();
        }
        finally
        {
            _commandGate.Release();
        }

        // Serialize/copy/stage the candidate outside the Service command plane. The prepared object
        // owns the repository save gate until commit/dispose, so a slow disk cannot hold _commandGate.
        using ProfileRepository.PreparedProfileSave prepared =
            await _profiles.PrepareSaveAsync(updated, cancellationToken).ConfigureAwait(false);

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_profileGeneration != expectedProfileGeneration ||
                _motionStartTask is { IsCompleted: false })
            {
                throw new InvalidOperationException("六轴配置在持久化准备期间已发生变化；已放弃旧 staging，请重试。");
            }

            runtimeBaseline = _runtime.CaptureMotionTransitionSnapshot();
            visibleBaseline = _runtime.Snapshot;
            Volatile.Write(
                ref _motionConfigureVisibleState,
                new MotionConfigureVisibleState(visibleBaseline, previousProfile));

            await _runtime.ConfigureMotionInputAsync(
                request.Enabled,
                request.MotionRateHz,
                request.SpecialRateHz,
                cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                prepared.Commit();
                _profile = updated;
                _profileGeneration++;
            }
            catch (Exception persistEx)
            {
                Exception? runtimeRollbackEx = null;
                try
                {
                    await _runtime.RestoreMotionTransitionAsync(
                        runtimeBaseline,
                        persistEx.Message,
                        persistedCalibrationMutation: null,
                        cancellationToken: CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    runtimeRollbackEx = ex;
                }

                _profile = previousProfile;
                if (runtimeRollbackEx is null)
                {
                    throw;
                }
                throw new InvalidOperationException(
                    $"六轴状态保存失败；Runtime恢复失败：{runtimeRollbackEx.Message}",
                    persistEx);
            }

            Volatile.Write(ref _motionConfigureVisibleState, null);
            return GetState();
        }
        finally
        {
            Volatile.Write(ref _motionConfigureVisibleState, null);
            _commandGate.Release();
        }
    }

    public Task<D10ServiceState> StartMotionAsync(MotionProfile profile, CancellationToken cancellationToken) =>
        StartMotionCoreAsync(profile, forceRecalibration: false, cancellationToken);

    public Task<D10ServiceState> RecalibrateMotionAsync(MotionProfile profile, CancellationToken cancellationToken) =>
        StartMotionCoreAsync(profile, forceRecalibration: true, cancellationToken);

    private async Task<D10ServiceState> StartMotionCoreAsync(
        MotionProfile profile,
        bool forceRecalibration,
        CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_motionStartTask is { IsCompleted: false })
            {
                throw new InvalidOperationException("陀螺仪校准已经在进行中。");
            }

            MotionProfile previousProfile = _profile.CloneValidated();
            MotionRuntimeTransitionSnapshot runtimeBaseline = _runtime.CaptureMotionTransitionSnapshot();
            var validated = profile.CloneValidated();
            _profile = validated;

            // Runtime calibration remains asynchronous so the GUI can poll progress.
            // The Service profile is only persisted after the Runtime reaches its target
            // state. If either Runtime work or final persistence fails, both layers roll
            // back to the captured stable baseline.
            Task runtimeTask = _runtime.StartMotionAsync(
                validated,
                forceRecalibration,
                _lifetime.Token);
            _motionStartTask = ObserveMotionStartAsync(
                runtimeTask,
                runtimeBaseline,
                previousProfile,
                validated);

            return GetState();
        }
        finally
        {
            _commandGate.Release();
        }
    }

    private async Task ObserveMotionStartAsync(
        Task runtimeTask,
        MotionRuntimeTransitionSnapshot runtimeBaseline,
        MotionProfile previousProfile,
        MotionProfile attemptedProfile)
    {
        bool runtimeSucceeded = false;
        CalibrationPersistenceMutationSnapshot? calibrationMutation = null;
        try
        {
            await runtimeTask.ConfigureAwait(false);
            runtimeSucceeded = true;
            MotionRuntimeTransitionSnapshot runtimeResult = _runtime.CaptureMotionTransitionSnapshot();
            if (runtimeResult.CalibrationPersistenceGeneration != runtimeBaseline.CalibrationPersistenceGeneration)
            {
                calibrationMutation = runtimeResult.CalibrationPersistenceMutation;
                if (calibrationMutation is null)
                {
                    throw new InvalidOperationException("校准持久化 generation 已变化，但 Runtime 未提供 mutation journal；拒绝提交 Profile。 ");
                }
            }

            attemptedProfile.MotionInputEnabled = runtimeResult.MotionInputEnabled;
            using ProfileRepository.PreparedProfileSave prepared =
                await _profiles.PrepareSaveAsync(attemptedProfile, CancellationToken.None).ConfigureAwait(false);

            await _commandGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                prepared.Commit();
                _profile = attemptedProfile;
                _profileGeneration++;
            }
            finally
            {
                _commandGate.Release();
            }
        }
        catch (Exception ex)
        {
            Exception failure = ex;
            if (runtimeSucceeded)
            {
                try
                {
                    await _runtime.RestoreMotionTransitionAsync(
                        runtimeBaseline,
                        ex.Message,
                        persistedCalibrationMutation: calibrationMutation,
                        cancellationToken: CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception rollbackEx)
                {
                    failure = new InvalidOperationException(
                        $"{ex.Message}；恢复旧体感状态也失败：{rollbackEx.Message}",
                        ex);
                }
            }

            await _commandGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                _profile = previousProfile;
            }
            finally
            {
                _commandGate.Release();
            }

            _log.Error("Background motion transaction failed; attempted to restore the pre-operation stable state", failure);
        }
    }

    public async Task<D10ServiceState> RecenterMotionAsync(CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_motionStartTask is { IsCompleted: false })
                throw new InvalidOperationException("Motion calibration is in progress.");
            await _runtime.RecenterMotionAsync(cancellationToken).ConfigureAwait(false);
            return GetState();
        }
        finally { _commandGate.Release(); }
    }

    public async Task<D10ServiceState> StopMotionAsync(CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_motionStartTask is { IsCompleted: false })
            {
                throw new InvalidOperationException("体感启用/校准事务正在进行中，暂不能停止体感。 ");
            }

            await _runtime.StopMotionAsync(cancellationToken).ConfigureAwait(false);
            return GetState();
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<D10ServiceState> SaveProfileAsync(MotionProfile profile, CancellationToken cancellationToken)
    {
        MotionProfile validated = profile.CloneValidated();
        long expectedProfileGeneration;

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_motionStartTask is { IsCompleted: false })
            {
                throw new InvalidOperationException("体感启用/校准事务正在进行中，暂不能保存六轴配置。");
            }

            MotionRuntimeTransitionSnapshot motionState = _runtime.CaptureMotionTransitionSnapshot();
            if (motionState.MotionInputEnabled || motionState.MotionOverrideEnabled)
            {
                throw new InvalidOperationException(
                    "六轴输入已启用或体感转向正在运行，暂不能保存六轴配置；请先关闭六轴。");
            }
            expectedProfileGeneration = _profileGeneration;
        }
        finally
        {
            _commandGate.Release();
        }

        using ProfileRepository.PreparedProfileSave prepared =
            await _profiles.PrepareSaveAsync(validated, cancellationToken).ConfigureAwait(false);

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_profileGeneration != expectedProfileGeneration ||
                _motionStartTask is { IsCompleted: false })
            {
                throw new InvalidOperationException("六轴配置在持久化准备期间已变化；已放弃旧 staging，请重试。");
            }
            MotionRuntimeTransitionSnapshot motionState = _runtime.CaptureMotionTransitionSnapshot();
            if (motionState.MotionInputEnabled || motionState.MotionOverrideEnabled)
            {
                throw new InvalidOperationException("持久化准备期间六轴运行状态已变化；已放弃旧 staging，请关闭六轴后重试。");
            }

            cancellationToken.ThrowIfCancellationRequested();
            prepared.Commit();
            _profile = validated;
            _profileGeneration++;
            return GetState();
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public InputMappingProfile GetInputMapping() => _inputMapping.CloneValidated();

    public async Task<MacroRecordingSnapshot> StartMacroRecordingAsync(CancellationToken cancellationToken)
    {
        // Start must serialize with the whole Service-side mapping transaction, including
        // persistence and rollback. It is deliberately bounded: a timed-out GUI Start must not
        // remain queued and enter Exclusive later after the caller has already reported failure.
        bool acquired = await _commandGate.WaitAsync(TimeSpan.FromMilliseconds(750), cancellationToken).ConfigureAwait(false);
        if (!acquired)
        {
            throw new InvalidOperationException("后台正在提交配置，暂不能开始宏录制；请稍后重试。");
        }
        try
        {
            return await _runtime.StartMacroRecordingAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public MacroRecordingSnapshot GetMacroRecording() => _runtime.GetMacroRecordingSnapshot();

    public MacroRecordingSnapshot StopMacroRecording(long expectedStartedQpc) =>
        _runtime.StopMacroRecording(expectedStartedQpc);

    public async Task<PlayShortcutFeedbackResult> PlayShortcutFeedbackAsync(
        PlayShortcutFeedbackRequest request,
        CancellationToken cancellationToken)
    {
        bool accepted = await _runtime.PlayShortcutFeedbackAsync(request.Pattern, cancellationToken).ConfigureAwait(false);
        return new PlayShortcutFeedbackResult(accepted);
    }

    public Task<bool> TestRumbleAsync(TestRumbleRequest request, CancellationToken token) =>
        _runtime.TestRumbleAsync(request.Left, request.Right, request.Expected, token);

    public async Task<InputMappingProfile> SaveInputMappingAsync(
        InputMappingProfile inputMapping,
        CancellationToken cancellationToken,
        bool preserveMappingWhenUnchanged = false)
    {
        InputMappingProfile validated = inputMapping.CloneValidated();
        validated.SchemaVersion = InputMappingProfile.CurrentSchemaVersion;
        validated.ModifiedAt = DateTimeOffset.Now;
        validated.Validate();
        long expectedMappingGeneration;

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            expectedMappingGeneration = _inputMappingGeneration;
        }
        finally
        {
            _commandGate.Release();
        }

        using InputMappingRepository.PreparedMappingSave prepared =
            await _inputMappings.PrepareSaveAsync(validated, cancellationToken).ConfigureAwait(false);

        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_inputMappingGeneration != expectedMappingGeneration)
            {
                throw new InvalidOperationException("按键映射在持久化准备期间已变化；已放弃旧 staging，请重试。");
            }

            InputMappingProfile previous = _inputMapping.CloneValidated();
            await _runtime.ConfigureInputMappingAsync(validated, cancellationToken, preserveMappingWhenUnchanged).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                prepared.Commit();
                _inputMapping = validated;
                _inputMappingGeneration++;
            }
            catch
            {
                await _runtime.ConfigureInputMappingAsync(previous, CancellationToken.None, preserveMappingWhenUnchanged).ConfigureAwait(false);
                throw;
            }

            return _inputMapping.CloneValidated();
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public MarkBlackBoxResult MarkBlackBox(string reason) =>
        new(_runtime.MarkDiagnosticEvent(reason));

    public async Task<EnableEngineeringDiagnosticsResult> EnableEngineeringDiagnosticsAsync(CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool changed = _runtime.EnableEngineeringDiagnostics();
            return new EnableEngineeringDiagnosticsResult(changed, _runtime.Snapshot.BlackBox.EngineeringFullCaptureEnabled);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<EnableEngineeringDiagnosticsResult> DisableEngineeringDiagnosticsAsync(CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool changed = _runtime.DisableEngineeringDiagnostics();
            return new EnableEngineeringDiagnosticsResult(changed, _runtime.Snapshot.BlackBox.EngineeringFullCaptureEnabled);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<InstallWirelessAccelCalibrationResult> InstallWirelessAccelCalibrationAsync(
        InstallWirelessAccelCalibrationRequest request,
        CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _runtime.InstallWirelessAccelCalibrationAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<BeginWirelessAccelCalibrationCaptureResult> BeginWirelessAccelCalibrationCaptureAsync(
        BeginWirelessAccelCalibrationCaptureRequest request,
        CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _runtime.BeginWirelessAccelCalibrationCaptureAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public WirelessAccelCalibrationCaptureSnapshot GetWirelessAccelCalibrationCapture(Guid sessionId) =>
        _runtime.GetWirelessAccelCalibrationCapture(sessionId);

    public Task<WirelessAccelCalibrationCaptureSnapshot> CancelWirelessAccelCalibrationCaptureAsync(
        Guid sessionId,
        string message,
        CancellationToken cancellationToken) =>
        _runtime.CancelWirelessAccelCalibrationCaptureAsync(sessionId, message, cancellationToken);

    public async Task<CommitWirelessAccelCalibrationCaptureResult> CommitWirelessAccelCalibrationCaptureAsync(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _runtime.CommitWirelessAccelCalibrationCaptureAsync(sessionId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<BeginWiredAccelCalibrationCaptureResult> BeginWiredAccelCalibrationCaptureAsync(
        BeginWiredAccelCalibrationCaptureRequest request,
        CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _runtime.BeginWiredAccelCalibrationCaptureAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public WiredAccelCalibrationCaptureSnapshot GetWiredAccelCalibrationCapture(Guid sessionId) =>
        _runtime.GetWiredAccelCalibrationCapture(sessionId);

    public Task<WiredAccelCalibrationCaptureSnapshot> CancelWiredAccelCalibrationCaptureAsync(
        Guid sessionId,
        string message,
        CancellationToken cancellationToken) =>
        _runtime.CancelWiredAccelCalibrationCaptureAsync(sessionId, message, cancellationToken);

    public async Task<CommitWiredAccelCalibrationCaptureResult> CommitWiredAccelCalibrationCaptureAsync(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _runtime.CommitWiredAccelCalibrationCaptureAsync(sessionId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<PrepareOfficialModeResult> PrepareOfficialModeAsync(CancellationToken cancellationToken)
    {
        await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _runtime.PrepareForOfficialModeAsync(cancellationToken).ConfigureAwait(false);
            _log.Info("P0U has fully released D10. The GUI may now elevate to restore xusb22.");
            ScheduleProcessShutdown(TimeSpan.FromMilliseconds(250));
            return new PrepareOfficialModeResult(true, "P0U 已释放设备，可以恢复官方 xusb22 驱动。");
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public ShutdownServiceResult RequestShutdown()
    {
        _log.Info("Received GUI application-exit request. The service will shut down safely; D10 remains bound to WinUSB.");
        ScheduleProcessShutdown(TimeSpan.FromMilliseconds(150));
        return new ShutdownServiceResult(true);
    }

    private void ScheduleProcessShutdown(TimeSpan delay)
    {
        lock (_shutdownDelayGate)
        {
            if (_shutdownDelayTask is { IsCompleted: false })
            {
                return;
            }

            _shutdownDelayTask = RequestProcessShutdownAfterDelayAsync(
                delay,
                _shutdownDelayLifetime.Token);
        }
    }

    private async Task RequestProcessShutdownAfterDelayAsync(
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            _requestShutdown();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException)
        {
            // Process lifetime already ended through another owner.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
        {
            return;
        }

        // The motion-start observer owns persistence/rollback work after the Runtime await.
        // Cancel its Runtime operation, let it finish that existing transaction, and join it
        // before disposing the gate/log resources it still needs.
        _lifetime.Cancel();
        _shutdownDelayLifetime.Cancel();
        Task? shutdownDelayTask;
        lock (_shutdownDelayGate)
        {
            shutdownDelayTask = _shutdownDelayTask;
        }
        if (shutdownDelayTask is not null)
        {
            try { await shutdownDelayTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        await _runtime.ShutdownAsync().ConfigureAwait(false);
        Task? motionStartTask = Volatile.Read(ref _motionStartTask);
        if (motionStartTask is not null)
        {
            try { await motionStartTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        await _commandGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _runtime.DisposeAsync().ConfigureAwait(false);
            _log.Info("D10MotionService shut down safely: virtual controller neutralized, physical rumble stopped, and WinUSB handle released.");
            _log.Dispose();
        }
        finally
        {
            _commandGate.Release();
            _commandGate.Dispose();
            _lifetime.Dispose();
            _shutdownDelayLifetime.Dispose();
        }
    }
}
