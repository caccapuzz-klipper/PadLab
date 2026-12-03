// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10Motion.Protocol.Contracts;

public readonly record struct StickDirectionKey(VirtualKeyboardKey Key, KeyboardModifier Modifiers = KeyboardModifier.None);

public sealed record StickDirectionMapping
{
    public int ActivationThresholdPercent { get; init; } = 25;
    public StickDirectionKey Up { get; init; } = new(VirtualKeyboardKey.W);
    public StickDirectionKey Down { get; init; } = new(VirtualKeyboardKey.S);
    public StickDirectionKey Left { get; init; } = new(VirtualKeyboardKey.A);
    public StickDirectionKey Right { get; init; } = new(VirtualKeyboardKey.D);

    public StickDirectionKey Get(int index) => index switch { 0 => Up, 1 => Down, 2 => Left, 3 => Right, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
    public StickDirectionMapping WithKey(int index, StickDirectionKey key) => index switch
    {
        0 => this with { Up = key }, 1 => this with { Down = key },
        2 => this with { Left = key }, 3 => this with { Right = key },
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };
    public void Validate()
    {
        if (ActivationThresholdPercent is < 5 or > 100)
            throw new InvalidOperationException("Invalid stick direction threshold.");
        for (int i = 0; i < 4; i++)
        {
            var key = Get(i);
            if (!Enum.IsDefined(key.Key) || (key.Modifiers & ~KeyboardModifier.Shift) != 0 ||
                (key.Key == VirtualKeyboardKey.None && key.Modifiers != KeyboardModifier.None))
                throw new InvalidOperationException("Invalid stick direction keyboard target.");
        }
    }
}

public static class StickDirectionMath
{
    // Bit order: up, down, left, right. Positive EP81 Y is up.
    public static int GetMask(short rawX, short rawY, int thresholdPercent)
    {
        double x = StickTuningMath.Normalize(rawX), y = StickTuningMath.Normalize(rawY);
        double threshold = thresholdPercent / 100.0;
        if (x * x + y * y < threshold * threshold) return 0;
        double angle = Math.Atan2(y, x) * (180.0 / Math.PI);
        int sector = ((int)Math.Floor((angle + 22.5) / 45.0) + 8) % 8;
        return sector switch { 0 => 8, 1 => 9, 2 => 1, 3 => 5, 4 => 4, 5 => 6, 6 => 2, _ => 10 };
    }
}
