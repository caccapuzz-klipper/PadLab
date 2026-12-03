// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

// Shared P0.8 VibrationGuard. Each consumer owns its own state.
internal sealed class MotionVibrationGuard
{
    private readonly MotionProfile _profile;
    private double _vibrationReferenceRate, _vibrationDetectionReferenceRate, _vibrationRmsSquared, _motionAwareFastDetectorEnvelope;
    private bool _motionAwareFastDetectorEngaged;
    internal MotionVibrationGuard(MotionProfile profile) => _profile = profile;
    internal void Reset(double seed = 0.0)
    {
        _vibrationReferenceRate = _vibrationDetectionReferenceRate = seed;
        _vibrationRmsSquared = 0.0;
        ResetFastDetector();
    }
    internal void ResetFastDetector()
    {
        _vibrationDetectionReferenceRate = _vibrationReferenceRate;
        _motionAwareFastDetectorEnvelope = 0.0;
        _motionAwareFastDetectorEngaged = false;
    }
    internal VibrationGuardResult Update(double vibrationInputRate, double usedDeltaTimeSeconds,
        double motionReferenceDps, bool fastDetectorEnabled)
    {
        var referenceAlpha = usedDeltaTimeSeconds /
                             (_profile.VibrationReferenceTauSeconds + usedDeltaTimeSeconds);
        _vibrationReferenceRate += referenceAlpha * (vibrationInputRate - _vibrationReferenceRate);
        var vibrationResidual = vibrationInputRate - _vibrationReferenceRate;

        // P0.8/P1b motion-aware fast detector. The 120 ms low-frequency hand-motion
        // reference comes from AdaptiveMotorInterferenceCanceller even when periodic
        // subtraction is disabled (wired mode). Static motor vibration therefore keeps
        // the original P0.7a 25 ms detector strength, while coherent hand motion may
        // temporarily engage the 8 ms detector.
        bool fastDetectorActuallyActive = false;
        if (fastDetectorEnabled)
        {
            const double activityTauSeconds = 0.080;
            const double activityEnterDps = 6.0;
            const double activityExitDps = 3.0;
            var activityAlpha = usedDeltaTimeSeconds /
                                (activityTauSeconds + usedDeltaTimeSeconds);
            _motionAwareFastDetectorEnvelope += activityAlpha *
                (Math.Abs(motionReferenceDps) - _motionAwareFastDetectorEnvelope);

            if (_motionAwareFastDetectorEngaged)
            {
                if (_motionAwareFastDetectorEnvelope <= activityExitDps)
                {
                    _motionAwareFastDetectorEngaged = false;
                }
            }
            else if (_motionAwareFastDetectorEnvelope >= activityEnterDps)
            {
                _motionAwareFastDetectorEngaged = true;
            }

            fastDetectorActuallyActive = _motionAwareFastDetectorEngaged;
        }
        else
        {
            _motionAwareFastDetectorEnvelope = 0.0;
            _motionAwareFastDetectorEngaged = false;
        }

        double vibrationDetectorResidual = vibrationResidual;
        if (fastDetectorActuallyActive)
        {
            const double detectorTauSeconds = 0.008;
            var detectorAlpha = usedDeltaTimeSeconds /
                                (detectorTauSeconds + usedDeltaTimeSeconds);
            _vibrationDetectionReferenceRate += detectorAlpha *
                (vibrationInputRate - _vibrationDetectionReferenceRate);
            vibrationDetectorResidual = vibrationInputRate - _vibrationDetectionReferenceRate;
        }
        else
        {
            _vibrationDetectionReferenceRate = _vibrationReferenceRate;
        }

        var rmsAlpha = usedDeltaTimeSeconds /
                       (_profile.VibrationRmsTauSeconds + usedDeltaTimeSeconds);
        _vibrationRmsSquared += rmsAlpha *
            ((vibrationDetectorResidual * vibrationDetectorResidual) - _vibrationRmsSquared);
        var vibrationRms = Math.Sqrt(Math.Max(0.0, _vibrationRmsSquared));
        var vibrationStrength = _profile.VibrationGuardEnabled
            ? SmoothStep(Normalize(
                vibrationRms,
                _profile.VibrationStartRmsDps,
                _profile.VibrationFullRmsDps))
            : 0.0;
        var baseVibrationGain = Lerp(1.0, _profile.VibrationBaseMinimumGain, vibrationStrength);
        var leadVibrationGain = Lerp(1.0, _profile.VibrationLeadMinimumGain, vibrationStrength);
        var baseGyroRate = _vibrationReferenceRate + (vibrationResidual * baseVibrationGain);
        var leadGyroRate = _vibrationReferenceRate + (vibrationResidual * leadVibrationGain);

        return new VibrationGuardResult(fastDetectorActuallyActive, vibrationDetectorResidual,
            _vibrationReferenceRate, vibrationResidual, vibrationRms, vibrationStrength,
            baseVibrationGain, leadVibrationGain, baseGyroRate, leadGyroRate);
    }

    private static double Normalize(double value, double start, double end)
    {
        if (value <= start)
        {
            return 0.0;
        }

        if (value >= end)
        {
            return 1.0;
        }

        return (value - start) / (end - start);
    }

    private static double SmoothStep(double value)
    {
        value = Math.Clamp(value, 0.0, 1.0);
        return value * value * (3.0 - (2.0 * value));
    }

    private static double Lerp(double from, double to, double amount) =>
        from + ((to - from) * amount);
}

internal readonly record struct VibrationGuardResult(bool FastDetectorActive,
    double DetectorResidual, double ReferenceRate, double Residual, double Rms, double Strength,
    double BaseGain, double LeadGain, double BaseRate, double LeadRate);
