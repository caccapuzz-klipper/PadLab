// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;

namespace D10Motion.Core.P0U;

internal enum D10ShortcutGestureMode
{
    Short,
    Long
}

internal enum D10ShortcutDirection
{
    Up,
    Right,
    Down,
    Left
}

internal readonly record struct D10ShortcutGesture(
    D10ShortcutGestureMode Mode,
    D10ShortcutDirection Direction,
    long DetectedQpc);

/// <summary>
/// Detects M + one D-pad direction as a modifier gesture. Short gestures fire on release;
/// long gestures fire once after 1.5 seconds. Ambiguous multi-direction input cancels the
/// pending gesture instead of guessing.
/// </summary>
internal sealed class D10ShortcutGestureDetector
{
    private static readonly long LongPressTicks = checked((long)(Stopwatch.Frequency * 1.5));
    private readonly Action<D10ShortcutGesture> _sink;
    private bool _active;
    private bool _longEmitted;
    private bool _blockedUntilNeutral;
    private D10ShortcutDirection _direction;
    private long _startedQpc;

    internal D10ShortcutGestureDetector(Action<D10ShortcutGesture> sink)
    {
        _sink = sink;
    }

    internal void Update(D10SpecialButtons buttons, long qpc)
    {
        int directionCount = CountDirections(buttons);
        if (_blockedUntilNeutral)
        {
            if (!buttons.M && directionCount == 0)
            {
                _blockedUntilNeutral = false;
                ResetCandidate();
            }
            return;
        }

        if (!buttons.M || directionCount == 0)
        {
            if (_active && !_longEmitted)
            {
                var gesture = new D10ShortcutGesture(D10ShortcutGestureMode.Short, _direction, qpc);
                BlockUntilNeutral();
                _sink(gesture);
                return;
            }

            ResetCandidate();
            return;
        }

        if (directionCount != 1)
        {
            // A diagonal/multi-direction chord is ambiguous. Do not allow the same physical
            // M hold to become a fresh candidate merely because one direction is released.
            BlockUntilNeutral();
            return;
        }

        D10ShortcutDirection direction = GetSingleDirection(buttons);
        if (!_active)
        {
            Begin(direction, qpc);
            return;
        }

        if (direction != _direction)
        {
            // A direction change while M remains held belongs to the same physical chord.
            // Cancel it and require complete neutral before another shortcut can arm.
            BlockUntilNeutral();
            return;
        }

        if (!_longEmitted && qpc - _startedQpc >= LongPressTicks)
        {
            var gesture = new D10ShortcutGesture(D10ShortcutGestureMode.Long, _direction, qpc);
            BlockUntilNeutral();
            _sink(gesture);
        }
    }

    internal void Reset()
    {
        _blockedUntilNeutral = false;
        ResetCandidate();
    }

    internal void BlockUntilNeutral()
    {
        _blockedUntilNeutral = true;
        ResetCandidate();
    }

    private void ResetCandidate()
    {
        _active = false;
        _longEmitted = false;
        _startedQpc = 0;
    }

    private void Begin(D10ShortcutDirection direction, long qpc)
    {
        _active = true;
        _longEmitted = false;
        _direction = direction;
        _startedQpc = qpc;
    }

    private static int CountDirections(D10SpecialButtons buttons) =>
        (buttons.Up ? 1 : 0) +
        (buttons.Right ? 1 : 0) +
        (buttons.Down ? 1 : 0) +
        (buttons.Left ? 1 : 0);

    private static D10ShortcutDirection GetSingleDirection(D10SpecialButtons buttons) =>
        buttons.Up ? D10ShortcutDirection.Up :
        buttons.Right ? D10ShortcutDirection.Right :
        buttons.Down ? D10ShortcutDirection.Down :
        D10ShortcutDirection.Left;
}
