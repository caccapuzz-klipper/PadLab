// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Numerics;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using D10Motion.Core.Profiles;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

internal sealed class MotionSteeringSession
{
    private const int MaxOutputChanges = 500_000;
    private const int MaxMotionSourceRecords = 500_000;
    private const int MaxMotionRecords = 500_000;
    private const int MaxRumbleRecords = 100_000;
    private const int MaxErrorRecords = 10_000;
    private const int MaxWirelessSlotRecords = 500_000;
    private const int DiagnosticOutputCapacity = 60_000;
    private const int DiagnosticMotionSourceCapacity = 30_000;
    private const int DiagnosticMotionCapacity = 30_000;
    private const int DiagnosticRumbleCapacity = 10_000;
    private const int DiagnosticErrorCapacity = 2_000;
    private const int DiagnosticWirelessSlotCapacity = 50_000;
    private const int MaxRetainedDiagnosticCaptures = 12;
    private const int MaxRetainedEngineeringFeedbackSessions = 4;
    private const int MaxRetainedIncompleteArtifactDirectories = 2;
    private readonly ConcurrentQueue<OutputChangeRecord> _outputChanges = new();
    private readonly ConcurrentQueue<MotionSourceRecord> _motionSourceRecords = new();
    private readonly ConcurrentQueue<MotionRecord> _motionRecords = new();
    private readonly ConcurrentQueue<RuntimeErrorRecord> _errors = new();
    private readonly ConcurrentQueue<RumbleTransferRecord> _rumbleRecords = new();
    private readonly ConcurrentQueue<WirelessSlotRecord> _wirelessSlotRecords = new();
    private readonly ConcurrentQueue<OutputChangeRecord> _diagnosticOutputs = new();
    private readonly ConcurrentQueue<MotionSourceRecord> _diagnosticMotionSource = new();
    private readonly ConcurrentQueue<MotionRecord> _diagnosticMotion = new();
    private readonly ConcurrentQueue<RumbleTransferRecord> _diagnosticRumble = new();
    private readonly ConcurrentQueue<RuntimeErrorRecord> _diagnosticErrors = new();
    private readonly ConcurrentQueue<WirelessSlotRecord> _diagnosticWirelessSlots = new();
    private long _outputRecordDrops;
    private long _motionSourceRecordDrops;
    private long _motionRecordDrops;
    private long _rumbleRecordDrops;
    private long _errorRecordDrops;
    private long _wirelessSlotRecordDrops;
    private long _outputBufferedCount;
    private long _motionSourceBufferedCount;
    private long _motionBufferedCount;
    private long _rumbleBufferedCount;
    private long _errorBufferedCount;
    private long _wirelessSlotBufferedCount;
    private long _diagnosticOutputCount;
    private long _diagnosticMotionSourceCount;
    private long _diagnosticMotionCount;
    private long _diagnosticRumbleCount;
    private long _diagnosticErrorCount;
    private long _diagnosticWirelessSlotCount;
    private long _diagnosticOutputDrops;
    private long _diagnosticMotionSourceDrops;
    private long _diagnosticMotionDrops;
    private long _diagnosticRumbleDrops;
    private long _diagnosticErrorDrops;
    private long _diagnosticWirelessSlotDrops;
    private long _diagnosticLatestElapsedMicroseconds;
    private int _engineeringFullCaptureEnabled;
    private int _engineeringFullCaptureWasEnabled;
    private readonly object _engineeringCaptureGate = new();
    private readonly object _diagnosticContextGate = new();
    private const int EngineeringMetadataPruneMinimumSegments = 128;
    private readonly List<EngineeringCaptureSegment> _engineeringCaptureSegments = new();
    private readonly List<EngineeringInterpretationSegment> _engineeringInterpretationSegments = new();
    private readonly List<DiagnosticInterpretationSegment> _diagnosticInterpretationSegments = new();
    private int _nextEngineeringCaptureMetadataPruneCount = EngineeringMetadataPruneMinimumSegments;
    private int _nextEngineeringInterpretationMetadataPruneCount = EngineeringMetadataPruneMinimumSegments;
    private long _engineeringCaptureSegmentMetadataPruned;
    private long _engineeringInterpretationSegmentMetadataPruned;
    private EngineeringCounterSnapshot? _engineeringCounterBaseline;
    private int _engineeringCaptureGeneration;
    private int _engineeringActiveCaptureGeneration;
    private DateTimeOffset _engineeringActiveSegmentStartedAtUtc;
    private long _engineeringActiveSegmentStartedQpc;
    private DateTimeOffset _engineeringActiveInterpretationStartedAtUtc;
    private long _engineeringActiveInterpretationStartedQpc;
    private DiagnosticInterpretationContext? _engineeringActiveInterpretationContext;
    private DateTimeOffset _diagnosticActiveInterpretationStartedAtUtc;
    private long _diagnosticActiveInterpretationStartedQpc;
    private DiagnosticInterpretationContext? _diagnosticActiveInterpretationContext;
    private readonly DateTimeOffset _artifactSessionStartedAtUtc;
    private readonly Guid _artifactSessionId;
    private readonly int _artifactProcessId;
    private readonly Func<long> _droppedPriorityLogFileEntriesProvider;

    internal MotionSteeringSession(
        DateTimeOffset artifactSessionStartedAtUtc,
        Guid artifactSessionId,
        int artifactProcessId,
        Func<long>? droppedPriorityLogFileEntriesProvider = null)
    {
        _artifactSessionStartedAtUtc = artifactSessionStartedAtUtc.ToUniversalTime();
        _artifactSessionId = artifactSessionId;
        _artifactProcessId = artifactProcessId;
        _droppedPriorityLogFileEntriesProvider = droppedPriorityLogFileEntriesProvider ?? (() => 0);
        StartedAt = DateTimeOffset.Now;
        StartedQpc = Stopwatch.GetTimestamp();
    }

    internal DateTimeOffset StartedAt { get; }
    internal long StartedQpc { get; }
    internal DateTimeOffset CompletedAt { get; set; }
    internal string DevicePath { get; set; } = string.Empty;
    internal string DeviceInstanceId { get; set; } = string.Empty;
    internal string DeviceKind { get; set; } = "Unknown";
    internal string MotionSourceName { get; set; } = "Unknown";
    internal string ProfileName { get; set; } = string.Empty;
    internal MotionProfile DiagnosticProfile { get; set; } = MotionProfile.CreateDefault();
    internal D10DeviceKind DiagnosticDeviceKind { get; set; } = D10DeviceKind.WiredUsb;
    internal WirelessAccelCalibration? DiagnosticWirelessAccelCalibration { get; set; }
    internal WiredAccelCalibration? DiagnosticWiredAccelCalibration { get; set; }
    internal CalibrationResult Calibration { get; set; }
    internal ThreeDimensionalCenterCalibration? ThreeDimensionalCalibration { get; set; }
    internal long Ep81Reports;
    internal long ValidEp81Reports;
    internal long InvalidEp81Reports;
    internal long Ep81ReadTimeouts;
    internal long Ep81ReadErrors;
    internal long Ep83Reports;
    internal long ValidEp83Reports;
    internal long InvalidEp83Reports;
    internal long Ep83ReadTimeouts;
    internal long Ep83ReadErrors;
    internal long C05AReports;
    internal long C05CReports;
    internal long InvalidC05CReports;
    internal long WirelessRollingDeltaTotal;
    internal int LastWirelessRollingCounter;
    internal string WirelessTimerType = "NotStarted";
    internal int WirelessTimerCreationError;
    internal long WirelessExecutedSlots;
    internal long WirelessFailedRequestSlots;
    internal long WirelessSkippedSlots;
    internal long WirelessSkipped5ASlots;
    internal long WirelessSkipped5CSlots;
    internal long WirelessConfigurationChanges;
    internal long WirelessConfigurationGeneration;
    internal int WirelessMotionTargetHz = WirelessReportRatePolicy.FormalMotionRateHz;
    internal int WirelessSpecialTargetHz = WirelessReportRatePolicy.FormalSpecialRateHz;
    internal long MotionUpdates;
    internal long MotionSourceSamplesOverwrittenBeforeFusion;
    internal long LastMotionSourceSequenceGap;
    internal long LastMotionGenerationBaselineSequence;
    internal long LastMotionConsumerSourceAgeMicroseconds;
    internal long LastMotionConsumerIntervalMicroseconds;
    internal long MotionConsumerQueueDepth;
    internal long MotionConsumerQueueHighWatermark;
    internal long MotionConsumerQueueWakeups;
    internal long MotionConsumerQueueBatches;
    internal long MotionConsumerQueueMaxBatchSize;
    internal long OutputSubmissions;
    internal long WatchdogNeutralizations;
    internal long MotionFallbacks;
    internal long RumbleFeedbackEvents;
    internal long RumbleWrites;
    internal long RumbleStopWrites;
    internal long RumbleWriteErrors;
    internal long ConnectionAttempts;
    internal long SuccessfulConnections;
    internal long DeviceDisconnects;
    internal long Reconnections;
    internal long LastValidEp81Qpc;
    internal long LastValidEp83Qpc;
    internal D10GamepadState LastPhysicalState;
    internal D10GamepadState LastOutputState;
    internal D10SpecialButtons LastSpecialButtons;
    internal MotionSourceRecord? LastMotionSourceRecord;
    internal SteeringSample LastMotionSample;
    internal MouseMotionResult LastMouseMotion;
    internal volatile bool MotionOverrideEnabled;

    internal sealed record DiagnosticInterpretationContext(
        string DevicePath,
        string DeviceInstanceId,
        string DeviceKind,
        string MotionSourceName,
        string ProfileName,
        MotionProfile Profile,
        D10DeviceKind DeviceKindValue,
        WirelessAccelCalibration? WirelessAccelCalibration,
        WiredAccelCalibration? WiredAccelCalibration,
        Vector3? ControlCenter);

    internal void UpdateDiagnosticContext(
        string devicePath,
        string deviceInstanceId,
        string deviceKind,
        string motionSourceName,
        MotionProfile profile,
        D10DeviceKind diagnosticDeviceKind,
        WirelessAccelCalibration? wirelessAccelCalibration,
        WiredAccelCalibration? wiredAccelCalibration)
    {
        ArgumentNullException.ThrowIfNull(profile);
        MotionProfile validated = profile.CloneValidated();
        lock (_engineeringCaptureGate)
        {
            DateTimeOffset boundaryUtc = DateTimeOffset.UtcNow;
            long boundaryQpc = Stopwatch.GetTimestamp();
            lock (_diagnosticContextGate)
            {
                CloseEngineeringInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                CloseDiagnosticInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                DevicePath = devicePath;
                DeviceInstanceId = deviceInstanceId;
                DeviceKind = deviceKind;
                MotionSourceName = motionSourceName;
                DiagnosticProfile = validated;
                ProfileName = validated.Name;
                DiagnosticDeviceKind = diagnosticDeviceKind;
                DiagnosticWirelessAccelCalibration = wirelessAccelCalibration;
                DiagnosticWiredAccelCalibration = wiredAccelCalibration;
                _diagnosticControlCenter = null;
                StartDiagnosticInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                StartEngineeringInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                PruneDiagnosticInterpretationMetadataLocked();
            }
        }
    }

    internal void UpdateDiagnosticProfileContext(MotionProfile profile, D10DeviceKind? deviceKind = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        MotionProfile validated = profile.CloneValidated();
        lock (_engineeringCaptureGate)
        {
            DateTimeOffset boundaryUtc = DateTimeOffset.UtcNow;
            long boundaryQpc = Stopwatch.GetTimestamp();
            lock (_diagnosticContextGate)
            {
                CloseEngineeringInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                CloseDiagnosticInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                DiagnosticProfile = validated;
                ProfileName = validated.Name;
                if (deviceKind.HasValue)
                {
                    DiagnosticDeviceKind = deviceKind.Value;
                }
                StartDiagnosticInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                StartEngineeringInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                PruneDiagnosticInterpretationMetadataLocked();
            }
        }
    }

    private Vector3? _diagnosticControlCenter;

    internal void UpdateDiagnosticControlCenter(Vector3? center)
    {
        lock (_engineeringCaptureGate)
        {
            DateTimeOffset boundaryUtc = DateTimeOffset.UtcNow;
            long boundaryQpc = Stopwatch.GetTimestamp();
            lock (_diagnosticContextGate)
            {
                CloseEngineeringInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                CloseDiagnosticInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                _diagnosticControlCenter = center;
                StartDiagnosticInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                StartEngineeringInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                PruneDiagnosticInterpretationMetadataLocked();
            }
        }
    }

    internal void UpdateDiagnosticDisconnectedContext()
    {
        lock (_engineeringCaptureGate)
        {
            DateTimeOffset boundaryUtc = DateTimeOffset.UtcNow;
            long boundaryQpc = Stopwatch.GetTimestamp();
            lock (_diagnosticContextGate)
            {
                CloseEngineeringInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                CloseDiagnosticInterpretationSegmentLocked(boundaryUtc, boundaryQpc);
                DevicePath = string.Empty;
                DeviceInstanceId = string.Empty;
                DeviceKind = "Unknown";
                MotionSourceName = "Disconnected";
                DiagnosticWirelessAccelCalibration = null;
                DiagnosticWiredAccelCalibration = null;
                _diagnosticControlCenter = null;
                ThreeDimensionalCalibration = null;
                _engineeringActiveInterpretationContext = null;
                _diagnosticActiveInterpretationContext = null;
                PruneDiagnosticInterpretationMetadataLocked();
            }
        }
    }

    private void CloseDiagnosticInterpretationSegmentLocked(DateTimeOffset completedAtUtc, long completedQpc)
    {
        if (_diagnosticActiveInterpretationContext is null)
        {
            return;
        }

        _diagnosticInterpretationSegments.Add(new DiagnosticInterpretationSegment(
            _diagnosticActiveInterpretationStartedAtUtc,
            _diagnosticActiveInterpretationStartedQpc,
            completedAtUtc,
            Math.Max(_diagnosticActiveInterpretationStartedQpc, completedQpc),
            _diagnosticActiveInterpretationContext));
        _diagnosticActiveInterpretationContext = null;
    }

    private void StartDiagnosticInterpretationSegmentLocked(DateTimeOffset startedAtUtc, long startedQpc)
    {
        _diagnosticActiveInterpretationStartedAtUtc = startedAtUtc;
        _diagnosticActiveInterpretationStartedQpc = startedQpc;
        _diagnosticActiveInterpretationContext = SnapshotDiagnosticInterpretationContextLocked();
    }

    private void PruneDiagnosticInterpretationMetadataLocked()
    {
        long? oldestRetainedQpc = null;
        if (_diagnosticMotionSource.TryPeek(out MotionSourceRecord? source))
        {
            oldestRetainedQpc = source.SourceQpcTicks;
        }
        if (_diagnosticMotion.TryPeek(out MotionRecord? motion))
        {
            oldestRetainedQpc = oldestRetainedQpc.HasValue
                ? Math.Min(oldestRetainedQpc.Value, motion.SourceQpcTicks)
                : motion.SourceQpcTicks;
        }

        if (!oldestRetainedQpc.HasValue)
        {
            _diagnosticInterpretationSegments.Clear();
            return;
        }

        _diagnosticInterpretationSegments.RemoveAll(x => x.CompletedQpc < oldestRetainedQpc.Value);
    }

    private void CloseEngineeringInterpretationSegmentLocked(DateTimeOffset completedAtUtc, long completedQpc)
    {
        if (!EngineeringFullCaptureEnabled || _engineeringActiveInterpretationContext is null)
        {
            return;
        }

        _engineeringInterpretationSegments.Add(new EngineeringInterpretationSegment(
            _engineeringActiveInterpretationStartedAtUtc,
            _engineeringActiveInterpretationStartedQpc,
            completedAtUtc,
            Math.Max(_engineeringActiveInterpretationStartedQpc, completedQpc),
            _engineeringActiveInterpretationContext));
        _engineeringActiveInterpretationContext = null;
        PruneEngineeringInterpretationMetadataLocked(force: false);
    }

    private void StartEngineeringInterpretationSegmentLocked(DateTimeOffset startedAtUtc, long startedQpc)
    {
        if (!EngineeringFullCaptureEnabled)
        {
            return;
        }

        _engineeringActiveInterpretationStartedAtUtc = startedAtUtc;
        _engineeringActiveInterpretationStartedQpc = startedQpc;
        _engineeringActiveInterpretationContext = SnapshotDiagnosticInterpretationContextLocked();
    }

    private DiagnosticInterpretationContext SnapshotDiagnosticInterpretationContext()
    {
        lock (_diagnosticContextGate)
        {
            return SnapshotDiagnosticInterpretationContextLocked();
        }
    }

    private (
        DiagnosticInterpretationContext Context,
        long CutoffQpc,
        DiagnosticInterpretationSegment[] InterpretationSegments) SnapshotDiagnosticInterpretationContextAtCutoff()
    {
        lock (_diagnosticContextGate)
        {
            // Keep current context, historical interpretation timeline and accepted Mark cutoff
            // in one critical section. Background export therefore never re-reads live context,
            // while historical rows remain interpreted by the Profile/device active at their QPC.
            PruneDiagnosticInterpretationMetadataLocked();
            long cutoffQpc = Stopwatch.GetTimestamp();
            DateTimeOffset cutoffUtc = DateTimeOffset.UtcNow;
            var segments = new List<DiagnosticInterpretationSegment>(_diagnosticInterpretationSegments);
            if (_diagnosticActiveInterpretationContext is not null &&
                _diagnosticActiveInterpretationStartedQpc <= cutoffQpc)
            {
                segments.Add(new DiagnosticInterpretationSegment(
                    _diagnosticActiveInterpretationStartedAtUtc,
                    _diagnosticActiveInterpretationStartedQpc,
                    cutoffUtc,
                    cutoffQpc,
                    _diagnosticActiveInterpretationContext));
            }
            return (SnapshotDiagnosticInterpretationContextLocked(), cutoffQpc, segments.ToArray());
        }
    }

    private DiagnosticInterpretationContext SnapshotDiagnosticInterpretationContextLocked() => new(
        DevicePath,
        DeviceInstanceId,
        DeviceKind,
        MotionSourceName,
        ProfileName,
        DiagnosticProfile.CloneValidated(),
        DiagnosticDeviceKind,
        DiagnosticWirelessAccelCalibration,
        DiagnosticWiredAccelCalibration,
        _diagnosticControlCenter);

    internal bool EngineeringFullCaptureEnabled => Volatile.Read(ref _engineeringFullCaptureEnabled) != 0;
    internal bool HasEngineeringFullCaptureData => Volatile.Read(ref _engineeringFullCaptureWasEnabled) != 0;

    internal void ClearEngineeringFullCaptureAfterSuccessfulExport()
    {
        lock (_engineeringCaptureGate)
        {
            if (EngineeringFullCaptureEnabled)
            {
                throw new InvalidOperationException("Engineering Diagnostics 仍在采集中，不能清理已导出数据。");
            }

            DrainQueue(_outputChanges);
            DrainQueue(_motionSourceRecords);
            DrainQueue(_motionRecords);
            DrainQueue(_errors);
            DrainQueue(_rumbleRecords);
            DrainQueue(_wirelessSlotRecords);
            Interlocked.Exchange(ref _outputBufferedCount, 0);
            Interlocked.Exchange(ref _motionSourceBufferedCount, 0);
            Interlocked.Exchange(ref _motionBufferedCount, 0);
            Interlocked.Exchange(ref _errorBufferedCount, 0);
            Interlocked.Exchange(ref _rumbleBufferedCount, 0);
            Interlocked.Exchange(ref _wirelessSlotBufferedCount, 0);
            Interlocked.Exchange(ref _outputRecordDrops, 0);
            Interlocked.Exchange(ref _motionSourceRecordDrops, 0);
            Interlocked.Exchange(ref _motionRecordDrops, 0);
            Interlocked.Exchange(ref _errorRecordDrops, 0);
            Interlocked.Exchange(ref _rumbleRecordDrops, 0);
            Interlocked.Exchange(ref _wirelessSlotRecordDrops, 0);
            _engineeringCaptureSegments.Clear();
            _engineeringInterpretationSegments.Clear();
            _engineeringCounterBaseline = null;
            _engineeringActiveInterpretationContext = null;
            _engineeringActiveCaptureGeneration = 0;
            _engineeringCaptureSegmentMetadataPruned = 0;
            _engineeringInterpretationSegmentMetadataPruned = 0;
            _nextEngineeringCaptureMetadataPruneCount = EngineeringMetadataPruneMinimumSegments;
            _nextEngineeringInterpretationMetadataPruneCount = EngineeringMetadataPruneMinimumSegments;
            Volatile.Write(ref _engineeringFullCaptureWasEnabled, 0);
        }
    }

    private static void DrainQueue<T>(ConcurrentQueue<T> queue)
    {
        while (queue.TryDequeue(out _)) { }
    }

    private sealed record EngineeringCounterSnapshot(
        DateTimeOffset SampleStartedAtUtc,
        long SampleStartedQpc,
        DateTimeOffset SampleCompletedAtUtc,
        long SampleCompletedQpc,
        Dictionary<string, long> Counters);

    private sealed record EngineeringCaptureSegment(
        int CaptureGeneration,
        DateTimeOffset StartedAtUtc,
        long StartedQpc,
        DateTimeOffset CompletedAtUtc,
        long CompletedQpc,
        DateTimeOffset CounterBaselineSampleStartedAtUtc,
        long CounterBaselineSampleStartedQpc,
        DateTimeOffset CounterBaselineSampleCompletedAtUtc,
        long CounterBaselineSampleCompletedQpc,
        DateTimeOffset CounterCompletionSampleStartedAtUtc,
        long CounterCompletionSampleStartedQpc,
        DateTimeOffset CounterCompletionSampleCompletedAtUtc,
        long CounterCompletionSampleCompletedQpc,
        IReadOnlyDictionary<string, long> CounterBaselineValues,
        IReadOnlyDictionary<string, long> CounterCompletionValues,
        IReadOnlyDictionary<string, long> CounterDeltas);

    private sealed record EngineeringExportWindow(
        EngineeringCaptureSegment[] Segments,
        EngineeringInterpretationSegment[] InterpretationSegments,
        Dictionary<string, long> Counters,
        long GuaranteedFloorQpc,
        long WindowStartQpc,
        long WindowEndQpc,
        bool TruncatedByRollover,
        bool StartAlignedByCounterCheckpoint);

    private sealed record EngineeringInterpretationSegment(
        DateTimeOffset StartedAtUtc,
        long StartedQpc,
        DateTimeOffset CompletedAtUtc,
        long CompletedQpc,
        DiagnosticInterpretationContext Context);

    internal sealed record DiagnosticInterpretationSegment(
        DateTimeOffset StartedAtUtc,
        long StartedQpc,
        DateTimeOffset CompletedAtUtc,
        long CompletedQpc,
        DiagnosticInterpretationContext Context);

    internal bool EnableEngineeringFullCapture()
    {
        lock (_engineeringCaptureGate)
        {
            if (EngineeringFullCaptureEnabled)
            {
                return false;
            }

            // Establish one counter/QPC baseline while producers are still gated off, then
            // publish capture-on. Engineering producers that observe enabled=true also take
            // _engineeringCaptureGate before enqueueing, so no record can precede this baseline.
            _engineeringActiveCaptureGeneration = checked(++_engineeringCaptureGeneration);
            _engineeringCounterBaseline = CaptureEngineeringCounterSnapshot();
            _engineeringActiveSegmentStartedQpc = _engineeringCounterBaseline.SampleCompletedQpc;
            _engineeringActiveSegmentStartedAtUtc = _engineeringCounterBaseline.SampleCompletedAtUtc;
            Volatile.Write(ref _engineeringFullCaptureEnabled, 1);
            lock (_diagnosticContextGate)
            {
                StartEngineeringInterpretationSegmentLocked(
                    _engineeringActiveSegmentStartedAtUtc,
                    _engineeringActiveSegmentStartedQpc);
            }
            Volatile.Write(ref _engineeringFullCaptureWasEnabled, 1);
            return true;
        }
    }

    internal bool DisableEngineeringFullCapture()
    {
        lock (_engineeringCaptureGate)
        {
            if (!EngineeringFullCaptureEnabled)
            {
                return false;
            }

            // Producers that observed enabled=true must acquire this same gate before enqueueing.
            // Therefore reaching this point means all accepted in-flight Engineering records are
            // already committed. Take one final counter/QPC snapshot, use it as the exact record
            // segment end, then publish capture-off before releasing the gate.
            long completedQpc = Stopwatch.GetTimestamp();
            DateTimeOffset completedAtUtc = DateTimeOffset.UtcNow;
            lock (_diagnosticContextGate)
            {
                CloseEngineeringInterpretationSegmentLocked(completedAtUtc, completedQpc);
            }
            Volatile.Write(ref _engineeringFullCaptureEnabled, 0);
            EngineeringCounterSnapshot counterCompleted = CaptureEngineeringCounterSnapshot();

            EngineeringCounterSnapshot baseline = _engineeringCounterBaseline
                ?? throw new InvalidOperationException("Engineering counter baseline missing at disable.");
            Dictionary<string, long> counterDeltas = ComputeEngineeringCounterDeltas(
                baseline.Counters,
                counterCompleted.Counters);
            _engineeringCaptureSegments.Add(new EngineeringCaptureSegment(
                _engineeringActiveCaptureGeneration,
                _engineeringActiveSegmentStartedAtUtc,
                _engineeringActiveSegmentStartedQpc,
                completedAtUtc,
                completedQpc,
                baseline.SampleStartedAtUtc,
                baseline.SampleStartedQpc,
                baseline.SampleCompletedAtUtc,
                baseline.SampleCompletedQpc,
                counterCompleted.SampleStartedAtUtc,
                counterCompleted.SampleStartedQpc,
                counterCompleted.SampleCompletedAtUtc,
                counterCompleted.SampleCompletedQpc,
                new Dictionary<string, long>(baseline.Counters, StringComparer.Ordinal),
                new Dictionary<string, long>(counterCompleted.Counters, StringComparer.Ordinal),
                counterDeltas));
            PruneEngineeringCaptureMetadataLocked(force: false);
            _engineeringCounterBaseline = null;
            return true;
        }
    }

    private EngineeringCounterSnapshot CaptureEngineeringCounterSnapshot()
    {
        DateTimeOffset sampleStartedAtUtc = DateTimeOffset.UtcNow;
        long sampleStartedQpc = Stopwatch.GetTimestamp();
        Dictionary<string, long> counters = ReadEngineeringCounters();
        long sampleCompletedQpc = Stopwatch.GetTimestamp();
        DateTimeOffset sampleCompletedAtUtc = DateTimeOffset.UtcNow;
        return new EngineeringCounterSnapshot(
            sampleStartedAtUtc,
            sampleStartedQpc,
            sampleCompletedAtUtc,
            sampleCompletedQpc,
            counters);
    }

    private Dictionary<string, long> ReadEngineeringCounters() => new(StringComparer.Ordinal)
    {
        [nameof(C05AReports)] = Interlocked.Read(ref C05AReports),
        [nameof(C05CReports)] = Interlocked.Read(ref C05CReports),
        [nameof(InvalidC05CReports)] = Interlocked.Read(ref InvalidC05CReports),
        [nameof(WirelessRollingDeltaTotal)] = Interlocked.Read(ref WirelessRollingDeltaTotal),
        [nameof(WirelessExecutedSlots)] = Interlocked.Read(ref WirelessExecutedSlots),
        [nameof(WirelessFailedRequestSlots)] = Interlocked.Read(ref WirelessFailedRequestSlots),
        [nameof(WirelessSkippedSlots)] = Interlocked.Read(ref WirelessSkippedSlots),
        [nameof(WirelessSkipped5ASlots)] = Interlocked.Read(ref WirelessSkipped5ASlots),
        [nameof(WirelessSkipped5CSlots)] = Interlocked.Read(ref WirelessSkipped5CSlots),
        [nameof(WirelessConfigurationChanges)] = Interlocked.Read(ref WirelessConfigurationChanges),
        [nameof(Ep81Reports)] = Interlocked.Read(ref Ep81Reports),
        [nameof(ValidEp81Reports)] = Interlocked.Read(ref ValidEp81Reports),
        [nameof(InvalidEp81Reports)] = Interlocked.Read(ref InvalidEp81Reports),
        [nameof(Ep81ReadTimeouts)] = Interlocked.Read(ref Ep81ReadTimeouts),
        [nameof(Ep81ReadErrors)] = Interlocked.Read(ref Ep81ReadErrors),
        [nameof(Ep83Reports)] = Interlocked.Read(ref Ep83Reports),
        [nameof(ValidEp83Reports)] = Interlocked.Read(ref ValidEp83Reports),
        [nameof(InvalidEp83Reports)] = Interlocked.Read(ref InvalidEp83Reports),
        [nameof(Ep83ReadTimeouts)] = Interlocked.Read(ref Ep83ReadTimeouts),
        [nameof(Ep83ReadErrors)] = Interlocked.Read(ref Ep83ReadErrors),
        [nameof(MotionUpdates)] = Interlocked.Read(ref MotionUpdates),
        [nameof(MotionSourceSamplesOverwrittenBeforeFusion)] = Interlocked.Read(ref MotionSourceSamplesOverwrittenBeforeFusion),
        [nameof(MotionConsumerQueueWakeups)] = Interlocked.Read(ref MotionConsumerQueueWakeups),
        [nameof(MotionConsumerQueueBatches)] = Interlocked.Read(ref MotionConsumerQueueBatches),
        [nameof(OutputSubmissions)] = Interlocked.Read(ref OutputSubmissions),
        [nameof(WatchdogNeutralizations)] = Interlocked.Read(ref WatchdogNeutralizations),
        [nameof(MotionFallbacks)] = Interlocked.Read(ref MotionFallbacks),
        [nameof(RumbleFeedbackEvents)] = Interlocked.Read(ref RumbleFeedbackEvents),
        [nameof(RumbleWrites)] = Interlocked.Read(ref RumbleWrites),
        [nameof(RumbleStopWrites)] = Interlocked.Read(ref RumbleStopWrites),
        [nameof(RumbleWriteErrors)] = Interlocked.Read(ref RumbleWriteErrors),
        [nameof(ConnectionAttempts)] = Interlocked.Read(ref ConnectionAttempts),
        [nameof(SuccessfulConnections)] = Interlocked.Read(ref SuccessfulConnections),
        [nameof(DeviceDisconnects)] = Interlocked.Read(ref DeviceDisconnects),
        [nameof(Reconnections)] = Interlocked.Read(ref Reconnections)
    };

    private static Dictionary<string, long> ComputeEngineeringCounterDeltas(
        IReadOnlyDictionary<string, long> baselineCounters,
        IReadOnlyDictionary<string, long> currentCounters)
    {
        var deltas = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach ((string key, long value) in currentCounters)
        {
            long baseline = baselineCounters.TryGetValue(key, out long start) ? start : 0;
            deltas[key] = Math.Max(0, value - baseline);
        }
        return deltas;
    }

    private static void AddEngineeringCounterDeltas(
        Dictionary<string, long> totals,
        IReadOnlyDictionary<string, long> deltas)
    {
        foreach ((string key, long delta) in deltas)
        {
            totals[key] = (totals.TryGetValue(key, out long total) ? total : 0) + delta;
        }
    }

    private static DateTimeOffset QpcToUtcWithinSegment(
        EngineeringCaptureSegment segment,
        long qpc)
    {
        long boundedQpc = Math.Clamp(qpc, segment.StartedQpc, segment.CompletedQpc);
        return segment.StartedAtUtc + TimeSpan.FromSeconds(
            (boundedQpc - segment.StartedQpc) / (double)Stopwatch.Frequency);
    }

    private static bool ContainsQpcInRange(long[] sortedQpcs, long startedQpc, long completedQpc)
    {
        if (sortedQpcs.Length == 0)
        {
            return false;
        }

        int index = Array.BinarySearch(sortedQpcs, startedQpc);
        if (index < 0)
        {
            index = ~index;
        }
        return index < sortedQpcs.Length && sortedQpcs[index] <= completedQpc;
    }

    private long[] SnapshotEngineeringCaptureQpcsLocked()
    {
        long[] qpcs = _outputChanges.Select(x => x.QpcTicks)
            .Concat(_motionSourceRecords.Select(x => x.SourceQpcTicks))
            .Concat(_motionRecords.Select(x => x.SourceQpcTicks))
            .Concat(_errors.Select(x => x.QpcTicks))
            .Concat(_rumbleRecords.Select(x => x.QpcTicks))
            .Concat(_wirelessSlotRecords.Select(x => x.RequestCompleteQpc))
            .ToArray();
        Array.Sort(qpcs);
        return qpcs;
    }

    private long[] SnapshotEngineeringInterpretationQpcsLocked()
    {
        long[] qpcs = _motionSourceRecords.Select(x => x.SourceQpcTicks)
            .Concat(_motionRecords.Select(x => x.SourceQpcTicks))
            .Concat(_motionRecords.Select(x => x.ConsumerQpcTicks))
            .ToArray();
        Array.Sort(qpcs);
        return qpcs;
    }

    private void PruneEngineeringCaptureMetadataLocked(bool force)
    {
        if (!force && _engineeringCaptureSegments.Count < _nextEngineeringCaptureMetadataPruneCount)
        {
            return;
        }

        long[] retainedQpcs = SnapshotEngineeringCaptureQpcsLocked();
        int newestIndex = _engineeringCaptureSegments.Count - 1;
        for (int i = _engineeringCaptureSegments.Count - 1; i >= 0; i--)
        {
            EngineeringCaptureSegment segment = _engineeringCaptureSegments[i];
            bool keep = ContainsQpcInRange(retainedQpcs, segment.StartedQpc, segment.CompletedQpc);
            if (!keep && retainedQpcs.Length == 0 && i == newestIndex)
            {
                // Preserve one completed empty segment so an explicitly enabled Engineering
                // session can still produce honest metadata even when it captured no rows.
                keep = true;
            }

            if (keep)
            {
                continue;
            }

            _engineeringCaptureSegments.RemoveAt(i);
            _engineeringCaptureSegmentMetadataPruned++;
        }

        _nextEngineeringCaptureMetadataPruneCount = Math.Max(
            EngineeringMetadataPruneMinimumSegments,
            Math.Max(1, _engineeringCaptureSegments.Count) * 2);
    }

    private void PruneEngineeringInterpretationMetadataLocked(bool force)
    {
        if (!force && _engineeringInterpretationSegments.Count < _nextEngineeringInterpretationMetadataPruneCount)
        {
            return;
        }

        long[] retainedQpcs = SnapshotEngineeringInterpretationQpcsLocked();
        for (int i = _engineeringInterpretationSegments.Count - 1; i >= 0; i--)
        {
            EngineeringInterpretationSegment segment = _engineeringInterpretationSegments[i];
            if (ContainsQpcInRange(retainedQpcs, segment.StartedQpc, segment.CompletedQpc))
            {
                continue;
            }

            _engineeringInterpretationSegments.RemoveAt(i);
            _engineeringInterpretationSegmentMetadataPruned++;
        }

        _nextEngineeringInterpretationMetadataPruneCount = Math.Max(
            EngineeringMetadataPruneMinimumSegments,
            Math.Max(1, _engineeringInterpretationSegments.Count) * 2);
    }

    private (
        EngineeringCaptureSegment[] Segments,
        EngineeringInterpretationSegment[] InterpretationSegments) SnapshotEngineeringCaptureWindow()
    {
        lock (_engineeringCaptureGate)
        {
            // Force one final prune before export so metadata cannot grow independently of the
            // bounded high-detail row queues. Retained rows themselves remain authoritative.
            PruneEngineeringCaptureMetadataLocked(force: true);
            PruneEngineeringInterpretationMetadataLocked(force: true);
            return (_engineeringCaptureSegments.ToArray(), _engineeringInterpretationSegments.ToArray());
        }
    }

    private long GetGuaranteedEngineeringWindowStartQpc(
        IReadOnlyList<EngineeringCaptureSegment> segments)
    {
        long windowEndQpc = segments[^1].CompletedQpc;
        long windowStartQpc = segments[0].StartedQpc;
        AdvanceWindowStartIfRolled(
            _outputChanges,
            Interlocked.Read(ref _outputRecordDrops),
            static x => x.QpcTicks,
            windowEndQpc,
            ref windowStartQpc);
        AdvanceWindowStartIfRolled(
            _motionSourceRecords,
            Interlocked.Read(ref _motionSourceRecordDrops),
            static x => x.SourceQpcTicks,
            windowEndQpc,
            ref windowStartQpc);
        AdvanceWindowStartIfRolled(
            _motionRecords,
            Interlocked.Read(ref _motionRecordDrops),
            static x => x.SourceQpcTicks,
            windowEndQpc,
            ref windowStartQpc);
        AdvanceWindowStartIfRolled(
            _rumbleRecords,
            Interlocked.Read(ref _rumbleRecordDrops),
            static x => x.QpcTicks,
            windowEndQpc,
            ref windowStartQpc);
        AdvanceWindowStartIfRolled(
            _errors,
            Interlocked.Read(ref _errorRecordDrops),
            static x => x.QpcTicks,
            windowEndQpc,
            ref windowStartQpc);
        AdvanceWindowStartIfRolled(
            _wirelessSlotRecords,
            Interlocked.Read(ref _wirelessSlotRecordDrops),
            static x => x.RequestCompleteQpc,
            windowEndQpc,
            ref windowStartQpc);
        return Math.Min(windowEndQpc, Math.Max(segments[0].StartedQpc, windowStartQpc));
    }

    private EngineeringExportWindow BuildEngineeringExportWindow(
        EngineeringCaptureSegment[] sourceSegments,
        EngineeringInterpretationSegment[] sourceInterpretationSegments)
    {
        if (sourceSegments.Length == 0)
        {
            throw new InvalidOperationException("Engineering Diagnostics 尚未形成可导出的采集区间。");
        }

        long guaranteedFloorQpc = GetGuaranteedEngineeringWindowStartQpc(sourceSegments);
        long windowEndQpc = sourceSegments[^1].CompletedQpc;
        long windowStartQpc = guaranteedFloorQpc;

        EngineeringCaptureSegment[] segments = sourceSegments
            .Where(x => x.CompletedQpc >= windowStartQpc && x.StartedQpc <= windowEndQpc)
            .ToArray();
        if (segments.Length == 0)
        {
            segments = new[] { sourceSegments[^1] };
            windowStartQpc = windowEndQpc;
        }

        var interpretationSegments = new List<EngineeringInterpretationSegment>();
        foreach (EngineeringInterpretationSegment segment in sourceInterpretationSegments)
        {
            if (segment.CompletedQpc < windowStartQpc || segment.StartedQpc > windowEndQpc)
            {
                continue;
            }

            long startedQpc = Math.Max(segment.StartedQpc, windowStartQpc);
            long completedQpc = Math.Min(segment.CompletedQpc, windowEndQpc);
            DateTimeOffset startedAtUtc = segment.StartedAtUtc + TimeSpan.FromSeconds(
                (startedQpc - segment.StartedQpc) / (double)Stopwatch.Frequency);
            DateTimeOffset completedAtUtc = segment.CompletedAtUtc - TimeSpan.FromSeconds(
                (segment.CompletedQpc - completedQpc) / (double)Stopwatch.Frequency);
            interpretationSegments.Add(new EngineeringInterpretationSegment(
                startedAtUtc,
                startedQpc,
                completedAtUtc,
                completedQpc,
                segment.Context));
        }

        var counters = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (EngineeringCaptureSegment segment in segments)
        {
            AddEngineeringCounterDeltas(counters, segment.CounterDeltas);
        }

        return new EngineeringExportWindow(
            segments,
            interpretationSegments.ToArray(),
            counters,
            guaranteedFloorQpc,
            windowStartQpc,
            windowEndQpc,
            windowStartQpc > sourceSegments[0].StartedQpc,
            StartAlignedByCounterCheckpoint: false);
    }

    private static T[] FilterEngineeringWindow<T>(
        IEnumerable<T> source,
        Func<T, long> qpcSelector,
        EngineeringExportWindow window)
    {
        return source.Where(x =>
        {
            long qpc = qpcSelector(x);
            return qpc >= window.WindowStartQpc &&
                   qpc <= window.WindowEndQpc &&
                   IsInsideEngineeringCapture(qpc, window.Segments);
        }).ToArray();
    }

    private static DiagnosticInterpretationContext EngineeringInterpretationForQpc(
        long qpc,
        IReadOnlyList<EngineeringInterpretationSegment> segments)
    {
        for (int i = segments.Count - 1; i >= 0; i--)
        {
            EngineeringInterpretationSegment segment = segments[i];
            if (qpc >= segment.StartedQpc && qpc <= segment.CompletedQpc)
            {
                return segment.Context;
            }
        }

        throw new InvalidOperationException($"Engineering interpretation context missing for QPC {qpc}.");
    }

    private static bool IsInsideEngineeringCapture(long qpc, IReadOnlyList<EngineeringCaptureSegment> segments)
    {
        foreach (EngineeringCaptureSegment segment in segments)
        {
            if (qpc >= segment.StartedQpc && qpc <= segment.CompletedQpc)
            {
                return true;
            }
        }
        return false;
    }

    private void RecordEngineering<T>(
        ConcurrentQueue<T> queue,
        T record,
        int capacity,
        ref long count,
        ref long dropped)
    {
        if (!EngineeringFullCaptureEnabled)
        {
            return;
        }

        lock (_engineeringCaptureGate)
        {
            if (!EngineeringFullCaptureEnabled)
            {
                return;
            }

            EnqueueEngineeringCapture(queue, record, capacity, ref count, ref dropped);
        }
    }

    internal void RecordOutput(OutputChangeRecord record)
    {
        EnqueueDiagnostic(_diagnosticOutputs, record, DiagnosticOutputCapacity, ref _diagnosticOutputCount, ref _diagnosticOutputDrops);
        UpdateDiagnosticLatest(record.ElapsedMilliseconds);
        RecordEngineering(_outputChanges, record, MaxOutputChanges, ref _outputBufferedCount, ref _outputRecordDrops);
    }

    internal void RecordMotionSource(MotionSourceRecord record)
    {
        Volatile.Write(ref LastMotionSourceRecord, record);
        EnqueueDiagnostic(
            _diagnosticMotionSource,
            record,
            DiagnosticMotionSourceCapacity,
            ref _diagnosticMotionSourceCount,
            ref _diagnosticMotionSourceDrops);
        UpdateDiagnosticLatest(record.ElapsedMilliseconds);
        RecordEngineering(_motionSourceRecords, record, MaxMotionSourceRecords, ref _motionSourceBufferedCount, ref _motionSourceRecordDrops);
    }

    internal void RecordMotion(MotionRecord record)
    {
        EnqueueDiagnostic(_diagnosticMotion, record, DiagnosticMotionCapacity, ref _diagnosticMotionCount, ref _diagnosticMotionDrops);
        UpdateDiagnosticLatest(record.ElapsedMilliseconds);
        RecordEngineering(_motionRecords, record, MaxMotionRecords, ref _motionBufferedCount, ref _motionRecordDrops);
    }

    internal void RecordError(int code, string message)
    {
        long qpcTicks = Stopwatch.GetTimestamp();
        var record = new RuntimeErrorRecord(DateTimeOffset.Now, qpcTicks, code, message);
        EnqueueDiagnostic(
            _diagnosticErrors,
            record,
            DiagnosticErrorCapacity,
            ref _diagnosticErrorCount,
            ref _diagnosticErrorDrops);
        UpdateDiagnosticLatest((record.QpcTicks - StartedQpc) * 1000.0 / Stopwatch.Frequency);
        RecordEngineering(_errors, record, MaxErrorRecords, ref _errorBufferedCount, ref _errorRecordDrops);
    }

    internal void RecordRumble(RumbleTransferRecord record)
    {
        EnqueueDiagnostic(_diagnosticRumble, record, DiagnosticRumbleCapacity, ref _diagnosticRumbleCount, ref _diagnosticRumbleDrops);
        UpdateDiagnosticLatest(record.ElapsedMilliseconds);
        RecordEngineering(_rumbleRecords, record, MaxRumbleRecords, ref _rumbleBufferedCount, ref _rumbleRecordDrops);
    }

    internal void RecordWirelessSlot(WirelessSlotRecord record)
    {
        EnqueueDiagnostic(
            _diagnosticWirelessSlots,
            record,
            DiagnosticWirelessSlotCapacity,
            ref _diagnosticWirelessSlotCount,
            ref _diagnosticWirelessSlotDrops);
        double elapsedMs = (record.RequestCompleteQpc - StartedQpc) * 1000.0 / Stopwatch.Frequency;
        UpdateDiagnosticLatest(elapsedMs);
        RecordEngineering(_wirelessSlotRecords, record, MaxWirelessSlotRecords, ref _wirelessSlotBufferedCount, ref _wirelessSlotRecordDrops);
    }

    private static void EnqueueEngineeringCapture<T>(
        ConcurrentQueue<T> queue,
        T record,
        int capacity,
        ref long count,
        ref long dropped)
    {
        queue.Enqueue(record);
        long current = Interlocked.Increment(ref count);
        while (current > capacity && queue.TryDequeue(out _))
        {
            Interlocked.Decrement(ref count);
            Interlocked.Increment(ref dropped);
            current--;
        }
    }

    internal int BufferedFrameCount => checked((int)Math.Min(
        int.MaxValue,
        Interlocked.Read(ref _diagnosticOutputCount) +
        Interlocked.Read(ref _diagnosticMotionSourceCount) +
        Interlocked.Read(ref _diagnosticMotionCount) +
        Interlocked.Read(ref _diagnosticRumbleCount) +
        Interlocked.Read(ref _diagnosticErrorCount) +
        Interlocked.Read(ref _diagnosticWirelessSlotCount)));

    internal double BufferedSeconds
    {
        get
        {
            if (BufferedFrameCount == 0)
            {
                return 0.0;
            }

            long cutoffQpc = Stopwatch.GetTimestamp();
            long windowStartQpc = GetGuaranteedDiagnosticWindowStartQpc(cutoffQpc);
            return Math.Max(0.0, (cutoffQpc - windowStartQpc) / (double)Stopwatch.Frequency);
        }
    }

    private long GetGuaranteedDiagnosticWindowStartQpc(long cutoffQpc)
    {
        long windowStartQpc = StartedQpc;
        AdvanceWindowStartIfRolled(
            _diagnosticOutputs,
            Interlocked.Read(ref _diagnosticOutputDrops),
            static x => x.QpcTicks,
            cutoffQpc,
            ref windowStartQpc);
        AdvanceWindowStartIfRolled(
            _diagnosticMotionSource,
            Interlocked.Read(ref _diagnosticMotionSourceDrops),
            static x => x.SourceQpcTicks,
            cutoffQpc,
            ref windowStartQpc);
        AdvanceWindowStartIfRolled(
            _diagnosticMotion,
            Interlocked.Read(ref _diagnosticMotionDrops),
            static x => x.SourceQpcTicks,
            cutoffQpc,
            ref windowStartQpc);
        AdvanceWindowStartIfRolled(
            _diagnosticRumble,
            Interlocked.Read(ref _diagnosticRumbleDrops),
            static x => x.QpcTicks,
            cutoffQpc,
            ref windowStartQpc);
        AdvanceWindowStartIfRolled(
            _diagnosticErrors,
            Interlocked.Read(ref _diagnosticErrorDrops),
            static x => x.QpcTicks,
            cutoffQpc,
            ref windowStartQpc);
        AdvanceWindowStartIfRolled(
            _diagnosticWirelessSlots,
            Interlocked.Read(ref _diagnosticWirelessSlotDrops),
            static x => x.RequestCompleteQpc,
            cutoffQpc,
            ref windowStartQpc);
        return Math.Min(cutoffQpc, Math.Max(StartedQpc, windowStartQpc));
    }

    private static void AdvanceWindowStartIfRolled<T>(
        ConcurrentQueue<T> queue,
        long dropped,
        Func<T, long> qpcSelector,
        long cutoffQpc,
        ref long windowStartQpc)
    {
        if (dropped <= 0)
        {
            return;
        }

        if (!queue.TryPeek(out T? oldest) || oldest is null)
        {
            windowStartQpc = cutoffQpc;
            return;
        }

        windowStartQpc = Math.Max(windowStartQpc, Math.Min(cutoffQpc, qpcSelector(oldest)));
    }

    private static void EnqueueDiagnostic<T>(
        ConcurrentQueue<T> queue,
        T record,
        int capacity,
        ref long count,
        ref long dropped)
    {
        queue.Enqueue(record);
        long current = Interlocked.Increment(ref count);
        while (current > capacity && queue.TryDequeue(out _))
        {
            current = Interlocked.Decrement(ref count);
            Interlocked.Increment(ref dropped);
        }
    }

    private void UpdateDiagnosticLatest(double elapsedMilliseconds)
    {
        long candidate = checked((long)Math.Max(0.0, elapsedMilliseconds * 1000.0));
        long observed;
        do
        {
            observed = Interlocked.Read(ref _diagnosticLatestElapsedMicroseconds);
            if (candidate <= observed) return;
        } while (Interlocked.CompareExchange(ref _diagnosticLatestElapsedMicroseconds, candidate, observed) != observed);
    }

    internal sealed record DiagnosticCaptureSnapshot(
        string CaptureName,
        string MetadataJson,
        OutputChangeRecord[] Outputs,
        MotionSourceRecord[] MotionSource,
        MotionRecord[] Motion,
        RumbleTransferRecord[] Rumble,
        RuntimeErrorRecord[] Errors,
        WirelessSlotRecord[] WirelessSlots,
        DiagnosticInterpretationSegment[] InterpretationSegments,
        double BufferedSeconds);

    internal DiagnosticCaptureSnapshot FreezeDiagnosticCapture(string reason)
    {
        string safeReason = string.IsNullOrWhiteSpace(reason) ? "Manual" : reason.Trim();

        // Manual rows are strictly filtered to CaptureCutoffQpc. Scalar state/counters cannot be
        // sampled atomically without blocking runtime producers, so record an explicit best-effort
        // sample envelope that contains the cutoff instead of implying scalar values are exact at it.
        DateTimeOffset scalarMetadataSampleStartedAtUtc = DateTimeOffset.UtcNow;
        long scalarMetadataSampleStartedQpc = Stopwatch.GetTimestamp();
        string wirelessTimerType = WirelessTimerType;
        int wirelessTimerCreationError = Volatile.Read(ref WirelessTimerCreationError);
        long wirelessExecutedSlots = Interlocked.Read(ref WirelessExecutedSlots);
        long wirelessFailedRequestSlots = Interlocked.Read(ref WirelessFailedRequestSlots);
        long wirelessSkippedSlots = Interlocked.Read(ref WirelessSkippedSlots);
        long motionSourceSamplesOverwrittenBeforeFusion = Interlocked.Read(ref MotionSourceSamplesOverwrittenBeforeFusion);
        long lastMotionSourceSequenceGap = Volatile.Read(ref LastMotionSourceSequenceGap);
        long lastMotionGenerationBaselineSequence = Volatile.Read(ref LastMotionGenerationBaselineSequence);
        long lastMotionConsumerSourceAgeMicroseconds = Volatile.Read(ref LastMotionConsumerSourceAgeMicroseconds);
        long lastMotionConsumerIntervalMicroseconds = Volatile.Read(ref LastMotionConsumerIntervalMicroseconds);
        long motionConsumerQueueDepth = Interlocked.Read(ref MotionConsumerQueueDepth);
        long motionConsumerQueueHighWatermark = Interlocked.Read(ref MotionConsumerQueueHighWatermark);
        long motionConsumerQueueWakeups = Interlocked.Read(ref MotionConsumerQueueWakeups);
        long motionConsumerQueueBatches = Interlocked.Read(ref MotionConsumerQueueBatches);
        long motionConsumerQueueMaxBatchSize = Interlocked.Read(ref MotionConsumerQueueMaxBatchSize);
        long droppedPriorityLogFileEntries = _droppedPriorityLogFileEntriesProvider();
        D10GamepadState lastPhysicalState = LastPhysicalState;
        D10GamepadState lastOutputState = LastOutputState;
        SteeringSample lastMotionSample = LastMotionSample;
        (
            DiagnosticInterpretationContext diagnosticContext,
            long captureCutoffQpc,
            DiagnosticInterpretationSegment[] diagnosticInterpretationSnapshot) =
            SnapshotDiagnosticInterpretationContextAtCutoff();
        long scalarMetadataSampleCompletedQpc = Stopwatch.GetTimestamp();
        DateTimeOffset scalarMetadataSampleCompletedAtUtc = DateTimeOffset.UtcNow;

        // Profile/device interpretation and the cutoff are frozen atomically with respect to
        // diagnostic-context updates. Background export never re-reads live profile/device state.
        DateTimeOffset capturedAt = DateTimeOffset.Now;
        DateTimeOffset capturedAtUtc = DateTimeOffset.UtcNow;
        Guid captureId = Guid.NewGuid();
        string captureName =
            $"P0U5Gd_DIAG_{FormatArtifactUtc(capturedAtUtc)}_PID{_artifactProcessId}_SID{_artifactSessionId:N}_CID{captureId:N}";

        OutputChangeRecord[] outputSnapshot = _diagnosticOutputs.ToArray();
        MotionSourceRecord[] motionSourceSnapshot = _diagnosticMotionSource.ToArray();
        MotionRecord[] motionSnapshot = _diagnosticMotion.ToArray();
        RumbleTransferRecord[] rumbleSnapshot = _diagnosticRumble.ToArray();
        RuntimeErrorRecord[] errorSnapshot = _diagnosticErrors.ToArray();
        WirelessSlotRecord[] wirelessSnapshot = _diagnosticWirelessSlots.ToArray();

        long windowStartQpc = StartedQpc;
        AdvanceFrozenWindowStartIfRolled(
            outputSnapshot,
            Interlocked.Read(ref _diagnosticOutputDrops),
            static x => x.QpcTicks,
            captureCutoffQpc,
            ref windowStartQpc);
        AdvanceFrozenWindowStartIfRolled(
            motionSourceSnapshot,
            Interlocked.Read(ref _diagnosticMotionSourceDrops),
            static x => x.SourceQpcTicks,
            captureCutoffQpc,
            ref windowStartQpc);
        AdvanceFrozenWindowStartIfRolled(
            motionSnapshot,
            Interlocked.Read(ref _diagnosticMotionDrops),
            static x => x.SourceQpcTicks,
            captureCutoffQpc,
            ref windowStartQpc);
        AdvanceFrozenWindowStartIfRolled(
            rumbleSnapshot,
            Interlocked.Read(ref _diagnosticRumbleDrops),
            static x => x.QpcTicks,
            captureCutoffQpc,
            ref windowStartQpc);
        AdvanceFrozenWindowStartIfRolled(
            errorSnapshot,
            Interlocked.Read(ref _diagnosticErrorDrops),
            static x => x.QpcTicks,
            captureCutoffQpc,
            ref windowStartQpc);
        AdvanceFrozenWindowStartIfRolled(
            wirelessSnapshot,
            Interlocked.Read(ref _diagnosticWirelessSlotDrops),
            static x => x.RequestCompleteQpc,
            captureCutoffQpc,
            ref windowStartQpc);
        windowStartQpc = Math.Min(captureCutoffQpc, Math.Max(StartedQpc, windowStartQpc));

        OutputChangeRecord[] outputs = FilterDiagnosticWindow(outputSnapshot, static x => x.QpcTicks, windowStartQpc, captureCutoffQpc);
        MotionSourceRecord[] motionSource = FilterDiagnosticWindow(motionSourceSnapshot, static x => x.SourceQpcTicks, windowStartQpc, captureCutoffQpc);
        MotionRecord[] motion = FilterDiagnosticWindow(motionSnapshot, static x => x.SourceQpcTicks, windowStartQpc, captureCutoffQpc)
            .Where(x => x.ConsumerQpcTicks <= captureCutoffQpc)
            .ToArray();
        RumbleTransferRecord[] rumble = FilterDiagnosticWindow(rumbleSnapshot, static x => x.QpcTicks, windowStartQpc, captureCutoffQpc);
        RuntimeErrorRecord[] errors = FilterDiagnosticWindow(errorSnapshot, static x => x.QpcTicks, windowStartQpc, captureCutoffQpc);
        WirelessSlotRecord[] wirelessSlots = FilterDiagnosticWindow(wirelessSnapshot, static x => x.RequestCompleteQpc, windowStartQpc, captureCutoffQpc);
        DiagnosticInterpretationSegment[] diagnosticInterpretationSegments = FilterDiagnosticInterpretationWindow(
            diagnosticInterpretationSnapshot,
            windowStartQpc,
            captureCutoffQpc);

        bool hasAnyRecords = outputs.Length + motionSource.Length + motion.Length + rumble.Length + errors.Length + wirelessSlots.Length > 0;
        double bufferedSeconds = hasAnyRecords
            ? Math.Max(0.0, (captureCutoffQpc - windowStartQpc) / (double)Stopwatch.Frequency)
            : 0.0;
        DateTimeOffset windowStartedAt = StartedAt + TimeSpan.FromSeconds(
            Math.Max(0.0, (windowStartQpc - StartedQpc) / (double)Stopwatch.Frequency));

        var metadata = new
        {
            Version = "P0.8-RumbleTuning1",
            ArtifactSessionId = _artifactSessionId,
            ArtifactSessionStartedAtUtc = _artifactSessionStartedAtUtc,
            ArtifactProcessId = _artifactProcessId,
            CaptureId = captureId,
            TriggerReason = safeReason,
            CapturedAt = capturedAt,
            CapturedAtUtc = capturedAtUtc,
            CaptureCutoffQpc = captureCutoffQpc,
            ScalarMetadataSampleStartedAtUtc = scalarMetadataSampleStartedAtUtc,
            ScalarMetadataSampleStartedQpc = scalarMetadataSampleStartedQpc,
            ScalarMetadataSampleCompletedAtUtc = scalarMetadataSampleCompletedAtUtc,
            ScalarMetadataSampleCompletedQpc = scalarMetadataSampleCompletedQpc,
            ScalarMetadataSampleIncludesCutoff =
                scalarMetadataSampleStartedQpc <= captureCutoffQpc &&
                captureCutoffQpc <= scalarMetadataSampleCompletedQpc,
            ScalarMetadataConsistency =
                "Scalar state/counters are a best-effort non-atomic sample envelope containing CaptureCutoffQpc; row arrays are strictly filtered to the cutoff.",
            WindowStartQpc = windowStartQpc,
            WindowStartedAt = windowStartedAt,
            SessionStartedAt = StartedAt,
            DevicePath = diagnosticContext.DevicePath,
            DeviceInstanceId = diagnosticContext.DeviceInstanceId,
            DeviceKind = diagnosticContext.DeviceKind,
            MotionSourceName = diagnosticContext.MotionSourceName,
            ProfileName = diagnosticContext.ProfileName,
            DiagnosticDeviceKind = string.Equals(diagnosticContext.DeviceKind, "Unknown", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(diagnosticContext.MotionSourceName, "Disconnected", StringComparison.OrdinalIgnoreCase)
                    ? "Unknown"
                    : diagnosticContext.DeviceKindValue.ToString(),
            WirelessAccelCalibrationFingerprint = diagnosticContext.WirelessAccelCalibration?.Fingerprint,
            WirelessAccelCalibrationAuthorityId = diagnosticContext.WirelessAccelCalibration?.CalibrationAuthorityId,
            WirelessAccelCalibrationModel = diagnosticContext.WirelessAccelCalibration is null ? null : WirelessAccelCalibration.Model,
            WirelessAccelCalibrationOffsetX = diagnosticContext.WirelessAccelCalibration?.OffsetX,
            WirelessAccelCalibrationOffsetY = diagnosticContext.WirelessAccelCalibration?.OffsetY,
            WirelessAccelCalibrationOffsetZ = diagnosticContext.WirelessAccelCalibration?.OffsetZ,
            WirelessAccelCalibrationCountsPerG = diagnosticContext.WirelessAccelCalibration?.CountsPerG,
            WiredAccelCalibrationFingerprint = diagnosticContext.WiredAccelCalibration?.Fingerprint,
            WiredAccelCalibrationAuthorityId = diagnosticContext.WiredAccelCalibration?.CalibrationAuthorityId,
            WiredAccelCalibrationModel = diagnosticContext.WiredAccelCalibration is null ? null : WiredAccelCalibration.Model,
            WiredAccelCalibrationOffsetX = diagnosticContext.WiredAccelCalibration?.OffsetX,
            WiredAccelCalibrationOffsetY = diagnosticContext.WiredAccelCalibration?.OffsetY,
            WiredAccelCalibrationOffsetZ = diagnosticContext.WiredAccelCalibration?.OffsetZ,
            WiredAccelCalibrationScaleX = diagnosticContext.WiredAccelCalibration?.ScaleX,
            WiredAccelCalibrationScaleY = diagnosticContext.WiredAccelCalibration?.ScaleY,
            WiredAccelCalibrationScaleZ = diagnosticContext.WiredAccelCalibration?.ScaleZ,
            ThreeDimensionalFusionMode = ThreeDimensionalCalibration is not null ? "S4.1-3D-FUSION-TEST1" : null,
            ThreeDimensionalCalibration,
            DiagnosticInterpretationSegments = diagnosticInterpretationSegments.Select(x => new
            {
                x.StartedAtUtc,
                x.StartedQpc,
                x.CompletedAtUtc,
                x.CompletedQpc,
                x.Context.DevicePath,
                x.Context.DeviceInstanceId,
                x.Context.DeviceKind,
                x.Context.MotionSourceName,
                x.Context.ProfileName,
                ControlCenterXG = x.Context.ControlCenter?.X,
                ControlCenterYG = x.Context.ControlCenter?.Y,
                ControlCenterZG = x.Context.ControlCenter?.Z,
                x.Context.Profile.MotionMode,
                x.Context.Profile.AngleBindings,
                x.Context.Profile.TiltActivationMode,
                x.Context.Profile.TiltActivationInput,
                x.Context.Profile.TiltTriggerThresholdPercent,
                x.Context.Profile.TiltSecondaryActivationInput,
                x.Context.Profile.TiltSecondaryTriggerThresholdPercent,
                x.Context.Profile.MouseMotionMode,
                x.Context.Profile.GyroStickSpace,
                x.Context.Profile.GyroStickFullScaleX,
                x.Context.Profile.GyroStickFullScaleY,
                x.Context.Profile.GyroStickInvertX,
                x.Context.Profile.GyroStickInvertY,
                x.Context.Profile.GyroStickActivationMode,
                x.Context.Profile.GyroStickActivationInput,
                x.Context.Profile.GyroStickTriggerThresholdPercent,
                x.Context.Profile.GyroStickSecondaryActivationInput,
                x.Context.Profile.GyroStickSecondaryTriggerThresholdPercent,
                x.Context.Profile.GyroStickHorizontalEnabled,
                x.Context.Profile.GyroStickVerticalEnabled,
                x.Context.Profile.GyroStickLowSpeedCutoff,
                x.Context.Profile.GyroStickAccelerationEnabled,
                x.Context.Profile.GyroStickAccelerationStartDps,
                x.Context.Profile.GyroStickAccelerationEndDps,
                x.Context.Profile.GyroStickAccelerationMultiplier,
                x.Context.Profile.GyroStickTemporaryMultiplierEnabled,
                x.Context.Profile.GyroStickTemporaryMultiplierInput,
                x.Context.Profile.GyroStickTemporaryMultiplier,
                x.Context.Profile.GyroStickTemporaryTriggerThresholdPercent,
                x.Context.Profile.GyroStickRightStick,
                x.Context.Profile.GyroStickKeepMappedStick,
                x.Context.Profile.GyroStickZeroDps,
                x.Context.Profile.GyroStickInnerPercent,
                x.Context.Profile.GyroStickOuterPercent,
                x.Context.Profile.GyroStickPower,
                x.Context.Profile.MouseActivationMode,
                x.Context.Profile.MouseActivationInput,
                x.Context.Profile.MouseTriggerThresholdPercent,
                x.Context.Profile.MouseSecondaryActivationInput,
                x.Context.Profile.MouseSecondaryTriggerThresholdPercent,
                x.Context.Profile.MouseHorizontalEnabled,
                x.Context.Profile.MouseVerticalEnabled,
                x.Context.Profile.MouseLowSpeedCutoff,
                x.Context.Profile.MouseAccelerationEnabled,
                x.Context.Profile.MouseAccelerationStartDps,
                x.Context.Profile.MouseAccelerationEndDps,
                x.Context.Profile.MouseAccelerationMultiplier,
                x.Context.Profile.MouseTemporaryMultiplierEnabled,
                x.Context.Profile.MouseTemporaryMultiplierInput,
                x.Context.Profile.MouseTemporaryMultiplier,
                x.Context.Profile.MouseTemporaryTriggerThresholdPercent,
                x.Context.Profile.MouseStickMask,
                x.Context.Profile.MouseMotionSpace,
                x.Context.Profile.MouseMotionSensitivityX,
                x.Context.Profile.MouseMotionSensitivityY,
                x.Context.Profile.MouseMotionInvertX,
                x.Context.Profile.MouseMotionInvertY,
                x.Context.Profile.TiltKeepMappedStick,
                x.Context.Profile.TiltRightStick,
                x.Context.Profile.TiltHorizontalEnabled,
                x.Context.Profile.TiltVerticalEnabled,
                x.Context.Profile.TiltHorizontalInverted,
                x.Context.Profile.TiltVerticalInverted,
                x.Context.Profile.FullScaleDegrees,
                x.Context.Profile.DeadzoneDegrees,
                x.Context.Profile.MidRangeBoostEnabled,
                x.Context.Profile.MidRangeBoostStartDegrees,
                x.Context.Profile.MidRangeBoostStrength,
                x.Context.Profile.VerticalFullScaleDegrees,
                x.Context.Profile.VerticalDeadzoneDegrees,
                x.Context.Profile.VerticalMidRangeBoostEnabled,
                x.Context.Profile.VerticalMidRangeBoostStartDegrees,
                x.Context.Profile.VerticalMidRangeBoostStrength,
                x.Context.Profile.OutputLimit,
                x.Context.Profile.OutputCurve,
                x.Context.Profile.FilterTauSeconds,
                x.Context.Profile.GyroCountsPerDps,
                x.Context.Profile.VelocityLeadEnabled,
                x.Context.Profile.VelocityLeadTimeSeconds,
                x.Context.Profile.VelocityLeadMaximumDegrees,
                DiagnosticDeviceKind = x.Context.DeviceKindValue.ToString(),
                WirelessAccelCalibrationFingerprint = x.Context.WirelessAccelCalibration?.Fingerprint,
                WirelessAccelCalibrationAuthorityId = x.Context.WirelessAccelCalibration?.CalibrationAuthorityId,
                WirelessAccelCalibrationModel = x.Context.WirelessAccelCalibration is null ? null : WirelessAccelCalibration.Model,
                WirelessAccelCalibrationOffsetX = x.Context.WirelessAccelCalibration?.OffsetX,
                WirelessAccelCalibrationOffsetY = x.Context.WirelessAccelCalibration?.OffsetY,
                WirelessAccelCalibrationOffsetZ = x.Context.WirelessAccelCalibration?.OffsetZ,
                WirelessAccelCalibrationCountsPerG = x.Context.WirelessAccelCalibration?.CountsPerG,
                WiredAccelCalibrationFingerprint = x.Context.WiredAccelCalibration?.Fingerprint,
                WiredAccelCalibrationAuthorityId = x.Context.WiredAccelCalibration?.CalibrationAuthorityId,
                WiredAccelCalibrationModel = x.Context.WiredAccelCalibration is null ? null : WiredAccelCalibration.Model,
                WiredAccelCalibrationOffsetX = x.Context.WiredAccelCalibration?.OffsetX,
                WiredAccelCalibrationOffsetY = x.Context.WiredAccelCalibration?.OffsetY,
                WiredAccelCalibrationOffsetZ = x.Context.WiredAccelCalibration?.OffsetZ,
                WiredAccelCalibrationScaleX = x.Context.WiredAccelCalibration?.ScaleX,
                WiredAccelCalibrationScaleY = x.Context.WiredAccelCalibration?.ScaleY,
                WiredAccelCalibrationScaleZ = x.Context.WiredAccelCalibration?.ScaleZ
            }).ToArray(),
            BufferedSeconds = bufferedSeconds,
            OutputRecords = outputs.Length,
            MotionSourceRecords = motionSource.Length,
            MotionRecords = motion.Length,
            RumbleRecords = rumble.Length,
            ErrorRecords = errors.Length,
            WirelessSlotRecords = wirelessSlots.Length,
            WirelessTimerType = wirelessTimerType,
            WirelessTimerCreationError = wirelessTimerCreationError,
            WirelessExecutedSlots = wirelessExecutedSlots,
            WirelessSuccessfulRequestSlots = Math.Max(0, wirelessExecutedSlots - wirelessFailedRequestSlots),
            WirelessFailedRequestSlots = wirelessFailedRequestSlots,
            WirelessSkippedSlots = wirelessSkippedSlots,
            MotionSourceSamplesOverwrittenBeforeFusion = motionSourceSamplesOverwrittenBeforeFusion,
            LastMotionSourceSequenceGap = lastMotionSourceSequenceGap,
            LastMotionGenerationBaselineSequence = lastMotionGenerationBaselineSequence,
            LastMotionConsumerSourceAgeMicroseconds = lastMotionConsumerSourceAgeMicroseconds,
            LastMotionConsumerIntervalMicroseconds = lastMotionConsumerIntervalMicroseconds,
            MotionConsumerQueueDepth = motionConsumerQueueDepth,
            MotionConsumerQueueHighWatermark = motionConsumerQueueHighWatermark,
            MotionConsumerQueueWakeups = motionConsumerQueueWakeups,
            MotionConsumerQueueBatches = motionConsumerQueueBatches,
            MotionConsumerQueueMaxBatchSize = motionConsumerQueueMaxBatchSize,
            DroppedPriorityLogFileEntries = droppedPriorityLogFileEntries,
            LastPhysicalState = lastPhysicalState,
            LastOutputState = lastOutputState,
            LastMotionSample = lastMotionSample
        };

        return new DiagnosticCaptureSnapshot(
            captureName,
            JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true }),
            outputs,
            motionSource,
            motion,
            rumble,
            errors,
            wirelessSlots,
            diagnosticInterpretationSegments,
            bufferedSeconds);
    }

    internal DiagnosticCaptureResult WriteDiagnosticCapture(string outputRoot, DiagnosticCaptureSnapshot capture)
    {
        string directory = Path.GetFullPath(Path.Combine(outputRoot, capture.CaptureName));
        string zip = Path.Combine(outputRoot, capture.CaptureName + ".zip");
        string partialZip = zip + ".partial";
        bool archiveCreated = false;
        try
        {
            Directory.CreateDirectory(directory);
            WriteOutputChanges(Path.Combine(directory, "P0U5Gd_DIAG_OUTPUT_CHANGES.csv"), capture.Outputs);
            WriteMotionSource(
                Path.Combine(directory, "P0U6A_DIAG_MOTION_SOURCE.csv"),
                capture.MotionSource,
                qpc =>
                {
                    DiagnosticInterpretationContext context = DiagnosticInterpretationForQpc(
                        qpc,
                        capture.InterpretationSegments);
                    return context;
                });
            WriteMotion(
                Path.Combine(directory, "P0U6A_DIAG_MOTION_CONSUMPTION.csv"),
                capture.Motion,
                qpc =>
                {
                    DiagnosticInterpretationContext context = DiagnosticInterpretationForQpc(
                        qpc,
                        capture.InterpretationSegments);
                    return context;
                });
            WriteRumble(Path.Combine(directory, "P0U5Gd_DIAG_RUMBLE_TRANSFERS.csv"), capture.Rumble);
            WriteErrors(Path.Combine(directory, "P0U5Gd_DIAG_ERRORS.csv"), capture.Errors);
            WriteWirelessSlots(Path.Combine(directory, "P0U6A_FINAL1N_WIRELESS_EP0_SLOTS.csv"), capture.WirelessSlots);
            File.WriteAllText(
                Path.Combine(directory, "P0U5Gd_DIAG_METADATA.json"),
                capture.MetadataJson,
                new UTF8Encoding(true));

            TryDeleteFile(partialZip);
            if (File.Exists(zip)) File.Delete(zip);
            ZipFile.CreateFromDirectory(directory, partialZip, CompressionLevel.Optimal, includeBaseDirectory: true);
            File.Move(partialZip, zip, overwrite: true);
            archiveCreated = true;
            TryDeleteExpandedDirectory(directory);
            return new DiagnosticCaptureResult(
                zip,
                capture.Outputs.Length,
                capture.MotionSource.Length,
                capture.Motion.Length,
                capture.Rumble.Length,
                capture.Errors.Length,
                capture.WirelessSlots.Length,
                capture.BufferedSeconds);
        }
        finally
        {
            if (!archiveCreated)
            {
                TryDeleteFile(partialZip);
            }
            ApplyArtifactRetention(outputRoot, "P0U5Gd_DIAG_", ".zip", MaxRetainedDiagnosticCaptures);
        }
    }

    private static DiagnosticInterpretationSegment[] FilterDiagnosticInterpretationWindow(
        IReadOnlyList<DiagnosticInterpretationSegment> source,
        long windowStartQpc,
        long cutoffQpc)
    {
        var result = new List<DiagnosticInterpretationSegment>();
        foreach (DiagnosticInterpretationSegment segment in source)
        {
            if (segment.CompletedQpc < windowStartQpc || segment.StartedQpc > cutoffQpc)
            {
                continue;
            }

            long startedQpc = Math.Max(segment.StartedQpc, windowStartQpc);
            long completedQpc = Math.Min(segment.CompletedQpc, cutoffQpc);
            DateTimeOffset startedAtUtc = segment.StartedAtUtc + TimeSpan.FromSeconds(
                (startedQpc - segment.StartedQpc) / (double)Stopwatch.Frequency);
            DateTimeOffset completedAtUtc = segment.CompletedAtUtc - TimeSpan.FromSeconds(
                (segment.CompletedQpc - completedQpc) / (double)Stopwatch.Frequency);
            result.Add(new DiagnosticInterpretationSegment(
                startedAtUtc,
                startedQpc,
                completedAtUtc,
                completedQpc,
                segment.Context));
        }
        return result.ToArray();
    }

    private static DiagnosticInterpretationContext DiagnosticInterpretationForQpc(
        long qpc,
        IReadOnlyList<DiagnosticInterpretationSegment> segments)
    {
        for (int i = segments.Count - 1; i >= 0; i--)
        {
            DiagnosticInterpretationSegment segment = segments[i];
            if (qpc >= segment.StartedQpc && qpc <= segment.CompletedQpc)
            {
                return segment.Context;
            }
        }

        throw new InvalidOperationException($"Diagnostic interpretation context missing for QPC {qpc}.");
    }

    private static void AdvanceFrozenWindowStartIfRolled<T>(
        IReadOnlyList<T> snapshot,
        long dropped,
        Func<T, long> qpcSelector,
        long cutoffQpc,
        ref long windowStartQpc)
    {
        if (dropped <= 0)
        {
            return;
        }

        for (int i = 0; i < snapshot.Count; i++)
        {
            long qpc = qpcSelector(snapshot[i]);
            if (qpc <= cutoffQpc)
            {
                windowStartQpc = Math.Max(windowStartQpc, qpc);
                return;
            }
        }

        windowStartQpc = cutoffQpc;
    }

    private static T[] FilterDiagnosticWindow<T>(
        IReadOnlyList<T> snapshot,
        Func<T, long> qpcSelector,
        long windowStartQpc,
        long cutoffQpc)
    {
        return snapshot
            .Where(x =>
            {
                long qpc = qpcSelector(x);
                return qpc >= windowStartQpc && qpc <= cutoffQpc;
            })
            .ToArray();
    }


    internal string WriteAll(string outputRoot)
    {
        DisableEngineeringFullCapture();
        (
            EngineeringCaptureSegment[] sourceSegments,
            EngineeringInterpretationSegment[] sourceInterpretationSegments) = SnapshotEngineeringCaptureWindow();
        EngineeringExportWindow exportWindow = BuildEngineeringExportWindow(
            sourceSegments,
            sourceInterpretationSegments);
        EngineeringCaptureSegment[] segments = exportWindow.Segments;
        EngineeringInterpretationSegment[] interpretationSegments = exportWindow.InterpretationSegments;
        Dictionary<string, long> captureCounters = exportWindow.Counters;

        CompletedAt = segments[^1].CompletedAtUtc.ToLocalTime();
        Guid captureId = Guid.NewGuid();
        string sessionName =
            $"P0U5Gd_SESSION_{FormatArtifactUtc(_artifactSessionStartedAtUtc)}_PID{_artifactProcessId}_SID{_artifactSessionId:N}_CAP{FormatArtifactUtc(segments[^1].CompletedAtUtc)}_CID{captureId:N}";
        string directory = Path.GetFullPath(Path.Combine(outputRoot, sessionName));
        string zip = Path.Combine(outputRoot, sessionName + "_FEEDBACK.zip");
        string partialZip = zip + ".partial";
        bool archiveCreated = false;
        try
        {
            Directory.CreateDirectory(directory);

            OutputChangeRecord[] outputs = FilterEngineeringWindow(_outputChanges, static x => x.QpcTicks, exportWindow);
            MotionSourceRecord[] motionSource = FilterEngineeringWindow(_motionSourceRecords, static x => x.SourceQpcTicks, exportWindow);
            // Source QPC still controls row membership and raw acceleration interpretation.
            // Consumer QPC separately retains the interpretation interval for the actual
            // control center used by the recorded fusion result.
            MotionRecord[] motion = FilterEngineeringWindow(_motionRecords, static x => x.SourceQpcTicks, exportWindow);
            RuntimeErrorRecord[] errors = FilterEngineeringWindow(_errors, static x => x.QpcTicks, exportWindow);
            RumbleTransferRecord[] rumble = FilterEngineeringWindow(_rumbleRecords, static x => x.QpcTicks, exportWindow);
            WirelessSlotRecord[] wirelessSlots = FilterEngineeringWindow(_wirelessSlotRecords, static x => x.RequestCompleteQpc, exportWindow);
            WriteOutputChanges(Path.Combine(directory, "P0U5Gd_OUTPUT_CHANGES.csv"), outputs);
            WriteMotionSource(
                Path.Combine(directory, "P0U6A_RECENT_MOTION_SOURCE.csv"),
                motionSource,
                qpc =>
                {
                    DiagnosticInterpretationContext context = EngineeringInterpretationForQpc(qpc, interpretationSegments);
                    return context;
                });
            WriteMotion(
                Path.Combine(directory, "P0U5Gd_MOTION_SAMPLES.csv"),
                motion,
                qpc =>
                {
                    DiagnosticInterpretationContext context = EngineeringInterpretationForQpc(qpc, interpretationSegments);
                    return context;
                });
            WriteErrors(Path.Combine(directory, "P0U5Gd_ERRORS.csv"), errors);
            WriteRumble(Path.Combine(directory, "P0U5Gd_RUMBLE_TRANSFERS.csv"), rumble);
            WriteWirelessSlots(Path.Combine(directory, "P0U6A_FINAL1N_WIRELESS_EP0_SLOTS.csv"), wirelessSlots);
            WriteSummary(
                Path.Combine(directory, "P0U5Gd_SUMMARY.txt"),
                outputs, motionSource, motion, errors, wirelessSlots, segments, interpretationSegments, captureCounters,
                exportWindow.GuaranteedFloorQpc, exportWindow.WindowStartQpc, exportWindow.WindowEndQpc,
                exportWindow.TruncatedByRollover, exportWindow.StartAlignedByCounterCheckpoint);
            WriteJson(
                Path.Combine(directory, "P0U5Gd_SESSION.json"),
                outputs.Length, motionSource.Length, motion.Length, errors.Length, rumble.Length, wirelessSlots.Length,
                segments, interpretationSegments, captureCounters,
                exportWindow.GuaranteedFloorQpc, exportWindow.WindowStartQpc, exportWindow.WindowEndQpc,
                exportWindow.TruncatedByRollover, exportWindow.StartAlignedByCounterCheckpoint);

            TryDeleteFile(partialZip);
            if (File.Exists(zip)) File.Delete(zip);
            ZipFile.CreateFromDirectory(directory, partialZip, CompressionLevel.Optimal, includeBaseDirectory: true);
            File.Move(partialZip, zip, overwrite: true);
            archiveCreated = true;
            TryDeleteExpandedDirectory(directory);
            return zip;
        }
        finally
        {
            if (!archiveCreated)
            {
                TryDeleteFile(partialZip);
            }
            ApplyArtifactRetention(outputRoot, "P0U5Gd_", "_FEEDBACK.zip", MaxRetainedEngineeringFeedbackSessions);
        }
    }

    private static string FormatArtifactUtc(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);

    private static void TryDeleteExpandedDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch
        {
            // The ZIP is authoritative after successful creation. Cleanup is best-effort.
        }
    }

    private static void TryDeleteFile(string path)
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
            // A partial archive is not authoritative. Retention will still bound orphan directories.
        }
    }

    private static void ApplyArtifactRetention(string outputRoot, string prefix, string zipSuffix, int maxRetained)
    {
        try
        {
            FileInfo[] archives = new DirectoryInfo(outputRoot)
                .GetFiles(prefix + "*" + zipSuffix, SearchOption.TopDirectoryOnly)
                .OrderByDescending(static x => x.LastWriteTimeUtc)
                .ThenByDescending(static x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (FileInfo oldArchive in archives.Skip(maxRetained))
            {
                try { oldArchive.Delete(); } catch { }
            }

            FileInfo[] partialArchives = new DirectoryInfo(outputRoot)
                .GetFiles(prefix + "*" + zipSuffix + ".partial", SearchOption.TopDirectoryOnly)
                .OrderByDescending(static x => x.LastWriteTimeUtc)
                .ThenByDescending(static x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (FileInfo partialArchive in partialArchives.Skip(MaxRetainedIncompleteArtifactDirectories))
            {
                try { partialArchive.Delete(); } catch { }
            }

            // Successful archives are authoritative. Remove their expanded duplicates, then
            // bound incomplete/orphan directories so repeated failed exports cannot grow forever.
            DirectoryInfo[] expandedDirectories = new DirectoryInfo(outputRoot)
                .GetDirectories(prefix + "*", SearchOption.TopDirectoryOnly);
            foreach (DirectoryInfo expanded in expandedDirectories)
            {
                string expectedArchive = Path.Combine(outputRoot, expanded.Name + zipSuffix);
                if (File.Exists(expectedArchive))
                {
                    try { expanded.Delete(recursive: true); } catch { }
                }
            }

            DirectoryInfo[] incompleteDirectories = new DirectoryInfo(outputRoot)
                .GetDirectories(prefix + "*", SearchOption.TopDirectoryOnly)
                .Where(x => !File.Exists(Path.Combine(outputRoot, x.Name + zipSuffix)))
                .OrderByDescending(static x => x.LastWriteTimeUtc)
                .ThenByDescending(static x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (DirectoryInfo staleIncomplete in incompleteDirectories.Skip(MaxRetainedIncompleteArtifactDirectories))
            {
                try { staleIncomplete.Delete(recursive: true); } catch { }
            }
        }
        catch
        {
            // Retention must never make a completed diagnostics export fail.
        }
    }

    private static void WriteOutputChanges(string path, IReadOnlyList<OutputChangeRecord> rows)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("Sequence,QpcTicks,ElapsedMilliseconds,PhysicalButtonsHex,OutputButtonsHex,PhysicalLX,OutputLX,LY,RX,RY,LT,RT,MotionOverrideEnabled,MotionTargetLX,MotionTargetLY,MotionTargetRX,MotionTargetRY,ProcessingMicroseconds,AngleBindingMask");
        foreach (OutputChangeRecord x in rows)
        {
            writer.WriteLine(string.Join(",",
                x.Sequence.ToString(CultureInfo.InvariantCulture),
                x.QpcTicks.ToString(CultureInfo.InvariantCulture),
                x.ElapsedMilliseconds.ToString("F6", CultureInfo.InvariantCulture),
                $"0x{x.PhysicalState.Buttons:X4}",
                $"0x{x.OutputState.Buttons:X4}",
                x.PhysicalState.LeftThumbX,
                x.OutputState.LeftThumbX,
                x.OutputState.LeftThumbY,
                x.OutputState.RightThumbX,
                x.OutputState.RightThumbY,
                x.OutputState.LeftTrigger,
                x.OutputState.RightTrigger,
                x.MotionOverrideEnabled,
                x.MotionTargetLx,
                x.MotionTargetLy,
                x.MotionTargetRx,
                x.MotionTargetRy,
                x.ProcessingMicroseconds.ToString("F3", CultureInfo.InvariantCulture), x.AngleBindingMask));
        }
    }

    private static void WriteMotionSource(
        string path,
        IReadOnlyList<MotionSourceRecord> rows,
        Func<long, DiagnosticInterpretationContext> interpretationSelector)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine(
            "SourceSequence,SourceQpcTicks,ElapsedMilliseconds,SourceIntervalMicroseconds," +
            "TimingGeneration,Ax,Ay,Az,Gx,Gy,Gz,AxG,AyG,AzG," +
            "ProjectedAngleDegrees,PlanarAxAzAngleDegrees,PitchAngleDegrees,AccelMagnitudeG");
        foreach (MotionSourceRecord x in rows)
        {
            DiagnosticInterpretationContext context = interpretationSelector(x.SourceQpcTicks);
            AccelDiagnosticObservation a = AccelObservationInterpreter.GetAccelDiagnosticObservation(
                x.Axes,
                context.Profile,
                context.DeviceKindValue,
                context.WirelessAccelCalibration,
                context.WiredAccelCalibration);
            writer.WriteLine(string.Join(",",
                x.Sequence,
                x.SourceQpcTicks,
                x.ElapsedMilliseconds.ToString("F6", CultureInfo.InvariantCulture),
                x.SourceIntervalMicroseconds.ToString("F3", CultureInfo.InvariantCulture),
                x.TimingGeneration,
                x.Axes.Ax, x.Axes.Ay, x.Axes.Az, x.Axes.Gx, x.Axes.Gy, x.Axes.Gz,
                a.Current.AxG.ToString("F9", CultureInfo.InvariantCulture),
                a.Current.AyG.ToString("F9", CultureInfo.InvariantCulture),
                a.Current.AzG.ToString("F9", CultureInfo.InvariantCulture),
                a.Current.AngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                a.PlanarAxAzAngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                a.PitchAngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                a.Current.MagnitudeG.ToString("F6", CultureInfo.InvariantCulture)));
        }
    }

    private static void WriteMotion(
        string path,
        IReadOnlyList<MotionRecord> rows,
        Func<long, DiagnosticInterpretationContext> interpretationSelector)
    {
        static string F(double v) => v.ToString("G17", CultureInfo.InvariantCulture);
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine(
            "ConsumerSequence,SourceSequence,SourceSequenceGap,OverwrittenSourceSamples,TimingGeneration," +
            "SourceQpcTicks,ConsumerQpcTicks,ElapsedMilliseconds,SourceAgeMicroseconds,ConsumerIntervalMicroseconds," +
            "Ax,Ay,Az,Gx,Gy,Gz,AxG,AyG,AzG,ProjectedAngleRawDegrees,PlanarAxAzAngleDegrees,PitchAngleDegrees," +
            "AccelAngleCenteredDegrees,AccelMagnitudeG,GyroRateDps,TrajectoryPredictedRateDps,TrajectoryEffectiveRateDps," +
            "TrajectoryResidualDps,TrajectoryState,TrajectoryHeld,TrajectoryConfirmed,TrajectoryRejectedPrevious," +
            "GyroHardRejected,ExperimentalMotorCancellationActive,ExperimentalFastVibrationDetectorActive,MotorCancellationLearning,MotorCancellationConfidence," +
            "MotorCancellationPrimaryFrequencyHz,MotorCancellationSecondaryFrequencyHz,MotorCancellationEstimatedDps," +
            "MotorCancellationCleanRateDps,MotorCancellationMotionReferenceDps,VibrationDetectorResidualDps," +
            "VibrationReferenceRateDps,VibrationResidualDps,VibrationRmsDps,VibrationStrength," +
            "BaseVibrationGain,LeadVibrationGain,BaseGyroRateDps,LeadGyroRateDps,RawDeltaTimeSeconds,UsedDeltaTimeSeconds," +
            "DeltaTimeClamped,PredictedAngleDegrees,AccelJumpDegrees,AccelInnovationDegrees,FilteredAngleDegrees," +
            "SmoothedGyroRateDps,VelocityLeadGateActive,VelocityLeadAngleDegrees,ControlAngleDegrees,TargetHorizontal,TargetHorizontalDelta,VerticalAngleDegrees,TargetVertical," +
            "AccelAccepted,GyroAccepted,DiagnosticReason,MotionMode,MouseRateX,MouseRateY,MouseRateZ,MouseFilteredX,MouseFilteredY,MouseFilteredZ,MouseGravityX,MouseGravityY,MouseGravityZ,MouseBiasX,MouseBiasY,MouseBiasZ,MouseBiasUpdate,MouseHardRejectMask,MouseMotorWindow,MouseH,MouseV,MouseDt,MouseDx,MouseDy,MouseRemainderX,MouseRemainderY,MouseOutputAccepted,MouseOutputPermitted,MouseActivationInputValue,MouseVelocityX,MouseVelocityY,MouseAccelerationGain,MouseTemporaryGain,GyroStickX,GyroStickY,MotionOutputPermitted,ActivationInputValue,SecondaryActivationInputValue,AngleH,AngleV");
        foreach (MotionRecord x in rows)
        {
            SteeringSample s = x.Sample;
            DiagnosticInterpretationContext context = interpretationSelector(x.SourceQpcTicks);
            AccelDiagnosticObservation a = AccelObservationInterpreter.GetAccelDiagnosticObservation(
                x.Axes,
                context.Profile,
                context.DeviceKindValue,
                context.WirelessAccelCalibration,
                context.WiredAccelCalibration);
            string reason = (s.DiagnosticReason ?? string.Empty).Replace("\"", "\"\"");
            object[] columns =
            [
                x.Sequence,
                x.SourceSequence,
                x.SourceSequenceGap,
                x.OverwrittenSourceSamples,
                x.TimingGeneration,
                x.SourceQpcTicks,
                x.ConsumerQpcTicks,
                x.ElapsedMilliseconds.ToString("F6", CultureInfo.InvariantCulture),
                x.SourceAgeMicroseconds.ToString("F3", CultureInfo.InvariantCulture),
                x.ConsumerIntervalMicroseconds.ToString("F3", CultureInfo.InvariantCulture),
                x.Axes.Ax, x.Axes.Ay, x.Axes.Az, x.Axes.Gx, x.Axes.Gy, x.Axes.Gz,
                a.Current.AxG.ToString("F9", CultureInfo.InvariantCulture),
                a.Current.AyG.ToString("F9", CultureInfo.InvariantCulture),
                a.Current.AzG.ToString("F9", CultureInfo.InvariantCulture),
                a.Current.AngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                a.PlanarAxAzAngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                a.PitchAngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                s.AccelAngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                s.AccelMagnitudeG.ToString("F6", CultureInfo.InvariantCulture),
                s.GyroRateDegreesPerSecond.ToString("F6", CultureInfo.InvariantCulture),
                s.TrajectoryPredictedRateDps.ToString("F6", CultureInfo.InvariantCulture),
                s.TrajectoryEffectiveRateDps.ToString("F6", CultureInfo.InvariantCulture),
                s.TrajectoryResidualDps.ToString("F6", CultureInfo.InvariantCulture),
                s.TrajectoryState,
                s.TrajectoryHeldForConfirmation,
                s.TrajectoryConfirmedFromSecondFrame,
                s.TrajectoryRejectedPreviousCandidate,
                s.GyroHardRejected,
                s.ExperimentalMotorCancellationActive,
                s.ExperimentalFastVibrationDetectorActive,
                s.MotorCancellationLearning,
                s.MotorCancellationConfidence.ToString("F6", CultureInfo.InvariantCulture),
                s.MotorCancellationPrimaryFrequencyHz.ToString("F3", CultureInfo.InvariantCulture),
                s.MotorCancellationSecondaryFrequencyHz.ToString("F3", CultureInfo.InvariantCulture),
                s.MotorCancellationEstimatedDps.ToString("F6", CultureInfo.InvariantCulture),
                s.MotorCancellationCleanRateDps.ToString("F6", CultureInfo.InvariantCulture),
                s.MotorCancellationMotionReferenceDps.ToString("F6", CultureInfo.InvariantCulture),
                s.VibrationDetectorResidualDps.ToString("F6", CultureInfo.InvariantCulture),
                s.VibrationReferenceRateDps.ToString("F6", CultureInfo.InvariantCulture),
                s.VibrationResidualDps.ToString("F6", CultureInfo.InvariantCulture),
                s.VibrationRmsDps.ToString("F6", CultureInfo.InvariantCulture),
                s.VibrationStrength.ToString("F6", CultureInfo.InvariantCulture),
                s.BaseVibrationGain.ToString("F6", CultureInfo.InvariantCulture),
                s.LeadVibrationGain.ToString("F6", CultureInfo.InvariantCulture),
                s.BaseGyroRateDps.ToString("F6", CultureInfo.InvariantCulture),
                s.LeadGyroRateDps.ToString("F6", CultureInfo.InvariantCulture),
                s.RawDeltaTimeSeconds.ToString("F9", CultureInfo.InvariantCulture),
                s.UsedDeltaTimeSeconds.ToString("F9", CultureInfo.InvariantCulture),
                s.DeltaTimeClamped,
                s.PredictedAngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                s.AccelJumpDegrees.ToString("F6", CultureInfo.InvariantCulture),
                s.AccelInnovationDegrees.ToString("F6", CultureInfo.InvariantCulture),
                s.FilteredAngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                s.SmoothedGyroRateDegreesPerSecond.ToString("F6", CultureInfo.InvariantCulture),
                s.VelocityLeadGateActive,
                s.VelocityLeadAngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                s.ControlAngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                s.TargetLx,
                s.TargetLxDelta,
                s.VerticalAngleDegrees.ToString("F6", CultureInfo.InvariantCulture),
                s.TargetY,
                s.AccelAccepted,
                s.GyroAccepted,
                $"\"{reason}\""
            ];
            if (x.Mouse is { } mouse)
            {
                // The first 22 columns are shared raw/timing/calibrated-accel observations.
                // Tilt-only values are absent, not zero-valued mouse angles.
                Array.Fill(columns, string.Empty, 22, columns.Length - 22);
                object[] mouseColumns = [mouse.GyroStick ? "GyroStick" : "Mouse", F(mouse.Rate.X), F(mouse.Rate.Y), F(mouse.Rate.Z),
                    F(mouse.Filtered.X), F(mouse.Filtered.Y), F(mouse.Filtered.Z),
                    F(mouse.Gravity.X), F(mouse.Gravity.Y), F(mouse.Gravity.Z),
                    F(mouse.Bias.X), F(mouse.Bias.Y), F(mouse.Bias.Z), mouse.BiasUpdate, mouse.HardRejectMask,
                    mouse.MotorWindow, F(mouse.H), F(mouse.V), F(mouse.Dt), mouse.GyroStick ? (object)string.Empty : mouse.DX, mouse.GyroStick ? (object)string.Empty : mouse.DY,
                    mouse.GyroStick ? string.Empty : F(mouse.RX), mouse.GyroStick ? string.Empty : F(mouse.RY), mouse.GyroStick ? (object)string.Empty : mouse.OutputAccepted, mouse.OutputPermitted, mouse.ActivationInputValue, mouse.GyroStick ? string.Empty : F(mouse.VelocityX), mouse.GyroStick ? string.Empty : F(mouse.VelocityY), F(mouse.AccelerationGain), F(mouse.TemporaryGain), mouse.GyroStick ? (object)mouse.StickX : string.Empty, mouse.GyroStick ? (object)mouse.StickY : string.Empty];
                writer.WriteLine(string.Join(",", columns.Concat(mouseColumns)) + ActivationColumns(x));
            }
            else
            {
                writer.WriteLine(string.Join(",", columns) + ",Tilt" + new string(',', 31) + ActivationColumns(x));
            }
        }
    }

    private static string ActivationColumns(MotionRecord record) =>
        $",{record.MotionOutputPermitted ?? record.Mouse?.OutputPermitted},{(record.Mouse?.ActivationInputValue ?? record.ActivationInputValue)},{record.SecondaryActivationInputValue},{record.AngleH?.ToString("F6", CultureInfo.InvariantCulture)},{record.AngleV?.ToString("F6", CultureInfo.InvariantCulture)}";

    private static void WriteRumble(string path, IReadOnlyList<RumbleTransferRecord> rows)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("Sequence,QpcTicks,ElapsedMilliseconds,Source,RequestedLargeMotor,RequestedSmallMotor,WrittenLargeMotor,WrittenSmallMotor,Success,ErrorCode,PacketHex,Message");
        foreach (RumbleTransferRecord x in rows)
        {
            string source = x.Source.Replace("\"", "\"\"");
            string message = x.Message.Replace("\"", "\"\"");
            writer.WriteLine(string.Join(",",
                x.Sequence,
                x.QpcTicks,
                x.ElapsedMilliseconds.ToString("F6", CultureInfo.InvariantCulture),
                $"\"{source}\"",
                x.RequestedLargeMotor,
                x.RequestedSmallMotor,
                x.WrittenLargeMotor,
                x.WrittenSmallMotor,
                x.Success,
                x.ErrorCode,
                x.PacketHex,
                $"\"{message}\""));
        }
    }

    private static void WriteWirelessSlots(string path, IReadOnlyList<WirelessSlotRecord> rows)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("Sequence,SlotIndex,ScheduledQpc,RequestStartQpc,RequestCompleteQpc,RequestType,SkippedSlotsBeforeRequest,ConfigurationGeneration,MotionTargetHz,SpecialTargetHz,SchedulerLatenessMicroseconds,TransferMicroseconds,CompleteElapsedMilliseconds");
        long firstScheduledQpc = rows.Count == 0 ? 0 : rows[0].ScheduledQpc;
        foreach (WirelessSlotRecord x in rows)
        {
            double latenessUs = (x.RequestStartQpc - x.ScheduledQpc) * 1_000_000.0 / Stopwatch.Frequency;
            double transferUs = (x.RequestCompleteQpc - x.RequestStartQpc) * 1_000_000.0 / Stopwatch.Frequency;
            double elapsedMs = firstScheduledQpc == 0
                ? 0.0
                : (x.RequestCompleteQpc - firstScheduledQpc) * 1000.0 / Stopwatch.Frequency;
            writer.WriteLine(string.Join(",",
                x.Sequence,
                x.SlotIndex,
                x.ScheduledQpc,
                x.RequestStartQpc,
                x.RequestCompleteQpc,
                x.RequestType,
                x.SkippedSlotsBeforeRequest,
                x.ConfigurationGeneration,
                x.MotionTargetHz,
                x.SpecialTargetHz,
                latenessUs.ToString("F3", CultureInfo.InvariantCulture),
                transferUs.ToString("F3", CultureInfo.InvariantCulture),
                elapsedMs.ToString("F6", CultureInfo.InvariantCulture)));
        }
    }

    private void WriteErrors(string path, IReadOnlyList<RuntimeErrorRecord> errors)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine("Timestamp,QpcTicks,ElapsedMilliseconds,ErrorCode,Message");
        foreach (RuntimeErrorRecord error in errors)
        {
            string escaped = error.Message.Replace("\"", "\"\"");
            double elapsedMs = (error.QpcTicks - StartedQpc) * 1000.0 / Stopwatch.Frequency;
            writer.WriteLine(string.Join(",",
                $"{error.Timestamp:O}",
                error.QpcTicks.ToString(CultureInfo.InvariantCulture),
                elapsedMs.ToString("F6", CultureInfo.InvariantCulture),
                error.ErrorCode.ToString(CultureInfo.InvariantCulture),
                $"\"{escaped}\""));
        }
    }

    private void WriteSummary(
        string path,
        IReadOnlyList<OutputChangeRecord> outputs,
        IReadOnlyList<MotionSourceRecord> motionSource,
        IReadOnlyList<MotionRecord> motion,
        IReadOnlyList<RuntimeErrorRecord> errors,
        IReadOnlyList<WirelessSlotRecord> wirelessSlots,
        IReadOnlyList<EngineeringCaptureSegment> segments,
        IReadOnlyList<EngineeringInterpretationSegment> interpretationSegments,
        IReadOnlyDictionary<string, long> captureCounters,
        long guaranteedFloorQpc,
        long retainedWindowStartQpc,
        long retainedWindowEndQpc,
        bool retainedWindowTruncated,
        bool retainedWindowStartAlignedByCounterCheckpoint)
    {
        double duration = Math.Max(0.001, segments.Sum(x => (x.CompletedQpc - x.StartedQpc) / (double)Stopwatch.Frequency));
        static long MidpointQpc(long start, long end) => start + ((end - start) / 2);
        double counterApproxSeconds = Math.Max(0.001, segments.Sum(x =>
            (MidpointQpc(x.CounterCompletionSampleStartedQpc, x.CounterCompletionSampleCompletedQpc) -
             MidpointQpc(x.CounterBaselineSampleStartedQpc, x.CounterBaselineSampleCompletedQpc)) /
            (double)Stopwatch.Frequency));
        double counterMinimumSeconds = Math.Max(0.0, segments.Sum(x =>
            Math.Max(0, x.CounterCompletionSampleStartedQpc - x.CounterBaselineSampleCompletedQpc) /
            (double)Stopwatch.Frequency));
        double counterMaximumSeconds = Math.Max(counterApproxSeconds, segments.Sum(x =>
            Math.Max(0, x.CounterCompletionSampleCompletedQpc - x.CounterBaselineSampleStartedQpc) /
            (double)Stopwatch.Frequency));
        long CaptureCounter(string name) => captureCounters.TryGetValue(name, out long value) ? value : 0;
        double[] outputLatency = outputs.Select(x => x.ProcessingMicroseconds).OrderBy(x => x).ToArray();
        double[] motionAge = motion.Select(x => x.SourceAgeMicroseconds).OrderBy(x => x).ToArray();
        double[] schedulerLateness = wirelessSlots
            .Select(x => (x.RequestStartQpc - x.ScheduledQpc) * 1_000_000.0 / Stopwatch.Frequency)
            .OrderBy(x => x)
            .ToArray();
        double[] transferTime = wirelessSlots
            .Select(x => (x.RequestCompleteQpc - x.RequestStartQpc) * 1_000_000.0 / Stopwatch.Frequency)
            .OrderBy(x => x)
            .ToArray();
        double[] motionCompletionIntervals = CompletionIntervals(wirelessSlots, WirelessRequestType.Motion5A, segments);
        double[] specialCompletionIntervals = CompletionIntervals(wirelessSlots, WirelessRequestType.Special5C, segments);
        (double wirelessActiveSeconds, long recorded5A, long recorded5C) =
            WirelessActiveMetrics(wirelessSlots, segments);
        static int SegmentIndexForQpc(long qpc, IReadOnlyList<EngineeringCaptureSegment> captureSegments)
        {
            for (int i = 0; i < captureSegments.Count; i++)
            {
                EngineeringCaptureSegment segment = captureSegments[i];
                if (qpc >= segment.StartedQpc && qpc <= segment.CompletedQpc)
                {
                    return i;
                }
            }
            return -1;
        }
        static (double Seconds, long MotionCount, long SpecialCount) WirelessActiveMetrics(
            IReadOnlyList<WirelessSlotRecord> rows,
            IReadOnlyList<EngineeringCaptureSegment> captureSegments)
        {
            if (rows.Count == 0)
            {
                return (0.0, 0, 0);
            }

            double seconds = 0.0;
            long motionCount = 0;
            long specialCount = 0;
            long segmentStartQpc = 0;
            long segmentLastCompleteQpc = 0;
            long previousSlotIndex = 0;
            int previousCaptureSegment = -1;
            foreach (WirelessSlotRecord row in rows)
            {
                int captureSegment = SegmentIndexForQpc(row.RequestCompleteQpc, captureSegments);
                if (captureSegment < 0)
                {
                    continue;
                }

                bool newSegment = captureSegment != previousCaptureSegment || row.SlotIndex <= previousSlotIndex;
                if (newSegment)
                {
                    if (segmentStartQpc != 0 && segmentLastCompleteQpc > segmentStartQpc)
                    {
                        seconds += (segmentLastCompleteQpc - segmentStartQpc) /
                                   (double)Stopwatch.Frequency;
                    }

                    segmentStartQpc = Math.Max(row.ScheduledQpc, captureSegments[captureSegment].StartedQpc);
                }

                segmentLastCompleteQpc = Math.Min(row.RequestCompleteQpc, captureSegments[captureSegment].CompletedQpc);
                previousSlotIndex = row.SlotIndex;
                previousCaptureSegment = captureSegment;
                if (row.RequestType == WirelessRequestType.Motion5A) motionCount++;
                else specialCount++;
            }

            if (segmentLastCompleteQpc > segmentStartQpc)
            {
                seconds += (segmentLastCompleteQpc - segmentStartQpc) /
                           (double)Stopwatch.Frequency;
            }

            return (seconds, motionCount, specialCount);
        }
        static double[] CompletionIntervals(
            IReadOnlyList<WirelessSlotRecord> rows,
            WirelessRequestType requestType,
            IReadOnlyList<EngineeringCaptureSegment> captureSegments)
        {
            var intervals = new List<double>();
            long previousQpc = 0;
            long previousSlotIndex = 0;
            int previousCaptureSegment = -1;
            foreach (WirelessSlotRecord row in rows)
            {
                int captureSegment = SegmentIndexForQpc(row.RequestCompleteQpc, captureSegments);
                if (captureSegment < 0)
                {
                    continue;
                }

                if (captureSegment != previousCaptureSegment || row.SlotIndex <= previousSlotIndex)
                {
                    previousQpc = 0;
                }
                previousSlotIndex = row.SlotIndex;
                previousCaptureSegment = captureSegment;
                if (row.RequestType != requestType)
                {
                    continue;
                }

                if (previousQpc != 0 && row.RequestCompleteQpc > previousQpc)
                {
                    intervals.Add(
                        (row.RequestCompleteQpc - previousQpc) *
                        1_000_000.0 / Stopwatch.Frequency);
                }

                previousQpc = row.RequestCompleteQpc;
            }

            intervals.Sort();
            return intervals.ToArray();
        }
        static double Percentile(double[] data, double p)
        {
            if (data.Length == 0) return 0;
            int index = (int)Math.Clamp(Math.Ceiling(p * data.Length) - 1, 0, data.Length - 1);
            return data[index];
        }

        var lines = new List<string>
        {
            "PadLab v0.4.2 / EasySMX D10 Unified User-Mode Core Summary",
            $"EngineeringCaptureStarted: {segments[0].StartedAtUtc:O}",
            $"EngineeringCaptureCompleted: {segments[^1].CompletedAtUtc:O}",
            $"EngineeringCaptureActiveSeconds: {duration:F3}",
            $"EngineeringGuaranteedRetainedFloorQpc: {guaranteedFloorQpc}",
            $"EngineeringRetainedWindowStartQpc: {retainedWindowStartQpc}",
            $"EngineeringRetainedWindowEndQpc: {retainedWindowEndQpc}",
            $"EngineeringRetainedWindowTruncatedByRollover: {retainedWindowTruncated}",
            $"EngineeringRetainedWindowStartAlignedByCounterCheckpoint: {retainedWindowStartAlignedByCounterCheckpoint}",
            $"EngineeringCaptureSegmentCount: {segments.Count}",
            $"EngineeringInterpretationSegmentCount: {interpretationSegments.Count}",
            $"EngineeringCaptureSegmentMetadataPruned: {_engineeringCaptureSegmentMetadataPruned}",
            $"EngineeringInterpretationSegmentMetadataPruned: {_engineeringInterpretationSegmentMetadataPruned}",
            $"DroppedPriorityLogFileEntries: {_droppedPriorityLogFileEntriesProvider()}",
            $"EngineeringCounterApproxSeconds: {counterApproxSeconds:F3}",
            $"EngineeringCounterMinimumSeconds: {counterMinimumSeconds:F3}",
            $"EngineeringCounterMaximumSeconds: {counterMaximumSeconds:F3}",
            "EngineeringMetricScope: Engineering CSV rows use the guaranteed retained newest-tail QPC window. Counter deltas remain scoped to the explicitly enabled capture segment(s) and may include earlier rows already evicted by bounded rollover; their non-atomic before/after QPC envelopes make that broader scope explicit. Retained raw rows are never discarded merely to fabricate row/counter scope equality. CaptureEnd* fields are compatibility/state-at-export values, not row interpretation authority.",
            $"CaptureEndDeviceInstanceId: {DeviceInstanceId}",
            $"CaptureEndDeviceKind: {DeviceKind}",
            $"CaptureEndMotionSource: {MotionSourceName}",
            $"CaptureEndProfileName: {ProfileName}",
            $"C05AReports: {CaptureCounter(nameof(C05AReports))}",
            $"C05CReports: {CaptureCounter(nameof(C05CReports))}",
            $"WirelessRollingDeltaTotal: {CaptureCounter(nameof(WirelessRollingDeltaTotal))}",
            $"LastWirelessRollingCounter: {Volatile.Read(ref LastWirelessRollingCounter)}",
            $"WirelessTimerType: {WirelessTimerType}",
            $"WirelessTimerCreationError: {Volatile.Read(ref WirelessTimerCreationError)}",
            $"WirelessExecutedSlots: {CaptureCounter(nameof(WirelessExecutedSlots))}",
            $"WirelessSuccessfulRequestSlots: {Math.Max(0, CaptureCounter(nameof(WirelessExecutedSlots)) - CaptureCounter(nameof(WirelessFailedRequestSlots)))}",
            $"WirelessFailedRequestSlots: {CaptureCounter(nameof(WirelessFailedRequestSlots))}",
            $"WirelessSkippedSlots: {CaptureCounter(nameof(WirelessSkippedSlots))}",
            $"WirelessSkipped5ASlots: {CaptureCounter(nameof(WirelessSkipped5ASlots))}",
            $"WirelessSkipped5CSlots: {CaptureCounter(nameof(WirelessSkipped5CSlots))}",
            $"WirelessConfigurationChanges: {CaptureCounter(nameof(WirelessConfigurationChanges))}",
            $"WirelessConfigurationGeneration: {Volatile.Read(ref WirelessConfigurationGeneration)}",
            $"WirelessMotionTargetHz: {Volatile.Read(ref WirelessMotionTargetHz)}",
            $"WirelessSpecialTargetHz: {Volatile.Read(ref WirelessSpecialTargetHz)}",
            $"WirelessRecordedActiveSeconds: {wirelessActiveSeconds:F6}",
            $"WirelessActual5AHz: {(wirelessActiveSeconds <= 0 ? 0 : recorded5A / wirelessActiveSeconds):F3}",
            $"WirelessActual5CHz: {(wirelessActiveSeconds <= 0 ? 0 : recorded5C / wirelessActiveSeconds):F3}",
            $"WirelessSchedulerLatenessP50Us: {Percentile(schedulerLateness, 0.50):F3}",
            $"WirelessSchedulerLatenessP95Us: {Percentile(schedulerLateness, 0.95):F3}",
            $"WirelessSchedulerLatenessP99Us: {Percentile(schedulerLateness, 0.99):F3}",
            $"WirelessSchedulerLatenessMaxUs: {(schedulerLateness.Length == 0 ? 0 : schedulerLateness[^1]):F3}",
            $"WirelessTransferP50Us: {Percentile(transferTime, 0.50):F3}",
            $"WirelessTransferP95Us: {Percentile(transferTime, 0.95):F3}",
            $"WirelessTransferP99Us: {Percentile(transferTime, 0.99):F3}",
            $"WirelessTransferMaxUs: {(transferTime.Length == 0 ? 0 : transferTime[^1]):F3}",
            $"Wireless5ACompletionIntervalP50Us: {Percentile(motionCompletionIntervals, 0.50):F3}",
            $"Wireless5ACompletionIntervalP95Us: {Percentile(motionCompletionIntervals, 0.95):F3}",
            $"Wireless5ACompletionIntervalP99Us: {Percentile(motionCompletionIntervals, 0.99):F3}",
            $"Wireless5ACompletionIntervalMaxUs: {(motionCompletionIntervals.Length == 0 ? 0 : motionCompletionIntervals[^1]):F3}",
            $"Wireless5CCompletionIntervalP50Us: {Percentile(specialCompletionIntervals, 0.50):F3}",
            $"Wireless5CCompletionIntervalP95Us: {Percentile(specialCompletionIntervals, 0.95):F3}",
            $"Wireless5CCompletionIntervalP99Us: {Percentile(specialCompletionIntervals, 0.99):F3}",
            $"Wireless5CCompletionIntervalMaxUs: {(specialCompletionIntervals.Length == 0 ? 0 : specialCompletionIntervals[^1]):F3}",
            $"CalibrationCenterDegrees: {Calibration.CenterAngleDegrees:F6}",
            $"CalibrationGyroBiasGz: {Calibration.GyroBiasGz:F6}",
            $"CalibrationSamples: {Calibration.SampleCount}",
            $"ThreeDimensionalFusionMode: {(ThreeDimensionalCalibration is null ? "Off" : "S4.1-3D-FUSION-TEST1")}",
            $"ThreeDimensionalCalibrationGyroBiasGx: {ThreeDimensionalCalibration?.GyroBiasGx:F6}",
            $"ThreeDimensionalCalibrationGyroBiasGy: {ThreeDimensionalCalibration?.GyroBiasGy:F6}",
            $"ThreeDimensionalCalibrationGyroBiasGz: {ThreeDimensionalCalibration?.GyroBiasGz:F6}",
            $"ThreeDimensionalCalibrationReferenceAccelXG: {ThreeDimensionalCalibration?.ReferenceAccelXG:F9}",
            $"ThreeDimensionalCalibrationReferenceAccelYG: {ThreeDimensionalCalibration?.ReferenceAccelYG:F9}",
            $"ThreeDimensionalCalibrationReferenceAccelZG: {ThreeDimensionalCalibration?.ReferenceAccelZG:F9}",
            $"EP81ValidReports: {CaptureCounter(nameof(ValidEp81Reports))}",
            $"EP81RateHz: {CaptureCounter(nameof(ValidEp81Reports)) / counterApproxSeconds:F3}",
            $"EP83ValidReports: {CaptureCounter(nameof(ValidEp83Reports))}",
            $"EP83RateHz: {CaptureCounter(nameof(ValidEp83Reports)) / counterApproxSeconds:F3}",
            $"MotionUpdates: {CaptureCounter(nameof(MotionUpdates))}",
            $"MotionUpdateRateHz: {CaptureCounter(nameof(MotionUpdates)) / counterApproxSeconds:F3}",
            $"MotionSourceSamplesOverwrittenBeforeFusion: {CaptureCounter(nameof(MotionSourceSamplesOverwrittenBeforeFusion))}",
            $"LastMotionSourceSequenceGap: {Volatile.Read(ref LastMotionSourceSequenceGap)}",
            $"LastMotionGenerationBaselineSequence: {Volatile.Read(ref LastMotionGenerationBaselineSequence)}",
            $"LastMotionConsumerSourceAgeUs: {Volatile.Read(ref LastMotionConsumerSourceAgeMicroseconds)}",
            $"LastMotionConsumerIntervalUs: {Volatile.Read(ref LastMotionConsumerIntervalMicroseconds)}",
            $"MotionConsumerQueueDepth: {Interlocked.Read(ref MotionConsumerQueueDepth)}",
            $"MotionConsumerQueueHighWatermark: {Interlocked.Read(ref MotionConsumerQueueHighWatermark)}",
            $"MotionConsumerQueueWakeups: {CaptureCounter(nameof(MotionConsumerQueueWakeups))}",
            $"MotionConsumerQueueBatches: {CaptureCounter(nameof(MotionConsumerQueueBatches))}",
            $"MotionConsumerQueueMaxBatchSize: {Interlocked.Read(ref MotionConsumerQueueMaxBatchSize)}",
            $"OutputSubmissions: {CaptureCounter(nameof(OutputSubmissions))}",
            $"WatchdogNeutralizations: {CaptureCounter(nameof(WatchdogNeutralizations))}",
            $"MotionFallbacks: {CaptureCounter(nameof(MotionFallbacks))}",
            $"RumbleFeedbackEvents: {CaptureCounter(nameof(RumbleFeedbackEvents))}",
            $"RumbleWrites: {CaptureCounter(nameof(RumbleWrites))}",
            $"RumbleStopWrites: {CaptureCounter(nameof(RumbleStopWrites))}",
            $"RumbleWriteErrors: {CaptureCounter(nameof(RumbleWriteErrors))}",
            $"ConnectionAttempts: {CaptureCounter(nameof(ConnectionAttempts))}",
            $"SuccessfulConnections: {CaptureCounter(nameof(SuccessfulConnections))}",
            $"DeviceDisconnects: {CaptureCounter(nameof(DeviceDisconnects))}",
            $"Reconnections: {CaptureCounter(nameof(Reconnections))}",
            $"EP81ReadTimeouts: {CaptureCounter(nameof(Ep81ReadTimeouts))}",
            $"EP81ReadErrors: {CaptureCounter(nameof(Ep81ReadErrors))}",
            $"EP83ReadTimeouts: {CaptureCounter(nameof(Ep83ReadTimeouts))}",
            $"EP83ReadErrors: {CaptureCounter(nameof(Ep83ReadErrors))}",
            $"InvalidEP81Reports: {CaptureCounter(nameof(InvalidEp81Reports))}",
            $"InvalidEP83Reports: {CaptureCounter(nameof(InvalidEp83Reports))}",
            $"OutputLatencyMedianUs: {Percentile(outputLatency, 0.50):F3}",
            $"OutputLatencyP95Us: {Percentile(outputLatency, 0.95):F3}",
            $"OutputLatencyP99Us: {Percentile(outputLatency, 0.99):F3}",
            $"OutputLatencyMaxUs: {(outputLatency.Length == 0 ? 0 : outputLatency[^1]):F3}",
            $"MotionSourceAgeMedianUs: {Percentile(motionAge, 0.50):F3}",
            $"MotionSourceAgeP95Us: {Percentile(motionAge, 0.95):F3}",
            $"MotionSourceAgeP99Us: {Percentile(motionAge, 0.99):F3}",
            $"MotionSourceAgeMaxUs: {(motionAge.Length == 0 ? 0 : motionAge[^1]):F3}",
            $"MotionSourceRecordCount: {motionSource.Count}",
            $"MotionSourceRecordDrops: {Interlocked.Read(ref _motionSourceRecordDrops)}",
            $"RuntimeErrors: {errors.Count}",
            $"LastPhysicalState: {LastPhysicalState.CompactText}",
            $"LastOutputState: {LastOutputState.CompactText}",
            $"RetainedMouseMotionRows: {motion.Count(x => x.Mouse is { GyroStick: false })}",
            $"RetainedGyroStickMotionRows: {motion.Count(x => x.Mouse is { GyroStick: true })}",
            $"RetainedTiltMotionRows: {motion.Count(x => !x.Mouse.HasValue)}",
            $"LastGyroStickX: {LastMouseMotion.StickX}",
            $"LastGyroStickY: {LastMouseMotion.StickY}",
            $"LastMouseDeltaX: {LastMouseMotion.DX}",
            $"LastMouseDeltaY: {LastMouseMotion.DY}",
            $"LastControlAngleDegrees: {LastMotionSample.ControlAngleDegrees:F6}",
            $"LastTargetHorizontal: {LastMotionSample.TargetLx}",
            "",
            $"LastTargetVertical: {LastMotionSample.TargetY}",
            "PadLab v0.4.2 unified user-mode scope:",
            "- IF0/EP81 ordinary input is passed through to a virtual Xbox 360 controller.",
            "- Unified Low-Latency consumes IF2/EP83 on wired mode or C0/5A on 2.4G V0.5ae.",
            "- Tilt mode replaces selected mapped axes by default; optional saturated addition preserves mapped input. Mouse mode emits relative mouse movement and optionally masks physical stick axes before mapping.",
            "- ViGEm large/small motor feedback is forwarded to D10 IF0/EP02 using the standard 8-byte Xbox 360 rumble packet.",
            "- Firmware lighting shortcuts are preserved; the current user-mode runtime does not intercept or disable them.",
            "- M/M1/M2 are captured directly from wireless C0/5C; macro assignment remains a later GUI layer.",
            "- Hotplug disconnect neutralizes the virtual controller; reconnect reuses a valid persisted transport-specific calibration, and only a missing/invalid branch requires a fresh stationary calibration.",
            "- A 30-second non-refreshed continuous-rumble safety limit forces a stop packet.",
            "- EP83 stale for more than 200 ms disables motion override and restores mapped stick input.",
            "- EP81 stale for more than 100 ms neutralizes the entire virtual controller."
        };
        File.WriteAllLines(path, lines, new UTF8Encoding(true));
    }

    private void WriteJson(
        string path,
        int outputCount,
        int motionSourceCount,
        int motionCount,
        int errorCount,
        int rumbleCount,
        int wirelessSlotCount,
        IReadOnlyList<EngineeringCaptureSegment> segments,
        IReadOnlyList<EngineeringInterpretationSegment> interpretationSegments,
        IReadOnlyDictionary<string, long> captureCounters,
        long guaranteedFloorQpc,
        long retainedWindowStartQpc,
        long retainedWindowEndQpc,
        bool retainedWindowTruncated,
        bool retainedWindowStartAlignedByCounterCheckpoint)
    {
        long CaptureCounter(string name) => captureCounters.TryGetValue(name, out long value) ? value : 0;
        double activeSeconds = Math.Max(0.001, segments.Sum(x => (x.CompletedQpc - x.StartedQpc) / (double)Stopwatch.Frequency));
        static long MidpointQpc(long start, long end) => start + ((end - start) / 2);
        double counterApproxSeconds = Math.Max(0.001, segments.Sum(x =>
            (MidpointQpc(x.CounterCompletionSampleStartedQpc, x.CounterCompletionSampleCompletedQpc) -
             MidpointQpc(x.CounterBaselineSampleStartedQpc, x.CounterBaselineSampleCompletedQpc)) /
            (double)Stopwatch.Frequency));
        double counterMinimumSeconds = Math.Max(0.0, segments.Sum(x =>
            Math.Max(0, x.CounterCompletionSampleStartedQpc - x.CounterBaselineSampleCompletedQpc) /
            (double)Stopwatch.Frequency));
        double counterMaximumSeconds = Math.Max(counterApproxSeconds, segments.Sum(x =>
            Math.Max(0, x.CounterCompletionSampleCompletedQpc - x.CounterBaselineSampleStartedQpc) /
            (double)Stopwatch.Frequency));
        var payload = new
        {
            Version = "P0.8-RumbleTuning1",
            ArtifactSessionId = _artifactSessionId,
            ArtifactSessionStartedAtUtc = _artifactSessionStartedAtUtc,
            ArtifactProcessId = _artifactProcessId,
            EngineeringCaptureStartedAtUtc = segments[0].StartedAtUtc,
            EngineeringCaptureCompletedAtUtc = segments[^1].CompletedAtUtc,
            EngineeringCaptureActiveSeconds = activeSeconds,
            EngineeringGuaranteedRetainedFloorQpc = guaranteedFloorQpc,
            EngineeringRetainedWindowStartQpc = retainedWindowStartQpc,
            EngineeringRetainedWindowEndQpc = retainedWindowEndQpc,
            EngineeringRetainedWindowTruncatedByRollover = retainedWindowTruncated,
            EngineeringRetainedWindowStartAlignedByCounterCheckpoint = retainedWindowStartAlignedByCounterCheckpoint,
            EngineeringCounterApproxSeconds = counterApproxSeconds,
            EngineeringCounterMinimumSeconds = counterMinimumSeconds,
            EngineeringCounterMaximumSeconds = counterMaximumSeconds,
            EngineeringCaptureSegments = segments.Select(x => new
            {
                x.CaptureGeneration,
                x.StartedAtUtc,
                x.StartedQpc,
                x.CompletedAtUtc,
                x.CompletedQpc,
                x.CounterBaselineSampleStartedAtUtc,
                x.CounterBaselineSampleStartedQpc,
                x.CounterBaselineSampleCompletedAtUtc,
                x.CounterBaselineSampleCompletedQpc,
                x.CounterCompletionSampleStartedAtUtc,
                x.CounterCompletionSampleStartedQpc,
                x.CounterCompletionSampleCompletedAtUtc,
                x.CounterCompletionSampleCompletedQpc
            }).ToArray(),
            EngineeringCaptureSegmentMetadataPruned = _engineeringCaptureSegmentMetadataPruned,
            EngineeringInterpretationSegmentMetadataPruned = _engineeringInterpretationSegmentMetadataPruned,
            EngineeringInterpretationSegments = interpretationSegments.Select(x => new
            {
                x.StartedAtUtc,
                x.StartedQpc,
                x.CompletedAtUtc,
                x.CompletedQpc,
                x.Context.DevicePath,
                x.Context.DeviceInstanceId,
                x.Context.DeviceKind,
                x.Context.MotionSourceName,
                x.Context.ProfileName,
                ControlCenterXG = x.Context.ControlCenter?.X,
                ControlCenterYG = x.Context.ControlCenter?.Y,
                ControlCenterZG = x.Context.ControlCenter?.Z,
                x.Context.Profile.MotionMode,
                x.Context.Profile.AngleBindings,
                x.Context.Profile.TiltActivationMode,
                x.Context.Profile.TiltActivationInput,
                x.Context.Profile.TiltTriggerThresholdPercent,
                x.Context.Profile.TiltSecondaryActivationInput,
                x.Context.Profile.TiltSecondaryTriggerThresholdPercent,
                x.Context.Profile.MouseMotionMode,
                x.Context.Profile.GyroStickSpace,
                x.Context.Profile.GyroStickFullScaleX,
                x.Context.Profile.GyroStickFullScaleY,
                x.Context.Profile.GyroStickInvertX,
                x.Context.Profile.GyroStickInvertY,
                x.Context.Profile.GyroStickActivationMode,
                x.Context.Profile.GyroStickActivationInput,
                x.Context.Profile.GyroStickTriggerThresholdPercent,
                x.Context.Profile.GyroStickSecondaryActivationInput,
                x.Context.Profile.GyroStickSecondaryTriggerThresholdPercent,
                x.Context.Profile.GyroStickHorizontalEnabled,
                x.Context.Profile.GyroStickVerticalEnabled,
                x.Context.Profile.GyroStickLowSpeedCutoff,
                x.Context.Profile.GyroStickAccelerationEnabled,
                x.Context.Profile.GyroStickAccelerationStartDps,
                x.Context.Profile.GyroStickAccelerationEndDps,
                x.Context.Profile.GyroStickAccelerationMultiplier,
                x.Context.Profile.GyroStickTemporaryMultiplierEnabled,
                x.Context.Profile.GyroStickTemporaryMultiplierInput,
                x.Context.Profile.GyroStickTemporaryMultiplier,
                x.Context.Profile.GyroStickTemporaryTriggerThresholdPercent,
                x.Context.Profile.GyroStickRightStick,
                x.Context.Profile.GyroStickKeepMappedStick,
                x.Context.Profile.GyroStickZeroDps,
                x.Context.Profile.GyroStickInnerPercent,
                x.Context.Profile.GyroStickOuterPercent,
                x.Context.Profile.GyroStickPower,
                x.Context.Profile.MouseActivationMode,
                x.Context.Profile.MouseActivationInput,
                x.Context.Profile.MouseTriggerThresholdPercent,
                x.Context.Profile.MouseSecondaryActivationInput,
                x.Context.Profile.MouseSecondaryTriggerThresholdPercent,
                x.Context.Profile.MouseHorizontalEnabled,
                x.Context.Profile.MouseVerticalEnabled,
                x.Context.Profile.MouseLowSpeedCutoff,
                x.Context.Profile.MouseAccelerationEnabled,
                x.Context.Profile.MouseAccelerationStartDps,
                x.Context.Profile.MouseAccelerationEndDps,
                x.Context.Profile.MouseAccelerationMultiplier,
                x.Context.Profile.MouseTemporaryMultiplierEnabled,
                x.Context.Profile.MouseTemporaryMultiplierInput,
                x.Context.Profile.MouseTemporaryMultiplier,
                x.Context.Profile.MouseTemporaryTriggerThresholdPercent,
                x.Context.Profile.MouseStickMask,
                x.Context.Profile.MouseMotionSpace,
                x.Context.Profile.MouseMotionSensitivityX,
                x.Context.Profile.MouseMotionSensitivityY,
                x.Context.Profile.MouseMotionInvertX,
                x.Context.Profile.MouseMotionInvertY,
                x.Context.Profile.TiltKeepMappedStick,
                x.Context.Profile.TiltRightStick,
                x.Context.Profile.TiltHorizontalEnabled,
                x.Context.Profile.TiltVerticalEnabled,
                x.Context.Profile.TiltHorizontalInverted,
                x.Context.Profile.TiltVerticalInverted,
                x.Context.Profile.FullScaleDegrees,
                x.Context.Profile.DeadzoneDegrees,
                x.Context.Profile.MidRangeBoostEnabled,
                x.Context.Profile.MidRangeBoostStartDegrees,
                x.Context.Profile.MidRangeBoostStrength,
                x.Context.Profile.VerticalFullScaleDegrees,
                x.Context.Profile.VerticalDeadzoneDegrees,
                x.Context.Profile.VerticalMidRangeBoostEnabled,
                x.Context.Profile.VerticalMidRangeBoostStartDegrees,
                x.Context.Profile.VerticalMidRangeBoostStrength,
                x.Context.Profile.OutputLimit,
                x.Context.Profile.OutputCurve,
                x.Context.Profile.FilterTauSeconds,
                x.Context.Profile.GyroCountsPerDps,
                x.Context.Profile.VelocityLeadEnabled,
                x.Context.Profile.VelocityLeadTimeSeconds,
                x.Context.Profile.VelocityLeadMaximumDegrees,
                DiagnosticDeviceKind = x.Context.DeviceKindValue.ToString(),
                WirelessAccelCalibrationFingerprint = x.Context.WirelessAccelCalibration?.Fingerprint,
                WirelessAccelCalibrationAuthorityId = x.Context.WirelessAccelCalibration?.CalibrationAuthorityId,
                WirelessAccelCalibrationModel = x.Context.WirelessAccelCalibration is null ? null : WirelessAccelCalibration.Model,
                WirelessAccelCalibrationOffsetX = x.Context.WirelessAccelCalibration?.OffsetX,
                WirelessAccelCalibrationOffsetY = x.Context.WirelessAccelCalibration?.OffsetY,
                WirelessAccelCalibrationOffsetZ = x.Context.WirelessAccelCalibration?.OffsetZ,
                WirelessAccelCalibrationCountsPerG = x.Context.WirelessAccelCalibration?.CountsPerG,
                WiredAccelCalibrationFingerprint = x.Context.WiredAccelCalibration?.Fingerprint,
                WiredAccelCalibrationAuthorityId = x.Context.WiredAccelCalibration?.CalibrationAuthorityId,
                WiredAccelCalibrationModel = x.Context.WiredAccelCalibration is null ? null : WiredAccelCalibration.Model,
                WiredAccelCalibrationOffsetX = x.Context.WiredAccelCalibration?.OffsetX,
                WiredAccelCalibrationOffsetY = x.Context.WiredAccelCalibration?.OffsetY,
                WiredAccelCalibrationOffsetZ = x.Context.WiredAccelCalibration?.OffsetZ,
                WiredAccelCalibrationScaleX = x.Context.WiredAccelCalibration?.ScaleX,
                WiredAccelCalibrationScaleY = x.Context.WiredAccelCalibration?.ScaleY,
                WiredAccelCalibrationScaleZ = x.Context.WiredAccelCalibration?.ScaleZ
            }).ToArray(),
            EngineeringMetricScope = "Engineering CSV rows use the guaranteed retained newest-tail QPC window. Counter deltas are sampled around the explicitly enabled capture-segment boundary envelopes and may include earlier rows already evicted by bounded rollover; their non-atomic before/after QPC envelopes make that broader approximate scope explicit. Retained raw rows are never discarded merely to fabricate row/counter scope equality. Top-level Device/Profile and Last/QueueDepth/HighWatermark fields are capture-end compatibility/state-at-export values, not row interpretation authority.",
            DroppedPriorityLogFileEntries = _droppedPriorityLogFileEntriesProvider(),
            DevicePath,
            DeviceInstanceId,
            DeviceKind,
            MotionSourceName,
            ProfileName,
            Calibration,
            ThreeDimensionalFusionMode = ThreeDimensionalCalibration is not null ? "S4.1-3D-FUSION-TEST1" : null,
            ThreeDimensionalCalibration,
            C05AReports = CaptureCounter(nameof(C05AReports)),
            C05CReports = CaptureCounter(nameof(C05CReports)),
            InvalidC05CReports = CaptureCounter(nameof(InvalidC05CReports)),
            WirelessRollingDeltaTotal = CaptureCounter(nameof(WirelessRollingDeltaTotal)),
            LastWirelessRollingCounter = Volatile.Read(ref LastWirelessRollingCounter),
            WirelessTimerType,
            WirelessTimerCreationError = Volatile.Read(ref WirelessTimerCreationError),
            WirelessExecutedSlots = CaptureCounter(nameof(WirelessExecutedSlots)),
            WirelessSuccessfulRequestSlots = Math.Max(
                0,
                CaptureCounter(nameof(WirelessExecutedSlots)) -
                CaptureCounter(nameof(WirelessFailedRequestSlots))),
            WirelessFailedRequestSlots = CaptureCounter(nameof(WirelessFailedRequestSlots)),
            WirelessSkippedSlots = CaptureCounter(nameof(WirelessSkippedSlots)),
            WirelessSkipped5ASlots = CaptureCounter(nameof(WirelessSkipped5ASlots)),
            WirelessSkipped5CSlots = CaptureCounter(nameof(WirelessSkipped5CSlots)),
            WirelessConfigurationChanges = CaptureCounter(nameof(WirelessConfigurationChanges)),
            WirelessConfigurationGeneration = Volatile.Read(ref WirelessConfigurationGeneration),
            WirelessMotionTargetHz = Volatile.Read(ref WirelessMotionTargetHz),
            WirelessSpecialTargetHz = Volatile.Read(ref WirelessSpecialTargetHz),
            WirelessSlotRecordCount = wirelessSlotCount,
            WirelessSlotRecordDrops = Interlocked.Read(ref _wirelessSlotRecordDrops),
            LastSpecialButtons,
            Ep81Reports = CaptureCounter(nameof(Ep81Reports)),
            ValidEp81Reports = CaptureCounter(nameof(ValidEp81Reports)),
            Ep81RateHz = CaptureCounter(nameof(ValidEp81Reports)) / counterApproxSeconds,
            InvalidEp81Reports = CaptureCounter(nameof(InvalidEp81Reports)),
            Ep83Reports = CaptureCounter(nameof(Ep83Reports)),
            ValidEp83Reports = CaptureCounter(nameof(ValidEp83Reports)),
            Ep83RateHz = CaptureCounter(nameof(ValidEp83Reports)) / counterApproxSeconds,
            InvalidEp83Reports = CaptureCounter(nameof(InvalidEp83Reports)),
            MotionUpdates = CaptureCounter(nameof(MotionUpdates)),
            MotionUpdateRateHz = CaptureCounter(nameof(MotionUpdates)) / counterApproxSeconds,
            MotionSourceSamplesOverwrittenBeforeFusion = CaptureCounter(nameof(MotionSourceSamplesOverwrittenBeforeFusion)),
            LastMotionSourceSequenceGap = Volatile.Read(ref LastMotionSourceSequenceGap),
            LastMotionGenerationBaselineSequence = Volatile.Read(ref LastMotionGenerationBaselineSequence),
            LastMotionConsumerSourceAgeMicroseconds = Volatile.Read(ref LastMotionConsumerSourceAgeMicroseconds),
            LastMotionConsumerIntervalMicroseconds = Volatile.Read(ref LastMotionConsumerIntervalMicroseconds),
            MotionConsumerQueueDepth = Interlocked.Read(ref MotionConsumerQueueDepth),
            MotionConsumerQueueHighWatermark = Interlocked.Read(ref MotionConsumerQueueHighWatermark),
            MotionConsumerQueueWakeups = CaptureCounter(nameof(MotionConsumerQueueWakeups)),
            MotionConsumerQueueBatches = CaptureCounter(nameof(MotionConsumerQueueBatches)),
            MotionConsumerQueueMaxBatchSize = Interlocked.Read(ref MotionConsumerQueueMaxBatchSize),
            OutputSubmissions = CaptureCounter(nameof(OutputSubmissions)),
            WatchdogNeutralizations = CaptureCounter(nameof(WatchdogNeutralizations)),
            MotionFallbacks = CaptureCounter(nameof(MotionFallbacks)),
            RumbleFeedbackEvents = CaptureCounter(nameof(RumbleFeedbackEvents)),
            RumbleWrites = CaptureCounter(nameof(RumbleWrites)),
            RumbleStopWrites = CaptureCounter(nameof(RumbleStopWrites)),
            RumbleWriteErrors = CaptureCounter(nameof(RumbleWriteErrors)),
            ConnectionAttempts = CaptureCounter(nameof(ConnectionAttempts)),
            SuccessfulConnections = CaptureCounter(nameof(SuccessfulConnections)),
            DeviceDisconnects = CaptureCounter(nameof(DeviceDisconnects)),
            Reconnections = CaptureCounter(nameof(Reconnections)),
            OutputRecordCount = outputCount,
            MotionSourceRecordCount = motionSourceCount,
            MotionRecordCount = motionCount,
            OutputRecordDrops = Interlocked.Read(ref _outputRecordDrops),
            MotionSourceRecordDrops = Interlocked.Read(ref _motionSourceRecordDrops),
            MotionRecordDrops = Interlocked.Read(ref _motionRecordDrops),
            RumbleRecordCount = rumbleCount,
            RumbleRecordDrops = Interlocked.Read(ref _rumbleRecordDrops),
            ErrorRecordDrops = Interlocked.Read(ref _errorRecordDrops),
            ErrorCount = errorCount,
            LastPhysicalState,
            LastOutputState,
            LastMotionSample
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(true));
    }
}
