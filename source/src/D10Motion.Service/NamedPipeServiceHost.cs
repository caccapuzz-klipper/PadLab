// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using D10Motion.Protocol.Contracts;
using D10Motion.Protocol.Ipc;

namespace D10Motion.Service;

internal sealed class NamedPipeServiceHost
{
    private const int MaxClients = 4;
    private readonly D10ServiceApplication _application;

    public NamedPipeServiceHost(D10ServiceApplication application)
    {
        _application = application;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var clients = new HashSet<Task>();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                clients.RemoveWhere(static task => task.IsCompleted);
                if (clients.Count == MaxClients)
                {
                    await Task.WhenAny(clients).WaitAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var pipe = new NamedPipeServerStream(
                    D10DeviceScope.Scope(D10PipeProtocol.PipeName),
                    PipeDirection.InOut,
                    MaxClients,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                try
                {
                    await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    pipe.Dispose();
                    throw;
                }

                var clientTask = HandleClientAsync(pipe, cancellationToken);
                clients.Add(clientTask);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            try { await Task.WhenAll(clients).ConfigureAwait(false); } catch { }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        await using var ownedPipe = pipe;
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };

        long ownedMacroRecordingStartedQpc = 0;
        Guid ownedWirelessCalibrationSessionId = Guid.Empty;
        Guid ownedWiredCalibrationSessionId = Guid.Empty;
        try
        {
            while (pipe.IsConnected && !cancellationToken.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (IOException)
                {
                    break;
                }

                if (line is null)
                {
                    break;
                }

                D10ServiceMethod? requestedMethod = TryReadMethod(line);
                D10ServiceResponse response = await HandleRequestAsync(
                    line,
                    cancellationToken,
                    ownedMacroRecordingStartedQpc,
                    ownedWirelessCalibrationSessionId,
                    ownedWiredCalibrationSessionId).ConfigureAwait(false);
                if (response.Success)
                {
                    if (requestedMethod == D10ServiceMethod.StartMacroRecording && response.Payload is JsonElement payload)
                    {
                        MacroRecordingSnapshot started = payload.Deserialize<MacroRecordingSnapshot>(D10PipeProtocol.JsonOptions)
                            ?? throw new InvalidDataException("宏录制 Start 响应缺少会话身份。");
                        ownedMacroRecordingStartedQpc = started.Active ? started.StartedQpc : 0;
                    }
                    else if (requestedMethod == D10ServiceMethod.StopMacroRecording)
                    {
                        ownedMacroRecordingStartedQpc = 0;
                    }
                    else if (requestedMethod == D10ServiceMethod.BeginWirelessAccelCalibrationCapture && response.Payload is JsonElement calibrationPayload)
                    {
                        BeginWirelessAccelCalibrationCaptureResult started = calibrationPayload.Deserialize<BeginWirelessAccelCalibrationCaptureResult>(D10PipeProtocol.JsonOptions)
                            ?? throw new InvalidDataException("三轴硬件校准 Begin 响应缺少会话身份。");
                        ownedWirelessCalibrationSessionId = started.Capture.SessionId;
                    }
                    else if (requestedMethod is D10ServiceMethod.CancelWirelessAccelCalibrationCapture or D10ServiceMethod.CommitWirelessAccelCalibrationCapture)
                    {
                        ownedWirelessCalibrationSessionId = Guid.Empty;
                    }
                    else if (requestedMethod == D10ServiceMethod.BeginWiredAccelCalibrationCapture && response.Payload is JsonElement wiredCalibrationPayload)
                    {
                        BeginWiredAccelCalibrationCaptureResult started = wiredCalibrationPayload.Deserialize<BeginWiredAccelCalibrationCaptureResult>(D10PipeProtocol.JsonOptions)
                            ?? throw new InvalidDataException("有线三轴硬件校准 Begin 响应缺少会话身份。");
                        ownedWiredCalibrationSessionId = started.Capture.SessionId;
                    }
                    else if (requestedMethod is D10ServiceMethod.CancelWiredAccelCalibrationCapture or D10ServiceMethod.CommitWiredAccelCalibrationCapture)
                    {
                        ownedWiredCalibrationSessionId = Guid.Empty;
                    }
                }

                try
                {
                    var json = JsonSerializer.Serialize(response, D10PipeProtocol.JsonOptions);
                    await writer.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    break;
                }
            }
        }
        finally
        {
            // Recording bypass is session-owned. If the GUI crashes, its pipe disconnects,
            // or IPC is otherwise torn down, immediately leave identity-bypass mode instead
            // of waiting for a best-effort Stop command that can no longer arrive.
            if (ownedMacroRecordingStartedQpc > 0)
            {
                try { _application.StopMacroRecording(ownedMacroRecordingStartedQpc); } catch { }
            }
            if (ownedWirelessCalibrationSessionId != Guid.Empty)
            {
                try
                {
                    await _application.CancelWirelessAccelCalibrationCaptureAsync(
                        ownedWirelessCalibrationSessionId,
                        "Wireless hardware-calibration owner pipe disconnected; the session was cancelled automatically.",
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch { }
            }
            if (ownedWiredCalibrationSessionId != Guid.Empty)
            {
                try
                {
                    await _application.CancelWiredAccelCalibrationCaptureAsync(
                        ownedWiredCalibrationSessionId,
                        "Wired hardware-calibration owner pipe disconnected; the session was cancelled automatically.",
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch { }
            }
        }
    }

    private static D10ServiceMethod? TryReadMethod(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<D10ServiceRequest>(line, D10PipeProtocol.JsonOptions)?.Method;
        }
        catch
        {
            return null;
        }
    }

    private async Task<D10ServiceResponse> HandleRequestAsync(
        string line,
        CancellationToken cancellationToken,
        long ownedMacroRecordingStartedQpc,
        Guid ownedWirelessCalibrationSessionId,
        Guid ownedWiredCalibrationSessionId)
    {
        Guid requestId = Guid.Empty;
        try
        {
            var request = JsonSerializer.Deserialize<D10ServiceRequest>(line, D10PipeProtocol.JsonOptions)
                ?? throw new InvalidDataException("请求为空。 ");
            requestId = request.RequestId;
            if (request.ProtocolVersion != D10PipeProtocol.Version)
            {
                throw new InvalidDataException(
                    $"IPC 协议版本不匹配：GUI={request.ProtocolVersion}，Service={D10PipeProtocol.Version}。");
            }

            using CancellationTokenSource? persistenceDeadline =
                IsPersistenceMutationMethod(request.Method)
                    ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                    : null;
            if (persistenceDeadline is not null)
            {
                // The client keeps one end-to-end 5-second budget and only transmits a
                // persistence mutation when at least 3.5 seconds remain. Stop accepting new
                // persistence work at 2.5 seconds, leaving a response/reconcile margin before the
                // client deadline. A filesystem rename already inside the OS cannot be cancelled,
                // so client timeouts remain reconciliation-required rather than proof of rollback.
                persistenceDeadline.CancelAfter(TimeSpan.FromMilliseconds(2500));
            }
            CancellationToken requestToken = persistenceDeadline?.Token ?? cancellationToken;

            object result = request.Method switch
            {
                D10ServiceMethod.Ping => new PingResult(
                    "P0.8-RumbleTuning1",
                    _application.StartedAt,
                    D10BuildIdentity.EntryAssemblyReleaseBuildId)
                {
                    Capabilities = new[] { "EngineeringDiagnosticsToggle1", "WirelessAccelCalibrationInstall1", "WirelessAccelCalibrationGuidedCapture1", "WiredAccelCalibrationGuidedCapture1" }
                },
                D10ServiceMethod.GetState => _application.GetState(),
                D10ServiceMethod.GetLivePreview => _application.GetLivePreview(),
                D10ServiceMethod.Refresh => await _application.RefreshAsync(requestToken).ConfigureAwait(false),
                D10ServiceMethod.ConfigureMotionInput => await _application.ConfigureMotionInputAsync(
                    RequirePayload<ConfigureMotionInputRequest>(request), requestToken).ConfigureAwait(false),
                D10ServiceMethod.StartMotion => await _application.StartMotionAsync(
                    RequirePayload<MotionProfile>(request), requestToken).ConfigureAwait(false),
                D10ServiceMethod.RecalibrateMotion => await _application.RecalibrateMotionAsync(
                    RequirePayload<MotionProfile>(request), requestToken).ConfigureAwait(false),
                D10ServiceMethod.RecenterMotion => await _application.RecenterMotionAsync(requestToken).ConfigureAwait(false),
                D10ServiceMethod.StopMotion => await _application.StopMotionAsync(requestToken).ConfigureAwait(false),
                D10ServiceMethod.SaveProfile => await _application.SaveProfileAsync(
                    RequirePayload<MotionProfile>(request), requestToken).ConfigureAwait(false),
                D10ServiceMethod.GetInputMapping => _application.GetInputMapping(),
                D10ServiceMethod.SaveInputMapping => await _application.SaveInputMappingAsync(
                    RequirePayload<InputMappingProfile>(request), requestToken, request.PreserveMappingWhenUnchanged).ConfigureAwait(false),
                D10ServiceMethod.StartMacroRecording => await _application.StartMacroRecordingAsync(requestToken).ConfigureAwait(false),
                D10ServiceMethod.GetMacroRecording => _application.GetMacroRecording(),
                D10ServiceMethod.StopMacroRecording => ownedMacroRecordingStartedQpc > 0
                    ? _application.StopMacroRecording(ownedMacroRecordingStartedQpc)
                    : throw new InvalidOperationException("当前 IPC 连接不拥有宏录制会话，拒绝停止其他会话。"),
                D10ServiceMethod.TestRumble => await _application.TestRumbleAsync(RequirePayload<TestRumbleRequest>(request), requestToken).ConfigureAwait(false),
                D10ServiceMethod.PlayShortcutFeedback => await _application.PlayShortcutFeedbackAsync(
                    RequirePayload<PlayShortcutFeedbackRequest>(request), requestToken).ConfigureAwait(false),
                D10ServiceMethod.MarkBlackBox => _application.MarkBlackBox(
                    RequirePayload<MarkBlackBoxRequest>(request).Reason),
                D10ServiceMethod.EnableEngineeringDiagnostics => await _application.EnableEngineeringDiagnosticsAsync(requestToken).ConfigureAwait(false),
                D10ServiceMethod.DisableEngineeringDiagnostics => await _application.DisableEngineeringDiagnosticsAsync(requestToken).ConfigureAwait(false),
                D10ServiceMethod.InstallWirelessAccelCalibration => await _application.InstallWirelessAccelCalibrationAsync(
                    RequirePayload<InstallWirelessAccelCalibrationRequest>(request), requestToken).ConfigureAwait(false),
                D10ServiceMethod.BeginWirelessAccelCalibrationCapture => await _application.BeginWirelessAccelCalibrationCaptureAsync(
                    RequirePayload<BeginWirelessAccelCalibrationCaptureRequest>(request), requestToken).ConfigureAwait(false),
                D10ServiceMethod.GetWirelessAccelCalibrationCapture => ownedWirelessCalibrationSessionId != Guid.Empty
                    ? _application.GetWirelessAccelCalibrationCapture(
                        RequirePayload<WirelessAccelCalibrationCaptureRequest>(request).SessionId == ownedWirelessCalibrationSessionId
                            ? ownedWirelessCalibrationSessionId
                            : throw new InvalidOperationException("当前 IPC 连接不拥有指定三轴硬件校准会话。"))
                    : throw new InvalidOperationException("当前 IPC 连接不拥有三轴硬件校准会话。"),
                D10ServiceMethod.CancelWirelessAccelCalibrationCapture => ownedWirelessCalibrationSessionId != Guid.Empty &&
                    RequirePayload<WirelessAccelCalibrationCaptureRequest>(request).SessionId == ownedWirelessCalibrationSessionId
                    ? await _application.CancelWirelessAccelCalibrationCaptureAsync(
                        ownedWirelessCalibrationSessionId, "User cancelled wireless 3-axis hardware calibration.", requestToken).ConfigureAwait(false)
                    : throw new InvalidOperationException("当前 IPC 连接不拥有指定三轴硬件校准会话。"),
                D10ServiceMethod.CommitWirelessAccelCalibrationCapture => ownedWirelessCalibrationSessionId != Guid.Empty &&
                    RequirePayload<WirelessAccelCalibrationCaptureRequest>(request).SessionId == ownedWirelessCalibrationSessionId
                    ? await _application.CommitWirelessAccelCalibrationCaptureAsync(
                        ownedWirelessCalibrationSessionId, requestToken).ConfigureAwait(false)
                    : throw new InvalidOperationException("当前 IPC 连接不拥有指定三轴硬件校准会话。"),
                D10ServiceMethod.BeginWiredAccelCalibrationCapture => await _application.BeginWiredAccelCalibrationCaptureAsync(
                    RequirePayload<BeginWiredAccelCalibrationCaptureRequest>(request), requestToken).ConfigureAwait(false),
                D10ServiceMethod.GetWiredAccelCalibrationCapture => ownedWiredCalibrationSessionId != Guid.Empty
                    ? _application.GetWiredAccelCalibrationCapture(
                        RequirePayload<WiredAccelCalibrationCaptureRequest>(request).SessionId == ownedWiredCalibrationSessionId
                            ? ownedWiredCalibrationSessionId
                            : throw new InvalidOperationException("当前 IPC 连接不拥有指定有线三轴硬件校准会话。"))
                    : throw new InvalidOperationException("当前 IPC 连接不拥有有线三轴硬件校准会话。"),
                D10ServiceMethod.CancelWiredAccelCalibrationCapture => ownedWiredCalibrationSessionId != Guid.Empty &&
                    RequirePayload<WiredAccelCalibrationCaptureRequest>(request).SessionId == ownedWiredCalibrationSessionId
                    ? await _application.CancelWiredAccelCalibrationCaptureAsync(
                        ownedWiredCalibrationSessionId, "User cancelled wired 3-axis hardware calibration.", requestToken).ConfigureAwait(false)
                    : throw new InvalidOperationException("当前 IPC 连接不拥有指定有线三轴硬件校准会话。"),
                D10ServiceMethod.CommitWiredAccelCalibrationCapture => ownedWiredCalibrationSessionId != Guid.Empty &&
                    RequirePayload<WiredAccelCalibrationCaptureRequest>(request).SessionId == ownedWiredCalibrationSessionId
                    ? await _application.CommitWiredAccelCalibrationCaptureAsync(
                        ownedWiredCalibrationSessionId, requestToken).ConfigureAwait(false)
                    : throw new InvalidOperationException("当前 IPC 连接不拥有指定有线三轴硬件校准会话。"),
                D10ServiceMethod.PrepareOfficialMode => await _application.PrepareOfficialModeAsync(requestToken).ConfigureAwait(false),
                D10ServiceMethod.ShutdownService => _application.RequestShutdown(),
                _ => throw new InvalidDataException($"未知后台命令：{request.Method}。")
            };

            return new D10ServiceResponse(
                request.RequestId,
                true,
                null,
                D10PipeProtocol.ToPayload(result));
        }
        catch (Exception ex)
        {
            return new D10ServiceResponse(requestId, false, ex.Message, null);
        }
    }

    private static bool IsPersistenceMutationMethod(D10ServiceMethod method) =>
        method is D10ServiceMethod.ConfigureMotionInput or
                  D10ServiceMethod.SaveProfile or
                  D10ServiceMethod.SaveInputMapping or
                  D10ServiceMethod.InstallWirelessAccelCalibration or
                  D10ServiceMethod.CommitWirelessAccelCalibrationCapture or
                  D10ServiceMethod.CommitWiredAccelCalibrationCapture;

    private static T RequirePayload<T>(D10ServiceRequest request)
    {
        if (request.Payload is null)
        {
            throw new InvalidDataException($"命令 {request.Method} 缺少参数。 ");
        }

        return request.Payload.Value.Deserialize<T>(D10PipeProtocol.JsonOptions)
            ?? throw new InvalidDataException($"命令 {request.Method} 参数无效。 ");
    }
}
