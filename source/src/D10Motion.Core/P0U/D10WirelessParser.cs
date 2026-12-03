// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Buffers.Binary;

namespace D10Motion.Core.P0U;

internal static class D10WirelessParser
{
    internal const int MotionLength = 12;
    internal const int RfMirrorLength = 64;

    internal static bool TryParseMotion(
        ReadOnlySpan<byte> report,
        D10SpecialButtons buttons,
        out MotionAxes axes,
        out string? error)
    {
        axes = default;
        error = null;

        if (report.Length != MotionLength)
        {
            error = $"Unexpected C0/5A report length: {report.Length}/{MotionLength}";
            return false;
        }

        // V0.5ae C0/5A is sensor-native order: Gyro X/Y/Z first, then Accel X/Y/Z.
        // Earlier GUI builds copied the six Int16 values directly into Ax..Gz, which
        // made the stationary accelerometer vector look almost zero and caused every
        // calibration sample to be rejected by the 0.55g magnitude gate.
        short gx = BinaryPrimitives.ReadInt16LittleEndian(report.Slice(0, 2));
        short gy = BinaryPrimitives.ReadInt16LittleEndian(report.Slice(2, 2));
        short gz = BinaryPrimitives.ReadInt16LittleEndian(report.Slice(4, 2));
        short ax = BinaryPrimitives.ReadInt16LittleEndian(report.Slice(6, 2));
        short ay = BinaryPrimitives.ReadInt16LittleEndian(report.Slice(8, 2));
        short az = BinaryPrimitives.ReadInt16LittleEndian(report.Slice(10, 2));

        axes = new MotionAxes(ax, ay, az, gx, gy, gz, buttons);
        return true;
    }

    internal static bool TryParseRfMirror(
        ReadOnlySpan<byte> report,
        D10SpecialButtons previous,
        out D10SpecialButtons buttons,
        out byte rollingCounter,
        out string? error)
    {
        buttons = previous;
        rollingCounter = 0;
        error = null;

        if (report.Length != RfMirrorLength)
        {
            error = $"Unexpected C0/5C report length: {report.Length}/{RfMirrorLength}";
            return false;
        }

        bool m = (report[13] & 0x60) == 0x60;
        buttons = previous with
        {
            M = m,
            M1 = (report[13] & 0x01) != 0,
            M2 = (report[13] & 0x02) != 0
        };

        rollingCounter = report[62];
        return true;
    }
}
