// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Reflection;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Protocol.Ipc;

public static class D10PipeProtocol
{
    public const string PipeName = "D10MotionService.v53.RumbleTuning1";
    public const int Version = 53;

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static JsonElement ToPayload<T>(T value) =>
        JsonSerializer.SerializeToElement(value, JsonOptions);
}

public enum D10ServiceMethod
{
    Ping,
    GetState,
    Refresh,
    ConfigureMotionInput,
    StartMotion,
    RecalibrateMotion,
    StopMotion,
    SaveProfile,
    GetInputMapping,
    SaveInputMapping,
    StartMacroRecording,
    GetMacroRecording,
    StopMacroRecording,
    PlayShortcutFeedback,
    MarkBlackBox,
    PrepareOfficialMode,
    ShutdownService,
    EnableEngineeringDiagnostics,
    DisableEngineeringDiagnostics,
    InstallWirelessAccelCalibration,
    BeginWirelessAccelCalibrationCapture,
    GetWirelessAccelCalibrationCapture,
    CancelWirelessAccelCalibrationCapture,
    CommitWirelessAccelCalibrationCapture,
    BeginWiredAccelCalibrationCapture,
    GetWiredAccelCalibrationCapture,
    CancelWiredAccelCalibrationCapture,
    CommitWiredAccelCalibrationCapture,
    RecenterMotion,
    GetLivePreview,
    TestRumble
}

public sealed record D10ServiceRequest(
    Guid RequestId,
    int ProtocolVersion,
    D10ServiceMethod Method,
    JsonElement? Payload,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool PreserveMappingWhenUnchanged = false);

public sealed record D10ServiceResponse(
    Guid RequestId,
    bool Success,
    string? Error,
    JsonElement? Payload);

public sealed record D10ServiceState(
    RuntimeSnapshot Snapshot,
    MotionProfile Profile,
    string LogPath,
    IReadOnlyList<string> RecentLogLines,
    DateTimeOffset ServiceStartedAt,
    string BackendName);

public sealed record MarkBlackBoxRequest(string Reason);
public sealed record MarkBlackBoxResult(bool Accepted);
public sealed record EnableEngineeringDiagnosticsResult(bool Accepted, bool Enabled);

public sealed record WirelessAccelCalibrationPoseMean(
    int PoseIndex,
    int SampleCount,
    double MeanAx,
    double MeanAy,
    double MeanAz);

public sealed record InstallWirelessAccelCalibrationRequest(
    string DeviceInstanceId,
    IReadOnlyList<WirelessAccelCalibrationPoseMean> Poses,
    string SourceCaptureSha256);

public sealed record InstallWirelessAccelCalibrationResult(
    bool Accepted,
    string DeviceInstanceId,
    string CalibrationFingerprint,
    bool RestartRequired,
    string Message);

public enum WirelessAccelCalibrationCaptureStage
{
    WaitingForStability,
    WaitingForMovement,
    ReadyToCommit,
    Completed,
    Cancelled,
    Interrupted,
    Failed
}

public sealed record BeginWirelessAccelCalibrationCaptureRequest(string DeviceInstanceId);
public sealed record WirelessAccelCalibrationCaptureRequest(Guid SessionId);

public sealed record WirelessAccelCalibrationCaptureSnapshot(
    Guid SessionId,
    WirelessAccelCalibrationCaptureStage Stage,
    int CurrentPoseIndex,
    int AcceptedPoseCount,
    double StabilityProgress,
    bool StabilityDeviationAvailable,
    double StabilityDeviationG,
    double StabilityLimitG,
    long StabilityResetSequence,
    double LastViolationDeviationG,
    bool MovementRequired,
    string Message,
    bool ReadyToCommit);

public sealed record BeginWirelessAccelCalibrationCaptureResult(
    bool Accepted,
    string DeviceInstanceId,
    WirelessAccelCalibrationCaptureSnapshot Capture);

public sealed record CommitWirelessAccelCalibrationCaptureResult(
    bool Accepted,
    string DeviceInstanceId,
    string CalibrationFingerprint,
    Guid CalibrationAuthorityId,
    bool RestartRequired,
    string Message);

public sealed record WiredAccelCalibrationPoseMean(
    int PoseIndex,
    int SampleCount,
    double MeanAx,
    double MeanAy,
    double MeanAz);

public enum WiredHardwareCalibrationCaptureStage
{
    WaitingForStability,
    WaitingForMovement,
    ReadyToCommit,
    Completed,
    Cancelled,
    Interrupted,
    Failed
}

public sealed record BeginWiredAccelCalibrationCaptureRequest(string DeviceInstanceId);
public sealed record WiredAccelCalibrationCaptureRequest(Guid SessionId);

public sealed record WiredAccelCalibrationCaptureSnapshot(
    Guid SessionId,
    WiredHardwareCalibrationCaptureStage Stage,
    int CurrentPoseIndex,
    int AcceptedPoseCount,
    double StabilityProgress,
    bool StabilityDeviationAvailable,
    double StabilityDeviationG,
    double StabilityLimitG,
    long StabilityResetSequence,
    double LastViolationDeviationG,
    bool MovementRequired,
    string Message,
    bool ReadyToCommit);

public sealed record BeginWiredAccelCalibrationCaptureResult(
    bool Accepted,
    string DeviceInstanceId,
    WiredAccelCalibrationCaptureSnapshot Capture);

public sealed record CommitWiredAccelCalibrationCaptureResult(
    bool Accepted,
    string DeviceInstanceId,
    string CalibrationFingerprint,
    Guid CalibrationAuthorityId,
    bool RestartRequired,
    string Message);

public sealed record PingResult(string ServiceVersion, DateTimeOffset StartedAt, string ReleaseBuildId)
{
    public IReadOnlyList<string> Capabilities { get; init; } = Array.Empty<string>();
}

public static class D10BuildIdentity
{
    public const string Unstamped = "DEVELOPMENT_UNSTAMPED";

    public static string EntryAssemblyReleaseBuildId
    {
        get
        {
            Assembly? entry = Assembly.GetEntryAssembly();
            string? value = entry?.GetCustomAttributes<AssemblyMetadataAttribute>()
                .SingleOrDefault(attribute =>
                    string.Equals(attribute.Key, "ReleaseBuildId", StringComparison.Ordinal))
                ?.Value;
            return string.IsNullOrWhiteSpace(value) ? Unstamped : value;
        }
    }
}
public sealed record PrepareOfficialModeResult(bool Accepted, string Message);
public sealed record ShutdownServiceResult(bool Accepted);

public sealed record ConfigureMotionInputRequest(bool Enabled, int MotionRateHz, int SpecialRateHz);
public sealed record PlayShortcutFeedbackRequest(D10ShortcutFeedbackPattern Pattern);
public sealed record PlayShortcutFeedbackResult(bool Accepted);

public sealed record TestRumbleRequest(byte Left, byte Right, RumbleTuning Expected);
