// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Buffers.Binary;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

internal static class D10Ep83Parser
{
    internal const int ExpectedReportLength = 64;
    private static readonly byte[] ExpectedHeader = { 0x04, 0x1B, 0x74, 0x06 };

    /// <summary>
    /// The 11C0:5506 D10 revision sends a 64-byte EP83 gamepad report starting with 04 11
    /// (sticks at 3..6, buttons at 7..10, digital triggers at 11..12) and no IMU payload.
    /// </summary>
    internal static bool IsCompositeRevisionReport(ReadOnlySpan<byte> report) =>
        report.Length == ExpectedReportLength && report[0] == 0x04 && report[1] == 0x11;

    internal static bool TryParse(ReadOnlySpan<byte> report, out MotionAxes axes, out string? error)
    {
        axes = default;
        error = null;
        if (report.Length != ExpectedReportLength)
        {
            error = $"Unexpected EP83 report length: {report.Length}/{ExpectedReportLength}";
            return false;
        }

        if (!report[..ExpectedHeader.Length].SequenceEqual(ExpectedHeader))
        {
            error = $"Unexpected EP83 header: {Convert.ToHexString(report[..ExpectedHeader.Length])}";
            return false;
        }

        axes = new MotionAxes(
            ReadInt16(report, 15),
            ReadInt16(report, 17),
            ReadInt16(report, 19),
            ReadInt16(report, 21),
            ReadInt16(report, 23),
            ReadInt16(report, 25),
            DecodeButtons(report));
        return true;
    }

    internal static AccelObservation GetAccelObservation(
        MotionAxes axes,
        MotionProfile profile,
        D10DeviceKind deviceKind)
    {
        ArgumentNullException.ThrowIfNull(profile);

        double axG;
        double ayG;
        double azG;
        if (deviceKind == D10DeviceKind.WirelessV05ae)
        {
            // The V0.5ae RF motion mirror uses approximately 8192 counts per g and
            // does not share the wired controller's six-face offset/scale values.
            // Center-angle calibration still removes the resting orientation bias.
            const double wirelessCountsPerG = 8192.0;
            axG = axes.Ax / wirelessCountsPerG;
            ayG = axes.Ay / wirelessCountsPerG;
            azG = axes.Az / wirelessCountsPerG;
        }
        else
        {
            axG = (axes.Ax - profile.AccelOffsetX) / profile.AccelScaleX;
            ayG = (axes.Ay - profile.AccelOffsetY) / profile.AccelScaleY;
            azG = (axes.Az - profile.AccelOffsetZ) / profile.AccelScaleZ;
        }

        double denominator = Math.Sqrt((ayG * ayG) + (azG * azG));
        double angle = Math.Atan2(axG, denominator) * 180.0 / Math.PI;
        double magnitude = Math.Sqrt((axG * axG) + (ayG * ayG) + (azG * azG));
        return new AccelObservation(angle, magnitude, axG, ayG, azG);
    }

    internal static AccelDiagnosticObservation GetAccelDiagnosticObservation(
        MotionAxes axes,
        MotionProfile profile,
        D10DeviceKind deviceKind)
    {
        AccelObservation current = GetAccelObservation(axes, profile, deviceKind);

        // Diagnostic-only comparison channels. They never feed the steering algorithm.
        // PlanarAxAzAngle shows the older two-axis sensitivity to pitch/az redistribution.
        // PitchAngle provides an independent phase marker for the user's pitch motion.
        double planarAxAzAngle =
            Math.Atan2(current.AxG, current.AzG) * 180.0 / Math.PI;
        double pitchDenominator =
            Math.Sqrt((current.AxG * current.AxG) + (current.AzG * current.AzG));
        double pitchAngle =
            Math.Atan2(-current.AyG, pitchDenominator) * 180.0 / Math.PI;

        return new AccelDiagnosticObservation(
            current,
            planarAxAzAngle,
            pitchAngle);
    }

    private static D10SpecialButtons DecodeButtons(ReadOnlySpan<byte> report)
    {
        bool m = (report[7] & 0x80) != 0 && (report[8] & 0x04) != 0;
        return new D10SpecialButtons(
            M: m,
            M1: (report[5] & 0x01) != 0,
            M2: (report[5] & 0x02) != 0,
            Up: (report[6] & 0x40) != 0,
            Down: (report[6] & 0x80) != 0,
            Left: (report[7] & 0x01) != 0,
            Right: (report[7] & 0x02) != 0);
    }

    private static short ReadInt16(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadInt16LittleEndian(bytes.Slice(offset, 2));
}
