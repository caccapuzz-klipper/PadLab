// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using D10Motion.Protocol.Ipc;

namespace D10Motion.Core.Profiles;

/// <summary>
/// Authoritative axis-aligned ellipsoid fit for the wired D10 accelerometer hardware calibration.
/// The guided UI collects the same 15-pose evidence as 2.4G. Wired hardware is fitted with
/// independent X/Y/Z scales because the observed wired sensor path is not a common-radius sphere.
/// </summary>
internal static class WiredAccelCalibrationFitter
{
    internal const int MinimumPoseCount = 9; // 8 distinct directions + final return to first pose.
    internal const int MinimumSamplesPerPose = 150;
    internal const int MinimumDistinctDirectionCount = 8;
    internal const double MinimumDistinctDirectionSeparationDegrees = 10.0;

    internal static WiredAccelCalibration FitAndValidate(
        IReadOnlyList<WiredAccelCalibrationPoseMean> poses,
        string sourceCaptureSha256,
        DateTimeOffset calibratedAt)
    {
        ArgumentNullException.ThrowIfNull(poses);
        if (poses.Count < MinimumPoseCount || poses.Count > 64)
        {
            throw new InvalidDataException(
                $"有线三轴硬件校准姿势数量无效：{poses.Count}；至少需要8个不同方向加1个回到基准姿势。 ");
        }

        for (int index = 0; index < poses.Count; index++)
        {
            WiredAccelCalibrationPoseMean pose = poses[index]
                ?? throw new InvalidDataException($"有线三轴硬件校准姿势 {index + 1} 为空。 ");
            if (pose.PoseIndex != index + 1)
            {
                throw new InvalidDataException(
                    $"有线三轴硬件校准姿势序号必须连续且从1开始：位置={index + 1}，PoseIndex={pose.PoseIndex}。 ");
            }
            if (pose.SampleCount < MinimumSamplesPerPose || pose.SampleCount > 100_000)
            {
                throw new InvalidDataException(
                    $"有线三轴硬件校准姿势 {pose.PoseIndex} 的稳定窗口样本数无效：{pose.SampleCount}。 ");
            }
            if (!IsRawMeanValid(pose.MeanAx) || !IsRawMeanValid(pose.MeanAy) || !IsRawMeanValid(pose.MeanAz))
            {
                throw new InvalidDataException($"有线三轴硬件校准姿势 {pose.PoseIndex} 的原始三轴均值无效。 ");
            }
        }

        FitCoreResult fit = FitCore(poses, skip: -1);
        var directions = new Direction[poses.Count];
        double sumSquaredError = 0.0;
        double maximumError = 0.0;
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        double maxZ = double.NegativeInfinity;

        for (int index = 0; index < poses.Count; index++)
        {
            (double radius, Direction direction) = Evaluate(poses[index], fit);
            double error = Math.Abs(radius - 1.0);
            sumSquaredError += error * error;
            maximumError = Math.Max(maximumError, error);
            directions[index] = direction;
            minX = Math.Min(minX, direction.X);
            minY = Math.Min(minY, direction.Y);
            minZ = Math.Min(minZ, direction.Z);
            maxX = Math.Max(maxX, direction.X);
            maxY = Math.Max(maxY, direction.Y);
            maxZ = Math.Max(maxZ, direction.Z);
        }

        int distinctDirectionCount = CountDistinctDirections(
            directions.AsSpan(0, Math.Max(0, directions.Length - 1)),
            MinimumDistinctDirectionSeparationDegrees);
        if (distinctDirectionCount < MinimumDistinctDirectionCount)
        {
            throw new InvalidDataException(
                $"有线三轴硬件校准独立方向不足：{distinctDirectionCount}/{MinimumDistinctDirectionCount}；最后一个回归姿势不计入独立方向。 ");
        }

        double crossValidationMaximumError = 0.0;
        for (int skip = 0; skip < poses.Count; skip++)
        {
            FitCoreResult leaveOneOut = FitCore(poses, skip);
            double error = Math.Abs(Evaluate(poses[skip], leaveOneOut).Radius - 1.0);
            crossValidationMaximumError = Math.Max(crossValidationMaximumError, error);
        }

        Direction first = directions[0];
        Direction last = directions[^1];
        double dot = Math.Clamp((first.X * last.X) + (first.Y * last.Y) + (first.Z * last.Z), -1.0, 1.0);
        double repeatPoseAngleDifferenceDegrees = Math.Acos(dot) * 180.0 / Math.PI;
        double coverageMinimumAxisSpan = Math.Min(maxX - minX, Math.Min(maxY - minY, maxZ - minZ));

        var calibration = new WiredAccelCalibration(
            fit.OffsetX,
            fit.OffsetY,
            fit.OffsetZ,
            fit.ScaleX,
            fit.ScaleY,
            fit.ScaleZ,
            Math.Sqrt(sumSquaredError / poses.Count),
            maximumError,
            crossValidationMaximumError,
            coverageMinimumAxisSpan,
            poses.Count,
            repeatPoseAngleDifferenceDegrees,
            sourceCaptureSha256,
            calibratedAt)
        {
            DesignConditionEstimate = fit.DesignConditionEstimate
        };
        WiredAccelCalibrationRepository.ValidateCalibration(calibration);
        return calibration;
    }

    private static (double Radius, Direction Direction) Evaluate(
        WiredAccelCalibrationPoseMean pose,
        FitCoreResult fit)
    {
        double ux = (pose.MeanAx - fit.OffsetX) / fit.ScaleX;
        double uy = (pose.MeanAy - fit.OffsetY) / fit.ScaleY;
        double uz = (pose.MeanAz - fit.OffsetZ) / fit.ScaleZ;
        double radius = Math.Sqrt((ux * ux) + (uy * uy) + (uz * uz));
        if (!double.IsFinite(radius) || radius <= 0.0)
            throw new InvalidDataException("有线三轴硬件校准拟合产生无效归一化半径。 ");
        return (radius, new Direction(ux / radius, uy / radius, uz / radius));
    }

    private static FitCoreResult FitCore(IReadOnlyList<WiredAccelCalibrationPoseMean> poses, int skip)
    {
        var included = poses.Where((_, index) => index != skip).ToArray();
        if (included.Length < 7)
            throw new InvalidDataException("有线三轴硬件校准有效姿势不足，无法拟合轴对齐椭球。 ");

        double meanX = included.Average(p => p.MeanAx);
        double meanY = included.Average(p => p.MeanAy);
        double meanZ = included.Average(p => p.MeanAz);
        double spanX = included.Max(p => p.MeanAx) - included.Min(p => p.MeanAx);
        double spanY = included.Max(p => p.MeanAy) - included.Min(p => p.MeanAy);
        double spanZ = included.Max(p => p.MeanAz) - included.Min(p => p.MeanAz);
        double normalizationScale = Math.Max(1.0, (spanX + spanY + spanZ) / 6.0);

        double[,] normal = new double[6, 6];
        double[] rhs = new double[6];
        foreach (WiredAccelCalibrationPoseMean pose in included)
        {
            double x = (pose.MeanAx - meanX) / normalizationScale;
            double y = (pose.MeanAy - meanY) / normalizationScale;
            double z = (pose.MeanAz - meanZ) / normalizationScale;
            double[] row = { x * x, y * y, z * z, x, y, z };
            for (int r = 0; r < 6; r++)
            {
                rhs[r] += row[r];
                for (int c = 0; c < 6; c++) normal[r, c] += row[r] * row[c];
            }
        }

        double designConditionEstimate = Math.Sqrt(Math.Max(0.0, MatrixConditionInfinity(normal)));
        double[] q = Solve(normal, rhs);
        double a = q[0];
        double b = q[1];
        double cCoefficient = q[2];
        double d = q[3];
        double e = q[4];
        double f = q[5];
        if (!(a > 0.0) || !(b > 0.0) || !(cCoefficient > 0.0) || !double.IsFinite(a + b + cCoefficient))
        {
            throw new InvalidDataException(
                $"有线三轴硬件校准轴对齐椭球拟合退化：quadratic=({a:G8},{b:G8},{cCoefficient:G8})。 ");
        }

        double centerX = -d / (2.0 * a);
        double centerY = -e / (2.0 * b);
        double centerZ = -f / (2.0 * cCoefficient);
        double k = 1.0 + (a * centerX * centerX) + (b * centerY * centerY) + (cCoefficient * centerZ * centerZ);
        if (!(k > 0.0) || !double.IsFinite(k))
            throw new InvalidDataException("有线三轴硬件校准轴对齐椭球拟合 K 无效。 ");

        double scaleX = Math.Sqrt(k / a);
        double scaleY = Math.Sqrt(k / b);
        double scaleZ = Math.Sqrt(k / cCoefficient);
        if (!(scaleX > 0.0) || !(scaleY > 0.0) || !(scaleZ > 0.0) || !double.IsFinite(scaleX + scaleY + scaleZ))
            throw new InvalidDataException("有线三轴硬件校准轴对齐椭球拟合 Scale 无效。 ");

        return new FitCoreResult(
            meanX + (normalizationScale * centerX),
            meanY + (normalizationScale * centerY),
            meanZ + (normalizationScale * centerZ),
            normalizationScale * scaleX,
            normalizationScale * scaleY,
            normalizationScale * scaleZ,
            designConditionEstimate);
    }

    private static int CountDistinctDirections(ReadOnlySpan<Direction> directions, double minimumSeparationDegrees)
    {
        double maximumDot = Math.Cos(minimumSeparationDegrees * Math.PI / 180.0);
        var accepted = new List<Direction>();
        foreach (Direction direction in directions)
        {
            bool distinct = true;
            foreach (Direction prior in accepted)
            {
                double dot = (direction.X * prior.X) + (direction.Y * prior.Y) + (direction.Z * prior.Z);
                if (dot > maximumDot)
                {
                    distinct = false;
                    break;
                }
            }
            if (distinct) accepted.Add(direction);
        }
        return accepted.Count;
    }

    private static double[] Solve(double[,] matrix, double[] rhs)
    {
        int n = rhs.Length;
        double[,] a = (double[,])matrix.Clone();
        double[] b = (double[])rhs.Clone();
        for (int column = 0; column < n; column++)
        {
            int pivot = column;
            double best = Math.Abs(a[column, column]);
            for (int row = column + 1; row < n; row++)
            {
                double candidate = Math.Abs(a[row, column]);
                if (candidate > best)
                {
                    best = candidate;
                    pivot = row;
                }
            }
            if (!double.IsFinite(best) || best < 1e-12)
                throw new InvalidDataException("有线三轴硬件校准拟合矩阵奇异/覆盖退化。 ");
            if (pivot != column)
            {
                for (int c = 0; c < n; c++)
                    (a[column, c], a[pivot, c]) = (a[pivot, c], a[column, c]);
                (b[column], b[pivot]) = (b[pivot], b[column]);
            }

            double divisor = a[column, column];
            for (int c = column; c < n; c++) a[column, c] /= divisor;
            b[column] /= divisor;
            for (int row = 0; row < n; row++)
            {
                if (row == column) continue;
                double factor = a[row, column];
                for (int c = column; c < n; c++) a[row, c] -= factor * a[column, c];
                b[row] -= factor * b[column];
            }
        }
        return b;
    }

    private static double MatrixConditionInfinity(double[,] matrix)
    {
        int n = matrix.GetLength(0);
        double norm = 0.0;
        for (int row = 0; row < n; row++)
        {
            double sum = 0.0;
            for (int column = 0; column < n; column++) sum += Math.Abs(matrix[row, column]);
            norm = Math.Max(norm, sum);
        }

        double[] rowSums = new double[n];
        for (int column = 0; column < n; column++)
        {
            double[] unit = new double[n];
            unit[column] = 1.0;
            double[] solution = Solve(matrix, unit);
            for (int row = 0; row < n; row++) rowSums[row] += Math.Abs(solution[row]);
        }
        return norm * rowSums.Max();
    }

    private static bool IsRawMeanValid(double value) =>
        double.IsFinite(value) && value >= short.MinValue && value <= short.MaxValue;

    private readonly record struct Direction(double X, double Y, double Z);
    private sealed record FitCoreResult(
        double OffsetX,
        double OffsetY,
        double OffsetZ,
        double ScaleX,
        double ScaleY,
        double ScaleZ,
        double DesignConditionEstimate);
}
