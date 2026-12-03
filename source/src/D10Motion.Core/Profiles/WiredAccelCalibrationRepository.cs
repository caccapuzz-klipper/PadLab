// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using D10Motion.Core.Infrastructure;
using D10Motion.Protocol.Contracts;
using D10Motion.Protocol.Ipc;

namespace D10Motion.Core.Profiles;

internal sealed record WiredAccelCalibration(
    double OffsetX,
    double OffsetY,
    double OffsetZ,
    double ScaleX,
    double ScaleY,
    double ScaleZ,
    double FitRmsG,
    double FitMaximumErrorG,
    double CrossValidationMaximumErrorG,
    double CoverageMinimumAxisSpan,
    int AcceptedPoseCount,
    double RepeatPoseAngleDifferenceDegrees,
    string SourceCaptureSha256,
    DateTimeOffset CalibratedAt)
{
    internal const string Model = "axis-aligned-ellipsoid-offset-scale-xyz-v1";

    internal WiredHardwareCalibrationOrigin Origin { get; init; } = WiredHardwareCalibrationOrigin.None;
    internal Guid? CalibrationAuthorityId { get; init; }
    internal IReadOnlyList<WiredAccelCalibrationPoseMean> PoseMeans { get; init; } = Array.Empty<WiredAccelCalibrationPoseMean>();
    internal string SourceEvidenceKind { get; init; } = string.Empty;
    internal double DesignConditionEstimate { get; init; }
    internal bool ProductEligible =>
        Origin == WiredHardwareCalibrationOrigin.GuidedLiveCapture &&
        CalibrationAuthorityId is Guid authorityId && authorityId != Guid.Empty;

    internal string Fingerprint => BuildFingerprint(OffsetX, OffsetY, OffsetZ, ScaleX, ScaleY, ScaleZ);

    internal static string BuildFingerprint(
        double offsetX,
        double offsetY,
        double offsetZ,
        double scaleX,
        double scaleY,
        double scaleZ)
    {
        string material = string.Join("|",
            "wired-accel-calibration-v1",
            Model,
            Format(offsetX), Format(offsetY), Format(offsetZ),
            Format(scaleX), Format(scaleY), Format(scaleZ));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}

internal enum WiredAccelCalibrationLoadState
{
    Absent,
    Loaded,
    Blocked
}

internal readonly record struct WiredAccelCalibrationLoadResult(
    WiredAccelCalibrationLoadState State,
    WiredAccelCalibration? Calibration,
    string? Error)
{
    internal static WiredAccelCalibrationLoadResult Absent() =>
        new(WiredAccelCalibrationLoadState.Absent, null, null);

    internal static WiredAccelCalibrationLoadResult Loaded(WiredAccelCalibration calibration) =>
        new(WiredAccelCalibrationLoadState.Loaded, calibration, null);

    internal static WiredAccelCalibrationLoadResult Blocked(string error) =>
        new(WiredAccelCalibrationLoadState.Blocked, null, error);
}

/// <summary>
/// Persists the formal guided-live wired accelerometer hardware ruler for one physical D10 identity.
/// Legacy MotionProfile Offset/Scale values remain available only as internal compatibility input;
/// they are never promoted into ProductEligible authority. A present-but-unreadable formal record is
/// fail-closed so the runtime never silently changes rulers.
/// </summary>
internal sealed class WiredAccelCalibrationRepository
{
    private const int CurrentSchemaVersion = 1;
    private const long MaximumBytes = 64 * 1024;
    private readonly LogService? _log;
    private readonly string? _previousV5RootDirectory;
    private readonly string? _previousLocalRootDirectory;
    private readonly object _gate = new();
    private readonly HashSet<string> _writeBlockedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _trustedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal WiredAccelCalibrationRepository(LogService log)
        : this(log, rootDirectoryOverride: null)
    {
    }

    internal WiredAccelCalibrationRepository(string rootDirectoryOverride)
        : this(log: null, rootDirectoryOverride)
    {
    }

    private WiredAccelCalibrationRepository(LogService? log, string? rootDirectoryOverride)
    {
        _log = log;
        if (string.IsNullOrWhiteSpace(rootDirectoryOverride))
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            RootDirectory = Path.Combine(D10Motion.Protocol.Ipc.D10DeviceScope.DataRoot, "hardware-calibration", "wired-accel", "v1");
            _previousV5RootDirectory = Path.Combine(localAppData, "PadLab", "V5", "hardware-calibration", "wired-accel", "v1");
            _previousLocalRootDirectory = Path.Combine(localAppData, "D10MotionControl", "hardware-calibration", "wired-accel", "v1");
        }
        else
        {
            RootDirectory = Path.GetFullPath(rootDirectoryOverride);
            _previousV5RootDirectory = null;
            _previousLocalRootDirectory = null;
        }
    }

    internal string RootDirectory { get; }

    internal string GetPath(string deviceIdentity)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return Path.Combine(RootDirectory, $"Wired_{hash}.json");
    }

    internal WiredAccelCalibrationLoadResult Load(string deviceIdentity)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string path = GetPath(identity);
        PersistedPathProbe canonicalProbe = SafeJsonFile.ProbePath(path);
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            BlockWrites(path);
            string message = "无法确认有线三轴硬件校准 canonical 是否存在；为避免把暂时不可见的正式尺子误当成缺失，当前 scope 已进入只读保护。";
            TryLogError(message, canonicalProbe.Error);
            return WiredAccelCalibrationLoadResult.Blocked(message);
        }

        if (canonicalProbe.Presence == PersistedPathPresence.ConfirmedAbsent)
        {
            WiredAccelCalibrationLoadResult recovered = TryRecover(path, identity);
            if (recovered.State != WiredAccelCalibrationLoadState.Absent)
            {
                return recovered;
            }
            return TryMigratePreviousLocal(path, identity);
        }

        try
        {
            string json = SafeJsonFile.ReadAllTextBounded(path, MaximumBytes);
            WiredAccelCalibration calibration = DeserializeAndValidate(json, identity);
            MarkTrusted(path);
            TryLogInfo(
                $"Loaded wired three-axis hardware calibration: Device={identity}, " +
                $"Offset=({calibration.OffsetX:F3},{calibration.OffsetY:F3},{calibration.OffsetZ:F3}), " +
                $"Scale=({calibration.ScaleX:F3},{calibration.ScaleY:F3},{calibration.ScaleZ:F3}), " +
                $"Fingerprint={calibration.Fingerprint}.");
            return WiredAccelCalibrationLoadResult.Loaded(calibration);
        }
        catch (CurrentSchemaIncompatibleException ex)
        {
            BlockWrites(path);
            string message = "有线三轴硬件校准 current-schema 与本版本不兼容；原文件保持不变并进入只读保护。";
            TryLogError(message, ex);
            return WiredAccelCalibrationLoadResult.Blocked(message);
        }
        catch (JsonFileTooLargeException ex)
        {
            BlockWrites(path);
            string message = "有线三轴硬件校准超过安全大小预算；原文件保持不变并进入只读保护。";
            TryLogError(message, ex);
            return WiredAccelCalibrationLoadResult.Blocked(message);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            BlockWrites(path);
            string message = "读取有线三轴硬件校准发生权限/I/O错误；禁止静默退回 MotionProfile legacy 尺子。";
            TryLogError(message, ex);
            return WiredAccelCalibrationLoadResult.Blocked(message);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
        {
            try
            {
                string evidence = SafeJsonFile.CopyEvidence(path, "invalid");
                TryLogError($"Wired three-axis hardware calibration is invalid; evidence copy preserved: {evidence}.", ex);
            }
            catch (Exception backupEx)
            {
                BlockWrites(path);
                string message = "有线三轴硬件校准无效且无法创建证据副本；当前 scope 已进入只读保护。";
                TryLogError(message, backupEx);
                return WiredAccelCalibrationLoadResult.Blocked(message);
            }

            WiredAccelCalibrationLoadResult recovered = TryRecover(path, identity);
            if (recovered.State == WiredAccelCalibrationLoadState.Loaded)
                return recovered;

            BlockWrites(path);
            string failure = recovered.Error ?? "有线三轴硬件校准无效且没有可验证恢复副本；禁止静默退回 MotionProfile legacy 尺子。";
            return WiredAccelCalibrationLoadResult.Blocked(failure);
        }
    }

    internal bool InstallIdempotent(
        string deviceIdentity,
        WiredAccelCalibration calibration,
        CancellationToken cancellationToken,
        out WiredAccelCalibration effectiveCalibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        ValidateCalibration(calibration);
        cancellationToken.ThrowIfCancellationRequested();

        WiredAccelCalibrationLoadResult existing = Load(identity);
        cancellationToken.ThrowIfCancellationRequested();
        if (existing.State == WiredAccelCalibrationLoadState.Blocked)
        {
            throw new IOException(existing.Error ?? "现有有线三轴硬件校准处于只读保护状态；拒绝覆盖。");
        }

        if (existing.State == WiredAccelCalibrationLoadState.Loaded &&
            existing.Calibration is WiredAccelCalibration loaded &&
            string.Equals(loaded.Fingerprint, calibration.Fingerprint, StringComparison.Ordinal) &&
            string.Equals(loaded.SourceCaptureSha256, calibration.SourceCaptureSha256, StringComparison.OrdinalIgnoreCase) &&
            loaded.Origin == calibration.Origin &&
            loaded.CalibrationAuthorityId == calibration.CalibrationAuthorityId)
        {
            effectiveCalibration = loaded;
            TryLogInfo(
                $"Duplicate wired three-axis hardware calibration install completed idempotently: Fingerprint={loaded.Fingerprint}; canonical / previous-good were not rewritten.");
            return false;
        }

        ReplaceCore(identity, calibration, cancellationToken);
        effectiveCalibration = calibration;
        return true;
    }

    private void ReplaceCore(string identity, WiredAccelCalibration calibration, CancellationToken cancellationToken)
    {
        ValidateCalibration(calibration);
        string path = GetPath(identity);
        ThrowIfWriteBlocked(path);
        string json = Serialize(identity, calibration);
        cancellationToken.ThrowIfCancellationRequested();
        SafeJsonFile.WriteAtomic(path, json, preservePreviousGood: IsTrusted(path));
        MarkTrusted(path);
        TryLogInfo($"Atomically replaced wired three-axis hardware calibration: {path}");
    }

    private WiredAccelCalibrationLoadResult TryMigratePreviousLocal(string destinationPath, string identity)
    {
        WiredAccelCalibrationLoadResult previousV5 = TryMigratePreviousLocalFromRoot(_previousV5RootDirectory, destinationPath, identity);
        if (previousV5.State != WiredAccelCalibrationLoadState.Absent)
        {
            return previousV5;
        }

        return TryMigratePreviousLocalFromRoot(_previousLocalRootDirectory, destinationPath, identity);
    }

    private WiredAccelCalibrationLoadResult TryMigratePreviousLocalFromRoot(string? sourceRootDirectory, string destinationPath, string identity)
    {
        if (string.IsNullOrWhiteSpace(sourceRootDirectory))
        {
            return WiredAccelCalibrationLoadResult.Absent();
        }

        string sourceCanonicalPath = Path.Combine(sourceRootDirectory, Path.GetFileName(destinationPath));
        PreviousLocalCalibrationCandidateSet candidates;
        try
        {
            candidates = PreviousLocalCalibrationCandidates.Enumerate(sourceCanonicalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            BlockWrites(destinationPath);
            string message = "无法确认上一代 Local 有线三轴硬件校准 recovery 状态；禁止创建替代 canonical。";
            TryLogError(message, ex);
            return WiredAccelCalibrationLoadResult.Blocked(message);
        }

        foreach (string candidatePath in candidates.Paths)
        {
            try
            {
                string json = SafeJsonFile.ReadAllTextBounded(candidatePath, MaximumBytes);
                WiredAccelCalibration calibration = DeserializeAndValidate(json, identity);
                SafeJsonFile.WriteAtomic(destinationPath, json, preservePreviousGood: false);
                MarkTrusted(destinationPath);
                TryLogInfo($"Migrated previous Local 有线三轴硬件校准 into PadLab; source preserved unchanged: {candidatePath}");
                return WiredAccelCalibrationLoadResult.Loaded(calibration);
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                BlockWrites(destinationPath);
                string message = $"上一代 Local 有线三轴硬件校准迁移候选属于未来/不兼容 Schema：{candidatePath}。";
                TryLogError(message, ex);
                return WiredAccelCalibrationLoadResult.Blocked(message);
            }
            catch (JsonFileTooLargeException ex)
            {
                BlockWrites(destinationPath);
                string message = $"上一代 Local 有线三轴硬件校准迁移候选超过安全大小预算：{candidatePath}。";
                TryLogError(message, ex);
                return WiredAccelCalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                BlockWrites(destinationPath);
                string message = $"上一代 Local 有线三轴硬件校准迁移候选暂时无法读取：{candidatePath}。";
                TryLogError(message, ex);
                return WiredAccelCalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError($"Ignoring confirmed corrupt/mismatched previous Local 有线三轴硬件校准 migration candidate: {candidatePath}", ex);
            }
        }

        if (candidates.Paths.Count > 0)
        {
            BlockWrites(destinationPath);
            string message = "上一代 Local 有线三轴硬件校准存在迁移证据，但没有一个能够验证；禁止把该 scope 误判为首次状态。";
            TryLogError(message, null);
            return WiredAccelCalibrationLoadResult.Blocked(message);
        }

        return WiredAccelCalibrationLoadResult.Absent();
    }

    private WiredAccelCalibrationLoadResult TryRecover(string canonicalPath, string identity)
    {
        IEnumerable<string> stagingCandidates;
        try
        {
            stagingCandidates = SafeJsonFile.EnumerateStagingCandidates(canonicalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            BlockWrites(canonicalPath);
            string message = "无法确认有线三轴硬件校准 staging 状态；禁止创建替代 canonical。";
            TryLogError(message, ex);
            return WiredAccelCalibrationLoadResult.Blocked(message);
        }

        bool sawExistingCandidate = false;
        foreach (string candidatePath in stagingCandidates.Concat(new[] { SafeJsonFile.GetPreviousGoodPath(canonicalPath) }))
        {
            PersistedPathProbe probe = SafeJsonFile.ProbePath(candidatePath);
            if (probe.Presence == PersistedPathPresence.ConfirmedAbsent) continue;
            if (probe.Presence == PersistedPathPresence.Unknown)
            {
                BlockWrites(canonicalPath);
                string message = $"无法确认有线三轴硬件校准恢复候选状态：{candidatePath}。";
                TryLogError(message, probe.Error);
                return WiredAccelCalibrationLoadResult.Blocked(message);
            }

            sawExistingCandidate = true;
            try
            {
                string json = SafeJsonFile.ReadAllTextBounded(candidatePath, MaximumBytes);
                WiredAccelCalibration calibration = DeserializeAndValidate(json, identity);
                SafeJsonFile.WriteAtomic(canonicalPath, json, preservePreviousGood: false);
                MarkTrusted(canonicalPath);
                if (candidatePath.Contains(".tmp.", StringComparison.OrdinalIgnoreCase))
                    SafeJsonFile.BestEffortDelete(candidatePath);
                TryLogInfo($"Restored wired three-axis hardware calibration from validated previous-good/staging: {candidatePath}");
                return WiredAccelCalibrationLoadResult.Loaded(calibration);
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                BlockWrites(canonicalPath);
                string message = $"有线三轴硬件校准恢复候选属于未来/不兼容 Schema：{candidatePath}。";
                TryLogError(message, ex);
                return WiredAccelCalibrationLoadResult.Blocked(message);
            }
            catch (JsonFileTooLargeException ex)
            {
                BlockWrites(canonicalPath);
                string message = $"有线三轴硬件校准恢复候选超过安全大小预算：{candidatePath}。";
                TryLogError(message, ex);
                return WiredAccelCalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                BlockWrites(canonicalPath);
                string message = $"有线三轴硬件校准恢复候选暂时无法读取：{candidatePath}。";
                TryLogError(message, ex);
                return WiredAccelCalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError($"Ignoring confirmed corrupt/mismatched wired three-axis hardware calibration recovery candidate: {candidatePath}", ex);
            }
        }

        if (sawExistingCandidate)
        {
            string message = "有线三轴硬件校准 canonical 缺失/无效，且存在恢复候选但没有一个能够验证；禁止静默退回 MotionProfile legacy 尺子。";
            BlockWrites(canonicalPath);
            TryLogError(message, null);
            return WiredAccelCalibrationLoadResult.Blocked(message);
        }

        return WiredAccelCalibrationLoadResult.Absent();
    }

    private WiredAccelCalibration DeserializeAndValidate(string json, string identity)
    {
        int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
        if (schemaVersion > CurrentSchemaVersion)
        {
            throw new CurrentSchemaIncompatibleException(
                $"检测到未来有线三轴硬件校准 Schema {schemaVersion}；当前仅支持 {CurrentSchemaVersion}。");
        }
        if (schemaVersion != CurrentSchemaVersion)
            throw new InvalidDataException($"不支持的有线三轴硬件校准 SchemaVersion：{schemaVersion}。");

        StoredWiredAccelCalibration stored;
        try
        {
            stored = JsonSerializer.Deserialize<StoredWiredAccelCalibration>(json, _jsonOptions)
                ?? throw new InvalidDataException("有线三轴硬件校准文件为空。");
        }
        catch (JsonException ex)
        {
            throw new CurrentSchemaIncompatibleException(
                "有线三轴硬件校准 JSON/Schema1 字段形状无法由本版本完整理解。", ex);
        }

        if (!string.Equals(stored.Model, WiredAccelCalibration.Model, StringComparison.Ordinal))
            throw new InvalidDataException($"有线三轴硬件校准模型不受支持：{stored.Model}。");
        if (!string.Equals(stored.DeviceIdentity, identity, StringComparison.Ordinal))
            throw new InvalidDataException("有线三轴硬件校准中的设备身份与当前设备不匹配。");

        IReadOnlyList<WiredAccelCalibrationPoseMean> poses = stored.PoseMeans ?? Array.Empty<WiredAccelCalibrationPoseMean>();
        ValidateCurrentSchemaMetadata(stored.Origin, stored.CalibrationAuthorityId, stored.AcceptedPoseCount, poses, stored.SourceEvidenceKind);
        var calibration = new WiredAccelCalibration(
            stored.OffsetX,
            stored.OffsetY,
            stored.OffsetZ,
            stored.ScaleX,
            stored.ScaleY,
            stored.ScaleZ,
            stored.FitRmsG,
            stored.FitMaximumErrorG,
            stored.CrossValidationMaximumErrorG,
            stored.CoverageMinimumAxisSpan,
            stored.AcceptedPoseCount,
            stored.RepeatPoseAngleDifferenceDegrees,
            stored.SourceCaptureSha256,
            stored.CalibratedAt)
        {
            Origin = stored.Origin,
            CalibrationAuthorityId = stored.CalibrationAuthorityId,
            PoseMeans = poses.ToArray(),
            SourceEvidenceKind = stored.SourceEvidenceKind,
            DesignConditionEstimate = stored.DesignConditionEstimate
        };
        ValidateCalibration(calibration);
        if (!string.Equals(stored.CalibrationFingerprint, calibration.Fingerprint, StringComparison.Ordinal))
            throw new InvalidDataException("有线三轴硬件校准指纹与参数不一致。");
        ValidatePoseEvidenceReproducesCalibration(calibration);
        return calibration;
    }

    private string Serialize(string identity, WiredAccelCalibration calibration)
    {
        ValidateCurrentSchemaMetadata(
            calibration.Origin,
            calibration.CalibrationAuthorityId,
            calibration.AcceptedPoseCount,
            calibration.PoseMeans,
            calibration.SourceEvidenceKind);
        ValidatePoseEvidenceReproducesCalibration(calibration);
        var stored = new StoredWiredAccelCalibration
        {
            SchemaVersion = CurrentSchemaVersion,
            Model = WiredAccelCalibration.Model,
            DeviceIdentity = identity,
            CalibrationFingerprint = calibration.Fingerprint,
            OffsetX = calibration.OffsetX,
            OffsetY = calibration.OffsetY,
            OffsetZ = calibration.OffsetZ,
            ScaleX = calibration.ScaleX,
            ScaleY = calibration.ScaleY,
            ScaleZ = calibration.ScaleZ,
            FitRmsG = calibration.FitRmsG,
            FitMaximumErrorG = calibration.FitMaximumErrorG,
            CrossValidationMaximumErrorG = calibration.CrossValidationMaximumErrorG,
            CoverageMinimumAxisSpan = calibration.CoverageMinimumAxisSpan,
            AcceptedPoseCount = calibration.AcceptedPoseCount,
            RepeatPoseAngleDifferenceDegrees = calibration.RepeatPoseAngleDifferenceDegrees,
            SourceCaptureSha256 = calibration.SourceCaptureSha256,
            CalibratedAt = calibration.CalibratedAt,
            Origin = calibration.Origin,
            CalibrationAuthorityId = calibration.CalibrationAuthorityId,
            PoseMeans = calibration.PoseMeans.ToArray(),
            SourceEvidenceKind = calibration.SourceEvidenceKind,
            DesignConditionEstimate = calibration.DesignConditionEstimate
        };
        return JsonSerializer.Serialize(stored, _jsonOptions);
    }

    private static void ValidateCurrentSchemaMetadata(
        WiredHardwareCalibrationOrigin origin,
        Guid? calibrationAuthorityId,
        int acceptedPoseCount,
        IReadOnlyList<WiredAccelCalibrationPoseMean> poses,
        string sourceEvidenceKind)
    {
        if (origin != WiredHardwareCalibrationOrigin.GuidedLiveCapture)
            throw new InvalidDataException($"有线三轴硬件校准 Origin 无效或不允许持久化：{origin}。");
        if (calibrationAuthorityId is null || calibrationAuthorityId == Guid.Empty)
            throw new InvalidDataException("GuidedLiveCapture 有线三轴硬件校准缺少有效 CalibrationAuthorityId。");
        if (acceptedPoseCount != 15 || poses.Count != 15 || acceptedPoseCount != poses.Count)
            throw new InvalidDataException($"GuidedLiveCapture 有线三轴硬件校准必须包含完整 15 姿势证据，当前 Accepted={acceptedPoseCount}, Poses={poses.Count}。");
        for (int index = 0; index < poses.Count; index++)
        {
            if (poses[index].PoseIndex != index + 1)
                throw new InvalidDataException("GuidedLiveCapture 有线三轴硬件校准姿势索引必须严格为 1..15 且保持采集顺序。");
        }
        if (!string.Equals(sourceEvidenceKind, "guided-accepted-raw-v1", StringComparison.Ordinal))
            throw new InvalidDataException($"GuidedLiveCapture 有线 SourceEvidenceKind 不受支持：{sourceEvidenceKind}。");
        ValidatePoseEvidence(poses);
    }

    private static void ValidatePoseEvidence(IReadOnlyList<WiredAccelCalibrationPoseMean> poses)
    {
        if (poses.Count < WiredAccelCalibrationFitter.MinimumPoseCount || poses.Count > 64)
            throw new InvalidDataException($"有线三轴硬件校准 PoseMeans 数量无效：{poses.Count}。");
        var seen = new HashSet<int>();
        foreach (WiredAccelCalibrationPoseMean pose in poses)
        {
            if (pose.PoseIndex < 1 || pose.PoseIndex > 64 || !seen.Add(pose.PoseIndex) ||
                pose.SampleCount < WiredAccelCalibrationFitter.MinimumSamplesPerPose ||
                !double.IsFinite(pose.MeanAx) || !double.IsFinite(pose.MeanAy) || !double.IsFinite(pose.MeanAz))
            {
                throw new InvalidDataException($"有线三轴硬件校准 PoseMeans[{pose.PoseIndex}] 无效。");
            }
        }
    }

    private static void ValidatePoseEvidenceReproducesCalibration(WiredAccelCalibration calibration)
    {
        WiredAccelCalibration replay = WiredAccelCalibrationFitter.FitAndValidate(
            calibration.PoseMeans,
            calibration.SourceCaptureSha256,
            calibration.CalibratedAt);

        if (!string.Equals(replay.Fingerprint, calibration.Fingerprint, StringComparison.Ordinal) ||
            replay.AcceptedPoseCount != calibration.AcceptedPoseCount ||
            !NearlyEqual(replay.FitRmsG, calibration.FitRmsG) ||
            !NearlyEqual(replay.FitMaximumErrorG, calibration.FitMaximumErrorG) ||
            !NearlyEqual(replay.CrossValidationMaximumErrorG, calibration.CrossValidationMaximumErrorG) ||
            !NearlyEqual(replay.CoverageMinimumAxisSpan, calibration.CoverageMinimumAxisSpan) ||
            !NearlyEqual(replay.RepeatPoseAngleDifferenceDegrees, calibration.RepeatPoseAngleDifferenceDegrees) ||
            !NearlyEqual(replay.DesignConditionEstimate, calibration.DesignConditionEstimate))
        {
            throw new InvalidDataException(
                "有线三轴硬件校准 PoseMeans 无法复现持久化尺子/质量指标；拒绝把不一致的数据加载为 authority。");
        }
    }

    internal static void ValidateCalibration(WiredAccelCalibration calibration)
    {
        if (!double.IsFinite(calibration.OffsetX) || !double.IsFinite(calibration.OffsetY) || !double.IsFinite(calibration.OffsetZ) ||
            Math.Abs(calibration.OffsetX) > short.MaxValue || Math.Abs(calibration.OffsetY) > short.MaxValue || Math.Abs(calibration.OffsetZ) > short.MaxValue)
            throw new InvalidDataException("有线三轴硬件校准 Offset 无效。");

        if (!IsValidScale(calibration.ScaleX) || !IsValidScale(calibration.ScaleY) || !IsValidScale(calibration.ScaleZ))
            throw new InvalidDataException($"有线三轴硬件校准 Scale 无效：({calibration.ScaleX},{calibration.ScaleY},{calibration.ScaleZ})。");

        if (!double.IsFinite(calibration.FitRmsG) || calibration.FitRmsG < 0.0 || calibration.FitRmsG > 0.01)
            throw new InvalidDataException($"有线三轴硬件校准 FitRmsG 未通过质量门：{calibration.FitRmsG}。");
        if (!double.IsFinite(calibration.FitMaximumErrorG) || calibration.FitMaximumErrorG < 0.0 || calibration.FitMaximumErrorG > 0.02)
            throw new InvalidDataException($"有线三轴硬件校准 FitMaximumErrorG 未通过质量门：{calibration.FitMaximumErrorG}。");
        if (!double.IsFinite(calibration.CrossValidationMaximumErrorG) || calibration.CrossValidationMaximumErrorG < 0.0 || calibration.CrossValidationMaximumErrorG > 0.02)
            throw new InvalidDataException($"有线三轴硬件校准 CrossValidationMaximumErrorG 未通过质量门：{calibration.CrossValidationMaximumErrorG}。");
        if (!double.IsFinite(calibration.CoverageMinimumAxisSpan) || calibration.CoverageMinimumAxisSpan < 1.20 || calibration.CoverageMinimumAxisSpan > 2.05)
            throw new InvalidDataException($"有线三轴硬件校准空间覆盖不足或无效：MinimumAxisSpan={calibration.CoverageMinimumAxisSpan}。");
        if (calibration.AcceptedPoseCount < WiredAccelCalibrationFitter.MinimumPoseCount || calibration.AcceptedPoseCount > 64)
            throw new InvalidDataException($"有线三轴硬件校准 AcceptedPoseCount 无效：{calibration.AcceptedPoseCount}。");
        if (!double.IsFinite(calibration.RepeatPoseAngleDifferenceDegrees) || calibration.RepeatPoseAngleDifferenceDegrees < 0.0 || calibration.RepeatPoseAngleDifferenceDegrees > 0.5)
            throw new InvalidDataException($"有线三轴硬件校准重复姿势复验未通过：{calibration.RepeatPoseAngleDifferenceDegrees}°。");
        if (!Enum.IsDefined(calibration.Origin))
            throw new InvalidDataException($"有线三轴硬件校准 Origin 无效：{calibration.Origin}。");
        if (calibration.Origin == WiredHardwareCalibrationOrigin.GuidedLiveCapture &&
            (calibration.CalibrationAuthorityId is null || calibration.CalibrationAuthorityId == Guid.Empty))
            throw new InvalidDataException("产品级有线三轴硬件校准缺少有效 AuthorityId。");
        if (calibration.Origin != WiredHardwareCalibrationOrigin.GuidedLiveCapture &&
            calibration.CalibrationAuthorityId is not null)
            throw new InvalidDataException("非 GuidedLiveCapture 有线三轴硬件校准不得携带 AuthorityId。");
        if (string.IsNullOrWhiteSpace(calibration.SourceCaptureSha256) || calibration.SourceCaptureSha256.Length != 64 || !calibration.SourceCaptureSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("有线三轴硬件校准 SourceCaptureSha256 无效。");
        if (!double.IsFinite(calibration.DesignConditionEstimate) || calibration.DesignConditionEstimate <= 0.0)
            throw new InvalidDataException("有线三轴硬件校准 DesignConditionEstimate 无效。");
    }

    private static bool IsValidScale(double value) =>
        double.IsFinite(value) && value >= 500.0 && value <= 20_000.0;

    private static bool NearlyEqual(double left, double right) => Math.Abs(left - right) <= 1e-12;

    private static string NormalizeDeviceIdentity(string deviceIdentity)
    {
        if (string.IsNullOrWhiteSpace(deviceIdentity))
            throw new InvalidOperationException("有线三轴硬件校准设备身份为空。");
        string normalized = deviceIdentity.Trim().ToUpperInvariant();
        if (normalized.Length > 1024)
            throw new InvalidOperationException("有线三轴硬件校准设备身份过长。");
        return normalized;
    }

    private bool IsTrusted(string path)
    {
        lock (_gate) return _trustedPaths.Contains(path);
    }

    private void MarkTrusted(string path)
    {
        lock (_gate) _trustedPaths.Add(path);
    }

    private void BlockWrites(string path)
    {
        lock (_gate) _writeBlockedPaths.Add(path);
    }

    private void ThrowIfWriteBlocked(string path)
    {
        lock (_gate)
        {
            if (_writeBlockedPaths.Contains(path))
                throw new IOException("有线三轴硬件校准处于只读保护状态；当前会话禁止覆盖：" + path);
        }
    }

    private void TryLogInfo(string message)
    {
        try { _log?.Info(message); } catch { }
    }

    private void TryLogError(string message, Exception? ex)
    {
        try { _log?.Error(message, ex); } catch { }
    }

    private sealed class StoredWiredAccelCalibration
    {
        [JsonRequired] public int SchemaVersion { get; set; }
        [JsonRequired] public string Model { get; set; } = string.Empty;
        [JsonRequired] public string DeviceIdentity { get; set; } = string.Empty;
        [JsonRequired] public string CalibrationFingerprint { get; set; } = string.Empty;
        [JsonRequired] public double OffsetX { get; set; }
        [JsonRequired] public double OffsetY { get; set; }
        [JsonRequired] public double OffsetZ { get; set; }
        [JsonRequired] public double ScaleX { get; set; }
        [JsonRequired] public double ScaleY { get; set; }
        [JsonRequired] public double ScaleZ { get; set; }
        [JsonRequired] public double FitRmsG { get; set; }
        [JsonRequired] public double FitMaximumErrorG { get; set; }
        [JsonRequired] public double CrossValidationMaximumErrorG { get; set; }
        [JsonRequired] public double CoverageMinimumAxisSpan { get; set; }
        [JsonRequired] public int AcceptedPoseCount { get; set; }
        [JsonRequired] public double RepeatPoseAngleDifferenceDegrees { get; set; }
        [JsonRequired] public string SourceCaptureSha256 { get; set; } = string.Empty;
        [JsonRequired] public DateTimeOffset CalibratedAt { get; set; }
        [JsonRequired] public WiredHardwareCalibrationOrigin Origin { get; set; }
        [JsonRequired] public Guid? CalibrationAuthorityId { get; set; }
        [JsonRequired] public WiredAccelCalibrationPoseMean[]? PoseMeans { get; set; }
        [JsonRequired] public string SourceEvidenceKind { get; set; } = string.Empty;
        [JsonRequired] public double DesignConditionEstimate { get; set; }
    }
}
