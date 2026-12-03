// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.
// Adaptive Motion Engine (AME): original PadLab implementation by Murphy605 (AI-assisted development).

using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

/// <summary>
/// Transport-agnostic adaptive motion preprocessing used by motion modes.
///
/// P0.8 Beta2 extraction rule: this class contains the exact P0.8/P1b gyro-side
/// behavior that previously lived inside SteeringFusionEngine: real-dt clamping,
/// TrajectoryGate, optional 18-45 Hz motor cancellation, the motion-aware 8 ms
/// detector gate, and the original P0.7a VibrationGuard gain calculation.
///
/// It deliberately does not map motion to LX/RY/mouse/etc. Future motion modes can
/// consume the same cleaned/base/lead gyro streams without duplicating transport or
/// vibration logic.
/// </summary>
internal sealed class AdaptiveMotionEngine
{
    private readonly MotionProfile _profile;
    private readonly GyroTrajectoryGate _trajectoryGate;
    private readonly MotionVibrationGuard _vibrationGuard;
    private readonly AdaptiveMotorInterferenceCanceller _motorCanceller = new();
    private bool _motorCancellationActive;
    private bool _fastVibrationDetectorEnabled;
    private ulong _clampedDeltaSamples;

    internal AdaptiveMotionEngine(MotionProfile profile)
    {
        _profile = profile.CloneValidated();
        _trajectoryGate = new GyroTrajectoryGate(_profile);
        _vibrationGuard = new MotionVibrationGuard(_profile);
    }

    internal void Reset()
    {
        _vibrationGuard.Reset();
        _motorCancellationActive = false;
        _fastVibrationDetectorEnabled = false;
        _clampedDeltaSamples = 0;
        _motorCanceller.Reset();
        _trajectoryGate.Reset();
    }

    internal void SetMotorCancellationActive(bool active)
    {
        if (_motorCancellationActive == active)
        {
            return;
        }

        _motorCancellationActive = active;
        _motorCanceller.Reset();
    }

    internal void SetFastVibrationDetectorEnabled(bool enabled)
    {
        if (_fastVibrationDetectorEnabled == enabled)
        {
            return;
        }

        _fastVibrationDetectorEnabled = enabled;
        _vibrationGuard.ResetFastDetector();
    }

    internal AdaptiveMotionResult Update(
        double gyroRateDegreesPerSecond,
        double rawDeltaTimeSeconds,
        bool independentGyroEvidence,
        bool freshnessGuardEnabled)
    {
        var deltaTimeValid = double.IsFinite(rawDeltaTimeSeconds) && rawDeltaTimeSeconds > 0.0;
        var usedDeltaTimeSeconds = deltaTimeValid
            ? Math.Min(rawDeltaTimeSeconds, _profile.MaximumSampleDeltaSeconds)
            : 0.010;
        var deltaTimeClamped = !deltaTimeValid || rawDeltaTimeSeconds > _profile.MaximumSampleDeltaSeconds;
        if (deltaTimeClamped)
        {
            _clampedDeltaSamples++;
        }

        var trajectory = _trajectoryGate.Update(
            gyroRateDegreesPerSecond,
            independentGyroEvidence,
            rawDeltaTimeSeconds,
            freshnessGuardEnabled);
        var trajectoryRate = trajectory.EffectiveRateDps;

        MotorCancellationResult motorCancellation = _motorCanceller.Update(
            trajectoryRate,
            usedDeltaTimeSeconds,
            _motorCancellationActive);
        var vibrationInputRate = motorCancellation.CleanRateDps;

        VibrationGuardResult vibration = _vibrationGuard.Update(vibrationInputRate,
            usedDeltaTimeSeconds, motorCancellation.MotionReferenceDps, _fastVibrationDetectorEnabled);

        return new AdaptiveMotionResult(
            Trajectory: trajectory,
            MotorCancellation: motorCancellation,
            FastDetectorActive: vibration.FastDetectorActive,
            VibrationDetectorResidualDps: vibration.DetectorResidual,
            VibrationReferenceRateDps: vibration.ReferenceRate,
            VibrationResidualDps: vibration.Residual,
            VibrationRmsDps: vibration.Rms,
            VibrationStrength: vibration.Strength,
            BaseVibrationGain: vibration.BaseGain,
            LeadVibrationGain: vibration.LeadGain,
            BaseGyroRateDps: vibration.BaseRate,
            LeadGyroRateDps: vibration.LeadRate,
            RawDeltaTimeSeconds: rawDeltaTimeSeconds,
            UsedDeltaTimeSeconds: usedDeltaTimeSeconds,
            DeltaTimeClamped: deltaTimeClamped,
            ClampedDeltaSamples: _clampedDeltaSamples);
    }


}

internal readonly record struct AdaptiveMotionResult(
    GyroTrajectoryResult Trajectory,
    MotorCancellationResult MotorCancellation,
    bool FastDetectorActive,
    double VibrationDetectorResidualDps,
    double VibrationReferenceRateDps,
    double VibrationResidualDps,
    double VibrationRmsDps,
    double VibrationStrength,
    double BaseVibrationGain,
    double LeadVibrationGain,
    double BaseGyroRateDps,
    double LeadGyroRateDps,
    double RawDeltaTimeSeconds,
    double UsedDeltaTimeSeconds,
    bool DeltaTimeClamped,
    ulong ClampedDeltaSamples);
