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

internal sealed record WirelessAccelCalibration(
    double OffsetX,
    double OffsetY,
    double OffsetZ,
    double CountsPerG,
    double FitRmsG,
    double FitMaximumErrorG,
    double CrossValidationMaximumErrorG,
    double CoverageMinimumAxisSpan,
    int AcceptedPoseCount,
    double RepeatPoseAngleDifferenceDegrees,
    string SourceCaptureSha256,
    DateTimeOffset CalibratedAt)
{
    internal const string Model = "sphere-offset-common-scale-v1";

    internal WirelessHardwareCalibrationOrigin Origin { get; init; } = WirelessHardwareCalibrationOrigin.LegacyUnspecified;
    internal Guid? CalibrationAuthorityId { get; init; }
    internal IReadOnlyList<WirelessAccelCalibrationPoseMean> PoseMeans { get; init; } = Array.Empty<WirelessAccelCalibrationPoseMean>();
    internal string SourceEvidenceKind { get; init; } = "legacy-source-capture-v1";
    internal bool ProductEligible =>
        Origin == WirelessHardwareCalibrationOrigin.GuidedLiveCapture &&
        CalibrationAuthorityId is not null;

    internal string Fingerprint => BuildFingerprint(OffsetX, OffsetY, OffsetZ, CountsPerG);

    internal static string BuildFingerprint(double offsetX, double offsetY, double offsetZ, double countsPerG)
    {
        string material = string.Join("|",
            "wireless-accel-calibration-v1",
            Model,
            Format(offsetX),
            Format(offsetY),
            Format(offsetZ),
            Format(countsPerG));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}

internal enum WirelessAccelCalibrationLoadState
{
    Absent,
    Loaded,
    Blocked
}

internal readonly record struct WirelessAccelCalibrationLoadResult(
    WirelessAccelCalibrationLoadState State,
    WirelessAccelCalibration? Calibration,
    string? Error)
{
    internal static WirelessAccelCalibrationLoadResult Absent() =>
        new(WirelessAccelCalibrationLoadState.Absent, null, null);

    internal static WirelessAccelCalibrationLoadResult Loaded(WirelessAccelCalibration calibration) =>
        new(WirelessAccelCalibrationLoadState.Loaded, calibration, null);

    internal static WirelessAccelCalibrationLoadResult Blocked(string error) =>
        new(WirelessAccelCalibrationLoadState.Blocked, null, error);
}

/// <summary>
/// Persists the long-lived wireless accelerometer hardware transform for one physical
/// receiver/pairing identity. This is deliberately separate from MotionProfile and from
/// the short-lived center/Gz calibration. Missing calibration means legacy /8192 behavior;
/// a present-but-unreadable or incompatible calibration is fail-closed for motion so the
/// runtime never silently returns to a different accelerometer ruler.
/// </summary>
internal sealed class WirelessAccelCalibrationRepository
{
    private const int CurrentSchemaVersion = 2;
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

    internal WirelessAccelCalibrationRepository(LogService log)
        : this(log, rootDirectoryOverride: null)
    {
    }

    // Test seam only: production always supplies LogService and uses the default machine-local path.
    internal WirelessAccelCalibrationRepository(string rootDirectoryOverride)
        : this(log: null, rootDirectoryOverride)
    {
    }

    private WirelessAccelCalibrationRepository(LogService? log, string? rootDirectoryOverride)
    {
        _log = log;
        if (string.IsNullOrWhiteSpace(rootDirectoryOverride))
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            RootDirectory = Path.Combine(D10Motion.Protocol.Ipc.D10DeviceScope.DataRoot, "hardware-calibration", "wireless-accel", "v1");
            _previousV5RootDirectory = Path.Combine(localAppData, "PadLab", "V5", "hardware-calibration", "wireless-accel", "v1");
            _previousLocalRootDirectory = Path.Combine(localAppData, "D10MotionControl", "hardware-calibration", "wireless-accel", "v1");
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
        return Path.Combine(RootDirectory, $"Wireless_{hash}.json");
    }

    internal WirelessAccelCalibrationLoadResult Load(string deviceIdentity)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string path = GetPath(identity);
        PersistedPathProbe canonicalProbe = SafeJsonFile.ProbePath(path);
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            BlockWrites(path);
            string message = "无法确认无线三轴硬件校准 canonical 是否存在；为避免把暂时不可见的校准误当成缺失，当前 scope 已进入只读保护。";
            TryLogError(message, canonicalProbe.Error);
            return WirelessAccelCalibrationLoadResult.Blocked(message);
        }

        if (canonicalProbe.Presence == PersistedPathPresence.ConfirmedAbsent)
        {
            WirelessAccelCalibrationLoadResult recovered = TryRecover(path, identity);
            if (recovered.State != WirelessAccelCalibrationLoadState.Absent)
            {
                return recovered;
            }
            return TryMigratePreviousLocal(path, identity);
        }

        try
        {
            string json = SafeJsonFile.ReadAllTextBounded(path, MaximumBytes);
            WirelessAccelCalibration calibration = DeserializeAndValidate(json, identity);
            MarkTrusted(path);
            TryLogInfo(
                $"Loaded 2.4G three-axis hardware calibration: Device={identity}, " +
                $"Offset=({calibration.OffsetX:F3},{calibration.OffsetY:F3},{calibration.OffsetZ:F3}), " +
                $"CountsPerG={calibration.CountsPerG:F3}, Fingerprint={calibration.Fingerprint}.");
            return WirelessAccelCalibrationLoadResult.Loaded(calibration);
        }
        catch (CurrentSchemaIncompatibleException ex)
        {
            BlockWrites(path);
            string message = "无线三轴硬件校准 current-schema 与本版本不兼容；原文件保持不变并进入只读保护。";
            TryLogError(message, ex);
            return WirelessAccelCalibrationLoadResult.Blocked(message);
        }
        catch (JsonFileTooLargeException ex)
        {
            BlockWrites(path);
            string message = "无线三轴硬件校准超过安全大小预算；原文件保持不变并进入只读保护。";
            TryLogError(message, ex);
            return WirelessAccelCalibrationLoadResult.Blocked(message);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            BlockWrites(path);
            string message = "读取无线三轴硬件校准发生权限/I/O错误；禁止静默退回 legacy /8192。";
            TryLogError(message, ex);
            return WirelessAccelCalibrationLoadResult.Blocked(message);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
        {
            try
            {
                string evidence = SafeJsonFile.CopyEvidence(path, "invalid");
                TryLogError($"Wireless three-axis hardware calibration is invalid; evidence copy preserved: {evidence}.", ex);
            }
            catch (Exception backupEx)
            {
                BlockWrites(path);
                string message = "无线三轴硬件校准无效且无法创建证据副本；当前 scope 已进入只读保护。";
                TryLogError(message, backupEx);
                return WirelessAccelCalibrationLoadResult.Blocked(message);
            }

            WirelessAccelCalibrationLoadResult recovered = TryRecover(path, identity);
            if (recovered.State == WirelessAccelCalibrationLoadState.Loaded)
            {
                return recovered;
            }

            BlockWrites(path);
            string failure = recovered.Error ?? "无线三轴硬件校准无效且没有可验证恢复副本；禁止静默退回 legacy /8192。";
            return WirelessAccelCalibrationLoadResult.Blocked(failure);
        }
    }

    internal void Replace(string deviceIdentity, WirelessAccelCalibration calibration)
    {
        ReplaceCore(deviceIdentity, calibration, CancellationToken.None);
    }

    private void ReplaceCore(
        string deviceIdentity,
        WirelessAccelCalibration calibration,
        CancellationToken cancellationToken)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        ValidateCalibration(calibration);
        string path = GetPath(identity);
        ThrowIfWriteBlocked(path);

        string json = Serialize(identity, calibration);
        // Keep the persistence deadline meaningful all the way to the actual atomic commit.
        // Validation / recovery / serialization may consume time after the caller's earlier
        // check, so a cancelled install must not publish a new ruler after its response budget.
        cancellationToken.ThrowIfCancellationRequested();
        SafeJsonFile.WriteAtomic(path, json, preservePreviousGood: IsTrusted(path));
        MarkTrusted(path);
        TryLogInfo($"Atomically replaced 2.4G three-axis hardware calibration: {path}");
    }

    /// <summary>
    /// Installs one calibration as an idempotent persistence transaction. Re-submitting the
    /// exact same fitted ruler from the exact same source capture is a no-op. This remains
    /// defense-in-depth for duplicate research installs; Guided lost-response handling reconciles
    /// the durable AuthorityId instead of blindly retrying an ambiguous Commit.
    /// </summary>
    internal bool InstallIdempotent(
        string deviceIdentity,
        WirelessAccelCalibration calibration,
        CancellationToken cancellationToken,
        out WirelessAccelCalibration effectiveCalibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        ValidateCalibration(calibration);
        cancellationToken.ThrowIfCancellationRequested();

        WirelessAccelCalibrationLoadResult existing = Load(identity);
        // Load may inspect/recover on-disk state. Recheck after that potentially non-trivial
        // work so an expired request cannot continue into either reconciliation or new commit.
        cancellationToken.ThrowIfCancellationRequested();
        if (existing.State == WirelessAccelCalibrationLoadState.Blocked)
        {
            throw new IOException(
                existing.Error ?? "现有2.4G三轴硬件校准处于只读保护状态；拒绝安装覆盖。");
        }

        if (existing.State == WirelessAccelCalibrationLoadState.Loaded &&
            existing.Calibration is WirelessAccelCalibration loaded &&
            string.Equals(loaded.Fingerprint, calibration.Fingerprint, StringComparison.Ordinal) &&
            string.Equals(
                loaded.SourceCaptureSha256,
                calibration.SourceCaptureSha256,
                StringComparison.OrdinalIgnoreCase) &&
            ((loaded.Origin == calibration.Origin &&
              loaded.CalibrationAuthorityId == calibration.CalibrationAuthorityId) ||
             (loaded.Origin == WirelessHardwareCalibrationOrigin.LegacyUnspecified &&
              calibration.Origin == WirelessHardwareCalibrationOrigin.ExternalPoseMeans)))
        {
            effectiveCalibration = loaded;
            TryLogInfo(
                $"Duplicate 2.4G three-axis hardware calibration install completed idempotently: Fingerprint={loaded.Fingerprint}, " +
                "canonical / previous-good were not rewritten.");
            return false;
        }

        ReplaceCore(identity, calibration, cancellationToken);
        effectiveCalibration = calibration;
        return true;
    }

    private WirelessAccelCalibrationLoadResult TryMigratePreviousLocal(string destinationPath, string identity)
    {
        WirelessAccelCalibrationLoadResult previousV5 = TryMigratePreviousLocalFromRoot(_previousV5RootDirectory, destinationPath, identity);
        if (previousV5.State != WirelessAccelCalibrationLoadState.Absent)
        {
            return previousV5;
        }

        return TryMigratePreviousLocalFromRoot(_previousLocalRootDirectory, destinationPath, identity);
    }

    private WirelessAccelCalibrationLoadResult TryMigratePreviousLocalFromRoot(string? sourceRootDirectory, string destinationPath, string identity)
    {
        if (string.IsNullOrWhiteSpace(sourceRootDirectory))
        {
            return WirelessAccelCalibrationLoadResult.Absent();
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
            string message = "无法确认上一代 Local 无线三轴硬件校准 recovery 状态；禁止创建替代 canonical。";
            TryLogError(message, ex);
            return WirelessAccelCalibrationLoadResult.Blocked(message);
        }

        foreach (string candidatePath in candidates.Paths)
        {
            try
            {
                string json = SafeJsonFile.ReadAllTextBounded(candidatePath, MaximumBytes);
                WirelessAccelCalibration calibration = DeserializeAndValidate(json, identity);
                SafeJsonFile.WriteAtomic(destinationPath, json, preservePreviousGood: false);
                MarkTrusted(destinationPath);
                TryLogInfo($"Migrated previous Local 无线三轴硬件校准 into PadLab; source preserved unchanged: {candidatePath}");
                return WirelessAccelCalibrationLoadResult.Loaded(calibration);
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                BlockWrites(destinationPath);
                string message = $"上一代 Local 无线三轴硬件校准迁移候选属于未来/不兼容 Schema：{candidatePath}。";
                TryLogError(message, ex);
                return WirelessAccelCalibrationLoadResult.Blocked(message);
            }
            catch (JsonFileTooLargeException ex)
            {
                BlockWrites(destinationPath);
                string message = $"上一代 Local 无线三轴硬件校准迁移候选超过安全大小预算：{candidatePath}。";
                TryLogError(message, ex);
                return WirelessAccelCalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                BlockWrites(destinationPath);
                string message = $"上一代 Local 无线三轴硬件校准迁移候选暂时无法读取：{candidatePath}。";
                TryLogError(message, ex);
                return WirelessAccelCalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError($"Ignoring confirmed corrupt/mismatched previous Local 无线三轴硬件校准 migration candidate: {candidatePath}", ex);
            }
        }

        if (candidates.Paths.Count > 0)
        {
            BlockWrites(destinationPath);
            string message = "上一代 Local 无线三轴硬件校准存在迁移证据，但没有一个能够验证；禁止把该 scope 误判为首次状态。";
            TryLogError(message, null);
            return WirelessAccelCalibrationLoadResult.Blocked(message);
        }

        return WirelessAccelCalibrationLoadResult.Absent();
    }

    private WirelessAccelCalibrationLoadResult TryRecover(string canonicalPath, string identity)
    {
        IEnumerable<string> stagingCandidates;
        try
        {
            stagingCandidates = SafeJsonFile.EnumerateStagingCandidates(canonicalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            BlockWrites(canonicalPath);
            string message = "无法确认无线三轴硬件校准 staging 状态；禁止创建替代 canonical。";
            TryLogError(message, ex);
            return WirelessAccelCalibrationLoadResult.Blocked(message);
        }

        bool sawExistingCandidate = false;
        foreach (string candidatePath in stagingCandidates.Concat(new[] { SafeJsonFile.GetPreviousGoodPath(canonicalPath) }))
        {
            PersistedPathProbe probe = SafeJsonFile.ProbePath(candidatePath);
            if (probe.Presence == PersistedPathPresence.ConfirmedAbsent)
            {
                continue;
            }
            if (probe.Presence == PersistedPathPresence.Unknown)
            {
                BlockWrites(canonicalPath);
                string message = $"无法确认无线三轴硬件校准恢复候选状态：{candidatePath}。";
                TryLogError(message, probe.Error);
                return WirelessAccelCalibrationLoadResult.Blocked(message);
            }

            sawExistingCandidate = true;
            try
            {
                string json = SafeJsonFile.ReadAllTextBounded(candidatePath, MaximumBytes);
                WirelessAccelCalibration calibration = DeserializeAndValidate(json, identity);
                SafeJsonFile.WriteAtomic(canonicalPath, json, preservePreviousGood: false);
                MarkTrusted(canonicalPath);
                if (candidatePath.Contains(".tmp.", StringComparison.OrdinalIgnoreCase))
                {
                    SafeJsonFile.BestEffortDelete(candidatePath);
                }
                TryLogInfo($"Restored 2.4G three-axis hardware calibration from validated previous-good/staging: {candidatePath}");
                return WirelessAccelCalibrationLoadResult.Loaded(calibration);
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                BlockWrites(canonicalPath);
                string message = $"无线三轴硬件校准恢复候选属于未来/不兼容 Schema：{candidatePath}。";
                TryLogError(message, ex);
                return WirelessAccelCalibrationLoadResult.Blocked(message);
            }
            catch (JsonFileTooLargeException ex)
            {
                BlockWrites(canonicalPath);
                string message = $"无线三轴硬件校准恢复候选超过安全大小预算：{candidatePath}。";
                TryLogError(message, ex);
                return WirelessAccelCalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                BlockWrites(canonicalPath);
                string message = $"无线三轴硬件校准恢复候选暂时无法读取：{candidatePath}。";
                TryLogError(message, ex);
                return WirelessAccelCalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError($"Ignoring confirmed corrupt/mismatched wireless three-axis hardware calibration recovery candidate: {candidatePath}", ex);
            }
        }

        if (sawExistingCandidate)
        {
            string message = "无线三轴硬件校准 canonical 缺失/无效，且存在恢复候选但没有一个能够验证；禁止静默回退 legacy /8192。";
            BlockWrites(canonicalPath);
            TryLogError(message, null);
            return WirelessAccelCalibrationLoadResult.Blocked(message);
        }

        return WirelessAccelCalibrationLoadResult.Absent();
    }

    private WirelessAccelCalibration DeserializeAndValidate(string json, string identity)
    {
        int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
        if (schemaVersion > CurrentSchemaVersion)
        {
            throw new CurrentSchemaIncompatibleException(
                $"检测到未来无线三轴硬件校准 Schema {schemaVersion}；当前仅支持 {CurrentSchemaVersion}。");
        }

        return schemaVersion switch
        {
            1 => DeserializeV1(json, identity),
            2 => DeserializeV2(json, identity),
            _ => throw new InvalidDataException($"不支持的无线三轴硬件校准 SchemaVersion：{schemaVersion}。")
        };
    }

    private WirelessAccelCalibration DeserializeV1(string json, string identity)
    {
        StoredWirelessAccelCalibrationV1 stored;
        try
        {
            stored = JsonSerializer.Deserialize<StoredWirelessAccelCalibrationV1>(json, _jsonOptions)
                ?? throw new InvalidDataException("无线三轴硬件校准文件为空。");
        }
        catch (JsonException ex)
        {
            throw new CurrentSchemaIncompatibleException(
                "无线三轴硬件校准 JSON/Schema1 字段形状无法由本版本完整理解。", ex);
        }

        ValidateStoredIdentityAndModel(stored.Model, stored.DeviceIdentity, identity);
        var calibration = BuildCalibration(
            stored.OffsetX, stored.OffsetY, stored.OffsetZ, stored.CountsPerG,
            stored.FitRmsG, stored.FitMaximumErrorG, stored.CrossValidationMaximumErrorG,
            stored.CoverageMinimumAxisSpan, stored.AcceptedPoseCount,
            stored.RepeatPoseAngleDifferenceDegrees, stored.SourceCaptureSha256, stored.CalibratedAt) with
        {
            Origin = WirelessHardwareCalibrationOrigin.LegacyUnspecified,
            CalibrationAuthorityId = null,
            PoseMeans = Array.Empty<WirelessAccelCalibrationPoseMean>(),
            SourceEvidenceKind = "legacy-source-capture-v1"
        };
        ValidateCalibration(calibration);
        if (!string.Equals(stored.CalibrationFingerprint, calibration.Fingerprint, StringComparison.Ordinal))
        {
            throw new InvalidDataException("无线三轴硬件校准指纹与参数不一致。");
        }
        return calibration;
    }

    private WirelessAccelCalibration DeserializeV2(string json, string identity)
    {
        StoredWirelessAccelCalibrationV2 stored;
        try
        {
            stored = JsonSerializer.Deserialize<StoredWirelessAccelCalibrationV2>(json, _jsonOptions)
                ?? throw new InvalidDataException("无线三轴硬件校准文件为空。");
        }
        catch (JsonException ex)
        {
            throw new CurrentSchemaIncompatibleException(
                "无线三轴硬件校准 JSON/Schema2 字段形状无法由本版本完整理解。", ex);
        }

        if (stored.SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException($"不支持的无线三轴硬件校准 SchemaVersion：{stored.SchemaVersion}。");
        }
        ValidateStoredIdentityAndModel(stored.Model, stored.DeviceIdentity, identity);

        IReadOnlyList<WirelessAccelCalibrationPoseMean> poses = stored.PoseMeans ?? Array.Empty<WirelessAccelCalibrationPoseMean>();
        ValidateCurrentSchemaMetadata(
            stored.Origin,
            stored.CalibrationAuthorityId,
            stored.AcceptedPoseCount,
            poses,
            stored.SourceEvidenceKind);

        var calibration = BuildCalibration(
            stored.OffsetX, stored.OffsetY, stored.OffsetZ, stored.CountsPerG,
            stored.FitRmsG, stored.FitMaximumErrorG, stored.CrossValidationMaximumErrorG,
            stored.CoverageMinimumAxisSpan, stored.AcceptedPoseCount,
            stored.RepeatPoseAngleDifferenceDegrees, stored.SourceCaptureSha256, stored.CalibratedAt) with
        {
            Origin = stored.Origin,
            CalibrationAuthorityId = stored.CalibrationAuthorityId,
            PoseMeans = poses.ToArray(),
            SourceEvidenceKind = stored.SourceEvidenceKind
        };
        ValidateCalibration(calibration);
        if (!string.Equals(stored.CalibrationFingerprint, calibration.Fingerprint, StringComparison.Ordinal))
        {
            throw new InvalidDataException("无线三轴硬件校准指纹与参数不一致。");
        }
        ValidatePoseEvidenceReproducesCalibration(calibration);
        return calibration;
    }

    private static WirelessAccelCalibration BuildCalibration(
        double offsetX, double offsetY, double offsetZ, double countsPerG,
        double fitRmsG, double fitMaximumErrorG, double crossValidationMaximumErrorG,
        double coverageMinimumAxisSpan, int acceptedPoseCount,
        double repeatPoseAngleDifferenceDegrees, string sourceCaptureSha256, DateTimeOffset calibratedAt) =>
        new(
            offsetX, offsetY, offsetZ, countsPerG, fitRmsG, fitMaximumErrorG,
            crossValidationMaximumErrorG, coverageMinimumAxisSpan, acceptedPoseCount,
            repeatPoseAngleDifferenceDegrees, sourceCaptureSha256, calibratedAt);

    private static void ValidateStoredIdentityAndModel(string model, string storedIdentity, string identity)
    {
        if (!string.Equals(model, WirelessAccelCalibration.Model, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"无线三轴硬件校准模型不受支持：{model}。");
        }
        if (!string.Equals(storedIdentity, identity, StringComparison.Ordinal))
        {
            throw new InvalidDataException("无线三轴硬件校准中的设备身份与当前设备不匹配。");
        }
    }

    private static void ValidatePoseEvidence(IReadOnlyList<WirelessAccelCalibrationPoseMean> poses)
    {
        if (poses.Count < WirelessAccelCalibrationFitter.MinimumPoseCount || poses.Count > 64)
        {
            throw new InvalidDataException($"无线三轴硬件校准 PoseMeans 数量无效：{poses.Count}。");
        }
        var seen = new HashSet<int>();
        foreach (WirelessAccelCalibrationPoseMean pose in poses)
        {
            if (pose.PoseIndex < 1 || pose.PoseIndex > 64 || !seen.Add(pose.PoseIndex) ||
                pose.SampleCount < WirelessAccelCalibrationFitter.MinimumSamplesPerPose ||
                !double.IsFinite(pose.MeanAx) || !double.IsFinite(pose.MeanAy) || !double.IsFinite(pose.MeanAz))
            {
                throw new InvalidDataException($"无线三轴硬件校准 PoseMeans[{pose.PoseIndex}] 无效。");
            }
        }
    }


    private static void ValidateCurrentSchemaMetadata(
        WirelessHardwareCalibrationOrigin origin,
        Guid? calibrationAuthorityId,
        int acceptedPoseCount,
        IReadOnlyList<WirelessAccelCalibrationPoseMean> poses,
        string sourceEvidenceKind)
    {
        if (!Enum.IsDefined(origin) ||
            origin is WirelessHardwareCalibrationOrigin.None or WirelessHardwareCalibrationOrigin.LegacyUnspecified)
        {
            throw new InvalidDataException($"无线三轴硬件校准 Origin 无效或仅允许兼容读取：{origin}。");
        }

        if (acceptedPoseCount != poses.Count)
            throw new InvalidDataException($"无线三轴硬件校准 AcceptedPoseCount={acceptedPoseCount} 与 PoseMeans.Count={poses.Count} 不一致。");

        if (origin == WirelessHardwareCalibrationOrigin.GuidedLiveCapture)
        {
            if (calibrationAuthorityId is null || calibrationAuthorityId == Guid.Empty)
                throw new InvalidDataException("GuidedLiveCapture 无线三轴硬件校准缺少有效 CalibrationAuthorityId。");
            if (poses.Count != 15)
                throw new InvalidDataException($"GuidedLiveCapture 无线三轴硬件校准必须包含完整 15 姿势证据，当前为 {poses.Count}。");
            for (int index = 0; index < poses.Count; index++)
            {
                if (poses[index].PoseIndex != index + 1)
                    throw new InvalidDataException("GuidedLiveCapture 无线三轴硬件校准姿势索引必须严格为 1..15 且保持采集顺序。");
            }
            if (!string.Equals(sourceEvidenceKind, "guided-accepted-raw-v1", StringComparison.Ordinal))
                throw new InvalidDataException($"GuidedLiveCapture SourceEvidenceKind 不受支持：{sourceEvidenceKind}。");
        }
        else if (calibrationAuthorityId is not null)
        {
            throw new InvalidDataException("非 GuidedLiveCapture 无线三轴硬件校准不得携带 CalibrationAuthorityId。");
        }
        else if (origin == WirelessHardwareCalibrationOrigin.ExternalPoseMeans &&
                 !string.Equals(sourceEvidenceKind, "external-pose-means-v1", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"ExternalPoseMeans SourceEvidenceKind 不受支持：{sourceEvidenceKind}。");
        }

        if (string.IsNullOrWhiteSpace(sourceEvidenceKind) || sourceEvidenceKind.Length > 128)
            throw new InvalidDataException("无线三轴硬件校准 SourceEvidenceKind 无效。");

        ValidatePoseEvidence(poses);
    }
    private static void ValidatePoseEvidenceReproducesCalibration(WirelessAccelCalibration calibration)
    {
        WirelessAccelCalibration replay = WirelessAccelCalibrationFitter.FitAndValidate(
            calibration.PoseMeans,
            calibration.SourceCaptureSha256,
            calibration.CalibratedAt);

        if (!string.Equals(replay.Fingerprint, calibration.Fingerprint, StringComparison.Ordinal) ||
            replay.AcceptedPoseCount != calibration.AcceptedPoseCount ||
            !NearlyEqual(replay.FitRmsG, calibration.FitRmsG) ||
            !NearlyEqual(replay.FitMaximumErrorG, calibration.FitMaximumErrorG) ||
            !NearlyEqual(replay.CrossValidationMaximumErrorG, calibration.CrossValidationMaximumErrorG) ||
            !NearlyEqual(replay.CoverageMinimumAxisSpan, calibration.CoverageMinimumAxisSpan) ||
            !NearlyEqual(replay.RepeatPoseAngleDifferenceDegrees, calibration.RepeatPoseAngleDifferenceDegrees))
        {
            throw new InvalidDataException(
                "无线三轴硬件校准 schema2 的 PoseMeans 无法复现持久化尺子/质量指标；拒绝把不一致的完整校准事实加载为 authority。");
        }
    }

    private static bool NearlyEqual(double left, double right) =>
        Math.Abs(left - right) <= 1e-12;

    private string Serialize(string identity, WirelessAccelCalibration calibration)
    {
        ValidateCurrentSchemaMetadata(
            calibration.Origin,
            calibration.CalibrationAuthorityId,
            calibration.AcceptedPoseCount,
            calibration.PoseMeans,
            calibration.SourceEvidenceKind);
        ValidatePoseEvidenceReproducesCalibration(calibration);
        var stored = new StoredWirelessAccelCalibrationV2
        {
            SchemaVersion = CurrentSchemaVersion,
            Model = WirelessAccelCalibration.Model,
            DeviceIdentity = identity,
            CalibrationFingerprint = calibration.Fingerprint,
            OffsetX = calibration.OffsetX,
            OffsetY = calibration.OffsetY,
            OffsetZ = calibration.OffsetZ,
            CountsPerG = calibration.CountsPerG,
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
            SourceEvidenceKind = calibration.SourceEvidenceKind
        };
        return JsonSerializer.Serialize(stored, _jsonOptions);
    }

    internal static void ValidateCalibration(WirelessAccelCalibration calibration)
    {
        if (!double.IsFinite(calibration.OffsetX) ||
            !double.IsFinite(calibration.OffsetY) ||
            !double.IsFinite(calibration.OffsetZ) ||
            Math.Abs(calibration.OffsetX) > short.MaxValue ||
            Math.Abs(calibration.OffsetY) > short.MaxValue ||
            Math.Abs(calibration.OffsetZ) > short.MaxValue)
        {
            throw new InvalidDataException("无线三轴硬件校准 Offset 无效。");
        }
        if (!double.IsFinite(calibration.CountsPerG) || calibration.CountsPerG < 1024.0 || calibration.CountsPerG > 32767.0)
        {
            throw new InvalidDataException($"无线三轴硬件校准 CountsPerG 无效：{calibration.CountsPerG}。");
        }
        if (!double.IsFinite(calibration.FitRmsG) || calibration.FitRmsG < 0.0 || calibration.FitRmsG > 0.01)
        {
            throw new InvalidDataException($"无线三轴硬件校准 FitRmsG 未通过质量门：{calibration.FitRmsG}。");
        }
        if (!double.IsFinite(calibration.FitMaximumErrorG) || calibration.FitMaximumErrorG < 0.0 || calibration.FitMaximumErrorG > 0.02)
        {
            throw new InvalidDataException($"无线三轴硬件校准 FitMaximumErrorG 未通过质量门：{calibration.FitMaximumErrorG}。");
        }
        if (!double.IsFinite(calibration.CrossValidationMaximumErrorG) || calibration.CrossValidationMaximumErrorG < 0.0 || calibration.CrossValidationMaximumErrorG > 0.02)
        {
            throw new InvalidDataException($"无线三轴硬件校准 CrossValidationMaximumErrorG 未通过质量门：{calibration.CrossValidationMaximumErrorG}。");
        }
        if (!double.IsFinite(calibration.CoverageMinimumAxisSpan) ||
            calibration.CoverageMinimumAxisSpan < 1.20 ||
            calibration.CoverageMinimumAxisSpan > 2.05)
        {
            throw new InvalidDataException(
                $"无线三轴硬件校准空间覆盖不足或无效：MinimumAxisSpan={calibration.CoverageMinimumAxisSpan}。");
        }
        if (calibration.AcceptedPoseCount < WirelessAccelCalibrationFitter.MinimumPoseCount || calibration.AcceptedPoseCount > 64)
        {
            throw new InvalidDataException($"无线三轴硬件校准 AcceptedPoseCount 无效：{calibration.AcceptedPoseCount}。");
        }
        if (!double.IsFinite(calibration.RepeatPoseAngleDifferenceDegrees) ||
            calibration.RepeatPoseAngleDifferenceDegrees < 0.0 ||
            calibration.RepeatPoseAngleDifferenceDegrees > 0.5)
        {
            throw new InvalidDataException(
                $"无线三轴硬件校准重复姿势复验未通过：{calibration.RepeatPoseAngleDifferenceDegrees}°。");
        }
        if (!Enum.IsDefined(calibration.Origin))
        {
            throw new InvalidDataException($"无线三轴硬件校准 Origin 无效：{calibration.Origin}。");
        }
        if (calibration.Origin == WirelessHardwareCalibrationOrigin.GuidedLiveCapture &&
            (calibration.CalibrationAuthorityId is null || calibration.CalibrationAuthorityId == Guid.Empty))
        {
            throw new InvalidDataException("产品级无线三轴硬件校准缺少有效 AuthorityId。");
        }
        if (calibration.Origin != WirelessHardwareCalibrationOrigin.GuidedLiveCapture &&
            calibration.CalibrationAuthorityId is not null)
        {
            throw new InvalidDataException("非 GuidedLiveCapture 无线三轴硬件校准不得携带 AuthorityId。");
        }
        if (string.IsNullOrWhiteSpace(calibration.SourceCaptureSha256) ||
            calibration.SourceCaptureSha256.Length != 64 ||
            !calibration.SourceCaptureSha256.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException("无线三轴硬件校准 SourceCaptureSha256 无效。");
        }
    }

    private static string NormalizeDeviceIdentity(string deviceIdentity)
    {
        if (string.IsNullOrWhiteSpace(deviceIdentity))
        {
            throw new InvalidOperationException("无线三轴硬件校准设备身份为空。");
        }
        string normalized = deviceIdentity.Trim().ToUpperInvariant();
        if (normalized.Length > 1024)
        {
            throw new InvalidOperationException("无线三轴硬件校准设备身份过长。");
        }
        return normalized;
    }

    private bool IsTrusted(string path)
    {
        lock (_gate)
        {
            return _trustedPaths.Contains(path);
        }
    }

    private void MarkTrusted(string path)
    {
        lock (_gate)
        {
            _trustedPaths.Add(path);
        }
    }

    private void BlockWrites(string path)
    {
        lock (_gate)
        {
            _writeBlockedPaths.Add(path);
        }
    }

    private void ThrowIfWriteBlocked(string path)
    {
        lock (_gate)
        {
            if (_writeBlockedPaths.Contains(path))
            {
                throw new IOException("无线三轴硬件校准处于只读保护状态；当前会话禁止覆盖：" + path);
            }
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

    private class StoredWirelessAccelCalibrationV1
    {
        public int SchemaVersion { get; set; }
        public string Model { get; set; } = string.Empty;
        public string DeviceIdentity { get; set; } = string.Empty;
        public string CalibrationFingerprint { get; set; } = string.Empty;
        public double OffsetX { get; set; }
        public double OffsetY { get; set; }
        public double OffsetZ { get; set; }
        public double CountsPerG { get; set; }
        public double FitRmsG { get; set; }
        public double FitMaximumErrorG { get; set; }
        public double CrossValidationMaximumErrorG { get; set; }
        public double CoverageMinimumAxisSpan { get; set; }
        public int AcceptedPoseCount { get; set; }
        public double RepeatPoseAngleDifferenceDegrees { get; set; }
        public string SourceCaptureSha256 { get; set; } = string.Empty;
        public DateTimeOffset CalibratedAt { get; set; }
    }

    private sealed class StoredWirelessAccelCalibrationV2 : StoredWirelessAccelCalibrationV1
    {
        public WirelessHardwareCalibrationOrigin Origin { get; set; }
        public Guid? CalibrationAuthorityId { get; set; }
        public WirelessAccelCalibrationPoseMean[]? PoseMeans { get; set; }
        public string SourceEvidenceKind { get; set; } = string.Empty;
    }
}
