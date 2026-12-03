// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

public sealed record RumbleMotorTuning
{
    public bool Enabled { get; init; } = true;
    // Legacy v22 field: retained for reading/sharing old profiles; no longer used for output.
    public double GainPercent { get; init; } = 100;
    public double Node25 { get; init; } = 25;
    public double Node50 { get; init; } = 50;
    public double Node75 { get; init; } = 75;
    public double MinimumPercent { get; init; }
    public double MaximumPercent { get; init; } = 100;

    public void Validate()
    {
        if (!(GainPercent >= 0 && GainPercent <= 200 &&
              Node25 >= 0 && Node25 <= Node50 && Node50 <= Node75 && Node75 <= 100 &&
              MinimumPercent >= 0 && MinimumPercent <= MaximumPercent && MaximumPercent <= 100))
            throw new InvalidOperationException("Invalid rumble motor tuning.");
    }

    public double Curve(double inputPercent) => inputPercent switch
    {
        <= 25 => inputPercent * Node25 / 25,
        <= 50 => Node25 + (Node50 - Node25) * (inputPercent - 25) / 25,
        <= 75 => Node50 + (Node75 - Node50) * (inputPercent - 50) / 25,
        _ => Node75 + (100 - Node75) * (inputPercent - 75) / 25
    };
}

public sealed record RumbleTuning
{
    public bool GameEnabled { get; init; } = true;
    public double MasterPercent { get; init; } = 100;
    public RumbleMotorTuning Left { get; init; } = new();
    public RumbleMotorTuning Right { get; init; } = new();
    public bool LinkMotors { get; init; }
    public bool ShortcutEnabled { get; init; } = true;
    public double ShortcutPercent { get; init; } = 100;

    public void Validate()
    {
        if (!(MasterPercent >= 0 && MasterPercent <= 100 && ShortcutPercent >= 0 && ShortcutPercent <= 200))
            throw new InvalidOperationException("Invalid rumble intensity.");
        if (Left is null || Right is null) throw new InvalidOperationException("Missing motor tuning.");
        Left.Validate();
        Right.Validate();
    }

    public double OutputPercent(RumbleMotorTuning motor, double inputPercent)
    {
        if (!GameEnabled || !motor.Enabled || MasterPercent == 0 || inputPercent == 0) return 0;
        double curved = motor.Curve(inputPercent);
        if (curved == 0) return 0;
        return Math.Clamp(curved, motor.MinimumPercent, motor.MaximumPercent) * MasterPercent / 100;
    }

    public (byte Large, byte Small) ApplyGame(byte large, byte small) =>
        (Quantize(OutputPercent(Left, large * 100.0 / 255)), Quantize(OutputPercent(Right, small * 100.0 / 255)));

    public byte ApplyShortcut(byte value) => ShortcutEnabled
        ? (byte)Math.Round(Math.Min(255, value * ShortcutPercent / 100), MidpointRounding.AwayFromZero) : (byte)0;

    private static byte Quantize(double percent) => (byte)Math.Round(percent * 255 / 100, MidpointRounding.AwayFromZero);
}
