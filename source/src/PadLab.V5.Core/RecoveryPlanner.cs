// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using Microsoft.Win32;

namespace PadLab.V5.Core;

public enum RecoveryAction
{
    Complete,
    ProbeExact,
    ContinueOrRestore,
    ContinueRestore,
    WaitForTarget,
    FailClosed
}

public sealed record RecoveryPlan(RecoveryAction Action, string Message);

public static class RecoveryPlanner
{
    public static RecoveryPlan Plan(PendingOperation pending, RawDeviceState state)
    {
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentNullException.ThrowIfNull(state);

        if (state.Mode == RawDeviceMode.ReadError)
        {
            return new RecoveryPlan(RecoveryAction.FailClosed, "Windows device state could not be read reliably.");
        }

        if (state.Mode == RawDeviceMode.Absent)
        {
            return new RecoveryPlan(RecoveryAction.WaitForTarget, "The exact target is not connected.");
        }

        if (state.Mode == RawDeviceMode.OfficialHealthy)
        {
            return new RecoveryPlan(RecoveryAction.Complete, "The exact target is already in a healthy Windows official state.");
        }

        if (state.Mode == RawDeviceMode.DriverMissing)
        {
            return new RecoveryPlan(RecoveryAction.ContinueRestore, "The exact target has no installed driver; restore Windows official mode.");
        }

        return pending.Intent switch
        {
            PendingIntent.EnterPadLab => state.Mode switch
            {
                RawDeviceMode.SystemInboxWinUsbReady or RawDeviceMode.ExistingWinUsbProbeEligible =>
                    new RecoveryPlan(RecoveryAction.ProbeExact, "PadLab-mode device state is present; run exact live proof."),
                RawDeviceMode.PartialOrOther =>
                    new RecoveryPlan(RecoveryAction.ContinueOrRestore, "Target is in a partial state; user may explicitly continue Enter or restore official mode."),
                _ => new RecoveryPlan(RecoveryAction.FailClosed, "Unsupported pending Enter state.")
            },
            PendingIntent.RestoreOfficial => state.Mode switch
            {
                RawDeviceMode.SystemInboxWinUsbReady or RawDeviceMode.ExistingWinUsbProbeEligible or RawDeviceMode.PartialOrOther =>
                    new RecoveryPlan(RecoveryAction.ContinueRestore, "Restore has not yet reached healthy official state; user may explicitly continue."),
                _ => new RecoveryPlan(RecoveryAction.FailClosed, "Unsupported pending Restore state.")
            },
            _ => new RecoveryPlan(RecoveryAction.FailClosed, "Unknown pending intent.")
        };
    }
}

public static class RebootObservation
{
    public static uint? ReadBootId()
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters");
            return key?.GetValue("BootId") is int bootId ? unchecked((uint)bootId) : null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    public static bool HasRebootedSince(uint? requiredBootId, uint? currentBootId) =>
        requiredBootId.HasValue && currentBootId.HasValue && requiredBootId.Value != currentBootId.Value;
}
