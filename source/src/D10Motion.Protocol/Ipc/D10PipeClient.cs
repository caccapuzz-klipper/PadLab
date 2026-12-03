// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Protocol.Ipc;

public sealed class D10PipeClient : IAsyncDisposable
{
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private bool _disposed;

    public bool IsConnected => _pipe?.IsConnected == true;

    public async Task ConnectAsync(int timeoutMilliseconds = 1500, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        using var operationTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        operationTimeout.CancelAfter(timeoutMilliseconds);
        CancellationToken operationToken = operationTimeout.Token;
        bool gateAcquired = false;
        try
        {
            await _requestGate.WaitAsync(operationToken).ConfigureAwait(false);
            gateAcquired = true;
            ThrowIfDisposed();
            await ConnectCoreAsync(timeoutMilliseconds, operationToken).ConfigureAwait(false);
        }
        finally
        {
            if (gateAcquired)
            {
                _requestGate.Release();
            }
        }
    }

    private async Task ConnectCoreAsync(int timeoutMilliseconds, CancellationToken cancellationToken)
    {
        if (IsConnected)
        {
            return;
        }

        DisconnectCore();
        var pipe = new NamedPipeClientStream(
            ".",
            D10DeviceScope.Scope(D10PipeProtocol.PipeName),
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(timeoutMilliseconds);
        try
        {
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            pipe.Dispose();
            throw;
        }

        _pipe = pipe;
        _reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        _writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
    }

    public Task<PingResult> PingAsync(CancellationToken cancellationToken = default) =>
        SendAsync<PingResult>(D10ServiceMethod.Ping, null, cancellationToken);

    public Task<D10ServiceState> GetStateAsync(CancellationToken cancellationToken = default) =>
        SendAsync<D10ServiceState>(D10ServiceMethod.GetState, null, cancellationToken);

    public Task<LivePreviewSnapshot> GetLivePreviewAsync(CancellationToken cancellationToken = default) =>
        SendAsync<LivePreviewSnapshot>(D10ServiceMethod.GetLivePreview, null, cancellationToken);

    public Task<D10ServiceState> RefreshAsync(CancellationToken cancellationToken = default) =>
        SendAsync<D10ServiceState>(D10ServiceMethod.Refresh, null, cancellationToken);

    public Task<D10ServiceState> ConfigureMotionInputAsync(
        bool enabled,
        int motionRateHz,
        int specialRateHz,
        CancellationToken cancellationToken = default) =>
        SendAsync<D10ServiceState>(
            D10ServiceMethod.ConfigureMotionInput,
            new ConfigureMotionInputRequest(enabled, motionRateHz, specialRateHz),
            cancellationToken);

    public Task<D10ServiceState> StartMotionAsync(MotionProfile profile, CancellationToken cancellationToken = default) =>
        SendAsync<D10ServiceState>(D10ServiceMethod.StartMotion, profile, cancellationToken);

    public Task<D10ServiceState> RecalibrateMotionAsync(MotionProfile profile, CancellationToken cancellationToken = default) =>
        SendAsync<D10ServiceState>(D10ServiceMethod.RecalibrateMotion, profile, cancellationToken);

    public Task<D10ServiceState> RecenterMotionAsync(CancellationToken cancellationToken = default) =>
        SendAsync<D10ServiceState>(D10ServiceMethod.RecenterMotion, null, cancellationToken);

    public Task<D10ServiceState> StopMotionAsync(CancellationToken cancellationToken = default) =>
        SendAsync<D10ServiceState>(D10ServiceMethod.StopMotion, null, cancellationToken);

    public Task<D10ServiceState> SaveProfileAsync(MotionProfile profile, CancellationToken cancellationToken = default) =>
        SendAsync<D10ServiceState>(D10ServiceMethod.SaveProfile, profile, cancellationToken);

    public Task<InputMappingProfile> GetInputMappingAsync(CancellationToken cancellationToken = default) =>
        SendAsync<InputMappingProfile>(D10ServiceMethod.GetInputMapping, null, cancellationToken);

    public Task<InputMappingProfile> SaveInputMappingAsync(
        InputMappingProfile inputMapping,
        CancellationToken cancellationToken = default,
        bool preserveMappingWhenUnchanged = false) =>
        SendAsync<InputMappingProfile>(
            D10ServiceMethod.SaveInputMapping,
            inputMapping,
            cancellationToken,
            preserveMappingWhenUnchanged: preserveMappingWhenUnchanged);

    public Task<MacroRecordingSnapshot> StartMacroRecordingAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MacroRecordingSnapshot>(D10ServiceMethod.StartMacroRecording, null, cancellationToken);

    public Task<MacroRecordingSnapshot> GetMacroRecordingAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MacroRecordingSnapshot>(D10ServiceMethod.GetMacroRecording, null, cancellationToken);

    public Task<MacroRecordingSnapshot> StopMacroRecordingAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MacroRecordingSnapshot>(D10ServiceMethod.StopMacroRecording, null, cancellationToken);

    public Task<PlayShortcutFeedbackResult> PlayShortcutFeedbackAsync(
        D10ShortcutFeedbackPattern pattern,
        CancellationToken cancellationToken = default) =>
        SendAsync<PlayShortcutFeedbackResult>(
            D10ServiceMethod.PlayShortcutFeedback,
            new PlayShortcutFeedbackRequest(pattern),
            cancellationToken);

    public Task<bool> TestRumbleAsync(byte left, byte right, RumbleTuning expected, CancellationToken cancellationToken = default) =>
        SendAsync<bool>(D10ServiceMethod.TestRumble, new TestRumbleRequest(left, right, expected), cancellationToken);

    public Task<MarkBlackBoxResult> MarkBlackBoxAsync(string reason, CancellationToken cancellationToken = default) =>
        SendAsync<MarkBlackBoxResult>(
            D10ServiceMethod.MarkBlackBox,
            new MarkBlackBoxRequest(reason),
            cancellationToken);

    public Task<EnableEngineeringDiagnosticsResult> EnableEngineeringDiagnosticsAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync<EnableEngineeringDiagnosticsResult>(
            D10ServiceMethod.EnableEngineeringDiagnostics,
            null,
            cancellationToken);

    public Task<EnableEngineeringDiagnosticsResult> DisableEngineeringDiagnosticsAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync<EnableEngineeringDiagnosticsResult>(
            D10ServiceMethod.DisableEngineeringDiagnostics,
            null,
            cancellationToken);

    public Task<InstallWirelessAccelCalibrationResult> InstallWirelessAccelCalibrationAsync(
        InstallWirelessAccelCalibrationRequest request,
        CancellationToken cancellationToken = default) =>
        SendAsync<InstallWirelessAccelCalibrationResult>(
            D10ServiceMethod.InstallWirelessAccelCalibration,
            request,
            cancellationToken);

    public Task<BeginWirelessAccelCalibrationCaptureResult> BeginWirelessAccelCalibrationCaptureAsync(
        string deviceInstanceId,
        CancellationToken cancellationToken = default) =>
        SendAsync<BeginWirelessAccelCalibrationCaptureResult>(
            D10ServiceMethod.BeginWirelessAccelCalibrationCapture,
            new BeginWirelessAccelCalibrationCaptureRequest(deviceInstanceId),
            cancellationToken);

    public Task<WirelessAccelCalibrationCaptureSnapshot> GetWirelessAccelCalibrationCaptureAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default) =>
        SendAsync<WirelessAccelCalibrationCaptureSnapshot>(
            D10ServiceMethod.GetWirelessAccelCalibrationCapture,
            new WirelessAccelCalibrationCaptureRequest(sessionId),
            cancellationToken);

    public Task<WirelessAccelCalibrationCaptureSnapshot> CancelWirelessAccelCalibrationCaptureAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default) =>
        SendAsync<WirelessAccelCalibrationCaptureSnapshot>(
            D10ServiceMethod.CancelWirelessAccelCalibrationCapture,
            new WirelessAccelCalibrationCaptureRequest(sessionId),
            cancellationToken);

    public Task<CommitWirelessAccelCalibrationCaptureResult> CommitWirelessAccelCalibrationCaptureAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default) =>
        SendAsync<CommitWirelessAccelCalibrationCaptureResult>(
            D10ServiceMethod.CommitWirelessAccelCalibrationCapture,
            new WirelessAccelCalibrationCaptureRequest(sessionId),
            cancellationToken);

    public Task<BeginWiredAccelCalibrationCaptureResult> BeginWiredAccelCalibrationCaptureAsync(
        string deviceInstanceId,
        CancellationToken cancellationToken = default) =>
        SendAsync<BeginWiredAccelCalibrationCaptureResult>(
            D10ServiceMethod.BeginWiredAccelCalibrationCapture,
            new BeginWiredAccelCalibrationCaptureRequest(deviceInstanceId),
            cancellationToken);

    public Task<WiredAccelCalibrationCaptureSnapshot> GetWiredAccelCalibrationCaptureAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default) =>
        SendAsync<WiredAccelCalibrationCaptureSnapshot>(
            D10ServiceMethod.GetWiredAccelCalibrationCapture,
            new WiredAccelCalibrationCaptureRequest(sessionId),
            cancellationToken);

    public Task<WiredAccelCalibrationCaptureSnapshot> CancelWiredAccelCalibrationCaptureAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default) =>
        SendAsync<WiredAccelCalibrationCaptureSnapshot>(
            D10ServiceMethod.CancelWiredAccelCalibrationCapture,
            new WiredAccelCalibrationCaptureRequest(sessionId),
            cancellationToken);

    public Task<CommitWiredAccelCalibrationCaptureResult> CommitWiredAccelCalibrationCaptureAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default) =>
        SendAsync<CommitWiredAccelCalibrationCaptureResult>(
            D10ServiceMethod.CommitWiredAccelCalibrationCapture,
            new WiredAccelCalibrationCaptureRequest(sessionId),
            cancellationToken);

    public Task<PrepareOfficialModeResult> PrepareOfficialModeAsync(CancellationToken cancellationToken = default) =>
        SendAsync<PrepareOfficialModeResult>(D10ServiceMethod.PrepareOfficialMode, null, cancellationToken);

    public Task<ShutdownServiceResult> ShutdownServiceAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync<ShutdownServiceResult>(
            D10ServiceMethod.ShutdownService,
            null,
            cancellationToken,
            disconnectAfterResponse: true);

    private async Task<TResponse> SendAsync<TResponse>(
        D10ServiceMethod method,
        object? payload,
        CancellationToken cancellationToken,
        bool disconnectAfterResponse = false,
        bool preserveMappingWhenUnchanged = false)
    {
        ThrowIfDisposed();
        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        TimeSpan timeout = GetRequestTimeout(method);
        long requestStartedTimestamp = Stopwatch.GetTimestamp();
        requestTimeout.CancelAfter(timeout);
        CancellationToken requestToken = requestTimeout.Token;
        bool gateAcquired = false;

        try
        {
            await _requestGate.WaitAsync(requestToken).ConfigureAwait(false);
            gateAcquired = true;

            if (!IsConnected || _reader is null || _writer is null)
            {
                // The request already owns _requestGate. Re-entering the public ConnectAsync
                // would deadlock; the core helper may only be called while that gate is held.
                await ConnectCoreAsync(1500, requestToken).ConfigureAwait(false);
            }

            // Persistence mutations must keep the original end-to-end request budget. Do not
            // restart the 5-second clock after waiting for the client gate / reconnecting: that
            // would silently turn the public timeout into a nearly 10-second operation. The
            // Service owns a shorter 2.5-second persistence deadline, so only transmit when enough
            // of the original budget remains to let the Service finish (or fail) before the client.
            CancellationToken ioToken = requestToken;
            if (IsPersistenceMutationMethod(method))
            {
                requestToken.ThrowIfCancellationRequested();
                TimeSpan elapsed = Stopwatch.GetElapsedTime(requestStartedTimestamp);
                TimeSpan remaining = timeout - elapsed;
                if (remaining < PersistenceMinimumResponseBudget)
                {
                    throw new D10RequestNotSentException(
                        $"D10 后台命令 {method} 在排队/连接后仅剩 {Math.Max(0, remaining.TotalSeconds):0.##} 秒预算；为避免不确定的持久化提交，本次请求未发送。");
                }
            }

            var request = new D10ServiceRequest(
                Guid.NewGuid(),
                D10PipeProtocol.Version,
                method,
                payload is null ? null : D10PipeProtocol.ToPayload(payload),
                preserveMappingWhenUnchanged);
            var json = JsonSerializer.Serialize(request, D10PipeProtocol.JsonOptions);
            await _writer!.WriteLineAsync(json.AsMemory(), ioToken).ConfigureAwait(false);

            var responseLine = await _reader!.ReadLineAsync(ioToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(responseLine))
            {
                throw new IOException("D10 后台已断开，未返回响应。");
            }

            var response = JsonSerializer.Deserialize<D10ServiceResponse>(responseLine, D10PipeProtocol.JsonOptions)
                ?? throw new IOException("D10 后台返回了无效响应。");
            if (response.RequestId != request.RequestId)
            {
                throw new IOException("D10 后台响应序号不匹配。");
            }

            if (!response.Success)
            {
                throw new D10ServiceException(response.Error ?? "D10 后台命令执行失败。");
            }

            if (response.Payload is null)
            {
                throw new IOException("D10 后台响应缺少数据。");
            }

            return response.Payload.Value.Deserialize<TResponse>(D10PipeProtocol.JsonOptions)
                ?? throw new IOException("无法解析 D10 后台响应数据。");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (gateAcquired)
            {
                DisconnectCore();
            }

            throw new TimeoutException(
                $"D10 后台命令 {method} 超过 {timeout.TotalSeconds:0.#} 秒未响应，连接已自动释放。");
        }
        catch
        {
            if (gateAcquired)
            {
                DisconnectCore();
            }

            throw;
        }
        finally
        {
            if (gateAcquired)
            {
                if (disconnectAfterResponse)
                {
                    // Keep shutdown-response disconnect inside the same ownership gate. Otherwise
                    // another request can acquire the gate after SendAsync returns but before the
                    // old outer finally runs, and have its fresh pipe torn down underneath it.
                    DisconnectCore();
                }
                _requestGate.Release();
            }
        }
    }

    private static readonly TimeSpan PersistenceMinimumResponseBudget = TimeSpan.FromMilliseconds(3500);

    private static bool IsPersistenceMutationMethod(D10ServiceMethod method) =>
        method is D10ServiceMethod.ConfigureMotionInput or
                  D10ServiceMethod.SaveProfile or
                  D10ServiceMethod.SaveInputMapping or
                  D10ServiceMethod.InstallWirelessAccelCalibration or
                  D10ServiceMethod.CommitWirelessAccelCalibrationCapture or
                  D10ServiceMethod.CommitWiredAccelCalibrationCapture;

    private static TimeSpan GetRequestTimeout(D10ServiceMethod method) =>
        method switch
        {
            D10ServiceMethod.Ping or
            D10ServiceMethod.GetState or D10ServiceMethod.GetLivePreview => TimeSpan.FromSeconds(2),
            D10ServiceMethod.Refresh or
            D10ServiceMethod.ShutdownService => TimeSpan.FromSeconds(3),
            D10ServiceMethod.MarkBlackBox => TimeSpan.FromSeconds(15),
            _ => TimeSpan.FromSeconds(5)
        };

    private void DisconnectCore()
    {
        try { _writer?.Dispose(); } catch { }
        try { _reader?.Dispose(); } catch { }
        try { _pipe?.Dispose(); } catch { }
        _writer = null;
        _reader = null;
        _pipe = null;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _requestGate.WaitAsync().ConfigureAwait(false);
        try
        {
            DisconnectCore();
            _disposed = true;
        }
        finally
        {
            _requestGate.Release();
            _requestGate.Dispose();
        }
    }
}

public sealed class D10RequestNotSentException : TimeoutException
{
    public D10RequestNotSentException(string message) : base(message) { }
}

public sealed class D10ServiceException : Exception
{
    public D10ServiceException(string message) : base(message) { }
}
