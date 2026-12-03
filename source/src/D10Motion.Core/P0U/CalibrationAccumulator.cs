// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Core.P0U;

public sealed class CalibrationAccumulator
{
    private double _angleSum;
    private double _gyroSum;

    public int SampleCount { get; private set; }

    public void Add(double accelAngleDegrees, short rawGz)
    {
        _angleSum += accelAngleDegrees;
        _gyroSum += rawGz;
        SampleCount++;
    }

    public CalibrationResult Complete(int minimumSamples = 20)
    {
        if (SampleCount < minimumSamples)
        {
            throw new InvalidOperationException($"有效标定样本不足：{SampleCount}，最低要求 {minimumSamples}。");
        }

        return new CalibrationResult(
            CenterAngleDegrees: _angleSum / SampleCount,
            GyroBiasGz: _gyroSum / SampleCount,
            SampleCount: SampleCount);
    }
}

public readonly record struct CalibrationResult(
    double CenterAngleDegrees,
    double GyroBiasGz,
    int SampleCount);

// S4.2 keeps the legacy CalibrationResult shape unchanged. Wireless full-center authority
// also includes the three-axis gyro bias and reference gravity direction. The current runtime
// session must hold that complete 3D center, established either by a fresh stationary calibration
// or by validated device/hardware-ruler-scoped durable v3 rehydration after restart/reconnect.
public readonly record struct ThreeDimensionalCenterCalibration(
    double GyroBiasGx,
    double GyroBiasGy,
    double GyroBiasGz,
    double ReferenceAccelXG,
    double ReferenceAccelYG,
    double ReferenceAccelZG,
    int SampleCount);

internal sealed class ThreeDimensionalCalibrationAccumulator
{
    private double _gyroXSum;
    private double _gyroYSum;
    private double _gyroZSum;
    private double _accelXSum;
    private double _accelYSum;
    private double _accelZSum;

    internal int SampleCount { get; private set; }

    internal void Add(AccelObservation accel, MotionAxes axes)
    {
        double magnitude = accel.MagnitudeG;
        if (!double.IsFinite(magnitude) || magnitude <= 1e-9)
        {
            return;
        }

        _accelXSum += accel.AxG / magnitude;
        _accelYSum += accel.AyG / magnitude;
        _accelZSum += accel.AzG / magnitude;
        _gyroXSum += axes.Gx;
        _gyroYSum += axes.Gy;
        _gyroZSum += axes.Gz;
        SampleCount++;
    }

    internal ThreeDimensionalCenterCalibration CompleteThreeDimensional(int minimumSamples = 20)
    {
        if (SampleCount < minimumSamples)
        {
            throw new InvalidOperationException(
                $"S4.1 三维中心标定样本不足：{SampleCount}，最低要求 {minimumSamples}。");
        }

        double x = _accelXSum / SampleCount;
        double y = _accelYSum / SampleCount;
        double z = _accelZSum / SampleCount;
        double norm = Math.Sqrt((x * x) + (y * y) + (z * z));
        if (!double.IsFinite(norm) || norm <= 1e-9)
        {
            throw new InvalidOperationException("S4.1 三维中心标定无法得到有效的参考重力方向。");
        }

        return new ThreeDimensionalCenterCalibration(
            GyroBiasGx: _gyroXSum / SampleCount,
            GyroBiasGy: _gyroYSum / SampleCount,
            GyroBiasGz: _gyroZSum / SampleCount,
            ReferenceAccelXG: x / norm,
            ReferenceAccelYG: y / norm,
            ReferenceAccelZG: z / norm,
            SampleCount: SampleCount);
    }
}
