// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.


using System.Numerics;
using D10Motion.Protocol.Contracts;
namespace D10Motion.Core.P0U;

public sealed class SteeringFusionEngine
{
    private readonly MotionProfile _profile;
    private readonly AdaptiveMotionEngine _adaptiveMotion;
    private readonly AttitudeFusionAxis _attitudeFusion;
    private readonly AttitudeFusion3D? _attitudeFusion3D;
    private double _smoothedLeadGyroRate;
    private bool _velocityLeadGateActive;
    private int _previousTargetLx;

    public SteeringFusionEngine(MotionProfile profile)
    {
        _profile = profile.CloneValidated();
        _adaptiveMotion = new AdaptiveMotionEngine(_profile);
        _attitudeFusion = new AttitudeFusionAxis(_profile);
    }

    public SteeringFusionEngine(
        MotionProfile profile,
        ThreeDimensionalCenterCalibration threeDimensionalCalibration)
        : this(profile)
    {
        _attitudeFusion3D = new AttitudeFusion3D(_profile, threeDimensionalCalibration);
    }

    internal Vector3 ControlCenter => _attitudeFusion3D!.ControlCenter;

    internal void InitializeGrip(Vector3 gravity, Vector3? restoredCenter = null)
    {
        _attitudeFusion3D!.InitializeGrip(gravity, restoredCenter);
    }

    internal Vector3 Recenter()
    {
        _attitudeFusion3D!.Recenter();
        _smoothedLeadGyroRate = 0.0;
        _velocityLeadGateActive = false;
        _previousTargetLx = 0;
        return _attitudeFusion3D.ControlCenter;
    }

    public void Reset()
    {
        _attitudeFusion.Reset();
        _attitudeFusion3D?.Reset();
        _smoothedLeadGyroRate = 0.0;
        _velocityLeadGateActive = false;
        _previousTargetLx = 0;
        _adaptiveMotion.Reset();
    }


    public void SetExperimentalMotorCancellationActive(bool active) =>
        _adaptiveMotion.SetMotorCancellationActive(active);

    public void SetExperimentalFastVibrationDetectorActive(bool active) =>
        _adaptiveMotion.SetFastVibrationDetectorEnabled(active);

    public SteeringSample Update(
        double accelAngleDegrees,
        double accelMagnitudeG,
        double gyroRateDegreesPerSecond,
        double rawDeltaTimeSeconds,
        bool independentGyroEvidence,
        bool freshnessGuardEnabled,
        double accelXG = double.NaN,
        double accelYG = double.NaN,
        double accelZG = double.NaN,
        double gyroXDegreesPerSecond = double.NaN,
        double gyroYDegreesPerSecond = double.NaN)
    {
        AdaptiveMotionResult motion = _adaptiveMotion.Update(
            gyroRateDegreesPerSecond,
            rawDeltaTimeSeconds,
            independentGyroEvidence,
            freshnessGuardEnabled);
        GyroTrajectoryResult trajectory = motion.Trajectory;
        MotorCancellationResult motorCancellation = motion.MotorCancellation;
        bool fastDetectorActuallyActive = motion.FastDetectorActive;
        double vibrationDetectorResidual = motion.VibrationDetectorResidualDps;
        double vibrationResidual = motion.VibrationResidualDps;
        double vibrationRms = motion.VibrationRmsDps;
        double vibrationStrength = motion.VibrationStrength;
        double baseVibrationGain = motion.BaseVibrationGain;
        double leadVibrationGain = motion.LeadVibrationGain;
        double baseGyroRate = motion.BaseGyroRateDps;
        double leadGyroRate = motion.LeadGyroRateDps;
        double usedDeltaTimeSeconds = motion.UsedDeltaTimeSeconds;
        bool deltaTimeClamped = motion.DeltaTimeClamped;

        double predictedAngle;
        bool accelFinite;
        bool magnitudeAccepted;
        double accelJumpDegrees;
        double accelInnovationDegrees;
        bool isolatedAccelJump;
        bool accelAccepted;
        bool neutralReacquired;
        double filteredAngle;
        double verticalAngle = 0.0;
        ulong rejectedAccelSamples;

        if (_attitudeFusion3D is not null &&
            double.IsFinite(accelXG) &&
            double.IsFinite(accelYG) &&
            double.IsFinite(accelZG) &&
            double.IsFinite(gyroXDegreesPerSecond) &&
            double.IsFinite(gyroYDegreesPerSecond))
        {
            _attitudeFusion3D.Update(
                accelXG,
                accelYG,
                accelZG,
                accelMagnitudeG,
                gyroXDegreesPerSecond,
                gyroYDegreesPerSecond,
                gyroRateDegreesPerSecond,
                usedDeltaTimeSeconds);
            predictedAngle = _attitudeFusion3D.PredictedAngleDegrees;
            accelFinite = _attitudeFusion3D.AccelFinite;
            magnitudeAccepted = _attitudeFusion3D.MagnitudeAccepted;
            accelJumpDegrees = _attitudeFusion3D.AccelJumpDegrees;
            accelInnovationDegrees = _attitudeFusion3D.AccelInnovationDegrees;
            isolatedAccelJump = _attitudeFusion3D.IsolatedAccelJump;
            accelAccepted = _attitudeFusion3D.AccelAccepted;
            neutralReacquired = false;
            filteredAngle = _attitudeFusion3D.FilteredAngleDegrees;
            verticalAngle = _attitudeFusion3D.VerticalAngleDegrees;
            rejectedAccelSamples = _attitudeFusion3D.RejectedAccelSamples;
        }
        else
        {
            _attitudeFusion.Update(
                accelAngleDegrees,
                accelMagnitudeG,
                baseGyroRate,
                usedDeltaTimeSeconds);
            predictedAngle = _attitudeFusion.PredictedAngleDegrees;
            accelFinite = _attitudeFusion.AccelFinite;
            magnitudeAccepted = _attitudeFusion.MagnitudeAccepted;
            accelJumpDegrees = _attitudeFusion.AccelJumpDegrees;
            accelInnovationDegrees = _attitudeFusion.AccelInnovationDegrees;
            isolatedAccelJump = _attitudeFusion.IsolatedAccelJump;
            accelAccepted = _attitudeFusion.AccelAccepted;
            neutralReacquired = _attitudeFusion.NeutralReacquired;
            filteredAngle = _attitudeFusion.FilteredAngleDegrees;
            rejectedAccelSamples = _attitudeFusion.RejectedAccelSamples;
        }

        var gyroUsableForLead = !trajectory.HardRejected && !trajectory.HeldForConfirmation;
        if (neutralReacquired)
        {
            _smoothedLeadGyroRate = 0.0;
            _velocityLeadGateActive = false;
        }
        else if (!_profile.VelocityLeadEnabled || !gyroUsableForLead)
        {
            _velocityLeadGateActive = false;
        }
        else
        {
            var absoluteGyroRate = Math.Abs(leadGyroRate);
            if (_velocityLeadGateActive)
            {
                if (absoluteGyroRate <= _profile.VelocityLeadExitThresholdDps)
                {
                    _velocityLeadGateActive = false;
                }
            }
            else if (absoluteGyroRate >= _profile.VelocityLeadEnterThresholdDps)
            {
                _velocityLeadGateActive = true;
            }
        }

        var leadRateInput = _velocityLeadGateActive
            ? ApplySymmetricDeadband(leadGyroRate, _profile.VelocityLeadDeadbandDps)
            : 0.0;
        var leadSmoothingAlpha = usedDeltaTimeSeconds /
                                 (_profile.VelocityLeadSmoothingSeconds + usedDeltaTimeSeconds);
        _smoothedLeadGyroRate += leadSmoothingAlpha *
            (leadRateInput - _smoothedLeadGyroRate);

        var rawVelocityLeadAngle = _profile.VelocityLeadEnabled
            ? Math.Clamp(
                _smoothedLeadGyroRate * _profile.VelocityLeadTimeSeconds,
                -_profile.VelocityLeadMaximumDegrees,
                _profile.VelocityLeadMaximumDegrees)
            : 0.0;
        var velocityLeadAngle = ApplyDeadzoneAwareVelocityLead(
            filteredAngle,
            rawVelocityLeadAngle,
            _profile.DeadzoneDegrees);
        var controlAngle = Math.Clamp(filteredAngle + velocityLeadAngle, -90.0, 90.0);
        var steeringMap = MapAngle(controlAngle);
        var normalized = steeringMap.FinalNormalized;
        var targetLx = Math.Clamp(
            (int)Math.Round((_profile.TiltHorizontalInverted ? normalized : -normalized) * 32767.0),
            -32767,
            32767);
        var targetLxDelta = targetLx - _previousTargetLx;
        _previousTargetLx = targetLx;

        var diagnosticReason = BuildDiagnosticReason(
            accelFinite,
            magnitudeAccepted,
            isolatedAccelJump,
            trajectory,
            deltaTimeClamped);

        return new SteeringSample(
            AccelAngleDegrees: accelAngleDegrees,
            AccelMagnitudeG: accelMagnitudeG,
            GyroRateDegreesPerSecond: gyroRateDegreesPerSecond,
            TrajectoryPredictedRateDps: trajectory.PredictedRateDps,
            TrajectoryEffectiveRateDps: trajectory.EffectiveRateDps,
            TrajectoryResidualDps: trajectory.ResidualDps,
            TrajectoryState: trajectory.State,
            TrajectoryHeldForConfirmation: trajectory.HeldForConfirmation,
            TrajectoryConfirmedFromSecondFrame: trajectory.ConfirmedFromSecondFrame,
            TrajectoryRejectedPreviousCandidate: trajectory.RejectedPreviousCandidate,
            GyroHardRejected: trajectory.HardRejected,
            TrajectoryPendingCandidate: trajectory.PendingCandidate,
            ExperimentalMotorCancellationActive: motorCancellation.Active,
            ExperimentalFastVibrationDetectorActive: fastDetectorActuallyActive,
            MotorCancellationLearning: motorCancellation.Learning,
            MotorCancellationConfidence: motorCancellation.Confidence,
            MotorCancellationPrimaryFrequencyHz: motorCancellation.PrimaryFrequencyHz,
            MotorCancellationSecondaryFrequencyHz: motorCancellation.SecondaryFrequencyHz,
            MotorCancellationEstimatedDps: motorCancellation.EstimatedInterferenceDps,
            MotorCancellationCleanRateDps: motorCancellation.CleanRateDps,
            MotorCancellationMotionReferenceDps: motorCancellation.MotionReferenceDps,
            VibrationDetectorResidualDps: vibrationDetectorResidual,
            VibrationReferenceRateDps: motion.VibrationReferenceRateDps,
            VibrationResidualDps: vibrationResidual,
            VibrationRmsDps: vibrationRms,
            VibrationStrength: vibrationStrength,
            BaseVibrationGain: baseVibrationGain,
            LeadVibrationGain: leadVibrationGain,
            BaseGyroRateDps: baseGyroRate,
            LeadGyroRateDps: leadGyroRate,
            RawDeltaTimeSeconds: rawDeltaTimeSeconds,
            UsedDeltaTimeSeconds: usedDeltaTimeSeconds,
            DeltaTimeClamped: deltaTimeClamped,
            PredictedAngleDegrees: predictedAngle,
            AccelJumpDegrees: accelJumpDegrees,
            AccelInnovationDegrees: accelInnovationDegrees,
            FilteredAngleDegrees: filteredAngle,
            SmoothedGyroRateDegreesPerSecond: _smoothedLeadGyroRate,
            VelocityLeadGateActive: _velocityLeadGateActive,
            VelocityLeadAngleDegrees: velocityLeadAngle,
            ControlAngleDegrees: controlAngle,
            SteeringLinearNormalized: steeringMap.LinearNormalized,
            SteeringCurveBoost: steeringMap.CurveBoost,
            SteeringNormalized: normalized,
            SteeringCurveName: steeringMap.CurveName,
            TargetLx: targetLx,
            TargetLxDelta: targetLxDelta,
            AccelAccepted: accelAccepted,
            GyroAccepted: !trajectory.HardRejected && !trajectory.HeldForConfirmation,
            RejectedAccelSamples: rejectedAccelSamples,
            RejectedGyroSamples: trajectory.IsolatedRejectCount + trajectory.HardRejectCount,
            TrajectoryHeldSamples: trajectory.HeldCount,
            TrajectoryConfirmedSamples: trajectory.ConfirmedCount,
            TrajectoryRejectedSamples: trajectory.IsolatedRejectCount,
            GyroHardRejectedSamples: trajectory.HardRejectCount,
            ClampedDeltaSamples: motion.ClampedDeltaSamples,
            DiagnosticReason: diagnosticReason)
        {
            VerticalAngleDegrees = verticalAngle,
            TargetY = (int)Math.Round(MapAngle(verticalAngle, vertical: true).FinalNormalized *
                (_profile.TiltVerticalInverted ? 32767.0 : -32767.0))
        };
    }

    private static double ApplyDeadzoneAwareVelocityLead(
        double filteredAngleDegrees,
        double rawVelocityLeadAngleDegrees,
        double deadzoneDegrees)
    {
        if (deadzoneDegrees <= 0.0)
        {
            return rawVelocityLeadAngleDegrees;
        }

        var filteredMagnitude = Math.Abs(filteredAngleDegrees);
        if (filteredMagnitude <= deadzoneDegrees)
        {
            return 0.0;
        }

        var sameDirection = filteredAngleDegrees * rawVelocityLeadAngleDegrees > 0.0;
        if (!sameDirection)
        {
            return rawVelocityLeadAngleDegrees;
        }

        var outwardAllowance = filteredMagnitude - deadzoneDegrees;
        var appliedMagnitude = Math.Min(Math.Abs(rawVelocityLeadAngleDegrees), outwardAllowance);
        return rawVelocityLeadAngleDegrees < 0.0 ? -appliedMagnitude : appliedMagnitude;
    }

    private static double ApplySymmetricDeadband(double value, double deadband)
    {
        var magnitude = Math.Abs(value);
        if (magnitude <= deadband)
        {
            return 0.0;
        }

        var adjusted = magnitude - deadband;
        return value < 0.0 ? -adjusted : adjusted;
    }

    private SteeringMapResult MapAngle(double angleDegrees, bool vertical = false)
        => TiltResponseMapping.MapAngle(_profile, angleDegrees, vertical);

    private static string? BuildDiagnosticReason(
        bool accelFinite,
        bool magnitudeAccepted,
        bool isolatedAccelJump,
        GyroTrajectoryResult trajectory,
        bool deltaTimeClamped)
    {
        var reasons = new List<string>(6);
        if (!accelFinite)
        {
            reasons.Add("AccelNonFinite");
        }
        else if (!magnitudeAccepted)
        {
            reasons.Add("AccelMagnitude");
        }
        else if (isolatedAccelJump)
        {
            reasons.Add("AccelIsolatedJump");
        }

        if (trajectory.HardRejected)
        {
            reasons.Add("GyroHardReject");
        }
        if (trajectory.HeldForConfirmation)
        {
            reasons.Add("TrajectoryHold");
        }
        if (trajectory.RejectedPreviousCandidate)
        {
            reasons.Add("TrajectoryIsolatedReject");
        }
        if (deltaTimeClamped)
        {
            reasons.Add("SampleDeltaClamped");
        }

        return reasons.Count == 0 ? null : string.Join("+", reasons);
    }
}

internal sealed class AttitudeFusionAxis
{
    private const double NeutralReacquireAngleDegrees = 1.0;
    private const double NeutralReacquireGyroDps = 2.0;
    private const double NeutralReacquireHoldSeconds = 0.040;

    private readonly MotionProfile _profile;
    private double _filteredAngle;
    private double _previousRawAccelAngle;
    private bool _hasPreviousRawAccelAngle;
    private double _neutralReacquireSeconds;
    private ulong _rejectedAccelSamples;

    public AttitudeFusionAxis(MotionProfile profile)
    {
        _profile = profile;
    }

    public double PredictedAngleDegrees { get; private set; }
    public bool AccelFinite { get; private set; }
    public bool MagnitudeAccepted { get; private set; }
    public double AccelJumpDegrees { get; private set; }
    public double AccelInnovationDegrees { get; private set; }
    public bool IsolatedAccelJump { get; private set; }
    public bool AccelAccepted { get; private set; }
    public bool NeutralReacquired { get; private set; }
    public double FilteredAngleDegrees => _filteredAngle;
    public ulong RejectedAccelSamples => _rejectedAccelSamples;

    public void Reset()
    {
        _filteredAngle = 0.0;
        _previousRawAccelAngle = 0.0;
        _hasPreviousRawAccelAngle = false;
        _neutralReacquireSeconds = 0.0;
        _rejectedAccelSamples = 0;
        PredictedAngleDegrees = 0.0;
        AccelFinite = false;
        MagnitudeAccepted = false;
        AccelJumpDegrees = 0.0;
        AccelInnovationDegrees = 0.0;
        IsolatedAccelJump = false;
        AccelAccepted = false;
        NeutralReacquired = false;
    }

    public void Update(
        double accelAngleDegrees,
        double accelMagnitudeG,
        double baseGyroRateDegreesPerSecond,
        double usedDeltaTimeSeconds)
    {
        PredictedAngleDegrees = _filteredAngle +
            (baseGyroRateDegreesPerSecond * usedDeltaTimeSeconds);

        AccelFinite = double.IsFinite(accelAngleDegrees);
        MagnitudeAccepted =
            double.IsFinite(accelMagnitudeG) &&
            accelMagnitudeG >= _profile.AccelMagnitudeMinG &&
            accelMagnitudeG <= _profile.AccelMagnitudeMaxG;
        AccelJumpDegrees = _hasPreviousRawAccelAngle && AccelFinite
            ? Math.Abs(accelAngleDegrees - _previousRawAccelAngle)
            : 0.0;
        AccelInnovationDegrees = AccelFinite
            ? Math.Abs(accelAngleDegrees - PredictedAngleDegrees)
            : double.PositiveInfinity;
        IsolatedAccelJump =
            _hasPreviousRawAccelAngle &&
            AccelFinite &&
            AccelJumpDegrees > _profile.AccelSingleFrameJumpDegrees &&
            AccelInnovationDegrees > _profile.AccelInnovationGateDegrees;

        AccelAccepted = AccelFinite && MagnitudeAccepted && !IsolatedAccelJump;
        if (AccelAccepted)
        {
            var alpha = _profile.FilterTauSeconds /
                        (_profile.FilterTauSeconds + usedDeltaTimeSeconds);
            _filteredAngle = (alpha * PredictedAngleDegrees) +
                             ((1.0 - alpha) * accelAngleDegrees);
        }
        else
        {
            _filteredAngle = PredictedAngleDegrees;
            _rejectedAccelSamples++;
        }

        NeutralReacquired = false;
        var neutralCandidate =
            AccelAccepted &&
            double.IsFinite(baseGyroRateDegreesPerSecond) &&
            Math.Abs(accelAngleDegrees) <= NeutralReacquireAngleDegrees &&
            Math.Abs(baseGyroRateDegreesPerSecond) <= NeutralReacquireGyroDps;
        if (neutralCandidate)
        {
            _neutralReacquireSeconds = Math.Min(
                NeutralReacquireHoldSeconds,
                _neutralReacquireSeconds + usedDeltaTimeSeconds);
            if (_neutralReacquireSeconds >= NeutralReacquireHoldSeconds)
            {
                // Once quiet-center evidence is established, keep reacquiring the
                // current trusted accelerometer attitude on every qualifying frame.
                // This removes both the one-shot latch tail and any small gyro
                // residual that would otherwise integrate back into the steering
                // angle, while preserving zero static deadzone because slow motion
                // inside the center window still follows accelAngleDegrees.
                _filteredAngle = accelAngleDegrees;
                NeutralReacquired = true;
            }
        }
        else
        {
            _neutralReacquireSeconds = 0.0;
        }

        if (AccelFinite)
        {
            _previousRawAccelAngle = accelAngleDegrees;
            _hasPreviousRawAccelAngle = true;
        }

        _filteredAngle = Math.Clamp(_filteredAngle, -90.0, 90.0);
    }
}


internal sealed class AttitudeFusion3D
{
    private const double RadiansToDegrees = 180.0 / Math.PI;
    private const double DegreesToRadians = Math.PI / 180.0;

    private readonly MotionProfile _profile;
    private Vector3 _referenceAccel;
    private Vector3 _verticalBasis;
    private double _referenceSteeringProjectionDegrees;
    internal Vector3 ControlCenter { get; private set; }
    private Quaternion _orientation = Quaternion.Identity;
    private Vector3 _previousRawAccel;
    private bool _hasPreviousRawAccel;
    private ulong _rejectedAccelSamples;

    internal AttitudeFusion3D(
        MotionProfile profile,
        ThreeDimensionalCenterCalibration calibration)
    {
        _profile = profile;
        var reference = new Vector3(
            checked((float)calibration.ReferenceAccelXG),
            checked((float)calibration.ReferenceAccelYG),
            checked((float)calibration.ReferenceAccelZG));
        if (!IsFinite(reference) || reference.LengthSquared() <= 1e-12f)
        {
            throw new ArgumentException("S4.1 三维融合参考重力方向无效。", nameof(calibration));
        }

        _referenceAccel = Vector3.Normalize(reference);
        SetControlCenter(_referenceAccel);
    }

    private void SetControlCenter(Vector3 gravity)
    {
        ControlCenter = Vector3.Normalize(gravity);
        _referenceSteeringProjectionDegrees = ExtractSteeringProjectionDegrees(ControlCenter);
        var transverse = new Vector3(0, ControlCenter.Z, -ControlCenter.Y);
        _verticalBasis = transverse.LengthSquared() > 0 ? Vector3.Normalize(transverse) : Vector3.Zero;
    }

    internal void InitializeGrip(Vector3 gravity, Vector3? restoredCenter)
    {
        _referenceAccel = Vector3.Normalize(gravity);
        SetControlCenter(restoredCenter ?? _referenceAccel);
    }

    internal void Recenter()
    {
        SetControlCenter(Vector3.Transform(_referenceAccel, Quaternion.Conjugate(_orientation)));
        PredictedAngleDegrees = 0;
        FilteredAngleDegrees = 0;
        VerticalAngleDegrees = 0;
    }

    internal double PredictedAngleDegrees { get; private set; }
    internal bool AccelFinite { get; private set; }
    internal bool MagnitudeAccepted { get; private set; }
    internal double AccelJumpDegrees { get; private set; }
    internal double AccelInnovationDegrees { get; private set; }
    internal bool IsolatedAccelJump { get; private set; }
    internal bool AccelAccepted { get; private set; }
    internal double FilteredAngleDegrees { get; private set; }
    internal double VerticalAngleDegrees { get; private set; }
    internal ulong RejectedAccelSamples => _rejectedAccelSamples;

    internal void Reset()
    {
        _orientation = Quaternion.Identity;
        _previousRawAccel = Vector3.Zero;
        _hasPreviousRawAccel = false;
        _rejectedAccelSamples = 0;
        PredictedAngleDegrees = 0.0;
        AccelFinite = false;
        MagnitudeAccepted = false;
        AccelJumpDegrees = 0.0;
        AccelInnovationDegrees = 0.0;
        IsolatedAccelJump = false;
        AccelAccepted = false;
        FilteredAngleDegrees = 0.0;
        VerticalAngleDegrees = 0.0;
    }

    internal void Update(
        double accelXG,
        double accelYG,
        double accelZG,
        double accelMagnitudeG,
        double gyroXDegreesPerSecond,
        double gyroYDegreesPerSecond,
        double gyroZDegreesPerSecond,
        double usedDeltaTimeSeconds)
    {
        var accel = new Vector3(
            (float)accelXG,
            (float)accelYG,
            (float)accelZG);
        var gyroDegreesPerSecond = new Vector3(
            (float)SanitizeGyroRate(gyroXDegreesPerSecond),
            (float)SanitizeGyroRate(gyroYDegreesPerSecond),
            (float)SanitizeGyroRate(gyroZDegreesPerSecond));
        var gyroRadiansPerSecond = gyroDegreesPerSecond * (float)DegreesToRadians;

        Quaternion predictedOrientation = Integrate(
            _orientation,
            gyroRadiansPerSecond,
            usedDeltaTimeSeconds);
        Vector3 predictedGravityBody = Vector3.Normalize(
            Vector3.Transform(_referenceAccel, Quaternion.Conjugate(predictedOrientation)));
        PredictedAngleDegrees = Math.Clamp(
            ExtractSteeringProjectionDegrees(predictedGravityBody) -
            _referenceSteeringProjectionDegrees,
            -90.0,
            90.0);

        AccelFinite = IsFinite(accel);
        MagnitudeAccepted =
            double.IsFinite(accelMagnitudeG) &&
            accelMagnitudeG >= _profile.AccelMagnitudeMinG &&
            accelMagnitudeG <= _profile.AccelMagnitudeMaxG;

        Vector3 measuredDirection = Vector3.Zero;
        if (AccelFinite && accel.LengthSquared() > 1e-12f)
        {
            measuredDirection = Vector3.Normalize(accel);
        }
        else
        {
            AccelFinite = false;
        }

        AccelJumpDegrees = _hasPreviousRawAccel && AccelFinite
            ? AngleBetweenDegrees(measuredDirection, _previousRawAccel)
            : 0.0;
        AccelInnovationDegrees = AccelFinite
            ? AngleBetweenDegrees(measuredDirection, predictedGravityBody)
            : double.PositiveInfinity;
        IsolatedAccelJump =
            _hasPreviousRawAccel &&
            AccelFinite &&
            AccelJumpDegrees > _profile.AccelSingleFrameJumpDegrees &&
            AccelInnovationDegrees > _profile.AccelInnovationGateDegrees;

        AccelAccepted = AccelFinite && MagnitudeAccepted && !IsolatedAccelJump;
        if (AccelAccepted)
        {
            // Equivalent first-order correction strength to the legacy complementary
            // filter: FilterTauSeconds remains the single user-facing attitude time constant.
            double correctionGain = 1.0 / _profile.FilterTauSeconds;
            Vector3 correctionAxis = Vector3.Cross(measuredDirection, predictedGravityBody);
            Vector3 correctionRate = correctionAxis * (float)correctionGain;
            _orientation = Integrate(
                predictedOrientation,
                correctionRate,
                usedDeltaTimeSeconds);
        }
        else
        {
            _orientation = predictedOrientation;
            _rejectedAccelSamples++;
        }

        Vector3 filteredGravityBody = Vector3.Normalize(
            Vector3.Transform(_referenceAccel, Quaternion.Conjugate(_orientation)));
        FilteredAngleDegrees = Math.Clamp(
            ExtractSteeringProjectionDegrees(filteredGravityBody) -
            _referenceSteeringProjectionDegrees,
            -90.0,
            90.0);

        VerticalAngleDegrees = Math.Asin(Math.Clamp(Vector3.Dot(filteredGravityBody, _verticalBasis), -1.0f, 1.0f)) * RadiansToDegrees;

        if (AccelFinite)
        {
            _previousRawAccel = measuredDirection;
            _hasPreviousRawAccel = true;
        }
    }

    private double SanitizeGyroRate(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0.0;
        }

        return Math.Clamp(
            value,
            -_profile.MaximumGyroRateDps,
            _profile.MaximumGyroRateDps);
    }

    private static Quaternion Integrate(
        Quaternion orientation,
        Vector3 angularRateRadiansPerSecond,
        double deltaTimeSeconds)
    {
        if (!double.IsFinite(deltaTimeSeconds) || deltaTimeSeconds <= 0.0)
        {
            return orientation;
        }

        var omega = new Quaternion(
            angularRateRadiansPerSecond.X,
            angularRateRadiansPerSecond.Y,
            angularRateRadiansPerSecond.Z,
            0.0f);
        Quaternion derivative = Quaternion.Multiply(orientation, omega);
        float halfDelta = checked((float)(0.5 * deltaTimeSeconds));
        var updated = new Quaternion(
            orientation.X + (derivative.X * halfDelta),
            orientation.Y + (derivative.Y * halfDelta),
            orientation.Z + (derivative.Z * halfDelta),
            orientation.W + (derivative.W * halfDelta));
        return NormalizeOrIdentity(updated);
    }

    private static double ExtractSteeringProjectionDegrees(Vector3 gravityBody)
    {
        if (!IsFinite(gravityBody) || gravityBody.LengthSquared() <= 1e-12f)
        {
            return 0.0;
        }

        Vector3 normalized = Vector3.Normalize(gravityBody);
        double transverseMagnitude = Math.Sqrt(
            (normalized.Y * normalized.Y) +
            (normalized.Z * normalized.Z));
        return Math.Atan2(normalized.X, transverseMagnitude) * RadiansToDegrees;
    }

    private static double AngleBetweenDegrees(Vector3 left, Vector3 right)
    {
        double dot = Math.Clamp(Vector3.Dot(left, right), -1.0f, 1.0f);
        return Math.Acos(dot) * RadiansToDegrees;
    }

    private static Quaternion NormalizeOrIdentity(Quaternion value)
    {
        float lengthSquared = value.LengthSquared();
        if (!float.IsFinite(lengthSquared) || lengthSquared <= 1e-12f)
        {
            return Quaternion.Identity;
        }
        return Quaternion.Normalize(value);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        float.IsFinite(value.Z);
}

public readonly record struct SteeringSample(
    double AccelAngleDegrees,
    double AccelMagnitudeG,
    double GyroRateDegreesPerSecond,
    double TrajectoryPredictedRateDps,
    double TrajectoryEffectiveRateDps,
    double TrajectoryResidualDps,
    string TrajectoryState,
    bool TrajectoryHeldForConfirmation,
    bool TrajectoryConfirmedFromSecondFrame,
    bool TrajectoryRejectedPreviousCandidate,
    bool GyroHardRejected,
    bool TrajectoryPendingCandidate,
    bool ExperimentalMotorCancellationActive,
    bool ExperimentalFastVibrationDetectorActive,
    bool MotorCancellationLearning,
    double MotorCancellationConfidence,
    double MotorCancellationPrimaryFrequencyHz,
    double MotorCancellationSecondaryFrequencyHz,
    double MotorCancellationEstimatedDps,
    double MotorCancellationCleanRateDps,
    double MotorCancellationMotionReferenceDps,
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
    double PredictedAngleDegrees,
    double AccelJumpDegrees,
    double AccelInnovationDegrees,
    double FilteredAngleDegrees,
    double SmoothedGyroRateDegreesPerSecond,
    bool VelocityLeadGateActive,
    double VelocityLeadAngleDegrees,
    double ControlAngleDegrees,
    double SteeringLinearNormalized,
    double SteeringCurveBoost,
    double SteeringNormalized,
    string SteeringCurveName,
    int TargetLx,
    int TargetLxDelta,
    bool AccelAccepted,
    bool GyroAccepted,
    ulong RejectedAccelSamples,
    ulong RejectedGyroSamples,
    ulong TrajectoryHeldSamples,
    ulong TrajectoryConfirmedSamples,
    ulong TrajectoryRejectedSamples,
    ulong GyroHardRejectedSamples,
    ulong ClampedDeltaSamples,
    string? DiagnosticReason)
{
    public double VerticalAngleDegrees { get; init; }
    public int TargetY { get; init; }
    public bool HasDiagnosticEvent => DiagnosticReason is not null;
}
