// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

// Read-only presentation projection; never used as input or persistence authority.
public sealed record LivePreviewSnapshot
{
    public MotionRuntimeState State { get; init; } = MotionRuntimeState.Disconnected;
    public bool Ep81Ready { get; init; }
    public bool Ep83Ready { get; init; }
    public bool VirtualControllerConnected { get; init; }
    public byte RumbleRequestedLarge { get; init; }
    public byte RumbleRequestedSmall { get; init; }
    public string RumbleOutputSource { get; init; } = "Game";
    public bool RumbleBridgeActive { get; init; }
    public byte RumbleLargeMotor { get; init; }
    public byte RumbleSmallMotor { get; init; }
    public bool MouseMotionMode { get; init; }
    public MotionOutputMode MotionMode { get; init; }
    public bool GyroStickRightStick { get; init; }
    public int MouseValidInputs { get; init; }
    public byte MouseRawLT { get; init; }
    public byte MouseRawRT { get; init; }
    public TriggerRuntimeSnapshot LeftTriggerRuntime { get; init; }
    public TriggerRuntimeSnapshot RightTriggerRuntime { get; init; }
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
    public double CalibrationProgress { get; init; }
    public int CalibrationSamples { get; init; }
    public double ControlAngleDegrees { get; init; }
    public double FilteredAngleDegrees { get; init; }
    public bool VelocityLeadGateActive { get; init; }
    public double VelocityLeadAngleDegrees { get; init; }
    public string SteeringCurveName { get; init; } = "Linear";
    public double SteeringLinearNormalized { get; init; }
    public double SteeringCurveBoost { get; init; }
    public double SteeringNormalized { get; init; }
    public double GyroRateDegreesPerSecond { get; init; }
    public double AccelMagnitudeG { get; init; }
    public double RawDeltaTimeSeconds { get; init; }
    public double UsedDeltaTimeSeconds { get; init; }
    public double MotionAxG { get; init; }
    public double MotionAyG { get; init; }
    public double MotionAzG { get; init; }
    public double MotionProjectedAngleRawDegrees { get; init; }
    public double MotionPlanarAxAzAngleDegrees { get; init; }
    public double MotionPitchAngleDegrees { get; init; }
    public int TargetLx { get; init; }
    public int TargetLy { get; init; }
    public int TargetRx { get; init; }
    public int TargetRy { get; init; }
    public int AppliedLx { get; init; }
    public int AppliedLy { get; init; }
    public int AppliedRx { get; init; }
    public int AppliedRy { get; init; }
    public int PhysicalLx { get; init; }
    public int PhysicalLy { get; init; }
    public int PhysicalRx { get; init; }
    public int PhysicalRy { get; init; }
    public string TrajectoryState { get; init; } = "—";
    public double TrajectoryResidualDps { get; init; }
    public double VibrationRmsDps { get; init; }
    public double VibrationStrength { get; init; }
    public double BaseVibrationGain { get; init; } = 1.0;
    public double LeadVibrationGain { get; init; } = 1.0;
    public double LastMotionConsumerSourceAgeMilliseconds { get; init; }
    public double LastMotionConsumerIntervalMilliseconds { get; init; }
    public double LastTargetAgeMilliseconds { get; init; }
    public long SampleTimestamp { get; init; }

    public static LivePreviewSnapshot FromSnapshot(RuntimeSnapshot snapshot) => new()
    {
        State = snapshot.State,
        RumbleBridgeActive = snapshot.RumbleBridgeActive,
        RumbleRequestedLarge = snapshot.RumbleRequestedLarge,
        RumbleRequestedSmall = snapshot.RumbleRequestedSmall,
        RumbleLargeMotor = snapshot.RumbleLargeMotor,
        RumbleSmallMotor = snapshot.RumbleSmallMotor,
        RumbleOutputSource = snapshot.RumbleOutputSource,
        Ep81Ready = snapshot.Ep81Ready,
        Ep83Ready = snapshot.Ep83Ready,
        VirtualControllerConnected = snapshot.VirtualControllerConnected,
        MouseMotionMode = snapshot.MouseMotionMode,
        MotionMode = snapshot.MotionMode,
        GyroStickRightStick = snapshot.GyroStickRightStick,
        MouseValidInputs = snapshot.MouseValidInputs,
        MouseRawLT = snapshot.MouseRawLT,
        MouseRawRT = snapshot.MouseRawRT,
        LeftTriggerRuntime = snapshot.LeftTriggerRuntime,
        RightTriggerRuntime = snapshot.RightTriggerRuntime,
        MouseOutputPermitted = snapshot.MouseOutputPermitted,
        MouseVelocityX = snapshot.MouseVelocityX,
        MouseVelocityY = snapshot.MouseVelocityY,
        MouseDeltaX = snapshot.MouseDeltaX,
        MouseDeltaY = snapshot.MouseDeltaY,
        MotionOverrideEnabled = snapshot.MotionOverrideEnabled,
        TiltRightStick = snapshot.TiltRightStick,
        TiltHorizontalEnabled = snapshot.TiltHorizontalEnabled,
        TiltVerticalEnabled = snapshot.TiltVerticalEnabled,
        VerticalAngleDegrees = snapshot.VerticalAngleDegrees,
        CalibrationProgress = snapshot.CalibrationProgress,
        CalibrationSamples = snapshot.CalibrationSamples,
        ControlAngleDegrees = snapshot.ControlAngleDegrees,
        FilteredAngleDegrees = snapshot.FilteredAngleDegrees,
        VelocityLeadGateActive = snapshot.VelocityLeadGateActive,
        VelocityLeadAngleDegrees = snapshot.VelocityLeadAngleDegrees,
        SteeringCurveName = snapshot.SteeringCurveName,
        SteeringLinearNormalized = snapshot.SteeringLinearNormalized,
        SteeringCurveBoost = snapshot.SteeringCurveBoost,
        SteeringNormalized = snapshot.SteeringNormalized,
        GyroRateDegreesPerSecond = snapshot.GyroRateDegreesPerSecond,
        AccelMagnitudeG = snapshot.AccelMagnitudeG,
        RawDeltaTimeSeconds = snapshot.RawDeltaTimeSeconds,
        UsedDeltaTimeSeconds = snapshot.UsedDeltaTimeSeconds,
        MotionAxG = snapshot.MotionAxG,
        MotionAyG = snapshot.MotionAyG,
        MotionAzG = snapshot.MotionAzG,
        MotionProjectedAngleRawDegrees = snapshot.MotionProjectedAngleRawDegrees,
        MotionPlanarAxAzAngleDegrees = snapshot.MotionPlanarAxAzAngleDegrees,
        MotionPitchAngleDegrees = snapshot.MotionPitchAngleDegrees,
        TargetLx = snapshot.TargetLx,
        TargetLy = snapshot.TargetLy,
        TargetRx = snapshot.TargetRx,
        TargetRy = snapshot.TargetRy,
        AppliedLx = snapshot.AppliedLx,
        AppliedLy = snapshot.AppliedLy,
        AppliedRx = snapshot.AppliedRx,
        AppliedRy = snapshot.AppliedRy,
        PhysicalLx = snapshot.PhysicalLx,
        PhysicalLy = snapshot.PhysicalLy,
        PhysicalRx = snapshot.PhysicalRx,
        PhysicalRy = snapshot.PhysicalRy,
        TrajectoryState = snapshot.TrajectoryState,
        TrajectoryResidualDps = snapshot.TrajectoryResidualDps,
        VibrationRmsDps = snapshot.VibrationRmsDps,
        VibrationStrength = snapshot.VibrationStrength,
        BaseVibrationGain = snapshot.BaseVibrationGain,
        LeadVibrationGain = snapshot.LeadVibrationGain,
        LastTargetAgeMilliseconds = snapshot.LastTargetAgeMilliseconds,
        LastMotionConsumerIntervalMilliseconds = snapshot.LastMotionConsumerIntervalMilliseconds,
        LastMotionConsumerSourceAgeMilliseconds = snapshot.LastMotionConsumerSourceAgeMilliseconds,
    };
}
