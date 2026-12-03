// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Core.P0U;

internal readonly record struct MotorCancellationResult(
    bool Active,
    bool Learning,
    double Confidence,
    double PrimaryFrequencyHz,
    double SecondaryFrequencyHz,
    double EstimatedInterferenceDps,
    double CleanRateDps,
    double MotionReferenceDps);

/// <summary>
/// Experimental low-latency periodic motor-interference estimator for wireless D10 tests.
/// The signal path is causal and current-sample based: it never waits for a future sample.
/// A real-dt oscillator bank learns only the 18-45 Hz high-frequency content while low-frequency
/// hand motion pauses coefficient adaptation. The learned periodic estimate is subtracted from the
/// current gyro sample before the original P0.7a VibrationGuard.
/// </summary>
internal sealed class AdaptiveMotorInterferenceCanceller
{
    private const double MinimumFrequencyHz = 18.0;
    private const double MaximumFrequencyHz = 45.0;
    private const double FrequencyStepHz = 0.5;
    private const int ToneCount = 2;
    private const double MinimumToneSpacingHz = 2.5;

    private const double HighPassReferenceTauSeconds = 0.020;
    private const double MotionReferenceTauSeconds = 0.120;
    private const double CorrelationTauSeconds = 0.250;
    private const double MotionLearningPauseDps = 5.0;
    private const double ConfidenceStartAmplitudeDps = 2.5;
    private const double ConfidenceFullAmplitudeDps = 8.0;
    private const double MaximumRemovalDps = 120.0;

    private readonly double[] _frequencies;
    private readonly double[] _phases;
    private readonly double[] _correlationCos;
    private readonly double[] _correlationSin;
    private readonly double[] _energy;
    private readonly int[] _selected = new int[ToneCount];

    private double _highPassLowReference;
    private double _motionReference;

    internal AdaptiveMotorInterferenceCanceller()
    {
        int count = checked((int)Math.Round(
            (MaximumFrequencyHz - MinimumFrequencyHz) / FrequencyStepHz)) + 1;
        _frequencies = new double[count];
        _phases = new double[count];
        _correlationCos = new double[count];
        _correlationSin = new double[count];
        _energy = new double[count];
        for (int i = 0; i < count; i++)
        {
            _frequencies[i] = MinimumFrequencyHz + (i * FrequencyStepHz);
        }
    }

    internal void Reset()
    {
        Array.Clear(_phases);
        Array.Clear(_correlationCos);
        Array.Clear(_correlationSin);
        Array.Clear(_energy);
        Array.Fill(_selected, -1);
        _highPassLowReference = 0.0;
        _motionReference = 0.0;
    }

    internal MotorCancellationResult Update(double inputRateDps, double deltaTimeSeconds, bool active)
    {
        double dt = double.IsFinite(deltaTimeSeconds)
            ? Math.Clamp(deltaTimeSeconds, 0.001, 0.030)
            : 0.005;

        // P0.8: the low-frequency hand-motion reference is transport-agnostic and must keep
        // tracking even when periodic cancellation itself is disabled. This lets wired mode
        // reuse only the motion-aware fast VibrationGuard gate without inheriting the wireless
        // 18-45 Hz cancellation path. When active=false the output remains bit-for-bit the raw
        // input rate; only this diagnostic/control reference state advances.
        double motionAlpha = dt / (MotionReferenceTauSeconds + dt);
        _motionReference += motionAlpha * (inputRateDps - _motionReference);

        if (!active)
        {
            return new MotorCancellationResult(
                Active: false,
                Learning: false,
                Confidence: 0.0,
                PrimaryFrequencyHz: 0.0,
                SecondaryFrequencyHz: 0.0,
                EstimatedInterferenceDps: 0.0,
                CleanRateDps: inputRateDps,
                MotionReferenceDps: _motionReference);
        }

        double highPassAlpha = dt / (HighPassReferenceTauSeconds + dt);
        _highPassLowReference += highPassAlpha * (inputRateDps - _highPassLowReference);
        double highPassReference = inputRateDps - _highPassLowReference;
        bool learning = Math.Abs(_motionReference) < MotionLearningPauseDps;

        double correlationAlpha = dt / (CorrelationTauSeconds + dt);
        for (int i = 0; i < _frequencies.Length; i++)
        {
            double phase = _phases[i] + (2.0 * Math.PI * _frequencies[i] * dt);
            if (phase >= 2.0 * Math.PI)
            {
                phase %= 2.0 * Math.PI;
            }
            _phases[i] = phase;

            double cosine = Math.Cos(phase);
            double sine = Math.Sin(phase);
            if (learning)
            {
                _correlationCos[i] += correlationAlpha *
                    ((highPassReference * cosine) - _correlationCos[i]);
                _correlationSin[i] += correlationAlpha *
                    ((highPassReference * sine) - _correlationSin[i]);
            }

            _energy[i] =
                (_correlationCos[i] * _correlationCos[i]) +
                (_correlationSin[i] * _correlationSin[i]);
        }

        SelectStrongestSeparatedTones();

        double estimate = 0.0;
        double amplitudeSquared = 0.0;
        for (int selection = 0; selection < _selected.Length; selection++)
        {
            int index = _selected[selection];
            if (index < 0)
            {
                continue;
            }

            double cosine = Math.Cos(_phases[index]);
            double sine = Math.Sin(_phases[index]);
            estimate += 2.0 *
                ((_correlationCos[index] * cosine) +
                 (_correlationSin[index] * sine));
            amplitudeSquared += 4.0 * _energy[index];
        }

        double combinedAmplitude = Math.Sqrt(Math.Max(0.0, amplitudeSquared));
        double confidence = SmoothStep(Normalize(
            combinedAmplitude,
            ConfidenceStartAmplitudeDps,
            ConfidenceFullAmplitudeDps));

        double maximumRemoval = Math.Clamp(
            (Math.Abs(highPassReference) * 0.95) + 8.0,
            5.0,
            MaximumRemovalDps);
        double removal = Math.Clamp(
            estimate * confidence,
            -maximumRemoval,
            maximumRemoval);
        double cleanRate = inputRateDps - removal;

        return new MotorCancellationResult(
            Active: true,
            Learning: learning,
            Confidence: confidence,
            PrimaryFrequencyHz: GetSelectedFrequency(0),
            SecondaryFrequencyHz: GetSelectedFrequency(1),
            EstimatedInterferenceDps: removal,
            CleanRateDps: cleanRate,
            MotionReferenceDps: _motionReference);
    }

    private void SelectStrongestSeparatedTones()
    {
        Array.Fill(_selected, -1);
        for (int slot = 0; slot < ToneCount; slot++)
        {
            int best = -1;
            double bestEnergy = double.NegativeInfinity;
            for (int candidate = 0; candidate < _energy.Length; candidate++)
            {
                bool separated = true;
                for (int previous = 0; previous < slot; previous++)
                {
                    int selected = _selected[previous];
                    if (selected >= 0 &&
                        Math.Abs(_frequencies[candidate] - _frequencies[selected]) < MinimumToneSpacingHz)
                    {
                        separated = false;
                        break;
                    }
                }

                if (!separated || _energy[candidate] <= bestEnergy)
                {
                    continue;
                }

                best = candidate;
                bestEnergy = _energy[candidate];
            }

            _selected[slot] = best;
        }
    }

    private double GetSelectedFrequency(int slot)
    {
        if ((uint)slot >= (uint)_selected.Length)
        {
            return 0.0;
        }

        int index = _selected[slot];
        return index >= 0 ? _frequencies[index] : 0.0;
    }

    private static double Normalize(double value, double start, double end)
    {
        if (value <= start) return 0.0;
        if (value >= end) return 1.0;
        return (value - start) / (end - start);
    }

    private static double SmoothStep(double value)
    {
        value = Math.Clamp(value, 0.0, 1.0);
        return value * value * (3.0 - (2.0 * value));
    }
}
