// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PadLab.V5.Core;

public static class V5StoragePaths
{
    public static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PadLab");

    internal static string PreviousV5Root => Path.Combine(Root, "V5");
    public static string VerifiedDevices => Path.Combine(Root, "verified-devices.json");
    public static string PendingOperation => Path.Combine(Root, "pending-operation.json");
    internal static string PreviousV5VerifiedDevices => Path.Combine(PreviousV5Root, "verified-devices.json");
    internal static string PreviousV5PendingOperation => Path.Combine(PreviousV5Root, "pending-operation.json");
}

public static class VerifiedDeviceStore
{
    private const int SchemaVersion = 1;

    public static LoadResult<VerifiedDeviceStoreDocument> Load()
    {
        LoadResult<VerifiedDeviceStoreDocument> current = Validate(
            AtomicJsonFile.TryRead<VerifiedDeviceStoreDocument>(V5StoragePaths.VerifiedDevices));
        if (current.Exists)
        {
            return current;
        }

        LoadResult<VerifiedDeviceStoreDocument> previousV5 = Validate(
            AtomicJsonFile.TryRead<VerifiedDeviceStoreDocument>(V5StoragePaths.PreviousV5VerifiedDevices));
        if (!previousV5.Exists || previousV5.IsCorrupt || previousV5.Value is null)
        {
            return previousV5;
        }

        TryWriteMigrated(V5StoragePaths.VerifiedDevices, previousV5.Value);
        return previousV5;
    }

    private static LoadResult<VerifiedDeviceStoreDocument> Validate(LoadResult<VerifiedDeviceStoreDocument> result)
    {
        if (!result.Exists || result.IsCorrupt || result.Value is null)
        {
            return result;
        }

        if (result.Value.SchemaVersion != SchemaVersion || result.Value.VerifiedInstanceIds is null ||
            result.Value.VerifiedInstanceIds.Any(x => !V5InstanceId.IsTopLevelCandidate(x)))
        {
            return new LoadResult<VerifiedDeviceStoreDocument>(true, true, null, "Unsupported or malformed verified-device store schema/InstanceId.");
        }

        var normalized = result.Value.VerifiedInstanceIds
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new LoadResult<VerifiedDeviceStoreDocument>(true, false, new VerifiedDeviceStoreDocument(SchemaVersion, normalized), string.Empty);
    }

    private static void TryWriteMigrated(string path, VerifiedDeviceStoreDocument value)
    {
        try
        {
            AtomicJsonFile.Write(path, value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // The verified V5 source remains readable authority for this session; a later successful write can finish relocation.
        }
    }

    public static void AddVerified(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        if (!V5InstanceId.IsTopLevelCandidate(instanceId))
        {
            throw new ArgumentException("Verified InstanceId is not an exact top-level 045E:028E / 11C0:5506 candidate or 2345:E062 MI_00 receiver interface.", nameof(instanceId));
        }

        LoadResult<VerifiedDeviceStoreDocument> existing = Load();
        var ids = existing.IsCorrupt
            ? new List<string>()
            : existing.Value?.VerifiedInstanceIds?.ToList() ?? new List<string>();
        if (ids.Contains(instanceId, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        ids.Add(instanceId);
        ids = ids.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
        AtomicJsonFile.Write(V5StoragePaths.VerifiedDevices, new VerifiedDeviceStoreDocument(SchemaVersion, ids));
    }

    public static bool IsVerified(string instanceId)
    {
        LoadResult<VerifiedDeviceStoreDocument> result = Load();
        return !result.IsCorrupt &&
               result.Value?.VerifiedInstanceIds.Contains(instanceId, StringComparer.OrdinalIgnoreCase) == true;
    }
}

public static class PendingOperationStore
{
    internal const int CurrentSchemaVersion = 3;

    public static bool HasPendingOperation =>
        File.Exists(V5StoragePaths.PendingOperation) || File.Exists(V5StoragePaths.PreviousV5PendingOperation);

    public static LoadResult<PendingOperation> Load()
    {
        LoadResult<PendingOperation> current = Validate(AtomicJsonFile.TryRead<PendingOperation>(V5StoragePaths.PendingOperation));
        if (current.Exists)
        {
            return current;
        }

        LoadResult<PendingOperation> previousV5 = Validate(AtomicJsonFile.TryRead<PendingOperation>(V5StoragePaths.PreviousV5PendingOperation));
        if (!previousV5.Exists || previousV5.IsCorrupt || previousV5.Value is null)
        {
            return previousV5;
        }

        try
        {
            AtomicJsonFile.Write(V5StoragePaths.PendingOperation, previousV5.Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Keep using the valid V5 pending record so reboot continuation is not lost when relocation cannot be committed yet.
        }
        return previousV5;
    }

    private static LoadResult<PendingOperation> Validate(LoadResult<PendingOperation> result)
    {
        if (!result.Exists || result.IsCorrupt || result.Value is null)
        {
            return result;
        }

        return IsValid(result.Value)
            ? result
            : new LoadResult<PendingOperation>(true, true, null, "Unsupported or malformed pending-operation schema/fields.");
    }

    public static PendingOperation Set(string instanceId, PendingIntent intent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        if (!V5InstanceId.IsTopLevelCandidate(instanceId) || !Enum.IsDefined(typeof(PendingIntent), intent))
        {
            throw new ArgumentException("Pending target/intent is outside the V5 authority contract.");
        }

        LoadResult<PendingOperation> existing = Load();
        if (existing.IsCorrupt)
        {
            throw new InvalidOperationException("Pending-operation store is corrupt; refusing to overwrite it automatically.");
        }

        if (existing.Value is not null &&
            !existing.Value.TargetInstanceId.Equals(instanceId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("A pending operation belongs to another exact target.");
        }

        if (existing.Value?.RebootRequiredObservedAtUtc is not null)
        {
            throw new InvalidOperationException("A pending restart must be resolved before another device operation.");
        }

        var pending = new PendingOperation(CurrentSchemaVersion, instanceId, intent, null);
        AtomicJsonFile.Write(V5StoragePaths.PendingOperation, pending);
        return pending;
    }

    public static PendingOperation MarkRebootRequired(string targetInstanceId, uint? bootId)
    {
        PendingOperation current = RequireTarget(targetInstanceId);
        PendingOperation next = current with { RebootRequiredObservedAtUtc = DateTimeOffset.UtcNow, RebootRequiredBootId = bootId };
        AtomicJsonFile.Write(V5StoragePaths.PendingOperation, next);
        return next;
    }

    public static PendingOperation RecordRebootBootId(string targetInstanceId, uint bootId)
    {
        PendingOperation current = RequireTarget(targetInstanceId);
        PendingOperation next = current with { RebootRequiredBootId = bootId };
        AtomicJsonFile.Write(V5StoragePaths.PendingOperation, next);
        return next;
    }

    public static PendingOperation ClearRebootHint(string targetInstanceId)
    {
        PendingOperation current = RequireTarget(targetInstanceId);
        PendingOperation next = current with { RebootRequiredObservedAtUtc = null, RebootRequiredBootId = null };
        AtomicJsonFile.Write(V5StoragePaths.PendingOperation, next);
        return next;
    }

    public static void ClearForTarget(string targetInstanceId)
    {
        LoadResult<PendingOperation> current = Load();
        if (current.IsCorrupt)
        {
            throw new InvalidOperationException("Pending-operation store is corrupt; refusing to delete it automatically.");
        }

        if (current.Value is null)
        {
            return;
        }

        if (!current.Value.TargetInstanceId.Equals(targetInstanceId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Pending operation belongs to another exact target.");
        }

        File.Delete(V5StoragePaths.PendingOperation);
        File.Delete(V5StoragePaths.PreviousV5PendingOperation);
    }

    public static void RestorePrevious(PendingOperation? previous)
    {
        if (previous is null)
        {
            File.Delete(V5StoragePaths.PendingOperation);
            File.Delete(V5StoragePaths.PreviousV5PendingOperation);
            return;
        }

        if (!IsValid(previous))
        {
            throw new InvalidOperationException("Previous pending snapshot is invalid.");
        }

        AtomicJsonFile.Write(V5StoragePaths.PendingOperation, previous);
        File.Delete(V5StoragePaths.PreviousV5PendingOperation);
    }

    internal static bool IsValid(PendingOperation value) =>
        value.SchemaVersion == CurrentSchemaVersion &&
        V5InstanceId.IsTopLevelCandidate(value.TargetInstanceId) &&
        Enum.IsDefined(typeof(PendingIntent), value.Intent);

    private static PendingOperation RequireTarget(string targetInstanceId)
    {
        LoadResult<PendingOperation> current = Load();
        if (current.IsCorrupt || current.Value is null)
        {
            throw new InvalidOperationException("Pending operation is missing or corrupt.");
        }

        if (!current.Value.TargetInstanceId.Equals(targetInstanceId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Pending operation belongs to another exact target.");
        }

        return current.Value;
    }
}

internal static class AtomicJsonFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static LoadResult<T> TryRead<T>(string path)
    {
        if (!File.Exists(path))
        {
            return new LoadResult<T>(false, false, default, string.Empty);
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            T? value = JsonSerializer.Deserialize<T>(json, Options);
            if (value is null)
            {
                return new LoadResult<T>(true, true, default, "JSON document deserialized to null.");
            }

            return new LoadResult<T>(true, false, value, string.Empty);
        }
        catch (Exception ex)
        {
            return new LoadResult<T>(true, true, default, ex.Message);
        }
    }

    internal static void Write<T>(string path, T value)
    {
        string? directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException("Persistence path has no directory.");
        }

        Directory.CreateDirectory(directory);
        string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            string json = JsonSerializer.Serialize(value, Options);
            File.WriteAllText(temporary, json, new UTF8Encoding(false));
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
