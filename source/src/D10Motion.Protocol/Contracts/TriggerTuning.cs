// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

public enum TriggerOutputMode { Raw, Analog, Digital }
public enum TriggerActivationMode { Fixed, Dynamic }
public enum TriggerActivationPhase { Waiting, Pressed, LocallyReleased }

// One state per physical trigger. Extreme is the peak while pressed, trough after release.
public readonly record struct TriggerActivationState(TriggerActivationPhase Phase, byte Extreme, byte Raw)
{
    public bool Pressed => Phase == TriggerActivationPhase.Pressed;
}

// Runtime view of the same state, with thresholds from the applied profile, not the GUI editor.
public readonly record struct TriggerRuntimeSnapshot(TriggerActivationMode Mode, TriggerActivationPhase Phase,
    byte Raw, byte Extreme, int NextThreshold, byte PressThreshold, byte ReleaseThreshold);

// All percentages refer to the EP81 report, not mechanical travel.
public sealed record TriggerTuning
{
    public TriggerOutputMode Mode { get; init; }
    public int Inner { get; init; }
    public int Full { get; init; } = 100;
    public int Anti { get; init; }
    public int Maximum { get; init; } = 100;
    public int Curve25 { get; init; } = 25;
    public int Curve50 { get; init; } = 50;
    public int Curve75 { get; init; } = 75;
    public int PressPercent { get; init; } = 15;
    public int ReleasePercent { get; init; } = 5;
    public TriggerActivationMode ActivationMode { get; init; }
    public int DynamicPressPercent { get; init; } = 5;
    public int DynamicReleasePercent { get; init; } = 5;

    public void Validate()
    {
        if (!Enum.IsDefined(Mode) || !Enum.IsDefined(ActivationMode) ||
            DynamicPressPercent is < 3 or > 50 || DynamicReleasePercent is < 3 or > 50 ||
            new[] { Inner, Full, Anti, Maximum, Curve25, Curve50, Curve75, PressPercent, ReleasePercent }.Any(v => v < 0 || v > 100) ||
            Inner >= Full || Anti > Maximum || Curve25 > Curve50 || Curve50 > Curve75 || ReleasePercent >= PressPercent)
            throw new InvalidOperationException("Invalid gamepad trigger tuning parameters.");
    }
}

public static class TriggerTuningMath
{
    public static byte ThresholdCode(int percent) => (byte)((percent * 255 + 99) / 100);

    public static bool SameActivation(TriggerTuning a, TriggerTuning b) =>
        a.ActivationMode == b.ActivationMode && a.PressPercent == b.PressPercent && a.ReleasePercent == b.ReleasePercent &&
        (a.ActivationMode == TriggerActivationMode.Fixed ||
            (a.DynamicPressPercent == b.DynamicPressPercent && a.DynamicReleasePercent == b.DynamicReleasePercent));

    public static TriggerActivationState Baseline(byte raw, TriggerTuning s) =>
        raw >= ThresholdCode(s.PressPercent)
            ? new(TriggerActivationPhase.Pressed, raw, raw)
            : new(TriggerActivationPhase.Waiting, 0, raw);

    public static TriggerActivationState Update(byte raw, TriggerActivationState previous, TriggerTuning s)
    {
        if (raw <= ThresholdCode(s.ReleasePercent)) return new(TriggerActivationPhase.Waiting, 0, raw);
        if (s.ActivationMode == TriggerActivationMode.Fixed)
            return previous.Pressed || raw >= ThresholdCode(s.PressPercent)
                ? new(TriggerActivationPhase.Pressed, raw, raw)
                : new(TriggerActivationPhase.Waiting, 0, raw);
        if (previous.Phase == TriggerActivationPhase.Waiting) return Baseline(raw, s);
        if (previous.Pressed)
        {
            byte peak = Math.Max(previous.Extreme, raw);
            return peak - raw >= ThresholdCode(s.DynamicReleasePercent)
                ? new(TriggerActivationPhase.LocallyReleased, raw, raw)
                : new(TriggerActivationPhase.Pressed, peak, raw);
        }
        byte trough = Math.Min(previous.Extreme, raw);
        return raw >= ThresholdCode(s.PressPercent) && raw - trough >= ThresholdCode(s.DynamicPressPercent)
            ? new(TriggerActivationPhase.Pressed, raw, raw)
            : new(TriggerActivationPhase.LocallyReleased, trough, raw);
    }

    public static TriggerRuntimeSnapshot Snapshot(TriggerActivationState state, TriggerTuning s)
    {
        byte press = ThresholdCode(s.PressPercent), release = ThresholdCode(s.ReleasePercent);
        int next = state.Phase switch
        {
            TriggerActivationPhase.Pressed => s.ActivationMode == TriggerActivationMode.Dynamic
                ? Math.Max(release, state.Extreme - ThresholdCode(s.DynamicReleasePercent)) : release,
            TriggerActivationPhase.LocallyReleased => Math.Max(press, state.Extreme + ThresholdCode(s.DynamicPressPercent)),
            _ => press
        };
        return new(s.ActivationMode, state.Phase, state.Raw, state.Extreme, next, press, release);
    }

    public static double Curve(double t, TriggerTuning s)
    {
        if (t <= .25) return t * 4 * s.Curve25 / 100;
        if (t <= .5) return (s.Curve25 + (t - .25) * 4 * (s.Curve50 - s.Curve25)) / 100;
        if (t <= .75) return (s.Curve50 + (t - .5) * 4 * (s.Curve75 - s.Curve50)) / 100;
        return (s.Curve75 + (t - .75) * 4 * (100 - s.Curve75)) / 100;
    }

    public static byte Apply(byte raw, TriggerTuning s, bool pressed)
    {
        if (s.Mode == TriggerOutputMode.Raw) return raw;
        if (s.Mode == TriggerOutputMode.Digital) return pressed ? byte.MaxValue : (byte)0;
        double r = raw * 100.0 / 255;
        if (r <= s.Inner) return 0;
        double t = Math.Min(1, (r - s.Inner) / (s.Full - s.Inner));
        return (byte)Math.Round((s.Anti + (s.Maximum - s.Anti) * Curve(t, s)) * 255 / 100);
    }
}
