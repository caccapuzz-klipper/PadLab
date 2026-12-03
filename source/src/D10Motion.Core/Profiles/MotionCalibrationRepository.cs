// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using D10Motion.Core.Infrastructure;
using D10Motion.Core.P0U;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.Profiles;

internal readonly record struct PreviousLocalCalibrationCandidateSet(
    PersistedPathPresence CanonicalPresence,
    IReadOnlyList<string> Paths);

internal static class PreviousLocalCalibrationCandidates
{
    internal static PreviousLocalCalibrationCandidateSet Enumerate(string canonicalPath)
    {
        PersistedPathProbe canonicalProbe = SafeJsonFile.ProbePath(canonicalPath);
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            throw new IOException("Unable to determine previous Local canonical state: " + canonicalPath, canonicalProbe.Error);
        }

        var paths = new List<string>();
        if (canonicalProbe.Presence == PersistedPathPresence.Present)
        {
            paths.Add(canonicalPath);
        }
        paths.AddRange(SafeJsonFile.EnumerateStagingCandidates(canonicalPath));

        string previousGoodPath = SafeJsonFile.GetPreviousGoodPath(canonicalPath);
        PersistedPathProbe previousGoodProbe = SafeJsonFile.ProbePath(previousGoodPath);
        if (previousGoodProbe.Presence == PersistedPathPresence.Unknown)
        {
            throw new IOException("Unable to determine previous Local previous-good state: " + previousGoodPath, previousGoodProbe.Error);
        }
        if (previousGoodProbe.Presence == PersistedPathPresence.Present)
        {
            paths.Add(previousGoodPath);
        }

        return new PreviousLocalCalibrationCandidateSet(canonicalProbe.Presence, paths);
    }
}


internal enum WirelessS4CalibrationLoadState
{
    Absent,
    Loaded,
    Blocked
}

internal readonly record struct WirelessS4Calibration(
    CalibrationResult LegacyCalibration,
    ThreeDimensionalCenterCalibration ThreeDimensionalCalibration);

internal readonly record struct WirelessS4CalibrationLoadResult(
    WirelessS4CalibrationLoadState State,
    WirelessS4Calibration? Calibration,
    string? Error)
{
    internal static WirelessS4CalibrationLoadResult Absent() =>
        new(WirelessS4CalibrationLoadState.Absent, null, null);

    internal static WirelessS4CalibrationLoadResult Loaded(WirelessS4Calibration calibration) =>
        new(WirelessS4CalibrationLoadState.Loaded, calibration, null);

    internal static WirelessS4CalibrationLoadResult Blocked(string error) =>
        new(WirelessS4CalibrationLoadState.Blocked, null, error);
}

internal enum WiredS4CalibrationLoadState
{
    Absent,
    Loaded,
    Blocked
}

internal readonly record struct WiredS4Calibration(
    CalibrationResult LegacyCalibration,
    ThreeDimensionalCenterCalibration ThreeDimensionalCalibration);

internal readonly record struct WiredS4CalibrationLoadResult(
    WiredS4CalibrationLoadState State,
    WiredS4Calibration? Calibration,
    string? Error)
{
    internal static WiredS4CalibrationLoadResult Absent() =>
        new(WiredS4CalibrationLoadState.Absent, null, null);

    internal static WiredS4CalibrationLoadResult Loaded(WiredS4Calibration calibration) =>
        new(WiredS4CalibrationLoadState.Loaded, calibration, null);

    internal static WiredS4CalibrationLoadResult Blocked(string error) =>
        new(WiredS4CalibrationLoadState.Blocked, null, error);
}

/// <summary>
/// Persists stationary motion calibration per Windows device/receiver identity and transport.
/// V2 remains legacy compatibility evidence only. Current wireless and wired S4 full-center
/// authorities use independent LocalAppData v3 records bound to the existing device identity
/// and the active transport-specific hardware-ruler authority. Legacy transport-only files are
/// never overwritten or auto-trusted because they cannot prove the current calibration scope.
/// </summary>
internal sealed class MotionCalibrationRepository
{
    private const int CurrentSchemaVersion = 2;
    private const int WirelessS4SchemaVersion = 3;
    private const int WiredS4SchemaVersion = 3;
    private const string WirelessS4CalibrationModel = "wireless-s4-full-center-s42-rev4-v1";
    private const string WiredS4CalibrationModel = "wired-s4-full-center-s42-pa3-v1";
    private const long MaximumCalibrationBytes = 64 * 1024;
    private readonly LogService? _log;
    private readonly string? _previousV5RootDirectory;
    private readonly string? _previousV5S4RootDirectory;
    private readonly string? _previousLocalRootDirectory;
    private readonly string? _previousLocalS4RootDirectory;
    private readonly object _writeBlockGate = new();
    private readonly HashSet<string> _writeBlockedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _trustedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    // Production calls this with only LogService. Tests may additionally supply one isolated root;
    // keeping a single constructor preserves the existing Gate-supervised constructor authority.
    internal MotionCalibrationRepository(LogService? log, string? rootDirectoryOverride = null)
    {
        _log = log;
        if (string.IsNullOrWhiteSpace(rootDirectoryOverride))
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            RootDirectory = Path.Combine(D10Motion.Protocol.Ipc.D10DeviceScope.DataRoot, "calibration", "v2");
            WirelessS4RootDirectory = Path.Combine(D10Motion.Protocol.Ipc.D10DeviceScope.DataRoot, "calibration", "v3");
            WiredS4RootDirectory = WirelessS4RootDirectory;
            _previousV5RootDirectory = Path.Combine(localAppData, "PadLab", "V5", "calibration", "v2");
            _previousV5S4RootDirectory = Path.Combine(localAppData, "PadLab", "V5", "calibration", "v3");
            _previousLocalRootDirectory = Path.Combine(localAppData, "D10MotionControl", "calibration", "v2");
            _previousLocalS4RootDirectory = Path.Combine(localAppData, "D10MotionControl", "calibration", "v3");
            LegacyRootDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "D10MotionControl",
                "calibration");
        }
        else
        {
            string testRoot = Path.GetFullPath(rootDirectoryOverride);
            RootDirectory = Path.Combine(testRoot, "v2");
            WirelessS4RootDirectory = Path.Combine(testRoot, "v3");
            WiredS4RootDirectory = WirelessS4RootDirectory;
            _previousV5RootDirectory = null;
            _previousV5S4RootDirectory = null;
            _previousLocalRootDirectory = null;
            _previousLocalS4RootDirectory = null;
            LegacyRootDirectory = Path.Combine(testRoot, "legacy");
        }

        LegacyWiredPath = Path.Combine(LegacyRootDirectory, "Wired.json");
        LegacyWirelessPath = Path.Combine(LegacyRootDirectory, "Wireless.json");
    }

    internal string RootDirectory { get; }
    internal string WirelessS4RootDirectory { get; }
    internal string WiredS4RootDirectory { get; }
    internal string LegacyRootDirectory { get; }
    internal string LegacyWiredPath { get; }
    internal string LegacyWirelessPath { get; }

    internal string GetScopeToken(D10DeviceKind deviceKind, string deviceIdentity, MotionProfile profile) =>
        GetScopeTokenCore(deviceKind, deviceIdentity, profile, wirelessAccelCalibration: null);

    internal string GetScopeTokenWithHardwareCalibration(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration) =>
        GetScopeTokenCore(deviceKind, deviceIdentity, profile, wirelessAccelCalibration);

    private static string GetScopeTokenCore(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildProfileFingerprintCore(deviceKind, profile, wirelessAccelCalibration);
        return $"{GetTransportToken(deviceKind)}|{identity}|{fingerprint}";
    }

    internal bool TryLoad(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        out CalibrationResult calibration) =>
        TryLoadCore(deviceKind, deviceIdentity, profile, wirelessAccelCalibration: null, out calibration);

    internal bool TryLoadWithHardwareCalibration(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration,
        out CalibrationResult calibration) =>
        TryLoadCore(deviceKind, deviceIdentity, profile, wirelessAccelCalibration, out calibration);

    private bool TryLoadCore(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration,
        out CalibrationResult calibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildProfileFingerprintCore(deviceKind, profile, wirelessAccelCalibration);
        string path = GetPath(deviceKind, identity, fingerprint);
        calibration = default;

        PersistedPathProbe canonicalProbe = SafeJsonFile.ProbePath(path);
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            BlockWrites(path);
            TryLogError(
                $"Unable to determine whether the {GetBranchName(deviceKind)} device-level motion-calibration canonical exists; this scope is now read-only to avoid treating temporarily unavailable data as absent.",
                canonicalProbe.Error);
            return false;
        }
        if (canonicalProbe.Presence == PersistedPathPresence.ConfirmedAbsent)
        {
            if (TryRecoverCalibration(path, deviceKind, identity, fingerprint, out calibration))
            {
                return true;
            }
            if (TryMigratePreviousLocalCalibration(path, deviceKind, identity, fingerprint, out calibration, out bool migrationBlocked))
            {
                return true;
            }
            if (migrationBlocked)
            {
                return false;
            }
            LogLegacyCalibrationIfPresent(deviceKind);
            return false;
        }

        try
        {
            string json = SafeJsonFile.ReadAllTextBounded(path, MaximumCalibrationBytes);
            int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
            if (schemaVersion > CurrentSchemaVersion)
            {
                BlockWrites(path);
                TryLogError(
                    $"Detected future motion-calibration Schema {schemaVersion}; this version supports only Schema {CurrentSchemaVersion}." +
                    " The device calibration file is now read-only to prevent this version from overwriting newer calibration data.",
                    null);
                return false;
            }
            if (schemaVersion != CurrentSchemaVersion)
            {
                throw new InvalidDataException($"不支持的六轴校准 SchemaVersion：{schemaVersion}。");
            }

            StoredMotionCalibration stored;
            try
            {
                stored = JsonSerializer.Deserialize<StoredMotionCalibration>(json, _jsonOptions)
                    ?? throw new InvalidDataException("校准文件为空。");
            }
            catch (JsonException ex)
            {
                throw new CurrentSchemaIncompatibleException(
                    "六轴校准 JSON/Schema header 有效，但当前 Schema 的字段形状无法由本版本完整理解；为避免降级覆盖，必须只读处理。",
                    ex);
            }
            ValidateStored(stored, deviceKind, identity);

            if (!string.Equals(stored.ProfileFingerprint, fingerprint, StringComparison.Ordinal))
            {
                TryLogInfo(
                    $"Saved {GetBranchName(deviceKind)} motion calibration belongs to a different accelerometer-calibration fingerprint; " +
                    "it will not be reused and recalibration is required. The old file is preserved unchanged.");
                return false;
            }

            calibration = new CalibrationResult(
                stored.CenterAngleDegrees,
                stored.GyroBiasGz,
                stored.SampleCount);
            MarkTrusted(path);
            TryLogInfo(
                $"Loaded {GetBranchName(deviceKind)} device-level motion calibration: Device={identity}, " +
                $"Center={calibration.CenterAngleDegrees:F3}°, GZ Bias={calibration.GyroBiasGz:F3}, Samples={calibration.SampleCount}.");
            return true;
        }
        catch (CurrentSchemaIncompatibleException ex)
        {
            BlockWrites(path);
            TryLogError($"{GetBranchName(deviceKind)} device-level motion calibration current-schema is incompatible with this version; the original file is preserved and made read-only.", ex);
            return false;
        }
        catch (JsonFileTooLargeException ex)
        {
            BlockWrites(path);
            TryLogError($"Reading {GetBranchName(deviceKind)} device-level motion calibration found a file exceeding the safe size budget; the original file is preserved and made read-only.", ex);
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            BlockWrites(path);
            TryLogError($"Permission error while reading {GetBranchName(deviceKind)} device-level motion calibration; the file is now read-only.", ex);
            return false;
        }
        catch (IOException ex)
        {
            BlockWrites(path);
            TryLogError($"I/O error while reading {GetBranchName(deviceKind)} device-level motion calibration; the file is now read-only.", ex);
            return false;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
        {
            string evidence;
            try
            {
                evidence = SafeJsonFile.CopyEvidence(path, "invalid");
            }
            catch (Exception backupEx)
            {
                BlockWrites(path);
                TryLogError(
                    $"{GetBranchName(deviceKind)} device-level motion calibration is invalid and an evidence copy could not be created; the file is now read-only.",
                    backupEx);
                return false;
            }

            TryLogError(
                $"{GetBranchName(deviceKind)} device-level motion calibration is invalid; the original file was preserved and an evidence copy was created: {evidence}.",
                ex);
            if (TryRecoverCalibration(path, deviceKind, identity, fingerprint, out calibration))
            {
                TryLogInfo("Restored the current calibration scope from validated previous-good/staging.");
                return true;
            }
            TryLogInfo("No verifiable recovery copy exists for the current calibration scope; treating it as having no valid calibration.");
            return false;
        }
    }


    internal string GetWirelessS4ScopeToken(
        string deviceIdentity,
        WirelessAccelCalibration? wirelessAccelCalibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildWirelessS4Fingerprint(wirelessAccelCalibration);
        return $"Wireless|{identity}|{fingerprint}";
    }

    internal string GetWirelessS4Path(
        string deviceIdentity,
        WirelessAccelCalibration? wirelessAccelCalibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildWirelessS4Fingerprint(wirelessAccelCalibration);
        string scopeMaterial = $"Wireless|{identity}|{fingerprint}";
        string scopeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scopeMaterial)));
        return Path.Combine(WirelessS4RootDirectory, $"Wireless_{scopeHash}.json");
    }

    internal WirelessS4CalibrationLoadResult LoadWirelessS4(
        string deviceIdentity,
        WirelessAccelCalibration? wirelessAccelCalibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildWirelessS4Fingerprint(wirelessAccelCalibration);
        string path = GetWirelessS4Path(identity, wirelessAccelCalibration);
        PersistedPathProbe canonicalProbe = SafeJsonFile.ProbePath(path);
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            BlockWrites(path);
            string message = "无法确认2.4G S4完整中心校准 canonical 是否存在；当前 scope 已进入只读保护。";
            TryLogError(message, canonicalProbe.Error);
            return WirelessS4CalibrationLoadResult.Blocked(message);
        }

        if (canonicalProbe.Presence == PersistedPathPresence.ConfirmedAbsent)
        {
            WirelessS4CalibrationLoadResult recovered = TryRecoverWirelessS4(path, identity, fingerprint);
            if (recovered.State != WirelessS4CalibrationLoadState.Absent)
            {
                return recovered;
            }
            return TryMigratePreviousLocalWirelessS4(path, identity, fingerprint);
        }

        try
        {
            string json = SafeJsonFile.ReadAllTextBounded(path, MaximumCalibrationBytes);
            WirelessS4Calibration calibration = DeserializeAndValidateWirelessS4(json, identity, fingerprint);
            MarkTrusted(path);
            TryLogInfo(
                $"Loaded 2.4G S4 complete center calibration: Device={identity}, Fingerprint={fingerprint}, " +
                $"Center={calibration.LegacyCalibration.CenterAngleDegrees:F3}°, Samples={calibration.LegacyCalibration.SampleCount}.");
            return WirelessS4CalibrationLoadResult.Loaded(calibration);
        }
        catch (CurrentSchemaIncompatibleException ex)
        {
            BlockWrites(path);
            string message = "2.4G S4完整中心校准 current/future schema 与本版本不兼容；原文件保持不变并进入只读保护。";
            TryLogError(message, ex);
            return WirelessS4CalibrationLoadResult.Blocked(message);
        }
        catch (JsonFileTooLargeException ex)
        {
            BlockWrites(path);
            string message = "2.4G S4完整中心校准超过安全大小预算；原文件保持不变并进入只读保护。";
            TryLogError(message, ex);
            return WirelessS4CalibrationLoadResult.Blocked(message);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            BlockWrites(path);
            string message = "读取2.4G S4完整中心校准发生权限/I/O错误；禁止把现有证据误判为首次校准。";
            TryLogError(message, ex);
            return WirelessS4CalibrationLoadResult.Blocked(message);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
        {
            try
            {
                string evidence = SafeJsonFile.CopyEvidence(path, "invalid");
                TryLogError($"2.4G S4 complete center calibration is invalid; evidence copy preserved: {evidence}.", ex);
            }
            catch (Exception backupEx)
            {
                BlockWrites(path);
                string message = "2.4G S4完整中心校准无效且无法创建证据副本；当前 scope 已进入只读保护。";
                TryLogError(message, backupEx);
                return WirelessS4CalibrationLoadResult.Blocked(message);
            }

            WirelessS4CalibrationLoadResult recovered = TryRecoverWirelessS4(path, identity, fingerprint);
            if (recovered.State == WirelessS4CalibrationLoadState.Loaded)
            {
                return recovered;
            }

            BlockWrites(path);
            string failure = recovered.Error ?? "2.4G S4完整中心校准无效且没有可验证恢复副本；禁止覆盖现有证据。";
            return WirelessS4CalibrationLoadResult.Blocked(failure);
        }
    }

    internal void ReplaceWirelessS4(
        string deviceIdentity,
        WirelessAccelCalibration? wirelessAccelCalibration,
        CalibrationResult legacyCalibration,
        ThreeDimensionalCenterCalibration threeDimensionalCalibration)
    {
        var calibration = new WirelessS4Calibration(legacyCalibration, threeDimensionalCalibration);
        ValidateWirelessS4Calibration(calibration);
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildWirelessS4Fingerprint(wirelessAccelCalibration);
        string path = GetWirelessS4Path(identity, wirelessAccelCalibration);
        ThrowIfWriteBlocked(path);
        string json = SerializeWirelessS4(identity, fingerprint, calibration);
        SafeJsonFile.WriteAtomic(path, json, preservePreviousGood: IsTrusted(path));
        MarkTrusted(path);
        TryLogInfo($"Atomically replaced 2.4G S4 complete center calibration: {path}");
    }

    internal void RestoreWirelessS4(
        string deviceIdentity,
        WirelessAccelCalibration? wirelessAccelCalibration,
        WirelessS4Calibration? calibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildWirelessS4Fingerprint(wirelessAccelCalibration);
        string path = GetWirelessS4Path(identity, wirelessAccelCalibration);
        ThrowIfWriteBlocked(path);
        if (calibration.HasValue)
        {
            ValidateWirelessS4Calibration(calibration.Value);
            string json = SerializeWirelessS4(identity, fingerprint, calibration.Value);
            SafeJsonFile.WriteAtomic(path, json, preservePreviousGood: false);
            MarkTrusted(path);
            TryLogInfo($"Restored the pre-transaction 2.4G S4 complete center calibration: Device={identity}, Fingerprint={fingerprint}.");
            return;
        }

        PersistedPathProbe probe = SafeJsonFile.ProbePath(path);
        if (probe.Presence == PersistedPathPresence.Unknown)
        {
            BlockWrites(path);
            throw new IOException("无法确认2.4G S4完整中心校准 scope 是否存在；禁止把事务前状态判定为空：" + path, probe.Error);
        }
        if (probe.Presence == PersistedPathPresence.Present)
        {
            File.Delete(path);
            MarkUntrusted(path);
        }
        TryLogInfo($"Restored 2.4G S4 complete center calibration to the empty state: Device={identity}.");
    }

    private WirelessS4CalibrationLoadResult TryRecoverWirelessS4(
        string canonicalPath,
        string identity,
        string fingerprint)
    {
        IEnumerable<string> stagingCandidates;
        try
        {
            stagingCandidates = SafeJsonFile.EnumerateStagingCandidates(canonicalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            BlockWrites(canonicalPath);
            string message = "无法确认2.4G S4完整中心校准 staging 状态；禁止创建替代 canonical。";
            TryLogError(message, ex);
            return WirelessS4CalibrationLoadResult.Blocked(message);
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
                string message = $"无法确认2.4G S4完整中心校准恢复候选状态：{candidatePath}。";
                TryLogError(message, probe.Error);
                return WirelessS4CalibrationLoadResult.Blocked(message);
            }

            sawExistingCandidate = true;
            try
            {
                string json = SafeJsonFile.ReadAllTextBounded(candidatePath, MaximumCalibrationBytes);
                WirelessS4Calibration calibration = DeserializeAndValidateWirelessS4(json, identity, fingerprint);
                SafeJsonFile.WriteAtomic(canonicalPath, json, preservePreviousGood: false);
                MarkTrusted(canonicalPath);
                if (candidatePath.Contains(".tmp.", StringComparison.OrdinalIgnoreCase))
                {
                    SafeJsonFile.BestEffortDelete(candidatePath);
                }
                TryLogInfo($"Restored 2.4G S4 complete center calibration from validated staging/previous-good: {candidatePath}");
                return WirelessS4CalibrationLoadResult.Loaded(calibration);
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                BlockWrites(canonicalPath);
                string message = $"2.4G S4完整中心校准恢复候选属于未来/不兼容 Schema：{candidatePath}。";
                TryLogError(message, ex);
                return WirelessS4CalibrationLoadResult.Blocked(message);
            }
            catch (JsonFileTooLargeException ex)
            {
                BlockWrites(canonicalPath);
                string message = $"2.4G S4完整中心校准恢复候选超过安全大小预算：{candidatePath}。";
                TryLogError(message, ex);
                return WirelessS4CalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                BlockWrites(canonicalPath);
                string message = $"2.4G S4完整中心校准恢复候选暂时无法读取：{candidatePath}。";
                TryLogError(message, ex);
                return WirelessS4CalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError($"Ignoring confirmed corrupt/mismatched 2.4G S4 complete-center recovery candidate: {candidatePath}", ex);
            }
        }

        if (sawExistingCandidate)
        {
            string message = "2.4G S4完整中心校准 canonical 缺失/无效，且存在恢复证据但没有一个能够验证；禁止把该 scope 误判为首次校准。";
            BlockWrites(canonicalPath);
            TryLogError(message, null);
            return WirelessS4CalibrationLoadResult.Blocked(message);
        }

        return WirelessS4CalibrationLoadResult.Absent();
    }

    private WirelessS4Calibration DeserializeAndValidateWirelessS4(
        string json,
        string identity,
        string fingerprint)
    {
        int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
        if (schemaVersion > WirelessS4SchemaVersion)
        {
            throw new CurrentSchemaIncompatibleException(
                $"检测到未来2.4G S4完整中心校准 Schema {schemaVersion}；当前仅支持 {WirelessS4SchemaVersion}。");
        }
        if (schemaVersion != WirelessS4SchemaVersion)
        {
            throw new InvalidDataException($"不支持的2.4G S4完整中心校准 SchemaVersion：{schemaVersion}。");
        }

        StoredWirelessS4Calibration stored;
        try
        {
            stored = JsonSerializer.Deserialize<StoredWirelessS4Calibration>(json, _jsonOptions)
                ?? throw new InvalidDataException("2.4G S4完整中心校准文件为空。");
        }
        catch (JsonException ex)
        {
            throw new CurrentSchemaIncompatibleException(
                "2.4G S4完整中心校准 JSON/当前 Schema 字段形状无法由本版本完整理解。",
                ex);
        }

        if (stored.SchemaVersion != WirelessS4SchemaVersion)
        {
            throw new InvalidDataException($"不支持的2.4G S4完整中心校准 SchemaVersion：{stored.SchemaVersion}。");
        }
        if (!string.Equals(stored.Transport, "Wireless", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"2.4G S4完整中心校准 Transport 无效：{stored.Transport}。");
        }
        if (!string.Equals(stored.DeviceIdentity, identity, StringComparison.Ordinal))
        {
            throw new InvalidDataException("2.4G S4完整中心校准中的设备身份与当前设备不匹配。");
        }
        if (!string.Equals(stored.ProfileFingerprint, fingerprint, StringComparison.Ordinal))
        {
            throw new InvalidDataException("2.4G S4完整中心校准中的硬件尺子指纹与当前 scope 不匹配。");
        }

        var calibration = new WirelessS4Calibration(
            new CalibrationResult(
                stored.CenterAngleDegrees,
                stored.GyroBiasGz,
                stored.SampleCount),
            new ThreeDimensionalCenterCalibration(
                stored.GyroBiasGx,
                stored.GyroBiasGy,
                stored.GyroBiasGz,
                stored.ReferenceAccelXG,
                stored.ReferenceAccelYG,
                stored.ReferenceAccelZG,
                stored.SampleCount));
        ValidateWirelessS4Calibration(calibration);
        return calibration;
    }

    private string SerializeWirelessS4(
        string identity,
        string fingerprint,
        WirelessS4Calibration calibration)
    {
        var stored = new StoredWirelessS4Calibration
        {
            SchemaVersion = WirelessS4SchemaVersion,
            Transport = "Wireless",
            DeviceIdentity = identity,
            ProfileFingerprint = fingerprint,
            CenterAngleDegrees = calibration.LegacyCalibration.CenterAngleDegrees,
            GyroBiasGx = calibration.ThreeDimensionalCalibration.GyroBiasGx,
            GyroBiasGy = calibration.ThreeDimensionalCalibration.GyroBiasGy,
            GyroBiasGz = calibration.LegacyCalibration.GyroBiasGz,
            ReferenceAccelXG = calibration.ThreeDimensionalCalibration.ReferenceAccelXG,
            ReferenceAccelYG = calibration.ThreeDimensionalCalibration.ReferenceAccelYG,
            ReferenceAccelZG = calibration.ThreeDimensionalCalibration.ReferenceAccelZG,
            SampleCount = calibration.LegacyCalibration.SampleCount,
            CalibratedAt = DateTimeOffset.Now
        };
        return JsonSerializer.Serialize(stored, _jsonOptions);
    }

    internal string GetWiredS4ScopeToken(
        string deviceIdentity,
        WiredAccelCalibration? wiredAccelCalibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildWiredS4Fingerprint(wiredAccelCalibration);
        return $"Wired|{identity}|{fingerprint}";
    }

    internal string GetWiredS4Path(
        string deviceIdentity,
        WiredAccelCalibration? wiredAccelCalibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildWiredS4Fingerprint(wiredAccelCalibration);
        string scopeMaterial = $"Wired|{identity}|{fingerprint}";
        string scopeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scopeMaterial)));
        return Path.Combine(WiredS4RootDirectory, $"Wired_{scopeHash}.json");
    }

    internal WiredS4CalibrationLoadResult LoadWiredS4(
        string deviceIdentity,
        WiredAccelCalibration? wiredAccelCalibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildWiredS4Fingerprint(wiredAccelCalibration);
        string path = GetWiredS4Path(identity, wiredAccelCalibration);
        PersistedPathProbe canonicalProbe = SafeJsonFile.ProbePath(path);
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            BlockWrites(path);
            string message = "无法确认有线 S4完整中心校准 canonical 是否存在；当前 scope 已进入只读保护。";
            TryLogError(message, canonicalProbe.Error);
            return WiredS4CalibrationLoadResult.Blocked(message);
        }

        if (canonicalProbe.Presence == PersistedPathPresence.ConfirmedAbsent)
        {
            WiredS4CalibrationLoadResult recovered = TryRecoverWiredS4(path, identity, fingerprint);
            if (recovered.State != WiredS4CalibrationLoadState.Absent)
            {
                return recovered;
            }
            return TryMigratePreviousLocalWiredS4(path, identity, fingerprint);
        }

        try
        {
            string json = SafeJsonFile.ReadAllTextBounded(path, MaximumCalibrationBytes);
            WiredS4Calibration calibration = DeserializeAndValidateWiredS4(json, identity, fingerprint);
            MarkTrusted(path);
            TryLogInfo(
                $"Loaded wired S4 complete center calibration: Device={identity}, Fingerprint={fingerprint}, " +
                $"Center={calibration.LegacyCalibration.CenterAngleDegrees:F3}°，Samples={calibration.LegacyCalibration.SampleCount}。");
            return WiredS4CalibrationLoadResult.Loaded(calibration);
        }
        catch (CurrentSchemaIncompatibleException ex)
        {
            BlockWrites(path);
            string message = "有线 S4完整中心校准 current/future schema 与本版本不兼容；原文件保持不变并进入只读保护。";
            TryLogError(message, ex);
            return WiredS4CalibrationLoadResult.Blocked(message);
        }
        catch (JsonFileTooLargeException ex)
        {
            BlockWrites(path);
            string message = "有线 S4完整中心校准超过安全大小预算；原文件保持不变并进入只读保护。";
            TryLogError(message, ex);
            return WiredS4CalibrationLoadResult.Blocked(message);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            BlockWrites(path);
            string message = "读取有线 S4完整中心校准发生权限/I/O错误；禁止把现有证据误判为首次校准。";
            TryLogError(message, ex);
            return WiredS4CalibrationLoadResult.Blocked(message);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
        {
            try
            {
                string evidence = SafeJsonFile.CopyEvidence(path, "invalid");
                TryLogError($"Wired S4 complete center calibration is invalid; evidence copy preserved: {evidence}.", ex);
            }
            catch (Exception backupEx)
            {
                BlockWrites(path);
                string message = "有线 S4完整中心校准无效且无法创建证据副本；当前 scope 已进入只读保护。";
                TryLogError(message, backupEx);
                return WiredS4CalibrationLoadResult.Blocked(message);
            }

            WiredS4CalibrationLoadResult recovered = TryRecoverWiredS4(path, identity, fingerprint);
            if (recovered.State == WiredS4CalibrationLoadState.Loaded)
            {
                return recovered;
            }

            BlockWrites(path);
            string failure = recovered.Error ?? "有线 S4完整中心校准无效且没有可验证恢复副本；禁止覆盖现有证据。";
            return WiredS4CalibrationLoadResult.Blocked(failure);
        }
    }

    internal void ReplaceWiredS4(
        string deviceIdentity,
        WiredAccelCalibration? wiredAccelCalibration,
        CalibrationResult legacyCalibration,
        ThreeDimensionalCenterCalibration threeDimensionalCalibration)
    {
        var calibration = new WiredS4Calibration(legacyCalibration, threeDimensionalCalibration);
        ValidateWiredS4Calibration(calibration);
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildWiredS4Fingerprint(wiredAccelCalibration);
        string path = GetWiredS4Path(identity, wiredAccelCalibration);
        ThrowIfWriteBlocked(path);
        string json = SerializeWiredS4(identity, fingerprint, calibration);
        SafeJsonFile.WriteAtomic(path, json, preservePreviousGood: IsTrusted(path));
        MarkTrusted(path);
        TryLogInfo($"Atomically replaced wired S4 complete center calibration: {path}");
    }

    internal void RestoreWiredS4(
        string deviceIdentity,
        WiredAccelCalibration? wiredAccelCalibration,
        WiredS4Calibration? calibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildWiredS4Fingerprint(wiredAccelCalibration);
        string path = GetWiredS4Path(identity, wiredAccelCalibration);
        ThrowIfWriteBlocked(path);
        if (calibration.HasValue)
        {
            ValidateWiredS4Calibration(calibration.Value);
            string json = SerializeWiredS4(identity, fingerprint, calibration.Value);
            SafeJsonFile.WriteAtomic(path, json, preservePreviousGood: false);
            MarkTrusted(path);
            TryLogInfo($"Restored the pre-transaction wired S4 complete center calibration: Device={identity}, Fingerprint={fingerprint}.");
            return;
        }

        PersistedPathProbe probe = SafeJsonFile.ProbePath(path);
        if (probe.Presence == PersistedPathPresence.Unknown)
        {
            BlockWrites(path);
            throw new IOException("无法确认有线 S4完整中心校准 scope 是否存在；禁止把事务前状态判定为空：" + path, probe.Error);
        }
        if (probe.Presence == PersistedPathPresence.Present)
        {
            File.Delete(path);
            MarkUntrusted(path);
        }
        TryLogInfo($"Restored wired S4 complete center calibration to the empty state: Device={identity}.");
    }

    private WiredS4CalibrationLoadResult TryRecoverWiredS4(
        string canonicalPath,
        string identity,
        string fingerprint)
    {
        IEnumerable<string> stagingCandidates;
        try
        {
            stagingCandidates = SafeJsonFile.EnumerateStagingCandidates(canonicalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            BlockWrites(canonicalPath);
            string message = "无法确认有线 S4完整中心校准 staging 状态；禁止创建替代 canonical。";
            TryLogError(message, ex);
            return WiredS4CalibrationLoadResult.Blocked(message);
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
                string message = $"无法确认有线 S4完整中心校准恢复候选状态：{candidatePath}。";
                TryLogError(message, probe.Error);
                return WiredS4CalibrationLoadResult.Blocked(message);
            }

            sawExistingCandidate = true;
            try
            {
                string json = SafeJsonFile.ReadAllTextBounded(candidatePath, MaximumCalibrationBytes);
                WiredS4Calibration calibration = DeserializeAndValidateWiredS4(json, identity, fingerprint);
                SafeJsonFile.WriteAtomic(canonicalPath, json, preservePreviousGood: false);
                MarkTrusted(canonicalPath);
                if (candidatePath.Contains(".tmp.", StringComparison.OrdinalIgnoreCase))
                {
                    SafeJsonFile.BestEffortDelete(candidatePath);
                }
                TryLogInfo($"Restored wired S4 complete center calibration from validated staging/previous-good: {candidatePath}");
                return WiredS4CalibrationLoadResult.Loaded(calibration);
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                BlockWrites(canonicalPath);
                string message = $"有线 S4完整中心校准恢复候选属于未来/不兼容 Schema：{candidatePath}。";
                TryLogError(message, ex);
                return WiredS4CalibrationLoadResult.Blocked(message);
            }
            catch (JsonFileTooLargeException ex)
            {
                BlockWrites(canonicalPath);
                string message = $"有线 S4完整中心校准恢复候选超过安全大小预算：{candidatePath}。";
                TryLogError(message, ex);
                return WiredS4CalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                BlockWrites(canonicalPath);
                string message = $"有线 S4完整中心校准恢复候选暂时无法读取：{candidatePath}。";
                TryLogError(message, ex);
                return WiredS4CalibrationLoadResult.Blocked(message);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError($"Ignoring confirmed corrupt/mismatched wired S4 complete-center recovery candidate: {candidatePath}", ex);
            }
        }

        if (sawExistingCandidate)
        {
            string message = "有线 S4完整中心校准 canonical 缺失/无效，且存在恢复证据但没有一个能够验证；禁止把该 scope 误判为首次校准。";
            BlockWrites(canonicalPath);
            TryLogError(message, null);
            return WiredS4CalibrationLoadResult.Blocked(message);
        }

        return WiredS4CalibrationLoadResult.Absent();
    }

    private WiredS4Calibration DeserializeAndValidateWiredS4(
        string json,
        string identity,
        string fingerprint)
    {
        int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
        if (schemaVersion > WiredS4SchemaVersion)
        {
            throw new CurrentSchemaIncompatibleException(
                $"检测到未来有线 S4完整中心校准 Schema {schemaVersion}；当前仅支持 {WiredS4SchemaVersion}。");
        }
        if (schemaVersion != WiredS4SchemaVersion)
        {
            throw new InvalidDataException($"不支持的有线 S4完整中心校准 SchemaVersion：{schemaVersion}。");
        }

        StoredWiredS4Calibration stored;
        try
        {
            stored = JsonSerializer.Deserialize<StoredWiredS4Calibration>(json, _jsonOptions)
                ?? throw new InvalidDataException("有线 S4完整中心校准文件为空。");
        }
        catch (JsonException ex)
        {
            throw new CurrentSchemaIncompatibleException(
                "有线 S4完整中心校准 JSON/当前 Schema 字段形状无法由本版本完整理解。",
                ex);
        }

        if (stored.SchemaVersion != WiredS4SchemaVersion)
        {
            throw new InvalidDataException($"不支持的有线 S4完整中心校准 SchemaVersion：{stored.SchemaVersion}。");
        }
        if (!string.Equals(stored.Transport, "Wired", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"有线 S4完整中心校准 Transport 无效：{stored.Transport}。");
        }
        if (!string.Equals(stored.DeviceIdentity, identity, StringComparison.Ordinal))
        {
            throw new InvalidDataException("有线 S4完整中心校准中的设备身份与当前设备不匹配。");
        }
        if (!string.Equals(stored.ProfileFingerprint, fingerprint, StringComparison.Ordinal))
        {
            throw new InvalidDataException("有线 S4完整中心校准中的硬件尺子指纹与当前 scope 不匹配。");
        }

        var calibration = new WiredS4Calibration(
            new CalibrationResult(
                stored.CenterAngleDegrees,
                stored.GyroBiasGz,
                stored.SampleCount),
            new ThreeDimensionalCenterCalibration(
                stored.GyroBiasGx,
                stored.GyroBiasGy,
                stored.GyroBiasGz,
                stored.ReferenceAccelXG,
                stored.ReferenceAccelYG,
                stored.ReferenceAccelZG,
                stored.SampleCount));
        ValidateWiredS4Calibration(calibration);
        return calibration;
    }

    private string SerializeWiredS4(
        string identity,
        string fingerprint,
        WiredS4Calibration calibration)
    {
        var stored = new StoredWiredS4Calibration
        {
            SchemaVersion = WiredS4SchemaVersion,
            Transport = "Wired",
            DeviceIdentity = identity,
            ProfileFingerprint = fingerprint,
            CenterAngleDegrees = calibration.LegacyCalibration.CenterAngleDegrees,
            GyroBiasGx = calibration.ThreeDimensionalCalibration.GyroBiasGx,
            GyroBiasGy = calibration.ThreeDimensionalCalibration.GyroBiasGy,
            GyroBiasGz = calibration.LegacyCalibration.GyroBiasGz,
            ReferenceAccelXG = calibration.ThreeDimensionalCalibration.ReferenceAccelXG,
            ReferenceAccelYG = calibration.ThreeDimensionalCalibration.ReferenceAccelYG,
            ReferenceAccelZG = calibration.ThreeDimensionalCalibration.ReferenceAccelZG,
            SampleCount = calibration.LegacyCalibration.SampleCount,
            CalibratedAt = DateTimeOffset.Now
        };
        return JsonSerializer.Serialize(stored, _jsonOptions);
    }

    internal void Replace(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        CalibrationResult calibration) =>
        ReplaceCore(deviceKind, deviceIdentity, profile, wirelessAccelCalibration: null, calibration);

    internal void ReplaceWithHardwareCalibration(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration,
        CalibrationResult calibration) =>
        ReplaceCore(deviceKind, deviceIdentity, profile, wirelessAccelCalibration, calibration);

    private void ReplaceCore(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration,
        CalibrationResult calibration)
    {
        ValidateCalibration(calibration);
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildProfileFingerprintCore(deviceKind, profile, wirelessAccelCalibration);
        string path = GetPath(deviceKind, identity, fingerprint);
        ThrowIfWriteBlocked(path);

        string json = SerializeStored(deviceKind, identity, fingerprint, calibration);
        SafeJsonFile.WriteAtomic(path, json, preservePreviousGood: IsTrusted(path));
        MarkTrusted(path);
        TryLogInfo($"Atomically replaced {GetBranchName(deviceKind)} device-level motion calibration: {path}");
    }

    internal void DeleteScope(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile) =>
        DeleteScopeCore(deviceKind, deviceIdentity, profile, wirelessAccelCalibration: null);

    internal void DeleteScopeWithHardwareCalibration(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration) =>
        DeleteScopeCore(deviceKind, deviceIdentity, profile, wirelessAccelCalibration);

    private void DeleteScopeCore(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildProfileFingerprintCore(deviceKind, profile, wirelessAccelCalibration);
        string path = GetPath(deviceKind, identity, fingerprint);
        ThrowIfWriteBlocked(path);
        PersistedPathProbe probe = SafeJsonFile.ProbePath(path);
        if (probe.Presence == PersistedPathPresence.Unknown)
        {
            BlockWrites(path);
            throw new IOException("无法确认设备级六轴校准 scope 是否存在；禁止删除：" + path, probe.Error);
        }
        if (probe.Presence == PersistedPathPresence.Present)
        {
            File.Delete(path);
            MarkUntrusted(path);
            TryLogInfo($"Deleted the {GetBranchName(deviceKind)} calibration scope created by the rollback transaction: Device={identity}, Fingerprint={fingerprint}.");
        }
    }

    internal void Restore(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        CalibrationResult? calibration) =>
        RestoreCore(deviceKind, deviceIdentity, profile, wirelessAccelCalibration: null, calibration);

    internal void RestoreWithHardwareCalibration(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration,
        CalibrationResult? calibration) =>
        RestoreCore(deviceKind, deviceIdentity, profile, wirelessAccelCalibration, calibration);

    private void RestoreCore(
        D10DeviceKind deviceKind,
        string deviceIdentity,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration,
        CalibrationResult? calibration)
    {
        string identity = NormalizeDeviceIdentity(deviceIdentity);
        string fingerprint = BuildProfileFingerprintCore(deviceKind, profile, wirelessAccelCalibration);
        string path = GetPath(deviceKind, identity, fingerprint);
        ThrowIfWriteBlocked(path);
        if (calibration.HasValue)
        {
            ValidateCalibration(calibration.Value);
            string json = SerializeStored(deviceKind, identity, fingerprint, calibration.Value);
            // Transaction rollback must never rotate the failed transaction's canonical into previous-good.
            SafeJsonFile.WriteAtomic(path, json, preservePreviousGood: false);
            MarkTrusted(path);
            TryLogInfo($"Restored the pre-transaction {GetBranchName(deviceKind)} calibration: Device={identity}, Fingerprint={fingerprint}.");
            return;
        }

        PersistedPathProbe probe = SafeJsonFile.ProbePath(path);
        if (probe.Presence == PersistedPathPresence.Unknown)
        {
            BlockWrites(path);
            throw new IOException("无法确认设备级六轴校准 scope 是否存在；禁止把事务前状态判定为空：" + path, probe.Error);
        }
        if (probe.Presence == PersistedPathPresence.Present)
        {
            File.Delete(path);
            MarkUntrusted(path);
        }
        TryLogInfo($"Restored {GetBranchName(deviceKind)} device-level motion calibration to the empty state: Device={identity}.");
    }

    private bool TryMigratePreviousLocalCalibration(
        string destinationPath,
        D10DeviceKind deviceKind,
        string identity,
        string fingerprint,
        out CalibrationResult calibration,
        out bool blocked)
    {
        if (TryMigrateCalibrationFromRoot(
            _previousV5RootDirectory, destinationPath, deviceKind, identity, fingerprint,
            out calibration, out blocked, out bool previousV5CanonicalPresent))
        {
            return true;
        }
        if (blocked || previousV5CanonicalPresent)
        {
            return false;
        }

        return TryMigrateCalibrationFromRoot(
            _previousLocalRootDirectory, destinationPath, deviceKind, identity, fingerprint,
            out calibration, out blocked, out _);
    }

    private bool TryMigrateCalibrationFromRoot(
        string? sourceRootDirectory,
        string destinationPath,
        D10DeviceKind deviceKind,
        string identity,
        string fingerprint,
        out CalibrationResult calibration,
        out bool blocked,
        out bool sourceCanonicalPresent)
    {
        calibration = default;
        blocked = false;
        sourceCanonicalPresent = false;
        if (string.IsNullOrWhiteSpace(sourceRootDirectory))
        {
            return false;
        }

        string sourceCanonicalPath = Path.Combine(sourceRootDirectory, Path.GetFileName(destinationPath));
        PreviousLocalCalibrationCandidateSet candidates;
        try
        {
            candidates = PreviousLocalCalibrationCandidates.Enumerate(sourceCanonicalPath);
            sourceCanonicalPresent = candidates.CanonicalPresence == PersistedPathPresence.Present;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            BlockWrites(destinationPath);
            blocked = true;
            TryLogError("Unable to determine previous Local motion-calibration recovery state; migration will not create a replacement canonical.", ex);
            return false;
        }

        foreach (string candidatePath in candidates.Paths)
        {
            if (TryImportPreviousLocalCalibrationCandidate(candidatePath, destinationPath, deviceKind, identity, fingerprint, out calibration, out blocked))
            {
                return true;
            }
            if (blocked)
            {
                return false;
            }
        }

        if (sourceCanonicalPresent)
        {
            TryLogInfo("Previous Local motion-calibration canonical exists but no verifiable current-scope record can be migrated; treating this scope as having no valid calibration, matching the prior runtime semantics.");
        }
        return false;
    }

    private bool TryImportPreviousLocalCalibrationCandidate(
        string sourcePath,
        string destinationPath,
        D10DeviceKind deviceKind,
        string identity,
        string fingerprint,
        out CalibrationResult calibration,
        out bool blocked)
    {
        calibration = default;
        blocked = false;
        try
        {
            string json = SafeJsonFile.ReadAllTextBounded(sourcePath, MaximumCalibrationBytes);
            int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
            if (schemaVersion > CurrentSchemaVersion)
            {
                BlockWrites(destinationPath);
                blocked = true;
                TryLogError($"Previous Local motion-calibration source contains future Schema {schemaVersion}: {sourcePath}.", null);
                return false;
            }
            if (schemaVersion != CurrentSchemaVersion)
            {
                return false;
            }

            StoredMotionCalibration stored;
            try
            {
                stored = JsonSerializer.Deserialize<StoredMotionCalibration>(json, _jsonOptions)
                    ?? throw new InvalidDataException("校准迁移源为空。");
            }
            catch (JsonException ex)
            {
                throw new CurrentSchemaIncompatibleException(
                    "六轴校准迁移源属于当前 Schema，但字段形状无法由本版本完整理解。",
                    ex);
            }
            ValidateStored(stored, deviceKind, identity);
            if (!string.Equals(stored.ProfileFingerprint, fingerprint, StringComparison.Ordinal))
            {
                return false;
            }

            calibration = new CalibrationResult(stored.CenterAngleDegrees, stored.GyroBiasGz, stored.SampleCount);
            SafeJsonFile.WriteAtomic(destinationPath, json, preservePreviousGood: false);
            MarkTrusted(destinationPath);
            TryLogInfo($"Migrated previous Local {GetBranchName(deviceKind)} motion calibration into PadLab; source preserved unchanged: {sourcePath}");
            return true;
        }
        catch (CurrentSchemaIncompatibleException ex)
        {
            BlockWrites(destinationPath);
            blocked = true;
            TryLogError($"Previous Local motion-calibration current-schema is incompatible: {sourcePath}.", ex);
            return false;
        }
        catch (JsonFileTooLargeException ex)
        {
            BlockWrites(destinationPath);
            blocked = true;
            TryLogError($"Previous Local motion-calibration source exceeds the safe size budget: {sourcePath}.", ex);
            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            BlockWrites(destinationPath);
            blocked = true;
            TryLogError($"Previous Local motion-calibration source is temporarily unreadable: {sourcePath}.", ex);
            return false;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
        {
            TryLogError($"Ignoring confirmed corrupt/mismatched previous Local motion-calibration source: {sourcePath}", ex);
            return false;
        }
    }

    private WirelessS4CalibrationLoadResult TryMigratePreviousLocalWirelessS4(
        string destinationPath,
        string identity,
        string fingerprint)
    {
        WirelessS4CalibrationLoadResult previousV5 = TryMigratePreviousLocalS4FromRoot(
            _previousV5S4RootDirectory, destinationPath,
            json => DeserializeAndValidateWirelessS4(json, identity, fingerprint),
            calibration => WirelessS4CalibrationLoadResult.Loaded(calibration),
            message => WirelessS4CalibrationLoadResult.Blocked(message),
            WirelessS4CalibrationLoadResult.Absent,
            "2.4G S4完整中心校准");
        if (previousV5.State != WirelessS4CalibrationLoadState.Absent)
        {
            return previousV5;
        }

        return TryMigratePreviousLocalS4FromRoot(
            _previousLocalS4RootDirectory, destinationPath,
            json => DeserializeAndValidateWirelessS4(json, identity, fingerprint),
            calibration => WirelessS4CalibrationLoadResult.Loaded(calibration),
            message => WirelessS4CalibrationLoadResult.Blocked(message),
            WirelessS4CalibrationLoadResult.Absent,
            "2.4G S4完整中心校准");
    }

    private WiredS4CalibrationLoadResult TryMigratePreviousLocalWiredS4(
        string destinationPath,
        string identity,
        string fingerprint)
    {
        WiredS4CalibrationLoadResult previousV5 = TryMigratePreviousLocalS4FromRoot(
            _previousV5S4RootDirectory, destinationPath,
            json => DeserializeAndValidateWiredS4(json, identity, fingerprint),
            calibration => WiredS4CalibrationLoadResult.Loaded(calibration),
            message => WiredS4CalibrationLoadResult.Blocked(message),
            WiredS4CalibrationLoadResult.Absent,
            "有线 S4完整中心校准");
        if (previousV5.State != WiredS4CalibrationLoadState.Absent)
        {
            return previousV5;
        }

        return TryMigratePreviousLocalS4FromRoot(
            _previousLocalS4RootDirectory, destinationPath,
            json => DeserializeAndValidateWiredS4(json, identity, fingerprint),
            calibration => WiredS4CalibrationLoadResult.Loaded(calibration),
            message => WiredS4CalibrationLoadResult.Blocked(message),
            WiredS4CalibrationLoadResult.Absent,
            "有线 S4完整中心校准");
    }

    private TResult TryMigratePreviousLocalS4FromRoot<TCalibration, TResult>(
        string? sourceRootDirectory,
        string destinationPath,
        Func<string, TCalibration> deserialize,
        Func<TCalibration, TResult> loaded,
        Func<string, TResult> blocked,
        Func<TResult> absent,
        string label)
    {
        if (string.IsNullOrWhiteSpace(sourceRootDirectory))
        {
            return absent();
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
            string message = $"无法确认上一代 Local {label} recovery 状态；禁止创建替代 canonical。";
            TryLogError(message, ex);
            return blocked(message);
        }

        foreach (string candidatePath in candidates.Paths)
        {
            try
            {
                string json = SafeJsonFile.ReadAllTextBounded(candidatePath, MaximumCalibrationBytes);
                TCalibration calibration = deserialize(json);
                SafeJsonFile.WriteAtomic(destinationPath, json, preservePreviousGood: false);
                MarkTrusted(destinationPath);
                TryLogInfo($"Migrated previous Local {label} into PadLab; source preserved unchanged: {candidatePath}");
                return loaded(calibration);
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                BlockWrites(destinationPath);
                string message = $"上一代 Local {label}迁移候选属于未来/不兼容 Schema：{candidatePath}。";
                TryLogError(message, ex);
                return blocked(message);
            }
            catch (JsonFileTooLargeException ex)
            {
                BlockWrites(destinationPath);
                string message = $"上一代 Local {label}迁移候选超过安全大小预算：{candidatePath}。";
                TryLogError(message, ex);
                return blocked(message);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                BlockWrites(destinationPath);
                string message = $"上一代 Local {label}迁移候选暂时无法读取：{candidatePath}。";
                TryLogError(message, ex);
                return blocked(message);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError($"Ignoring confirmed corrupt/mismatched previous Local {label} migration candidate: {candidatePath}", ex);
            }
        }

        if (candidates.Paths.Count > 0)
        {
            BlockWrites(destinationPath);
            string message = $"上一代 Local {label}存在迁移证据，但没有一个能够验证；禁止把该 scope 误判为首次状态。";
            TryLogError(message, null);
            return blocked(message);
        }

        return absent();
    }

    private bool TryRecoverCalibration(
        string canonicalPath,
        D10DeviceKind deviceKind,
        string identity,
        string fingerprint,
        out CalibrationResult calibration)
    {
        IEnumerable<string> stagingCandidates;
        try
        {
            stagingCandidates = SafeJsonFile.EnumerateStagingCandidates(canonicalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            BlockWrites(canonicalPath);
            TryLogError("Canonical is absent/invalid, but calibration staging state cannot be determined; a replacement canonical will not be created.", ex);
            calibration = default;
            return false;
        }

        foreach (string candidatePath in stagingCandidates.Concat(new[] { SafeJsonFile.GetPreviousGoodPath(canonicalPath) }))
        {
            PersistedPathProbe candidateProbe = SafeJsonFile.ProbePath(candidatePath);
            if (candidateProbe.Presence == PersistedPathPresence.ConfirmedAbsent)
            {
                continue;
            }
            if (candidateProbe.Presence == PersistedPathPresence.Unknown)
            {
                BlockWrites(canonicalPath);
                TryLogError($"Canonical is absent/invalid, but recovery-candidate state cannot be determined: {candidatePath}; a replacement canonical will not be created.", candidateProbe.Error);
                calibration = default;
                return false;
            }

            try
            {
                string json = SafeJsonFile.ReadAllTextBounded(candidatePath, MaximumCalibrationBytes);
                int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
                if (schemaVersion > CurrentSchemaVersion)
                {
                    BlockWrites(canonicalPath);
                    TryLogError($"Canonical is absent/invalid, but the recovery candidate contains future calibration Schema {schemaVersion}: {candidatePath}; an older canonical will not be created.", null);
                    calibration = default;
                    return false;
                }
                if (schemaVersion != CurrentSchemaVersion)
                {
                    continue;
                }

                StoredMotionCalibration stored;
                try
                {
                    stored = JsonSerializer.Deserialize<StoredMotionCalibration>(json, _jsonOptions)
                        ?? throw new InvalidDataException("校准恢复候选为空。");
                }
                catch (JsonException ex)
                {
                    throw new CurrentSchemaIncompatibleException(
                        "六轴校准恢复候选属于当前 Schema，但字段形状无法由本版本完整理解。",
                        ex);
                }

                ValidateStored(stored, deviceKind, identity);
                if (!string.Equals(stored.ProfileFingerprint, fingerprint, StringComparison.Ordinal))
                {
                    continue;
                }

                calibration = new CalibrationResult(
                    stored.CenterAngleDegrees,
                    stored.GyroBiasGz,
                    stored.SampleCount);
                SafeJsonFile.WriteAtomic(canonicalPath, json, preservePreviousGood: false);
                MarkTrusted(canonicalPath);
                if (candidatePath.Contains(".tmp.", StringComparison.OrdinalIgnoreCase))
                {
                    SafeJsonFile.BestEffortDelete(candidatePath);
                }
                return true;
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                BlockWrites(canonicalPath);
                TryLogError($"Calibration recovery candidate current-schema is incompatible with this version: {candidatePath}; downgrade recovery is not allowed.", ex);
                calibration = default;
                return false;
            }
            catch (JsonFileTooLargeException ex)
            {
                BlockWrites(canonicalPath);
                TryLogError($"Calibration recovery candidate exceeds the safe size budget: {candidatePath}; downgrade recovery is not allowed.", ex);
                calibration = default;
                return false;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                BlockWrites(canonicalPath);
                TryLogError($"Calibration recovery candidate is temporarily unreadable: {candidatePath}; an older canonical will not be created to avoid bypassing pre-crash data.", ex);
                calibration = default;
                return false;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError($"Ignoring confirmed corrupt/mismatched calibration recovery candidate: {candidatePath}", ex);
            }
        }

        calibration = default;
        return false;
    }

    private string SerializeStored(
        D10DeviceKind deviceKind,
        string identity,
        string fingerprint,
        CalibrationResult calibration)
    {
        var stored = new StoredMotionCalibration
        {
            SchemaVersion = CurrentSchemaVersion,
            Transport = GetTransportToken(deviceKind),
            DeviceIdentity = identity,
            ProfileFingerprint = fingerprint,
            CenterAngleDegrees = calibration.CenterAngleDegrees,
            GyroBiasGz = calibration.GyroBiasGz,
            SampleCount = calibration.SampleCount,
            CalibratedAt = DateTimeOffset.Now
        };
        return JsonSerializer.Serialize(stored, _jsonOptions);
    }

    private bool IsTrusted(string path)
    {
        lock (_writeBlockGate)
        {
            return _trustedPaths.Contains(path);
        }
    }

    private void MarkTrusted(string path)
    {
        lock (_writeBlockGate)
        {
            _trustedPaths.Add(path);
        }
    }

    private void MarkUntrusted(string path)
    {
        lock (_writeBlockGate)
        {
            _trustedPaths.Remove(path);
        }
    }

    private string GetPath(D10DeviceKind deviceKind, string normalizedIdentity, string profileFingerprint)
    {
        string scopeMaterial = $"{GetTransportToken(deviceKind)}|{normalizedIdentity}|{profileFingerprint}";
        string scopeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scopeMaterial)));
        return Path.Combine(RootDirectory, $"{GetTransportToken(deviceKind)}_{scopeHash}.json");
    }

    private static string NormalizeDeviceIdentity(string deviceIdentity)
    {
        if (string.IsNullOrWhiteSpace(deviceIdentity))
        {
            throw new InvalidOperationException("D10 校准设备身份为空，不能读写设备级六轴校准。");
        }

        string normalized = deviceIdentity.Trim().ToUpperInvariant();
        if (normalized.Length > 1024)
        {
            throw new InvalidOperationException("D10 校准设备身份过长，不能作为校准身份。");
        }
        return normalized;
    }

    private static string BuildProfileFingerprint(D10DeviceKind deviceKind, MotionProfile profile) =>
        BuildProfileFingerprintCore(deviceKind, profile, wirelessAccelCalibration: null);

    private static string BuildProfileFingerprintCore(
        D10DeviceKind deviceKind,
        MotionProfile profile,
        WirelessAccelCalibration? wirelessAccelCalibration)
    {
        ArgumentNullException.ThrowIfNull(profile);
        string material;
        if (deviceKind == D10DeviceKind.WiredUsb)
        {
            material = string.Join("|",
                "calibration-model-v2",
                "wired-accel-transform-v1",
                Format(profile.AccelOffsetX), Format(profile.AccelOffsetY), Format(profile.AccelOffsetZ),
                Format(profile.AccelScaleX), Format(profile.AccelScaleY), Format(profile.AccelScaleZ));
        }
        else if (wirelessAccelCalibration is null)
        {
            material = "calibration-model-v2|wireless-fixed-8192-v1";
        }
        else
        {
            material = string.Join("|",
                "calibration-model-v2",
                "wireless-sphere-offset-common-scale-v1",
                wirelessAccelCalibration.Fingerprint);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }


    internal static string BuildWirelessS4Fingerprint(WirelessAccelCalibration? wirelessAccelCalibration)
    {
        string material;
        if (wirelessAccelCalibration is null)
        {
            material = $"{WirelessS4CalibrationModel}|wireless-fixed-8192-v1";
        }
        else if (wirelessAccelCalibration.CalibrationAuthorityId is Guid authorityId &&
                 wirelessAccelCalibration.ProductEligible)
        {
            material = string.Join("|",
                WirelessS4CalibrationModel,
                "wireless-sphere-offset-common-scale-v1",
                wirelessAccelCalibration.Fingerprint,
                "hardware-authority-scope-v1",
                authorityId.ToString("D"));
        }
        else
        {
            // Preserve the exact pre-P-A1.1 formula for schema1/legacy/external rulers.
            material = string.Join("|",
                WirelessS4CalibrationModel,
                "wireless-sphere-offset-common-scale-v1",
                wirelessAccelCalibration.Fingerprint);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    internal static void ValidateWirelessS4Calibration(WirelessS4Calibration calibration)
    {
        ValidateCalibration(calibration.LegacyCalibration);
        ThreeDimensionalCenterCalibration calibration3D = calibration.ThreeDimensionalCalibration;

        if (calibration.LegacyCalibration.SampleCount != calibration3D.SampleCount)
        {
            throw new InvalidDataException(
                $"2.4G S4完整中心校准 SampleCount 不一致：legacy={calibration.LegacyCalibration.SampleCount}，3D={calibration3D.SampleCount}。");
        }
        if (calibration.LegacyCalibration.GyroBiasGz != calibration3D.GyroBiasGz)
        {
            throw new InvalidDataException(
                $"2.4G S4完整中心校准 GZ Bias 不一致：legacy={calibration.LegacyCalibration.GyroBiasGz}，3D={calibration3D.GyroBiasGz}。");
        }
        if (!double.IsFinite(calibration3D.GyroBiasGx) || Math.Abs(calibration3D.GyroBiasGx) > short.MaxValue)
        {
            throw new InvalidDataException($"GyroBiasGx 无效：{calibration3D.GyroBiasGx}。");
        }
        if (!double.IsFinite(calibration3D.GyroBiasGy) || Math.Abs(calibration3D.GyroBiasGy) > short.MaxValue)
        {
            throw new InvalidDataException($"GyroBiasGy 无效：{calibration3D.GyroBiasGy}。");
        }
        if (!double.IsFinite(calibration3D.GyroBiasGz) || Math.Abs(calibration3D.GyroBiasGz) > short.MaxValue)
        {
            throw new InvalidDataException($"GyroBiasGz 无效：{calibration3D.GyroBiasGz}。");
        }
        if (!double.IsFinite(calibration3D.ReferenceAccelXG) ||
            !double.IsFinite(calibration3D.ReferenceAccelYG) ||
            !double.IsFinite(calibration3D.ReferenceAccelZG))
        {
            throw new InvalidDataException("2.4G S4完整中心校准参考重力向量包含非有限值。");
        }

        double normSquared =
            (calibration3D.ReferenceAccelXG * calibration3D.ReferenceAccelXG) +
            (calibration3D.ReferenceAccelYG * calibration3D.ReferenceAccelYG) +
            (calibration3D.ReferenceAccelZG * calibration3D.ReferenceAccelZG);
        if (!double.IsFinite(normSquared) || normSquared <= 1e-18)
        {
            throw new InvalidDataException("2.4G S4完整中心校准参考重力向量无效。");
        }

        // Loaded authority must be consumable by AttitudeFusion3D, which converts the durable
        // double reference to System.Numerics.Vector3 (float) before normalization. Reject a
        // current-schema record here rather than allowing Repository=Loaded / Fusion=unusable.
        if (Math.Abs(calibration3D.ReferenceAccelXG) > float.MaxValue ||
            Math.Abs(calibration3D.ReferenceAccelYG) > float.MaxValue ||
            Math.Abs(calibration3D.ReferenceAccelZG) > float.MaxValue)
        {
            throw new InvalidDataException("2.4G S4完整中心校准参考重力向量超出 Fusion float 可表示范围。");
        }

        float referenceX = (float)calibration3D.ReferenceAccelXG;
        float referenceY = (float)calibration3D.ReferenceAccelYG;
        float referenceZ = (float)calibration3D.ReferenceAccelZG;
        float floatNormSquared =
            (referenceX * referenceX) +
            (referenceY * referenceY) +
            (referenceZ * referenceZ);
        if (!float.IsFinite(referenceX) ||
            !float.IsFinite(referenceY) ||
            !float.IsFinite(referenceZ) ||
            !float.IsFinite(floatNormSquared) ||
            floatNormSquared <= 0.0f)
        {
            throw new InvalidDataException("2.4G S4完整中心校准参考重力向量无法被 Fusion 安全归一化。");
        }
    }

    internal static string BuildWiredS4Fingerprint(WiredAccelCalibration? wiredAccelCalibration)
    {
        string material;
        if (wiredAccelCalibration is null)
        {
            material = $"{WiredS4CalibrationModel}|wired-ellipsoid-offset-scale-xyz-v1";
        }
        else if (wiredAccelCalibration.CalibrationAuthorityId is Guid authorityId &&
                 wiredAccelCalibration.ProductEligible)
        {
            material = string.Join("|",
                WiredS4CalibrationModel,
                "wired-ellipsoid-offset-scale-xyz-v1",
                wiredAccelCalibration.Fingerprint,
                "hardware-authority-scope-v1",
                authorityId.ToString("D"));
        }
        else
        {
            // Non-ProductEligible wired rulers receive their own non-authoritative fingerprint scope.
            material = string.Join("|",
                WiredS4CalibrationModel,
                "wired-ellipsoid-offset-scale-xyz-v1",
                wiredAccelCalibration.Fingerprint);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    internal static void ValidateWiredS4Calibration(WiredS4Calibration calibration)
    {
        ValidateCalibration(calibration.LegacyCalibration);
        ThreeDimensionalCenterCalibration calibration3D = calibration.ThreeDimensionalCalibration;

        if (calibration.LegacyCalibration.SampleCount != calibration3D.SampleCount)
        {
            throw new InvalidDataException(
                $"有线 S4完整中心校准 SampleCount 不一致：legacy={calibration.LegacyCalibration.SampleCount}，3D={calibration3D.SampleCount}。");
        }
        if (calibration.LegacyCalibration.GyroBiasGz != calibration3D.GyroBiasGz)
        {
            throw new InvalidDataException(
                $"有线 S4完整中心校准 GZ Bias 不一致：legacy={calibration.LegacyCalibration.GyroBiasGz}，3D={calibration3D.GyroBiasGz}。");
        }
        if (!double.IsFinite(calibration3D.GyroBiasGx) || Math.Abs(calibration3D.GyroBiasGx) > short.MaxValue)
        {
            throw new InvalidDataException($"GyroBiasGx 无效：{calibration3D.GyroBiasGx}。");
        }
        if (!double.IsFinite(calibration3D.GyroBiasGy) || Math.Abs(calibration3D.GyroBiasGy) > short.MaxValue)
        {
            throw new InvalidDataException($"GyroBiasGy 无效：{calibration3D.GyroBiasGy}。");
        }
        if (!double.IsFinite(calibration3D.GyroBiasGz) || Math.Abs(calibration3D.GyroBiasGz) > short.MaxValue)
        {
            throw new InvalidDataException($"GyroBiasGz 无效：{calibration3D.GyroBiasGz}。");
        }
        if (!double.IsFinite(calibration3D.ReferenceAccelXG) ||
            !double.IsFinite(calibration3D.ReferenceAccelYG) ||
            !double.IsFinite(calibration3D.ReferenceAccelZG))
        {
            throw new InvalidDataException("有线 S4完整中心校准参考重力向量包含非有限值。");
        }

        double normSquared =
            (calibration3D.ReferenceAccelXG * calibration3D.ReferenceAccelXG) +
            (calibration3D.ReferenceAccelYG * calibration3D.ReferenceAccelYG) +
            (calibration3D.ReferenceAccelZG * calibration3D.ReferenceAccelZG);
        if (!double.IsFinite(normSquared) || normSquared <= 1e-18)
        {
            throw new InvalidDataException("有线 S4完整中心校准参考重力向量无效。");
        }

        // Loaded authority must be consumable by AttitudeFusion3D, which converts the durable
        // double reference to System.Numerics.Vector3 (float) before normalization. Reject a
        // current-schema record here rather than allowing Repository=Loaded / Fusion=unusable.
        if (Math.Abs(calibration3D.ReferenceAccelXG) > float.MaxValue ||
            Math.Abs(calibration3D.ReferenceAccelYG) > float.MaxValue ||
            Math.Abs(calibration3D.ReferenceAccelZG) > float.MaxValue)
        {
            throw new InvalidDataException("有线 S4完整中心校准参考重力向量超出 Fusion float 可表示范围。");
        }

        float referenceX = (float)calibration3D.ReferenceAccelXG;
        float referenceY = (float)calibration3D.ReferenceAccelYG;
        float referenceZ = (float)calibration3D.ReferenceAccelZG;
        float floatNormSquared =
            (referenceX * referenceX) +
            (referenceY * referenceY) +
            (referenceZ * referenceZ);
        if (!float.IsFinite(referenceX) ||
            !float.IsFinite(referenceY) ||
            !float.IsFinite(referenceZ) ||
            !float.IsFinite(floatNormSquared) ||
            floatNormSquared <= 0.0f)
        {
            throw new InvalidDataException("有线 S4完整中心校准参考重力向量无法被 Fusion 安全归一化。");
        }
    }

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private void LogLegacyCalibrationIfPresent(D10DeviceKind deviceKind)
    {
        string legacyPath = deviceKind == D10DeviceKind.WiredUsb ? LegacyWiredPath : LegacyWirelessPath;
        if (!File.Exists(legacyPath))
        {
            return;
        }

        TryLogInfo(
            $"Detected legacy {GetBranchName(deviceKind)} motion calibration: {legacyPath}. " +
            "The legacy format has no device instance ID or accelerometer fingerprint, so CenterAngle cannot be proven to belong to the current device/Profile; " +
            "it is retained as read-only historical data and is not migrated automatically. The current device requires recalibration; the new calibration will be written to the LocalAppData v2 path."
        );
    }

    private void BlockWrites(string path)
    {
        lock (_writeBlockGate)
        {
            _writeBlockedPaths.Add(path);
        }
    }

    private void ThrowIfWriteBlocked(string path)
    {
        lock (_writeBlockGate)
        {
            if (_writeBlockedPaths.Contains(path))
            {
                throw new IOException("设备级六轴校准处于只读保护状态；当前会话禁止覆盖该文件：" + path);
            }
        }
    }

    private static string GetTransportToken(D10DeviceKind deviceKind) =>
        deviceKind == D10DeviceKind.WiredUsb ? "Wired" : "Wireless";

    private static string GetBranchName(D10DeviceKind deviceKind) =>
        deviceKind == D10DeviceKind.WiredUsb ? "wired" : "2.4G";

    private static void ValidateStored(
        StoredMotionCalibration stored,
        D10DeviceKind deviceKind,
        string normalizedIdentity)
    {
        if (stored.SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException($"不支持的六轴校准 SchemaVersion：{stored.SchemaVersion}。");
        }

        string expectedTransport = GetTransportToken(deviceKind);
        if (!string.Equals(stored.Transport, expectedTransport, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"校准分支与文件不匹配：期望 {expectedTransport}，实际 {stored.Transport}。");
        }
        if (!string.Equals(stored.DeviceIdentity, normalizedIdentity, StringComparison.Ordinal))
        {
            throw new InvalidDataException("校准文件中的设备身份与当前设备不匹配。");
        }
        if (string.IsNullOrWhiteSpace(stored.ProfileFingerprint) || stored.ProfileFingerprint.Length != 64)
        {
            throw new InvalidDataException("校准 ProfileFingerprint 无效。");
        }

        ValidateCalibration(new CalibrationResult(
            stored.CenterAngleDegrees,
            stored.GyroBiasGz,
            stored.SampleCount));
    }

    private static void ValidateCalibration(CalibrationResult calibration)
    {
        if (!double.IsFinite(calibration.CenterAngleDegrees) || Math.Abs(calibration.CenterAngleDegrees) > 90.0)
        {
            throw new InvalidDataException($"CenterAngleDegrees 无效：{calibration.CenterAngleDegrees}。");
        }
        if (!double.IsFinite(calibration.GyroBiasGz) || Math.Abs(calibration.GyroBiasGz) > short.MaxValue)
        {
            throw new InvalidDataException($"GyroBiasGz 无效：{calibration.GyroBiasGz}。");
        }
        if (calibration.SampleCount < 20 || calibration.SampleCount > 100_000)
        {
            throw new InvalidDataException($"SampleCount 无效：{calibration.SampleCount}。");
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

    private sealed class StoredWirelessS4Calibration
    {
        [JsonRequired]
        public int SchemaVersion { get; set; }

        [JsonRequired]
        public string Transport { get; set; } = string.Empty;

        [JsonRequired]
        public string DeviceIdentity { get; set; } = string.Empty;

        [JsonRequired]
        public string ProfileFingerprint { get; set; } = string.Empty;

        [JsonRequired]
        public double CenterAngleDegrees { get; set; }

        [JsonRequired]
        public double GyroBiasGx { get; set; }

        [JsonRequired]
        public double GyroBiasGy { get; set; }

        [JsonRequired]
        public double GyroBiasGz { get; set; }

        [JsonRequired]
        public double ReferenceAccelXG { get; set; }

        [JsonRequired]
        public double ReferenceAccelYG { get; set; }

        [JsonRequired]
        public double ReferenceAccelZG { get; set; }

        [JsonRequired]
        public int SampleCount { get; set; }

        [JsonRequired]
        public DateTimeOffset CalibratedAt { get; set; }
    }

    private sealed class StoredWiredS4Calibration
    {
        [JsonRequired]
        public int SchemaVersion { get; set; }

        [JsonRequired]
        public string Transport { get; set; } = string.Empty;

        [JsonRequired]
        public string DeviceIdentity { get; set; } = string.Empty;

        [JsonRequired]
        public string ProfileFingerprint { get; set; } = string.Empty;

        [JsonRequired]
        public double CenterAngleDegrees { get; set; }

        [JsonRequired]
        public double GyroBiasGx { get; set; }

        [JsonRequired]
        public double GyroBiasGy { get; set; }

        [JsonRequired]
        public double GyroBiasGz { get; set; }

        [JsonRequired]
        public double ReferenceAccelXG { get; set; }

        [JsonRequired]
        public double ReferenceAccelYG { get; set; }

        [JsonRequired]
        public double ReferenceAccelZG { get; set; }

        [JsonRequired]
        public int SampleCount { get; set; }

        [JsonRequired]
        public DateTimeOffset CalibratedAt { get; set; }
    }

    private sealed class StoredMotionCalibration
    {
        public int SchemaVersion { get; set; }
        public string Transport { get; set; } = string.Empty;
        public string DeviceIdentity { get; set; } = string.Empty;
        public string ProfileFingerprint { get; set; } = string.Empty;
        public double CenterAngleDegrees { get; set; }
        public double GyroBiasGz { get; set; }
        public int SampleCount { get; set; }
        public DateTimeOffset CalibratedAt { get; set; }
    }
}
