// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using D10Motion.Protocol.Ipc;

namespace D10Motion.Core.P0U;

internal sealed class WirelessHardwareCalibrationCaptureSession
{
    private const int RequiredPoseCount = 15;
    private const int RequiredMonitorPoints = 12;
    private const int ProgressFirstMonitorPoints = 7;
    private const int ProgressStepCount = RequiredMonitorPoints - ProgressFirstMonitorPoints + 1;
    private const double RequiredStableSeconds = 2.4;
    private const double MonitorIntervalSeconds = 0.25;
    private const double MaximumAxisRangeG = 0.015;
    private const double RequiredMovementG = 0.10;
    private const double FitWindowStartSeconds = 1.20;
    private const double FitWindowEndSeconds = 0.10;
    private const int MinimumFitSamples = 150;
    private const double RingRetentionSeconds = 4.0;

    private readonly object _gate = new();
    private readonly double _monitorScaleX;
    private readonly double _monitorScaleY;
    private readonly double _monitorScaleZ;
    private readonly List<RawSample> _rawRing = new();
    private readonly List<MonitorPoint> _monitor = new();
    private readonly List<WirelessAccelCalibrationPoseMean> _poses = new();
    private readonly List<EvidenceSample> _evidenceSamples = new();
    private long _nextMonitorQpc;
    private int _stabilityProgressStep;
    private bool _deviationAvailable;
    private double _lastEvaluatedDeviationG;
    private Vector3? _lastAcceptedVector;
    private bool _movementRequired;
    private WirelessAccelCalibrationCaptureStage _stage = WirelessAccelCalibrationCaptureStage.WaitingForStability;
    private string _message = "请按第 1 个姿势摆放手柄并保持姿势稳定。";

    internal WirelessHardwareCalibrationCaptureSession(Guid sessionId, double countsPerG)
        : this(sessionId, countsPerG, countsPerG, countsPerG)
    {
    }

    internal WirelessHardwareCalibrationCaptureSession(
        Guid sessionId,
        double monitorScaleX,
        double monitorScaleY,
        double monitorScaleZ)
    {
        if (sessionId == Guid.Empty) throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        if (!IsValidMonitorScale(monitorScaleX)) throw new ArgumentOutOfRangeException(nameof(monitorScaleX));
        if (!IsValidMonitorScale(monitorScaleY)) throw new ArgumentOutOfRangeException(nameof(monitorScaleY));
        if (!IsValidMonitorScale(monitorScaleZ)) throw new ArgumentOutOfRangeException(nameof(monitorScaleZ));
        SessionId = sessionId;
        _monitorScaleX = monitorScaleX;
        _monitorScaleY = monitorScaleY;
        _monitorScaleZ = monitorScaleZ;
    }

    internal Guid SessionId { get; }
    internal bool AcquisitionRequired
    {
        get
        {
            lock (_gate)
            {
                return _stage is WirelessAccelCalibrationCaptureStage.WaitingForStability or
                    WirelessAccelCalibrationCaptureStage.WaitingForMovement;
            }
        }
    }

    internal void AddSample(long qpc, MotionAxes axes)
    {
        lock (_gate)
        {
            if (!AcquisitionRequiredLocked()) return;

            _rawRing.Add(new RawSample(qpc, axes));
            PruneRawRing(qpc);

            Vector3 current = new(
                axes.Ax / _monitorScaleX,
                axes.Ay / _monitorScaleY,
                axes.Az / _monitorScaleZ);

            if (_movementRequired)
            {
                if (_lastAcceptedVector is Vector3 prior && Distance(current, prior) < RequiredMovementG)
                {
                    _stage = WirelessAccelCalibrationCaptureStage.WaitingForMovement;
                    _message = "请先移动到下一个明显不同的姿势。";
                    return;
                }

                _movementRequired = false;
                _monitor.Clear();
                ResetProgressState();
                _nextMonitorQpc = 0;
                _stage = WirelessAccelCalibrationCaptureStage.WaitingForStability;
                _message = $"已检测到姿势变化，请保持第 {_poses.Count + 1} 个姿势静止。";
            }

            if (_nextMonitorQpc > 0 && qpc < _nextMonitorQpc) return;
            _nextMonitorQpc = qpc + SecondsToQpc(MonitorIntervalSeconds);

            _monitor.Add(new MonitorPoint(qpc, current));
            while (_monitor.Count > RequiredMonitorPoints) _monitor.RemoveAt(0);

            int targetPoints = GetProgressTargetPointCount();
            if (_monitor.Count < targetPoints)
            {
                _message = "请保持当前姿势不动。";
                return;
            }

            _lastEvaluatedDeviationG = GetRollingRobustDeviationG(targetPoints);
            _deviationAvailable = true;
            if (_lastEvaluatedDeviationG > MaximumAxisRangeG)
            {
                _message = "检测到姿势晃动，请保持当前姿势不动。";
                return;
            }

            if (targetPoints < RequiredMonitorPoints)
            {
                _stabilityProgressStep++;
                _message = "当前姿势稳定，请继续保持不动。";
                return;
            }

            if (!HasRequiredStableWindow())
            {
                _message = "请继续保持当前姿势不动。";
                return;
            }

            AcceptCurrentPose(qpc);
        }
    }

    internal WirelessAccelCalibrationCaptureSnapshot Snapshot()
    {
        lock (_gate)
        {
            return BuildSnapshotLocked();
        }
    }

    internal WirelessAccelCalibrationCaptureSnapshot Cancel(string message)
    {
        lock (_gate)
        {
            if (_stage is WirelessAccelCalibrationCaptureStage.Completed or WirelessAccelCalibrationCaptureStage.Cancelled)
                return BuildSnapshotLocked();
            _stage = WirelessAccelCalibrationCaptureStage.Cancelled;
            _message = string.IsNullOrWhiteSpace(message) ? "校准已取消。" : message.Trim();
            return BuildSnapshotLocked();
        }
    }

    internal CaptureCommitData GetCommitData()
    {
        lock (_gate)
        {
            if (_stage != WirelessAccelCalibrationCaptureStage.ReadyToCommit || _poses.Count != RequiredPoseCount)
                throw new InvalidOperationException("15 个姿势尚未全部通过，不能提交硬件校准。");

            string evidenceSha = ComputeEvidenceSha256();
            return new CaptureCommitData(SessionId, _poses.ToArray(), evidenceSha);
        }
    }

    internal void MarkCompleted()
    {
        lock (_gate)
        {
            _stage = WirelessAccelCalibrationCaptureStage.Completed;
            _message = "三轴硬件校准已安全写入；请完整退出并重新打开程序后继续中心标定。";
        }
    }

    private bool AcquisitionRequiredLocked() =>
        _stage is WirelessAccelCalibrationCaptureStage.WaitingForStability or
            WirelessAccelCalibrationCaptureStage.WaitingForMovement;

    private static bool IsValidMonitorScale(double value) =>
        double.IsFinite(value) && value > 0.0;

    private void PruneRawRing(long nowQpc)
    {
        long cutoff = nowQpc - SecondsToQpc(RingRetentionSeconds);
        int remove = 0;
        while (remove < _rawRing.Count && _rawRing[remove].Qpc < cutoff) remove++;
        if (remove > 0) _rawRing.RemoveRange(0, remove);
    }

    private bool HasRequiredStableWindow()
    {
        if (_monitor.Count < RequiredMonitorPoints) return false;
        double spanSeconds = QpcToSeconds(_monitor[^1].Qpc - _monitor[0].Qpc);
        return spanSeconds >= RequiredStableSeconds &&
               GetRollingRobustDeviationG(RequiredMonitorPoints) <= MaximumAxisRangeG;
    }

    private int GetProgressTargetPointCount() =>
        Math.Min(RequiredMonitorPoints, ProgressFirstMonitorPoints + _stabilityProgressStep);

    private double GetRollingRobustDeviationG(int pointCount)
    {
        if (pointCount < 2 || _monitor.Count < pointCount) return 0.0;

        IEnumerable<MonitorPoint> points = _monitor.Skip(_monitor.Count - pointCount);
        double[] x = points.Select(point => point.Accel.X).OrderBy(value => value).ToArray();
        double[] y = points.Select(point => point.Accel.Y).OrderBy(value => value).ToArray();
        double[] z = points.Select(point => point.Accel.Z).OrderBy(value => value).ToArray();
        return Math.Max(GetTrimmedRange(x), Math.Max(GetTrimmedRange(y), GetTrimmedRange(z)));
    }

    private void ResetProgressState()
    {
        _stabilityProgressStep = 0;
        _deviationAvailable = false;
        _lastEvaluatedDeviationG = 0.0;
    }

    private static double GetTrimmedRange(double[] sorted)
    {
        if (sorted.Length < 2) return 0.0;
        if (sorted.Length < 3) return sorted[^1] - sorted[0];
        return sorted[^2] - sorted[1];
    }

    private void AcceptCurrentPose(long acceptedQpc)
    {
        long fitStart = acceptedQpc - SecondsToQpc(FitWindowStartSeconds);
        long fitEnd = acceptedQpc - SecondsToQpc(FitWindowEndSeconds);
        List<RawSample> window = _rawRing.Where(sample => sample.Qpc >= fitStart && sample.Qpc <= fitEnd).ToList();
        if (window.Count < MinimumFitSamples)
        {
            _message = $"姿势已稳定，但拟合窗口只有 {window.Count} 个原始样本；继续保持静止。";
            return;
        }

        int poseIndex = _poses.Count + 1;
        double meanAx = window.Average(sample => (double)sample.Axes.Ax);
        double meanAy = window.Average(sample => (double)sample.Axes.Ay);
        double meanAz = window.Average(sample => (double)sample.Axes.Az);
        _poses.Add(new WirelessAccelCalibrationPoseMean(poseIndex, window.Count, meanAx, meanAy, meanAz));
        foreach (RawSample sample in window)
            _evidenceSamples.Add(new EvidenceSample(poseIndex, sample.Axes));

        _lastAcceptedVector = new Vector3(
            _monitor.Average(point => point.Accel.X),
            _monitor.Average(point => point.Accel.Y),
            _monitor.Average(point => point.Accel.Z));
        _monitor.Clear();
        ResetProgressState();
        _nextMonitorQpc = 0;

        if (_poses.Count >= RequiredPoseCount)
        {
            _stage = WirelessAccelCalibrationCaptureStage.ReadyToCommit;
            _movementRequired = false;
            _message = "15 个姿势已全部采集，正在等待后台最终拟合与质量门复核。";
            return;
        }

        _movementRequired = true;
        _stage = WirelessAccelCalibrationCaptureStage.WaitingForMovement;
        _message = $"第 {poseIndex} 个姿势已接受。请移动到第 {poseIndex + 1} 个明显不同的姿势。";
    }

    private WirelessAccelCalibrationCaptureSnapshot BuildSnapshotLocked()
    {
        int currentPose = Math.Min(RequiredPoseCount, _poses.Count + 1);
        double progress = 0.0;
        if (_stage == WirelessAccelCalibrationCaptureStage.WaitingForStability)
        {
            progress = _stabilityProgressStep / (double)ProgressStepCount;
        }
        else if (_stage == WirelessAccelCalibrationCaptureStage.ReadyToCommit ||
                 _stage == WirelessAccelCalibrationCaptureStage.Completed)
        {
            progress = 1.0;
        }

        bool deviationAvailable = _stage == WirelessAccelCalibrationCaptureStage.WaitingForStability &&
            _deviationAvailable;
        double deviationG = deviationAvailable ? _lastEvaluatedDeviationG : 0.0;

        return new WirelessAccelCalibrationCaptureSnapshot(
            SessionId,
            _stage,
            currentPose,
            _poses.Count,
            progress,
            deviationAvailable,
            deviationG,
            MaximumAxisRangeG,
            0L,
            0.0,
            _movementRequired,
            _message,
            _stage == WirelessAccelCalibrationCaptureStage.ReadyToCommit);
    }

    private string ComputeEvidenceSha256()
    {
        var builder = new StringBuilder(_evidenceSamples.Count * 48);
        foreach (EvidenceSample sample in _evidenceSamples)
        {
            MotionAxes a = sample.Axes;
            builder.Append(sample.PoseIndex.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(a.Ax.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(a.Ay.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(a.Az.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(a.Gx.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(a.Gy.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(a.Gz.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static long SecondsToQpc(double seconds) => (long)Math.Ceiling(seconds * Stopwatch.Frequency);
    private static double QpcToSeconds(long ticks) => ticks / (double)Stopwatch.Frequency;
    private static double Distance(Vector3 left, Vector3 right)
    {
        double dx = left.X - right.X, dy = left.Y - right.Y, dz = left.Z - right.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private readonly record struct RawSample(long Qpc, MotionAxes Axes);
    private readonly record struct EvidenceSample(int PoseIndex, MotionAxes Axes);
    private readonly record struct MonitorPoint(long Qpc, Vector3 Accel);
    private readonly record struct Vector3(double X, double Y, double Z);

    internal sealed record CaptureCommitData(
        Guid SessionId,
        IReadOnlyList<WirelessAccelCalibrationPoseMean> Poses,
        string SourceEvidenceSha256);
}
