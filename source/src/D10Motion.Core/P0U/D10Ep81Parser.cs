// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Buffers.Binary;

namespace D10Motion.Core.P0U;

internal static class D10Ep81Parser
{
    internal const int ReportLength = 20;

    internal static bool TryParse(ReadOnlySpan<byte> report, out D10GamepadState state, out string? error)
    {
        state = default;
        error = null;
        if (report.Length < ReportLength)
        {
            error = $"EP81 report too short: {report.Length}";
            return false;
        }

        if (report[0] != 0x00 || report[1] != 0x14)
        {
            error = $"Unexpected EP81 header: 0x{report[0]:X2} 0x{report[1]:X2}";
            return false;
        }

        state = new D10GamepadState(
            BinaryPrimitives.ReadUInt16LittleEndian(report.Slice(2, 2)),
            report[4],
            report[5],
            BinaryPrimitives.ReadInt16LittleEndian(report.Slice(6, 2)),
            BinaryPrimitives.ReadInt16LittleEndian(report.Slice(8, 2)),
            BinaryPrimitives.ReadInt16LittleEndian(report.Slice(10, 2)),
            BinaryPrimitives.ReadInt16LittleEndian(report.Slice(12, 2)));
        return true;
    }
}
