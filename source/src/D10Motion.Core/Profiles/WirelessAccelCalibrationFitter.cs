// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using D10Motion.Protocol.Ipc;

namespace D10Motion.Core.Profiles;

/// <summary>
/// Authoritative common-radius sphere fit for the one-time 2.4G accelerometer hardware calibration.
/// The external calibration tool may calculate a preview for the operator, but the service recomputes
/// the fit from accepted-pose means before any persistent calibration is written.
/// </summary>
internal static class WirelessAccelCalibrationFitter
{
    internal const int MinimumPoseCount = 9; // 8 distinct directions + final return to the first pose.
    internal const int MinimumSamplesPerPose = 150;
    internal const int MinimumDistinctDirectionCount = 8;
    internal const double MinimumDistinctDirectionSeparationDegrees = 10.0;

    internal static WirelessAccelCalibration FitAndValidate(
        IReadOnlyList<WirelessAccelCalibrationPoseMean> poses,
        string sourceCaptureSha256,
        DateTimeOffset calibratedAt)
    {
        ArgumentNullException.ThrowIfNull(poses);
        if (poses.Count < MinimumPoseCount || poses.Count > 64)
        {
            throw new InvalidDataException(
                $"无线三轴硬件校准姿势数量无效：{poses.Count}；至少需要8个不同方向加1个回到基准姿势。 ");
        }

        double[][] points = new double[poses.Count][];
        for (int index = 0; index < poses.Count; index++)
        {
            WirelessAccelCalibrationPoseMean pose = poses[index]
                ?? throw new InvalidDataException($"无线三轴硬件校准姿势 {index + 1} 为空。 ");
            if (pose.PoseIndex != index + 1)
            {
                throw new InvalidDataException(
                    $"无线三轴硬件校准姿势序号必须连续且从1开始：位置={index + 1}，PoseIndex={pose.PoseIndex}。 ");
            }
            if (pose.SampleCount < MinimumSamplesPerPose || pose.SampleCount > 100_000)
            {
                throw new InvalidDataException(
                    $"无线三轴硬件校准姿势 {pose.PoseIndex} 的稳定窗口样本数无效：{pose.SampleCount}。 ");
            }
            if (!IsRawMeanValid(pose.MeanAx) || !IsRawMeanValid(pose.MeanAy) || !IsRawMeanValid(pose.MeanAz))
            {
                throw new InvalidDataException($"无线三轴硬件校准姿势 {pose.PoseIndex} 的原始三轴均值无效。 ");
            }

            points[index] = new[] { pose.MeanAx, pose.MeanAy, pose.MeanAz };
        }

        double[] fit = FitCore(points, skip: -1);
        double cx = fit[0];
        double cy = fit[1];
        double cz = fit[2];
        double radius = fit[3];

        double sumSquaredError = 0.0;
        double maximumError = 0.0;
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        double maxZ = double.NegativeInfinity;
        var unitVectors = new (double X, double Y, double Z)[points.Length];

        for (int index = 0; index < points.Length; index++)
        {
            double dx = points[index][0] - cx;
            double dy = points[index][1] - cy;
            double dz = points[index][2] - cz;
            double norm = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
            if (!double.IsFinite(norm) || norm <= 0.0)
            {
                throw new InvalidDataException($"无线三轴硬件校准姿势 {index + 1} 无法形成有效重力方向。 ");
            }

            double error = Math.Abs((norm / radius) - 1.0);
            sumSquaredError += error * error;
            maximumError = Math.Max(maximumError, error);

            double ux = dx / norm;
            double uy = dy / norm;
            double uz = dz / norm;
            unitVectors[index] = (ux, uy, uz);
            minX = Math.Min(minX, ux);
            minY = Math.Min(minY, uy);
            minZ = Math.Min(minZ, uz);
            maxX = Math.Max(maxX, ux);
            maxY = Math.Max(maxY, uy);
            maxZ = Math.Max(maxZ, uz);
        }

        int distinctDirectionCount = CountDistinctDirections(
            unitVectors.AsSpan(0, Math.Max(0, unitVectors.Length - 1)),
            MinimumDistinctDirectionSeparationDegrees);
        if (distinctDirectionCount < MinimumDistinctDirectionCount)
        {
            throw new InvalidDataException(
                $"无线三轴硬件校准独立方向不足：{distinctDirectionCount}/{MinimumDistinctDirectionCount}；最后一个回归姿势不计入独立方向。 ");
        }

        double crossValidationMaximumError = 0.0;
        for (int skip = 0; skip < points.Length; skip++)
        {
            double[] leaveOneOut = FitCore(points, skip);
            double dx = points[skip][0] - leaveOneOut[0];
            double dy = points[skip][1] - leaveOneOut[1];
            double dz = points[skip][2] - leaveOneOut[2];
            double error = Math.Abs(
                Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz)) / leaveOneOut[3] - 1.0);
            crossValidationMaximumError = Math.Max(crossValidationMaximumError, error);
        }

        (double firstX, double firstY, double firstZ) = unitVectors[0];
        (double lastX, double lastY, double lastZ) = unitVectors[^1];
        double dot = (firstX * lastX) + (firstY * lastY) + (firstZ * lastZ);
        dot = Math.Clamp(dot, -1.0, 1.0);
        double repeatPoseAngleDifferenceDegrees = Math.Acos(dot) * 180.0 / Math.PI;
        double coverageMinimumAxisSpan = Math.Min(
            maxX - minX,
            Math.Min(maxY - minY, maxZ - minZ));

        var calibration = new WirelessAccelCalibration(
            cx,
            cy,
            cz,
            radius,
            Math.Sqrt(sumSquaredError / points.Length),
            maximumError,
            crossValidationMaximumError,
            coverageMinimumAxisSpan,
            points.Length,
            repeatPoseAngleDifferenceDegrees,
            sourceCaptureSha256,
            calibratedAt);
        WirelessAccelCalibrationRepository.ValidateCalibration(calibration);
        return calibration;
    }

    private static int CountDistinctDirections(
        ReadOnlySpan<(double X, double Y, double Z)> directions,
        double minimumSeparationDegrees)
    {
        double maximumDot = Math.Cos(minimumSeparationDegrees * Math.PI / 180.0);
        var accepted = new List<(double X, double Y, double Z)>();
        foreach ((double x, double y, double z) in directions)
        {
            bool distinct = true;
            foreach ((double ax, double ay, double az) in accepted)
            {
                double dot = (x * ax) + (y * ay) + (z * az);
                if (dot > maximumDot)
                {
                    distinct = false;
                    break;
                }
            }
            if (distinct)
            {
                accepted.Add((x, y, z));
            }
        }
        return accepted.Count;
    }

    private static bool IsRawMeanValid(double value) =>
        double.IsFinite(value) && value >= short.MinValue && value <= short.MaxValue;

    private static double[] FitCore(IReadOnlyList<double[]> points, int skip)
    {
        double[,] augmented = new double[4, 5];
        int count = 0;
        for (int index = 0; index < points.Count; index++)
        {
            if (index == skip)
            {
                continue;
            }

            double x = points[index][0];
            double y = points[index][1];
            double z = points[index][2];
            double[] a = { 2.0 * x, 2.0 * y, 2.0 * z, 1.0 };
            double b = (x * x) + (y * y) + (z * z);
            for (int row = 0; row < 4; row++)
            {
                for (int column = 0; column < 4; column++)
                {
                    augmented[row, column] += a[row] * a[column];
                }
                augmented[row, 4] += a[row] * b;
            }
            count++;
        }

        if (count < 4)
        {
            throw new InvalidDataException("无线三轴硬件校准有效姿势不足，无法拟合球面。 ");
        }

        for (int column = 0; column < 4; column++)
        {
            int pivot = column;
            double best = Math.Abs(augmented[column, column]);
            for (int row = column + 1; row < 4; row++)
            {
                double candidate = Math.Abs(augmented[row, column]);
                if (candidate > best)
                {
                    best = candidate;
                    pivot = row;
                }
            }

            if (!double.IsFinite(best) || best < 1e-9)
            {
                throw new InvalidDataException("无线三轴硬件校准姿势覆盖退化，无法形成稳定球面拟合。 ");
            }
            if (pivot != column)
            {
                for (int c = column; c < 5; c++)
                {
                    (augmented[column, c], augmented[pivot, c]) =
                        (augmented[pivot, c], augmented[column, c]);
                }
            }

            double divisor = augmented[column, column];
            for (int c = column; c < 5; c++)
            {
                augmented[column, c] /= divisor;
            }
            for (int row = 0; row < 4; row++)
            {
                if (row == column)
                {
                    continue;
                }
                double factor = augmented[row, column];
                for (int c = column; c < 5; c++)
                {
                    augmented[row, c] -= factor * augmented[column, c];
                }
            }
        }

        double cx = augmented[0, 4];
        double cy = augmented[1, 4];
        double cz = augmented[2, 4];
        double k = augmented[3, 4];
        double radiusSquared = k + (cx * cx) + (cy * cy) + (cz * cz);
        if (!double.IsFinite(radiusSquared) || radiusSquared <= 0.0)
        {
            throw new InvalidDataException("无线三轴硬件校准拟合半径无效。 ");
        }

        return new[] { cx, cy, cz, Math.Sqrt(radiusSquared) };
    }
}
