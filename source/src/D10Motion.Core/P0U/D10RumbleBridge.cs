// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

internal sealed class D10RumbleBridge : IAsyncDisposable
{
    private const int MaximumContinuousRumbleMilliseconds = 30_000;
    private const byte ShortcutPulseStrength = 72;
    private const byte MotionTogglePulseStrength = 80;
    private const int ShortcutShortMilliseconds = 110;
    private const int ShortcutLongMilliseconds = 340;
    private const int MotionTogglePulseMilliseconds = 90;
    private const int MotionToggleGapMilliseconds = 55;
    private readonly WinUsbDevice _device;
    private readonly PipeRecord _ep02;
    private readonly ViGEmXbox360Output _virtualOutput;
    private readonly MotionSteeringSession _session;
    private readonly Action<string> _log;
    private readonly Channel<RumbleCommand> _queue;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gameGate = new();
    private RumbleTuning _tuning;
    private string _outputSource = "Game";
    private readonly SemaphoreSlim _shortcutFeedbackGate = new(1, 1);
    private readonly Task _writerTask;
    private readonly Task _safetyTask;
    private readonly TaskCompletionSource<string> _failureCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _sequence;
    private int _lastLarge;
    private int _lastSmall;
    private int _desiredLarge;
    private int _desiredSmall;
    private int _shortcutFeedbackActive;
    private long _lastNonZeroFeedbackQpc;
    private int _healthy = 1;
    private int _consecutiveWriteFailures;
    private bool _disposed;
    private bool _stopping;

    internal D10RumbleBridge(
        WinUsbDevice device,
        ViGEmXbox360Output virtualOutput,
        MotionSteeringSession session,
        RumbleTuning tuning,
        Action<string> log)
    {
        _device = device;
        _ep02 = device.GetEp02OutputPipe();
        _virtualOutput = virtualOutput;
        _session = session;
        _log = log;
        _tuning = tuning;
        _queue = Channel.CreateUnbounded<RumbleCommand>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
        _virtualOutput.RumbleFeedbackReceived += OnRumbleFeedbackReceived;
        _writerTask = Task.Run(WriterLoopAsync);
        _safetyTask = Task.Run(SafetyLoopAsync);
    }

    internal PipeRecord OutputPipe => _ep02;
    internal byte CurrentLargeMotor => checked((byte)Volatile.Read(ref _lastLarge));
    internal byte CurrentSmallMotor => checked((byte)Volatile.Read(ref _lastSmall));
    internal bool IsHealthy => Volatile.Read(ref _healthy) != 0;
    internal Task FailureCompletion => _failureCompletion.Task;
    internal string? FailureReason => _failureCompletion.Task.IsCompletedSuccessfully
        ? _failureCompletion.Task.Result
        : null;
    internal event Action<bool>? RumbleActiveChanged;

    internal byte RequestedLargeMotor => (byte)Volatile.Read(ref _desiredLarge);
    internal byte RequestedSmallMotor => (byte)Volatile.Read(ref _desiredSmall);
    internal string OutputSource => Volatile.Read(ref _outputSource);

    private (byte Large, byte Small) GameTarget() =>
        _tuning.ApplyGame(RequestedLargeMotor, RequestedSmallMotor);

    // All raw game requests and game output enqueue operations share one ordering boundary.
    private void OnRumbleFeedbackReceived(RumbleFeedbackState state)
    {
        Interlocked.Increment(ref _session.RumbleFeedbackEvents);
        lock (_gameGate)
        {
            if (_stopping) return;
            Volatile.Write(ref _desiredLarge, state.LargeMotor);
            Volatile.Write(ref _desiredSmall, state.SmallMotor);
            Volatile.Write(ref _lastNonZeroFeedbackQpc,
                state.LargeMotor != 0 || state.SmallMotor != 0 ? state.QpcTicks : 0);
            if (_shortcutFeedbackActive == 0) EnqueueGame("ViGEmFeedback", false);
        }
    }

    private void EnqueueGame(string source, bool force)
    {
        var (large, small) = GameTarget();
        _queue.Writer.TryWrite(new RumbleCommand(large, small, source, force, null));
    }

    internal void UpdateTuning(RumbleTuning tuning)
    {
        lock (_gameGate)
        {
            if (_stopping || _tuning == tuning) return;
            _tuning = tuning;
            ExpireGameRequest();
            if (_shortcutFeedbackActive == 0) EnqueueGame("RumbleTuning", false);
        }
    }

    private bool ExpireGameRequest()
    {
        long last = _lastNonZeroFeedbackQpc;
        if (last == 0 || (Stopwatch.GetTimestamp() - last) * 1000.0 / Stopwatch.Frequency < MaximumContinuousRumbleMilliseconds)
            return false;
        Volatile.Write(ref _desiredLarge, 0);
        Volatile.Write(ref _desiredSmall, 0);
        Volatile.Write(ref _lastNonZeroFeedbackQpc, 0);
        return true;
    }

    internal Task PlayShortcutFeedbackAsync(D10ShortcutFeedbackPattern pattern, CancellationToken token)
    {
        return WithTemporaryOutputAsync(async (tuning, ct) =>
        {
            byte strength = tuning.ApplyShortcut(ShortcutPulseStrength);
            switch (pattern)
            {
                case D10ShortcutFeedbackPattern.Short:
                    await PulseAsync(strength, strength, ShortcutShortMilliseconds, "ShortcutShort", ct).ConfigureAwait(false);
                    break;
                case D10ShortcutFeedbackPattern.Long:
                    await PulseAsync(strength, strength, ShortcutLongMilliseconds, "ShortcutLong", ct).ConfigureAwait(false);
                    break;
                case D10ShortcutFeedbackPattern.MotionToggle:
                    await AlternatingMotionToggleFeedbackAsync(tuning.ApplyShortcut(MotionTogglePulseStrength), ct).ConfigureAwait(false);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(pattern));
            }
        }, token, shortcutStrength: pattern == D10ShortcutFeedbackPattern.MotionToggle ? MotionTogglePulseStrength : ShortcutPulseStrength);
    }

    internal Task TestMotorsAsync(byte large, byte small, RumbleTuning expected, CancellationToken token) =>
        WithTemporaryOutputAsync((tuning, ct) =>
        {
            var (left, right) = tuning.ApplyGame(large, small);
            return PulseAsync(left, right, 500, "MotorTest", ct);
        }, token, expected: expected);

    private async Task WithTemporaryOutputAsync(Func<RumbleTuning, CancellationToken, Task> play, CancellationToken token, byte? shortcutStrength = null, RumbleTuning? expected = null)
    {
        using var playback = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        await _shortcutFeedbackGate.WaitAsync(playback.Token).ConfigureAwait(false);
        try
        {
            RumbleTuning tuning;
            lock (_gameGate)
            {
                if (_disposed || _stopping) throw new ObjectDisposedException(nameof(D10RumbleBridge));
                tuning = _tuning;
                if (expected is not null && expected != tuning) throw new InvalidOperationException("Rumble settings have not been applied.");
                if (shortcutStrength is byte rawStrength && tuning.ApplyShortcut(rawStrength) == 0) return;
                Volatile.Write(ref _shortcutFeedbackActive, 1);
            }
            try
            {
                await play(tuning, playback.Token).ConfigureAwait(false);
            }
            finally
            {
                Task? restore = null;
                lock (_gameGate)
                {
                    ExpireGameRequest();
                    Volatile.Write(ref _shortcutFeedbackActive, 0);
                    if (!_stopping)
                    {
                        var (large, small) = GameTarget();
                        restore = QueueAndWaitAsync(large, small, "ShortcutFeedbackRestore", true, CancellationToken.None);
                    }
                }
                if (restore is not null) await restore.ConfigureAwait(false);
            }
        }
        finally
        {
            _shortcutFeedbackGate.Release();
        }
    }

    private async Task AlternatingMotionToggleFeedbackAsync(byte strength, CancellationToken token)
    {
        await PulseAsync(strength, 0, MotionTogglePulseMilliseconds, "MotionToggleLeft1", token).ConfigureAwait(false);
        await Task.Delay(MotionToggleGapMilliseconds, token).ConfigureAwait(false);
        await PulseAsync(0, strength, MotionTogglePulseMilliseconds, "MotionToggleRight1", token).ConfigureAwait(false);
        await Task.Delay(MotionToggleGapMilliseconds, token).ConfigureAwait(false);
        await PulseAsync(strength, 0, MotionTogglePulseMilliseconds, "MotionToggleLeft2", token).ConfigureAwait(false);
        await Task.Delay(MotionToggleGapMilliseconds, token).ConfigureAwait(false);
        await PulseAsync(0, strength, MotionTogglePulseMilliseconds, "MotionToggleRight2", token).ConfigureAwait(false);
    }

    private async Task PulseAsync(
        byte large,
        byte small,
        int durationMilliseconds,
        string source,
        CancellationToken token)
    {
        await QueueAndWaitAsync(large, small, source, force: true, token).ConfigureAwait(false);
        await Task.Delay(durationMilliseconds, token).ConfigureAwait(false);
        await QueueAndWaitAsync(0, 0, source + "Stop", force: true, token).ConfigureAwait(false);
    }

    private async Task QueueAndWaitAsync(byte large, byte small, string source, bool force, CancellationToken token)
    {
        if (!IsHealthy || _writerTask.IsCompleted)
        {
            throw new IOException("Rumble writer is unavailable.");
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new RumbleCommand(large, small, source, force, completion);
        lock (_gameGate)
        {
            if ((_stopping && source != "Shutdown") || !_queue.Writer.TryWrite(command))
                throw new IOException("Rumble writer queue is closed.");
        }

        // A writer can fail after the preflight check but before it consumes this command.
        // Race the command completion against both health publication and worker completion so
        // no caller (especially the CancellationToken.None shortcut-restore path) can remain
        // orphaned behind a dead queue and block full-session recycle.
        Task finished = await Task.WhenAny(
                completion.Task,
                _failureCompletion.Task,
                _writerTask)
            .WaitAsync(token)
            .ConfigureAwait(false);
        if (ReferenceEquals(finished, completion.Task))
        {
            await completion.Task.ConfigureAwait(false);
            return;
        }

        throw new IOException(FailureReason ?? "Rumble writer ended before completing the command.");
    }

    private async Task WriterLoopAsync()
    {
        try
        {
            await foreach (RumbleCommand command in _queue.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                if (!command.Force && command.LargeMotor == CurrentLargeMotor && command.SmallMotor == CurrentSmallMotor)
                {
                    command.Completion?.TrySetResult(true);
                    continue;
                }

                WriteCommand(command);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
        catch (Exception ex)
        {
            _session.RecordError(Marshal.GetHRForException(ex), "Rumble writer failed: " + ex.Message);
            _log("Rumble writer failed: " + ex.Message);
            SignalUnhealthy("Rumble writer terminated unexpectedly: " + ex.Message);
        }
    }

    private void WriteCommand(RumbleCommand command)
    {
        long qpc = Stopwatch.GetTimestamp();
        long sequence = Interlocked.Increment(ref _sequence);
        byte[] packet = BuildXbox360RumblePacket(command.LargeMotor, command.SmallMotor);
        Exception? failure = null;
        try
        {
            CompleteWrite(command, packet, sequence, qpc);
            Volatile.Write(ref _consecutiveWriteFailures, 0);
            return;
        }
        catch (Exception ex)
        {
            failure = ex;
            RecordWriteFailure(command, packet, sequence, qpc, ex);
        }

        // EP02 is an independent output plane. Give a single failed command one explicit
        // ResetPipe + retry before escalating; input remains alive unless failures persist.
        bool resetSucceeded = false;
        try
        {
            if (_device.TryResetPipe(_ep02, out int resetError))
            {
                resetSucceeded = true;
            }
            else
            {
                _session.RecordError(
                    resetError,
                    "Rumble WinUsb_ResetPipe failed: " + NativeMethods.ErrorMessage(resetError));
            }
        }
        catch (Exception resetEx)
        {
            _session.RecordError(
                Marshal.GetHRForException(resetEx),
                "Rumble WinUsb_ResetPipe threw: " + resetEx.Message);
        }

        if (resetSucceeded)
        {
            long retryQpc = Stopwatch.GetTimestamp();
            long retrySequence = Interlocked.Increment(ref _sequence);
            try
            {
                CompleteWrite(command, packet, retrySequence, retryQpc);
                Volatile.Write(ref _consecutiveWriteFailures, 0);
                return;
            }
            catch (Exception retryEx)
            {
                failure = retryEx;
                RecordWriteFailure(command, packet, retrySequence, retryQpc, retryEx);
            }
        }

        int failures = Interlocked.Increment(ref _consecutiveWriteFailures);
        int errorCode = failure is WinUsbTransferException transfer
            ? transfer.ErrorCode
            : failure is null
                ? 0
                : Marshal.GetHRForException(failure);
        if (errorCode is NativeMethods.ERROR_DEVICE_NOT_CONNECTED or NativeMethods.ERROR_INVALID_HANDLE ||
            failures >= 3)
        {
            SignalUnhealthy(
                $"EP02 rumble output failed {failures} consecutive command(s): " +
                (failure?.Message ?? NativeMethods.ErrorMessage(errorCode)));
        }
        else if (!_stop.IsCancellationRequested && IsHealthy)
        {
            // ViGEm can publish a motor state only once. If that lone command fails, waiting for
            // an unrelated future state change would leave the output plane falsely healthy.
            // Queue the newest desired game state as a bounded health probe; success resets the
            // breaker, while at most three failed commands escalate to full-session recycle.
            lock (_gameGate)
            {
                if (!_stopping && _shortcutFeedbackActive == 0) EnqueueGame("OutputRecoveryProbe", true);
            }
        }

        command.Completion?.TrySetException(failure ?? new IOException("EP02 rumble output failed."));
    }

    private void CompleteWrite(
        RumbleCommand command,
        byte[] packet,
        long sequence,
        long qpc)
    {
        _device.WriteRumblePacket(packet);
        Volatile.Write(ref _lastLarge, command.LargeMotor);
        Volatile.Write(ref _lastSmall, command.SmallMotor);
        Volatile.Write(ref _outputSource, command.Source.StartsWith("MotorTest", StringComparison.Ordinal) ? "Test" :
            command.Source.StartsWith("MotionToggle", StringComparison.Ordinal) ||
            command.Source is "ShortcutShort" or "ShortcutShortStop" or "ShortcutLong" or "ShortcutLongStop" ? "Shortcut" : "Game");
        RumbleActiveChanged?.Invoke(command.LargeMotor != 0 || command.SmallMotor != 0);
        Interlocked.Increment(ref _session.RumbleWrites);
        if (command.LargeMotor == 0 && command.SmallMotor == 0)
        {
            Interlocked.Increment(ref _session.RumbleStopWrites);
        }

        _session.RecordRumble(new RumbleTransferRecord(
            sequence,
            qpc,
            (qpc - _session.StartedQpc) * 1000.0 / Stopwatch.Frequency,
            command.Source,
            command.LargeMotor,
            command.SmallMotor,
            command.LargeMotor,
            command.SmallMotor,
            true,
            0,
            Convert.ToHexString(packet),
            string.Empty));
        command.Completion?.TrySetResult(true);
    }

    private void RecordWriteFailure(
        RumbleCommand command,
        byte[] packet,
        long sequence,
        long qpc,
        Exception exception)
    {
        int error = exception is WinUsbTransferException transfer
            ? transfer.ErrorCode
            : Marshal.GetHRForException(exception);
        Interlocked.Increment(ref _session.RumbleWriteErrors);
        _session.RecordError(error, "Rumble write failed: " + exception.Message);
        _session.RecordRumble(new RumbleTransferRecord(
            sequence,
            qpc,
            (qpc - _session.StartedQpc) * 1000.0 / Stopwatch.Frequency,
            command.Source,
            command.LargeMotor,
            command.SmallMotor,
            CurrentLargeMotor,
            CurrentSmallMotor,
            false,
            error,
            Convert.ToHexString(packet),
            exception.Message));
    }

    private void SignalUnhealthy(string reason)
    {
        if (Interlocked.Exchange(ref _healthy, 0) == 0)
        {
            return;
        }

        _session.RecordError(0, reason);
        _log(reason);
        _failureCompletion.TrySetResult(reason);
    }

    private async Task SafetyLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(250, _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                lock (_gameGate)
                {
                    if (!_stopping && _shortcutFeedbackActive == 0 && ExpireGameRequest())
                    {
                        if (CurrentLargeMotor != 0 || CurrentSmallMotor != 0)
                            _log("Rumble safety limit reached; forcing motor stop after 30 seconds without a refreshed non-zero feedback event.");
                        EnqueueGame("SafetyTimeout", true);
                    }
                }
            }
        }
        catch (Exception ex) when (!_stop.IsCancellationRequested)
        {
            _session.RecordError(Marshal.GetHRForException(ex), "Rumble safety worker failed: " + ex.Message);
            SignalUnhealthy("Rumble safety worker terminated unexpectedly: " + ex.Message);
        }
    }

    internal void StopNowBestEffort(string source)
    {
        Volatile.Write(ref _desiredLarge, 0);
        Volatile.Write(ref _desiredSmall, 0);
        try
        {
            byte[] packet = BuildXbox360RumblePacket(0, 0);
            _device.WriteRumblePacket(packet);
            Volatile.Write(ref _lastLarge, 0);
            Volatile.Write(ref _lastSmall, 0);
            RumbleActiveChanged?.Invoke(false);
            Interlocked.Increment(ref _session.RumbleWrites);
            Interlocked.Increment(ref _session.RumbleStopWrites);
        }
        catch
        {
            // Best effort only during process shutdown.
        }
    }

    internal async Task StopAsync()
    {
        if (_stop.IsCancellationRequested) return;
        _virtualOutput.RumbleFeedbackReceived -= OnRumbleFeedbackReceived;
        lock (_gameGate)
        {
            _stopping = true;
            Volatile.Write(ref _desiredLarge, 0);
            Volatile.Write(ref _desiredSmall, 0);
        }
        try
        {
            if (!IsHealthy || _writerTask.IsCompleted)
            {
                throw new IOException("Rumble writer is unavailable during shutdown.");
            }

            using var stopTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(750));
            await QueueAndWaitAsync(0, 0, "Shutdown", force: true, stopTimeout.Token).ConfigureAwait(false);
        }
        catch
        {
            StopNowBestEffort("ShutdownFallback");
        }

        _queue.Writer.TryComplete();
        _stop.Cancel();
        try { await Task.WhenAll(_writerTask, _safetyTask).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _session.RecordError(Marshal.GetHRForException(ex), "Rumble workers ended with error during shutdown: " + ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync().ConfigureAwait(false);

        // A named-pipe feedback request can overlap a physical disconnect. Wait until
        // its owner has left the critical section before disposing the semaphore.
        await _shortcutFeedbackGate.WaitAsync().ConfigureAwait(false);
        _shortcutFeedbackGate.Release();
        _shortcutFeedbackGate.Dispose();
        _stop.Dispose();
    }

    private static byte[] BuildXbox360RumblePacket(byte largeMotor, byte smallMotor) =>
        new byte[] { 0x00, 0x08, 0x00, largeMotor, smallMotor, 0x00, 0x00, 0x00 };

    private sealed record RumbleCommand(
        byte LargeMotor,
        byte SmallMotor,
        string Source,
        bool Force,
        TaskCompletionSource<bool>? Completion);
}
