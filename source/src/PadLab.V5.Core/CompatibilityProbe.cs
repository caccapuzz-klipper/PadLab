// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace PadLab.V5.Core;

public static class CompatibilityProbe
{
    private static readonly byte[] D10Header = { 0x04, 0x1B, 0x74, 0x06 };

    // 11C0:5506 D10 revision: 64-byte EP83 gamepad report (sticks/buttons/triggers), no IMU payload.
    private static readonly byte[] D10CompositeHeader = { 0x04, 0x11 };

    public static CompatibilityResult ProbeExact(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        try
        {
            using WinUsbExactDevice device = WinUsbExactDevice.OpenExact(instanceId);
            PipeRecord? ep81 = device.FindPipe(0, 0x81, true);
            PipeRecord? ep02 = device.FindPipe(0, 0x02, false);
            if (ep81 is null || ep02 is null)
            {
                return Unproven(instanceId, "Required IF0/EP81 + IF0/EP02 topology was not found.");
            }

            if (D10UsbIdentity.IsInputOnlyReceiver(device.Path.InstanceId))
            {
                return ProbeInputOnlyReceiver(device, ep81);
            }

            PipeRecord? ep83 = device.FindPipe(2, 0x83, true);
            return ep83 is not null
                ? ProbeWired(device, ep83)
                : ProbeReceiver(device, ep81);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return Unproven(instanceId, ex.Message);
        }
        catch (Exception ex)
        {
            return Unproven(instanceId, "Unexpected compatibility-probe failure: " + ex.Message);
        }
    }

    private static CompatibilityResult ProbeWired(WinUsbExactDevice device, PipeRecord ep83)
    {
        var invalidFrames = new List<string>();
        var transportFailures = new List<string>();
        int receivedNonzero = 0;

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            byte[] report = new byte[64];
            if (!device.TryReadPipe(ep83, report, out uint transferred, out string readError))
            {
                transportFailures.Add($"attempt {attempt}: {readError}");
                continue;
            }

            if (transferred == 0)
            {
                transportFailures.Add($"attempt {attempt}: zero-byte EP83 transfer");
                continue;
            }

            receivedNonzero++;
            ReadOnlySpan<byte> actual = report.AsSpan(0, checked((int)transferred));
            bool compositeRevision = device.Path.InstanceId.StartsWith(
                D10UsbIdentity.CompositeHardwareId + "\\",
                StringComparison.OrdinalIgnoreCase);
            if (actual.Length == 64 &&
                (actual.Slice(0, 4).SequenceEqual(D10Header) ||
                 (compositeRevision && actual.Slice(0, 2).SequenceEqual(D10CompositeHeader))))
            {
                return new CompatibilityResult(
                    CompatibilityStatus.CompatibleWired,
                    device.Path.InstanceId,
                    "Wired",
                    $"EP83=PASS;ATTEMPT={attempt};LENGTH={transferred};HEADER={Convert.ToHexString(actual.Slice(0, 4))}",
                    string.Empty);
            }

            invalidFrames.Add($"attempt {attempt}: length={actual.Length}; header={Convert.ToHexString(actual.Slice(0, Math.Min(4, actual.Length)))}");
        }

        if (receivedNonzero == 3 && transportFailures.Count == 0)
        {
            return new CompatibilityResult(
                CompatibilityStatus.ProtocolMismatch,
                device.Path.InstanceId,
                "Unknown",
                "EP83_VALID=0/3;EP83_RECEIVED=3",
                string.Join(" | ", invalidFrames));
        }

        return Unproven(
            device.Path.InstanceId,
            "Bounded EP83 probe was inconclusive. " + string.Join(" | ", invalidFrames.Concat(transportFailures)));
    }

    // 2345:E062 receiver: standard Xbox 360 input report on EP81 (00 14 ...), no IMU channel.
    private static CompatibilityResult ProbeInputOnlyReceiver(WinUsbExactDevice device, PipeRecord ep81)
    {
        var failures = new List<string>();
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            byte[] report = new byte[64];
            if (!device.TryReadPipe(ep81, report, out uint transferred, out string readError))
            {
                failures.Add($"attempt {attempt}: {readError}");
                continue;
            }

            if (transferred >= 2 && report[0] == 0x00 && report[1] == 0x14)
            {
                return new CompatibilityResult(
                    CompatibilityStatus.CompatibleWired,
                    device.Path.InstanceId,
                    "Receiver24G-InputOnly",
                    $"EP81=PASS;ATTEMPT={attempt};LENGTH={transferred};IMU=NONE",
                    string.Empty);
            }

            failures.Add($"attempt {attempt}: length={transferred}; header={Convert.ToHexString(report.AsSpan(0, Math.Min(2, (int)transferred)))}");
        }

        return Unproven(device.Path.InstanceId, "Receiver EP81 probe was inconclusive. " + string.Join(" | ", failures));
    }

    private static CompatibilityResult ProbeReceiver(WinUsbExactDevice device, PipeRecord ep81)
    {
        try
        {
            _ = device.ControlRead(0x5A, 12);
        }
        catch (Exception)
        {
            // Some 045E:028E receivers stall C0/5A (no IMU channel), like 2345:E062: accept them
            // as input-only when EP81 carries the standard Xbox 360 report.
            return ProbeInputOnlyReceiver(device, ep81);
        }

        try
        {
            _ = device.ControlRead(0x5C, 64);
        }
        catch (Exception ex)
        {
            return Unproven(device.Path.InstanceId, $"C0/5C failed: {ex.Message}");
        }

        return new CompatibilityResult(
            CompatibilityStatus.CompatibleReceiver,
            device.Path.InstanceId,
            "Receiver24G",
            "EP81+EP02=PASS;C0_5A=PASS;C0_5C=PASS",
            string.Empty);
    }

    private static CompatibilityResult Unproven(string instanceId, string error) =>
        new(CompatibilityStatus.Unproven, instanceId, "Unknown", string.Empty, error);
}
