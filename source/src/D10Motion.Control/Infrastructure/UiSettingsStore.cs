// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.IO;
using System.Text.Json;

namespace D10MotionControl.Infrastructure;

public enum MainWindowCloseBehavior
{
    // Retained only so B0.3 settings files can be migrated safely.
    Ask,
    ExitApplication,
    MinimizeToTray
}

public sealed class UiSettings
{
    public int SchemaVersion { get; set; } = UiSettingsStore.CurrentSchemaVersion;
    public MainWindowCloseBehavior CloseBehavior { get; set; } = MainWindowCloseBehavior.MinimizeToTray;
    public bool SuppressClosePrompt { get; set; }
    public bool DarkModeEnabled { get; set; }
}

internal readonly record struct PreviousLocalJsonCandidateSet(
    PersistedPathPresence CanonicalPresence,
    IReadOnlyList<string> Paths);

internal static class PreviousLocalJsonCandidates
{
    internal static PreviousLocalJsonCandidateSet Enumerate(string canonicalPath)
    {
        PersistedPathProbe canonicalProbe = SafeJsonFile.ProbePath(canonicalPath);
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            throw new IOException("无法确认上一代 Local canonical 状态：" + canonicalPath, canonicalProbe.Error);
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
            throw new IOException("无法确认上一代 Local previous-good 状态：" + previousGoodPath, previousGoodProbe.Error);
        }
        if (previousGoodProbe.Presence == PersistedPathPresence.Present)
        {
            paths.Add(previousGoodPath);
        }

        return new PreviousLocalJsonCandidateSet(canonicalProbe.Presence, paths);
    }
}

public sealed class UiSettingsStore
{
    public const int CurrentSchemaVersion = 1;
    private const long MaximumSettingsBytes = 256 * 1024;

    private static readonly JsonSerializerOptions CurrentJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private static readonly JsonSerializerOptions LegacyJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _previousV5SettingsPath;
    private readonly string _previousLocalSettingsPath;
    private readonly string _legacySettingsPath;
    private string? _writeBlockReason;
    private bool _canonicalTrusted;

    public UiSettingsStore()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        SettingsPath = Path.Combine(localAppData, "PadLab", "ui-settings.v1.json");
        _previousV5SettingsPath = Path.Combine(localAppData, "PadLab", "V5", "ui-settings.v1.json");
        _previousLocalSettingsPath = Path.Combine(localAppData, "D10MotionControl", "ui-settings.v1.json");

        var roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _legacySettingsPath = Path.Combine(roamingAppData, "D10MotionControl", "ui-settings.json");
    }

    public string SettingsPath { get; }

    public UiSettings Load()
    {
        _writeBlockReason = null;
        _canonicalTrusted = false;

        PersistedPathProbe canonicalProbe = SafeJsonFile.ProbePath(SettingsPath);
        if (canonicalProbe.Presence == PersistedPathPresence.Present)
        {
            return LoadCurrentOrSafeFallback(SettingsPath);
        }
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            _writeBlockReason = "无法确认 UiSettings canonical 是否存在；为避免把暂时不可见的数据当成缺失，本次会话禁止迁移、创建或覆盖。";
            return new UiSettings();
        }

        if (TryRecoverMissingCanonical(out UiSettings recovered))
        {
            return recovered;
        }

        if (TryImportPreviousLocal(_previousV5SettingsPath, out UiSettings previousV5))
        {
            return previousV5;
        }

        if (TryImportPreviousLocal(_previousLocalSettingsPath, out UiSettings previousLocal))
        {
            return previousLocal;
        }

        PersistedPathProbe legacyProbe = SafeJsonFile.ProbePath(_legacySettingsPath);
        if (legacyProbe.Presence == PersistedPathPresence.Present)
        {
            return LoadLegacyOrSafeFallback(_legacySettingsPath);
        }
        if (legacyProbe.Presence == PersistedPathPresence.Unknown)
        {
            _writeBlockReason = "无法确认旧版 UiSettings 是否存在；为避免跳过可能的数据源后创建新 canonical，本次会话禁止写入。";
            return new UiSettings();
        }

        return new UiSettings();
    }

    public void Save(UiSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(_writeBlockReason))
        {
            throw new InvalidOperationException($"界面设置处于只读保护状态：{_writeBlockReason}");
        }

        UiSettings normalized = Normalize(settings, legacyWithoutSuppressField: false);
        normalized.SchemaVersion = CurrentSchemaVersion;
        string json = JsonSerializer.Serialize(normalized, CurrentJsonOptions);
        SafeJsonFile.WriteAtomic(SettingsPath, json, preservePreviousGood: _canonicalTrusted);
        _canonicalTrusted = true;

        settings.SchemaVersion = normalized.SchemaVersion;
        settings.CloseBehavior = normalized.CloseBehavior;
        settings.SuppressClosePrompt = normalized.SuppressClosePrompt;
    }

    private bool TryImportPreviousLocal(string sourcePath, out UiSettings settings)
    {
        PreviousLocalJsonCandidateSet candidates;
        try
        {
            candidates = PreviousLocalJsonCandidates.Enumerate(sourcePath);
        }
        catch (Exception ex) when (IsTransientStorageException(ex))
        {
            _writeBlockReason = "无法确认上一代 Local UiSettings recovery 状态；本次会话禁止写入：" + ex.Message;
            settings = new UiSettings();
            return true;
        }

        foreach (string candidatePath in candidates.Paths)
        {
            try
            {
                string json = SafeJsonFile.ReadAllTextBounded(candidatePath, MaximumSettingsBytes);
                int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
                if (schemaVersion != CurrentSchemaVersion)
                {
                    _writeBlockReason = $"上一代 Local UiSettings Schema {schemaVersion} 不能由当前版本迁移：{candidatePath}。";
                    settings = new UiSettings();
                    return true;
                }

                settings = Normalize(DeserializeCurrentSettings(json), legacyWithoutSuppressField: false);
                PersistPreviousLocalImport(settings);
                return true;
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                _writeBlockReason = $"上一代 Local UiSettings current-schema 与当前版本不兼容：{candidatePath}。{ex.Message}";
                settings = new UiSettings();
                return true;
            }
            catch (JsonFileTooLargeException ex)
            {
                _writeBlockReason = $"上一代 Local UiSettings 超过安全大小预算：{candidatePath}。{ex.Message}";
                settings = new UiSettings();
                return true;
            }
            catch (Exception ex) when (IsTransientStorageException(ex))
            {
                _writeBlockReason = $"上一代 Local UiSettings 暂时无法读取：{candidatePath}。{ex.Message}";
                settings = new UiSettings();
                return true;
            }
            catch (Exception ex) when (IsCorruptDataException(ex) || ex is InvalidOperationException)
            {
                // Corrupt/incomplete candidate is non-authoritative; continue along the existing recovery order.
            }
        }

        if (candidates.CanonicalPresence == PersistedPathPresence.Present)
        {
            _writeBlockReason = "上一代 Local UiSettings canonical 无效且没有可验证 recovery；旧文件保持不变，本次会话禁止写入。";
            settings = new UiSettings();
            return true;
        }

        settings = null!;
        return false;
    }

    private void PersistPreviousLocalImport(UiSettings settings)
    {
        try
        {
            _canonicalTrusted = false;
            Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _canonicalTrusted = false;
            _writeBlockReason = "已读取上一代 Local UiSettings，但写入新的 PadLab canonical 失败；本次会话继续使用已读取设置：" + ex.Message;
        }
    }

    private UiSettings LoadCurrentOrSafeFallback(string path)
    {
        try
        {
            string json = SafeJsonFile.ReadAllTextBounded(path, MaximumSettingsBytes);
            int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
            if (schemaVersion > CurrentSchemaVersion)
            {
                _writeBlockReason = $"检测到未来 UiSettings Schema {schemaVersion}，当前仅支持 {CurrentSchemaVersion}；原文件保持不变。";
                return new UiSettings();
            }
            if (schemaVersion != CurrentSchemaVersion)
            {
                throw new InvalidDataException($"不支持的 UiSettings Schema {schemaVersion}。");
            }

            UiSettings settings = DeserializeCurrentSettings(json);
            _canonicalTrusted = true;
            return Normalize(settings, legacyWithoutSuppressField: false);
        }
        catch (CurrentSchemaIncompatibleException ex)
        {
            _writeBlockReason = ex.Message + " 原 UiSettings canonical 保持不变，本次会话禁止覆盖。";
            return new UiSettings();
        }
        catch (Exception ex) when (IsCorruptDataException(ex))
        {
            if (!TryPreserveEvidence(path, "invalid", out string? evidenceError))
            {
                _writeBlockReason = $"界面设置损坏且无法保留证据，禁止覆盖原文件：{evidenceError}";
            }

            UiSettings recovered = TryLoadPreviousGoodOrDefault(path);
            StabilizeRecoveredCanonical(recovered, "损坏 UiSettings canonical");
            return recovered;
        }
        catch (JsonFileTooLargeException ex)
        {
            _writeBlockReason = $"界面设置超过安全大小预算，原文件保持不变并禁止覆盖：{ex.Message}";
            return new UiSettings();
        }
        catch (Exception ex) when (IsTransientStorageException(ex))
        {
            _writeBlockReason = $"界面设置暂时无法读取，禁止覆盖原文件：{ex.Message}";
            return new UiSettings();
        }
    }

    private UiSettings LoadLegacyOrSafeFallback(string path)
    {
        try
        {
            string json = SafeJsonFile.ReadAllTextBounded(path, MaximumSettingsBytes);
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("旧版 UiSettings JSON 根节点必须是对象。");
            }

            var settings = JsonSerializer.Deserialize<UiSettings>(json, LegacyJsonOptions)
                ?? throw new InvalidDataException("旧版 UiSettings JSON 反序列化结果为空。");
            bool hasSuppressSetting = document.RootElement.TryGetProperty("suppressClosePrompt", out _);
            settings = Normalize(settings, legacyWithoutSuppressField: !hasSuppressSetting);

            // Read-only import: the old roaming file is never renamed or overwritten.
            try
            {
                Save(settings);
            }
            catch
            {
                // A migration write failure must not erase otherwise usable legacy settings.
            }

            return settings;
        }
        catch (Exception ex) when (IsCorruptDataException(ex))
        {
            if (!TryPreserveEvidence(path, "invalid", out string? evidenceError))
            {
                _writeBlockReason = $"旧版界面设置损坏且无法保留证据，禁止后续覆盖：{evidenceError}";
            }

            var recovered = new UiSettings();
            StabilizeRecoveredCanonical(recovered, "损坏旧版 UiSettings");
            return recovered;
        }
        catch (JsonFileTooLargeException ex)
        {
            _writeBlockReason = $"旧版界面设置超过安全大小预算；旧文件保持不变，本次会话禁止写入：{ex.Message}";
            return new UiSettings();
        }
        catch (Exception ex) when (IsTransientStorageException(ex))
        {
            _writeBlockReason = $"旧版界面设置暂时无法读取，本次会话禁止写入：{ex.Message}";
            return new UiSettings();
        }
    }

    private bool TryRecoverMissingCanonical(out UiSettings settings)
    {
        IEnumerable<string> stagingCandidates;
        try
        {
            stagingCandidates = SafeJsonFile.EnumerateStagingCandidates(SettingsPath);
        }
        catch (Exception ex) when (IsTransientStorageException(ex))
        {
            _writeBlockReason = "canonical 已确认缺失，但无法确认 UiSettings staging 状态；禁止创建替代 canonical：" + ex.Message;
            settings = new UiSettings();
            return true;
        }

        foreach (string stagingPath in stagingCandidates)
        {
            try
            {
                string json = SafeJsonFile.ReadAllTextBounded(stagingPath, MaximumSettingsBytes);
                int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
                if (schemaVersion > CurrentSchemaVersion)
                {
                    _writeBlockReason = $"canonical 缺失，但发现未来 UiSettings staging Schema {schemaVersion}：{stagingPath}；禁止创建旧 canonical。";
                    settings = new UiSettings();
                    return true;
                }
                if (schemaVersion != CurrentSchemaVersion)
                {
                    continue;
                }

                UiSettings candidate = Normalize(DeserializeCurrentSettings(json), legacyWithoutSuppressField: false);
                _canonicalTrusted = false;
                Save(candidate);
                SafeJsonFile.BestEffortDelete(stagingPath);
                settings = candidate;
                return true;
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                _writeBlockReason = $"canonical 缺失，但 current-schema UiSettings staging 与本版本不兼容：{stagingPath}；禁止创建旧 canonical。{ex.Message}";
                settings = new UiSettings();
                return true;
            }
            catch (JsonFileTooLargeException ex)
            {
                _writeBlockReason = $"canonical 缺失，但 UiSettings staging 超过安全大小预算：{stagingPath}；禁止创建旧 canonical。{ex.Message}";
                settings = new UiSettings();
                return true;
            }
            catch (Exception ex) when (IsTransientStorageException(ex))
            {
                _writeBlockReason = $"canonical 缺失，读取 UiSettings staging 发生存储错误：{stagingPath}；禁止架空崩溃前数据。{ex.Message}";
                settings = new UiSettings();
                return true;
            }
            catch (Exception ex) when (IsCorruptDataException(ex) || ex is InvalidOperationException)
            {
                // Corrupt/incomplete staging is not authoritative and may be skipped.
            }
        }

        string previousGoodPath = SafeJsonFile.GetPreviousGoodPath(SettingsPath);
        PersistedPathProbe previousGoodProbe = SafeJsonFile.ProbePath(previousGoodPath);
        if (previousGoodProbe.Presence == PersistedPathPresence.Unknown)
        {
            _writeBlockReason = "canonical 已确认缺失，但无法确认 UiSettings previous-good 状态；禁止创建替代 canonical。";
            settings = new UiSettings();
            return true;
        }
        if (previousGoodProbe.Presence == PersistedPathPresence.Present)
        {
            try
            {
                string json = SafeJsonFile.ReadAllTextBounded(previousGoodPath, MaximumSettingsBytes);
                int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
                if (schemaVersion > CurrentSchemaVersion)
                {
                    _writeBlockReason = $"canonical 缺失，而 UiSettings previous-good 属于未来 Schema {schemaVersion}；禁止创建旧 canonical。";
                    settings = new UiSettings();
                    return true;
                }
                if (schemaVersion == CurrentSchemaVersion)
                {
                    UiSettings previousGood = Normalize(DeserializeCurrentSettings(json), legacyWithoutSuppressField: false);
                    try
                    {
                        _canonicalTrusted = false;
                        Save(previousGood);
                    }
                    catch (Exception ex)
                    {
                        _writeBlockReason = "已读取 UiSettings previous-good，但 canonical 恢复失败；本次会话继续使用 previous-good：" + ex.Message;
                    }
                    settings = previousGood;
                    return true;
                }
            }
            catch (CurrentSchemaIncompatibleException ex)
            {
                _writeBlockReason = "canonical 缺失，而 UiSettings previous-good current-schema 与本版本不兼容；禁止创建旧 canonical：" + ex.Message;
                settings = new UiSettings();
                return true;
            }
            catch (JsonFileTooLargeException ex)
            {
                _writeBlockReason = "canonical 缺失，而 UiSettings previous-good 超过安全大小预算；禁止创建旧 canonical：" + ex.Message;
                settings = new UiSettings();
                return true;
            }
            catch (Exception ex) when (IsTransientStorageException(ex))
            {
                _writeBlockReason = "canonical 缺失，UiSettings previous-good 暂时无法读取；禁止创建旧 canonical：" + ex.Message;
                settings = new UiSettings();
                return true;
            }
            catch
            {
                // Invalid previous-good must not hide a valid legacy source.
            }
        }

        settings = null!;
        return false;
    }

    private UiSettings TryLoadPreviousGoodOrDefault(string canonicalPath)
    {
        string previousGoodPath = SafeJsonFile.GetPreviousGoodPath(canonicalPath);
        PersistedPathProbe probe = SafeJsonFile.ProbePath(previousGoodPath);
        if (probe.Presence == PersistedPathPresence.ConfirmedAbsent)
        {
            return new UiSettings();
        }
        if (probe.Presence == PersistedPathPresence.Unknown)
        {
            _writeBlockReason = "无法确认 UiSettings previous-good 状态；canonical 保持原样，本次会话禁止覆盖。";
            return new UiSettings();
        }

        try
        {
            string json = SafeJsonFile.ReadAllTextBounded(previousGoodPath, MaximumSettingsBytes);
            int schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json);
            if (schemaVersion > CurrentSchemaVersion)
            {
                _writeBlockReason = $"UiSettings previous-good 属于未来 Schema {schemaVersion}；canonical 不自动覆盖，本次会话保持只读。";
                return new UiSettings();
            }
            if (schemaVersion != CurrentSchemaVersion)
            {
                return new UiSettings();
            }

            UiSettings settings = DeserializeCurrentSettings(json);
            _canonicalTrusted = false;
            return Normalize(settings, legacyWithoutSuppressField: false);
        }
        catch (CurrentSchemaIncompatibleException ex)
        {
            _writeBlockReason = "UiSettings previous-good current-schema 与本版本不兼容；canonical 保持原样，本次会话禁止覆盖：" + ex.Message;
            return new UiSettings();
        }
        catch (JsonFileTooLargeException ex)
        {
            _writeBlockReason = "UiSettings previous-good 超过安全大小预算；本次会话禁止覆盖 canonical：" + ex.Message;
            return new UiSettings();
        }
        catch (Exception ex) when (IsTransientStorageException(ex))
        {
            _writeBlockReason = "UiSettings previous-good 暂时无法读取；本次会话禁止覆盖 canonical：" + ex.Message;
            return new UiSettings();
        }
        catch
        {
            return new UiSettings();
        }
    }

    private static UiSettings DeserializeCurrentSettings(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<UiSettings>(json, CurrentJsonOptions)
                ?? throw new InvalidDataException("UiSettings JSON 反序列化结果为空。");
        }
        catch (JsonException ex)
        {
            throw new CurrentSchemaIncompatibleException(
                "UiSettings JSON/Schema header 有效，但当前 Schema 的字段形状无法由本版本完整理解；必须只读处理。",
                ex);
        }
    }

    private void StabilizeRecoveredCanonical(UiSettings settings, string sourceLabel)
    {
        if (!string.IsNullOrWhiteSpace(_writeBlockReason))
        {
            return;
        }

        try
        {
            // The corrupt source has already been copied as evidence. Do not rotate it into
            // previous-good; replace canonical directly with the validated fallback/default so the
            // same damaged source is not rediscovered and copied again on every application start.
            _canonicalTrusted = false;
            Save(settings);
        }
        catch (Exception ex)
        {
            _canonicalTrusted = false;
            _writeBlockReason = $"{sourceLabel} 已保留证据并读取安全回退，但 canonical 修复失败；本次会话禁止继续覆盖：{ex.Message}";
        }
    }

    private static UiSettings Normalize(UiSettings settings, bool legacyWithoutSuppressField)
    {
        bool closeBehaviorDefined = Enum.IsDefined(typeof(MainWindowCloseBehavior), settings.CloseBehavior);
        if (legacyWithoutSuppressField)
        {
            if (!closeBehaviorDefined || settings.CloseBehavior == MainWindowCloseBehavior.Ask)
            {
                settings.CloseBehavior = MainWindowCloseBehavior.MinimizeToTray;
                settings.SuppressClosePrompt = false;
            }
            else
            {
                // B0.3 used any non-Ask enum value to mean "do not ask again".
                settings.SuppressClosePrompt = true;
            }
        }
        else if (!closeBehaviorDefined || settings.CloseBehavior == MainWindowCloseBehavior.Ask)
        {
            settings.CloseBehavior = MainWindowCloseBehavior.MinimizeToTray;
        }

        settings.SchemaVersion = CurrentSchemaVersion;
        return settings;
    }

    private static bool TryPreserveEvidence(string path, string reason, out string? error)
    {
        try
        {
            SafeJsonFile.CopyEvidence(path, reason);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool IsCorruptDataException(Exception ex)
        => ex is JsonException or InvalidDataException or PersistedDataException;

    private static bool IsTransientStorageException(Exception ex)
        => ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}
