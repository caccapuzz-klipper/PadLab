// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Globalization;
using System.Text;
using System.Threading.Channels;

namespace D10Motion.Core.Infrastructure;

public sealed class LogService : IDisposable
{
    private const int MaxRetainedLogFiles = 20;
    private const int FileQueueCapacity = 4096;
    private const int PriorityFileQueueCapacity = 256;
    private readonly object _disposeGate = new();
    private readonly Channel<LogEntry> _fileQueue;
    private readonly Channel<LogEntry> _priorityFileQueue;
    private readonly Task _fileWriterTask;
    private int _fileSinkDisabled;
    private long _droppedPriorityFileEntries;
    private volatile bool _disposed;

    private readonly record struct LogEntry(string Line, bool ForceFlush);

    public LogService()
    {
        SessionStartedAtUtc = DateTimeOffset.UtcNow;
        SessionId = Guid.NewGuid();
        ProcessId = Environment.ProcessId;

        var logDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PadLab",
            "logs");
        string sessionStamp = SessionStartedAtUtc.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
        LogPath = Path.Combine(
            logDirectory,
            $"D10MotionControl_{sessionStamp}_PID{ProcessId}_SID{SessionId:N}.log");

        _fileQueue = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(FileQueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _priorityFileQueue = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(PriorityFileQueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        _fileWriterTask = Task.Run(() => RunFileWriterAsync(logDirectory));
    }

    public event Action<string>? LineWritten;
    public string LogPath { get; }
    public DateTimeOffset SessionStartedAtUtc { get; }
    public Guid SessionId { get; }
    public int ProcessId { get; }
    public long DroppedPriorityFileEntries => Interlocked.Read(ref _droppedPriorityFileEntries);

    public void Info(string message) => Write("INFO", message);

    public void Warning(string message) => Write("WARN", message);

    public void Error(string message, Exception? exception = null)
    {
        var detail = exception is null ? message : $"{message}: {exception}";
        Write("ERROR", detail);
    }

    private void Write(string level, string message)
    {
        if (_disposed)
        {
            return;
        }

        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";

        try
        {
            LineWritten?.Invoke(line);
        }
        catch (Exception ex)
        {
            TryWriteFallback($"D10MotionControl in-memory log subscriber failed; runtime logging will continue. {ex.Message}");
        }

        // Runtime callers never perform file-system I/O. Ordinary file-only lines use a
        // bounded drop-oldest queue. ERROR uses a separate bounded priority queue with TryWrite:
        // it gets first service and immediate background Flush, but storage backpressure can drop
        // an ERROR rather than create unbounded memory growth or block the realtime caller.
        if (Volatile.Read(ref _fileSinkDisabled) == 0)
        {
            bool forceFlush = string.Equals(level, "ERROR", StringComparison.Ordinal);
            LogEntry entry = new(line, ForceFlush: forceFlush);
            if (forceFlush)
            {
                if (!_priorityFileQueue.Writer.TryWrite(entry))
                {
                    Interlocked.Increment(ref _droppedPriorityFileEntries);
                }
            }
            else
            {
                _fileQueue.Writer.TryWrite(entry);
            }
        }
    }

    private async Task RunFileWriterAsync(string logDirectory)
    {
        StreamWriter? writer = null;
        DateTime lastFlushUtc = DateTime.UtcNow;
        Task<bool>? priorityReadyTask = null;
        Task<bool>? ordinaryReadyTask = null;
        bool priorityCompleted = false;
        bool ordinaryCompleted = false;
        try
        {
            Directory.CreateDirectory(logDirectory);
            writer = new StreamWriter(LogPath, false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            PruneLogsNoThrow(logDirectory);

            while (true)
            {
                bool wroteAny = false;
                while (_priorityFileQueue.Reader.TryRead(out LogEntry priorityEntry))
                {
                    await writer.WriteLineAsync(priorityEntry.Line).ConfigureAwait(false);
                    await writer.FlushAsync().ConfigureAwait(false);
                    lastFlushUtc = DateTime.UtcNow;
                    wroteAny = true;
                }

                if (_fileQueue.Reader.TryRead(out LogEntry entry))
                {
                    await writer.WriteLineAsync(entry.Line).ConfigureAwait(false);
                    if ((DateTime.UtcNow - lastFlushUtc).TotalSeconds >= 1.0)
                    {
                        await writer.FlushAsync().ConfigureAwait(false);
                        lastFlushUtc = DateTime.UtcNow;
                    }
                    continue;
                }

                if (wroteAny)
                {
                    continue;
                }

                if (priorityCompleted && ordinaryCompleted)
                {
                    break;
                }

                // Keep at most one outstanding readiness waiter per channel. Creating a fresh
                // pair after every ordinary wake leaves the losing priority waiter registered
                // indefinitely when no ERROR arrives, which turns normal INFO traffic into
                // unbounded task growth.
                if (!priorityCompleted)
                {
                    priorityReadyTask ??= _priorityFileQueue.Reader.WaitToReadAsync().AsTask();
                }
                if (!ordinaryCompleted)
                {
                    ordinaryReadyTask ??= _fileQueue.Reader.WaitToReadAsync().AsTask();
                }

                Task<bool> completedTask = priorityReadyTask is null
                    ? ordinaryReadyTask!
                    : ordinaryReadyTask is null
                        ? priorityReadyTask!
                        : await Task.WhenAny(priorityReadyTask, ordinaryReadyTask).ConfigureAwait(false);
                bool canRead = await completedTask.ConfigureAwait(false);
                if (ReferenceEquals(completedTask, priorityReadyTask))
                {
                    priorityReadyTask = null;
                    priorityCompleted = !canRead;
                }
                else
                {
                    ordinaryReadyTask = null;
                    ordinaryCompleted = !canRead;
                }
            }

            await writer.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _fileSinkDisabled, 1);
            TryWriteFallback($"D10MotionControl file logging failed; continuing with in-memory logging only. {ex.Message}");
        }
        finally
        {
            try { writer?.Dispose(); } catch { }
        }
    }

    private void PruneLogsNoThrow(string logDirectory)
    {
        try
        {
            FileInfo[] logs = new DirectoryInfo(logDirectory)
                .GetFiles("D10MotionControl_*.log", SearchOption.TopDirectoryOnly)
                .OrderByDescending(static x => x.LastWriteTimeUtc)
                .ThenByDescending(static x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (FileInfo oldLog in logs.Skip(MaxRetainedLogFiles))
            {
                if (string.Equals(oldLog.FullName, LogPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try { oldLog.Delete(); } catch { }
            }
        }
        catch
        {
            // Retention is best-effort diagnostics housekeeping only.
        }
    }

    private static void TryWriteFallback(string message)
    {
        try { Console.Error.WriteLine(message); } catch { }
    }

    public void Dispose()
    {
        lock (_disposeGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _priorityFileQueue.Writer.TryComplete();
            _fileQueue.Writer.TryComplete();
        }

        // Shutdown may wait briefly for accepted log lines, but runtime callers never wait on disk.
        try { _fileWriterTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
    }
}
