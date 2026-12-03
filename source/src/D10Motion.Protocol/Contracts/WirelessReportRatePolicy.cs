// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

/// <summary>
/// Formal P0.8 wireless shared-EP0 policy. The normal GUI/runtime baseline is frozen
/// at 198 Hz motion + 132 Hz M-group (3:2 over the fixed 330 Hz slot budget).
/// Historical 10 Hz-step allocations remain accepted only for developer diagnostics.
/// </summary>
public static class WirelessReportRatePolicy
{
    public const int TotalBudgetHz = 330;
    public const int FormalMotionRateHz = 198;
    public const int FormalSpecialRateHz = 132;

    public static bool IsSupportedAllocation(int motionRateHz, int specialRateHz)
    {
        if (motionRateHz < 100 || motionRateHz > 270 ||
            specialRateHz < 60 || specialRateHz > 230 ||
            motionRateHz + specialRateHz != TotalBudgetHz)
        {
            return false;
        }

        bool formal =
            motionRateHz == FormalMotionRateHz &&
            specialRateHz == FormalSpecialRateHz;
        bool legacyDiagnostic =
            motionRateHz % 10 == 0 &&
            specialRateHz % 10 == 0;
        return formal || legacyDiagnostic;
    }

    public static bool NormalizeFormalAllocation(MotionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        bool changed =
            profile.WirelessEp0BudgetHz != TotalBudgetHz ||
            profile.WirelessMotionRateHz != FormalMotionRateHz ||
            profile.WirelessSpecialRateHz != FormalSpecialRateHz;

        profile.WirelessEp0BudgetHz = TotalBudgetHz;
        profile.WirelessMotionRateHz = FormalMotionRateHz;
        profile.WirelessSpecialRateHz = FormalSpecialRateHz;
        return changed;
    }
}
