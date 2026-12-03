// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

internal enum WirelessRequestType
{
    Motion5A,
    Special5C
}

internal sealed record WirelessSchedulerConfiguration(
    bool MotionEnabled,
    int MotionRateHz,
    int SpecialRateHz,
    long Generation,
    long RequestedQpc)
{
    internal const int TotalBudgetHz = 330;

    internal void Validate()
    {
        if (MotionRateHz < 100 || MotionRateHz > 270)
            throw new ArgumentOutOfRangeException(nameof(MotionRateHz));
        if (SpecialRateHz < 60 || SpecialRateHz > 230)
            throw new ArgumentOutOfRangeException(nameof(SpecialRateHz));
        if (MotionRateHz + SpecialRateHz != TotalBudgetHz)
            throw new InvalidOperationException("Wireless allocation must total 330Hz.");
        if (!WirelessReportRatePolicy.IsSupportedAllocation(MotionRateHz, SpecialRateHz))
            throw new InvalidOperationException("Unsupported wireless allocation.");
        if (Generation <= 0)
            throw new ArgumentOutOfRangeException(nameof(Generation));
    }
}

internal sealed class WirelessWeightedSlotAllocator
{
    private const int TotalBudgetHz = WirelessSchedulerConfiguration.TotalBudgetHz;
    private int _motionAccumulator = TotalBudgetHz / 2;
    private bool _motionEnabled;
    private int _motionRateHz = WirelessReportRatePolicy.FormalMotionRateHz;
    private int _specialRateHz = WirelessReportRatePolicy.FormalSpecialRateHz;
    private long _generation;

    internal bool MotionEnabled => _motionEnabled;
    internal int MotionRateHz => _motionRateHz;
    internal int SpecialRateHz => _specialRateHz;
    internal long Generation => _generation;

    internal bool ApplyConfiguration(WirelessSchedulerConfiguration configuration)
    {
        configuration.Validate();
        if (configuration.Generation <= _generation)
        {
            return false;
        }

        bool wasEnabled = _motionEnabled;
        _motionEnabled = configuration.MotionEnabled;
        _motionRateHz = configuration.MotionRateHz;
        _specialRateHz = configuration.SpecialRateHz;
        _generation = configuration.Generation;

        // Disabled mode has no 5A phase. Re-entering motion mode starts from a
        // deterministic half-budget phase; live rate changes preserve accumulated
        // phase so a boundary change cannot manufacture a second request in one slot.
        if (!_motionEnabled || !wasEnabled)
        {
            _motionAccumulator = TotalBudgetHz / 2;
        }

        return true;
    }

    internal WirelessRequestType NextRequest()
    {
        if (!_motionEnabled)
        {
            _motionAccumulator = TotalBudgetHz / 2;
            return WirelessRequestType.Special5C;
        }

        _motionAccumulator += _motionRateHz;
        if (_motionAccumulator >= TotalBudgetHz)
        {
            _motionAccumulator -= TotalBudgetHz;
            return WirelessRequestType.Motion5A;
        }

        return WirelessRequestType.Special5C;
    }
}

internal static class WirelessSlotClock
{
    internal const int TotalBudgetHz = WirelessSchedulerConfiguration.TotalBudgetHz;

    internal static long GetScheduledQpc(long epochQpc, long slotIndex, long qpcFrequency)
    {
        if (slotIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(slotIndex));
        if (qpcFrequency <= 0)
            throw new ArgumentOutOfRangeException(nameof(qpcFrequency));

        Int128 numerator = (Int128)slotIndex * qpcFrequency;
        Int128 roundedOffset = (numerator + (TotalBudgetHz / 2)) / TotalBudgetHz;
        Int128 target = (Int128)epochQpc + roundedOffset;
        if (target > long.MaxValue)
            throw new OverflowException("Wireless slot QPC exceeded Int64 range.");
        return (long)target;
    }
}
