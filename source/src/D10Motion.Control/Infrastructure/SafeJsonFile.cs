// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.IO;
using System.Text;
using System.Text.Json;

namespace D10MotionControl.Infrastructure;

public enum PersistedPathPresence
{
    Present,
    ConfirmedAbsent,
    Unknown
}

public readonly record struct PersistedPathProbe(PersistedPathPresence Presence, Exception? Error);

public static class SafeJsonFile
{
    public const long DefaultMaximumBytes = 8 * 1024 * 1024;

    public static string ReadAllTextBounded(string path, long maximumBytes = DefaultMaximumBytes)
    {
        var info = new FileInfo(path);
        if (info.Length <= 0)
        {
            throw new InvalidDataException($"JSON 文件为空：{path}");
        }
        if (info.Length > maximumBytes)
        {
            throw new JsonFileTooLargeException($"JSON 文件过大：{info.Length} bytes，限制 {maximumBytes} bytes：{path}");
        }

        return File.ReadAllText(path);
    }

    public static int ReadRequiredSchemaVersion(string json, string propertyName = "schemaVersion")
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("JSON 根节点必须是对象。");
        }
        if (!document.RootElement.TryGetProperty(propertyName, out JsonElement schemaElement) ||
            schemaElement.ValueKind != JsonValueKind.Number ||
            !schemaElement.TryGetInt32(out int schemaVersion))
        {
            throw new InvalidDataException($"JSON 缺少有效的 {propertyName} 整数字段。");
        }

        return schemaVersion;
    }

    public static string GetPreviousGoodPath(string path) => path + ".previous-good";

    public static PersistedPathProbe ProbePath(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return new PersistedPathProbe(PersistedPathPresence.Present, null);
        }
        catch (FileNotFoundException)
        {
            return new PersistedPathProbe(PersistedPathPresence.ConfirmedAbsent, null);
        }
        catch (DirectoryNotFoundException)
        {
            return new PersistedPathProbe(PersistedPathPresence.ConfirmedAbsent, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new PersistedPathProbe(PersistedPathPresence.Unknown, ex);
        }
    }

    public static IEnumerable<string> EnumerateStagingCandidates(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        string fileName = Path.GetFileName(path);
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(fileName))
        {
            return Array.Empty<string>();
        }

        PersistedPathProbe directoryProbe = ProbePath(directory);
        if (directoryProbe.Presence == PersistedPathPresence.ConfirmedAbsent)
        {
            return Array.Empty<string>();
        }
        if (directoryProbe.Presence == PersistedPathPresence.Unknown)
        {
            throw new IOException($"无法确认 JSON staging 目录状态：{directory}", directoryProbe.Error);
        }

        try
        {
            return Directory.EnumerateFiles(directory, fileName + ".tmp.*", SearchOption.TopDirectoryOnly)
                .Select(candidate => new FileInfo(candidate))
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .ThenByDescending(info => info.Name, StringComparer.Ordinal)
                .Select(info => info.FullName)
                .ToArray();
        }
        catch (DirectoryNotFoundException)
        {
            return Array.Empty<string>();
        }
    }

    public static PreparedJsonWrite PrepareAtomicWrite(string path, string content, bool preservePreviousGood = true)
    {
        string? directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException($"无法确定 JSON 文件目录：{path}");
        }

        Directory.CreateDirectory(directory);
        PersistedPathProbe canonicalProbe = ProbePath(path);
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            throw new IOException($"无法确认 JSON canonical 状态，禁止开始原子写入：{path}", canonicalProbe.Error);
        }

        string temporaryPath = path + $".tmp.{Environment.ProcessId}.{Guid.NewGuid():N}";
        string? previousTemporaryPath = null;
        try
        {
            File.WriteAllText(temporaryPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            if (preservePreviousGood && canonicalProbe.Presence == PersistedPathPresence.Present)
            {
                string previousGoodPath = GetPreviousGoodPath(path);
                previousTemporaryPath = previousGoodPath + $".tmp.{Environment.ProcessId}.{Guid.NewGuid():N}";
                File.Copy(path, previousTemporaryPath, overwrite: false);
            }
            return new PreparedJsonWrite(path, temporaryPath, previousTemporaryPath);
        }
        catch
        {
            BestEffortDelete(temporaryPath);
            if (!string.IsNullOrWhiteSpace(previousTemporaryPath))
            {
                BestEffortDelete(previousTemporaryPath);
            }
            throw;
        }
    }

    public static void WriteAtomic(string path, string content, bool preservePreviousGood = true)
    {
        using PreparedJsonWrite prepared = PrepareAtomicWrite(path, content, preservePreviousGood);
        prepared.Commit();
    }

    public static string CopyEvidence(string path, string reason)
    {
        string safeReason = string.Concat(reason.Where(char.IsLetterOrDigit));
        if (string.IsNullOrWhiteSpace(safeReason))
        {
            safeReason = "invalid";
        }

        string evidencePath = path + $".{safeReason}_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss_fff}_{Environment.ProcessId}_{Guid.NewGuid():N}";
        File.Copy(path, evidencePath, overwrite: false);
        return evidencePath;
    }

    public static void BestEffortDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Staging cleanup must never reverse a canonical commit result.
        }
    }
}

public sealed class PreparedJsonWrite : IDisposable
{
    private readonly string _path;
    private string? _temporaryPath;
    private string? _previousTemporaryPath;
    private bool _committed;

    internal PreparedJsonWrite(string path, string temporaryPath, string? previousTemporaryPath)
    {
        _path = path;
        _temporaryPath = temporaryPath;
        _previousTemporaryPath = previousTemporaryPath;
    }

    public void Commit()
    {
        if (_committed)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(_temporaryPath))
        {
            throw new ObjectDisposedException(nameof(PreparedJsonWrite));
        }

        if (!string.IsNullOrWhiteSpace(_previousTemporaryPath))
        {
            File.Move(_previousTemporaryPath, SafeJsonFile.GetPreviousGoodPath(_path), overwrite: true);
            _previousTemporaryPath = null;
        }

        // This move is the canonical commit boundary. There are no throwing operations after it.
        File.Move(_temporaryPath, _path, overwrite: true);
        _temporaryPath = null;
        _committed = true;
    }

    public void Dispose()
    {
        if (!string.IsNullOrWhiteSpace(_temporaryPath))
        {
            SafeJsonFile.BestEffortDelete(_temporaryPath);
            _temporaryPath = null;
        }
        if (!string.IsNullOrWhiteSpace(_previousTemporaryPath))
        {
            SafeJsonFile.BestEffortDelete(_previousTemporaryPath);
            _previousTemporaryPath = null;
        }
    }
}

public sealed class JsonFileTooLargeException : IOException
{
    public JsonFileTooLargeException(string message) : base(message) { }
}

public class PersistedDataException : Exception
{
    public PersistedDataException(string message) : base(message) { }

    public PersistedDataException(string message, Exception? innerException)
        : base(message, innerException) { }
}

public sealed class CurrentSchemaIncompatibleException : PersistedDataException
{
    public CurrentSchemaIncompatibleException(string message, Exception? innerException = null,
        D10MotionControl.Localization.LocalizedMessage? presentation = null)
        : base(message, innerException)
    {
        Presentation = presentation;
    }

    public D10MotionControl.Localization.LocalizedMessage? Presentation { get; }
}
