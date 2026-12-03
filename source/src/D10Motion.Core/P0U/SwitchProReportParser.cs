// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Buffers.Binary;

namespace D10Motion.Core.P0U;

/// <summary>
/// Calibration for one 12-bit Switch stick axis pair (center and reach above/below center).
/// </summary>
internal readonly record struct SwitchStickCalibration(
    int CenterX,
    int CenterY,
    int AboveX,
    int AboveY,
    int BelowX,
    int BelowY)
{
    // Used when the controller does not answer the SPI calibration read.
    internal static SwitchStickCalibration Default => new(2048, 2048, 1500, 1500, 1500, 1500);

    internal bool IsPlausible =>
        CenterX is > 1000 and < 3100 && CenterY is > 1000 and < 3100 &&
        AboveX is > 300 and < 2100 && AboveY is > 300 and < 2100 &&
        BelowX is > 300 and < 2100 && BelowY is > 300 and < 2100;

    /// <summary>Factory left stick (SPI 0x603D): max-above, center, min-below.</summary>
    internal static SwitchStickCalibration DecodeLeft(ReadOnlySpan<byte> d)
    {
        (int ax, int ay) = Decode12(d, 0);
        (int cx, int cy) = Decode12(d, 3);
        (int bx, int by) = Decode12(d, 6);
        return new SwitchStickCalibration(cx, cy, ax, ay, bx, by);
    }

    /// <summary>Factory right stick (SPI 0x6046): center, min-below, max-above.</summary>
    internal static SwitchStickCalibration DecodeRight(ReadOnlySpan<byte> d)
    {
        (int cx, int cy) = Decode12(d, 0);
        (int bx, int by) = Decode12(d, 3);
        (int ax, int ay) = Decode12(d, 6);
        return new SwitchStickCalibration(cx, cy, ax, ay, bx, by);
    }

    internal static (int X, int Y) Decode12(ReadOnlySpan<byte> d, int offset) =>
        (d[offset] | ((d[offset + 1] & 0x0F) << 8), (d[offset + 1] >> 4) | (d[offset + 2] << 4));

    internal short NormalizeX(int raw) => Normalize(raw, CenterX, AboveX, BelowX);

    internal short NormalizeY(int raw) => Normalize(raw, CenterY, AboveY, BelowY);

    private static short Normalize(int raw, int center, int above, int below)
    {
        double delta = raw - center;
        double value = delta >= 0 ? delta / above : delta / below;
        return (short)Math.Clamp((int)Math.Round(value * 32767.0), -32767, 32767);
    }
}

/// <summary>
/// Parses Nintendo Switch Pro Controller standard full input reports (0x30) into the
/// D10 gamepad/motion model used by the rest of PadLab.
/// </summary>
internal static class SwitchProReportParser
{
    internal const byte FullReportId = 0x30;
    internal const int FullReportMinimumLength = 49;

    // Pro Controller IMU: accelerometer 4096 counts/g (±8 g), gyroscope ~14.2857 counts/(°/s) (±2000 °/s).
    internal const double ProAccelCountsPerG = 4096.0;
    internal const double ProGyroCountsPerDps = 13371.0 / 936.0;

    // The motion pipeline is tuned for D10 wired raw units: gyroscope 16 counts/(°/s)
    // (MotionProfile.GyroCountsPerDps) and an accelerometer whose default profile model is
    // (raw - AccelOffset) / AccelScale. Samples are re-expressed in those units so the
    // existing wired calibration and steering/mouse math apply unchanged.
    internal const double D10GyroCountsPerDps = 16.0;

    internal readonly record struct AccelModel(
        double OffsetX, double OffsetY, double OffsetZ,
        double ScaleX, double ScaleY, double ScaleZ);

    internal static bool TryParse(
        ReadOnlySpan<byte> report,
        SwitchStickCalibration left,
        SwitchStickCalibration right,
        AccelModel accelModel,
        out D10GamepadState state,
        out MotionAxes motion,
        out bool captureButton,
        out string? error)
    {
        state = default;
        motion = default;
        captureButton = false;
        error = null;
        if (report.Length < FullReportMinimumLength)
        {
            error = $"Switch Pro report too short: {report.Length}";
            return false;
        }

        if (report[0] != FullReportId)
        {
            error = $"Unexpected Switch Pro report id 0x{report[0]:X2}";
            return false;
        }

        byte rightButtons = report[3];
        byte sharedButtons = report[4];
        byte leftButtons = report[5];

        // Positional mapping (bottom face button = Xbox A), as the D10 is labelled Xbox-style.
        ushort buttons = 0;
        if ((leftButtons & 0x02) != 0) buttons |= 0x0001; // D-pad up
        if ((leftButtons & 0x01) != 0) buttons |= 0x0002; // D-pad down
        if ((leftButtons & 0x08) != 0) buttons |= 0x0004; // D-pad left
        if ((leftButtons & 0x04) != 0) buttons |= 0x0008; // D-pad right
        if ((sharedButtons & 0x02) != 0) buttons |= 0x0010; // Plus -> Start
        if ((sharedButtons & 0x01) != 0) buttons |= 0x0020; // Minus -> Back
        if ((sharedButtons & 0x08) != 0) buttons |= 0x0040; // L stick click
        if ((sharedButtons & 0x04) != 0) buttons |= 0x0080; // R stick click
        if ((leftButtons & 0x40) != 0) buttons |= 0x0100; // L -> LB
        if ((rightButtons & 0x40) != 0) buttons |= 0x0200; // R -> RB
        if ((sharedButtons & 0x10) != 0) buttons |= 0x0400; // Home -> Guide
        if ((rightButtons & 0x04) != 0) buttons |= 0x1000; // B (bottom) -> A
        if ((rightButtons & 0x08) != 0) buttons |= 0x2000; // A (right) -> B
        if ((rightButtons & 0x01) != 0) buttons |= 0x4000; // Y (left) -> X
        if ((rightButtons & 0x02) != 0) buttons |= 0x8000; // X (top) -> Y
        captureButton = (sharedButtons & 0x20) != 0;

        (int lx, int ly) = SwitchStickCalibration.Decode12(report, 6);
        (int rx, int ry) = SwitchStickCalibration.Decode12(report, 9);

        state = new D10GamepadState(
            buttons,
            (leftButtons & 0x80) != 0 ? (byte)255 : (byte)0,
            (rightButtons & 0x80) != 0 ? (byte)255 : (byte)0,
            left.NormalizeX(lx),
            left.NormalizeY(ly),
            right.NormalizeX(rx),
            right.NormalizeY(ry));

        // Three IMU frames per report; average them into one sample so the consumer keeps a
        // single, monotonic timestamp per report (the motion math rejects zero intervals).
        double ax = 0, ay = 0, az = 0, gx = 0, gy = 0, gz = 0;
        for (int frame = 0; frame < 3; frame++)
        {
            int o = 13 + (frame * 12);
            ax += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(o, 2));
            ay += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(o + 2, 2));
            az += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(o + 4, 2));
            gx += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(o + 6, 2));
            gy += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(o + 8, 2));
            gz += BinaryPrimitives.ReadInt16LittleEndian(report.Slice(o + 10, 2));
        }

        ax /= 3; ay /= 3; az /= 3; gx /= 3; gy /= 3; gz /= 3;

        // Pro frame: +X toward the triggers, +Y left, +Z up. D10 frame: +X right, +Y up
        // (face normal), +Z toward the player. Both are right-handed:
        // D10.X = -Pro.Y, D10.Y = Pro.Z, D10.Z = -Pro.X (same transform for accel and gyro).
        double accelXg = -ay / ProAccelCountsPerG;
        double accelYg = az / ProAccelCountsPerG;
        double accelZg = -ax / ProAccelCountsPerG;
        double gyroScale = D10GyroCountsPerDps / ProGyroCountsPerDps;

        motion = new MotionAxes(
            ToShort(accelModel.OffsetX + (accelXg * accelModel.ScaleX)),
            ToShort(accelModel.OffsetY + (accelYg * accelModel.ScaleY)),
            ToShort(accelModel.OffsetZ + (accelZg * accelModel.ScaleZ)),
            ToShort(-gy * gyroScale),
            ToShort(gz * gyroScale),
            ToShort(-gx * gyroScale),
            new D10SpecialButtons(captureButton, false, false, false, false, false, false)
                .WithDirections(buttons));
        return true;
    }

    private static short ToShort(double value) =>
        (short)Math.Clamp((int)Math.Round(value), short.MinValue, short.MaxValue);

    /// <summary>
    /// Encodes one Switch HD-rumble side (4 bytes) from 0..1 amplitudes for the low (160 Hz)
    /// and high (320 Hz) bands, following the published Switch rumble encoding.
    /// </summary>
    internal static void EncodeRumbleSide(Span<byte> destination, double lowAmplitude, double highAmplitude)
    {
        const double lowFrequency = 160.0;
        const double highFrequency = 320.0;
        int lowEncoded = EncodeAmplitude(lowAmplitude);
        int highEncoded = EncodeAmplitude(highAmplitude);
        if (lowEncoded == 0 && highEncoded == 0)
        {
            destination[0] = 0x00;
            destination[1] = 0x01;
            destination[2] = 0x40;
            destination[3] = 0x40;
            return;
        }

        int hf = (EncodeFrequency(highFrequency) - 0x60) * 4;
        int lf = EncodeFrequency(lowFrequency) - 0x40;
        int hfAmp = highEncoded * 2;
        int lfAmp = (lowEncoded / 2) + 64;
        destination[0] = (byte)(hf & 0xFF);
        destination[1] = (byte)(hfAmp + ((hf >> 8) & 0xFF));
        destination[2] = (byte)(lf + ((lfAmp >> 8) & 0xFF));
        destination[3] = (byte)(lfAmp & 0xFF);
    }

    private static int EncodeFrequency(double frequency) =>
        (int)Math.Round(Math.Log2(frequency / 10.0) * 32.0);

    private static int EncodeAmplitude(double amplitude)
    {
        double a = Math.Clamp(amplitude, 0.0, 1.0);
        if (a <= 0.0)
        {
            return 0;
        }

        double encoded = a > 0.23
            ? Math.Log2(a * 8.7) * 32.0
            : a > 0.12
                ? Math.Log2(a * 17.0) * 16.0
                : ((Math.Log2(a) * 32.0) - 96.0) / (4.0 - (2.0 * a));
        return Math.Clamp((int)Math.Round(encoded), 0, 100);
    }
}
