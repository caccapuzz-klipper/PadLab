// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10MotionControl.Localization;

public sealed class LanguagePreference
{
    public int SchemaVersion { get; set; } = LanguagePreferenceStore.CurrentSchemaVersion;
    public string LanguageCode { get; set; } = LanguagePreferenceStore.DefaultLanguageCode;
}

public sealed class LanguagePreferenceStore
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultLanguageCode = "zh-CN";
    public const string EnglishLanguageCode = "en";
    private const long MaximumPreferenceBytes = 64 * 1024;

    private static readonly System.Text.Json.JsonSerializerOptions CurrentJsonOptions = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private readonly string _previousV5PreferencePath;
    private readonly string _previousLocalPreferencePath;
    private string? _writeBlockReason;
    private bool _canonicalTrusted;
    private bool _loaded;

    public LanguagePreferenceStore()
    {
        string localAppData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        PreferencePath = System.IO.Path.Combine(localAppData, "PadLab", "language-preference.v1.json");
        _previousV5PreferencePath = System.IO.Path.Combine(localAppData, "PadLab", "V5", "language-preference.v1.json");
        _previousLocalPreferencePath = System.IO.Path.Combine(localAppData, "D10MotionControl", "language-preference.v1.json");
    }

    public string PreferencePath { get; }

    public LanguagePreference Load()
    {
        _loaded = false;
        _writeBlockReason = null;
        _canonicalTrusted = false;

        LanguagePreference preference = LoadCore();
        _loaded = true;
        return preference;
    }

    private LanguagePreference LoadCore()
    {
        D10MotionControl.Infrastructure.PersistedPathProbe canonicalProbe = D10MotionControl.Infrastructure.SafeJsonFile.ProbePath(PreferencePath);
        if (canonicalProbe.Presence == D10MotionControl.Infrastructure.PersistedPathPresence.Present)
        {
            return LoadCurrentOrSafeFallback(PreferencePath);
        }
        if (canonicalProbe.Presence == D10MotionControl.Infrastructure.PersistedPathPresence.Unknown)
        {
            BlockWrites("无法确认 language preference canonical 是否存在；为避免把暂时不可见的数据当成缺失，本次会话禁止创建或覆盖。");
            return CreateDefaultPreference();
        }

        if (TryRecoverMissingCanonicalReadOnly(out LanguagePreference recovered))
        {
            return recovered;
        }

        if (TryImportPreviousLocal(_previousV5PreferencePath, out LanguagePreference previousV5))
        {
            return previousV5;
        }

        if (TryImportPreviousLocal(_previousLocalPreferencePath, out LanguagePreference previousLocal))
        {
            return previousLocal;
        }

        return CreateDefaultPreference();
    }

    private bool TryImportPreviousLocal(string sourcePath, out LanguagePreference preference)
    {
        D10MotionControl.Infrastructure.PreviousLocalJsonCandidateSet candidates;
        try
        {
            candidates = D10MotionControl.Infrastructure.PreviousLocalJsonCandidates.Enumerate(sourcePath);
        }
        catch (System.Exception ex) when (IsTransientStorageException(ex))
        {
            BlockWrites("无法确认上一代 Local language preference recovery 状态；本次会话禁止写入：" + ex.Message);
            preference = CreateDefaultPreference();
            return true;
        }

        foreach (string candidatePath in candidates.Paths)
        {
            try
            {
                preference = ReadPreviousLocalPreference(candidatePath);
                PersistPreviousLocalImport(preference);
                return true;
            }
            catch (D10MotionControl.Infrastructure.CurrentSchemaIncompatibleException ex)
            {
                BlockWrites($"上一代 Local language preference 与当前版本不兼容：{candidatePath}。{ex.Message}");
                preference = CreateDefaultPreference();
                return true;
            }
            catch (D10MotionControl.Infrastructure.JsonFileTooLargeException ex)
            {
                BlockWrites($"上一代 Local language preference 超过安全大小预算：{candidatePath}。{ex.Message}");
                preference = CreateDefaultPreference();
                return true;
            }
            catch (System.Exception ex) when (IsTransientStorageException(ex))
            {
                BlockWrites($"上一代 Local language preference 暂时无法读取：{candidatePath}。{ex.Message}");
                preference = CreateDefaultPreference();
                return true;
            }
            catch (System.Exception ex) when (IsCorruptDataException(ex) || ex is System.InvalidOperationException)
            {
                // Corrupt/incomplete candidate is non-authoritative; continue along the existing recovery order.
            }
        }

        if (candidates.CanonicalPresence == D10MotionControl.Infrastructure.PersistedPathPresence.Present)
        {
            BlockWrites("上一代 Local language preference canonical 无效且没有可验证 recovery；旧文件保持不变，本次会话禁止写入。");
            preference = CreateDefaultPreference();
            return true;
        }

        preference = null!;
        return false;
    }

    private static LanguagePreference ReadPreviousLocalPreference(string path)
    {
        string json = D10MotionControl.Infrastructure.SafeJsonFile.ReadAllTextBounded(path, MaximumPreferenceBytes);
        int schemaVersion = D10MotionControl.Infrastructure.SafeJsonFile.ReadRequiredSchemaVersion(json);
        if (schemaVersion != CurrentSchemaVersion)
        {
            throw new D10MotionControl.Infrastructure.CurrentSchemaIncompatibleException(
                $"检测到不受支持的 LanguagePreference Schema {schemaVersion}，当前仅支持 {CurrentSchemaVersion}。");
        }
        return DeserializeCurrentPreference(json);
    }

    private void PersistPreviousLocalImport(LanguagePreference preference)
    {
        try
        {
            LanguagePreference normalized = NormalizeForSave(preference);
            string json = System.Text.Json.JsonSerializer.Serialize(normalized, CurrentJsonOptions);
            D10MotionControl.Infrastructure.SafeJsonFile.WriteAtomic(PreferencePath, json, preservePreviousGood: false);
            _canonicalTrusted = true;
        }
        catch (System.Exception ex) when (IsTransientStorageException(ex))
        {
            _canonicalTrusted = false;
            BlockWrites("已读取上一代 Local language preference，但写入新的 PadLab canonical 失败；本次会话继续使用已读取偏好：" + ex.Message);
        }
    }

    public void Save(LanguagePreference preference)
    {
        System.ArgumentNullException.ThrowIfNull(preference);
        if (!_loaded)
        {
            throw new System.InvalidOperationException("LanguagePreferenceStore.Save 必须建立在同一 Store 实例成功完成 Load 之后。");
        }
        if (!string.IsNullOrWhiteSpace(_writeBlockReason))
        {
            throw new System.InvalidOperationException($"语言偏好处于只读保护状态：{_writeBlockReason}");
        }

        LanguagePreference normalized = NormalizeForSave(preference);
        string json = System.Text.Json.JsonSerializer.Serialize(normalized, CurrentJsonOptions);
        D10MotionControl.Infrastructure.SafeJsonFile.WriteAtomic(PreferencePath, json, preservePreviousGood: _canonicalTrusted);
        _canonicalTrusted = true;

        preference.SchemaVersion = normalized.SchemaVersion;
        preference.LanguageCode = normalized.LanguageCode;
    }

    public static bool IsSupportedLanguageCode(string? languageCode) =>
        string.Equals(languageCode, DefaultLanguageCode, System.StringComparison.Ordinal) ||
        string.Equals(languageCode, EnglishLanguageCode, System.StringComparison.Ordinal);

    private LanguagePreference LoadCurrentOrSafeFallback(string path)
    {
        try
        {
            string json = D10MotionControl.Infrastructure.SafeJsonFile.ReadAllTextBounded(path, MaximumPreferenceBytes);
            int schemaVersion = D10MotionControl.Infrastructure.SafeJsonFile.ReadRequiredSchemaVersion(json);
            if (schemaVersion != CurrentSchemaVersion)
            {
                BlockWrites($"检测到不受支持的 LanguagePreference Schema {schemaVersion}，当前仅支持 {CurrentSchemaVersion}；原文件保持不变。");
                return CreateDefaultPreference();
            }

            LanguagePreference preference = DeserializeCurrentPreference(json);
            _canonicalTrusted = true;
            return preference;
        }
        catch (D10MotionControl.Infrastructure.CurrentSchemaIncompatibleException ex)
        {
            BlockWrites(ex.Message + " 原 language preference canonical 保持不变。");
            return CreateDefaultPreference();
        }
        catch (D10MotionControl.Infrastructure.JsonFileTooLargeException ex)
        {
            BlockWrites("语言偏好超过安全大小预算，原文件保持不变：" + ex.Message);
            return TryLoadPreviousGoodReadOnly(path);
        }
        catch (System.Exception ex) when (IsCorruptDataException(ex))
        {
            BlockWrites("语言偏好 canonical 损坏，原文件保持不变：" + ex.Message);
            return TryLoadPreviousGoodReadOnly(path);
        }
        catch (System.Exception ex) when (IsTransientStorageException(ex))
        {
            BlockWrites("语言偏好暂时无法读取，原文件保持不变：" + ex.Message);
            return CreateDefaultPreference();
        }
    }

    private bool TryRecoverMissingCanonicalReadOnly(out LanguagePreference preference)
    {
        System.Collections.Generic.IEnumerable<string> stagingCandidates;
        try
        {
            stagingCandidates = D10MotionControl.Infrastructure.SafeJsonFile.EnumerateStagingCandidates(PreferencePath);
        }
        catch (System.Exception ex) when (IsTransientStorageException(ex))
        {
            BlockWrites("canonical 已确认缺失，但无法确认 language preference staging 状态；禁止创建替代 canonical：" + ex.Message);
            preference = CreateDefaultPreference();
            return true;
        }

        foreach (string stagingPath in stagingCandidates)
        {
            try
            {
                string json = D10MotionControl.Infrastructure.SafeJsonFile.ReadAllTextBounded(stagingPath, MaximumPreferenceBytes);
                int schemaVersion = D10MotionControl.Infrastructure.SafeJsonFile.ReadRequiredSchemaVersion(json);
                if (schemaVersion != CurrentSchemaVersion)
                {
                    BlockWrites($"canonical 缺失，但发现不受支持的 LanguagePreference staging Schema {schemaVersion}：{stagingPath}；禁止创建旧 canonical。");
                    preference = CreateDefaultPreference();
                    return true;
                }

                preference = DeserializeCurrentPreference(json);
                return true;
            }
            catch (D10MotionControl.Infrastructure.CurrentSchemaIncompatibleException ex)
            {
                BlockWrites($"canonical 缺失，但 current-schema LanguagePreference staging 与本版本不兼容：{stagingPath}。{ex.Message}");
                preference = CreateDefaultPreference();
                return true;
            }
            catch (D10MotionControl.Infrastructure.JsonFileTooLargeException ex)
            {
                BlockWrites($"canonical 缺失，但 LanguagePreference staging 超过安全大小预算：{stagingPath}。{ex.Message}");
                preference = CreateDefaultPreference();
                return true;
            }
            catch (System.Exception ex) when (IsTransientStorageException(ex))
            {
                BlockWrites($"canonical 缺失，读取 LanguagePreference staging 发生存储错误：{stagingPath}。{ex.Message}");
                preference = CreateDefaultPreference();
                return true;
            }
            catch (System.Exception ex) when (IsCorruptDataException(ex) || ex is System.InvalidOperationException)
            {
                // Incomplete/corrupt staging is non-authoritative. Continue to older recovery authority.
            }
        }

        string previousGoodPath = D10MotionControl.Infrastructure.SafeJsonFile.GetPreviousGoodPath(PreferencePath);
        D10MotionControl.Infrastructure.PersistedPathProbe previousGoodProbe = D10MotionControl.Infrastructure.SafeJsonFile.ProbePath(previousGoodPath);
        if (previousGoodProbe.Presence == D10MotionControl.Infrastructure.PersistedPathPresence.Unknown)
        {
            BlockWrites("canonical 已确认缺失，但无法确认 LanguagePreference previous-good 状态；禁止创建替代 canonical。");
            preference = CreateDefaultPreference();
            return true;
        }
        if (previousGoodProbe.Presence == D10MotionControl.Infrastructure.PersistedPathPresence.Present)
        {
            try
            {
                string json = D10MotionControl.Infrastructure.SafeJsonFile.ReadAllTextBounded(previousGoodPath, MaximumPreferenceBytes);
                int schemaVersion = D10MotionControl.Infrastructure.SafeJsonFile.ReadRequiredSchemaVersion(json);
                if (schemaVersion != CurrentSchemaVersion)
                {
                    BlockWrites($"canonical 缺失，而 LanguagePreference previous-good 属于不受支持的 Schema {schemaVersion}；禁止创建旧 canonical。");
                    preference = CreateDefaultPreference();
                    return true;
                }

                preference = DeserializeCurrentPreference(json);
                return true;
            }
            catch (D10MotionControl.Infrastructure.CurrentSchemaIncompatibleException ex)
            {
                BlockWrites("canonical 缺失，而 LanguagePreference previous-good current-schema 与本版本不兼容：" + ex.Message);
                preference = CreateDefaultPreference();
                return true;
            }
            catch (D10MotionControl.Infrastructure.JsonFileTooLargeException ex)
            {
                BlockWrites("canonical 缺失，而 LanguagePreference previous-good 超过安全大小预算：" + ex.Message);
                preference = CreateDefaultPreference();
                return true;
            }
            catch (System.Exception ex) when (IsTransientStorageException(ex))
            {
                BlockWrites("canonical 缺失，LanguagePreference previous-good 暂时无法读取：" + ex.Message);
                preference = CreateDefaultPreference();
                return true;
            }
            catch (System.Exception ex) when (IsCorruptDataException(ex))
            {
                // Invalid previous-good is non-authoritative; fall through to first-launch default.
            }
        }

        preference = null!;
        return false;
    }

    private LanguagePreference TryLoadPreviousGoodReadOnly(string canonicalPath)
    {
        string previousGoodPath = D10MotionControl.Infrastructure.SafeJsonFile.GetPreviousGoodPath(canonicalPath);
        D10MotionControl.Infrastructure.PersistedPathProbe probe = D10MotionControl.Infrastructure.SafeJsonFile.ProbePath(previousGoodPath);
        if (probe.Presence != D10MotionControl.Infrastructure.PersistedPathPresence.Present)
        {
            return CreateDefaultPreference();
        }

        try
        {
            string json = D10MotionControl.Infrastructure.SafeJsonFile.ReadAllTextBounded(previousGoodPath, MaximumPreferenceBytes);
            int schemaVersion = D10MotionControl.Infrastructure.SafeJsonFile.ReadRequiredSchemaVersion(json);
            if (schemaVersion != CurrentSchemaVersion)
            {
                return CreateDefaultPreference();
            }
            return DeserializeCurrentPreference(json);
        }
        catch
        {
            return CreateDefaultPreference();
        }
    }

    private static LanguagePreference DeserializeCurrentPreference(string json)
    {
        LanguagePreference preference;
        try
        {
            preference = System.Text.Json.JsonSerializer.Deserialize<LanguagePreference>(json, CurrentJsonOptions)
                ?? throw new System.IO.InvalidDataException("LanguagePreference JSON 反序列化结果为空。");
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new D10MotionControl.Infrastructure.CurrentSchemaIncompatibleException(
                "LanguagePreference JSON/Schema header 有效，但当前 Schema 的字段形状无法由本版本完整理解；必须只读处理。",
                ex);
        }

        if (!IsSupportedLanguageCode(preference.LanguageCode))
        {
            throw new D10MotionControl.Infrastructure.CurrentSchemaIncompatibleException(
                $"LanguagePreference 当前 Schema 包含本版本不支持的语言代码：{preference.LanguageCode}；必须只读处理。");
        }

        preference.SchemaVersion = CurrentSchemaVersion;
        return preference;
    }

    private static LanguagePreference NormalizeForSave(LanguagePreference preference)
    {
        if (!IsSupportedLanguageCode(preference.LanguageCode))
        {
            throw new System.ArgumentOutOfRangeException(nameof(preference), preference.LanguageCode, "不支持的语言代码。");
        }

        return new LanguagePreference
        {
            SchemaVersion = CurrentSchemaVersion,
            LanguageCode = preference.LanguageCode
        };
    }

    private void BlockWrites(string reason)
    {
        _canonicalTrusted = false;
        _writeBlockReason = reason;
    }

    private static LanguagePreference CreateDefaultPreference() => new()
    {
        SchemaVersion = CurrentSchemaVersion,
        LanguageCode = DefaultLanguageCode
    };

    private static bool IsCorruptDataException(System.Exception ex) =>
        ex is System.Text.Json.JsonException or System.IO.InvalidDataException or D10MotionControl.Infrastructure.PersistedDataException;

    private static bool IsTransientStorageException(System.Exception ex) =>
        ex is System.IO.IOException or System.UnauthorizedAccessException or System.Security.SecurityException;
}
