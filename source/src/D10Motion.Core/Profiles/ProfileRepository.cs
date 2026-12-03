// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using D10Motion.Core.Infrastructure;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.Profiles;

public sealed class ProfileRepository
{
    private const int CurrentSchemaVersion = 9;
    private const int MaximumProfileNameLength = 128;
    private const int MaximumAssociatedProcesses = 256;
    private const int MaximumAssociatedProcessLength = 2048;
    private readonly LogService _log;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private string? _writeBlockReason;
    private bool _canonicalTrusted;
    private readonly JsonSerializerOptions _currentJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private readonly JsonSerializerOptions _legacyJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public ProfileRepository(LogService log)
    {
        _log = log;
        RootDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PadLab",
            "service-cache");
        ProfilesDirectory = Path.Combine(RootDirectory, "profiles");
        DefaultProfilePath = Path.Combine(ProfilesDirectory, "Default.json");

        LegacyRootDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "D10MotionControl");
        LegacyProfilesDirectory = Path.Combine(LegacyRootDirectory, "profiles");
        LegacyDefaultProfilePath = Path.Combine(LegacyProfilesDirectory, "Default.json");
    }

    public string RootDirectory { get; }
    public string ProfilesDirectory { get; }
    public string DefaultProfilePath { get; }
    public string LegacyRootDirectory { get; }
    public string LegacyProfilesDirectory { get; }
    public string LegacyDefaultProfilePath { get; }

    public MotionProfile LoadOrCreateDefault()
    {
        _writeBlockReason = null;
        _canonicalTrusted = false;

        try
        {
            Directory.CreateDirectory(ProfilesDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _writeBlockReason = "Service Profile cache 目录不可写；本次会话仅使用内存默认配置，等待 GUI 权威配置重新对账。";
            TryLogError(_writeBlockReason, ex);
            return MotionProfile.CreateDefault();
        }

        PersistedPathProbe canonicalProbe = SafeJsonFile.ProbePath(DefaultProfilePath);
        if (canonicalProbe.Presence == PersistedPathPresence.Present)
        {
            return LoadCurrentOrFallback();
        }
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            _writeBlockReason = "无法确认 Service Profile canonical 是否存在；为避免把暂时不可见的数据当成缺失，本次会话禁止创建或覆盖。";
            TryLogError(_writeBlockReason, canonicalProbe.Error);
            return MotionProfile.CreateDefault();
        }

        if (TryRecoverMissingCanonical(out MotionProfile recovered))
        {
            return recovered;
        }

        PersistedPathProbe legacyProbe = SafeJsonFile.ProbePath(LegacyDefaultProfilePath);
        if (legacyProbe.Presence == PersistedPathPresence.Present)
        {
            return ImportLegacyReadOnly();
        }
        if (legacyProbe.Presence == PersistedPathPresence.Unknown)
        {
            _writeBlockReason = "无法确认旧 Roaming Profile 是否存在；为避免跳过可能的数据源后创建新 canonical，本次会话禁止写入。";
            TryLogError(_writeBlockReason, legacyProbe.Error);
            return MotionProfile.CreateDefault();
        }

        var created = MotionProfile.CreateDefault();
        try
        {
            Save(created);
            TryLogInfo($"Created machine-local Service Profile cache: {DefaultProfilePath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _writeBlockReason = "首次创建 Service Profile cache 失败；本次会话使用内存默认配置，等待 GUI 权威配置重新对账。";
            TryLogError(_writeBlockReason, ex);
        }
        return created;
    }

    private MotionProfile LoadCurrentOrFallback()
    {
        try
        {
            MotionProfile profile = ReadProfile(DefaultProfilePath, strictCurrentSchema: true);
            _canonicalTrusted = true;
            return NormalizeLoadedProfileWithoutDiscardingOnPersistFailure(profile);
        }
        catch (UnsupportedFutureProfileSchemaException ex)
        {
            _writeBlockReason = ex.Message;
            TryLogError(_writeBlockReason + " Raw reason preserved above; this session will not write the current Service Profile cache to avoid overwriting newer data.", ex);
            return MotionProfile.CreateDefault();
        }
        catch (CurrentSchemaIncompatibleException ex)
        {
            _writeBlockReason = ex.Message;
            TryLogError(_writeBlockReason + " The current canonical file remains unchanged; this session will not overwrite it.", ex);
            return TryLoadPreviousGoodReadOnly() ?? MotionProfile.CreateDefault();
        }
        catch (JsonFileTooLargeException ex)
        {
            _writeBlockReason = "Service Profile cache 超过安全大小预算；原文件保持不变，本次会话禁止覆盖。";
            TryLogError(_writeBlockReason, ex);
            return TryLoadPreviousGoodReadOnly() ?? MotionProfile.CreateDefault();
        }
        catch (PersistedResourceBudgetException ex)
        {
            _writeBlockReason = "Service Profile cache 超过模型资源预算；原文件保持不变，本次会话禁止覆盖。";
            TryLogError(_writeBlockReason, ex);
            return TryLoadPreviousGoodReadOnly() ?? MotionProfile.CreateDefault();
        }
        catch (UnauthorizedAccessException ex)
        {
            return LoadReadOnlyFallback(ex);
        }
        catch (IOException ex)
        {
            return LoadReadOnlyFallback(ex);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
        {
            string backup;
            try
            {
                backup = SafeJsonFile.CopyEvidence(DefaultProfilePath, "invalid");
            }
            catch (Exception backupEx)
            {
                _writeBlockReason = "Service Profile cache 无效，且无法创建证据备份；为避免破坏原文件，本次会话禁止写入。";
                TryLogError(_writeBlockReason, backupEx);
                return TryLoadPreviousGoodReadOnly() ?? MotionProfile.CreateDefault();
            }

            TryLogError($"Service Profile cache is invalid; evidence copy preserved: {backup}.", ex);
            MotionProfile? previousGood = TryLoadPreviousGoodReadOnly();
            if (previousGood is not null)
            {
                try
                {
                    _canonicalTrusted = false;
                    Save(previousGood);
                    TryLogInfo("Restored Service Profile cache from validated previous-good.");
                }
                catch (Exception restoreEx)
                {
                    _writeBlockReason = "已读取 previous-good，但恢复 canonical 失败；本次会话继续使用 previous-good 并禁止后续写入。";
                    TryLogError(_writeBlockReason, restoreEx);
                }
                return previousGood;
            }

            var fallback = MotionProfile.CreateDefault();
            try
            {
                _canonicalTrusted = false;
                Save(fallback);
            }
            catch (Exception saveEx)
            {
                _writeBlockReason = "Service Profile cache 已确认损坏，但默认配置恢复写盘失败；本次会话只使用内存默认配置。";
                TryLogError(_writeBlockReason, saveEx);
            }
            return fallback;
        }
    }

    private MotionProfile ImportLegacyReadOnly()
    {
        try
        {
            MotionProfile profile = ReadProfile(LegacyDefaultProfilePath, strictCurrentSchema: true);
            profile = NormalizeLoadedProfileWithoutDiscardingOnPersistFailure(profile, persistNormalization: false);
            try
            {
                Save(profile);
                TryLogInfo($"Imported the legacy Roaming Profile read-only into the machine-local Service cache; legacy file preserved unchanged: {LegacyDefaultProfilePath}");
            }
            catch (Exception ex)
            {
                TryLogError("Legacy Roaming Profile was read successfully, but writing the new Service cache failed; this session will continue using the validated in-memory profile.", ex);
            }
            return profile;
        }
        catch (UnsupportedFutureProfileSchemaException ex)
        {
            TryLogError(ex.Message + " Legacy Roaming file is read-only historical cache; ignore it and wait for the GUI-authoritative Workspace to rebuild the Local cache.", ex);
            return MotionProfile.CreateDefault();
        }
        catch (PersistedResourceBudgetException ex)
        {
            TryLogError("Legacy Roaming Profile exceeds the model resource budget; it is read-only historical cache, so ignore it and wait for the GUI-authoritative Workspace to rebuild the Local cache.", ex);
            return MotionProfile.CreateDefault();
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
        {
            string backup = "（证据副本创建失败）";
            try { backup = SafeJsonFile.CopyEvidence(LegacyDefaultProfilePath, "legacy_invalid"); } catch { }
            TryLogError($"Legacy Roaming Profile is invalid; the legacy file is not overwritten. Evidence: {backup}.", ex);
            return MotionProfile.CreateDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryLogError("Legacy Roaming Profile is temporarily unreadable; it is no longer user authority, so ignore this historical cache and allow the GUI to rebuild the Local cache later.", ex);
            return MotionProfile.CreateDefault();
        }
    }

    private MotionProfile NormalizeLoadedProfileWithoutDiscardingOnPersistFailure(
        MotionProfile profile,
        bool persistNormalization = true)
    {
        bool migrated = NormalizeLegacyWirelessAllocation(profile);
        bool normalizedFormalAllocation = WirelessReportRatePolicy.NormalizeFormalAllocation(profile);
        profile.Validate();

        if (persistNormalization && (migrated || normalizedFormalAllocation))
        {
            try
            {
                Save(profile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A validated transform remains authoritative for this session even if the
                // normalized representation cannot be persisted right now.
                TryLogError("MotionProfile was normalized in memory, but persisting the normalized representation failed; this session will continue using the validated profile without falling back to defaults.", ex);
            }
        }

        if (migrated)
        {
            TryLogInfo("Legacy wireless rate settings were compatibility-migrated.");
        }
        if (normalizedFormalAllocation)
        {
            TryLogInfo(
                $"PadLab formal wireless scheduling is fixed at " +
                $"{WirelessReportRatePolicy.FormalMotionRateHz}/" +
                $"{WirelessReportRatePolicy.FormalSpecialRateHz}Hz.");
        }
        TryLogInfo($"Loaded Service Profile cache: {DefaultProfilePath}");
        return profile;
    }

    private MotionProfile ReadProfile(string path, bool strictCurrentSchema)
    {
        string json = SafeJsonFile.ReadAllTextBounded(path);
        int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
        if (schemaVersion > CurrentSchemaVersion)
        {
            throw new UnsupportedFutureProfileSchemaException(
                $"检测到未来 MotionProfile Schema {schemaVersion}；当前仅支持 Schema {CurrentSchemaVersion}。");
        }
        if (schemaVersion < 1)
        {
            throw new InvalidDataException($"不支持的 MotionProfile Schema：{schemaVersion}。");
        }

        MotionProfile profile;
        try
        {
            profile = JsonSerializer.Deserialize<MotionProfile>(
                json,
                strictCurrentSchema ? _currentJsonOptions : _legacyJsonOptions)
                ?? throw new InvalidDataException("配置文件为空。");
        }
        catch (JsonException ex) when (strictCurrentSchema)
        {
            throw new CurrentSchemaIncompatibleException(
                "MotionProfile JSON/Schema header 有效，但当前 Schema 的字段形状无法由本版本完整理解；为避免降级覆盖，必须只读处理。",
                ex);
        }
        if (profile.SchemaVersion != schemaVersion)
        {
            throw new InvalidDataException("MotionProfile schemaVersion 预检结果与反序列化结果不一致。");
        }
        profile.Validate();
        ValidatePersistedResourceBudget(profile);
        return profile.CloneValidated();
    }

    private bool TryRecoverMissingCanonical(out MotionProfile profile)
    {
        IEnumerable<string> stagingCandidates;
        try
        {
            stagingCandidates = SafeJsonFile.EnumerateStagingCandidates(DefaultProfilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _writeBlockReason = "canonical 已确认缺失，但无法确认 Profile staging 状态；禁止创建替代 canonical。";
            TryLogError(_writeBlockReason, ex);
            profile = MotionProfile.CreateDefault();
            return true;
        }

        foreach (string stagingPath in stagingCandidates)
        {
            try
            {
                MotionProfile candidate = ReadProfile(stagingPath, strictCurrentSchema: true);
                _canonicalTrusted = false;
                Save(candidate);
                SafeJsonFile.BestEffortDelete(stagingPath);
                TryLogInfo($"Restored Service Profile cache from a complete staging file at startup: {stagingPath}");
                profile = candidate;
                return true;
            }
            catch (Exception ex) when (ex is UnsupportedFutureProfileSchemaException or CurrentSchemaIncompatibleException or JsonFileTooLargeException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                _writeBlockReason = $"canonical 缺失，但发现不可由当前版本安全降级处理的 Profile staging：{stagingPath}；禁止创建旧 canonical。";
                TryLogError(_writeBlockReason, ex);
                profile = MotionProfile.CreateDefault();
                return true;
            }
            catch (IOException ex)
            {
                _writeBlockReason = $"canonical 缺失，读取最新 Profile staging 发生 I/O 错误：{stagingPath}；为避免架空崩溃前数据，禁止创建旧 canonical。";
                TryLogError(_writeBlockReason, ex);
                profile = MotionProfile.CreateDefault();
                return true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError($"Ignoring confirmed corrupt/incomplete Service Profile staging file: {stagingPath}", ex);
            }
        }

        string previousGoodPath = SafeJsonFile.GetPreviousGoodPath(DefaultProfilePath);
        PersistedPathProbe previousGoodProbe = SafeJsonFile.ProbePath(previousGoodPath);
        if (previousGoodProbe.Presence == PersistedPathPresence.Unknown)
        {
            _writeBlockReason = "canonical 已确认缺失，但无法确认 Profile previous-good 状态；禁止创建替代 canonical。";
            TryLogError(_writeBlockReason, previousGoodProbe.Error);
            profile = MotionProfile.CreateDefault();
            return true;
        }
        if (previousGoodProbe.Presence == PersistedPathPresence.Present)
        {
            try
            {
                MotionProfile previousGood = ReadProfile(previousGoodPath, strictCurrentSchema: true);
                _canonicalTrusted = false;
                Save(previousGood);
                TryLogInfo("Canonical Service Profile cache is absent; restored from validated previous-good.");
                profile = previousGood;
                return true;
            }
            catch (Exception ex) when (ex is UnsupportedFutureProfileSchemaException or CurrentSchemaIncompatibleException or JsonFileTooLargeException or UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                _writeBlockReason = "canonical 缺失，而 Profile previous-good 不能由当前版本安全解释；禁止创建旧 canonical。";
                TryLogError(_writeBlockReason, ex);
                profile = MotionProfile.CreateDefault();
                return true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError("Service Profile previous-good is confirmed corrupt and will not be used.", ex);
            }
        }

        profile = null!;
        return false;
    }

    private MotionProfile? TryLoadPreviousGoodReadOnly()
    {
        string path = SafeJsonFile.GetPreviousGoodPath(DefaultProfilePath);
        PersistedPathProbe probe = SafeJsonFile.ProbePath(path);
        if (probe.Presence == PersistedPathPresence.ConfirmedAbsent)
        {
            return null;
        }
        if (probe.Presence == PersistedPathPresence.Unknown)
        {
            _writeBlockReason = "无法确认 Service Profile previous-good 状态；为避免把暂时不可见的恢复源当成缺失，本次会话禁止覆盖 canonical。";
            TryLogError(_writeBlockReason, probe.Error);
            return null;
        }
        try
        {
            return ReadProfile(path, strictCurrentSchema: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _writeBlockReason = "Service Profile previous-good 暂时无法读取；为避免把恢复源读取故障当成缺失，本次会话禁止覆盖 canonical。";
            TryLogError(_writeBlockReason, ex);
            return null;
        }
        catch (Exception ex)
        {
            TryLogError("Service Profile previous-good could not be validated and will not be used.", ex);
            return null;
        }
    }

    private static void ValidatePersistedResourceBudget(MotionProfile profile)
    {
        if ((profile.Name?.Length ?? 0) > MaximumProfileNameLength)
        {
            throw new PersistedResourceBudgetException($"MotionProfile 名称长度超过限制 {MaximumProfileNameLength}。");
        }
        if ((profile.AssociatedProcesses?.Count ?? 0) > MaximumAssociatedProcesses)
        {
            throw new PersistedResourceBudgetException($"MotionProfile AssociatedProcesses 数量超过限制 {MaximumAssociatedProcesses}。");
        }
        foreach (string process in profile.AssociatedProcesses ?? new List<string>())
        {
            if ((process?.Length ?? 0) > MaximumAssociatedProcessLength)
            {
                throw new PersistedResourceBudgetException($"MotionProfile AssociatedProcesses 单项长度超过限制 {MaximumAssociatedProcessLength}。");
            }
        }
    }

    private static bool NormalizeLegacyWirelessAllocation(MotionProfile profile)
    {
        if (profile.WirelessEp0BudgetHz != WirelessReportRatePolicy.TotalBudgetHz ||
            profile.WirelessMotionRateHz + profile.WirelessSpecialRateHz != WirelessReportRatePolicy.TotalBudgetHz)
        {
            return false;
        }

        if (profile.WirelessMotionRateHz is < 100 or > 270 ||
            profile.WirelessSpecialRateHz is < 60 or > 230)
        {
            return false;
        }

        if (profile.WirelessMotionRateHz % 10 == 0 &&
            profile.WirelessSpecialRateHz % 10 == 0)
        {
            return false;
        }

        if (profile.WirelessMotionRateHz % 5 != 0 ||
            profile.WirelessSpecialRateHz % 5 != 0)
        {
            return false;
        }

        int motion = Math.Clamp(
            (profile.WirelessMotionRateHz / 10) * 10,
            100,
            270);
        profile.WirelessMotionRateHz = motion;
        profile.WirelessSpecialRateHz = WirelessReportRatePolicy.TotalBudgetHz - motion;
        return true;
    }

    public async Task<PreparedProfileSave> PrepareSaveAsync(MotionProfile profile, CancellationToken cancellationToken = default)
    {
        await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return PrepareSaveOwned(profile);
        }
        catch
        {
            _saveGate.Release();
            throw;
        }
    }

    public void Save(MotionProfile profile)
    {
        _saveGate.Wait();
        PreparedProfileSave? prepared = null;
        try
        {
            prepared = PrepareSaveOwned(profile);
            prepared.Commit();
        }
        finally
        {
            if (prepared is not null)
            {
                prepared.Dispose();
            }
            else
            {
                _saveGate.Release();
            }
        }
    }

    private PreparedProfileSave PrepareSaveOwned(MotionProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(_writeBlockReason))
        {
            throw new IOException("MotionProfile 持久化处于只读保护状态：" + _writeBlockReason);
        }

        profile.Validate();
        ValidatePersistedResourceBudget(profile);
        profile.ModifiedAt = DateTimeOffset.Now;
        MotionProfile persisted = profile.CloneValidated();
        persisted.MotionInputEnabled = false;
        Directory.CreateDirectory(ProfilesDirectory);
        string json = JsonSerializer.Serialize(persisted, _currentJsonOptions);
        PreparedJsonWrite write = SafeJsonFile.PrepareAtomicWrite(
            DefaultProfilePath,
            json,
            preservePreviousGood: _canonicalTrusted);
        return new PreparedProfileSave(this, write);
    }

    private void CommitPrepared(PreparedProfileSave prepared)
    {
        prepared.Write.Commit();
        _canonicalTrusted = true;
        TryLogInfo($"Service Profile cache saved: {DefaultProfilePath}");
    }

    private void ReleasePrepared(PreparedProfileSave prepared)
    {
        prepared.Write.Dispose();
        _saveGate.Release();
    }

    private MotionProfile LoadReadOnlyFallback(Exception ex)
    {
        _writeBlockReason = "Service Profile cache 读取发生 I/O/权限错误；为避免把临时读取故障误判为坏文件，本次会话禁止覆盖原配置。";
        TryLogError(_writeBlockReason, ex);
        return TryLoadPreviousGoodReadOnly() ?? MotionProfile.CreateDefault();
    }

    private void TryLogInfo(string message)
    {
        try { _log.Info(message); } catch { }
    }

    private void TryLogError(string message, Exception? ex)
    {
        try { _log.Error(message, ex); } catch { }
    }

    public sealed class PreparedProfileSave : IDisposable
    {
        private ProfileRepository? _owner;

        internal PreparedProfileSave(ProfileRepository owner, PreparedJsonWrite write)
        {
            _owner = owner;
            Write = write;
        }

        internal PreparedJsonWrite Write { get; }

        public void Commit()
        {
            ProfileRepository owner = _owner ?? throw new ObjectDisposedException(nameof(PreparedProfileSave));
            owner.CommitPrepared(this);
        }

        public void Dispose()
        {
            ProfileRepository? owner = Interlocked.Exchange(ref _owner, null);
            owner?.ReleasePrepared(this);
        }
    }

    private sealed class PersistedResourceBudgetException : PersistedDataException
    {
        public PersistedResourceBudgetException(string message) : base(message) { }
    }

    private sealed class UnsupportedFutureProfileSchemaException : PersistedDataException
    {
        public UnsupportedFutureProfileSchemaException(string message) : base(message) { }
    }
}
