// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using D10Motion.Core.Infrastructure;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.Profiles;

public sealed class InputMappingRepository
{
    private const long MaximumMappingBytes = 16 * 1024 * 1024;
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

    public InputMappingRepository(LogService log)
    {
        RootDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PadLab",
            "service-cache");
        LegacyRootDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "D10MotionControl");
        _log = log;

        MappingPath = Path.Combine(RootDirectory, "InputMapping.v22.json");
        RoamingCurrentMappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v17.json");
        PreviousMappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v16.json");
        V15MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v15.json");
        V14MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v14.json");
        V13MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v13.json");
        V12MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v12.json");
        V11MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v11.json");
        V10MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v10.json");
        V9MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v9.json");
        V8MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v8.json");
        V7MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v7.json");
        V6MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v6.json");
        Mouse2Alpha1MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v5.json");
        AnalogMode1MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v4.json");
        Keyboard2MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v3.json");
        LegacyMappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.json");
        Keyboard1MappingPath = Path.Combine(LegacyRootDirectory, "InputMapping.v2.json");
    }

    public string RootDirectory { get; }
    public string LegacyRootDirectory { get; }
    public string MappingPath { get; }
    public string RoamingCurrentMappingPath { get; }
    public string PreviousMappingPath { get; }
    public string V15MappingPath { get; }
    public string V14MappingPath { get; }
    public string V13MappingPath { get; }
    public string V12MappingPath { get; }
    public string V11MappingPath { get; }
    public string V10MappingPath { get; }
    public string V9MappingPath { get; }
    public string V8MappingPath { get; }
    public string V7MappingPath { get; }
    public string V6MappingPath { get; }
    public string Mouse2Alpha1MappingPath { get; }
    public string AnalogMode1MappingPath { get; }
    public string LegacyMappingPath { get; }
    public string Keyboard1MappingPath { get; }
    public string Keyboard2MappingPath { get; }

    public InputMappingProfile LoadOrCreateDefault()
    {
        _writeBlockReason = null;
        _canonicalTrusted = false;
        try
        {
            Directory.CreateDirectory(RootDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _writeBlockReason = "Service InputMapping cache 目录不可写；本次会话只使用内存默认映射，等待 GUI 权威配置重新对账。";
            TryLogError(_writeBlockReason, ex);
            return InputMappingProfile.CreateDefault();
        }

        PersistedPathProbe canonicalProbe = SafeJsonFile.ProbePath(MappingPath);
        if (canonicalProbe.Presence == PersistedPathPresence.Present)
        {
            return LoadCurrentOrFallback();
        }
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            _writeBlockReason = "无法确认 Service InputMapping canonical 是否存在；为避免把暂时不可见的数据当成缺失，本次会话禁止迁移、创建或覆盖。";
            TryLogError(_writeBlockReason, canonicalProbe.Error);
            return InputMappingProfile.CreateDefault();
        }

        if (TryRecoverMissingCanonical(out InputMappingProfile recovered))
        {
            return recovered;
        }

        foreach ((string Path, int ExpectedSchema) migration in new[]
        {
            (Path.Combine(RootDirectory, "InputMapping.v21.json"), 21),
            (Path.Combine(RootDirectory, "InputMapping.v20.json"), 20),
            (Path.Combine(RootDirectory, "InputMapping.v19.json"), 19),
            (Path.Combine(RootDirectory, "InputMapping.v18.json"), 18),
            (Path.Combine(RootDirectory, "InputMapping.v17.json"), 17),
            (RoamingCurrentMappingPath, 17),
            (PreviousMappingPath, 16),
            (V15MappingPath, 15),
            (V14MappingPath, 14),
            (V13MappingPath, 13),
            (V12MappingPath, 12),
            (V11MappingPath, 11),
            (V10MappingPath, 10),
            (V9MappingPath, 9),
            (V8MappingPath, 8),
            (V7MappingPath, 7),
            (V6MappingPath, 6),
            (Mouse2Alpha1MappingPath, 5),
            (AnalogMode1MappingPath, 4),
            (Keyboard2MappingPath, 3),
            (Keyboard1MappingPath, 2),
            (LegacyMappingPath, 1)
        })
        {
            PersistedPathProbe migrationProbe = SafeJsonFile.ProbePath(migration.Path);
            if (migrationProbe.Presence == PersistedPathPresence.ConfirmedAbsent)
            {
                continue;
            }
            if (migrationProbe.Presence == PersistedPathPresence.Unknown)
            {
                return StopMigrationOnTransientReadFailure(
                    migration.Path,
                    migrationProbe.Error ?? new IOException("无法确认迁移源状态。"));
            }

            InputMappingProfile migrated;
            try
            {
                migrated = ReadProfile(
                    migration.Path,
                    strictCurrentSchema: migration.ExpectedSchema >= 17);
                if (migrated.SchemaVersion != migration.ExpectedSchema)
                {
                    throw new InvalidDataException(
                        $"旧配置版本不是预期的 Schema {migration.ExpectedSchema}：{migrated.SchemaVersion}。");
                }

                if (migrated.SchemaVersion < InputMappingProfile.CurrentSchemaVersion)
                {
                    migrated.UpgradeToCurrentSchema();
                }
                migrated.ModifiedAt = DateTimeOffset.Now;
                migrated.Validate();
            }
            catch (UnsupportedFutureMappingSchemaException ex)
            {
                if (string.Equals(migration.Path, RoamingCurrentMappingPath, StringComparison.OrdinalIgnoreCase))
                {
                    TryLogError("Legacy Roaming v17 is historical Service cache only; a future Schema was detected, so ignore it and wait for the GUI-authoritative Workspace to rebuild the Local cache.", ex);
                    return InputMappingProfile.CreateDefault();
                }
                _writeBlockReason = $"最新显式迁移源包含未来 Schema：{migration.Path}";
                TryLogError(_writeBlockReason + "; migration stops and writes are blocked for this session to avoid falling back to older data.", ex);
                return InputMappingProfile.CreateDefault();
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                if (string.Equals(migration.Path, RoamingCurrentMappingPath, StringComparison.OrdinalIgnoreCase))
                {
                    TryLogError("Legacy Roaming v17 current-schema field shape is incompatible with this version; it is not user authority, so ignore it and wait for the GUI to rebuild the Local cache.", ex);
                    return InputMappingProfile.CreateDefault();
                }
                _writeBlockReason = ex.Message;
                TryLogError(_writeBlockReason, ex);
                return InputMappingProfile.CreateDefault();
            }
            catch (JsonFileTooLargeException ex)
            {
                if (string.Equals(migration.Path, RoamingCurrentMappingPath, StringComparison.OrdinalIgnoreCase))
                {
                    TryLogError("Legacy Roaming v17 exceeds the safe size budget; it is historical Service cache only, so ignore it and wait for the GUI to rebuild the Local cache.", ex);
                    return InputMappingProfile.CreateDefault();
                }
                _writeBlockReason = $"最新可用旧版按键映射超过安全大小预算：{migration.Path}；本次会话停止迁移并禁止写入。";
                TryLogError(_writeBlockReason, ex);
                return InputMappingProfile.CreateDefault();
            }
            catch (UnauthorizedAccessException ex)
            {
                if (string.Equals(migration.Path, RoamingCurrentMappingPath, StringComparison.OrdinalIgnoreCase))
                {
                    TryLogError("Legacy Roaming v17 is temporarily unreadable; it is not user authority, so ignore it and wait for the GUI to rebuild the Local cache.", ex);
                    return InputMappingProfile.CreateDefault();
                }
                return StopMigrationOnTransientReadFailure(migration.Path, ex);
            }
            catch (IOException ex)
            {
                if (string.Equals(migration.Path, RoamingCurrentMappingPath, StringComparison.OrdinalIgnoreCase))
                {
                    TryLogError("Legacy Roaming v17 is temporarily unreadable; it is not user authority, so ignore it and wait for the GUI to rebuild the Local cache.", ex);
                    return InputMappingProfile.CreateDefault();
                }
                return StopMigrationOnTransientReadFailure(migration.Path, ex);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                string backup = "（证据副本创建失败）";
                try { backup = SafeJsonFile.CopyEvidence(migration.Path, "migration_failed"); } catch { }
                if (string.Equals(migration.Path, RoamingCurrentMappingPath, StringComparison.OrdinalIgnoreCase))
                {
                    TryLogError($"Legacy Roaming v17 is invalid; it is not user authority, so no fallback to an older cache is attempted. Evidence copy: {backup}", ex);
                    return InputMappingProfile.CreateDefault();
                }
                TryLogError($"Legacy input mapping is invalid; continuing with the next older migration source. Evidence copy: {backup}", ex);
                continue;
            }

            try
            {
                Save(migrated);
            }
            catch (Exception ex)
            {
                TryLogError(
                    $"Input mapping was successfully migrated from {migration.Path} to Schema {InputMappingProfile.CurrentSchemaVersion}, " +
                    "but persisting the machine-local cache failed; this session uses the latest migrated result and will not try older sources.",
                    ex);
                return migrated.CloneValidated();
            }

            TryLogInfo($"Migrated from a read-only legacy configuration to machine-local Schema {InputMappingProfile.CurrentSchemaVersion}; legacy file preserved unchanged: {migration.Path}");
            return migrated.CloneValidated();
        }

        InputMappingProfile created = InputMappingProfile.CreateDefault();
        try
        {
            Save(created);
            TryLogInfo($"Created machine-local default input-mapping cache: {MappingPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _writeBlockReason = "首次创建 Service InputMapping cache 失败；本次会话使用内存默认映射。";
            TryLogError(_writeBlockReason, ex);
        }
        return created;
    }

    public async Task<PreparedMappingSave> PrepareSaveAsync(InputMappingProfile profile, CancellationToken cancellationToken = default)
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

    public void Save(InputMappingProfile profile)
    {
        _saveGate.Wait();
        PreparedMappingSave? prepared = null;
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

    private PreparedMappingSave PrepareSaveOwned(InputMappingProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(_writeBlockReason))
        {
            throw new IOException("InputMapping 持久化处于只读保护状态：" + _writeBlockReason);
        }

        ArgumentNullException.ThrowIfNull(profile);
        profile.SchemaVersion = InputMappingProfile.CurrentSchemaVersion;
        profile.ModifiedAt = DateTimeOffset.Now;
        InputMappingProfile persisted = profile.CloneValidated();
        persisted.SchemaVersion = InputMappingProfile.CurrentSchemaVersion;
        persisted.Validate();
        Directory.CreateDirectory(RootDirectory);
        string json = JsonSerializer.Serialize(persisted, _currentJsonOptions);
        PreparedJsonWrite write = SafeJsonFile.PrepareAtomicWrite(
            MappingPath,
            json,
            preservePreviousGood: _canonicalTrusted);
        return new PreparedMappingSave(this, write);
    }

    private void CommitPrepared(PreparedMappingSave prepared)
    {
        prepared.Write.Commit();
        _canonicalTrusted = true;
        TryLogInfo($"Service InputMapping cache saved: {MappingPath}");
    }

    private void ReleasePrepared(PreparedMappingSave prepared)
    {
        prepared.Write.Dispose();
        _saveGate.Release();
    }

    private InputMappingProfile LoadCurrentOrFallback()
    {
        try
        {
            InputMappingProfile profile = ReadProfile(MappingPath, strictCurrentSchema: true);
            if (profile.SchemaVersion != InputMappingProfile.CurrentSchemaVersion)
            {
                throw new InvalidDataException(
                    $"当前 v22 配置文件的 SchemaVersion 应为 {InputMappingProfile.CurrentSchemaVersion}，实际为 {profile.SchemaVersion}。");
            }

            _canonicalTrusted = true;
            TryLogInfo($"Loaded Service InputMapping cache: {MappingPath}");
            return profile;
        }
        catch (UnsupportedFutureMappingSchemaException ex)
        {
            _writeBlockReason = ex.Message;
            TryLogError(_writeBlockReason + " Raw reason preserved above; this session will not write the current mapping cache to avoid overwriting newer data.", ex);
            return InputMappingProfile.CreateDefault();
        }
        catch (CurrentSchemaIncompatibleException ex)
        {
            _writeBlockReason = ex.Message;
            TryLogError(_writeBlockReason + " The current canonical file remains unchanged; this session will not overwrite it.", ex);
            return TryLoadPreviousGoodReadOnly() ?? InputMappingProfile.CreateDefault();
        }
        catch (JsonFileTooLargeException ex)
        {
            _writeBlockReason = "当前按键映射 cache 超过安全大小预算；原文件保持不变，本次会话禁止覆盖。";
            TryLogError(_writeBlockReason, ex);
            return TryLoadPreviousGoodReadOnly() ?? InputMappingProfile.CreateDefault();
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
                backup = SafeJsonFile.CopyEvidence(MappingPath, "invalid");
            }
            catch (Exception backupEx)
            {
                _writeBlockReason = "当前按键映射 cache 无效，且无法创建证据备份；为避免破坏原文件，本次会话禁止写入。";
                TryLogError(_writeBlockReason, backupEx);
                return TryLoadPreviousGoodReadOnly() ?? InputMappingProfile.CreateDefault();
            }

            TryLogError($"Input-mapping cache is invalid; evidence copy preserved: {backup}.", ex);
            InputMappingProfile? previousGood = TryLoadPreviousGoodReadOnly();
            if (previousGood is not null)
            {
                try
                {
                    _canonicalTrusted = false;
                    Save(previousGood);
                    TryLogInfo("Restored Service InputMapping cache from validated previous-good.");
                }
                catch (Exception restoreEx)
                {
                    _writeBlockReason = "已读取 InputMapping previous-good，但恢复 canonical 失败；本次会话继续只读使用 previous-good。";
                    TryLogError(_writeBlockReason, restoreEx);
                }
                return previousGood;
            }

            InputMappingProfile fallback = InputMappingProfile.CreateDefault();
            try
            {
                _canonicalTrusted = false;
                Save(fallback);
            }
            catch (Exception saveEx)
            {
                _writeBlockReason = "InputMapping cache 已确认损坏，但默认映射恢复写盘失败；本次会话只使用内存默认映射。";
                TryLogError(_writeBlockReason, saveEx);
            }
            return fallback;
        }
    }

    private InputMappingProfile ReadProfile(string path, bool strictCurrentSchema)
    {
        string json = SafeJsonFile.ReadAllTextBounded(path, MaximumMappingBytes);
        int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
        if (schemaVersion > InputMappingProfile.CurrentSchemaVersion)
        {
            throw new UnsupportedFutureMappingSchemaException(
                $"检测到未来 InputMapping Schema {schemaVersion}；当前仅支持到 Schema {InputMappingProfile.CurrentSchemaVersion}。");
        }
        if (schemaVersion < 1)
        {
            throw new InvalidDataException($"不支持的按键配置版本：{schemaVersion}。");
        }

        InputMappingProfile profile;
        bool strict = strictCurrentSchema && schemaVersion >= 17;
        try
        {
            profile = JsonSerializer.Deserialize<InputMappingProfile>(
                json,
                strict ? _currentJsonOptions : _legacyJsonOptions)
                ?? throw new InvalidDataException("按键映射文件为空。");
        }
        catch (JsonException ex) when (strict)
        {
            throw new CurrentSchemaIncompatibleException(
                "InputMapping JSON/Schema header 有效，但当前 Schema 的字段形状无法由本版本完整理解；为避免降级覆盖，必须只读处理。",
                ex);
        }

        if (profile.SchemaVersion != schemaVersion)
        {
            throw new InvalidDataException("按键映射 schemaVersion 预检结果与反序列化结果不一致。");
        }

        if (profile.SchemaVersion == InputMappingProfile.CurrentSchemaVersion)
        {
            profile.Validate();
        }

        return profile;
    }

    private bool TryRecoverMissingCanonical(out InputMappingProfile profile)
    {
        IEnumerable<string> stagingCandidates;
        try
        {
            stagingCandidates = SafeJsonFile.EnumerateStagingCandidates(MappingPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _writeBlockReason = "canonical 已确认缺失，但无法确认 InputMapping staging 状态；禁止创建替代 canonical。";
            TryLogError(_writeBlockReason, ex);
            profile = InputMappingProfile.CreateDefault();
            return true;
        }

        foreach (string stagingPath in stagingCandidates)
        {
            try
            {
                InputMappingProfile candidate = ReadProfile(stagingPath, strictCurrentSchema: true);
                if (candidate.SchemaVersion != InputMappingProfile.CurrentSchemaVersion)
                {
                    continue;
                }
                _canonicalTrusted = false;
                Save(candidate);
                SafeJsonFile.BestEffortDelete(stagingPath);
                TryLogInfo($"Restored Service InputMapping cache from a complete staging file at startup: {stagingPath}");
                profile = candidate;
                return true;
            }
            catch (Exception ex) when (ex is UnsupportedFutureMappingSchemaException or CurrentSchemaIncompatibleException or JsonFileTooLargeException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                _writeBlockReason = $"canonical 缺失，但发现不可由当前版本安全降级处理的 InputMapping staging：{stagingPath}；禁止创建旧 canonical。";
                TryLogError(_writeBlockReason, ex);
                profile = InputMappingProfile.CreateDefault();
                return true;
            }
            catch (IOException ex)
            {
                _writeBlockReason = $"canonical 缺失，读取最新 InputMapping staging 发生 I/O 错误：{stagingPath}；为避免架空崩溃前数据，禁止创建旧 canonical。";
                TryLogError(_writeBlockReason, ex);
                profile = InputMappingProfile.CreateDefault();
                return true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError($"Ignoring confirmed corrupt/incomplete InputMapping staging file: {stagingPath}", ex);
            }
        }

        string previousGoodPath = SafeJsonFile.GetPreviousGoodPath(MappingPath);
        PersistedPathProbe previousGoodProbe = SafeJsonFile.ProbePath(previousGoodPath);
        if (previousGoodProbe.Presence == PersistedPathPresence.Unknown)
        {
            _writeBlockReason = "canonical 已确认缺失，但无法确认 InputMapping previous-good 状态；禁止创建替代 canonical。";
            TryLogError(_writeBlockReason, previousGoodProbe.Error);
            profile = InputMappingProfile.CreateDefault();
            return true;
        }
        if (previousGoodProbe.Presence == PersistedPathPresence.Present)
        {
            try
            {
                InputMappingProfile previousGood = ReadProfile(previousGoodPath, strictCurrentSchema: true);
                if (previousGood.SchemaVersion != InputMappingProfile.CurrentSchemaVersion)
                {
                    throw new InvalidDataException("InputMapping previous-good 不是当前 Schema。");
                }
                _canonicalTrusted = false;
                Save(previousGood);
                TryLogInfo("Canonical Service InputMapping cache is absent; restored from validated previous-good.");
                profile = previousGood;
                return true;
            }
            catch (Exception ex) when (ex is UnsupportedFutureMappingSchemaException or CurrentSchemaIncompatibleException or JsonFileTooLargeException or UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                _writeBlockReason = "canonical 缺失，而 InputMapping previous-good 不能由当前版本安全解释；禁止创建旧 canonical。";
                TryLogError(_writeBlockReason, ex);
                profile = InputMappingProfile.CreateDefault();
                return true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                TryLogError("InputMapping previous-good is confirmed corrupt and will not be used.", ex);
            }
        }

        profile = null!;
        return false;
    }

    private InputMappingProfile? TryLoadPreviousGoodReadOnly()
    {
        string path = SafeJsonFile.GetPreviousGoodPath(MappingPath);
        PersistedPathProbe probe = SafeJsonFile.ProbePath(path);
        if (probe.Presence == PersistedPathPresence.ConfirmedAbsent)
        {
            return null;
        }
        if (probe.Presence == PersistedPathPresence.Unknown)
        {
            _writeBlockReason = "无法确认 Service InputMapping previous-good 状态；为避免把暂时不可见的恢复源当成缺失，本次会话禁止覆盖 canonical。";
            TryLogError(_writeBlockReason, probe.Error);
            return null;
        }
        try
        {
            InputMappingProfile profile = ReadProfile(path, strictCurrentSchema: true);
            return profile.SchemaVersion == InputMappingProfile.CurrentSchemaVersion ? profile : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _writeBlockReason = "Service InputMapping previous-good 暂时无法读取；为避免把恢复源读取故障当成缺失，本次会话禁止覆盖 canonical。";
            TryLogError(_writeBlockReason, ex);
            return null;
        }
        catch (Exception ex)
        {
            TryLogError("Service InputMapping previous-good could not be validated and will not be used.", ex);
            return null;
        }
    }

    private InputMappingProfile LoadReadOnlyFallback(Exception ex)
    {
        _writeBlockReason = "当前按键映射 cache 读取发生 I/O/权限错误；为避免把临时读取故障误判为坏文件，本次会话禁止覆盖原配置。";
        TryLogError(_writeBlockReason, ex);
        return TryLoadPreviousGoodReadOnly() ?? InputMappingProfile.CreateDefault();
    }

    private InputMappingProfile StopMigrationOnTransientReadFailure(string path, Exception ex)
    {
        _writeBlockReason = $"读取最新可用旧版按键映射失败：{path}；为避免降级到更旧数据，本次会话停止迁移并禁止写入。";
        TryLogError(_writeBlockReason, ex);
        return InputMappingProfile.CreateDefault();
    }

    private void TryLogInfo(string message)
    {
        try { _log.Info(message); } catch { }
    }

    private void TryLogError(string message, Exception? ex)
    {
        try { _log.Error(message, ex); } catch { }
    }

    public sealed class PreparedMappingSave : IDisposable
    {
        private InputMappingRepository? _owner;

        internal PreparedMappingSave(InputMappingRepository owner, PreparedJsonWrite write)
        {
            _owner = owner;
            Write = write;
        }

        internal PreparedJsonWrite Write { get; }

        public void Commit()
        {
            InputMappingRepository owner = _owner ?? throw new ObjectDisposedException(nameof(PreparedMappingSave));
            owner.CommitPrepared(this);
        }

        public void Dispose()
        {
            InputMappingRepository? owner = Interlocked.Exchange(ref _owner, null);
            owner?.ReleasePrepared(this);
        }
    }

    private sealed class UnsupportedFutureMappingSchemaException : PersistedDataException
    {
        public UnsupportedFutureMappingSchemaException(string message) : base(message) { }
    }
}
