// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

public enum StickOutputBoundary { Preserve, Circle, Square }

// Percentages are relative to the selected boundary, not mechanical travel.
public sealed record StickTuning
{
    public bool Enabled { get; init; }
    public double Inner { get; init; }
    public double Full { get; init; } = 100;
    public double Anti { get; init; }
    public double Maximum { get; init; } = 100;
    public double Curve25 { get; init; } = 25;
    public double Curve50 { get; init; } = 50;
    public double Curve75 { get; init; } = 75;
    public double ScaleX { get; init; } = 100;
    public double ScaleY { get; init; } = 100;
    public bool ReverseX { get; init; }
    public bool ReverseY { get; init; }
    public StickOutputBoundary Boundary { get; init; }

    public void Validate()
    {
        if (new[] { Inner, Full, Anti, Maximum, Curve25, Curve50, Curve75, ScaleX, ScaleY }
            .Any(v => !double.IsFinite(v) || v < 0 || v > 100) ||
            Full - Inner < 0.099999999 || Anti > Maximum ||
            Curve25 > Curve50 || Curve50 > Curve75 || !Enum.IsDefined(Boundary))
            throw new InvalidOperationException("Invalid gamepad stick tuning parameters.");
    }
}

public static class StickTuningMath
{
    public static double Normalize(short v) => v < 0 ? v / 32768.0 : v / 32767.0;
    private static short Quantize(double v) => (short)Math.Round(v * (v < 0 ? 32768 : 32767));
    private const double RoundedRadius = 1.1115;
    public static double BoundaryGauge(double x, double y, bool rounded, bool square = false)
    {
        double axis = Math.Max(Math.Abs(x), Math.Abs(y));
        if (square) return axis;
        double radius = Math.Sqrt(x * x + y * y);
        return rounded ? Math.Max(axis, radius / RoundedRadius) : radius;
    }

    public static double Curve(double t, StickTuning s)
    {
        if (t <= .25) return t * 4 * s.Curve25 / 100;
        if (t <= .5) return (s.Curve25 + (t - .25) * 4 * (s.Curve50 - s.Curve25)) / 100;
        if (t <= .75) return (s.Curve50 + (t - .5) * 4 * (s.Curve75 - s.Curve50)) / 100;
        return (s.Curve75 + (t - .75) * 4 * (100 - s.Curve75)) / 100;
    }

    public static (short X, short Y) Apply(short rawX, short rawY, StickTuning s, bool roundedInput)
    {
        if (!s.Enabled) return (rawX, rawY);
        double x = Normalize(rawX), y = Normalize(rawY);
        double r = BoundaryGauge(x, y, roundedInput) * 100;
        if (r <= s.Inner) return (0, 0);
        double t = Math.Min(1, (r - s.Inner) / (s.Full - s.Inner));
        double amplitude = (s.Anti + (s.Maximum - s.Anti) * Curve(t, s)) / 100;
        double g = BoundaryGauge(x, y, s.Boundary == StickOutputBoundary.Preserve && roundedInput,
            s.Boundary == StickOutputBoundary.Square);
        return (Quantize(x / g * amplitude * (s.ScaleX / 100) * (s.ReverseX ? -1 : 1)),
                Quantize(y / g * amplitude * (s.ScaleY / 100) * (s.ReverseY ? -1 : 1)));
    }
}
