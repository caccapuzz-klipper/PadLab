// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

public enum WirelessHardwareCalibrationRuntimeState
{
    NotApplicable,
    Absent,
    Legacy,
    Capturing,
    Loaded,
    PendingRestart,
    Blocked
}

public enum WirelessHardwareCalibrationOrigin
{
    None,
    LegacyUnspecified,
    ExternalPoseMeans,
    GuidedLiveCapture
}

public enum WiredHardwareCalibrationRuntimeState
{
    NotApplicable,
    Absent,
    Legacy,
    Capturing,
    Loaded,
    PendingRestart,
    Blocked
}

public enum WiredHardwareCalibrationOrigin
{
    None,
    LegacyProfile,
    GuidedLiveCapture
}

public enum RuntimeBlockingReason
{
    None,
    ViGEmBusMissing,
    WirelessFirmwareUnsupported
}

public enum MotionRuntimeState
{
    Disconnected,
    Connected,
    Calibrating,
    Running,
    Stopping,
    Faulted
}

public enum D10ShortcutGestureModeSnapshot
{
    None,
    Short,
    Long
}

public enum D10ShortcutDirectionSnapshot
{
    None,
    Up,
    Right,
    Down,
    Left
}

public sealed record RuntimeSnapshot
{
    public string DriverMode { get; init; } = "Unknown";
    public string ConnectionKind { get; init; } = "Unknown";
    public bool IsWirelessDevice { get; init; }
    public string MotionSource { get; init; } = "Unknown";
    public bool VirtualControllerConnected { get; init; }
    public byte RumbleRequestedLarge { get; init; }
    public byte RumbleRequestedSmall { get; init; }
    public string RumbleOutputSource { get; init; } = "Game";
    public bool RumbleBridgeActive { get; init; }
    public byte RumbleLargeMotor { get; init; }
    public byte RumbleSmallMotor { get; init; }
    public ulong RumbleFeedbackCount { get; init; }
    public ulong RumbleWriteCount { get; init; }
    public ulong RumbleWriteErrorCount { get; init; }
    public ulong Ep81ReportCount { get; init; }
    public ulong Ep83ReportCount { get; init; }
    public ulong C05AReportCount { get; init; }
    public ulong C05CReportCount { get; init; }
    public ulong WirelessRollingDeltaTotal { get; init; }
    public int WirelessRollingCounter { get; init; }
    public string WirelessTimerType { get; init; } = "NotStarted";
    public int WirelessTimerCreationError { get; init; }
    public ulong WirelessExecutedSlotCount { get; init; }
    public ulong WirelessFailedRequestSlotCount { get; init; }
    public ulong WirelessSkippedSlotCount { get; init; }
    public ulong WirelessSkippedMotionSlotCount { get; init; }
    public ulong WirelessSkippedSpecialSlotCount { get; init; }
    public ulong WirelessConfigurationGeneration { get; init; }
    public bool SpecialM { get; init; }
    public bool SpecialM1 { get; init; }
    public bool SpecialM2 { get; init; }
    public ulong ShortcutGestureSequence { get; init; }
    public D10ShortcutGestureModeSnapshot ShortcutGestureMode { get; init; }
    public D10ShortcutDirectionSnapshot ShortcutGestureDirection { get; init; }
    public ulong MotionUpdateCount { get; init; }
    public ulong MotionSourceSamplesOverwrittenBeforeFusion { get; init; }
    public long LastMotionSourceSequenceGap { get; init; }
    public double LastMotionConsumerSourceAgeMilliseconds { get; init; }
    public double LastMotionConsumerIntervalMilliseconds { get; init; }
    public int MotionConsumerQueueDepth { get; init; }
    public int MotionConsumerQueueHighWatermark { get; init; }
    public ulong MotionConsumerQueueWakeups { get; init; }
    public ulong MotionConsumerQueueBatches { get; init; }
    public int MotionConsumerQueueMaxBatchSize { get; init; }
    public double MotionAxG { get; init; }
    public double MotionAyG { get; init; }
    public double MotionAzG { get; init; }
    public double MotionProjectedAngleRawDegrees { get; init; }
    public double MotionPlanarAxAzAngleDegrees { get; init; }
    public double MotionPitchAngleDegrees { get; init; }
    public ulong OutputSubmissionCount { get; init; }
    public ulong WatchdogNeutralizations { get; init; }
    public ulong ReconnectCount { get; init; }
    public bool FirmwareShortcutsPreserved { get; init; }
    public bool HasSavedMotionCalibration { get; init; }
    public string MotionCalibrationBranch { get; init; } = "None";
    public bool RequiresRecalibration { get; init; }
    public MotionRuntimeState State { get; init; } = MotionRuntimeState.Disconnected;
    public RuntimeBlockingReason BlockingReason { get; init; } = RuntimeBlockingReason.None;
    public string? OpenedDevicePath { get; init; }
    public string? OpenedDeviceInstanceId { get; init; }
    public bool DriverOpen { get; init; }
    public bool DevicePresent { get; init; }
    public bool Ep83Ready { get; init; }
    public bool Ep81Ready { get; init; }
    public bool CaptureActive { get; init; }
    public bool MotionInputEnabled { get; init; }
    public WirelessHardwareCalibrationRuntimeState WirelessHardwareCalibrationState { get; init; } = WirelessHardwareCalibrationRuntimeState.NotApplicable;
    public WirelessHardwareCalibrationOrigin WirelessHardwareCalibrationOrigin { get; init; } = WirelessHardwareCalibrationOrigin.None;
    public bool WirelessHardwareCalibrationProductEligible { get; init; }
    public Guid? WirelessHardwareCalibrationAuthorityId { get; init; }
    public DateTimeOffset? WirelessHardwareCalibrationCalibratedAt { get; init; }
    public WiredHardwareCalibrationRuntimeState WiredHardwareCalibrationState { get; init; } = WiredHardwareCalibrationRuntimeState.NotApplicable;
    public WiredHardwareCalibrationOrigin WiredHardwareCalibrationOrigin { get; init; } = WiredHardwareCalibrationOrigin.None;
    public bool WiredHardwareCalibrationProductEligible { get; init; }
    public Guid? WiredHardwareCalibrationAuthorityId { get; init; }
    public DateTimeOffset? WiredHardwareCalibrationCalibratedAt { get; init; }
    public int WirelessEp0BudgetHz { get; init; } = WirelessReportRatePolicy.TotalBudgetHz;
    public int WirelessMotionTargetRateHz { get; init; } = WirelessReportRatePolicy.FormalMotionRateHz;
    public int WirelessSpecialTargetRateHz { get; init; } = WirelessReportRatePolicy.FormalSpecialRateHz;
    public bool LxOverrideEnabled { get; init; }
    public bool MouseMotionMode { get; init; }
    public MotionOutputMode MotionMode { get; init; }
    public bool GyroStickRightStick { get; init; }
    public int MouseValidInputs { get; init; }
    public int MousePressedInputs { get; init; }
    public byte MouseRawLT { get; init; }
    public byte MouseRawRT { get; init; }
    public TriggerRuntimeSnapshot LeftTriggerRuntime { get; init; }
    public TriggerRuntimeSnapshot RightTriggerRuntime { get; init; }
    // Existing IPC field name retained; permission now applies to the selected motion mode.
    public bool MouseOutputPermitted { get; init; }
    public double MouseVelocityX { get; init; }
    public double MouseVelocityY { get; init; }
    public int MouseDeltaX { get; init; }
    public int MouseDeltaY { get; init; }
    public bool MotionOverrideEnabled { get; init; }
    public bool TiltRightStick { get; init; }
    public bool TiltHorizontalEnabled { get; init; }
    public bool TiltVerticalEnabled { get; init; }
    public double VerticalAngleDegrees { get; init; }
    public int TargetLy { get; init; }
    public int TargetRx { get; init; }
    public int TargetRy { get; init; }
    public int AppliedLy { get; init; }
    public int AppliedRx { get; init; }
    public int AppliedRy { get; init; }

    public double CalibrationProgress { get; init; }
    public int CalibrationSamples { get; init; }
    public double CenterAngleDegrees { get; init; }
    public double GyroBiasGz { get; init; }
    public double AccelAngleDegrees { get; init; }
    public double AccelMagnitudeG { get; init; }
    public double GyroRateDegreesPerSecond { get; init; }
    public double RawDeltaTimeSeconds { get; init; }
    public double UsedDeltaTimeSeconds { get; init; }
    public double FilteredAngleDegrees { get; init; }
    public double SmoothedGyroRateDegreesPerSecond { get; init; }
    public bool VelocityLeadGateActive { get; init; }
    public double VelocityLeadAngleDegrees { get; init; }
    public double ControlAngleDegrees { get; init; }
    public double SteeringLinearNormalized { get; init; }
    public double SteeringCurveBoost { get; init; }
    public double SteeringNormalized { get; init; }
    public string SteeringCurveName { get; init; } = "Linear";
    public string TrajectoryState { get; init; } = "—";
    public double TrajectoryResidualDps { get; init; }
    public ulong TrajectoryHeldSamples { get; init; }
    public ulong TrajectoryConfirmedSamples { get; init; }
    public ulong TrajectoryRejectedSamples { get; init; }
    public double VibrationRmsDps { get; init; }
    public double VibrationStrength { get; init; }
    public double BaseVibrationGain { get; init; } = 1.0;
    public double LeadVibrationGain { get; init; } = 1.0;
    public int TargetLx { get; init; }
    public int PhysicalLx { get; init; }
    public int PhysicalLy { get; init; }
    public int PhysicalRx { get; init; }
    public int PhysicalRy { get; init; }
    public int AppliedLx { get; init; }
    public ulong SuccessCount { get; init; }
    public ulong ErrorCount { get; init; }
    public ulong TimeoutCount { get; init; }
    public ulong HeartbeatCount { get; init; }
    public ulong TargetSendCount { get; init; }
    public ulong KeepAliveCount { get; init; }
    public ulong LateHeartbeatCount { get; init; }
    public ulong DroppedTargetCount { get; init; }
    public int OutputQueueDepth { get; init; }
    public int OutputQueueHighWatermark { get; init; }
    public string LastOutputKind { get; init; } = "—";
    public double LastHeartbeatGapMilliseconds { get; init; }
    public double MaximumHeartbeatGapMilliseconds { get; init; }
    public double LastHeartbeatAgeMilliseconds { get; init; }
    public double LastTargetAgeMilliseconds { get; init; }
    public ulong RejectedAccelSamples { get; init; }
    public ulong RejectedGyroSamples { get; init; }
    public ulong ClampedDeltaSamples { get; init; }
    public string? LastDiagnosticReason { get; init; }
    public string? DiagnosticCsvPath { get; init; }
    public BlackBoxStatus BlackBox { get; init; } = new(
        Armed: false,
        CaptureActive: false,
        EngineeringFullCaptureEnabled: false,
        EngineeringFullCapturePendingExport: false,
        BufferedFrames: 0,
        BufferedSeconds: 0.0,
        CaptureCount: 0,
        LastTriggerReason: null,
        LastExportPath: null,
        LastExportError: null,
        DirectoryPath: string.Empty);
    public string? LastError { get; init; }
}
